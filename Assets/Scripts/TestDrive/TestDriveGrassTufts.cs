using System.Collections.Generic;
using System.Diagnostics;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;

/// <summary>
/// Grass tufts in the test drive city (installed by <see cref="TestDriveCityBuildings"/> once the city is built):
/// - along both edges of every verge (6.8 m and 9.8 m from a street's centre line) every 0.5 m (1.25 m on the Quest),
///   jittered 0.2 m; in rings of 6-10 round tree trunks, lantern poles and bins; along the park kerbs and paths;
/// - only where a ray down finds the grass ('Ground', 'Lawn' or 'Verge') and <see cref="TestDriveCity.Free"/> finds
///   nothing solid, so never on a road, a sidewalk or a kerb. These tests run over the first frames after the city is
///   built (batched physics queries, a slice a frame), so the city's load does not wait for them.
/// One tuft mesh (7 blades on a PC, 3 on the Quest; each blade a tapered strip of 3 triangles, 0.12-0.38 m tall,
/// leaning 10-30 degrees, dark at the root and light at the tip in its vertex colours, normals bent towards up) drawn
/// with Graphics.RenderMeshInstanced: 32 m chunks culled against the frustum and the distance, then each tuft within
/// the distance packed into shared calls of up to 1023 (one or two calls in practice), just before each camera renders, (70 m on a PC, 25 m on the
/// Quest); shadows on a PC only. Resources/TestDriveGrass.shader sways the tips. No allocation per frame.
/// </summary>
public sealed class TestDriveGrassTufts : MonoBehaviour
{
    private const float ChunkSize = 32f;
    private const int MaxInstancesPerCall = 1023;
    private const float QuestStep = 1.25f;
    private const int QuestBlades = 3;
    public static double LastMs { get; private set; }
    public static int Count { get; private set; }

    private sealed class Chunk
    {
        public Bounds bounds;
        public Matrix4x4[] matrices;
        public Vector3[] positions;
    }

    // The tufts near the camera gathered into as few instanced calls as possible (1023 each).
    private readonly List<Matrix4x4[]> buffers = new List<Matrix4x4[]>();

