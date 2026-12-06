using UnityEngine;

/// <summary>
/// Time of day for the district while a test drive is on. The sun ("Exterior Daylight") rises in the east, crosses
/// the sky and sets in the west over <see cref="DayLengthMinutes"/> real minutes for a full 24 hours; its colour warms
/// towards the horizon, sky exposure, ambient light, reflections and fog darken with it, and at night a cool moonlight
/// comes from the moon that is actually in the sky: the sky blends from the day panorama into a starry, moonlit night
/// panorama (Resources/TestDriveSkyBlend.shader) turned so its moon sits where the moonlight comes from. The street
/// lanterns (<see cref="TestDriveStreetLights"/>) switch on at dusk and off at dawn. The drive starts in late afternoon
/// so the first sunset comes after a few minutes. Back in the showroom, the original lighting is restored.
/// Shader globals for the city's materials: _TestDriveDaylight (0 night .. 1 day) and _TestDriveWindowLit (the share of
/// lit windows: a few by day, most in the evening, fewer after midnight).
/// The street is lit indirectly by baked light probes (the 'Exterior Light Probe Grid'), baked by day: every probe-lit
/// object (the facades, the ground, the trees, the cars) ignores the ambient colours set here and stayed lit like day all
/// night. So while the drive runs the scene's probes are swapped for a copy whose coefficients follow the same curve as
/// the ambient sky colour (the asset itself is never changed), and put back afterwards.
/// </summary>
public sealed class TestDriveDayNight : MonoBehaviour
{
    /// <summary>Real minutes for one full day (24 game hours). 24 = one game hour per real minute.</summary>
    public const float DayLengthMinutes = 24f;
    public const float StartHour = 16.5f;
    /// <summary>The night panorama's moon (kloppenheim_02_puresky): u of its centre and its elevation in degrees.</summary>
    public const float MoonU = 0.599f, MoonElevation = 17f;
    public const float DayWindowLit = 0.12f;
    /// <summary>Night panorama exposure: lower on the Quest, whose Low renderer shows the sky without tone mapping.</summary>
    private static float NightExposure => TestDriveCity.IsQuest ? 0.055f : 0.08f;
    private const string SkyBlendMaterial = "TestDrive/CitySurfaces/Sky_Blend";
    private static readonly int DaylightId = Shader.PropertyToID("_TestDriveDaylight");
    private static readonly int WindowLitId = Shader.PropertyToID("_TestDriveWindowLit");

    private Light sun;
    private Material sky;
    private Material originalSky;
    private bool blendSky;
    private TestDriveStreetLights streetLights;

    // Original lighting.
    private Quaternion sunRotation;
    private float sunIntensity, ambientIntensity, reflectionIntensity, fogDensity, skyExposure = 1f, skyRotation;
    private Color sunColor, fogColor, skyTint = new Color(0.5f, 0.5f, 0.5f, 0.5f);
    private float sunShadowStrength;
    private LightShadows sunShadows;
    private float baseAzimuth;
    private bool running, captured;
    private UnityEngine.Rendering.AmbientMode ambientMode;
    private UnityEngine.Rendering.SphericalHarmonicsL2 ambientProbe;
    private Color daySky, dayEquator, dayGround;
    // The baked light probes: the scene's own, a copy driven by the time of day, its day coefficients, a scratch array.
    private LightProbes sceneProbes, timeProbes;
    private UnityEngine.Rendering.SphericalHarmonicsL2[] dayProbes, scaledProbes;
    private Color probeGain = new Color(-1f, -1f, -1f);
    /// <summary>Probe-lit objects at night get this share of the ambient sky's fall (their probes also hold the sun's
    /// bounce off the street, which is gone at night): 1 would only follow the sky colour.</summary>
    private const float NightProbeExtra = 0.8f;

