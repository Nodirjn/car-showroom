#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using AurelleRealism;
using UnityEditor;
using UnityEditor.Rendering.Universal.ShaderGUI;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

/// <summary>
/// The materials of the test drive city's buildings (TestDriveCityBuildings, TestDriveFacadeKit, TestDriveGrassTufts),
/// in Resources/TestDrive/CityBuildings so they load by name at run time and their shader variants ship.
/// Menu: Aurelle > Realism > Test Drive Building Materials. Batch:
///   Unity -batchmode -projectPath PROJECT -executeMethod TestDriveBuildingMaterials.Run   (exit code 0 = all done)
/// Idempotent.
/// - Window_Interior: 'Aurelle/Test Drive Window' (TestDriveWindow.shader), the upper-floor rooms behind the glass.
/// - Roof_Gravel: 'Aurelle/World Box Lit' with Poly Haven tarred_gravel (CC0, Assets/ThirdParty/PolyHaven/tarred_gravel,
///   2.2 m per tile, ST 0.455), a light grey ballast albedo and P4's macro noise against visible tiling.
/// - Balcony_Glass: URP Lit, transparent, alpha 0.25.
/// - GrassTuft: 'Aurelle/Test Drive Grass' (TestDriveGrass.shader), instanced.
///
/// Also a check tool for what the look shots cannot see (TestDriveLookShots' poses are all at street level):
///   AAC_OUT=DIR AAC_QUALITY=5 Unity -batchmode -projectPath PROJECT -executeMethod TestDriveBuildingMaterials.Shots
/// enters Play Mode with graphics, waits for the city, runs the time of day (TestDriveDayNight.SetRunning, as a drive
/// does), sets the hour through TestDriveDayNight.SetHour and freezes it,
/// and renders a fresh camera (tagged MainCamera, so TestDriveShopInteriors opens the shops near it) at 3840 x 2160
/// with 4x MSAA, filtered to 1920 x 1080: raised views over the generated and the scene's roofs, a balcony block, an
/// office tower, facades at grazing angles, an opened shop, a verge and a junction from above (grass tufts), each at 13:00 and 22:00 (AAC_VIEWS picks views by
/// prefix). Writes buildings_shots.txt with the facade kit's log lines. Exit code 0 when every shot was written.
/// </summary>
public static class TestDriveBuildingMaterials
{
    private const string MenuPath = "Aurelle/Realism/Test Drive Building Materials";
    private const string LogPrefix = "[Test Drive Building Materials] ";
    public const string OutFolder = "Assets/Resources/TestDrive/CityBuildings";
    private const string Gravel = "Assets/ThirdParty/PolyHaven/tarred_gravel/";
    private const string MacroNoise = "Assets/Resources/TestDrive/CitySurfaces/MacroNoise.png";
    private const string WorldShaderName = "Aurelle/World Box Lit";
    private const string WindowShaderName = "Aurelle/Test Drive Window";
    private const string GrassShaderName = "Aurelle/Test Drive Grass";

    private static int errors;
    private static readonly List<string> report = new List<string>();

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

    private static void Fail(string message)
    {
        errors++;
        Debug.LogError(LogPrefix + message);
    }

