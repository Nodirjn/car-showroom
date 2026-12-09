#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using AurelleRealism;
using UnityEditor;
using UnityEditor.Rendering.Universal.ShaderGUI;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

/// <summary>
/// Assets for the city's depth and ground floors (TestDriveSkyline, TestDriveCity), all in Resources/TestDrive/Skyline:
/// - Backdrop_018A, Backdrop_019A, Backdrop_020A: 'Aurelle/World Box Lit' with the ambientCG Facade018A/019A/020A base,
///   normal and packed mask maps, one storey of the texture about 3.3 m (six storeys per tile, 19.8 m); emission maps
///   Facade018C_Emission_Occupied.png and Facade020C_Emission_Occupied.png, written here from Facade018C and Facade020C
///   (which light every window) with 40 % of the tile's 6 x 6 windows kept, each with its own brightness and a warm or
///   cool tint (019A has none), _EMISSION on with _EmissionColor black in the asset (the runtime copies are lit at
///   night); _ClearCoatMask (weathering) 0.6.
/// - Skyline_012 and Skyline_006: the same with Facade012 (32 storeys per tile, 3.5 m each) and Facade006 (8 storeys).
/// - Awnings/Awning_0..7 (URP Lit, ambientCG Fabric030 in eight tints) and Awnings/Awning_Stripe_0..2 (two-colour stripe
///   textures generated here, Fabric030's normal for the weave); the awning meshes map u in metres / 0.6.
/// - Shutter_Door and Shutter_Window: URP Lit with the Poly Haven rollershutter maps, and Shutter_Door_Mesh /
///   Shutter_Window_Mesh, the plain mesh of each glTF (front +z, bottom at y 0, centred on x) as mesh assets.
/// Menu: Aurelle > Realism > Test Drive Skyline Materials. Batch: -executeMethod TestDriveSkylineMaterials.Run (exit 0 = done).
/// Idempotent: it rewrites the same assets.
/// </summary>
public static class TestDriveSkylineMaterials
{
    private const string LogPrefix = "[Test Drive Skyline Materials] ";
    public const string OutFolder = "Assets/Resources/TestDrive/Skyline";
    private const string AwningFolder = OutFolder + "/Awnings";
    private const string AmbientCg = "Assets/ThirdParty/ambientCG/";
    private const string PolyHaven = "Assets/ThirdParty/PolyHaven/";
    private const string WorldShaderName = "Aurelle/World Box Lit";

    private static int errors;
    private static readonly List<string> report = new List<string>();

    [MenuItem("Aurelle/Realism/Test Drive Skyline Materials")]
    private static void MenuRun()
    {
        int failures = Apply();
        Debug.Log(LogPrefix + (failures == 0 ? "done" : failures + " problem(s), see the log"));
    }

    public static void Run()
    {
        int code = 1;
        try { code = Apply() == 0 ? 0 : 1; }
        catch (Exception e) { Debug.LogException(e); code = 1; }
        Debug.Log(LogPrefix + "exit " + code);
        EditorApplication.Exit(code);
    }

    private static void Fail(string text)
    {
        errors++;
        Debug.LogError(LogPrefix + text);
    }

