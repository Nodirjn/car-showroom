using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Time of day for the district while a test drive is on. The sun ("Exterior Daylight") rises in the east at 6:00,
/// stands highest (50 degrees) at 13:00 and sets in the west at 20:00; one full day takes <see cref="DayLengthMinutes"/>
/// real minutes (the drive starts at <see cref="StartHour"/>), or the clock stands still on a preset
/// (<see cref="SetPreset"/>). Back in the showroom, the original lighting is restored.
/// - Sky and light come from measured sky keys (<see cref="TestDriveSkySet"/>: six sun-matched Poly Haven panoramas, their
///   suns painted out). The two keys nearest the sun's elevation are blended (noon at 45 degrees and above; mid-morning
///   or afternoon at 30-45; late afternoon at 12-30; sunset at 2-12; dusk at -6 to 2; below that the night), each turned
///   so its painted-out sun lies where the light comes from (<see cref="PanoramaRotation"/>), and the sky draws its own
///   sun disc there. Sun intensity and colour, the Trilight ambient and the horizon fog colour come from the same keys.
///   By day the sun's shadows are full (strength 1): a clear day is 4-8 to 1 between sun and shade.
/// - Night: a starry, moonlit panorama (Resources/TestDriveSkyBlend.shader) turned so its moon sits where the moonlight
///   comes from (0.045, shadows 0.6 on a PC); the ambient and the fog are the city's light, not black.
/// - The street lanterns and the shops' light (<see cref="TestDriveStreetLights"/>) switch on at dusk and off at dawn.
/// - Light probes: every baked probe outside the showroom pavilion (the 'Showroom Reflection Probe' bounds, grown by
///   2 m) gets the current Trilight ambient as its SH, so no fake bright ground bounce lights the city at any hour;
///   probes inside keep their baked values, scaled with the ambient sky (the asset itself is never changed).
/// - Reflections: one city-wide custom reflection probe holds the dominant key's cubemap (the night's at night), so
///   windows and paint never reflect a blue day sky at night; on a PC also box-projected realtime probes along the
///   streets (<see cref="TestDriveCityProbes"/>) and the city's colour grade (<see cref="TestDriveCityGrade"/>).
/// - The Quest (no tone mapping) gets the day's sun, ambient and sky at <see cref="QuestDayExposure"/>.
/// Shader globals for the city's materials: _TestDriveDaylight (0 night .. 1 day), _TestDriveWindowLit (the share of lit
/// windows), _TestDriveShopLight, _TestDriveSunDir, _TestDriveSunColor, _TestDriveSkyTop and _TestDriveSkyHorizon.
/// </summary>
public sealed class TestDriveDayNight : MonoBehaviour
{
    /// <summary>Real minutes for one full day (24 game hours). 24 = one game hour per real minute.</summary>
    public const float DayLengthMinutes = 24f;
    public const float StartHour = 16.5f;
    /// <summary>The sun's highest elevation (13:00), degrees.</summary>
    public const float SunPeak = 50f;
    /// <summary>The night panorama's moon (kloppenheim_02_puresky): u of its centre and its elevation in degrees.</summary>
    public const float MoonU = 0.599f, MoonElevation = 17f;
    public const float DayWindowLit = 0.12f;
    /// <summary>The Quest's day exposure (sun, ambient and sky by day; no tone mapping there).</summary>
    public const float QuestDayExposure = 1.1f;
    /// <summary>The Quest's open sky by day, on top of its day exposure: the Low renderer shows it without tone mapping
    /// or the PC grade's lift, and a clear noon sky is about as bright as sunlit pale concrete.</summary>
    public const float QuestSkyGain = 1.35f;
    /// <summary>The PC's day exposure of sun, ambient and sky (the grade's ACES tone mapper follows).</summary>
    public const float PcDayExposure = 1f;
    /// <summary>Share of the keys' fall (in log) the eye's adaptation gives back, and the street canyon's bounce of the
    /// horizontal sun into the horizon ambient.</summary>
    public const float Adaptation = 0.25f, StreetBounce = 0.12f, SkyHaze = 0.5f;
    /// <summary>City haze: the open sky's brightness, seen and as ambient, against the pure-sky panoramas (the keys
    /// store 1.3 in their ambient sky). Calibrated so the day frames keep the old overcast sky's mean brightness.</summary>
    public const float CityHaze = 2f;
    /// <summary>The PC's shade by day: its ACES tone mapper and the grade's contrast press the shade into the toe, so the
    /// sky and horizon ambient are lifted there to keep the sunlit to shaded facade ratio at 4-6 on screen (the Quest
    /// shows the scene's own ratio).</summary>
    public const float PcShadeLift = 1.25f;
    /// <summary>The moonlight's intensity and its shadow strength on a PC.</summary>
    public const float MoonIntensity = 0.045f, MoonShadowStrength = 0.6f;
    /// <summary>Night panorama exposure: lower on the Quest, whose Low renderer shows the sky without tone mapping.</summary>
    private static float NightExposure => TestDriveCity.IsQuest ? 0.055f : 0.08f;
    private const string SkyBlendMaterial = "TestDrive/CitySurfaces/Sky_Blend";
    private static readonly int DaylightId = Shader.PropertyToID("_TestDriveDaylight");
    private static readonly int WindowLitId = Shader.PropertyToID("_TestDriveWindowLit");

