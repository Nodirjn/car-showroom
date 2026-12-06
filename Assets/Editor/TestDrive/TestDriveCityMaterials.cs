#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using AurelleRealism;
using UnityEditor;
using UnityEditor.Rendering.Universal.ShaderGUI;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// The test drive city's surfaces as physically sized CC0 PBR materials (Poly Haven, ambientCG; see each folder's
/// SOURCE.txt). Menu: Aurelle > Realism > Test Drive City Materials. Batch:
///   Unity -batchmode -projectPath PROJECT -executeMethod TestDriveCityMaterials.Run   (exit code 0 = all done)
/// Idempotent: a second run changes nothing.
/// - Import settings of the textures (colour and normal 2048 PC / 1024 Quest, masks 1024 / 512) and of the night sky
///   HDR (2D, U repeat, V clamp, no mips; BC6H 2048 on PC, RGB9E5 1024 on Quest).
/// - Generates MacroNoise.png (a 3-octave fbm around mid grey, imported linear: URP's _DETAIL_MULX2 multiplies by
///   2 x the linear value, so 128 is x1.0) and PaintWear.png (white, alpha worn off on about 3 % of the texels);
///   seeded, and written only when the bytes differ.
/// - Base colours from target mean albedos: each tint is the target divided by the texture's own mean linear colour.
/// - Rewrites the scene's exterior materials in place (same assets, same GUIDs) to 'Aurelle/World Box Lit', whose
///   base UVs come from world space: _BaseMap scale = 1 / the texture's size in metres.
/// - Creates the extra city materials in Resources/TestDrive/CitySurfaces (loaded by name at run time, so their
///   shader_feature variants ship).
/// </summary>
public static class TestDriveCityMaterials
{
    private const string MenuPath = "Aurelle/Realism/Test Drive City Materials";
    private const string LogPrefix = "[Test Drive City Materials] ";
    private const string PolyHaven = "Assets/ThirdParty/PolyHaven/";
    private const string AmbientCg = "Assets/ThirdParty/ambientCG/";
    private const string Exterior = "Assets/Materials/Exterior/";
    private const string OldPolyHaven = "Assets/Environment/Textures/PolyHaven/";
    public const string OutFolder = "Assets/Resources/TestDrive/CitySurfaces";
    public const string WorldShaderName = "Aurelle/World Box Lit";
    private const string NightSky = PolyHaven + "kloppenheim_02_puresky/kloppenheim_02_puresky_2k.hdr";
    private const string DaySky = "Assets/Environment/HDRI/Kloppenheim_06_PureSky_2K.hdr";
    private const string SkyShaderName = "Aurelle/Test Drive Sky Blend";

    private static int errors;
    private static readonly List<string> report = new List<string>();

    private sealed class Pbr
    {
        public Texture2D baseMap, normal, mask;
    }

    [MenuItem(MenuPath)]
    private static void MenuRun()
    {
        int failures = Apply();
        Debug.Log(LogPrefix + (failures == 0 ? "done" : failures + " problem(s), see the log"));
    }

    /// <summary>Batch entry point: exits the editor with 0 when everything was found and written, 1 otherwise.</summary>
    public static void Run()
    {
        int code = 1;
        try { code = Apply() == 0 ? 0 : 1; }
        catch (Exception e) { Debug.LogException(e); code = 1; }
        Debug.Log(LogPrefix + "exit " + code);
        EditorApplication.Exit(code);
    }

