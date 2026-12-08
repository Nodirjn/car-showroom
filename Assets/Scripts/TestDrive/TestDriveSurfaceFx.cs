using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// The city's surface effects for the test drive, created under the city root on <see cref="TestDriveCity.Installed"/>:
/// - Globals for TestDriveWeathering.hlsl (World Box Lit, Kit Lit): _TestDriveMacroNoise (MacroNoise.png),
///   _TestDriveLeakMask (LeakMask.png, from ambientCG Leaking016A), _TestDriveSurfaceFx = 1 once both are bound, and
///   _TestDriveWetness = NightDamp x smoothstep(0.5, 0.15, _TestDriveDaylight): damp after dusk, dry by day; 1 at all
///   hours when <see cref="AfterRain"/> is set. C2-LIGHT's wet streaks read it too.
/// - Contact shading ('Aurelle/Test Drive Contact Shade', a multiply decal): a 1.4 m soft strip at the foot of every
///   'Facade Mass' (not on the carriageway), 0.3 m on the road side of every curb, a 1.6 m disc under each 'Street Tree',
///   a 2.2 x 5 m blob under each 'Parked Car'; merged per 40 m cell and static-batched (one batch), both platforms.
///   Every traffic car (ExteriorTrafficCarAgent) gets a soft 2.1 x 4.8 m blob 2 cm above its wheels: all of them in
///   one dynamic mesh rewritten in LateUpdate (one draw, no allocation; the traffic scripts are untouched).
/// - Road details: mesh decals from the RoadDetails atlas ('Aurelle/Kit Lit', transparent): manholes every 45-70 m per
///   lane, 1-2 utility patches and sealed crack lines per 80 m, raveling and stains, oil stains 2-8 m before every
///   junction, gully grates at the curb every 30 m, and polished wheel paths (two 0.6 m strips at +-0.85 m from each lane
///   centre). 8 mm above the road with a depth offset, merged per 40 m cell, culled by a LODGroup per cell.
/// Everything is seeded from positions, so the city looks the same on every run. No lights and no shadow casters.
/// </summary>
public sealed class TestDriveSurfaceFx : MonoBehaviour
{
    /// <summary>Wet-street switch: true makes the streets wet at every hour (wetness 1.0), as after rain.</summary>
    public const bool AfterRain = false;
    /// <summary>Wetness after dusk: a damp night.</summary>
    public const float NightDamp = 0.45f;

    private const float Cell = 40f;
    private const float StreetClear = 6.6f;   // facade strips keep off the carriageway
    private const float JunctionClear = 11f;  // decals keep off the crossings and their crosswalks
    private const float DecalLift = 0.008f, ShadeLift = 0.012f;
    private static readonly float[] Lanes = { -5.1f, -1.85f, 1.85f, 5.1f };

    private static readonly int MacroId = Shader.PropertyToID("_TestDriveMacroNoise");
    private static readonly int LeakId = Shader.PropertyToID("_TestDriveLeakMask");
    private static readonly int FxId = Shader.PropertyToID("_TestDriveSurfaceFx");
    private static readonly int WetId = Shader.PropertyToID("_TestDriveWetness");
    private static readonly int DaylightId = Shader.PropertyToID("_TestDriveDaylight");

    /// <summary>The wetness last set (0..1).</summary>
    public static float Wetness { get; private set; }
    /// <summary>Built geometry, for the logs and checks.</summary>
    public static int ContactTriangles { get; private set; }
    public static int DecalTriangles { get; private set; }
    public static int DecalCount { get; private set; }
    public static int TrafficShades { get; private set; }

    private static TestDriveSurfaceFx instance;

    private const int MaxTraffic = 64;
    private Material contactMaterial;
    private Mesh trafficMesh;
    private Vector3[] trafficVertices;
    private Vector3[] blobTemplate;
    private float nextWetness;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void Register()
    {
        instance = null;
        Wetness = 0f;
        ContactTriangles = DecalTriangles = DecalCount = TrafficShades = 0;
        TestDriveCity.Installed -= OnInstalled;
        TestDriveCity.Installed += OnInstalled;
    }

    private static void OnInstalled(Transform root)
    {
        if (root == null || instance != null) return;
        var go = new GameObject("Surface Fx");
        go.transform.SetParent(root, false);
        instance = go.AddComponent<TestDriveSurfaceFx>();
        instance.Build(root);
    }

