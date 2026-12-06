using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Reads a car's cabin from its triangles: the steering wheel (a node named "steering", or else the wheel-sized,
/// nearly upright ring of connected triangles ahead of the driver's seat) and the seat cushion under the driver.
/// The test car uses it to put the eye, hands and seat in the right place; traffic cars use it to seat a driver
/// behind their own steering wheel. Results are cached per model, since traffic cars share meshes.
/// </summary>
public static class TestDriveCabin
{
    public sealed class SteeringWheel
    {
        public Vector3 centre;          // car space
        public Vector3 axis;            // column axis, pointing forward (away from the driver)
        public float radius;            // rim radius (centreline, RimShape.Rc)
        public MeshRenderer renderer;   // the body mesh it is part of (island case)
        public TestDriveMeshCut.IslandMap map;
        public int island = -1;
        public RimShape rim;            // the rim measured around centre and axis
    }

    /// <summary>
    /// The steering wheel's rim, measured from its vertices around the column axis: the centreline radius Rc, the
    /// tube (half thickness), the outer edge, the rim plane's offset along the axis and the centreline radius in 24
    /// bins of 15 degrees. Angles are clockwise as the driver sees the wheel, 12 o'clock = 0; the in-plane frame is
    /// LookRotation(axis, up), which is the steering pivot's rest frame.
    /// </summary>
    public struct RimShape
    {
        public const int Bins = 24;
        public float Rc, Tube, Rout, PlaneOffset;
        public float[] Radii;

        public bool Measured => Radii != null && Radii.Length == Bins;

        /// <summary>Centreline radius at a rim angle (degrees, clockwise as the driver sees it, 12 o'clock = 0).</summary>
        public float RadiusAt(float degrees)
        {
            if (Radii == null || Radii.Length != Bins) return Rc;
            float x = Mathf.Repeat(degrees, 360f) / 15f;
            int k = Mathf.Min((int)x, Bins - 1);
            return Mathf.Lerp(Radii[k], Radii[(k + 1) % Bins], x - k);
        }

        /// <summary>A plain round rim, when nothing could be measured.</summary>
        public static RimShape Round(float radius)
        {
            return new RimShape { Rc = radius, Tube = 0.018f, Rout = radius + 0.018f, PlaneOffset = 0f, Radii = null };
        }
    }

