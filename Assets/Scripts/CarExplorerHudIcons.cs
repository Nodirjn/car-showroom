using UnityEngine;

/// <summary>
/// The HUD's line icons, drawn as signed distance fields (white, tinted by the Image colour). The shapes are built in
/// a 0..1 box (x right, y up) from a few primitives (segments, arcs, boxes, dashed paths) and given out in -1..1 icon
/// space. CarExplorerHudAtlas rasterises every name once.
/// </summary>
public static class CarExplorerHudIcons
{
    /// <summary>
    /// chevron, close, explode, focus, dot, square, tree, eye, eye-off (kept), xray, isolate, takeout, place,
    /// return, back, bring, follow, help, info, sliders, gear, and the Engineer tab's measure, callouts, assemble,
    /// disassemble and section (each has a slot in the atlas).
    /// </summary>
    public static readonly string[] Names =
    {
        "chevron", "close", "explode", "focus", "dot", "square", "tree", "eye", "eye-off",
        "xray", "isolate", "takeout", "place", "return", "back", "bring", "follow", "help", "info", "sliders", "gear",
        "measure", "callouts", "assemble", "disassemble", "section"
    };

    // Indices into Names.
    private const int Chevron = 0, Close = 1, Explode = 2, Focus = 3, Dot = 4, Square = 5, Tree = 6, Eye = 7,
        EyeOff = 8, XRay = 9, Isolate = 10, TakeOut = 11, Place = 12, Return = 13, Back = 14, Bring = 15,
        Follow = 16, Help = 17, Info = 18, Sliders = 19, Gear = 20, Measure = 21, Callouts = 22, Assemble = 23,
        Disassemble = 24, Section = 25;

    // Half the line width, in the 0..1 box: the kept icons' own weight, 0.06 of the icon for the new ones, a lighter
    // line for dashed outlines (so their gaps stay open) and for the glyphs inside a ring.
    private const float KeptStroke = 0.055f;
    private const float Stroke = 0.06f;
    private const float DashStroke = 0.045f;
    private const float GlyphStroke = 0.05f;

    // The X-ray car's lower body (a polyline, x and y pairs) and its glasshouse, cut into dashes; the return slot's
    // dashes. Dash lists hold x0, y0, x1, y1 per dash. Built once.
    private static readonly float[] xrayBody =
    {
        0.22f, 0.52f, 0.06f, 0.46f, 0.06f, 0.33f, 0.94f, 0.33f, 0.94f, 0.48f, 0.78f, 0.52f
    };
    private static readonly float[] xrayGlass =
        Dashes(new[] { 0.22f, 0.52f, 0.35f, 0.71f, 0.63f, 0.71f, 0.78f, 0.52f }, 0.09f, 0.11f);
    private static readonly float[] returnSlot = BuildReturnSlot();

    /// <summary>
    /// Signed distance of the named icon at (x, y) in -1..1 icon space, stroke included: negative inside, positive
    /// outside (1 for a name it does not know).
    /// </summary>
    public static float Distance(string name, float x, float y) => Distance(IndexOf(name), x, y);

    /// <summary>The icon's index in Names, or -1.</summary>
    internal static int IndexOf(string name)
    {
        if (name == null) return -1;
        for (int i = 0; i < Names.Length; i++)
            if (string.Equals(Names[i], name)) return i;
        return -1;
    }

    /// <summary>Distance by index into Names, for the atlas's per-texel loop.</summary>
    internal static float Distance(int icon, float x, float y)
    {
        if (icon < 0) return 1f;
        // The shapes are drawn in a 0..1 box, half the size of the -1..1 space.
        return Shape(icon, (x + 1f) * 0.5f, (y + 1f) * 0.5f) * 2f;
    }

