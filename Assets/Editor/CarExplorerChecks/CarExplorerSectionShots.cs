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
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using Object = UnityEngine.Object;

/// <summary>
/// Screenshots of the Car Explorer's section view (the cutaway), to judge it by eye, with its numbers and checks.
/// Menu: Aurelle > Checks > Car Explorer Section Shots. Batch, with graphics and without -quit:
///   Unity -batchmode -projectPath PROJECT -executeMethod CarExplorerSectionShots.Run
/// The run opens SampleScene, enters Play Mode on the desktop (an XR start falls back to the desktop first), waits for
/// the explorer, stands the visitor 2.6 m off the car's front-left (the cut opens toward their eye: the front, the
/// left side or the top comes off), hides the HUD's panels and renders the car with a temporary camera (the view
/// camera's settings, post-processing on, 1920 x 1080 filtered down from 3840 x 2160 with 4x MSAA, without the UI
/// layer) from the front-left (5 m away at 1.7 m)
/// and the left side (4.5 m away at 1.5 m), further back along the same line where the car's box would not fit, and a
/// close view of the V6 from above its front-left: the car at rest; the section across the length at 0.35, 0.5 and 0.7,
/// across the width at 0.5, across the height at 0.55; across the width in the X-ray view; and with the front-left
/// wheel taken out (a part the cut hides, drawn where it stands outside the car). Every state writes its numbers
/// (parts hidden and drawn as glass, renderers on the X-ray glass, hidden renderers whose box still takes rays). Then
/// the checks: the cut's glass opacities (a sheet across the car fainter than any other cut part, nothing at the X-ray
/// shell's own in the normal view), the sheet's ruler and its queue before the glass, the framing of a hidden and of a
/// kept node (TryGetNodeBounds), the wheel hidden again once it is back, the slider's gesture (no Changed inside it),
/// the cut's cost (a full classification, a sweep, gesture steps, the selection boxes in batches), the removed side
/// following the eye only once it stays past the plane, a pick from the left that must pass the hidden half, Back (the
/// section before the isolation), the exploded view and ResetAll ending the cut. Then the section goes off and
/// ResetAll runs: every transform under the car must be back in its recorded pose, every renderer in its recorded
/// enabled, forceRenderingOff, shadow and material state without a property block, every collider and grab
/// interactable as recorded (PASS / FAIL). Last, at the Quest's quality level: the low proxy with the cut, and the
/// render counters of the cut's views from a Quest-like camera. Writes section_STATE_VIEW.png and section_stats.txt to
/// $AAC_OUT (default: AAC_Out in the project folder). A batch run exits with 0 on PASS, else 1; the whole run is limited
/// to 10 minutes.
/// </summary>
public static class CarExplorerSectionShots
{
    private const string MenuPath = "Aurelle/Checks/Car Explorer Section Shots";
    private const string ScenePath = "Assets/Scenes/SampleScene.unity";
    private const string LogPrefix = "[Car Explorer Section Shots] ";
    private const string StatsFile = "section_stats.txt";
    private const string KeyActive = "CarExplorerSectionShots.Active";
    private const string KeyBatch = "CarExplorerSectionShots.Batch";
    private const string KeyStart = "CarExplorerSectionShots.Start";
    private const string KeyPhase = "CarExplorerSectionShots.Phase";
    private const string KeyOutput = "CarExplorerSectionShots.Output";
    private const string KeyExitCode = "CarExplorerSectionShots.ExitCode";
    private const string KeyPlayAsked = "CarExplorerSectionShots.PlayAsked";
    private const string KeyLeaveStart = "CarExplorerSectionShots.LeaveStart";
    private const int PhaseEntering = 1;
    private const int PhaseRunning = 2;
    private const int PhaseLeaving = 3;
    private const float GlobalTimeout = 600f;
    private const float EnterPlayTimeout = 120f;
    private const float LeaveTimeout = 60f;
    private const int ShotWidth = 1920;
    private const int ShotHeight = 1080;
    // Every shot is rendered at twice its size with 4x MSAA (URP takes the MSAA count from the target), then resolved
    // and box-filtered 2:1 to ShotWidth x ShotHeight, so thin parts stay continuous.
    private const int Supersample = 2;
    private const int ShotMsaa = 4;
    private const int UiLayer = 5;
    private const string GlassMaterialName = "Car Explorer X-Ray (glass)";
    // The cut's glass opacities (CarExplorerSection: the shell and a sheet across the car, any other cut part, a
    // selected cut part at most).
    private const float SheetOpacity = 0.18f;
    private const float CutOpacity = 0.35f;
    private const float SelectedCutOpacity = 0.5f;
    private static readonly int GlassOpacityId = Shader.PropertyToID("_GlassOpacity");
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // Play Mode reloads the script domain, so the run's state on the way in and out lives in SessionState.
    private static Shots runner;
    private static float lastPlayAsk = -100f;
    private static bool leaveAsked;

    // ------------------------------------------------------------------ entry points

    [MenuItem(MenuPath, false, 502)]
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

