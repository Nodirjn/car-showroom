#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using AurelleRealism;
using UnityEditor;
using UnityEditor.Rendering;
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
/// - Weathering (TestDriveWeathering.hlsl) per material through two reused CBUFFER fields: _ClearCoatMask = weathering
///   amount, _ClearCoatSmoothness = how wettable (facades 1/0, trims 0.6/0, plinth 0.5/0.2, asphalt 0.3/1, sidewalks
///   0.4/0.6, curbs 0.5/0.6, markings 0/0.8, grass 0/0).
/// - The facade palette: the scene's four finishes (graphite now concrete_wall_003 at 2.5 m, the blue ceramic toned
///   down), cream and white plaster, dark brick, and painted, yellow and red plaster (each with a _B and _C variant:
///   value x0.9 / x1.08, hue -3 % / +3 %) and old brick (brick_wall_003); the mean saturation is logged.
/// - Road details (TestDriveSurfaceFx): RoadDetails.mat ('Aurelle/Kit Lit', transparent, wets with the road) on the
///   RoadDetails atlas, and ContactShade.mat ('Aurelle/Test Drive Contact Shade'); LeakMask.png imported to repeat.
/// - Compiles the surface shaders for Metal, Vulkan and GLES3 (<see cref="CheckShaders"/> does only that).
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
    public const string KitShaderName = "Aurelle/Kit Lit";
    public const string ContactShaderName = "Aurelle/Test Drive Contact Shade";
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
        Shader kit = Shader.Find(KitShaderName);
        Shader contact = Shader.Find(ContactShaderName);
        if (kit == null) Fail("shader '" + KitShaderName + "' not found (Assets/Resources/TestDriveKitLit.shader)");
        if (contact == null) Fail("shader '" + ContactShaderName + "' not found (Assets/Resources/TestDriveContactShade.shader)");
        CompileSurfaceShaders();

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
        // The streak mask (from ambientCG Leaking016A): linear, wrap repeat, sampled per wall by TestDriveWeathering.
        InteriorAssets.ConfigureTexture(OutFolder + "/LeakMask.png", InteriorTexKind.Mask, 512, 512);
        Load(OutFolder + "/LeakMask.png");

        Pbr sandstone = PolyHavenSet("sandstone_blocks_08");
        Pbr redBrick = PolyHavenSet("red_bricks_04");
        Pbr tiles = PolyHavenSet("rectangular_facade_tiles");
        Pbr beige = PolyHavenSet("beige_wall_001");
        Pbr brickWall = PolyHavenSet("brick_wall_001", "brick_wall_001_diffuse_2k.jpg");
        Pbr worn = PolyHavenSet("concrete_floor_worn_001");
        Pbr pavement = PolyHavenSet("concrete_pavement");
        Pbr granite = PolyHavenSet("granite_tile");
        Pbr concreteWall = PolyHavenSet("concrete_wall_003");
        Pbr paintedPlaster = PolyHavenSet("painted_plaster_wall");
        Pbr yellowPlaster = PolyHavenSet("yellow_plaster");
        Pbr redPlaster = PolyHavenSet("red_plaster_weathered");
        Pbr oldBrick = PolyHavenSet("brick_wall_003", "brick_wall_003_diffuse_2k.jpg");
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
        // Weathering per kind: (amount, wettable), see TestDriveWeathering.hlsl.
        Vector2 facade = new Vector2(1f, 0f), trim = new Vector2(0.6f, 0f), plinth = new Vector2(0.5f, 0.2f);
        Vector2 road = new Vector2(0.3f, 1f), sidewalk = new Vector2(0.4f, 0.6f), curb = new Vector2(0.5f, 0.6f);
        Vector2 markings = new Vector2(0f, 0.8f), lawn = Vector2.zero;
        palette.Clear();
        WorldBox(Existing("Facade_Light_Limestone"), world, sandstone, Albedo(sandstone, 0.40f, 0.36f, 0.29f), 3.0f, weather: facade);
        WorldBox(Existing("Facade_Warm_Brick"), world, redBrick, Albedo(redBrick, 0.17f, 0.075f, 0.04f), 2.5f, weather: facade);
        // Graphite: a board-marked concrete wall at 2.5 m (concrete_panels at 8 m read as corrugated metal).
        WorldBox(Existing("Facade_Graphite"), world, concreteWall, Albedo(concreteWall, 0.16f, 0.16f, 0.17f), 2.5f, weather: facade);
        // Blue ceramic toned down to a grey-blue (it was the most saturated surface in frame).
        WorldBox(Existing("Facade_Blue_Ceramic"), world, tiles, Albedo(tiles, 0.17f, 0.19f, 0.22f), 2.0f, weather: facade);
        // Aged asphalt (0.07): dark enough to read as tarmac by day, light enough to show the lanterns' light at night.
        foreach (string name in new[] { "Asphalt", "Asphalt_Vertical" })
            WorldBox(Existing(name), world, asphalt, Albedo(asphalt, 0.07f, 0.07f, 0.072f), 3.0f, bump: 0.8f, detail: macro, detailScale: 0.075f, weather: road);
        // Cycle tracks: pigmented asphalt (the road's grain and normal), a muted green.
        WorldBox(Existing("Bicycle_Lane_Green"), world, asphalt, Albedo(asphalt, 0.07f, 0.10f, 0.08f), 3.0f, bump: 0.8f, detail: macro, detailScale: 0.075f, weather: road);
        int sidewalks = 0;
        foreach (string path in Directory.GetFiles(Exterior, "Sidewalk_Concrete*.mat"))
        {
            WorldBox(Existing(Path.GetFileNameWithoutExtension(path)), world, pavement, Albedo(pavement, 0.25f, 0.24f, 0.22f), 1.8f, weather: sidewalk);
            sidewalks++;
        }
        if (sidewalks == 0) Fail("no Sidewalk_Concrete*.mat in " + Exterior);
        // Grass004's roughness map is unusually low (0.26 on average); a lawn reads matte, so smoothness is scaled.
        foreach (string name in new[] { "Urban_Grassland", "Distant_Hill_Vegetation" })
            WorldBox(Existing(name), world, grass, Albedo(grass, 0.06f, 0.095f, 0.028f), 1.4f, smoothness: 0.3f, detail: macro, detailScale: 0.05f, weather: lawn);
        // Road paint: worn-off alpha (cut-out with alpha to coverage under MSAA), the asphalt's normal through it,
        // and a depth offset so it wins against the road it lies on.
        Material marking = Existing("Road_Marking_Ivory");
        if (marking != null)
        {
            var paint = new Pbr { baseMap = wear, normal = asphalt.normal, mask = null };
            // A 3 m wear tile: its chips do not line up with the 0.95 m stripe pitch or repeat every metre.
            // Painted stripes: rotated and offset wear per 1.9 m cell in the shader (no stripe repeats its neighbour's).
            WorldBox(marking, world, paint, new Color(0.86f, 0.85f, 0.80f), 3.0f, bump: 0.5f, smoothness: 0.35f, alphaClip: true, zOffset: -1f, weather: markings);
        }

        // New city materials, loaded by name at run time.
        WorldBox(Created("Facade_Plaster_Cream", world), world, beige, Albedo(beige, 0.52f, 0.46f, 0.36f), 3.0f, weather: facade);
        WorldBox(Created("Facade_Plaster_White", world), world, beige, Albedo(beige, 0.62f, 0.60f, 0.55f), 3.0f, weather: facade);
        WorldBox(Created("Facade_Brick_Dark", world), world, brickWall, Albedo(brickWall, 0.11f, 0.068f, 0.05f), 3.0f, weather: facade);
        // Plasters in three tones each (base, _B darker and hue -3 %, _C lighter and hue +3 %) and old brick.
        PlasterSet("Facade_Painted_Plaster", world, paintedPlaster, new Color(0.50f, 0.47f, 0.42f), 2.0f, facade);
        PlasterSet("Facade_Yellow_Plaster", world, yellowPlaster, new Color(0.44f, 0.37f, 0.24f), 2.0f, facade);
        PlasterSet("Facade_Red_Plaster", world, redPlaster, new Color(0.30f, 0.17f, 0.12f), 2.0f, facade);
        WorldBox(Created("Facade_Brick_Old", world), world, oldBrick, Albedo(oldBrick, 0.15f, 0.085f, 0.06f), 4.0f, weather: facade);
        WorldBox(Created("Trim_Stone", world), world, worn, Albedo(worn, 0.34f, 0.33f, 0.31f), 3.0f, smoothness: 0.25f, weather: trim);
        // The interior set's granite is polished (smoothness 0.77); a plinth outdoors is honed.
        WorldBox(Created("Plinth_Granite", world), world, granite, Albedo(granite, 0.085f, 0.085f, 0.09f), 2.3f, smoothness: 0.6f, weather: plinth);
        WorldBox(Created("Curb_Concrete", world), world, worn, Albedo(worn, 0.27f, 0.265f, 0.25f), 3.0f, weather: curb);
        if (kit != null) RoadDetails(kit);
        if (contact != null) ContactShade(contact);
        PaletteReport();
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
        Texture2D detail = null, float detailScale = 1f, bool alphaClip = false, float zOffset = 0f, Vector2 weather = default)
    {
        if (m == null) return;
        if (set.baseMap == null) Fail(m.name + ": no base map");
        float st = 1f / metres;
        Setup(m, world, set, tint, new Vector2(st, st), bump, smoothness, 0f, detail, detailScale, alphaClip, zOffset);
        Weather(m, weather);
        Save(m);
        if (m.name.StartsWith("Facade_", StringComparison.Ordinal) && set.baseMap != null) palette.Add((m.name, MeanLinear(set.baseMap) * LinearTint(tint)));
        report.Add(m.name + ": " + WorldShaderName + ", " + (set.baseMap != null ? set.baseMap.name : "-") + " at " + metres.ToString("0.###") + " m"
                   + (detail != null ? ", macro detail every " + (metres / detailScale).ToString("0") + " m" : "") + (alphaClip ? ", cut-out" : ""));
    }

    private static void Setup(Material m, Shader shader, Pbr set, Color tint, Vector2 scale, float bump, float smoothness, float metallic,
        Texture2D detail, float detailScale, bool alphaClip, float zOffset, bool transparent = false)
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
        m.SetFloat("_Surface", transparent ? 1f : 0f);
        m.SetFloat("_Blend", 0f);
        if (m.HasProperty("_BlendModePreserveSpecular")) m.SetFloat("_BlendModePreserveSpecular", 0f);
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

    /// <summary>Weathering amount and wettability (TestDriveWeathering.hlsl) in the two reused CBUFFER fields.</summary>
    private static void Weather(Material m, Vector2 weather)
    {
        if (m.HasProperty("_ClearCoatMask")) m.SetFloat("_ClearCoatMask", weather.x);
        if (m.HasProperty("_ClearCoatSmoothness")) m.SetFloat("_ClearCoatSmoothness", weather.y);
    }

    /// <summary>A plaster in three tones: the base, _B (value x0.9, hue -3 %) and _C (value x1.08, hue +3 %).</summary>
    private static void PlasterSet(string name, Shader world, Pbr set, Color target, float metres, Vector2 weather)
    {
        WorldBox(Created(name, world), world, set, Albedo(set, target.r, target.g, target.b), metres, weather: weather);
        foreach (var (suffix, value, hue) in new[] { ("_B", 0.9f, -0.03f), ("_C", 1.08f, 0.03f) })
        {
            Color.RGBToHSV(target, out float h, out float s, out float v);
            Color c = Color.HSVToRGB(Mathf.Repeat(h + hue, 1f), s, v * value);
            WorldBox(Created(name + suffix, world), world, set, Albedo(set, c.r, c.g, c.b), metres, weather: weather);
        }
    }

    private static readonly List<(string name, Color albedo)> palette = new List<(string, Color)>();

    private static Color LinearTint(Color gammaTint) => new Color(Mathf.GammaToLinearSpace(gammaTint.r), Mathf.GammaToLinearSpace(gammaTint.g), Mathf.GammaToLinearSpace(gammaTint.b), 1f);

    /// <summary>Logs each facade finish's mean albedo and its saturation ((max - min) / max of the sRGB colour) and the mean.</summary>
    private static void PaletteReport()
    {
        float sum = 0f;
        foreach (var (name, albedo) in palette)
        {
            Color g = albedo.gamma;
            float max = Mathf.Max(g.r, Mathf.Max(g.g, g.b)), min = Mathf.Min(g.r, Mathf.Min(g.g, g.b));
            float sat = max > 1e-4f ? (max - min) / max : 0f;
            sum += sat;
            report.Add("palette " + name + ": mean albedo " + Rgb(albedo) + " (linear), saturation " + sat.ToString("0.00"));
        }
        if (palette.Count > 0) report.Add("palette: " + palette.Count + " facade finishes, mean saturation " + (sum / palette.Count).ToString("0.000"));
    }

    /// <summary>
    /// The road detail decals (TestDriveSurfaceFx): the RoadDetails atlas on 'Aurelle/Kit Lit', alpha blended (specular
    /// not preserved, so the transparent rim of each element shows nothing), received shadows, a depth offset, and the
    /// road's weathering and wetness so the decals darken and shine with the asphalt at night.
    /// </summary>
    private static void RoadDetails(Shader kit)
    {
        const string folder = "Assets/Resources/TestDrive/RoadDetails";
        ConfigureImporter(folder + "/RoadDetails_Albedo.png", true, true, false, 2048, 1024);
        ConfigureImporter(folder + "/RoadDetails_Normal.png", false, false, true, 2048, 1024);
        ConfigureImporter(folder + "/RoadDetails_Mask.png", false, true, false, 1024, 512);
        var set = new Pbr
        {
            baseMap = Load(folder + "/RoadDetails_Albedo.png"),
            normal = Load(folder + "/RoadDetails_Normal.png"),
            mask = Load(folder + "/RoadDetails_Mask.png"),
        };
        string path = folder + "/RoadDetails.mat";
        Material m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m == null)
        {
            m = new Material(kit) { name = "RoadDetails" };
            AssetDatabase.CreateAsset(m, path);
            m = AssetDatabase.LoadAssetAtPath<Material>(path);
        }
        Setup(m, kit, set, Color.white, Vector2.one, 1f, 1f, 0f, null, 1f, false, -1f, transparent: true);
        Weather(m, new Vector2(0.3f, 1f));
        Save(m);
        report.Add(m.name + ": " + KitShaderName + ", transparent, atlas " + (set.baseMap != null ? set.baseMap.name : "-") + ", depth offset -1, wettable 1");
    }

    /// <summary>The contact shade (TestDriveSurfaceFx): a multiply decal, cool dark tint.</summary>
    private static void ContactShade(Shader contact)
    {
        Material m = Created("ContactShade", contact);
        if (m == null) return;
        if (m.shader != contact) m.shader = contact;
        m.SetColor("_Tint", new Color(0.30f, 0.31f, 0.34f, 1f));
        m.SetFloat("_Strength", 1f);
        m.enableInstancing = true;
        Save(m);
        report.Add(m.name + ": " + ContactShaderName);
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

    /// <summary>Texture import for the decal atlas: like InteriorAssets.ConfigureTexture, but the albedo keeps its alpha.</summary>
    private static void ConfigureImporter(string path, bool srgb, bool alpha, bool normal, int pcMax, int androidMax)
    {
        var ti = AssetImporter.GetAtPath(path) as TextureImporter;
        if (ti == null)
        {
            Fail("missing texture " + path);
            return;
        }
        bool changed = false;
        void Set<T>(T current, T wanted, Action<T> apply)
        {
            if (EqualityComparer<T>.Default.Equals(current, wanted)) return;
            apply(wanted);
            changed = true;
        }
        Set(ti.textureType, normal ? TextureImporterType.NormalMap : TextureImporterType.Default, v => ti.textureType = v);
        Set(ti.sRGBTexture, srgb, v => ti.sRGBTexture = v);
        Set(ti.alphaSource, alpha ? TextureImporterAlphaSource.FromInput : TextureImporterAlphaSource.None, v => ti.alphaSource = v);
        Set(ti.alphaIsTransparency, false, v => ti.alphaIsTransparency = v);
        Set(ti.mipmapEnabled, true, v => ti.mipmapEnabled = v);
        Set(ti.wrapMode, TextureWrapMode.Clamp, v => ti.wrapMode = v);
        Set(ti.filterMode, FilterMode.Trilinear, v => ti.filterMode = v);
        Set(ti.anisoLevel, 4, v => ti.anisoLevel = v);
        Set(ti.maxTextureSize, pcMax, v => ti.maxTextureSize = v);
        Set(ti.textureCompression, TextureImporterCompression.CompressedHQ, v => ti.textureCompression = v);
        foreach (var (platform, max, quality) in new[] { ("Standalone", pcMax, TextureImporterCompression.CompressedHQ), ("Android", androidMax, TextureImporterCompression.Compressed) })
        {
            TextureImporterPlatformSettings s = ti.GetPlatformTextureSettings(platform);
            if (s.overridden && s.maxTextureSize == max && s.format == TextureImporterFormat.Automatic && s.textureCompression == quality) continue;
            s.overridden = true;
            s.maxTextureSize = max;
            s.format = TextureImporterFormat.Automatic;
            s.textureCompression = quality;
            ti.SetPlatformTextureSettings(s);
            changed = true;
        }
        if (changed) ti.SaveAndReimport();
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

    // ------------------------------------------------------------------ shader checks

    /// <summary>The city's surface shaders, compiled for both targets by <see cref="CheckShaders"/> and <see cref="Run"/>.</summary>
    private static readonly string[] SurfaceShaders =
    {
        WorldShaderName, KitShaderName, ContactShaderName, "Aurelle/Test Drive Window", "Hidden/Aurelle/Test Drive Shop Window", "Hidden/Aurelle/Test Drive Water",
    };

    /// <summary>Batch entry point: compiles every pass of the surface shaders for Metal (macOS) and Vulkan and GLES3
    /// (Android, Quest) in the variants the city uses; exits 0 when all compile. Read-only.</summary>
    public static void CheckShaders()
    {
        int code = 1;
        try
        {
            errors = 0;
            CompileSurfaceShaders();
            code = errors == 0 ? 0 : 1;
        }
        catch (Exception e) { Debug.LogException(e); code = 1; }
        Debug.Log(LogPrefix + "shader check exit " + code);
        EditorApplication.Exit(code);
    }

    private static void CompileSurfaceShaders()
    {
        string[][] sets =
        {
            new string[0],
            new[] { "_NORMALMAP", "_OCCLUSIONMAP", "_METALLICSPECGLOSSMAP", "_DETAIL_MULX2", "_MAIN_LIGHT_SHADOWS_CASCADE", "_ADDITIONAL_LIGHTS", "_SHADOWS_SOFT", "FOG_EXP2" },
            new[] { "_ALPHATEST_ON", "_NORMALMAP", "_MAIN_LIGHT_SHADOWS", "STEREO_MULTIVIEW_ON", "INSTANCING_ON" },
            new[] { "_SURFACE_TYPE_TRANSPARENT", "_NORMALMAP", "_OCCLUSIONMAP", "_METALLICSPECGLOSSMAP", "STEREO_INSTANCING_ON", "INSTANCING_ON", "FOG_LINEAR" },
            new[] { "_WINDOW_SIMPLE", "STEREO_MULTIVIEW_ON", "INSTANCING_ON", "FOG_EXP2" },
        };
        var targets = new[]
        {
            (ShaderCompilerPlatform.Metal, BuildTarget.StandaloneOSX),
            (ShaderCompilerPlatform.Vulkan, BuildTarget.Android),
            (ShaderCompilerPlatform.GLES3x, BuildTarget.Android),
        };
        foreach (string name in SurfaceShaders)
        {
            Shader shader = Shader.Find(name);
            if (shader == null) { Fail("shader '" + name + "' not found"); continue; }
            foreach (ShaderMessage message in ShaderUtil.GetShaderMessages(shader))
                if (message.severity == ShaderCompilerMessageSeverity.Error)
                    Fail("shader '" + name + "': " + message.message + " (" + message.platform + ", line " + message.line + ")");
            ShaderData data = ShaderUtil.GetShaderData(shader);
            ShaderData.Subshader sub = data.GetSubshader(0);
            int compiled = 0, failed = 0;
            for (int p = 0; p < sub.PassCount; p++)
            {
                ShaderData.Pass pass = sub.GetPass(p);
                foreach (var (platform, target) in targets)
                    foreach (string[] keywords in sets)
                        foreach (ShaderType stage in new[] { ShaderType.Vertex, ShaderType.Fragment })
                        {
                            ShaderData.VariantCompileInfo info = pass.CompileVariant(stage, keywords, platform, target);
                            if (info.Success) { compiled++; continue; }
                            failed++;
                            string first = info.Messages != null && info.Messages.Length > 0 ? info.Messages[0].message + " (line " + info.Messages[0].line + ")" : "?";
                            if (failed <= 3) Fail("shader '" + name + "' pass " + pass.Name + " " + stage + " " + platform + " [" + string.Join(" ", keywords) + "]: " + first);
                        }
            }
            string line = "shader '" + name + "': " + compiled + " stage variants compiled for Metal, Vulkan and GLES3, " + failed + " failed"
                          + ", SRP Batcher " + SrpBatcherStatus(shader);
            report.Add(line);
            Debug.Log(LogPrefix + line);
        }
    }

    /// <summary>The editor's own SRP Batcher verdict for the shader's first subshader (an internal ShaderUtil call,
    /// read by reflection; 'unknown' when this editor does not have it).</summary>
    private static string SrpBatcherStatus(Shader shader)
    {
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
        System.Reflection.MethodInfo code = typeof(ShaderUtil).GetMethod("GetSRPBatcherCompatibilityCode", flags);
        if (code == null) return "unknown";
        int result = (int)code.Invoke(null, new object[] { shader, 0 });
        if (result == 0) return "compatible";
        System.Reflection.MethodInfo reason = typeof(ShaderUtil).GetMethod("GetSRPBatcherCompatibilityIssueReason", flags);
        string why = reason != null ? reason.Invoke(null, new object[] { shader, 0, result }) as string : null;
        // Batch mode often has not rendered with the pipeline yet: the editor then has no verdict.
        if (why != null && why.StartsWith("Not initialized", StringComparison.Ordinal)) return "not evaluated (no SRP frame rendered yet)";
        return "not compatible (" + (why ?? result.ToString()) + ")";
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
