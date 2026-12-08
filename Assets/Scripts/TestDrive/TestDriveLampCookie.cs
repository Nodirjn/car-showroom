using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Generated light textures for the cars' lamps. <see cref="LowBeam"/> is an ECE-style passing beam (UN R112 shape):
/// a sharp horizontal cut-off 0.57 deg below the horizon on the oncoming (left) side, a 15 deg step up on the kerb side
/// (the city drives on the right), a hot spot just below the cut-off a little to the right, a wide foreground fan and
/// almost nothing above the cut-off (B50L about 1% of the peak). It is projected by a spot light the way URP projects
/// spot cookies (a square perspective frustum of the spot angle), so the light itself carries the aim and stays
/// level-mounted (identity rotation): the beam dips when the nose pitches. <see cref="RoadPool"/> is the same beam's
/// footprint on the road, for the cheap additive pool of cars without a real light; <see cref="RearGlow"/> is the
/// half-round red sheen a tail lamp throws on the asphalt behind the bumper.
/// </summary>
public static class TestDriveLampCookie
{
    private static readonly Dictionary<long, Texture2D> beams = new Dictionary<long, Texture2D>();
    private static Texture2D roadPool, rearGlow;

    public const float RoadPoolHalfWidth = 9f, RoadPoolNear = 0.3f, RoadPoolFar = 30f;

    private static bool Desktop => QualitySettings.GetQualityLevel() > 1 && Application.platform != RuntimePlatform.Android;

    /// <summary>The low-beam cookie for a spot of <paramref name="spotAngle"/> degrees, n x n, cached.</summary>
    public static Texture2D LowBeam(int n, float spotAngle)
    {
        bool fringe = Desktop;
        long key = ((long)n << 24) ^ ((long)Mathf.RoundToInt(spotAngle * 100f) << 1) ^ (fringe ? 1L : 0L);
        Texture2D cached;
        if (beams.TryGetValue(key, out cached) && cached != null) return cached;

        // Half floats where the GPU samples them: the beam's faint fringes (foreground fan, light above the cut-off)
        // sit at 1-4 % of the peak, where 8 bits draw visible rings; URP's cookie atlas keeps 10 bits.
        bool half = SystemInfo.SupportsTextureFormat(TextureFormat.RGBAHalf);
        var t = new Texture2D(n, n, half ? TextureFormat.RGBAHalf : TextureFormat.RGBA32, false, true)
        {
            name = "Low Beam Cookie " + n + " " + spotAngle.ToString("0"),
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
            anisoLevel = 0
        };
        var px = new Color[n * n];
        float T = Mathf.Tan(spotAngle * 0.5f * Mathf.Deg2Rad);
        for (int y = 0; y < n; y++)
        {
            float ty = ((y + 0.5f) / n * 2f - 1f) * T;
            for (int x = 0; x < n; x++)
            {
                float tx = ((x + 0.5f) / n * 2f - 1f) * T;
                float h = Mathf.Atan(tx) * Mathf.Rad2Deg;
                float v = Mathf.Atan2(ty, Mathf.Sqrt(1f + tx * tx)) * Mathf.Rad2Deg;
                float i = Intensity(h, v, 0f);
                // A faint blue fringe along the cut-off, as projector lenses show (desktop only).
                float b = fringe ? Intensity(h, v, 0.12f) : i;
                // URP's cookie atlas keeps 10 bits: the faint light above the cut-off (about 1 % of the peak) would
                // step in visible rings. One step of noise there turns the rings into a fine grain.
                if (i < 0.08f)
                {
                    // Faded in over the first two steps, so the unlit sky above the beam stays black.
                    float d = (Hash(x, y) - 0.5f) / 1023f * Smooth01(i * 1023f * 0.5f);
                    i += d;
                    b += d;
                }
                i = Mathf.Clamp01(i);
                px[y * n + x] = new Color(i, i, Mathf.Clamp01(b), i);
            }
        }
        t.SetPixels(px);
        t.Apply(false, true);
        beams[key] = t;
        return t;
    }

    /// <summary>
    /// Relative luminous intensity of the passing beam at <paramref name="h"/> degrees right and <paramref name="v"/>
    /// degrees up (peak 1). <paramref name="cutoffShift"/> raises the cut-off (the blue fringe).
    /// </summary>
    public static float Intensity(float h, float v, float cutoffShift)
    {
        float c = -0.57f + Mathf.Clamp(h, 0f, 6f) * 0.267949f + cutoffShift;   // tan(15 deg)
        float below = Smooth01((c + 0.25f - v) / 0.5f);
        float hot = 0.8f * Mathf.Exp(-Sq((h - 1.5f) / 5f) - Sq((v + 1.0f) / 0.9f));
        float mid = 0.35f * Mathf.Exp(-Sq((h - 0.5f) / 12f) - Sq((v + 1.5f) / 1.8f));
        float wide = 0.14f * Mathf.Exp(-Sq(h / 30f) - Sq((v + 2.4f) / 3.2f));
        float fore = 0.035f * Mathf.Exp(-Sq(h / 38f)) * SmoothStep(-2f, -6f, v) * Mathf.Exp(-Sq((v + 9f) / 9f));
        float lit = Mathf.Min(1f, hot + mid + wide + fore);
        float glare = 0.012f * Mathf.Exp(-Sq(h / 18f)) * Mathf.Exp(-Mathf.Max(0f, v - c) / 6f);
        float side = SmoothStep(52f, 44f, Mathf.Abs(h));
        return (below * lit + (1f - below) * glare) * side;
    }

