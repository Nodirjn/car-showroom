using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

/// <summary>
/// The Concept's own internals in the test drive. Three build steps on the hero car's copy:
///   280 'P7 bay tags': the Car Explorer metadata (CarPartInfo: system, id, kind, fine detail, material) copied from the
///       showroom original by relative path (the copy's own components are stripped), the original left untouched;
///   290 'P7 bay fascia': the lower nose cut out of BodyHood, BodyPanelsColor2, BodyHoodUnder and the nose part of
///       BodyHoodInterior01 into 'Part - Front Fascia', registered with the parts as the front bumper and marked tearable;
///   350 'P7 bay': the front bay groups (radiator pack, power pack, the two front corners, subframe with rack and
///       anti-roll bar, firewall units) merged per group and material into darkened copies, hidden until a crash opens
///       the nose in their zone (FL, FC, FR); the structural members (radiator core, front tie bar, cross-car beam, rear
///       crash structure) embedded in the lattice so they fold.
/// Every group is a rigid follower of the crash lattice (the power pack of its engine group), moved on lattice steps;
/// the corners' knuckles follow the road wheels, their arms, coilovers and tie rods turn about their inner ends toward
/// the knuckle. Repair hides everything again and puts it back at rest.
/// </summary>
[DisallowMultipleComponent]
public sealed class TestDriveCarBay : MonoBehaviour
{
    public const int ZoneFL = 0, ZoneFC = 1, ZoneFR = 2, ZoneRear = 3;
    private const string Log = "[Test Drive] ";
    private const float CullDistance = 8f;

    /// <summary>Car Explorer metadata of a copied node.</summary>
    public struct Tag
    {
        public string Id, System, Material;
        public CarNodeKind Kind;
        public bool FineDetail;
    }

    // ------------------------------------------------------------------ registration

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        darkCache.Clear();
        classMaterial.Clear();
        live.Clear();
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Register()
    {
        TestDriveCarBuilder.AddBuildStep("P7 bay tags", 280, TagStep);
        TestDriveCarBuilder.AddBuildStep("P7 bay fascia", 290, FasciaStep);
        TestDriveCarBuilder.AddBuildStep("P7 bay", 350, BayStep);
    }

    private static readonly List<TestDriveCarBay> live = new List<TestDriveCarBay>();

    public static TestDriveCarBay Of(Transform car) => car != null && car.TryGetComponent(out TestDriveCarBay b) ? b : null;

    public static bool QuestNow => QualitySettings.GetQualityLevel() <= 1 || Application.platform == RuntimePlatform.Android;

    // ------------------------------------------------------------------ state

    private Transform root, model;
    private TestDriveVehicle vehicle;
    private string carName = string.Empty;
    private readonly Dictionary<Transform, Tag> tags = new Dictionary<Transform, Tag>();
    public int TagCount => tags.Count;
    public int FasciaTriangles { get; private set; }
    public Transform FasciaNode { get; private set; }
    private readonly List<Renderer> fasciaRenderers = new List<Renderer>();

    private enum Follow : byte { Body, Engine, Wheel, Link, Embedded }

    private sealed class Group
    {
        public string Name;
        public Follow Mode;
        public Transform Node;
        public readonly List<MeshRenderer> Renderers = new List<MeshRenderer>();
        public readonly List<Mesh> Meshes = new List<Mesh>();
        public int Triangles;
        public Bounds RestBounds;
        public Vector3 Centre;          // car-space pivot (rest)
        public byte Zones;              // bit per zone
        public bool Revealed, Visible;
        // lattice binding
        public bool Bound;
        public TestDriveLatticeCoord Coord;
        public float3 RestEval;
        public quaternion RestRotInv;
        // wheel and link followers
        public int Wheel = -1;           // 0 FL, 1 FR (car's own left = -X)
        public Vector3 A, B;             // link: inner end (on the body) and outer end (on the knuckle), car space at rest
        public Group Knuckle;
        public TestDriveLatticeCoord CoordA;
        public float3 RestEvalA;
        public bool BoundA;
        // current pose in car space
        public Vector3 Position;
        public Quaternion Rotation = Quaternion.identity;
    }

    private readonly List<Group> groups = new List<Group>();
    private Group radiatorPack, powerPack, chassis;
    private MeshRenderer placeholderEngine;
    private bool placeholderWasEnabled;
    private byte zones;
    private TestDriveLattice lattice;
    private TestDriveDeform deform;
    private TestDriveCarParts parts;
    private TestDriveLampState lamps;
    private TestDriveCrashFx crashFx;
    private Action<TestDriveLattice> steppedHandler;
    private Action<Renderer, Vector3, int> tornHandler;
    private Action<TestDriveVehicle> repairHandler;
    private bool bound, wasActive;
    private float nextPoll;
    private int lastVersion = -1;
    private bool quest;
    private float halfLength = 2.2f;
    private float frontZ;
    private readonly List<Material> ownMaterials = new List<Material>();
    private readonly Transform[] steerNodes = new Transform[2];
    private readonly Vector3[] steerRestPos = new Vector3[2];
    private readonly Quaternion[] steerRestRot = new Quaternion[2];
    private float buildMs;
    private int drawsShown, trianglesShown;
    private string lastReason = string.Empty;

    /// <summary>Zones opened so far (bit 0 FL, 1 FC, 2 FR, 3 rear).</summary>
    public byte RevealedZones => zones;
    public int DrawsShown => drawsShown;
    public int TrianglesShown => trianglesShown;

    /// <summary>The radiator pack's current car-space centre (rest when there is none), for the steam and the coolant.</summary>
    /// <summary>The radiator pack's centre now (it is embedded): its lattice displacement, pushed back at least as far as
    /// the lattice's Radiator anchor (the Radiator Module centre).</summary>
    public Vector3 RadiatorPosition
    {
        get
        {
            if (radiatorPack == null) return Vector3.zero;
            Vector3 rest = radiatorPack.RestBounds.center, p = DisplacedRest(rest);
            if (lattice != null && lattice.Ready) p.z = Mathf.Min(p.z, rest.z - Mathf.Max(0f, lattice.Intrusion("Radiator")));
            return p;
        }
    }
    public bool HasRadiator => radiatorPack != null;
    /// <summary>The power pack's current car-space centre, for the oil.</summary>
    public Vector3 EnginePosition => powerPack != null ? powerPack.Position : Vector3.zero;
    public bool HasEngine => powerPack != null;

    public float PowerSetback => powerPack != null ? powerPack.Centre.z - powerPack.Position.z : 0f;
    public float PowerPitchDeg
    {
        get
        {
            if (powerPack == null) return 0f;
            Vector3 f = powerPack.Rotation * Vector3.forward;
            return Mathf.Atan2(f.y, Mathf.Sqrt(f.x * f.x + f.z * f.z)) * Mathf.Rad2Deg;
        }
    }
    public float RadiatorPush => radiatorPack != null ? radiatorPack.RestBounds.center.z - RadiatorPosition.z : 0f;

    /// <summary>A rest car-space point moved by the lattice (its displacement), or the point itself without one.</summary>
    public Vector3 DisplacedRest(Vector3 p)
    {
        if (lattice == null || !lattice.Ready || !lattice.Locate(p, 0, out TestDriveLatticeCoord c)) return p;
        float3 r = (float3)p + lattice.Evaluate(c) - EvaluateRest(lattice, c);
        return math.all(math.isfinite(r)) ? (Vector3)r : p;
    }

    /// <summary>The most a group's front face (left, middle, right) has been pushed back by the lattice, m.</summary>
    private float FrontPush(Bounds b, bool middleOnly)
    {
        float push = 0f;
        for (int k = middleOnly ? 1 : 0; k < (middleOnly ? 2 : 3); k++)
        {
            float x = k == 0 ? b.min.x + 0.05f : k == 1 ? b.center.x : b.max.x - 0.05f;
            Vector3 p = new Vector3(x, b.center.y, b.max.z);
            push = Mathf.Max(push, p.z - DisplacedRest(p).z);
        }
        return push;
    }