    // Night values (linear).
    private static readonly Color NightSky = new Color(0.022f, 0.028f, 0.045f), NightEquator = new Color(0.03f, 0.027f, 0.03f), NightGround = new Color(0.012f, 0.011f, 0.010f);
    private static readonly Color NightFog = new Color(0.05f, 0.045f, 0.042f);
    private const float DayFogDensity = 0.0011f, DuskFogDensity = 0.0014f, NightFogDensity = 0.0022f;

    /// <summary>Presets (the clock stops): name and hour.</summary>
    public static readonly string[] PresetNames = { "midday", "golden", "blue", "night" };
    public static readonly float[] PresetHours = { 13.0f, 18.6f, 20.1f, 22.5f };

    private Light sun;
    private Material sky;
    private Material originalSky;
    private bool blendSky, keySky;
    private TestDriveStreetLights streetLights;
    private TestDriveCityProbes cityProbes;
    private TestDriveCityGrade grade;
    private ReflectionProbe cityProbe;
    private Texture cityProbeTexture;
    private TestDriveSkySet skySet;
    private TestDriveSkySet.Key[] keys;
    private int noonKey = -1, morningKey = -1, afternoonKey = -1, lateKey = -1, sunsetKey = -1, duskKey = -1;
    private Texture skyTexA, skyTexB;

    // Original lighting.
    private Quaternion sunRotation;
    private float sunIntensity, ambientIntensity, reflectionIntensity, fogDensity, skyExposure = 1f, skyRotation;
    private Color sunColor, fogColor, skyTint = new Color(0.5f, 0.5f, 0.5f, 0.5f);
    private Color ambientSkyColour, ambientEquatorColour, ambientGroundColour;
    private float sunShadowStrength;
    private LightShadows sunShadows;
    private float baseAzimuth;
    private bool running, captured, fogOn;
    private FogMode fogMode;
    private AmbientMode ambientMode;
    private SphericalHarmonicsL2 ambientProbe;
    private Color daySky;
    // The baked light probes: the scene's own, a copy driven by the time of day, its day coefficients, a scratch array,
    // which of them are inside the showroom pavilion.
    private LightProbes sceneProbes, timeProbes;
    private SphericalHarmonicsL2[] dayProbes, timeValues;
    private bool[] inside;
    private int insideCount;
    private Color lastSky = new Color(-1f, -1f, -1f), lastEquator, lastGround;
    // SH coefficient vectors that evaluate to 1, y and y*y (fitted once with SphericalHarmonicsL2.Evaluate).
    private static float[] shConstant, shLinear, shSquare;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics() => shConstant = shLinear = shSquare = null;

    public float Hour { get; private set; } = StartHour;
    /// <summary>0 at night, 1 in full daylight.</summary>
    public float Daylight { get; private set; } = 1f;
    public bool IsNight => Daylight < 0.3f;
    /// <summary>The lanterns while a drive runs (null otherwise).</summary>
    public TestDriveStreetLights StreetLights => streetLights;
    /// <summary>Whether the clock moves (false on a preset).</summary>
    public bool ClockRunning { get; set; } = true;
    /// <summary>The sun's elevation now (degrees; negative below the horizon) and the night sky's share (0..1).</summary>
    public float SunElevation { get; private set; }
    public float NightSkyShare { get; private set; }
    /// <summary>The two sky keys in use and the blend between them (for logs and checks).</summary>
    public string KeyA { get; private set; } = string.Empty;
    public string KeyB { get; private set; } = string.Empty;
    public float KeyBlend { get; private set; }

    public static TestDriveDayNight Create(Transform parent)
    {
        var go = new GameObject("Test Drive Time of Day");
        go.transform.SetParent(parent, false);
        TestDriveDayNight world = go.AddComponent<TestDriveDayNight>();
        world.enabled = false;
        return world;
    }

    public void SetRunning(bool on)
    {
        if (on == running) return;
        if (on)
        {
            Capture();
            if (sun == null) return;
            running = true;
            enabled = true;
            if (streetLights == null) streetLights = TestDriveStreetLights.Create(gameObject);
            CreateReflections();
            Apply();
        }
        else
        {
            running = false;
            enabled = false;
            Restore();
        }
    }

    /// <summary>Jumps to an hour of the day (0..24) and applies it at once (for tools and checks).</summary>
    public void SetHour(float h)
    {
        Hour = Mathf.Repeat(h, 24f);
        if (running) Apply();
    }

    /// <summary>
    /// A preset with the clock stopped: 'midday' 13:00, 'golden' 18:36, 'blue' 20:06, 'night' 22:30. Any other name
    /// (or null) starts the clock again from where it stands.
    /// </summary>
    public void SetPreset(string name)
    {
        for (int i = 0; i < PresetNames.Length; i++)
        {
            if (!string.Equals(PresetNames[i], name, System.StringComparison.OrdinalIgnoreCase)) continue;
            ClockRunning = false;
            SetHour(PresetHours[i]);
            return;
        }
        ClockRunning = true;
    }

