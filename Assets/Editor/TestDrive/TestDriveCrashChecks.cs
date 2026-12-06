using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using Unity.Profiling;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

/// <summary>
/// Batch checks of the crash damage (P6). For each car (E30, M4, Tesla, Concept) the run starts a test drive, seats the
/// visitor and, with the street held still, uses the crash bench (TestDriveCrashBench) to drive the car into the north
/// wall of South Apartments at 10, 30 and 50 km/h, into a pole (capsule, radius 0.15 m) and a parked car at 30 km/h, and
/// along a wall at 30 km/h (scrape), repairing the car after every run. It logs dv, class, depth, moved vertices and the
/// job and main-thread times of each hit, the per-frame GC while scraping, and saves crash_CAR_RUN.png per wreck.
/// Menu: Aurelle > Checks > Test Drive Crash Checks. Batch, with graphics and without -quit:
///   AAC_OUT=DIR Unity -batchmode -projectPath PROJECT -executeMethod TestDriveCrashChecks.Run
/// Environment: AAC_OUT output folder (default PROJECT/AAC_Out/crash); AAC_CARS comma list of profile keys (default
/// E30,M4,Tesla,Concept); AAC_RUNS comma list of runs (default building10,building30,building50,pole30,parked30,scrape);
/// AAC_QUALITY quality level to run at (1, Low, takes the Quest budgets; default: the editor's own), restored afterwards.
/// Exit code 0 when, for every car: the 50 km/h wall crush is 0.35-0.55 m and stays ahead of the front axle; nothing
/// enters the driver's eye bubble; scraping adds 0 B of GC per frame; the hit frame's main-thread time is under 3 ms;
/// Repair restores the rest pose exactly; and the showroom display cars' meshes are untouched.
/// </summary>
public static class TestDriveCrashChecks
{
    private const string MenuPath = "Aurelle/Checks/Test Drive Crash Checks";
    private const string ScenePath = "Assets/Scenes/SampleScene.unity";
    private const string LogPrefix = "[Test Drive Crash Checks] ";
    private const string ResultFile = "crash_checks.txt";
    private const string KeyActive = "TestDriveCrashChecks.Active";
    private const string KeyBatch = "TestDriveCrashChecks.Batch";
    private const string KeyStart = "TestDriveCrashChecks.Start";
    private const string KeyPhase = "TestDriveCrashChecks.Phase";
    private const string KeyOutput = "TestDriveCrashChecks.Output";
    private const string KeyExitCode = "TestDriveCrashChecks.ExitCode";
    private const string KeyPlayAsked = "TestDriveCrashChecks.PlayAsked";
    private const string KeyLeaveStart = "TestDriveCrashChecks.LeaveStart";
    private const string KeyCars = "TestDriveCrashChecks.Cars";
    private const string KeyRuns = "TestDriveCrashChecks.Runs";
    private const string KeyQualityOriginal = "TestDriveCrashChecks.QualityOriginal";
    private const int PhaseEntering = 1, PhaseRunning = 2, PhaseLeaving = 3;
    private const float GlobalTimeout = 1700f, EnterPlayTimeout = 120f, LeaveTimeout = 60f;
    private const string DefaultCars = "E30,M4,Tesla,Concept";
    private const string DefaultRuns = "building10,building30,building50,pole30,parked30,scrape";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private static Checks runner;
    private static float lastPlayAsk = -100f;
    private static bool leaveAsked;

    [MenuItem(MenuPath, false, 522)]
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