    private void Build(Transform root)
    {
        var macro = Resources.Load<Texture2D>("TestDrive/CitySurfaces/MacroNoise");
        var leak = Resources.Load<Texture2D>("TestDrive/CitySurfaces/LeakMask");
        if (macro != null) Shader.SetGlobalTexture(MacroId, macro);
        if (leak != null) Shader.SetGlobalTexture(LeakId, leak);
        Shader.SetGlobalFloat(FxId, macro != null && leak != null ? 1f : 0f);
        UpdateWetness(true);

        contactMaterial = Resources.Load<Material>(TestDriveCityLook.Folder + "ContactShade");
        if (contactMaterial == null)
        {
            Shader s = Shader.Find("Aurelle/Test Drive Contact Shade");
            if (s != null) contactMaterial = new Material(s) { name = "ContactShade (runtime)", enableInstancing = true };
        }
        Material decals = Resources.Load<Material>("TestDrive/RoadDetails/RoadDetails");

        GameObject exterior = GameObject.Find("Exterior Environment");
        if (contactMaterial != null) BuildContact(root, exterior != null ? exterior.transform : null);
        if (contactMaterial != null) BuildTrafficShade(transform);
        if (decals != null) BuildRoadDetails(decals);
        Debug.Log("[Test Drive] Surface fx: macro " + (macro != null) + ", leak " + (leak != null) + ", contact shade " + ContactTriangles
                  + " triangles, road details " + DecalCount + " decals / " + DecalTriangles + " triangles, wetness " + Wetness.ToString("0.00")
                  + (AfterRain ? " (after rain)" : "") + ".");
    }

    private void Update()
    {
        if (Time.unscaledTime >= nextWetness)
        {
            nextWetness = Time.unscaledTime + 0.5f;
            UpdateWetness(false);
        }
    }

    private void LateUpdate()
    {
        if (trafficMesh != null) ShadeTraffic();
    }

    private void OnDestroy()
    {
        if (instance == this) instance = null;
        Shader.SetGlobalFloat(FxId, 0f);
        Shader.SetGlobalFloat(WetId, 0f);
        Wetness = 0f;
        if (trafficMesh != null) Destroy(trafficMesh);
    }

    // ------------------------------------------------------------------ wetness

    private static void UpdateWetness(bool force)
    {
        float wet = AfterRain ? 1f : NightDamp * SmoothStep(0.5f, 0.15f, Shader.GetGlobalFloat(DaylightId));
        if (!force && Mathf.Abs(wet - Wetness) < 1e-4f) return;
        // Logged only when the streets turn damp, reach the night's wetness or dry again (a few times a day).
        bool turned = (Wetness < 0.01f) != (wet < 0.01f) || (wet >= NightDamp - 1e-3f && Wetness < NightDamp - 1e-3f);
        if (turned && !force)
            Debug.Log("[Test Drive] Surface fx: wetness " + wet.ToString("0.00") + " (daylight " + Shader.GetGlobalFloat(DaylightId).ToString("0.00")
                      + "); traffic contact blobs so far: up to " + TrafficShades + " cars at once.");
        Wetness = wet;
        Shader.SetGlobalFloat(WetId, wet);
    }

    /// <summary>HLSL's smoothstep (edges may be reversed).</summary>
    private static float SmoothStep(float e0, float e1, float x)
    {
        float t = Mathf.Clamp01((x - e0) / (e1 - e0));
        return t * t * (3f - 2f * t);
    }

    // ------------------------------------------------------------------ traffic cars

    /// <summary>One mesh for the blobs of up to <see cref="MaxTraffic"/> traffic cars (16 vertices each, alpha 0.5 inside a
    /// 0.3 m soft rim); unused slots collapse to a point. Built once; LateUpdate only moves the vertices.</summary>
    private void BuildTrafficShade(Transform parent)
    {
        var template = new Accum();
        template.Blob(Vector3.zero, Vector3.forward, 2.1f, 4.8f, 0.3f, 0.5f);
        int n = template.vertices.Count;
        blobTemplate = template.vertices.ToArray();
        trafficVertices = new Vector3[n * MaxTraffic];
        var colours = new Color32[n * MaxTraffic];
        var indices = new int[template.indices.Count * MaxTraffic];
        for (int c = 0; c < MaxTraffic; c++)
        {
            for (int i = 0; i < n; i++) colours[c * n + i] = template.colours[i];
            for (int i = 0; i < template.indices.Count; i++) indices[c * template.indices.Count + i] = c * n + template.indices[i];
        }
        trafficMesh = new Mesh { name = "Traffic Contact Shade" };
        trafficMesh.MarkDynamic();
        trafficMesh.vertices = trafficVertices;
        trafficMesh.colors32 = colours;
        trafficMesh.triangles = indices;
        var go = new GameObject("Traffic Contact Shade");
        go.transform.SetParent(parent, false);
        go.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        go.AddComponent<MeshFilter>().sharedMesh = trafficMesh;
        Quiet(go.AddComponent<MeshRenderer>(), contactMaterial);
        ShadeTraffic();
    }

