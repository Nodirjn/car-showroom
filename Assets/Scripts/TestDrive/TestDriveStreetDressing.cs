using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;

/// <summary>
/// Per material and per cell mesh builders for the street dressing: shapes go into the builder of their material and
/// their 40 m cell (vertices relative to the cell's centre); <see cref="Flush"/> makes one static renderer per builder.
/// Also the dressing's materials (Resources/TestDrive/Props, made by TestDriveDressingAssets) with plain URP Lit
/// fallbacks when an asset is missing.
/// </summary>
public sealed class TestDriveDressingBatches
{
    private readonly Dictionary<(Material, int, int), TestDriveMeshBuilder> builders = new Dictionary<(Material, int, int), TestDriveMeshBuilder>();
    private readonly List<(Material, int, int)> order = new List<(Material, int, int)>();
    private readonly bool quest;
    private readonly float cell;
    public int Triangles { get; private set; }
    public int Meshes { get; private set; }
    public readonly List<GameObject> Made = new List<GameObject>();
    /// <summary>Materials whose renderers never cast a shadow (glass, signs' faces are fine either way).</summary>
    public readonly HashSet<Material> NoShadow = new HashSet<Material>();
    /// <summary>On the Quest: each cell's renderer is culled beyond this distance from the cell's centre (a LOD group with
    /// one level), so the small props of the far cells cost nothing; <see cref="CullFor"/> overrides it per material.</summary>
    public float QuestCull;
    public readonly Dictionary<Material, float> CullFor = new Dictionary<Material, float>();

    private static readonly Dictionary<string, Material> cache = new Dictionary<string, Material>();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics() => cache.Clear();

    public TestDriveDressingBatches(bool quest, float cell)
    {
        this.quest = quest;
        this.cell = cell;
    }

    public string Summary => Meshes + " meshes, " + Triangles + " triangles";

    private Vector2Int CellOf(Vector3 p) => new Vector2Int(Mathf.FloorToInt(p.x / cell), Mathf.FloorToInt(p.z / cell));
    private Vector3 Origin(Vector2Int c) => new Vector3((c.x + 0.5f) * cell, 0f, (c.y + 0.5f) * cell);

    /// <summary>World to the space of the cell that holds <paramref name="p"/>.</summary>
    public Matrix4x4 Local(Vector3 p) => Matrix4x4.Translate(-Origin(CellOf(p)));

    /// <summary>The builder for this material in the cell of <paramref name="p"/>, its matrix set to <paramref name="world"/>.</summary>
    public TestDriveMeshBuilder At(Material m, Vector3 p, Matrix4x4 world)
    {
        Vector2Int c = CellOf(p);
        var key = (m, c.x, c.y);
        if (!builders.TryGetValue(key, out TestDriveMeshBuilder b))
        {
            b = new TestDriveMeshBuilder { Detail = quest ? 0.6f : 1f };
            builders[key] = b;
            order.Add(key);
        }
        b.M = Matrix4x4.Translate(-Origin(c)) * world;
        return b;
    }

    /// <summary>One static renderer per builder, under <paramref name="parent"/>.</summary>
    public void Flush(Transform parent, string prefix, bool shadows)
    {
        foreach (var key in order)
        {
            TestDriveMeshBuilder b = builders[key];
            if (b.Empty) continue;
            var go = new GameObject(prefix + " " + key.Item1.name);
            go.transform.SetParent(parent, false);
            go.transform.position = Origin(new Vector2Int(key.Item2, key.Item3));
            go.AddComponent<MeshFilter>().sharedMesh = b.ToMesh(prefix + " " + key.Item1.name + " " + key.Item2 + "," + key.Item3);
            MeshRenderer r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = key.Item1;
            r.shadowCastingMode = shadows && !NoShadow.Contains(key.Item1) ? ShadowCastingMode.On : ShadowCastingMode.Off;
            r.receiveShadows = true;
            go.isStatic = true;
            if (quest)
            {
                float d = CullFor.TryGetValue(key.Item1, out float own) ? own : QuestCull;
                if (d > 0f) Cull(go, r, d);
            }
            Made.Add(go);
            Triangles += b.TriangleCount;
            Meshes++;
        }
        builders.Clear();
        order.Clear();
    }

    /// <summary>A one-level LOD group that culls <paramref name="r"/> beyond <paramref name="distance"/> metres from its
    /// mesh's centre, for the quality level's LOD bias and the main camera's field of view (60 degrees without one).</summary>
    public static void Cull(GameObject go, Renderer r, float distance)
    {
        MeshFilter f = go.GetComponent<MeshFilter>();
        if (f == null || f.sharedMesh == null) return;
        Bounds b = f.sharedMesh.bounds;
        float size = Mathf.Max(1f, Mathf.Max(b.size.x, Mathf.Max(b.size.y, b.size.z)));
        Camera cam = Camera.main;
        float fov = Mathf.Clamp(cam != null ? cam.fieldOfView : 60f, 40f, 110f);
        float tanHalf = Mathf.Tan(fov * 0.5f * Mathf.Deg2Rad);
        float height = Mathf.Clamp(size * 0.5f * QualitySettings.lodBias / (distance * tanHalf), 1e-4f, 0.99f);
        LODGroup lod = go.AddComponent<LODGroup>();
        lod.SetLODs(new[] { new LOD(height, new[] { r }) });
        lod.localReferencePoint = b.center;
        lod.size = size;
    }

    /// <summary>A dressing material from Resources/TestDrive/Props, or a URP Lit stand-in.</summary>
    public static Material Prop(string name, Color colour, float metallic, float smoothness)
    {
        if (cache.TryGetValue(name, out Material m) && m != null) return m;
        m = Resources.Load<Material>("TestDrive/Props/" + name);
        if (m == null)
        {
            m = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = name + " (runtime)" };
            m.SetColor("_BaseColor", colour);
            m.SetFloat("_Metallic", metallic);
            m.SetFloat("_Smoothness", smoothness);
        }
        cache[name] = m;
        return m;
    }
}

/// <summary>
/// Street dressing for the test drive city, built once the city is installed (<see cref="TestDriveCity.Installed"/>; the
/// signals are dressed earlier, at <see cref="TestDriveCity.PreInstall"/>, by <see cref="TestDriveSignalDressing"/>):
/// - modelled props in place of the city's primitives: lathe fire hydrants, dumpsters with lids, fork pockets and casters,
///   rebuilt bus shelters (round posts, sloped roof with a fascia, framed glass, an ad lightbox, a slatted bench, the BUS sign);
/// - new props: bollards at the junction corners, parking meters along the shop frontages of the avenue and the south
///   street, bike racks by cafes and bus stops, newspaper boxes at some bus stops, planters at offices and cafes, cafe
///   tables and chalkboards, utility boxes at junction corners;
/// - signs from one atlas (Resources/TestDrive/Props/SignAtlas.png): crossed street-name blades at every junction, speed
///   limits on the avenue and Ocean Drive, no-parking plates on the shopping streets, crossing warnings before mid-block
///   crosswalks;
/// - wooden utility poles with crossarms, insulators, transformer cans and sagging cables on the outer streets, the south
///   street and the service lanes;
/// - greenery (<see cref="TestDriveTrees.DressStreetTrees"/>): tree size, turn and leaf tint varied, gaps and shifts in long
///   rows, hedges, tree grates, and canopy shade blobs on the Quest.
/// Placement: deterministic (position hashes), only where <see cref="TestDriveCity.Free"/> and not on a walk line (1.2 m),
/// never on a carriageway (6.6 m from a centre line), never within 2 m of a shop door; rejected spots are counted and
/// logged. The procedural pieces are merged per material and per 40 m cell, then the whole 'Street Dressing' root is
/// static-batched. On the Quest: fewer segments, no shadows, no glTF models except the chalkboards.
/// </summary>
public static class TestDriveStreetDressing
{
    public const float Cell = 40f;
    public static double LastMs { get; private set; }
    public static int Placed { get; private set; }
    public static int AuditFailures { get; private set; }

    private static readonly Dictionary<string, int> rejected = new Dictionary<string, int>();
    private static readonly Dictionary<string, int> counts = new Dictionary<string, int>();
    private static readonly List<Vector3> taken = new List<Vector3>();   // xz, w: radius in y
    private static readonly List<(Vector3 p, string what)> placedAt = new List<(Vector3, string)>();
    private static bool quest;
    private static Transform root;
    private static TestDriveDressingBatches batches;

    // Sign atlas rectangles (u0, v0, u1, v1), from the atlas generator.
    private static readonly Dictionary<string, Vector4> Atlas = new Dictionary<string, Vector4>
    {
        { "blade_OCEAN DR", new Vector4(0.00146f, 0.83691f, 0.37354f, 0.99707f) },
        { "blade_HARBOR ST", new Vector4(0.00146f, 0.67090f, 0.37354f, 0.83105f) },
        { "blade_MAIN AVE", new Vector4(0.00146f, 0.50488f, 0.37354f, 0.66504f) },
        { "blade_PARK ST", new Vector4(0.00146f, 0.33887f, 0.37354f, 0.49902f) },
        { "blade_W 4TH ST", new Vector4(0.00146f, 0.17285f, 0.37354f, 0.33301f) },
        { "blade_W 1ST ST", new Vector4(0.00146f, 0.00684f, 0.37354f, 0.16699f) },
        { "blade_E 1ST ST", new Vector4(0.37646f, 0.83691f, 0.74854f, 0.99707f) },
        { "blade_E 4TH ST", new Vector4(0.37646f, 0.67090f, 0.74854f, 0.83105f) },
        { "blade_BEACH ST", new Vector4(0.37646f, 0.50488f, 0.74854f, 0.66504f) },
        { "blade_ELM ST", new Vector4(0.37646f, 0.33887f, 0.74854f, 0.49902f) },
        { "blade_PINE ST", new Vector4(0.37646f, 0.17285f, 0.74854f, 0.33301f) },
        { "blade_BAY ST", new Vector4(0.37646f, 0.00684f, 0.74854f, 0.16699f) },
        { "speed", new Vector4(0.75146f, 0.61230f, 0.90479f, 0.99707f) },
        { "crossing", new Vector4(0.75146f, 0.29004f, 0.90479f, 0.59668f) },
        { "noparking", new Vector4(0.90771f, 0.72168f, 0.99854f, 0.99707f) },
        { "bus", new Vector4(0.90771f, 0.43262f, 0.99854f, 0.70801f) },
        { "oneway", new Vector4(0.75146f, 0.12012f, 0.99854f, 0.27051f) },
        { "back", new Vector4(0.75146f, 0.00293f, 0.99854f, 0.09863f) },
        { "white", new Vector4(0.90771f, 0.29004f, 0.99854f, 0.41113f) },
    };
    private static readonly string[] GenericNames = { "BEACH ST", "ELM ST", "PINE ST", "BAY ST" };

