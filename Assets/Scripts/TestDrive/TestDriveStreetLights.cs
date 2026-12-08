using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// The street lanterns and the shops' light at night (every 'Warm Road LED' light, the scene's and the copies the city
/// places, and every shop door of <see cref="TestDriveCity.ShopDoors"/>). Created by <see cref="TestDriveDayNight"/> while
/// a test drive runs, destroyed (and every light put back as it was) when it ends. Real lights only where they count:
/// every 0.5 s the lanterns are sorted by distance to the camera and only the nearest few light the street for real
/// (40 lanterns and the 8 nearest shops on a PC, 48 real lights in all; 6 lanterns and no shop light on the Quest);
/// every other lantern shows a cheap additive pool on the ground instead, every other shop its sidewalk spill. A lamp
/// cross-fades over a second between its real light and its pool, so there is never a double-bright pool and never a pop.
/// - PC (Forward+): point lights (intensity 600, range 28 m; the brief's 380 calibrated against the damp asphalt) with a
///   batwing cookie cubemap: no light above the horizon,
///   v(t) = (cos 65 / cos t)^0.7 up to 65 degrees from straight down, 1 to 70, smoothly 0 at 76, times
///   lerp(0.75, 1, |direction along the street|), and 0.25 towards the houses behind the lamp (a house-side shield, so
///   the facades next to a lamp are not floodlit): about 4.5 under a lamp and 1.7-2.1 between lamps on the road.
///   Wide spot cones get clipped by Forward+'s tiles into stair steps (Unity issues UUM-85566, UUM-98788), points do not.
/// - Quest (Forward): wide spots pointing down (intensity 440: the road under the nearest lamp at 0.10 or more) with an
///   elongated 2D cookie; the pools at 0.45 to match (0.50 on a PC).
/// - Colour by street class (Mathf.CorrelatedColorTemperatureToRGB): the avenue (z 60) and Ocean Drive 4000 K LED, the
///   x = -96 street 2100 K sodium, every other street 3000 K; the light, its pool and its head share it.
/// - Shops: a soft 6 x 4 m spill on the sidewalk in front of every shop door (3000 K, 4500 K for pharmacies and offices),
///   (1 - daylight) x 0.35, all in one mesh; on a PC the 8 nearest also get a real 120 degree spot (25, 8 m, no shadows).
/// - Wet roads: one mesh of streaks (Resources/TestDriveWetStreak.shader), the reflection of every lamp head and shop front
///   laid on the road towards the camera through its mirror image, as strong as _TestDriveWetness x (1 - _TestDriveDaylight).
/// - Every pool is one quad of a single mesh (one draw for all of them); the lamp heads are a second mesh: on a PC the
///   flat LED emitter at x14 HDR (it blooms) plus a faint camera-facing glare that keeps a far lamp visible where the
///   emitter is seen edge-on, on the Quest a 0.9 m camera-facing halo at x5. Four draws in all.
/// </summary>
public sealed class TestDriveStreetLights : MonoBehaviour
{
    public const string LampName = "Warm Road LED";
    /// <summary>The wet streaks' layer (an unnamed one every camera draws): the city's reflection probes leave it out, so
    /// windows never reflect a streak laid out for the probe's own viewpoint.</summary>
    public const int StreakLayer = 3;
    private const float SortInterval = 0.5f, FadeSeconds = 1f, Range = 28f;
    private const float PcIntensity = 600f, QuestIntensity = 440f;
    private const int PcBudget = 48, QuestBudget = 6, PcShopLights = 8;
    private const float PoolLength = 18f, PoolWidth = 10f, PcPoolLevel = 0.5f, QuestPoolLevel = 0.45f;
    /// <summary>The PC lantern's light towards the houses behind it (a house-side shield), against the road side.</summary>
    private const float HouseSide = 0.25f;
    private const float ShopSpillWidth = 6f, ShopSpillDepth = 4f, ShopSpillLevel = 0.35f;
    private const float ShopIntensity = 25f, ShopRange = 8f, ShopAngle = 120f;
    /// <summary>Colour temperatures by street class (kelvin).</summary>
    public const float LedKelvin = 4000f, SodiumKelvin = 2100f, StreetKelvin = 3000f, ShopKelvin = 3000f, CoolShopKelvin = 4500f;
    private static readonly Vector3 Far = new Vector3(1e6f, 0f, 0f);