    /// <summary>
    /// Measures the rim from wheel vertices: d = distance from the axis line through <paramref name="mean"/>; the outer
    /// edge is the 95th percentile of d; the ring is every point beyond 0.78 of it; Rc is the ring's median d, the tube
    /// the outer edge minus Rc, the plane offset the ring's mean distance along the axis; each 15 degree bin holds the
    /// centreline radius under its own outer edge (Rc plus its 90th percentile of d minus the ring's), with empty bins
    /// and narrow dips (a bin with only a spoke root and no outer-edge vertex) interpolated from their neighbours, so an
    /// oval or flat-bottomed wheel keeps its shape.
    /// </summary>
    public static RimShape MeasureRim(List<Vector3> points, Vector3 mean, Vector3 axis)
    {
        int n = points != null ? points.Count : 0;
        if (n < 12 || axis.sqrMagnitude < 1e-8f) return RimShape.Round(0.18f);
        axis.Normalize();
        Quaternion frame = Quaternion.LookRotation(axis, Mathf.Abs(axis.y) > 0.98f ? Vector3.forward : Vector3.up);
        Vector3 x = frame * Vector3.right, y = frame * Vector3.up;
        var d = new float[n];
        var angle = new float[n];
        var along = new float[n];
        for (int i = 0; i < n; i++)
        {
            Vector3 q = points[i] - mean;
            float px = Vector3.Dot(q, x), py = Vector3.Dot(q, y);
            d[i] = Mathf.Sqrt(px * px + py * py);
            angle[i] = Mathf.Repeat(Mathf.Atan2(px, py) * Mathf.Rad2Deg, 360f);
            along[i] = Vector3.Dot(q, axis);
        }
        var sorted = (float[])d.Clone();
        System.Array.Sort(sorted);
        float rout = sorted[Mathf.Clamp(Mathf.RoundToInt(0.95f * (n - 1)), 0, n - 1)];
        float threshold = 0.78f * rout;

        var ring = new List<float>(n);
        var bins = new List<float>[RimShape.Bins];
        for (int k = 0; k < RimShape.Bins; k++) bins[k] = new List<float>();
        double plane = 0;
        for (int i = 0; i < n; i++)
        {
            if (d[i] <= threshold) continue;
            ring.Add(d[i]);
            plane += along[i];
            bins[Mathf.RoundToInt(angle[i] / 15f) % RimShape.Bins].Add(d[i]);
        }
        if (ring.Count < 8) return RimShape.Round(Mathf.Clamp(rout, 0.14f, 0.22f));
        float rc = Mathf.Clamp(Median(ring), 0.14f, 0.22f);
        var shape = new RimShape
        {
            Rc = rc,
            Rout = rout,
            Tube = Mathf.Clamp(rout - rc, 0.012f, 0.025f),
            PlaneOffset = (float)(plane / ring.Count),
            Radii = new float[RimShape.Bins]
        };
        // Each bin follows the rim's outer edge, where the palm lies: Rc moved by how far the bin's 90th percentile of d
        // lies from the whole ring's. (A bin's median wanders with the mesh: thumb rests, stitching and spoke roots.)
        float ringEdge = Percentile(ring, 0.9f);
        var filled = new bool[RimShape.Bins];
        for (int k = 0; k < RimShape.Bins; k++)
        {
            if (bins[k].Count < 3) continue;
            shape.Radii[k] = Mathf.Clamp(rc + Percentile(bins[k], 0.9f) - ringEdge, rc * 0.8f, rc * 1.15f);
            filled[k] = true;
        }
        // A bin well inside its neighbours (more than half the tube below the median of the nine bins around it, 120
        // degrees) has no vertices on the rim's outer edge, only a spoke root (a low-poly rim's long faces skip some
        // bins): it is treated as empty and interpolated. An oval or a flat bottom changes slowly and widely, and stays.
        var dips = new bool[RimShape.Bins];
        var window = new List<float>(9);
        for (int k = 0; k < RimShape.Bins; k++)
        {
            if (!filled[k]) continue;
            window.Clear();
            for (int j = -4; j <= 4; j++)
            {
                int b = (k + j + RimShape.Bins) % RimShape.Bins;
                if (filled[b]) window.Add(shape.Radii[b]);
            }
            if (window.Count >= 5 && shape.Radii[k] < Median(window) - 0.5f * shape.Tube) dips[k] = true;
        }
        int any = 0;
        for (int k = 0; k < RimShape.Bins; k++)
        {
            if (dips[k]) filled[k] = false;
            if (filled[k]) any++;
        }
        for (int k = 0; k < RimShape.Bins; k++)
        {
            if (filled[k]) continue;
            if (any == 0) { shape.Radii[k] = rc; continue; }
            // Nearest filled bins on both sides, linearly interpolated around the circle.
            int before = 1, after = 1;
            while (!filled[(k - before + RimShape.Bins) % RimShape.Bins]) before++;
            while (!filled[(k + after) % RimShape.Bins]) after++;
            float a = shape.Radii[(k - before + RimShape.Bins) % RimShape.Bins], b = shape.Radii[(k + after) % RimShape.Bins];
            shape.Radii[k] = Mathf.Lerp(a, b, before / (float)(before + after));
        }
        return shape;
    }

    private static float Percentile(List<float> values, float p)
    {
        values.Sort();
        return values[Mathf.Clamp(Mathf.RoundToInt(p * (values.Count - 1)), 0, values.Count - 1)];
    }

    private static float Median(List<float> values)
    {
        values.Sort();
        int count = values.Count;
        return count % 2 == 1 ? values[count / 2] : 0.5f * (values[count / 2 - 1] + values[count / 2]);
    }

    public sealed class Layout
    {
        public SteeringWheel wheel;
        public float cushion = float.NaN; // car-space height of the driver's seat cushion
        public Vector3 eye;
    }

    private static readonly Dictionary<int, Layout> cache = new Dictionary<int, Layout>();

