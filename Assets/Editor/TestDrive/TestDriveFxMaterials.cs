using System;
using System.Collections.Generic;
using System.Text;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEditor.Rendering.Universal.ShaderGUI;
using UnityEngine;
using UnityEngine.Rendering.Universal;

/// <summary>
/// Writes the two particle materials the test drive's crash effects copy at run time
/// (<see cref="TestDriveCrashFx"/>): <c>Assets/Resources/TestDrive/Fx/CrashSparks.mat</c> (URP Particles Unlit,
/// transparent, additive) and <c>CrashSmoke.mat</c> (the same shader, alpha blended). Being assets in Resources, they
/// keep the particle shader's variants in player builds, which materials made only at run time would lose. Soft
/// particles stay off: neither render pipeline asset keeps a camera depth texture. The textures are generated at run
/// time, so the assets carry none.
/// Batch: Unity -batchmode -projectPath PROJECT -executeMethod TestDriveFxMaterials.Run
/// </summary>
public static class TestDriveFxMaterials
{
    private const string Folder = "Assets/Resources/TestDrive/Fx";

    [MenuItem("Aurelle/Test Drive/Write Crash Particle Materials")]
    public static void Write()
    {
        EnsureFolder(Folder);
        Make("CrashSparks", true);
        Make("CrashSmoke", false);
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        Debug.Log("[Test Drive] Crash particle materials written to " + Folder);
    }

    public static void Run()
    {
        int code = 0;
        try { Write(); }
        catch (Exception e)
        {
            Debug.LogException(e);
            code = 1;
        }
        if (Application.isBatchMode) EditorApplication.Exit(code);
    }

    private static void Make(string name, bool additive)
    {
        Shader shader = Shader.Find("Universal Render Pipeline/Particles/Unlit");
        if (shader == null) throw new InvalidOperationException("Universal Render Pipeline/Particles/Unlit is not available.");
        string path = Folder + "/" + name + ".mat";
        Material mat = AssetDatabase.LoadAssetAtPath<Material>(path);
        bool created = mat == null;
        if (created) mat = new Material(shader);
        else mat.shader = shader;
        mat.name = name;
        mat.SetTexture("_BaseMap", null);
        mat.SetColor("_BaseColor", Color.white);
        mat.SetFloat("_Surface", 1f);                         // transparent
        mat.SetFloat("_Blend", additive ? 2f : 0f);           // additive : alpha
        mat.SetFloat("_ColorMode", 0f);                       // particle colour multiplies
        mat.SetFloat("_SoftParticlesEnabled", 0f);
        mat.SetFloat("_CameraFadingEnabled", 0f);
        mat.SetFloat("_DistortionEnabled", 0f);
        mat.SetFloat("_FlipbookBlending", 0f);
        mat.SetFloat("_Cull", 0f);                            // both faces (the chips are cubes, sparks are billboards)
        mat.SetFloat("_ZWrite", 0f);
        BaseShaderGUI.SetupMaterialBlendMode(mat);
        ParticleGUI.SetMaterialKeywords(mat);
        mat.enableInstancing = true;
        if (created) AssetDatabase.CreateAsset(mat, path);
        else EditorUtility.SetDirty(mat);
    }

    private static void EnsureFolder(string folder)
    {
        if (AssetDatabase.IsValidFolder(folder)) return;
        string parent = Path.GetDirectoryName(folder)?.Replace('\\', '/');
        if (!string.IsNullOrEmpty(parent) && !AssetDatabase.IsValidFolder(parent)) EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, Path.GetFileName(folder));
    }
}

/// <summary>
/// Bench for the cars' low beams, in an empty scene (no play mode): two cookie spots exactly as the test car's lamp
/// step builds them (<see cref="TestDriveLamps"/>, <see cref="TestDriveLampCookie.LowBeam"/>) at 0.63 m, 1.16 m apart,
/// over a flat road with a wall 9 m ahead and a pole. Writes beam_wall.png (the wall and road from behind the lamps),
/// beam_road.png (the road without the wall, from above and behind), beam_top.png (straight down) and beam_bench.txt:
/// the road illuminance at 5, 10 and 20 m and the cut-off height on the wall left and right of the car, read from
/// linear renders of white surfaces. It checks the cookie's orientation, the cut-off and step-up, the absence of a round
/// blob and of Forward+ tile steps, and the soft pole shadows, without the city around it.
/// Batch: AAC_OUT=DIR AAC_QUALITY=5 Unity -batchmode -projectPath PROJECT -executeMethod TestDriveLampBench.Run
/// </summary>
public static class TestDriveLampBench
{
    private static int W = 1280, H = 720, Msaa = 1;

    public static void Run()
    {
        int code = 0;
        int previousQuality = QualitySettings.GetQualityLevel();
        try
        {
            string output = Environment.GetEnvironmentVariable("AAC_OUT");
            if (string.IsNullOrEmpty(output)) output = Path.Combine(Path.GetDirectoryName(Application.dataPath), "AAC_Out", "lampbench");
            Directory.CreateDirectory(output);
            string q = Environment.GetEnvironmentVariable("AAC_QUALITY");
            int quality = string.IsNullOrEmpty(q) ? 5 : int.Parse(q);
            QualitySettings.SetQualityLevel(quality, true);
            code = Bench(output, quality);
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            code = 1;
        }
        finally
        {
            QualitySettings.SetQualityLevel(previousQuality, true);
        }
        Debug.Log("[Test Drive Lamp Bench] exit " + code);
        if (Application.isBatchMode) EditorApplication.Exit(code);
    }