    /// <summary>
    /// Batch entry point: -executeMethod CarExplorerSectionShots.Run (with graphics, without -quit). Ends the editor
    /// with exit code 0 when every check passed and the car came back exactly to rest, else 1. Outside batch mode it
    /// runs like the menu item.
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
                output = Path.Combine(Path.GetDirectoryName(Application.dataPath), "AAC_Out");
            output = Path.GetFullPath(output);
            Directory.CreateDirectory(output);
            foreach (string old in Directory.GetFiles(output, "section_*.png"))
                File.Delete(old);
            SessionState.SetString(KeyOutput, output);
            SessionState.SetBool(KeyBatch, exitWhenDone);
            SessionState.SetFloat(KeyStart, (float)EditorApplication.timeSinceStartup);
            File.WriteAllText(StatsPath, "# Car Explorer section shots, " +
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv) + ", Unity " + Application.unityVersion + ", " +
                ScenePath + "\n");
            Scene active = SceneManager.GetActiveScene();
            if (active.path != ScenePath || active.isDirty)
                EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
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
    private static string StatsPath => Path.Combine(Output, StatsFile);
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
            // Scripts edited meanwhile are not picked up (a reload would drop the runner); the editor exits at the end.
            if (SessionState.GetBool(KeyBatch, false)) AssetDatabase.DisallowAutoRefresh();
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
        private int changes;

        private Vector3 carCenter, carForward = Vector3.forward, carRight = Vector3.right;
        private Bounds carBounds;
        private readonly Dictionary<CarStructureNode, Bounds> restNodeBounds = new Dictionary<CarStructureNode, Bounds>();
        private readonly List<CarStructureNode> nodes = new List<CarStructureNode>();
        private CarStructureNode engine, frontLeftWheel, leftDoor, rightDoor;
        private readonly List<Renderer> wheelRenderers = new List<Renderer>();

        // The car's transforms, renderers, colliders and grab interactables as found at rest (the comparison at the
        // end), and the transforms that change by themselves at rest (left out).
        private Transform[] transforms;
        private Vector3[] restPositions, restScales;
        private Quaternion[] restRotations;
        private bool[] restActive, noise;
        private Renderer[] renderers;
        private bool[] restEnabled, restForcedOff, restBlocks;
        private ShadowCastingMode[] restShadows;
        private Material[][] restMaterials;
        private Collider[] colliders;
        private bool[] restColliders;
        private XRGrabInteractable[] grabs;
        private bool[] restGrabs;

        private int shots;
        private bool checksPassed = true;
        private bool hasStand;
        private Vector3 standPoint;
        private float standYaw;
        private const float EyeHeight = 1.6f;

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
            if (m != null) m.Changed -= CountChange;
            ShowHud();
            if (shotCamera != null) shotCamera.targetTexture = null;
            ReleaseTarget(target);
            ReleaseTarget(small);
            target = small = null;
            if (shotCamera != null) Discard(shotCamera.gameObject);
            AurelleAmbientMotion.Paused = false;
            // A run cut short in the Low measurement.
            ReleaseFineDetail();
            if (batchesRecorder.Valid) batchesRecorder.Dispose();
            if (setPassRecorder.Valid) setPassRecorder.Dispose();
            if (trianglesRecorder.Valid) trianglesRecorder.Dispose();
            if (questCamera != null) Discard(questCamera.gameObject);
            if (questTarget != null)
            {
                questTarget.Release();
                Discard(questTarget);
            }
            if (qualityBefore >= 0) QualitySettings.SetQualityLevel(qualityBefore, false);
        }

        private static void Discard(Object item)
        {
            if (item == null) return;
            if (Application.isPlaying) Object.Destroy(item);
            else Object.DestroyImmediate(item);
        }

        private static void ReleaseTarget(RenderTexture texture)
        {
            if (texture == null) return;
            if (RenderTexture.active == texture) RenderTexture.active = null;
            texture.Release();
            Discard(texture);
        }

        private void CountChange() => changes++;

        private void Check(bool ok, string text)
        {
            if (!ok) checksPassed = false;
            WriteLine((ok ? "CHECK ok " : "CHECK FAIL ") + text);
        }

        // -------------------------------------------------------------- the run

        private IEnumerator Run()
        {
            // The rims' sweep and the posters' drift stand still at their authored state: the shots are repeatable.
            AurelleAmbientMotion.Paused = true;
            double end = Now + 90.0;
            while (Now < end && (CarExplorerModels.Current == null || CarExplorerModels.Current.Root == null))
                yield return null;
            m = CarExplorerModels.Current;
            controller = m as CarExplorerController;
            if (m == null || m.Root == null || controller == null)
            {
                WriteLine("FAIL no Car Explorer with a structure tree registered within 90 s");
                yield break;
            }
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
            FindNodes();
            StandAway();
            yield return Settle(10f);
            yield return Wait(0.3f, 10);

            Record();
            yield return Wait(0.5f, 30);
            MarkNoise();
            WriteLine("car " + F(carBounds.size.x) + " x " + F(carBounds.size.y) + " x " + F(carBounds.size.z) +
                      " m (world), " + transforms.Length + " transforms, " + renderers.Length + " renderers, " +
                      colliders.Length + " colliders, " + grabs.Length + " grab interactables");
            WriteNodeExtents();
            m.Changed += CountChange;
            Check(m.CanSection, "CanSection is true in the normal view at rest");

            HideHud();
            MakeCamera();
            Shoot("rest", true, false, false);

            // The cuts: across the length, the width and the height.
            m.SetSectionAxis(CarExplorerSectionAxis.Length);
            m.SetSectionPosition(0.35f);
            changes = 0;
            m.SetSection(true);
            Check(m.SectionActive && changes > 0, "SetSection(true) turns the section on and raises Changed");
            yield return Settle(10f);
            yield return Cut("length35", CarExplorerSectionAxis.Length, 0.35f, false);
            yield return Cut("length50", CarExplorerSectionAxis.Length, 0.5f, false);
            yield return Cut("length70", CarExplorerSectionAxis.Length, 0.7f, true);
            yield return Cut("width50", CarExplorerSectionAxis.Width, 0.5f, true);
            ShootRuler("width50");
            CheckFraming();
            yield return Cut("height55", CarExplorerSectionAxis.Height, 0.55f, true);

            // The X-ray view keeps the cut.
            m.SetSectionAxis(CarExplorerSectionAxis.Width);
            m.SetSectionPosition(0.5f);
            m.SetView(CarExplorerView.XRay);
            yield return Settle(20f);
            Check(m.SectionActive && m.View == CarExplorerView.XRay, "the X-ray view keeps the section");
            yield return Cut("xray-width50", CarExplorerSectionAxis.Width, 0.5f, true);
            m.SetView(CarExplorerView.Normal);
            yield return Settle(20f);

            // A part the cut hides, taken out: drawn where it stands, outside the car; hidden again once it is back.
            yield return TakeOutWheel();

            yield return CheckGesture();
            yield return CheckCost();
            yield return CheckFollowEye();
            yield return CheckPick();
            yield return CheckEnds();

            // Off, then ResetAll: every transform, renderer, collider and grab as recorded at the start.
            ShowHud();
            m.SetSection(false);
            yield return Settle(20f);
            m.ResetAll();
            yield return Settle(30f);
            yield return Wait(0.3f, 10);
            m.Changed -= CountChange;
            bool restored = CompareRest();
            // After the comparison: the Quest level's proxies with the cut (a quality switch for the test only).
            yield return CheckLowProxy();
            yield return MeasureLow();
            WriteLine(shots + " shots written");
            Passed = restored && checksPassed;
            WriteLine((Passed ? "PASS" : "FAIL") + " section shots: checks " + (checksPassed ? "passed" : "FAILED") +
                      ", restore " + (restored ? "exact" : "NOT exact"));
        }

        // One state: the axis and the place, the parts settled, the numbers, and its shots.
        private IEnumerator Cut(string state, CarExplorerSectionAxis axis, float position, bool engineView)
        {
            m.SetSectionAxis(axis);
            m.SetSectionPosition(position);
            yield return Settle(15f);
            yield return Wait(0.2f, 5);
            yield return DrainBoxes();
            Check(m.SectionActive && m.SectionAxis == axis && Mathf.Approximately(m.SectionPosition, position),
                state + ": the section is on across the " + axis + " at " + F(m.SectionPosition));
            WriteState(state);
            Shoot(state, true, true, engineView);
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

        // The cut's selection boxes switch in batches: frames until none waits (at most 2 s).
        private IEnumerator DrainBoxes()
        {
            double end = Now + 2.0;
            while (controller.SectionBoxBacklog > 0 && Now < end) yield return null;
            if (controller.SectionBoxBacklog > 0)
                WriteLine("NOTE " + controller.SectionBoxBacklog + " selection boxes still wait for their switch");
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
        }

        private void FindNodes()
        {
            float front = float.NegativeInfinity;
            foreach (CarStructureNode node in nodes)
            {
                if (node.Kind != CarNodeKind.Assembly) continue;
                if (node.Id == "powertrain.engine" || node.NameEnglish == "V6 Engine") engine = node;
                if (node.NameEnglish == "Left Door") leftDoor = node;
                if (node.NameEnglish == "Right Door") rightDoor = node;
                if (node.SystemName == "Wheels" && restNodeBounds.TryGetValue(node, out Bounds rest) &&
                    Vector3.Dot(rest.center - carCenter, carRight) < 0f)
                {
                    float along = Vector3.Dot(rest.center - carCenter, carForward);
                    if (along > front)
                    {
                        front = along;
                        frontLeftWheel = node;
                    }
                }
            }
            WriteLine("nodes: V6 " + Name(engine) + ", front-left wheel " + Name(frontLeftWheel) + ", left door " +
                      Name(leftDoor) + ", right door " + Name(rightDoor));
        }

        private static string Name(CarStructureNode node) => node != null ? node.NameEnglish : "not found";

        // Where the main assemblies stand along the car's axes, as shares of its box (the section's 0..1).
        private void WriteNodeExtents()
        {
            var line = new StringBuilder("EXTENTS shares of the car's box (length rear to front, width left to right, " +
                                         "height floor to roof):");
            foreach (CarStructureNode node in nodes)
            {
                if (node.Kind != CarNodeKind.Assembly || node.PartCount < 3 ||
                    !restNodeBounds.TryGetValue(node, out Bounds box))
                    continue;
                line.Append("; ").Append(node.NameEnglish).Append(" L ").Append(Share(box, carForward))
                    .Append(" W ").Append(Share(box, carRight)).Append(" H ").Append(Share(box, Vector3.up));
            }
            WriteLine(line.ToString());
        }

        private string Share(Bounds box, Vector3 axis)
        {
            GetExtent(carBounds, axis, out float carMin, out float carMax);
            GetExtent(box, axis, out float min, out float max);
            float length = Mathf.Max(0.01f, carMax - carMin);
            return F((min - carMin) / length) + ".." + F((max - carMin) / length);
        }

        private static void GetExtent(Bounds box, Vector3 axis, out float min, out float max)
        {
            float center = Vector3.Dot(box.center, axis);
            Vector3 e = box.extents;
            float half = Mathf.Abs(e.x * axis.x) + Mathf.Abs(e.y * axis.y) + Mathf.Abs(e.z * axis.z);
            min = center - half;
            max = center + half;
        }

        // The visitor stands 2.6 m beyond the car's reach on its front-left, facing the car.
        private void StandAway()
        {
            if (walk == null || walk.Body == null) return;
            Vector3 direction = (carForward * Mathf.Cos(40f * Mathf.Deg2Rad) -
                                 carRight * Mathf.Sin(40f * Mathf.Deg2Rad)).normalized;
            float radius = Mathf.Max(carBounds.extents.x, carBounds.extents.z);
            for (int k = 0; k < 8; k++)
            {
                float angle = 15f * ((k + 1) / 2) * (k % 2 == 0 ? 1f : -1f);
                Vector3 way = Quaternion.AngleAxis(angle, Vector3.up) * direction;
                Vector3 at = carCenter + way * (radius + 2.6f);
                if (!Physics.Raycast(new Vector3(at.x, carBounds.min.y + 1.2f, at.z), Vector3.down, out RaycastHit hit,
                        3f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                    continue;
                if (hit.collider.transform.IsChildOf(carRoot)) continue;
                if (Physics.CheckCapsule(hit.point + Vector3.up * 0.4f, hit.point + Vector3.up * 1.6f, 0.3f,
                        Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                    continue;
                standYaw = Mathf.Atan2(-way.x, -way.z) * Mathf.Rad2Deg;
                walk.PlaceBody(hit.point, standYaw);
                hasStand = true;
                standPoint = hit.point;
                WriteLine("visitor stands at " + V(hit.point) + ", " + F(radius + 2.6f) + " m from the car's centre");
                return;
            }
            WriteLine("NOTE no free stand found; the visitor stays at the spawn");
        }

        // -------------------------------------------------------------- the numbers

        private void WriteState(string state)
        {
            int forcedOff = 0, glass = 0, boxOn = 0, sheets = 0, cuts = 0, fainter = 0, selected = 0, stronger = 0;
            var block = new MaterialPropertyBlock();
            foreach (Renderer renderer in carRoot.GetComponentsInChildren<Renderer>(true))
            {
                if (renderer.name.StartsWith("Car Explorer", StringComparison.Ordinal)) continue;
                if (renderer.forceRenderingOff)
                {
                    forcedOff++;
                    Collider own = renderer.GetComponent<Collider>();
                    if (own != null && own.enabled) boxOn++;
                }
                Material[] materials = renderer.sharedMaterials;
                for (int i = 0; i < materials.Length; i++)
                {
                    if (materials[i] == null || materials[i].name != GlassMaterialName) continue;
                    glass++;
                    renderer.GetPropertyBlock(block, i);
                    float opacity = block.GetFloat(GlassOpacityId);
                    if (Mathf.Abs(opacity - SheetOpacity) < 0.001f) sheets++;
                    else if (Mathf.Abs(opacity - CutOpacity) < 0.001f) cuts++;
                    else if (opacity < CutOpacity) fainter++;
                    else if (opacity <= SelectedCutOpacity + 0.001f) selected++;
                    else stronger++;
                    break;
                }
            }
            GameObject plane = GameObject.Find("Car Explorer Section Plane");
            float side = ReadSide();
            WriteLine("STATE " + state + ": " + m.SectionAxis + " at " + F(m.SectionPosition) + ", removed side " +
                      RemovedSide(m.SectionAxis, side) + ", view " + m.View + "; " + controller.SectionHiddenCount +
                      " parts hidden (" + forcedOff + " renderers off), " + controller.SectionGlassCount +
                      " parts cut as glass (" + glass + " renderers on the glass); plane " +
                      (plane != null && plane.activeInHierarchy ? "shown" : "MISSING"));
            Check(boxOn == 0, state + ": no hidden renderer keeps a box that takes rays (" + boxOn + ")");
            Check(plane != null && plane.activeInHierarchy, state + ": the section plane is shown");
            WriteLine("GLASS " + state + ": " + sheets + " renderers at the shell's and sheets' " + F(SheetOpacity) + ", " +
                      cuts + " at the cut's " + F(CutOpacity) + ", " + fainter + " fainter, " + selected +
                      " selected (at most " + F(SelectedCutOpacity) + "), " + stronger + " stronger (the X-ray shell's own)");
            if (m.View == CarExplorerView.Normal)
                Check(stronger == 0 && glass > 0, state + ": in the normal view every glass renderer is the cut's (" +
                                                  stronger + " above " + F(SelectedCutOpacity) + ")");
            if (plane != null)
            {
                MeshFilter filter = plane.GetComponent<MeshFilter>();
                Renderer sheet = plane.GetComponent<Renderer>();
                int indices = filter != null && filter.sharedMesh != null ? (int)filter.sharedMesh.GetIndexCount(0) : 0;
                int ticks = (indices - 30) / 6;
                Check(ticks > 20 && sheet != null && sheet.sharedMaterial != null &&
                      sheet.sharedMaterial.renderQueue == (int)RenderQueue.Transparent - 1,
                    state + ": the sheet has its ruler (" + ticks + " ticks) and draws before the glass (queue " +
                    (sheet != null && sheet.sharedMaterial != null ? sheet.sharedMaterial.renderQueue : 0) + ")");
            }
        }

        private float ReadSide()
        {
            FieldInfo field = typeof(CarExplorerController).GetField("sectionSide",
                BindingFlags.NonPublic | BindingFlags.Instance);
            return field != null && field.GetValue(controller) is float side ? side : 0f;
        }

        private static string RemovedSide(CarExplorerSectionAxis axis, float side)
        {
            bool high = side > 0f;
            return axis == CarExplorerSectionAxis.Length ? (high ? "front" : "rear")
                : axis == CarExplorerSectionAxis.Width ? (high ? "right" : "left") : (high ? "top" : "bottom");
        }

        // With the left half off: the left door has nothing to frame, the right door its own box.
        private void CheckFraming()
        {
            if (leftDoor == null || rightDoor == null)
            {
                WriteLine("NOTE no doors found for the framing check");
                return;
            }
            bool left = m.TryGetNodeBounds(leftDoor, out _);
            bool right = m.TryGetNodeBounds(rightDoor, out _);
            Check(!left && right, "framing with the left half off: left door " + (left ? "framed" : "not framed") +
                                  ", right door " + (right ? "framed" : "not framed"));
        }

        // -------------------------------------------------------------- the checks

        private IEnumerator TakeOutWheel()
        {
            if (frontLeftWheel == null)
            {
                WriteLine("NOTE no front-left wheel found");
                yield break;
            }
            m.SetSectionAxis(CarExplorerSectionAxis.Width);
            m.SetSectionPosition(0.5f);
            yield return Settle(15f);
            bool hiddenBefore = !m.TryGetNodeBounds(frontLeftWheel, out _);
            m.Open(frontLeftWheel);
            yield return Settle(20f);
            yield return Wait(0.2f, 5);
            yield return DrainBoxes();
            bool shown = m.TakenOut == frontLeftWheel && m.TryGetNodeBounds(frontLeftWheel, out _) &&
                         wheelRenderers.Count > 0 && CountForcedOff() == 0;
            Check(hiddenBefore && shown, "the front-left wheel, hidden by the cut, is drawn once taken out (" +
                                         (hiddenBefore ? "hidden" : "drawn") + " before, " +
                                         (shown ? "drawn" : "hidden") + " out)");
            WriteState("wheel-out");
            Shoot("wheel-out", true, true, false);
            ShootVisitor("wheel-out");
            m.PutBack();
            yield return Settle(20f);
            yield return Wait(0.2f, 5);
            bool hiddenAgain = !m.TryGetNodeBounds(frontLeftWheel, out _) && CountForcedOff() > 0;
            Check(hiddenAgain, "the front-left wheel is hidden again once it is back in the car");
            if (m.View != CarExplorerView.Normal)
            {
                m.SetView(CarExplorerView.Normal);
                yield return Settle(20f);
            }
        }

        // The wheel's renderers the explorer does not draw (forceRenderingOff); the wheel's renderers are CarConcept's
        // Wheel* renderers whose centre lay in its rest box when the rest was recorded.
        private int CountForcedOff()
        {
            int count = 0;
            foreach (Renderer renderer in wheelRenderers)
                if (renderer != null && renderer.forceRenderingOff)
                    count++;
            return count;
        }

        // The slider's gesture: IsMoving while it is held, no Changed for its values; Changed once it ends.
        private IEnumerator CheckGesture()
        {
            m.SetSectionAxis(CarExplorerSectionAxis.Length);
            m.SetSectionPosition(0.5f);
            yield return Settle(15f);
            m.BeginAdjust(CarExplorerAdjust.Section);
            bool held = m.IsMoving;
            // The explorer's own Changed for IsMoving turning true comes with the next frame; the values come after.
            yield return null;
            m.BeginAdjust(CarExplorerAdjust.Section);
            changes = 0;
            for (int i = 0; i < 20; i++)
            {
                m.BeginAdjust(CarExplorerAdjust.Section);
                m.SetSectionPosition(0.5f + 0.01f * (i + 1));
                yield return null;
            }
            int inside = changes;
            float kept = m.SectionPosition;
            m.EndAdjust();
            int after = changes - inside;
            yield return Settle(15f);
            if (held)
                Check(inside == 0 && after > 0 && Mathf.Approximately(kept, 0.7f),
                    "gesture: IsMoving while held, " + inside + " Changed inside it, " + after +
                    " at its end, position kept " + F(kept));
            else
                WriteLine("NOTE gesture: BeginAdjust(Section) did not start a gesture (IsMoving false: " +
                          "CarExplorerManipulation.BeginAdjust does not accept the Section kind yet); the values " +
                          "were taken outside a gesture with " + inside + " Changed, position kept " + F(kept));
            Check(Mathf.Approximately(kept, 0.7f), "the slider's values move the plane (position " + F(kept) + ")");
        }

        // The cut's own work on the main thread, in this editor (a Quest is several times slower): a full
        // classification (an axis change; a flip of the removed side does the same), the plane across the whole car in
        // one move, and the same in 50 steps of a gesture. The selection boxes are switched later, in batches.
        private IEnumerator CheckCost()
        {
            m.SetSectionAxis(CarExplorerSectionAxis.Length);
            m.SetSectionPosition(0.5f);
            yield return Settle(15f);
            yield return DrainBoxes();
            var watch = new System.Diagnostics.Stopwatch();
            watch.Restart();
            m.SetSectionAxis(CarExplorerSectionAxis.Width);
            double classify = watch.Elapsed.TotalMilliseconds;
            int queued = controller.SectionBoxBacklog;
            int frames = 0;
            while (controller.SectionBoxBacklog > 0 && frames < 120)
            {
                frames++;
                yield return null;
            }
            yield return Settle(15f);
            m.SetSectionPosition(0f);
            yield return Settle(15f);
            yield return DrainBoxes();
            watch.Restart();
            m.SetSectionPosition(1f);
            double sweep = watch.Elapsed.TotalMilliseconds;
            yield return Settle(15f);
            yield return DrainBoxes();
            m.SetSectionPosition(0f);
            yield return Settle(15f);
            yield return DrainBoxes();
            double worst = 0.0, total = 0.0;
            m.BeginAdjust(CarExplorerAdjust.Section);
            for (int i = 1; i <= 50; i++)
            {
                m.BeginAdjust(CarExplorerAdjust.Section);
                watch.Restart();
                m.SetSectionPosition(i / 50f);
                double step = watch.Elapsed.TotalMilliseconds;
                worst = Math.Max(worst, step);
                total += step;
                yield return null;
            }
            m.EndAdjust();
            yield return Settle(15f);
            yield return DrainBoxes();
            WriteLine("COST full classification (axis change, as a flip) " + classify.ToString("0.00", Inv) + " ms, " +
                      queued + " selection boxes queued, switched in " + frames + " frames; the plane across the " +
                      "car in one move " + sweep.ToString("0.00", Inv) + " ms; in 50 gesture steps " +
                      (total / 50.0).ToString("0.000", Inv) + " ms a step on average, " +
                      worst.ToString("0.000", Inv) + " ms at most");
            Check(frames <= queued / 150 + 2, "the selection boxes switch in batches of at most 150 a frame (" +
                                               queued + " in " + frames + " frames)");
        }

        // The removed side follows the eye: the visitor walks round to the car's right (their stand mirrored across the
        // car's centre line) and the right half comes off instead, then back.
        private IEnumerator CheckFollowEye()
        {
            if (!hasStand || walk == null)
            {
                WriteLine("NOTE no stand of the visitor: the eye's side is not checked");
                yield break;
            }
            m.SetSectionAxis(CarExplorerSectionAxis.Width);
            m.SetSectionPosition(0.5f);
            yield return Settle(15f);
            yield return Wait(0.7f, 10);
            float before = ReadSide();
            Vector3 mirrored = standPoint - carRight * (2f * Vector3.Dot(standPoint - carCenter, carRight));
            Vector3 away = mirrored - carCenter;
            float mirroredYaw = Mathf.Atan2(-away.x, -away.z) * Mathf.Rad2Deg;
            if (Physics.CheckCapsule(mirrored + Vector3.up * 0.4f, mirrored + Vector3.up * 1.6f, 0.3f,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            {
                WriteLine("NOTE the visitor's stand mirrored to the car's right is not free: the eye's side is not checked");
                yield break;
            }
            walk.PlaceBody(mirrored, mirroredYaw);
            // A step past the plane does not turn the cut over at once: the eye has to stay there a moment.
            yield return Wait(0.35f, 5);
            float early = ReadSide();
            yield return Wait(1.0f, 10);
            yield return Settle(10f);
            int backlog = controller.SectionBoxBacklog;
            int frames = 0;
            while (controller.SectionBoxBacklog > 0 && frames < 120)
            {
                frames++;
                yield return null;
            }
            float across = ReadSide();
            WriteState("width50-right");
            ShootVisitor("width50-right");
            walk.PlaceBody(standPoint, standYaw);
            yield return Wait(1.3f, 10);
            yield return Settle(10f);
            yield return DrainBoxes();
            float back = ReadSide();
            Check(before < 0f && early < 0f && across > 0f && back < 0f, "the removed side follows the eye: " +
                  RemovedSide(CarExplorerSectionAxis.Width, before) + " from the front-left, still " +
                  RemovedSide(CarExplorerSectionAxis.Width, early) + " 0.35 s after the step to the right, " +
                  RemovedSide(CarExplorerSectionAxis.Width, across) + " once the eye stayed there, " +
                  RemovedSide(CarExplorerSectionAxis.Width, back) + " back on the left");
            WriteLine("COST the flip's selection boxes: " + backlog + " still waiting after the settle, drained in " +
                      frames + " more frames (at most 150 a frame)");
        }

        // At the Quest's quality level the proxy draws the car at rest; it goes off with the cut (the parts then draw
        // themselves, the hidden ones off) and comes back once the cut has ended and its glass has faded.
        private IEnumerator CheckLowProxy()
        {
            int quality = QualitySettings.GetQualityLevel();
            if (quality > 1) QualitySettings.SetQualityLevel(1, false);
            yield return Wait(0.3f, 10);
            bool restShown = controller.LowProxyShown;
            m.SetSection(true);
            yield return null;
            yield return null;
            bool cutOff = !controller.LowProxyShown;
            int forcedOff = 0;
            foreach (Renderer renderer in renderers)
                if (renderer != null && renderer.forceRenderingOff)
                    forcedOff++;
            int hidden = controller.SectionHiddenCount;
            m.SetSection(false);
            yield return Settle(15f);
            yield return Wait(0.2f, 5);
            bool back = controller.LowProxyShown;
            // Left as found: the cut takes the proxy off, the level goes back, the cut ends (the proxy stays off above
            // the Quest's levels).
            m.SetSection(true);
            yield return null;
            QualitySettings.SetQualityLevel(quality, false);
            m.SetSection(false);
            yield return Settle(15f);
            if (!restShown)
            {
                WriteLine("NOTE low proxy: not shown at rest at quality level 1 (meshes without CPU access?); " +
                          "the cut's interplay with it is not checked");
                yield break;
            }
            Check(cutOff && forcedOff == hidden && back,
                "low proxy at quality level 1: shown at rest, " + (cutOff ? "off" : "STILL SHOWN") + " with the cut (" +
                forcedOff + " renderers off for " + hidden + " hidden parts), " + (back ? "shown" : "NOT shown") +
                " again once the cut has ended");
        }

        // The cut's draws at the Quest's quality level (1, Low), from one camera with the Quest 3's combined view (110 x
        // 96 degrees) at a standing eye height of 1.6 m, 3.6 m off the car's front-left, post-processing off, as
        // ARCHITECTURE.md's budget measures the study views: the renderers in view counted from the scene (draws and
        // triangles of the main pass), and the render counters where this editor gives them (medians of 6 frames with
        // and without that camera). This run starts above Low, so Low's fine detail (CarPartInfo.fineDetail:
        // fasteners, clips, thin wires, switched off in Awake at Low) is held off while counting; the proxies were
        // built with it.
        private IEnumerator MeasureLow()
        {
            int quality = QualitySettings.GetQualityLevel();
            qualityBefore = quality;
            if (quality > 1) QualitySettings.SetQualityLevel(1, false);
            MakeQuestCamera();
            batchesRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Batches Count");
            setPassRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Render, "SetPass Calls Count");
            trianglesRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Triangles Count");
            m.SetView(CarExplorerView.Normal);
            yield return Settle(20f);
            yield return Wait(0.5f, 10);
            yield return Count("normal at rest");
            m.SetView(CarExplorerView.XRay);
            yield return Settle(20f);
            yield return Wait(0.5f, 10);
            yield return Count("X-ray at rest");
            m.SetSectionAxis(CarExplorerSectionAxis.Width);
            m.SetSectionPosition(0.5f);
            m.SetSection(true);
            yield return Settle(20f);
            yield return DrainBoxes();
            yield return Count("X-ray, width 0.5");
            m.SetView(CarExplorerView.Normal);
            yield return Settle(20f);
            yield return Count("width 0.5");
            m.SetSectionAxis(CarExplorerSectionAxis.Length);
            yield return Settle(20f);
            yield return DrainBoxes();
            yield return Count("length 0.5");
            m.SetSectionAxis(CarExplorerSectionAxis.Height);
            m.SetSectionPosition(0.55f);
            yield return Settle(20f);
            yield return DrainBoxes();
            yield return Count("height 0.55");
            m.SetSection(false);
            batchesRecorder.Dispose();
            setPassRecorder.Dispose();
            trianglesRecorder.Dispose();
            if (questCamera != null) Discard(questCamera.gameObject);
            if (questTarget != null)
            {
                questTarget.Release();
                Discard(questTarget);
            }
            yield return Settle(20f);
            m.ResetAll();
            yield return Settle(30f);
            QualitySettings.SetQualityLevel(quality, false);
            qualityBefore = -1;
        }

        private int qualityBefore = -1;
        private ProfilerRecorder batchesRecorder, setPassRecorder, trianglesRecorder;
        private Camera questCamera;
        private RenderTexture questTarget;
        private readonly List<Renderer> heldFine = new List<Renderer>();

        private void MakeQuestCamera()
        {
            Camera source = m.ViewCamera;
            var holder = new GameObject("Car Explorer Section Shots Quest Camera");
            questCamera = holder.AddComponent<Camera>();
            questCamera.CopyFrom(source);
            questCamera.enabled = false;
            questCamera.cullingMask = source.cullingMask & ~(1 << UiLayer);
            questCamera.GetUniversalAdditionalCameraData().renderPostProcessing = false;
            float aspect = Mathf.Tan(55f * Mathf.Deg2Rad) / Mathf.Tan(48f * Mathf.Deg2Rad);
            questTarget = new RenderTexture(Mathf.RoundToInt(1000f * aspect), 1000, 24, RenderTextureFormat.ARGB32)
            {
                name = "Car Explorer Section Quest View"
            };
            questTarget.Create();
            questCamera.targetTexture = questTarget;
            questCamera.fieldOfView = 96f;
            questCamera.aspect = aspect;
            Vector3 direction = (carForward * Mathf.Cos(40f * Mathf.Deg2Rad) -
                                 carRight * Mathf.Sin(40f * Mathf.Deg2Rad)).normalized;
            Vector3 eye = carCenter + direction * 3.6f;
            eye.y = carBounds.min.y + EyeHeight;
            questCamera.transform.SetPositionAndRotation(eye, Quaternion.LookRotation(carCenter - eye, Vector3.up));
        }

        private IEnumerator Count(string state)
        {
            yield return Wait(0.2f, 5);
            HoldFineDetail();
            yield return null;
            // The camera renders in the player loop (enabled) for six frames and not for six: the counters' difference.
            var idle = new List<long>[] { new List<long>(), new List<long>(), new List<long>() };
            var drawn = new List<long>[] { new List<long>(), new List<long>(), new List<long>() };
            questCamera.enabled = false;
            for (int i = 0; i < 6; i++)
            {
                yield return null;
                Sample(idle);
            }
            questCamera.enabled = true;
            yield return null;
            for (int i = 0; i < 6; i++)
            {
                yield return null;
                Sample(drawn);
            }
            questCamera.enabled = false;
            CountInView(out int draws, out long triangles, out int carDraws, out long carTriangles);
            int held = heldFine.Count;
            ReleaseFineDetail();
            long batchCount = Median(drawn[0]) - Median(idle[0]);
            long setPass = Median(drawn[1]) - Median(idle[1]);
            long counted = Median(drawn[2]) - Median(idle[2]);
            string context = " (" + held + " fine-detail renderers held off; " + controller.SectionHiddenCount +
                             " parts hidden, " + controller.SectionGlassCount + " cut; proxy " +
                             (controller.LowProxyShown ? "shown" : "off") + ")";
            WriteLine("LOW " + state + ": in view " + draws + " draws, " + M(triangles) + " M triangles, of them the car " +
                      carDraws + " draws, " + M(carTriangles) + " M triangles (main pass, before batching)" + context);
            if (batchCount > 0)
                WriteLine("LOW " + state + ": render counters " + batchCount + " batches, " + setPass + " SetPass calls, " +
                          M(counted) + " M triangles");
            else
                WriteLine("NOTE " + state + ": no render counters in this run (idle " + Median(idle[0]) + ", with the " +
                          "camera " + Median(drawn[0]) + " batches)");
        }

        private static string M(long triangles) => (triangles / 1e6).ToString("0.00", Inv);

        // What the camera draws, counted from the scene: every renderer in its view that draws (active, enabled, not
        // forced off, on a layer it sees), a draw per material slot and the triangles of the sub-mesh it draws; the main
        // pass only (no shadows, no depth prepass, no batching, LOD groups taken as they stand).
        private void CountInView(out int draws, out long triangles, out int carDraws, out long carTriangles)
        {
            Plane[] planes = GeometryUtility.CalculateFrustumPlanes(questCamera);
            draws = carDraws = 0;
            triangles = carTriangles = 0;
            foreach (Renderer renderer in Object.FindObjectsByType<Renderer>(FindObjectsSortMode.None))
            {
                if (!renderer.enabled || renderer.forceRenderingOff || !renderer.gameObject.activeInHierarchy) continue;
                if ((questCamera.cullingMask & (1 << renderer.gameObject.layer)) == 0) continue;
                if (!GeometryUtility.TestPlanesAABB(planes, renderer.bounds)) continue;
                Mesh mesh = null;
                if (renderer is SkinnedMeshRenderer skinned) mesh = skinned.sharedMesh;
                else if (renderer is MeshRenderer)
                {
                    MeshFilter filter = renderer.GetComponent<MeshFilter>();
                    if (filter != null) mesh = filter.sharedMesh;
                }
                int slots = 0;
                long count = 0;
                foreach (Material material in renderer.sharedMaterials)
                {
                    if (material == null) continue;
                    if (mesh != null && mesh.subMeshCount > 0)
                        count += mesh.GetIndexCount(Mathf.Min(slots, mesh.subMeshCount - 1)) / 3;
                    slots++;
                }
                draws += slots;
                triangles += count;
                if (renderer.transform.IsChildOf(carRoot) ||
                    renderer.name.StartsWith("Car Explorer", StringComparison.Ordinal))
                {
                    carDraws += slots;
                    carTriangles += count;
                }
            }
        }

        private void Sample(List<long>[] into)
        {
            into[0].Add(batchesRecorder.LastValue);
            into[1].Add(setPassRecorder.LastValue);
            into[2].Add(trianglesRecorder.LastValue);
        }

        private static long Median(List<long> values)
        {
            values.Sort();
            return values.Count == 0 ? 0 : values[values.Count / 2];
        }

        private void HoldFineDetail()
        {
            heldFine.Clear();
            foreach (CarPartInfo info in carRoot.GetComponentsInChildren<CarPartInfo>(true))
            {
                if (info == null || !info.fineDetail) continue;
                foreach (Renderer renderer in info.GetComponentsInChildren<Renderer>(true))
                {
                    if (!renderer.enabled || heldFine.Contains(renderer)) continue;
                    renderer.enabled = false;
                    heldFine.Add(renderer);
                }
            }
        }

        private void ReleaseFineDetail()
        {
            foreach (Renderer renderer in heldFine)
                if (renderer != null) renderer.enabled = true;
            heldFine.Clear();
        }

        // From the left at the car's mid height, with the left half off: the ray passes the hidden parts and picks a
        // drawn one; nothing hidden is picked.
        private IEnumerator CheckPick()
        {
            m.SetSectionAxis(CarExplorerSectionAxis.Width);
            m.SetSectionPosition(0.5f);
            yield return Settle(15f);
            yield return DrainBoxes();
            MethodInfo processRay = typeof(CarExplorerController).GetMethod("ProcessRay",
                BindingFlags.NonPublic | BindingFlags.Instance, null, new[] { typeof(Ray), typeof(float) }, null);
            FieldInfo pickedField = typeof(CarExplorerController).GetField("selectedPart",
                BindingFlags.NonPublic | BindingFlags.Instance);
            if (processRay == null || pickedField == null)
            {
                Check(false, "pick: the explorer's ProcessRay or selectedPart was not found");
                yield break;
            }
            var hidden = new HashSet<Transform>();
            foreach (Renderer renderer in carRoot.GetComponentsInChildren<Renderer>(true))
                if (renderer.forceRenderingOff)
                    hidden.Add(renderer.transform);
            Vector3 origin = carCenter - carRight * 4f + Vector3.up * (carBounds.size.y * 0.1f);
            var ray = new Ray(origin, carRight);
            int crossed = 0;
            foreach (Renderer renderer in carRoot.GetComponentsInChildren<Renderer>(true))
                if (renderer.forceRenderingOff && renderer.bounds.IntersectRay(ray))
                    crossed++;
            processRay.Invoke(controller, new object[] { ray, float.PositiveInfinity });
            object picked = pickedField.GetValue(controller);
            FieldInfo targetField = picked?.GetType().GetField("Target", BindingFlags.Public | BindingFlags.Instance);
            Transform pickedTransform = targetField?.GetValue(picked) as Transform;
            bool ok = pickedTransform != null && !hidden.Contains(pickedTransform);
            Check(ok, "pick from the left through " + crossed + " hidden renderers' boxes: picked " +
                      (pickedTransform != null ? pickedTransform.name : "nothing") + " (" +
                      (pickedTransform != null && hidden.Contains(pickedTransform) ? "HIDDEN" : "drawn") + ")");
            yield return Settle(20f);
            m.PutBack();
            m.Select(null);
            yield return Settle(20f);
            if (m.View != CarExplorerView.Normal)
            {
                m.SetView(CarExplorerView.Normal);
                yield return Settle(20f);
            }
        }

        // Back ends the section before the isolation; the exploded view and ResetAll end it.
        private IEnumerator CheckEnds()
        {
            if (engine != null)
            {
                m.Select(engine);
                m.SetIsolated(true);
                yield return Settle(10f);
                bool isolated = m.IsIsolated;
                if (!m.SectionActive) m.SetSection(true);
                yield return Settle(10f);
                yield return DrainBoxes();
                WriteState("isolated-v6");
                Shoot("isolated-v6", true, false, true);
                m.Back();
                yield return Settle(10f);
                bool first = !m.SectionActive && m.IsIsolated == isolated;
                m.Back();
                yield return Settle(10f);
                Check(isolated && first && !m.IsIsolated,
                    "Back: the section ends first, the isolation on the next Back");
                m.Select(null);
            }
            m.SetSection(true);
            yield return Settle(10f);
            m.SetView(CarExplorerView.Exploded);
            yield return null;
            Check(!m.SectionActive && !m.CanSection, "the exploded view ends the section and refuses a new one");
            m.SetSection(true);
            Check(!m.SectionActive, "SetSection(true) is refused in the exploded view");
            m.ResetAll();
            yield return Settle(30f);
            m.SetSection(true);
            yield return Settle(10f);
            bool on = m.SectionActive;
            m.ResetAll();
            Check(on && !m.SectionActive, "ResetAll ends the section");
            yield return Settle(30f);
        }

        // -------------------------------------------------------------- rest and its exact restore

        private void Record()
        {
            var keptTransforms = new List<Transform>();
            foreach (Transform node in carRoot.GetComponentsInChildren<Transform>(true))
                if (!IsExplorerObject(node))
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
                if (!IsExplorerObject(renderer.transform))
                    keptRenderers.Add(renderer);
            renderers = keptRenderers.ToArray();
            restEnabled = new bool[renderers.Length];
            restForcedOff = new bool[renderers.Length];
            restBlocks = new bool[renderers.Length];
            restShadows = new ShadowCastingMode[renderers.Length];
            restMaterials = new Material[renderers.Length][];
            wheelRenderers.Clear();
            Bounds wheelBox = default;
            bool hasWheel = frontLeftWheel != null && restNodeBounds.TryGetValue(frontLeftWheel, out wheelBox);
            for (int i = 0; i < renderers.Length; i++)
            {
                if (hasWheel && renderers[i].enabled && wheelBox.Contains(renderers[i].bounds.center) &&
                    TopName(renderers[i].transform).StartsWith("Wheel", StringComparison.Ordinal))
                    wheelRenderers.Add(renderers[i]);
                restEnabled[i] = renderers[i].enabled;
                restForcedOff[i] = renderers[i].forceRenderingOff;
                restBlocks[i] = renderers[i].HasPropertyBlock();
                restShadows[i] = renderers[i].shadowCastingMode;
                restMaterials[i] = renderers[i].sharedMaterials;
            }
            var keptColliders = new List<Collider>();
            foreach (Collider collider in carRoot.GetComponentsInChildren<Collider>(true))
                if (!IsExplorerObject(collider.transform))
                    keptColliders.Add(collider);
            colliders = keptColliders.ToArray();
            restColliders = new bool[colliders.Length];
            for (int i = 0; i < colliders.Length; i++)
                restColliders[i] = colliders[i].enabled;
            grabs = carRoot.GetComponentsInChildren<XRGrabInteractable>(true);
            restGrabs = new bool[grabs.Length];
            for (int i = 0; i < grabs.Length; i++)
                restGrabs[i] = grabs[i].enabled;
        }

        // The name of the car's direct child that holds the node (CarConcept's glTF groups: Wheel*, Body*, ...).
        private string TopName(Transform node)
        {
            for (; node != null && node.parent != carRoot; node = node.parent) { }
            return node != null ? node.name : string.Empty;
        }

        private static bool IsExplorerObject(Transform node)
        {
            for (; node != null; node = node.parent)
                if (node.name.StartsWith("Car Explorer", StringComparison.Ordinal))
                    return true;
            return false;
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

        private bool CompareRest()
        {
            int poses = 0, flags = 0, forced = 0, shadows = 0, blocks = 0, materials = 0, boxes = 0, grabbed = 0;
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
                if (poses <= 6)
                    detail.Append("; pose ").Append(node.name);
            }
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer renderer = renderers[i];
                if (renderer == null) continue;
                bool off = false;
                if (renderer.enabled != restEnabled[i]) { flags++; off = true; }
                if (renderer.forceRenderingOff != restForcedOff[i]) { forced++; off = true; }
                if (renderer.shadowCastingMode != restShadows[i]) { shadows++; off = true; }
                if (renderer.HasPropertyBlock() != restBlocks[i]) { blocks++; off = true; }
                Material[] now = renderer.sharedMaterials;
                bool same = now.Length == restMaterials[i].Length;
                for (int s = 0; same && s < now.Length; s++)
                    same = now[s] == restMaterials[i][s];
                if (!same) { materials++; off = true; }
                if (off && flags + forced + shadows + blocks + materials <= 6)
                    detail.Append("; renderer ").Append(renderer.name);
            }
            for (int i = 0; i < colliders.Length; i++)
            {
                if (colliders[i] == null || colliders[i].enabled == restColliders[i]) continue;
                boxes++;
                if (boxes <= 6) detail.Append("; collider ").Append(colliders[i].name);
            }
            for (int i = 0; i < grabs.Length; i++)
                if (grabs[i] != null && grabs[i].enabled != restGrabs[i])
                    grabbed++;
            bool passed = poses + flags + forced + shadows + blocks + materials + boxes + grabbed == 0;
            WriteLine((passed ? "PASS" : "FAIL") + " restore after the section and ResetAll: " + poses + " of " +
                      transforms.Length + " transforms off their recorded pose; of " + renderers.Length +
                      " renderers " + flags + " with another enabled flag, " + forced + " another forceRenderingOff, " +
                      shadows + " another shadow mode, " + blocks + " another property block state, " + materials +
                      " other materials; " + boxes + " of " + colliders.Length + " colliders and " + grabbed + " of " +
                      grabs.Length + " grab interactables in another enabled state" + detail);
            return passed;
        }

        private static bool Bits(Vector3 a, Vector3 b) => a.x.Equals(b.x) && a.y.Equals(b.y) && a.z.Equals(b.z);

        private static string V(Vector3 v) => "(" + F(v.x) + ", " + F(v.y) + ", " + F(v.z) + ")";

        // -------------------------------------------------------------- the HUD

        // The HUD's panels hide through its own switch where it has one, else its canvases go off for the shots; the
        // shot camera leaves the UI layer out either way.
        private void HideHud()
        {
            Type type = typeof(ICarExplorerModel).Assembly.GetType("CarExplorerHud");
            PropertyInfo instance = type?.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static);
            MethodInfo setHidden = type?.GetMethod("SetPanelsHidden", BindingFlags.Public | BindingFlags.Instance,
                null, new[] { typeof(bool) }, null);
            PropertyInfo hiddenFlag = type?.GetProperty("PanelsHidden", BindingFlags.Public | BindingFlags.Instance);
            hud = instance?.GetValue(null) as Behaviour;
            if (hud != null && setHidden != null)
            {
                bool already = hiddenFlag != null && hiddenFlag.GetValue(hud) is bool flag && flag;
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
                MethodInfo setHidden = hud.GetType().GetMethod("SetPanelsHidden",
                    BindingFlags.Public | BindingFlags.Instance, null, new[] { typeof(bool) }, null);
                setHidden?.Invoke(hud, new object[] { false });
            }
            hudHidden = false;
            foreach (Canvas canvas in hiddenCanvases)
                if (canvas != null) canvas.enabled = true;
            hiddenCanvases.Clear();
        }

        // -------------------------------------------------------------- rendering

        private void MakeCamera()
        {
            Camera source = m.ViewCamera;
            var holder = new GameObject("Car Explorer Section Shots Camera");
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
                name = "Car Explorer Section Shot",
                antiAliasing = ShotMsaa,
                filterMode = FilterMode.Bilinear
            };
            target.Create();
            small = new RenderTexture(ShotWidth, ShotHeight, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
            {
                name = "Car Explorer Section Shot Resolved",
                antiAliasing = 1
            };
            small.Create();
            shotCamera.targetTexture = target;
            shotCamera.aspect = (float)ShotWidth / ShotHeight;
        }

        private Vector3 LookPoint => carCenter + Vector3.up * 0.1f;

        // The front-left view, the left side and the V6 close up, as asked.
        private void Shoot(string state, bool frontLeft, bool side, bool engineView)
        {
            Bounds box = carBounds;
            box.Expand(box.size * 0.08f);
            if (frontLeft)
            {
                Vector3 direction = (carForward * Mathf.Cos(40f * Mathf.Deg2Rad) -
                                     carRight * Mathf.Sin(40f * Mathf.Deg2Rad)).normalized;
                ShootAlong(state, "front-left", direction, 5f, 1.7f, box);
            }
            if (side)
                ShootAlong(state, "side", -carRight, 4.5f, 1.5f, box);
            if (engineView && engine != null && restNodeBounds.TryGetValue(engine, out Bounds engineBox))
            {
                Vector3 way = (carForward * 0.75f - carRight * 0.65f + Vector3.up * 0.75f).normalized;
                Render(engineBox.center + way * 2.1f, engineBox.center, "section_" + state + "_engine.png");
            }
        }

        // From `distance` along the direction at `height` over the car's lowest point, or further back where the box
        // would not fit, or the nearest turn round the car (10 degree steps either way) with a clear line.
        private void ShootAlong(string state, string name, Vector3 direction, float distance, float height, Bounds box)
        {
            Vector3 look = LookPoint;
            Vector3 chosen = Vector3.zero;
            bool found = false;
            for (int t = 0; t < 9; t++)
            {
                float turn = 10f * ((t + 1) / 2) * (t % 2 == 0 ? 1f : -1f);
                Vector3 way = Quaternion.AngleAxis(turn, Vector3.up) * direction;
                Vector3 away = way * distance + Vector3.up * (carBounds.min.y + height - look.y);
                Vector3 position = FitAlong(look, away, box);
                if (t == 0) chosen = position;
                if (!IsClear(position, look)) continue;
                chosen = position;
                found = true;
                break;
            }
            if (!found) WriteLine("NOTE " + name + ": no clear line within 40 degrees; shot from the first");
            Render(chosen, look, "section_" + state + "_" + name + ".png");
        }

        // The visitor's own view of the car from where they stand.
        private void ShootVisitor(string state)
        {
            Camera view = m.ViewCamera;
            if (view == null) return;
            Render(view.transform.position, LookPoint, "section_" + state + "_visitor.png");
        }

        // The sheet's ruler close up: the front lower corner of a cut across the width, from the removed side.
        private void ShootRuler(string state)
        {
            GetExtent(carBounds, carForward, out _, out float front);
            Vector3 look = carCenter + carForward * (front - Vector3.Dot(carCenter, carForward) - 0.45f);
            look.y = carBounds.min.y + 0.4f;
            Vector3 from = look - carRight * 1.7f + carForward * 0.35f + Vector3.up * 0.25f;
            Render(from, look, "section_" + state + "_ruler.png");
        }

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
                if (hit.collider.bounds.max.y < carBounds.min.y + 0.15f) continue;
                return false;
            }
            return true;
        }

        private void Render(Vector3 position, Vector3 look, string file)
        {
            shotCamera.transform.SetPositionAndRotation(position, Quaternion.LookRotation(look - position, Vector3.up));
            shotCamera.Render();
            // The MSAA resolve and a 2:1 box filter (a bilinear tap at the corner shared by four source pixels).
            Graphics.Blit(target, small);
            RenderTexture previous = RenderTexture.active;
            RenderTexture.active = small;
            var image = new Texture2D(ShotWidth, ShotHeight, TextureFormat.RGB24, false);
            image.ReadPixels(new Rect(0f, 0f, ShotWidth, ShotHeight), 0, 0, false);
            image.Apply(false);
            RenderTexture.active = previous;
            File.WriteAllBytes(Path.Combine(Output, file), image.EncodeToPNG());
            Discard(image);
            shots++;
            WriteLine("shot " + file + " from " + V(position));
        }
    }
}
