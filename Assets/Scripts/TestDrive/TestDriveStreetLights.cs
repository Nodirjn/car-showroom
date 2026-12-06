using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// The street lanterns at night (every 'Warm Road LED' light, the scene's and the copies the city places). Created by
/// <see cref="TestDriveDayNight"/> while a test drive runs, destroyed (and every light put back as it was) when it
/// ends. Real lights only where they count: every 0.5 s the lanterns are sorted by distance to the camera and only the
/// nearest few light the street for real (48 on a PC, 6 on the Quest); every other lantern shows a cheap additive pool
/// on the ground instead. A lantern cross-fades over a second between its real light and its pool, so there is never a
/// double-bright pool and never a pop.
/// - PC (Forward+): point lights with a cut-off cookie cubemap (dark above the horizon, brighter along the street).
///   Wide spot cones get clipped by Forward+'s tiles into stair steps (Unity issues UUM-85566, UUM-98788), points do not.
/// - Quest (Forward): wide spots pointing down with an elongated 2D cookie.
/// - Every pool is one quad of a single mesh (one draw for all of them); the lamp heads are a second mesh: on a PC the
///   flat LED emitter at x14 HDR (it blooms) plus a faint camera-facing glare that keeps a far lamp visible where the
///   emitter is seen edge-on, on the Quest a 0.9 m camera-facing halo at x5.
/// Absolute values (3500 K, range 22 m), whatever the scene's editor intensity is. The range keeps each lantern's light a
/// pool about 20 m across on the ground: at 28 m the lanterns, 26 to 30 m apart, overlapped into one even wash.
/// </summary>
public sealed class TestDriveStreetLights : MonoBehaviour
{
    public const string LampName = "Warm Road LED";
    private const float SortInterval = 0.5f, FadeSeconds = 1f, Range = 22f;
    private const float PcIntensity = 80f, QuestIntensity = 70f;
    private const int PcBudget = 48, QuestBudget = 6;
    private const float PoolLength = 18f, PoolWidth = 10f;
    private static readonly Color LightColour = new Color(1f, 0.83f, 0.64f);      // about 3500 K
    // Linear colours (set as vectors: no sRGB conversion). The pool matches what the real light puts on the asphalt.
    private static readonly Vector4 PoolColour = new Vector4(1f, 0.78f, 0.52f, 1f) * 0.09f;
    private static readonly Vector4 HeadColour = new Vector4(1f, 0.85f, 0.6f, 1f);

    private sealed class Lamp
    {
        public Light light;
        // As found, to put back.
        public bool enabled;
        public LightType type;
        public float intensity, range, spotAngle, innerSpotAngle;
        public Color colour;
        public Texture cookie;
        public LightShadows shadows;
        public bool useTemperature;
        public Quaternion rotation;
        // Here.
        public Vector3 position;
        public Quaternion lit;
        public bool wanted;
        public float fade;      // 0 = pool only, 1 = real light only
        public float distance;
    }

    private readonly List<Lamp> lamps = new List<Lamp>();
    private bool quest, restored;
    private float level, nextSort = -1f;
    private Vector3 lastEye = new Vector3(1e6f, 0f, 0f);
    private int[] nearest = new int[0];
    private Material poolMaterial, headMaterial;
    private GameObject pools, heads;
    private Mesh poolMesh, headMesh;
    private Color32[] poolColours;
    private bool poolsDirty;
    private Cubemap cookieCube;
    private Texture2D cookieSpot, radial, halo;

    /// <summary>Number of lantern lights switched on right now (real lights).</summary>
    public int LitCount { get; private set; }
    /// <summary>The most lantern lights that were on at once during this drive (never above the budget).</summary>
    public int MaxLitCount { get; private set; }
    /// <summary>Real lantern lights at most: 48 on a PC, 6 on the Quest (fewer when the city has fewer lanterns).</summary>
    public int Budget => nearest.Length;
    public int LampCount => lamps.Count;

