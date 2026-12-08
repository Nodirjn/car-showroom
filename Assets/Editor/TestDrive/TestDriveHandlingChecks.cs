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
/// Batch checks of the test-drive handling (tyre model, aids, driving modes, tyre marks, smoke, VR vignette). For each
/// car (E30, M4, Tesla, Concept) the run starts a test drive, seats the visitor and drives the car with scripted inputs
/// on a flat 600 m test pad of asphalt laid out of town (traffic and people held still):
///   standing      1.5 s parked, then D and full throttle: the car pulls away from rest (over 15 km/h within 3 s);
///   comfort_step  step steer to full lock at 80 km/h in Comfort: no spin (drift angle under 30 deg), the road wheels
///                 reach the lock within 0.2 s and the yaw rate follows within 0.45 s;
///   comfort_lift  a hard turn at 80 km/h, lift and brake mid-corner, then flick the other way, in Comfort: no spin;
///   sport_step    step steer at 80 km/h with full throttle in Sport: slides but is caught (under 30 deg);
///   drift         60 km/h, handbrake turn plus throttle in Drift: a sustained 20-45 deg drift for 2 s or more with
///                 counter-steer; tyre marks and smoke; the VR vignette narrows; 0 B GC per frame over the baseline;
///   brake         full brake from 100 km/h in Comfort: a straight stop (heading within 3 deg) that lays marks;
///   slalom        60 km/h, +-0.7 steer at 0.5 Hz in Comfort: no spin;
///   corner        Comfort cornering grip: full lock held at 35, 45, 50, 60 and 90 km/h (achieved radius and lateral g:
///                 a 12-15 m city junction at 35-45 km/h, 0.9-1.25 g from 45 km/h up), and a path follower holding a
///                 15 m circle at 40 km/h and a 60 m bend at 88 km/h with steering in hand;
///   damage        a damaged front-left wheel pulls the car left, Repair makes it run straight again.
/// It logs yaw rate, drift angle, speed and per-wheel slip, and saves top-down and chase shots
/// (handling_CAR_RUN_*.png). Menu: Aurelle > Checks > Test Drive Handling Checks. Batch, with graphics, without -quit:
///   AAC_OUT=DIR Unity -batchmode -projectPath PROJECT -executeMethod TestDriveHandlingChecks.Run
/// Environment: AAC_OUT output folder (default PROJECT/AAC_Out/handling); AAC_CARS comma list of profile keys
/// (default E30,M4,Tesla,Concept); AAC_RUNS comma list of runs (default all of the above); AAC_SHOTS 0 for no images.
/// Exit code 0 when every check passes.
/// </summary>
public static class TestDriveHandlingChecks
{
    private const string MenuPath = "Aurelle/Checks/Test Drive Handling Checks";
    private const string ScenePath = "Assets/Scenes/SampleScene.unity";
    private const string LogPrefix = "[Test Drive Handling Checks] ";
    private const string ResultFile = "handling_checks.txt";
    private const string KeyActive = "TestDriveHandlingChecks.Active";
    private const string KeyBatch = "TestDriveHandlingChecks.Batch";
    private const string KeyStart = "TestDriveHandlingChecks.Start";
    private const string KeyPhase = "TestDriveHandlingChecks.Phase";
    private const string KeyOutput = "TestDriveHandlingChecks.Output";
    private const string KeyExitCode = "TestDriveHandlingChecks.ExitCode";
    private const string KeyPlayAsked = "TestDriveHandlingChecks.PlayAsked";
    private const string KeyLeaveStart = "TestDriveHandlingChecks.LeaveStart";
    private const string KeyCars = "TestDriveHandlingChecks.Cars";
    private const string KeyRuns = "TestDriveHandlingChecks.Runs";
    private const string KeyShots = "TestDriveHandlingChecks.Shots";
    private const int PhaseEntering = 1, PhaseRunning = 2, PhaseLeaving = 3;
    private const float GlobalTimeout = 1500f, EnterPlayTimeout = 120f, LeaveTimeout = 60f;
    private const string DefaultCars = "E30,M4,Tesla,Concept";
    private const string DefaultRuns = "standing,comfort_step,comfort_lift,sport_step,drift,brake,slalom,corner,damage";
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

    /// <summary>Batch entry point: -executeMethod TestDriveHandlingChecks.Run (with graphics, without -quit).</summary>
    public static void Run() => Begin(Application.isBatchMode);

