// Lattice skinning of the deformable car meshes.
#define AAC_LATTICE
using System;
using System.Collections.Generic;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;
using Stopwatch = System.Diagnostics.Stopwatch;

/// <summary>What a tearable renderer is (TestDriveDeform.MarkTearable). Painted metal is never tearable.</summary>
public enum TestDriveTearKind : byte { BumperCover, Grille, LampLens, Fascia }

/// <summary>
/// The lattice half of <see cref="TestDriveDeform"/>: every deformable vertex is embedded in the car's coarse hex lattice
/// (TestDriveLattice: nodes and per-node deformation gradients in car space) by trilinear free-form deformation. Per
/// lattice step a Burst job skins the vertices of the cells that moved: position = rest + the trilinear blend of the
/// corner node displacements, normal = cofactor(F) times the rest normal, tangent = F times the rest tangent, F being the
/// trilinear blend of the corner gradients; then a fold layer (sheet metal keeps its length: a panel shortened in its own
/// plane folds into flat facets and tight creases instead of stretching), a local imprint layer (poles and bumper edges
/// press their own shape in; wall planes flatten by at most 3 cm), the eye-bubble and steering-wheel clamp. Tearable
/// meshes (MarkTearable) lose the triangles that stretch, shrink or flip too far. Rigid followers move and turn with the
/// lattice. A car without a lattice keeps its shape (the old per-impact dent path is gone).
/// Written for this project; the job layout follows keenanwoodall/Deform's LatticeDeformer (MIT), from which no code is
/// copied.
/// </summary>
public sealed partial class TestDriveDeform
{
    public enum Mode { Legacy, Lattice }

    /// <summary>Lattice (the default: the meshes follow the car's TestDriveLattice) or Legacy, which now only
    /// means no skinning: the old per-impact dent path (depth = k dv within region limits) was removed, so a Legacy car
    /// keeps its shape. The environment variable AAC_DEFORM_MODE=Lattice or Legacy overrides it at start.</summary>
    public static Mode DeformMode = Mode.Lattice;

    /// <summary>Raised when tearable triangles collapse: renderer, car-space centre of the torn triangles, their number.</summary>
    public event Action<Renderer, Vector3, int> Torn;

    // ------------------------------------------------------------------ registries (static, reset per play session)

    private struct Embedded
    {
        public MeshFilter Filter;
        public float FoldLambda;
        public bool OnlyWhileVisible;
    }

    private static readonly Dictionary<Renderer, TestDriveTearKind> tearables = new Dictionary<Renderer, TestDriveTearKind>();
    private static readonly Dictionary<Transform, List<Embedded>> embedded = new Dictionary<Transform, List<Embedded>>();
    private static bool gpuForced;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetSkinStatics()
    {
        tearables.Clear();
        embedded.Clear();
        DeformMode = Mode.Lattice;
        string mode = Environment.GetEnvironmentVariable("AAC_DEFORM_MODE");
        if (!string.IsNullOrEmpty(mode))
        {
            if (string.Equals(mode.Trim(), "Lattice", StringComparison.OrdinalIgnoreCase)) DeformMode = Mode.Lattice;
            else if (string.Equals(mode.Trim(), "Legacy", StringComparison.OrdinalIgnoreCase)) DeformMode = Mode.Legacy;
        }
        gpuForced = Environment.GetEnvironmentVariable("AAC_DEFORM_GPU") == "1";
    }

    /// <summary>The deformer of a car root, or null.</summary>
    public static TestDriveDeform Of(Transform car) => car != null ? car.GetComponent<TestDriveDeform>() : null;

    /// <summary>Marks a renderer as tearable plastic or glass (bumper cover, grille, lamp lens, fascia). Call from any
    /// build step before 400 (deformation); a later call applies to an already built car at once.</summary>
    public static void MarkTearable(Renderer r, TestDriveTearKind kind)
    {
        if (r == null) return;
        tearables[r] = kind;
        TestDriveDeform owner = r.GetComponentInParent<TestDriveDeform>();
        if (owner == null || !owner.ready) return;
        bool changed = false;
        for (int m = 0; m < owner.parts.Count; m++)
            if (owner.parts[m].renderer == r && owner.parts[m].tearKind != (int)kind)
            {
                owner.parts[m].tearKind = (int)kind;
                changed = true;
            }
        if (changed && owner.skinActive) owner.BuildTearables();
    }

    /// <summary>An extra mesh embedded in the car's lattice like the body (P7's internals and crash kits): it folds with
    /// the given wavelength (0.05 m for members) and counts inside the vertex budget. With onlyWhileVisible it is skinned
    /// only while its renderer is visible. Call before build step 400.</summary>
    public static void AddEmbedded(Transform car, MeshFilter filter, float foldLambda, bool skinOnlyWhileVisible)
    {
        if (car == null || filter == null) return;
        if (!embedded.TryGetValue(car, out List<Embedded> list))
        {
            list = new List<Embedded>();
            embedded[car] = list;
        }
        for (int i = 0; i < list.Count; i++)
            if (list[i].Filter == filter) { list.RemoveAt(i); break; }
        list.Add(new Embedded { Filter = filter, FoldLambda = foldLambda, OnlyWhileVisible = skinOnlyWhileVisible });
    }

    private static bool IsEmbedded(Transform root, MeshFilter filter, out Embedded e)
    {
        e = default;
        if (root == null || filter == null || !embedded.TryGetValue(root, out List<Embedded> list)) return false;
        for (int i = 0; i < list.Count; i++)
            if (list[i].Filter == filter) { e = list[i]; return true; }
        return false;
    }

    private static void AddEmbeddedCandidates(Transform root, List<MeshRenderer> into)
    {
        if (root == null || !embedded.TryGetValue(root, out List<Embedded> list)) return;
        for (int i = 0; i < list.Count; i++)
        {
            MeshFilter f = list[i].Filter;
            if (f == null || f.sharedMesh == null) continue;
            MeshRenderer r = f.GetComponent<MeshRenderer>();
            if (r != null && !into.Contains(r)) into.Add(r);
        }
    }

    // ------------------------------------------------------------------ tuning

    private const float DirtyMove = 0.0005f;          // a node that moved more than 0.5 mm since the last skin dirties its cells
    private const float ImprintCap = 0.25f, PlaneFlatten = 0.03f, ImprintBand = 0.2f;
    private const float FoldBody = 0.14f, FoldBumper = 0.09f, FoldMember = 0.05f;
    private const float TearDisplacement = 0.08f;
    private const float SkinBoundsMargin = 0.1f;
    private const int SkinBatch = 256;

    private static readonly ProfilerMarker SkinMarker = new ProfilerMarker("TestDrive.Lattice.Skin");

    // ------------------------------------------------------------------ lattice state

    private bool skinActive;                 // this car skins from a lattice (DeformMode Lattice and a lattice exists)
    private bool ownGrid;                    // self-test lattice built here (no TestDriveLattice)
    private int nodeCount, cellCount;
    private NativeArray<float3> restNodes, nodesNow, nodeDisp, lastSkinned;
    private NativeArray<float3x3> nodeF;
    private NativeArray<int> corners;        // 8 per cell, ordered x + 2y + 4z
    private NativeArray<float3> cellLo, cellHi;
    private NativeArray<byte> cellGroup, cellDirty, cellForce;
    private NativeArray<int> groupCellStart, groupCells;
    private NativeArray<TestDriveDeformSkinJobs.Embed> embed;
    private NativeArray<uint> foldNormal;
    private NativeArray<float4> imprint;     // xyz: rest-space imprint offset; w: the base depth along it when it was set
    private NativeArray<byte> vertexFlags;
    private NativeArray<float4x4> meshToCarM, carToMeshM;
    private NativeArray<float> meshLambda;
    private NativeArray<byte> meshForce;
    private NativeArray<int2> normalRange;
    private NativeArray<byte> blockDirty;    // per 1024-vertex block of each mesh: rewritten since the last upload
    private NativeArray<int> meshBlockStart;
    private const int BlockShift = 10;
    private const int QuestUploadBytes = 1 << 20;
    private int uploadCursor;
    private NativeArray<float> skinStats;    // [0] dirty cells, [1] max node displacement, [2] vertices skinned, [3] largest displacement
    private NativeArray<TestDriveDeformSkinJobs.Shape> shapes;
    private int shapeCount;
    private NativeList<int> imprintMoved;
    private NativeArray<int> tearTriangles;  // car-wide triangle ids of tearable parts
    private NativeArray<byte> tearFlags;
    private NativeList<int> newTorn;
    private JobHandle skinHandle;
    private bool skinInFlight, skinPendingUpload, skinNeedsSchedule;
    private int lastUploadFrame = -10;
    private long skinMainTicks;
    private float imprintScale = 1f;
    private bool suppressUntilRest;
    /// <summary>Every clone holds exactly its rest data (a repair's or the setup's full upload) and nothing was skinned since:
    /// a lattice step with its nodes at rest then has nothing to show (skinning the rest pose again would only add the
    /// rounding of the trilinear map to the exact rest data).</summary>
    private bool skinAtRest;
    private float suppressSince;
    private bool latticeImpactPending;
    private Report latticeReport;
    private readonly List<int2> accumulated = new List<int2>();
    private int2[] uploadRange = Array.Empty<int2>();
    private Bounds[] restLocalBounds = Array.Empty<Bounds>();
    private float3 carCentre;

    private sealed class TearState
    {
        public NativeArray<ushort> current16, original16;
        public NativeArray<uint> current32, original32;
        public bool wide;
        public int[] subTriangleStart = Array.Empty<int>(), subIndexStart = Array.Empty<int>();
        public byte[] collapsed = Array.Empty<byte>();
        public int dirtyLo = int.MaxValue, dirtyHi = -1;
        public int collapsedCount;
    }

    private struct LatticeFollower
    {
        public int cell;
        public float3 uvw;
        public float3 centre;          // car space, rest
        public Matrix4x4 carToParent;
        public Vector3 restCarPosition;
        public Quaternion restCarRotation;
        public Vector3 appliedPosition;
        public Quaternion appliedRotation;
    }

    private LatticeFollower[] latticeFollowers = Array.Empty<LatticeFollower>();

#if AAC_LATTICE
    private TestDriveLattice lattice;
    private int latticeVersion = -1;
#endif

    /// <summary>True when this car's meshes follow a lattice.</summary>
    public bool LatticeSkinned => skinActive;

    // ------------------------------------------------------------------ setup

    /// <summary>Per part, after the legacy setup: the part's group, fold wavelength, tear kind and visibility rule.</summary>
    private void ConfigurePart(Transform root, Part part)
    {
        part.renderer = part.filter != null ? part.filter.GetComponent<MeshRenderer>() : null;
        part.tearKind = part.renderer != null && tearables.TryGetValue(part.renderer, out TestDriveTearKind kind) ? (int)kind : -1;
        if (IsEmbedded(root, part.filter, out Embedded e))
        {
            part.lambda = Mathf.Max(0f, e.FoldLambda);
            part.visibleOnly = e.OnlyWhileVisible;
            part.embedded = true;
            return;
        }
        string n = part.source != null ? part.source.name : string.Empty;
        bool bumper = TestDriveWheelRig.Has(n, "bumper") || TestDriveWheelRig.Has(part.filter.name, "bumper") || part.tearKind == (int)TestDriveTearKind.BumperCover ||
                      part.tearKind == (int)TestDriveTearKind.Fascia;
        if (part.priority == 1 || part.tearKind == (int)TestDriveTearKind.LampLens) part.lambda = 0f;      // glass and lamps do not fold
        else if (bumper || part.priority == 2) part.lambda = FoldBumper;
        else part.lambda = FoldBody;
    }

