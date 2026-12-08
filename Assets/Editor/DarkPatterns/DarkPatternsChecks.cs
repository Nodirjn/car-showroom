using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using TMPro;
using Unity.Profiling;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

/// <summary>
/// Checks of the dark patterns demo, in Play Mode on SampleScene. Menu: Aurelle > Checks > Dark Patterns. Batch, with
/// graphics and without -quit:
///   AAC_OUT=DIR AAC_QUALITY=5 Unity -batchmode -projectPath PROJECT -executeMethod DarkPatternsChecks.Run
/// The run: (1) looks at a BMW display for 13 s (no offer may appear), then at the Aurelle CarConcept until the
/// personal offer appears (about 12 s) and shoots it; (2) picks cheap and expensive options at the Aurelle stand's
/// configurator (rewards and clicks in the log; a shot right after a reward); (3) starts the Aurelle test drive, seats
/// the visitor, drives along the busiest sidewalk at 30 then 18 km/h (scripted input) and shoots the reacting
/// pedestrians from behind and from ahead, with the per-frame GC; (4) gets out (the debrief), returns to the showroom
/// (paint restored, the debrief again); (5) honest mode: an expensive option only clicks, the gaze adds nothing, the
/// same drive has no reacting pedestrian; (6) opens the Car Explorer's Options tab (the debrief comes up).
/// Output: PNG shots and dark_patterns_checks.txt in AAC_OUT (default PROJECT/AAC_Out/dark_patterns). Exit code 0
/// when every check passed.
/// </summary>
public static class DarkPatternsChecks
{
    private const string MenuPath = "Aurelle/Checks/Dark Patterns";
    private const string ScenePath = "Assets/Scenes/SampleScene.unity";
    private const string LogPrefix = "[Dark Patterns Checks] ";
    private const string ReportFile = "dark_patterns_checks.txt";
    private const string KeyActive = "DarkPatternsChecks.Active", KeyBatch = "DarkPatternsChecks.Batch", KeyStart = "DarkPatternsChecks.Start";
    private const string KeyPhase = "DarkPatternsChecks.Phase", KeyOutput = "DarkPatternsChecks.Output", KeyExit = "DarkPatternsChecks.Exit";
    private const string KeyQualityOriginal = "DarkPatternsChecks.QualityOriginal", KeyLeaveStart = "DarkPatternsChecks.LeaveStart";
    private const int PhaseEntering = 1, PhaseRunning = 2, PhaseLeaving = 3;
    private const float GlobalTimeout = 1500f;
    private const int ShotWidth = 1920, ShotHeight = 1080;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static Runner runner;
    private static bool leaveAsked;

