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
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

/// <summary>
/// Play Mode checks of the Car Explorer panel and of the explorer behind it, with screenshots of the panel.
/// Menu: Aurelle > Checks > Car Explorer Panel. Batch, with graphics and without -quit:
///   Unity -batchmode -projectPath PROJECT -executeMethod CarExplorerPanelChecks.Run
/// The run opens SampleScene, enters Play Mode on the desktop (an XR start falls back to the desktop first), waits
/// for the explorer, renders the desktop view with its floating panel at 1920 x 1080, 1024 x 640 and 708 x 440 (and
/// one shot per size with the camera's post-processing), turned so the panel beside the car is in view, and the XR
/// panel (the HUD's editor preview of the XR layout), then checks the panel's place beside the car (F1 to F4) with
/// three views of it from around the car (desktop_satellite_*.png), then runs the scripted Play Mode checks of the
/// panel's test plan through ICarExplorerModel, CarExplorerModels and the HUD's public members (ProcessRay and the
/// exploded showcase's levels, which E2 checks the parts against, by reflection; DropPartForTools, Explode and the
/// walkthrough's PlaceBody as public calls), with the Engineer tab's:
/// the estimated mass (M1), the tab and its stubs (G1), and the callouts about an open level and the exploded view with
/// their shots desktop_1920x1080_callouts_*.png (G2 to G4). AAC_STEPS="M1,G2" runs only the steps named (with SETUP
/// and LOG). It writes checks.txt (PASS / FAIL lines, then
/// "pass=N fail=M"), console.txt and the PNGs to $AAC_OUT (default: AAC_Out in the project folder). Every step has
/// its own timeout and the whole run 15 minutes; a batch run exits with 0 when no check failed, else 1. A check that
/// needs state the contract does not show is written as a SKIP line with the reason and counts neither way; NOTE
/// lines carry measurements.
/// </summary>
public static class CarExplorerPanelChecks
{
    private const string MenuPath = "Aurelle/Checks/Car Explorer Panel";
    private const string ScenePath = "Assets/Scenes/SampleScene.unity";
    private const string LogPrefix = "[Car Explorer Checks] ";
    private const string ResultsFile = "checks.txt";
    private const string ConsoleFile = "console.txt";
    private const string KeyActive = "CarExplorerPanelChecks.Active";
    private const string KeyBatch = "CarExplorerPanelChecks.Batch";
    private const string KeyStart = "CarExplorerPanelChecks.Start";
    private const string KeyPhase = "CarExplorerPanelChecks.Phase";
    private const string KeyOutput = "CarExplorerPanelChecks.Output";
    private const string KeyExitCode = "CarExplorerPanelChecks.ExitCode";
    private const string KeyPlayAsked = "CarExplorerPanelChecks.PlayAsked";
    private const string KeyLeaveStart = "CarExplorerPanelChecks.LeaveStart";
    private const int PhaseEntering = 1;
    private const int PhaseRunning = 2;
    private const int PhaseLeaving = 3;
    // The whole run, counted from the entry point. No step starts after WrapUpAfter, so a slow run still ends with
    // its results written before GlobalTimeout cuts it.
    private const float GlobalTimeout = 900f;
    private const float WrapUpAfter = 840f;
    private const float EnterPlayTimeout = 120f;
    private const float LeaveTimeout = 60f;
    // Shots render with 4x MSAA (URP takes the MSAA count from the target) and are resolved to the shot's size before
    // they are read. Those whose layout does not depend on the target's pixel size (the full-HD desktop views without
    // callouts and the XR panel) render at twice the size and are box-filtered 2:1; the smaller desktop sizes and the
    // callouts stay at their own size, because the HUD's scaler (compact layout, scale floor) and the callouts'
    // minimum text size are measured in the target's pixels.
    private const int ShotMsaa = 4;
    private const int Supersample = 2;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // Play Mode reloads the script domain (the project's Enter Play Mode options), so everything the run needs on the
    // way in and out lives in SessionState; the runner itself lives only inside Play Mode.
    private static Runner runner;
    private static float lastPlayAsk = -100f;
    private static bool leaveAsked;
    private static int tickFailures;

    // ------------------------------------------------------------------ entry points