    private static int Apply()
    {
        errors = 0;
        report.Clear();
        Shader world = Shader.Find(WorldShaderName);
        Shader lit = Shader.Find("Universal Render Pipeline/Lit");
        if (world == null || lit == null)
        {
            Fail("shader missing: " + (world == null ? WorldShaderName : "URP Lit"));
            return errors;
        }
        EnsureFolder(OutFolder);
        EnsureFolder(AwningFolder);

        // Facades: (id, metres per tile, emission source or null, material name)
        var facades = new (string id, float metres, string emission, string name)[]
        {
            ("Facade018A", 19.8f, "Facade018C", "Backdrop_018A"),
            ("Facade019A", 19.8f, null, "Backdrop_019A"),
            ("Facade020A", 19.8f, "Facade020C", "Backdrop_020A"),
            ("Facade012", 112f, "Facade012", "Skyline_012"),
            ("Facade006", 28f, null, "Skyline_006"),
        };
        foreach (var f in facades)
        {
            Texture2D baseMap = Tex(AmbientCg + f.id + "/" + f.id + "_1K_Color.jpg", InteriorTexKind.Color);
            Texture2D normal = Tex(AmbientCg + f.id + "/" + f.id + "_1K_NormalGL.jpg", InteriorTexKind.Normal);
            Texture2D mask = Tex(AmbientCg + f.id + "/" + f.id + "_1K_Mask.png", InteriorTexKind.Mask);
            Texture2D emission = null;
            if (f.emission != null)
            {
                string source = AmbientCg + f.emission + "/" + f.emission + "_1K_Emission.jpg";
                // Facade018C and 020C light every window, so a backdrop or landmark at night was a solid glowing grid
                // next to the street's 55 % lit rooms: a copy with 40 % of the windows lit. Facade012 has most rooms dark.
                string occupied = f.emission == "Facade012" ? null
                    : WriteOccupied(source, OutFolder + "/" + f.emission + "_Emission_Occupied.png", f.emission == "Facade018C" ? 1801 : 2003, 0.4f);
                emission = Tex(occupied ?? source, InteriorTexKind.Emissive);
            }
            Material m = Created(OutFolder + "/" + f.name + ".mat", world);
            Setup(m, world, baseMap, normal, mask, Color.white, new Vector2(1f / f.metres, 1f / f.metres), 0.8f);
            m.SetTexture("_EmissionMap", emission);
            m.SetColor("_EmissionColor", Color.black);
            if (emission != null) m.EnableKeyword("_EMISSION");
            m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
            if (m.HasProperty("_ClearCoatMask")) m.SetFloat("_ClearCoatMask", 0.6f);
            EditorUtility.SetDirty(m);
            report.Add(f.name + ": " + f.id + " at " + f.metres + " m per tile" + (emission != null ? ", emission " + emission.name : ""));
        }

        // Awnings.
        Texture2D fabric = Tex(AmbientCg + "Fabric030/Fabric030_1K_Color.jpg", InteriorTexKind.Color);
        Texture2D fabricNormal = Tex(AmbientCg + "Fabric030/Fabric030_1K_NormalGL.jpg", InteriorTexKind.Normal);
        Texture2D fabricMask = Tex(AmbientCg + "Fabric030/Fabric030_1K_Mask.png", InteriorTexKind.Mask);
        Color[] tints =
        {
            new Color(0.55f, 0.08f, 0.07f), new Color(0.06f, 0.2f, 0.12f), new Color(0.07f, 0.1f, 0.25f), new Color(0.12f, 0.12f, 0.12f),
            new Color(0.75f, 0.55f, 0.25f), new Color(0.35f, 0.1f, 0.25f), new Color(0.15f, 0.35f, 0.38f), new Color(0.82f, 0.78f, 0.68f),
        };
        for (int i = 0; i < tints.Length; i++)
        {
            Material m = Created(AwningFolder + "/Awning_" + i + ".mat", lit);
            Setup(m, lit, fabric, fabricNormal, fabricMask, tints[i] * 2.2f, new Vector2(1f, 1f), 0.6f);
            EditorUtility.SetDirty(m);
        }
        var stripes = new (Color a, Color b)[]
        {
            (new Color(0.62f, 0.07f, 0.06f), new Color(0.92f, 0.9f, 0.84f)),
            (new Color(0.05f, 0.22f, 0.13f), new Color(0.92f, 0.9f, 0.84f)),
            (new Color(0.06f, 0.12f, 0.3f), new Color(0.85f, 0.78f, 0.55f)),
        };
        for (int i = 0; i < stripes.Length; i++)
        {
            string path = AwningFolder + "/Stripe_" + i + ".png";
            WriteStripes(path, stripes[i].a, stripes[i].b);
            Texture2D stripe = Tex(path, InteriorTexKind.Color);
            Material m = Created(AwningFolder + "/Awning_Stripe_" + i + ".mat", lit);
            Setup(m, lit, stripe, fabricNormal, fabricMask, Color.white, new Vector2(1f, 1f), 0.6f);
            EditorUtility.SetDirty(m);
        }
        report.Add("awnings: 8 tints, 3 stripes");

        // Shutters.
        foreach (var (id, name) in new[] { ("rollershutter_door", "Shutter_Door"), ("rollershutter_window_01", "Shutter_Window") })
        {
            string dir = PolyHaven + id + "/";
            Texture2D d = Tex(dir + id + "_diff_1k.jpg", InteriorTexKind.Color);
            Texture2D n = Tex(dir + id + "_nor_gl_1k.jpg", InteriorTexKind.Normal);
            Texture2D k = Tex(dir + id + "_mask_1k.png", InteriorTexKind.Mask);
            Material m = Created(OutFolder + "/" + name + ".mat", lit);
            Setup(m, lit, d, n, k, Color.white, Vector2.one, 1f);
            m.SetFloat("_Metallic", 1f);
            EditorUtility.SetDirty(m);
            ExtractMesh(dir + id + ".gltf", OutFolder + "/" + name + "_Mesh.asset");
        }

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        foreach (string line in report) Debug.Log(LogPrefix + line);
        return errors;
    }

