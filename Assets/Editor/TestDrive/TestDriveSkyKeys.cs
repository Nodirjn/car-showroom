using System;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Builds the test drive's day sky keys (batch: -executeMethod TestDriveSkyKeys.Run; menu Aurelle/Test Drive/Sky Keys):
/// - imports the six Qwantani panoramas (Assets/ThirdParty/PolyHaven/qwantani_*_puresky/*_nosun_2k.exr, sun painted
///   out) as 2D HDR textures without mips: 2048 BC6H on Standalone, 1024 RGB9E5 on Android;
/// - imports their 512 x 256 copies and the night sky's (Assets/Resources/TestDrive/Sky/*_cube.exr) as 128 px
///   cubemaps (LatLong, specular glossy convolution) for the city's reflection probe;
/// - writes Assets/Resources/TestDrive/Sky/SkySet.asset (<see cref="TestDriveSkySet"/>) with every key's measured data.
/// The numbers (measured from the 2k HDRs) are <see cref="TestDriveSkySet.Measured"/>'s, so the runtime can light by them
/// even without the asset.
/// </summary>
public static class TestDriveSkyKeys
{
    private const string Folder = "Assets/Resources/TestDrive/Sky";
    private const string AssetPath = Folder + "/SkySet.asset";

    [MenuItem("Aurelle/Test Drive/Sky Keys")]
    public static void Menu() => Build();

    public static void Run()
    {
        int code = 0;
        try { code = Build() ? 0 : 1; }
        catch (Exception e) { Debug.LogException(e); code = 1; }
        EditorApplication.Exit(code);
    }

    private static bool Build()
    {
        bool ok = true;
        var set = AssetDatabase.LoadAssetAtPath<TestDriveSkySet>(AssetPath);
        bool created = set == null;
        if (created) set = ScriptableObject.CreateInstance<TestDriveSkySet>();
        TestDriveSkySet.Key[] keys = TestDriveSkySet.Measured();
        foreach (TestDriveSkySet.Key k in keys)
        {
            string id = "qwantani_" + k.id + "_puresky";
            string pano = "Assets/ThirdParty/PolyHaven/" + id + "/" + id + "_nosun_2k.exr";
            string cube = Folder + "/" + k.id + "_cube.exr";
            ImportPanorama(pano);
            ImportCube(cube);
            k.panorama = AssetDatabase.LoadAssetAtPath<Texture2D>(pano);
            k.cubemap = AssetDatabase.LoadAssetAtPath<Cubemap>(cube);
            if (k.panorama == null || k.cubemap == null) { Debug.LogError("[Sky Keys] missing " + (k.panorama == null ? pano : cube)); ok = false; }
            Debug.Log("[Sky Keys] " + k.id + ": elevation " + k.sunElevation + ", sun " + k.sunIntensity + ", ambient sky " + k.ambientSky + ", equator " + k.ambientEquator + ", ground " + k.ambientGround + ", exposure " + k.exposure);
        }
        string night = Folder + "/night_cube.exr";
        ImportCube(night);
        set.keys = keys;
        set.nightCubemap = AssetDatabase.LoadAssetAtPath<Cubemap>(night);
        set.nightExposure = 0.08f;
        if (set.nightCubemap == null) { Debug.LogError("[Sky Keys] missing " + night); ok = false; }
        if (created) AssetDatabase.CreateAsset(set, AssetPath);
        else EditorUtility.SetDirty(set);
        AssetDatabase.SaveAssets();
        Debug.Log("[Sky Keys] wrote " + AssetPath + " with " + keys.Length + " keys" + (ok ? "" : " (with errors)"));
        return ok;
    }

    private static void ImportPanorama(string path)
    {
        var ti = AssetImporter.GetAtPath(path) as TextureImporter;
        if (ti == null) { AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport); ti = AssetImporter.GetAtPath(path) as TextureImporter; }
        if (ti == null) { Debug.LogError("[Sky Keys] no importer for " + path); return; }
        ti.textureType = TextureImporterType.Default;
        ti.textureShape = TextureImporterShape.Texture2D;
        ti.sRGBTexture = false;
        ti.mipmapEnabled = false;
        ti.wrapModeU = TextureWrapMode.Repeat;
        ti.wrapModeV = TextureWrapMode.Clamp;
        ti.filterMode = FilterMode.Bilinear;
        ti.maxTextureSize = 2048;
        ti.npotScale = TextureImporterNPOTScale.None;
        ti.SetPlatformTextureSettings(new TextureImporterPlatformSettings { name = "Standalone", overridden = true, maxTextureSize = 2048, format = TextureImporterFormat.BC6H });
        ti.SetPlatformTextureSettings(new TextureImporterPlatformSettings { name = "Android", overridden = true, maxTextureSize = 1024, format = TextureImporterFormat.RGB9E5 });
        ti.SaveAndReimport();
    }

    private static void ImportCube(string path)
    {
        var ti = AssetImporter.GetAtPath(path) as TextureImporter;
        if (ti == null) { AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport); ti = AssetImporter.GetAtPath(path) as TextureImporter; }
        if (ti == null) { Debug.LogError("[Sky Keys] no importer for " + path); return; }
        ti.textureType = TextureImporterType.Default;
        ti.textureShape = TextureImporterShape.TextureCube;
        ti.sRGBTexture = false;
        ti.mipmapEnabled = true;
        var s = new TextureImporterSettings();
        ti.ReadTextureSettings(s);
        s.generateCubemap = TextureImporterGenerateCubemap.Cylindrical;
        s.cubemapConvolution = TextureImporterCubemapConvolution.Specular;
        s.seamlessCubemap = true;
        ti.SetTextureSettings(s);
        ti.maxTextureSize = 128;
        ti.SetPlatformTextureSettings(new TextureImporterPlatformSettings { name = "Standalone", overridden = true, maxTextureSize = 128, format = TextureImporterFormat.BC6H });
        ti.SetPlatformTextureSettings(new TextureImporterPlatformSettings { name = "Android", overridden = true, maxTextureSize = 128, format = TextureImporterFormat.RGB9E5 });
        ti.SaveAndReimport();
    }
}
