using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Glass and lamp breakage. The test car's glass (the renderers whose material ends in "(clear)", set by the builder's
/// ClearGlass) is sorted into panes at build step 300, before the deformation clones the meshes: each connected piece of
/// glass is a windscreen (ahead of the driver's eye, facing forward), a rear window, a side window or a roof; a mesh that
/// holds several panes (or glass and paint in one mesh) has each pane cut out into a node 'Glass - KIND' of its own.
/// Build step 500 sets up the breakage:
/// - The windscreen is laminated: it cracks but stays. A hit within 0.8 m of it with sev above 5, or a front crush of
///   more than 0.3 m (then at the lower passenger corner), lays a crack decal on it: the glass triangles within R
///   (0.35 to 0.6 m) copied 1.5 mm outwards, with UVs projected on the tangent plane at the hit (R maps to 0.5) and the
///   procedural mask of <see cref="TestDriveCrackTexture"/> on a lit (URP Simple Lit) transparent material, so the cracks
///   follow the glass, catch the street lamps and do not glow. At most 3 per car. The crush crack sits where a ray from
///   the driver's eye, right and a little down, meets the windscreen, so it shows above the dashboard.
/// - Side and rear windows are tempered: a hit within 0.6 m with sev above 7 hides the pane and throws 120 glass cubes
///   (40 on the headset) of 6 to 12 mm as mesh particles that fall and bounce on the road (world collision on desktop,
///   one road plane on the headset; 1.2 s on the headset, 1.2 to 3 s on desktop so a scatter stays a moment). A side
///   window's reach runs 0.45 m down into its door and 0.15 m out to the door skin, where the glass sits.
/// - Lamps: within 0.45 m of a lamp centre (<see cref="TestDriveLampState.Centres"/>, estimated when unknown), sev above
///   3.5 breaks the lamp (it stays dark, with a dark crack decal on its lens); 2 to 3.5 makes it flicker for 0.8 s.
/// sev = dv * clamp01(1 - d / 0.9), d the distance from the impact point to the pane's box or the lamp centre.
/// The test car with a crash lattice replaces these dv rules with its structure (after each solving step): the windscreen
/// cracks when an A-pillar shears by more than 0.4 % or the pillar top moves in by 2 cm (the crack starts at the more
/// strained side); a tempered pane shatters when its frame (A, B or C pillar, door beam, roof rail) strains past 1 %
/// (yield); a lamp whose cell's volume ratio (the Jacobian determinant at its centre) falls below 0.85 breaks (a head lamp
/// also gets a hole in its lens, 0.12 to 0.2 m, and throws 20 to 40 polycarbonate shards, 15 on the headset), and one
/// between 0.85 and 0.95 flickers.
/// Traffic and parked cars get the lamp rules only (<see cref="ForTraffic"/>, called by the traffic crash response).
/// The crash bus listener only records the hit (and sets the lamp state); the decals and particles follow a frame later,
/// once the deformation of that hit is in the meshes. Repair removes the decals, puts the windows back and clears the
/// lamp state.
/// </summary>
[DisallowMultipleComponent]
public sealed class TestDriveCarGlass : MonoBehaviour
{
    public enum PaneKind { Windscreen, Rear, SideLeft, SideRight, Roof, Other }

    private const float Falloff = 0.9f;
    private const float CrackSeverity = 5f, CrackReach = 0.8f, CrackCrush = 0.3f;
    private const float ShatterSeverity = 7f, ShatterReach = 0.6f;
    private const float LampBreak = 3.5f, LampFlicker = 2f, LampReach = 0.45f, LampDecalRadius = 0.2f;
    private const int MaxCracks = 3, QuestShards = 40, DesktopShards = 120;
    private const float DecalOffset = 0.0015f;
    private const string CrackMaterialPath = "TestDrive/Damage/CrackDecal", ShardMaterialPath = "TestDrive/Damage/GlassShard";
    private static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");
    private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
    private static readonly string[] LampWords = { "head", "tail", "lamp", "light", "lens", "indicator", "reflector", "led", "brake" };

    public sealed class Pane
    {
        public PaneKind kind;
        public MeshRenderer renderer;
        public MeshFilter filter;
        public Bounds box;          // car space at rest
        public Vector3 normal;      // car space, outward
        public float area;
        public bool shattered, cut;
    }

    private sealed class Decal
    {
        public GameObject go;
        public Mesh mesh;
        public MeshRenderer renderer;
        public bool used;
    }

    private struct PendingHit
    {
        public Vector3 point;       // car space
        public Vector3 direction;   // car space, into the car
        public float dv;
        public int frame;
        public bool corner;         // the crush crack at the lower passenger corner
        public bool structural;     // from the crash lattice: crack at point, or shatter pane
        public int pane;            // structural shatter: the pane's index, else -1
        public float sev;
    }

    private static Material crackMaterial, lampCrackMaterial;
    private static readonly List<Vector3> vertexBuffer = new List<Vector3>(4096);
    private static readonly List<Vector3> normalBuffer = new List<Vector3>(4096);
    private static readonly List<int> triangleBuffer = new List<int>(8192);
    private static readonly List<Vector3> outPositions = new List<Vector3>(4096);
    private static readonly List<Vector3> outNormals = new List<Vector3>(4096);
    private static readonly List<Vector2> outUvs = new List<Vector2>(4096);
    private static readonly List<int> outTriangles = new List<int>(4096);

    private readonly List<Pane> panes = new List<Pane>();
    private readonly List<Decal> decals = new List<Decal>();
    private readonly PendingHit[] pending = new PendingHit[16];
    private int pendingCount;
    private readonly List<MeshFilter>[] lampSources = new List<MeshFilter>[4];
    private TestDriveVehicle vehicle;
    private TestDriveDeform deform;
    private TestDriveLampState lamps;
    private TestDriveCrashAudio crashAudio;
    private ParticleSystem shards;
    private bool traffic, ready, cornerCracked;
    private int cracks;
    private Vector3 eye;
    private Bounds carBox;

    public IReadOnlyList<Pane> Panes => panes;

    /// <summary>The car-space box of the panes of a kind at rest: 'windscreen', 'rear', 'sideleft', 'sideright' or
    /// 'roof'. False when the car has no such pane.</summary>
    public bool TryGetPane(string name, out Bounds carSpace)
    {
        carSpace = new Bounds();
        if (string.IsNullOrEmpty(name)) return false;
        PaneKind kind;
        const System.StringComparison any = System.StringComparison.OrdinalIgnoreCase;
        if (string.Equals(name, "windscreen", any) || string.Equals(name, "windshield", any)) kind = PaneKind.Windscreen;
        else if (string.Equals(name, "rear", any)) kind = PaneKind.Rear;
        else if (string.Equals(name, "sideleft", any)) kind = PaneKind.SideLeft;
        else if (string.Equals(name, "sideright", any)) kind = PaneKind.SideRight;
        else if (string.Equals(name, "roof", any)) kind = PaneKind.Roof;
        else return false;
        bool found = false;
        for (int i = 0; i < panes.Count; i++)
        {
            if (panes[i].kind != kind) continue;
            if (!found) { carSpace = panes[i].box; found = true; }
            else carSpace.Encapsulate(panes[i].box);
        }
        return found;
    }
    public int Cracks => cracks;
    public int ShatteredPanes { get; private set; }
    public int ShardsEmitted { get; private set; }
    public int LampsBroken { get; private set; }
    public static bool Quest => QualitySettings.GetQualityLevel() <= 1 || Application.platform == RuntimePlatform.Android;