    /// <summary>Embeds the car in its lattice (or, for the self-test, in a grid built here). False leaves the car on the
    /// legacy path.</summary>
    private bool SetupSkin(Transform root, Bounds body, bool selfTestGrid)
    {
        long start = Stopwatch.GetTimestamp();
        ownGrid = false;
        bool ok = false;
#if AAC_LATTICE
        if (!selfTestGrid)
        {
            lattice = isTraffic ? TestDriveLattice.EnsureTraffic(root) : TestDriveLattice.Of(root);
            if (lattice != null && lattice.Ready) ok = CopyLattice(lattice);
        }
#endif
        if (!ok && selfTestGrid) ok = BuildOwnGrid(body);
        if (!ok) return false;

        int v = vertexCount, meshCount = parts.Count;
        embed = new NativeArray<TestDriveDeformSkinJobs.Embed>(v, Allocator.Persistent);
        foldNormal = new NativeArray<uint>(v, Allocator.Persistent);
        imprint = new NativeArray<float4>(v, Allocator.Persistent);
        vertexFlags = new NativeArray<byte>(v, Allocator.Persistent);
        meshToCarM = new NativeArray<float4x4>(meshCount, Allocator.Persistent);
        carToMeshM = new NativeArray<float4x4>(meshCount, Allocator.Persistent);
        meshLambda = new NativeArray<float>(meshCount, Allocator.Persistent);
        meshForce = new NativeArray<byte>(meshCount, Allocator.Persistent);
        normalRange = new NativeArray<int2>(meshCount, Allocator.Persistent);
        meshBlockStart = new NativeArray<int>(meshCount + 1, Allocator.Persistent);
        for (int m = 0; m < meshCount; m++)
            meshBlockStart[m + 1] = meshBlockStart[m] + ((parts[m].vertexCount + (1 << BlockShift) - 1) >> BlockShift);
        blockDirty = new NativeArray<byte>(meshBlockStart[meshCount], Allocator.Persistent);
        skinStats = new NativeArray<float>(4, Allocator.Persistent);
        shapes = new NativeArray<TestDriveDeformSkinJobs.Shape>(8, Allocator.Persistent);
        imprintMoved = new NativeList<int>(1024, Allocator.Persistent);
        newTorn = new NativeList<int>(256, Allocator.Persistent);
        uploadRange = new int2[meshCount];
        for (int m = 0; m < meshCount; m++) uploadRange[m] = new int2(int.MaxValue, -1);
        restLocalBounds = new Bounds[meshCount];
        var meshGroup = new NativeArray<byte>(meshCount, Allocator.TempJob);
        for (int m = 0; m < meshCount; m++)
        {
            Part part = parts[m];
            meshToCarM[m] = part.restPose;
            carToMeshM[m] = part.restPose.inverse;
            meshLambda[m] = part.lambda;
            meshGroup[m] = (byte)math.clamp(GroupOfPart(part), 0, 255);
            restLocalBounds[m] = part.source.bounds;
        }

        // Cells per group.
        int groups = 1;
        for (int c = 0; c < cellCount; c++) groups = math.max(groups, cellGroup[c] + 1);
        groupCellStart = new NativeArray<int>(groups + 1, Allocator.Persistent);
        groupCells = new NativeArray<int>(cellCount, Allocator.Persistent);
        for (int c = 0; c < cellCount; c++) groupCellStart[cellGroup[c] + 1]++;
        for (int g = 0; g < groups; g++) groupCellStart[g + 1] += groupCellStart[g];
        var fill = new int[groups];
        for (int c = 0; c < cellCount; c++)
        {
            int g = cellGroup[c];
            groupCells[groupCellStart[g] + fill[g]++] = c;
        }

        new TestDriveDeformSkinJobs.LocateJob
        {
            RestCar = restCar, VertexMesh = vertexMesh, MeshGroup = meshGroup, RestNodes = restNodes, Corners = corners, CellLo = cellLo,
            CellHi = cellHi, GroupCellStart = groupCellStart, GroupCells = groupCells, Groups = groups, Embed = embed, Flags = vertexFlags
        }.Schedule(v, 512).Complete();
        meshGroup.Dispose();

        var map = new NativeParallelHashMap<int4, int>(v, Allocator.TempJob);
        var sum = new NativeArray<float3>(v, Allocator.TempJob);
        new TestDriveDeformSkinJobs.FoldNormalJob
        {
            VertexCount = v, RestCar = restCar, VertexMesh = vertexMesh, VertexGroup = vertexGroup, GroupRestNormal = groupRestNormal,
            RestNormal = restNormal, CarToMesh = carToMeshM, Map = map, Sum = sum, FoldNormal = foldNormal
        }.Run();
        map.Dispose();
        sum.Dispose();

        int tearCount = BuildTearables();

        float3 lo = new float3(float.MaxValue), hi = new float3(float.MinValue);
        for (int n = 0; n < nodeCount; n++)
        {
            lo = math.min(lo, restNodes[n]);
            hi = math.max(hi, restNodes[n]);
        }
        carCentre = (lo + hi) * 0.5f;

        SetupLatticeFollowers();
        skinActive = true;
        SetupGpu();
        WarmSkin();
        NativeBytes += v * (8L + 4 + 16 + 1) + nodeCount * (12L * 4 + 36) + cellCount * (32L + 24 + 3) + meshCount * 140L + tearCount * 5L;
        float ms = (float)((Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency);
        int outside = 0;
        for (int i = 0; i < v; i++) outside += (vertexFlags[i] & TestDriveDeformSkinJobs.FlagOutside) != 0 ? 1 : 0;
        Debug.Log("[Test Drive] Lattice skin of " + root.name + ": " + v + " vertices in " + cellCount + " cells (" + nodeCount + " nodes, " +
                  groups + " groups" + (ownGrid ? ", self-test grid" : "") + "), " + outside + " outside every cell follow the nearest, " +
                  tearCount + " tearable triangles, embedded in " + ms.ToString("0.0") + " ms");
#if AAC_LATTICE
        if (lattice != null) lattice.Stepped += OnLatticeStepped;
#endif
        return true;
    }

    /// <summary>The triangle list of the tearable parts (setup, or a MarkTearable after it). A torn part's own flags
    /// stay in its tear state.</summary>
    private int BuildTearables()
    {
        if (skinInFlight) CompleteSkin(false);
        var tear = new List<int>();
        bool leftGpu = false;
        for (int m = 0; m < parts.Count; m++)
        {
            Part part = parts[m];
            if (part.tearKind < 0) continue;
            EnsureTearState(part);
            if (part.tear == null) continue;
            if (part.gpu)
            {
                // Tearable meshes are measured on the CPU: this one leaves the GPU path, its CPU copy made current.
                if (cpuStale) SkinGpuMeshesOnCpu(m);
                part.gpu = false;
                gpuMeshes--;
                part.stale = true;
                leftGpu = true;
            }
            for (int t = 0; t < part.triangleCount; t++) tear.Add(part.firstTriangle + t);
        }
        if (leftGpu && gpuCommands != null) RecordGpuCommands();
        if (tearTriangles.IsCreated) tearTriangles.Dispose();
        if (tearFlags.IsCreated) tearFlags.Dispose();
        tearTriangles = new NativeArray<int>(tear.Count, Allocator.Persistent);
        for (int i = 0; i < tear.Count; i++) tearTriangles[i] = tear[i];
        tearFlags = new NativeArray<byte>(tear.Count, Allocator.Persistent);
        for (int i = 0; i < tear.Count; i++)
        {
            int t = tear[i];
            Part part = parts[vertexMesh[triangles[t].x]];
            int local = t - part.firstTriangle;
            if (part.tear != null && local < part.tear.collapsed.Length && part.tear.collapsed[local] != 0) tearFlags[i] = 1;
        }
        return tear.Count;
    }

    /// <summary>Every job of the lattice path once on nothing (the lattice at rest, no cell dirty), so the editor's
    /// Burst compilation happens here in the fade and not on the first hit.</summary>
    private void WarmSkin()
    {
        ScheduleSkin(default, Stopwatch.GetTimestamp());
        CompleteSkin(false);
        skinPendingUpload = false;
        for (int m = 0; m < uploadRange.Length; m++) uploadRange[m] = new int2(int.MaxValue, -1);
        new TestDriveDeformSkinJobs.GatherJob
        {
            VertexCount = vertexCount, Embed = embed, Flags = vertexFlags, CellDirty = cellDirty, VertexMesh = vertexMesh, MeshSkip = meshSkip,
            Moved = imprintMoved
        }.Run();
        TestDriveDeformJobs.NormalJob normals = MakeNormalJob();
        normals.Moved = imprintMoved;
        normals.MeshRange = normalRange;
        normals.WritePositions = false;
        normals.Run();
        MakeNormalGroupJob().Schedule(dirtyGroups, 16).Complete();
        new TestDriveDeformSkinJobs.TearJob
        {
            Triangles = triangles, TearTriangles = tearTriangles, TearFlags = tearFlags, RestCar = restCar, Displacement = displacement,
            Embed = embed, CellDirty = cellDirty, MinDisplacement = TearDisplacement, NewTorn = newTorn
        }.Run();
        new TestDriveDeformSkinJobs.ScrapeJob
        {
            Hit = new TestDriveDeformJobs.Impact { Point = grid.Origin - new float3(10f), Dir = new float3(0f, 0f, -1f), Radius = 0.01f, Depth = 0f },
            Grid = grid, CellStart = cellStart, CellVertices = cellVertices, RestCar = restCar, Displacement = displacement, Embed = embed,
            Imprint = imprint, CellForce = cellForce, Moved = moved
        }.Run();
        new TestDriveDeformSkinJobs.ClearForceJob { CellForce = cellForce, MeshForce = meshForce }.Run();
        imprintMoved.Clear();
        newTorn.Clear();
        moved.Clear();
        // Built inside the fade, while the car is hidden: nothing has moved, so nothing is stale.
        for (int m = 0; m < parts.Count; m++) parts[m].stale = false;
        skinAtRest = true;
    }

    private int GroupOfPart(Part part)
    {
#if AAC_LATTICE
        if (lattice != null && part.renderer != null) return math.max(0, lattice.GroupOf(part.renderer));
#endif
        return 0;
    }

#if AAC_LATTICE
    /// <summary>Copies the lattice's rest topology; the cell corners are reordered to x + 2y + 4z by their rest positions
    /// and each cell's group is found by asking the lattice to locate the cell's centre in each group.</summary>
    private bool CopyLattice(TestDriveLattice l)
    {
        l.Handle.Complete();
        nodeCount = l.RestNodes.Length;
        cellCount = l.CellCorners.Length / 8;
        if (nodeCount == 0 || cellCount == 0) return false;
        AllocateLattice();
        NativeArray<float3>.Copy(l.RestNodes, restNodes, nodeCount);
        NativeArray<float3>.Copy(l.RestNodes, nodesNow, nodeCount);
        NativeArray<float3>.Copy(l.RestNodes, lastSkinned, nodeCount);
        for (int n = 0; n < nodeCount; n++) nodeF[n] = float3x3.identity;
        for (int c = 0; c < cellCount; c++)
        {
            float3 lo = l.CellMin[c], hi = l.CellMax[c];
            OrderCorners(c, l.CellCorners);
            cellLo[c] = math.min(lo, hi);
            cellHi[c] = math.max(lo, hi);
        }
        int maxGroup = 0;
        for (int m = 0; m < parts.Count; m++) maxGroup = math.max(maxGroup, GroupOfPart(parts[m]));
        for (int c = 0; c < cellCount; c++)
        {
            float3 centre = (cellLo[c] + cellHi[c]) * 0.5f;
            cellGroup[c] = 255;
            for (int g = 0; g <= maxGroup && cellGroup[c] == 255; g++)
                if (l.Locate(centre, g, out TestDriveLatticeCoord coord) && coord.Cell == c) cellGroup[c] = (byte)g;
            if (cellGroup[c] == 255) cellGroup[c] = (byte)(maxGroup + 1);   // a group no mesh uses
        }
        return true;
    }

    private void OrderCorners(int c, NativeArray<int> source)
    {
        float3 centre = float3.zero;
        for (int k = 0; k < 8; k++) centre += restNodes[source[c * 8 + k]];
        centre *= 0.125f;
        int used = 0;
        bool clean = true;
        for (int k = 0; k < 8; k++)
        {
            int n = source[c * 8 + k];
            float3 d = restNodes[n] - centre;
            int index = (d.x > 0f ? 1 : 0) | (d.y > 0f ? 2 : 0) | (d.z > 0f ? 4 : 0);
            if ((used & (1 << index)) != 0) clean = false;
            used |= 1 << index;
            corners[c * 8 + index] = n;
        }
        if (!clean || used != 255)
            for (int k = 0; k < 8; k++) corners[c * 8 + k] = source[c * 8 + k];
    }
#endif

    private void AllocateLattice()
    {
        restNodes = new NativeArray<float3>(nodeCount, Allocator.Persistent);
        nodesNow = new NativeArray<float3>(nodeCount, Allocator.Persistent);
        nodeDisp = new NativeArray<float3>(nodeCount, Allocator.Persistent);
        lastSkinned = new NativeArray<float3>(nodeCount, Allocator.Persistent);
        nodeF = new NativeArray<float3x3>(nodeCount, Allocator.Persistent);
        corners = new NativeArray<int>(cellCount * 8, Allocator.Persistent);
        cellLo = new NativeArray<float3>(cellCount, Allocator.Persistent);
        cellHi = new NativeArray<float3>(cellCount, Allocator.Persistent);
        cellGroup = new NativeArray<byte>(cellCount, Allocator.Persistent);
        cellDirty = new NativeArray<byte>(cellCount, Allocator.Persistent);
        cellForce = new NativeArray<byte>(cellCount, Allocator.Persistent);
    }

    /// <summary>Self-test lattice: a regular grid of about 0.35 m cells over the body, one group.</summary>
    private bool BuildOwnGrid(Bounds body)
    {
        Bounds b = body;
        b.Expand(0.1f);
        int3 cells = math.max(1, (int3)math.ceil((float3)b.size / 0.35f));
        int3 dims = cells + 1;
        nodeCount = dims.x * dims.y * dims.z;
        cellCount = cells.x * cells.y * cells.z;
        AllocateLattice();
        float3 step = (float3)b.size / cells, origin = b.min;
        for (int z = 0; z < dims.z; z++)
        for (int y = 0; y < dims.y; y++)
        for (int x = 0; x < dims.x; x++)
        {
            int n = (z * dims.y + y) * dims.x + x;
            float3 p = origin + step * new float3(x, y, z);
            restNodes[n] = p;
            nodesNow[n] = p;
            lastSkinned[n] = p;
            nodeF[n] = float3x3.identity;
        }
        for (int z = 0; z < cells.z; z++)
        for (int y = 0; y < cells.y; y++)
        for (int x = 0; x < cells.x; x++)
        {
            int c = (z * cells.y + y) * cells.x + x;
            for (int k = 0; k < 8; k++)
                corners[c * 8 + k] = ((z + (k >> 2)) * dims.y + (y + ((k >> 1) & 1))) * dims.x + (x + (k & 1));
            cellLo[c] = restNodes[corners[c * 8]];
            cellHi[c] = restNodes[corners[c * 8 + 7]];
            cellGroup[c] = 0;
        }
        ownGrid = true;
        return true;
    }

    private void EnsureTearState(Part part)
    {
        if (part.tear != null || part.clone == null) return;
        var s = new TearState();
        Mesh mesh = part.clone;
        s.wide = mesh.indexFormat == IndexFormat.UInt32;
        int subs = mesh.subMeshCount;
        s.subTriangleStart = new int[subs + 1];
        s.subIndexStart = new int[subs];
        int total = 0;
        for (int i = 0; i < subs; i++)
        {
            SubMeshDescriptor d = mesh.GetSubMesh(i);
            s.subTriangleStart[i] = total;
            s.subIndexStart[i] = d.indexStart;
            total += d.topology == MeshTopology.Triangles ? d.indexCount / 3 : 0;
        }
        s.subTriangleStart[subs] = total;
        s.collapsed = new byte[total];
        using (Mesh.MeshDataArray data = Mesh.AcquireReadOnlyMeshData(mesh))
        {
            if (s.wide)
            {
                NativeArray<uint> idx = data[0].GetIndexData<uint>();
                s.current32 = new NativeArray<uint>(idx, Allocator.Persistent);
                s.original32 = new NativeArray<uint>(idx, Allocator.Persistent);
            }
            else
            {
                NativeArray<ushort> idx = data[0].GetIndexData<ushort>();
                s.current16 = new NativeArray<ushort>(idx, Allocator.Persistent);
                s.original16 = new NativeArray<ushort>(idx, Allocator.Persistent);
            }
        }
        part.tear = s;
    }

    private static void DisposeTear(Part part)
    {
        TearState s = part.tear;
        if (s == null) return;
        if (s.current16.IsCreated) s.current16.Dispose();
        if (s.original16.IsCreated) s.original16.Dispose();
        if (s.current32.IsCreated) s.current32.Dispose();
        if (s.original32.IsCreated) s.original32.Dispose();
        part.tear = null;
    }

    /// <summary>Rigid parts (over the budget) follow the lattice: each is embedded at its rest centre and moves and turns
    /// with the lattice there (rotation = the polar part of F).</summary>
    private void SetupLatticeFollowers()
    {
        latticeFollowers = new LatticeFollower[followers.Count];
        for (int i = 0; i < followers.Count; i++)
        {
            Follower f = followers[i];
            if (f.node == null || f.parent == null) continue;
            Matrix4x4 parentToCar = transform.worldToLocalMatrix * f.parent.localToWorldMatrix;
            Vector3 restPos = parentToCar.MultiplyPoint3x4(f.restLocalPosition);
            Quaternion restRot = parentToCar.rotation * f.restLocalRotation;
            float3 centre = f.restCentre;
            LocateOne(centre, 0, out int cell, out float3 uvw);
            latticeFollowers[i] = new LatticeFollower
            {
                cell = cell, uvw = uvw, centre = centre, carToParent = parentToCar.inverse, restCarPosition = restPos, restCarRotation = restRot,
                appliedPosition = f.restLocalPosition, appliedRotation = f.restLocalRotation
            };
        }
    }

    /// <summary>Main-thread locate of one point (followers): the containing cell of the group, else the nearest.</summary>
    private void LocateOne(float3 p, int group, out int cell, out float3 uvw)
    {
        cell = 0;
        float best = float.MaxValue;
        for (int c = 0; c < cellCount; c++)
        {
            if (cellGroup[c] != group) continue;
            float d = math.length(math.max(0f, math.max(cellLo[c] - p, p - cellHi[c])));
            if (d < best)
            {
                best = d;
                cell = c;
                if (d <= 0f) break;
            }
        }
        uvw = TestDriveDeformSkinJobs.InverseTrilinear(p, cell, corners, restNodes, cellLo[cell], cellHi[cell]);
        uvw = math.clamp(uvw, -1f, 2f);
    }

    // ------------------------------------------------------------------ per lattice step

#if AAC_LATTICE
    private void OnLatticeStepped(TestDriveLattice l)
    {
        if (!skinActive || l != lattice) return;
        if (skinInFlight && !skinHandle.IsCompleted && !RunJobsInline)
        {
            // The previous chain is still on the workers (a big car in a big crash): this step is not waited for; the
            // newest lattice state is skinned as soon as that chain is done (LateUpdate or the next step).
            skinStepMissed = true;
            return;
        }
        StepFromLattice(l);
    }

    private bool skinStepMissed;

    /// <summary>Picks up the previous chain (uploading it when due), copies the lattice's nodes and gradients and its
    /// obstacles, and schedules the next skin chain.</summary>
    private void StepFromLattice(TestDriveLattice l)
    {
        skinStepMissed = false;
        long start = Stopwatch.GetTimestamp();
        // The previous chain (scheduled one step ago, usually finished during rendering) is picked up and uploaded
        // before the next one writes the vertex buffer again.
        CompleteSkin(UploadDue);
        l.Handle.Complete();
        NativeArray<float3>.Copy(l.Nodes, nodesNow, nodeCount);
        NativeArray<float3x3>.Copy(l.NodeF, nodeF, nodeCount);
        GatherShapes(l);
        latticeVersion = l.Version;
        if (suppressUntilRest)
        {
            // After an instant repair the lattice may still ease its nodes back: those steps are not shown.
            if (!l.Active && !NodesAtRest() && Time.time - suppressSince < 1.5f) return;
            suppressUntilRest = false;
            if (!l.Active)
            {
                NativeArray<float3>.Copy(nodesNow, lastSkinned, nodeCount);
                return;
            }
        }
        if (skinAtRest && !l.Active && NodesAtRest())
        {
            // the eased repair's last steps (and its finish) land exactly on the rest pose the meshes already hold
            NativeArray<float3>.Copy(nodesNow, lastSkinned, nodeCount);
            return;
        }
        long probe = TestDriveCrash.ProbeBegin();
        ScheduleSkin(default, start);
        TestDriveCrash.ProbeEnd(probe);
    }

    /// <summary>Narrow obstacles (poles, bumper edges) imprint their shape; wall planes and the faces of wide boxes
    /// flatten by at most 3 cm. The road plane is left out.</summary>
    private void GatherShapes(TestDriveLattice l)
    {
        shapeCount = 0;
        int count = math.min(l.ObstacleCount, l.Obstacles.IsCreated ? l.Obstacles.Length : 0);
        for (int i = 0; i < count && shapeCount < shapes.Length; i++)
        {
            TestDriveObstacle o = l.Obstacles[i];
            if (o.Ground) continue;
            var s = new TestDriveDeformSkinJobs.Shape { C = o.Centre, Band = ImprintBand };
            float3 toCar = carCentre - (float3)o.Centre;
            if (o.Kind == TestDriveObstacle.Plane)
            {
                float3 normal = math.normalizesafe(o.Axes.c1, new float3(0f, 1f, 0f));
                if (math.dot(toCar, normal) < 0f) normal = -normal;
                s.Plane = 1;
                s.D = normal;
            }
            else if (!o.Narrow && o.Kind == TestDriveObstacle.Box)
            {
                // A wide box (a wall): its face toward the car flattens like a plane.
                float3 h = o.HalfExtents;
                float3 a0 = o.Axes.c0, a1 = o.Axes.c1, a2 = o.Axes.c2;
                float d0 = math.dot(toCar, a0) / math.max(h.x, 1e-3f), d1 = math.dot(toCar, a1) / math.max(h.y, 1e-3f), d2 = math.dot(toCar, a2) / math.max(h.z, 1e-3f);
                float3 axis;
                float extent;
                if (math.abs(d0) >= math.abs(d1) && math.abs(d0) >= math.abs(d2)) { axis = a0 * math.sign(d0); extent = h.x; }
                else if (math.abs(d1) >= math.abs(d2)) { axis = a1 * math.sign(d1); extent = h.y; }
                else { axis = a2 * math.sign(d2); extent = h.z; }
                s.Plane = 1;
                s.D = math.normalizesafe(axis, new float3(0f, 0f, -1f));
                s.C = (float3)o.Centre + s.D * extent;
            }
            else if (o.Narrow)
            {
                float3 axis = float3.zero;
                float halfLength = 0f, radius = math.max(0.02f, o.Radius);
                if (o.Kind == TestDriveObstacle.Capsule)
                {
                    axis = math.normalizesafe(o.Axes.c1, new float3(0f, 1f, 0f));
                    halfLength = math.max(0f, o.HalfExtents.y);
                }
                else if (o.Kind == TestDriveObstacle.Box)
                {
                    // A narrow box (a bumper edge, a post): a capsule along its longest axis, as thick as its thinnest.
                    float3 h = o.HalfExtents;
                    int longest = h.x >= h.y && h.x >= h.z ? 0 : h.y >= h.z ? 1 : 2;
                    axis = math.normalizesafe(longest == 0 ? o.Axes.c0 : longest == 1 ? o.Axes.c1 : o.Axes.c2);
                    float along = longest == 0 ? h.x : longest == 1 ? h.y : h.z;
                    float a = longest == 0 ? h.y : h.x, b = longest == 2 ? h.y : h.z;
                    radius = math.max(0.02f, math.min(a, b));
                    halfLength = math.max(0f, along - radius);
                }
                toCar -= math.dot(toCar, axis) * axis;
                s.A = axis;
                s.HalfLength = halfLength;
                s.Radius = radius;
                s.D = math.normalizesafe(toCar, new float3(0f, 0f, -1f));
            }
            else continue;
            shapes[shapeCount++] = s;
        }
    }
#endif

    private bool NodesAtRest()
    {
        for (int n = 0; n < nodeCount; n++)
            if (math.lengthsq(nodesNow[n] - restNodes[n]) > 1e-10f) return false;
        return true;
    }

    /// <summary>Schedules dirty cells, skin, ranges, the imprint normals and the tear test; LateUpdate uploads.</summary>
    private void ScheduleSkin(JobHandle dependsOn, long startTicks)
    {
        skinAtRest = false;
        using (SkinMarker.Auto())
        {
            for (int m = 0; m < parts.Count; m++)
            {
                Part part = parts[m];
                // A part taken off the car (a detached bumper) or hidden keeps its shape; once it is shown again it is
                // skinned whole. An embedded part marked so is skinned only while it is visible.
                if (part.gpu && (shapeCount == 0 || cpuSkinGpuMeshes == 0))
                {
                    meshSkip[m] = 1;     // skinned on the GPU (DispatchGpu keeps its stale state)
                    continue;
                }
                bool skip = part.clone == null || !Shown(part);
                if (skip) part.stale = true;
                else if (part.stale)
                {
                    part.stale = false;
                    meshForce[m] = 1;
                }
                meshSkip[m] = (byte)(skip ? 1 : 0);
            }
            var dirtyJob = new TestDriveDeformSkinJobs.DirtyJob
            {
                NodeCount = nodeCount, CellCount = cellCount, Threshold = DirtyMove, RestNodes = restNodes, Nodes = nodesNow, LastSkinned = lastSkinned,
                NodeDisp = nodeDisp, Corners = corners, CellForce = cellForce, CellDirty = cellDirty, Shapes = shapes, ShapeCount = shapeCount,
                Stats = skinStats
            };
            JobHandle h;
            if (gpuMeshes > 0)
            {
                // GPU path: the small dirty pass runs here, the GPU skins its meshes now; the CPU chain below takes the
                // tearable meshes, and the GPU meshes only while an obstacle imprints (their imprint offsets).
                dirtyJob.Run();
                DispatchGpu(false);
                for (int m = 0; m < parts.Count; m++)
                    if (parts[m].gpu && (shapeCount == 0 || cpuSkinGpuMeshes == 0)) meshSkip[m] = 1;
                h = dependsOn;
            }
            else h = dirtyJob.Schedule(dependsOn);
            h = new TestDriveDeformSkinJobs.SkinJob
            {
                Embed = embed, RestLocal = restLocal, RestNormal = restNormal, RestTangent = restTangent, RestCar = restCar, VertexMesh = vertexMesh,
                VertexOffset = vertexOffset, FoldNormal = foldNormal, MeshToCar = meshToCarM, CarToMesh = carToMeshM, MeshStride = meshStride,
                MeshLambda = meshLambda, MeshSkip = meshSkip, MeshForce = meshForce, NodeDisp = nodeDisp, NodeF = nodeF, Corners = corners,
                CellDirty = cellDirty, Shapes = shapes, ShapeCount = shapeCount, ImprintScale = imprintScale, ImprintCap = ImprintCap,
                PlaneFlatten = PlaneFlatten, Clamps = clamps ? 1 : 0, Eye = eyePoint, EyeRadius = clamps ? EyeBubble : 0f, Wheel = wheelPoint,
                WheelRadius = clamps ? WheelClearance : 0f, Imprint = imprint, Displacement = displacement, Flags = vertexFlags,
                VertexBuffer = vertexBuffer
            }.Schedule(vertexCount, SkinBatch, h);
            h = new TestDriveDeformSkinJobs.RangeJob
            {
                Embed = embed, MeshFirstVertex = meshFirstVertex, MeshSkip = meshSkip, MeshForce = meshForce, CellDirty = cellDirty,
                VertexCount = vertexCount, MeshRange = meshRange, MeshBlockStart = meshBlockStart, BlockDirty = blockDirty, BlockShift = BlockShift
            }.Schedule(parts.Count, 1, h);
            bool anyImprint = shapeCount > 0 || hasImprint;
            if (anyImprint)
            {
                h = new TestDriveDeformSkinJobs.GatherJob
                {
                    VertexCount = vertexCount, Embed = embed, Flags = vertexFlags, CellDirty = cellDirty, VertexMesh = vertexMesh, MeshSkip = meshSkip,
                    Moved = imprintMoved
                }.Schedule(h);
                TestDriveDeformJobs.NormalJob normals = MakeNormalJob();
                normals.Moved = imprintMoved;
                normals.MeshRange = normalRange;
                normals.WritePositions = false;
                normals.BlockDirty = blockDirty;
                normals.MeshBlockStart = meshBlockStart;
                normals.BlockShift = BlockShift;
                h = normals.Schedule(h);
                h = MakeNormalGroupJob().Schedule(dirtyGroups, 16, h);
            }
            if (tearTriangles.Length > 0)
                h = new TestDriveDeformSkinJobs.TearJob
                {
                    Triangles = triangles, TearTriangles = tearTriangles, TearFlags = tearFlags, RestCar = restCar, Displacement = displacement,
                    Embed = embed, CellDirty = cellDirty, MinDisplacement = TearDisplacement, NewTorn = newTorn
                }.Schedule(h);
            h = new TestDriveDeformSkinJobs.ClearForceJob { CellForce = cellForce, MeshForce = meshForce }.Schedule(h);
            skinHandle = h;
            skinUsedImprint = anyImprint;
            if (RunJobsInline) skinHandle.Complete();
            else JobHandle.ScheduleBatchedJobs();
        }
        skinInFlight = true;
        skinSchedules++;
        skinMainTicks += Stopwatch.GetTimestamp() - startTicks;
    }

    private bool hasImprint, skinUsedImprint;

    /// <summary>Whether a part is shown (renderer enabled and active, and visible for an only-while-visible part),
    /// asked of the engine at most every 8 frames per part (a car has up to a few hundred parts).</summary>
    /// <summary>Forgets the cached shown state of every part (an impact, the self-test): asked again at once.</summary>
    private void RefreshShown()
    {
        for (int m = 0; m < parts.Count; m++) parts[m].shownFrame = -100;
    }

    private static bool Shown(Part part)
    {
        int frame = Time.frameCount;
        if (frame - part.shownFrame < 8) return part.shown;
        part.shownFrame = frame;
        part.shown = part.filter != null && part.renderer != null && part.renderer.enabled && part.renderer.gameObject.activeInHierarchy &&
                     (!part.visibleOnly || part.renderer.isVisible);
        return part.shown;
    }

    /// <summary>Completes the skin chain and folds its mesh ranges into the pending upload; uploads when asked.</summary>
    private void CompleteSkin(bool upload)
    {
        if (skinInFlight)
        {
            long w0 = Stopwatch.GetTimestamp();
            skinHandle.Complete();
            float wait = Ms(Stopwatch.GetTimestamp() - w0);
            if (wait > maxWaitMs) maxWaitMs = wait;
            skinInFlight = false;
            for (int m = 0; m < parts.Count; m++)
            {
                int2 r = meshRange[m];
                if (skinUsedImprint)
                {
                    // The normal job marked its own blocks; its range only says the mesh has something to send.
                    int2 n = normalRange[m];
                    if (n.y >= n.x) r = r.y >= r.x ? new int2(math.min(r.x, n.x), math.max(r.y, n.y)) : n;
                }
                if (r.y < r.x) continue;
                int2 u = uploadRange[m];
                uploadRange[m] = u.y >= u.x ? new int2(math.min(u.x, r.x), math.max(u.y, r.y)) : r;
            }
            skinPendingUpload = true;
            if (skinUsedImprint && imprintMoved.Length > 0)
            {
                hasImprint = true;
                if (gpuMeshes > 0) UploadImprint();
            }
            if (newTorn.Length > 0) ApplyTears();
            if (collapseCount > 0) ApplyPendingCollapses();
        }
        if (upload && skinPendingUpload)
        {
            long u0 = Stopwatch.GetTimestamp();
            UploadSkin();
            float ms = Ms(Stopwatch.GetTimestamp() - u0);
            if (ms > maxUploadMs) maxUploadMs = ms;
        }
    }

    private bool UploadDue => !IsQuest || Time.frameCount - lastUploadFrame >= 2;

    private void UploadSkin()
    {
        skinPendingUpload = false;
        float grow = skinStats.IsCreated ? skinStats[1] + SkinBoundsMargin : SkinBoundsMargin;
        using (UploadMarker.Auto())
        {
            // Only the rewritten 1024-vertex blocks, runs of them in one call; on Quest at most 1 MB per upload (the
            // rest goes in the next one, starting where this one stopped).
            int budget = IsQuest ? QuestUploadBytes : int.MaxValue, sent = 0, meshCount = parts.Count;
            for (int i = 0; i < meshCount; i++)
            {
                int m = (uploadCursor + i) % meshCount;
                int2 r = uploadRange[m];
                if (r.y < r.x) continue;
                Part part = parts[m];
                if (part.clone == null)
                {
                    uploadRange[m] = new int2(int.MaxValue, -1);
                    continue;
                }
                int stride = part.stride, first = meshBlockStart[m], blocks = meshBlockStart[m + 1] - first;
                bool done = true;
                for (int b = 0; b < blocks; b++)
                {
                    if (blockDirty[first + b] == 0) continue;
                    int run = b;
                    while (run + 1 < blocks && blockDirty[first + run + 1] != 0) run++;
                    int lo = b << BlockShift, hi = math.min(part.vertexCount, (run + 1) << BlockShift);
                    int bytes = (hi - lo) * stride * 4;
                    if (!part.gpu && sent > 0 && sent + bytes > budget)
                    {
                        done = false;
                        uploadCursor = m;
                        break;
                    }
                    if (!part.gpu)
                    {
                        part.clone.SetVertexBufferData(vertexBuffer, part.floatStart + lo * stride, lo * stride, (hi - lo) * stride, 0, UploadFlags);
                        sent += bytes;
                    }
                    for (int k = b; k <= run; k++) blockDirty[first + k] = 0;
                    b = run;
                }
                if (!done)
                {
                    skinPendingUpload = true;
                    break;
                }
                uploadRange[m] = new int2(int.MaxValue, -1);
                Bounds b0 = restLocalBounds[m];
                Vector3 scale = part.restPose.lossyScale;
                float smallest = Mathf.Max(1e-4f, Mathf.Min(Mathf.Abs(scale.x), Mathf.Min(Mathf.Abs(scale.y), Mathf.Abs(scale.z))));
                b0.Expand(2f * grow / smallest);
                part.clone.bounds = b0;
            }
            uploadedBytes = sent;
            if (sent > maxUploadBytes) maxUploadBytes = sent;
            skinUploads++;
        }
        lastUploadFrame = Time.frameCount;
        if (followers.Count > 0) UpdateLatticeFollowers();
        UpdateLatticeCrush();
        if (vehicle == null) ShrinkTrafficBox();
    }

    /// <summary>Bytes the last upload sent (diagnostics).</summary>
    public int LastUploadBytes => uploadedBytes;
    private int uploadedBytes, maxUploadBytes, skinUploads, skinSchedules;
    private float maxFrameMs, maxWaitMs, maxUploadMs;

    /// <summary>The lattice skin's numbers for Describe(): since the last impact, the largest main-thread ms of one frame
    /// (lattice-step scheduling plus completion and upload), the skin schedules and uploads, the largest upload; the
    /// GPU meshes and dispatches, torn parts and native memory.</summary>
    private void DescribeSkin(System.Text.StringBuilder sb)
    {
        sb.Append("lattice skin: ").Append(vertexCount).Append(" vertices in ").Append(cellCount).Append(" cells, ")
          .Append(NativeBytes / 1024).Append(" KiB (").Append((NativeBytes / (double)Math.Max(1, vertexCount)).ToString("0")).Append(" B a vertex), ")
          .Append("main max ").Append(maxFrameMs.ToString("0.00")).Append(" ms a frame (wait max ").Append(maxWaitMs.ToString("0.00"))
          .Append(", upload max ").Append(maxUploadMs.ToString("0.00")).Append("), last impact main ").Append(Last.MainMs.ToString("0.00"))
          .Append(" ms over ").Append(Last.Frames).Append(" frames, ").Append(skinSchedules).Append(" skins, ").Append(skinUploads)
          .Append(" uploads, largest ").Append(maxUploadBytes / 1024).Append(" KiB, gpu meshes ").Append(gpuMeshes).Append(" dispatches ")
          .Append(gpuDispatches).Append(", imprint ").Append(hasImprint ? "yes" : "no").Append(", torn parts ").Append(TornParts()).Append("; ");
    }

    /// <summary>LateUpdate on the lattice path: completes the chain and uploads every frame on desktop, every second
    /// frame on Quest (plus the last result once the lattice stops). An impact is reported (Last, AppliedImpacts) once
    /// the lattice has settled, with the largest main-thread frame it cost.</summary>
    private void LateUpdateSkin()
    {
        if (animating) StepLatticeRepair();
        float schedule = Ms(skinMainTicks), complete = 0f;
        skinMainTicks = 0;
        if (skinInFlight || skinPendingUpload)
        {
            // A chain still running on the workers is left alone (the next lattice step picks it up, usually finished
            // during rendering), so the main thread never waits for it here; a finished one is uploaded when due.
            bool ready = !skinInFlight || skinHandle.IsCompleted;
            if (ready && (skinInFlight || UploadDue))
            {
                long start = Stopwatch.GetTimestamp();
                CompleteSkin(UploadDue);
                complete = Ms(Stopwatch.GetTimestamp() - start);
            }
        }
#if AAC_LATTICE
        // Its scheduling time is counted with the next frame's.
        if (skinStepMissed && !skinInFlight && lattice != null) StepFromLattice(lattice);
#endif
        if (schedule + complete > maxFrameMs) maxFrameMs = schedule + complete;
        if (latticeImpactPending && schedule + complete > latticeReport.MainMs)
        {
            latticeReport.CompleteMs = complete;
            latticeReport.ScheduleMs = schedule;
            latticeReport.MainMs = schedule + complete;
        }
        if (latticeImpactPending && !skinInFlight && !skinPendingUpload && Time.frameCount - latticeReport.Frame >= 2 && !LatticeActive())
        {
            latticeImpactPending = false;
            Report report = latticeReport;
            report.Moved = CountMoved();
            report.LargestDisplacement = skinStats[1];
            report.Frames = Time.frameCount - report.Frame;
            Last = report;
            AppliedImpacts++;
        }
    }

    private bool LatticeActive()
    {
#if AAC_LATTICE
        return lattice != null && lattice.Active;
#else
        return false;
#endif
    }

    private int CountMoved()
    {
        int n = 0;
        for (int m = 0; m < parts.Count; m++)
        {
            int2 r = meshRange[m];
            if (r.y >= r.x) n += r.y - r.x + 1;
        }
        return n;
    }

    private void ApplyTears()
    {
        // Group the new torn triangles by part.
        for (int i = 0; i < newTorn.Length; i++)
        {
            int t = newTorn[i];
            int m = vertexMesh[triangles[t].x];
            Part part = parts[m];
            if (part.tear == null) continue;
            if (Collapse(part, t - part.firstTriangle)) part.tornNow++;
            int3 tri = triangles[t];
            part.tornCentre += (Vector3)((restCar[tri.x] + displacement[tri.x] + restCar[tri.y] + displacement[tri.y] + restCar[tri.z] + displacement[tri.z]) / 3f);
        }
        newTorn.Clear();
        for (int m = 0; m < parts.Count; m++)
        {
            Part part = parts[m];
            if (part.tornNow == 0) continue;
            int count = part.tornNow;
            Vector3 centre = part.tornCentre / count;
            part.tornNow = 0;
            part.tornCentre = Vector3.zero;
            FlushIndices(part);
            Torn?.Invoke(part.renderer, centre, count);
        }
    }

    /// <summary>Collapses one triangle of a part to its first index (in the clone's own index buffer).</summary>
    private static bool Collapse(Part part, int localTriangle)
    {
        TearState s = part.tear;
        if (localTriangle < 0 || localTriangle >= s.collapsed.Length || s.collapsed[localTriangle] != 0) return false;
        int sub = 0;
        while (sub + 1 < s.subTriangleStart.Length - 1 && localTriangle >= s.subTriangleStart[sub + 1]) sub++;
        int at = s.subIndexStart[sub] + (localTriangle - s.subTriangleStart[sub]) * 3;
        if (s.wide)
        {
            uint i0 = s.current32[at];
            s.current32[at + 1] = i0;
            s.current32[at + 2] = i0;
        }
        else
        {
            ushort i0 = s.current16[at];
            s.current16[at + 1] = i0;
            s.current16[at + 2] = i0;
        }
        s.collapsed[localTriangle] = 1;
        s.collapsedCount++;
        s.dirtyLo = Mathf.Min(s.dirtyLo, at);
        s.dirtyHi = Mathf.Max(s.dirtyHi, at + 2);
        return true;
    }

    private static void FlushIndices(Part part)
    {
        TearState s = part.tear;
        if (s == null || s.dirtyHi < s.dirtyLo || part.clone == null) return;
        int count = s.dirtyHi - s.dirtyLo + 1;
        const MeshUpdateFlags flags = MeshUpdateFlags.DontValidateIndices | MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontNotifyMeshUsers |
                                      MeshUpdateFlags.DontResetBoneBounds;
        if (s.wide) part.clone.SetIndexBufferData(s.current32, s.dirtyLo, s.dirtyLo, count, flags);
        else part.clone.SetIndexBufferData(s.current16, s.dirtyLo, s.dirtyLo, count, flags);
        s.dirtyLo = int.MaxValue;
        s.dirtyHi = -1;
    }

    /// <summary>Puts every collapsed triangle back (repair).</summary>
    private void RestoreIndices()
    {
        for (int m = 0; m < parts.Count; m++)
        {
            Part part = parts[m];
            TearState s = part.tear;
            if (s == null || s.collapsedCount == 0) continue;
            if (s.wide) NativeArray<uint>.Copy(s.original32, s.current32);
            else NativeArray<ushort>.Copy(s.original16, s.current16);
            Array.Clear(s.collapsed, 0, s.collapsed.Length);
            s.collapsedCount = 0;
            s.dirtyLo = 0;
            s.dirtyHi = (s.wide ? s.current32.Length : s.current16.Length) - 1;
            FlushIndices(part);
        }
        for (int i = 0; i < tearFlags.Length; i++) tearFlags[i] = 0;
    }

    private void UpdateLatticeFollowers()
    {
        for (int i = 0; i < latticeFollowers.Length && i < followers.Count; i++)
        {
            Follower f = followers[i];
            if (!f.owned || f.node == null || f.node.parent != f.parent) continue;
            LatticeFollower lf = latticeFollowers[i];
            if (f.node.localPosition != lf.appliedPosition || f.node.localRotation != lf.appliedRotation)
            {
                f.owned = false;     // someone else moved it (a part knocked loose)
                continue;
            }
            TestDriveDeformSkinJobs.Sample(lf.cell, lf.uvw, corners, nodeDisp, nodeF, out float3 d, out float3x3 F);
            quaternion r = TestDriveDeformSkinJobs.Polar(F);
            float3 p = (float3)lf.restCarPosition - lf.centre;
            float3 moved = lf.centre + d + math.mul(r, p);
            Quaternion rot = (Quaternion)r * lf.restCarRotation;
            Vector3 local = lf.carToParent.MultiplyPoint3x4(moved);
            Quaternion localRot = lf.carToParent.rotation * rot;
            f.node.localPosition = local;
            f.node.localRotation = localRot;
            lf.appliedPosition = f.node.localPosition;
            lf.appliedRotation = f.node.localRotation;
            latticeFollowers[i] = lf;
        }
    }

    private void ResetLatticeFollowers()
    {
        for (int i = 0; i < latticeFollowers.Length && i < followers.Count; i++)
        {
            Follower f = followers[i];
            LatticeFollower lf = latticeFollowers[i];
            if (f.node != null && f.node.parent == f.parent && f.parent != null)
            {
                bool ours = f.owned || (f.node.localPosition == lf.appliedPosition && f.node.localRotation == lf.appliedRotation);
                if (ours)
                {
                    f.node.localPosition = f.restLocalPosition;
                    f.node.localRotation = f.restLocalRotation;
                }
                f.owned = (f.node.localPosition - f.restLocalPosition).sqrMagnitude <= 1e-8f && f.node.localRotation == f.restLocalRotation;
            }
            lf.appliedPosition = f.restLocalPosition;
            lf.appliedRotation = f.restLocalRotation;
            latticeFollowers[i] = lf;
        }
    }

    /// <summary>Crush from the lattice: front = max(NoseLeft, NoseRight), rear = max(TailLeft, TailRight); the sides from
    /// how far the lattice's side nodes went in.</summary>
    private void UpdateLatticeCrush()
    {
        float front = 0f, rear = 0f, left = 0f, right = 0f;
        for (int n = 0; n < nodeCount; n++)
        {
            float3 r = restNodes[n], d = nodeDisp[n];
            if (r.z > middleZ) front = math.max(front, -d.z);
            else rear = math.max(rear, d.z);
            if (r.x < 0f) left = math.max(left, d.x);
            else right = math.max(right, -d.x);
        }
#if AAC_LATTICE
        if (lattice != null)
        {
            front = math.max(lattice.Crush(TestDriveRegion.NoseLeft), lattice.Crush(TestDriveRegion.NoseRight));
            rear = math.max(lattice.Crush(TestDriveRegion.TailLeft), lattice.Crush(TestDriveRegion.TailRight));
        }
#endif
        CrushFront = front;
        CrushRear = rear;
        CrushLeft = left;
        CrushRight = right;
    }

    // ------------------------------------------------------------------ impacts on the lattice path

    /// <summary>Crash-bus impacts while skinning from the lattice: the lattice itself takes dents and crushes; a scrape
    /// still presses a few millimetres in (into the imprint layer). A non-scrape impact is reported once its skin is
    /// uploaded.</summary>
    private void OnImpactLattice(TestDriveCrashEvent e)
    {
        float now = Time.time;
        if (isTraffic) lastUse = now;
        if (e.Scrape)
        {
            if (now - lastScrape < ScrapeInterval) return;
            // A skin chain still on the workers is not waited for: this tick is dropped, the next scrape event retries.
            if (skinInFlight && !skinHandle.IsCompleted) return;
            lastScrape = now;
            Vector3 dir = transform.InverseTransformDirection(e.Direction);
            if (dir.sqrMagnitude < 1e-6f) return;
            long start = Stopwatch.GetTimestamp();
            CompleteSkin(false);
            var hit = new TestDriveDeformJobs.Impact
            {
                Point = transform.InverseTransformPoint(e.Point), Dir = dir.normalized, Kind = TestDriveDeformJobs.KindScrape, Depth = ScrapeDepth,
                Radius = ScrapeRadius, ScrapeCap = ScrapeCap
            };
            new TestDriveDeformSkinJobs.ScrapeJob
            {
                Hit = hit, Grid = grid, CellStart = cellStart, CellVertices = cellVertices, RestCar = restCar, Displacement = displacement, Embed = embed,
                Imprint = imprint, CellForce = cellForce, Moved = moved
            }.Run();
            hasImprint |= moved.Length > 0;
            ScheduleSkin(default, start);
            return;
        }
        if (e.DeltaV < DentThreshold || now - lastDent < DentInterval) return;
        lastDent = now;
        if (latticeImpactPending) return;     // still settling from the previous one: reported together
        RefreshShown();
        latticeReport = new Report { DeltaV = e.DeltaV, Class = e.Class, Kind = -1, Frame = Time.frameCount, JobMs = -1f };
        maxFrameMs = maxWaitMs = maxUploadMs = 0f;
        maxUploadBytes = 0;
        skinUploads = skinSchedules = 0;
        latticeImpactPending = true;
    }

    // ------------------------------------------------------------------ repair on the lattice path

    private void RepairLattice(bool animate)
    {
        CompleteSkin(false);
        if (animate && !IsQuest && hasImprint)
        {
            animating = true;
            animationTime = 0f;
            return;
        }
        RestoreLattice();
    }

    private void RestoreLattice()
    {
        animating = false;
        imprintScale = 1f;
        new TestDriveDeformSkinJobs.ClearJob { Values = imprint }.Run();
        if (gImprint != null) gImprint.SetData(imprint);
        cpuStale = false;
        for (int i = 0; i < vertexFlags.Length; i++) vertexFlags[i] = (byte)(vertexFlags[i] & TestDriveDeformSkinJobs.FlagOutside);
        hasImprint = false;
        ResetLatticeFollowers();
        Restore();      // rest vertex buffer, zero displacement, full upload, legacy followers
        RestoreIndices();
        for (int m = 0; m < parts.Count; m++)
            if (parts[m].clone != null) parts[m].clone.bounds = GrownRestBounds(parts[m]);
        gpuBoundsGrow = -1f;
        CrushFront = CrushRear = CrushLeft = CrushRight = 0f;
        skinPendingUpload = false;
        for (int m = 0; m < uploadRange.Length; m++) uploadRange[m] = new int2(int.MaxValue, -1);
        for (int b = 0; b < blockDirty.Length; b++) blockDirty[b] = 0;
        NativeArray<float3>.Copy(restNodes, lastSkinned, nodeCount);
        NativeArray<float3>.Copy(restNodes, nodesNow, nodeCount);
        for (int n = 0; n < nodeCount; n++)
        {
            nodeDisp[n] = float3.zero;
            nodeF[n] = float3x3.identity;
        }
        // Restore uploaded the exact rest data to every clone, the hidden ones (a shattered pane, a part shown only while
        // visible) included: none is stale any more, and nothing needs skinning until the lattice moves again.
        for (int m = 0; m < parts.Count; m++) parts[m].stale = false;
        skinAtRest = true;
        // The lattice may still be springing back (animated repair): ignore its steps until it is at rest.
        suppressUntilRest = !ownGrid;
        suppressSince = Time.time;
    }

    private Bounds GrownRestBounds(Part part)
    {
        Bounds b = part.source.bounds;
        Vector3 scale = part.restPose.lossyScale;
        float smallest = Mathf.Max(1e-4f, Mathf.Min(Mathf.Abs(scale.x), Mathf.Min(Mathf.Abs(scale.y), Mathf.Abs(scale.z))));
        b.Expand(2f * BoundsMargin / smallest);
        return b;
    }

    /// <summary>Animated repair (desktop): the imprint fades out over 0.6 s while the lattice springs back; then the
    /// exact rest pose.</summary>
    private void StepLatticeRepair()
    {
        animationTime += Time.deltaTime;
        float t = Mathf.Clamp01(animationTime / RepairAnimation);
        if (t >= 1f)
        {
            RestoreLattice();
            return;
        }
        imprintScale = 1f - t * t * (3f - 2f * t);
        if (skinInFlight) return;
        for (int c = 0; c < cellCount; c++) cellForce[c] = 1;
        ScheduleSkin(default, Stopwatch.GetTimestamp());
    }

    private void DisposeSkin()
    {
        if (skinInFlight)
        {
            skinHandle.Complete();
            skinInFlight = false;
        }
#if AAC_LATTICE
        if (lattice != null) lattice.Stepped -= OnLatticeStepped;
        lattice = null;
#endif
        skinActive = false;
        if (restNodes.IsCreated) restNodes.Dispose();
        if (nodesNow.IsCreated) nodesNow.Dispose();
        if (nodeDisp.IsCreated) nodeDisp.Dispose();
        if (lastSkinned.IsCreated) lastSkinned.Dispose();
        if (nodeF.IsCreated) nodeF.Dispose();
        if (corners.IsCreated) corners.Dispose();
        if (cellLo.IsCreated) cellLo.Dispose();
        if (cellHi.IsCreated) cellHi.Dispose();
        if (cellGroup.IsCreated) cellGroup.Dispose();
        if (cellDirty.IsCreated) cellDirty.Dispose();
        if (cellForce.IsCreated) cellForce.Dispose();
        if (groupCellStart.IsCreated) groupCellStart.Dispose();
        if (groupCells.IsCreated) groupCells.Dispose();
        if (embed.IsCreated) embed.Dispose();
        if (foldNormal.IsCreated) foldNormal.Dispose();
        if (imprint.IsCreated) imprint.Dispose();
        if (vertexFlags.IsCreated) vertexFlags.Dispose();
        if (meshToCarM.IsCreated) meshToCarM.Dispose();
        if (carToMeshM.IsCreated) carToMeshM.Dispose();
        if (meshLambda.IsCreated) meshLambda.Dispose();
        if (meshForce.IsCreated) meshForce.Dispose();
        if (normalRange.IsCreated) normalRange.Dispose();
        if (blockDirty.IsCreated) blockDirty.Dispose();
        if (meshBlockStart.IsCreated) meshBlockStart.Dispose();
        if (skinStats.IsCreated) skinStats.Dispose();
        if (shapes.IsCreated) shapes.Dispose();
        if (imprintMoved.IsCreated) imprintMoved.Dispose();
        if (tearTriangles.IsCreated) tearTriangles.Dispose();
        if (tearFlags.IsCreated) tearFlags.Dispose();
        if (newTorn.IsCreated) newTorn.Dispose();
        for (int m = 0; m < parts.Count; m++) DisposeTear(parts[m]);
        DisposeGpu();
    }

    // ------------------------------------------------------------------ GPU path (Quest; desktop with AAC_DEFORM_GPU=1)

    private static readonly int IdRest = Shader.PropertyToID("_Rest"), IdEmbed = Shader.PropertyToID("_Embed"),
        IdImprint = Shader.PropertyToID("_Imprint"), IdNodes = Shader.PropertyToID("_Nodes"), IdCorners = Shader.PropertyToID("_Corners"),
        IdCellDirty = Shader.PropertyToID("_CellDirty"), IdOut = Shader.PropertyToID("_Out"), IdFirst = Shader.PropertyToID("_First"),
        IdCount = Shader.PropertyToID("_Count"), IdStride = Shader.PropertyToID("_Stride"),
        IdClamps = Shader.PropertyToID("_Clamps"), IdLambda = Shader.PropertyToID("_Lambda"),
        IdMeshToCar = Shader.PropertyToID("_MeshToCar"), IdCarToMesh = Shader.PropertyToID("_CarToMesh"), IdEye = Shader.PropertyToID("_Eye"),
        IdWheel = Shader.PropertyToID("_Wheel"), IdParams = Shader.PropertyToID("_Params");

    private ComputeShader skinShader;
    private int skinKernel;
    private int gpuMeshes, cpuSkinGpuMeshes = 1;
    private bool cpuStale, gpuForceAll;
    private GraphicsBuffer gRest, gEmbed, gImprint, gNodes, gCorners, gCellDirty, gParams;
    private CommandBuffer gpuCommands;          // every GPU mesh's dispatch with its own constants, recorded once
    private NativeArray<float> gpuParams;       // [0] imprint scale, [1] 1 = skin every vertex (not only dirty cells)
    private float gpuBoundsGrow = -1f;
    private GraphicsBuffer[] meshBuffers = Array.Empty<GraphicsBuffer>();
    private NativeArray<float4> nodePack;
    private NativeArray<uint> cellDirtyWords;
    private int gpuDispatches;

    /// <summary>Whether this car skins on the GPU: on Android (Quest) with compute shaders, or anywhere with
    /// AAC_DEFORM_GPU=1. Desktop and batch runs otherwise use the CPU jobs.</summary>
    private static bool UseGpu => SystemInfo.supportsComputeShaders && (gpuForced || Application.platform == RuntimePlatform.Android);

    private void SetupGpu()
    {
        gpuMeshes = 0;
        if (!UseGpu) return;
        skinShader = Resources.Load<ComputeShader>("TestDrive/Damage/TestDriveLatticeSkin");
        if (skinShader == null)
        {
            Debug.LogWarning("[Test Drive] Lattice skin compute shader missing; the CPU path skins " + name);
            return;
        }
        skinKernel = skinShader.FindKernel("Skin");
        int v = vertexCount, meshCount = parts.Count;
        meshBuffers = new GraphicsBuffer[meshCount];
        for (int m = 0; m < meshCount; m++)
        {
            Part part = parts[m];
            if (part.clone == null || part.tearKind >= 0) continue;    // tearable meshes stay on the CPU (their triangles are measured)
            part.clone.vertexBufferTarget |= GraphicsBuffer.Target.Raw;
            meshBuffers[m] = part.clone.GetVertexBuffer(0);
            if (meshBuffers[m] == null) continue;
            part.gpu = true;
            gpuMeshes++;
        }
        if (gpuMeshes == 0) return;

        var rest = new NativeArray<float>(v * 10, Allocator.Temp);
        var packed = new NativeArray<uint3>(v, Allocator.Temp);
        for (int i = 0; i < v; i++)
        {
            float3 p = restLocal[i], n = restNormal[i];
            float4 t = restTangent[i];
            int o = i * 10;
            rest[o] = p.x; rest[o + 1] = p.y; rest[o + 2] = p.z;
            rest[o + 3] = n.x; rest[o + 4] = n.y; rest[o + 5] = n.z;
            rest[o + 6] = t.x; rest[o + 7] = t.y; rest[o + 8] = t.z; rest[o + 9] = t.w;
            TestDriveDeformSkinJobs.Embed e = embed[i];
            packed[i] = new uint3(e.Cell | ((uint)e.U.value << 16), (uint)e.V.value | ((uint)e.W.value << 16), foldNormal[i]);
        }
        gRest = new GraphicsBuffer(GraphicsBuffer.Target.Raw, v * 10, 4);
        gRest.SetData(rest);
        gEmbed = new GraphicsBuffer(GraphicsBuffer.Target.Raw, v * 3, 4);
        gEmbed.SetData(packed);
        rest.Dispose();
        packed.Dispose();
        gImprint = new GraphicsBuffer(GraphicsBuffer.Target.Raw, v * 4, 4);
        gImprint.SetData(imprint);
        gNodes = new GraphicsBuffer(GraphicsBuffer.Target.Raw, nodeCount * 12, 4);
        nodePack = new NativeArray<float4>(nodeCount * 3, Allocator.Persistent);
        gCorners = new GraphicsBuffer(GraphicsBuffer.Target.Raw, cellCount * 8, 4);
        gCorners.SetData(corners);
        gCellDirty = new GraphicsBuffer(GraphicsBuffer.Target.Raw, cellCount, 4);
        cellDirtyWords = new NativeArray<uint>(cellCount, Allocator.Persistent);
        gParams = new GraphicsBuffer(GraphicsBuffer.Target.Raw, 4, 4);
        gpuParams = new NativeArray<float>(4, Allocator.Persistent);
        RecordGpuCommands();

        NativeBytes += nodeCount * 48L + cellCount * 4L;
        Debug.Log("[Test Drive] Lattice skin of " + name + " on the GPU: " + gpuMeshes + " of " + meshCount + " meshes, " +
                  ((v * 68L + nodeCount * 48L + cellCount * 36L) / 1024) + " KiB of GPU buffers");
    }

    /// <summary>Records every GPU mesh's dispatch with its constants (vertex range, stride, fold wavelength, matrices,
    /// clamps) into one command buffer, once: a lattice step then costs the main thread two small SetData calls and one
    /// ExecuteCommandBuffer, however many meshes the car has.</summary>
    private void RecordGpuCommands()
    {
        gpuCommands?.Release();
        gpuCommands = new CommandBuffer { name = "TestDrive.Lattice.Skin " + name };
        ComputeShader cs = skinShader;
        int k = skinKernel;
        for (int m = 0; m < parts.Count; m++)
        {
            Part part = parts[m];
            if (!part.gpu || meshBuffers[m] == null) continue;
            gpuCommands.SetComputeBufferParam(cs, k, IdRest, gRest);
            gpuCommands.SetComputeBufferParam(cs, k, IdEmbed, gEmbed);
            gpuCommands.SetComputeBufferParam(cs, k, IdImprint, gImprint);
            gpuCommands.SetComputeBufferParam(cs, k, IdNodes, gNodes);
            gpuCommands.SetComputeBufferParam(cs, k, IdCorners, gCorners);
            gpuCommands.SetComputeBufferParam(cs, k, IdCellDirty, gCellDirty);
            gpuCommands.SetComputeBufferParam(cs, k, IdParams, gParams);
            gpuCommands.SetComputeBufferParam(cs, k, IdOut, meshBuffers[m]);
            gpuCommands.SetComputeIntParam(cs, IdClamps, clamps ? 1 : 0);
            gpuCommands.SetComputeVectorParam(cs, IdEye, new Vector4(eyePoint.x, eyePoint.y, eyePoint.z, clamps ? EyeBubble : 0f));
            gpuCommands.SetComputeVectorParam(cs, IdWheel, new Vector4(wheelPoint.x, wheelPoint.y, wheelPoint.z, clamps ? WheelClearance : 0f));
            gpuCommands.SetComputeIntParam(cs, IdFirst, part.firstVertex);
            gpuCommands.SetComputeIntParam(cs, IdCount, part.vertexCount);
            gpuCommands.SetComputeIntParam(cs, IdStride, part.stride);
            gpuCommands.SetComputeFloatParam(cs, IdLambda, part.lambda);
            gpuCommands.SetComputeMatrixParam(cs, IdMeshToCar, part.restPose);
            gpuCommands.SetComputeMatrixParam(cs, IdCarToMesh, part.restPose.inverse);
            gpuCommands.DispatchCompute(cs, k, (part.vertexCount + 63) / 64, 1, 1);
        }
    }

    /// <summary>Skins the GPU meshes: the vertices of the dirty cells, or every vertex when forced (a mesh shown again,
    /// new imprint offsets, the comparison). Nothing is dispatched when no cell moved. The meshes' bounds grow with the
    /// largest node displacement.</summary>
    private void DispatchGpu(bool forceAll)
    {
        if (gpuMeshes == 0 || gpuCommands == null) return;
        forceAll |= gpuForceAll;
        gpuForceAll = false;
        for (int m = 0; m < parts.Count && !forceAll; m++)
        {
            Part part = parts[m];
            if (!part.gpu) continue;
            bool shown = Shown(part);
            if (!shown) part.stale = true;
            else if (part.stale)
            {
                part.stale = false;
                forceAll = true;
            }
        }
        if (!forceAll && skinStats[0] <= 0f) return;
        new TestDriveDeformSkinJobs.PackNodesJob { NodeDisp = nodeDisp, NodeF = nodeF, Pack = nodePack, CellDirty = cellDirty, Words = cellDirtyWords }.Run();
        gNodes.SetData(nodePack);
        gCellDirty.SetData(cellDirtyWords);
        gpuParams[0] = imprintScale;
        gpuParams[1] = forceAll ? 1f : 0f;
        gParams.SetData(gpuParams);
        Graphics.ExecuteCommandBuffer(gpuCommands);
        gpuDispatches += gpuMeshes;
        cpuStale = true;
        float grow = skinStats[1] + SkinBoundsMargin;
        if (grow > gpuBoundsGrow + 0.02f || forceAll)
        {
            gpuBoundsGrow = grow;
            for (int m = 0; m < parts.Count; m++)
            {
                Part part = parts[m];
                if (!part.gpu || part.clone == null) continue;
                Bounds b = restLocalBounds[m];
                Vector3 scale = part.restPose.lossyScale;
                float smallest = Mathf.Max(1e-4f, Mathf.Min(Mathf.Abs(scale.x), Mathf.Min(Mathf.Abs(scale.y), Mathf.Abs(scale.z))));
                b.Expand(2f * grow / smallest);
                part.clone.bounds = b;
            }
        }
    }

    private void UploadImprint()
    {
        int lo = int.MaxValue, hi = -1;
        for (int i = 0; i < imprintMoved.Length; i++)
        {
            int v = imprintMoved[i];
            if (v < lo) lo = v;
            if (v > hi) hi = v;
        }
        if (hi >= lo) gImprint.SetData(imprint.Reinterpret<float>(16), lo * 4, lo * 4, (hi - lo + 1) * 4);
        gpuForceAll = true;     // the GPU meshes pick the new offsets up on the next dispatch
    }

    /// <summary>The CPU copy of the GPU meshes (all, or one), for the checks and BakeCurrent; nothing is uploaded.</summary>
    private void SkinGpuMeshesOnCpu(int only)
    {
        if (skinInFlight) CompleteSkin(false);
        var skip = new NativeArray<byte>(parts.Count, Allocator.TempJob);
        var force = new NativeArray<byte>(parts.Count, Allocator.TempJob);
        for (int m = 0; m < parts.Count; m++)
        {
            bool mine = parts[m].gpu && (only < 0 || only == m);
            skip[m] = (byte)(mine ? 0 : 1);
            force[m] = (byte)(mine ? 1 : 0);
        }
        new TestDriveDeformSkinJobs.SkinJob
        {
            Embed = embed, RestLocal = restLocal, RestNormal = restNormal, RestTangent = restTangent, RestCar = restCar, VertexMesh = vertexMesh,
            VertexOffset = vertexOffset, FoldNormal = foldNormal, MeshToCar = meshToCarM, CarToMesh = carToMeshM, MeshStride = meshStride,
            MeshLambda = meshLambda, MeshSkip = skip, MeshForce = force, NodeDisp = nodeDisp, NodeF = nodeF, Corners = corners,
            CellDirty = cellDirty, Shapes = shapes, ShapeCount = 0, ImprintScale = imprintScale, ImprintCap = ImprintCap,
            PlaneFlatten = PlaneFlatten, Clamps = clamps ? 1 : 0, Eye = eyePoint, EyeRadius = clamps ? EyeBubble : 0f, Wheel = wheelPoint,
            WheelRadius = clamps ? WheelClearance : 0f, Imprint = imprint, Displacement = displacement, Flags = vertexFlags,
            VertexBuffer = vertexBuffer
        }.Schedule(vertexCount, SkinBatch).Complete();
        skip.Dispose();
        force.Dispose();
        if (only < 0) cpuStale = false;
    }

    private void OnApplicationPause(bool paused)
    {
        if (!paused && skinActive && gpuMeshes > 0)
        {
            Sync();
            DispatchGpu(true);
        }
    }

    /// <summary>GPU against CPU for every GPU mesh (AsyncGPUReadback): the largest position difference (m, car space)
    /// and normal angle (degrees).</summary>
    private void CompareGpuCpu(out float maxPosition, out float maxAngle, out int meshes)
    {
        maxPosition = 0f;
        maxAngle = 0f;
        meshes = 0;
        if (gpuMeshes == 0) return;
        Sync();
        DispatchGpu(true);
        SkinGpuMeshesOnCpu(-1);
        for (int m = 0; m < parts.Count; m++)
        {
            Part part = parts[m];
            if (!part.gpu || meshBuffers[m] == null) continue;
            AsyncGPUReadbackRequest request = AsyncGPUReadback.Request(meshBuffers[m]);
            request.WaitForCompletion();
            if (request.hasError) continue;
            NativeArray<float> gpu = request.GetData<float>();
            float scale = part.restPose.lossyScale.x;
            for (int i = 0; i < part.vertexCount; i++)
            {
                int o = i * part.stride, c = part.floatStart + o;
                var pg = new float3(gpu[o], gpu[o + 1], gpu[o + 2]);
                var pc = new float3(vertexBuffer[c], vertexBuffer[c + 1], vertexBuffer[c + 2]);
                maxPosition = math.max(maxPosition, math.length(pg - pc) * math.abs(scale));
                var ng = new float3(gpu[o + 3], gpu[o + 4], gpu[o + 5]);
                var nc = new float3(vertexBuffer[c + 3], vertexBuffer[c + 4], vertexBuffer[c + 5]);
                float dot = math.clamp(math.dot(math.normalizesafe(ng), math.normalizesafe(nc)), -1f, 1f);
                maxAngle = math.max(maxAngle, math.degrees(math.acos(dot)));
            }
            meshes++;
        }
    }

    private void DisposeGpu()
    {
        for (int m = 0; m < meshBuffers.Length; m++)
        {
            meshBuffers[m]?.Dispose();
            meshBuffers[m] = null;
        }
        gpuCommands?.Release();
        gpuCommands = null;
        gParams?.Dispose();
        gParams = null;
        if (gpuParams.IsCreated) gpuParams.Dispose();
        gRest?.Dispose();
        gEmbed?.Dispose();
        gImprint?.Dispose();
        gNodes?.Dispose();
        gCorners?.Dispose();
        gCellDirty?.Dispose();
        gRest = gEmbed = gImprint = gNodes = gCorners = gCellDirty = null;
        if (nodePack.IsCreated) nodePack.Dispose();
        if (cellDirtyWords.IsCreated) cellDirtyWords.Dispose();
        gpuMeshes = 0;
        for (int m = 0; m < parts.Count; m++) parts[m].gpu = false;
    }

    // ------------------------------------------------------------------ API for P4 and P7

    private int PartIndex(MeshFilter filter)
    {
        for (int m = 0; m < parts.Count; m++)
            if (parts[m].filter == filter) return m;
        return -1;
    }

    /// <summary>Finishes every job in flight (legacy chain and skin) so the CPU data is current.</summary>
    private void Sync()
    {
        if (skinInFlight) CompleteSkin(false);
        if (cpuStale) SkinGpuMeshesOnCpu(-1);
    }

    /// <summary>
    /// The mesh of a deformable filter as it is now deformed (CPU positions, normals and tangents, the other attributes,
    /// and the current indices with any torn triangles collapsed), written into <paramref name="into"/>; for a bumper
    /// that comes off. False when the filter is not deformed by this car.
    /// </summary>
    public bool BakeCurrent(MeshFilter filter, Mesh into)
    {
        if (!ready || filter == null || into == null) return false;
        int m = PartIndex(filter);
        if (m < 0) return false;
        if (skinInFlight) CompleteSkin(false);
        if (cpuStale && parts[m].gpu) SkinGpuMeshesOnCpu(m);
        Part part = parts[m];
        if (part.clone == null) return false;
        int n = part.vertexCount;
        Mesh.MeshDataArray source = Mesh.AcquireReadOnlyMeshData(part.clone);
        Mesh.MeshDataArray target = Mesh.AllocateWritableMeshData(1);
        try
        {
            Mesh.MeshData s = source[0];
            Mesh.MeshData t = target[0];
            t.SetVertexBufferParams(n, part.clone.GetVertexAttributes());
            NativeArray<float> s0 = t.GetVertexData<float>(0);
            NativeArray<float>.Copy(vertexBuffer, part.floatStart, s0, 0, n * part.stride);
            for (int stream = 1; stream < s.vertexBufferCount; stream++)
            {
                NativeArray<byte> a = s.GetVertexData<byte>(stream), b = t.GetVertexData<byte>(stream);
                if (a.Length == b.Length) b.CopyFrom(a);
            }
            if (s.indexFormat == IndexFormat.UInt16)
            {
                NativeArray<ushort> a = s.GetIndexData<ushort>();
                t.SetIndexBufferParams(a.Length, IndexFormat.UInt16);
                t.GetIndexData<ushort>().CopyFrom(part.tear != null && part.tear.current16.IsCreated ? part.tear.current16 : a);
            }
            else
            {
                NativeArray<uint> a = s.GetIndexData<uint>();
                t.SetIndexBufferParams(a.Length, IndexFormat.UInt32);
                t.GetIndexData<uint>().CopyFrom(part.tear != null && part.tear.current32.IsCreated ? part.tear.current32 : a);
            }
            t.subMeshCount = s.subMeshCount;
            for (int i = 0; i < s.subMeshCount; i++)
                t.SetSubMesh(i, s.GetSubMesh(i), MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices);
        }
        finally
        {
            source.Dispose();
        }
        into.Clear();
        Mesh.ApplyAndDisposeWritableMeshData(target, into, MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices);
        into.RecalculateBounds();
        return true;
    }

    /// <summary>
    /// Collapses every triangle of a renderer's deformable mesh whose current centre lies within <paramref name="radius"/>
    /// of a car-space point (a broken lamp lens). Returns how many collapsed; raises <see cref="Torn"/>. While a skin
    /// chain is running the collapse waits for its end (no main-thread stall): it returns 0 then and raises Torn when applied.
    /// </summary>
    public int CollapseTriangles(Renderer r, Vector3 carCentrePoint, float radius)
    {
        if (!ready || r == null) return 0;
        if (skinInFlight && !skinHandle.IsCompleted && collapseCount < pendingCollapse.Length)
        {
            // A skin chain is running: the collapse is applied the moment it completes (no main-thread wait); Torn
            // is raised then.
            pendingCollapse[collapseCount++] = new PendingCollapse { Renderer = r, Centre = carCentrePoint, Radius = radius };
            return 0;
        }
        if (skinInFlight) CompleteSkin(false);
        // Only this renderer's GPU-skinned meshes need their CPU copy brought up to date.
        if (cpuStale)
            for (int m = 0; m < parts.Count; m++)
                if (parts[m].renderer == r && parts[m].gpu) SkinGpuMeshesOnCpu(m);
        int total = 0;
        float r2 = radius * radius;
        float3 c = carCentrePoint;
        for (int m = 0; m < parts.Count; m++)
        {
            Part part = parts[m];
            if (part.renderer != r || part.clone == null) continue;
            EnsureTearState(part);
            if (part.tear == null) continue;
            int count = 0;
            float3 sum = float3.zero;
            for (int t = 0; t < part.triangleCount; t++)
            {
                int3 tri = triangles[part.firstTriangle + t];
                float3 centre = (restCar[tri.x] + displacement[tri.x] + restCar[tri.y] + displacement[tri.y] + restCar[tri.z] + displacement[tri.z]) / 3f;
                if (math.distancesq(centre, c) > r2) continue;
                if (!Collapse(part, t)) continue;
                count++;
                sum += centre;
            }
            if (count == 0) continue;
            FlushIndices(part);
            total += count;
            Torn?.Invoke(r, (Vector3)(sum / count), count);
        }
        return total;
    }

    private struct PendingCollapse
    {
        public Renderer Renderer;
        public Vector3 Centre;
        public float Radius;
    }

    private readonly PendingCollapse[] pendingCollapse = new PendingCollapse[8];
    private int collapseCount;

    private void ApplyPendingCollapses()
    {
        int n = collapseCount;
        collapseCount = 0;
        for (int i = 0; i < n; i++)
        {
            PendingCollapse c = pendingCollapse[i];
            pendingCollapse[i] = default;
            if (c.Renderer != null) CollapseTriangles(c.Renderer, c.Centre, c.Radius);
        }
    }

    /// <summary>True when every tearable or collapsed part has its source indices again.</summary>
    private bool IndicesMatchRest(out string detail)
    {
        detail = string.Empty;
        for (int m = 0; m < parts.Count; m++)
        {
            Part part = parts[m];
            if (part.tear == null || part.clone == null) continue;
            if (part.tear.collapsedCount != 0)
            {
                detail = part.source.name + " has " + part.tear.collapsedCount + " collapsed triangles";
                return false;
            }
            using (Mesh.MeshDataArray a = Mesh.AcquireReadOnlyMeshData(part.clone))
            {
                bool same;
                if (part.tear.wide) same = NativeArrayEquals(a[0].GetIndexData<uint>(), part.tear.original32);
                else same = NativeArrayEquals(a[0].GetIndexData<ushort>(), part.tear.original16);
                if (!same)
                {
                    detail = part.source.name + " indices differ from the source";
                    return false;
                }
            }
        }
        if (imprint.IsCreated)
            for (int v = 0; v < imprint.Length; v++)
                if (math.lengthsq(imprint[v].xyz) > 0f)
                {
                    detail = "imprint left at vertex " + v;
                    return false;
                }
        return true;
    }

    private static bool NativeArrayEquals<T>(NativeArray<T> a, NativeArray<T> b) where T : struct, IEquatable<T>
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
            if (!a[i].Equals(b[i])) return false;
        return true;
    }