    private static float Shape(int icon, float u, float v)
    {
        switch (icon)
        {
            case Chevron:
                return Mathf.Min(Segment(u, v, 0.4f, 0.24f, 0.64f, 0.5f),
                    Segment(u, v, 0.64f, 0.5f, 0.4f, 0.76f)) - KeptStroke;
            case Close:
                return Mathf.Min(Segment(u, v, 0.3f, 0.3f, 0.7f, 0.7f), Segment(u, v, 0.3f, 0.7f, 0.7f, 0.3f)) -
                    KeptStroke;
            case Explode:
            {
                // Four blocks pushed apart from the centre, with a short arrow out of each corner.
                float d = float.MaxValue;
                for (int i = 0; i < 4; i++)
                {
                    float sx = (i & 1) == 0 ? -1f : 1f, sy = (i & 2) == 0 ? -1f : 1f;
                    float cx = 0.5f + sx * 0.17f, cy = 0.5f + sy * 0.17f;
                    float bx = Mathf.Abs(u - cx) - 0.09f, by = Mathf.Abs(v - cy) - 0.09f;
                    d = Mathf.Min(d, BoxDistance(bx, by) - 0.02f);
                    float arrow = Segment(u, v, 0.5f + sx * 0.33f, 0.5f + sy * 0.33f,
                        0.5f + sx * 0.44f, 0.5f + sy * 0.44f);
                    d = Mathf.Min(d, arrow - 0.04f);
                }
                return d;
            }
            case Focus:
            {
                // A viewfinder: four corner brackets around a small dot (frame the selection).
                float d = float.MaxValue;
                for (int i = 0; i < 4; i++)
                {
                    float sx = (i & 1) == 0 ? -1f : 1f, sy = (i & 2) == 0 ? -1f : 1f;
                    float cx = 0.5f + sx * 0.3f, cy = 0.5f + sy * 0.3f;
                    d = Mathf.Min(d, Segment(u, v, cx, cy, cx - sx * 0.15f, cy));
                    d = Mathf.Min(d, Segment(u, v, cx, cy, cx, cy - sy * 0.15f));
                }
                return Mathf.Min(d - KeptStroke, Length(u - 0.5f, v - 0.5f) - 0.075f);
            }
            case Dot:
                return Length(u - 0.5f, v - 0.5f) - 0.3f;
            case Tree:
            {
                // The Structure list: a parent row and two indented child rows, each a dot and a line.
                float d = Mathf.Min(Segment(u, v, 0.4f, 0.74f, 0.8f, 0.74f), Segment(u, v, 0.52f, 0.5f, 0.8f, 0.5f));
                d = Mathf.Min(d, Segment(u, v, 0.52f, 0.26f, 0.8f, 0.26f)) - KeptStroke;
                d = Mathf.Min(d, Length(u - 0.24f, v - 0.74f) - 0.07f);
                d = Mathf.Min(d, Length(u - 0.36f, v - 0.5f) - 0.07f);
                return Mathf.Min(d, Length(u - 0.36f, v - 0.26f) - 0.07f);
            }
            case Eye:
                return EyeDistance(u, v);
            case EyeOff:
            {
                // The eye, cut round a slash through it (the panels are hidden).
                float slash = Segment(u, v, 0.2f, 0.2f, 0.8f, 0.8f);
                return Mathf.Min(Mathf.Max(EyeDistance(u, v), 0.1f - slash), slash - KeptStroke);
            }
            case Square:
            {
                float bx = Mathf.Abs(u - 0.5f) - 0.2f, by = Mathf.Abs(v - 0.5f) - 0.2f;
                float outer = BoxDistance(bx, by) - 0.04f;
                return Mathf.Abs(outer + 0.05f) - 0.05f;
            }
            case XRay:
                return XRayDistance(u, v);
            case Isolate:
            {
                // One part on its own: a solid dot inside a dashed ring (the rest of the car, hidden).
                float ring = DashedRing(u, v, 0.5f, 0.5f, 0.37f, 8, 0.42f) - DashStroke;
                return Mathf.Min(ring, Length(u - 0.5f, v - 0.5f) - 0.13f);
            }
            case TakeOut:
            {
                // An open box with an arrow rising out of it.
                float d = Segment(u, v, 0.2f, 0.5f, 0.2f, 0.16f);
                d = Mathf.Min(d, Segment(u, v, 0.2f, 0.16f, 0.8f, 0.16f));
                d = Mathf.Min(d, Segment(u, v, 0.8f, 0.16f, 0.8f, 0.5f));
                d = Mathf.Min(d, Segment(u, v, 0.5f, 0.32f, 0.5f, 0.86f));
                d = Mathf.Min(d, ArrowHead(u, v, 0.5f, 0.86f, 0f, 1f, 0.2f));
                return d - Stroke;
            }
            case Place:
            {
                // A block (an isometric cube) coming down toward the viewer (a wide arrow head below, as Bring).
                float d = CubeDistance(u, v, 0.5f, 0.645f, 0.21f) - Stroke;
                return Mathf.Min(d, Chevrons(u, v, 0.5f, 0.1f, 0.2f, -0.14f) - Stroke);
            }
            case Return:
            {
                // An arrow into an empty, dashed slot (parts glide back to their places).
                float d = Segment(u, v, 0.08f, 0.42f, 0.64f, 0.42f);
                d = Mathf.Min(d, ArrowHead(u, v, 0.64f, 0.42f, 1f, 0f, 0.16f));
                return Mathf.Min(d - Stroke, DashedSegments(u, v, returnSlot) - DashStroke);
            }
            case Back:
            {
                // One step back: an arrow to the left that comes round from the right (the undo shape).
                float d = Segment(u, v, 0.2f, 0.64f, 0.56f, 0.64f);
                d = Mathf.Min(d, Arc(u, v, 0.56f, 0.45f, 0.19f, -90f, 90f));
                d = Mathf.Min(d, Segment(u, v, 0.56f, 0.26f, 0.38f, 0.26f));
                d = Mathf.Min(d, ArrowHead(u, v, 0.18f, 0.64f, -1f, 0f, 0.17f));
                return d - Stroke;
            }
            case Bring:
            {
                // The panel with its bar under it, coming down toward the viewer (a wide arrow head below).
                float d = RoundedBoxOutline(u, v, 0.5f, 0.72f, 0.34f, 0.16f, 0.07f);
                d = Mathf.Min(d, Segment(u, v, 0.4f, 0.47f, 0.6f, 0.47f));
                d = Mathf.Min(d, Chevrons(u, v, 0.5f, 0.12f, 0.2f, -0.17f));
                return d - Stroke;
            }
            case Follow:
            {
                // Two chevrons pointing ahead: the panel comes along.
                float d = Chevrons(u, v, 0.5f, 0.71f, 0.23f, 0.2f);
                d = Mathf.Min(d, Chevrons(u, v, 0.5f, 0.45f, 0.23f, 0.2f));
                return d - Stroke;
            }
            case Help:
            {
                // A question mark in a ring.
                float d = Ring(u, v, 0.5f, 0.5f, 0.4f) - Stroke;
                float mark = Arc(u, v, 0.5f, 0.585f, 0.115f, -50f, 180f);
                float stemX = 0.5f + 0.115f * Mathf.Cos(-50f * Mathf.Deg2Rad);
                float stemY = 0.585f + 0.115f * Mathf.Sin(-50f * Mathf.Deg2Rad);
                mark = Mathf.Min(mark, Segment(u, v, stemX, stemY, 0.5f, 0.46f));
                mark = Mathf.Min(mark, Segment(u, v, 0.5f, 0.46f, 0.5f, 0.41f));
                d = Mathf.Min(d, mark - GlyphStroke);
                return Mathf.Min(d, Length(u - 0.5f, v - 0.28f) - 0.06f);
            }
            case Info:
            {
                // An "i" in a ring.
                float d = Ring(u, v, 0.5f, 0.5f, 0.4f) - Stroke;
                d = Mathf.Min(d, Segment(u, v, 0.5f, 0.27f, 0.5f, 0.5f) - GlyphStroke);
                return Mathf.Min(d, Length(u - 0.5f, v - 0.67f) - 0.06f);
            }
            case Sliders:
            {
                // Three tracks, each with a round knob at a different place.
                float d = Mathf.Min(SliderLine(u, v, 0.74f, 0.66f), SliderLine(u, v, 0.5f, 0.34f));
                return Mathf.Min(d, SliderLine(u, v, 0.26f, 0.58f));
            }
            case Gear:
                return GearDistance(u, v);
            case Measure:
            {
                // A dimension line: arrows out to two extension lines (the Engineer tab).
                float d = Segment(u, v, 0.2f, 0.5f, 0.8f, 0.5f);
                d = Mathf.Min(d, ArrowHead(u, v, 0.19f, 0.5f, -1f, 0f, 0.15f));
                d = Mathf.Min(d, ArrowHead(u, v, 0.81f, 0.5f, 1f, 0f, 0.15f));
                d = Mathf.Min(d, Segment(u, v, 0.1f, 0.24f, 0.1f, 0.76f));
                d = Mathf.Min(d, Segment(u, v, 0.9f, 0.24f, 0.9f, 0.76f));
                return d - Stroke;
            }
            case Callouts:
            {
                // A label with a line of text, its leader running down to a dot on the part.
                float d = RoundedBoxOutline(u, v, 0.67f, 0.68f, 0.23f, 0.15f, 0.06f) - Stroke;
                d = Mathf.Min(d, Segment(u, v, 0.27f, 0.29f, 0.44f, 0.6f) - Stroke);
                d = Mathf.Min(d, Segment(u, v, 0.58f, 0.68f, 0.76f, 0.68f) - GlyphStroke);
                return Mathf.Min(d, Length(u - 0.23f, v - 0.23f) - 0.09f);
            }
            case Assemble:
                // A sequence built up: three layers stacked close, narrowing upward, an arrow coming down onto them.
                return Mathf.Min(Layers(u, v, 0.2f, 0.16f), VerticalArrow(u, v, 0.91f, 0.67f));
            case Disassemble:
                // The same layers lifted apart one by one, an arrow leaving upward.
                return Mathf.Min(Layers(u, v, 0.11f, 0.24f), VerticalArrow(u, v, 0.7f, 0.91f));
            case Section:
            {
                // A section view: a part's outline cut by a plane, the cut half hatched.
                float d = RoundedBoxOutline(u, v, 0.5f, 0.5f, 0.3f, 0.3f, 0.07f) - Stroke;
                d = Mathf.Min(d, Segment(u, v, 0.5f, 0.06f, 0.5f, 0.94f) - Stroke);
                float hatch = Segment(u, v, 0.57f, 0.2f, 0.8f, 0.43f);
                hatch = Mathf.Min(hatch, Segment(u, v, 0.5f, 0.38f, 0.8f, 0.68f));
                hatch = Mathf.Min(hatch, Segment(u, v, 0.5f, 0.62f, 0.68f, 0.8f));
                return Mathf.Min(d, hatch - GlyphStroke);
            }
            default:
                return 1f;
        }
    }