    private void Capture()
    {
        GameObject found = GameObject.Find("Exterior Daylight");
        sun = found != null ? found.GetComponent<Light>() : RenderSettings.sun;
        if (sun == null) return;
        sunRotation = sun.transform.rotation;
        sunIntensity = sun.intensity;
        sunColor = sun.color;
        sunShadowStrength = sun.shadowStrength;
        sunShadows = sun.shadows;
        baseAzimuth = sun.transform.eulerAngles.y;
        ambientIntensity = RenderSettings.ambientIntensity;
        ambientMode = RenderSettings.ambientMode;
        ambientProbe = RenderSettings.ambientProbe;
        ambientSkyColour = RenderSettings.ambientSkyColor;
        ambientEquatorColour = RenderSettings.ambientEquatorColor;
        ambientGroundColour = RenderSettings.ambientGroundColor;
        var directions = new[] { Vector3.up };
        var colours = new Color[1];
        ambientProbe.Evaluate(directions, colours);
        daySky = colours[0];
        if (daySky.maxColorComponent < 0.05f) daySky = new Color(0.55f, 0.62f, 0.72f);
        reflectionIntensity = RenderSettings.reflectionIntensity;
        fogColor = RenderSettings.fogColor;
        fogDensity = RenderSettings.fogDensity;
        fogMode = RenderSettings.fogMode;
        fogOn = RenderSettings.fog;
        keys = TestDriveSkySet.Keys();
        skySet = TestDriveSkySet.Load();
        noonKey = Index("noon"); morningKey = Index("mid_morning"); afternoonKey = Index("afternoon");
        lateKey = Index("late_afternoon"); sunsetKey = Index("sunset"); duskKey = Index("dusk_2");
        originalSky = RenderSettings.skybox;
        if (originalSky != null && sky == null)
        {
            if (originalSky.HasProperty("_Exposure")) skyExposure = originalSky.GetFloat("_Exposure");
            if (originalSky.HasProperty("_Tint")) skyTint = originalSky.GetColor("_Tint");
            if (originalSky.HasProperty("_Rotation")) skyRotation = originalSky.GetFloat("_Rotation");
            // The day keys and a moonlit night panorama in one sky (a copy: the asset is never changed).
            Material blend = Resources.Load<Material>(SkyBlendMaterial);
            Texture day = originalSky.HasProperty("_MainTex") ? originalSky.GetTexture("_MainTex") : null;
            if (blend != null && blend.shader != null && blend.shader.isSupported && day != null && blend.GetTexture("_NightTex") != null)
            {
                sky = new Material(blend) { name = "Test Drive Sky (time of day)" };
                sky.SetTexture("_DayTex", day);
                blendSky = true;
                keySky = skySet != null && sky.HasProperty("_DayTexA");
                sky.SetFloat("_DayKeys", keySky ? 1f : 0f);
                // The night as the brief measured it: a small moon (no 3 degree bloom), a fifth of the stars, the city's glow.
                sky.SetFloat("_NightMax", 6f);
                sky.SetFloat("_StarCut", 0.7f);
                // The PC's ACES tone mapper takes the low end down: its glow is stronger, so the horizon reads at 0.01 or more.
                sky.SetVector("_GlowColor", TestDriveCity.IsQuest ? new Vector4(0.06f, 0.04f, 0.025f, 0f) : new Vector4(0.1f, 0.066f, 0.042f, 0f));
                sky.SetFloat("_GlowFalloff", 4f);
                sky.SetVector("_GlowZenith", new Vector4(0.004f, 0.004f, 0.006f, 0f));
                sky.SetFloat("_SunDiscMax", TestDriveCity.IsQuest ? 8f : 60f);
                sky.SetFloat("_SunDiscSize", 0.27f);
            }
            else
            {
                sky = new Material(originalSky) { name = originalSky.name + " (time of day)" };
                blendSky = false;
                keySky = false;
            }
        }
        if (sky != null) RenderSettings.skybox = sky;
        CaptureProbes();
        captured = true;
        Debug.Log("[Test Drive] Time of day: " + keys.Length + " sky keys" + (keySky ? " (panoramas)" : skySet == null ? " (measured table; the sky set is missing, old day panorama)" : "") +
                  ", start " + StartHour.ToString("0.0#") + ", one day in " + DayLengthMinutes.ToString("0.#") + " min, sun peak " + SunPeak + " deg.");
    }

    private int Index(string id)
    {
        for (int i = 0; i < keys.Length; i++) if (keys[i] != null && keys[i].id == id) return i;
        return -1;
    }

    // ------------------------------------------------------------------ reflections