    // ------------------------------------------------------------------ self-test (AAC_DEFORM_SELFTEST)

    /// <summary>
    /// Development self-test, only when AAC_DEFORM_SELFTEST is set (a comma list of crush, bend, shear): the car is
    /// embedded in a grid built here (or, once TestDriveLattice exists, its own lattice through DebugDeform), the grid is
    /// deformed analytically, skinned, measured (seam gap, folded vertices, skin time) and shot from outside into AAC_OUT;
    /// then repaired and checked against the rest pose.
    /// </summary>
    private float selfTestAt;
    private Bounds selfTestBody;

    /// <summary>The self-test runs a few seconds after the build, once the car is out of the fade and shown.</summary>
    private void ArmSelfTest(Bounds body)
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("AAC_DEFORM_SELFTEST"))) return;
        selfTestBody = body;
        float delay = 4f;
        string text = Environment.GetEnvironmentVariable("AAC_DEFORM_SELFTEST_DELAY");
        if (!string.IsNullOrEmpty(text)) float.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out delay);
        selfTestAt = Time.realtimeSinceStartup + delay;
    }

    private void RunSelfTest(Bounds body)
    {
        string tests = Environment.GetEnvironmentVariable("AAC_DEFORM_SELFTEST");
        if (string.IsNullOrEmpty(tests)) return;
        Sync();
        RefreshShown();
        string output = Environment.GetEnvironmentVariable("AAC_OUT");
        if (string.IsNullOrEmpty(output)) output = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Application.dataPath), "AAC_Out", "deform");
        System.IO.Directory.CreateDirectory(output);
        var log = new System.Text.StringBuilder();
        string carName = vehicle != null && vehicle.Profile != null ? vehicle.Profile.Key : name;
        if (!skinActive && !SetupSkin(transform, body, true))
        {
            Debug.LogWarning("[Deform Selftest] no lattice for " + carName);
            return;
        }
        log.Append("SELFTEST ").Append(carName).Append(": ").Append(vertexCount).Append(" vertices, ").Append(cellCount).Append(" cells, own grid ")
           .Append(ownGrid).Append(", ").Append(NativeBytes / 1024).Append(" KiB native (").Append((NativeBytes / (double)Math.Max(1, vertexCount)).ToString("0"))
           .Append(" B a vertex)\n");
        // Self-test only: the bumper covers are made tearable (P4 and P7 mark the real ones), so the tear path runs.
        int marked = 0;
        for (int m = 0; m < parts.Count; m++)
        {
            Part part = parts[m];
            if (part.tearKind >= 0 || part.renderer == null || part.priority == 1) continue;
            string pn = (part.source != null ? part.source.name : "") + " " + part.filter.name;
            if (!TestDriveWheelRig.Has(pn, "bumper")) continue;
            MarkTearable(part.renderer, TestDriveTearKind.BumperCover);
            marked++;
        }
        int tornEvents = 0, tornTriangles = 0;
        Action<Renderer, Vector3, int> onTorn = (r, c, n) => { tornEvents++; tornTriangles += n; };
        Torn += onTorn;
        log.Append("SELFTEST ").Append(carName).Append(": ").Append(marked).Append(" bumper meshes marked tearable for the test, ")
           .Append(tearTriangles.IsCreated ? tearTriangles.Length : 0).Append(" tearable triangles\n");
        Shoot(output, carName + "_rest", body);
        foreach (string raw in tests.Split(','))
        {
            string test = raw.Trim().ToLowerInvariant();
            if (test.Length == 0) continue;
            float zFront = body.max.z, zAxle = body.max.z - body.size.z * 0.3f, zMid = body.center.z, length = body.size.z;
            for (int n = 0; n < nodeCount; n++)
            {
                float3 x = restNodes[n];
                nodesNow[n] = SelfTestField(test, x, zAxle, zMid, length);
                // F by central differences of the field.
                const float e = 0.01f;
                float3 dx = (SelfTestField(test, x + new float3(e, 0, 0), zAxle, zMid, length) - SelfTestField(test, x - new float3(e, 0, 0), zAxle, zMid, length)) / (2 * e);
                float3 dy = (SelfTestField(test, x + new float3(0, e, 0), zAxle, zMid, length) - SelfTestField(test, x - new float3(0, e, 0), zAxle, zMid, length)) / (2 * e);
                float3 dz = (SelfTestField(test, x + new float3(0, 0, e), zAxle, zMid, length) - SelfTestField(test, x - new float3(0, 0, e), zAxle, zMid, length)) / (2 * e);
                nodeF[n] = new float3x3(dx, dy, dz);
            }
            shapeCount = 0;
            if (test == "pole")
            {
                for (int n = 0; n < nodeCount; n++)
                {
                    nodesNow[n] = restNodes[n];
                    nodeF[n] = float3x3.identity;
                }
                shapes[0] = new TestDriveDeformSkinJobs.Shape
                {
                    C = new float3(0.15f, 0.5f, zFront - 0.12f), A = new float3(0, 1, 0), HalfLength = 2f, Radius = 0.15f, Band = ImprintBand,
                    D = new float3(0, 0, -1)
                };
                shapeCount = 1;
            }
            long t0 = Stopwatch.GetTimestamp();
            ScheduleSkin(default, t0);
            CompleteSkin(true);
            float ms = Ms(Stopwatch.GetTimestamp() - t0);
            float seam = SeamGap();
            int folded = 0;
            float deepest = 0f;
            for (int v = 0; v < vertexCount; v++)
            {
                if (meshLambda[vertexMesh[v]] <= 0f) continue;
                // Fold amplitude = distance from the pure lattice position.
                Sample(embed[v], out float3 d, out float3x3 F);
                float off = math.length(displacement[v] - d);
                if (off > 0.005f) folded++;
                deepest = math.max(deepest, off);
            }
            log.Append("SELFTEST ").Append(carName).Append(' ').Append(test).Append(": skin+upload ").Append(ms.ToString("0.00")).Append(" ms (main), seam gap ")
               .Append((seam * 1000f).ToString("0.000")).Append(" mm, vertices off the lattice by >5 mm ").Append(folded).Append(", deepest ")
               .Append((deepest * 100f).ToString("0.0")).Append(" cm, crush F ").Append(CrushFront.ToString("0.00")).Append(" torn parts ")
               .Append(TornParts()).Append('\n');
            if (gpuMeshes > 0)
            {
                CompareGpuCpu(out float dp, out float da, out int compared);
                log.Append("SELFTEST ").Append(carName).Append(' ').Append(test).Append(": GPU vs CPU over ").Append(compared).Append(" meshes: max position ")
                   .Append((dp * 1000f).ToString("0.000")).Append(" mm, max normal ").Append(da.ToString("0.00")).Append(" deg, dispatches ")
                   .Append(gpuDispatches).Append('\n');
            }
            if (test == "crush")
            {
                // Worker cost of one full skin: every vertex, one thread (Burst), then per worker.
                var force = new NativeArray<byte>(parts.Count, Allocator.TempJob);
                var skip = new NativeArray<byte>(parts.Count, Allocator.TempJob);
                for (int m = 0; m < parts.Count; m++) force[m] = 1;
                var job = new TestDriveDeformSkinJobs.SkinJob
                {
                    Embed = embed, RestLocal = restLocal, RestNormal = restNormal, RestTangent = restTangent, RestCar = restCar, VertexMesh = vertexMesh,
                    VertexOffset = vertexOffset, FoldNormal = foldNormal, MeshToCar = meshToCarM, CarToMesh = carToMeshM, MeshStride = meshStride,
                    MeshLambda = meshLambda, MeshSkip = skip, MeshForce = force, NodeDisp = nodeDisp, NodeF = nodeF, Corners = corners,
                    CellDirty = cellDirty, Shapes = shapes, ShapeCount = 0, ImprintScale = imprintScale, ImprintCap = ImprintCap,
                    PlaneFlatten = PlaneFlatten, Clamps = clamps ? 1 : 0, Eye = eyePoint, EyeRadius = clamps ? EyeBubble : 0f, Wheel = wheelPoint,
                    WheelRadius = clamps ? WheelClearance : 0f, Imprint = imprint, Displacement = displacement, Flags = vertexFlags,
                    VertexBuffer = vertexBuffer
                };
                job.Run(vertexCount);
                long j0 = Stopwatch.GetTimestamp();
                job.Run(vertexCount);
                float single = Ms(Stopwatch.GetTimestamp() - j0);
                long j1 = Stopwatch.GetTimestamp();
                job.Schedule(vertexCount, SkinBatch).Complete();
                float parallel = Ms(Stopwatch.GetTimestamp() - j1);
                force.Dispose();
                skip.Dispose();
                int workers = Unity.Jobs.LowLevel.Unsafe.JobsUtility.JobWorkerCount;
                log.Append("SELFTEST ").Append(carName).Append(" skin cost: every vertex on one thread ").Append(single.ToString("0.00")).Append(" ms (")
                   .Append((single * 1e6f / Math.Max(1, vertexCount)).ToString("0.0")).Append(" ns a vertex), on the ").Append(workers)
                   .Append(" workers ").Append(parallel.ToString("0.00")).Append(" ms wall\n");

                // P4's broken lamp lens: collapse the triangles of the first lamp within 0.15 m of its centre.
                for (int m = 0; m < parts.Count; m++)
                {
                    Part part = parts[m];
                    if (part.renderer == null || part.clone == null) continue;
                    string pn = (part.source != null ? part.source.name : "") + " " + part.filter.name;
                    if (!TestDriveWheelRig.Has(pn, "lamp") && !TestDriveWheelRig.Has(pn, "light")) continue;
                    int3 tri = triangles[part.firstTriangle];
                    float3 at = restCar[tri.x] + displacement[tri.x];
                    int before = tornTriangles;
                    int collapsed = CollapseTriangles(part.renderer, at, 0.15f);
                    log.Append("SELFTEST ").Append(carName).Append(" collapse: ").Append(collapsed).Append(" triangles of ").Append(pn.Trim())
                       .Append(" (Torn reported ").Append(tornTriangles - before).Append(")\n");
                    break;
                }
            }
            log.Append("SELFTEST ").Append(carName).Append(' ').Append(test).Append(": torn events ").Append(tornEvents).Append(", torn triangles ")
               .Append(tornTriangles).Append('\n');
            Shoot(output, carName + "_" + test, body);
            RestoreLattice();
            suppressUntilRest = false;
            bool rest = MatchesRest(out string detail);
            log.Append("SELFTEST ").Append(carName).Append(' ').Append(test).Append(": repair matches rest ").Append(rest).Append(' ').Append(detail).Append('\n');
        }
        Torn -= onTorn;
        if (tests.IndexOf("traffic", StringComparison.OrdinalIgnoreCase) >= 0) SelfTestTraffic(log);
        string text = log.ToString();
        Debug.Log("[Deform Selftest]\n" + text);
        System.IO.File.AppendAllText(System.IO.Path.Combine(output, "deform_selftest.txt"), text);
    }

    /// <summary>Self-test: deformers for the imported (GLB) traffic models, one car per model: are their bodies deformed
    /// and embedded in a lattice, and is any mesh left rigid as unusable (the reasons are logged by Build).</summary>
    private static void SelfTestTraffic(System.Text.StringBuilder log)
    {
        var seen = new HashSet<string>();
        foreach (ExteriorTrafficCarAgent agent in UnityEngine.Object.FindObjectsByType<ExteriorTrafficCarAgent>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            string n = agent.name;
            int open = n.IndexOf('(');
            if (open < 0 || !seen.Add(n)) continue;
            TestDriveDeform d = EnsureTraffic(agent.transform);
            if (d == null)
            {
                log.Append("SELFTEST traffic ").Append(n).Append(": no deformer\n");
                continue;
            }
            d.Sync();
            log.Append("SELFTEST traffic ").Append(n).Append(": ").Append(d.parts.Count).Append(" meshes, ").Append(d.vertexCount).Append(" vertices, ")
               .Append(d.followers.Count).Append(" rigid followers, lattice skin ").Append(d.skinActive).Append(", cells ").Append(d.cellCount).Append('\n');
            if (seen.Count >= 12) break;
        }
    }

    private int TornParts()
    {
        int n = 0;
        for (int m = 0; m < parts.Count; m++)
            if (parts[m].tear != null && parts[m].tear.collapsedCount > 0) n++;
        return n;
    }

    private void Sample(TestDriveDeformSkinJobs.Embed e, out float3 d, out float3x3 F)
    {
        TestDriveDeformSkinJobs.Sample(e.Cell, new float3(e.U, e.V, e.W), corners, nodeDisp, nodeF, out d, out F);
    }

    private static float3 SelfTestField(string test, float3 x, float zAxle, float zMid, float length)
    {
        switch (test)
        {
            case "crush":
                // The nose ahead of the axle line shortened to 60 %.
                if (x.z > zAxle) x.z = zAxle + (x.z - zAxle) * 0.6f;
                return x;
            case "bend":
            {
                // Bent around a vertical axis: 0.25 m sideways at the ends.
                float s = (x.z - zMid) / (0.5f * length);
                x.x += 0.25f * s * s;
                x.z -= 0.05f * s * s * math.sign(s);
                return x;
            }
            case "shear":
                x.x += 0.15f * (x.z - zMid) / (0.5f * length) * math.saturate(x.y / 1.4f);
                return x;
            case "side":
            {
                // A side hit: the left flank pushed in by up to 0.15 m around the middle, shortening the panels.
                float w = math.saturate(1f - math.abs(x.z - zMid) / 1.2f);
                if (x.x < 0f) x.x += 0.15f * w * w * math.saturate(-x.x / 0.9f);
                x.z = zMid + (x.z - zMid) * (1f - 0.25f * w * math.saturate(-x.x / 0.9f));
                return x;
            }
            default:
                return x;
        }
    }

    private void Shoot(string folder, string label, Bounds body)
    {
        var go = new GameObject("Deform Selftest Camera");
        try
        {
            Camera cam = go.AddComponent<Camera>();
            cam.enabled = false;
            cam.fieldOfView = 40f;
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = 200f;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.55f, 0.6f, 0.68f);
            Vector3 centre = transform.TransformPoint(body.center);
            var views = new[] { new Vector3(-0.75f, 0.45f, 1f), new Vector3(1f, 0.35f, 0.15f), new Vector3(0.15f, 1.4f, 0.55f) };
            var rt = new RenderTexture(1280, 720, 24, RenderTextureFormat.ARGB32) { antiAliasing = 4 };
            var tex = new Texture2D(1280, 720, TextureFormat.RGB24, false);
            for (int i = 0; i < views.Length; i++)
            {
                Vector3 dir = transform.TransformDirection(views[i].normalized);
                cam.transform.position = centre + dir * (body.size.magnitude * 1.25f);
                cam.transform.LookAt(centre);
                cam.targetTexture = rt;
                cam.Render();
                RenderTexture previous = RenderTexture.active;
                RenderTexture.active = rt;
                tex.ReadPixels(new Rect(0, 0, 1280, 720), 0, 0);
                tex.Apply();
                RenderTexture.active = previous;
                System.IO.File.WriteAllBytes(System.IO.Path.Combine(folder, "deform_" + label + "_v" + i + ".png"), tex.EncodeToPNG());
            }
            cam.targetTexture = null;
            Destroy(tex);
            rt.Release();
            Destroy(rt);
        }
        finally
        {
            Destroy(go);
        }
    }
}

