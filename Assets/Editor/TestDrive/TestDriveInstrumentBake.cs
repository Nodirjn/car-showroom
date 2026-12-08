#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using L = TestDriveInstrumentsLayout;

/// <summary>
/// Bakes the textures of the live instruments (menu Aurelle > Test Drive > Bake Instrument Textures) into
/// Assets/Resources/TestDrive/Instruments, and writes InstrumentScreen.mat there so the player build keeps the shader
/// and its variants:
///   Glyphs.png              16 glyphs (0-9 P R N D M -) in the top row, words and tell-tales in the bottom row
///   M4ClusterBand.png       the M4 cluster band of the dash atlas with the painted P / 0 / mph erased and the left arc
///                           relabelled 0-240 km/h (texture rows run like the atlas: row = band row from the top)
///   M4ClusterArcs.png       R: position along the left arc, G: along the right arc, B: coolant arc, A: arc membership
///   E30ClusterFace.png      the M3 E30 dial plate: speedometer 0-260 km/h, tachometer 0-8, sub-gauges, lamp strip
///   E30ClusterGlow.png      R: what glows at night, G: oil-pressure lamp, B: charge lamp, A: check-engine lamp
///   ConceptDisplayStatic.png the Concept pod without the live parts (all 40 segments dim, no 0, no P, no READY)
///   ConceptDisplayArcs.png  R/G: segment position of the left/right arc, B: READY, A: SYSTEM FAULT
/// Text uses the built-in LegacyRuntime font, rasterised the same way as CarsRealismTextures (coverage from the
/// font atlas). Every texture except the M4 band is written top row first (upright when opened in an image viewer).
/// </summary>
public static class TestDriveInstrumentBake
{
    public const string Folder = "Assets/Resources/TestDrive/Instruments";
    private const string AtlasPath = "Assets/Materials/Realism/Cars/Textures/M4/M4_image_3_color.jpg";
    private const string ShaderPath = Folder + "/InstrumentScreen.shader";

    // ------------------------------------------------------------------ shared layout (the runtime mirrors these)

    // E30 dial plate, pixels of the 1024 x 384 face (y down): TestDriveInstrumentsLayout (shared with the runtime).
    public const float E30SpeedX = L.SpeedX, E30TachX = L.TachX, E30DialY = L.DialY, E30DialR = L.DialR;
    public const float E30A0 = TestDriveInstruments.NeedleA0, E30Sweep = TestDriveInstruments.NeedleSweep;
    public const float E30SubA0 = TestDriveInstruments.SubA0, E30SubSweep = TestDriveInstruments.SubSweep;

    [MenuItem("Aurelle/Test Drive/Bake Instrument Textures")]
    public static void RunFromMenu() => Bake();

    /// <summary>Batch entry: bakes, then exits 0 (1 on an exception).</summary>
    public static void Run()
    {
        int code = 0;
        try { Bake(); }
        catch (Exception e) { Debug.LogException(e); code = 1; }
        if (Application.isBatchMode) EditorApplication.Exit(code);
    }

    public static void Bake()
    {
        EnsureFolder(Folder);
        Save(Glyphs(), Folder + "/Glyphs.png", true, false, true, true);
        Save(M4Band(), Folder + "/M4ClusterBand.png", false, true, false, false);
        Save(M4Arcs(), Folder + "/M4ClusterArcs.png", false, false, false, false);
        Canvas face, glow;
        E30Face(out face, out glow);
        Save(face, Folder + "/E30ClusterFace.png", true, true, true, true);
        Save(glow, Folder + "/E30ClusterGlow.png", true, false, true, true);
        Canvas still, arcs;
        Concept(out still, out arcs);
        Save(still, Folder + "/ConceptDisplayStatic.png", true, true, true, true);
        Save(arcs, Folder + "/ConceptDisplayArcs.png", true, false, false, false);
        WriteMaterial();
        AssetDatabase.SaveAssets();
        Debug.Log("[Instrument Bake] wrote the instrument textures and InstrumentScreen.mat to " + Folder);
    }

    // ------------------------------------------------------------------ canvas

    private sealed class Canvas
    {
        public readonly int W, H;
        public readonly Color[] Px;   // row 0 = top

        public Canvas(int w, int h, Color fill)
        {
            W = w;
            H = h;
            Px = new Color[w * h];
            for (int i = 0; i < Px.Length; i++) Px[i] = fill;
        }

        public void Blend(int x, int y, Color c, float a)
        {
            if (x < 0 || y < 0 || x >= W || y >= H || a <= 0f) return;
            int k = y * W + x;
            Px[k] = Color.Lerp(Px[k], c, Mathf.Clamp01(a));
        }

        public void Max(int x, int y, int channel, float v)
        {
            if (x < 0 || y < 0 || x >= W || y >= H) return;
            int k = y * W + x;
            Color c = Px[k];
            c[channel] = Mathf.Max(c[channel], Mathf.Clamp01(v));
            Px[k] = c;
        }

