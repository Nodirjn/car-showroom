using System;
using System.Collections;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Profiling;
using Unity.Profiling.LowLevel.Unsafe;
using UnityEngine;
#if ENABLE_INPUT_SYSTEM && (UNITY_EDITOR || DEVELOPMENT_BUILD)
using UnityEngine.InputSystem;
#endif

/// <summary>
/// The structural crash model of a car: a coarse body-in-white lattice in car space (nose +Z, wheels on y = 0) whose
/// hex cells sit on the car's real stations (bumper beam, crash boxes, rails, axles, firewall, pillars), with sub-lattices
/// for the bonnet, the driver's door, the boot and the bumper covers, a hub assembly per wheel and the engine block.
/// While a crash is on, one Burst job per fixed step (<see cref="TestDriveLatticeJobs.SolveJob"/>) folds, yields and breaks
/// it; PhysX keeps driving the car and the crash pulse (<see cref="TestDriveCrashPulse"/>) shapes the deceleration.
/// Readers: the mesh skinning (Nodes, NodeF, Locate), the colliders, wheels, doors and parts (RegionBounds, Broken,
/// WheelGeometry), the internals (Evaluate, Rotation, Intrusion) and the crash sound (PlasticWorkLastStep).
/// Jobs that read Nodes or NodeF: schedule them with <see cref="Handle"/> as a dependency and chain your handle back
/// (lattice.Handle = JobHandle.CombineDependencies(lattice.Handle, yours)); the lattice completes it before it writes.
/// </summary>
[DisallowMultipleComponent]
public sealed class TestDriveLattice : MonoBehaviour
{
    public const int GroupBody = 0, GroupBonnet = 1, GroupBoot = 2, GroupDoor0 = 3, GroupBumperFront = 7, GroupBumperRear = 8,
        GroupEngine = 9, GroupHub0 = 10;

    private const float ActivateSpeed = 2.5f, SleepSpeed = 0.05f, NodeRadius = 0.03f, MaxClosing = 70f;
    /// <summary>A contact point this close counts as a touch (the bumper reaches about 0.1 m beyond the crush boxes).</summary>
    private const float TouchSeparation = 0.15f;
    /// <summary>Contact radius of a body node, m: the lattice's surface lies this far outside its nodes.</summary>
    public const float ContactRadius = NodeRadius;
    private const int SleepSteps = 10, StepCap = 45, QuestStepsPer2s = 90;

    private static readonly ProfilerMarker PublishMarker = new ProfilerMarker("TestDrive.Lattice.Publish");
    private static readonly ProfilerMarker PrepareMarker = new ProfilerMarker("TestDrive.Lattice.Prepare");
    private static readonly List<TestDriveLattice> all = new List<TestDriveLattice>();
    private static int activeTraffic;

    // ------------------------------------------------------------------ public state

    public bool Ready { get; private set; }
    public bool Active { get; private set; }
    public bool IsTraffic { get; private set; }
    /// <summary>Increments when a solve step (or a repair or debug deformation) moved the nodes.</summary>
    public int Version { get; private set; }
    /// <summary>Main thread, after each published step.</summary>
    public event Action<TestDriveLattice> Stepped;

    public NativeArray<float3> RestNodes, Nodes;
    public NativeArray<float3x3> NodeF;
    public NativeArray<int> CellCorners;
    public NativeArray<float3> CellMin, CellMax;
    /// <summary>Complete before reading Nodes or NodeF on the main thread; readers' jobs depend on it and chain back.</summary>
    public JobHandle Handle;

    public float PlasticWorkLastStep { get; private set; }
    public int ObstacleCount { get; private set; }
    public NativeArray<TestDriveObstacle> Obstacles;

    public int NodeCount => nodeCount;
    public int BeamCount => beamCount;
    public int CellCount => cellCount;
    public int Substeps => substeps;
    public int StepsThisImpact => steps;
    public int Activations { get; private set; }
    public int Rollbacks { get; private set; }
    public float SetupMs { get; private set; }
    public float LastSolveMeanMs { get; private set; }
    public float LastSolveMaxMs { get; private set; }
    public float LastWaitMaxMs { get; private set; }
    public float LastMainMaxMs { get; private set; }
    public float LastMaxNodeSpeed { get; private set; }
    public float LastImpactSpeed { get; private set; }
    public float MaxNodeSpeedThisImpact { get; private set; }
    private int maxSpeedNode = -1, maxSpeedStep, lastSpeedNode = -1;
    /// <summary>The Concept's V6 gap to the nose (m), or -1.</summary>
    public float EngineGap { get; private set; } = -1f;
    public TestDriveLatticeTemplate Template { get; private set; }
    /// <summary>The z stations of the body lattice, rear to front.</summary>
    public float[] StationZ => zPlanes;

#if UNITY_EDITOR || DEVELOPMENT_BUILD
    /// <summary>GL lines for nodes and beams, coloured by class and by yield. F11 toggles it.</summary>
    public bool ShowOverlay;
#endif

    // ------------------------------------------------------------------ private data

    private Rigidbody body;
    private TestDriveVehicle vehicle;
    private bool quest;
    private int nodeCount, beamCount, cellCount;

    private NativeArray<float3> x, xPrev, v, checkpointX;
    private NativeArray<float> invMass, radius, minRest, tetRest;
    private NativeArray<byte> nodeFlags, nodeGroup, nodeRegion;
    private NativeArray<TestDriveLatticeJobs.Beam> beams;
    private NativeArray<float> checkpointRest;
    private NativeArray<byte> checkpointFlags;
    private NativeArray<int> order, fCount;
    private NativeArray<float3x3> fWork;
    private NativeArray<TestDriveObstacle> obstaclesPrev;
    private NativeArray<float> slotStrain, regionCrush, outputs;
    private NativeArray<byte> slotBroken;
    private NativeArray<int> groupAlive;
    private NativeArray<byte> groupDetached;
    private NativeArray<float3> regionMin, regionMax;
    private JobHandle solveHandle;
    private bool scheduled;

    // published copies (main thread)
    private readonly float[] pubCrush = new float[TestDriveLatticeJobs.RegionCount];
    private readonly Bounds[] pubBounds = new Bounds[TestDriveLatticeJobs.RegionCount];
    private readonly Bounds[] restBounds = new Bounds[TestDriveLatticeJobs.RegionCount];
    private readonly float[] pubStrain = new float[TestDriveLatticeJobs.SlotCount];
    private readonly bool[] pubBroken = new bool[TestDriveLatticeJobs.SlotCount];
    private readonly float[] eventStrain = new float[TestDriveLatticeJobs.SlotCount];
    private readonly Vector3[] slotPoint = new Vector3[TestDriveLatticeJobs.SlotCount];
    private readonly bool[] slotUsed = new bool[TestDriveLatticeJobs.SlotCount];

    // grid of the body lattice
    private float[] zPlanes, xPlanes, yPlanes;
    private int[] gridCell;       // (iz * nx + ix) * ny + iy -> cell, or the nearest kept cell
    private int nzCells, nxCells, nyCells;
    private float zFront, zRear, zFirewall, zCowl, zB, zC, zFrontAxle, zRearAxle, zCrashBox, zRearCrashBox, railY, beltY, roofY, sillY, skinX, railX;

    private struct SubGrid
    {
        public int FirstCell, Nx, Ny, Nz;
        public float3 Min, Max;
        public bool Valid;
    }
    private readonly SubGrid[] subGrids = new SubGrid[TestDriveLatticeJobs.MaxGroups];
    private readonly int[] hubNode = { -1, -1, -1, -1 }, upperNode = { -1, -1, -1, -1 }, lowerNode = { -1, -1, -1, -1 };
    private readonly Dictionary<int, byte> rendererGroups = new Dictionary<int, byte>();
    private float3 anchorRadiator, anchorFirewall, anchorEngine, anchorAPillar, anchorBPillar, anchorRoof;
    private float halfLength = 2.3f;

    // stepping
    private int substeps, baseSubsteps, steps, slowSteps, waitStrikes;
    private double solveSumMs;
    private float solveMaxMs, waitMaxMs, mainMaxMs;
    private double mainSumMs;
    private int mainSteps;
    /// <summary>Time spent in other systems' listeners (Stepped, the structure bus) this tick, excluded from our own cost.</summary>
    private long listenerTicks;
    private float3 lastVel, lastAng;
    private bool haveLast;
    private float questWindowStart;
    private int questWindowSteps;
    private float nsPerTick;

    private Coroutine repairRoutine;
    private bool resort;
    private float3 resortImpact;

    // contacts gathered between steps
    private const int MaxContacts = 32;
    private readonly ContactPoint[] contactBuffer = new ContactPoint[MaxContacts];
    private struct Seen
    {
        public Collider Collider;
        public float3 Point, Normal;
        public Vector3 WorldPoint, WorldNormal;
        public float Closing;
        public int Count;
        public bool Qualifies;
        /// <summary>Steps since PhysX last reported this contact (0: this step).</summary>
        public int Age;
    }
    /// <summary>An obstacle stays in the lattice this many steps after its contact was last reported: a contact that
    /// flickers for a step (the box pulled back with the crush) must not let the crushed nose spring out.</summary>
    private const int StickySteps = 6;
    private readonly Seen[] seen = new Seen[TestDriveLatticeJobs.MaxObstacles];
    private int seenCount;
    private bool activationPending, rolloverPending;
    private float3 pendingPoint, pendingDir;
    private float pendingSpeed;
    private readonly int[] obstacleIds = new int[TestDriveLatticeJobs.MaxObstacles];
    private readonly int[] obstacleIdsPrev = new int[TestDriveLatticeJobs.MaxObstacles];
    private readonly Transform[] obstacleCars = new Transform[TestDriveLatticeJobs.MaxObstacles];
    private readonly TestDriveObstacle[] obstacleScratch = new TestDriveObstacle[TestDriveLatticeJobs.MaxObstacles];
    private int prevObstacleCount;
    private readonly RaycastHit[] rayHits = new RaycastHit[8];
    private Action<TestDriveCrashEvent> crashHandler;
    private Action<TestDriveVehicle> repairHandler;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        all.Clear();
        solidBodies.Clear();
        activeTraffic = 0;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Register()
    {
        TestDriveCarBuilder.AddBuildStep("P2 lattice", 390, BuildStep);
    }

    private static bool QuestNow => QualitySettings.GetQualityLevel() <= 1 || Application.platform == RuntimePlatform.Android;

    // ------------------------------------------------------------------ static access

    public static TestDriveLattice Of(Transform car) => car != null && car.TryGetComponent(out TestDriveLattice l) ? l : null;

    /// <summary>The lattice-lite of a traffic or parked car (54 nodes over its solid box), built on first use.</summary>
    public static TestDriveLattice EnsureTraffic(Transform car)
    {
        if (car == null) return null;
        TestDriveLattice existing = car.GetComponent<TestDriveLattice>();
        if (existing != null) return existing;
        Transform solid = car.Find("Test Drive Solid Body");
        BoxCollider box = solid != null ? solid.GetComponent<BoxCollider>() : null;
        if (box == null) return null;
        var lattice = car.gameObject.AddComponent<TestDriveLattice>();
        lattice.BuildTraffic(box);
        return lattice;
    }

    private static void BuildStep(TestDriveCarBuildInfo info)
    {
        if (info.Root == null || info.Vehicle == null) return;
        TestDriveLattice lattice = info.Root.GetComponent<TestDriveLattice>();
        if (lattice == null) lattice = info.Root.gameObject.AddComponent<TestDriveLattice>();
        try
        {
            lattice.BuildCar(info);
        }
        catch (Exception e)
        {
            Debug.LogException(e);
        }
        TestDriveCrashPulse.Attach(info, lattice);
    }

    // ------------------------------------------------------------------ queries

    /// <summary>The cell and trilinear coordinates of a rest car-space point in a group (0 body, 1 bonnet, 2 boot, 3-6
    /// doors, 7-8 bumper covers, 9 engine; hubs have no cells). A group without its own cells falls back to the body.
    /// Points outside the lattice extrapolate from the nearest cell (u, v, w within -0.5..1.5).</summary>
    public bool Locate(float3 restCarPoint, int group, out TestDriveLatticeCoord c)
    {
        c = default;
        if (!Ready) return false;
        if (group > 0 && group < subGrids.Length && subGrids[group].Valid)
        {
            SubGrid g = subGrids[group];
            float3 size = g.Max - g.Min;
            float3 cells = new float3(g.Nx - 1, g.Ny - 1, g.Nz - 1);
            float3 f = (restCarPoint - g.Min) / math.max(size, 1e-4f) * cells;
            int ix = math.clamp((int)math.floor(f.x), 0, g.Nx - 2);
            int iy = math.clamp((int)math.floor(f.y), 0, g.Ny - 2);
            int iz = math.clamp((int)math.floor(f.z), 0, g.Nz - 2);
            int cell = g.FirstCell + (iz * (g.Nx - 1) + ix) * (g.Ny - 1) + iy;
            return Coord(cell, restCarPoint, (byte)group, out c);
        }
        if (group >= GroupHub0) return false;
        if (gridCell == null) return false;
        int bz = Interval(zPlanes, restCarPoint.z), bx = Interval(xPlanes, restCarPoint.x), by = Interval(yPlanes, restCarPoint.y);
        int bodyCell = gridCell[(bz * nxCells + bx) * nyCells + by];
        if (bodyCell < 0) return false;
        return Coord(bodyCell, restCarPoint, 0, out c);
    }

    private bool Coord(int cell, float3 p, byte group, out TestDriveLatticeCoord c)
    {
        float3 mn = CellMin[cell], mx = CellMax[cell];
        float3 uvw = math.clamp((p - mn) / math.max(mx - mn, 1e-4f), -0.5f, 1.5f);
        c = new TestDriveLatticeCoord { Cell = (ushort)cell, Uvw = new half3(uvw), Group = group };
        return true;
    }

    private static int Interval(float[] planes, float value)
    {
        int last = planes.Length - 2;
        for (int i = 0; i < last; i++)
            if (value < planes[i + 1]) return i;
        return last;
    }

    /// <summary>0 body, then 1 bonnet, 2 boot, 3-6 doors (FL, FR, RL, RR), 7-8 bumper covers, 9 engine, 10-13 hubs.</summary>
    public int GroupOf(Renderer r)
    {
        if (r == null) return 0;
        return rendererGroups.TryGetValue(r.GetInstanceID(), out byte g) ? g : 0;
    }

    /// <summary>The deformed position of a rest car-space point (body group).</summary>
    public float3 Evaluate(float3 restCarPoint)
    {
        if (!Locate(restCarPoint, 0, out TestDriveLatticeCoord c)) return restCarPoint;
        return Evaluate(c);
    }

    public float3 Evaluate(TestDriveLatticeCoord c)
    {
        int o = c.Cell * 8;
        float3 uvw = c.Uvw;
        float3 r = float3.zero;
        for (int k = 0; k < 8; k++)
        {
            float wx = (k & 1) != 0 ? uvw.x : 1f - uvw.x;
            float wy = (k & 2) != 0 ? uvw.y : 1f - uvw.y;
            float wz = (k & 4) != 0 ? uvw.z : 1f - uvw.z;
            r += wx * wy * wz * Nodes[CellCorners[o + k]];
        }
        return r;
    }

    /// <summary>The deformation gradient (current over rest) at a rest car-space point (body group).</summary>
    public float3x3 Gradient(float3 restCarPoint)
    {
        if (!Locate(restCarPoint, 0, out TestDriveLatticeCoord c)) return float3x3.identity;
        return Gradient(c);
    }

    public float3x3 Gradient(TestDriveLatticeCoord c)
    {
        int o = c.Cell * 8;
        float3 uvw = c.Uvw;
        float3 size = math.max(CellMax[c.Cell] - CellMin[c.Cell], 1e-4f);
        float3 du = float3.zero, dv = float3.zero, dw = float3.zero;
        for (int k = 0; k < 8; k++)
        {
            float3 p = Nodes[CellCorners[o + k]];
            float sx = (k & 1) != 0 ? 1f : -1f, sy = (k & 2) != 0 ? 1f : -1f, sz = (k & 4) != 0 ? 1f : -1f;
            float wx = (k & 1) != 0 ? uvw.x : 1f - uvw.x;
            float wy = (k & 2) != 0 ? uvw.y : 1f - uvw.y;
            float wz = (k & 4) != 0 ? uvw.z : 1f - uvw.z;
            du += sx * wy * wz * p;
            dv += wx * sy * wz * p;
            dw += wx * wy * sz * p;
        }
        return new float3x3(du / size.x, dv / size.y, dw / size.z);
    }