    private static int Bench(string output, int quality)
    {
        UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
            UnityEditor.SceneManagement.NewSceneMode.Single);
        RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
        RenderSettings.ambientLight = Color.black;
        RenderSettings.ambientIntensity = 0f;
        RenderSettings.skybox = null;
        RenderSettings.fog = false;
        RenderSettings.reflectionIntensity = 0f;

        Shader lit = Shader.Find("Universal Render Pipeline/Lit");
        var surface = new Material(lit) { name = "Bench Surface" };
        surface.SetFloat("_Smoothness", 0.15f);
        surface.SetFloat("_Metallic", 0f);
        surface.SetFloat("_EnvironmentReflections", 0f);
        surface.SetFloat("_SpecularHighlights", 0f);
        surface.EnableKeyword("_ENVIRONMENTREFLECTIONS_OFF");
        surface.EnableKeyword("_SPECULARHIGHLIGHTS_OFF");

        GameObject ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
        ground.transform.position = new Vector3(0f, 0f, 25f);
        ground.transform.localScale = new Vector3(8f, 1f, 8f);
        GameObject wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
        wall.transform.position = new Vector3(0f, 3f, 9.1f);
        wall.transform.localScale = new Vector3(24f, 6f, 0.2f);
        GameObject pole = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        pole.transform.position = new Vector3(1.8f, 1.5f, 5f);
        pole.transform.localScale = new Vector3(0.14f, 1.5f, 0.14f);
        foreach (GameObject go in new[] { ground, wall, pole }) go.GetComponent<MeshRenderer>().sharedMaterial = surface;

        // The lamps as TestDriveLamps.BuildHeadlights makes them (desktop), or the merged Quest lamp.
        bool questPath = quality <= 1;
        Texture2D cookie = TestDriveLampCookie.LowBeam(256, 100f);
        Color colour = TestDriveLamps.Cct(5700f);
        var lamps = new List<Light>();
        Vector3[] at = questPath ? new[] { new Vector3(0f, 0.63f, 0.08f) } : new[] { new Vector3(-0.58f, 0.63f, 0.08f), new Vector3(0.58f, 0.63f, 0.08f) };
        foreach (Vector3 p in at)
        {
            var go = new GameObject("Bench Low Beam");
            go.transform.position = p;
            Light l = go.AddComponent<Light>();
            l.type = LightType.Spot;
            l.spotAngle = 100f;
            l.innerSpotAngle = 96f;
            l.range = 100f;
            l.cookie = cookie;
            l.color = colour;
            l.intensity = questPath ? 5000f : 2500f;
            l.renderMode = LightRenderMode.ForcePixel;
            if (!questPath)
            {
                l.shadows = LightShadows.Soft;
                l.shadowStrength = 0.9f;
                l.shadowNearPlane = 0.25f;
                l.shadowBias = 0.03f;
                l.shadowNormalBias = 0.4f;
                var data = l.GetUniversalAdditionalLightData();
                data.usePipelineSettings = false;
                data.softShadowQuality = UnityEngine.Rendering.Universal.SoftShadowQuality.Medium;
            }
            lamps.Add(l);
        }

        var camGo = new GameObject("Bench Camera");
        Camera cam = camGo.AddComponent<Camera>();
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = Color.black;
        cam.nearClipPlane = 0.05f;
        cam.farClipPlane = 200f;
        var camData = cam.GetUniversalAdditionalCameraData();
        camData.renderPostProcessing = false;
        camData.antialiasing = UnityEngine.Rendering.Universal.AntialiasingMode.None;

        var report = new StringBuilder();
        report.AppendLine("quality " + quality + " " + QualitySettings.names[quality] + ", pipeline " +
                          (QualitySettings.renderPipeline != null ? QualitySettings.renderPipeline.name : "default") + ", lamps " + lamps.Count +
                          ", cookie " + cookie.width + " at 100 deg");

        // Pictures: grey surfaces (albedo 0.3).
        surface.SetColor("_BaseColor", new Color(0.3f, 0.3f, 0.3f, 1f));
        Pose(cam, new Vector3(-0.6f, 1.5f, -2.2f), new Vector3(0.3f, 0.7f, 9f), 62f, false, 0f);
        Save(cam, Path.Combine(output, "beam_wall.png"));
        wall.SetActive(false);
        Pose(cam, new Vector3(0f, 7f, -7f), new Vector3(0f, 0f, 16f), 60f, false, 0f);
        Save(cam, Path.Combine(output, "beam_road.png"));
        Pose(cam, new Vector3(0f, 40f, 16f), new Vector3(0f, 0f, 16.001f), 60f, true, 18f);
        cam.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
        Save(cam, Path.Combine(output, "beam_top.png"));