    private void CreateReflections()
    {
        if (cityProbe == null)
        {
            var go = new GameObject("Test Drive City Sky Probe");
            go.transform.SetParent(transform, false);
            go.transform.position = new Vector3(0f, 0f, 60f);
            cityProbe = go.AddComponent<ReflectionProbe>();
            cityProbe.mode = ReflectionProbeMode.Custom;
            cityProbe.importance = 0;
            cityProbe.size = new Vector3(2000f, 400f, 2000f);
            cityProbe.center = Vector3.zero;
            cityProbe.boxProjection = false;
            cityProbe.blendDistance = 0f;
            cityProbeTexture = null;
        }
        if (cityProbes == null && !TestDriveCity.IsQuest) cityProbes = TestDriveCityProbes.Create(transform, PavilionBounds());
        if (grade == null && !TestDriveCity.IsQuest) grade = TestDriveCityGrade.Create(transform);
    }

    /// <summary>The showroom pavilion: the bounds of the scene's 'Showroom Reflection Probe', grown by 2 m.</summary>
    private static Bounds PavilionBounds()
    {
        foreach (ReflectionProbe p in FindObjectsByType<ReflectionProbe>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (!p.name.StartsWith("Showroom", System.StringComparison.Ordinal)) continue;
            Bounds b = p.bounds;
            b.Expand(4f);
            return b;
        }
        return new Bounds(new Vector3(0f, -1000f, 0f), Vector3.zero);
    }

    // ------------------------------------------------------------------ light probes

    /// <summary>A copy of the scene's light probes for the time of day (made once, re-used by later drives), put in their place.</summary>
    private void CaptureProbes()
    {
        LightProbes current = LightmapSettings.lightProbes;
        if (current == null || current == timeProbes) return;
        if (timeProbes != null && current == sceneProbes)
        {
            LightmapSettings.lightProbes = timeProbes;
            lastSky = new Color(-1f, -1f, -1f);
            return;
        }
        sceneProbes = current;
        if (sceneProbes.count == 0) return;
        if (timeProbes != null) Destroy(timeProbes);
        timeProbes = null;
        try
        {
            dayProbes = sceneProbes.bakedProbes;
            timeProbes = Instantiate(sceneProbes);
            timeProbes.name = sceneProbes.name + " (time of day)";
            timeValues = new SphericalHarmonicsL2[dayProbes.Length];
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[Test Drive] Time of day: the light probes cannot be copied (" + e.Message + "); they stay as baked.");
            timeProbes = null;
            return;
        }
        if (timeProbes == null || dayProbes == null || dayProbes.Length != timeProbes.count)
        {
            if (timeProbes != null) Destroy(timeProbes);
            timeProbes = null;
            return;
        }
        Bounds pavilion = PavilionBounds();
        Vector3[] positions = sceneProbes.positions;
        inside = new bool[dayProbes.Length];
        insideCount = 0;
        for (int i = 0; i < inside.Length && i < positions.Length; i++)
            if (pavilion.Contains(positions[i])) { inside[i] = true; insideCount++; }
        LightmapSettings.lightProbes = timeProbes;
        lastSky = new Color(-1f, -1f, -1f);
        Debug.Log("[Test Drive] Time of day: " + dayProbes.Length + " baked light probes; " + (dayProbes.Length - insideCount) +
                  " outside the showroom take the Trilight ambient, " + insideCount + " inside keep their baked light (scaled).");
    }

    /// <summary>
    /// The probes for the ambient now: outside the pavilion the Trilight SH, inside the baked SH scaled per channel by the
    /// ambient sky against the day's (only when the ambient has moved).
    /// </summary>
    private void UpdateProbes(Color skyColour, Color equator, Color ground, SphericalHarmonicsL2 sh)
    {
        if (timeProbes == null || LightmapSettings.lightProbes != timeProbes) return;
        if (Close(skyColour, lastSky) && Close(equator, lastEquator) && Close(ground, lastGround)) return;
        lastSky = skyColour; lastEquator = equator; lastGround = ground;
        Color gain = new Color(Gain(skyColour.r, daySky.r), Gain(skyColour.g, daySky.g), Gain(skyColour.b, daySky.b));
        for (int i = 0; i < dayProbes.Length; i++)
        {
            if (!inside[i]) { timeValues[i] = sh; continue; }
            SphericalHarmonicsL2 s = dayProbes[i];
            for (int k = 0; k < 9; k++)
            {
                s[0, k] *= gain.r;
                s[1, k] *= gain.g;
                s[2, k] *= gain.b;
            }
            timeValues[i] = s;
        }
        timeProbes.bakedProbes = timeValues;
    }

    private static bool Close(Color a, Color b) =>
        Mathf.Abs(a.r - b.r) <= 0.002f + 0.01f * b.r && Mathf.Abs(a.g - b.g) <= 0.002f + 0.01f * b.g && Mathf.Abs(a.b - b.b) <= 0.002f + 0.01f * b.b;