    /// <summary>The rotation (polar part of the gradient) at a rest car-space point.</summary>
    public quaternion Rotation(float3 restCarPoint) => PolarRotation(Gradient(restCarPoint));

    public static quaternion PolarRotation(float3x3 f)
    {
        float3x3 r = f;
        for (int i = 0; i < 6; i++)
        {
            float det = math.determinant(r);
            if (math.abs(det) < 1e-8f) return quaternion.identity;
            r = 0.5f * (r + math.transpose(math.inverse(r)));
        }
        return math.normalizesafe(new quaternion(math.orthonormalize(r)));
    }

    /// <summary>The current car-space AABB of the region's body nodes.</summary>
    public Bounds RegionBounds(TestDriveRegion r) => pubBounds[(int)r];

    /// <summary>The region's rest AABB.</summary>
    public Bounds RestRegionBounds(TestDriveRegion r) => restBounds[(int)r];

    /// <summary>The deepest inward displacement of the region's body nodes, m (front: back along -z, sides: toward the
    /// centre line, roof: down).</summary>
    public float Crush(TestDriveRegion r) => pubCrush[(int)r];

    public bool Broken(TestDriveMember m, int index)
    {
        int s = TestDriveLatticeJobs.SlotOf(m, index);
        if (pubBroken[s]) return true;
        // Doors and wheels: the second hinge or the lower arm sits at index + 4.
        if ((m == TestDriveMember.DoorHinge || m == TestDriveMember.SuspensionArm) && index < 4)
            return pubBroken[TestDriveLatticeJobs.SlotOf(m, index + 4)];
        return false;
    }

    public float Strain(TestDriveMember m, int index)
    {
        float s = pubStrain[TestDriveLatticeJobs.SlotOf(m, index)];
        if ((m == TestDriveMember.DoorHinge || m == TestDriveMember.SuspensionArm) && index < 4)
            s = Mathf.Max(s, pubStrain[TestDriveLatticeJobs.SlotOf(m, index + 4)]);
        return s;
    }

    /// <summary>Wheel 0-3 (FL, FR, RL, RR): toe (degrees, positive turns right), camber (degrees, top outward
    /// positive) and setback (m, positive = pushed back), from the hub and its two joints.</summary>
    public void WheelGeometry(int wheel, out float toeDeg, out float camberDeg, out float setback)
    {
        toeDeg = camberDeg = setback = 0f;
        if (!Ready || wheel < 0 || wheel > 3 || hubNode[wheel] < 0) return;
        float3 h = Nodes[hubNode[wheel]], u = Nodes[upperNode[wheel]], l = Nodes[lowerNode[wheel]];
        float3 h0 = RestNodes[hubNode[wheel]], u0 = RestNodes[upperNode[wheel]], l0 = RestNodes[lowerNode[wheel]];
        float3 axle = h - 0.5f * (u + l), axle0 = h0 - 0.5f * (u0 + l0);
        float yaw = math.atan2(axle.x, axle.z), yaw0 = math.atan2(axle0.x, axle0.z);
        toeDeg = math.degrees(WrapPi(yaw - yaw0));
        float outward = h0.x < 0f ? -1f : 1f;
        float3 k = u - l, k0 = u0 - l0;
        float c = math.atan2(k.x * outward, k.y), c0 = math.atan2(k0.x * outward, k0.y);
        camberDeg = -math.degrees(WrapPi(c - c0));
        setback = h0.z - h.z;
    }

    private static float WrapPi(float a)
    {
        while (a > math.PI) a -= 2f * math.PI;
        while (a < -math.PI) a += 2f * math.PI;
        return a;
    }

    /// <summary>Inward displacement (m) at 'Radiator', 'Firewall', 'Engine', 'APillarTop', 'BPillar' or 'Roof'.</summary>
    public float Intrusion(string anchor)
    {
        if (!Ready || anchor == null) return 0f;
        switch (anchor)
        {
            case "Radiator": return anchorRadiator.z - EvaluateAny(anchorRadiator, 0).z;
            case "Firewall": return anchorFirewall.z - EvaluateAny(anchorFirewall, 0).z;
            case "Engine":
                return anchorEngine.z - EvaluateAny(anchorEngine, subGrids[GroupEngine].Valid ? GroupEngine : 0).z;
            case "APillarTop": return math.length(EvaluateAny(anchorAPillar, 0) - anchorAPillar);
            case "BPillar": return EvaluateAny(anchorBPillar, 0).x - anchorBPillar.x;
            case "Roof": return anchorRoof.y - EvaluateAny(anchorRoof, 0).y;
            default: return 0f;
        }
    }

    /// <summary>Where the anchor moved to: its displacement under the current lattice added to the anchor (an anchor outside
    /// every kept cell is extrapolated from the nearest one, so the rest evaluation is subtracted, not assumed exact).</summary>
    private float3 EvaluateAny(float3 rest, int group)
    {
        if (!Locate(rest, group, out TestDriveLatticeCoord c)) return rest;
        return rest + EvaluateWith(c, Nodes) - EvaluateWith(c, RestNodes);
    }

    private float3 EvaluateWith(TestDriveLatticeCoord c, NativeArray<float3> nodes)
    {
        int o = c.Cell * 8;
        float3 uvw = c.Uvw;
        float3 r = float3.zero;
        for (int k = 0; k < 8; k++)
        {
            float wx = (k & 1) != 0 ? uvw.x : 1f - uvw.x;
            float wy = (k & 2) != 0 ? uvw.y : 1f - uvw.y;
            float wz = (k & 4) != 0 ? uvw.z : 1f - uvw.z;
            r += wx * wy * wz * nodes[CellCorners[o + k]];
        }
        return r;
    }

    /// <summary>The other car of obstacle i in <see cref="Obstacles"/>, or null.</summary>
    public Transform ObstacleCar(int i) => i >= 0 && i < ObstacleCount ? obstacleCars[i] : null;

    public string Describe()
    {
        if (!Ready) return "lattice not built";
        return "nodes " + nodeCount + ", beams " + beamCount + ", cells " + cellCount + ", substeps " + baseSubsteps +
               (quest ? " (Quest)" : "") + ", activations " + Activations + ", rollbacks " + Rollbacks + ", crush NL " + F(pubCrush[0]) +
               " NR " + F(pubCrush[1]) + " core " + F(pubCrush[2]) + " TL " + F(pubCrush[3]) + " TR " + F(pubCrush[4]) + " cabin " +
               F(pubCrush[5]) + " roof " + F(pubCrush[6]) + ", intrusion radiator " + F(Intrusion("Radiator")) + " firewall " +
               F(Intrusion("Firewall")) + " engine " + F(Intrusion("Engine")) + ", last impact " + F(LastImpactSpeed) + " m/s: steps " +
               steps + ", solve mean " + F(LastSolveMeanMs) + " max " + F(LastSolveMaxMs) + " ms, wait max " + F(LastWaitMaxMs) +
               " ms, max node speed " + F(MaxNodeSpeedThisImpact) + " m/s, setup " + F(SetupMs) + " ms";
    }

    private static string F(float f) => f.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------ build: test car

    private struct Station
    {
        public float Z;
        public int Kind;
        public int Priority;
    }

    private const int StFront = 0, StBeam = 1, StCrashBox = 2, StRail = 3, StFrontAxle = 4, StStrut = 5, StFirewall = 6, StCowl = 7, StB = 8,
        StC = 9, StRearAxle = 10, StRearCrashBox = 11, StRearBeam = 12, StRear = 13;

    // build scratch
    private List<float3> bPos;
    private List<float> bMass;
    private List<byte> bFlags, bGroup, bRegion;
    private List<float> bRadius;
    private List<TestDriveLatticeJobs.Beam> bBeams;
    private HashSet<long> bPairs;
    private List<int> bCells;
    private List<byte> bCellGroup;
    private List<float3> bCellMin, bCellMax;
    private int[] bodyNodeOf; // grid node index -> node
    private List<int3> bodyGridOf; // node -> grid coord (body nodes only, else -1)

    private void BeginBuild()
    {
        bPos = new List<float3>(512);
        bMass = new List<float>(512);
        bFlags = new List<byte>(512);
        bGroup = new List<byte>(512);
        bRegion = new List<byte>(512);
        bRadius = new List<float>(512);
        bBeams = new List<TestDriveLatticeJobs.Beam>(4096);
        bPairs = new HashSet<long>();
        bCells = new List<int>(2048);
        bCellGroup = new List<byte>(256);
        bCellMin = new List<float3>(256);
        bCellMax = new List<float3>(256);
        bodyGridOf = new List<int3>(512);
    }

    private int AddNode(float3 p, float mass, byte group, byte flags = 0, float r = NodeRadius)
    {
        bPos.Add(p);
        bMass.Add(mass);
        bFlags.Add(flags);
        bGroup.Add(group);
        bRegion.Add(255);
        bRadius.Add(r);
        bodyGridOf.Add(new int3(-1, -1, -1));
        return bPos.Count - 1;
    }

    private bool AddBeam(int a, int b, TestDriveMember member, int index, float fy, float breakLimit, byte flags, float yieldStrain = 0.01f,
        bool dedupe = true)
    {
        if (a == b || a < 0 || b < 0) return false;
        if (dedupe)
        {
            long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
            if (!bPairs.Add(key)) return false;
        }
        float l = math.distance(bPos[a], bPos[b]);
        if (l < 1e-4f) return false;
        int slot = TestDriveLatticeJobs.SlotOf(member, index);
        float strength = (flags & TestDriveLatticeJobs.FlagAttachment) != 0 ? breakLimit : fy;
        bBeams.Add(new TestDriveLatticeJobs.Beam
        {
            Nodes = new int2(a, b),
            Rest = l,
            Rest0 = l,
            Compliance = yieldStrain * l / math.max(strength, 1f),
            Fy = fy,
            BreakLimit = breakLimit,
            Class = (byte)member,
            Flags = flags,
            Slot = (ushort)slot
        });
        if (!slotUsed[slot])
        {
            slotUsed[slot] = true;
            slotPoint[slot] = 0.5f * (bPos[a] + bPos[b]);
        }
        return true;
    }

    private void AddCell(int[] corners8, byte group)
    {
        float3 mn = new float3(float.MaxValue), mx = new float3(float.MinValue);
        for (int k = 0; k < 8; k++)
        {
            bCells.Add(corners8[k]);
            mn = math.min(mn, bPos[corners8[k]]);
            mx = math.max(mx, bPos[corners8[k]]);
        }
        bCellGroup.Add(group);
        bCellMin.Add(mn);
        bCellMax.Add(mx);
    }

    /// <summary>The 28 beams of a hex (12 edges, 12 face diagonals, 4 body diagonals), deduplicated.</summary>
    private void CellBeams(int[] c, Func<int, int, (TestDriveMember, int, float)> classify, bool singleFaceDiagonal)
    {
        for (int a = 0; a < 8; a++)
        for (int b = a + 1; b < 8; b++)
        {
            int diff = a ^ b;
            int bits = (diff & 1) + ((diff >> 1) & 1) + ((diff >> 2) & 1);
            if (bits == 2 && singleFaceDiagonal)
            {
                // keep one diagonal per face: the one through the face's lowest corner
                int faceBase = a & b;
                if (a != faceBase && b != faceBase) continue;
            }
            (TestDriveMember m, int idx, float fy) = classify(c[a], c[b]);
            AddBeam(c[a], c[b], m, idx, fy, 1e12f, 0);
        }
    }

