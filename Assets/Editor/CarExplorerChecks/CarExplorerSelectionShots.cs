using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using Unity.Profiling;
using UnityEditor;
using UnityEditor.Rendering;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

/// <summary>
/// Screenshots of the Car Explorer's selection showcase (CarExplorerSelectionShowcase: the selected part in its own
/// material, the blue outline, the product key, rim and sweep, the focus volume, nothing moving by itself), to judge by eye, with
/// its numbers. Menu: Aurelle > Checks > Car Explorer Selection Shots. Batch, with graphics and without -quit:
///   Unity -batchmode -projectPath PROJECT -executeMethod CarExplorerSelectionShots.Run
/// Modelled on CarExplorerExplodeShots: it opens SampleScene, enters Play Mode on the desktop, waits for the explorer,
/// stands the visitor away from the car, hides the HUD's panels, pauses the ambient motion and stops the street, and
/// renders through a temporary camera (the view camera's settings, post-processing on, 3840 x 2160 with 4x MSAA,
/// filtered down to 1920 x 1080). The showcase places its lights for the explorer's own view camera, so every shot that
/// shows a selection is taken from the visitor's eye, looking at the selection. In game time of 1/60 s per frame:
/// (a) the exploded view with the V6 selected, 0.2, 0.7 and 2 s after the selection (the sweep, then settled);
/// (b) the assembled car with a front brake caliper (else a wheel hub) selected, close up, during the sweep and settled;
/// (c) the V6 taken out (Open), selected and left alone with the ambient motion running: it stands by the car (its box
/// within 0.8 m of the car's grown footprint) and does not move or turn by itself (the same pose 1 s and 5.6 s after),
/// shot at both times;
/// (d) a hover only (the front-left wheel);
/// (g) a desktop drag: a click on the car's left side from 4 m selects (nothing moves), the selection held and dragged
/// 0.7 m along the view's right and let go of (sel_g_drag_held.png, sel_g_drag_dropped.png with the ghost in its slot),
/// then Return parts brings every transform home exactly;
/// (e) a fixed view of the car at rest before any selection and after the last one was cleared (and ResetAll), which
/// must be the same image (mean absolute difference under 1/255), with every showcase light and the focus volume off.
/// It also compiles the outline shader for Metal, Android Vulkan and Android GLES 3, checks that the selected renderers
/// carry no property block, and measures the managed allocations per frame at rest and with a selection held.
/// Writes sel_*.png and selection_stats.txt to $AAC_OUT (default: AAC_Out in the project folder). A batch run exits with
/// 0 when every check passed, else 1; the whole run is limited to 15 minutes.
/// </summary>
public static class CarExplorerSelectionShots
{
    private const string MenuPath = "Aurelle/Checks/Car Explorer Selection Shots";
    private const string ScenePath = "Assets/Scenes/SampleScene.unity";
    private const string LogPrefix = "[Car Explorer Selection Shots] ";
    private const string StatsFile = "selection_stats.txt";
    private const string KeyActive = "CarExplorerSelectionShots.Active";
    private const string KeyBatch = "CarExplorerSelectionShots.Batch";
    private const string KeyStart = "CarExplorerSelectionShots.Start";
    private const string KeyPhase = "CarExplorerSelectionShots.Phase";
    private const string KeyOutput = "CarExplorerSelectionShots.Output";
    private const string KeyExitCode = "CarExplorerSelectionShots.ExitCode";
    private const string KeyPlayAsked = "CarExplorerSelectionShots.PlayAsked";
    private const string KeyLeaveStart = "CarExplorerSelectionShots.LeaveStart";
    private const int PhaseEntering = 1;
    private const int PhaseRunning = 2;
    private const int PhaseLeaving = 3;
    private const float GlobalTimeout = 900f;
    private const float EnterPlayTimeout = 120f;
    private const float LeaveTimeout = 60f;
    private const int ShotWidth = 1920;
    private const int ShotHeight = 1080;
    private const int Supersample = 2;
    private const int ShotMsaa = 4;
    private const int UiLayer = 5;
    private const string ShaderPath = "Assets/Resources/AurelleSelectionOutline.shader";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private static Shots runner;
    private static float lastPlayAsk = -100f;
    private static bool leaveAsked;

    // ------------------------------------------------------------------ entry points

