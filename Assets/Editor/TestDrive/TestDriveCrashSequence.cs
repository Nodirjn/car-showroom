using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using Unity.Collections;
using Unity.Profiling;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.LowLevel;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

/// <summary>
/// Crash sequences for judging crash realism by eye. For each car the run starts a test drive, seats the visitor,
/// hides the crowds and the traffic, freezes the signals and the clock (13:00, or 22:00 with AAC_NIGHT=1), and drives the
/// car into the crash bench's obstacles (TestDriveCrashBench). Every run sets Time.captureDeltaTime to the physics step,
/// so every rendered frame is one physics step and the capture times are exact. T0 is the first step in which one of the
/// car's colliders overlaps the obstacle grown by 1 cm (roll runs: the first step with the car's up.y under 0.5 and a body
/// box on the ground). Each capture renders every view in the same frame at 1920 x 1080 with 4x MSAA:
///   OUT/CAR/RUN/VIEW_t+0.30.png, a contact sheet OUT/sheets/CAR_RUN.png (rows views, columns times), a line in
///   OUT/metrics.csv (dv, pulse, rebound, rates, crush, parts, glass, lamps, wheels, deform and lattice state, main-thread
///   ms and GC bytes after T0), OUT/index.html, and with AAC_BEFORE the compare sheets OUT/compare/CAR_RUN.png.
/// Menu: Aurelle > Checks > Test Drive Crash Sequences. Batch, with graphics and without -quit:
///   AAC_OUT=DIR Unity -batchmode -projectPath PROJECT -executeMethod TestDriveCrashSequence.Run
/// Environment:
///   AAC_OUT      output folder (default PROJECT/AAC_Out/crashseq)
///   AAC_CARS     comma list of profile keys (default E30,M4,Tesla,Concept)
///   AAC_RUNS     comma list of obstacle name + km/h (default wall15,wall30,wall50,offset64,pole30,polecorner30,sidepole32,
///                rear30,heavy20,roll40,building50); obstacles: wall, offset, pole, polecorner, parked, sidepole, rear, heavy,
///                roll, building; also 'flip' (no speed): the car turned over at rest (FlipAtRest), T0 at the flip (the
///                rollover recovery's fade to black is not counted as a black image)
///   AAC_TIMES    capture times in seconds from T0 (default -0.3,0,0.3,1,3); negative times are taken when the predicted
///                time to contact (gap / launch speed) first falls to that value (roll runs: when the car reaches the ramp)
///   AAC_VIEWS    outside, driver, side, top (default outside,driver). outside: a camera copied from the visitor's (with
///                its URP data), field of view 50, placed once per run 6.5 m from the (predicted) impact point, 35 deg off
///                the approach axis on the car's right, 1.4 m up (side pole: beyond the pole, facing the struck side);
///                driver: the visitor's own camera; side: 7 m to the right; top: 8 m up. Roll runs aim 8.5 m past the
///                foot of the ramp from 11, 13 and 15 m.
///   AAC_QUALITY  quality level for the run (1 or 5), restored afterwards
///   AAC_NIGHT    1 for 22:00 (default 0, 13:00)
///   AAC_BEFORE   folder of an earlier run: writes compare sheets (before above after)
/// Exit code 0 when every run produced all its images, no image is black (mean luminance above 0.02) and no exception was
/// logged. Acceptance thresholds for the crash itself live in the crash checks.
/// </summary>
public static class TestDriveCrashSequence
{
    private const string MenuPath = "Aurelle/Checks/Test Drive Crash Sequences";
    private const string ScenePath = "Assets/Scenes/SampleScene.unity";
    private const string LogPrefix = "[Test Drive Crash Sequence] ";
    private const string ResultFile = "crashseq.txt";
    private const string Key = "TestDriveCrashSequence.";
    private const string KeyActive = Key + "Active", KeyBatch = Key + "Batch", KeyStart = Key + "Start", KeyPhase = Key + "Phase";
    private const string KeyOutput = Key + "Output", KeyExitCode = Key + "ExitCode", KeyPlayAsked = Key + "PlayAsked";
    private const string KeyLeaveStart = Key + "LeaveStart", KeyCars = Key + "Cars", KeyRuns = Key + "Runs", KeyTimes = Key + "Times";
    private const string KeyViews = Key + "Views", KeyNight = Key + "Night", KeyBefore = Key + "Before", KeyQualityOriginal = Key + "QualityOriginal";
    private const int PhaseEntering = 1, PhaseRunning = 2, PhaseLeaving = 3;
    private const float GlobalTimeout = 3500f, EnterPlayTimeout = 120f, LeaveTimeout = 60f;
    private const string DefaultCars = "E30,M4,Tesla,Concept";
    private const string DefaultRuns = "wall15,wall30,wall50,offset64,pole30,polecorner30,sidepole32,rear30,heavy20,roll40,building50";
    private const string DefaultTimes = "-0.3,0,0.3,1,3";
    private const string DefaultViews = "outside,driver";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private static Sequence runner;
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