    private void BuildCar(TestDriveCarBuildInfo info)
    {
        float t0 = Time.realtimeSinceStartup;
        Release();
        vehicle = info.Vehicle;
        body = vehicle.Body;
        IsTraffic = false;
        quest = QuestNow;
        TestDriveCarProfile profile = vehicle.Profile;
        Template = TestDriveLatticeTemplate.For(profile != null ? profile.Key : "Generic");
        halfLength = vehicle.HalfLength;
        string carName = profile != null ? profile.Key : name;
        var log = new System.Text.StringBuilder(512);

        zFront = info.Body.max.z;
        zRear = info.Body.min.z;
        zFrontAxle = info.FrontZ;
        zRearAxle = info.RearZ;
        skinX = Mathf.Max(0.5f, vehicle.HalfWidth);
        float width = skinX * 2f;
        railX = Mathf.Min(0.5f, 0.28f * width);
        sillY = info.WheelRadius * 0.62f;
        beltY = info.BeltY > 0f ? info.BeltY : info.Body.max.y * 0.6f;
        railY = Mathf.Clamp(0.45f, sillY + 0.1f, beltY - 0.1f);
        roofY = info.Body.max.y;
        zFirewall = zFrontAxle - 0.55f;
        zCrashBox = zFront - 0.30f;
        zRearCrashBox = zRear + 0.30f;

        // The cowl: the windscreen's lower edge.
        zCowl = float.NaN;
        if (TryPane(info.Root, "windscreen", out Bounds ws)) zCowl = ws.max.z;
        if (float.IsNaN(zCowl)) zCowl = GlassCowl(info);
        if (float.IsNaN(zCowl)) zCowl = zFirewall - 0.2f;
        zCowl = Mathf.Clamp(zCowl, zRearAxle + 1.0f, zFirewall);

        // The B pillar: the driver door's rear edge, or the cowl minus the door length.
        zB = float.NaN;
        // (the door builder's marker keeps the station it was tuned with once the doors took their real length and pieces)
        Transform structureRear = info.Root.Find(TestDriveCarBuilder.StructureRearName);
        if (structureRear != null) zB = structureRear.localPosition.z;
        else if (vehicle.DoorHinge != null && DoorBox(info.Root, vehicle.DoorHinge, out Bounds door)) zB = door.min.z;
        if (float.IsNaN(zB)) zB = zCowl - (profile != null ? profile.DoorLength : 1.1f);
        zB = Mathf.Clamp(zB, zRearAxle + 0.45f, zCowl - 0.5f);
        zC = Mathf.Lerp(zRearAxle, zB, 0.4f);

        // The Concept: snap the stations to its own structural members.
        Bounds v6 = default;
        bool hasV6 = false;
        float3 radiatorCentre = float3.zero;
        bool hasRadiator = false;
        if (Template.Key == "Concept") SnapConcept(info, log, ref v6, ref hasV6, ref radiatorCentre, ref hasRadiator);

        // z stations (rear first)
        var stations = new List<Station>
        {
            new Station { Z = zFront, Kind = StFront, Priority = 9 },
            new Station { Z = zFront - 0.12f, Kind = StBeam, Priority = 5 },
            new Station { Z = zCrashBox, Kind = StCrashBox, Priority = 6 },
            new Station { Z = zFrontAxle, Kind = StFrontAxle, Priority = 8 },
            new Station { Z = zFrontAxle - 0.25f, Kind = StStrut, Priority = 3 },
            new Station { Z = zFirewall, Kind = StFirewall, Priority = 8 },
            new Station { Z = zCowl, Kind = StCowl, Priority = 7 },
            new Station { Z = zB, Kind = StB, Priority = 7 },
            new Station { Z = zC, Kind = StC, Priority = 6 },
            new Station { Z = zRearAxle, Kind = StRearAxle, Priority = 8 },
            new Station { Z = zRearCrashBox, Kind = StRearCrashBox, Priority = 6 },
            new Station { Z = zRear + 0.12f, Kind = StRearBeam, Priority = quest ? 0 : 5 },
            new Station { Z = zRear, Kind = StRear, Priority = 9 }
        };
        int railStations = quest ? 1 : 2;
        for (int i = 1; i <= railStations; i++)
            stations.Add(new Station { Z = Mathf.Lerp(zCrashBox, zFrontAxle, i / (railStations + 1f)), Kind = StRail, Priority = 2 });
        // Quest: the rear bumper beam station goes (the node budget)
        if (quest) stations.RemoveAll(st => st.Kind == StRearBeam);
        // desktop: a mid-door station when the cabin span would make one long cell
        if (!quest && zCowl - zB > 0.9f) stations.Add(new Station { Z = 0.5f * (zCowl + zB), Kind = StRail + 100, Priority = 1 });
        stations.Sort((a, b) => a.Z.CompareTo(b.Z));
        var merged = new List<Station>();
        foreach (Station s in stations)
        {
            if (merged.Count > 0 && s.Z - merged[merged.Count - 1].Z < 0.08f)
            {
                if (s.Priority > merged[merged.Count - 1].Priority) merged[merged.Count - 1] = s;
                continue;
            }
            merged.Add(s);
        }
        zPlanes = new float[merged.Count];
        var kinds = new int[merged.Count];
        for (int i = 0; i < merged.Count; i++) { zPlanes[i] = merged[i].Z; kinds[i] = merged[i].Kind; }
        // stations that merged away resolve to the nearest kept plane
        zFirewall = Nearest(zPlanes, zFirewall);
        zCowl = Nearest(zPlanes, zCowl);
        zB = Nearest(zPlanes, zB);
        zC = Nearest(zPlanes, zC);
        zCrashBox = Nearest(zPlanes, zCrashBox);
        zRearCrashBox = Nearest(zPlanes, zRearCrashBox);
        float zFrontAxleK = Nearest(zPlanes, zFrontAxle), zRearAxleK = Nearest(zPlanes, zRearAxle);

        xPlanes = new[] { -skinX, -railX, 0f, railX, skinX };
        float midGlass = 0.5f * (beltY + roofY);
        yPlanes = quest ? new[] { sillY, railY, beltY, roofY } : new[] { sillY, railY, beltY, midGlass, roofY };
        int beltIndex = 2, roofIndex = yPlanes.Length - 1;

        BeginBuild();
        int nz = zPlanes.Length, nx = xPlanes.Length, ny = yPlanes.Length;
        nzCells = nz - 1; nxCells = nx - 1; nyCells = ny - 1;
        bodyNodeOf = new int[nz * nx * ny];
        for (int i = 0; i < bodyNodeOf.Length; i++) bodyNodeOf[i] = -1;
        gridCell = new int[nzCells * nxCells * nyCells];
        var cellKept = new bool[gridCell.Length];
        int kept = 0;
        for (int iz = 0; iz < nzCells; iz++)
        for (int ix = 0; ix < nxCells; ix++)
        for (int iy = 0; iy < nyCells; iy++)
        {
            float zLo = zPlanes[iz], zHi = zPlanes[iz + 1];
            // Above the belt only the cabin span (cowl to C pillar) has structure; the bonnet and boot are sub-lattices.
            bool keep = iy < beltIndex || (zLo >= zC - 1e-3f && zHi <= zCowl + 1e-3f);
            cellKept[(iz * nxCells + ix) * nyCells + iy] = keep;
            if (keep) kept++;
        }

        // body nodes
        int[] corners = new int[8];
        for (int iz = 0; iz < nzCells; iz++)
        for (int ix = 0; ix < nxCells; ix++)
        for (int iy = 0; iy < nyCells; iy++)
        {
            if (!cellKept[(iz * nxCells + ix) * nyCells + iy]) continue;
            for (int k = 0; k < 8; k++)
            {
                int gx = ix + (k & 1), gy = iy + ((k >> 1) & 1), gz = iz + ((k >> 2) & 1);
                int gi = (gz * nx + gx) * ny + gy;
                if (bodyNodeOf[gi] < 0)
                {
                    float3 p = new float3(xPlanes[gx], yPlanes[gy], zPlanes[gz]);
                    int node = AddNode(p, 0f, GroupBody);
                    bodyGridOf[node] = new int3(gz, gx, gy);
                    bodyNodeOf[gi] = node;
                    bRegion[node] = BodyRegion(p, gy == roofIndex);
                }
                corners[k] = bodyNodeOf[gi];
            }
        }
        // body cells and beams
        bool singleDiag = false;
        for (int pass = 0; pass < 2; pass++)
        {
            bCells.Clear(); bCellGroup.Clear(); bCellMin.Clear(); bCellMax.Clear(); bBeams.Clear(); bPairs.Clear();
            Array.Clear(slotUsed, 0, slotUsed.Length);
            for (int iz = 0; iz < nzCells; iz++)
            for (int ix = 0; ix < nxCells; ix++)
            for (int iy = 0; iy < nyCells; iy++)
            {
                int gc = (iz * nxCells + ix) * nyCells + iy;
                if (!cellKept[gc]) { gridCell[gc] = -1; continue; }
                for (int k = 0; k < 8; k++)
                {
                    int gx = ix + (k & 1), gy = iy + ((k >> 1) & 1), gz = iz + ((k >> 2) & 1);
                    corners[k] = bodyNodeOf[(gz * nx + gx) * ny + gy];
                }
                gridCell[gc] = bCellGroup.Count;
                AddCell(corners, GroupBody);
                CellBeams(corners, (a, b) => ClassifyBody(a, b, beltIndex, roofIndex, zFrontAxleK, zRearAxleK, kinds), singleDiag);
            }
            int budget = quest ? 1500 : 3000;
            if (bBeams.Count <= budget || singleDiag) break;
            singleDiag = true;
        }
        // dropped grid slots resolve to the nearest kept cell
        FillNearestCells(cellKept);

        // body masses by cell volume
        int bodyNodes = bPos.Count;
        float bodyMass = (profile != null ? profile.Mass : 1500f);
        float partsMass = 0f;

        // sub-lattices, in order of importance, while the node budget lasts (hubs and the engine are always built)
        int bonnetCols = quest ? 3 : 5, bonnetRows = quest ? 3 : 4, cols = quest ? 4 : 7;
        int room = (quest ? 250 : 400) - bPos.Count - 12 - (Template.HasEngine ? 8 : 0);
        TestDriveCarParts parts = info.Root.GetComponent<TestDriveCarParts>();
        TestDriveCarParts.Part hood = parts != null ? parts.Find(TestDriveCarParts.Kind.Hood) : null;
        if (hood != null && PartBox(hood, out Bounds hb) && room >= bonnetRows * bonnetCols * 2)
        {
            partsMass += 15f;
            room -= bonnetRows * bonnetCols * 2;
            BuildBonnet(hb, bonnetRows, bonnetCols, quest);
            MapRenderers(hood.node, GroupBonnet);
        }
        int doorNodes = quest ? 12 : 24;
        if (vehicle.DoorHinge != null && DoorBox(info.Root, vehicle.DoorHinge, out Bounds db) && room >= doorNodes)
        {
            partsMass += 25f;
            room -= doorNodes;
            BuildDoor(db, quest);
            MapRenderers(vehicle.DoorHinge, GroupDoor0);
        }
        TestDriveCarParts.Part fb = parts != null ? parts.Find(TestDriveCarParts.Kind.FrontBumper) : null;
        if (fb != null && PartBox(fb, out Bounds fbb) && room >= cols * 4)
        {
            partsMass += 4f;
            room -= cols * 4;
            BuildBumper(fbb, GroupBumperFront, cols, true);
            MapRenderers(fb.node, GroupBumperFront);
        }
        TestDriveCarParts.Part boot = parts != null ? parts.Find(TestDriveCarParts.Kind.Boot) : null;
        if (boot != null && PartBox(boot, out Bounds bb) && room >= 24)
        {
            partsMass += 12f;
            room -= 24;
            BuildBoot(bb);
            MapRenderers(boot.node, GroupBoot);
        }
        TestDriveCarParts.Part rb = parts != null ? parts.Find(TestDriveCarParts.Kind.RearBumper) : null;
        if (rb != null && PartBox(rb, out Bounds rbb) && room >= cols * 4)
        {
            partsMass += 4f;
            room -= cols * 4;
            BuildBumper(rbb, GroupBumperRear, cols, false);
            MapRenderers(rb.node, GroupBumperRear);
        }

        // hubs
        BuildHubs(info, zFrontAxleK, zRearAxleK);
        partsMass += 100f;

        // engine
        float engineMass = 0f;
        if (Template.HasEngine)
        {
            Bounds eb;
            if (Template.EngineFromModel && hasV6) eb = v6;
            else
            {
                float front = zFrontAxle - Template.EngineFrontFromAxle;
                eb = new Bounds();
                eb.SetMinMax(new Vector3(-Template.EngineWidth * 0.5f, Template.EngineBottom, front - Template.EngineLength),
                    new Vector3(Template.EngineWidth * 0.5f, Mathf.Min(Template.EngineTop, beltY - 0.05f), front));
            }
            // keep the block ahead of the firewall and behind the nose
            Vector3 emin = eb.min, emax = eb.max;
            if (emin.z < zFirewall + 0.05f) emin.z = zFirewall + 0.05f;
            if (emax.z > zFront - 0.02f) emax.z = zFront - 0.02f;
            if (emax.z - emin.z < 0.2f) emin.z = emax.z - 0.2f;
            eb.SetMinMax(emin, emax);
            engineMass = Template.EngineMass;
            BuildEngine(eb, engineMass, kinds);
            partsMass += engineMass;
            if (hasV6)
            {
                EngineGap = zFront - v6.max.z;
                log.Append(" V6 box z ").Append(F(v6.min.z)).Append("..").Append(F(v6.max.z)).Append(", its gap to the nose ").Append(F(EngineGap)).Append(" m;");
            }
            anchorEngine = eb.center;
        }
        else anchorEngine = new float3(0f, railY, zFirewall);

        float floorPack = Template.FloorPackMass;
        float spread = Mathf.Max(100f, bodyMass - partsMass - floorPack);
        SpreadBodyMass(bodyNodes, spread, floorPack);

        // anchors
        anchorRadiator = hasRadiator ? radiatorCentre : new float3(0f, railY, zCrashBox);
        anchorFirewall = new float3(0f, railY, zFirewall);
        anchorAPillar = new float3(-skinX, roofY, zCowl);
        anchorBPillar = new float3(-skinX, beltY, zB);
        anchorRoof = new float3(0f, roofY, 0.5f * (zCowl + zC));

        // wheel renderers to the hub groups
        for (int i = 0; i < vehicle.Wheels.Count; i++)
        {
            TestDriveVehicle.WheelState w = vehicle.Wheels[i];
            if (w.rig == null || w.rig.steer == null) continue;
            int wi = (w.front ? 0 : 2) + (w.left ? 0 : 1);
            MapRenderers(w.rig.steer, (byte)(GroupHub0 + wi));
        }

        if (conceptMembers != null) LogConceptSnaps(info.Root, log);
        conceptMembers = null;
        conceptRoot = null;
        Allocate(quest ? 4 : 8);
        SetupMs = (Time.realtimeSinceStartup - t0) * 1000f;
        Ready = true;
        Subscribe();
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        var z = new System.Text.StringBuilder();
        for (int i = 0; i < zPlanes.Length; i++) z.Append(i == 0 ? "" : " ").Append(F(zPlanes[i]));
        Debug.Log("[Test Drive] Lattice " + carName + ": nodes " + nodeCount + ", beams " + beamCount + ", cells " + cellCount +
                  (quest ? " (Quest budget 250/2000)" : " (desktop budget 400/4000)") + ", substeps " + baseSubsteps + "; stations z " + z +
                  "; firewall " + F(zFirewall) + ", cowl " + F(zCowl) + ", B " + F(zB) + ", C " + F(zC) + "; x " + F(railX) + "/" + F(skinX) +
                  ", y " + F(sillY) + "/" + F(railY) + "/" + F(beltY) + "/" + F(roofY) + "; sub-lattices:" + SubSummary() + ";" + log +
                  " setup " + F(SetupMs) + " ms, " + (NativeBytes() / 1024) + " KiB");
#endif
    }

    private string SubSummary()
    {
        string s = "";
        string[] names = { "body", "bonnet", "boot", "door FL", "door FR", "door RL", "door RR", "front cover", "rear cover", "engine" };
        for (int g = 1; g < names.Length; g++)
            if (subGrids[g].Valid) s += " " + names[g] + " " + subGrids[g].Nx + "x" + subGrids[g].Ny + "x" + subGrids[g].Nz;
        int hubs = 0;
        for (int w = 0; w < 4; w++) if (hubNode[w] >= 0) hubs++;
        return s + ", " + hubs + " hubs";
    }

    private static float Nearest(float[] planes, float z)
    {
        float best = planes[0];
        for (int i = 1; i < planes.Length; i++) if (Mathf.Abs(planes[i] - z) < Mathf.Abs(best - z)) best = planes[i];
        return best;
    }

    private byte BodyRegion(float3 p, bool roof)
    {
        if (p.z > zFirewall + 1e-3f) return (byte)(p.x < 0f ? TestDriveRegion.NoseLeft : TestDriveRegion.NoseRight);
        if (p.z < zRearAxle - 1e-3f) return (byte)(p.x < 0f ? TestDriveRegion.TailLeft : TestDriveRegion.TailRight);
        if (roof) return (byte)TestDriveRegion.Roof;
        if (p.y > beltY + 1e-3f) return (byte)TestDriveRegion.Cabin;
        return (byte)TestDriveRegion.Core;
    }

    private (TestDriveMember, int, float) ClassifyBody(int a, int b, int beltIndex, int roofIndex, float zFrontAxleK, float zRearAxleK, int[] kinds)
    {
        int3 ga = bodyGridOf[a], gb = bodyGridOf[b];
        float3 pa = bPos[a], pb = bPos[b];
        float3 m = 0.5f * (pa + pb);
        int side = m.x < 0f ? 0 : 1;
        bool sameZ = ga.x == gb.x;
        int iyMax = math.max(ga.z, gb.z), iyMin = math.min(ga.z, gb.z);
        bool railLine = (ga.y == 1 || ga.y == 3) && ga.y == gb.y;
        bool skin = (ga.y == 0 || ga.y == 4) && ga.y == gb.y;
        bool low = iyMax <= 1;
        float scale = Template.FyScale;
        TestDriveMember member;
        float fy;
        int index = side;
        if (sameZ && Mathf.Abs(m.z - zFirewall) < 1e-3f) { member = TestDriveMember.Frame; fy = 1.2e6f; }
        else if (m.z > zFirewall)
        {
            if (low && railLine)
            {
                if (m.z > zCrashBox) { member = TestDriveMember.CrashBox; fy = 135e3f; }
                else
                {
                    member = TestDriveMember.FrontRail;
                    float t = Mathf.Clamp01((zCrashBox - m.z) / Mathf.Max(0.1f, zCrashBox - zFirewall));
                    fy = Mathf.Lerp(200e3f, 350e3f, t);
                    // trigger rows: the segment that starts at a rail station folds first
                    float front = math.max(pa.z, pb.z);
                    int iz = Array.IndexOf(zPlanes, front);
                    if (!sameZ && iz >= 0 && (kinds[iz] == StRail || kinds[iz] == StCrashBox)) fy *= 0.6f;
                }
            }
            else if (low && m.z > zCrashBox) { member = TestDriveMember.CrashBox; fy = 135e3f; index = 2 + side; }
            else if (!low && iyMax <= beltIndex && skin) { member = TestDriveMember.Apron; fy = 60e3f; }
            else { member = TestDriveMember.Body; fy = 50e3f; index = 0; }
        }
        else if (m.z < zRearAxleK)
        {
            if (low && railLine)
            {
                if (m.z < zRearCrashBox) { member = TestDriveMember.CrashBox; fy = 135e3f * 0.85f; index = 4 + side; }
                else
                {
                    member = TestDriveMember.RearRail;
                    float t = Mathf.Clamp01((m.z - zRearCrashBox) / Mathf.Max(0.1f, zRearAxleK - zRearCrashBox));
                    fy = Mathf.Lerp(200e3f, 350e3f, t) * 0.85f;
                }
            }
            else if (low && m.z < zRearCrashBox) { member = TestDriveMember.CrashBox; fy = 135e3f * 0.85f; index = 6 + side; }
            else if (iyMax == 0) { member = TestDriveMember.Frame; fy = 1.2e6f; index = 0; }
            else { member = TestDriveMember.Body; fy = 50e3f; index = 0; }
        }
        else
        {
            // cabin span: firewall to rear axle
            if (iyMax == 0) { member = skin ? TestDriveMember.Sill : TestDriveMember.Frame; fy = 1.2e6f; if (!skin) index = 0; }
            else if (low && skin) { member = TestDriveMember.Sill; fy = 1.2e6f; }
            else if (low && ga.y == 2 && gb.y == 2) { member = TestDriveMember.Frame; fy = 1.2e6f; index = 0; }
            else if (iyMin == roofIndex) { member = TestDriveMember.RoofRail; fy = 40e3f; index = skin ? side : 2; }
            else if (skin && iyMin >= beltIndex && m.z <= zCowl && m.z >= zCowl - 0.6f && (sameZ || (ga.z != gb.z && !sameZ)))
            {
                member = TestDriveMember.APillar;
                bool axis = (sameZ ? 0 : 1) + (ga.z != gb.z ? 1 : 0) + (ga.y != gb.y ? 1 : 0) == 1;
                fy = axis ? 150e3f : 30e3f;
                if (!(sameZ && Mathf.Abs(m.z - zCowl) < 1e-3f) && axis && ga.z == gb.z) { member = TestDriveMember.RoofRail; fy = 40e3f; }
            }
            else if (skin && sameZ && Mathf.Abs(m.z - zB) < 1e-3f) { member = TestDriveMember.BPillar; fy = 150e3f * Template.BPillarScale; }
            else if (skin && sameZ && Mathf.Abs(m.z - zC) < 1e-3f && iyMax >= 1) { member = TestDriveMember.CPillar; fy = 80e3f; }
            else if (skin && iyMax <= beltIndex && m.z < zCowl && m.z > zB) { member = TestDriveMember.DoorBeam; fy = 40e3f; index = side; }
            else if (skin && iyMax <= beltIndex && m.z < zB && m.z > zC) { member = TestDriveMember.DoorBeam; fy = 40e3f; index = 2 + side; }
            else { member = TestDriveMember.Body; fy = 50e3f; index = 0; }
        }
        return (member, index, fy * scale);
    }