/// <summary>The Burst jobs of the lattice skin (see TestDriveDeform's lattice half).</summary>
public static class TestDriveDeformSkinJobs
{
    public const byte FlagImprint = 1, FlagOutside = 2;

    /// <summary>A vertex's place in the lattice: cell and trilinear coordinates (beyond 0..1 outside every cell).</summary>
    public struct Embed
    {
        public ushort Cell;
        public half U, V, W;
    }

    /// <summary>An obstacle that imprints (Plane 0: a capsule or sphere pressing in along D) or flattens (Plane 1).</summary>
    public struct Shape
    {
        public float3 C, A, D;
        public float HalfLength, Radius, Band;
        public int Plane;
    }

    public static float Weight(int k, float3 u)
    {
        return ((k & 1) != 0 ? u.x : 1f - u.x) * ((k & 2) != 0 ? u.y : 1f - u.y) * ((k & 4) != 0 ? u.z : 1f - u.z);
    }

    /// <summary>Displacement (trilinear, extrapolating outside the cell) and gradient (trilinear at the clamped point).</summary>
    public static void Sample(int cell, float3 uvw, NativeArray<int> corners, NativeArray<float3> nodeDisp, NativeArray<float3x3> nodeF,
        out float3 d, out float3x3 F)
    {
        float3 uc = math.saturate(uvw);
        bool inside = math.all(uc == uvw);
        d = float3.zero;
        F = default;
        int b = cell * 8;
        for (int k = 0; k < 8; k++)
        {
            int n = corners[b + k];
            float w = Weight(k, uc);
            d += (inside ? w : Weight(k, uvw)) * nodeDisp[n];
            float3x3 f = nodeF[n];
            F.c0 += w * f.c0;
            F.c1 += w * f.c1;
            F.c2 += w * f.c2;
        }
    }