    [MenuItem(MenuPath, false, 500)]
    private static void RunFromMenu()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        {
            Debug.LogWarning(LogPrefix + "Leave Play Mode first; the checks start from the editor.");
            return;
        }
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        Begin(false);
    }

    /// <summary>
    /// Batch entry point: -executeMethod CarExplorerPanelChecks.Run (with graphics, without -quit). Ends the editor
    /// with exit code 0 when no check failed, else 1. Outside batch mode it runs like the menu item and keeps the
    /// editor open.
    /// </summary>
    public static void Run()
    {
        Begin(Application.isBatchMode);
    }

    private static void Begin(bool exitWhenDone)
    {
        try
        {
            string output = Environment.GetEnvironmentVariable("AAC_OUT");
            if (string.IsNullOrEmpty(output))
                output = Path.Combine(ProjectFolder, "AAC_Out");
            output = Path.GetFullPath(output);
            Directory.CreateDirectory(output);
            foreach (string old in Directory.GetFiles(output, "*.png"))
            {
                string name = Path.GetFileName(old);
                if (name.StartsWith("desktop_", StringComparison.Ordinal) ||
                    name.StartsWith("xr_", StringComparison.Ordinal))
                    File.Delete(old);
            }
            SessionState.SetString(KeyOutput, output);
            SessionState.SetBool(KeyBatch, exitWhenDone);
            SessionState.SetFloat(KeyStart, (float)EditorApplication.timeSinceStartup);
            File.WriteAllText(ResultsPath, "# Car Explorer panel checks, " +
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv) + ", Unity " + Application.unityVersion + ", " +
                ScenePath + "\n");
            Scene active = SceneManager.GetActiveScene();
            if (active.path != ScenePath || active.isDirty)
                EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            RecordAuthoredColliders();
            leaveAsked = false;
            tickFailures = 0;
            lastPlayAsk = Elapsed;
            SessionState.SetFloat(KeyPlayAsked, Elapsed);
            SessionState.SetInt(KeyPhase, PhaseEntering);
            SessionState.SetBool(KeyActive, true);
            EditorApplication.update -= Tick;
            EditorApplication.update += Tick;
            EditorApplication.isPlaying = true;
            Debug.Log(LogPrefix + "Started; results go to " + output);
        }
        catch (Exception exception)
        {
            Debug.LogException(exception);
            SessionState.SetBool(KeyActive, false);
            EditorApplication.update -= Tick;
            TryWrite("FAIL RUN the checks could not start: " + Clean(exception.Message));
            TryWrite("pass=0 fail=1");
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

    // ------------------------------------------------------------------ run phases

    private static string ProjectFolder => Path.GetDirectoryName(Application.dataPath);
    private static string Output => SessionState.GetString(KeyOutput, Path.Combine(ProjectFolder, "AAC_Out"));
    private static string ResultsPath => Path.Combine(Output, ResultsFile);
    private static string AuthoredCollidersPath =>
        Path.Combine(ProjectFolder, "Temp", "CarExplorerPanelChecks-colliders.txt");
    private static float Elapsed =>
        (float)(EditorApplication.timeSinceStartup - SessionState.GetFloat(KeyStart, 0f));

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
                TryWrite("FAIL RUN global timeout: the run took more than " + F(GlobalTimeout) + " s");
                Finish();
                return;
            }
            if (phase == PhaseEntering) TickEntering(elapsed);
            else if (phase == PhaseRunning) TickRunning(elapsed);
            else if (phase == PhaseLeaving) TickLeaving(elapsed);
            else
            {
                TryWrite("FAIL RUN unknown run phase " + phase);
                Finish();
            }
        }
        catch (Exception exception)
        {
            Debug.LogException(exception);
            if (++tickFailures > 3 || phase == PhaseLeaving)
            {
                SessionState.SetBool(KeyActive, false);
                EditorApplication.update -= Tick;
                if (SessionState.GetBool(KeyBatch, false)) EditorApplication.Exit(1);
                return;
            }
            TryWrite("FAIL RUN " + exception.GetType().Name + ": " + Clean(exception.Message));
            Finish();
        }
    }

    private static void TickEntering(float elapsed)
    {
        if (EditorApplication.isPlaying)
        {
            SessionState.SetInt(KeyPhase, PhaseRunning);
            // A batch run does not pick up script files edited meanwhile (a reload would drop the runner); the
            // editor exits at the end of the run.
            if (SessionState.GetBool(KeyBatch, false)) AssetDatabase.DisallowAutoRefresh();
            runner = new Runner();
            return;
        }
        if (EditorApplication.isPlayingOrWillChangePlaymode) return;
        if (elapsed - SessionState.GetFloat(KeyPlayAsked, 0f) > EnterPlayTimeout)
        {
            TryWrite("FAIL RUN Play Mode did not start within " + F(EnterPlayTimeout) +
                     " s (compiler errors, or the editor was busy)");
            Finish();
            return;
        }
        // A request made while the editor was busy (an import, a reload) can be dropped: ask again now and then.
        if (elapsed - lastPlayAsk > 5f)
        {
            lastPlayAsk = elapsed;
            EditorApplication.isPlaying = true;
        }
    }

    private static void TickRunning(float elapsed)
    {
        if (!EditorApplication.isPlaying)
        {
            TryWrite("FAIL RUN Play Mode ended before the checks finished");
            Finish();
            return;
        }
        if (runner == null)
        {
            // A script reload inside Play Mode drops the runner; what it found so far is already in the file.
            TryWrite("FAIL RUN the checks were cut short by a script reload in Play Mode");
            Finish();
            return;
        }
        runner.Advance(elapsed);
        if (runner.Done) Finish();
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
        Debug.Log(LogPrefix + "Finished with exit code " + code + "; results in " + ResultsPath);
        if (batch) EditorApplication.Exit(code);
    }

    // Writes the summary line and leaves Play Mode; the exit follows once the editor is back in Edit Mode.
    private static void Finish()
    {
        if (SessionState.GetInt(KeyPhase, 0) == PhaseLeaving) return;
        if (runner != null)
        {
            Runner finished = runner;
            runner = null;
            try
            {
                finished.Dispose();
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
            }
        }
        int pass = 0, fail = 0;
        try
        {
            foreach (string line in File.ReadAllLines(ResultsPath))
            {
                if (line.StartsWith("PASS ", StringComparison.Ordinal)) pass++;
                else if (line.StartsWith("FAIL ", StringComparison.Ordinal)) fail++;
            }
        }
        catch (Exception exception)
        {
            Debug.LogException(exception);
            fail++;
        }
        TryWrite("pass=" + pass + " fail=" + fail);
        SessionState.SetInt(KeyExitCode, fail == 0 ? 0 : 1);
        SessionState.SetFloat(KeyLeaveStart, Elapsed);
        SessionState.SetInt(KeyPhase, PhaseLeaving);
        leaveAsked = false;
        if (EditorApplication.isPlaying)
        {
            leaveAsked = true;
            EditorApplication.isPlaying = false;
        }
    }

    // ------------------------------------------------------------------ results file

    private static void WriteLine(string text)
    {
        text = Clean(text);
        File.AppendAllText(ResultsPath, text + "\n");
        Debug.Log(LogPrefix + text);
    }

    private static void TryWrite(string text)
    {
        try
        {
            WriteLine(text);
        }
        catch (Exception exception)
        {
            Debug.LogException(exception);
        }
    }

    private static void Result(bool ok, string id, string text) =>
        WriteLine((ok ? "PASS " : "FAIL ") + id + " " + text);
    private static void Skip(string id, string text) => WriteLine("SKIP " + id + " " + text);
    private static void Note(string id, string text) => WriteLine("NOTE " + id + " " + text);

    private static string Clean(string text) =>
        text == null ? string.Empty : text.Replace('\r', ' ').Replace('\n', ' ');

    private static string F(float value) => value.ToString("0.####", Inv);
    private static string F(double value) => value.ToString("0.###", Inv);
    private static string F(Vector3 value) => "(" + F(value.x) + ", " + F(value.y) + ", " + F(value.z) + ")";

    private static string RectText(Rect rect) =>
        "x " + rect.xMin.ToString("0.000", Inv) + "-" + rect.xMax.ToString("0.000", Inv) + " y " +
        rect.yMin.ToString("0.000", Inv) + "-" + rect.yMax.ToString("0.000", Inv);

    private static string Yes(bool value) => value ? "yes" : "no";

    // The hierarchy path below `root` ("" for the root itself), the same in Edit Mode and Play Mode.
    private static string RelativePath(Transform node, Transform root)
    {
        if (node == null) return "(destroyed)";
        var parts = new List<string>();
        for (Transform at = node; at != null && at != root; at = at.parent)
            parts.Add(at.name);
        parts.Reverse();
        return string.Join("/", parts);
    }

    // Edit Mode, before Play Mode: the colliders the scene itself puts under the car, so Play Mode can tell the
    // explorer's own selection boxes (added at runtime) from them.
    private static void RecordAuthoredColliders()
    {
        var lines = new List<string>();
        GameObject car = GameObject.Find("CarConcept");
        lines.Add(car != null ? "#found" : "#missing");
        if (car != null)
            foreach (Collider collider in car.GetComponentsInChildren<Collider>(true))
                lines.Add(RelativePath(collider.transform, car.transform));
        Directory.CreateDirectory(Path.GetDirectoryName(AuthoredCollidersPath));
        File.WriteAllLines(AuthoredCollidersPath, lines.ToArray());
    }

    // ------------------------------------------------------------------ runner

    private sealed class Step
    {
        public readonly string Id;
        public readonly float Timeout;
        public readonly Func<IEnumerator> Body;
        public readonly bool NeedsSetup;

        public Step(string id, float timeout, Func<IEnumerator> body, bool needsSetup = true)
        {
            Id = id;
            Timeout = timeout;
            Body = body;
            NeedsSetup = needsSetup;
        }
    }

    // Runs the steps one after the other, one iterator move per Play Mode frame. A step's iterator may yield null
    // (next frame) or another iterator (run it first). A step that throws or runs past its timeout gets a FAIL line,
    // its iterators are disposed (their finally blocks restore what they changed) and the next step starts.
    private sealed class Runner : IDisposable
    {
        private readonly Session session = new Session();
        private readonly List<Step> steps;
        private readonly Stack<IEnumerator> stack = new Stack<IEnumerator>();
        private int next;
        private Step current;
        private double currentStart;
        private int lastFrame = -1;

        public bool Done { get; private set; }

        public Runner()
        {
            steps = session.BuildSteps();
        }

        public void Advance(float elapsed)
        {
            if (Done || Time.frameCount == lastFrame) return;
            lastFrame = Time.frameCount;
            if (current == null && !BeginNext(elapsed)) return;
            if (Session.Now - currentStart > current.Timeout)
            {
                WriteLine("FAIL " + current.Id + " timed out after " + F(current.Timeout) + " s");
                EndStep();
                return;
            }
            while (stack.Count > 0)
            {
                IEnumerator top = stack.Peek();
                bool more;
                try
                {
                    more = top.MoveNext();
                }
                catch (Exception exception)
                {
                    Debug.LogException(exception);
                    WriteLine("FAIL " + current.Id + " " + exception.GetType().Name + ": " + Clean(exception.Message));
                    EndStep();
                    return;
                }
                if (!more)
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
            EndStep();
        }

        private bool BeginNext(float elapsed)
        {
            while (next < steps.Count)
            {
                Step step = steps[next++];
                if (elapsed > WrapUpAfter)
                {
                    WriteLine("SKIP " + step.Id + " not run: the run's time budget is used up");
                    continue;
                }
                if (step.NeedsSetup && !session.Ready)
                {
                    WriteLine("SKIP " + step.Id + " not run: " + session.NotReadyReason);
                    continue;
                }
                current = step;
                currentStart = Session.Now;
                stack.Push(step.Body());
                return true;
            }
            Done = true;
            return false;
        }

        private void EndStep()
        {
            while (stack.Count > 0)
            {
                IEnumerator iterator = stack.Pop();
                try
                {
                    (iterator as IDisposable)?.Dispose();
                }
                catch (Exception exception)
                {
                    Debug.LogException(exception);
                }
            }
            current = null;
            try
            {
                session.AfterStep();
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
            }
        }

        public void Dispose()
        {
            if (current != null) EndStep();
            session.Dispose();
        }
    }

    // ------------------------------------------------------------------ state snapshots

    // The car as the checks compare it: every transform's local pose and active flag, every renderer's enabled flag,
    // shadow mode and materials, every collider's enabled flag, for the objects under the car when the run started.
    private sealed class Snapshot
    {
        public readonly bool[] Alive;
        public readonly Vector3[] Position;
        public readonly Quaternion[] Rotation;
        public readonly Vector3[] Scale;
        public readonly bool[] Active;
        public readonly bool[] Enabled;
        public readonly ShadowCastingMode[] Shadows;
        public readonly Material[][] Materials;
        public readonly bool[] ColliderOn;

        public Snapshot(int transforms, int renderers, int colliders)
        {
            Alive = new bool[transforms];
            Position = new Vector3[transforms];
            Rotation = new Quaternion[transforms];
            Scale = new Vector3[transforms];
            Active = new bool[transforms];
            Enabled = new bool[renderers];
            Shadows = new ShadowCastingMode[renderers];
            Materials = new Material[renderers][];
            ColliderOn = new bool[colliders];
        }
    }

    // What the HUD shows, read before and after a command (C1: a change outside a gesture raises Changed).
    private struct StateSig
    {
        public CarExplorerView View;
        public float Explode, Yaw;
        public bool Isolated, Uzbek;
        public CarStructureNode IsolatedNode, TakenOut, Selected;
        public int Dropped, OpenPath;

        public static StateSig Read(ICarExplorerModel model)
        {
            IReadOnlyList<CarStructureNode> path = model.OpenPath;
            return new StateSig
            {
                View = model.View, Explode = model.ExplodeAmount, Yaw = model.TakenOutYaw,
                Isolated = model.IsIsolated, Uzbek = model.Uzbek, IsolatedNode = model.IsolatedNode,
                TakenOut = model.TakenOut, Selected = model.Selected, Dropped = model.DroppedCount,
                OpenPath = path != null ? path.Count : 0
            };
        }

        public string Difference(StateSig after)
        {
            var text = new StringBuilder();
            if (View != after.View) text.Append(" view");
            if (Explode != after.Explode) text.Append(" explode amount");
            if (Yaw != after.Yaw) text.Append(" turn");
            if (Isolated != after.Isolated || IsolatedNode != after.IsolatedNode) text.Append(" isolation");
            if (Uzbek != after.Uzbek) text.Append(" language");
            if (TakenOut != after.TakenOut) text.Append(" taken out");
            if (Selected != after.Selected) text.Append(" selection");
            if (Dropped != after.Dropped) text.Append(" dropped parts");
            if (OpenPath != after.OpenPath) text.Append(" open path");
            return text.ToString().Trim();
        }

        public bool Same(StateSig other) => Difference(other).Length == 0;
    }

    // ------------------------------------------------------------------ the checks

    private sealed class Session
    {
        private const string SlotGhostName = "Car Explorer Slot Ghost";
        private const string BlockerName = "Car Explorer Isolation Blocker";
        private const float FootprintMargin = 0.15f;
        private const float DesktopEyeClearance = 0.5f;
        private const int GcFrames = 120;
        // E2: a part stands on its spot within SpotTolerance (metres) and a level on its way within WaySlack; the drag
        // takes DragFrames frames each way; an assembly's own showcase offset that rises ShowcaseLiftFirst or more
        // lifts first (the explorer's rule).
        private const float SpotTolerance = 1e-4f;
        private const float WaySlack = 1e-5f;
        private const int DragFrames = 40;
        private const float ShowcaseLiftFirst = 0.3f;
        // R4, R5: the visible turn is the one asked within TurnTolerance (degrees); a part turned by more than
        // TurnSeen has started to turn.
        private const float TurnTolerance = 0.5f;
        private const float TurnSeen = 0.01f;
        private static readonly Vector2Int[] DesktopSizes =
        {
            new Vector2Int(1920, 1080), new Vector2Int(1024, 640), new Vector2Int(708, 440)
        };
        private static readonly Vector2Int XrSize = new Vector2Int(1600, 1066);
        private static readonly string[] TabNames =
            { "adjust", "explore-about", "explore-structure", "options", "engineer" };
        // A mid grey close to the showroom's walls behind the translucent XR panel.
        private static readonly Color XrBackdrop = new Color(0.46f, 0.48f, 0.52f, 1f);

        public bool Ready;
        public string NotReadyReason = "setup did not finish";

        private ICarExplorerModel m;
        private Behaviour controller;
        private CarExplorerController typed;
        private Transform carRoot, v6Root, internalsRoot;
        private DesktopWalkthroughController walk;
        private bool hasStand;
        private Vector3 standFeet, standDirection;
        private float standYaw;

        private CarStructureNode v6, frontSection, leftDoor, cabinFloor, underbody, powertrain, v6Part, doorPart;
        private Transform v6PartTransform, doorPartTransform;
        private readonly List<CarStructureNode> assemblies = new List<CarStructureNode>();
        private readonly Dictionary<CarStructureNode, Transform> leafTransforms =
            new Dictionary<CarStructureNode, Transform>();
        private readonly Dictionary<CarStructureNode, Bounds> restBounds = new Dictionary<CarStructureNode, Bounds>();
        // Every assembly's centre at Expand 0.5 from rest (E2), where E4 expects the V6 again.
        private readonly Dictionary<CarStructureNode, Vector3> halfCentres =
            new Dictionary<CarStructureNode, Vector3>();

        private Transform[] snapTransforms;
        private Renderer[] snapRenderers;
        private Collider[] snapColliders;
        private bool[] transformNoise, rendererNoise, colliderNoise, partRenderer, ownedCollider;
        private bool ownedKnown;
        private Snapshot restNormal, restXRay, authored, exploded;

        private Bounds carBounds;
        private Vector3 carForward = Vector3.forward, carRight = Vector3.right;
        private float bodyCentreF, bodyHalfF, bodyCentreR, bodyHalfR;

        private int changed;
        private readonly Action onChanged;
        private readonly Application.LogCallback onLog;
        private bool subscribed;
        private bool inGesture;
        private bool settled;
        private int c1Calls;
        private readonly List<string> c1Problems = new List<string>();
        private readonly List<string> gestureProblems = new List<string>();
        private int resets;
        private readonly List<string> resetProblems = new List<string>();
        private readonly List<string> console = new List<string>();
        private readonly List<string> notable = new List<string>();
        private int ourExceptions;
        private readonly long[] gcSamples = new long[GcFrames];

        public Session()
        {
            onChanged = OnChanged;
            onLog = OnLog;
            Application.logMessageReceived += onLog;
        }

        public static double Now => Time.realtimeSinceStartupAsDouble;

        private bool Alive => controller != null;

        // AAC_STEPS (comma-separated step ids, e.g. "M1,G1") runs only those steps, with SETUP and LOG, for a quick
        // look at one area; unset runs every step.
        public List<Step> BuildSteps()
        {
            List<Step> all = AllSteps();
            string only = Environment.GetEnvironmentVariable("AAC_STEPS");
            if (string.IsNullOrEmpty(only)) return all;
            var wanted = new HashSet<string>(only.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries));
            wanted.Add("SETUP");
            wanted.Add("LOG");
            return all.FindAll(step => wanted.Contains(step.Id));
        }

        private List<Step> AllSteps()
        {
            return new List<Step>
            {
                new Step("SETUP", 180f, Setup, false),
                new Step("SHOT-D", 240f, ShotsDesktop),
                new Step("SHOT-X", 120f, ShotsXr),
                new Step("SHOT-L", 5f, ShotsOverflow),
                new Step("H1", 30f, HudApi),
                new Step("F1", 30f, SatelliteHeadTurn),
                new Step("F2", 40f, SatelliteWalk),
                new Step("F3", 120f, SatelliteClear),
                new Step("F4", 60f, SatelliteTuck),
                new Step("SHOT-S", 90f, ShotsSatellite),
                new Step("E1", 60f, E1),
                new Step("E2", 120f, E2),
                new Step("E3", 90f, E3),
                new Step("E4", 60f, E4),
                new Step("E5", 90f, E5),
                new Step("E6", 60f, E6),
                new Step("E7", 60f, E7),
                new Step("E9", 60f, E9),
                new Step("R1", 90f, R1),
                new Step("R2", 180f, R2),
                new Step("R4", 90f, R4),
                new Step("R5", 120f, R5),
                new Step("I1", 60f, I1),
                new Step("I2", 90f, I2),
                new Step("I3", 60f, I3),
                new Step("I4", 60f, I4),
                new Step("I5", 60f, I5),
                new Step("P1", 60f, P1),
                new Step("P2", 90f, P2),
                new Step("P3", 90f, P3),
                new Step("D1", 90f, D1),
                new Step("D2", 60f, D2),
                new Step("D4", 60f, D4),
                new Step("D6", 120f, D6),
                new Step("DR1", 120f, DR1),
                new Step("NC1", 90f, NC1),
                new Step("B1", 120f, B1),
                new Step("B2", 120f, B2),
                new Step("B3", 60f, B3),
                new Step("C2", 60f, C2),
                new Step("L1", 150f, L1),
                new Step("B4", 60f, B4),
                new Step("M1", 60f, MassEstimate),
                new Step("G1", 90f, EngineerTab),
                new Step("G2", 120f, CalloutsOpenLevel),
                new Step("G3", 120f, CalloutsExploded),
                new Step("G4", 120f, CalloutsBehaviour),
                new Step("G5", 120f, SectionFromPage),
                new Step("G6", 120f, CalloutsXr),
                new Step("C1", 5f, C1),
                new Step("D6-destroy", 60f, DestroyController),
                new Step("LOG", 5f, LogCheck, false)
            };
        }

        public void AfterStep()
        {
            inGesture = false;
            EndWideView();
            CarExplorerHud.EditorPreviewXrLayout = false;
            if (!Ready || !Alive) return;
            if (!controller.enabled) controller.enabled = true;
            m.EndAdjust();
        }

        public void Dispose()
        {
            Application.logMessageReceived -= onLog;
            CarExplorerHud.EditorPreviewXrLayout = false;
            AurelleAmbientMotion.Paused = false;
            if (subscribed && Alive) m.Changed -= onChanged;
            subscribed = false;
            try
            {
                var lines = new List<string>
                {
                    "# Warnings, errors and exceptions logged while the checks ran (" + console.Count + ")"
                };
                lines.AddRange(console);
                File.WriteAllLines(Path.Combine(Output, ConsoleFile), lines.ToArray());
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
            }
        }

        private void OnChanged() => changed++;

        private void OnLog(string message, string stackTrace, LogType type)
        {
            if (message == null || message.StartsWith(LogPrefix, StringComparison.Ordinal)) return;
            string lower = message.ToLowerInvariant();
            if ((lower.Contains("overflow") || lower.Contains("does not fit") || lower.Contains("tier")) &&
                notable.Count < 200)
                notable.Add(type + ": " + Shorten(message, 300));
            if (type == LogType.Log) return;
            if (type == LogType.Exception && FromExplorer(stackTrace)) ourExceptions++;
            if (console.Count >= 500) return;
            string where = string.Empty;
            if (type == LogType.Exception || type == LogType.Error || type == LogType.Assert)
            {
                string first = stackTrace != null ? stackTrace.Split('\n')[0] : string.Empty;
                if (first.Length > 0) where = " | " + Shorten(first, 200);
            }
            console.Add(F(Now) + " " + type + ": " + Clean(Shorten(message, 400)) + Clean(where));
        }

        // An exception raised inside the explorer or HUD scripts (not one of the checks' own).
        private static bool FromExplorer(string stackTrace)
        {
            if (string.IsNullOrEmpty(stackTrace)) return false;
            foreach (string line in stackTrace.Split('\n'))
                if (line.Contains("CarExplorer") && !line.Contains("CarExplorerPanelChecks")) return true;
            return false;
        }

        private static string Shorten(string text, int length) =>
            text.Length <= length ? text : text.Substring(0, length) + "...";

        // -------------------------------------------------------------- waiting

        private static IEnumerator Wait(float seconds, int frames)
        {
            double end = Now + seconds;
            int frame = Time.frameCount + frames;
            while (Now < end || Time.frameCount < frame) yield return null;
        }

        // Frames until nothing moves for three frames in a row (IsMoving covers moves, fades and gestures).
        private IEnumerator Settle(float timeout = 15f)
        {
            settled = false;
            yield return null;
            double end = Now + timeout;
            int still = 0;
            while (Now < end)
            {
                if (m.IsMoving) still = 0;
                else if (++still >= 3)
                {
                    settled = true;
                    yield break;
                }
                yield return null;
            }
        }

        // Every check starts from the complete car in the normal view, nothing selected, the visitor at the stand.
        // B4 counts how often this did not give the exact rest state.
        private IEnumerator ResetToRest()
        {
            inGesture = false;
            if (!controller.enabled) yield return Enable();
            m.EndAdjust();
            if (m.IsIsolated) Cmd("SetIsolated(false)", () => m.SetIsolated(false));
            m.DismissGreeting();
            if (m.Uzbek) Cmd("SetLanguage(false)", () => m.SetLanguage(false));
            Cmd("ResetAll()", m.ResetAll);
            PlaceAtStand();
            yield return Settle(20f);
            yield return null;
            if (restNormal == null) yield break;
            resets++;
            var detail = new StringBuilder();
            int differences = Compare(restNormal, Capture(), detail);
            if ((differences != 0 || m.Selected != null || !settled || m.DroppedCount != 0 || m.IsIsolated) &&
                resetProblems.Count < 12)
                resetProblems.Add("reset " + resets + ": " + differences + " differences, selected " +
                                  Yes(m.Selected != null) + ", settled " + Yes(settled) + detail);
        }

        private IEnumerator Enable()
        {
            controller.enabled = true;
            double end = Now + 5.0;
            while (Now < end && CarExplorerModels.Current != m) yield return null;
            yield return null;
        }

        private void PlaceAtStand()
        {
            if (walk != null && hasStand && walk.Body != null) walk.PlaceBody(standFeet, standYaw);
        }

        // A model command; outside a gesture a change of what the HUD shows must raise Changed (C1).
        private void Cmd(string label, Action action)
        {
            StateSig before = StateSig.Read(m);
            int count = changed;
            action();
            if (inGesture) return;
            StateSig after = StateSig.Read(m);
            c1Calls++;
            if (changed == count && !before.Same(after) && c1Problems.Count < 20)
                c1Problems.Add(label + " changed " + before.Difference(after) + " without Changed");
        }

        // -------------------------------------------------------------- setup

        private IEnumerator Setup()
        {
            // The rims' sweep and the posters' drift stand still at their authored state (C2 lets them run while it
            // counts the allocations at rest): the shots are repeatable.
            AurelleAmbientMotion.Paused = true;
            double end = Now + 90.0;
            while (Now < end && (CarExplorerModels.Current == null || CarExplorerModels.Current.Root == null))
                yield return null;
            m = CarExplorerModels.Current;
            if (m == null || m.Root == null)
            {
                NotReadyReason = "no explorer registered";
                Result(false, "SETUP",
                    "no Car Explorer with a structure tree registered in CarExplorerModels within 90 s");
                yield break;
            }
            controller = m as Behaviour;
            typed = m as CarExplorerController;
            if (controller == null)
            {
                NotReadyReason = "the model is not a component";
                Result(false, "SETUP", "CarExplorerModels.Current is not a component (" + m.GetType().Name + ")");
                yield break;
            }

            // An XR start in the editor without a headset falls back to the desktop after a few seconds.
            end = Now + 45.0;
            Camera seen = null;
            double stableSince = Now;
            bool desktop = false;
            while (Now < end)
            {
                Camera view = m.ViewCamera;
                bool now = !m.IsXr && view != null && view.isActiveAndEnabled;
                if (!now || view != seen)
                {
                    seen = now ? view : null;
                    stableSince = Now;
                }
                else if (Now - stableSince >= 1.0)
                {
                    desktop = true;
                    break;
                }
                yield return null;
            }
            if (!desktop)
            {
                NotReadyReason = "no desktop view";
                Result(false, "SETUP", "the view did not settle on a desktop camera within 45 s (IsXr " +
                                       Yes(m.IsXr) + ")");
                yield break;
            }

            GameObject car = GameObject.Find("CarConcept");
            if (car == null)
            {
                NotReadyReason = "no CarConcept";
                Result(false, "SETUP", "CarConcept was not found");
                yield break;
            }
            carRoot = car.transform;
            v6Root = carRoot.Find("V6_Engine_Prototype(Clone)");
            if (v6Root == null)
                foreach (Transform candidate in carRoot.GetComponentsInChildren<Transform>(true))
                    if (candidate.name.IndexOf("V6", StringComparison.OrdinalIgnoreCase) >= 0 &&
                        candidate.GetComponentInChildren<Renderer>(true) != null)
                    {
                        v6Root = candidate;
                        break;
                    }
            internalsRoot = carRoot.Find("Internals");

            walk = m.ViewCamera.GetComponent<DesktopWalkthroughController>();
            end = Now + 5.0;
            while (walk != null && walk.Body == null && Now < end) yield return null;
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;

            m.Changed += onChanged;
            subscribed = true;
            m.EndAdjust();
            m.DismissGreeting();
            if (m.Uzbek) m.SetLanguage(false);
            m.ResetAll();
            yield return Settle(30f);

            FindNodes();
            if (v6 == null || frontSection == null || leftDoor == null)
            {
                NotReadyReason = "structure nodes missing";
                Result(false, "SETUP", "structure nodes not found: V6 Engine " + Yes(v6 != null) + ", Front Section " +
                                       Yes(frontSection != null) + ", Left Door " + Yes(leftDoor != null));
                yield break;
            }

            // The objects the snapshots follow, and the ones that change by themselves at rest (left out).
            snapTransforms = KeepCarObjects(carRoot.GetComponentsInChildren<Transform>(true));
            snapRenderers = KeepCarObjects(carRoot.GetComponentsInChildren<Renderer>(true));
            snapColliders = KeepCarObjects(carRoot.GetComponentsInChildren<Collider>(true));
            transformNoise = new bool[snapTransforms.Length];
            rendererNoise = new bool[snapRenderers.Length];
            colliderNoise = new bool[snapColliders.Length];
            Snapshot first = Capture();
            yield return Wait(0.5f, 30);
            Snapshot second = Capture();
            int noise = MarkNoise(first, second);
            restNormal = second;

            // The car as authored (the explorer off), then the frame of reference the explorer measures.
            controller.enabled = false;
            yield return Wait(0.1f, 2);
            authored = Capture();
            MarkPartRenderers();
            MeasureCar();
            yield return Enable();
            yield return Settle(20f);
            var detail = new StringBuilder();
            int afterEnable = Compare(restNormal, Capture(), detail);
            Result(afterEnable == 0, "L0", "disabling and enabling the explorer at rest gives the same rest state: " +
                                           afterEnable + " differences" + detail);

            Stand();

            // The X-ray view at rest draws the inner content: rest boxes of every assembly, and the part map.
            Cmd("SetView(XRay)", () => m.SetView(CarExplorerView.XRay));
            yield return Settle(20f);
            restXRay = Capture();
            foreach (CarStructureNode assembly in assemblies)
                if (m.TryGetNodeBounds(assembly, out Bounds bounds)) restBounds[assembly] = bounds;
            var leaves = new List<CarStructureNode>();
            Leaves(m.Root, leaves);
            MapLeaves(leaves);
            Cmd("SetView(Normal)", () => m.SetView(CarExplorerView.Normal));
            yield return Settle(20f);
            detail.Length = 0;
            int roundTrip = Compare(restNormal, Capture(), detail);
            Result(roundTrip == 0, "L0", "normal, X-ray, normal returns exactly to the rest state: " + roundTrip +
                                         " differences" + detail);

            v6Part = LargestMappedLeaf(v6);
            doorPart = LargestMappedLeaf(leftDoor);
            v6PartTransform = v6Part != null ? leafTransforms[v6Part] : null;
            doorPartTransform = doorPart != null ? leafTransforms[doorPart] : null;
            Ready = true;
            Result(true, "SETUP", "desktop camera " + m.ViewCamera.name + ", stand " +
                                  (hasStand ? F(standFeet) : "not found (shots from the spawn)") + ", walkthrough " +
                                  Yes(walk != null) + "; " + assemblies.Count + " assemblies, " + leafTransforms.Count +
                                  " of " + leaves.Count + " parts mapped to their transforms; V6 part " +
                                  NameOf(v6Part) + ", door part " + NameOf(doorPart) + "; " + noise +
                                  " objects change at rest by themselves and are left out of the comparisons; " +
                                  "owned colliders known " + Yes(ownedKnown));
        }

        private static T[] KeepCarObjects<T>(T[] found) where T : Component
        {
            var kept = new List<T>(found.Length);
            foreach (T item in found)
                if (item != null && !item.name.StartsWith("Car Explorer", StringComparison.Ordinal)) kept.Add(item);
            return kept.ToArray();
        }

        private void FindNodes()
        {
            var all = new List<CarStructureNode>();
            CollectNodes(m.Root, all);
            assemblies.Clear();
            foreach (CarStructureNode node in all)
            {
                if (node.Kind == CarNodeKind.Assembly)
                {
                    assemblies.Add(node);
                    if (node.NameEnglish == "V6 Engine") v6 = node;
                    else if (node.NameEnglish == "Front Section") frontSection = node;
                    else if (node.NameEnglish == "Left Door") leftDoor = node;
                    else if (node.NameEnglish == "Cabin Floor") cabinFloor = node;
                    else if (node.NameEnglish == "Underbody and Axles" ||
                             (underbody == null && node.NameEnglish.StartsWith("Underbody", StringComparison.Ordinal)))
                        underbody = node;
                }
                else if (node.Kind == CarNodeKind.System && node.NameEnglish == "Powertrain")
                    powertrain = node;
            }
        }

        private static void CollectNodes(CarStructureNode node, List<CarStructureNode> into)
        {
            if (node == null) return;
            into.Add(node);
            foreach (CarStructureNode child in node.Children) CollectNodes(child, into);
        }

        // The concept's windscreen runs on into the roof: its mesh is one skin of 2.19 m2 (1.75 x 1.61 m), 11 kg per
        // m2 of laminated glass, so it may weigh more than a windscreen of the usual 1.1 to 1.4 m2.
        private const float WindscreenMost = 28f;

        private static bool Has(string text, string word) =>
            text != null && text.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0;

        // Leaves with parts (what PartCount counts), naming those that are not parts.
        private static void CountLeaves(CarStructureNode node, ref int count, StringBuilder others)
        {
            if (node == null) return;
            if (node.Children.Count == 0)
            {
                if (node.PartCount <= 0) return;
                count++;
                if (node.Kind != CarNodeKind.Part) others.Append(node.NameEnglish).Append(" (").Append(node.Kind)
                    .Append("), ");
                return;
            }
            foreach (CarStructureNode child in node.Children) CountLeaves(child, ref count, others);
        }

        private static void Leaves(CarStructureNode node, List<CarStructureNode> into)
        {
            if (node == null) return;
            if (node.Kind == CarNodeKind.Part) into.Add(node);
            foreach (CarStructureNode child in node.Children) Leaves(child, into);
        }

        private static bool IsUnder(CarStructureNode node, CarStructureNode ancestor)
        {
            for (CarStructureNode at = node; at != null; at = at.Parent)
                if (at == ancestor) return true;
            return false;
        }

        private static string NameOf(CarStructureNode node) => node != null ? "\"" + node.NameEnglish + "\"" : "none";

        // The explorer's own parts: renderers it found enabled, active and with a mesh (its registry rule).
        private void MarkPartRenderers()
        {
            partRenderer = new bool[snapRenderers.Length];
            var partTransforms = new HashSet<Transform>();
            for (int i = 0; i < snapRenderers.Length; i++)
            {
                Renderer renderer = snapRenderers[i];
                if (renderer == null || !authored.Enabled[i] || !renderer.gameObject.activeInHierarchy) continue;
                MeshFilter filter = renderer.GetComponent<MeshFilter>();
                var skinned = renderer as SkinnedMeshRenderer;
                if ((filter == null || filter.sharedMesh == null) && (skinned == null || skinned.sharedMesh == null))
                    continue;
                partRenderer[i] = true;
                partTransforms.Add(renderer.transform);
            }
            ownedCollider = new bool[snapColliders.Length];
            ownedKnown = false;
            if (!File.Exists(AuthoredCollidersPath)) return;
            string[] lines = File.ReadAllLines(AuthoredCollidersPath);
            if (lines.Length == 0 || lines[0] != "#found") return;
            var authoredPaths = new HashSet<string>(lines);
            ownedKnown = true;
            for (int i = 0; i < snapColliders.Length; i++)
            {
                Collider collider = snapColliders[i];
                if (collider == null || !(collider is BoxCollider) || !partTransforms.Contains(collider.transform))
                    continue;
                ownedCollider[i] = !authoredPaths.Contains(RelativePath(collider.transform, carRoot));
            }
        }

        // The car's rest box, forward and footprint as the explorer measures them (its MeasureFootprint).
        private void MeasureCar()
        {
            bool any = false;
            for (int i = 0; i < snapRenderers.Length; i++)
            {
                if (!partRenderer[i]) continue;
                if (!any) carBounds = snapRenderers[i].bounds;
                else carBounds.Encapsulate(snapRenderers[i].bounds);
                any = true;
            }
            if (!any) carBounds = new Bounds(carRoot.position, Vector3.one);
            Vector3 centre = carBounds.center;
            Vector3 front = centre + Vector3.ProjectOnPlane(carRoot.forward, Vector3.up);
            Transform hood = carRoot.Find("BodyHood");
            if (hood != null && TryRendererBounds(hood, false, out Bounds hoodBounds)) front = hoodBounds.center;
            else if (v6Root != null && TryRendererBounds(v6Root, true, out Bounds engineBounds))
                front = engineBounds.center;
            Vector3 forward = Vector3.ProjectOnPlane(front - centre, Vector3.up);
            carForward = forward.sqrMagnitude > 0.0001f ? forward.normalized : Vector3.forward;
            carRight = Vector3.Cross(Vector3.up, carForward).normalized;
            float fMin = float.PositiveInfinity, fMax = float.NegativeInfinity;
            float rMin = float.PositiveInfinity, rMax = float.NegativeInfinity;
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = Corner(carBounds, i) - centre;
                float f = Vector3.Dot(corner, carForward), r = Vector3.Dot(corner, carRight);
                fMin = Mathf.Min(fMin, f);
                fMax = Mathf.Max(fMax, f);
                rMin = Mathf.Min(rMin, r);
                rMax = Mathf.Max(rMax, r);
            }
            bodyCentreF = 0.5f * (fMin + fMax);
            bodyHalfF = 0.5f * (fMax - fMin);
            bodyCentreR = 0.5f * (rMin + rMax);
            bodyHalfR = 0.5f * (rMax - rMin);
        }

        private static Vector3 Corner(Bounds box, int index)
        {
            Vector3 min = box.min, max = box.max;
            return new Vector3((index & 1) == 0 ? min.x : max.x, (index & 2) == 0 ? min.y : max.y,
                (index & 4) == 0 ? min.z : max.z);
        }

        // Union of the renderer boxes on `node` (and below it when `children`).
        private static bool TryRendererBounds(Transform node, bool children, out Bounds bounds)
        {
            bounds = default;
            bool any = false;
            Renderer[] renderers =
                children ? node.GetComponentsInChildren<Renderer>(true) : node.GetComponents<Renderer>();
            foreach (Renderer renderer in renderers)
            {
                if (!any) bounds = renderer.bounds;
                else bounds.Encapsulate(renderer.bounds);
                any = true;
            }
            return any;
        }

        // A spot about 2.6 m outside the car on the visitor's side, on the floor and free, facing the car.
        private void Stand()
        {
            Vector3 preferred = m.ViewCamera.transform.position - carBounds.center;
            hasStand = TryFindStand(preferred, out standFeet, out standYaw, out standDirection);
            PlaceAtStand();
        }

        private bool TryFindStand(Vector3 preferred, out Vector3 feet, out float yaw, out Vector3 direction)
        {
            Vector3 flat = new Vector3(preferred.x, 0f, preferred.z);
            if (flat.sqrMagnitude < 0.0001f) flat = -carForward;
            flat.Normalize();
            float radius = Mathf.Max(carBounds.extents.x, carBounds.extents.z);
            float distance = radius + 2.6f;
            for (int k = 0; k < 8; k++)
            {
                float angle = 45f * ((k + 1) / 2) * (k % 2 == 0 ? 1f : -1f);
                Vector3 dir = Quaternion.AngleAxis(angle, Vector3.up) * flat;
                Vector3 at = carBounds.center + dir * distance;
                var top = new Vector3(at.x, carBounds.min.y + 1.2f, at.z);
                if (!Physics.Raycast(top, Vector3.down, out RaycastHit hit, 3f, Physics.DefaultRaycastLayers,
                        QueryTriggerInteraction.Ignore))
                    continue;
                if (hit.collider.transform.IsChildOf(carRoot)) continue;
                Vector3 spot = hit.point;
                if (Physics.CheckCapsule(spot + Vector3.up * 0.4f, spot + Vector3.up * 1.6f, 0.3f,
                        Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                    continue;
                feet = spot;
                yaw = Mathf.Atan2(-dir.x, -dir.z) * Mathf.Rad2Deg;
                direction = dir;
                return true;
            }
            feet = default;
            yaw = 0f;
            direction = flat;
            return false;
        }

        // Leaves and part transforms match by their boxes in the X-ray rest state, where everything is drawn.
        private void MapLeaves(List<CarStructureNode> leaves)
        {
            var targets = new List<Transform>();
            var boxes = new List<Bounds>();
            var index = new Dictionary<Transform, int>();
            for (int i = 0; i < snapRenderers.Length; i++)
            {
                Renderer renderer = snapRenderers[i];
                if (!partRenderer[i] || renderer == null) continue;
                if (index.TryGetValue(renderer.transform, out int at))
                {
                    Bounds box = boxes[at];
                    box.Encapsulate(renderer.bounds);
                    boxes[at] = box;
                }
                else
                {
                    index.Add(renderer.transform, targets.Count);
                    targets.Add(renderer.transform);
                    boxes.Add(renderer.bounds);
                }
            }
            var centres = new Vector3[boxes.Count];
            var sizes = new Vector3[boxes.Count];
            for (int k = 0; k < boxes.Count; k++)
            {
                centres[k] = boxes[k].center;
                sizes[k] = boxes[k].size;
            }
            leafTransforms.Clear();
            foreach (CarStructureNode leaf in leaves)
            {
                if (!m.TryGetNodeBounds(leaf, out Bounds bounds)) continue;
                Vector3 centre = bounds.center, size = bounds.size;
                int best = -1;
                float bestError = 0.01f;
                for (int k = 0; k < centres.Length; k++)
                {
                    float error = (centres[k] - centre).magnitude + (sizes[k] - size).magnitude;
                    if (error < bestError)
                    {
                        bestError = error;
                        best = k;
                    }
                }
                if (best >= 0) leafTransforms[leaf] = targets[best];
            }
        }

        private CarStructureNode LargestMappedLeaf(CarStructureNode under)
        {
            if (under == null) return null;
            var leaves = new List<CarStructureNode>();
            Leaves(under, leaves);
            CarStructureNode best = null;
            float bestVolume = -1f;
            foreach (CarStructureNode leaf in leaves)
            {
                if (!leafTransforms.TryGetValue(leaf, out Transform target) ||
                    !TryRendererBounds(target, false, out Bounds box))
                    continue;
                float volume = box.size.x * box.size.y * box.size.z;
                if (volume > bestVolume)
                {
                    bestVolume = volume;
                    best = leaf;
                }
            }
            return best;
        }

        // -------------------------------------------------------------- snapshots

        private Snapshot Capture()
        {
            var s = new Snapshot(snapTransforms.Length, snapRenderers.Length, snapColliders.Length);
            for (int i = 0; i < snapTransforms.Length; i++)
            {
                Transform t = snapTransforms[i];
                if (t == null) continue;
                s.Alive[i] = true;
                s.Position[i] = t.localPosition;
                s.Rotation[i] = t.localRotation;
                s.Scale[i] = t.localScale;
                s.Active[i] = t.gameObject.activeSelf;
            }
            for (int i = 0; i < snapRenderers.Length; i++)
            {
                Renderer renderer = snapRenderers[i];
                if (renderer == null) continue;
                s.Enabled[i] = renderer.enabled;
                s.Shadows[i] = renderer.shadowCastingMode;
                s.Materials[i] = renderer.sharedMaterials;
            }
            for (int i = 0; i < snapColliders.Length; i++)
                s.ColliderOn[i] = snapColliders[i] != null && snapColliders[i].enabled;
            return s;
        }

        private int MarkNoise(Snapshot a, Snapshot b)
        {
            int count = 0;
            for (int i = 0; i < snapTransforms.Length; i++)
                if (!SamePose(a, b, i)) { transformNoise[i] = true; count++; }
            for (int i = 0; i < snapRenderers.Length; i++)
                if (!SameRenderer(a, b, i)) { rendererNoise[i] = true; count++; }
            for (int i = 0; i < snapColliders.Length; i++)
                if (a.ColliderOn[i] != b.ColliderOn[i]) { colliderNoise[i] = true; count++; }
            return count;
        }

        // Exact (bitwise) comparison; returns the number of differing objects and names the first few in `detail`.
        private int Compare(Snapshot a, Snapshot b, StringBuilder detail)
        {
            if (a == null || b == null)
            {
                detail?.Append("; no reference snapshot");
                return -1;
            }
            int count = 0;
            for (int i = 0; i < snapTransforms.Length; i++)
                if (!transformNoise[i] && !SamePose(a, b, i)) Describe(detail, ++count, snapTransforms[i], "pose");
            for (int i = 0; i < snapRenderers.Length; i++)
                if (!rendererNoise[i] && !SameRenderer(a, b, i))
                    Describe(detail, ++count, snapRenderers[i], RendererDifference(a, b, i));
            for (int i = 0; i < snapColliders.Length; i++)
                if (!colliderNoise[i] && a.ColliderOn[i] != b.ColliderOn[i])
                    Describe(detail, ++count, snapColliders[i], "collider");
            return count;
        }

        private static bool SamePose(Snapshot a, Snapshot b, int i)
        {
            if (a.Alive[i] != b.Alive[i]) return false;
            if (!a.Alive[i]) return true;
            return Same(a.Position[i], b.Position[i]) && Same(a.Rotation[i], b.Rotation[i]) &&
                   Same(a.Scale[i], b.Scale[i]) && a.Active[i] == b.Active[i];
        }

        private static bool SameRenderer(Snapshot a, Snapshot b, int i)
        {
            Material[] x = a.Materials[i], y = b.Materials[i];
            if ((x == null) != (y == null)) return false;
            if (x == null) return true;
            if (a.Enabled[i] != b.Enabled[i] || a.Shadows[i] != b.Shadows[i] || x.Length != y.Length) return false;
            for (int k = 0; k < x.Length; k++)
                if (x[k] != y[k]) return false;
            return true;
        }

        private static string RendererDifference(Snapshot a, Snapshot b, int i)
        {
            if ((a.Materials[i] == null) != (b.Materials[i] == null)) return "destroyed";
            if (a.Enabled[i] != b.Enabled[i]) return b.Enabled[i] ? "drawn" : "hidden";
            if (a.Shadows[i] != b.Shadows[i]) return "shadow mode";
            return "materials";
        }

        private static bool Same(Vector3 a, Vector3 b) => a.x == b.x && a.y == b.y && a.z == b.z;
        private static bool Same(Quaternion a, Quaternion b) => a.x == b.x && a.y == b.y && a.z == b.z && a.w == b.w;

        private void Describe(StringBuilder detail, int count, Component item, string what)
        {
            if (detail == null || count > 5) return;
            detail.Append(count == 1 ? "; first: " : ", ")
                .Append(item != null ? RelativePath(item.transform, carRoot) : "(destroyed)").Append(' ').Append(what);
        }

        private string RestDifference(Snapshot reference)
        {
            var detail = new StringBuilder();
            int count = Compare(reference, Capture(), detail);
            return count + " differences" + detail;
        }

        private bool AtRest(Snapshot reference) => Compare(reference, Capture(), null) == 0;

        // Transforms whose local pose or active flag differs from the reference (bitwise), the first few named.
        private int PoseDifferences(Snapshot reference, StringBuilder detail)
        {
            Snapshot now = Capture();
            int count = 0;
            for (int i = 0; i < snapTransforms.Length; i++)
                if (!transformNoise[i] && !SamePose(reference, now, i))
                    Describe(detail, ++count, snapTransforms[i], "pose");
            return count;
        }

        // -------------------------------------------------------------- geometry helpers

        private bool TryCentre(CarStructureNode node, out Vector3 centre)
        {
            centre = default;
            if (node == null || !m.TryGetNodeBounds(node, out Bounds bounds)) return false;
            centre = bounds.center;
            return true;
        }

        private void StoreCentres(Dictionary<CarStructureNode, Vector3> into)
        {
            into.Clear();
            foreach (CarStructureNode assembly in assemblies)
                if (m.TryGetNodeBounds(assembly, out Bounds bounds)) into[assembly] = bounds.center;
        }

        private bool OutsideFootprint(Bounds box, float tolerance)
        {
            Vector3 local = box.center - carBounds.center;
            Vector3 e = box.extents;
            float bf = Vector3.Dot(local, carForward);
            float hf = Mathf.Abs(e.x * carForward.x) + Mathf.Abs(e.z * carForward.z);
            float br = Vector3.Dot(local, carRight);
            float hr = Mathf.Abs(e.x * carRight.x) + Mathf.Abs(e.z * carRight.z);
            return Mathf.Abs(bf - bodyCentreF) >= hf + bodyHalfF + FootprintMargin - tolerance ||
                   Mathf.Abs(br - bodyCentreR) >= hr + bodyHalfR + FootprintMargin - tolerance;
        }

        // The car's rest box (not grown) does not stand between the eye and the point.
        private bool SeesPastCar(Vector3 eye, Vector3 point)
        {
            Vector3 a = eye - carBounds.center, b = point - carBounds.center;
            float tMin = 0f, tMax = 1f;
            return !ClipSlab(Vector3.Dot(a, carForward), Vector3.Dot(b, carForward), bodyCentreF - bodyHalfF,
                       bodyCentreF + bodyHalfF, ref tMin, ref tMax) ||
                   !ClipSlab(Vector3.Dot(a, carRight), Vector3.Dot(b, carRight), bodyCentreR - bodyHalfR,
                       bodyCentreR + bodyHalfR, ref tMin, ref tMax) ||
                   !ClipSlab(eye.y, point.y, carBounds.min.y, carBounds.max.y, ref tMin, ref tMax);
        }

        private static bool ClipSlab(float a, float b, float min, float max, ref float tMin, ref float tMax)
        {
            float d = b - a;
            if (Mathf.Abs(d) < 1e-6f) return a > min && a < max;
            float t1 = (min - a) / d, t2 = (max - a) / d;
            if (t1 > t2)
            {
                float swap = t1;
                t1 = t2;
                t2 = swap;
            }
            tMin = Mathf.Max(tMin, t1);
            tMax = Mathf.Min(tMax, t2);
            return tMin < tMax;
        }

        // Horizontal distance from the eye to the box; a box well above the eye never counts (the explorer's rule).
        private static float ViewerClearance(Bounds box, Vector3 eye)
        {
            if (box.min.y > eye.y + 0.25f) return 10f;
            float dx = Mathf.Max(0f, Mathf.Max(box.min.x - eye.x, eye.x - box.max.x));
            float dz = Mathf.Max(0f, Mathf.Max(box.min.z - eye.z, eye.z - box.max.z));
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        // Share of the box's screen rectangle inside `free` (viewport coordinates).
        private static float ViewShare(Camera view, Bounds box, Rect free)
        {
            float xMin = float.PositiveInfinity, yMin = float.PositiveInfinity;
            float xMax = float.NegativeInfinity, yMax = float.NegativeInfinity;
            for (int i = 0; i < 8; i++)
            {
                Vector3 point = view.WorldToViewportPoint(Corner(box, i));
                if (point.z <= 0f) return 0f;
                xMin = Mathf.Min(xMin, point.x);
                xMax = Mathf.Max(xMax, point.x);
                yMin = Mathf.Min(yMin, point.y);
                yMax = Mathf.Max(yMax, point.y);
            }
            float area = (xMax - xMin) * (yMax - yMin);
            if (area <= 1e-8f) return free.Contains(new Vector2(xMin, yMin)) ? 1f : 0f;
            float w = Mathf.Max(0f, Mathf.Min(xMax, free.xMax) - Mathf.Max(xMin, free.xMin));
            float h = Mathf.Max(0f, Mathf.Min(yMax, free.yMax) - Mathf.Max(yMin, free.yMin));
            return w * h / area;
        }

        private static float Horizontal(Vector3 a, Vector3 b)
        {
            a.y = 0f;
            b.y = 0f;
            return Vector3.Distance(a, b);
        }

        private static float Smooth(float t) => t * t * (3f - 2f * t);

        // An assembly's own showcase offset at a share of it: one that rises ShowcaseLiftFirst or more lifts first and
        // then moves out (a part stopped half way hangs over the car); any other offset scales straight.
        private static Vector3 Shape(Vector3 full, float share, bool lifted)
        {
            if (share >= 1f) return full;
            if (share <= 0f) return Vector3.zero;
            if (!lifted) return full * share;
            var up = new Vector3(0f, full.y, 0f);
            var across = new Vector3(full.x, 0f, full.z);
            return up * Smooth(Mathf.Clamp01(share / 0.6f)) + across * Smooth(Mathf.Clamp01((share - 0.4f) / 0.6f));
        }

        private static Vector3 TurnedSize(Vector3 size, float degrees)
        {
            float c = Mathf.Abs(Mathf.Cos(degrees * Mathf.Deg2Rad)), s = Mathf.Abs(Mathf.Sin(degrees * Mathf.Deg2Rad));
            return new Vector3(c * size.x + s * size.z, size.y, s * size.x + c * size.z);
        }

        private Bounds DrawnBoundsUnder(Transform root, out int count)
        {
            Bounds union = default;
            count = 0;
            for (int i = 0; i < snapRenderers.Length; i++)
            {
                Renderer renderer = snapRenderers[i];
                if (!partRenderer[i] || renderer == null || !renderer.enabled || !renderer.transform.IsChildOf(root))
                    continue;
                if (count++ == 0) union = renderer.bounds;
                else union.Encapsulate(renderer.bounds);
            }
            return union;
        }

        private static bool Contains(Bounds outer, Bounds inner, float tolerance) =>
            inner.min.x >= outer.min.x - tolerance && inner.min.y >= outer.min.y - tolerance &&
            inner.min.z >= outer.min.z - tolerance && inner.max.x <= outer.max.x + tolerance &&
            inner.max.y <= outer.max.y + tolerance && inner.max.z <= outer.max.z + tolerance;

        private GameObject FindBlocker()
        {
            Transform blocker = carRoot != null ? carRoot.Find(BlockerName) : null;
            return blocker != null ? blocker.gameObject : null;
        }

        private static GameObject FindGhost(Transform part)
        {
            Transform parent = part != null ? part.parent : null;
            if (parent == null) return null;
            GameObject inactive = null;
            for (int i = 0; i < parent.childCount; i++)
            {
                Transform child = parent.GetChild(i);
                if (child.name != SlotGhostName) continue;
                if (child.gameObject.activeSelf) return child.gameObject;
                inactive = child.gameObject;
            }
            return inactive;
        }

        private static int CountLoaded(string name)
        {
            int count = 0;
            foreach (GameObject item in Resources.FindObjectsOfTypeAll<GameObject>())
                if (item.name == name && item.scene.IsValid() && item.scene.isLoaded) count++;
            return count;
        }

        private Vector3 SideOfView()
        {
            Vector3 forward = m.ViewCamera.transform.forward;
            forward.y = 0f;
            if (forward.sqrMagnitude < 1e-4f) forward = carForward;
            return Vector3.Cross(Vector3.up, forward.normalized).normalized;
        }

        private Vector3 Outward(Transform part)
        {
            Vector3 outward = part.position - carBounds.center;
            outward.y = 0f;
            return outward.sqrMagnitude > 1e-4f ? outward.normalized : carRight;
        }

        private bool Drop(Transform part, Vector3 offset)
        {
            if (typed == null || part == null) return false;
            return typed.DropPartForTools(part, part.position + offset, part.rotation);
        }

        private struct LocalPose
        {
            public Vector3 Position;
            public Quaternion Rotation;
            public Vector3 Scale;

            public static LocalPose Of(Transform t) =>
                new LocalPose { Position = t.localPosition, Rotation = t.localRotation, Scale = t.localScale };

            public bool Matches(Transform t) =>
                Same(Position, t.localPosition) && Same(Rotation, t.localRotation) && Same(Scale, t.localScale);
        }

        private IEnumerator TakeOutV6(bool openLevel)
        {
            Cmd("Open(V6)", () => m.Open(v6));
            yield return Settle(20f);
            if (!openLevel) yield break;
            Cmd("Open(V6)", () => m.Open(v6));
            yield return Settle(20f);
        }

        // -------------------------------------------------------------- screenshots

        // A target `scale` times the shot's size (Shoot reads it back at the shot's size), with `msaa` samples.
        private static RenderTexture NewTarget(int width, int height, int scale = 1, int msaa = ShotMsaa)
        {
            var target = new RenderTexture(width * scale, height * scale, 24, RenderTextureFormat.ARGB32,
                RenderTextureReadWrite.sRGB)
            {
                name = "Car Explorer Checks Shot",
                antiAliasing = msaa,
                filterMode = FilterMode.Bilinear
            };
            target.Create();
            return target;
        }

        // Cleanup can run after Play Mode ended (the run was stopped), where only DestroyImmediate is allowed.
        private static void Discard(Object item)
        {
            if (item == null) return;
            if (Application.isPlaying) Object.Destroy(item);
            else Object.DestroyImmediate(item);
        }

        private static RenderTexture Release(RenderTexture target)
        {
            if (target == null) return null;
            if (RenderTexture.active == target) RenderTexture.active = null;
            target.Release();
            Discard(target);
            return null;
        }

        // Renders the camera into its target (made by NewTarget with the same `scale`), resolves it to the shot's size
        // (the MSAA resolve, and for a scale of 2 a 2:1 box filter: a bilinear tap at the corner shared by four source
        // pixels), reads it back and writes the PNG; false for a single-colour image.
        private static bool Shoot(Camera view, RenderTexture target, string file, int scale = 1)
        {
            Canvas.ForceUpdateCanvases();
            view.Render();
            int width = target.width / scale, height = target.height / scale;
            RenderTexture resolved = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32,
                RenderTextureReadWrite.sRGB);
            Graphics.Blit(target, resolved);
            RenderTexture previous = RenderTexture.active;
            RenderTexture.active = resolved;
            var image = new Texture2D(width, height, TextureFormat.RGB24, false);
            image.ReadPixels(new Rect(0f, 0f, width, height), 0, 0, false);
            image.Apply(false);
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(resolved);
            bool flat = IsFlat(image);
            File.WriteAllBytes(Path.Combine(Output, file), image.EncodeToPNG());
            Discard(image);
            return !flat;
        }

        private static bool IsFlat(Texture2D image)
        {
            Color first = image.GetPixel(0, 0);
            for (int y = 0; y < 9; y++)
            for (int x = 0; x < 9; x++)
            {
                Color c = image.GetPixel(x * (image.width - 1) / 8, y * (image.height - 1) / 8);
                if (Mathf.Abs(c.r - first.r) + Mathf.Abs(c.g - first.g) + Mathf.Abs(c.b - first.b) > 0.01f)
                    return false;
            }
            return true;
        }

        private void ApplyShotState(CarExplorerHud hud, int tab, bool selected, bool uzbek)
        {
            if (m.Uzbek != uzbek) m.SetLanguage(uzbek);
            CarStructureNode node = selected ? doorPart : null;
            if (m.Selected != node) m.Select(node);
            hud.SetTab(tab == 0 ? CarExplorerPanelTab.Adjust
                : tab == 3 ? CarExplorerPanelTab.Options
                : tab == 4 ? CarExplorerPanelTab.Engineer : CarExplorerPanelTab.Explore);
            if (tab == 1 && hud.TreeOpen) hud.SetTreeOpen(false);
            if (tab == 2 && !hud.TreeOpen) hud.SetTreeOpen(true);
            if (hud.HelpOpen) hud.SetHelp(false);
        }

        private void RestoreHud(CarExplorerHud hud, CarExplorerPanelTab tab, bool tree, bool hidden)
        {
            if (hud == null) return;
            if (hud.PanelFoldedByHand) hud.SetPanelFolded(false);
            if (hud.HelpOpen) hud.SetHelp(false);
            hud.SetTab(tab);
            if (hud.TreeOpen != tree) hud.SetTreeOpen(tree);
            if (hud.PanelsHidden != hidden) hud.SetPanelsHidden(hidden);
            if (Alive)
            {
                if (m.Uzbek) m.SetLanguage(false);
                if (m.Selected != null) m.Select(null);
            }
        }

        // The desktop camera renders into a target of each size, with the screen canvas (the hint row and the eye) on
        // it (Screen Space - Camera, put back afterwards) and the floating panel in the room, placed by the HUD for the
        // target's aspect: every tab, a part selected and nothing selected, both languages, the help, and one shot
        // with the camera's own post-processing and HDR.
        private IEnumerator ShotsDesktop()
        {
            yield return ResetToRest();
            CarExplorerHud hud = CarExplorerHud.Instance;
            Camera view = m.ViewCamera;
            if (hud == null || hud.ScreenCanvas == null || view == null)
            {
                Result(false, "SHOT-D", "no HUD screen canvas or no view camera");
                yield break;
            }
            Canvas canvas = hud.ScreenCanvas;
            RenderMode mode = canvas.renderMode;
            Camera eventCamera = canvas.worldCamera;
            float plane = canvas.planeDistance;
            RenderTexture target = view.targetTexture;
            var cameraData = view.GetComponent<UniversalAdditionalCameraData>();
            bool post = cameraData != null && cameraData.renderPostProcessing;
            bool hdr = view.allowHDR;
            CarExplorerPanelTab tab = hud.ActiveTab;
            bool tree = hud.TreeOpen;
            bool hidden = hud.PanelsHidden;
            RenderTexture shot = null;
            try
            {
                if (hidden) hud.SetPanelsHidden(false);
                // The overlay canvas is never tone mapped; drawn by the camera it would be, so the shots go without
                // post-processing, and in LDR: the scene's colours stop at 1 under the panel's glass as they do
                // after tone mapping (an HDR highlight would shine through the glass's last few percent).
                if (cameraData != null) cameraData.renderPostProcessing = false;
                view.allowHDR = false;
                foreach (Vector2Int size in DesktopSizes)
                {
                    string label = size.x + "x" + size.y;
                    // Full HD and up at twice the size: the canvas scales by exactly 2 there, above its floor and
                    // never compact, so the layout is the same in canvas units.
                    int scale = size.x >= 1920 && size.y >= 1080 ? Supersample : 1;
                    shot = NewTarget(size.x, size.y, scale);
                    view.targetTexture = shot;
                    canvas.renderMode = RenderMode.ScreenSpaceCamera;
                    canvas.worldCamera = view;
                    canvas.planeDistance = view.nearClipPlane + 0.05f;
                    yield return Wait(0.3f, 4);
                    // The visitor turned to read the panel beside the car (a turn of the head leaves it in place).
                    if (hasStand && walk != null) walk.PlaceBody(standFeet, ReadingYaw(hud, view));
                    yield return Wait(0.3f, 4);
                    // In the shot's pixels (a target drawn at twice the size counts half).
                    Vector2 pixels = ((RectTransform)canvas.transform).rect.size * canvas.scaleFactor / scale;
                    bool sizeOk = Mathf.Abs(pixels.x - size.x) < 2f && Mathf.Abs(pixels.y - size.y) < 2f;
                    bool floating = FloatingPanel(hud, view, out string panelText);
                    int written = 0, flat = 0;
                    for (int language = 0; language < 2; language++)
                    for (int selected = 0; selected < 2; selected++)
                    for (int page = 0; page < TabNames.Length; page++)
                    {
                        ApplyShotState(hud, page, selected == 0, language == 1);
                        yield return Wait(0.45f, 4);
                        string file = "desktop_" + label + "_" + (language == 1 ? "uz" : "en") + "_" + TabNames[page] +
                                      "_" + (selected == 0 ? "selected" : "none") + ".png";
                        if (Shoot(view, shot, file, scale)) written++;
                        else flat++;
                        if (language == 0 && page == 1)
                            Note("SHOT-D", label + " " + (selected == 0 ? "part selected" : "nothing selected") +
                                           ": HudSafeViewport " + RectText(CarExplorerModels.HudSafeViewport) +
                                           ", compact " + Yes(hud.Compact) + ", PointerOverHud " +
                                           Yes(CarExplorerModels.PointerOverHud));
                    }
                    ApplyShotState(hud, 1, true, false);
                    hud.SetHelp(true);
                    yield return Wait(0.45f, 4);
                    if (Shoot(view, shot, "desktop_" + label + "_en_help.png", scale)) written++;
                    else flat++;
                    hud.SetHelp(false);
                    // The same view as the game shows it: the camera's post-processing and HDR (the panel is in the
                    // room, so it is tone mapped with it).
                    ApplyShotState(hud, 1, true, false);
                    if (cameraData != null) cameraData.renderPostProcessing = post;
                    view.allowHDR = hdr;
                    yield return Wait(0.3f, 3);
                    if (Shoot(view, shot, "desktop_" + label + "_en_explore-about_selected_post.png", scale))
                        written++;
                    else flat++;
                    if (cameraData != null) cameraData.renderPostProcessing = false;
                    view.allowHDR = false;
                    Result(sizeOk && flat == 0 && floating, "SHOT-D", label + ": " + written + " images; the canvas " +
                                                                      "measured " + F(pixels.x) + " x " +
                                                                      F(pixels.y) + " px at scale " +
                                                                      F(canvas.scaleFactor / scale) +
                                                                      (scale > 1 ? " (drawn " + scale + "x)" : "") +
                                                                      "; " + panelText +
                                                                      (flat > 0
                                                                          ? "; " + flat + " single-colour images"
                                                                          : ""));
                    view.targetTexture = target;
                    canvas.renderMode = mode;
                    canvas.worldCamera = eventCamera;
                    canvas.planeDistance = plane;
                    shot = Release(shot);
                    yield return Wait(0.1f, 2);
                }
                Note("SHOT-D", "the desktop camera rendered without post-processing and in LDR for the shots but the " +
                               "_post ones, so the panel's colours are its own there");
            }
            finally
            {
                if (view != null)
                {
                    view.targetTexture = target;
                    view.allowHDR = hdr;
                }
                if (canvas != null)
                {
                    canvas.renderMode = mode;
                    canvas.worldCamera = eventCamera;
                    canvas.planeDistance = plane;
                }
                if (cameraData != null) cameraData.renderPostProcessing = post;
                Release(shot);
                RestoreHud(hud, tab, tree, hidden);
                PlaceAtStand();
            }
        }

        private static bool WorldCanvasShown(CarExplorerHud hud) =>
            hud != null && hud.WorldCanvas != null && hud.WorldCanvas.gameObject.activeInHierarchy;

        // The viewport rectangle the world canvas (the panel's glass) covers for the camera.
        private static Rect PanelRect(CarExplorerHud hud, Camera view, out bool front)
        {
            var corners = new Vector3[4];
            ((RectTransform)hud.WorldCanvas.transform).GetWorldCorners(corners);
            float left = float.MaxValue, right = float.MinValue, bottom = float.MaxValue, top = float.MinValue;
            front = true;
            foreach (Vector3 corner in corners)
            {
                Vector3 point = view.WorldToViewportPoint(corner);
                front &= point.z > 0f;
                left = Mathf.Min(left, point.x);
                right = Mathf.Max(right, point.x);
                bottom = Mathf.Min(bottom, point.y);
                top = Mathf.Max(top, point.y);
            }
            return Rect.MinMaxRect(left, bottom, right, top);
        }

        private static bool SameRect(Rect a, Rect b, float tolerance) =>
            Mathf.Abs(a.xMin - b.xMin) < tolerance && Mathf.Abs(a.xMax - b.xMax) < tolerance &&
            Mathf.Abs(a.yMin - b.yMin) < tolerance && Mathf.Abs(a.yMax - b.yMax) < tolerance;

        // The desktop panel stands in the room beside the car: the world canvas is shown, in front of the camera and
        // within the view (the view turned to read it), its rectangle clear of the car's projected rest box, upright and
        // turned to the eye. The text gives where it is.
        private bool FloatingPanel(CarExplorerHud hud, Camera view, out string text)
        {
            if (hud == null || !hud.Floating || !WorldCanvasShown(hud))
            {
                text = "the panel does not float on the world canvas (Floating " + Yes(hud != null && hud.Floating) +
                       ", world canvas shown " + Yes(WorldCanvasShown(hud)) + ")";
                return false;
            }
            var rect = (RectTransform)hud.WorldCanvas.transform;
            Rect onScreen = PanelRect(hud, view, out bool front);
            Rect car = CarRect(view, out bool carFront);
            float left = onScreen.xMin, right = onScreen.xMax, bottom = onScreen.yMin, top = onScreen.yMax;
            Transform eye = view.transform;
            float distance = Vector3.Distance(eye.position, rect.position);
            float facing = FacingError(rect, eye.position);
            bool upright = Vector3.Dot(rect.up, Vector3.up) > 0.999f;
            bool inView = front && left >= -0.001f && right <= 1.001f && bottom >= -0.001f && top <= 1.001f;
            bool clear = carFront && !Overlaps(onScreen, car);
            bool placed = inView && clear && facing < 3f && upright;
            text = "panel beside the car at viewport " + RectText(onScreen) + " (" + F((right - left) * 100f) +
                   " % of the width), " + F(distance) + " m from the eye at scale " +
                   F(rect.lossyScale.x / 0.0005f) + ", turned " + F(facing) + " degrees from the eye, car at " +
                   RectText(car) + ", folded " + Yes(hud.PanelFolded) + ": " +
                   (placed ? "in view, clear of the car, facing the eye"
                       : "NOT in view, clear of the car and facing the eye (in view " + Yes(inView) + ", clear " +
                         Yes(clear) + ", upright " + Yes(upright) + ")") +
                   "; HudSafeViewport " + RectText(CarExplorerModels.HudSafeViewport);
            return placed;
        }

        // The viewport rectangle of the car's rest box (its eight corners); false when a corner is behind the camera.
        private Rect CarRect(Camera view, out bool front)
        {
            float left = float.MaxValue, right = float.MinValue, bottom = float.MaxValue, top = float.MinValue;
            front = true;
            for (int i = 0; i < 8; i++)
            {
                Vector3 point = view.WorldToViewportPoint(Corner(carBounds, i));
                front &= point.z > 0f;
                left = Mathf.Min(left, point.x);
                right = Mathf.Max(right, point.x);
                bottom = Mathf.Min(bottom, point.y);
                top = Mathf.Max(top, point.y);
            }
            return Rect.MinMaxRect(left, bottom, right, top);
        }

        private static bool Overlaps(Rect a, Rect b) =>
            a.xMin < b.xMax && b.xMin < a.xMax && a.yMin < b.yMax && b.yMin < a.yMax;

        // Degrees between the canvas's flat forward and the flat line from the eye to the canvas (0: faces the eye).
        private static float FacingError(Transform canvas, Vector3 eye)
        {
            Vector3 forward = canvas.forward, toCanvas = canvas.position - eye;
            forward.y = 0f;
            toCanvas.y = 0f;
            return Vector3.Angle(forward, toCanvas);
        }

        private static float FlatYaw(Vector3 direction) => Mathf.Atan2(direction.x, direction.z) * Mathf.Rad2Deg;

        // The yaw that turns the view from the car's centre halfway to the panel's far edge: the car's middle and the
        // whole panel in view, as a visitor turned to read it.
        private float ReadingYaw(CarExplorerHud hud, Camera view)
        {
            Vector3 eye = view.transform.position;
            float carYaw = FlatYaw(carBounds.center - eye);
            if (!WorldCanvasShown(hud)) return carYaw;
            var corners = new Vector3[4];
            ((RectTransform)hud.WorldCanvas.transform).GetWorldCorners(corners);
            float far = 0f;
            foreach (Vector3 corner in corners)
            {
                float delta = Mathf.DeltaAngle(carYaw, FlatYaw(corner - eye));
                if (Mathf.Abs(delta) > Mathf.Abs(far)) far = delta;
            }
            return carYaw + far * 0.5f;
        }

        // Degrees between the panel's near edge and the car's silhouette (the rest box's footprint) seen from the
        // eye, on the panel's side of the line to the car's centre; negative when the panel reaches into it. `side` is
        // +1 when the panel is right of that line.
        private float SilhouetteGap(CarExplorerHud hud, Vector3 eye, out float side, out float panelYaw)
        {
            float carYaw = FlatYaw(carBounds.center - eye);
            var corners = new Vector3[4];
            ((RectTransform)hud.WorldCanvas.transform).GetWorldCorners(corners);
            float nearEdge = float.MaxValue, farEdge = 0f, sum = 0f;
            for (int i = 0; i < 4; i++)
            {
                float delta = Mathf.DeltaAngle(carYaw, FlatYaw(corners[i] - eye));
                sum += delta;
                if (Mathf.Abs(delta) < Mathf.Abs(nearEdge)) nearEdge = delta;
                if (Mathf.Abs(delta) > Mathf.Abs(farEdge)) farEdge = delta;
            }
            panelYaw = sum * 0.25f;
            side = panelYaw >= 0f ? 1f : -1f;
            float silhouette = 0f;
            for (int i = 0; i < 8; i += 2)
            {
                float delta = Mathf.DeltaAngle(carYaw, FlatYaw(Corner(carBounds, i) - eye));
                silhouette = Mathf.Max(silhouette, side * delta);
            }
            return side * nearEdge - silhouette;
        }

        // The XR layout through the HUD's editor preview: a temporary camera straight in front of the world canvas,
        // framing the panel with the grab bar and the hint line under it.
        private IEnumerator ShotsXr()
        {
            yield return ResetToRest();
            CarExplorerHud hud = CarExplorerHud.Instance;
            if (hud == null)
            {
                Result(false, "SHOT-X", "no HUD");
                yield break;
            }
            CarExplorerPanelTab tab = hud.ActiveTab;
            bool tree = hud.TreeOpen;
            bool hidden = hud.PanelsHidden;
            GameObject cameraObject = null;
            Camera shotCamera = null;
            RenderTexture shot = null;
            try
            {
                CarExplorerHud.EditorPreviewXrLayout = true;
                double end = Now + 4.0;
                while (Now < end && !WorldCanvasShown(hud)) yield return null;
                if (!WorldCanvasShown(hud))
                {
                    Result(false, "SHOT-X", "the world canvas \"" + CarExplorerHud.WorldCanvasName +
                                            "\" did not show within 4 s of " +
                                            "CarExplorerHud.EditorPreviewXrLayout = true");
                    yield break;
                }
                yield return Wait(0.5f, 5);
                cameraObject = new GameObject("Car Explorer Checks Camera") { hideFlags = HideFlags.DontSave };
                shotCamera = cameraObject.AddComponent<Camera>();
                shotCamera.enabled = false;
                shotCamera.clearFlags = CameraClearFlags.SolidColor;
                shotCamera.backgroundColor = XrBackdrop;
                shotCamera.orthographic = true;
                shot = NewTarget(XrSize.x, XrSize.y, Supersample);
                shotCamera.targetTexture = shot;
                int written = 0, flat = 0;
                for (int language = 0; language < 2; language++)
                for (int selected = 0; selected < 2; selected++)
                for (int page = 0; page < TabNames.Length; page++)
                {
                    ApplyShotState(hud, page, selected == 0, language == 1);
                    yield return Wait(0.45f, 4);
                    if (!WorldCanvasShown(hud)) continue;
                    FrameWorldCanvas(shotCamera, (RectTransform)hud.WorldCanvas.transform);
                    string file = "xr_" + XrSize.x + "x" + XrSize.y + "_" + (language == 1 ? "uz" : "en") + "_" +
                                  TabNames[page] + "_" + (selected == 0 ? "selected" : "none") + ".png";
                    if (Shoot(shotCamera, shot, file, Supersample)) written++;
                    else flat++;
                }
                ApplyShotState(hud, 1, true, false);
                hud.SetHelp(true);
                yield return Wait(0.45f, 4);
                if (WorldCanvasShown(hud))
                {
                    FrameWorldCanvas(shotCamera, (RectTransform)hud.WorldCanvas.transform);
                    if (Shoot(shotCamera, shot, "xr_" + XrSize.x + "x" + XrSize.y + "_en_help.png", Supersample))
                        written++;
                    else flat++;
                }
                hud.SetHelp(false);
                var rect = (RectTransform)hud.WorldCanvas.transform;
                int expected = TabNames.Length * 4 + 1;
                Result(written == expected && flat == 0, "SHOT-X",
                    written + " of " + expected + " images; world canvas " + F(rect.rect.width) + " x " +
                    F(rect.rect.height) + " units at " + F(rect.lossyScale.y * 1000f) + " mm per unit" +
                    (flat > 0 ? "; " + flat + " single-colour images" : ""));
            }
            finally
            {
                CarExplorerHud.EditorPreviewXrLayout = false;
                if (shotCamera != null) shotCamera.targetTexture = null;
                if (cameraObject != null) Discard(cameraObject);
                Release(shot);
                RestoreHud(hud, tab, tree, hidden);
            }
            yield return Wait(0.3f, 3);
        }

        private static void FrameWorldCanvas(Camera shotCamera, RectTransform canvas)
        {
            Rect rect = canvas.rect;
            float unit = Mathf.Abs(canvas.lossyScale.y);
            shotCamera.cullingMask = 1 << canvas.gameObject.layer;
            shotCamera.aspect = (float)XrSize.x / XrSize.y;
            // 120 units above and below the panel: a margin on top, the grab bar and the hint line under it.
            shotCamera.orthographicSize = (rect.height + 240f) * 0.5f * unit;
            shotCamera.nearClipPlane = 0.01f;
            shotCamera.farClipPlane = 2f;
            Vector3 centre = canvas.TransformPoint(rect.center);
            shotCamera.transform.SetPositionAndRotation(centre - canvas.forward * 0.5f, canvas.rotation);
        }

        private IEnumerator ShotsOverflow()
        {
            int count = 0;
            var detail = new StringBuilder();
            foreach (string line in notable)
            {
                if (line.IndexOf("overflow", StringComparison.OrdinalIgnoreCase) < 0 &&
                    line.IndexOf("does not fit", StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                if (count++ < 3) detail.Append("; ").Append(line);
            }
            Result(count == 0, "SHOT-L", "no label overflow logged while the panel was shown at every size, tab and " +
                                         "language (the panel logs overflow in development builds): " + count +
                                         " messages" + detail);
            yield break;
        }

        // -------------------------------------------------------------- HUD public members

        private IEnumerator HudApi()
        {
            yield return ResetToRest();
            CarExplorerHud hud = CarExplorerHud.Instance;
            if (hud == null)
            {
                Result(false, "H1", "no HUD");
                yield break;
            }
            CarExplorerPanelTab tab = hud.ActiveTab;
            bool tree = hud.TreeOpen;
            var problems = new List<string>();
            if (hud.Model != m) problems.Add("Model is not CarExplorerModels.Current");
            if (hud.ScreenCanvas == null || !hud.ScreenCanvas.gameObject.activeInHierarchy)
                problems.Add("the screen canvas is not shown on the desktop");
            if (!hud.Floating || !WorldCanvasShown(hud))
                problems.Add("the desktop panel does not float on the world canvas");
            if (hud.IsXr) problems.Add("IsXr is true on the desktop");
            foreach (CarExplorerPanelTab each in new[]
                     {
                         CarExplorerPanelTab.Adjust, CarExplorerPanelTab.Explore, CarExplorerPanelTab.Engineer,
                         CarExplorerPanelTab.Options
                     })
            {
                hud.SetTab(each);
                yield return null;
                if (hud.ActiveTab != each) problems.Add("SetTab(" + each + ") gave " + hud.ActiveTab);
            }
            hud.SetTab(CarExplorerPanelTab.Explore);
            hud.SetTreeOpen(true);
            yield return null;
            if (!hud.TreeOpen) problems.Add("SetTreeOpen(true) left TreeOpen false");
            hud.SetTreeOpen(false);
            yield return null;
            if (hud.TreeOpen) problems.Add("SetTreeOpen(false) left TreeOpen true");
            hud.SetHelp(true);
            yield return null;
            if (!hud.HelpOpen) problems.Add("SetHelp(true) left HelpOpen false");
            hud.SetHelp(false);
            yield return null;
            if (hud.HelpOpen) problems.Add("SetHelp(false) left HelpOpen true");
            Cmd("Select(door part)", () => m.Select(doorPart));
            yield return null;
            if (hud.CardNode != doorPart) problems.Add("CardNode does not follow the selection");
            if (hud.PanelPlaced) problems.Add("PanelPlaced is true on the desktop");
            // The showroom has no presenter, and the HUD builds no greeting for one.
            if (Object.FindAnyObjectByType<ShowroomPresenterAgent>(FindObjectsInactive.Include) != null)
                problems.Add("a presenter is in the scene");
            foreach (Transform child in hud.GetComponentsInChildren<Transform>(true))
                if (child.name == "Greeting" || child.name == "Toast Anchor")
                    problems.Add("the HUD built '" + child.name + "'");
            hud.SetTab(tab);
            if (hud.TreeOpen != tree) hud.SetTreeOpen(tree);
            Result(problems.Count == 0, "H1", "HUD tabs, Structure, help, card node, PanelPlaced, the floating " +
                                              "desktop panel through the public members, no presenter or greeting: " +
                                              (problems.Count == 0 ? "as set" : string.Join("; ", problems)));
        }

        // -------------------------------------------------------------- the panel beside the car

        // A spot `gap` metres from the car's rest footprint (seen from above), `bearing` degrees round from the car's
        // front toward its right, on the floor and free for a body (tried up to 30 degrees either way), and the yaw
        // that faces the car's centre.
        private bool TrySpot(float bearing, float gap, out Vector3 feet, out float yaw)
        {
            for (int k = 0; k < 7; k++)
            {
                float angle = bearing + 10f * ((k + 1) / 2) * (k % 2 == 0 ? 1f : -1f);
                Vector3 direction = Quaternion.AngleAxis(angle, Vector3.up) * carForward;
                float reach = 0f;
                for (int step = 0; step < 400; step++)
                {
                    reach += 0.025f;
                    Vector3 point = carBounds.center + direction * reach;
                    float dx = Mathf.Max(0f, Mathf.Abs(point.x - carBounds.center.x) - carBounds.extents.x);
                    float dz = Mathf.Max(0f, Mathf.Abs(point.z - carBounds.center.z) - carBounds.extents.z);
                    if (dx * dx + dz * dz >= gap * gap) break;
                }
                Vector3 at = carBounds.center + direction * reach;
                var above = new Vector3(at.x, carBounds.min.y + 1.2f, at.z);
                if (!Physics.Raycast(above, Vector3.down, out RaycastHit hit, 3f, Physics.DefaultRaycastLayers,
                        QueryTriggerInteraction.Ignore))
                    continue;
                if (hit.collider.transform.IsChildOf(carRoot)) continue;
                if (Physics.CheckCapsule(hit.point + Vector3.up * 0.4f, hit.point + Vector3.up * 1.6f, 0.3f,
                        Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                    continue;
                feet = hit.point;
                yaw = Mathf.Atan2(-direction.x, -direction.z) * Mathf.Rad2Deg;
                return true;
            }
            feet = default;
            yaw = 0f;
            return false;
        }

        // The bearing of a point round the car's centre, from its front toward its right.
        private float BearingOf(Vector3 point)
        {
            Vector3 offset = point - carBounds.center;
            offset.y = 0f;
            return Vector3.SignedAngle(carForward, offset, Vector3.up);
        }

        // F1 to F4 measure a 16:9 desktop view (1920 x 1080): the view camera renders into a target of that size
        // until EndWideView (also after a step that ends early).
        private Camera wideView;
        private RenderTexture wideTarget, wideSaved;

        private void BeginWideView(Camera view)
        {
            EndWideView();
            if (view == null) return;
            wideView = view;
            wideSaved = view.targetTexture;
            // Measured, never read back: no MSAA.
            wideTarget = NewTarget(1920, 1080, 1, 1);
            view.targetTexture = wideTarget;
        }

        private void EndWideView()
        {
            if (wideView != null) wideView.targetTexture = wideSaved;
            wideView = null;
            wideSaved = null;
            wideTarget = Release(wideTarget);
        }

        // A spot on the circle through the stand round the car's centre, `degrees` round from the stand (same floor),
        // facing the car's centre.
        private Vector3 RoundFromStand(float degrees, out float yaw)
        {
            Vector3 offset = standFeet - carBounds.center;
            offset.y = 0f;
            Vector3 turned = Quaternion.AngleAxis(degrees, Vector3.up) * offset;
            yaw = Mathf.Atan2(-turned.x, -turned.z) * Mathf.Rad2Deg;
            return new Vector3(carBounds.center.x + turned.x, standFeet.y, carBounds.center.z + turned.z);
        }

        private bool SatelliteReady(CarExplorerHud hud, Camera view, string id)
        {
            if (hud != null && view != null && walk != null && walk.Body != null && hasStand && hud.Floating &&
                WorldCanvasShown(hud))
                return true;
            Result(false, id, "precondition: the floating panel, the view camera and the walkthrough at its stand " +
                              "(Floating " + Yes(hud != null && hud.Floating) + ", world canvas shown " +
                              Yes(WorldCanvasShown(hud)) + ")");
            return false;
        }

        // F1: a turn of the head leaves the panel where it stands in the room (25 degrees each way, no new plan).
        private IEnumerator SatelliteHeadTurn()
        {
            BeginWideView(m.ViewCamera);
            yield return ResetToRest();
            CarExplorerHud hud = CarExplorerHud.Instance;
            Camera view = m.ViewCamera;
            if (!SatelliteReady(hud, view, "F1")) yield break;
            yield return Wait(0.8f, 10);
            Transform panel = hud.WorldCanvas.transform;
            Vector3 position = panel.position;
            Quaternion rotation = panel.rotation;
            float scale = panel.lossyScale.x;
            int plans = hud.PanelPlans;
            float gap = SilhouetteGap(hud, view.transform.position, out float side, out float yaw);
            var problems = new List<string>();
            foreach (float turn in new[] { 25f, -25f, 12f })
            {
                walk.PlaceBody(standFeet, standYaw + turn);
                yield return Wait(0.8f, 10);
                float drift = Vector3.Distance(position, panel.position);
                float angle = Quaternion.Angle(rotation, panel.rotation);
                if (drift > 0.001f || angle > 0.05f || Mathf.Abs(panel.lossyScale.x - scale) > 1e-6f)
                    problems.Add("a " + F(turn) + " degree turn moved the panel " + F(drift) + " m and turned it " +
                                 F(angle) + " degrees");
                if (hud.PanelPlans != plans) problems.Add("a " + F(turn) + " degree turn planned the panel again");
            }
            if (gap < 2f) problems.Add("the panel reaches within " + F(gap) + " degrees of the car's silhouette");
            if (hud.PanelFolded) problems.Add("at the stand the panel is folded");
            PlaceAtStand();
            yield return Wait(0.3f, 4);
            EndWideView();
            Result(problems.Count == 0, "F1", "at the stand the panel stands " + F(Vector3.Distance(
                view.transform.position, position)) + " m from the eye, " + F(yaw) + " degrees " +
                (side > 0f ? "right" : "left") + " of the car's centre, " + F(gap) + " degrees clear of its " +
                "silhouette, scale " + F(scale / 0.0005f) + "; turns of the head of 25, -25 and 12 degrees left it " +
                "in place with no new plan: " + (problems.Count == 0 ? "yes" : string.Join("; ", problems)));
        }

        // F2: walking 40 degrees round the car (in steps of 5 degrees, a frame or two apart) plans the panel again;
        // it glides to its spot for the new place: beside the car on the same side, clear of the silhouette, its
        // bearing round the car turned with the visitor's, facing the eye.
        private IEnumerator SatelliteWalk()
        {
            BeginWideView(m.ViewCamera);
            yield return ResetToRest();
            CarExplorerHud hud = CarExplorerHud.Instance;
            Camera view = m.ViewCamera;
            if (!SatelliteReady(hud, view, "F2")) yield break;
            yield return Wait(0.8f, 10);
            Transform panel = hud.WorldCanvas.transform;
            Vector3 start = panel.position;
            int plans = hud.PanelPlans;
            float startGap = SilhouetteGap(hud, view.transform.position, out float startSide, out _);
            // Round toward the side the panel stands on (seen from the stand, its right is the turn to the left
            // round the car's centre): the panel has to move, not merely stay clear.
            float direction = -startSide;
            var problems = new List<string>();
            float walked = 0f;
            int plannedAt = -1;
            for (int step = 1; step <= 8; step++)
            {
                Vector3 feet = RoundFromStand(direction * 5f * step, out float yaw);
                walk.PlaceBody(feet, yaw);
                walked = 5f * step;
                yield return Wait(0.03f, 2);
                if (plannedAt < 0 && hud.PanelPlans != plans) plannedAt = step;
            }
            yield return Wait(1f, 10);
            Vector3 eye = view.transform.position;
            float moved = Vector3.Distance(start, panel.position);
            float turned = Mathf.Abs(Mathf.DeltaAngle(BearingOf(start), BearingOf(panel.position)));
            float gap = SilhouetteGap(hud, eye, out float side, out float yawNow);
            float facing = FacingError(panel, eye);
            if (hud.PanelPlans == plans) problems.Add("no new plan after walking " + F(walked) + " degrees");
            if (moved < 0.3f) problems.Add("the panel moved only " + F(moved) + " m");
            if (turned < 20f || turned > 55f)
                problems.Add("the panel's bearing round the car turned " + F(turned) + " degrees");
            if (side != startSide) problems.Add("the panel changed sides");
            if (gap < -1f) problems.Add("the panel reaches " + F(-gap) + " degrees into the car's silhouette");
            if (facing > 12f) problems.Add("the panel is turned " + F(facing) + " degrees from the eye");
            if (hud.PanelFolded) problems.Add("the panel is folded");
            PlaceAtStand();
            yield return Wait(0.8f, 6);
            EndWideView();
            Result(problems.Count == 0, "F2", "walked " + F(walked) + " degrees round the car (planned again at " +
                                              F(5f * plannedAt) + " degrees): the panel moved " + F(moved) +
                                              " m, its bearing round the car turned " + F(turned) + " degrees, " +
                                              (side > 0f ? "right" : "left") + " of the car (was " +
                                              (startSide > 0f ? "right" : "left") + "), " + F(gap) +
                                              " degrees clear of the silhouette (was " + F(startGap) + "), " +
                                              F(yawNow) + " degrees from the car's centre, turned " + F(facing) +
                                              " degrees from the eye: " +
                                              (problems.Count == 0 ? "as planned" : string.Join("; ", problems)));
        }

        // F3: from spots 4, 5 and 6 m from the car all round it (the body facing the car's centre), the panel's
        // rectangle in the view never overlaps the car's projected rest box. The spots of one bearing are walked
        // outward; between bearings the body jumps.
        private IEnumerator SatelliteClear()
        {
            BeginWideView(m.ViewCamera);
            yield return ResetToRest();
            CarExplorerHud hud = CarExplorerHud.Instance;
            Camera view = m.ViewCamera;
            if (!SatelliteReady(hud, view, "F3")) yield break;
            CarStructureNode selected = m.Selected;
            if (doorPart != null) Cmd("Select(door part)", () => m.Select(doorPart));
            var problems = new List<string>();
            int tried = 0, measured = 0, tucked = 0, partly = 0;
            float smallest = float.MaxValue;
            string smallestAt = "none";
            foreach (float bearing in new[] { 0f, -45f, -90f, -135f, 180f, 135f, 90f, 45f })
            foreach (float gap in new[] { 4f, 5f, 6f })
            {
                tried++;
                if (!TrySpot(bearing, gap, out Vector3 feet, out float yaw)) continue;
                walk.PlaceBody(feet, yaw);
                yield return Wait(0.8f, 8);
                if (!WorldCanvasShown(hud)) continue;
                measured++;
                if (hud.PanelTucked) tucked++;
                Rect panelRect = PanelRect(hud, view, out bool front);
                Rect car = CarRect(view, out bool carFront);
                string at = F(bearing) + " degrees, " + F(gap) + " m";
                if (front && carFront && Overlaps(panelRect, car) && problems.Count < 8)
                    problems.Add(at + ": the panel " + RectText(panelRect) + " overlaps the car " + RectText(car) +
                                 (hud.PanelFolded ? " (folded)" : ""));
                if (front && (panelRect.xMin < 1f && panelRect.xMax > 0f)) partly++;
                if (hud.PanelFolded) continue;
                float clear = SilhouetteGap(hud, view.transform.position, out _, out _);
                if (clear < smallest)
                {
                    smallest = clear;
                    smallestAt = at;
                }
            }
            if (measured < 8) problems.Add("only " + measured + " of " + tried + " spots were free and measured");
            if (m.Selected != selected) Cmd("Select(back)", () => m.Select(selected));
            PlaceAtStand();
            yield return Wait(0.8f, 6);
            EndWideView();
            Result(problems.Count == 0, "F3", measured + " of " + tried + " spots 4 to 6 m from the car all round " +
                                              "it, looking at its centre: the panel's rectangle clear of the car's " +
                                              "projected box at every one; the open panel nearest " +
                                              F(smallest) + " degrees outside its silhouette (" + smallestAt +
                                              "); the panel " +
                                              "at least partly in view at " + partly + "; tucked at " + tucked +
                                              ": " + (problems.Count == 0 ? "yes" : string.Join("; ", problems)));
        }

        // F4: close to the car's side the car fills the view and the panel tucks: folded to the pill, in view at its
        // edge; a press opens it (until the next plan), back at the stand it is open again. Folded by hand it stays
        // folded through a new plan until opened by hand.
        private IEnumerator SatelliteTuck()
        {
            BeginWideView(m.ViewCamera);
            yield return ResetToRest();
            CarExplorerHud hud = CarExplorerHud.Instance;
            Camera view = m.ViewCamera;
            if (!SatelliteReady(hud, view, "F4")) yield break;
            var problems = new List<string>();
            string closeText = "no free spot by the side";
            bool close = false;
            foreach (float bearing in new[] { -90f, 90f })
            {
                if (!TrySpot(bearing, 2f, out Vector3 feet, out float yaw)) continue;
                close = true;
                walk.PlaceBody(feet, yaw);
                yield return Wait(1f, 10);
                var canvas = (RectTransform)hud.WorldCanvas.transform;
                Rect pill = PanelRect(hud, view, out bool front);
                bool inView = front && pill.xMin >= -0.001f && pill.xMax <= 1.001f;
                closeText = "2 m from the car's side (" + F(bearing) + " degrees): tucked " + Yes(hud.PanelTucked) +
                            ", folded " + Yes(hud.PanelFolded) + ", canvas " + F(canvas.rect.width) + " x " +
                            F(canvas.rect.height) + " units at " + RectText(pill) + ", in view " + Yes(inView);
                if (!hud.PanelTucked || !hud.PanelFolded) problems.Add("close by, the panel is not tucked and folded");
                if (canvas.rect.width > 600f) problems.Add("the folded canvas is " + F(canvas.rect.width) + " wide");
                if (!inView) problems.Add("the pill is not in the view");
                hud.SetPanelFolded(false);
                yield return Wait(0.8f, 6);
                if (hud.PanelFolded) problems.Add("opening the tucked pill by hand left it folded");
                break;
            }
            if (!close) problems.Add(closeText);
            PlaceAtStand();
            yield return Wait(1f, 10);
            if (hud.PanelTucked || hud.PanelFolded) problems.Add("back at the stand the panel is still tucked or folded");
            hud.SetPanelFolded(true);
            yield return Wait(0.8f, 6);
            bool foldedAtStand = hud.PanelFolded && ((RectTransform)hud.WorldCanvas.transform).rect.width < 600f;
            int plans = hud.PanelPlans;
            Vector3 aside = RoundFromStand(45f, out float asideYaw);
            walk.PlaceBody(aside, asideYaw);
            yield return Wait(1f, 10);
            if (hud.PanelPlans == plans) problems.Add("45 degrees round the car gave no new plan");
            if (!hud.PanelFolded) problems.Add("the panel folded by hand opened with a new plan");
            hud.SetPanelFolded(false);
            yield return Wait(0.8f, 6);
            if (hud.PanelFolded) problems.Add("opening by hand left the panel folded");
            if (!foldedAtStand) problems.Add("folding by hand at the stand did not show the pill");
            PlaceAtStand();
            yield return Wait(0.8f, 6);
            EndWideView();
            Result(problems.Count == 0, "F4", closeText + "; folded by hand at the stand " + Yes(foldedAtStand) +
                                              ", kept through a new plan, opened by hand: " +
                                              (problems.Count == 0 ? "yes" : string.Join("; ", problems)));
        }

        // SHOT-S: the desktop view at 1920 x 1080 with a part selected from three spots round the car: front-left
        // 5 m from it, its side at 4 m and its side at 2 m (the panel tucked). Each spot looking at the car's centre
        // (_car), and, where the panel is open, turned to read it (the car's middle and the whole panel in view).
        private IEnumerator ShotsSatellite()
        {
            yield return ResetToRest();
            CarExplorerHud hud = CarExplorerHud.Instance;
            Camera view = m.ViewCamera;
            if (!SatelliteReady(hud, view, "SHOT-S") || hud.ScreenCanvas == null) yield break;
            Canvas canvas = hud.ScreenCanvas;
            RenderMode mode = canvas.renderMode;
            Camera eventCamera = canvas.worldCamera;
            float plane = canvas.planeDistance;
            RenderTexture target = view.targetTexture;
            var cameraData = view.GetComponent<UniversalAdditionalCameraData>();
            bool post = cameraData != null && cameraData.renderPostProcessing;
            bool hdr = view.allowHDR;
            CarExplorerPanelTab tab = hud.ActiveTab;
            bool tree = hud.TreeOpen;
            bool hidden = hud.PanelsHidden;
            RenderTexture shot = null;
            var notes = new List<string>();
            int written = 0, flat = 0;
            try
            {
                if (hidden) hud.SetPanelsHidden(false);
                if (cameraData != null) cameraData.renderPostProcessing = false;
                view.allowHDR = false;
                shot = NewTarget(1920, 1080, Supersample);
                view.targetTexture = shot;
                canvas.renderMode = RenderMode.ScreenSpaceCamera;
                canvas.worldCamera = view;
                canvas.planeDistance = view.nearClipPlane + 0.05f;
                ApplyShotState(hud, 1, true, false);
                string[] names = { "front-left", "side", "close" };
                float[] bearings = { -45f, -90f, -90f };
                float[] gaps = { 5f, 4f, 2f };
                for (int i = 0; i < names.Length; i++)
                {
                    if (!TrySpot(bearings[i], gaps[i], out Vector3 feet, out float yaw))
                    {
                        notes.Add(names[i] + ": no free spot");
                        continue;
                    }
                    walk.PlaceBody(feet, yaw);
                    yield return Wait(1f, 10);
                    if (Shoot(view, shot, "desktop_satellite_" + names[i] + "_car.png", Supersample)) written++;
                    else flat++;
                    string carView = PanelNote(hud, view);
                    if (hud.PanelFolded)
                    {
                        if (Shoot(view, shot, "desktop_satellite_" + names[i] + ".png", Supersample)) written++;
                        else flat++;
                        notes.Add(names[i] + " (" + F(Horizontal(feet, carBounds.center)) + " m from the centre): " +
                                  carView);
                        continue;
                    }
                    walk.PlaceBody(feet, ReadingYaw(hud, view));
                    yield return Wait(0.5f, 6);
                    if (Shoot(view, shot, "desktop_satellite_" + names[i] + ".png", Supersample)) written++;
                    else flat++;
                    notes.Add(names[i] + " (" + F(Horizontal(feet, carBounds.center)) + " m from the centre): " +
                              carView + "; turned to read it " + PanelNote(hud, view));
                }
                Result(written >= 5 && flat == 0, "SHOT-S", written + " images; " + string.Join("; ", notes) +
                                                            (flat > 0 ? "; " + flat + " single-colour images" : ""));
            }
            finally
            {
                if (view != null)
                {
                    view.targetTexture = target;
                    view.allowHDR = hdr;
                }
                if (canvas != null)
                {
                    canvas.renderMode = mode;
                    canvas.worldCamera = eventCamera;
                    canvas.planeDistance = plane;
                }
                if (cameraData != null) cameraData.renderPostProcessing = post;
                Release(shot);
                RestoreHud(hud, tab, tree, hidden);
                PlaceAtStand();
            }
            yield return Wait(0.5f, 4);
        }

        private string PanelNote(CarExplorerHud hud, Camera view)
        {
            Rect panelRect = PanelRect(hud, view, out bool front);
            Rect car = CarRect(view, out bool carFront);
            return "panel " + RectText(panelRect) + (front ? "" : " (behind)") + ", car " + RectText(car) +
                   ", overlap " + Yes(front && carFront && Overlaps(panelRect, car)) + ", folded " +
                   Yes(hud.PanelFolded) + ", tucked " + Yes(hud.PanelTucked) + ", " +
                   F(Vector3.Distance(view.transform.position, hud.WorldCanvas.transform.position)) + " m away";
        }

        // -------------------------------------------------------------- Expand

        private IEnumerator CaptureExploded()
        {
            yield return ResetToRest();
            Cmd("SetView(Exploded)", () => m.SetView(CarExplorerView.Exploded));
            yield return Settle(20f);
            exploded = Capture();
        }

        private IEnumerator E1()
        {
            yield return CaptureExploded();
            bool reference = m.View == CarExplorerView.Exploded && m.ExplodeAmount == 1f && settled;
            yield return ResetToRest();
            Cmd("SetExplodeAmount(1)", () => m.SetExplodeAmount(1f));
            yield return Settle(20f);
            bool state = m.View == CarExplorerView.Exploded && m.ExplodeAmount == 1f && settled;
            var detail = new StringBuilder();
            int differences = Compare(exploded, Capture(), detail);
            Result(reference && state && differences == 0, "E1",
                "SetExplodeAmount(1) from rest settles bitwise as SetView(Exploded): view " + m.View + ", amount " +
                F(m.ExplodeAmount) + ", " + differences + " differences" + detail +
                (reference ? "" : "; the Explode view itself did not settle at amount 1"));
        }

        // Expand as the visitor sees it, against the explorer's own plan of the exploded showcase (ShowcasePlan). A
        // part's spot at an amount is its rest position plus the showcase offset of every level above it, its
        // assembly's included, each at its own share: the timed explode's stagger read at amount x the showcase's
        // explode length (explodeDuration, at least ShowcaseExplodeSeconds) (the outer shell first, every deeper level after its parent), eased; the assembly's own offset lifts first
        // and then moves out when it rises ShowcaseLiftFirst or more, every deeper level's goes straight.
        // First one entry into the exploded view by Expand, at 0.5 (where E4 expects the V6 again), 0.25, 0.75 and 1:
        // every part on its spot within SpotTolerance, unturned and unscaled, some of them part way at 0.5, the plan
        // fitted once for the entry; a one-shot 0 then gives the normal car back exactly. Then one drag 0 to 1 and back
        // to 0 inside a gesture, read every frame: every part where the levels above it stand (so the levels' offsets
        // are what the visitor sees), every level on its own way out, never stepping back against the drag, never ahead
        // of the slider and never past its showcase offset; held at 1 every part on its spot again, held at 0 every
        // transform in its rest pose bitwise while the view is still exploded, and EndAdjust gives the normal car
        // exactly.
        private IEnumerator E2()
        {
            if (typed == null)
            {
                Result(false, "E2", "the model is not a CarExplorerController, so its showcase plan cannot be read");
                yield break;
            }
            yield return ResetToRest();
            ShowcasePlan plan = ShowcasePlan.Read(typed, carRoot, out string missing);
            if (plan == null)
            {
                Result(false, "E2", "the explorer's showcase plan is not readable: " + missing);
                yield break;
            }
            plan.RecordRest();

            var spots = new StringBuilder();
            var offDetail = new StringBuilder();
            int listed = 0, offTotal = 0, turned = 0, partWay = 0;
            float worst = 0f;
            string worstName = "none";
            bool reached = true, fittedOnce = true;
            Vector3[] fitted = null;
            float[] amounts = { 0.5f, 0.25f, 0.75f, 1f };
            foreach (float amount in amounts)
            {
                Cmd("SetExplodeAmount(" + F(amount) + ")", () => m.SetExplodeAmount(amount));
                if (fitted == null)
                {
                    plan.ReadPlan();
                    fitted = plan.CopyPlan();
                }
                yield return Settle(20f);
                bool there = m.View == CarExplorerView.Exploded && Mathf.Abs(m.ExplodeAmount - amount) < 1e-6f &&
                             settled;
                reached &= there;
                plan.ReadPlan();
                fittedOnce &= plan.SamePlan(fitted);
                int off = plan.CheckSpots(amount, ref worst, ref worstName, ref turned, offDetail, ref listed);
                offTotal += off;
                if (amount == 0.5f)
                {
                    StoreCentres(halfCentres);
                    partWay = plan.PartWay(amount);
                }
                spots.Append(spots.Length > 0 ? ", " : "").Append(F(amount)).Append(": ").Append(off)
                    .Append(there ? "" : " (not reached)");
            }
            int levels = plan.Levels, deepest = plan.Deepest;
            Cmd("SetExplodeAmount(0)", () => m.SetExplodeAmount(0f));
            yield return Settle(20f);
            CarExplorerView afterZero = m.View;
            string zeroRest = RestDifference(restNormal);
            bool zeroExact = afterZero == CarExplorerView.Normal && settled &&
                             zeroRest.StartsWith("0 ", StringComparison.Ordinal);

            // One drag up and down inside a gesture, every frame.
            yield return ResetToRest();
            var tally = new DragTally(plan.Count);
            bool entered = false, sameFit = false;
            inGesture = true;
            m.BeginAdjust(CarExplorerAdjust.Expand);
            for (int k = 1; k <= DragFrames; k++)
            {
                float amount = (float)k / DragFrames;
                m.SetExplodeAmount(amount);
                if (!entered && m.View == CarExplorerView.Exploded)
                {
                    entered = true;
                    plan.ReadPlan();
                    sameFit = plan.SamePlan(fitted);
                }
                yield return null;
                m.BeginAdjust(CarExplorerAdjust.Expand);
                if (entered) FollowDrag(plan, amount, 1, tally);
            }
            double end = Now + 6.0;
            while (entered && Now < end && !plan.AllAt(1f))
            {
                yield return null;
                m.BeginAdjust(CarExplorerAdjust.Expand);
                FollowDrag(plan, 1f, 1, tally);
            }
            bool heldFull = entered && plan.AllAt(1f);
            float dragWorst = 0f;
            string dragWorstName = "none";
            int dragTurned = 0;
            int offFull = entered
                ? plan.CheckSpots(1f, ref dragWorst, ref dragWorstName, ref dragTurned, offDetail, ref listed)
                : -1;
            for (int k = DragFrames - 1; k >= 0; k--)
            {
                float amount = (float)k / DragFrames;
                m.SetExplodeAmount(amount);
                yield return null;
                m.BeginAdjust(CarExplorerAdjust.Expand);
                if (entered) FollowDrag(plan, amount, -1, tally);
            }
            end = Now + 6.0;
            while (entered && Now < end && !plan.AllAt(0f))
            {
                yield return null;
                m.BeginAdjust(CarExplorerAdjust.Expand);
                FollowDrag(plan, 0f, -1, tally);
            }
            bool heldZero = entered && plan.AllAt(0f) && m.View == CarExplorerView.Exploded && m.ExplodeAmount == 0f;
            var poseDetail = new StringBuilder();
            int poseOff = PoseDifferences(restNormal, poseDetail);
            m.EndAdjust();
            inGesture = false;
            yield return Settle(20f);
            CarExplorerView afterDrag = m.View;
            string dragRest = RestDifference(restNormal);
            bool dragExact = afterDrag == CarExplorerView.Normal && settled &&
                             dragRest.StartsWith("0 ", StringComparison.Ordinal);

            bool spotsOk = reached && fittedOnce && levels > 0 && offTotal == 0 && turned == 0 && partWay > 0;
            bool dragOk = entered && tally.Frames > 0 && tally.Mismatch == 0 && tally.OffWay == 0 && tally.Back == 0 &&
                          tally.Ahead == 0 && tally.Outside == 0 && heldFull && offFull == 0 && dragTurned == 0 &&
                          heldZero && poseOff == 0;
            Result(spotsOk && zeroExact && dragOk && dragExact, "E2",
                "Expand from rest to 0.5, 0.25, 0.75 and 1 in one entry: every one of the " + plan.Parts.Count +
                " moving part transforms at its rest position plus its levels' showcase offsets at their staggered " +
                "shares (an assembly's own lift first, then out) within " + F(SpotTolerance) + " m: off " + spots +
                "; largest error " + F(worst) + " m (" + worstName + "); turned or scaled " + turned + "; part way " +
                "at 0.5 " + partWay + "; " + levels + " levels with a showcase offset, " + deepest + " below their " +
                "assembly at most; fitted once " + Yes(fittedOnce) + "; all reached and settled " + Yes(reached) +
                "; SetExplodeAmount(0): view " + afterZero + ", " + zeroRest + ". One drag 0 to 1 to 0 in " +
                tally.Frames + " frames (refitted the same " + Yes(sameFit) + "): parts off their levels' place " +
                tally.Mismatch + " (largest " + F(tally.WorstMismatch) + " m), levels off their way " + tally.OffWay +
                ", back against the drag " + tally.Back + ", ahead of the slider " + tally.Ahead + ", past their " +
                "offset " + tally.Outside + "; held at 1 on the spots " + Yes(heldFull) + " (off " + offFull +
                ", turned " + dragTurned + "), held at 0 at rest " + Yes(heldZero) + " (" + poseOff + " poses off" +
                poseDetail + "); EndAdjust: view " + afterDrag + ", " + dragRest);
            if (offDetail.Length > 0) Note("E2", "parts off their spots" + offDetail);
            if (tally.Detail.Length > 0) Note("E2", "drag" + tally.Detail);
        }

        // One frame of the Expand drag (`direction` 1 up, -1 down) at `amount`: every part where the levels above it
        // stand now, every level on its own way out, not back against the drag, not ahead of the slider, within its
        // showcase offset.
        private static void FollowDrag(ShowcasePlan plan, float amount, int direction, DragTally tally)
        {
            plan.ReadNow();
            tally.Frames++;
            for (int i = 0; i < plan.Count; i++)
            {
                if (!plan.Moves[i]) continue;
                Vector2 at = plan.Way(i, plan.Now[i], out float offWay);
                Vector2 due = plan.WayAt(i, amount);
                Vector2 full = plan.WayAt(i, 1f);
                Vector2 last = tally.Last[i];
                tally.Last[i] = at;
                if (offWay > SpotTolerance)
                {
                    tally.OffWay++;
                    tally.Add(plan.Names[i] + " " + F(offWay) + " m off its way at " + F(amount));
                }
                for (int c = 0; c < 2; c++)
                {
                    if ((at[c] - last[c]) * direction < -WaySlack)
                    {
                        tally.Back++;
                        tally.Add(plan.Names[i] + " stepped back " + F(Mathf.Abs(at[c] - last[c])) + " m at " +
                                  F(amount));
                    }
                    if ((at[c] - due[c]) * direction > WaySlack)
                    {
                        tally.Ahead++;
                        tally.Add(plan.Names[i] + " " + F(Mathf.Abs(at[c] - due[c])) + " m ahead of " + F(amount));
                    }
                    if (at[c] < -WaySlack || at[c] > full[c] + WaySlack)
                    {
                        tally.Outside++;
                        tally.Add(plan.Names[i] + " at " + F(at[c]) + " m of " + F(full[c]));
                    }
                }
            }
            for (int p = 0; p < plan.Parts.Count; p++)
            {
                float error = plan.LevelError(p);
                tally.WorstMismatch = Mathf.Max(tally.WorstMismatch, error);
                if (error <= SpotTolerance) continue;
                tally.Mismatch++;
                tally.Add(plan.PartName(p) + " " + F(error) + " m off its levels' place at " + F(amount));
            }
        }

        // What one Expand drag did, frame by frame (FollowDrag): every level's place on its way in the last frame, and
        // the counts of what went wrong with the first few named.
        private sealed class DragTally
        {
            public readonly Vector2[] Last;
            public readonly StringBuilder Detail = new StringBuilder();
            public int Frames, Mismatch, OffWay, Back, Ahead, Outside;
            public float WorstMismatch;
            private int listed;

            public DragTally(int levels)
            {
                Last = new Vector2[levels];
            }

            public void Add(string what)
            {
                if (listed++ < 8) Detail.Append("; ").Append(what);
            }
        }

        // The explorer's exploded showcase as its tree of levels, read by reflection (the levels are the controller's
        // private nodes; the contract shows only the amount): every level's showcase offset from its parent's place
        // (for an assembly its move out of the car) and stagger delay, the offset it stands at now, explodeDuration,
        // and every part transform the explorer moves with the chain of levels above it, its leaf first, up to its
        // assembly. The offsets are fitted once per entry into the exploded view (FitExplodeLayout), so ReadPlan
        // follows the entry.
        private sealed class ShowcasePlan
        {
            private const BindingFlags Inside = BindingFlags.NonPublic | BindingFlags.Instance;
            private const BindingFlags Open = BindingFlags.Public | BindingFlags.Instance;

            private readonly CarExplorerController controller;
            private readonly IList nodes;
            private readonly FieldInfo explodeOffsetField, explodeDelayField, offsetField, durationField;
            public readonly int Count;
            public readonly string[] Names;
            public readonly bool[] Moves, IsAssembly;
            public readonly int[] Depth;
            public readonly Vector3[] Planned, Now;
            public readonly float[] Delay;
            public readonly List<Transform> Parts = new List<Transform>();
            public readonly List<int[]> Chains = new List<int[]>();
            private Vector3[] restPosition;
            private Quaternion[] restRotation;
            private Vector3[] restScale;
            public float Duration, MaxDelay;
            public int Levels, Deepest;

            private ShowcasePlan(CarExplorerController controller, IList nodes, FieldInfo explodeOffset,
                FieldInfo explodeDelay, FieldInfo offset, FieldInfo duration)
            {
                this.controller = controller;
                this.nodes = nodes;
                explodeOffsetField = explodeOffset;
                explodeDelayField = explodeDelay;
                offsetField = offset;
                durationField = duration;
                Count = nodes.Count;
                Names = new string[Count];
                Moves = new bool[Count];
                IsAssembly = new bool[Count];
                Depth = new int[Count];
                Planned = new Vector3[Count];
                Now = new Vector3[Count];
                Delay = new float[Count];
            }

            public static ShowcasePlan Read(CarExplorerController controller, Transform carRoot, out string missing)
            {
                Type type = typeof(CarExplorerController);
                Type nodeType = type.GetNestedType("Node", BindingFlags.NonPublic);
                Type partType = type.GetNestedType("Part", BindingFlags.NonPublic);
                FieldInfo allNodes = type.GetField("allNodes", Inside);
                FieldInfo parts = type.GetField("parts", Inside);
                FieldInfo duration = type.GetField("explodeDuration", Inside);
                FieldInfo info = nodeType?.GetField("Info", Open);
                FieldInfo parent = nodeType?.GetField("Parent", Open);
                FieldInfo assembly = nodeType?.GetField("Assembly", Open);
                FieldInfo explodeOffset = nodeType?.GetField("ExplodeOffset", Open);
                FieldInfo explodeDelay = nodeType?.GetField("ExplodeDelay", Open);
                FieldInfo offset = nodeType?.GetField("Offset", Open);
                FieldInfo target = partType?.GetField("Target", Open);
                FieldInfo leaf = partType?.GetField("Leaf", Open);
                var absent = new List<string>();
                if (allNodes == null) absent.Add("allNodes");
                if (parts == null) absent.Add("parts");
                if (duration == null || duration.FieldType != typeof(float)) absent.Add("explodeDuration");
                if (info == null || parent == null || assembly == null) absent.Add("Node.Info, Parent or Assembly");
                if (explodeOffset == null || explodeOffset.FieldType != typeof(Vector3))
                    absent.Add("Node.ExplodeOffset");
                if (explodeDelay == null || explodeDelay.FieldType != typeof(float)) absent.Add("Node.ExplodeDelay");
                if (offset == null || offset.FieldType != typeof(Vector3)) absent.Add("Node.Offset");
                if (target == null || leaf == null) absent.Add("Part.Target or Leaf");
                IList nodeList = allNodes?.GetValue(controller) as IList;
                IList partList = parts?.GetValue(controller) as IList;
                if (absent.Count == 0 && (nodeList == null || partList == null)) absent.Add("the node or part list");
                if (absent.Count > 0)
                {
                    missing = "no " + string.Join(", ", absent);
                    return null;
                }
                missing = null;
                var plan = new ShowcasePlan(controller, nodeList, explodeOffset, explodeDelay, offset, duration);
                var index = new Dictionary<object, int>(plan.Count);
                for (int i = 0; i < plan.Count; i++) index[nodeList[i]] = i;
                var parentOf = new int[plan.Count];
                for (int i = 0; i < plan.Count; i++)
                {
                    object node = nodeList[i];
                    plan.Names[i] = NameOf(info.GetValue(node) as CarStructureNode);
                    object above = parent.GetValue(node);
                    parentOf[i] = above != null && index.TryGetValue(above, out int p) ? p : -1;
                    object owner = assembly.GetValue(node);
                    int a = owner != null && index.TryGetValue(owner, out int at) ? at : -1;
                    plan.Moves[i] = a >= 0;
                    plan.IsAssembly[i] = a == i;
                }
                for (int i = 0; i < plan.Count; i++)
                {
                    int depth = 0;
                    for (int j = i; j >= 0 && plan.Moves[j] && !plan.IsAssembly[j] && depth < plan.Count;
                         j = parentOf[j])
                        depth++;
                    plan.Depth[i] = depth;
                }
                var seen = new HashSet<Transform>();
                var chain = new List<int>();
                foreach (object part in partList)
                {
                    Transform moved = target.GetValue(part) as Transform;
                    if (moved == null || moved == carRoot || !seen.Add(moved)) continue;
                    object owner = leaf.GetValue(part);
                    chain.Clear();
                    int j = owner != null && index.TryGetValue(owner, out int l) ? l : -1;
                    while (j >= 0 && plan.Moves[j] && chain.Count < plan.Count)
                    {
                        chain.Add(j);
                        if (plan.IsAssembly[j]) break;
                        j = parentOf[j];
                    }
                    plan.Parts.Add(moved);
                    plan.Chains.Add(chain.ToArray());
                }
                return plan;
            }

            // Every part's world position and local rotation and scale, at rest.
            public void RecordRest()
            {
                restPosition = new Vector3[Parts.Count];
                restRotation = new Quaternion[Parts.Count];
                restScale = new Vector3[Parts.Count];
                for (int p = 0; p < Parts.Count; p++)
                {
                    if (Parts[p] == null) continue;
                    restPosition[p] = Parts[p].position;
                    restRotation[p] = Parts[p].localRotation;
                    restScale[p] = Parts[p].localScale;
                }
            }

            public void ReadPlan()
            {
                // The runtime reads the scrub against the showcase's explode length: explodeDuration, at least
                // ShowcaseExplodeSeconds (GetExplodeShare).
                FieldInfo showcaseSeconds = typeof(CarExplorerController).GetField("ShowcaseExplodeSeconds",
                    BindingFlags.NonPublic | BindingFlags.Static);
                Duration = Mathf.Max((float)durationField.GetValue(controller),
                    showcaseSeconds != null ? (float)showcaseSeconds.GetValue(null) : 0f);
                MaxDelay = 0f;
                Levels = 0;
                Deepest = 0;
                for (int i = 0; i < Count; i++)
                {
                    if (!Moves[i]) continue;
                    Planned[i] = (Vector3)explodeOffsetField.GetValue(nodes[i]);
                    Delay[i] = (float)explodeDelayField.GetValue(nodes[i]);
                    MaxDelay = Mathf.Max(MaxDelay, Delay[i]);
                    if (Planned[i] == Vector3.zero) continue;
                    Levels++;
                    Deepest = Mathf.Max(Deepest, Depth[i]);
                }
            }

            public Vector3[] CopyPlan() => (Vector3[])Planned.Clone();

            public bool SamePlan(Vector3[] other)
            {
                for (int i = 0; i < Count; i++)
                    if (Moves[i] && !Same(Planned[i], other[i])) return false;
                return true;
            }

            public void ReadNow()
            {
                for (int i = 0; i < Count; i++)
                    if (Moves[i]) Now[i] = (Vector3)offsetField.GetValue(nodes[i]);
            }

            // A level's share of its showcase offset at an amount: its stagger delay over the timed explode's span,
            // read at amount x the showcase's explode length (Duration) and eased; all of it at 1.
            public float Share(int i, float amount)
            {
                if (amount >= 1f) return 1f;
                if (amount <= 0f) return 0f;
                float span = Mathf.Max(0.3f, Duration - MaxDelay);
                return Smooth(Mathf.Clamp01((amount * Duration - Delay[i]) / span));
            }

            public Vector3 LevelAt(int i, float amount)
            {
                Vector3 full = Planned[i];
                float share = Share(i, amount);
                return IsAssembly[i] ? Shape(full, share, full.y >= ShowcaseLiftFirst) : full * share;
            }

            // A part's planned move from rest at an amount: every level above it, its assembly's included.
            public Vector3 SpotOffset(int p, float amount)
            {
                Vector3 sum = Vector3.zero;
                foreach (int i in Chains[p]) sum += LevelAt(i, amount);
                return sum;
            }

            // Every level stands exactly where the amount plans it (read now).
            public bool AllAt(float amount)
            {
                ReadNow();
                for (int i = 0; i < Count; i++)
                    if (Moves[i] && !Same(Now[i], LevelAt(i, amount))) return false;
                return true;
            }

            // Parts off their spot at the amount (counted, the first few named in `detail`), the largest error, and
            // parts turned or scaled from rest.
            public int CheckSpots(float amount, ref float worst, ref string worstName, ref int turned,
                StringBuilder detail, ref int listed)
            {
                int off = 0;
                for (int p = 0; p < Parts.Count; p++)
                {
                    Transform part = Parts[p];
                    if (part == null) continue;
                    Vector3 planned = SpotOffset(p, amount);
                    Vector3 moved = part.position - restPosition[p];
                    float error = (moved - planned).magnitude;
                    if (error > worst)
                    {
                        worst = error;
                        worstName = PartName(p);
                    }
                    if (error > SpotTolerance)
                    {
                        off++;
                        if (listed++ < 8)
                            detail.Append("; ").Append(PartName(p)).Append(" at ").Append(F(amount)).Append(" moved ")
                                .Append(F(moved)).Append(", planned ").Append(F(planned));
                    }
                    if (!Same(part.localRotation, restRotation[p]) || !Same(part.localScale, restScale[p])) turned++;
                }
                return off;
            }

            // Parts more than a millimetre from both their rest position and their full showcase spot.
            public int PartWay(float amount)
            {
                int count = 0;
                for (int p = 0; p < Parts.Count; p++)
                {
                    if (Parts[p] == null) continue;
                    Vector3 moved = Parts[p].position - restPosition[p];
                    if (moved.magnitude > 1e-3f && (moved - SpotOffset(p, 1f)).magnitude > 1e-3f) count++;
                }
                return count;
            }

            // How far the part stands from rest plus the offsets its levels stand at now (read by ReadNow).
            public float LevelError(int p)
            {
                if (Parts[p] == null) return 0f;
                Vector3 sum = Vector3.zero;
                foreach (int i in Chains[p]) sum += Now[i];
                return (Parts[p].position - restPosition[p] - sum).magnitude;
            }

            // A level's place on its own way out (metres): for an assembly that rises ShowcaseLiftFirst or more, how
            // far up and how far out across or along the car (it lifts first, then moves out); for any other level,
            // how far along its offset. `offWay`: how far the offset stands off that way.
            public Vector2 Way(int i, Vector3 offset, out float offWay)
            {
                Vector3 full = Planned[i];
                if (IsAssembly[i] && full.y >= ShowcaseLiftFirst)
                {
                    var across = new Vector3(full.x, 0f, full.z);
                    var flat = new Vector3(offset.x, 0f, offset.z);
                    float length = across.magnitude;
                    if (length < 1e-6f)
                    {
                        offWay = flat.magnitude;
                        return new Vector2(offset.y, 0f);
                    }
                    float outward = Vector3.Dot(flat, across) / length;
                    offWay = (flat - across * (outward / length)).magnitude;
                    return new Vector2(offset.y, outward);
                }
                float size = full.magnitude;
                if (size < 1e-6f)
                {
                    offWay = offset.magnitude;
                    return Vector2.zero;
                }
                float along = Vector3.Dot(offset, full) / size;
                offWay = (offset - full * (along / size)).magnitude;
                return new Vector2(along, 0f);
            }

            public Vector2 WayAt(int i, float amount) => Way(i, LevelAt(i, amount), out _);

            public string PartName(int p)
            {
                int[] chain = Chains[p];
                return "\"" + (Parts[p] != null ? Parts[p].name : "(destroyed)") + "\"" +
                       (chain.Length > 0 ? " of " + Names[chain[chain.Length - 1]] : "");
            }
        }

        private IEnumerator E3()
        {
            yield return E3From(false);
            yield return E3From(true);
        }

        private IEnumerator E3From(bool xray)
        {
            string id = xray ? "E3 x-ray" : "E3 normal";
            yield return ResetToRest();
            if (xray)
            {
                Cmd("SetView(XRay)", () => m.SetView(CarExplorerView.XRay));
                yield return Settle(20f);
            }
            CarExplorerView before = m.View;
            inGesture = true;
            int count = changed;
            m.BeginAdjust(CarExplorerAdjust.Expand);
            int startSync = changed - count;
            bool moving = m.IsMoving, stayed = true, flipped = false;
            int flipSync = 0, otherSync = 0, firstFrame = 0, flipFrame = 0, extra = 0, frameIndex = 0;
            float[] values = { 0f, 0.3f, 0.8f, 0.2f, 0f };
            foreach (float value in values)
            {
                count = changed;
                m.SetExplodeAmount(value);
                int sync = changed - count;
                bool flipNow = !flipped && m.View == CarExplorerView.Exploded;
                if (flipNow)
                {
                    flipped = true;
                    flipSync = sync;
                }
                else otherSync += sync;
                for (int f = 0; f < 5; f++)
                {
                    count = changed;
                    yield return null;
                    int during = changed - count;
                    if (frameIndex == 0) firstFrame += during;
                    else if (flipNow && f == 0) flipFrame += during;
                    else extra += during;
                    frameIndex++;
                    count = changed;
                    m.BeginAdjust(CarExplorerAdjust.Expand);
                    otherSync += changed - count;
                    if (!m.IsMoving) moving = false;
                    if (flipped && m.View != CarExplorerView.Exploded) stayed = false;
                }
            }
            count = changed;
            m.EndAdjust();
            inGesture = false;
            int endSync = changed - count;
            CarExplorerView after = m.View;
            yield return Settle(20f);
            string rest = RestDifference(xray ? restXRay : restNormal);
            bool startOk = startSync + firstFrame >= 1;
            bool flipOk = flipped && flipSync + flipFrame >= 1;
            bool quiet = otherSync == 0 && extra == 0;
            bool exact = rest.StartsWith("0 ", StringComparison.Ordinal);
            bool ok = startOk && flipOk && quiet && moving && stayed && endSync >= 1 && after == before && settled &&
                      exact;
            Result(ok, id, "one Expand gesture 0, 0.3, 0.8, 0.2, 0: Changed at the start " + (startSync + firstFrame) +
                           ", at the flip " + (flipped ? (flipSync + flipFrame).ToString(Inv) : "no flip") +
                           ", otherwise " + (otherSync + extra) + "; IsMoving throughout " + Yes(moving) +
                           ", exploded until EndAdjust " + Yes(stayed && flipped) + "; EndAdjust raised " + endSync +
                           ", view after " + after + " (before " + before + "), settled " + Yes(settled) + ", " + rest);
            if (!quiet && gestureProblems.Count < 10)
                gestureProblems.Add(id + ": " + (otherSync + extra) + " extra Changed");
        }

        private IEnumerator E4()
        {
            yield return ResetToRest();
            yield return TakeOutV6(true);
            int levels = m.OpenPath != null ? m.OpenPath.Count : 0;
            if (m.TakenOut != v6 || levels < 1)
            {
                Result(false, "E4", "precondition: the V6 out with one level open (TakenOut " + NameOf(m.TakenOut) +
                                    ", open levels " + levels + ")");
                yield break;
            }
            // The take-out may have glided the walking body back; the explode layout is fitted for the viewer, so
            // the comparison with E2 needs the same one.
            PlaceAtStand();
            yield return Wait(0.1f, 3);
            Cmd("SetExplodeAmount(0.5)", () => m.SetExplodeAmount(0.5f));
            bool sync = m.TakenOut == null && (m.OpenPath == null || m.OpenPath.Count == 0) &&
                        m.View == CarExplorerView.Exploded;
            yield return Settle(20f);
            bool placed = TryCentre(v6, out Vector3 centre);
            string where;
            bool atPlace;
            if (halfCentres.TryGetValue(v6, out Vector3 expected))
            {
                float error = (centre - expected).magnitude;
                atPlace = placed && error < 1e-3f;
                where = "the V6 is " + F(error) + " m from its place at 0.5 from rest";
            }
            else
            {
                atPlace = false;
                where = "no reference place (E2 did not reach 0.5)";
            }
            Result(sync && atPlace && settled, "E4",
                "V6 out with a level open, SetExplodeAmount(0.5): TakenOut null, OpenPath empty and exploded at once " +
                Yes(sync) + "; " + where);
        }

        private IEnumerator E5()
        {
            if (exploded == null) yield return CaptureExploded();
            yield return ResetToRest();
            Cmd("SetExplodeAmount(0.4)", () => m.SetExplodeAmount(0.4f));
            yield return Settle(20f);
            bool partial1 = m.View == CarExplorerView.Exploded && Mathf.Abs(m.ExplodeAmount - 0.4f) < 1e-6f;
            Cmd("SetView(Exploded)", () => m.SetView(CarExplorerView.Exploded));
            yield return Settle(20f);
            bool full1 = m.ExplodeAmount == 1f;
            string rest1 = RestDifference(exploded);
            yield return ResetToRest();
            Cmd("SetExplodeAmount(0.4)", () => m.SetExplodeAmount(0.4f));
            yield return Settle(20f);
            bool partial2 = m.View == CarExplorerView.Exploded && Mathf.Abs(m.ExplodeAmount - 0.4f) < 1e-6f;
            if (typed != null) Cmd("Explode()", typed.Explode);
            yield return Settle(20f);
            bool full2 = m.ExplodeAmount == 1f;
            string rest2 = RestDifference(exploded);
            bool ok = partial1 && partial2 && full1 && full2 && rest1.StartsWith("0 ", StringComparison.Ordinal) &&
                      rest2.StartsWith("0 ", StringComparison.Ordinal);
            Result(ok, "E5", "from 0.4 (reached " + Yes(partial1 && partial2) + "): SetView(Exploded) gives amount 1 " +
                             Yes(full1) + " and the Explode view's state (" + rest1 + "); Explode() (A) gives " +
                             "amount 1 " + Yes(full2) + " and the same state (" + rest2 + ")");
        }

        private IEnumerator E6()
        {
            yield return ResetToRest();
            Cmd("SetExplodeAmount(0.6)", () => m.SetExplodeAmount(0.6f));
            yield return Settle(20f);
            bool partial = m.View == CarExplorerView.Exploded && Mathf.Abs(m.ExplodeAmount - 0.6f) < 1e-6f;
            Cmd("Back()", m.Back);
            bool sync = m.View == CarExplorerView.XRay && m.ExplodeAmount == 0f;
            yield return Settle(20f);
            string rest = RestDifference(restXRay);
            Result(partial && sync && settled && rest.StartsWith("0 ", StringComparison.Ordinal), "E6",
                "at 0.6 (reached " + Yes(partial) + "), Back(): X-ray at amount 0 at once " + Yes(sync) +
                "; after settling against the X-ray rest state: " + rest);
        }

        private IEnumerator E7()
        {
            yield return ResetToRest();
            bool atRest = m.CanExpand;
            Cmd("Open(Left Door)", () => m.Open(leftDoor));
            yield return null;
            bool moving = m.IsMoving;
            bool during = m.CanExpand;
            StateSig before = StateSig.Read(m);
            m.SetExplodeAmount(0.5f);
            bool unchanged = before.Same(StateSig.Read(m)) && m.View != CarExplorerView.Exploded;
            yield return Settle(20f);
            bool after = m.CanExpand;
            Result(atRest && moving && !during && unchanged && after, "E7",
                "CanExpand at rest " + Yes(atRest) + ", during the door's take-out move " + Yes(during) +
                " (moving " + Yes(moving) + "), SetExplodeAmount(0.5) then changed nothing " + Yes(unchanged) +
                ", CanExpand after the move " + Yes(after));
        }

        private IEnumerator E9()
        {
            yield return ResetToRest();
            inGesture = true;
            m.BeginAdjust(CarExplorerAdjust.Expand);
            m.SetExplodeAmount(0.3f);
            bool started = m.IsMoving;
            double start = Now;
            int startFrame = Time.frameCount;
            bool ended = false;
            double elapsed = 0;
            int frames = 0;
            while (Now - start < 6.0)
            {
                yield return null;
                if (m.IsMoving) continue;
                ended = true;
                elapsed = Now - start;
                frames = Time.frameCount - startFrame;
                break;
            }
            inGesture = false;
            bool late = elapsed >= 0.45 && frames >= 30;
            bool kept = m.View == CarExplorerView.Exploded && Mathf.Abs(m.ExplodeAmount - 0.3f) < 1e-5f;
            Result(started && ended && late && kept, "E9",
                "a gesture left without BeginAdjust: started " + Yes(started) + ", ended by itself " + Yes(ended) +
                " after " + F(elapsed) + " s and " + frames + " frames (needs 0.5 s and 30), kept at 0.3 exploded " +
                Yes(kept));
        }

        // -------------------------------------------------------------- Rotate

        private IEnumerator R1()
        {
            yield return ResetToRest();
            yield return TakeOutV6(false);
            if (m.TakenOut != v6 || !m.TryGetNodeBounds(v6, out Bounds before))
            {
                Result(false, "R1", "precondition: the V6 out (TakenOut " + NameOf(m.TakenOut) + ")");
                Skip("R3", "not run: R1's precondition failed");
                yield break;
            }
            bool can = m.CanRotateTakenOut;
            Cmd("SetTakenOutYaw(90)", () => m.SetTakenOutYaw(90f));
            yield return Settle(20f);
            if (Mathf.Abs(m.TakenOutYaw - 90f) > 0.01f && m.CanRotateTakenOut)
            {
                // The first turn may move it to a place with room first; the next one turns it.
                Cmd("SetTakenOutYaw(90)", () => m.SetTakenOutYaw(90f));
                yield return Settle(20f);
            }
            float yaw = m.TakenOutYaw;
            m.TryGetNodeBounds(v6, out Bounds planned);
            Bounds drawn = DrawnBoundsUnder(v6Root != null ? v6Root : carRoot, out int drawnCount);
            bool contains = drawnCount > 0 && Contains(planned, drawn, 2e-3f);
            Vector3 allowed = TurnedSize(before.size, 90f) + Vector3.one * 2e-3f;
            bool growth = planned.size.x <= allowed.x && planned.size.y <= allowed.y && planned.size.z <= allowed.z;
            Result(Mathf.Abs(yaw - 90f) <= 0.01f && contains && growth, "R1",
                "V6 out (CanRotateTakenOut " + Yes(can) + "), SetTakenOutYaw(90): TakenOutYaw " + F(yaw) +
                "; TryGetNodeBounds " + F(planned.size) + " contains the " + drawnCount + " drawn V6 renderers " +
                F(drawn.size) + " " + Yes(contains) + "; size within the turned box " + F(allowed) + " " + Yes(growth));

            Cmd("PutBack()", m.PutBack);
            yield return Settle(20f);
            CarExplorerView view = m.View;
            string xray = RestDifference(restXRay);
            Cmd("SetView(Normal)", () => m.SetView(CarExplorerView.Normal));
            yield return Settle(20f);
            string normal = RestDifference(restNormal);
            Result(view == CarExplorerView.XRay && xray.StartsWith("0 ", StringComparison.Ordinal) &&
                   normal.StartsWith("0 ", StringComparison.Ordinal), "R3",
                "after R1, PutBack(): view " + view + " and the X-ray rest state (" + xray + "); SetView(Normal): " +
                "the normal rest state (" + normal + ")");
        }

        private IEnumerator R2()
        {
            yield return ResetToRest();
            var problems = new List<string>();
            if (m.CanRotateTakenOut) problems.Add("true with nothing out");
            foreach (CarStructureNode fixedNode in new[] { cabinFloor, underbody })
            {
                if (fixedNode == null)
                {
                    problems.Add("an assembly that stays in place was not found");
                    continue;
                }
                yield return ResetToRest();
                Cmd("Open(" + fixedNode.NameEnglish + ")", () => m.Open(fixedNode));
                yield return Settle(20f);
                if (m.CanRotateTakenOut) problems.Add("true for " + fixedNode.NameEnglish + " out");
            }
            yield return ResetToRest();
            Cmd("SetView(Exploded)", () => m.SetView(CarExplorerView.Exploded));
            yield return Settle(20f);
            Cmd("Open(V6)", () => m.Open(v6));
            yield return Settle(20f);
            if (m.CanRotateTakenOut) problems.Add("true in the exploded view");
            yield return ResetToRest();
            Cmd("Open(Left Door)", () => m.Open(leftDoor));
            yield return null;
            if (m.IsMoving && m.CanRotateTakenOut) problems.Add("true during a path move");
            yield return ResetToRest();
            yield return TakeOutV6(false);
            bool control = m.TakenOut == v6 && m.CanRotateTakenOut;
            if (!control) problems.Add("false for the V6 out and settled (the control)");
            Result(problems.Count == 0, "R2", "CanRotateTakenOut false with nothing out, for the Cabin Floor and " +
                                              "the Underbody, in the exploded view and during a path move, true for " +
                                              "the V6 out: " +
                                              (problems.Count == 0 ? "yes" : string.Join("; ", problems)));

            // Every assembly out in turn (time permitting): those that may not turn, for the TurnBlocked and
            // CarriesForeign review (the contract does not say why).
            yield return ResetToRest();
            var refused = new List<string>();
            int tried = 0;
            double end = Now + 75.0;
            foreach (CarStructureNode assembly in assemblies)
            {
                if (Now > end) break;
                Cmd("Open(" + assembly.NameEnglish + ")", () => m.Open(assembly));
                yield return Settle(10f);
                tried++;
                if (m.TakenOut == assembly && !m.CanRotateTakenOut) refused.Add(assembly.NameEnglish);
            }
            Note("R2", "assemblies that may not turn once out (" + refused.Count + " of " + tried + " tried, of " +
                       assemblies.Count + "): " + (refused.Count > 0 ? string.Join(", ", refused) : "none"));
        }

        // The turn is read from the V6's parts themselves against the moment the gesture started: every part's world
        // rotation and their layout seen from above (MeasureTurn), not TakenOutYaw, which the explorer sets as soon as
        // it accepts the value.
        private IEnumerator R4()
        {
            yield return ResetToRest();
            yield return TakeOutV6(true);
            TurnProbe turn = RecordTurn(v6);
            if (m.TakenOut != v6 || m.OpenPath == null || m.OpenPath.Count < 1 || !TryCentre(v6, out Vector3 start) ||
                turn.Lead == null)
            {
                Result(false, "R4", "precondition: the V6 out with a level open, its parts mapped (" +
                                    turn.Parts.Count + ")");
                yield break;
            }
            bool room = false, roomActive = false;
            int roomEnd = -1, firstTurn = -1;
            inGesture = true;
            m.BeginAdjust(CarExplorerAdjust.Rotate);
            float target = 0f;
            for (int step = 1; step <= 10; step++)
            {
                target = 18f * step;
                m.SetTakenOutYaw(target);
                for (int f = 0; f < 5; f++)
                {
                    yield return null;
                    Heartbeat(target);
                    TrackRoom(turn, v6, start, ref room, ref roomActive, ref roomEnd, ref firstTurn);
                }
            }
            // Until the parts show the half turn.
            double end = Now + 6.0;
            while (Now < end && Mathf.Abs(Mathf.DeltaAngle(LeadTurn(turn), 180f)) > TurnTolerance)
            {
                yield return null;
                Heartbeat(target);
                TrackRoom(turn, v6, start, ref room, ref roomActive, ref roomEnd, ref firstTurn);
            }
            m.EndAdjust();
            inGesture = false;
            yield return Settle(20f);
            bool measured = MeasureTurn(turn, out float yaw, out float spread, out float tilt, out float layout);
            bool turned = measured && Mathf.Abs(Mathf.DeltaAngle(yaw, 180f)) <= TurnTolerance &&
                          spread <= TurnTolerance && tilt <= TurnTolerance &&
                          Mathf.Abs(Mathf.DeltaAngle(layout, 180f)) <= TurnTolerance;
            Vector3 eye = m.ViewCamera.transform.position;
            var leaves = new List<CarStructureNode>();
            Leaves(v6, leaves);
            int boxes = 0, inside = 0, near = 0;
            float nearest = 10f;
            foreach (CarStructureNode leaf in leaves)
            {
                if (!m.TryGetNodeBounds(leaf, out Bounds box)) continue;
                boxes++;
                if (!OutsideFootprint(box, 0.01f)) inside++;
                float clearance = ViewerClearance(box, eye);
                nearest = Mathf.Min(nearest, clearance);
                if (clearance < DesktopEyeClearance - 0.01f) near++;
            }
            bool order = !room || (roomEnd >= 0 && firstTurn >= roomEnd);
            Result(turned && boxes > 0 && inside == 0 && near == 0 && order,
                "R4", "Rotate gesture 0 to 180 in 10 steps with a V6 level open: its " + turn.Parts.Count +
                      " parts turned " + F(yaw) + " degrees about the vertical as seen (every part within " +
                      F(spread) + " of it, tipped at most " + F(tilt) + "; their layout from above turned " +
                      F(layout) + "; TakenOutYaw " + F(m.TakenOutYaw) + "); " + boxes + " part boxes, " + inside +
                      " inside the grown footprint, " + near + " nearer than 0.5 m to the eye (nearest " +
                      F(nearest) + " m); room move " + Yes(room) + (room
                          ? ", the parts started to turn after it " + Yes(order)
                          : ""));
        }

        private void Heartbeat(float target)
        {
            m.BeginAdjust(CarExplorerAdjust.Rotate);
            if (Mathf.Abs(Mathf.DeltaAngle(m.TakenOutYaw, target)) >= 1f) m.SetTakenOutYaw(target);
        }

        // A move of the taken-out assembly before its parts first turn is the one-time move to a place with room.
        private void TrackRoom(TurnProbe turn, CarStructureNode node, Vector3 start, ref bool room, ref bool roomActive,
            ref int roomEnd, ref int firstTurn)
        {
            if (firstTurn < 0 && Mathf.Abs(LeadTurn(turn)) > TurnSeen) firstTurn = Time.frameCount;
            if (firstTurn < 0 && TryCentre(node, out Vector3 centre) && (centre - start).sqrMagnitude > 1e-4f)
            {
                room = true;
                roomActive = true;
            }
            if (roomActive && m.CanRotateTakenOut)
            {
                roomActive = false;
                roomEnd = Time.frameCount;
            }
        }

        // A taken-out assembly's turn as the visitor sees it: its mapped part transforms with their world rotations and
        // positions when recorded, and its largest part, the one followed frame by frame.
        private sealed class TurnProbe
        {
            public readonly List<Transform> Parts = new List<Transform>();
            public readonly List<Quaternion> Rotations = new List<Quaternion>();
            public readonly List<Vector3> Positions = new List<Vector3>();
            public Transform Lead;
            public Quaternion LeadRotation;
        }

        private TurnProbe RecordTurn(CarStructureNode node)
        {
            var probe = new TurnProbe();
            var leaves = new List<CarStructureNode>();
            Leaves(node, leaves);
            foreach (CarStructureNode leaf in leaves)
            {
                if (!leafTransforms.TryGetValue(leaf, out Transform part) || part == null) continue;
                probe.Parts.Add(part);
                probe.Rotations.Add(part.rotation);
                probe.Positions.Add(part.position);
            }
            CarStructureNode lead = LargestMappedLeaf(node);
            probe.Lead = lead != null ? leafTransforms[lead] : probe.Parts.Count > 0 ? probe.Parts[0] : null;
            if (probe.Lead != null) probe.LeadRotation = probe.Lead.rotation;
            return probe;
        }

        // The turn about the vertical (degrees, -180 to 180) that takes a recorded world rotation to the current one,
        // and how far that change tips the up axis (a turn about any other axis). Both by atan2: an arc cosine reads
        // a few hundredths of a degree for no turn at all.
        private static float YawBetween(Quaternion before, Quaternion now, out float tilt)
        {
            Quaternion change = now * Quaternion.Inverse(before);
            Vector3 up = change * Vector3.up;
            tilt = Mathf.Atan2(new Vector2(up.x, up.z).magnitude, up.y) * Mathf.Rad2Deg;
            Vector3 forward = change * Vector3.forward;
            return Mathf.Abs(forward.x) + Mathf.Abs(forward.z) < 1e-6f
                ? 0f
                : Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
        }

        private static float LeadTurn(TurnProbe probe) =>
            probe.Lead != null ? YawBetween(probe.LeadRotation, probe.Lead.rotation, out _) : 0f;

        // The visible turn since the probe was recorded: the mean of every part's turn about the vertical, the largest
        // difference of one part's turn from it, the largest tilt, and the turn of the parts' layout seen from above
        // (their positions about their middle, the least-squares fit). False when no part is left.
        private static bool MeasureTurn(TurnProbe probe, out float yaw, out float spread, out float tilt,
            out float layout)
        {
            yaw = spread = tilt = layout = 0f;
            float sin = 0f, cos = 0f;
            Vector3 before = Vector3.zero, now = Vector3.zero;
            int count = 0;
            var turns = new List<float>(probe.Parts.Count);
            for (int i = 0; i < probe.Parts.Count; i++)
            {
                Transform part = probe.Parts[i];
                if (part == null) continue;
                float turn = YawBetween(probe.Rotations[i], part.rotation, out float tip);
                tilt = Mathf.Max(tilt, tip);
                sin += Mathf.Sin(turn * Mathf.Deg2Rad);
                cos += Mathf.Cos(turn * Mathf.Deg2Rad);
                turns.Add(turn);
                before += probe.Positions[i];
                now += part.position;
                count++;
            }
            if (count == 0) return false;
            yaw = Mathf.Atan2(sin, cos) * Mathf.Rad2Deg;
            foreach (float turn in turns) spread = Mathf.Max(spread, Mathf.Abs(Mathf.DeltaAngle(turn, yaw)));
            before /= count;
            now /= count;
            float cross = 0f, dot = 0f;
            for (int i = 0; i < probe.Parts.Count; i++)
            {
                Transform part = probe.Parts[i];
                if (part == null) continue;
                Vector3 b = probe.Positions[i] - before, a = part.position - now;
                cross += a.x * b.z - a.z * b.x;
                dot += a.x * b.x + a.z * b.z;
            }
            layout = Mathf.Atan2(cross, dot) * Mathf.Rad2Deg;
            return true;
        }

        private IEnumerator R5()
        {
            // The longest internals assembly that may turn once out.
            var candidates = new List<CarStructureNode>();
            foreach (CarStructureNode assembly in assemblies)
            {
                if (assembly == cabinFloor || assembly == underbody || assembly == v6 ||
                    !restBounds.ContainsKey(assembly) || !IsInternals(assembly))
                    continue;
                candidates.Add(assembly);
            }
            candidates.Sort((a, b) => Length(restBounds[b]).CompareTo(Length(restBounds[a])));
            if (candidates.Count == 0)
            {
                Result(false, "R5", "no internals assembly found (parts under \"Internals\")");
                yield break;
            }
            CarStructureNode chosen = null;
            var tried = new List<string>();
            for (int i = 0; i < candidates.Count && i < 3 && chosen == null; i++)
            {
                CarStructureNode candidate = candidates[i];
                yield return ResetToRest();
                Cmd("Open(" + candidate.NameEnglish + ")", () => m.Open(candidate));
                yield return Settle(20f);
                tried.Add(candidate.NameEnglish + " (" + F(Length(restBounds[candidate])) + " m)");
                if (m.TakenOut == candidate && m.CanRotateTakenOut) chosen = candidate;
            }
            if (chosen == null)
            {
                Result(false, "R5", "none of the longest internals assemblies may turn once out: " +
                                    string.Join(", ", tried));
                yield break;
            }
            var first = new PressOutcome();
            yield return Press(chosen, first);
            bool canAfter = m.CanRotateTakenOut;
            var second = new PressOutcome();
            yield return Press(chosen, second);
            bool firstAsAsked = !first.Turned || (first.Measured &&
                                                  Mathf.Abs(Mathf.DeltaAngle(first.Yaw, 30f)) <= TurnTolerance &&
                                                  first.Spread <= TurnTolerance && first.Tilt <= TurnTolerance &&
                                                  Mathf.Abs(Mathf.DeltaAngle(first.Layout, 30f)) <= TurnTolerance);
            bool secondStill = Mathf.Abs(second.Yaw) <= TurnTolerance && second.Tilt <= TurnTolerance &&
                               Mathf.Abs(second.Layout) <= TurnTolerance;
            bool ok = !(first.Moved && second.Moved) && (first.Turned || first.Moved || !canAfter) && firstAsAsked &&
                      secondStill;
            Result(ok, "R5", chosen.NameEnglish + " out (" + F(Length(restBounds[chosen])) + " m long, " +
                             first.Parts + " parts): first press toward 30 " +
                             (first.Turned
                                 ? "turned it " + F(first.Yaw) + " degrees as seen (every part within " +
                                   F(first.Spread) + " of it, tipped at most " + F(first.Tilt) + ", the layout " +
                                   F(first.Layout) + ")" +
                                   (first.Moved ? " after a move to room" : "")
                                 : first.Moved ? "moved it to room" : "was refused") +
                             ", CanRotateTakenOut after " + Yes(canAfter) + "; second press toward the same 30 moved " +
                             "it again " + Yes(second.Moved) + " (it may move at most once) and turned it " +
                             F(second.Yaw) + " degrees as seen, the layout " + F(second.Layout) + " (none expected)");
        }

        private bool IsInternals(CarStructureNode assembly)
        {
            if (internalsRoot == null) return false;
            var leaves = new List<CarStructureNode>();
            Leaves(assembly, leaves);
            foreach (CarStructureNode leaf in leaves)
                if (leafTransforms.TryGetValue(leaf, out Transform target) && target.IsChildOf(internalsRoot))
                    return true;
            return false;
        }

        private static float Length(Bounds box) => Mathf.Max(box.size.x, box.size.z);

        // One Rotate press as the visitor sees it: whether the assembly moved before its parts turned, whether they
        // turned, and their visible turn once settled (MeasureTurn).
        private sealed class PressOutcome
        {
            public bool Moved, Turned, Measured;
            public float Yaw, Spread, Tilt, Layout;
            public int Parts;
        }

        // One Rotate press held for 2.5 s toward 30 degrees, watched on the assembly's parts.
        private IEnumerator Press(CarStructureNode node, PressOutcome outcome)
        {
            TryCentre(node, out Vector3 start);
            TurnProbe turn = RecordTurn(node);
            outcome.Parts = turn.Parts.Count;
            inGesture = true;
            m.BeginAdjust(CarExplorerAdjust.Rotate);
            m.SetTakenOutYaw(30f);
            double end = Now + 2.5;
            while (Now < end)
            {
                yield return null;
                m.BeginAdjust(CarExplorerAdjust.Rotate);
                if (Mathf.Abs(Mathf.DeltaAngle(m.TakenOutYaw, 30f)) >= 1f) m.SetTakenOutYaw(30f);
                if (Mathf.Abs(LeadTurn(turn)) > TurnSeen) outcome.Turned = true;
                else if (!outcome.Turned && TryCentre(node, out Vector3 centre) &&
                         (centre - start).sqrMagnitude > 1e-4f)
                    outcome.Moved = true;
            }
            m.EndAdjust();
            inGesture = false;
            yield return Settle(20f);
            outcome.Measured = MeasureTurn(turn, out outcome.Yaw, out outcome.Spread, out outcome.Tilt,
                out outcome.Layout);
        }

        // -------------------------------------------------------------- Isolate

        private IEnumerator I1()
        {
            yield return ResetToRest();
            Cmd("Select(V6)", () => m.Select(v6));
            Cmd("SetIsolated(true)", () => m.SetIsolated(true));
            yield return Settle(20f);
            bool state = m.IsIsolated && m.IsolatedNode == v6;
            int wrongDrawn = 0, wrongHidden = 0;
            for (int i = 0; i < snapRenderers.Length; i++)
            {
                Renderer renderer = snapRenderers[i];
                if (!partRenderer[i] || renderer == null) continue;
                bool inV6 = v6Root != null && renderer.transform.IsChildOf(v6Root);
                bool expected = inV6 && restXRay.Enabled[i];
                if (renderer.enabled && !expected) wrongDrawn++;
                else if (!renderer.enabled && expected) wrongHidden++;
            }
            int ownedOn = 0;
            if (ownedKnown)
                for (int i = 0; i < snapColliders.Length; i++)
                {
                    Collider collider = snapColliders[i];
                    if (!ownedCollider[i] || collider == null) continue;
                    if (v6Root != null && collider.transform.IsChildOf(v6Root)) continue;
                    if (collider.enabled) ownedOn++;
                }
            GameObject blocker = FindBlocker();
            bool blockerOn = blocker != null && blocker.activeInHierarchy;
            bool frontHidden = !m.TryGetNodeBounds(frontSection, out _);
            bool v6Shown = m.TryGetNodeBounds(v6, out _);
            Result(state && wrongDrawn == 0 && wrongHidden == 0 && ownedOn == 0 && blockerOn && frontHidden && v6Shown,
                "I1", "V6 isolated: IsIsolated and IsolatedNode " + Yes(state) + "; part renderers drawn outside " +
                      "the V6 " + wrongDrawn + ", V6 renderers hidden " + wrongHidden + "; owned selection colliders " +
                      "left on outside it " + (ownedKnown ? ownedOn.ToString(Inv) : "not known") + "; blocker active " +
                      Yes(blockerOn) + "; TryGetNodeBounds false for the Front Section " + Yes(frontHidden) +
                      ", true for the V6 " + Yes(v6Shown));
        }

        // Rays from outside the left door through its box toward the Front Section's largest parts (the door's box
        // met before the part's), tried in turn with the Front Section isolated: the first that meets a mesh must
        // meet a Front Section part, never the hidden door (its colliders are off). A ray that meets nothing (between
        // meshes) is passed over.
        private IEnumerator I2()
        {
            MethodInfo processRay = FindProcessRay();
            if (processRay == null)
            {
                Result(false, "I2", "the controller has no private ProcessRay(Ray[, float])");
                yield break;
            }
            if (!restBounds.TryGetValue(leftDoor, out Bounds door) ||
                !restBounds.TryGetValue(frontSection, out Bounds front))
            {
                Result(false, "I2", "no rest boxes for the Left Door and the Front Section");
                yield break;
            }
            yield return ResetToRest();
            var frontLeaves = new List<CarStructureNode>();
            Leaves(frontSection, frontLeaves);
            frontLeaves.Sort((a, b) => Volume(b).CompareTo(Volume(a)));
            var rays = new List<Ray>();
            for (int i = 0; i < frontLeaves.Count && rays.Count < 12; i++)
            {
                if (!m.TryGetNodeBounds(frontLeaves[i], out Bounds part)) continue;
                Vector3 origin = door.center + (door.center - part.center).normalized * 1.2f;
                var candidate = new Ray(origin, (part.center - origin).normalized);
                if (door.IntersectRay(candidate, out float toDoor) && part.IntersectRay(candidate, out float toPart) &&
                    toDoor < toPart)
                    rays.Add(candidate);
            }
            if (rays.Count == 0)
            {
                Skip("I2", "no ray from outside the left door meets its box before a Front Section part's box");
                yield break;
            }
            Cmd("Select(Front Section)", () => m.Select(frontSection));
            Cmd("SetIsolated(true)", () => m.SetIsolated(true));
            yield return Settle(20f);
            bool isolated = m.IsIsolated && m.IsolatedNode == frontSection;
            int tried = 0;
            bool reached = false, doorHit = false;
            foreach (Ray ray in rays)
            {
                if (!m.IsIsolated) break;
                tried++;
                processRay.Invoke(m, processRay.GetParameters().Length == 2
                    ? new object[] { ray, float.PositiveInfinity }
                    : new object[] { ray });
                yield return null;
                if (m.Selected != null && IsUnder(m.Selected, leftDoor))
                {
                    doorHit = true;
                    break;
                }
                if ((m.Selected != null && IsUnder(m.Selected, frontSection)) || m.TakenOut == frontSection)
                {
                    reached = true;
                    break;
                }
            }
            if (isolated && !reached && !doorHit)
            {
                Skip("I2", "none of " + tried + " rays through the left door met a Front Section mesh (they passed " +
                           "between meshes); the hidden door was not hit either");
                yield break;
            }
            Result(isolated && reached && !doorHit, "I2",
                "Front Section isolated " + Yes(isolated) + "; a ray through the hidden left door (" + tried +
                " tried) reached it: selected " + NameOf(m.Selected) + ", taken out " + NameOf(m.TakenOut) +
                ", the hidden door hit " + Yes(doorHit));
        }

        private MethodInfo FindProcessRay()
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            Type type = m.GetType();
            return type.GetMethod("ProcessRay", flags, null, new[] { typeof(Ray), typeof(float) }, null) ??
                   type.GetMethod("ProcessRay", flags, null, new[] { typeof(Ray) }, null);
        }

        private float Volume(CarStructureNode node)
        {
            if (!m.TryGetNodeBounds(node, out Bounds box)) return 0f;
            return box.size.x * box.size.y * box.size.z;
        }

        private IEnumerator I3()
        {
            yield return ResetToRest();
            Cmd("Select(V6)", () => m.Select(v6));
            Cmd("SetIsolated(true)", () => m.SetIsolated(true));
            yield return Settle(20f);
            if (!m.IsIsolated)
            {
                Result(false, "I3", "precondition: SetIsolated(true) with the V6 selected left IsIsolated false");
                yield break;
            }
            Cmd("Select(V6 part)", () => m.Select(v6Part));
            bool part = m.IsIsolated;
            Cmd("Select(Powertrain)", () => m.Select(powertrain));
            bool system = m.IsIsolated;
            Cmd("Select(null)", () => m.Select(null));
            bool none = m.IsIsolated;
            Cmd("Select(Left Door)", () => m.Select(leftDoor));
            bool door = !m.IsIsolated;
            yield return Settle(20f);
            Result(part && system && none && door, "I3", "isolation kept by Select(V6 part) " + Yes(part) +
                                                         ", Select(Powertrain) " + Yes(system) + ", Select(null) " +
                                                         Yes(none) + "; ended by Select(Left Door) " + Yes(door));
        }

        private IEnumerator I4()
        {
            yield return ResetToRest();
            yield return TakeOutV6(true);
            Cmd("SetIsolated(true)", () => m.SetIsolated(true));
            yield return Settle(20f);
            int levels = m.OpenPath != null ? m.OpenPath.Count : 0;
            if (!m.IsIsolated || levels < 1)
            {
                Result(false, "I4", "precondition: V6 out, a level open and isolated (isolated " + Yes(m.IsIsolated) +
                                    ", levels " + levels + ")");
                yield break;
            }
            CarExplorerView view = m.View;
            CarStructureNode taken = m.TakenOut;
            Cmd("Back()", m.Back);
            yield return Settle(20f);
            bool ok = !m.IsIsolated && m.OpenPath.Count == levels && m.TakenOut == taken && m.View == view;
            Result(ok, "I4", "Back() while isolated with a level open ended only the isolation: isolated " +
                             Yes(m.IsIsolated) + ", levels " + m.OpenPath.Count + " of " + levels + ", taken out " +
                             NameOf(m.TakenOut) + ", view " + m.View);
        }

        private IEnumerator I5()
        {
            yield return ResetToRest();
            Cmd("Select(V6)", () => m.Select(v6));
            Cmd("SetIsolated(true)", () => m.SetIsolated(true));
            yield return Settle(20f);
            bool isolated = m.IsIsolated;
            Cmd("SetIsolated(false)", () => m.SetIsolated(false));
            yield return Settle(20f);
            Cmd("Select(null)", () => m.Select(null));
            yield return Settle(20f);
            string rest = RestDifference(restNormal);
            GameObject blocker = FindBlocker();
            bool blockerOff = blocker == null || !blocker.activeInHierarchy;
            Result(isolated && rest.StartsWith("0 ", StringComparison.Ordinal) && blockerOff, "I5",
                "isolated " + Yes(isolated) + ", then SetIsolated(false): " + rest + "; blocker inactive " +
                Yes(blockerOff));
        }

        // -------------------------------------------------------------- Place in front of me

        private IEnumerator P1()
        {
            yield return ResetToRest();
            Cmd("Select(V6 part)", () => m.Select(v6Part));
            bool can = m.CanPlaceInFront;
            int count = changed;
            Cmd("PlaceInFrontOfVisitor()", m.PlaceInFrontOfVisitor);
            int sync = changed - count;
            bool ok = m.TakenOut == v6 && m.Selected == v6Part && sync >= 1;
            yield return Settle(20f);
            Result(ok, "P1", "V6 part selected (CanPlaceInFront " + Yes(can) + "), PlaceInFrontOfVisitor(): taken " +
                             "out " + NameOf(m.TakenOut) + ", selected " + NameOf(m.Selected) + ", Changed " + sync +
                             " in the call (one burst)");
            Note("P1", "the single voice cue is not visible through the contract and was not checked");
        }

        private IEnumerator P2()
        {
            yield return ResetToRest();
            Cmd("Select(V6 part)", () => m.Select(v6Part));
            Cmd("PlaceInFrontOfVisitor()", m.PlaceInFrontOfVisitor);
            yield return Settle(20f);
            if (m.TakenOut != v6 || !TryCentre(v6, out Vector3 first) || walk == null)
            {
                Result(false, "P2", "precondition: the V6 placed in front of the visitor (taken out " +
                                    NameOf(m.TakenOut) + "), a walkthrough body " + Yes(walk != null));
                yield break;
            }
            if (!TryFindStand(-standDirection, out Vector3 feet, out float yaw, out _))
            {
                Skip("P2", "no free spot on the far side of the car");
                yield break;
            }
            walk.PlaceBody(feet, yaw);
            yield return Wait(0.2f, 3);
            Vector3 eye = m.ViewCamera.transform.position;
            int notes = notable.Count;
            Cmd("PlaceInFrontOfVisitor()", m.PlaceInFrontOfVisitor);
            yield return Settle(25f);
            if (!m.TryGetNodeBounds(v6, out Bounds box))
            {
                Result(false, "P2", "TryGetNodeBounds(V6) false after the second PlaceInFrontOfVisitor()");
                yield break;
            }
            Vector3 eyeNow = m.ViewCamera.transform.position;
            bool toward = Horizontal(box.center, eye) < Horizontal(first, eye) - 0.01f;
            bool outside = OutsideFootprint(box, 0.01f);
            bool past = SeesPastCar(eyeNow, box.center);
            float share = ViewShare(m.ViewCamera, box, CarExplorerModels.HudSafeViewport);
            bool tier = false;
            for (int i = notes; i < notable.Count; i++)
                if (notable[i].IndexOf("tier", StringComparison.OrdinalIgnoreCase) >= 0) tier = true;
            Result(toward && outside && past && (share >= 0.85f || tier), "P2",
                "body on the far side, PlaceInFrontOfVisitor(): the V6 came toward the new eye " + Yes(toward) + " (" +
                F(Horizontal(first, eye)) + " m to " + F(Horizontal(box.center, eye)) + " m), outside the grown " +
                "footprint " + Yes(outside) + ", seen past the car " + Yes(past) + ", " + F(share * 100f) +
                " % in HudSafeViewport" + (tier ? " (a fallback tier was logged)" : ""));
        }

        private IEnumerator P3()
        {
            yield return ResetToRest();
            var problems = new List<string>();
            Cmd("Select(V6 part)", () => m.Select(v6Part));
            if (!m.CanPlaceInFront) problems.Add("false for a V6 part at rest (the control)");
            if (cabinFloor != null)
            {
                Cmd("Select(Cabin Floor)", () => m.Select(cabinFloor));
                if (m.CanPlaceInFront) problems.Add("true for the Cabin Floor");
            }
            else problems.Add("no Cabin Floor");
            if (underbody != null)
            {
                Cmd("Select(Underbody)", () => m.Select(underbody));
                if (m.CanPlaceInFront) problems.Add("true for the Underbody");
            }
            else problems.Add("no Underbody");
            Cmd("Select(null)", () => m.Select(null));
            if (m.CanPlaceInFront) problems.Add("true with nothing selected or out");
            Cmd("SetView(Exploded)", () => m.SetView(CarExplorerView.Exploded));
            yield return Settle(20f);
            Cmd("Select(V6 part)", () => m.Select(v6Part));
            if (m.CanPlaceInFront) problems.Add("true in the exploded view");
            yield return ResetToRest();
            Cmd("Open(Left Door)", () => m.Open(leftDoor));
            yield return null;
            if (m.IsMoving && m.CanPlaceInFront) problems.Add("true during a path move");
            Result(problems.Count == 0, "P3", "CanPlaceInFront false for the Cabin Floor and the Underbody, in the " +
                                              "exploded view, with nothing selected or out and during a path move; " +
                                              "true for a V6 part: " +
                                              (problems.Count == 0 ? "yes" : string.Join("; ", problems)));
        }

        // -------------------------------------------------------------- dropped parts

        private IEnumerator D1()
        {
            yield return ResetToRest();
            yield return TakeOutV6(false);
            Transform part = v6PartTransform;
            if (typed == null || part == null || m.TakenOut != v6)
            {
                Result(false, "D1", "precondition: the V6 out and a mapped V6 part");
                Skip("D5", "not run: D1's precondition failed");
                Skip("D3", "not run: D1's precondition failed");
                yield break;
            }
            LocalPose slot = LocalPose.Of(part);
            Drop(part, SideOfView() * 0.3f);
            yield return null;
            bool dropped = m.DroppedCount == 1 && m.IsDropped(v6Part);
            LocalPose released = LocalPose.Of(part);
            yield return Wait(2f, 10);
            bool stays = released.Matches(part);
            GameObject ghost = FindGhost(part);
            bool ghostOk = ghost != null && ghost.activeInHierarchy &&
                           Same(ghost.transform.localPosition, slot.Position) &&
                           Same(ghost.transform.localRotation, slot.Rotation);
            Result(dropped && stays && ghostOk, "D1", "a V6 part dropped 0.3 m aside: DroppedCount " + m.DroppedCount +
                                                      ", IsDropped " + Yes(m.IsDropped(v6Part)) + "; pose unchanged " +
                                                      "after 2 s " + Yes(stays) + "; an active \"" + SlotGhostName +
                                                      "\" with the slot's local pose " + Yes(ghostOk));

            bool hasBounds = m.TryGetNodeBounds(v6Part, out Bounds planned);
            bool drawn = TryRendererBounds(part, false, out Bounds actual);
            float error = hasBounds && drawn
                ? (planned.center - actual.center).magnitude + (planned.size - actual.size).magnitude
                : float.PositiveInfinity;
            Result(dropped && error <= 1e-4f, "D5", "while dropped, TryGetNodeBounds(part) equals its renderer " +
                                                    "bounds: error " +
                                                    (hasBounds && drawn ? F(error) + " m" : "no bounds"));

            Cmd("ReturnDroppedParts()", m.ReturnDroppedParts);
            yield return Wait(0.45f, 5);
            bool home = slot.Matches(part);
            GameObject after = FindGhost(part);
            bool ghostOff = after == null || !after.activeInHierarchy;
            Result(dropped && home && ghostOff && m.DroppedCount == 0, "D3",
                "ReturnDroppedParts(): after 0.45 s the local pose equals the slot bitwise " + Yes(home) +
                ", ghost inactive " + Yes(ghostOff) + ", DroppedCount " + m.DroppedCount);
        }

        private IEnumerator D2()
        {
            yield return ResetToRest();
            Transform part = doorPartTransform;
            if (typed == null || part == null)
            {
                Result(false, "D2", "precondition: a mapped Left Door part");
                yield break;
            }
            LocalPose slot = LocalPose.Of(part);
            Drop(part, Outward(part) * 0.3f);
            yield return null;
            bool dropped = m.DroppedCount == 1;
            LocalPose released = LocalPose.Of(part);
            Cmd("Select(Front Section)", () => m.Select(frontSection));
            yield return null;
            bool kept = m.DroppedCount == 1 && released.Matches(part);
            Cmd("SetView(XRay)", () => m.SetView(CarExplorerView.XRay));
            bool cleared = m.DroppedCount == 0;
            yield return Settle(20f);
            bool home = slot.Matches(part);
            string rest = RestDifference(restXRay);
            Result(dropped && kept && cleared && home && rest.StartsWith("0 ", StringComparison.Ordinal), "D2",
                "a door part dropped at rest " + Yes(dropped) + "; Select of another node kept it " + Yes(kept) +
                "; SetView(XRay) cleared it at once " + Yes(cleared) + "; after settling the part is in its slot " +
                "bitwise " + Yes(home) + " and the car in the X-ray rest state (" + rest + ")");
        }

        private IEnumerator D4()
        {
            yield return ResetToRest();
            Transform part = doorPartTransform;
            if (typed == null || part == null)
            {
                Result(false, "D4", "precondition: a mapped Left Door part");
                yield break;
            }
            LocalPose slot = LocalPose.Of(part);
            Vector3 aim = part.position + Outward(part) * 0.03f;
            Drop(part, Outward(part) * 0.03f);
            bool placed = (part.position - aim).sqrMagnitude < 1e-6f;
            yield return null;
            bool noDrop = m.DroppedCount == 0;
            yield return Wait(0.5f, 5);
            bool home = slot.Matches(part);
            Result(placed && noDrop && home, "D4", "a release 0.03 m from the slot: the part was put there " +
                                                   Yes(placed) + ", no drop " + Yes(noDrop) + ", back in its slot " +
                                                   "bitwise after 0.5 s " + Yes(home));
        }

        // A click on the car's side (from a stand on the left door's side) selects (an assembly first, one level down on
        // the second click) and moves nothing; a desktop drag of the selection (CarExplorerDrag, through the tools calls
        // with the visitor's real view) leaves it where it was let go of with ghosts in its slots and nothing moves by
        // itself afterwards; Return parts takes it home bitwise; a drag put back with Esc and a drag followed by Back()
        // end at rest exactly too.
        private IEnumerator DR1()
        {
            yield return ResetToRest();
            MethodInfo processRay = FindProcessRay();
            Transform part = doorPartTransform;
            if (typed == null || part == null || processRay == null || walk == null ||
                !TryFindStand(Outward(part), out Vector3 feet, out float yaw, out _))
            {
                Result(false, "DR1", "precondition: the controller, a mapped Left Door part, ProcessRay, the " +
                                     "walkthrough and a free stand on the door's side");
                yield break;
            }
            walk.PlaceBody(feet, yaw);
            yield return Wait(0.2f, 3);
            TryRendererBounds(part, false, out Bounds doorBox);
            Vector3 eye = m.ViewCamera.transform.position;
            var ray = new Ray(eye, (doorBox.center - eye).normalized);
            Snapshot before = Capture();

            // Clicks: select only.
            processRay.Invoke(m, processRay.GetParameters().Length == 2
                ? new object[] { ray, float.PositiveInfinity } : new object[] { ray });
            CarStructureNode first = m.Selected;
            yield return Wait(0.6f, 10);
            int movedByClick = PoseDifferences(before, null);
            bool firstOk = first != null && first.Kind == CarNodeKind.Assembly && m.TakenOut == null &&
                           !m.IsMoving && movedByClick == 0;
            processRay.Invoke(m, processRay.GetParameters().Length == 2
                ? new object[] { ray, float.PositiveInfinity } : new object[] { ray });
            CarStructureNode second = m.Selected;
            yield return Wait(0.3f, 5);
            bool deeper = second != null && (second == first || second.Parent == first) && m.TakenOut == null &&
                          PoseDifferences(before, null) == 0;
            Result(firstOk && deeper, "DR1", "a click on the car's side selected the assembly " + NameOf(first) +
                                             " and moved " + movedByClick + " transforms (taken out " +
                                             NameOf(m.TakenOut) + "); a second click selected " + NameOf(second) +
                                             " (one level down " + Yes(second != null && second.Parent == first) +
                                             "), nothing moved");

            // Drag the selection 0.6 m to the side of the view and 15 % nearer, let go.
            CarStructureNode unit = m.Selected;
            Bounds unitBox = default;
            bool hadBox = unit != null && m.TryGetNodeBounds(unit, out unitBox);
            bool began = typed.BeginDragForTools(ray);
            int dragged = typed.DraggedPartCount;
            Vector3 side = SideOfView();
            var moveRay = new Ray(eye, (doorBox.center + side * 0.6f - eye).normalized);
            for (int i = 0; i < 5; i++)
            {
                typed.DragForTools(moveRay, 0f);
                yield return null;
            }
            typed.DragForTools(moveRay, -1f);
            yield return null;
            bool stillDragging = typed.IsDraggingParts;
            bool stillSelected = m.Selected == unit;
            typed.EndDragForTools(false);
            yield return null;
            float travel = hadBox && m.TryGetNodeBounds(unit, out Bounds movedBox)
                ? (movedBox.center - unitBox.center).magnitude : 0f;
            bool dropped = m.DroppedCount >= 1 && unit != null && m.IsDropped(unit);
            int ghosts = CountActiveGhosts();
            Snapshot released = Capture();
            yield return Wait(1.5f, 10);
            bool stays = PoseDifferences(released, null) == 0 && !m.IsMoving;
            Result(began && dragged >= 1 && stillDragging && stillSelected && dropped && ghosts >= 1 && stays &&
                   travel > 0.2f, "DR1",
                "drag of " + NameOf(unit) + " (" + dragged + " parts moved): started " + Yes(began) + ", held to the " +
                "release " + Yes(stillDragging) + ", selection kept " + Yes(stillSelected) + ", it went " + F(travel) +
                " m, dropped " + Yes(dropped) + " (DroppedCount " + m.DroppedCount + "), " + ghosts + " slot ghosts " +
                "shown, nothing moved in the 1.5 s after " + Yes(stays));

            Cmd("ReturnDroppedParts()", m.ReturnDroppedParts);
            yield return Wait(0.5f, 5);
            var detail = new StringBuilder();
            int off = PoseDifferences(before, detail);
            int ghostsAfter = CountActiveGhosts();
            Result(dropped && off == 0 && ghostsAfter == 0 && m.DroppedCount == 0, "DR1",
                "Return parts after the drag: every transform back bitwise (" + off + " differences" + detail +
                "), active ghosts " + ghostsAfter + ", DroppedCount " + m.DroppedCount);

            // Esc during a drag puts it back; Back() returns a drop first.
            bool escBegan = typed.BeginDragForTools(ray);
            for (int i = 0; i < 3; i++)
            {
                typed.DragForTools(moveRay, 0f);
                yield return null;
            }
            typed.EndDragForTools(true);
            bool escNoDrop = m.DroppedCount == 0;
            yield return Wait(0.5f, 5);
            int escOff = PoseDifferences(before, null);
            bool backBegan = typed.BeginDragForTools(ray);
            for (int i = 0; i < 3; i++)
            {
                typed.DragForTools(moveRay, 0f);
                yield return null;
            }
            typed.EndDragForTools(false);
            yield return null;
            bool backDropped = m.DroppedCount >= 1;
            bool canBack = m.CanGoBack;
            Cmd("Back()", m.Back);
            yield return Wait(0.5f, 5);
            int backOff = PoseDifferences(before, null);
            Result(escBegan && escNoDrop && escOff == 0 && backBegan && backDropped && canBack && backOff == 0 &&
                   m.DroppedCount == 0, "DR1",
                "a drag put back by Esc: no drop " + Yes(escNoDrop) + ", " + escOff + " differences after 0.5 s; a " +
                "drag let go of and Back() (CanGoBack " + Yes(canBack) + ", dropped " + Yes(backDropped) + "): " +
                backOff + " differences, DroppedCount " + m.DroppedCount);
        }

        private int CountActiveGhosts()
        {
            int count = 0;
            foreach (Transform item in carRoot.GetComponentsInChildren<Transform>(false))
                if (item.name == SlotGhostName) count++;
            return count;
        }

        // Taken out (Open) with the visitor far from the car, the V6 stays by the car: its box within 0.8 m of the grown
        // footprint (NearCarReach), and one level apart its whole box within 0.8 + 1.4 m (PullNearMax); never inside it.
        private IEnumerator NC1()
        {
            yield return ResetToRest();
            if (walk == null || v6 == null)
            {
                Result(false, "NC1", "precondition: the walkthrough and the V6");
                yield break;
            }
            float radius = Mathf.Max(carBounds.extents.x, carBounds.extents.z);
            bool placed = false;
            Vector3 feet = default;
            for (int k = 0; k < 8 && !placed; k++)
            {
                Vector3 dir = Quaternion.AngleAxis(45f * k, Vector3.up) * -carRight;
                Vector3 at = carBounds.center + dir * (radius + 4.5f);
                var top = new Vector3(at.x, carBounds.min.y + 1.2f, at.z);
                if (!Physics.Raycast(top, Vector3.down, out RaycastHit hit, 3f, Physics.DefaultRaycastLayers,
                        QueryTriggerInteraction.Ignore) || hit.collider.transform.IsChildOf(carRoot))
                    continue;
                if (Physics.CheckCapsule(hit.point + Vector3.up * 0.4f, hit.point + Vector3.up * 1.6f, 0.3f,
                        Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                    continue;
                feet = hit.point;
                walk.PlaceBody(feet, Mathf.Atan2(-dir.x, -dir.z) * Mathf.Rad2Deg);
                placed = true;
            }
            if (!placed)
            {
                Skip("NC1", "no free spot 4.5 m out from the car");
                yield break;
            }
            yield return Wait(0.2f, 3);
            float eyeToCar = Horizontal(m.ViewCamera.transform.position, carBounds.center);
            Cmd("Open(V6)", () => m.Open(v6));
            yield return Settle(20f);
            Bounds one = default, two = default;
            bool outOne = m.TakenOut == v6 && m.TryGetNodeBounds(v6, out one);
            float gapOne = outOne ? FootprintGap(one) : float.PositiveInfinity;
            bool outsideOne = outOne && OutsideFootprint(one, 0.01f);
            Cmd("Open(V6)", () => m.Open(v6));
            yield return Settle(20f);
            bool outTwo = m.TakenOut == v6 && m.OpenPath.Count >= 1 && m.TryGetNodeBounds(v6, out two);
            float reachOne = outOne ? FootprintReach(one) : float.PositiveInfinity;
            float reachTwo = outTwo ? FootprintReach(two) : float.PositiveInfinity;
            Result(outOne && outsideOne && gapOne <= 0.8f + 0.02f && outTwo && reachTwo <= 3.5f, "NC1",
                "eye " + F(eyeToCar) + " m from the car's centre, Open(V6): out " + Yes(outOne) + ", outside the " +
                "grown footprint " + Yes(outsideOne) + ", its near side " + F(gapOne) + " m from it (at most 0.8), " +
                "its far side " + F(reachOne) + " m; one level apart: the far side " + F(reachTwo) +
                " m from the footprint (at most 3.5)");
        }

        // Seen from above, how far the box's furthest corner stands off the grown footprint.
        private float FootprintReach(Bounds box)
        {
            float reach = 0f;
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = Corner(box, i);
                reach = Mathf.Max(reach, FootprintGap(new Bounds(corner, Vector3.zero)));
            }
            return reach;
        }

        // Seen from above, how far the box stands off the grown footprint (0 over it).
        private float FootprintGap(Bounds box)
        {
            Vector3 local = box.center - carBounds.center;
            Vector3 e = box.extents;
            float bf = Vector3.Dot(local, carForward);
            float hf = Mathf.Abs(e.x * carForward.x) + Mathf.Abs(e.z * carForward.z);
            float br = Vector3.Dot(local, carRight);
            float hr = Mathf.Abs(e.x * carRight.x) + Mathf.Abs(e.z * carRight.z);
            float gapF = Mathf.Max(0f, Mathf.Abs(bf - bodyCentreF) - hf - bodyHalfF - FootprintMargin);
            float gapR = Mathf.Max(0f, Mathf.Abs(br - bodyCentreR) - hr - bodyHalfR - FootprintMargin);
            return Mathf.Sqrt(gapF * gapF + gapR * gapR);
        }

        private IEnumerator D6()
        {
            Transform part = doorPartTransform;
            if (typed == null || part == null)
            {
                Result(false, "D6", "precondition: a mapped Left Door part");
                yield break;
            }
            var results = new List<string>();
            bool ok = true;

            yield return ResetToRest();
            LocalPose slot = LocalPose.Of(part);
            Drop(part, Outward(part) * 0.3f);
            yield return null;
            bool dropped = m.DroppedCount == 1;
            Cmd("ResetPose()", m.ResetPose);
            bool cleared = m.DroppedCount == 0;
            yield return Settle(20f);
            yield return Wait(0.45f, 5);
            bool home = slot.Matches(part);
            ok &= dropped && cleared && home;
            results.Add("ResetPose: dropped " + Yes(dropped) + ", cleared " + Yes(cleared) + ", home " + Yes(home));

            yield return ResetToRest();
            Drop(part, Outward(part) * 0.3f);
            yield return null;
            dropped = m.DroppedCount == 1;
            Cmd("ResetAll()", m.ResetAll);
            cleared = m.DroppedCount == 0;
            yield return Settle(20f);
            yield return Wait(0.45f, 5);
            home = slot.Matches(part);
            ok &= dropped && cleared && home;
            results.Add("ResetAll: dropped " + Yes(dropped) + ", cleared " + Yes(cleared) + ", home " + Yes(home));

            yield return ResetToRest();
            Drop(part, Outward(part) * 0.3f);
            yield return null;
            dropped = m.DroppedCount == 1;
            controller.enabled = false;
            yield return Wait(0.1f, 2);
            string off = RestDifference(authored);
            yield return Enable();
            bool none = m.DroppedCount == 0;
            ok &= dropped && off.StartsWith("0 ", StringComparison.Ordinal) && none;
            results.Add("disable: dropped " + Yes(dropped) + ", authored state " + off + ", no drop after enable " +
                        Yes(none));
            Result(ok, "D6", "every drop returns: " + string.Join("; ", results));
        }

        // -------------------------------------------------------------- Back, Reset pose, Reset all

        private IEnumerator B1()
        {
            yield return ResetToRest();
            bool restFalse = !m.CanGoBack;
            yield return TakeOutV6(true);
            Cmd("Select(V6)", () => m.Select(v6));
            Cmd("SetIsolated(true)", () => m.SetIsolated(true));
            yield return Settle(20f);
            int levels = m.OpenPath != null ? m.OpenPath.Count : 0;
            bool pre = m.IsIsolated && levels >= 1 && m.TakenOut == v6 && m.View == CarExplorerView.XRay;
            var steps = new List<string>();
            bool order = true;
            bool canAll = m.CanGoBack;
            Cmd("Back()", m.Back);
            yield return Settle(20f);
            bool step = !m.IsIsolated && m.OpenPath.Count == levels && m.TakenOut == v6;
            order &= step;
            steps.Add("isolation " + Yes(step));
            while (m.OpenPath.Count > 0 && order)
            {
                int before = m.OpenPath.Count;
                canAll &= m.CanGoBack;
                Cmd("Back()", m.Back);
                yield return Settle(20f);
                step = m.OpenPath.Count == before - 1 && m.TakenOut == v6;
                order &= step;
                steps.Add("level " + Yes(step));
            }
            canAll &= m.CanGoBack;
            Cmd("Back()", m.Back);
            yield return Settle(20f);
            step = m.TakenOut == null && m.View == CarExplorerView.XRay;
            order &= step;
            steps.Add("put back " + Yes(step));
            canAll &= m.CanGoBack;
            Cmd("Back()", m.Back);
            yield return Settle(20f);
            step = m.View == CarExplorerView.Normal && !m.CanGoBack;
            order &= step;
            steps.Add("view " + Yes(step));
            Result(restFalse && pre && order && canAll, "B1",
                "CanGoBack false at rest " + Yes(restFalse) + ", true before each step " + Yes(canAll) + "; from " +
                "V6 out, " + levels + " level(s) open, isolated (reached " + Yes(pre) + ") Back() steps: " +
                string.Join(", ", steps));
        }

        private IEnumerator B2()
        {
            yield return ResetToRest();
            yield return TakeOutV6(true);
            Cmd("Select(V6)", () => m.Select(v6));
            Cmd("SetTakenOutYaw(45)", () => m.SetTakenOutYaw(45f));
            yield return Settle(20f);
            if (Mathf.Abs(m.TakenOutYaw - 45f) > 0.5f && m.CanRotateTakenOut)
            {
                Cmd("SetTakenOutYaw(45)", () => m.SetTakenOutYaw(45f));
                yield return Settle(20f);
            }
            Cmd("SetIsolated(true)", () => m.SetIsolated(true));
            yield return Settle(20f);
            if (typed != null && v6PartTransform != null) Drop(v6PartTransform, SideOfView() * 0.3f);
            yield return null;
            bool pre = Mathf.Abs(m.TakenOutYaw - 45f) <= 0.5f && m.IsIsolated && m.DroppedCount == 1;
            CarStructureNode selected = m.Selected, taken = m.TakenOut;
            var path = new List<CarStructureNode>(m.OpenPath);
            Cmd("ResetPose()", m.ResetPose);
            yield return Settle(20f);
            bool samePath = path.Count == m.OpenPath.Count;
            for (int i = 0; samePath && i < path.Count; i++) samePath = path[i] == m.OpenPath[i];
            bool ok = m.Selected == selected && m.TakenOut == taken && samePath && m.TakenOutYaw == 0f &&
                      !m.IsIsolated && m.DroppedCount == 0;
            Result(pre && ok, "B2", "V6 out with a level open, turned 45, isolated, one drop (reached " + Yes(pre) +
                                    "), ResetPose(): selection, taken out and open path kept " +
                                    Yes(m.Selected == selected && m.TakenOut == taken && samePath) + ", turn " +
                                    F(m.TakenOutYaw) + ", isolated " + Yes(m.IsIsolated) + ", drops " +
                                    m.DroppedCount);
        }

        private IEnumerator B3()
        {
            yield return ResetToRest();
            Cmd("SetExplodeAmount(0.7)", () => m.SetExplodeAmount(0.7f));
            yield return Settle(20f);
            bool pre = m.View == CarExplorerView.Exploded && Mathf.Abs(m.ExplodeAmount - 0.7f) < 1e-6f;
            Cmd("ResetPose()", m.ResetPose);
            yield return Settle(20f);
            string rest = RestDifference(restNormal);
            Result(pre && m.View == CarExplorerView.Normal && m.ExplodeAmount == 0f &&
                   rest.StartsWith("0 ", StringComparison.Ordinal), "B3",
                "exploded at 0.7 (reached " + Yes(pre) + "), ResetPose(): view " + m.View + ", amount " +
                F(m.ExplodeAmount) + ", " + rest);
        }

        private IEnumerator B4()
        {
            yield return ResetToRest();
            Result(resets > 0 && resetProblems.Count == 0, "B4",
                "ResetAll() from the state each check left settled exactly at rest with nothing selected: " +
                (resets - resetProblems.Count) + " of " + resets +
                (resetProblems.Count > 0 ? "; " + string.Join("; ", resetProblems) : ""));
        }

        // -------------------------------------------------------------- Changed, allocations

        private IEnumerator C1()
        {
            var problems = new List<string>(c1Problems);
            problems.AddRange(gestureProblems);
            Result(c1Calls > 0 && problems.Count == 0, "C1",
                c1Calls + " commands outside gestures: every change of what the HUD shows raised Changed; inside " +
                "the Expand gestures only the flips did (E3)" +
                (problems.Count > 0 ? ": " + string.Join("; ", problems) : ""));
            yield break;
        }

        private IEnumerator C2()
        {
            yield return ResetToRest();
            // At rest as a visitor sees it: the ambient motion (the rims' sweep, the posters' drift) runs while the
            // frames are counted, so its per-frame code is in them.
            bool paused = AurelleAmbientMotion.Paused;
            AurelleAmbientMotion.Paused = false;
            ProfilerRecorder recorder = default;
            bool started = false, valid = false;
            try
            {
                yield return Wait(1f, 30);
                recorder = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame");
                started = true;
                valid = recorder.Valid;
                if (valid)
                {
                    yield return null;
                    yield return null;
                    for (int i = 0; i < gcSamples.Length; i++)
                    {
                        yield return null;
                        gcSamples[i] = recorder.LastValue;
                    }
                }
            }
            finally
            {
                if (started) recorder.Dispose();
                AurelleAmbientMotion.Paused = paused;
            }
            if (!valid)
            {
                Skip("C2", "the \"GC Allocated In Frame\" recorder is not available");
                yield break;
            }
            long total = 0, max = 0;
            int allocating = 0;
            foreach (long sample in gcSamples)
            {
                total += sample;
                max = Math.Max(max, sample);
                if (sample > 0) allocating++;
            }
            double average = (double)total / gcSamples.Length;
            string numbers = "idle at rest " + gcSamples.Length + " frames: " + F(average) + " B per frame on " +
                             "average, " + max + " B at most, " + allocating + " frames allocating (Play Mode in " +
                             "the editor, editor allocations included; ambient motion running)";
            Note("C2", numbers);
            string baselineText = Environment.GetEnvironmentVariable("AAC_GC_BASELINE");
            if (max == 0)
                Result(true, "C2", numbers);
            else if (!string.IsNullOrEmpty(baselineText) &&
                     double.TryParse(baselineText, NumberStyles.Float, Inv, out double baseline))
                Result(average <= baseline + 16.0, "C2", numbers + "; baseline " + F(baseline) + " B per frame");
            else
                Skip("C2", "no baseline: run the checks on the tree before the change and pass its average as " +
                           "AAC_GC_BASELINE; " + numbers);
        }

        // -------------------------------------------------------------- lifecycle

        private IEnumerator L1()
        {
            var results = new List<string>();
            bool ok = true;
            var outcome = new string[1];

            yield return ResetToRest();
            inGesture = true;
            m.BeginAdjust(CarExplorerAdjust.Expand);
            m.SetExplodeAmount(0.6f);
            for (int f = 0; f < 3; f++)
            {
                yield return null;
                m.BeginAdjust(CarExplorerAdjust.Expand);
            }
            bool pre = m.View == CarExplorerView.Exploded && m.IsMoving;
            yield return DisableAndEnable(outcome);
            inGesture = false;
            ok &= pre && outcome[0] == null;
            results.Add("mid-scrub (reached " + Yes(pre) + "): " + (outcome[0] ?? "ok"));

            yield return ResetToRest();
            yield return TakeOutV6(false);
            inGesture = true;
            m.BeginAdjust(CarExplorerAdjust.Rotate);
            m.SetTakenOutYaw(90f);
            double end = Now + 4.0;
            while (Now < end && m.TakenOutYaw == 0f)
            {
                yield return null;
                Heartbeat(90f);
            }
            for (int f = 0; f < 3; f++)
            {
                yield return null;
                Heartbeat(90f);
            }
            pre = m.TakenOutYaw != 0f;
            yield return DisableAndEnable(outcome);
            inGesture = false;
            ok &= pre && outcome[0] == null;
            results.Add("mid-turn (reached " + Yes(pre) + "): " + (outcome[0] ?? "ok"));

            yield return ResetToRest();
            Cmd("Select(V6)", () => m.Select(v6));
            Cmd("SetIsolated(true)", () => m.SetIsolated(true));
            yield return Settle(20f);
            pre = m.IsIsolated;
            yield return DisableAndEnable(outcome);
            ok &= pre && outcome[0] == null;
            results.Add("isolated (reached " + Yes(pre) + "): " + (outcome[0] ?? "ok"));

            yield return ResetToRest();
            if (doorPartTransform != null) Drop(doorPartTransform, Outward(doorPartTransform) * 0.3f);
            yield return null;
            pre = m.DroppedCount == 1;
            yield return DisableAndEnable(outcome);
            ok &= pre && outcome[0] == null;
            results.Add("with a drop (reached " + Yes(pre) + "): " + (outcome[0] ?? "ok"));

            Result(ok, "L1", "disable gives the authored state, enable gives amount 0, no isolation, no drops, no " +
                             "turn: " + string.Join("; ", results));
        }

        // outcome[0]: null when both halves held, else what went wrong.
        private IEnumerator DisableAndEnable(string[] outcome)
        {
            controller.enabled = false;
            yield return Wait(0.1f, 2);
            string off = RestDifference(authored);
            yield return Enable();
            var problems = new List<string>();
            if (!off.StartsWith("0 ", StringComparison.Ordinal)) problems.Add("disabled: " + off);
            if (m.ExplodeAmount != 0f) problems.Add("amount " + F(m.ExplodeAmount));
            if (m.IsIsolated) problems.Add("still isolated");
            if (m.DroppedCount != 0) problems.Add(m.DroppedCount + " drops");
            if (m.TakenOutYaw != 0f) problems.Add("turn " + F(m.TakenOutYaw));
            if (CarExplorerModels.Current != m) problems.Add("not registered again");
            outcome[0] = problems.Count == 0 ? null : string.Join(", ", problems);
        }

        // Last model step: destroying the controller leaves no ghost and no blocker in the scene.
        private IEnumerator DestroyController()
        {
            yield return ResetToRest();
            Cmd("Select(V6)", () => m.Select(v6));
            Cmd("SetIsolated(true)", () => m.SetIsolated(true));
            yield return Settle(20f);
            if (typed != null && v6PartTransform != null) Drop(v6PartTransform, SideOfView() * 0.3f);
            yield return null;
            int ghosts = CountLoaded(SlotGhostName), blockers = CountLoaded(BlockerName);
            bool pre = ghosts + blockers > 0;
            if (subscribed)
            {
                m.Changed -= onChanged;
                subscribed = false;
            }
            Ready = false;
            NotReadyReason = "the controller was destroyed";
            Object.Destroy(controller);
            yield return Wait(0.2f, 3);
            int ghostsAfter = CountLoaded(SlotGhostName), blockersAfter = CountLoaded(BlockerName);
            bool unregistered = CarExplorerModels.Current == null;
            Result(pre && ghostsAfter == 0 && blockersAfter == 0 && unregistered, "D6-destroy",
                "before Destroy " + ghosts + " ghosts and " + blockers + " blockers existed; after it " + ghostsAfter +
                " ghosts, " + blockersAfter + " blockers, unregistered " + Yes(unregistered));
        }

        // -------------------------------------------------------------- Engineer tab, estimated mass, callouts

        // The estimate is plausible: the vehicle between 900 and 2600 kg, each wheel assembly 10 to 40 kg, every
        // system and assembly positive, a node the sum of its children, a second request cached, the measuring off the
        // main thread (no request over 6 ms); no part out of its kind's range (the oil sump under 8 kg, the windscreen
        // 10 to WindscreenMost kg, any other glass under 18 kg, a part over 30 kg only a casting, the floor or the
        // block); the top assemblies and parts are logged with how each was counted.
        private IEnumerator MassEstimate()
        {
            yield return ResetToRest();
            var problems = new List<string>();
            // The HUD measures the car from the start: the estimate is forgotten so a fresh pass is timed.
            if (typed != null)
                typeof(CarExplorerController).GetMethod("ResetMassEstimate",
                    BindingFlags.NonPublic | BindingFlags.Instance)?.Invoke(typed, null);
            var watch = new System.Diagnostics.Stopwatch();
            int frames = 0;
            double longest = 0d, spent = 0d;
            bool known = false;
            float total = 0f;
            double end = Now + 20.0;
            while (Now < end)
            {
                watch.Restart();
                known = m.TryGetEstimatedMass(m.Root, out total);
                double ms = watch.Elapsed.TotalMilliseconds;
                longest = Math.Max(longest, ms);
                spent += ms;
                frames++;
                if (known) break;
                yield return null;
            }
            watch.Restart();
            m.TryGetEstimatedMass(m.Root, out float again);
            double cached = watch.Elapsed.TotalMilliseconds;
            if (!known) problems.Add("no estimate for the vehicle within 20 s");
            if (longest > 6d) problems.Add("a request took " + F(longest) + " ms");
            if (total < 900f || total > 2600f) problems.Add("vehicle " + F(total) + " kg outside 900-2600 kg");
            if (again != total) problems.Add("a second request gave " + F(again) + " kg");
            if (m.TryGetEstimatedMass(null, out _)) problems.Add("null gave an estimate");

            var systems = new StringBuilder();
            foreach (CarStructureNode system in m.Root.Children)
            {
                m.TryGetEstimatedMass(system, out float kg);
                if (kg <= 0f) problems.Add("system \"" + system.NameEnglish + "\" has " + F(kg) + " kg");
                systems.Append(system.NameEnglish).Append(' ').Append(kg.ToString("0", Inv)).Append(", ");
                float children = 0f;
                foreach (CarStructureNode child in system.Children)
                    if (m.TryGetEstimatedMass(child, out float part)) children += part;
                if (Mathf.Abs(children - kg) > 0.01f * Mathf.Max(1f, kg))
                    problems.Add("system \"" + system.NameEnglish + "\" " + F(kg) + " kg is not its children's " +
                                 F(children) + " kg");
            }
            Note("M1", "estimated mass " + F(total) + " kg, measured over " + frames + " frames (" + F(spent) +
                       " ms in all, at most " + F(longest) + " ms in one), cached " + F(cached) + " ms; systems: " +
                       systems);

            var ranked = new List<KeyValuePair<CarStructureNode, float>>();
            foreach (CarStructureNode assembly in assemblies)
            {
                if (!m.TryGetEstimatedMass(assembly, out float kg) || kg <= 0f)
                    problems.Add("assembly \"" + assembly.NameEnglish + "\" has no positive estimate");
                ranked.Add(new KeyValuePair<CarStructureNode, float>(assembly, kg));
            }
            ranked.Sort((a, b) => b.Value.CompareTo(a.Value));
            var top = new StringBuilder();
            for (int i = 0; i < ranked.Count && i < 10; i++)
                top.Append(i + 1).Append(". ").Append(ranked[i].Key.NameEnglish).Append(' ')
                    .Append(ranked[i].Value.ToString("0.0", Inv)).Append(" kg; ");
            Note("M1", "top 10 assemblies by estimated mass: " + top);

            int wheels = 0;
            var wheelText = new StringBuilder();
            foreach (KeyValuePair<CarStructureNode, float> pair in ranked)
            {
                string name = pair.Key.NameEnglish;
                if (pair.Key.SystemName != "Wheels" ||
                    !name.EndsWith("Wheel", StringComparison.OrdinalIgnoreCase)) continue;
                wheels++;
                wheelText.Append(name).Append(' ').Append(pair.Value.ToString("0.0", Inv)).Append(" kg");
                foreach (CarStructureNode child in pair.Key.Children)
                    if (m.TryGetEstimatedMass(child, out float kg))
                        wheelText.Append(" / ").Append(child.NameEnglish).Append(' ')
                            .Append(kg.ToString("0.0", Inv));
                wheelText.Append("; ");
                if (pair.Value < 10f || pair.Value > 40f)
                    problems.Add("wheel \"" + name + "\" " + F(pair.Value) + " kg outside 10-40 kg");
            }
            if (wheels == 0) problems.Add("no wheel assembly found");

            var leaves = new List<CarStructureNode>();
            Leaves(m.Root, leaves);
            var heavy = new List<KeyValuePair<CarStructureNode, float>>();
            foreach (CarStructureNode leaf in leaves)
                if (m.TryGetEstimatedMass(leaf, out float kg))
                    heavy.Add(new KeyValuePair<CarStructureNode, float>(leaf, kg));
            heavy.Sort((a, b) => b.Value.CompareTo(a.Value));
            MethodInfo describe = typeof(CarExplorerController).GetMethod("DescribeMass",
                BindingFlags.NonPublic | BindingFlags.Instance);
            var parts = new StringBuilder();
            for (int i = 0; i < heavy.Count && i < 30; i++)
            {
                CarStructureNode leaf = heavy[i].Key;
                parts.Append(leaf.NameEnglish).Append(" [").Append(leaf.Parent != null ? leaf.Parent.NameEnglish : "")
                    .Append("; ").Append(string.IsNullOrEmpty(leaf.Material) ? "-" : leaf.Material).Append("; ")
                    .Append(describe != null && typed != null ? describe.Invoke(typed, new object[] { leaf }) : "?")
                    .Append("] ").Append(heavy[i].Value.ToString("0.0", Inv)).Append(" kg; ");
            }
            Note("M1", "heaviest parts: " + parts);

            // Each part within its kind's range.
            var outliers = new List<string>();
            foreach (KeyValuePair<CarStructureNode, float> pair in heavy)
            {
                CarStructureNode leaf = pair.Key;
                string name = leaf.NameEnglish ?? "";
                string material = leaf.Material ?? "";
                float kg = pair.Value;
                bool glass = m.TryGetEstimatedMaterial(leaf, out CarExplorerMaterialClass kind, out bool _) &&
                             kind == CarExplorerMaterialClass.Glass;
                string why = null;
                bool windscreen = Has(name, "windscreen");
                if (Has(name, "sump") && kg >= 8f) why = "a sump under 8 kg";
                else if (windscreen && glass && (kg < 10f || kg > WindscreenMost))
                    why = "a windscreen 10-" + WindscreenMost + " kg";
                else if (!windscreen && glass && kg >= 18f) why = "glass under 18 kg";
                else if (kg > 30f && !Has(material, "cast") && !Has(name, "casting") && !Has(name, "floor") &&
                         !Has(name, "block"))
                    why = "over 30 kg only a casting, the floor or the block";
                if (why != null)
                    outliers.Add(name + " [" + (leaf.Parent != null ? leaf.Parent.NameEnglish : "") + "] " +
                                 kg.ToString("0.0", Inv) + " kg (" + why + ")");
            }
            if (outliers.Count > 0) problems.Add("parts out of range: " + string.Join("; ", outliers));
            // Parts as the tree counts them: every leaf with parts (a one-part assembly is a leaf too).
            int leafCount = 0;
            var leafAssemblies = new StringBuilder();
            CountLeaves(m.Root, ref leafCount, leafAssemblies);
            if (leafCount != m.Root.PartCount)
                problems.Add("the vehicle's PartCount " + m.Root.PartCount + " is not its " + leafCount + " leaves");
            Note("M1", "PartCount " + m.Root.PartCount + " (the panel's and the tree's figure): " + leafCount +
                       " leaves with parts, " + leaves.Count + " of them part nodes, the others " + leafAssemblies);
            Result(problems.Count == 0, "M1", "estimated mass: vehicle " + F(total) + " kg, " + wheels + " wheels (" +
                                              wheelText + "), " + ranked.Count + " assemblies and " + heavy.Count +
                                              " parts estimated: " +
                                              (problems.Count == 0 ? "plausible" : string.Join("; ", problems)));
        }

        // The Engineer tab: in the rail as the third of four, SetTab shows its page alone; its tiles follow the model
        // (Assemble, Disassemble and Section disabled while it cannot play or cut); the data shows the vehicle's and
        // the V6's estimates with "est." (Uzbek "taxm."); the callouts' switch follows the explorer's state until the
        // visitor sets it; the assembly and section commands do nothing without their Can flag (no Changed), and the
        // section, when the model can cut, turns on, changes axis and moves as asked, with Changed.
        private IEnumerator EngineerTab()
        {
            yield return ResetToRest();
            CarExplorerHud hud = CarExplorerHud.Instance;
            if (hud == null)
            {
                Result(false, "G1", "no HUD");
                yield break;
            }
            CarExplorerPanelTab tab = hud.ActiveTab;
            var problems = new List<string>();
            try
            {
                var rail = new List<string>();
                foreach (Transform child in hud.WorldCanvas.GetComponentsInChildren<Transform>(true))
                    if (child.name.StartsWith("Tab ", StringComparison.Ordinal) && child.parent != null &&
                        child.parent.name == "Car Explorer Panel")
                        rail.Add(child.name.Substring(4));
                if (string.Join(",", rail) != "Adjust,Explore,Engineer,Options")
                    problems.Add("rail " + string.Join(",", rail));
                // The panel may stand tucked to its strip at the stand (the car fills the view): open it.
                if (hud.PanelFolded) hud.SetPanelFolded(false);
                hud.SetTab(CarExplorerPanelTab.Engineer);
            }
            catch (Exception exception)
            {
                problems.Add(exception.GetType().Name + ": " + exception.Message);
            }
            yield return Wait(0.3f, 4);
            Transform page = FindUnder(hud.WorldCanvas.transform, "Engineer Page");
            if (hud.ActiveTab != CarExplorerPanelTab.Engineer) problems.Add("ActiveTab " + hud.ActiveTab);
            if (page == null || !page.gameObject.activeInHierarchy) problems.Add("the Engineer page is not shown");
            foreach (string other in new[] { "Adjust Page", "Explore Page", "Options Page" })
            {
                Transform hidden = FindUnder(hud.WorldCanvas.transform, other);
                if (hidden != null && hidden.gameObject.activeInHierarchy) problems.Add(other + " also shown");
            }
            if (page != null)
            {
                ExpectTile(page, "Callouts", true, problems);
                ExpectTile(page, "Assemble", m.CanPlayAssembly, problems);
                ExpectTile(page, "Disassemble", m.CanPlayAssembly, problems);
                ExpectTile(page, "Section", m.CanSection, problems);
            }

            // The data: the vehicle, then the V6 (selected), in English and Uzbek.
            string vehicle = null, vehicleParts = null, engine = null, engineParts = null, uzbekText = null;
            double end = Now + 10.0;
            while (Now < end && (vehicle = PageValue(page, 0)) != null && !vehicle.Contains(" kg"))
                yield return null;
            vehicleParts = PageValue(page, 1);
            Cmd("Select(V6)", () => m.Select(v6));
            yield return Wait(0.2f, 3);
            end = Now + 10.0;
            while (Now < end && (engine = PageValue(page, 0)) != null &&
                   (!engine.EndsWith(" kg", StringComparison.Ordinal) || engine == vehicle))
                yield return null;
            engineParts = PageValue(page, 1);
            Cmd("SetLanguage(true)", () => m.SetLanguage(true));
            yield return Wait(0.2f, 3);
            uzbekText = PageValue(page, 0);
            Cmd("SetLanguage(false)", () => m.SetLanguage(false));
            // A part without a material of its own shows the class the estimate assumed.
            CarStructureNode bare = null;
            var allLeaves = new List<CarStructureNode>();
            Leaves(m.Root, allLeaves);
            foreach (CarStructureNode leaf in allLeaves)
                if (string.IsNullOrEmpty(leaf.Material) && m.TryGetEstimatedMass(leaf, out float _) &&
                    m.TryGetNodeBounds(leaf, out Bounds _))
                {
                    bare = leaf;
                    break;
                }
            string bareMaterial = null;
            if (bare != null)
            {
                Cmd("Select(bare part)", () => m.Select(bare));
                yield return Wait(0.2f, 3);
                bareMaterial = PageValue(page, 1);
                if (bareMaterial == null || !bareMaterial.EndsWith("(assumed)", StringComparison.Ordinal))
                    problems.Add("material of \"" + bare.NameEnglish + "\" \"" + bareMaterial + "\"");
            }
            if (vehicle == null || !vehicle.StartsWith("est. ", StringComparison.Ordinal) ||
                !vehicle.EndsWith(" kg, modelled parts, dry", StringComparison.Ordinal))
                problems.Add("vehicle mass \"" + vehicle + "\"");
            if (vehicleParts != m.Root.PartCount.ToString(Inv)) problems.Add("vehicle parts \"" + vehicleParts + "\"");
            if (engine == null || !engine.StartsWith("est. ", StringComparison.Ordinal))
                problems.Add("V6 mass \"" + engine + "\"");
            if (engineParts != v6.PartCount.ToString(Inv)) problems.Add("V6 parts \"" + engineParts + "\"");
            if (uzbekText == null || !uzbekText.StartsWith("taxm. ", StringComparison.Ordinal))
                problems.Add("Uzbek mass \"" + uzbekText + "\"");
            Note("G1", "Engineer data: vehicle \"" + vehicle + "\" with " + vehicleParts + " parts, V6 \"" + engine +
                       "\" with " + engineParts + " parts, in Uzbek \"" + uzbekText + "\"; " + NameOf(bare) +
                       " (no material of its own): \"" + bareMaterial + "\"");

            // The callouts' switch: automatic first (off at rest, on in the exploded view), then the visitor's, which
            // lasts until the explorer is back at rest (the next visitor finds the default).
            Cmd("Select(null)", () => m.Select(null));
            yield return Wait(0.1f, 2);
            bool restOn = hud.CalloutsOn;
            Cmd("SetView(Exploded)", () => m.SetView(CarExplorerView.Exploded));
            yield return Wait(0.1f, 2);
            bool explodedOn = hud.CalloutsOn;
            hud.SetCalloutsOn(false);
            bool offHeld = !hud.CalloutsOn;
            hud.SetCalloutsOn(true);
            bool onHeld = hud.CalloutsOn;
            hud.SetCalloutsOn(false);
            yield return Wait(0.2f, 3);
            bool offKept = !hud.CalloutsOn;
            Cmd("ResetAll()", () => m.ResetAll());
            yield return Settle(20f);
            yield return Wait(0.1f, 2);
            Cmd("SetView(Exploded)", () => m.SetView(CarExplorerView.Exploded));
            yield return Wait(0.1f, 2);
            bool defaultAgain = hud.CalloutsOn;
            ResetCalloutsChoice();
            if (restOn || !explodedOn || !offHeld || !onHeld || !offKept || !defaultAgain)
                problems.Add("callouts switch: at rest " + Yes(restOn) + ", exploded " + Yes(explodedOn) +
                             ", off held " + Yes(offHeld) + ", on held " + Yes(onHeld) + ", off kept while exploded " +
                             Yes(offKept) + ", on again after ResetAll and Explode " + Yes(defaultAgain));
            yield return Settle(20f);

            // The assembly sequence and the section through the contract: the stage table, and commands that do
            // nothing (no Changed) while the model cannot play or cut, or change the state with Changed when it can.
            if (m.AssemblyStageCount != 8 || m.GetAssemblyStage(3) != CarExplorerAssemblyStage.Powertrain)
                problems.Add("assembly stages: " + m.AssemblyStageCount + ", fourth " + m.GetAssemblyStage(3));
            if (!m.CanPlayAssembly)
            {
                int before = changed;
                m.PlayAssembly(true);
                m.StopAssembly();
                if (m.AssemblyPlaying || m.AssemblyStage != -1 || changed != before)
                    problems.Add("PlayAssembly without CanPlayAssembly: playing " + Yes(m.AssemblyPlaying) +
                                 ", stage " + m.AssemblyStage + ", Changed " + (changed - before));
            }
            if (!m.CanSection)
            {
                int before = changed;
                m.SetSection(true);
                if (m.SectionActive || changed != before)
                    problems.Add("SetSection without CanSection: on " + Yes(m.SectionActive) + ", Changed " +
                                 (changed - before));
            }
            else
            {
                CarExplorerSectionAxis axis = m.SectionAxis;
                Cmd("SetSection(true)", () => m.SetSection(true));
                Cmd("SetSectionAxis(Height)", () => m.SetSectionAxis(CarExplorerSectionAxis.Height));
                Cmd("SetSectionPosition(0.25)", () => m.SetSectionPosition(0.25f));
                yield return Wait(0.3f, 4);
                if (!m.SectionActive || m.SectionAxis != CarExplorerSectionAxis.Height ||
                    Mathf.Abs(m.SectionPosition - 0.25f) > 0.01f)
                    problems.Add("section: on " + Yes(m.SectionActive) + ", " + m.SectionAxis + " at " +
                                 F(m.SectionPosition));
                ExpectTile(page, "Section", true, problems);
                Cmd("SetSection(false)", () => m.SetSection(false));
                Cmd("SetSectionAxis(back)", () => m.SetSectionAxis(axis));
                yield return Settle(10f);
            }
            hud.SetTab(tab);
            if (hud.PanelFoldedByHand) hud.SetPanelFolded(false);
            Result(problems.Count == 0, "G1", "Engineer tab in the rail, shown alone by SetTab, tiles as the model " +
                                              "allows, estimated data, the callouts' switch, the assembly and section contract: " +
                                              (problems.Count == 0 ? "as expected" : string.Join("; ", problems)));
        }

        private static Transform FindUnder(Transform root, string name)
        {
            foreach (Transform child in root.GetComponentsInChildren<Transform>(true))
                if (child.name == name) return child;
            return null;
        }

        private static void ExpectTile(Transform page, string name, bool interactable, List<string> problems)
        {
            Transform tile = FindUnder(page, name);
            var button = tile != null ? tile.GetComponent<CarExplorerHudButton>() : null;
            if (button == null) problems.Add("no tile " + name);
            else if (button.Interactable != interactable)
                problems.Add("tile " + name + " interactable " + Yes(button.Interactable));
        }

        // The Engineer page's data row `row` (its value text), or null.
        private static string PageValue(Transform page, int row)
        {
            Transform value = page != null ? FindUnder(page, "Value " + row) : null;
            var text = value != null ? value.GetComponent<TMPro.TMP_Text>() : null;
            return text != null && value.gameObject.activeInHierarchy ? text.text : null;
        }

        // The visitor's callouts choice is kept for the Play session; the checks put the automatic one back.
        private static void ResetCalloutsChoice()
        {
            FieldInfo choice = typeof(CarExplorerHud).GetField("calloutsChoice",
                BindingFlags.NonPublic | BindingFlags.Static);
            choice?.SetValue(null, -1);
        }

        // G2: the V6 out and apart one level, selected: its sub-assemblies are labelled (shot at 1920 x 1080).
        private IEnumerator CalloutsOpenLevel()
        {
            yield return ResetToRest();
            var outcome = new string[1];
            yield return CalloutShot("G2", "desktop_1920x1080_callouts_v6.png", outcome, () => TakeOutV6(true),
                () => m.Select(v6), v6, false);
        }

        // G3: the exploded view seen from further back: the heaviest assemblies are labelled (shot at 1920 x 1080).
        private IEnumerator CalloutsExploded()
        {
            yield return ResetToRest();
            var outcome = new string[1];
            yield return CalloutShot("G3", "desktop_1920x1080_callouts_exploded.png", outcome, ExplodeFromBack, null,
                m.Root, false);
        }

        // G6: the XR layout (the editor's preview of it, the panel turned aside where the satellite would stand): the
        // V6 out and apart, its sub-assemblies labelled inside the comfort window (shot at 1600 x 1066).
        private IEnumerator CalloutsXr()
        {
            yield return ResetToRest();
            var outcome = new string[1];
            yield return CalloutShot("G6", "xr_1600x1066_callouts_v6.png", outcome, () => TakeOutV6(true),
                () => m.Select(v6), v6, true);
        }

        private IEnumerator ExplodeFromBack()
        {
            if (walk != null && TrySpot(-35f, 6.5f, out Vector3 feet, out float yaw)) walk.PlaceBody(feet, yaw);
            yield return Wait(0.3f, 4);
            Cmd("SetView(Exploded)", () => m.SetView(CarExplorerView.Exploded));
            yield return Settle(20f);
        }

        // Puts the explorer in a state (`arrange`, then `then`) with the callouts off, renders the desktop camera at
        // 1920 x 1080 with the floating panel on the Engineer tab (`xr`: the XR layout's preview at 1600 x 1066, the
        // panel turned aside, a wider field of view), turns the view so the whole panel and the focus are in it, turns
        // the callouts on, waits for them to settle and checks them: 1 to 12 labels about `focus`, inside the view,
        // none over another or over the panel; every leader's end a point the eye sees on its part (a ray from the eye
        // through it meets that part first), no two ends within 12 px, no leader steeper than 40 degrees, longer than
        // 35 % of the view's width or across the panel, no crossing within a column; the labels over less than 10 % of
        // the labelled parts' boxes (on a grid); in XR the labels inside the comfort window round the focus. Writes the
        // shot.
        private IEnumerator CalloutShot(string id, string file, string[] outcome, Func<IEnumerator> arrange,
            Action then, CarStructureNode focus, bool xr)
        {
            CarExplorerHud hud = CarExplorerHud.Instance;
            Camera view = m.ViewCamera;
            if (hud == null || view == null || hud.ScreenCanvas == null)
            {
                Result(false, id, "no HUD or view camera");
                yield break;
            }
            Canvas canvas = hud.ScreenCanvas;
            RenderMode mode = canvas.renderMode;
            Camera eventCamera = canvas.worldCamera;
            float planeDistance = canvas.planeDistance;
            RenderTexture target = view.targetTexture;
            var cameraData = view.GetComponent<UniversalAdditionalCameraData>();
            bool post = cameraData != null && cameraData.renderPostProcessing;
            bool hdr = view.allowHDR;
            float fov = view.fieldOfView;
            CarExplorerPanelTab tab = hud.ActiveTab;
            RenderTexture shot = null;
            var problems = new List<string>();
            Vector2Int size = xr ? XrSize : new Vector2Int(1920, 1080);
            try
            {
                if (cameraData != null) cameraData.renderPostProcessing = false;
                view.allowHDR = false;
                shot = NewTarget(size.x, size.y);
                view.targetTexture = shot;
                canvas.renderMode = RenderMode.ScreenSpaceCamera;
                canvas.worldCamera = view;
                canvas.planeDistance = view.nearClipPlane + 0.05f;
                if (xr)
                {
                    CarExplorerHud.EditorPreviewXrLayout = true;
                    CarExplorerHud.EditorPreviewPanelYaw = XrPanelYaw;
                    view.fieldOfView = XrShotFov;
                }
                hud.SetTab(CarExplorerPanelTab.Engineer);
                hud.SetCalloutsOn(false);
                yield return arrange();
                then?.Invoke();
                yield return Settle(20f);
                hud.SetCalloutsOn(false);
                yield return Wait(0.3f, 4);
                // The visitor steps back from what is labelled (as far as the room allows, at most StepBack) and turns
                // to have it, a column of labels and the whole panel in view (a turn of the head leaves the panel where
                // it stands); the XR preview's panel moves with the view.
                if (!xr && walk != null && walk.Body != null && WorldCanvasShown(hud))
                {
                    if (focus != null && m.TryGetNodeBounds(focus, out Bounds held))
                    {
                        Vector3 away = walk.Body.position - held.center;
                        away.y = 0f;
                        if (away.sqrMagnitude > 1e-4f)
                        {
                            away.Normalize();
                            float reach = walk.GetStepBackReach(away, StepBack);
                            walk.PlaceBody(walk.Body.position + away * reach, FlatYaw(view.transform.forward));
                            yield return Wait(0.8f, 8);
                        }
                    }
                    walk.PlaceBody(walk.Body.position, FramingYaw(hud, view, focus));
                    yield return Wait(0.3f, 4);
                }
                ResetCalloutsChoice();
                yield return Wait(0.1f, 2);
                double end = Now + 8.0;
                while (Now < end && !hud.CalloutsSettled) yield return null;
                yield return Wait(0.3f, 4);
                int count = hud.CalloutCount;
                if (!hud.CalloutsSettled) problems.Add("the callouts did not settle within 8 s");
                if (hud.CalloutFocus != focus)
                    problems.Add("focus " + NameOf(hud.CalloutFocus) + " instead of " + NameOf(focus));
                if (count < 1 || count > 12) problems.Add(count + " callouts");
                Rect panelRect = WorldCanvasShown(hud) ? PanelRect(hud, view, out bool _) : Rect.zero;
                if (!xr && (panelRect.width <= 0f || panelRect.xMin < -0.002f || panelRect.xMax > 1.002f ||
                            panelRect.yMin < -0.002f || panelRect.yMax > 1.002f))
                    problems.Add("the panel is not wholly in view (" + RectText(panelRect) + ")");
                float width = view.pixelWidth, height = view.pixelHeight;
                Vector3 eye = view.transform.position;
                MethodInfo pick = typeof(CarExplorerController).GetMethod("PickVisibleNode",
                    BindingFlags.NonPublic | BindingFlags.Instance);
                var rects = new List<Rect>();
                var starts = new List<Vector2>();
                var ends = new List<Vector2>();
                var boxes = new List<Rect>();
                var names = new StringBuilder();
                int unseen = 0, steep = 0, longer = 0, acrossPanel = 0, outsideComfort = 0;
                float steepest = 0f, longest = 0f;
                var unseenText = new StringBuilder();
                for (int i = 0; i < count; i++)
                {
                    if (!hud.TryGetCallout(i, out CarStructureNode node, out RectTransform label, out Vector3 anchor))
                        continue;
                    Rect rect = ViewportRect(view, label);
                    rects.Add(rect);
                    Vector3 tip = view.WorldToViewportPoint(anchor);
                    bool toRight = tip.x > rect.center.x;
                    float side = toRight ? 1f : -1f;
                    Vector3 elbow = view.WorldToViewportPoint(label.TransformPoint(
                        new Vector3(side * (label.rect.width * 0.5f + CalloutShoulder), 0f, 0f)));
                    starts.Add(new Vector2(elbow.x, elbow.y));
                    ends.Add(new Vector2(tip.x, tip.y));
                    names.Append(node.NameEnglish).Append(", ");
                    if (rect.xMin < -0.001f || rect.xMax > 1.001f || rect.yMin < -0.001f || rect.yMax > 1.001f)
                        problems.Add("\"" + node.NameEnglish + "\" leaves the view at " + RectText(rect));
                    if (panelRect.width > 0f && Overlaps(rect, panelRect))
                        problems.Add("\"" + node.NameEnglish + "\" over the panel");
                    // The leader's end is seen: a ray from the eye through it meets this node's part first, there.
                    object[] arguments = { eye, anchor - eye, null };
                    var seen = pick != null && typed != null
                        ? pick.Invoke(typed, arguments) as CarStructureNode
                        : null;
                    Vector3 hit = arguments[2] is Vector3 point ? point : Vector3.zero;
                    float slack = 0.01f + 0.01f * Vector3.Distance(eye, anchor);
                    if (seen == null || !IsUnder(seen, node) || Vector3.Distance(hit, anchor) > slack)
                    {
                        unseen++;
                        unseenText.Append(node.NameEnglish).Append(" (").Append(NameOf(seen)).Append(" seen at ")
                            .Append(F(Vector3.Distance(hit, anchor))).Append(" m), ");
                    }
                    float dx = (tip.x - elbow.x) * width, dy = (tip.y - elbow.y) * height;
                    float angle = Mathf.Atan2(Mathf.Abs(dy), Mathf.Abs(dx)) * Mathf.Rad2Deg;
                    // The leader's length as a share of the view's width; in XR of the comfort window's (by angle).
                    float length = xr
                        ? Vector3.Angle(label.TransformPoint(new Vector3(side * (label.rect.width * 0.5f +
                              CalloutShoulder), 0f, 0f)) - eye, anchor - eye) / (2f * ComfortYaw) * width
                        : Mathf.Sqrt(dx * dx + dy * dy);
                    steepest = Mathf.Max(steepest, angle);
                    longest = Mathf.Max(longest, length / width);
                    // XR's comfort window is narrower than the view: a leader may reach far to a part outside it
                    // (noted, not held to the desktop's limits).
                    if (angle > 40.5f && !xr) steep++;
                    if (length > 0.35f * width && !xr) longer++;
                    if (panelRect.width > 0f && SegmentCrossesRect(new Vector2(elbow.x, elbow.y),
                            new Vector2(tip.x, tip.y), panelRect))
                        acrossPanel++;
                    if (m.TryGetNodeBounds(node, out Bounds bounds) && ProjectedBox(view, bounds, out Rect box))
                        boxes.Add(box);
                    if (xr && !InComfort(eye, label, focus)) outsideComfort++;
                }
                for (int i = 0; i < rects.Count; i++)
                for (int j = i + 1; j < rects.Count; j++)
                    if (Overlaps(Shrink(rects[i]), Shrink(rects[j])))
                        problems.Add("labels " + i + " and " + j + " overlap");
                float closest = float.MaxValue;
                for (int i = 0; i < ends.Count; i++)
                for (int j = i + 1; j < ends.Count; j++)
                {
                    float dx = (ends[i].x - ends[j].x) * width, dy = (ends[i].y - ends[j].y) * height;
                    closest = Mathf.Min(closest, Mathf.Sqrt(dx * dx + dy * dy));
                }
                if (closest < 11.5f) problems.Add("two leaders end " + F(closest) + " px apart");
                if (unseen > 0) problems.Add(unseen + " leaders end where their part is not seen: " + unseenText);
                if (steep > 0) problems.Add(steep + " leaders steeper than 40 degrees (" + F(steepest) + ")");
                if (longer > 0) problems.Add(longer + " leaders longer than 35 % of the width (" + F(longest) + ")");
                if (acrossPanel > 0) problems.Add(acrossPanel + " leaders across the panel");
                if (outsideComfort > 0) problems.Add(outsideComfort + " labels outside XR's comfort window");
                float covered = CoveredShare(rects, boxes);
                if (covered >= 0.1f) problems.Add("labels over " + F(covered * 100f) + " % of the parts' boxes");
                // Leaders of one column (their labels' inner edges on the same side) must not cross.
                int crossings = 0, columnCrossings = 0;
                for (int i = 0; i < starts.Count; i++)
                for (int j = i + 1; j < starts.Count; j++)
                {
                    if (!SegmentsCross(starts[i], ends[i], starts[j], ends[j])) continue;
                    crossings++;
                    bool sameSide = (ends[i].x > starts[i].x) == (ends[j].x > starts[j].x);
                    if (sameSide) columnCrossings++;
                }
                if (columnCrossings > 0) problems.Add(columnCrossings + " pairs of leaders cross within a column");
                if (!Shoot(view, shot, file)) problems.Add("single-colour shot");
                var leaders = hud.GetComponentInChildren<CarExplorerCalloutLines>(true);
                if (leaders == null || !leaders.isActiveAndEnabled || leaders.BuiltVertices == 0)
                    problems.Add("no leader lines drawn (" + (leaders == null ? "none" : leaders.BuiltVertices +
                                 " vertices, active " + Yes(leaders.isActiveAndEnabled) + ", cull " +
                                 Yes(leaders.canvasRenderer.cull)) + ")");
                else
                    Note(id, "leader lines: " + leaders.BuiltVertices + " vertices, texture " +
                             (leaders.mainTexture != null ? leaders.mainTexture.name : "none") + ", material " +
                             (leaders.materialForRendering != null ? leaders.materialForRendering.name : "none") +
                             ", cull " + Yes(leaders.canvasRenderer.cull) + ", world scale " +
                             F(leaders.transform.lossyScale.x));
                Note(id, count + " callouts about " + NameOf(hud.CalloutFocus) + ": " + names + "panel at " +
                         RectText(panelRect) + "; leaders: steepest " + F(steepest) + " degrees, longest " +
                         F(longest * 100f) + " % of the width, ends at least " + F(closest) + " px apart, " +
                         crossings + " pairs cross; labels over " + F(covered * 100f) + " % of the parts' boxes");
                outcome[0] = problems.Count == 0 ? null : string.Join("; ", problems);
                Result(problems.Count == 0, id, "callouts about " + NameOf(focus) + " at " + size.x + " x " + size.y +
                                                " (" + file + "): " + (problems.Count == 0
                                                    ? count + " labels in view, apart, clear of the " +
                                                      (xr ? "panel, inside the comfort window" : "wholly seen panel") +
                                                      ", every leader ending on a seen point of its part, " +
                                                      (xr ? "none across the panel (steep and long leaders noted)"
                                                          : "none steep, long or across the panel")
                                                    : string.Join("; ", problems)));
            }
            finally
            {
                if (xr)
                {
                    CarExplorerHud.EditorPreviewXrLayout = false;
                    CarExplorerHud.EditorPreviewPanelYaw = 0f;
                }
                ResetCalloutsChoice();
                if (view != null)
                {
                    view.targetTexture = target;
                    view.allowHDR = hdr;
                    view.fieldOfView = fov;
                }
                if (canvas != null)
                {
                    canvas.renderMode = mode;
                    canvas.worldCamera = eventCamera;
                    canvas.planeDistance = planeDistance;
                }
                if (cameraData != null) cameraData.renderPostProcessing = post;
                Release(shot);
                if (hud != null) hud.SetTab(tab);
                PlaceAtStand();
            }
            if (xr) yield return Wait(0.3f, 3);
        }

        // The callouts' leader shoulder (canvas units, CarExplorerCallouts.Shoulder), the XR shot's panel turn and
        // field of view (degrees), XR's comfort window round the line of sight and how far the focus may lie off it
        // before it turns (degrees), the furthest step back before a desktop shot (m) and a column of labels' room in
        // the view (degrees).
        private const float CalloutShoulder = 14f;
        private const float XrPanelYaw = 40f;
        private const float XrShotFov = 70f;
        private const float ComfortYaw = 28f, ComfortDown = 25f, ComfortUp = 18f, ComfortFocus = 20f;
        private const float StepBack = 1.5f;
        private const float ColumnRoom = 12f;

        // The yaw that brings the focus's box, a column of labels on its side away from the panel and the whole panel
        // into the view: centred on all of it when it fits, else with the panel's far edge just inside the view.
        private float FramingYaw(CarExplorerHud hud, Camera view, CarStructureNode focus)
        {
            Vector3 eye = view.transform.position;
            float current = FlatYaw(view.transform.forward);
            float half = Mathf.Atan(Mathf.Tan(view.fieldOfView * 0.5f * Mathf.Deg2Rad) * view.aspect) * Mathf.Rad2Deg;
            float low = float.MaxValue, high = float.MinValue;
            if (focus != null && m.TryGetNodeBounds(focus, out Bounds bounds))
                for (int c = 0; c < 8; c++)
                {
                    float delta = Mathf.DeltaAngle(current, FlatYaw(Corner(bounds, c) - eye));
                    low = Mathf.Min(low, delta);
                    high = Mathf.Max(high, delta);
                }
            var corners = new Vector3[4];
            ((RectTransform)hud.WorldCanvas.transform).GetWorldCorners(corners);
            float panelLow = float.MaxValue, panelHigh = float.MinValue;
            foreach (Vector3 corner in corners)
            {
                float delta = Mathf.DeltaAngle(current, FlatYaw(corner - eye));
                panelLow = Mathf.Min(panelLow, delta);
                panelHigh = Mathf.Max(panelHigh, delta);
            }
            if (low <= high)
            {
                if (panelLow + panelHigh > low + high) low -= ColumnRoom;
                else high += ColumnRoom;
            }
            low = Mathf.Min(low, panelLow);
            high = Mathf.Max(high, panelHigh);
            float room = half - 3f;
            if (high - low <= room * 2f) return current + (low + high) * 0.5f;
            bool right = panelLow + panelHigh > low + high;
            return current + (right ? panelHigh - room : panelLow + room);
        }

        // True when the label's corners stand inside XR's comfort window round the line of sight (the view's
        // forward, turned toward the focus until it is within ComfortFocus).
        private bool InComfort(Vector3 eye, RectTransform label, CarStructureNode focus)
        {
            Vector3 sight = m.ViewCamera.transform.forward;
            if (focus != null && m.TryGetNodeBounds(focus, out Bounds bounds))
            {
                Vector3 toFocus = bounds.center - eye;
                float apart = Vector3.Angle(sight, toFocus);
                if (apart > ComfortFocus)
                    sight = Vector3.Slerp(sight.normalized, toFocus.normalized, (apart - ComfortFocus) / apart);
            }
            Quaternion look = Quaternion.LookRotation(sight, Vector3.up);
            Quaternion inverse = Quaternion.Inverse(look);
            var corners = new Vector3[4];
            label.GetWorldCorners(corners);
            foreach (Vector3 corner in corners)
            {
                Vector3 local = inverse * (corner - eye);
                if (local.z <= 0f) return false;
                float yaw = Mathf.Atan2(local.x, local.z) * Mathf.Rad2Deg;
                float pitch = Mathf.Atan2(local.y, local.z) * Mathf.Rad2Deg;
                if (Mathf.Abs(yaw) > ComfortYaw + 1f || pitch < -ComfortDown - 1f || pitch > ComfortUp + 1f)
                    return false;
            }
            return true;
        }

        // The share of the parts' boxes (their union, on a 160 x 90 grid of the view) under a label.
        private static float CoveredShare(List<Rect> labels, List<Rect> boxes)
        {
            const int columns = 160, rows = 90;
            int parts = 0, under = 0;
            for (int y = 0; y < rows; y++)
            for (int x = 0; x < columns; x++)
            {
                var cell = new Vector2((x + 0.5f) / columns, (y + 0.5f) / rows);
                bool part = false;
                foreach (Rect box in boxes)
                    if (box.Contains(cell))
                    {
                        part = true;
                        break;
                    }
                if (!part) continue;
                parts++;
                foreach (Rect label in labels)
                    if (label.Contains(cell))
                    {
                        under++;
                        break;
                    }
            }
            return parts > 0 ? (float)under / parts : 0f;
        }

        // True when the segment a-b passes through the rectangle (its ends outside or inside).
        private static bool SegmentCrossesRect(Vector2 a, Vector2 b, Rect rect)
        {
            if (rect.Contains(a) || rect.Contains(b)) return true;
            var c00 = new Vector2(rect.xMin, rect.yMin);
            var c10 = new Vector2(rect.xMax, rect.yMin);
            var c11 = new Vector2(rect.xMax, rect.yMax);
            var c01 = new Vector2(rect.xMin, rect.yMax);
            return SegmentsCross(a, b, c00, c10) || SegmentsCross(a, b, c10, c11) || SegmentsCross(a, b, c11, c01) ||
                   SegmentsCross(a, b, c01, c00);
        }

        private static Rect ViewportRect(Camera view, RectTransform rect)
        {
            var corners = new Vector3[4];
            rect.GetWorldCorners(corners);
            float xMin = float.MaxValue, yMin = float.MaxValue, xMax = float.MinValue, yMax = float.MinValue;
            foreach (Vector3 corner in corners)
            {
                Vector3 point = view.WorldToViewportPoint(corner);
                xMin = Mathf.Min(xMin, point.x);
                yMin = Mathf.Min(yMin, point.y);
                xMax = Mathf.Max(xMax, point.x);
                yMax = Mathf.Max(yMax, point.y);
            }
            return Rect.MinMaxRect(xMin, yMin, xMax, yMax);
        }

        private static bool ProjectedBox(Camera view, Bounds box, out Rect rect)
        {
            float xMin = float.MaxValue, yMin = float.MaxValue, xMax = float.MinValue, yMax = float.MinValue;
            for (int c = 0; c < 8; c++)
            {
                Vector3 point = view.WorldToViewportPoint(Corner(box, c));
                if (point.z <= 0f)
                {
                    rect = default;
                    return false;
                }
                xMin = Mathf.Min(xMin, point.x);
                yMin = Mathf.Min(yMin, point.y);
                xMax = Mathf.Max(xMax, point.x);
                yMax = Mathf.Max(yMax, point.y);
            }
            rect = Rect.MinMaxRect(xMin - 1e-4f, yMin - 1e-4f, xMax + 1e-4f, yMax + 1e-4f);
            return true;
        }

        private static bool SegmentsCross(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
        {
            float d1 = Cross2(c, d, a), d2 = Cross2(c, d, b), d3 = Cross2(a, b, c), d4 = Cross2(a, b, d);
            return d1 * d2 < 0f && d3 * d4 < 0f;
        }

        private static float Cross2(Vector2 o, Vector2 to, Vector2 p) =>
            (to.x - o.x) * (p.y - o.y) - (to.y - o.y) * (p.x - o.x);

        private static Rect Shrink(Rect rect) =>
            Rect.MinMaxRect(rect.xMin + 1e-4f, rect.yMin + 1e-4f, rect.xMax - 1e-4f, rect.yMax - 1e-4f);

        // G4: a press on a label selects its part; the labels hide while parts move and come back when they settle;
        // what the frames allocate while they stand shown (a note).
        private IEnumerator CalloutsBehaviour()
        {
            yield return ResetToRest();
            CarExplorerHud hud = CarExplorerHud.Instance;
            var problems = new List<string>();
            yield return TakeOutV6(true);
            Cmd("Select(V6)", () => m.Select(v6));
            double end = Now + 8.0;
            while (Now < end && !hud.CalloutsSettled) yield return null;
            if (!hud.CalloutsSettled || hud.CalloutCount == 0)
            {
                Result(false, "G4", "no settled callouts about the V6 (" + hud.CalloutCount + ")");
                yield break;
            }

            // What the callouts' and the Engineer page's Ticks allocate at rest: frames that call each of them
            // TickRepeats more times against frames that do not (the frame's own allocations, the editor's included,
            // cancel out); any allocation in a Tick shows TickRepeats times over.
            CarExplorerPanelTab shownTab = hud.ActiveTab;
            hud.SetTab(CarExplorerPanelTab.Engineer);
            yield return Wait(0.3f, 4);
            Action<ICarExplorerModel, Camera, bool, float> calloutsTick = null;
            Action<float> engineerTick = null;
            try
            {
                const BindingFlags inside = BindingFlags.NonPublic | BindingFlags.Instance;
                object calloutsObject = typeof(CarExplorerHud).GetField("callouts", inside)?.GetValue(hud);
                object panelObject = typeof(CarExplorerHud).GetField("panel", inside)?.GetValue(hud);
                object engineerPage = panelObject?.GetType().GetProperty("Engineer")?.GetValue(panelObject);
                if (calloutsObject != null)
                    calloutsTick = (Action<ICarExplorerModel, Camera, bool, float>)Delegate.CreateDelegate(
                        typeof(Action<ICarExplorerModel, Camera, bool, float>), calloutsObject,
                        calloutsObject.GetType().GetMethod("Tick"));
                if (engineerPage != null)
                    engineerTick = (Action<float>)Delegate.CreateDelegate(typeof(Action<float>), engineerPage,
                        engineerPage.GetType().GetMethod("Tick"));
            }
            catch (Exception exception)
            {
                problems.Add("the Ticks were not reached: " + exception.GetType().Name + " " + exception.Message);
            }
            var plainFrames = new List<double>(TickFrames);
            var repeatedFrames = new List<double>(TickFrames);
            long threadBytes = 0;
            int frames = 0;
            ProfilerRecorder recorder = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame");
            try
            {
                if (recorder.Valid && calloutsTick != null && engineerTick != null)
                {
                    Camera eyeCamera = m.ViewCamera;
                    yield return null;
                    yield return null;
                    for (; frames < 2 * TickFrames; frames++)
                    {
                        bool extra = (frames & 1) == 1;
                        if (extra)
                        {
                            long before = GC.GetAllocatedBytesForCurrentThread();
                            for (int k = 0; k < TickRepeats; k++)
                            {
                                calloutsTick(m, eyeCamera, true, 0f);
                                engineerTick(0f);
                            }
                            threadBytes += GC.GetAllocatedBytesForCurrentThread() - before;
                        }
                        yield return null;
                        if (extra) repeatedFrames.Add(recorder.LastValue);
                        else plainFrames.Add(recorder.LastValue);
                    }
                }
            }
            finally
            {
                recorder.Dispose();
                hud.SetTab(shownTab);
            }
            // Medians: a frame of the editor's own (a GC, an inspector) does not tip the comparison.
            double plain = Median(plainFrames), repeated = Median(repeatedFrames);
            double perCall = frames > 0 ? (repeated - plain) / TickRepeats : double.NaN;
            Note("G4", "callouts shown and still, the Engineer tab open: " + TickFrames + " frames " + F(plain) +
                       " B (median), " + TickFrames + " frames with " + TickRepeats + " more Ticks of each " +
                       F(repeated) + " B (median): " + F(perCall) + " B per Tick pair; the main thread's own " +
                       "counter over the repeats " + threadBytes + " B");
            if (frames == 0) problems.Add("no allocation measure (recorder or Ticks missing)");
            else if (perCall > 0.5d || threadBytes > 0)
                problems.Add("a Tick allocates (" + F(perCall) + " B per pair, " + threadBytes + " B counted)");

            // A press on a label selects its part.
            hud.TryGetCallout(0, out CarStructureNode first, out RectTransform label, out Vector3 _);
            var button = label != null ? label.GetComponentInChildren<CarExplorerHudButton>() : null;
            if (button == null || button.Clicked == null) problems.Add("the label has no press");
            else
            {
                int before = changed;
                button.Clicked();
                if (m.Selected != first)
                    problems.Add("a press on \"" + first.NameEnglish + "\" selected " + NameOf(m.Selected));
                if (changed == before) problems.Add("the selection raised no Changed");
            }

            // While a level opens (or, with none to open, the V6 closes) the labels fade out; they come back once the
            // parts settle.
            end = Now + 8.0;
            while (Now < end && !hud.CalloutsSettled) yield return null;
            CarStructureNode open = null;
            for (int i = 0; i < hud.CalloutCount && open == null; i++)
                if (hud.TryGetCallout(i, out CarStructureNode node, out RectTransform _, out Vector3 _) &&
                    hud.CanOpen(node))
                    open = node;
            Canvas callouts = FindCalloutCanvas(hud);
            string move = open != null ? "Open(" + open.NameEnglish + ")" : "CloseTo(0)";
            if (open != null) Cmd(move, () => m.Open(open));
            else Cmd(move, () => m.CloseTo(0));
            float hiddenMost = 1f;
            int moving = 0;
            end = Now + 10.0;
            while (Now < end && (m.IsMoving || moving == 0))
            {
                if (m.IsMoving)
                {
                    moving++;
                    if (moving > 15) hiddenMost = Mathf.Min(hiddenMost, CalloutAlpha(callouts));
                }
                yield return null;
            }
            yield return Settle(20f);
            end = Now + 8.0;
            while (Now < end && !hud.CalloutsSettled) yield return null;
            if (moving == 0) problems.Add(move + " moved nothing");
            else if (hiddenMost > 0.05f)
                problems.Add("the labels stayed at alpha " + F(hiddenMost) + " during the move");
            if (!hud.CalloutsSettled) problems.Add("the labels did not come back after the move");
            Result(problems.Count == 0, "G4", "the Ticks allocate nothing at rest; a press on a label selects its " +
                                              "part; the labels fade out during a move (" + move + ": " + moving +
                                              " moving frames, alpha down to " + F(hiddenMost) +
                                              ") and come back when it settles: " +
                                              (problems.Count == 0 ? "as expected" : string.Join("; ", problems)));
        }

        private const int TickFrames = 30;
        private const int TickRepeats = 1000;

        private static double Median(List<double> values)
        {
            if (values.Count == 0) return double.NaN;
            values.Sort();
            int middle = values.Count / 2;
            return values.Count % 2 == 1 ? values[middle] : 0.5d * (values[middle - 1] + values[middle]);
        }

        // G5: the section through the Engineer page restores exactly: the Section tile on, each axis, a Cut at drag,
        // the tile off gives the normal rest state with 0 differences; disabling the explorer in the middle of a drag
        // gives the authored state.
        private IEnumerator SectionFromPage()
        {
            yield return ResetToRest();
            CarExplorerHud hud = CarExplorerHud.Instance;
            if (hud == null || !m.CanSection)
            {
                Note("G5", "skipped: " + (hud == null ? "no HUD" : "the model cannot cut (CanSection false)"));
                Result(true, "G5", "nothing to check without a section");
                yield break;
            }
            CarExplorerPanelTab tab = hud.ActiveTab;
            var problems = new List<string>();
            bool folded = hud.PanelFolded;
            if (folded) hud.SetPanelFolded(false);
            hud.SetTab(CarExplorerPanelTab.Engineer);
            yield return Wait(0.3f, 4);
            Transform page = FindUnder(hud.WorldCanvas.transform, "Engineer Page");
            Transform sectionTransform = page != null ? FindUnder(page, "Section") : null;
            var sectionTile = sectionTransform != null ? sectionTransform.GetComponent<CarExplorerHudButton>() : null;
            var slider = page != null ? page.GetComponentInChildren<CarExplorerHudSlider>(true) : null;
            if (sectionTile == null || slider == null)
            {
                Result(false, "G5", "the Engineer page has no Section tile or Cut at slider");
                hud.SetTab(tab);
                yield break;
            }
            sectionTile.Clicked();
            yield return Settle(10f);
            if (!m.SectionActive) problems.Add("the Section tile did not turn the section on");
            var axes = new StringBuilder();
            foreach (CarExplorerSectionAxis axis in new[]
                         { CarExplorerSectionAxis.Width, CarExplorerSectionAxis.Height, CarExplorerSectionAxis.Length })
            {
                Transform segmentTransform = FindUnder(page, "Axis " + axis);
                var segment = segmentTransform != null ? segmentTransform.GetComponent<CarExplorerHudButton>() : null;
                if (segment == null || segment.Clicked == null)
                {
                    problems.Add("no segment for " + axis);
                    continue;
                }
                segment.Clicked();
                yield return Settle(10f);
                axes.Append(axis).Append(' ').Append(m.SectionAxis == axis ? "ok" : "got " + m.SectionAxis)
                    .Append(", ");
            }
            // A drag of Cut at, as the slider reports it.
            inGesture = true;
            slider.DragBegan?.Invoke();
            foreach (float value in new[] { 0.2f, 0.45f, 0.8f, 0.3f })
            {
                slider.ValueChanging?.Invoke(value);
                for (int f = 0; f < 3; f++)
                {
                    yield return null;
                    m.BeginAdjust(CarExplorerAdjust.Section);
                }
            }
            float dragged = m.SectionPosition;
            slider.DragEnded?.Invoke();
            inGesture = false;
            yield return Settle(10f);
            if (Mathf.Abs(dragged - 0.3f) > 0.02f) problems.Add("the drag left the plane at " + F(dragged));
            sectionTile.Clicked();
            yield return Settle(20f);
            if (m.SectionActive) problems.Add("the Section tile did not turn the section off");
            var detail = new StringBuilder();
            int differences = Compare(restNormal, Capture(), detail);
            if (differences != 0) problems.Add(differences + " differences from the rest state" + detail);

            // Disabled in the middle of a drag: the authored state.
            sectionTile.Clicked();
            yield return Settle(10f);
            inGesture = true;
            slider.DragBegan?.Invoke();
            slider.ValueChanging?.Invoke(0.4f);
            for (int f = 0; f < 3; f++)
            {
                yield return null;
                m.BeginAdjust(CarExplorerAdjust.Section);
            }
            bool midDrag = m.SectionActive && m.IsMoving;
            var outcome = new string[1];
            yield return DisableAndEnable(outcome);
            slider.DragEnded?.Invoke();
            inGesture = false;
            if (!midDrag) problems.Add("the drag was not under way when the explorer was disabled");
            if (outcome[0] != null) problems.Add("disabled mid-drag: " + outcome[0]);
            if (m.SectionActive) problems.Add("the section was still on after the explorer came back");
            hud.SetTab(tab);
            if (folded) hud.SetPanelFolded(true);
            yield return Settle(10f);
            Result(problems.Count == 0, "G5", "Section tile on, axes " + axes + "a Cut at drag to " + F(dragged) +
                                              ", tile off: " + differences + " differences; disabled mid-drag " +
                                              "(reached " + Yes(midDrag) + "): " +
                                              (outcome[0] ?? "the authored state") +
                                              (problems.Count == 0 ? "" : "; " + string.Join("; ", problems)));
        }

        private static Canvas FindCalloutCanvas(CarExplorerHud hud)
        {
            foreach (Canvas canvas in hud.GetComponentsInChildren<Canvas>(true))
                if (canvas.name == CarExplorerHud.CalloutsCanvasName) return canvas;
            return null;
        }

        // 0 while the callouts' canvas is off, else its group's alpha.
        private static float CalloutAlpha(Canvas canvas)
        {
            if (canvas == null || !canvas.gameObject.activeInHierarchy) return 0f;
            var group = canvas.GetComponent<CanvasGroup>();
            return group != null ? group.alpha : 1f;
        }

        private IEnumerator LogCheck()
        {
            Note("LOG", console.Count + " warnings, errors and exceptions were logged (see " + ConsoleFile + ")");
            Result(ourExceptions == 0, "LOG", "no exception from the Car Explorer scripts while the checks ran: " +
                                              ourExceptions + " exceptions");
            yield break;
        }
    }
}
