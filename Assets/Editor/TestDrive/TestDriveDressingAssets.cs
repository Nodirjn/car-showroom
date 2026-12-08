using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

/// <summary>
/// The street dressing's assets in Assets/Resources/TestDrive/Props (loaded by <see cref="TestDriveStreetDressing"/> and
/// <see cref="TestDriveSignalDressing"/>):
/// - Props_*.mat: URP Lit materials from ambientCG Metal009 (galvanised; tinted dark for the signal paint), Wood066
///   (utility poles, tinted dark brown), PaintedMetal009 (hydrants, yellow or tinted red), PaintedMetal006 (dumpsters,
///   green or tinted blue), the generated SignAtlas.png, the tree grate, glass, the ad lightbox and plain colours.
/// - Mesh_&lt;id&gt;.asset and Props_&lt;stem&gt;.mat for the Poly Haven models (utility_box_01/02, standing_chalkboard_01,
///   outdoor_table_chair_set_01, planter_box_01, trashbag): every node of the glTF merged into one readable mesh, one
///   submesh per glTF material, pivot at the bottom centre; the materials from the model's diff, nor_gl and packed mask.
/// Also sets the textures' import settings (normal maps, linear masks, 1k at most on Android). Idempotent.
/// Batch: -executeMethod TestDriveDressingAssets.Run (exits 0 or 1).
/// </summary>
public static class TestDriveDressingAssets
{
    public const string Folder = "Assets/Resources/TestDrive/Props";
    private const string PolyHaven = "Assets/ThirdParty/PolyHaven/";
    private const string AmbientCg = "Assets/ThirdParty/ambientCG/";

    /// <summary>Poly Haven models and their glTF material names (the submesh order of Mesh_&lt;id&gt;).</summary>
    public static readonly (string id, string[] stems)[] Models =
    {
        ("utility_box_01", new[] { "utility_box_01" }),
        ("utility_box_02", new[] { "utility_box_02" }),
        ("standing_chalkboard_01", new[] { "standing_chalkboard_01_frame", "standing_chalkboard_01_board" }),
        ("outdoor_table_chair_set_01", new[] { "outdoor_table_chair_set_01_chair", "outdoor_table_chair_set_01_table" }),
        ("planter_box_01", new[] { "planter_box_01" }),
        ("trashbag", new[] { "trashbag" }),
    };

    [MenuItem("Aurelle/Realism/Test Drive Dressing Assets")]
    private static void FromMenu()
    {
        try { Build(); }
        catch (Exception e) { Debug.LogException(e); }
    }

    public static void Run()
    {
        int code = 0;
        try { Build(); }
        catch (Exception e)
        {
            Debug.LogException(e);
            code = 1;
        }
        if (Application.isBatchMode) EditorApplication.Exit(code);
    }

    private sealed class Def
    {
        public string colour, normal, mask;
        public Color tint = Color.white;
        public float metallic, smoothness = 0.5f, normalScale = 1f;
        public bool useMaskMetal = true;
        public Vector2 tiling = Vector2.one;
        public bool transparent, alphaClip, doubleSided;
        public Color emission = Color.black;
        public string emissionMap;
        public float weathering = 0.15f;
    }