    /// <summary>
    /// The beam's footprint on the road for two lamps 1.4 m apart at 0.65 m: a 64 x 128 R8 mask over x -9..+9 m
    /// (u) and from 0.3 to 30 m ahead of the bumper (v), illuminance E = sum I(h, v) H / d^3, normalised and stored
    /// as sqrt(E) so the far end of the pool keeps some presence.
    /// </summary>
    public static Texture2D RoadPool()
    {
        if (roadPool != null) return roadPool;
        const int w = 64, h = 128;
        const float height = 0.65f;
        var e = new float[w * h];
        float max = 0f;
        for (int y = 0; y < h; y++)
        {
            float z = RoadPoolNear + (y + 0.5f) / h * (RoadPoolFar - RoadPoolNear);
            for (int x = 0; x < w; x++)
            {
                float gx = ((x + 0.5f) / w * 2f - 1f) * RoadPoolHalfWidth;
                float sum = 0f;
                for (int lamp = -1; lamp <= 1; lamp += 2)
                {
                    float dx = gx - lamp * 0.7f;
                    float flat = Mathf.Sqrt(dx * dx + z * z);
                    float d = Mathf.Sqrt(flat * flat + height * height);
                    float hAngle = Mathf.Atan2(dx, z) * Mathf.Rad2Deg;
                    float vAngle = -Mathf.Atan2(height, flat) * Mathf.Rad2Deg;
                    sum += Intensity(hAngle, vAngle, 0f) * height / (d * d * d);
                }
                e[y * w + x] = sum;
                if (sum > max) max = sum;
            }
        }
        var px = new Color32[w * h];
        for (int i = 0; i < px.Length; i++)
        {
            byte b = (byte)Mathf.RoundToInt(Mathf.Sqrt(Mathf.Clamp01(e[i] / Mathf.Max(max, 1e-6f))) * 255f);
            px[i] = new Color32(b, b, b, 255);
        }
        roadPool = new Texture2D(w, h, TextureFormat.R8, false, true) { name = "Headlamp Road Pool", wrapMode = TextureWrapMode.Clamp };
        roadPool.SetPixels32(px);
        roadPool.Apply(false, true);
        return roadPool;
    }

    /// <summary>
    /// Half-round sheen behind a tail lamp: brightest along the bumper edge (v = 1), fading with distance behind the
    /// car (v = 0) and towards the sides. 64 x 64 R8.
    /// </summary>
    public static Texture2D RearGlow()
    {
        if (rearGlow != null) return rearGlow;
        const int n = 64;
        var px = new Color32[n * n];
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float u = (x + 0.5f) / n * 2f - 1f;      // across the car
                float back = 1f - (y + 0.5f) / n;        // 0 at the bumper, 1 at the far end
                float r = Mathf.Sqrt(u * u * 0.8f + back * back);
                float value = Mathf.Pow(Mathf.Clamp01(1f - r), 1.8f) * SmoothStep(0f, 0.08f, 1f - Mathf.Abs(u));
                byte b = (byte)Mathf.RoundToInt(Mathf.Clamp01(value) * 255f);
                px[y * n + x] = new Color32(b, b, b, 255);
            }
        rearGlow = new Texture2D(n, n, TextureFormat.R8, false, true) { name = "Rear Lamp Glow", wrapMode = TextureWrapMode.Clamp };
        rearGlow.SetPixels32(px);
        rearGlow.Apply(false, true);
        return rearGlow;
    }

    private static float Sq(float x) => x * x;

    /// <summary>A fixed pseudo-random value in 0..1 per texel.</summary>
    private static float Hash(int x, int y)
    {
        unchecked
        {
            uint h = (uint)(x * 374761393 + y * 668265263);
            h = (h ^ (h >> 13)) * 1274126177u;
            return (h ^ (h >> 16)) / (float)uint.MaxValue;
        }
    }

    private static float Smooth01(float t)
    {
        t = Mathf.Clamp01(t);
        return t * t * (3f - 2f * t);
    }

    /// <summary>GLSL smoothstep, also for a falling edge (e0 > e1).</summary>
    private static float SmoothStep(float e0, float e1, float x) => Smooth01((x - e0) / (e1 - e0));
}