        public void Fill(RectInt r, Color c)
        {
            for (int y = r.yMin; y < r.yMax; y++)
                for (int x = r.xMin; x < r.xMax; x++)
                    if (x >= 0 && y >= 0 && x < W && y < H) Px[y * W + x] = c;
        }

        /// <summary>Coverage of a shape sampled 4 x 4 per pixel inside the box.</summary>
        public void Shape(RectInt box, Func<float, float, bool> inside, Action<int, int, float> put)
        {
            for (int y = Mathf.Max(0, box.yMin); y < Mathf.Min(H, box.yMax); y++)
                for (int x = Mathf.Max(0, box.xMin); x < Mathf.Min(W, box.xMax); x++)
                {
                    int n = 0;
                    for (int sy = 0; sy < 4; sy++)
                        for (int sx = 0; sx < 4; sx++)
                            if (inside(x + (sx + 0.5f) / 4f, y + (sy + 0.5f) / 4f)) n++;
                    if (n > 0) put(x, y, n / 16f);
                }
        }

        /// <summary>Text with its baseline at <paramref name="baseRow"/>; align 0 left, 0.5 centre, 1 right of x.</summary>
        public void Text(string s, int size, float x, float baseRow, float align, Action<int, int, float> put, int tracking = 1,
            float squeeze = 1f)
        {
            Strip t = Strip.Render(s, size, tracking);
            if (t.A.Length <= 1) return;
            float w = t.W * squeeze;
            float x0 = x - w * align;
            int y0 = Mathf.RoundToInt(baseRow - t.Baseline);
            for (int y = 0; y < t.H; y++)
                for (int px = Mathf.FloorToInt(x0); px < Mathf.CeilToInt(x0 + w); px++)
                {
                    float sx = (px + 0.5f - x0) / squeeze - 0.5f;
                    float a = Strip.Bilinear(t.A, t.W, t.H, sx, y);
                    if (a > 0.002f) put(px, y0 + y, a);
                }
        }
    }

    /// <summary>A line of text rasterised from the built-in font's atlas (rows from the top), as CarsRealismTextures does.</summary>
    private sealed class Strip
    {
        public int W, H, Baseline, CapHeight;
        public float[] A;
        private static Font font;
        private static readonly Dictionary<int, float[]> atlases = new Dictionary<int, float[]>();

        public static Strip Render(string text, int size, int tracking)
        {
            if (font == null) font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            var strip = new Strip { W = 1, H = 1, A = new float[1] };
            if (font == null) return strip;
            const FontStyle style = FontStyle.Bold;
            font.RequestCharactersInTexture(text + "H", size, style);
            Texture fontTex = font.material.mainTexture;
            int fw = fontTex.width, fh = fontTex.height;
            RenderTexture rt = RenderTexture.GetTemporary(fw, fh, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            RenderTexture prev = RenderTexture.active;
            Graphics.Blit(fontTex, rt);
            RenderTexture.active = rt;
            var read = new Texture2D(fw, fh, TextureFormat.RGBA32, false, true);
            read.ReadPixels(new Rect(0, 0, fw, fh), 0, 0);
            read.Apply();
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(rt);
            Color32[] px = read.GetPixels32();
            UnityEngine.Object.DestroyImmediate(read);
            int minA = 255, maxA = 0;
            foreach (Color32 c in px) { minA = Mathf.Min(minA, c.a); maxA = Mathf.Max(maxA, c.a); }
            bool useAlpha = maxA - minA > 32;
            var atlas = new float[fw * fh];
            for (int i = 0; i < px.Length; i++) atlas[i] = (useAlpha ? px[i].a : Mathf.Max(px[i].r, px[i].g)) / 255f;

            font.GetCharacterInfo('H', out CharacterInfo hInfo, size, style);
            int pen = 0, top = int.MinValue, bottom = int.MaxValue;
            var glyphs = new List<KeyValuePair<CharacterInfo, int>>();
            foreach (char c in text)
            {
                if (!font.GetCharacterInfo(c, out CharacterInfo ci, size, style)) continue;
                glyphs.Add(new KeyValuePair<CharacterInfo, int>(ci, pen));
                pen += ci.advance + tracking;
                if (ci.maxY > ci.minY) { top = Mathf.Max(top, ci.maxY); bottom = Mathf.Min(bottom, ci.minY); }
            }
            if (top == int.MinValue) return strip;
            top = Mathf.Max(top, hInfo.maxY);
            bottom = Mathf.Min(bottom, 0);
            const int pad = 2;
            strip.W = pen + 2 * pad;
            strip.H = top - bottom + 2 * pad;
            strip.A = new float[strip.W * strip.H];
            strip.Baseline = strip.H - 1 - (pad - bottom);
            strip.CapHeight = Mathf.Max(1, hInfo.maxY);
            foreach (var g in glyphs)
            {
                CharacterInfo ci = g.Key;
                int gw = ci.maxX - ci.minX, gh = ci.maxY - ci.minY;
                if (gw <= 0 || gh <= 0) continue;
                for (int gy = 0; gy < gh; gy++)
                    for (int gx = 0; gx < gw; gx++)
                    {
                        float tx = (gx + 0.5f) / gw, ty = (gy + 0.5f) / gh;
                        Vector2 uv = Vector2.Lerp(Vector2.Lerp(ci.uvBottomLeft, ci.uvBottomRight, tx), Vector2.Lerp(ci.uvTopLeft, ci.uvTopRight, tx), ty);
                        float a = Bilinear(atlas, fw, fh, uv.x * fw - 0.5f, uv.y * fh - 0.5f);
                        int sx = pad + g.Value + ci.minX + gx;
                        int fromBottom = pad + (ci.minY - bottom) + gy;
                        int row = strip.H - 1 - fromBottom;
                        if (sx < 0 || sx >= strip.W || row < 0 || row >= strip.H) continue;
                        int k = row * strip.W + sx;
                        strip.A[k] = Mathf.Max(strip.A[k], a);
                    }
            }
            return strip;
        }

        public static float Bilinear(float[] a, int w, int h, float x, float y)
        {
            int x0 = Mathf.FloorToInt(x), y0 = Mathf.FloorToInt(y);
            float fx = x - x0, fy = y - y0;
            float S(int xx, int yy) => xx < 0 || yy < 0 || xx >= w || yy >= h ? 0f : a[yy * w + xx];
            return Mathf.Lerp(Mathf.Lerp(S(x0, y0), S(x0 + 1, y0), fx), Mathf.Lerp(S(x0, y0 + 1), S(x0 + 1, y0 + 1), fx), fy);
        }
    }

