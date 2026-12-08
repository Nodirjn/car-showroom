using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;
using Debug = UnityEngine.Debug;

/// <summary>
/// Depth for the test drive city, built by <see cref="TestDriveCity.Install"/> before PreBatch:
/// - Backdrop blocks (typology Backdrop in <see cref="TestDriveCity.Blocks"/>): plain boxes with world-mapped ambientCG
///   facades (Resources/TestDrive/Skyline/Backdrop_*), a granite roof cap and a BoxCollider; in the east and west
///   districts north of the lots, north of the old district (towers above the hills, lower blocks in front of them)
///   and beyond the outer streets. Every footprint is tested with Physics.OverlapBox and kept 4 m clear of streets,
///   sidewalks, lots, parks and buildings.
/// - Landmark towers with a stepped crown on the avenue's axis at x = +-370, closing the vista down the avenue.
/// - A skyline ring (tower clusters to the north-east, north-west and north, lower suburbs east and west): no colliders,
///   no shadows, merged into one mesh per material (at most 3) and kept inside 0.9 x the camera's far plane.
/// - A horizon ring of hills (radius 750-950 m round (0, 0, 60), 96 segments, 8-45 m from smooth noise, the inner edge
///   sunk to -2 m) in the scene's 'Distant_Hill_Vegetation', on the land side only (the sea stays open).
/// At night the facades' windows light up (the emission maps keep about 40 % of the windows lit, see
/// TestDriveSkylineMaterials): every 2 s the runtime copies of the materials get _EmissionColor =
/// white x 1.2 x (1 - _TestDriveDaylight) x _TestDriveWindowLit / 0.55. Quest: every second backdrop block (15-30 m),
/// half the skyline towers. Deterministic (System.Random with fixed seeds).
/// </summary>
public sealed class TestDriveSkyline : MonoBehaviour
{
    private static readonly int EmissionId = Shader.PropertyToID("_EmissionColor");
    private static readonly int DaylightId = Shader.PropertyToID("_TestDriveDaylight");
    private static readonly int WindowLitId = Shader.PropertyToID("_TestDriveWindowLit");
    private const string Folder = "TestDrive/Skyline/";

    public static int BackdropBlocks { get; private set; }
    public static int SkylineTowers { get; private set; }
    public static int Rejected { get; private set; }
    public static int Landmarks { get; private set; }
    public static double LastMs { get; private set; }

    private static Material[] facades;     // runtime copies: 018A, 019A, 020A, 012, 006
    private static Material roof;
    private static Mesh cube;
    private static readonly List<Rect> footprints = new List<Rect>();