    // ------------------------------------------------------------------ shapes

    // An eye: the outline of a lens (two circles' intersection, 0.68 wide and 0.4 high) round a round pupil.
    private static float EyeDistance(float u, float v)
    {
        const float radius = 0.389f, offset = 0.189f;
        float lens = Mathf.Max(Length(u - 0.5f, v - 0.5f + offset) - radius,
            Length(u - 0.5f, v - 0.5f - offset) - radius);
        return Mathf.Min(Mathf.Abs(lens) - 0.05f, Length(u - 0.5f, v - 0.5f) - 0.09f);
    }

    // X-ray: a car whose glasshouse is dashed (seen through), its wheels cut free of the body line, and a solid block
    // inside it (the parts the view shows).
    private static float XRayDistance(float u, float v)
    {
        const float wheel = 0.095f, wheelGap = 0.05f;
        float wheels = Mathf.Min(Length(u - 0.27f, v - 0.33f) - wheel, Length(u - 0.73f, v - 0.33f) - wheel);
        float lines = Mathf.Min(Polyline(u, v, xrayBody) - GlyphStroke, DashedSegments(u, v, xrayGlass) - DashStroke);
        float shell = Mathf.Max(lines, -(wheels - wheelGap));
        float bx = Mathf.Abs(u - 0.5f) - 0.1f, by = Mathf.Abs(v - 0.51f) - 0.055f;
        float block = BoxDistance(bx, by) - 0.02f;
        return Mathf.Min(Mathf.Min(shell, wheels), block);
    }