    public static TestDriveStreetLights Create(GameObject host)
    {
        var lights = host.AddComponent<TestDriveStreetLights>();
        lights.Collect();
        return lights;
    }

    /// <summary>0 by day, 1 at night: how far the lanterns are on.</summary>
    public void SetLevel(float value)
    {
        value = Mathf.Clamp01(value);
        if (Mathf.Abs(value - level) < 0.002f && (value > 0f) == (level > 0f)) return;
        bool wasOn = level > 0.01f;
        level = value;
        bool on = level > 0.01f;
        if (on && !wasOn) nextSort = -1f;
        if (pools != null) pools.SetActive(on);
        if (heads != null) heads.SetActive(on);
        if (poolMaterial != null) poolMaterial.SetVector("_Tint", PoolColour * level);
        if (headMaterial != null) headMaterial.SetVector("_Tint", HeadColour * ((quest ? 5f : 14f) * level));
        ApplyLights();
    }

    /// <summary>Every lantern light back as it was found; the glow meshes go.</summary>
    public void Restore()
    {
        if (restored) return;
        restored = true;
        if (lamps.Count > 0)
            Debug.Log("[Test Drive] Street lights: at most " + MaxLitCount + " of " + lamps.Count + " lantern lights were on at once (budget " + nearest.Length + ").");
        foreach (Lamp l in lamps)
        {
            if (l.light == null) continue;
            l.light.type = l.type;
            l.light.transform.rotation = l.rotation;
            l.light.intensity = l.intensity;
            l.light.range = l.range;
            l.light.spotAngle = l.spotAngle;
            l.light.innerSpotAngle = l.innerSpotAngle;
            l.light.color = l.colour;
            l.light.cookie = l.cookie;
            l.light.shadows = l.shadows;
            l.light.useColorTemperature = l.useTemperature;
            l.light.enabled = l.enabled;
        }
        if (pools != null) Destroy(pools);
        if (heads != null) Destroy(heads);
        foreach (Object o in new Object[] { poolMesh, headMesh, poolMaterial, headMaterial, cookieCube, cookieSpot, radial, halo })
            if (o != null) Destroy(o);
    }

    private void OnDestroy() => Restore();

    // ------------------------------------------------------------------ set up

    private void Collect()
    {
        quest = TestDriveCity.IsQuest;
        cookieCube = quest ? null : CutOffCube(32);
        cookieSpot = quest ? StreetSpot(128) : null;
        foreach (Light l in FindObjectsByType<Light>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            if (l.name != LampName) continue;
            var lamp = new Lamp
            {
                light = l, enabled = l.enabled, type = l.type, intensity = l.intensity, range = l.range, spotAngle = l.spotAngle,
                innerSpotAngle = l.innerSpotAngle, colour = l.color, cookie = l.cookie, shadows = l.shadows,
                useTemperature = l.useColorTemperature, rotation = l.transform.rotation, position = l.transform.position,
            };
            Vector3 road = RoadDirection(lamp.position, l.transform);
            lamp.lit = quest ? Quaternion.LookRotation(Vector3.down, road) : Quaternion.LookRotation(road, Vector3.up);
            lamps.Add(lamp);
        }
        nearest = new int[Mathf.Min(quest ? QuestBudget : PcBudget, lamps.Count)];
        BuildGlow();
        foreach (Lamp l in lamps) Configure(l);
        ApplyLights();
        Debug.Log("[Test Drive] Street lights: " + lamps.Count + " lanterns, " + nearest.Length + " real lights at most ("
                  + (quest ? "Quest spots" : "PC points with cut-off cookies") + ").");
    }