    private readonly List<Chunk> chunks = new List<Chunk>();
    private readonly Plane[] planes = new Plane[6];
    private Mesh mesh;
    private Material material;
    private float maxDistance;
    private bool shadows;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        LastMs = 0;
        Count = 0;
    }

    public static void Install(Transform root)
    {
        var clock = Stopwatch.StartNew();
        LastMs = 0;
        if (root == null) return;
        Material m = Resources.Load<Material>(TestDriveCityBuildings.Folder + "GrassTuft");
        if (m == null)
        {
            Shader s = Shader.Find("Aurelle/Test Drive Grass");
            if (s == null) s = Resources.Load<Shader>("TestDriveGrass");
            if (s != null && s.isSupported) m = new Material(s) { name = "GrassTuft (runtime)", enableInstancing = true };
        }
        if (m != null && !m.enableInstancing) m = new Material(m) { name = m.name + " (instanced)", enableInstancing = true };   // never edit the asset
        if (m == null || !m.enableInstancing)
        {
            Debug.Log("[Test Drive] Grass tufts: no grass material, none placed.");
            return;
        }
        bool quest = TestDriveCity.IsQuest;
        Physics.SyncTransforms();
        var candidates = new List<Vector4>();   // xz position, w: the spot radius for the free test
        var random = new System.Random(4242);
        // The Quest: a tuft every 1.25 m and 3 blades a tuft (about 40 % fewer tuft triangles than 1 m and 4 blades).
        float step = quest ? QuestStep : 0.5f;

        // Verges: both edges of the grass strip between the curb and the sidewalk.
        foreach (TestDriveCity.Street s in TestDriveCity.Streets)
            foreach (float side in new[] { -1f, 1f })
                foreach (float offset in new[] { 6.8f, 9.8f })
                    for (float a = s.from; a <= s.to; a += step)
                    {
                        float along = a + Jitter(random, 0.2f), across = side * (offset + Jitter(random, 0.2f));
                        candidates.Add(s.eastWest ? new Vector4(along, 0f, s.centre + across, 0.15f) : new Vector4(s.centre + across, 0f, along, 0.15f));
                    }

        // Rings round trunks, poles and bins (the city's street furniture and the scene's).
        var scopes = new List<Transform> { root };
        foreach (string group in new[] { "Street Trees and Landscape", "Street Furniture and Signs" })
        {
            GameObject g = GameObject.Find(group);
            if (g != null) scopes.Add(g.transform);
        }
        foreach (Transform scope in scopes)
            foreach (Transform t in scope.GetComponentsInChildren<Transform>(false))
            {
                string n = t.name;
                float radius;
                if (n == "Street Tree") radius = 0.45f;
                else if (n.StartsWith("Warm LED Street Lantern", System.StringComparison.Ordinal)) radius = 0.3f;
                else if (n == "Street Litter Bin" || n == "City Waste Bin") radius = 0.5f;
                else continue;
                int ring = quest ? 3 + random.Next(2) : 6 + random.Next(5);
                float turn = (float)random.NextDouble() * Mathf.PI * 2f;
                for (int i = 0; i < ring; i++)
                {
                    float angle = turn + i * Mathf.PI * 2f / ring + Jitter(random, 0.2f);
                    float r = radius + (float)random.NextDouble() * 0.25f;
                    Vector3 p = t.position;
                    candidates.Add(new Vector4(p.x + Mathf.Cos(angle) * r, 0f, p.z + Mathf.Sin(angle) * r, 0.08f));
                }
            }

        // Along the park kerbs and paths, on their lawn side.
        foreach (Transform t in root.GetComponentsInChildren<Transform>(false))
        {
            if (t.name != "Park Kerb" && t.name != "Park Path") continue;
            Vector3 size = t.lossyScale, c = t.position;
            bool alongX = size.x >= size.z;
            float length = alongX ? size.x : size.z, half = (alongX ? size.z : size.x) * 0.5f + 0.18f;
            for (float a = -length * 0.5f + 0.3f; a < length * 0.5f - 0.3f; a += step)
                foreach (float side in new[] { -1f, 1f })
                {
                    float along = a + Jitter(random, 0.2f), across = side * (half + (float)random.NextDouble() * 0.15f);
                    candidates.Add(alongX ? new Vector4(c.x + along, 0f, c.z + across, 0.15f) : new Vector4(c.x + across, 0f, c.z + along, 0.15f));
                }
        }
        // No tufts on the hard pads that have no collider (the ray goes through them to the lawn below): the
        // playground's rubber mat and the basketball court. Unit cubes, so their local space gives the footprint
        // (grown by 0.3 m).
        var pads = new List<Matrix4x4>();
        var padReach = new List<Vector2>();
        foreach (Transform t in root.GetComponentsInChildren<Transform>(false))
        {
            if (t.name != "Playground Safety Surface" && t.name != "Court Surface") continue;
            Vector3 size = t.lossyScale;
            pads.Add(t.worldToLocalMatrix);
            padReach.Add(new Vector2(0.5f + 0.3f / Mathf.Max(Mathf.Abs(size.x), 0.01f), 0.5f + 0.3f / Mathf.Max(Mathf.Abs(size.z), 0.01f)));
        }
        if (pads.Count > 0)
            candidates.RemoveAll(c =>
            {
                for (int i = 0; i < pads.Count; i++)
                {
                    Vector3 l = pads[i].MultiplyPoint3x4(new Vector3(c.x, 0f, c.z));
                    if (Mathf.Abs(l.x) <= padReach[i].x && Mathf.Abs(l.z) <= padReach[i].y) return true;
                }
                return false;
            });
        var go = new GameObject("Grass Tufts");
        go.transform.SetParent(root, false);
        TestDriveGrassTufts tufts = go.AddComponent<TestDriveGrassTufts>();
        tufts.mesh = Tuft(quest ? QuestBlades : 7);
        tufts.material = m;
        tufts.maxDistance = quest ? 25f : 70f;
        tufts.shadows = !quest;
        tufts.candidates = candidates;
        tufts.slice = quest ? 2048 : 4096;
        tufts.triangles = (quest ? QuestBlades : 7) * 3;
        clock.Stop();
        LastMs = clock.Elapsed.TotalMilliseconds;
    }

    // ------------------------------------------------------------------ placement, a slice a frame

    private List<Vector4> candidates;
    private readonly List<Vector4> points = new List<Vector4>();
    private readonly System.Random seeds = new System.Random(911);
    private readonly Dictionary<Collider, bool> grassy = new Dictionary<Collider, bool>();
    private readonly Dictionary<int, bool> ignorable = new Dictionary<int, bool>();
    private int next, slice, frames, triangles;
    private double placeMs, worstMs;

    /// <summary>The physics tests run over the first frames after the city is built (a slice of 4096 spots a frame on
    /// a PC, 2048 on the Quest), so the city's load does not wait for them; the grass shows when all are done.</summary>
    private void Update()
    {
        if (candidates == null) return;
        var clock = Stopwatch.StartNew();
        int count = Mathf.Min(slice, candidates.Count - next);
        if (count > 0) Accept(next, count);
        next += count;
        frames++;
        double ms = clock.Elapsed.TotalMilliseconds;
        if (next >= candidates.Count)
        {
            Build();
            ms = clock.Elapsed.TotalMilliseconds;
            placeMs += ms;
            worstMs = System.Math.Max(worstMs, ms);
            Count = points.Count;
            Debug.Log("[Test Drive] Grass tufts: " + points.Count + " in " + chunks.Count + " chunks (" + (candidates.Count - points.Count) + " of " + candidates.Count
                      + " spots off the grass or taken), " + triangles + " triangles a tuft, drawn to " + maxDistance + " m, shadows " + shadows + "; set up in "
                      + LastMs.ToString("0") + " ms with the city, placed over " + frames + " frames (" + placeMs.ToString("0") + " ms, at most " + worstMs.ToString("0") + " ms a frame).");
            candidates = null;
            grassy.Clear();
            ignorable.Clear();
            return;
        }
        placeMs += ms;
        worstMs = System.Math.Max(worstMs, ms);
    }

    /// <summary>Chunks of 32 m, calls of at most 1023 instances.</summary>
    private void Build()
    {
        var cells = new Dictionary<Vector2Int, List<Matrix4x4>>();
        foreach (Vector4 p in points)
        {
            var key = new Vector2Int(Mathf.FloorToInt(p.x / ChunkSize), Mathf.FloorToInt(p.z / ChunkSize));
            if (!cells.TryGetValue(key, out List<Matrix4x4> list)) cells[key] = list = new List<Matrix4x4>();
            float scale = 0.75f + p.w * 0.5f;
            list.Add(Matrix4x4.TRS(new Vector3(p.x, p.y, p.z), Quaternion.Euler(0f, p.w * 3600f % 360f, 0f), new Vector3(scale, scale * (0.85f + p.w * 0.3f), scale)));
        }
        foreach (KeyValuePair<Vector2Int, List<Matrix4x4>> cell in cells)
        {
            var b = new Bounds(cell.Value[0].GetColumn(3), Vector3.zero);
            foreach (Matrix4x4 x in cell.Value) b.Encapsulate(x.GetColumn(3));
            b.Expand(new Vector3(1f, 1f, 1f));
            for (int start = 0; start < cell.Value.Count; start += MaxInstancesPerCall)
            {
                int n = Mathf.Min(MaxInstancesPerCall, cell.Value.Count - start);
                Matrix4x4[] matrices = cell.Value.GetRange(start, n).ToArray();
                var positions = new Vector3[n];
                for (int k = 0; k < n; k++) positions[k] = matrices[k].GetColumn(3);
                chunks.Add(new Chunk { bounds = b, matrices = matrices, positions = positions });
            }
        }
    }

    private static float Jitter(System.Random random, float range) => ((float)random.NextDouble() * 2f - 1f) * range;

    /// <summary>
    /// Keeps the candidates of [start, start + n) that stand on grass and are free: a ray down from 4 m must first hit a
    /// level ground collider ('Ground', 'Lawn' or 'Verge'), and the spot must pass <see cref="TestDriveCity.Free"/>'s
    /// test (no collider but ground in a capsule from the spot to 2.2 m up). Both as batched physics queries on the job
    /// threads; each collider's name is read once.
    /// </summary>
    private void Accept(int start, int n)
    {
        var query = new QueryParameters(Physics.DefaultRaycastLayers, false, QueryTriggerInteraction.Ignore, false);
        var rays = new NativeArray<RaycastCommand>(n, Allocator.TempJob);
        var hits = new NativeArray<RaycastHit>(n, Allocator.TempJob);
        var onGrass = new List<int>(n);
        var ground = new List<Vector3>(n);
        try
        {
            for (int i = 0; i < n; i++)
                rays[i] = new RaycastCommand(new Vector3(candidates[start + i].x, 4f, candidates[start + i].z), Vector3.down, query, 8f);
            RaycastCommand.ScheduleBatch(rays, hits, 32, 1).Complete();
            for (int i = 0; i < n; i++)
            {
                RaycastHit hit = hits[i];
                if (hit.normal.y < 0.85f) continue;   // also a miss (zero normal)
                Collider collider = hit.collider;
                if (collider == null) continue;
                if (!grassy.TryGetValue(collider, out bool isGrass))
                {
                    string name = collider.name;
                    grassy[collider] = isGrass = name.Contains("Ground") || name.Contains("Lawn") || name.Contains("Verge");
                }
                if (!isGrass) continue;
                onGrass.Add(start + i);
                ground.Add(hit.point);
            }
        }
        finally
        {
            rays.Dispose();
            hits.Dispose();
        }

        // TestDriveCity.Free, batched: the same capsule, and the same names count as ground.
        const int maxHits = 8;
        int m = onGrass.Count;
        if (m == 0) return;
        var overlaps = new NativeArray<OverlapCapsuleCommand>(m, Allocator.TempJob);
        var found = new NativeArray<ColliderHit>(m * maxHits, Allocator.TempJob);
        try
        {
            for (int k = 0; k < m; k++)
            {
                Vector3 p = ground[k];
                float radius = candidates[onGrass[k]].w;
                overlaps[k] = new OverlapCapsuleCommand(p + Vector3.up * (radius + 0.15f), p + Vector3.up * 2.2f, radius, query);
            }
            OverlapCapsuleCommand.ScheduleBatch(overlaps, found, 32, maxHits).Complete();
            for (int k = 0; k < m; k++)
            {
                bool free = true;
                for (int j = 0; j < maxHits && free; j++)
                {
                    ColliderHit c = found[k * maxHits + j];
                    int id = c.instanceID;
                    if (id == 0) break;
                    if (!ignorable.TryGetValue(id, out bool skip))
                    {
                        Collider collider = c.collider;
                        string name = collider != null ? collider.name : "";
                        skip = collider == null || collider is CharacterController || name.Contains("Ground") || name.Contains("Asphalt") || name.Contains("Sidewalk")
                               || name.Contains("Sand") || name.Contains("Plaza") || name.Contains("Paving");
                        ignorable[id] = skip;
                    }
                    if (!skip) free = false;
                }
                if (!free) continue;
                Vector3 p = ground[k];
                points.Add(new Vector4(p.x, p.y - 0.01f, p.z, (float)seeds.NextDouble()));
            }
        }
        finally
        {
            overlaps.Dispose();
            found.Dispose();
        }
    }

    /// <summary>One tuft: blades round the centre, each a tapered strip of three triangles.</summary>
    private static Mesh Tuft(int blades)
    {
        var v = new List<Vector3>();
        var n = new List<Vector3>();
        var c = new List<Color>();
        var tri = new List<int>();
        var random = new System.Random(blades * 31 + 7);
        var root = new Color(0.035f, 0.06f, 0.02f, 1f);
        var tip = new Color(0.16f, 0.22f, 0.07f, 1f);
        for (int b = 0; b < blades; b++)
        {
            float yaw = (b + (float)random.NextDouble() * 0.6f) / blades * Mathf.PI * 2f;
            float height = 0.12f + (float)random.NextDouble() * 0.26f;
            float lean = (10f + (float)random.NextDouble() * 20f) * Mathf.Deg2Rad;
            float width = 0.022f + (float)random.NextDouble() * 0.014f;
            var outward = new Vector3(Mathf.Cos(yaw), 0f, Mathf.Sin(yaw));
            var across = new Vector3(-outward.z, 0f, outward.x);
            Vector3 start = outward * (0.02f + (float)random.NextDouble() * 0.05f);
            // Leaning out, a little more towards the tip (a curve through the middle point).
            Vector3 Point(float t) => start + outward * (Mathf.Sin(lean) * height * t * (0.6f + 0.4f * t)) + Vector3.up * (Mathf.Cos(lean) * height * t);
            Vector3 face = Vector3.Cross(across, Point(1f) - start).normalized;
            if (face.y < 0f) face = -face;
            Vector3 normal = Vector3.Lerp(face, Vector3.up, 0.6f).normalized;
            int k = v.Count;
            v.Add(Point(0f) - across * width); v.Add(Point(0f) + across * width);
            v.Add(Point(0.55f) - across * width * 0.6f); v.Add(Point(0.55f) + across * width * 0.6f);
            v.Add(Point(1f));
            c.Add(root); c.Add(root);
            Color mid = Color.Lerp(root, tip, 0.55f);
            c.Add(mid); c.Add(mid);
            c.Add(tip);
            for (int i = 0; i < 5; i++) n.Add(normal);
            tri.Add(k); tri.Add(k + 2); tri.Add(k + 1);
            tri.Add(k + 1); tri.Add(k + 2); tri.Add(k + 3);
            tri.Add(k + 2); tri.Add(k + 4); tri.Add(k + 3);
        }
        var mesh = new Mesh { name = "Grass Tuft " + blades };
        mesh.SetVertices(v);
        mesh.SetNormals(n);
        mesh.SetColors(c);
        mesh.SetTriangles(tri, 0);
        mesh.RecalculateBounds();
        mesh.UploadMeshData(true);
        return mesh;
    }

    private void OnEnable() => RenderPipelineManager.beginCameraRendering += Draw;
    private void OnDisable() => RenderPipelineManager.beginCameraRendering -= Draw;

    /// <summary>Right before each game or scene camera renders (so cameras rendered by hand get the grass too): the
    /// chunks near it and in its frustum, for that camera only.</summary>
    private void Draw(ScriptableRenderContext context, Camera cam)
    {
        if (mesh == null || material == null || cam == null) return;
        if (cam.cameraType != CameraType.Game && cam.cameraType != CameraType.SceneView) return;
        if ((cam.cullingMask & (1 << gameObject.layer)) == 0) return;
        GeometryUtility.CalculateFrustumPlanes(cam, planes);
        Vector3 eye = cam.transform.position;
        float far = maxDistance * maxDistance;
        var rp = new RenderParams(material)
        {
            camera = cam,
            shadowCastingMode = shadows ? ShadowCastingMode.On : ShadowCastingMode.Off,
            receiveShadows = true,
            layer = gameObject.layer,
            lightProbeUsage = LightProbeUsage.Off,
            worldBounds = new Bounds(eye, Vector3.one * (2f * maxDistance + 2f))
        };
        // Chunks in reach and in the frustum, then each tuft within the distance, packed into shared calls.
        int buffer = 0, count = 0;
        for (int i = 0; i < chunks.Count; i++)
        {
            Chunk chunk = chunks[i];
            if (chunk.bounds.SqrDistance(eye) > far) continue;
            if (!GeometryUtility.TestPlanesAABB(planes, chunk.bounds)) continue;
            Vector3[] positions = chunk.positions;
            for (int k = 0; k < positions.Length; k++)
            {
                if ((positions[k] - eye).sqrMagnitude > far) continue;
                if (buffer == buffers.Count) buffers.Add(new Matrix4x4[MaxInstancesPerCall]);
                buffers[buffer][count++] = chunk.matrices[k];
                if (count < MaxInstancesPerCall) continue;
                Graphics.RenderMeshInstanced(rp, mesh, 0, buffers[buffer], count);
                buffer++;
                count = 0;
            }
        }
        if (count > 0) Graphics.RenderMeshInstanced(rp, mesh, 0, buffers[buffer], count);
    }
}
