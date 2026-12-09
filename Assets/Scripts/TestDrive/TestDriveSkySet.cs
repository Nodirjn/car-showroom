using UnityEngine;

/// <summary>
/// The day sky keys of the test drive (Resources/TestDrive/Sky/SkySet.asset, written by the editor tool
/// TestDriveSkyKeys): sun-matched Poly Haven panoramas (CC0) with their sun painted out, each with what it measured:
/// sun elevation, sun intensity (normal irradiance / pi) and colour, the three Trilight ambient colours (sky = upward
/// sky irradiance / pi x 1.3 for the city's haze, equator = the horizontal band's radiance, ground = 0.18 x (horizontal
/// sun + sky), tinted by the paving) and the horizon radiance for the fog. All colours are linear. <see cref="Key.exposure"/>
/// brings a key onto one physical scale: the photos are exposed differently (the sunset and dusk ones far brighter than
/// the light they show), so every key is scaled until its horizontal irradiance (sun x sin(elevation) + sky) follows a
/// clear sky's against the noon key: 0.82 at 40 degrees, 0.37 at 19, 0.09 at 6, 0.005 at -3 (civil twilight).
/// <see cref="TestDriveDayNight"/> blends the two keys nearest the sun's elevation. The same numbers live in
/// <see cref="Measured"/>, so the lighting works even without the asset (the sky then falls back to the old panorama).
/// </summary>
public sealed class TestDriveSkySet : ScriptableObject
{
    public const string ResourcePath = "TestDrive/Sky/SkySet";

    [System.Serializable]
    public sealed class Key
    {
        public string id;
        /// <summary>Equirectangular HDR panorama, sun removed (2048 BC6H on desktop, 1024 RGB9E5 on Android).</summary>
        public Texture2D panorama;
        /// <summary>The same sky as a 128 px glossy-convolved cubemap for the city's reflection probe.</summary>
        public Cubemap cubemap;
        /// <summary>u of the painted-out sun in the panorama (0.600 for every Qwantani key).</summary>
        public float sunU = 0.6f;
        public float sunElevation;
        public float sunIntensity;
        public Color sunColour = Color.white;
        public Color ambientSky, ambientEquator, ambientGround;
        public Color horizon;
        public float exposure = 1f;
    }

    public Key[] keys = new Key[0];
    /// <summary>The night panorama (kloppenheim_02) as a reflection cubemap, moon clamped.</summary>
    public Cubemap nightCubemap;
    /// <summary>Exposure of <see cref="nightCubemap"/> (the night sky's own exposure).</summary>
    public float nightExposure = 0.08f;

    public Key Find(string id)
    {
        foreach (Key k in keys) if (k != null && k.id == id) return k;
        return null;
    }

    // ------------------------------------------------------------------ the measured table

    private struct Row
    {
        public string id;
        public float elevation, intensity, exposure;
        public Color sun, skyUp, equator, horizon;
    }

    private static Row R(string id, float elevation, float intensity, Color sun, Color skyUp, Color equator, Color horizon, float exposure)
        => new Row { id = id, elevation = elevation, intensity = intensity, sun = sun, skyUp = skyUp, equator = equator, horizon = horizon, exposure = exposure };

    // Measured from the 2k HDRs (scratch Python: sun = the 2.5 deg cap's normal irradiance / pi; skyUp = upward sky
    // irradiance / pi; equator = mean radiance within 10 deg of the horizon; horizon = mean radiance 0-4 deg up). dusk_2
    // has no sun: its elevation is where the sun stands when it is shown (-3).
    private static readonly Row[] Rows =
    {
        R("mid_morning",    40.17f, 2.538f, new Color(1f, 0.932f, 0.842f), new Color(0.179f, 0.253f, 0.380f), new Color(0.376f, 0.435f, 0.499f), new Color(0.456f, 0.485f, 0.513f), 0.87f),
        R("noon",           49.83f, 2.350f, new Color(1f, 0.969f, 0.935f), new Color(0.104f, 0.155f, 0.256f), new Color(0.241f, 0.298f, 0.372f), new Color(0.315f, 0.355f, 0.400f), 1f),
        R("afternoon",      40.87f, 2.681f, new Color(1f, 0.950f, 0.887f), new Color(0.115f, 0.172f, 0.280f), new Color(0.316f, 0.383f, 0.467f), new Color(0.414f, 0.457f, 0.502f), 0.84f),
        R("late_afternoon", 19.07f, 2.465f, new Color(1f, 0.805f, 0.572f), new Color(0.323f, 0.423f, 0.571f), new Color(0.777f, 0.798f, 0.772f), new Color(0.850f, 0.818f, 0.740f), 0.65f),
        R("sunset",          6.06f, 1.095f, new Color(1f, 0.347f, 0.025f), new Color(0.563f, 0.752f, 1.080f), new Color(2.154f, 1.721f, 1.297f), new Color(2.498f, 1.823f, 1.185f), 0.216f),
        R("dusk_2",         -3.00f, 0f,     new Color(1f, 0.447f, 0.344f), new Color(1.178f, 1.065f, 1.585f), new Color(1.485f, 0.897f, 0.992f), new Color(1.011f, 0.685f, 0.840f), 0.0084f),
    };

    private static readonly Color GroundTint = new Color(0.95f, 0.92f, 0.85f);

    /// <summary>The keys' measured data (no textures): sky = skyUp x 1.3 (city haze), ground = 0.18 x (horizontal sun +
    /// skyUp) x the paving tint.</summary>
    public static Key[] Measured()
    {
        var keys = new Key[Rows.Length];
        for (int i = 0; i < Rows.Length; i++)
        {
            Row r = Rows[i];
            var k = new Key
            {
                id = r.id, sunU = 0.6f, sunElevation = r.elevation, sunIntensity = r.intensity, sunColour = r.sun,
                ambientSky = r.skyUp * 1.3f, ambientEquator = r.equator, horizon = r.horizon, exposure = r.exposure,
            };
            float sunH = r.intensity * Mathf.Max(0f, Mathf.Sin(r.elevation * Mathf.Deg2Rad));
            Color g = (r.sun * sunH + r.skyUp) * 0.18f;
            k.ambientGround = new Color(g.r * GroundTint.r, g.g * GroundTint.g, g.b * GroundTint.b, 1f);
            k.ambientSky.a = k.ambientEquator.a = k.horizon.a = k.sunColour.a = 1f;
            keys[i] = k;
        }
        return keys;
    }

    private static TestDriveSkySet loaded;
    private static Key[] fallback;
    private static bool tried;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        loaded = null;
        fallback = null;
        tried = false;
    }

    /// <summary>The set from Resources (null when it is missing or incomplete).</summary>
    public static TestDriveSkySet Load()
    {
        if (tried) return loaded;
        tried = true;
        loaded = Resources.Load<TestDriveSkySet>(ResourcePath);
        if (loaded == null || loaded.keys == null || loaded.keys.Length == 0) { loaded = null; return null; }
        foreach (Key k in loaded.keys)
            if (k == null || k.panorama == null) { Debug.LogWarning("[Test Drive] Sky set: key " + (k != null ? k.id : "null") + " has no panorama; the old day sky is used."); loaded = null; return null; }
        return loaded;
    }

    /// <summary>The keys to light by: the asset's, or the measured table without textures.</summary>
    public static Key[] Keys()
    {
        TestDriveSkySet set = Load();
        if (set != null) return set.keys;
        if (fallback == null) fallback = Measured();
        return fallback;
    }
}
