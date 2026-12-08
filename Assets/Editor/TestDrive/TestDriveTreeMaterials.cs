using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

/// <summary>
/// The street trees' materials, in Assets/Resources/TestDrive/Trees (loaded by <see cref="TestDriveTrees"/>):
/// - Leaves.mat: URP Lit, alpha clip at 0.5 with alpha to coverage, both sides, queue 2450, smoothness 0.05 (the models'
///   own leaves are fully rough; at 0.15 the crown-shaped normals put a grey sky sheen on the crown's edges). The trees
///   make one copy per model leaf material at run time, with that model's leaf texture.
/// - Bark_Platanus.mat: URP Lit with Poly Haven bark_platanus (CC0, Assets/ThirdParty/PolyHaven/bark_platanus): colour
///   and normal 2k, packed mask 1k (metallic, occlusion, smoothness), all three at most 1k on Android. Tiled for the
///   ez-tree branch UVs (u once round a branch, 10 v units to the texture's own 0.1 repeat): about 1.5 m of bark per
///   repeat on a trunk.
/// Also sets the textures' import settings (normal map, linear mask). Idempotent.
/// Menu: Aurelle > Realism > Test Drive Tree Materials. Batch: -executeMethod TestDriveTreeMaterials.Run (exits 0 or 1).
/// </summary>
public static class TestDriveTreeMaterials
{
    private const string TextureFolder = "Assets/ThirdParty/PolyHaven/bark_platanus";
    private const string MaterialFolder = "Assets/Resources/TestDrive/Trees";
    private const string Diffuse = TextureFolder + "/bark_platanus_diff_2k.jpg";
    private const string Normal = TextureFolder + "/bark_platanus_nor_gl_2k.jpg";
    private const string Mask = TextureFolder + "/bark_platanus_mask_1k.png";
    public static readonly Vector2 BarkTiling = new Vector2(1f, 0.2f);
    public const float LeafSmoothness = 0.05f;
    /// <summary>(hue shift, value scale) of Leaves_A, B and C.</summary>
    public static readonly Vector2[] LeafVariants = { new Vector2(-0.04f, 0.92f), new Vector2(0f, 1f), new Vector2(0.05f, 1.06f) };

    /// <summary>The colour that turns a typical leaf green into the variant's green when multiplied.</summary>
    public static Color LeafVariantTint(int i)
    {
        var green = new Color(0.3f, 0.42f, 0.16f);
        Color.RGBToHSV(green, out float h, out float s, out float v);
        Color shifted = Color.HSVToRGB(Mathf.Repeat(h + LeafVariants[i].x, 1f), s, Mathf.Clamp01(v * LeafVariants[i].y));
        return new Color(shifted.r / green.r, shifted.g / green.g, shifted.b / green.b, 1f);
    }

    [MenuItem("Aurelle/Realism/Test Drive Tree Materials")]
    private static void FromMenu()
    {
        try { Build(); }
        catch (Exception exception) { Debug.LogException(exception); }
    }

    /// <summary>Batch entry point.</summary>
    public static void Run()
    {
        int code = 0;
        try { Build(); }
        catch (Exception exception)
        {
            Debug.LogException(exception);
            code = 1;
        }
        if (Application.isBatchMode) EditorApplication.Exit(code);
    }

