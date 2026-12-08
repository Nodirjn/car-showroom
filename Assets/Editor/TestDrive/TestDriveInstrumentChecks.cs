using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

/// <summary>
/// Batch checks of the live instruments (TestDriveInstruments) and the desktop messages (TestDriveMessages). For each
/// car (AAC_CARS, default M4,E30,Concept,Tesla) the run starts a test drive and seats the visitor, then checks: no
/// synthetic cluster panel and no head-up display speed panel except in the Model 3; the hint line at 0.5 s and gone at
/// 9 s; F1 shows the card; a repair hold shows the bar on the line. With the street held still it drives 5 s at full
/// throttle and reads back the instrument state against the vehicle (speed +/- 1 km/h, rpm +/- 1/40 of the range; E30
/// needles within 2 deg), saves drive_CAR.png, checks the E30 tach at 0 with the engine off, then crashes the car into
/// the bench wall at 50 km/h and checks the warnings (M4 engine tell-tale and rising coolant arc, E30 rising coolant
/// needle, Concept SYSTEM FAULT) and that Repair clears them.
/// Menu: Aurelle > Checks > Test Drive Instrument Checks. Batch (with graphics, without -quit):
///   AAC_OUT=DIR Unity -batchmode -projectPath PROJECT -executeMethod TestDriveInstrumentChecks.Run
/// AAC_QUALITY sets the quality level for the run (restored afterwards). Exit code 0 when every check passes.
/// </summary>
public static class TestDriveInstrumentChecks
{
    private const string ScenePath = "Assets/Scenes/SampleScene.unity";
    private const string LogPrefix = "[Instrument Checks] ";
    private const string ResultFile = "instrument_checks.txt";
    private const string KeyActive = "TestDriveInstrumentChecks.Active";
    private const string KeyBatch = "TestDriveInstrumentChecks.Batch";
    private const string KeyStart = "TestDriveInstrumentChecks.Start";
    private const string KeyPhase = "TestDriveInstrumentChecks.Phase";
    private const string KeyOutput = "TestDriveInstrumentChecks.Output";
    private const string KeyExit = "TestDriveInstrumentChecks.Exit";
    private const string KeyCars = "TestDriveInstrumentChecks.Cars";
    private const string KeyQuality = "TestDriveInstrumentChecks.Quality";
    private const string KeyLeave = "TestDriveInstrumentChecks.Leave";
    private const int Entering = 1, Running = 2, Leaving = 3;
    private const float Timeout = 1300f;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static Checks runner;
    private static bool leaveAsked;

    [MenuItem("Aurelle/Checks/Test Drive Instrument Checks", false, 523)]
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

    private static string Output => SessionState.GetString(KeyOutput, Path.Combine(Path.GetDirectoryName(Application.dataPath), "AAC_Out", "instrument_checks"));
    private static float Elapsed => (float)(EditorApplication.timeSinceStartup - SessionState.GetFloat(KeyStart, 0f));