    // An isometric cube's visible edges, centred at (cx, cy) with half width `size`.
    private static float CubeDistance(float u, float v, float cx, float cy, float size)
    {
        float h = size * 0.577f;
        float top = cy + size * 1.155f, bottom = cy - size * 1.155f;
        float left = cx - size, right = cx + size;
        float d = Segment(u, v, cx, top, right, cy + h);
        d = Mathf.Min(d, Segment(u, v, right, cy + h, right, cy - h));
        d = Mathf.Min(d, Segment(u, v, right, cy - h, cx, bottom));
        d = Mathf.Min(d, Segment(u, v, cx, bottom, left, cy - h));
        d = Mathf.Min(d, Segment(u, v, left, cy - h, left, cy + h));
        d = Mathf.Min(d, Segment(u, v, left, cy + h, cx, top));
        // The inner edges a little lighter, so the three faces stay apart at small sizes.
        float inner = Mathf.Min(Segment(u, v, cx, cy, left, cy + h), Segment(u, v, cx, cy, right, cy + h));
        inner = Mathf.Min(inner, Segment(u, v, cx, cy, cx, bottom));
        return Mathf.Min(d, inner + (Stroke - GlyphStroke));
    }

    // A chevron with its tip at (cx, tipY) and arms `halfWidth` to each side, ending `height` below the tip (pointing
    // up), or above it when `height` is negative (pointing down).
    private static float Chevrons(float u, float v, float cx, float tipY, float halfWidth, float height) =>
        Mathf.Min(Segment(u, v, cx - halfWidth, tipY - height, cx, tipY),
            Segment(u, v, cx, tipY, cx + halfWidth, tipY - height));

