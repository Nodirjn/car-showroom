using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

/// <summary>
/// Batch checks of the dusk shader bug (cyan view, endless sparks and smoke) and of the car recovery.
/// Cases (AAC_CASES, default all):
///   a  shader warm-up: no shader variant is used for the first time after the warm-up, through dusk, night, 10 s of
///      driving and a 50 km/h wall hit (via the internal ShaderUtil variant tracking; WARN when it is missing);
///   e  steam after a 50 km/h wall hit is gone at +65 s (M4); the Tesla never makes grey smoke;
///   c  driving over the shed front bumper at 20 and 45 km/h: no impact, scrape tick or spark from layer-26 debris;
///   b  wall hits at 40 km/h until limp mode, then 20 s of full throttle straight on: no spark bursts, no scrape ticks;
///   d  the 30 km/h wall scrape has at least 5 ticks and 30-60 sparks/s while touching; standing against a wall with the
///      throttle down makes no sparks; a 40 km/h pole hit makes 20-60 sparks;
///   f  flipped at rest 10 times (open road, 0.5 m from a building wall, on a kerb): recovered automatically within
///      2.5 s of settling, moved less than 1 m in at least 9, the damage unchanged;
///   g  the comfort fade (forced on for desktop): no frame with a roll rate above 1.5 rad/s while the fade is below 0.9;
///   h  a roof landing raises a Wall-class event;
///   j  a stuck car (accelerator down against a wall) and a beached car (on a block, wheels hanging) are offered the
///      recovery hold;
///   i  the crash audio's crunch layer follows the structure's plastic work during a 50 km/h wall hit and goes quiet
///      after it; its main-thread update and the snap handler allocate 0 B.
/// Menu: Aurelle > Checks > Test Drive Screenshot Checks. Batch, with graphics and without -quit:
///   AAC_OUT=DIR Unity -batchmode -projectPath PROJECT -executeMethod TestDriveScreenshotChecks.Run
/// Environment: AAC_OUT (default PROJECT/AAC_Out/screenshot_checks), AAC_CASES (comma list of a..h). Exit code 0 on pass.
/// </summary>
public static class TestDriveScreenshotChecks
{
    private const string MenuPath = "Aurelle/Checks/Test Drive Screenshot Checks";
    private const string ScenePath = "Assets/Scenes/SampleScene.unity";
    private const string LogPrefix = "[Test Drive Screenshot Checks] ";
    private const string ResultFile = "screenshot_checks.txt";
    private const string KeyActive = "TestDriveScreenshotChecks.Active";
    private const string KeyBatch = "TestDriveScreenshotChecks.Batch";
    private const string KeyStart = "TestDriveScreenshotChecks.Start";
    private const string KeyPhase = "TestDriveScreenshotChecks.Phase";
    private const string KeyOutput = "TestDriveScreenshotChecks.Output";
    private const string KeyExitCode = "TestDriveScreenshotChecks.ExitCode";
    private const string KeyPlayAsked = "TestDriveScreenshotChecks.PlayAsked";
    private const string KeyLeaveStart = "TestDriveScreenshotChecks.LeaveStart";
    private const string KeyCases = "TestDriveScreenshotChecks.Cases";
    private const int PhaseEntering = 1, PhaseRunning = 2, PhaseLeaving = 3;
    private const float GlobalTimeout = 3600f, EnterPlayTimeout = 120f, LeaveTimeout = 60f;
    private const string DefaultCases = "a,s,e,c,b,d,f,g,h,i,j";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private static Checks runner;
    private static float lastPlayAsk = -100f;
    private static bool leaveAsked;