    private static int Apply()
    {
        errors = 0;
        report.Clear();
        Shader world = Shader.Find(WorldShaderName);
        Shader lit = Shader.Find("Universal Render Pipeline/Lit");
        if (world == null) Fail("shader '" + WorldShaderName + "' not found (Assets/Resources/TestDriveWorldLit.shader)");
        if (lit == null) Fail("URP Lit not found");
        if (world == null || lit == null) return errors;
        if (ShaderUtil.ShaderHasError(world)) Fail("shader '" + WorldShaderName + "' has compile errors");

        EnsureFolder(OutFolder);
        AssetDatabase.StartAssetEditing();
        try
        {
            WriteMacroNoise(OutFolder + "/MacroNoise.png");
            WritePaintWear(OutFolder + "/PaintWear.png");
        }
        finally { AssetDatabase.StopAssetEditing(); }
        AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
        ConfigureSky(NightSky);
        InteriorAssets.ConfigureTexture(OutFolder + "/MacroNoise.png", InteriorTexKind.Mask, 512, 512);
        InteriorAssets.ConfigureTexture(OutFolder + "/PaintWear.png", InteriorTexKind.Mask, 512, 512);
        ConfigureAlphaCoverage(OutFolder + "/PaintWear.png");
        Texture2D macro = Load(OutFolder + "/MacroNoise.png");
        Texture2D wear = Load(OutFolder + "/PaintWear.png");

        Pbr sandstone = PolyHavenSet("sandstone_blocks_08");
        Pbr redBrick = PolyHavenSet("red_bricks_04");
        Pbr panels = PolyHavenSet("concrete_panels");
        Pbr tiles = PolyHavenSet("rectangular_facade_tiles");
        Pbr beige = PolyHavenSet("beige_wall_001");
        Pbr brickWall = PolyHavenSet("brick_wall_001", "brick_wall_001_diffuse_2k.jpg");
        Pbr worn = PolyHavenSet("concrete_floor_worn_001");
        Pbr pavement = PolyHavenSet("concrete_pavement");
        Pbr granite = PolyHavenSet("granite_tile");
        var asphalt = new Pbr
        {
            baseMap = Tex(OldPolyHaven + "asphalt_02_diff_2k.jpg", InteriorTexKind.Color),
            normal = Tex(PolyHaven + "asphalt_02/asphalt_02_nor_gl_2k.jpg", InteriorTexKind.Normal),
            mask = Tex(PolyHaven + "asphalt_02/asphalt_02_mask_1k.png", InteriorTexKind.Mask),
        };
        var grass = new Pbr
        {
            baseMap = Tex(AmbientCg + "Grass004/Grass004_1K_Color.jpg", InteriorTexKind.Color),
            normal = Tex(AmbientCg + "Grass004/Grass004_1K_NormalGL.jpg", InteriorTexKind.Normal),
            mask = Tex(AmbientCg + "Grass004/Grass004_1K_Mask.png", InteriorTexKind.Mask),
        };
        var wood = new Pbr
        {
            baseMap = Tex(PolyHaven + "synthetic_wood/synthetic_wood_diff_1k.jpg", InteriorTexKind.Color, 1024),
            normal = Tex(PolyHaven + "synthetic_wood/synthetic_wood_nor_gl_1k.jpg", InteriorTexKind.Normal, 1024),
            mask = Tex(PolyHaven + "synthetic_wood/synthetic_wood_mask_1k.png", InteriorTexKind.Mask),
        };

        // The scene's materials, rewritten in place. Each tint is worked out from the texture's own mean colour so the
        // surface ends up with a plausible mean albedo (linear): several of these CC0 scans are dark or strongly
        // tinted (concrete_floor_worn_001 0.09, rectangular_facade_tiles 0.09, asphalt_02 0.10, warm pavement), and a
        // fixed tint on them gave navy-black facades, black curbs and orange paving.
        WorldBox(Existing("Facade_Light_Limestone"), world, sandstone, Albedo(sandstone, 0.40f, 0.36f, 0.29f), 3.0f);
        WorldBox(Existing("Facade_Warm_Brick"), world, redBrick, Albedo(redBrick, 0.17f, 0.075f, 0.04f), 2.5f);
        WorldBox(Existing("Facade_Graphite"), world, panels, Albedo(panels, 0.12f, 0.122f, 0.128f), 8.0f);
        WorldBox(Existing("Facade_Blue_Ceramic"), world, tiles, Albedo(tiles, 0.15f, 0.175f, 0.21f), 2.0f);
        // Aged asphalt (0.07): dark enough to read as tarmac by day, light enough to show the lanterns' light at night.
        foreach (string name in new[] { "Asphalt", "Asphalt_Vertical" })
            WorldBox(Existing(name), world, asphalt, Albedo(asphalt, 0.07f, 0.07f, 0.072f), 3.0f, bump: 0.8f, detail: macro, detailScale: 0.075f);
        // Cycle tracks: pigmented asphalt (the road's grain and normal) in the original green tone.
        WorldBox(Existing("Bicycle_Lane_Green"), world, asphalt, Albedo(asphalt, 0.045f, 0.10f, 0.07f), 3.0f, bump: 0.8f, detail: macro, detailScale: 0.075f);
        int sidewalks = 0;
        foreach (string path in Directory.GetFiles(Exterior, "Sidewalk_Concrete*.mat"))
        {
            WorldBox(Existing(Path.GetFileNameWithoutExtension(path)), world, pavement, Albedo(pavement, 0.25f, 0.24f, 0.22f), 1.8f);
            sidewalks++;
        }
        if (sidewalks == 0) Fail("no Sidewalk_Concrete*.mat in " + Exterior);
        // Grass004's roughness map is unusually low (0.26 on average); a lawn reads matte, so smoothness is scaled.
        foreach (string name in new[] { "Urban_Grassland", "Distant_Hill_Vegetation" })
            WorldBox(Existing(name), world, grass, Albedo(grass, 0.06f, 0.095f, 0.028f), 1.4f, smoothness: 0.3f, detail: macro, detailScale: 0.05f);
        // Road paint: worn-off alpha (cut-out with alpha to coverage under MSAA), the asphalt's normal through it,
        // and a depth offset so it wins against the road it lies on.
        Material marking = Existing("Road_Marking_Ivory");
        if (marking != null)
        {
            var paint = new Pbr { baseMap = wear, normal = asphalt.normal, mask = null };
            // A 3 m wear tile: its chips do not line up with the 0.95 m stripe pitch or repeat every metre.
            WorldBox(marking, world, paint, new Color(0.86f, 0.85f, 0.80f), 3.0f, bump: 0.5f, smoothness: 0.35f, alphaClip: true, zOffset: -1f);
        }

        // New city materials, loaded by name at run time.
        WorldBox(Created("Facade_Plaster_Cream", world), world, beige, Albedo(beige, 0.52f, 0.46f, 0.36f), 3.0f);
        WorldBox(Created("Facade_Plaster_White", world), world, beige, Albedo(beige, 0.62f, 0.60f, 0.55f), 3.0f);
        WorldBox(Created("Facade_Brick_Dark", world), world, brickWall, Albedo(brickWall, 0.11f, 0.068f, 0.05f), 3.0f);
        WorldBox(Created("Trim_Stone", world), world, worn, Albedo(worn, 0.34f, 0.33f, 0.31f), 3.0f, smoothness: 0.25f);
        // The interior set's granite is polished (smoothness 0.77); a plinth outdoors is honed.
        WorldBox(Created("Plinth_Granite", world), world, granite, Albedo(granite, 0.085f, 0.085f, 0.09f), 2.3f, smoothness: 0.6f);
        WorldBox(Created("Curb_Concrete", world), world, worn, Albedo(worn, 0.27f, 0.265f, 0.25f), 3.0f);
        Material bench = Created("Bench_Wood", lit);
        if (bench != null)
        {
            Setup(bench, lit, wood, Color.white, Vector2.one, 1f, 0.7f, 0f, null, 1f, false, 0f);
            Save(bench);
        }
        Material luminaire = Created("Luminaire_Dark", lit);
        if (luminaire != null)
        {
            Setup(luminaire, lit, new Pbr(), new Color(0.08f, 0.085f, 0.09f), Vector2.one, 1f, 0.5f, 0.6f, null, 1f, false, 0f);
            Save(luminaire);
        }
        SkyBlend();

        AssetDatabase.SaveAssets();
        foreach (string line in report) Debug.Log(LogPrefix + line);
        Debug.Log(LogPrefix + report.Count + " materials set, " + errors + " problem(s)");
        return errors;
    }