    // Three filled layers centred on the middle, the lowest at `bottom` and each `step` above the last, narrowing
    // upward (a build's stages).
    private static float Layers(float u, float v, float bottom, float step)
    {
        float d = float.MaxValue;
        for (int i = 0; i < 3; i++)
        {
            float half = 0.34f - 0.08f * i, cy = bottom + step * i;
            d = Mathf.Min(d, BoxDistance(Mathf.Abs(u - 0.5f) - half, Mathf.Abs(v - cy) - 0.05f) - 0.015f);
        }
        return d;
    }

    // A vertical arrow on the middle line from `from` to `to`, the head at `to`.
    private static float VerticalArrow(float u, float v, float from, float to)
    {
        float d = Mathf.Min(Segment(u, v, 0.5f, from, 0.5f, to),
            ArrowHead(u, v, 0.5f, to, 0f, to > from ? 1f : -1f, 0.13f));
        return d - GlyphStroke;
    }

    // A slider track from 0.14 to 0.86 at height y with a solid knob at x, cut free of the track round it.
    private static float SliderLine(float u, float v, float y, float x)
    {
        const float knob = 0.085f, gap = 0.045f;
        float knobDistance = Length(u - x, v - y) - knob;
        float track = Mathf.Max(Segment(u, v, 0.14f, y, 0.86f, y) - 0.045f, -(knobDistance - gap));
        return Mathf.Min(track, knobDistance);
    }

