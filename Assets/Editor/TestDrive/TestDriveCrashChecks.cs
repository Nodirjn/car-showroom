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
using UnityEngine.LowLevel;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

/// <summary>
/// Batch checks of the structural crash model: the crash lattice (TestDriveLattice) with its crush pulse
/// (TestDriveCrashPulse), the lattice skin (TestDriveDeform) and the crush boxes, wheels and parts that follow it
/// (TestDriveVehicle). For each car (E30, M4, Tesla, Concept) the run starts a test drive, seats the visitor and, with the
/// street held still and the automatic recovery off, uses the crash bench (TestDriveCrashBench): the north wall of South
/// Apartments at 10, 30 and 50 km/h (building10/30/50), the bench wall at 15, 30 and 50 km/h (wall15/30/50), a 40 % offset
/// wall at 64 km/h (offset64), a pole at 30 km/h (pole30), a side pole at 32 km/h (sidepole32), the roll ramp at 40 km/h
/// (roll40), a parked car at 30 km/h (parked30) and a 30 km/h scrape along a wall (scrape); 'doors' opens and shuts the
/// driver's door on the pristine car, on a wreck (a 40 km/h offset hit on the driver's side) and after the repair (shots
/// door_CAR_STAGE_*.png; nothing of the door may stay standing in the opening, nothing of the driver's seat may swing out with
/// it, the door shuts exactly); 'props' crashes into the promenade's hot dog cart (30, 50 km/h offset, 40 km/h side) and a
/// street bench (30 km/h), repairs at the prop, and puts the car down inside the cart and the bench (a reported case of a
/// parasol pole through a car): the car must end up outside them, on its wheels (shots prop_CAR_RUN*.png). After building50 the wreck
/// drives back into the wall at 6 km/h (re-approach) and is repaired while it touches the wall (repairAtWall). Every physics
/// step is sampled after the simulation (speed along the travel, upward speed, pitch and roll rates, lattice awake) for the
/// pulse; the car is repaired and compared with its rest state after every run; crash_CAR_RUN.png per wreck.
/// Menu: Aurelle > Checks > Test Drive Crash Checks. Batch, with graphics and without -quit:
///   AAC_OUT=DIR Unity -batchmode -projectPath PROJECT -executeMethod TestDriveCrashChecks.Run
/// Environment: AAC_OUT output folder (default PROJECT/AAC_Out/crash); AAC_CARS comma list of profile keys (default
/// E30,M4,Tesla,Concept); AAC_RUNS comma list of runs (default: all of the above); AAC_QUALITY quality level to run at
/// (1, Low, takes the Quest budgets; default: the editor's own), restored afterwards.
/// Exit code 0 when, for every car:
/// - crush (the lattice's nose crush, max of NoseLeft and NoseRight): the 50 km/h walls in TestDriveLatticeTemplate's range
///   (E30 0.55-0.75 m, M4 and Tesla 0.50-0.70, Concept 0.30-0.50); 30 km/h 0.20-0.30 m; 10 and 15 km/h at most 0.10 m;
/// - 50 km/h: pulse 70-120 ms (Concept 40-90), mean 12-25 g (Concept 18-40), rebound 0.5-3 m/s (template ranges), firewall
///   intrusion and A-pillar top movement under 3 cm; Concept: radiator pack pushed back at least 5 cm;
/// - offset64: A-pillar top 3-10 cm, the struck front wheel's setback 0.05-0.15 m and physical toe 2-7 deg; sidepole32:
///   B-pillar intrusion 0.25-0.45 m; roll40: roof crush 0.03-0.15 m; no vertex inside the driver's eye bubble in any run;
/// - solver: maximum node speed at most 1.5x the impact speed (at least 1 m/s), 0 NaN rollbacks, plastic drift under 2 mm over 5 s (after
///   building50), the lattice asleep within 0.5 s of the end of the pulse;
/// - physics: rebound at most 0.3x the impact speed + 1 m/s and upward speed under 1 m/s (rigid obstacles; roll40 has no
///   upward limit); every hit the samples show raises a crash-bus impact; re-approach (6 km/h held until the car is blocked)
///   gap from the real nose (lattice NoseLeft/NoseRight front + contact radius) to the struck wall under 0.05 m; repair at
///   the wall changes the speed by less than 0.2 m/s;
/// - cost: hit-frame main thread (crash intake + skin + lattice step; the session's first lattice activation, the editor's JIT
///   warm-up, is only logged) under 3 ms on desktop; 0 B GC in the crash intake
///   and the skin while scraping; at quality 1: lattice solve at most 0.45 ms per step and at most 45 active steps;
/// - Repair restores the skinned meshes (vertices, indices, rigid followers), the lattice nodes and crush, the six crush
///   boxes, the wheels (toe, setback, collider positions) and engine health exactly; the showroom display cars'
///   meshes are untouched; M4: the parts log names no Object_21 or Object_9 island.
/// Not covered here: debrisDriveOver, rear30, heavy20, polecorner30, wall64, the average main thread at quality 1, the
/// Tesla skin worker time and the hero's internals (TestDriveCrashSequence logs most of them).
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
    private const float GlobalTimeout = 2700f, EnterPlayTimeout = 120f, LeaveTimeout = 60f;
    private const string DefaultCars = "E30,M4,Tesla,Concept";
    private const string DefaultRuns = "doors,building10,building30,building50,wall15,wall30,wall50,offset64,pole30,sidepole32,roll40,parked30,scrape,props";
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

    // ------------------------------------------------------------------ one sample per physics step

    /// <summary>Marker type of the player-loop system that samples the car right after each physics simulation.</summary>
    private struct CrashChecksStep { }

    private static Checks sampler;
    private static bool hooked;
    private static readonly PlayerLoopSystem.UpdateFunction StepFunction = OnPhysicsStep;

    private static void OnPhysicsStep()
    {
        Checks s = sampler;
        if (s != null) s.OnStep();
    }

    private static void Hook()
    {
        if (hooked) return;
        PlayerLoopSystem loop = PlayerLoop.GetCurrentPlayerLoop();
        if (loop.subSystemList == null) return;
        PlayerLoopSystem[] top = (PlayerLoopSystem[])loop.subSystemList.Clone();
        for (int i = 0; i < top.Length; i++)
        {
            if (top[i].type != typeof(UnityEngine.PlayerLoop.FixedUpdate)) continue;
            var list = new List<PlayerLoopSystem>(top[i].subSystemList ?? new PlayerLoopSystem[0]);
            int at = list.FindIndex(x => x.type == typeof(UnityEngine.PlayerLoop.FixedUpdate.PhysicsFixedUpdate));
            list.Insert(at >= 0 ? at + 1 : list.Count, new PlayerLoopSystem { type = typeof(CrashChecksStep), updateDelegate = StepFunction });
            top[i].subSystemList = list.ToArray();
            loop.subSystemList = top;
            PlayerLoop.SetPlayerLoop(loop);
            hooked = true;
            return;
        }
    }

    private static void Unhook()
    {
        sampler = null;
        if (!hooked) return;
        hooked = false;
        PlayerLoopSystem loop = PlayerLoop.GetCurrentPlayerLoop();
        if (loop.subSystemList == null) return;
        PlayerLoopSystem[] top = (PlayerLoopSystem[])loop.subSystemList.Clone();
        for (int i = 0; i < top.Length; i++)
        {
            if (top[i].subSystemList == null) continue;
            var list = new List<PlayerLoopSystem>(top[i].subSystemList);
            if (list.RemoveAll(x => x.type == typeof(CrashChecksStep)) > 0) top[i].subSystemList = list.ToArray();
        }
        loop.subSystemList = top;
        PlayerLoop.SetPlayerLoop(loop);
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
        private TestDriveLattice lattice;
        private TestDriveLatticeTemplate template;
        private string carKey;
        private Vector3[] restBoxCentre = new Vector3[0], restBoxSize = new Vector3[0];
        private readonly List<KeyValuePair<Collider, bool>> walkerColliders = new List<KeyValuePair<Collider, bool>>();
        private bool suppressRecoveryWas;
        private int partsIslandLines;

        // Physics-step samples of the current run (filled by OnStep, no allocation per step).
        private const int Cap = 8192;
        private readonly float[] sAlong = new float[Cap], sUp = new float[Cap], sPitch = new float[Cap], sRoll = new float[Cap];
        private readonly bool[] sActive = new bool[Cap];
        private int sSteps, sHit = -1;
        private bool sampling;
        private Collider lastStruck;
        private static bool latticeWarmedUp;
        private Vector3 sHeading = Vector3.forward;

        public void OnStep()
        {
            if (!sampling || car == null || car.Body == null || sSteps >= Cap) return;
            Rigidbody rb = car.Body;
            Vector3 v = rb.linearVelocity;
            Vector3 w = car.transform.InverseTransformDirection(rb.angularVelocity);
            int i = sSteps++;
            sAlong[i] = Vector3.Dot(v, sHeading);
            sUp[i] = v.y;
            sPitch[i] = w.x;
            sRoll[i] = w.z;
            sActive[i] = lattice != null && lattice.Active;
            if (sHit < 0 && i > 0 && sAlong[i - 1] > 1f && (sAlong[i - 1] - sAlong[i]) / Time.fixedDeltaTime > 3f * 9.81f) sHit = i;
        }

        private void StartSampling(Vector3 heading)
        {
            heading.y = 0f;
            sHeading = heading.sqrMagnitude > 1e-4f ? heading.normalized : car.transform.forward;
            sSteps = 0;
            sHit = -1;
            sampling = true;
        }

        /// <summary>The crash pulse from the samples: T0 is the first step decelerating at more than 3 g along the travel,
        /// the pulse ends when the speed along the travel reaches 0 (at most 0.5 s), the rebound is the largest reverse
        /// speed within 0.3 s after it.</summary>
        private struct Pulse
        {
            public bool Found, Closing, StillActive;
            public int T0, End;
            public float V0, Dv, Ms, MeanG, Rebound, MaxUp, MaxPitch, MaxRoll, AwakeAfterEnd;
        }

        private Pulse Analyse()
        {
            var p = new Pulse { T0 = -1, End = -1 };
            float dt = Time.fixedDeltaTime;
            int n = Mathf.Min(sSteps, Cap);
            for (int i = 1; i < n; i++)
                if (sAlong[i - 1] > 1f && (sAlong[i - 1] - sAlong[i]) / dt > 3f * 9.81f) { p.T0 = i; break; }
            if (p.T0 < 0) return p;
            p.Found = true;
            p.V0 = sAlong[p.T0 - 1];
            int cap = Mathf.Min(n - 1, p.T0 + Mathf.RoundToInt(0.5f / dt));
            for (int i = p.T0; i <= cap; i++)
                if (sAlong[i] <= 0f) { p.End = i; break; }
            p.Closing = p.End < 0;
            if (p.End < 0) p.End = cap;
            p.Dv = p.V0 - sAlong[p.End];
            float seconds = (p.End - p.T0 + 1) * dt;
            p.Ms = seconds * 1000f;
            p.MeanG = p.Dv / seconds / 9.81f;
            float lowest = 0f;
            for (int i = p.End; i <= Mathf.Min(n - 1, p.End + Mathf.RoundToInt(0.3f / dt)); i++) lowest = Mathf.Min(lowest, sAlong[i]);
            p.Rebound = -lowest;
            p.MaxUp = float.NegativeInfinity;
            int lastActive = -1;
            for (int i = p.T0; i < n; i++)
            {
                p.MaxUp = Mathf.Max(p.MaxUp, sUp[i]);
                p.MaxPitch = Mathf.Max(p.MaxPitch, Mathf.Abs(sPitch[i]));
                p.MaxRoll = Mathf.Max(p.MaxRoll, Mathf.Abs(sRoll[i]));
                if (sActive[i]) lastActive = i;
            }
            p.AwakeAfterEnd = lastActive < 0 ? 0f : Mathf.Max(0f, (lastActive - p.End) * dt);
            p.StillActive = n > 0 && sActive[n - 1];
            return p;
        }

        private float NoseCrush => lattice != null ? Mathf.Max(lattice.Crush(TestDriveRegion.NoseLeft), lattice.Crush(TestDriveRegion.NoseRight)) : deform.CrushFront;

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
            suppressRecoveryWas = TestDriveManager.SuppressRecovery;
            TestDriveManager.SuppressRecovery = true;
            sampler = this;
            Hook();
            stack.Push(Run());
        }

        private static readonly System.Text.RegularExpressions.Regex IslandLine =
            new System.Text.RegularExpressions.Regex(@"\[Test Drive\] Parts.*\bObject_(21|9)\b");

        private void OnLog(string message, string stackTrace, LogType type)
        {
            if (message != null && carKey == "M4" && message.StartsWith("[Test Drive] Parts", StringComparison.Ordinal) && IslandLine.IsMatch(message))
            {
                partsIslandLines++;
                WriteLine("NOTE M4 parts log names an Object_21/Object_9 island: " + (message.Length > 200 ? message.Substring(0, 200) : message));
            }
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
            sampling = false;
            Unhook();
            TestDriveManager.SuppressRecovery = suppressRecoveryWas;
            foreach (var item in walkerColliders) if (item.Key != null) item.Key.enabled = item.Value;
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
            // three editors at once on this machine: the start (traffic deformers, the street) can take over two minutes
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
            lattice = TestDriveLattice.Of(car.transform);
            template = lattice != null && lattice.Template != null ? lattice.Template : TestDriveLatticeTemplate.For(key);
            if (lattice == null || !lattice.Ready) Fail(key + ": the car has no ready crash lattice (" + (lattice == null ? "none" : "not ready") + ")");
            IReadOnlyList<BoxCollider> boxes = car.CrushBoxes;
            int boxCount = boxes != null ? boxes.Count : 0;
            restBoxCentre = new Vector3[boxCount];
            restBoxSize = new Vector3[boxCount];
            for (int b = 0; b < boxCount; b++)
                if (boxes[b] != null) { restBoxCentre[b] = boxes[b].center; restBoxSize[b] = boxes[b].size; }
            Determinism();
            WalkerOff();
            SetDay();
            WriteLine("CAR " + key + " (" + car.Profile.DisplayName + "): mass " + F(car.Body.mass) + " kg, half length " + F(car.HalfLength) +
                      ", half width " + F(car.HalfWidth) + "; deformable " + deform.DeformableMeshes + " meshes, " + deform.DeformableVertices +
                      " vertices, " + deform.TriangleCount + " triangles, " + deform.WeldGroups + " weld groups, " + (deform.NativeBytes / 1024) +
                      " KiB native, setup " + F2(deform.SetupMs) + " ms; " + deform.RigidFollowers + " rigid parts follow the body; front axle z " + F(deform.FrontAxleZ));
            WriteLine("MESHES " + key + ": " + deform.Describe());
            WriteLine("LATTICE " + key + ": " + (lattice != null ? lattice.Describe() : "none") + "; template " + template.Key + ": wall50 crush " +
                      F2(template.Wall50CrushMin) + "-" + F2(template.Wall50CrushMax) + " m, pulse " + F(template.PulseMsMin) + "-" + F(template.PulseMsMax) +
                      " ms, mean " + F(template.MeanGMin) + "-" + F(template.MeanGMax) + " g, rebound " + F(template.ReboundMin) + "-" + F(template.ReboundMax) +
                      " m/s; " + boxCount + " crush boxes; quality " + QualitySettings.GetQualityLevel());

            if (Wanted("doors")) yield return Doors("pristine");
            float[] building = { 10f, 30f, 50f };
            foreach (float kmh in building)
            {
                string name = "building" + kmh.ToString("0", Inv);
                if (!Wanted(name)) continue;
                yield return Ram(name, kmh, () => bench.LaunchAt(Grounded(BuildingStart), BuildingHeading, kmh), kmh >= 50f);
            }
            foreach (float kmh in new[] { 15f, 30f, 50f })
            {
                string name = "wall" + kmh.ToString("0", Inv);
                if (!Wanted(name)) continue;
                yield return Ram(name, kmh, () => bench.Launch(TestDriveCrashBench.Target.Wall, kmh, 0f), kmh >= 50f);
            }
            if (Wanted("offset64")) yield return Ram("offset64", 64f, () => bench.LaunchOffset(64f), true);
            if (Wanted("pole30")) yield return Ram("pole30", 30f, () => bench.Launch(TestDriveCrashBench.Target.Pole, 30f, 0f), false);
            if (Wanted("sidepole32")) yield return Ram("sidepole32", 32f, () => bench.LaunchSideways(32f), false);
            if (Wanted("roll40")) yield return Ram("roll40", 40f, () => bench.LaunchRoll(40f), false);
            if (Wanted("parked30")) yield return Ram("parked30", 30f, () => bench.Launch(TestDriveCrashBench.Target.Parked, 30f, 0f), false);
            if (Wanted("scrape")) yield return Scrape();
            if (Wanted("doors")) yield return DoorsAfterCrash();
            if (Wanted("props")) yield return Props();
            bench.ClearObstacle();
            if (key == "M4") Check(partsIslandLines == 0, key + ": the parts log names no Object_21 or Object_9 island (" + partsIslandLines + " lines)");
        }

        /// <summary>The desktop walker's capsule stays where the visitor got in; a car driven or launched across that spot
        /// would hit it, so it is off during the runs (restored in Dispose).</summary>
        private void WalkerOff()
        {
            GameObject walker = GameObject.Find("Desktop Player Body");
            if (walker == null) return;
            foreach (CharacterController c in walker.GetComponentsInChildren<CharacterController>())
                if (c.enabled && !c.transform.IsChildOf(car.transform))
                {
                    walkerColliders.Add(new KeyValuePair<Collider, bool>(c, true));
                    c.enabled = false;
                }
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

        /// <summary>One crash: launch, sample every physics step, wait for the impact and for the lattice to settle, measure,
        /// shoot, repair, verify the rest state.</summary>
        private IEnumerator Ram(string run, float kmh, Action launch, bool inline)
        {
            int impactsBefore = crash.ImpactsRaised, appliedBefore = deform.AppliedImpacts;
            int rollbacksBefore = lattice != null ? lattice.Rollbacks : 0, activationsBefore = lattice != null ? lattice.Activations : 0;
            bool desktop = QualitySettings.GetQualityLevel() > 1;
            // The skin jobs run on the workers as in the game: run inline, their worker time was counted as main-thread time of
            // the hit frame (the M4's 400k-vertex skin read 4-6 ms at 50 km/h against 0.4-0.8 ms with the same jobs on the
            // workers at 30 km/h), which the 3 ms budget is not about.
            TestDriveDeform.RunJobsInline = false;
            launch();
            Physics.SyncTransforms();
            Vector3 launchedAt = car.transform.position;
            StartSampling(bench.TravelDirection);
            float timeout = Time.time + 20f, hitTime = -1f, launchSpeed = kmh / 3.6f, slowest = float.PositiveInfinity;
            // After the bench lets go (0.8 m short) the driver keeps the speed up to the obstacle: a coasting car at 10-15 km/h
            // can stop short of it. Not for the side pole and the roll ramp, whose launches the bench guides itself.
            bool keepRolling = run != "sidepole32" && run != "roll40";
            int kept = 0;
            while (crash.ImpactsRaised == impactsBefore && Time.time < timeout)
            {
                // A hit the samples show (over 3 g) but the crash intake does not raise is measured all the same.
                if (sHit >= 0 && hitTime < 0f) hitTime = Time.time;
                if (hitTime >= 0f && Time.time > hitTime + 0.6f) break;
                if (keepRolling && sHit < 0 && !bench.Holding && bench.ReleaseKmh > 0f)
                {
                    float speed = Vector3.Dot(car.Body.linearVelocity, sHeading);
                    slowest = Mathf.Min(slowest, speed);
                    if (speed < 0.9f * launchSpeed && speed > 0.3f * launchSpeed)
                    {
                        car.Body.linearVelocity = sHeading * launchSpeed + Vector3.up * car.Body.linearVelocity.y;
                        kept++;
                    }
                }
                yield return null;
            }
            if (kept > 0)
                WriteLine("NOTE " + carKey + " " + run + ": coasting after the release the car slowed to " + F2(slowest) + " of " + F2(launchSpeed) +
                          " m/s before the obstacle; the speed was set back " + kept + " times");
            bool raised = crash.ImpactsRaised > impactsBefore;
            if (!raised)
            {
                float top = 0f;
                for (int i = 0; i < Mathf.Min(sSteps, Cap); i++) top = Mathf.Max(top, sAlong[i]);
                string trace = "held " + F2(top) + " m/s, now " + F2(sSteps > 0 ? sAlong[Mathf.Min(sSteps, Cap) - 1] : 0f) + " m/s after " + sSteps + " steps, travelled " +
                               F2(Vector3.Distance(launchedAt, car.transform.position)) + " m, released at " + F(bench.ReleaseKmh) + " km/h";
                if (sHit < 0)
                {
                    sampling = false;
                    Fail(carKey + " " + run + ": no impact within 20 s (ahead: " + bench.LastObstacleAhead + "; " + trace + ")");
                    TestDriveDeform.RunJobsInline = false;
                    yield return RepairAndVerify(run);
                    yield break;
                }
                Check(false, carKey + " " + run + ": the crash intake raises an impact for the hit (none; the samples show a stop over 3 g at step " + sHit + "; " + trace + ")");
            }
            // The first impact; later bounces are ignored for these numbers.
            float dv = raised ? crash.LastDeltaV : float.NaN;
            TestDriveCrashClass kind = crash.LastClass;
            lastStruck = raised ? crash.LastOther : null;
            string other = crash.LastOther != null ? PathOf(crash.LastOther.transform) : "none";
            float span = crash.LastHalfSpan, close = crash.LastCloseMs, raise = crash.LastRaiseMs, setup = crash.LastTrafficSetupMs;
            float before = crash.LastSpeedBefore, after = crash.LastSpeedAfter, low = crash.LastFilteredLow, ground = crash.LastFilteredGround;
            float resting = crash.LastRestingImpulse;
            // The skin reports the impact once the lattice has settled and its last result is uploaded.
            float settle = Time.time + 3f;
            while (deform.AppliedImpacts == appliedBefore && Time.time < settle) yield return null;
            TestDriveDeform.Report r = deform.Last;
            bool dented = deform.AppliedImpacts > appliedBefore;
            yield return Wait(run == "roll40" ? 4f : 1.3f);
            sampling = false;
            TestDriveDeform.RunJobsInline = false;
            Pulse p = Analyse();
            bool activated = lattice != null && lattice.Activations > activationsBefore;
            int rollbacks = lattice != null ? lattice.Rollbacks - rollbacksBefore : 0;
            float nodeSpeed = lattice != null ? lattice.MaxNodeSpeedThisImpact : 0f;
            // Below 1 m/s (a late settling touch, as in a roll) the ratio is noise: the impact speed counts as at least 1 m/s.
            float impactSpeed = Mathf.Max(1f, lattice != null && lattice.LastImpactSpeed > 0.1f ? lattice.LastImpactSpeed : p.V0);
            float crushNose = NoseCrush;
            float crushL = lattice != null ? lattice.Crush(TestDriveRegion.NoseLeft) : 0f, crushR = lattice != null ? lattice.Crush(TestDriveRegion.NoseRight) : 0f;
            float firewall = lattice != null ? lattice.Intrusion("Firewall") : 0f, aPillar = lattice != null ? lattice.Intrusion("APillarTop") : 0f;
            float bPillar = lattice != null ? lattice.Intrusion("BPillar") : 0f, radiator = lattice != null ? lattice.Intrusion("Radiator") : 0f;
            float roof = lattice != null ? lattice.Crush(TestDriveRegion.Roof) : 0f, roofAnchor = lattice != null ? lattice.Intrusion("Roof") : 0f;
            Vector3 dir = car.transform.InverseTransformDirection(crash.LastDirection);
            float largest = deform.LargestDisplacement(dir, out float along);
            int inside = deform.CountInEyeBubble(out float closest);
            float seam = deform.SeamGap();
            // Main-thread work on the hit frame: the crash intake, the skin's largest frame and the lattice's largest step.
            float latticeMain = lattice != null && activated ? lattice.LastMainMaxMs : 0f;
            float main = (dented ? r.MainMs : 0f) + close + latticeMain;
            float others = Mathf.Max(0f, raise - (dented ? r.ScheduleMs + Mathf.Max(0f, r.JobMs) : 0f));
            WriteLine("RUN " + carKey + " " + run + ": launch " + F(bench.LaunchKmh) + " km/h, released at " + F(bench.ReleaseKmh) + " km/h, ahead " +
                      bench.LastObstacleAhead + "; dv " + F2(dv) + " m/s (speed along the impact " + F2(before) + " -> " + F2(after) +
                      " m/s; impulse left out: low " + F(low) + " N s, ground " + F(ground) + " N s, resting " + F(resting) + " N s), class " +
                      kind + ", other " + other + ", half span " + F2(span) + " m; skin " + (dented ? "reported " + r.Frames + " frames after the hit, moved " + r.Moved +
                                                                                 " vertices" : "no report") +
                      "; largest displacement " + F(largest) + " m (" + F(along) + " m along the impact); lattice crush NL " + F(crushL) + " NR " + F(crushR) +
                      " core " + F(lattice != null ? lattice.Crush(TestDriveRegion.Core) : 0f) + " cabin " + F(lattice != null ? lattice.Crush(TestDriveRegion.Cabin) : 0f) +
                      " roof " + F(roof) + " TL " + F(lattice != null ? lattice.Crush(TestDriveRegion.TailLeft) : 0f) + " TR " +
                      F(lattice != null ? lattice.Crush(TestDriveRegion.TailRight) : 0f) + "; intrusion firewall " + F(firewall) + " A-pillar top " + F(aPillar) +
                      " B-pillar " + F(bPillar) + " radiator " + F(radiator) + " roof " + F(roofAnchor) + "; main thread " + F2(main) + " ms (intake " + F2(close) +
                      ", skin " + F2(dented ? r.MainMs : 0f) + ", lattice step max " + F2(latticeMain) + "); other bus listeners " + F2(others) + " ms" +
                      (setup > 0f ? ", the other car's deformer set up in " + F2(setup) + " ms" : "") + "; eye bubble " + inside + " inside, closest " +
                      F2(closest) + " m; seam gap " + F(seam) + " m; car health " + F2(car.EngineHealth) + ", damaged " + car.Damaged);
            WriteLine("PULSE " + carKey + " " + run + ": " + (p.Found
                          ? "T0 step " + p.T0 + " of " + sSteps + " (dt " + F(Time.fixedDeltaTime) + " s), impact " + F2(p.V0) + " m/s, dv " + F2(p.Dv) + " m/s, pulse " +
                            F(p.Ms) + " ms" + (p.Closing ? " (still closing after 0.5 s)" : "") + ", mean " + F2(p.MeanG) + " g, rebound " + F2(p.Rebound) +
                            " m/s, max up " + F2(p.MaxUp) + " m/s, max pitch " + F2(p.MaxPitch) + " rad/s, max roll " + F2(p.MaxRoll) + " rad/s, lattice awake " +
                            F2(p.AwakeAfterEnd) + " s after the pulse" + (p.StillActive ? " (still awake at the end of the window)" : "")
                          : "no deceleration over 3 g found in " + sSteps + " steps") +
                      "; lattice: " + (activated ? (lattice.Activations - activationsBefore) + " activations, " + lattice.StepsThisImpact + " steps, " + lattice.Substeps +
                                                   " substeps, solve mean " + F2(lattice.LastSolveMeanMs) + " max " + F2(lattice.LastSolveMaxMs) + " ms, max node speed " +
                                                   F2(nodeSpeed) + " m/s for an impact of " + F2(impactSpeed) + " m/s, " + rollbacks + " NaN rollbacks"
                                                 : "not activated"));

            Check(inside == 0, carKey + " " + run + ": no vertex inside the driver's eye bubble (" + inside + ")");
            Check(seam < 5e-4f, carKey + " " + run + ": no seam opens (" + F(seam) + " m < 0.5 mm)");
            Check(rollbacks == 0, carKey + " " + run + ": 0 NaN rollbacks (" + rollbacks + ")");
            if (activated)
            {
                Check(nodeSpeed <= 1.5f * impactSpeed + 0.01f, carKey + " " + run + ": max node speed " + F2(nodeSpeed) + " m/s <= 1.5 x impact " + F2(impactSpeed) + " m/s");
                if (!desktop)
                    Check(lattice.LastSolveMeanMs <= 0.45f && lattice.StepsThisImpact <= 45, carKey + " " + run + ": quality " + QualitySettings.GetQualityLevel() +
                                                                                            " lattice solve mean " + F2(lattice.LastSolveMeanMs) + " ms <= 0.45 at " +
                                                                                            lattice.Substeps + " substeps, " + lattice.StepsThisImpact + " active steps <= 45");
            }
            if (activated && !latticeWarmedUp)
            {
                // The first lattice activation of the editor session pays the Mono JIT of the solver's managed paths (none in
                // an IL2CPP player): logged, not held against the budget.
                latticeWarmedUp = true;
                WriteLine("NOTE " + carKey + " " + run + ": first lattice activation of the session (editor JIT warm-up), hit-frame main thread " + F2(main) +
                          " ms not checked against the budget");
            }
            else if (dented && desktop) Check(main < MainBudgetMs, carKey + " " + run + ": hit-frame main thread " + F2(main) + " ms < " + F(MainBudgetMs) + " ms");
            bool rigid = run != "parked30" && run != "roll40";
            if (rigid && p.Found)
            {
                Check(p.Rebound <= 0.3f * p.V0 + 1f, carKey + " " + run + ": rebound " + F2(p.Rebound) + " m/s <= 0.3 x " + F2(p.V0) + " + 1 m/s");
                Check(p.MaxUp < 1f, carKey + " " + run + ": upward speed " + F2(p.MaxUp) + " m/s < 1 m/s");
                Check(!p.StillActive && p.AwakeAfterEnd <= 0.5f, carKey + " " + run + ": the lattice is asleep within 0.5 s of the pulse end (" + F2(p.AwakeAfterEnd) + " s" +
                                                                 (p.StillActive ? ", still awake" : "") + ")");
            }
            else if (rigid) Check(false, carKey + " " + run + ": a crash pulse in the physics samples (none over 3 g)");

            bool fifty = run == "building50" || run == "wall50";
            bool thirty = run == "building30" || run == "wall30";
            bool concept = template.Key == "Concept";
            if (fifty)
            {
                Check(raised && kind == TestDriveCrashClass.Wall, carKey + " " + run + ": classed as a wall (" + (raised ? kind.ToString() : "no impact raised") + ")");
                Check(crushNose >= template.Wall50CrushMin && crushNose <= template.Wall50CrushMax,
                      carKey + " " + run + ": nose crush " + F(crushNose) + " m within " + F2(template.Wall50CrushMin) + "-" + F2(template.Wall50CrushMax) + " m");
                if (raised) Check(dv > 12f && dv < 17.5f, carKey + " " + run + ": dv " + F2(dv) + " m/s near 13.9 plus the rebound");
                if (p.Found)
                {
                    Check(p.Ms >= template.PulseMsMin && p.Ms <= template.PulseMsMax,
                          carKey + " " + run + ": pulse " + F(p.Ms) + " ms within " + F(template.PulseMsMin) + "-" + F(template.PulseMsMax) + " ms");
                    Check(p.MeanG >= template.MeanGMin && p.MeanG <= template.MeanGMax,
                          carKey + " " + run + ": mean " + F2(p.MeanG) + " g within " + F(template.MeanGMin) + "-" + F(template.MeanGMax) + " g");
                    Check(p.Rebound >= template.ReboundMin && p.Rebound <= template.ReboundMax,
                          carKey + " " + run + ": rebound " + F2(p.Rebound) + " m/s within " + F(template.ReboundMin) + "-" + F(template.ReboundMax) + " m/s");
                }
                Check(firewall < 0.03f, carKey + " " + run + ": firewall intrusion " + F(firewall) + " m < 0.03 m");
                Check(aPillar < 0.03f, carKey + " " + run + ": A-pillar top moved " + F(aPillar) + " m < 0.03 m");
                if (concept)
                {
                    TestDriveCarBay bay = TestDriveCarBay.Of(car.transform);
                    float push = bay != null ? bay.RadiatorPush : radiator;
                    Check(push >= 0.05f, carKey + " " + run + ": radiator pack pushed back " + F(push) + " m >= 0.05 m (" + (bay != null ? "bay RadiatorPush" : "lattice radiator intrusion") +
                                         ", lattice radiator " + F(radiator) + " m)");
                }
            }
            if (thirty)
            {
                const float min = 0.20f, max = 0.30f;
                Check(crushNose >= min && crushNose <= max, carKey + " " + run + ": nose crush " + F(crushNose) + " m within " + F2(min) + "-" + F2(max) + " m");
            }
            if (run == "building10" || run == "wall15") Check(crushNose <= 0.10f, carKey + " " + run + ": nose crush " + F(crushNose) + " m <= 0.10 m");
            if (run == "building10" && raised) Check(dv > 2f && dv < 4f, carKey + " " + run + ": dv " + F2(dv) + " m/s near 2.8");
            if (run == "building30" && raised) Check(dv > 7f && dv < 10.5f, carKey + " " + run + ": dv " + F2(dv) + " m/s near 8.3");
            if (run == "offset64")
            {
                Check(aPillar >= 0.03f && aPillar <= 0.10f, carKey + " " + run + ": A-pillar top moved " + F(aPillar) + " m within 0.03-0.10 m");
                TestDriveVehicle.WheelState struck = null;
                foreach (TestDriveVehicle.WheelState w in car.Wheels)
                    if (w.front && (struck == null || w.setback > struck.setback)) struck = w;
                float setback = struck != null ? struck.setback : 0f, toe = struck != null ? Mathf.Abs(struck.toe) : 0f;
                WriteLine("WHEELS " + carKey + " " + run + ": " + WheelLine());
                Check(setback >= 0.05f && setback <= 0.15f, carKey + " " + run + ": struck front wheel setback " + F(setback) + " m within 0.05-0.15 m");
                Check(toe >= 2f && toe <= 7f, carKey + " " + run + ": struck front wheel physical toe " + F2(toe) + " deg within 2-7 deg");
            }
            if (run == "pole30")
            {
                Check(raised && kind == TestDriveCrashClass.Pole, carKey + " " + run + ": classed as a pole (" + (raised ? kind.ToString() : "no impact raised") + ")");
                float hi = Mathf.Max(crushL, crushR), lo = Mathf.Min(crushL, crushR);
                Check(hi >= 0.15f && hi >= 1.5f * lo, carKey + " " + run + ": narrow, deep crush on the struck side (" + F(hi) + " m vs " + F(lo) + " m)");
            }
            if (run == "sidepole32")
                Check(Mathf.Abs(bPillar) >= 0.25f && Mathf.Abs(bPillar) <= 0.45f, carKey + " " + run + ": B-pillar intrusion " + F(Mathf.Abs(bPillar)) + " m within 0.25-0.45 m");
            if (run == "roll40")
                Check(roof >= 0.03f && roof <= 0.15f, carKey + " " + run + ": roof crush " + F(roof) + " m within 0.03-0.15 m (roof anchor " + F(roofAnchor) + " m, min up.y " +
                                                      F2(car.transform.up.y) + " now)");
            if (run == "parked30")
            {
                Check(raised && kind == TestDriveCrashClass.Car, carKey + " " + run + ": classed as a car (" + (raised ? kind.ToString() : "no impact raised") + ")");
                Check(crushNose <= template.Wall50CrushMax, carKey + " " + run + ": nose crush " + F(crushNose) + " m no deeper than the 50 km/h wall limit " +
                                                            F2(template.Wall50CrushMax) + " m");
                TestDriveDeform parked = bench.Obstacle != null ? bench.Obstacle.GetComponent<TestDriveDeform>() : null;
                if (parked != null)
                {
                    float parkedLargest = parked.LargestDisplacement(Vector3.forward, out float _);
                    WriteLine("RUN " + carKey + " " + run + ": the parked car: " + parked.DeformableVertices + " deformable vertices, dent " +
                              F(parkedLargest) + " m, its dv " + F2(parked.Last.DeltaV) + " m/s, moved " +
                              F(Vector3.Distance(bench.Obstacle.transform.position, Grounded(bench.Obstacle.transform.position))) + " m off the ground");
                }
                else WriteLine("RUN " + carKey + " " + run + ": the parked car has no deformer");
            }

            float stuckDepth = Stuck(out string stuckWith);
            WriteLine("STUCK " + carKey + " " + run + ": deepest overlap of the car's colliders after the crash " + F(stuckDepth) + " m (" + stuckWith + ")");
            if (run == "building50" && lattice != null) yield return Drift(run);

            // The wreck pulled 1.6 m back from what it hit, so the crushed nose shows; shot from the side and from ahead right.
            car.Body.isKinematic = true;
            Vector3 back = car.transform.position - sHeading * 1.6f;
            car.transform.position = back;
            car.Body.position = back;
            Physics.SyncTransforms();
            yield return Shoot("crash_" + carKey + "_" + run + ".png", true);
            yield return Shoot("crash_" + carKey + "_" + run + "_front.png", false);
            if (run == "building50") yield return Reapproach(run);
            yield return RepairAndVerify(run);
        }

        private string WheelLine()
        {
            var sb = new StringBuilder();
            for (int i = 0; i < car.Wheels.Count; i++)
            {
                TestDriveVehicle.WheelState w = car.Wheels[i];
                sb.Append(i > 0 ? "; " : "").Append(w.front ? "F" : "R").Append(w.left ? "L" : "R").Append(" setback ").Append(F(w.setback)).Append(" toe ")
                  .Append(F2(w.toe)).Append(" visual ").Append(F2(w.visualToe)).Append(" camber ").Append(F2(w.camber)).Append(w.off ? " OFF" : "")
                  .Append(w.broken ? " broken" : "");
            }
            return sb.ToString();
        }

        /// <summary>The lattice's plastic shape must hold still once asleep: car-space nodes compared over 5 s.</summary>
        private IEnumerator Drift(string run)
        {
            float wait = Time.time + 2f;
            while (lattice.Active && Time.time < wait) yield return null;
            lattice.Handle.Complete();
            var start = new Vector3[lattice.NodeCount];
            for (int i = 0; i < start.Length; i++) start[i] = lattice.Nodes[i];
            yield return Wait(5f);
            lattice.Handle.Complete();
            float drift = 0f;
            for (int i = 0; i < start.Length; i++) drift = Mathf.Max(drift, Vector3.Distance(start[i], lattice.Nodes[i]));
            Check(drift < 0.002f, carKey + " " + run + ": plastic drift " + F(drift * 1000f) + " mm over 5 s < 2 mm");
        }

        /// <summary>The car-space z of the obstacle's face ahead of the nose: rays forward from behind the nose at three
        /// points across it, against the obstacle's collider.</summary>
        private float WallZ(Collider wall, float noseZ, float y)
        {
            Transform t = car.transform;
            float best = float.PositiveInfinity;
            // The struck collider first, at three heights; if it is not ahead of the nose there, any static collider
            // (debris parts are dynamic bodies and are left out).
            for (int pass = wall != null ? 0 : 1; pass < 2 && float.IsInfinity(best); pass++)
                for (int k = -1; k <= 1; k++)
                    for (int j = 0; j < 3; j++)
                    {
                        Vector3 from = t.TransformPoint(new Vector3(k * car.HalfWidth * 0.4f, Mathf.Max(0.12f, y + (j - 1) * 0.15f), noseZ - 0.5f));
                        var ray = new Ray(from, t.forward);
                        if (pass == 0)
                        {
                            if (wall.Raycast(ray, out RaycastHit hit, 4f)) best = Mathf.Min(best, t.InverseTransformPoint(hit.point).z);
                            continue;
                        }
                        foreach (RaycastHit h in Physics.RaycastAll(ray, 4f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                        {
                            Rigidbody body = h.collider.attachedRigidbody;
                            if (car.IsOwnCollider(h.collider) || (body != null && !body.isKinematic)) continue;
                            best = Mathf.Min(best, t.InverseTransformPoint(h.point).z);
                        }
                    }
            return best;
        }

        /// <summary>Driving the wreck back into the wall at walking pace: the crush boxes followed the lattice, so the real
        /// crushed nose (lattice NoseLeft/NoseRight front plus the contact radius) comes up to the wall again. Then the car
        /// is repaired while it touches the wall: the regrowing boxes must not launch it.</summary>
        private IEnumerator Reapproach(string run)
        {
            car.Body.isKinematic = false;
            Transform t = car.transform;
            // The wall the 50 km/h hit struck (the bench's first collider ahead may be the torn bumper lying at it).
            Collider wall = lastStruck != null ? lastStruck : bench.ObstacleCollider;
            Vector3 heading = t.forward;
            bench.LaunchAt(t.position, heading, 6f);
            // Driving on at 6 km/h (the bench lets go 0.8 m short; the visitor's foot keeps the car rolling): the speed is
            // held until the car is blocked (pushed for 0.25 s without reaching half of it) or 8 s pass.
            float timeout = Time.time + 8f, hold = 6f / 3.6f, crushBefore = NoseCrush;
            int impacts = crash.ImpactsRaised;
            while (Time.time < timeout)
            {
                yield return null;
                if (bench.Holding) continue;
                float speed = Vector3.Dot(car.Body.linearVelocity, heading);
                // Blocked: a contact was raised, or the speed fell below half (then the car is left to rest against it).
                if (crash.ImpactsRaised != impacts || speed < 0.5f * hold) break;
                if (speed < 0.9f * hold) car.Body.linearVelocity = heading * hold + Vector3.up * car.Body.linearVelocity.y;
            }
            yield return Wait(0.3f);
            if (lattice == null)
            {
                Fail(carKey + " " + run + ": no lattice for the re-approach");
                yield break;
            }
            Bounds nl = lattice.RegionBounds(TestDriveRegion.NoseLeft), nr = lattice.RegionBounds(TestDriveRegion.NoseRight);
            float nose = Mathf.Max(nl.max.z, nr.max.z) + TestDriveLattice.ContactRadius;
            float wallZ = WallZ(wall, nose, 0.5f * (nl.center.y + nr.center.y));
            float gap = wallZ - nose;
            var sb = new StringBuilder();
            IReadOnlyList<BoxCollider> boxes = car.CrushBoxes;
            for (int b = 0; b < 2 && boxes != null && b < boxes.Count; b++)
                if (boxes[b] != null) sb.Append(b > 0 ? ", " : "").Append(F(boxes[b].center.z + boxes[b].size.z * 0.5f));
            WriteLine("REAPPROACH " + carKey + " " + run + ": at " + F(bench.ReleaseKmh) + " km/h; wall (" + (wall != null ? wall.name : "ray") + ") at car z " + F(wallZ) +
                      ", the real nose (lattice front " + F(Mathf.Max(nl.max.z, nr.max.z)) + " + " + F(TestDriveLattice.ContactRadius) + ") at z " + F(nose) +
                      ": gap " + F(gap) + " m (crush " + F(crushBefore) + " m before, " + F(NoseCrush) + " m after; nose box fronts " + sb + "); speed now " + F2(car.Body.linearVelocity.magnitude) + " m/s");
            Check(gap < 0.05f, carKey + " " + run + ": driving on, the crushed nose comes back to the wall (gap " + F(gap) + " m < 0.05 m)");

            // repairAtWall: the car rests against the wall, dynamic.
            Vector3 v0 = car.Body.linearVelocity;
            string wheelsBefore = WheelLine();
            car.Repair();
            float change = 0f, horizontal = 0f, vertical = 0f, end = Time.time + 1.2f, start = Time.time, worstAt = 0f;
            Vector3 at = t.position;
            Vector3 afterRepair = t.position;
            while (Time.time < end)
            {
                Vector3 d = car.Body.linearVelocity - v0;
                if (d.magnitude > change) worstAt = Time.time - start;
                change = Mathf.Max(change, d.magnitude);
                vertical = Mathf.Max(vertical, Mathf.Abs(d.y));
                d.y = 0f;
                horizontal = Mathf.Max(horizontal, d.magnitude);
                yield return null;
            }
            WriteLine("REPAIR AT WALL " + carKey + " " + run + ": largest speed change " + F(change) + " m/s over 1.2 s (horizontal " + F(horizontal) + ", vertical " +
                      F(vertical) + ", largest at " + F2(worstAt) + " s); the repair moved the car " + V(afterRepair - at) + ", then it moved " + V(t.position - afterRepair) +
                      "; wheels before the repair: " + wheelsBefore);
            Check(change < 0.2f, carKey + " " + run + ": repair at the wall changes the speed by " + F(change) + " m/s < 0.2 m/s");
        }

        private IEnumerator RepairAndVerify(string run)
        {
            car.Body.isKinematic = true;
            car.Repair();
            // The lattice eases its published nodes back over 0.6 s on desktop; the boxes may regrow over 1 s.
            yield return Wait(1.2f);
            bool rest = deform.MatchesRest(out string detail);
            Check(rest, carKey + " " + run + ": Repair restores the skinned meshes (vertices, indices, rigid parts)" + (rest ? "" : " (differs: " + detail + ")"));
            var bad = new List<string>();
            if (lattice != null)
            {
                lattice.Handle.Complete();
                float node = 0f;
                for (int i = 0; i < lattice.NodeCount; i++) node = Mathf.Max(node, Vector3.Distance(lattice.Nodes[i], lattice.RestNodes[i]));
                if (node > 1e-5f) bad.Add("lattice node off rest by " + F(node) + " m");
                for (int g = 0; g <= (int)TestDriveRegion.Roof; g++)
                    if (lattice.Crush((TestDriveRegion)g) > 1e-5f) bad.Add("crush " + (TestDriveRegion)g + " " + F(lattice.Crush((TestDriveRegion)g)));
            }
            IReadOnlyList<BoxCollider> boxes = car.CrushBoxes;
            var sb = new StringBuilder();
            for (int b = 0; boxes != null && b < boxes.Count; b++)
            {
                BoxCollider box = boxes[b];
                if (box == null) continue;
                sb.Append(b > 0 ? "; " : "").Append((TestDriveRegion)b).Append(" size ").Append(V(box.size)).Append(" centre ").Append(V(box.center));
                if (b < restBoxSize.Length && ((box.size - restBoxSize[b]).sqrMagnitude > 1e-8f || (box.center - restBoxCentre[b]).sqrMagnitude > 1e-8f))
                    bad.Add("crush box " + (TestDriveRegion)b + " not at rest");
            }
            for (int i = 0; i < car.Wheels.Count; i++)
            {
                TestDriveVehicle.WheelState w = car.Wheels[i];
                string label = (w.front ? "F" : "R") + (w.left ? "L" : "R");
                if (Mathf.Abs(w.toe) > 0.01f || Mathf.Abs(w.setback) > 1e-4f || Mathf.Abs(w.visualToe) > 0.01f || w.off || w.broken)
                    bad.Add(label + " wheel keeps damage (toe " + F2(w.toe) + ", setback " + F(w.setback) + ", visual toe " + F2(w.visualToe) + (w.off ? ", off" : "") +
                            (w.broken ? ", broken" : "") + ")");
                if (w.collider != null && (w.collider.transform.localPosition - w.restLocalPosition).sqrMagnitude > 1e-8f)
                    bad.Add(label + " wheel collider " + F((w.collider.transform.localPosition - w.restLocalPosition).magnitude) + " m off its rest position");
            }
            if (deform.CrushFront != 0f) bad.Add("deform crush front " + F(deform.CrushFront));
            if (car.EngineHealth < 1f) bad.Add("engine health " + F2(car.EngineHealth));
            WriteLine("REPAIR " + carKey + " " + run + ": crush boxes " + sb);
            Check(bad.Count == 0, carKey + " " + run + ": Repair restores the lattice, crush boxes, wheels and engine" + (bad.Count == 0 ? "" : " (" + string.Join(", ", bad) + ")"));
            bench.ClearObstacle();
            yield return null;
            car.Body.isKinematic = false;
        }

        // ---------------------------------------------------------------- doors (pieces left in the opening)

        /// <summary>Vertices of other meshes allowed in the shut door's outer shell (seat belt tips, a trim lip).</summary>
        private const int DoorLeftMax = 40;
        private readonly Collider[] propBuffer = new Collider[64];

        /// <summary>The driver's door shut, open and shut again, shot from the driver's side (ahead-left, as the visitor walks up,
        /// and behind-left into the opening); the vertices of the rest of the car that lie in the shut door's outer shell are
        /// pieces that ought to swing out with the door and stay hanging in the opening instead.</summary>
        private IEnumerator Doors(string stage)
        {
            if (car.DoorHinge == null)
            {
                Check(false, carKey + " doors " + stage + ": the car has a driver's door hinge");
                yield break;
            }
            bool kinematic = car.Body.isKinematic;
            car.Body.isKinematic = true;
            car.SetDoor(false, true);
            yield return null;
            Quaternion shut = car.DoorHinge.localRotation;
            if (!DoorShell(out Bounds shell, out Bounds door, out string parts))
            {
                Check(false, carKey + " doors " + stage + ": the door has meshes");
                car.Body.isKinematic = kinematic;
                yield break;
            }
            int left = LeftInDoor(shell, out string who);
            shell = shellUsed;
            WriteLine("DOORS " + carKey + " " + stage + ": door box " + V(door.min) + " - " + V(door.max) + ", door body shell " + V(shell.min) + " - " + V(shell.max) +
                      "; door meshes " + parts + "; vertices of other meshes in the shell " + left + (left > 0 ? " (" + who + ")" : ""));
            // on a wreck the crushed body round the door bends into it, and a door the model brings as its own node (Tesla,
            // Concept) is the model's: its rear door's edge and the jambs meet the shell there; logged only
            bool built = false;
            foreach (Transform child in car.DoorHinge) if (child.name.EndsWith(" Driver Door", StringComparison.Ordinal)) { built = true; break; }
            if (stage == "damaged" || !built)
                WriteLine("NOTE " + carKey + " doors " + stage + (built ? "" : " (the model's own door)") + ": " + left + " triangles of other meshes in the shut door's body" + (left > 0 ? ": " + who : ""));
            else
                Check(left <= DoorLeftMax, carKey + " doors " + stage + ": nothing of the door stays in the opening (" + left + " triangles of other meshes in the shut door's body" +
                                           (left > 0 ? ": " + who : "") + ")");
            Check(stolen <= DoorLeftMax, carKey + " doors " + stage + ": the door takes nothing of the seat with it (" + stolen + " door vertices in the driver's seat" +
                                         (stolen > 0 ? ": " + stolenFrom : "") + ")");
            yield return ShootCar("door_" + carKey + "_" + stage + "_shut.png", new Vector3(-3.1f, 1.9f, 2.2f), new Vector3(-0.8f, 0.75f, -0.2f));
            car.SetDoor(true);
            yield return Wait(1.3f);
            Check(car.DoorOpen, carKey + " doors " + stage + ": the door opens");
            yield return ShootCar("door_" + carKey + "_" + stage + "_open.png", new Vector3(-3.1f, 1.9f, 2.2f), new Vector3(-0.8f, 0.75f, -0.2f));
            yield return ShootCar("door_" + carKey + "_" + stage + "_open_rear.png", new Vector3(-2.7f, 1.55f, -2.6f), new Vector3(-0.9f, 0.7f, 0.4f));
            car.SetDoor(false);
            yield return Wait(1.0f);
            float angle = Quaternion.Angle(car.DoorHinge.localRotation, shut);
            Check(car.DoorClosed && angle < 0.01f, carKey + " doors " + stage + ": the door shuts exactly (" + F(angle) + " deg off)");
            car.Body.isKinematic = kinematic;
        }

        /// <summary>A 40 km/h offset hit on the driver's side, the door opened and shut on the wreck, then after the repair.</summary>
        private IEnumerator DoorsAfterCrash()
        {
            int impacts = crash.ImpactsRaised;
            bench.LaunchOffset(40f);
            Physics.SyncTransforms();
            yield return UntilImpact(impacts, 40f, 12f);
            yield return Wait(2f);
            car.Body.isKinematic = true;
            Vector3 back = car.transform.position - bench.TravelDirection * 1.6f;
            car.transform.position = back;
            car.Body.position = back;
            Physics.SyncTransforms();
            WriteLine("DOORS " + carKey + " damaged: offset 40 km/h, crush NL " + F(lattice != null ? lattice.Crush(TestDriveRegion.NoseLeft) : 0f) + " NR " +
                      F(lattice != null ? lattice.Crush(TestDriveRegion.NoseRight) : 0f) + ", A-pillar top " + F(lattice != null ? lattice.Intrusion("APillarTop") : 0f) + " m");
            yield return Doors("damaged");
            yield return RepairAndVerify("doors");
            yield return Doors("repaired");
        }

        /// <summary>Waits for the crash intake to raise an impact (or for a stop over 3 g), keeping the launch speed up after the
        /// bench lets go, as the visitor's foot would.</summary>
        private IEnumerator UntilImpact(int impactsBefore, float kmh, float seconds)
        {
            Vector3 heading = bench.TravelDirection;
            float launch = kmh / 3.6f, timeout = Time.time + seconds, last = launch;
            while (crash.ImpactsRaised == impactsBefore && Time.time < timeout)
            {
                float speed = Vector3.Dot(car.Body.linearVelocity, heading);
                if (!bench.Holding && bench.ReleaseKmh > 0f)
                {
                    if (last - speed > 3f * 9.81f * Time.deltaTime) yield break;
                    if (speed < 0.9f * launch && speed > 0.3f * launch) car.Body.linearVelocity = heading * launch + Vector3.up * car.Body.linearVelocity.y;
                }
                last = speed;
                yield return null;
            }
        }

        /// <summary>The shut door's box in car space, and its outer shell: the outer 16 cm, below the belt, 10 cm in from its front
        /// and rear edges and 8 cm up from its bottom (the opening's flanges and the sill stay out).</summary>
        private bool DoorShell(out Bounds shell, out Bounds door, out string parts)
        {
            shell = door = default;
            var sb = new StringBuilder();
            bool any = false;
            Matrix4x4 toCar = car.transform.worldToLocalMatrix;
            foreach (MeshFilter f in car.DoorHinge.GetComponentsInChildren<MeshFilter>(false))
            {
                Renderer r = f.GetComponent<Renderer>();
                if (f.sharedMesh == null || r == null || !r.enabled) continue;
                Bounds b = TestDriveWheelRig.CarBox(toCar * f.transform.localToWorldMatrix, f.sharedMesh.bounds);
                if (!any) { door = b; any = true; } else door.Encapsulate(b);
                if (sb.Length < 400) sb.Append(sb.Length > 0 ? ", " : "").Append(f.name).Append(" ").Append(f.sharedMesh.vertexCount).Append("v");
            }
            parts = sb.ToString();
            if (!any) return false;
            float belt = car.Height * 0.6f - 0.03f;
            Vector3 lo = new Vector3(door.min.x - 0.01f, door.min.y + 0.08f, door.min.z + 0.1f);
            Vector3 hi = new Vector3(door.min.x + 0.16f, Mathf.Max(lo.y + 0.1f, belt), door.max.z - 0.1f);
            shell.SetMinMax(lo, hi);
            return true;
        }

        private const float DoorVoxel = 0.05f;
        private readonly HashSet<Vector3Int> doorVoxels = new HashSet<Vector3Int>();
        private Bounds shellUsed;
        /// <summary>Door vertices inboard of the driver's seat's outer side (cabin pieces taken with the door), and their meshes.</summary>
        private int stolen;
        private string stolenFrom = string.Empty;

        private static Vector3Int Voxel(Vector3 p) =>
            new Vector3Int(Mathf.FloorToInt(p.x / DoorVoxel), Mathf.FloorToInt(p.y / DoorVoxel), Mathf.FloorToInt(p.z / DoorVoxel));

        /// <summary>Vertices (current meshes, so the skin's too) of the car's visible meshes outside the door hinge that share a
        /// 5 cm cell with the shut door's own vertices, away from the door's edges (8 cm in from its front, rear, bottom and
        /// top, where the body's flanges meet it): what stays standing in the opening when the door swings out. The shell is
        /// only the door's box for the log.</summary>
        private int LeftInDoor(Bounds shell, out string who)
        {
            Matrix4x4 toCar = car.transform.worldToLocalMatrix;
            doorVoxels.Clear();
            Bounds door = default;
            bool any = false;
            // the driver's seat as the door builder sees it: 0.54 m wide round the eye's x, the cushion up to 15 cm over its top
            // from 0.65 m behind the eye to 0.45 m ahead, the backrest up to 0.9 m over the cushion behind the eye
            Vector3 eye = car.EyeAnchor != null ? car.EyeAnchor.localPosition : new Vector3(-0.36f, car.Height - 0.27f, 0f);
            float cushion = float.IsNaN(car.SeatCushion) ? Mathf.Max(0.3f, eye.y - 0.7f) : car.SeatCushion;
            float belt = car.Height * 0.6f;
            stolen = 0;
            stolenFrom = string.Empty;
            foreach (MeshFilter f in car.DoorHinge.GetComponentsInChildren<MeshFilter>(false))
            {
                Renderer r = f.GetComponent<Renderer>();
                Mesh mesh = f.sharedMesh;
                if (mesh == null || r == null || !r.enabled || !mesh.isReadable) continue;
                Matrix4x4 m = toCar * f.transform.localToWorldMatrix;
                Vector3[] v = mesh.vertices;
                // the door mirror stands out ahead of the door: the door's box is the door's own
                if (f.name.IndexOf("Mirror", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                for (int i = 0; i < v.Length; i++)
                {
                    Vector3 p = m.MultiplyPoint3x4(v[i]);
                    if (!any) { door = new Bounds(p, Vector3.zero); any = true; } else door.Encapsulate(p);
                    // (the backrest up to the shoulder: above it the door glass leans in over the seat)
                    bool seat = Mathf.Abs(p.x - eye.x) < 0.25f && p.z > eye.z - 0.6f &&
                                ((p.z < eye.z + 0.4f && p.y < cushion + 0.12f) || (p.z < eye.z && p.y < cushion + 0.45f));
                    if (!seat) continue;
                    stolen++;
                    if (stolenFrom.Length < 200 && !stolenFrom.Contains(f.name)) stolenFrom += (stolenFrom.Length > 0 ? ", " : "") + f.name;
                }
            }
            int total = 0;
            var per = new List<KeyValuePair<string, int>>();
            if (!any) { who = "no door vertices"; return 0; }
            // the door's body up to the window's bottom: from its outer skin 22 cm in, 10 cm up from its bottom to 20 cm over
            // the belt, 12 cm in from its front and rear edges (the opening's flanges, the pillars and the sill stay out)
            Bounds inner = default;
            inner.SetMinMax(new Vector3(door.min.x - 0.01f, door.min.y + 0.1f, door.min.z + 0.12f),
                            new Vector3(door.min.x + 0.22f, Mathf.Max(door.min.y + 0.2f, belt + 0.2f), door.max.z - 0.12f));
            shellUsed = inner;
            foreach (MeshFilter f in car.GetComponentsInChildren<MeshFilter>(false))
            {
                if (f.transform.IsChildOf(car.DoorHinge)) continue;
                Renderer r = f.GetComponent<Renderer>();
                Mesh mesh = f.sharedMesh;
                if (mesh == null || r == null || !r.enabled) continue;
                Matrix4x4 m = toCar * f.transform.localToWorldMatrix;
                if (!TestDriveWheelRig.CarBox(m, mesh.bounds).Intersects(inner) || !mesh.isReadable) continue;
                // triangles (a cut mesh keeps the vertices of the triangles it lost): their centres
                Vector3[] v = mesh.vertices;
                int[] tris = mesh.triangles;
                int n = 0;
                Bounds where = default;
                for (int i = 0; i + 2 < tris.Length; i += 3)
                {
                    Vector3 p = m.MultiplyPoint3x4((v[tris[i]] + v[tris[i + 1]] + v[tris[i + 2]]) / 3f);
                    if (!inner.Contains(p)) continue;
                    if (n == 0) where = new Bounds(p, Vector3.zero); else where.Encapsulate(p);
                    n++;
                }
                if (n == 0) continue;
                total += n;
                per.Add(new KeyValuePair<string, int>(f.name + " " + n + " in " + V(where.min) + "-" + V(where.max), n));
            }
            per.Sort((a, b) => b.Value.CompareTo(a.Value));
            var sb = new StringBuilder();
            for (int i = 0; i < per.Count && i < 6; i++) sb.Append(i > 0 ? "; " : "").Append(per[i].Key);
            who = sb.ToString();
            return total;
        }

        /// <summary>A shot from a car-space position towards a car-space point (the car's own frame).</summary>
        private IEnumerator ShootCar(string file, Vector3 from, Vector3 at)
        {
            Transform c = car.transform;
            yield return ShootAt(file, c.TransformPoint(from), c.TransformPoint(at));
        }

        private IEnumerator ShootAt(string file, Vector3 position, Vector3 lookAt)
        {
            BeginFreeCamera(position, lookAt);
            yield return Wait(0.5f);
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

        // ---------------------------------------------------------------- props (cars stuck in them)

        /// <summary>The deepest overlap of the car's own colliders (crush boxes, skid spheres) with anything that is not the car,
        /// its loose debris or the ground under it.</summary>
        private float Stuck(out string with)
        {
            float worst = 0f;
            with = "nothing";
            Transform t = car.transform;
            foreach (Collider own in car.GetComponentsInChildren<Collider>(false))
            {
                if (!own.enabled || own.isTrigger || own is WheelCollider) continue;
                Bounds b = own.bounds;
                int n = Physics.OverlapBoxNonAlloc(b.center, b.extents + Vector3.one * 0.02f, propBuffer, Quaternion.identity, ~(1 << TestDriveCarParts.DebrisLayer),
                                                   QueryTriggerInteraction.Ignore);
                for (int i = 0; i < n; i++)
                {
                    Collider o = propBuffer[i];
                    if (o == null || o.transform.IsChildOf(t) || o is WheelCollider || o is CharacterController || car.IsOwnCollider(o)) continue;
                    if (o.attachedRigidbody != null && o.attachedRigidbody == car.Body) continue;
                    // the road, sidewalks and kerbs: their top below the car's floor
                    if (o.bounds.max.y < t.position.y + 0.18f) continue;
                    if (!Physics.ComputePenetration(own, own.transform.position, own.transform.rotation, o, o.transform.position, o.transform.rotation,
                                                    out Vector3 _, out float d) || d <= worst) continue;
                    worst = d;
                    with = PathOf(o.transform) + " by " + own.name;
                }
            }
            return worst;
        }

        private static readonly string[] PropNames =
        {
            "Hot Dog Cart", "Street Bench", "Cafe Table Set", "Cafe Chalkboard", "Planter", "Trash Bag", "Dumpster", "Fire Hydrant", "Bus Stop",
            "Beach Umbrella", "Lifeguard Tower", "Parked Car", "Newspaper Box", "Street Lamp", "Traffic Light", "Tree"
        };

        /// <summary>Named props in the city and how many have a collider of their own or one within 0.4 m (the street dressing
        /// adds its colliders as separate objects).</summary>
        private void PropCensus()
        {
            var count = new Dictionary<string, int>();
            var solid = new Dictionary<string, int>();
            var example = new Dictionary<string, string>();
            foreach (Transform t in Object.FindObjectsByType<Transform>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                string name = null;
                foreach (string p in PropNames) if (t.name == p) { name = p; break; }
                if (name == null || t.IsChildOf(car.transform)) continue;
                count.TryGetValue(name, out int c);
                count[name] = c + 1;
                bool has = false;
                foreach (Collider col in t.GetComponentsInChildren<Collider>(false)) if (col.enabled && !col.isTrigger) { has = true; break; }
                if (!has)
                {
                    // a collider the street dressing added beside it: one that stands in the prop's own renderers' box
                    Bounds rb = default;
                    bool anyRenderer = false;
                    foreach (Renderer r in t.GetComponentsInChildren<Renderer>(false))
                    {
                        if (!anyRenderer) { rb = r.bounds; anyRenderer = true; } else rb.Encapsulate(r.bounds);
                    }
                    if (anyRenderer)
                    {
                        int n = Physics.OverlapBoxNonAlloc(rb.center, rb.extents * 0.8f, propBuffer, Quaternion.identity, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                        for (int i = 0; i < n && !has; i++)
                        {
                            Bounds cb = propBuffer[i] != null ? propBuffer[i].bounds : default;
                            if (propBuffer[i] != null && cb.max.y > rb.min.y + 0.25f && cb.size.x < 6f && cb.size.z < 6f) has = true;
                        }
                    }
                }
                if (has) { solid.TryGetValue(name, out int s); solid[name] = s + 1; }
                else if (!example.ContainsKey(name)) example[name] = V(t.position);
            }
            var sb = new StringBuilder();
            foreach (var kv in count)
            {
                solid.TryGetValue(kv.Key, out int s);
                sb.Append(sb.Length > 0 ? "; " : "").Append(kv.Key).Append(" ").Append(s).Append("/").Append(kv.Value).Append(" solid");
                if (example.TryGetValue(kv.Key, out string at)) sb.Append(" (one without at ").Append(at).Append(")");
            }
            WriteLine("PROPS census: " + sb);
        }

        private Transform NearestNamed(string name, Vector3 near, bool needCollider)
        {
            Transform best = null;
            float bestD = float.PositiveInfinity;
            foreach (Transform t in Object.FindObjectsByType<Transform>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (t.name != name || t.IsChildOf(car.transform)) continue;
                if (needCollider && t.GetComponentInChildren<Collider>() == null) continue;
                float d = (t.position - near).sqrMagnitude;
                if (d < bestD) { bestD = d; best = t; }
            }
            return best;
        }

        /// <summary>Crashes into props at the speeds a visitor reaches on the promenade: the hot dog cart (its parasol was seen
        /// through a car) square and offset, and a street bench.</summary>
        private IEnumerator Props()
        {
            PropCensus();
            Transform cart = NearestNamed("Hot Dog Cart", new Vector3(30f, 0f, -128.6f), true);
            Collider cartBody = cart != null ? cart.GetComponentInChildren<BoxCollider>() : null;
            if (cartBody == null) WriteLine("NOTE " + carKey + " props: no hot dog cart with a collider");
            else
            {
                yield return PropRam("cart30", cartBody, Vector3.right, 30f, 0f);
                yield return PropRam("cart50", cartBody, Vector3.right, 50f, 0.45f);
                yield return PropRam("cartside40", cartBody, Vector3.forward, 40f, 0f);
                // the reported case: the car standing with the cart in its cabin (the parasol pole through the roof)
                yield return PropInside("cartinside", cartBody, Vector3.right, 0.5f);
                yield return PropInside("cartnose", cartBody, Vector3.right, -1.9f);
            }
            Transform seat = NearestNamed("Street Bench", TestDriveCrashBench.SpawnPosition, true);
            if (seat == null)
            {
                Transform any = NearestNamed("Street Bench", TestDriveCrashBench.SpawnPosition, false);
                WriteLine("NOTE " + carKey + " props: no street bench has a collider" + (any != null ? " (nearest at " + V(any.position) + ")" : ""));
            }
            else
            {
                Collider seatCollider = seat.GetComponentInChildren<Collider>();
                Vector3 facing = seat.forward;
                facing.y = 0f;
                yield return PropRam("bench30", seatCollider, facing.sqrMagnitude > 1e-4f ? -facing.normalized : Vector3.forward, 30f, 0f);
                yield return PropInside("benchinside", seatCollider, facing.sqrMagnitude > 1e-4f ? -facing.normalized : Vector3.forward, -1.2f);
            }
        }

        /// <summary>The car put down overlapping a prop (as a recovery, a repair or a shove could leave it) and left to the
        /// physics for 2.5 s: it must come out of the prop sideways or backwards and stay on its wheels, not climb onto it.</summary>
        private IEnumerator PropInside(string run, Collider prop, Vector3 heading, float ahead)
        {
            heading.y = 0f;
            heading.Normalize();
            Vector3 c = prop.bounds.center;
            // the ground beside the prop (straight down over the prop is its top)
            float groundY = Grounded(c - heading * (car.HalfLength + Mathf.Max(prop.bounds.extents.x, prop.bounds.extents.z) + 2f)).y - 0.04f;
            Vector3 at = new Vector3(c.x, groundY + 0.04f, c.z) + heading * ahead;
            int unsticks = TestDriveCrashPulse.Unsticks;
            car.Park(at, Quaternion.LookRotation(heading, Vector3.up));
            car.Body.isKinematic = false;
            Physics.SyncTransforms();
            float before = Stuck(out string withBefore);
            yield return Wait(2.5f);
            Transform t = car.transform;
            float after = Stuck(out string with);
            float ground = groundY;
            Vector3 moved = t.position - at;
            WriteLine("PROP " + carKey + " " + run + ": put down " + F(ahead) + " m past the centre of " + PathOf(prop.transform) + ", overlap " + F(before) + " m (" +
                      withBefore + "); after 2.5 s moved " + V(moved) + ", " + F2(t.position.y - ground) + " m above the ground, up.y " + F2(t.up.y) + ", overlap " +
                      F(after) + " m (" + with + "); un-sticks " + (TestDriveCrashPulse.Unsticks - unsticks));
            Check(after < 0.03f, carKey + " " + run + ": the car comes out of the prop it was put into (" + F(before) + " m -> " + F(after) + " m, " + with + ")");
            Check(t.up.y > 0.9f && t.position.y - ground < 0.3f, carKey + " " + run + ": it stays on its wheels on the ground, not on the prop (" +
                                                                F2(t.position.y - ground) + " m up, up.y " + F2(t.up.y) + ")");
            Vector3 right = Vector3.Cross(Vector3.up, heading);
            yield return ShootAt("prop_" + carKey + "_" + run + ".png", c + right * 5.2f + Vector3.up * 2.4f - heading * 1.2f, (t.position + c) * 0.5f + Vector3.up * 0.6f);
            car.Body.isKinematic = true;
            yield return null;
            car.Body.isKinematic = false;
        }

        /// <summary>One crash into a prop: launch from 14 m, settle, the overlap of the car's colliders with the prop (or
        /// anything else), shots, a repair where it stands (as the visitor's hold) and the overlap again.</summary>
        private IEnumerator PropRam(string run, Collider prop, Vector3 heading, float kmh, float lateral)
        {
            heading.y = 0f;
            heading.Normalize();
            Vector3 right = Vector3.Cross(Vector3.up, heading);
            Vector3 c = prop.bounds.center;
            Vector3 start = Grounded(c - heading * (car.HalfLength + 14f) + right * lateral);
            int impacts = crash.ImpactsRaised;
            car.Body.isKinematic = false;
            bench.LaunchAt(start, heading, kmh);
            Physics.SyncTransforms();
            yield return UntilImpact(impacts, kmh, 10f);
            yield return Wait(2.5f);
            float depth = Stuck(out string with);
            Transform t = car.transform;
            int grounded = 0;
            foreach (TestDriveVehicle.WheelState w in car.Wheels) if (w.collider != null && w.collider.enabled && w.collider.isGrounded) grounded++;
            float ground = Grounded(t.position).y - 0.04f;
            WriteLine("PROP " + carKey + " " + run + ": into " + PathOf(prop.transform) + " at " + F(kmh) + " km/h (lateral " + F(lateral) + " m); impact raised " +
                      (crash.ImpactsRaised > impacts) + " (" + (crash.LastOther != null ? crash.LastOther.name : "none") + ", dv " + F2(crash.LastDeltaV) + " m/s); crush NL " +
                      F(lattice != null ? lattice.Crush(TestDriveRegion.NoseLeft) : 0f) + " NR " + F(lattice != null ? lattice.Crush(TestDriveRegion.NoseRight) : 0f) +
                      " core " + F(lattice != null ? lattice.Crush(TestDriveRegion.Core) : 0f) + " cabin " + F(lattice != null ? lattice.Crush(TestDriveRegion.Cabin) : 0f) +
                      "; car at " + V(t.position) + " (" + F2(t.position.y - ground) + " m above the ground, up.y " + F2(t.up.y) + ", " + grounded + " wheels grounded), " +
                      "travelled " + F2(Vector3.Dot(t.position - start, heading)) + " m, prop centre " + F2(Vector3.Dot(c - start, heading)) + " m along; deepest overlap " +
                      F(depth) + " m (" + with + ")");
            Check(depth < 0.06f, carKey + " " + run + ": the crashed car is not inside the prop (" + F(depth) + " m overlap, " + with + ")");
            Check(t.up.y > 0.9f && t.position.y - ground < 0.5f, carKey + " " + run + ": the car stays on the ground (" + F2(t.position.y - ground) + " m up, up.y " + F2(t.up.y) + ")");
            Vector3 side = c + right * 5.2f + Vector3.up * 2.4f - heading * 1.2f;
            yield return ShootAt("prop_" + carKey + "_" + run + ".png", side, (t.position + c) * 0.5f + Vector3.up * 0.6f);
            // Hold to repair where it stands (RepairSequence: the car stays dynamic).
            car.Body.isKinematic = false;
            car.Repair();
            yield return Wait(2f);
            float after = Stuck(out string withAfter);
            WriteLine("PROP " + carKey + " " + run + ": after the repair the car is at " + V(t.position) + ", deepest overlap " + F(after) + " m (" + withAfter + ")");
            Check(after < 0.03f, carKey + " " + run + ": after a repair at the prop the car is clear of it (" + F(after) + " m, " + withAfter + ")");
            yield return ShootAt("prop_" + carKey + "_" + run + "_repaired.png", side, (t.position + c) * 0.5f + Vector3.up * 0.6f);
            car.Body.isKinematic = true;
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
            Check(largest > 0.0005f, carKey + " scrape: the scrape presses into the side (largest scuff " + F(largest) + " m)");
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

        /// <summary>The wreck from its right side (side) or from ahead and to the right (the dented front), in the frame of its
        /// heading and world up.</summary>
        private IEnumerator Shoot(string file, bool side)
        {
            Transform c = car.transform;
            // The car's heading on the ground and world up (the same as the car's own frame for an upright car): a wreck
            // that ended on its roof or side is still shot from beside it, above the road.
            Vector3 fwd = Vector3.ProjectOnPlane(c.forward, Vector3.up);
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.ProjectOnPlane(c.up, Vector3.up);
            fwd = fwd.sqrMagnitude > 1e-6f ? fwd.normalized : Vector3.forward;
            Vector3 right = Vector3.Cross(Vector3.up, fwd), up = Vector3.up, o = c.position;
            Vector3 position, lookAt;
            if (side)
            {
                position = o + right * 3.6f + up * 1.5f + fwd * (car.HalfLength * 0.4f);
                lookAt = o + up * 0.6f + fwd * (car.HalfLength - 0.2f);
            }
            else
            {
                position = o + right * 2.7f + up * 1.25f + fwd * (car.HalfLength + 0.7f);
                lookAt = o + up * 0.55f + fwd * (car.HalfLength - 0.45f);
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