    // ------------------------------------------------------------------ glyphs

    /// <summary>Glyph characters, in atlas order (the runtime's codes: 0-9 digits, 10 P, 11 R, 12 N, 13 D, 14 M, 15 -).</summary>
    public const string GlyphChars = "0123456789PRNDM-";

    private static Canvas Glyphs()
    {
        // 512 x 128: top row 16 cells of 32 x 64 (cap height 42, baseline 56); bottom row 4 slots of 128 x 64.
        var c = new Canvas(512, 128, new Color(0f, 0f, 0f, 1f));
        Action<int, int, float> white = (x, y, a) => c.Max(x, y, 0, a);
        for (int i = 0; i < GlyphChars.Length; i++)
        {
            Strip probe = Strip.Render(GlyphChars[i].ToString(), 60, 0);
            float squeeze = Mathf.Min(1f, 30f / Mathf.Max(1, probe.W - 4));
            c.Text(GlyphChars[i].ToString(), 60, i * 32 + 16, 56, 0.5f, white, 0, squeeze);
        }
        // Slot 0: km/h. Slot 1: engine tell-tale. Slot 2: SRS. Slot 3: '!' triangle (general warning).
        c.Text("km/h", 40, 64, 64 + 50, 0.5f, white, 1);
        c.Shape(new RectInt(128, 64, 128, 64), (x, y) => EngineIcon(x - 128f - 32f, y - 64f - 4f), white);
        c.Text("SRS", 40, 256 + 64, 64 + 50, 0.5f, white, 2);
        c.Shape(new RectInt(384, 64, 128, 64), (x, y) =>
        {
            float u = x - 448f, v = y - 64f;
            bool tri = v > 8f && v < 56f && Mathf.Abs(u) < (v - 8f) * 0.6f;
            bool hole = v > 15f && v < 51f && Mathf.Abs(u) < (v - 15f) * 0.6f - 4f;
            bool mark = (Mathf.Abs(u) < 3f && v > 24f && v < 41f) || (Mathf.Abs(u) < 3f && v > 44f && v < 49f);
            return (tri && !hole) || mark;
        }, white);
        for (int i = 0; i < c.Px.Length; i++) { float v = c.Px[i].r; c.Px[i] = new Color(v, v, v, 1f); }
        return c;
    }

    /// <summary>The ISO engine-malfunction symbol in a 64 x 56 box (x 0..64, y 0..56 from the top).</summary>
    private static bool EngineIcon(float x, float y)
    {
        bool body = x > 12f && x < 50f && y > 18f && y < 46f && !(x > 16f && x < 46f && y > 22f && y < 42f);
        bool top = x > 22f && x < 38f && y > 10f && y < 14f;
        bool stem = x > 28f && x < 32f && y > 12f && y < 20f;
        bool left = x > 4f && x < 14f && y > 26f && y < 30f;
        bool leftBar = x > 4f && x < 8f && y > 22f && y < 40f;
        bool right = x > 48f && x < 56f && y > 28f && y < 32f;
        bool fan = x > 54f && x < 58f && y > 20f && y < 42f;
        return body || top || stem || left || leftBar || right || fan;
    }

    // ------------------------------------------------------------------ M4

    // Band rows are atlas texture rows (0 at the bottom of the jpg file), which run down the upright cluster.
    private static Texture2D LoadAtlas()
    {
        var atlas = new Texture2D(2, 2, TextureFormat.RGBA32, false);
        atlas.LoadImage(File.ReadAllBytes(AtlasPath));
        if (atlas.width != 1024 || atlas.height != 1024) throw new InvalidOperationException("M4 dash atlas is " + atlas.width + "x" + atlas.height);
        return atlas;
    }