    private void FillNearestCells(bool[] cellKept)
    {
        for (int iz = 0; iz < nzCells; iz++)
        for (int ix = 0; ix < nxCells; ix++)
        for (int iy = 0; iy < nyCells; iy++)
        {
            int gc = (iz * nxCells + ix) * nyCells + iy;
            if (cellKept[gc]) continue;
            int best = -1, bestD = int.MaxValue;
            for (int jz = 0; jz < nzCells; jz++)
            for (int jx = 0; jx < nxCells; jx++)
            for (int jy = 0; jy < nyCells; jy++)
            {
                int gj = (jz * nxCells + jx) * nyCells + jy;
                if (!cellKept[gj]) continue;
                int d = (jz - iz) * (jz - iz) * 4 + (jx - ix) * (jx - ix) * 4 + (jy - iy) * (jy - iy);
                if (d < bestD) { bestD = d; best = gridCell[gj]; }
            }
            gridCell[gc] = best;
        }
    }

    private void SpreadBodyMass(int bodyNodes, float mass, float floorPack)
    {
        var share = new float[bodyNodes];
        float total = 0f;
        int cells = bCellGroup.Count;
        for (int c = 0; c < cells; c++)
        {
            if (bCellGroup[c] != GroupBody) continue;
            float3 s = bCellMax[c] - bCellMin[c];
            float vol = math.max(1e-4f, s.x * s.y * s.z);
            for (int k = 0; k < 8; k++)
            {
                int n = bCells[c * 8 + k];
                if (n < bodyNodes) { share[n] += vol / 8f; total += vol / 8f; }
            }
        }
        int floorNodes = 0;
        if (floorPack > 0f)
            for (int i = 0; i < bodyNodes; i++)
                if (bodyGridOf[i].z == 0 && bPos[i].z < zFirewall && bPos[i].z > zRearAxle) floorNodes++;
        for (int i = 0; i < bodyNodes; i++)
        {
            float mi = total > 0f ? mass * (0.5f * share[i] / total + 0.5f / bodyNodes) : mass / bodyNodes;
            if (floorNodes > 0 && bodyGridOf[i].z == 0 && bPos[i].z < zFirewall && bPos[i].z > zRearAxle) mi += floorPack / floorNodes;
            bMass[i] = math.max(0.5f, mi);
        }
    }

    // ---- sub-lattices

    private int[] BoxGrid(Bounds b, int nx, int ny, int nz, byte group, float mass, TestDriveMember member, float fy, float yieldStrain,
        byte beamFlags, Func<float3, float3, float> fyScale, int memberIndex = 0)
    {
        int first = bPos.Count;
        float3 mn = b.min, mx = b.max;
        var ids = new int[nx * ny * nz];
        int count = nx * ny * nz;
        for (int iz = 0; iz < nz; iz++)
        for (int iy = 0; iy < ny; iy++)
        for (int ix = 0; ix < nx; ix++)
        {
            float3 t = new float3(nx > 1 ? ix / (nx - 1f) : 0.5f, ny > 1 ? iy / (ny - 1f) : 0.5f, nz > 1 ? iz / (nz - 1f) : 0.5f);
            ids[(iz * ny + iy) * nx + ix] = AddNode(math.lerp(mn, mx, t), mass / count, group);
        }
        var sg = new SubGrid { FirstCell = bCellGroup.Count, Nx = nx, Ny = ny, Nz = nz, Min = mn, Max = mx, Valid = true };
        int[] c = new int[8];
        // cells ordered (iz * (nx-1) + ix) * (ny-1) + iy, as Locate expects
        for (int iz = 0; iz < nz - 1; iz++)
        for (int ix = 0; ix < nx - 1; ix++)
        for (int iy = 0; iy < ny - 1; iy++)
        {
            for (int k = 0; k < 8; k++)
                c[k] = ids[((iz + ((k >> 2) & 1)) * ny + iy + ((k >> 1) & 1)) * nx + ix + (k & 1)];
            AddCell(c, group);
            for (int a = 0; a < 8; a++)
            for (int bb = a + 1; bb < 8; bb++)
            {
                float f = fy * (fyScale != null ? fyScale(bPos[c[a]], bPos[c[bb]]) : 1f);
                AddBeam(c[a], c[bb], member, memberIndex, f, 1e12f, beamFlags, yieldStrain);
            }
        }
        subGrids[group] = sg;
        return ids;
    }

    private static Bounds Thick(Bounds b, int axis, float min)
    {
        Vector3 s = b.size;
        if (s[axis] < min) { s[axis] = min; b.size = s; }
        return b;
    }

    private void BuildBonnet(Bounds b, int rows, int cols, bool q)
    {
        b = Thick(b, 1, 0.05f);
        float zLen = b.size.z, z0 = b.min.z;
        int[] ids = BoxGrid(b, rows, 2, cols, GroupBonnet, 15f, TestDriveMember.BonnetSheet, 4e3f, 0.01f, 0,
            (pa, pb) =>
            {
                // crease rows at 1/3 and 2/3 of the length
                float lo = math.min(pa.z, pb.z), hi = math.max(pa.z, pb.z);
                float c1 = z0 + zLen / 3f, c2 = z0 + zLen * 2f / 3f;
                return (lo < c1 && hi > c1) || (lo < c2 && hi > c2) ? 0.6f : 1f;
            });
        int nx = rows, ny = 2, nz = cols;
        // hinges at the rear corners, latch at the front centre (bottom layer)
        Attach(ids[(0 * ny + 0) * nx + 0], TestDriveMember.BonnetHinge, 0, 15e3f);
        Attach(ids[(0 * ny + 0) * nx + nx - 1], TestDriveMember.BonnetHinge, 1, 15e3f);
        Attach(ids[((nz - 1) * ny + 0) * nx + nx / 2], TestDriveMember.BonnetLatch, 0, 12e3f);
    }

    private void BuildBoot(Bounds b)
    {
        b = Thick(b, 1, 0.05f);
        int nx = 4, ny = 2, nz = 3;
        int[] ids = BoxGrid(b, nx, ny, nz, GroupBoot, 12f, TestDriveMember.BootSheet, 4e3f, 0.01f, 0, null);
        // hinges at the front corners (near the rear window), latch at the rear centre
        Attach(ids[((nz - 1) * ny + 0) * nx + 0], TestDriveMember.BootLatch, 1, 15e3f);
        Attach(ids[((nz - 1) * ny + 0) * nx + nx - 1], TestDriveMember.BootLatch, 2, 15e3f);
        Attach(ids[(0 * ny + 0) * nx + nx / 2], TestDriveMember.BootLatch, 0, 12e3f);
    }

    private void BuildBumper(Bounds b, byte group, int cols, bool front)
    {
        b = Thick(b, 2, 0.06f);
        b = Thick(b, 1, 0.1f);
        int nx = cols, ny = 2, nz = 2;
        int[] ids = BoxGrid(b, nx, ny, nz, group, 4f, TestDriveMember.BumperCover, 3e3f, 0.08f,
            TestDriveLatticeJobs.FlagBreakable | TestDriveLatticeJobs.FlagTear30, null, front ? 0 : 1);
        // clips on the back face: the top row and the bottom row's ends and centre
        int back = front ? 0 : nz - 1;
        int baseIndex = front ? 0 : 8;
        int clip = 0;
        for (int ix = 0; ix < nx && clip < 8; ix++) Attach(ids[(back * ny + 1) * nx + ix], TestDriveMember.BumperClip, baseIndex + clip++, 3e3f);
        if (clip < 8) Attach(ids[(back * ny + 0) * nx + nx / 2], TestDriveMember.BumperClip, baseIndex + clip++, 3e3f);
    }

    private void BuildDoor(Bounds b, bool q)
    {
        b = Thick(b, 0, 0.08f);
        int nx = 2, ny = q ? 2 : 3, nz = q ? 3 : 4;
        int[] ids = BoxGrid(b, nx, ny, nz, GroupDoor0, 25f, TestDriveMember.DoorBeam, 40e3f * Template.FyScale, 0.01f, 0, null);
        int inner = b.center.x < 0f ? nx - 1 : 0;
        // hinges on the front edge, upper and lower; the latch on the rear edge, middle
        Attach(ids[((nz - 1) * ny + ny - 1) * nx + inner], TestDriveMember.DoorHinge, 0, 25e3f);
        Attach(ids[((nz - 1) * ny + 0) * nx + inner], TestDriveMember.DoorHinge, 4, 25e3f);
        Attach(ids[(0 * ny + ny / 2) * nx + inner], TestDriveMember.DoorLatch, 0, 10e3f);
    }

    /// <summary>An attachment point: beams from a panel node to its 4 nearest body nodes, breaking together.</summary>
    private void Attach(int node, TestDriveMember member, int index, float breakLimit)
    {
        var near = NearestBody(bPos[node], 4, -1);
        byte flags = TestDriveLatticeJobs.FlagAttachment | TestDriveLatticeJobs.FlagBreakable;
        for (int i = 0; i < near.Count; i++) AddBeam(node, near[i], member, index, 1e12f, breakLimit, flags, 0.01f, false);
    }

    private List<int> NearestBody(float3 p, int count, float maxDist)
    {
        var list = new List<int>(count);
        var dist = new List<float>(count);
        for (int i = 0; i < bPos.Count; i++)
        {
            if (bGroup[i] != GroupBody) continue;
            float d = math.distancesq(bPos[i], p);
            if (maxDist > 0f && d > maxDist * maxDist) continue;
            int at = dist.Count;
            while (at > 0 && dist[at - 1] > d) at--;
            if (at >= count) continue;
            list.Insert(at, i);
            dist.Insert(at, d);
            if (list.Count > count) { list.RemoveAt(count); dist.RemoveAt(count); }
        }
        return list;
    }

    private void BuildHubs(TestDriveCarBuildInfo info, float zFrontAxleK, float zRearAxleK)
    {
        for (int w = 0; w < 4; w++) hubNode[w] = upperNode[w] = lowerNode[w] = -1;
        var hubs = new float3[4];
        var have = new bool[4];
        for (int i = 0; i < vehicle.Wheels.Count; i++)
        {
            TestDriveVehicle.WheelState ws = vehicle.Wheels[i];
            int wi = (ws.front ? 0 : 2) + (ws.left ? 0 : 1);
            if (have[wi]) continue;
            float3 hub;
            if (ws.rig != null) hub = ws.rig.hub;
            else hub = new float3((ws.left ? -1f : 1f) * info.Track * 0.5f, info.WheelRadius, ws.front ? info.FrontZ : info.RearZ);
            hubs[wi] = hub;
            have[wi] = true;
        }
        for (int wi = 0; wi < 4; wi++)
        {
            if (!have[wi])
                hubs[wi] = new float3((wi % 2 == 0 ? -1f : 1f) * info.Track * 0.5f, info.WheelRadius, wi < 2 ? info.FrontZ : info.RearZ);
            float3 hub = hubs[wi];
            float inboard = hub.x < 0f ? 1f : -1f;
            byte g = (byte)(GroupHub0 + wi);
            // the tyre as a sphere, trimmed so it reaches no further out than the tyre's own sidewall past the body side
            float hubRadius = Mathf.Min(info.WheelRadius, Mathf.Max(0.12f, skinX - Mathf.Abs(hub.x) + 0.12f));
            int h = AddNode(hub, 15f, g, TestDriveLatticeJobs.NodeHub, hubRadius);
            int u = AddNode(hub + new float3(0.10f * inboard, 0.25f, 0f), 5f, g);
            int l = AddNode(hub + new float3(0.15f * inboard, -0.10f, 0f), 5f, g);
            hubNode[wi] = h; upperNode[wi] = u; lowerNode[wi] = l;
            AddBeam(h, u, TestDriveMember.Frame, 0, 1e12f, 1e12f, 0, 1e-4f);
            AddBeam(h, l, TestDriveMember.Frame, 0, 1e12f, 1e12f, 0, 1e-4f);
            AddBeam(u, l, TestDriveMember.Frame, 0, 1e12f, 1e12f, 0, 1e-4f);
            byte flags = TestDriveLatticeJobs.FlagBreakable | TestDriveLatticeJobs.FlagAttachment | TestDriveLatticeJobs.FlagArm;
            foreach (int n in NearestBody(bPos[u], 3, -1)) AddBeam(u, n, TestDriveMember.SuspensionArm, wi, 25e3f, 45e3f, flags);
            foreach (int n in NearestBody(bPos[l], 3, -1)) AddBeam(l, n, TestDriveMember.SuspensionArm, wi + 4, 25e3f, 45e3f, flags);
        }
    }

    private void BuildEngine(Bounds eb, float mass, int[] kinds)
    {
        int[] ids = BoxGrid(eb, 2, 2, 2, GroupEngine, mass, TestDriveMember.Frame, 1.2e6f, 1e-3f, 0, null);
        // ids index (iz * 2 + iy) * 2 + ix
        byte mountFlags = TestDriveLatticeJobs.FlagBreakable | TestDriveLatticeJobs.FlagAttachment;
        int frontLeftBottom = ids[(1 * 2 + 0) * 2 + 0], frontRightBottom = ids[(1 * 2 + 0) * 2 + 1], rearLeftBottom = ids[(0 * 2 + 0) * 2 + 0];
        int mi = 0;
        foreach (int corner in new[] { frontLeftBottom, frontRightBottom, rearLeftBottom })
        {
            foreach (int n in NearestBody(bPos[corner], 3, -1)) AddBeam(corner, n, TestDriveMember.EngineMount, mi, 15e3f, 30e3f, mountFlags);
            mi++;
        }
        // gap struts: front corners to the nearest station plane ahead, rear corners to the firewall
        float front = eb.max.z, rear = eb.min.z;
        float ahead = float.NaN;
        for (int i = 0; i < zPlanes.Length; i++) if (zPlanes[i] > front + 0.02f) { ahead = zPlanes[i]; break; }
        int strut = 0;
        for (int k = 0; k < 8; k++)
        {
            int iz = (k >> 2) & 1, iy = (k >> 1) & 1, ix = k & 1;
            int corner = ids[(iz * 2 + iy) * 2 + ix];
            float3 p = bPos[corner];
            float planeZ = iz == 1 ? ahead : zFirewall;
            if (float.IsNaN(planeZ)) continue;
            int target = NearestOnPlane(p, planeZ);
            if (target < 0) continue;
            float fy = iz == 1 ? 1e12f : 200e3f;
            int count = bBeams.Count;
            if (AddBeam(corner, target, TestDriveMember.GapStrut, strut, fy, 1e12f, TestDriveLatticeJobs.FlagGapStrut, 0f, false))
            {
                TestDriveLatticeJobs.Beam b = bBeams[count];
                b.Rest = b.Rest0 = 0.03f;
                b.Compliance = 0f;
                bBeams[count] = b;
            }
            strut++;
        }
        // floor stops: compression-only struts from the bottom corners to the body nodes below, so an engine whose mounts
        // tore does not sink through the floor of the lattice
        for (int k = 0; k < 8; k++)
        {
            int iz = (k >> 2) & 1, iy = (k >> 1) & 1, ix = k & 1;
            if (iy != 0) continue;
            int corner = ids[(iz * 2 + iy) * 2 + ix];
            float3 p = bPos[corner];
            int below = -1;
            float bestD = float.MaxValue;
            for (int i = 0; i < bPos.Count; i++)
            {
                if (bGroup[i] != GroupBody || bPos[i].y > p.y - 0.04f) continue;
                float d = math.lengthsq(bPos[i].xz - p.xz);
                if (d < bestD) { bestD = d; below = i; }
            }
            if (below < 0) continue;
            float len = math.distance(bPos[below], p);
            int count = bBeams.Count;
            if (AddBeam(corner, below, TestDriveMember.GapStrut, strut, 1e12f, 1e12f, TestDriveLatticeJobs.FlagGapStrut, 0f, false))
            {
                TestDriveLatticeJobs.Beam b = bBeams[count];
                b.Rest = b.Rest0 = len * 0.97f;
                b.Compliance = 0f;
                bBeams[count] = b;
            }
            strut++;
        }
    }