    // ------------------------------------------------------------------ registration

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        crackMaterial = lampCrackMaterial = null;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Register()
    {
        TestDriveCarBuilder.AddBuildStep("P8 glass panes", 300, PaneStep);
        TestDriveCarBuilder.AddBuildStep("P8 glass", 500, BuildStep);
    }

    private static void PaneStep(TestDriveCarBuildInfo info)
    {
        if (info.Root == null || info.Vehicle == null) return;
        TestDriveCarGlass glass = info.Root.GetComponent<TestDriveCarGlass>();
        if (glass == null) glass = info.Root.gameObject.AddComponent<TestDriveCarGlass>();
        glass.SplitPanes(info);
    }

    private static void BuildStep(TestDriveCarBuildInfo info)
    {
        if (info.Root == null || info.Vehicle == null) return;
        TestDriveCarGlass glass = info.Root.GetComponent<TestDriveCarGlass>();
        if (glass == null)
        {
            glass = info.Root.gameObject.AddComponent<TestDriveCarGlass>();
            glass.SplitPanes(info);
        }
        glass.SetupTestCar(info);
    }

    /// <summary>The lamp breakage of a traffic or parked car, set up on its first hit.</summary>
    public static TestDriveCarGlass ForTraffic(Transform car)
    {
        if (car == null) return null;
        TestDriveCarGlass glass = car.GetComponent<TestDriveCarGlass>();
        if (glass != null) return glass;
        glass = car.gameObject.AddComponent<TestDriveCarGlass>();
        glass.traffic = true;
        // The traffic crash response passes its hits on; the bus listener added by OnEnable is not wanted.
        TestDriveCrashBus.Impact -= glass.OnImpact;
        glass.lamps = TestDriveLampState.Of(car);
        glass.carBox = LocalBox(car);
        glass.ready = true;
        return glass;
    }

    private static Bounds LocalBox(Transform car)
    {
        return TestDriveTraffic.LocalBox(car, out Bounds box) ? box : new Bounds(new Vector3(0f, 0.7f, 0f), new Vector3(1.8f, 1.4f, 4.4f));
    }

    // ------------------------------------------------------------------ panes (build step 300)