    private static void WriteStripes(string path, Color a, Color b)
    {
        // 8 stripes across u (the awning meshes map u = metres / 0.6, so one stripe is 7.5 cm... no: a tile is 0.6 m with
        // two stripes of 0.3 m), the fabric weave from the normal map.
        const int W = 64, H = 16;
        var t = new Texture2D(W, H, TextureFormat.RGB24, false);
        var px = new Color[W * H];
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
                px[y * W + x] = x < W / 2 ? a : b;
        t.SetPixels(px);
        t.Apply(false);
        byte[] bytes = t.EncodeToPNG();
        Object.DestroyImmediate(t);
        string full = Path.Combine(Path.GetDirectoryName(Application.dataPath), path);
        if (!File.Exists(full) || !AreEqual(File.ReadAllBytes(full), bytes))
        {
            File.WriteAllBytes(full, bytes);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
        }
    }

    /// <summary>
    /// An occupancy-masked copy of an ambientCG emission map in which every window is lit. The tile holds a regular
    /// 6 x 6 grid of windows centred at k x size / 6 (the windows cut by the tile's edges are joined across the seam by
    /// the modulo); a seeded shuffle keeps round(36 x keep) of them, each with its own brightness (0.6-1.0) and a warm
    /// or cool tint, and the others go dark. Written (and imported) only when the bytes change. Returns the asset path,
    /// or null when the source cannot be read.
    /// </summary>
    private static string WriteOccupied(string source, string path, int seed, float keep)
    {
        string projectRoot = Path.GetDirectoryName(Application.dataPath);
        string sourceFull = Path.Combine(projectRoot, source);
        if (!File.Exists(sourceFull))
        {
            Fail("missing emission map " + source);
            return null;
        }
        var t = new Texture2D(2, 2, TextureFormat.RGB24, false);
        if (!t.LoadImage(File.ReadAllBytes(sourceFull)))
        {
            Object.DestroyImmediate(t);
            Fail("cannot read " + source);
            return null;
        }
        const int Grid = 6;
        var random = new System.Random(seed);
        var order = new int[Grid * Grid];
        for (int i = 0; i < order.Length; i++) order[i] = i;
        for (int i = order.Length - 1; i > 0; i--)
        {
            int j = random.Next(i + 1);
            (order[i], order[j]) = (order[j], order[i]);
        }
        int kept = Mathf.RoundToInt(order.Length * keep);
        var gain = new Color[order.Length];
        for (int k = 0; k < order.Length; k++)
        {
            float g = 0.6f + 0.4f * (float)random.NextDouble();
            Color tint = random.NextDouble() < 0.5 ? new Color(1f, 0.92f, 0.8f) : new Color(0.9f, 0.95f, 1f);
            gain[order[k]] = k < kept ? tint * g : Color.black;
        }
        int w = t.width, h = t.height;
        Color32[] px = t.GetPixels32();
        for (int y = 0; y < h; y++)
        {
            int cy = Mathf.RoundToInt(y * (float)Grid / h) % Grid;
            for (int x = 0; x < w; x++)
            {
                int cx = Mathf.RoundToInt(x * (float)Grid / w) % Grid;
                Color g = gain[cy * Grid + cx];
                Color32 c = px[y * w + x];
                px[y * w + x] = new Color32((byte)Mathf.RoundToInt(c.r * g.r), (byte)Mathf.RoundToInt(c.g * g.g), (byte)Mathf.RoundToInt(c.b * g.b), 255);
            }
        }
        var output = new Texture2D(w, h, TextureFormat.RGB24, false);
        output.SetPixels32(px);
        output.Apply(false);
        byte[] bytes = output.EncodeToPNG();
        Object.DestroyImmediate(output);
        Object.DestroyImmediate(t);
        string full = Path.Combine(projectRoot, path);
        if (!File.Exists(full) || !AreEqual(File.ReadAllBytes(full), bytes))
        {
            File.WriteAllBytes(full, bytes);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
        }
        report.Add(path + ": " + kept + " of " + order.Length + " windows lit (seed " + seed + ") from " + source);
        return path;
    }

    private static bool AreEqual(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
        return true;
    }