    // ------------------------------------------------------------------ materials

    private static void WorldBox(Material m, Shader world, Pbr set, Color tint, float metres, float bump = 1f, float smoothness = 1f,
        Texture2D detail = null, float detailScale = 1f, bool alphaClip = false, float zOffset = 0f)
    {
        if (m == null) return;
        if (set.baseMap == null) Fail(m.name + ": no base map");
        float st = 1f / metres;
        Setup(m, world, set, tint, new Vector2(st, st), bump, smoothness, 0f, detail, detailScale, alphaClip, zOffset);
        Save(m);
        report.Add(m.name + ": " + WorldShaderName + ", " + (set.baseMap != null ? set.baseMap.name : "-") + " at " + metres.ToString("0.###") + " m"
                   + (detail != null ? ", macro detail every " + (metres / detailScale).ToString("0") + " m" : "") + (alphaClip ? ", cut-out" : ""));
    }

    private static void Setup(Material m, Shader shader, Pbr set, Color tint, Vector2 scale, float bump, float smoothness, float metallic,
        Texture2D detail, float detailScale, bool alphaClip, float zOffset)
    {
        if (m.shader != shader) m.shader = shader;
        m.SetFloat("_WorkflowMode", 1f);
        m.SetTexture("_BaseMap", set.baseMap);
        m.SetTextureScale("_BaseMap", scale);
        m.SetTextureOffset("_BaseMap", Vector2.zero);
        m.SetColor("_BaseColor", tint);
        m.SetTexture("_BumpMap", set.normal);
        m.SetFloat("_BumpScale", bump);
        m.SetTexture("_MetallicGlossMap", set.mask);
        m.SetTexture("_OcclusionMap", set.mask);
        m.SetFloat("_OcclusionStrength", 1f);
        m.SetFloat("_SmoothnessTextureChannel", 0f);
        m.SetFloat("_Smoothness", smoothness);
        m.SetFloat("_Metallic", metallic);
        m.SetTexture("_SpecGlossMap", null);
        m.SetTexture("_ParallaxMap", null);
        m.SetTexture("_EmissionMap", null);
        m.SetColor("_EmissionColor", Color.black);
        m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.EmissiveIsBlack;
        m.SetTexture("_DetailMask", null);
        m.SetTexture("_DetailNormalMap", null);
        m.SetTexture("_DetailAlbedoMap", detail);
        m.SetTextureScale("_DetailAlbedoMap", detail != null ? new Vector2(detailScale, detailScale) : Vector2.one);
        m.SetTextureOffset("_DetailAlbedoMap", Vector2.zero);
        m.SetFloat("_DetailAlbedoMapScale", 1f);
        m.SetFloat("_DetailNormalMapScale", 1f);
        m.SetFloat("_SpecularHighlights", 1f);
        m.SetFloat("_EnvironmentReflections", 1f);
        m.SetFloat("_ReceiveShadows", 1f);
        m.SetFloat("_Surface", 0f);
        m.SetFloat("_Blend", 0f);
        m.SetFloat("_Cull", 2f);
        m.SetFloat("_AlphaClip", alphaClip ? 1f : 0f);
        m.SetFloat("_Cutoff", 0.5f);
        m.SetFloat("_QueueOffset", 0f);
        if (m.HasProperty("_ZOffsetFactor")) m.SetFloat("_ZOffsetFactor", zOffset);
        if (m.HasProperty("_ZOffsetUnits")) m.SetFloat("_ZOffsetUnits", zOffset);
        // URP's own keyword setup (alpha clip, alpha to coverage, render queue, normal map, mask, occlusion), then the
        // detail keywords the way URP's (internal) LitDetailGUI sets them.
        m.shaderKeywords = new string[0];
        BaseShaderGUI.SetMaterialKeywords(m, LitGUI.SetMaterialKeywords);
        CoreUtils.SetKeyword(m, "_DETAIL_MULX2", detail != null);
        CoreUtils.SetKeyword(m, "_DETAIL_SCALED", false);
        m.enableInstancing = true;
    }