    /// <summary>The street the lantern stands on: +X along an east-west street, +Z along a north-south one.</summary>
    private static Vector3 RoadDirection(Vector3 p, Transform light)
    {
        float best = float.MaxValue;
        Vector3 direction = Vector3.zero;
        foreach (TestDriveCity.Street s in TestDriveCity.Streets)
        {
            float along = s.eastWest ? p.x : p.z, across = s.eastWest ? p.z : p.x;
            float outside = Mathf.Max(0f, s.from - along, along - s.to);
            float d = Mathf.Abs(across - s.centre) + outside * 2f;
            if (d < best) { best = d; direction = s.eastWest ? Vector3.right : Vector3.forward; }
        }
        if (direction != Vector3.zero) return direction;
        // No street registry: across the lantern's arm (the arm reaches over the carriageway along its +Z).
        Vector3 arm = light.parent != null ? light.parent.forward : light.forward;
        arm.y = 0f;
        if (arm.sqrMagnitude < 1e-4f) return Vector3.right;
        arm.Normalize();
        return Mathf.Abs(arm.x) > Mathf.Abs(arm.z) ? Vector3.forward : Vector3.right;
    }

    private void Configure(Lamp l)
    {
        Light light = l.light;
        light.useColorTemperature = false;
        light.color = LightColour;
        light.range = Range;
        light.shadows = LightShadows.None;
        light.transform.rotation = l.lit;
        if (quest)
        {
            light.type = LightType.Spot;
            light.spotAngle = 150f;
            light.innerSpotAngle = 100f;
            light.cookie = cookieSpot;
        }
        else
        {
            light.type = LightType.Point;
            light.cookie = cookieCube;
        }
    }

    // ------------------------------------------------------------------ frame

    private void Update()
    {
        if (level <= 0.01f || lamps.Count == 0) return;
        Camera eye = Camera.main;
        Vector3 p = eye != null ? eye.transform.position : Vector3.zero;
        // A jump of the camera (teleport, a cut) re-sorts at once and skips the cross-fade.
        float jump = (p - lastEye).sqrMagnitude;
        bool cut = jump > 20f * 20f;
        if (Time.unscaledTime >= nextSort || jump > 5f * 5f)
        {
            nextSort = Time.unscaledTime + SortInterval;
            lastEye = p;
            Sort(p);
        }
        float step = cut ? 1f : Time.unscaledDeltaTime / FadeSeconds;
        bool changed = false;
        // Fading out first: a lamp that is no longer among the nearest hands its light back to its pool. A newly
        // wanted lamp only switches its light on when a slot is free, so the lantern lights never exceed the budget,
        // not even during a cross-fade (it shows its pool until then).
        int active = 0;
        foreach (Lamp l in lamps)
        {
            if (!l.wanted && l.fade > 0f)
            {
                l.fade = Mathf.MoveTowards(l.fade, 0f, step);
                changed = true;
            }
            if (l.fade > 0f) active++;
        }
        foreach (Lamp l in lamps)
        {
            if (!l.wanted || l.fade >= 1f) continue;
            if (l.fade <= 0f)
            {
                if (active >= nearest.Length) continue;
                active++;
            }
            l.fade = Mathf.MoveTowards(l.fade, 1f, step);
            changed = true;
        }
        if (changed) ApplyLights();
        if (poolsDirty && poolMesh != null)
        {
            poolMesh.SetColors(poolColours);
            poolsDirty = false;
        }
    }

    /// <summary>The nearest lanterns get their real light (a selection, no allocation).</summary>
    private void Sort(Vector3 eye)
    {
        int n = nearest.Length, count = 0;
        for (int i = 0; i < lamps.Count; i++)
        {
            Lamp l = lamps[i];
            l.wanted = false;
            if (l.light == null) continue;
            l.distance = (l.position - eye).sqrMagnitude;
            if (n == 0) continue;
            int at = count < n ? count++ : n;
            if (at == n && l.distance >= lamps[nearest[n - 1]].distance) continue;
            if (at == n) at = n - 1;
            while (at > 0 && lamps[nearest[at - 1]].distance > l.distance)
            {
                nearest[at] = nearest[at - 1];
                at--;
            }
            nearest[at] = i;
        }
        for (int k = 0; k < count; k++) lamps[nearest[k]].wanted = true;
    }