    private static Material galvanised, paint, wood, black, signs, glass, lightbox, hydrantYellow, hydrantRed, dumpsterGreen, dumpsterBlue, concrete;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void Register()
    {
        LastMs = 0;
        Placed = AuditFailures = PropCollidersAdded = 0;
        rejected.Clear();
        counts.Clear();
        taken.Clear();
        placedAt.Clear();
        root = null;
        batches = null;
        TestDriveCity.PreInstall -= OnPreInstall;
        TestDriveCity.PreInstall += OnPreInstall;
        TestDriveCity.Installed -= OnInstalled;
        TestDriveCity.Installed += OnInstalled;
    }

    /// <summary>AAC_NO_STREET_DRESSING=1 leaves the city undressed (for measuring this dressing's cost in the look shots).</summary>
    private static bool Disabled => System.Environment.GetEnvironmentVariable("AAC_NO_STREET_DRESSING") == "1";

    private static void OnPreInstall()
    {
        if (Disabled) return;
        try { TestDriveSignalDressing.Dress(); }
        catch (System.Exception e) { Debug.LogException(e); }
    }

    private static void OnInstalled(Transform cityRoot)
    {
        if (cityRoot == null || root != null || Disabled) return;
        var clock = Stopwatch.StartNew();
        quest = TestDriveCity.IsQuest;
        root = new GameObject("Street Dressing").transform;
        root.SetParent(cityRoot, false);
        batches = new TestDriveDressingBatches(quest, Cell);
        Materials();
        Physics.SyncTransforms();
        try
        {
            Hydrants();
            Dumpsters();
            BusStops();
            JunctionCorners();
            Meters();
            ShopFronts();
            RoadSigns();
            UtilityPoles();
            TestDriveTrees.DressStreetTrees(cityRoot, root, batches, quest);
        }
        catch (System.Exception e) { Debug.LogException(e); }
        // The city's primitives lose their colliders with Object.Destroy at the end of this frame: the props without one are
        // only known then, so their colliders come two frames later (TestDriveDressingColliderPass).
        root.gameObject.AddComponent<TestDriveDressingColliderPass>();
        batches.Flush(root, "Dressing", !quest);
        var statics = new List<GameObject>();
        foreach (MeshRenderer r in root.GetComponentsInChildren<MeshRenderer>(true))
        {
            MeshFilter f = r.GetComponent<MeshFilter>();
            if (f == null || f.sharedMesh == null || !f.sharedMesh.isReadable || !r.gameObject.isStatic) continue;
            statics.Add(r.gameObject);
        }
        if (statics.Count > 0) StaticBatchingUtility.Combine(statics.ToArray(), root.gameObject);
        Audit();
        clock.Stop();
        LastMs = clock.Elapsed.TotalMilliseconds;
        var parts = new System.Text.StringBuilder();
        foreach (var pair in counts) parts.Append(pair.Key).Append(' ').Append(pair.Value).Append(", ");
        var rejects = new System.Text.StringBuilder();
        int rejectedTotal = 0;
        foreach (var pair in rejected) { rejects.Append(pair.Key).Append(' ').Append(pair.Value).Append(", "); rejectedTotal += pair.Value; }
        Debug.Log("[Test Drive] Street dressing (" + (quest ? "Quest" : "PC") + "): " + parts + "in " + batches.Summary + " (" + statics.Count + " static renderers) in " +
                  LastMs.ToString("0") + " ms. Rejected spots " + rejectedTotal + ": " + rejects + "end.");
        Debug.Log("[Test Drive] Street dressing audit: " + AuditFailures + " of " + placedAt.Count + " props on a carriageway or a walk line.");
    }

    private static void Materials()
    {
        galvanised = TestDriveDressingBatches.Prop("Props_Galvanised", new Color(0.62f, 0.64f, 0.66f), 0.9f, 0.45f);
        paint = TestDriveDressingBatches.Prop("Props_SignalPaint", new Color(0.05f, 0.05f, 0.05f), 0.2f, 0.35f);
        wood = TestDriveDressingBatches.Prop("Props_WoodPole", new Color(0.24f, 0.17f, 0.12f), 0f, 0.2f);
        black = TestDriveDressingBatches.Prop("Props_BlackPlastic", new Color(0.035f, 0.035f, 0.04f), 0f, 0.3f);
        signs = TestDriveDressingBatches.Prop("Props_Signs", Color.white, 0f, 0.4f);
        if (signs.GetTexture("_BaseMap") == null)
        {
            Texture2D atlas = Resources.Load<Texture2D>("TestDrive/Props/SignAtlas");
            if (atlas != null) signs.SetTexture("_BaseMap", atlas);
        }
        glass = TestDriveDressingBatches.Prop("Props_Glass", new Color(0.75f, 0.85f, 0.9f), 0f, 0.95f);
        lightbox = TestDriveDressingBatches.Prop("Props_Lightbox", new Color(0.95f, 0.9f, 0.8f), 0f, 0.8f);
        hydrantYellow = TestDriveDressingBatches.Prop("Props_HydrantYellow", new Color(0.85f, 0.65f, 0.1f), 0f, 0.45f);
        hydrantRed = TestDriveDressingBatches.Prop("Props_HydrantRed", new Color(0.7f, 0.1f, 0.06f), 0f, 0.45f);
        dumpsterGreen = TestDriveDressingBatches.Prop("Props_DumpsterGreen", new Color(0.1f, 0.3f, 0.18f), 0.2f, 0.35f);
        dumpsterBlue = TestDriveDressingBatches.Prop("Props_DumpsterBlue", new Color(0.08f, 0.2f, 0.45f), 0.2f, 0.35f);
        if (quest)
        {
            // The headset draws fewer materials: one hydrant paint, one dumpster paint, and the signal paint for the near-black
            // plastic parts (each saves a batch wherever both would show).
            hydrantRed = hydrantYellow;
            dumpsterBlue = dumpsterGreen;
            black = paint;
        }
        concrete = Resources.Load<Material>("TestDrive/CitySurfaces/Curb_Concrete");
        if (concrete == null) concrete = TestDriveDressingBatches.Prop("Props_Concrete", new Color(0.62f, 0.61f, 0.58f), 0f, 0.15f);
        batches.NoShadow.Add(glass);
        batches.NoShadow.Add(lightbox);
        // The Quest culls the dressing's cells by distance: small props at 110 m, signs at 150 m, shelters at 160 m and the
        // utility poles at 300 m (the far cells' meters, bollards and racks would be a pixel or two there).
        batches.QuestCull = 110f;
        batches.CullFor[signs] = 150f;
        batches.CullFor[glass] = 160f;
        batches.CullFor[lightbox] = 160f;
        batches.CullFor[wood] = 300f;
    }

    // ------------------------------------------------------------------ placement rules

    private static uint Hash(Vector3 p, int salt)
    {
        unchecked
        {
            uint h = (uint)(Mathf.RoundToInt(p.x * 10f) * 73856093) ^ (uint)(Mathf.RoundToInt(p.z * 10f) * 19349663) ^ (uint)(salt * 83492791);
            h ^= h >> 13; h *= 0x5bd1e995; h ^= h >> 15;
            return h;
        }
    }

    private static float Hash01(Vector3 p, int salt) => (Hash(p, salt) & 0xffffff) / (float)0x1000000;

    private static void Count(string what, int n = 1)
    {
        counts.TryGetValue(what, out int c);
        counts[what] = c + n;
        Placed += n;
    }

    private static bool Reject(string why)
    {
        rejected.TryGetValue(why, out int c);
        rejected[why] = c + 1;
        return false;
    }

    /// <summary>Within 6.6 m (plus the prop's radius) of a street's centre line, along its length.</summary>
    public static bool OnCarriageway(Vector3 p, float radius)
    {
        foreach (TestDriveCity.Street s in TestDriveCity.Streets)
        {
            float along = s.eastWest ? p.x : p.z, lateral = s.eastWest ? p.z - s.centre : p.x - s.centre;
            if (along >= Mathf.Min(s.from, s.to) - 0.5f && along <= Mathf.Max(s.from, s.to) + 0.5f && Mathf.Abs(lateral) < 6.6f + radius) return true;
        }
        return false;
    }

    private static bool NearDoor(Vector3 p, float d)
    {
        foreach (TestDriveCity.ShopDoor door in TestDriveCity.ShopDoors)
            if (new Vector2(door.position.x - p.x, door.position.z - p.z).sqrMagnitude < d * d) return true;
        return false;
    }

    private static bool Taken(Vector3 p, float r)
    {
        foreach (Vector3 t in taken)
        {
            float d = r + t.y;
            if (new Vector2(t.x - p.x, t.z - p.z).sqrMagnitude < d * d) return true;
        }
        return false;
    }

    /// <summary>The placement rules for a prop of radius r at p (y ignored): no carriageway, no walk line, no shop door
    /// within 2 m, none of this dressing's props, and <see cref="TestDriveCity.Free"/>.</summary>
    private static bool Ok(Vector3 p, float r, bool doorRule = true)
    {
        p.y = 0f;
        if (OnCarriageway(p, r)) return Reject("carriageway");
        if (TestDriveCity.OnWalkLine(p, 1.2f)) return Reject("walk line");
        if (doorRule && NearDoor(p, 2f)) return Reject("shop door");
        if (Taken(p, r)) return Reject("taken");
        if (!TestDriveCity.Free(p, r)) return Reject("solid");
        return true;
    }