    // A solid gear of eight teeth with a round hole.
    private static float GearDistance(float u, float v)
    {
        const int teeth = 8;
        const float outer = 0.43f, inner = 0.33f, hole = 0.13f;
        float x = u - 0.5f, y = v - 0.5f;
        float r = Length(x, y);
        // Position within one tooth period, -0.5..0.5, 0 at a tooth's centre.
        float phase = Mathf.Atan2(y, x) / (2f * Mathf.PI) * teeth;
        phase -= Mathf.Floor(phase + 0.5f);
        // Trapezoid teeth: flat tops 30 % of the period, flanks 20 % each side.
        float s = Mathf.Clamp01((0.35f - Mathf.Abs(phase)) / 0.2f);
        float radius = Mathf.Lerp(inner, outer, s);
        // The slope of the profile, to keep the field about one unit per unit along the flanks.
        float slope = Mathf.Abs(phase) > 0.15f && Mathf.Abs(phase) < 0.35f ?
            (outer - inner) / 0.2f * teeth / (2f * Mathf.PI) : 0f;
        float body = (r - radius) / Mathf.Sqrt(1f + slope * slope / Mathf.Max(r * r, 1e-4f));
        return Mathf.Max(body, hole - r);
    }

    // ------------------------------------------------------------------ dashed paths

    // The return slot: a dashed square, open on its left side where the arrow goes in.
    private static float[] BuildReturnSlot()
    {
        const float left = 0.42f, right = 0.88f, bottom = 0.19f, top = 0.65f, arm = 0.05f;
        float midX = (left + right) * 0.5f, midY = (bottom + top) * 0.5f, dash = 0.03f;
        return new[]
        {
            // Corners.
            left, top - arm, left, top, left, top, left + arm, top,
            right - arm, top, right, top, right, top, right, top - arm,
            right, bottom + arm, right, bottom, right, bottom, right - arm, bottom,
            left + arm, bottom, left, bottom, left, bottom, left, bottom + arm,
            // The middle of the top, right and bottom sides.
            midX - dash, top, midX + dash, top,
            right, midY - dash, right, midY + dash,
            midX - dash, bottom, midX + dash, bottom
        };
    }

    // Cuts a polyline (x, y pairs) into dashes of about `dash` length with about `gap` between them. The lengths are
    // stretched to whole periods, and both ends get half a dash, so a path ends on a dash at each corner it joins.
    private static float[] Dashes(float[] path, float dash, float gap)
    {
        float total = 0f;
        for (int i = 2; i < path.Length; i += 2) total += Length(path[i] - path[i - 2], path[i + 1] - path[i - 1]);
        int periods = Mathf.Max(1, Mathf.RoundToInt(total / (dash + gap)));
        float period = total / periods;
        dash = period * dash / (dash + gap);

        var result = new System.Collections.Generic.List<float>();
        for (int k = 0; k <= periods; k++)
        {
            float from = k * period - dash * 0.5f, to = from + dash;
            float start = 0f;
            for (int i = 2; i < path.Length; i += 2)
            {
                float ax = path[i - 2], ay = path[i - 1], bx = path[i], by = path[i + 1];
                float length = Length(bx - ax, by - ay);
                float a = Mathf.Max(from, start), b = Mathf.Min(to, start + length);
                if (b > a && length > 0f)
                {
                    float ta = (a - start) / length, tb = (b - start) / length;
                    result.Add(ax + (bx - ax) * ta);
                    result.Add(ay + (by - ay) * ta);
                    result.Add(ax + (bx - ax) * tb);
                    result.Add(ay + (by - ay) * tb);
                }
                start += length;
            }
        }
        return result.ToArray();
    }

    // Distance to a polyline (x, y pairs).
    private static float Polyline(float u, float v, float[] path)
    {
        float d = float.MaxValue;
        for (int i = 2; i + 1 < path.Length; i += 2)
            d = Mathf.Min(d, Segment(u, v, path[i - 2], path[i - 1], path[i], path[i + 1]));
        return d;
    }

    // Distance to the nearest of a list of segments (x0, y0, x1, y1 each).
    private static float DashedSegments(float u, float v, float[] segments)
    {
        float d = float.MaxValue;
        for (int i = 0; i + 3 < segments.Length; i += 4)
            d = Mathf.Min(d, Segment(u, v, segments[i], segments[i + 1], segments[i + 2], segments[i + 3]));
        return d;
    }

