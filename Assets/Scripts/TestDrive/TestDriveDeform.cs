using System.Collections.Generic;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;
using Stopwatch = System.Diagnostics.Stopwatch;

/// <summary>
/// Plastic crash deformation of a car's body: dents from poles and other cars, an accordion crush against walls and
/// light scuffs from scrapes, with each region limited (front crumple zone 0.55 m, rear 0.45 m, sides 0.16 m, pillars
/// and roof 0.10 m, cabin 0.06 m) and the driver's eye bubble and the steering wheel kept clear.
/// On the test car it is build step 400; traffic and parked cars get one through <see cref="EnsureTraffic"/> when they
/// are hit. Setup clones every deformable mesh (the showroom and traffic meshes are shared and are never written) into
/// a mesh whose stream 0 holds 32-bit position, normal and tangent and whose stream 1 keeps every other attribute as
/// it was. An impact on the crash bus schedules a Burst job chain (<see cref="TestDriveDeformJobs"/>); LateUpdate
/// completes it and uploads only the rewritten vertex range of each mesh. Nothing runs between impacts and nothing
/// allocates per impact. <see cref="RepairAll"/> puts the rest pose back.
/// </summary>
[DisallowMultipleComponent]
public sealed class TestDriveDeform : MonoBehaviour
{
    // ------------------------------------------------------------------ tuning
    private const float FrontLimit = 0.55f, RearLimit = 0.45f, SideLimit = 0.16f, UpperLimit = 0.10f, CabinLimit = 0.06f;
    private const float DentThreshold = 2.5f, DentInterval = 0.1f, ScrapeInterval = 0.15f;
    // Depth per m/s of dv: 0.035 s against rigid things (13.9 m/s, a 50 km/h barrier hit, crushes about 0.49 m); a car
    // is soft too and takes part of the crush itself, so a car-to-car hit dents each body less for the same dv.
    private const float RigidDepthPerDv = 0.035f, CarDepthPerDv = 0.03f;
    // Real time a scheduled impact may take on the workers before LateUpdate waits for it (seconds). Time, not frames:
    // at a high frame rate a big car's 20 ms job spans many frames, and waiting for it would stall the main thread.
    private const float MaxJobSeconds = 0.12f;
    private const float ScrapeDepth = 0.004f, ScrapeCap = 0.02f, ScrapeRadius = 0.25f;
    private const float EyeBubble = 0.5f, WheelClearance = 0.25f;
    private const float SurfaceReach = 0.35f, BoundsMargin = 0.15f, GridCell = 0.2f;
    private const int QuestVertexBudget = 120000, DesktopVertexBudget = 400000;
    private const int QuestTrafficVertexBudget = 60000, DesktopTrafficVertexBudget = 150000;
    private const int QuestTrafficCars = 4, DesktopTrafficCars = 16;
    private const float RepairAnimation = 0.6f;
    private const string TrafficBoxName = "Test Drive Solid Body";

    private const MeshUpdateFlags UploadFlags = MeshUpdateFlags.DontValidateIndices | MeshUpdateFlags.DontRecalculateBounds |
                                                MeshUpdateFlags.DontNotifyMeshUsers | MeshUpdateFlags.DontResetBoneBounds;

    private static readonly ProfilerMarker ScheduleMarker = new ProfilerMarker("TestDrive.Deform.Schedule");
    private static readonly ProfilerMarker CompleteMarker = new ProfilerMarker("TestDrive.Deform.Complete");
    private static readonly ProfilerMarker UploadMarker = new ProfilerMarker("TestDrive.Deform.Upload");

    private static readonly List<TestDriveDeform> trafficCars = new List<TestDriveDeform>();
    /// <summary>Traffic deformers built in the start fade (<see cref="PrewarmTraffic"/>): never evicted by the hit budget.</summary>
    private static readonly List<TestDriveDeform> pinnedCars = new List<TestDriveDeform>();

    /// <summary>Diagnostics: run each impact's jobs on the main thread at once (still Burst) so their time can be
    /// measured on its own. The crash checks use it for one run; the game never does.</summary>
    public static bool RunJobsInline;

    // ------------------------------------------------------------------ public state

    /// <summary>Accumulated crush in metres: how far the body has been pushed in at the front, rear, left and right.</summary>
    public float CrushFront { get; private set; }
    public float CrushRear { get; private set; }
    public float CrushLeft { get; private set; }
    public float CrushRight { get; private set; }

    /// <summary>What the last applied impact did, for the crash bench and the checks.</summary>
    public struct Report
    {
        public float DeltaV;
        public TestDriveCrashClass Class;
        public bool Scrape;
        public int Kind;
        public float Depth, Radius, HalfSpan;
        public int Moved, Groups;
        public float DeepestStep, LargestDisplacement;
        /// <summary>Main-thread ms: taking the event and scheduling (ScheduleMs), completing and uploading (CompleteMs),
        /// and both (MainMs); JobMs is the jobs' own time when they ran inline, else -1.</summary>
        public float MainMs, ScheduleMs, CompleteMs, JobMs;
        /// <summary>Frame of the impact, and how many frames later its result was picked up.</summary>
        public int Frame, Frames;
    }

    public Report Last { get; private set; }
    public int AppliedImpacts { get; private set; }
    public int DeformableVertices => vertexCount;
    public int DeformableMeshes => parts.Count;
    /// <summary>Meshes left rigid that follow the body (see <see cref="Follower"/>).</summary>
    public int RigidFollowers => followers.Count;
    public int TriangleCount => triangleCount;
    public int WeldGroups => groupCount;
    public long NativeBytes { get; private set; }
    public float SetupMs { get; private set; }
    public bool Ready => ready;

    // ------------------------------------------------------------------ data

    private sealed class Part
    {
        public MeshFilter filter;
        public Mesh source, clone;
        public int firstVertex, vertexCount, floatStart, stride, priority;
        public Matrix4x4 restPose;
    }

    private readonly List<Part> parts = new List<Part>();

    /// <summary>A mesh left out of the deformation (over the vertex budget, such as the M4's lamps and trim on Quest)
    /// moves with the body as a whole: it follows the deformable vertices nearest to it at rest (its anchors), so a lamp
    /// or a grille does not stand out of a crushed nose. Only its transform moves; its mesh stays shared. See
    /// <see cref="UpdateFollowers"/> for how far it moves.</summary>
    private sealed class Follower
    {
        public Transform node, parent;
        public Vector3 restLocalPosition;
        public Quaternion restLocalRotation;
        public int anchorStart, anchorCount;
        public bool compact, owned;
        public Vector3 size;                    // car-space box at rest
        public Vector3 offset, from, applied;   // car space: the follow offset, the repair animation's start; local: what was applied
    }

    private const float AnchorReach = 0.2f, CompactPart = 0.8f, CoherentSpread = 0.35f, LeadBand = 0.15f, SpanShare = 0.25f;
    private readonly List<Follower> followers = new List<Follower>();
    private int[] anchors = System.Array.Empty<int>();

    private TestDriveVehicle vehicle;
    private bool ready, isTraffic;
    private int vertexCount, triangleCount, groupCount;
    private TestDriveDeformJobs.GridInfo grid;
    private TestDriveDeformJobs.Regions regions;
    private float middleZ;
    private bool clamps;
    private float3 eyePoint, wheelPoint;
    private BoxCollider trafficBox;
    private Vector3 trafficBoxCentre, trafficBoxSize;
    private float lastUse;

    private NativeArray<float3> restLocal, restNormal, restCar, displacement, scaleFrom, groupRestNormal;
    private NativeArray<float4> restTangent;
    private NativeArray<float> maxDepth, vertexBuffer, stats;
    private NativeArray<int> vertexMesh, vertexOffset, vertexGroup, meshStride, meshFirstVertex;
    private NativeArray<int> groupVertexStart, groupVertices, groupTriangleStart, groupTriangles, cellStart, cellVertices, groupsUpdated;
    private NativeArray<int3> triangles;
    private NativeArray<float3x3> carToMesh;
    private NativeArray<byte> meshSkip, touched, groupDirty;
    private NativeArray<int2> meshRange;
    private NativeList<int> moved, touchedList, dirtyGroups, movedGroups;

    private JobHandle handle;
    private bool inFlight, inFlightScrape;
    private int inFlightFrames;
    private float inFlightSince;
    private TestDriveDeformJobs.Impact inFlightHit;
    private Report inFlightReport;
    private long inFlightMainTicks;
    private readonly TestDriveDeformJobs.Impact[] pending = new TestDriveDeformJobs.Impact[4];
    private readonly Report[] pendingReports = new Report[4];
    private readonly long[] pendingTicks = new long[4];
    private int pendingCount;
    private float lastDent = -10f, lastScrape = -10f;
    private bool animating;
    private float animationTime;

    private static bool IsQuest => QualitySettings.GetQualityLevel() <= 1 || Application.platform == RuntimePlatform.Android;

    // ------------------------------------------------------------------ registration

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        trafficCars.Clear();
        pinnedCars.Clear();
        RunJobsInline = false;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Register()
    {
        TestDriveCarBuilder.AddBuildStep("P6 deformation", 400, BuildStep);
    }

