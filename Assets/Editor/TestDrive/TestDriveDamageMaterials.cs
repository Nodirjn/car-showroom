using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.Rendering.Universal.ShaderGUI;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

/// <summary>
/// The damage-consequence materials and their batch checks (P8).
/// <see cref="Run"/> writes Assets/Resources/TestDrive/Damage/CrackDecal.mat (URP Simple Lit, transparent alpha blend,
/// both faces, smoothness 0.85, colour (0.92, 0.95, 1), queue +10 so it lies over the glass; the crack mask is set at
/// run time) and GlassShard.mat (URP Particles Simple Lit, opaque, smooth, for the mesh particles of tempered glass).
/// Being assets in Resources they keep their shader variants in player builds.
///   Unity -batchmode -projectPath PROJECT -executeMethod TestDriveDamageMaterials.Run
/// <see cref="Check"/> drives the test car into things and checks what breaks (batch, with graphics, without -quit):
///   AAC_OUT=DIR Unity -batchmode -projectPath PROJECT -executeMethod TestDriveDamageMaterials.Check
/// AAC_RUNS: comma list of e30, m4, concept (build logs), bumper25, mirror15, windscreen40, side30, pole30night, traffic30
/// (default all but m4 and concept);
/// AAC_CAR: the car for the runs (default Tesla); AAC_QUALITY: quality level (default the editor's own).
/// Writes damage_checks.txt and damage_*.png into AAC_OUT; exit code 0 when every check passed.
/// </summary>
public static class TestDriveDamageMaterials
{
    private const string Folder = "Assets/Resources/TestDrive/Damage";

    [MenuItem("Aurelle/Test Drive/Write Damage Materials")]
    public static void Write()
    {
        EnsureFolder(Folder);
        MakeCrack();
        MakeShard();
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        Debug.Log("[Test Drive] Damage materials written to " + Folder);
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

    private static Material Load(string name, Shader shader, out bool created)
    {
        string path = Folder + "/" + name + ".mat";
        Material mat = AssetDatabase.LoadAssetAtPath<Material>(path);
        created = mat == null;
        if (created) mat = new Material(shader);
        else mat.shader = shader;
        mat.name = name;
        return mat;
    }

    private static void MakeCrack()
    {
        Shader shader = Shader.Find("Universal Render Pipeline/Simple Lit");
        if (shader == null) throw new InvalidOperationException("Universal Render Pipeline/Simple Lit is not available.");
        Material mat = Load("CrackDecal", shader, out bool created);
        mat.SetTexture("_BaseMap", null);
        mat.SetColor("_BaseColor", new Color(0.92f, 0.95f, 1f, 1f));
        mat.SetFloat("_Smoothness", 0.85f);
        mat.SetColor("_SpecColor", new Color(0.6f, 0.62f, 0.65f, 0.85f));
        mat.SetFloat("_SmoothnessSource", 0f);
        mat.SetFloat("_SpecularHighlights", 1f);
        mat.SetFloat("_Surface", 1f);       // transparent
        mat.SetFloat("_Blend", 0f);         // alpha
        // Plain alpha blending: with 'preserve specular' (premultiplied) the highlights and reflections of the whole
        // decal would show where the mask is clear, a white sheet over the glass instead of cracks.
        mat.SetFloat("_BlendModePreserveSpecular", 0f);
        mat.SetFloat("_Cull", 0f);          // both faces: seen from the seat through the glass as well
        mat.SetFloat("_ZWrite", 0f);
        mat.SetFloat("_AlphaClip", 0f);
        mat.SetFloat("_ReceiveShadows", 1f);
        mat.SetFloat("_QueueOffset", 10f);  // over the glass
        mat.SetColor("_EmissionColor", Color.black);
        BaseShaderGUI.SetMaterialKeywords(mat, SimpleLitGUI.SetMaterialKeywords);
        mat.DisableKeyword("_EMISSION");
        mat.enableInstancing = false;
        if (created) AssetDatabase.CreateAsset(mat, Folder + "/CrackDecal.mat");
        else EditorUtility.SetDirty(mat);
    }

    private static void MakeShard()
    {
        Shader shader = Shader.Find("Universal Render Pipeline/Particles/Simple Lit");
        if (shader == null) throw new InvalidOperationException("Universal Render Pipeline/Particles/Simple Lit is not available.");
        Material mat = Load("GlassShard", shader, out bool created);
        mat.SetTexture("_BaseMap", null);
        mat.SetColor("_BaseColor", Color.white);
        mat.SetFloat("_Smoothness", 0.92f);
        mat.SetColor("_SpecColor", new Color(0.85f, 0.88f, 0.92f, 1f));
        mat.SetFloat("_SmoothnessSource", 0f);
        mat.SetFloat("_SpecularHighlights", 1f);
        mat.SetFloat("_Surface", 0f);       // opaque chips
        mat.SetFloat("_Blend", 0f);
        mat.SetFloat("_Cull", 2f);
        mat.SetFloat("_ZWrite", 1f);
        mat.SetFloat("_ColorMode", 0f);     // particle colour multiplies
        mat.SetFloat("_SoftParticlesEnabled", 0f);
        mat.SetFloat("_CameraFadingEnabled", 0f);
        mat.SetFloat("_DistortionEnabled", 0f);
        mat.SetFloat("_FlipbookBlending", 0f);
        mat.SetFloat("_ReceiveShadows", 1f);
        BaseShaderGUI.SetMaterialKeywords(mat, SimpleLitGUI.SetMaterialKeywords, ParticleGUI.SetMaterialKeywords);
        mat.enableInstancing = true;
        if (created) AssetDatabase.CreateAsset(mat, Folder + "/GlassShard.mat");
        else EditorUtility.SetDirty(mat);
    }

    private static void EnsureFolder(string folder)
    {
        if (AssetDatabase.IsValidFolder(folder)) return;
        string parent = Path.GetDirectoryName(folder)?.Replace('\\', '/');
        if (!string.IsNullOrEmpty(parent) && !AssetDatabase.IsValidFolder(parent)) EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, Path.GetFileName(folder));
    }

    // ================================================================== checks

    private const string ScenePath = "Assets/Scenes/SampleScene.unity";
    private const string LogPrefix = "[Test Drive Damage Checks] ";
    private const string ResultFile = "damage_checks.txt";
    private const string KeyActive = "TestDriveDamageChecks.Active";
    private const string KeyBatch = "TestDriveDamageChecks.Batch";
    private const string KeyStart = "TestDriveDamageChecks.Start";
    private const string KeyPhase = "TestDriveDamageChecks.Phase";
    private const string KeyOutput = "TestDriveDamageChecks.Output";
    private const string KeyExitCode = "TestDriveDamageChecks.ExitCode";
    private const string KeyPlayAsked = "TestDriveDamageChecks.PlayAsked";
    private const string KeyLeaveStart = "TestDriveDamageChecks.LeaveStart";
    private const string KeyRuns = "TestDriveDamageChecks.Runs";
    private const string KeyCar = "TestDriveDamageChecks.Car";
    private const string KeyQualityOriginal = "TestDriveDamageChecks.QualityOriginal";
    private const int PhaseEntering = 1, PhaseRunning = 2, PhaseLeaving = 3;
    private const float GlobalTimeout = 1500f, EnterPlayTimeout = 120f, LeaveTimeout = 60f;
    private const string DefaultRuns = "e30,bumper25,mirror15,windscreen40,side30,pole30night,traffic30";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private static Checks runner;
    private static float lastPlayAsk = -100f;
    private static bool leaveAsked;