    /// <summary>The steering wheel as a separate ring of triangles in one of the body meshes.</summary>
    public static SteeringWheel FindWheelIsland(Transform root, List<MeshRenderer> renderers, float ground, float frontZ,
        float rearZ, float top, bool driverOnLeft)
    {
        Matrix4x4 rootFromWorld = root.worldToLocalMatrix;
        SteeringWheel best = null;
        int bestTriangles = 0;
        for (int r = 0; r < renderers.Count; r++)
        {
            MeshFilter filter = renderers[r].GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null || !filter.sharedMesh.isReadable) continue;
            Matrix4x4 toCar = rootFromWorld * renderers[r].transform.localToWorldMatrix;
            Bounds reach = TestDriveWheelRig.CarBox(toCar, filter.sharedMesh.bounds);
            if (reach.max.y < ground + 0.55f || reach.min.y > top - 0.3f || reach.max.z < rearZ || reach.min.z > frontZ) continue;
            TestDriveMeshCut.IslandMap map = TestDriveMeshCut.Islands(filter.sharedMesh, toCar);
            for (int i = 0; i < map.bounds.Count; i++)
            {
                Bounds b = map.bounds[i];
                Vector3 size = b.size, c = b.center;
                float side = driverOnLeft ? -c.x : Mathf.Abs(c.x);
                if (side < 0.15f || side > 0.8f) continue;
                if (size.x < 0.28f || size.x > 0.48f || size.y < 0.22f || size.y > 0.48f || size.z > 0.3f) continue;
                if (c.y < ground + 0.55f || c.y > top - 0.3f) continue;
                if (c.z > frontZ - 0.1f || c.z < rearZ + (frontZ - rearZ) * 0.3f) continue;
                if (map.triangles[i] < 40 || map.triangles[i] <= bestTriangles) continue;
                bestTriangles = map.triangles[i];
                best = new SteeringWheel { renderer = renderers[r], map = map, island = i, centre = c };
            }
        }
        if (best == null) return null;