    private sealed class Lamp
    {
        public Light light;
        public bool owned;          // made here (a shop's spot): destroyed on Restore
        // As found, to put back.
        public bool enabled;
        public LightType type;
        public float intensity, range, spotAngle, innerSpotAngle;
        public Color colour;
        public Texture cookie;
        public LightShadows shadows;
        public bool useTemperature;
        public LightRenderMode renderMode;
        public Quaternion rotation;
        // Here.
        public Vector3 position;
        public Quaternion lit;
        public Color tint;          // linear, its brightest channel 1
        public bool wanted;
        public float fade;          // 0 = pool only, 1 = real light only
        public float distance;
    }

    /// <summary>Lamps of one kind (lanterns or shops): their real-light budget and their quads in the glow mesh.</summary>
    private sealed class Group
    {
        public readonly List<Lamp> lamps = new List<Lamp>();
        public int[] nearest = new int[0];
        public Color32[] colours;   // 4 per lamp, its quad in the glow mesh (alpha = 1 - fade)
        public Mesh mesh;
        public bool dirty;
        public float intensity;
        public int lit;
    }

    private readonly Group lanterns = new Group(), shops = new Group();
    private bool quest, restored;
    private float level, daylight = 1f, nextSort = -1f, wetness;
    private Vector3 lastEye = Far;
    private Material poolMaterial, headMaterial, spillMaterial, streakMaterial;
    private GameObject pools, heads, spills, streaks;
    private Mesh headMesh, streakMesh;
    private Cubemap cookieCube;
    private Texture2D cookieSpot, radial, halo;
    private static readonly int TintId = Shader.PropertyToID("_Tint");
    private static readonly int WetnessId = Shader.PropertyToID("_TestDriveWetness");