    private static Canvas M4Band()
    {
        Texture2D atlas = LoadAtlas();
        var c = new Canvas(1024, 384, Color.black);
        Color32[] src = atlas.GetPixels32();
        for (int y = 0; y < 384; y++)
            for (int x = 0; x < 1024; x++)
            {
                Color32 p = src[y * 1024 + x];
                c.Px[y * 1024 + x] = new Color(p.r / 255f, p.g / 255f, p.b / 255f, 1f);
            }
        UnityEngine.Object.DestroyImmediate(atlas);
        var bg = new Color(4f / 255f, 6f / 255f, 10f / 255f, 1f);
        // The painted P, 0 and mph; the mileage and the outside temperature; the left arc's 0-8 labels.
        c.Fill(new RectInt(462, 146, 78, 60), bg);
        c.Fill(new RectInt(476, 224, 52, 42), bg);
        c.Fill(new RectInt(562, 226, 46, 24), bg);
        c.Fill(new RectInt(176, 332, 12, 24), bg);
        c.Fill(new RectInt(118, 332, 66, 24), bg);
        c.Fill(new RectInt(780, 338, 60, 30), bg);
        c.Fill(new RectInt(354, 52, 22, 20), bg);
        c.Fill(new RectInt(329, 104, 24, 22), bg);
        c.Fill(new RectInt(310, 168, 26, 21), bg);
        c.Fill(new RectInt(322, 235, 24, 21), bg);
        c.Fill(new RectInt(339, 295, 22, 21), bg);
        var label = new Color(0.93f, 0.93f, 0.93f, 1f);
        Action<int, int, float> put = (x, y, a) => c.Blend(x, y, label, a);
        // Left arc relabelled for speed: 0 / 60 / 120 / 180 / 240 km/h at the old 0 / 2 / 4 / 6 / 8 positions.
        c.Text("240", 17, 356, 69, 0f, put, 0, 0.8f);
        c.Text("180", 17, 331, 123, 0f, put, 0, 0.8f);
        c.Text("120", 17, 313, 186, 0f, put, 0, 0.8f);
        c.Text("60", 17, 325, 253, 0f, put, 0, 0.85f);
        c.Text("0", 17, 342, 312, 0f, put, 0, 0.9f);
        var soft = new Color(0.82f, 0.84f, 0.86f, 1f);
        c.Text("km/h", 17, 566, 246, 0f, (x, y, a) => c.Blend(x, y, soft, a), 0);
        c.Text("520 km", 22, 120, 353, 0f, (x, y, a) => c.Blend(x, y, label, a), 0);
        c.Text("+21 C", 22, 786, 364, 0f, (x, y, a) => c.Blend(x, y, label, a), 0);
        return c;
    }

    // Arc polygons in band pixels (x right, y down), hand-picked from the artwork.
    private static readonly Vector2[] RightArc =
    {
        new Vector2(652, 56), new Vector2(673, 71), new Vector2(701, 107), new Vector2(721, 145), new Vector2(732, 180),
        new Vector2(729, 215), new Vector2(719, 250), new Vector2(706, 281), new Vector2(691, 301), new Vector2(684, 316),
        new Vector2(651, 316), new Vector2(657, 290), new Vector2(667, 262), new Vector2(682, 225), new Vector2(688, 190),
        new Vector2(687, 160), new Vector2(677, 128), new Vector2(661, 95), new Vector2(643, 66)
    };

    private static readonly Vector2[] LeftArc =
    {
        new Vector2(359, 51), new Vector2(340, 61), new Vector2(305, 95), new Vector2(277, 130), new Vector2(263, 180),
        new Vector2(270, 215), new Vector2(282, 248), new Vector2(295, 280), new Vector2(309, 313), new Vector2(341, 313),
        new Vector2(329, 280), new Vector2(315, 235), new Vector2(303, 190), new Vector2(305, 160), new Vector2(314, 128),
        new Vector2(336, 85), new Vector2(361, 56)
    };

    private static readonly Vector2[] CoolantArc =
    {
        new Vector2(883, 334), new Vector2(905, 334), new Vector2(931, 326), new Vector2(951, 306), new Vector2(964, 281),
        new Vector2(969, 255), new Vector2(966, 237), new Vector2(955, 229), new Vector2(939, 235), new Vector2(949, 251),
        new Vector2(951, 270), new Vector2(944, 289), new Vector2(929, 301), new Vector2(905, 309), new Vector2(881, 311)
    };

    private static readonly Vector2[] CoolantLine =
    {
        new Vector2(884, 322), new Vector2(905, 321), new Vector2(930, 313), new Vector2(948, 297), new Vector2(958, 277),
        new Vector2(960, 255), new Vector2(952, 233)
    };

    // Arc ends in band rows (the brief's glTF v 0.692-0.945 right, 0.695-0.945 left: row = (1 - v) * 1024).
    public const float LeftArcBottom = 312.3f, RightArcBottom = 315.4f, ArcTop = 56.3f;