    private static void Begin(bool batch)
    {
        try
        {
            string output = Path.GetFullPath(Env("AAC_OUT") ?? Path.Combine(Path.GetDirectoryName(Application.dataPath), "AAC_Out", "instrument_checks"));
            Directory.CreateDirectory(output);
            SessionState.SetString(KeyOutput, output);
            SessionState.SetString(KeyCars, Env("AAC_CARS") ?? "M4,E30,Concept,Tesla");
            SessionState.SetBool(KeyBatch, batch);
            SessionState.SetFloat(KeyStart, (float)EditorApplication.timeSinceStartup);
            File.WriteAllText(Path.Combine(output, ResultFile), "# Test drive instrument checks, " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv) + "\n");
            Scene active = SceneManager.GetActiveScene();
            if (active.path != ScenePath || active.isDirty) EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            string q = Env("AAC_QUALITY");
            if (q != null && int.TryParse(q, NumberStyles.Integer, Inv, out int quality) && quality >= 0 && quality < QualitySettings.names.Length)
            {
                SessionState.SetInt(KeyQuality, QualitySettings.GetQualityLevel());
                QualitySettings.SetQualityLevel(quality, true);
            }
            File.AppendAllText(Path.Combine(output, ResultFile), "# quality " + QualitySettings.GetQualityLevel() + " (" + QualitySettings.names[QualitySettings.GetQualityLevel()] + ")\n");
            if (batch) AssetDatabase.DisallowAutoRefresh();
            SessionState.SetInt(KeyExit, 1);
            SessionState.SetInt(KeyPhase, Entering);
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

    private static void Tick()
    {
        if (!SessionState.GetBool(KeyActive, false)) { EditorApplication.update -= Tick; return; }
        int phase = SessionState.GetInt(KeyPhase, 0);
        try
        {
            if (phase != Leaving && Elapsed > Timeout) { Write("FAIL global timeout"); Finish(false); return; }
            if (phase == Entering)
            {
                if (!EditorApplication.isPlaying) return;
                SessionState.SetInt(KeyPhase, Running);
                if (SessionState.GetBool(KeyBatch, false)) EditorApplication.LockReloadAssemblies();
                runner = new Checks();
            }
            else if (phase == Running)
            {
                if (!EditorApplication.isPlaying || runner == null) { Write("FAIL Play Mode ended early"); Finish(false); return; }
                runner.Advance();
                if (runner.Done) Finish(runner.Passed);
            }
            else if (phase == Leaving)
            {
                if (EditorApplication.isPlaying && Elapsed - SessionState.GetFloat(KeyLeave, 0f) < 60f)
                {
                    if (!leaveAsked) { leaveAsked = true; EditorApplication.isPlaying = false; }
                    return;
                }
                int original = SessionState.GetInt(KeyQuality, -1);
                if (original >= 0) { QualitySettings.SetQualityLevel(original, true); SessionState.EraseInt(KeyQuality); }
                int code = SessionState.GetInt(KeyExit, 1);
                SessionState.SetBool(KeyActive, false);
                EditorApplication.update -= Tick;
                Debug.Log(LogPrefix + "finished, exit code " + code);
                if (SessionState.GetBool(KeyBatch, false)) EditorApplication.Exit(code);
            }
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            Write("FAIL " + e.GetType().Name + ": " + e.Message);
            if (phase == Leaving)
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
        if (SessionState.GetInt(KeyPhase, 0) == Leaving) return;
        if (runner != null) { try { runner.Dispose(); } catch (Exception e) { Debug.LogException(e); } runner = null; }
        Write(passed ? "RESULT PASS" : "RESULT FAIL");
        SessionState.SetInt(KeyExit, passed ? 0 : 1);
        SessionState.SetFloat(KeyLeave, Elapsed);
        SessionState.SetInt(KeyPhase, Leaving);
        leaveAsked = true;
        if (EditorApplication.isPlaying) EditorApplication.isPlaying = false;
    }

    private static void Write(string text)
    {
        text = text.Replace('\n', ' ').Replace('\r', ' ');
        try { File.AppendAllText(Path.Combine(Output, ResultFile), text + "\n"); } catch (Exception e) { Debug.LogException(e); }
        Debug.Log(LogPrefix + text);
    }

    private static string F(float v) => v.ToString("0.###", Inv);

    /// <summary>
    /// Showroom close-ups (edit mode, no Play Mode) of the Concept's generated textures: the instrument pod, the rear
    /// plate, a brake caliper and the windscreen frit, framed along each part's mean normal, into
    /// AAC_OUT/showroom_concept.png (2 x 2 panels). Exit code 0 when all four parts were found.
    /// </summary>
    public static void Showroom()
    {
        int code = 1;
        try
        {
            string output = Path.GetFullPath(Env("AAC_OUT") ?? Path.Combine(Path.GetDirectoryName(Application.dataPath), "AAC_Out", "instrument_checks"));
            Directory.CreateDirectory(output);
            EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            string[] names = { "Car_Concept_Dashboard", "Car_Concept_LicensePlate", "Car_Concept_Caliper_Red", "Car_Concept_Glass_Windscreen" };
            float[] distance = { 0.45f, 0.9f, 0.55f, 2.2f };
            const int pw = 800, ph = 450;
            var sheet = new Texture2D(pw * 2, ph * 2, TextureFormat.RGB24, false);
            var holder = new GameObject("Instrument Showroom Camera");
            Camera cam = holder.AddComponent<Camera>();
            cam.nearClipPlane = 0.01f;
            cam.farClipPlane = 200f;
            cam.fieldOfView = 40f;
            var rt = new RenderTexture(pw, ph, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { antiAliasing = 4 };
            int found = 0;
            for (int k = 0; k < names.Length; k++)
            {
                if (!FindPart(names[k], out Vector3 centre, out Vector3 normal, out string owner))
                {
                    Debug.Log(LogPrefix + "SHOWROOM " + names[k] + ": not found");
                    continue;
                }
                found++;
                // The pod: from the driver's side (the car faces +z in the showroom, its plate looks along -z).
                if (k == 0 && FindPart(names[1], out Vector3 plateCentre, out Vector3 plateNormal, out string _))
                    normal = (Vector3.ProjectOnPlane(plateNormal, Vector3.up).normalized + Vector3.up * 0.35f).normalized;
                // Look along the part's mean normal from outside.
                Vector3 up = Mathf.Abs(Vector3.Dot(normal, Vector3.up)) > 0.95f ? Vector3.forward : Vector3.up;
                holder.transform.position = centre + normal * distance[k];
                holder.transform.rotation = Quaternion.LookRotation(-normal, up);
                cam.targetTexture = rt;
                cam.Render();
                cam.targetTexture = null;
                RenderTexture.active = rt;
                var tex = new Texture2D(pw, ph, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, pw, ph), 0, 0);
                tex.Apply();
                RenderTexture.active = null;
                int ox = (k % 2) * pw, oy = (1 - k / 2) * ph;
                sheet.SetPixels(ox, oy, pw, ph, tex.GetPixels());
                Object.DestroyImmediate(tex);
                Debug.Log(LogPrefix + "SHOWROOM " + names[k] + " on " + owner + " at " + centre.ToString("F3") + " normal " + normal.ToString("F2"));
            }
            sheet.Apply();
            File.WriteAllBytes(Path.Combine(output, "showroom_concept.png"), sheet.EncodeToPNG());
            Object.DestroyImmediate(sheet);
            Object.DestroyImmediate(holder);
            rt.Release();
            Object.DestroyImmediate(rt);
            Debug.Log(LogPrefix + "SHOWROOM wrote " + Path.Combine(output, "showroom_concept.png") + ", " + found + " of " + names.Length + " parts");
            code = found == names.Length ? 0 : 1;
        }
        catch (Exception e) { Debug.LogException(e); }
        if (Application.isBatchMode) EditorApplication.Exit(code);
    }

    /// <summary>World centre and mean outward normal of the sub-meshes that use a material whose name starts with
    /// <paramref name="material"/> (the first renderer found in the open scene).</summary>
    private static bool FindPart(string material, out Vector3 centre, out Vector3 normal, out string owner)
    {
        centre = normal = Vector3.zero;
        owner = null;
        foreach (MeshRenderer r in Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            Material[] mats = r.sharedMaterials;
            MeshFilter filter = r.GetComponent<MeshFilter>();
            Mesh mesh = filter != null ? filter.sharedMesh : null;
            if (mesh == null) continue;
            for (int s = 0; s < mats.Length && s < mesh.subMeshCount; s++)
            {
                if (mats[s] == null || !mats[s].name.StartsWith(material, StringComparison.Ordinal)) continue;
                Vector3[] v = mesh.vertices, n = mesh.normals;
                int[] tris = mesh.GetTriangles(s);
                if (tris.Length == 0) continue;
                Vector3 sum = Vector3.zero, sumN = Vector3.zero;
                float area = 0f;
                Matrix4x4 m = r.transform.localToWorldMatrix;
                for (int t = 0; t + 2 < tris.Length; t += 3)
                {
                    Vector3 a = m.MultiplyPoint3x4(v[tris[t]]), b = m.MultiplyPoint3x4(v[tris[t + 1]]), c = m.MultiplyPoint3x4(v[tris[t + 2]]);
                    Vector3 cross = Vector3.Cross(b - a, c - a);
                    float w = cross.magnitude * 0.5f;
                    Vector3 face = n != null && n.Length == v.Length
                        ? m.MultiplyVector(n[tris[t]] + n[tris[t + 1]] + n[tris[t + 2]]).normalized
                        : cross.normalized;
                    sum += (a + b + c) / 3f * w;
                    sumN += face * w;
                    area += w;
                }
                if (area <= 0f || sumN.sqrMagnitude < 1e-12f) continue;
                centre = sum / area;
                normal = sumN.normalized;
                owner = r.name;
                return true;
            }
        }
        return false;
    }

    private sealed class Checks : IDisposable
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private readonly Stack<IEnumerator> stack = new Stack<IEnumerator>();
        private int lastFrame = -1;
        private TestDriveManager manager;
        private TestDriveVehicle car;
        private Camera view;
        private TestDriveDayNight world;
        private bool worldEnabled = true;
        private readonly List<KeyValuePair<GameObject, bool>> hidden = new List<KeyValuePair<GameObject, bool>>();
        private readonly List<KeyValuePair<Behaviour, bool>> disabled = new List<KeyValuePair<Behaviour, bool>>();
        private int exceptions;
        public bool Done { get; private set; }
        public bool Passed { get; private set; } = true;

        public Checks()
        {
            Application.logMessageReceived += OnLog;
            stack.Push(Sequence());
        }

        private void OnLog(string message, string trace, LogType type)
        {
            if (type == LogType.Exception && exceptions++ < 3) Write("EXCEPTION " + message);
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
            if (manager != null) manager.enabled = true;
            if (world != null) world.enabled = worldEnabled;
            foreach (var d in disabled) if (d.Key != null) d.Key.enabled = d.Value;
            foreach (var h in hidden) if (h.Key != null) h.Key.SetActive(h.Value);
        }

        private void Check(bool ok, string text)
        {
            Write((ok ? "CHECK PASS " : "CHECK FAIL ") + text);
            if (!ok) Passed = false;
        }

        private static IEnumerator Wait(float seconds)
        {
            float end = Time.time + seconds;
            while (Time.time < end) yield return null;
        }

        private string State => manager == null ? "none" : typeof(TestDriveManager).GetField("state", Private)?.GetValue(manager)?.ToString() ?? "?";

        private IEnumerator WaitState(string s, float timeout)
        {
            float end = Time.realtimeSinceStartup + timeout;
            while (State != s && Time.realtimeSinceStartup < end) yield return null;
        }

        private void StartPrivate(string method)
        {
            MethodInfo info = typeof(TestDriveManager).GetMethod(method, Private);
            manager.StartCoroutine((IEnumerator)info.Invoke(manager, null));
        }

        private int EntryIndex(string key)
        {
            var entries = typeof(TestDriveManager).GetField("entries", Private)?.GetValue(manager) as IList;
            if (entries == null) return -1;
            for (int i = 0; i < entries.Count; i++)
            {
                object profile = entries[i].GetType().GetField("profile")?.GetValue(entries[i]) ?? entries[i].GetType().GetField("profile", Private)?.GetValue(entries[i]);
                if (profile is TestDriveCarProfile p && string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase)) return i;
            }
            return -1;
        }

        private void Hide(GameObject go)
        {
            if (go == null) return;
            hidden.Add(new KeyValuePair<GameObject, bool>(go, go.activeSelf));
            go.SetActive(false);
        }

        private void Disable(Behaviour b)
        {
            if (b == null) return;
            disabled.Add(new KeyValuePair<Behaviour, bool>(b, b.enabled));
            b.enabled = false;
        }

        private void HoldStreetStill()
        {
            foreach (ExteriorPedestrianAgent a in Object.FindObjectsByType<ExteriorPedestrianAgent>(FindObjectsSortMode.None)) Hide(a.gameObject);
            foreach (ExteriorCyclistAgent a in Object.FindObjectsByType<ExteriorCyclistAgent>(FindObjectsSortMode.None)) Hide(a.gameObject);
            foreach (ExteriorTrafficCarAgent a in Object.FindObjectsByType<ExteriorTrafficCarAgent>(FindObjectsSortMode.None)) Hide(a.gameObject);
            foreach (string name in new[] { "Street Life", "Shoppers", "Birds" }) Hide(GameObject.Find(name));
            foreach (ExteriorTrafficSignal s in Object.FindObjectsByType<ExteriorTrafficSignal>(FindObjectsSortMode.None)) Disable(s);
            Physics.SyncTransforms();
        }

        private void SetDay()
        {
            if (world == null) return;
            MethodInfo setter = typeof(TestDriveDayNight).GetMethod("SetHour", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(float) }, null);
            if (setter != null) setter.Invoke(world, new object[] { 13f });
            world.enabled = false;
            car.SetLights(false);
        }