    private Material[] glowing;
    private float next;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        BackdropBlocks = SkylineTowers = Rejected = Landmarks = 0;
        LastMs = 0;
        facades = null;
        roof = null;
        cube = null;
        footprints.Clear();
    }

    // ------------------------------------------------------------------ entry

    public static void Build(Transform root, bool quest)
    {
        var clock = Stopwatch.StartNew();
        BackdropBlocks = SkylineTowers = Rejected = Landmarks = 0;
        footprints.Clear();
        var group = new GameObject("Skyline and Backdrop").transform;
        group.SetParent(root, false);
        Materials();
        Physics.SyncTransforms();
        var random = new System.Random(5150);

        // East and west districts north of the lots: two rows, fronts facing -z.
        foreach (int side in new[] { 1, -1 })
        {
            int n = 0;
            foreach (float frontZ in new[] { 130f, 160f })
            {
                float x = 152f;
                while (x < 306f - 18f)
                {
                    float w = 18f + (float)random.NextDouble() * 12f, d = 14f + (float)random.NextDouble() * 8f;
                    float h = quest ? 15f + (float)random.NextDouble() * 15f : 18f + (float)random.NextDouble() * 27f;
                    if (frontZ > 150f) h += 6f;
                    w = Mathf.Min(w, 306f - x);
                    bool build = !quest || n % 2 == 0;
                    n++;
                    if (build) Block(group, new Vector3(side * (x + w * 0.5f), 0f, Mathf.Min(frontZ + d * 0.5f, 200f - d * 0.5f)), w, d, h, 180f, random);
                    x += w + 4f + (float)random.NextDouble() * 6f;
                }
            }
        }
        // North of the old district: towers that show above the hills, and lower blocks in front of the hills.
        {
            int towers = 6 + random.Next(5), n = 0;
            for (int i = 0; i < towers; i++)
            {
                float x = Mathf.Lerp(-150f, 150f, (i + 0.5f) / towers) + (float)(random.NextDouble() - 0.5) * 12f;
                float z = 270f + (float)random.NextDouble() * 40f;
                float w = 20f + (float)random.NextDouble() * 10f, d = 18f + (float)random.NextDouble() * 8f;
                float h = quest ? 30f + (float)random.NextDouble() * 15f : 30f + (float)random.NextDouble() * 30f;
                if (!quest || n++ % 2 == 0) Block(group, new Vector3(x, 0f, z + d * 0.5f), w, d, h, 180f, random);
            }
            for (float x = -135f; x < 135f; x += 34f)
            {
                float w = 20f + (float)random.NextDouble() * 8f, h = 12f + (float)random.NextDouble() * 8f;
                if (!quest || n++ % 2 == 0) Block(group, new Vector3(x + w * 0.5f, 0f, 161.5f), w, 12f, h, 180f, random);
            }
        }
        // The landmarks closing the avenue's vista, before the blocks beyond the outer streets (which then keep clear).
        foreach (int side in new[] { 1, -1 }) Landmark(group, side, 60f, 60f, 80f, side > 0 ? 0 : 2, random);
        // And the two ends of Ocean Drive (its axis z = -118; the tower stands north of the promenade line).
        foreach (int side in new[] { 1, -1 }) Landmark(group, side, -112f, 45f, 60f, 1, random);
        // Beyond the outer streets: two columns of blocks facing the outer street.
        foreach (int side in new[] { 1, -1 })
        {
            int n = 0;
            foreach (float inner in new[] { 342f, 372f })
            {
                float z = -95f;
                while (z < 200f - 18f)
                {
                    float w = 18f + (float)random.NextDouble() * 12f, d = 14f + (float)random.NextDouble() * 8f;
                    float h = quest ? 15f + (float)random.NextDouble() * 15f : 15f + (float)random.NextDouble() * 25f;
                    if (inner > 350f) h += 8f;
                    w = Mathf.Min(w, 200f - z);
                    if (!quest || n % 2 == 0)
                        Block(group, new Vector3(side * (inner + d * 0.5f), 0f, z + w * 0.5f), w, d, h, side > 0 ? -90f : 90f, random);
                    n++;
                    z += w + 4f + (float)random.NextDouble() * 6f;
                }
            }
        }

        float far = FarPlane();
        Skyline(group, quest, far, random);
        HorizonRing(group);

        Physics.SyncTransforms();
        var updater = group.gameObject.AddComponent<TestDriveSkyline>();
        updater.glowing = facades;
        updater.Apply();
        clock.Stop();
        LastMs = clock.Elapsed.TotalMilliseconds;
        Debug.Log("[Test Drive] Skyline: " + BackdropBlocks + " backdrop blocks (" + Rejected + " footprints rejected as not clear), " + SkylineTowers +
                  " skyline towers, " + Landmarks + " landmark towers (avenue and Ocean Drive axes, x +-372), horizon ring; camera far plane " + far.ToString("0") + " m; " + LastMs.ToString("0") + " ms.");
    }

    private static float FarPlane()
    {
        Camera c = Camera.main;
        return c != null ? c.farClipPlane : 1000f;
    }

    private static void Materials()
    {
        string[] names = { "Backdrop_018A", "Backdrop_019A", "Backdrop_020A", "Skyline_012", "Skyline_006" };
        Color[] fallback = { new Color(0.45f, 0.33f, 0.28f), new Color(0.5f, 0.5f, 0.5f), new Color(0.38f, 0.28f, 0.24f), new Color(0.35f, 0.38f, 0.42f), new Color(0.55f, 0.58f, 0.6f) };
        facades = new Material[names.Length];
        for (int i = 0; i < names.Length; i++)
        {
            Material asset = Resources.Load<Material>(Folder + names[i]);
            if (asset != null) facades[i] = new Material(asset) { name = names[i] + " (runtime)" };
            else
            {
                facades[i] = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = names[i] + " (fallback)" };
                facades[i].SetColor("_BaseColor", fallback[i]);
            }
        }
        roof = TestDriveCityLook.Load("Plinth_Granite");
        if (roof == null)
        {
            roof = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = "Backdrop Roof" };
            roof.SetColor("_BaseColor", new Color(0.32f, 0.32f, 0.33f));
        }
        if (cube == null)
        {
            GameObject probe = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube = probe.GetComponent<MeshFilter>().sharedMesh;
            Destroy(probe);
        }
    }

    // ------------------------------------------------------------------ backdrop blocks

    /// <summary>Nothing but ground within 4 m of the footprint (and the footprint itself): the city's colliders (synced
    /// once before the first block) and the blocks placed here so far (kept as plan rectangles, so no sync per block).</summary>
    private static bool Clear(Vector3 centre, float w, float d, float yaw)
    {
        bool across = Mathf.Abs(Mathf.DeltaAngle(yaw, 90f)) < 1f || Mathf.Abs(Mathf.DeltaAngle(yaw, -90f)) < 1f;
        float hx = (across ? d : w) * 0.5f + 4f, hz = (across ? w : d) * 0.5f + 4f;
        var plan = new Rect(centre.x - hx, centre.z - hz, hx * 2f, hz * 2f);
        foreach (Rect placed in footprints)
            if (placed.Overlaps(plan)) return false;
        Quaternion r = Quaternion.Euler(0f, yaw, 0f);
        Vector3 half = new Vector3(w * 0.5f + 4f, 20f, d * 0.5f + 4f);
        foreach (Collider c in Physics.OverlapBox(new Vector3(centre.x, 19.98f, centre.z), half, r, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
        {
            string n = c.name;
            if (n.Contains("Ground") || n.Contains("Sand") || n.Contains("Verge")) continue;
            return false;
        }
        return true;
    }

    private static void Block(Transform parent, Vector3 centre, float w, float d, float h, float yaw, System.Random random)
    {
        int finish = random.Next(3);
        if (!Clear(centre, w, d, yaw))
        {
            Rejected++;
            return;
        }
        var b = new GameObject("Backdrop Block").transform;
        b.SetParent(parent, false);
        b.localPosition = new Vector3(centre.x, 0f, centre.z);
        b.localRotation = Quaternion.Euler(0f, yaw, 0f);
        // Sunk 0.3 m so no edge floats over the ground.
        Part(b, "Backdrop Mass", new Vector3(0f, h * 0.5f - 0.15f, 0f), new Vector3(w, h + 0.3f, d), facades[finish], true);
        Part(b, "Backdrop Roof Cap", new Vector3(0f, h + 0.2f, 0f), new Vector3(w + 0.3f, 0.4f, d + 0.3f), roof, false);
        Remember(centre, w, d, yaw);
        Register(b, w, d, h);
        BackdropBlocks++;
    }

    private static void Remember(Vector3 centre, float w, float d, float yaw)
    {
        bool across = Mathf.Abs(Mathf.DeltaAngle(yaw, 90f)) < 1f || Mathf.Abs(Mathf.DeltaAngle(yaw, -90f)) < 1f;
        float hx = (across ? d : w) * 0.5f, hz = (across ? w : d) * 0.5f;
        footprints.Add(new Rect(centre.x - hx, centre.z - hz, hx * 2f, hz * 2f));
    }

    private static void Register(Transform b, float w, float d, float h)
    {
        int floors = Mathf.Max(1, Mathf.RoundToInt(h / 3.3f));
        Vector3 p = b.position;
        int seed;
        unchecked { seed = (Mathf.RoundToInt(p.x * 10f) * 73856093 ^ Mathf.RoundToInt(p.z * 10f) * 19349663) & 0x7fffffff; }
        TestDriveCity.Blocks.Add(new TestDriveCity.BlockInfo
        {
            root = b, width = w, depth = d, height = h, floors = floors, groundFloor = h / floors, storey = h / floors, kind = "backdrop",
            typology = TestDriveCity.Typology.Backdrop, seed = seed, exposedLeft = true, exposedRight = true, generated = true
        });
    }

    private static void Landmark(Transform parent, int side, float z, float hMin, float hMax, int finish, System.Random random)
    {
        float h = hMin + (float)random.NextDouble() * (hMax - hMin), w = z < 0f ? 24f : 26f;
        Vector3 centre = new Vector3(side * 372f, 0f, z);
        if (!Clear(centre, w, w, 0f))
        {
            // Step outwards until the footprint is clear (never nearer the outer street than x 345).
            bool found = false;
            for (float dx = 4f; dx <= 24f && !found; dx += 4f)
            {
                centre.x = side * (372f + dx);
                found = Clear(centre, w, w, 0f);
            }
            if (!found)
            {
                Rejected++;
                Debug.LogWarning("[Test Drive] Skyline: no clear footprint for the landmark at x " + (side * 372f) + ", z " + z + ".");
                return;
            }
        }
        var b = new GameObject("Landmark Tower").transform;
        b.SetParent(parent, false);
        b.localPosition = centre;
        b.localRotation = Quaternion.Euler(0f, side > 0 ? -90f : 90f, 0f);   // its front faces the avenue
        Material m = facades[finish];
        Part(b, "Backdrop Mass", new Vector3(0f, h * 0.5f - 0.15f, 0f), new Vector3(w, h + 0.3f, w), m, true);
        // The stepped crown: three stacked boxes.
        Part(b, "Landmark Crown", new Vector3(0f, h + 3f, 0f), new Vector3(w * 0.8f, 6f, w * 0.8f), m, false);
        Part(b, "Landmark Crown", new Vector3(0f, h + 8.5f, 0f), new Vector3(w * 0.58f, 5f, w * 0.58f), m, false);
        Part(b, "Landmark Crown", new Vector3(0f, h + 15f, 0f), new Vector3(w * 0.34f, 8f, w * 0.34f), roof, false);
        Part(b, "Backdrop Roof Cap", new Vector3(0f, h + 0.2f, 0f), new Vector3(w + 0.4f, 0.4f, w + 0.4f), roof, false);
        Remember(centre, w, w, 0f);
        Register(b, w, w, h);
        BackdropBlocks++;
        Landmarks++;
    }

    private static GameObject Part(Transform parent, string name, Vector3 local, Vector3 size, Material m, bool collider)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = local;
        go.transform.localScale = size;
        go.AddComponent<MeshFilter>().sharedMesh = cube;
        go.AddComponent<MeshRenderer>().sharedMaterial = m;
        if (collider) go.AddComponent<BoxCollider>();
        go.isStatic = true;
        return go;
    }

    // ------------------------------------------------------------------ skyline and horizon

    private static void Skyline(Transform parent, bool quest, float far, System.Random random)
    {
        var lists = new List<CombineInstance>[3];
        for (int i = 0; i < 3; i++) lists[i] = new List<CombineInstance>();
        float limit = 0.9f * far;
        Vector2 centre = new Vector2(0f, 60f);
        int index = 0;
        void Tower(float x, float z, float w, float d, float h, int material)
        {
            bool keep = !quest || index % 2 == 0;
            index++;
            if (!keep) return;
            if ((new Vector2(x, z) - centre).magnitude + Mathf.Max(w, d) > limit) return;
            lists[material].Add(new CombineInstance { mesh = cube, transform = Matrix4x4.TRS(new Vector3(x, h * 0.5f - 1f, z), Quaternion.identity, new Vector3(w, h + 2f, d)) });
            // A setback top on the tallest.
            if (h > 90f)
                lists[material].Add(new CombineInstance { mesh = cube, transform = Matrix4x4.TRS(new Vector3(x, h + 6f, z), Quaternion.identity, new Vector3(w * 0.7f, 12f, d * 0.7f)) });
            SkylineTowers++;
        }
        void Cluster(float x0, float x1, float z0, float z1, int count, float hMin, float hMax)
        {
            for (int i = 0; i < count; i++)
            {
                float x = Mathf.Lerp(x0, x1, (float)random.NextDouble()), z = Mathf.Lerp(z0, z1, (float)random.NextDouble());
                float w = 20f + (float)random.NextDouble() * 20f, d = 20f + (float)random.NextDouble() * 20f;
                // Taller towards the cluster's middle.
                float mid = 1f - Mathf.Abs((x - (x0 + x1) * 0.5f) / (x1 - x0)) - Mathf.Abs((z - (z0 + z1) * 0.5f) / (z1 - z0));
                float h = Mathf.Lerp(hMin, hMax, Mathf.Clamp01(0.35f + 0.65f * mid * (float)random.NextDouble() + 0.25f * (float)random.NextDouble()));
                Tower(x, z, w, d, h, random.Next(3) == 0 ? 2 : random.Next(2));
            }
        }
        Cluster(450f, 650f, 250f, 450f, 18, 40f, 140f);
        Cluster(-650f, -450f, 250f, 450f, 18, 40f, 140f);
        Cluster(-150f, 150f, 520f, 650f, 16, 40f, 120f);
        // Lower suburbs east and west.
        foreach (int side in new[] { 1, -1 })
            for (float z = -100f; z < 250f; z += 26f)
                for (float x = 500f; x < 700f; x += 34f)
                {
                    if (random.NextDouble() < 0.3) continue;
                    float w = 16f + (float)random.NextDouble() * 12f, d = 14f + (float)random.NextDouble() * 10f;
                    Tower(side * (x + (float)random.NextDouble() * 6f), z + (float)random.NextDouble() * 6f, w, d, 10f + (float)random.NextDouble() * 10f, 2);
                }
        Material[] mats = { facades[3], facades[4], facades[0] };
        for (int i = 0; i < 3; i++)
        {
            if (lists[i].Count == 0) continue;
            var mesh = new Mesh { name = "Skyline " + mats[i].name, indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            mesh.CombineMeshes(lists[i].ToArray(), true, true);
            mesh.RecalculateBounds();
            var go = new GameObject("Skyline Towers");
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = mats[i];
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            go.isStatic = true;
        }
    }

    private static void HorizonRing(Transform parent)
    {
        GameObject hills = GameObject.Find("Distant Rolling Hills");
        Renderer hr = hills != null ? hills.GetComponentInChildren<Renderer>() : null;
        Material m = hr != null ? hr.sharedMaterial : null;
        if (m == null)
        {
            m = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = "Horizon Hills (fallback)" };
            m.SetColor("_BaseColor", new Color(0.28f, 0.34f, 0.24f));
        }
        const int Segments = 96;
        const float Inner = 750f, Crest = 880f, Outer = 950f;
        Vector2 c = new Vector2(0f, 60f);
        var v = new List<Vector3>();
        var uv = new List<Vector2>();
        var tri = new List<int>();
        int columns = 0;
        for (int i = 0; i <= Segments; i++)
        {
            float a = i / (float)Segments * Mathf.PI * 2f;
            Vector2 dir = new Vector2(Mathf.Cos(a), Mathf.Sin(a));
            // Land side only: the ring stops where its inner edge would stand in the sea, and fades to the ground there.
            float zInner = c.y + dir.y * Inner;
            float landFade = Mathf.Clamp01((zInner + 120f) / 120f);
            float n = Mathf.PerlinNoise(a * 3.1f, 0.37f) * 0.65f + Mathf.PerlinNoise(a * 9.3f, 1.7f) * 0.35f;
            float h = Mathf.Lerp(8f, 45f, n) * landFade;
            Vector3 pInner = new Vector3(c.x + dir.x * Inner, -2f, c.y + dir.y * Inner);
            Vector3 pCrest = new Vector3(c.x + dir.x * Crest, h - 2f * (1f - landFade), c.y + dir.y * Crest);
            Vector3 pOuter = new Vector3(c.x + dir.x * Outer, h * 0.85f - 2f * (1f - landFade), c.y + dir.y * Outer);
            v.Add(pInner); v.Add(pCrest); v.Add(pOuter);
            float u = i / (float)Segments * 60f;
            uv.Add(new Vector2(u, 0f)); uv.Add(new Vector2(u, 6f)); uv.Add(new Vector2(u, 8f));
            columns++;
        }
        for (int i = 0; i < Segments; i++)
        {
            int k = i * 3, k2 = k + 3;
            // Only where the land is (skip segments fully over the sea).
            if (v[k].y < -1.9f && v[k + 1].y < -1.9f && v[k2 + 1].y < -1.9f && v[k + 1].y <= -2f && v[k2 + 1].y <= -2f) continue;
            for (int j = 0; j < 2; j++)
            {
                int a0 = k + j, a1 = k + j + 1, b0 = k2 + j, b1 = k2 + j + 1;
                // Faces towards the centre (seen from inside the ring).
                tri.Add(a0); tri.Add(b0); tri.Add(a1);
                tri.Add(a1); tri.Add(b0); tri.Add(b1);
            }
        }
        var mesh = new Mesh { name = "Horizon Ring" };
        mesh.SetVertices(v);
        mesh.SetUVs(0, uv);
        mesh.SetTriangles(tri, 0);
        mesh.RecalculateNormals();
        mesh.RecalculateTangents();
        mesh.RecalculateBounds();
        var go = new GameObject("Horizon Ring");
        go.transform.SetParent(parent, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        MeshRenderer r = go.AddComponent<MeshRenderer>();
        r.sharedMaterial = m;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        r.receiveShadows = false;
        go.isStatic = true;
    }

    // ------------------------------------------------------------------ night windows

    private void Update()
    {
        if (Time.time < next) return;
        next = Time.time + 2f;
        Apply();
    }

    private void Apply()
    {
        if (glowing == null) return;
        float daylight = Shader.GetGlobalFloat(DaylightId), lit = Shader.GetGlobalFloat(WindowLitId);
        Color e = Color.white * (1.2f * Mathf.Clamp01(1f - daylight) * Mathf.Max(0f, lit) / 0.55f);
        foreach (Material m in glowing)
            if (m != null && m.HasProperty(EmissionId)) m.SetColor(EmissionId, e);
    }
}