    private void ApplyLights()
    {
        int lit = 0;
        float intensity = quest ? QuestIntensity : PcIntensity;
        for (int i = 0; i < lamps.Count; i++)
        {
            Lamp l = lamps[i];
            if (l.light == null) continue;
            bool on = level > 0.01f && l.fade > 0.001f;
            if (l.light.enabled != on) l.light.enabled = on;
            if (on)
            {
                l.light.intensity = intensity * level * l.fade;
                lit++;
            }
            if (poolColours != null)
            {
                byte a = (byte)Mathf.RoundToInt(255f * (1f - l.fade));
                int v = i * 4;
                if (poolColours[v].a != a)
                {
                    for (int k = 0; k < 4; k++) poolColours[v + k] = new Color32(255, 255, 255, a);
                    poolsDirty = true;
                }
            }
        }
        LitCount = lit;
        if (lit > MaxLitCount)
        {
            MaxLitCount = lit;
            if (lit == nearest.Length) Debug.Log("[Test Drive] Street lights: " + lit + " lantern lights on, the budget (" + (quest ? "Quest" : "PC") + ").");
        }
        if (poolsDirty && poolMesh != null)
        {
            poolMesh.SetColors(poolColours);
            poolsDirty = false;
        }
    }

    // ------------------------------------------------------------------ glow meshes