    private static Canvas M4Arcs()
    {
        var c = new Canvas(1024, 384, new Color(0f, 0f, 0f, 0f));
        c.Shape(Box(LeftArc), (x, y) => InPolygon(LeftArc, x, y), (x, y, a) =>
        {
            float pos = Mathf.Clamp01((LeftArcBottom - (y + 0.5f)) / (LeftArcBottom - ArcTop));
            Color p = c.Px[y * 1024 + x];
            c.Px[y * 1024 + x] = new Color(pos, p.g, p.b, Mathf.Max(p.a, a));
        });
        c.Shape(Box(RightArc), (x, y) => InPolygon(RightArc, x, y), (x, y, a) =>
        {
            float pos = Mathf.Clamp01((RightArcBottom - (y + 0.5f)) / (RightArcBottom - ArcTop));
            Color p = c.Px[y * 1024 + x];
            c.Px[y * 1024 + x] = new Color(p.r, pos, p.b, Mathf.Max(p.a, a));
        });
        float total = 0f;
        for (int i = 1; i < CoolantLine.Length; i++) total += Vector2.Distance(CoolantLine[i - 1], CoolantLine[i]);
        c.Shape(Box(CoolantArc), (x, y) => InPolygon(CoolantArc, x, y), (x, y, a) =>
        {
            if (a < 0.5f) return;
            float pos = AlongLine(CoolantLine, new Vector2(x + 0.5f, y + 0.5f)) / total;
            Color p = c.Px[y * 1024 + x];
            c.Px[y * 1024 + x] = new Color(p.r, p.g, (1f + Mathf.Clamp01(pos) * 253f) / 255f, p.a);
        });
        return c;
    }

    private static float AlongLine(Vector2[] line, Vector2 p)
    {
        float best = float.MaxValue, at = 0f, run = 0f;
        for (int i = 1; i < line.Length; i++)
        {
            Vector2 a = line[i - 1], b = line[i];
            float len = Vector2.Distance(a, b);
            float t = Mathf.Clamp01(Vector2.Dot(p - a, b - a) / Mathf.Max(1e-4f, len * len));
            float d = Vector2.Distance(p, a + (b - a) * t);
            if (d < best) { best = d; at = run + t * len; }
            run += len;
        }
        return at;
    }

    private static RectInt Box(Vector2[] poly)
    {
        float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
        foreach (Vector2 p in poly) { x0 = Mathf.Min(x0, p.x); y0 = Mathf.Min(y0, p.y); x1 = Mathf.Max(x1, p.x); y1 = Mathf.Max(y1, p.y); }
        return new RectInt(Mathf.FloorToInt(x0) - 1, Mathf.FloorToInt(y0) - 1, Mathf.CeilToInt(x1 - x0) + 3, Mathf.CeilToInt(y1 - y0) + 3);
    }

    private static bool InPolygon(Vector2[] poly, float x, float y)
    {
        bool inside = false;
        for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
        {
            Vector2 a = poly[i], b = poly[j];
            if ((a.y > y) != (b.y > y) && x < (b.x - a.x) * (y - a.y) / (b.y - a.y) + a.x) inside = !inside;
        }
        return inside;
    }

    // ------------------------------------------------------------------ E30

    private static void E30Face(out Canvas face, out Canvas glow)
    {
        const int w = 1024, h = 384;
        var plate = new Color(0.018f, 0.018f, 0.02f, 1f);
        var f = new Canvas(w, h, plate);
        var g = new Canvas(w, h, new Color(0f, 0f, 0f, 0f));
        var mark = new Color(0.86f, 0.86f, 0.84f, 1f);
        var red = new Color(0.78f, 0.06f, 0.04f, 1f);
        var lampOff = new Color(0.07f, 0.05f, 0.05f, 1f);
        Action<int, int, float> white = (x, y, a) => { f.Blend(x, y, mark, a); g.Max(x, y, 0, a); };
        Action<int, int, float> redPut = (x, y, a) => { f.Blend(x, y, red, a); g.Max(x, y, 0, a * 0.8f); };

        // Plate: a soft vignette and the two dial rings.
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float e = Mathf.Min(Mathf.Min(x, w - 1 - x) / 60f, Mathf.Min(y, h - 1 - y) / 40f);
                f.Px[y * w + x] = plate * Mathf.Lerp(0.55f, 1f, Mathf.Clamp01(e));
            }
        foreach (float cx in new[] { E30SpeedX, E30TachX })
            f.Shape(new RectInt((int)(cx - E30DialR - 8), (int)(E30DialY - E30DialR - 8), (int)(E30DialR * 2 + 16), (int)(E30DialR * 2 + 16)),
                (x, y) => { float r = Vector2.Distance(new Vector2(x, y), new Vector2(cx, E30DialY)); return r > E30DialR + 1f && r < E30DialR + 4f; },
                (x, y, a) => f.Blend(x, y, new Color(0.12f, 0.12f, 0.13f, 1f), a));