    private static string Env(string name)
    {
        string value = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static void Begin(bool exitWhenDone)
    {
        try
        {
            string output = Path.GetFullPath(Env("AAC_OUT") ?? Path.Combine(Path.GetDirectoryName(Application.dataPath), "AAC_Out", "handling"));
            Directory.CreateDirectory(output);
            SessionState.SetString(KeyOutput, output);
            SessionState.SetString(KeyCars, Env("AAC_CARS") ?? DefaultCars);
            SessionState.SetString(KeyRuns, Env("AAC_RUNS") ?? DefaultRuns);
            SessionState.SetBool(KeyShots, Env("AAC_SHOTS") != "0");
            SessionState.SetBool(KeyBatch, exitWhenDone);
            SessionState.SetFloat(KeyStart, (float)EditorApplication.timeSinceStartup);
            File.WriteAllText(Path.Combine(output, ResultFile), "# Test drive handling checks, " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv) +
                                                              ", Unity " + Application.unityVersion + ", quality " + QualitySettings.GetQualityLevel() +
                                                              ", cars " + SessionState.GetString(KeyCars, DefaultCars) + ", runs " +
                                                              SessionState.GetString(KeyRuns, DefaultRuns) + "\n");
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

    private static string Output => SessionState.GetString(KeyOutput, Path.Combine(Path.GetDirectoryName(Application.dataPath), "AAC_Out", "handling"));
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
    private static string F1(float value) => value.ToString("0.0", Inv);
    private static string F2(float value) => value.ToString("0.00", Inv);

    // ------------------------------------------------------------------ the checks

    private sealed class Checks : IDisposable
    {
        private static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static readonly Vector3 PadCentre = new Vector3(0f, 30f, 800f);
        private const float PadSize = 600f;
        private const int ShotWidth = 1600, ShotHeight = 900;

        private struct Sample
        {
            public float t, kmh, drift, yaw, steer, heading, throttle, aperture;
            public Vector3 position;
        }

        private struct WheelLog
        {
            public float t, kmh, drift, yaw, steer;
            public float s0, s1, s2, s3, a0, a1, a2, a3, m0, m1, m2, m3;
        }

        private readonly Stack<IEnumerator> stack = new Stack<IEnumerator>();
        private int lastFrame = -1;
        private bool passed = true;
        public bool Done { get; private set; }
        public bool Passed => passed;

        private readonly string output = Output;
        private readonly bool shots = SessionState.GetBool(KeyShots, true);
        private readonly string[] cars = SessionState.GetString(KeyCars, DefaultCars).Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
        private readonly string runs = SessionState.GetString(KeyRuns, DefaultRuns);

        private TestDriveManager manager;
        private TestDriveVehicle car;
        private Camera view;
        private TestDriveSpeedFx speedFx;
        private TestDriveSkidMarks marks;
        private TestDriveTyreFx tyreFx;
        private string carKey;
        private GameObject pad;
        private Material padMaterial, lineMaterial;
        private RenderTexture target;
        private TestDriveDayNight world;
        private bool worldWasEnabled = true;
        private readonly List<KeyValuePair<GameObject, bool>> hidden = new List<KeyValuePair<GameObject, bool>>();
        private readonly List<KeyValuePair<Behaviour, bool>> disabled = new List<KeyValuePair<Behaviour, bool>>();

        // Every frame is sampled, and batch runs reach about 2000 frames a second: 8192 samples held only about 4 s, so
        // the end of the drift hold and of the sport step was cut off and the checks read a truncated run.
        private readonly List<Sample> samples = new List<Sample>(65536);
        private readonly List<WheelLog> wheelLogs = new List<WheelLog>(256);
        private float nextWheelLog;
        private ProfilerRecorder gcRecorder;
        private bool gcRecording;
        private readonly List<long> gcValues = new List<long>(16384);
        private readonly List<long> gcBaseline = new List<long>(16384);
        private float headingUnwrap, lastRawHeading;
        private bool headingStarted;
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
            if (gcRecorder.Valid) gcRecorder.Dispose();
            TestDriveTyreModel.ProbeAllocations = false;
            TestDriveTyreModel.AllocatedBytes = null;
            TestDriveSpeedFx.ForceVrLookForShots = false;
            TestDriveHandlingAssist.SetMode(TestDriveHandlingAssist.Mode.Comfort);
            if (manager != null) manager.enabled = true;
            if (world != null) world.enabled = worldWasEnabled;
            foreach (var item in disabled) if (item.Key != null) item.Key.enabled = item.Value;
            foreach (var item in hidden) if (item.Key != null) item.Key.SetActive(item.Value);
            if (pad != null) Object.Destroy(pad);
            if (padMaterial != null) Object.Destroy(padMaterial);
            if (lineMaterial != null) Object.Destroy(lineMaterial);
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
            if (ok) return;
            passed = false;
            summary.Add("FAIL " + text);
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
            speedFx = manager.GetComponent<TestDriveSpeedFx>();
            target = new RenderTexture(ShotWidth, ShotHeight, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { antiAliasing = 4 };
            target.Create();
            BuildPad();
            ModeApiCheck();

            foreach (string key in cars)
            {
                carKey = key;
                yield return CarRuns(key);
            }
            WriteLine("SUMMARY " + (summary.Count == 0 ? "all checks passed" : string.Join(" | ", summary)));
            if (exceptionCount > 0) Fail(exceptionCount + " exceptions logged; the first: " + string.Join(" | ", exceptionSamples));
        }

        private void ModeApiCheck()
        {
            TestDriveHandlingAssist.Mode before = TestDriveHandlingAssist.Current;
            int raised = 0;
            Action<TestDriveHandlingAssist.Mode> count = m => raised++;
            TestDriveHandlingAssist.ModeChanged += count;
            TestDriveHandlingAssist.SetMode(TestDriveHandlingAssist.Mode.Comfort);
            TestDriveHandlingAssist.Mode a = TestDriveHandlingAssist.Cycle();
            TestDriveHandlingAssist.Mode b = TestDriveHandlingAssist.Cycle();
            TestDriveHandlingAssist.Mode c = TestDriveHandlingAssist.Cycle();
            TestDriveHandlingAssist.ModeChanged -= count;
            TestDriveHandlingAssist.SetMode(TestDriveHandlingAssist.Mode.Comfort);
            Check(before == TestDriveHandlingAssist.Mode.Comfort && a == TestDriveHandlingAssist.Mode.Sport && b == TestDriveHandlingAssist.Mode.Drift &&
                  c == TestDriveHandlingAssist.Mode.Comfort && raised == 3,
                "mode API: default " + before + ", cycle " + a + " " + b + " " + c + ", " + raised + " change events");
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
                manager.enabled = true;
                StartPrivateCoroutine("ReturnToShowroom");
                yield return WaitForState("Showroom", 30f);
            }
            manager.Request(index);
            yield return WaitForState("Outside", 300f);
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
            yield return Wait(0.6f);
            manager.enabled = false;   // the scripted driver sets the inputs
            Determinism();
            SetDay();
            marks = car.GetComponent<TestDriveSkidMarks>();
            tyreFx = car.GetComponent<TestDriveTyreFx>();
            if (car.Tyres == null || marks == null || tyreFx == null)
            {
                Fail(key + ": no tyre model, tyre marks or tyre fx on the car");
                yield break;
            }
            TestDriveSpeedFx.ForceVrLookForShots = true;
            TestDriveHandlingProfile hp = car.Tyres.Profile;
            var drivenText = new StringBuilder();
            for (int i = 0; i < car.Wheels.Count; i++) drivenText.Append(car.Wheels[i].driven ? (car.Wheels[i].front ? "F" : "R") : "-");
            WriteLine("CAR " + key + " (" + car.Profile.DisplayName + "): mass " + F(car.Body.mass) + " kg, wheelbase " + F2(car.WheelBase) + " m, track " +
                      F2(car.Track) + " m, wheel radius " + F2(car.WheelRadius) + " m; tyre mu " + F2(hp.Mu) + ", peak " + F1(hp.PeakSlipAngle) +
                      " deg / " + F2(hp.PeakSlipRatio) + ", front drive share " + F2(hp.FrontDriveShare) + ", driven " + drivenText +
                      "; marks capacity " + marks.Capacity + " segments");

            yield return Place(0f, TestDriveHandlingAssist.Mode.Comfort);
            yield return Drive(0.4f, t => Vector4.zero, null);

            if (Wanted("standing")) yield return StandingStart();
            if (Wanted("comfort_step")) yield return ComfortStep();
            if (Wanted("comfort_lift")) yield return ComfortLift();
            if (Wanted("sport_step")) yield return SportStep();
            if (Wanted("drift")) yield return DriftRun();
            if (Wanted("brake")) yield return BrakeRun();
            if (Wanted("slalom")) yield return Slalom();
            if (Wanted("corner")) yield return CornerRun();
            if (Wanted("damage")) yield return DamageRun();
            TestDriveHandlingAssist.SetMode(TestDriveHandlingAssist.Mode.Comfort);
            car.SetDriverInput(0f, 0f, 0f, false, false);
            manager.enabled = true;
        }

        // ---------------------------------------------------------------- driving

        private Vector3 PadStart => new Vector3(PadCentre.x, PadCentre.y + 0.04f, PadCentre.z - 180f);

        /// <summary>The car at the pad's start, heading +Z, rolling at <paramref name="kmh"/> in D (in a gear that
        /// suits the speed), engine running.</summary>
        private IEnumerator Place(float kmh, TestDriveHandlingAssist.Mode mode)
        {
            TestDriveHandlingAssist.SetMode(mode);
            car.SetDriverInput(0f, 0f, 0f, false, false);
            // Batch runs draw well over 1000 frames a second, so frames pass without a physics step; with interpolation
            // on, the pose of a car still moving before the teleport could come back. The teleport is simulated first
            // (two physics steps, interpolation off, put back after) and only then does the car get its speed.
            RigidbodyInterpolation interpolation = car.Body.interpolation;
            car.Body.interpolation = RigidbodyInterpolation.None;
            car.PlaceOnRoad(PadStart, Quaternion.identity);
            if (!car.EngineRunning)
            {
                car.StartEngine();
                float until = Time.time + 3f;
                while (!car.EngineRunning && Time.time < until) yield return null;
            }
            car.SetSelector(TestDriveVehicle.Selector.D);
            yield return null;
            yield return null;
            float stepped = Time.fixedTime + 1.5f * Time.fixedDeltaTime, wallLimit = Time.realtimeSinceStartup + 2f;
            while (Time.fixedTime < stepped && Time.realtimeSinceStartup < wallLimit) yield return null;
            car.Body.interpolation = interpolation;
            float v = kmh / 3.6f;
            car.Body.linearVelocity = Vector3.forward * v;
            car.Body.angularVelocity = Vector3.zero;
            SetGear(v);
            car.Tyres.SyncSpin();
            headingStarted = false;
        }

        private void SetGear(float speed)
        {
            TestDriveCarProfile p = car.Profile;
            int best = p.Gears.Length - 1;
            for (int g = 0; g < p.Gears.Length; g++)
            {
                float rpm = speed / Mathf.Max(0.1f, car.WheelRadius) * p.Gears[g] * p.FinalDrive * 60f / (2f * Mathf.PI);
                if (rpm < p.RedlineRpm * 0.72f) { best = g; break; }
            }
            typeof(TestDriveVehicle).GetField("gear", Private)?.SetValue(car, best);
        }

        private Vector4 Cruise(float kmh, float steer)
        {
            float error = kmh - car.SpeedKmh;
            return new Vector4(Mathf.Clamp(error * 0.12f + 0.25f, 0f, 1f), Mathf.Clamp(-error * 0.08f - 0.2f, 0f, 1f), steer, 0f);
        }

        private float Heading()
        {
            Vector3 f = car.transform.forward;
            float raw = Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg;
            if (!headingStarted)
            {
                headingStarted = true;
                headingUnwrap = raw;
            }
            else headingUnwrap += Mathf.DeltaAngle(lastRawHeading, raw);
            lastRawHeading = raw;
            return headingUnwrap;
        }

        /// <summary>Drives for a time with inputs (throttle, brake, steer, handbrake) from <paramref name="control"/>
        /// (seconds since the start); every frame is sampled.</summary>
        private IEnumerator Drive(float seconds, Func<float, Vector4> control, Func<bool> stop)
        {
            float start = Time.time;
            while (Time.time - start < seconds)
            {
                float t = Time.time - start;
                Vector4 c = control(t);
                car.SetDriverInput(c.x, c.y, c.z, c.w > 0.5f, false);
                var s = new Sample
                {
                    t = Time.time, kmh = car.SpeedKmh, drift = car.DriftAngle, yaw = car.YawRateDeg, steer = car.SteerAngle, heading = Heading(),
                    throttle = c.x, aperture = speedFx != null ? speedFx.VignetteAperture : 0f, position = car.transform.position
                };
                if (samples.Count < samples.Capacity) samples.Add(s);
                if (Time.time >= nextWheelLog && wheelLogs.Count < wheelLogs.Capacity)
                {
                    nextWheelLog = Time.time + 0.5f;
                    TestDriveTyreModel.Wheel[] w = car.Tyres.Wheels;
                    wheelLogs.Add(new WheelLog
                    {
                        t = Time.time, kmh = s.kmh, drift = s.drift, yaw = s.yaw, steer = s.steer,
                        s0 = w[0].SlipRatio, s1 = w[1].SlipRatio, s2 = w[2].SlipRatio, s3 = w[3].SlipRatio,
                        a0 = w[0].SlipAngle, a1 = w[1].SlipAngle, a2 = w[2].SlipAngle, a3 = w[3].SlipAngle,
                        m0 = w[0].Mark, m1 = w[1].Mark, m2 = w[2].Mark, m3 = w[3].Mark
                    });
                }
                if (gcRecording && gcRecorder.Valid && gcValues.Count < gcValues.Capacity) gcValues.Add(gcRecorder.LastValue);
                if (stop != null && stop()) yield break;
                yield return null;
            }
        }

        private void BeginRun()
        {
            samples.Clear();
            wheelLogs.Clear();
            nextWheelLog = 0f;
        }

        private void Stats(int from, out float maxDrift, out float maxYaw, out float headingChange, out float endKmh)
        {
            maxDrift = maxYaw = 0f;
            headingChange = 0f;
            endKmh = 0f;
            if (samples.Count == 0 || from >= samples.Count) return;
            for (int i = from; i < samples.Count; i++)
            {
                maxDrift = Mathf.Max(maxDrift, Mathf.Abs(samples[i].drift));
                maxYaw = Mathf.Max(maxYaw, Mathf.Abs(samples[i].yaw));
            }
            headingChange = samples[samples.Count - 1].heading - samples[from].heading;
            endKmh = samples[samples.Count - 1].kmh;
        }

        private void WriteWheelLogs(string run)
        {
            foreach (WheelLog l in wheelLogs)
                WriteLine("WHEELS " + carKey + " " + run + " t " + F2(l.t) + ": " + F1(l.kmh) + " km/h, drift " + F1(l.drift) + " deg, yaw " + F1(l.yaw) +
                          " deg/s, steer " + F1(l.steer) + " deg; slip ratio FL " + F2(l.s0) + " FR " + F2(l.s1) + " RL " + F2(l.s2) + " RR " + F2(l.s3) +
                          "; slip angle " + F1(l.a0) + " " + F1(l.a1) + " " + F1(l.a2) + " " + F1(l.a3) + " deg; marks " + F2(l.m0) + " " + F2(l.m1) + " " +
                          F2(l.m2) + " " + F2(l.m3));
        }

        // ---------------------------------------------------------------- runs

        /// <summary>From rest after 1.5 s parked (long enough for PhysX's walking-pace tyre hold to engage), D and full
        /// throttle must pull the car away: over 15 km/h within 3 s.</summary>
        private IEnumerator StandingStart()
        {
            BeginRun();
            yield return Place(0f, TestDriveHandlingAssist.Mode.Comfort);
            car.SetSelector(TestDriveVehicle.Selector.P);
            yield return Drive(1.5f, t => Vector4.zero, null);
            car.SetSelector(TestDriveVehicle.Selector.D);
            float top = 0f;
            yield return Drive(3f, t =>
            {
                top = Mathf.Max(top, car.SpeedKmh);
                return new Vector4(1f, 0f, 0f, 0f);
            }, null);
            top = Mathf.Max(top, car.SpeedKmh);
            WriteLine("RUN " + carKey + " standing: 1.5 s parked, then D and full throttle for 3 s: top " + F1(top) + " km/h");
            Check(top > 15f, carKey + " standing: pulls away from rest (top " + F1(top) + " km/h > 15 within 3 s)");
            car.SetDriverInput(0f, 0f, 0f, false, false);
        }

        private IEnumerator ComfortStep()
        {
            BeginRun();
            yield return Place(80f, TestDriveHandlingAssist.Mode.Comfort);
            yield return Drive(1.2f, t => Cruise(80f, 0f), null);
            int from = samples.Count;
            float startKmh = car.SpeedKmh;
            yield return Drive(4f, t => new Vector4(0.35f, 0f, 1f, 0f), null);
            Stats(from, out float maxDrift, out float maxYaw, out float turned, out float endKmh);
            // Steering response to the key: time until the road wheels stand at 90 % of the lock, and until the yaw rate
            // reaches 63 % of its peak.
            float lockSteer = 0f, wheelsAt = -1f, yawAt = -1f;
            for (int i = from; i < samples.Count; i++) lockSteer = Mathf.Max(lockSteer, Mathf.Abs(samples[i].steer));
            for (int i = from; i < samples.Count; i++)
            {
                if (wheelsAt < 0f && Mathf.Abs(samples[i].steer) >= 0.9f * lockSteer) wheelsAt = samples[i].t - samples[from].t;
                if (yawAt < 0f && Mathf.Abs(samples[i].yaw) >= 0.63f * maxYaw) yawAt = samples[i].t - samples[from].t;
            }
            WriteLine("RUN " + carKey + " comfort_step: step to full steer at " + F1(startKmh) + " km/h, throttle 0.35, 4 s: max drift angle " + F1(maxDrift) +
                      " deg, max yaw rate " + F1(maxYaw) + " deg/s, turned " + F1(turned) + " deg, end " + F1(endKmh) + " km/h; road wheels at 90 % of the " +
                      F1(lockSteer) + " deg lock after " + F2(wheelsAt) + " s, yaw rate at 63 % after " + F2(yawAt) + " s");
            Check(wheelsAt >= 0f && wheelsAt <= 0.2f && yawAt >= 0f && yawAt <= 0.45f,
                carKey + " comfort_step: the steering answers at once (road wheels at 90 % of the lock in " + F2(wheelsAt) + " s <= 0.2, yaw rate at 63 % in " +
                F2(yawAt) + " s <= 0.45)");
            WriteWheelLogs("comfort_step");
            Check(maxDrift < 30f, carKey + " comfort_step: no spin in Comfort (max drift angle " + F1(maxDrift) + " deg < 30)");
            Check(Mathf.Abs(turned) > 30f, carKey + " comfort_step: the car turns (" + F1(turned) + " deg)");
            if (shots) yield return TopShot("handling_" + carKey + "_comfort_step_top.png", from);
        }

        private IEnumerator ComfortLift()
        {
            BeginRun();
            yield return Place(80f, TestDriveHandlingAssist.Mode.Comfort);
            yield return Drive(1f, t => Cruise(80f, 0f), null);
            int from = samples.Count;
            yield return Drive(4f, t => t < 1.5f ? new Vector4(0.6f, 0f, 1f, 0f)
                : t < 3f ? new Vector4(0f, 0.5f, 1f, 0f)
                : new Vector4(0f, 0f, -1f, 0f), null);
            Stats(from, out float maxDrift, out float maxYaw, out float turned, out float endKmh);
            WriteLine("RUN " + carKey + " comfort_lift: hard right at 80 km/h, lift and brake mid-corner, flick left: max drift angle " + F1(maxDrift) +
                      " deg, max yaw rate " + F1(maxYaw) + " deg/s, turned " + F1(turned) + " deg, end " + F1(endKmh) + " km/h");
            Check(maxDrift < 30f, carKey + " comfort_lift: no spin in Comfort (max drift angle " + F1(maxDrift) + " deg < 30)");
        }

        private IEnumerator SportStep()
        {
            BeginRun();
            yield return Place(80f, TestDriveHandlingAssist.Mode.Sport);
            yield return Drive(1f, t => Cruise(80f, 0f), null);
            int from = samples.Count;
            yield return Drive(3.5f, t => new Vector4(1f, 0f, 1f, 0f), null);
            yield return Drive(1.5f, t => new Vector4(0.3f, 0f, 0f, 0f), null);
            Stats(from, out float maxDrift, out float maxYaw, out float turned, out float endKmh);
            float endDrift = Mathf.Abs(samples[samples.Count - 1].drift);
            WriteLine("RUN " + carKey + " sport_step: full steer and full throttle at 80 km/h in Sport, then straighten: max drift angle " + F1(maxDrift) +
                      " deg, max yaw rate " + F1(maxYaw) + " deg/s, turned " + F1(turned) + " deg, end drift " + F1(endDrift) + " deg at " + F1(endKmh) + " km/h");
            Check(maxDrift < 30f && endDrift < 8f, carKey + " sport_step: slides but is caught (max " + F1(maxDrift) + " deg < 30, ends at " + F1(endDrift) + " deg)");
            Check(maxDrift >= 4f, carKey + " sport_step: the rear moves when provoked (max drift " + F1(maxDrift) + " deg >= 4)");
        }

        private IEnumerator DriftRun()
        {
            BeginRun();
            yield return Place(60f, TestDriveHandlingAssist.Mode.Drift);
            gcBaseline.Clear();
            gcRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame");
            yield return Drive(0.5f, t => Cruise(60f, 0f), null);
            gcValues.Clear();
            gcRecording = true;
            yield return Drive(1f, t => Cruise(60f, 0f), null);
            gcRecording = false;
            gcBaseline.AddRange(gcValues);
            gcValues.Clear();
            float straightAperture = speedFx != null ? speedFx.VignetteAperture : 0f;
            int segmentsBefore = marks.SegmentsLaid, puffsBefore = tyreFx.PuffsEmitted;
            int from = samples.Count;
            // Turn in left with the handbrake, then hold the drift on the throttle (the counter-steer aid steers).
            yield return Drive(0.7f, t => new Vector4(0.35f, 0f, -1f, 1f), null);
            int hold = samples.Count;
            gcValues.Clear();
            float holdStart = Time.time;
            TestDriveTyreModel.ClearProbe();
            TestDriveTyreModel.AllocatedBytes = RecorderBytes;
            yield return Drive(6f, t =>
            {
                float angle = Mathf.Abs(car.DriftAngle);
                float throttle = Mathf.Clamp(0.85f + 0.025f * (30f - angle), 0.4f, 1f);
                return new Vector4(throttle, 0f, -0.3f, 0f);
            }, () =>
            {
                float t = Time.time - holdStart;
                bool window = t > 1.0f && t < 3.0f;
                gcRecording = window;
                TestDriveTyreModel.ProbeAllocations = window;
                return false;
            });
            gcRecording = false;
            TestDriveTyreModel.ProbeAllocations = false;
            TestDriveTyreModel.AllocatedBytes = null;
            if (gcRecorder.Valid) gcRecorder.Dispose();
            if (shots) yield return ChaseShot("handling_" + carKey + "_drift_chase.png");
            float holdAperture = 1000f, minAperture = 1000f;
            for (int i = hold; i < samples.Count; i++)
            {
                minAperture = Mathf.Min(minAperture, samples[i].aperture);
                if (Mathf.Abs(samples[i].drift) > 15f) holdAperture = Mathf.Min(holdAperture, samples[i].aperture);
            }
            yield return Drive(2.5f, t => new Vector4(0f, 0.4f, 0f, 0f), () => car.SpeedKmh < 5f);
            int segments = marks.SegmentsLaid - segmentsBefore, puffs = tyreFx.PuffsEmitted - puffsBefore;

            // The longest stretch held at 20-45 degrees, and the share of it with counter-steer.
            float best = 0f, runStart = -1f, counterBest = 0f;
            int counterFrames = 0, frames = 0;
            float meanDrift = 0f, meanKmh = 0f;
            int bestStartIndex = -1, bestEndIndex = -1, runStartIndex = -1;
            for (int i = hold; i < samples.Count; i++)
            {
                Sample s = samples[i];
                bool inside = Mathf.Abs(s.drift) >= 20f && Mathf.Abs(s.drift) <= 45f && s.kmh > 12f;
                if (inside)
                {
                    if (runStart < 0f) { runStart = s.t; runStartIndex = i; counterFrames = 0; frames = 0; }
                    frames++;
                    if (s.steer * s.drift > 0f) counterFrames++;
                    float length = s.t - runStart;
                    if (length > best)
                    {
                        best = length;
                        bestStartIndex = runStartIndex;
                        bestEndIndex = i;
                        counterBest = frames > 0 ? (float)counterFrames / frames : 0f;
                    }
                }
                else runStart = -1f;
            }
            if (bestStartIndex >= 0)
            {
                for (int i = bestStartIndex; i <= bestEndIndex; i++) { meanDrift += Mathf.Abs(samples[i].drift); meanKmh += samples[i].kmh; }
                int n = bestEndIndex - bestStartIndex + 1;
                meanDrift /= n;
                meanKmh /= n;
            }
            Stats(from, out float maxDrift, out float maxYaw, out float turned, out float endKmh);
            WriteLine("RUN " + carKey + " drift: handbrake turn at 60 km/h in Drift, throttle hold: longest 20-45 deg stretch " + F2(best) +
                      " s (mean " + F1(meanDrift) + " deg at " + F1(meanKmh) + " km/h, counter-steer in " + F1(counterBest * 100f) + " % of it); max drift " +
                      F1(maxDrift) + " deg, max yaw rate " + F1(maxYaw) + " deg/s, turned " + F1(turned) + " deg; marks " + segments + " segments (FL/FR/RL/RR " +
                      marks.SegmentsPerWheel[0] + "/" + marks.SegmentsPerWheel[1] + "/" + marks.SegmentsPerWheel[2] + "/" + marks.SegmentsPerWheel[3] +
                      " total), smoke " + puffs + " puffs (" + tyreFx.SmokeAlive + " alive)");
            WriteWheelLogs("drift");
            Check(best >= 2f, carKey + " drift: sustained 20-45 deg drift for " + F2(best) + " s (>= 2 s)");
            Check(counterBest >= 0.6f, carKey + " drift: counter-steer held through the drift (" + F1(counterBest * 100f) + " % of frames)");
            Check(maxDrift < 75f, carKey + " drift: no spin-out (max " + F1(maxDrift) + " deg)");
            Check(segments > 20, carKey + " drift: tyre marks laid (" + segments + " segments)");
            Check(puffs > 20, carKey + " drift: tyre smoke (" + puffs + " puffs)");
            WriteLine("VIGNETTE " + carKey + " drift: aperture straight at 60 km/h " + F1(straightAperture) + " deg, in the drift " + F1(holdAperture) +
                      " deg (min " + F1(minAperture) + ")");
            Check(holdAperture < straightAperture - 4f, carKey + " drift: the VR vignette narrows with yaw and drift (" + F1(straightAperture) + " -> " +
                                                       F1(holdAperture) + " deg)");
            long gcMedian = Median(gcValues), baseMedian = Median(gcBaseline);
            long gcMode = Mode(gcValues), baseMode = Mode(gcBaseline);
            WriteLine("GC " + carKey + " drift: whole frame " + gcValues.Count + " frames, median " + gcMedian + " B, steady " + gcMode + " B, max " +
                      Max(gcValues) + " B; straight-cruise baseline median " + baseMedian + " B, steady " + baseMode + " B; handling code probe " +
                      TestDriveTyreModel.ProbedBytes + " B in " + TestDriveTyreModel.AllocatingRegions + " of " + TestDriveTyreModel.ProbedRegions + " regions (" +
                      TestDriveTyreModel.ProbeCacheFills + " one-time ground-surface cache fills left out)");
            // The frame counter also sees other threads (the audio mixer, the editor); this thread's own counter does not.
            long threadBefore = GC.GetAllocatedBytesForCurrentThread();
            byte[] calibration = new byte[4096];
            bool threadCounter = GC.GetAllocatedBytesForCurrentThread() - threadBefore >= calibration.Length;
            long[] byRegion = TestDriveTyreModel.ProbedBytesByRegion;
            WriteLine("GC " + carKey + " drift probe by region (frame counter): vehicle step and visuals " + byRegion[0] + " B, tyre marks " + byRegion[1] +
                      " B, smoke " + byRegion[2] + " B, speed effects " + byRegion[3] + " B; main-thread counter " +
                      (threadCounter ? TestDriveTyreModel.ProbedThreadBytes + " B" : "not available"));
            // Per-frame allocation means bytes in (nearly) every region. The frame counter now and then books a few bytes
            // (17, 34, 40 B: not even managed object sizes) into one region in thousands, also in code that allocates
            // nothing; those rare blips come from elsewhere (other threads, batched accounting) and are reported, not failed.
            int probed = TestDriveTyreModel.ProbedRegions, allocating = TestDriveTyreModel.AllocatingRegions;
            bool probeClean = TestDriveTyreModel.ProbedBytes == 0 || (threadCounter && TestDriveTyreModel.ProbedThreadBytes == 0) ||
                              (allocating * 1000 <= probed && TestDriveTyreModel.ProbedBytes < 2048);
            Check(probed > 100 && probeClean,
                carKey + " drift: no per-frame GC in the handling code while drifting (" + TestDriveTyreModel.ProbedBytes + " B in " + allocating + " of " +
                probed + " probed regions, " + (100f * (probed - allocating) / Mathf.Max(1, probed)).ToString("0.00", Inv) +
                " % of regions 0 B; vehicle step and visuals, tyre marks, smoke, speed effects)");
            Check(gcValues.Count > 10 && gcMedian <= baseMedian, carKey + " drift: no GC per frame over the straight-cruise baseline (median " +
                                                                 gcMedian + " vs " + baseMedian + " B)");
            if (shots) yield return TopShot("handling_" + carKey + "_drift_top.png", from);
        }

        private IEnumerator BrakeRun()
        {
            BeginRun();
            yield return Place(100f, TestDriveHandlingAssist.Mode.Comfort);
            yield return Drive(1f, t => Cruise(100f, 0f), null);
            int from = samples.Count;
            int segmentsBefore = marks.SegmentsLaid;
            Vector3 start = car.transform.position;
            float startKmh = car.SpeedKmh, startTime = Time.time;
            yield return Drive(8f, t => new Vector4(0f, 1f, 0f, 0f), () => car.SpeedKmh < 0.5f);
            float time = Time.time - startTime;
            Vector3 end = car.transform.position;
            float distance = end.z - start.z, lateral = end.x - start.x;
            Stats(from, out float maxDrift, out float maxYaw, out float turned, out float _);
            int segments = marks.SegmentsLaid - segmentsBefore;
            WriteLine("RUN " + carKey + " brake: full brake from " + F1(startKmh) + " km/h: stopped in " + F2(time) + " s over " + F1(distance) + " m (" +
                      F2(startKmh / 3.6f / Mathf.Max(0.1f, time) / 9.81f) + " g), lateral " + F2(lateral) + " m, heading change " + F2(turned) +
                      " deg, max drift " + F1(maxDrift) + " deg; marks " + segments + " segments");
            WriteWheelLogs("brake");
            Check(Mathf.Abs(turned) < 3f && Mathf.Abs(lateral) < 1f, carKey + " brake: straight stop (heading " + F2(turned) + " deg, lateral " + F2(lateral) + " m)");
            Check(distance > 25f && distance < 65f, carKey + " brake: stopping distance " + F1(distance) + " m plausible (25-65 m)");
            Check(segments > 10, carKey + " brake: marks laid (" + segments + " segments)");
            if (shots) yield return TopShot("handling_" + carKey + "_brake_top.png", from);
        }

        private IEnumerator Slalom()
        {
            BeginRun();
            yield return Place(60f, TestDriveHandlingAssist.Mode.Comfort);
            yield return Drive(0.8f, t => Cruise(60f, 0f), null);
            int from = samples.Count;
            yield return Drive(6f, t => Cruise(60f, 0.7f * Mathf.Sin(2f * Mathf.PI * 0.5f * t)), null);
            Stats(from, out float maxDrift, out float maxYaw, out float turned, out float endKmh);
            WriteLine("RUN " + carKey + " slalom: +-0.7 steer at 0.5 Hz, 60 km/h, Comfort: max drift " + F1(maxDrift) + " deg, max yaw rate " + F1(maxYaw) +
                      " deg/s, net heading " + F1(turned) + " deg, end " + F1(endKmh) + " km/h");
            Check(maxDrift < 30f, carKey + " slalom: no spin (max drift " + F1(maxDrift) + " deg)");
        }

        // ---------------------------------------------------------------- cornering

        /// <summary>Speeds (km/h) of the full-lock circles.</summary>
        private static readonly float[] LockSpeeds = { 35f, 45f, 50f, 60f, 90f };

        /// <summary>
        /// Cornering grip in Comfort. (1) Full right lock (the keyboard's D) held at a steady speed: the achieved radius
        /// and lateral acceleration over the last 1.5 s, at 35, 45, 50, 60 and 90 km/h. (2) A path follower holds a circle
        /// of 15 m at 40 km/h (a city junction) and of 60 m at 88 km/h (a sweeping bend): the car must stay on it with
        /// steering in hand. Every circle logs the per-wheel loads, forces and slips and the yaw moments (tyres, aids).
        /// </summary>
        private IEnumerator CornerRun()
        {
            var radius = new float[LockSpeeds.Length];
            var latG = new float[LockSpeeds.Length];
            var line = new StringBuilder();
            for (int k = 0; k < LockSpeeds.Length; k++)
            {
                float kmh = LockSpeeds[k];
                BeginRun();
                yield return Place(kmh, TestDriveHandlingAssist.Mode.Comfort);
                yield return Drive(0.3f, t => Hold(kmh, 0f), null);
                int from = samples.Count;
                float start = Time.time;
                yield return Drive(4.5f, t => Hold(kmh, 1f), null);
                Steady(start + 3f, out float meanKmh, out float meanYaw, out float meanSteer);
                Stats(from, out float maxDrift, out float _, out float turned, out float _);
                float v = meanKmh / 3.6f, w = Mathf.Abs(meanYaw) * Mathf.Deg2Rad;
                radius[k] = w > 1e-3f ? v / w : 9999f;
                latG[k] = v * w / 9.81f;
                WriteLine("RUN " + carKey + " corner_lock " + F(kmh) + ": full right lock held at " + F1(meanKmh) + " km/h: radius " + F1(radius[k]) +
                          " m, lateral " + F2(latG[k]) + " g, yaw " + F1(meanYaw) + " deg/s, road-wheel angle " + F1(meanSteer) + " deg, max drift " +
                          F1(maxDrift) + " deg, turned " + F1(turned) + " deg");
                Diagnose("corner_lock " + F(kmh), 1f);
                line.Append(k == 0 ? "" : ", ").Append(F(kmh)).Append(" km/h R ").Append(F1(radius[k])).Append(" m ").Append(F2(latG[k])).Append(" g");
                Check(maxDrift < 20f, carKey + " corner_lock " + F(kmh) + ": full lock in Comfort never slides away (max drift " + F1(maxDrift) + " deg < 20)");
                if (shots && k == 0) yield return TopShot("handling_" + carKey + "_corner_lock35_top.png", from);
            }
            WriteLine("CORNER " + carKey + " full lock in Comfort: " + line);
            // 35-45 km/h: a 90-degree city junction of 12-15 m radius is easy; 50 km/h on the racing line (about 20 m).
            Check(radius[0] <= 12.5f, carKey + " corner: full lock at 35 km/h turns a 12.5 m radius or tighter (" + F1(radius[0]) + " m)");
            Check(radius[1] <= 17.5f, carKey + " corner: full lock at 45 km/h turns a 17.5 m radius or tighter (" + F1(radius[1]) + " m)");
            Check(radius[2] <= 21.5f, carKey + " corner: full lock at 50 km/h turns a 21.5 m radius or tighter (" + F1(radius[2]) + " m)");
            bool gripBand = true;
            for (int k = 1; k < LockSpeeds.Length; k++) gripBand &= latG[k] >= 0.9f && latG[k] <= 1.25f;
            Check(gripBand, carKey + " corner: lateral grip at full lock 0.9-1.25 g from 45 to 90 km/h (" + F2(latG[1]) + ", " + F2(latG[2]) + ", " +
                            F2(latG[3]) + ", " + F2(latG[4]) + " g)");
            Check(radius[4] <= 64f, carKey + " corner: full lock at 90 km/h turns a 64 m radius or tighter (" + F1(radius[4]) + " m)");

            yield return HoldCircle(40f, 15f, "junction");
            yield return HoldCircle(88f, 60f, "bend");
        }

        /// <summary>Speed hold for the cornering runs: firmer than <see cref="Cruise"/> (the front tyres scrub speed at
        /// the limit).</summary>
        private Vector4 Hold(float kmh, float steer)
        {
            float error = kmh - car.SpeedKmh;
            return new Vector4(Mathf.Clamp(error * 0.25f + 0.3f, 0f, 1f), Mathf.Clamp(-error * 0.1f - 0.25f, 0f, 1f), steer, 0f);
        }

        /// <summary>Means over the samples from <paramref name="since"/> (game time): speed, yaw rate, road-wheel angle.</summary>
        private void Steady(float since, out float kmh, out float yaw, out float steer)
        {
            kmh = yaw = steer = 0f;
            int n = 0;
            for (int i = 0; i < samples.Count; i++)
            {
                if (samples[i].t < since) continue;
                kmh += samples[i].kmh;
                yaw += samples[i].yaw;
                steer += samples[i].steer;
                n++;
            }
            if (n == 0) return;
            kmh /= n;
            yaw /= n;
            steer /= n;
        }

        /// <summary>A path follower holds a right-hand circle of <paramref name="radius"/> at <paramref name="kmh"/> in
        /// Comfort (pure pursuit on the circle, a PI loop from the path curvature to the steering input).</summary>
        private IEnumerator HoldCircle(float kmh, float radius, string label)
        {
            BeginRun();
            yield return Place(kmh, TestDriveHandlingAssist.Mode.Comfort);
            Vector3 centre = car.transform.position + Vector3.right * radius;
            float input = 0f, integral = 0f, last = Time.time;
            float sumE = 0f, maxE = 0f, sumInput = 0f, maxInput = 0f, sumG = 0f;
            int n = 0;
            float start = Time.time, seconds = Mathf.Max(6f, 1.4f * Mathf.PI * radius / (kmh / 3.6f));
            int from = samples.Count;
            yield return Drive(seconds, t =>
            {
                float dt = Mathf.Max(0f, Time.time - last);
                last = Time.time;
                Vector3 d = car.transform.position - centre;
                d.y = 0f;
                float r = Mathf.Max(0.1f, d.magnitude);
                Vector3 radial = d / r;
                Vector3 v = car.Body.linearVelocity;
                v.y = 0f;
                float speed = Mathf.Max(1f, v.magnitude);
                float e = r - radius;                                  // positive: outside the circle
                float outward = Vector3.Dot(v / speed, radial);       // sine of the heading error, positive pointing out
                float ahead = Mathf.Max(6f, 0.55f * speed);
                float wanted = 1f / radius + 2f * (e + ahead * outward) / (ahead * ahead);
                float actual = car.YawRateDeg * Mathf.Deg2Rad / speed;
                float full = 9.81f / (speed * speed);                  // about the curvature of a 1 g turn
                float error = (wanted - actual) / full;
                integral = Mathf.Clamp(integral + dt * 2.5f * error, -1f, 1f);
                input = Mathf.Clamp(integral + 0.35f * error, -1f, 1f);
                if (t > seconds * 0.45f)
                {
                    sumE += e;
                    maxE = Mathf.Max(maxE, Mathf.Abs(e));
                    sumInput += Mathf.Abs(input);
                    maxInput = Mathf.Max(maxInput, Mathf.Abs(input));
                    sumG += speed * Mathf.Abs(car.YawRateDeg) * Mathf.Deg2Rad / 9.81f;
                    n++;
                }
                return Hold(kmh, input);
            }, null);
            Stats(from, out float maxDrift, out float _, out float turned, out float endKmh);
            float meanE = n > 0 ? sumE / n : 99f, meanInput = n > 0 ? sumInput / n : 1f, meanG = n > 0 ? sumG / n : 0f;
            WriteLine("RUN " + carKey + " corner_" + label + ": holds a " + F(radius) + " m circle at " + F(kmh) + " km/h (end " + F1(endKmh) +
                      " km/h): mean radial error " + F2(meanE) + " m, max " + F2(maxE) + " m, steering input mean " + F2(meanInput) + " max " +
                      F2(maxInput) + ", lateral " + F2(meanG) + " g, max drift " + F1(maxDrift) + " deg, turned " + F1(turned) + " deg");
            Diagnose("corner_" + label, input);
            Check(Mathf.Abs(meanE) < 1.2f && maxE < 3f && meanInput < 0.95f && maxDrift < 12f,
                carKey + " corner_" + label + ": holds the " + F(radius) + " m circle at " + F(kmh) + " km/h in Comfort (radial error mean " + F2(meanE) +
                " max " + F2(maxE) + " m, input " + F2(meanInput) + ", drift " + F1(maxDrift) + " deg)");
            if (shots) yield return TopShot("handling_" + carKey + "_corner_" + label + "_top.png", from);
        }

        /// <summary>Per-wheel load, forces and slips, and the yaw moments about the centre of mass: the tyres' and the
        /// stability control's (recomputed with the car's own inputs).</summary>
        private void Diagnose(string run, float steerInput)
        {
            TestDriveTyreModel tm = car.Tyres;
            Rigidbody body = car.Body;
            Vector3 com = body.worldCenterOfMass, up = car.transform.up;
            float tyreMoment = 0f, front = 0f, rear = 0f;
            var text = new StringBuilder();
            for (int i = 0; i < tm.Wheels.Length; i++)
            {
                TestDriveTyreModel.Wheel w = tm.Wheels[i];
                Vector3 force = w.Forward * w.LongForce + w.Side * w.LatForce;
                float m = Vector3.Dot(Vector3.Cross(w.Point - com, force), up);
                tyreMoment += m;
                if (car.Wheels[i].front) front += Vector3.Dot(force, car.transform.right);
                else rear += Vector3.Dot(force, car.transform.right);
                text.Append(i == 0 ? "" : "; ").Append(car.Wheels[i].front ? "F" : "R").Append(car.Wheels[i].left ? "L" : "R")
                    .Append(" load ").Append(F(w.Load)).Append(" lat ").Append(F(w.LatForce)).Append(" long ").Append(F(w.LongForce))
                    .Append(" angle ").Append(F1(w.SlipAngle)).Append(" ratio ").Append(F2(w.SlipRatio)).Append(" s ").Append(F2(w.CombinedSlip))
                    .Append(" drive ").Append(F(w.DriveTorque));
            }
            float yawAid = TestDriveHandlingAssist.YawAid(tm.Assist, tm.PlanarSpeed, tm.YawRate, tm.DriftAngle, car.DriverSteerAngle, 0.3f,
                car.WheelBase, tm.Profile.Mu, out float keep);
            float inertia = body.inertiaTensor.y;
            WriteLine("DIAG " + carKey + " " + run + ": input " + F2(steerInput) + ", road wheels " + F1(car.SteerAngle) + " deg (driver " +
                      F1(car.DriverSteerAngle) + "), " + F1(car.SpeedKmh) + " km/h, yaw " + F1(car.YawRateDeg) + " deg/s, drift " + F1(car.DriftAngle) +
                      ", rear slip " + F1(tm.RearSlipAngle) + " deg; lateral force front " + F(front) + " N rear " + F(rear) + " N; yaw moment tyres " +
                      F(tyreMoment) + " N m, aid " + F(yawAid * inertia) + " N m (throttle kept " + F2(keep) + "), yaw inertia " + F(inertia) +
                      " kg m2, com z " + F2(body.centerOfMass.z) + "; " + text);
        }

        private IEnumerator DamageRun()
        {
            int frontLeft = -1;
            for (int i = 0; i < car.Wheels.Count; i++) if (car.Wheels[i].front && car.Wheels[i].left) frontLeft = i;
            if (frontLeft < 0)
            {
                Fail(carKey + " damage: no front-left wheel");
                yield break;
            }
            float healthy = 0f, damaged = 0f, repaired = 0f;
            for (int pass = 0; pass < 3; pass++)
            {
                if (pass == 1) car.DamageWheel(frontLeft, 8f, 1f);
                if (pass == 2) car.Repair();
                BeginRun();
                yield return Place(50f, TestDriveHandlingAssist.Mode.Comfort);
                yield return Drive(0.6f, t => Cruise(50f, 0f), null);
                int from = samples.Count;
                yield return Drive(2.5f, t => Cruise(50f, 0f), null);
                Stats(from, out float _, out float _, out float turned, out float _);
                if (pass == 0) healthy = turned; else if (pass == 1) damaged = turned; else repaired = turned;
            }
            TestDriveVehicle.WheelState w = car.Wheels[frontLeft];
            WriteLine("RUN " + carKey + " damage: heading change over 2.5 s at 50 km/h hands off: healthy " + F2(healthy) + " deg, front-left wheel damaged " +
                      F2(damaged) + " deg (toe " + F1(w.toe) + "), repaired " + F2(repaired) + " deg; power factor " + F2(car.PowerFactor));
            Check(damaged < healthy - 1.5f, carKey + " damage: the damaged front-left wheel pulls the car left (" + F2(damaged) + " vs " + F2(healthy) + " deg)");
            Check(Mathf.Abs(repaired - healthy) < 1f && w.toe == 0f && !car.Damaged, carKey + " damage: Repair makes it run straight again (" + F2(repaired) + " deg)");
        }

        private long RecorderBytes() => gcRecorder.Valid ? gcRecorder.CurrentValue : 0;

        private static long Median(List<long> values)
        {
            if (values.Count == 0) return -1;
            var copy = new List<long>(values);
            copy.Sort();
            return copy[copy.Count / 2];
        }

        private static long Mode(List<long> values)
        {
            var counts = new Dictionary<long, int>();
            long mode = -1;
            int best = 0;
            foreach (long v in values)
            {
                counts.TryGetValue(v, out int c);
                counts[v] = ++c;
                if (c > best || (c == best && v < mode)) { best = c; mode = v; }
            }
            return mode;
        }

        private static long Max(List<long> values)
        {
            long m = -1;
            foreach (long v in values) m = Math.Max(m, v);
            return m;
        }

        // ---------------------------------------------------------------- pad, street, light, shots

        private void BuildPad()
        {
            Shader lit = Shader.Find("Universal Render Pipeline/Lit");
            pad = GameObject.CreatePrimitive(PrimitiveType.Cube);
            pad.name = "Handling Test Asphalt";
            pad.transform.position = PadCentre - Vector3.up * 0.5f;
            pad.transform.localScale = new Vector3(PadSize, 1f, PadSize);
            padMaterial = new Material(lit) { name = "Handling Test Asphalt" };
            padMaterial.SetColor("_BaseColor", new Color(0.33f, 0.33f, 0.34f));
            padMaterial.SetFloat("_Smoothness", 0.15f);
            pad.GetComponent<Renderer>().sharedMaterial = padMaterial;
            lineMaterial = new Material(lit) { name = "Handling Test Lines" };
            lineMaterial.SetColor("_BaseColor", new Color(0.85f, 0.85f, 0.8f));
            // Painted lines every 10 m for scale.
            for (int i = -6; i <= 6; i++)
            {
                for (int axis = 0; axis < 2; axis++)
                {
                    GameObject line = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    Object.Destroy(line.GetComponent<Collider>());
                    line.name = "Handling Test Line";
                    line.transform.SetParent(pad.transform, true);
                    Vector3 centre = PadCentre + new Vector3(0f, 0.002f, -120f);
                    line.transform.position = axis == 0 ? centre + new Vector3(i * 10f, 0f, 0f) : centre + new Vector3(0f, 0f, i * 10f);
                    line.transform.rotation = Quaternion.identity;
                    line.transform.localScale = Vector3.one;
                    line.transform.SetParent(null, true);
                    line.transform.localScale = axis == 0 ? new Vector3(0.1f, 0.002f, 120f) : new Vector3(120f, 0.002f, 0.1f);
                    line.transform.SetParent(pad.transform, true);
                    line.GetComponent<Renderer>().sharedMaterial = lineMaterial;
                }
            }
            Physics.SyncTransforms();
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

        private void Determinism()
        {
            foreach (ExteriorPedestrianAgent agent in Object.FindObjectsByType<ExteriorPedestrianAgent>(FindObjectsSortMode.None)) Hide(agent.gameObject);
            foreach (ExteriorCyclistAgent agent in Object.FindObjectsByType<ExteriorCyclistAgent>(FindObjectsSortMode.None)) Hide(agent.gameObject);
            // People and birds, and the far skyline (its towers stand round the test pad out of town).
            foreach (string name in new[] { "Street Life", "Shoppers", "Birds", "Skyline and Backdrop" }) Hide(GameObject.Find(name));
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
            world.enabled = false;
        }

        private IEnumerator TopShot(string file, int from)
        {
            Vector3 min = Vector3.positiveInfinity, max = Vector3.negativeInfinity;
            for (int i = Mathf.Max(0, from); i < samples.Count; i++)
            {
                min = Vector3.Min(min, samples[i].position);
                max = Vector3.Max(max, samples[i].position);
            }
            min = Vector3.Min(min, car.transform.position);
            max = Vector3.Max(max, car.transform.position);
            Vector3 centre = (min + max) * 0.5f;
            // Vertical field of view 50 deg at 16:9: the view covers 1.658 h across and 0.933 h deep from a height h.
            float height = Mathf.Max((max.x - min.x + 10f) / 1.658f, (max.z - min.z + 10f) / 0.933f, 18f);
            Vector3 position = centre + new Vector3(0f, height, -height * 0.08f);
            yield return Shoot(file, position, centre, 50f);
        }

        private IEnumerator ChaseShot(string file)
        {
            Transform c = car.transform;
            Vector3 v = car.Body.linearVelocity;
            v.y = 0f;
            Vector3 back = v.sqrMagnitude > 1f ? -v.normalized : -c.forward;
            Vector3 side = Vector3.Cross(Vector3.up, back);
            Vector3 position = c.position + back * 9f + Vector3.up * 3.4f + side * 3f;
            yield return Shoot(file, position, c.position + Vector3.up * 0.6f, 55f);
        }

        private IEnumerator Shoot(string file, Vector3 position, Vector3 lookAt, float fov)
        {
            bool fxWasEnabled = speedFx != null && speedFx.enabled;
            if (fxWasEnabled) speedFx.enabled = false;
            Transform t = view.transform;
            Transform parent = t.parent;
            Vector3 localPosition = t.localPosition;
            Quaternion localRotation = t.localRotation;
            float savedFov = view.fieldOfView;
            t.SetParent(null, true);
            t.SetPositionAndRotation(position, Quaternion.LookRotation(lookAt - position, Vector3.up));
            view.fieldOfView = fov;
            RenderTexture previous = view.targetTexture;
            view.targetTexture = target;
            view.aspect = (float)ShotWidth / ShotHeight;
            try { view.Render(); }
            finally
            {
                view.targetTexture = previous;
                view.ResetAspect();
                t.SetParent(parent, false);
                t.localPosition = localPosition;
                t.localRotation = localRotation;
                view.fieldOfView = savedFov;
                if (fxWasEnabled) speedFx.enabled = true;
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
            WriteLine("SHOT " + file);
            yield return null;
        }
    }
}