    private void BuildGlow()
    {
        Shader shader = Resources.Load<Shader>("TestDrive/CitySurfaces/LanternGlow");
        if (shader == null || !shader.isSupported || lamps.Count == 0)
        {
            if (lamps.Count > 0) Debug.LogWarning("[Test Drive] Resources/TestDrive/CitySurfaces/LanternGlow.shader is missing; lanterns without pools.");
            return;
        }
        radial = Radial(64, 1.6f, "Lantern Pool");
        halo = Radial(32, 3f, "Lantern Head");
        poolMaterial = new Material(shader) { name = "Lantern Pools", mainTexture = radial };
        poolMaterial.SetFloat("_Billboard", 0f);
        poolMaterial.SetFloat("_NearFade", 0f);
        headMaterial = new Material(shader) { name = "Lantern Heads", mainTexture = halo };
        // Every head quad is billboarded by its corner offsets (uv1); the PC's flat emitter quads have none, so they stay put.
        headMaterial.SetFloat("_Billboard", 1f);
        headMaterial.SetFloat("_NearFade", 0.5f);

        int n = lamps.Count;
        // Heads: on a PC the flat LED emitter under the luminaire plus a faint camera-facing glare (vertex alpha 0.3),
        // which keeps a distant lamp visible where the flat emitter is seen edge-on; on the Quest the 0.9 m halo only.
        int hq = quest ? 1 : 2;
        var pv = new Vector3[n * 4];
        var puv = new Vector2[n * 4];
        poolColours = new Color32[n * 4];
        var hv = new Vector3[n * 4 * hq];
        var huv = new Vector2[n * 4 * hq];
        var hoff = new Vector2[n * 4 * hq];
        var hcol = new Color32[n * 4 * hq];
        var tris = new int[n * 6];
        var htris = new int[n * 6 * hq];
        for (int i = 0; i < n; i++)
        {
            Lamp l = lamps[i];
            Vector3 road = l.lit * (quest ? Vector3.up : Vector3.forward);
            road.y = 0f;
            road = road.sqrMagnitude > 1e-4f ? road.normalized : Vector3.right;
            Vector3 across = Vector3.Cross(Vector3.up, road);
            Vector3 ground = new Vector3(l.position.x, GroundY(l.position), l.position.z);
            Vector3 a = road * (PoolLength * 0.5f), b = across * (PoolWidth * 0.5f);
            int v = i * 4;
            pv[v] = ground - a - b; pv[v + 1] = ground + a - b; pv[v + 2] = ground + a + b; pv[v + 3] = ground - a + b;
            Quad(puv, v);
            for (int k = 0; k < 4; k++) poolColours[v + k] = new Color32(255, 255, 255, 255);
            Triangles(tris, i * 6, v);

            // The LED emitter: the underside of the luminaire, along the lantern's arm.
            Transform root = l.light.transform.parent;
            Transform head = root != null ? root.Find("LED Luminaire") : null;
            Renderer hr = head != null ? head.GetComponent<Renderer>() : null;
            Vector3 emitter = hr != null ? new Vector3(hr.bounds.center.x, hr.bounds.min.y - 0.004f, hr.bounds.center.z)
                                         : l.position + Vector3.up * 0.07f;
            int h = i * 4 * hq;
            if (!quest)
            {
                Vector3 arm = root != null ? root.forward : Vector3.forward;
                arm.y = 0f;
                arm = arm.sqrMagnitude > 1e-4f ? arm.normalized : Vector3.forward;
                Vector3 side = Vector3.Cross(Vector3.up, arm);
                Vector3 c = arm * 0.55f, sd = side * 0.15f;
                hv[h] = emitter - c - sd; hv[h + 1] = emitter + c - sd; hv[h + 2] = emitter + c + sd; hv[h + 3] = emitter - c + sd;
                Quad(huv, h);
                for (int k = 0; k < 4; k++) hcol[h + k] = new Color32(255, 255, 255, 255);
                Triangles(htris, i * 6 * hq, h);
                h += 4;
            }
            // A halo round the lamp, turned to the camera in the shader (corner offsets in uv1).
            float r = quest ? 0.45f : 0.35f;
            byte alpha = quest ? (byte)255 : (byte)77;
            Vector3 centre = emitter - Vector3.up * 0.05f;
            for (int k = 0; k < 4; k++) { hv[h + k] = centre; hcol[h + k] = new Color32(255, 255, 255, alpha); }
            hoff[h] = new Vector2(-r, -r); hoff[h + 1] = new Vector2(r, -r); hoff[h + 2] = new Vector2(r, r); hoff[h + 3] = new Vector2(-r, r);
            Quad(huv, h);
            Triangles(htris, i * 6 * hq + (quest ? 0 : 6), h);
        }
        poolMesh = new Mesh { name = "Lantern Pools", indexFormat = n * 4 > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
        poolMesh.vertices = pv;
        poolMesh.uv = puv;
        poolMesh.colors32 = poolColours;
        poolMesh.triangles = tris;
        poolMesh.RecalculateBounds();
        poolMesh.MarkDynamic();
        headMesh = new Mesh { name = "Lantern Heads", indexFormat = n * 4 * hq > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
        headMesh.vertices = hv;
        headMesh.uv = huv;
        headMesh.uv2 = hoff;
        headMesh.colors32 = hcol;
        headMesh.triangles = htris;
        headMesh.RecalculateBounds();
        Bounds hb = headMesh.bounds;
        hb.Expand(1f);   // the billboards reach beyond their centres
        headMesh.bounds = hb;
        pools = GlowObject("Lantern Pools", poolMesh, poolMaterial);
        heads = GlowObject("Lantern Heads", headMesh, headMaterial);
        pools.SetActive(level > 0.01f);
        heads.SetActive(level > 0.01f);
    }

    private static GameObject GlowObject(string name, Mesh mesh, Material material)
    {
        var go = new GameObject(name);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var r = go.AddComponent<MeshRenderer>();
        r.sharedMaterial = material;
        r.shadowCastingMode = ShadowCastingMode.Off;
        r.receiveShadows = false;
        r.lightProbeUsage = LightProbeUsage.Off;
        r.reflectionProbeUsage = ReflectionProbeUsage.Off;
        r.allowOcclusionWhenDynamic = false;
        return go;
    }

    private static void Quad(Vector2[] uv, int v)
    {
        uv[v] = new Vector2(0f, 0f); uv[v + 1] = new Vector2(1f, 0f); uv[v + 2] = new Vector2(1f, 1f); uv[v + 3] = new Vector2(0f, 1f);
    }

    private static void Triangles(int[] tris, int t, int v)
    {
        tris[t] = v; tris[t + 1] = v + 2; tris[t + 2] = v + 1; tris[t + 3] = v; tris[t + 4] = v + 3; tris[t + 5] = v + 2;
    }

    /// <summary>The ground under a lantern: the highest surface below 0.5 m (road, curb or sidewalk, not a car).</summary>
    private static float GroundY(Vector3 lamp)
    {
        float best = float.NegativeInfinity;
        foreach (RaycastHit hit in Physics.RaycastAll(lamp + Vector3.down * 0.5f, Vector3.down, 15f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            if (hit.point.y < 0.5f && hit.point.y > best && hit.rigidbody == null) best = hit.point.y;
        return (float.IsNegativeInfinity(best) ? 0f : best) + 0.03f;
    }

    // ------------------------------------------------------------------ cookies and textures

    /// <summary>
    /// The PC lantern's cookie: no light above the horizon (a full cut-off luminaire), full below about 20 degrees
    /// down, brighter along the street (the light's +Z) than across it.
    /// </summary>
    private static Cubemap CutOffCube(int size)
    {
        var cube = new Cubemap(size, TextureFormat.R8, false) { name = "Lantern Cut-Off Cookie", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
        var px = new Color[size * size];
        for (int face = 0; face < 6; face++)
        {
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float u = (x + 0.5f) / size * 2f - 1f, v = (y + 0.5f) / size * 2f - 1f;
                    Vector3 d = FaceDirection((CubemapFace)face, u, v).normalized;
                    float value = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-0.05f, -0.35f, d.y)) * Mathf.Lerp(0.6f, 1f, Mathf.Abs(d.z));
                    px[y * size + x] = new Color(value, value, value, 1f);
                }
            cube.SetPixels(px, (CubemapFace)face);
        }
        cube.Apply(false, true);
        return cube;
    }

    /// <summary>Direction through texel (u, v) of a cubemap face, rows from the top (Unity's face layout).</summary>
    private static Vector3 FaceDirection(CubemapFace face, float u, float v)
    {
        switch (face)
        {
            case CubemapFace.PositiveX: return new Vector3(1f, -v, -u);
            case CubemapFace.NegativeX: return new Vector3(-1f, -v, u);
            case CubemapFace.PositiveY: return new Vector3(u, 1f, v);
            case CubemapFace.NegativeY: return new Vector3(u, -1f, -v);
            case CubemapFace.PositiveZ: return new Vector3(u, -v, 1f);
            default: return new Vector3(-u, -v, -1f);
        }
    }

    /// <summary>The Quest lantern's spot cookie: a pool longer along the street (the cookie's v) than across it.</summary>
    private static Texture2D StreetSpot(int size)
    {
        var t = new Texture2D(size, size, TextureFormat.R8, false) { name = "Lantern Spot Cookie", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
        var px = new Color[size * size];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float u = (x + 0.5f) / size * 2f - 1f, v = (y + 0.5f) / size * 2f - 1f;
                float r = Mathf.Sqrt(u * 1.8f * u * 1.8f + v * v);
                float value = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(1f, 0.55f, r));
                px[y * size + x] = new Color(value, value, value, 1f);
            }
        t.SetPixels(px);
        t.Apply(false, true);
        return t;
    }

    /// <summary>Soft round spot: 1 in the middle, smooth to 0 at the rim (no visible disc edge).</summary>
    private static Texture2D Radial(int size, float sharpness, string name)
    {
        var t = new Texture2D(size, size, TextureFormat.R8, false) { wrapMode = TextureWrapMode.Clamp, name = name };
        var px = new Color[size * size];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float dx = (x + 0.5f) / size * 2f - 1f, dy = (y + 0.5f) / size * 2f - 1f;
                float r = Mathf.Sqrt(dx * dx + dy * dy);
                float v = Mathf.Pow(Mathf.Clamp01(1f - r), sharpness);
                px[y * size + x] = new Color(v, v, v, 1f);
            }
        t.SetPixels(px);
        t.Apply(false, true);
        return t;
    }
}
