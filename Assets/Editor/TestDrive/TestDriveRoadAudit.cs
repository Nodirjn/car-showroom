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
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

/// <summary>
/// Road audit of the test-drive city. Menu: Aurelle > Checks > Test Drive Road Audit. Batch, with graphics and
/// without -quit:
///   AAC_OUT=DIR [AAC_QUALITY=5] Unity -batchmode -projectPath PROJECT -executeMethod TestDriveRoadAudit.Run
/// Opens SampleScene, enters Play Mode, waits for the city (<see cref="TestDriveCity.Streets"/>) and the extra traffic
/// (<see cref="TestDriveTrafficVariety.Added"/>) plus 2 s, then writes road_audit.txt:
/// - LANE: every straight run of every traffic route walked with <see cref="TestDriveLaneGuard.SegmentClear"/>'s probe;
///   one line per run that touches a solid or leaves the road, with the blocked length and the first blocker.
/// - STREET: each carriageway (13 m wide, 0.3-1.9 m up) against the solids.
/// - GROUND: a 1 m grid over each carriageway (6.3 m either side of the centre line): the first thing under 3 m that
///   is not road and stands more than 5 mm above the road top (or no road at all). Per street: points, maximum, where.
/// - ZFIGHT: road, parking, service lane, ground and sidewalk renderers whose plan boxes overlap by more than 1 m2 and
///   whose tops are less than 3 mm apart.
/// - HOLE: the four sidewalk corners of each junction of streets (11.8 m from both centre lines; corners between two
///   closed sides are outside the city and skipped) and the closed sides of T and L junctions must be sidewalk, plaza
///   or a building.
/// - LIGHT (information): under Forward+, the enabled spot lights wider than 120 degrees.
/// - TREES (information): the street trees' triangles as drawn now, against what the previous four models (three oaks
///   and the aspen, picked by the same position hash) would have drawn; and the shrub foliage against the spheres.
/// - RIDE: the surface under Ocean Drive's eastbound lane from x -200 to 150, as a rigid car at 40 km/h would follow
///   it: fails when its vertical speed exceeds 0.05 m/s.
/// - CUBE: a 2 m block put on the lane 30 m ahead of a moving traffic car must stop it 1.5-3 m short.
/// - WATCH: 180 s of traffic (AAC_WATCH seconds, at 3x speed): no car may stand inside a solid.
///   AAC_DYNAMIC=0 skips CUBE and WATCH.
/// Exit code 1 when any LANE, STREET, GROUND, ZFIGHT, HOLE, RIDE, CUBE or WATCH line was written.
/// </summary>
public static class TestDriveRoadAudit
{
    private const string MenuPath = "Aurelle/Checks/Test Drive Road Audit";
    private const string ScenePath = "Assets/Scenes/SampleScene.unity";
    private const string LogPrefix = "[Test Drive Road Audit] ";
    private const string ReportFile = "road_audit.txt";
    private const string KeyActive = "TestDriveRoadAudit.Active";
    private const string KeyBatch = "TestDriveRoadAudit.Batch";
    private const string KeyStart = "TestDriveRoadAudit.Start";
    private const string KeyPhase = "TestDriveRoadAudit.Phase";
    private const string KeyOutput = "TestDriveRoadAudit.Output";
    private const string KeyExitCode = "TestDriveRoadAudit.ExitCode";
    private const string KeyPlayAsked = "TestDriveRoadAudit.PlayAsked";
    private const string KeyLeaveStart = "TestDriveRoadAudit.LeaveStart";
    private const string KeyQualityOriginal = "TestDriveRoadAudit.QualityOriginal";
    private const int PhaseEntering = 1, PhaseRunning = 2, PhaseLeaving = 3;
    private const float GlobalTimeout = 600f, EnterPlayTimeout = 120f, LeaveTimeout = 60f;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private static Audit runner;
    private static float lastPlayAsk = -100f;
    private static bool leaveAsked;