        // Speedometer 0-260 km/h: majors every 20 with numbers, minors every 10.
        for (int v = 0; v <= 260; v += 10)
        {
            float ang = E30A0 + E30Sweep * v / 260f;
            bool major = v % 20 == 0;
            Tick(f, E30SpeedX, E30DialY, ang, major ? E30DialR * 0.84f : E30DialR * 0.91f, E30DialR, major ? 4.2f : 2.4f, white);
            if (major)
            {
                Vector2 p = Polar(E30SpeedX, E30DialY, ang, E30DialR * 0.66f);
                f.Text(v.ToString(), 22, p.x, p.y + 8f, 0.5f, white, 0, 0.85f);
            }
        }
        f.Text("km/h", 18, E30SpeedX, E30DialY + 62f, 0.5f, white, 0);
        // Tachometer 0-8 x1000: majors every 1000, minors every 250, red from 7250.
        for (int r = 0; r <= 8000; r += 250)
        {
            float ang = E30A0 + E30Sweep * r / 8000f;
            bool major = r % 1000 == 0;
            bool half = r % 500 == 0;
            Tick(f, E30TachX, E30DialY, ang, major ? E30DialR * 0.84f : half ? E30DialR * 0.89f : E30DialR * 0.93f, E30DialR,
                major ? 4.6f : 2.4f, r >= 7250 ? redPut : white);
            if (major)
            {
                Vector2 p = Polar(E30TachX, E30DialY, ang, E30DialR * 0.66f);
                f.Text((r / 1000).ToString(), 32, p.x, p.y + 12f, 0.5f, r >= 7250 ? redPut : white, 0);
            }
        }
        f.Shape(new RectInt((int)(E30TachX - E30DialR), (int)(E30DialY - E30DialR), (int)(E30DialR * 2), (int)(E30DialR * 2)), (x, y) =>
        {
            Vector2 d = new Vector2(x - E30TachX, y - E30DialY);
            float rr = d.magnitude;
            float ang = Mathf.Atan2(d.x, -d.y) * Mathf.Rad2Deg;
            float a0 = E30A0 + E30Sweep * 7250f / 8000f, a1 = E30A0 + E30Sweep;
            return rr > E30DialR * 0.955f && rr < E30DialR * 1.0f && ang >= a0 && ang <= a1;
        }, redPut);
        f.Text("1/min x1000", 15, E30TachX, E30DialY + 58f, 0.5f, white, 0);
        // The M stripes inside the tachometer.
        Color[] stripes = { new Color(0.1f, 0.45f, 0.85f), new Color(0.2f, 0.15f, 0.55f), new Color(0.85f, 0.08f, 0.06f) };
        for (int i = 0; i < 3; i++)
            f.Fill(new RectInt((int)E30TachX - 20 + i * 10, (int)E30DialY - 70, 7, 22), stripes[i]);
        f.Text("M", 22, E30TachX + 18f, E30DialY - 48f, 0f, white, 0);

        // Sub-gauges: fuel under the speedometer (needle); in the tachometer the M3's oil-temperature gauge (its needle
        // printed at a warm 0.55, oil temperature is not simulated) and the coolant gauge (needle).
        SubGauge(f, L.FuelX, L.SubR, white, redPut, "0", "1", false);
        f.Text("1/2", 12, L.FuelX, L.SubY - L.SubR - 5f, 0.5f, white, 0);
        SubGauge(f, L.OilX, L.SmallR, white, redPut, "50", "150", false);
        f.Text("OIL", 11, L.OilX, L.SubY - L.SmallR - 5f, 0.5f, white, 0);
        {
            float ang = E30SubA0 + E30SubSweep * 0.55f;
            Tick(f, L.OilX, L.SubY, ang, -L.SmallR * 0.18f, L.SmallR * 0.9f, 2.6f, (x, y, a) => { f.Blend(x, y, new Color(0.95f, 0.25f, 0.08f, 1f), a); g.Max(x, y, 0, a); });
            f.Shape(new RectInt((int)L.OilX - 6, (int)L.SubY - 6, 12, 12), (x, y) => Vector2.Distance(new Vector2(x, y), new Vector2(L.OilX, L.SubY)) < 4.5f,
                (x, y, a) => f.Blend(x, y, new Color(0.01f, 0.01f, 0.012f, 1f), a));
        }
        SubGauge(f, L.CoolantX, L.SmallR, white, redPut, "C", "H", true);