    /// <summary>Batch entry point: -executeMethod TestDriveCrashChecks.Run (with graphics, without -quit).</summary>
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
            string output = Path.GetFullPath(Env("AAC_OUT") ?? Path.Combine(Path.GetDirectoryName(Application.dataPath), "AAC_Out", "crash"));
            Directory.CreateDirectory(output);
            SessionState.SetString(KeyOutput, output);
            SessionState.SetString(KeyCars, Env("AAC_CARS") ?? DefaultCars);
            SessionState.SetString(KeyRuns, Env("AAC_RUNS") ?? DefaultRuns);
            SessionState.SetBool(KeyBatch, exitWhenDone);
            SessionState.SetFloat(KeyStart, (float)EditorApplication.timeSinceStartup);
            File.WriteAllText(Path.Combine(output, ResultFile), "# Test drive crash checks, " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv) +
                                                              ", Unity " + Application.unityVersion + ", quality " + QualitySettings.GetQualityLevel() +
                                                              " (" + QualitySettings.names[QualitySettings.GetQualityLevel()] + "), cars " +
                                                              SessionState.GetString(KeyCars, DefaultCars) + ", runs " + SessionState.GetString(KeyRuns, DefaultRuns) + "\n");
            Scene active = SceneManager.GetActiveScene();
            if (active.path != ScenePath || active.isDirty) EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            string qualityText = Env("AAC_QUALITY");
            if (qualityText != null)
            {
                if (!int.TryParse(qualityText, NumberStyles.Integer, Inv, out int quality) || quality < 0 || quality >= QualitySettings.names.Length)
                    throw new ArgumentException("AAC_QUALITY '" + qualityText + "' is not a quality level 0.." + (QualitySettings.names.Length - 1));
                int original = QualitySettings.GetQualityLevel();
                SessionState.SetInt(KeyQualityOriginal, original);
                if (original != quality) QualitySettings.SetQualityLevel(quality, true);
                File.AppendAllText(Path.Combine(output, ResultFile), "# quality for the run: " + quality + " (" + QualitySettings.names[quality] + ")\n");
            }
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

    private static string Output => SessionState.GetString(KeyOutput, Path.Combine(Path.GetDirectoryName(Application.dataPath), "AAC_Out", "crash"));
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
    private static string V(Vector3 v) => "(" + F(v.x) + ", " + F(v.y) + ", " + F(v.z) + ")";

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
        // The north wall of South Apartments, approached along the x = 96 street (heading -Z).
        private static readonly Vector3 BuildingStart = new Vector3(94.1f, 0f, -50f);
        private static readonly Vector3 BuildingHeading = Vector3.back;
        private const int ShotWidth = 1600, ShotHeight = 900;
        private const float MainBudgetMs = 3f;

        private readonly Stack<IEnumerator> stack = new Stack<IEnumerator>();
        private int lastFrame = -1;
        private bool passed = true;
        public bool Done { get; private set; }
        public bool Passed => passed;

        private readonly string output = Output;
        private readonly string[] cars = SessionState.GetString(KeyCars, DefaultCars).Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
        private readonly string runs = SessionState.GetString(KeyRuns, DefaultRuns);

        private TestDriveManager manager;
        private TestDriveVehicle car;
        private Camera view;
        private TestDriveDeform deform;
        private TestDriveCrash crash;
        private TestDriveCrashBench bench;
        private string carKey;

        private readonly List<KeyValuePair<GameObject, bool>> hidden = new List<KeyValuePair<GameObject, bool>>();
        private readonly List<KeyValuePair<Behaviour, bool>> disabled = new List<KeyValuePair<Behaviour, bool>>();
        private readonly Dictionary<int, string> displayPrints = new Dictionary<int, string>();
        private RenderTexture target;
        private bool freeCamera;
        private Transform savedParent;
        private Vector3 savedLocalPosition;
        private Quaternion savedLocalRotation;
        private float savedFov;
        private TestDriveDayNight world;
        private bool worldWasEnabled = true;

        private int exceptionCount;
        private readonly List<string> exceptionSamples = new List<string>();
        private readonly List<string> summary = new List<string>();

        public Checks()
        {
            Application.logMessageReceived += OnLog;
            stack.Push(Run());
        }

        private void OnLog(string message, string stackTrace, LogType type)
        {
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
            TestDriveDeform.RunJobsInline = false;
            TestDriveCrash.ProbeAllocations = false;
            TestDriveCrash.AllocatedBytes = null;
            if (allocationRecorder.Valid) allocationRecorder.Dispose();
            allocationRecorder = default;
            try { EndFreeCamera(); }
            catch (Exception exception) { Debug.LogException(exception); }
            if (manager != null) manager.enabled = true;
            if (world != null) world.enabled = worldWasEnabled;
            if (bench != null) bench.ClearObstacle();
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

        private void Check(bool ok, string text)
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

        private IList Entries => typeof(TestDriveManager).GetField("entries", Private)?.GetValue(manager) as IList;

        private int EntryIndex(string key)
        {
            IList entries = Entries;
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
            FingerprintDisplays(true);
            target = new RenderTexture(ShotWidth, ShotHeight, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { antiAliasing = 4 };
            target.Create();

            foreach (string key in cars)
            {
                carKey = key;
                yield return CarRuns(key);
            }
            FingerprintDisplays(false);
            WriteLine("SUMMARY " + (summary.Count == 0 ? "all checks passed" : string.Join(" | ", summary)));
            if (exceptionCount > 0) Fail(exceptionCount + " exceptions logged; the first: " + string.Join(" | ", exceptionSamples));
        }

        private IEnumerator CarRuns(string key)
        {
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
            yield return WaitForState("Outside", 120f);
            if (State != "Outside")
            {
                Fail(key + ": the test drive did not start (state " + State + ")");
                yield break;
            }
            yield return Wait(0.5f);
            StartPrivateCoroutine("EnterCar");
            yield return WaitForState("Seated", 30f);
            if (!manager.TryGetDrive(out car, out view, out bool _))
            {
                Fail(key + ": the visitor is not seated");
                yield break;
            }
            yield return Wait(1f);
            deform = car.GetComponent<TestDriveDeform>();
            crash = car.GetComponent<TestDriveCrash>();
            bench = car.GetComponent<TestDriveCrashBench>();
            if (deform == null || crash == null || bench == null)
            {
                Fail(key + ": the car has no " + (deform == null ? "TestDriveDeform " : "") + (crash == null ? "TestDriveCrash " : "") +
                     (bench == null ? "TestDriveCrashBench" : ""));
                yield break;
            }
            bench.ShowReadout = false;
            Determinism();
            SetDay();
            WriteLine("CAR " + key + " (" + car.Profile.DisplayName + "): mass " + F(car.Body.mass) + " kg, half length " + F(car.HalfLength) +
                      ", half width " + F(car.HalfWidth) + "; deformable " + deform.DeformableMeshes + " meshes, " + deform.DeformableVertices +
                      " vertices, " + deform.TriangleCount + " triangles, " + deform.WeldGroups + " weld groups, " + (deform.NativeBytes / 1024) +
                      " KiB native, setup " + F2(deform.SetupMs) + " ms; " + deform.RigidFollowers + " rigid parts follow the body; front axle z " + F(deform.FrontAxleZ));
            WriteLine("MESHES " + key + ": " + deform.Describe());

            float[] building = { 10f, 30f, 50f };
            foreach (float kmh in building)
            {
                string name = "building" + kmh.ToString("0", Inv);
                if (!Wanted(name)) continue;
                yield return Ram(name, kmh, () => bench.LaunchAt(Grounded(BuildingStart), BuildingHeading, kmh), kmh >= 50f);
            }
            if (Wanted("pole30")) yield return Ram("pole30", 30f, () => bench.Launch(TestDriveCrashBench.Target.Pole, 30f, 0f), false);
            if (Wanted("parked30")) yield return Ram("parked30", 30f, () => bench.Launch(TestDriveCrashBench.Target.Parked, 30f, 0f), false);
            if (Wanted("scrape")) yield return Scrape();
            bench.ClearObstacle();
        }

        private Vector3 Grounded(Vector3 p)
        {
            RaycastHit[] hits = Physics.RaycastAll(new Vector3(p.x, 8f, p.z), Vector3.down, 30f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            float best = float.PositiveInfinity, y = 0f;
            foreach (RaycastHit hit in hits)
            {
                if (hit.collider.transform.IsChildOf(car.transform) || hit.point.y > 2f || hit.distance >= best) continue;
                if (bench != null && bench.Obstacle != null && hit.collider.transform.IsChildOf(bench.Obstacle.transform)) continue;
                best = hit.distance;
                y = hit.point.y;
            }
            return new Vector3(p.x, y + 0.04f, p.z);
        }

        /// <summary>One crash: launch, wait for the impact and the dent, measure, shoot, repair, verify the rest pose.</summary>
        private IEnumerator Ram(string run, float kmh, Action launch, bool inline)
        {
            int impactsBefore = crash.ImpactsRaised, appliedBefore = deform.AppliedImpacts;
            TestDriveDeform.RunJobsInline = inline;
            launch();
            Physics.SyncTransforms();
            float timeout = Time.time + 20f;
            while (crash.ImpactsRaised == impactsBefore && Time.time < timeout) yield return null;
            if (crash.ImpactsRaised == impactsBefore)
            {
                Fail(carKey + " " + run + ": no impact within 20 s (ahead: " + bench.LastObstacleAhead + ")");
                TestDriveDeform.RunJobsInline = false;
                yield break;
            }
            // The first impact; later bounces are ignored for the numbers.
            float dv = crash.LastDeltaV;
            TestDriveCrashClass kind = crash.LastClass;
            string other = crash.LastOther != null ? PathOf(crash.LastOther.transform) : "none";
            float span = crash.LastHalfSpan, close = crash.LastCloseMs, raise = crash.LastRaiseMs, setup = crash.LastTrafficSetupMs;
            float before = crash.LastSpeedBefore, after = crash.LastSpeedAfter, low = crash.LastFilteredLow, ground = crash.LastFilteredGround;
            float resting = crash.LastRestingImpulse;
            // The deformer picks the result up once its jobs are done (a frame or two for a big car).
            for (int i = 0; i < 60 && deform.AppliedImpacts == appliedBefore; i++) yield return null;
            TestDriveDeform.Report r = deform.Last;
            bool dented = deform.AppliedImpacts > appliedBefore;
            yield return Wait(1.3f);
            TestDriveDeform.RunJobsInline = false;
            Vector3 dir = car.transform.InverseTransformDirection(crash.LastDirection);
            float largest = deform.LargestDisplacement(dir, out float along);
            float nose = deform.NoseRetreat(car.HalfWidth * 0.6f);
            int inside = deform.CountInEyeBubble(out float closest);
            float seam = deform.SeamGap();
            // This package's main-thread work on the hit frame: the intake itself plus the deformer (taking the event,
            // scheduling, completing and uploading). The other crash-bus listeners (sound, haptics, particles, parts)
            // and a traffic car's one-off deformer setup are logged on their own.
            float main = (dented ? r.MainMs : 0f) + close;
            float others = Mathf.Max(0f, raise - (dented ? r.ScheduleMs + Mathf.Max(0f, r.JobMs) : 0f));
            WriteLine("RUN " + carKey + " " + run + ": launch " + F(bench.LaunchKmh) + " km/h, released at " + F(bench.ReleaseKmh) + " km/h, ahead " +
                      bench.LastObstacleAhead + "; dv " + F2(dv) + " m/s (speed along the impact " + F2(before) + " -> " + F2(after) +
                      " m/s; impulse left out: low " + F(low) + " N s, ground " + F(ground) + " N s, resting " + F(resting) + " N s), class " +
                      kind + ", other " + other + ", half span " + F2(span) +
                      " m; " + (dented ? "dent kind " + KindName(r.Kind) + ", D " + F(r.Depth) + " m, R " + F(r.Radius) + " m, W " + F(r.HalfSpan) +
                                         " m, moved " + r.Moved + " vertices, " + r.Groups + " groups, deepest step " + F(r.DeepestStep) + " m, picked up " +
                                         r.Frames + " frames later" : "no dent") +
                      "; largest displacement " + F(largest) + " m (" + F(along) + " m along the impact), nose pushed back " + F(nose) +
                      " m, crush F " + F2(deform.CrushFront) + " R " + F2(deform.CrushRear) + " L " + F2(deform.CrushLeft) + " R " +
                      F2(deform.CrushRight) + "; main thread " + F2(main) + " ms (intake " + F2(close) + ", deform schedule " +
                      F2(dented ? r.ScheduleMs : 0f) + " + complete and upload " + F2(dented ? r.CompleteMs : 0f) + "), job " +
                      (dented && r.JobMs >= 0f ? F2(r.JobMs) + " ms" : "async") + "; other bus listeners " + F2(others) + " ms" +
                      (setup > 0f ? ", the other car's deformer set up in " + F2(setup) + " ms" : "") + "; eye bubble " + inside + " inside, closest " +
                      F2(closest) + " m; seam gap " + F(seam) + " m; car health " + F2(car.EngineHealth) + ", damaged " + car.Damaged);

            Check(inside == 0, carKey + " " + run + ": no vertex inside the driver's eye bubble (" + inside + ")");
            Check(seam < 1e-4f, carKey + " " + run + ": no seam opens (" + F(seam) + " m)");
            if (dented) Check(main < MainBudgetMs, carKey + " " + run + ": hit-frame main thread " + F2(main) + " ms < " + F(MainBudgetMs) + " ms");
            if (run == "building50")
            {
                Check(kind == TestDriveCrashClass.Wall, carKey + " " + run + ": classed as a wall (" + kind + ")");
                Check(nose >= 0.35f && nose <= 0.55f, carKey + " " + run + ": nose crush " + F(nose) + " m within 0.35-0.55 m");
                float deepest = deform.DeepestFrontZ();
                Check(deepest > deform.FrontAxleZ, carKey + " " + run + ": the crush stops ahead of the front axle (deepest z " + F(deepest) +
                                                     ", axle z " + F(deform.FrontAxleZ) + ")");
                Check(dv > 12f && dv < 16.5f, carKey + " " + run + ": dv " + F2(dv) + " m/s near 13.9");
            }
            if (run == "building10") Check(dv > 2f && dv < 3.8f, carKey + " " + run + ": dv " + F2(dv) + " m/s near 2.8");
            if (run == "building30") Check(dv > 7f && dv < 10f, carKey + " " + run + ": dv " + F2(dv) + " m/s near 8.3");
            if (run == "pole30")
            {
                Check(kind == TestDriveCrashClass.Pole, carKey + " " + run + ": classed as a pole (" + kind + ")");
                Check(along > 0.15f && r.Radius < 0.45f, carKey + " " + run + ": narrow, deep dent (" + F(along) + " m deep, R " + F(r.Radius) + " m)");
            }
            if (run == "parked30")
            {
                Check(kind == TestDriveCrashClass.Car, carKey + " " + run + ": classed as a car (" + kind + ")");
                Check(along >= 0.05f && along <= 0.15f, carKey + " " + run + ": dent " + F(along) + " m within 0.05-0.15 m");
                TestDriveDeform parked = bench.Obstacle != null ? bench.Obstacle.GetComponent<TestDriveDeform>() : null;
                if (parked != null)
                {
                    float parkedLargest = parked.LargestDisplacement(Vector3.forward, out float parkedAlong);
                    WriteLine("RUN " + carKey + " " + run + ": the parked car: " + parked.DeformableVertices + " deformable vertices, dent " +
                              F(parkedLargest) + " m, its dv " + F2(parked.Last.DeltaV) + " m/s, moved " + parked.Last.Moved + " vertices, moved " +
                              F(Vector3.Distance(bench.Obstacle.transform.position, Grounded(bench.Obstacle.transform.position))) + " m off the ground");
                }
                else WriteLine("RUN " + carKey + " " + run + ": the parked car has no deformer (mirrored dv below the dent threshold?)");
            }

            // The wreck pulled 1.6 m back from what it hit, so the crushed nose shows; shot from the side and from ahead right.
            car.Body.isKinematic = true;
            Vector3 back = car.transform.position - car.transform.forward * 1.6f;
            car.transform.position = back;
            car.Body.position = back;
            Physics.SyncTransforms();
            yield return Shoot("crash_" + carKey + "_" + run + ".png", true);
            yield return Shoot("crash_" + carKey + "_" + run + "_front.png", false);
            if (run == "building50") yield return Reapproach(run);
            yield return RepairAndVerify(run);
        }

        /// <summary>Driving the wreck back into the wall at walking pace: the shrunk body collider lets the crushed nose
        /// come up to the wall again (the collider gives way by at most 0.25 m, so a deeper crush leaves that much less).</summary>
        private IEnumerator Reapproach(string run)
        {
            car.Body.isKinematic = false;
            int impacts = crash.ImpactsRaised;
            Transform t = car.transform;
            bench.LaunchAt(t.position, t.forward, 6f);
            float timeout = Time.time + 8f;
            while (crash.ImpactsRaised == impacts && Time.time < timeout) yield return null;
            yield return Wait(0.6f);
            if (crash.ImpactsRaised == impacts)
            {
                Fail(carKey + " " + run + ": driving the wreck back to the wall raised no contact within 8 s");
                yield break;
            }
            float wall = t.InverseTransformPoint(crash.LastPoint).z;
            float front = deform.FrontmostZ(car.HalfWidth * 0.6f);
            float gap = wall - front;
            float allowance = Mathf.Max(0f, deform.CrushFront - 0.25f) + 0.02f;
            WriteLine("REAPPROACH " + carKey + " " + run + ": at " + F(bench.ReleaseKmh) + " km/h the body collider meets the wall at car z " + F(wall) +
                      ", the crushed nose reaches z " + F(front) + ": gap " + F(gap) + " m (crush " + F2(deform.CrushFront) + " m, collider front " +
                      (car.BodyBox != null ? F(car.BodyBox.center.z + car.BodyBox.size.z * 0.5f) : "?") + ")");
            Check(gap < 0.25f && gap <= allowance + 0.07f, carKey + " " + run + ": driving on, the crushed nose comes back to the wall (gap " + F(gap) +
                                                           " m, less than 0.25 m)");
        }

        private static string KindName(int kind) => kind == TestDriveDeformJobs.KindPlane ? "plane crush" : kind == TestDriveDeformJobs.KindDent ? "dent" : "scrape";

        private IEnumerator RepairAndVerify(string run)
        {
            car.Body.isKinematic = true;
            car.Repair();
            yield return null;
            bool rest = deform.MatchesRest(out string detail);
            Check(rest, carKey + " " + run + ": Repair restores the rest pose" + (rest ? "" : " (differs: " + detail + ")"));
            Check(deform.CrushFront == 0f && car.EngineHealth >= 1f, carKey + " " + run + ": crush cleared after Repair");
            if (car.BodyBox != null) WriteLine("REPAIR " + carKey + " " + run + ": body box size " + V(car.BodyBox.size) + " centre " + V(car.BodyBox.center));
            bench.ClearObstacle();
            yield return null;
            car.Body.isKinematic = false;
        }

        // ---------------------------------------------------------------- scraping and GC

        private IEnumerator Scrape()
        {
            // Baseline: the same car rolling free at 30 km/h in the open.
            bench.ClearObstacle();
            bench.LaunchAt(Grounded(TestDriveCrashBench.SpawnPosition), TestDriveCrashBench.SpawnHeading, 30f);
            yield return Wait(0.3f);
            var baseline = new List<long>(512);
            yield return MeasureGc(baseline, 0.8f);
            car.Body.isKinematic = true;
            yield return null;
            car.Body.isKinematic = false;

            var all = new List<long>(256);
            var own = new List<long>(256);
            int scrapesBefore = crash.ScrapesRaised, appliedBefore = deform.AppliedImpacts;
            int stayBefore = crash.StayCallbacks, slidingBefore = crash.StaySliding;
            float scrapeStart = Time.time;
            bench.LaunchScrape(30f, 2.6f);
            yield return Wait(0.3f);
            // The allocations inside the crash intake (with every bus listener it calls) and the deformer, measured
            // around their own code on the main thread.
            bool probe = ProbeWorks(out string probeNote);
            StartProbe(probe);
            yield return MeasureGc(all, 1.6f);
            StopProbe(out long probedAll, out int regionsAll, out int allocatingAll);
            int scrapes = crash.ScrapesRaised - scrapesBefore, applied = deform.AppliedImpacts - appliedBefore;
            WriteLine("SCRAPE " + carKey + ": " + F2(Time.time - scrapeStart) + " s, " + (crash.StayCallbacks - stayBefore) + " stay callbacks, " +
                      (crash.StaySliding - slidingBefore) + " sliding, " + scrapes + " ticks; car at " + V(car.transform.position) + ", speed " +
                      F2(car.Body.linearVelocity.magnitude * 3.6f) + " km/h, wall " + (bench.Obstacle != null ? V(bench.Obstacle.transform.position) : "none"));
            float largest = deform.LargestDisplacement(Vector3.right, out float along);
            // The scuffed right side, with the wall taken away so it does not hide it.
            car.Body.isKinematic = true;
            bench.ClearObstacle();
            yield return Wait(0.2f);
            yield return Shoot("crash_" + carKey + "_scrape.png", true);
            car.Body.isKinematic = true;
            car.Repair();
            yield return null;
            car.Body.isKinematic = false;

            // Again with only the deformer listening on the crash bus, to tell this package's allocations from others'.
            FieldInfo field = typeof(TestDriveCrashBus).GetField("Impact", BindingFlags.Static | BindingFlags.NonPublic);
            var listeners = field?.GetValue(null) as Action<TestDriveCrashEvent>;
            Action<TestDriveCrashEvent> mine = null;
            int othersCount = 0;
            if (listeners != null)
                foreach (Delegate d in listeners.GetInvocationList())
                {
                    if (d.Target is TestDriveDeform) mine = (Action<TestDriveCrashEvent>)Delegate.Combine(mine, d);
                    else othersCount++;
                }
            if (field != null) field.SetValue(null, mine);
            try
            {
                bench.LaunchScrape(30f, 2.6f);
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
            }
            int scrapesOwnBefore = crash.ScrapesRaised, appliedOwnBefore = deform.AppliedImpacts;
            yield return Wait(0.3f);
            StartProbe(probe);
            yield return MeasureGc(own, 1.6f);
            StopProbe(out long probedOwn, out int regionsOwn, out int allocatingOwn);
            int scrapesOwn = crash.ScrapesRaised - scrapesOwnBefore, appliedOwn = deform.AppliedImpacts - appliedOwnBefore;
            if (field != null) field.SetValue(null, listeners);

            long b = Median(baseline), a = Median(all), o = Median(own);
            // A listener that allocated on each scrape tick (14 a second) would not move the median; frames above the
            // steady per-frame value show it.
            Spread(baseline, 0.8f, out long bMode, out float bAbove, out float bExcess);
            Spread(own, 1.6f, out long oMode, out float oAbove, out float oExcess);
            Spread(all, 1.6f, out long aMode, out float aAbove, out float aExcess);
            WriteLine("GC " + carKey + " scrape: in-code probe " + probeNote + "; " + scrapes + " scrape ticks, " + applied + " scrape dents applied, largest scuff " + F(largest) +
                      " m; per frame median baseline " + b + " B (max " + Max(baseline) + "), scraping with every listener " + a + " B (max " + Max(all) +
                      "), scraping with only the deformer on the bus (" + othersCount + " other listeners detached) " + o + " B (max " + Max(own) + ")");
            Check(scrapes > 5, carKey + " scrape: scrape ticks raised (" + scrapes + ")");
            Check(applied > 3, carKey + " scrape: scrape scuffs applied (" + applied + ")");
            WriteLine("GC " + carKey + " scrape spread: steady per-frame value and frames above it per second, excess B per second: baseline " + bMode +
                      " B, " + F(bAbove) + "/s, " + F(bExcess) + " B/s; scraping with every listener " + aMode + " B, " + F(aAbove) + "/s, " + F(aExcess) +
                      " B/s; scraping with only the deformer " + oMode + " B, " + F(oAbove) + "/s, " + F(oExcess) + " B/s");
            if (probe)
            {
                // The frame totals include the rest of the city and of the car (sound, dashboard toasts, other packages),
                // so they are context; the probe around this package's own code is the measurement.
                WriteLine("GC " + carKey + " scrape probe: with every listener " + probedAll + " B in " + allocatingAll + " of " + regionsAll +
                          " probed calls; with only the deformer on the bus " + probedOwn + " B in " + allocatingOwn + " of " + regionsOwn + " probed calls (" +
                          scrapesOwn + " scrape ticks, " + appliedOwn + " scuffs applied)");
                Check(regionsOwn > 20 && probedOwn == 0, carKey + " scrape: 0 B GC in the crash intake and deformer while scraping (" + probedOwn + " B in " +
                                                         regionsOwn + " probed calls, " + scrapesOwn + " scrape ticks, measured inside the code)");
                Check(o <= b && oMode <= bMode, carKey + " scrape: no extra GC per frame while scraping (median " + o + " B vs " + b + " B; steady " + oMode +
                                                " B vs " + bMode + " B)");
                if (probedAll > 0) WriteLine("NOTE " + carKey + " scrape: other crash-bus listeners allocated " + probedAll + " B while scraping");
            }
            else
            {
                WriteLine("NOTE " + carKey + " scrape: the in-code allocation probe is unavailable: " + probeNote);
                Check(o <= b && oMode <= bMode && oAbove <= bAbove + 3f, carKey + " scrape: 0 B GC added by the crash intake and deformer while scraping (median " + o +
                                                                      " B vs " + b + " B; steady " + oMode + " B vs " + bMode + " B; frames above it " +
                                                                      F(oAbove) + "/s vs " + F(bAbove) + "/s, with " + F(scrapes / 1.6f) + " scrape ticks/s)");
            }
            if (a > b) WriteLine("NOTE " + carKey + " scrape: other crash-bus listeners add " + (a - b) + " B per frame while scraping");
            car.Body.isKinematic = true;
            car.Repair();
            yield return null;
            bool rest = deform.MatchesRest(out string detail);
            Check(rest, carKey + " scrape: Repair restores the rest pose" + (rest ? "" : " (differs: " + detail + ")"));
            bench.ClearObstacle();
            car.Body.isKinematic = false;
        }

        private static ProfilerRecorder allocationRecorder;
        private static byte[] probeSink;

        private static long RecorderBytes() => allocationRecorder.Valid ? allocationRecorder.CurrentValue : 0;

        /// <summary>
        /// Picks a byte count that sees an allocation the moment it happens: GC.GetAllocatedBytesForCurrentThread (Unity's
        /// Mono reports 0), else the running value of the profiler's 'GC Allocated In Frame' counter within the frame.
        /// Each is tested with a 4096-byte array. Sets <see cref="TestDriveCrash.AllocatedBytes"/> to the one that works.
        /// </summary>
        private static bool ProbeWorks(out string note)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            probeSink = new byte[4096];
            long thread = GC.GetAllocatedBytesForCurrentThread() - before;
            if (thread >= 4096)
            {
                TestDriveCrash.AllocatedBytes = null;
                note = "GC.GetAllocatedBytesForCurrentThread (a 4096-byte array read as " + thread + " B)";
                return true;
            }
            if (!allocationRecorder.Valid) allocationRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame");
            long counter = -1;
            if (allocationRecorder.Valid)
            {
                long start = allocationRecorder.CurrentValue;
                probeSink = new byte[4096];
                counter = allocationRecorder.CurrentValue - start;
            }
            if (counter >= 4096 && counter < 4096 + 1024)
            {
                TestDriveCrash.AllocatedBytes = RecorderBytes;
                note = "profiler counter 'GC Allocated In Frame', read live (a 4096-byte array read as " + counter + " B; the thread count read " + thread + " B)";
                return true;
            }
            TestDriveCrash.AllocatedBytes = null;
            note = "a 4096-byte array read as " + thread + " B by GC.GetAllocatedBytesForCurrentThread and " + counter +
                   " B by the live 'GC Allocated In Frame' counter";
            return false;
        }

        private static void StartProbe(bool on)
        {
            TestDriveCrash.ProbedBytes = 0;
            TestDriveCrash.ProbedRegions = TestDriveCrash.AllocatingRegions = 0;
            TestDriveCrash.ProbeAllocations = on;
        }

        private static void StopProbe(out long bytes, out int regions, out int allocating)
        {
            TestDriveCrash.ProbeAllocations = false;
            bytes = TestDriveCrash.ProbedBytes;
            regions = TestDriveCrash.ProbedRegions;
            allocating = TestDriveCrash.AllocatingRegions;
        }

        private static IEnumerator MeasureGc(List<long> into, float seconds)
        {
            ProfilerRecorder gc = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame");
            try
            {
                yield return null;
                float end = Time.time + seconds;
                while (Time.time < end)
                {
                    yield return null;
                    if (gc.Valid) into.Add(gc.LastValue);
                }
            }
            finally
            {
                gc.Dispose();
            }
        }

        private static void Spread(List<long> values, float seconds, out long mode, out float aboveRate, out float excessRate)
        {
            mode = -1;
            aboveRate = excessRate = 0f;
            if (values.Count == 0) return;
            var counts = new Dictionary<long, int>();
            int best = 0;
            foreach (long v in values)
            {
                counts.TryGetValue(v, out int c);
                counts[v] = ++c;
                if (c > best || (c == best && v < mode)) { best = c; mode = v; }
            }
            int above = 0;
            long excess = 0;
            foreach (long v in values)
                if (v > mode) { above++; excess += v - mode; }
            aboveRate = above / seconds;
            excessRate = excess / seconds;
        }

        private static long Median(List<long> values)
        {
            if (values.Count == 0) return -1;
            var copy = new List<long>(values);
            copy.Sort();
            return copy[copy.Count / 2];
        }

        private static long Max(List<long> values)
        {
            long m = -1;
            foreach (long v in values) m = Math.Max(m, v);
            return m;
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

        private void SetDay()
        {
            if (world == null) return;
            MethodInfo setter = typeof(TestDriveDayNight).GetMethod("SetHour", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(float) }, null);
            if (setter != null) setter.Invoke(world, new object[] { 13f });
            else
            {
                FieldInfo field = typeof(TestDriveDayNight).GetField("<Hour>k__BackingField", Private);
                MethodInfo apply = typeof(TestDriveDayNight).GetMethod("Apply", Private, null, Type.EmptyTypes, null);
                if (field != null && apply != null)
                {
                    field.SetValue(world, 13f);
                    apply.Invoke(world, null);
                }
            }
            world.enabled = false;
            car.SetLights(world.IsNight);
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

        /// <summary>The wreck from its right side (side) or from ahead and to the right (the dented front).</summary>
        private IEnumerator Shoot(string file, bool side)
        {
            Transform c = car.transform;
            Vector3 position, lookAt;
            if (side)
            {
                position = c.TransformPoint(new Vector3(3.6f, 1.5f, car.HalfLength * 0.4f));
                lookAt = c.TransformPoint(new Vector3(0f, 0.6f, car.HalfLength - 0.2f));
            }
            else
            {
                position = c.TransformPoint(new Vector3(2.7f, 1.25f, car.HalfLength + 0.7f));
                lookAt = c.TransformPoint(new Vector3(0f, 0.55f, car.HalfLength - 0.45f));
            }
            BeginFreeCamera(position, lookAt);
            yield return Wait(0.6f);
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

        // ---------------------------------------------------------------- the showroom cars

        /// <summary>Every display car's mesh instances and a hash of their vertices: recorded before the runs and
        /// compared after them.</summary>
        private void FingerprintDisplays(bool record)
        {
            IList entries = Entries;
            if (entries == null) return;
            int meshes = 0, changed = 0;
            var sb = new StringBuilder();
            foreach (object entry in entries)
            {
                var display = Member(entry, "display") as Transform;
                if (display == null) continue;
                foreach (MeshFilter filter in display.GetComponentsInChildren<MeshFilter>(true))
                {
                    Mesh mesh = filter.sharedMesh;
                    if (mesh == null) continue;
                    meshes++;
                    string print = mesh.GetInstanceID() + ":" + Hash(mesh);
                    int id = filter.GetInstanceID();
                    if (record) displayPrints[id] = print;
                    else if (!displayPrints.TryGetValue(id, out string before) || before != print)
                    {
                        changed++;
                        if (sb.Length < 300) sb.Append(sb.Length > 0 ? ", " : "").Append(PathOf(filter.transform));
                    }
                }
            }
            if (record) WriteLine("SHOWROOM fingerprinted " + meshes + " display meshes");
            else Check(changed == 0 && meshes == displayPrints.Count, "the showroom display cars are untouched (" + meshes + " meshes, " + changed + " changed" +
                                                                       (sb.Length > 0 ? ": " + sb : "") + ")");
        }

        private static string Hash(Mesh mesh)
        {
            using (Mesh.MeshDataArray data = Mesh.AcquireReadOnlyMeshData(mesh))
            {
                var positions = new Unity.Collections.NativeArray<Vector3>(mesh.vertexCount, Unity.Collections.Allocator.Temp);
                data[0].GetVertices(positions);
                double h = 0;
                for (int i = 0; i < positions.Length; i++) h += (positions[i].x * 1.31 + positions[i].y * 2.17 + positions[i].z * 3.71) * ((i % 97) + 1);
                positions.Dispose();
                return mesh.vertexCount + "/" + h.ToString("R", Inv);
            }
        }
    }
}