    [MenuItem(MenuPath, false, 522)]
    private static void RunFromMenu()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        {
            Debug.LogWarning(LogPrefix + "Leave Play Mode first; the audit starts from the editor.");
            return;
        }
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        Begin(false);
    }

    /// <summary>Batch entry point: -executeMethod TestDriveRoadAudit.Run (with graphics, without -quit).</summary>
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
            string output = Env("AAC_OUT") ?? Path.Combine(Path.GetDirectoryName(Application.dataPath), "AAC_Out", "road_audit");
            output = Path.GetFullPath(output);
            Directory.CreateDirectory(output);
            SessionState.SetString(KeyOutput, output);
            SessionState.SetBool(KeyBatch, exitWhenDone);
            SessionState.SetFloat(KeyStart, (float)EditorApplication.timeSinceStartup);
            int original = QualitySettings.GetQualityLevel();
            int quality = original;
            string qualityText = Env("AAC_QUALITY");
            if (qualityText != null && !int.TryParse(qualityText, NumberStyles.Integer, Inv, out quality))
                throw new ArgumentException("AAC_QUALITY is not a whole number: '" + qualityText + "'");
            if (quality < 0 || quality >= QualitySettings.names.Length)
                throw new ArgumentException("AAC_QUALITY " + quality + " is outside 0.." + (QualitySettings.names.Length - 1));
            File.WriteAllText(ReportPath, "# Test drive road audit, " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv) + ", Unity " +
                                          Application.unityVersion + ", " + ScenePath + ", quality " + quality + " (" + QualitySettings.names[quality] + ")\n");
            Scene active = SceneManager.GetActiveScene();
            if (active.path != ScenePath || active.isDirty) EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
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
            TryWrite("FAIL the audit could not start: " + Clean(exception.Message));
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

    private static string Output => SessionState.GetString(KeyOutput, Path.Combine(Path.GetDirectoryName(Application.dataPath), "AAC_Out", "road_audit"));
    private static string ReportPath => Path.Combine(Output, ReportFile);
    private static float Elapsed => (float)(EditorApplication.timeSinceStartup - SessionState.GetFloat(KeyStart, 0f));

    private static void RestoreQuality()
    {
        int original = SessionState.GetInt(KeyQualityOriginal, -1);
        if (original < 0) return;
        if (original < QualitySettings.names.Length && QualitySettings.GetQualityLevel() != original)
            QualitySettings.SetQualityLevel(original, true);
        SessionState.EraseInt(KeyQualityOriginal);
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
            runner = new Audit();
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
            TryWrite("FAIL Play Mode ended, or a script reload dropped the run, before the audit finished");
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
        Debug.Log(LogPrefix + "Finished with exit code " + code + "; report " + ReportPath);
        if (batch) EditorApplication.Exit(code);
    }

    private static void Finish(bool passed)
    {
        if (SessionState.GetInt(KeyPhase, 0) == PhaseLeaving) return;
        runner = null;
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
        File.AppendAllText(ReportPath, text + "\n");
        Debug.Log(LogPrefix + text);
    }

    private static void TryWrite(string text)
    {
        try { WriteLine(text); }
        catch (Exception exception) { Debug.LogException(exception); }
    }

    private static string Clean(string text) => text == null ? string.Empty : text.Replace('\r', ' ').Replace('\n', ' ');
    private static string F(float value) => value.ToString("0.0##", Inv);
    private static string F1(float value) => value.ToString("0.0", Inv);
    private static string P(Vector3 v) => "(" + F1(v.x) + "," + F1(v.z) + ")";

    // ------------------------------------------------------------------ the audit

    private sealed class Audit
    {
        private IEnumerator steps;
        private int lastFrame = -1;
        private int failures;
        private readonly Dictionary<string, int> counts = new Dictionary<string, int>();

        public bool Done { get; private set; }
        public bool Passed => failures == 0;

        public Audit()
        {
            steps = Run();
        }

        private readonly Stack<IEnumerator> nested = new Stack<IEnumerator>();

        public void Advance()
        {
            if (Done || Time.frameCount == lastFrame) return;
            lastFrame = Time.frameCount;
            if (nested.Count == 0) nested.Push(steps);
            while (nested.Count > 0)
            {
                IEnumerator top = nested.Peek();
                if (!top.MoveNext()) { nested.Pop(); continue; }
                if (top.Current is IEnumerator inner) { nested.Push(inner); continue; }
                return;
            }
            Done = true;
        }

        private void Report(string kind, string text)
        {
            counts[kind] = counts.TryGetValue(kind, out int n) ? n + 1 : 1;
            if (kind != "LIGHT") failures++;
            WriteLine(kind + " " + text);
        }

        private IEnumerator Run()
        {
            float end = Time.realtimeSinceStartup + 120f;
            while ((TestDriveCity.Streets.Count == 0 || TestDriveTrafficVariety.Added == 0) && Time.realtimeSinceStartup < end) yield return null;
            if (TestDriveCity.Streets.Count == 0)
            {
                failures++;
                WriteLine("FAIL no city streets within 120 s");
                yield break;
            }
            if (TestDriveTrafficVariety.Added == 0) WriteLine("NOTE no extra traffic within 120 s; auditing the scene's routes only");
            float settle = Time.realtimeSinceStartup + 2f;
            while (Time.realtimeSinceStartup < settle) yield return null;
            Physics.SyncTransforms();
            if (!TestDriveLaneGuard.Collected)
            {
                TestDriveLaneGuard.CollectSolids();
                WriteLine("NOTE the lane guard had not collected the solids; collected them for the audit");
            }
            WriteLine("# quality " + QualitySettings.GetQualityLevel() + " (" + QualitySettings.names[QualitySettings.GetQualityLevel()] + "), " +
                      TestDriveCity.Streets.Count + " streets, " + TestDriveCity.Junctions.Count + " junctions, " +
                      TestDriveLaneGuard.SolidCount + " solids, " + TestDriveTrafficVariety.Added + " extra traffic vehicles");
            foreach (TestDriveCity.Street s in TestDriveCity.Streets) WriteLine("# street " + Name(s));

            Lanes();
            yield return null;
            Streets();
            yield return null;
            Ground();
            yield return null;
            ZFight();
            yield return null;
            Holes();
            yield return null;
            Lights();
            Trees();
            Ride();
            if (Environment.GetEnvironmentVariable("AAC_DYNAMIC") != "0")
            {
                yield return Cube();
                yield return Watch();
            }
            var summary = new StringBuilder("SUMMARY");
            foreach (string kind in new[] { "LANE", "STREET", "GROUND", "ZFIGHT", "HOLE", "RIDE", "CUBE", "WATCH", "LIGHT" })
                summary.Append(' ').Append(kind).Append('=').Append(counts.TryGetValue(kind, out int n) ? n : 0);
            WriteLine(summary.ToString());
        }

        private static string Name(TestDriveCity.Street s) =>
            (s.eastWest ? "EW z=" : "NS x=") + F1(s.centre) + (s.eastWest ? " x " : " z ") + F1(s.from) + ".." + F1(s.to);

        // ------------------------------------------------------------------ LANE

        private void Lanes()
        {
            var routes = new List<Transform[]>();
            // The agent's Route is internal to the runtime assembly; read its field.
            FieldInfo routeField = typeof(ExteriorTrafficCarAgent).GetField("route", BindingFlags.Instance | BindingFlags.NonPublic);
            if (routeField == null)
            {
                failures++;
                WriteLine("FAIL ExteriorTrafficCarAgent.route not found");
                return;
            }
            foreach (ExteriorTrafficCarAgent agent in Object.FindObjectsByType<ExteriorTrafficCarAgent>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                var route = routeField.GetValue(agent) as Transform[];
                if (route == null || route.Length < 2 || routes.Exists(r => SameRoute(r, route))) continue;
                routes.Add(route);
            }
            int runs = 0;
            foreach (Transform[] route in routes)
            {
                string name = RouteName(route);
                var points = new List<Vector3>();
                foreach (Transform t in route) if (t != null) points.Add(new Vector3(t.position.x, 0f, t.position.z));
                if (points.Count < 2) continue;
                // Straight runs: consecutive segments in the same direction, from corner to corner.
                int count = points.Count;
                int start = 0;
                for (int i = 0; i < count; i++)
                {
                    Vector3 d0 = (points[(i + 1) % count] - points[i]).normalized;
                    Vector3 dPrev = (points[i] - points[(i - 1 + count) % count]).normalized;
                    if (Vector3.Dot(d0, dPrev) < 0.995f) { start = i; break; }
                }
                int runIndex = 0;
                int k = start;
                for (int guard = 0; guard < count; runIndex++)
                {
                    int first = k;
                    Vector3 dir = (points[(k + 1) % count] - points[k]).normalized;
                    int last = (k + 1) % count;
                    guard++;
                    while (guard < count)
                    {
                        Vector3 next = (points[(last + 1) % count] - points[last]).normalized;
                        if (Vector3.Dot(next, dir) < 0.995f) break;
                        last = (last + 1) % count;
                        guard++;
                    }
                    runs++;
                    CheckRun(name, runIndex, points[first], points[last]);
                    k = last;
                }
            }
            WriteLine("# LANE: " + routes.Count + " routes, " + runs + " straight runs walked");
        }

        private void CheckRun(string route, int index, Vector3 a, Vector3 b)
        {
            Vector3 d = b - a;
            float length = d.magnitude;
            if (length < 0.01f) return;
            Quaternion rotation = Quaternion.LookRotation(d / length, Vector3.up);
            int steps = Mathf.Max(1, Mathf.CeilToInt(length));
            float blocked = 0f;
            Collider first = null;
            Vector3 firstAt = a;
            for (int i = 0; i <= steps; i++)
            {
                Vector3 p = a + d * (i / (float)steps);
                if (TestDriveLaneGuard.PointClear(p, rotation, out Collider hit)) continue;
                blocked += length / steps;
                if (first == null && hit != null) { first = hit; firstAt = p; }
                else if (first == null) firstAt = p;
            }
            if (blocked <= 0f) return;
            Report("LANE", route + " seg " + index + " " + P(a) + "->" + P(b) + " blocked " + F1(blocked) + " m by " +
                           (first != null ? TestDriveLaneGuard.Describe(first) : "no road under the lane") + " first at " + P(firstAt));
        }

        // The scene's agents each deserialize their own copy of a shared waypoint list.
        private static bool SameRoute(Transform[] a, Transform[] b)
        {
            if (a == b) return true;
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        private static string RouteName(Transform[] route)
        {
            foreach (Transform t in route)
                if (t != null) return t.parent != null ? t.parent.name : t.name;
            return "route";
        }

        // ------------------------------------------------------------------ STREET

        private void Streets()
        {
            var hits = new Collider[256];
            foreach (TestDriveCity.Street s in TestDriveCity.Streets)
            {
                float mid = (s.from + s.to) * 0.5f, half = (s.to - s.from) * 0.5f;
                Vector3 centre = s.eastWest ? new Vector3(mid, 1.1f, s.centre) : new Vector3(s.centre, 1.1f, mid);
                Vector3 extents = s.eastWest ? new Vector3(half, 0.8f, 6.3f) : new Vector3(6.3f, 0.8f, half);
                int n = Physics.OverlapBoxNonAlloc(centre, extents, hits, Quaternion.identity, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                for (int i = 0; i < n; i++)
                    if (TestDriveLaneGuard.Contains(hits[i]))
                        Report("STREET", Name(s) + " carriageway overlaps " + TestDriveLaneGuard.Describe(hits[i]) + " at " + P(hits[i].bounds.center));
            }
        }

        // ------------------------------------------------------------------ GROUND

        private void Ground()
        {
            var hits = new RaycastHit[32];
            int points = 0;
            foreach (TestDriveCity.Street s in TestDriveCity.Streets)
            {
                int bad = 0;
                float worst = 0f;
                Vector3 worstAt = Vector3.zero;
                string worstName = "";
                for (float along = s.from + 0.5f; along < s.to; along += 1f)
                    for (float lateral = -6f; lateral <= 6.01f; lateral += 1f)
                    {
                        Vector3 p = s.eastWest ? new Vector3(along, 3f, s.centre + lateral) : new Vector3(s.centre + lateral, 3f, along);
                        points++;
                        int n = Physics.RaycastNonAlloc(p, Vector3.down, hits, 6f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                        float topY = float.NegativeInfinity, roadY = float.NegativeInfinity;
                        Collider top = null;
                        for (int i = 0; i < n; i++)
                        {
                            Collider c = hits[i].collider;
                            if (TestDriveLaneGuard.IsMover(c)) continue;
                            float y = hits[i].point.y;
                            if (TestDriveLaneGuard.IsRoad(c)) roadY = Mathf.Max(roadY, y);
                            if (y > topY) { topY = y; top = c; }
                        }
                        float excess;
                        if (top == null) { excess = 9f; }
                        else if (TestDriveLaneGuard.IsRoad(top)) continue;
                        else if (float.IsNegativeInfinity(roadY)) excess = topY - 0.027f;   // nothing of the road here
                        else excess = topY - roadY;
                        if (top != null && !float.IsNegativeInfinity(roadY) && excess <= 0.005f) continue;
                        bad++;
                        if (excess > worst || worstName.Length == 0)
                        {
                            worst = excess;
                            worstAt = p;
                            worstName = top != null ? TestDriveLaneGuard.Describe(top) + (float.IsNegativeInfinity(roadY) ? " (no road under it)" : "") : "nothing (hole)";
                        }
                    }
                if (bad > 0)
                    Report("GROUND", Name(s) + ": " + bad + " points above the road, max +" + F(worst) + " m at " + P(worstAt) + " " + worstName);
            }
            WriteLine("# GROUND: " + points + " points sampled");
        }

        // ------------------------------------------------------------------ ZFIGHT

        private static readonly string[] SurfaceNames = { "Asphalt", "Road", "Parking", "Service Lane", "Ground", "Sidewalk" };
        private static readonly string[] NotSurfaces = { "Plinth", "Post", "Sign", "Arrow", "Line", "Stall", "LED", "Lantern", "plant", "Joint", "Floor" };

        private void ZFight()
        {
            var list = new List<Renderer>();
            int merged = 0;
            foreach (Renderer r in Object.FindObjectsByType<Renderer>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (!r.enabled || !(r is MeshRenderer)) continue;
                string n = r.name;
                // AurelleQuestBudget's merged meshes (Low quality) join every piece of one material in a 40 m cell, so their
                // boxes say nothing about where the surfaces lie; their pieces are the scene's own, compared unmerged at Ultra.
                if (n.StartsWith("Quest Merged", StringComparison.Ordinal)) { merged++; continue; }
                bool surface = false;
                foreach (string s in SurfaceNames) if (n.IndexOf(s, StringComparison.Ordinal) >= 0) { surface = true; break; }
                if (!surface) continue;
                foreach (string s in NotSurfaces) if (n.IndexOf(s, StringComparison.Ordinal) >= 0) { surface = false; break; }
                if (surface) list.Add(r);
            }
            int pairs = 0;
            for (int i = 0; i < list.Count; i++)
            {
                Bounds a = list[i].bounds;
                for (int j = i + 1; j < list.Count; j++)
                {
                    Bounds b = list[j].bounds;
                    if (Mathf.Abs(a.max.y - b.max.y) >= 0.003f) continue;
                    float w = Mathf.Min(a.max.x, b.max.x) - Mathf.Max(a.min.x, b.min.x);
                    float h = Mathf.Min(a.max.z, b.max.z) - Mathf.Max(a.min.z, b.min.z);
                    if (w <= 0f || h <= 0f || w * h <= 1f) continue;
                    pairs++;
                    Vector3 c = new Vector3((Mathf.Max(a.min.x, b.min.x) + Mathf.Min(a.max.x, b.max.x)) * 0.5f, 0f,
                                            (Mathf.Max(a.min.z, b.min.z) + Mathf.Min(a.max.z, b.max.z)) * 0.5f);
                    Report("ZFIGHT", Path(list[i].transform) + " and " + Path(list[j].transform) + ": " + F1(w * h) + " m2 at " + P(c) +
                                     ", tops " + F(a.max.y) + " / " + F(b.max.y));
                }
            }
            WriteLine("# ZFIGHT: " + list.Count + " surface renderers compared" +
                      (merged > 0 ? ", " + merged + " Quest-merged renderers skipped (their pieces are compared at Ultra)" : ""));
        }

        private static string Path(Transform t) => t.parent != null ? t.parent.name + "/" + t.name : t.name;

        // ------------------------------------------------------------------ HOLE

        private void Holes()
        {
            int junctions = 0, probes = 0;
            foreach (Vector2 j in TestDriveCity.Junctions)
            {
                // Open sides: a street leaves the junction that way (east, north, west, south).
                bool e = Leaves(j, true, +1), w = Leaves(j, true, -1), n = Leaves(j, false, +1), s = Leaves(j, false, -1);
                if (!(e || w) || !(n || s)) continue;   // a driveway or a crossing on one street, not a junction of streets
                junctions++;
                foreach (int sx in new[] { -1, 1 })
                    foreach (int sz in new[] { -1, 1 })
                    {
                        bool sideX = sx > 0 ? e : w, sideZ = sz > 0 ? n : s;
                        if (!sideX && !sideZ) continue;   // the outside corner of an L
                        probes++;
                        Probe(j, new Vector3(j.x + sx * 11.8f, 0f, j.y + sz * 11.8f), "corner");
                    }
                if (!e) { probes++; Probe(j, new Vector3(j.x + 11.8f, 0f, j.y), "closed east side"); }
                if (!w) { probes++; Probe(j, new Vector3(j.x - 11.8f, 0f, j.y), "closed west side"); }
                if (!n) { probes++; Probe(j, new Vector3(j.x, 0f, j.y + 11.8f), "closed north side"); }
                if (!s) { probes++; Probe(j, new Vector3(j.x, 0f, j.y - 11.8f), "closed south side"); }
            }
            WriteLine("# HOLE: " + junctions + " junctions, " + probes + " points probed");
        }

        private static bool Leaves(Vector2 j, bool eastWest, int sign)
        {
            foreach (TestDriveCity.Street s in TestDriveCity.Streets)
            {
                if (s.eastWest != eastWest) continue;
                float lateral = eastWest ? j.y - s.centre : j.x - s.centre;
                if (Mathf.Abs(lateral) > 1f) continue;
                float along = eastWest ? j.x : j.y;
                float reach = along + sign * 10f;
                if (along >= s.from - 1f && along <= s.to + 1f && reach >= s.from && reach <= s.to) return true;
            }
            return false;
        }

        private void Probe(Vector2 junction, Vector3 p, string where)
        {
            Collider top = TestDriveLaneGuard.TopNonMover(new Vector3(p.x, 3f, p.z), 6f);
            if (top != null && (top.name.Contains("Sidewalk") || top.name.Contains("Plaza") || top.name.Contains("Paving") || IsBuilding(top.transform))) return;
            Report("HOLE", "junction " + P(new Vector3(junction.x, 0f, junction.y)) + " " + where + " " + P(p) + " is " + (top != null ? TestDriveLaneGuard.Describe(top) : "nothing"));
        }

        private static bool IsBuilding(Transform t)
        {
            for (; t != null; t = t.parent)
            {
                if (t.name.Contains("Facade") || t.name.Contains("Plinth") || t.Find("Facade Mass") != null) return true;
            }
            return false;
        }

        // ------------------------------------------------------------------ RIDE

        /// <summary>
        /// The road under a wheel driven along Ocean Drive's eastbound lane from x -200 to 150 at 40 km/h: the surface
        /// height every 0.25 m (the first thing under 2 m that is not a vehicle) and the vertical speed a rigid car
        /// following it would get. Fails above 0.05 m/s.
        /// </summary>
        private void Ride()
        {
            const float speed = 40f / 3.6f, step = 0.25f;
            float z = TestDriveCity.OceanZ - 1.9f, worst = 0f, worstX = 0f, lowest = float.PositiveInfinity, highest = float.NegativeInfinity;
            float previous = float.NaN;
            string worstName = "";
            for (float x = -200f; x <= 150f; x += step)
            {
                Collider top = TestDriveLaneGuard.TopNonMover(new Vector3(x, 2f, z), 4f);
                if (top == null) { previous = float.NaN; continue; }
                Physics.Raycast(new Vector3(x, 2f, z), Vector3.down, out RaycastHit hit, 4f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                float y = top == hit.collider ? hit.point.y : RoadY(x, z, top);
                lowest = Mathf.Min(lowest, y);
                highest = Mathf.Max(highest, y);
                if (!float.IsNaN(previous))
                {
                    float vy = Mathf.Abs(y - previous) / (step / speed);
                    if (vy > worst) { worst = vy; worstX = x; worstName = TestDriveLaneGuard.Describe(top); }
                }
                previous = y;
            }
            string text = "Ocean Drive eastbound lane x -200..150 at 40 km/h: surface " + F(lowest) + ".." + F(highest) + " m, max vertical speed " +
                          worst.ToString("0.000", Inv) + " m/s at x " + F1(worstX) + (worstName.Length > 0 ? " (" + worstName + ")" : "");
            if (worst > 0.05f) Report("RIDE", text);
            else WriteLine("# RIDE " + text);
        }

        private static float RoadY(float x, float z, Collider top)
        {
            var hits = Physics.RaycastAll(new Vector3(x, 2f, z), Vector3.down, 4f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            foreach (RaycastHit h in hits) if (h.collider == top) return h.point.y;
            return 0f;
        }

        // ------------------------------------------------------------------ CUBE

        private static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

        /// <summary>
        /// A 2 m block put on the lane 30 m ahead of a moving traffic car with a clear straight run: the car must stop with
        /// its front 1.5-3 m short of the block (the lane guard's look-ahead). Up to four cars are tried (one may stop at a
        /// signal or behind another car first).
        /// </summary>
        private IEnumerator Cube()
        {
            FieldInfo speedField = typeof(ExteriorTrafficCarAgent).GetField("speed", Private);
            FieldInfo laneField = typeof(ExteriorTrafficCarAgent).GetField("lane", Private);
            FieldInfo indexField = typeof(ExteriorTrafficCarAgent).GetField("targetIndex", Private);
            FieldInfo lengthField = typeof(ExteriorTrafficCarAgent).GetField("bodyLength", Private);
            if (speedField == null || laneField == null || indexField == null || lengthField == null)
            {
                Report("CUBE", "the traffic agent's fields were not found");
                yield break;
            }
            var tried = new HashSet<ExteriorTrafficCarAgent>();
            for (int attempt = 0; attempt < 4; attempt++)
            {
                ExteriorTrafficCarAgent car = null;
                Vector3 dir = Vector3.zero, onLane = Vector3.zero;
                float end = Time.realtimeSinceStartup + 20f;
                while (car == null && Time.realtimeSinceStartup < end)
                {
                    foreach (ExteriorTrafficCarAgent a in Object.FindObjectsByType<ExteriorTrafficCarAgent>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                    {
                        if (!a.enabled || tried.Contains(a) || (float)speedField.GetValue(a) < 4f) continue;
                        var lane = laneField.GetValue(a) as Vector3[];
                        int index = (int)indexField.GetValue(a);
                        if (lane == null || lane.Length < 2) continue;
                        if (!StraightAhead(a.transform.position, lane, index, 45f, out dir, out onLane)) continue;
                        if (OthersAhead(a, onLane, dir, 50f)) continue;
                        car = a;
                        break;
                    }
                    if (car == null) yield return null;
                }
                if (car == null)
                {
                    Report("CUBE", "no moving traffic car with 45 m of straight, empty lane ahead within 20 s");
                    yield break;
                }
                tried.Add(car);
                float halfLength = (float)lengthField.GetValue(car) * 0.5f;
                Vector3 blockAt = onLane + dir * 30f;
                GameObject block = GameObject.CreatePrimitive(PrimitiveType.Cube);
                block.name = "Lane Test Block";
                block.transform.SetPositionAndRotation(new Vector3(blockAt.x, 1f, blockAt.z), Quaternion.LookRotation(dir, Vector3.up));
                block.transform.localScale = new Vector3(2f, 2f, 2f);
                Physics.SyncTransforms();
                Collider blockCollider = block.GetComponent<Collider>();
                TestDriveLaneGuard.AddSolid(blockCollider);
                float still = 0f, limit = Time.time + 25f, startSpeed = (float)speedField.GetValue(car);
                while (Time.time < limit && still < 1.5f)
                {
                    yield return null;
                    still = (float)speedField.GetValue(car) < 0.05f ? still + Time.deltaTime : 0f;
                }
                Vector3 front = car.transform.position + dir * halfLength;
                float gap = Vector3.Dot(new Vector3(blockAt.x, 0f, blockAt.z) - new Vector3(front.x, 0f, front.z), dir) - 1f;
                TestDriveLaneGuard.RemoveSolid(blockCollider);
                Object.Destroy(block);
                string text = car.name + " at " + F1(startSpeed * 3.6f) + " km/h, block 30 m ahead at " + P(blockAt) + ": " +
                              (still >= 1.5f ? "stopped " + F(gap) + " m short" : "did not stop within 25 s, front " + F(gap) + " m short");
                if (still >= 1.5f && gap >= 1.5f && gap <= 3f)
                {
                    WriteLine("# CUBE PASS " + text);
                    yield break;
                }
                if (still >= 1.5f && gap > 3f)
                {
                    WriteLine("# CUBE retry (stopped early, probably a signal or a car): " + text);
                    continue;
                }
                Report("CUBE", text);
                yield break;
            }
            Report("CUBE", "four cars stopped early (signals or traffic); no measurement");
        }

        private static bool StraightAhead(Vector3 position, Vector3[] lane, int index, float need, out Vector3 dir, out Vector3 onLane)
        {
            int n = lane.Length;
            Vector3 from = lane[(index - 1 + n) % n], to = lane[index % n];
            dir = to - from;
            dir.y = 0f;
            onLane = Vector3.zero;
            if (dir.sqrMagnitude < 0.01f) return false;
            dir.Normalize();
            Vector3 p = new Vector3(position.x, 0f, position.z);
            onLane = from + dir * Vector3.Dot(p - from, dir);
            if ((p - onLane).sqrMagnitude > 0.8f * 0.8f) return false;   // not settled on the lane (turning)
            float straight = Vector3.Dot(to - onLane, dir);
            for (int k = 0; k < n && straight < need; k++)
            {
                Vector3 a = lane[(index + k) % n], b = lane[(index + k + 1) % n];
                Vector3 d = b - a;
                d.y = 0f;
                if (d.sqrMagnitude < 0.01f) continue;
                if (Vector3.Dot(d.normalized, dir) < 0.999f) break;
                straight += d.magnitude;
            }
            return straight >= need;
        }

        private static bool OthersAhead(ExteriorTrafficCarAgent self, Vector3 onLane, Vector3 dir, float range)
        {
            foreach (ExteriorTrafficCarAgent other in Object.FindObjectsByType<ExteriorTrafficCarAgent>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (other == self) continue;
                Vector3 d = other.transform.position - onLane;
                d.y = 0f;
                float ahead = Vector3.Dot(d, dir);
                if (ahead > -2f && ahead < range && Mathf.Abs(d.x * dir.z - d.z * dir.x) < 3f) return true;
            }
            return false;
        }

        // ------------------------------------------------------------------ WATCH

        /// <summary>
        /// The traffic left to run for 180 s of game time (at 3x speed): no car's body may stand inside a solid (a
        /// building) at any frame. One line per car and solid.
        /// </summary>
        private IEnumerator Watch()
        {
            float seconds = 180f;
            string text = Environment.GetEnvironmentVariable("AAC_WATCH");
            if (text != null && float.TryParse(text, NumberStyles.Float, Inv, out float s)) seconds = s;
            if (seconds <= 0f) yield break;
            float scale = Time.timeScale;
            Time.timeScale = 3f;
            var seen = new HashSet<string>();
            var buffer = new Collider[16];
            int frames = 0, carsChecked = 0;
            float end = Time.time + seconds;
            while (Time.time < end)
            {
                yield return null;
                frames++;
                foreach (ExteriorTrafficCarAgent a in Object.FindObjectsByType<ExteriorTrafficCarAgent>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                {
                    carsChecked++;
                    Transform t = a.transform;
                    int n = Physics.OverlapBoxNonAlloc(t.position + Vector3.up * 1.1f, new Vector3(0.7f, 0.4f, 1.6f), buffer, t.rotation,
                        Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                    for (int i = 0; i < n; i++)
                    {
                        if (!TestDriveLaneGuard.Contains(buffer[i])) continue;
                        string key = a.GetInstanceID() + "/" + buffer[i].GetInstanceID();
                        if (seen.Add(key)) Report("WATCH", a.name + " inside " + TestDriveLaneGuard.Describe(buffer[i]) + " at " + P(t.position) + ", t " + F1(Time.time));
                    }
                }
            }
            Time.timeScale = scale;
            WriteLine("# WATCH: " + F1(seconds) + " s of traffic at 3x, " + frames + " frames, " + carsChecked + " car checks");
        }

        // ------------------------------------------------------------------ TREES

        // TestDriveTrees' models before the aspen was dropped; the pick is the same position hash.
        private static readonly string[] PreviousTreeModels =
            { "TestDrive/Trees/oak_a", "TestDrive/Trees/oak_b", "TestDrive/Trees/oak_c", "TestDrive/Trees/aspen_g" };

        private void Trees()
        {
            var previous = new List<long>();
            foreach (string path in PreviousTreeModels)
            {
                GameObject model = Resources.Load<GameObject>(path);
                long n = 0;
                if (model != null)
                    foreach (MeshFilter f in model.GetComponentsInChildren<MeshFilter>(true)) n += Triangles(f.sharedMesh);
                if (n > 0) previous.Add(n);
            }
            int trees = 0;
            long now = 0, before = 0;
            foreach (Transform t in Object.FindObjectsByType<Transform>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (t.name != "Street Tree") continue;
                Transform generated = t.Find("Generated Tree");
                if (generated == null) continue;
                trees++;
                foreach (MeshRenderer r in generated.GetComponentsInChildren<MeshRenderer>(true))
                {
                    MeshFilter f = r.GetComponent<MeshFilter>();
                    if (r.enabled && f != null) now += Triangles(r, f);
                }
                Vector3 p = t.position;
                int hash = Mathf.Abs(Mathf.RoundToInt(p.x * 7.13f) * 73856093 ^ Mathf.RoundToInt(p.z * 3.71f) * 19349663);
                if (previous.Count > 0) before += previous[new System.Random(hash).Next(previous.Count)];
            }
            long shrubs = 0, spheres = 0;
            int shrubCount = 0;
            foreach (MeshRenderer r in Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                MeshFilter f = r.GetComponent<MeshFilter>();
                if (f == null) continue;
                if (r.name == "Shrub Foliage" && r.enabled) shrubs += Triangles(r, f);
                else if (r.name == "Trimmed Evergreen Shrub") { spheres += Triangles(r, f); shrubCount++; }
            }
            WriteLine("# TREES: " + trees + " street trees, " + now + " triangles now (" + (trees > 0 ? now / trees : 0) + " a tree), " + before +
                      " with the previous four models (" + (trees > 0 ? before / trees : 0) + " a tree): " + (now <= before ? "not higher" : "HIGHER") +
                      "; shrubs: " + shrubCount + " spheres of " + spheres + " triangles, " + shrubs + " foliage triangles now");
        }

        /// <summary>A renderer's own triangles, also when it is part of a static batch (whose combined mesh holds every
        /// batched renderer, one submesh per renderer and material from subMeshStartIndex).</summary>
        private static long Triangles(MeshRenderer r, MeshFilter f)
        {
            Mesh mesh = f.sharedMesh;
            if (mesh == null) return 0;
            if (!r.isPartOfStaticBatch) return Triangles(mesh);
            long n = 0;
            int first = r.subMeshStartIndex, count = Mathf.Max(1, r.sharedMaterials.Length);
            for (int i = first; i < first + count && i < mesh.subMeshCount; i++) n += mesh.GetIndexCount(i);
            return n / 3;
        }

        private static long Triangles(Mesh mesh)
        {
            if (mesh == null) return 0;
            long n = 0;
            for (int i = 0; i < mesh.subMeshCount; i++) n += mesh.GetIndexCount(i);
            return n / 3;
        }

        // ------------------------------------------------------------------ LIGHT

        private void Lights()
        {
            string mode = RenderingMode();
            WriteLine("# LIGHT: renderer " + mode);
            if (mode.IndexOf("Plus", StringComparison.OrdinalIgnoreCase) < 0) return;
            foreach (Light l in Object.FindObjectsByType<Light>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                if (l.enabled && l.type == LightType.Spot && l.spotAngle > 120f)
                    Report("LIGHT", Path(l.transform) + " spot " + F1(l.spotAngle) + " deg at " + P(l.transform.position));
        }

        private static string RenderingMode()
        {
            var asset = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            if (asset == null) return "not URP";
            try
            {
                FieldInfo list = typeof(UniversalRenderPipelineAsset).GetField("m_RendererDataList", BindingFlags.Instance | BindingFlags.NonPublic);
                FieldInfo index = typeof(UniversalRenderPipelineAsset).GetField("m_DefaultRendererIndex", BindingFlags.Instance | BindingFlags.NonPublic);
                var data = list?.GetValue(asset) as ScriptableRendererData[];
                int i = index != null ? (int)index.GetValue(asset) : 0;
                if (data != null && i >= 0 && i < data.Length && data[i] is UniversalRendererData universal)
                    return asset.name + " / " + universal.name + " " + universal.renderingMode;
            }
            catch (Exception exception) { Debug.LogException(exception); }
            return asset.name + " / unknown";
        }
    }
}