    /// <summary>
    /// An SH whose value for a normal n is the Trilight ambient: sky straight up, equator on the horizon, ground straight
    /// down, quadratic in n.y between them (a + b y + c y^2). The basis vectors are fitted once against
    /// SphericalHarmonicsL2.Evaluate, so the result is in Unity's own convention.
    /// </summary>
    public static SphericalHarmonicsL2 Trilight(Color skyColour, Color equator, Color ground)
    {
        FitBasis();
        var sh = new SphericalHarmonicsL2();
        for (int ch = 0; ch < 3; ch++)
        {
            float s = skyColour[ch], e = equator[ch], g = ground[ch];
            float a = e, b = (s - g) * 0.5f, c = (s + g) * 0.5f - e;
            for (int k = 0; k < 9; k++) sh[ch, k] = a * shConstant[k] + b * shLinear[k] + c * shSquare[k];
        }
        return sh;
    }

    private static void FitBasis()
    {
        if (shConstant != null) return;
        // 26 directions (cube faces, edges and corners), the response of every basis coefficient, least squares.
        var dirs = new Vector3[26];
        int n = 0;
        for (int x = -1; x <= 1; x++)
            for (int y = -1; y <= 1; y++)
                for (int z = -1; z <= 1; z++)
                    if (x != 0 || y != 0 || z != 0) dirs[n++] = new Vector3(x, y, z).normalized;
        var m = new float[26, 9];
        var values = new Color[26];
        for (int k = 0; k < 9; k++)
        {
            var unit = new SphericalHarmonicsL2();
            unit[0, k] = 1f;
            unit.Evaluate(dirs, values);
            for (int i = 0; i < 26; i++) m[i, k] = values[i].r;
        }
        shConstant = Solve(m, dirs, 0);
        shLinear = Solve(m, dirs, 1);
        shSquare = Solve(m, dirs, 2);
    }

    /// <summary>Least squares (normal equations, Gauss-Jordan with a small ridge) for target 1, y or y^2.</summary>
    private static float[] Solve(float[,] m, Vector3[] dirs, int power)
    {
        var a = new double[9, 10];
        for (int r = 0; r < 9; r++)
        {
            for (int c = 0; c < 9; c++)
            {
                double sum = 0;
                for (int i = 0; i < dirs.Length; i++) sum += m[i, r] * m[i, c];
                a[r, c] = sum + (r == c ? 1e-9 : 0);
            }
            double rhs = 0;
            for (int i = 0; i < dirs.Length; i++) rhs += m[i, r] * (power == 0 ? 1.0 : power == 1 ? dirs[i].y : dirs[i].y * dirs[i].y);
            a[r, 9] = rhs;
        }
        for (int p = 0; p < 9; p++)
        {
            int best = p;
            for (int r = p + 1; r < 9; r++) if (System.Math.Abs(a[r, p]) > System.Math.Abs(a[best, p])) best = r;
            for (int c = 0; c < 10; c++) { double t = a[p, c]; a[p, c] = a[best, c]; a[best, c] = t; }
            double d = a[p, p];
            if (System.Math.Abs(d) < 1e-12) continue;
            for (int c = 0; c < 10; c++) a[p, c] /= d;
            for (int r = 0; r < 9; r++)
            {
                if (r == p) continue;
                double f = a[r, p];
                if (f == 0) continue;
                for (int c = 0; c < 10; c++) a[r, c] -= f * a[p, c];
            }
        }
        var result = new float[9];
        for (int k = 0; k < 9; k++) result[k] = (float)a[k, 9];
        return result;
    }

    private void OnDestroy()
    {
        DestroyReflections();
        if (timeProbes == null) return;
        if (LightmapSettings.lightProbes == timeProbes && sceneProbes != null) LightmapSettings.lightProbes = sceneProbes;
        Destroy(timeProbes);
        timeProbes = null;
    }

    private void DestroyReflections()
    {
        if (cityProbes != null) { cityProbes.Restore(); Destroy(cityProbes.gameObject); cityProbes = null; }
        if (grade != null) { grade.Restore(); Destroy(grade.gameObject); grade = null; }
        if (cityProbe != null) { Destroy(cityProbe.gameObject); cityProbe = null; }
        cityProbeTexture = null;
    }

    private void Restore()
    {
        if (streetLights != null)
        {
            streetLights.Restore();
            Destroy(streetLights);
            streetLights = null;
        }
        DestroyReflections();
        Shader.SetGlobalFloat(DaylightId, 1f);
        Shader.SetGlobalFloat(WindowLitId, DayWindowLit);
        if (!captured || sun == null) return;
        sun.transform.rotation = sunRotation;
        sun.intensity = sunIntensity;
        sun.color = sunColor;
        sun.shadowStrength = sunShadowStrength;
        sun.shadows = sunShadows;
        RenderSettings.ambientIntensity = ambientIntensity;
        RenderSettings.ambientMode = ambientMode;
        RenderSettings.ambientSkyColor = ambientSkyColour;
        RenderSettings.ambientEquatorColor = ambientEquatorColour;
        RenderSettings.ambientGroundColor = ambientGroundColour;
        RenderSettings.ambientProbe = ambientProbe;
        RenderSettings.reflectionIntensity = reflectionIntensity;
        RenderSettings.fogColor = fogColor;
        RenderSettings.fogDensity = fogDensity;
        RenderSettings.fogMode = fogMode;
        RenderSettings.fog = fogOn;
        if (originalSky != null) RenderSettings.skybox = originalSky;
        if (timeProbes != null && LightmapSettings.lightProbes == timeProbes && sceneProbes != null) LightmapSettings.lightProbes = sceneProbes;
    }

