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
/// Before/after look shots of the test drive: 8 fixed poses, by day (13:00) and by night (22:00), for any quality level.
/// Menu: Aurelle > Checks > Test Drive Look Shots. Batch, with graphics and without -quit:
///   AAC_OUT=DIR AAC_QUALITY=5 Unity -batchmode -projectPath PROJECT -executeMethod TestDriveLookShots.Run
/// Environment:
///   AAC_OUT      output folder (default PROJECT/AAC_Out/look)
///   AAC_QUALITY  quality level to run at (default 5, Ultra; 1, Low, is the Quest proxy); restored afterwards
///   AAC_CAR      profile Key of the car to test-drive (default Tesla; E30, M4, Concept)
///   AAC_BEFORE   folder of an earlier run: writes compare/NAME.png (before left, after right) and DIFF lines
///   AAC_POSES    comma list of shot prefixes to take, for example 01,07 (default: all)
///   AAC_SET      'default' (the 20 shots 01..08 by day and night, as before) or 'city' (the city poses 09..16 at
///                every hour of AAC_HOURS: 8 poses x 4 hours = 32 shots by default)
///   AAC_HOURS    city set only: comma list of hours (default 13,18.75,20,22, written _day, _golden, _dusk, _night;
///                any other hour is written h plus the hour with the dot as p, for example h19p5)
/// The run opens SampleScene, enters Play Mode, starts a test drive of the car through the test drive itself and seats
/// the visitor; hides pedestrians, cyclists, shoppers and birds, freezes the signals, stages one lead and one oncoming
/// traffic car and hides the rest; sets the hour (TestDriveDayNight.SetHour, or its backing field) and freezes the clock.
/// Seat shots render the driving camera as it is; free shots disable the manager, take the camera out of the seat and
/// pose it. Each shot is the camera rendered at 3840 x 2160 with 4x MSAA, filtered down to 1920 x 1080. With each shot a
/// STATS line in look_stats.txt; the per-frame GC allocation at 01 night; the crash log at 08.
/// STATS: batches, setpass, triangles, vertices and shadowCasters come from UnityStats or the profiler's render counters,
/// which stay 0 in batch mode: there they read 'na' (counters=unavailable) and the *Est fields, counted from the scene
/// (see EstimateView), are the numbers to compare. renderTimeMs is the mean wall time of Camera.Render at 1920 x 1080
/// over 30 frames (renderTimeSource=stopwatch) when UnityStats.renderTime is 0. Then the enabled lights by type, how
/// many cast shadows, and the playing particle systems.
/// Every shot also writes 'LUMA shot p5= p50= p95=': percentiles of the linear Rec.709 luminance of the PNG (decoded
/// from sRGB). City poses: 09 and 13 are seat views (the avenue between the new blocks, Ocean Drive), the others free
/// cameras with the visitor's car parked at pose A.
/// Exit code 0 when every requested shot was written, none is black, and no exception was thrown or logged.
/// </summary>
public static class TestDriveLookShots
{
    private const string MenuPath = "Aurelle/Checks/Test Drive Look Shots";
    private const string ScenePath = "Assets/Scenes/SampleScene.unity";
    private const string LogPrefix = "[Test Drive Look Shots] ";
    private const string StatsFile = "look_stats.txt";
    private const string KeyActive = "TestDriveLookShots.Active";
    private const string KeyBatch = "TestDriveLookShots.Batch";
    private const string KeyStart = "TestDriveLookShots.Start";
    private const string KeyPhase = "TestDriveLookShots.Phase";
    private const string KeyOutput = "TestDriveLookShots.Output";
    private const string KeyExitCode = "TestDriveLookShots.ExitCode";
    private const string KeyPlayAsked = "TestDriveLookShots.PlayAsked";
    private const string KeyLeaveStart = "TestDriveLookShots.LeaveStart";
    private const string KeyQualityOriginal = "TestDriveLookShots.QualityOriginal";
    private const string KeyQuality = "TestDriveLookShots.Quality";
    private const string KeyCar = "TestDriveLookShots.Car";
    private const string KeyBefore = "TestDriveLookShots.Before";
    private const string KeyPoses = "TestDriveLookShots.Poses";
    private const string KeySet = "TestDriveLookShots.Set";
    private const string KeyHours = "TestDriveLookShots.Hours";
    private const string DefaultCityHours = "13,18.75,20,22";
    private const int PhaseEntering = 1, PhaseRunning = 2, PhaseLeaving = 3;
    private const float GlobalTimeout = 1700f, EnterPlayTimeout = 120f, LeaveTimeout = 60f;
    private const int ShotWidth = 1920, ShotHeight = 1080, Supersample = 2, ShotMsaa = 4;
    private const float DayHour = 13f, NightHour = 22f;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // Shot names without the time of day; the prefix (01..08) is what AAC_POSES selects.
    private static readonly string[] PassShots =
        { "01_driver", "02_chase", "03_intersection", "04_street", "05_park", "06_rear_tail", "06_rear_brake", "07_headlights" };
    private static readonly string[] CrashShots = { "08_crash_side", "08_crash_driver" };
    // The city set (AAC_SET=city), at every hour of AAC_HOURS.
    private static readonly string[] CityShots =
        { "09_avenue_seat", "10_facade", "11_shopfront", "12_roofs", "13_ocean_seat", "14_junction_high", "15_vista", "16_north_wide" };

    private static Shots runner;
    private static float lastPlayAsk = -100f;
    private static bool leaveAsked;

    [MenuItem(MenuPath, false, 521)]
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

    /// <summary>Batch entry point: -executeMethod TestDriveLookShots.Run (with graphics, without -quit).</summary>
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
            string output = Env("AAC_OUT") ?? Path.Combine(Path.GetDirectoryName(Application.dataPath), "AAC_Out", "look");
            output = Path.GetFullPath(output);
            Directory.CreateDirectory(output);
            string poses = Env("AAC_POSES") ?? string.Empty;
            string carKey = Env("AAC_CAR") ?? "Tesla";
            string before = Env("AAC_BEFORE");
            before = before != null ? Path.GetFullPath(before) : string.Empty;
            int quality = 5;
            string qualityText = Env("AAC_QUALITY");
            if (qualityText != null && !int.TryParse(qualityText, NumberStyles.Integer, Inv, out quality))
                throw new ArgumentException("AAC_QUALITY is not a whole number: '" + qualityText + "'");
            if (quality < 0 || quality >= QualitySettings.names.Length)
                throw new ArgumentException("AAC_QUALITY " + quality + " is outside 0.." + (QualitySettings.names.Length - 1));
            string set = (Env("AAC_SET") ?? "default").ToLowerInvariant();
            if (set != "default" && set != "city") throw new ArgumentException("AAC_SET must be 'default' or 'city', not '" + set + "'");
            string hours = set == "city" ? Env("AAC_HOURS") ?? DefaultCityHours : string.Empty;
            if (set == "city" && ParseHours(hours).Count == 0) throw new ArgumentException("AAC_HOURS '" + hours + "' holds no hour");
            List<string> expected = ExpectedFiles(poses, set, hours);
            if (expected.Count == 0) throw new ArgumentException("AAC_POSES '" + poses + "' selects no shot");