    public static float3x3 Cofactor(float3x3 m)
    {
        // cof(M) = det(M) M^-T: columns are cross products of M's columns.
        return new float3x3(math.cross(m.c1, m.c2), math.cross(m.c2, m.c0), math.cross(m.c0, m.c1));
    }

    /// <summary>Rest point to trilinear coordinates of a cell (Newton from the box guess).</summary>
    public static float3 InverseTrilinear(float3 x, int cell, NativeArray<int> corners, NativeArray<float3> restNodes, float3 lo, float3 hi)
    {
        float3 u = (x - lo) / math.max(hi - lo, 1e-5f);
        int b = cell * 8;
        for (int iter = 0; iter < 6; iter++)
        {
            float3 p = float3.zero, du = float3.zero, dv = float3.zero, dw = float3.zero;
            for (int k = 0; k < 8; k++)
            {
                float3 q = restNodes[corners[b + k]];
                float wx = (k & 1) != 0 ? u.x : 1f - u.x, wy = (k & 2) != 0 ? u.y : 1f - u.y, wz = (k & 4) != 0 ? u.z : 1f - u.z;
                float sx = (k & 1) != 0 ? 1f : -1f, sy = (k & 2) != 0 ? 1f : -1f, sz = (k & 4) != 0 ? 1f : -1f;
                p += wx * wy * wz * q;
                du += sx * wy * wz * q;
                dv += wx * sy * wz * q;
                dw += wx * wy * sz * q;
            }
            float3 r = p - x;
            if (math.lengthsq(r) < 1e-12f) break;
            var j = new float3x3(du, dv, dw);
            if (math.abs(math.determinant(j)) < 1e-12f) break;
            u -= math.mul(math.inverse(j), r);
        }
        return u;
    }

