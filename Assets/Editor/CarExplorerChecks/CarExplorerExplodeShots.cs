using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

/// <summary>
/// Screenshots of the Car Explorer's exploded showcase, to judge it by eye, with its numbers.
/// Menu: Aurelle > Checks > Car Explorer Explode Shots. Batch, with graphics and without -quit:
///   Unity -batchmode -projectPath PROJECT -executeMethod CarExplorerExplodeShots.Run
/// The run opens SampleScene, enters Play Mode on the desktop (an XR start falls back to the desktop first), waits for
/// the explorer, stands the visitor away from the car, hides the HUD's panels and renders the car with a temporary
/// camera (the view camera's settings, post-processing on, 1920 x 1080 filtered down from 3840 x 2160 with 4x MSAA,
/// without the UI layer) from three viewpoints
/// round the car (front-left 5.5 m away at 1.7 m, the right side 5 m away at 1.6 m, a high three-quarter rear 6 m away
/// at 3.2 m, each further back along its line where the car's box in that state, plus 10 %, would not fit the frame,
/// all looking at a point a little above the car's centre), from the visitor's own eye at their stand, and from
/// straight above (orthographic): at rest, at Expand 50 % (a held gesture, shot once the parts stop), half way through
/// the timed explode, and in the Exploded view after its timed move, with close-ups of the exploded front wheel from
/// 2.5 m, of the left door and the front wheel beside it, and of the engine bay from above the front (an eye 1.9 m over
/// the floor looking 35 degrees down).
/// Then the assembly sequence from that showcase (PlayAssembly(true)): every stage's start in game time with the
/// progress, the Changed events and the managed allocations per frame against the same frames at rest, shots well into
/// the fourth stage (front-left and the visitor's eye, the V6 coming down) and the sixth (front-left), and of the whole
/// car at its end, which must be the normal view with every transform and renderer exactly as recorded at the start
/// (PASS / FAIL). Meanwhile the sweep, in fixed steps of 1/30 s of game time: every moving part's mesh box (oriented, on
/// its transform) against every drawn part of another assembly, and where the boxes go more than 15 mm deeper into each
/// other than at rest, the meshes themselves (each one's convex hull against the other's surface, the smaller of the two
/// ways, so a part inside a hollow shell does not count); a pair that comes more than 15 mm deeper than at rest (parts
/// nested at rest may stay nested) is listed, worst first by pairs of assemblies (the target is none). The exploded
/// showcase is checked the same way standing still first (STILL), so the pairs met only on the way stand apart from
/// those the showcase itself holds. Then the disassembly
/// (PlayAssembly(false)) back to the showcase, swept the same way and shot in its glass stage, which must end in the
/// Exploded view at the full amount with every part where the timed explode put it; a sequence stopped half way through
/// its third stage (StopAssembly: the stages built stay, ExplodeAmount the share still apart), shot, and played on to
/// the whole car (PASS / FAIL again); Assemble from the whole car (the timed explode and a hold in the showcase first,
/// shot), stopped by a selection half way through its first stage, which it must finish and hold; and Play pressed with
/// the section on, and in the X-ray view with something isolated, which must start the sequence in the same frame.
/// With the render counters available, the visitor's view is counted at quality level 1 (batches, SetPass calls,
/// triangles) in the exploded view and in the fourth stage.
/// It writes explode_STATE_VIEW.png, explode_stats.txt (moved parts, largest offset, lowest moved part above the floor,
/// parts sunk under their rest height or moved off the podium where the visitors walk, left and right pairs, the half
/// shafts' outer joints against their hubs, the doors' way out and their gap from the body frame, every assembly's move,
/// the keep-outs round the car, the sequence's timings, sweeps and checks) and explode_tree.txt (every node's rest box and
/// move in the car's axes) to $AAC_OUT (default: AAC_Out in the project folder). Last, ResetAll: every transform under
/// the car must be back in the pose recorded at the start, and every renderer in its state (PASS / FAIL). A batch run
/// exits with 0 when every check passed, else 1; the whole run is limited to 15 minutes.
/// RunFixedAngles shoots only fixed world-space angles (see there); RunAmbientMotion checks the ambient motion at rest
/// (see there).
/// </summary>
public static class CarExplorerExplodeShots
{
    private const string MenuPath = "Aurelle/Checks/Car Explorer Explode Shots";
    private const string ScenePath = "Assets/Scenes/SampleScene.unity";
    private const string LogPrefix = "[Car Explorer Explode Shots] ";
    private const string StatsFile = "explode_stats.txt";
    private const string TreeFile = "explode_tree.txt";
    private const string KeyActive = "CarExplorerExplodeShots.Active";
    private const string KeyBatch = "CarExplorerExplodeShots.Batch";
    private const string KeyStart = "CarExplorerExplodeShots.Start";
    private const string KeyPhase = "CarExplorerExplodeShots.Phase";
    private const string KeyOutput = "CarExplorerExplodeShots.Output";
    private const string KeyExitCode = "CarExplorerExplodeShots.ExitCode";
    private const string KeyPlayAsked = "CarExplorerExplodeShots.PlayAsked";
    private const string KeyLeaveStart = "CarExplorerExplodeShots.LeaveStart";
    private const int PhaseEntering = 1;
    private const int PhaseRunning = 2;
    private const int PhaseLeaving = 3;
    private const float GlobalTimeout = 900f;
    private const float EnterPlayTimeout = 120f;
    private const float LeaveTimeout = 60f;
    private const int ShotWidth = 1920;
    private const int ShotHeight = 1080;
    // Every shot is rendered at twice its size with 4x MSAA (URP takes the MSAA count from the target), then resolved
    // and box-filtered 2:1 to ShotWidth x ShotHeight, so thin parts (wires, spokes, sill flanges) stay continuous.
    private const int Supersample = 2;
    private const int ShotMsaa = 4;
    private const int UiLayer = 5;
    // RunFixedAngles: only the fixed world-space angles (no sweeps, no sequences but the stage-4 capture).
    private const string KeyFixed = "CarExplorerExplodeShots.FixedOnly";
    private const string FixedStatsFile = "fixed_stats.txt";
    private const string FixedMenuPath = "Aurelle/Checks/Car Explorer Fixed Angles";
    // RunAmbientMotion: only the ambient motion at rest (the rims' sweep, the posters' drift), paused and running.
    private const string KeyAmbient = "CarExplorerExplodeShots.AmbientOnly";
    // The rim spots' local poses in the scene as opened in the editor (the authored transforms), recorded before Play.
    private const string KeyAuthoredRims = "CarExplorerExplodeShots.AuthoredRims";
    private const string AmbientStatsFile = "ambient_stats.txt";
    private const string AmbientMenuPath = "Aurelle/Checks/Car Explorer Ambient Motion";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // Play Mode reloads the script domain, so the run's state on the way in and out lives in SessionState.
    private static Shots runner;
    private static float lastPlayAsk = -100f;
    private static bool leaveAsked;

    // ------------------------------------------------------------------ entry points

    [MenuItem(MenuPath, false, 501)]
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