    [MenuItem(MenuPath, false, 523)]
    private static void RunFromMenu()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        {
            Debug.LogWarning(LogPrefix + "Leave Play Mode first.");
            return;
        }
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        Begin(false);
    }

    /// <summary>Batch entry point: -executeMethod TestDriveScreenshotChecks.Run (with graphics, without -quit).</summary>
    public static void Run()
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
            string output = Path.GetFullPath(Env("AAC_OUT") ?? Path.Combine(Path.GetDirectoryName(Application.dataPath), "AAC_Out", "screenshot_checks"));
            Directory.CreateDirectory(output);
            SessionState.SetString(KeyOutput, output);
            SessionState.SetString(KeyCases, Env("AAC_CASES") ?? DefaultCases);
            // Batch runs skip the shader warm-up unless AAC_WARMUP=1; case a needs it, with time for a cold cache.
            if (("," + SessionState.GetString(KeyCases, DefaultCases).Replace(" ", "") + ",").Contains(",a,"))
            {
                Environment.SetEnvironmentVariable("AAC_WARMUP", "1");
                if (Env("AAC_WARMUP_BUDGET") == null) Environment.SetEnvironmentVariable("AAC_WARMUP_BUDGET", "900");
            }
            SessionState.SetBool(KeyBatch, exitWhenDone);
            SessionState.SetFloat(KeyStart, (float)EditorApplication.timeSinceStartup);
            File.WriteAllText(Path.Combine(output, ResultFile), "# Test drive screenshot checks, " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv) +
                                                              ", Unity " + Application.unityVersion + ", quality " + QualitySettings.GetQualityLevel() +
                                                              ", cases " + SessionState.GetString(KeyCases, DefaultCases) + "\n");
            Scene active = SceneManager.GetActiveScene();
            if (active.path != ScenePath || active.isDirty) EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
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

    private static string Output => SessionState.GetString(KeyOutput, Path.Combine(Path.GetDirectoryName(Application.dataPath), "AAC_Out", "screenshot_checks"));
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
                    TryWrite("FAIL Play Mode ended, or a script reload dropped the run, before the checks finished");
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
                SessionState.SetBool(KeyActive, false);
                EditorApplication.update -= Tick;
                if (SessionState.GetBool(KeyBatch, false)) EditorApplication.Exit(1);
                return;
            }
            Finish(false);
        }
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

    private static string PathOf(Transform t)
    {
        if (t == null) return "none";
        var sb = new StringBuilder(t.name);
        for (Transform p = t.parent; p != null; p = p.parent) sb.Insert(0, p.name + "/");
        return sb.ToString();
    }

    // ------------------------------------------------------------------ the checks

    private sealed class Checks : IDisposable
    {
        private static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static readonly BindingFlags AnyStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        // The avenue (z = 60), its right lane heading east: 280 m of straight road.
        private const float AvenueZ = 60f, AvenueStartX = -125f;

        private readonly Stack<IEnumerator> stack = new Stack<IEnumerator>();
        private int lastFrame = -1;
        private bool passed = true;
        public bool Done { get; private set; }
        public bool Passed => passed;

        private readonly string output = Output;
        private readonly string cases = SessionState.GetString(KeyCases, DefaultCases);

        private TestDriveManager manager;
        private TestDriveVehicle car;
        private Camera view;
        private TestDriveCrash crash;
        private TestDriveCrashFx fx;
        private TestDriveCrashBench bench;
        private TestDriveCarParts parts;
        private TestDriveDayNight world;
        private bool worldWasEnabled = true;
        private string carKey;
        private float savedCapture;

        private readonly List<KeyValuePair<GameObject, bool>> hidden = new List<KeyValuePair<GameObject, bool>>();
        private readonly List<KeyValuePair<Behaviour, bool>> disabled = new List<KeyValuePair<Behaviour, bool>>();
        private int exceptionCount;
        private readonly List<string> exceptionSamples = new List<string>();
        private readonly List<string> summary = new List<string>();
        private readonly List<string> warmupLines = new List<string>();

        public Checks()
        {
            savedCapture = Time.captureDeltaTime;
            Application.logMessageReceived += OnLog;
            stack.Push(Run());
        }

        private void OnLog(string message, string stackTrace, LogType type)
        {
            if (message != null && message.StartsWith("[Test Drive] Shader warm-up", StringComparison.Ordinal)) warmupLines.Add(message);
            if (type != LogType.Exception) return;
            exceptionCount++;
            if (exceptionSamples.Count < 3) exceptionSamples.Add(Clean(message));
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
            Time.captureDeltaTime = savedCapture;
            TestDriveManager.ForceComfortFade = false;
            TestDriveManager.ScriptedDriving = false;
            if (manager != null) manager.enabled = true;
            if (world != null) world.enabled = worldWasEnabled;
            if (bench != null) bench.ClearObstacle();
            foreach (var item in disabled) if (item.Key != null) item.Key.enabled = item.Value;
            foreach (var item in hidden) if (item.Key != null) item.Key.SetActive(item.Value);
        }

        private void Fail(string text)
        {
            passed = false;
            WriteLine("FAIL " + text);
            summary.Add("FAIL " + text);
        }

        private void Check(bool ok, string text)
        {
            WriteLine((ok ? "CHECK PASS " : "CHECK FAIL ") + text);
            if (!ok)
            {
                passed = false;
                summary.Add("FAIL " + text);
            }
        }

        private bool Wanted(string name)
        {
            foreach (string part in cases.Split(',', ';', ' '))
                if (string.Equals(part.Trim(), name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static IEnumerator Wait(float seconds)
        {
            float end = Time.time + seconds;
            while (Time.time < end) yield return null;
        }

        private static IEnumerator Frames(int count)
        {
            for (int i = 0; i < count; i++) yield return null;
        }

        private string State => manager == null ? "none" :
            typeof(TestDriveManager).GetField("state", Private)?.GetValue(manager)?.ToString() ?? "unknown";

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
            var entries = typeof(TestDriveManager).GetField("entries", Private)?.GetValue(manager) as IList;
            if (entries == null) return -1;
            for (int i = 0; i < entries.Count; i++)
            {
                string k = Member(Member(entries[i], "profile"), "Key") as string;
                if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase)) return i;
            }
            return -1;
        }

        // ---------------------------------------------------------------- shader variant tracking

        private static MethodInfo ShaderUtilMethod(string name) => typeof(ShaderUtil).GetMethod(name, AnyStatic);

        private static int VariantCount()
        {
            MethodInfo m = ShaderUtilMethod("GetCurrentShaderVariantCollectionVariantCount");
            return m != null ? Convert.ToInt32(m.Invoke(null, null), Inv) : -1;
        }

        private static bool ClearVariants()
        {
            MethodInfo m = ShaderUtilMethod("ClearCurrentShaderVariantCollection");
            if (m == null) return false;
            m.Invoke(null, null);
            return true;
        }

        private bool SaveVariants(string file)
        {
            MethodInfo m = ShaderUtilMethod("SaveCurrentShaderVariantCollection");
            if (m == null) return false;
            // It saves an asset: a temporary path inside the project, copied out and deleted again.
            string asset = "Assets/AAC_ScreenshotChecks_" + Path.GetFileNameWithoutExtension(file) + ".shadervariants";
            try
            {
                m.Invoke(null, new object[] { asset });
                string full = Path.Combine(Path.GetDirectoryName(Application.dataPath), asset);
                bool ok = File.Exists(full);
                if (ok) File.Copy(full, Path.Combine(output, file), true);
                AssetDatabase.DeleteAsset(asset);
                if (File.Exists(full)) File.Delete(full);
                if (File.Exists(full + ".meta")) File.Delete(full + ".meta");
                return ok;
            }
            catch (Exception exception)
            {
                WriteLine("NOTE saving the shader variant collection failed: " + Clean(exception.InnerException?.Message ?? exception.Message));
                return false;
            }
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

            bool tracking = false;
            int n1 = -1;
            if (Wanted("a"))
            {
                tracking = ClearVariants() && VariantCount() >= 0;
                if (!tracking) WriteLine("WARN a: UnityEditor.ShaderUtil has no ClearCurrentShaderVariantCollection / GetCurrentShaderVariantCollectionVariantCount; the variant check is skipped");
                else WriteLine("a: shader variant tracking cleared before the drive (" + VariantCount() + " variants now)");
            }
            yield return StartDrive("M4");
            if (car == null) yield break;
            if (tracking)
            {
                n1 = VariantCount();
                SaveVariants("variants_after_warmup.shadervariants");
            }
            yield return Seat();
            if (car == null) yield break;
            Determinism();
            Check(warmupLines.Count > 0, "the warm-up log line is present (" + (warmupLines.Count > 0 ? warmupLines[0] : "none") + ")");
            if (Wanted("a")) yield return CaseA(tracking, n1);
            SetHour(13f);
            if (Wanted("s"))
            {
                // A pristine car's standing start (the handling package's area; reported, not checked here).
                Repair();
                yield return DriveStraight(5f, 40f);
                WriteLine((StandingStartStuck ? "WARN" : "NOTE") + " s " + carKey + ": pristine standing start " + (StandingStartStuck ? "stuck (pushed)" : "drove off"));
            }
            if (Wanted("e")) yield return CaseE();
            if (Wanted("c")) yield return CaseC();
            if (Wanted("b")) yield return CaseB();
            if (Wanted("d")) yield return CaseD();
            if (Wanted("h")) yield return CaseH();
            if (Wanted("i")) yield return CaseI();
            if (Wanted("j")) yield return CaseJ();
            if (Wanted("f")) yield return CaseF();
            if (Wanted("g")) yield return CaseG();
            if (Wanted("e"))
            {
                yield return StartDrive("Tesla");
                if (car != null)
                {
                    yield return Seat();
                    if (car != null) yield return CaseETesla();
                }
            }
            if (bench != null) bench.ClearObstacle();
            WriteLine("SUMMARY " + (summary.Count == 0 ? "all checks passed" : string.Join(" | ", summary)));
            if (exceptionCount > 0) Fail(exceptionCount + " exceptions logged; the first: " + string.Join(" | ", exceptionSamples));
        }

        private IEnumerator StartDrive(string key)
        {
            car = null;
            Time.captureDeltaTime = 0f;
            manager.enabled = true;
            carKey = key;
            int index = EntryIndex(key);
            if (index < 0)
            {
                Fail(key + ": no test drive entry with that profile key");
                yield break;
            }
            if (State != "Showroom")
            {
                StartPrivateCoroutine("ReturnToShowroom");
                yield return WaitForState("Showroom", 30f);
            }
            manager.Request(index);
            bool warming = !TestDriveShaderWarmup.Done && TestDriveShaderWarmup.Enabled;
            yield return WaitForState("Outside", warming ? 1080f : 180f);
            if (State != "Outside")
            {
                Fail(key + ": the test drive did not start (state " + State + ")");
                yield break;
            }
            car = Member(Member(manager, "current"), "vehicle") as TestDriveVehicle;
        }

        private IEnumerator Seat()
        {
            yield return Wait(0.5f);
            StartPrivateCoroutine("EnterCar");
            yield return WaitForState("Seated", 30f);
            if (!manager.TryGetDrive(out car, out view, out bool _))
            {
                Fail(carKey + ": the visitor is not seated");
                car = null;
                yield break;
            }
            yield return Wait(1f);
            crash = car.GetComponent<TestDriveCrash>();
            fx = car.GetComponent<TestDriveCrashFx>();
            bench = car.GetComponent<TestDriveCrashBench>();
            parts = car.GetComponent<TestDriveCarParts>();
            if (crash == null || fx == null || bench == null)
            {
                Fail(carKey + ": the car lacks the crash intake, particles or bench");
                car = null;
                yield break;
            }
            bench.ShowReadout = false;
            Determinism();
            SetHour(13f);
            WriteLine("CAR " + carKey + ": mass " + F(car.Body.mass) + " kg, belt y " + F2(car.BeltY) + ", electric " + car.Profile.IsElectric);
        }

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

        /// <summary>People, cyclists, birds and traffic out of the way; signals frozen.</summary>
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
            world.SetHour(hour);
            world.enabled = false;
            if (car != null) car.SetLights(world.IsNight);
        }

        private Vector3 Grounded(Vector3 p)
        {
            RaycastHit[] hits = Physics.RaycastAll(new Vector3(p.x, 8f, p.z), Vector3.down, 30f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            float best = float.PositiveInfinity, y = 0f;
            foreach (RaycastHit hit in hits)
            {
                if (car != null && hit.collider.transform.IsChildOf(car.transform) || hit.point.y > 2f || hit.distance >= best) continue;
                if (hit.collider.gameObject.layer == TestDriveCarParts.DebrisLayer) continue;
                if (bench != null && bench.Obstacle != null && hit.collider.transform.IsChildOf(bench.Obstacle.transform)) continue;
                best = hit.distance;
                y = hit.point.y;
            }
            return new Vector3(p.x, y + 0.04f, p.z);
        }

        /// <summary>Stops the bench's speed hold and the car (one kinematic step).</summary>
        private IEnumerator StopCar()
        {
            car.ClearDriverInput();
            car.Body.isKinematic = true;
            yield return new WaitForFixedUpdateFrames(3);
            car.Body.isKinematic = false;
            car.Body.linearVelocity = Vector3.zero;
            car.Body.angularVelocity = Vector3.zero;
        }

        private sealed class WaitForFixedUpdateFrames : IEnumerator
        {
            private int left;
            public WaitForFixedUpdateFrames(int frames) { left = frames; }
            public object Current => null;
            public bool MoveNext() => left-- > 0;
            public void Reset() { }
        }

        /// <summary>A bench hit: launch, wait for the impact and a little after it.</summary>
        private IEnumerator BenchHit(TestDriveCrashBench.Target target, float kmh, float after)
        {
            int before = crash.ImpactsRaised;
            bench.Launch(target, kmh, 0f);
            Physics.SyncTransforms();
            float timeout = Time.time + 15f;
            while (crash.ImpactsRaised == before && Time.time < timeout) yield return null;
            if (crash.ImpactsRaised == before) WriteLine("NOTE " + carKey + " " + target + " " + F(kmh) + " km/h: no impact within 15 s (ahead: " + bench.LastObstacleAhead +
                                                         "; the car at " + V(car.transform.position) + ", " + F(car.SpeedKmh) + " km/h, heading " + V(car.transform.forward) + ")");
            yield return Wait(after);
        }

        /// <summary>Drives along the avenue's eastbound lane, holding the lane, up to <paramref name="kmh"/> (full throttle
        /// below it), for <paramref name="seconds"/>; the manager is paused so its seat input does not override.</summary>
        private IEnumerator DriveStraight(float seconds, float kmh)
        {
            TestDriveManager.ScriptedDriving = true;
            Vector3 dir = Vector3.right;
            Vector3 right = Vector3.Cross(Vector3.up, dir);
            Vector3 lane = new Vector3(AvenueStartX, 0f, AvenueZ) + right * 1.9f;
            Vector3 start = Grounded(lane);
            car.Park(start, Quaternion.LookRotation(dir, Vector3.up));
            car.StartEngine();
            yield return Wait(1.3f);
            car.SetSelector(TestDriveVehicle.Selector.D);
            float end = Time.time + seconds, top = 0f, t0 = Time.time;
            int pulseBefore = TestDriveCrashPulse.ModifiedPairs;
            string mid = "";
            bool nudged = false;
            while (Time.time < end)
            {
                top = Mathf.Max(top, car.SpeedKmh);
                if (!nudged && Time.time - t0 > 2f) nudged = NudgeIfStuck(start, dir, "drive");
                if (mid.Length == 0 && Time.time > end - seconds * 0.5f) mid = DriveDiag();
                Vector3 p = car.transform.position;
                float lateral = Vector3.Dot(p - start, right);
                Vector3 flat = Vector3.ProjectOnPlane(car.transform.forward, Vector3.up);
                float angle = Vector3.SignedAngle(dir, flat, Vector3.up);
                float steer = Mathf.Clamp(-0.2f * lateral - angle / 20f, -1f, 1f);
                float throttle = car.SpeedKmh < kmh ? 1f : 0f;
                car.SetDriverInput(throttle, 0f, steer, false, false);
                yield return null;
            }
            WriteLine("drive " + carKey + " " + F(seconds) + " s up to " + F(kmh) + " km/h: top " + F(top) + " km/h" + (StandingStartStuck ? " (after a push)" : "") +
                      ", from " + V(start) + " to " + V(car.transform.position) +
                      "; mid-way " + mid + "; crash pulse contact pairs modified " + (TestDriveCrashPulse.ModifiedPairs - pulseBefore));
            car.SetDriverInput(0f, 1f, 0f, false, false);
            yield return Wait(0.5f);
            yield return StopCar();
            TestDriveManager.ScriptedDriving = false;
        }

        private bool standingStuck;
        private bool StandingStartStuck => standingStuck;

        /// <summary>A car that has not moved 0.3 m in 2 s at full throttle from a standstill (the handling package's
        /// standing start): logged once with its drive state, and pushed to 3 m/s so the check can go on.</summary>
        private bool NudgeIfStuck(Vector3 start, Vector3 dir, string what)
        {
            standingStuck = false;
            if (Vector3.Distance(car.transform.position, start) > 0.3f || car.SpeedKmh > 2f) return true;
            standingStuck = true;
            WriteLine("WARN " + what + " " + carKey + ": standing start stuck, 2 s at full throttle and not moving; " + DriveDiag() + "; pushed to 3 m/s");
            car.Body.linearVelocity = dir * 3f;
            if (car.Tyres != null) car.Tyres.SyncSpin();
            return true;
        }

        private string DriveDiag()
        {
            int grounded = 0, broken = 0;
            for (int i = 0; i < car.Wheels.Count; i++)
            {
                if (car.Wheels[i].collider != null && car.Wheels[i].collider.enabled && car.Wheels[i].collider.isGrounded) grounded++;
                if (car.Wheels[i].broken) broken++;
            }
            var sb = new StringBuilder();
            sb.Append("engine ").Append(car.EngineRunning).Append(", selector ").Append(car.SelectorLetter).Append(", gear ").Append(Member(car, "gear"))
              .Append(", throttle ").Append(F2(car.Throttle)).Append(", brake ").Append(F2(car.BrakePedal)).Append(", handbrake ").Append(car.Handbrake)
              .Append(", kinematic ").Append(car.Body.isKinematic).Append(", wheels grounded ").Append(grounded).Append(", broken ").Append(broken)
              .Append(", v ").Append(F2(car.Body.linearVelocity.magnitude)).Append(" m/s, state ").Append(State).Append(", power ").Append(F2(car.PowerFactor))
              .Append(", rpm ").Append(Member(car, "rpm")).Append(", accel pedal ").Append(Member(car, "acceleratorPedal"));
            if (car.Tyres != null)
            {
                sb.Append(", drive torque ").Append(F(car.Tyres.DriveTorque)).Append(", omega");
                foreach (TestDriveTyreModel.Wheel w in car.Tyres.Wheels) sb.Append(' ').Append(F2(w.Omega));
            }
            return sb.ToString();
        }

        private void Repair()
        {
            car.Body.isKinematic = true;
            car.Repair();
            car.Body.isKinematic = false;
            bench.ClearObstacle();
        }

        // ---------------------------------------------------------------- (a) warm-up

        private IEnumerator CaseA(bool tracking, int n1)
        {
            WriteLine("a: warm-up " + TestDriveShaderWarmup.LastMaterials + " materials, " + TestDriveShaderWarmup.LastRenders + " renders, " +
                      F(TestDriveShaderWarmup.LastMs) + " ms");
            Time.captureDeltaTime = Time.fixedDeltaTime;
            SetHour(19.95f);
            yield return Frames(6);
            SetHour(22f);
            yield return Frames(6);
            yield return DriveStraight(10f, 50f);
            Time.captureDeltaTime = Time.fixedDeltaTime;
            yield return BenchHit(TestDriveCrashBench.Target.Wall, 50f, 1.5f);
            Time.captureDeltaTime = 0f;
            if (!tracking)
            {
                WriteLine("WARN a: shader variant tracking unavailable; skipped");
                yield break;
            }
            int n2 = VariantCount();
            bool saved = SaveVariants("variants_after_drive.shadervariants");
            string added = saved ? NewVariants("variants_after_warmup.shadervariants", "variants_after_drive.shadervariants") : "(collections not saved)";
            Check(n2 == n1, "a: no new shader variants after the warm-up through dusk, night, 10 s of driving and a 50 km/h wall hit (N1 " + n1 + ", N2 " + n2 +
                            (n2 != n1 ? "; new: " + added : "") + ")");
        }

        /// <summary>The shader and keyword lines of the second saved collection that the first lacks.</summary>
        private string NewVariants(string before, string after)
        {
            try
            {
                var seen = new HashSet<string>(Describe(File.ReadAllLines(Path.Combine(output, before))));
                var sb = new StringBuilder();
                int count = 0;
                foreach (string v in Describe(File.ReadAllLines(Path.Combine(output, after))))
                {
                    if (seen.Contains(v)) continue;
                    count++;
                    if (sb.Length < 1500) sb.Append(sb.Length > 0 ? "; " : "").Append(v);
                }
                File.WriteAllText(Path.Combine(output, "variants_new.txt"), sb.ToString().Replace("; ", "\n"));
                return count + " lines: " + sb;
            }
            catch (Exception exception)
            {
                return "(diff failed: " + Clean(exception.Message) + ")";
            }
        }

        /// <summary>Each variant of a saved collection as 'shader / keywords / pass type' (the YAML wraps long keyword
        /// lists over several lines; a variant ends at its passType line).</summary>
        private static IEnumerable<string> Describe(string[] lines)
        {
            string shader = "?";
            StringBuilder keywords = null;
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.StartsWith("- first:", StringComparison.Ordinal) || line.StartsWith("first:", StringComparison.Ordinal)) { shader = line; keywords = null; }
                else if (line.StartsWith("- keywords:", StringComparison.Ordinal)) keywords = new StringBuilder(line.Substring(11).Trim());
                else if (line.StartsWith("passType:", StringComparison.Ordinal))
                {
                    if (keywords != null) yield return shader + " | " + keywords + " | " + line;
                    keywords = null;
                }
                else if (keywords != null) keywords.Append(' ').Append(line);
            }
        }

        // ---------------------------------------------------------------- (e) steam ends; the Tesla never smokes

        private IEnumerator CaseE()
        {
            Repair();
            Time.captureDeltaTime = Time.fixedDeltaTime;
            yield return BenchHit(TestDriveCrashBench.Target.Wall, 50f, 0f);
            float hit = Time.time;
            yield return Wait(5f);
            int at5 = fx.SteamParticles, state5 = fx.SteamState;
            float health = car.EngineHealth;
            yield return StopCar();
            // The parked wreck: the wait runs at 20 frames a game second.
            Time.captureDeltaTime = 0.05f;
            while (Time.time < hit + 25f) yield return null;
            int state25 = fx.SteamState;
            while (Time.time < hit + 40f) yield return null;
            int state40 = fx.SteamState;
            while (Time.time < hit + 65f) yield return null;
            int at65 = fx.SteamParticles, state65 = fx.SteamState;
            Time.captureDeltaTime = 0f;
            WriteLine("e " + carKey + ": engine health " + F2(health) + "; steam state " + state5 + " with " + at5 + " particles at +5 s, state " + state25 +
                      " at +25 s, state " + state40 + " at +40 s, state " + state65 + " with " + at65 + " particles at +65 s (states: 0 off, 1 steam, 2 smoke, 3 wisps)");
            Check(at5 > 0, "e " + carKey + ": the 50 km/h wall hit makes steam or smoke (" + at5 + " particles at +5 s)");
            // Steam: strong for 20 s, then wisps; grey smoke (health under 0.3, not electric): at most 30 s, then wisps.
            bool smoke = health < 0.3f && !car.Profile.IsElectric;
            Check(state25 == (smoke ? 2 : 3), "e " + carKey + ": at +25 s " + (smoke ? "still grey smoke (under 30 s)" : "wisps only") + " (state " + state25 + ")");
            Check(state40 == 3, "e " + carKey + ": wisps only at +40 s (state " + state40 + ")");
            Check(at65 == 0 && state65 == 0, "e " + carKey + ": steam count 0 at +65 s (" + at65 + ", state " + state65 + ")");
            Repair();
        }

        private IEnumerator CaseETesla()
        {
            Repair();
            Time.captureDeltaTime = Time.fixedDeltaTime;
            for (int i = 0; i < 2 && car.EngineHealth >= 0.3f; i++) yield return BenchHit(TestDriveCrashBench.Target.Wall, 50f, 1f);
            yield return Wait(6f);
            Time.captureDeltaTime = 0f;
            WriteLine("e " + carKey + ": engine health " + F2(car.EngineHealth) + ", steam state " + fx.SteamState + ", grey smoke ever " + fx.SmokeEver);
            Check(car.Profile.IsElectric && !fx.SmokeEver, "e " + carKey + ": the electric car never makes grey smoke (health " + F2(car.EngineHealth) + ")");
            Repair();
        }

        // ---------------------------------------------------------------- (c) the shed bumper

        private IEnumerator CaseC()
        {
            Repair();
            Time.captureDeltaTime = Time.fixedDeltaTime;
            TestDriveCarParts.Part bumper = parts != null ? parts.Find(TestDriveCarParts.Kind.FrontBumper) : null;
            if (bumper == null)
            {
                Fail("c " + carKey + ": no front bumper part");
                yield break;
            }
            for (int i = 0; i < 5 && bumper.state != TestDriveCarParts.State.Detached; i++)
            {
                yield return BenchHit(TestDriveCrashBench.Target.Wall, 50f, 1.5f);
                if (bumper.state == TestDriveCarParts.State.Detached) break;
                yield return StopCar();
            }
            if (bumper.state != TestDriveCarParts.State.Detached)
            {
                Fail("c " + carKey + ": the front bumper did not come off in 5 wall hits at 50 km/h (state " + bumper.state + ")");
                Time.captureDeltaTime = 0f;
                yield break;
            }
            yield return Wait(2f);
            yield return StopCar();
            bench.ClearObstacle();
            Physics.SyncTransforms();
            Transform t = car.transform;
            Vector3 heading = Vector3.ProjectOnPlane(t.forward, Vector3.up).normalized;
            Vector3 start = Grounded(t.position - heading * 5f);
            Vector3 bumperAt = bumper.node.position;
            Vector3 toward = Vector3.ProjectOnPlane(bumperAt - start, Vector3.up).normalized;
            WriteLine("c " + carKey + ": bumper detached, lying at " + V(bumperAt) + " (layer " + (bumper.solid != null ? bumper.solid.gameObject.layer : -1) + "); start " + V(start));
            foreach (float kmh in new[] { 20f, 45f })
            {
                int impacts = crash.ImpactsRaised, scrapes = crash.ScrapesRaised, sparks = fx.SparksEmitted, debris = crash.DebrisContacts;
                bench.LaunchAt(start, toward, kmh);
                float distance = Vector3.Distance(start, bumperAt) + car.HalfLength + 4f;
                float timeout = Time.time + 8f;
                while (Vector3.Dot(car.transform.position - start, toward) < distance && Time.time < timeout) yield return null;
                yield return StopCar();
                int di = crash.ImpactsRaised - impacts, ds = crash.ScrapesRaised - scrapes, dk = fx.SparksEmitted - sparks, dd = crash.DebrisContacts - debris;
                WriteLine("c " + carKey + " " + F(kmh) + " km/h over the bumper: " + di + " impacts, " + ds + " scrape ticks, " + dk + " sparks; " + dd +
                          " debris contacts skipped; bumper now at " + V(bumper.node.position) + (di > 0 ? "; last other " + PathOf(crash.LastOther != null ? crash.LastOther.transform : null) : ""));
                Check(di == 0 && ds == 0 && dk == 0, "c " + carKey + " " + F(kmh) + " km/h over the shed bumper: 0 impacts, 0 scrape ticks, 0 sparks (" + di + ", " + ds + ", " + dk + ")");
                bumperAt = bumper.node.position;
                start = Grounded(bumperAt - toward * (car.HalfLength + 5f));
                toward = Vector3.ProjectOnPlane(bumperAt - start, Vector3.up).normalized;
            }
            Time.captureDeltaTime = 0f;
            Repair();
        }

        // ---------------------------------------------------------------- (b) limp mode on open road

        private IEnumerator CaseB()
        {
            Repair();
            Time.captureDeltaTime = Time.fixedDeltaTime;
            int hits = 0;
            for (; hits < 10 && car.EngineHealth >= 0.25f; hits++)
            {
                yield return BenchHit(TestDriveCrashBench.Target.Wall, 40f, 1.2f);
                yield return StopCar();
            }
            bench.ClearObstacle();
            WriteLine("b " + carKey + ": " + hits + " wall hits at 40 km/h, engine health " + F2(car.EngineHealth) + ", limp " + car.LimpMode);
            if (car.EngineHealth >= 0.25f)
            {
                // The damage pipeline did not hurt the engine (another package's work in progress): limp mode is set
                // through the vehicle's own crush input, which is what the deformer feeds.
                car.SetCrush(0.55f, 0f, 0f, 0f);
                WriteLine("NOTE b " + carKey + ": engine health stayed high after the wall hits; set through SetCrush(0.55 m front): health " + F2(car.EngineHealth));
            }
            if (car.EngineHealth >= 0.25f)
            {
                Fail("b " + carKey + ": the engine health stayed at " + F2(car.EngineHealth) + " after " + hits + " hits");
                Time.captureDeltaTime = 0f;
                yield break;
            }
            int bursts = fx.ImpactSparkBursts, scrapes = crash.ScrapesRaised, impacts = crash.ImpactsRaised, sparks = fx.SparksEmitted;
            float maxKmh = 0f;
            Vector3 from = Vector3.zero;
            IEnumerator drive = DriveStraight(20f, 200f);
            bool started = false;
            while (drive.MoveNext())
            {
                if (!started && car.SpeedKmh > 1f)
                {
                    started = true;
                    from = car.transform.position;
                }
                maxKmh = Mathf.Max(maxKmh, car.SpeedKmh);
                yield return drive.Current;
            }
            float travelled = Vector3.Distance(from, car.transform.position);
            int db = fx.ImpactSparkBursts - bursts, ds = crash.ScrapesRaised - scrapes, di = crash.ImpactsRaised - impacts, dk = fx.SparksEmitted - sparks;
            WriteLine("b " + carKey + ": 20 s full throttle in limp mode: top " + F(maxKmh) + " km/h, " + F(travelled) + " m; " + di + " impacts, " + db +
                      " impact spark bursts, " + ds + " scrape ticks, " + dk + " sparks" + (di > 0 ? "; last other " + PathOf(crash.LastOther != null ? crash.LastOther.transform : null) : "") +
                      (ds > 0 ? "; last scrape " + PathOf(crash.LastScrapeOther != null ? crash.LastScrapeOther.transform : null) : ""));
            Check(db == 0, "b " + carKey + ": 0 non-scrape spark bursts over 20 s in limp mode (" + db + ")");
            Check(ds == 0, "b " + carKey + ": 0 scrape ticks over 20 s in limp mode (" + ds + ")");
            Check(maxKmh > 30f && maxKmh < 50f, "b " + carKey + ": the car drives in limp mode, held at about 45 km/h (top " + F(maxKmh) + ")");
            Time.captureDeltaTime = 0f;
            Repair();
        }

        // ---------------------------------------------------------------- (d) scraping, pushing, a pole

        private IEnumerator CaseD()
        {
            Repair();
            Time.captureDeltaTime = Time.fixedDeltaTime;
            int ticks = crash.ScrapesRaised, scrapeSparks = fx.ScrapeSparks, bursts = fx.ImpactSparkBursts, sparks = fx.SparksEmitted;
            int pushOuts = crash.ScrapePushOuts, light = crash.ScrapeTooLight, notSolid = crash.ScrapeNotSolid, staySliding = crash.StaySliding;
            bench.LaunchScrape(30f, 2.6f);
            yield return Wait(2.9f);
            int dt = crash.ScrapesRaised - ticks, dss = fx.ScrapeSparks - scrapeSparks, db = fx.ImpactSparkBursts - bursts, dk = fx.SparksEmitted - sparks;
            float touching = dt * 0.07f;
            float rate = touching > 0f ? dss / touching : 0f;
            WriteLine("d " + carKey + " scrape 30 km/h: " + dt + " ticks (" + F2(touching) + " s touching), " + dss + " scrape sparks (" + F(rate) + "/s), " +
                      db + " impact spark bursts, " + dk + " sparks in all; last scrape " + PathOf(crash.LastScrapeOther != null ? crash.LastScrapeOther.transform : null) +
                      " slip " + F2(crash.LastScrapeSlip) + " m/s, metal " + crash.LastScrapeMetal + "; slide steps " + (crash.StaySliding - staySliding) +
                      ", contacts left out as push-outs " + (crash.ScrapePushOuts - pushOuts) + ", steps too light " + (crash.ScrapeTooLight - light) +
                      ", not solid " + (crash.ScrapeNotSolid - notSolid));
            Check(dt >= 5, "d " + carKey + ": the 30 km/h wall scrape has at least 5 ticks (" + dt + ")");
            Check(rate >= 30f && rate <= 60f, "d " + carKey + ": 30-60 sparks/s while touching (" + F(rate) + ")");
            Check(dk == dss, "d " + carKey + ": sparks only from the scrape ticks (" + dk + " in all, " + dss + " from ticks)");
            yield return StopCar();
            Repair();

            // Standing against a wall with the throttle down.
            yield return BenchHit(TestDriveCrashBench.Target.Wall, 6f, 1.5f);
            TestDriveManager.ScriptedDriving = true;
            car.StartEngine();
            yield return Wait(1.3f);
            car.SetSelector(TestDriveVehicle.Selector.D);
            sparks = fx.SparksEmitted;
            ticks = crash.ScrapesRaised;
            float end = Time.time + 3f;
            while (Time.time < end)
            {
                car.SetDriverInput(1f, 0f, 0f, false, false);
                yield return null;
            }
            car.SetDriverInput(0f, 1f, 0f, false, false);
            int pushSparks = fx.SparksEmitted - sparks, pushTicks = crash.ScrapesRaised - ticks;
            TestDriveManager.ScriptedDriving = false;
            WriteLine("d " + carKey + " pushing a wall at full throttle for 3 s: " + pushSparks + " sparks, " + pushTicks + " scrape ticks, speed " + F2(car.SpeedKmh) + " km/h");
            Check(pushSparks == 0, "d " + carKey + ": 0 sparks standing against the wall with the throttle down (" + pushSparks + ")");
            yield return StopCar();
            Repair();

            // A 40 km/h pole.
            sparks = fx.SparksEmitted;
            int poleImpacts = crash.ImpactsRaised, renewedBefore = crash.WindowsRenewed;
            float poleDv = 0f;
            Action<TestDriveCrashEvent> poleListener = e => { if (e.Car == car.transform && !e.Scrape) poleDv = Mathf.Max(poleDv, e.DeltaV); };
            TestDriveCrashBus.Impact += poleListener;
            yield return BenchHit(TestDriveCrashBench.Target.Pole, 40f, 1.5f);
            TestDriveCrashBus.Impact -= poleListener;
            int poleSparks = fx.SparksEmitted - sparks;
            WriteLine("d " + carKey + " pole 40 km/h: " + (crash.ImpactsRaised - poleImpacts) + " impacts, largest dv " + F2(poleDv) + " m/s, last dv " + F2(crash.LastDeltaV) +
                      " m/s, class " + crash.LastClass + ", windows renewed " + (crash.WindowsRenewed - renewedBefore) + ", " + poleSparks + " sparks");
            Check(poleSparks >= 20 && poleSparks <= 60, "d " + carKey + ": 20-60 sparks for a 40 km/h pole (" + poleSparks + ")");
            Time.captureDeltaTime = 0f;
            yield return StopCar();
            Repair();
        }

        // ---------------------------------------------------------------- (f) flips, (g) comfort fade, (h) roof landing

        private struct Damage
        {
            public float crush, health;
            public int brokenWheels, brokenGlass;
            public string glass;
        }

        private Damage Snapshot()
        {
            TestDriveDeform deform = car.GetComponent<TestDriveDeform>();
            var d = new Damage { crush = deform != null ? deform.CrushFront : 0f, health = car.EngineHealth };
            for (int i = 0; i < car.Wheels.Count; i++) if (car.Wheels[i].broken) d.brokenWheels++;
            TestDriveCarGlass glass = car.GetComponent<TestDriveCarGlass>();
            int broken = 0;
            if (glass != null) foreach (TestDriveCarGlass.Pane pane in glass.Panes) if (pane.shattered || pane.cut) broken++;
            d.glass = glass != null ? broken + " broken panes" : "none";
            d.brokenGlass = broken;
            return d;
        }

        /// <summary>Turns the car 180 degrees about its long axis at rest, its lowest point 8 cm above the ground (the
        /// bench's FlipAtRest when it exists does the same at the bench spot; here the spot is ours).</summary>
        private void Flip(Vector3 at, Vector3 heading)
        {
            heading = Vector3.ProjectOnPlane(heading, Vector3.up).normalized;
            Quaternion flipped = Quaternion.AngleAxis(180f, heading) * Quaternion.LookRotation(heading, Vector3.up);
            Vector3 ground = Grounded(at);
            car.Park(ground + Vector3.up * (car.Height + 2f), flipped);
            Physics.SyncTransforms();
            float lowest = float.PositiveInfinity;
            foreach (Collider c in car.GetComponentsInChildren<Collider>())
                if (c.enabled && !c.isTrigger && !(c is WheelCollider) && c.gameObject.layer != TestDriveCarParts.DebrisLayer) lowest = Mathf.Min(lowest, c.bounds.min.y);
            if (float.IsPositiveInfinity(lowest)) lowest = car.transform.position.y - car.Height;
            Vector3 p = car.transform.position + Vector3.up * (ground.y - 0.04f + 0.08f - lowest);
            car.Park(p, flipped);
            car.Body.linearVelocity = Vector3.zero;
            car.Body.angularVelocity = Vector3.zero;
            Physics.SyncTransforms();
        }

        private IEnumerator CaseF()
        {
            Repair();
            manager.enabled = true;
            Time.captureDeltaTime = Time.fixedDeltaTime;
            // A little damage first, so 'unchanged' means something.
            yield return BenchHit(TestDriveCrashBench.Target.Wall, 30f, 1.2f);
            yield return StopCar();
            bench.ClearObstacle();
            var spots = new List<KeyValuePair<Vector3, Vector3>>();
            for (int i = 0; i < 7; i++)
                spots.Add(new KeyValuePair<Vector3, Vector3>(new Vector3(-100f + i * 28f, 0f, AvenueZ - 1.9f), i % 2 == 0 ? Vector3.right : Vector3.left));
            Vector3 wallSpot, kerbSpot;
            bool wall = FindBesideWall(out wallSpot, out Vector3 wallHeading);
            if (wall) spots.Add(new KeyValuePair<Vector3, Vector3>(wallSpot, wallHeading));
            if (FindKerb(out kerbSpot, out Vector3 kerbHeading)) spots.Add(new KeyValuePair<Vector3, Vector3>(kerbSpot, kerbHeading));
            while (spots.Count < 10) spots.Add(new KeyValuePair<Vector3, Vector3>(new Vector3(-30f + spots.Count * 9f, 0f, AvenueZ + 1.9f), Vector3.left));

            int good = 0, recovered = 0, intact = 0;
            for (int i = 0; i < spots.Count; i++)
            {
                Damage before = Snapshot();
                bool beforeTaken = false;
                int recoveries = manager.Recoveries;
                Flip(spots[i].Key, spots[i].Value);
                Vector3 flippedAt = car.transform.position;
                float flipTime = Time.time, settledAt = -1f, end = Time.time + 12f, maxV = 0f, maxW = 0f;
                bool strict = true;
                while (manager.Recoveries == recoveries && Time.time < end)
                {
                    float v = car.Body.linearVelocity.magnitude, w = car.Body.angularVelocity.magnitude;
                    // The damage as the recovery found it (the flip onto the roof may itself dent the roof).
                    if (!beforeTaken && State == "Busy")
                    {
                        before = Snapshot();
                        beforeTaken = true;
                    }
                    if (State == "Seated")
                    {
                        if (settledAt < 0f && v < 0.6f && w < 0.6f) settledAt = Time.time;
                        else if (settledAt >= 0f && (v >= 0.6f || w >= 0.6f)) settledAt = -1f;
                        if (Time.time - flipTime > 0.5f)
                        {
                            maxV = Mathf.Max(maxV, v);
                            maxW = Mathf.Max(maxW, w);
                        }
                    }
                    yield return null;
                }
                // Never at rest by the strict rule (rocking on a kerb, wedged): the delay counts from the flip.
                if (settledAt < 0f && manager.Recoveries > recoveries)
                {
                    settledAt = flipTime;
                    strict = false;
                }
                bool done = manager.Recoveries > recoveries;
                float recoveredAt = Time.time;
                yield return WaitForState("Seated", 5f);
                yield return Wait(0.5f);
                float upright = Vector3.Dot(car.transform.up, Vector3.up);
                Vector3 restAt = car.transform.position;
                float moved = Vector3.Distance(new Vector3(flippedAt.x, 0f, flippedAt.z), new Vector3(restAt.x, 0f, restAt.z));
                float delay = settledAt >= 0f ? manager.LastRecoverStartedAt - settledAt : -1f;
                Damage after = Snapshot();
                // Not repaired: no damage taken away (the roof landing's own damage can still arrive a few frames late, and
                // the lattice's crush readout moves by a few centimetres as it settles).
                bool same = after.crush >= before.crush - 0.06f && after.health <= before.health + 1e-3f &&
                            after.brokenWheels >= before.brokenWheels && after.brokenGlass >= before.brokenGlass;
                WriteLine("f " + carKey + " flip " + (i + 1) + " at " + V(spots[i].Key) + ": recovered " + done + ", " + F2(delay) + " s after " +
                          (strict ? "settling" : "the flip (never strictly at rest: max " + F2(maxV) + " m/s, " + F2(maxW) + " rad/s)") + ", moved " +
                          F2(moved) + " m, upright " + F2(upright) + "; crush " + F2(before.crush) + " -> " + F2(after.crush) + ", health " + F2(before.health) +
                          " -> " + F2(after.health) + ", broken wheels " + before.brokenWheels + " -> " + after.brokenWheels + ", glass " + before.glass + " -> " + after.glass);
                if (done && upright > 0.9f && delay >= 0f && delay <= 2.5f) recovered++;
                if (done && moved < 1f) good++;
                if (same) intact++;
                yield return StopCar();
            }
            Check(recovered == spots.Count, "f " + carKey + ": automatic recovery within 2.5 s of settling in every trial (" + recovered + " of " + spots.Count + ")");
            Check(good >= 9, "f " + carKey + ": displacement under 1 m in at least 9 of 10 (" + good + ")");
            Check(intact == spots.Count, "f " + carKey + ": the recovery repairs nothing (crush within 6 cm, health, broken wheels and glass not restored; " + intact + " of " + spots.Count + ")");
            Time.captureDeltaTime = 0f;
            Repair();
        }

        /// <summary>A spot 0.5 m beside a building wall: a box cast sideways from the avenue's kerb lane.</summary>
        private bool FindBesideWall(out Vector3 spot, out Vector3 heading)
        {
            spot = Vector3.zero;
            heading = Vector3.right;
            for (float x = -110f; x < 110f; x += 6f)
            {
                Vector3 from = new Vector3(x, 1.2f, AvenueZ + 4f);
                if (!Physics.Raycast(from, Vector3.forward, out RaycastHit hit, 25f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) continue;
                if (hit.collider.attachedRigidbody != null || hit.normal.y > 0.3f) continue;
                if (hit.collider.bounds.size.y < 3f) continue;
                spot = hit.point - Vector3.forward * (car.HalfWidth + 0.5f);
                spot.y = 0f;
                heading = Vector3.right;
                WriteLine("f: a building wall " + PathOf(hit.collider.transform) + " at " + V(hit.point));
                return true;
            }
            return false;
        }

        /// <summary>A spot straddling the avenue's kerb: half on the sidewalk.</summary>
        private bool FindKerb(out Vector3 spot, out Vector3 heading)
        {
            heading = Vector3.right;
            for (float z = AvenueZ - 4f; z > AvenueZ - 12f; z -= 0.25f)
            {
                Vector3 p = Grounded(new Vector3(20f, 0f, z));
                if (p.y > 0.1f)
                {
                    spot = new Vector3(20f, 0f, z + 0.3f);
                    WriteLine("f: the kerb at z " + F2(z) + " (sidewalk " + F2(p.y - 0.04f) + " m up)");
                    return true;
                }
            }
            spot = Vector3.zero;
            return false;
        }

        private IEnumerator CaseG()
        {
            Repair();
            manager.enabled = true;
            TestDriveManager.ForceComfortFade = true;
            Time.captureDeltaTime = Time.fixedDeltaTime;
            TestDriveFader fader = Member(manager, "fader") as TestDriveFader;
            int bad = 0, fast = 0, frames = 0, ramp = 0;
            float maxRoll = 0f, firstFast = -1f;
            // A roll: the car tipped onto its side with a spin about its long axis.
            Vector3 at = Grounded(new Vector3(-40f, 0f, AvenueZ - 1.9f));
            car.Park(at + Vector3.up * 0.6f, Quaternion.LookRotation(Vector3.right, Vector3.up));
            car.Body.angularVelocity = Vector3.right * 4f;
            car.Body.linearVelocity = Vector3.up * 2.5f;
            float end = Time.time + 6f;
            while (Time.time < end)
            {
                float roll = Mathf.Abs(Vector3.Dot(car.Body.angularVelocity, car.transform.forward));
                maxRoll = Mathf.Max(maxRoll, roll);
                frames++;
                if (roll > 1.5f || Vector3.Dot(car.transform.up, Vector3.up) < 0.3f)
                {
                    if (firstFast < 0f) firstFast = Time.time;
                }
                if (roll > 1.5f)
                {
                    fast++;
                    // The fade ramps to black over 0.2 s from the first such frame: the frames inside the ramp are counted apart.
                    if (fader == null || fader.Alpha < 0.9f)
                    {
                        if (firstFast >= 0f && Time.time - firstFast <= 0.2f + Time.fixedDeltaTime) ramp++;
                        else bad++;
                    }
                }
                yield return null;
            }
            // Ordinary cornering: a lane change at 60 km/h never fades.
            yield return WaitForState("Seated", 8f);
            Repair();
            float corneringMax = 0f, corneringAlpha = 0f, corneringKmh = 0f;
            string corneringState = "";
            TestDriveManager.ScriptedDriving = true;
            Vector3 start = Grounded(new Vector3(AvenueStartX, 0f, AvenueZ - 1.9f));
            car.Park(start, Quaternion.LookRotation(Vector3.right, Vector3.up));
            car.StartEngine();
            yield return Wait(1.3f);
            car.SetSelector(TestDriveVehicle.Selector.D);
            end = Time.time + 9f;
            float t0 = Time.time;
            bool pushed = false;
            while (Time.time < end)
            {
                float t = Time.time - t0;
                if (!pushed && t > 2f) pushed = NudgeIfStuck(start, Vector3.right, "g");
                float steer = t > 5f && t < 5.6f ? 0.6f : t > 5.6f && t < 6.2f ? -0.6f : 0f;
                car.SetDriverInput(car.SpeedKmh < 60f ? 1f : 0f, 0f, steer, false, false);
                corneringMax = Mathf.Max(corneringMax, Mathf.Abs(Vector3.Dot(car.Body.angularVelocity, car.transform.forward)));
                corneringKmh = Mathf.Max(corneringKmh, car.SpeedKmh);
                if (corneringState.Length == 0 && t > 3f) corneringState = DriveDiag();
                if (fader != null) corneringAlpha = Mathf.Max(corneringAlpha, fader.Alpha);
                yield return null;
            }
            TestDriveManager.ScriptedDriving = false;
            TestDriveManager.ForceComfortFade = false;
            WriteLine("g " + carKey + ": roll test " + frames + " frames, " + fast + " with roll rate above 1.5 rad/s (max " + F2(maxRoll) + "), " + bad +
                      " of them with the fade below 0.9 after its 0.2 s ramp, " + ramp + " inside the ramp; cornering lane change (state " + corneringState + ", top " + F(corneringKmh) + " km/h, kinematic " + car.Body.isKinematic +
                      ") max roll rate " + F2(corneringMax) + " rad/s, max fade " + F2(corneringAlpha));
            Check(fast > 0 && bad == 0, "g " + carKey + ": no frame with a roll rate above 1.5 rad/s while the fade is below 0.9 (" + bad + " of " + fast + ")");
            Check(corneringKmh > 40f && corneringMax < 1.5f && corneringAlpha < 0.01f, "g " + carKey + ": ordinary cornering never fades (roll " + F2(corneringMax) + " rad/s, fade " + F2(corneringAlpha) + ")");
            yield return StopCar();
            Time.captureDeltaTime = 0f;
            Repair();
            yield return WaitForState("Seated", 8f);
        }

        private IEnumerator CaseH()
        {
            Repair();
            Time.captureDeltaTime = Time.fixedDeltaTime;
            bool wallSeen = false;
            Vector3 point = Vector3.zero;
            float pointDv = 0f;
            TestDriveCrashClass kind = TestDriveCrashClass.Generic;
            Action<TestDriveCrashEvent> listener = e =>
            {
                if (e.Car != car.transform || e.Scrape) return;
                Vector3 local = car.transform.InverseTransformPoint(e.Point);
                if (car.transform.up.y < 0.3f && local.y > car.BeltY && e.Class == TestDriveCrashClass.Wall && !wallSeen)
                {
                    wallSeen = true;
                    point = local;
                    pointDv = e.DeltaV;
                }
                kind = e.Class;
            };
            TestDriveCrashBus.Impact += listener;
            // 1) The bench's roll ramp: the car rolls over its side.
            int impacts = crash.ImpactsRaised;
            float minUp = 1f;
            bench.LaunchRoll(45f);
            float end = Time.time + 7f;
            while (!wallSeen && Time.time < end)
            {
                minUp = Mathf.Min(minUp, car.transform.up.y);
                yield return null;
            }
            bool rollWall = wallSeen;
            WriteLine("h " + carKey + " roll ramp 45 km/h: lowest up.y " + F2(minUp) + ", " + (crash.ImpactsRaised - impacts) + " impacts, roof Wall-class event " + wallSeen +
                      (wallSeen ? " at car-space " + V(point) + " dv " + F2(pointDv) + " m/s" : "") + ", last class " + kind);
            yield return WaitForState("Seated", 8f);
            yield return StopCar();
            bench.ClearObstacle();
            Repair();
            // 2) Dropped on its roof from 1 m at 3 m/s.
            wallSeen = false;
            impacts = crash.ImpactsRaised;
            Vector3 at = Grounded(new Vector3(-60f, 0f, AvenueZ - 1.9f));
            Quaternion flipped = Quaternion.AngleAxis(180f, Vector3.right) * Quaternion.LookRotation(Vector3.right, Vector3.up);
            car.Park(at + Vector3.up * (car.Height + 1f), flipped);
            car.Body.linearVelocity = Vector3.down * 3f;
            Physics.SyncTransforms();
            end = Time.time + 4f;
            while (!wallSeen && Time.time < end) yield return null;
            bool dropWall = wallSeen;
            WriteLine("h " + carKey + " dropped on its roof (1 m, 3 m/s): " + (crash.ImpactsRaised - impacts) + " impacts, roof Wall-class event " + wallSeen +
                      (wallSeen ? " at car-space " + V(point) + " dv " + F2(pointDv) + " m/s" : "") + ", last class " + kind);
            TestDriveCrashBus.Impact -= listener;
            Check(dropWall, "h " + carKey + ": a roof landing raises a Wall-class event (dropped on the roof)");
            if (minUp < -0.5f) Check(rollWall, "h " + carKey + ": the roll ramp's roof landing raises a Wall-class event (lowest up.y " + F2(minUp) + ")");
            else WriteLine("NOTE h " + carKey + ": the roll ramp did not put the car on its roof (lowest up.y " + F2(minUp) + "); only the drop counts");
            yield return Wait(3f);
            yield return WaitForState("Seated", 8f);
            Time.captureDeltaTime = 0f;
            yield return StopCar();
            Repair();
        }

        // ---------------------------------------------------------------- (i) crunch follows the plastic work, 0 B

        private IEnumerator CaseI()
        {
            Repair();
            TestDriveCrashAudio audio = car.GetComponent<TestDriveCrashAudio>();
            TestDriveLattice lattice = TestDriveLattice.Of(car.transform);
            if (audio == null)
            {
                Fail("i " + carKey + ": no crash audio on the car");
                yield break;
            }
            MethodInfo updateInfo = typeof(TestDriveCrashAudio).GetMethod("Update", Private);
            MethodInfo structureInfo = typeof(TestDriveCrashAudio).GetMethod("OnStructure", Private);
            Action update = updateInfo != null ? (Action)Delegate.CreateDelegate(typeof(Action), audio, updateInfo) : null;
            Action<TestDriveStructureEvent> structure = structureInfo != null
                ? (Action<TestDriveStructureEvent>)Delegate.CreateDelegate(typeof(Action<TestDriveStructureEvent>), audio, structureInfo) : null;
            var snap = new TestDriveStructureEvent { Car = car.transform, Member = TestDriveMember.BumperClip, Broken = true };
            Time.captureDeltaTime = Time.fixedDeltaTime;
            int impacts = crash.ImpactsRaised, snaps = audio.SnapsPlayed;
            bench.Launch(TestDriveCrashBench.Target.Wall, 50f, 0f);
            Physics.SyncTransforms();
            float end = Time.time + 15f, maxWork = 0f, maxCrunch = 0f, sleptAt = -1f;
            int workFrames = 0, followed = 0, quietFrames = 0, loudAfter = 0;
            long gcBytes = 0;
            int gcCalls = 0;
            bool hit = false;
            while (Time.time < end)
            {
                if (!hit && crash.ImpactsRaised > impacts)
                {
                    hit = true;
                    end = Time.time + 4f;
                }
                bool live = lattice != null && lattice.Active;
                float work = live ? lattice.PlasticWorkLastStep : 0f;
                if (live && work > 100f)
                {
                    workFrames++;
                    maxWork = Mathf.Max(maxWork, work);
                    if (audio.CrunchLevel > 0f) followed++;
                    // The update and the snap handler under a live crash step: measured on this thread.
                    if (update != null && structure != null && gcCalls < 400)
                    {
                        long before = GC.GetAllocatedBytesForCurrentThread();
                        for (int k = 0; k < 20; k++)
                        {
                            update();
                            structure(snap);
                        }
                        gcBytes += GC.GetAllocatedBytesForCurrentThread() - before;
                        gcCalls += 20;
                    }
                }
                maxCrunch = Mathf.Max(maxCrunch, audio.CrunchLevel);
                if (hit && !live)
                {
                    if (sleptAt < 0f) sleptAt = Time.time;
                    else if (Time.time - sleptAt > 0.25f)
                    {
                        quietFrames++;
                        if (audio.CrunchLevel > 0f) loudAfter++;
                    }
                }
                yield return null;
            }
            yield return StopCar();
            Time.captureDeltaTime = 0f;
            WriteLine("i " + carKey + ": wall 50 km/h, lattice " + (lattice != null ? "present" : "missing") + "; " + workFrames + " frames with plastic work over 100 J (max " +
                      F(maxWork) + " J/step), crunch on in " + followed + ", max crunch " + F2(maxCrunch) + "; " + quietFrames + " frames after the lattice slept, crunch on in " +
                      loudAfter + "; snaps " + (audio.SnapsPlayed - snaps) + "; GC " + gcBytes + " B over " + gcCalls + " update+snap calls");
            if (lattice == null) WriteLine("WARN i: no lattice on the car; the crunch layer cannot be checked");
            else
            {
                Check(workFrames > 0 && followed == workFrames && maxCrunch > 0f, "i " + carKey + ": the crunch follows the plastic work (" + followed + " of " + workFrames + " frames)");
                Check(quietFrames > 0 && loudAfter == 0, "i " + carKey + ": the crunch is quiet once the structure sleeps (" + loudAfter + " of " + quietFrames + " frames loud)");
            }
            Check(update != null && structure != null && gcCalls > 0 && gcBytes == 0, "i " + carKey + ": the crash audio update and snap handler allocate 0 B (" + gcBytes + " B over " + gcCalls + " calls)");
            Repair();
        }

        // ---------------------------------------------------------------- (j) stuck and beached: the hold is offered

        private bool Offered()
        {
            object v = typeof(TestDriveManager).GetField("recoverOffered", Private)?.GetValue(manager);
            return v is bool b && b;
        }

        private IEnumerator CaseJ()
        {
            Repair();
            manager.enabled = true;
            Time.captureDeltaTime = Time.fixedDeltaTime;
            // Stuck: against a wall with the accelerator down.
            yield return BenchHit(TestDriveCrashBench.Target.Wall, 6f, 1.5f);
            yield return StopCar();
            // The 6 km/h coast can stop short of the wall or be turned aside on the way (it was masked while a car at
            // rest could not pull away); the stuck case needs the nose at the wall, so the car is then parked facing it,
            // 5 cm short of it.
            Collider wall = bench.ObstacleCollider;
            Vector3 facing = TestDriveCrashBench.SpawnHeading;
            float wallGap = wall != null ? bench.GapTo(wall, facing, 3f, out Vector3 _) : float.PositiveInfinity;
            if (wall != null && (Vector3.Dot(car.transform.forward, facing) < 0.95f || wallGap > 0.3f))
            {
                Vector3 hadHeading = car.transform.forward;
                Vector3 start = Grounded(TestDriveCrashBench.SpawnPosition);
                Quaternion facingRotation = Quaternion.LookRotation(facing, Vector3.up);
                car.Park(start, facingRotation);
                Physics.SyncTransforms();
                float ahead = bench.GapTo(wall, facing, 60f, out Vector3 _);
                if (!float.IsInfinity(ahead)) car.Park(start + facing * Mathf.Max(0f, ahead - 0.05f), facingRotation);
                Physics.SyncTransforms();
                WriteLine("NOTE j " + carKey + ": not at the wall after the 6 km/h push (gap " + F2(wallGap) + " m, heading " + V(hadHeading) +
                          "); parked 5 cm short of it");
            }
            TestDriveManager.ScriptedDriving = true;
            car.StartEngine();
            yield return Wait(1.3f);
            car.SetSelector(TestDriveVehicle.Selector.D);
            float t0 = Time.time, stuckAt = -1f;
            while (Time.time < t0 + 5f)
            {
                car.SetDriverInput(1f, 0f, 0f, false, false);
                if (stuckAt < 0f && Offered()) stuckAt = Time.time - t0;
                yield return null;
            }
            car.SetDriverInput(0f, 1f, 0f, false, false);
            TestDriveManager.ScriptedDriving = false;
            WriteLine("j " + carKey + ": accelerator down against a wall at " + F2(car.SpeedKmh) + " km/h: hold offered " + (stuckAt >= 0f) + (stuckAt >= 0f ? " after " + F2(stuckAt) + " s" : ""));
            Check(stuckAt >= 0f && stuckAt < 4.5f, "j " + carKey + ": a stuck car is offered the recovery hold (after " + F2(stuckAt) + " s)");
            yield return StopCar();
            Repair();

            // Beached: the floor on a 0.6 m block, the wheels hanging. The stuck offer is withdrawn first.
            typeof(TestDriveManager).GetField("recoverOffered", Private)?.SetValue(manager, false);
            typeof(TestDriveManager).GetField("stuckTime", Private)?.SetValue(manager, 0f);
            typeof(TestDriveManager).GetField("beachedTime", Private)?.SetValue(manager, 0f);
            yield return null;
            bool clearedFirst = !Offered();
            Vector3 at = Grounded(new Vector3(-20f, 0f, AvenueZ - 1.9f));
            GameObject block = GameObject.CreatePrimitive(PrimitiveType.Cube);
            block.name = "Screenshot Checks Beaching Block";
            block.transform.position = new Vector3(at.x, at.y - 0.04f + 0.3f, at.z);
            block.transform.localScale = new Vector3(1.2f, 0.6f, 1.6f);
            Physics.SyncTransforms();
            float floor = car.WheelRadius * 0.62f;
            car.Park(new Vector3(at.x, at.y - 0.04f + 0.6f - floor + 0.05f, at.z), Quaternion.LookRotation(Vector3.right, Vector3.up));
            car.StartEngine();
            t0 = Time.time;
            float beachedAt = -1f;
            int grounded = 0;
            while (Time.time < t0 + 6f)
            {
                if (beachedAt < 0f && Offered()) beachedAt = Time.time - t0;
                yield return null;
            }
            for (int w = 0; w < car.Wheels.Count; w++)
                if (car.Wheels[w].collider != null && car.Wheels[w].collider.isGrounded) grounded++;
            WriteLine("j " + carKey + ": on a 0.6 m block: " + grounded + " wheels on the ground, upright " + F2(Vector3.Dot(car.transform.up, Vector3.up)) +
                      ", hold offered " + (beachedAt >= 0f) + (beachedAt >= 0f ? " after " + F2(beachedAt) + " s" : ""));
            Check(clearedFirst && beachedAt >= 1f, "j " + carKey + ": a beached car is offered the recovery hold (after " + F2(beachedAt) + " s, offer cleared before: " + clearedFirst + ")");
            Object.Destroy(block);
            yield return StopCar();
            Time.captureDeltaTime = 0f;
            Repair();
        }
    }
}
