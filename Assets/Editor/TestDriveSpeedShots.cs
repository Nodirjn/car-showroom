using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using Unity.Profiling;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

/// <summary>
/// Screenshots and checks of the test drive's speed effects (<see cref="TestDriveSpeedFx"/>).
/// Menu: Aurelle > Checks > Test Drive Speed Shots. Batch, with graphics and without -quit:
///   AAC_OUT=DIR Unity -batchmode -projectPath PROJECT -executeMethod TestDriveSpeedShots.Run
/// The run opens SampleScene, enters Play Mode on the desktop, stands the street still (traffic, pedestrians,
/// cyclists, signals), starts a test drive of the hero car (CarConcept) through the test drive itself, seats the
/// visitor, parks the car in a lane of a long straight street with a clear view ahead and holds it there, then sets
/// the effects' speed through the test hook <see cref="TestDriveSpeedFx.ForceSpeedKmhForShots"/>: the desktop driver's
/// view at 0, 90, 180 and 260 km/h (the driving camera itself, 3840 x 2160 with 4x MSAA, filtered down to 1920 x
/// 1080), then the VR look (<see cref="TestDriveSpeedFx.ForceVrLookForShots"/>: vignette and streaks, no blur or
/// camera change) at 0 and 200 km/h on the same camera widened to a headset-like 90 degree vertical view. With each
/// shot the effects' values; the per-frame managed allocations at 0 and 260 km/h and in the VR look; that the camera's
/// field of view and pose come back exactly when the speed drops; and, after the drive ends (back to the showroom),
/// that everything is off and restored. Writes p7_*.png and p7_stats.txt; exit code 0 when every check passed.
/// </summary>
public static class TestDriveSpeedShots
{
    private const string MenuPath = "Aurelle/Checks/Test Drive Speed Shots";
    private const string ScenePath = "Assets/Scenes/SampleScene.unity";
    private const string LogPrefix = "[Test Drive Speed Shots] ";
    private const string StatsFile = "p7_stats.txt";
    private const string KeyActive = "TestDriveSpeedShots.Active";
    private const string KeyBatch = "TestDriveSpeedShots.Batch";
    private const string KeyStart = "TestDriveSpeedShots.Start";
    private const string KeyPhase = "TestDriveSpeedShots.Phase";
    private const string KeyOutput = "TestDriveSpeedShots.Output";
    private const string KeyExitCode = "TestDriveSpeedShots.ExitCode";
    private const string KeyPlayAsked = "TestDriveSpeedShots.PlayAsked";
    private const string KeyLeaveStart = "TestDriveSpeedShots.LeaveStart";
    private const int PhaseEntering = 1, PhaseRunning = 2, PhaseLeaving = 3;
    private const float GlobalTimeout = 800f, EnterPlayTimeout = 120f, LeaveTimeout = 60f;
    private const int ShotWidth = 1920, ShotHeight = 1080, Supersample = 2, ShotMsaa = 4;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private static Shots runner;
    private static float lastPlayAsk = -100f;
    private static bool leaveAsked;