    private void SplitPanes(TestDriveCarBuildInfo info)
    {
        if (panes.Count > 0) return;
        Transform root = info.Root;
        vehicle = info.Vehicle;
        eye = vehicle.EyeAnchor != null ? root.InverseTransformPoint(vehicle.EyeAnchor.position) : new Vector3(-0.35f, 1.1f, 0f);
        Vector3 cabin = new Vector3(0f, eye.y - 0.1f, eye.z - 0.4f);
        Matrix4x4 rootFromWorld = root.worldToLocalMatrix;
        int cutPanes = 0;
        foreach (MeshRenderer renderer in root.GetComponentsInChildren<MeshRenderer>(true))
        {
            if (!renderer.enabled || Skipped(renderer.transform, root)) continue;
            Material[] materials = renderer.sharedMaterials;
            MeshFilter filter = renderer.GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null || !filter.sharedMesh.isReadable) continue;
            Mesh mesh = filter.sharedMesh;
            var glassSub = new bool[mesh.subMeshCount];
            int glassCount = 0;
            for (int s = 0; s < mesh.subMeshCount && s < materials.Length; s++)
                if (materials[s] != null && materials[s].name.EndsWith("(clear)")) { glassSub[s] = true; glassCount++; }
            if (glassCount == 0) continue;
            Matrix4x4 toCar = rootFromWorld * renderer.transform.localToWorldMatrix;
            TestDriveMeshCut.IslandMap map = TestDriveMeshCut.Islands(mesh, toCar);
            int islandCount = map.bounds.Count;
            var normal = new Vector3[islandCount];
            var centroid = new Vector3[islandCount];
            var area = new float[islandCount];
            var box = new Bounds[islandCount];
            var has = new bool[islandCount];
            var axis = new float[islandCount * 6];
            Vector3[] v = mesh.vertices;
            for (int i = 0; i < v.Length; i++) v[i] = toCar.MultiplyPoint3x4(v[i]);
            bool flip = toCar.determinant < 0f;
            bool allGlass = true;
            for (int s = 0; s < mesh.subMeshCount; s++)
            {
                int[] tris = map.selection.triangles[s];
                if (!glassSub[s]) { if (tris.Length > 0) allGlass = false; continue; }
                int[] owner = map.island[s];
                for (int t = 0, k = 0; t + 2 < tris.Length; t += 3, k++)
                {
                    int id = owner[k];
                    Vector3 a = v[tris[t]], b = v[tris[t + 1]], c = v[tris[t + 2]];
                    Vector3 n = Vector3.Cross(b - a, c - a);
                    if (flip) n = -n;
                    float twice = n.magnitude;
                    // The axis of the faces' normals, whichever way each face points (glass is often modelled with
                    // both faces, whose normals would cancel in a plain sum): sum of area * n n^T.
                    if (twice > 1e-12f)
                    {
                        Vector3 u = n / twice;
                        int o = id * 6;
                        axis[o] += twice * u.x * u.x; axis[o + 1] += twice * u.x * u.y; axis[o + 2] += twice * u.x * u.z;
                        axis[o + 3] += twice * u.y * u.y; axis[o + 4] += twice * u.y * u.z; axis[o + 5] += twice * u.z * u.z;
                    }
                    normal[id] += n;
                    centroid[id] += (a + b + c) / 3f * twice;
                    area[id] += twice * 0.5f;
                    if (!has[id]) { box[id] = new Bounds(a, Vector3.zero); has[id] = true; }
                    box[id].Encapsulate(a);
                    box[id].Encapsulate(b);
                    box[id].Encapsulate(c);
                }
            }
            // Panes: islands of one kind whose boxes touch (an inner and an outer skin) are one pane.
            var groups = new List<List<int>>();
            var kinds = new List<PaneKind>();
            var groupBoxes = new List<Bounds>();
            var groupNormals = new List<Vector3>();
            var groupAreas = new List<float>();
            for (int id = 0; id < islandCount; id++)
            {
                if (!has[id] || area[id] < 1e-5f) continue;
                Vector3 c = centroid[id] / (2f * area[id]);
                Vector3 n = MainAxis(axis, id * 6, normal[id]);
                if (Vector3.Dot(n, c - cabin) < 0f) n = -n;
                PaneKind kind = Classify(n, c, eye);
                Bounds b = box[id];
                int into = -1;
                for (int g = 0; g < groups.Count && into < 0; g++)
                {
                    if (kinds[g] != kind) continue;
                    Bounds gb = groupBoxes[g];
                    gb.Expand(0.06f);
                    if (gb.Intersects(b) && (area[id] < 0.01f || Overlap(gb, b) > 0.5f)) into = g;
                }
                if (into < 0)
                {
                    groups.Add(new List<int> { id });
                    kinds.Add(kind);
                    groupBoxes.Add(b);
                    groupNormals.Add(n * area[id]);
                    groupAreas.Add(area[id]);
                }
                else
                {
                    groups[into].Add(id);
                    Bounds gb = groupBoxes[into];
                    gb.Encapsulate(b);
                    groupBoxes[into] = gb;
                    groupNormals[into] += n * area[id];
                    groupAreas[into] += area[id];
                }
            }
            if (groups.Count == 0) continue;
            if (groups.Count == 1 && allGlass)
            {
                panes.Add(new Pane
                {
                    kind = kinds[0], renderer = renderer, filter = filter, box = groupBoxes[0],
                    normal = groupNormals[0].normalized, area = groupAreas[0]
                });
                continue;
            }
            // Cut each pane out into a node of its own beside the mesh.
            Transform parent = renderer.transform.parent != null ? renderer.transform.parent : root;
            var all = new HashSet<int>();
            for (int g = 0; g < groups.Count; g++)
            {
                var set = new HashSet<int>(groups[g]);
                if (PickGlass(map, set, glassSub) == 0) continue;
                foreach (int id in set) all.Add(id);
                Vector3 origin = groupBoxes[g].center;
                Mesh paneMesh = TestDriveMeshCut.Extract(mesh, toCar, map.selection, origin, mesh.name + " " + kinds[g]);
                var go = new GameObject("Glass - " + kinds[g]) { layer = renderer.gameObject.layer };
                Transform t = go.transform;
                t.SetParent(root, false);
                t.localPosition = origin;
                t.SetParent(parent, true);
                go.AddComponent<MeshFilter>().sharedMesh = paneMesh;
                MeshRenderer copy = go.AddComponent<MeshRenderer>();
                copy.sharedMaterials = materials;
                copy.shadowCastingMode = renderer.shadowCastingMode;
                copy.receiveShadows = renderer.receiveShadows;
                copy.lightProbeUsage = renderer.lightProbeUsage;
                copy.reflectionProbeUsage = renderer.reflectionProbeUsage;
                panes.Add(new Pane
                {
                    kind = kinds[g], renderer = copy, filter = go.GetComponent<MeshFilter>(), box = groupBoxes[g],
                    normal = groupNormals[g].normalized, area = groupAreas[g], cut = true
                });
                cutPanes++;
            }
            if (all.Count > 0 && PickGlass(map, all, glassSub) > 0)
                filter.sharedMesh = TestDriveMeshCut.Remainder(mesh, map.selection, mesh.name + " Without Glass");
        }
        string car = vehicle.Profile != null ? vehicle.Profile.DisplayName : root.name;
        var sb = new System.Text.StringBuilder();
        foreach (Pane p in panes)
            sb.Append(sb.Length > 0 ? ", " : "").Append(p.kind).Append(' ').Append(p.renderer.name).Append(" (").Append(p.area.ToString("0.00"))
              .Append(" m2, n ").Append(p.normal.x.ToString("0.00")).Append('/').Append(p.normal.y.ToString("0.00")).Append('/').Append(p.normal.z.ToString("0.00"))
              .Append(p.cut ? ", cut" : "").Append(')');
        Debug.Log("[Test Drive] Glass of " + car + ": " + panes.Count + " panes (" + cutPanes + " cut out): " + sb);
    }

    /// <summary>The largest eigenvector of a symmetric 3x3 matrix (xx, xy, xz, yy, yz, zz at <paramref name="o"/>), by
    /// power iteration from a start near <paramref name="hint"/>.</summary>
    private static Vector3 MainAxis(float[] m, int o, Vector3 hint)
    {
        float a = m[o], b = m[o + 1], c = m[o + 2], e = m[o + 3], f = m[o + 4], g = m[o + 5];
        Vector3 v = hint.sqrMagnitude > 1e-12f ? hint.normalized : new Vector3(0.3f, 0.8f, 0.5f);
        v = (v + new Vector3(0.11f, 0.13f, 0.17f)).normalized;
        for (int k = 0; k < 48; k++)
        {
            Vector3 n = new Vector3(a * v.x + b * v.y + c * v.z, b * v.x + e * v.y + f * v.z, c * v.x + f * v.y + g * v.z);
            float len = n.magnitude;
            if (len < 1e-12f) return Vector3.up;
            v = n / len;
        }
        return v;
    }

    private static float Overlap(Bounds a, Bounds b)
    {
        Vector3 lo = Vector3.Max(a.min, b.min), hi = Vector3.Min(a.max, b.max);
        Vector3 d = Vector3.Max(Vector3.zero, hi - lo);
        float vb = Mathf.Max(1e-6f, (b.size.x + 0.01f) * (b.size.y + 0.01f) * (b.size.z + 0.01f));
        return (d.x + 0.01f) * (d.y + 0.01f) * (d.z + 0.01f) / vb;
    }

    /// <summary>Picks the triangles of the given islands, in the glass sub-meshes only.</summary>
    private static int PickGlass(TestDriveMeshCut.IslandMap map, HashSet<int> islands, bool[] glassSub)
    {
        map.Pick(islands);
        int count = 0;
        for (int s = 0; s < map.selection.picked.Length; s++)
        {
            bool[] picked = map.selection.picked[s];
            for (int i = 0; i < picked.Length; i++)
            {
                if (picked[i] && (s >= glassSub.Length || !glassSub[s])) picked[i] = false;
                if (picked[i]) count++;
            }
        }
        map.selection.count = count;
        return count;
    }

    private static PaneKind Classify(Vector3 n, Vector3 c, Vector3 eye)
    {
        if (Mathf.Abs(n.x) > 0.55f) return c.x < 0f ? PaneKind.SideLeft : PaneKind.SideRight;
        if (c.z > eye.z + 0.2f && n.z > 0.2f) return PaneKind.Windscreen;
        if (c.z < eye.z - 0.5f && n.z < -0.2f) return PaneKind.Rear;
        if (n.y > 0.75f) return PaneKind.Roof;
        return PaneKind.Other;
    }

    private static bool Skipped(Transform t, Transform root)
    {
        for (Transform p = t; p != null && p != root; p = p.parent)
        {
            string n = p.name;
            if (n.EndsWith(" Wheel Steer") || n.EndsWith(" Wheel Spin") || n == "Steering Wheel Pivot" || n.StartsWith("Crack Decal") ||
                n == "Glass Shards") return true;
        }
        return TestDriveWheelRig.IsWheelPart(t, root);
    }

    // ------------------------------------------------------------------ setup (build step 500)

    private void SetupTestCar(TestDriveCarBuildInfo info)
    {
        vehicle = info.Vehicle;
        lamps = TestDriveLampState.Of(info.Root);
        crashAudio = TestDriveCrashAudio.Of(info.Root);
        carBox = info.Body;
        EnsureMaterials();
        // Lamp lenses near each slot, for the dark crack decal.
        for (int slot = 0; slot < 4; slot++) lampSources[slot] = LampRenderers(slot);
        shards = MakeShards(info);
        if (vehicle != null) vehicle.Repairing += OnRepairing;
        AttachLattice();
        ready = true;
        int windscreens = 0, sides = 0;
        foreach (Pane p in panes)
        {
            if (p.kind == PaneKind.Windscreen) windscreens++;
            else if (p.kind == PaneKind.SideLeft || p.kind == PaneKind.SideRight || p.kind == PaneKind.Rear) sides++;
        }
        var sb = new System.Text.StringBuilder();
        for (int slot = 0; slot < 4; slot++)
        {
            Vector3 c = LampCentre(slot);
            sb.Append(slot > 0 ? ", " : "").Append(slot).Append(" (").Append(c.x.ToString("0.00")).Append(", ").Append(c.y.ToString("0.00")).Append(", ")
              .Append(c.z.ToString("0.00")).Append(") ").Append(lampSources[slot] != null ? lampSources[slot].Count : 0).Append(" lens meshes");
        }
        Debug.Log("[Test Drive] Glass breakage of " + (vehicle.Profile != null ? vehicle.Profile.DisplayName : name) + ": " + windscreens +
                  " windscreen panes, " + sides + " tempered panes, crack mask " + TestDriveCrackTexture.Mask.width + " px, lamps " + sb);
    }

    private static void EnsureMaterials()
    {
        if (crackMaterial != null) return;
        Material asset = Resources.Load<Material>(CrackMaterialPath);
        if (asset == null)
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Simple Lit");
            if (shader == null) return;
            asset = new Material(shader);
            Debug.LogWarning("[Test Drive] " + CrackMaterialPath + ".mat is missing; the crack decals use a plain Simple Lit material.");
        }
        // Runtime copies: the asset itself is never written (the mask is made at run time).
        crackMaterial = new Material(asset) { name = "Test Drive Crack Decal" };
        crackMaterial.SetTexture(BaseMapId, TestDriveCrackTexture.Mask);
        lampCrackMaterial = new Material(crackMaterial) { name = "Test Drive Lamp Crack Decal" };
        lampCrackMaterial.SetColor(BaseColorId, new Color(0.2f, 0.2f, 0.2f, 1f));
    }

    private ParticleSystem MakeShards(TestDriveCarBuildInfo info)
    {
        bool quest = Quest;
        var go = new GameObject("Glass Shards");
        go.transform.SetParent(info.Root, false);
        ParticleSystem ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        ParticleSystem.MainModule main = ps.main;
        main.playOnAwake = false;
        main.loop = true;
        main.duration = 5f;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.startLifetime = quest ? new ParticleSystem.MinMaxCurve(1.2f) : new ParticleSystem.MinMaxCurve(1.2f, 3f);
        main.startSpeed = 0f;
        main.startSize = new ParticleSystem.MinMaxCurve(0.006f, 0.012f);
        main.startRotation3D = true;
        main.startRotationX = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
        main.startRotationY = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
        main.startRotationZ = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
        main.startColor = new Color(0.82f, 0.9f, 0.97f, 0.9f);
        main.gravityModifier = 1f;
        main.maxParticles = (quest ? QuestShards : DesktopShards) * 3;
        main.scalingMode = ParticleSystemScalingMode.Hierarchy;
        ParticleSystem.EmissionModule emission = ps.emission;
        emission.enabled = false;
        ParticleSystem.ShapeModule shape = ps.shape;
        shape.enabled = false;
        ParticleSystem.RotationOverLifetimeModule spin = ps.rotationOverLifetime;
        spin.enabled = true;
        spin.separateAxes = true;
        spin.x = new ParticleSystem.MinMaxCurve(-12f, 12f);
        spin.y = new ParticleSystem.MinMaxCurve(-12f, 12f);
        spin.z = new ParticleSystem.MinMaxCurve(-12f, 12f);
        ParticleSystem.CollisionModule collision = ps.collision;
        collision.enabled = true;
        collision.bounce = new ParticleSystem.MinMaxCurve(0.15f, 0.35f);
        collision.dampen = new ParticleSystem.MinMaxCurve(0.4f, 0.7f);
        collision.lifetimeLoss = 0f;
        collision.radiusScale = 0.5f;
        if (quest)
        {
            // One road plane under the car: no world queries on the headset.
            collision.type = ParticleSystemCollisionType.Planes;
            var plane = new GameObject("Glass Road Plane").transform;
            plane.SetParent(info.Root, false);
            plane.localPosition = new Vector3(0f, 0.01f, 0f);
            collision.SetPlane(0, plane);
        }
        else
        {
            collision.type = ParticleSystemCollisionType.World;
            collision.mode = ParticleSystemCollisionMode.Collision3D;
            collision.quality = ParticleSystemCollisionQuality.Medium;
            collision.collidesWith = Physics.DefaultRaycastLayers & ~(1 << TestDriveCarParts.WheelLayer);
            collision.enableDynamicColliders = false;
        }
        ParticleSystemRenderer renderer = go.GetComponent<ParticleSystemRenderer>();
        renderer.renderMode = ParticleSystemRenderMode.Mesh;
        renderer.mesh = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
        Material shard = Resources.Load<Material>(ShardMaterialPath);
        if (shard == null)
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Particles/Simple Lit");
            if (shader != null) shard = new Material(shader) { name = "Test Drive Glass Shard (fallback)" };
        }
        renderer.sharedMaterial = shard;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        renderer.alignment = ParticleSystemRenderSpace.Local;
        return ps;
    }

    // ------------------------------------------------------------------ hits

    private void OnEnable()
    {
        if (!traffic) TestDriveCrashBus.Impact += OnImpact;
    }

    private void OnDisable()
    {
        TestDriveCrashBus.Impact -= OnImpact;
    }

    private void OnDestroy()
    {
        if (lattice != null && steppedHandler != null) lattice.Stepped -= steppedHandler;
        if (vehicle != null) vehicle.Repairing -= OnRepairing;
        foreach (Decal d in decals)
            if (d.mesh != null) Destroy(d.mesh);
    }

    private void OnImpact(TestDriveCrashEvent e)
    {
        if (e.Car != transform || e.Scrape) return;
        Hit(e);
    }

    /// <summary>One hit on this car (from the crash bus, or from the traffic crash response for a traffic car):
    /// lamp state at once, the rest a frame later. No allocation.</summary>
    public void Hit(TestDriveCrashEvent e)
    {
        if (!ready || e.DeltaV < LampFlicker) return;
        // The test car's glass and lamps follow its crash lattice (OnLatticeStepped).
        if (Structural) return;
        Vector3 point = transform.InverseTransformPoint(e.Point);
        Vector3 direction = transform.InverseTransformDirection(e.Direction);
        LampHit(point, e.DeltaV, false);
        if (pendingCount < pending.Length)
            pending[pendingCount++] = new PendingHit { point = point, direction = direction, dv = e.DeltaV, frame = Time.frameCount };
    }

    private static float Severity(float dv, float distance) => dv * Mathf.Clamp01(1f - distance / Falloff);

    private void LampHit(Vector3 point, float dv, bool decalNow)
    {
        if (lamps == null) return;
        float now = Time.time;
        for (int slot = 0; slot < 4; slot++)
        {
            float d = Vector3.Distance(point, LampCentre(slot));
            if (d > LampReach) continue;
            float sev = Severity(dv, d);
            if (sev > LampBreak)
            {
                if (!lamps.Broken[slot])
                {
                    lamps.Broken[slot] = true;
                    LampsBroken++;
                    brokenPending |= 1 << slot;
                }
            }
            else if (sev > LampFlicker && !lamps.Broken[slot]) lamps.FlickerUntil[slot] = now + 0.8f;
        }
    }

    private int brokenPending;

    /// <summary>A lamp's centre in car space: the lights code's, or the usual place on a car of this size.</summary>
    public Vector3 LampCentre(int slot)
    {
        Vector3 c = lamps != null ? lamps.Centres[slot] : Vector3.zero;
        if (c != Vector3.zero) return c;
        float halfWidth = vehicle != null ? vehicle.HalfWidth : carBox.extents.x;
        float halfLength = vehicle != null ? vehicle.HalfLength : carBox.extents.z;
        float centreZ = vehicle != null ? 0f : carBox.center.z;
        bool left = slot == TestDriveLampState.FrontLeft || slot == TestDriveLampState.RearLeft;
        bool front = slot < 2;
        return new Vector3((left ? -0.7f : 0.7f) * halfWidth, 0.7f, centreZ + (front ? 1f : -1f) * (halfLength - 0.2f));
    }

    private float lastShardEmit;

    private void Update()
    {
        if (!ready || traffic) return;
        if (shards != null && shards.isPlaying && Time.time - lastShardEmit > 4f && shards.particleCount == 0) shards.Stop(true, ParticleSystemStopBehavior.StopEmitting);
        if (deform == null) deform = GetComponent<TestDriveDeform>();
        if (!Structural && deform != null && !cornerCracked && deform.CrushFront > CrackCrush)
        {
            cornerCracked = true;
            if (pendingCount < pending.Length)
                pending[pendingCount++] = new PendingHit { corner = true, dv = 6f, frame = Time.frameCount };
        }
    }

    private void LateUpdate()
    {
        if (!ready) return;
        if (brokenPending != 0)
        {
            int broken = brokenPending;
            brokenPending = 0;
            for (int slot = 0; slot < 4; slot++)
                if ((broken & (1 << slot)) != 0) LampDecal(slot);
        }
        if (pendingCount == 0) return;
        int frame = Time.frameCount;
        int kept = 0;
        for (int i = 0; i < pendingCount; i++)
        {
            PendingHit h = pending[i];
            // A frame after the hit, once its dent is in the meshes.
            if (h.frame >= frame) { pending[kept++] = h; continue; }
            if (h.structural)
            {
                if (h.pane >= 0 && h.pane < panes.Count) { if (!panes[h.pane].shattered) Shatter(panes[h.pane], h, h.sev); }
                else Crack(h.point, Mathf.Lerp(0.35f, 0.6f, Mathf.Clamp01((h.sev - CrackSeverity) / 7f)), h.sev);
            }
            else if (h.corner) CornerCrack();
            else Apply(h);
        }
        pendingCount = kept;
    }

    private void Apply(PendingHit h)
    {
        if (traffic) return;
        Pane bestCrack = null;
        float crackSev = 0f;
        for (int i = 0; i < panes.Count; i++)
        {
            Pane p = panes[i];
            if (p.renderer == null || p.shattered) continue;
            Bounds reach = p.box;
            // A side window runs on down inside its door (about 0.45 m below the belt line), behind the door skin: a
            // blow to the door's upper half reaches it.
            if (p.kind == PaneKind.SideLeft)
                reach.SetMinMax(new Vector3(reach.min.x - 0.15f, reach.min.y - 0.45f, reach.min.z), reach.max);
            else if (p.kind == PaneKind.SideRight)
                reach.SetMinMax(new Vector3(reach.min.x, reach.min.y - 0.45f, reach.min.z), new Vector3(reach.max.x + 0.15f, reach.max.y, reach.max.z));
            float d = Mathf.Sqrt(reach.SqrDistance(h.point));
            float sev = Severity(h.dv, d);
            if (p.kind == PaneKind.Windscreen)
            {
                if (d <= CrackReach && sev > CrackSeverity && sev > crackSev) { crackSev = sev; bestCrack = p; }
            }
            else if (p.kind == PaneKind.SideLeft || p.kind == PaneKind.SideRight || p.kind == PaneKind.Rear)
            {
                if (d <= ShatterReach && sev > ShatterSeverity) Shatter(p, h, sev);
            }
        }
        if (bestCrack != null) Crack(h.point, Mathf.Lerp(0.35f, 0.6f, Mathf.Clamp01((crackSev - CrackSeverity) / 7f)), crackSev);
    }

    /// <summary>The crush crack: at the lower passenger corner of the windscreen.</summary>
    private void CornerCrack()
    {
        Bounds all = new Bounds();
        bool found = false;
        foreach (Pane p in panes)
            if (p.kind == PaneKind.Windscreen && p.renderer != null) { if (!found) { all = p.box; found = true; } else all.Encapsulate(p.box); }
        if (!found) return;
        // The driver sits on the left (x < 0): the passenger corner is on the right, low on the glass as the driver
        // sees it (a ray from the eye, right and a little down, onto the windscreen), so it shows above the dashboard.
        float side = eye.x <= 0f ? 1f : -1f;
        Vector3 target = new Vector3(all.center.x + side * all.extents.x * 0.5f, all.min.y + all.size.y * 0.4f, all.max.z);
        Matrix4x4 rootFromWorld = transform.worldToLocalMatrix;
        var ray = new Ray(eye, new Vector3(side * 0.62f, -0.12f, 1f).normalized);
        float best = float.PositiveInfinity;
        Vector3 hitNormal = Vector3.forward;
        foreach (Pane p in panes)
        {
            if (p.kind != PaneKind.Windscreen || p.filter == null || p.filter.sharedMesh == null) continue;
            TestDriveMeshCut.Raycast(p.filter.sharedMesh, rootFromWorld * p.filter.transform.localToWorldMatrix, ray, 0.05f, ref best, ref hitNormal);
        }
        if (best < 3f) target = ray.origin + ray.direction * best;
        Crack(target, 0.4f, 7f);
    }

    // ------------------------------------------------------------------ cracks

    private void Crack(Vector3 target, float radius, float sev)
    {
        if (cracks >= MaxCracks || crackMaterial == null) return;
        // The nearest point of the windscreen's surface to the target.
        Pane best = null;
        Vector3 centre = Vector3.zero, n = Vector3.forward;
        float bestDistance = float.PositiveInfinity;
        Matrix4x4 rootFromWorld = transform.worldToLocalMatrix;
        foreach (Pane p in panes)
        {
            if (p.kind != PaneKind.Windscreen || p.renderer == null || p.filter == null || p.filter.sharedMesh == null || !p.filter.sharedMesh.isReadable) continue;
            Mesh mesh = p.filter.sharedMesh;
            Matrix4x4 toCar = rootFromWorld * p.filter.transform.localToWorldMatrix;
            mesh.GetVertices(vertexBuffer);
            for (int s = 0; s < mesh.subMeshCount; s++)
            {
                if (mesh.GetTopology(s) != MeshTopology.Triangles) continue;
                mesh.GetTriangles(triangleBuffer, s);
                for (int t = 0; t + 2 < triangleBuffer.Count; t += 3)
                {
                    Vector3 a = toCar.MultiplyPoint3x4(vertexBuffer[triangleBuffer[t]]);
                    Vector3 b = toCar.MultiplyPoint3x4(vertexBuffer[triangleBuffer[t + 1]]);
                    Vector3 c = toCar.MultiplyPoint3x4(vertexBuffer[triangleBuffer[t + 2]]);
                    Vector3 q = ClosestOnTriangle(target, a, b, c);
                    float d = (q - target).sqrMagnitude;
                    if (d < bestDistance)
                    {
                        bestDistance = d;
                        best = p;
                        centre = q;
                        Vector3 fn = Vector3.Cross(b - a, c - a);
                        n = fn.sqrMagnitude > 1e-12f ? fn.normalized : p.normal;
                    }
                }
            }
        }
        if (best == null) return;
        if (Vector3.Dot(n, best.normal) < 0f) n = -n;
        var sources = new List<MeshFilter>();
        foreach (Pane p in panes)
            if (p.kind == PaneKind.Windscreen && p.filter != null) sources.Add(p.filter);
        Decal decal = TakeDecal("Crack Decal - Windscreen", best.filter.transform, crackMaterial);
        if (!BuildDecal(decal, sources, centre, n, radius, best.filter.transform, -2f))
        {
            decal.used = false;
            decal.go.SetActive(false);
            return;
        }
        cracks++;
        if (crashAudio == null) crashAudio = TestDriveCrashAudio.Of(transform);
        if (crashAudio != null) crashAudio.PlayGlass(false, Mathf.Clamp01(sev / 12f));
    }

    private void LampDecal(int slot)
    {
        if (lampCrackMaterial == null) EnsureMaterials();
        if (lampCrackMaterial == null) return;
        if (lampSources[slot] == null) lampSources[slot] = LampRenderers(slot);
        List<MeshFilter> sources = lampSources[slot];
        if (sources == null || sources.Count == 0) return;
        Vector3 c = LampCentre(slot);
        Vector3 outward = slot < 2 ? Vector3.forward : Vector3.back;
        Transform parent = sources[0].transform;
        Decal decal = TakeDecal("Crack Decal - Lamp " + slot, parent, lampCrackMaterial);
        if (!BuildDecal(decal, sources, c, outward, LampDecalRadius, parent, 0.25f))
        {
            decal.used = false;
            decal.go.SetActive(false);
        }
    }

    /// <summary>The meshes round a lamp slot: lamp-named renderers (or materials) within reach of its centre, else any
    /// readable mesh there.</summary>
    private List<MeshFilter> LampRenderers(int slot)
    {
        Vector3 c = LampCentre(slot);
        var named = new List<MeshFilter>();
        var any = new List<MeshFilter>();
        Matrix4x4 rootFromWorld = transform.worldToLocalMatrix;
        foreach (MeshRenderer r in GetComponentsInChildren<MeshRenderer>(true))
        {
            if (!r.enabled || Skipped(r.transform, transform) || r.name.StartsWith("Glass - ")) continue;
            MeshFilter f = r.GetComponent<MeshFilter>();
            if (f == null || f.sharedMesh == null || !f.sharedMesh.isReadable) continue;
            if (r.transform.name == "Night Glow" || (r.transform.parent != null && r.transform.parent.name == "Night Glow")) continue;
            Bounds b = TestDriveWheelRig.CarBox(rootFromWorld * r.transform.localToWorldMatrix, f.sharedMesh.bounds);
            if (b.SqrDistance(c) > 0.25f * 0.25f) continue;
            if (b.size.magnitude > 6f) { any.Add(f); continue; }
            bool lamp = HasAny(r.name, LampWords);
            if (!lamp)
                foreach (Material m in r.sharedMaterials)
                    if (m != null && HasAny(m.name, LampWords)) { lamp = true; break; }
            if (lamp) named.Add(f);
            else any.Add(f);
        }
        return named.Count > 0 ? named : any;
    }

    private static bool HasAny(string text, string[] words)
    {
        for (int i = 0; i < words.Length; i++)
            if (text.IndexOf(words[i], System.StringComparison.OrdinalIgnoreCase) >= 0) return true;
        return false;
    }

    private Decal TakeDecal(string label, Transform parent, Material material)
    {
        Decal decal = null;
        foreach (Decal d in decals)
            if (!d.used && d.go != null) { decal = d; break; }
        if (decal == null)
        {
            var go = new GameObject(label);
            decal = new Decal { go = go, mesh = new Mesh { name = "Test Drive Crack Decal" } };
            decal.mesh.MarkDynamic();
            go.AddComponent<MeshFilter>().sharedMesh = decal.mesh;
            decal.renderer = go.AddComponent<MeshRenderer>();
            decal.renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            decal.renderer.receiveShadows = false;
            decal.renderer.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.BlendProbes;
            decal.renderer.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.BlendProbes;
            decals.Add(decal);
        }
        decal.go.name = label;
        decal.go.transform.SetParent(parent, false);
        decal.go.transform.localPosition = Vector3.zero;
        decal.go.transform.localRotation = Quaternion.identity;
        decal.go.transform.localScale = Vector3.one;
        decal.go.layer = parent.gameObject.layer;
        decal.renderer.sharedMaterial = material;
        decal.used = true;
        decal.go.SetActive(true);
        return decal;
    }

    /// <summary>
    /// Copies the triangles of <paramref name="sources"/> within <paramref name="radius"/> of <paramref name="centre"/>
    /// (car space) into the decal, 1.5 mm out along their normals, with UVs projected on the plane through the centre
    /// across <paramref name="normal"/> (the radius maps to 0.5, at a random turn). Triangles facing away from the normal
    /// by more than <paramref name="minFacing"/> are left out. The decal's vertices are in <paramref name="parent"/>'s space.
    /// </summary>
    private bool BuildDecal(Decal decal, List<MeshFilter> sources, Vector3 centre, Vector3 normal, float radius, Transform parent, float minFacing)
    {
        outPositions.Clear();
        outNormals.Clear();
        outUvs.Clear();
        outTriangles.Clear();
        normal = normal.sqrMagnitude > 1e-8f ? normal.normalized : Vector3.forward;
        Vector3 t1 = Vector3.Cross(normal, Mathf.Abs(normal.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
        t1 = Quaternion.AngleAxis(Random.Range(0f, 360f), normal) * t1;
        Vector3 t2 = Vector3.Cross(normal, t1);
        Matrix4x4 rootFromWorld = transform.worldToLocalMatrix;
        Matrix4x4 parentFromCar = parent.worldToLocalMatrix * transform.localToWorldMatrix;
        float r2 = radius * radius;
        foreach (MeshFilter f in sources)
        {
            if (f == null || f.sharedMesh == null || !f.sharedMesh.isReadable) continue;
            Renderer fr = f.GetComponent<Renderer>();
            if (fr != null && !fr.enabled) continue;
            Mesh mesh = f.sharedMesh;
            Matrix4x4 toCar = rootFromWorld * f.transform.localToWorldMatrix;
            Matrix4x4 normalToCar = toCar.inverse.transpose;
            mesh.GetVertices(vertexBuffer);
            mesh.GetNormals(normalBuffer);
            bool hasNormals = normalBuffer.Count == vertexBuffer.Count;
            bool flip = toCar.determinant < 0f;
            for (int s = 0; s < mesh.subMeshCount; s++)
            {
                if (mesh.GetTopology(s) != MeshTopology.Triangles) continue;
                mesh.GetTriangles(triangleBuffer, s);
                for (int t = 0; t + 2 < triangleBuffer.Count; t += 3)
                {
                    int ia = triangleBuffer[t], ib = triangleBuffer[t + (flip ? 2 : 1)], ic = triangleBuffer[t + (flip ? 1 : 2)];
                    Vector3 a = toCar.MultiplyPoint3x4(vertexBuffer[ia]);
                    Vector3 b = toCar.MultiplyPoint3x4(vertexBuffer[ib]);
                    Vector3 c = toCar.MultiplyPoint3x4(vertexBuffer[ic]);
                    if ((a - centre).sqrMagnitude > r2 && (b - centre).sqrMagnitude > r2 && (c - centre).sqrMagnitude > r2 &&
                        (ClosestOnTriangle(centre, a, b, c) - centre).sqrMagnitude > r2) continue;
                    Vector3 fn = Vector3.Cross(b - a, c - a);
                    if (fn.sqrMagnitude < 1e-14f) continue;
                    fn.Normalize();
                    bool reversed = Vector3.Dot(fn, normal) < 0f;
                    Vector3 face = reversed ? -fn : fn;
                    if (Vector3.Dot(face, normal) < minFacing) continue;
                    if (outPositions.Count + 3 > 60000) break;
                    int start = outPositions.Count;
                    for (int k = 0; k < 3; k++)
                    {
                        int index = k == 0 ? ia : k == 1 ? ib : ic;
                        Vector3 p = k == 0 ? a : k == 1 ? b : c;
                        Vector3 vn = hasNormals ? normalToCar.MultiplyVector(normalBuffer[index]).normalized : face;
                        if (Vector3.Dot(vn, face) < 0f) vn = -vn;
                        Vector3 moved = p + face * DecalOffset;
                        Vector3 rel = p - centre;
                        outPositions.Add(parentFromCar.MultiplyPoint3x4(moved));
                        outNormals.Add(parentFromCar.MultiplyVector(vn).normalized);
                        outUvs.Add(new Vector2(0.5f + Vector3.Dot(rel, t1) / (2f * radius), 0.5f + Vector3.Dot(rel, t2) / (2f * radius)));
                    }
                    // Wound to face out.
                    outTriangles.Add(start);
                    outTriangles.Add(reversed ? start + 2 : start + 1);
                    outTriangles.Add(reversed ? start + 1 : start + 2);
                }
            }
        }
        if (outTriangles.Count == 0) return false;
        Mesh m = decal.mesh;
        m.Clear();
        m.indexFormat = outPositions.Count > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
        m.SetVertices(outPositions);
        m.SetNormals(outNormals);
        m.SetUVs(0, outUvs);
        m.SetTriangles(outTriangles, 0, true);
        return true;
    }

    private static Vector3 ClosestOnTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 ab = b - a, ac = c - a, ap = p - a;
        float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0f && d2 <= 0f) return a;
        Vector3 bp = p - b;
        float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0f && d4 <= d3) return b;
        float vc = d1 * d4 - d3 * d2;
        if (vc <= 0f && d1 >= 0f && d3 <= 0f) return a + ab * (d1 / (d1 - d3));
        Vector3 cp = p - c;
        float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0f && d5 <= d6) return c;
        float vb = d5 * d2 - d1 * d6;
        if (vb <= 0f && d2 >= 0f && d6 <= 0f) return a + ac * (d2 / (d2 - d6));
        float va = d3 * d6 - d5 * d4;
        if (va <= 0f && d4 - d3 >= 0f && d5 - d6 >= 0f) return b + (c - b) * ((d4 - d3) / (d4 - d3 + (d5 - d6)));
        float denom = 1f / (va + vb + vc);
        return a + ab * (vb * denom) + ac * (vc * denom);
    }

    // ------------------------------------------------------------------ tempered glass

    private void Shatter(Pane p, PendingHit h, float sev)
    {
        p.shattered = true;
        ShatteredPanes++;
        int count = Quest ? QuestShards : DesktopShards;
        if (shards != null && p.filter != null && p.filter.sharedMesh != null && p.filter.sharedMesh.isReadable)
        {
            Mesh mesh = p.filter.sharedMesh;
            Matrix4x4 toWorld = p.filter.transform.localToWorldMatrix;
            mesh.GetVertices(vertexBuffer);
            triangleBuffer.Clear();
            for (int s = 0; s < mesh.subMeshCount; s++)
            {
                if (mesh.GetTopology(s) != MeshTopology.Triangles || mesh.GetIndexCount(s) == 0) continue;
                mesh.GetTriangles(outTriangles, s);
                triangleBuffer.AddRange(outTriangles);
            }
            outTriangles.Clear();
            int triangles = triangleBuffer.Count / 3;
            if (triangles > 0)
            {
                Vector3 outward = transform.TransformDirection(p.normal);
                Vector3 into = transform.TransformDirection(h.direction).normalized;
                Rigidbody body = vehicle != null ? vehicle.Body : null;
                // Emitted particles only move while the system plays (its own emission is off).
                if (!shards.isPlaying) shards.Play(false);
                var emit = new ParticleSystem.EmitParams { applyShapeToPosition = false };
                for (int i = 0; i < count; i++)
                {
                    int t = Random.Range(0, triangles) * 3;
                    float u = Random.value, v = Random.value;
                    if (u + v > 1f) { u = 1f - u; v = 1f - v; }
                    Vector3 a = vertexBuffer[triangleBuffer[t]], b = vertexBuffer[triangleBuffer[t + 1]], c = vertexBuffer[triangleBuffer[t + 2]];
                    Vector3 at = toWorld.MultiplyPoint3x4(a + (b - a) * u + (c - a) * v);
                    Vector3 carVelocity = body != null ? body.GetPointVelocity(at) : Vector3.zero;
                    // Half fall out onto the road, half are pushed in by whatever broke the window.
                    Vector3 push = (i & 1) == 0 ? outward * Random.Range(0.4f, 2.2f) : into * Random.Range(0.3f, 1.6f);
                    emit.position = at;
                    emit.velocity = carVelocity * 0.85f + push + Random.insideUnitSphere * 0.7f + Vector3.up * Random.Range(0f, 0.8f);
                    shards.Emit(emit, 1);
                }
                ShardsEmitted += count;
                lastShardEmit = Time.time;
            }
        }
        if (p.renderer != null) p.renderer.enabled = false;
        if (crashAudio == null) crashAudio = TestDriveCrashAudio.Of(transform);
        if (crashAudio != null) crashAudio.PlayGlass(true, Mathf.Clamp01(sev / 12f));
    }

    // ------------------------------------------------------------------ repair

    private void OnRepairing(TestDriveVehicle v) => RepairAll();

    /// <summary>Decals gone, windows back, lamps whole.</summary>
    public void RepairAll()
    {
        foreach (Decal d in decals)
        {
            d.used = false;
            if (d.go != null) d.go.SetActive(false);
        }
        foreach (Pane p in panes)
        {
            p.shattered = false;
            if (p.renderer != null) p.renderer.enabled = true;
        }
        if (shards != null) shards.Clear(true);
        if (lamps != null) lamps.Clear();
        cracks = 0;
        cornerCracked = false;
        structuralCrack = false;
        pendingCount = 0;
        brokenPending = 0;
    }

    // ------------------------------------------------------------------ the crash lattice (test car)

    private TestDriveLattice lattice;
    private System.Action<TestDriveLattice> steppedHandler;
    private bool structuralCrack;
    /// <summary>Strain thresholds: a laminated windscreen cracks when its A-pillar frame shears by 0.4 %, the pillar top or
    /// the firewall under the cowl moves in by 2 cm, or the nose is crushed by 0.3 m; a tempered pane shatters when its
    /// frame strains by 3 % (the brief's 1 % is reached by the lattice's door beams in a 25 km/h frontal already).</summary>
    private const float WindscreenShear = 0.004f, WindscreenIntrusion = 0.02f, WindscreenCrush = 0.3f, TemperedStrain = 0.03f;
    private const float LampBrokenDet = 0.85f, LampFlickerDet = 0.95f;
    private const int QuestLampShards = 15;

    /// <summary>The test car with a built crash lattice: the structure decides, not the hit's dv.</summary>
    private bool Structural => !traffic && lattice != null && lattice.Ready;

    private void AttachLattice()
    {
        if (traffic) return;
        lattice = TestDriveLattice.Of(transform);
        if (lattice == null) return;
        if (steppedHandler == null) steppedHandler = OnLatticeStepped;
        lattice.Stepped -= steppedHandler;
        lattice.Stepped += steppedHandler;
    }

    /// <summary>After each lattice step: the windscreen's frame, the tempered panes' frames and the lamps' cells.
    /// No allocation.</summary>
    private void OnLatticeStepped(TestDriveLattice l)
    {
        // Only a solving lattice (a crash) breaks glass; it does not while it eases back after a repair.
        if (!ready || l == null || !l.Ready || !l.Active) return;
        // Windscreen: A-pillar shear or the pillar top pushed in.
        if (!structuralCrack)
        {
            float left = l.Strain(TestDriveMember.APillar, 0), right = l.Strain(TestDriveMember.APillar, 1);
            float shear = Mathf.Max(left, right);
            float intrusion = Mathf.Max(l.Intrusion("APillarTop"), l.Intrusion("Firewall"));
            float nose = Mathf.Max(l.Crush(TestDriveRegion.NoseLeft), l.Crush(TestDriveRegion.NoseRight));
            if ((shear > WindscreenShear || intrusion > WindscreenIntrusion || nose > WindscreenCrush) && TryGetPane("windscreen", out Bounds ws))
            {
                // the crack starts at the most strained corner of the frame
                float x = left >= right ? ws.min.x + Mathf.Min(0.15f, ws.extents.x * 0.4f) : ws.max.x - Mathf.Min(0.15f, ws.extents.x * 0.4f);
                float sev = 6f + Mathf.Clamp01(Mathf.Max(Mathf.Max(shear / 0.02f, intrusion / 0.08f), nose / 0.8f)) * 6f;
                structuralCrack = Queue(new PendingHit
                {
                    structural = true, pane = -1, point = new Vector3(x, ws.center.y - ws.extents.y * 0.3f, ws.center.z), sev = sev, direction = Vector3.back
                });
            }
        }
        // Tempered side and rear panes: their frame strained past yield.
        float cabinZ = vehicle != null && vehicle.CabinBox != null ? vehicle.CabinBox.center.z : 0f;
        for (int i = 0; i < panes.Count; i++)
        {
            Pane p = panes[i];
            if (p.shattered || p.renderer == null || !p.renderer.enabled) continue;
            float strain;
            if (p.kind == PaneKind.Rear)
                strain = Mathf.Max(l.Strain(TestDriveMember.CPillar, 0), l.Strain(TestDriveMember.CPillar, 1));
            else if (p.kind == PaneKind.SideLeft || p.kind == PaneKind.SideRight)
            {
                int side = p.kind == PaneKind.SideLeft ? 0 : 1;
                bool frontPane = p.box.center.z > cabinZ;
                strain = Mathf.Max(l.Strain(TestDriveMember.BPillar, side), l.Strain(TestDriveMember.RoofRail, side));
                strain = Mathf.Max(strain, frontPane
                    ? Mathf.Max(l.Strain(TestDriveMember.DoorBeam, side), l.Strain(TestDriveMember.APillar, side))
                    : Mathf.Max(l.Strain(TestDriveMember.DoorBeam, 2 + side), l.Strain(TestDriveMember.CPillar, side)));
            }
            else continue;
            if (strain <= TemperedStrain) continue;
            // queued once; Shatter follows a frame later, once the dent is in the meshes
            if (QueuedPane(i)) continue;
            Queue(new PendingHit
            {
                structural = true, pane = i, point = p.box.center, direction = -p.normal, sev = 7f + Mathf.Clamp01(strain / 0.05f) * 5f
            });
        }
        // Lamps: the cell's volume change at each lamp centre.
        if (lamps == null) return;
        float now = Time.time;
        for (int slot = 0; slot < 4; slot++)
        {
            if (lamps.Broken[slot]) continue;
            Unity.Mathematics.float3x3 f = l.Gradient(LampCentre(slot));
            float det = Unity.Mathematics.math.determinant(f);
            if (!float.IsFinite(det)) continue;
            if (det < LampBrokenDet)
            {
                lamps.Broken[slot] = true;
                LampsBroken++;
                brokenPending |= 1 << slot;
                if (slot < 2) LampHole(slot, Mathf.Lerp(0.12f, 0.2f, Mathf.Clamp01((LampBrokenDet - det) / 0.25f)));
            }
            else if (det < LampFlickerDet) lamps.FlickerUntil[slot] = Mathf.Max(lamps.FlickerUntil[slot], now + 0.8f);
        }
    }

    private bool Queue(PendingHit h)
    {
        if (pendingCount >= pending.Length) return false;
        h.frame = Time.frameCount;
        pending[pendingCount++] = h;
        return true;
    }

    private bool QueuedPane(int pane)
    {
        for (int i = 0; i < pendingCount; i++)
            if (pending[i].structural && pending[i].pane == pane) return true;
        return false;
    }

    /// <summary>A broken head lamp gets a hole in its lens (the triangles round the centre collapse, so the reflector
    /// behind shows) and throws 20 to 40 polycarbonate shards (15 on the headset).</summary>
    private void LampHole(int slot, float radius)
    {
        Vector3 centre = LampCentre(slot);
        if (deform == null) deform = GetComponent<TestDriveDeform>();
        if (lampSources[slot] == null) lampSources[slot] = LampRenderers(slot);
        List<MeshFilter> lenses = lampSources[slot];
        if (deform != null && lenses != null)
            for (int i = 0; i < lenses.Count; i++)
            {
                if (lenses[i] == null) continue;
                MeshRenderer r = lenses[i].GetComponent<MeshRenderer>();
                if (r != null) deform.CollapseTriangles(r, centre, radius);
            }
        if (shards == null) return;
        int count = Quest ? QuestLampShards : Random.Range(20, 41);
        if (!shards.isPlaying) shards.Play(false);
        Rigidbody body = vehicle != null ? vehicle.Body : null;
        Vector3 at = transform.TransformPoint(centre);
        Vector3 carVelocity = body != null ? body.GetPointVelocity(at) : Vector3.zero;
        Vector3 outward = transform.TransformDirection(slot < 2 ? Vector3.forward : Vector3.back);
        var emit = new ParticleSystem.EmitParams { applyShapeToPosition = false };
        for (int i = 0; i < count; i++)
        {
            emit.position = at + Random.insideUnitSphere * radius * 0.5f;
            emit.velocity = carVelocity * 0.85f + outward * Random.Range(0.3f, 1.8f) + Random.insideUnitSphere * 0.8f + Vector3.up * Random.Range(0f, 0.8f);
            shards.Emit(emit, 1);
        }
        ShardsEmitted += count;
        lastShardEmit = Time.time;
    }

    /// <summary>A short status line for logs.</summary>
    public string Status()
    {
        int liveShards = shards != null ? shards.particleCount : 0;
        string lampText = lamps == null ? "none" :
            (lamps.Broken[0] ? "FL broken " : "") + (lamps.Broken[1] ? "FR broken " : "") + (lamps.Broken[2] ? "RL broken " : "") +
            (lamps.Broken[3] ? "RR broken " : "") + (lamps.Hazard ? "hazard" : "");
        return cracks + " cracks, " + ShatteredPanes + " panes shattered, " + ShardsEmitted + " shards emitted (" + liveShards + " alive), lamps: " +
               (lampText.Length > 0 ? lampText.Trim() : "whole");
    }
}