    /// <summary>Moves the blobs under the active traffic cars (world space; the renderer sits at the origin).</summary>
    private void ShadeTraffic()
    {
        List<ExteriorTrafficCarAgent> active = ExteriorTrafficCarAgent.Active;
        int n = blobTemplate.Length, cars = 0;
        for (int i = 0; i < active.Count && cars < MaxTraffic; i++)
        {
            ExteriorTrafficCarAgent agent = active[i];
            if (agent == null || !agent.isActiveAndEnabled) continue;
            Transform t = agent.transform;
            Vector3 f = t.forward;
            f.y = 0f;
            if (f.sqrMagnitude < 1e-4f) f = Vector3.forward;
            f.Normalize();
            Vector3 r = new Vector3(f.z, 0f, -f.x);
            Vector3 p = t.position;
            p.y += 0.02f;
            int o = cars * n;
            for (int k = 0; k < n; k++)
            {
                Vector3 v = blobTemplate[k];
                trafficVertices[o + k] = p + r * v.x + f * v.z;
            }
            cars++;
        }
        for (int k = cars * n; k < trafficVertices.Length; k++) trafficVertices[k] = Vector3.zero;
        trafficMesh.SetVertices(trafficVertices);
        if (cars > TrafficShades) TrafficShades = cars;
    }

    private static void Quiet(Renderer r, Material m)
    {
        r.sharedMaterial = m;
        r.shadowCastingMode = ShadowCastingMode.Off;
        r.receiveShadows = false;
        r.lightProbeUsage = LightProbeUsage.Off;
        r.reflectionProbeUsage = ReflectionProbeUsage.Off;
        r.allowOcclusionWhenDynamic = false;
    }

    // ------------------------------------------------------------------ contact shading

    private void BuildContact(Transform root, Transform exterior)
    {
        var cells = new Dictionary<long, Accum>();
        var renderers = new List<MeshRenderer>();
        var transforms = new List<Transform>();
        foreach (Transform scope in new[] { exterior, root })
        {
            if (scope == null) continue;
            scope.GetComponentsInChildren(false, renderers);
            foreach (MeshRenderer r in renderers)
            {
                if (!r.enabled) continue;
                string n = r.gameObject.name;
                if (n == "Facade Mass") FacadeStrips(r, cells);
                else if (n == "Raised Granite Curb") CurbStrip(r, cells);
            }
            scope.GetComponentsInChildren(false, transforms);
            foreach (Transform t in transforms)
            {
                string n = t.name;
                if (n.StartsWith("Street Tree", System.StringComparison.Ordinal) && (t.parent == null || !t.parent.name.StartsWith("Street Tree", System.StringComparison.Ordinal)))
                {
                    Vector3 p = t.position;
                    float y = GroundY(p.x, p.z, p.y);
                    For(cells, p).Disc(new Vector3(p.x, y + ShadeLift, p.z), 0.8f, 0.25f);
                }
                else if (n == "Parked Car")
                {
                    Vector3 p = t.position;
                    Vector3 f = t.forward;
                    f.y = 0f;
                    if (f.sqrMagnitude < 1e-4f) f = Vector3.forward;
                    float y = GroundY(p.x, p.z, p.y);
                    For(cells, p).Blob(new Vector3(p.x, y + ShadeLift, p.z), f.normalized, 2.2f, 5f, 0.35f, 0.55f);
                }
            }
        }
        ContactTriangles = Emit(cells, "Contact Shade", contactMaterial, false, transform);
    }

    private static void FacadeStrips(MeshRenderer r, Dictionary<long, Accum> cells)
    {
        // The box's footprint: the mesh bounds' bottom corners through the transform (a static-batched combined mesh
        // has world vertices, so its world AABB is used instead).
        var mf = r.GetComponent<MeshFilter>();
        Vector3[] c = new Vector3[4];
        Mesh mesh = mf != null ? mf.sharedMesh : null;
        if (mesh != null && !mesh.name.StartsWith("Combined Mesh", System.StringComparison.Ordinal))
        {
            Bounds b = mesh.bounds;
            Matrix4x4 m = r.transform.localToWorldMatrix;
            c[0] = m.MultiplyPoint3x4(new Vector3(b.min.x, b.min.y, b.min.z));
            c[1] = m.MultiplyPoint3x4(new Vector3(b.max.x, b.min.y, b.min.z));
            c[2] = m.MultiplyPoint3x4(new Vector3(b.max.x, b.min.y, b.max.z));
            c[3] = m.MultiplyPoint3x4(new Vector3(b.min.x, b.min.y, b.max.z));
        }
        else
        {
            Bounds b = r.bounds;
            c[0] = new Vector3(b.min.x, b.min.y, b.min.z);
            c[1] = new Vector3(b.max.x, b.min.y, b.min.z);
            c[2] = new Vector3(b.max.x, b.min.y, b.max.z);
            c[3] = new Vector3(b.min.x, b.min.y, b.max.z);
        }
        Vector3 centre = (c[0] + c[1] + c[2] + c[3]) * 0.25f;
        float baseY = centre.y;
        for (int e = 0; e < 4; e++)
        {
            Vector3 a = c[e], b2 = c[(e + 1) % 4];
            Vector3 along = b2 - a;
            along.y = 0f;
            float length = along.magnitude;
            if (length < 0.5f) continue;
            Vector3 outward = Vector3.Cross(Vector3.up, along / length);
            Vector3 mid = (a + b2) * 0.5f - centre;
            mid.y = 0f;
            if (Vector3.Dot(outward, mid) < 0f) outward = -outward;
            Strip(cells, a, b2, outward, new[] { 0.02f, 0.5f, 1.4f }, new[] { 0.45f, 0.45f * (1f - SmoothStep(0f, 1.4f, 0.5f)), 0f }, baseY, true);
        }
    }