    public static void Build()
    {
        Configure(Diffuse, false, true, 2048);
        Configure(Normal, true, false, 2048);
        Configure(Mask, false, false, 1024);
        var diffuse = AssetDatabase.LoadAssetAtPath<Texture2D>(Diffuse);
        var normal = AssetDatabase.LoadAssetAtPath<Texture2D>(Normal);
        var mask = AssetDatabase.LoadAssetAtPath<Texture2D>(Mask);
        if (diffuse == null || normal == null || mask == null) throw new InvalidOperationException("bark_platanus textures missing in " + TextureFolder);
        Shader lit = Shader.Find("Universal Render Pipeline/Lit");
        if (lit == null) throw new InvalidOperationException("Universal Render Pipeline/Lit not found");
        Directory.CreateDirectory(MaterialFolder);

        Material leaves = LoadOrCreate(MaterialFolder + "/Leaves.mat", lit);
        leaves.shader = lit;
        leaves.SetFloat("_WorkflowMode", 1f);
        leaves.SetFloat("_Surface", 0f);
        leaves.SetFloat("_AlphaClip", 1f);
        leaves.SetFloat("_Cutoff", 0.5f);
        leaves.SetFloat("_AlphaToMask", 1f);
        leaves.SetFloat("_Cull", (float)CullMode.Off);
        leaves.SetFloat("_Metallic", 0f);
        leaves.SetFloat("_Smoothness", LeafSmoothness);
        leaves.SetFloat("_SpecularHighlights", 1f);
        leaves.SetFloat("_EnvironmentReflections", 1f);
        leaves.SetFloat("_ReceiveShadows", 1f);
        leaves.SetColor("_BaseColor", Color.white);
        leaves.EnableKeyword("_ALPHATEST_ON");
        leaves.SetOverrideTag("RenderType", "TransparentCutout");
        leaves.doubleSidedGI = true;
        leaves.renderQueue = 2450;
        EditorUtility.SetDirty(leaves);

        // Three leaf tints for the street trees' variety (TestDriveTrees.Vary): hue -4 %, 0 and +5 %, value x0.92, 1.0
        // and 1.06 of a typical leaf green, stored as the multiplier in _BaseColor (the trees multiply their own tint by it).
        for (int i = 0; i < LeafVariants.Length; i++)
        {
            Material variant = LoadOrCreate(MaterialFolder + "/Leaves_" + (char)('A' + i) + ".mat", lit);
            variant.CopyPropertiesFromMaterial(leaves);
            variant.shader = lit;
            variant.renderQueue = leaves.renderQueue;
            variant.SetOverrideTag("RenderType", "TransparentCutout");
            variant.SetColor("_BaseColor", LeafVariantTint(i));
            EditorUtility.SetDirty(variant);
        }

        Material bark = LoadOrCreate(MaterialFolder + "/Bark_Platanus.mat", lit);
        bark.shader = lit;
        bark.SetFloat("_WorkflowMode", 1f);
        bark.SetFloat("_Surface", 0f);
        bark.SetFloat("_AlphaClip", 0f);
        bark.SetFloat("_Cull", (float)CullMode.Back);
        bark.SetColor("_BaseColor", Color.white);
        bark.SetTexture("_BaseMap", diffuse);
        bark.SetTextureScale("_BaseMap", BarkTiling);
        bark.SetTexture("_BumpMap", normal);
        bark.SetFloat("_BumpScale", 1f);
        bark.EnableKeyword("_NORMALMAP");
        bark.SetTexture("_MetallicGlossMap", mask);
        bark.EnableKeyword("_METALLICSPECGLOSSMAP");
        bark.SetFloat("_Metallic", 1f);
        bark.SetFloat("_Smoothness", 1f);
        bark.SetFloat("_GlossMapScale", 1f);
        bark.SetFloat("_SmoothnessTextureChannel", 0f);
        bark.SetTexture("_OcclusionMap", mask);
        bark.SetFloat("_OcclusionStrength", 1f);
        bark.EnableKeyword("_OCCLUSIONMAP");
        bark.DisableKeyword("_ALPHATEST_ON");
        bark.SetOverrideTag("RenderType", "Opaque");
        bark.renderQueue = -1;
        EditorUtility.SetDirty(bark);

        AssetDatabase.SaveAssets();
        Debug.Log("[Test Drive Tree Materials] " + AssetDatabase.GetAssetPath(leaves) + " and " + AssetDatabase.GetAssetPath(bark) + " written.");
    }

    private static Material LoadOrCreate(string path, Shader shader)
    {
        var m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m != null) return m;
        m = new Material(shader) { name = Path.GetFileNameWithoutExtension(path) };
        AssetDatabase.CreateAsset(m, path);
        return m;
    }

    private static void Configure(string path, bool normalMap, bool sRGB, int maxSize)
    {
        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
        var importer = AssetImporter.GetAtPath(path) as TextureImporter;
        if (importer == null) throw new InvalidOperationException("No texture importer for " + path);
        bool changed = false;
        TextureImporterType type = normalMap ? TextureImporterType.NormalMap : TextureImporterType.Default;
        if (importer.textureType != type) { importer.textureType = type; changed = true; }
        if (!normalMap && importer.sRGBTexture != sRGB) { importer.sRGBTexture = sRGB; changed = true; }
        if (importer.maxTextureSize != maxSize) { importer.maxTextureSize = maxSize; changed = true; }
        if (importer.mipmapEnabled != true) { importer.mipmapEnabled = true; changed = true; }
        if (importer.anisoLevel != 4) { importer.anisoLevel = 4; changed = true; }
        if (!normalMap && !sRGB && importer.alphaSource != TextureImporterAlphaSource.FromInput) { importer.alphaSource = TextureImporterAlphaSource.FromInput; changed = true; }
        TextureImporterPlatformSettings android = importer.GetPlatformTextureSettings("Android");
        if (!android.overridden || android.maxTextureSize != 1024)
        {
            android.overridden = true;
            android.maxTextureSize = 1024;
            android.format = TextureImporterFormat.ASTC_6x6;
            importer.SetPlatformTextureSettings(android);
            changed = true;
        }
        if (changed) importer.SaveAndReimport();
    }
}