    public static void Build()
    {
        Directory.CreateDirectory(Folder);
        Shader lit = Shader.Find("Universal Render Pipeline/Lit");
        if (lit == null) throw new InvalidOperationException("URP Lit not found");

        string metal = AmbientCg + "Metal009/Metal009_1K_", wood = AmbientCg + "Wood066/Wood066_1K_";
        string pm9 = AmbientCg + "PaintedMetal009/PaintedMetal009_1K_", pm6 = AmbientCg + "PaintedMetal006/PaintedMetal006_1K_";
        foreach (string set in new[] { metal, wood, pm9, pm6 })
        {
            Texture(set + "Color.jpg", false, true, 1024, 1024);
            Texture(set + "NormalGL.jpg", true, false, 1024, 512);
            Texture(set + "Mask.png", false, false, 1024, 512);
        }
        Texture(Folder + "/SignAtlas.png", false, true, 2048, 2048);
        Texture(Folder + "/TreeGrate.png", false, true, 256, 256, true);
        Texture(Folder + "/ShadeBlob.png", false, false, 128, 128, true);

        // Opaque props use 'Aurelle/Kit Lit' (URP Lit plus weathering and the rain's wetness) when it is in the project.
        Shader kit = Shader.Find("Aurelle/Kit Lit");
        var made = new List<string>();
        void Make(string name, Def d) { Material(kit != null && !d.transparent ? kit : lit, name, d); made.Add(name); }
        // Metal textures are about 1.5 m across; the meshes' UVs are in metres.
        Vector2 perMetre = new Vector2(0.7f, 0.7f);
        Make("Props_SignalPaint", new Def { colour = metal + "Color.jpg", normal = metal + "NormalGL.jpg", tint = new Color(0.05f, 0.05f, 0.05f), metallic = 0f, smoothness = 0.35f, useMaskMetal = false, tiling = perMetre * 2f });
        Make("Props_ReflectiveYellow", new Def { tint = new Color(0.85f, 0.7f, 0.1f), smoothness = 0.6f, emission = new Color(0.85f, 0.7f, 0.1f) * 0.04f });
        Make("Props_Galvanised", new Def { colour = metal + "Color.jpg", normal = metal + "NormalGL.jpg", mask = metal + "Mask.png", tint = new Color(0.92f, 0.93f, 0.95f), tiling = perMetre * 2f });
        Make("Props_WoodPole", new Def { colour = wood + "Color.jpg", normal = wood + "NormalGL.jpg", mask = wood + "Mask.png", tint = new Color(0.42f, 0.3f, 0.22f), useMaskMetal = false, smoothness = 0.25f, tiling = new Vector2(1.5f, 0.35f) });
        Make("Props_HydrantYellow", new Def { colour = pm9 + "Color.jpg", normal = pm9 + "NormalGL.jpg", mask = pm9 + "Mask.png", tiling = perMetre * 3f });
        Make("Props_HydrantRed", new Def { colour = pm9 + "Color.jpg", normal = pm9 + "NormalGL.jpg", mask = pm9 + "Mask.png", tint = new Color(1f, 0.2f, 0.16f), tiling = perMetre * 3f });
        Make("Props_DumpsterGreen", new Def { colour = pm6 + "Color.jpg", normal = pm6 + "NormalGL.jpg", mask = pm6 + "Mask.png", tiling = perMetre });
        Make("Props_DumpsterBlue", new Def { colour = pm6 + "Color.jpg", normal = pm6 + "NormalGL.jpg", mask = pm6 + "Mask.png", tint = new Color(0.4f, 0.75f, 1.9f), tiling = perMetre });
        Make("Props_Signs", new Def { colour = Folder + "/SignAtlas.png", smoothness = 0.4f, emission = new Color(0.06f, 0.06f, 0.06f), emissionMap = Folder + "/SignAtlas.png" });
        Make("Props_Glass", new Def { tint = new Color(0.75f, 0.85f, 0.9f, 0.18f), smoothness = 0.95f, transparent = true, doubleSided = true });
        Make("Props_Lightbox", new Def { colour = "Assets/Resources/TestDrive/Shops/shop_clothing.jpg", smoothness = 0.8f, emission = new Color(0.75f, 0.75f, 0.72f), emissionMap = "Assets/Resources/TestDrive/Shops/shop_clothing.jpg" });
        Make("Props_BlackPlastic", new Def { tint = new Color(0.035f, 0.035f, 0.04f), smoothness = 0.3f });
        Make("Props_Concrete", new Def { tint = new Color(0.62f, 0.61f, 0.58f), smoothness = 0.15f });
        Make("Props_TreeGrate", new Def { colour = Folder + "/TreeGrate.png", metallic = 0.6f, smoothness = 0.35f, alphaClip = true });

        Make("Props_HedgeCore", new Def { tint = new Color(0.12f, 0.19f, 0.07f), smoothness = 0.08f });
        ShadeMaterial();

        // Poly Haven models.
        foreach (var model in Models)
        {
            string dir = PolyHaven + model.id + "/";
            foreach (string stem in model.stems)
            {
                Texture(dir + stem + "_diff_1k.jpg", false, true, 1024, 512);
                Texture(dir + stem + "_nor_gl_1k.jpg", true, false, 1024, 512);
                Texture(dir + stem + "_mask_1k.png", false, false, 1024, 512);
                Make("Props_" + stem, new Def { colour = dir + stem + "_diff_1k.jpg", normal = dir + stem + "_nor_gl_1k.jpg", mask = dir + stem + "_mask_1k.png", doubleSided = model.id == "trashbag" });
            }
            ModelMesh(dir + model.id + ".gltf", model.id, model.stems);
        }
        // The three leaf tints (Leaves_A, B, C) for the street trees.
        TestDriveTreeMaterials.Build();
        AssetDatabase.SaveAssets();
        Debug.Log("[Test Drive Dressing Assets] " + made.Count + " materials and " + Models.Length + " model meshes in " + Folder + ".");
    }