    private int NearestOnPlane(float3 p, float z)
    {
        int best = -1;
        float bestD = float.MaxValue;
        for (int i = 0; i < bPos.Count; i++)
        {
            if (bGroup[i] != GroupBody || Mathf.Abs(bPos[i].z - z) > 1e-3f) continue;
            float d = math.lengthsq(bPos[i].xy - p.xy);
            if (d < bestD) { bestD = d; best = i; }
        }
        return best;
    }

    private void MapRenderers(Transform node, byte group)
    {
        if (node == null) return;
        foreach (Renderer r in node.GetComponentsInChildren<Renderer>(true)) rendererGroups[r.GetInstanceID()] = group;
    }

    private bool PartBox(TestDriveCarParts.Part part, out Bounds b)
    {
        b = part.localBox;
        if (b.size.sqrMagnitude < 1e-6f) return false;
        b.center += part.origin;
        return true;
    }

    private static bool DoorBox(Transform root, Transform hinge, out Bounds b)
    {
        b = default;
        bool any = false;
        foreach (MeshFilter mf in hinge.GetComponentsInChildren<MeshFilter>(true))
        {
            if (mf.sharedMesh == null) continue;
            Bounds mb = CarBounds(root, mf.transform, mf.sharedMesh.bounds);
            if (!any) { b = mb; any = true; } else b.Encapsulate(mb);
        }
        return any && b.size.z > 0.3f;
    }

    private static Bounds CarBounds(Transform root, Transform t, Bounds local)
    {
        Matrix4x4 m = root.worldToLocalMatrix * t.localToWorldMatrix;
        Vector3 c = local.center, e = local.extents;
        Bounds r = new Bounds(m.MultiplyPoint3x4(c), Vector3.zero);
        for (int i = 0; i < 8; i++)
        {
            Vector3 p = c + new Vector3((i & 1) != 0 ? e.x : -e.x, (i & 2) != 0 ? e.y : -e.y, (i & 4) != 0 ? e.z : -e.z);
            r.Encapsulate(m.MultiplyPoint3x4(p));
        }
        return r;
    }

    private static bool TryPane(Transform root, string pane, out Bounds b)
    {
        b = default;
        Component glass = root.GetComponent("TestDriveCarGlass");
        if (glass == null) return false;
        System.Reflection.MethodInfo m = glass.GetType().GetMethod("TryGetPane", new[] { typeof(string), typeof(Bounds).MakeByRefType() });
        if (m == null) return false;
        object[] args = { pane, null };
        bool ok = (bool)m.Invoke(glass, args);
        if (ok) b = (Bounds)args[1];
        return ok && b.size.sqrMagnitude > 1e-4f;
    }

    private float GlassCowl(TestDriveCarBuildInfo info)
    {
        float eyeZ = vehicle.EyeAnchor != null ? info.Root.InverseTransformPoint(vehicle.EyeAnchor.position).z : zFrontAxle - 1.2f;
        float best = float.NaN;
        if (info.BodyRenderers == null) return best;
        foreach (MeshRenderer r in info.BodyRenderers)
        {
            if (r == null) continue;
            bool glassy = Glassy(r.name);
            if (!glassy)
                foreach (Material m in r.sharedMaterials)
                    if (m != null && Glassy(m.name)) { glassy = true; break; }
            if (!glassy) continue;
            MeshFilter mf = r.GetComponent<MeshFilter>();
            if (mf == null || mf.sharedMesh == null) continue;
            Bounds b = CarBounds(info.Root, r.transform, mf.sharedMesh.bounds);
            if (b.center.z < eyeZ || b.max.z > zFrontAxle || b.size.x < 0.6f) continue;
            if (float.IsNaN(best) || b.max.z > best) best = b.max.z;
        }
        return best;
    }