    // Distance to a ring of `count` dashes (arcs) of radius r, each `duty` of its period long, one centred at the top.
    private static float DashedRing(float u, float v, float cx, float cy, float r, int count, float duty)
    {
        float x = u - cx, y = v - cy;
        float period = 2f * Mathf.PI / count;
        float half = period * duty * 0.5f;
        // The angle from the nearest dash's centre.
        float angle = Mathf.Atan2(y, x) - Mathf.PI * 0.5f;
        angle -= Mathf.Round(angle / period) * period;
        if (Mathf.Abs(angle) <= half) return Mathf.Abs(Length(x, y) - r);
        float end = Mathf.Sign(angle) * half;
        float baseAngle = Mathf.Atan2(y, x) - angle;
        float ex = Mathf.Cos(baseAngle + end) * r, ey = Mathf.Sin(baseAngle + end) * r;
        return Length(x - ex, y - ey);
    }

    // ------------------------------------------------------------------ primitives

    // Distance to the circle of radius r round (cx, cy).
    private static float Ring(float u, float v, float cx, float cy, float r) => Mathf.Abs(Length(u - cx, v - cy) - r);

    // Distance to the arc of radius r round (cx, cy) from angle a0 to a1 (degrees, counter-clockwise, a0 < a1).
    private static float Arc(float u, float v, float cx, float cy, float r, float a0, float a1)
    {
        float x = u - cx, y = v - cy;
        float angle = Mathf.Atan2(y, x) * Mathf.Rad2Deg;
        float mid = (a0 + a1) * 0.5f, half = (a1 - a0) * 0.5f;
        float delta = Mathf.DeltaAngle(mid, angle);
        if (Mathf.Abs(delta) <= half) return Mathf.Abs(Length(x, y) - r);
        float end = (mid + Mathf.Sign(delta) * half) * Mathf.Deg2Rad;
        return Length(x - Mathf.Cos(end) * r, y - Mathf.Sin(end) * r);
    }

    // An arrow head: two strokes of length `size` back from the tip (tx, ty), 45 degrees off the direction (dx, dy).
    private static float ArrowHead(float u, float v, float tx, float ty, float dx, float dy, float size)
    {
        const float c = 0.7071f;
        float ax = (-dx + dy) * c * size, ay = (-dy - dx) * c * size;
        float bx = (-dx - dy) * c * size, by = (-dy + dx) * c * size;
        return Mathf.Min(Segment(u, v, tx, ty, tx + ax, ty + ay), Segment(u, v, tx, ty, tx + bx, ty + by));
    }

    // Distance to the outline of a rounded box centred at (cx, cy) with half extents (hx, hy) and corner radius r.
    private static float RoundedBoxOutline(float u, float v, float cx, float cy, float hx, float hy, float r)
    {
        float bx = Mathf.Abs(u - cx) - (hx - r), by = Mathf.Abs(v - cy) - (hy - r);
        return Mathf.Abs(BoxDistance(bx, by) - r);
    }

    // Signed distance to an axis-aligned box, from the point's distances past the box's half extents on each axis.
    private static float BoxDistance(float bx, float by) =>
        Length(Mathf.Max(bx, 0f), Mathf.Max(by, 0f)) + Mathf.Min(Mathf.Max(bx, by), 0f);

    private static float Segment(float px, float py, float ax, float ay, float bx, float by)
    {
        float dx = bx - ax, dy = by - ay;
        float t = Mathf.Clamp01(((px - ax) * dx + (py - ay) * dy) / (dx * dx + dy * dy));
        float ex = px - (ax + t * dx), ey = py - (ay + t * dy);
        return Mathf.Sqrt(ex * ex + ey * ey);
    }

    private static float Length(float x, float y) => Mathf.Sqrt(x * x + y * y);
}