    /// <summary>
    /// The day/night sky material (TestDriveDayNight copies it at run time and drives its blend). It references both
    /// panoramas, so the night sky ships with the build.
    /// </summary>
    private static void SkyBlend()
    {
        Shader shader = Shader.Find(SkyShaderName);
        if (shader == null)
        {
            Fail("shader '" + SkyShaderName + "' not found (Assets/Resources/TestDriveSkyBlend.shader)");
            return;
        }
        if (ShaderUtil.ShaderHasError(shader)) Fail("shader '" + SkyShaderName + "' has compile errors");
        Material m = Created("Sky_Blend", shader);
        if (m == null) return;
        if (m.shader != shader) m.shader = shader;
        m.SetTexture("_DayTex", Load(DaySky));
        m.SetTexture("_NightTex", Load(NightSky));
        m.SetColor("_DayTint", new Color(0.5f, 0.5f, 0.5f, 0.5f));
        m.SetFloat("_DayExposure", 1f);
        m.SetFloat("_DayRotation", 0f);
        m.SetFloat("_NightExposure", 0.08f);
        m.SetFloat("_NightRotation", 0f);
        m.SetFloat("_NightMax", 16f);
        m.SetFloat("_Night", 0f);
        m.SetVector("_GlowColor", new Vector4(0.035f, 0.022f, 0.012f, 0f));
        m.SetFloat("_GlowFalloff", 7f);
        Save(m);
        report.Add(m.name + ": " + SkyShaderName + ", day " + DaySky + ", night " + NightSky);
    }