    [MenuItem(FixedMenuPath, false, 502)]
    private static void RunFixedFromMenu()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        {
            Debug.LogWarning(LogPrefix + "Leave Play Mode first; the shots start from the editor.");
            return;
        }
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        Begin(false, true);
    }

    [MenuItem(AmbientMenuPath, false, 503)]
    private static void RunAmbientFromMenu()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        {
            Debug.LogWarning(LogPrefix + "Leave Play Mode first; the shots start from the editor.");
            return;
        }
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        Begin(false, false, true);
    }

    /// <summary>
    /// Batch entry point: -executeMethod CarExplorerExplodeShots.Run (with graphics, without -quit). Ends the editor
    /// with exit code 0 when the car came back exactly to rest, else 1. Outside batch mode it runs like the menu item.
    /// </summary>
    public static void Run()
    {
        Begin(Application.isBatchMode);
    }

    /// <summary>
    /// Batch entry point for the fixed before / after angles: -executeMethod CarExplorerExplodeShots.RunFixedAngles.
    /// The same start as Run (rest recorded, the visitor stood away, the HUD hidden), then only fixed world-space
    /// poses with their own field of view, no auto-framing: rest (A1-A8), X-ray (A1, A5, A7), exploded (A1-A7) and
    /// 1.6 s into the fourth assembly stage from the showcase (A1, A3), each as fixed_STATE_ANGLE.png, with
    /// fixed_stats.txt (quality level, view and the four rig lights' intensities per state). Ambient motion is
    /// paused, and the street outside the glass stands still (its traffic, pedestrians, cyclists and signals switched
    /// off in the run's first frame), so two runs on the same tree give the same images. Ends with ResetAll and the
    /// rest comparison (exit code 0 when the car came back exactly to rest).
    /// </summary>
    public static void RunFixedAngles()
    {
        Begin(Application.isBatchMode, true);
    }

    /// <summary>
    /// Batch entry point for the ambient motion at rest: -executeMethod CarExplorerExplodeShots.RunAmbientMotion. The
    /// same start as Run, then, in fixed steps of 1/30 s of game time: paused, the rim spots must stand exactly on
    /// their authored local transforms (recorded in the editor before Play) and no poster may carry a property block;
    /// running, the rims swing (their yaw round the pivot, measured) and exactly the three posters carry one; the desktop
    /// spawn view (A7) is shot 6.5 s and 19.5 s after the start (the swing at +28 and -28 degrees, 13 s apart: the
    /// paint's highlights must have moved: a mean absolute difference of at least 2/255 over the hero car's box on the
    /// screen), the posters with them (all three, and the middle one close up); paused again, everything must be back
    /// exactly (rims, property blocks, and the A7 shot equal to the first paused one within 1/255 over the hero car's
    /// box: the street traffic outside the glass moves on). The managed allocations per frame paused and running are
    /// noted. Writes ambient_*.png and ambient_stats.txt; ends with ResetAll and the rest comparison (exit code 0 when
    /// every check passed).
    /// </summary>
    public static void RunAmbientMotion()
    {
        Begin(Application.isBatchMode, false, true);
    }

    private static void Begin(bool exitWhenDone, bool fixedOnly = false, bool ambientOnly = false)
    {
        try
        {
            string output = Environment.GetEnvironmentVariable("AAC_OUT");
            if (string.IsNullOrEmpty(output))
                output = Path.Combine(Path.GetDirectoryName(Application.dataPath), "AAC_Out");
            output = Path.GetFullPath(output);
            Directory.CreateDirectory(output);
            SessionState.SetBool(KeyFixed, fixedOnly);
            SessionState.SetBool(KeyAmbient, ambientOnly && !fixedOnly);
            foreach (string old in Directory.GetFiles(output,
                         fixedOnly ? "fixed_*.png" : ambientOnly ? "ambient_*.png" : "explode_*.png"))
                File.Delete(old);
            SessionState.SetString(KeyOutput, output);
            SessionState.SetBool(KeyBatch, exitWhenDone);
            SessionState.SetFloat(KeyStart, (float)EditorApplication.timeSinceStartup);
            File.WriteAllText(StatsPath, (fixedOnly ? "# Car Explorer fixed angles, " :
                                          ambientOnly ? "# Car Explorer ambient motion, " :
                                          "# Car Explorer explode shots, ") +
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv) + ", Unity " + Application.unityVersion + ", " +
                ScenePath + "\n");
            Scene active = SceneManager.GetActiveScene();
            if (active.path != ScenePath || active.isDirty)
                EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            SessionState.SetString(KeyAuthoredRims, AmbientOnly ? AuthoredRims() : "");
            // A batch run measures the scripts it started with: files that change on disk meanwhile are not imported,
            // so no compile can start on the way into Play Mode.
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

    // ------------------------------------------------------------------ run phases

    private static string Output =>
        SessionState.GetString(KeyOutput, Path.Combine(Path.GetDirectoryName(Application.dataPath), "AAC_Out"));
    private static bool FixedOnly => SessionState.GetBool(KeyFixed, false);
    private static bool AmbientOnly => SessionState.GetBool(KeyAmbient, false);
    private static string StatsPath =>
        Path.Combine(Output, FixedOnly ? FixedStatsFile : AmbientOnly ? AmbientStatsFile : StatsFile);

    // The rim spots' names (a contract with the lighting setup and the ambient motion).
    private static readonly string[] RimNames = { "Showroom Rim Spot", "Showroom Rim Spot Right" };

    // "name=x,y,z,qx,qy,qz,qw" (round-trip floats) per rim, '|' between, "name=missing" where the scene has none.
    private static string AuthoredRims()
    {
        GameObject rig = GameObject.Find("Showroom Lighting");
        var text = new StringBuilder();
        foreach (string name in RimNames)
        {
            if (text.Length > 0) text.Append('|');
            text.Append(name).Append('=');
            Transform rim = rig != null ? rig.transform.Find(name) : null;
            if (rim == null)
            {
                text.Append("missing");
                continue;
            }
            Vector3 p = rim.localPosition;
            Quaternion q = rim.localRotation;
            float[] values = { p.x, p.y, p.z, q.x, q.y, q.z, q.w };
            for (int i = 0; i < values.Length; i++)
                text.Append(i > 0 ? "," : "").Append(values[i].ToString("R", Inv));
        }
        return text.ToString();
    }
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
                TryWrite("FAIL global timeout: the run took more than " + F(GlobalTimeout) + " s");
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
            // Scripts edited meanwhile are not picked up, and a compile already under way does not reload the domain
            // (a reload would drop the runner); the editor exits at the end.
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
            try
            {
                finished.Dispose();
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
            }
        }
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

    // ------------------------------------------------------------------ output

    private static void WriteLine(string text)
    {
        text = Clean(text);
        File.AppendAllText(StatsPath, text + "\n");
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

    private static string Clean(string text) =>
        text == null ? string.Empty : text.Replace('\r', ' ').Replace('\n', ' ');

    private static string F(float value) => value.ToString("0.###", Inv);

    // ------------------------------------------------------------------ the shots

    // One iterator advanced once per Play Mode frame; an iterator it yields runs first (a nested wait).
    private sealed class Shots : IDisposable
    {
        private readonly Stack<IEnumerator> stack = new Stack<IEnumerator>();
        private int lastFrame = -1;

        private ICarExplorerModel m;
        private CarExplorerController controller;
        private Transform carRoot;
        private DesktopWalkthroughController walk;
        private Camera shotCamera;
        // target: twice the shot's size with MSAA, rendered into; small: the shot's size, resolved into and read.
        private RenderTexture target, small;
        private Behaviour hud;
        private bool hudHidden;
        private readonly List<Canvas> hiddenCanvases = new List<Canvas>();

        private Vector3 carCenter, carForward = Vector3.forward, carRight = Vector3.right;
        private Bounds carBounds;
        private float floorTop;

        // The car's transforms and renderers as found at rest (the comparison at the end), the ones that change by
        // themselves at rest (left out), and the part transforms (those with a renderer) with their rest positions.
        private Transform[] transforms;
        private Vector3[] restPositions, restScales;
        private Quaternion[] restRotations;
        private bool[] restActive, noise;
        private Renderer[] renderers;
        private bool[] restEnabled;
        private Material[][] restMaterials;
        private readonly List<Transform> partTransforms = new List<Transform>();
        private readonly List<Vector3> partRest = new List<Vector3>();
        private readonly List<Renderer[]> partRenderers = new List<Renderer[]>();
        private readonly List<Bounds[]> partRestBounds = new List<Bounds[]>();
        private float restLowest = float.PositiveInfinity;
        private readonly Dictionary<CarStructureNode, Bounds> restNodeBounds = new Dictionary<CarStructureNode, Bounds>();
        private readonly List<CarStructureNode> nodes = new List<CarStructureNode>();
        private readonly Vector3[] viewDirections = new Vector3[3];
        private readonly float[] viewDistances = { 5.5f, 5f, 6f };
        private readonly float[] viewHeights = { 1.7f, 1.6f, 3.2f };
        private readonly string[] viewNames = { "front-left", "right", "rear-high" };
        private int shots;
        // The sequences' checks (a FAIL turns it false), the Changed events counted while they run.
        private bool sequencesPassed = true;
        private int changes;
        // Where the visitor stands (their eye is shot from too), and the podium seen from above (the layout keeps what
        // stands under 2 m PodiumInset inside its edge).
        private bool hasStand;
        private Vector3 standPoint;
        private bool hasPodium;
        private Vector2 podiumCenter;
        private float podiumRadius;
        private const float PodiumInset = 0.2f;
        private const float Overhead = 2f;
        private const float EyeHeight = 1.6f;
        // The sequence's shots and counts come this far into their stage (game time, seconds): the powertrain's V6 is
        // then coming down, the body's doors coming in.
        private const double ShotInto = 1.6;

        public bool Done { get; private set; }
        public bool Passed { get; private set; }

        public Shots()
        {
            stack.Push(Run());
        }

        private static double Now => Time.realtimeSinceStartupAsDouble;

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
            while (stack.Count > 0)
                (stack.Pop() as IDisposable)?.Dispose();
            ShowHud();
            if (shotCamera != null) shotCamera.targetTexture = null;
            ReleaseTarget(target);
            ReleaseTarget(small);
            target = small = null;
            if (shotCamera != null) Discard(shotCamera.gameObject);
            if (sweepRoot != null) Discard(sweepRoot);
            Time.captureDeltaTime = 0f;
            AurelleAmbientMotion.Paused = false;
            foreach (Behaviour item in frozen)
                if (item != null)
                    item.enabled = true;
            frozen.Clear();
        }

        // The street's movers (traffic, pedestrians, cyclists) and its signals, switched off in the run's first frame:
        // they stand where the scene's start put them, so a shot does not depend on where the traffic happens to be
        // when it is taken (a bus passing the glass in one run and not in the next). Switched on again at the end.
        private readonly List<Behaviour> frozen = new List<Behaviour>();

        private void FreezeStreet()
        {
            Freeze(Object.FindObjectsByType<ExteriorTrafficCarAgent>(FindObjectsSortMode.None));
            Freeze(Object.FindObjectsByType<ExteriorPedestrianAgent>(FindObjectsSortMode.None));
            Freeze(Object.FindObjectsByType<ExteriorCyclistAgent>(FindObjectsSortMode.None));
            Freeze(Object.FindObjectsByType<ExteriorTrafficSignal>(FindObjectsSortMode.None));
            WriteLine("the street stands still for the shots: " + frozen.Count + " movers and signals switched off " +
                      "in frame " + Time.frameCount + " at " + F(Time.time) + " s of game time");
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

        private static void ReleaseTarget(RenderTexture texture)
        {
            if (texture == null) return;
            if (RenderTexture.active == texture) RenderTexture.active = null;
            texture.Release();
            Discard(texture);
        }

        private static void Discard(Object item)
        {
            if (item == null) return;
            if (Application.isPlaying) Object.Destroy(item);
            else Object.DestroyImmediate(item);
        }

        // -------------------------------------------------------------- the run

        private IEnumerator Run()
        {
            // The rims' sweep and the posters' drift stand still at their authored state: the shots are repeatable.
            AurelleAmbientMotion.Paused = true;
            // The fixed angles and the ambient check: the street outside the glass stands still too.
            if (FixedOnly || AmbientOnly) FreezeStreet();
            double end = Now + 90.0;
            while (Now < end && (CarExplorerModels.Current == null || CarExplorerModels.Current.Root == null))
                yield return null;
            m = CarExplorerModels.Current;
            if (m == null || m.Root == null)
            {
                WriteLine("FAIL no Car Explorer with a structure tree registered within 90 s");
                yield break;
            }
            controller = m as CarExplorerController;
            // An XR start without a headset falls back to the desktop after a few seconds.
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
                WriteLine("FAIL the view did not settle on a desktop camera within 45 s");
                yield break;
            }
            GameObject car = GameObject.Find("CarConcept");
            if (car == null)
            {
                WriteLine("FAIL CarConcept was not found");
                yield break;
            }
            carRoot = car.transform;
            walk = m.ViewCamera.GetComponent<DesktopWalkthroughController>();
            end = Now + 5.0;
            while (walk != null && walk.Body == null && Now < end) yield return null;

            m.EndAdjust();
            m.DismissGreeting();
            if (m.Uzbek) m.SetLanguage(false);
            m.ResetAll();
            yield return Settle(30f);

            // The car's frame: its box with the inner content (drawn in the X-ray view), every node's rest box there.
            CollectNodes(m.Root);
            m.SetView(CarExplorerView.XRay);
            yield return Settle(20f);
            foreach (CarStructureNode node in nodes)
                if (m.TryGetNodeBounds(node, out Bounds bounds))
                    restNodeBounds[node] = bounds;
            if (!restNodeBounds.TryGetValue(m.Root, out carBounds))
            {
                WriteLine("FAIL the vehicle has no bounds in the X-ray view");
                yield break;
            }
            m.SetView(CarExplorerView.Normal);
            yield return Settle(20f);
            MeasureCar();
            StandAway();
            yield return Settle(10f);
            yield return Wait(0.3f, 10);

            Record();
            PrepareSweep();
            yield return Wait(0.5f, 30);
            MarkNoise();
            WriteLine("car " + F(carBounds.size.x) + " x " + F(carBounds.size.y) + " x " + F(carBounds.size.z) +
                      " m (world), floor top " + F(floorTop) + " m, " + partTransforms.Count + " part transforms, " +
                      nodes.Count + " nodes");

            HideHud();
            MakeCamera();
            if (FixedOnly || AmbientOnly)
            {
                yield return FixedOnly ? FixedAngles() : AmbientMotion();
                ShowHud();
                m.ResetAll();
                yield return Settle(30f);
                yield return Wait(0.3f, 10);
                bool back = CompareRest("after ResetAll");
                WriteLine(shots + " shots written");
                Passed = back && sequencesPassed;
                yield break;
            }
            ShootViews("rest");

            // Expand 50 %: the gesture is held (BeginAdjust every frame) until the parts stop.
            m.BeginAdjust(CarExplorerAdjust.Expand);
            m.SetExplodeAmount(0.5f);
            yield return HoldUntilStill(12f);
            m.BeginAdjust(CarExplorerAdjust.Expand);
            WriteLine("Expand 50 %: view " + m.View + ", amount " + F(m.ExplodeAmount));
            ShootViews("expand50");
            WriteStats("expand50");
            m.EndAdjust();
            yield return Settle(20f);

            // The timed explode from rest: half way, then at rest at its end.
            m.ResetAll();
            yield return Settle(20f);
            m.SetView(CarExplorerView.Exploded);
            yield return Wait(0.75f, 5);
            Shoot("timed-half", 0);
            yield return Settle(20f);
            WriteLine("Exploded view: view " + m.View + ", amount " + F(m.ExplodeAmount) + ", moving " +
                      (m.IsMoving ? "yes" : "no"));
            ShootViews("exploded");
            ShootCloseUps();
            WriteStats("exploded");
            WriteTree();
            WriteKeepOuts();
            WriteRoofMaterials();
            WriteLine("NOTE exploded with X-ray: not shot, the views are exclusive (the exploded view draws the shell " +
                      "solid; T from it returns to the normal car)");

            // The assembly sequence: built from this showcase, taken apart again, stopped part way and played on.
            yield return Sequences();

            // Back to rest: every transform as recorded at the start.
            ShowHud();
            m.ResetAll();
            yield return Settle(30f);
            yield return Wait(0.3f, 10);
            bool restored = CompareRest("after ResetAll");
            WriteLine(shots + " shots written");
            Passed = restored && sequencesPassed;
        }

        private void CollectNodes(CarStructureNode node)
        {
            nodes.Add(node);
            foreach (CarStructureNode child in node.Children)
                CollectNodes(child);
        }

        // -------------------------------------------------------------- waiting

        private static IEnumerator Wait(float seconds, int frames)
        {
            double end = Now + seconds;
            int frame = Time.frameCount + frames;
            while (Now < end || Time.frameCount < frame) yield return null;
        }

        // Frames until nothing moves for three frames in a row.
        private IEnumerator Settle(float timeout)
        {
            yield return null;
            double end = Now + timeout;
            int still = 0;
            while (Now < end)
            {
                if (m.IsMoving) still = 0;
                else if (++still >= 3) yield break;
                yield return null;
            }
            WriteLine("NOTE still moving after " + F(timeout) + " s");
        }

        // The gesture held (a call every frame) until no part transform moved for ten frames (at least 30 frames).
        private IEnumerator HoldUntilStill(float timeout)
        {
            double end = Now + timeout;
            int frames = 0, still = 0;
            var last = new Vector3[partTransforms.Count];
            for (int i = 0; i < last.Length; i++) last[i] = partTransforms[i] != null ? partTransforms[i].position : default;
            while (Now < end)
            {
                yield return null;
                m.BeginAdjust(CarExplorerAdjust.Expand);
                frames++;
                float moved = 0f;
                for (int i = 0; i < last.Length; i++)
                {
                    if (partTransforms[i] == null) continue;
                    Vector3 now = partTransforms[i].position;
                    moved = Mathf.Max(moved, (now - last[i]).sqrMagnitude);
                    last[i] = now;
                }
                still = moved < 1e-10f ? still + 1 : 0;
                if (frames >= 30 && still >= 10) yield break;
            }
            WriteLine("NOTE Expand 50 %: the parts still moved after " + F(timeout) + " s");
        }

        // -------------------------------------------------------------- the car

        private void MeasureCar()
        {
            carCenter = carBounds.center;
            Transform hood = carRoot.Find("BodyHood");
            Vector3 front = carCenter + Vector3.ProjectOnPlane(carRoot.forward, Vector3.up);
            if (hood != null)
            {
                Renderer[] hoodRenderers = hood.GetComponentsInChildren<Renderer>();
                if (hoodRenderers.Length > 0)
                {
                    Bounds hoodBounds = hoodRenderers[0].bounds;
                    foreach (Renderer renderer in hoodRenderers) hoodBounds.Encapsulate(renderer.bounds);
                    front = hoodBounds.center;
                }
            }
            Vector3 forward = Vector3.ProjectOnPlane(front - carCenter, Vector3.up);
            carForward = forward.sqrMagnitude > 0.0001f ? forward.normalized : Vector3.forward;
            carRight = Vector3.Cross(Vector3.up, carForward).normalized;
            floorTop = carRoot.position.y;
            GameObject floor = GameObject.Find("Showroom Floor");
            if (floor != null)
            {
                Collider collider = floor.GetComponent<Collider>();
                Renderer renderer = floor.GetComponent<Renderer>();
                float top = collider != null ? collider.bounds.max.y
                    : renderer != null ? renderer.bounds.max.y : floor.transform.position.y;
                floorTop = Mathf.Max(floorTop, top);
            }
            GameObject podium = GameObject.Find("Circular Display");
            if (podium != null)
            {
                Renderer[] podiumRenderers = podium.GetComponentsInChildren<Renderer>();
                if (podiumRenderers.Length > 0)
                {
                    Bounds podiumBounds = podiumRenderers[0].bounds;
                    foreach (Renderer renderer in podiumRenderers) podiumBounds.Encapsulate(renderer.bounds);
                    hasPodium = true;
                    podiumCenter = new Vector2(podiumBounds.center.x, podiumBounds.center.z);
                    podiumRadius = Mathf.Max(podiumBounds.extents.x, podiumBounds.extents.z);
                    WriteLine("podium centre (" + F(podiumCenter.x) + ", " + F(podiumCenter.y) + "), radius " +
                              F(podiumRadius) + " m, top " + F(podiumBounds.max.y - floorTop) + " m over the floor; " +
                              "under " + F(Overhead) + " m the layout keeps parts " + F(PodiumInset) + " m inside its edge");
                }
            }
            // Front-left, the right side, and high at the rear-left three-quarter.
            viewDirections[0] = (carForward * Mathf.Cos(40f * Mathf.Deg2Rad) - carRight * Mathf.Sin(40f * Mathf.Deg2Rad)).normalized;
            viewDirections[1] = carRight;
            viewDirections[2] = (-carForward * Mathf.Cos(40f * Mathf.Deg2Rad) - carRight * Mathf.Sin(40f * Mathf.Deg2Rad)).normalized;
        }

        // The visitor stands 2.6 m beyond the car's reach on its front-left, where the layout's viewer rules do not
        // bend anything, facing the car.
        private void StandAway()
        {
            if (walk == null || walk.Body == null) return;
            float radius = Mathf.Max(carBounds.extents.x, carBounds.extents.z);
            for (int k = 0; k < 8; k++)
            {
                float angle = 45f * ((k + 1) / 2) * (k % 2 == 0 ? 1f : -1f);
                Vector3 direction = Quaternion.AngleAxis(angle, Vector3.up) * viewDirections[0];
                Vector3 at = carCenter + direction * (radius + 2.6f);
                if (!Physics.Raycast(new Vector3(at.x, carBounds.min.y + 1.2f, at.z), Vector3.down, out RaycastHit hit,
                        3f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                    continue;
                if (hit.collider.transform.IsChildOf(carRoot)) continue;
                if (Physics.CheckCapsule(hit.point + Vector3.up * 0.4f, hit.point + Vector3.up * 1.6f, 0.3f,
                        Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                    continue;
                walk.PlaceBody(hit.point, Mathf.Atan2(-direction.x, -direction.z) * Mathf.Rad2Deg);
                hasStand = true;
                standPoint = hit.point;
                WriteLine("visitor stands at " + V(hit.point) + ", " + F(radius + 2.6f) + " m from the car's centre");
                return;
            }
            WriteLine("NOTE no free stand found; the visitor stays at the spawn");
        }

        private void Record()
        {
            var keptTransforms = new List<Transform>();
            foreach (Transform node in carRoot.GetComponentsInChildren<Transform>(true))
                if (!node.name.StartsWith("Car Explorer", StringComparison.Ordinal))
                    keptTransforms.Add(node);
            transforms = keptTransforms.ToArray();
            restPositions = new Vector3[transforms.Length];
            restRotations = new Quaternion[transforms.Length];
            restScales = new Vector3[transforms.Length];
            restActive = new bool[transforms.Length];
            noise = new bool[transforms.Length];
            for (int i = 0; i < transforms.Length; i++)
            {
                restPositions[i] = transforms[i].localPosition;
                restRotations[i] = transforms[i].localRotation;
                restScales[i] = transforms[i].localScale;
                restActive[i] = transforms[i].gameObject.activeSelf;
            }
            var keptRenderers = new List<Renderer>();
            foreach (Renderer renderer in carRoot.GetComponentsInChildren<Renderer>(true))
                if (!renderer.name.StartsWith("Car Explorer", StringComparison.Ordinal))
                    keptRenderers.Add(renderer);
            renderers = keptRenderers.ToArray();
            restEnabled = new bool[renderers.Length];
            restMaterials = new Material[renderers.Length][];
            for (int i = 0; i < renderers.Length; i++)
            {
                restEnabled[i] = renderers[i].enabled;
                restMaterials[i] = renderers[i].sharedMaterials;
            }
            partTransforms.Clear();
            partRest.Clear();
            partRenderers.Clear();
            foreach (Transform node in transforms)
            {
                if (node == carRoot) continue;
                Renderer[] own = node.GetComponents<Renderer>();
                if (own.Length == 0) continue;
                partTransforms.Add(node);
                partRest.Add(node.position);
                partRenderers.Add(own);
                var restBounds = new Bounds[own.Length];
                for (int r = 0; r < own.Length; r++) restBounds[r] = own[r].bounds;
                partRestBounds.Add(restBounds);
                foreach (Renderer renderer in own)
                    if (renderer.enabled && renderer.gameObject.activeInHierarchy)
                        restLowest = Mathf.Min(restLowest, renderer.bounds.min.y - floorTop);
            }
        }

        private void MarkNoise()
        {
            int count = 0;
            for (int i = 0; i < transforms.Length; i++)
            {
                Transform node = transforms[i];
                if (node == null) continue;
                if (node.localPosition != restPositions[i] || node.localRotation != restRotations[i] ||
                    node.localScale != restScales[i])
                {
                    noise[i] = true;
                    count++;
                }
            }
            if (count > 0) WriteLine("NOTE " + count + " transforms change at rest by themselves and are left out");
        }

        private bool CompareRest(string when)
        {
            int poses = 0, flags = 0, materials = 0;
            var detail = new StringBuilder();
            for (int i = 0; i < transforms.Length; i++)
            {
                Transform node = transforms[i];
                if (node == null || noise[i]) continue;
                // Bitwise, not Unity's approximate equality.
                Quaternion rotation = node.localRotation;
                bool same = node.gameObject.activeSelf == restActive[i] && Bits(node.localPosition, restPositions[i]) &&
                            Bits(node.localScale, restScales[i]) && rotation.x.Equals(restRotations[i].x) &&
                            rotation.y.Equals(restRotations[i].y) && rotation.z.Equals(restRotations[i].z) &&
                            rotation.w.Equals(restRotations[i].w);
                if (same) continue;
                poses++;
                if (poses <= 8)
                    detail.Append("; ").Append(node.name).Append(" at ").Append(V(node.localPosition))
                        .Append(" (rest ").Append(V(restPositions[i])).Append(")");
            }
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer renderer = renderers[i];
                if (renderer == null) continue;
                if (renderer.enabled != restEnabled[i]) flags++;
                Material[] now = renderer.sharedMaterials;
                bool same = now.Length == restMaterials[i].Length;
                for (int s = 0; same && s < now.Length; s++)
                    same = now[s] == restMaterials[i][s];
                if (!same) materials++;
            }
            bool passed = poses == 0 && flags == 0 && materials == 0;
            WriteLine((passed ? "PASS" : "FAIL") + " restore " + when + ": " + poses + " of " + transforms.Length +
                      " transforms off their recorded pose, " + flags + " renderers with another enabled flag, " +
                      materials + " with other materials" + detail);
            return passed;
        }

        private static bool Bits(Vector3 a, Vector3 b) => a.x.Equals(b.x) && a.y.Equals(b.y) && a.z.Equals(b.z);

        // -------------------------------------------------------------- numbers

        private void WriteStats(string state)
        {
            int moved = 0, below = 0, sunk = 0, offPodium = 0;
            float maxOffset = 0f, minHeight = float.PositiveInfinity, worstSink = 0f, worstOff = 0f;
            string maxName = "none", minName = "none", sinkName = "none", offName = "none";
            var distinct = new HashSet<Vector3Int>();
            for (int i = 0; i < partTransforms.Count; i++)
            {
                Transform node = partTransforms[i];
                if (node == null) continue;
                Vector3 offset = node.position - partRest[i];
                if (offset.magnitude <= 0.001f) continue;
                moved++;
                distinct.Add(new Vector3Int(Mathf.RoundToInt(offset.x * 1000f), Mathf.RoundToInt(offset.y * 1000f),
                    Mathf.RoundToInt(offset.z * 1000f)));
                if (offset.magnitude > maxOffset)
                {
                    maxOffset = offset.magnitude;
                    maxName = node.name;
                }
                Renderer[] own = partRenderers[i];
                for (int r = 0; r < own.Length; r++)
                {
                    Renderer renderer = own[r];
                    if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;
                    Bounds now = renderer.bounds, rest = partRestBounds[i][r];
                    float height = now.min.y - floorTop;
                    if (height < minHeight)
                    {
                        minHeight = height;
                        minName = node.name;
                    }
                    if (height < 0.02f - 1e-4f) below++;
                    // Lower than at rest and under 2 cm: sunk into the podium.
                    float sink = Mathf.Min(rest.min.y - floorTop, 0.02f) - height;
                    if (sink > 1e-3f)
                    {
                        sunk++;
                        if (sink > worstSink)
                        {
                            worstSink = sink;
                            sinkName = node.name;
                        }
                    }
                    // Where the visitors walk: past the podium's inset edge, and further out than at rest.
                    if (hasPodium && height < Overhead)
                    {
                        float off = PodiumExcess(now) - Mathf.Max(0f, PodiumExcess(rest));
                        if (off > 0.01f)
                        {
                            offPodium++;
                            if (off > worstOff)
                            {
                                worstOff = off;
                                offName = node.name;
                            }
                        }
                    }
                }
            }
            Bounds whole = carBounds;
            bool hasWhole = m.TryGetNodeBounds(m.Root, out whole);
            WriteLine("STATS " + state + ": " + moved + " of " + partTransforms.Count + " part transforms moved, " +
                      distinct.Count + " distinct offsets; largest offset " + F(maxOffset) + " m (" + maxName +
                      "); lowest moved part " + F(minHeight) + " m above the floor (" + minName + "), " + below +
                      " moved renderers less than 2 cm above it (at rest the lowest drawn part is " + F(restLowest) +
                      " m above it)" +
                      (hasWhole ? "; whole car box " + F(whole.size.x) + " x " + F(whole.size.y) + " x " +
                                  F(whole.size.z) + " m, top at " + F(whole.max.y - floorTop) + " m" : ""));
            WriteLine("STATS " + state + ": " + sunk + " moved renderers sink under their rest height and 2 cm (worst " +
                      F(worstSink) + " m, " + sinkName + "); " + offPodium + " under " + F(Overhead) +
                      " m end further past the podium's inset edge than at rest (worst " + F(worstOff) + " m, " +
                      offName + ")");
            WritePairs(state);
            if (state != "exploded") return;
            WriteHubs();
            WriteDoors();
            // Every assembly: its move (its box's centre, car axes: across to the right, up, along to the front), its
            // box with every level apart, and how many different moves its parts make.
            foreach (CarStructureNode node in nodes)
            {
                if (node.Kind != CarNodeKind.Assembly) continue;
                if (!restNodeBounds.TryGetValue(node, out Bounds rest) || !m.TryGetNodeBounds(node, out Bounds now))
                    continue;
                WriteLine("  " + node.NameEnglish + " [" + node.SystemName + ", " + node.PartCount + " parts]: rest " +
                          Car(rest.center - carCenter) + ", size " + Size(rest) + "; exploded move " +
                          Car(now.center - rest.center) + ", size " + Size(now) + ", bottom " +
                          F(now.min.y - floorTop) + ", top " + F(now.max.y - floorTop));
            }
        }

        // Left and right assemblies (the same name with Left and Right): how far their moves differ from mirror images.
        private void WritePairs(string state)
        {
            var line = new StringBuilder();
            float worst = 0f;
            foreach (CarStructureNode left in nodes)
            {
                if (left.Kind != CarNodeKind.Assembly || left.NameEnglish == null ||
                    left.NameEnglish.IndexOf("Left", StringComparison.Ordinal) < 0)
                    continue;
                string name = left.NameEnglish.Replace("Left", "Right");
                CarStructureNode right = nodes.Find(n => n.Kind == CarNodeKind.Assembly && n.NameEnglish == name);
                if (right == null || !restNodeBounds.TryGetValue(left, out Bounds restL) ||
                    !restNodeBounds.TryGetValue(right, out Bounds restR) || !m.TryGetNodeBounds(left, out Bounds nowL) ||
                    !m.TryGetNodeBounds(right, out Bounds nowR))
                    continue;
                Vector3 l = nowL.center - restL.center, r = nowR.center - restR.center;
                float across = Mathf.Abs(Vector3.Dot(l, carRight) + Vector3.Dot(r, carRight));
                float up = Mathf.Abs(l.y - r.y);
                float along = Mathf.Abs(Vector3.Dot(l, carForward) - Vector3.Dot(r, carForward));
                float off = Mathf.Max(across, Mathf.Max(up, along));
                worst = Mathf.Max(worst, off);
                if (off > 0.02f)
                    line.Append("; ").Append(left.NameEnglish).Append(" / ").Append(name).Append(" differ ")
                        .Append(F(across)).Append(" across, ").Append(F(up)).Append(" up, ").Append(F(along))
                        .Append(" along");
            }
            WriteLine("PAIRS " + state + ": left and right moves differ from mirror images by at most " + F(worst) +
                      " m" + line);
        }

        private float PodiumExcess(Bounds box)
        {
            float farthest = 0f;
            for (int i = 0; i < 4; i++)
            {
                float x = ((i & 1) == 0 ? box.min.x : box.max.x) - podiumCenter.x;
                float z = ((i & 2) == 0 ? box.min.z : box.max.z) - podiumCenter.y;
                farthest = Mathf.Max(farthest, x * x + z * z);
            }
            return Mathf.Sqrt(farthest) - (podiumRadius - PodiumInset);
        }

        private void WriteTree()
        {
            var lines = new List<string>
            {
                "# Every node to depth 6: rest centre from the car's centre and rest size, then its box's move and size " +
                "in the exploded view, in the car's axes (across to the right, up, along to the front), metres."
            };
            foreach (CarStructureNode node in nodes)
            {
                if (node.Depth > 6) continue;
                string line = new string(' ', 2 * node.Depth) + node.NameEnglish + " [" + node.Kind + ", " +
                              node.PartCount + "]";
                if (restNodeBounds.TryGetValue(node, out Bounds rest))
                {
                    line += " rest " + Car(rest.center - carCenter) + " size " + Size(rest);
                    if (m.TryGetNodeBounds(node, out Bounds now))
                        line += " move " + Car(now.center - rest.center) + " size " + Size(now);
                }
                lines.Add(line);
            }
            File.WriteAllLines(Path.Combine(Output, TreeFile), lines.ToArray());
        }

        // The colliders round the car that the exploded layout keeps out of (the same filter as the explorer's): the
        // ones within 2 m of the car's box, which can shorten a move out of the car.
        private void WriteKeepOuts()
        {
            var found = new Collider[256];
            int count = Physics.OverlapBoxNonAlloc(carCenter + Vector3.up * 1.5f, new Vector3(7f, 2.5f, 7f), found,
                Quaternion.identity, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            Bounds near = carBounds;
            near.Expand(4f);
            Transform viewerRoot = m.ViewCamera != null ? m.ViewCamera.transform.root : null;
            for (int i = 0; i < count; i++)
            {
                Collider collider = found[i];
                if (collider == null || collider is CharacterController) continue;
                Transform node = collider.transform;
                if (node.IsChildOf(carRoot) || (viewerRoot != null && node.IsChildOf(viewerRoot))) continue;
                Bounds bounds = collider.bounds;
                if (bounds.max.y < floorTop + 0.12f || bounds.size.y < 0.02f) continue;
                if (bounds.size.x > 25f || bounds.size.z > 25f) continue;
                if (!near.Intersects(bounds)) continue;
                if (TryGetFloatingPanel(collider, out Bounds panel))
                {
                    WriteLine("KEEPOUT " + RelativePath(node) + " (" + collider.GetType().Name +
                              ", the walking blocker under a floating window): not kept out by the showcase; its " +
                              "window is: centre " + Car(panel.center - carCenter) + ", size " + Size(panel) +
                              ", bottom " + F(panel.min.y - floorTop) + " m over the floor");
                    continue;
                }
                WriteLine("KEEPOUT " + RelativePath(node) + " (" + collider.GetType().Name + ", layer " +
                          LayerMask.LayerToName(node.gameObject.layer) + "): centre " + Car(bounds.center - carCenter) +
                          ", size " + Size(bounds));
            }
        }

        // The explorer's rule: a box collider with a world-space canvas over it is a floating window's walking blocker.
        private static bool TryGetFloatingPanel(Collider collider, out Bounds panel)
        {
            panel = default;
            if (!(collider is BoxCollider)) return false;
            Canvas canvas = collider.GetComponentInChildren<Canvas>();
            if (canvas == null || canvas.renderMode != RenderMode.WorldSpace) return false;
            var corners = new Vector3[4];
            bool found = false;
            foreach (RectTransform rect in canvas.GetComponentsInChildren<RectTransform>())
            {
                rect.GetWorldCorners(corners);
                foreach (Vector3 corner in corners)
                {
                    if (!found)
                    {
                        panel = new Bounds(corner, Vector3.zero);
                        found = true;
                    }
                    else panel.Encapsulate(corner);
                }
            }
            return found && panel.min.y >= collider.bounds.max.y - 0.05f;
        }

        private static string RelativePath(Transform node)
        {
            string path = node.name;
            for (Transform at = node.parent; at != null; at = at.parent)
                path = at.name + "/" + path;
            return path;
        }

        private string Car(Vector3 v) =>
            "(" + F(Vector3.Dot(v, carRight)) + ", " + F(v.y) + ", " + F(Vector3.Dot(v, carForward)) + ")";

        private string Size(Bounds b)
        {
            Vector3 e = b.extents;
            float across = 2f * (Mathf.Abs(e.x * carRight.x) + Mathf.Abs(e.z * carRight.z));
            float along = 2f * (Mathf.Abs(e.x * carForward.x) + Mathf.Abs(e.z * carForward.z));
            return F(across) + " x " + F(b.size.y) + " x " + F(along);
        }

        private static string V(Vector3 v) => "(" + F(v.x) + ", " + F(v.y) + ", " + F(v.z) + ")";

        // The half shafts' outer joints against their hubs (the wheel's disc brake): how far each moved out across the car
        // in the exploded view. A joint further out than its hub pokes through it.
        private void WriteHubs()
        {
            var line = new StringBuilder("HUBS exploded (moves out across the car, metres):");
            bool any = false;
            foreach (string axle in new[] { "Front", "Rear" })
            foreach (string side in new[] { "Left", "Right" })
            {
                CarStructureNode joint = FindNode("Outer CV Joint", axle + " " + side + " Half Shaft");
                CarStructureNode hub = FindNode("Disc brake", axle + " " + side + " Wheel");
                if (joint == null || hub == null) continue;
                if (!restNodeBounds.TryGetValue(joint, out Bounds jointRest) ||
                    !restNodeBounds.TryGetValue(hub, out Bounds hubRest) ||
                    !m.TryGetNodeBounds(joint, out Bounds jointNow) || !m.TryGetNodeBounds(hub, out Bounds hubNow))
                    continue;
                float outward = side == "Left" ? -1f : 1f;
                float jointOut = Vector3.Dot(jointNow.center - jointRest.center, carRight) * outward;
                float hubOut = Vector3.Dot(hubNow.center - hubRest.center, carRight) * outward;
                line.Append(' ').Append(axle).Append(' ').Append(side).Append(" joint ").Append(F(jointOut))
                    .Append(" / hub ").Append(F(hubOut)).Append(jointOut > hubOut + 0.005f ? " (through the hub)" : "")
                    .Append(';');
                any = true;
            }
            WriteLine(any ? line.ToString() : "NOTE no half shafts with outer joints and wheels with disc brakes found");
        }

        // The doors in the showcase: their move out of their side, along the car and up (car axes), and the gap across the
        // car between each door's box (every level apart) and the body frame's.
        private void WriteDoors()
        {
            CarStructureNode frame = nodes.Find(n => n.Kind == CarNodeKind.Assembly && n.NameEnglish == "Body Frame");
            if (frame == null || !m.TryGetNodeBounds(frame, out Bounds frameBox))
            {
                WriteLine("NOTE no body frame found for the doors' gap");
                return;
            }
            GetAcross(frameBox, out float frameMin, out float frameMax);
            var line = new StringBuilder("DOORS exploded (target: straight out, a gap of at least 0.05 m):");
            foreach (string side in new[] { "Left", "Right" })
            {
                CarStructureNode door = nodes.Find(n => n.Kind == CarNodeKind.Assembly && n.NameEnglish == side + " Door");
                if (door == null || !restNodeBounds.TryGetValue(door, out Bounds rest) ||
                    !m.TryGetNodeBounds(door, out Bounds now))
                    continue;
                float outward = side == "Left" ? -1f : 1f;
                Vector3 move = now.center - rest.center;
                GetAcross(now, out float doorMin, out float doorMax);
                float gap = side == "Left" ? frameMin - doorMax : doorMin - frameMax;
                line.Append(' ').Append(side).Append(" out ").Append(F(Vector3.Dot(move, carRight) * outward))
                    .Append(", along ").Append(F(Vector3.Dot(move, carForward))).Append(", up ").Append(F(move.y))
                    .Append(", gap ").Append(F(gap)).Append(';');
            }
            WriteLine(line.ToString());
        }

        // A box's extent across the car (along carRight).
        private void GetAcross(Bounds box, out float min, out float max)
        {
            Vector3 e = box.extents;
            float center = Vector3.Dot(box.center, carRight);
            float half = Mathf.Abs(e.x * carRight.x) + Mathf.Abs(e.y * carRight.y) + Mathf.Abs(e.z * carRight.z);
            min = center - half;
            max = center + half;
        }

        // The roof's materials: a glazed roof goes in with the glass, a painted one with the body.
        private void WriteRoofMaterials()
        {
            var line = new StringBuilder("MATERIALS roof:");
            foreach (Renderer renderer in carRoot.GetComponentsInChildren<Renderer>(true))
            {
                if (!renderer.name.StartsWith("BodyRoof", StringComparison.Ordinal)) continue;
                line.Append(' ').Append(renderer.name).Append(" [");
                Material[] materials = renderer.sharedMaterials;
                for (int i = 0; i < materials.Length; i++)
                    line.Append(i > 0 ? ", " : "").Append(materials[i] != null ? materials[i].name : "none");
                line.Append(']');
            }
            WriteLine(line.ToString());
        }

        // The node of that name whose parent has that name.
        private CarStructureNode FindNode(string name, string parent) =>
            nodes.Find(n => n.NameEnglish == name && n.Parent != null && n.Parent.NameEnglish == parent);

        // -------------------------------------------------------------- the assembly sequence

        // Built from the exploded showcase, taken apart again, stopped half way through its third stage and played on,
        // and stopped by a selection.
        private IEnumerator Sequences()
        {
            // Where the timed explode put every part: the disassembly must end there.
            var exploded = new Vector3[partTransforms.Count];
            for (int i = 0; i < exploded.Length; i++)
                exploded[i] = partTransforms[i] != null ? partTransforms[i].position : default;
            m.Changed += CountChange;
            allocations = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame");
            batchesRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Batches Count");
            setPassRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Render, "SetPass Calls Count");
            trianglesRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Triangles Count");
            try
            {
                yield return PrepareSweepColliders();
                yield return Settle(10f);
                CheckStill("exploded");
                yield return MeasureIdle();
                yield return MeasureRender("exploded", -1);
                if (!m.CanPlayAssembly)
                {
                    Fail("the assembly sequence cannot start from the exploded showcase (CanPlayAssembly false)");
                    yield break;
                }
                // Built stage by stage from the showcase, swept: shots well into the fourth and the sixth stage.
                yield return PlaySequence(true, "assembly", 3, 5, -1, true);
                yield return Settle(10f);
                ExpectState("assembly end", CarExplorerView.Normal, 0f, 1f);
                Shoot("assembly-end", 0);
                ShootVisitor("assembly-end");
                sequencesPassed &= CompareRest("after the assembly sequence");

                // Taken apart again, swept: it must end where the timed explode put every part.
                yield return PlaySequence(false, "disassembly", 6, -1, -1, true);
                yield return Settle(10f);
                ExpectState("disassembly end", CarExplorerView.Exploded, 1f, 1f);
                CompareExploded(exploded);

                // Stopped half way through its third stage: the frame, the suspension and the wheels stay built.
                yield return PlaySequence(true, "assembly-stopped", -1, -1, 2, false);
                yield return Settle(10f);
                ExpectState("stopped in stage 3", CarExplorerView.Exploded, 5f / 8f, 3f / 8f);
                WriteHeld();
                Shoot("assembly-stopped", 0);

                // Played on from there to the whole car; counted at quality level 1 in its first stage (the fourth).
                yield return PlaySequence(true, "assembly-resumed", -1, -1, -1, false, 3);
                yield return Settle(10f);
                ExpectState("resumed end", CarExplorerView.Normal, 0f, 1f);
                sequencesPassed &= CompareRest("after a stopped and resumed assembly");

                yield return SelectWhilePlaying();
                yield return PlayFromCutAndIsolation();
            }
            finally
            {
                m.Changed -= CountChange;
                allocations.Dispose();
                batchesRecorder.Dispose();
                setPassRecorder.Dispose();
                trianglesRecorder.Dispose();
            }
        }

        private void CountChange() => changes++;

        private void Fail(string text)
        {
            sequencesPassed = false;
            WriteLine("FAIL " + text);
        }

        // The managed allocations of the last whole frame (the profiler's GC Allocated In Frame: the editor, the HUD and
        // this run included), or -1 where the counter is not available.
        private ProfilerRecorder allocations;
        private double idleBytesPerFrame = -1.0;
        private long idleMedian = -1;
        // Per-frame values while measuring (allocated once, so measuring adds nothing to the frames measured).
        private readonly List<long> frameBytes = new List<long>(4096);

        private static long Median(List<long> values)
        {
            if (values.Count == 0) return -1;
            values.Sort();
            return values[values.Count / 2];
        }

        private long LastFrameAllocated() => allocations.Valid ? allocations.LastValue : -1;

        // The managed allocations per frame at rest in the exploded view over 90 frames, in which this run only waits:
        // what the sequence's frames are read against.
        private IEnumerator MeasureIdle()
        {
            yield return null;
            long bytes = 0;
            int frames = 0;
            frameBytes.Clear();
            while (frames < 90)
            {
                yield return null;
                long last = LastFrameAllocated();
                if (last < 0) yield break;
                bytes += last;
                frameBytes.Add(last);
                frames++;
            }
            idleBytesPerFrame = bytes / (double)frames;
            idleMedian = Median(frameBytes);
        }

        // Plays the sequence and logs every stage's start (game time from the command) with the progress, the end, the
        // frames, the Changed events and the managed allocations per frame (outside this run's own work); shoots
        // ShotInto into the stage `shotStage` (front-left and the visitor's eye) and `secondShot` (front-left), stops the
        // sequence half way through `stopStage` and counts the visitor's view at quality level 1 ShotInto into
        // `renderStage` (-1: none of them); sweeps every frame when asked (SweepFrame).
        private IEnumerator PlaySequence(bool assemble, string label, int shotStage, int secondShot, int stopStage,
            bool sweep, int renderStage = -1)
        {
            int changesBefore = changes;
            double start = Time.timeAsDouble;
            int startFrame = Time.frameCount;
            if (sweep) BeginSweep();
            m.PlayAssembly(assemble);
            if (!m.AssemblyPlaying)
            {
                Fail(label + ": PlayAssembly(" + (assemble ? "true" : "false") + ") did not start");
                yield break;
            }
            var timing = new StringBuilder("TIMING " + label + " (game time from the command):");
            int stage = int.MinValue;
            double stageStart = start;
            bool firstShot = false, otherShot = false, stopped = false, rendered = false;
            long bytes = 0;
            int frames = 0;
            // The frame before was one in which this run only read the model (not a shot, a log line or a command).
            bool quiet = false;
            frameBytes.Clear();
            double end = Now + 150.0;
            while (m.AssemblyPlaying && Now < end)
            {
                long last = LastFrameAllocated();
                if (quiet && last >= 0)
                {
                    bytes += last;
                    frameBytes.Add(last);
                    frames++;
                }
                quiet = true;
                if (sweep) SweepFrame();
                int current = m.AssemblyStage;
                if (current != stage)
                {
                    stage = current;
                    stageStart = Time.timeAsDouble;
                    timing.Append(' ').Append(current < 0 ? "prelude" : (current + 1) + " " + m.GetAssemblyStage(current))
                        .Append(" at ").Append(F((float)(stageStart - start))).Append(" s (progress ")
                        .Append(F(m.AssemblyProgress)).Append(");");
                    quiet = false;
                }
                double into = Time.timeAsDouble - stageStart;
                if (current == shotStage && !firstShot && into >= ShotInto)
                {
                    quiet = false;
                    firstShot = true;
                    Shoot(label + "-stage" + (current + 1), 0);
                    ShootVisitor(label + "-stage" + (current + 1));
                }
                if (current == secondShot && !otherShot && into >= ShotInto)
                {
                    quiet = false;
                    otherShot = true;
                    Shoot(label + "-stage" + (current + 1), 0);
                }
                if (current == renderStage && !rendered && into >= ShotInto)
                {
                    quiet = false;
                    rendered = true;
                    yield return MeasureRender(label + "-stage" + (current + 1), current);
                    continue;
                }
                if (current == stopStage && !stopped && into >= 0.5)
                {
                    quiet = false;
                    stopped = true;
                    timing.Append(" StopAssembly at ").Append(F((float)(Time.timeAsDouble - start)))
                        .Append(" s (progress ").Append(F(m.AssemblyProgress)).Append(");");
                    m.StopAssembly();
                }
                yield return null;
            }
            if (m.AssemblyPlaying)
                Fail(label + ": still playing after 150 s");
            if (sweep) EndSweep(label);
            timing.Append(" end at ").Append(F((float)(Time.timeAsDouble - start))).Append(" s, ")
                .Append(Time.frameCount - startFrame).Append(" frames, Changed raised ").Append(changes - changesBefore)
                .Append(" times");
            if (frames > 0)
            {
                // The editor and the HUD allocate in every frame; the median shows a frame of the glide, the mean adds
                // the frames in which a stage starts (the HUD writes its stage line then).
                int above = 0;
                foreach (long value in frameBytes)
                    if (idleMedian >= 0 && value > idleMedian + 1024) above++;
                timing.Append(", managed allocations per frame (the editor and the HUD included): median ")
                    .Append(Median(frameBytes)).Append(" B, mean ").Append(F((float)(bytes / (double)frames)))
                    .Append(" B, ").Append(above).Append(" of ").Append(frames).Append(" frames over 1 KB above the rest's");
                if (idleMedian >= 0)
                    timing.Append(" (at rest: median ").Append(idleMedian).Append(" B, mean ")
                        .Append(F((float)idleBytesPerFrame)).Append(" B)");
            }
            WriteLine(timing.ToString());
        }

        // The model's state where a sequence ended or stopped: the view, the explode amount and the progress expected,
        // nothing playing, no stage.
        private void ExpectState(string label, CarExplorerView view, float amount, float progress)
        {
            bool ok = m.View == view && Mathf.Abs(m.ExplodeAmount - amount) < 1e-4f &&
                      Mathf.Abs(m.AssemblyProgress - progress) < 1e-4f && !m.AssemblyPlaying && m.AssemblyStage == -1 &&
                      !m.IsMoving;
            string text = label + ": view " + m.View + ", ExplodeAmount " + F(m.ExplodeAmount) + ", progress " +
                          F(m.AssemblyProgress) + ", stage " + m.AssemblyStage + ", playing " + m.AssemblyPlaying +
                          ", moving " + m.IsMoving + " (expected " + view + ", " + F(amount) + ", " + F(progress) + ")";
            if (ok) WriteLine("CHECK " + text);
            else Fail(text);
        }

        // The disassembly's end against the timed explode's: every part transform where it stood then.
        private void CompareExploded(Vector3[] exploded)
        {
            int off = 0;
            float worst = 0f;
            string worstName = "none";
            for (int i = 0; i < exploded.Length; i++)
            {
                if (partTransforms[i] == null) continue;
                float distance = Vector3.Distance(partTransforms[i].position, exploded[i]);
                if (distance <= 0.001f) continue;
                off++;
                if (distance > worst)
                {
                    worst = distance;
                    worstName = partTransforms[i].name;
                }
            }
            string text = "disassembly ends in the timed explode's showcase: " + off + " of " + exploded.Length +
                          " part transforms more than 1 mm off (worst " + F(worst) + " m, " + worstName + ")";
            if (off == 0) WriteLine("CHECK " + text);
            else Fail(text);
        }

        // What a sequence stopped in its third stage holds: the assemblies at rest and apart, by system.
        private void WriteHeld()
        {
            var home = new Dictionary<string, int>();
            var apart = new Dictionary<string, int>();
            foreach (CarStructureNode node in nodes)
            {
                if (node.Kind != CarNodeKind.Assembly) continue;
                if (!restNodeBounds.TryGetValue(node, out Bounds rest) || !m.TryGetNodeBounds(node, out Bounds now))
                    continue;
                Dictionary<string, int> into = Vector3.Distance(now.center, rest.center) <= 0.001f &&
                                               Vector3.Distance(now.size, rest.size) <= 0.002f ? home : apart;
                into.TryGetValue(node.SystemName, out int count);
                into[node.SystemName] = count + 1;
            }
            var line = new StringBuilder("HELD after the stop, assemblies at rest / apart by system:");
            foreach (string system in CarSystems.English)
            {
                home.TryGetValue(system, out int atRest);
                apart.TryGetValue(system, out int away);
                if (atRest + away == 0) continue;
                line.Append(' ').Append(system).Append(' ').Append(atRest).Append('/').Append(away).Append(';');
            }
            WriteLine(line.ToString());
        }

        // Assemble from the whole car: the timed explode and a hold in the showcase first (the prelude, shot in its hold:
        // the stages two or more ahead as glass), then the frame; a selection half way through that stage stops the
        // sequence, which finishes the stage and holds it.
        private IEnumerator SelectWhilePlaying()
        {
            CarStructureNode engine = nodes.Find(n => n.Kind == CarNodeKind.Assembly && n.NameEnglish == "V6 Engine") ??
                                      nodes.Find(n => n.Kind == CarNodeKind.Assembly);
            double start = Time.timeAsDouble;
            m.PlayAssembly(true);
            if (!m.AssemblyPlaying)
            {
                Fail("selection check: PlayAssembly(true) from the whole car did not start");
                yield break;
            }
            bool prelude = m.AssemblyStage == -1;
            bool shot = false;
            double end = Now + 20.0;
            while (m.AssemblyPlaying && m.AssemblyStage < 0 && Now < end)
            {
                if (!shot && Time.timeAsDouble - start >= 2.2)
                {
                    shot = true;
                    Shoot("assembly-prelude", 0);
                }
                yield return null;
            }
            double first = Time.timeAsDouble - start;
            while (m.AssemblyPlaying && Time.timeAsDouble - start - first < 0.5 && Now < end) yield return null;
            m.Select(engine);
            yield return null;
            yield return null;
            bool stopped = !m.AssemblyPlaying && m.AssemblyStage == -1;
            yield return Settle(10f);
            WriteLine("TIMING assembly from the whole car: " + (prelude ? "the prelude (the timed explode and the hold in " +
                      "the showcase) ran first; " : "no prelude; ") + "1 Frame at " + F((float)first) + " s; selection at " +
                      F((float)(first + 0.5)) + " s");
            bool held = m.View == CarExplorerView.Exploded && Mathf.Abs(m.ExplodeAmount - 7f / 8f) < 1e-4f &&
                        Mathf.Abs(m.AssemblyProgress - 1f / 8f) < 1e-4f && !m.IsMoving;
            string text = "a selection while the sequence plays stops it after its stage: playing " +
                          m.AssemblyPlaying + ", stage " + m.AssemblyStage + ", view " + m.View + ", ExplodeAmount " +
                          F(m.ExplodeAmount) + ", progress " + F(m.AssemblyProgress) + ", moving " + m.IsMoving +
                          " (expected Exploded, 0.875, 0.125)";
            if (stopped && held && prelude) WriteLine("CHECK " + text);
            else Fail(text + (prelude ? "" : "; no prelude ran"));
            m.Select(null);
        }

        // Play pressed while the section cuts the whole car, and in the X-ray view with the V6 isolated: the cut or the
        // isolation ends and the sequence starts in the same frame (their glass fading back does not hold it). Each is
        // stopped and the car reset after it.
        private IEnumerator PlayFromCutAndIsolation()
        {
            m.ResetAll();
            yield return Settle(20f);
            if (m.CanSection)
            {
                m.SetSection(true);
                yield return Settle(10f);
                bool on = m.SectionActive, can = m.CanPlayAssembly;
                m.PlayAssembly(false);
                bool playing = m.AssemblyPlaying, cutOff = !m.SectionActive;
                m.StopAssembly();
                yield return Settle(15f);
                string text = "Play with the section on starts at once: section " + (on ? "on" : "OFF") +
                              " before, CanPlayAssembly " + can + ", playing in the same frame " + playing +
                              ", section " + (cutOff ? "off" : "STILL ON");
                if (on && can && playing && cutOff) WriteLine("CHECK " + text);
                else Fail(text);
                m.ResetAll();
                yield return Settle(20f);
            }
            else WriteLine("NOTE no section here (CanSection false): Play with the section on is not checked");

            CarStructureNode engine = nodes.Find(n => n.Kind == CarNodeKind.Assembly && n.NameEnglish == "V6 Engine");
            m.SetView(CarExplorerView.XRay);
            yield return Settle(20f);
            if (engine != null) m.Select(engine);
            m.SetIsolated(true);
            yield return Settle(10f);
            bool isolated = m.IsIsolated, canPlay = m.CanPlayAssembly;
            m.PlayAssembly(true);
            bool started = m.AssemblyPlaying, ended = !m.IsIsolated;
            m.StopAssembly();
            yield return Settle(15f);
            string line = "Play in the X-ray view with the V6 isolated starts at once: isolated " + isolated +
                          " before, CanPlayAssembly " + canPlay + ", playing in the same frame " + started +
                          ", isolation " + (ended ? "ended" : "STILL ON");
            if (isolated && canPlay && started && ended) WriteLine("CHECK " + line);
            else Fail(line);
            m.Select(null);
            m.ResetAll();
            yield return Settle(20f);
        }

        // -------------------------------------------------------------- render counters

        // The render counters (batches, SetPass calls, triangles of the last frame), where the editor records them.
        private ProfilerRecorder batchesRecorder, setPassRecorder, trianglesRecorder;

        // The visitor's view at quality level 1 (the Quest's): two frames at that level, the shot camera rendering the
        // visitor's eye in the second; the counters of the frame before and of that frame (the main view's own draws
        // come in both).
        private IEnumerator MeasureRender(string label, int stage)
        {
            if (!hasStand || !batchesRecorder.Valid)
            {
                WriteLine("NOTE render counters not available here: " + label + " not counted");
                yield break;
            }
            int quality = QualitySettings.GetQualityLevel();
            if (quality > 1) QualitySettings.SetQualityLevel(1, false);
            try
            {
                yield return null;
                yield return null;
                long frameBatches = batchesRecorder.LastValue, frameSetPass = setPassRecorder.LastValue,
                    frameTriangles = trianglesRecorder.LastValue;
                Bounds box = FrameBox();
                Vector3 look = LookPoint;
                look.y = Mathf.Max(look.y, box.center.y);
                Vector3 eye = standPoint + Vector3.up * EyeHeight;
                shotCamera.transform.SetPositionAndRotation(eye, Quaternion.LookRotation(look - eye, Vector3.up));
                shotCamera.Render();
                yield return null;
                if (batchesRecorder.LastValue <= 0 && frameBatches <= 0)
                {
                    WriteLine("NOTE render counters read 0 in this run (no frame is drawn in batch mode): " + label +
                              " not counted");
                    yield break;
                }
                WriteLine("RENDER " + label + (stage >= 0 ? " (" + m.GetAssemblyStage(stage) + " moving)" : "") +
                          ", the visitor's view at quality level 1: batches " + batchesRecorder.LastValue +
                          ", SetPass calls " + setPassRecorder.LastValue + ", triangles " +
                          trianglesRecorder.LastValue + " in the frame with the shot camera; " + frameBatches + " / " +
                          frameSetPass + " / " + frameTriangles + " in the frame before");
            }
            finally
            {
                if (QualitySettings.GetQualityLevel() != quality) QualitySettings.SetQualityLevel(quality, false);
            }
        }

        // -------------------------------------------------------------- the sweep

        // A part's mesh box (its renderers' local bounds on its transform) as an oriented box: centre, unit axes and half
        // lengths, at rest and now; its box in the world's axes now; whether it moved in this frame; its assembly (an
        // index into sweepAssemblies, -1 outside every assembly) and its stage. A pair counts when it comes
        // SweepAllowance deeper into each other than at rest (the least overlap along the separating axes).
        private const float SweepAllowance = 0.015f;
        private const int SweepListed = 30;
        private int sweepCount;
        private Vector3[] sweepLocalCenter, sweepLocalExtent;
        private Vector3[] restCenter, restU0, restU1, restU2, restExtent;
        private Vector3[] nowCenter, nowU0, nowU1, nowU2, nowExtent, nowMin, nowMax;
        private Vector3[] lastPosition;
        private Quaternion[] lastRotation;
        private bool[] sweepMoving;
        private int[] sweepAssembly, sweepStage;
        private readonly List<CarStructureNode> sweepAssemblies = new List<CarStructureNode>();
        private readonly Dictionary<long, float> sweepRest = new Dictionary<long, float>(32768);
        private readonly Dictionary<long, float> sweepRestExact = new Dictionary<long, float>(16384);
        private readonly Dictionary<long, SweepHit> sweepHits = new Dictionary<long, SweepHit>(8192);
        private readonly Dictionary<long, SweepHit> sweepBoxOnly = new Dictionary<long, SweepHit>(8192);
        private readonly Dictionary<long, SweepHit> sweepStill = new Dictionary<long, SweepHit>(4096);
        private int sweepFrames;
        private long sweepTests;
        // Each part's mesh, its world scale and pose at rest, and its hull and surface colliders (null without a readable
        // mesh); the swept sequences run in steps of SweepStep of game time, however long a frame takes.
        private Mesh[] sweepMeshes;
        private Vector3[] sweepScale, restPosition;
        private Quaternion[] restRotation;
        private MeshCollider[] sweepHull, sweepSurface;
        private GameObject sweepRoot;
        private const float SweepStep = 1f / 30f;

        private struct SweepHit
        {
            public int A, B, Stage;
            public float Depth, Rest;
        }

        // Once, at rest: every part's box at rest, its assembly and stage.
        private void PrepareSweep()
        {
            sweepCount = partTransforms.Count;
            int n = sweepCount;
            sweepLocalCenter = new Vector3[n];
            sweepLocalExtent = new Vector3[n];
            restCenter = new Vector3[n];
            restU0 = new Vector3[n];
            restU1 = new Vector3[n];
            restU2 = new Vector3[n];
            restExtent = new Vector3[n];
            nowCenter = new Vector3[n];
            nowU0 = new Vector3[n];
            nowU1 = new Vector3[n];
            nowU2 = new Vector3[n];
            nowExtent = new Vector3[n];
            nowMin = new Vector3[n];
            nowMax = new Vector3[n];
            lastPosition = new Vector3[n];
            lastRotation = new Quaternion[n];
            sweepMoving = new bool[n];
            sweepAssembly = new int[n];
            sweepStage = new int[n];
            sweepMeshes = new Mesh[n];
            sweepScale = new Vector3[n];
            restPosition = new Vector3[n];
            restRotation = new Quaternion[n];
            var index = new Dictionary<CarStructureNode, int>();
            for (int i = 0; i < n; i++)
            {
                Transform part = partTransforms[i];
                sweepAssembly[i] = -1;
                sweepStage[i] = -1;
                Renderer[] own = partRenderers[i];
                bool found = false;
                Bounds local = default;
                foreach (Renderer renderer in own)
                {
                    if (renderer == null) continue;
                    if (!found)
                    {
                        local = renderer.localBounds;
                        found = true;
                    }
                    else local.Encapsulate(renderer.localBounds);
                }
                sweepLocalCenter[i] = local.center;
                sweepLocalExtent[i] = local.extents;
                if (controller != null && part != null &&
                    controller.TryGetAssemblyStageOfPart(part, out int stage, out CarStructureNode assembly))
                {
                    if (!index.TryGetValue(assembly, out int id))
                    {
                        id = sweepAssemblies.Count;
                        sweepAssemblies.Add(assembly);
                        index.Add(assembly, id);
                    }
                    sweepAssembly[i] = id;
                    sweepStage[i] = stage;
                }
                if (part == null) continue;
                OrientedBox(part.localToWorldMatrix, i, out restCenter[i], out restU0[i], out restU1[i], out restU2[i],
                    out restExtent[i]);
                part.GetPositionAndRotation(out restPosition[i], out restRotation[i]);
                sweepScale[i] = part.lossyScale;
                MeshFilter filter = part.GetComponent<MeshFilter>();
                sweepMeshes[i] = filter != null ? filter.sharedMesh : null;
            }
        }

        // Every part's box where it stands now, and no pair found yet.
        private void BeginSweep()
        {
            sweepHits.Clear();
            sweepBoxOnly.Clear();
            Time.captureDeltaTime = SweepStep;
            sweepFrames = 0;
            sweepTests = 0;
            for (int i = 0; i < sweepCount; i++)
            {
                Transform part = partTransforms[i];
                if (part == null) continue;
                UpdateNow(i, part);
            }
        }

        private void UpdateNow(int i, Transform part)
        {
            part.GetPositionAndRotation(out lastPosition[i], out lastRotation[i]);
            OrientedBox(part.localToWorldMatrix, i, out nowCenter[i], out nowU0[i], out nowU1[i], out nowU2[i],
                out nowExtent[i]);
            Vector3 e = nowExtent[i], u0 = nowU0[i], u1 = nowU1[i], u2 = nowU2[i];
            Vector3 half = new Vector3(
                e.x * Mathf.Abs(u0.x) + e.y * Mathf.Abs(u1.x) + e.z * Mathf.Abs(u2.x),
                e.x * Mathf.Abs(u0.y) + e.y * Mathf.Abs(u1.y) + e.z * Mathf.Abs(u2.y),
                e.x * Mathf.Abs(u0.z) + e.y * Mathf.Abs(u1.z) + e.z * Mathf.Abs(u2.z));
            nowMin[i] = nowCenter[i] - half;
            nowMax[i] = nowCenter[i] + half;
        }

        private void OrientedBox(Matrix4x4 toWorld, int i, out Vector3 center, out Vector3 u0, out Vector3 u1,
            out Vector3 u2, out Vector3 extent)
        {
            center = toWorld.MultiplyPoint3x4(sweepLocalCenter[i]);
            Vector3 c0 = toWorld.GetColumn(0), c1 = toWorld.GetColumn(1), c2 = toWorld.GetColumn(2);
            float l0 = c0.magnitude, l1 = c1.magnitude, l2 = c2.magnitude;
            u0 = l0 > 1e-8f ? c0 / l0 : Vector3.right;
            u1 = l1 > 1e-8f ? c1 / l1 : Vector3.up;
            u2 = l2 > 1e-8f ? c2 / l2 : Vector3.forward;
            Vector3 e = sweepLocalExtent[i];
            extent = new Vector3(Mathf.Abs(e.x) * l0, Mathf.Abs(e.y) * l1, Mathf.Abs(e.z) * l2);
        }

        // One frame: the parts that moved get their boxes now, and each is tested against every drawn part of another
        // assembly (both moving: once). No allocation once the tables have grown.
        private void SweepFrame()
        {
            for (int i = 0; i < sweepCount; i++)
            {
                Transform part = partTransforms[i];
                sweepMoving[i] = false;
                if (part == null || sweepAssembly[i] < 0) continue;
                part.GetPositionAndRotation(out Vector3 position, out Quaternion rotation);
                if (position == lastPosition[i] && rotation == lastRotation[i]) continue;
                sweepMoving[i] = true;
                UpdateNow(i, part);
            }
            sweepFrames++;
            SweepPairs(m.AssemblyStage);
        }

        // The car standing as it is (the exploded showcase): every pair of parts of different assemblies deeper into
        // each other than at rest, kept (sweepStill) to tell the sequence's pairs that stand so in the showcase itself
        // from those met only on the way.
        private void CheckStill(string label)
        {
            sweepHits.Clear();
            sweepBoxOnly.Clear();
            sweepFrames = 1;
            sweepTests = 0;
            for (int i = 0; i < sweepCount; i++)
            {
                Transform part = partTransforms[i];
                sweepMoving[i] = part != null && sweepAssembly[i] >= 0;
                if (sweepMoving[i]) UpdateNow(i, part);
            }
            SweepPairs(-1);
            sweepStill.Clear();
            foreach (KeyValuePair<long, SweepHit> hit in sweepHits)
                sweepStill[hit.Key] = hit.Value;
            WriteSweep("STILL " + label, "by their meshes", sweepHits);
        }

        private void SweepPairs(int stage)
        {
            for (int i = 0; i < sweepCount; i++)
            {
                if (!sweepMoving[i] || !IsDrawn(i)) continue;
                Vector3 minA = nowMin[i], maxA = nowMax[i];
                for (int j = 0; j < sweepCount; j++)
                {
                    if (j == i || sweepAssembly[j] < 0 || sweepAssembly[j] == sweepAssembly[i] ||
                        (sweepMoving[j] && j < i))
                        continue;
                    Vector3 minB = nowMin[j], maxB = nowMax[j];
                    if (minA.x > maxB.x || minB.x > maxA.x || minA.y > maxB.y || minB.y > maxA.y ||
                        minA.z > maxB.z || minB.z > maxA.z || !IsDrawn(j))
                        continue;
                    sweepTests++;
                    float depth = Depth(nowCenter[i], nowU0[i], nowU1[i], nowU2[i], nowExtent[i],
                        nowCenter[j], nowU0[j], nowU1[j], nowU2[j], nowExtent[j]);
                    if (depth <= SweepAllowance) continue;
                    long key = i < j ? ((long)i << 32) | (uint)j : ((long)j << 32) | (uint)i;
                    if (!sweepRest.TryGetValue(key, out float rest))
                    {
                        rest = Depth(restCenter[i], restU0[i], restU1[i], restU2[i], restExtent[i],
                            restCenter[j], restU0[j], restU1[j], restU2[j], restExtent[j]);
                        sweepRest[key] = rest;
                    }
                    if (depth - rest <= SweepAllowance) continue;
                    // The boxes say so: the meshes decide (a hollow shell's box holds what it comes down over).
                    Dictionary<long, SweepHit> into = sweepHits;
                    float exact = ExactDepth(i, j, false);
                    if (exact >= 0f)
                    {
                        if (exact <= SweepAllowance) continue;
                        if (!sweepRestExact.TryGetValue(key, out float restExact))
                        {
                            restExact = Mathf.Max(0f, ExactDepth(i, j, true));
                            sweepRestExact[key] = restExact;
                        }
                        if (exact - restExact <= SweepAllowance) continue;
                        depth = exact;
                        rest = restExact;
                    }
                    else into = sweepBoxOnly;
                    if (into.TryGetValue(key, out SweepHit hit) && hit.Depth - hit.Rest >= depth - rest) continue;
                    into[key] = new SweepHit
                        { A = Mathf.Min(i, j), B = Mathf.Max(i, j), Stage = stage, Depth = depth, Rest = rest };
                }
            }
        }

        // The meshes' depth into each other: each part's convex hull against the other's surface (triangles, so a
        // part inside a hollow shell does not count), the smaller of the two ways; at rest or now. -1 where a part has
        // no readable mesh.
        private float ExactDepth(int i, int j, bool rest)
        {
            MeshCollider hullI = sweepHull[i], meshI = sweepSurface[i], hullJ = sweepHull[j], meshJ = sweepSurface[j];
            if (hullI == null || meshI == null || hullJ == null || meshJ == null) return -1f;
            Vector3 pi = rest ? restPosition[i] : lastPosition[i], pj = rest ? restPosition[j] : lastPosition[j];
            Quaternion ri = rest ? restRotation[i] : lastRotation[i], rj = rest ? restRotation[j] : lastRotation[j];
            if (!Physics.ComputePenetration(hullI, pi, ri, meshJ, pj, rj, out _, out float a) || a <= 0f) return 0f;
            if (!Physics.ComputePenetration(hullJ, pj, rj, meshI, pi, ri, out _, out float b) || b <= 0f) return 0f;
            return Mathf.Min(a, b);
        }

        // Once, before the sequences: every part's mesh as a convex hull and as its surface, on holders far under the
        // room (Ignore Raycast) scaled as the part is, so ComputePenetration can place them anywhere. A few per frame.
        private IEnumerator PrepareSweepColliders()
        {
            sweepRoot = new GameObject("Car Explorer Explode Shots Sweep");
            sweepRoot.transform.position = new Vector3(0f, -500f, 0f);
            sweepHull = new MeshCollider[sweepCount];
            sweepSurface = new MeshCollider[sweepCount];
            int made = 0, unreadable = 0;
            double started = Now;
            for (int i = 0; i < sweepCount; i++)
            {
                Mesh mesh = sweepMeshes[i];
                if (mesh == null || sweepAssembly[i] < 0) continue;
                if (!mesh.isReadable)
                {
                    unreadable++;
                    continue;
                }
                sweepHull[i] = MakeSweepCollider(i, mesh, true);
                sweepSurface[i] = MakeSweepCollider(i, mesh, false);
                made++;
                if (made % 24 == 0) yield return null;
            }
            WriteLine("SWEEP colliders: " + made + " parts as hull and surface, " + unreadable +
                      " without a readable mesh (boxes only), in " + F((float)(Now - started)) + " s");
        }

        private MeshCollider MakeSweepCollider(int i, Mesh mesh, bool convex)
        {
            var holder = new GameObject(i + (convex ? " hull" : " surface")) { layer = 2 };
            holder.transform.SetParent(sweepRoot.transform, false);
            holder.transform.localScale = sweepScale[i];
            var collider = holder.AddComponent<MeshCollider>();
            collider.convex = convex;
            collider.sharedMesh = mesh;
            return collider.sharedMesh != null ? collider : null;
        }

        private bool IsDrawn(int i)
        {
            foreach (Renderer renderer in partRenderers[i])
                if (renderer != null && renderer.enabled && !renderer.forceRenderingOff &&
                    renderer.gameObject.activeInHierarchy)
                    return true;
            return false;
        }

        // How deep two oriented boxes go into each other: their least overlap along the separating axes (each box's
        // three axes and their nine cross products); 0 where one of them separates them.
        private static float Depth(Vector3 ca, Vector3 a0, Vector3 a1, Vector3 a2, Vector3 ea, Vector3 cb,
            Vector3 b0, Vector3 b1, Vector3 b2, Vector3 eb)
        {
            Vector3 t = cb - ca;
            float least = float.PositiveInfinity;
            if (!Overlap(a0, t, a0, a1, a2, ea, b0, b1, b2, eb, ref least)) return 0f;
            if (!Overlap(a1, t, a0, a1, a2, ea, b0, b1, b2, eb, ref least)) return 0f;
            if (!Overlap(a2, t, a0, a1, a2, ea, b0, b1, b2, eb, ref least)) return 0f;
            if (!Overlap(b0, t, a0, a1, a2, ea, b0, b1, b2, eb, ref least)) return 0f;
            if (!Overlap(b1, t, a0, a1, a2, ea, b0, b1, b2, eb, ref least)) return 0f;
            if (!Overlap(b2, t, a0, a1, a2, ea, b0, b1, b2, eb, ref least)) return 0f;
            if (!Overlap(Vector3.Cross(a0, b0), t, a0, a1, a2, ea, b0, b1, b2, eb, ref least)) return 0f;
            if (!Overlap(Vector3.Cross(a0, b1), t, a0, a1, a2, ea, b0, b1, b2, eb, ref least)) return 0f;
            if (!Overlap(Vector3.Cross(a0, b2), t, a0, a1, a2, ea, b0, b1, b2, eb, ref least)) return 0f;
            if (!Overlap(Vector3.Cross(a1, b0), t, a0, a1, a2, ea, b0, b1, b2, eb, ref least)) return 0f;
            if (!Overlap(Vector3.Cross(a1, b1), t, a0, a1, a2, ea, b0, b1, b2, eb, ref least)) return 0f;
            if (!Overlap(Vector3.Cross(a1, b2), t, a0, a1, a2, ea, b0, b1, b2, eb, ref least)) return 0f;
            if (!Overlap(Vector3.Cross(a2, b0), t, a0, a1, a2, ea, b0, b1, b2, eb, ref least)) return 0f;
            if (!Overlap(Vector3.Cross(a2, b1), t, a0, a1, a2, ea, b0, b1, b2, eb, ref least)) return 0f;
            if (!Overlap(Vector3.Cross(a2, b2), t, a0, a1, a2, ea, b0, b1, b2, eb, ref least)) return 0f;
            return float.IsPositiveInfinity(least) ? 0f : least;
        }

        // The overlap of the two boxes' shadows on the axis (false: none, the axis separates them); a degenerate axis
        // (parallel edges) is skipped.
        private static bool Overlap(Vector3 axis, Vector3 t, Vector3 a0, Vector3 a1, Vector3 a2, Vector3 ea, Vector3 b0,
            Vector3 b1, Vector3 b2, Vector3 eb, ref float least)
        {
            float length = axis.sqrMagnitude;
            if (length < 1e-10f) return true;
            axis /= Mathf.Sqrt(length);
            float ra = ea.x * Mathf.Abs(Vector3.Dot(a0, axis)) + ea.y * Mathf.Abs(Vector3.Dot(a1, axis)) +
                       ea.z * Mathf.Abs(Vector3.Dot(a2, axis));
            float rb = eb.x * Mathf.Abs(Vector3.Dot(b0, axis)) + eb.y * Mathf.Abs(Vector3.Dot(b1, axis)) +
                       eb.z * Mathf.Abs(Vector3.Dot(b2, axis));
            float overlap = ra + rb - Mathf.Abs(Vector3.Dot(t, axis));
            if (overlap <= 0f) return false;
            if (overlap < least) least = overlap;
            return true;
        }

        // The pairs found, by pairs of assemblies, worst first (each with its worst pair of parts and the stage it was
        // in), and how many part pairs in all.
        private void EndSweep(string label)
        {
            Time.captureDeltaTime = 0f;
            WriteSweep("SWEEP " + label, "by their meshes", sweepHits);
            WriteSweep("SWEEP " + label + " boxes only", "by their boxes (a part without a readable mesh)",
                sweepBoxOnly);
        }

        private void WriteSweep(string head, string how, Dictionary<long, SweepHit> hits)
        {
            var worst = new Dictionary<long, SweepHit>();
            var counts = new Dictionary<long, int>();
            foreach (SweepHit hit in hits.Values)
            {
                int a = sweepAssembly[hit.A], b = sweepAssembly[hit.B];
                long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
                counts.TryGetValue(key, out int count);
                counts[key] = count + 1;
                if (!worst.TryGetValue(key, out SweepHit best) || hit.Depth - hit.Rest > best.Depth - best.Rest)
                    worst[key] = hit;
            }
            int still = 0;
            if (hits != sweepStill && sweepStill.Count > 0)
                foreach (long key in hits.Keys)
                    if (sweepStill.ContainsKey(key)) still++;
            var order = new List<KeyValuePair<long, SweepHit>>(worst);
            order.Sort((x, y) => (y.Value.Depth - y.Value.Rest).CompareTo(x.Value.Depth - x.Value.Rest));
            var line = new StringBuilder(head + ": " + hits.Count + " pairs of parts of different assemblies came " +
                                         "more than " + F(SweepAllowance) + " m deeper into each other than at rest " +
                                         how + ", in " + order.Count + " pairs of assemblies (" + sweepFrames +
                                         " frames of " + F(SweepStep) + " s, " + sweepTests +
                                         " box pairs tested; target none)" +
                                         (still > 0 ? "; " + still + " of the part pairs stand so in the exploded " +
                                                      "showcase itself (STILL)" : ""));
            for (int k = 0; k < order.Count && k < SweepListed; k++)
            {
                SweepHit hit = order[k].Value;
                line.Append(k == 0 ? ": " : "; ")
                    .Append(hit.Stage >= 0 ? (hit.Stage + 1) + " " + m.GetAssemblyStage(hit.Stage) : "still")
                    .Append(' ').Append(PartName(hit.A)).Append(" / ").Append(PartName(hit.B)).Append(' ')
                    .Append(F(hit.Depth - hit.Rest)).Append(" m deeper (").Append(F(hit.Rest)).Append(" at rest, ")
                    .Append(counts[order[k].Key]).Append(" part pairs")
                    .Append(hits != sweepStill && sweepStill.ContainsKey(PairKey(hit.A, hit.B)) ? ", in the showcase too)" : ")");
            }
            WriteLine(line.ToString());
        }

        private static long PairKey(int i, int j) => i < j ? ((long)i << 32) | (uint)j : ((long)j << 32) | (uint)i;

        private string PartName(int i)
        {
            int a = sweepAssembly[i];
            string assembly = a >= 0 ? sweepAssemblies[a].NameEnglish : "none";
            return (partTransforms[i] != null ? partTransforms[i].name : "?") + " [" + assembly + ", stage " +
                   (sweepStage[i] + 1) + "]";
        }

        // -------------------------------------------------------------- the HUD

        // The HUD's panels hide through its own switch where it has one, else its canvases go off for the shots; the
        // shot camera leaves the UI layer out either way.
        private void HideHud()
        {
            Type type = typeof(ICarExplorerModel).Assembly.GetType("CarExplorerHud");
            PropertyInfo instance = type?.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static);
            MethodInfo setHidden = type?.GetMethod("SetPanelsHidden", BindingFlags.Public | BindingFlags.Instance,
                null, new[] { typeof(bool) }, null);
            PropertyInfo hidden = type?.GetProperty("PanelsHidden", BindingFlags.Public | BindingFlags.Instance);
            hud = instance?.GetValue(null) as Behaviour;
            if (hud != null && setHidden != null)
            {
                bool already = hidden != null && hidden.GetValue(hud) is bool flag && flag;
                if (!already)
                {
                    setHidden.Invoke(hud, new object[] { true });
                    hudHidden = true;
                }
                return;
            }
            GameObject root = GameObject.Find("Car Explorer HUD");
            if (root == null) return;
            foreach (Canvas canvas in root.GetComponentsInChildren<Canvas>())
            {
                if (!canvas.enabled) continue;
                canvas.enabled = false;
                hiddenCanvases.Add(canvas);
            }
        }

        private void ShowHud()
        {
            if (hudHidden && hud != null)
            {
                MethodInfo setHidden = hud.GetType().GetMethod("SetPanelsHidden", BindingFlags.Public | BindingFlags.Instance,
                    null, new[] { typeof(bool) }, null);
                setHidden?.Invoke(hud, new object[] { false });
            }
            hudHidden = false;
            foreach (Canvas canvas in hiddenCanvases)
                if (canvas != null) canvas.enabled = true;
            hiddenCanvases.Clear();
        }

        // -------------------------------------------------------------- the fixed angles

        // World-space poses, the same before and after a change (hero centre (1.079, 0.525, 2.238), the car faces +z,
        // right is +x): eye, point looked at and vertical field of view. A1 the visitor's first view (front-left), A2 a
        // low front-left three-quarter close up, A3 the right profile, A4 high at the rear-left three-quarter, A5 the
        // engine bay from above the front, A6 the front-left wheel and brake corner, A7 the desktop spawn (the editor
        // view), A8 the lower front bumper.
        private static readonly string[] FixedNames = { "A1", "A2", "A3", "A4", "A5", "A6", "A7", "A8" };
        private static readonly Vector3[] FixedEyes =
        {
            new Vector3(-2.00f, 1.55f, 5.89f), new Vector3(-1.55f, 1.35f, 5.35f), new Vector3(6.60f, 1.35f, 2.24f),
            new Vector3(-3.82f, 3.80f, -3.64f), new Vector3(0.49f, 1.93f, 5.76f), new Vector3(-2.29f, 1.18f, 4.89f),
            new Vector3(4.30f, 3.30f, 7.30f), new Vector3(2.35f, 0.62f, 6.55f)
        };
        private static readonly Vector3[] FixedLooks =
        {
            new Vector3(1.08f, 0.98f, 2.24f), new Vector3(1.08f, 0.95f, 2.10f), new Vector3(1.08f, 1.05f, 2.24f),
            new Vector3(1.08f, 0.98f, 2.24f), new Vector3(1.07f, 0.61f, 3.96f), new Vector3(-0.36f, 0.44f, 3.49f),
            new Vector3(0.94f, 0.92f, 1.63f), new Vector3(1.08f, 0.32f, 4.35f)
        };
        private static readonly float[] FixedFov = { 50f, 50f, 40f, 50f, 50f, 50f, 47f, 35f };
        // The studio rig's four lights (a contract with the lighting setup, the exhibit lighting and the ambient motion).
        private static readonly string[] RigLights =
            { "Showroom Key Spot", "Showroom Rim Spot", "Showroom Rim Spot Right", "Showroom Side Fill" };

        // Rest (A1-A8), X-ray (A1, A5, A7), exploded (A1-A7) and 1.6 s into the fourth assembly stage (A1, A3); the
        // exhibit lighting's fade has finished before each still state is shot.
        private IEnumerator FixedAngles()
        {
            float fov = shotCamera.fieldOfView;
            try
            {
                yield return Settle(20f);
                yield return Wait(0.3f, 10);
                ShootFixed("rest", 0, 1, 2, 3, 4, 5, 6, 7);

                m.SetView(CarExplorerView.XRay);
                yield return Settle(20f);
                yield return Wait(1.2f, 10);
                ShootFixed("xray", 0, 4, 6);

                m.ResetAll();
                yield return Settle(20f);
                m.SetView(CarExplorerView.Exploded);
                yield return Settle(20f);
                yield return Wait(1.5f, 10);
                ShootFixed("exploded", 0, 1, 2, 3, 4, 5, 6);

                yield return FixedStage4();
            }
            finally
            {
                shotCamera.fieldOfView = fov;
            }
        }

        // The assembly from the exploded showcase in fixed steps of game time (as the sweep runs it), shot ShotInto into
        // its fourth stage (the V6 coming down), then stopped.
        private IEnumerator FixedStage4()
        {
            if (!m.CanPlayAssembly)
            {
                Fail("fixed angles: the assembly sequence cannot start from the exploded showcase");
                yield break;
            }
            bool shot = false;
            Time.captureDeltaTime = SweepStep;
            try
            {
                // Every frame of the sequence in the fixed step, its first included: the parts stand in the same place
                // at the shot in every run.
                yield return null;
                yield return null;
                m.PlayAssembly(true);
                if (!m.AssemblyPlaying)
                {
                    Fail("fixed angles: PlayAssembly(true) did not start");
                    yield break;
                }
                int stage = int.MinValue;
                double stageStart = Time.timeAsDouble;
                double end = Now + 150.0;
                while (m.AssemblyPlaying && Now < end)
                {
                    int current = m.AssemblyStage;
                    if (current != stage)
                    {
                        stage = current;
                        stageStart = Time.timeAsDouble;
                    }
                    if (current == 3 && Time.timeAsDouble - stageStart >= ShotInto)
                    {
                        ShootFixed("stage4", 0, 2);
                        shot = true;
                        break;
                    }
                    yield return null;
                }
                if (!shot) Fail("fixed angles: the fourth assembly stage was not reached");
                if (m.AssemblyPlaying) m.StopAssembly();
            }
            finally
            {
                Time.captureDeltaTime = 0f;
            }
            yield return Settle(20f);
        }

        private void ShootFixed(string state, params int[] angles)
        {
            WriteFixedState(state);
            shotCamera.orthographic = false;
            foreach (int i in angles)
            {
                shotCamera.fieldOfView = FixedFov[i];
                Vector3 eye = FixedEyes[i];
                shotCamera.transform.SetPositionAndRotation(eye, Quaternion.LookRotation(FixedLooks[i] - eye, Vector3.up));
                RenderNow("fixed_" + state + "_" + FixedNames[i] + ".png", eye);
            }
        }

        // The quality level, the view and the rig lights as shot.
        private void WriteFixedState(string state)
        {
            int level = QualitySettings.GetQualityLevel();
            string[] names = QualitySettings.names;
            var line = new StringBuilder("STATE " + state + ": quality " + level +
                                         (level >= 0 && level < names.Length ? " (" + names[level] + ")" : "") +
                                         ", view " + m.View + ", ExplodeAmount " + F(m.ExplodeAmount) +
                                         ", assembly stage " + m.AssemblyStage + ", ambient motion " +
                                         (AurelleAmbientMotion.Paused ? "paused" : "running") + "; rig lights:");
            GameObject rig = GameObject.Find("Showroom Lighting");
            foreach (string name in RigLights)
            {
                Transform node = rig != null ? rig.transform.Find(name) : null;
                Light light = node != null ? node.GetComponent<Light>() : null;
                line.Append(' ').Append(name).Append(' ');
                if (light == null) line.Append("missing");
                else
                    line.Append(F(light.intensity)).Append(light.isActiveAndEnabled ? "" : " (off)")
                        .Append(light.shadows != LightShadows.None ? " shadow " + F(light.shadowStrength) : "")
                        .Append(" at ").Append(V(node.position));
                line.Append(';');
            }
            WriteLine(line.ToString());
        }

        // -------------------------------------------------------------- the ambient motion at rest

        // The A7 shots 13 s apart must differ by at least this mean absolute difference (of 255) over the hero car's
        // box on the screen: the paint's highlights moved (the street traffic outside moves too, so the whole frame is
        // only noted). Two shots of the same state differ by under 0.4 (the fixed angles' determinism).
        private const double MinHighlightMove = 2.0;
        // 6.5 s of game time: the swing at its largest (+28 degrees on the left rim); 13 s more: -28 degrees.
        private const int SwingQuarterFrames = 195;
        private const int SwingHalfFrames = 390;
        private const int GcFrames = 60;

        private IEnumerator AmbientMotion()
        {
            float fov = shotCamera.fieldOfView;
            var sweep = Object.FindAnyObjectByType<AurelleHeroLightSweep>();
            var drift = Object.FindAnyObjectByType<AurelleDisplayDrift>();
            WriteLine("ambient motion: rim sweep " + (sweep == null ? "missing" :
                          (sweep.isActiveAndEnabled ? "enabled" : "disabled") + (sweep.Ready ? ", ready" : ", not ready") +
                          ", pivot " + V(sweep.Pivot)) + "; poster drift " + (drift == null ? "missing" :
                          (drift.isActiveAndEnabled ? "enabled, " : "disabled, ") + drift.ScreenCount + " posters") +
                      "; quality " + QualitySettings.GetQualityLevel() + "; authored rims " +
                      SessionState.GetString(KeyAuthoredRims, ""));
            if (sweep == null || !sweep.Ready) Fail("ambient: the rim sweep is not running");
            if (drift == null || drift.ScreenCount != 3) Fail("ambient: the poster drift has not found 3 posters");
            Renderer[] all = Object.FindObjectsByType<Renderer>(FindObjectsSortMode.None);
            ProfilerRecorder gc = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame");
            try
            {
                shotCamera.fieldOfView = FixedFov[6];
                yield return Settle(20f);
                yield return Wait(0.3f, 10);
                Time.captureDeltaTime = SweepStep;

                // Paused (as the tools run): the rims on their authored transforms, no poster with a property block.
                CheckRimsAuthored("paused");
                int pausedBlocks = CountBlocks(all);
                CheckPosterBlocks(drift, false, "paused");
                Color32[] paused = ShootAmbient("ambient_paused_A7.png", 6);
                ShootPosters(drift, "paused");
                yield return MeasureGc(gc, "paused");

                // Running from the swing's start (yaw 0): its largest swing either way, 13 s apart.
                AurelleAmbientMotion.Paused = false;
                yield return Frames(SwingQuarterFrames - GcFrames - 1);
                yield return MeasureGc(gc, "running");
                yield return null;
                float yawA = sweep != null ? sweep.Yaw : 0f;
                WriteRims("running, 6.5 s", sweep, yawA);
                int runningBlocks = CountBlocks(all);
                CheckPosterBlocks(drift, true, "running");
                Check(runningBlocks - pausedBlocks == 3, "ambient: " + (runningBlocks - pausedBlocks) +
                                                         " more renderers with a property block running than paused " +
                                                         "(" + runningBlocks + " against " + pausedBlocks +
                                                         "; 3 expected: the posters, leaving SRP batching)");
                Color32[] early = ShootAmbient("ambient_running_6.5s_A7.png", 6);
                RectInt carBox = CarScreenBox();
                ShootPosters(drift, "running_6.5s");
                yield return Frames(SwingHalfFrames);
                float yawB = sweep != null ? sweep.Yaw : 0f;
                WriteRims("running, 19.5 s", sweep, yawB);
                Color32[] late = ShootAmbient("ambient_running_19.5s_A7.png", 6);
                ShootPosters(drift, "running_19.5s");
                Check(Mathf.Abs(yawA - AurelleHeroLightSweep.Amplitude) < 0.5f &&
                      Mathf.Abs(yawB + AurelleHeroLightSweep.Amplitude) < 0.5f,
                    "ambient: the left rim's swing " + F(yawA) + " deg at 6.5 s and " + F(yawB) + " deg at 19.5 s " +
                    "(expected +" + F(AurelleHeroLightSweep.Amplitude) + " and -" +
                    F(AurelleHeroLightSweep.Amplitude) + ")");
                double whole = Difference(early, late, new RectInt(0, 0, ShotWidth, ShotHeight), out double wholeShare);
                double moved = Difference(early, late, carBox, out double movedShare);
                Check(moved >= MinHighlightMove, "ambient: A7 13 s apart, running: mean absolute difference " +
                                                 moved.ToString("0.###", Inv) + "/255 over the hero car's box " +
                                                 carBox.width + " x " + carBox.height + " px at (" + carBox.x + ", " +
                                                 carBox.y + ") from the bottom left, " +
                                                 (100.0 * movedShare).ToString("0.##", Inv) +
                                                 " % of its pixels off by more than 8 (the highlights moved: at " +
                                                 "least " + MinHighlightMove.ToString("0.#", Inv) + "/255); the " +
                                                 "whole frame " + whole.ToString("0.###", Inv) + "/255, " +
                                                 (100.0 * wholeShare).ToString("0.##", Inv) + " %");

                // Paused again: exactly back, the image equal to the first paused one.
                AurelleAmbientMotion.Paused = true;
                yield return null;
                yield return null;
                CheckRimsAuthored("paused again");
                int backBlocks = CountBlocks(all);
                CheckPosterBlocks(drift, false, "paused again");
                Check(backBlocks == pausedBlocks, "ambient: " + backBlocks + " renderers with a property block paused " +
                                                  "again, " + pausedBlocks + " paused at first");
                Color32[] again = ShootAmbient("ambient_repaused_A7.png", 6);
                // Over the hero car's box (the street outside the glass moves on meanwhile; the whole frame is noted).
                double back = Difference(paused, again, carBox, out double backShare);
                double backWhole = Difference(paused, again, new RectInt(0, 0, ShotWidth, ShotHeight),
                    out double backWholeShare);
                Check(back < 1.0, "ambient: A7 paused again against paused at first: mean absolute difference " +
                                  back.ToString("0.###", Inv) + "/255 over the hero car's box, " +
                                  (100.0 * backShare).ToString("0.##", Inv) + " % of its pixels off by more than 8 " +
                                  "(under 1/255); the whole frame " + backWhole.ToString("0.###", Inv) + "/255, " +
                                  (100.0 * backWholeShare).ToString("0.##", Inv) + " %");
            }
            finally
            {
                gc.Dispose();
                Time.captureDeltaTime = 0f;
                AurelleAmbientMotion.Paused = true;
                shotCamera.fieldOfView = fov;
            }
        }

        private static IEnumerator Frames(int count)
        {
            for (int i = 0; i < count; i++) yield return null;
        }

        private void Check(bool ok, string text)
        {
            if (ok) WriteLine("PASS " + text);
            else Fail(text);
        }

        // A7 (the desktop spawn) with its own field of view; the image's pixels.
        private Color32[] ShootAmbient(string file, int angle)
        {
            shotCamera.orthographic = false;
            shotCamera.fieldOfView = FixedFov[angle];
            Vector3 eye = FixedEyes[angle];
            shotCamera.transform.SetPositionAndRotation(eye, Quaternion.LookRotation(FixedLooks[angle] - eye, Vector3.up));
            return RenderNow(file, eye, true);
        }

        // The rear wall's posters: all three (the wall), and the middle one close up, from the showroom's side.
        private void ShootPosters(AurelleDisplayDrift drift, string state)
        {
            if (drift == null || drift.ScreenCount == 0) return;
            Bounds wall = drift.GetScreen(0).bounds;
            for (int i = 1; i < drift.ScreenCount; i++) wall.Encapsulate(drift.GetScreen(i).bounds);
            MeshRenderer middle = drift.GetScreen(drift.ScreenCount / 2);
            Vector3 facing = Vector3.ProjectOnPlane(middle.transform.forward, Vector3.up);
            if (facing.sqrMagnitude < 1e-6f) facing = Vector3.forward;
            facing.Normalize();
            if (Vector3.Dot(carCenter - wall.center, facing) < 0f) facing = -facing;
            Vector3 right = Vector3.Cross(Vector3.up, facing).normalized;
            const float fov = 40f;
            float tanHalf = Mathf.Tan(0.5f * fov * Mathf.Deg2Rad) * ShotWidth / ShotHeight;
            shotCamera.orthographic = false;
            shotCamera.fieldOfView = fov;
            ShootFacing(wall, facing, right, tanHalf, 1.08f, "ambient_" + state + "_posters.png");
            ShootFacing(middle.bounds, facing, right, tanHalf, 1.2f, "ambient_" + state + "_poster-middle.png");
        }

        private void ShootFacing(Bounds box, Vector3 facing, Vector3 right, float tanHalf, float margin, string file)
        {
            float halfWidth = Mathf.Abs(box.extents.x * right.x) + Mathf.Abs(box.extents.z * right.z);
            Vector3 eye = box.center + facing * (halfWidth * margin / tanHalf);
            shotCamera.transform.SetPositionAndRotation(eye, Quaternion.LookRotation(box.center - eye, Vector3.up));
            RenderNow(file, eye);
        }

        // Each rim's local transform against the one recorded in the editor before Play: equal to the last bit.
        private void CheckRimsAuthored(string when)
        {
            string recorded = SessionState.GetString(KeyAuthoredRims, "");
            GameObject rig = GameObject.Find("Showroom Lighting");
            int found = 0, exact = 0;
            var notes = new StringBuilder();
            foreach (string entry in recorded.Split('|'))
            {
                int at = entry.IndexOf('=');
                if (at <= 0) continue;
                string name = entry.Substring(0, at), values = entry.Substring(at + 1);
                Transform rim = rig != null ? rig.transform.Find(name) : null;
                if (values == "missing")
                {
                    notes.Append(' ').Append(name).Append(rim == null ? " missing (as in the editor);" : " appeared;");
                    continue;
                }
                found++;
                string[] parts = values.Split(',');
                if (rim == null || parts.Length != 7)
                {
                    notes.Append(' ').Append(name).Append(" not found;");
                    continue;
                }
                var authored = new float[7];
                for (int i = 0; i < 7; i++) authored[i] = float.Parse(parts[i], NumberStyles.Float, Inv);
                Vector3 p = rim.localPosition;
                Quaternion q = rim.localRotation;
                float[] now = { p.x, p.y, p.z, q.x, q.y, q.z, q.w };
                float worst = 0f;
                bool same = true;
                for (int i = 0; i < 7; i++)
                {
                    same &= now[i] == authored[i];
                    worst = Mathf.Max(worst, Mathf.Abs(now[i] - authored[i]));
                }
                if (same) exact++;
                notes.Append(' ').Append(name).Append(same ? " exactly authored" : " off by up to " +
                                                             worst.ToString("G4", Inv)).Append(" at ")
                    .Append(V(rim.position)).Append(';');
            }
            Check(found > 0 && exact == found, "ambient " + when + ": " + exact + " of " + found +
                                               " rims exactly on their authored local transforms;" + notes);
        }

        // Each rim's swing round the pivot (the turn of its offset from the pivot, seen from above), against the
        // authored pose.
        private void WriteRims(string when, AurelleHeroLightSweep sweep, float yaw)
        {
            if (sweep == null) return;
            string recorded = SessionState.GetString(KeyAuthoredRims, "");
            var line = new StringBuilder("ambient " + when + ": the sweep's yaw " + F(yaw) + " deg;");
            for (int r = 0; r < 2; r++)
            {
                Transform rim = sweep.GetRim(r);
                line.Append(' ').Append(RimNames[r]);
                int at = recorded.IndexOf(RimNames[r] + "=", StringComparison.Ordinal);
                if (rim == null || at < 0 || rim.parent == null)
                {
                    line.Append(" missing;");
                    continue;
                }
                string values = recorded.Substring(at + RimNames[r].Length + 1).Split('|')[0];
                string[] parts = values.Split(',');
                if (parts.Length != 7)
                {
                    line.Append(" missing;");
                    continue;
                }
                var local = new Vector3(float.Parse(parts[0], NumberStyles.Float, Inv),
                    float.Parse(parts[1], NumberStyles.Float, Inv), float.Parse(parts[2], NumberStyles.Float, Inv));
                Vector3 authored = rim.parent.TransformPoint(local);
                Vector3 from = Vector3.ProjectOnPlane(authored - sweep.Pivot, Vector3.up);
                Vector3 to = Vector3.ProjectOnPlane(rim.position - sweep.Pivot, Vector3.up);
                line.Append(" turned ").Append(F(Vector3.SignedAngle(from, to, Vector3.up))).Append(" deg round the " +
                    "pivot (seen from above, + clockwise), at ").Append(V(rim.position)).Append(';');
            }
            WriteLine(line.ToString());
        }

        private static int CountBlocks(Renderer[] renderers)
        {
            int count = 0;
            foreach (Renderer renderer in renderers)
                if (renderer != null && renderer.HasPropertyBlock())
                    count++;
            return count;
        }

        private void CheckPosterBlocks(AurelleDisplayDrift drift, bool expected, string when)
        {
            if (drift == null) return;
            int with = 0;
            var slots = new StringBuilder();
            for (int i = 0; i < drift.ScreenCount; i++)
            {
                MeshRenderer screen = drift.GetScreen(i);
                if (screen != null && screen.HasPropertyBlock()) with++;
                slots.Append(i > 0 ? ", " : "").Append(drift.GetSlot(i)).Append(" of ")
                    .Append(screen != null ? screen.sharedMaterials.Length : 0);
            }
            Check(with == (expected ? drift.ScreenCount : 0), "ambient " + when + ": " + with + " of " +
                                                               drift.ScreenCount + " posters with a property block " +
                                                               "(material slots " + slots + ")");
        }

        // The managed allocations per frame over GcFrames frames (the editor's own included).
        private IEnumerator MeasureGc(ProfilerRecorder gc, string label)
        {
            if (!gc.Valid)
            {
                WriteLine("NOTE ambient " + label + ": the GC counter is not available here");
                yield break;
            }
            yield return null;
            long total = 0, max = 0;
            int allocating = 0;
            for (int i = 0; i < GcFrames; i++)
            {
                yield return null;
                long bytes = gc.LastValue;
                total += bytes;
                max = Math.Max(max, bytes);
                if (bytes > 0) allocating++;
            }
            WriteLine("ambient " + label + ": managed allocations over " + GcFrames + " frames: " +
                      ((double)total / GcFrames).ToString("0.#", Inv) + " B per frame on average, " + max +
                      " B at most, " + allocating + " frames allocating (Play Mode in the editor, editor included)");
        }

        // The hero car's box (rest) on the shot as the camera stands, in shot pixels from the bottom left (the rows of
        // GetPixels32).
        private RectInt CarScreenBox()
        {
            float xMin = float.MaxValue, yMin = float.MaxValue, xMax = float.MinValue, yMax = float.MinValue;
            Vector3 min = carBounds.min, max = carBounds.max;
            for (int corner = 0; corner < 8; corner++)
            {
                var point = new Vector3((corner & 1) == 0 ? min.x : max.x, (corner & 2) == 0 ? min.y : max.y,
                    (corner & 4) == 0 ? min.z : max.z);
                Vector3 screen = shotCamera.WorldToScreenPoint(point);
                // The camera draws into the target at Supersample times the shot's size.
                float x = screen.x * ShotWidth / shotCamera.pixelWidth, y = screen.y * ShotHeight / shotCamera.pixelHeight;
                xMin = Mathf.Min(xMin, x);
                yMin = Mathf.Min(yMin, y);
                xMax = Mathf.Max(xMax, x);
                yMax = Mathf.Max(yMax, y);
            }
            int x0 = Mathf.Clamp(Mathf.FloorToInt(xMin), 0, ShotWidth - 1), y0 = Mathf.Clamp(Mathf.FloorToInt(yMin), 0,
                ShotHeight - 1);
            int x1 = Mathf.Clamp(Mathf.CeilToInt(xMax), x0 + 1, ShotWidth), y1 = Mathf.Clamp(Mathf.CeilToInt(yMax), y0 + 1,
                ShotHeight);
            return new RectInt(x0, y0, x1 - x0, y1 - y0);
        }

        // The mean absolute difference of two shots in a box (0-255 over the colour channels), and the share of its
        // pixels off by more than 8 in a channel.
        private static double Difference(Color32[] a, Color32[] b, RectInt box, out double share)
        {
            share = 0.0;
            if (a == null || b == null || a.Length != b.Length || a.Length != ShotWidth * ShotHeight || box.width <= 0 ||
                box.height <= 0)
                return -1.0;
            long sum = 0, off = 0;
            for (int y = box.yMin; y < box.yMax; y++)
            for (int x = box.xMin; x < box.xMax; x++)
            {
                int i = y * ShotWidth + x;
                int dr = Math.Abs(a[i].r - b[i].r), dg = Math.Abs(a[i].g - b[i].g), db = Math.Abs(a[i].b - b[i].b);
                sum += dr + dg + db;
                if (dr > 8 || dg > 8 || db > 8) off++;
            }
            long count = (long)box.width * box.height;
            share = (double)off / count;
            return (double)sum / (3.0 * count);
        }

        // -------------------------------------------------------------- rendering

        private void MakeCamera()
        {
            Camera source = m.ViewCamera;
            var holder = new GameObject("Car Explorer Explode Shots Camera");
            shotCamera = holder.AddComponent<Camera>();
            shotCamera.CopyFrom(source);
            shotCamera.enabled = false;
            shotCamera.cullingMask = source.cullingMask & ~(1 << UiLayer);
            shotCamera.fieldOfView = Mathf.Max(source.fieldOfView, 50f);
            shotCamera.nearClipPlane = 0.05f;
            shotCamera.farClipPlane = Mathf.Max(source.farClipPlane, 100f);
            UniversalAdditionalCameraData from = source.GetUniversalAdditionalCameraData();
            UniversalAdditionalCameraData to = shotCamera.GetUniversalAdditionalCameraData();
            to.renderPostProcessing = true;
            to.antialiasing = from.antialiasing;
            to.antialiasingQuality = from.antialiasingQuality;
            to.renderShadows = from.renderShadows;
            to.volumeLayerMask = from.volumeLayerMask;
            to.volumeTrigger = shotCamera.transform;
            to.dithering = from.dithering;
            to.stopNaN = from.stopNaN;
            target = new RenderTexture(ShotWidth * Supersample, ShotHeight * Supersample, 24, RenderTextureFormat.ARGB32,
                RenderTextureReadWrite.sRGB)
            {
                name = "Car Explorer Explode Shot",
                antiAliasing = ShotMsaa,
                filterMode = FilterMode.Bilinear
            };
            target.Create();
            small = new RenderTexture(ShotWidth, ShotHeight, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
            {
                name = "Car Explorer Explode Shot Resolved",
                antiAliasing = 1
            };
            small.Create();
            shotCamera.targetTexture = target;
            shotCamera.aspect = (float)ShotWidth / ShotHeight;
        }

        private Vector3 LookPoint => carCenter + Vector3.up * 0.45f;

        // The three viewpoints round the car, the visitor's eye and the view from above, framed for the state's box.
        private void ShootViews(string state)
        {
            for (int i = 0; i < viewDirections.Length; i++)
                Shoot(state, i);
            ShootVisitor(state);
            if (state != "expand50") ShootTop(state);
        }

        // The car's box in the state shown, plus 10 %.
        private Bounds FrameBox()
        {
            Bounds box = m.TryGetNodeBounds(m.Root, out Bounds whole) ? whole : carBounds;
            box.Expand(box.size * 0.1f);
            return box;
        }

        // From the viewpoint, at its height and distance or further back along the same line where the box would not
        // fit, or the nearest turn round the car (10 degree steps either way) with a clear line to it.
        private void Shoot(string state, int index)
        {
            Bounds box = FrameBox();
            Vector3 look = LookPoint;
            look.y = Mathf.Max(look.y, box.center.y);
            Vector3 chosen = Vector3.zero;
            bool found = false;
            for (int t = 0; t < 9; t++)
            {
                float turn = 10f * ((t + 1) / 2) * (t % 2 == 0 ? 1f : -1f);
                Vector3 direction = Quaternion.AngleAxis(turn, Vector3.up) * viewDirections[index];
                Vector3 away = direction * viewDistances[index] + Vector3.up * (floorTop + viewHeights[index] - look.y);
                Vector3 position = FitAlong(look, away, box);
                if (t == 0) chosen = position;
                if (!IsClear(position, look)) continue;
                chosen = position;
                found = true;
                break;
            }
            if (!found) WriteLine("NOTE " + viewNames[index] + ": no clear line within 40 degrees; shot from the first");
            Render(chosen, look, "explode_" + state + "_" + viewNames[index] + ".png");
        }

        // The point on the line from `look` along `away` (at least its length) from which the box fills the frame.
        private Vector3 FitAlong(Vector3 look, Vector3 away, Bounds box)
        {
            float length = away.magnitude;
            Vector3 unit = away / length;
            Quaternion rotation = Quaternion.LookRotation(-unit, Vector3.up);
            for (float distance = length; distance < 16f; distance += 0.25f)
            {
                shotCamera.transform.SetPositionAndRotation(look + unit * distance, rotation);
                bool inside = true;
                for (int i = 0; i < 8 && inside; i++)
                {
                    Vector3 corner = box.center + Vector3.Scale(box.extents,
                        new Vector3((i & 1) == 0 ? -1f : 1f, (i & 2) == 0 ? -1f : 1f, (i & 4) == 0 ? -1f : 1f));
                    Vector3 point = shotCamera.WorldToViewportPoint(corner);
                    inside = point.z > shotCamera.nearClipPlane && point.x >= 0f && point.x <= 1f && point.y >= 0f &&
                             point.y <= 1f;
                }
                if (inside) return look + unit * distance;
            }
            return look + unit * 16f;
        }

        // What the visitor sees from where they stand, at a standing eye height, looking at the car's box.
        private void ShootVisitor(string state)
        {
            if (!hasStand) return;
            Bounds box = FrameBox();
            Vector3 look = LookPoint;
            look.y = Mathf.Max(look.y, box.center.y);
            Render(standPoint + Vector3.up * EyeHeight, look, "explode_" + state + "_visitor.png");
        }

        // Straight down (orthographic, the car's front to the right), under the ceiling, the state's box filling it.
        private void ShootTop(string state)
        {
            Bounds box = FrameBox();
            float height = box.max.y + 1.5f;
            Vector3 from = new Vector3(box.center.x, box.max.y + 0.05f, box.center.z);
            if (Physics.Raycast(from, Vector3.up, out RaycastHit hit, 10f, Physics.DefaultRaycastLayers,
                    QueryTriggerInteraction.Ignore))
                height = Mathf.Min(height, hit.point.y - 0.05f);
            Vector3 up = Vector3.Cross(Vector3.down, carForward);
            float across = 2f * (Mathf.Abs(box.extents.x * carRight.x) + Mathf.Abs(box.extents.z * carRight.z));
            float along = 2f * (Mathf.Abs(box.extents.x * carForward.x) + Mathf.Abs(box.extents.z * carForward.z));
            shotCamera.orthographic = true;
            shotCamera.orthographicSize = Mathf.Max(across * 0.5f, along * 0.5f / shotCamera.aspect);
            try
            {
                Vector3 position = new Vector3(box.center.x, height, box.center.z);
                shotCamera.transform.SetPositionAndRotation(position, Quaternion.LookRotation(Vector3.down, up));
                RenderNow("explode_" + state + "_top.png", position);
            }
            finally
            {
                shotCamera.orthographic = false;
            }
        }

        private void ShootCloseUps()
        {
            CarStructureNode wheel = null, engine = null;
            float front = float.NegativeInfinity;
            foreach (CarStructureNode node in nodes)
            {
                if (node.Kind != CarNodeKind.Assembly) continue;
                if (!m.TryGetNodeBounds(node, out Bounds bounds)) continue;
                if (node.SystemName == "Wheels" && restNodeBounds.TryGetValue(node, out Bounds rest) &&
                    Vector3.Dot(rest.center - carCenter, carRight) < 0f)
                {
                    float along = Vector3.Dot(rest.center - carCenter, carForward);
                    if (along > front)
                    {
                        front = along;
                        wheel = node;
                    }
                }
                if (node.Id == "powertrain.engine" || node.NameEnglish == "V6 Engine")
                    engine = node;
            }
            if (wheel != null && m.TryGetNodeBounds(wheel, out Bounds wheelBox))
            {
                Vector3 direction = (-carRight * 0.75f + carForward * 0.55f + Vector3.up * 0.3f).normalized;
                Render(wheelBox.center + direction * 2.5f, wheelBox.center, "explode_exploded_wheel-closeup.png");
            }
            else WriteLine("NOTE no front-left wheel found for the close-up");
            // The left door and the front wheel beside it, from the front-left and a little above, 3 m away.
            CarStructureNode door = nodes.Find(n => n.Kind == CarNodeKind.Assembly && n.NameEnglish == "Left Door");
            if (door != null && m.TryGetNodeBounds(door, out Bounds doorBox))
            {
                Vector3 direction = (-carRight * 0.8f + carForward * 0.55f + Vector3.up * 0.25f).normalized;
                Render(doorBox.center + direction * 3f, doorBox.center, "explode_exploded_door-closeup.png");
            }
            else WriteLine("NOTE no left door found for the close-up");
            // The bay from above the front, a little to the left: an eye 1.9 m over the floor looking 35 degrees down,
            // under the lifted front section.
            if (engine != null && m.TryGetNodeBounds(engine, out Bounds engineBox))
            {
                Vector3 ahead = (carForward * 0.95f - carRight * 0.3f).normalized;
                float rise = Mathf.Max(0.5f, floorTop + 1.9f - engineBox.center.y);
                float back = rise / Mathf.Tan(35f * Mathf.Deg2Rad);
                Render(engineBox.center + ahead * back + Vector3.up * rise, engineBox.center,
                    "explode_exploded_engine-closeup.png");
            }
            else WriteLine("NOTE no V6 found for the engine bay close-up");
        }

        // A clear line from the viewpoint to the look point: nothing but the car, the floor, walking bodies and
        // triggers in between, and the viewpoint itself in free space.
        private bool IsClear(Vector3 from, Vector3 to)
        {
            if (Physics.CheckSphere(from, 0.25f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                return false;
            Vector3 way = to - from;
            RaycastHit[] hits = Physics.RaycastAll(from, way.normalized, way.magnitude, Physics.DefaultRaycastLayers,
                QueryTriggerInteraction.Ignore);
            foreach (RaycastHit hit in hits)
            {
                Transform node = hit.collider.transform;
                if (node.IsChildOf(carRoot) || hit.collider is CharacterController) continue;
                if (hit.collider.bounds.max.y < floorTop + 0.15f) continue;
                return false;
            }
            return true;
        }

        private void Render(Vector3 position, Vector3 look, string file)
        {
            shotCamera.transform.SetPositionAndRotation(position, Quaternion.LookRotation(look - position, Vector3.up));
            RenderNow(file, position);
        }

        // Renders the shot camera into file; with keepPixels, also returns the image's pixels.
        private Color32[] RenderNow(string file, Vector3 position, bool keepPixels = false)
        {
            shotCamera.Render();
            // The MSAA resolve and a 2:1 box filter (a bilinear tap at the corner shared by four source pixels).
            Graphics.Blit(target, small);
            RenderTexture previous = RenderTexture.active;
            RenderTexture.active = small;
            var image = new Texture2D(ShotWidth, ShotHeight, TextureFormat.RGB24, false);
            image.ReadPixels(new Rect(0f, 0f, ShotWidth, ShotHeight), 0, 0, false);
            image.Apply(false);
            RenderTexture.active = previous;
            Color32[] pixels = keepPixels ? image.GetPixels32() : null;
            File.WriteAllBytes(Path.Combine(Output, file), image.EncodeToPNG());
            Discard(image);
            shots++;
            WriteLine("shot " + file + " from " + V(position));
            return pixels;
        }
    }
}
