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
/// - ZFIGHT: road, parking, service lane, ground and sidewalk renderers (transparent overlays such as the road detail
///   decals, render queue above 2500, are skipped) whose plan boxes overlap by more than 1 m2 and
///   whose tops are less than 3 mm apart.
/// - COPLANAR: every street-level surface of the street (under 'Exterior Environment' and 'City Expansion', not cars or
///   people, reaching below 0.6 m): Unity's cube under its transform, static-batched or not, as an oriented box (any
///   name: sidewalk, plaza, apron, ramp, parking, road, cycle lane, marking, lawn, path...), flat meshes by their
///   bounds and the flat islands of the other readable meshes. Two that overlap in plan by more than 0.01 m2 (exact
///   for turned boxes) with tops less than 3 mm apart fight for the same pixels: one line each, unless they are one
///   material drawn the same in both (world-mapped World Box Lit, or untextured), which is counted only. Each surface
///   of 1 m2 or more is also sampled (up to 8 x 8 points) against the mesh grounds (relief, sand) through their mesh
///   colliders. At Low quality the renderers AurelleQuestBudget merged are read in place of its merged meshes.
/// - ORPHAN: a flat piece (box or mesh island up to 12 cm thick, 0.2-60 m2, 0.6 m long or more) lying on the ground
///   (top at most 15 cm over the ground surfaces under it; loungers, benches and the like are not ground) that is not
///   ground: a prop material (wood, metal, glass, champagne...) on anything but a drain or manhole, or a name that is
///   no ground surface or marking; and a drain or manhole floating more than 2 cm over the ground.
///   AAC_DUMP=1 writes every flat, the same-material pairs and the pieces checked to ground_surfaces.txt.
/// - SHOTS: AAC_SHOTS='name=x,y,z>x,y,z[@fov];...' renders a copy of the main camera at 1920 x 1080 from each position
///   towards each target into shots/name.png (after the static checks, before CUBE and WATCH).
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
/// Exit code 1 when any LANE, STREET, GROUND, ZFIGHT, COPLANAR, ORPHAN, HOLE, RIDE, CUBE or WATCH line was written.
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
            if (Environment.GetEnvironmentVariable("AAC_DUMP") == "1") dump = new StringBuilder();
            CollectFlats();
            Coplanar();
            yield return null;
            Orphans();
            WriteDump();
            yield return null;
            Holes();
            yield return null;
            Lights();
            Trees();
            Ride();
            yield return Shots();
            if (Environment.GetEnvironmentVariable("AAC_DYNAMIC") != "0")
            {
                yield return Cube();
                yield return Watch();
            }
            var summary = new StringBuilder("SUMMARY");
            foreach (string kind in new[] { "LANE", "STREET", "GROUND", "ZFIGHT", "COPLANAR", "ORPHAN", "HOLE", "RIDE", "CUBE", "WATCH", "LIGHT" })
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
            int merged = 0, overlays = 0;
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
                // Transparent overlays (road detail decals: blended, drawn after the opaque surfaces with a depth offset)
                // are not surfaces that can fight; they are counted apart.
                if (surface && Overlay(r)) { overlays++; continue; }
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
                      (merged > 0 ? ", " + merged + " Quest-merged renderers skipped (their pieces are compared at Ultra)" : "") +
                      (overlays > 0 ? ", " + overlays + " transparent overlays (render queue above 2500) skipped" : ""));
        }

        private static bool Overlay(Renderer r)
        {
            Material[] materials = r.sharedMaterials;
            if (materials.Length == 0) return false;
            foreach (Material m in materials)
                if (m == null || m.renderQueue <= 2500) return false;
            return true;
        }

        private static string Path(Transform t) => t.parent != null ? t.parent.name + "/" + t.name : t.name;

        // ------------------------------------------------------------------ COPLANAR and ORPHAN

        private const float CoplanarTolerance = 0.003f, MinOverlap = 0.01f, FlatCell = 20f;
        private const int MaxLines = 150;

        /// <summary>A flat piece at street level: an oriented box (from its transform: Unity's cube, static-batched or
        /// not) or a flat axis-aligned mesh (its bounds), or an island of a merged mesh (its bounds).</summary>
        private sealed class Flat
        {
            public Renderer renderer;
            public Material material;
            public string name, materialName;
            public Vector2 c, u, v;     // plan centre and unit axes
            public float hu, hv;        // half sizes along u and v
            public float top, bottom;
            public bool horizontal, axisAligned, island;
            public Vector2 min, max;    // plan bounds
            public float Area => 4f * hu * hv;
            public float Thickness => top - bottom;
        }

        private readonly List<Flat> flats = new List<Flat>();
        private readonly Dictionary<long, List<int>> flatGrid = new Dictionary<long, List<int>>();
        private readonly List<MeshRenderer> meshPieces = new List<MeshRenderer>();
        private StringBuilder dump;
        private int coplanarSame, flatsBatched, overlaysSkipped, mergedSkipped, questSources, islandsSeen;

        private static long CellKey(int x, int z) => ((long)x << 32) ^ (uint)z;

        /// <summary>
        /// Every renderer of the street (under 'Exterior Environment' or 'City Expansion') that reaches below 0.6 m and
        /// is not a vehicle or a person: boxes and flat meshes into <see cref="flats"/> (thicker than 0.35 m: not a
        /// surface, left out); other readable meshes into <see cref="meshPieces"/>, and their islands up to 12 cm thick
        /// into the flats as well. At Low quality the sources AurelleQuestBudget merged (disabled, drawn by its 'Quest
        /// Merged' meshes) are read in their place.
        /// </summary>
        private void CollectFlats()
        {
            flats.Clear();
            flatGrid.Clear();
            meshPieces.Clear();
            var merged = new HashSet<Renderer>();
            FieldInfo sourcesField = typeof(AurelleQuestBudget).GetField("mergedSources", BindingFlags.Static | BindingFlags.NonPublic);
            if (sourcesField?.GetValue(null) is HashSet<Renderer> sources) merged.UnionWith(sources);
            foreach (MeshRenderer r in Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                bool questSource = !r.enabled && merged.Contains(r);
                if (!r.enabled && !questSource) continue;
                if (!InStreet(r.transform) || IsMoverPart(r.transform)) continue;
                if (r.name.StartsWith("Quest Merged", StringComparison.Ordinal)) { mergedSkipped++; continue; }
                Bounds b = r.bounds;
                if (b.min.y > 0.6f || b.size.x * b.size.z < 1e-4f) continue;
                if (Overlay(r)) { overlaysSkipped++; continue; }
                if (questSource) questSources++;
                Flat f = BoxFlat(r);
                if (f != null)
                {
                    if (f.Thickness <= 0.35f) { if (r.isPartOfStaticBatch) flatsBatched++; Add(f); }
                    continue;
                }
                if (b.size.y <= 0.004f) { Add(PlaneFlat(r, b)); continue; }
                MeshFilter mf = r.GetComponent<MeshFilter>();
                if (!r.isPartOfStaticBatch && mf != null && mf.sharedMesh != null && mf.sharedMesh.isReadable && mf.sharedMesh.vertexCount <= 300000)
                    meshPieces.Add(r);
            }
            // The flat parts of the other meshes (merged dressing, props) as flats of their own.
            foreach (MeshRenderer r in meshPieces)
                foreach (Flat f in Islands(r))
                {
                    islandsSeen++;
                    if (f.Thickness <= 0.12f) Add(f);
                }
        }

        private void Add(Flat f)
        {
            int index = flats.Count;
            flats.Add(f);
            int x0 = Mathf.FloorToInt(f.min.x / FlatCell), x1 = Mathf.FloorToInt(f.max.x / FlatCell);
            int z0 = Mathf.FloorToInt(f.min.y / FlatCell), z1 = Mathf.FloorToInt(f.max.y / FlatCell);
            for (int x = x0; x <= x1; x++)
                for (int z = z0; z <= z1; z++)
                {
                    long key = CellKey(x, z);
                    if (!flatGrid.TryGetValue(key, out List<int> list)) flatGrid[key] = list = new List<int>();
                    list.Add(index);
                }
        }

        private static bool InStreet(Transform t)
        {
            Transform top = t;
            while (top.parent != null) top = top.parent;
            return top.name == "Exterior Environment" || top.name == "City Expansion";
        }

        private static bool IsMoverPart(Transform t)
        {
            for (Transform p = t; p != null; p = p.parent)
                if (p.name.Contains("Parked") || p.name.Contains("Vehicle") || p.GetComponent<Rigidbody>() != null || p.GetComponent<Animator>() != null ||
                    p.GetComponent<ExteriorTrafficCarAgent>() != null || p.GetComponent<ExteriorPedestrianAgent>() != null ||
                    p.GetComponent<ExteriorCyclistAgent>() != null || p.GetComponent<TestDriveVehicle>() != null) return true;
            return false;
        }

        /// <summary>Unity's cube under the renderer's transform (also static-batched: its range of the combined mesh is
        /// 24 vertices and 36 indices) whose world bounds are the transformed unit cube's (within 1 cm).</summary>
        private static Flat BoxFlat(MeshRenderer r)
        {
            MeshFilter mf = r.GetComponent<MeshFilter>();
            Mesh mesh = mf != null ? mf.sharedMesh : null;
            if (mesh == null) return null;
            if (r.isPartOfStaticBatch)
            {
                if (r.sharedMaterials.Length != 1) return null;
                try
                {
                    int first = r.subMeshStartIndex;
                    if (first < 0 || first >= mesh.subMeshCount) return null;
                    SubMeshDescriptor range = mesh.GetSubMesh(first);
                    if (range.vertexCount != 24 || range.indexCount != 36) return null;
                }
                catch (Exception) { return null; }
            }
            else if (mesh.vertexCount != 24 || (mesh.bounds.center).sqrMagnitude > 1e-6f || (mesh.bounds.size - Vector3.one).sqrMagnitude > 1e-6f) return null;
            Matrix4x4 m = r.transform.localToWorldMatrix;
            Vector3 c = m.MultiplyPoint3x4(Vector3.zero);
            Vector3[] axes = { m.GetColumn(0), m.GetColumn(1), m.GetColumn(2) };
            Vector3 ext = Vector3.zero;
            foreach (Vector3 a in axes) ext += new Vector3(Mathf.Abs(a.x), Mathf.Abs(a.y), Mathf.Abs(a.z)) * 0.5f;
            Bounds b = r.bounds;
            if ((b.center - c).sqrMagnitude > 1e-4f || (b.extents - ext).sqrMagnitude > 1e-4f) return null;
            int up = 0;
            float best = -1f;
            for (int i = 0; i < 3; i++)
            {
                float s = axes[i].magnitude;
                if (s < 1e-5f) return null;
                float d = Mathf.Abs(axes[i].y) / s;
                if (d > best) { best = d; up = i; }
            }
            Vector3 ua = axes[(up + 1) % 3], va = axes[(up + 2) % 3];
            var f = new Flat { renderer = r, island = false, horizontal = best > 0.9995f };
            f.top = f.horizontal ? c.y + 0.5f * axes[up].magnitude : b.max.y;
            f.bottom = f.horizontal ? c.y - 0.5f * axes[up].magnitude : b.min.y;
            Vector2 u2 = new Vector2(ua.x, ua.z), v2 = new Vector2(va.x, va.z);
            f.hu = 0.5f * u2.magnitude;
            f.hv = 0.5f * v2.magnitude;
            if (f.hu < 1e-5f || f.hv < 1e-5f) return null;
            f.u = u2 / (2f * f.hu);
            f.v = v2 / (2f * f.hv);
            f.c = new Vector2(c.x, c.z);
            Finish(f, r, 0);
            return f;
        }

        private static Flat PlaneFlat(Renderer r, Bounds b)
        {
            var f = new Flat
            {
                renderer = r, island = false, horizontal = true, top = b.max.y, bottom = b.min.y,
                c = new Vector2(b.center.x, b.center.z), u = Vector2.right, v = Vector2.up, hu = b.extents.x, hv = b.extents.z
            };
            Finish(f, r, 0);
            return f;
        }

        private static void Finish(Flat f, Renderer r, int slot)
        {
            Material[] materials = r.sharedMaterials;
            f.material = slot < materials.Length ? materials[slot] : null;
            f.materialName = f.material != null ? f.material.name.Replace(" (Instance)", "") : "none";
            f.name = Path(r.transform);
            float ex = Mathf.Abs(f.u.x) * f.hu + Mathf.Abs(f.v.x) * f.hv, ez = Mathf.Abs(f.u.y) * f.hu + Mathf.Abs(f.v.y) * f.hv;
            f.min = new Vector2(f.c.x - ex, f.c.y - ez);
            f.max = new Vector2(f.c.x + ex, f.c.y + ez);
            f.axisAligned = Mathf.Abs(f.u.x) > 0.99999f || Mathf.Abs(f.u.y) > 0.99999f;
        }

        private static readonly List<Vector2> polyA = new List<Vector2>(16), polyB = new List<Vector2>(16);

        private static void Corners(Flat f, List<Vector2> into)
        {
            into.Clear();
            Vector2 a = f.u * f.hu, b = f.v * f.hv;
            into.Add(f.c + a + b);
            into.Add(f.c - a + b);
            into.Add(f.c - a - b);
            into.Add(f.c + a - b);
            if (SignedArea(into) < 0f) into.Reverse();
        }

        private static float SignedArea(List<Vector2> p)
        {
            float s = 0f;
            for (int i = 0; i < p.Count; i++)
            {
                Vector2 a = p[i], b = p[(i + 1) % p.Count];
                s += a.x * b.y - b.x * a.y;
            }
            return 0.5f * s;
        }

        /// <summary>The plan area two flats share: exact for axis-aligned pairs, a convex clip otherwise.</summary>
        private static float OverlapArea(Flat a, Flat b)
        {
            float w = Mathf.Min(a.max.x, b.max.x) - Mathf.Max(a.min.x, b.min.x);
            float h = Mathf.Min(a.max.y, b.max.y) - Mathf.Max(a.min.y, b.min.y);
            if (w <= 0f || h <= 0f) return 0f;
            if (a.axisAligned && b.axisAligned) return w * h;
            Corners(a, polyA);
            Corners(b, polyB);
            var work = new List<Vector2>(polyA);
            for (int e = 0; e < polyB.Count && work.Count > 0; e++)
            {
                Vector2 e0 = polyB[e], e1 = polyB[(e + 1) % polyB.Count], d = e1 - e0;
                var next = new List<Vector2>(work.Count + 2);
                for (int i = 0; i < work.Count; i++)
                {
                    Vector2 p = work[i], q = work[(i + 1) % work.Count];
                    float sp = d.x * (p.y - e0.y) - d.y * (p.x - e0.x), sq = d.x * (q.y - e0.y) - d.y * (q.x - e0.x);
                    if (sp >= 0f) next.Add(p);
                    if ((sp >= 0f) != (sq >= 0f)) next.Add(p + (q - p) * (sp / (sp - sq)));
                }
                work = next;
            }
            return work.Count < 3 ? 0f : Mathf.Abs(SignedArea(work));
        }

        private static bool Contains(Flat f, Vector2 p, float inset)
        {
            Vector2 d = p - f.c;
            return Mathf.Abs(Vector2.Dot(d, f.u)) <= f.hu - inset && Mathf.Abs(Vector2.Dot(d, f.v)) <= f.hv - inset;
        }

        /// <summary>Same material drawn the same in both places: mapped from world space (World Box Lit) or untextured.</summary>
        private static bool SameLook(Material a, Material b)
        {
            if (a == null || b == null || a != b) return false;
            if (a.shader != null && a.shader.name == "Aurelle/World Box Lit") return true;
            return !(a.HasProperty("_BaseMap") && a.GetTexture("_BaseMap") != null) && !(a.HasProperty("_BumpMap") && a.GetTexture("_BumpMap") != null);
        }

        private string Describe(Flat f) =>
            f.name + " [" + f.materialName + "]" + (f.island ? " (island)" : "");

        /// <summary>
        /// COPLANAR: two street-level surfaces (sidewalk, plaza, ramp, parking, road, lane, marking, lawn...) whose plans
        /// overlap by more than 0.01 m2 and whose tops are less than 3 mm apart, unless they are one material drawn the
        /// same at both (world-mapped or untextured: a NOTE). The flats are also sampled against the mesh grounds (the
        /// scene's relief, the sand) through their mesh colliders.
        /// </summary>
        private void Coplanar()
        {
            int pairs = 0, lines = 0;
            foreach (KeyValuePair<long, List<int>> cell in flatGrid)
            {
                List<int> list = cell.Value;
                int cx = (int)(cell.Key >> 32), cz = (int)(uint)(cell.Key & 0xffffffffL);
                for (int i = 0; i < list.Count; i++)
                {
                    Flat a = flats[list[i]];
                    if (!a.horizontal) continue;
                    for (int j = i + 1; j < list.Count; j++)
                    {
                        Flat b = flats[list[j]];
                        if (!b.horizontal || Mathf.Abs(a.top - b.top) >= CoplanarTolerance) continue;
                        // Islands (plan = their bounds) only at street level, and never two of one mesh (a turned
                        // bench's slats have overlapping bounds at one top).
                        if (a.island && (a.bottom > 0.15f || b.island && a.renderer == b.renderer) || b.island && b.bottom > 0.15f) continue;
                        // Each pair once: in the cell of the low corner of their common box.
                        float lx = Mathf.Max(a.min.x, b.min.x), lz = Mathf.Max(a.min.y, b.min.y);
                        if (Mathf.FloorToInt(lx / FlatCell) != cx || Mathf.FloorToInt(lz / FlatCell) != cz) continue;
                        float area = OverlapArea(a, b);
                        if (area <= MinOverlap) continue;
                        float hx = (lx + Mathf.Min(a.max.x, b.max.x)) * 0.5f, hz = (lz + Mathf.Min(a.max.y, b.max.y)) * 0.5f;
                        string text = Describe(a) + " and " + Describe(b) + ": " + F(area) + " m2 at " + P(new Vector3(hx, 0f, hz)) +
                                      ", tops " + a.top.ToString("0.0000", Inv) + " / " + b.top.ToString("0.0000", Inv);
                        if (SameLook(a.material, b.material))
                        {
                            coplanarSame++;
                            dump?.Append("SAME ").Append(text).Append('\n');
                            continue;
                        }
                        pairs++;
                        if (lines++ < MaxLines) Report("COPLANAR", text);
                        else counts["COPLANAR"] = counts.TryGetValue("COPLANAR", out int n) ? n + 1 : 1;
                    }
                }
            }
            if (lines > MaxLines) { failures += lines - MaxLines; WriteLine("COPLANAR ... " + (lines - MaxLines) + " more pairs not listed"); }
            // The mesh grounds (no box): a flat whose top lies on one at two or more sample points.
            var hits = new RaycastHit[16];
            int sampled = 0;
            var seen = new HashSet<string>();
            foreach (Flat f in flats)
            {
                if (!f.horizontal || f.island || f.Area < 1f) continue;
                int nu = Mathf.Clamp(Mathf.CeilToInt(f.hu), 2, 8), nv = Mathf.Clamp(Mathf.CeilToInt(f.hv), 2, 8);
                var on = new Dictionary<Collider, int>();
                for (int i = 0; i < nu; i++)
                    for (int j = 0; j < nv; j++)
                    {
                        Vector2 p = f.c + f.u * (f.hu * 0.9f * (2f * (i + 0.5f) / nu - 1f)) + f.v * (f.hv * 0.9f * (2f * (j + 0.5f) / nv - 1f));
                        sampled++;
                        int n = Physics.RaycastNonAlloc(new Vector3(p.x, f.top + 0.05f, p.y), Vector3.down, hits, 0.1f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                        for (int k = 0; k < n; k++)
                        {
                            Collider c = hits[k].collider;
                            if (!(c is MeshCollider) && !(c is TerrainCollider)) continue;
                            if (c.gameObject == f.renderer.gameObject || Mathf.Abs(hits[k].point.y - f.top) >= CoplanarTolerance) continue;
                            on[c] = on.TryGetValue(c, out int m) ? m + 1 : 1;
                        }
                    }
                foreach (KeyValuePair<Collider, int> pair in on)
                {
                    if (pair.Value < 2) continue;
                    Renderer other = pair.Key.GetComponent<Renderer>();
                    if (other != null && SameLook(other.sharedMaterial, f.material)) { coplanarSame++; continue; }
                    string key = f.name + "|" + pair.Key.name;
                    if (!seen.Add(key)) continue;
                    pairs++;
                    Report("COPLANAR", Describe(f) + " lies on the mesh ground " + Path(pair.Key.transform) + " [" + (other != null && other.sharedMaterial != null ? other.sharedMaterial.name : "no renderer") +
                                       "] at " + pair.Value + " of " + (nu * nv) + " sample points, top " + f.top.ToString("0.0000", Inv));
                }
            }
            WriteLine("# COPLANAR: " + flats.Count + " street-level flats (" + flatsBatched + " static-batched boxes" + (questSources > 0 ? ", " + questSources + " Quest-merged sources read in place" : "") +
                      "), " + overlaysSkipped + " transparent overlays skipped, " + mergedSkipped + " merged renderers skipped; " + pairs + " coplanar pairs of different looks, " +
                      coplanarSame + " of one world-mapped or untextured material (drawn the same, not counted); " + sampled + " points sampled against the mesh grounds");
        }

        // ORPHAN: words that make a flat piece part of the ground (by its name) and materials that make it a prop.
        private static readonly string[] GroundWords =
        {
            "Asphalt", "Road", "Lane", "Parking", "Lot", "Stall", "Aisle", "Sidewalk", "Plaza", "Apron", "Paving", "Paver", "Ramp", "Walk",
            "Path", "Track", "Kerb", "Curb", "Ground", "Lawn", "Grass", "Verge", "Sand", "Court", "Surface", "Line", "Dash", "Stripe",
            "Arrow", "Marking", "Joint", "Field", "Crossing", "Tactile", "Bed", "Soil", "Gutter", "Sea", "Water", "Promenade", "Driveway"
        };
        private static readonly string[] DetailWords = { "Grate", "Drain", "Manhole", "Gully", "Hatch", "Cover" };
        private static readonly string[] PropMaterialWords =
        {
            "Metal", "Wood", "Bench", "Glass", "Chrome", "Gold", "Brass", "Champagne", "Plastic", "Fabric", "Leather", "Luminaire", "Steel",
            "Timber", "Plank", "Oak", "Props_"
        };

        private static bool Has(string text, string[] words)
        {
            foreach (string w in words) if (text.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        /// <summary>The top of the ground under a piece: the ground colliders (mesh grounds, or named as ground: not a
        /// mover, a lounger or a bench, not its own) and the ground flats whose plan holds its centre, at or below its
        /// bottom (+5 mm). NaN when there is nothing.</summary>
        private float GroundUnder(Flat piece, RaycastHit[] hits)
        {
            float ground = float.NaN;
            Vector3 from = new Vector3(piece.c.x, piece.bottom + 0.3f, piece.c.y);
            int n = Physics.RaycastNonAlloc(from, Vector3.down, hits, 2.5f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                Collider c = hits[i].collider;
                if (c.gameObject == piece.renderer.gameObject || TestDriveLaneGuard.IsMover(c)) continue;
                if (!(c is MeshCollider) && !(c is TerrainCollider) && !Has(c.name, GroundWords)) continue;   // a lounger, a bench: not ground
                float y = hits[i].point.y;
                if (y <= piece.bottom + 0.005f && (float.IsNaN(ground) || y > ground)) ground = y;
            }
            if (flatGrid.TryGetValue(CellKey(Mathf.FloorToInt(piece.c.x / FlatCell), Mathf.FloorToInt(piece.c.y / FlatCell)), out List<int> list))
                foreach (int k in list)
                {
                    Flat f = flats[k];
                    if (f == piece || !f.horizontal || f.renderer == piece.renderer && !piece.island || !Has(f.renderer.name, GroundWords)) continue;
                    if (f.top > piece.bottom + 0.005f || !Contains(f, piece.c, 0f)) continue;
                    if (float.IsNaN(ground) || f.top > ground) ground = f.top;
                }
            return ground;
        }

        /// <summary>
        /// ORPHAN: a flat piece (box or mesh island up to 12 cm thick, 0.2-60 m2, longest side 0.6 m or more) lying on
        /// the ground (its top at most 15 cm above what is under it) that is not ground: a prop material (wood, metal,
        /// glass...) on anything but a drain or manhole, or a name that is no ground surface or marking. A drain or
        /// manhole floating more than 2 cm above the ground is an orphan too.
        /// </summary>
        private void Orphans()
        {
            var pieces = new List<Flat>();
            int islands = 0;
            foreach (Flat f in flats)
            {
                if (f.island) islands++;
                if (f.Thickness <= 0.12f && f.Area <= 60f) pieces.Add(f);
            }
            var hits = new RaycastHit[32];
            int candidates = 0, lines = 0;
            foreach (Flat p in pieces)
            {
                if (p.Area < 0.2f || 2f * Mathf.Max(p.hu, p.hv) < 0.6f) continue;
                float ground = GroundUnder(p, hits);
                if (float.IsNaN(ground)) ground = 0f;
                if (p.top > ground + 0.15f || p.bottom < ground - 0.08f) continue;
                candidates++;
                string name = p.renderer.name;
                bool detail = Has(name, DetailWords), prop = Has(p.materialName, PropMaterialWords), groundName = Has(name, GroundWords);
                string why = null;
                if (detail) { if (p.bottom > ground + 0.02f) why = "floats " + F((p.bottom - ground) * 100f) + " cm above the ground"; }
                else if (prop) why = "a flat " + p.materialName + " piece lying on the ground";
                else if (!groundName) why = "a flat piece lying on the ground that is no ground surface or marking";
                dump?.Append(why == null ? "PIECE ok " : "PIECE ORPHAN ").Append(Describe(p)).Append(" at ").Append(P(new Vector3(p.c.x, 0f, p.c.y)))
                     .Append(" size ").Append(F(2f * p.hu)).Append(" x ").Append(F(2f * p.hv)).Append(" top ").Append(p.top.ToString("0.000", Inv))
                     .Append(" ground ").Append(ground.ToString("0.000", Inv)).Append('\n');
                if (why == null) continue;
                if (lines++ < MaxLines)
                    Report("ORPHAN", Describe(p) + " " + F(2f * p.hu) + " x " + F(2f * p.hv) + " m at " + P(new Vector3(p.c.x, 0f, p.c.y)) + ", top " +
                                     p.top.ToString("0.000", Inv) + " over ground " + ground.ToString("0.000", Inv) + ": " + why);
                else { failures++; counts["ORPHAN"] = counts.TryGetValue("ORPHAN", out int n) ? n + 1 : 1; }
            }
            if (lines > MaxLines) WriteLine("ORPHAN ... " + (lines - MaxLines) + " more not listed");
            WriteLine("# ORPHAN: " + pieces.Count + " flat pieces (" + islands + " flat islands of " + islandsSeen + " in " + meshPieces.Count + " meshes), " + candidates + " lying on the ground checked");
        }

        /// <summary>The connected parts of a mesh (triangles sharing a vertex or a position, to the millimetre), per
        /// material slot, as flats with their world bounds.</summary>
        private static List<Flat> Islands(MeshRenderer r)
        {
            var result = new List<Flat>();
            Mesh mesh = r.GetComponent<MeshFilter>().sharedMesh;
            Vector3[] local = mesh.vertices;
            Matrix4x4 m = r.transform.localToWorldMatrix;
            var world = new Vector3[local.Length];
            for (int i = 0; i < local.Length; i++) world[i] = m.MultiplyPoint3x4(local[i]);
            var parent = new int[local.Length];
            for (int i = 0; i < parent.Length; i++) parent[i] = i;
            int Find(int x) { while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; } return x; }
            void Union(int a, int b) { a = Find(a); b = Find(b); if (a != b) parent[a] = b; }
            var byPosition = new Dictionary<(int, int, int), int>();
            for (int i = 0; i < world.Length; i++)
            {
                var key = (Mathf.RoundToInt(world[i].x * 1000f), Mathf.RoundToInt(world[i].y * 1000f), Mathf.RoundToInt(world[i].z * 1000f));
                if (byPosition.TryGetValue(key, out int other)) Union(i, other);
                else byPosition[key] = i;
            }
            for (int sub = 0; sub < mesh.subMeshCount; sub++)
            {
                int[] tris = mesh.GetTriangles(sub);
                for (int t = 0; t + 2 < tris.Length; t += 3) { Union(tris[t], tris[t + 1]); Union(tris[t], tris[t + 2]); }
            }
            for (int sub = 0; sub < mesh.subMeshCount; sub++)
            {
                int[] tris = mesh.GetTriangles(sub);
                var boxes = new Dictionary<int, Bounds>();
                foreach (int v in tris)
                {
                    int root = Find(v);
                    if (boxes.TryGetValue(root, out Bounds b)) { b.Encapsulate(world[v]); boxes[root] = b; }
                    else boxes[root] = new Bounds(world[v], Vector3.zero);
                }
                foreach (Bounds b in boxes.Values)
                {
                    if (b.min.y > 0.6f) continue;
                    var f = new Flat
                    {
                        renderer = r, island = true, horizontal = b.size.y <= 0.12f, top = b.max.y, bottom = b.min.y,
                        c = new Vector2(b.center.x, b.center.z), u = Vector2.right, v = Vector2.up, hu = b.extents.x, hv = b.extents.z
                    };
                    if (f.hu < 1e-4f || f.hv < 1e-4f) continue;
                    Finish(f, r, sub);
                    result.Add(f);
                }
            }
            return result;
        }

        private void WriteDump()
        {
            if (dump == null) return;
            var all = new StringBuilder();
            foreach (Flat f in flats)
                all.Append("FLAT ").Append(Describe(f)).Append(" c ").Append(P(new Vector3(f.c.x, 0f, f.c.y))).Append(" size ").Append(F(2f * f.hu)).Append(" x ")
                   .Append(F(2f * f.hv)).Append(" top ").Append(f.top.ToString("0.0000", Inv)).Append(" bottom ").Append(f.bottom.ToString("0.0000", Inv))
                   .Append(f.horizontal ? "" : " tilted").Append(f.axisAligned ? "" : " rotated").Append('\n');
            all.Append(dump);
            File.WriteAllText(System.IO.Path.Combine(Output, "ground_surfaces.txt"), all.ToString());
            WriteLine("# DUMP " + System.IO.Path.Combine(Output, "ground_surfaces.txt"));
        }

        // ------------------------------------------------------------------ SHOTS

        /// <summary>
        /// AAC_SHOTS='name=x,y,z>x,y,z[@fov];...': a camera copied from the main one rendered at 1920 x 1080 (4x MSAA)
        /// from each position towards each target, written to OUT/shots/name.png.
        /// </summary>
        private IEnumerator Shots()
        {
            string spec = Environment.GetEnvironmentVariable("AAC_SHOTS");
            if (string.IsNullOrWhiteSpace(spec)) yield break;
            Camera main = Camera.main;
            if (main == null)
                foreach (Camera c in Object.FindObjectsByType<Camera>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                    if (c.enabled && c.targetTexture == null && (main == null || c.depth > main.depth)) main = c;
            var go = new GameObject("Road Audit Shot Camera");
            Camera cam = go.AddComponent<Camera>();
            if (main != null) cam.CopyFrom(main);
            UniversalAdditionalCameraData data = cam.GetUniversalAdditionalCameraData();
            UniversalAdditionalCameraData source = main != null ? main.GetUniversalAdditionalCameraData() : null;
            if (data != null && source != null)
            {
                data.renderPostProcessing = source.renderPostProcessing;
                data.antialiasing = source.antialiasing;
                data.renderShadows = source.renderShadows;
            }
            cam.enabled = false;
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = Mathf.Max(cam.farClipPlane, 1500f);
            const int width = 1920, height = 1080;
            var target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { antiAliasing = 4, name = "Road Audit Shot" };
            target.Create();
            string folder = System.IO.Path.Combine(Output, "shots");
            Directory.CreateDirectory(folder);
            foreach (string item in spec.Split(';'))
            {
                string s = item.Trim();
                if (s.Length == 0) continue;
                try
                {
                    int eq = s.IndexOf('='), gt = s.IndexOf('>'), at = s.IndexOf('@');
                    string name = s.Substring(0, eq).Trim();
                    Vector3 p = V3(s.Substring(eq + 1, gt - eq - 1));
                    Vector3 look = V3(at > 0 ? s.Substring(gt + 1, at - gt - 1) : s.Substring(gt + 1));
                    cam.fieldOfView = at > 0 ? float.Parse(s.Substring(at + 1), Inv) : 60f;
                    go.transform.SetPositionAndRotation(p, Quaternion.LookRotation(look - p, Vector3.up));
                    cam.targetTexture = target;
                    cam.aspect = (float)width / height;
                    cam.Render();
                    cam.targetTexture = null;
                    RenderTexture previous = RenderTexture.active;
                    RenderTexture.active = target;
                    var image = new Texture2D(width, height, TextureFormat.RGB24, false);
                    image.ReadPixels(new Rect(0f, 0f, width, height), 0, 0, false);
                    image.Apply(false);
                    RenderTexture.active = previous;
                    string file = System.IO.Path.Combine(folder, name + ".png");
                    File.WriteAllBytes(file, image.EncodeToPNG());
                    Object.Destroy(image);
                    WriteLine("# SHOT " + file + " from " + P(p) + " y " + F(p.y) + " towards " + P(look) + " y " + F(look.y));
                }
                catch (Exception exception)
                {
                    WriteLine("NOTE shot '" + s + "' failed: " + Clean(exception.Message));
                }
                yield return null;
            }
            target.Release();
            Object.Destroy(target);
            Object.Destroy(go);
        }

        private static Vector3 V3(string text)
        {
            string[] p = text.Split(',');
            return new Vector3(float.Parse(p[0], Inv), float.Parse(p[1], Inv), float.Parse(p[2], Inv));
        }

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