    private static int Apply()
    {
        errors = 0;
        report.Clear();
        EnsureFolder(OutFolder);

        // Windows.
        Shader windowShader = Shader.Find(WindowShaderName);
        if (windowShader == null) Fail("shader '" + WindowShaderName + "' not found (Assets/Resources/TestDriveWindow.shader)");
        else
        {
            if (ShaderUtil.ShaderHasError(windowShader)) Fail("shader '" + WindowShaderName + "' has compile errors");
            Material m = Created("Window_Interior", windowShader);
            if (m.shader != windowShader) m.shader = windowShader;
            m.SetColor("_FrameColor", new Color(0.05f, 0.05f, 0.05f, 1f));
            m.SetColor("_GlassTint", new Color(0.84f, 0.9f, 0.9f, 1f));
            m.SetFloat("_NightGain", 1.3f);
            m.SetFloat("_Roughness", 0.05f);
            m.shaderKeywords = new string[0];   // _WINDOW_SIMPLE off on both platforms
            m.enableInstancing = true;
            m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.EmissiveIsBlack;
            Save(m);
            report.Add("Window_Interior: " + WindowShaderName + ", _WINDOW_SIMPLE off");
        }

        // Gravel roofs.
        Shader world = Shader.Find(WorldShaderName);
        if (world == null) Fail("shader '" + WorldShaderName + "' not found (P4's Assets/Resources/TestDriveWorldLit.shader)");
        else
        {
            Texture2D diff = Tex(Gravel + "tarred_gravel_diff_2k.jpg", InteriorTexKind.Color, 2048, 1024);
            Texture2D nor = Tex(Gravel + "tarred_gravel_nor_gl_2k.jpg", InteriorTexKind.Normal, 2048, 1024);
            Texture2D mask = Tex(Gravel + "tarred_gravel_mask_1k.png", InteriorTexKind.Mask, 1024, 512);
            Texture2D macro = AssetDatabase.LoadAssetAtPath<Texture2D>(MacroNoise);
            Material m = Created("Roof_Gravel", world);
            if (m.shader != world) m.shader = world;
            Color tint = Albedo(diff, 0.17f, 0.165f, 0.155f);
            const float metres = 2.2f;
            float st = 1f / metres;
            m.SetFloat("_WorkflowMode", 1f);
            m.SetTexture("_BaseMap", diff);
            m.SetTextureScale("_BaseMap", new Vector2(st, st));
            m.SetTextureOffset("_BaseMap", Vector2.zero);
            m.SetColor("_BaseColor", tint);
            m.SetTexture("_BumpMap", nor);
            m.SetFloat("_BumpScale", 1f);
            m.SetTexture("_MetallicGlossMap", mask);
            m.SetTexture("_OcclusionMap", mask);
            m.SetFloat("_OcclusionStrength", 1f);
            m.SetFloat("_SmoothnessTextureChannel", 0f);
            m.SetFloat("_Smoothness", 1f);
            m.SetFloat("_Metallic", 0f);
            m.SetTexture("_SpecGlossMap", null);
            m.SetTexture("_ParallaxMap", null);
            m.SetTexture("_EmissionMap", null);
            m.SetColor("_EmissionColor", Color.black);
            m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.EmissiveIsBlack;
            m.SetTexture("_DetailMask", null);
            m.SetTexture("_DetailNormalMap", null);
            m.SetTexture("_DetailAlbedoMap", macro);
            m.SetTextureScale("_DetailAlbedoMap", macro != null ? new Vector2(0.1f, 0.1f) : Vector2.one);
            m.SetTextureOffset("_DetailAlbedoMap", Vector2.zero);
            m.SetFloat("_DetailAlbedoMapScale", 1f);
            m.SetFloat("_DetailNormalMapScale", 1f);
            m.SetFloat("_SpecularHighlights", 1f);
            m.SetFloat("_EnvironmentReflections", 1f);
            m.SetFloat("_ReceiveShadows", 1f);
            m.SetFloat("_Surface", 0f);
            m.SetFloat("_Blend", 0f);
            m.SetFloat("_Cull", 2f);
            m.SetFloat("_AlphaClip", 0f);
            m.SetFloat("_QueueOffset", 0f);
            if (m.HasProperty("_ZOffsetFactor")) m.SetFloat("_ZOffsetFactor", 0f);
            if (m.HasProperty("_ZOffsetUnits")) m.SetFloat("_ZOffsetUnits", 0f);
            m.shaderKeywords = new string[0];
            BaseShaderGUI.SetMaterialKeywords(m, LitGUI.SetMaterialKeywords);
            CoreUtils.SetKeyword(m, "_DETAIL_MULX2", macro != null);
            CoreUtils.SetKeyword(m, "_DETAIL_SCALED", false);
            m.enableInstancing = true;
            Save(m);
            report.Add("Roof_Gravel: " + WorldShaderName + ", tarred_gravel at " + metres + " m (ST " + st.ToString("0.###", CultureInfo.InvariantCulture)
                       + "), base colour " + Rgb(tint) + (macro != null ? ", macro detail every 10 m" : ", no macro noise (P4's MacroNoise.png missing)"));
        }

        // Balcony glass.
        Shader lit = Shader.Find("Universal Render Pipeline/Lit");
        if (lit == null) Fail("URP Lit not found");
        else
        {
            Material m = Created("Balcony_Glass", lit);
            if (m.shader != lit) m.shader = lit;
            m.SetFloat("_WorkflowMode", 1f);
            m.SetTexture("_BaseMap", null);
            m.SetColor("_BaseColor", new Color(0.62f, 0.72f, 0.72f, 0.25f));
            m.SetTexture("_BumpMap", null);
            m.SetTexture("_MetallicGlossMap", null);
            m.SetTexture("_OcclusionMap", null);
            m.SetFloat("_Smoothness", 0.95f);
            m.SetFloat("_Metallic", 0f);
            m.SetColor("_EmissionColor", Color.black);
            m.SetFloat("_Surface", 1f);   // transparent
            m.SetFloat("_Blend", 0f);     // alpha
            m.SetFloat("_Cull", 2f);
            m.SetFloat("_AlphaClip", 0f);
            m.SetFloat("_ReceiveShadows", 1f);
            m.SetFloat("_QueueOffset", 0f);
            m.shaderKeywords = new string[0];
            BaseShaderGUI.SetMaterialKeywords(m, LitGUI.SetMaterialKeywords);
            m.enableInstancing = true;
            Save(m);
            report.Add("Balcony_Glass: URP Lit transparent, alpha 0.25, queue " + m.renderQueue);
        }

        // Grass tufts.
        Shader grass = Shader.Find(GrassShaderName);
        if (grass == null) report.Add("GrassTuft: skipped, shader '" + GrassShaderName + "' not found (Assets/Resources/TestDriveGrass.shader)");
        else
        {
            if (ShaderUtil.ShaderHasError(grass)) Fail("shader '" + GrassShaderName + "' has compile errors");
            Material m = Created("GrassTuft", grass);
            if (m.shader != grass) m.shader = grass;
            m.enableInstancing = true;
            Save(m);
            report.Add("GrassTuft: " + GrassShaderName + ", instanced");
        }

        AssetDatabase.SaveAssets();
        foreach (string line in report) Debug.Log(LogPrefix + line);
        Debug.Log(LogPrefix + report.Count + " materials set, " + errors + " problem(s)");
        return errors;
    }