            SessionState.SetString(KeyOutput, output);
            SessionState.SetString(KeyPoses, poses);
            SessionState.SetString(KeySet, set);
            SessionState.SetString(KeyHours, hours);
            SessionState.SetString(KeyCar, carKey);
            SessionState.SetString(KeyBefore, before);
            SessionState.SetInt(KeyQuality, quality);
            SessionState.SetBool(KeyBatch, exitWhenDone);
            SessionState.SetFloat(KeyStart, (float)EditorApplication.timeSinceStartup);
            // Only the files this run writes are replaced; other shots in the folder stay.
            foreach (string file in expected)
            {
                string path = Path.Combine(output, file);
                if (File.Exists(path)) File.Delete(path);
                string compare = Path.Combine(output, "compare", file);
                if (File.Exists(compare)) File.Delete(compare);
            }
            int original = QualitySettings.GetQualityLevel();
            File.WriteAllText(StatsPath, "# Test drive look shots, " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv) +
                                         ", Unity " + Application.unityVersion + ", " + ScenePath + "\n" +
                                         "# car " + carKey + ", quality " + quality + " (" + QualitySettings.names[quality] + "), editor quality before the run " +
                                         original + " (" + QualitySettings.names[original] + "), set " + set + (set == "city" ? " (hours " + hours + ")" : "") + ", poses " + (poses.Length > 0 ? poses : "all") +
                                         ", before " + (before.Length > 0 ? before : "none") + ", " + expected.Count + " shots\n" +
                                         "# STATS: batches..shadowCasters are render counters ('na' when unavailable, as in batch mode); *Est fields are " +
                                         "counted from the scene for the shot camera (frustum, layers, LOD; main view only); renderTimeMs is the mean " +
                                         "Camera.Render wall time at 1920x1080 over 30 frames when renderTimeSource=stopwatch\n");
            Scene active = SceneManager.GetActiveScene();
            if (active.path != ScenePath || active.isDirty) EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            // The quality level for the run; the Leaving phase puts the editor's own level back before the editor exits.
            SessionState.SetInt(KeyQualityOriginal, original);
            if (original != quality) QualitySettings.SetQualityLevel(quality, true);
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
            RestoreQuality();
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

    private static string Output => SessionState.GetString(KeyOutput, Path.Combine(Path.GetDirectoryName(Application.dataPath), "AAC_Out", "look"));
    private static string StatsPath => Path.Combine(Output, StatsFile);
    private static float Elapsed => (float)(EditorApplication.timeSinceStartup - SessionState.GetFloat(KeyStart, 0f));

    private static List<float> ParseHours(string hours)
    {
        var list = new List<float>();
        if (string.IsNullOrWhiteSpace(hours)) return list;
        foreach (string part in hours.Split(',', ';', ' '))
        {
            string text = part.Trim();
            if (text.Length == 0) continue;
            if (!float.TryParse(text, NumberStyles.Float, Inv, out float h) || h < 0f || h >= 24f)
                throw new ArgumentException("AAC_HOURS holds '" + text + "', not an hour 0..24");
            list.Add(h);
        }
        return list;
    }

    /// <summary>The file suffix of a city hour: 13 day, 18.75 golden, 20 dusk, 22 night, else h plus the hour (19.5: h19p5).</summary>
    private static string HourSuffix(float hour)
    {
        if (Mathf.Abs(hour - 13f) < 1e-3f) return "day";
        if (Mathf.Abs(hour - 18.75f) < 1e-3f) return "golden";
        if (Mathf.Abs(hour - 20f) < 1e-3f) return "dusk";
        if (Mathf.Abs(hour - 22f) < 1e-3f) return "night";
        return "h" + hour.ToString("0.##", Inv).Replace('.', 'p');
    }

    private static List<string> ExpectedFiles(string poses, string set, string hours)
    {
        var files = new List<string>();
        if (set == "city")
        {
            foreach (float h in ParseHours(hours))
                foreach (string shot in CityShots)
                    if (Wanted(shot, poses)) files.Add(shot + "_" + HourSuffix(h) + ".png");
            return files;
        }
        foreach (string time in new[] { "day", "night" })
            foreach (string shot in PassShots)
                if (Wanted(shot, poses)) files.Add(shot + "_" + time + ".png");
        foreach (string time in new[] { "night", "day" })
            foreach (string shot in CrashShots)
                if (Wanted(shot, poses)) files.Add(shot + "_" + time + ".png");
        return files;
    }

    private static bool Wanted(string shot, string poses)
    {
        if (string.IsNullOrWhiteSpace(poses)) return true;
        foreach (string part in poses.Split(',', ';', ' '))
        {
            string prefix = part.Trim();
            if (prefix.Length > 0 && shot.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static void RestoreQuality()
    {
        int original = SessionState.GetInt(KeyQualityOriginal, -1);
        if (original < 0) return;
        if (original < QualitySettings.names.Length && QualitySettings.GetQualityLevel() != original)
            QualitySettings.SetQualityLevel(original, true);
        SessionState.EraseInt(KeyQualityOriginal);
        Debug.Log(LogPrefix + "Editor quality level back to " + QualitySettings.GetQualityLevel() + " (" +
                  QualitySettings.names[QualitySettings.GetQualityLevel()] + ")");
    }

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
                RestoreQuality();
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
        RestoreQuality();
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
    private static string F2(float value) => value.ToString("0.00", Inv);
    private static string V(Vector3 v) => "(" + F(v.x) + ", " + F(v.y) + ", " + F(v.z) + ")";

    private static string PathOf(Transform t)
    {
        if (t == null) return "none";
        var sb = new StringBuilder(t.name);
        for (Transform p = t.parent; p != null; p = p.parent) sb.Insert(0, p.name + "/");
        return sb.ToString();
    }

    // ------------------------------------------------------------------ the run

    private sealed class Shots : IDisposable
    {
        private static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        // Poses (right-hand traffic). A: the avenue's eastbound inner lane; B: on the x=96 street, about 9 m short of the
        // north wall of South Apartments (z = -63); C: the crash start on the same lane.
        private static readonly Vector3 PoseA = new Vector3(-110f, 0f, 58.1f), HeadingA = Vector3.right;
        private static readonly Vector3 OncomingAt = new Vector3(-78f, 0f, 61.9f), OncomingHeading = Vector3.left;
        private static readonly Vector3 PoseB = new Vector3(94.1f, 0f, -52f), HeadingB = Vector3.back;
        private static readonly Vector3 PoseC = new Vector3(94.1f, 0f, -24f), HeadingC = Vector3.back;
        private const float CrashSpeed = 11.11f;      // 40 km/h
        // The pedals for the brake-light shot. The body must be dynamic for the car to read its pedals (FixedUpdate
        // skips a kinematic body), and a standing car with the engine running and only the brake pressed selects R
        // after 0.45 s (the arcade reverse); a touch of accelerator above that rule's 0.05 keeps it in D, held by the brake.
        private const float BrakeShotAccelerator = 0.06f;

        private readonly Stack<IEnumerator> stack = new Stack<IEnumerator>();
        private int lastFrame = -1;
        private bool passed = true;

        private readonly string output = Output;
        private readonly string poses = SessionState.GetString(KeyPoses, string.Empty);
        private readonly string set = SessionState.GetString(KeySet, "default");
        private readonly string hours = SessionState.GetString(KeyHours, string.Empty);
        private readonly string carKey = SessionState.GetString(KeyCar, "Tesla");
        private readonly string before = SessionState.GetString(KeyBefore, string.Empty);
        private readonly int quality = QualitySettings.GetQualityLevel();
        private readonly List<string> written = new List<string>();

        // Restored in Dispose.
        private readonly List<KeyValuePair<GameObject, bool>> hidden = new List<KeyValuePair<GameObject, bool>>();
        private readonly List<KeyValuePair<Behaviour, bool>> disabled = new List<KeyValuePair<Behaviour, bool>>();
        private readonly List<KeyValuePair<Rigidbody, bool>> bodies = new List<KeyValuePair<Rigidbody, bool>>();
        private readonly List<Transform> movedRoots = new List<Transform>();
        private readonly List<Vector3> movedPositions = new List<Vector3>();
        private readonly List<Quaternion> movedRotations = new List<Quaternion>();
        private GameObject crashWall;
        private Material crashWallMaterial;
        private RenderTexture target, small, statsTarget;
        private bool freeCamera;
        private Transform savedParent;
        private Vector3 savedLocalPosition;
        private Quaternion savedLocalRotation;
        private float savedFov;
        private bool worldWasEnabled = true;

        private TestDriveManager manager;
        private TestDriveVehicle car;
        private Camera view;
        private TestDriveDayNight world;
        private Transform lead, oncoming;
        private float hour = -1f;

        public bool Done { get; private set; }
        public bool Passed => passed;

        // Exceptions and errors anyone logs while the shots run: an exception fails the run, errors are only noted.
        private int exceptionCount, errorCount;
        private readonly List<string> exceptionSamples = new List<string>();
        private string firstError;

        public Shots()
        {
            Application.logMessageReceived += OnLog;
            stack.Push(Run());
        }

        private void OnLog(string message, string stackTrace, LogType type)
        {
            if (type == LogType.Exception)
            {
                exceptionCount++;
                if (exceptionSamples.Count < 3) exceptionSamples.Add(Clean(message) + " at " + Clean(FirstLine(stackTrace)));
            }
            else if (type == LogType.Error || type == LogType.Assert)
            {
                errorCount++;
                if (firstError == null) firstError = Clean(message);
            }
        }

        private static string FirstLine(string text)
        {
            if (string.IsNullOrEmpty(text)) return "?";
            int end = text.IndexOf('\n');
            return end < 0 ? text : text.Substring(0, end);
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
            while (stack.Count > 0) (stack.Pop() as IDisposable)?.Dispose();
            try { EndFreeCamera(); }
            catch (Exception exception) { Debug.LogException(exception); }
            if (manager != null) manager.enabled = true;
            if (car != null)
            {
                car.SetDriverInput(0f, 0f, 0f, false, false);
                if (car.Body != null) car.Body.isKinematic = false;
            }
            if (world != null) world.enabled = worldWasEnabled;
            for (int i = 0; i < movedRoots.Count; i++)
                if (movedRoots[i] != null) movedRoots[i].SetPositionAndRotation(movedPositions[i], movedRotations[i]);
            foreach (var item in bodies) if (item.Key != null) item.Key.isKinematic = item.Value;
            foreach (var item in disabled) if (item.Key != null) item.Key.enabled = item.Value;
            foreach (var item in hidden) if (item.Key != null) item.Key.SetActive(item.Value);
            movedRoots.Clear();
            bodies.Clear();
            disabled.Clear();
            hidden.Clear();
            if (crashWall != null) Object.Destroy(crashWall);
            if (crashWallMaterial != null) Object.Destroy(crashWallMaterial);
            Release(target);
            Release(small);
            Release(statsTarget);
            StopCounters();
            Physics.SyncTransforms();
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

        // ---------------------------------------------------------------- reflection (names P2 keeps)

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

        private int EntryIndex(string key, out string available)
        {
            available = string.Empty;
            var entries = typeof(TestDriveManager).GetField("entries", Private)?.GetValue(manager) as IList;
            if (entries == null) return -1;
            int found = -1;
            for (int i = 0; i < entries.Count; i++)
            {
                object profile = Member(entries[i], "profile");
                string k = Member(profile, "Key") as string;
                available += (available.Length > 0 ? ", " : "") + (k ?? "?");
                if (found < 0 && string.Equals(k, key, StringComparison.OrdinalIgnoreCase)) found = i;
            }
            return found;
        }

        /// <summary>The desktop seat's mouse look back to straight ahead (TestDrivePlayer seatYaw and seatPitch).</summary>
        private void ZeroSeatLook()
        {
            object player = typeof(TestDriveManager).GetField("player", Private)?.GetValue(manager);
            if (player == null) return;
            foreach (string name in new[] { "seatYaw", "seatPitch" })
            {
                FieldInfo field = player.GetType().GetField(name, Private);
                if (field != null && field.FieldType == typeof(float)) field.SetValue(player, 0f);
            }
        }

        private void SetHour(float value)
        {
            MethodInfo setter = typeof(TestDriveDayNight).GetMethod("SetHour", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(float) }, null);
            string how;
            if (setter != null)
            {
                setter.Invoke(world, new object[] { value });
                how = "SetHour";
            }
            else
            {
                FieldInfo field = typeof(TestDriveDayNight).GetField("<Hour>k__BackingField", Private);
                MethodInfo apply = typeof(TestDriveDayNight).GetMethod("Apply", Private, null, Type.EmptyTypes, null);
                if (field == null || apply == null) throw new InvalidOperationException("TestDriveDayNight has neither SetHour(float) nor the Hour backing field and Apply()");
                field.SetValue(world, value);
                apply.Invoke(world, null);
                how = "backing field and Apply";
            }
            // Freeze the clock; TestDriveNight keeps reading world.Daylight.
            world.enabled = false;
            hour = value;
            car.SetLights(world.IsNight);
            WriteLine("hour " + F(value) + " through " + how + ": daylight " + F(world.Daylight) + ", night " + world.IsNight +
                      ", headlights " + car.LightsOn + ", clock frozen");
        }

        // ---------------------------------------------------------------- the sequence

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
            WriteLine("quality level " + quality + " (" + QualitySettings.names[quality] + "), render pipeline " +
                      (QualitySettings.renderPipeline != null ? QualitySettings.renderPipeline.name :
                          UnityEngine.Rendering.GraphicsSettings.defaultRenderPipeline != null ? UnityEngine.Rendering.GraphicsSettings.defaultRenderPipeline.name : "built-in") +
                      ", graphics " + SystemInfo.graphicsDeviceType);

            int index = EntryIndex(carKey, out string available);
            if (index < 0)
            {
                Fail("no test drive entry with the profile Key '" + carKey + "' (entries: " + available + ")");
                yield break;
            }
            manager.Request(index);
            yield return WaitForState("Outside", 90f);
            if (State != "Outside")
            {
                Fail("the test drive did not reach the visitor standing outside the car (state " + State + ")");
                yield break;
            }
            yield return Wait(0.5f);
            StartPrivateCoroutine("EnterCar");
            yield return WaitForState("Seated", 30f);
            if (!manager.TryGetDrive(out car, out view, out bool xr))
            {
                Fail("the visitor is not seated (state " + State + ")");
                yield break;
            }
            world = typeof(TestDriveManager).GetField("world", Private)?.GetValue(manager) as TestDriveDayNight;
            if (world == null)
            {
                Fail("TestDriveManager has no time of day ('world')");
                yield break;
            }
            worldWasEnabled = world.enabled;
            WriteLine("seated in " + car.name + " (" + car.Profile.DisplayName + ", half length " + F(car.HalfLength) + " m, half width " +
                      F(car.HalfWidth) + " m), camera " + view.name + " (field of view " + F(view.fieldOfView) + ", far plane " +
                      F(view.farClipPlane) + " m), XR " + xr);
            yield return Wait(1.2f);

            Determinism();
            CreateTargets();
            StartCounters();

            bool city = set == "city";
            if (city)
                foreach (float h in ParseHours(hours))
                    yield return CityPass(HourSuffix(h), h);
            else
            {
                yield return Pass("day", DayHour);
                yield return Pass("night", NightHour);
            }
            bool side = !city && Wanted(CrashShots[0], poses), driver = !city && Wanted(CrashShots[1], poses);
            if (side || driver)
            {
                // The crash at night, then the same wreck by day (no repair).
                if (hour != NightHour)
                {
                    SetHour(NightHour);
                    yield return Wait(2.5f);
                }
                yield return Crash();
                if (side) yield return Shot(CrashShots[0] + "_night", CrashSideCamera);
                if (driver) yield return Shot(CrashShots[1] + "_night", null);
                SetHour(DayHour);
                yield return Wait(2.5f);
                if (side) yield return Shot(CrashShots[0] + "_day", CrashSideCamera);
                if (driver) yield return Shot(CrashShots[1] + "_day", null);
            }

            if (before.Length > 0) yield return Compare();

            List<string> expected = ExpectedFiles(poses, set, hours);
            int missing = 0;
            foreach (string file in expected)
            {
                if (File.Exists(Path.Combine(output, file))) continue;
                missing++;
                Fail("shot missing: " + file);
            }
            WriteLine("FILES " + (expected.Count - missing) + " of " + expected.Count + " written to " + output);
            if (errorCount > 0) WriteLine("NOTE " + errorCount + " errors logged during the shots; the first: " + firstError);
            if (exceptionCount > 0)
                Fail(exceptionCount + " exceptions logged during the shots; the first: " + string.Join(" | ", exceptionSamples));
        }

        /// <summary>The 01..07 shots at one time of day.</summary>
        private IEnumerator Pass(string time, float atHour)
        {
            bool any = false;
            foreach (string shot in PassShots) any |= Wanted(shot, poses);
            if (!any) yield break;
            SetHour(atHour);
            PlaceCar(PoseA, HeadingA);
            yield return Settle();
            yield return Wait(2.5f);

            if (Wanted("01_driver", poses))
            {
                yield return Shot("01_driver_" + time, null);
                if (time == "night") yield return MeasureGc("01_driver_night");
            }
            if (Wanted("02_chase", poses)) yield return Shot("02_chase_" + time, ChaseCamera);
            if (Wanted("03_intersection", poses))
                yield return Shot("03_intersection_" + time, Fixed(new Vector3(-84f, 3.2f, -104f), new Vector3(-96f, 0f, -118f)));
            if (Wanted("04_street", poses))
                yield return Shot("04_street_" + time, Fixed(new Vector3(128f, 1.65f, 55.6f), new Vector3(175f, 7f, 72f)));
            if (Wanted("05_park", poses))
                yield return Shot("05_park_" + time, Fixed(new Vector3(-24f, 1.7f, -58.5f), new Vector3(4f, 0.6f, -73f)));
            if (Wanted("06_rear_tail", poses)) yield return Shot("06_rear_tail_" + time, RearCamera);
            if (Wanted("06_rear_brake", poses)) yield return Shot("06_rear_brake_" + time, RearCamera, true);
            if (Wanted("07_headlights", poses))
            {
                PlaceCar(PoseB, HeadingB);
                yield return Settle();
                yield return Shot("07_headlights_" + time, HeadlightCamera);
            }
        }

        // City poses (AAC_SET=city). 09: the avenue's eastbound inner lane between the new blocks; 13: Ocean Drive.
        private static readonly Vector3 PoseAvenue = new Vector3(165f, 0f, 58.1f), PoseOcean = new Vector3(-40f, 0f, -119.9f);
        private const float OncomingAhead = 32f, AvenueOncomingZ = 61.9f, OceanOncomingZ = -116.1f;

        /// <summary>The city shots 09..16 at one hour: the free cameras with the car at pose A, then the two seat views.</summary>
        private IEnumerator CityPass(string suffix, float atHour)
        {
            bool any = false;
            foreach (string shot in CityShots) any |= Wanted(shot, poses);
            if (!any) yield break;
            SetHour(atHour);
            PlaceCar(PoseA, HeadingA);
            Restage(lead, PoseA + HeadingA * (car.HalfLength + 12.5f), HeadingA);
            Restage(oncoming, OncomingAt, OncomingHeading);
            yield return Settle();
            yield return Wait(2.5f);
            if (Wanted("10_facade", poses))
                yield return Shot("10_facade_" + suffix, Fixed(new Vector3(176f, 1.7f, 58f), new Vector3(196f, 9f, 74f)));
            if (Wanted("11_shopfront", poses))
                yield return Shot("11_shopfront_" + suffix, Fixed(new Vector3(108f, 1.7f, 39f), new Vector3(124f, 7f, 37f)));
            if (Wanted("12_roofs", poses))
                yield return Shot("12_roofs_" + suffix, Fixed(new Vector3(186f, 34f, 34f), new Vector3(226f, 14f, 84f)));
            if (Wanted("14_junction_high", poses))
                yield return Shot("14_junction_high_" + suffix, Fixed(new Vector3(84f, 9f, 48f), new Vector3(96f, 0f, 60f)));
            if (Wanted("15_vista", poses))
                yield return Shot("15_vista_" + suffix, Fixed(new Vector3(230f, 1.6f, 57.5f), new Vector3(420f, 6f, 60f)));
            if (Wanted("16_north_wide", poses))
                yield return Shot("16_north_wide_" + suffix, Fixed(new Vector3(40f, 24f, 40f), new Vector3(130f, 12f, 190f)));
            if (Wanted("09_avenue_seat", poses))
            {
                PlaceCar(PoseAvenue, Vector3.right);
                Restage(lead, PoseAvenue + Vector3.right * (car.HalfLength + 12.5f), Vector3.right);
                Restage(oncoming, new Vector3(PoseAvenue.x + OncomingAhead, 0f, AvenueOncomingZ), Vector3.left);
                yield return Settle();
                yield return Wait(1f);
                yield return Shot("09_avenue_seat_" + suffix, null);
            }
            if (Wanted("13_ocean_seat", poses))
            {
                Vector3 at = OnAsphalt(PoseOcean);
                PlaceCar(at, Vector3.right);
                Restage(lead, at + Vector3.right * (car.HalfLength + 12.5f), Vector3.right);
                Restage(oncoming, new Vector3(at.x + OncomingAhead, 0f, OceanOncomingZ), Vector3.left);
                yield return Settle();
                yield return Wait(1f);
                yield return Shot("13_ocean_seat_" + suffix, null);
            }
            WriteLine("city pass " + suffix + " (hour " + F(atHour) + ") done; lead " + Describe(lead) + ", oncoming " + Describe(oncoming));
        }

        /// <summary>The pose moved along z in 0.5 m steps (up to 2 m either way) until the ground under it is asphalt.</summary>
        private Vector3 OnAsphalt(Vector3 at)
        {
            string first = null;
            for (int step = 0; step <= 8; step++)
            {
                float dz = (step + 1) / 2 * 0.5f * (step % 2 == 1 ? 1f : -1f);
                Vector3 p = new Vector3(at.x, 0f, at.z + dz);
                GroundY(p.x, p.z, null, out string what);
                if (first == null) first = what;
                if (what.IndexOf("Asphalt", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    WriteLine("ocean seat pose " + V(p) + " on '" + what + "'" + (step > 0 ? " (moved " + F(dz) + " m in z from '" + first + "')" : ""));
                    return p;
                }
            }
            WriteLine("NOTE ocean seat pose " + V(at) + " found no asphalt within 2 m (ground '" + first + "'); kept");
            return at;
        }

        /// <summary>A staged traffic car moved to another pose (its first position is already recorded for Dispose).</summary>
        private void Restage(Transform t, Vector3 at, Vector3 heading)
        {
            if (t == null) return;
            float offset = Mathf.Clamp(t.position.y - GroundY(t.position.x, t.position.z, t, out _), -0.5f, 1f);
            at.y = GroundY(at.x, at.z, t, out _) + offset;
            t.SetPositionAndRotation(at, Quaternion.LookRotation(heading, Vector3.up));
            Rigidbody body = t.GetComponent<Rigidbody>();
            if (body != null)
            {
                body.position = at;
                body.rotation = t.rotation;
            }
            Physics.SyncTransforms();
        }

        private delegate void CameraPose(out Vector3 position, out Vector3 lookAt);

        private static CameraPose Fixed(Vector3 position, Vector3 lookAt) => (out Vector3 p, out Vector3 l) => { p = position; l = lookAt; };

        private Vector3 Flat(Vector3 v)
        {
            v.y = 0f;
            return v.sqrMagnitude > 1e-6f ? v.normalized : Vector3.forward;
        }

        private void ChaseCamera(out Vector3 position, out Vector3 lookAt)
        {
            Vector3 fwd = Flat(car.transform.forward);
            position = car.transform.position - fwd * (car.HalfLength + 4.2f) + Vector3.up * 2.1f;
            lookAt = car.transform.position + Vector3.up * 1.1f + fwd * 2f;
        }

        private void RearCamera(out Vector3 position, out Vector3 lookAt)
        {
            position = car.transform.TransformPoint(new Vector3(-0.6f, 1.0f, -(car.HalfLength + 2.6f)));
            lookAt = car.transform.TransformPoint(new Vector3(0f, 0.85f, -car.HalfLength));
        }

        private void HeadlightCamera(out Vector3 position, out Vector3 lookAt)
        {
            position = car.transform.TransformPoint(new Vector3(-1.8f, 2.4f, -6.0f));
            lookAt = car.transform.TransformPoint(new Vector3(0f, 0.8f, 9.0f));
        }

        private void CrashSideCamera(out Vector3 position, out Vector3 lookAt)
        {
            position = car.transform.TransformPoint(new Vector3(3.6f, 1.5f, car.HalfLength * 0.4f));
            lookAt = car.transform.TransformPoint(new Vector3(0f, 0.6f, car.HalfLength - 0.2f));
        }

        /// <summary>One shot: the seat camera as it is (pose null) or the free camera at a pose; then its statistics.</summary>
        private IEnumerator Shot(string name, CameraPose pose, bool brake = false)
        {
            Action hold = null;
            if (pose == null)
            {
                EndFreeCamera();
                manager.enabled = true;
                ZeroSeatLook();
            }
            else
            {
                pose(out Vector3 position, out Vector3 lookAt);
                BeginFreeCamera(position, lookAt);
            }
            if (brake)
            {
                // The brake held with the engine running in D, the body dynamic so the car reads its pedals.
                car.StartEngine();
                car.SetSelector(TestDriveVehicle.Selector.D);
                car.Body.isKinematic = false;
                hold = () => car.SetDriverInput(BrakeShotAccelerator, 1f, 0f, false, false);
            }
            yield return Wait(1.5f, hold);
            if (brake)
                WriteLine("brake hold: brake pedal " + F(car.BrakePedal) + ", selector " + car.CurrentSelector + ", engine running " +
                          car.EngineRunning + ", speed " + F(car.SpeedKmh) + " km/h, lights " + car.LightsOn);
            hold?.Invoke();
            Shoot(name + ".png");
            yield return Stats(name, hold);
            if (brake)
            {
                car.SetDriverInput(0f, 0f, 0f, false, false);
                car.Body.linearVelocity = Vector3.zero;
                car.Body.angularVelocity = Vector3.zero;
                car.Body.isKinematic = true;
            }
            if (pose != null) EndFreeCamera();
        }

        private void BeginFreeCamera(Vector3 position, Vector3 lookAt)
        {
            // The manager off, so the desktop seat (TestDrivePlayer.UpdateDesktopSeat) cannot move the camera back.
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
            view.fieldOfView = 60f;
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

        // ---------------------------------------------------------------- the street held still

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

        /// <summary>A traffic car built from one of the showroom models (M4, Tesla, E30): by its own name, or the name of
        /// its model within the first three levels (the scene's agents are called 'Traffic Vehicle N').</summary>
        private static bool IsShowroomModel(Transform t, int depth = 0)
        {
            string n = t.name;
            if (n.IndexOf("M4", StringComparison.Ordinal) >= 0 || n.IndexOf("Tesla", StringComparison.Ordinal) >= 0 ||
                n.IndexOf("E30", StringComparison.Ordinal) >= 0) return true;
            if (depth >= 3) return false;
            for (int i = 0; i < t.childCount; i++)
                if (IsShowroomModel(t.GetChild(i), depth + 1)) return true;
            return false;
        }

        private void Determinism()
        {
            int people = 0;
            foreach (ExteriorPedestrianAgent agent in Object.FindObjectsByType<ExteriorPedestrianAgent>(FindObjectsSortMode.None))
            {
                Hide(agent.gameObject);
                people++;
            }
            foreach (ExteriorCyclistAgent agent in Object.FindObjectsByType<ExteriorCyclistAgent>(FindObjectsSortMode.None))
            {
                Hide(agent.gameObject);
                people++;
            }
            var roots = new List<string>();
            foreach (string name in new[] { "Street Life", "Shoppers", "Birds" })
            {
                GameObject root = GameObject.Find(name);
                if (root == null) continue;
                Hide(root);
                roots.Add(name);
            }
            int signals = 0;
            foreach (ExteriorTrafficSignal signal in Object.FindObjectsByType<ExteriorTrafficSignal>(FindObjectsSortMode.None))
            {
                Disable(signal);
                signals++;
            }
            // The kerbside errands would move a traffic car out of its agent's hands.
            foreach (MonoBehaviour behaviour in Object.FindObjectsByType<MonoBehaviour>(FindObjectsSortMode.None))
                if (behaviour != null && behaviour.GetType().Name == "TestDriveCurbStops") Disable(behaviour);

            var agents = new List<ExteriorTrafficCarAgent>();
            foreach (ExteriorTrafficCarAgent agent in Object.FindObjectsByType<ExteriorTrafficCarAgent>(FindObjectsSortMode.None))
                if (agent.isActiveAndEnabled) agents.Add(agent);
            agents.Sort((a, b) => string.CompareOrdinal(PathOf(a.transform), PathOf(b.transform)));
            ExteriorTrafficCarAgent leadAgent = null, oncomingAgent = null;
            foreach (ExteriorTrafficCarAgent agent in agents)
            {
                if (!IsShowroomModel(agent.transform)) continue;
                if (leadAgent == null) leadAgent = agent;
                else if (oncomingAgent == null) oncomingAgent = agent;
            }
            foreach (ExteriorTrafficCarAgent agent in agents)
            {
                if (leadAgent == null) leadAgent = agent;
                else if (oncomingAgent == null && agent != leadAgent) oncomingAgent = agent;
            }
            int others = 0;
            foreach (ExteriorTrafficCarAgent agent in agents)
            {
                if (agent == leadAgent || agent == oncomingAgent) continue;
                Hide(agent.gameObject);
                others++;
            }
            lead = Stage(leadAgent, PoseA + HeadingA * (car.HalfLength + 12.5f), HeadingA);
            oncoming = Stage(oncomingAgent, OncomingAt, OncomingHeading);
            Physics.SyncTransforms();
            WriteLine("street held still: " + people + " pedestrians and cyclists hidden, roots hidden [" + string.Join(", ", roots) + "], " +
                      signals + " signals frozen, " + others + " traffic cars hidden; lead " + Describe(lead) + ", oncoming " + Describe(oncoming));
        }

        private string Describe(Transform t) => t == null ? "none" : "'" + t.name + "' at " + V(t.position) + " heading " + V(Flat(t.forward));

        private Transform Stage(ExteriorTrafficCarAgent agent, Vector3 at, Vector3 heading)
        {
            if (agent == null) return null;
            Transform t = agent.transform;
            movedRoots.Add(t);
            movedPositions.Add(t.position);
            movedRotations.Add(t.rotation);
            Disable(agent);
            Rigidbody body = t.GetComponent<Rigidbody>();
            if (body != null)
            {
                bodies.Add(new KeyValuePair<Rigidbody, bool>(body, body.isKinematic));
                body.isKinematic = true;
            }
            // Keep the car's own height above the ground it stands on.
            float offset = Mathf.Clamp(t.position.y - GroundY(t.position.x, t.position.z, t, out _), -0.5f, 1f);
            at.y = GroundY(at.x, at.z, t, out _) + offset;
            t.SetPositionAndRotation(at, Quaternion.LookRotation(heading, Vector3.up));
            if (body != null)
            {
                body.position = at;
                body.rotation = t.rotation;
            }
            return t;
        }

        private bool Skip(Collider c, Transform also)
        {
            Transform t = c.transform;
            return (car != null && t.IsChildOf(car.transform)) || (lead != null && t.IsChildOf(lead)) ||
                   (oncoming != null && t.IsChildOf(oncoming)) || (also != null && t.IsChildOf(also)) ||
                   (crashWall != null && t.IsChildOf(crashWall.transform));
        }

        /// <summary>The ground under (x, z): the first collider below 8 m that is not one of the cars.</summary>
        private float GroundY(float x, float z, Transform also, out string what)
        {
            RaycastHit[] hits = Physics.RaycastAll(new Vector3(x, 8f, z), Vector3.down, 30f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
            foreach (RaycastHit hit in hits)
            {
                // Nothing a car stands on is 2 m up (a canopy or a branch over the road is not the ground).
                if (Skip(hit.collider, also) || hit.point.y > 2f) continue;
                what = hit.collider.name;
                return hit.point.y;
            }
            what = "nothing (y 0)";
            return 0f;
        }

        private void PlaceCar(Vector3 at, Vector3 heading)
        {
            at.y = GroundY(at.x, at.z, null, out string ground) + 0.04f;
            car.Park(at, Quaternion.LookRotation(heading, Vector3.up));
            car.SetLights(world.IsNight);
            Physics.SyncTransforms();
            WriteLine("car parked at " + V(at) + " heading " + V(heading) + " on " + ground);
        }

        /// <summary>A second on its wheels (dynamic, in P) so the suspension settles, then held kinematic.</summary>
        private IEnumerator Settle()
        {
            yield return Wait(1f);
            car.Body.isKinematic = true;
            car.SetLights(world.IsNight);
        }

        // ---------------------------------------------------------------- the crash

        private IEnumerator Crash()
        {
            PlaceCar(PoseC, HeadingC);
            yield return Settle();
            Vector3 heading = Flat(car.transform.forward);
            Vector3 origin = car.transform.position + Vector3.up * 0.8f;
            Vector3 half = new Vector3(car.HalfWidth * 0.9f, 0.4f, 0.1f);
            RaycastHit[] hits = Physics.BoxCastAll(origin, half, heading, Quaternion.LookRotation(heading, Vector3.up), 45f,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
            RaycastHit? first = null;
            foreach (RaycastHit hit in hits)
            {
                if (Skip(hit.collider, null)) continue;
                if (hit.distance <= 0f)
                {
                    WriteLine("CRASH box cast starts inside " + PathOf(hit.collider.transform) + " (ignored)");
                    continue;
                }
                first = hit;
                break;
            }
            string obstacle = "nothing";
            if (first.HasValue)
            {
                Collider c = first.Value.collider;
                obstacle = PathOf(c.transform);
                WriteLine("CRASH first collider ahead: " + obstacle + " at " + F(first.Value.distance) + " m, point " + V(first.Value.point) +
                          ", bounds size " + V(c.bounds.size));
            }
            else WriteLine("CRASH nothing within 45 m ahead");
            if (!first.HasValue || first.Value.collider.bounds.size.y <= 3f)
            {
                Vector3 at = car.transform.position + heading * 22f;
                at.y = GroundY(at.x, at.z, null, out _) + 1.5f;
                crashWall = GameObject.CreatePrimitive(PrimitiveType.Cube);
                crashWall.name = "AAC Crash Wall";
                crashWall.transform.SetPositionAndRotation(at, Quaternion.LookRotation(heading, Vector3.up));
                crashWall.transform.localScale = new Vector3(8f, 3f, 0.6f);
                Shader lit = Shader.Find("Universal Render Pipeline/Lit");
                if (lit != null)
                {
                    crashWallMaterial = new Material(lit) { name = "AAC Crash Wall" };
                    crashWallMaterial.SetColor("_BaseColor", new Color(0.55f, 0.55f, 0.53f));
                    crashWall.GetComponent<MeshRenderer>().sharedMaterial = crashWallMaterial;
                }
                Physics.SyncTransforms();
                obstacle = "AAC Crash Wall";
                WriteLine("CRASH fallback wall 'AAC Crash Wall' 8 x 3 x 0.6 m placed 22 m ahead at " + V(at));
            }

            // Launch at 40 km/h, in N with the engine on, no pedals.
            car.Body.isKinematic = false;
            car.StartEngine();
            car.SetSelector(TestDriveVehicle.Selector.N);
            car.SetDriverInput(0f, 0f, 0f, false, false);
            car.Body.linearVelocity = heading * CrashSpeed;
            car.Body.angularVelocity = Vector3.zero;
            Vector3 start = car.transform.position;
            float launchFixed = Time.fixedTime, lastFixed = Time.fixedTime, launchSpeed = -1f;
            var times = new List<float>(2048);
            var speeds = new List<float>(2048);
            float impact = -1f, impactSpeedBefore = 0f, impactSpeedAfter = 0f, peak = 0f, peakAt = -1f, settleEnd = 0f;
            Vector3 impactPosition = Vector3.zero;
            float give = Time.realtimeSinceStartup + 60f, end = Time.time + 12f;
            while (Time.time < end && Time.realtimeSinceStartup < give)
            {
                yield return null;
                car.SetDriverInput(0f, 0f, 0f, false, false);
                if (Time.fixedTime == lastFixed) continue;
                lastFixed = Time.fixedTime;
                float t = Time.fixedTime - launchFixed;
                float v = car.Body.linearVelocity.magnitude;
                if (launchSpeed < 0f) launchSpeed = v;
                if (speeds.Count > 0)
                {
                    float dt = t - times[times.Count - 1];
                    if (dt > 0f)
                    {
                        float decel = (speeds[speeds.Count - 1] - v) / dt;
                        if (decel > peak) { peak = decel; peakAt = t; }
                    }
                }
                times.Add(t);
                speeds.Add(v);
                if (impact < 0f)
                {
                    float recent = v;
                    for (int k = times.Count - 1; k >= 0 && t - times[k] <= 0.1f + 1e-4f; k--) recent = Mathf.Max(recent, speeds[k]);
                    if (recent - v > 3f)
                    {
                        impact = t;
                        impactSpeedBefore = recent;
                        impactSpeedAfter = v;
                        impactPosition = car.transform.position;
                        settleEnd = Time.time + 1.5f;
                    }
                }
                else if (Time.time >= settleEnd) break;
            }
            if (impact >= 0f && Time.time < settleEnd) yield return Wait(settleEnd - Time.time);

            // What the nose touches now.
            var touching = new List<string>();
            Vector3 nose = car.transform.TransformPoint(new Vector3(0f, 0.7f, car.HalfLength + 0.25f));
            foreach (Collider c in Physics.OverlapSphere(nose, 0.9f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                if (!Skip(c, null) && touching.Count < 4) touching.Add(PathOf(c.transform));
            float finalSpeed = car.Body.linearVelocity.magnitude;
            car.Body.isKinematic = true;
            car.SetDriverInput(0f, 0f, 0f, false, false);
            Physics.SyncTransforms();

            WriteLine("CRASH launch " + F(CrashSpeed * 3.6f) + " km/h set, " + F(launchSpeed * 3.6f) + " km/h at the first step, from " + V(start) +
                      " heading " + V(heading) + ", obstacle " + obstacle);
            if (impact >= 0f)
                WriteLine("CRASH impact at " + F(impact) + " s after launch, " + F(Vector3.Distance(start, impactPosition)) + " m travelled, speed " +
                          F(impactSpeedBefore * 3.6f) + " -> " + F(impactSpeedAfter * 3.6f) + " km/h within 0.1 s; peak deceleration " + F(peak) +
                          " m/s2 (" + F(peak / 9.81f) + " g) at " + F(peakAt) + " s");
            else
                WriteLine("CRASH no impact detected (no drop of more than 3 m/s within 0.1 s) in " + F(times.Count > 0 ? times[times.Count - 1] : 0f) +
                          " s; peak deceleration " + F(peak) + " m/s2");
            WriteLine("CRASH final position " + V(car.transform.position) + ", heading " + V(Flat(car.transform.forward)) + ", tilt " +
                      F(Vector3.Angle(car.transform.up, Vector3.up)) + " deg, speed " + F(finalSpeed * 3.6f) + " km/h, nose touching [" +
                      string.Join(", ", touching) + "]");
        }

        // ---------------------------------------------------------------- capture and statistics

        private void CreateTargets()
        {
            target = new RenderTexture(ShotWidth * Supersample, ShotHeight * Supersample, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
            {
                name = "Test Drive Look Shot",
                antiAliasing = ShotMsaa,
                filterMode = FilterMode.Bilinear
            };
            target.Create();
            small = new RenderTexture(ShotWidth, ShotHeight, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
            {
                name = "Test Drive Look Shot Resolved",
                antiAliasing = 1
            };
            small.Create();
            statsTarget = new RenderTexture(ShotWidth, ShotHeight, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
            {
                name = "Test Drive Look Stats",
                antiAliasing = 1
            };
            statsTarget.Create();
        }

        private void RenderInto(RenderTexture texture)
        {
            RenderTexture previousTarget = view.targetTexture;
            view.targetTexture = texture;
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
        }

        /// <summary>The camera rendered at 3840 x 2160 with 4x MSAA, filtered down to 1920 x 1080 and written as PNG.</summary>
        private void Shoot(string file)
        {
            RenderInto(target);
            Graphics.Blit(target, small);
            RenderTexture previous = RenderTexture.active;
            RenderTexture.active = small;
            var image = new Texture2D(ShotWidth, ShotHeight, TextureFormat.RGB24, false);
            image.ReadPixels(new Rect(0f, 0f, ShotWidth, ShotHeight), 0, 0, false);
            image.Apply(false);
            RenderTexture.active = previous;
            Color32[] pixels = image.GetPixels32();
            double sum = 0;
            for (int i = 0; i < pixels.Length; i++) sum += 0.2126 * pixels[i].r + 0.7152 * pixels[i].g + 0.0722 * pixels[i].b;
            float luminance = (float)(sum / (pixels.Length * 255.0));
            Luma(file, pixels);
            File.WriteAllBytes(Path.Combine(output, file), image.EncodeToPNG());
            Object.Destroy(image);
            written.Add(file);
            Transform t = view.transform;
            WriteLine("shot " + file + ": camera " + (freeCamera ? "free" : "seat") + " at " + V(t.position) + " looking " + V(t.forward) +
                      ", field of view " + F(view.fieldOfView) + ", mean luminance " + luminance.ToString("0.0000", Inv));
            if (luminance < 0.01f) Fail("black frame " + file + " (mean luminance " + luminance.ToString("0.0000", Inv) + ")");
        }

        private static float[] srgbToLinear;

        /// <summary>LUMA line: p5, p50 and p95 of the linear Rec.709 luminance (the PNG's sRGB values decoded).</summary>
        private static void Luma(string file, Color32[] pixels)
        {
            if (srgbToLinear == null)
            {
                srgbToLinear = new float[256];
                for (int i = 0; i < 256; i++)
                {
                    float c = i / 255f;
                    srgbToLinear[i] = c <= 0.04045f ? c / 12.92f : Mathf.Pow((c + 0.055f) / 1.055f, 2.4f);
                }
            }
            const int Bins = 8192;
            var histogram = new int[Bins];
            for (int i = 0; i < pixels.Length; i++)
            {
                Color32 p = pixels[i];
                float y = 0.2126f * srgbToLinear[p.r] + 0.7152f * srgbToLinear[p.g] + 0.0722f * srgbToLinear[p.b];
                histogram[Mathf.Clamp((int)(y * (Bins - 1) + 0.5f), 0, Bins - 1)]++;
            }
            float Percentile(float q)
            {
                long want = (long)Math.Ceiling(q * pixels.Length), seen = 0;
                for (int b = 0; b < Bins; b++)
                {
                    seen += histogram[b];
                    if (seen >= want) return b / (float)(Bins - 1);
                }
                return 1f;
            }
            WriteLine("LUMA " + Path.GetFileNameWithoutExtension(file) + " p5=" + Percentile(0.05f).ToString("0.0000", Inv) + " p50=" +
                      Percentile(0.5f).ToString("0.0000", Inv) + " p95=" + Percentile(0.95f).ToString("0.0000", Inv));
        }

        // Render counters: UnityStats first, then the profiler's render counters. In batch mode both read 0 on every frame
        // (only the Game view collects them; enabling the profiler does not help), so there the counters are written as
        // 'na' and the scene-side estimate (the *Est fields, see Estimate) is what before/after comparisons use.
        private static readonly string[] CounterNames = { "Batches Count", "SetPass Calls Count", "Triangles Count", "Vertices Count", "Shadow Casters Count" };
        private ProfilerRecorder[] counters;

        private void StartCounters()
        {
            counters = new ProfilerRecorder[CounterNames.Length];
            for (int i = 0; i < CounterNames.Length; i++) counters[i] = ProfilerRecorder.StartNew(ProfilerCategory.Render, CounterNames[i]);
        }

        private void StopCounters()
        {
            if (counters == null) return;
            for (int i = 0; i < counters.Length; i++) counters[i].Dispose();
            counters = null;
        }

        private long Counter(int index) => counters != null && counters[index].Valid ? counters[index].LastValue : -1;

        /// <summary>30 frames, each with one render of the camera at 1920 x 1080 (no MSAA): per frame batches, SetPass
        /// calls, triangles, vertices and shadow casters (medians; 'na' when no counter source works, as in batch mode),
        /// the render time (UnityStats.renderTime, or the wall time of the Camera.Render call; mean), the scene-side
        /// estimate of what the camera draws, then the enabled lights and the playing particle systems.</summary>
        private IEnumerator Stats(string shot, Action perFrame)
        {
            const int Frames = 30;
            var editor = new List<long>[CounterNames.Length];
            var profiler = new List<long>[CounterNames.Length];
            for (int k = 0; k < CounterNames.Length; k++)
            {
                editor[k] = new List<long>(Frames);
                profiler[k] = new List<long>(Frames);
            }
            double renderMs = 0, statsRenderMs = 0;
            var watch = new System.Diagnostics.Stopwatch();
            for (int i = 0; i <= Frames; i++)
            {
                yield return null;
                perFrame?.Invoke();
                if (i > 0)
                {
                    // The frame that just ended held exactly one render of the camera.
                    editor[0].Add(UnityStats.batches);
                    editor[1].Add(UnityStats.setPassCalls);
                    editor[2].Add(UnityStats.triangles);
                    editor[3].Add(UnityStats.vertices);
                    editor[4].Add(UnityStats.shadowCasters);
                    statsRenderMs += UnityStats.renderTime * 1000.0;
                    for (int k = 0; k < CounterNames.Length; k++) profiler[k].Add(Counter(k));
                }
                if (i < Frames)
                {
                    watch.Restart();
                    RenderInto(statsTarget);
                    watch.Stop();
                    renderMs += watch.Elapsed.TotalMilliseconds;
                }
            }
            string source;
            List<long>[] values;
            if (Median(editor[0]) > 0)
            {
                source = "UnityStats";
                values = editor;
            }
            else if (Median(profiler[0]) > 0)
            {
                source = "ProfilerRecorder";
                values = profiler;
            }
            else
            {
                source = "unavailable";
                values = null;
            }
            string Count(int k) => values != null ? Median(values[k]).ToString(Inv) : "na";
            bool statsTime = statsRenderMs > 0.0;
            float meanRenderMs = (float)((statsTime ? statsRenderMs : renderMs) / Frames);
            Estimate est = EstimateView();
            int directional = 0, point = 0, spot = 0, area = 0, shadowed = 0;
            foreach (Light l in Object.FindObjectsByType<Light>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (!l.isActiveAndEnabled) continue;
                switch (l.type)
                {
                    case LightType.Directional: directional++; break;
                    case LightType.Point: point++; break;
                    case LightType.Spot: spot++; break;
                    default: area++; break;
                }
                if (l.shadows != LightShadows.None) shadowed++;
            }
            int particles = 0;
            foreach (ParticleSystem ps in Object.FindObjectsByType<ParticleSystem>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                if (ps.isPlaying) particles++;
            WriteLine("STATS " + shot + " quality=" + quality + " " + QualitySettings.names[quality].Replace(' ', '_') + " hour=" + F(hour) +
                      " batches=" + Count(0) + " setpass=" + Count(1) + " triangles=" + Count(2) + " vertices=" + Count(3) +
                      " shadowCasters=" + Count(4) + " counters=" + source +
                      " renderTimeMs=" + F2(meanRenderMs) + " renderTimeSource=" + (statsTime ? "UnityStats" : "stopwatch") +
                      " renderersEst=" + est.Renderers + " drawsEst=" + est.Draws + " batchesEst=" + est.Batches +
                      " trianglesEst=" + est.Triangles.ToString(Inv) + " verticesEst=" + est.Vertices.ToString(Inv) +
                      " shadowCastersEst=" + est.ShadowCasters +
                      " lights=" + (directional + point + spot + area) + " directional=" + directional + " point=" + point + " spot=" + spot +
                      " other=" + area + " shadowed=" + shadowed + " particlesPlaying=" + particles);
            if (est.Parts != null && est.Parts.Count > 0)
            {
                var parts = new List<KeyValuePair<string, long[]>>(est.Parts);
                parts.Sort((a, b) => b.Value[0].CompareTo(a.Value[0]));
                var line = new StringBuilder("PARTS " + shot);
                foreach (KeyValuePair<string, long[]> pair in parts)
                    line.Append(' ').Append(pair.Key.Replace(' ', '_')).Append('=').Append(pair.Value[0].ToString(Inv)).Append('/').Append(pair.Value[1].ToString(Inv));
                WriteLine(line.ToString());
            }
        }

        /// <summary>The part of the city a renderer belongs to, for the PARTS line: the lanterns, the facade kit's
        /// modules (Aurelle/Kit Lit), the city expansion's top-level groups (New Blocks, Skyline and Backdrop, ...), the
        /// scene's exterior, or the top-level object.</summary>
        private static string PartOf(Renderer r, Material material)
        {
            if (material != null && material.shader != null && material.shader.name == "Aurelle/Kit Lit") return "kit";
            Transform t = r.transform;
            for (Transform a = t; a != null; a = a.parent)
            {
                if (a.name.StartsWith("Warm LED Street Lantern", StringComparison.Ordinal)) return "lanterns";
                Transform parent = a.parent;
                if (parent == null) return a.name;
                if (parent.name == "City Expansion") return a.name;
                if (parent.name == "Exterior Environment") return "Exterior Environment";
            }
            return "other";
        }

        // ---------------------------------------------------------------- the scene-side estimate

        private struct Estimate
        {
            public int Renderers, Draws, Batches, ShadowCasters;
            public long Triangles, Vertices;
            public Dictionary<string, long[]> Parts;   // part -> { triangles, batches }
        }

        /// <summary>
        /// What the camera draws, counted from the scene (batch mode has no render counters). A renderer counts when it
        /// is enabled and active, not shadows-only, on a layer of the culling mask, within the layer cull distance,
        /// inside the frustum (16:9) and, in a LOD group, in the level the group shows for this camera (size, distance,
        /// field of view, LOD bias and maximum LOD level). drawsEst: one per material slot; batchesEst: the same, with
        /// the slots of a static batch that share combined mesh and material counted once; trianglesEst and verticesEst:
        /// the index and vertex ranges of the drawn sub-meshes. shadowCastersEst: renderers that cast shadows (any
        /// layer, LOD level as above, frustum ignored) within the shadow distance of the camera. Main view only: no
        /// depth, shadow or post passes; meant for before/after comparisons, not as an absolute GPU cost.
        /// </summary>
        private Estimate EstimateView()
        {
            var result = new Estimate { Parts = new Dictionary<string, long[]>() };
            Camera cam = view;
            Transform eye = cam.transform;
            Vector3 eyePosition = eye.position;
            cam.aspect = (float)ShotWidth / ShotHeight;
            Plane[] planes;
            try { planes = GeometryUtility.CalculateFrustumPlanes(cam); }
            finally { cam.ResetAspect(); }
            float[] layerCull = cam.layerCullDistances;
            bool spherical = cam.layerCullSpherical;
            float shadowDistance = ShadowDistance();
            float lodBias = QualitySettings.lodBias;
            int maxLod = QualitySettings.maximumLODLevel;
            float tanHalf = Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad);

            var lodHidden = new HashSet<Renderer>();
            foreach (LODGroup group in Object.FindObjectsByType<LODGroup>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (!group.enabled) continue;
                LOD[] lods = group.GetLODs();
                if (lods.Length == 0) continue;
                Transform t = group.transform;
                Vector3 s = t.lossyScale;
                float size = group.size * Mathf.Max(Mathf.Abs(s.x), Mathf.Max(Mathf.Abs(s.y), Mathf.Abs(s.z)));
                float distance = Mathf.Max(Vector3.Distance(t.TransformPoint(group.localReferencePoint), eyePosition), 1e-4f);
                float relative = (cam.orthographic ? size * 0.5f / cam.orthographicSize : size * 0.5f / (distance * tanHalf)) * lodBias;
                int shown = -1;
                for (int i = 0; i < lods.Length; i++)
                    if (relative >= lods[i].screenRelativeTransitionHeight)
                    {
                        shown = Mathf.Min(Mathf.Max(i, maxLod), lods.Length - 1);
                        break;
                    }
                for (int i = 0; i < lods.Length; i++)
                {
                    if (i == shown || lods[i].renderers == null) continue;
                    foreach (Renderer r in lods[i].renderers)
                        if (r != null) lodHidden.Add(r);
                }
                // A renderer listed in the shown level stays visible even if a hidden level lists it too.
                if (shown >= 0 && lods[shown].renderers != null)
                    foreach (Renderer r in lods[shown].renderers)
                        if (r != null) lodHidden.Remove(r);
            }

            var staticGroups = new HashSet<long>();
            foreach (Renderer r in Object.FindObjectsByType<Renderer>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (!r.enabled || r.forceRenderingOff || !r.gameObject.activeInHierarchy || lodHidden.Contains(r)) continue;
                Bounds bounds = r.bounds;
                var casting = r.shadowCastingMode;
                if (casting != UnityEngine.Rendering.ShadowCastingMode.Off && bounds.SqrDistance(eyePosition) <= shadowDistance * shadowDistance)
                    result.ShadowCasters++;
                if (casting == UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly) continue;
                int layer = r.gameObject.layer;
                if ((cam.cullingMask & (1 << layer)) == 0) continue;
                float cull = layerCull != null && layerCull.Length > layer ? layerCull[layer] : 0f;
                if (cull > 0f)
                {
                    float d = spherical ? Vector3.Distance(eyePosition, bounds.center) : Vector3.Dot(bounds.center - eyePosition, eye.forward);
                    if (d > cull) continue;
                }
                if (!GeometryUtility.TestPlanesAABB(planes, bounds)) continue;

                result.Renderers++;
                Material[] materials = r.sharedMaterials;
                Mesh mesh = null;
                int first = 0;
                if (r is MeshRenderer meshRenderer)
                {
                    MeshFilter filter = r.GetComponent<MeshFilter>();
                    mesh = filter != null ? filter.sharedMesh : null;
                    if (r.isPartOfStaticBatch) first = meshRenderer.subMeshStartIndex;
                }
                else if (r is SkinnedMeshRenderer skinned) mesh = skinned.sharedMesh;
                int subMeshes = mesh != null ? mesh.subMeshCount : 0;
                for (int slot = 0; slot < materials.Length; slot++)
                {
                    Material material = materials[slot];
                    if (material == null) continue;
                    result.Draws++;
                    string part = PartOf(r, material);
                    if (!result.Parts.TryGetValue(part, out long[] tally)) result.Parts[part] = tally = new long[2];
                    if (r.isPartOfStaticBatch && mesh != null)
                    {
                        long key = ((long)mesh.GetInstanceID() << 32) ^ (uint)material.GetInstanceID();
                        if (staticGroups.Add(key)) { result.Batches++; tally[1]++; }
                    }
                    else { result.Batches++; tally[1]++; }
                    if (subMeshes == 0) continue;
                    // A slot past the last sub-mesh draws the last sub-mesh again.
                    int sub = Mathf.Min(first + slot, subMeshes - 1);
                    if (mesh.GetTopology(sub) == MeshTopology.Triangles)
                    {
                        result.Triangles += (long)(mesh.GetIndexCount(sub) / 3);
                        tally[0] += (long)(mesh.GetIndexCount(sub) / 3);
                    }
                    result.Vertices += mesh.GetSubMesh(sub).vertexCount;
                }
            }
            return result;
        }

        /// <summary>The shadow distance of the active URP asset (its public shadowDistance), else QualitySettings'.</summary>
        private static float ShadowDistance()
        {
            object pipeline = QualitySettings.renderPipeline != null ? (object)QualitySettings.renderPipeline : UnityEngine.Rendering.GraphicsSettings.defaultRenderPipeline;
            PropertyInfo property = pipeline?.GetType().GetProperty("shadowDistance", BindingFlags.Instance | BindingFlags.Public);
            if (property != null && property.PropertyType == typeof(float)) return (float)property.GetValue(pipeline);
            return QualitySettings.shadowDistance;
        }

        private static long Median(List<long> values)
        {
            if (values.Count == 0) return 0;
            values.Sort();
            return values[values.Count / 2];
        }

        private IEnumerator MeasureGc(string label)
        {
            ProfilerRecorder gc = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame");
            var values = new List<long>(90);
            try
            {
                for (int i = 0; i < 90; i++)
                {
                    yield return null;
                    if (gc.Valid) values.Add(gc.LastValue);
                }
            }
            finally
            {
                gc.Dispose();
            }
            if (values.Count == 0)
            {
                WriteLine("GC " + label + ": recorder not available");
                yield break;
            }
            values.Sort();
            WriteLine("GC " + label + ": per frame median " + values[values.Count / 2] + " B, min " + values[0] + " B, max " +
                      values[values.Count - 1] + " B over " + values.Count + " frames");
        }

        // ---------------------------------------------------------------- comparisons

        private IEnumerator Compare()
        {
            if (!Directory.Exists(before))
            {
                WriteLine("NOTE AAC_BEFORE " + before + " does not exist; no comparisons");
                yield break;
            }
            string folder = Path.Combine(output, "compare");
            Directory.CreateDirectory(folder);
            const int Half = ShotWidth / 2, Height = 540;
            var pixels = new Color32[ShotWidth * Height];
            foreach (string file in written)
            {
                string old = Path.Combine(before, file);
                if (!File.Exists(old)) continue;
                var a = new Texture2D(2, 2);
                var b = new Texture2D(2, 2);
                try
                {
                    if (!a.LoadImage(File.ReadAllBytes(old)) || !b.LoadImage(File.ReadAllBytes(Path.Combine(output, file))))
                    {
                        WriteLine("NOTE could not read " + file + " for the comparison");
                        continue;
                    }
                    double sum = 0;
                    for (int y = 0; y < Height; y++)
                    {
                        float v = (y + 0.5f) / Height;
                        for (int x = 0; x < Half; x++)
                        {
                            float u = (x + 0.5f) / Half;
                            Color ca = a.GetPixelBilinear(u, v), cb = b.GetPixelBilinear(u, v);
                            pixels[y * ShotWidth + x] = ca;
                            pixels[y * ShotWidth + Half + x] = cb;
                            sum += Mathf.Abs(ca.r - cb.r) + Mathf.Abs(ca.g - cb.g) + Mathf.Abs(ca.b - cb.b);
                        }
                    }
                    var side = new Texture2D(ShotWidth, Height, TextureFormat.RGB24, false);
                    side.SetPixels32(pixels);
                    side.Apply(false);
                    File.WriteAllBytes(Path.Combine(folder, file), side.EncodeToPNG());
                    Object.Destroy(side);
                    WriteLine("DIFF " + Path.GetFileNameWithoutExtension(file) + " " + (sum / (Half * Height * 3.0)).ToString("0.0000", Inv));
                }
                finally
                {
                    Object.Destroy(a);
                    Object.Destroy(b);
                }
                yield return null;
            }
        }
    }
}