        // Measurements: white surfaces, linear float render, no post.
        surface.SetColor("_BaseColor", Color.white);
        float[] top = Linear(cam);   // still the top view: x -32..32 m, z 16 -/+ 18 m
        float halfW = 18f * W / H;
        foreach (float z in new[] { 2f, 5f, 10f, 20f, 30f })
        {
            report.Append("road E at z " + z.ToString("0") + " m:");
            foreach (float x in new[] { -6f, -3f, 0f, 3f, 6f })
            {
                int px = Mathf.RoundToInt((x / halfW * 0.5f + 0.5f) * W);
                int py = Mathf.RoundToInt(((z - 16f) / 18f * 0.5f + 0.5f) * H);
                report.Append(" x" + x.ToString("+0;-0;0") + " " + Sample(top, px, py).ToString("0.000"));
            }
            report.AppendLine();
        }

        // The wall seen straight on (orthographic): the cut-off height per column.
        wall.SetActive(true);
        Pose(cam, new Vector3(0f, 1.5f, 0.5f), new Vector3(0f, 1.5f, 9f), 60f, true, 2.5f);
        float[] face = Linear(cam);
        float halfWall = 2.5f * W / H;
        float peak = 0f;
        for (int i = 0; i < face.Length; i++) peak = Mathf.Max(peak, face[i]);
        report.AppendLine("wall peak E " + peak.ToString("0.000"));
        foreach (float x in new[] { -4f, -2f, -1f, 0f, 1f, 2f, 3f, 4f })
        {
            int px = Mathf.RoundToInt((x / halfWall * 0.5f + 0.5f) * W);
            float colPeak = 0f;
            for (int y = 0; y < H; y++) colPeak = Mathf.Max(colPeak, Sample(face, px, y));
            int edge = -1;
            for (int y = H - 1; y >= 0; y--)
                if (Sample(face, px, y) >= 0.5f * colPeak) { edge = y; break; }
            float height = 1.5f + ((edge + 0.5f) / H * 2f - 1f) * 2.5f;
            float above = Sample(face, px, Mathf.Clamp(edge + Mathf.RoundToInt(0.4f / 5f * H), 0, H - 1));
            report.AppendLine("wall x " + x.ToString("+0;-0;0") + " m: column peak " + colPeak.ToString("0.000") + ", half-peak top edge at " +
                              height.ToString("0.00") + " m, 0.4 m above it " + above.ToString("0.000"));
        }
        Pose(cam, new Vector3(0f, 1.5f, 0.5f), new Vector3(0f, 1.5f, 9f), 60f, true, 2.5f);
        surface.SetColor("_BaseColor", new Color(0.3f, 0.3f, 0.3f, 1f));
        Save(cam, Path.Combine(output, "beam_face.png"));