        private void Shot(string name)
        {
            if (view == null) return;
            var rt = new RenderTexture(1600, 900, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { antiAliasing = 4 };
            RenderTexture previous = view.targetTexture;
            view.targetTexture = rt;
            view.Render();
            view.targetTexture = previous;
            RenderTexture.active = rt;
            var tex = new Texture2D(1600, 900, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, 1600, 900), 0, 0);
            tex.Apply();
            RenderTexture.active = null;
            File.WriteAllBytes(Path.Combine(Output, name + ".png"), tex.EncodeToPNG());
            Object.Destroy(tex);
            rt.Release();
            Object.Destroy(rt);
            Write("SHOT " + name + ".png");
        }

        private IEnumerator Sequence()
        {
            float end = Time.realtimeSinceStartup + 90f;
            while (TestDriveManager.Instance == null && Time.realtimeSinceStartup < end) yield return null;
            manager = TestDriveManager.Instance;
            if (manager == null) { Check(false, "TestDriveManager present"); yield break; }
            yield return Wait(1f);
            world = typeof(TestDriveManager).GetField("world", Private)?.GetValue(manager) as TestDriveDayNight;
            if (world != null) worldEnabled = world.enabled;
            foreach (string key in SessionState.GetString(KeyCars, "M4").Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                yield return Car(key);
            if (exceptions > 0) Check(false, exceptions + " exceptions logged");
        }

        private IEnumerator Car(string key)
        {
            manager.enabled = true;
            int index = EntryIndex(key);
            if (index < 0) { Check(false, key + ": test drive entry exists"); yield break; }
            if (State != "Showroom")
            {
                StartPrivate("ReturnToShowroom");
                yield return WaitState("Showroom", 30f);
            }
            manager.Request(index);
            yield return WaitState("Outside", 120f);
            if (State != "Outside") { Check(false, key + ": test drive starts (state " + State + ")"); yield break; }
            yield return Wait(0.5f);
            StartPrivate("EnterCar");
            yield return WaitState("Seated", 30f);
            float seatedAt = Time.time;
            if (!manager.TryGetDrive(out car, out view, out bool _)) { Check(false, key + ": seated"); yield break; }
            TestDriveDashboard dash = car.Dashboard;
            TestDriveInstruments inst = car.GetComponent<TestDriveInstruments>();
            InstrumentKind kind = TestDriveInstruments.KindOf(car.Profile);
            bool tesla = kind == InstrumentKind.CentreScreenAndHud;

            // Structure.
            bool panel = false;
            foreach (Transform t in car.GetComponentsInChildren<Transform>(true)) if (t.name == "Instrument Cluster Display") panel = true;
            Check(!panel, key + ": no 'Instrument Cluster Display' object");
            Check(dash != null && dash.HasHud == tesla, key + ": head-up display speed panel " + (tesla ? "present" : "absent"));
            if (!tesla) Check(inst != null && inst.Kind == kind, key + ": instruments " + kind + " built");

            // Desktop messages: hint at 0.5 s, gone at 9 s.
            TestDriveMessages msgs = dash != null ? dash.Messages : null;
            if (msgs != null)
            {
                while (Time.time < seatedAt + 0.5f) yield return null;
                Check(msgs.LineShowing && msgs.LineText == TestDriveMessages.Hint, key + ": hint line at 0.5 s (alpha " + F(msgs.LineAlpha) + ", '" + msgs.LineText + "')");
                yield return Wait(1f);
                if (key == "M4" || key == "Tesla") Shot("seated_" + key);
                while (Time.time < seatedAt + 9f) yield return null;
                Check(!msgs.LineShowing, key + ": hint line gone at 9 s (alpha " + F(msgs.LineAlpha) + ")");
                manager.enabled = false;
                dash.SetHelp(true);
                yield return Wait(0.6f);
                Check(msgs.CardShowing, key + ": F1 card shows");
                dash.SetHelp(false);
                dash.SetHold(0.5f, "Hold to repair");
                yield return Wait(0.3f);
                Check(msgs.HoldShowing && msgs.LineText == "Hold to repair", key + ": repair hold shows the bar on the line (" + msgs.LineText + ")");
                dash.SetHold(0f);
                yield return Wait(0.8f);
            }
            manager.enabled = false;
            if (tesla || inst == null) yield break;

            // Drive 5 s at full throttle on the street, held still.
            HoldStreetStill();
            SetDay();
            car.StartEngine();
            float until = Time.time + 6f;
            while (!car.EngineRunning && Time.time < until) yield return null;
            car.SetSelector(TestDriveVehicle.Selector.D);
            float driveStart = Time.time, driveEnd = Time.time + 5f;
            bool pushed = false;
            while (Time.time < driveEnd)
            {
                car.SetDriverInput(1f, 0f, 0f, false, false);
                if (!pushed && Time.time > driveStart + 1.5f && car.SpeedKmh < 3f)
                {
                    // The car does not pull away from rest (not an instrument matter): report the wheels, then give it
                    // a push to 15 km/h so the instruments can still be checked against a moving car.
                    pushed = true;
                    var sb = new System.Text.StringBuilder();
                    sb.Append("NOTE ").Append(key).Append(": no launch from rest after 1.5 s of full throttle: kinematic ").Append(car.Body.isKinematic)
                      .Append(", sleeping ").Append(car.Body.IsSleeping()).Append(", handbrake ").Append(car.Handbrake).Append(", rpm ").Append(F(car.Rpm))
                      .Append(", drive torque ").Append(car.Tyres != null ? F(car.Tyres.DriveTorque) : "?");
                    if (car.Tyres != null)
                        for (int i = 0; i < car.Tyres.Wheels.Length; i++)
                        {
                            TestDriveTyreModel.Wheel w = car.Tyres.Wheels[i];
                            sb.Append("; w").Append(i).Append(" grounded ").Append(w.Grounded).Append(" omega ").Append(F(w.Omega)).Append(" drive ").Append(F(w.DriveTorque))
                              .Append(" brake ").Append(F(w.BrakeTorque)).Append(" tc ").Append(F(w.TractionScale)).Append(" load ").Append(F(w.Load))
                              .Append(" slip ").Append(F(w.SlipRatio)).Append(" Fx ").Append(F(w.LongForce));
                        }
                    Write(sb.ToString());
                    car.Body.linearVelocity = car.transform.forward * (15f / 3.6f);
                    if (car.Tyres != null) car.Tyres.SyncSpin();
                    driveEnd = Time.time + 3.5f;
                }
                yield return null;
            }
            // Not right after a shift: the tach needle is still swinging.
            float settle = Time.time + 1.2f;
            while (car.ShiftedRecently && Time.time < settle) { car.SetDriverInput(1f, 0f, 0f, false, false); yield return null; }
            yield return null;
            Vector4 s = inst.ScreenMaterial.GetVector("_State");
            float rpm01 = car.Rpm / TestDriveInstruments.TachMaxRpm;
            Write("DRIVE " + key + ": " + F(car.SpeedKmh) + " km/h, " + F(car.Rpm) + " rpm, gear " + car.GearLabel + ", state " + s.ToString("F3"));
            if (kind == InstrumentKind.AnalogDials)
            {
                float speedWant = TestDriveInstruments.DialAngle(car.SpeedKmh, TestDriveInstruments.SpeedoMaxKmh);
                float tachWant = TestDriveInstruments.DialAngle(car.Rpm, TestDriveInstruments.TachMaxRpm);
                Check(Mathf.Abs(inst.SpeedNeedleDeg - speedWant) <= 2f, key + ": speed needle " + F(inst.SpeedNeedleDeg) + " deg vs " + F(speedWant));
                Check(Mathf.Abs(inst.TachNeedleDeg - tachWant) <= 2f, key + ": tach needle " + F(inst.TachNeedleDeg) + " deg vs " + F(tachWant));
            }
            else
            {
                Check(Mathf.Abs(s.x - car.SpeedKmh) <= 1f, key + ": speed in the block " + F(s.x) + " vs " + F(car.SpeedKmh) + " km/h");
                Check(Mathf.Abs(s.z - rpm01) <= 1f / 40f, key + ": rpm in the block " + F(s.z) + " vs " + F(rpm01));
                if (kind == InstrumentKind.ConceptPod)
                    Check(Mathf.Abs(Mathf.Round(s.z * 20f) - Mathf.Round(rpm01 * 20f)) <= 1f, key + ": left arc segments " + Mathf.Round(s.z * 20f) + " vs " + Mathf.Round(rpm01 * 20f));
                float wantCode = 130f + car.Gear + 1;
                Check(Mathf.Abs(s.y - wantCode) < 0.5f, key + ": gear code " + F(s.y) + " vs " + F(wantCode));
            }
            Shot("drive_" + key);
            car.SetDriverInput(0f, 1f, 0f, false, false);
            float stopBy = Time.time + 8f;
            while (car.SpeedKmh > 2f && Time.time < stopBy) { car.SetDriverInput(0f, 1f, 0f, false, false); yield return null; }
            if (kind == InstrumentKind.AnalogDials)
            {
                car.StopEngine();
                yield return Wait(2f);
                Check(Mathf.Abs(inst.TachNeedleDeg - TestDriveInstruments.NeedleA0) <= 2f, key + ": tach reads 0 with the engine off (" + F(inst.TachNeedleDeg) + " deg)");
                car.StartEngine();
                yield return Wait(1.5f);
            }

            // The headset's message on the car's own display (depth tested), shot from the desktop seat.
            inst.Message("Drivetrain malfunction. Drive moderately", 3f);
            inst.SetHold(0.6f, null);
            yield return null;
            yield return null;
            Check(inst.MessageActive, key + ": headset message shows on the car's display");
            Shot("message_" + key);
            inst.SetHold(0f, null);
            inst.Message(string.Empty, 0f);

            // 50 km/h into the bench wall.
            TestDriveCrashBench bench = car.GetComponent<TestDriveCrashBench>();
            if (bench == null) { Check(false, key + ": crash bench present"); yield break; }
            bench.ShowReadout = false;
            bench.Launch(TestDriveCrashBench.Target.Wall, 50f, 0f);
            yield return Wait(4f);
            float coolant0 = inst.Coolant01, needle0 = inst.CoolantNeedleDeg;
            Write("CRASH " + key + ": engine health " + F(car.EngineHealth) + ", limp " + car.LimpMode + ", warn " + inst.Warn.ToString("F3") +
                  ", lamp " + inst.EngineLamp + ", SRS " + inst.SrsLamp + ", fault " + inst.SystemFault + ", coolant " + F(coolant0));
            yield return Wait(3f);
            if (kind == InstrumentKind.ModelScreen)
            {
                Check(inst.EngineLamp && ((int)inst.ScreenMaterial.GetVector("_Warn").x & 1) != 0, key + ": engine tell-tale after the crash");
                Check(inst.Coolant01 > coolant0 + 0.02f, key + ": coolant arc rising " + F(coolant0) + " -> " + F(inst.Coolant01));
            }
            else if (kind == InstrumentKind.AnalogDials)
                Check(inst.CoolantNeedleDeg > needle0 + 1f, key + ": coolant needle rising " + F(needle0) + " -> " + F(inst.CoolantNeedleDeg) + " deg");
            else if (kind == InstrumentKind.ConceptPod)
                Check(inst.SystemFault && ((int)inst.ScreenMaterial.GetVector("_Warn").x & 8) != 0, key + ": SYSTEM FAULT after the crash");
            Shot("crash_" + key);
            car.SetDriverInput(0f, 0f, 0f, false, false);
            car.SetSelector(TestDriveVehicle.Selector.P);
            bench.ClearObstacle();
            yield return Wait(0.3f);
            car.Repair();
            yield return Wait(0.5f);
            Check(!inst.EngineLamp && !inst.SrsLamp && !inst.SystemFault && Mathf.Abs(inst.Coolant01 - TestDriveInstruments.CoolantNormal) < 0.01f,
                key + ": Repair clears the warnings (lamp " + inst.EngineLamp + ", SRS " + inst.SrsLamp + ", fault " + inst.SystemFault + ", coolant " +
                F(inst.Coolant01) + ", engine health " + F(car.EngineHealth) + ")");
        }
    }
}