    private static void CurbStrip(MeshRenderer r, Dictionary<long, Accum> cells)
    {
        Bounds b = r.bounds;
        bool alongX = b.size.x >= b.size.z;
        float length = alongX ? b.size.x : b.size.z;
        if (length < 0.5f) return;
        float lateral = alongX ? b.center.z : b.center.x;
        float along = alongX ? b.center.x : b.center.z;
        // The road side: towards the centre line of the nearest street running the same way.
        float best = 10f, side = 0f;
        foreach (TestDriveCity.Street s in TestDriveCity.Streets)
        {
            if (s.eastWest != alongX) continue;
            float lo = Mathf.Min(s.from, s.to) - 8f, hi = Mathf.Max(s.from, s.to) + 8f;
            if (along < lo || along > hi) continue;
            float d = Mathf.Abs(s.centre - lateral);
            if (d < best) { best = d; side = Mathf.Sign(s.centre - lateral); }
        }
        if (side == 0f) return;
        float half = (alongX ? b.size.z : b.size.x) * 0.5f;
        float face = lateral + side * half;
        Vector3 a = alongX ? new Vector3(b.min.x, b.min.y, face) : new Vector3(face, b.min.y, b.min.z);
        Vector3 e = alongX ? new Vector3(b.max.x, b.min.y, face) : new Vector3(face, b.min.y, b.max.z);
        Vector3 outward = alongX ? new Vector3(0f, 0f, side) : new Vector3(side, 0f, 0f);
        Strip(cells, a, e, outward, new[] { 0.01f, 0.3f }, new[] { 0.25f, 0f }, b.min.y, false);
    }

    /// <summary>A ground strip along a-b, rows at the given distances out, segments of at most 6 m, each vertex on the ground.</summary>
    private static void Strip(Dictionary<long, Accum> cells, Vector3 a, Vector3 b, Vector3 outward, float[] rows, float[] alphas, float baseY, bool keepOffStreets)
    {
        Vector3 along = b - a;
        along.y = 0f;
        int segments = Mathf.Max(1, Mathf.CeilToInt(along.magnitude / 6f));
        int n = rows.Length;
        var pts = new Vector3[(segments + 1) * n];
        var ok = new bool[(segments + 1) * n];
        for (int i = 0; i <= segments; i++)
        {
            Vector3 p0 = a + along * ((float)i / segments);
            for (int k = 0; k < n; k++)
            {
                Vector3 p = p0 + outward * rows[k];
                float y = GroundY(p.x, p.z, baseY);
                pts[i * n + k] = new Vector3(p.x, y + ShadeLift, p.z);
                ok[i * n + k] = !keepOffStreets || !NearStreet(p.x, p.z, StreetClear);
            }
        }
        for (int i = 0; i < segments; i++)
            for (int k = 0; k < n - 1; k++)
            {
                int i0 = i * n + k, i1 = (i + 1) * n + k, i2 = (i + 1) * n + k + 1, i3 = i * n + k + 1;
                if (!ok[i0] || !ok[i1] || !ok[i2] || !ok[i3]) continue;
                For(cells, (pts[i0] + pts[i2]) * 0.5f).Quad(pts[i0], pts[i1], pts[i2], pts[i3], alphas[k], alphas[k], alphas[k + 1], alphas[k + 1]);
            }
    }

    private static bool NearStreet(float x, float z, float clear)
    {
        foreach (TestDriveCity.Street s in TestDriveCity.Streets)
        {
            float lat = s.eastWest ? z : x, along = s.eastWest ? x : z;
            float lo = Mathf.Min(s.from, s.to) - clear, hi = Mathf.Max(s.from, s.to) + clear;
            if (Mathf.Abs(lat - s.centre) < clear && along > lo && along < hi) return true;
        }
        return false;
    }

    private static readonly RaycastHit[] hits = new RaycastHit[16];