    [MenuItem(MenuPath, false, 520)]
    private static void RunFromMenu()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        {
            Debug.LogWarning(LogPrefix + "Leave Play Mode first; the shots start from the editor.");
            return;
        }
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        Begin(false);
    }

    /// <summary>Batch entry point: -executeMethod TestDriveSpeedShots.Run (with graphics, without -quit).</summary>
    public static void Run()
    {
        Begin(Application.isBatchMode);
    }

    private static void Begin(bool exitWhenDone)
    {
        try
        {
            string output = Environment.GetEnvironmentVariable("AAC_OUT");
            if (string.IsNullOrEmpty(output)) output = Path.Combine(Path.GetDirectoryName(Application.dataPath), "AAC_Out");
            output = Path.GetFullPath(output);
            Directory.CreateDirectory(output);
            foreach (string old in Directory.GetFiles(output, "p7_*.png")) File.Delete(old);
            SessionState.SetString(KeyOutput, output);
            SessionState.SetBool(KeyBatch, exitWhenDone);
            SessionState.SetFloat(KeyStart, (float)EditorApplication.timeSinceStartup);
            File.WriteAllText(StatsPath, "# Test drive speed effects, " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv) +
                                         ", Unity " + Application.unityVersion + ", " + ScenePath + "\n");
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
            TryWrite("FAIL the shots could not start: " + Clean(exception.Message));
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

    private static string Output => SessionState.GetString(KeyOutput, Path.Combine(Path.GetDirectoryName(Application.dataPath), "AAC_Out"));
    private static string StatsPath => Path.Combine(Output, StatsFile);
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
            if (phase == PhaseEntering) TickEntering(elapsed);
            else if (phase == PhaseRunning) TickRunning();
            else if (phase == PhaseLeaving) TickLeaving(elapsed);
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

    private static void TickEntering(float elapsed)
    {
        if (EditorApplication.isPlaying)
        {
            SessionState.SetInt(KeyPhase, PhaseRunning);
            if (SessionState.GetBool(KeyBatch, false))
            {
                AssetDatabase.DisallowAutoRefresh();
                EditorApplication.LockReloadAssemblies();
            }
            runner = new Shots();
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

    private static void TickRunning()
    {
        if (!EditorApplication.isPlaying || runner == null)
        {
            TryWrite("FAIL Play Mode ended, or a script reload dropped the run, before the shots finished");
            Finish(false);
            return;
        }
        runner.Advance();
        if (runner.Done) Finish(runner.Passed);
    }

    private static void TickLeaving(float elapsed)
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

    private static void Finish(bool passed)
    {
        if (SessionState.GetInt(KeyPhase, 0) == PhaseLeaving) return;
        if (runner != null)
        {
            Shots finished = runner;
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
        File.AppendAllText(StatsPath, text + "\n");
        Debug.Log(LogPrefix + text);
    }

    private static void TryWrite(string text)
    {
        try { WriteLine(text); }
        catch (Exception exception) { Debug.LogException(exception); }
    }

    private static string Clean(string text) => text == null ? string.Empty : text.Replace('\r', ' ').Replace('\n', ' ');
    private static string F(float value) => value.ToString("0.###", Inv);
    private static string V(Vector3 v) => "(" + F(v.x) + ", " + F(v.y) + ", " + F(v.z) + ")";

    // ------------------------------------------------------------------ the run

    private sealed class Shots : IDisposable
    {
        private readonly Stack<IEnumerator> stack = new Stack<IEnumerator>();
        private int lastFrame = -1;
        private readonly List<Behaviour> frozen = new List<Behaviour>();
        private RenderTexture target, small;
        private TestDriveManager manager;
        private TestDriveSpeedFx fx;
        private TestDriveVehicle car;
        private Camera view;
        private bool passed = true;
        private float savedFov = -1f;

        private static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

        public bool Done { get; private set; }
        public bool Passed => passed;

        public Shots()
        {
            stack.Push(Run());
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
            while (stack.Count > 0) (stack.Pop() as IDisposable)?.Dispose();
            TestDriveSpeedFx.ForceSpeedKmhForShots = -1f;
            TestDriveSpeedFx.ForceVrLookForShots = false;
            if (view != null && savedFov > 0f) view.fieldOfView = savedFov;
            Release(target);
            Release(small);
            foreach (Behaviour item in frozen)
                if (item != null) item.enabled = true;
            frozen.Clear();
        }

        private static void Release(RenderTexture texture)
        {
            if (texture == null) return;
            if (RenderTexture.active == texture) RenderTexture.active = null;
            texture.Release();
            Object.Destroy(texture);
        }

        private void Fail(string text)
        {
            passed = false;
            WriteLine("FAIL " + text);
        }

        private void Check(bool ok, string text)
        {
            if (ok) WriteLine("PASS " + text);
            else Fail(text);
        }

        private static IEnumerator WaitSeconds(float seconds)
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

        private int HeroIndex()
        {
            var entries = typeof(TestDriveManager).GetField("entries", Private)?.GetValue(manager) as IList;
            if (entries == null) return -1;
            for (int i = 0; i < entries.Count; i++)
            {
                object entry = entries[i];
                var profile = entry.GetType().GetField("profile")?.GetValue(entry) as TestDriveCarProfile;
                if (profile != null && profile.Key == "Concept") return i;
            }
            return -1;
        }

        private void FreezeStreet()
        {
            Freeze(Object.FindObjectsByType<ExteriorTrafficCarAgent>(FindObjectsSortMode.None));
            Freeze(Object.FindObjectsByType<ExteriorPedestrianAgent>(FindObjectsSortMode.None));
            Freeze(Object.FindObjectsByType<ExteriorCyclistAgent>(FindObjectsSortMode.None));
            Freeze(Object.FindObjectsByType<ExteriorTrafficSignal>(FindObjectsSortMode.None));
            WriteLine("the street stands still: " + frozen.Count + " movers and signals switched off");
        }

        private void Freeze(Behaviour[] items)
        {
            foreach (Behaviour item in items)
            {
                if (item == null || !item.enabled) continue;
                item.enabled = false;
                frozen.Add(item);
            }
        }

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
            fx = manager.GetComponent<TestDriveSpeedFx>();
            if (fx == null)
            {
                Fail("the TestDriveManager has no TestDriveSpeedFx");
                yield break;
            }
            yield return WaitSeconds(1f);
            FreezeStreet();
            Camera before = Camera.main;
            float showroomFov = before != null ? before.fieldOfView : -1f;
            WriteLine("showroom camera " + (before != null ? before.name : "none") + ", field of view " + F(showroomFov) +
                      ", quality level " + QualitySettings.GetQualityLevel() + " (" + QualitySettings.names[QualitySettings.GetQualityLevel()] + ")");

            int hero = HeroIndex();
            if (hero < 0)
            {
                Fail("no test drive entry with the Concept profile (the hero car)");
                yield break;
            }
            manager.Request(hero);
            yield return WaitForState("Outside", 90f);
            if (State != "Outside")
            {
                Fail("the test drive did not reach the visitor standing outside the car (state " + State + ")");
                yield break;
            }
            yield return WaitSeconds(0.5f);
            StartPrivateCoroutine("EnterCar");
            yield return WaitForState("Seated", 30f);
            if (!manager.TryGetDrive(out car, out view, out bool xr))
            {
                Fail("the visitor is not seated (state " + State + ")");
                yield break;
            }
            WriteLine("seated in " + car.name + " (" + car.Profile.DisplayName + "), camera " + view.name + ", XR " + xr);
            yield return WaitSeconds(1.2f);

            // The car on a long straight street, held still; the effects get their speed from the test hook.
            Vector3 position;
            Quaternion rotation;
            if (!ChooseStreet(out position, out rotation))
            {
                Fail("no street pose with a clear view ahead");
                yield break;
            }
            car.Park(position, rotation);
            car.Body.isKinematic = true;
            Physics.SyncTransforms();
            WriteLine("car parked at " + V(position) + " heading " + V(rotation * Vector3.forward));
            yield return WaitSeconds(1.5f);

            float baseFov = view.fieldOfView;
            Vector3 basePosition = view.transform.localPosition;
            Quaternion baseRotation = view.transform.localRotation;
            WriteLine("driving camera at rest: field of view " + F(baseFov) + ", local position " + V(basePosition) +
                      ", local rotation " + V(baseRotation.eulerAngles));

            CreateTargets();
            ProfilerRecorder gc = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame");
            try
            {
                // Desktop.
                float[] speeds = { 0f, 90f, 180f, 260f };
                foreach (float speed in speeds)
                {
                    TestDriveSpeedFx.ForceSpeedKmhForShots = speed;
                    yield return WaitSeconds(2.4f);
                    Report("desktop " + F(speed) + " km/h", baseFov);
                    Shoot("p7_desktop_" + ((int)speed).ToString("000", Inv) + "kmh.png", -1f);
                    if (speed == 0f || speed == 260f) yield return MeasureGc(gc, "desktop " + F(speed) + " km/h");
                }
                Check(fx.BlurStrength > 0.95f && fx.FovKick > 7.5f && fx.ShakeAmount > 0.9f,
                    "desktop at 260 km/h: blur " + F(fx.BlurStrength) + ", field of view +" + F(fx.FovKick) + ", shake " + F(fx.ShakeAmount));

                // Off below 30 km/h, and the camera exactly back.
                TestDriveSpeedFx.ForceSpeedKmhForShots = 25f;
                yield return WaitSeconds(3f);
                Check(fx.BlurStrength == 0f && fx.FovKick == 0f && fx.ShakeAmount == 0f,
                    "desktop at 25 km/h: blur, field of view kick and shake all 0 (" + F(fx.BlurStrength) + ", " + F(fx.FovKick) + ", " + F(fx.ShakeAmount) + ")");
                Check(view.fieldOfView == baseFov && view.transform.localPosition == basePosition &&
                      Quaternion.Angle(view.transform.localRotation, baseRotation) == 0f,
                    "driving camera back exactly: field of view " + F(view.fieldOfView) + " (rest " + F(baseFov) + "), local position " +
                    V(view.transform.localPosition * 1000f) + " mm, rotation off by " + F(Quaternion.Angle(view.transform.localRotation, baseRotation)) + " deg");

                // The VR look on the same camera, widened to a headset-like view.
                TestDriveSpeedFx.ForceSpeedKmhForShots = 0f;
                TestDriveSpeedFx.ForceVrLookForShots = true;
                yield return WaitSeconds(0.3f);
                savedFov = view.fieldOfView;
                view.fieldOfView = 90f;
                yield return WaitSeconds(1.2f);
                Report("VR look 0 km/h", 90f);
                Check(!fx.VignetteVisible && !fx.StreaksVisible, "VR look at 0 km/h: vignette and streaks off (renderers disabled)");
                Shoot("p7_vr_000kmh.png", 90f);
                foreach (float speed in new[] { 120f, 200f })
                {
                    TestDriveSpeedFx.ForceSpeedKmhForShots = speed;
                    yield return WaitSeconds(2.4f);
                    Report("VR look " + F(speed) + " km/h", 90f);
                    Shoot("p7_vr_" + ((int)speed).ToString("000", Inv) + "kmh.png", 90f);
                }
                Check(fx.VrPath && fx.BlurStrength == 0f && fx.FovKick == 0f && view.fieldOfView == 90f && fx.VignetteVisible &&
                      fx.StreaksVisible && fx.WindPlaying && fx.RumbleAmplitude > 0.05f,
                    "VR look at 200 km/h: no blur, no field of view change, vignette " + F(fx.VignetteAperture) + " deg, streaks " +
                    F(fx.StreakAlpha) + ", wind " + F(fx.WindVolume) + ", rumble " + F(fx.RumbleAmplitude));
                yield return MeasureGc(gc, "VR look 200 km/h");
                TestDriveSpeedFx.ForceVrLookForShots = false;
                TestDriveSpeedFx.ForceSpeedKmhForShots = 0f;
                view.fieldOfView = savedFov;
                savedFov = -1f;
                yield return WaitSeconds(1f);
            }
            finally
            {
                gc.Dispose();
            }

            // Leave the drive (back to the showroom): everything off and restored.
            TestDriveSpeedFx.ForceSpeedKmhForShots = 260f;
            yield return WaitSeconds(2f);
            WriteLine("leaving the drive at 260 km/h of effects: blur " + F(fx.BlurStrength) + ", field of view +" + F(fx.FovKick));
            car.Body.isKinematic = false;
            StartPrivateCoroutine("ReturnToShowroom");
            yield return WaitForState("Showroom", 30f);
            yield return WaitSeconds(0.8f);
            TestDriveSpeedFx.ForceSpeedKmhForShots = -1f;
            Camera after = Camera.main;
            float windScale = car.Audio != null ? (float)typeof(TestDriveAudio).GetField("windScale", Private).GetValue(car.Audio) : 1f;
            Check(State == "Showroom" && !fx.Active && !fx.VignetteVisible && !fx.StreaksVisible && !fx.WindPlaying && windScale == 1f,
                "after the drive: effects inactive, vignette and streak renderers disabled, wind stopped, car wind layer " + F(windScale));
            Check(after != null && after.fieldOfView == showroomFov && view.fieldOfView == baseFov,
                "after the drive: camera field of view " + F(after != null ? after.fieldOfView : -1f) + " (showroom " + F(showroomFov) + ")");
        }

        private IEnumerator MeasureGc(ProfilerRecorder gc, string label)
        {
            var values = new List<long>(90);
            for (int i = 0; i < 90; i++)
            {
                yield return null;
                if (gc.Valid) values.Add(gc.LastValue);
            }
            if (values.Count == 0)
            {
                WriteLine("GC " + label + ": recorder not available");
                yield break;
            }
            values.Sort();
            WriteLine("GC " + label + ": per frame min " + values[0] + " B, median " + values[values.Count / 2] + " B, max " +
                      values[values.Count - 1] + " B over " + values.Count + " frames");
        }

        private void Report(string label, float restFov)
        {
            WriteLine(label + ": blur " + F(fx.BlurStrength) + " at centre (" + F(fx.BlurCentre.x) + ", " + F(fx.BlurCentre.y) +
                      "), field of view " + F(view.fieldOfView) + " (rest " + F(restFov) + ", kick " + F(fx.FovKick) + "), shake " +
                      F(fx.ShakeAmount) + ", vignette " + (fx.VignetteVisible ? F(fx.VignetteAperture) + " deg" : "off") +
                      ", streaks " + (fx.StreaksVisible ? F(fx.StreakAlpha) + " (" + StreaksOnScreen() + " of 40 on screen)" : "off") + ", wind volume " + F(fx.WindVolume) +
                      " cut-off " + F(fx.WindCutoff) + " Hz, rumble " + F(fx.RumbleAmplitude));
        }

        /// <summary>A lane on the avenue, Ocean Drive or the south street, the first with no car and nothing solid in it
        /// for 50 m (traffic further away reads as distant traffic).</summary>
        private bool ChooseStreet(out Vector3 position, out Quaternion rotation)
        {
            var candidates = new List<Vector4>();
            // The inner lane (1.9 m from the centre line), eastward first: late in the afternoon the sun is behind.
            foreach (float x in new[] { -110f, -200f, -60f, -250f, -20f, -160f, 20f }) candidates.Add(new Vector4(x, 60f - 1.9f, 1f, 0f));
            foreach (float x in new[] { -250f, -150f, -50f, 0f, -200f }) candidates.Add(new Vector4(x, -118f - 1.9f, 1f, 0f));
            candidates.Add(new Vector4(-200f, -47f - 1.9f, 1f, 0f));
            foreach (float x in new[] { 110f, 200f, 60f, 250f }) candidates.Add(new Vector4(x, 60f + 1.9f, -1f, 0f));
            foreach (float x in new[] { 250f, 150f }) candidates.Add(new Vector4(x, -118f + 1.9f, -1f, 0f));
            ExteriorTrafficCarAgent[] traffic = Object.FindObjectsByType<ExteriorTrafficCarAgent>(FindObjectsSortMode.None);
            bool found = false;
            position = Vector3.zero;
            rotation = Quaternion.identity;
            foreach (Vector4 c in candidates)
            {
                Vector3 heading = new Vector3(c.z, 0f, 0f);
                Vector3 p = new Vector3(c.x, 0f, c.y);
                if (!Physics.Raycast(p + Vector3.up * 6f, Vector3.down, out RaycastHit ground, 12f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                {
                    WriteLine("street candidate " + V(p) + ": no ground");
                    continue;
                }
                p.y = ground.point.y + 0.04f;
                if (!found)
                {
                    // The first with ground is the fallback.
                    position = p;
                    rotation = Quaternion.LookRotation(heading, Vector3.up);
                    found = true;
                }
                string blocker = null;
                foreach (ExteriorTrafficCarAgent agent in traffic)
                {
                    Vector3 d = agent.transform.position - p;
                    float along = Vector3.Dot(d, heading), lateral = Mathf.Abs(d.z * heading.x - d.x * heading.z);
                    if (along > -3f && along < 50f && lateral < 2.8f)
                    {
                        blocker = "traffic car " + agent.name + " " + F(along) + " m ahead";
                        break;
                    }
                }
                if (blocker == null)
                {
                    Quaternion lane = Quaternion.LookRotation(heading, Vector3.up);
                    Collider[] hits = Physics.OverlapBox(p + heading * (car.HalfLength + 26f) + Vector3.up * 1.4f, new Vector3(2.2f, 1.0f, 25f),
                        lane, ~0, QueryTriggerInteraction.Ignore);
                    foreach (Collider hit in hits)
                    {
                        if (hit.transform.IsChildOf(car.transform)) continue;
                        blocker = hit.name;
                        break;
                    }
                }
                if (blocker != null)
                {
                    WriteLine("street candidate " + V(p) + " heading " + V(heading) + " blocked: " + blocker);
                    continue;
                }
                position = p;
                rotation = Quaternion.LookRotation(heading, Vector3.up);
                return true;
            }
            if (found) WriteLine("NOTE every street candidate has something in its lane; the first is used");
            return found;
        }

        /// <summary>How many streaks have at least one corner on the screen in front of the camera.</summary>
        private int StreaksOnScreen()
        {
            var renderer = typeof(TestDriveSpeedFx).GetField("streakRenderer", Private)?.GetValue(fx) as MeshRenderer;
            if (renderer == null || !renderer.enabled) return 0;
            Mesh mesh = renderer.GetComponent<MeshFilter>().sharedMesh;
            Vector3[] vertices = mesh.vertices;
            int count = 0;
            for (int i = 0; i + 3 < vertices.Length; i += 4)
                for (int k = 0; k < 4; k++)
                {
                    Vector3 v = view.WorldToViewportPoint(renderer.transform.TransformPoint(vertices[i + k]));
                    if (v.z > 0f && v.x >= 0f && v.x <= 1f && v.y >= 0f && v.y <= 1f)
                    {
                        count++;
                        break;
                    }
                }
            return count;
        }

        private void CreateTargets()
        {
            target = new RenderTexture(ShotWidth * Supersample, ShotHeight * Supersample, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
            {
                name = "Test Drive Speed Shot",
                antiAliasing = ShotMsaa,
                filterMode = FilterMode.Bilinear
            };
            target.Create();
            small = new RenderTexture(ShotWidth, ShotHeight, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
            {
                name = "Test Drive Speed Shot Resolved",
                antiAliasing = 1
            };
            small.Create();
        }

        /// <summary>Renders the driving camera itself (with the effects as they stand this frame) into the file.</summary>
        private void Shoot(string file, float fov)
        {
            RenderTexture previousTarget = view.targetTexture;
            view.targetTexture = target;
            view.aspect = (float)ShotWidth / ShotHeight;
            try
            {
                view.Render();
            }
            finally
            {
                view.targetTexture = previousTarget;
                view.ResetAspect();
            }
            Graphics.Blit(target, small);
            RenderTexture previous = RenderTexture.active;
            RenderTexture.active = small;
            var image = new Texture2D(ShotWidth, ShotHeight, TextureFormat.RGB24, false);
            image.ReadPixels(new Rect(0f, 0f, ShotWidth, ShotHeight), 0, 0, false);
            image.Apply(false);
            RenderTexture.active = previous;
            File.WriteAllBytes(Path.Combine(Output, file), image.EncodeToPNG());
            Object.Destroy(image);
            WriteLine("shot " + file + " (camera field of view " + F(view.fieldOfView) + ")");
        }
    }
}