    private static Texture2D Tex(string path, InteriorTexKind kind, int pcMax, int androidMax)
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
        InteriorAssets.ConfigureTexture(path, kind, pcMax, androidMax);
        var t = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        if (t == null) Fail("cannot load " + path);
        return t;
    }

    /// <summary>The base colour (gamma) that gives the texture a mean linear albedo of (r, g, b).</summary>
    private static Color Albedo(Texture2D texture, float r, float g, float b)
    {
        Color mean = new Color(0.214f, 0.214f, 0.214f, 1f);
        if (texture != null)
        {
            var decoded = new Texture2D(2, 2, TextureFormat.RGBA32, false, false);
            if (decoded.LoadImage(File.ReadAllBytes(AssetDatabase.GetAssetPath(texture)), false))
            {
                Color32[] px = decoded.GetPixels32();
                double sr = 0, sg = 0, sb = 0;
                int n = 0;
                for (int i = 0; i < px.Length; i += 7, n++)
                {
                    sr += Mathf.GammaToLinearSpace(px[i].r / 255f);
                    sg += Mathf.GammaToLinearSpace(px[i].g / 255f);
                    sb += Mathf.GammaToLinearSpace(px[i].b / 255f);
                }
                if (n > 0) mean = new Color((float)(sr / n), (float)(sg / n), (float)(sb / n), 1f);
            }
            Object.DestroyImmediate(decoded);
        }
        var linear = new Color(r / Mathf.Max(mean.r, 1e-3f), g / Mathf.Max(mean.g, 1e-3f), b / Mathf.Max(mean.b, 1e-3f), 1f);
        Color tint = linear.gamma;
        report.Add("albedo " + (texture != null ? texture.name : "-") + ": mean " + Rgb(mean) + " -> " + Rgb(new Color(r, g, b)) + ", base colour " + Rgb(tint));
        return new Color((float)Math.Round(tint.r, 3), (float)Math.Round(tint.g, 3), (float)Math.Round(tint.b, 3), 1f);
    }

    private static string Rgb(Color c) => "(" + c.r.ToString("0.###", CultureInfo.InvariantCulture) + ", " + c.g.ToString("0.###", CultureInfo.InvariantCulture) + ", "
                                          + c.b.ToString("0.###", CultureInfo.InvariantCulture) + ")";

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

    private static void EnsureFolder(string path)
    {
        if (AssetDatabase.IsValidFolder(path)) return;
        string parent = Path.GetDirectoryName(path).Replace('\\', '/');
        EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
    }

    // =================================================================== the check shots

    private const string ShotsPrefix = "[Test Drive Building Shots] ";
    private const string ScenePath = "Assets/Scenes/SampleScene.unity";
    private const string KeyActive = "TestDriveBuildingShots.Active", KeyOut = "TestDriveBuildingShots.Out", KeyQuality = "TestDriveBuildingShots.Quality",
        KeyOriginal = "TestDriveBuildingShots.Original", KeyViews = "TestDriveBuildingShots.Views", KeyHours = "TestDriveBuildingShots.Hours",
        KeyStart = "TestDriveBuildingShots.Start", KeyCode = "TestDriveBuildingShots.Code", KeyLeaving = "TestDriveBuildingShots.Leaving";
    private const int Width = 1920, Height = 1080;
    private const float Timeout = 900f;
    private static IEnumerator shotRun;
    private static bool shotLocked;

    /// <summary>Batch entry point for the building check shots (see the class summary).</summary>
    public static void Shots()
    {
        try
        {
            string output = Environment.GetEnvironmentVariable("AAC_OUT");
            if (string.IsNullOrWhiteSpace(output)) output = Path.Combine(Path.GetDirectoryName(Application.dataPath), "AAC_Out", "buildings");
            output = Path.GetFullPath(output.Trim());
            Directory.CreateDirectory(output);
            int quality = 5;
            string q = Environment.GetEnvironmentVariable("AAC_QUALITY");
            if (!string.IsNullOrWhiteSpace(q)) quality = int.Parse(q.Trim(), CultureInfo.InvariantCulture);
            SessionState.SetString(KeyOut, output);
            SessionState.SetInt(KeyQuality, quality);
            SessionState.SetString(KeyViews, Environment.GetEnvironmentVariable("AAC_VIEWS") ?? "");
            SessionState.SetString(KeyHours, Environment.GetEnvironmentVariable("AAC_HOURS") ?? "13,22");
            SessionState.SetInt(KeyOriginal, QualitySettings.GetQualityLevel());
            SessionState.SetFloat(KeyStart, (float)EditorApplication.timeSinceStartup);
            SessionState.SetInt(KeyCode, 1);
            SessionState.SetBool(KeyLeaving, false);
            File.WriteAllText(Path.Combine(output, "buildings_shots.txt"), "# Test drive building shots, " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                                                                         + ", quality " + quality + " (" + QualitySettings.names[quality] + ")\n");
            EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            if (QualitySettings.GetQualityLevel() != quality) QualitySettings.SetQualityLevel(quality, true);
            AssetDatabase.DisallowAutoRefresh();
            SessionState.SetBool(KeyActive, true);
            EditorApplication.update -= ShotTick;
            EditorApplication.update += ShotTick;
            EditorApplication.isPlaying = true;
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            EditorApplication.Exit(1);
        }
    }

    [InitializeOnLoadMethod]
    private static void ResumeShots()
    {
        if (!SessionState.GetBool(KeyActive, false)) return;
        EditorApplication.update -= ShotTick;
        EditorApplication.update += ShotTick;
    }

    private static void ShotLine(string text)
    {
        Debug.Log(ShotsPrefix + text);
        try { File.AppendAllText(Path.Combine(SessionState.GetString(KeyOut, "."), "buildings_shots.txt"), text + "\n"); }
        catch (Exception e) { Debug.LogException(e); }
    }

    private static void ShotTick()
    {
        if (!SessionState.GetBool(KeyActive, false))
        {
            EditorApplication.update -= ShotTick;
            return;
        }
        float elapsed = (float)(EditorApplication.timeSinceStartup - SessionState.GetFloat(KeyStart, 0f));
        if (SessionState.GetBool(KeyLeaving, false))
        {
            if (EditorApplication.isPlaying && elapsed < Timeout + 60f) return;
            SessionState.SetBool(KeyActive, false);
            EditorApplication.update -= ShotTick;
            int original = SessionState.GetInt(KeyOriginal, -1);
            if (original >= 0 && QualitySettings.GetQualityLevel() != original) QualitySettings.SetQualityLevel(original, true);
            int code = SessionState.GetInt(KeyCode, 1);
            Debug.Log(ShotsPrefix + "exit " + code);
            EditorApplication.Exit(code);
            return;
        }
        if (elapsed > Timeout)
        {
            ShotLine("FAIL timeout");
            Leave(1);
            return;
        }
        if (!EditorApplication.isPlaying) return;
        if (!shotLocked)
        {
            shotLocked = true;
            EditorApplication.LockReloadAssemblies();
            Application.logMessageReceived += OnLog;
        }
        try
        {
            if (shotRun == null) shotRun = ShotSequence();
            if (!shotRun.MoveNext())
            {
                shotRun = null;
                Leave(SessionState.GetInt(KeyCode, 1));
            }
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            ShotLine("FAIL " + e.GetType().Name + ": " + e.Message);
            shotRun = null;
            Leave(1);
        }
    }

    private static void Leave(int code)
    {
        SessionState.SetInt(KeyCode, code);
        SessionState.SetBool(KeyLeaving, true);
        Application.logMessageReceived -= OnLog;
        if (shotLocked) EditorApplication.UnlockReloadAssemblies();
        shotLocked = false;
        if (EditorApplication.isPlaying) EditorApplication.isPlaying = false;
    }

    private static int exceptions;

    private static void OnLog(string condition, string stack, LogType type)
    {
        if (condition.StartsWith("[Test Drive] Facade kit", StringComparison.Ordinal) || condition.StartsWith("[Test Drive] Kit facades", StringComparison.Ordinal) || condition.StartsWith("[Test Drive] Buildings", StringComparison.Ordinal)
            || condition.StartsWith("[Test Drive] Grass", StringComparison.Ordinal))
            ShotLine("LOG " + condition);
        if (type == LogType.Exception)
        {
            exceptions++;
            if (exceptions <= 3) ShotLine("EXCEPTION " + condition.Replace('\n', ' '));
        }
    }

    private delegate void Pose(out Vector3 position, out Vector3 lookAt);

    private static IEnumerator ShotSequence()
    {
        string output = SessionState.GetString(KeyOut, ".");
        string views = SessionState.GetString(KeyViews, "");
        float end = Time.realtimeSinceStartup + 120f;
        while ((TestDriveManager.Instance == null || GameObject.Find("City Expansion") == null) && Time.realtimeSinceStartup < end) yield return null;
        TestDriveManager manager = TestDriveManager.Instance;
        if (manager == null || GameObject.Find("City Expansion") == null)
        {
            ShotLine("FAIL no city within 120 s");
            SessionState.SetInt(KeyCode, 1);
            yield break;
        }
        for (int i = 0; i < 30; i++) yield return null;
        var world = typeof(TestDriveManager).GetField("world", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(manager) as TestDriveDayNight;
        ShotLine("quality " + QualitySettings.GetQualityLevel() + " (" + QualitySettings.names[QualitySettings.GetQualityLevel()] + "), quest path " + TestDriveCity.IsQuest
                 + ", graphics " + SystemInfo.graphicsDeviceType + ", day/night " + (world != null));

        // The camera: tagged MainCamera (the others lose the tag) so the walk-in shops open around it.
        foreach (Camera other in Object.FindObjectsByType<Camera>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            if (other.CompareTag("MainCamera")) other.tag = "Untagged";
        var go = new GameObject("Building Shot Camera") { tag = "MainCamera" };
        Camera cam = go.AddComponent<Camera>();
        cam.fieldOfView = 60f;
        cam.nearClipPlane = 0.1f;
        cam.farClipPlane = 2000f;
        cam.allowHDR = true;
        cam.allowMSAA = true;
        cam.enabled = false;
        UniversalAdditionalCameraData data = cam.GetUniversalAdditionalCameraData();
        data.renderPostProcessing = true;
        data.antialiasing = AntialiasingMode.None;
        var target = new RenderTexture(Width * 2, Height * 2, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { antiAliasing = 4 };
        var small = new RenderTexture(Width, Height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        target.Create();
        small.Create();

        var list = new List<KeyValuePair<string, Pose>>
        {
            new KeyValuePair<string, Pose>("r1_roofs_avenue", (out Vector3 p, out Vector3 l) => { p = new Vector3(186f, 34f, 34f); l = new Vector3(226f, 14f, 84f); }),
            new KeyValuePair<string, Pose>("r2_roofs_scene", (out Vector3 p, out Vector3 l) => { p = new Vector3(70f, 40f, -30f); l = new Vector3(98f, 14f, -76f); }),
            new KeyValuePair<string, Pose>("r3_roofs_ocean", (out Vector3 p, out Vector3 l) => { p = new Vector3(-150f, 30f, -132f); l = new Vector3(-200f, 10f, -95f); }),
            new KeyValuePair<string, Pose>("t1_tower", TowerPose),
            new KeyValuePair<string, Pose>("b1_balconies", BalconyPose),
            new KeyValuePair<string, Pose>("f1_facade", (out Vector3 p, out Vector3 l) => { p = new Vector3(176f, 1.7f, 58f); l = new Vector3(196f, 9f, 74f); }),
            new KeyValuePair<string, Pose>("g1_grazing", (out Vector3 p, out Vector3 l) => { p = new Vector3(150f, 5f, 65f); l = new Vector3(240f, 10f, 72.4f); }),
            new KeyValuePair<string, Pose>("s1_shop", (out Vector3 p, out Vector3 l) => { p = new Vector3(108f, 1.7f, 39f); l = new Vector3(124f, 7f, 37f); }),
            new KeyValuePair<string, Pose>("v1_verge", (out Vector3 p, out Vector3 l) => { p = new Vector3(170f, 1.3f, 63.5f); l = new Vector3(186f, 0f, 68.3f); }),
            new KeyValuePair<string, Pose>("v2_junction", (out Vector3 p, out Vector3 l) => { p = new Vector3(84f, 9f, 48f); l = new Vector3(96f, 0f, 60f); }),
            // Kit facade checks (TestDriveKitFacades): the look shots' seat and street views, a close and a high view.
            new KeyValuePair<string, Pose>("k01_driver", (out Vector3 p, out Vector3 l) => { p = new Vector3(-109.975f, 1.126f, 58.511f); l = p + new Vector3(1f, -0.002f, 0f); }),
            new KeyValuePair<string, Pose>("k04_street", (out Vector3 p, out Vector3 l) => { p = new Vector3(128f, 1.65f, 55.6f); l = p + new Vector3(0.939f, 0.107f, 0.328f); }),
            new KeyValuePair<string, Pose>("k09_avenue", (out Vector3 p, out Vector3 l) => { p = new Vector3(165.2f, 1.13f, 58.5f); l = p + new Vector3(1f, 0f, 0f); }),
            new KeyValuePair<string, Pose>("k10_facade", (out Vector3 p, out Vector3 l) => { p = new Vector3(176f, 1.7f, 58f); l = new Vector3(196f, 9f, 74f); }),
            new KeyValuePair<string, Pose>("k11_shopfront", (out Vector3 p, out Vector3 l) => { p = new Vector3(108f, 1.7f, 39f); l = new Vector3(124f, 7f, 37f); }),
            new KeyValuePair<string, Pose>("k12_roofs", (out Vector3 p, out Vector3 l) => { p = new Vector3(186f, 34f, 34f); l = new Vector3(226f, 14f, 84f); }),
            new KeyValuePair<string, Pose>("k20_close", KitClosePose),
            new KeyValuePair<string, Pose>("k21_corner", KitCornerPose),
            new KeyValuePair<string, Pose>("k22_fire_escape", KitFireEscapePose),
        };
        // The time of day only applies while it runs (a drive switches it on); run it without the drive.
        if (world != null) world.SetRunning(true);
        var hours = new List<float>();
        foreach (string h in SessionState.GetString(KeyHours, "13,22").Split(','))
            if (float.TryParse(h.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float hv)) hours.Add(hv);
        int written = 0, wanted = 0;
        foreach (float hour in hours)
        {
            if (world != null)
            {
                world.SetHour(hour);
                world.enabled = false;
                ShotLine("hour " + hour.ToString("0.#", CultureInfo.InvariantCulture) + ": daylight " + world.Daylight.ToString("0.##", CultureInfo.InvariantCulture)
                         + ", _TestDriveWindowLit " + Shader.GetGlobalFloat("_TestDriveWindowLit").ToString("0.##", CultureInfo.InvariantCulture));
            }
            for (int i = 0; i < 20; i++) yield return null;
            foreach (KeyValuePair<string, Pose> view in list)
            {
                if (!Wanted(view.Key, views)) continue;
                wanted++;
                view.Value(out Vector3 position, out Vector3 lookAt);
                go.transform.SetPositionAndRotation(position, Quaternion.LookRotation(lookAt - position, Vector3.up));
                // Let the shops near the camera open (they check every 0.4 s) and the streaming settle.
                float until = Time.realtimeSinceStartup + 1.5f;
                while (Time.realtimeSinceStartup < until) yield return null;
                string file = view.Key + "_" + (hour < 18f && hour > 6f ? "day" : "night") + ".png";
                cam.targetTexture = target;
                cam.aspect = (float)Width / Height;
                cam.Render();
                cam.targetTexture = null;
                Graphics.Blit(target, small);
                RenderTexture previous = RenderTexture.active;
                RenderTexture.active = small;
                var image = new Texture2D(Width, Height, TextureFormat.RGB24, false);
                image.ReadPixels(new Rect(0, 0, Width, Height), 0, 0, false);
                image.Apply(false);
                RenderTexture.active = previous;
                Color32[] px = image.GetPixels32();
                double sum = 0;
                int nan = 0;
                for (int k = 0; k < px.Length; k++)
                {
                    sum += 0.2126 * px[k].r + 0.7152 * px[k].g + 0.0722 * px[k].b;
                    if (px[k].r == 255 && px[k].g == 0 && px[k].b == 255) nan++;
                }
                File.WriteAllBytes(Path.Combine(output, file), image.EncodeToPNG());
                Object.Destroy(image);
                written++;
                ShotLine("shot " + file + ": camera " + position + " looking at " + lookAt + ", mean luminance " + (sum / (px.Length * 255.0)).ToString("0.000", CultureInfo.InvariantCulture)
                         + (nan > 0 ? ", MAGENTA PIXELS " + nan : ""));
            }
        }
        target.Release();
        small.Release();
        ShotLine("FILES " + written + " of " + wanted + ", exceptions " + exceptions);
        SessionState.SetInt(KeyCode, written == wanted && exceptions == 0 ? 0 : 1);
        ShotLine(written == wanted && exceptions == 0 ? "RESULT PASS" : "RESULT FAIL");
    }

    private static bool Wanted(string view, string views)
    {
        if (string.IsNullOrWhiteSpace(views)) return true;
        foreach (string part in views.Split(',', ';', ' '))
            if (part.Trim().Length > 0 && view.StartsWith(part.Trim(), StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>Close to the front of the first skinned brick building (else any skinned one), slightly from the side.</summary>
    private static void KitClosePose(out Vector3 position, out Vector3 lookAt) => KitPose(false, out position, out lookAt);

    /// <summary>At the exposed corner of a skinned scene building, from the street.</summary>
    private static void KitCornerPose(out Vector3 position, out Vector3 lookAt) => KitPose(true, out position, out lookAt);

    /// <summary>Diagonally in front of the side of a building with a kit fire escape (PC only; else the close view).</summary>
    private static void KitFireEscapePose(out Vector3 position, out Vector3 lookAt)
    {
        foreach (KeyValuePair<Transform, TestDriveKitFacades.Skin> pair in TestDriveKitFacades.Skinned)
        {
            if (pair.Key == null || pair.Value.fireEscape == 0) continue;
            Transform m = pair.Key.Find("Facade Mass");
            if (m == null) continue;
            float side = pair.Value.fireEscape, w = m.localScale.x, d = m.localScale.z, h = m.localScale.y;
            Vector3 c = m.localPosition;
            position = pair.Key.TransformPoint(new Vector3(c.x + side * (w * 0.5f + 9f), 0f, c.z + d * 0.5f + 7f));
            position.y = pair.Key.position.y + 3.5f;
            lookAt = pair.Key.TransformPoint(new Vector3(c.x + side * w * 0.5f, h * 0.45f, c.z + d * 0.5f - 2.5f));
            ShotLine("kit fire escape on " + pair.Key.name + " at " + pair.Key.position + ", side " + side);
            return;
        }
        KitPose(false, out position, out lookAt);
    }

    private static void KitPose(bool corner, out Vector3 position, out Vector3 lookAt)
    {
        Transform best = null;
        foreach (KeyValuePair<Transform, TestDriveKitFacades.Skin> pair in TestDriveKitFacades.Skinned)
        {
            if (pair.Key == null) continue;
            bool scene = !pair.Key.IsChildOf(GameObject.Find("City Expansion").transform);
            if (corner ? scene && (pair.Value.left || pair.Value.right) : pair.Value.typology == TestDriveCity.Typology.KitBrick && !scene) { best = pair.Key; break; }
            if (best == null) best = pair.Key;
        }
        if (best == null)
        {
            position = new Vector3(176f, 1.7f, 58f);
            lookAt = new Vector3(196f, 9f, 74f);
            ShotLine("kit pose: no skinned building");
            return;
        }
        Transform m = best.Find("Facade Mass");
        float w = m.localScale.x, d = m.localScale.z;
        Vector3 c = m.localPosition;
        if (corner)
        {
            position = best.TransformPoint(new Vector3(c.x + w * 0.5f + 11f, 0f, c.z + d * 0.5f + 5f));
            position.y = best.position.y + 1.7f;
            lookAt = best.TransformPoint(new Vector3(c.x + w * 0.5f, m.localScale.y * 0.5f, c.z + d * 0.5f));
        }
        else
        {
            position = best.TransformPoint(new Vector3(c.x - w * 0.25f, 0f, c.z + d * 0.5f + 7f));
            position.y = best.position.y + 1.7f;
            lookAt = best.TransformPoint(new Vector3(c.x + w * 0.1f, 7f, c.z + d * 0.5f));
        }
        ShotLine("kit " + (corner ? "corner" : "close") + " on " + best.name + " at " + best.position);
    }

    /// <summary>Across the street from the tallest generated office.</summary>
    private static void TowerPose(out Vector3 position, out Vector3 lookAt)
    {
        Transform best = null;
        float tallest = 0f;
        foreach (KeyValuePair<Transform, string> pair in TestDriveCity.BuildingKinds)
        {
            if (pair.Key == null || pair.Value != "office") continue;
            Transform mass = pair.Key.Find("Facade Mass");
            if (mass == null || mass.localScale.y <= tallest) continue;
            tallest = mass.localScale.y;
            best = pair.Key;
        }
        if (best == null)
        {
            position = new Vector3(176f, 1.7f, 58f);
            lookAt = new Vector3(196f, 9f, 74f);
            return;
        }
        Transform m = best.Find("Facade Mass");
        Vector3 front = best.TransformPoint(new Vector3(0f, 0f, m.localScale.z * 0.5f));
        position = front + best.forward * 12f + best.right * 24f;
        position.y = 1.7f;
        lookAt = best.TransformPoint(new Vector3(0f, tallest * 0.45f, m.localScale.z * 0.5f));
        ShotLine("tower " + best.name + " at " + best.position + ", " + tallest.ToString("0.#", CultureInfo.InvariantCulture) + " m");
    }

    /// <summary>Raised, in front of the first generated block with balconies.</summary>
    private static void BalconyPose(out Vector3 position, out Vector3 lookAt)
    {
        foreach (KeyValuePair<Transform, string> pair in TestDriveCity.BuildingKinds)
        {
            if (pair.Key == null) continue;
            bool balconies = false;
            foreach (Transform child in pair.Key)
                if (child.name.StartsWith("Facade Kit", StringComparison.Ordinal) && child.name.Contains("Balcony")) balconies = true;
            if (!balconies) continue;
            Transform m = pair.Key.Find("Facade Mass");
            Vector3 front = pair.Key.TransformPoint(new Vector3(0f, 0f, m.localScale.z * 0.5f));
            position = front + pair.Key.forward * 16f - pair.Key.right * 8f;
            position.y = 6f;
            lookAt = pair.Key.TransformPoint(new Vector3(0f, m.localScale.y * 0.55f, m.localScale.z * 0.5f));
            ShotLine("balconies on " + pair.Key.name + " at " + pair.Key.position);
            return;
        }
        position = new Vector3(186f, 6f, 50f);
        lookAt = new Vector3(200f, 10f, 74f);
        ShotLine("balconies: none found");
    }
}
#endif