    private static bool Glassy(string n)
    {
        if (string.IsNullOrEmpty(n)) return false;
        return n.IndexOf("windscreen", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("windshield", StringComparison.OrdinalIgnoreCase) >= 0 ||
               n.IndexOf("glass", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private void SnapConcept(TestDriveCarBuildInfo info, System.Text.StringBuilder log, ref Bounds v6, ref bool hasV6, ref float3 radiator,
        ref bool hasRadiator)
    {
        Transform[] all = info.Model.GetComponentsInChildren<Transform>(true);
        conceptRoot = info.Root;
        conceptMembers = all;
        hasV6 = MemberBounds(info.Root, all, "V6", true, out v6);
        hasRadiator = MemberBounds(info.Root, all, "Radiator Module", true, out Bounds rad);
        if (hasRadiator) radiator = rad.center;
        log.Append(" Concept snaps:");
        List<Bounds> tubes = Leaves("A-pillar tube"), bPillars = Leaves("B-Pillar Reinforcement"), sills = Leaves("sill");
        if (tubes.Count > 0)
        {
            float z = 0f;
            foreach (Bounds b in tubes) z += b.max.z;
            zCowl = z / tubes.Count;
            log.Append(" cowl to the A-pillar tube ends ").Append(F(zCowl)).Append(';');
        }
        else if (MemberBounds(info.Root, all, "Cross-Car Beam", true, out Bounds ccb)) { zCowl = ccb.center.z; log.Append(" cowl to the cross-car beam ").Append(F(zCowl)).Append(';'); }
        if (bPillars.Count > 0)
        {
            float z = 0f;
            foreach (Bounds b in bPillars) z += b.center.z;
            zB = z / bPillars.Count;
            log.Append(" B to the B-pillar reinforcements ").Append(F(zB)).Append(';');
        }
        if (sills.Count > 0)
        {
            // the line (|x|, y) nearest to every sill member at once (inner and outer members side by side): the
            // middle of the gap between the intervals, or any point they all share
            float loX = float.MinValue, hiX = float.MaxValue, loY = float.MinValue, hiY = float.MaxValue;
            foreach (Bounds b in sills)
            {
                float a = b.center.x < 0f ? -b.max.x : b.min.x, c = b.center.x < 0f ? -b.min.x : b.max.x;
                loX = Mathf.Max(loX, a); hiX = Mathf.Min(hiX, c);
                loY = Mathf.Max(loY, b.min.y); hiY = Mathf.Min(hiY, b.max.y);
            }
            skinX = Mathf.Max(0.5f, 0.5f * (loX + hiX));
            sillY = 0.5f * (loY + hiY);
            log.Append(" sill line to y ").Append(F(sillY)).Append(", x ").Append(F(skinX)).Append(';');
        }
        zC = Mathf.Lerp(zRearAxle, zB, 0.4f);
    }

    private Transform[] conceptMembers;
    private Transform conceptRoot;

    private static string Key(string n)
    {
        var sb = new System.Text.StringBuilder(n.Length);
        foreach (char ch in n) if (char.IsLetterOrDigit(ch)) sb.Append(char.ToLowerInvariant(ch));
        return sb.ToString();
    }

    /// <summary>Car-space bounds of each mesh under a transform whose name contains the key (letters and digits only,
    /// case ignored): one entry per named member.</summary>
    private List<Bounds> Leaves(string key)
    {
        var list = new List<Bounds>();
        if (conceptMembers == null) return list;
        string k = Key(key);
        foreach (Transform t in conceptMembers)
        {
            if (t == null || !Key(t.name).Contains(k)) continue;
            // the innermost named transform: skip groups whose children carry the name too
            bool namedChild = false;
            for (int i = 0; i < t.childCount && !namedChild; i++) namedChild = Key(t.GetChild(i).name).Contains(k);
            if (namedChild) continue;
            if (MemberBounds(conceptRoot, new[] { t }, t.name, true, out Bounds b)) list.Add(b);
        }
        return list;
    }

    private void LogConceptSnaps(Transform root, System.Text.StringBuilder log)
    {
        if (conceptMembers == null) return;
        string[] names = { "A-pillar tube", "B-Pillar Reinforcement", "sill", "Floor Rail", "Front Subframe", "Strut tower", "Cross-Car Beam", "Overhead Bow",
            "Rear Crash Box", "Rear Impact Beam" };
        foreach (string n in names)
        {
            List<Bounds> leaves = Leaves(n);
            if (leaves.Count == 0) { log.Append(' ').Append(n).Append(" not found;"); continue; }
            float worst = 0f;
            foreach (Bounds b in leaves)
            {
                float e;
                switch (n)
                {
                    case "A-pillar tube": e = Mathf.Abs(b.max.z - Nearest(zPlanes, b.max.z)); break;
                    case "sill":
                    {
                        // the sill node line (x = +-skin, y = sill plane) against the member's box
                        float lx = b.center.x < 0f ? -skinX : skinX;
                        float dx = Mathf.Max(0f, Mathf.Max(b.min.x - lx, lx - b.max.x));
                        float dy = Mathf.Max(0f, Mathf.Max(b.min.y - yPlanes[0], yPlanes[0] - b.max.y));
                        e = Mathf.Sqrt(dx * dx + dy * dy);
                        break;
                    }
                    case "Floor Rail":
                    {
                        float lx = Nearest(xPlanes, b.center.x);
                        e = Mathf.Max(0f, Mathf.Max(b.min.x - lx, lx - b.max.x));
                        break;
                    }
                    case "Overhead Bow": e = Mathf.Max(0f, Mathf.Max(b.min.y - roofY, roofY - b.max.y)); break;
                    default:
                    {
                        // a station plane through the member, or the gap to the nearest one
                        float z = Nearest(zPlanes, b.center.z);
                        e = Mathf.Max(0f, Mathf.Max(b.min.z - z, z - b.max.z));
                        break;
                    }
                }
                worst = Mathf.Max(worst, e);
            }
            log.Append(' ').Append(n).Append(" x").Append(leaves.Count).Append(" snap error ").Append(F(worst)).Append(" m;");
        }
    }

    /// <summary>Car-space bounds of the meshes under the transforms whose name contains <paramref name="contains"/>.</summary>
    private static bool MemberBounds(Transform root, Transform[] all, string contains, bool descendants, out Bounds b)
    {
        b = default;
        bool any = false;
        string k = Key(contains);
        foreach (Transform t in all)
        {
            if (t == null || !Key(t.name).Contains(k)) continue;
            foreach (MeshFilter mf in t.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf.sharedMesh == null) continue;
                Bounds mb = CarBounds(root, mf.transform, mf.sharedMesh.bounds);
                if (!any) { b = mb; any = true; } else b.Encapsulate(mb);
            }
        }
        return any;
    }

    // ------------------------------------------------------------------ build: traffic lattice-lite

    private void BuildTraffic(BoxCollider box)
    {
        float t0 = Time.realtimeSinceStartup;
        Release();
        IsTraffic = true;
        quest = QuestNow;
        body = GetComponent<Rigidbody>();
        if (body == null) body = GetComponentInParent<Rigidbody>();
        Template = TestDriveLatticeTemplate.For("Generic");
        Matrix4x4 m = transform.worldToLocalMatrix * box.transform.localToWorldMatrix;
        Vector3 c = m.MultiplyPoint3x4(box.center);
        Vector3 s = Vector3.Scale(box.size, box.transform.lossyScale);
        float3 mn = (float3)(Vector3)(c - s * 0.5f), mx = (float3)(Vector3)(c + s * 0.5f);
        halfLength = s.z * 0.5f;
        zFront = mx.z; zRear = mn.z;
        skinX = s.x * 0.5f; railX = skinX * 0.5f; sillY = mn.y; roofY = mx.y; beltY = Mathf.Lerp(mn.y, mx.y, 0.5f); railY = beltY;
        BeginBuild();
        const int nx = 3, ny = 3, nz = 6;
        zPlanes = new float[nz]; xPlanes = new float[nx]; yPlanes = new float[ny];
        for (int i = 0; i < nz; i++) zPlanes[i] = Mathf.Lerp(mn.z, mx.z, i / (nz - 1f));
        for (int i = 0; i < nx; i++) xPlanes[i] = Mathf.Lerp(mn.x, mx.x, i / (nx - 1f));
        for (int i = 0; i < ny; i++) yPlanes[i] = Mathf.Lerp(mn.y, mx.y, i / (ny - 1f));
        zFirewall = zPlanes[nz - 3]; zRearAxle = zPlanes[2]; zCrashBox = zPlanes[nz - 2]; zRearCrashBox = zPlanes[1];
        zCowl = zFirewall; zB = zC = 0.5f * (zFirewall + zRearAxle);
        // a kinematic traffic body keeps Unity's default 1 kg: a real car's mass then
        float mass = body != null && body.mass > 300f ? body.mass : 1300f;
        var ids = new int[nz * ny * nx];
        for (int iz = 0; iz < nz; iz++)
        for (int iy = 0; iy < ny; iy++)
        for (int ix = 0; ix < nx; ix++)
        {
            float3 p = new float3(xPlanes[ix], yPlanes[iy], zPlanes[iz]);
            int node = AddNode(p, mass / (nx * ny * nz), GroupBody);
            ids[(iz * ny + iy) * nx + ix] = node;
            bodyGridOf[node] = new int3(iz, ix, iy);
            bRegion[node] = BodyRegion(p, iy == ny - 1 && iz > 1 && iz < nz - 2);
        }
        nzCells = nz - 1; nxCells = nx - 1; nyCells = ny - 1;
        gridCell = new int[nzCells * nxCells * nyCells];
        int[] cc = new int[8];
        for (int iz = 0; iz < nz - 1; iz++)
        for (int ix = 0; ix < nx - 1; ix++)
        for (int iy = 0; iy < ny - 1; iy++)
        {
            for (int k = 0; k < 8; k++) cc[k] = ids[((iz + ((k >> 2) & 1)) * ny + iy + ((k >> 1) & 1)) * nx + ix + (k & 1)];
            gridCell[(iz * nxCells + ix) * nyCells + iy] = bCellGroup.Count;
            AddCell(cc, GroupBody);
            for (int a = 0; a < 8; a++)
            for (int b = a + 1; b < 8; b++)
            {
                float zm = 0.5f * (bPos[cc[a]].z + bPos[cc[b]].z);
                int zone = zm > zPlanes[nz - 2] || zm < zPlanes[1] ? 0 : zm > zPlanes[nz - 3] || zm < zPlanes[2] ? 1 : 2;
                bool rearSide = zm < 0.5f * (mn.z + mx.z);
                TestDriveMember mem = zone == 0 ? TestDriveMember.CrashBox : zone == 1 ? (rearSide ? TestDriveMember.RearRail : TestDriveMember.FrontRail) : TestDriveMember.Frame;
                float fy = zone == 0 ? 135e3f : zone == 1 ? 250e3f : 1.2e6f;
                AddBeam(cc[a], cc[b], mem, 0, fy, 1e12f, 0);
            }
        }
        Allocate(quest ? 4 : 8);
        SetupMs = (Time.realtimeSinceStartup - t0) * 1000f;
        Ready = true;
        Subscribe();
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        Debug.Log("[Test Drive] Lattice traffic " + name + ": nodes " + nodeCount + ", beams " + beamCount + ", cells " + cellCount +
                  ", mass " + F(mass) + " kg, setup " + F(SetupMs) + " ms");
#endif
    }

    // ------------------------------------------------------------------ native arrays

    /// <summary>Only the body's surface nodes stand for a region (its crush and its bounds): the front node of each
    /// x-y column for the nose, the rear one for the tail, the outermost of each side row for the core and the cabin, and
    /// the top of each x-z column for the roof. An interior node pushed about inside the crushed nose is not the crush.</summary>
    private void KeepSurfaceRegions()
    {
        int n = bPos.Count;
        for (int i = 0; i < n; i++)
        {
            byte r = bRegion[i];
            if (bGroup[i] != GroupBody || r >= TestDriveLatticeJobs.RegionCount) continue;
            float3 p = bPos[i];
            bool surface = true;
            for (int j = 0; j < n && surface; j++)
            {
                if (j == i || bGroup[j] != GroupBody) continue;
                float3 q = bPos[j];
                switch (r)
                {
                    case 0: case 1: surface = !(math.abs(q.x - p.x) < 1e-3f && math.abs(q.y - p.y) < 1e-3f && q.z > p.z + 1e-3f); break;
                    case 3: case 4: surface = !(math.abs(q.x - p.x) < 1e-3f && math.abs(q.y - p.y) < 1e-3f && q.z < p.z - 1e-3f); break;
                    case 6: surface = !(math.abs(q.x - p.x) < 1e-3f && math.abs(q.z - p.z) < 1e-3f && q.y > p.y + 1e-3f); break;
                    default:
                        surface = !(math.abs(q.y - p.y) < 1e-3f && math.abs(q.z - p.z) < 1e-3f && math.sign(q.x) == math.sign(p.x) &&
                                    math.abs(q.x) > math.abs(p.x) + 1e-3f);
                        break;
                }
            }
            if (!surface) bRegion[i] = 255;
        }
    }

    private void Allocate(int subs)
    {
        KeepSurfaceRegions();
        nodeCount = bPos.Count;
        beamCount = bBeams.Count;
        cellCount = bCellGroup.Count;
        baseSubsteps = substeps = subs;
        var p = Allocator.Persistent;
        RestNodes = new NativeArray<float3>(nodeCount, p);
        Nodes = new NativeArray<float3>(nodeCount, p);
        NodeF = new NativeArray<float3x3>(nodeCount, p);
        x = new NativeArray<float3>(nodeCount, p);
        xPrev = new NativeArray<float3>(nodeCount, p);
        v = new NativeArray<float3>(nodeCount, p);
        checkpointX = new NativeArray<float3>(nodeCount, p);
        invMass = new NativeArray<float>(nodeCount, p);
        radius = new NativeArray<float>(nodeCount, p);
        minRest = new NativeArray<float>(nodeCount, p);
        nodeFlags = new NativeArray<byte>(nodeCount, p);
        nodeGroup = new NativeArray<byte>(nodeCount, p);
        nodeRegion = new NativeArray<byte>(nodeCount, p);
        fWork = new NativeArray<float3x3>(nodeCount, p);
        fCount = new NativeArray<int>(nodeCount, p);
        beams = new NativeArray<TestDriveLatticeJobs.Beam>(beamCount, p);
        checkpointRest = new NativeArray<float>(beamCount, p);
        checkpointFlags = new NativeArray<byte>(beamCount, p);
        order = new NativeArray<int>(beamCount, p);
        CellCorners = new NativeArray<int>(cellCount * 8, p);
        CellMin = new NativeArray<float3>(cellCount, p);
        CellMax = new NativeArray<float3>(cellCount, p);
        tetRest = new NativeArray<float>(cellCount * 5, p);
        Obstacles = new NativeArray<TestDriveObstacle>(TestDriveLatticeJobs.MaxObstacles, p);
        obstaclesPrev = new NativeArray<TestDriveObstacle>(TestDriveLatticeJobs.MaxObstacles, p);
        slotStrain = new NativeArray<float>(TestDriveLatticeJobs.SlotCount, p);
        slotBroken = new NativeArray<byte>(TestDriveLatticeJobs.SlotCount, p);
        groupAlive = new NativeArray<int>(TestDriveLatticeJobs.MaxGroups, p);
        groupDetached = new NativeArray<byte>(TestDriveLatticeJobs.MaxGroups, p);
        regionCrush = new NativeArray<float>(TestDriveLatticeJobs.RegionCount, p);
        regionMin = new NativeArray<float3>(TestDriveLatticeJobs.RegionCount, p);
        regionMax = new NativeArray<float3>(TestDriveLatticeJobs.RegionCount, p);
        outputs = new NativeArray<float>(8, p);

        var minR = new float[nodeCount];
        for (int i = 0; i < nodeCount; i++) minR[i] = float.MaxValue;
        for (int e = 0; e < beamCount; e++)
        {
            TestDriveLatticeJobs.Beam b = bBeams[e];
            beams[e] = b;
            order[e] = e;
            if ((b.Flags & TestDriveLatticeJobs.FlagGapStrut) != 0) continue;
            minR[b.Nodes.x] = Mathf.Min(minR[b.Nodes.x], b.Rest0);
            minR[b.Nodes.y] = Mathf.Min(minR[b.Nodes.y], b.Rest0);
        }
        for (int i = 0; i < nodeCount; i++)
        {
            RestNodes[i] = bPos[i];
            Nodes[i] = bPos[i];
            x[i] = bPos[i];
            xPrev[i] = bPos[i];
            invMass[i] = bMass[i] > 0f ? 1f / bMass[i] : 0f;
            radius[i] = bRadius[i];
            minRest[i] = minR[i] < float.MaxValue ? minR[i] : 0.1f;
            nodeFlags[i] = bFlags[i];
            nodeGroup[i] = bGroup[i];
            nodeRegion[i] = bRegion[i];
            NodeF[i] = float3x3.identity;
        }
        for (int i = 0; i < bCells.Count; i++) CellCorners[i] = bCells[i];
        for (int c = 0; c < cellCount; c++)
        {
            CellMin[c] = bCellMin[c];
            CellMax[c] = bCellMax[c];
            for (int t = 0; t < 5; t++)
            {
                int4 tc = TestDriveLatticeJobs.Tet(t);
                float3 a = bPos[bCells[c * 8 + tc.x]], b = bPos[bCells[c * 8 + tc.y]], cc = bPos[bCells[c * 8 + tc.z]], d = bPos[bCells[c * 8 + tc.w]];
                tetRest[c * 5 + t] = math.dot(math.cross(b - a, cc - a), d - a) / 6f;
            }
        }
        // rest region bounds
        for (int r = 0; r < TestDriveLatticeJobs.RegionCount; r++)
        {
            bool any = false;
            Bounds bb = default;
            for (int i = 0; i < nodeCount; i++)
            {
                if (bRegion[i] != r) continue;
                if (!any) { bb = new Bounds(bPos[i], Vector3.zero); any = true; } else bb.Encapsulate(bPos[i]);
            }
            restBounds[r] = bb;
            pubBounds[r] = bb;
            pubCrush[r] = 0f;
        }
        Array.Clear(pubStrain, 0, pubStrain.Length);
        Array.Clear(pubBroken, 0, pubBroken.Length);
        Array.Clear(eventStrain, 0, eventStrain.Length);
        var ratio = ProfilerUnsafeUtility.TimestampToNanosecondsConversionRatio;
        nsPerTick = ratio.Denominator != 0 ? (float)ratio.Numerator / ratio.Denominator : 1f;

        // free the build scratch
        bPos = null; bMass = null; bFlags = null; bGroup = null; bRegion = null; bRadius = null; bBeams = null; bPairs = null;
        bCells = null; bCellGroup = null; bCellMin = null; bCellMax = null; bodyNodeOf = null;
    }

    private long NativeBytes()
    {
        long n = nodeCount, b = beamCount, c = cellCount;
        return n * (12 * 6 + 36 * 2 + 4 * 4 + 3) + b * (32 + 5 + 4) + c * (32 + 24 + 20);
    }

    private void Subscribe()
    {
        if (crashHandler == null) crashHandler = OnCrash;
        TestDriveCrashBus.Impact -= crashHandler;
        TestDriveCrashBus.Impact += crashHandler;
        if (vehicle != null)
        {
            if (repairHandler == null) repairHandler = OnRepairing;
            vehicle.Repairing -= repairHandler;
            vehicle.Repairing += repairHandler;
        }
        if (!all.Contains(this)) all.Add(this);
        if (isActiveAndEnabled && loop == null) loop = StartCoroutine(Loop());
    }

    private Coroutine loop;

    private void OnEnable()
    {
        if (Ready && loop == null) loop = StartCoroutine(Loop());
    }

    private void OnDisable()
    {
        loop = null;
        if (Active) Sleep("disabled");
    }

    private void OnDestroy()
    {
        if (crashHandler != null) TestDriveCrashBus.Impact -= crashHandler;
        if (vehicle != null && repairHandler != null) vehicle.Repairing -= repairHandler;
        all.Remove(this);
        if (Active && IsTraffic) activeTraffic = Mathf.Max(0, activeTraffic - 1);
        Release();
    }

    private void Release()
    {
        solveHandle.Complete();
        Handle.Complete();
        scheduled = false;
        Ready = false;
        Active = false;
        Dispose(ref RestNodes); Dispose(ref Nodes); Dispose(ref NodeF); Dispose(ref x); Dispose(ref xPrev); Dispose(ref v); Dispose(ref checkpointX);
        Dispose(ref invMass); Dispose(ref radius); Dispose(ref minRest); Dispose(ref nodeFlags); Dispose(ref nodeGroup); Dispose(ref nodeRegion);
        Dispose(ref fWork); Dispose(ref fCount); Dispose(ref beams); Dispose(ref checkpointRest); Dispose(ref checkpointFlags); Dispose(ref order);
        Dispose(ref CellCorners); Dispose(ref CellMin); Dispose(ref CellMax); Dispose(ref tetRest); Dispose(ref Obstacles); Dispose(ref obstaclesPrev);
        Dispose(ref slotStrain); Dispose(ref slotBroken); Dispose(ref groupAlive); Dispose(ref groupDetached); Dispose(ref regionCrush);
        Dispose(ref regionMin); Dispose(ref regionMax); Dispose(ref outputs);
        for (int g = 0; g < subGrids.Length; g++) subGrids[g] = default;
        rendererGroups.Clear();
    }

    private static void Dispose<T>(ref NativeArray<T> a) where T : struct
    {
        if (a.IsCreated) a.Dispose();
        a = default;
    }

    // ------------------------------------------------------------------ contacts and activation

    private void OnCollisionEnter(Collision collision) => Collect(collision);
    private void OnCollisionStay(Collision collision) => Collect(collision);

    private void Collect(Collision collision)
    {
        if (!Ready || body == null) return;
        Collider other = collision.collider;
        if (other == null || other.isTrigger || other is CharacterController) return;
        int count = collision.GetContacts(contactBuffer);
        if (count == 0) return;
        Transform t = transform;
        Vector3 rel = collision.relativeVelocity;
        float3 point = float3.zero, normal = float3.zero;
        Vector3 wPoint = Vector3.zero, wNormal = Vector3.zero;
        float closing = 0f;
        bool roofHit = false;
        float upY = t.up.y;
        int used = 0;
        for (int i = 0; i < count; i++)
        {
            ContactPoint c = contactBuffer[i];
            if (c.thisCollider is WheelCollider) continue;
            // a speculative point (the crush boxes report pairs up to 0.2 m out) does not activate, it only tells
            // the lattice where the obstacle is
            float cs = c.separation < TouchSeparation ? Mathf.Abs(Vector3.Dot(rel, c.normal)) : 0f;
            if (cs > closing) closing = cs;
            Vector3 lp = t.InverseTransformPoint(c.point);
            point += (float3)lp;
            normal += (float3)t.InverseTransformDirection(c.normal);
            wPoint += c.point;
            wNormal += c.normal;
            if (upY < 0.3f && lp.y > beltY && c.separation < TouchSeparation) roofHit = true;
            used++;
        }
        if (used == 0) return;
        point /= used;
        wPoint /= used;
        normal = math.normalizesafe(normal, new float3(0f, 0f, -1f));
        // orient it into the car: the car's centre of mass lies on its positive side
        float3 com = (float3)body.centerOfMass;
        if (math.dot(com - point, normal) < 0f) normal = -normal;
        wNormal = t.TransformDirection((Vector3)normal);

        Rigidbody ob = collision.rigidbody;
        bool isCar = ob != null && (ob.TryGetComponent(out TestDriveLattice _) || ob.TryGetComponent(out TestDriveVehicle _) ||
                                    IsSolidBody(other));
        bool qualifies = ob == null || ob.isKinematic || isCar || ob.mass > 150f;

        int slot = -1;
        for (int i = 0; i < seenCount; i++) if (seen[i].Collider == other) { slot = i; break; }
        if (slot < 0)
        {
            if (seenCount >= seen.Length) return;
            slot = seenCount++;
            seen[slot] = new Seen { Collider = other };
        }
        Seen s = seen[slot];
        s.Age = 0;
        s.Point = point;
        s.Normal = normal;
        s.WorldPoint = wPoint;
        s.WorldNormal = wNormal;
        s.Qualifies = qualifies && !IsGround(other, normal);
        s.Count = used;
        s.Closing = Mathf.Max(s.Closing, closing);
        seen[slot] = s;

        // a teleported car (the bench, a respawn) reports an absurd closing speed: no impact
        if (closing > MaxClosing) return;
        if ((qualifies && closing > ActivateSpeed && !IsGround(other, normal)) || roofHit)
        {
            if (!activationPending || closing > pendingSpeed)
            {
                activationPending = true;
                rolloverPending = roofHit && closing <= ActivateSpeed;
                pendingPoint = point;
                // the contact normal points out of the obstacle toward this car: into the car
                pendingDir = normal;
                pendingSpeed = closing;
            }
        }
    }

    private static readonly Dictionary<int, bool> solidBodies = new Dictionary<int, bool>();

    /// <summary>A traffic or parked car's solid box (its name read once per collider: Object.name allocates).</summary>
    internal static bool IsSolidBody(Collider c)
    {
        int id = c.GetInstanceID();
        if (solidBodies.TryGetValue(id, out bool solid)) return solid;
        solid = c.name == "Test Drive Solid Body";
        if (solidBodies.Count > 4096) solidBodies.Clear();
        solidBodies[id] = solid;
        return solid;
    }

    private bool IsGround(Collider other, float3 carNormal)
    {
        // a road or kerb under the wheels: a contact pushing the car up while it is upright
        return carNormal.y > 0.7f && transform.up.y > 0.5f && !(other is BoxCollider && other.attachedRigidbody != null);
    }

    private void OnCrash(TestDriveCrashEvent e)
    {
        if (!Ready || e.Scrape || e.Car != transform || e.DeltaV <= ActivateSpeed || Active || activationPending) return;
        Transform t = transform;
        activationPending = true;
        rolloverPending = false;
        pendingPoint = (float3)t.InverseTransformPoint(e.Point);
        pendingDir = (float3)t.InverseTransformDirection(e.Direction);
        pendingSpeed = e.DeltaV;
    }

    private void OnRepairing(TestDriveVehicle _) => RepairAll(!QuestNow);

    // ------------------------------------------------------------------ stepping

    private IEnumerator Loop()
    {
        var wait = new WaitForFixedUpdate();
        while (true)
        {
            yield return wait;
            Tick();
        }
    }

    private void Tick()
    {
        if (!Ready) return;
        long t0 = ProfilerUnsafeUtility.Timestamp;
        listenerTicks = 0;
        if (scheduled) Publish();
        if (!Active && activationPending) TryActivate();
        if (Active)
        {
            using (PrepareMarker.Auto())
            {
                GatherAndSchedule();
            }
        }
        else haveLast = false;
        activationPending = false;
        // age the contacts; while asleep nothing is kept
        int keep = 0;
        for (int i = 0; i < seenCount; i++)
        {
            Seen se = seen[i];
            se.Age++;
            se.Closing = 0f;
            if (Active && se.Collider != null && se.Age <= StickySteps) seen[keep++] = se;
        }
        for (int i = keep; i < seen.Length; i++) seen[i].Collider = null;
        seenCount = keep;
        if (Active)
        {
            float ms = (ProfilerUnsafeUtility.Timestamp - t0 - listenerTicks) * nsPerTick * 1e-6f;
            if (ms > mainMaxMs) mainMaxMs = ms;
            mainSumMs += ms;
            mainSteps++;
        }
    }

    private void TryActivate()
    {
        if (IsTraffic && activeTraffic >= (quest ? 1 : 4)) return;
        if (quest)
        {
            if (Time.time - questWindowStart > 2f) { questWindowStart = Time.time; questWindowSteps = 0; }
            if (questWindowSteps >= QuestStepsPer2s) return;
        }
        if (repairRoutine != null) { StopCoroutine(repairRoutine); repairRoutine = null; FinishRepair(); }
        Handle.Complete();
        Active = true;
        Activations++;
        if (IsTraffic) activeTraffic++;
        steps = 0;
        slowSteps = 0;
        waitStrikes = 0;
        substeps = baseSubsteps;
        solveSumMs = 0;
        solveMaxMs = waitMaxMs = mainMaxMs = 0f;
        mainSumMs = 0;
        mainSteps = 0;
        MaxNodeSpeedThisImpact = 0f;
        maxSpeedNode = -1;
        clearSteps = 0;
        haveRoad = false;
        LastImpactSpeed = pendingSpeed;
        prevObstacleCount = 0;
        haveLast = false;
        // checkpoint
        checkpointX.CopyFrom(x);
        for (int e = 0; e < beamCount; e++)
        {
            checkpointRest[e] = beams[e].Rest;
            checkpointFlags[e] = beams[e].Flags;
        }
        for (int i = 0; i < nodeCount; i++) v[i] = float3.zero;

        // the pinned set from the impact point and the direction into the car
        float3 p = pendingPoint, d = math.normalizesafe(pendingDir, new float3(0f, 0f, -1f));
        float3 ad = math.abs(d);
        int kind = rolloverPending || (ad.y > ad.x && ad.y > ad.z) ? 2 : ad.z >= ad.x ? 0 : 1;
        for (int i = 0; i < nodeCount; i++)
        {
            byte f = (byte)(nodeFlags[i] & ~TestDriveLatticeJobs.NodePinned);
            if (nodeGroup[i] == GroupBody)
            {
                float3 r = RestNodes[i];
                bool floor = r.y <= sillY + 1e-3f;
                bool sill = floor || (math.abs(r.x) >= skinX - 1e-3f && r.y <= railY + 1e-3f);
                bool pin;
                if (kind == 0) pin = (floor || sill) && math.dot(r - p, d) > 0.6f * halfLength;
                else if (kind == 1) pin = (sill && math.sign(r.x) == math.sign(d.x) && math.abs(r.x) >= skinX - 1e-3f) ||
                                          (floor && math.abs(r.x - p.x) > 0.8f);
                else pin = floor;
                if (pin) f |= TestDriveLatticeJobs.NodePinned;
            }
            nodeFlags[i] = f;
        }
        // sort the beams, nearest to the impact first
        resortImpact = p;
        resort = true;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        Debug.Log("[Test Drive] Lattice " + Label() + ": activated at " + F(pendingSpeed) + " m/s, " + (kind == 0 ? "frontal/rear" : kind == 1 ? "side" : "roof") +
                  ", impact car z " + F(p.z) + " x " + F(p.x) + ", substeps " + substeps);
#endif
    }

    /// <summary>The impact is over: no obstacle but the road for 3 steps, or 15 steps (0.17 s) since the activation.</summary>
    private bool Settling(int obstacleCount)
    {
        int real = 0;
        for (int o = 0; o < obstacleCount; o++) if (!Obstacles[o].Ground) real++;
        clearSteps = real == 0 ? clearSteps + 1 : 0;
        return clearSteps >= 3 || steps >= 15;
    }

    private const float SettleDampingPerStep = 0.7f;
    private int clearSteps;

#if UNITY_EDITOR || DEVELOPMENT_BUILD
    private static readonly bool traceSteps = System.Environment.GetEnvironmentVariable("AAC_PULSE_TRACE") == "1";

    /// <summary>Development trace: the first obstacle's face nearest the car against the lattice's outer faces.</summary>
    private void TraceStep()
    {
        string face = "none";
        for (int o = 0; o < ObstacleCount; o++)
        {
            TestDriveObstacle ob = Obstacles[o];
            if (ob.Ground) continue;
            float3 ext = math.abs(ob.Axes.c0) * ob.HalfExtents.x + math.abs(ob.Axes.c1) * ob.HalfExtents.y + math.abs(ob.Axes.c2) * ob.HalfExtents.z;
            if (ob.Kind == TestDriveObstacle.Capsule || ob.Kind == TestDriveObstacle.Sphere) ext += ob.Radius;
            face = "kind " + ob.Kind + " z " + F(ob.Centre.z - ext.z) + ".." + F(ob.Centre.z + ext.z) + " x " + F(ob.Centre.x - ext.x) + ".." + F(ob.Centre.x + ext.x);
            break;
        }
        Bounds nl = pubBounds[0], nr = pubBounds[1];
        Debug.Log("[Test Drive] Lattice trace " + Label() + " step " + steps + ": obstacles " + ObstacleCount + ", first " + face + "; nose front z " +
                  F(Mathf.Max(nl.max.z, nr.max.z)) + ", crush NL " + F(pubCrush[0]) + " NR " + F(pubCrush[1]) + ", max node speed " + F(LastMaxNodeSpeed) +
                  " (" + NodeLabel(lastSpeedNode) + "), substeps " + substeps);
    }
#endif

    /// <summary>Node speed limit for this step: 1.5 x the fastest obstacle's speed in the car frame (the crushed structure
    /// moves with what pushes it), at least 3 m/s and never above 1.5 x the impact speed. Once the car rebounds, the
    /// obstacle slows and so may the nodes: crushed nodes stop gliding on into the car.</summary>
    private float SpeedCapNow(int obstacleCount, float dt)
    {
        float fastest = 0f;
        for (int o = 0; o < obstacleCount; o++)
        {
            if (Obstacles[o].Ground) continue;
            fastest = Mathf.Max(fastest, math.distance(Obstacles[o].Centre, obstaclesPrev[o].Centre) / Mathf.Max(dt, 1e-4f));
        }
        float cap = Mathf.Max(3f, 1.5f * fastest);
        return Mathf.Clamp(Mathf.Min(cap, 1.5f * Mathf.Max(LastImpactSpeed, 2f)), 3f, 40f);
    }

    private TestDriveObstacle lastRoad;
    private bool haveRoad;

    private string NodeLabel(int i)
    {
        if (i < 0 || i >= nodeCount) return "none";
        float3 r = RestNodes[i];
        return "node " + i + " group " + nodeGroup[i] + " region " + nodeRegion[i] + " rest (" + F(r.x) + ", " + F(r.y) + ", " + F(r.z) + ")";
    }

    private string Label() => vehicle != null && vehicle.Profile != null ? vehicle.Profile.Key : name;

    private void GatherAndSchedule()
    {
        Transform t = transform;
        float dt = Time.fixedDeltaTime;
        Quaternion inv = Quaternion.Inverse(t.rotation);

        // frame
        float3 vel = body != null ? (float3)body.linearVelocity : float3.zero;
        float3 ang = body != null ? (float3)body.angularVelocity : float3.zero;
        float3 aW = haveLast ? (vel - lastVel) / dt : float3.zero;
        float3 alphaW = haveLast ? (ang - lastAng) / dt : float3.zero;
        lastVel = vel; lastAng = ang; haveLast = true;
        float amax = 60f * 9.81f;
        float al = math.length(aW);
        if (al > amax) aW *= amax / al;
        float3 aC = (float3)(inv * (Vector3)aW);
        float3 alphaC = (float3)(inv * (Vector3)alphaW);
        float3 wC = (float3)(inv * (Vector3)ang);
        float3 gC = (float3)(inv * Physics.gravity);
        float3 com = body != null ? (float3)body.centerOfMass : float3.zero;

        // obstacles: keep last step's for interpolation
        for (int i = 0; i < prevObstacleCount; i++) obstacleIdsPrev[i] = obstacleIds[i];
        int prevCount = prevObstacleCount;
        for (int i = 0; i < prevCount; i++) obstacleScratch[i] = Obstacles[i];
        int n = 0;
        for (int s = 0; s < seenCount && n < TestDriveLatticeJobs.MaxObstacles - 1; s++)
        {
            Seen se = seen[s];
            if (se.Collider == null || !se.Qualifies) continue;
            if (!ToObstacle(se, t, inv, out TestDriveObstacle o, out Transform otherCar)) continue;
            int id = se.Collider.GetInstanceID();
            Obstacles[n] = o;
            obstacleCars[n] = otherCar;
            obstacleIds[n] = id;
            // a new obstacle: where it was a step ago relative to the car, so the first step closes in at the real speed
            TestDriveObstacle prev = o;
            Rigidbody orb = se.Collider.attachedRigidbody;
            float3 relC = (float3)(inv * (Vector3)(vel - (orb != null && !orb.isKinematic ? (float3)orb.linearVelocity : float3.zero)));
            prev.Centre = o.Centre + relC * dt;
            for (int j = 0; j < prevCount; j++) if (obstacleIdsPrev[j] == id) { prev = obstacleScratch[j]; break; }
            obstaclesPrev[n] = prev;
            n++;
        }
        // the road plane, always
        if (n < TestDriveLatticeJobs.MaxObstacles && RoadPlane(t, inv, out TestDriveObstacle road))
        {
            Obstacles[n] = road;
            // the road moves in the car frame as the car pitches and dives: from last step's plane, so a dive raises
            // it over the substeps instead of flinging the low nose nodes in the first one
            obstaclesPrev[n] = haveRoad ? lastRoad : road;
            lastRoad = road;
            haveRoad = true;
            obstacleCars[n] = null;
            obstacleIds[n] = 0;
            n++;
        }
        ObstacleCount = n;
        prevObstacleCount = n;

        // never pin a node within 0.5 m of an active obstacle
        if (steps == 0)
        {
            for (int i = 0; i < nodeCount; i++)
            {
                if ((nodeFlags[i] & TestDriveLatticeJobs.NodePinned) == 0) continue;
                for (int o = 0; o < n; o++)
                {
                    TestDriveObstacle ob = Obstacles[o];
                    if (ob.Ground) continue;
                    if (TestDriveLatticeJobs.Distance(ob, ob.Centre, x[i], out float dist, out float3 _) && dist < 0.5f)
                    {
                        nodeFlags[i] = (byte)(nodeFlags[i] & ~TestDriveLatticeJobs.NodePinned);
                        break;
                    }
                }
            }
        }

        var job = new TestDriveLatticeJobs.SolveJob
        {
            X = x, XPrev = xPrev, V = v, Rest = RestNodes, InvMass = invMass, Radius = radius, MinRest = minRest,
            NodeFlags = nodeFlags, NodeGroup = nodeGroup, NodeRegion = nodeRegion, Beams = beams, Order = order,
            CellCorners = CellCorners, CellMin = CellMin, CellMax = CellMax, TetRest = tetRest,
            ObstaclesPrev = obstaclesPrev, Obstacles = Obstacles, ObstacleCount = n,
            F = fWork, FCount = fCount, SlotStrain = slotStrain, SlotBroken = slotBroken, GroupAlive = groupAlive, GroupDetached = groupDetached,
            RegionCrush = regionCrush, RegionMin = regionMin, RegionMax = regionMax, Out = outputs,
            GCar = gC, ALin = aC, AlphaAng = alphaC, Omega = wC, Com = com, Dt = dt, Substeps = substeps, Mu = 0.5f,
            Damping = Settling(n) ? Mathf.Pow(SettleDampingPerStep, 1f / Mathf.Max(1, substeps)) : 0.995f,
            SpeedCap = SpeedCapNow(n, dt),
            VolumeFloor = 1, NsPerTick = nsPerTick, Resort = resort ? 1 : 0, Impact = resortImpact
        };
        resort = false;
        solveHandle = job.Schedule();
        JobHandle.ScheduleBatchedJobs();
        scheduled = true;
        steps++;
        if (quest) questWindowSteps++;
    }

    private bool ToObstacle(Seen se, Transform car, Quaternion inv, out TestDriveObstacle o, out Transform otherCar)
    {
        o = default;
        otherCar = null;
        Collider c = se.Collider;
        Rigidbody rb = c.attachedRigidbody;
        if (rb != null && (rb.TryGetComponent(out TestDriveLattice _) || rb.TryGetComponent(out TestDriveVehicle _) || IsSolidBody(c)))
            otherCar = rb.transform;
        Transform ct = c.transform;
        Quaternion rot = inv * ct.rotation;
        Vector3 scale = ct.lossyScale;
        switch (c)
        {
            case BoxCollider _ when otherCar != null && OtherShape(otherCar, car, inv, out o):
                break;
            case BoxCollider box:
            {
                o.Kind = TestDriveObstacle.Box;
                o.Centre = (float3)car.InverseTransformPoint(ct.TransformPoint(box.center));
                o.Axes = new float3x3(rot);
                o.HalfExtents = math.abs((float3)Vector3.Scale(box.size, scale)) * 0.5f;
                break;
            }
            case SphereCollider sphere:
            {
                o.Kind = TestDriveObstacle.Sphere;
                o.Centre = (float3)car.InverseTransformPoint(ct.TransformPoint(sphere.center));
                o.Axes = float3x3.identity;
                o.Radius = sphere.radius * Mathf.Max(Mathf.Abs(scale.x), Mathf.Max(Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
                break;
            }
            case CapsuleCollider cap:
            {
                o.Kind = TestDriveObstacle.Capsule;
                o.Centre = (float3)car.InverseTransformPoint(ct.TransformPoint(cap.center));
                float3x3 r = new float3x3(rot);
                float3 axis = cap.direction == 0 ? r.c0 : cap.direction == 2 ? r.c2 : r.c1;
                float axisScale = cap.direction == 0 ? Mathf.Abs(scale.x) : cap.direction == 2 ? Mathf.Abs(scale.z) : Mathf.Abs(scale.y);
                float radScale = cap.direction == 0 ? Mathf.Max(Mathf.Abs(scale.y), Mathf.Abs(scale.z))
                    : cap.direction == 2 ? Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.y)) : Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.z));
                o.Radius = cap.radius * radScale;
                o.Axes = new float3x3(float3.zero, axis, float3.zero);
                o.HalfExtents = new float3(0f, Mathf.Max(0f, cap.height * 0.5f * axisScale - o.Radius), 0f);
                break;
            }
            case MeshCollider mesh when mesh.convex && mesh.sharedMesh != null:
            {
                Bounds lb = mesh.sharedMesh.bounds;
                o.Kind = TestDriveObstacle.Box;
                o.Centre = (float3)car.InverseTransformPoint(ct.TransformPoint(lb.center));
                o.Axes = new float3x3(rot);
                o.HalfExtents = math.abs((float3)Vector3.Scale(lb.size, scale)) * 0.5f;
                break;
            }
            default:
            {
                // a non-convex mesh or terrain: the contact plane of this step, on the obstacle's real surface (the
                // contact points of a crushing car sit inside it)
                o.Kind = TestDriveObstacle.Plane;
                o.Centre = se.Point;
                var ray = new Ray(se.WorldPoint + se.WorldNormal * 2f, -se.WorldNormal);
                if (c.Raycast(ray, out RaycastHit hit, 3f)) o.Centre = (float3)car.InverseTransformPoint(hit.point);
                o.Axes = new float3x3(float3.zero, se.Normal, float3.zero);
                break;
            }
        }
        // narrow across the impact: a pole or a bumper edge
        float3 dir = math.abs(se.Normal);
        float across;
        if (o.Kind == TestDriveObstacle.Capsule || o.Kind == TestDriveObstacle.Sphere) across = 2f * o.Radius;
        else if (o.Kind == TestDriveObstacle.Box)
        {
            float3 ext = math.abs(o.Axes.c0) * o.HalfExtents.x + math.abs(o.Axes.c1) * o.HalfExtents.y + math.abs(o.Axes.c2) * o.HalfExtents.z;
            across = dir.z >= dir.x ? 2f * ext.x : 2f * ext.z;
        }
        else across = 10f;
        o.Narrow = across < 0.6f;
        o.OtherCar = otherCar != null ? otherCar.GetInstanceID() : 0;
        return true;
    }