    /// <summary>
    /// The ground's height at (x, z): the highest up-facing hit below 0.35 m (road, sidewalk, curb, lawn, lot) of a ray
    /// from 1.5 m down; benches, planters, bins, cars and buildings stand higher or move. Fallback otherwise.
    /// </summary>
    private static float GroundY(float x, float z, float fallback)
    {
        int count = Physics.RaycastNonAlloc(new Ray(new Vector3(x, 1.5f, z), Vector3.down), hits, 4f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        float best = float.NegativeInfinity;
        for (int i = 0; i < count; i++)
        {
            Collider c = hits[i].collider;
            if (c == null || c.attachedRigidbody != null || hits[i].normal.y < 0.8f) continue;
            float y = hits[i].point.y;
            if (y < 0.35f && y > best) best = y;
        }
        return float.IsNegativeInfinity(best) ? Mathf.Max(fallback, 0.03f) : best;
    }

    private static bool OnRoad(float x, float z, out float y)
    {
        y = 0.027f;
        int count = Physics.RaycastNonAlloc(new Ray(new Vector3(x, 1.5f, z), Vector3.down), hits, 4f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        float best = float.NegativeInfinity;
        bool road = false;
        for (int i = 0; i < count; i++)
        {
            Collider c = hits[i].collider;
            if (c == null || c.attachedRigidbody != null || hits[i].normal.y < 0.8f) continue;
            if (c.bounds.size.y >= 0.4f && !(c.bounds.size.x > 20f && c.bounds.size.z > 20f)) continue;
            if (hits[i].point.y <= best) continue;
            best = hits[i].point.y;
            road = c.name.IndexOf("Asphalt", System.StringComparison.OrdinalIgnoreCase) >= 0;
        }
        if (!float.IsNegativeInfinity(best)) y = best;
        return road;
    }

    // ------------------------------------------------------------------ road details

    // Atlas rectangles (u, v, width, height) in RoadDetails_Albedo.png (2048 x 2048, built from ambientCG
    // ManholeCover009, AsphaltDamageSet001/002 and generated cells; see the folders' SOURCE.txt).
    private static readonly Rect Manhole = new Rect(0f, 0.25f, 0.25f, 0.25f);
    private static readonly Rect Gully = new Rect(0.25f, 0.25f, 0.125f, 0.25f);
    private static readonly Rect[] Oil = { new Rect(0.50781f, 0.36719f, 0.25f, 0.125f), new Rect(0.50781f, 0.23535f, 0.25f, 0.125f) };
    private static readonly Rect Patch = new Rect(0.78125f, 0.25f, 0.125f, 0.25f);
    private static readonly Rect[] Ravel =
    {
        new Rect(0f, 0.89258f, 0.41016f, 0.10742f), new Rect(0f, 0.79980f, 0.37598f, 0.08789f),
        new Rect(0f, 0.66699f, 0.25195f, 0.12793f), new Rect(0.25391f, 0.66943f, 0.24609f, 0.12549f),
    };
    private static readonly Rect SealCrack = new Rect(0f, 0.57031f, 0.40527f, 0.09277f);
    private static readonly Rect[] Stain =
    {
        new Rect(0.50781f, 0.81836f, 0.18311f, 0.18164f), new Rect(0.69824f, 0.78027f, 0.21973f, 0.21973f),
        new Rect(0.50781f, 0.54395f, 0.19189f, 0.22656f), new Rect(0.70801f, 0.60742f, 0.16992f, 0.16309f),
    };
    private static readonly Rect Wheel = new Rect(0.92773f, 0f, 0.0625f, 0.25f);

    private void BuildRoadDetails(Material material)
    {
        var cells = new Dictionary<long, Accum>();
        int count = 0;
        foreach (TestDriveCity.Street s in TestDriveCity.Streets)
        {
            float from = Mathf.Min(s.from, s.to), to = Mathf.Max(s.from, s.to);
            var random = new System.Random(unchecked(Mathf.RoundToInt(s.centre * 10f) * 7919 + Mathf.RoundToInt(from * 10f) * 31 + (s.eastWest ? 1 : 2)));
            // Junctions on this street (along-coordinates).
            var junctions = new List<float>();
            foreach (Vector2 j in TestDriveCity.Junctions)
            {
                float lat = s.eastWest ? j.y : j.x, along = s.eastWest ? j.x : j.y;
                if (Mathf.Abs(lat - s.centre) < 1f && along > from - 1f && along < to + 1f) junctions.Add(along);
            }

            // Manholes every 45-70 m per lane.
            foreach (float lane in Lanes)
                for (float a = from + (float)(random.NextDouble() * 40.0 + 10.0); a < to - 5f; a += 45f + (float)(random.NextDouble() * 25.0))
                    count += Decal(cells, s, junctions, a, lane + (float)(random.NextDouble() - 0.5) * 0.8f, 0.8f, 0.8f, (float)(random.NextDouble() * 360.0), Manhole);
            // Per 80 m: 1-2 utility patches (1.5 x 3 m), 1-3 sealed crack lines, one raveled area and one stain.
            for (float a0 = from; a0 < to - 20f; a0 += 80f)
            {
                int patches = 1 + random.Next(2);
                for (int i = 0; i < patches; i++)
                {
                    float a = a0 + (float)random.NextDouble() * 80f;
                    float lane = Lanes[random.Next(Lanes.Length)] + (float)(random.NextDouble() - 0.5);
                    bool across = random.NextDouble() < 0.3;
                    count += Decal(cells, s, junctions, a, lane, 1.5f, 3f, (across ? 90f : 0f) + (float)(random.NextDouble() - 0.5) * 4f, Patch);
                }
                int cracks = 1 + random.Next(3);
                for (int i = 0; i < cracks; i++)
                {
                    float a = a0 + (float)random.NextDouble() * 80f;
                    float lat = (float)(random.NextDouble() * 12.0 - 6.0);
                    float angle = random.NextDouble() < 0.5 ? (float)(random.NextDouble() * 30.0 - 15.0) + 90f : (float)(random.NextDouble() * 30.0 - 15.0);
                    count += Decal(cells, s, junctions, a, lat, 4f, 0.9f, angle, SealCrack, true);
                }
                {
                    Rect r = Ravel[random.Next(Ravel.Length)];
                    float w = 2.5f + (float)random.NextDouble() * 2f;
                    count += Decal(cells, s, junctions, a0 + (float)random.NextDouble() * 80f, (float)(random.NextDouble() * 10.0 - 5.0), w, w * r.height / r.width, (float)(random.NextDouble() * 20.0 - 10.0), r, true);
                    Rect st = Stain[random.Next(Stain.Length)];
                    float sw = 1.2f + (float)random.NextDouble() * 1.2f;
                    count += Decal(cells, s, junctions, a0 + (float)random.NextDouble() * 80f, Lanes[random.Next(Lanes.Length)], sw, sw * st.height / st.width, (float)(random.NextDouble() * 360.0), st);
                }
            }
            // Gully grates at both curbs every 30 m (0.4 x 0.8 m, the long side along the curb).
            for (float a = from + 15f; a < to - 5f; a += 30f)
                for (int side = -1; side <= 1; side += 2)
                    count += Decal(cells, s, junctions, a, side * 6.22f, 0.4f, 0.8f, 0f, Gully);
            // Oil stains on the lane centres 2-8 m before every junction (both approaches, both lanes of the approach).
            foreach (float j in junctions)
                for (int dir = -1; dir <= 1; dir += 2)
                    foreach (float laneAbs in new[] { 1.85f, 5.1f })
                    {
                        // Right-hand traffic: approaching from lower 'along' (dir -1 side) drives on the right of +along.
                        float lane = (s.eastWest ? -1f : 1f) * -dir * laneAbs;
                        float a = j + dir * (JunctionClear + 2f + (float)random.NextDouble() * 6f);
                        if (a < from + 2f || a > to - 2f) continue;
                        count += Decal(cells, s, null, a, lane + (float)(random.NextDouble() - 0.5) * 0.3f, 0.8f, 1.6f, (float)(random.NextDouble() * 20.0 - 10.0), Oil[random.Next(Oil.Length)]);
                    }
            // Polished wheel paths: two 0.6 m strips at +-0.85 m from each lane centre, in pieces between junctions.
            foreach (float lane in Lanes)
                for (int w = -1; w <= 1; w += 2)
                {
                    float lat = lane + w * 0.85f;
                    float a = from + 2f;
                    while (a < to - 2f)
                    {
                        float end = Mathf.Min(to - 2f, (Mathf.Floor(a / Cell) + 1f) * Cell);
                        foreach (float j in junctions)
                            if (j - JunctionClear > a && j - JunctionClear < end) end = j - JunctionClear;
                        bool blocked = false;
                        foreach (float j in junctions)
                            if (Mathf.Abs((a + end) * 0.5f - j) < JunctionClear) blocked = true;
                        if (end - a > 1f && !blocked) count += Path(cells, s, a, end, lat);
                        if (blocked)
                        {
                            float next = a + 1f;
                            foreach (float j in junctions)
                                if (Mathf.Abs(a - j) < JunctionClear + 0.5f) next = Mathf.Max(next, j + JunctionClear);
                            a = next;
                        }
                        else a = end + 0.05f;
                    }
                }
        }
        DecalCount = count;
        DecalTriangles = Emit(cells, "Road Details", material, true, transform);
    }

    private static Vector3 StreetPoint(TestDriveCity.Street s, float along, float lateral, float y) =>
        s.eastWest ? new Vector3(along, y, s.centre + lateral) : new Vector3(s.centre + lateral, y, along);

    /// <summary>One decal quad on the road; angle 0 puts its length along the street. 0 when it would leave the asphalt.</summary>
    private static int Decal(Dictionary<long, Accum> cells, TestDriveCity.Street s, List<float> junctions, float along, float lateral,
        float width, float length, float angle, Rect uv, bool rotateUv = false)
    {
        if (junctions != null)
            foreach (float j in junctions)
                if (Mathf.Abs(along - j) < JunctionClear + length * 0.5f) return 0;
        if (Mathf.Abs(lateral) + Mathf.Min(width, length) * 0.5f > 6.4f) lateral = Mathf.Sign(lateral) * (6.4f - Mathf.Min(width, length) * 0.5f);
        Vector3 c = StreetPoint(s, along, lateral, 0f);
        if (!OnRoad(c.x, c.z, out float y)) return 0;
        Vector3 streetDir = s.eastWest ? Vector3.right : Vector3.forward;
        Vector3 f = Quaternion.AngleAxis(angle, Vector3.up) * streetDir;
        // Every corner must lie on the asphalt (no decal hanging over a curb or a crossing plate).
        Vector3 r = Vector3.Cross(Vector3.up, f);
        for (int k = 0; k < 4; k++)
        {
            Vector3 p = c + r * (((k & 1) == 0 ? -0.5f : 0.5f) * width) + f * (((k & 2) == 0 ? -0.5f : 0.5f) * length);
            if (!OnRoad(p.x, p.z, out _)) return 0;
        }
        c.y = y + DecalLift;
        For(cells, c).Decal(c, f, width, length, uv, rotateUv);
        return 1;
    }

    private static int Path(Dictionary<long, Accum> cells, TestDriveCity.Street s, float a, float b, float lateral)
    {
        Vector3 p0 = StreetPoint(s, a, lateral, 0f), p1 = StreetPoint(s, b, lateral, 0f);
        Vector3 mid = (p0 + p1) * 0.5f;
        if (!OnRoad(p0.x, p0.z, out float y0) || !OnRoad(p1.x, p1.z, out float y1) || !OnRoad(mid.x, mid.z, out _)) return 0;
        Vector3 f = s.eastWest ? Vector3.right : Vector3.forward;
        Vector3 c = new Vector3(mid.x, (y0 + y1) * 0.5f + DecalLift, mid.z);
        // The strip's texture (soft edges across, faint streaks along) is stretched along the piece.
        For(cells, c).Decal(c, f, 0.6f, b - a, Wheel, false);
        return 1;
    }

    // ------------------------------------------------------------------ meshes

    private static Accum For(Dictionary<long, Accum> cells, Vector3 p)
    {
        long key = ((long)Mathf.FloorToInt(p.x / Cell) << 32) ^ (uint)Mathf.FloorToInt(p.z / Cell);
        if (!cells.TryGetValue(key, out Accum a))
        {
            a = new Accum { centre = new Vector3((Mathf.Floor(p.x / Cell) + 0.5f) * Cell, 0f, (Mathf.Floor(p.z / Cell) + 0.5f) * Cell) };
            cells[key] = a;
        }
        return a;
    }

    /// <summary>One mesh per cell under a root, static-batched together; decal cells get a LODGroup each.</summary>
    private static int Emit(Dictionary<long, Accum> cells, string name, Material material, bool lodCull, Transform parent)
    {
        var root = new GameObject(name);
        root.transform.SetParent(parent, false);
        int triangles = 0;
        var keys = new List<long>(cells.Keys);
        keys.Sort();
        var objects = new List<GameObject>();
        foreach (long key in keys)
        {
            Accum a = cells[key];
            if (a.indices.Count == 0) continue;
            var go = new GameObject(name + " Cell");
            go.transform.SetParent(root.transform, false);
            Mesh mesh = a.ToMesh(name + " Cell");
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var r = go.AddComponent<MeshRenderer>();
            Quiet(r, material);
            if (lodCull)
            {
                r.receiveShadows = true;
                r.lightProbeUsage = LightProbeUsage.BlendProbes;
                r.reflectionProbeUsage = ReflectionProbeUsage.BlendProbes;
                var lod = go.AddComponent<LODGroup>();
                lod.localReferencePoint = mesh.bounds.center;
                lod.SetLODs(new[] { new LOD(0.015f, new Renderer[] { r }) });
                // Sized as a typical 2.5 m decal, not the 40 m cell: the cell goes when its decals are under 1.5 % of
                // the screen height.
                lod.size = 2.5f;
            }
            triangles += a.indices.Count / 3;
            objects.Add(go);
        }
        if (objects.Count > 0) StaticBatchingUtility.Combine(objects.ToArray(), root);
        return triangles;
    }

    private sealed class Accum
    {
        public Vector3 centre;
        public readonly List<Vector3> vertices = new List<Vector3>();
        public readonly List<Color32> colours = new List<Color32>();
        public readonly List<Vector2> uvs = new List<Vector2>();
        public readonly List<int> indices = new List<int>();
        public bool hasUv;

        private void Tri(int a, int b, int c)
        {
            // Front faces up (clockwise seen from above).
            Vector3 n = Vector3.Cross(vertices[b] - vertices[a], vertices[c] - vertices[a]);
            if (n.y >= 0f) { indices.Add(a); indices.Add(b); indices.Add(c); }
            else { indices.Add(a); indices.Add(c); indices.Add(b); }
        }

        private int V(Vector3 p, float alpha, Vector2 uv)
        {
            vertices.Add(p);
            colours.Add(new Color32(255, 255, 255, (byte)Mathf.Clamp(Mathf.RoundToInt(alpha * 255f), 0, 255)));
            uvs.Add(uv);
            return vertices.Count - 1;
        }

        public void Quad(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float a0, float a1, float a2, float a3)
        {
            int i0 = V(p0, a0, Vector2.zero), i1 = V(p1, a1, Vector2.zero), i2 = V(p2, a2, Vector2.zero), i3 = V(p3, a3, Vector2.zero);
            Tri(i0, i1, i2);
            Tri(i0, i2, i3);
        }

        public void Disc(Vector3 c, float radius, float alpha)
        {
            int centre = V(c, alpha, Vector2.zero);
            const int segments = 8;
            int first = vertices.Count;
            for (int i = 0; i < segments; i++)
            {
                float t = i * Mathf.PI * 2f / segments;
                V(c + new Vector3(Mathf.Cos(t), 0f, Mathf.Sin(t)) * radius, 0f, Vector2.zero);
            }
            for (int i = 0; i < segments; i++) Tri(centre, first + i, first + (i + 1) % segments);
        }

        /// <summary>A soft rectangle around c: alpha inside, fading to 0 over <paramref name="soft"/> m at the rim.</summary>
        public void Blob(Vector3 c, Vector3 forward, float width, float length, float soft, float alpha)
        {
            Vector3 right = Vector3.Cross(Vector3.up, forward);
            float[] xs = { -width * 0.5f, -width * 0.5f + soft, width * 0.5f - soft, width * 0.5f };
            float[] zs = { -length * 0.5f, -length * 0.5f + soft, length * 0.5f - soft, length * 0.5f };
            int first = vertices.Count;
            for (int j = 0; j < 4; j++)
                for (int i = 0; i < 4; i++)
                {
                    bool inner = i > 0 && i < 3 && j > 0 && j < 3;
                    V(c + right * xs[i] + forward * zs[j], inner ? alpha : 0f, Vector2.zero);
                }
            for (int j = 0; j < 3; j++)
                for (int i = 0; i < 3; i++)
                {
                    int a = first + j * 4 + i;
                    Tri(a, a + 4, a + 5);
                    Tri(a, a + 5, a + 1);
                }
        }

        /// <summary>A decal quad: width across, length along <paramref name="forward"/>, the atlas rect's v along the length
        /// (or along the width when <paramref name="rotateUv"/>: for wide atlas elements laid along the street).</summary>
        public void Decal(Vector3 c, Vector3 forward, float width, float length, Rect uv, bool rotateUv)
        {
            hasUv = true;
            Vector3 right = Vector3.Cross(Vector3.up, forward);
            Vector3 hw = right * (width * 0.5f), hl = forward * (length * 0.5f);
            Vector2 u00 = new Vector2(uv.xMin, uv.yMin), u10 = new Vector2(uv.xMax, uv.yMin), u11 = new Vector2(uv.xMax, uv.yMax), u01 = new Vector2(uv.xMin, uv.yMax);
            int i0, i1, i2, i3;
            if (!rotateUv)
            {
                // u across (right), v along (forward)
                i0 = V(c - hw - hl, 1f, u00);
                i1 = V(c - hw + hl, 1f, u01);
                i2 = V(c + hw + hl, 1f, u11);
                i3 = V(c + hw - hl, 1f, u10);
            }
            else
            {
                // u along (forward), v across (right)
                i0 = V(c - hw - hl, 1f, u00);
                i1 = V(c - hw + hl, 1f, u10);
                i2 = V(c + hw + hl, 1f, u11);
                i3 = V(c + hw - hl, 1f, u01);
            }
            Tri(i0, i1, i2);
            Tri(i0, i2, i3);
        }

        public Mesh ToMesh(string name)
        {
            var mesh = new Mesh { name = name };
            if (vertices.Count > 65000) mesh.indexFormat = IndexFormat.UInt32;
            mesh.SetVertices(vertices);
            mesh.SetColors(colours);
            if (hasUv)
            {
                mesh.SetUVs(0, uvs);
                var normals = new List<Vector3>(vertices.Count);
                var tangents = new List<Vector4>(vertices.Count);
                for (int i = 0; i < vertices.Count; i++) normals.Add(Vector3.up);
                mesh.SetNormals(normals);
                mesh.SetTriangles(indices, 0);
                // Tangents from the UVs (each quad's u direction), so the atlas normals read right at any angle.
                mesh.RecalculateTangents();
            }
            else mesh.SetTriangles(indices, 0);
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