    // ------------------------------------------------------------------ helpers

    private static bool IsConcept(TestDriveCarBuildInfo info)
    {
        if (info.Root == null || info.Model == null || info.Vehicle == null) return false;
        if (info.Vehicle.Profile != null && info.Vehicle.Profile.Key != "Concept") return false;
        return info.Model.Find("Internals") != null || info.Model.Find("V6_Engine_Prototype(Clone)") != null;
    }

    private static string F(float v) => v.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture);
    private static string F2(float v) => v.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Car-space bounds of a mesh under a transform (the mesh's own bounds, so disabled renderers work).</summary>
    public static Bounds CarBounds(Matrix4x4 toCar, Bounds local)
    {
        Vector3 c = toCar.MultiplyPoint3x4(local.center);
        Vector3 e = local.extents;
        Vector3 ax = toCar.MultiplyVector(new Vector3(e.x, 0f, 0f)), ay = toCar.MultiplyVector(new Vector3(0f, e.y, 0f)),
                az = toCar.MultiplyVector(new Vector3(0f, 0f, e.z));
        Vector3 ext = new Vector3(Mathf.Abs(ax.x) + Mathf.Abs(ay.x) + Mathf.Abs(az.x), Mathf.Abs(ax.y) + Mathf.Abs(ay.y) + Mathf.Abs(az.y),
            Mathf.Abs(ax.z) + Mathf.Abs(ay.z) + Mathf.Abs(az.z));
        return new Bounds(c, ext * 2f);
    }

    // ------------------------------------------------------------------ darkened palette (shared with the crash kits)

    private static readonly Dictionary<Material, Material> darkCache = new Dictionary<Material, Material>();
    private static readonly Dictionary<int, Material> classMaterial = new Dictionary<int, Material>();
    private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor"), ColorId = Shader.PropertyToID("_Color"),
        SmoothnessId = Shader.PropertyToID("_Smoothness"), GlossinessId = Shader.PropertyToID("_Glossiness"),
        EmissionColorId = Shader.PropertyToID("_EmissionColor");

    /// <summary>The bay's material for a source material: one darkened copy (albedo x0.6, smoothness x0.6) per class
    /// (dark, metal) so a group draws in two or three batches, and one per coloured accent (springs, calipers).</summary>
    public static Material BayMaterial(Material source)
    {
        if (source == null) return null;
        if (darkCache.TryGetValue(source, out Material m) && m != null) return m;
        int cls = Classify(source);
        if (cls < 2 && classMaterial.TryGetValue(cls, out Material shared) && shared != null)
        {
            darkCache[source] = shared;
            return shared;
        }
        Material dark = Darken(source);
        if (cls < 2) classMaterial[cls] = dark;
        darkCache[source] = dark;
        return dark;
    }

    /// <summary>A darkened copy of a material (albedo x0.6, smoothness x0.6, no emission).</summary>
    public static Material Darken(Material source)
    {
        var dark = new Material(source) { name = source.name + " (bay)" };
        if (dark.HasProperty(BaseColorId))
        {
            Color c = dark.GetColor(BaseColorId);
            dark.SetColor(BaseColorId, new Color(c.r * 0.6f, c.g * 0.6f, c.b * 0.6f, c.a));
        }
        if (dark.HasProperty(ColorId))
        {
            Color c = dark.GetColor(ColorId);
            dark.SetColor(ColorId, new Color(c.r * 0.6f, c.g * 0.6f, c.b * 0.6f, c.a));
        }
        if (dark.HasProperty(SmoothnessId)) dark.SetFloat(SmoothnessId, dark.GetFloat(SmoothnessId) * 0.6f);
        if (dark.HasProperty(GlossinessId)) dark.SetFloat(GlossinessId, dark.GetFloat(GlossinessId) * 0.6f);
        if (dark.HasProperty(EmissionColorId)) dark.SetColor(EmissionColorId, Color.black);
        dark.DisableKeyword("_EMISSION");
        dark.enableInstancing = true;
        return dark;
    }

    /// <summary>0 dark (black paint, rubber, cast iron, black plastic), 1 metal and grey, 2 a coloured accent.</summary>
    private static int Classify(Material m)
    {
        string n = m.name.ToLowerInvariant();
        if (n.Contains("yellow") || n.Contains("red") || n.Contains("orange") || n.Contains("blue") || n.Contains("green") ||
            n.Contains("translucent") || n.Contains("brass") || n.Contains("copper")) return 2;
        if (n.Contains("black") || n.Contains("rubber") || n.Contains("iron") || n.Contains("dark")) return 0;
        Color c = m.HasProperty(BaseColorId) ? m.GetColor(BaseColorId) : m.HasProperty(ColorId) ? m.GetColor(ColorId) : Color.grey;
        float lum = 0.2126f * c.r + 0.7152f * c.g + 0.0722f * c.b;
        float sat = Mathf.Max(c.r, Mathf.Max(c.g, c.b)) - Mathf.Min(c.r, Mathf.Min(c.g, c.b));
        if (sat > 0.35f && lum > 0.1f) return 2;
        return lum < 0.16f ? 0 : 1;
    }

    // ------------------------------------------------------------------ merging (shared with the crash kits)

    /// <summary>Gathers mesh pieces per material and combines them into one mesh per material under a node.</summary>
    public sealed class Merger
    {
        private readonly Dictionary<Material, List<CombineInstance>> byMaterial = new Dictionary<Material, List<CombineInstance>>();
        private readonly Dictionary<Material, int> vertices = new Dictionary<Material, int>();
        private readonly List<Material> order = new List<Material>();
        public int Triangles { get; private set; }
        public bool Empty => order.Count == 0;

        /// <summary>One sub-mesh of a mesh, placed by a matrix into the target node's space.</summary>
        public void Add(Mesh mesh, int subMesh, Matrix4x4 toNode, Material material)
        {
            if (mesh == null || material == null || subMesh >= mesh.subMeshCount) return;
            if (mesh.GetTopology(subMesh) != MeshTopology.Triangles) return;
            if (!byMaterial.TryGetValue(material, out List<CombineInstance> list))
            {
                list = new List<CombineInstance>();
                byMaterial[material] = list;
                vertices[material] = 0;
                order.Add(material);
            }
            list.Add(new CombineInstance { mesh = mesh, subMeshIndex = subMesh, transform = toNode });
            vertices[material] += mesh.vertexCount;
            Triangles += (int)(mesh.GetIndexCount(subMesh) / 3);
        }

        /// <summary>Every sub-mesh of a renderer, through <see cref="BayMaterial"/> unless <paramref name="keepMaterials"/>.</summary>
        public void Add(MeshRenderer renderer, Mesh mesh, Matrix4x4 toNode, bool keepMaterials)
        {
            if (renderer == null || mesh == null) return;
            Material[] mats = renderer.sharedMaterials;
            for (int s = 0; s < mesh.subMeshCount; s++)
            {
                Material src = mats.Length > 0 ? mats[Mathf.Min(s, mats.Length - 1)] : null;
                if (src == null) continue;
                Add(mesh, s, toNode, keepMaterials ? src : BayMaterial(src));
            }
        }

        /// <summary>Builds one child per material under <paramref name="node"/>; renderers disabled.</summary>
        public void Build(Transform node, string name, bool shadows, List<MeshRenderer> renderers, List<Mesh> meshes)
        {
            for (int i = 0; i < order.Count; i++)
            {
                Material mat = order[i];
                List<CombineInstance> list = byMaterial[mat];
                var mesh = new Mesh { name = name + " " + i };
                if (vertices[mat] > 65000) mesh.indexFormat = IndexFormat.UInt32;
                mesh.CombineMeshes(list.ToArray(), true, true, false);
                mesh.RecalculateBounds();
                var go = new GameObject(name + " " + i);
                go.transform.SetParent(node, false);
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                MeshRenderer r = go.AddComponent<MeshRenderer>();
                r.sharedMaterial = mat;
                r.shadowCastingMode = shadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
                r.receiveShadows = true;
                r.lightProbeUsage = LightProbeUsage.BlendProbes;
                r.reflectionProbeUsage = ReflectionProbeUsage.BlendProbes;
                r.allowOcclusionWhenDynamic = true;
                r.enabled = false;
                renderers?.Add(r);
                meshes?.Add(mesh);
            }
        }
    }

    // ------------------------------------------------------------------ I1: tags (step 280)

    private static void TagStep(TestDriveCarBuildInfo info)
    {
        if (!IsConcept(info)) return;
        float t0 = Time.realtimeSinceStartup;
        TestDriveCarBay bay = info.Root.GetComponent<TestDriveCarBay>();
        if (bay == null) bay = info.Root.gameObject.AddComponent<TestDriveCarBay>();
        bay.root = info.Root;
        bay.model = info.Model;
        bay.vehicle = info.Vehicle;
        bay.carName = info.Vehicle.Profile != null ? info.Vehicle.Profile.DisplayName : info.Root.name;
        Transform original = FindOriginal(info.Root);
        int n = original != null ? bay.CopyTags(original, info.Model) : 0;
        bay.original = original;
        bay.originalPrint = Fingerprint(original);
        Debug.Log(Log + bay.carName + ": bay tags: " + n + " tagged nodes copied from the showroom original '" +
                  (original != null ? original.name : "none") + "' in " + F2((Time.realtimeSinceStartup - t0) * 1000f) + " ms");
    }

    /// <summary>The showroom's hero car (not the test-drive copies, which live under the TestDriveManager).</summary>
    public static Transform FindOriginal(Transform exclude)
    {
        Transform manager = TestDriveManager.Instance != null ? TestDriveManager.Instance.transform : null;
        GameObject hero = GameObject.Find("CarConcept");
        if (hero != null && Usable(hero.transform, manager, exclude)) return hero.transform;
        CarPartInfo[] all = Object.FindObjectsByType<CarPartInfo>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        for (int i = 0; i < all.Length; i++)
        {
            Transform t = all[i].transform;
            if (manager != null && t.IsChildOf(manager)) continue;
            if (exclude != null && t.IsChildOf(exclude)) continue;
            for (Transform p = t; p != null; p = p.parent)
                if (p.Find("Internals") != null && Usable(p, manager, exclude)) return p;
        }
        return null;
    }

    private static bool Usable(Transform t, Transform manager, Transform exclude)
    {
        if (manager != null && t.IsChildOf(manager)) return false;
        if (exclude != null && t.IsChildOf(exclude)) return false;
        return t.Find("Internals") != null;
    }

    private Transform original;
    private double originalPrint;

    /// <summary>A sum over the showroom original's transforms and renderer switches, to prove it is left as it was.</summary>
    private static double Fingerprint(Transform t)
    {
        if (t == null) return 0;
        double sum = 0;
        int i = 0;
        foreach (Transform c in t.GetComponentsInChildren<Transform>(true))
        {
            i++;
            Vector3 p = c.localPosition;
            Quaternion q = c.localRotation;
            Vector3 k = c.localScale;
            sum += i * (p.x + 2.0 * p.y + 3.0 * p.z + 5.0 * q.x + 7.0 * q.y + 11.0 * q.z + 13.0 * q.w + k.x + k.y + k.z) + (c.gameObject.activeSelf ? i : 0);
        }
        foreach (Renderer r in t.GetComponentsInChildren<Renderer>(true)) sum += r.enabled ? 0.5 : 0.25;
        return sum;
    }

    private int CopyTags(Transform original, Transform copy)
    {
        int n = 0;
        for (int i = 0; i < TestDriveCarBuilder.InternalRoots.Length; i++)
        {
            string rootName = TestDriveCarBuilder.InternalRoots[i];
            Transform o = original.Find(rootName), c = copy.Find(rootName);
            if (o != null && c != null) n += Walk(o, c);
        }
        return n;
    }

    private int Walk(Transform o, Transform c)
    {
        int n = 0;
        if (o.TryGetComponent(out CarPartInfo info))
        {
            tags[c] = new Tag { Id = info.id ?? string.Empty, System = info.system ?? string.Empty, Material = info.material ?? string.Empty, Kind = info.kind, FineDetail = info.fineDetail };
            n++;
        }
        int count = o.childCount;
        bool same = count == c.childCount;
        for (int i = 0; i < count; i++)
        {
            Transform oc = o.GetChild(i);
            Transform cc = i < c.childCount ? c.GetChild(i) : null;
            // an exact copy keeps the child order: names are compared only when the counts differ
            if (cc == null || (!same && cc.name != oc.name))
            {
                cc = null;
                for (int k = 0; k < c.childCount; k++)
                    if (c.GetChild(k).name == oc.name) { cc = c.GetChild(k); break; }
            }
            if (cc != null) n += Walk(oc, cc);
        }
        return n;
    }

    /// <summary>The id of the nearest tagged node at or above <paramref name="t"/>, and whether any of them is fine detail.</summary>
    public bool TryTag(Transform t, out string id, out bool fine)
    {
        id = null;
        fine = false;
        for (Transform p = t; p != null && p != model; p = p.parent)
        {
            if (!tags.TryGetValue(p, out Tag tag)) continue;
            if (id == null && !string.IsNullOrEmpty(tag.Id)) id = tag.Id;
            if (tag.FineDetail) fine = true;
            if (id != null && tag.Kind != CarNodeKind.Part) break;
        }
        return id != null;
    }

    public bool TryGetTag(Transform t, out Tag tag) => tags.TryGetValue(t, out tag);

    // ------------------------------------------------------------------ I4: nose fascia (step 290)

    private static readonly string[] FasciaSources = { "BodyHood", "BodyPanelsColor2", "BodyHoodUnder", "BodyHoodInterior01" };

    private static void FasciaStep(TestDriveCarBuildInfo info)
    {
        TestDriveCarBay bay = Of(info.Root);
        if (bay == null) return;
        try { bay.CutFascia(info); }
        catch (Exception e) { Debug.LogException(e); }
    }

    private void CutFascia(TestDriveCarBuildInfo info)
    {
        float zMin = info.FrontZ + 0.55f * info.WheelRadius;
        const float yMax = 0.55f;
        Matrix4x4 toRoot = info.Root.worldToLocalMatrix;
        var pieces = new List<KeyValuePair<MeshRenderer, Mesh>>();
        var from = new System.Text.StringBuilder();
        Bounds cut = default;
        bool any = false;
        int total = 0;
        foreach (MeshRenderer r in info.Model.GetComponentsInChildren<MeshRenderer>(true))
        {
            if (Array.IndexOf(FasciaSources, r.name) < 0 || TestDriveCarBuilder.IsInternal(r.transform, info.Model)) continue;
            MeshFilter filter = r.GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null || !filter.sharedMesh.isReadable) continue;
            Mesh source = filter.sharedMesh;
            Matrix4x4 toCar = toRoot * r.transform.localToWorldMatrix;
            TestDriveMeshCut.Selection sel = TestDriveMeshCut.Select(source, toCar, (a, b, c, n) =>
            {
                float z = (a.z + b.z + c.z) * (1f / 3f), y = (a.y + b.y + c.y) * (1f / 3f);
                return z > zMin && y < yMax;
            });
            if (sel.count == 0) continue;
            Mesh piece = TestDriveMeshCut.Extract(source, toCar, sel, Vector3.zero, source.name + " Front Fascia");
            Mesh rest = TestDriveMeshCut.Remainder(source, sel, source.name + " Without Front Fascia");
            if (piece == null || rest == null) continue;
            int all = 0;
            for (int sm = 0; sm < source.subMeshCount; sm++) all += (int)(source.GetIndexCount(sm) / 3);
            // a mesh cut whole (BodyHoodUnder) is switched off rather than left with no triangles
            if (sel.count >= all) { r.enabled = false; Destroy(rest); }
            else filter.sharedMesh = rest;
            pieces.Add(new KeyValuePair<MeshRenderer, Mesh>(r, piece));
            if (!any) { cut = piece.bounds; any = true; }
            else cut.Encapsulate(piece.bounds);
            total += sel.count;
            from.Append(from.Length > 0 ? ", " : "").Append(r.name).Append(" x").Append(sel.count);
        }
        if (!any)
        {
            Debug.LogWarning(Log + carName + ": front fascia: nothing to cut (z > " + F(zMin) + ", y < 0.55)");
            return;
        }
        Vector3 origin = cut.center;
        var nodeObject = new GameObject("Part - Front Fascia");
        Transform node = nodeObject.transform;
        node.SetParent(info.Root, false);
        node.localPosition = origin;
        node.localRotation = Quaternion.identity;
        node.localScale = Vector3.one;
        node.SetParent(info.Model, true);
        var vertices = new List<Vector3>();
        for (int i = 0; i < pieces.Count; i++)
        {
            MeshRenderer src = pieces[i].Key;
            Mesh mesh = pieces[i].Value;
            mesh.GetVertices(vertices);
            for (int v = 0; v < vertices.Count; v++) vertices[v] -= origin;
            mesh.SetVertices(vertices);
            mesh.RecalculateBounds();
            var go = new GameObject("Fascia Skin " + (i + 1)) { layer = src.gameObject.layer };
            go.transform.SetParent(node, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer copy = go.AddComponent<MeshRenderer>();
            copy.sharedMaterials = src.sharedMaterials;
            copy.shadowCastingMode = src.shadowCastingMode;
            copy.receiveShadows = src.receiveShadows;
            copy.lightProbeUsage = src.lightProbeUsage;
            copy.reflectionProbeUsage = src.reflectionProbeUsage;
            fasciaRenderers.Add(copy);
            TestDriveDeform.MarkTearable(copy, TestDriveTearKind.Fascia);
        }
        FasciaNode = node;
        FasciaTriangles = total;
        TestDriveCarParts.RegisterSource(info.Root, TestDriveCarParts.Kind.FrontBumper, node, false);
        Debug.Log(Log + carName + ": front fascia (cut: " + total + " tris) from " + from + "; box centre (" + F(cut.center.x) + ", " +
                  F(cut.center.y) + ", " + F(cut.center.z) + ") size (" + F(cut.size.x) + ", " + F(cut.size.y) + ", " + F(cut.size.z) +
                  "), cut at z > " + F(zMin) + " and y < 0.55; registered as the front bumper, tearable");
    }

    // ------------------------------------------------------------------ I3: the front bay (step 350)

    private const int GRadiator = 0, GPower = 1, GCornerA = 2, GCornerB = 3, GChassis = 4, GFirewall = 5, GMembers = 6, GRear = 7, GCount = 8;
    private const int SubKnuckle = 0, SubLower = 1, SubUpper = 2, SubCoilover = 3, SubTieRod = 4, SubCount = 5;

    private static readonly string[] Never =
    {
        "powertrain.engine.valves", "powertrain.engine.rockers", "powertrain.engine.camshaft", "powertrain.engine.crank-train",
        "powertrain.engine.valvetrain", "powertrain.clutch", "powertrain.transaxle.gear-train",
        "powertrain.transaxle.final-drive.differential", "powertrain.transaxle.final-drive.transfer-shaft"
    };

    /// <summary>On Quest without the baked shell only the block, heads and intake of the V6 are drawn.</summary>
    private static readonly string[] QuestEngine = { "powertrain.engine.block", "powertrain.engine.head", "powertrain.engine.intake" };

    /// <summary>Left out on Quest: what sits behind the V6 or under the subframe and is never seen through the nose.</summary>
    private static readonly string[] QuestSkip =
    {
        "powertrain.transaxle", "powertrain.mounts", "electrical.charging-starting.starter", "cooling.ac-circuit.compressor",
        "steering.rack.eps", "brakes.abs.bracket", "brakes.booster.bracket", "electrical.ecu.mounting"
    };

    private static bool Starts(string id, string prefix) => id.StartsWith(prefix, StringComparison.Ordinal);

    /// <summary>Group of a tag id, or -1. Corner sub-part in <paramref name="sub"/>.</summary>
    private static int GroupOf(string id, out int sub)
    {
        sub = -1;
        for (int i = 0; i < Never.Length; i++) if (Starts(id, Never[i])) return -1;
        if (Starts(id, "cooling.radiator-module.radiator.core")) return GMembers;
        if (Starts(id, "cooling.radiator-module") || Starts(id, "cooling.ac-circuit.condenser")) return GRadiator;
        if (Starts(id, "cooling.coolant-circuit.upper-hose") || Starts(id, "cooling.coolant-circuit.lower-hose") ||
            Starts(id, "cooling.coolant-circuit.expansion-tank")) return GRadiator;
        if (Starts(id, "cooling.ac-circuit.compressor") || Starts(id, "cooling.coolant-circuit") || Starts(id, "cooling.belt-drive") ||
            Starts(id, "powertrain.engine") || Starts(id, "powertrain.transaxle") || Starts(id, "powertrain.mounts") ||
            Starts(id, "electrical.charging-starting")) return GPower;
        bool left = Starts(id, "suspension.front-left"), right = Starts(id, "suspension.front-right");
        if (left || right)
        {
            sub = id.Contains(".lower-arm") ? SubLower : id.Contains(".upper-arm") ? SubUpper : id.Contains(".coilover") ? SubCoilover : SubKnuckle;
            return left ? GCornerA : GCornerB;
        }
        if (Starts(id, "steering.rack.tie-rod-left")) { sub = SubTieRod; return GCornerA; }
        if (Starts(id, "steering.rack.tie-rod-right")) { sub = SubTieRod; return GCornerB; }
        if (Starts(id, "suspension.front-subframe.tie-bar")) return GMembers;
        if (Starts(id, "suspension.front-subframe") || Starts(id, "steering.rack") || Starts(id, "suspension.front-anti-roll-bar")) return GChassis;
        if (Starts(id, "brakes.booster") || Starts(id, "brakes.abs") || Starts(id, "electrical.ecu")) return GFirewall;
        if (Starts(id, "structure.cross-car-beam")) return GMembers;
        if (Starts(id, "structure.rear-crash")) return GRear;
        return -1;
    }

    private struct Piece
    {
        public MeshRenderer Renderer;
        public Mesh Mesh;
        public Matrix4x4 ToCar;
        public Bounds Bounds;
        public string Id;
    }

    private static void BayStep(TestDriveCarBuildInfo info)
    {
        TestDriveCarBay bay = Of(info.Root);
        if (bay == null) return;
        try { bay.BuildBay(info); }
        catch (Exception e) { Debug.LogException(e); }
    }

    private void BuildBay(TestDriveCarBuildInfo info)
    {
        float t0 = Time.realtimeSinceStartup;
        quest = QuestNow;
        halfLength = info.Vehicle.HalfLength;
        frontZ = info.FrontZ;
        Matrix4x4 toRoot = info.Root.worldToLocalMatrix;
        // the baked V6 shell (TestDriveBayBake): LOD 0 on desktop, LOD 2 on Quest; shared assets, nothing to merge
        Mesh[] shellMeshes = Resources.LoadAll<Mesh>("TestDrive/Bays");
        bool shell = shellMeshes != null && shellMeshes.Length > 0;

        // 1. pieces per group (and corner sub-part)
        var pieces = new List<Piece>[GCount * SubCount];
        var bounds = new Bounds[GCount * SubCount];
        var has = new bool[GCount * SubCount];
        int skippedFine = 0, skippedNever = 0, skippedQuest = 0, considered = 0;
        Transform v6Root = info.Model.Find("V6_Engine_Prototype(Clone)");
        for (int r = 0; r < TestDriveCarBuilder.InternalRoots.Length; r++)
        {
            Transform under = info.Model.Find(TestDriveCarBuilder.InternalRoots[r]);
            if (under == null) continue;
            foreach (MeshRenderer renderer in under.GetComponentsInChildren<MeshRenderer>(true))
            {
                MeshFilter filter = renderer.GetComponent<MeshFilter>();
                if (filter == null || filter.sharedMesh == null) continue;
                considered++;
                if (!TryTag(renderer.transform, out string id, out bool fine)) continue;
                int g = GroupOf(id, out int sub);
                if (g < 0) { skippedNever++; continue; }
                if (fine && quest) { skippedFine++; continue; }
                if (quest)
                {
                    bool skip = false;
                    for (int k = 0; k < QuestSkip.Length; k++) if (Starts(id, QuestSkip[k])) { skip = true; break; }
                    if (skip) { skippedFine++; continue; }
                }
                bool isV6 = v6Root != null && renderer.transform.IsChildOf(v6Root);
                if (isV6 && g == GPower && (shell || quest))
                {
                    // the V6 stays part of the power pack's box (its pivot and zones) even when the shell draws it
                    Bounds vb = CarBounds(toRoot * renderer.transform.localToWorldMatrix, filter.sharedMesh.bounds);
                    int ps = GPower * SubCount;
                    if (!has[ps]) { bounds[ps] = vb; has[ps] = true; }
                    else bounds[ps].Encapsulate(vb);
                    if (shell) { skippedQuest++; continue; }
                    bool keep = false;
                    for (int k = 0; k < QuestEngine.Length; k++) if (Starts(id, QuestEngine[k])) { keep = true; break; }
                    if (!keep) { skippedQuest++; continue; }
                }
                int slot = g * SubCount + Mathf.Max(0, sub);
                Matrix4x4 toCar = toRoot * renderer.transform.localToWorldMatrix;
                Bounds b = CarBounds(toCar, filter.sharedMesh.bounds);
                if (pieces[slot] == null) pieces[slot] = new List<Piece>();
                pieces[slot].Add(new Piece { Renderer = renderer, Mesh = filter.sharedMesh, ToCar = toCar, Bounds = b, Id = id });
                if (!has[slot]) { bounds[slot] = b; has[slot] = true; }
                else bounds[slot].Encapsulate(b);
            }
        }

        // 2. the corners' sides from their centre (the car's own left is -X)
        var bayNode = new GameObject("Bay - Front").transform;
        bayNode.SetParent(info.Root, false);
        Group knuckleA = null, knuckleB = null;
        for (int g = 0; g < GCount; g++)
        {
            for (int s = 0; s < SubCount; s++)
            {
                int slot = g * SubCount + s;
                if (!has[slot]) continue;
                bool corner = g == GCornerA || g == GCornerB;
                if (!corner && s > 0) continue;
                Bounds b = bounds[slot];
                if (!corner)
                    for (int s2 = 1; s2 < SubCount; s2++)
                        if (has[g * SubCount + s2]) b.Encapsulate(bounds[g * SubCount + s2]);
                var group = new Group
                {
                    Name = GroupName(g, s),
                    // the radiator pack sits right behind the nose skin: it is embedded in the lattice like the skin, so a
                    // crushed nose never leaves it standing in front of the paint
                    Mode = g == GPower ? Follow.Engine : g == GMembers || g == GRear || g == GRadiator ? Follow.Embedded :
                        corner ? (s == SubKnuckle ? Follow.Wheel : Follow.Link) : Follow.Body,
                    RestBounds = b,
                    Centre = g == GMembers || g == GRear || g == GRadiator ? Vector3.zero : b.center
                };
                group.Position = group.Centre;
                group.Node = new GameObject("Bay " + group.Name).transform;
                group.Node.SetParent(group.Mode == Follow.Embedded ? info.Root : bayNode, false);
                group.Node.localPosition = group.Centre;
                var merger = new Merger();
                Matrix4x4 toNode = Matrix4x4.Translate(-group.Centre);
                if (!corner)
                {
                    for (int s2 = 0; s2 < SubCount; s2++)
                    {
                        List<Piece> list = pieces[g * SubCount + s2];
                        if (list == null) continue;
                        for (int i = 0; i < list.Count; i++) merger.Add(list[i].Renderer, list[i].Mesh, toNode * list[i].ToCar, false);
                    }
                }
                else
                {
                    List<Piece> list = pieces[slot];
                    for (int i = 0; i < list.Count; i++) merger.Add(list[i].Renderer, list[i].Mesh, toNode * list[i].ToCar, false);
                }
                if (g == GPower && shell && v6Root != null) AddShell(group, shellMeshes, v6Root, toRoot);
                merger.Build(group.Node, "Bay " + group.Name, !quest && group.Mode != Follow.Embedded, group.Renderers, group.Meshes);
                group.Triangles += merger.Triangles;
                if (group.Renderers.Count == 0) { Destroy(group.Node.gameObject); continue; }
                // zones from the group's extent across the car
                if (g == GRear) group.Zones = 1 << ZoneRear;
                else if (corner) group.Zones = (byte)(b.center.x < 0f ? 1 << ZoneFL : 1 << ZoneFR);
                else
                {
                    if (b.min.x < -0.25f) group.Zones |= 1 << ZoneFL;
                    if (b.max.x > 0.25f) group.Zones |= 1 << ZoneFR;
                    if (b.min.x < 0.45f && b.max.x > -0.45f) group.Zones |= 1 << ZoneFC;
                }
                if (corner)
                {
                    group.Wheel = b.center.x < 0f ? 0 : 1;
                    if (s == SubKnuckle) { if (g == GCornerA) knuckleA = group; else knuckleB = group; }
                    else LinkEnds(group, pieces[slot], s);
                }
                if (group.Mode == Follow.Embedded)
                    for (int i = 0; i < group.Renderers.Count; i++)
                        TestDriveDeform.AddEmbedded(info.Root, group.Renderers[i].GetComponent<MeshFilter>(), g == GRadiator ? 0.09f : 0.05f, true);
                if (g == GRadiator) radiatorPack = group;
                if (g == GChassis) chassis = group;
                if (g == GPower) powerPack = group;
                groups.Add(group);
            }
        }
        // links hang on their side's knuckle
        for (int i = 0; i < groups.Count; i++)
        {
            Group g = groups[i];
            if (g.Mode != Follow.Link) continue;
            Group k = knuckleA != null && knuckleA.Wheel == g.Wheel ? knuckleA : knuckleB != null && knuckleB.Wheel == g.Wheel ? knuckleB : null;
            if (k == null) g.Mode = Follow.Body;
            else g.Knuckle = k;
        }

        // the model's own 60-triangle engine box (the black mass behind a torn nose) gives way to the bay
        foreach (MeshRenderer r in info.Model.GetComponentsInChildren<MeshRenderer>(true))
        {
            if (r.name != "Engine" || TestDriveCarBuilder.IsInternal(r.transform, info.Model)) continue;
            MeshFilter f = r.GetComponent<MeshFilter>();
            if (f != null && f.sharedMesh != null && f.sharedMesh.vertexCount < 400) { placeholderEngine = r; break; }
        }

        // the wheels' steering nodes at rest, for the knuckles
        for (int i = 0; i < info.Vehicle.Wheels.Count; i++)
        {
            TestDriveVehicle.WheelState w = info.Vehicle.Wheels[i];
            if (!w.front || w.rig == null || w.rig.steer == null) continue;
            int wi = w.left ? 0 : 1;
            steerNodes[wi] = w.rig.steer;
            steerRestPos[wi] = info.Root.InverseTransformPoint(w.rig.steer.position);
            steerRestRot[wi] = Quaternion.Inverse(info.Root.rotation) * w.rig.steer.rotation;
        }

        buildMs = (Time.realtimeSinceStartup - t0) * 1000f;
        var sb = new System.Text.StringBuilder(512);
        sb.Append(Log).Append(carName).Append(": bay built in ").Append(F2(buildMs)).Append(" ms (").Append(quest ? "Quest" : "desktop")
          .Append(shell ? (quest ? ", V6 shell at LOD 2" : ", V6 shell at LOD 0") : quest ? ", V6 block/heads/intake only" : "").Append("): ");
        long bytes = 0;
        for (int i = 0; i < groups.Count; i++)
        {
            Group g = groups[i];
            for (int m = 0; m < g.Meshes.Count; m++) bytes += MeshBytes(g.Meshes[m]);
            sb.Append(i > 0 ? "; " : "").Append(g.Name).Append(' ').Append(g.Renderers.Count).Append(" draws ").Append(g.Triangles).Append(" tris zones ")
              .Append(ZoneText(g.Zones)).Append(" at (").Append(F(g.Centre.x)).Append(", ").Append(F(g.Centre.y)).Append(", ").Append(F(g.Centre.z)).Append(')');
        }
        sb.Append("; ").Append(considered).Append(" inner meshes seen, ").Append(skippedNever).Append(" never shown (valve and crank trains, clutch, gears, others), ")
          .Append(skippedFine).Append(" fine detail (and on Quest hidden units) and ").Append(skippedQuest).Append(" V6 meshes left out (shell or Quest); merged meshes ").Append(bytes / 1024).Append(" KiB; engine placeholder ")
          .Append(placeholderEngine != null ? "found" : "none").Append("; showroom original ")
          .Append(original == null ? "not found" : Math.Abs(Fingerprint(original) - originalPrint) < 1e-6 ? "unchanged (transforms and renderer states)" : "CHANGED");
        Debug.Log(sb.ToString());
        live.Add(this);
    }

    private void AddShell(Group group, Mesh[] shellMeshes, Transform v6Root, Matrix4x4 toRoot)
    {
        // the baked V6 shell (TestDriveBayBake): meshes in the V6 root's space with mesh LODs; LOD 2 on Quest
        Matrix4x4 toCar = toRoot * v6Root.localToWorldMatrix;
        var holder = new GameObject("Bay Shell").transform;
        holder.SetParent(group.Node, false);
        Vector3 p = toCar.GetColumn(3);
        holder.localPosition = p - group.Centre;
        holder.localRotation = toCar.rotation;
        holder.localScale = toCar.lossyScale;
        // the materials by name: the asset 'Shell_<material name, letters and digits>'
        var byName = new Dictionary<string, Material>();
        foreach (MeshRenderer r in v6Root.GetComponentsInChildren<MeshRenderer>(true))
            foreach (Material m in r.sharedMaterials)
                if (m != null && !byName.ContainsKey(SafeName(m.name))) byName[SafeName(m.name)] = m;
        for (int i = 0; i < shellMeshes.Length; i++)
        {
            Mesh mesh = shellMeshes[i];
            if (mesh == null || mesh.name.Length < 7 || !mesh.name.StartsWith("Shell", StringComparison.Ordinal)) continue;
            string matName = SafeName(mesh.name.Substring(6));
            Material src = byName.TryGetValue(matName, out Material found) ? found : null;
            if (src == null) continue;
            var go = new GameObject("Bay Shell " + i);
            go.transform.SetParent(holder, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = BayMaterial(src);
            r.shadowCastingMode = quest ? ShadowCastingMode.Off : ShadowCastingMode.On;
            r.receiveShadows = true;
            r.lightProbeUsage = LightProbeUsage.BlendProbes;
            r.reflectionProbeUsage = ReflectionProbeUsage.BlendProbes;
            int lods = mesh.lodCount;
            r.forceMeshLod = (short)(quest ? Mathf.Min(2, Mathf.Max(0, lods - 1)) : 0);
            r.enabled = false;
            group.Renderers.Add(r);
            int lod = r.forceMeshLod;
            long idx = 0;
            for (int s = 0; s < mesh.subMeshCount; s++) idx += lods > 1 ? mesh.GetLod(s, lod).indexCount : (long)mesh.GetIndexCount(s);
            group.Triangles += (int)(idx / 3);
        }
    }

    /// <summary>Letters, digits, '-' and '_' kept, anything else '_' (the bake's file names).</summary>
    public static string SafeName(string n)
    {
        var sb = new System.Text.StringBuilder(n.Length);
        foreach (char c in n) sb.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_');
        return sb.ToString();
    }

    private static long MeshBytes(Mesh m)
    {
        if (m == null) return 0;
        long v = m.vertexCount;
        int stride = 0;
        for (int s = 0; s < m.vertexBufferCount; s++) stride += m.GetVertexBufferStride(s);
        long idx = 0;
        for (int s = 0; s < m.subMeshCount; s++) idx += (long)m.GetIndexCount(s);
        return v * stride + idx * (m.indexFormat == IndexFormat.UInt32 ? 4 : 2);
    }

    private static string GroupName(int g, int s)
    {
        string corner = g == GCornerA ? "Corner A" : "Corner B";
        switch (g)
        {
            case GRadiator: return "RadiatorPack";
            case GPower: return "PowerPack";
            case GChassis: return "Subframe Rack ARB";
            case GFirewall: return "Firewall Units";
            case GMembers: return "Members";
            case GRear: return "Rear Crash Members";
            default:
                return corner + (s == SubKnuckle ? " Knuckle" : s == SubLower ? " Lower Arm" : s == SubUpper ? " Upper Arm" : s == SubCoilover ? " Coilover" : " Tie Rod");
        }
    }

    private static string ZoneText(byte z)
    {
        if (z == 0) return "-";
        string s = string.Empty;
        if ((z & (1 << ZoneFL)) != 0) s += "FL";
        if ((z & (1 << ZoneFC)) != 0) s += (s.Length > 0 ? "+" : "") + "FC";
        if ((z & (1 << ZoneFR)) != 0) s += (s.Length > 0 ? "+" : "") + "FR";
        if ((z & (1 << ZoneRear)) != 0) s += (s.Length > 0 ? "+" : "") + "rear";
        return s;
    }

    /// <summary>A link's inner end (bushings, top mount, rack end) and outer end (ball joint, lower mount, outer tie rod end).</summary>
    private static void LinkEnds(Group g, List<Piece> list, int sub)
    {
        string[] inner, outer;
        switch (sub)
        {
            case SubLower:
            case SubUpper: inner = new[] { "front-bushing", "rear-bushing" }; outer = new[] { "ball-joint" }; break;
            case SubCoilover: inner = new[] { "top-mount", "upper-seat" }; outer = new[] { "lower-bolt", "lower-seat" }; break;
            default: inner = new[] { ".inner" }; outer = new[] { "outer-end" }; break;
        }
        bool hasA = Centroid(list, inner, out Vector3 a), hasB = Centroid(list, outer, out Vector3 b);
        Bounds box = g.RestBounds;
        float outward = box.center.x < 0f ? -1f : 1f;
        if (!hasA) a = sub == SubCoilover ? new Vector3(box.center.x, box.max.y, box.center.z) : new Vector3(outward > 0f ? box.min.x : box.max.x, box.center.y, box.center.z);
        if (!hasB) b = sub == SubCoilover ? new Vector3(box.center.x, box.min.y, box.center.z) : new Vector3(outward > 0f ? box.max.x : box.min.x, box.center.y, box.center.z);
        g.A = a;
        g.B = b;
        // a link turns about its inner end: move the pivot there
        Vector3 shift = a - g.Centre;
        g.Centre = a;
        g.Position = a;
        g.Node.localPosition = a;
        for (int i = 0; i < g.Node.childCount; i++) g.Node.GetChild(i).localPosition -= shift;
    }

    private static bool Centroid(List<Piece> list, string[] keys, out Vector3 c)
    {
        c = Vector3.zero;
        int n = 0;
        for (int i = 0; i < list.Count; i++)
        {
            bool match = false;
            for (int k = 0; k < keys.Length; k++) if (list[i].Id.Contains(keys[k])) { match = true; break; }
            if (!match) continue;
            c += list[i].Bounds.center;
            n++;
        }
        if (n == 0) return false;
        c /= n;
        return true;
    }

    // ------------------------------------------------------------------ runtime

    private void Start()
    {
        if (root == null) root = transform;
        Bind();
    }

    private void Bind()
    {
        if (bound) return;
        if (vehicle == null) vehicle = GetComponent<TestDriveVehicle>();
        lattice = TestDriveLattice.Of(root);
        deform = TestDriveDeform.Of(root);
        parts = GetComponent<TestDriveCarParts>();
        lamps = TestDriveLampState.Of(root);
        crashFx = GetComponent<TestDriveCrashFx>();
        if (lattice != null)
        {
            steppedHandler = OnStepped;
            lattice.Stepped += steppedHandler;
        }
        if (deform != null)
        {
            tornHandler = OnTorn;
            deform.Torn += tornHandler;
        }
        if (vehicle != null)
        {
            repairHandler = OnRepairing;
            vehicle.Repairing += repairHandler;
            for (int i = 0; i < vehicle.Wheels.Count; i++)
            {
                TestDriveVehicle.WheelState w = vehicle.Wheels[i];
                if (!w.front || w.rig == null || w.rig.steer == null) continue;
                int wi = w.left ? 0 : 1;
                if (steerNodes[wi] != null) continue;
                steerNodes[wi] = w.rig.steer;
                steerRestPos[wi] = root.InverseTransformPoint(w.rig.steer.position);
                steerRestRot[wi] = Quaternion.Inverse(root.rotation) * w.rig.steer.rotation;
            }
        }
        bound = true;
    }

    private void OnDestroy()
    {
        live.Remove(this);
        if (lattice != null && steppedHandler != null) lattice.Stepped -= steppedHandler;
        if (deform != null && tornHandler != null) deform.Torn -= tornHandler;
        if (vehicle != null && repairHandler != null) vehicle.Repairing -= repairHandler;
        for (int i = 0; i < groups.Count; i++)
            for (int m = 0; m < groups[i].Meshes.Count; m++)
                if (groups[i].Meshes[m] != null) Destroy(groups[i].Meshes[m]);
    }

    private bool BindLattice()
    {
        if (lattice == null || !lattice.Ready) return false;
        for (int i = 0; i < groups.Count; i++)
        {
            Group g = groups[i];
            if (g.Bound || g.Mode == Follow.Embedded || g.Mode == Follow.Wheel) continue;
            Vector3 p = g.Mode == Follow.Link ? g.A : g.Centre;
            int grp = g.Mode == Follow.Engine ? TestDriveLattice.GroupEngine : 0;
            if (!lattice.Locate(p, grp, out g.Coord) && !lattice.Locate(p, 0, out g.Coord)) continue;
            // the rest evaluation from the rest nodes: a group may first be bound in the middle of a crash
            g.RestEval = EvaluateRest(lattice, g.Coord);
            g.RestRotInv = quaternion.identity;
            g.Bound = true;
        }
        return true;
    }

    private void OnStepped(TestDriveLattice l)
    {
        if (l != lattice) return;
        if (l.Active) wasActive = true;
        if (zones != 0 && lastVersion != l.Version)
        {
            lastVersion = l.Version;
            UpdateFollowers();
        }
        Poll();
    }

    private void Update()
    {
        if (!bound) return;
        if (Time.time >= nextPoll)
        {
            nextPoll = Time.time + 0.2f;
            Poll();
            if (wasActive && lattice != null && !lattice.Active)
            {
                wasActive = false;
                if (zones != 0) Debug.Log(Describe());
            }
        }
    }

    private void LateUpdate()
    {
        if (zones == 0) return;
        // the corners follow the wheels every frame (suspension travel, steering)
        bool corners = false;
        for (int i = 0; i < groups.Count; i++)
            if (groups[i].Revealed && (groups[i].Mode == Follow.Wheel || groups[i].Mode == Follow.Link)) { corners = true; break; }
        if (corners) UpdateCorners();
        // cull beyond 8 m
        Camera cam = Camera.main;
        bool near = cam == null || (cam.transform.position - root.position).magnitude - halfLength < CullDistance;
        for (int i = 0; i < groups.Count; i++)
        {
            Group g = groups[i];
            bool want = g.Revealed && near;
            if (want == g.Visible) continue;
            g.Visible = want;
            for (int r = 0; r < g.Renderers.Count; r++) g.Renderers[r].enabled = want;
        }
    }

    // ------------------------------------------------------------------ reveal

    private void Poll()
    {
        byte want = zones;
        if (parts == null) parts = GetComponent<TestDriveCarParts>();
        if (parts != null)
        {
            TestDriveCarParts.Part fascia = parts.Find(TestDriveCarParts.Kind.FrontBumper);
            if (fascia != null && fascia.state == TestDriveCarParts.State.Detached) want |= (1 << ZoneFL) | (1 << ZoneFC) | (1 << ZoneFR);
            else if (fascia != null && fascia.state == TestDriveCarParts.State.Loose)
                want |= (byte)((1 << ZoneFC) | (fascia.hingeRight ? 1 << ZoneFL : 1 << ZoneFR));
            TestDriveCarParts.Part hood = parts.Find(TestDriveCarParts.Kind.Hood);
            if (hood != null && hood.state == TestDriveCarParts.State.Detached) want |= (1 << ZoneFL) | (1 << ZoneFC) | (1 << ZoneFR);
            TestDriveCarParts.Part rear = parts.Find(TestDriveCarParts.Kind.RearBumper);
            if (rear != null && rear.state != TestDriveCarParts.State.Attached) want |= 1 << ZoneRear;
        }
        if (lamps != null)
        {
            if (lamps.Broken[TestDriveLampState.FrontLeft]) want |= 1 << ZoneFL;
            if (lamps.Broken[TestDriveLampState.FrontRight]) want |= 1 << ZoneFR;
        }
        if (lattice != null && lattice.Ready)
        {
            if (lattice.Broken(TestDriveMember.SuspensionArm, 0)) want |= 1 << ZoneFL;
            if (lattice.Broken(TestDriveMember.SuspensionArm, 1)) want |= 1 << ZoneFR;
        }
        if (vehicle != null)
            for (int i = 0; i < vehicle.Wheels.Count; i++)
            {
                TestDriveVehicle.WheelState w = vehicle.Wheels[i];
                if (w.front && w.off) want |= (byte)(w.left ? 1 << ZoneFL : 1 << ZoneFR);
            }
        if (want != zones) Reveal(want, "parts, lamps or wheels");
    }

    private void OnTorn(Renderer r, Vector3 carCentre, int triangles)
    {
        if (carCentre.z > frontZ)
        {
            byte z = (byte)(carCentre.x < -0.3f ? 1 << ZoneFL : carCentre.x > 0.3f ? 1 << ZoneFR : 1 << ZoneFC);
            if ((zones & z) == 0) Reveal((byte)(zones | z), "torn");
        }
        else if (carCentre.z < -halfLength * 0.6f && (zones & (1 << ZoneRear)) == 0) Reveal((byte)(zones | (1 << ZoneRear)), "torn");
    }

    private void Reveal(byte want, string reason)
    {
        if (want == zones) return;
        byte added = (byte)(want & ~zones);
        zones = want;
        lastReason = reason;
        BindLattice();
        drawsShown = trianglesShown = 0;
        for (int i = 0; i < groups.Count; i++)
        {
            Group g = groups[i];
            g.Revealed = (g.Zones & zones) != 0;
            if (!g.Revealed) continue;
            drawsShown += g.Renderers.Count;
            trianglesShown += g.Triangles;
        }
        if (placeholderEngine != null && (zones & 0x7) != 0 && placeholderEngine.enabled)
        {
            placeholderWasEnabled = true;
            placeholderEngine.enabled = false;
        }
        UpdateFollowers();
        UpdateCorners();
        Debug.Log(Log + carName + ": bay zones " + ZoneText(added) + " revealed (" + reason + "), now " + ZoneText(zones) + ": +" +
                  drawsShown + " draws, +" + trianglesShown + " tris");
    }

    private void OnRepairing(TestDriveVehicle v)
    {
        zones = 0;
        wasActive = false;
        lastVersion = -1;
        drawsShown = trianglesShown = 0;
        for (int i = 0; i < groups.Count; i++)
        {
            Group g = groups[i];
            g.Revealed = g.Visible = false;
            for (int r = 0; r < g.Renderers.Count; r++) g.Renderers[r].enabled = false;
            if (g.Mode != Follow.Embedded)
            {
                g.Position = g.Centre;
                g.Rotation = Quaternion.identity;
                g.Node.localPosition = g.Centre;
                g.Node.localRotation = Quaternion.identity;
            }
        }
        bool had = placeholderWasEnabled;
        if (placeholderEngine != null && placeholderWasEnabled) placeholderEngine.enabled = true;
        placeholderWasEnabled = false;
        if (had || lastReason.Length > 0) Debug.Log(Log + carName + ": bay repaired: " + groups.Count + " groups hidden and back at rest");
        lastReason = string.Empty;
    }

    // ------------------------------------------------------------------ followers

    private void UpdateFollowers()
    {
        if (lattice == null || !lattice.Ready) return;
        BindLattice();
        for (int i = 0; i < groups.Count; i++)
        {
            Group g = groups[i];
            if (!g.Revealed || !g.Bound || (g.Mode != Follow.Body && g.Mode != Follow.Engine)) continue;
            float3 d = lattice.Evaluate(g.Coord) - g.RestEval;
            quaternion q = math.mul(TestDriveLattice.PolarRotation(lattice.Gradient(g.Coord)), g.RestRotInv);
            if (!math.all(math.isfinite(d)) || !math.all(math.isfinite(q.value))) continue;
            // its front face stays behind the crushed structure in front of it (a rigid unit cannot fold like the skin)
            // (the subframe and the firewall units only at their middle: a corner hit bends the arms, not the subframe)
            d.z = math.min(d.z, -FrontPush(g.RestBounds, g != powerPack));
            // plausible motion only: a unit is pushed back, never thrown forward through the nose
            bool engine = g.Mode == Follow.Engine;
            d.z = math.clamp(d.z, engine ? -0.6f : -0.8f, engine ? 0f : 0.03f);
            d.x = math.clamp(d.x, -0.3f, 0.3f);
            d.y = math.clamp(d.y, -0.25f, 0.2f);
            Quaternion rq = q;
            float maxAngle = engine ? 20f : 35f;
            float angle = Quaternion.Angle(Quaternion.identity, rq);
            if (angle > maxAngle) rq = Quaternion.Slerp(Quaternion.identity, rq, maxAngle / angle);
            g.Position = (float3)g.Centre + d;
            g.Rotation = rq;
            g.Node.localPosition = g.Position;
            g.Node.localRotation = g.Rotation;
        }
    }

    private void UpdateCorners()
    {
        for (int i = 0; i < groups.Count; i++)
        {
            Group g = groups[i];
            if (!g.Revealed || g.Mode != Follow.Wheel) continue;
            Transform steer = g.Wheel >= 0 ? steerNodes[g.Wheel] : null;
            if (steer == null) continue;
            Vector3 sp = root.InverseTransformPoint(steer.position);
            Quaternion sr = Quaternion.Inverse(root.rotation) * steer.rotation;
            Quaternion d = sr * Quaternion.Inverse(steerRestRot[g.Wheel]);
            g.Rotation = d;
            g.Position = sp + d * (g.Centre - steerRestPos[g.Wheel]);
            g.Node.localPosition = g.Position;
            g.Node.localRotation = g.Rotation;
        }
        bool haveLattice = lattice != null && lattice.Ready;
        for (int i = 0; i < groups.Count; i++)
        {
            Group g = groups[i];
            if (!g.Revealed || g.Mode != Follow.Link || g.Knuckle == null) continue;
            Vector3 a = g.A;
            bool onSubframe = chassis != null && chassis.Revealed && !g.Name.EndsWith("Coilover", StringComparison.Ordinal);
            if (onSubframe) a = chassis.Position + chassis.Rotation * (g.A - chassis.Centre);
            else if (haveLattice && g.Bound) a = (Vector3)((float3)g.A + lattice.Evaluate(g.Coord) - g.RestEval);
            Group k = g.Knuckle;
            Vector3 b = k.Position + k.Rotation * (g.B - k.Centre);
            Vector3 rest = g.B - g.A, now = b - a;
            if (rest.sqrMagnitude < 1e-6f || now.sqrMagnitude < 1e-6f) continue;
            g.Position = a;
            g.Rotation = Quaternion.FromToRotation(rest, now);
            g.Node.localPosition = a;
            g.Node.localRotation = g.Rotation;
        }
    }

    /// <summary>A lattice coordinate evaluated on the rest nodes (so a point outside every cell keeps its own rest offset).</summary>
    public static float3 EvaluateRest(TestDriveLattice l, TestDriveLatticeCoord c)
    {
        int o = c.Cell * 8;
        float3 uvw = c.Uvw;
        float3 r = float3.zero;
        for (int k = 0; k < 8; k++)
        {
            float wx = (k & 1) != 0 ? uvw.x : 1f - uvw.x;
            float wy = (k & 2) != 0 ? uvw.y : 1f - uvw.y;
            float wz = (k & 4) != 0 ? uvw.z : 1f - uvw.z;
            r += wx * wy * wz * l.RestNodes[l.CellCorners[o + k]];
        }
        return r;
    }

    // ------------------------------------------------------------------ reporting

    /// <summary>One line for logs and checks: zones, the power pack's setback and pitch, the radiator push, the draws added.</summary>
    public string Describe()
    {
        var sb = new System.Text.StringBuilder(256);
        sb.Append(Log).Append(carName).Append(": bay state: zones ").Append(ZoneText(zones)).Append(" (").Append(lastReason).Append("), PowerPack setback ")
          .Append(F(PowerSetback)).Append(" m pitch ").Append(F2(PowerPitchDeg)).Append(" deg, RadiatorPack push ").Append(F(RadiatorPush))
          .Append(" m, draws added ").Append(drawsShown).Append(", tris added ").Append(trianglesShown);
        if (lattice != null && lattice.Ready)
        {
            lattice.WheelGeometry(0, out float toe, out float camber, out float setback);
            sb.Append(", FL wheel setback ").Append(F(setback)).Append(" toe ").Append(F2(toe)).Append(" camber ").Append(F2(camber));
        }
        for (int i = 0; i < groups.Count; i++)
        {
            Group g = groups[i];
            if (!g.Revealed || (g.Mode != Follow.Link && g.Mode != Follow.Wheel)) continue;
            float ang = Quaternion.Angle(Quaternion.identity, g.Rotation);
            sb.Append("; ").Append(g.Name).Append(' ').Append(F2(ang)).Append(" deg");
        }
        sb.Append(", build ").Append(F2(buildMs)).Append(" ms, showroom original ")
          .Append(original == null ? "not found" : Math.Abs(Fingerprint(original) - originalPrint) < 1e-6 ? "unchanged" : "CHANGED");
        return sb.ToString();
    }
}