        // Warning lamp strip between the dials: oil pressure (G), charge (B), check engine (A), plus static lamps.
        int sx = (int)((E30SpeedX + E30TachX) * 0.5f);
        RectInt[] lamps = { new RectInt(sx - 26, 70, 52, 34), new RectInt(sx - 26, 114, 52, 34), new RectInt(sx - 26, 158, 52, 34),
                            new RectInt(sx - 26, 202, 52, 34), new RectInt(sx - 26, 246, 52, 34) };
        foreach (RectInt r in lamps) f.Fill(r, new Color(0.03f, 0.03f, 0.032f, 1f));
        Action<int, int, float> Lamp(int channel) => (x, y, a) => { f.Blend(x, y, lampOff, a); g.Max(x, y, channel, a); };
        f.Text("OIL", 20, sx, lamps[0].yMin + 25, 0.5f, Lamp(1), 1);
        f.Shape(lamps[1], (x, y) =>
        {
            float u = x - sx, v = y - lamps[1].yMin;
            bool box = Mathf.Abs(u) < 16f && v > 9f && v < 28f && !(Mathf.Abs(u) < 13f && v > 12f && v < 25f);
            bool posts = (Mathf.Abs(u + 9f) < 3f || Mathf.Abs(u - 9f) < 3f) && v > 5f && v <= 9f;
            bool plus = (Mathf.Abs(u - 8f) < 4f && Mathf.Abs(v - 18.5f) < 1f) || (Mathf.Abs(u - 8f) < 1f && Mathf.Abs(v - 18.5f) < 4f);
            bool minus = Mathf.Abs(u + 8f) < 4f && Mathf.Abs(v - 18.5f) < 1f;
            return box || posts || plus || minus;
        }, Lamp(2));
        f.Shape(lamps[2], (x, y) => EngineIcon((x - (sx - 22f)) * 64f / 44f, (y - lamps[2].yMin) * 56f / 34f), Lamp(3));
        f.Text("BRAKE", 13, sx, lamps[3].yMin + 22, 0.5f, (x, y, a) => f.Blend(x, y, lampOff, a), 0);
        f.Text("ABS", 15, sx, lamps[4].yMin + 23, 0.5f, (x, y, a) => f.Blend(x, y, lampOff, a), 1);
        f.Text("BMW", 16, sx, 340, 0.5f, (x, y, a) => f.Blend(x, y, new Color(0.35f, 0.35f, 0.36f, 1f), a), 2);

        for (int i = 0; i < f.Px.Length; i++)
            f.Px[i] = new Color(Mathf.LinearToGammaSpace(f.Px[i].r), Mathf.LinearToGammaSpace(f.Px[i].g), Mathf.LinearToGammaSpace(f.Px[i].b), 1f);
        face = f;
        glow = g;
    }

    private static void SubGauge(Canvas f, float cx, float radius, Action<int, int, float> white, Action<int, int, float> redPut, string lo, string hi, bool hotRed)
    {
        for (int i = 0; i <= 4; i++)
        {
            float ang = E30SubA0 + E30SubSweep * i / 4f;
            Tick(f, cx, L.SubY, ang, radius * 0.72f, radius, i == 2 ? 2.2f : 3f, hotRed && i == 4 ? redPut : white);
        }
        int size = radius > 30f ? 14 : 12;
        f.Text(lo, size, cx - radius * 0.9f, L.SubY + 10f, 0.5f, white, 0);
        f.Text(hi, size, cx + radius * 0.9f, L.SubY + 10f, 0.5f, hotRed ? redPut : white, 0);
    }

    private static Vector2 Polar(float cx, float cy, float clockwiseFromTop, float r)
    {
        float a = clockwiseFromTop * Mathf.Deg2Rad;
        return new Vector2(cx + Mathf.Sin(a) * r, cy - Mathf.Cos(a) * r);
    }

    private static void Tick(Canvas f, float cx, float cy, float ang, float r0, float r1, float width, Action<int, int, float> put)
    {
        Vector2 a = Polar(cx, cy, ang, r0), b = Polar(cx, cy, ang, r1);
        var box = new RectInt((int)(Mathf.Min(a.x, b.x) - width - 2), (int)(Mathf.Min(a.y, b.y) - width - 2),
            (int)(Mathf.Abs(a.x - b.x) + 2 * width + 5), (int)(Mathf.Abs(a.y - b.y) + 2 * width + 5));
        f.Shape(box, (x, y) =>
        {
            Vector2 p = new Vector2(x, y), d = b - a;
            float t = Mathf.Clamp01(Vector2.Dot(p - a, d) / d.sqrMagnitude);
            return Vector2.Distance(p, a + d * t) < width * 0.5f;
        }, put);
    }

    // ------------------------------------------------------------------ Concept