    /// <summary>Number of real lights switched on right now (lanterns and shop spots).</summary>
    public int LitCount { get; private set; }
    /// <summary>The most real lights that were on at once during this drive (never above the budget).</summary>
    public int MaxLitCount { get; private set; }
    /// <summary>Real lights at most: 48 on a PC (40 lanterns, 8 shops), 6 lanterns on the Quest (fewer when the city has fewer).</summary>
    public int Budget => lanterns.nearest.Length + shops.nearest.Length;
    public int LampCount => lanterns.lamps.Count;
    public int ShopCount => shops.lamps.Count;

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
        if (spills != null) spills.SetActive(on);
        if (poolMaterial != null) poolMaterial.SetVector(TintId, Vector4.one * ((quest ? QuestPoolLevel : PcPoolLevel) * level));
        if (headMaterial != null) headMaterial.SetVector(TintId, Vector4.one * ((quest ? 5f : 14f) * level));
        if (streakMaterial != null) streakMaterial.SetVector(TintId, Vector4.one * level);
        UpdateSpill();
        UpdateStreaks();
        ApplyLights();
    }

    /// <summary>The daylight (0 night .. 1 day) for the shops' spill: (1 - daylight) x 0.35.</summary>
    public void SetDaylight(float value)
    {
        value = Mathf.Clamp01(value);
        if (Mathf.Abs(value - daylight) < 0.002f) return;
        daylight = value;
        UpdateSpill();
    }

    /// <summary>Applies at once what the frame would apply for the current level: the nearest lamps sorted and fully on
    /// this frame, no cross-fade (for the shader warm-up and cuts).</summary>
    public void ApplyNow()
    {
        nextSort = -1f;
        lastEye = Far;
        wetness = Shader.GetGlobalFloat(WetnessId);
        UpdateStreaks();
        Step(true);
    }

    private void UpdateSpill()
    {
        if (spillMaterial != null) spillMaterial.SetVector(TintId, Vector4.one * (ShopSpillLevel * (1f - daylight)));
    }

    private void UpdateStreaks()
    {
        if (streaks == null) return;
        bool on = level > 0.01f && wetness * (1f - daylight) > 0.005f;
        if (streaks.activeSelf != on) streaks.SetActive(on);
    }

    /// <summary>Every lantern light back as it was found; the shops' spots and the glow meshes go.</summary>
    public void Restore()
    {
        if (restored) return;
        restored = true;
        if (lanterns.lamps.Count > 0)
            Debug.Log("[Test Drive] Street lights: at most " + MaxLitCount + " real lights were on at once (" + lanterns.lamps.Count +
                      " lanterns, " + shops.lamps.Count + " shops, budget " + Budget + ").");
        foreach (Lamp l in lanterns.lamps)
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
            l.light.renderMode = l.renderMode;
            l.light.enabled = l.enabled;
        }
        foreach (Lamp l in shops.lamps)
            if (l.owned && l.light != null) Destroy(l.light.gameObject);
        foreach (GameObject go in new[] { pools, heads, spills, streaks })
            if (go != null) Destroy(go);
        foreach (Object o in new Object[] { lanterns.mesh, shops.mesh, headMesh, streakMesh, poolMaterial, headMaterial, spillMaterial, streakMaterial, cookieCube, cookieSpot, radial, halo })
            if (o != null) Destroy(o);
    }

    private void OnDestroy() => Restore();

    // ------------------------------------------------------------------ set up

    private void Collect()
    {
        quest = TestDriveCity.IsQuest;
        cookieCube = quest ? null : BatwingCube(64);
        cookieSpot = quest ? StreetSpot(128) : null;
        lanterns.intensity = quest ? QuestIntensity : PcIntensity;
        shops.intensity = ShopIntensity;
        int led = 0, sodium = 0;
        foreach (Light l in FindObjectsByType<Light>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            if (l.name != LampName) continue;
            var lamp = new Lamp
            {
                light = l, enabled = l.enabled, type = l.type, intensity = l.intensity, range = l.range, spotAngle = l.spotAngle,
                innerSpotAngle = l.innerSpotAngle, colour = l.color, cookie = l.cookie, shadows = l.shadows,
                useTemperature = l.useColorTemperature, renderMode = l.renderMode, rotation = l.transform.rotation, position = l.transform.position,
            };
            float kelvin = StreetKelvin;
            Vector3 road = RoadDirection(lamp.position, l.transform, ref kelvin);
            if (kelvin == LedKelvin) led++;
            else if (kelvin == SodiumKelvin) sodium++;
            lamp.tint = Kelvin(kelvin);
            if (!quest)
            {
                // The light's +X towards the carriageway (the way its arm reaches), so the cookie's house side faces back.
                Vector3 arm = l.transform.parent != null ? l.transform.parent.forward : Vector3.zero;
                arm.y = 0f;
                if (arm.sqrMagnitude > 1e-4f && Vector3.Dot(Vector3.Cross(Vector3.up, road), arm) < 0f) road = -road;
            }
            lamp.lit = quest ? Quaternion.LookRotation(Vector3.down, road) : Quaternion.LookRotation(road, Vector3.up);
            lanterns.lamps.Add(lamp);
        }
        if (!quest)
        {
            foreach (TestDriveCity.ShopDoor door in TestDriveCity.ShopDoors)
            {
                bool cool = door.kind == "pharmacy" || door.kind == "office";
                var lamp = new Lamp { owned = true, position = door.position + Vector3.up * 3.3f + door.inward * 0.8f, tint = Kelvin(cool ? CoolShopKelvin : ShopKelvin) };
                var go = new GameObject("Shop Spill Light");
                go.transform.SetParent(transform, false);
                go.transform.position = lamp.position;
                Vector3 outward = -door.inward;
                outward.y = 0f;
                go.transform.rotation = Quaternion.LookRotation((Vector3.down + outward.normalized * 0.45f).normalized, outward.sqrMagnitude > 1e-4f ? outward : Vector3.forward);
                Light light = go.AddComponent<Light>();
                light.type = LightType.Spot;
                light.spotAngle = ShopAngle;
                light.innerSpotAngle = ShopAngle * 0.6f;
                light.range = ShopRange;
                light.shadows = LightShadows.None;
                light.useColorTemperature = false;
                light.color = lamp.tint.gamma;
                light.intensity = 0f;
                light.renderMode = LightRenderMode.ForcePixel;
                light.enabled = false;
                lamp.light = light;
                lamp.lit = go.transform.rotation;
                shops.lamps.Add(lamp);
            }
        }
        int shopLights = quest ? 0 : Mathf.Min(PcShopLights, shops.lamps.Count);
        lanterns.nearest = new int[Mathf.Min(quest ? QuestBudget : PcBudget - shopLights, lanterns.lamps.Count)];
        shops.nearest = new int[shopLights];
        BuildGlow();
        BuildSpill();
        BuildStreaks();
        foreach (Lamp l in lanterns.lamps) Configure(l);
        ApplyLights();
        Debug.Log("[Test Drive] Street lights: " + lanterns.lamps.Count + " lanterns (" + led + " 4000 K LED, " + sodium + " 2100 K sodium, " +
                  (lanterns.lamps.Count - led - sodium) + " 3000 K), " + TestDriveCity.ShopDoors.Count + " shop spills, " + Budget + " real lights at most (" +
                  (quest ? "Quest spots" : lanterns.nearest.Length + " lantern points with batwing cookies, " + shops.nearest.Length + " shop spots") + ").");
    }

    /// <summary>Linear colour of a colour temperature, its brightest channel 1.</summary>
    private static Color Kelvin(float kelvin)
    {
        Color c = Mathf.CorrelatedColorTemperatureToRGB(kelvin);
        float m = Mathf.Max(c.maxColorComponent, 1e-4f);
        return new Color(c.r / m, c.g / m, c.b / m, 1f);
    }

    /// <summary>The street the lantern stands on: +X along an east-west street, +Z along a north-south one; its class
    /// sets <paramref name="kelvin"/> (the avenue and Ocean Drive LED, the x = -96 street sodium).</summary>
    private static Vector3 RoadDirection(Vector3 p, Transform light, ref float kelvin)
    {
        float best = float.MaxValue;
        Vector3 direction = Vector3.zero;
        foreach (TestDriveCity.Street s in TestDriveCity.Streets)
        {
            float along = s.eastWest ? p.x : p.z, across = s.eastWest ? p.z : p.x;
            float outside = Mathf.Max(0f, s.from - along, along - s.to);
            float d = Mathf.Abs(across - s.centre) + outside * 2f;
            if (d >= best) continue;
            best = d;
            direction = s.eastWest ? Vector3.right : Vector3.forward;
            if (s.eastWest && (Mathf.Abs(s.centre - 60f) < 1f || Mathf.Abs(s.centre - TestDriveCity.OceanZ) < 1f)) kelvin = LedKelvin;
            else if (!s.eastWest && Mathf.Abs(s.centre + 96f) < 1f) kelvin = SodiumKelvin;
            else kelvin = StreetKelvin;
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
        light.color = l.tint.gamma;
        light.range = Range;
        light.shadows = LightShadows.None;
        light.transform.rotation = l.lit;
        // Important: on the Quest's forward renderer (four lights per object) a lantern wins its road slab's light slots
        // over the cars' lamps.
        light.renderMode = LightRenderMode.ForcePixel;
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

    private void Update() => Step(false);

    private void Step(bool now)
    {
        if (level <= 0.01f || (lanterns.lamps.Count == 0 && shops.lamps.Count == 0)) return;
        Camera eye = Camera.main;
        Vector3 p = eye != null ? eye.transform.position : Vector3.zero;
        // A jump of the camera (teleport, a cut) re-sorts at once and skips the cross-fade.
        float jump = (p - lastEye).sqrMagnitude;
        bool cut = now || jump > 20f * 20f;
        if (now || Time.unscaledTime >= nextSort || jump > 5f * 5f)
        {
            nextSort = Time.unscaledTime + SortInterval;
            lastEye = p;
            Sort(lanterns, p);
            Sort(shops, p);
            float wet = Shader.GetGlobalFloat(WetnessId);
            if (Mathf.Abs(wet - wetness) > 0.002f) { wetness = wet; UpdateStreaks(); }
        }
        float step = cut ? 1f : Time.unscaledDeltaTime / FadeSeconds;
        bool changed = Fade(lanterns, step);
        changed |= Fade(shops, step);
        if (changed) ApplyLights();
        Flush(lanterns);
        Flush(shops);
    }

    /// <summary>
    /// Fading out first: a lamp that is no longer among the nearest hands its light back to its pool. A newly wanted
    /// lamp only switches its light on when a slot is free, so the real lights never exceed the budget, not even during
    /// a cross-fade (it shows its pool until then).
    /// </summary>
    private static bool Fade(Group g, float step)
    {
        bool changed = false;
        int active = 0;
        foreach (Lamp l in g.lamps)
        {
            if (!l.wanted && l.fade > 0f)
            {
                l.fade = Mathf.MoveTowards(l.fade, 0f, step);
                changed = true;
            }
            if (l.fade > 0f) active++;
        }
        foreach (Lamp l in g.lamps)
        {
            if (!l.wanted || l.fade >= 1f) continue;
            if (l.fade <= 0f)
            {
                if (active >= g.nearest.Length) continue;
                active++;
            }
            l.fade = Mathf.MoveTowards(l.fade, 1f, step);
            changed = true;
        }
        return changed;
    }

    private static void Flush(Group g)
    {
        if (!g.dirty || g.mesh == null) return;
        g.mesh.SetColors(g.colours);
        g.dirty = false;
    }

    /// <summary>The nearest lamps of a group get their real light (a selection, no allocation).</summary>
    private static void Sort(Group g, Vector3 eye)
    {
        int[] nearest = g.nearest;
        List<Lamp> lamps = g.lamps;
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
        int lit = Apply(lanterns) + Apply(shops);
        LitCount = lit;
        if (lit > MaxLitCount)
        {
            MaxLitCount = lit;
            if (lit == Budget) Debug.Log("[Test Drive] Street lights: " + lit + " real lights on, the budget (" + (quest ? "Quest" : "PC") + ").");
        }
        Flush(lanterns);
        Flush(shops);
    }

    private int Apply(Group g)
    {
        int lit = 0;
        for (int i = 0; i < g.lamps.Count; i++)
        {
            Lamp l = g.lamps[i];
            if (l.light == null) continue;
            bool on = level > 0.01f && l.fade > 0.001f;
            if (l.light.enabled != on) l.light.enabled = on;
            if (on)
            {
                l.light.intensity = g.intensity * level * l.fade;
                lit++;
            }
            if (g.colours != null)
            {
                byte a = (byte)Mathf.RoundToInt(255f * (1f - l.fade));
                int v = i * 4;
                if (g.colours[v].a != a)
                {
                    for (int k = 0; k < 4; k++) g.colours[v + k].a = a;
                    g.dirty = true;
                }
            }
        }
        g.lit = lit;
        return lit;
    }

    // ------------------------------------------------------------------ glow meshes

    private Shader GlowShader()
    {
        Shader shader = Resources.Load<Shader>("TestDrive/CitySurfaces/LanternGlow");
        if (shader != null && shader.isSupported) return shader;
        Debug.LogWarning("[Test Drive] Resources/TestDrive/CitySurfaces/LanternGlow.shader is missing; lanterns without pools.");
        return null;
    }

    private static Color32 Vertex(Color tint, byte alpha) => new Color32((byte)Mathf.RoundToInt(255f * tint.r), (byte)Mathf.RoundToInt(255f * tint.g), (byte)Mathf.RoundToInt(255f * tint.b), alpha);

    private void BuildGlow()
    {
        List<Lamp> lamps = lanterns.lamps;
        if (lamps.Count == 0) return;
        Shader shader = GlowShader();
        if (shader == null) return;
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
        lanterns.colours = new Color32[n * 4];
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
            for (int k = 0; k < 4; k++) lanterns.colours[v + k] = Vertex(l.tint, 255);
            Triangles(tris, i * 6, v);

            Vector3 emitter = Emitter(l);
            int h = i * 4 * hq;
            if (!quest)
            {
                Transform root = l.light.transform.parent;
                Vector3 arm = root != null ? root.forward : Vector3.forward;
                arm.y = 0f;
                arm = arm.sqrMagnitude > 1e-4f ? arm.normalized : Vector3.forward;
                Vector3 side = Vector3.Cross(Vector3.up, arm);
                Vector3 c = arm * 0.55f, sd = side * 0.15f;
                hv[h] = emitter - c - sd; hv[h + 1] = emitter + c - sd; hv[h + 2] = emitter + c + sd; hv[h + 3] = emitter - c + sd;
                Quad(huv, h);
                for (int k = 0; k < 4; k++) hcol[h + k] = Vertex(l.tint, 255);
                Triangles(htris, i * 6 * hq, h);
                h += 4;
            }
            // A halo round the lamp, turned to the camera in the shader (corner offsets in uv1).
            float r = quest ? 0.45f : 0.35f;
            byte alpha = quest ? (byte)255 : (byte)77;
            Vector3 centre = emitter - Vector3.up * 0.05f;
            for (int k = 0; k < 4; k++) { hv[h + k] = centre; hcol[h + k] = Vertex(l.tint, alpha); }
            hoff[h] = new Vector2(-r, -r); hoff[h + 1] = new Vector2(r, -r); hoff[h + 2] = new Vector2(r, r); hoff[h + 3] = new Vector2(-r, r);
            Quad(huv, h);
            Triangles(htris, i * 6 * hq + (quest ? 0 : 6), h);
        }
        lanterns.mesh = new Mesh { name = "Lantern Pools", indexFormat = n * 4 > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
        lanterns.mesh.vertices = pv;
        lanterns.mesh.uv = puv;
        lanterns.mesh.colors32 = lanterns.colours;
        lanterns.mesh.triangles = tris;
        lanterns.mesh.RecalculateBounds();
        lanterns.mesh.MarkDynamic();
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
        pools = GlowObject("Lantern Pools", lanterns.mesh, poolMaterial);
        heads = GlowObject("Lantern Heads", headMesh, headMaterial);
        pools.SetActive(level > 0.01f);
        heads.SetActive(level > 0.01f);
    }

    /// <summary>The LED emitter: the underside of the luminaire, along the lantern's arm.</summary>
    private static Vector3 Emitter(Lamp l)
    {
        Transform root = l.light != null ? l.light.transform.parent : null;
        Transform head = root != null ? root.Find("LED Luminaire") : null;
        Renderer hr = head != null ? head.GetComponent<Renderer>() : null;
        return hr != null ? new Vector3(hr.bounds.center.x, hr.bounds.min.y - 0.004f, hr.bounds.center.z) : l.position + Vector3.up * 0.07f;
    }

    /// <summary>The shops' spill: a soft 6 x 4 m quad on the sidewalk in front of every shop door, all in one mesh.</summary>
    private void BuildSpill()
    {
        List<TestDriveCity.ShopDoor> doors = TestDriveCity.ShopDoors;
        if (doors.Count == 0) return;
        Shader shader = GlowShader();
        if (shader == null) return;
        if (radial == null) radial = Radial(64, 1.6f, "Lantern Pool");
        spillMaterial = new Material(shader) { name = "Shop Spill", mainTexture = radial };
        spillMaterial.SetFloat("_Billboard", 0f);
        spillMaterial.SetFloat("_NearFade", 0f);
        int n = doors.Count;
        var v = new Vector3[n * 4];
        var uv = new Vector2[n * 4];
        var tris = new int[n * 6];
        shops.colours = new Color32[n * 4];
        for (int i = 0; i < n; i++)
        {
            TestDriveCity.ShopDoor door = doors[i];
            Vector3 outward = -door.inward;
            outward.y = 0f;
            outward = outward.sqrMagnitude > 1e-4f ? outward.normalized : Vector3.forward;
            Vector3 along = Vector3.Cross(Vector3.up, outward);
            // The door point is 1.3 m out from the shop front; the spill reaches 4 m out from the front.
            Vector3 centre = door.position + outward * (ShopSpillDepth * 0.5f - 1.3f);
            centre.y = GroundY(new Vector3(centre.x, 1.5f, centre.z) + Vector3.up * 0.5f) + 0.01f;
            Vector3 a = along * (ShopSpillWidth * 0.5f), b = outward * (ShopSpillDepth * 0.5f);
            int k = i * 4;
            v[k] = centre - a - b; v[k + 1] = centre + a - b; v[k + 2] = centre + a + b; v[k + 3] = centre - a + b;
            Quad(uv, k);
            bool cool = door.kind == "pharmacy" || door.kind == "office";
            Color tint = i < shops.lamps.Count ? shops.lamps[i].tint : Kelvin(cool ? CoolShopKelvin : ShopKelvin);
            for (int j = 0; j < 4; j++) shops.colours[k + j] = Vertex(tint, 255);
            Triangles(tris, i * 6, k);
        }
        // On the Quest the shop group has no lamps (no real lights): the spill quads stay at full alpha.
        shops.mesh = new Mesh { name = "Shop Spill", indexFormat = n * 4 > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
        shops.mesh.vertices = v;
        shops.mesh.uv = uv;
        shops.mesh.colors32 = shops.colours;
        shops.mesh.triangles = tris;
        shops.mesh.RecalculateBounds();
        shops.mesh.MarkDynamic();
        if (shops.lamps.Count != n) shops.colours = null;   // no cross-fade without one lamp per quad
        spills = GlowObject("Shop Spill", shops.mesh, spillMaterial);
        spills.SetActive(level > 0.01f);
        UpdateSpill();
    }

    /// <summary>
    /// The wet road's streaks: one quad per lamp head and per shop front, all four corners at the point on the road
    /// below it; the vertex shader lays it on the road towards the camera, from that point to a little past where the
    /// light's mirror image is seen (uv: across -1..1, along 0..1; uv1: the light's half width and its height above the
    /// road).
    /// </summary>
    private void BuildStreaks()
    {
        Shader shader = Resources.Load<Shader>("TestDriveWetStreak");
        int lampCount = lanterns.lamps.Count, shopCount = TestDriveCity.ShopDoors.Count, n = lampCount + shopCount;
        if (n == 0) return;
        if (shader == null || !shader.isSupported) { Debug.LogWarning("[Test Drive] Resources/TestDriveWetStreak.shader is missing; no wet-road streaks."); return; }
        streakMaterial = new Material(shader) { name = "Wet Road Streaks" };
        // Blended by max with the road (never piling up). The Quest shows them without tone mapping or bloom: weaker there.
        streakMaterial.SetFloat("_Strength", quest ? 0.5f : 1f);
        var v = new Vector3[n * 4];
        var uv = new Vector2[n * 4];
        var size = new Vector2[n * 4];
        var col = new Color32[n * 4];
        var tris = new int[n * 6];
        for (int i = 0; i < n; i++)
        {
            Vector3 foot;
            Color tint;
            Vector2 s;
            byte weight;
            if (i < lampCount)
            {
                Lamp l = lanterns.lamps[i];
                Vector3 e = Emitter(l);
                float road = GroundY(l.position) + 0.01f;
                foot = new Vector3(e.x, road, e.z);
                tint = l.tint;
                s = new Vector2(0.3f, Mathf.Max(e.y - road, 1f));
                weight = 255;
            }
            else
            {
                TestDriveCity.ShopDoor door = TestDriveCity.ShopDoors[i - lampCount];
                Vector3 outward = -door.inward;
                outward.y = 0f;
                outward = outward.sqrMagnitude > 1e-4f ? outward.normalized : Vector3.forward;
                foot = door.position + outward * 1.2f;
                foot.y = GroundY(new Vector3(foot.x, 2f, foot.z)) + 0.01f;
                bool cool = door.kind == "pharmacy" || door.kind == "office";
                tint = Kelvin(cool ? CoolShopKelvin : ShopKelvin);
                s = new Vector2(1.6f, 1.8f);   // the lit shop window: 3.2 m wide, its centre 1.8 m up
                weight = 70;
            }
            int k = i * 4;
            for (int j = 0; j < 4; j++) { v[k + j] = foot; size[k + j] = s; col[k + j] = Vertex(tint, weight); }
            uv[k] = new Vector2(-1f, 0f); uv[k + 1] = new Vector2(1f, 0f); uv[k + 2] = new Vector2(1f, 1f); uv[k + 3] = new Vector2(-1f, 1f);
            Triangles(tris, i * 6, k);
        }
        streakMesh = new Mesh { name = "Wet Road Streaks", indexFormat = n * 4 > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
        streakMesh.vertices = v;
        streakMesh.uv = uv;
        streakMesh.uv2 = size;
        streakMesh.colors32 = col;
        streakMesh.triangles = tris;
        streakMesh.RecalculateBounds();
        Bounds b = streakMesh.bounds;
        b.Expand(new Vector3(400f, 1f, 400f));   // laid towards the camera in the vertex shader: never culled by its bounds
        streakMesh.bounds = b;
        streaks = GlowObject("Wet Road Streaks", streakMesh, streakMaterial);
        streaks.layer = StreakLayer;
        streakMaterial.SetVector(TintId, Vector4.one * level);
        streaks.SetActive(false);
        UpdateStreaks();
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

    /// <summary>The ground under a point: the highest surface below 0.5 m (road, curb or sidewalk, not a car).</summary>
    private static float GroundY(Vector3 lamp)
    {
        float best = float.NegativeInfinity;
        foreach (RaycastHit hit in Physics.RaycastAll(lamp + Vector3.down * 0.5f, Vector3.down, 15f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            if (hit.point.y < 0.5f && hit.point.y > best && hit.rigidbody == null) best = hit.point.y;
        return (float.IsNegativeInfinity(best) ? 0f : best) + 0.03f;
    }

    // ------------------------------------------------------------------ cookies and textures

    /// <summary>
    /// The PC lantern's batwing cookie, by the angle t from straight down: (cos 65 / cos t)^0.7 up to 65 degrees, 1 up
    /// to 70, smoothly 0 at 76 (no light above the horizon: a full cut-off luminaire); times lerp(0.75, 1, |d.z|), brighter
    /// along the street (the light's +Z) than across it, and down to <see cref="HouseSide"/> towards the houses (the
    /// light's -X; +X is turned over the carriageway).
    /// </summary>
    private static Cubemap BatwingCube(int size)
    {
        var cube = new Cubemap(size, TextureFormat.R8, false) { name = "Lantern Batwing Cookie", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
        var px = new Color[size * size];
        float cos65 = Mathf.Cos(65f * Mathf.Deg2Rad);
        for (int face = 0; face < 6; face++)
        {
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float u = (x + 0.5f) / size * 2f - 1f, v = (y + 0.5f) / size * 2f - 1f;
                    Vector3 d = FaceDirection((CubemapFace)face, u, v).normalized;
                    float t = Mathf.Acos(Mathf.Clamp(-d.y, -1f, 1f)) * Mathf.Rad2Deg;
                    float value;
                    if (t <= 65f) value = Mathf.Pow(cos65 / Mathf.Max(Mathf.Cos(t * Mathf.Deg2Rad), 1e-3f), 0.7f);
                    else if (t <= 70f) value = 1f;
                    else value = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(70f, 76f, t));
                    value *= Mathf.Lerp(0.75f, 1f, Mathf.Abs(d.z));
                    // House side (the light's -X, away from the carriageway): a shield keeps most of it off the facades.
                    value *= Mathf.Lerp(1f, HouseSide, Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.05f, 0.6f, -d.x)));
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