    /// <summary>
    /// The base colour (gamma, as materials store it) that gives the texture a mean linear albedo of (r, g, b). It can
    /// exceed 1 for dark scans; the texel values stay well below 1.
    /// </summary>
    private static Color Albedo(Pbr set, float r, float g, float b)
    {
        Color mean = MeanLinear(set.baseMap);
        var linear = new Color(r / Mathf.Max(mean.r, 1e-3f), g / Mathf.Max(mean.g, 1e-3f), b / Mathf.Max(mean.b, 1e-3f), 1f);
        Color tint = linear.gamma;
        tint = new Color((float)Math.Round(tint.r, 3), (float)Math.Round(tint.g, 3), (float)Math.Round(tint.b, 3), 1f);
        if (set.baseMap != null && !report.Exists(line => line.StartsWith("albedo " + set.baseMap.name + ": mean", StringComparison.Ordinal) && line.Contains(Rgb(tint))))
            report.Add("albedo " + set.baseMap.name + ": mean " + Rgb(mean) + " -> " + Rgb(new Color(r, g, b)) + ", base colour " + Rgb(tint));
        return tint;
    }

    private static readonly Dictionary<string, Color> meanCache = new Dictionary<string, Color>();

    /// <summary>Mean linear colour of a texture, decoded from its source file (every 7th texel).</summary>
    private static Color MeanLinear(Texture2D texture)
    {
        if (texture == null) return Color.gray;
        string path = AssetDatabase.GetAssetPath(texture);
        if (meanCache.TryGetValue(path, out Color cached)) return cached;
        var decoded = new Texture2D(2, 2, TextureFormat.RGBA32, false, false);
        Color mean = new Color(0.214f, 0.214f, 0.214f, 1f);
        if (decoded.LoadImage(File.ReadAllBytes(path), false))
        {
            Color32[] px = decoded.GetPixels32();
            double r = 0, g = 0, b = 0;
            int n = 0;
            for (int i = 0; i < px.Length; i += 7, n++)
            {
                r += Mathf.GammaToLinearSpace(px[i].r / 255f);
                g += Mathf.GammaToLinearSpace(px[i].g / 255f);
                b += Mathf.GammaToLinearSpace(px[i].b / 255f);
            }
            if (n > 0) mean = new Color((float)(r / n), (float)(g / n), (float)(b / n), 1f);
        }
        else Fail("cannot decode " + path + " for its mean colour");
        UnityEngine.Object.DestroyImmediate(decoded);
        meanCache[path] = mean;
        return mean;
    }

    private static string Rgb(Color c) => "(" + c.r.ToString("0.###") + ", " + c.g.ToString("0.###") + ", " + c.b.ToString("0.###") + ")";