    [MenuItem("Aurelle/Checks/Test Drive Damage Checks", false, 523)]
    private static void CheckFromMenu()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) return;
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        Begin(false);
    }

    /// <summary>Batch entry point: -executeMethod TestDriveDamageMaterials.Check (with graphics, without -quit).</summary>
    public static void Check()
    {
        Begin(Application.isBatchMode);
    }

    private static string Env(string name)
    {
        string value = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static void Begin(bool exitWhenDone)
    {
        try
        {
            string output = Path.GetFullPath(Env("AAC_OUT") ?? Path.Combine(Path.GetDirectoryName(Application.dataPath), "AAC_Out", "damage"));
            Directory.CreateDirectory(output);
            SessionState.SetString(KeyOutput, output);
            SessionState.SetString(KeyRuns, Env("AAC_RUNS") ?? DefaultRuns);
            SessionState.SetString(KeyCar, Env("AAC_CAR") ?? "Tesla");
            SessionState.SetBool(KeyBatch, exitWhenDone);
            SessionState.SetFloat(KeyStart, (float)EditorApplication.timeSinceStartup);
            File.WriteAllText(Path.Combine(output, ResultFile), "# Test drive damage checks, " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv) +
                                                              ", Unity " + Application.unityVersion + ", runs " + SessionState.GetString(KeyRuns, DefaultRuns) + "\n");
            Scene active = SceneManager.GetActiveScene();
            if (active.path != ScenePath || active.isDirty) EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            string qualityText = Env("AAC_QUALITY");
            if (qualityText != null && int.TryParse(qualityText, NumberStyles.Integer, Inv, out int quality) && quality >= 0 && quality < QualitySettings.names.Length)
            {
                int original = QualitySettings.GetQualityLevel();
                SessionState.SetInt(KeyQualityOriginal, original);
                if (original != quality) QualitySettings.SetQualityLevel(quality, true);
            }
            File.AppendAllText(Path.Combine(output, ResultFile), "# quality " + QualitySettings.GetQualityLevel() + " (" +
                                                                  QualitySettings.names[QualitySettings.GetQualityLevel()] + ")\n");
            if (exitWhenDone) AssetDatabase.DisallowAutoRefresh();
            leaveAsked = false;
            lastPlayAsk = Elapsed;
            SessionState.SetFloat(KeyPlayAsked, Elapsed);
            SessionState.SetInt(KeyExitCode, 1);
            SessionState.SetInt(KeyPhase, PhaseEntering);
            SessionState.SetBool(KeyActive, true);
            EditorApplication.update -= Tick;
            EditorApplication.update += Tick;
            EditorApplication.isPlaying = true;
            Debug.Log(LogPrefix + "Started; output goes to " + output);
        }
        catch (Exception exception)
        {
            Debug.LogException(exception);
            RestoreQuality();
            SessionState.SetBool(KeyActive, false);
            EditorApplication.update -= Tick;
            if (exitWhenDone) EditorApplication.Exit(1);
        }
    }

    [InitializeOnLoadMethod]
    private static void Resume()
    {
        if (!SessionState.GetBool(KeyActive, false)) return;
        EditorApplication.update -= Tick;
        EditorApplication.update += Tick;
    }

    private static string Output => SessionState.GetString(KeyOutput, Path.Combine(Path.GetDirectoryName(Application.dataPath), "AAC_Out", "damage"));
    private static float Elapsed => (float)(EditorApplication.timeSinceStartup - SessionState.GetFloat(KeyStart, 0f));

    private static void Tick()
    {
        if (!SessionState.GetBool(KeyActive, false))
        {
            EditorApplication.update -= Tick;
            return;
        }
        int phase = SessionState.GetInt(KeyPhase, 0);
        try
        {
            float elapsed = Elapsed;
            if (phase != PhaseLeaving && elapsed > GlobalTimeout)
            {
                TryWrite("FAIL global timeout after " + F(GlobalTimeout) + " s");
                Finish(false);
                return;
            }
            if (phase == PhaseEntering)
            {
                if (EditorApplication.isPlaying)
                {
                    SessionState.SetInt(KeyPhase, PhaseRunning);
                    if (SessionState.GetBool(KeyBatch, false))
                    {
                        AssetDatabase.DisallowAutoRefresh();
                        EditorApplication.LockReloadAssemblies();
                    }
                    runner = new Checks();
                    return;
                }
                if (EditorApplication.isPlayingOrWillChangePlaymode) return;
                if (elapsed - SessionState.GetFloat(KeyPlayAsked, 0f) > EnterPlayTimeout)
                {
                    TryWrite("FAIL Play Mode did not start within " + F(EnterPlayTimeout) + " s");
                    Finish(false);
                    return;
                }
                if (elapsed - lastPlayAsk > 5f)
                {
                    lastPlayAsk = elapsed;
                    EditorApplication.isPlaying = true;
                }
            }
            else if (phase == PhaseRunning)
            {
                if (!EditorApplication.isPlaying || runner == null)
                {
                    TryWrite("FAIL Play Mode ended before the checks finished");
                    Finish(false);
                    return;
                }
                runner.Advance();
                if (runner.Done) Finish(runner.Passed);
            }
            else if (phase == PhaseLeaving)
            {
                bool late = elapsed - SessionState.GetFloat(KeyLeaveStart, elapsed) > LeaveTimeout;
                if (EditorApplication.isPlaying && !late)
                {
                    if (!leaveAsked)
                    {
                        leaveAsked = true;
                        EditorApplication.isPlaying = false;
                    }
                    return;
                }
                RestoreQuality();
                int code = SessionState.GetInt(KeyExitCode, 1);
                bool batch = SessionState.GetBool(KeyBatch, false);
                SessionState.SetBool(KeyActive, false);
                EditorApplication.update -= Tick;
                Debug.Log(LogPrefix + "Finished with exit code " + code + "; output in " + Output);
                if (batch) EditorApplication.Exit(code);
            }
            else Finish(false);
        }
        catch (Exception exception)
        {
            Debug.LogException(exception);
            TryWrite("FAIL " + exception.GetType().Name + ": " + Clean(exception.Message));
            if (phase == PhaseLeaving)
            {
                RestoreQuality();
                SessionState.SetBool(KeyActive, false);
                EditorApplication.update -= Tick;
                if (SessionState.GetBool(KeyBatch, false)) EditorApplication.Exit(1);
                return;
            }
            Finish(false);
        }
    }

    private static void RestoreQuality()
    {
        int original = SessionState.GetInt(KeyQualityOriginal, -1);
        if (original < 0) return;
        if (original < QualitySettings.names.Length && QualitySettings.GetQualityLevel() != original) QualitySettings.SetQualityLevel(original, true);
        SessionState.EraseInt(KeyQualityOriginal);
    }

    private static void Finish(bool passed)
    {
        if (SessionState.GetInt(KeyPhase, 0) == PhaseLeaving) return;
        if (runner != null)
        {
            Checks finished = runner;
            runner = null;
            try { finished.Dispose(); }
            catch (Exception exception) { Debug.LogException(exception); }
        }
        TryWrite(passed ? "RESULT PASS" : "RESULT FAIL");
        SessionState.SetInt(KeyExitCode, passed ? 0 : 1);
        SessionState.SetFloat(KeyLeaveStart, Elapsed);
        SessionState.SetInt(KeyPhase, PhaseLeaving);
        leaveAsked = false;
        if (EditorApplication.isPlaying)
        {
            leaveAsked = true;
            EditorApplication.isPlaying = false;
        }
    }

    private static void WriteLine(string text)
    {
        text = Clean(text);
        File.AppendAllText(Path.Combine(Output, ResultFile), text + "\n");
        Debug.Log(LogPrefix + text);
    }

    private static void TryWrite(string text)
    {
        try { WriteLine(text); }
        catch (Exception exception) { Debug.LogException(exception); }
    }

    private static string Clean(string text) => text == null ? string.Empty : text.Replace('\r', ' ').Replace('\n', ' ');
    private static string F(float value) => value.ToString("0.###", Inv);
    private static string F2(float value) => value.ToString("0.00", Inv);
    private static string V(Vector3 v) => "(" + F2(v.x) + ", " + F2(v.y) + ", " + F2(v.z) + ")";

    // ------------------------------------------------------------------ the run

    private sealed class Checks : IDisposable
    {
        private static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private const int ShotWidth = 1600, ShotHeight = 900;
        // The avenue's eastbound lane (the look shots' pose A).
        private static readonly Vector3 AvenueStart = new Vector3(-118f, 0f, 58.1f), AvenueHeading = Vector3.right;

        private readonly Stack<IEnumerator> stack = new Stack<IEnumerator>();
        private int lastFrame = -1;
        private bool passed = true;
        public bool Done { get; private set; }
        public bool Passed => passed;

        private readonly string output = Output;
        private readonly string runs = SessionState.GetString(KeyRuns, DefaultRuns);
        private readonly string carKey = SessionState.GetString(KeyCar, "Tesla");

        private TestDriveManager manager;
        private TestDriveVehicle car;
        private Camera view;
        private TestDriveDeform deform;
        private TestDriveCrash crash;
        private TestDriveCrashBench bench;
        private TestDriveCarParts parts;
        private TestDriveCarGlass glass;
        private TestDriveDayNight world;
        private bool worldWasEnabled = true;

        private readonly List<KeyValuePair<GameObject, bool>> hidden = new List<KeyValuePair<GameObject, bool>>();
        private readonly List<KeyValuePair<Behaviour, bool>> disabled = new List<KeyValuePair<Behaviour, bool>>();
        private readonly List<GameObject> spawned = new List<GameObject>();
        private RenderTexture target;
        private bool freeCamera;
        private Transform savedParent;
        private Vector3 savedLocalPosition;
        private Quaternion savedLocalRotation;
        private float savedFov;
        private int exceptionCount;
        private readonly List<string> exceptionSamples = new List<string>();
        private readonly List<string> summary = new List<string>();
        private readonly List<string> buildLog = new List<string>();
        private Material obstacleMaterial;

        public Checks()
        {
            Application.logMessageReceived += OnLog;
            stack.Push(Run());
        }

        private void OnLog(string message, string stackTrace, LogType type)
        {
            if (message != null && (message.StartsWith("[Test Drive] Parts") || message.StartsWith("[Test Drive] Glass") ||
                                    message.StartsWith("[Test Drive] Traffic crash")))
                buildLog.Add(message);
            if (type != LogType.Exception && type != LogType.Error) return;
            if (type == LogType.Error && message != null && !message.Contains("TestDrive")) return;
            exceptionCount++;
            if (exceptionSamples.Count < 4) exceptionSamples.Add(Clean(message));
        }

        public void Advance()
        {
            if (Done || Time.frameCount == lastFrame) return;
            lastFrame = Time.frameCount;
            while (stack.Count > 0)
            {
                IEnumerator top = stack.Peek();
                if (!top.MoveNext())
                {
                    stack.Pop();
                    continue;
                }
                if (top.Current is IEnumerator nested)
                {
                    stack.Push(nested);
                    continue;
                }
                return;
            }
            Done = true;
        }

        public void Dispose()
        {
            Application.logMessageReceived -= OnLog;
            try { EndFreeCamera(); }
            catch (Exception exception) { Debug.LogException(exception); }
            if (manager != null) manager.enabled = true;
            if (world != null) world.enabled = worldWasEnabled;
            if (bench != null) bench.ClearObstacle();
            foreach (GameObject go in spawned) if (go != null) Object.Destroy(go);
            foreach (var item in disabled) if (item.Key != null) item.Key.enabled = item.Value;
            foreach (var item in hidden) if (item.Key != null) item.Key.SetActive(item.Value);
            if (target != null)
            {
                target.Release();
                Object.Destroy(target);
            }
        }

        private void Fail(string text)
        {
            passed = false;
            WriteLine("FAIL " + text);
            summary.Add("FAIL " + text);
        }

        private void Expect(bool ok, string text)
        {
            WriteLine((ok ? "CHECK PASS " : "CHECK FAIL ") + text);
            if (!ok)
            {
                passed = false;
                summary.Add("FAIL " + text);
            }
        }

        private static IEnumerator Wait(float seconds)
        {
            float end = Time.time + seconds;
            while (Time.time < end) yield return null;
        }

        private string State => manager == null ? "none" : typeof(TestDriveManager).GetField("state", Private)?.GetValue(manager)?.ToString() ?? "unknown";

        private IEnumerator WaitForState(string state, float timeout)
        {
            float end = Time.realtimeSinceStartup + timeout;
            while (State != state && Time.realtimeSinceStartup < end) yield return null;
        }

        private void StartPrivateCoroutine(string method)
        {
            MethodInfo info = typeof(TestDriveManager).GetMethod(method, Private);
            if (info == null) throw new InvalidOperationException("TestDriveManager." + method + " not found");
            manager.StartCoroutine((IEnumerator)info.Invoke(manager, null));
        }

        private static object Member(object owner, string name)
        {
            if (owner == null) return null;
            Type type = owner.GetType();
            FieldInfo field = type.GetField(name, AnyInstance);
            if (field != null) return field.GetValue(owner);
            PropertyInfo property = type.GetProperty(name, AnyInstance);
            return property != null && property.GetIndexParameters().Length == 0 ? property.GetValue(owner) : null;
        }

        private int EntryIndex(string key)
        {
            IList entries = typeof(TestDriveManager).GetField("entries", Private)?.GetValue(manager) as IList;
            if (entries == null) return -1;
            for (int i = 0; i < entries.Count; i++)
            {
                string k = Member(Member(entries[i], "profile"), "Key") as string;
                if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase)) return i;
            }
            return -1;
        }

        private bool Wanted(string run)
        {
            foreach (string part in runs.Split(',', ';', ' '))
                if (string.Equals(part.Trim(), run, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        // ---------------------------------------------------------------- sequence

        private IEnumerator Run()
        {
            float end = Time.realtimeSinceStartup + 90f;
            while (TestDriveManager.Instance == null && Time.realtimeSinceStartup < end) yield return null;
            manager = TestDriveManager.Instance;
            if (manager == null)
            {
                Fail("no TestDriveManager within 90 s");
                yield break;
            }
            yield return Wait(1f);
            world = typeof(TestDriveManager).GetField("world", Private)?.GetValue(manager) as TestDriveDayNight;
            if (world != null) worldWasEnabled = world.enabled;
            target = new RenderTexture(ShotWidth, ShotHeight, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { antiAliasing = 4 };
            target.Create();
            Expect(File.Exists(Path.Combine(Path.GetDirectoryName(Application.dataPath), "Assets/ThirdParty/Licenses/RVP_MIT.txt")),
                "the RVP MIT licence is in Assets/ThirdParty/Licenses/RVP_MIT.txt");
            Expect(Resources.Load<Material>("TestDrive/Damage/CrackDecal") != null && Resources.Load<Material>("TestDrive/Damage/GlassShard") != null,
                "CrackDecal.mat and GlassShard.mat load from Resources");

            if (Wanted("e30"))
            {
                buildLog.Clear();
                yield return StartDrive("E30");
                if (car != null)
                {
                    foreach (string line in buildLog) WriteLine("E30 LOG " + line);
                    Expect(parts != null && parts.Find(TestDriveCarParts.Kind.FrontBumper) != null, "E30: the island search found the front bumper");
                    Expect(parts != null && (parts.Find(TestDriveCarParts.Kind.MirrorLeft) != null || parts.Find(TestDriveCarParts.Kind.MirrorRight) != null),
                        "E30: the island search found a door mirror");
                    yield return PartsShot("damage_E30_parts.png");
                }
            }
            foreach (string other in new[] { "M4", "Concept" })
            {
                if (!Wanted(other.ToLowerInvariant())) continue;
                buildLog.Clear();
                yield return StartDrive(other);
                if (car == null) continue;
                foreach (string line in buildLog) WriteLine(other + " LOG " + line);
                Expect(parts != null && glass != null, other + ": parts and glass set up (" + (parts != null ? parts.Parts.Count : 0) + " parts, " +
                                                       (glass != null ? glass.Panes.Count : 0) + " panes)");
                yield return PartsShot("damage_" + other + "_parts.png");
            }
            buildLog.Clear();
            yield return StartDrive(carKey);
            if (car == null) yield break;
            foreach (string line in buildLog) WriteLine(carKey + " LOG " + line);
            Determinism();
            SetHour(13f);
            WriteLine("CAR " + carKey + ": half length " + F2(car.HalfLength) + ", half width " + F2(car.HalfWidth) + ", belt " + F2(car.BeltY) +
                      "; parts " + (parts != null ? parts.Parts.Count : 0) + ", panes " + (glass != null ? glass.Panes.Count : 0));
            if (Wanted("bumper25")) yield return Bumper();
            if (Wanted("mirror15")) yield return MirrorBrush();
            if (Wanted("windscreen40")) yield return Windscreen();
            if (Wanted("side30")) yield return SideHit();
            if (Wanted("pole30night")) yield return PoleNight();
            if (Wanted("traffic30")) yield return Traffic();
            bench.ClearObstacle();
            WriteLine("SUMMARY " + (summary.Count == 0 ? "all checks passed" : string.Join(" | ", summary)));
            if (exceptionCount > 0) Fail(exceptionCount + " exceptions or errors logged; the first: " + string.Join(" | ", exceptionSamples));
        }

        private IEnumerator StartDrive(string key)
        {
            car = null;
            int index = EntryIndex(key);
            if (index < 0)
            {
                Fail(key + ": no test drive entry with that key");
                yield break;
            }
            if (State != "Showroom")
            {
                StartPrivateCoroutine("ReturnToShowroom");
                yield return WaitForState("Showroom", 30f);
            }
            manager.Request(index);
            yield return WaitForState("Outside", 120f);
            if (State != "Outside")
            {
                Fail(key + ": the test drive did not start (state " + State + ")");
                yield break;
            }
            yield return Wait(0.5f);
            StartPrivateCoroutine("EnterCar");
            yield return WaitForState("Seated", 30f);
            if (!manager.TryGetDrive(out TestDriveVehicle seated, out view, out bool _))
            {
                Fail(key + ": the visitor is not seated");
                yield break;
            }
            car = seated;
            yield return Wait(1f);
            deform = car.GetComponent<TestDriveDeform>();
            crash = car.GetComponent<TestDriveCrash>();
            bench = car.GetComponent<TestDriveCrashBench>();
            parts = car.GetComponent<TestDriveCarParts>();
            glass = car.GetComponent<TestDriveCarGlass>();
            if (crash == null || bench == null || parts == null || glass == null)
            {
                Fail(key + ": missing " + (crash == null ? "TestDriveCrash " : "") + (bench == null ? "TestDriveCrashBench " : "") +
                     (parts == null ? "TestDriveCarParts " : "") + (glass == null ? "TestDriveCarGlass" : ""));
                car = null;
                yield break;
            }
            bench.ShowReadout = false;
        }

        private IEnumerator Hit(Action launch, float timeout)
        {
            int before = crash.ImpactsRaised;
            launch();
            Physics.SyncTransforms();
            float end = Time.time + timeout;
            while (crash.ImpactsRaised == before && Time.time < end) yield return null;
        }

        private void Stop()
        {
            car.Body.linearVelocity = Vector3.zero;
            car.Body.angularVelocity = Vector3.zero;
            car.ClearDriverInput();
        }

        private IEnumerator RepairAndVerify(string run)
        {
            car.Body.isKinematic = true;
            car.Repair();
            yield return null;
            yield return null;
            bool attached = true;
            var bad = new StringBuilder();
            foreach (TestDriveCarParts.Part p in parts.Parts)
            {
                if (p.node == null) continue;
                bool ok = p.state == TestDriveCarParts.State.Attached && !p.folded && (!p.popped || p.clamshell) && p.node.parent == p.restParent &&
                          (p.node.localPosition - p.restLocalPosition).sqrMagnitude < 1e-8f && Quaternion.Angle(p.node.localRotation, p.restLocalRotation) < 0.01f &&
                          p.node.gameObject.activeSelf && p.node.GetComponent<Rigidbody>() == null && p.node.GetComponent<Joint>() == null;
                if (!ok) { attached = false; bad.Append(p.kind).Append(' '); }
            }
            int disabledPanes = 0;
            foreach (TestDriveCarGlass.Pane p in glass.Panes) if (p.renderer != null && !p.renderer.enabled) disabledPanes++;
            int decals = 0;
            foreach (Transform t in car.GetComponentsInChildren<Transform>(false)) if (t.name.StartsWith("Crack Decal")) decals++;
            TestDriveLampState lamps = TestDriveLampState.Of(car.transform);
            bool lampsClear = !lamps.Broken[0] && !lamps.Broken[1] && !lamps.Broken[2] && !lamps.Broken[3] && !lamps.Hazard;
            Expect(attached && disabledPanes == 0 && decals == 0 && lampsClear && glass.Cracks == 0,
                carKey + " " + run + ": Repair restores every part (" + (bad.Length > 0 ? "not restored: " + bad : "all at rest") + "), every window (" +
                disabledPanes + " hidden), removes the crack decals (" + decals + " left) and clears the lamps (" + (lampsClear ? "clear" : "not clear") + ")");
            bench.ClearObstacle();
            foreach (GameObject go in spawned) if (go != null) Object.Destroy(go);
            spawned.Clear();
            yield return null;
            car.Body.isKinematic = false;
        }

        // ---------------------------------------------------------------- runs

        private IEnumerator Bumper()
        {
            yield return Hit(() => bench.Launch(TestDriveCrashBench.Target.Wall, 25f, 0f), 15f);
            float dv = crash.LastDeltaV;
            yield return Wait(1.5f);
            TestDriveCarParts.Part front = parts.Find(TestDriveCarParts.Kind.FrontBumper);
            string state = front != null ? front.state.ToString() : "none";
            float angle = front != null && front.joint != null ? front.joint.angle : float.NaN;
            float out1 = front != null ? FreeEndOut(front) : 0f;
            WriteLine("RUN bumper25 first hit: dv " + F2(dv) + " m/s, class " + crash.LastClass + ", crush F " + F2(deform != null ? deform.CrushFront : 0f) +
                      "; parts: " + parts.Status() + "; the free end stands " + F2(out1) + " m out of its place; glass: " + glass.Status());
            Expect(front != null && front.state == TestDriveCarParts.State.Loose, carKey + " bumper25: the front bumper hangs loose after the 25 km/h wall hit (" + state +
                                                                                 ", hinge " + F(angle) + " deg)");
            // The wall out of the way: the bumper swings free on its hinge.
            bench.ClearObstacle();
            Stop();
            float minAngle = 0f, maxAngle = 0f;
            float swingEnd = Time.time + 1.6f;
            while (Time.time < swingEnd)
            {
                if (front != null && front.joint != null) { minAngle = Mathf.Min(minAngle, front.joint.angle); maxAngle = Mathf.Max(maxAngle, front.joint.angle); }
                yield return null;
            }
            float out2 = front != null ? FreeEndOut(front) : 0f;
            Vector3 freeEnd = front != null ? FreeEndCar(front) : Vector3.zero;
            WriteLine("RUN bumper25 swing (wall removed): hinge " + F(front != null && front.joint != null ? front.joint.angle : float.NaN) + " deg (range " + F(minAngle) +
                      " to " + F(maxAngle) + "), free end out " + F2(out2) + " m, free end at car " + V(freeEnd) + " (rest front " + F2(front != null ? front.origin.z + front.localBox.max.z : 0f) + ")");
            Expect(front != null && front.state == TestDriveCarParts.State.Loose && out2 > 0.08f, carKey + " bumper25: the loose bumper hangs from one end and swings out (" + F2(out2) + " m)");
            yield return Shoot("damage_bumper25_hanging_front.png", FrontRight());
            yield return Shoot("damage_bumper25_hanging_side.png", Side(1f));
            // The second hit: a wall 6 m ahead and the car driven into it under its own power (part throttle from a stop),
            // as a driver would; the bench's launch would set the speed in one step and jerk the hanging bumper off.
            Vector3 fwd = car.transform.forward;
            Vector3 nose = car.transform.TransformPoint(new Vector3(0f, 0f, car.HalfLength));
            GameObject wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            wall.name = "Damage Check Wall";
            wall.transform.localScale = new Vector3(4f, 2f, 0.5f);
            wall.transform.SetPositionAndRotation(Grounded(nose + fwd * 6.25f) + Vector3.up * 0.96f, Quaternion.LookRotation(fwd, Vector3.up));
            Paint(wall, new Color(0.55f, 0.55f, 0.53f));
            spawned.Add(wall);
            Physics.SyncTransforms();
            car.StartEngine();
            yield return Wait(0.7f);
            car.SetSelector(TestDriveVehicle.Selector.D);
            int before2 = crash.ImpactsRaised;
            float driveEnd = Time.time + 8f;
            float peak = 0f;
            TestDriveCarParts.State reached = front != null ? front.state : TestDriveCarParts.State.Attached;
            while (crash.ImpactsRaised == before2 && Time.time < driveEnd)
            {
                car.SetDriverInput(0.55f, 0f, 0f, false, false);
                // The bumper's state until the nose is a metre from the wall (the hanging bumper reaches it first).
                float toWall = Vector3.Dot(wall.transform.position - car.transform.TransformPoint(new Vector3(0f, 0f, car.HalfLength)), fwd) - 0.25f;
                if (front != null && toWall > 1f) reached = front.state;
                peak = Mathf.Max(peak, car.Body.linearVelocity.magnitude);
                yield return null;
            }
            car.SetDriverInput(0f, 1f, 0f, false, false);
            WriteLine("RUN bumper25 second run-up: driven 6 m at part throttle to " + F2(peak * 3.6f) + " km/h; the bumper was " + reached +
                      " on reaching the wall");
            yield return Wait(1.5f);
            WriteLine("RUN bumper25 second hit: dv " + F2(crash.LastDeltaV) + " m/s; parts: " + parts.Status());
            Expect(front != null && reached == TestDriveCarParts.State.Loose && front.state == TestDriveCarParts.State.Detached,
                carKey + " bumper25: still hanging when it reaches the wall again, the second hit breaks the bumper off (" + reached + " -> " +
                (front != null ? front.state.ToString() : "none") + ")");
            car.ClearDriverInput();
            yield return Shoot("damage_bumper25_off_front.png", FrontRight());
            foreach (GameObject go in spawned) if (go != null) Object.Destroy(go);
            spawned.Clear();
            // Driving over the fallen bumper: no bounce.
            yield return Debris(front);
            yield return RepairAndVerify("bumper25");
        }

        /// <summary>How far the bumper's farther end stands out of its rest place (m).</summary>
        private float FreeEndOut(TestDriveCarParts.Part p)
        {
            if (p.node == null) return 0f;
            Bounds b = p.localBox;
            float best = 0f;
            for (int k = 0; k < 2; k++)
            {
                Vector3 local = new Vector3(k == 0 ? b.min.x : b.max.x, b.center.y, b.center.z);
                Vector3 now = car.transform.InverseTransformPoint(p.node.TransformPoint(local));
                Vector3 rest = p.origin + local;
                best = Mathf.Max(best, (now - rest).magnitude);
            }
            return best;
        }

        /// <summary>The bumper's end farther from its hinge, in car space now.</summary>
        private Vector3 FreeEndCar(TestDriveCarParts.Part p)
        {
            if (p.node == null) return Vector3.zero;
            Bounds b = p.localBox;
            Vector3 best = Vector3.zero;
            float far = -1f;
            for (int k = 0; k < 2; k++)
            {
                Vector3 local = new Vector3(k == 0 ? b.min.x : b.max.x, b.center.y, b.center.z);
                Vector3 now = car.transform.InverseTransformPoint(p.node.TransformPoint(local));
                float d = (now - (p.origin + local)).magnitude;
                if (d > far) { far = d; best = now; }
            }
            return best;
        }

        private IEnumerator Debris(TestDriveCarParts.Part bumper)
        {
            if (bumper == null || bumper.node == null) yield break;
            bench.ClearObstacle();
            yield return Wait(0.5f);
            Vector3 lie = bumper.node.position;
            Vector3 forward = car.transform.forward;
            Vector3 start = car.transform.position - forward * 7f;
            start.y = car.transform.position.y;
            int impactsBefore = crash.ImpactsRaised;
            bench.LaunchAt(start, forward, 12f);
            float maxVy = 0f, maxTilt = 0f;
            float end = Time.time + 3.5f;
            while (Time.time < end)
            {
                maxVy = Mathf.Max(maxVy, Mathf.Abs(car.Body.linearVelocity.y));
                maxTilt = Mathf.Max(maxTilt, Vector3.Angle(car.transform.up, Vector3.up));
                yield return null;
            }
            int debrisHits = 0;
            if (crash.ImpactsRaised > impactsBefore && crash.LastOther != null && crash.LastOther.gameObject.layer == TestDriveCarParts.DebrisLayer) debrisHits++;
            WriteLine("RUN debris: the car rolled at 12 km/h from 7 m back over the fallen bumper (at " + V(lie) + ", now " + V(bumper.node.position) +
                      "): max vertical speed " + F2(maxVy) + " m/s, max tilt " + F2(maxTilt) + " deg, " + (crash.ImpactsRaised - impactsBefore) +
                      " impacts (" + debrisHits + " with debris last), car at " + V(car.transform.position));
            Expect(maxVy < 0.6f && maxTilt < 4f, carKey + " debris: the car does not bounce on its own fallen bumper (vertical speed " + F2(maxVy) + " m/s, tilt " + F2(maxTilt) + " deg)");
            Stop();
        }

        private IEnumerator MirrorBrush()
        {
            float lateral = car.HalfWidth + 0.12f + 0.15f;
            bench.Launch(TestDriveCrashBench.Target.Pole, 15f, lateral);
            Physics.SyncTransforms();
            Vector3 pole = bench.Obstacle != null ? bench.Obstacle.transform.position : Vector3.zero;
            float end = Time.time + 9f;
            int impacts = crash.ImpactsRaised;
            while (Time.time < end && Vector3.Dot(car.transform.position - pole, car.transform.forward) < car.HalfLength + 1.5f) yield return null;
            yield return Wait(0.3f);
            car.Body.isKinematic = true;
            TestDriveCarParts.Part right = parts.Find(TestDriveCarParts.Kind.MirrorRight);
            WriteLine("RUN mirror15: pole at " + V(pole) + ", " + F2(lateral) + " m right of the centre line; touched " + parts.LastTouch + " at " +
                      F2(parts.LastTouchSpeed) + " m/s; body impacts " + (crash.ImpactsRaised - impacts) + "; parts: " + parts.Status());
            Expect(right != null && right.state == TestDriveCarParts.State.Detached, carKey + " mirror15: brushing a post at 15 km/h snaps the right mirror off (" +
                                                                                    (right != null ? right.state.ToString() : "no right mirror") + ")");
            yield return Wait(1f);
            yield return Shoot("damage_mirror15_car.png", Side(1f));
            if (right != null && right.node != null)
            {
                Vector3 at = right.node.position;
                yield return Shoot("damage_mirror15_on_road.png", new Pose(at + new Vector3(2.2f, 1.4f, -2.2f), at));
            }
            car.Body.isKinematic = false;
            yield return RepairAndVerify("mirror15");
        }

        private IEnumerator Windscreen()
        {
            yield return Hit(() => bench.Launch(TestDriveCrashBench.Target.Wall, 40f, 0f), 15f);
            float dv = crash.LastDeltaV;
            yield return Wait(1.5f);
            TestDriveCarParts.Part front = parts.Find(TestDriveCarParts.Kind.FrontBumper);
            TestDriveCarParts.Part hood = parts.Find(TestDriveCarParts.Kind.Hood);
            WriteLine("RUN windscreen40: dv " + F2(dv) + " m/s, crush F " + F2(deform != null ? deform.CrushFront : 0f) + "; glass: " + glass.Status() +
                      "; parts: " + parts.Status());
            Expect(glass.Cracks >= 1, carKey + " windscreen40: the windscreen cracks at 40 km/h into a wall (" + glass.Cracks + " cracks)");
            Expect(front != null && front.state == TestDriveCarParts.State.Loose, carKey + " windscreen40: the front bumper hangs (" + (front != null ? front.state.ToString() : "none") + ")");
            if (hood != null) Expect(hood.popped, carKey + " windscreen40: the bonnet latch pops");
            Stop();
            foreach (Transform t in car.GetComponentsInChildren<Transform>(false))
                if (t.name.StartsWith("Crack Decal"))
                {
                    MeshFilter mf = t.GetComponent<MeshFilter>();
                    MeshRenderer mr = t.GetComponent<MeshRenderer>();
                    WriteLine("DECAL " + t.name + " under " + t.parent.name + ": " + (mf != null && mf.sharedMesh != null ? mf.sharedMesh.vertexCount + " vertices" : "no mesh") +
                              ", world bounds " + (mr != null ? V(mr.bounds.center) + " size " + V(mr.bounds.size) : "?") + ", material " +
                              (mr != null && mr.sharedMaterial != null ? mr.sharedMaterial.name + " queue " + mr.sharedMaterial.renderQueue : "none"));
                }
            // The wall out of the way, so the street shows through the cracked glass.
            bench.ClearObstacle();
            yield return Wait(0.5f);
            yield return Shoot("damage_windscreen40_driver_day.png", null);
            yield return Shoot("damage_windscreen40_front_day.png", FrontRight());
            yield return Shoot("damage_windscreen40_glass_day.png", GlassView());
            SetHour(22f);
            car.SetLights(true);
            yield return Wait(1.5f);
            yield return Shoot("damage_windscreen40_driver_night.png", null);
            yield return Shoot("damage_windscreen40_glass_night.png", GlassView());
            SetHour(13f);
            car.SetLights(false);
            yield return RepairAndVerify("windscreen40");
        }

        private IEnumerator SideHit()
        {
            // The car parked across the road; a heavy block runs into its left front door at 30 km/h.
            Vector3 heading = Vector3.right;
            Vector3 start = Grounded(TestDriveCrashBench.SpawnPosition + new Vector3(0f, 0f, 12f));
            TestDriveCarGlass.Pane pane = null;
            foreach (TestDriveCarGlass.Pane p in glass.Panes)
                if (p.kind == TestDriveCarGlass.PaneKind.SideLeft && (pane == null || p.box.center.z > pane.box.center.z)) pane = p;
            float doorZ = pane != null ? pane.box.center.z : 0.2f;
            Quaternion facing = Quaternion.LookRotation(heading, Vector3.up);
            car.Park(start, facing);
            yield return null;
            yield return Wait(0.3f);
            // From the pose set, not the transform: an interpolated body shows its old pose for a frame after a jump.
            Matrix4x4 pose = Matrix4x4.TRS(start, facing, Vector3.one);
            Vector3 left = facing * Vector3.left;
            // The side-pole test: the car slides sideways at 30 km/h into a rigid post at its front door. The tyres are let
            // go sideways for the slide (no grip, so no roll and no slowing), as on ice.
            GameObject ram = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            ram.name = "Damage Check Post";
            ram.transform.localScale = new Vector3(0.3f, 1.5f, 0.3f);
            ram.transform.SetPositionAndRotation(pose.MultiplyPoint3x4(new Vector3(-(car.HalfWidth + 1.3f), 1.5f, doorZ)), facing);
            Paint(ram, new Color(0.3f, 0.32f, 0.35f));
            spawned.Add(ram);
            var grip = new float[car.Wheels.Count];
            for (int i = 0; i < car.Wheels.Count; i++)
            {
                WheelCollider wc = car.Wheels[i].collider;
                WheelFrictionCurve side = wc.sidewaysFriction;
                grip[i] = side.stiffness;
                side.stiffness = 0f;
                wc.sidewaysFriction = side;
            }
            car.SetSelector(TestDriveVehicle.Selector.N);
            car.Body.linearVelocity = left * (30f / 3.6f);
            car.Body.angularVelocity = Vector3.zero;
            Physics.SyncTransforms();
            int impacts = crash.ImpactsRaised;
            float end = Time.time + 3f;
            while (Time.time < end && crash.ImpactsRaised == impacts) yield return null;
            for (int i = 0; i < car.Wheels.Count; i++)
            {
                WheelCollider wc = car.Wheels[i].collider;
                WheelFrictionCurve side = wc.sidewaysFriction;
                side.stiffness = grip[i];
                wc.sidewaysFriction = side;
            }
            bool hit = crash.ImpactsRaised != impacts;
            float dv = hit ? crash.LastDeltaV : 0f;
            Vector3 point = car.transform.InverseTransformPoint(crash.LastPoint);
            TestDriveCrashClass kind = crash.LastClass;
            if (!hit) Fail(carKey + " side30: the post never reached the car (post at " + V(ram.transform.position) + ")");
            yield return Wait(0.4f);
            WriteLine("RUN side30: sliding sideways at 30 km/h into a post at the left front door: dv " + F2(dv) + " m/s, class " + kind + ", impact at car " + V(point) + ", pane box " +
                      (pane != null ? V(pane.box.center) + " size " + V(pane.box.size) : "none") + "; glass: " + glass.Status() + "; car at " + V(car.transform.position));
            Expect(glass.ShatteredPanes >= 1 && glass.ShardsEmitted > 0, carKey + " side30: a 30 km/h side hit shatters the side window (" + glass.Status() + ")");
            Vector3 c = car.transform.position;
            Vector3 cam = c + left * 3.6f + Vector3.up * 1.7f - heading * 2.2f;
            yield return Shoot("damage_side30_shards.png", new Pose(cam, c + left * 1.0f + Vector3.up * 0.5f), false);
            yield return Wait(0.35f);
            yield return Shoot("damage_side30_shards_late.png", new Pose(cam, c + left * 1.0f + Vector3.up * 0.5f), false);
            Vector3 door = car.transform.TransformPoint(new Vector3(-car.HalfWidth, 0f, doorZ));
            yield return Shoot("damage_side30_shards_close.png", new Pose(door + left * 1.3f + Vector3.up * 1.1f - heading * 0.6f, door + left * 0.4f), false);
            Stop();
            yield return RepairAndVerify("side30");
        }

        private IEnumerator PoleNight()
        {
            SetHour(22f);
            car.SetLights(true);
            yield return Wait(1f);
            yield return Hit(() => bench.Launch(TestDriveCrashBench.Target.Pole, 30f, -car.HalfWidth * 0.8f), 15f);
            float dv = crash.LastDeltaV;
            Vector3 point = car.transform.InverseTransformPoint(crash.LastPoint);
            // The launch parks the car first, which switches the lights off: on again, as a driver at night has them.
            car.SetLights(true);
            yield return Wait(1.2f);
            Stop();
            TestDriveLampState lamps = TestDriveLampState.Of(car.transform);
            WriteLine("RUN pole30night: dv " + F2(dv) + " m/s, class " + crash.LastClass + ", impact at car " + V(point) + "; lamp centres FL " +
                      V(glass.LampCentre(0)) + " FR " + V(glass.LampCentre(1)) + "; glass: " + glass.Status());
            Expect(lamps.Broken[TestDriveLampState.FrontLeft] && !lamps.Broken[TestDriveLampState.FrontRight],
                carKey + " pole30night: the front-left pole hit kills the left headlight and spares the right (" + glass.Status() + ")");
            // Pulled back from the pole so the lamps show.
            car.Body.isKinematic = true;
            Vector3 back = car.transform.position - car.transform.forward * 2.5f;
            car.transform.position = back;
            car.Body.position = back;
            Physics.SyncTransforms();
            bench.ClearObstacle();
            car.SetLights(true);
            yield return Wait(0.8f);
            Transform t = car.transform;
            yield return Shoot("damage_pole30_night_front.png", new Pose(t.TransformPoint(new Vector3(0.3f, 1.1f, car.HalfLength + 5f)),
                t.TransformPoint(new Vector3(0f, 0.6f, car.HalfLength))));
            yield return Shoot("damage_pole30_night_driver.png", null);
            SetHour(13f);
            car.SetLights(false);
            car.Body.isKinematic = false;
            yield return RepairAndVerify("pole30night");
        }

        // ---------------------------------------------------------------- traffic

        private IEnumerator Traffic()
        {
            var agents = new List<ExteriorTrafficCarAgent>();
            foreach (KeyValuePair<GameObject, bool> h in hidden)
            {
                ExteriorTrafficCarAgent a = h.Key != null ? h.Key.GetComponent<ExteriorTrafficCarAgent>() : null;
                if (a != null) agents.Add(a);
            }
            agents.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
            ExteriorTrafficCarAgent lead = null, follower = null;
            // Cars the variety spawned face the way they drive; prefer them (and no heavy vehicles).
            for (int pass = 0; pass < 2 && (lead == null || follower == null); pass++)
                foreach (ExteriorTrafficCarAgent a in agents)
                {
                    if (Heavy(a.name) || a == lead || a == follower) continue;
                    if (pass == 0 && !a.name.StartsWith("Traffic Vehicle (")) continue;
                    if (lead == null) lead = a;
                    else if (follower == null) { follower = a; break; }
                }
            if (lead == null || follower == null)
            {
                Fail(carKey + " traffic30: not two traffic cars to stage");
                yield break;
            }
            // A straight two-waypoint loop along the avenue's eastbound lane.
            var a0 = new GameObject("Damage Check Route A").transform;
            var a1 = new GameObject("Damage Check Route B").transform;
            a0.position = Grounded(AvenueStart - AvenueHeading * 40f);
            a1.position = Grounded(AvenueStart + AvenueHeading * 160f);
            spawned.Add(a0.gameObject);
            spawned.Add(a1.gameObject);
            var route = new[] { a0, a1 };
            object leadRoute = Member(lead, "route"), leadSignals = Member(lead, "signals"), leadCruise = Member(lead, "cruisingSpeed");
            object followRoute = Member(follower, "route"), followSignals = Member(follower, "signals"), followCruise = Member(follower, "cruisingSpeed");
            Vector3 leadAt = Grounded(AvenueStart + AvenueHeading * 32f);
            Place(lead, leadAt, route, 0.05f);
            Unhide(lead.gameObject);
            yield return Wait(0.6f);
            Vector3 leadBefore = lead.transform.position;
            float lighting = 22f;
            SetHour(lighting);
            car.SetLights(true);
            // The test car behind it at 30 km/h.
            int armedBefore = TestDriveTrafficCrash.Armings;
            float speedBefore = 0f, speedAfter = 0f;
            yield return Hit(() => bench.LaunchAt(Grounded(AvenueStart), AvenueHeading, 30f), 15f);
            speedBefore = crash.LastSpeedBefore;
            float dv = crash.LastDeltaV;
            TestDriveCrashClass kind = crash.LastClass;
            yield return Wait(0.25f);
            speedAfter = Vector3.Dot(car.Body.linearVelocity, AvenueHeading);
            yield return Wait(3f);
            Stop();
            Vector3 leadAfter = lead.transform.position;
            TestDriveDeform dented = lead.GetComponent<TestDriveDeform>();
            TestDriveLampState lamps = lead.GetComponent<TestDriveLampState>();
            WriteLine("RUN traffic30: hit '" + lead.name + "' at dv " + F2(dv) + " m/s (" + kind + "); test car " + F2(speedBefore * 3.6f) + " km/h before, " +
                      F2(speedAfter * 3.6f) + " km/h 0.25 s after; the traffic car moved " + F2(Vector3.Distance(leadBefore, leadAfter)) + " m (" +
                      V(leadBefore) + " -> " + V(leadAfter) + "); armings " + (TestDriveTrafficCrash.Armings - armedBefore) + "; its deformer " +
                      (dented != null ? dented.AppliedImpacts + " impacts, dent " + F2(dented.LargestDisplacement(Vector3.forward, out float _)) + " m" : "none") +
                      "; hazard " + (lamps != null && lamps.Hazard) + "; agent enabled " + lead.enabled + "; " + TestDriveTrafficCrash.LastEvent + "; " +
                      (TestDriveTrafficCrash.Instance != null ? TestDriveTrafficCrash.Instance.Status() : "no traffic crash response"));
            TestDriveCarGlass leadGlass = lead.GetComponent<TestDriveCarGlass>();
            WriteLine("RUN traffic30 lamps: " + (leadGlass != null ? leadGlass.Status() : "no lamp breakage") + "; decals: " + Decals(lead.transform));
            Expect(kind == TestDriveCrashClass.Car && dented != null && dented.AppliedImpacts > 0, carKey + " traffic30: rear-ending the traffic car dents it");
            Expect(lamps != null && lamps.Hazard && !lead.enabled, carKey + " traffic30: it stops with its hazard lights on");
            Expect(TestDriveTrafficCrash.Armings > armedBefore && Vector3.Distance(leadBefore, leadAfter) > 1.2f && speedAfter > 0.5f,
                carKey + " traffic30 (full response): it lurches forward (" + F2(Vector3.Distance(leadBefore, leadAfter)) + " m) and the test car slows rather than stopping dead (" +
                F2(speedAfter * 3.6f) + " km/h)");
            // Out of the lane, and another car comes along behind.
            Vector3 aside = Grounded(leadAfter - AvenueHeading * 14f + new Vector3(0f, 0f, 9f));
            car.Body.isKinematic = true;
            car.transform.SetPositionAndRotation(aside, Quaternion.LookRotation(-AvenueHeading, Vector3.up));
            car.Body.position = aside;
            car.Body.rotation = car.transform.rotation;
            Physics.SyncTransforms();
            Place(follower, Grounded(AvenueStart - AvenueHeading * 20f), route, 8f);
            Unhide(follower.gameObject);
            // It arrives in 8 to 10 s from 55 m back and stops short of the wreck.
            float queueEnd = Time.time + 16f;
            Vector3 f0 = follower.transform.position;
            while (Time.time < queueEnd)
            {
                f0 = follower.transform.position;
                yield return Wait(0.5f);
                if (Time.time > 9f + (queueEnd - 16f) && Vector3.Distance(f0, follower.transform.position) < 0.05f) break;
            }
            float gap = Vector3.Dot(lead.transform.position - follower.transform.position, AvenueHeading);
            float followerSpeed = Vector3.Distance(f0, follower.transform.position) / 0.5f;
            WriteLine("RUN traffic30 queue: '" + follower.name + "' stands " + F2(gap) + " m behind the wreck (centres) at " + F2(followerSpeed) + " m/s");
            yield return Shoot("damage_traffic30_wreck_night.png", new Pose(leadAfter + new Vector3(-9f, 2.2f, -5.5f), leadAfter + new Vector3(-3f, 0.6f, 0f)), false);
            yield return Wait(0.33f);
            yield return Shoot("damage_traffic30_wreck_night_b.png", new Pose(leadAfter + new Vector3(-9f, 2.2f, -5.5f), leadAfter + new Vector3(-3f, 0.6f, 0f)), false);
            Expect(followerSpeed < 0.3f && gap > 3f && gap < 14f, carKey + " traffic30: the next car queues behind the wreck (" + F2(gap) + " m, " + F2(followerSpeed) + " m/s)");
            // Away and looking away: towed.
            int tows = TestDriveTrafficCrash.Tows;
            Vector3 far = Grounded(leadAfter + AvenueHeading * 95f);
            car.transform.SetPositionAndRotation(far, Quaternion.LookRotation(AvenueHeading, Vector3.up));
            car.Body.position = far;
            car.Body.rotation = car.transform.rotation;
            Physics.SyncTransforms();
            yield return Wait(2f);
            WriteLine("RUN traffic30 tow: " + TestDriveTrafficCrash.LastEvent + "; '" + lead.name + "' now at " + V(lead.transform.position) + ", agent enabled " +
                      lead.enabled + ", hazard " + (lamps != null && lamps.Hazard) + ", dent " +
                      (dented != null ? F2(dented.LargestDisplacement(Vector3.forward, out float _)) + " m" : "none"));
            Expect(TestDriveTrafficCrash.Tows > tows && lead.enabled && (lamps == null || !lamps.Hazard), carKey + " traffic30: 60 m away and out of view, the wreck is towed and drives on repaired");
            // Back as they were.
            Restore(lead, leadRoute, leadSignals, leadCruise);
            Restore(follower, followRoute, followSignals, followCruise);
            Rehide(lead.gameObject);
            Rehide(follower.gameObject);
            SetHour(13f);
            car.SetLights(false);
            car.Body.isKinematic = false;
            yield return RepairAndVerify("traffic30");
        }

        private static string Decals(Transform root)
        {
            var sb = new StringBuilder();
            foreach (Transform t in root.GetComponentsInChildren<Transform>(false))
            {
                if (!t.name.StartsWith("Crack Decal")) continue;
                MeshFilter mf = t.GetComponent<MeshFilter>();
                MeshRenderer mr = t.GetComponent<MeshRenderer>();
                sb.Append(sb.Length > 0 ? "; " : "").Append(t.name).Append(' ').Append(mf != null && mf.sharedMesh != null ? mf.sharedMesh.vertexCount : 0)
                  .Append(" vertices, centre in car ").Append(mr != null ? V(root.InverseTransformPoint(mr.bounds.center)) : "?");
            }
            return sb.Length > 0 ? sb.ToString() : "none";
        }

        private static bool Heavy(string name)
        {
            foreach (string w in new[] { "bus", "fire", "garbage", "tow", "ambulance", "utility", "truck" })
                if (name.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        private void Place(ExteriorTrafficCarAgent agent, Vector3 at, Transform[] route, float speed)
        {
            agent.enabled = false;
            Rigidbody body = agent.GetComponent<Rigidbody>();
            agent.transform.SetPositionAndRotation(at, Quaternion.LookRotation(AvenueHeading, Vector3.up));
            if (body != null) { body.position = at; body.rotation = agent.transform.rotation; }
            agent.Configure(route, new ExteriorTrafficSignal[0], speed, speed);
            agent.SetStartIndex(1);
            agent.enabled = true;
            Physics.SyncTransforms();
        }

        private static void Restore(ExteriorTrafficCarAgent agent, object route, object signals, object cruise)
        {
            if (agent == null) return;
            agent.Configure(route as Transform[], signals as ExteriorTrafficSignal[], cruise is float f ? f : 7.5f, 0f);
            MethodInfo nearest = typeof(ExteriorTrafficCarAgent).GetMethod("NearestTargetIndex", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            if (nearest != null && route is Transform[] path)
                agent.SetStartIndex((int)nearest.Invoke(null, new object[] { path, agent.transform.position, agent.transform.forward }));
        }

        private void Unhide(GameObject go)
        {
            if (go != null) go.SetActive(true);
        }

        private void Rehide(GameObject go)
        {
            if (go != null) go.SetActive(false);
        }

        // ---------------------------------------------------------------- street, light, camera

        private void Hide(GameObject go)
        {
            if (go == null || !go.activeSelf) return;
            hidden.Add(new KeyValuePair<GameObject, bool>(go, true));
            go.SetActive(false);
        }

        private void Disable(Behaviour behaviour)
        {
            if (behaviour == null || !behaviour.enabled) return;
            disabled.Add(new KeyValuePair<Behaviour, bool>(behaviour, true));
            behaviour.enabled = false;
        }

        private void Determinism()
        {
            foreach (ExteriorPedestrianAgent agent in Object.FindObjectsByType<ExteriorPedestrianAgent>(FindObjectsSortMode.None)) Hide(agent.gameObject);
            foreach (ExteriorCyclistAgent agent in Object.FindObjectsByType<ExteriorCyclistAgent>(FindObjectsSortMode.None)) Hide(agent.gameObject);
            foreach (string name in new[] { "Street Life", "Shoppers", "Birds" }) Hide(GameObject.Find(name));
            foreach (ExteriorTrafficSignal signal in Object.FindObjectsByType<ExteriorTrafficSignal>(FindObjectsSortMode.None)) Disable(signal);
            foreach (MonoBehaviour behaviour in Object.FindObjectsByType<MonoBehaviour>(FindObjectsSortMode.None))
                if (behaviour != null && behaviour.GetType().Name == "TestDriveCurbStops") Disable(behaviour);
            foreach (ExteriorTrafficCarAgent agent in Object.FindObjectsByType<ExteriorTrafficCarAgent>(FindObjectsSortMode.None)) Hide(agent.gameObject);
            Physics.SyncTransforms();
        }

        private void SetHour(float hour)
        {
            if (world == null) return;
            MethodInfo setter = typeof(TestDriveDayNight).GetMethod("SetHour", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(float) }, null);
            if (setter != null) setter.Invoke(world, new object[] { hour });
            else
            {
                FieldInfo field = typeof(TestDriveDayNight).GetField("<Hour>k__BackingField", Private);
                MethodInfo apply = typeof(TestDriveDayNight).GetMethod("Apply", Private, null, Type.EmptyTypes, null);
                if (field != null && apply != null)
                {
                    field.SetValue(world, hour);
                    apply.Invoke(world, null);
                }
            }
            world.enabled = false;
        }

        private Vector3 Grounded(Vector3 p)
        {
            RaycastHit[] hits = Physics.RaycastAll(new Vector3(p.x, 8f, p.z), Vector3.down, 30f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            float best = float.PositiveInfinity, y = 0f;
            foreach (RaycastHit hit in hits)
            {
                if (car != null && hit.collider.transform.IsChildOf(car.transform)) continue;
                if (hit.collider.attachedRigidbody != null && !hit.collider.attachedRigidbody.isKinematic) continue;
                if (hit.collider.GetComponentInParent<ExteriorTrafficCarAgent>() != null) continue;
                if (hit.point.y > 2f || hit.distance >= best) continue;
                best = hit.distance;
                y = hit.point.y;
            }
            return new Vector3(p.x, y + 0.04f, p.z);
        }

        private void Paint(GameObject go, Color colour)
        {
            if (obstacleMaterial == null)
            {
                Shader lit = Shader.Find("Universal Render Pipeline/Lit");
                if (lit != null) obstacleMaterial = new Material(lit) { name = "Damage Check Obstacle" };
            }
            if (obstacleMaterial == null) return;
            var block = new MaterialPropertyBlock();
            block.SetColor("_BaseColor", colour);
            MeshRenderer r = go.GetComponent<MeshRenderer>();
            r.sharedMaterial = obstacleMaterial;
            r.SetPropertyBlock(block);
        }

        private struct Pose
        {
            public Vector3 position, lookAt;
            public Pose(Vector3 position, Vector3 lookAt) { this.position = position; this.lookAt = lookAt; }
        }

        private Pose FrontRight()
        {
            Transform c = car.transform;
            return new Pose(c.TransformPoint(new Vector3(2.9f, 1.3f, car.HalfLength + 0.4f)), c.TransformPoint(new Vector3(0f, 0.5f, car.HalfLength - 0.4f)));
        }

        private Pose Side(float side)
        {
            Transform c = car.transform;
            return new Pose(c.TransformPoint(new Vector3(side * 3.8f, 1.5f, car.HalfLength * 0.35f)), c.TransformPoint(new Vector3(0f, 0.6f, car.HalfLength * 0.6f)));
        }

        /// <summary>From ahead and above the bonnet, onto the windscreen.</summary>
        private Pose GlassView()
        {
            Transform c = car.transform;
            Bounds ws = new Bounds();
            bool found = false;
            foreach (TestDriveCarGlass.Pane p in glass.Panes)
                if (p.kind == TestDriveCarGlass.PaneKind.Windscreen) { if (!found) { ws = p.box; found = true; } else ws.Encapsulate(p.box); }
            Vector3 centre = found ? ws.center : new Vector3(0f, 1.1f, 0.8f);
            return new Pose(c.TransformPoint(centre + new Vector3(0.7f, 0.75f, 1.5f)), c.TransformPoint(centre + new Vector3(0.15f, -0.05f, 0f)));
        }

        private IEnumerator PartsShot(string file)
        {
            Transform c = car.transform;
            yield return Shoot(file, new Pose(c.TransformPoint(new Vector3(3.2f, 1.6f, car.HalfLength + 2.2f)), c.TransformPoint(new Vector3(0f, 0.7f, car.HalfLength * 0.3f))));
        }

        private void BeginFreeCamera(Vector3 position, Vector3 lookAt)
        {
            manager.enabled = false;
            Transform t = view.transform;
            if (!freeCamera)
            {
                savedParent = t.parent;
                savedLocalPosition = t.localPosition;
                savedLocalRotation = t.localRotation;
                savedFov = view.fieldOfView;
                freeCamera = true;
            }
            t.SetParent(null, true);
            t.SetPositionAndRotation(position, Quaternion.LookRotation(lookAt - position, Vector3.up));
            view.fieldOfView = 50f;
        }

        private void EndFreeCamera()
        {
            if (!freeCamera) return;
            freeCamera = false;
            if (view != null)
            {
                Transform t = view.transform;
                t.SetParent(savedParent, false);
                t.localPosition = savedLocalPosition;
                t.localRotation = savedLocalRotation;
                view.fieldOfView = savedFov;
            }
            if (manager != null) manager.enabled = true;
        }

        private IEnumerator Shoot(string file, Pose? pose, bool settle = true)
        {
            if (pose.HasValue) BeginFreeCamera(pose.Value.position, pose.Value.lookAt);
            if (settle) yield return Wait(0.3f);
            else yield return null;
            RenderTexture previous = view.targetTexture;
            view.targetTexture = target;
            view.aspect = (float)ShotWidth / ShotHeight;
            try { view.Render(); }
            finally
            {
                view.targetTexture = previous;
                view.ResetAspect();
            }
            RenderTexture active = RenderTexture.active;
            var small = RenderTexture.GetTemporary(ShotWidth, ShotHeight, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            Graphics.Blit(target, small);
            RenderTexture.active = small;
            var image = new Texture2D(ShotWidth, ShotHeight, TextureFormat.RGB24, false);
            image.ReadPixels(new Rect(0f, 0f, ShotWidth, ShotHeight), 0, 0, false);
            image.Apply(false);
            RenderTexture.active = active;
            RenderTexture.ReleaseTemporary(small);
            File.WriteAllBytes(Path.Combine(output, file), image.EncodeToPNG());
            Object.Destroy(image);
            EndFreeCamera();
            WriteLine("SHOT " + file);
        }
    }
}