    /// <summary>The first mesh of the glTF (the plain shutter; the graffiti copy is skipped) as a mesh asset, moved so it
    /// is centred on x with its bottom at y 0 and its back (the wall side) at z 0, facing +z.</summary>
    private static void ExtractMesh(string gltf, string outPath)
    {
        AssetDatabase.ImportAsset(gltf, ImportAssetOptions.ForceSynchronousImport);
        Mesh source = null;
        foreach (Object o in AssetDatabase.LoadAllAssetsAtPath(gltf))
            if (o is Mesh mesh && !mesh.name.ToLowerInvariant().Contains("graffiti") && (source == null || string.CompareOrdinal(mesh.name, source.name) < 0))
                source = mesh;
        if (source == null)
        {
            Fail("no mesh in " + gltf + " (is glTFast importing .gltf files?)");
            return;
        }
        var copy = Object.Instantiate(source);
        copy.name = Path.GetFileNameWithoutExtension(outPath);
        Bounds bounds = copy.bounds;
        Vector3[] v = copy.vertices;
        // glTFast mirrors x for Unity's left-handed frame; the front stays at +z (depth 0..0.3 m).
        Vector3 shift = new Vector3(-bounds.center.x, -bounds.min.y, -bounds.min.z);
        for (int i = 0; i < v.Length; i++) v[i] += shift;
        copy.vertices = v;
        copy.RecalculateBounds();
        copy.UploadMeshData(false);
        Mesh existing = AssetDatabase.LoadAssetAtPath<Mesh>(outPath);
        if (existing != null)
        {
            EditorUtility.CopySerialized(copy, existing);
            Object.DestroyImmediate(copy);
            EditorUtility.SetDirty(existing);
            copy = existing;
        }
        else AssetDatabase.CreateAsset(copy, outPath);
        var so = new SerializedObject(copy);
        SerializedProperty readable = so.FindProperty("m_IsReadable");
        if (readable != null && !readable.boolValue)
        {
            readable.boolValue = true;
            so.ApplyModifiedPropertiesWithoutUndo();
        }
        report.Add(outPath + ": from " + source.name + ", " + copy.vertexCount + " vertices, " + (copy.triangles.Length / 3) + " triangles, size " + copy.bounds.size.ToString("F2"));
    }

    private static void Setup(Material m, Shader shader, Texture2D baseMap, Texture2D normal, Texture2D mask, Color tint, Vector2 scale, float smoothness)
    {
        if (m.shader != shader) m.shader = shader;
        m.SetFloat("_WorkflowMode", 1f);
        m.SetTexture("_BaseMap", baseMap);
        m.SetTextureScale("_BaseMap", scale);
        m.SetTextureOffset("_BaseMap", Vector2.zero);
        m.SetColor("_BaseColor", tint);
        m.SetTexture("_BumpMap", normal);
        m.SetFloat("_BumpScale", 1f);
        m.SetTexture("_MetallicGlossMap", mask);
        m.SetTexture("_OcclusionMap", mask);
        m.SetFloat("_OcclusionStrength", 1f);
        m.SetFloat("_SmoothnessTextureChannel", 0f);
        m.SetFloat("_Smoothness", smoothness);
        m.SetFloat("_Metallic", 0f);
        m.SetTexture("_EmissionMap", null);
        m.SetColor("_EmissionColor", Color.black);
        m.SetFloat("_Surface", 0f);
        m.SetFloat("_Cull", 2f);
        m.SetFloat("_AlphaClip", 0f);
        m.SetFloat("_ReceiveShadows", 1f);
        m.shaderKeywords = new string[0];
        BaseShaderGUI.SetMaterialKeywords(m, LitGUI.SetMaterialKeywords);
    }

    private static Material Created(string path, Shader shader)
    {
        Material m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m != null) return m;
        m = new Material(shader) { name = Path.GetFileNameWithoutExtension(path) };
        AssetDatabase.CreateAsset(m, path);
        return AssetDatabase.LoadAssetAtPath<Material>(path);
    }

    private static Texture2D Tex(string path, InteriorTexKind kind)
    {
        if (AssetImporter.GetAtPath(path) == null)
        {
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            if (AssetImporter.GetAtPath(path) == null)
            {
                Fail("missing texture " + path);
                return null;
            }
        }
        if (kind == InteriorTexKind.Mask) InteriorAssets.ConfigureTexture(path, kind, 1024, 512);
        else InteriorAssets.ConfigureTexture(path, kind, 1024, 512);
        var t = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        if (t == null) Fail("cannot load " + path);
        return t;
    }

    private static void EnsureFolder(string path)
    {
        if (AssetDatabase.IsValidFolder(path)) return;
        string parent = Path.GetDirectoryName(path).Replace('\\', '/');
        EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
    }
}
#endif