    private static void Material(Shader lit, string name, Def d)
    {
        string path = Folder + "/" + name + ".mat";
        var m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m == null)
        {
            m = new Material(lit) { name = name };
            AssetDatabase.CreateAsset(m, path);
        }
        m.shader = lit;
        m.SetFloat("_WorkflowMode", 1f);
        Texture2D colour = d.colour != null ? Load(d.colour) : null, normal = d.normal != null ? Load(d.normal) : null, mask = d.mask != null ? Load(d.mask) : null;
        m.SetColor("_BaseColor", d.tint);
        m.SetTexture("_BaseMap", colour);
        m.SetTextureScale("_BaseMap", d.tiling);
        m.SetTexture("_BumpMap", normal);
        m.SetFloat("_BumpScale", d.normalScale);
        if (normal != null) m.EnableKeyword("_NORMALMAP"); else m.DisableKeyword("_NORMALMAP");
        if (mask != null && d.useMaskMetal)
        {
            m.SetTexture("_MetallicGlossMap", mask);
            m.EnableKeyword("_METALLICSPECGLOSSMAP");
            m.SetFloat("_Metallic", 1f);
            m.SetFloat("_Smoothness", 1f);
        }
        else
        {
            m.SetTexture("_MetallicGlossMap", null);
            m.DisableKeyword("_METALLICSPECGLOSSMAP");
            m.SetFloat("_Metallic", d.metallic);
            m.SetFloat("_Smoothness", d.smoothness);
        }
        m.SetFloat("_GlossMapScale", 1f);
        m.SetFloat("_SmoothnessTextureChannel", 0f);
        if (mask != null)
        {
            m.SetTexture("_OcclusionMap", mask);
            m.SetFloat("_OcclusionStrength", 1f);
            m.EnableKeyword("_OCCLUSIONMAP");
        }
        else
        {
            m.SetTexture("_OcclusionMap", null);
            m.DisableKeyword("_OCCLUSIONMAP");
        }
        bool emissive = d.emission.maxColorComponent > 0f;
        m.SetColor("_EmissionColor", d.emission);
        m.SetTexture("_EmissionMap", d.emissionMap != null ? Load(d.emissionMap) : null);
        if (emissive) m.EnableKeyword("_EMISSION"); else m.DisableKeyword("_EMISSION");
        m.globalIlluminationFlags = emissive ? MaterialGlobalIlluminationFlags.RealtimeEmissive : MaterialGlobalIlluminationFlags.EmissiveIsBlack;
        m.SetFloat("_Cull", d.doubleSided ? (float)CullMode.Off : (float)CullMode.Back);
        m.SetFloat("_AlphaClip", d.alphaClip ? 1f : 0f);
        m.SetFloat("_Cutoff", 0.5f);
        if (d.alphaClip) m.EnableKeyword("_ALPHATEST_ON"); else m.DisableKeyword("_ALPHATEST_ON");
        if (d.transparent)
        {
            m.SetFloat("_Surface", 1f);
            m.SetFloat("_Blend", 0f);
            m.SetFloat("_BlendModePreserveSpecular", 1f);
            m.SetFloat("_SrcBlend", (float)BlendMode.One);
            m.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            m.SetFloat("_SrcBlendAlpha", (float)BlendMode.One);
            m.SetFloat("_DstBlendAlpha", (float)BlendMode.OneMinusSrcAlpha);
            m.SetFloat("_ZWrite", 0f);
            m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            m.EnableKeyword("_ALPHAPREMULTIPLY_ON");
            m.SetOverrideTag("RenderType", "Transparent");
            m.renderQueue = (int)RenderQueue.Transparent;
            m.SetShaderPassEnabled("ShadowCaster", false);
            m.SetShaderPassEnabled("DepthOnly", false);
        }
        else
        {
            m.SetFloat("_Surface", 0f);
            m.SetFloat("_SrcBlend", (float)BlendMode.One);
            m.SetFloat("_DstBlend", (float)BlendMode.Zero);
            m.SetFloat("_ZWrite", 1f);
            m.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
            m.DisableKeyword("_ALPHAPREMULTIPLY_ON");
            m.SetOverrideTag("RenderType", d.alphaClip ? "TransparentCutout" : "Opaque");
            m.renderQueue = d.alphaClip ? (int)RenderQueue.AlphaTest : -1;
            m.SetShaderPassEnabled("ShadowCaster", true);
            m.SetShaderPassEnabled("DepthOnly", true);
        }
        if (m.HasProperty("_ClearCoatMask") && lit.name == "Aurelle/Kit Lit")
        {
            // Kit Lit: _ClearCoatMask is the weathering amount, _ClearCoatSmoothness how wettable the surface is.
            m.SetFloat("_ClearCoatMask", d.weathering);
            m.SetFloat("_ClearCoatSmoothness", d.transparent ? 0f : 1f);
            m.DisableKeyword("_CLEARCOAT");
            m.DisableKeyword("_CLEARCOATMAP");
        }
        m.enableInstancing = false;
        EditorUtility.SetDirty(m);
    }

    /// <summary>The fallback for the Quest canopy shade when 'Aurelle/Test Drive Contact Shade' is missing: URP Unlit,
    /// transparent black, the soft blob texture's alpha times 0.55.</summary>
    private static void ShadeMaterial()
    {
        Shader unlit = Shader.Find("Universal Render Pipeline/Unlit");
        if (unlit == null) return;
        string path = Folder + "/Props_ShadeBlob.mat";
        var m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m == null)
        {
            m = new Material(unlit) { name = "Props_ShadeBlob" };
            AssetDatabase.CreateAsset(m, path);
        }
        m.shader = unlit;
        m.SetTexture("_BaseMap", Load(Folder + "/ShadeBlob.png"));
        m.SetColor("_BaseColor", new Color(0f, 0f, 0f, 0.55f));
        m.SetFloat("_Surface", 1f);
        m.SetFloat("_Blend", 0f);
        m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
        m.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
        m.SetFloat("_SrcBlendAlpha", (float)BlendMode.One);
        m.SetFloat("_DstBlendAlpha", (float)BlendMode.OneMinusSrcAlpha);
        m.SetFloat("_ZWrite", 0f);
        m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        m.SetOverrideTag("RenderType", "Transparent");
        m.renderQueue = (int)RenderQueue.Transparent - 10;
        m.SetShaderPassEnabled("ShadowCaster", false);
        m.SetShaderPassEnabled("DepthOnly", false);
        EditorUtility.SetDirty(m);
    }

    private static Texture2D Load(string path)
    {
        var t = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        if (t == null) throw new InvalidOperationException("Texture missing: " + path);
        return t;
    }

    private static void Texture(string path, bool normalMap, bool sRGB, int pcMax, int androidMax, bool alpha = false)
    {
        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
        var ti = AssetImporter.GetAtPath(path) as TextureImporter;
        if (ti == null) throw new InvalidOperationException("No texture importer for " + path);
        bool changed = false;
        TextureImporterType type = normalMap ? TextureImporterType.NormalMap : TextureImporterType.Default;
        if (ti.textureType != type) { ti.textureType = type; changed = true; }
        if (!normalMap && ti.sRGBTexture != sRGB) { ti.sRGBTexture = sRGB; changed = true; }
        if (ti.maxTextureSize != pcMax) { ti.maxTextureSize = pcMax; changed = true; }
        if (!ti.mipmapEnabled) { ti.mipmapEnabled = true; changed = true; }
        if (ti.anisoLevel != 4) { ti.anisoLevel = 4; changed = true; }
        TextureImporterAlphaSource source = alpha || (!normalMap && !sRGB) ? TextureImporterAlphaSource.FromInput : TextureImporterAlphaSource.None;
        if (!normalMap && ti.alphaSource != source) { ti.alphaSource = source; changed = true; }
        if (alpha && !ti.alphaIsTransparency && sRGB) { ti.alphaIsTransparency = true; changed = true; }
        if (path.EndsWith("ShadeBlob.png") && ti.wrapMode != TextureWrapMode.Clamp) { ti.wrapMode = TextureWrapMode.Clamp; changed = true; }
        if (path.EndsWith("SignAtlas.png") && ti.wrapMode != TextureWrapMode.Clamp) { ti.wrapMode = TextureWrapMode.Clamp; changed = true; }
        TextureImporterPlatformSettings android = ti.GetPlatformTextureSettings("Android");
        if (!android.overridden || android.maxTextureSize != androidMax)
        {
            android.overridden = true;
            android.maxTextureSize = androidMax;
            android.format = TextureImporterFormat.Automatic;
            android.textureCompression = TextureImporterCompression.Compressed;
            ti.SetPlatformTextureSettings(android);
            changed = true;
        }
        if (changed) ti.SaveAndReimport();
    }

    /// <summary>Every node of the glTF in one readable mesh (one submesh per stem), pivot at the bottom centre.</summary>
    private static void ModelMesh(string gltfPath, string id, string[] stems)
    {
        AssetDatabase.ImportAsset(gltfPath, ImportAssetOptions.ForceSynchronousImport);
        var root = AssetDatabase.LoadAssetAtPath<GameObject>(gltfPath);
        if (root == null) throw new InvalidOperationException("glTF did not import: " + gltfPath);
        var perStem = new List<CombineInstance>[stems.Length];
        for (int i = 0; i < stems.Length; i++) perStem[i] = new List<CombineInstance>();
        Matrix4x4 toRoot = root.transform.worldToLocalMatrix;
        foreach (MeshFilter mf in root.GetComponentsInChildren<MeshFilter>(true))
        {
            Mesh mesh = mf.sharedMesh;
            var mr = mf.GetComponent<MeshRenderer>();
            if (mesh == null || mr == null) continue;
            Material[] mats = mr.sharedMaterials;
            for (int s = 0; s < mesh.subMeshCount; s++)
            {
                string matName = s < mats.Length && mats[s] != null ? mats[s].name : "";
                int stem = Array.FindIndex(stems, x => matName.StartsWith(x, StringComparison.Ordinal));
                if (stem < 0) stem = 0;
                perStem[stem].Add(new CombineInstance { mesh = mesh, subMeshIndex = s, transform = toRoot * mf.transform.localToWorldMatrix });
            }
        }
        var parts = new List<CombineInstance>();
        foreach (List<CombineInstance> list in perStem)
        {
            var part = new Mesh { indexFormat = IndexFormat.UInt32 };
            part.CombineMeshes(list.ToArray(), true, true);
            parts.Add(new CombineInstance { mesh = part, transform = Matrix4x4.identity });
        }
        var combined = new Mesh { name = "Mesh_" + id, indexFormat = IndexFormat.UInt32 };
        combined.CombineMeshes(parts.ToArray(), false, false);
        combined.RecalculateBounds();
        Bounds b = combined.bounds;
        Vector3 shift = new Vector3(-b.center.x, -b.min.y, -b.center.z);
        var v = new List<Vector3>();
        combined.GetVertices(v);
        for (int i = 0; i < v.Count; i++) v[i] += shift;
        combined.SetVertices(v);
        combined.RecalculateBounds();
        if (combined.GetVertexAttributeDimension(VertexAttribute.Tangent) == 0) combined.RecalculateTangents();
        string path = Folder + "/Mesh_" + id + ".asset";
        var existing = AssetDatabase.LoadAssetAtPath<Mesh>(path);
        if (existing != null)
        {
            EditorUtility.CopySerialized(combined, existing);
            EditorUtility.SetDirty(existing);
        }
        else AssetDatabase.CreateAsset(combined, path);
        foreach (CombineInstance p in parts) Object.DestroyImmediate(p.mesh);
        Debug.Log("[Test Drive Dressing Assets] " + path + ": " + combined.vertexCount + " vertices, " + combined.subMeshCount + " submeshes, size " + combined.bounds.size.ToString("F2"));
    }
}