    /// <summary>Batch entry point: -executeMethod TestDriveCrashSequence.Run (with graphics, without -quit).</summary>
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
            string project = Path.GetDirectoryName(Application.dataPath);
            string output = Path.GetFullPath(Env("AAC_OUT") ?? Path.Combine(project, "AAC_Out", "crashseq"));
            Directory.CreateDirectory(output);
            SessionState.SetString(KeyOutput, output);
            SessionState.SetString(KeyCars, Env("AAC_CARS") ?? DefaultCars);
            SessionState.SetString(KeyRuns, Env("AAC_RUNS") ?? DefaultRuns);
            SessionState.SetString(KeyTimes, Env("AAC_TIMES") ?? DefaultTimes);
            SessionState.SetString(KeyViews, Env("AAC_VIEWS") ?? DefaultViews);
            SessionState.SetBool(KeyNight, Env("AAC_NIGHT") == "1");
            string before = Env("AAC_BEFORE");
            SessionState.SetString(KeyBefore, before != null ? Path.GetFullPath(before) : string.Empty);
            SessionState.SetBool(KeyBatch, exitWhenDone);
            SessionState.SetFloat(KeyStart, (float)EditorApplication.timeSinceStartup);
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
            }
            File.WriteAllText(Path.Combine(output, ResultFile), "# Test drive crash sequences, " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv) +
                                                              ", Unity " + Application.unityVersion + ", quality " + QualitySettings.GetQualityLevel() +
                                                              " (" + QualitySettings.names[QualitySettings.GetQualityLevel()] + "), cars " +
                                                              SessionState.GetString(KeyCars, DefaultCars) + ", runs " + SessionState.GetString(KeyRuns, DefaultRuns) +
                                                              ", times " + SessionState.GetString(KeyTimes, DefaultTimes) + ", views " +
                                                              SessionState.GetString(KeyViews, DefaultViews) + ", night " + SessionState.GetBool(KeyNight, false) +
                                                              ", before " + (before ?? "none") + "\n");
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

    private static string Output => SessionState.GetString(KeyOutput, Path.Combine(Path.GetDirectoryName(Application.dataPath), "AAC_Out", "crashseq"));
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
                    runner = new Sequence();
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
                    TryWrite("FAIL Play Mode ended, or a script reload dropped the run, before the sequences finished");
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
            Sequence finished = runner;
            runner = null;
            try { finished.Dispose(); }
            catch (Exception exception) { Debug.LogException(exception); }
        }
        Unhook();
        Time.captureDeltaTime = 0f;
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
    private static string TimeLabel(float t) => "t" + (t < 0f ? "-" : "+") + Mathf.Abs(t).ToString("0.00", Inv);

    // ------------------------------------------------------------------ one physics step hook

    /// <summary>Marker type of the player-loop system that samples the car after every physics step.</summary>
    private struct CrashSequenceStep { }

    private static Sequence sampler;
    private static bool hooked;
    private static readonly PlayerLoopSystem.UpdateFunction StepFunction = OnPhysicsStep;

    private static void OnPhysicsStep()
    {
        Sequence s = sampler;
        if (s != null) s.OnStep();
    }

    private static readonly Physics.ContactEventDelegate ContactHandler = OnContacts;

    /// <summary>Physics.ContactEvent, raised on the main thread after each simulation step (before the sampler).</summary>
    private static void OnContacts(PhysicsScene scene, NativeArray<ContactPairHeader>.ReadOnly headers)
    {
        Sequence s = sampler;
        if (s != null) s.OnContacts(headers);
    }

    /// <summary>Inserts the sampler right after the physics simulation in FixedUpdate.</summary>
    private static void Hook()
    {
        if (hooked) return;
        PlayerLoopSystem loop = PlayerLoop.GetCurrentPlayerLoop();
        if (loop.subSystemList == null) return;
        PlayerLoopSystem[] top = (PlayerLoopSystem[])loop.subSystemList.Clone();
        bool done = false;
        for (int i = 0; i < top.Length && !done; i++)
        {
            if (top[i].type != typeof(UnityEngine.PlayerLoop.FixedUpdate)) continue;
            var list = new List<PlayerLoopSystem>(top[i].subSystemList ?? new PlayerLoopSystem[0]);
            int at = list.FindIndex(s => s.type == typeof(UnityEngine.PlayerLoop.FixedUpdate.PhysicsFixedUpdate));
            list.Insert(at >= 0 ? at + 1 : list.Count, new PlayerLoopSystem { type = typeof(CrashSequenceStep), updateDelegate = StepFunction });
            top[i].subSystemList = list.ToArray();
            done = true;
        }
        if (!done) return;
        loop.subSystemList = top;
        PlayerLoop.SetPlayerLoop(loop);
        hooked = true;
    }

    /// <summary>Takes the sampler out of the current player loop again (everything else in it stays as it is).</summary>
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
            if (list.RemoveAll(s => s.type == typeof(CrashSequenceStep)) > 0) top[i].subSystemList = list.ToArray();
        }
        loop.subSystemList = top;
        PlayerLoop.SetPlayerLoop(loop);
    }

    // ------------------------------------------------------------------ 5 x 7 bitmap font

    private static readonly Dictionary<char, byte[]> Glyphs = BuildGlyphs();

    private static Dictionary<char, byte[]> BuildGlyphs()
    {
        var g = new Dictionary<char, byte[]>();
        void Add(char c, params byte[] rows) => g[c] = rows;
        Add('0', 0x0E, 0x11, 0x13, 0x15, 0x19, 0x11, 0x0E); Add('1', 0x04, 0x0C, 0x04, 0x04, 0x04, 0x04, 0x0E);
        Add('2', 0x0E, 0x11, 0x01, 0x02, 0x04, 0x08, 0x1F); Add('3', 0x1F, 0x02, 0x04, 0x02, 0x01, 0x11, 0x0E);
        Add('4', 0x02, 0x06, 0x0A, 0x12, 0x1F, 0x02, 0x02); Add('5', 0x1F, 0x10, 0x1E, 0x01, 0x01, 0x11, 0x0E);
        Add('6', 0x06, 0x08, 0x10, 0x1E, 0x11, 0x11, 0x0E); Add('7', 0x1F, 0x01, 0x02, 0x04, 0x08, 0x08, 0x08);
        Add('8', 0x0E, 0x11, 0x11, 0x0E, 0x11, 0x11, 0x0E); Add('9', 0x0E, 0x11, 0x11, 0x0F, 0x01, 0x02, 0x0C);
        Add('A', 0x0E, 0x11, 0x11, 0x11, 0x1F, 0x11, 0x11); Add('B', 0x1E, 0x11, 0x11, 0x1E, 0x11, 0x11, 0x1E);
        Add('C', 0x0E, 0x11, 0x10, 0x10, 0x10, 0x11, 0x0E); Add('D', 0x1C, 0x12, 0x11, 0x11, 0x11, 0x12, 0x1C);
        Add('E', 0x1F, 0x10, 0x10, 0x1E, 0x10, 0x10, 0x1F); Add('F', 0x1F, 0x10, 0x10, 0x1E, 0x10, 0x10, 0x10);
        Add('G', 0x0E, 0x11, 0x10, 0x17, 0x11, 0x11, 0x0F); Add('H', 0x11, 0x11, 0x11, 0x1F, 0x11, 0x11, 0x11);
        Add('I', 0x0E, 0x04, 0x04, 0x04, 0x04, 0x04, 0x0E); Add('J', 0x07, 0x02, 0x02, 0x02, 0x02, 0x12, 0x0C);
        Add('K', 0x11, 0x12, 0x14, 0x18, 0x14, 0x12, 0x11); Add('L', 0x10, 0x10, 0x10, 0x10, 0x10, 0x10, 0x1F);
        Add('M', 0x11, 0x1B, 0x15, 0x15, 0x11, 0x11, 0x11); Add('N', 0x11, 0x11, 0x19, 0x15, 0x13, 0x11, 0x11);
        Add('O', 0x0E, 0x11, 0x11, 0x11, 0x11, 0x11, 0x0E); Add('P', 0x1E, 0x11, 0x11, 0x1E, 0x10, 0x10, 0x10);
        Add('Q', 0x0E, 0x11, 0x11, 0x11, 0x15, 0x12, 0x0D); Add('R', 0x1E, 0x11, 0x11, 0x1E, 0x14, 0x12, 0x11);
        Add('S', 0x0F, 0x10, 0x10, 0x0E, 0x01, 0x01, 0x1E); Add('T', 0x1F, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04);
        Add('U', 0x11, 0x11, 0x11, 0x11, 0x11, 0x11, 0x0E); Add('V', 0x11, 0x11, 0x11, 0x11, 0x11, 0x0A, 0x04);
        Add('W', 0x11, 0x11, 0x11, 0x15, 0x15, 0x15, 0x0A); Add('X', 0x11, 0x11, 0x0A, 0x04, 0x0A, 0x11, 0x11);
        Add('Y', 0x11, 0x11, 0x11, 0x0A, 0x04, 0x04, 0x04); Add('Z', 0x1F, 0x01, 0x02, 0x04, 0x08, 0x10, 0x1F);
        Add('+', 0x00, 0x04, 0x04, 0x1F, 0x04, 0x04, 0x00); Add('-', 0x00, 0x00, 0x00, 0x1F, 0x00, 0x00, 0x00);
        Add('.', 0x00, 0x00, 0x00, 0x00, 0x00, 0x0C, 0x0C); Add(',', 0x00, 0x00, 0x00, 0x00, 0x0C, 0x04, 0x08);
        Add(':', 0x00, 0x0C, 0x0C, 0x00, 0x0C, 0x0C, 0x00); Add('_', 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x1F);
        Add('/', 0x00, 0x01, 0x02, 0x04, 0x08, 0x10, 0x00); Add('%', 0x18, 0x19, 0x02, 0x04, 0x08, 0x13, 0x03);
        Add('(', 0x02, 0x04, 0x08, 0x08, 0x08, 0x04, 0x02); Add(')', 0x08, 0x04, 0x02, 0x02, 0x02, 0x04, 0x08);
        Add('=', 0x00, 0x00, 0x1F, 0x00, 0x1F, 0x00, 0x00); Add(' ', 0, 0, 0, 0, 0, 0, 0);
        return g;
    }

    /// <summary>RGB24 image held bottom row first (as Texture2D keeps it), drawn on with top-down coordinates.</summary>
    private sealed class Image
    {
        public readonly int Width, Height;
        public readonly byte[] Data;

        public Image(int width, int height)
        {
            Width = width;
            Height = height;
            Data = new byte[width * height * 3];
        }

        public int Index(int x, int yTop) => ((Height - 1 - yTop) * Width + x) * 3;

        public void Fill(int x0, int y0, int w, int h, byte r, byte g, byte b)
        {
            for (int y = Mathf.Max(0, y0); y < Mathf.Min(Height, y0 + h); y++)
                for (int x = Mathf.Max(0, x0); x < Mathf.Min(Width, x0 + w); x++)
                {
                    int i = Index(x, y);
                    Data[i] = r;
                    Data[i + 1] = g;
                    Data[i + 2] = b;
                }
        }

        public void Darken(int x0, int y0, int w, int h, float keep)
        {
            for (int y = Mathf.Max(0, y0); y < Mathf.Min(Height, y0 + h); y++)
                for (int x = Mathf.Max(0, x0); x < Mathf.Min(Width, x0 + w); x++)
                {
                    int i = Index(x, y);
                    Data[i] = (byte)(Data[i] * keep);
                    Data[i + 1] = (byte)(Data[i + 1] * keep);
                    Data[i + 2] = (byte)(Data[i + 2] * keep);
                }
        }

        /// <summary>Text in the 5 x 7 font, its top-left corner at (x, yTop), each font pixel <paramref name="scale"/> pixels.</summary>
        public void Text(string text, int x, int yTop, int scale, byte r, byte g, byte b)
        {
            int cx = x;
            foreach (char raw in text)
            {
                char c = char.ToUpperInvariant(raw);
                if (!Glyphs.TryGetValue(c, out byte[] rows)) rows = Glyphs['_'];
                for (int row = 0; row < 7; row++)
                    for (int col = 0; col < 5; col++)
                        if ((rows[row] & (0x10 >> col)) != 0) Fill(cx + col * scale, yTop + row * scale, scale, scale, r, g, b);
                cx += 6 * scale;
                if (cx >= Width) break;
            }
        }

        /// <summary>Copies <paramref name="source"/> (same layout) into this image with its top-left corner at (x, yTop).</summary>
        public void Paste(Image source, int x0, int y0)
        {
            for (int y = 0; y < source.Height; y++)
            {
                int ty = y0 + y;
                if (ty < 0 || ty >= Height) continue;
                int w = Mathf.Min(source.Width, Width - x0);
                if (w <= 0) continue;
                Buffer.BlockCopy(source.Data, source.Index(0, y), Data, Index(x0, ty), w * 3);
            }
        }

        public byte[] Png() => ImageConversion.EncodeArrayToPNG(Data, GraphicsFormat.R8G8B8_SRGB, (uint)Width, (uint)Height);

        public static Image Load(string path)
        {
            var texture = new Texture2D(2, 2, TextureFormat.RGB24, false);
            try
            {
                if (!texture.LoadImage(File.ReadAllBytes(path), false)) return null;
                var image = new Image(texture.width, texture.height);
                Color32[] pixels = texture.GetPixels32();
                for (int i = 0; i < pixels.Length; i++)
                {
                    image.Data[i * 3] = pixels[i].r;
                    image.Data[i * 3 + 1] = pixels[i].g;
                    image.Data[i * 3 + 2] = pixels[i].b;
                }
                return image;
            }
            finally
            {
                Object.DestroyImmediate(texture);
            }
        }
    }

    // ------------------------------------------------------------------ the sequences

    private sealed class RunSpec
    {
        public string Name, Obstacle;
        public float Kmh;
    }

    private sealed class IndexEntry
    {
        public string Car, Run, Sheet, Compare, Metrics, Summary;
    }

    private sealed class Sequence : IDisposable
    {
        private static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private const int ShotWidth = 1920, ShotHeight = 1080, TileWidth = 640, TileHeight = 360, LabelStrip = 14;
        private const int Cap = 4096;
        private const float Grow = 0.01f;

        private readonly Stack<IEnumerator> stack = new Stack<IEnumerator>();
        private int lastFrame = -1;
        private bool passed = true;
        public bool Done { get; private set; }
        public bool Passed => passed;

        private readonly string output = Output;
        private readonly string[] cars = SessionState.GetString(KeyCars, DefaultCars).Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
        private readonly List<RunSpec> runs = new List<RunSpec>();
        private readonly float[] times;
        private readonly string[] views;
        private readonly bool night = SessionState.GetBool(KeyNight, false);
        private readonly string before = SessionState.GetString(KeyBefore, string.Empty);

        private TestDriveManager manager;
        private TestDriveVehicle car;
        private Camera view;
        private Component deform;
        private TestDriveCrashBench bench;
        private string carKey;
        private TestDriveDayNight world;
        private bool worldWasEnabled = true;

        private readonly List<KeyValuePair<GameObject, bool>> hidden = new List<KeyValuePair<GameObject, bool>>();
        private readonly List<KeyValuePair<Behaviour, bool>> disabled = new List<KeyValuePair<Behaviour, bool>>();
        // The desktop walker's capsule stays where the visitor got in while they sit in the car: a car parked across
        // that spot (the side pole run) would be thrown off it. Off while a car's runs last.
        private readonly List<Collider> walkerCapsules = new List<Collider>();
        private readonly List<string> metricsLines = new List<string>();
        private readonly List<IndexEntry> index = new List<IndexEntry>();
        private int exceptionCount;
        private readonly List<string> exceptionSamples = new List<string>();
        private int runsDone, imagesWritten, imagesMissing, imagesBlack;

        // Capture targets.
        private RenderTexture msaa, resolved;
        private Texture2D readback;
        private byte[][] buffers;          // [view * times + time]
        private bool[] captured;
        private bool[] timeTaken;
        private int[] captureStep;
        private Camera[] toolCameras;      // per view; null for the visitor's own camera
        private bool camerasPlaced;
        private Vector3 impactPoint;
        private bool capturedThisTick;

        // Per-step samples (written by OnStep after each physics step).
        private bool sampling;
        private int steps;
        private readonly float[] along = new float[Cap], closing = new float[Cap], upSpeed = new float[Cap], pitchRate = new float[Cap],
                                 rollRate = new float[Cap], upY = new float[Cap];
        private int t0Step;
        private int[] negativeStep;
        private bool havePredicted;
        private Vector3 predictedPoint;
        private bool rollRun, rampReached, noRollover;
        // The test drive's own rollover recovery (fade, car back on its wheels) is held off during a crash run, so the
        // captures show where the crash leaves the car: through TestDriveManager.SuppressRecovery when it exists, else by
        // keeping the manager's flipped and settled timers at zero after every physics step.
        private static readonly object ZeroSeconds = 0f;
        private FieldInfo suppressRecoveryField, flippedTimeField, settledTimeField;
        private bool holdRecovery, suppressRecoveryWas;
        // Contact reports from the obstacle collider (Physics.ContactEvent): the car touching it is seen even when the
        // crush pulls the car's body boxes back out of the obstacle within the same step.
        private Collider contactCollider;
        private bool contactProvidedWas, contactSeen, t0FromContact;
        private int rampStep;
        private Vector3 approach, rampFoot;
        private float heldSpeed, dt, groundY;
        private Collider obstacle;
        private Rigidbody obstacleBody;
        private Matrix4x4 obstacleLocal;
        private readonly List<Collider> own = new List<Collider>();
        private readonly List<Matrix4x4> ownLocal = new List<Matrix4x4>();
        private readonly List<BoxCollider> boxes = new List<BoxCollider>();
        private readonly List<Matrix4x4> boxLocal = new List<Matrix4x4>();
        private readonly List<Vector3> wheelLocal = new List<Vector3>();
        private readonly Collider[] overlapHits = new Collider[512];
        private readonly RaycastHit[] castHits = new RaycastHit[256];
        private float castReach = 10f;
        private bool farSide, dynamicObstacle, t0FromDrop;
        private int obstacleSwaps;

        // Per-frame profiler values.
        private ProfilerRecorder mainRecorder, gcRecorder;
        private bool mainValid, gcValid;
        private int frames;
        private readonly int[] frameStep = new int[Cap];
        private readonly long[] frameMainNs = new long[Cap], frameGc = new long[Cap];
        private readonly bool[] frameDirty = new bool[Cap];

        public Sequence()
        {
            Application.logMessageReceived += OnLog;
            var parsedTimes = new List<float>();
            foreach (string part in SessionState.GetString(KeyTimes, DefaultTimes).Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                if (float.TryParse(part, NumberStyles.Float, Inv, out float t) && !parsedTimes.Contains(t)) parsedTimes.Add(t);
            parsedTimes.Sort();
            times = parsedTimes.ToArray();
            var parsedViews = new List<string>();
            foreach (string part in SessionState.GetString(KeyViews, DefaultViews).Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string v = part.Trim().ToLowerInvariant();
                if ((v == "outside" || v == "driver" || v == "side" || v == "top") && !parsedViews.Contains(v)) parsedViews.Add(v);
            }
            views = parsedViews.ToArray();
            foreach (string part in SessionState.GetString(KeyRuns, DefaultRuns).Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string name = part.Trim().ToLowerInvariant();
                int digits = name.Length;
                while (digits > 0 && (char.IsDigit(name[digits - 1]) || name[digits - 1] == '.')) digits--;
                var spec = new RunSpec { Name = name, Obstacle = name.Substring(0, digits) };
                if (digits == name.Length || !float.TryParse(name.Substring(digits), NumberStyles.Float, Inv, out spec.Kmh)) spec.Kmh = -1f;
                runs.Add(spec);
            }
            stack.Push(Main());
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
            sampling = false;
            Unhook();
            Time.captureDeltaTime = 0f;
            StopRecorders();
            DestroyCameras();
            HoldRecovery(false);
            Physics.ContactEvent -= ContactHandler;
            ProvideContacts(null);
            HoldWalkerCapsules(false);
            if (manager != null) manager.enabled = true;
            if (world != null) world.enabled = worldWasEnabled;
            if (bench != null) bench.ClearObstacle();
            foreach (var item in disabled) if (item.Key != null) item.Key.enabled = item.Value;
            foreach (var item in hidden) if (item.Key != null) item.Key.SetActive(item.Value);
            if (msaa != null) { msaa.Release(); Object.Destroy(msaa); }
            if (resolved != null) { resolved.Release(); Object.Destroy(resolved); }
            if (readback != null) Object.Destroy(readback);
        }

        private void Fail(string text)
        {
            passed = false;
            WriteLine("FAIL " + text);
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

        private static string Call(object owner, string method)
        {
            if (owner == null) return "na";
            MethodInfo info = owner.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
            if (info == null) return "na";
            try { return Convert.ToString(info.Invoke(owner, null), Inv) ?? "na"; }
            catch (Exception exception) { return "error " + Clean((exception.InnerException ?? exception).Message); }
        }

        private static float Number(object owner, string name)
        {
            object value = Member(owner, name);
            return value is float f ? f : value is double d ? (float)d : value is int i ? i : float.NaN;
        }

        private static Type FindType(string name)
        {
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type type = assembly.GetType(name, false);
                if (type != null) return type;
            }
            return null;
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

        // ---------------------------------------------------------------- sequence

        private IEnumerator Main()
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
            if (times.Length == 0 || views.Length == 0)
            {
                Fail("nothing to capture: times [" + string.Join(",", Array.ConvertAll(times, t => F(t))) + "], views [" + string.Join(",", views) + "]");
                yield break;
            }
            world = typeof(TestDriveManager).GetField("world", Private)?.GetValue(manager) as TestDriveDayNight;
            if (world != null) worldWasEnabled = world.enabled;
            msaa = new RenderTexture(ShotWidth, ShotHeight, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { name = "Crash Sequence MSAA", antiAliasing = 4 };
            msaa.Create();
            resolved = new RenderTexture(ShotWidth, ShotHeight, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { name = "Crash Sequence Resolved", antiAliasing = 1 };
            resolved.Create();
            readback = new Texture2D(ShotWidth, ShotHeight, TextureFormat.RGB24, false);
            buffers = new byte[views.Length * times.Length][];
            for (int i = 0; i < buffers.Length; i++) buffers[i] = new byte[ShotWidth * ShotHeight * 3];
            captured = new bool[buffers.Length];
            timeTaken = new bool[times.Length];
            captureStep = new int[buffers.Length];
            negativeStep = new int[times.Length];
            File.WriteAllText(Path.Combine(output, "metrics.csv"),
                "car,run,quality,launch_kmh,t0_step,t0_s,pre_offset_s,impact_kmh,dv_ms,peak_g,mean_g,pulse_ms,rebound_ms,max_up_ms,max_pitch_rads,max_roll_rads," +
                "crush_front,crush_rear,crush_left,crush_right,engine_health,parts,glass,lamps,wheels,deform,lattice,main_ms_max_t0_0.5s,gc_bytes_t0_3s," +
                "frames_excluded,notes\n");
            WriteLine("quality level " + QualitySettings.GetQualityLevel() + " (" + QualitySettings.names[QualitySettings.GetQualityLevel()] + "), graphics " +
                      SystemInfo.graphicsDeviceType + ", hour " + (night ? "22:00" : "13:00") + ", times [" + string.Join(", ", Array.ConvertAll(times, TimeLabel)) +
                      "], views [" + string.Join(", ", views) + "]");

            foreach (string key in cars)
            {
                carKey = key;
                yield return CarRuns(key);
                WriteIndex();
            }
            WriteIndex();
            WriteLine("SUMMARY " + runsDone + " runs, " + imagesWritten + " images written, " + imagesMissing + " missing, " + imagesBlack + " black; " +
                      exceptionCount + " exceptions");
            if (exceptionCount > 0) Fail(exceptionCount + " exceptions logged; the first: " + string.Join(" | ", exceptionSamples));
        }

        private IEnumerator CarRuns(string key)
        {
            int entry = EntryIndex(key);
            if (entry < 0)
            {
                Fail(key + ": no test drive entry with that profile key");
                yield break;
            }
            // Up to three tries: a start that hangs in Busy (seen once in a batch run while the test drive's start
            // sequence was being reworked) is taken back to the showroom and requested again.
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (State != "Showroom")
                {
                    if (attempt > 0) manager.StopAllCoroutines();
                    StartPrivateCoroutine("ReturnToShowroom");
                    yield return WaitForState("Showroom", 30f);
                }
                manager.Request(entry);
                float end = Time.realtimeSinceStartup + 90f;
                while (State != "Outside" && State != "Seated" && Time.realtimeSinceStartup < end) yield return null;
                if (State == "Outside" || State == "Seated") break;
                WriteLine("NOTE " + key + ": the test drive did not start within 90 s (state " + State + ", try " + (attempt + 1) + " of 3)");
            }
            if (State != "Outside" && State != "Seated")
            {
                Fail(key + ": the test drive did not start (state " + State + ")");
                yield break;
            }
            yield return Wait(0.5f);
            if (State == "Outside") StartPrivateCoroutine("EnterCar");
            yield return WaitForState("Seated", 30f);
            if (!manager.TryGetDrive(out car, out view, out bool _))
            {
                Fail(key + ": the visitor is not seated");
                yield break;
            }
            yield return Wait(1f);
            deform = car.GetComponent("TestDriveDeform");
            bench = car.GetComponent<TestDriveCrashBench>();
            if (bench == null)
            {
                Fail(key + ": the car has no TestDriveCrashBench");
                yield break;
            }
            bench.ShowReadout = false;
            suppressRecoveryField = typeof(TestDriveManager).GetField("SuppressRecovery", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (suppressRecoveryField != null && suppressRecoveryField.FieldType != typeof(bool)) suppressRecoveryField = null;
            flippedTimeField = typeof(TestDriveManager).GetField("flippedTime", Private);
            settledTimeField = typeof(TestDriveManager).GetField("settledTime", Private);
            if (flippedTimeField != null && flippedTimeField.FieldType != typeof(float)) flippedTimeField = null;
            if (settledTimeField != null && settledTimeField.FieldType != typeof(float)) settledTimeField = null;
            Determinism();
            SetHour(night ? 22f : 13f);
            MakeCameras();
            HoldWalkerCapsules(true);
            WriteLine("CAR " + key + " (" + car.Profile.DisplayName + "): mass " + F(car.Body.mass) + " kg, half length " + F(car.HalfLength) +
                      ", half width " + F(car.HalfWidth) + ", camera " + view.name + " (field of view " + F(view.fieldOfView) + ")");
            foreach (RunSpec run in runs)
            {
                yield return RunOne(run);
                runsDone++;
            }
            car.Body.isKinematic = true;
            car.Repair();
            bench.ClearObstacle();
            yield return null;
            car.Body.isKinematic = false;
            HoldWalkerCapsules(false);
            DestroyCameras();
        }

        /// <summary>Turns the desktop walker's capsule off (true) or back on (false).</summary>
        private void HoldWalkerCapsules(bool off)
        {
            if (!off)
            {
                foreach (Collider c in walkerCapsules) if (c != null) c.enabled = true;
                walkerCapsules.Clear();
                return;
            }
            GameObject walker = GameObject.Find("Desktop Player Body");
            if (walker == null) return;
            foreach (CharacterController c in walker.GetComponentsInChildren<CharacterController>())
                if (c.enabled && !c.transform.IsChildOf(car.transform))
                {
                    c.enabled = false;
                    walkerCapsules.Add(c);
                }
        }

        private bool LaunchRun(RunSpec run)
        {
            float kmh = run.Kmh;
            switch (run.Obstacle)
            {
                case "wall": bench.Launch(TestDriveCrashBench.Target.Wall, kmh, 0f); return true;
                case "pole": bench.Launch(TestDriveCrashBench.Target.Pole, kmh, 0f); return true;
                case "polecorner": bench.Launch(TestDriveCrashBench.Target.Pole, kmh, -car.HalfWidth * 0.8f); return true;
                case "parked": bench.Launch(TestDriveCrashBench.Target.Parked, kmh, 0f); return true;
                case "offset": bench.LaunchOffset(kmh); return true;
                case "sidepole": bench.LaunchSideways(kmh); return true;
                case "rear": bench.LaunchRear(kmh); return true;
                case "heavy": bench.LaunchHeavy(kmh); return true;
                case "roll": bench.LaunchRoll(kmh); return true;
                case "building": bench.LaunchBuilding(kmh); return true;
                case "flip": bench.FlipAtRest(TestDriveCrashBench.SpawnPosition, TestDriveCrashBench.SpawnHeading); return true;
            }
            return false;
        }

        /// <summary>One run: repair, clear, launch; sample every step; capture every view at every time; then write.</summary>
        private IEnumerator RunOne(RunSpec run)
        {
            string label = carKey + " " + run.Name;
            bool flipRun = run.Obstacle == "flip";
            if (run.Kmh <= 0f && !flipRun)
            {
                Fail(label + ": no speed in the run name");
                yield break;
            }
            car.Body.isKinematic = true;
            car.Repair();
            bench.ClearObstacle();
            yield return null;
            car.Body.isKinematic = false;

            for (int i = 0; i < captured.Length; i++) { captured[i] = false; captureStep[i] = -1; }
            for (int i = 0; i < timeTaken.Length; i++) timeTaken[i] = false;
            for (int i = 0; i < negativeStep.Length; i++) negativeStep[i] = -1;
            steps = 0;
            frames = 0;
            t0Step = -1;
            havePredicted = false;
            camerasPlaced = false;
            rampReached = false;
            noRollover = false;
            rampStep = -1;
            rollRun = run.Obstacle == "roll";
            farSide = run.Obstacle == "sidepole";
            dynamicObstacle = run.Obstacle == "building";
            t0FromDrop = false;
            t0FromContact = false;
            contactSeen = false;
            obstacleSwaps = 0;
            dt = Time.fixedDeltaTime;
            Time.captureDeltaTime = dt;
            if (!LaunchRun(run))
            {
                Time.captureDeltaTime = 0f;
                Fail(label + ": unknown obstacle '" + run.Obstacle + "'");
                yield break;
            }
            car.SetLights(night);
            HoldRecovery(!flipRun);
            Physics.SyncTransforms();
            approach = bench.TravelDirection;
            approach.y = 0f;
            approach.Normalize();
            heldSpeed = Mathf.Max(0.5f, bench.LaunchKmh / 3.6f);
            castReach = heldSpeed * Mathf.Max(0f, -times[0]) + 1.5f;
            groundY = car.Body.position.y - 0.04f;
            obstacle = bench.ObstacleCollider;
            if (flipRun)
            {
                // The car at rest upside down (FlipAtRest): every time counts from the flip.
                approach = TestDriveCrashBench.SpawnHeading;
                groundY = car.Body.position.y - Mathf.Max(car.Height, 1f) - 0.03f;
                obstacle = null;
                t0Step = 0;
                for (int j = 0; j < times.Length; j++) if (times[j] < 0f) negativeStep[j] = 0;
                PlaceCameras(car.Body.position);
            }
            else if (obstacle == null)
            {
                Time.captureDeltaTime = 0f;
                Fail(label + ": the bench has no obstacle collider (ahead: " + bench.LastObstacleAhead + ")");
                yield break;
            }
            obstacleBody = obstacle != null ? obstacle.attachedRigidbody : null;
            obstacleLocal = obstacleBody != null ? Matrix4x4.TRS(obstacleBody.position, obstacleBody.rotation, Vector3.one).inverse * obstacle.transform.localToWorldMatrix : Matrix4x4.identity;
            CollectOwn();
            if (rollRun) rampFoot = obstacle.transform.position;
            if (flipRun) WriteLine("RUN " + label + ": the car turned over at rest at " + V(car.Body.position) + ", up " + V(car.transform.up));
            else WriteLine("RUN " + label + ": launch " + F(bench.LaunchKmh) + " km/h from " + V(car.Body.position) + " along " + V(approach) + ", obstacle " +
                      obstacle.name + " (" + obstacle.GetType().Name + (obstacleBody != null ? ", dynamic " + F(obstacleBody.mass) + " kg" : "") +
                      "), ahead " + bench.LastObstacleAhead + ", step " + F(dt * 1000f) + " ms");

            StartRecorders();
            if (!rollRun) ProvideContacts(obstacle);
            Physics.ContactEvent -= ContactHandler;
            Physics.ContactEvent += ContactHandler;
            sampler = this;
            sampling = true;
            Hook();
            int stepsFor3 = Mathf.RoundToInt(times[times.Length - 1] / dt);
            float realEnd = Time.realtimeSinceStartup + 150f;
            int approachLimit = Mathf.RoundToInt(16f / dt);
            capturedThisTick = false;
            bool trace = Env("AAC_TRACE") == "1";
            int nextTrace = 0;
            while (Time.realtimeSinceStartup < realEnd)
            {
                if (trace && steps >= nextTrace)
                {
                    nextTrace = steps + 30;
                    Rigidbody tb = car.Body;
                    float traceGap = Gap(tb, out Vector3 tracePoint);
                    int traceHits = 0;
                    var traceNames = new StringBuilder();
                    for (int k = 0; k < boxes.Count; k++)
                    {
                        BoxPose(boxes[k], BodyMatrix(tb) * boxLocal[k], out Vector3 tc, out Vector3 th, out Quaternion tr);
                        int tn = Physics.BoxCastNonAlloc(tc, th, approach, castHits, tr, castReach, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                        traceHits += tn;
                        for (int h = 0; h < tn && traceNames.Length < 300; h++) traceNames.Append(castHits[h].collider.name).Append('@').Append(F2(castHits[h].distance)).Append(' ');
                    }
                    WriteLine("TRACE " + label + " gap " + F(traceGap) + " reach " + F(castReach) + " hits " + traceHits + ": " + traceNames);
                    WriteLine("TRACE " + label + " step " + steps + ": at " + V(tb.position) + " v " + V(tb.linearVelocity) + " w " + V(tb.angularVelocity) +
                              " up " + V(tb.rotation * Vector3.up) + " holding " + bench.Holding + " released " + F(bench.ReleaseKmh) + " kinematic " + tb.isKinematic);
                }
                RecordFrame();
                capturedThisTick = false;
                int latest = steps - 1;
                // Before contact: the negative times, taken when the predicted time to contact falls to them.
                for (int j = 0; j < times.Length; j++)
                {
                    if (times[j] >= 0f || negativeStep[j] < 0 || timeTaken[j]) continue;
                    if (!camerasPlaced) PlaceCameras(havePredicted ? predictedPoint : obstacle.ClosestPoint(car.Body.position));
                    Capture(j, latest);
                }
                if (t0Step >= 0)
                {
                    bool all = true;
                    for (int j = 0; j < times.Length; j++)
                    {
                        if (times[j] < 0f || timeTaken[j]) continue;
                        int target = t0Step + Mathf.RoundToInt(times[j] / dt);
                        if (latest >= target)
                        {
                            if (!camerasPlaced) PlaceCameras(ContactPoint());
                            Capture(j, latest);
                        }
                        else all = false;
                    }
                    if (all) break;
                    if (latest > t0Step + stepsFor3 + 30) break;
                }
                else if (steps > approachLimit) break;
                yield return null;
            }
            sampling = false;
            sampler = null;
            Physics.ContactEvent -= ContactHandler;
            ProvideContacts(null);
            Time.captureDeltaTime = 0f;
            StopRecorders();
            car.Body.isKinematic = true;
            HoldRecovery(false);
            if (t0Step < 0)
                Fail(label + ": no contact within " + F(approachLimit * dt) + " s of the launch (ahead: " + bench.LastObstacleAhead + "); the car at " +
                     V(car.Body.position) + " moving " + V(car.Body.linearVelocity) + ", up " + V(car.transform.up) + ", released at " + F(bench.ReleaseKmh) + " km/h");
            yield return null;
            WriteRun(run, label);
            car.Body.isKinematic = true;
            bench.ClearObstacle();
            yield return null;
            car.Body.isKinematic = false;
        }

        // ---------------------------------------------------------------- per-step sampling

        private void CollectOwn()
        {
            own.Clear();
            ownLocal.Clear();
            boxes.Clear();
            boxLocal.Clear();
            wheelLocal.Clear();
            Rigidbody b = car.Body;
            Matrix4x4 toBody = Matrix4x4.TRS(b.position, b.rotation, Vector3.one).inverse;
            foreach (Collider c in car.GetComponentsInChildren<Collider>())
            {
                if (c is WheelCollider)
                {
                    wheelLocal.Add(toBody.MultiplyPoint3x4(c.transform.position));
                    continue;
                }
                if (c.isTrigger || !c.enabled) continue;
                own.Add(c);
                ownLocal.Add(toBody * c.transform.localToWorldMatrix);
            }
            foreach (BoxCollider box in new[] { car.BodyBox, car.CabinBox })
            {
                if (box == null) continue;
                boxes.Add(box);
                boxLocal.Add(toBody * box.transform.localToWorldMatrix);
            }
            // The parts' own boxes (bumpers) stand proud of the body box: they touch first.
            for (int k = 0; k < own.Count; k++)
                if (own[k] is BoxCollider part && !boxes.Contains(part))
                {
                    boxes.Add(part);
                    boxLocal.Add(ownLocal[k]);
                }
        }

        /// <summary>Building runs: the nearest collider ahead of the car's boxes (not the ground), refreshed every step,
        /// because the city swaps a block's far collider for its plinth and shop fronts as the car comes near.</summary>
        private void NearestAhead(Rigidbody b)
        {
            Matrix4x4 m = BodyMatrix(b);
            Transform root = car.transform;
            float best = float.PositiveInfinity;
            Collider nearest = null;
            for (int k = 0; k < boxes.Count; k++)
            {
                BoxPose(boxes[k], m * boxLocal[k], out Vector3 centre, out Vector3 half, out Quaternion rotation);
                int n = Physics.BoxCastNonAlloc(centre, half, approach, castHits, rotation, castReach, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                for (int h = 0; h < n; h++)
                {
                    RaycastHit hit = castHits[h];
                    if (hit.distance <= 0f || hit.distance >= best || Mathf.Abs(hit.normal.y) > 0.7f || hit.collider.transform.IsChildOf(root)) continue;
                    best = hit.distance;
                    nearest = hit.collider;
                }
            }
            if (nearest == null || nearest == obstacle) return;
            obstacle = nearest;
            obstacleBody = obstacle.attachedRigidbody;
            obstacleLocal = obstacleBody != null ? Matrix4x4.TRS(obstacleBody.position, obstacleBody.rotation, Vector3.one).inverse * obstacle.transform.localToWorldMatrix : Matrix4x4.identity;
            obstacleSwaps++;
            ProvideContacts(obstacle);
        }

        private Matrix4x4 BodyMatrix(Rigidbody b) => Matrix4x4.TRS(b.position, b.rotation, Vector3.one);

        private static void BoxPose(BoxCollider box, Matrix4x4 m, out Vector3 centre, out Vector3 half, out Quaternion rotation)
        {
            centre = m.MultiplyPoint3x4(box.center);
            Vector3 s = m.lossyScale;
            half = new Vector3(Mathf.Abs(box.size.x * s.x), Mathf.Abs(box.size.y * s.y), Mathf.Abs(box.size.z * s.z)) * 0.5f;
            rotation = m.rotation;
        }

        /// <summary>Called by the player loop right after every physics step.</summary>
        public void OnStep()
        {
            if (!sampling || car == null) return;
            Rigidbody b = car.Body;
            int i = steps;
            if (i < Cap)
            {
                Vector3 v = b.linearVelocity;
                float a = Vector3.Dot(v, approach);
                along[i] = a;
                closing[i] = a - (obstacleBody != null ? Vector3.Dot(obstacleBody.linearVelocity, approach) : 0f);
                upSpeed[i] = v.y;
                Vector3 w = Quaternion.Inverse(b.rotation) * b.angularVelocity;
                pitchRate[i] = w.x;
                rollRate[i] = w.z;
                upY[i] = (b.rotation * Vector3.up).y;
            }
            steps++;
            if (holdRecovery && suppressRecoveryField == null && manager != null)
            {
                flippedTimeField?.SetValue(manager, ZeroSeconds);
                settledTimeField?.SetValue(manager, ZeroSeconds);
            }
            if (t0Step >= 0 || i >= Cap) return;

            bool pending = false;
            for (int j = 0; j < times.Length; j++) pending |= times[j] < 0f && negativeStep[j] < 0;
            if (rollRun)
            {
                float gap = RampGap(b);
                if (!rampReached && gap <= 0f)
                {
                    rampReached = true;
                    rampStep = i;
                }
                if (pending)
                    for (int j = 0; j < times.Length; j++)
                        if (times[j] < 0f && negativeStep[j] < 0 && gap / heldSpeed <= -times[j] - 0.3f + 1e-4f) negativeStep[j] = i;
                if (rampReached && upY[i] < 0.5f && BodyOnGround(b)) t0Step = i;
                else if (rampReached && i - rampStep > Mathf.RoundToInt(2.5f / dt))
                {
                    noRollover = true;
                    t0Step = i;
                }
                return;
            }
            if (dynamicObstacle) NearestAhead(b);
            if (pending)
            {
                float gap = Gap(b, out Vector3 point);
                for (int j = 0; j < times.Length; j++)
                    if (times[j] < 0f && negativeStep[j] < 0 && gap / heldSpeed <= -times[j] + 1e-4f)
                    {
                        negativeStep[j] = i;
                        if (!havePredicted)
                        {
                            havePredicted = true;
                            predictedPoint = point;
                        }
                    }
            }
            if (Touching(b)) t0Step = i;
            else if (contactSeen)
            {
                // The physics reported the touch, but the crush already took the car's boxes back out of the obstacle.
                t0Step = i;
                t0FromContact = true;
            }
            else if (dynamicObstacle && !bench.Holding && i > 0 && i < Cap && along[i - 1] - along[i] > Mathf.Max(1f, 0.1f * heldSpeed))
            {
                // Building runs: a hard stop against something that is not the obstacle collider. Never while the bench
                // still holds the speed (it resets the velocity every step), and not in the other runs, whose obstacle
                // is the only thing in the path: the sideways launch jolts the car in its first steps.
                t0Step = i;
                t0FromDrop = true;
            }
        }

        public void OnContacts(NativeArray<ContactPairHeader>.ReadOnly headers)
        {
            if (!sampling || contactSeen || car == null || contactCollider == null) return;
            Transform root = car.transform;
            for (int h = 0; h < headers.Length; h++)
            {
                ContactPairHeader header = headers[h];
                for (int k = 0; k < header.pairCount; k++)
                {
                    ref readonly ContactPair pair = ref header.GetContactPair(k);
                    if (pair.contactCount == 0 || pair.isCollisionExit) continue;
                    Collider a = pair.collider, b = pair.otherCollider;
                    if (a == contactCollider && IsCarCollider(b, root) || b == contactCollider && IsCarCollider(a, root))
                    {
                        contactSeen = true;
                        return;
                    }
                }
            }
        }

        /// <summary>Lets <paramref name="c"/> report its contacts for the run (null: gives the last one its setting back).</summary>
        private void ProvideContacts(Collider c)
        {
            if (contactCollider != null) contactCollider.providesContacts = contactProvidedWas;
            contactCollider = c;
            if (c == null) return;
            contactProvidedWas = c.providesContacts;
            c.providesContacts = true;
        }

        /// <summary>Distance the car's body boxes can still travel along the approach before they touch the obstacle.</summary>
        private float Gap(Rigidbody b, out Vector3 point)
        {
            point = Vector3.zero;
            float best = float.PositiveInfinity;
            Matrix4x4 m = BodyMatrix(b);
            for (int k = 0; k < boxes.Count; k++)
            {
                BoxPose(boxes[k], m * boxLocal[k], out Vector3 centre, out Vector3 half, out Quaternion rotation);
                // Only as far as the earliest negative time reaches: a long cast through a building fills the buffer.
                int n = Physics.BoxCastNonAlloc(centre, half, approach, castHits, rotation, castReach, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                for (int h = 0; h < n; h++)
                {
                    if (castHits[h].collider != obstacle || castHits[h].distance >= best) continue;
                    best = castHits[h].distance;
                    point = castHits[h].distance > 0f ? castHits[h].point : obstacle.ClosestPoint(centre);
                }
            }
            return best;
        }

        /// <summary>Distance from the leading left wheel to the foot of the roll ramp, along the approach.</summary>
        private float RampGap(Rigidbody b)
        {
            Matrix4x4 m = BodyMatrix(b);
            Vector3 right = Vector3.Cross(Vector3.up, approach);
            float best = float.PositiveInfinity;
            float lead = float.NegativeInfinity;
            for (int k = 0; k < wheelLocal.Count; k++)
            {
                Vector3 p = m.MultiplyPoint3x4(wheelLocal[k]);
                if (Vector3.Dot(p - b.position, right) > 0f) continue;
                float a = Vector3.Dot(p, approach);
                if (a > lead) lead = a;
            }
            if (!float.IsNegativeInfinity(lead)) best = Vector3.Dot(rampFoot, approach) - lead;
            return best;
        }

        private static bool IsCarCollider(Collider c, Transform root) => c != null && !(c is WheelCollider) && c.transform.IsChildOf(root);

        /// <summary>True when one of the car's colliders overlaps the obstacle grown by 1 cm.</summary>
        private bool Touching(Rigidbody b)
        {
            Matrix4x4 om = obstacleBody != null ? BodyMatrix(obstacleBody) * obstacleLocal : obstacle.transform.localToWorldMatrix;
            Transform root = car.transform;
            int n = -1;
            if (obstacle is BoxCollider box)
            {
                BoxPose(box, om, out Vector3 centre, out Vector3 half, out Quaternion rotation);
                n = Physics.OverlapBoxNonAlloc(centre, half + Vector3.one * Grow, overlapHits, rotation, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            }
            else if (obstacle is CapsuleCollider capsule)
            {
                Vector3 s = om.lossyScale;
                int axis = capsule.direction;
                float along = Mathf.Abs(axis == 0 ? s.x : axis == 1 ? s.y : s.z);
                float across = axis == 0 ? Mathf.Max(Mathf.Abs(s.y), Mathf.Abs(s.z)) : axis == 1 ? Mathf.Max(Mathf.Abs(s.x), Mathf.Abs(s.z)) : Mathf.Max(Mathf.Abs(s.x), Mathf.Abs(s.y));
                float radius = capsule.radius * across;
                float half = Mathf.Max(0f, capsule.height * along * 0.5f - radius);
                Vector3 centre = om.MultiplyPoint3x4(capsule.center);
                Vector3 dir = om.MultiplyVector(axis == 0 ? Vector3.right : axis == 1 ? Vector3.up : Vector3.forward).normalized;
                n = Physics.OverlapCapsuleNonAlloc(centre - dir * half, centre + dir * half, radius + Grow, overlapHits, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            }
            else if (obstacle is SphereCollider sphere)
            {
                Vector3 s = om.lossyScale;
                float radius = sphere.radius * Mathf.Max(Mathf.Abs(s.x), Mathf.Max(Mathf.Abs(s.y), Mathf.Abs(s.z)));
                n = Physics.OverlapSphereNonAlloc(om.MultiplyPoint3x4(sphere.center), radius + Grow, overlapHits, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            }
            if (n >= 0)
            {
                for (int h = 0; h < n; h++)
                    if (IsCarCollider(overlapHits[h], root)) return true;
                // A full buffer (a building block overlaps many colliders) may have left the car out: test the car directly.
                if (n < overlapHits.Length) return false;
            }
            // Any other shape (a building's mesh): the car's colliders moved 1 cm further along the approach.
            Matrix4x4 m = BodyMatrix(b);
            Transform ot = obstacle.transform;
            for (int k = 0; k < own.Count; k++)
            {
                Collider c = own[k];
                if (c == null || !c.enabled) continue;
                if (c is MeshCollider mesh && !mesh.convex) continue;
                Matrix4x4 cm = m * ownLocal[k];
                Vector3 position = (Vector3)cm.GetColumn(3) + approach * Grow;
                Vector3 obstaclePosition = obstacleBody != null ? (Vector3)om.GetColumn(3) : ot.position;
                Quaternion obstacleRotation = obstacleBody != null ? om.rotation : ot.rotation;
                if (Physics.ComputePenetration(c, position, cm.rotation, obstacle, obstaclePosition, obstacleRotation, out Vector3 _, out float _)) return true;
            }
            return false;
        }

        /// <summary>True when a body box (grown by 3 cm) touches anything that is not the car or the ramp.</summary>
        private bool BodyOnGround(Rigidbody b)
        {
            Matrix4x4 m = BodyMatrix(b);
            Transform root = car.transform;
            for (int k = 0; k < boxes.Count; k++)
            {
                BoxPose(boxes[k], m * boxLocal[k], out Vector3 centre, out Vector3 half, out Quaternion rotation);
                int n = Physics.OverlapBoxNonAlloc(centre, half + Vector3.one * 0.03f, overlapHits, rotation, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                for (int h = 0; h < n; h++)
                {
                    Collider c = overlapHits[h];
                    if (c == null || c == obstacle || c.transform.IsChildOf(root)) continue;
                    return true;
                }
            }
            return false;
        }

        private Vector3 ContactPoint()
        {
            if (rollRun) return rampFoot;
            Vector3 centre = car.Body.position + Vector3.up * 0.6f;
            return obstacle != null ? obstacle.ClosestPoint(centre) : centre + approach * car.HalfLength;
        }

        // ---------------------------------------------------------------- profiler

        private void StartRecorders()
        {
            StopRecorders();
            mainRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Internal, "Main Thread", 4);
            gcRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame", 4);
            mainValid = mainRecorder.Valid;
            gcValid = gcRecorder.Valid;
        }

        private void StopRecorders()
        {
            if (mainRecorder.Valid) mainRecorder.Dispose();
            if (gcRecorder.Valid) gcRecorder.Dispose();
            mainRecorder = default;
            gcRecorder = default;
        }

        /// <summary>The last finished frame's main-thread time and GC bytes, against the step it ran; frames that held a
        /// capture (rendering and reading back the views) are marked so the metrics leave them out.</summary>
        private void RecordFrame()
        {
            if (frames >= Cap) return;
            frameStep[frames] = steps - 2;
            frameMainNs[frames] = mainRecorder.Valid ? mainRecorder.LastValue : -1;
            frameGc[frames] = gcRecorder.Valid ? gcRecorder.LastValue : -1;
            frameDirty[frames] = capturedThisTick;
            frames++;
        }

        // ---------------------------------------------------------------- cameras and capture

        private void MakeCameras()
        {
            DestroyCameras();
            toolCameras = new Camera[views.Length];
            for (int v = 0; v < views.Length; v++)
            {
                if (views[v] == "driver") continue;
                var go = new GameObject("Crash Sequence Camera " + views[v]);
                Camera cam = go.AddComponent<Camera>();
                cam.CopyFrom(view);
                cam.enabled = false;
                cam.targetTexture = null;
                cam.stereoTargetEye = StereoTargetEyeMask.None;
                cam.fieldOfView = 50f;
                foreach (Component c in view.GetComponents<Component>())
                {
                    if (c == null || c.GetType().Name != "UniversalAdditionalCameraData") continue;
                    Component copy = go.GetComponent(c.GetType());
                    if (copy == null) copy = go.AddComponent(c.GetType());
                    EditorUtility.CopySerialized(c, copy);
                }
                toolCameras[v] = cam;
            }
        }

        private void DestroyCameras()
        {
            if (toolCameras == null) return;
            foreach (Camera cam in toolCameras)
                if (cam != null) Object.Destroy(cam.gameObject);
            toolCameras = null;
        }

        /// <summary>Places the tool cameras once per run around the (predicted) impact point.</summary>
        private void PlaceCameras(Vector3 at)
        {
            camerasPlaced = true;
            Vector3 right = Vector3.Cross(Vector3.up, approach).normalized;
            float outsideDistance = 6.5f, sideDistance = 7f, topHeight = 8f;
            if (rollRun)
            {
                // The car tumbles on past the ramp: aim further down the path and stand further back.
                at = rampFoot + approach * 8.5f;
                outsideDistance = 11f;
                sideDistance = 13f;
                topHeight = 15f;
            }
            at.y = Mathf.Clamp(at.y, groundY + 0.4f, groundY + 1f);
            impactPoint = at;
            float a = 35f * Mathf.Deg2Rad;
            // The side pole strikes the car's far (driver's) side: that view looks back from beyond the pole.
            Vector3 outside = at + ((farSide ? approach : -approach) * Mathf.Cos(a) + right * Mathf.Sin(a)) * outsideDistance;
            outside.y = groundY + 1.4f;
            Vector3 side = at + right * sideDistance;
            side.y = groundY + 1.4f;
            Vector3 top = new Vector3(at.x, groundY + topHeight, at.z);
            for (int v = 0; v < views.Length; v++)
            {
                Camera cam = toolCameras != null ? toolCameras[v] : null;
                if (cam == null) continue;
                Transform t = cam.transform;
                switch (views[v])
                {
                    case "outside": t.SetPositionAndRotation(outside, Quaternion.LookRotation(at - outside, Vector3.up)); break;
                    case "side": t.SetPositionAndRotation(side, Quaternion.LookRotation(at - side, Vector3.up)); break;
                    case "top": t.SetPositionAndRotation(top, Quaternion.LookRotation(Vector3.down, approach)); break;
                }
            }
            WriteLine("CAMERAS " + carKey + ": impact point " + V(at) + ", outside at " + V(outside) + ", side at " + V(side) + ", top at " + V(top));
        }

        /// <summary>Renders every view now (the same frame) into its buffer for time slot <paramref name="j"/>.</summary>
        private void Capture(int j, int latest)
        {
            capturedThisTick = true;
            for (int v = 0; v < views.Length; v++)
            {
                Camera cam = views[v] == "driver" ? view : toolCameras != null ? toolCameras[v] : null;
                int slot = v * times.Length + j;
                if (cam == null) continue;
                RenderTexture previous = cam.targetTexture;
                cam.targetTexture = msaa;
                cam.aspect = (float)ShotWidth / ShotHeight;
                try { cam.Render(); }
                finally
                {
                    cam.targetTexture = previous;
                    if (cam == view) cam.ResetAspect();
                }
                Graphics.Blit(msaa, resolved);
                RenderTexture active = RenderTexture.active;
                RenderTexture.active = resolved;
                readback.ReadPixels(new Rect(0f, 0f, ShotWidth, ShotHeight), 0, 0, false);
                RenderTexture.active = active;
                readback.GetRawTextureData<byte>().CopyTo(buffers[slot]);
                captured[slot] = true;
                captureStep[slot] = latest;
            }
            timeTaken[j] = true;
        }

        // ---------------------------------------------------------------- after the run: images, sheet, metrics

        private static float Luminance(byte[] data)
        {
            double sum = 0;
            int n = 0;
            for (int i = 0; i + 2 < data.Length; i += 3 * 7)
            {
                sum += 0.2126 * data[i] + 0.7152 * data[i + 1] + 0.0722 * data[i + 2];
                n++;
            }
            return n == 0 ? 0f : (float)(sum / (n * 255.0));
        }

        private void WriteRun(RunSpec run, string label)
        {
            string folder = Path.Combine(output, carKey, run.Name);
            Directory.CreateDirectory(folder);
            var sheet = new Image(times.Length * TileWidth, views.Length * TileHeight);
            var shotLines = new StringBuilder();
            for (int v = 0; v < views.Length; v++)
                for (int j = 0; j < times.Length; j++)
                {
                    int slot = v * times.Length + j;
                    string file = views[v] + "_" + TimeLabel(times[j]) + ".png";
                    int x0 = j * TileWidth, y0 = v * TileHeight;
                    if (!captured[slot])
                    {
                        imagesMissing++;
                        Fail(label + ": no " + views[v] + " image at " + TimeLabel(times[j]));
                        sheet.Fill(x0, y0, TileWidth, TileHeight, 60, 0, 0);
                    }
                    else
                    {
                        byte[] data = buffers[slot];
                        float luminance = Luminance(data);
                        File.WriteAllBytes(Path.Combine(folder, file), ImageConversion.EncodeArrayToPNG(data, GraphicsFormat.R8G8B8_SRGB, ShotWidth, ShotHeight));
                        imagesWritten++;
                        // A flip run shows the test drive's own rollover recovery, whose fade to black is expected.
                        if (luminance <= 0.02f && run.Obstacle != "flip")
                        {
                            imagesBlack++;
                            Fail(label + ": black image " + views[v] + " " + TimeLabel(times[j]) + " (mean luminance " + luminance.ToString("0.0000", Inv) + ")");
                        }
                        int offset = captureStep[slot] - (times[j] < 0f ? negativeStep[j] : t0Step + Mathf.RoundToInt(times[j] / dt));
                        shotLines.Append(shotLines.Length > 0 ? ", " : "").Append(views[v]).Append(' ').Append(TimeLabel(times[j])).Append(" step ")
                                 .Append(captureStep[slot]).Append(offset != 0 ? " (" + offset + " late)" : "").Append(" lum ").Append(luminance.ToString("0.000", Inv));
                        // 3 x 3 box filter down to the tile.
                        for (int y = 0; y < TileHeight; y++)
                            for (int x = 0; x < TileWidth; x++)
                            {
                                int r = 0, g = 0, b = 0;
                                for (int dy = 0; dy < 3; dy++)
                                {
                                    int row = ShotHeight - 1 - (y * 3 + dy);
                                    int k = (row * ShotWidth + x * 3) * 3;
                                    r += data[k] + data[k + 3] + data[k + 6];
                                    g += data[k + 1] + data[k + 4] + data[k + 7];
                                    b += data[k + 2] + data[k + 5] + data[k + 8];
                                }
                                int o = sheet.Index(x0 + x, y0 + y);
                                sheet.Data[o] = (byte)(r / 9);
                                sheet.Data[o + 1] = (byte)(g / 9);
                                sheet.Data[o + 2] = (byte)(b / 9);
                            }
                    }
                    sheet.Darken(x0, y0, TileWidth, LabelStrip, 0.2f);
                    sheet.Text(carKey + "  " + run.Name + "  " + views[v] + "  " + TimeLabel(times[j]), x0 + 4, y0 + 4, 1, 255, 255, 255);
                }
            string sheetsFolder = Path.Combine(output, "sheets");
            Directory.CreateDirectory(sheetsFolder);
            string sheetName = carKey + "_" + run.Name + ".png";
            File.WriteAllBytes(Path.Combine(sheetsFolder, sheetName), sheet.Png());
            WriteLine("SHOTS " + label + ": " + shotLines);

            string compareRel = null;
            if (before.Length > 0)
            {
                string beforeSheet = Path.Combine(before, "sheets", sheetName);
                if (File.Exists(beforeSheet))
                {
                    Image old = Image.Load(beforeSheet);
                    if (old != null)
                    {
                        const int bar = 24;
                        var compare = new Image(Mathf.Max(old.Width, sheet.Width), old.Height + sheet.Height + bar * 2);
                        compare.Fill(0, 0, compare.Width, bar, 20, 20, 20);
                        compare.Text("BEFORE  " + carKey + "  " + run.Name, 6, 5, 2, 255, 210, 120);
                        compare.Paste(old, 0, bar);
                        compare.Fill(0, bar + old.Height, compare.Width, bar, 20, 20, 20);
                        compare.Text("AFTER  " + carKey + "  " + run.Name, 6, bar + old.Height + 5, 2, 140, 230, 140);
                        compare.Paste(sheet, 0, bar * 2 + old.Height);
                        string compareFolder = Path.Combine(output, "compare");
                        Directory.CreateDirectory(compareFolder);
                        File.WriteAllBytes(Path.Combine(compareFolder, sheetName), compare.Png());
                        compareRel = "compare/" + sheetName;
                        WriteLine("COMPARE " + label + ": " + compareRel);
                    }
                }
                else WriteLine("NOTE " + label + ": no before sheet " + beforeSheet);
            }

            string metrics = Metrics(run, out string summary);
            File.AppendAllText(Path.Combine(output, "metrics.csv"), metrics + "\n");
            WriteLine("METRICS " + metrics);
            index.Add(new IndexEntry { Car = carKey, Run = run.Name, Sheet = "sheets/" + sheetName, Compare = compareRel, Metrics = metrics, Summary = summary });
        }

        private static string Csv(string text)
        {
            text = Clean(text);
            return text.IndexOfAny(new[] { ',', '"' }) >= 0 ? "\"" + text.Replace("\"", "\"\"") + "\"" : text;
        }

        private string Metrics(RunSpec run, out string summary)
        {
            var notes = new List<string>();
            float impactKmh = float.NaN, dv = float.NaN, peak = float.NaN, mean = float.NaN, pulse = float.NaN, rebound = float.NaN;
            float maxUp = float.NaN, maxPitch = float.NaN, maxRoll = float.NaN, preOffset = float.NaN;
            int last = Mathf.Min(steps, Cap) - 1;
            if (t0Step >= 0 && t0Step <= last)
            {
                int before0 = Mathf.Max(0, t0Step - 1);
                float v0 = along[before0];
                impactKmh = v0 * 3.6f;
                int cap = Mathf.Min(last, t0Step + Mathf.RoundToInt(0.5f / dt));
                int end = -1;
                for (int i = t0Step; i <= cap; i++)
                    if (closing[i] <= 0f) { end = i; break; }
                if (end < 0)
                {
                    end = cap;
                    notes.Add("still closing after 0.5 s");
                }
                dv = v0 - along[end];
                pulse = (end - t0Step + 1) * dt;
                mean = dv / pulse / 9.81f;
                peak = 0f;
                for (int i = t0Step; i <= end; i++) peak = Mathf.Max(peak, (along[Mathf.Max(0, i - 1)] - along[i]) / dt / 9.81f);
                float lowest = 0f;
                for (int i = end; i <= Mathf.Min(last, end + Mathf.RoundToInt(0.3f / dt)); i++) lowest = Mathf.Min(lowest, along[i]);
                rebound = -lowest;
                maxUp = float.NegativeInfinity;
                maxPitch = maxRoll = 0f;
                for (int i = t0Step; i <= Mathf.Min(last, t0Step + Mathf.RoundToInt(3f / dt)); i++)
                {
                    maxUp = Mathf.Max(maxUp, upSpeed[i]);
                    maxPitch = Mathf.Max(maxPitch, Mathf.Abs(pitchRate[i]));
                    maxRoll = Mathf.Max(maxRoll, Mathf.Abs(rollRate[i]));
                }
                for (int j = 0; j < times.Length; j++)
                    if (times[j] < 0f && negativeStep[j] >= 0)
                    {
                        preOffset = (t0Step - negativeStep[j]) * dt;
                        break;
                    }
                pulse *= 1000f;
            }
            if (rollRun && noRollover) notes.Add("no rollover: T0 taken 2.5 s after the ramp");
            if (t0FromContact) notes.Add("T0 from the physics contact report (the car's boxes were already out of the obstacle)");
            if (t0FromDrop) notes.Add("T0 from a speed drop, not an overlap with " + (obstacle != null ? obstacle.name : "the obstacle"));
            if (dynamicObstacle) notes.Add("struck " + (obstacle != null ? obstacle.name : "nothing") + " (" + obstacleSwaps + " obstacle changes on the approach)");
            if (rollRun && t0Step >= 0) notes.Add("min up.y " + F2(MinUp()));
            // Main-thread time and GC after T0, leaving out the frames that held a capture.
            long mainMax = -1, gc = 0;
            int excluded = 0, counted = 0;
            int mainEnd = t0Step + Mathf.RoundToInt(0.5f / dt), gcEnd = t0Step + Mathf.RoundToInt(3f / dt);
            for (int f = 0; f < frames && t0Step >= 0; f++)
            {
                int s = frameStep[f];
                if (s < t0Step || s > gcEnd) continue;
                if (frameDirty[f]) { excluded++; continue; }
                counted++;
                if (frameGc[f] > 0) gc += frameGc[f];
                if (s <= mainEnd && frameMainNs[f] > mainMax) mainMax = frameMainNs[f];
            }
            if (!mainValid || mainMax <= 0) notes.Add("main-thread recorder gave no value");
            object vehicleCrush = car;
            string Crush(string field, string property)
            {
                float v = Number(vehicleCrush, field);
                if (float.IsNaN(v)) v = Number(deform, property);
                return float.IsNaN(v) ? "na" : v.ToString("0.000", Inv);
            }
            Component parts = car.GetComponent("TestDriveCarParts");
            Component glass = car.GetComponent("TestDriveCarGlass");
            var lamps = new StringBuilder();
            Component lampState = car.GetComponent("TestDriveLampState");
            if (Member(lampState, "Broken") is bool[] broken)
                for (int i = 0; i < broken.Length; i++) lamps.Append(broken[i] ? '1' : '0');
            else lamps.Append("na");
            var wheels = new StringBuilder();
            foreach (object w in car.Wheels)
            {
                if (wheels.Length > 0) wheels.Append(' ');
                wheels.Append("toe ").Append(F2(Number(w, "toe"))).Append(" camber ").Append(F2(Number(w, "camber"))).Append(Member(w, "broken") is bool br && br ? " broken" : "");
            }
            Type latticeType = FindType("TestDriveLattice");
            Component lattice = latticeType != null ? car.GetComponentInChildren(latticeType) : null;
            string latticeText = latticeType == null ? "na (no TestDriveLattice)" : lattice == null ? "na (none on the car)" : Call(lattice, "Describe");
            string N(float v, string format) => float.IsNaN(v) || float.IsInfinity(v) ? "na" : v.ToString(format, Inv);
            var line = new StringBuilder();
            line.Append(Csv(carKey)).Append(',').Append(Csv(run.Name)).Append(',').Append(QualitySettings.GetQualityLevel()).Append(',')
                .Append(F(bench.LaunchKmh)).Append(',').Append(t0Step).Append(',').Append(N(t0Step * dt, "0.000")).Append(',').Append(N(preOffset, "0.000")).Append(',')
                .Append(N(impactKmh, "0.00")).Append(',').Append(N(dv, "0.000")).Append(',').Append(N(peak, "0.00")).Append(',').Append(N(mean, "0.00")).Append(',')
                .Append(N(pulse, "0.0")).Append(',').Append(N(rebound, "0.000")).Append(',').Append(N(maxUp, "0.000")).Append(',').Append(N(maxPitch, "0.000")).Append(',')
                .Append(N(maxRoll, "0.000")).Append(',')
                .Append(Crush("crushFront", "CrushFront")).Append(',').Append(Crush("crushRear", "CrushRear")).Append(',')
                .Append(Crush("crushLeft", "CrushLeft")).Append(',').Append(Crush("crushRight", "CrushRight")).Append(',')
                .Append(F2(car.EngineHealth)).Append(',')
                .Append(Csv(parts != null ? Call(parts, "Status") : "na")).Append(',').Append(Csv(glass != null ? Call(glass, "Status") : "na")).Append(',')
                .Append(Csv(lamps.ToString())).Append(',').Append(Csv(wheels.ToString())).Append(',')
                .Append(Csv(deform != null ? Call(deform, "Describe") : "na")).Append(',').Append(Csv(latticeText)).Append(',')
                .Append(mainMax >= 0 ? (mainMax / 1e6).ToString("0.00", Inv) : "na").Append(',').Append(gcValid && counted > 0 ? gc.ToString(Inv) : "na").Append(',')
                .Append(excluded).Append(',').Append(Csv(string.Join("; ", notes)));
            summary = "T0 step " + t0Step + " (" + N(t0Step * dt, "0.000") + " s after the launch), impact " + N(impactKmh, "0.0") + " km/h, dv " + N(dv, "0.00") +
                      " m/s, peak " + N(peak, "0.0") + " g, mean " + N(mean, "0.0") + " g, pulse " + N(pulse, "0") + " ms, rebound " + N(rebound, "0.00") +
                      " m/s, max up " + N(maxUp, "0.00") + " m/s, pitch " + N(maxPitch, "0.00") + " roll " + N(maxRoll, "0.00") + " rad/s; crush F " +
                      Crush("crushFront", "CrushFront") + " R " + Crush("crushRear", "CrushRear") + " L " + Crush("crushLeft", "CrushLeft") + " R " +
                      Crush("crushRight", "CrushRight") + " m, engine " + F2(car.EngineHealth) + "; main thread max " +
                      (mainMax >= 0 ? (mainMax / 1e6).ToString("0.00", Inv) : "na") + " ms, GC " + (gcValid && counted > 0 ? gc.ToString(Inv) : "na") + " B" +
                      (notes.Count > 0 ? "; " + string.Join("; ", notes) : "");
            return line.ToString();
        }

        private float MinUp()
        {
            float m = 1f;
            for (int i = Mathf.Max(0, rampStep); i < Mathf.Min(steps, Cap); i++) m = Mathf.Min(m, upY[i]);
            return m;
        }

        private void WriteIndex()
        {
            var html = new StringBuilder();
            html.Append("<!DOCTYPE html>\n<html><head><meta charset=\"utf-8\"><title>Test drive crash sequences</title>\n")
                .Append("<style>body{font-family:sans-serif;background:#1b1b1b;color:#ddd;margin:16px}img{max-width:100%;display:block}")
                .Append("pre{white-space:pre-wrap;font-size:12px;color:#aaa}h2{border-bottom:1px solid #555}a{color:#9cf}</style></head><body>\n")
                .Append("<h1>Test drive crash sequences</h1>\n<p>").Append(Html(output)).Append(", quality ").Append(QualitySettings.GetQualityLevel())
                .Append(", ").Append(night ? "22:00" : "13:00").Append(", views ").Append(Html(string.Join(", ", views))).Append(", times ")
                .Append(Html(string.Join(", ", Array.ConvertAll(times, TimeLabel)))).Append(". Metrics: <a href=\"metrics.csv\">metrics.csv</a></p>\n");
            string current = null;
            foreach (IndexEntry e in index)
            {
                if (e.Car != current)
                {
                    current = e.Car;
                    html.Append("<h2>").Append(Html(e.Car)).Append("</h2>\n");
                }
                html.Append("<h3>").Append(Html(e.Car + " " + e.Run)).Append("</h3>\n<a href=\"").Append(Html(e.Sheet)).Append("\"><img src=\"")
                    .Append(Html(e.Sheet)).Append("\"></a>\n");
                if (e.Compare != null) html.Append("<p><a href=\"").Append(Html(e.Compare)).Append("\">before and after</a></p>\n");
                html.Append("<p>").Append(Html(e.Summary ?? "")).Append("</p>\n<pre>").Append(Html(e.Metrics)).Append("</pre>\n");
            }
            html.Append("</body></html>\n");
            File.WriteAllText(Path.Combine(output, "index.html"), html.ToString());
        }

        private static string Html(string text) => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");

        // ---------------------------------------------------------------- street and light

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

        /// <summary>People, cyclists, shoppers, birds and traffic out of the way; signals frozen.</summary>
        /// <summary>Holds the test drive's rollover recovery off (true) or gives it back (false, the flag's earlier value).</summary>
        private void HoldRecovery(bool on)
        {
            if (on == holdRecovery) return;
            holdRecovery = on;
            if (suppressRecoveryField == null) return;
            if (on)
            {
                suppressRecoveryWas = (bool)suppressRecoveryField.GetValue(null);
                suppressRecoveryField.SetValue(null, true);
            }
            else suppressRecoveryField.SetValue(null, suppressRecoveryWas);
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
            car.SetLights(world.IsNight);
        }
    }
}