    public static quaternion Polar(float3x3 f)
    {
        if (math.abs(math.determinant(f)) < 1e-6f) return quaternion.identity;
        float3x3 r = f;
        for (int i = 0; i < 8; i++) r = 0.5f * (r + math.transpose(math.inverse(r)));
        r.c0 = math.normalizesafe(r.c0, new float3(1, 0, 0));
        r.c1 = math.normalizesafe(r.c1 - math.dot(r.c1, r.c0) * r.c0, new float3(0, 1, 0));
        r.c2 = math.cross(r.c0, r.c1);
        return new quaternion(r);
    }

    public static uint EncodeOct(float3 n)
    {
        n /= math.abs(n.x) + math.abs(n.y) + math.abs(n.z) + 1e-20f;
        float2 e = n.z >= 0f ? n.xy : (1f - math.abs(n.yx)) * math.select(new float2(-1f), new float2(1f), n.xy >= 0f);
        uint2 q = (uint2)math.round(math.saturate(e * 0.5f + 0.5f) * 65535f);
        return q.x | (q.y << 16);
    }

    public static float3 DecodeOct(uint packed)
    {
        float2 e = new float2(packed & 0xFFFF, packed >> 16) / 65535f * 2f - 1f;
        float3 n = new float3(e.x, e.y, 1f - math.abs(e.x) - math.abs(e.y));
        float t = math.saturate(-n.z);
        n.xy += math.select(new float2(t), new float2(-t), n.xy >= 0f);
        return math.normalizesafe(n, new float3(0, 1, 0));
    }