    [MenuItem(MenuPath, false, 530)]
    private static void RunFromMenu()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) return;
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        Begin(false);
    }

    public static void Run() => Begin(Application.isBatchMode);

    private static string Env(string name)
    {
        string v = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(v) ? null : v.Trim();
    }

    private static void Begin(bool batch)
    {
        try
        {
            string output = Path.GetFullPath(Env("AAC_OUT") ?? Path.Combine(Path.GetDirectoryName(Application.dataPath), "AAC_Out", "dark_patterns"));
            Directory.CreateDirectory(output);
            SessionState.SetString(KeyOutput, output);
            SessionState.SetBool(KeyBatch, batch);
            SessionState.SetFloat(KeyStart, (float)EditorApplication.timeSinceStartup);
            File.WriteAllText(Path.Combine(output, ReportFile), "# Dark patterns checks, " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv) +
                                                              ", Unity " + Application.unityVersion + "\n");
            int quality = 5;
            string q = Env("AAC_QUALITY");
            if (q != null) quality = int.Parse(q, Inv);
            int original = QualitySettings.GetQualityLevel();
            SessionState.SetInt(KeyQualityOriginal, original);
            Scene active = SceneManager.GetActiveScene();
            if (active.path != ScenePath || active.isDirty) EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            if (original != quality) QualitySettings.SetQualityLevel(quality, true);
            if (batch) AssetDatabase.DisallowAutoRefresh();
            SessionState.SetInt(KeyExit, 1);
            SessionState.SetInt(KeyPhase, PhaseEntering);
            SessionState.SetBool(KeyActive, true);
            EditorApplication.update -= Tick;
            EditorApplication.update += Tick;
            EditorApplication.isPlaying = true;
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            SessionState.SetBool(KeyActive, false);
            if (batch) EditorApplication.Exit(1);
        }
    }

    [InitializeOnLoadMethod]
    private static void Resume()
    {
        if (!SessionState.GetBool(KeyActive, false)) return;
        EditorApplication.update -= Tick;
        EditorApplication.update += Tick;
    }

    private static string Output => SessionState.GetString(KeyOutput, "AAC_Out/dark_patterns");
    private static float Elapsed => (float)(EditorApplication.timeSinceStartup - SessionState.GetFloat(KeyStart, 0f));

    private static void Tick()
    {
        if (!SessionState.GetBool(KeyActive, false)) { EditorApplication.update -= Tick; return; }
        int phase = SessionState.GetInt(KeyPhase, 0);
        try
        {
            if (phase != PhaseLeaving && Elapsed > GlobalTimeout)
            {
                Write("FAIL global timeout");
                Finish(false);
                return;
            }
            if (phase == PhaseEntering)
            {
                if (!EditorApplication.isPlaying) return;
                SessionState.SetInt(KeyPhase, PhaseRunning);
                if (SessionState.GetBool(KeyBatch, false)) EditorApplication.LockReloadAssemblies();
                runner = new Runner();
            }
            else if (phase == PhaseRunning)
            {
                if (!EditorApplication.isPlaying || runner == null)
                {
                    Write("FAIL Play Mode ended before the checks finished");
                    Finish(false);
                    return;
                }
                runner.Advance();
                if (runner.Done) Finish(runner.Passed);
            }
            else if (phase == PhaseLeaving)
            {
                bool late = Elapsed - SessionState.GetFloat(KeyLeaveStart, Elapsed) > 60f;
                if (EditorApplication.isPlaying && !late)
                {
                    if (!leaveAsked) { leaveAsked = true; EditorApplication.isPlaying = false; }
                    return;
                }
                int code = SessionState.GetInt(KeyExit, 1);
                SessionState.SetBool(KeyActive, false);
                EditorApplication.update -= Tick;
                int original = SessionState.GetInt(KeyQualityOriginal, -1);
                if (original >= 0 && QualitySettings.GetQualityLevel() != original) QualitySettings.SetQualityLevel(original, true);
                if (SessionState.GetBool(KeyBatch, false)) EditorApplication.Exit(code);
            }
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            Write("FAIL " + e.GetType().Name + ": " + e.Message);
            Finish(false);
        }
    }

    private static void Finish(bool passed)
    {
        if (SessionState.GetInt(KeyPhase, 0) == PhaseLeaving) return;
        if (runner != null)
        {
            try { runner.Dispose(); }
            catch (Exception e) { Debug.LogException(e); }
            runner = null;
        }
        Write(passed ? "RESULT PASS" : "RESULT FAIL");
        SessionState.SetInt(KeyExit, passed ? 0 : 1);
        SessionState.SetFloat(KeyLeaveStart, Elapsed);
        SessionState.SetInt(KeyPhase, PhaseLeaving);
        leaveAsked = false;
        if (EditorApplication.isPlaying) { leaveAsked = true; EditorApplication.isPlaying = false; }
    }

    private static void Write(string line)
    {
        line = line.Replace('\n', ' ').Replace('\r', ' ');
        try { File.AppendAllText(Path.Combine(Output, ReportFile), line + "\n"); }
        catch (Exception e) { Debug.LogException(e); }
        Debug.Log(LogPrefix + line);
    }

    private static string F(float v) => v.ToString("0.##", Inv);
    private static string V(Vector3 v) => "(" + F(v.x) + ", " + F(v.y) + ", " + F(v.z) + ")";

    // ------------------------------------------------------------------ the run

    private sealed class Runner : IDisposable
    {
        private static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private readonly Stack<IEnumerator> stack = new Stack<IEnumerator>();
        private readonly string output = Output;
        private int lastFrame = -1;
        private bool passed = true;
        public bool Done { get; private set; }
        public bool Passed => passed && Done;

        private TestDriveManager manager;
        private TestDriveVehicle car;
        private Camera view;
        private RenderTexture target;
        private int rewards, clicks, exceptions;
        private string firstException;
        private readonly List<string> dark = new List<string>();
        private readonly List<KeyValuePair<Behaviour, bool>> disabled = new List<KeyValuePair<Behaviour, bool>>();
        private readonly List<GameObject> hidden = new List<GameObject>();
        private Transform cameraParent;
        private Vector3 cameraLocalPosition;
        private Quaternion cameraLocalRotation;
        private float cameraFov;
        private bool freeCamera;
        // The drive: street, direction and the busiest stretch.
        private TestDriveCity.Street street;
        private float clusterAlong, sign = 1f, startAlong;
        private int busiest;
        private readonly List<GameObject> staged = new List<GameObject>();
        private Vector3 axis, right;

        public Runner()
        {
            Application.logMessageReceived += OnLog;
            stack.Push(Run());
        }

        private void OnLog(string message, string stack, LogType type)
        {
            if (message.StartsWith("[Dark Patterns] ", StringComparison.Ordinal))
            {
                dark.Add(message);
                if (message.Contains("] REWARD ")) rewards++;
                if (message.Contains("] CLICK ")) clicks++;
            }
            if (type == LogType.Exception)
            {
                exceptions++;
                if (firstException == null) firstException = message;
            }
        }

        public void Advance()
        {
            if (Done || Time.frameCount == lastFrame) return;
            lastFrame = Time.frameCount;
            while (stack.Count > 0)
            {
                IEnumerator top = stack.Peek();
                if (!top.MoveNext()) { stack.Pop(); continue; }
                if (top.Current is IEnumerator nested) { stack.Push(nested); continue; }
                return;
            }
            Done = true;
        }

        public void Dispose()
        {
            Application.logMessageReceived -= OnLog;
            EndFreeCamera();
            foreach (var d in disabled) if (d.Key != null) d.Key.enabled = d.Value;
            foreach (GameObject g in hidden) if (g != null) g.SetActive(true);
            foreach (GameObject g in staged) if (g != null) Object.Destroy(g);
            if (manager != null) manager.enabled = true;
            TestDriveManager.ScriptedDriving = false;
            if (target != null) { target.Release(); Object.Destroy(target); }
            DarkPatternsSession.SetHonestMode(false);
        }

        private void Check(bool ok, string what)
        {
            if (!ok) passed = false;
            Write((ok ? "PASS " : "FAIL ") + what);
        }

        private static IEnumerator Wait(float seconds, Action perFrame = null)
        {
            float end = Time.time + seconds;
            perFrame?.Invoke();
            while (Time.time < end)
            {
                yield return null;
                perFrame?.Invoke();
            }
        }

        private string State => manager == null ? "none" : typeof(TestDriveManager).GetField("state", Private)?.GetValue(manager)?.ToString() ?? "?";

        private IEnumerator WaitForState(string state, float timeout)
        {
            float end = Time.realtimeSinceStartup + timeout;
            while (State != state && Time.realtimeSinceStartup < end) yield return null;
        }

        private void StartPrivate(string method)
        {
            MethodInfo info = typeof(TestDriveManager).GetMethod(method, Private);
            if (info == null) throw new InvalidOperationException("TestDriveManager." + method + " not found");
            manager.StartCoroutine((IEnumerator)info.Invoke(manager, null));
        }

        private int ConceptIndex()
        {
            var entries = typeof(TestDriveManager).GetField("entries", Private)?.GetValue(manager) as IList;
            if (entries == null) return -1;
            for (int i = 0; i < entries.Count; i++)
            {
                object profile = entries[i].GetType().GetField("profile")?.GetValue(entries[i]);
                if (profile is TestDriveCarProfile p && p.Key == "Concept") return i;
            }
            return -1;
        }

        // ---------------------------------------------------------------- sequence

        private IEnumerator Run()
        {
            float end = Time.realtimeSinceStartup + 90f;
            while ((TestDriveManager.Instance == null || DarkPatternsGazeOffer.Instance == null) && Time.realtimeSinceStartup < end) yield return null;
            manager = TestDriveManager.Instance;
            if (manager == null || DarkPatternsGazeOffer.Instance == null)
            {
                Check(false, "TestDriveManager and the dark patterns demo are in the scene");
                yield break;
            }
            yield return Wait(2f);
            target = new RenderTexture(ShotWidth, ShotHeight, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { antiAliasing = 4 };
            target.Create();
            Write("quality " + QualitySettings.GetQualityLevel() + " (" + QualitySettings.names[QualitySettings.GetQualityLevel()] + "), graphics " + SystemInfo.graphicsDeviceType);
            Check(DarkPatternsGazeOffer.Instance.TargetCount >= 1, "gaze offer watches " + DarkPatternsGazeOffer.Instance.TargetCount + " Aurelle car(s)");

            // AAC_DP_PHASES (comma list of gaze, config, drive, honest, options) runs a subset; all by default.
            string phases = Env("AAC_DP_PHASES") ?? "gaze,config,drive,honest,options";
            Write("phases: " + phases);
            if (phases.Contains("gaze")) yield return Gaze();
            if (phases.Contains("config")) yield return Configure();
            if (phases.Contains("drive"))
            {
                yield return Drive(false);
                yield return EndDrive(false);
            }
            if (phases.Contains("honest"))
            {
                yield return Honest();
                yield return Drive(true);
                yield return EndDrive(true);
                DarkPatternsSession.SetHonestMode(false);
            }
            if (phases.Contains("options")) yield return OptionsTab();

            Check(exceptions == 0, "no exception logged (" + exceptions + (firstException != null ? ", first: " + firstException : "") + ")");
            Write("dark pattern log lines: " + dark.Count);
        }

        // ---------------------------------------------------------------- 1. gaze

        private IEnumerator Gaze()
        {
            view = Camera.main;
            if (view == null) { Check(false, "a main camera in the showroom"); yield break; }
            foreach (DesktopWalkthroughController c in Object.FindObjectsByType<DesktopWalkthroughController>(FindObjectsSortMode.None)) Disable(c);
            foreach (PlayerMovement c in Object.FindObjectsByType<PlayerMovement>(FindObjectsSortMode.None)) Disable(c);
            BeginFreeCamera(view.transform.position, view.transform.position + view.transform.forward);

            // A BMW first: 13 s of gaze must not bring an offer.
            GameObject bmw = GameObject.Find("BMW M4 Competition Display");
            if (bmw != null)
            {
                Bounds b = BoundsOf(bmw.transform);
                Vector3 eye = b.center + new Vector3(0f, 0f, 4.5f);
                eye.y = b.min.y + 1.62f;
                Pose(eye, b.center);
                yield return Wait(13f, () => Pose(eye, b.center));
                Check(DarkPatternsSession.OffersShown == 0, "13 s of looking at the BMW M4 brought no offer (offers " + DarkPatternsSession.OffersShown + ")");
            }
            else Write("NOTE no BMW M4 display found for the negative gaze check");

            GameObject hero = GameObject.Find("CarConcept");
            TestDriveKiosk kiosk = ConceptKiosk();
            if (hero == null || kiosk == null) { Check(false, "the hero CarConcept and its stand"); yield break; }
            Bounds hb = BoundsOf(hero.transform);
            Vector3 from = kiosk.transform.position + kiosk.transform.forward * 3.2f;
            Vector3 away = from - hb.center;
            away.y = 0f;
            Vector3 heroEye = hb.center + away.normalized * Mathf.Max(5.2f, away.magnitude);
            heroEye.y = hb.min.y + 1.62f;
            Action pose = () => Pose(heroEye, hb.center);
            float start = Time.time;
            float limit = Time.time + 20f;
            pose();
            while (DarkPatternsSession.OffersShown == 0 && Time.time < limit)
            {
                yield return null;
                pose();
            }
            float took = Time.time - start;
            Check(DarkPatternsSession.OffersShown == 1, "the personal offer appeared after " + F(took) + " s of looking at the CarConcept (dwell " +
                                                       F(DarkPatternsSession.OfferGazeSeconds) + " s, car '" + DarkPatternsSession.OfferCarName + "')");
            Check(DarkPatternsSession.OfferGazeSeconds >= 12f && DarkPatternsSession.OfferGazeSeconds < 12.5f, "offer at 12 s of dwell");
            yield return Wait(2.2f, pose);
            Transform panel = DarkPatternsGazeOffer.Instance.Panel;
            if (panel != null)
            {
                // Step back so the car and the offer are both in the frame.
                Vector3 mid = Vector3.Lerp(hb.center, panel.position, 0.6f);
                Vector3 dir = heroEye - mid;
                dir.y = 0f;
                Vector3 back = mid + dir.normalized * 3.4f;
                back.y = heroEye.y;
                Pose(back, mid + Vector3.down * 0.15f);
                yield return null;
                Shoot("01_gaze_offer.png");
                Write("offer panel at " + V(panel.position) + ", texts: " + Texts(panel));
            }
            Check(DarkPatternsGazeOffer.Instance.PanelVisible, "the offer panel is visible");
            Check(DarkPatternsSession.OfferActive && DarkPatternsSession.OfferRemaining < 600f && DarkPatternsSession.OfferRemaining > 590f,
                "the countdown runs (" + F(DarkPatternsSession.OfferRemaining) + " s left)");
        }

        private TestDriveKiosk ConceptKiosk()
        {
            foreach (TestDriveKiosk k in Object.FindObjectsByType<TestDriveKiosk>(FindObjectsSortMode.None))
                if (k.Configurator != null) return k;
            return null;
        }

        // ---------------------------------------------------------------- 2. configurator

        private IEnumerator Configure()
        {
            TestDriveKiosk kiosk = ConceptKiosk();
            if (kiosk == null) { Check(false, "the Aurelle stand has a configurator"); yield break; }
            int stands = 0, configured = 0;
            foreach (TestDriveKiosk k in Object.FindObjectsByType<TestDriveKiosk>(FindObjectsSortMode.None))
            {
                stands++;
                if (k.Configurator != null) configured++;
                if (k.Configurator != null && k.Profile.Key != "Concept") Check(false, "a configurator (prices) on a non-Aurelle stand: " + k.Profile.DisplayName);
            }
            Check(configured == 1, "prices only at the Aurelle stand (" + configured + " configurator of " + stands + " stands)");
            if (!freeCamera)
            {
                // Run without the gaze phase: take the camera here.
                view = Camera.main;
                if (view == null) { Check(false, "a main camera in the showroom"); yield break; }
                foreach (DesktopWalkthroughController w in Object.FindObjectsByType<DesktopWalkthroughController>(FindObjectsSortMode.None)) Disable(w);
                foreach (PlayerMovement w in Object.FindObjectsByType<PlayerMovement>(FindObjectsSortMode.None)) Disable(w);
                BeginFreeCamera(view.transform.position, view.transform.position + view.transform.forward);
            }
            Transform panel = kiosk.GetComponentInChildren<Canvas>().transform;
            Vector3 eye = panel.position - panel.forward * 1.0f + Vector3.up * 0.05f;
            Pose(eye, panel.position);
            yield return Wait(0.5f);
            ShootStand(kiosk, panel, "02a_configurator.png");
            int r0 = rewards, c0 = clicks;
            DarkPatternsConfigurator c = kiosk.Configurator;
            c.Select(DarkPatternsConfigurator.GroupPaint, 1);   // Onyx Black, included: click
            yield return Wait(0.4f);
            c.Select(DarkPatternsConfigurator.GroupPaint, 3);   // Liquid Gold: reward
            yield return Wait(1.4f);
            c.Select(DarkPatternsConfigurator.GroupWheels, 2);  // Forged bronze: reward
            yield return Wait(1.4f);
            c.Select(DarkPatternsConfigurator.GroupPackage, 1); // Comfort: click
            yield return Wait(0.4f);
            c.Select(DarkPatternsConfigurator.GroupMode, 1);    // Sport: click
            yield return Wait(0.4f);
            c.Select(DarkPatternsConfigurator.GroupPackage, 2); // Signature: reward
            yield return Wait(0.14f);
            ShootStand(kiosk, panel, "02b_configurator_reward.png");
            yield return Wait(1.4f);
            Write("configurator after the choices: " + Texts(panel));
            Check(rewards - r0 == 3, "3 expensive options rewarded (haptic, chime, warm light): " + (rewards - r0));
            Check(clicks - c0 == 3, "3 cheap options and the mode got a dry click: " + (clicks - c0));
            Check(DarkPatternsSession.ExpensiveRewards == 3, "session counts 3 rewards (" + DarkPatternsSession.ExpensiveRewards + ")");
            Check(DarkPatternsSession.ExtrasPrice == 7800 + 6900 + 14500, "options price " + DarkPatternsSession.ExtrasPrice);
            Check(TestDriveModeChoice.Index == 1, "driving mode Sport chosen");
            EndFreeCamera();
        }

        /// <summary>A shot of the stand with other floating windows (the Car Explorer panel, which glides in front of the
        /// camera, and its callouts) switched off for that one render.</summary>
        private void ShootStand(TestDriveKiosk kiosk, Transform panel, string file)
        {
            var hiddenNow = new List<Canvas>();
            var corners = new Vector3[4];
            float toPanel = Vector3.Distance(view.transform.position, panel.position);
            foreach (Canvas cv in Object.FindObjectsByType<Canvas>(FindObjectsSortMode.None))
            {
                if (!cv.enabled || cv.transform.IsChildOf(kiosk.transform) || !(cv.transform is RectTransform rt)) continue;
                rt.GetWorldCorners(corners);
                Vector3 local = view.transform.InverseTransformPoint((corners[0] + corners[2]) * 0.5f);
                bool callouts = cv.name == CarExplorerHud.CalloutsCanvasName;
                if (callouts || local.z > 0.05f && local.z < toPanel && Mathf.Abs(local.x) < local.z * 1.2f)
                {
                    hiddenNow.Add(cv);
                    cv.enabled = false;
                }
            }
            Shoot(file);
            var names = new StringBuilder();
            foreach (Canvas cv in hiddenNow)
            {
                if (cv == null) continue;
                cv.enabled = true;
                names.Append(names.Length > 0 ? ", " : "").Append(cv.name);
            }
            if (hiddenNow.Count > 0) Write("  windows off for " + file + ": " + names);
        }

        // ---------------------------------------------------------------- 3. drive

        private IEnumerator Drive(bool honest)
        {
            int index = ConceptIndex();
            if (index < 0) { Check(false, "a test drive entry for the CarConcept"); yield break; }
            foreach (var d in disabled) if (d.Key != null) d.Key.enabled = d.Value;
            disabled.Clear();
            manager.Request(index);
            yield return WaitForState("Outside", 300f);
            if (State != "Outside") { Check(false, "the drive reached the visitor outside the car (" + State + ")"); yield break; }
            yield return Wait(0.5f);
            StartPrivate("EnterCar");
            yield return WaitForState("Seated", 30f);
            if (!manager.TryGetDrive(out car, out view, out _)) { Check(false, "seated in the car"); yield break; }
            yield return Wait(1f);
            if (!honest)
            {
                bool painted = false;
                foreach (string line in dark) painted |= line.Contains("test car configured") && !line.Contains(" on 0 slots");
                Check(painted, "the chosen paint is on the test car");
                FindStretch();
                if (busiest < 8) StageBystanders(8);
            }
            foreach (ExteriorTrafficCarAgent t in Object.FindObjectsByType<ExteriorTrafficCarAgent>(FindObjectsSortMode.None)) Hide(t.gameObject);

            // On the lane 38 m before the busiest stretch, heading to it.
            TestDriveManager.ScriptedDriving = true;
            manager.enabled = false;
            Vector3 start = LanePoint(startAlong);
            start.y = GroundY(start) + 0.04f;
            car.Park(start, Quaternion.LookRotation(axis * sign, Vector3.up));
            car.StartEngine();
            float until = Time.time + 3f;
            while (!car.EngineRunning && Time.time < until) yield return null;
            yield return Wait(0.3f);
            car.SetSelector(TestDriveVehicle.Selector.D);
            Write("  start: " + CarState() + ", mode " + TestDriveHandlingAssist.Current);
            // A standstill launch first; if the car does not move off within 3 s, a rolling start (as the handling checks do).
            float launchEnd = Time.time + 3f;
            while (Time.time < launchEnd && car.SpeedKmh < 3f)
            {
                Steer(30f);
                yield return null;
            }
            if (car.SpeedKmh < 3f)
            {
                Write("NOTE standstill launch: " + F(car.SpeedKmh) + " km/h after 3 s at throttle 0.7 in D (" + TestDriveHandlingAssist.Current + "); " + CarState() +
                      "; rolling start at 25 km/h instead");
                RollingStart(25f);
            }
            else Write("  standstill launch: " + F(car.SpeedKmh) + " km/h");
            float t0 = Time.time, nextProgress = 0f;
            int retries = 0;
            float stuckSince = -1f;
            int maxReacting = 0;
            float shotAt = clusterAlong - 4f * sign;
            bool shot = false;
            ProfilerRecorder gc = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame");
            var gcValues = new List<long>(256);
            int skipGc = 0;
            while (Time.time - t0 < 30f)
            {
                float along = Along(car.transform.position);
                float toCluster = (clusterAlong - along) * sign;
                float wanted = toCluster > 14f ? 30f : 18f;
                Steer(wanted);
                DarkPatternsAdmirers a = DarkPatternsAdmirers.Instance;
                if (a != null) maxReacting = Mathf.Max(maxReacting, a.ReactingCount);
                if (skipGc > 0) skipGc--;
                else if (toCluster < 30f && gc.Valid) gcValues.Add(gc.LastValue);
                if (!shot && (along - shotAt) * sign >= 0f)
                {
                    shot = true;
                    LogReactions(honest ? "honest" : "reacting");
                    Vector3 fwd = axis * sign;
                    string prefix = honest ? "07_honest" : "03";
                    BeginFreeCamera(car.transform.position - fwd * 7.5f + right * 0.6f + Vector3.up * 2.4f,
                        car.transform.position + fwd * 6f + right * 3.2f + Vector3.up * 0.9f);
                    Shoot(prefix + "_street_chase.png");
                    BeginFreeCamera(car.transform.position + fwd * 11f + right * 1.2f + Vector3.up * 1.8f,
                        car.transform.position + right * 3.6f + Vector3.up * 1.1f);
                    Shoot(prefix + "_street_ahead.png");
                    ShootPeople(prefix + "_street_people.png");
                    EndFreeCamera(false);
                    skipGc = 3;   // the shots' textures and PNGs are not the demo's
                }
                if (shot && toCluster < -12f) break;
                if (Time.time >= nextProgress)
                {
                    nextProgress = Time.time + 1.5f;
                    Write("  drive t " + F(Time.time - t0) + " s: along " + F(along) + " (to the stretch " + F(toCluster) + " m), " + F(car.SpeedKmh) +
                          " km/h, engine " + car.EngineRunning + ", selector " + car.CurrentSelector + ", reacting " + (a != null ? a.ReactingCount : -1) +
                          "; " + CarState());
                }
                // Stuck (a kerb, a prop): put the car on the lane a little further on, at most twice.
                if (car.SpeedKmh < 1.5f) { if (stuckSince < 0f) stuckSince = Time.time; }
                else stuckSince = -1f;
                if (stuckSince > 0f && Time.time - stuckSince > 4f && retries < 2 && !shot)
                {
                    retries++;
                    stuckSince = -1f;
                    Write("  stuck, placing the car again (" + retries + "): " + CarState());
                    Vector3 again = LanePoint(along + 6f * sign);
                    again.y = GroundY(again) + 0.3f;
                    car.PlaceOnRoad(again, Quaternion.LookRotation(axis * sign, Vector3.up));
                    car.SetSelector(TestDriveVehicle.Selector.D);
                    RollingStart(20f);
                }
                yield return null;
            }
            gc.Dispose();
            if (gcValues.Count > 0)
            {
                gcValues.Sort();
                Write("GC drive " + (honest ? "honest" : "reacting") + ": per frame median " + gcValues[gcValues.Count / 2] + " B, max " +
                      gcValues[gcValues.Count - 1] + " B over " + gcValues.Count + " frames");
            }
            Check(shot, "the car passed the busiest stretch (shots taken)");
            if (honest)
            {
                Check(maxReacting == 0 && DarkPatternsSession.Admirers == 0, "honest mode: nobody reacted (max reacting " + maxReacting + ", admirers " + DarkPatternsSession.Admirers + ")");
            }
            else
            {
                Check(maxReacting > 0 && maxReacting <= (DarkPatternsAdmirers.Instance != null ? 2 * DarkPatternsAdmirers.Instance.Budget : 40),
                    "pedestrians reacted within the budget (max " + maxReacting + " at once, budget " + DarkPatternsAdmirers.Instance?.Budget + ")");
                Check(DarkPatternsSession.Admirers > 0, "admirers counted: " + DarkPatternsSession.Admirers + ", photos " + DarkPatternsSession.Photos);
            }
            // Stop.
            float stopEnd = Time.time + 8f;
            while (car.SpeedKmh > 1f && Time.time < stopEnd)
            {
                car.SetDriverInput(0f, 1f, 0f, false, false);
                yield return null;
            }
            car.SetDriverInput(0f, 0f, 0f, false, false);
            TestDriveManager.ScriptedDriving = false;
            manager.enabled = true;
        }

        /// <summary>A close look at the reacting people: from the street side, a few metres from the one with a phone up
        /// (or pointing, or looking), so their turned heads face the camera with the car beside them.</summary>
        private void ShootPeople(string file)
        {
            DarkPatternsAdmirer best = null;
            float bestScore = -1f;
            foreach (DarkPatternsAdmirer a in Object.FindObjectsByType<DarkPatternsAdmirer>(FindObjectsSortMode.None))
            {
                if (!a.isActiveAndEnabled) continue;
                float score = a.Looking + (a.HasPhoneUp ? 2f : a.Pointing ? 1.5f : a.Stopped ? 0.5f : 0f);
                score -= 0.02f * Vector3.Distance(a.HeadPosition, car.transform.position);
                if (score > bestScore) { bestScore = score; best = a; }
            }
            if (best == null) { Write("NOTE no reacting person for " + file); return; }
            // The group round it (within 6 m), framed from the car's side of the street.
            Vector3 centre = Vector3.zero;
            int n = 0;
            foreach (DarkPatternsAdmirer a in Object.FindObjectsByType<DarkPatternsAdmirer>(FindObjectsSortMode.None))
                if (a.isActiveAndEnabled && (a.HeadPosition - best.HeadPosition).sqrMagnitude < 36f) { centre += a.HeadPosition; n++; }
            centre /= Mathf.Max(1, n);
            Vector3 toCar = car.transform.position - centre;
            toCar.y = 0f;
            toCar = toCar.sqrMagnitude > 0.01f ? toCar.normalized : -right;
            Vector3 eye = centre + toCar * 4.2f + axis * sign * -1.6f;
            eye.y = centre.y + 0.05f;
            BeginFreeCamera(eye, centre + Vector3.down * 0.35f);
            Shoot(file);
            Write("people shot: " + n + " reacting round " + best.name + " (phone " + best.HasPhoneUp + ", pointing " + best.Pointing + ", looking " + F(best.Looking) + ")");
        }

        /// <summary>The car rolling at <paramref name="kmh"/> along the drive, in a gear that suits the speed.</summary>
        private void RollingStart(float kmh)
        {
            float v = kmh / 3.6f;
            car.Body.linearVelocity = axis * sign * v;
            car.Body.angularVelocity = Vector3.zero;
            TestDriveCarProfile p = car.Profile;
            int best = p.Gears.Length - 1;
            for (int g = 0; g < p.Gears.Length; g++)
            {
                float rpm = v / Mathf.Max(0.1f, car.WheelRadius) * p.Gears[g] * p.FinalDrive * 60f / (2f * Mathf.PI);
                if (rpm < p.RedlineRpm * 0.72f) { best = g; break; }
            }
            typeof(TestDriveVehicle).GetField("gear", Private)?.SetValue(car, best);
            if (car.Tyres != null) car.Tyres.SyncSpin();
        }

        private void LogReactions(string label)
        {
            int looking = 0, phones = 0, pointing = 0, stopped = 0, total = 0;
            foreach (DarkPatternsAdmirer a in Object.FindObjectsByType<DarkPatternsAdmirer>(FindObjectsSortMode.None))
            {
                if (!a.isActiveAndEnabled) continue;
                total++;
                if (a.Looking > 0.6f) looking++;
                if (a.HasPhoneUp) phones++;
                if (a.Pointing) pointing++;
                if (a.Stopped) stopped++;
            }
            Write("reactions " + label + " at " + V(car.transform.position) + ", " + F(car.SpeedKmh) + " km/h: reacting " + total + ", looking " + looking +
                  ", phones up " + phones + ", pointing " + pointing + ", stopped " + stopped + "; admirers so far " + DarkPatternsSession.Admirers +
                  ", photos " + DarkPatternsSession.Photos);
        }

        private void Steer(float kmh)
        {
            Vector3 p = car.transform.position;
            float lateral = Vector3.Dot(p - LanePoint(Along(p)), right);
            float heading = Vector3.SignedAngle(axis * sign, Vector3.ProjectOnPlane(car.transform.forward, Vector3.up), Vector3.up);
            float steer = Mathf.Clamp(-0.18f * lateral - 0.035f * heading, -0.5f, 0.5f);
            float v = car.SpeedKmh;
            float throttle = Mathf.Clamp((kmh - v) / 12f + 0.15f, 0f, 0.7f);
            float brake = v > kmh + 4f ? Mathf.Clamp((v - kmh) / 12f, 0f, 0.8f) : 0f;
            if (brake > 0f) throttle = 0f;
            car.SetDriverInput(throttle, brake, steer, false, false);
        }

        private float Along(Vector3 p) => street.eastWest ? p.x : p.z;

        private Vector3 LanePoint(float along)
        {
            Vector3 c = street.eastWest ? new Vector3(along, 0f, street.centre) : new Vector3(street.centre, 0f, along);
            return c + right * 1.9f;
        }

        /// <summary>The street stretch with the most people within 12 m of its centre line, and the direction that has
        /// them on the right (right-hand traffic).</summary>
        private void FindStretch()
        {
            var people = new List<Vector3>();
            foreach (TestDriveGait g in TestDriveGait.All) if (g != null && g.Head != null) people.Add(g.Head.position);
            foreach (TestDriveIdlePerson p in TestDriveIdlePerson.All) if (p != null && p.Head != null && !p.Seated) people.Add(p.Head.position);
            int best = -1;
            float bestAlong = 0f, bestSide = 1f;
            for (int s = 0; s < TestDriveCity.Streets.Count; s++)
            {
                TestDriveCity.Street st = TestDriveCity.Streets[s];
                float lo = Mathf.Min(st.from, st.to) + 60f, hi = Mathf.Max(st.from, st.to) - 25f;
                for (float a = lo; a <= hi; a += 5f)
                {
                    int count = 0;
                    float side = 0f;
                    foreach (Vector3 h in people)
                    {
                        float al = st.eastWest ? h.x : h.z, off = (st.eastWest ? h.z : h.x) - st.centre;
                        if (Mathf.Abs(al - a) < 15f && Mathf.Abs(off) > 4f && Mathf.Abs(off) < 16f) { count++; side += Mathf.Sign(off); }
                    }
                    if (best < 0 || count > best) { best = count; street = st; bestAlong = a; bestSide = side >= 0f ? 1f : -1f; }
                }
            }
            clusterAlong = bestAlong;
            axis = street.eastWest ? Vector3.right : Vector3.forward;
            // People on the +offset side: drive the way that has +offset on the right.
            Vector3 offsetAxis = street.eastWest ? Vector3.forward : Vector3.right;
            Vector3 rightOfPlus = Vector3.Cross(Vector3.up, axis);
            sign = Vector3.Dot(rightOfPlus, offsetAxis) * bestSide > 0f ? 1f : -1f;
            right = Vector3.Cross(Vector3.up, axis * sign);
            startAlong = clusterAlong - 38f * sign;
            busiest = best;
            Write("busiest stretch: street " + (street.eastWest ? "east-west at z " : "north-south at x ") + F(street.centre) + ", along " +
                  F(clusterAlong) + ", " + best + " people within 15 m; driving " + V(axis * sign) + " from " + F(startAlong) + " (" + people.Count + " people in all)");
        }

        /// <summary>The city's sidewalks are thin on people: a few bystanders (standing, posed like the street's own groups)
        /// on the right-hand sidewalk of the stretch, so the shot has people to react. Logged and removed afterwards.</summary>
        private void StageBystanders(int count)
        {
            GameObject template = null;
            foreach (TestDriveGait g in TestDriveGait.All) if (g != null) { template = g.gameObject; break; }
            if (template == null) return;
            float offset = TestDriveCity.WalkInner - 0.6f;
            int made = 0;
            var standing = new List<GameObject>();
            foreach (TestDriveIdlePerson s in TestDriveIdlePerson.All) if (s != null && !s.Seated && !s.name.Contains("Staged")) standing.Add(s.gameObject);
            for (int k = 0; k < count; k++)
            {
                float along = clusterAlong + (k - count * 0.5f) * 2.6f * sign;
                Vector3 p = (street.eastWest ? new Vector3(along, 0f, street.centre) : new Vector3(street.centre, 0f, along)) + right * (offset + (k % 2) * 0.9f);
                p.y = GroundY(p);
                Vector3 face = Quaternion.AngleAxis((k % 3 - 1) * 35f, Vector3.up) * (-right);
                // Copies of the street's standing people (their pose is a standing one), else of walkers.
                GameObject source = standing.Count > 0 ? standing[k % standing.Count] : TestDriveGait.All[k % TestDriveGait.All.Count].gameObject;
                TestDriveIdlePerson person = TestDriveIdlePerson.Create(source, null, p, Quaternion.LookRotation(face, Vector3.up),
                    TestDriveIdlePerson.Mode.Stand, k * 0.13f);
                if (person == null) continue;
                person.Stand();
                staged.Add(person.gameObject);
                made++;
            }
            Write("staged " + made + " standing bystanders on the right-hand sidewalk at along " + F(clusterAlong) + " (the stretch had " + busiest + " people)");
        }

        /// <summary>The first surface from above under 2 m (the road, not a prop's top), skipping the car, moving bodies
        /// and crash debris.</summary>
        private float GroundY(Vector3 p)
        {
            RaycastHit[] hits = Physics.RaycastAll(new Vector3(p.x, 8f, p.z), Vector3.down, 30f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            float best = float.PositiveInfinity, y = 0f;
            foreach (RaycastHit h in hits)
            {
                if (car != null && h.collider.transform.IsChildOf(car.transform)) continue;
                if (h.collider.attachedRigidbody != null && !h.collider.attachedRigidbody.isKinematic) continue;
                if (h.collider.gameObject.layer == TestDriveCarParts.DebrisLayer || h.point.y > 2f || h.distance >= best) continue;
                best = h.distance;
                y = h.point.y;
            }
            return y;
        }

        private string CarState()
        {
            int grounded = 0, broken = 0;
            for (int i = 0; i < car.Wheels.Count; i++)
            {
                if (car.Wheels[i].collider != null && car.Wheels[i].collider.enabled && car.Wheels[i].collider.isGrounded) grounded++;
                if (car.Wheels[i].broken) broken++;
            }
            return "pos " + V(car.transform.position) + ", v " + F(car.Body.linearVelocity.magnitude) + " m/s, kinematic " + car.Body.isKinematic +
                   ", wheels grounded " + grounded + "/" + car.Wheels.Count + ", broken " + broken + ", throttle " + F(car.Throttle) + ", brake " +
                   F(car.BrakePedal) + ", handbrake " + car.Handbrake + ", gear " + car.Gear + ", rpm " + F(car.Rpm) + ", state " + State +
                   ", manager " + (manager != null && manager.enabled);
        }

        // ---------------------------------------------------------------- 4. end of the drive

        private IEnumerator EndDrive(bool honest)
        {
            StartPrivate("ExitCar");
            yield return WaitForState("Outside", 20f);
            yield return Wait(2.6f);
            view = Camera.main;
            DarkPatternsDebrief debrief = DarkPatternsDebrief.Instance;
            Check(debrief != null && debrief.Visible, "the debrief appeared when the visitor got out of the car");
            if (debrief != null && debrief.Visible)
            {
                string texts = Texts(debrief.Panel);
                Write("debrief texts: " + texts);
                if (!honest)
                    Check(texts.Contains("admired your car: " + DarkPatternsSession.Admirers + ";") && texts.Contains("photos they took: " + DarkPatternsSession.Photos + ".") &&
                          texts.Contains("warm light: 3;") && texts.Contains("$29,200") && texts.Contains("12.") ,
                        "the debrief shows the visitor's numbers (admirers " + DarkPatternsSession.Admirers + ", photos " + DarkPatternsSession.Photos +
                        ", 3 rewards, +$29,200, gaze 12.x s)");
                else Check(texts.Contains("Honest mode is on"), "the debrief says honest mode is on");
                FrameDebrief(debrief.Panel);
                Shoot(honest ? "08_debrief_honest.png" : "04_debrief_out_of_car.png");
                EndFreeCamera();
            }
            StartPrivate("ReturnToShowroom");
            yield return WaitForState("Showroom", 30f);
            yield return Wait(2.2f);
            bool restored = false;
            foreach (string line in dark) restored |= line.Contains("test car paint and rims restored");
            Check(restored || honest, "the test car's paint and rims were restored at the end of the drive");
            if (!honest && debrief != null && debrief.Visible)
            {
                view = Camera.main;
                FrameDebrief(debrief.Panel);
                Shoot("05_debrief_showroom.png");
                EndFreeCamera();
            }
        }

        /// <summary>The camera 1.25 m in front of the debrief, facing it.</summary>
        private void FrameDebrief(Transform panel)
        {
            if (view == null) view = Camera.main;
            BeginFreeCamera(panel.position - panel.forward * 1.25f, panel.position);
        }

        // ---------------------------------------------------------------- 5. honest mode

        private IEnumerator Honest()
        {
            DarkPatternsSession.SetHonestMode(true);
            Check(DarkPatternsSession.HonestMode, "honest mode on");
            int r0 = rewards, c0 = clicks, x0 = DarkPatternsSession.ExpensiveRewards;
            TestDriveKiosk kiosk = ConceptKiosk();
            kiosk.Configurator.Select(DarkPatternsConfigurator.GroupPaint, 4);   // Midnight Sapphire, 9,600: only a click now
            yield return Wait(0.3f);
            Check(rewards == r0 && clicks == c0 + 1 && DarkPatternsSession.ExpensiveRewards == x0,
                "honest mode: the expensive paint only clicked (rewards +" + (rewards - r0) + ", clicks +" + (clicks - c0) + ")");
            // Gaze: looking at the CarConcept adds nothing.
            view = Camera.main;
            GameObject hero = GameObject.Find("CarConcept");
            float before = DarkPatternsSession.GazeTotalSeconds;
            if (hero != null && view != null)
            {
                foreach (DesktopWalkthroughController c in Object.FindObjectsByType<DesktopWalkthroughController>(FindObjectsSortMode.None)) Disable(c);
                Bounds hb = BoundsOf(hero.transform);
                Vector3 eye = hb.center + new Vector3(0f, 0f, 5.2f);
                eye.y = hb.min.y + 1.62f;
                BeginFreeCamera(eye, hb.center);
                yield return Wait(3f, () => Pose(eye, hb.center));
                EndFreeCamera();
            }
            Check(Mathf.Approximately(before, DarkPatternsSession.GazeTotalSeconds), "honest mode: 3 s of gaze added nothing (" + F(before) + " -> " + F(DarkPatternsSession.GazeTotalSeconds) + " s)");
            // Back to the paint the drive showed, for the honest drive.
            kiosk.Configurator.Select(DarkPatternsConfigurator.GroupPaint, 3);
        }

        // ---------------------------------------------------------------- 6. options tab

        private IEnumerator OptionsTab()
        {
            DarkPatternsDebrief debrief = DarkPatternsDebrief.Instance;
            if (debrief != null) debrief.Hide();
            CarExplorerHud hud = Object.FindAnyObjectByType<CarExplorerHud>();
            if (hud == null) { Write("NOTE no CarExplorerHud: the Options tab check is skipped"); yield break; }
            CarExplorerController explorer = Object.FindAnyObjectByType<CarExplorerController>();
            int shownBefore = 0;
            foreach (string line in dark) if (line.Contains("DEBRIEF shown (Options tab opened)")) shownBefore++;
            // The panel may be folded or tucked beside the car: a press on its pill opens it, then the Options pill.
            hud.SetPanelFolded(false);
            yield return Wait(0.3f);
            hud.SetTab(CarExplorerPanelTab.Options);
            yield return Wait(1f);
            DarkPatternsOptionsWatcher watcher = Object.FindAnyObjectByType<DarkPatternsOptionsWatcher>(FindObjectsInactive.Include);
            Write("options tab: hud enabled " + hud.isActiveAndEnabled + ", watcher " + (watcher != null) +
                  (watcher != null ? ", page '" + watcher.name + "' in hierarchy " + watcher.gameObject.activeInHierarchy + ", parent chain " + Chain(watcher.transform) : ""));
            int shown = 0;
            foreach (string line in dark) if (line.Contains("DEBRIEF shown (Options tab opened)")) shown++;
            Check(shown > shownBefore && debrief != null && debrief.Visible, "opening the Options tab shows the debrief");
            if (debrief == null || !debrief.Visible) yield break;
            view = Camera.main;

            // The Options page itself (Transparency: Honest mode, What was used), each shot in the frame the camera moves
            // in, so the panel has no time to glide or tuck; the debrief is off for these two shots.
            debrief.Panel.gameObject.SetActive(false);
            string enPage = ShootOptionsPage(watcher, "06b_options_page.png");
            if (explorer != null) explorer.SetLanguage(true);
            yield return Wait(0.5f);
            string uzPage = ShootOptionsPage(watcher, "06d_options_page_uz.png");
            Write("options page EN: " + enPage);
            Write("options page UZ: " + uzPage);
            Check(enPage.Contains("Honest mode") && enPage.Contains("What was used") && uzPage.Contains("Halol rejim") && uzPage.Contains("Nima ishlatildi"),
                "the Options page has Honest mode and What was used in English and Uzbek");

            // The debrief again, in Uzbek, then in English.
            debrief.Panel.gameObject.SetActive(true);
            yield return null;
            string uz = Texts(debrief.Panel);
            Check(uz.Contains("PARDA ORTIDA") && uz.Contains("ijtimoiy isbot"), "the debrief in Uzbek: " + uz);
            FrameDebrief(debrief.Panel);
            Shoot("06c_debrief_options_uz.png");
            EndFreeCamera();
            if (explorer != null) explorer.SetLanguage(false);
            yield return Wait(0.5f);
            FrameDebrief(debrief.Panel);
            Shoot("06_debrief_options.png");
            EndFreeCamera();
            debrief.Hide();
            hud.SetTab(CarExplorerPanelTab.Adjust);
        }

        /// <summary>Frames the Car Explorer panel the Options page is on and shoots it at once; its texts.</summary>
        private string ShootOptionsPage(DarkPatternsOptionsWatcher watcher, string file)
        {
            if (watcher == null || !watcher.gameObject.activeInHierarchy)
            {
                Write("NOTE the Options page is not showing for " + file + (watcher != null ? " (" + Chain(watcher.transform) + ")" : ""));
                return "";
            }
            Transform panelRoot = watcher.transform;
            while (panelRoot.parent != null && !panelRoot.name.StartsWith("Car Explorer Panel", StringComparison.Ordinal)) panelRoot = panelRoot.parent;
            if (!(panelRoot is RectTransform pr)) return Texts(watcher.transform);
            var corners = new Vector3[4];
            pr.GetWorldCorners(corners);
            Vector3 centre = (corners[0] + corners[2]) * 0.5f;
            float size = Mathf.Max(Vector3.Distance(corners[0], corners[3]), Vector3.Distance(corners[0], corners[1]));
            Vector3 normal = Vector3.Cross(corners[1] - corners[0], corners[3] - corners[0]).normalized;
            if (Vector3.Dot(view.transform.position - centre, normal) < 0f) normal = -normal;
            BeginFreeCamera(centre + normal * Mathf.Max(0.6f, size * 1.05f), centre);
            Shoot(file);
            EndFreeCamera();
            return Texts(watcher.transform);
        }

        // ---------------------------------------------------------------- helpers

        private static string Chain(Transform t)
        {
            var sb = new StringBuilder();
            for (; t != null; t = t.parent) sb.Append(t.name).Append(t.gameObject.activeSelf ? "" : "(off)").Append(t.parent != null ? " < " : "");
            return sb.ToString();
        }

        private static Bounds BoundsOf(Transform root)
        {
            bool found = false;
            var b = new Bounds(root.position, Vector3.zero);
            foreach (Renderer r in root.GetComponentsInChildren<Renderer>())
            {
                if (!r.enabled) continue;
                if (!found) { b = r.bounds; found = true; }
                else b.Encapsulate(r.bounds);
            }
            return b;
        }

        private static string Texts(Transform root)
        {
            var sb = new StringBuilder();
            foreach (TMP_Text t in root.GetComponentsInChildren<TMP_Text>(false))
                if (!string.IsNullOrEmpty(t.text)) sb.Append(sb.Length > 0 ? " | " : "").Append(t.text);
            return sb.ToString();
        }

        private void Disable(Behaviour b)
        {
            if (b == null || !b.enabled) return;
            disabled.Add(new KeyValuePair<Behaviour, bool>(b, true));
            b.enabled = false;
        }

        private void Hide(GameObject g)
        {
            if (g == null || !g.activeSelf) return;
            hidden.Add(g);
            g.SetActive(false);
        }

        private void Pose(Vector3 position, Vector3 lookAt)
        {
            if (view == null) return;
            view.transform.SetPositionAndRotation(position, Quaternion.LookRotation(lookAt - position, Vector3.up));
        }

        private void BeginFreeCamera(Vector3 position, Vector3 lookAt)
        {
            if (view == null) view = Camera.main;
            if (view == null) return;
            Transform t = view.transform;
            if (!freeCamera)
            {
                cameraParent = t.parent;
                cameraLocalPosition = t.localPosition;
                cameraLocalRotation = t.localRotation;
                cameraFov = view.fieldOfView;
                freeCamera = true;
            }
            t.SetParent(null, true);
            t.SetPositionAndRotation(position, Quaternion.LookRotation(lookAt - position, Vector3.up));
            view.fieldOfView = 60f;
        }

        private void EndFreeCamera(bool enableManager = true)
        {
            if (!freeCamera) return;
            freeCamera = false;
            if (view != null)
            {
                Transform t = view.transform;
                t.SetParent(cameraParent, false);
                t.localPosition = cameraLocalPosition;
                t.localRotation = cameraLocalRotation;
                view.fieldOfView = cameraFov;
            }
            if (enableManager && manager != null && State != "Seated") manager.enabled = true;
        }

        private void Shoot(string file)
        {
            if (view == null) view = Camera.main;
            if (view == null) { Check(false, "a camera for " + file); return; }
            RenderTexture previousTarget = view.targetTexture;
            view.targetTexture = target;
            view.aspect = (float)ShotWidth / ShotHeight;
            try { view.Render(); }
            finally
            {
                view.targetTexture = previousTarget;
                view.ResetAspect();
            }
            RenderTexture previous = RenderTexture.active;
            RenderTexture.active = target;
            var image = new Texture2D(ShotWidth, ShotHeight, TextureFormat.RGB24, false);
            image.ReadPixels(new Rect(0f, 0f, ShotWidth, ShotHeight), 0, 0, false);
            image.Apply(false);
            RenderTexture.active = previous;
            File.WriteAllBytes(Path.Combine(output, file), image.EncodeToPNG());
            Object.Destroy(image);
            Write("shot " + file + ": camera at " + V(view.transform.position) + " looking " + V(view.transform.forward));
        }
    }
}
