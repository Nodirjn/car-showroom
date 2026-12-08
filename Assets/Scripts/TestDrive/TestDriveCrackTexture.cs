using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The crack mask of a laminated windscreen hit, drawn once (at the first car's glass build step, inside the start
/// fade) and shared by every crack decal (<see cref="TestDriveCarGlass"/>): 512 x 512 on the headset, 1024 x 1024 on
/// desktop, with mip maps. 16 to 22 radial cracks walk out from the point of impact in 6 px steps (each step turns up
/// to 10 degrees, 7 % of the steps branch), 0.45 to 1.0 of the radius long; five jittered ring chords at 0.08, 0.17,
/// 0.28, 0.42 and 0.6 of the radius join neighbouring radials; the centre is a crushed disc of 0.05 of the radius.
/// Lines are anti-aliased (Wu-style coverage), 2.2 px wide at 1024 px (thicker than the 1.5 px first planned, so the
/// cracks survive the mip maps on a raked windscreen seen from the seat) at alpha 0.9.
/// The mask is the texture's alpha; its colour is white, because URP Simple Lit takes the albedo from the texture's
/// colour channels and an Alpha8 texture samples black there, which would leave the cracks unlit at night.
/// </summary>
public static class TestDriveCrackTexture
{
    private const float LineWidth = 2.2f, LineAlpha = 0.9f;
    private const float StepAt1024 = 6f, Jitter = 10f, BranchChance = 0.07f;
    private static readonly float[] Rings = { 0.08f, 0.17f, 0.28f, 0.42f, 0.6f };

    private static Texture2D mask;

    public static bool Quest => QualitySettings.GetQualityLevel() <= 1 || Application.platform == RuntimePlatform.Android;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        mask = null;
    }

    /// <summary>The shared crack mask (made on first use).</summary>
    public static Texture2D Mask
    {
        get
        {
            if (mask == null) mask = Generate(Quest ? 512 : 1024, 20261205);
            return mask;
        }
    }

    /// <summary>Draws a crack mask of <paramref name="size"/> pixels a side: alpha is the crack, colour white.</summary>
    public static Texture2D Generate(int size, int seed)
    {
        float[] alpha = Draw(size, seed);
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, true, true)
        {
            name = "Test Drive Crack Mask",
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Trilinear,
            anisoLevel = 4
        };
        var pixels = new Color32[size * size];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = new Color32(255, 255, 255, (byte)Mathf.Clamp(Mathf.RoundToInt(alpha[i] * 255f), 0, 255));
        texture.SetPixels32(pixels);
        texture.Apply(true, true);
        return texture;
    }

    /// <summary>The mask as coverage values 0..1, row by row from the bottom.</summary>
    public static float[] Draw(int size, int seed)
    {
        var a = new float[size * size];
        var random = new System.Random(seed);
        float centre = size * 0.5f;
        float radius = size * 0.5f * 0.96f;
        float step = Mathf.Max(3f, StepAt1024 * size / 1024f);

        // Radial cracks, evenly spread with jitter, each a random walk; branches walk off on their own.
        int count = 16 + random.Next(7);
        var radials = new List<List<Vector2>>(count);
        var angles = new List<float>(count);
        float baseAngle = (float)random.NextDouble() * 360f;
        for (int i = 0; i < count; i++)
        {
            float heading = baseAngle + i * 360f / count + Range(random, -0.35f, 0.35f) * 360f / count;
            float length = Range(random, 0.45f, 1f) * radius;
            var path = new List<Vector2>();
            Walk(a, size, random, new Vector2(centre, centre), heading, length, step, radius, path, 0);
            radials.Add(path);
            angles.Add(heading);
        }

        // Ring chords between neighbouring radials that reach the ring, each jittered at its middle.
        var order = new List<int>(count);
        for (int i = 0; i < count; i++) order.Add(i);
        order.Sort((p, q) => Mathf.Repeat(angles[p], 360f).CompareTo(Mathf.Repeat(angles[q], 360f)));
        for (int r = 0; r < Rings.Length; r++)
        {
            float ring = Rings[r] * radius;
            for (int k = 0; k < count; k++)
            {
                if (random.NextDouble() < 0.18) continue;
                List<Vector2> p = radials[order[k]], q = radials[order[(k + 1) % count]];
                if (!PointAt(p, centre, ring, out Vector2 from) || !PointAt(q, centre, ring, out Vector2 to)) continue;
                Vector2 mid = (from + to) * 0.5f;
                Vector2 outward = (mid - new Vector2(centre, centre)).normalized;
                mid += outward * (Range(random, -0.03f, 0.05f) * radius) +
                       new Vector2(-outward.y, outward.x) * (Range(random, -0.02f, 0.02f) * radius);
                Line(a, size, from, mid, LineAlpha * 0.9f);
                Line(a, size, mid, to, LineAlpha * 0.9f);
            }
        }

        // The crushed centre.
        Disc(a, size, new Vector2(centre, centre), 0.05f * radius, LineAlpha);
        return a;
    }

    private static float Range(System.Random random, float lo, float hi) => lo + (float)random.NextDouble() * (hi - lo);

    private static void Walk(float[] a, int size, System.Random random, Vector2 start, float heading, float length, float step,
        float radius, List<Vector2> path, int depth)
    {
        Vector2 centre = new Vector2(size * 0.5f, size * 0.5f);
        Vector2 p = start;
        path?.Add(p);
        float walked = 0f;
        while (walked < length)
        {
            heading += Range(random, -Jitter, Jitter);
            float rad = heading * Mathf.Deg2Rad;
            Vector2 next = p + new Vector2(Mathf.Cos(rad), Mathf.Sin(rad)) * step;
            if ((next - centre).magnitude > radius) break;
            // Cracks fade a little towards their tips.
            float fade = 1f - 0.35f * walked / length;
            Line(a, size, p, next, LineAlpha * fade * (depth > 0 ? 0.85f : 1f));
            p = next;
            path?.Add(p);
            walked += step;
            if (depth < 2 && random.NextDouble() < BranchChance)
            {
                float turn = Range(random, 20f, 45f) * (random.NextDouble() < 0.5 ? -1f : 1f);
                Walk(a, size, random, p, heading + turn, (length - walked) * Range(random, 0.3f, 0.6f), step, radius, null, depth + 1);
            }
        }
    }

    /// <summary>The point where a radial path first reaches <paramref name="ring"/> pixels from the centre.</summary>
    private static bool PointAt(List<Vector2> path, float centre, float ring, out Vector2 point)
    {
        Vector2 c = new Vector2(centre, centre);
        for (int i = 1; i < path.Count; i++)
        {
            float d0 = (path[i - 1] - c).magnitude, d1 = (path[i] - c).magnitude;
            if (d0 <= ring && d1 >= ring)
            {
                float t = d1 - d0 > 1e-4f ? (ring - d0) / (d1 - d0) : 0f;
                point = Vector2.Lerp(path[i - 1], path[i], t);
                return true;
            }
        }
        point = Vector2.zero;
        return false;
    }

    /// <summary>An anti-aliased line <see cref="LineWidth"/> px wide: along the major axis, each column (or row) takes
    /// the coverage of the pixels across the line from their distance to its centre (Wu's idea, widened).</summary>
    private static void Line(float[] a, int size, Vector2 p0, Vector2 p1, float alpha)
    {
        Vector2 d = p1 - p0;
        float length = d.magnitude;
        if (length < 1e-4f) return;
        bool steep = Mathf.Abs(d.y) > Mathf.Abs(d.x);
        if (steep)
        {
            p0 = new Vector2(p0.y, p0.x);
            p1 = new Vector2(p1.y, p1.x);
        }
        if (p0.x > p1.x) { Vector2 t = p0; p0 = p1; p1 = t; }
        float dx = p1.x - p0.x, dy = p1.y - p0.y;
        float gradient = dx > 1e-5f ? dy / dx : 0f;
        // Perpendicular distance per unit of minor-axis offset.
        float across = 1f / Mathf.Sqrt(1f + gradient * gradient);
        float half = LineWidth * 0.5f;
        int x0 = Mathf.FloorToInt(p0.x), x1 = Mathf.CeilToInt(p1.x);
        for (int x = x0; x <= x1; x++)
        {
            // Coverage along the line's ends.
            float xc = x + 0.5f;
            float endCover = Mathf.Clamp01(Mathf.Min(xc - p0.x + 0.5f, p1.x - xc + 0.5f));
            if (endCover <= 0f) continue;
            float y = p0.y + gradient * (xc - p0.x);
            int yLo = Mathf.FloorToInt(y - half - 1f), yHi = Mathf.CeilToInt(y + half + 1f);
            for (int yy = yLo; yy <= yHi; yy++)
            {
                float distance = Mathf.Abs(yy + 0.5f - y) * across;
                float cover = Mathf.Clamp01(half + 0.5f - distance) * endCover;
                if (cover <= 0f) continue;
                int px = steep ? yy : x, py = steep ? x : yy;
                Plot(a, size, px, py, cover * alpha);
            }
        }
    }

    private static void Disc(float[] a, int size, Vector2 centre, float radius, float alpha)
    {
        int lo = Mathf.FloorToInt(-radius - 1f), hi = Mathf.CeilToInt(radius + 1f);
        for (int y = lo; y <= hi; y++)
            for (int x = lo; x <= hi; x++)
            {
                int px = Mathf.FloorToInt(centre.x) + x, py = Mathf.FloorToInt(centre.y) + y;
                float d = (new Vector2(px + 0.5f, py + 0.5f) - centre).magnitude;
                float cover = Mathf.Clamp01(radius + 0.5f - d);
                // Crushed glass: speckled rather than solid.
                float speckle = 0.75f + 0.25f * Mathf.Sin(px * 12.9898f + py * 78.233f);
                if (cover > 0f) Plot(a, size, px, py, cover * alpha * speckle);
            }
    }

    private static void Plot(float[] a, int size, int x, int y, float value)
    {
        // The outermost pixel ring stays clear, so the clamped texture fades to nothing beyond the decal's radius.
        if (x < 1 || y < 1 || x >= size - 1 || y >= size - 1) return;
        int i = y * size + x;
        // Overlapping lines add their coverage, as their scattering would.
        a[i] = Mathf.Min(1f, a[i] + value * (1f - a[i]));
    }
}