    /// <summary>Another car with its own lattice: its crushed body (the union of its region bounds) instead of its rigid
    /// box, so the two lattices share the overlap instead of each taking all of it.</summary>
    private static bool OtherShape(Transform otherCar, Transform car, Quaternion inv, out TestDriveObstacle o)
    {
        o = default;
        if (!otherCar.TryGetComponent(out TestDriveLattice other) || !other.Ready) return false;
        Bounds u = other.RegionBounds(TestDriveRegion.Core);
        for (int r = 0; r < TestDriveLatticeJobs.RegionCount; r++)
        {
            Bounds b = other.RegionBounds((TestDriveRegion)r);
            if (b.size.sqrMagnitude > 0f) u.Encapsulate(b);
        }
        if (u.size.sqrMagnitude < 1e-4f) return false;
        o.Kind = TestDriveObstacle.Box;
        o.Centre = (float3)car.InverseTransformPoint(otherCar.TransformPoint(u.center));
        o.Axes = new float3x3(inv * otherCar.rotation);
        o.HalfExtents = (float3)u.extents;
        return true;
    }

    private bool RoadPlane(Transform t, Quaternion inv, out TestDriveObstacle o)
    {
        o = default;
        Vector3 origin = t.position + Vector3.up * 1.5f;
        int hits = Physics.RaycastNonAlloc(origin, Vector3.down, rayHits, 6f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        float best = float.MaxValue;
        int pick = -1;
        for (int i = 0; i < hits; i++)
        {
            Collider c = rayHits[i].collider;
            if (c == null || c.isTrigger || c is CharacterController || c.transform.IsChildOf(t) || c.attachedRigidbody != null) continue;
            // the road under the wheels, not something inside the car (a seated visitor's capsule)
            if (t.InverseTransformPoint(rayHits[i].point).y > 0.3f) continue;
            if (rayHits[i].distance < best) { best = rayHits[i].distance; pick = i; }
        }
        if (pick < 0) return false;
        o.Kind = TestDriveObstacle.Plane;
        o.Ground = true;
        o.Centre = (float3)t.InverseTransformPoint(rayHits[pick].point);
        o.Axes = new float3x3(float3.zero, math.normalizesafe((float3)(inv * rayHits[pick].normal), new float3(0f, 1f, 0f)), float3.zero);
        return true;
    }

    private void Publish()
    {
        using (PublishMarker.Auto())
        {
            bool done = solveHandle.IsCompleted;
            long w0 = ProfilerUnsafeUtility.Timestamp;
            solveHandle.Complete();
            Handle.Complete();
            Handle = default;
            scheduled = false;
            float waitMs = done ? 0f : (ProfilerUnsafeUtility.Timestamp - w0) * nsPerTick * 1e-6f;
            if (waitMs > waitMaxMs) waitMaxMs = waitMs;
            if (waitMs > 0.5f)
            {
                if (++waitStrikes >= 2 && substeps > 2) { substeps = Mathf.Max(2, substeps / 2); waitStrikes = 0; }
            }
            else waitStrikes = 0;
            float solveMs = outputs[TestDriveLatticeJobs.OutSolveMs];
            solveSumMs += solveMs;
            if (solveMs > solveMaxMs) solveMaxMs = solveMs;

            if (outputs[TestDriveLatticeJobs.OutBad] != 0f)
            {
                Rollbacks++;
                x.CopyFrom(checkpointX);
                for (int e = 0; e < beamCount; e++)
                {
                    TestDriveLatticeJobs.Beam b = beams[e];
                    b.Rest = checkpointRest[e];
                    b.Flags = checkpointFlags[e];
                    beams[e] = b;
                }
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                Debug.LogWarning("[Test Drive] Lattice " + Label() + ": NaN or runaway node at step " + steps + "; restored the checkpoint and dropped the activation");
#endif
                Sleep("rollback");
                return;
            }

            Nodes.CopyFrom(x);
            NodeF.CopyFrom(fWork);
            Version++;
            PlasticWorkLastStep = outputs[TestDriveLatticeJobs.OutPlasticWork];
            float maxSpeed = outputs[TestDriveLatticeJobs.OutMaxSpeed];
            LastMaxNodeSpeed = maxSpeed;
            lastSpeedNode = (int)outputs[TestDriveLatticeJobs.OutMaxNode];
            if (maxSpeed > MaxNodeSpeedThisImpact)
            {
                MaxNodeSpeedThisImpact = maxSpeed;
                maxSpeedNode = (int)outputs[TestDriveLatticeJobs.OutMaxNode];
                maxSpeedStep = steps;
            }
            for (int r = 0; r < TestDriveLatticeJobs.RegionCount; r++)
            {
                pubCrush[r] = math.max(0f, regionCrush[r]);
                float3 mn = regionMin[r], mx = regionMax[r];
                if (mn.x <= mx.x) pubBounds[r].SetMinMax(mn, mx);
            }
            // detached panels stop moving
            for (int g = 1; g < GroupHub0 + 4; g++)
            {
                // the engine stays in the bay (it rests on its floor stops when the mounts are gone)
                if (g == GroupEngine) continue;
                bool hasNodes = subGrids[g].Valid || (g >= GroupHub0 && hubNode[g - GroupHub0] >= 0);
                if (!hasNodes || groupDetached[g] != 0 || groupAlive[g] > 0) continue;
                groupDetached[g] = 1;
                for (int i = 0; i < nodeCount; i++)
                    if (nodeGroup[i] == g) nodeFlags[i] = (byte)(nodeFlags[i] | TestDriveLatticeJobs.NodeFrozen);
            }
            long l0 = ProfilerUnsafeUtility.Timestamp;
            RaiseEvents();
            long l1 = ProfilerUnsafeUtility.Timestamp;
            TestDriveCrashPulse.Snapshot(this);
            long l2 = ProfilerUnsafeUtility.Timestamp;
            Stepped?.Invoke(this);
            listenerTicks += (l1 - l0) + (ProfilerUnsafeUtility.Timestamp - l2);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (traceSteps && steps <= 20) TraceStep();
#endif

            // sleep
            if (maxSpeed < SleepSpeed) slowSteps++; else slowSteps = 0;
            if (slowSteps >= SleepSteps) Sleep("settled");
            else if (steps >= StepCap) Sleep("step cap");
            else if (quest && questWindowSteps >= QuestStepsPer2s) Sleep("Quest step budget");
        }
    }

    private void RaiseEvents()
    {
        Transform car = transform;
        for (int s = 0; s < TestDriveLatticeJobs.SlotCount; s++)
        {
            if (!slotUsed[s]) continue;
            bool broken = slotBroken[s] != 0;
            float strain = slotStrain[s];
            bool was = pubBroken[s];
            pubStrain[s] = broken ? Mathf.Max(pubStrain[s], strain) : strain;
            pubBroken[s] = broken;
            bool raise = broken && !was;
            if (!raise && !broken && strain >= 0.03f && strain >= eventStrain[s] + 0.05f) raise = true;
            if (!raise) continue;
            eventStrain[s] = strain;
            int member = s / TestDriveLatticeJobs.SlotsPerMember, index = s % TestDriveLatticeJobs.SlotsPerMember;
            var m = (TestDriveMember)member;
            if ((m == TestDriveMember.DoorHinge || m == TestDriveMember.SuspensionArm) && index >= 4 && index < 8) index -= 4;
            TestDriveStructureBus.Raise(new TestDriveStructureEvent
            {
                Car = car, Member = m, Index = index, Broken = broken, Strain = pubStrain[s], CarPoint = slotPoint[s]
            });
        }
    }

    private void Sleep(string why)
    {
        if (!Active) return;
        Active = false;
        if (IsTraffic) activeTraffic = Mathf.Max(0, activeTraffic - 1);
        for (int i = 0; i < nodeCount; i++) v[i] = float3.zero;
        LastSolveMeanMs = steps > 0 ? (float)(solveSumMs / steps) : 0f;
        LastSolveMaxMs = solveMaxMs;
        LastWaitMaxMs = waitMaxMs;
        LastMainMaxMs = mainMaxMs;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        Debug.Log("[Test Drive] Lattice " + Label() + ": steps " + steps + ", substeps " + substeps + ", solve mean/max " + F(LastSolveMeanMs) + "/" +
                  F(LastSolveMaxMs) + " ms, wait max " + F(waitMaxMs) + " ms, main mean/max " + F(mainSteps > 0 ? (float)(mainSumMs / mainSteps) : 0f) + "/" + F(mainMaxMs) +
                  " ms (listeners excluded), nodes " + nodeCount + ", beams " +
                  beamCount + "; asleep (" + why + "); impact " + F(LastImpactSpeed) + " m/s, max node speed " + F(MaxNodeSpeedThisImpact) +
                  " m/s (" + NodeLabel(maxSpeedNode) + " at step " + maxSpeedStep + "), last step " + F(LastMaxNodeSpeed) + " m/s (" +
                  NodeLabel(lastSpeedNode) + "); crush NL " + F(pubCrush[0]) + " NR " + F(pubCrush[1]) + " core " + F(pubCrush[2]) + " TL " + F(pubCrush[3]) + " TR " +
                  F(pubCrush[4]) + " cabin " + F(pubCrush[5]) + " roof " + F(pubCrush[6]) + "; engine back " + F(Intrusion("Engine")) +
                  ", firewall " + F(Intrusion("Firewall")) + ", A-pillar top " + F(Intrusion("APillarTop")) + "; rollbacks " + Rollbacks);
#endif
    }

    // ------------------------------------------------------------------ repair and debug

    /// <summary>Rest lengths back to rest0, nodes back to rest, broken flags cleared: over 0.6 s on desktop, at once on Quest
    /// (or with animate false). The solver state is exact at once; only the published Nodes ease back.</summary>
    public void RepairAll(bool animate)
    {
        if (!Ready) return;
        solveHandle.Complete();
        Handle.Complete();
        Handle = default;
        scheduled = false;
        if (Active) Sleep("repair");
        for (int e = 0; e < beamCount; e++)
        {
            TestDriveLatticeJobs.Beam b = beams[e];
            b.Rest = b.Rest0;
            b.Flags = (byte)(b.Flags & ~(TestDriveLatticeJobs.FlagBroken | TestDriveLatticeJobs.FlagOver));
            beams[e] = b;
        }
        for (int i = 0; i < nodeCount; i++)
        {
            x[i] = RestNodes[i];
            xPrev[i] = RestNodes[i];
            v[i] = float3.zero;
            nodeFlags[i] = (byte)(nodeFlags[i] & ~(TestDriveLatticeJobs.NodeFrozen | TestDriveLatticeJobs.NodePinned));
        }
        for (int s = 0; s < TestDriveLatticeJobs.SlotCount; s++)
        {
            slotBroken[s] = 0;
            slotStrain[s] = 0f;
            pubBroken[s] = false;
            pubStrain[s] = 0f;
            eventStrain[s] = 0f;
        }
        for (int g = 0; g < TestDriveLatticeJobs.MaxGroups; g++) groupDetached[g] = 0;
        for (int r = 0; r < TestDriveLatticeJobs.RegionCount; r++)
        {
            pubCrush[r] = 0f;
            pubBounds[r] = restBounds[r];
        }
        PlasticWorkLastStep = 0f;
        ObstacleCount = 0;
        prevObstacleCount = 0;
        // contacts and an activation from before the repair (a scrape, the wall the wreck rests on) belong to the wreck:
        // they must not wake the repaired structure, which would solve and show a step of it again
        activationPending = false;
        rolloverPending = false;
        for (int i = 0; i < seenCount; i++) seen[i].Collider = null;
        seenCount = 0;
        if (repairRoutine != null) { StopCoroutine(repairRoutine); repairRoutine = null; }
        if (animate && isActiveAndEnabled) repairRoutine = StartCoroutine(RepairOver(0.6f));
        else FinishRepair();
        TestDriveCrashPulse.Snapshot(this);
    }

    private void FinishRepair()
    {
        Nodes.CopyFrom(RestNodes);
        for (int i = 0; i < nodeCount; i++) NodeF[i] = float3x3.identity;
        Version++;
        Stepped?.Invoke(this);
    }

    private IEnumerator RepairOver(float seconds)
    {
        var from = new NativeArray<float3>(Nodes, Allocator.Persistent);
        float t = 0f;
        try
        {
            while (t < seconds)
            {
                t += Time.deltaTime;
                float k = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / seconds));
                Handle.Complete();
                Handle = default;
                for (int i = 0; i < nodeCount; i++) Nodes[i] = math.lerp(from[i], RestNodes[i], k);
                RecomputeGradients();
                Version++;
                Stepped?.Invoke(this);
                if (t < seconds) yield return null;
            }
        }
        finally
        {
            from.Dispose();
        }
        repairRoutine = null;
        Handle.Complete();
        Handle = default;
        FinishRepair();
    }

    private void RecomputeGradients()
    {
        new TestDriveLatticeJobs.GradientJob { X = Nodes, CellCorners = CellCorners, CellMin = CellMin, CellMax = CellMax, F = NodeF, FCount = fCount }.Run();
    }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
    /// <summary>Moves the published nodes analytically (f of the rest position) and raises Stepped, so the skinning can be
    /// tested without the solver. The solver state is untouched; RepairAll(false) puts the nodes back.</summary>
    public void DebugDeform(Func<float3, float3> f)
    {
        if (!Ready || f == null) return;
        solveHandle.Complete();
        Handle.Complete();
        Handle = default;
        for (int i = 0; i < nodeCount; i++) Nodes[i] = f(RestNodes[i]);
        RecomputeGradients();
        Version++;

        Stepped?.Invoke(this);
    }

    private Material overlayMaterial;

    private void Update()
    {
#if ENABLE_INPUT_SYSTEM
        Keyboard k = Keyboard.current;
        if (k != null && k.f11Key.wasPressedThisFrame && !IsTraffic) ShowOverlay = !ShowOverlay;
#endif
    }

    private void OnRenderObject()
    {
        if (!ShowOverlay || !Ready) return;
        if (overlayMaterial == null)
        {
            Shader s = Shader.Find("Hidden/Internal-Colored");
            if (s == null) return;
            overlayMaterial = new Material(s) { hideFlags = HideFlags.HideAndDontSave };
            overlayMaterial.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.Always);
        }
        Handle.Complete();
        overlayMaterial.SetPass(0);
        GL.PushMatrix();
        GL.MultMatrix(transform.localToWorldMatrix);
        GL.Begin(GL.LINES);
        for (int e = 0; e < beamCount; e++)
        {
            TestDriveLatticeJobs.Beam b = beams[e];
            if ((b.Flags & TestDriveLatticeJobs.FlagBroken) != 0 || (b.Flags & TestDriveLatticeJobs.FlagGapStrut) != 0) continue;
            float yield = Mathf.Clamp01(Mathf.Abs(b.Rest / b.Rest0 - 1f) * 10f);
            Color c = Color.HSVToRGB((b.Class * 0.13f) % 1f, 0.6f, 1f);
            GL.Color(Color.Lerp(c, Color.red, yield));
            GL.Vertex((Vector3)Nodes[b.Nodes.x]);
            GL.Vertex((Vector3)Nodes[b.Nodes.y]);
        }
        GL.End();
        GL.PopMatrix();
    }
#endif
}

/// <summary>Where a rest car-space point sits in the crash lattice: the cell, the trilinear coordinates within it
/// (half precision) and the group; 12 bytes.</summary>
public struct TestDriveLatticeCoord
{
    public ushort Cell;
    public half3 Uvw;
    public byte Group;
}