    public float Hour { get; private set; } = StartHour;
    /// <summary>0 at night, 1 in full daylight.</summary>
    public float Daylight { get; private set; } = 1f;
    public bool IsNight => Daylight < 0.3f;
    /// <summary>The lanterns while a drive runs (null otherwise).</summary>
    public TestDriveStreetLights StreetLights => streetLights;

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
        // The scene's ambient light as three colours (sky, horizon, ground), read off its ambient probe, so the time
        // of day can drive it directly: changing the intensity of a skybox ambient does nothing until the probe is
        // re-baked, which is why the first night stayed lit like day in the shade and black in the open.
        ambientMode = RenderSettings.ambientMode;
        ambientProbe = RenderSettings.ambientProbe;
        var directions = new[] { Vector3.up, Vector3.forward, Vector3.down };
        var colours = new Color[3];
        ambientProbe.Evaluate(directions, colours);
        daySky = colours[0]; dayEquator = colours[1]; dayGround = colours[2];
        if (daySky.maxColorComponent < 0.05f) { daySky = new Color(0.55f, 0.62f, 0.72f); dayEquator = new Color(0.48f, 0.5f, 0.52f); dayGround = new Color(0.25f, 0.24f, 0.22f); }
        reflectionIntensity = RenderSettings.reflectionIntensity;
        fogColor = RenderSettings.fogColor;
        fogDensity = RenderSettings.fogDensity;
        originalSky = RenderSettings.skybox;
        if (originalSky != null && sky == null)
        {
            if (originalSky.HasProperty("_Exposure")) skyExposure = originalSky.GetFloat("_Exposure");
            if (originalSky.HasProperty("_Tint")) skyTint = originalSky.GetColor("_Tint");
            if (originalSky.HasProperty("_Rotation")) skyRotation = originalSky.GetFloat("_Rotation");
            // The day panorama and a moonlit night panorama in one sky (a copy: the asset is never changed).
            Material blend = Resources.Load<Material>(SkyBlendMaterial);
            Texture day = originalSky.HasProperty("_MainTex") ? originalSky.GetTexture("_MainTex") : null;
            if (blend != null && blend.shader != null && blend.shader.isSupported && day != null && blend.GetTexture("_NightTex") != null)
            {
                sky = new Material(blend) { name = "Test Drive Sky (time of day)" };
                sky.SetTexture("_DayTex", day);
                blendSky = true;
            }
            else
            {
                sky = new Material(originalSky) { name = originalSky.name + " (time of day)" };
                blendSky = false;
            }
        }
        if (sky != null) RenderSettings.skybox = sky;
        CaptureProbes();
        captured = true;
    }

    /// <summary>A copy of the scene's light probes for the time of day (made once, re-used by later drives), put in their place.</summary>
    private void CaptureProbes()
    {
        LightProbes current = LightmapSettings.lightProbes;
        if (current == null || current == timeProbes) return;
        if (timeProbes != null && current == sceneProbes)
        {
            LightmapSettings.lightProbes = timeProbes;
            probeGain = new Color(-1f, -1f, -1f);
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
            scaledProbes = new UnityEngine.Rendering.SphericalHarmonicsL2[dayProbes.Length];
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
        LightmapSettings.lightProbes = timeProbes;
        probeGain = new Color(-1f, -1f, -1f);
        Debug.Log("[Test Drive] Time of day: " + dayProbes.Length + " baked light probes follow the sky (day ambient sky "
                  + daySky.r.ToString("0.###") + ", " + daySky.g.ToString("0.###") + ", " + daySky.b.ToString("0.###") + ").");
    }

    /// <summary>Scales the probe copy by <paramref name="gain"/> per colour channel (only when it has moved).</summary>
    private void ScaleProbes(Color gain)
    {
        if (timeProbes == null || LightmapSettings.lightProbes != timeProbes) return;
        if (Mathf.Abs(gain.r - probeGain.r) < 0.004f && Mathf.Abs(gain.g - probeGain.g) < 0.004f && Mathf.Abs(gain.b - probeGain.b) < 0.004f) return;
        probeGain = gain;
        for (int i = 0; i < dayProbes.Length; i++)
        {
            UnityEngine.Rendering.SphericalHarmonicsL2 sh = dayProbes[i];
            for (int k = 0; k < 9; k++)
            {
                sh[0, k] *= gain.r;
                sh[1, k] *= gain.g;
                sh[2, k] *= gain.b;
            }
            scaledProbes[i] = sh;
        }
        timeProbes.bakedProbes = scaledProbes;
    }

    private void OnDestroy()
    {
        if (timeProbes == null) return;
        if (LightmapSettings.lightProbes == timeProbes && sceneProbes != null) LightmapSettings.lightProbes = sceneProbes;
        Destroy(timeProbes);
        timeProbes = null;
    }

    private void Restore()
    {
        if (streetLights != null)
        {
            streetLights.Restore();
            Destroy(streetLights);
            streetLights = null;
        }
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
        RenderSettings.ambientProbe = ambientProbe;
        RenderSettings.reflectionIntensity = reflectionIntensity;
        RenderSettings.fogColor = fogColor;
        RenderSettings.fogDensity = fogDensity;
        if (originalSky != null) RenderSettings.skybox = originalSky;
        if (timeProbes != null && LightmapSettings.lightProbes == timeProbes && sceneProbes != null) LightmapSettings.lightProbes = sceneProbes;
    }

    private void Update()
    {
        if (!running || sun == null) return;
        Hour = Mathf.Repeat(Hour + Time.deltaTime * 24f / (DayLengthMinutes * 60f), 24f);
        Apply();
    }

    private void Apply()
    {
        if (sun == null) return;
        // Sun path: up at 6:00, highest (62°) at 13:00, down at 20:00; azimuth sweeps east to west.
        float dayAngle = (Hour - 6f) / 14f * Mathf.PI;
        float elevation = Mathf.Sin(dayAngle) * 62f;
        if (Hour < 6f || Hour > 20f) elevation = -Mathf.Abs(Mathf.Sin((Hour < 6f ? Hour + 4f : Hour - 20f) / 10f * Mathf.PI)) * 30f - 2f;
        float azimuth = baseAzimuth + (Hour - 13f) * 15f;
        float moonYaw = azimuth + 180f;

        float day = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-5f, 12f, elevation));
        Daylight = day;
        float golden = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(2f, 28f, elevation));

        if (elevation > -1.5f)
        {
            sun.transform.rotation = Quaternion.Euler(Mathf.Max(elevation, 1f), azimuth, 0f);
            Color warm = Color.Lerp(sunColor, new Color(1f, 0.52f, 0.26f), golden * 0.85f);
            sun.color = warm;
            sun.intensity = sunIntensity * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-1.5f, 10f, elevation));
            sun.shadowStrength = 0.72f;
            if (sun.shadows != sunShadows) sun.shadows = sunShadows;
        }
        else
        {
            // Moonlight from the opposite side of the sky, from the moon in the night panorama (17° up, as there).
            float moon = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-1.5f, -8f, elevation));
            sun.transform.rotation = Quaternion.Euler(MoonElevation, moonYaw, 0f);
            sun.color = new Color(0.58f, 0.68f, 1f);
            // Lower than before (0.2 at 38°): at 17° up the moon strikes the facades almost head-on.
            sun.intensity = 0.1f * moon;
            sun.shadowStrength = 0.45f;
            // No moon shadows on the Quest: the faint moonlight's long shadows (17 degrees up) only showed the edge of
            // its two shadow cascades across the road, and the night saves the shadow pass.
            LightShadows moonShadows = TestDriveCity.IsQuest ? LightShadows.None : sunShadows;
            if (sun.shadows != moonShadows) sun.shadows = moonShadows;
        }

        // Night is dark but readable: a moonlit sky and the city's glow, not black.
        RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
        Color tint = new Color(1f, 0.82f, 0.7f);
        RenderSettings.ambientSkyColor = Color.Lerp(new Color(0.11f, 0.13f, 0.2f), Color.Lerp(daySky, daySky * tint, golden * 0.5f), day);
        RenderSettings.ambientEquatorColor = Color.Lerp(new Color(0.1f, 0.095f, 0.11f), Color.Lerp(dayEquator, dayEquator * tint, golden * 0.6f), day);
        RenderSettings.ambientGroundColor = Color.Lerp(new Color(0.06f, 0.05f, 0.045f), dayGround, day);
        // The baked probes follow the ambient sky: its colour now against the day's, channel by channel.
        Color now = RenderSettings.ambientSkyColor;
        float extra = Mathf.Lerp(NightProbeExtra, 1f, day);
        ScaleProbes(new Color(Gain(now.r, daySky.r) * extra, Gain(now.g, daySky.g) * extra, Gain(now.b, daySky.b) * extra, 1f));
        RenderSettings.reflectionIntensity = Mathf.Lerp(0.2f, reflectionIntensity, day);
        // Fog: a neutral night haze, thicker than by day (exponential squared: about 35 % at 300 m at night).
        Color nightFog = new Color(0.045f, 0.042f, 0.05f);
        Color duskFog = new Color(0.78f, 0.55f, 0.42f);
        RenderSettings.fogColor = Color.Lerp(nightFog, Color.Lerp(fogColor, duskFog, golden * 0.6f), day);
        RenderSettings.fogDensity = Mathf.Lerp(0.0022f, fogDensity, day);
        // For the sea and the shop glass (their shaders read these): sky, sun (or moon) and the shops' own light.
        Shader.SetGlobalColor("_TestDriveSkyTop", Color.Lerp(new Color(0.03f, 0.045f, 0.09f), RenderSettings.ambientSkyColor * 1.5f, day));
        Shader.SetGlobalColor("_TestDriveSkyHorizon", RenderSettings.fogColor * 1.1f);
        Shader.SetGlobalVector("_TestDriveSunDir", -sun.transform.forward);
        Shader.SetGlobalColor("_TestDriveSunColor", sun.color * sun.intensity);
        Shader.SetGlobalFloat("_TestDriveShopLight", Mathf.Lerp(1.0f, 0.75f, day));
        Shader.SetGlobalFloat(DaylightId, day);
        Shader.SetGlobalFloat(WindowLitId, WindowLit(Hour, day));

        if (sky != null)
        {
            float exposure = Mathf.Lerp(0.09f, skyExposure, day);
            Color skyColour = Color.Lerp(new Color(0.3f, 0.36f, 0.6f), Color.Lerp(skyTint, new Color(1f, 0.72f, 0.55f), golden * 0.5f), day);
            float rotation = Mathf.Repeat(skyRotation - (Hour - StartHour) * 3f, 360f);
            if (blendSky)
            {
                sky.SetFloat("_DayExposure", exposure);
                sky.SetColor("_DayTint", skyColour);
                sky.SetFloat("_DayRotation", rotation);
                sky.SetFloat("_Night", 1f - day);
                sky.SetFloat("_NightExposure", NightExposure);
                sky.SetFloat("_NightRotation", NightRotation(moonYaw));
            }
            else
            {
                if (sky.HasProperty("_Exposure")) sky.SetFloat("_Exposure", exposure);
                if (sky.HasProperty("_Tint")) sky.SetColor("_Tint", skyColour);
                if (sky.HasProperty("_Rotation")) sky.SetFloat("_Rotation", rotation);
            }
        }

        // Street lanterns: on at dusk, fading in as the light goes.
        float lampLevel = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.55f, 0.15f, day));
        if (streetLights != null) streetLights.SetLevel(lampLevel);
    }

    /// <summary>
    /// The night panorama's rotation (degrees, Skybox/Panoramic convention: the view direction is turned by minus the
    /// rotation before the lookup) that puts its moon in the direction the moonlight (a light with yaw
    /// <paramref name="moonYaw"/>) comes from.
    /// </summary>
    public static float NightRotation(float moonYaw)
    {
        // Towards the moon: minus the light's forward, horizontally (-sin yaw, -cos yaw); its angle atan2(z, x).
        float yaw = moonYaw * Mathf.Deg2Rad;
        float moonAngle = Mathf.Atan2(-Mathf.Cos(yaw), -Mathf.Sin(yaw)) * Mathf.Rad2Deg;
        // The panorama's moon is at u = 0.5 - angle / 360 (after the turn by -rotation).
        float textureAngle = (0.5f - MoonU) * 360f;
        return Mathf.Repeat(moonAngle - textureAngle, 360f);
    }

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
