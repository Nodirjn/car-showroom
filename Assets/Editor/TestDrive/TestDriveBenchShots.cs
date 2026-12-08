using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

/// <summary>
/// The people on the city's seats, checked and photographed, and the street props' colliders audited.
/// Menu: Aurelle > Checks > Test Drive Bench Shots. Batch, with graphics and without -quit:
///   AAC_OUT=DIR AAC_QUALITY=5 Unity -batchmode -projectPath PROJECT -executeMethod TestDriveBenchShots.Run
/// Environment: AAC_OUT (default PROJECT/AAC_Out/bench), AAC_QUALITY (default 5; 1 is the Quest proxy), AAC_CAR
/// (default Tesla), AAC_HOUR (default 13).
/// The run starts a test drive (the visitor standing outside), sets the hour with the clock stopped, then:
/// - SEAT lines: every seated outdoor person (TestDriveIdlePerson) on a seat of TestDriveCity.Seats or a sun lounger,
///   measured on its baked skinned mesh in the seat's frame (x along, y up from the seat surface, z forward from the
///   back edge): 'seat' the lowest point of the body over the seat near the person (about 0 when sitting on it,
///   negative when sunk into it), 'sunk' how many vertices are more than 2 cm inside the seat slab, 'back' the body's
///   nearest approach to the back rest's surface (about 0 when leaning on it, negative inside it), 'feet' the soles'
///   height over the ground in front of the seat. PASS within: seat -0.025..+0.03, sunk under 2 % of the region's
///   vertices, back -0.03..+0.05, feet -0.03..+0.04.
/// - shots NN_kind.png (three-quarter front) and NN_kind_side.png (profile) of up to eight seats with people;
/// - COLLIDER lines: the street dressing's placed props and every small free-standing renderer of the city (bounds
///   touching the ground, 0.35-12 m high, under 2.5 m across) without a collider in the 0.3-1.2 m band a car meets.
/// Report: bench_report.txt in AAC_OUT. Exit code 0 when every seat measurement passes and the shots are written.
/// </summary>
public static class TestDriveBenchShots
{
    private const string MenuPath = "Aurelle/Checks/Test Drive Bench Shots";
    private const string ScenePath = "Assets/Scenes/SampleScene.unity";
    private const string LogPrefix = "[Test Drive Bench Shots] ";
    private const string ReportFile = "bench_report.txt";
    private const string KeyActive = "TestDriveBenchShots.Active", KeyBatch = "TestDriveBenchShots.Batch", KeyStart = "TestDriveBenchShots.Start";
    private const string KeyPhase = "TestDriveBenchShots.Phase", KeyOutput = "TestDriveBenchShots.Output", KeyExit = "TestDriveBenchShots.Exit";
    private const string KeyQualityOriginal = "TestDriveBenchShots.QualityOriginal", KeyCar = "TestDriveBenchShots.Car", KeyHour = "TestDriveBenchShots.Hour";
    private const string KeyLeaveStart = "TestDriveBenchShots.LeaveStart";
    private const int PhaseEntering = 1, PhaseRunning = 2, PhaseLeaving = 3;
    private const float GlobalTimeout = 900f;
    private const int ShotWidth = 1600, ShotHeight = 900, Supersample = 2;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private static Runner runner;
    private static bool leaveAsked;
    private static float lastPlayAsk = -100f;