    /// <summary>Hash value noise in -1..1 (the same in TestDriveLatticeSkin.compute).</summary>
    public static float Hash(int3 q)
    {
        uint h = ((uint)q.x * 73856093u) ^ ((uint)q.y * 19349663u) ^ ((uint)q.z * 83492791u);
        h ^= h >> 13;
        h *= 0x5bd1e995u;
        h ^= h >> 15;
        return (h & 0xFFFFFFu) * (2f / 16777215f) - 1f;
    }

    public static float ValueNoise(float3 x)
    {
        float3 i = math.floor(x), f = x - i;
        float3 s = f * f * (3f - 2f * f);
        int3 q = (int3)i;
        float a = math.lerp(Hash(q), Hash(q + new int3(1, 0, 0)), s.x);
        float b = math.lerp(Hash(q + new int3(0, 1, 0)), Hash(q + new int3(1, 1, 0)), s.x);
        float c = math.lerp(Hash(q + new int3(0, 0, 1)), Hash(q + new int3(1, 0, 1)), s.x);
        float d = math.lerp(Hash(q + new int3(0, 1, 1)), Hash(q + new int3(1, 1, 1)), s.x);
        return math.lerp(math.lerp(a, b, s.y), math.lerp(c, d, s.y), s.z);
    }

    /// <summary>Triangle wave in -0.85..0.85 over one period, crests rounded over 15 % of it: flat facets, tight creases.
    /// Returns the value and its derivative per period.</summary>
    public static float2 FoldWave(float phase)
    {
        const float r = 0.075f;
        float x = phase - math.floor(phase);
        float dt = math.abs(x - 0.5f);           // distance to the upper crest
        float db = 0.5f - dt;                    // to the lower crest
        float s = x >= 0.5f ? 1f : -1f;
        if (dt < r) return new float2(1f - 2f * r - (2f / r) * dt * dt, -(4f / r) * dt * s);
        if (db < r) return new float2(-(1f - 2f * r) + (2f / r) * db * db, (4f / r) * db * -s);
        return new float2(1f - 4f * dt, -4f * s);
    }

    /// <summary>Lattice embedding of every vertex: the cell of its group that holds its rest position, else the nearest
    /// cell of the group (the vertex then follows that cell's extrapolation, rigidly for a rigid move).</summary>
    [BurstCompile(CompileSynchronously = true)]
    public struct LocateJob : IJobParallelFor
    {
        [ReadOnly] public NativeArray<float3> RestCar;
        [ReadOnly] public NativeArray<int> VertexMesh;
        [ReadOnly] public NativeArray<byte> MeshGroup;
        [ReadOnly] public NativeArray<float3> RestNodes;
        [ReadOnly] public NativeArray<int> Corners;
        [ReadOnly] public NativeArray<float3> CellLo, CellHi;
        [ReadOnly] public NativeArray<int> GroupCellStart, GroupCells;
        public int Groups;
        [WriteOnly] public NativeArray<Embed> Embed;
        public NativeArray<byte> Flags;

        public void Execute(int v)
        {
            float3 x = RestCar[v];
            int g = MeshGroup[VertexMesh[v]];
            if (g >= Groups || GroupCellStart[g + 1] == GroupCellStart[g]) g = 0;
            int best = -1;
            float bestDistance = float.MaxValue;
            float3 uvw = float3.zero;
            bool inside = false;
            int end = GroupCellStart[g + 1];
            for (int i = GroupCellStart[g]; i < end; i++)
            {
                int c = GroupCells[i];
                float3 lo = CellLo[c], hi = CellHi[c];
                float d = math.length(math.max(0f, math.max(lo - x, x - hi)));
                if (d <= 0f)
                {
                    float3 u = InverseTrilinear(x, c, Corners, RestNodes, lo, hi);
                    if (math.all(u >= -1e-3f) && math.all(u <= 1.001f))
                    {
                        best = c;
                        uvw = math.saturate(u);
                        inside = true;
                        break;
                    }
                    d = 1e-4f;
                }
                if (d < bestDistance)
                {
                    bestDistance = d;
                    best = c;
                }
            }
            if (best < 0) best = 0;
            if (!inside) uvw = math.clamp(InverseTrilinear(x, best, Corners, RestNodes, CellLo[best], CellHi[best]), -1f, 2f);
            Embed[v] = new Embed { Cell = (ushort)best, U = (half)uvw.x, V = (half)uvw.y, W = (half)uvw.z };
            Flags[v] = inside ? (byte)0 : FlagOutside;
        }
    }

    /// <summary>The weld-averaged rest normal (car space) of every vertex: all vertices of one mesh at one rest position
    /// (0.1 mm) share it, across UV seams and hard edges, so the fold layer moves them alike.</summary>
    [BurstCompile(CompileSynchronously = true)]
    public struct FoldNormalJob : IJob
    {
        public int VertexCount;
        [ReadOnly] public NativeArray<float3> RestCar;
        [ReadOnly] public NativeArray<int> VertexMesh;
        [ReadOnly] public NativeArray<int> VertexGroup;
        [ReadOnly] public NativeArray<float3> GroupRestNormal;
        [ReadOnly] public NativeArray<float3> RestNormal;
        [ReadOnly] public NativeArray<float4x4> CarToMesh;
        public NativeParallelHashMap<int4, int> Map;
        public NativeArray<float3> Sum;
        [WriteOnly] public NativeArray<uint> FoldNormal;

        public void Execute()
        {
            int slots = 0;
            var slotOf = new NativeArray<int>(VertexCount, Allocator.Temp);
            for (int v = 0; v < VertexCount; v++)
            {
                int m = VertexMesh[v];
                var key = new int4((int3)math.round(RestCar[v] * 10000f), m);
                if (!Map.TryGetValue(key, out int s))
                {
                    s = slots++;
                    Map.TryAdd(key, s);
                    Sum[s] = float3.zero;
                }
                slotOf[v] = s;
                float3 local = GroupRestNormal[VertexGroup[v]];
                if (math.lengthsq(local) < 0.5f) local = math.normalizesafe(RestNormal[v], new float3(0, 1, 0));
                float3 car = math.normalizesafe(math.mul(math.transpose((float3x3)CarToMesh[m]), local), new float3(0, 1, 0));
                Sum[s] += car;
            }
            for (int v = 0; v < VertexCount; v++)
            {
                float3 n = Sum[slotOf[v]];
                FoldNormal[v] = EncodeOct(math.lengthsq(n) > 1e-12f ? math.normalize(n) : new float3(0, 1, 0));
            }
            slotOf.Dispose();
        }
    }

    /// <summary>Per step: node displacements, which nodes moved more than the threshold since they were last skinned,
    /// and the dirty cells (a moved corner, a forced cell, or within an obstacle's reach).</summary>
    [BurstCompile(CompileSynchronously = true, DisableSafetyChecks = true, FloatMode = FloatMode.Fast)]
    public struct DirtyJob : IJob
    {
        public int NodeCount, CellCount;
        public float Threshold;
        [ReadOnly] public NativeArray<float3> RestNodes, Nodes;
        public NativeArray<float3> LastSkinned, NodeDisp;
        [ReadOnly] public NativeArray<int> Corners;
        [ReadOnly] public NativeArray<byte> CellForce;
        public NativeArray<byte> CellDirty;
        [ReadOnly] public NativeArray<Shape> Shapes;
        public int ShapeCount;
        public NativeArray<float> Stats;

        public void Execute()
        {
            var moved = new NativeArray<byte>(NodeCount, Allocator.Temp);
            float largest = 0f;
            for (int n = 0; n < NodeCount; n++)
            {
                float3 x = Nodes[n];
                float3 d = x - RestNodes[n];
                NodeDisp[n] = d;
                largest = math.max(largest, math.length(d));
                if (math.lengthsq(x - LastSkinned[n]) > Threshold * Threshold)
                {
                    moved[n] = 1;
                    LastSkinned[n] = x;
                }
            }
            int dirty = 0;
            for (int c = 0; c < CellCount; c++)
            {
                bool any = CellForce[c] != 0;
                float3 lo = new float3(float.MaxValue), hi = new float3(float.MinValue);
                for (int k = 0; k < 8; k++)
                {
                    int n = Corners[c * 8 + k];
                    any |= moved[n] != 0;
                    lo = math.min(lo, Nodes[n]);
                    hi = math.max(hi, Nodes[n]);
                }
                for (int s = 0; s < ShapeCount && !any; s++)
                {
                    Shape sh = Shapes[s];
                    if (sh.Plane != 0)
                    {
                        // A plane: any corner within 3 cm of it or beyond.
                        for (int k = 0; k < 8 && !any; k++) any = math.dot(Nodes[Corners[c * 8 + k]] - sh.C, sh.D) < 0.05f;
                        continue;
                    }
                    float3 reach = math.abs(sh.A) * sh.HalfLength + sh.Radius + sh.Band;
                    any = math.all(lo <= sh.C + reach) && math.all(hi >= sh.C - reach);
                }
                CellDirty[c] = (byte)(any ? 1 : 0);
                dirty += any ? 1 : 0;
            }
            Stats[0] = dirty;
            Stats[1] = largest;
            moved.Dispose();
        }
    }

    /// <summary>
    /// The skin: for every vertex of a dirty cell, position = rest + trilinear corner displacement; F = trilinear corner
    /// gradient; normal = cofactor(F) rest normal; tangent = F rest tangent; then the fold layer, the imprint layer
    /// (updated here from the obstacles: kept at its largest, in rest space), the eye-bubble and steering-wheel clamp;
    /// written into the mesh's 32-bit stream 0.
    /// </summary>
    [BurstCompile(CompileSynchronously = true, DisableSafetyChecks = true, FloatMode = FloatMode.Fast)]
    public struct SkinJob : IJobParallelFor
    {
        [ReadOnly] public NativeArray<Embed> Embed;
        [ReadOnly] public NativeArray<float3> RestLocal, RestNormal, RestCar;
        [ReadOnly] public NativeArray<float4> RestTangent;
        [ReadOnly] public NativeArray<int> VertexMesh, VertexOffset;
        [ReadOnly] public NativeArray<uint> FoldNormal;
        [ReadOnly] public NativeArray<float4x4> MeshToCar, CarToMesh;
        [ReadOnly] public NativeArray<int> MeshStride;
        [ReadOnly] public NativeArray<float> MeshLambda;
        [ReadOnly] public NativeArray<byte> MeshSkip, MeshForce;
        [ReadOnly] public NativeArray<float3> NodeDisp;
        [ReadOnly] public NativeArray<float3x3> NodeF;
        [ReadOnly] public NativeArray<int> Corners;
        [ReadOnly] public NativeArray<byte> CellDirty;
        [ReadOnly] public NativeArray<Shape> Shapes;
        public int ShapeCount;
        public float ImprintScale, ImprintCap, PlaneFlatten;
        public int Clamps;
        public float3 Eye, Wheel;
        public float EyeRadius, WheelRadius;
        public NativeArray<float4> Imprint;
        public NativeArray<float3> Displacement;
        public NativeArray<byte> Flags;
        [NativeDisableParallelForRestriction] public NativeArray<float> VertexBuffer;

        public void Execute(int v)
        {
            int m = VertexMesh[v];
            if (MeshSkip[m] != 0) return;
            Embed e = Embed[v];
            if (CellDirty[e.Cell] == 0 && MeshForce[m] == 0) return;
            Sample(e.Cell, new float3(e.U, e.V, e.W), Corners, NodeDisp, NodeF, out float3 d, out float3x3 F);
            float3 x = RestCar[v];
            float3 p = x + d;
            float3x3 toCar = (float3x3)MeshToCar[m], toMesh = (float3x3)CarToMesh[m];
            float3 restN = math.normalizesafe(math.mul(math.transpose(toMesh), RestNormal[v]), new float3(0, 1, 0));
            float3x3 cof = Cofactor(F);
            float3 n = math.normalizesafe(math.mul(cof, restN), restN);

            float lambda = MeshLambda[m];
            if (lambda > 0f && MayFold(F)) Fold(F, cof, DecodeOct(FoldNormal[v]), x, lambda, ref p, ref n);

            float4 u = Imprint[v];
            if (ShapeCount > 0)
            {
                float4 before = u;
                u = Press(p, F, u);
                if (math.any(u != before)) Imprint[v] = u;
            }
            if (math.lengthsq(u.xyz) > 0f)
            {
                float3 offset = ImprintOffset(p, F, u, ImprintScale);
                p += offset;
                // Only a visible imprint (over 2 mm) has its normals rebuilt from the faces (the weld-group normal job).
                if (math.lengthsq(offset) > 4e-6f) Flags[v] = (byte)(Flags[v] | FlagImprint);
            }
            if (Clamps != 0)
            {
                p = KeepOut(x, p, Eye, EyeRadius);
                p = KeepOut(x, p, Wheel, WheelRadius);
            }
            Displacement[v] = p - x;

            float3 local = math.transform(CarToMesh[m], p);
            float3 nl = math.normalizesafe(math.mul(math.transpose(toCar), n), RestNormal[v]);
            int o = VertexOffset[v];
            VertexBuffer[o] = local.x;
            VertexBuffer[o + 1] = local.y;
            VertexBuffer[o + 2] = local.z;
            VertexBuffer[o + 3] = nl.x;
            VertexBuffer[o + 4] = nl.y;
            VertexBuffer[o + 5] = nl.z;
            if (MeshStride[m] == 10)
            {
                float4 rt = RestTangent[v];
                float3 t = math.mul(toMesh, math.mul(F, math.mul(toCar, rt.xyz)));
                t = math.normalizesafe(t, rt.xyz);
                VertexBuffer[o + 6] = t.x;
                VertexBuffer[o + 7] = t.y;
                VertexBuffer[o + 8] = t.z;
                VertexBuffer[o + 9] = rt.w;
            }
        }