    /// <summary>Build step 400: the test car's deformable body, set up inside the start fade.</summary>
    private static void BuildStep(TestDriveCarBuildInfo info)
    {
        if (info.Root == null) return;
        TestDriveDeform deform = info.Root.GetComponent<TestDriveDeform>();
        if (deform == null) deform = info.Root.gameObject.AddComponent<TestDriveDeform>();
        deform.SetupTestCar(info);
    }

    /// <summary>
    /// The deformer of a traffic or parked car, created on its first hit: its meshes are cloned and prepared at once
    /// (a few milliseconds). At most 4 traffic cars stay deformable on Quest and 16 on desktop; beyond that the one hit
    /// longest ago is restored to its shared meshes and released. Returns null when the car has nothing deformable.
    /// </summary>
    public static TestDriveDeform EnsureTraffic(Transform car)
    {
        if (car == null) return null;
        TestDriveDeform deform = car.GetComponent<TestDriveDeform>();
        if (deform != null)
        {
            deform.lastUse = Time.time;
            return deform.ready ? deform : null;
        }
        for (int i = trafficCars.Count - 1; i >= 0; i--)
            if (trafficCars[i] == null || !trafficCars[i].ready) trafficCars.RemoveAt(i);
        int budget = IsQuest ? QuestTrafficCars : DesktopTrafficCars;
        while (trafficCars.Count >= budget)
        {
            int oldest = 0;
            for (int i = 1; i < trafficCars.Count; i++)
                if (trafficCars[i].lastUse < trafficCars[oldest].lastUse) oldest = i;
            TestDriveDeform evicted = trafficCars[oldest];
            trafficCars.RemoveAt(oldest);
            evicted.Release();
        }
        deform = car.gameObject.AddComponent<TestDriveDeform>();
        deform.isTraffic = true;
        deform.lastUse = Time.time;
        if (!deform.SetupTraffic(car))
        {
            deform.Release();
            return null;
        }
        trafficCars.Add(deform);
        return deform;
    }

    /// <summary>
    /// Inside the start fade: the deformers of the GLB traffic cars (E30, M4, Tesla, Concept), which fill the traffic
    /// vertex budget (10-20 ms of setup each), are built now and not in the physics step of their first hit. Call after
    /// TestDriveNight has given them their lamp meshes. They stay until <see cref="ReleaseTraffic"/>.
    /// </summary>
    public static void PrewarmTraffic()
    {
        int built = 0;
        float ms = 0f;
        long bytes = 0;
        foreach (ExteriorTrafficCarAgent agent in Object.FindObjectsByType<ExteriorTrafficCarAgent>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            Transform car = agent.transform;
            if (car.GetComponent<TestDriveDeform>() != null || TestDriveLamps.KindOfModel(car) == TestDriveLamps.Kind.Unknown) continue;
            TestDriveDeform deform = car.gameObject.AddComponent<TestDriveDeform>();
            deform.isTraffic = true;
            deform.lastUse = Time.time;
            if (!deform.SetupTraffic(car))
            {
                deform.Release();
                continue;
            }
            pinnedCars.Add(deform);
            built++;
            ms += deform.SetupMs;
            bytes += deform.NativeBytes;
        }
        if (built > 0)
            Debug.Log("[Test Drive] Traffic deformers built in the start fade: " + built + " GLB cars, " + ms.ToString("0.0") + " ms, " +
                      (bytes / 1024) + " KiB native.");
    }

    /// <summary>The drive is over: every traffic or parked car gets its shared meshes back and its deformer is freed
    /// (also those of cars towed mid-drive), so a later hit clones the mesh that is actually shown (TestDriveNight swaps
    /// the traffic lamp meshes per drive). Call before TestDriveNight releases the traffic.</summary>
    public static void ReleaseTraffic()
    {
        for (int i = trafficCars.Count - 1; i >= 0; i--)
        {
            TestDriveDeform d = trafficCars[i];
            trafficCars.RemoveAt(i);
            if (d != null) d.Release();
        }
        for (int i = pinnedCars.Count - 1; i >= 0; i--)
        {
            TestDriveDeform d = pinnedCars[i];
            pinnedCars.RemoveAt(i);
            if (d != null) d.Release();
        }
    }

    // ------------------------------------------------------------------ setup

    private void SetupTestCar(TestDriveCarBuildInfo info)
    {
        vehicle = info.Vehicle;
        Transform root = info.Root;
        var candidates = new List<MeshRenderer>();
        Transform model = info.Model != null ? info.Model : root.Find("Model");
        if (model != null) Collect(model, root, candidates);
        Transform door = root.Find("Driver Door Hinge");
        if (door != null) Collect(door, root, candidates);

        Bounds body = info.Body;
        regions = new TestDriveDeformJobs.Regions
        {
            FrontZ = info.FrontZ, RearZ = info.RearZ, WheelRadius = info.WheelRadius, BeltY = info.BeltY,
            CabinMin = new float3(1f), CabinMax = new float3(-1f),
            Front = FrontLimit, Rear = RearLimit, Side = SideLimit, Upper = UpperLimit, Cabin = CabinLimit
        };
        if (info.CabinBox != null)
        {
            Bounds cabin = TestDriveWheelRig.CarBox(root.worldToLocalMatrix * info.CabinBox.transform.localToWorldMatrix,
                new Bounds(info.CabinBox.center, info.CabinBox.size));
            Vector3 lo = cabin.min + new Vector3(0.15f, 0f, 0f), hi = cabin.max - new Vector3(0.15f, 0f, 0f);
            regions.CabinMin = lo;
            regions.CabinMax = hi;
        }
        if (vehicle != null && vehicle.EyeAnchor != null)
        {
            clamps = true;
            eyePoint = root.InverseTransformPoint(vehicle.EyeAnchor.position);
            wheelPoint = vehicle.SteeringPivot != null ? (float3)root.InverseTransformPoint(vehicle.SteeringPivot.position) : new float3(0f, -100f, 0f);
        }
        middleZ = (info.FrontZ + info.RearZ) * 0.5f;

        // Only meshes that reach the outer skin: seats and dashboard deep inside stay as they are.
        Matrix4x4 toCar = root.worldToLocalMatrix;
        for (int i = candidates.Count - 1; i >= 0; i--)
        {
            Mesh mesh = candidates[i].GetComponent<MeshFilter>().sharedMesh;
            Bounds b = TestDriveWheelRig.CarBox(toCar * candidates[i].transform.localToWorldMatrix, mesh.bounds);
            float reach = Mathf.Min(Mathf.Min(b.min.x - body.min.x, body.max.x - b.max.x),
                Mathf.Min(Mathf.Min(b.min.z - body.min.z, body.max.z - b.max.z), body.max.y - b.max.y));
            if (reach > SurfaceReach) candidates.RemoveAt(i);
        }
        int budget = IsQuest ? QuestVertexBudget : DesktopVertexBudget;
        Build(root, candidates, budget, body);
        if (ready && vehicle != null) vehicle.Repairing += OnRepairing;
        if (ready)
            Debug.Log("[Test Drive] Deformation of " + (vehicle != null && vehicle.Profile != null ? vehicle.Profile.DisplayName : root.name) + ": " +
                      parts.Count + " meshes, " + vertexCount + " vertices, " + groupCount + " weld groups, " + (NativeBytes / 1024) +
                      " KiB, set up in " + SetupMs.ToString("0.0") + " ms");
    }

    private bool SetupTraffic(Transform car)
    {
        var candidates = new List<MeshRenderer>();
        Collect(car, car, candidates);
        if (candidates.Count == 0) return false;
        Matrix4x4 toCar = car.worldToLocalMatrix;
        Bounds body = new Bounds();
        bool found = false;
        foreach (MeshRenderer r in candidates)
        {
            Bounds b = TestDriveWheelRig.CarBox(toCar * r.transform.localToWorldMatrix, r.GetComponent<MeshFilter>().sharedMesh.bounds);
            if (!found) { body = b; found = true; }
            else body.Encapsulate(b);
        }
        float length = body.size.z;
        regions = new TestDriveDeformJobs.Regions
        {
            FrontZ = body.max.z - length * 0.19f, RearZ = body.min.z + length * 0.2f, WheelRadius = 0.33f,
            BeltY = body.min.y + body.size.y * 0.6f,
            CabinMin = new float3(1f), CabinMax = new float3(-1f),
            Front = FrontLimit, Rear = RearLimit, Side = SideLimit, Upper = UpperLimit, Cabin = CabinLimit
        };
        middleZ = body.center.z;
        Transform box = car.Find(TrafficBoxName);
        if (box != null)
        {
            trafficBox = box.GetComponent<BoxCollider>();
            if (trafficBox != null)
            {
                trafficBoxCentre = trafficBox.center;
                trafficBoxSize = trafficBox.size;
            }
        }
        Build(car, candidates, IsQuest ? QuestTrafficVertexBudget : DesktopTrafficVertexBudget, body);
        return ready;
    }