    [MenuItem(MenuPath, false, 523)]
    private static void RunFromMenu()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) { Debug.LogWarning(LogPrefix + "Leave Play Mode first."); return; }
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        Begin(false);
    }

    public static void Run() => Begin(Application.isBatchMode);

    private static string Env(string name)
    {
        string value = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static string Output => SessionState.GetString(KeyOutput, Path.Combine(Path.GetDirectoryName(Application.dataPath), "AAC_Out", "bench"));
    private static float Elapsed => (float)(EditorApplication.timeSinceStartup - SessionState.GetFloat(KeyStart, 0f));

    private static void Begin(bool batch)
    {
        try
        {
            string output = Path.GetFullPath(Env("AAC_OUT") ?? Path.Combine(Path.GetDirectoryName(Application.dataPath), "AAC_Out", "bench"));
            Directory.CreateDirectory(output);
            int quality = 5;
            if (Env("AAC_QUALITY") != null) quality = int.Parse(Env("AAC_QUALITY"), Inv);
            float hour = Env("AAC_HOUR") != null ? float.Parse(Env("AAC_HOUR"), Inv) : 13f;
            SessionState.SetString(KeyOutput, output);
            SessionState.SetString(KeyCar, Env("AAC_CAR") ?? "Tesla");
            SessionState.SetFloat(KeyHour, hour);
            SessionState.SetBool(KeyBatch, batch);
            SessionState.SetFloat(KeyStart, (float)EditorApplication.timeSinceStartup);
            File.WriteAllText(Path.Combine(output, ReportFile), "# Test drive bench shots, " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv) +
                                                                ", quality " + quality + ", hour " + hour.ToString("0.##", Inv) + "\n");
            Scene active = SceneManager.GetActiveScene();
            if (active.path != ScenePath || active.isDirty) EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            int original = QualitySettings.GetQualityLevel();
            SessionState.SetInt(KeyQualityOriginal, original);
            if (original != quality) QualitySettings.SetQualityLevel(quality, true);
            if (batch) AssetDatabase.DisallowAutoRefresh();
            SessionState.SetInt(KeyExit, 1);
            SessionState.SetInt(KeyPhase, PhaseEntering);
            SessionState.SetBool(KeyActive, true);
            leaveAsked = false;
            lastPlayAsk = Elapsed;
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

    private static void Write(string text)
    {
        try
        {
            File.AppendAllText(Path.Combine(Output, ReportFile), text + "\n");
            Debug.Log(LogPrefix + text);
        }
        catch (Exception e) { Debug.LogException(e); }
    }

    private static void Tick()
    {
        if (!SessionState.GetBool(KeyActive, false)) { EditorApplication.update -= Tick; return; }
        int phase = SessionState.GetInt(KeyPhase, 0);
        try
        {
            if (phase != PhaseLeaving && Elapsed > GlobalTimeout) { Write("FAIL global timeout"); Finish(false); return; }
            if (phase == PhaseEntering)
            {
                if (EditorApplication.isPlaying)
                {
                    SessionState.SetInt(KeyPhase, PhaseRunning);
                    if (SessionState.GetBool(KeyBatch, false)) EditorApplication.LockReloadAssemblies();
                    runner = new Runner();
                }
                else if (!EditorApplication.isPlayingOrWillChangePlaymode && Elapsed - lastPlayAsk > 5f)
                {
                    lastPlayAsk = Elapsed;
                    EditorApplication.isPlaying = true;
                }
            }
            else if (phase == PhaseRunning)
            {
                if (!EditorApplication.isPlaying || runner == null) { Write("FAIL Play Mode ended before the run finished"); Finish(false); return; }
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
                if (SessionState.GetBool(KeyBatch, false))
                {
                    EditorApplication.UnlockReloadAssemblies();
                    EditorApplication.Exit(code);
                }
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
        if (runner != null) { try { runner.Dispose(); } catch (Exception e) { Debug.LogException(e); } runner = null; }
        Write(passed ? "RESULT PASS" : "RESULT FAIL");
        SessionState.SetInt(KeyExit, passed ? 0 : 1);
        SessionState.SetFloat(KeyLeaveStart, Elapsed);
        SessionState.SetInt(KeyPhase, PhaseLeaving);
        leaveAsked = false;
    }

    private static string F(float v) => v.ToString("0.000", Inv);
    private static string V(Vector3 v) => "(" + v.x.ToString("0.0", Inv) + ", " + v.y.ToString("0.00", Inv) + ", " + v.z.ToString("0.0", Inv) + ")";

    private static bool GroundName(string n) =>
        n.Contains("Ground") || n.Contains("Asphalt") || n.Contains("Sidewalk") || n.Contains("Sand") || n.Contains("Plaza") || n.Contains("Paving") ||
        n.Contains("Lawn") || n.Contains("Promenade") || n.Contains("Kerb") || n.Contains("Curb") || n.Contains("Road") || n.Contains("Path") ||
        n.Contains("Lane") || n.Contains("Terrain") || n.Contains("Beach") || n.Contains("Lot") || n.Contains("Surface") || n.Contains("Floor");

    // ------------------------------------------------------------------ the run

    private sealed class Runner : IDisposable
    {
        private static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private readonly Stack<IEnumerator> stack = new Stack<IEnumerator>();
        private int lastFrame = -1;
        private bool passed = true;
        private TestDriveManager manager;
        private Camera cam;
        private RenderTexture big, small;
        private readonly string output = Output;
        private int exceptions;

        public bool Done { get; private set; }
        public bool Passed => passed;

        private struct Placed
        {
            public TestDriveCity.Seat seat;
            public List<TestDriveIdlePerson> people;
        }

        public Runner()
        {
            Application.logMessageReceived += OnLog;
            stack.Push(Run());
        }

        private void OnLog(string message, string trace, LogType type)
        {
            if (type == LogType.Exception) exceptions++;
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
            if (cam != null) Object.Destroy(cam.gameObject);
            foreach (RenderTexture t in new[] { big, small })
                if (t != null) { if (RenderTexture.active == t) RenderTexture.active = null; t.Release(); Object.Destroy(t); }
        }

        private void Fail(string text)
        {
            passed = false;
            Write("FAIL " + text);
        }

        private static IEnumerator Wait(float seconds)
        {
            float end = Time.time + seconds;
            while (Time.time < end) yield return null;
        }

        private string State => typeof(TestDriveManager).GetField("state", Private)?.GetValue(manager)?.ToString() ?? "unknown";

        private IEnumerator Run()
        {
            float end = Time.realtimeSinceStartup + 90f;
            while (TestDriveManager.Instance == null && Time.realtimeSinceStartup < end) yield return null;
            manager = TestDriveManager.Instance;
            if (manager == null) { Fail("no TestDriveManager"); yield break; }
            yield return Wait(1f);
            Write("quality " + QualitySettings.GetQualityLevel() + " (" + QualitySettings.names[QualitySettings.GetQualityLevel()] + "), seats registered " + TestDriveCity.Seats.Count);

            // The drive (city lighting and the time of day run only during one): the visitor standing outside.
            var entries = typeof(TestDriveManager).GetField("entries", Private)?.GetValue(manager) as IList;
            string key = SessionState.GetString(KeyCar, "Tesla");
            int index = -1;
            if (entries != null)
                for (int i = 0; i < entries.Count && index < 0; i++)
                {
                    object profile = entries[i].GetType().GetField("profile", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(entries[i]);
                    string k = profile?.GetType().GetProperty("Key")?.GetValue(profile) as string ?? profile?.GetType().GetField("Key")?.GetValue(profile) as string;
                    if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase)) index = i;
                }
            if (index < 0) index = 0;
            manager.Request(index);
            end = Time.realtimeSinceStartup + 120f;
            while (State != "Outside" && Time.realtimeSinceStartup < end) yield return null;
            if (State != "Outside") Write("NOTE the drive did not reach Outside (state " + State + "); shooting in the showroom light");
            var world = typeof(TestDriveManager).GetField("world", Private)?.GetValue(manager) as TestDriveDayNight;
            if (world != null)
            {
                world.ClockRunning = false;
                world.SetHour(SessionState.GetFloat(KeyHour, 13f));
            }
            yield return Wait(2.5f);

            CreateCamera();
            List<Placed> placed = Measure();
            yield return Wait(0.2f);
            yield return Shots(placed);
            AuditColliders();
            yield return Wait(4f);
            Walkers();
            if (exceptions > 0) Fail(exceptions + " exceptions logged during the run");
        }

        // ---------------------------------------------------------------- seats and people

        private List<TestDriveCity.Seat> AllSeats()
        {
            var seats = new List<TestDriveCity.Seat>(TestDriveCity.Seats);
            foreach (Transform t in Object.FindObjectsByType<Transform>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (t.name != "Sun Lounger") continue;
                float outward = t.localPosition.x >= 0f ? 1f : -1f;
                Vector3 facing = Flat(t.right) * outward;
                Vector3 back = t.position - facing * (t.lossyScale.x * 0.5f);
                back.y = t.position.y + t.lossyScale.y * 0.5f;
                seats.Add(new TestDriveCity.Seat
                {
                    back = back, facing = facing, along = Vector3.Cross(Vector3.up, facing), halfLength = t.lossyScale.z * 0.5f, depth = t.lossyScale.x,
                    groundY = t.parent != null ? t.parent.position.y : back.y - 0.32f, backRestLean = -1f, kind = "sun lounger"
                });
            }
            return seats;
        }

        private static Vector3 Flat(Vector3 v)
        {
            v.y = 0f;
            return v.sqrMagnitude > 1e-8f ? v.normalized : Vector3.forward;
        }

        private List<Placed> Measure()
        {
            List<TestDriveCity.Seat> seats = AllSeats();
            var bySeat = new Dictionary<int, List<TestDriveIdlePerson>>();
            int seated = 0, unseated = 0;
            foreach (TestDriveIdlePerson p in TestDriveIdlePerson.All)
            {
                if (p == null || !p.Seated || p.Indoors) continue;
                seated++;
                Vector3 h = p.Head.position;
                int best = -1;
                float bestD = 0.75f;
                for (int i = 0; i < seats.Count; i++)
                {
                    TestDriveCity.Seat s = seats[i];
                    Vector3 d = h - s.back;
                    float x = Vector3.Dot(d, s.along), z = Vector3.Dot(d, s.facing);
                    if (Mathf.Abs(x) > s.halfLength + 0.1f || z < -0.5f || z > s.depth + 0.3f) continue;
                    float dist = Mathf.Abs(z - 0.1f);
                    if (dist < bestD) { bestD = dist; best = i; }
                }
                if (best < 0)
                {
                    unseated++;
                    Fail("seated person '" + p.name + "' at " + V(p.transform.position) + " has no seat under it");
                    continue;
                }
                if (!bySeat.TryGetValue(best, out List<TestDriveIdlePerson> list)) bySeat[best] = list = new List<TestDriveIdlePerson>();
                list.Add(p);
            }
            Write("seated outdoor people " + seated + ", on a seat " + (seated - unseated) + ", seats with people " + bySeat.Count + " of " + seats.Count);
            var result = new List<Placed>();
            var verts = new List<Vector3>();
            var mesh = new Mesh();
            int measured = 0, bad = 0;
            foreach (var pair in bySeat)
            {
                TestDriveCity.Seat s = seats[pair.Key];
                result.Add(new Placed { seat = s, people = pair.Value });
                foreach (TestDriveIdlePerson p in pair.Value)
                {
                    if (!Bake(p, mesh, verts, out string why)) { Write("SEAT " + s.kind + " at " + V(s.back) + ": no mesh (" + why + ")"); continue; }
                    measured++;
                    if (!Check(p, s, verts)) bad++;
                }
            }
            Object.Destroy(mesh);
            Write("SEATS measured " + measured + " people, " + bad + " outside the limits");
            if (measured == 0) Fail("no seated person could be measured");
            return result;
        }

        /// <summary>
        /// The person's skinned meshes baked to world space. Which baked space BakeMesh gives (with or without the
        /// renderer's scale) is taken from the data: of the four combinations of useScale and the renderer's matrix with or
        /// without scale, the one that puts the head and chest bones nearest the mesh.
        /// </summary>
        private static bool Bake(TestDriveIdlePerson p, Mesh mesh, List<Vector3> world, out string why)
        {
            world.Clear();
            why = string.Empty;
            var local = new List<Vector3>();
            Transform chestBone = p.Chest != null ? p.Chest : p.transform;
            foreach (SkinnedMeshRenderer smr in p.GetComponentsInChildren<SkinnedMeshRenderer>(false))
            {
                if (!smr.enabled || smr.sharedMesh == null) continue;
                List<Vector3> best = null;
                float bestScore = float.MaxValue;
                foreach (bool useScale in new[] { false, true })
                {
                    try { smr.BakeMesh(mesh, useScale); }
                    catch (Exception e) { why = e.Message; continue; }
                    mesh.GetVertices(local);
                    if (local.Count == 0) continue;
                    foreach (Matrix4x4 m in new[] { Matrix4x4.TRS(smr.transform.position, smr.transform.rotation, Vector3.one), smr.transform.localToWorldMatrix })
                    {
                        var list = new List<Vector3>(local.Count);
                        float head = float.MaxValue, chest = float.MaxValue;
                        foreach (Vector3 v in local)
                        {
                            Vector3 w = m.MultiplyPoint3x4(v);
                            list.Add(w);
                            head = Mathf.Min(head, (w - p.Head.position).sqrMagnitude);
                            chest = Mathf.Min(chest, (w - chestBone.position).sqrMagnitude);
                        }
                        float score = Mathf.Sqrt(head) + Mathf.Sqrt(chest);
                        if (score < bestScore) { bestScore = score; best = list; }
                    }
                }
                if (best != null) world.AddRange(best);
            }
            if (world.Count == 0 && why.Length == 0) why = "no vertices";
            return world.Count > 0;
        }

        /// <summary>The SEAT line of one person (see the class summary); false when outside the limits.</summary>
        private static bool Check(TestDriveIdlePerson p, TestDriveCity.Seat s, List<Vector3> verts)
        {
            // Sanity of the baked space: the head bone inside the head.
            float headGap = float.MaxValue;
            foreach (Vector3 v in verts) headGap = Mathf.Min(headGap, (v - p.Head.position).sqrMagnitude);
            headGap = Mathf.Sqrt(headGap);
            float px = Vector3.Dot(p.Head.position - s.back, s.along);
            bool rest = s.HasBackRest;
            float sin = rest ? Mathf.Sin(s.backRestLean * Mathf.Deg2Rad) : 0f, cos = rest ? Mathf.Cos(s.backRestLean * Mathf.Deg2Rad) : 1f;
            float seatLow = float.MaxValue, back = float.MaxValue, feet = float.MaxValue;
            int region = 0, sunk = 0;
            foreach (Vector3 w in verts)
            {
                Vector3 d = w - s.back;
                float x = Vector3.Dot(d, s.along), y = d.y, z = Vector3.Dot(d, s.facing);
                bool near = Mathf.Abs(x - px) < 0.32f;
                if (!near) continue;
                if (z > 0.02f && z < s.depth - 0.02f && Mathf.Abs(x) < s.halfLength && y > -0.08f && y < 0.25f)
                {
                    region++;
                    seatLow = Mathf.Min(seatLow, y);
                    if (y < -0.02f) sunk++;
                }
                if (rest && y > 0.08f && y < 0.4f) back = Mathf.Min(back, y * sin + z * cos);
                if (z > s.depth - 0.05f) feet = Mathf.Min(feet, w.y - s.groundY);
            }
            if (!rest) back = float.NaN;
            bool ok = seatLow > -0.025f && seatLow < 0.03f && sunk < Mathf.Max(5, region / 50) && feet > -0.03f && feet < 0.04f &&
                      (!rest || back > -0.03f && back < 0.05f) && headGap < 0.2f;
            Write("SEAT " + (ok ? "ok " : "BAD ") + s.kind + " at " + V(s.back) + " person '" + p.name + "' x " + F(px) + ": seat " + F(seatLow) +
                  ", sunk " + sunk + "/" + region + ", back " + (rest ? F(back) : "none") + ", feet " + F(feet) + ", head bone to mesh " + F(headGap) + "; " + p.SeatInfo);
            return ok;
        }

        // ---------------------------------------------------------------- shots

        private void CreateCamera()
        {
            var go = new GameObject("Bench Shot Camera");
            cam = go.AddComponent<Camera>();
            Camera main = Camera.main;
            if (main != null) cam.CopyFrom(main);
            cam.enabled = false;
            cam.targetTexture = null;
            cam.fieldOfView = 50f;
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = 2000f;
            UniversalAdditionalCameraData data = cam.GetUniversalAdditionalCameraData();
            data.renderShadows = true;
            if (main != null)
            {
                UniversalAdditionalCameraData m = main.GetUniversalAdditionalCameraData();
                data.renderPostProcessing = m.renderPostProcessing;
                data.antialiasing = m.antialiasing;
            }
            big = new RenderTexture(ShotWidth * Supersample, ShotHeight * Supersample, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { antiAliasing = 4 };
            big.Create();
            small = new RenderTexture(ShotWidth, ShotHeight, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            small.Create();
        }

        private IEnumerator Shots(List<Placed> placed)
        {
            // Two of each kind first (forecourt, parks, bus shelters, loungers), up to eight seats.
            var order = new List<Placed>();
            var perKind = new Dictionary<string, int>();
            foreach (Placed p in placed)
            {
                perKind.TryGetValue(p.seat.kind, out int n);
                if (n >= (p.seat.kind.Contains("park") ? 1 : 2)) continue;
                perKind[p.seat.kind] = n + 1;
                order.Add(p);
            }
            int shot = 0;
            foreach (Placed p in order)
            {
                if (shot >= 8) break;
                shot++;
                TestDriveCity.Seat s = p.seat;
                Vector3 c = s.back + s.facing * (s.depth * 0.5f);
                string name = shot.ToString("00", Inv) + "_" + s.kind.Replace(' ', '_');
                Shoot(name + ".png", c + s.facing * 2.6f + s.along * 1.5f + Vector3.up * 1.0f, c + Vector3.up * 0.2f);
                yield return null;
                // The profile from the open end (a bus shelter's +x end is its ad box).
                Vector3 end = s.kind == "bus shelter" ? -s.along : s.along;
                Shoot(name + "_side.png", c + end * 2.4f + s.facing * 0.35f + Vector3.up * 0.55f, c + Vector3.up * 0.3f - s.facing * 0.05f);
                yield return null;
            }
            Write("shots " + shot + " seats (two views each) in " + output);
            if (shot == 0) Fail("no seat with people to photograph");
        }

        private void Shoot(string file, Vector3 position, Vector3 lookAt)
        {
            cam.transform.SetPositionAndRotation(position, Quaternion.LookRotation(lookAt - position, Vector3.up));
            cam.targetTexture = big;
            cam.aspect = (float)ShotWidth / ShotHeight;
            try { cam.Render(); }
            finally { cam.targetTexture = null; }
            Graphics.Blit(big, small);
            RenderTexture previous = RenderTexture.active;
            RenderTexture.active = small;
            var image = new Texture2D(ShotWidth, ShotHeight, TextureFormat.RGB24, false);
            image.ReadPixels(new Rect(0f, 0f, ShotWidth, ShotHeight), 0, 0, false);
            image.Apply(false);
            RenderTexture.active = previous;
            File.WriteAllBytes(Path.Combine(output, file), image.EncodeToPNG());
            Object.Destroy(image);
            Write("shot " + file + " from " + V(position));
        }

        // ---------------------------------------------------------------- walkers

        /// <summary>The walkers stop for good while a collider is within 0.9 m ahead of them (ExteriorPedestrianAgent.IsBlocked):
        /// the same sphere cast for every walker, and what it hits.</summary>
        private void Walkers()
        {
            int total = 0, blocked = 0;
            var by = new SortedDictionary<string, int>();
            foreach (ExteriorPedestrianAgent a in Object.FindObjectsByType<ExteriorPedestrianAgent>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (!a.enabled) continue;
                total++;
                Vector3 dir = Flat(a.transform.forward);
                if (!Physics.SphereCast(a.transform.position + Vector3.up * 0.7f, 0.22f, dir, out RaycastHit hit, 0.9f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) continue;
                if (hit.collider.transform.root == a.transform.root || hit.collider.GetComponentInParent<ExteriorPedestrianAgent>() != null) continue;
                blocked++;
                string n = hit.collider.name;
                by.TryGetValue(n, out int k);
                by[n] = k + 1;
                if (by[n] == 1) Write("WALKER blocked at " + V(a.transform.position) + " by '" + n + "' under '" + hit.collider.transform.root.name + "'");
            }
            var line = new StringBuilder("WALKERS " + total + ", blocked ahead by a collider " + blocked + ":");
            foreach (var pair in by) line.Append(' ').Append(pair.Key).Append(' ').Append(pair.Value).Append(',');
            Write(line.ToString());
        }

        // ---------------------------------------------------------------- colliders

        private static bool Solid(Collider c) => c != null && c.enabled && !c.isTrigger && !(c is CharacterController) &&
                                                  (c.name.StartsWith("Prop Collider", StringComparison.Ordinal) || !GroundName(c.name));

        private static bool AnySolid(Collider[] hits)
        {
            foreach (Collider c in hits)
                if (Solid(c) && c.GetComponentInParent<TestDriveIdlePerson>() == null) return true;
            return false;
        }

        private static float GroundUnder(Vector3 p, float top)
        {
            float best = float.NegativeInfinity;
            foreach (RaycastHit hit in Physics.RaycastAll(new Vector3(p.x, top + 1f, p.z), Vector3.down, top + 20f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                if (GroundName(hit.collider.name) && hit.point.y > best && hit.point.y < top) best = hit.point.y;
            return float.IsNegativeInfinity(best) ? 0f : best;
        }

        private void AuditColliders()
        {
            Physics.SyncTransforms();
            // The street dressing's placed props.
            FieldInfo field = typeof(TestDriveStreetDressing).GetField("placedAt", BindingFlags.Static | BindingFlags.NonPublic);
            var placed = field?.GetValue(null) as List<(Vector3, string)>;
            var dressing = new SortedDictionary<string, int[]>();
            if (placed != null)
                foreach ((Vector3 p, string what) in placed)
                {
                    float r = what == "bus shelter" ? 1.9f : what == "dumpster" ? 1.0f : 0.3f;
                    bool solid = AnySolid(Physics.OverlapBox(p + Vector3.up * 0.75f, new Vector3(r, 0.45f, r), Quaternion.identity, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore));
                    if (!dressing.TryGetValue(what, out int[] n)) dressing[what] = n = new int[2];
                    n[solid ? 0 : 1]++;
                }
            var line = new StringBuilder("COLLIDER dressing props (with/without):");
            int dressingMissing = 0;
            foreach (var pair in dressing) { line.Append(' ').Append(pair.Key).Append(' ').Append(pair.Value[0]).Append('/').Append(pair.Value[1]).Append(','); dressingMissing += pair.Value[1]; }
            Write(line.ToString() + " missing " + dressingMissing);

            // Every small free-standing renderer of the city.
            var byName = new SortedDictionary<string, (int with, int without, Vector3 at, string root)>();
            foreach (MeshRenderer r in Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (!r.enabled) continue;
                Bounds b = r.bounds;
                if (b.size.y < 0.35f || b.size.y > 12f || Mathf.Max(b.size.x, b.size.z) > 2.5f) continue;
                if (b.min.y > 1.0f || b.max.y < 0.4f) continue;
                if (r.GetComponentInParent<TestDriveVehicle>() != null || r.GetComponentInParent<Rigidbody>() != null || r.GetComponentInParent<TestDriveIdlePerson>() != null ||
                    r.GetComponentInParent<ExteriorTrafficCarAgent>() != null || r.GetComponentInParent<ExteriorCyclistAgent>() != null || r.GetComponentInParent<Animator>() != null) continue;
                Transform top = r.transform;
                while (top.parent != null) top = top.parent;
                if (top.name == "Test Drive" || top.name.Contains("Showroom") || top.name.Contains("Traffic") || top.name.Contains("Pedestrian")) continue;
                float g = GroundUnder(b.center, b.min.y + 0.3f);
                if (b.min.y - g > 0.35f) continue;   // up on something (a roof, a counter)
                if (Mathf.Abs(b.center.x) < 30f && b.center.z > -5f && b.center.z < 32f) continue;   // the showroom pavilion
                Vector3 half = new Vector3(Mathf.Max(0.03f, b.extents.x), 0.45f, Mathf.Max(0.03f, b.extents.z));
                bool solid = AnySolid(Physics.OverlapBox(new Vector3(b.center.x, g + 0.75f, b.center.z), half, Quaternion.identity, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore));
                string n = r.name;
                byName.TryGetValue(n, out var e);
                if (solid) e.with++; else { e.without++; if (e.root == null) { e.at = b.center; e.root = top.name; } }
                byName[n] = e;
            }
            // The street dressing's added colliders: none should be a wide invisible box.
            int added = 0, wide = 0;
            foreach (Collider c in Object.FindObjectsByType<Collider>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (!c.name.StartsWith("Prop Collider", StringComparison.Ordinal)) continue;
                added++;
                Bounds cb = c.bounds;
                if (Mathf.Max(cb.size.x, cb.size.z) <= 1.3f) continue;
                wide++;
                if (wide <= 12) Write("COLLIDER wide prop collider '" + c.name + "' " + V(cb.center) + " size " + V(cb.size));
            }
            Write("COLLIDER prop colliders added " + added + ", wider than 1.3 m " + wide);
            // Trees: a trunk a car can hit.
            int treesWith = 0, treesWithout = 0;
            Vector3 treeAt = Vector3.zero;
            foreach (Transform t in Object.FindObjectsByType<Transform>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (!t.name.StartsWith("Street Tree", StringComparison.Ordinal) || t.Find("Generated Tree") == null) continue;
                float g = GroundUnder(t.position, t.position.y + 0.5f);
                bool solid = AnySolid(Physics.OverlapCapsule(new Vector3(t.position.x, g + 0.4f, t.position.z), new Vector3(t.position.x, g + 1.2f, t.position.z), 0.25f,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore));
                if (solid) treesWith++; else { if (treesWithout == 0) treeAt = t.position; treesWithout++; }
            }
            Write("COLLIDER street trees with a trunk collider " + treesWith + ", without " + treesWithout + (treesWithout > 0 ? " e.g. at " + V(treeAt) : ""));
            var missing = new List<KeyValuePair<string, (int with, int without, Vector3 at, string root)>>();
            foreach (var pair in byName) if (pair.Value.without > 0) missing.Add(pair);
            missing.Sort((a, b) => b.Value.without.CompareTo(a.Value.without));
            int total = 0;
            foreach (var pair in missing) total += pair.Value.without;
            Write("COLLIDER city renderers: " + byName.Count + " names, " + missing.Count + " names with some renderers lacking a collider (" + total + " renderers)");
            foreach (var pair in missing)
                Write("COLLIDER missing " + pair.Value.without + " (with " + pair.Value.with + ") '" + pair.Key + "' e.g. at " + V(pair.Value.at) + " under '" + pair.Value.root + "'");
        }
    }
}