        File.WriteAllText(Path.Combine(output, "beam_bench.txt"), report.ToString());
        Debug.Log("[Test Drive Lamp Bench]\n" + report);
        return 0;
    }

    /// <summary>
    /// The rear road light against URP's light culling: a spot behind a car pointing back and down, seen by cameras
    /// near or inside its range (the chase camera, the rear close-up, a high three-quarter view) and from far away.
    /// Per configuration (spot angle, pitch, range) and camera it reads the rendered road at points behind the lamp and
    /// beside it and compares them with the analytic illuminance; a culled light reads near 0 where it should be bright.
    /// Writes rear_*.png and rear_bench.txt. Batch: AAC_OUT=DIR Unity ... -executeMethod TestDriveLampBench.RunRear
    /// </summary>
    public static void RunRear()
    {
        int code = 0;
        try
        {
            string output = Environment.GetEnvironmentVariable("AAC_OUT");
            if (string.IsNullOrEmpty(output)) output = Path.Combine(Path.GetDirectoryName(Application.dataPath), "AAC_Out", "lampbench");
            Directory.CreateDirectory(output);
            string q = Environment.GetEnvironmentVariable("AAC_QUALITY");
            QualitySettings.SetQualityLevel(string.IsNullOrEmpty(q) ? 5 : int.Parse(q), true);
            code = RearBench(output);
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            code = 1;
        }
        Debug.Log("[Test Drive Lamp Bench] rear exit " + code);
        if (Application.isBatchMode) EditorApplication.Exit(code);
    }

    private static int RearBench(string output)
    {
        UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
            UnityEditor.SceneManagement.NewSceneMode.Single);
        RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
        RenderSettings.ambientLight = Color.black;
        RenderSettings.skybox = null;
        RenderSettings.fog = false;
        RenderSettings.reflectionIntensity = 0f;
        Shader lit = Shader.Find("Universal Render Pipeline/Lit");
        var surface = new Material(lit) { name = "Bench Surface" };
        surface.SetFloat("_Smoothness", 0f);
        surface.SetFloat("_EnvironmentReflections", 0f);
        surface.SetFloat("_SpecularHighlights", 0f);
        surface.EnableKeyword("_ENVIRONMENTREFLECTIONS_OFF");
        surface.EnableKeyword("_SPECULARHIGHLIGHTS_OFF");
        surface.SetColor("_BaseColor", Color.white);
        GameObject ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
        ground.transform.localScale = new Vector3(6f, 1f, 6f);
        ground.GetComponent<MeshRenderer>().sharedMaterial = surface;
        // A car-sized block ahead of the lamp, so the views look like the game's.
        GameObject car = GameObject.CreatePrimitive(PrimitiveType.Cube);
        car.transform.position = new Vector3(0f, 0.75f, 0f);
        car.transform.localScale = new Vector3(1.9f, 1.4f, 4.7f);
        var carMaterial = new Material(lit);
        carMaterial.SetColor("_BaseColor", new Color(0.05f, 0.05f, 0.05f));
        car.GetComponent<MeshRenderer>().sharedMaterial = carMaterial;
        // Some other lights in view, as in the city.
        for (int i = 0; i < 12; i++)
        {
            var other = new GameObject("Other " + i).AddComponent<Light>();
            other.type = LightType.Point;
            other.range = 6f;
            other.intensity = 0.0001f;
            other.transform.position = new Vector3((i % 4 - 1.5f) * 12f, 5f, (i / 4 - 1f) * 15f);
        }

        var lampGo = new GameObject("Rear Lamp Light");
        Light lamp = lampGo.AddComponent<Light>();
        lamp.type = LightType.Spot;
        lamp.color = Color.white;
        lamp.shadows = LightShadows.None;
        lamp.renderMode = LightRenderMode.Auto;
        Vector3 lampPos = new Vector3(0f, 0.74f, -2.5f);

        var camGo = new GameObject("Bench Camera");
        Camera cam = camGo.AddComponent<Camera>();
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = Color.black;
        cam.nearClipPlane = 0.05f;
        cam.farClipPlane = 300f;
        var camData = cam.GetUniversalAdditionalCameraData();
        camData.renderPostProcessing = false;
        camData.antialiasing = UnityEngine.Rendering.Universal.AntialiasingMode.None;

        // Cameras in car space (nose +Z), as the look shots place them: chase, rear close-up, high three-quarter, far.
        var cams = new (string name, Vector3 pos, Vector3 look, float fov)[]
        {
            ("chase", new Vector3(0f, 2.06f, -6.65f), new Vector3(0f, -0.117f, 0.993f), 60f),
            ("close", new Vector3(-0.6f, 0.97f, -4.9f), new Vector3(0.225f, -0.058f, 0.973f), 60f),
            ("quarter", new Vector3(-1.8f, 2.37f, -6.0f), new Vector3(0.118f, -0.107f, 0.987f), 60f),
            ("far", new Vector3(0f, 9f, -16f), new Vector3(0f, -0.62f, 0.78f), 40f),
        };
        // Configurations: full spot angle, inner angle, pitch down, range.
        var configs = new (float angle, float inner, float pitch, float range)[]
        {
            (100f, 60f, 35f, 5f), (100f, 60f, 35f, 3f), (80f, 50f, 50f, 4f), (70f, 40f, 60f, 4f), (70f, 40f, 60f, 2.5f), (60f, 30f, 62f, 3.5f), (90f, 50f, 45f, 2.5f)
        };
        var probes = new[] { new Vector3(0f, 0f, -2.9f), new Vector3(0f, 0f, -3.5f), new Vector3(0.5f, 0f, -3.2f), new Vector3(-1.4f, 0f, -3.0f), new Vector3(0f, 0f, -4.5f) };

        var report = new StringBuilder();
        report.AppendLine("quality " + QualitySettings.GetQualityLevel() + ", pipeline " + (QualitySettings.renderPipeline != null ? QualitySettings.renderPipeline.name : "default") +
                          "; probes (x, z) behind the lamp at z -2.5: " + string.Join(" ", Array.ConvertAll(probes, p => "(" + p.x + "," + p.z + ")")));
        int index = 0;
        foreach (int setup in new[] { 0, 1 })
        {
        // 0: 1280 x 720, no MSAA, no post; 1: as the look shots render (3840 x 2160, 4x MSAA, post-processing).
        W = setup == 0 ? 1280 : 3840;
        H = setup == 0 ? 720 : 2160;
        Msaa = setup == 0 ? 1 : 4;
        camData.renderPostProcessing = setup == 1;
        report.AppendLine("render " + W + " x " + H + ", MSAA " + Msaa + ", post " + (setup == 1));
        foreach (var c in configs)
        {
            lamp.spotAngle = c.angle;
            lamp.innerSpotAngle = c.inner;
            lamp.range = c.range;
            lamp.intensity = 2f;
            lampGo.transform.SetPositionAndRotation(lampPos, Quaternion.Euler(c.pitch, 180f, 0f));
            foreach (var v in cams)
            {
                camGo.transform.SetPositionAndRotation(v.pos, Quaternion.LookRotation(v.look, Vector3.up));
                cam.fieldOfView = v.fov;
                cam.orthographic = false;
                float[] lum = Linear(cam);
                report.Append("angle " + c.angle + " pitch " + c.pitch + " range " + c.range + " cam " + v.name + ":");
                foreach (Vector3 p in probes)
                {
                    Vector3 s = cam.WorldToViewportPoint(p);
                    s.x *= W;
                    s.y *= H;
                    float got = s.z > 0f && s.x >= 0 && s.x < W && s.y >= 0 && s.y < H ? Sample(lum, Mathf.RoundToInt(s.x), Mathf.RoundToInt(s.y)) : -1f;
                    float want = Expected(lamp, p);   // URP Lit diffuse: albedo x E (no 1/pi)
                    report.Append(got < 0f ? " off-screen" : " " + got.ToString("0.000") + "/" + want.ToString("0.000"));
                }
                report.AppendLine();
                if (v.name != "far" || index == 0) Save(cam, Path.Combine(output, "rear_" + setup + "_" + index + "_" + v.name + ".png"));
            }
            index++;
        }
        index = 0;
        }
        W = 1280;
        H = 720;
        Msaa = 1;
        File.WriteAllText(Path.Combine(output, "rear_bench.txt"), report.ToString());
        Debug.Log("[Test Drive Lamp Bench] rear\n" + report);
        return 0;
    }

    /// <summary>
    /// The crash particles in an empty scene (edit mode, no physics): a car-sized block gets the crash effects
    /// (<see cref="TestDriveCrashFx"/>, as build step 700 adds them), a 40 km/h pole hit is fed to it, and the systems are
    /// stepped by hand. Writes fx_sparks_day/night.png (40 ms after the hit), fx_steam_day/night.png (engine health
    /// 0.6, 1.5 s later) and fx_smoke_night.png (health 0.2) at the given quality, and fx_bench.txt with particle counts.
    /// Batch: AAC_OUT=DIR AAC_QUALITY=5 Unity ... -executeMethod TestDriveLampBench.RunFx
    /// </summary>
    public static void RunFx()
    {
        int code = 0;
        int previousQuality = QualitySettings.GetQualityLevel();
        try
        {
            string output = Environment.GetEnvironmentVariable("AAC_OUT");
            if (string.IsNullOrEmpty(output)) output = Path.Combine(Path.GetDirectoryName(Application.dataPath), "AAC_Out", "lampbench");
            Directory.CreateDirectory(output);
            string q = Environment.GetEnvironmentVariable("AAC_QUALITY");
            QualitySettings.SetQualityLevel(string.IsNullOrEmpty(q) ? 5 : int.Parse(q), true);
            code = FxBench(output);
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            code = 1;
        }
        finally
        {
            QualitySettings.SetQualityLevel(previousQuality, true);
        }
        Debug.Log("[Test Drive Lamp Bench] fx exit " + code);
        if (Application.isBatchMode) EditorApplication.Exit(code);
    }

    private static int FxBench(string output)
    {
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
            UnityEditor.SceneManagement.NewSceneMode.Single);
        RenderSettings.skybox = null;
        RenderSettings.fog = false;
        RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
        Shader lit = Shader.Find("Universal Render Pipeline/Lit");
        var groundMat = new Material(lit);
        groundMat.SetColor("_BaseColor", new Color(0.18f, 0.18f, 0.19f));
        GameObject ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
        ground.transform.localScale = new Vector3(4f, 1f, 4f);
        ground.GetComponent<MeshRenderer>().sharedMaterial = groundMat;
        var bodyMat = new Material(lit);
        bodyMat.SetColor("_BaseColor", new Color(0.55f, 0.05f, 0.05f));
        var root = new GameObject("FX Car");
        GameObject body = GameObject.CreatePrimitive(PrimitiveType.Cube);
        body.transform.SetParent(root.transform, false);
        body.transform.localPosition = new Vector3(0f, 0.75f, 0f);
        body.transform.localScale = new Vector3(1.8f, 1.1f, 4.6f);
        body.GetComponent<MeshRenderer>().sharedMaterial = bodyMat;
        GameObject pole = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        pole.transform.position = new Vector3(0.4f, 2f, 2.45f);
        pole.transform.localScale = new Vector3(0.3f, 2f, 0.3f);
        pole.GetComponent<MeshRenderer>().sharedMaterial = groundMat;
        var sunGo = new GameObject("Sun");
        Light sun = sunGo.AddComponent<Light>();
        sun.type = LightType.Directional;
        sunGo.transform.rotation = Quaternion.Euler(40f, -30f, 0f);

        // Edit mode: the vehicle's Awake and OnEnable do not run, so a bare component carries the fields the effects read.
        TestDriveVehicle vehicle = root.AddComponent<TestDriveVehicle>();
        vehicle.HalfLength = 2.3f;
        vehicle.HalfWidth = 0.9f;
        vehicle.WheelRadius = 0.32f;
        FieldInfo health = typeof(TestDriveVehicle).GetField("<EngineHealth>k__BackingField", Any);
        var info = new TestDriveCarBuildInfo { Root = root.transform, Model = root.transform, Vehicle = vehicle, WheelRadius = 0.32f };
        TestDriveCrashFx.Attach(info);
        TestDriveCrashFx fx = root.GetComponent<TestDriveCrashFx>();
        MethodInfo onImpact = typeof(TestDriveCrashFx).GetMethod("OnImpact", Any);
        MethodInfo update = typeof(TestDriveCrashFx).GetMethod("Update", Any);
        ParticleSystem sparks = root.transform.Find("Crash Sparks")?.GetComponent<ParticleSystem>();
        ParticleSystem steam = root.transform.Find("Crash Steam")?.GetComponent<ParticleSystem>();
        ParticleSystem chips = root.transform.Find("Crash Chips")?.GetComponent<ParticleSystem>();
        if (fx == null || onImpact == null || update == null || sparks == null || steam == null || health == null)
            throw new InvalidOperationException("crash effects not built (fx " + (fx != null) + ", sparks " + (sparks != null) + ", steam " + (steam != null) + ")");

        var camGo = new GameObject("Bench Camera");
        Camera cam = camGo.AddComponent<Camera>();
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.nearClipPlane = 0.05f;
        cam.fieldOfView = 40f;
        cam.GetUniversalAdditionalCameraData().renderPostProcessing = true;
        // Front right, looking at the hit on the nose's right corner (sparks) and the bonnet (steam).
        Vector3 camPos = new Vector3(3.4f, 1.4f, 5.2f);
        camGo.transform.SetPositionAndRotation(camPos, Quaternion.LookRotation(new Vector3(0.3f, 0.9f, 2.0f) - camPos));

        var report = new StringBuilder();
        report.AppendLine("quality " + QualitySettings.GetQualityLevel() + " " + QualitySettings.names[QualitySettings.GetQualityLevel()] +
                          ", sparks max " + sparks.main.maxParticles + ", steam max " + steam.main.maxParticles + ", chips " + (chips != null));
        // A pole hit at 40 km/h on the right of the nose: direction into the car, the car sliding past it.
        var hit = new TestDriveCrashEvent
        {
            Car = root.transform,
            Vehicle = vehicle,
            Point = new Vector3(0.4f, 0.55f, 2.3f),
            Direction = new Vector3(0f, 0f, -1f),
            DeltaV = 9f,
            Slip = 3f,
            Class = TestDriveCrashClass.Pole
        };
        foreach (bool night in new[] { false, true })
        {
            sun.intensity = night ? 0.03f : 1.6f;
            RenderSettings.ambientLight = night ? new Color(0.02f, 0.022f, 0.03f) : new Color(0.45f, 0.47f, 0.5f);
            cam.backgroundColor = night ? new Color(0.01f, 0.012f, 0.02f) : new Color(0.55f, 0.65f, 0.8f);
            Shader.SetGlobalFloat("_TestDriveDaylight", night ? 0f : 1f);

            // Sparks and debris 40 ms after the hit.
            health.SetValue(vehicle, 1f);
            update.Invoke(fx, null);
            sparks.Clear(true);
            steam.Clear(true);
            onImpact.Invoke(fx, new object[] { hit });
            sparks.Simulate(0.04f, true, false, false);
            steam.Simulate(0.04f, true, false, false);
            if (chips != null) chips.Simulate(0.04f, true, false, false);
            report.AppendLine((night ? "night" : "day") + " hit: sparks alive " + sparks.particleCount + ", dust/steam alive " + steam.particleCount +
                              ", chips alive " + (chips != null ? chips.particleCount : 0) + ", sparks emitted " + fx.SparksEmitted);
            Save(cam, Path.Combine(output, "fx_sparks_" + (night ? "night" : "day") + ".png"));
            sparks.Simulate(0.08f, true, false, false);
            steam.Simulate(0.08f, true, false, false);
            if (chips != null) chips.Simulate(0.08f, true, false, false);
            Save(cam, Path.Combine(output, "fx_sparks_" + (night ? "night" : "day") + "_120ms.png"));

            // Steam from a hurt engine, 1.5 s on.
            sparks.Clear(true);
            steam.Clear(true);
            if (chips != null) chips.Clear(true);
            health.SetValue(vehicle, 0.6f);
            update.Invoke(fx, null);
            for (int i = 0; i < 30; i++) steam.Simulate(0.05f, true, false, false);
            report.AppendLine((night ? "night" : "day") + " steam (health 0.6): alive " + steam.particleCount + ", emission " + steam.emission.rateOverTime.constant);
            Save(cam, Path.Combine(output, "fx_steam_" + (night ? "night" : "day") + ".png"));
            if (night)
            {
                steam.Clear(true);
                health.SetValue(vehicle, 0.2f);
                update.Invoke(fx, null);
                for (int i = 0; i < 30; i++) steam.Simulate(0.05f, true, false, false);
                report.AppendLine("night smoke (health 0.2): alive " + steam.particleCount);
                Save(cam, Path.Combine(output, "fx_smoke_night.png"));
            }
        }
        File.WriteAllText(Path.Combine(output, "fx_bench.txt"), report.ToString());
        Debug.Log("[Test Drive Lamp Bench] fx\n" + report);
        return 0;
    }

    /// <summary>
    /// The GLB cars' lamp meshes in an empty dark scene (edit mode): each model is set up as the test car's lamps are
    /// (<see cref="TestDriveLamps"/>, its private Setup and Refresh called directly), then shown from behind with the
    /// tail lamps, the brake lamps and reversing, and from the front with the head lamps. Writes lamps_MODEL.png (a 2 x 2
    /// sheet: tail, brake, reverse, head) and, for the E30, the generated lens emission and reversing mask textures.
    /// Batch: AAC_OUT=DIR AAC_QUALITY=5 Unity ... -executeMethod TestDriveLampBench.RunModels
    /// </summary>
    public static void RunModels()
    {
        int code = 0;
        int previousQuality = QualitySettings.GetQualityLevel();
        try
        {
            string output = Environment.GetEnvironmentVariable("AAC_OUT");
            if (string.IsNullOrEmpty(output)) output = Path.Combine(Path.GetDirectoryName(Application.dataPath), "AAC_Out", "lampbench");
            Directory.CreateDirectory(output);
            string q = Environment.GetEnvironmentVariable("AAC_QUALITY");
            QualitySettings.SetQualityLevel(string.IsNullOrEmpty(q) ? 5 : int.Parse(q), true);
            foreach (string model in new[] { "BMW_M3_E30", "BMW_M4_Competition", "Tesla_Model_3_2018" })
                code |= ModelBench(output, model);
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            code = 1;
        }
        finally
        {
            QualitySettings.SetQualityLevel(previousQuality, true);
        }
        Debug.Log("[Test Drive Lamp Bench] models exit " + code);
        if (Application.isBatchMode) EditorApplication.Exit(code);
    }

    private static int ModelBench(string output, string model)
    {
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
        UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
            UnityEditor.SceneManagement.NewSceneMode.Single);
        RenderSettings.skybox = null;
        RenderSettings.fog = false;
        RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
        RenderSettings.ambientLight = new Color(0.035f, 0.037f, 0.045f);
        GameObject asset = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Models/ShowroomCollection/" + model + ".glb");
        if (asset == null) throw new InvalidOperationException("no model " + model);
        var root = new GameObject("Bench Car " + model);
        GameObject instance = UnityEngine.Object.Instantiate(asset, root.transform, false);
        // In car space as the builder does it: wheels on y = 0, centred, 4.4-4.8 m long.
        Bounds b = new Bounds();
        bool found = false;
        foreach (MeshRenderer r in instance.GetComponentsInChildren<MeshRenderer>())
        {
            if (!found) { b = r.bounds; found = true; }
            else b.Encapsulate(r.bounds);
        }
        float scale = b.size.z > 0.01f ? 4.6f / b.size.z : 1f;
        if (scale < 0.85f || scale > 1.15f)
        {
            instance.transform.localScale *= scale;
            b = new Bounds();
            found = false;
            foreach (MeshRenderer r in instance.GetComponentsInChildren<MeshRenderer>())
            {
                if (!found) { b = r.bounds; found = true; }
                else b.Encapsulate(r.bounds);
            }
        }
        instance.transform.position -= new Vector3(b.center.x, b.min.y, b.center.z);

        Shader lit = Shader.Find("Universal Render Pipeline/Lit");
        var groundMat = new Material(lit);
        groundMat.SetColor("_BaseColor", new Color(0.12f, 0.12f, 0.12f));
        GameObject ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
        ground.transform.localScale = new Vector3(3f, 1f, 3f);
        ground.GetComponent<MeshRenderer>().sharedMaterial = groundMat;

        TestDriveVehicle vehicle = root.AddComponent<TestDriveVehicle>();
        TestDriveLamps lamps = root.AddComponent<TestDriveLamps>();
        Type t = typeof(TestDriveLamps);
        TestDriveLamps.Kind kind = TestDriveLamps.KindOfModel(root.transform);
        t.GetField("vehicle", Any).SetValue(lamps, vehicle);
        t.GetMethod("Setup", Any).Invoke(lamps, new object[] { root.transform, instance.transform, kind, false, b.extents.z, b.extents.x });
        MethodInfo refresh = t.GetMethod("Refresh", Any);
        MethodInfo summary = t.GetMethod("Summary", Any);
        Type v = typeof(TestDriveVehicle);
        FieldInfo lightsOn = v.GetField("lightsOn", Any), brake = v.GetField("brakeInput", Any), running = v.GetField("engineRunning", Any),
            selector = v.GetField("selector", Any);
        running.SetValue(vehicle, true);
        Debug.Log("[Test Drive Lamp Bench] " + model + ": " + summary.Invoke(lamps, null));

        // The car's nose: the side of the head lamp centres.
        bool noseZ = lamps.Centre(0).z > lamps.Centre(2).z;
        float back = noseZ ? -1f : 1f;
        var camGo = new GameObject("Bench Camera");
        Camera cam = camGo.AddComponent<Camera>();
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = new Color(0.01f, 0.012f, 0.02f);
        cam.nearClipPlane = 0.05f;
        cam.fieldOfView = 34f;
        cam.GetUniversalAdditionalCameraData().renderPostProcessing = true;

        var shots = new List<string>();
        string[] states = { "tail", "brake", "reverse", "head" };
        foreach (string state in states)
        {
            lightsOn.SetValue(vehicle, true);
            brake.SetValue(vehicle, state == "brake" ? 1f : 0f);
            selector.SetValue(vehicle, state == "reverse" ? TestDriveVehicle.Selector.R : TestDriveVehicle.Selector.D);
            refresh.Invoke(lamps, new object[] { true });
            Vector3 pos = state == "head" ? new Vector3(-1.2f, 1.2f, -back * 6.5f) : new Vector3(1.0f, 1.25f, back * 6.5f);
            camGo.transform.SetPositionAndRotation(pos, Quaternion.LookRotation(new Vector3(0f, 0.75f, pos.z > 0f ? 1.6f : -1.6f) - pos));
            string file = Path.Combine(output, "lamps_" + model + "_" + state + ".png");
            Save(cam, file);
            shots.Add(file);
        }

        if (kind == TestDriveLamps.Kind.E30)
        {
            foreach (string field in new[] { "e30Emission", "e30Reverse" })
            {
                var dict = t.GetField(field, Any).GetValue(null) as System.Collections.IDictionary;
                if (dict == null) continue;
                foreach (object tex in dict.Values)
                {
                    var t2 = tex as Texture2D;
                    if (t2 == null) continue;
                    var rt = RenderTexture.GetTemporary(t2.width, t2.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                    Graphics.Blit(t2, rt);
                    RenderTexture previous = RenderTexture.active;
                    RenderTexture.active = rt;
                    var copy = new Texture2D(t2.width, t2.height, TextureFormat.RGB24, false);
                    copy.ReadPixels(new Rect(0, 0, t2.width, t2.height), 0, 0, false);
                    RenderTexture.active = previous;
                    RenderTexture.ReleaseTemporary(rt);
                    File.WriteAllBytes(Path.Combine(output, "e30_" + field + ".png"), copy.EncodeToPNG());
                    UnityEngine.Object.DestroyImmediate(copy);
                }
            }
        }
        UnityEngine.Object.DestroyImmediate(root);
        return 0;
    }

    /// <summary>URP's spot illuminance on an upward ground point: I cos / d^2, URP's range window and smooth cone.</summary>
    private static float Expected(Light l, Vector3 p)
    {
        Vector3 d = p - l.transform.position;
        float dist2 = d.sqrMagnitude;
        Vector3 dir = d / Mathf.Sqrt(dist2);
        float cosIn = Mathf.Max(0f, -dir.y);
        float factor = dist2 / (l.range * l.range);
        float smooth = Mathf.Clamp01(1f - factor * factor);
        float atten = smooth * smooth / Mathf.Max(dist2, 1e-4f);
        float cosOuter = Mathf.Cos(l.spotAngle * 0.5f * Mathf.Deg2Rad);
        float cosInner = Mathf.Cos(l.innerSpotAngle * 0.5f * Mathf.Deg2Rad);
        float t = Mathf.Clamp01((Vector3.Dot(dir, l.transform.forward) - cosOuter) / Mathf.Max(cosInner - cosOuter, 1e-4f));
        return l.intensity * cosIn * atten * t * t;
    }

    private static void Pose(Camera cam, Vector3 position, Vector3 lookAt, float fov, bool ortho, float size)
    {
        cam.transform.position = position;
        cam.transform.rotation = Quaternion.LookRotation(lookAt - position, Vector3.up);
        cam.fieldOfView = fov;
        cam.orthographic = ortho;
        cam.orthographicSize = size;
    }

    private static void Save(Camera cam, string path)
    {
        var rt = new RenderTexture(W, H, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { antiAliasing = Msaa };
        cam.targetTexture = rt;
        cam.aspect = (float)W / H;
        cam.Render();
        RenderTexture previous = RenderTexture.active;
        RenderTexture.active = rt;
        var image = new Texture2D(W, H, TextureFormat.RGB24, false);
        image.ReadPixels(new Rect(0, 0, W, H), 0, 0, false);
        image.Apply(false);
        RenderTexture.active = previous;
        cam.targetTexture = null;
        File.WriteAllBytes(path, image.EncodeToPNG());
        UnityEngine.Object.DestroyImmediate(image);
        rt.Release();
        UnityEngine.Object.DestroyImmediate(rt);
    }

    /// <summary>Linear luminance per pixel (row 0 at the bottom).</summary>
    private static float[] Linear(Camera cam)
    {
        var rt = new RenderTexture(W, H, 24, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear) { antiAliasing = Msaa };
        cam.targetTexture = rt;
        cam.aspect = (float)W / H;
        cam.Render();
        RenderTexture previous = RenderTexture.active;
        RenderTexture.active = rt;
        var image = new Texture2D(W, H, TextureFormat.RGBAFloat, false, true);
        image.ReadPixels(new Rect(0, 0, W, H), 0, 0, false);
        image.Apply(false);
        RenderTexture.active = previous;
        cam.targetTexture = null;
        Color[] px = image.GetPixels();
        var lum = new float[px.Length];
        for (int i = 0; i < px.Length; i++) lum[i] = 0.2126f * px[i].r + 0.7152f * px[i].g + 0.0722f * px[i].b;
        UnityEngine.Object.DestroyImmediate(image);
        rt.Release();
        UnityEngine.Object.DestroyImmediate(rt);
        return lum;
    }

    private static float Sample(float[] lum, int x, int y)
    {
        x = Mathf.Clamp(x, 0, W - 1);
        y = Mathf.Clamp(y, 0, H - 1);
        return lum[y * W + x];
    }
}