    private void Update()
    {
        if (!running || sun == null) return;
        if (ClockRunning) Hour = Mathf.Repeat(Hour + Time.deltaTime * 24f / (DayLengthMinutes * 60f), 24f);
        Apply();
    }

    /// <summary>The sun's elevation (degrees) at an hour: up at 6:00, 50 at 13:00, down at 20:00; below the horizon at night.</summary>
    public static float ElevationAt(float hour)
    {
        if (hour >= 6f && hour <= 20f) return Mathf.Sin((hour - 6f) / 14f * Mathf.PI) * SunPeak;
        // Below the horizon: down to -32 at 01:00, and 2 degrees more within the first quarter hour (no step at 20:00).
        float fromHorizon = hour < 6f ? 6f - hour : hour - 20f;
        return -Mathf.Abs(Mathf.Sin((hour < 6f ? hour + 4f : hour - 20f) / 10f * Mathf.PI)) * 30f - 2f * Mathf.SmoothStep(0f, 1f, Mathf.Min(fromHorizon * 4f, 1f));
    }

    private void Apply()
    {
        if (sun == null) return;
        float elevation = ElevationAt(Hour);
        SunElevation = elevation;
        float azimuth = baseAzimuth + (Hour - 13f) * 15f;
        float moonYaw = azimuth + 180f;

        float day = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-5f, 12f, elevation));
        Daylight = day;
        float golden = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(2f, 28f, elevation));
        float night = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-1.5f, -7.5f, elevation));
        NightSkyShare = night;
        float lampLevel = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.55f, 0.15f, day));
        bool quest = TestDriveCity.IsQuest;
        float exposureNow = Mathf.Lerp(1f, quest ? QuestDayExposure : PcDayExposure, day);

        // The two keys round the sun's elevation, and their blended values.
        PickKeys(elevation, Hour < 13f, out int ia, out int ib, out float t);
        TestDriveSkySet.Key a = keys[ia], b = keys[ib];
        KeyA = a.id; KeyB = b.id; KeyBlend = t;
        float keyExposure = Mathf.Exp(Mathf.Lerp(Mathf.Log(Mathf.Max(a.exposure, 1e-4f)), Mathf.Log(Mathf.Max(b.exposure, 1e-4f)), t));
        // The eye adapts as the light goes: a quarter of the keys' fall (in log) is given back, so twilight reads.
        exposureNow *= Mathf.Pow(keyExposure, -Adaptation);
        float scale = keyExposure * exposureNow;
        float keyIntensity = Mathf.Lerp(a.sunIntensity * a.exposure, b.sunIntensity * b.exposure, t) * exposureNow;
        Color keySun = Color.Lerp(a.sunColour, b.sunColour, t);
        // Colours blend linearly, exposures in log space (twilight fades exponentially with the sun's depth).
        float shadeLift = quest ? 1f : PcShadeLift;
        Color keyAmbientSky = Color.Lerp(a.ambientSky, b.ambientSky, t) * (scale * CityHaze / 1.3f * shadeLift);
        // The street's own bounce: sunlit facades and paving light the shaded ones (the panoramas have no city).
        float sunHorizontal = keyIntensity * Mathf.Max(0f, Mathf.Sin(elevation * Mathf.Deg2Rad));
        Color keyEquator = (Color.Lerp(a.ambientEquator, b.ambientEquator, t) * scale + keySun * (sunHorizontal * StreetBounce)) * shadeLift;
        Color keyGround = Color.Lerp(a.ambientGround, b.ambientGround, t) * scale;
        Color keyHorizon = Color.Lerp(a.horizon, b.horizon, t) * scale;

        if (elevation > -1.5f)
        {
            sun.transform.rotation = Quaternion.Euler(Mathf.Max(elevation, 1f), azimuth, 0f);
            sun.color = keySun.gamma;
            sun.intensity = keyIntensity * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-1.5f, 1.5f, elevation));
            sun.shadowStrength = 1f;
            if (sun.shadows != sunShadows) sun.shadows = sunShadows;
        }
        else
        {
            // Moonlight from the opposite side of the sky, from the moon in the night panorama (17 degrees up, as there).
            float moon = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-1.5f, -8f, elevation));
            sun.transform.rotation = Quaternion.Euler(MoonElevation, moonYaw, 0f);
            sun.color = new Color(0.58f, 0.68f, 1f);
            sun.intensity = MoonIntensity * moon;
            sun.shadowStrength = MoonShadowStrength;
            // No moon shadows on the Quest: the faint moonlight's long shadows only showed the edge of its two shadow
            // cascades across the road, and the night saves the shadow pass.
            LightShadows moonShadows = quest ? LightShadows.None : sunShadows;
            if (sun.shadows != moonShadows) sun.shadows = moonShadows;
        }

        // Ambient (Trilight, linear): the keys by day, the city's light at night (it comes up with the lamps).
        float dayShare = 1f - night;
        Color skyColour = keyAmbientSky * dayShare + NightSky * lampLevel;
        Color equatorColour = keyEquator * dayShare + NightEquator * lampLevel;
        Color groundColour = keyGround * dayShare + NightGround * lampLevel;
        SphericalHarmonicsL2 sh = Trilight(skyColour, equatorColour, groundColour);
        RenderSettings.ambientMode = AmbientMode.Trilight;
        RenderSettings.ambientSkyColor = skyColour.gamma;
        RenderSettings.ambientEquatorColor = equatorColour.gamma;
        RenderSettings.ambientGroundColor = groundColour.gamma;
        RenderSettings.ambientIntensity = 1f;
        RenderSettings.ambientProbe = sh;
        UpdateProbes(skyColour, equatorColour, groundColour, sh);
        RenderSettings.reflectionIntensity = 1f;

        // Fog (exponential squared): the key's horizon by day (about 10 % at 300 m), a little thicker at dusk, the
        // city's light at night (about 35 % at 300 m).
        float dusk = Mathf.Clamp01(1f - Mathf.Abs(elevation - 1f) / 9f) * dayShare;
        // The Quest shows the fog without tone mapping: its night haze a little lower, so the sky does not turn grey.
        Color fog = keyHorizon * dayShare + NightFog * (Mathf.Max(lampLevel * 0.6f, night) * (quest ? 0.6f : 1f));
        RenderSettings.fog = true;
        RenderSettings.fogMode = FogMode.ExponentialSquared;
        RenderSettings.fogColor = fog.gamma;
        RenderSettings.fogDensity = Mathf.Lerp(Mathf.Lerp(DayFogDensity, DuskFogDensity, dusk), NightFogDensity, night);

        // For the sea and the shop glass (their shaders read these): sky, sun (or moon) and the shops' own light.
        Shader.SetGlobalColor("_TestDriveSkyTop", (skyColour * 1.5f).gamma);
        Shader.SetGlobalColor("_TestDriveSkyHorizon", (fog * 1.1f).gamma);
        Shader.SetGlobalVector("_TestDriveSunDir", -sun.transform.forward);
        Shader.SetGlobalColor("_TestDriveSunColor", sun.color * sun.intensity);
        Shader.SetGlobalFloat("_TestDriveShopLight", Mathf.Lerp(1.0f, 0.75f, day));
        Shader.SetGlobalFloat(DaylightId, day);
        Shader.SetGlobalFloat(WindowLitId, WindowLit(Hour, day));

        if (sky != null)
        {
            float sunDisc = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-0.5f, 1.5f, elevation)) * (1f - night);
            if (blendSky)
            {
                if (keySky)
                {
                    if (skyTexA != a.panorama) { skyTexA = a.panorama; sky.SetTexture("_DayTexA", skyTexA); }
                    if (skyTexB != b.panorama) { skyTexB = b.panorama; sky.SetTexture("_DayTexB", skyTexB); }
                    sky.SetFloat("_DayBlend", t);
                    sky.SetFloat("_DayRotationA", PanoramaRotation(azimuth, a.sunU));
                    sky.SetFloat("_DayRotationB", PanoramaRotation(azimuth, b.sunU));
                    sky.SetFloat("_DayExposureA", a.exposure);
                    sky.SetFloat("_DayExposureB", b.exposure);
                    // The keys are blended linearly but their exposures in log space: rescale to the log blend.
                    float linear = Mathf.Lerp(a.exposure, b.exposure, t);
                    float skyGain = quest ? Mathf.Lerp(1f, QuestSkyGain, day) : 1f;
                    sky.SetFloat("_DayExposure", exposureNow * keyExposure / Mathf.Max(linear, 1e-5f) * skyGain);
                    // City haze: the open sky a little brighter (x1.3, as its ambient) and paler, towards the horizon's colour.
                    float haze = 1.6f * skyGain;
                    sky.SetVector("_SkyHaze", new Vector4(keyHorizon.r * haze, keyHorizon.g * haze, keyHorizon.b * haze, SkyHaze));
                    sky.SetFloat("_SkyLift", CityHaze);
                }
                else
                {
                    sky.SetFloat("_DayExposure", Mathf.Lerp(0.09f, skyExposure, day));
                    sky.SetColor("_DayTint", Color.Lerp(new Color(0.3f, 0.36f, 0.6f), Color.Lerp(skyTint, new Color(1f, 0.72f, 0.55f), golden * 0.5f), day));
                    sky.SetFloat("_DayRotation", skyRotation);
                }
                Color disc = keySun / Mathf.Max(keySun.maxColorComponent, 1e-4f);
                sky.SetVector("_SunDisc", new Vector4(disc.r * sunDisc, disc.g * sunDisc, disc.b * sunDisc, sunDisc > 0.001f ? 1f : 0f));
                sky.SetFloat("_Night", night);
                sky.SetFloat("_NightExposure", NightExposure);
                sky.SetFloat("_NightRotation", NightRotation(moonYaw));
            }
            else
            {
                if (sky.HasProperty("_Exposure")) sky.SetFloat("_Exposure", Mathf.Lerp(0.09f, skyExposure, day));
                if (sky.HasProperty("_Tint")) sky.SetColor("_Tint", Color.Lerp(new Color(0.3f, 0.36f, 0.6f), skyTint, day));
            }
        }

        // The city-wide sky probe: the dominant key's cubemap, the night's at night.
        if (cityProbe != null)
        {
            Texture cube = null;
            float intensity = 1f;
            if (night > 0.5f && skySet != null && skySet.nightCubemap != null)
            {
                cube = skySet.nightCubemap;
                intensity = NightExposure;
            }
            else
            {
                TestDriveSkySet.Key dominant = t < 0.5f ? a : b;
                cube = dominant.cubemap;
                intensity = dominant.exposure * exposureNow * (keyExposure / Mathf.Max(Mathf.Lerp(a.exposure, b.exposure, t), 1e-5f));
            }
            if (cube != null && cube != cityProbeTexture)
            {
                cityProbeTexture = cube;
                cityProbe.customBakedTexture = cube;
            }
            cityProbe.intensity = intensity;
            cityProbe.enabled = cube != null;
        }

        // Street lanterns: on at dusk, fading in as the light goes; the shops' spill follows the daylight.
        if (streetLights != null)
        {
            streetLights.SetDaylight(day);
            streetLights.SetLevel(lampLevel);
        }
        if (cityProbes != null) cityProbes.Track(day, lampLevel > 0.01f);
        if (grade != null) grade.Apply(day, golden, night);
    }

    /// <summary>
    /// The two keys whose sun elevations bracket <paramref name="elevation"/> (noon, mid-morning before 13:00 or afternoon
    /// after, late afternoon, sunset, dusk) and the blend from the first to the second.
    /// </summary>
    private void PickKeys(float elevation, bool morning, out int a, out int b, out float t)
    {
        int second = morning ? morningKey : afternoonKey;
        if (second < 0) second = morning ? afternoonKey : morningKey;
        // Top to bottom; a missing key is skipped.
        int k0 = noonKey, k1 = second, k2 = lateKey, k3 = sunsetKey, k4 = duskKey;
        int last = -1;
        a = b = 0;
        t = 0f;
        for (int i = 0; i < 5; i++)
        {
            int k = i == 0 ? k0 : i == 1 ? k1 : i == 2 ? k2 : i == 3 ? k3 : k4;
            if (k < 0) continue;
            if (last < 0)
            {
                if (elevation >= keys[k].sunElevation) { a = b = k; t = 0f; return; }
                last = k;
                a = b = k;
                continue;
            }
            float hi = keys[last].sunElevation, lo = keys[k].sunElevation;
            if (elevation >= lo)
            {
                a = last; b = k;
                t = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(hi, lo, elevation));
                return;
            }
            last = k;
            a = b = k;
        }
        t = 0f;
    }

    /// <summary>
    /// A panorama's rotation (degrees, Skybox/Panoramic convention: the view direction is turned by minus the rotation
    /// before the lookup) that puts the feature at u = <paramref name="u"/> (its sun or moon) in the direction a light
    /// with yaw <paramref name="lightYaw"/> comes from.
    /// </summary>
    public static float PanoramaRotation(float lightYaw, float u)
    {
        // Towards the light: minus its forward, horizontally (-sin yaw, -cos yaw); its angle atan2(z, x).
        float yaw = lightYaw * Mathf.Deg2Rad;
        float angle = Mathf.Atan2(-Mathf.Cos(yaw), -Mathf.Sin(yaw)) * Mathf.Rad2Deg;
        // The panorama's feature is at u = 0.5 - angle / 360 (after the turn by -rotation).
        float textureAngle = (0.5f - u) * 360f;
        return Mathf.Repeat(angle - textureAngle, 360f);
    }

    /// <summary>The night panorama's rotation that puts its moon where the moonlight (yaw <paramref name="moonYaw"/>) comes from.</summary>
    public static float NightRotation(float moonYaw) => PanoramaRotation(moonYaw, MoonU);

    /// <summary>
    /// Share of lit windows: 0.12 by day (daylight above 0.5), 0.55 from 18:00 to 23:00, 0.35 to 01:00, 0.12 to
    /// 05:00 and on, each step eased over half an hour.
    /// </summary>
    public static float WindowLit(float hour, float daylight)
    {
        float t = Mathf.Repeat(hour - 12f, 24f);   // 18:00 = 6, 23:00 = 11, 01:00 = 13
        float night = DayWindowLit
                      + (0.55f - DayWindowLit) * Step(t, 6f)
                      + (0.35f - 0.55f) * Step(t, 11f)
                      + (DayWindowLit - 0.35f) * Step(t, 13f);
        return Mathf.Lerp(night, DayWindowLit, Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.45f, 0.55f, daylight)));
    }

    private static float Gain(float now, float day) => Mathf.Clamp(now / Mathf.Max(day, 0.02f), 0f, 1.25f);

    private static float Step(float t, float at) => Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(at - 0.25f, at + 0.25f, t));
}