    private static void Take(Vector3 p, float r, string what)
    {
        taken.Add(new Vector3(p.x, r, p.z));
        placedAt.Add((p, what));
    }

    /// <summary>Ground height and the ground collider's name under p.</summary>
    private static float Ground(Vector3 p, out string name)
    {
        name = "";
        if (Physics.Raycast(new Vector3(p.x, 4f, p.z), Vector3.down, out RaycastHit hit, 8f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
        {
            name = hit.collider.name;
            return hit.point.y < 1f ? hit.point.y : 0.055f;
        }
        return 0f;
    }

    private static bool Paved(string n) => n.Contains("Sidewalk") || n.Contains("Plaza") || n.Contains("Paving") || n.Contains("Promenade");

    private static Vector3 StreetPoint(TestDriveCity.Street s, float along, float lateral) =>
        s.eastWest ? new Vector3(along, 0f, s.centre + lateral) : new Vector3(s.centre + lateral, 0f, along);

    /// <summary>A yaw that turns local +z towards the road from a spot on side <paramref name="side"/> of the street.</summary>
    private static Quaternion FacingRoad(TestDriveCity.Street s, int side) =>
        Quaternion.LookRotation(s.eastWest ? new Vector3(0f, 0f, -side) : new Vector3(-side, 0f, 0f), Vector3.up);

    private static bool NearJunction(TestDriveCity.Street s, float along, float d)
    {
        foreach (Vector2 j in TestDriveCity.Junctions)
        {
            Vector2 p = s.eastWest ? new Vector2(along, s.centre) : new Vector2(s.centre, along);
            if ((p - j).sqrMagnitude < d * d) return true;
        }
        return false;
    }

    private static TestDriveMeshBuilder B(Material m, Vector3 at, Matrix4x4 world) => batches.At(m, at, world);

    private static Matrix4x4 TRS(Vector3 p, Quaternion q) => Matrix4x4.TRS(p, q, Vector3.one);

    private static void AddCapsule(string name, Vector3 at, Quaternion rotation, Vector3 centre, float radius, float height)
    {
        var go = new GameObject(name);
        go.transform.SetParent(root, false);
        go.transform.SetPositionAndRotation(at, rotation);
        CapsuleCollider c = go.AddComponent<CapsuleCollider>();
        c.center = centre;
        c.radius = radius;
        c.height = height;
        go.isStatic = true;
    }

    private static void AddBox(string name, Vector3 at, Quaternion rotation, Vector3 centre, Vector3 size)
    {
        var go = new GameObject(name);
        go.transform.SetParent(root, false);
        go.transform.SetPositionAndRotation(at, rotation);
        BoxCollider c = go.AddComponent<BoxCollider>();
        c.center = centre;
        c.size = size;
        go.isStatic = true;
    }

    /// <summary>A box collider round a model prop's own mesh (its object space), so a car stops on it.</summary>
    private static void Solid(GameObject go)
    {
        if (go == null) return;
        MeshFilter f = go.GetComponent<MeshFilter>();
        if (f == null || f.sharedMesh == null) return;
        BoxCollider c = go.AddComponent<BoxCollider>();
        Bounds b = f.sharedMesh.bounds;
        c.center = b.center;
        c.size = Vector3.Max(b.size, Vector3.one * 0.05f);
    }

    private static void HideRenderers(Transform t)
    {
        foreach (Renderer r in t.GetComponentsInChildren<Renderer>(true)) r.enabled = false;
    }

    // ------------------------------------------------------------------ hydrants and dumpsters

    private static void Hydrants()
    {
        foreach (Transform t in Object.FindObjectsByType<Transform>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            if (t.name != "Fire Hydrant") continue;
            HideRenderers(t);
            Vector3 p = t.position;
            float y = Ground(p, out _);
            // Red on some streets, yellow on others (by the nearest street's position).
            float streetKey = Mathf.Round(Mathf.Abs(p.z) < 140f && Mathf.Abs(p.x) > 300f ? p.x : p.z);
            Material m = Hash01(new Vector3(streetKey, 0f, 0f), 3) < 0.4f ? hydrantRed : hydrantYellow;
            Quaternion yaw = Quaternion.Euler(0f, Hash01(p, 5) * 360f, 0f);
            Vector3 at = new Vector3(p.x, y, p.z);
            TestDriveStreetMeshes.Hydrant(B(m, at, TRS(at, yaw)));
            if (t.GetComponent<Collider>() == null)
            {
                CapsuleCollider c = t.gameObject.AddComponent<CapsuleCollider>();
                c.center = new Vector3(0f, 0.36f - (p.y - y), 0f);
                c.radius = 0.16f;
                c.height = 0.72f;
            }
            Take(at, 0.25f, "hydrant");
            Count("hydrants");
        }
    }

    private static void Dumpsters()
    {
        Mesh bag = quest ? null : Resources.Load<Mesh>("TestDrive/Props/Mesh_trashbag");
        Material bagMat = bag != null ? TestDriveDressingBatches.Prop("Props_trashbag", new Color(0.05f, 0.05f, 0.06f), 0f, 0.5f) : null;
        foreach (Transform t in Object.FindObjectsByType<Transform>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            if (t.name != "Dumpster") continue;
            foreach (Renderer r in t.GetComponentsInChildren<Renderer>(true)) r.enabled = false;
            Vector3 p = t.position;
            float y = Ground(p, out _);
            Vector3 at = new Vector3(p.x, y, p.z);
            Matrix4x4 m = TRS(at, t.rotation);
            Material body = Hash01(p, 7) < 0.35f ? dumpsterBlue : dumpsterGreen;
            TestDriveStreetMeshes.DumpsterBody(B(body, at, m));
            TestDriveStreetMeshes.DumpsterLids(B(black, at, m));
            TestDriveStreetMeshes.Casters(B(black, at, m));
            Take(at, 1.1f, "dumpster");
            Count("dumpsters");
            if (bag == null || Hash01(p, 8) >= 0.4f) continue;
            int bags = 1 + (int)(Hash01(p, 9) * 3f);
            for (int i = 0; i < bags; i++)
            {
                Vector3 local = new Vector3((i % 2 == 0 ? 1.35f : -1.35f) + (i / 2) * 0.1f, 0f, -0.25f + i * 0.35f);
                Vector3 w = t.TransformPoint(local);
                w.y = y;
                if (!TestDriveCity.Free(w, 0.25f) || OnCarriageway(w, 0.3f) || TestDriveCity.OnWalkLine(w, 1.2f)) { Reject("trash bag"); continue; }
                Model(bag, new[] { bagMat }, w, Quaternion.Euler(0f, Hash01(w, 2) * 360f, 0f), 0.9f + Hash01(w, 4) * 0.25f, 0.02f, "Trash Bag");
                Count("trash bags");
            }
        }
    }

    /// <summary>A glTF prop as its own static renderer (desktop props with a cull size); scale 1 keeps the model's size.</summary>
    private static GameObject Model(Mesh mesh, Material[] materials, Vector3 at, Quaternion rotation, float scale, float cull, string name)
    {
        var go = new GameObject(name);
        go.transform.SetParent(root, false);
        go.transform.SetPositionAndRotation(at, rotation);
        go.transform.localScale = Vector3.one * scale;
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        MeshRenderer r = go.AddComponent<MeshRenderer>();
        r.sharedMaterials = materials;
        r.shadowCastingMode = quest ? ShadowCastingMode.Off : ShadowCastingMode.On;
        go.isStatic = true;
        if (cull > 0f)
        {
            LODGroup lod = go.AddComponent<LODGroup>();
            lod.SetLODs(new[] { new LOD(cull, new Renderer[] { r }) });
            lod.RecalculateBounds();
        }
        Take(at, mesh.bounds.extents.x * scale * 0.8f, name);
        return go;
    }

    private static Material[] ModelMaterials(string[] stems)
    {
        var list = new Material[stems.Length];
        for (int i = 0; i < stems.Length; i++) list[i] = TestDriveDressingBatches.Prop("Props_" + stems[i], new Color(0.4f, 0.4f, 0.4f), 0f, 0.4f);
        return list;
    }

    // ------------------------------------------------------------------ bus stops

    private static void BusStops()
    {
        foreach (Transform t in Object.FindObjectsByType<Transform>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            if (t.name != "Bus Stop") continue;
            foreach (Transform c in t)
            {
                string n = c.name;
                if (n.StartsWith("Shelter ", System.StringComparison.Ordinal) || n == "Bus Stop Sign" || n == "Bus Stop Pole" || n == "Bin Label")
                    foreach (Renderer r in c.GetComponentsInChildren<Renderer>(true)) r.enabled = false;
                // The old bench's slab collider sat 8 cm above the new bench; the new bench has its own.
                if (n == "Shelter Bench")
                    foreach (Collider k in c.GetComponentsInChildren<Collider>(true)) k.enabled = false;
            }
            Vector3 p = t.position;
            float y = Ground(p, out _);
            Vector3 at = new Vector3(p.x, y, p.z);
            Matrix4x4 m = TRS(at, t.rotation);
            Shelter(at, m);
            Take(at, 2.0f, "bus shelter");
            AddBox("Bus Shelter Collider", at, t.rotation, new Vector3(0f, 1.1f, -0.62f), new Vector3(3.4f, 2.0f, 0.12f));
            AddBox("Bus Shelter Collider", at, t.rotation, new Vector3(1.78f, 1.05f, 0f), new Vector3(0.16f, 1.9f, 1.35f));
            // The front posts, the bench and the BUS sign's pole stop a car too.
            foreach (float x in new[] { -1.65f, 1.65f })
                AddCapsule("Bus Shelter Post", at + t.rotation * new Vector3(x, 0f, 0.62f), Quaternion.identity, new Vector3(0f, 1.21f, 0f), 0.05f, 2.42f);
            AddCapsule("Bus Stop Pole", at + t.rotation * new Vector3(-2.1f, 0f, 0.6f), Quaternion.identity, new Vector3(0f, 1.45f, 0f), 0.05f, 2.9f);
            AddBox("Bus Shelter Bench", at, t.rotation, new Vector3(0f, ShelterSeatTop * 0.5f, ShelterSeatBack + ShelterSeatDepth * 0.5f),
                new Vector3(2.4f, ShelterSeatTop, ShelterSeatDepth));
            // The seat for the bench sitters: the rebuilt bench, lower and further back than the city's slab.
            TestDriveCity.RemoveSeatsNear(at, 2f);
            TestDriveCity.Seats.Add(new TestDriveCity.Seat
            {
                back = at + t.rotation * new Vector3(0f, ShelterSeatTop, ShelterSeatBack), facing = Flat(t.forward), along = Flat(t.right),
                halfLength = 1.15f, depth = ShelterSeatDepth, groundY = y, backRestLean = -1f, kind = "bus shelter"
            });
            Count("bus shelters");
            // Bike racks beside the stop (along the sidewalk) and, at about a third of the stops, newspaper boxes.
            Vector3 along = t.right;
            RackGroup(at + along * 4.2f, t.rotation, along);
            if (Hash01(at, 21) < 0.3f) NewsBoxes(at - along * 2.9f + t.forward * -0.3f, t.rotation, along, 2 + (int)(Hash01(at, 22) * 2f));
        }
    }

    // The shelter bench (local to the stop): slats 0.45 m up, 25 mm thick, from z -0.5325 to -0.2125.
    private const float ShelterSeatTop = 0.4625f, ShelterSeatBack = -0.5325f, ShelterSeatDepth = 0.32f;

    private static Vector3 Flat(Vector3 v)
    {
        v.y = 0f;
        return v.sqrMagnitude > 1e-8f ? v.normalized : Vector3.forward;
    }

    private static void Shelter(Vector3 at, Matrix4x4 m)
    {
        // Four round posts (16 sides, 0.08 m), front posts lower so the roof slopes to the back.
        TestDriveMeshBuilder frame = B(paint, at, m);
        foreach (float x in new[] { -1.65f, 1.65f })
        {
            frame.M = batches.Local(at) * m * Matrix4x4.Translate(new Vector3(x, 0f, -0.62f));
            TestDriveStreetMeshes.Post(frame, 2.52f, 0.04f, 16);
            frame.M = batches.Local(at) * m * Matrix4x4.Translate(new Vector3(x, 0f, 0.62f));
            TestDriveStreetMeshes.Post(frame, 2.42f, 0.04f, 16);
        }
        // Roof: a slab sloping 4 degrees towards the road, with a fascia at the front.
        frame.M = batches.Local(at) * m * Matrix4x4.TRS(new Vector3(0f, 2.5f, 0f), Quaternion.Euler(4f, 0f, 0f), Vector3.one);
        frame.BevelBox(new Vector3(0f, 0.03f, 0f), new Vector3(3.8f, 0.06f, 1.75f), 0.02f);
        frame.Box(new Vector3(0f, -0.04f, 0.86f), new Vector3(3.8f, 0.18f, 0.04f));
        frame.M = batches.Local(at) * m;
        // Glass frames: rails on the back and the side panel.
        frame.Box(new Vector3(0f, 0.16f, -0.62f), new Vector3(3.3f, 0.05f, 0.05f));
        frame.Box(new Vector3(0f, 2.05f, -0.62f), new Vector3(3.3f, 0.05f, 0.05f));
        frame.Box(new Vector3(-1.65f, 0.16f, 0f), new Vector3(0.05f, 0.05f, 1.24f));
        frame.Box(new Vector3(-1.65f, 2.05f, 0f), new Vector3(0.05f, 0.05f, 1.24f));
        // Glass: the back and one side.
        TestDriveMeshBuilder g = B(glass, at, m);
        g.Box(new Vector3(0f, 1.1f, -0.62f), new Vector3(3.22f, 1.84f, 0.012f));
        g.Box(new Vector3(-1.65f, 1.1f, 0f), new Vector3(0.012f, 1.84f, 1.16f));
        // Ad lightbox at the other end: a dark case, posters on both faces (1.2 x 1.8).
        frame.BevelBox(new Vector3(1.78f, 1.05f, 0f), new Vector3(0.14f, 1.95f, 1.32f), 0.02f);
        TestDriveMeshBuilder ad = B(lightbox, at, m);
        ad.M = batches.Local(at) * m * Matrix4x4.TRS(new Vector3(1.78f, 1.05f, 0f), Quaternion.Euler(0f, 90f, 0f), Vector3.one);
        Vector4 poster = new Vector4(0.02f, 0.05f, 0.48f, 0.95f);
        ad.SignPanel(Vector3.zero, 1.2f, 1.8f, 0.15f, poster, new Vector4(0.52f, 0.05f, 0.98f, 0.95f), new Vector4(0f, 0f, 0.01f, 0.01f));
        // Perforated bench: three slats on two brackets, metal.
        TestDriveMeshBuilder bench = B(galvanised, at, m);
        for (int i = 0; i < 4; i++) bench.Box(new Vector3(0f, 0.45f, -0.5f + i * 0.085f), new Vector3(2.4f, 0.025f, 0.065f));
        foreach (float x in new[] { -1.0f, 1.0f })
        {
            bench.Box(new Vector3(x, 0.22f, -0.38f), new Vector3(0.05f, 0.44f, 0.05f));
            bench.Box(new Vector3(x, 0.43f, -0.38f), new Vector3(0.05f, 0.03f, 0.36f));
        }
        // BUS sign on its own pole at the kerb end, both faces towards the traffic.
        TestDriveMeshBuilder pole = B(galvanised, at, m);
        pole.M = batches.Local(at) * m * Matrix4x4.Translate(new Vector3(-2.1f, 0f, 0.6f));
        TestDriveStreetMeshes.Post(pole, 2.9f, 0.03f, 8);
        TestDriveMeshBuilder sign = B(signs, at, m);
        sign.M = batches.Local(at) * m * Matrix4x4.TRS(new Vector3(-2.1f, 2.45f, 0.6f), Quaternion.Euler(0f, 90f, 0f), Vector3.one);
        sign.SignPanel(new Vector3(0f, 0f, 0.045f), 0.4f, 0.6f, 0.02f, Atlas["bus"], Atlas["bus"], Atlas["back"]);
    }

    private static void RackGroup(Vector3 start, Quaternion rotation, Vector3 along)
    {
        int made = 0;
        for (int i = 0; i < 3; i++)
        {
            Vector3 p = start + along * (i * 0.95f);
            if (!Ok(p, 0.4f)) continue;
            p.y = Ground(p, out _);
            // The U stands along the sidewalk (bikes lean on it lengthwise), so the walking width stays clear.
            Quaternion q = rotation * Quaternion.Euler(0f, 0f, 0f);
            TestDriveStreetMeshes.BikeRack(B(galvanised, p, TRS(p, q)));
            AddBox("Bike Rack", p, q, new Vector3(0f, 0.44f, 0f), new Vector3(0.76f, 0.88f, 0.06f));
            Take(p, 0.4f, "bike rack");
            made++;
        }
        if (made > 0) Count("bike racks", made);
    }

    private static void NewsBoxes(Vector3 start, Quaternion rotation, Vector3 along, int n)
    {
        Material[] colours = { hydrantRed, dumpsterBlue, hydrantYellow };
        for (int i = 0; i < n; i++)
        {
            Vector3 p = start - along * (i * 0.55f);
            if (!Ok(p, 0.28f)) continue;
            p.y = Ground(p, out _);
            Matrix4x4 m = TRS(p, rotation * Quaternion.Euler(0f, Hash01(p, 3) * 8f - 4f, 0f));
            TestDriveStreetMeshes.NewsBoxBody(B(colours[(int)(Hash01(p, 31) * 3f) % 3], p, m));
            TestDriveStreetMeshes.NewsBoxFrame(B(black, p, m));
            AddBox("Newspaper Box", p, m.rotation, new Vector3(0f, 0.49f, 0f), new Vector3(0.47f, 0.98f, 0.44f));
            Take(p, 0.28f, "newspaper box");
            Count("newspaper boxes");
        }
    }

    // ------------------------------------------------------------------ junction corners

    private static TestDriveCity.Street? StreetThrough(Vector2 j, bool eastWest)
    {
        foreach (TestDriveCity.Street s in TestDriveCity.Streets)
        {
            if (s.eastWest != eastWest) continue;
            float along = eastWest ? j.x : j.y, centre = eastWest ? j.y : j.x;
            if (Mathf.Abs(centre - s.centre) < 1f && along >= Mathf.Min(s.from, s.to) - 7f && along <= Mathf.Max(s.from, s.to) + 7f) return s;
        }
        return null;
    }

    private static string StreetName(TestDriveCity.Street s)
    {
        float c = s.centre;
        if (s.eastWest)
        {
            if (Mathf.Abs(c - TestDriveCity.OceanZ) < 1f) return "OCEAN DR";
            if (Mathf.Abs(c + 47f) < 1f) return "HARBOR ST";
            if (Mathf.Abs(c - 60f) < 1f) return "MAIN AVE";
            if (Mathf.Abs(c - 118f) < 1f) return "PARK ST";
        }
        else
        {
            if (Mathf.Abs(c + 320f) < 1f) return "W 4TH ST";
            if (Mathf.Abs(c + 96f) < 1f) return "W 1ST ST";
            if (Mathf.Abs(c - 96f) < 1f) return "E 1ST ST";
            if (Mathf.Abs(c - 320f) < 1f) return "E 4TH ST";
        }
        return GenericNames[(int)(Hash01(new Vector3(c, 0f, s.eastWest ? 1f : 2f), 11) * GenericNames.Length) % GenericNames.Length];
    }

    private static void JunctionCorners()
    {
        var masts = new List<Transform>();
        foreach (Transform t in Object.FindObjectsByType<Transform>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            if (t.name == "Signal Mast") masts.Add(t);
        Mesh[] boxes = quest ? null : new[] { Resources.Load<Mesh>("TestDrive/Props/Mesh_utility_box_01"), Resources.Load<Mesh>("TestDrive/Props/Mesh_utility_box_02") };
        foreach (Vector2 j in TestDriveCity.Junctions)
        {
            TestDriveCity.Street? ew = StreetThrough(j, true), ns = StreetThrough(j, false);
            if (ew == null || ns == null) continue;
            Vector3 centre = new Vector3(j.x, 0f, j.y);
            // Corners in a fixed order turned by the junction's hash; the first paved one gets the street names.
            int start = (int)(Hash01(centre, 1) * 4f);
            bool named = false;
            for (int k = 0; k < 4; k++)
            {
                int corner = (start + k) % 4;
                int sx = corner == 0 || corner == 3 ? 1 : -1, sz = corner < 2 ? 1 : -1;
                Vector3 inside = new Vector3(j.x + sx * 10f, 0f, j.y + sz * 10f);
                Ground(inside, out string groundName);
                if (!Paved(groundName)) continue;
                Bollards(j, sx, sz);
                if (!named) named = NameSign(j, sx, sz, ew.Value, ns.Value, masts);
                if (Hash01(centre + new Vector3(sx, 0f, sz), 41) < 0.5f) UtilityBox(j, sx, sz, boxes);
            }
        }
    }

    private static void Bollards(Vector2 j, int sx, int sz)
    {
        // The corner's paving is the end of the north-south sidewalk (9.8-13.8 m off the north-south centre line), which
        // runs up to the east-west curb (6.8 m): two pairs, 1.4 m apart, just behind that curb at both edges of the
        // sidewalk's end, so the crossing between them keeps 3 m clear.
        int made = 0;
        for (int i = 0; i < 4; i++)
        {
            float lx = i < 2 ? 10.15f : 13.45f, lz = i % 2 == 0 ? 7.25f : 8.65f;
            Vector3 p = new Vector3(j.x + sx * lx, 0f, j.y + sz * lz);
            if (!Ok(p, 0.13f)) continue;
            p.y = Ground(p, out string g);
            if (!Paved(g)) { Reject("bollard off the paving"); continue; }
            TestDriveStreetMeshes.Bollard(B(galvanised, p, TRS(p, Quaternion.identity)));
            AddCapsule("Bollard", p, Quaternion.identity, new Vector3(0f, 0.45f, 0f), 0.1f, 0.9f);
            Take(p, 0.13f, "bollard");
            made++;
        }
        if (made > 0) Count("bollards", made);
    }

    private static bool NameSign(Vector2 j, int sx, int sz, TestDriveCity.Street ew, TestDriveCity.Street ns, List<Transform> masts)
    {
        Vector3 p = new Vector3(j.x + sx * 8.4f, 0f, j.y + sz * 8.4f);
        // A signal mast within 3 m carries the blades instead of a post.
        Transform mast = null;
        foreach (Transform t in masts)
            if (new Vector2(t.position.x - p.x, t.position.z - p.z).sqrMagnitude < 9f) { mast = t; break; }
        float y;
        float bladeY0 = 3.4f, bladeY1 = 3.62f;
        if (mast != null)
        {
            p = new Vector3(mast.position.x, 0f, mast.position.z);
            y = Ground(p, out _);
            bladeY0 = 3.9f;
            bladeY1 = 4.12f;
        }
        else
        {
            if (!Ok(p, 0.25f)) return false;
            y = Ground(p, out _);
            p.y = y;
            TestDriveMeshBuilder post = B(galvanised, p, TRS(p, Quaternion.identity));
            TestDriveStreetMeshes.Post(post, 3.8f, 0.03f, 8);
            AddCapsule("Street Name Post", p, Quaternion.identity, new Vector3(0f, 1.9f, 0f), 0.05f, 3.8f);
            Take(p, 0.25f, "street name post");
        }
        p.y = y;
        float r = mast != null ? 0.12f : 0.035f;
        // The blade naming the east-west street runs along x (read from the north-south street), and the other along z.
        TestDriveMeshBuilder s = B(signs, p, TRS(p, Quaternion.identity));
        s.M = batches.Local(p) * TRS(p + new Vector3(0f, bladeY0, 0f), Quaternion.Euler(0f, 0f, 0f)) * Matrix4x4.Translate(new Vector3(-sx * 0.0f, 0f, sz * (r + 0.012f)));
        Blade(s, StreetName(ew));
        s.M = batches.Local(p) * TRS(p + new Vector3(0f, bladeY1, 0f), Quaternion.Euler(0f, 90f, 0f)) * Matrix4x4.Translate(new Vector3(0f, 0f, -sx * (r + 0.012f)));
        Blade(s, StreetName(ns));
        Count("street name signs");
        return true;
    }

    private static void Blade(TestDriveMeshBuilder b, string name)
    {
        if (!Atlas.TryGetValue("blade_" + name, out Vector4 rect)) rect = Atlas["blade_BAY ST"];
        b.SignPanel(Vector3.zero, 0.9f, 0.2f, 0.022f, rect, rect, Atlas["back"]);
    }

    private static void UtilityBox(Vector2 j, int sx, int sz, Mesh[] models)
    {
        // On the east-west street's sidewalk just past the corner, 13 m from its centre line, backed to the buildings.
        Vector3 p = new Vector3(j.x + sx * 16f, 0f, j.y + sz * 13f);
        if (!Ok(p, 0.45f)) return;
        Ground(p, out string g);
        if (!Paved(g)) { Reject("utility box off the sidewalk"); return; }
        p.y = Ground(p, out _);
        Quaternion q = Quaternion.LookRotation(new Vector3(0f, 0f, -sz), Vector3.up);
        int pick = Hash01(p, 43) < 0.5f ? 0 : 1;
        Mesh mesh = models != null ? models[pick] : null;
        if (mesh != null)
        {
            string id = pick == 0 ? "utility_box_01" : "utility_box_02";
            Model(mesh, ModelMaterials(new[] { id }), p, q, 1f, 0.015f, "Utility Box");
        }
        else
        {
            TestDriveMeshBuilder b = B(galvanised, p, TRS(p, q));
            b.BevelBox(new Vector3(0f, 0.58f, 0f), new Vector3(0.62f, 1.1f, 0.42f), 0.03f);
            b.BevelBox(new Vector3(0f, 0.04f, 0f), new Vector3(0.7f, 0.08f, 0.5f), 0.01f);
            Take(p, 0.45f, "utility box");
        }
        AddBox("Utility Box", p, q, new Vector3(0f, 0.56f, 0f), new Vector3(0.62f, 1.12f, 0.45f));
        Count("utility boxes");
    }

    // ------------------------------------------------------------------ meters, cafes, planters

    private static bool ShopsOnSide(TestDriveCity.Street s, float along, int side, float reach)
    {
        foreach (TestDriveCity.ShopDoor d in TestDriveCity.ShopDoors)
        {
            float a = s.eastWest ? d.position.x : d.position.z, lat = s.eastWest ? d.position.z - s.centre : d.position.x - s.centre;
            if (Mathf.Sign(lat) == side && Mathf.Abs(lat) < 16f && Mathf.Abs(a - along) < reach) return true;
        }
        return false;
    }

    /// <summary>The avenue, the south street and Ocean Drive (its shop side) have parking meters; the others no-parking plates.</summary>
    private static bool MeterStreet(TestDriveCity.Street s) =>
        s.eastWest && (Mathf.Abs(s.centre - 60f) < 1f || Mathf.Abs(s.centre + 47f) < 1f || Mathf.Abs(s.centre - TestDriveCity.OceanZ) < 1f);

    private static void Meters()
    {
        foreach (TestDriveCity.Street s in TestDriveCity.Streets)
        {
            if (!MeterStreet(s)) continue;
            float lo = Mathf.Min(s.from, s.to), hi = Mathf.Max(s.from, s.to);
            foreach (int side in new[] { -1, 1 })
            {
                for (float a = lo + 8f; a < hi - 8f; a += 8f + Hash01(new Vector3(a, 0f, s.centre * side), 51) * 2f)
                {
                    if (NearJunction(s, a, 15f) || !ShopsOnSide(s, a, side, 14f)) continue;
                    Vector3 p = StreetPoint(s, a, side * 10.1f);
                    if (!Ok(p, 0.2f)) continue;
                    p.y = Ground(p, out _);
                    Matrix4x4 m = TRS(p, FacingRoad(s, side));
                    TestDriveStreetMeshes.MeterPost(B(galvanised, p, m));
                    TestDriveStreetMeshes.MeterHead(B(paint, p, m));
                    TestDriveStreetMeshes.MeterFace(B(signs, p, m), Atlas["white"], Atlas["back"]);
                    AddCapsule("Parking Meter", p, Quaternion.identity, new Vector3(0f, 0.7f, 0f), 0.08f, 1.4f);
                    Take(p, 0.2f, "parking meter");
                    Count("parking meters");
                }
            }
        }
    }

    private static void ShopFronts()
    {
        Mesh chalk = Resources.Load<Mesh>("TestDrive/Props/Mesh_standing_chalkboard_01");
        Mesh tables = quest ? null : Resources.Load<Mesh>("TestDrive/Props/Mesh_outdoor_table_chair_set_01");
        Mesh planter = quest ? null : Resources.Load<Mesh>("TestDrive/Props/Mesh_planter_box_01");
        Material[] chalkMats = ModelMaterials(new[] { "standing_chalkboard_01_frame", "standing_chalkboard_01_board" });
        Material[] tableMats = ModelMaterials(new[] { "outdoor_table_chair_set_01_chair", "outdoor_table_chair_set_01_table" });
        Material[] planterMats = ModelMaterials(new[] { "planter_box_01" });
        Material leaves = TestDriveTrees.HedgeLeaves();
        int cafes = 0;
        foreach (TestDriveCity.ShopDoor door in TestDriveCity.ShopDoors)
        {
            Vector3 inward = door.inward;
            inward.y = 0f;
            if (inward.sqrMagnitude < 1e-4f) continue;
            inward.Normalize();
            Vector3 along = Vector3.Cross(Vector3.up, inward);
            Vector3 facade = door.position + inward * 1.3f;
            Quaternion outward = Quaternion.LookRotation(-inward, Vector3.up);
            bool cafe = door.kind == "cafe" || door.kind == "bakery";
            if (cafe)
            {
                cafes++;
                // A chalkboard beside the door, 0.45 m off the facade, on both platforms.
                foreach (int s in new[] { 1, -1 })
                {
                    Vector3 p = facade - inward * 0.45f + along * (s * 1.5f);
                    if (!Ok(p, 0.3f, false)) continue;
                    p.y = Ground(p, out _);
                    if (chalk != null) Solid(Model(chalk, chalkMats, p, outward * Quaternion.Euler(0f, 90f + (Hash01(p, 61) - 0.5f) * 30f, 0f), 1f, quest ? 0.03f : 0.012f, "Cafe Chalkboard"));
                    Count("chalkboards");
                    break;
                }
                // Up to two table sets along the facade where the sidewalk stays 1.5 m clear to the kerb.
                if (tables != null)
                {
                    int made = 0;
                    foreach (float off in new[] { 3.3f, -3.3f, 5.6f, -5.6f })
                    {
                        if (made >= 2) break;
                        // The set (table and two chairs, 1.72 m long) lies along the facade, 0.6 m off it.
                        Vector3 p = facade - inward * 0.6f + along * off;
                        if (!Ok(p, 0.5f, true)) continue;
                        if (!KerbClear(p, 0.45f)) { Reject("cafe tables (walking width)"); continue; }
                        p.y = Ground(p, out _);
                        Solid(Model(tables, tableMats, p, outward * Quaternion.Euler(0f, 90f + Hash01(p, 62) * 16f - 8f, 0f), 1f, 0.03f, "Cafe Table Set"));
                        Count("cafe table sets");
                        made++;
                    }
                }
            }
            if (cafe || door.kind == "office")
            {
                // Two planters either side of the entrance, against the facade.
                foreach (int s in new[] { 1, -1 })
                {
                    Vector3 p = facade - inward * 0.45f + along * (s * (cafe ? 2.6f : 2.2f));
                    if (!Ok(p, 0.45f, false)) continue;
                    p.y = Ground(p, out _);
                    if (planter != null)
                    {
                        float size = Mathf.Max(planter.bounds.size.x, planter.bounds.size.z);
                        Solid(Model(planter, planterMats, p, outward * Quaternion.Euler(0f, 90f, 0f), size > 0.01f ? 1.0f / size : 1f, 0.02f, "Planter"));
                    }
                    else
                    {
                        PlanterBox(p, outward * Quaternion.Euler(0f, 90f, 0f), leaves);
                        AddBox("Planter", p, outward * Quaternion.Euler(0f, 90f, 0f), new Vector3(0f, 0.25f, 0f), new Vector3(0.9f, 0.5f, 0.45f));
                    }
                    Count("planters");
                }
            }
            if (cafe && cafes % 2 == 1 && NearestStreet(door.position, out TestDriveCity.Street st, out float lat) && Mathf.Abs(lat) < 16f)
            {
                // Kerb side of the sidewalk, a few metres along from the door, the U along the street.
                float a = (st.eastWest ? door.position.x : door.position.z) + 6.5f;
                int side = lat > 0f ? 1 : -1;
                Vector3 dirAlong = st.eastWest ? Vector3.right : Vector3.forward;
                RackGroup(StreetPoint(st, a, side * 10.25f), Quaternion.LookRotation(Vector3.Cross(dirAlong, Vector3.up), Vector3.up), dirAlong);
            }
        }
    }

    /// <summary>The Quest planter: a bevelled concrete box with a few crossed shrub cards.</summary>
    private static void PlanterBox(Vector3 p, Quaternion q, Material leaves)
    {
        Matrix4x4 m = TRS(p, q);
        TestDriveMeshBuilder b = B(concrete, p, m);
        b.BevelBox(new Vector3(0f, 0.25f, 0f), new Vector3(0.9f, 0.5f, 0.45f), 0.03f);
        if (leaves == null) return;
        TestDriveMeshBuilder l = B(leaves, p, m);
        for (int i = 0; i < 3; i++)
        {
            float a = i * 60f * Mathf.Deg2Rad;
            Vector3 d = new Vector3(Mathf.Cos(a) * 0.4f, 0f, Mathf.Sin(a) * 0.2f);
            l.Quad(new Vector3(-d.x, 0.45f, -d.z), new Vector3(d.x, 0.45f, d.z), new Vector3(d.x, 1.0f, d.z), new Vector3(-d.x, 1.0f, -d.z), new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(0f, 1f));
            l.Quad(new Vector3(d.x, 0.45f, d.z), new Vector3(-d.x, 0.45f, -d.z), new Vector3(-d.x, 1.0f, -d.z), new Vector3(d.x, 1.0f, d.z), new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(0f, 1f));
        }
    }

    private static bool NearestStreet(Vector3 p, out TestDriveCity.Street street, out float lateral)
    {
        float best = float.MaxValue;
        street = default;
        lateral = 0f;
        foreach (TestDriveCity.Street s in TestDriveCity.Streets)
        {
            float along = s.eastWest ? p.x : p.z, lat = s.eastWest ? p.z - s.centre : p.x - s.centre;
            if (along < Mathf.Min(s.from, s.to) - 2f || along > Mathf.Max(s.from, s.to) + 2f || Mathf.Abs(lat) >= best) continue;
            best = Mathf.Abs(lat);
            street = s;
            lateral = lat;
        }
        return best < float.MaxValue;
    }

    /// <summary>A sidewalk prop of radius r at p leaves 1.5 m clear between it and the kerb (9.8 m from the nearest street's centre line).</summary>
    private static bool KerbClear(Vector3 p, float r)
    {
        float best = float.MaxValue, lateral = 0f;
        foreach (TestDriveCity.Street s in TestDriveCity.Streets)
        {
            float along = s.eastWest ? p.x : p.z, lat = s.eastWest ? p.z - s.centre : p.x - s.centre;
            if (along < Mathf.Min(s.from, s.to) - 2f || along > Mathf.Max(s.from, s.to) + 2f) continue;
            if (Mathf.Abs(lat) < best) { best = Mathf.Abs(lat); lateral = lat; }
        }
        if (best == float.MaxValue || best > 30f) return true;   // not on a street's sidewalk (a plaza)
        return Mathf.Abs(lateral) - r - 9.8f >= 1.5f;
    }

    // ------------------------------------------------------------------ road signs

    private static void SignOnPost(Vector3 p, Quaternion facing, string rect, float width, float height, float centreY, string what)
    {
        p.y = Ground(p, out _);
        TestDriveMeshBuilder post = B(galvanised, p, TRS(p, Quaternion.identity));
        TestDriveStreetMeshes.Post(post, centreY + height * 0.5f + 0.05f, 0.03f, 8);
        AddCapsule("Sign Post", p, Quaternion.identity, new Vector3(0f, (centreY + height * 0.5f) * 0.5f, 0f), 0.05f, centreY + height * 0.5f);
        TestDriveMeshBuilder s = B(signs, p, TRS(p, facing));
        if (rect == "crossing") Diamond(s, new Vector3(0f, centreY, 0.045f), width);
        else s.SignPanel(new Vector3(0f, centreY, 0.045f), width, height, 0.02f, Atlas[rect], Atlas["back"], Atlas["back"]);
        Take(p, 0.25f, what);
        Count(what);
    }

    /// <summary>A diamond sign: a square turned 45 degrees whose corners take the atlas cell's edge midpoints.</summary>
    private static void Diamond(TestDriveMeshBuilder b, Vector3 c, float size)
    {
        Vector4 r = Atlas["crossing"], back = Atlas["back"];
        float h = size * 0.5f, u = (r.x + r.z) * 0.5f, v = (r.y + r.w) * 0.5f;
        Vector3 top = c + new Vector3(0f, h, 0.01f), right = c + new Vector3(-h, 0f, 0.01f), bottom = c + new Vector3(0f, -h, 0.01f), left = c + new Vector3(h, 0f, 0.01f);
        // Front (+z; seen from +z, +x is on the left).
        b.Quad(bottom, left, top, right, new Vector2(u, r.y), new Vector2(r.x, v), new Vector2(u, r.w), new Vector2(r.z, v));
        Vector3 off = new Vector3(0f, 0f, -0.02f);
        Vector2 g = new Vector2((back.x + back.z) * 0.5f, (back.y + back.w) * 0.5f);
        b.Quad(bottom + off, right + off, top + off, left + off, g, g, g, g);
    }

    private static void RoadSigns()
    {
        // Speed limits every 250 m per direction on the avenue and Ocean Drive (drivers keep right: eastbound signs on
        // the south side facing west, westbound on the north side facing east).
        foreach (float z in new[] { 60f, TestDriveCity.OceanZ })
            foreach (int dir in new[] { 1, -1 })
            {
                int side = dir > 0 ? -1 : 1;
                for (float x = -300f + (dir > 0 ? 0f : 125f); x <= 300f; x += 250f)
                {
                    float a = dir > 0 ? x : -x;
                    foreach (float shift in new[] { 0f, 8f, -8f, 16f, -16f })
                    {
                        Vector3 p = new Vector3(a + shift, 0f, z + side * 9.3f);
                        if (!OnSomeStreet(true, z, p.x) || NearAnyJunction(p, 20f)) { Reject("speed limit (junction)"); continue; }
                        if (!Ok(p, 0.25f)) continue;
                        SignOnPost(p, Quaternion.LookRotation(new Vector3(-dir, 0f, 0f), Vector3.up), "speed", 0.6f, 0.75f, 2.2f, "speed limit signs");
                        break;
                    }
                }
            }
        // No-parking plates every 60 m on the shopping streets without meters.
        foreach (TestDriveCity.Street s in TestDriveCity.Streets)
        {
            if (MeterStreet(s)) continue;
            float lo = Mathf.Min(s.from, s.to), hi = Mathf.Max(s.from, s.to);
            foreach (int side in new[] { -1, 1 })
                for (float a = lo + 20f; a < hi - 20f; a += 60f)
                {
                    if (NearJunction(s, a, 16f) || !ShopsOnSide(s, a, side, 30f)) continue;
                    Vector3 p = StreetPoint(s, a, side * 10.05f);
                    if (!Ok(p, 0.2f)) continue;
                    // Facing the traffic of the near lane (it drives with the side on its right).
                    Vector3 travel = s.eastWest ? new Vector3(side > 0 ? -1f : 1f, 0f, 0f) : new Vector3(0f, 0f, side > 0 ? 1f : -1f);
                    SignOnPost(p, Quaternion.LookRotation(-travel, Vector3.up), "noparking", 0.3f, 0.45f, 2.1f, "no-parking plates");
                }
        }
        // Crossing warnings 40 m before each mid-block crosswalk.
        foreach (Vector3 c in MidBlockCrossings())
        {
            foreach (TestDriveCity.Street s in TestDriveCity.Streets)
            {
                float along = s.eastWest ? c.x : c.z, lat = s.eastWest ? c.z - s.centre : c.x - s.centre;
                if (Mathf.Abs(lat) > 3f || along < Mathf.Min(s.from, s.to) || along > Mathf.Max(s.from, s.to)) continue;
                foreach (int dir in new[] { 1, -1 })
                {
                    int side = s.eastWest ? (dir > 0 ? -1 : 1) : (dir > 0 ? 1 : -1);
                    Vector3 p = StreetPoint(s, along - dir * 40f, side * 9.3f);
                    if (!Ok(p, 0.25f)) continue;
                    Vector3 travel = s.eastWest ? new Vector3(dir, 0f, 0f) : new Vector3(0f, 0f, dir);
                    SignOnPost(p, Quaternion.LookRotation(-travel, Vector3.up), "crossing", 0.75f, 0.75f, 2.25f, "crossing warnings");
                }
                break;
            }
        }
    }

    private static bool OnSomeStreet(bool eastWest, float centre, float along)
    {
        foreach (TestDriveCity.Street s in TestDriveCity.Streets)
            if (s.eastWest == eastWest && Mathf.Abs(s.centre - centre) < 1f && along > Mathf.Min(s.from, s.to) + 2f && along < Mathf.Max(s.from, s.to) - 2f) return true;
        return false;
    }

    private static bool NearAnyJunction(Vector3 p, float d)
    {
        foreach (Vector2 j in TestDriveCity.Junctions)
            if (new Vector2(j.x - p.x, j.y - p.z).sqrMagnitude < d * d) return true;
        return false;
    }

    /// <summary>Centres of the zebra crossings that are not at a junction of two streets.</summary>
    private static List<Vector3> MidBlockCrossings()
    {
        var stripes = new List<Vector3>();
        foreach (Renderer r in Object.FindObjectsByType<Renderer>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            if (r.name.Contains("Zebra Crossing Stripe")) stripes.Add(r.bounds.center);
        var centres = new List<Vector3>();
        var weights = new List<int>();
        foreach (Vector3 s in stripes)
        {
            int k = centres.FindIndex(c => (new Vector2(c.x - s.x, c.z - s.z)).sqrMagnitude < 100f);
            if (k < 0) { centres.Add(s); weights.Add(1); }
            else { centres[k] = (centres[k] * weights[k] + s) / (weights[k] + 1); weights[k]++; }
        }
        var result = new List<Vector3>();
        foreach (Vector3 c in centres)
        {
            bool atJunction = false;
            foreach (Vector2 j in TestDriveCity.Junctions)
            {
                if (new Vector2(j.x - c.x, j.y - c.z).sqrMagnitude > 15f * 15f) continue;
                if (StreetThrough(j, true) != null && StreetThrough(j, false) != null) { atJunction = true; break; }
            }
            if (!atJunction) result.Add(c);
        }
        return result;
    }

    // ------------------------------------------------------------------ utility poles

    private struct Run
    {
        public bool eastWest;
        public float centre, from, to, lateral;
    }

    private static void UtilityPoles()
    {
        var runs = new List<Run>();
        foreach (TestDriveCity.Street s in TestDriveCity.Streets)
        {
            float lo = Mathf.Min(s.from, s.to), hi = Mathf.Max(s.from, s.to);
            if (!s.eastWest && Mathf.Abs(Mathf.Abs(s.centre) - TestDriveCity.OuterX) < 1f)
                runs.Add(new Run { eastWest = false, centre = s.centre, from = lo, to = hi, lateral = Mathf.Sign(s.centre) * 9.2f });
            else if (s.eastWest && Mathf.Abs(s.centre - TestDriveCity.OceanZ) < 1f)
                runs.Add(new Run { eastWest = true, centre = s.centre, from = lo, to = hi, lateral = -9.2f });   // the beach side's verge
            else if (s.eastWest && Mathf.Abs(s.centre + 47f) < 1f)
            {
                if (hi > 140f) runs.Add(new Run { eastWest = true, centre = s.centre, from = Mathf.Max(lo, 140f), to = hi, lateral = 9.2f });
                if (lo < -140f) runs.Add(new Run { eastWest = true, centre = s.centre, from = lo, to = Mathf.Min(hi, -140f), lateral = 9.2f });
            }
        }
        foreach (Transform t in root.parent.GetComponentsInChildren<Transform>(false))
        {
            if (t.name != "Service Lane") continue;
            Vector3 c = t.position, size = t.lossyScale;
            if (size.x >= size.z) runs.Add(new Run { eastWest = true, centre = c.z, from = c.x - size.x * 0.5f, to = c.x + size.x * 0.5f, lateral = size.z * 0.5f + 1.0f });
        }
        int poles = 0, spans = 0;
        foreach (Run run in runs)
        {
            var at = new List<Vector3>();
            for (float a = run.from + 14f; a < run.to - 10f; )
            {
                Vector3 p = run.eastWest ? new Vector3(a, 0f, run.centre + run.lateral) : new Vector3(run.centre + run.lateral, 0f, a);
                bool placed = false;
                foreach (float shift in new[] { 0f, 3f, -3f, 6f })
                {
                    Vector3 q = p + (run.eastWest ? new Vector3(shift, 0f, 0f) : new Vector3(0f, 0f, shift));
                    if (NearAnyJunction(q, 13f)) { Reject("pole (junction)"); continue; }
                    if (!Ok(q, 0.3f)) continue;
                    q.y = Ground(q, out _);
                    at.Add(q);
                    placed = true;
                    break;
                }
                a += 35f + Hash01(p, 71) * 5f;
                if (!placed) at.Add(new Vector3(float.NaN, 0f, 0f));
            }
            Vector3 across = run.eastWest ? new Vector3(0f, 0f, Mathf.Sign(run.lateral)) : new Vector3(Mathf.Sign(run.lateral), 0f, 0f);
            Quaternion yaw = Quaternion.LookRotation(across, Vector3.up);
            for (int i = 0; i < at.Count; i++)
            {
                Vector3 p = at[i];
                if (float.IsNaN(p.x)) continue;
                Pole(p, yaw, poles % 4 == 3);
                poles++;
                if (i + 1 >= at.Count || float.IsNaN(at[i + 1].x) || (at[i + 1] - p).magnitude > 46f) continue;
                Cables(p, at[i + 1], yaw);
                spans++;
            }
        }
        if (poles > 0) Count("utility poles", poles);
        if (spans > 0) Count("cable spans", spans);
    }

    private static readonly float[] Insulators = { -1.0f, 0f, 1.0f };

    private static void Pole(Vector3 p, Quaternion yaw, bool transformer)
    {
        Matrix4x4 m = TRS(p, yaw);
        TestDriveMeshBuilder w = B(wood, p, m);
        TestDriveStreetMeshes.UtilityPole(w, 8);
        // Crossarm across the street (local z) at 9.6 m with a brace.
        w.Box(new Vector3(0f, 9.6f, 0f), new Vector3(0.1f, 0.12f, 2.4f));
        TestDriveMeshBuilder hw = B(galvanised, p, m);
        hw.Box(new Vector3(0f, 9.35f, 0.35f), new Vector3(0.04f, 0.5f, 0.04f));
        foreach (float z in Insulators)
        {
            if (quest && z != 0f) continue;
            hw.M = batches.Local(p) * m * Matrix4x4.Translate(new Vector3(0f, 9.66f, z));
            hw.Lathe(new[] { new Vector2(0.03f, 0f), new Vector2(0.05f, 0.04f), new Vector2(0.035f, 0.08f), new Vector2(0.05f, 0.12f), new Vector2(0.02f, 0.16f) }, 8, false, true);
        }
        hw.M = batches.Local(p) * m;
        // Telecom bracket at 7 m on the road side.
        hw.Box(new Vector3(0f, 7f, -0.2f), new Vector3(0.06f, 0.06f, 0.2f));
        if (transformer)
        {
            hw.M = batches.Local(p) * m * Matrix4x4.Translate(new Vector3(0.42f, 7.6f, 0f));
            hw.Lathe(new[] { new Vector2(0.2f, 0f), new Vector2(0.25f, 0.04f), new Vector2(0.25f, 0.95f), new Vector2(0.2f, 1.0f), new Vector2(0.05f, 1.05f) }, 12, true, true);
            hw.M = batches.Local(p) * m;
            hw.Box(new Vector3(0.22f, 8.4f, 0f), new Vector3(0.3f, 0.06f, 0.08f));
            hw.Box(new Vector3(0.22f, 7.8f, 0f), new Vector3(0.3f, 0.06f, 0.08f));
        }
        AddCapsule("Utility Pole", p, Quaternion.identity, new Vector3(0f, 5.25f, 0f), 0.15f, 10.5f);
        Take(p, 0.3f, "utility pole");
    }

    private static void Cables(Vector3 a, Vector3 c, Quaternion yaw)
    {
        Vector3 mid = (a + c) * 0.5f;
        float sag = 0.6f + Hash01(mid, 73) * 0.4f;
        TestDriveMeshBuilder b = B(black, mid, Matrix4x4.identity);
        Vector3 across = yaw * Vector3.forward;
        foreach (float z in Insulators)
        {
            if (quest && z != 0f) continue;
            Vector3 o = across * z + Vector3.up * 9.82f;
            TestDriveStreetMeshes.Cable(b, a + o, c + o, sag, 0.025f, 8);
        }
        Vector3 t = across * -0.3f + Vector3.up * 7f;
        TestDriveStreetMeshes.Cable(b, a + t, c + t, sag * 1.1f, 0.03f, 8);
    }

    // ------------------------------------------------------------------ colliders for the city's other props

    // Small free-standing things a car can hit, by name (the scene's and the city's primitives: lantern and signal poles,
    // sign posts, bins, bollards, cabinets, planters, umbrella poles, trunks, racks, playground posts...).
    private static readonly string[] SolidWords =
    {
        "Pole", "Post", "Bin", "Bollard", "Cabinet", "Planter", "Pylon", "Trunk", "Lantern", "Lamp", "Rack", "Tube", "Hydrant",
        "Meter", "Kiosk", "Cart", "Bench", "Mast", "Umbrella", "Parasol", "Tower", "Hoop", "Table", "Chair", "Slide", "Ladder",
        "Swing", "Fountain", "Statue", "Column", "Pillar", "Booth", "Barrier", "Leg", "Box", "Stand", "Display", "Base",
    };
    // Never solid: glass, light, plants, and anything thin or flat that a car rolls over or through.
    private static readonly string[] SoftWords =
    {
        "Glass", "Window", "Glow", "Light Cone", "Beam", "Halo", "Leaf", "Leaves", "Canopy", "Grass", "Hedge", "Shrub", "Flower",
        "Bush", "Foliage", "Water", "Spray", "Shadow", "Decal", "Label", "Text", "Towel", "Cable", "Wire", "Flag", "Banner",
    };

    /// <summary>Colliders made by <see cref="PropColliders"/> (for the logs and checks).</summary>
    public static int PropCollidersAdded { get; private set; }

    private static bool HasWord(string name, string[] words)
    {
        foreach (string w in words) if (name.IndexOf(w, System.StringComparison.OrdinalIgnoreCase) >= 0) return true;
        return false;
    }

    /// <summary>
    /// The city's and the scene's small props that have no collider get one round their renderer's bounds where a car
    /// meets them (a capsule for a pole, a box otherwise): renderers 0.35-12 m high, under 2.5 m across, standing on the
    /// ground, named as a solid thing (<see cref="SolidWords"/>, not <see cref="SoftWords"/>), outside the buildings'
    /// shops, the cars and the people; skipped where any solid collider already is (largest first, so a bin's liner
    /// covers its slats). The colliders are static, under this dressing's root.
    /// </summary>
    internal static void PropColliders()
    {
        if (root == null) return;
        Physics.SyncTransforms();
        var holder = new GameObject("Prop Colliders").transform;
        holder.SetParent(root, false);
        var candidates = new List<Renderer>();
        foreach (MeshRenderer r in Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            if (!r.enabled || r.transform.IsChildOf(root)) continue;
            Bounds b = r.bounds;
            if (b.size.y < 0.35f || b.size.y > 12f || Mathf.Max(b.size.x, b.size.z) > 2.5f || b.min.y > 0.9f || b.max.y < 0.4f) continue;
            string n = r.name;
            if (!HasWord(n, SolidWords) || HasWord(n, SoftWords)) continue;
            if (Moves(r.transform) || InShop(r.transform)) continue;
            candidates.Add(r);
        }
        candidates.Sort((a, b) => (b.bounds.size.x * b.bounds.size.y * b.bounds.size.z).CompareTo(a.bounds.size.x * a.bounds.size.y * a.bounds.size.z));
        var made = new List<Bounds>();
        int added = 0;
        foreach (Renderer r in candidates)
        {
            Bounds b = r.bounds;
            float ground = Ground(b.center, out _);
            if (b.min.y - ground > 0.35f) continue;   // up on something (a counter, a roof)
            float lo = Mathf.Max(b.min.y, ground + 0.05f);
            Vector3 band = new Vector3(b.center.x, Mathf.Min(ground + 0.75f, (lo + b.max.y) * 0.5f), b.center.z);
            Vector3 half = new Vector3(Mathf.Max(0.03f, b.extents.x), 0.3f, Mathf.Max(0.03f, b.extents.z));
            // Covered only by a collider that reaches the prop's own axis (not a wall, a slab or another prop beside it).
            float reach = Mathf.Max(half.x, half.z) * 0.5f + 0.02f;
            bool covered = false;
            foreach (Bounds m in made)
                if (m.SqrDistance(band) <= reach * reach) { covered = true; break; }
            if (covered) continue;
            foreach (Collider c in Physics.OverlapBox(band, half, Quaternion.identity, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            {
                if (!c.enabled || c.isTrigger || c is CharacterController || IsGround(c.name)) continue;
                bool exact = !(c is MeshCollider mc) || mc.convex;
                if (exact ? (c.ClosestPoint(band) - band).sqrMagnitude <= reach * reach : c.bounds.Contains(band)) { covered = true; break; }
            }
            if (covered) continue;
            // A neutral name: other code reads ground and ramps from collider names (a sign post's 'Road' must not count).
            Vector3 size = new Vector3(b.size.x, b.max.y - lo, b.size.z);
            bool pole = size.y > 2.5f * Mathf.Max(size.x, size.z);
            var go = new GameObject(pole ? "Prop Collider Pole" : "Prop Collider Block");
            go.transform.SetParent(holder, false);
            go.transform.position = new Vector3(b.center.x, (lo + b.max.y) * 0.5f, b.center.z);
            if (pole)
            {
                CapsuleCollider c = go.AddComponent<CapsuleCollider>();
                c.radius = Mathf.Max(0.04f, Mathf.Max(size.x, size.z) * 0.5f);
                c.height = Mathf.Max(size.y, c.radius * 2f);
            }
            else go.AddComponent<BoxCollider>().size = Vector3.Max(size, Vector3.one * 0.05f);
            go.isStatic = true;
            made.Add(new Bounds(go.transform.position, size));
            added++;
        }
        // Street and park trees (the generated oaks have no collider): a trunk 3 m high where none is.
        int trunks = 0;
        foreach (Transform t in Object.FindObjectsByType<Transform>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            if (!t.name.StartsWith("Street Tree", System.StringComparison.Ordinal)) continue;
            Transform g = t.Find("Generated Tree");
            if (g == null || !g.gameObject.activeInHierarchy) continue;
            Vector3 p = new Vector3(t.position.x, Ground(t.position, out _), t.position.z);
            bool covered = false;
            foreach (Collider c in Physics.OverlapCapsule(p + Vector3.up * 0.45f, p + Vector3.up * 1.2f, 0.15f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                if (c.enabled && !c.isTrigger && !(c is CharacterController) && !IsGround(c.name)) { covered = true; break; }
            if (covered) continue;
            var go = new GameObject("Prop Collider Tree Trunk");
            go.transform.SetParent(holder, false);
            go.transform.position = p;
            CapsuleCollider trunk = go.AddComponent<CapsuleCollider>();
            trunk.radius = 0.2f;
            trunk.height = 3f;
            trunk.center = new Vector3(0f, 1.5f, 0f);
            go.isStatic = true;
            trunks++;
        }
        added += trunks;
        PropCollidersAdded = added;
        Debug.Log("[Test Drive] Street dressing: colliders added to " + (added - trunks) + " city props without one (of " + candidates.Count + " candidates) and " +
                  trunks + " tree trunks.");
        Physics.SyncTransforms();
    }

    private static bool IsGround(string n) =>
        n.Contains("Ground") || n.Contains("Asphalt") || n.Contains("Sidewalk") || n.Contains("Sand") || n.Contains("Plaza") || n.Contains("Paving") ||
        n.Contains("Lawn") || n.Contains("Promenade") || n.Contains("Kerb") || n.Contains("Curb") || n.Contains("Road") || n.Contains("Lane") ||
        n.Contains("Terrain") || n.Contains("Beach") || n.Contains("Path") || n.Contains("Lot") || n.Contains("Surface") || n.Contains("Floor");

    /// <summary>Part of something that moves or is animated (cars, cyclists, walkers, birds, drivers, the presenter): a
    /// static collider where it stood at load would be an invisible obstacle later.</summary>
    private static bool Moves(Transform t)
    {
        return t.GetComponentInParent<Rigidbody>() != null || t.GetComponentInParent<Animator>() != null || t.GetComponentInParent<TestDriveVehicle>() != null ||
               t.GetComponentInParent<TestDriveIdlePerson>() != null || t.GetComponentInParent<ExteriorTrafficCarAgent>() != null ||
               t.GetComponentInParent<ExteriorCyclistAgent>() != null || t.GetComponentInParent<ExteriorPedestrianAgent>() != null ||
               t.GetComponentInParent<TestDriveBirds>() != null || t.GetComponentInParent<TestDriveDriver>() != null ||
               t.GetComponentInParent<TestDriveTrafficCrash>() != null || t.GetComponentInParent<ShowroomPresenterAgent>() != null;
    }

    private static bool InShop(Transform t)
    {
        for (; t != null; t = t.parent)
        {
            string n = t.name;
            if (n.Contains("Interior") || n.Contains("Shop ") || n.StartsWith("Shop", System.StringComparison.Ordinal) || n.Contains("Showroom")) return true;
        }
        return false;
    }

    // ------------------------------------------------------------------ audit

    /// <summary>Every placed prop off the carriageways and the walk lines (log count 0).</summary>
    private static void Audit()
    {
        AuditFailures = 0;
        foreach (var (p, what) in placedAt)
        {
            if (!OnCarriageway(p, 0f) && !TestDriveCity.OnWalkLine(p, 0.5f)) continue;
            AuditFailures++;
            if (AuditFailures <= 10) Debug.LogWarning("[Test Drive] Street dressing: " + what + " at " + p.ToString("F1") + " stands on a carriageway or a walk line.");
        }
    }
}