    [MenuItem(MenuPath, false, 503)]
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
    /// Batch entry point: -executeMethod CarExplorerSelectionShots.Run (with graphics, without -quit). Ends the editor
    /// with exit code 0 when every check passed, else 1. Outside batch mode it runs like the menu item.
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
            foreach (string old in Directory.GetFiles(output, "sel_*.png"))
                File.Delete(old);
            SessionState.SetString(KeyOutput, output);
            SessionState.SetBool(KeyBatch, exitWhenDone);
            SessionState.SetFloat(KeyStart, (float)EditorApplication.timeSinceStartup);
            File.WriteAllText(StatsPath, "# Car Explorer selection shots, " +
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv) + ", Unity " + Application.unityVersion + ", " +
                ScenePath + "\n");
            bool shaderOk = CompileOutlineShader();
            SessionState.SetBool("CarExplorerSelectionShots.ShaderOk", shaderOk);
            Scene active = SceneManager.GetActiveScene();
            if (active.path != ScenePath || active.isDirty)
                EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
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

    // The outline shader for the desktop (Metal), Quest (Vulkan multiview) and GLES 3, each stage of every variant the
    // explorer uses.
    private static bool CompileOutlineShader()
    {
        Shader shader = AssetDatabase.LoadAssetAtPath<Shader>(ShaderPath);
        if (shader == null)
        {
            WriteLine("FAIL shader: " + ShaderPath + " not found");
            return false;
        }
        bool ok = true;
        ShaderMessage[] messages = ShaderUtil.GetShaderMessages(shader);
        foreach (ShaderMessage message in messages)
        {
            WriteLine((message.severity == ShaderCompilerMessageSeverity.Error ? "FAIL" : "NOTE") + " shader message: " +
                      message.message + " (" + message.platform + ", line " + message.line + ")");
            if (message.severity == ShaderCompilerMessageSeverity.Error) ok = false;
        }
        ShaderData data = ShaderUtil.GetShaderData(shader);
        ShaderData.Pass pass = data.GetSubshader(0).GetPass(0);
        var targets = new[]
        {
            (ShaderCompilerPlatform.Metal, BuildTarget.StandaloneOSX, new[] { "", "INSTANCING_ON", "STEREO_INSTANCING_ON" }),
            (ShaderCompilerPlatform.Vulkan, BuildTarget.Android, new[] { "", "INSTANCING_ON", "STEREO_MULTIVIEW_ON" }),
            (ShaderCompilerPlatform.GLES3x, BuildTarget.Android, new[] { "", "INSTANCING_ON", "STEREO_MULTIVIEW_ON" })
        };
        foreach (var (platform, target, variants) in targets)
        {
            int compiled = 0, failed = 0;
            string firstError = "";
            foreach (string variant in variants)
            {
                string[] keywords = variant.Length > 0 ? new[] { variant } : new string[0];
                foreach (ShaderType stage in new[] { ShaderType.Vertex, ShaderType.Fragment })
                {
                    ShaderData.VariantCompileInfo info = pass.CompileVariant(stage, keywords, platform, target);
                    if (info.Success) compiled++;
                    else
                    {
                        failed++;
                        if (firstError.Length == 0 && info.Messages != null && info.Messages.Length > 0)
                            firstError = info.Messages[0].message;
                    }
                }
            }
            WriteLine((failed == 0 ? "PASS" : "FAIL") + " shader compiles for " + platform + " (" + target + "): " +
                      compiled + " stage variants compiled, " + failed + " failed" +
                      (firstError.Length > 0 ? ": " + firstError : ""));
            if (failed > 0) ok = false;
        }
        return ok;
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
            if (SessionState.GetBool(KeyBatch, false))
            {
                AssetDatabase.DisallowAutoRefresh();
                EditorApplication.LockReloadAssemblies();
            }
            runner = new Shots(SessionState.GetBool("CarExplorerSelectionShots.ShaderOk", false));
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

    private static string V(Vector3 v) => "(" + F(v.x) + ", " + F(v.y) + ", " + F(v.z) + ")";

    // ------------------------------------------------------------------ the shots

    private sealed class Shots : IDisposable
    {
        private readonly Stack<IEnumerator> stack = new Stack<IEnumerator>();
        private int lastFrame = -1;
        private readonly bool shaderOk;

        private ICarExplorerModel m;
        private CarExplorerController controller;
        private Transform carRoot;
        private DesktopWalkthroughController walk;
        private Camera shotCamera;
        private RenderTexture target, small;
        private CarExplorerHud hud;
        private bool hudHidden;
        private MethodInfo drawOutlines;
        // Whether a render from the editor's update sees the outline the explorer submitted in its Update (found at the
        // first settled selection); until then the outline is submitted again right before each shot.
        private bool resubmit;
        private bool resubmitKnown;

        private Vector3 carCenter, carForward = Vector3.forward, carRight = Vector3.right;
        private Bounds carBounds;
        private float floorTop;
        private readonly List<CarStructureNode> nodes = new List<CarStructureNode>();
        private readonly Dictionary<CarStructureNode, Bounds> restNodeBounds =
            new Dictionary<CarStructureNode, Bounds>();
        private readonly List<Behaviour> frozen = new List<Behaviour>();
        private Transform[] transforms;
        private Vector3[] restPositions, restScales;
        private Quaternion[] restRotations;
        private bool[] noise;
        private Color32[] restBefore;
        private int shots;
        private bool passed = true;

        // The fixed view of (e): the low front-left three-quarter (fixed angle A2).
        private static readonly Vector3 RestEye = new Vector3(-1.55f, 1.35f, 5.35f);
        private static readonly Vector3 RestLook = new Vector3(1.08f, 0.95f, 2.10f);
        private const float RestFov = 50f;
        private const float Step = 1f / 60f;
        private const int GcFrames = 90;

        public bool Done { get; private set; }
        public bool Passed { get; private set; }

        public Shots(bool shaderOk)
        {
            this.shaderOk = shaderOk;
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
            Time.captureDeltaTime = 0f;
            AurelleAmbientMotion.Paused = false;
            foreach (Behaviour item in frozen)
                if (item != null)
                    item.enabled = true;
            frozen.Clear();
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

        private void Fail(string text)
        {
            passed = false;
            WriteLine("FAIL " + text);
        }

        private void Check(bool ok, string text)
        {
            if (!ok) passed = false;
            WriteLine((ok ? "PASS " : "FAIL ") + text);
        }

        // -------------------------------------------------------------- the run

        private IEnumerator Run()
        {
            AurelleAmbientMotion.Paused = true;
            FreezeStreet();
            if (!shaderOk) passed = false;
            double end = Now + 90.0;
            while (Now < end && (CarExplorerModels.Current == null || CarExplorerModels.Current.Root == null))
                yield return null;
            m = CarExplorerModels.Current;
            if (m == null || m.Root == null)
            {
                Fail("no Car Explorer with a structure tree registered within 90 s");
                yield break;
            }
            controller = m as CarExplorerController;
            drawOutlines = typeof(CarExplorerController).GetMethod("DrawSelectionOutlines",
                BindingFlags.Instance | BindingFlags.NonPublic);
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
                Fail("the view did not settle on a desktop camera within 45 s");
                yield break;
            }
            GameObject car = GameObject.Find("CarConcept");
            if (car == null)
            {
                Fail("CarConcept was not found");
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
            CollectNodes(m.Root);
            m.SetView(CarExplorerView.XRay);
            yield return Settle(20f);
            foreach (CarStructureNode node in nodes)
                if (m.TryGetNodeBounds(node, out Bounds bounds))
                    restNodeBounds[node] = bounds;
            restNodeBounds.TryGetValue(m.Root, out carBounds);
            m.SetView(CarExplorerView.Normal);
            yield return Settle(20f);
            yield return Wait(1.5f, 10);
            MeasureCar();
            StandAway();
            yield return Settle(10f);
            yield return Wait(0.5f, 10);
            Record();
            yield return Wait(0.5f, 30);
            MarkNoise();
            WriteLine("quality level " + QualitySettings.GetQualityLevel() + " (" +
                      QualitySettings.names[QualitySettings.GetQualityLevel()] + "), car centre " + V(carCenter) +
                      ", floor top " + F(floorTop) + ", " + nodes.Count + " nodes");

            hud = CarExplorerHud.Instance;
            HideHud();
            MakeCamera();

            // (e), first half: the car at rest before any selection.
            restBefore = RenderFixed("sel_e_rest_before.png");
            yield return MeasureGc("at rest, nothing selected", null);

            yield return ShootExploded();
            yield return ShootCaliper();
            yield return ShootTakenOut();
            yield return ShootDrag();
            yield return ShootHover();
            yield return ShootCleared();
            yield return ShootQuestTier();

            ShowHud();
            m.ResetAll();
            yield return Settle(30f);
            yield return Wait(0.5f, 10);
            CompareTransforms("after the last ResetAll");
            WriteLine(shots + " shots written");
            Passed = passed;
        }

        private void CollectNodes(CarStructureNode node)
        {
            nodes.Add(node);
            foreach (CarStructureNode child in node.Children)
                CollectNodes(child);
        }

        // -------------------------------------------------------------- the sets

        // (a) The exploded view, the V6 selected: the sweep under way, past its peak, and settled.
        private IEnumerator ShootExploded()
        {
            CarStructureNode v6 = nodes.Find(n => n.Id == "powertrain.engine" || n.NameEnglish == "V6 Engine");
            if (v6 == null)
            {
                Fail("(a) no V6 node");
                yield break;
            }
            m.ResetAll();
            yield return Settle(20f);
            m.SetView(CarExplorerView.Exploded);
            yield return Settle(20f);
            yield return Wait(1.6f, 10);
            if (!m.TryGetNodeBounds(v6, out Bounds box))
            {
                Fail("(a) the V6 has no bounds in the exploded view");
                yield break;
            }
            Vector3 eye = m.ViewCamera.transform.position;
            float fov = FitFov(eye, box, 1.9f, 22f, 55f);
            RenderFrom("sel_a_exploded_v6_none.png", eye, box.center, fov);
            Time.captureDeltaTime = Step;
            try
            {
                yield return null;
                m.Select(v6);
                double start = Time.timeAsDouble;
                yield return WaitGame(start, 0.2);
                RenderFrom("sel_a_exploded_v6_0.2s.png", eye, box.center, fov);
                WriteLights("(a) 0.2 s");
                yield return WaitGame(start, 0.7);
                RenderFrom("sel_a_exploded_v6_0.7s.png", eye, box.center, fov);
                WriteLights("(a) 0.7 s");
                yield return WaitGame(start, 2.0);
                yield return Diagnose(eye, box.center, fov);
                RenderFrom("sel_a_exploded_v6_2s.png", eye, box.center, fov);
                WriteLights("(a) 2 s");
                CheckBlocks(v6, "(a) V6 selected");
                // The wide view from the visitor's eye, as 02_callouts_v6.png frames the bay.
                RenderFrom("sel_a_exploded_v6_wide.png", eye, box.center, 50f);
                MeasureShowcaseAllocations("exploded, the V6 selected");
                yield return null;
                yield return null;
            }
            finally
            {
                Time.captureDeltaTime = 0f;
            }
            yield return MeasureGc("exploded, the V6 selected", v6);
            m.Select(null);
            yield return Wait(0.6f, 10);
        }

        // (b) The assembled car, a front brake caliper (else a hub, else the front-left wheel) selected, close up.
        private IEnumerator ShootCaliper()
        {
            m.ResetAll();
            yield return Settle(20f);
            yield return Wait(1.6f, 10);
            CarStructureNode subject = CornerPart();
            if (subject == null || !m.TryGetNodeBounds(subject, out Bounds box))
            {
                Fail("(b) no front brake caliper, hub or wheel with bounds");
                yield break;
            }
            WriteLine("(b) subject " + subject.NameEnglish + " (" + subject.Id + "), box " + V(box.center) + " size " +
                      V(box.size));
            // The visitor stands outside the front-left wheel, 1.6 m out and a little ahead.
            Vector3 outward = -carRight * 1.6f + carForward * 0.7f;
            Place(box.center + outward);
            yield return Wait(0.5f, 10);
            Vector3 eye = m.ViewCamera.transform.position;
            float fov = FitFov(eye, box, 3.2f, 12f, 40f);
            RenderFrom("sel_b_caliper_none.png", eye, box.center, fov);
            Time.captureDeltaTime = Step;
            try
            {
                yield return null;
                m.Select(subject);
                double start = Time.timeAsDouble;
                yield return WaitGame(start, 0.55);
                RenderFrom("sel_b_caliper_sweep.png", eye, box.center, fov);
                WriteLights("(b) 0.55 s");
                yield return WaitGame(start, 2.0);
                RenderFrom("sel_b_caliper.png", eye, box.center, fov);
                WriteLights("(b) 2 s");
                CheckBlocks(subject, "(b) " + subject.NameEnglish + " selected");
                // The whole wheel corner from the same eye: the selection's line round its visible part.
                RenderFrom("sel_b_caliper_wide.png", eye, box.center, Mathf.Min(55f, fov * 2.2f));
                MeasureShowcaseAllocations("assembled, " + subject.NameEnglish + " selected");
                yield return null;
                yield return null;
            }
            finally
            {
                Time.captureDeltaTime = 0f;
            }
            yield return MeasureGc("assembled, " + subject.NameEnglish + " selected", subject);
            m.Select(null);
            yield return Wait(0.6f, 10);
        }

        // (c) An assembly taken out (Open) and left alone with the ambient motion running: it stands by the car and
        // nothing moves or turns by itself.
        private IEnumerator ShootTakenOut()
        {
            CarStructureNode v6 = nodes.Find(n => n.Id == "powertrain.engine" || n.NameEnglish == "V6 Engine");
            CarStructureNode wheel = FrontLeftWheel();
            bool shot = false;
            var tries = new List<(CarStructureNode, bool)> { (v6, true), (wheel, true), (v6, false), (wheel, false) };
            foreach ((CarStructureNode subject, bool side) in tries)
            {
                if (subject == null) continue;
                m.ResetAll();
                yield return Settle(20f);
                yield return Wait(1.2f, 10);
                if (side) Place(carCenter - carRight * 4.75f + carForward * 0.5f);
                else StandAway();
                yield return Settle(10f);
                yield return Wait(0.3f, 5);
                m.Open(subject);
                yield return Settle(20f);
                if (m.TakenOut != subject || m.Selected != subject)
                {
                    WriteLine("NOTE (c) " + subject.NameEnglish + " did not come out selected (taken out " +
                              Name(m.TakenOut) + ", selected " + Name(m.Selected) + ")");
                    continue;
                }
                if (hud != null) hud.SetCalloutsOn(false);
                AurelleAmbientMotion.Paused = false;
                Time.captureDeltaTime = Step;
                double start = Time.timeAsDouble;
                try
                {
                    yield return WaitGame(start, 1.0);
                    Vector3 eye = m.ViewCamera.transform.position;
                    m.TryGetNodeBounds(subject, out Bounds box);
                    float fov = FitFov(eye, box, 1.7f, 22f, 60f);
                    float yawStill = m.TakenOutYaw;
                    Bounds still = box;
                    float gap = FootprintGap(box);
                    RenderFrom("sel_c_takenout_still.png", eye, box.center, fov);
                    WriteLights("(c) still");
                    CheckGlassHighlight();
                    yield return WaitGame(start, 1.5 + 4.0 + 0.1);
                    m.TryGetNodeBounds(subject, out Bounds later);
                    float yawLater = m.TakenOutYaw;
                    float drift = (later.center - still.center).magnitude + (later.size - still.size).magnitude;
                    RenderFrom("sel_c_takenout_later.png", eye, still.center, fov);
                    WriteLine("(c) " + subject.NameEnglish + ": " + F(gap) + " m from the car's grown footprint; " +
                              "TakenOutYaw " + F(yawStill) + " after 1 s, " + F(yawLater) + " after 5.6 s; box moved " +
                              F(drift) + " m; moving " + m.IsMoving);
                    Check(gap <= 0.82f, "(c) taken out, it stands by the car: " + F(gap) + " m from the car's grown " +
                                        "footprint (at most 0.8)");
                    Check(yawLater == yawStill && drift <= 1e-4f && !m.IsMoving,
                        "(c) left alone for 4.6 s it did not move or turn by itself: yaw " + F(yawStill) + " -> " +
                        F(yawLater) + ", box moved " + F(drift) + " m");
                    MeasureShowcaseAllocations("taken out, left alone");
                    shot = true;
                }
                finally
                {
                    Time.captureDeltaTime = 0f;
                    AurelleAmbientMotion.Paused = true;
                }
                break;
            }
            if (!shot)
                Fail("(c) no assembly came out selected");
            m.ResetAll();
            yield return Settle(20f);
            Check(m.TakenOutYaw == 0f && m.TakenOut == null, "(c) ResetAll put it back (TakenOutYaw " +
                                                             F(m.TakenOutYaw) + ")");
        }

        // Seen from above, how far the box stands off the car's rest box grown by 0.15 m (the explorer's footprint).
        private float FootprintGap(Bounds box)
        {
            Vector3 local = box.center - carCenter;
            Vector3 e = box.extents;
            float bf = Vector3.Dot(local, carForward);
            float hf = Mathf.Abs(e.x * carForward.x) + Mathf.Abs(e.z * carForward.z);
            float br = Vector3.Dot(local, carRight);
            float hr = Mathf.Abs(e.x * carRight.x) + Mathf.Abs(e.z * carRight.z);
            Vector3 ce = carBounds.extents;
            float cf = Mathf.Abs(ce.x * carForward.x) + Mathf.Abs(ce.z * carForward.z) + 0.15f;
            float cr = Mathf.Abs(ce.x * carRight.x) + Mathf.Abs(ce.z * carRight.z) + 0.15f;
            float gapF = Mathf.Max(0f, Mathf.Abs(bf) - hf - cf);
            float gapR = Mathf.Max(0f, Mathf.Abs(br) - hr - cr);
            return Mathf.Sqrt(gapF * gapF + gapR * gapR);
        }

        // (g) Click, then drag and let go, then Return parts.
        private IEnumerator ShootDrag()
        {
            m.ResetAll();
            yield return Settle(20f);
            yield return Wait(0.6f, 10);
            MethodInfo processRay = typeof(CarExplorerController).GetMethod("ProcessRay",
                BindingFlags.NonPublic | BindingFlags.Instance, null, new[] { typeof(Ray), typeof(float) }, null);
            if (controller == null || processRay == null)
            {
                Fail("(g) the controller or its ProcessRay was not found");
                yield break;
            }
            Place(carCenter - carRight * (carBounds.extents.magnitude * 0.5f + 2.5f) + carForward * 0.4f);
            yield return Settle(10f);
            yield return Wait(0.3f, 5);
            Vector3 eye = m.ViewCamera.transform.position;
            Vector3 target = carCenter + carForward * 0.4f + Vector3.up * (carBounds.extents.y * -0.1f);
            var ray = new Ray(eye, (target - eye).normalized);
            processRay.Invoke(controller, new object[] { ray, float.PositiveInfinity });
            CarStructureNode picked = m.Selected;
            yield return Wait(0.6f, 10);
            bool still = m.TakenOut == null && !m.IsMoving;
            CompareTransforms("after a click (it only selects)");
            if (picked == null || !m.TryGetNodeBounds(picked, out Bounds box))
            {
                Fail("(g) the click on the car's side selected nothing");
                yield break;
            }
            float fov = FitFov(eye, box, 2.4f, 30f, 60f);
            Vector3 look = box.center + SideOfView(eye, box.center) * 0.35f;
            bool began = controller.BeginDragForTools(ray);
            int count = controller.DraggedPartCount;
            Vector3 aim = target + SideOfView(eye, target) * 0.7f;
            var moved = new Ray(eye, (aim - eye).normalized);
            for (int i = 0; i < 6; i++)
            {
                controller.DragForTools(moved, 0f);
                yield return null;
            }
            RenderFrom("sel_g_drag_held.png", eye, look, fov);
            controller.EndDragForTools(false);
            yield return Wait(1.0f, 10);
            RenderFrom("sel_g_drag_dropped.png", eye, look, fov);
            int dropped = m.DroppedCount;
            WriteLine("(g) clicked " + Name(picked) + " (taken out " + Name(m.TakenOut) + "); drag started " + began +
                      " with " + count + " parts; dropped " + dropped + ", moving " + m.IsMoving);
            Check(still, "(g) a click only selected " + Name(picked) + ": nothing taken out or moving");
            Check(began && count >= 1 && dropped >= 1 && !m.IsMoving,
                "(g) the selection was dragged (" + count + " parts) and left where it was let go of (" + dropped +
                " dropped)");
            m.ReturnDroppedParts();
            yield return Wait(0.6f, 10);
            CompareTransforms("after Return parts");
            m.Select(null);
            yield return Wait(0.4f, 5);
        }

        private static Vector3 SideOfView(Vector3 eye, Vector3 at)
        {
            Vector3 forward = Vector3.ProjectOnPlane(at - eye, Vector3.up);
            if (forward.sqrMagnitude < 1e-4f) forward = Vector3.forward;
            return Vector3.Cross(Vector3.up, forward.normalized).normalized;
        }

        // (d) A hover only: the thinner, half-transparent line, no light.
        private IEnumerator ShootHover()
        {
            m.ResetAll();
            yield return Settle(20f);
            yield return Wait(1.0f, 10);
            CarStructureNode wheel = FrontLeftWheel();
            if (wheel == null || !m.TryGetNodeBounds(wheel, out Bounds box))
            {
                Fail("(d) no front-left wheel");
                yield break;
            }
            Place(box.center - carRight * 2.2f + carForward * 1.2f);
            yield return Wait(0.5f, 10);
            Vector3 eye = m.ViewCamera.transform.position;
            float fov = FitFov(eye, box, 2.6f, 16f, 45f);
            m.Highlight(wheel);
            yield return Wait(0.5f, 10);
            RenderFrom("sel_d_hover.png", eye, box.center, fov);
            WriteLights("(d) hover");
            bool lightsOff = LightsOff(out string lights);
            Check(lightsOff, "(d) a hover lights nothing: " + lights);
            m.Highlight(null);
            yield return Wait(0.3f, 5);
        }

        // (e) A selection cleared, then ResetAll: the same image as before any selection, every showcase light off.
        private IEnumerator ShootCleared()
        {
            m.ResetAll();
            yield return Settle(20f);
            CarStructureNode wheel = FrontLeftWheel();
            if (wheel != null) m.Select(wheel);
            yield return Wait(1.5f, 30);
            m.Select(null);
            yield return Wait(1.0f, 30);
            m.ResetAll();
            yield return Settle(20f);
            yield return Wait(2.0f, 30);
            Color32[] after = RenderFixed("sel_e_rest_after.png");
            float mad = MeanAbsoluteDifference(restBefore, after, out float worst, out int differing);
            Check(mad < 1f, "(e) rest after a cleared selection equals rest before any: mean absolute difference " +
                            mad.ToString("0.####", Inv) + "/255, largest " + F(worst) + "/255, " + differing +
                            " pixels differ");
            bool lightsOff = LightsOff(out string lights);
            Check(lightsOff, "(e) the showcase's lights and focus volume are off: " + lights);
        }

        // (f) The Quest tier (quality level 1): the outline's hull alone and one shadowless key; no rim, sweep or focus.
        private IEnumerator ShootQuestTier()
        {
            int level = QualitySettings.GetQualityLevel();
            m.ResetAll();
            yield return Settle(20f);
            QualitySettings.SetQualityLevel(1, true);
            try
            {
                yield return Wait(0.5f, 10);
                CarStructureNode v6 = nodes.Find(n => n.Id == "powertrain.engine" || n.NameEnglish == "V6 Engine");
                m.SetView(CarExplorerView.Exploded);
                yield return Settle(20f);
                yield return Wait(1.6f, 10);
                if (v6 == null || !m.TryGetNodeBounds(v6, out Bounds box))
                {
                    Fail("(f) no V6 with bounds");
                    yield break;
                }
                Vector3 eye = m.ViewCamera.transform.position;
                float fov = FitFov(eye, box, 1.9f, 22f, 55f);
                m.Select(v6);
                yield return Wait(2f, 30);
                // On the Quest tier the outline skips renderers no camera drew last frame (Renderer.isVisible: the
                // Quest budget's cull-only LOD groups). Batch mode draws no frames of its own, so one unsaved render
                // first, then a frame for the explorer's Update to submit the outline with that visibility.
                RenderUnsaved(eye, box.center, fov);
                yield return null;
                RenderFrom("sel_f_quest_tier_v6.png", eye, box.center, fov);
                WriteLights("(f) quality level 1");
                GameObject key = GameObject.Find("Car Explorer Selection Key");
                GameObject rim = GameObject.Find("Car Explorer Selection Rim");
                GameObject sweep = GameObject.Find("Car Explorer Selection Sweep");
                GameObject focus = GameObject.Find("Car Explorer Selection Focus");
                Light keyLight = key != null ? key.GetComponent<Light>() : null;
                bool keyOk = keyLight != null && keyLight.enabled && keyLight.intensity > 0f &&
                             keyLight.shadows == LightShadows.None;
                bool restOff = (rim == null || !rim.GetComponent<Light>().enabled) &&
                               (sweep == null || !sweep.GetComponent<Light>().enabled) &&
                               (focus == null || !focus.GetComponent<Volume>().enabled);
                Check(keyOk && restOff, "(f) quality level 1: one shadowless key on (" + keyOk + "), rim, sweep and " +
                                        "focus off (" + restOff + ")");
                m.Select(null);
                yield return Wait(0.6f, 10);
            }
            finally
            {
                QualitySettings.SetQualityLevel(level, true);
            }
            yield return Wait(0.5f, 10);
        }

        // The X-ray glass's own highlight (selection and hover on the shell) in the panel's blue, not orange.
        private void CheckGlassHighlight()
        {
            int found = 0, blue = 0;
            foreach (Material material in Resources.FindObjectsOfTypeAll<Material>())
            {
                if (material == null || !material.name.StartsWith("Car Explorer X-Ray (", StringComparison.Ordinal) ||
                    !material.HasProperty("_HighlightColor"))
                    continue;
                found++;
                Color color = material.GetColor("_HighlightColor");
                if (Mathf.Abs(color.r - 0.165f) < 0.02f && Mathf.Abs(color.g - 0.639f) < 0.02f &&
                    Mathf.Abs(color.b - 0.878f) < 0.02f)
                    blue++;
            }
            Check(found > 0 && blue == found, "(c) X-ray glass highlight colour is the panel blue: " + blue + " of " +
                                              found + " glass materials");
        }

        // -------------------------------------------------------------- numbers

        // Renders the selection once as it stands (what the explorer's own Update submitted) and once with the outline
        // submitted again, and counts the outline's blue pixels in each: as many in the first means the editor's
        // render sees the explorer's submission (a second one would draw the half-transparent hover line twice).
        private IEnumerator Diagnose(Vector3 eye, Vector3 look, float fov)
        {
            if (resubmitKnown) yield break;
            resubmit = false;
            Color32[] raw = RenderFrom("sel_diag_raw.png", eye, look, fov);
            resubmit = true;
            Color32[] again = RenderFrom("sel_diag_resubmitted.png", eye, look, fov);
            int rawBlue = CountOutlineBlue(raw), againBlue = CountOutlineBlue(again);
            resubmit = rawBlue < againBlue * 0.8f;
            resubmitKnown = true;
            WriteLine("NOTE outline in editor renders: " + rawBlue + " outline-blue pixels as submitted by Update, " +
                      againBlue + " submitted again; resubmit " + resubmit);
            yield return null;
        }

        private static int CountOutlineBlue(Color32[] pixels)
        {
            int count = 0;
            foreach (Color32 c in pixels)
                if (c.b >= 150 && c.b >= c.r + 70 && c.b >= c.g + 15)
                    count++;
            return count;
        }

        // The showcase's own per-frame code, called directly while the selection is held: managed bytes per call.
        private void MeasureShowcaseAllocations(string what)
        {
            MethodInfo update = typeof(CarExplorerController).GetMethod("UpdateSelectionShowcase",
                BindingFlags.Instance | BindingFlags.NonPublic);
            if (update == null || controller == null) return;
            var call = (Action)Delegate.CreateDelegate(typeof(Action), controller, update);
            call();
            long before = GC.GetAllocatedBytesForCurrentThread();
            const int calls = 60;
            for (int i = 0; i < calls; i++) call();
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Check(bytes == 0, "the showcase's Update allocates nothing per frame (" + what + "): " + bytes + " bytes in " +
                              calls + " calls");
        }

        private void CheckBlocks(CarStructureNode node, string what)
        {
            int renderers = 0, blocks = 0;
            foreach (Renderer renderer in RenderersOf(node))
            {
                renderers++;
                if (renderer.HasPropertyBlock()) blocks++;
            }
            Check(renderers > 0 && blocks == 0, what + ": " + renderers + " renderers, " + blocks +
                                                " with a property block (the selection keeps its own materials)");
        }

        // The renderers of the parts under the node (by the node's transform names is not possible from the model, so
        // the drawn renderers inside the node's box are taken).
        private List<Renderer> RenderersOf(CarStructureNode node)
        {
            var list = new List<Renderer>();
            if (!m.TryGetNodeBounds(node, out Bounds box)) return list;
            box.Expand(0.002f);
            foreach (Renderer renderer in carRoot.GetComponentsInChildren<Renderer>())
            {
                if (!renderer.enabled || !(renderer is MeshRenderer)) continue;
                Bounds bounds = renderer.bounds;
                if (box.Contains(bounds.min) && box.Contains(bounds.max)) list.Add(renderer);
            }
            return list;
        }

        // The showcase's lights and volume as they stand.
        private void WriteLights(string when)
        {
            var line = new StringBuilder("LIGHTS " + when + ":");
            foreach (string name in new[]
                     { "Car Explorer Selection Key", "Car Explorer Selection Rim", "Car Explorer Selection Sweep" })
            {
                GameObject found = GameObject.Find(name);
                Light light = found != null ? found.GetComponent<Light>() : null;
                line.Append(' ').Append(name.Substring("Car Explorer Selection ".Length)).Append(' ');
                if (light == null) line.Append("none");
                else
                    line.Append(light.enabled ? "on " : "off ").Append(F(light.intensity)).Append(" at ")
                        .Append(V(light.transform.position)).Append(" cone ").Append(F(light.spotAngle))
                        .Append(" range ").Append(F(light.range)).Append(" shadows ").Append(light.shadows);
                line.Append(';');
            }
            GameObject focus = GameObject.Find("Car Explorer Selection Focus");
            Volume volume = focus != null ? focus.GetComponent<Volume>() : null;
            line.Append(" Focus ").Append(volume == null ? "none" :
                (volume.enabled ? "on" : "off") + " weight " + F(volume.weight) + " priority " + F(volume.priority));
            if (volume != null && volume.sharedProfile != null &&
                volume.sharedProfile.TryGet(out ColorAdjustments adjustments))
                line.Append(" postExposure ").Append(F(adjustments.postExposure.value));
            GameObject exhibit = GameObject.Find("Car Explorer Exhibit Volume");
            Volume exhibitVolume = exhibit != null ? exhibit.GetComponent<Volume>() : null;
            if (exhibitVolume != null)
                line.Append("; Exhibit ").Append(exhibitVolume.enabled ? "on" : "off").Append(" weight ")
                    .Append(F(exhibitVolume.weight));
            GameObject rigKey = GameObject.Find("Showroom Lighting/Showroom Key Spot");
            Light rig = rigKey != null ? rigKey.GetComponent<Light>() : null;
            if (rig != null) line.Append("; hall key ").Append(F(rig.intensity));
            WriteLine(line.ToString());
        }

        private static bool LightsOff(out string detail)
        {
            var text = new StringBuilder();
            bool off = true;
            foreach (string name in new[]
                     { "Car Explorer Selection Key", "Car Explorer Selection Rim", "Car Explorer Selection Sweep" })
            {
                GameObject found = GameObject.Find(name);
                Light light = found != null ? found.GetComponent<Light>() : null;
                if (light == null) continue;
                bool on = light.enabled && light.intensity > 0f;
                off &= !on;
                text.Append(name).Append(on ? " on " : " off ").Append(F(light.intensity)).Append("; ");
            }
            GameObject focus = GameObject.Find("Car Explorer Selection Focus");
            Volume volume = focus != null ? focus.GetComponent<Volume>() : null;
            if (volume != null)
            {
                bool on = volume.enabled && volume.weight > 0f;
                off &= !on;
                text.Append("focus ").Append(on ? "on" : "off").Append(" weight ").Append(F(volume.weight));
            }
            detail = text.Length > 0 ? text.ToString() : "none made";
            return off;
        }

        // The managed allocations per frame (the explorer's Update included), the selection held still.
        private IEnumerator MeasureGc(string what, CarStructureNode selection)
        {
            ProfilerRecorder recorder = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame");
            long total = 0, max = 0;
            int allocating = 0, frames = 0;
            try
            {
                if (!recorder.Valid)
                {
                    WriteLine("NOTE GC " + what + ": the recorder is not available");
                    yield break;
                }
                yield return null;
                yield return null;
                for (int i = 0; i < GcFrames; i++)
                {
                    yield return null;
                    long sample = recorder.LastValue;
                    total += sample;
                    max = Math.Max(max, sample);
                    if (sample > 0) allocating++;
                    frames++;
                }
            }
            finally
            {
                recorder.Dispose();
            }
            WriteLine("GC " + what + ": " + F(frames > 0 ? (float)total / frames : 0f) + " B per frame on average, " +
                      max + " B at most, " + allocating + " of " + frames + " frames allocating (Play Mode in the " +
                      "editor, editor allocations included)");
        }

        // -------------------------------------------------------------- the car and the visitor

        private void MeasureCar()
        {
            carCenter = carBounds.size.sqrMagnitude > 0f ? carBounds.center : carRoot.position;
            carForward = Vector3.ProjectOnPlane(carRoot.forward, Vector3.up).normalized;
            if (carForward.sqrMagnitude < 0.5f) carForward = Vector3.forward;
            // The hood says where the front is.
            Transform hood = carRoot.Find("BodyHood");
            if (hood != null)
            {
                Renderer[] hoodRenderers = hood.GetComponentsInChildren<Renderer>();
                if (hoodRenderers.Length > 0)
                {
                    Vector3 forward = Vector3.ProjectOnPlane(hoodRenderers[0].bounds.center - carCenter, Vector3.up);
                    if (forward.sqrMagnitude > 0.0001f) carForward = forward.normalized;
                }
            }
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
        }

        // As the explode shots: front-left of the car, its radius plus 2.6 m from its centre, where there is floor.
        private void StandAway()
        {
            if (walk == null || walk.Body == null) return;
            float radius = Mathf.Max(carBounds.extents.x, carBounds.extents.z);
            Vector3 front = (carForward - carRight * 0.8f).normalized;
            for (int k = 0; k < 8; k++)
            {
                float angle = 45f * ((k + 1) / 2) * (k % 2 == 0 ? 1f : -1f);
                Vector3 direction = Quaternion.AngleAxis(angle, Vector3.up) * front;
                Vector3 at = carCenter + direction * (radius + 2.6f);
                if (!Physics.Raycast(new Vector3(at.x, carBounds.min.y + 1.2f, at.z), Vector3.down, out RaycastHit hit,
                        3f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                    continue;
                if (hit.collider.transform.IsChildOf(carRoot)) continue;
                if (Physics.CheckCapsule(hit.point + Vector3.up * 0.4f, hit.point + Vector3.up * 1.6f, 0.3f,
                        Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                    continue;
                walk.PlaceBody(hit.point, Mathf.Atan2(-direction.x, -direction.z) * Mathf.Rad2Deg);
                WriteLine("visitor stands at " + V(hit.point));
                return;
            }
            WriteLine("NOTE no free stand found; the visitor stays at the spawn");
        }

        // The visitor's feet at `at` (on the floor below it), facing the car.
        private void Place(Vector3 at)
        {
            if (walk == null || walk.Body == null) return;
            Vector3 feet = new Vector3(at.x, floorTop, at.z);
            if (Physics.Raycast(new Vector3(at.x, floorTop + 1.5f, at.z), Vector3.down, out RaycastHit hit, 3f,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) && !hit.collider.transform.IsChildOf(carRoot))
                feet = hit.point;
            Vector3 toCar = carCenter - feet;
            walk.PlaceBody(feet, Mathf.Atan2(toCar.x, toCar.z) * Mathf.Rad2Deg);
            WriteLine("visitor placed at " + V(feet));
        }

        // Under the front-left wheel: a brake caliper, else a hub, else a disc, else the wheel itself; drawn now.
        private CarStructureNode CornerPart()
        {
            CarStructureNode wheel = FrontLeftWheel();
            if (wheel == null) return null;
            var under = new List<CarStructureNode>();
            Collect(wheel, under);
            var names = new StringBuilder();
            foreach (CarStructureNode node in under)
                names.Append(node.NameEnglish).Append(m.TryGetNodeBounds(node, out _) ? "" : " (not drawn)").Append(", ");
            WriteLine("(b) under " + wheel.NameEnglish + ": " + names);
            foreach (string word in new[] { "caliper", "hub", "disc", "rotor", "brake" })
                foreach (CarStructureNode node in under)
                    if (node != wheel && node.NameEnglish != null &&
                        node.NameEnglish.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0 &&
                        m.TryGetNodeBounds(node, out _))
                        return node;
            return wheel;
        }

        private static void Collect(CarStructureNode node, List<CarStructureNode> into)
        {
            into.Add(node);
            foreach (CarStructureNode child in node.Children)
                Collect(child, into);
        }

        private CarStructureNode FrontLeftWheel()
        {
            CarStructureNode best = null;
            float front = float.NegativeInfinity;
            foreach (CarStructureNode node in nodes)
            {
                if (node.Kind != CarNodeKind.Assembly || node.SystemName != "Wheels") continue;
                if (!restNodeBounds.TryGetValue(node, out Bounds rest)) continue;
                if (Vector3.Dot(rest.center - carCenter, carRight) >= 0f) continue;
                float along = Vector3.Dot(rest.center - carCenter, carForward);
                if (along > front)
                {
                    front = along;
                    best = node;
                }
            }
            return best;
        }

        private static string Name(CarStructureNode node) => node != null ? node.NameEnglish : "none";

        // The vertical field of view that frames the box `share` times its height (or width) from the eye.
        private static float FitFov(Vector3 eye, Bounds box, float share, float min, float max)
        {
            float distance = Mathf.Max(0.3f, Vector3.Distance(eye, box.center));
            float size = Mathf.Max(box.size.y, Mathf.Max(box.size.x, box.size.z) / ((float)ShotWidth / ShotHeight));
            float fov = 2f * Mathf.Atan(size * share * 0.5f / distance) * Mathf.Rad2Deg;
            return Mathf.Clamp(fov, min, max);
        }

        // -------------------------------------------------------------- rest records

        private void Record()
        {
            var kept = new List<Transform>();
            foreach (Transform node in carRoot.GetComponentsInChildren<Transform>(true))
                if (!node.name.StartsWith("Car Explorer", StringComparison.Ordinal))
                    kept.Add(node);
            transforms = kept.ToArray();
            restPositions = new Vector3[transforms.Length];
            restRotations = new Quaternion[transforms.Length];
            restScales = new Vector3[transforms.Length];
            noise = new bool[transforms.Length];
            for (int i = 0; i < transforms.Length; i++)
            {
                restPositions[i] = transforms[i].localPosition;
                restRotations[i] = transforms[i].localRotation;
                restScales[i] = transforms[i].localScale;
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

        private void CompareTransforms(string when)
        {
            int moved = 0;
            var detail = new StringBuilder();
            for (int i = 0; i < transforms.Length; i++)
            {
                Transform node = transforms[i];
                if (node == null || noise[i]) continue;
                Quaternion r = node.localRotation;
                Vector3 p = node.localPosition, s = node.localScale;
                bool same = p.x.Equals(restPositions[i].x) && p.y.Equals(restPositions[i].y) &&
                            p.z.Equals(restPositions[i].z) && s.x.Equals(restScales[i].x) &&
                            s.y.Equals(restScales[i].y) && s.z.Equals(restScales[i].z) &&
                            r.x.Equals(restRotations[i].x) && r.y.Equals(restRotations[i].y) &&
                            r.z.Equals(restRotations[i].z) && r.w.Equals(restRotations[i].w);
                if (same) continue;
                moved++;
                if (moved <= 6) detail.Append("; ").Append(node.name);
            }
            Check(moved == 0, "every transform of the car exactly at rest " + when + ": " + moved + " differ" + detail);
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

        // -------------------------------------------------------------- waiting

        private static IEnumerator Wait(float seconds, int frames)
        {
            double end = Now + seconds;
            int frame = Time.frameCount + frames;
            while (Now < end || Time.frameCount < frame) yield return null;
        }

        // Until `seconds` of game time after `start` (Time.captureDeltaTime makes it exact frames).
        private static IEnumerator WaitGame(double start, double seconds)
        {
            while (Time.timeAsDouble - start < seconds - 1e-6) yield return null;
        }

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

        // -------------------------------------------------------------- rendering

        private void HideHud()
        {
            if (hud == null || hud.PanelsHidden) return;
            hud.SetPanelsHidden(true);
            hudHidden = true;
        }

        private void ShowHud()
        {
            if (hudHidden && hud != null) hud.SetPanelsHidden(false);
            hudHidden = false;
        }

        private void MakeCamera()
        {
            Camera source = m.ViewCamera;
            var holder = new GameObject("Car Explorer Selection Shots Camera");
            shotCamera = holder.AddComponent<Camera>();
            shotCamera.CopyFrom(source);
            shotCamera.enabled = false;
            shotCamera.cullingMask = source.cullingMask & ~(1 << UiLayer);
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
                name = "Car Explorer Selection Shot",
                antiAliasing = ShotMsaa,
                filterMode = FilterMode.Bilinear
            };
            target.Create();
            small = new RenderTexture(ShotWidth, ShotHeight, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
            {
                name = "Car Explorer Selection Shot Resolved",
                antiAliasing = 1
            };
            small.Create();
            shotCamera.targetTexture = target;
            shotCamera.aspect = (float)ShotWidth / ShotHeight;
            WriteLine("view camera post-processing " + from.renderPostProcessing + ", antialiasing " + from.antialiasing);
        }

        private Color32[] RenderFixed(string file) => RenderFrom(file, RestEye, RestLook, RestFov);

        // A render that is not saved: it only brings the renderers' visibility (Renderer.isVisible) up to date.
        private void RenderUnsaved(Vector3 eye, Vector3 look, float fov)
        {
            shotCamera.fieldOfView = fov;
            shotCamera.transform.SetPositionAndRotation(eye, Quaternion.LookRotation(look - eye, Vector3.up));
            shotCamera.Render();
        }

        private Color32[] RenderFrom(string file, Vector3 eye, Vector3 look, float fov)
        {
            shotCamera.fieldOfView = fov;
            shotCamera.transform.SetPositionAndRotation(eye, Quaternion.LookRotation(look - eye, Vector3.up));
            if (resubmit && drawOutlines != null && controller != null)
                drawOutlines.Invoke(controller, null);
            shotCamera.Render();
            Graphics.Blit(target, small);
            RenderTexture previous = RenderTexture.active;
            RenderTexture.active = small;
            var image = new Texture2D(ShotWidth, ShotHeight, TextureFormat.RGB24, false);
            image.ReadPixels(new Rect(0f, 0f, ShotWidth, ShotHeight), 0, 0, false);
            image.Apply(false);
            RenderTexture.active = previous;
            File.WriteAllBytes(Path.Combine(Output, file), image.EncodeToPNG());
            Color32[] pixels = image.GetPixels32();
            Discard(image);
            shots++;
            WriteLine("shot " + file + " from " + V(eye) + " at " + V(look) + ", field of view " + F(fov));
            return pixels;
        }

        private static float MeanAbsoluteDifference(Color32[] a, Color32[] b, out float worst, out int differing)
        {
            worst = 0f;
            differing = 0;
            if (a == null || b == null || a.Length != b.Length) return 255f;
            double total = 0.0;
            for (int i = 0; i < a.Length; i++)
            {
                int dr = Math.Abs(a[i].r - b[i].r), dg = Math.Abs(a[i].g - b[i].g), db = Math.Abs(a[i].b - b[i].b);
                total += dr + dg + db;
                int largest = Math.Max(dr, Math.Max(dg, db));
                if (largest > 0) differing++;
                if (largest > worst) worst = largest;
            }
            return (float)(total / (a.Length * 3.0));
        }
    }
}