    /// <summary>The enabled mesh renderers under a node that can deform: no road wheels, no steering wheel, no
    /// people, no cabin-only trim.</summary>
    private static void Collect(Transform under, Transform root, List<MeshRenderer> into)
    {
        foreach (MeshRenderer renderer in under.GetComponentsInChildren<MeshRenderer>(true))
        {
            if (!renderer.enabled) continue;
            MeshFilter filter = renderer.GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null || filter.sharedMesh.vertexCount < 3) continue;
            if (TestDriveWheelRig.IsWheelPart(renderer.transform, root) || Excluded(renderer.transform, root)) continue;
            if (Priority(renderer) < 0) continue;
            into.Add(renderer);
        }
    }

    private static bool Excluded(Transform node, Transform root)
    {
        for (Transform t = node; t != null && t != root; t = t.parent)
        {
            string n = t.name;
            // TestDriveNight's glare, road pool, beams and rear sheen, and P8's crack decals (as TestDriveTraffic.Decoration).
            if (n == "Night Glow" || n.StartsWith("Crack Decal", System.StringComparison.Ordinal)) return true;
            if (n.EndsWith(" Wheel Steer") || n.EndsWith(" Wheel Spin") || n == "Steering Wheel Pivot" || n == TrafficBoxName) return true;
            if (TestDriveWheelRig.Has(n, "driver") && !TestDriveWheelRig.Has(n, "door")) return true;
            if (TestDriveWheelRig.Has(n, "passenger") || TestDriveWheelRig.Has(n, "person") || TestDriveWheelRig.Has(n, "people")) return true;
        }
        return false;
    }

    private static readonly string[] InteriorWords =
        { "interior", "leather", "dash", "carpet", "alcantara", "belt", "lcd", "button", "seat", "steering", "pedal", "headliner", "screen", "gauge", "cluster", "speaker", "airbag" };
    private static readonly string[] GlassWords = { "glass", "window", "windshield", "windscreen", "(clear)" };
    private static readonly string[] LampWords = { "lens", "light", "lamp", "indicator", "reflector", "led" };

    /// <summary>0 paint and body, 1 glass and lamps, 2 trim; -1 for cabin-only parts.</summary>
    private static int Priority(MeshRenderer renderer)
    {
        int best = 3;
        bool any = false;
        Material[] materials = renderer.sharedMaterials;
        for (int i = 0; i < materials.Length; i++)
        {
            if (materials[i] == null) continue;
            any = true;
            string n = materials[i].name;
            int p;
            if (TestDriveWheelRig.Has(n, "paint") || TestDriveWheelRig.Has(n, "body") || TestDriveWheelRig.Has(n, "primary")) p = 0;
            else if (HasAny(n, GlassWords) || HasAny(n, LampWords)) p = 1;
            else if (HasAny(n, InteriorWords)) p = 4;
            else p = 2;
            best = Mathf.Min(best, p);
        }
        if (!any) best = 2;
        string name = renderer.name;
        if (best >= 2 && HasAny(name, InteriorWords)) return -1;
        return best == 4 ? -1 : Mathf.Min(best, 2);
    }

    private static bool HasAny(string text, string[] words)
    {
        for (int i = 0; i < words.Length; i++)
            if (TestDriveWheelRig.Has(text, words[i])) return true;
        return false;
    }

    private void Build(Transform root, List<MeshRenderer> candidates, int budget, Bounds body)
    {
        long start = Stopwatch.GetTimestamp();
        // Priority order, then larger meshes first, within the vertex budget.
        var order = new List<KeyValuePair<int, MeshRenderer>>();
        foreach (MeshRenderer r in candidates) order.Add(new KeyValuePair<int, MeshRenderer>(Priority(r), r));
        order.Sort((a, b) =>
        {
            int c = a.Key.CompareTo(b.Key);
            return c != 0 ? c : b.Value.GetComponent<MeshFilter>().sharedMesh.vertexCount.CompareTo(a.Value.GetComponent<MeshFilter>().sharedMesh.vertexCount);
        });
        var meshes = new List<Mesh>();
        var rigid = new List<MeshFilter>();
        int total = 0, skippedBudget = 0, skippedFormat = 0;
        var seen = new HashSet<MeshFilter>();
        foreach (var item in order)
        {
            MeshFilter filter = item.Value.GetComponent<MeshFilter>();
            if (!seen.Add(filter)) continue;
            Mesh mesh = filter.sharedMesh;
            if (!Usable(mesh))
            {
                skippedFormat++;
                rigid.Add(filter);
                continue;
            }
            if (total + mesh.vertexCount > budget)
            {
                skippedBudget++;
                rigid.Add(filter);
                continue;
            }
            total += mesh.vertexCount;
            meshes.Add(mesh);
            parts.Add(new Part
            {
                filter = filter, source = mesh, priority = item.Key,
                restPose = root.worldToLocalMatrix * filter.transform.localToWorldMatrix
            });
        }
        if (skippedBudget > 0 || skippedFormat > 0)
            Debug.Log("[Test Drive] Deformation of " + root.name + ": " + skippedBudget + " meshes over the " + budget + "-vertex budget and " +
                      skippedFormat + " unsuitable meshes left rigid; they follow the body as rigid parts.");
        if (parts.Count == 0) return;

        // Sizes.
        int meshCount = parts.Count;
        int floats = 0;
        vertexCount = 0;
        triangleCount = 0;
        for (int m = 0; m < meshCount; m++)
        {
            Part part = parts[m];
            Mesh mesh = part.source;
            part.firstVertex = vertexCount;
            part.vertexCount = mesh.vertexCount;
            part.stride = mesh.HasVertexAttribute(VertexAttribute.Tangent) ? 10 : 6;
            part.floatStart = floats;
            vertexCount += part.vertexCount;
            floats += part.vertexCount * part.stride;
            for (int s = 0; s < mesh.subMeshCount; s++) triangleCount += (int)mesh.GetIndexCount(s) / 3;
        }

        Allocate(meshCount, floats);

        // Rest data from the shared meshes (read only).
        Mesh.MeshDataArray data = Mesh.AcquireReadOnlyMeshData(meshes);
        try
        {
            int tri = 0;
            for (int m = 0; m < meshCount; m++)
            {
                Part part = parts[m];
                Mesh.MeshData d = data[m];
                int first = part.firstVertex, count = part.vertexCount;
                d.GetVertices(restLocal.GetSubArray(first, count).Reinterpret<Vector3>());
                d.GetNormals(restNormal.GetSubArray(first, count).Reinterpret<Vector3>());
                if (part.stride == 10) d.GetTangents(restTangent.GetSubArray(first, count).Reinterpret<Vector4>());
                else
                    for (int v = 0; v < count; v++) restTangent[first + v] = new float4(1f, 0f, 0f, 1f);
                for (int v = 0; v < count; v++)
                {
                    vertexMesh[first + v] = m;
                    vertexOffset[first + v] = part.floatStart + v * part.stride;
                }
                meshStride[m] = part.stride;
                meshFirstVertex[m] = first;
                Matrix4x4 toCar = part.restPose;
                Matrix4x4 inverse = toCar.inverse;
                carToMesh[m] = new float3x3(
                    inverse.m00, inverse.m01, inverse.m02,
                    inverse.m10, inverse.m11, inverse.m12,
                    inverse.m20, inverse.m21, inverse.m22);
                for (int s = 0; s < d.subMeshCount; s++)
                {
                    SubMeshDescriptor sub = d.GetSubMesh(s);
                    var indices = new NativeArray<int>(sub.indexCount, Allocator.Temp);
                    d.GetIndices(indices, s, true);
                    for (int i = 0; i + 2 < indices.Length; i += 3)
                        triangles[tri++] = new int3(first + indices[i], first + indices[i + 1], first + indices[i + 2]);
                    indices.Dispose();
                }
            }

            // Grid over the car with a margin, at most 128 cells a side.
            Bounds area = body;
            area.Expand(0.6f);
            float cell = Mathf.Max(GridCell, Mathf.Max(area.size.x, Mathf.Max(area.size.y, area.size.z)) / 128f);
            grid = new TestDriveDeformJobs.GridInfo
            {
                Origin = area.min, Cell = cell,
                Dims = new int3(Mathf.Max(1, Mathf.CeilToInt(area.size.x / cell)), Mathf.Max(1, Mathf.CeilToInt(area.size.y / cell)),
                    Mathf.Max(1, Mathf.CeilToInt(area.size.z / cell)))
            };
            int cells = grid.Dims.x * grid.Dims.y * grid.Dims.z;
            cellStart = new NativeArray<int>(cells + 1, Allocator.Persistent);
            NativeBytes += (cells + 1) * 4L;

            var meshToCar = new NativeArray<float4x4>(meshCount, Allocator.TempJob);
            for (int m = 0; m < meshCount; m++) meshToCar[m] = parts[m].restPose;
            var groupCountOut = new NativeArray<int>(1, Allocator.TempJob);
            var weld = new NativeParallelHashMap<int4, int>(vertexCount, Allocator.TempJob);
            new TestDriveDeformJobs.SetupJob
            {
                VertexCount = vertexCount, TriangleCount = triangleCount, Grid = grid, Regions = regions,
                RestLocal = restLocal, RestNormal = restNormal, RestTangent = restTangent, VertexMesh = vertexMesh,
                MeshToCar = meshToCar, MeshStride = meshStride, VertexOffset = vertexOffset, Triangles = triangles,
                RestCar = restCar, MaxDepth = maxDepth, VertexGroup = vertexGroup, GroupCount = groupCountOut,
                GroupRestNormal = groupRestNormal, GroupVertexStart = groupVertexStart, GroupVertices = groupVertices,
                GroupTriangleStart = groupTriangleStart, GroupTriangles = groupTriangles, CellStart = cellStart,
                CellVertices = cellVertices, VertexBuffer = vertexBuffer, Weld = weld
            }.Run();
            groupCount = groupCountOut[0];
            weld.Dispose();
            groupCountOut.Dispose();
            meshToCar.Dispose();

            for (int m = 0; m < meshCount; m++) CreateClone(parts[m], data[m]);
        }
        finally
        {
            data.Dispose();
        }
        if (rigid.Count > 0) BuildFollowers(root, rigid);
        ready = true;
        Warm();
        SetupMs = (float)((Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency);
    }

    /// <summary>Runs the impact jobs once on nothing, so their compilation (editor) happens here, inside the fade,
    /// rather than on the first hit.</summary>
    private void Warm()
    {
        new TestDriveDeformJobs.ImpactJob
        {
            Hit = new TestDriveDeformJobs.Impact { Point = grid.Origin - new float3(10f), Dir = new float3(0f, 0f, -1f), Radius = 0.01f, Kind = TestDriveDeformJobs.KindDent },
            Grid = grid, MiddleZ = middleZ, CellStart = cellStart, CellVertices = cellVertices, RestCar = restCar, MaxDepth = maxDepth,
            VertexMesh = vertexMesh, MeshSkip = meshSkip, Displacement = displacement, Touched = touched, TouchedList = touchedList,
            Moved = moved, Stats = stats
        }.Run();
        MakeNormalJob().Run();
    }

    /// <summary>The rigid parts and their anchors: for each, the deformable vertices nearest (within 0.2 m) to the centre
    /// and the eight corners (pulled 15 % in) of its car-space box at rest. A part with a deformable or rigid mesh
    /// below it, or on the driver's door, is left alone (moving it would move those too).</summary>
    private void BuildFollowers(Transform root, List<MeshFilter> rigid)
    {
        Transform door = DoorRoot();
        Matrix4x4 toCar = root.worldToLocalMatrix;
        var nodes = new List<Transform>();
        var boxes = new List<Bounds>();
        foreach (MeshFilter filter in rigid)
        {
            Transform t = filter.transform;
            if (t == root || (door != null && t.IsChildOf(door))) continue;
            bool hasMeshesBelow = false;
            for (int m = 0; m < parts.Count && !hasMeshesBelow; m++)
                hasMeshesBelow = parts[m].filter != null && parts[m].filter.transform != t && parts[m].filter.transform.IsChildOf(t);
            for (int r = 0; r < rigid.Count && !hasMeshesBelow; r++)
                hasMeshesBelow = rigid[r] != filter && rigid[r].transform.IsChildOf(t);
            if (hasMeshesBelow) continue;
            nodes.Add(t);
            boxes.Add(TestDriveWheelRig.CarBox(toCar * t.localToWorldMatrix, filter.sharedMesh.bounds));
        }
        if (nodes.Count == 0) return;

        var samples = new NativeArray<float3>(nodes.Count * 9, Allocator.TempJob);
        var nearest = new NativeArray<int>(nodes.Count * 9, Allocator.TempJob);
        for (int i = 0; i < nodes.Count; i++)
        {
            Vector3 c = boxes[i].center, e = boxes[i].extents * 0.85f;
            samples[i * 9 + 8] = c;
            for (int k = 0; k < 8; k++)
                samples[i * 9 + k] = c + new Vector3((k & 1) == 0 ? -e.x : e.x, (k & 2) == 0 ? -e.y : e.y, (k & 4) == 0 ? -e.z : e.z);
        }
        new TestDriveDeformJobs.AnchorJob
        {
            Reach = AnchorReach, Grid = grid, Samples = samples, CellStart = cellStart, CellVertices = cellVertices, RestCar = restCar,
            Nearest = nearest
        }.Schedule(samples.Length, 4).Complete();

        var list = new List<int>(nodes.Count * 9);
        for (int i = 0; i < nodes.Count; i++)
        {
            int start = list.Count;
            for (int k = 0; k < 9; k++)
            {
                int v = nearest[i * 9 + k];
                if (v < 0) continue;
                bool known = false;
                for (int j = start; j < list.Count && !known; j++) known = list[j] == v;
                if (!known) list.Add(v);
            }
            if (list.Count == start) continue;
            Transform t = nodes[i];
            Vector3 size = boxes[i].size;
            followers.Add(new Follower
            {
                node = t, parent = t.parent, restLocalPosition = t.localPosition, restLocalRotation = t.localRotation,
                anchorStart = start, anchorCount = list.Count - start, compact = Mathf.Max(size.x, Mathf.Max(size.y, size.z)) <= CompactPart, owned = true,
                size = size
            });
        }
        samples.Dispose();
        nearest.Dispose();
        anchors = list.ToArray();
    }

    /// <summary>
    /// Moves every rigid part with its anchors after an impact. Along the direction of their mean displacement: a compact
    /// part (a lamp, a grille, a badge: at most 0.8 m) goes as deep as its deepest anchor, so it never stands out of the
    /// crushed skin around it; a larger part whose anchors moved alike (a bumper against a wall) goes by their mean; a
    /// larger part only partly in the crush (one mesh holding trim from the nose to the fender vents) goes only as far
    /// as all its anchors went, so nothing of it is dragged away from undamaged bodywork.
    /// </summary>
    private void UpdateFollowers()
    {
        for (int i = 0; i < followers.Count; i++)
        {
            Follower f = followers[i];
            float3 sum = float3.zero;
            for (int k = 0; k < f.anchorCount; k++) sum += displacement[anchors[f.anchorStart + k]];
            float3 mean = sum / f.anchorCount;
            float meanLength = math.length(mean);
            Vector3 offset = Vector3.zero;
            if (meanLength > 1e-4f)
            {
                float3 n = mean / meanLength;
                float lo = float.PositiveInfinity, hi = 0f, lead = float.NegativeInfinity;
                for (int k = 0; k < f.anchorCount; k++)
                {
                    int a = anchors[f.anchorStart + k];
                    float m = math.dot(displacement[a], n);
                    lo = math.min(lo, m);
                    hi = math.max(hi, m);
                    lead = math.max(lead, -math.dot(restCar[a], n));
                }
                // The anchors on its leading face (the side the push came from): when all of them moved, the obstacle
                // spans the whole part (a wall across a grille or fascia).
                float leadLo = float.PositiveInfinity;
                for (int k = 0; k < f.anchorCount; k++)
                {
                    int a = anchors[f.anchorStart + k];
                    if (-math.dot(restCar[a], n) >= lead - LeadBand) leadLo = math.min(leadLo, math.dot(displacement[a], n));
                }
                float along = math.abs(n.x) * f.size.x + math.abs(n.y) * f.size.y + math.abs(n.z) * f.size.z;
                bool spanned = along <= CompactPart && leadLo >= SpanShare * hi;
                float depth = f.compact || spanned ? hi : hi - lo <= CoherentSpread * hi ? meanLength : math.max(0f, lo);
                offset = n * depth;
            }
            f.offset = offset;
            ApplyFollower(f);
        }
    }

    /// <summary>Places a rigid part at its rest pose plus its offset, unless something else has taken it over (moved,
    /// turned or re-parented it since, such as a part knocked loose): then it is left to that.</summary>
    private void ApplyFollower(Follower f)
    {
        if (!f.owned || f.node == null) return;
        if (f.node.parent != f.parent || f.parent == null || f.node.localRotation != f.restLocalRotation ||
            (f.node.localPosition - (f.restLocalPosition + f.applied)).sqrMagnitude > 1e-8f)
        {
            f.owned = false;
            return;
        }
        Vector3 local = f.parent.InverseTransformVector(transform.TransformVector(f.offset));
        f.applied = local;
        f.node.localPosition = f.restLocalPosition + local;
    }

    /// <summary>Every rigid part back at rest and followed again (repair, release).</summary>
    private void ResetFollowers()
    {
        for (int i = 0; i < followers.Count; i++)
        {
            Follower f = followers[i];
            f.offset = f.from = f.applied = Vector3.zero;
            if (f.node == null) continue;
            // A part someone else took over is theirs to put back; once it is back in place it follows again.
            if (f.node.parent == f.parent && f.parent != null)
            {
                if (f.owned) f.node.localPosition = f.restLocalPosition;
                f.owned = (f.node.localPosition - f.restLocalPosition).sqrMagnitude <= 1e-8f && f.node.localRotation == f.restLocalRotation;
            }
        }
    }

    private static bool Usable(Mesh mesh)
    {
        if (mesh == null || mesh.vertexCount < 3 || !mesh.HasVertexAttribute(VertexAttribute.Normal)) return false;
        if (!mesh.isReadable && !Application.isEditor) return false;
        if (mesh.HasVertexAttribute(VertexAttribute.BlendIndices) || mesh.blendShapeCount > 0) return false;
        for (int s = 0; s < mesh.subMeshCount; s++)
            if (mesh.GetTopology(s) != MeshTopology.Triangles) return false;
        return true;
    }

    private void Allocate(int meshCount, int floats)
    {
        int v = vertexCount, t = triangleCount;
        restLocal = new NativeArray<float3>(v, Allocator.Persistent);
        restNormal = new NativeArray<float3>(v, Allocator.Persistent);
        restTangent = new NativeArray<float4>(v, Allocator.Persistent);
        restCar = new NativeArray<float3>(v, Allocator.Persistent);
        displacement = new NativeArray<float3>(v, Allocator.Persistent);
        maxDepth = new NativeArray<float>(v, Allocator.Persistent);
        vertexBuffer = new NativeArray<float>(floats, Allocator.Persistent);
        vertexMesh = new NativeArray<int>(v, Allocator.Persistent);
        vertexOffset = new NativeArray<int>(v, Allocator.Persistent);
        vertexGroup = new NativeArray<int>(v, Allocator.Persistent);
        touched = new NativeArray<byte>(v, Allocator.Persistent);
        groupDirty = new NativeArray<byte>(v, Allocator.Persistent);
        groupRestNormal = new NativeArray<float3>(v, Allocator.Persistent);
        groupVertexStart = new NativeArray<int>(v + 1, Allocator.Persistent);
        groupVertices = new NativeArray<int>(v, Allocator.Persistent);
        groupTriangleStart = new NativeArray<int>(v + 1, Allocator.Persistent);
        groupTriangles = new NativeArray<int>(t * 3, Allocator.Persistent);
        cellVertices = new NativeArray<int>(v, Allocator.Persistent);
        triangles = new NativeArray<int3>(t, Allocator.Persistent);
        meshStride = new NativeArray<int>(meshCount, Allocator.Persistent);
        meshFirstVertex = new NativeArray<int>(meshCount, Allocator.Persistent);
        carToMesh = new NativeArray<float3x3>(meshCount, Allocator.Persistent);
        meshSkip = new NativeArray<byte>(meshCount, Allocator.Persistent);
        meshRange = new NativeArray<int2>(meshCount, Allocator.Persistent);
        stats = new NativeArray<float>(8, Allocator.Persistent);
        groupsUpdated = new NativeArray<int>(1, Allocator.Persistent);
        moved = new NativeList<int>(4096, Allocator.Persistent);
        touchedList = new NativeList<int>(4096, Allocator.Persistent);
        dirtyGroups = new NativeList<int>(4096, Allocator.Persistent);
        movedGroups = new NativeList<int>(4096, Allocator.Persistent);
        if (!IsQuest) scaleFrom = new NativeArray<float3>(v, Allocator.Persistent);
        NativeBytes = v * (12L * 6 + 4L * 9 + 2 + (IsQuest ? 0 : 12)) + floats * 4L + t * (12L + 12L) + meshCount * 64L + 4 * 4096 * 4L;
    }

    /// <summary>The car's own copy of one mesh: stream 0 is position, normal (and tangent) as 32-bit floats, written
    /// from the rest vertex buffer; stream 1 carries every other attribute in its original format; the same indices
    /// and sub-meshes; bounds are the rest bounds grown by 0.15 m and are never recalculated.</summary>
    private void CreateClone(Part part, Mesh.MeshData d)
    {
        Mesh source = part.source;
        int n = part.vertexCount;
        VertexAttributeDescriptor[] attributes = source.GetVertexAttributes();
        var layout = new List<VertexAttributeDescriptor>
        {
            new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3, 0),
            new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.Float32, 3, 0)
        };
        if (part.stride == 10) layout.Add(new VertexAttributeDescriptor(VertexAttribute.Tangent, VertexAttributeFormat.Float32, 4, 0));
        var others = new List<VertexAttributeDescriptor>();
        foreach (VertexAttributeDescriptor a in attributes)
        {
            if (a.attribute == VertexAttribute.Position || a.attribute == VertexAttribute.Normal || a.attribute == VertexAttribute.Tangent) continue;
            var copy = new VertexAttributeDescriptor(a.attribute, a.format, a.dimension, 1);
            layout.Add(copy);
            others.Add(copy);
        }
        var clone = new Mesh { name = source.name + " (deformable)" };
        clone.indexFormat = d.indexFormat;
        clone.SetVertexBufferParams(n, layout.ToArray());
        clone.SetVertexBufferData(vertexBuffer, part.floatStart, 0, n * part.stride, 0, UploadFlags);

        if (others.Count > 0)
        {
            int targetStride = clone.GetVertexBufferStride(1);
            var attrs = new NativeArray<int4>(others.Count, Allocator.TempJob);
            for (int i = 0; i < others.Count; i++)
            {
                VertexAttribute a = others[i].attribute;
                int stream = d.GetVertexAttributeStream(a);
                attrs[i] = new int4(stream, d.GetVertexAttributeOffset(a), AttributeSize(others[i]), clone.GetVertexAttributeOffset(a));
            }
            var target = new NativeArray<byte>(n * targetStride, Allocator.TempJob);
            NativeArray<byte> s0 = d.GetVertexData<byte>(0);
            NativeArray<byte> s1 = d.vertexBufferCount > 1 ? d.GetVertexData<byte>(1) : s0;
            NativeArray<byte> s2 = d.vertexBufferCount > 2 ? d.GetVertexData<byte>(2) : s0;
            NativeArray<byte> s3 = d.vertexBufferCount > 3 ? d.GetVertexData<byte>(3) : s0;
            new TestDriveDeformJobs.PackJob
            {
                VertexCount = n, AttributeCount = others.Count, TargetStride = targetStride,
                SourceStride = new int4(d.GetVertexBufferStride(0), d.vertexBufferCount > 1 ? d.GetVertexBufferStride(1) : 0,
                    d.vertexBufferCount > 2 ? d.GetVertexBufferStride(2) : 0, d.vertexBufferCount > 3 ? d.GetVertexBufferStride(3) : 0),
                Stream0 = s0, Stream1 = s1, Stream2 = s2, Stream3 = s3, Attributes = attrs, Target = target
            }.Run();
            clone.SetVertexBufferData(target, 0, 0, target.Length, 1, UploadFlags);
            target.Dispose();
            attrs.Dispose();
        }

        if (d.indexFormat == IndexFormat.UInt16)
        {
            NativeArray<ushort> indices = d.GetIndexData<ushort>();
            clone.SetIndexBufferParams(indices.Length, IndexFormat.UInt16);
            clone.SetIndexBufferData(indices, 0, 0, indices.Length, UploadFlags);
        }
        else
        {
            NativeArray<uint> indices = d.GetIndexData<uint>();
            clone.SetIndexBufferParams(indices.Length, IndexFormat.UInt32);
            clone.SetIndexBufferData(indices, 0, 0, indices.Length, UploadFlags);
        }
        clone.subMeshCount = d.subMeshCount;
        for (int s = 0; s < d.subMeshCount; s++)
            clone.SetSubMesh(s, d.GetSubMesh(s), MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices);
        Bounds b = source.bounds;
        Vector3 scale = part.restPose.lossyScale;
        float smallest = Mathf.Max(1e-4f, Mathf.Min(Mathf.Abs(scale.x), Mathf.Min(Mathf.Abs(scale.y), Mathf.Abs(scale.z))));
        b.Expand(2f * BoundsMargin / smallest);
        clone.bounds = b;
        part.clone = clone;
        part.filter.sharedMesh = clone;
    }

    private static int AttributeSize(VertexAttributeDescriptor a)
    {
        int size;
        switch (a.format)
        {
            case VertexAttributeFormat.Float32:
            case VertexAttributeFormat.UInt32:
            case VertexAttributeFormat.SInt32: size = 4; break;
            case VertexAttributeFormat.Float16:
            case VertexAttributeFormat.UNorm16:
            case VertexAttributeFormat.SNorm16:
            case VertexAttributeFormat.UInt16:
            case VertexAttributeFormat.SInt16: size = 2; break;
            default: size = 1; break;
        }
        return size * a.dimension;
    }

    // ------------------------------------------------------------------ impacts

    private void OnEnable()
    {
        TestDriveCrashBus.Impact += OnImpact;
    }

    private void OnDisable()
    {
        TestDriveCrashBus.Impact -= OnImpact;
        if (inFlight) FinishInFlight();
        pendingCount = 0;
    }

    private void OnImpact(TestDriveCrashEvent e)
    {
        if (!ready || e.Car != transform) return;
        long entered = Stopwatch.GetTimestamp();
        float now = Time.time;
        Vector3 point = transform.InverseTransformPoint(e.Point);
        Vector3 dir = transform.InverseTransformDirection(e.Direction);
        if (dir.sqrMagnitude < 1e-6f) return;
        dir.Normalize();
        var hit = new TestDriveDeformJobs.Impact
        {
            Point = point, Dir = dir, Clamps = clamps ? 1 : 0, Eye = eyePoint, EyeRadius = clamps ? EyeBubble : 0f,
            Wheel = wheelPoint, WheelRadius = clamps ? WheelClearance : 0f
        };
        if (e.Scrape)
        {
            if (now - lastScrape < ScrapeInterval) return;
            lastScrape = now;
            hit.Kind = TestDriveDeformJobs.KindScrape;
            hit.Depth = ScrapeDepth;
            hit.Radius = ScrapeRadius;
            hit.ScrapeCap = ScrapeCap;
        }
        else
        {
            if (e.DeltaV < DentThreshold || now - lastDent < DentInterval) return;
            lastDent = now;
            float limit = TestDriveDeformJobs.RegionLimit(point, regions);
            hit.Depth = Mathf.Min((e.Class == TestDriveCrashClass.Car ? CarDepthPerDv : RigidDepthPerDv) * e.DeltaV, limit);
            if (e.Class == TestDriveCrashClass.Wall)
            {
                hit.Kind = TestDriveDeformJobs.KindPlane;
                float span = TestDriveCrash.HalfSpanFor(e.Car, e.Point);
                hit.HalfSpan = span + 0.3f;
            }
            else
            {
                hit.Kind = TestDriveDeformJobs.KindDent;
                if (e.Class == TestDriveCrashClass.Pole)
                {
                    hit.Radius = 0.18f + PoleRadius(e.Other);
                    hit.Cylinder = 1;
                    hit.Axis = PoleAxis(e.Other);
                }
                else hit.Radius = Mathf.Clamp(0.22f + 0.04f * e.DeltaV, 0.25f, 0.75f);
            }
            if (vehicle != null) DamageWheels(point, dir, hit.Depth, e.DeltaV);
        }
        if (isTraffic) lastUse = now;
        var report = new Report
        {
            DeltaV = e.DeltaV, Class = e.Class, Scrape = e.Scrape, Kind = hit.Kind, Depth = hit.Depth, Radius = hit.Radius,
            HalfSpan = hit.HalfSpan, Frame = Time.frameCount
        };
        if (pendingCount == pending.Length)
        {
            // Full: the newest replaces the last queued one.
            pendingCount--;
        }
        pending[pendingCount] = hit;
        pendingReports[pendingCount] = report;
        pendingTicks[pendingCount] = Stopwatch.GetTimestamp() - entered;
        pendingCount++;
        if (!inFlight && !animating) ScheduleNext();
    }

    /// <summary>A pole's axis in car space: a capsule's own axis, otherwise straight up.</summary>
    private Vector3 PoleAxis(Collider c)
    {
        Vector3 axis = Vector3.up;
        if (c is CapsuleCollider capsule)
        {
            Transform t = capsule.transform;
            axis = capsule.direction == 0 ? t.right : capsule.direction == 2 ? t.forward : t.up;
        }
        axis = transform.InverseTransformDirection(axis);
        return axis.sqrMagnitude > 1e-6f ? axis.normalized : Vector3.up;
    }

    private static float PoleRadius(Collider c)
    {
        if (c == null) return 0.15f;
        Vector3 s = c.transform.lossyScale;
        float horizontal = Mathf.Max(Mathf.Abs(s.x), Mathf.Abs(s.z));
        if (c is CapsuleCollider capsule) return capsule.radius * horizontal;
        if (c is SphereCollider sphere) return sphere.radius * Mathf.Max(horizontal, Mathf.Abs(s.y));
        Vector3 size = c.bounds.size;
        return Mathf.Clamp(Mathf.Min(size.x, size.z) * 0.5f, 0.03f, 0.45f);
    }

    /// <summary>A hit near a wheel bends it: weight 1 when the obstacle's crushed reach (once the crumple zone has given
    /// way) is in line with the wheel, either in the overhang ahead of a front wheel or behind a rear wheel (up to
    /// radius + 0.6 m), or within the tyre's radius toward the cabin, falling to 0 at 0.6 m beyond that in the ground
    /// plane; dv beyond 3 m/s of the weighted hit is the excess. The wheel always turns toward its own side, so the car
    /// pulls toward the damaged corner (dir.x is about 0 on a frontal corner hit, and the hit's yaw flips its sign).</summary>
    private void DamageWheels(Vector3 point, Vector3 dir, float depth, float dv)
    {
        Vector3 reach = point + dir * depth;
        for (int i = 0; i < vehicle.Wheels.Count; i++)
        {
            TestDriveVehicle.WheelState ws = vehicle.Wheels[i];
            WheelCollider wc = ws.collider;
            if (wc == null) continue;
            Vector3 hub = wc.transform.localPosition;               // a direct child of the root (TestDriveCarBuilder)
            float s = (reach.z - hub.z) * (ws.front ? 1f : -1f);    // > 0: in the overhang toward the car's nearer end
            float dz = s > 0f ? Mathf.Max(0f, s - (wc.radius + 0.6f)) : Mathf.Max(0f, -s - wc.radius);
            float dx = Mathf.Abs(reach.x - hub.x);
            float w = Mathf.Clamp01(1f - Mathf.Sqrt(dx * dx + dz * dz) / 0.6f);
            float excess = dv * w - 3f;
            if (excess > 0f) vehicle.DamageWheel(i, excess, ws.left ? 1f : -1f);
        }
    }

    private void FixedUpdate()
    {
        if (ready && !inFlight && !animating && pendingCount > 0)
        {
            long probe = TestDriveCrash.ProbeBegin();
            ScheduleNext();
            TestDriveCrash.ProbeEnd(probe);
        }
    }

    private void ScheduleNext()
    {
        long start = Stopwatch.GetTimestamp();
        TestDriveDeformJobs.Impact hit = pending[0];
        Report report = pendingReports[0];
        long taken = pendingTicks[0];
        pendingCount--;
        for (int i = 0; i < pendingCount; i++)
        {
            pending[i] = pending[i + 1];
            pendingReports[i] = pendingReports[i + 1];
            pendingTicks[i] = pendingTicks[i + 1];
        }
        using (ScheduleMarker.Auto())
        {
            // A part no longer where it was set up (the driver's door swung open, a bumper hanging or gone) keeps its
            // shape until it is back.
            Matrix4x4 toCar = transform.worldToLocalMatrix;
            for (int m = 0; m < parts.Count; m++)
            {
                Part part = parts[m];
                bool skip = part.filter == null || !part.filter.transform.IsChildOf(transform);
                if (!skip)
                {
                    Matrix4x4 pose = toCar * part.filter.transform.localToWorldMatrix;
                    skip = (pose.GetColumn(3) - part.restPose.GetColumn(3)).sqrMagnitude > 1e-4f ||
                           (pose.GetColumn(2) - part.restPose.GetColumn(2)).sqrMagnitude > 1e-4f ||
                           (pose.GetColumn(1) - part.restPose.GetColumn(1)).sqrMagnitude > 1e-4f;
                }
                Transform door = DoorRoot();
                if (!skip && vehicle != null && door != null && part.filter.transform.IsChildOf(door) && vehicle.DoorAmount > 0.02f) skip = true;
                meshSkip[m] = (byte)(skip ? 1 : 0);
            }
            var impact = new TestDriveDeformJobs.ImpactJob
            {
                Hit = hit, Grid = grid, MiddleZ = middleZ, CellStart = cellStart, CellVertices = cellVertices, RestCar = restCar,
                MaxDepth = maxDepth, VertexMesh = vertexMesh, MeshSkip = meshSkip, Displacement = displacement, Touched = touched,
                TouchedList = touchedList, Moved = moved, Stats = stats
            };
            TestDriveDeformJobs.NormalJob normals = MakeNormalJob();
            if (RunJobsInline)
            {
                long jobStart = Stopwatch.GetTimestamp();
                impact.Run();
                normals.Run();
                report.JobMs = Ms(Stopwatch.GetTimestamp() - jobStart);
                handle = default;
                start += Stopwatch.GetTimestamp() - jobStart;   // the main-thread figure leaves the job out
            }
            else
            {
                handle = normals.Schedule(impact.Schedule());
                JobHandle.ScheduleBatchedJobs();
                report.JobMs = -1f;
            }
        }
        inFlight = true;
        inFlightFrames = 0;
        inFlightSince = Time.realtimeSinceStartup;
        inFlightHit = hit;
        inFlightScrape = hit.Kind == TestDriveDeformJobs.KindScrape;
        inFlightReport = report;
        inFlightMainTicks = Stopwatch.GetTimestamp() - start + taken;
    }

    private Transform doorRoot;
    private bool doorRootSearched;

    private Transform DoorRoot()
    {
        if (!doorRootSearched)
        {
            doorRootSearched = true;
            doorRoot = transform.Find("Driver Door Hinge");
            if (doorRoot == null)
                foreach (Transform t in GetComponentsInChildren<Transform>(true))
                    if (t.name == "Driver Door Hinge") { doorRoot = t; break; }
        }
        return doorRoot;
    }

    private TestDriveDeformJobs.NormalJob MakeNormalJob()
    {
        return new TestDriveDeformJobs.NormalJob
        {
            MeshCount = parts.Count, Moved = moved, Displacement = displacement, RestLocal = restLocal, RestNormal = restNormal,
            RestTangent = restTangent, VertexMesh = vertexMesh, VertexOffset = vertexOffset, VertexGroup = vertexGroup,
            MeshStride = meshStride, MeshFirstVertex = meshFirstVertex, CarToMesh = carToMesh, Triangles = triangles,
            GroupTriangleStart = groupTriangleStart, GroupTriangles = groupTriangles, GroupVertexStart = groupVertexStart,
            GroupVertices = groupVertices, GroupRestNormal = groupRestNormal, VertexBuffer = vertexBuffer, GroupDirty = groupDirty,
            DirtyGroups = dirtyGroups, MovedGroups = movedGroups, MeshRange = meshRange, GroupsUpdated = groupsUpdated
        };
    }

    private void LateUpdate()
    {
        if (!ready) return;
        if (inFlight)
        {
            // The jobs run on the workers; the main thread only picks up their result once they are done (a big car's
            // impact can take a frame or two), and waits only if they are still running after 0.12 s.
            if (!handle.IsCompleted) inFlightFrames++;
            if (handle.IsCompleted || Time.realtimeSinceStartup - inFlightSince >= MaxJobSeconds)
            {
                long probe = TestDriveCrash.ProbeBegin();
                FinishInFlight();
                TestDriveCrash.ProbeEnd(probe);
            }
        }
        else if (animating) StepRepairAnimation();
    }

    private void FinishInFlight()
    {
        long start = Stopwatch.GetTimestamp();
        using (CompleteMarker.Auto()) handle.Complete();
        inFlight = false;
        UploadRanges();
        Report report = inFlightReport;
        report.Moved = (int)stats[0];
        report.Groups = groupsUpdated[0];
        report.DeepestStep = stats[1];
        report.LargestDisplacement = stats[6];
        report.ScheduleMs = Ms(inFlightMainTicks);
        report.Frames = inFlightFrames;
        report.CompleteMs = Ms(Stopwatch.GetTimestamp() - start);
        report.MainMs = report.ScheduleMs + report.CompleteMs;
        if (animating) return;
        CrushFront = Mathf.Max(CrushFront, stats[2]);
        CrushRear = Mathf.Max(CrushRear, stats[3]);
        CrushLeft = Mathf.Max(CrushLeft, stats[4]);
        CrushRight = Mathf.Max(CrushRight, stats[5]);
        Last = report;
        AppliedImpacts++;
        if (report.Moved == 0) return;
        if (followers.Count > 0) UpdateFollowers();
        if (vehicle != null) vehicle.SetCrush(CrushFront, CrushRear, CrushLeft, CrushRight);
        else ShrinkTrafficBox();
    }

    private void UploadRanges()
    {
        using (UploadMarker.Auto())
        {
            for (int m = 0; m < parts.Count; m++)
            {
                int2 r = meshRange[m];
                if (r.y < r.x) continue;
                Part part = parts[m];
                if (part.clone == null) continue;
                int stride = part.stride;
                part.clone.SetVertexBufferData(vertexBuffer, part.floatStart + r.x * stride, r.x * stride, (r.y - r.x + 1) * stride, 0, UploadFlags);
            }
        }
    }

    private void UploadAll()
    {
        using (UploadMarker.Auto())
        {
            for (int m = 0; m < parts.Count; m++)
            {
                Part part = parts[m];
                if (part.clone != null)
                    part.clone.SetVertexBufferData(vertexBuffer, part.floatStart, 0, part.vertexCount * part.stride, 0, UploadFlags);
            }
        }
    }

    /// <summary>A traffic car's solid box gives way with the crush, like the test car's body collider.</summary>
    private void ShrinkTrafficBox()
    {
        if (trafficBox == null) return;
        float cf = Mathf.Min(CrushFront, 0.25f), cr = Mathf.Min(CrushRear, 0.2f);
        float cl = Mathf.Min(CrushLeft, 0.06f), cRight = Mathf.Min(CrushRight, 0.06f);
        Vector3 centre = trafficBoxCentre, size = trafficBoxSize;
        centre.z += -cf * 0.5f + cr * 0.5f;
        size.z = Mathf.Max(0.5f, size.z - cf - cr);
        centre.x += cl * 0.5f - cRight * 0.5f;
        size.x = Mathf.Max(0.2f, size.x - cl - cRight);
        trafficBox.center = centre;
        trafficBox.size = size;
    }

    private static float Ms(long ticks) => (float)(ticks * 1000.0 / Stopwatch.Frequency);

    // ------------------------------------------------------------------ repair

    private void OnRepairing(TestDriveVehicle v) => RepairAll(false);

    /// <summary>
    /// Puts every vertex back at its rest position, normal and tangent and clears the crush. Instant (one full upload,
    /// meant for a fade); with <paramref name="animate"/> on desktop the dents spring back over 0.6 s instead.
    /// </summary>
    public void RepairAll(bool animate)
    {
        if (!ready) return;
        if (inFlight) FinishInFlight();
        pendingCount = 0;
        CrushFront = CrushRear = CrushLeft = CrushRight = 0f;
        if (trafficBox != null)
        {
            trafficBox.center = trafficBoxCentre;
            trafficBox.size = trafficBoxSize;
        }
        if (animate && scaleFrom.IsCreated && touchedList.Length > 0)
        {
            NativeArray<float3>.Copy(displacement, scaleFrom);
            for (int i = 0; i < followers.Count; i++) followers[i].from = followers[i].offset;
            animating = true;
            animationTime = 0f;
            return;
        }
        animating = false;
        Restore();
    }

    private void Restore()
    {
        new TestDriveDeformJobs.RestoreJob
        {
            VertexCount = vertexCount, RestLocal = restLocal, RestNormal = restNormal, RestTangent = restTangent,
            VertexMesh = vertexMesh, VertexOffset = vertexOffset, MeshStride = meshStride, Displacement = displacement,
            Touched = touched, TouchedList = touchedList, VertexBuffer = vertexBuffer
        }.Run();
        UploadAll();
        ResetFollowers();
    }

    private void StepRepairAnimation()
    {
        animationTime += Time.deltaTime;
        float t = Mathf.Clamp01(animationTime / RepairAnimation);
        if (t >= 1f)
        {
            animating = false;
            Restore();
            return;
        }
        float factor = 1f - t * t * (3f - 2f * t);
        new TestDriveDeformJobs.ScaleJob { Factor = factor, TouchedList = touchedList, From = scaleFrom, Displacement = displacement, Moved = moved }.Run();
        MakeNormalJob().Run();
        UploadRanges();
        for (int i = 0; i < followers.Count; i++)
        {
            Follower f = followers[i];
            f.offset = f.from * factor;
            ApplyFollower(f);
        }
    }

    // ------------------------------------------------------------------ release

    /// <summary>Gives a traffic car its shared meshes back and frees everything (budget eviction).</summary>
    private void Release()
    {
        if (inFlight)
        {
            handle.Complete();
            inFlight = false;
        }
        ready = false;
        RestoreSources();
        ResetFollowers();
        followers.Clear();
        Dispose();
        Destroy(this);
    }

    private void RestoreSources()
    {
        for (int m = 0; m < parts.Count; m++)
        {
            Part part = parts[m];
            if (part.filter != null && part.clone != null && part.filter.sharedMesh == part.clone) part.filter.sharedMesh = part.source;
            if (part.clone != null) Destroy(part.clone);
            part.clone = null;
        }
    }

    private void OnDestroy()
    {
        if (inFlight)
        {
            handle.Complete();
            inFlight = false;
        }
        if (vehicle != null) vehicle.Repairing -= OnRepairing;
        trafficCars.Remove(this);
        pinnedCars.Remove(this);
        if (isTraffic)
        {
            RestoreSources();
            ResetFollowers();
            followers.Clear();
        }
        else
            for (int m = 0; m < parts.Count; m++)
                if (parts[m].clone != null) Destroy(parts[m].clone);
        ready = false;
        Dispose();
    }

    private void Dispose()
    {
        if (restLocal.IsCreated) restLocal.Dispose();
        if (restNormal.IsCreated) restNormal.Dispose();
        if (restTangent.IsCreated) restTangent.Dispose();
        if (restCar.IsCreated) restCar.Dispose();
        if (displacement.IsCreated) displacement.Dispose();
        if (scaleFrom.IsCreated) scaleFrom.Dispose();
        if (groupRestNormal.IsCreated) groupRestNormal.Dispose();
        if (maxDepth.IsCreated) maxDepth.Dispose();
        if (vertexBuffer.IsCreated) vertexBuffer.Dispose();
        if (stats.IsCreated) stats.Dispose();
        if (vertexMesh.IsCreated) vertexMesh.Dispose();
        if (vertexOffset.IsCreated) vertexOffset.Dispose();
        if (vertexGroup.IsCreated) vertexGroup.Dispose();
        if (meshStride.IsCreated) meshStride.Dispose();
        if (meshFirstVertex.IsCreated) meshFirstVertex.Dispose();
        if (groupVertexStart.IsCreated) groupVertexStart.Dispose();
        if (groupVertices.IsCreated) groupVertices.Dispose();
        if (groupTriangleStart.IsCreated) groupTriangleStart.Dispose();
        if (groupTriangles.IsCreated) groupTriangles.Dispose();
        if (cellStart.IsCreated) cellStart.Dispose();
        if (cellVertices.IsCreated) cellVertices.Dispose();
        if (groupsUpdated.IsCreated) groupsUpdated.Dispose();
        if (triangles.IsCreated) triangles.Dispose();
        if (carToMesh.IsCreated) carToMesh.Dispose();
        if (meshSkip.IsCreated) meshSkip.Dispose();
        if (touched.IsCreated) touched.Dispose();
        if (groupDirty.IsCreated) groupDirty.Dispose();
        if (meshRange.IsCreated) meshRange.Dispose();
        if (moved.IsCreated) moved.Dispose();
        if (touchedList.IsCreated) touchedList.Dispose();
        if (dirtyGroups.IsCreated) dirtyGroups.Dispose();
        if (movedGroups.IsCreated) movedGroups.Dispose();
    }

    // ------------------------------------------------------------------ diagnostics (crash bench and checks)

    /// <summary>Vertices now inside the driver's eye bubble that were outside it at rest, or closer than at rest;
    /// and the closest any vertex now is to the eye.</summary>
    public int CountInEyeBubble(out float closest)
    {
        closest = float.PositiveInfinity;
        if (!ready || !clamps) return 0;
        if (inFlight) FinishInFlight();
        int count = 0;
        for (int v = 0; v < vertexCount; v++)
        {
            float rest = math.length(restCar[v] - eyePoint);
            float now = math.length(restCar[v] + displacement[v] - eyePoint);
            closest = Mathf.Min(closest, now);
            if (now < Mathf.Min(EyeBubble, rest) - 1e-4f) count++;
        }
        return count;
    }

    /// <summary>How far the front of the body has been pushed back: the rest front edge minus the deformed front edge,
    /// over the middle of the car's width (|x| below <paramref name="halfWidth"/>).</summary>
    public float NoseRetreat(float halfWidth)
    {
        if (!ready) return 0f;
        if (inFlight) FinishInFlight();
        float rest = float.NegativeInfinity, now = float.NegativeInfinity;
        for (int v = 0; v < vertexCount; v++)
        {
            float3 p = restCar[v];
            if (math.abs(p.x) > halfWidth || p.y < 0.15f) continue;
            rest = Mathf.Max(rest, p.z);
            now = Mathf.Max(now, p.z + displacement[v].z);
        }
        return float.IsInfinity(rest) ? 0f : rest - now;
    }

    /// <summary>The deformed front edge (car-space z) over the middle of the car's width (|x| below
    /// <paramref name="halfWidth"/>, above the wheel bottoms).</summary>
    public float FrontmostZ(float halfWidth)
    {
        if (!ready) return float.NaN;
        if (inFlight) FinishInFlight();
        float front = float.NegativeInfinity;
        for (int v = 0; v < vertexCount; v++)
        {
            float3 p = restCar[v];
            if (math.abs(p.x) > halfWidth || p.y < 0.15f) continue;
            front = Mathf.Max(front, p.z + displacement[v].z);
        }
        return front;
    }

    /// <summary>The rearmost point any vertex from the front crumple zone has been pushed to (car-space z).</summary>
    public float DeepestFrontZ()
    {
        float deepest = float.PositiveInfinity;
        if (!ready) return deepest;
        for (int v = 0; v < vertexCount; v++)
        {
            if (math.lengthsq(displacement[v]) < 1e-8f) continue;
            float3 p = restCar[v];
            if (p.z < regions.FrontZ) continue;
            deepest = Mathf.Min(deepest, p.z + displacement[v].z);
        }
        return deepest;
    }

    public float FrontAxleZ => regions.FrontZ;

    /// <summary>The largest accumulated displacement of any vertex, and its component along a car-space direction.</summary>
    public float LargestDisplacement(Vector3 along, out float alongDepth)
    {
        alongDepth = 0f;
        float largest = 0f;
        if (!ready) return 0f;
        if (inFlight) FinishInFlight();
        float3 a = math.normalizesafe((float3)along);
        for (int v = 0; v < vertexCount; v++)
        {
            largest = Mathf.Max(largest, math.length(displacement[v]));
            alongDepth = Mathf.Max(alongDepth, math.dot(displacement[v], a));
        }
        return largest;
    }

    /// <summary>The largest gap between vertices that share a rest position within one mesh (a seam opening).</summary>
    public float SeamGap()
    {
        if (!ready) return 0f;
        if (inFlight) FinishInFlight();
        var first = new Dictionary<long, int>(vertexCount);
        float gap = 0f;
        for (int v = 0; v < vertexCount; v++)
        {
            if (math.lengthsq(displacement[v]) < 1e-12f && touched[v] == 0) continue;
            int3 q = (int3)math.round(restCar[v] * 10000f);
            long key = (((long)(q.x & 0xFFFFF)) << 40) ^ (((long)(q.y & 0xFFFFF)) << 20) ^ (q.z & 0xFFFFF) ^ ((long)vertexMesh[v] << 58);
            if (first.TryGetValue(key, out int other)) gap = Mathf.Max(gap, math.length(displacement[v] - displacement[other]));
            else first[key] = v;
        }
        // Also compare the untouched partners of touched vertices.
        for (int v = 0; v < vertexCount; v++)
        {
            int3 q = (int3)math.round(restCar[v] * 10000f);
            long key = (((long)(q.x & 0xFFFFF)) << 40) ^ (((long)(q.y & 0xFFFFF)) << 20) ^ (q.z & 0xFFFFF) ^ ((long)vertexMesh[v] << 58);
            if (first.TryGetValue(key, out int other) && other != v) gap = Mathf.Max(gap, math.length(displacement[v] - displacement[other]));
        }
        return gap;
    }

    /// <summary>True when every cloned mesh holds exactly its source's positions, normals and tangents again.</summary>
    public bool MatchesRest(out string detail)
    {
        detail = string.Empty;
        if (!ready) return true;
        if (inFlight) FinishInFlight();
        var a = new List<Vector3>();
        var b = new List<Vector3>();
        var ta = new List<Vector4>();
        var tb = new List<Vector4>();
        int bad = 0;
        for (int m = 0; m < parts.Count; m++)
        {
            Part part = parts[m];
            if (part.clone == null) continue;
            part.clone.GetVertices(a);
            part.source.GetVertices(b);
            bool same = a.Count == b.Count;
            for (int i = 0; same && i < a.Count; i++) same = a[i] == b[i] && a[i].x.Equals(b[i].x) && a[i].y.Equals(b[i].y) && a[i].z.Equals(b[i].z);
            part.clone.GetNormals(a);
            part.source.GetNormals(b);
            for (int i = 0; same && i < a.Count; i++) same = a[i].x.Equals(b[i].x) && a[i].y.Equals(b[i].y) && a[i].z.Equals(b[i].z);
            if (part.stride == 10)
            {
                part.clone.GetTangents(ta);
                part.source.GetTangents(tb);
                for (int i = 0; same && i < ta.Count; i++) same = ta[i].Equals(tb[i]);
            }
            if (same) continue;
            bad++;
            if (detail.Length < 200) detail += (detail.Length > 0 ? ", " : "") + part.source.name;
        }
        for (int v = 0; v < vertexCount && bad == 0; v++)
            if (math.lengthsq(displacement[v]) > 0f) { bad++; detail = "displacement left at vertex " + v; }
        for (int i = 0; i < followers.Count && bad == 0; i++)
        {
            Follower f = followers[i];
            if (f.node == null || !f.owned) continue;
            if (f.node.localPosition != f.restLocalPosition || f.node.localRotation != f.restLocalRotation)
            {
                bad++;
                detail = "rigid part " + f.node.name + " not back at rest";
            }
        }
        return bad == 0;
    }

    /// <summary>The deformable meshes, for logs.</summary>
    public string Describe()
    {
        var sb = new System.Text.StringBuilder();
        for (int m = 0; m < parts.Count; m++)
        {
            Part p = parts[m];
            if (sb.Length > 0) sb.Append("; ");
            sb.Append(p.source != null ? p.source.name : "?").Append(" ").Append(p.vertexCount).Append("v p").Append(p.priority);
        }
        return sb.ToString();
    }

    /// <summary>The source (shared) meshes this car deforms copies of.</summary>
    public void GetSourceMeshes(List<Mesh> into)
    {
        for (int m = 0; m < parts.Count; m++)
            if (parts[m].source != null) into.Add(parts[m].source);
    }
}