    // The generator's geometry (CarsRealismTextures.Display): arcs at w/2 -/+ 300, 0.62 h, radius 78-92 px,
    // angles -40..200 (0 outward, 90 up), 12-degree segments of which 9 are lit.
    private static void Concept(out Canvas still, out Canvas arcs)
    {
        const int w = 1024, h = 256;
        var ice = new Color(0.70f, 0.86f, 1.0f);
        var dim = new Color(0.10f, 0.16f, 0.22f);
        var s = new Canvas(w, h, new Color(0.004f, 0.006f, 0.01f, 1f));
        var m = new Canvas(w, h, new Color(0f, 0f, 0f, 0f));
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                for (int side = -1; side <= 1; side += 2)
                {
                    float cxA = w * 0.5f + side * 300f, cyA = h * 0.62f;
                    float dx = x - cxA, dy = y - cyA, r = Mathf.Sqrt(dx * dx + dy * dy);
                    if (r < 78f || r > 92f) continue;
                    float a = Mathf.Atan2(-dy, dx * side) * Mathf.Rad2Deg;
                    if (a < -40f || a > 200f) continue;
                    float seg = Mathf.Repeat(a + 40f, 12f);
                    if (seg > 9f) continue;
                    int index = Mathf.Clamp(Mathf.FloorToInt((a + 40f) / 12f), 0, 19);
                    s.Blend(x, y, dim, 1f);
                    float code = (1f + (index + 0.5f) / 20f * 253f) / 255f;
                    Color p = m.Px[y * w + x];
                    if (side < 0) p.r = code; else p.g = code;
                    m.Px[y * w + x] = p;
                }
                if ((y == 18 || y == h - 19) && x > 120 && x < w - 120) s.Blend(x, y, dim, 1f);
            }
        Action<int, int, float> Put(Color c) => (x, y, a) => s.Blend(x, y, c, a);
        s.Text("km/h", 30, w * 0.5f, h * 0.82f, 0.5f, Put(dim * 3f), 2);
        s.Text("AURELLE", 28, w * 0.5f, h * 0.22f, 0.5f, Put(ice), 2);
        s.Text("RANGE 412 km", 20, w * 0.5f + 300f - 38f, h * 0.84f, 0.5f, Put(dim * 3f), 2);
        s.Text("21.0 C", 20, w * 0.5f - 300f, h * 0.84f, 0.5f, Put(dim * 3f), 2);
        m.Text("READY", 22, w * 0.5f + 300f, h * 0.70f, 0.5f, (x, y, a) => m.Max(x, y, 2, a), 2);
        m.Text("SYSTEM FAULT", 17, w * 0.5f + 300f, h * 0.70f, 0.5f, (x, y, a) => m.Max(x, y, 3, a), 1);
        for (int i = 0; i < s.Px.Length; i++)
            s.Px[i] = new Color(Mathf.LinearToGammaSpace(s.Px[i].r), Mathf.LinearToGammaSpace(s.Px[i].g), Mathf.LinearToGammaSpace(s.Px[i].b), 1f);
        still = s;
        arcs = m;
    }

    // ------------------------------------------------------------------ output

    private static void Save(Canvas c, string path, bool flipToUpright, bool srgb, bool mips, bool bilinear)
    {
        var tex = new Texture2D(c.W, c.H, TextureFormat.RGBA32, false, !srgb);
        var px = new Color32[c.Px.Length];
        for (int y = 0; y < c.H; y++)
        {
            int row = flipToUpright ? c.H - 1 - y : y;
            for (int x = 0; x < c.W; x++)
            {
                Color p = c.Px[y * c.W + x];
                px[row * c.W + x] = new Color32(B(p.r), B(p.g), B(p.b), B(p.a));
            }
        }
        tex.SetPixels32(px);
        tex.Apply(false);
        File.WriteAllBytes(path, tex.EncodeToPNG());
        UnityEngine.Object.DestroyImmediate(tex);
        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
        var importer = (TextureImporter)AssetImporter.GetAtPath(path);
        importer.textureType = TextureImporterType.Default;
        importer.sRGBTexture = srgb;
        importer.mipmapEnabled = mips;
        importer.alphaSource = TextureImporterAlphaSource.FromInput;
        importer.alphaIsTransparency = false;
        importer.wrapMode = TextureWrapMode.Clamp;
        importer.filterMode = bilinear ? FilterMode.Trilinear : FilterMode.Bilinear;
        importer.anisoLevel = mips ? 4 : 1;
        importer.npotScale = TextureImporterNPOTScale.None;
        importer.isReadable = false;
        // Masks hold exact codes: no compression. Artwork may compress on Android only.
        importer.textureCompression = TextureImporterCompression.Uncompressed;
        var android = importer.GetPlatformTextureSettings("Android");
        android.overridden = true;
        android.maxTextureSize = 1024;
        android.format = srgb ? TextureImporterFormat.ASTC_4x4 : TextureImporterFormat.RGBA32;
        importer.SetPlatformTextureSettings(android);
        importer.SaveAndReimport();
    }

    private static byte B(float v) => (byte)Mathf.Clamp(Mathf.RoundToInt(v * 255f), 0, 255);

    private static void WriteMaterial()
    {
        Shader shader = AssetDatabase.LoadAssetAtPath<Shader>(ShaderPath);
        if (shader == null) throw new InvalidOperationException("Missing " + ShaderPath);
        string path = Folder + "/InstrumentScreen.mat";
        Material mat = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (mat == null)
        {
            mat = new Material(shader) { name = "InstrumentScreen" };
            AssetDatabase.CreateAsset(mat, path);
        }
        mat.shader = shader;
        mat.SetTexture("_GlyphMap", AssetDatabase.LoadAssetAtPath<Texture2D>(Folder + "/Glyphs.png"));
        EditorUtility.SetDirty(mat);
    }

    private static void EnsureFolder(string folder)
    {
        if (AssetDatabase.IsValidFolder(folder)) return;
        string parent = Path.GetDirectoryName(folder).Replace('\\', '/');
        EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, Path.GetFileName(folder));
    }
}
#endif