        // Column axis: the direction of least spread of the ring's corners; radius: their distance from that axis.
        Mesh mesh = best.renderer.GetComponent<MeshFilter>().sharedMesh;
        Matrix4x4 m = rootFromWorld * best.renderer.transform.localToWorldMatrix;
        Vector3[] vertices = mesh.vertices;
        var points = new List<Vector3>();
        for (int s = 0; s < best.map.island.Length; s++)
        {
            int[] tris = best.map.selection.triangles[s];
            int[] ids = best.map.island[s];
            for (int t = 0, i = 0; t + 2 < tris.Length; t += 3, i++)
            {
                if (ids[i] != best.island) continue;
                for (int k = 0; k < 3 && points.Count < 12000; k++) points.Add(m.MultiplyPoint3x4(vertices[tris[t + k]]));
            }
        }
        Vector3 axis;
        float radius;
        Fit(points, best.centre, out axis, out radius);
        if (axis.z < 0f) axis = -axis;
        if (axis.z < 0.5f) return null;
        best.axis = axis;
        best.radius = radius;
        best.rim = MeasureRim(points, best.centre, axis);
        return best;
    }

    /// <summary>Least-spread axis of a point set (power iteration on trace·I − C) in car space, and the rim's centreline
    /// radius around it (<see cref="MeasureRim"/>'s Rc). A steering column lies in the car's vertical, lengthwise plane:
    /// the axis keeps its pitch and loses any yaw (a lopsided hub or spoke set, as on the concept car's wheel, tips the
    /// least-spread axis sideways by several degrees, which would set the driver's arms askew and wobble the turning
    /// wheel).</summary>
    public static void Fit(List<Vector3> points, Vector3 mean, out Vector3 axis, out float radius)
    {
        axis = LeastSpread(points, mean, null);
        if (Mathf.Abs(axis.x) < 0.5f)
        {
            Vector3 square = new Vector3(0f, axis.y, axis.z);
            if (square.sqrMagnitude > 1e-6f) axis = square.normalized;
        }
        radius = MeasureRim(points, mean, axis).Rc;
    }

    private static Vector3 LeastSpread(List<Vector3> points, Vector3 mean, bool[] use)
    {
        float xx = 0, xy = 0, xz = 0, yy = 0, yz = 0, zz = 0;
        for (int i = 0; i < points.Count; i++)
        {
            if (use != null && !use[i]) continue;
            Vector3 d = points[i] - mean;
            xx += d.x * d.x; xy += d.x * d.y; xz += d.x * d.z;
            yy += d.y * d.y; yz += d.y * d.z; zz += d.z * d.z;
        }
        float trace = xx + yy + zz;
        Vector3 v = new Vector3(0.1f, 0.2f, 1f).normalized;
        for (int k = 0; k < 40; k++)
        {
            Vector3 cv = new Vector3(xx * v.x + xy * v.y + xz * v.z, xy * v.x + yy * v.y + yz * v.z, xz * v.x + yz * v.y + zz * v.z);
            Vector3 next = trace * v - cv;
            float length = next.magnitude;
            if (length < 1e-9f) break;
            v = next / length;
        }
        return v;
    }

    /// <summary>Seat cushion height: the 60th percentile of upward faces just ahead of the hip point.</summary>
    public static float FindCushion(Transform root, List<MeshRenderer> renderers, float driverX, float eyeZ, float ground, float top)
    {
        var cushions = new List<float>();
        Matrix4x4 rootFromWorld = root.worldToLocalMatrix;
        float guess = top - 0.27f;
        for (int r = 0; r < renderers.Count; r++)
        {
            MeshFilter filter = renderers[r].GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null || !filter.sharedMesh.isReadable) continue;
            Matrix4x4 toCar = rootFromWorld * renderers[r].transform.localToWorldMatrix;
            Bounds reach = TestDriveWheelRig.CarBox(toCar, filter.sharedMesh.bounds);
            if (reach.max.z < eyeZ - 0.3f || reach.min.z > eyeZ + 0.1f) continue;
            TestDriveMeshCut.Select(filter.sharedMesh, toCar, (a, b, c, n) =>
            {
                Vector3 mid = (a + b + c) / 3f;
                if (Mathf.Abs(mid.x - driverX) < 0.08f && Mathf.Abs(mid.z - (eyeZ - 0.1f)) < 0.12f
                    && mid.y > ground + 0.18f && mid.y < Mathf.Min(guess - 0.38f, top - 0.8f) && n.y > 0.6f)
                    cushions.Add(mid.y);
                return false;
            });
        }
        if (cushions.Count == 0) return float.NaN;
        cushions.Sort();
        return cushions[Mathf.Min(cushions.Count - 1, (int)(cushions.Count * 0.6f))];
    }

    /// <summary>
    /// The driver's place in a traffic car (car-local space of <paramref name="root"/>): steering wheel, cushion and
    /// eye. Null when the car has no recognisable steering wheel. Cached per model.
    /// </summary>
    public static Layout ForTraffic(Transform root, List<MeshRenderer> renderers, Bounds local)
    {
        if (renderers.Count == 0) return null;
        int key = 17;
        for (int i = 0; i < renderers.Count; i++)
        {
            MeshFilter f = renderers[i].GetComponent<MeshFilter>();
            key = key * 31 + (f != null && f.sharedMesh != null ? f.sharedMesh.GetInstanceID() : 0);
        }
        Layout layout;
        if (cache.TryGetValue(key, out layout)) return layout;

        float ground = local.min.y, top = local.max.y;
        float frontZ = local.max.z - local.size.z * 0.19f, rearZ = local.min.z + local.size.z * 0.2f;
        SteeringWheel wheel = null;
        Matrix4x4 rootFromWorld = root.worldToLocalMatrix;
        // A named steering node first (the Tesla), else a ring of triangles.
        foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
        {
            if (!TestDriveWheelRig.Has(t.name, "steering") || TestDriveWheelRig.Has(t.name, "column")) continue;
            var points = new List<Vector3>();
            foreach (MeshFilter filter in t.GetComponentsInChildren<MeshFilter>(true))
            {
                if (filter.sharedMesh == null || !filter.sharedMesh.isReadable) continue;
                Matrix4x4 m = rootFromWorld * filter.transform.localToWorldMatrix;
                Vector3[] v = filter.sharedMesh.vertices;
                int step = Mathf.Max(1, v.Length / 4000);
                for (int i = 0; i < v.Length; i += step) points.Add(m.MultiplyPoint3x4(v[i]));
            }
            if (points.Count < 30) continue;
            Vector3 mean = Vector3.zero;
            for (int i = 0; i < points.Count; i++) mean += points[i];
            mean /= points.Count;
            Vector3 axis;
            float radius;
            Fit(points, mean, out axis, out radius);
            if (axis.z < 0f) axis = -axis;
            if (axis.z < 0.5f || Mathf.Abs(mean.x) < 0.1f || mean.y < ground + 0.45f) continue;
            wheel = new SteeringWheel { centre = mean, axis = axis, radius = radius, rim = MeasureRim(points, mean, axis) };
            break;
        }
        if (wheel == null) wheel = FindWheelIsland(root, renderers, ground, frontZ, rearZ, top, false);
        if (wheel == null)
        {
            cache[key] = null;
            return null;
        }
        layout = new Layout { wheel = wheel };
        float eyeZ = wheel.centre.z - 0.5f;
        layout.cushion = FindCushion(root, renderers, wheel.centre.x, eyeZ, ground, top);
        float eyeY = top - 0.27f;
        if (!float.IsNaN(layout.cushion)) eyeY = Mathf.Clamp(layout.cushion + 0.68f, top - 0.39f, top - 0.25f);
        layout.eye = new Vector3(wheel.centre.x, eyeY, eyeZ);
        wheel.map = null;   // the island map is only needed while building the test car
        cache[key] = layout;
        return layout;
    }
}