    private static Material Existing(string name)
    {
        string path = Exterior + name + ".mat";
        Material m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m == null) Fail("missing material " + path);
        return m;
    }

    private static Material Created(string name, Shader shader)
    {
        string path = OutFolder + "/" + name + ".mat";
        Material m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m != null) return m;
        m = new Material(shader) { name = name };
        AssetDatabase.CreateAsset(m, path);
        return AssetDatabase.LoadAssetAtPath<Material>(path);
    }

    private static void Save(Material m) => EditorUtility.SetDirty(m);

    // ------------------------------------------------------------------ textures

    private static Pbr PolyHavenSet(string id, string diffuse = null)
    {
        string dir = PolyHaven + id + "/";
        return new Pbr
        {
            baseMap = Tex(dir + (diffuse ?? id + "_diff_2k.jpg"), InteriorTexKind.Color),
            normal = Tex(dir + id + "_nor_gl_2k.jpg", InteriorTexKind.Normal),
            mask = Tex(dir + id + "_mask_1k.png", InteriorTexKind.Mask),
        };
    }

    private static Texture2D Tex(string path, InteriorTexKind kind, int pcMax = 0)
    {
        if (AssetImporter.GetAtPath(path) == null)
        {
            Fail("missing texture " + path);
            return null;
        }
        if (kind == InteriorTexKind.Mask) InteriorAssets.ConfigureTexture(path, kind, 1024, 512);
        else InteriorAssets.ConfigureTexture(path, kind, pcMax > 0 ? pcMax : 2048, 1024);
        return Load(path);
    }

    private static Texture2D Load(string path)
    {
        var t = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        if (t == null) Fail("cannot load " + path);
        return t;
    }

    private static void ConfigureAlphaCoverage(string path)
    {
        var ti = AssetImporter.GetAtPath(path) as TextureImporter;
        if (ti == null) return;
        if (ti.mipMapsPreserveCoverage && Mathf.Approximately(ti.alphaTestReferenceValue, 0.5f)) return;
        ti.mipMapsPreserveCoverage = true;
        ti.alphaTestReferenceValue = 0.5f;
        ti.SaveAndReimport();
    }

    /// <summary>The night sky: an equirectangular 2D HDR sampled at mip 0 by TestDriveSkyBlend.shader.</summary>
    private static void ConfigureSky(string path)
    {
        var ti = AssetImporter.GetAtPath(path) as TextureImporter;
        if (ti == null)
        {
            Fail("missing night sky " + path);
            return;
        }
        bool changed = false;
        void Set<T>(T current, T wanted, Action<T> apply)
        {
            if (EqualityComparer<T>.Default.Equals(current, wanted)) return;
            apply(wanted);
            changed = true;
        }
        Set(ti.textureType, TextureImporterType.Default, v => ti.textureType = v);
        Set(ti.textureShape, TextureImporterShape.Texture2D, v => ti.textureShape = v);
        Set(ti.mipmapEnabled, false, v => ti.mipmapEnabled = v);
        Set(ti.wrapModeU, TextureWrapMode.Repeat, v => ti.wrapModeU = v);
        Set(ti.wrapModeV, TextureWrapMode.Clamp, v => ti.wrapModeV = v);
        Set(ti.filterMode, FilterMode.Bilinear, v => ti.filterMode = v);
        Set(ti.maxTextureSize, 2048, v => ti.maxTextureSize = v);
        foreach (var (platform, max, format) in new[] { ("Standalone", 2048, TextureImporterFormat.BC6H), ("Android", 1024, TextureImporterFormat.RGB9E5) })
        {
            TextureImporterPlatformSettings s = ti.GetPlatformTextureSettings(platform);
            if (s.overridden && s.maxTextureSize == max && s.format == format) continue;
            s.overridden = true;
            s.maxTextureSize = max;
            s.format = format;
            ti.SetPlatformTextureSettings(s);
            changed = true;
        }
        if (changed) ti.SaveAndReimport();
        report.Add("night sky " + path + ": 2D, U repeat / V clamp, BC6H 2048 (PC), RGB9E5 1024 (Android)");
    }

    // ------------------------------------------------------------------ generated textures

    /// <summary>Grey macro variation: 3 octaves of tileable value noise, mean 128, about +-0.12 (linear).</summary>
    private static void WriteMacroNoise(string path)
    {
        const int n = 512;
        float[] f = Fbm(n, 4, 3, 0.5f, 11);
        Normalise(f, out float mean, out float amplitude);
        var px = new Color32[n * n];
        for (int i = 0; i < px.Length; i++)
        {
            float v = 0.5f + (f[i] - mean) / amplitude * 0.12f;
            byte b = (byte)Mathf.Clamp(Mathf.RoundToInt(v * 255f), 0, 255);
            px[i] = new Color32(b, b, b, 255);
        }
        WritePng(path, n, px, false);
    }

    /// <summary>
    /// White paint with worn-off chips: alpha below 0.5 on 3 % of the texels, soft around them; the smallest chips
    /// about 2 cm, the largest about 10 cm over the 3 m tile (sparse chips, not an even speckle over every stripe).
    /// </summary>
    private static void WritePaintWear(string path)
    {
        const int n = 512;
        float[] f = Fbm(n, 30, 4, 0.6f, 23);
        var sorted = (float[])f.Clone();
        Array.Sort(sorted);
        float threshold = sorted[(int)(sorted.Length * 0.03f)];
        float spread = sorted[(int)(sorted.Length * 0.95f)] - sorted[(int)(sorted.Length * 0.05f)];
        var px = new Color32[n * n];
        for (int i = 0; i < px.Length; i++)
        {
            float a = Mathf.Clamp01(0.5f + (f[i] - threshold) / spread * 3f);
            px[i] = new Color32(255, 255, 255, (byte)Mathf.Clamp(Mathf.RoundToInt(a * 255f), 0, 255));
        }
        WritePng(path, n, px, true);
    }

    /// <summary>Writes the PNG only when its bytes differ from the file's (the generators are seeded: idempotent).</summary>
    private static void WritePng(string path, int n, Color32[] px, bool alpha)
    {
        var t = new Texture2D(n, n, alpha ? TextureFormat.RGBA32 : TextureFormat.RGB24, false, true);
        t.SetPixels32(px);
        t.Apply(false);
        byte[] png = t.EncodeToPNG();
        UnityEngine.Object.DestroyImmediate(t);
        if (File.Exists(path) && System.Linq.Enumerable.SequenceEqual(File.ReadAllBytes(path), png))
        {
            report.Add("unchanged " + path);
            return;
        }
        File.WriteAllBytes(path, png);
        report.Add("generated " + path);
    }

    /// <summary>Tileable fbm of value noise on an n x n grid: base period <paramref name="cells"/> cells.</summary>
    private static float[] Fbm(int n, int cells, int octaves, float gain, int seed)
    {
        var result = new float[n * n];
        var random = new System.Random(seed);
        float amplitude = 1f;
        for (int o = 0; o < octaves; o++, cells *= 2, amplitude *= gain)
        {
            var lattice = new float[cells * cells];
            for (int i = 0; i < lattice.Length; i++) lattice[i] = (float)random.NextDouble();
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float gx = (x + 0.5f) * cells / n, gy = (y + 0.5f) * cells / n;
                    int x0 = Mathf.FloorToInt(gx), y0 = Mathf.FloorToInt(gy);
                    float tx = Smooth(gx - x0), ty = Smooth(gy - y0);
                    float a = lattice[Wrap(y0, cells) * cells + Wrap(x0, cells)], b = lattice[Wrap(y0, cells) * cells + Wrap(x0 + 1, cells)];
                    float c = lattice[Wrap(y0 + 1, cells) * cells + Wrap(x0, cells)], d = lattice[Wrap(y0 + 1, cells) * cells + Wrap(x0 + 1, cells)];
                    result[y * n + x] += amplitude * Mathf.Lerp(Mathf.Lerp(a, b, tx), Mathf.Lerp(c, d, tx), ty);
                }
        }
        return result;
    }

    private static float Smooth(float t) => t * t * (3f - 2f * t);
    private static int Wrap(int i, int n) => ((i % n) + n) % n;

    private static void Normalise(float[] f, out float mean, out float amplitude)
    {
        double sum = 0;
        foreach (float v in f) sum += v;
        mean = (float)(sum / f.Length);
        float max = 0f;
        foreach (float v in f) max = Mathf.Max(max, Mathf.Abs(v - mean));
        amplitude = Mathf.Max(max, 1e-4f);
    }

    // ------------------------------------------------------------------ helpers

    private static void EnsureFolder(string folder)
    {
        if (AssetDatabase.IsValidFolder(folder)) return;
        string parent = Path.GetDirectoryName(folder).Replace('\\', '/');
        EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, Path.GetFileName(folder));
    }

    private static void Fail(string message)
    {
        errors++;
        Debug.LogError(LogPrefix + message);
    }
}
#endif