        /// <summary>The imprint of the obstacles at the deformed point p (before the imprint): a rest-space offset with
        /// its base depth; a new push replaces the stored one when it is larger than what is left of it.</summary>
        private float4 Press(float3 p, float3x3 F, float4 u)
        {
            float det = math.determinant(F);
            if (math.abs(det) < 1e-4f) return u;
            float3x3 inv = math.inverse(F);
            for (int i = 0; i < ShapeCount; i++)
            {
                Shape s = Shapes[i];
                float3 e = p - s.C;
                float push;
                if (s.Plane != 0)
                {
                    float depth = math.dot(e, s.D);
                    if (depth >= 0f) continue;
                    push = math.min(-depth, PlaneFlatten);
                }
                else
                {
                    float along = math.dot(e, s.A);
                    float3 e2 = e - math.clamp(along, -s.HalfLength, s.HalfLength) * s.A;
                    float depth = math.dot(e2, s.D);
                    float r = math.length(e2 - depth * s.D);
                    float radius = s.Radius;
                    float pen = radius - depth;
                    if (pen <= 0f) continue;
                    // Exact shape where it reaches, spread with the dent falloff (and its rim) over the band beyond.
                    float exact = r < radius ? math.sqrt(radius * radius - r * r) - depth : -1f;
                    float contact = depth > 0f ? math.sqrt(math.max(0f, radius * radius - depth * depth)) : radius;
                    float t = r / (contact + s.Band);
                    float soft = 0f;
                    if (t < 1f)
                    {
                        float w = 1f - t * t;
                        soft = pen * w * w;
                    }
                    if (t > 0.85f && t < 1.2f)
                    {
                        float b = math.saturate((t - 0.85f) / 0.35f);
                        soft -= 0.08f * pen * 16f * b * b * (1f - b) * (1f - b);
                    }
                    push = math.max(exact, soft);
                    if (math.abs(push) < 1e-5f) continue;
                    push = math.min(push, ImprintCap);
                }
                float left = math.length(ImprintOffset(p, F, u, 1f));
                if (math.abs(push) <= left) continue;
                float3 un = math.mul(inv, s.D * push);
                float l = math.length(un);
                if (l > ImprintCap) un *= ImprintCap / l;
                u = new float4(un, math.dot(p, s.D * math.sign(push)));
            }
            return u;
        }

        /// <summary>Keeps a moved vertex out of a sphere (no closer than its rest distance, at most the radius). The job
        /// runs in fast float mode, whose length and division round by up to about 1e-3: a vertex put exactly on the
        /// sphere could land a fraction of a millimetre inside it, so a moved vertex is kept KeepOutMargin outside.
        /// A vertex that has not moved is left exactly where it is.</summary>
        private static float3 KeepOut(float3 rest, float3 p, float3 centre, float radius)
        {
            if (radius <= 0f) return p;
            float3 d = p - rest;
            if (math.dot(d, d) < 1e-12f) return p;
            float allowed = math.min(radius, math.length(rest - centre)) + KeepOutMargin;
            float3 e = p - centre;
            float l = math.length(e);
            if (l >= allowed) return p;
            float3 outward = l > 1e-5f ? e / l : math.normalizesafe(rest - centre, new float3(0f, 1f, 0f));
            return centre + outward * allowed;
        }

        private const float KeepOutMargin = 0.002f;
    }

    /// <summary>The imprint as applied at the un-imprinted point p: F u, less however far the lattice itself has since
    /// carried p along it past the base depth recorded with it (so a dent the lattice catches up with is not doubled).</summary>
    public static float3 ImprintOffset(float3 p, float3x3 F, float4 u, float scale)
    {
        float3 o = math.mul(F, u.xyz * scale);
        float l = math.length(o);
        if (l < 1e-7f) return float3.zero;
        float3 dir = o / l;
        float consumed = math.max(0f, math.dot(p, dir) - u.w);
        return dir * math.max(0f, l - consumed);
    }

    /// <summary>False when no direction is shortened below 1/1.03 (Gershgorin bound on the smallest eigenvalue of
    /// F^T F, which bounds the in-plane one from below): such a vertex cannot fold, and the fold layer is skipped
    /// without changing any result.</summary>
    public static bool MayFold(float3x3 F)
    {
        float c00 = math.dot(F.c0, F.c0), c11 = math.dot(F.c1, F.c1), c22 = math.dot(F.c2, F.c2);
        float c01 = math.abs(math.dot(F.c0, F.c1)), c02 = math.abs(math.dot(F.c0, F.c2)), c12 = math.abs(math.dot(F.c1, F.c2));
        float bound = math.min(c00 - c01 - c02, math.min(c11 - c01 - c12, c22 - c02 - c12));
        return bound < 1f / (1.03f * 1.03f);
    }

    /// <summary>
    /// The fold layer. In the rest tangent plane (basis from the weld-averaged normal nw) the panel's metric is
    /// G = [ti . (F^T F) tj]; its smaller eigenvalue is the squared stretch c^2 along e. Below c = 1/1.03 the panel
    /// folds with amplitude (lambda/pi) sqrt(1/c - 1.03) (at most 0.6 lambda), along the deformed weld normal, as a
    /// rounded triangle wave of X.e / lambda roughened by noise; the normal tilts by the analytic slope along F e.
    /// </summary>
    public static void Fold(float3x3 F, float3x3 cof, float3 nw, float3 x, float lambda, ref float3 p, ref float3 n)
    {
        float3 t1 = math.normalize(math.cross(nw, math.abs(nw.y) < 0.9f ? new float3(0, 1, 0) : new float3(1, 0, 0)));
        float3 t2 = math.cross(nw, t1);
        float3 a = math.mul(F, t1), b = math.mul(F, t2);
        float g11 = math.dot(a, a), g12 = math.dot(a, b), g22 = math.dot(b, b);
        float mean = 0.5f * (g11 + g22), diff = 0.5f * (g11 - g22);
        float lmin = mean - math.sqrt(diff * diff + g12 * g12);
        float c = math.sqrt(math.max(lmin, 1e-6f));
        float excess = 1f / c - 1.03f;
        if (excess <= 0f) return;
        float amplitude = math.min(lambda / math.PI * math.sqrt(excess), 0.6f * lambda);
        float2 v1 = new float2(g12, lmin - g11), v2 = new float2(lmin - g22, g12);
        float2 ev = math.lengthsq(v1) >= math.lengthsq(v2) ? v1 : v2;
        if (math.lengthsq(ev) < 1e-14f) ev = new float2(1f, 0f);
        float3 dir = math.normalize(ev.x * t1 + ev.y * t2);
        if (math.dot(dir, new float3(0.37f, 0.53f, 0.76f)) < 0f) dir = -dir;
        float phase = math.dot(x, dir) / lambda + (1.5f / (2f * math.PI)) * ValueNoise(x * 3f);
        float2 wave = FoldWave(phase);
        float3 nd = math.normalizesafe(math.mul(cof, nw), nw);
        p += nd * (amplitude * wave.x);
        float3 fe = math.mul(F, dir);
        float le = math.max(math.length(fe), 1e-4f);
        float slope = amplitude * wave.y / lambda / le;
        n = math.normalizesafe(n - (slope * math.sign(math.dot(n, nd) + 1e-6f)) * (fe / le), n);
    }

    /// <summary>Node displacement and gradient packed for the GPU (48 B a node), and the dirty cells as uints.</summary>
    [BurstCompile(CompileSynchronously = true, DisableSafetyChecks = true, FloatMode = FloatMode.Fast)]
    public struct PackNodesJob : IJob
    {
        [ReadOnly] public NativeArray<float3> NodeDisp;
        [ReadOnly] public NativeArray<float3x3> NodeF;
        [ReadOnly] public NativeArray<byte> CellDirty;
        [WriteOnly] public NativeArray<float4> Pack;
        [WriteOnly] public NativeArray<uint> Words;

        public void Execute()
        {
            for (int n = 0; n < NodeDisp.Length; n++)
            {
                float3 d = NodeDisp[n];
                float3x3 f = NodeF[n];
                Pack[n * 3] = new float4(d, f.c0.x);
                Pack[n * 3 + 1] = new float4(f.c0.y, f.c0.z, f.c1.x, f.c1.y);
                Pack[n * 3 + 2] = new float4(f.c1.z, f.c2.x, f.c2.y, f.c2.z);
            }
            for (int c = 0; c < CellDirty.Length; c++) Words[c] = CellDirty[c];
        }
    }

    /// <summary>Per mesh: the first and last vertex in a dirty cell (mesh-local), for the upload.</summary>
    [BurstCompile(CompileSynchronously = true, DisableSafetyChecks = true, FloatMode = FloatMode.Fast)]
    public struct RangeJob : IJobParallelFor
    {
        [ReadOnly] public NativeArray<Embed> Embed;
        [ReadOnly] public NativeArray<int> MeshFirstVertex;
        [ReadOnly] public NativeArray<byte> MeshSkip, MeshForce, CellDirty;
        public int VertexCount, BlockShift;
        public NativeArray<int2> MeshRange;
        [ReadOnly] public NativeArray<int> MeshBlockStart;
        [NativeDisableParallelForRestriction] public NativeArray<byte> BlockDirty;

        public void Execute(int m)
        {
            int first = MeshFirstVertex[m];
            int end = m + 1 < MeshFirstVertex.Length ? MeshFirstVertex[m + 1] : VertexCount;
            int lo = int.MaxValue, hi = -1, blocks = MeshBlockStart[m];
            if (MeshSkip[m] == 0)
            {
                bool all = MeshForce[m] != 0;
                for (int v = first; v < end; v++)
                {
                    if (!all && CellDirty[Embed[v].Cell] == 0) continue;
                    int local = v - first;
                    if (local < lo) lo = local;
                    hi = local;
                    BlockDirty[blocks + (local >> BlockShift)] = 1;
                }
            }
            MeshRange[m] = new int2(lo, hi);
        }
    }

    /// <summary>The imprinted vertices of the dirty cells, for the weld-group normal job.</summary>
    [BurstCompile(CompileSynchronously = true, DisableSafetyChecks = true, FloatMode = FloatMode.Fast)]
    public struct GatherJob : IJob
    {
        public int VertexCount;
        [ReadOnly] public NativeArray<Embed> Embed;
        [ReadOnly] public NativeArray<byte> Flags, CellDirty, MeshSkip;
        [ReadOnly] public NativeArray<int> VertexMesh;
        public NativeList<int> Moved;

        public void Execute()
        {
            Moved.Clear();
            for (int v = 0; v < VertexCount; v++)
                if ((Flags[v] & FlagImprint) != 0 && CellDirty[Embed[v].Cell] != 0 && MeshSkip[VertexMesh[v]] == 0) Moved.Add(v);
        }
    }

    /// <summary>Marks the cells of moved vertices (a scrape) for the next skin.</summary>
    [BurstCompile(CompileSynchronously = true)]
    public struct ForceCellsJob : IJob
    {
        [ReadOnly] public NativeList<int> Moved;
        [ReadOnly] public NativeArray<Embed> Embed;
        public NativeArray<byte> CellForce;

        public void Execute()
        {
            for (int i = 0; i < Moved.Length; i++) CellForce[Embed[Moved[i]].Cell] = 1;
        }
    }

    [BurstCompile(CompileSynchronously = true)]
    public struct ClearJob : IJob
    {
        public NativeArray<float4> Values;

        public void Execute()
        {
            for (int i = 0; i < Values.Length; i++) Values[i] = float4.zero;
        }
    }

    /// <summary>A scrape tick on the lattice path: vertices within the radius of the contact (at their current place)
    /// are pressed in along the direction, a few millimetres a tick, never past the cap; into the imprint layer.</summary>
    [BurstCompile(CompileSynchronously = true)]
    public struct ScrapeJob : IJob
    {
        public TestDriveDeformJobs.Impact Hit;
        public TestDriveDeformJobs.GridInfo Grid;
        [ReadOnly] public NativeArray<int> CellStart, CellVertices;
        [ReadOnly] public NativeArray<float3> RestCar, Displacement;
        [ReadOnly] public NativeArray<Embed> Embed;
        public NativeArray<float4> Imprint;
        public NativeArray<byte> CellForce;
        public NativeList<int> Moved;

        public void Execute()
        {
            Moved.Clear();
            TestDriveDeformJobs.Impact h = Hit;
            float reach = h.Radius + 0.3f;
            int3 lo = math.clamp((int3)math.floor((h.Point - reach - Grid.Origin) / Grid.Cell), 0, Grid.Dims - 1);
            int3 hi = math.clamp((int3)math.floor((h.Point + reach - Grid.Origin) / Grid.Cell), 0, Grid.Dims - 1);
            for (int z = lo.z; z <= hi.z; z++)
            for (int y = lo.y; y <= hi.y; y++)
            for (int x = lo.x; x <= hi.x; x++)
            {
                int cell = (z * Grid.Dims.y + y) * Grid.Dims.x + x;
                int end = CellStart[cell + 1];
                for (int i = CellStart[cell]; i < end; i++)
                {
                    int v = CellVertices[i];
                    float3 p = RestCar[v] + Displacement[v];
                    float r = math.length(p - h.Point);
                    if (r >= h.Radius) continue;
                    float w = 1f - (r / h.Radius) * (r / h.Radius);
                    float4 u = Imprint[v];
                    float pressed = math.dot(u.xyz, h.Dir);
                    if (pressed >= h.ScrapeCap) continue;
                    float3 basePoint = p - u.xyz;          // where the vertex would be without its imprint (rest-space approximation)
                    u.xyz += h.Dir * math.min(h.Depth * w * w, h.ScrapeCap - pressed);
                    u.w = math.dot(basePoint, math.normalizesafe(u.xyz, h.Dir));
                    Imprint[v] = u;
                    CellForce[Embed[v].Cell] = 1;
                    Moved.Add(v);
                }
            }
        }
    }

    [BurstCompile(CompileSynchronously = true)]
    public struct ClearForceJob : IJob
    {
        public NativeArray<byte> CellForce, MeshForce;

        public void Execute()
        {
            for (int i = 0; i < CellForce.Length; i++) CellForce[i] = 0;
            for (int i = 0; i < MeshForce.Length; i++) MeshForce[i] = 0;
        }
    }

    /// <summary>
    /// Tearing of tearable triangles in dirty cells: a triangle tears when its area grew past 1.8x or shrank below
    /// 0.25x of rest, or it flipped (dot of deformed and rest normal below -0.2), and one of its corners moved more than
    /// 0.08 m. Newly torn triangles are listed for the main thread, which collapses them.
    /// </summary>
    [BurstCompile(CompileSynchronously = true, DisableSafetyChecks = true, FloatMode = FloatMode.Fast)]
    public struct TearJob : IJob
    {
        [ReadOnly] public NativeArray<int3> Triangles;
        [ReadOnly] public NativeArray<int> TearTriangles;
        public NativeArray<byte> TearFlags;
        [ReadOnly] public NativeArray<float3> RestCar, Displacement;
        [ReadOnly] public NativeArray<Embed> Embed;
        [ReadOnly] public NativeArray<byte> CellDirty;
        public float MinDisplacement;
        public NativeList<int> NewTorn;

        public void Execute()
        {
            NewTorn.Clear();
            for (int i = 0; i < TearTriangles.Length; i++)
            {
                if (TearFlags[i] != 0) continue;
                int t = TearTriangles[i];
                int3 tri = Triangles[t];
                if (CellDirty[Embed[tri.x].Cell] == 0 && CellDirty[Embed[tri.y].Cell] == 0 && CellDirty[Embed[tri.z].Cell] == 0) continue;
                float3 da = Displacement[tri.x], db = Displacement[tri.y], dc = Displacement[tri.z];
                float moved = math.max(math.lengthsq(da), math.max(math.lengthsq(db), math.lengthsq(dc)));
                if (moved < MinDisplacement * MinDisplacement) continue;
                float3 a = RestCar[tri.x], b = RestCar[tri.y], c = RestCar[tri.z];
                float3 rest = math.cross(b - a, c - a);
                float restArea = math.length(rest);
                if (restArea < 1e-8f) continue;
                float3 now = math.cross(b + db - a - da, c + dc - a - da);
                float area = math.length(now);
                float ratio = area / restArea;
                bool flipped = area > 1e-10f && math.dot(now / area, rest / restArea) < -0.2f;
                if (ratio > 1.8f || ratio < 0.25f || flipped)
                {
                    TearFlags[i] = 1;
                    NewTorn.Add(t);
                }
            }
        }
    }
}
