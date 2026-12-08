using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The surface behind the steering wheel where a car's instrument cluster sits. It used to carry a synthetic
/// "PRND / speed" panel; the cars now show their own instruments (<see cref="TestDriveInstruments"/>), so
/// <see cref="Create"/> builds nothing and only the search is kept: rays from the driver's eye past the top of the
/// steering wheel onto the cabin's triangles, taking the first surface past the wheel that faces the eye.
/// </summary>
public static class TestDriveCluster
{
    /// <summary>Where the rays landed: car-space point, normal toward the eye, and the renderer, sub-mesh and UV of
    /// the nearest triangle (so a part built there can reuse the dash's material and palette colour).</summary>
    public struct DashSurface
    {
        public Vector3 Point;
        public Vector3 Normal;
        public Vector3 Eye;
        public MeshRenderer Renderer;
        public int SubMesh;
        public Vector2 Uv;
    }

    /// <summary>Kept for the builder's call site: the synthetic cluster panel is gone, nothing is created.</summary>
    public static Object Create(Transform root, TestDriveVehicle vehicle, List<MeshRenderer> bodyRenderers) => null;

    /// <summary>
    /// Casts from the eye toward hub + column * 0.18 + up * (0.07 .. 0.16) and keeps the best surface that faces the
    /// eye and lies past the wheel. False when the car has no wheel or eye, or nothing suitable was hit.
    /// </summary>
    public static bool FindDashSurface(Transform root, TestDriveVehicle vehicle, List<MeshRenderer> bodyRenderers, out DashSurface surface)
    {
        surface = default;
        if (vehicle == null || vehicle.SteeringPivot == null || vehicle.EyeAnchor == null || bodyRenderers == null) return false;
        Vector3 eye = vehicle.EyeAnchor.localPosition;
        Vector3 hub = vehicle.SteeringPivot.localPosition;
        Vector3 column = vehicle.SteeringPivot.localRotation * Vector3.forward;
        Matrix4x4 rootFromWorld = root.worldToLocalMatrix;

        float[] lifts = { 0.07f, 0.1f, 0.13f, 0.16f };
        float bestScore = float.MinValue;
        for (int k = 0; k < lifts.Length; k++)
        {
            Vector3 target = hub + column * 0.18f + Vector3.up * lifts[k];
            Vector3 direction = (target - eye).normalized;
            float reach = (target - eye).magnitude;
            var ray = new Ray(eye, direction);
            float best = reach + 0.4f;
            Vector3 normal = Vector3.zero;
            MeshRenderer owner = null;
            for (int r = 0; r < bodyRenderers.Count; r++)
            {
                MeshRenderer renderer = bodyRenderers[r];
                if (renderer == null || renderer.transform.IsChildOf(vehicle.SteeringPivot)) continue;
                MeshFilter filter = renderer.GetComponent<MeshFilter>();
                if (filter == null || filter.sharedMesh == null) continue;
                Matrix4x4 toCar = rootFromWorld * renderer.transform.localToWorldMatrix;
                Bounds box = TestDriveWheelRig.CarBox(toCar, filter.sharedMesh.bounds);
                if (!box.IntersectRay(ray)) continue;
                float before = best;
                if (TestDriveMeshCut.Raycast(filter.sharedMesh, toCar, ray, 0.3f, ref best, ref normal) && best < before) owner = renderer;
            }
            if (owner == null) continue;
            float facing = Mathf.Abs(Vector3.Dot(normal, direction));
            if (facing < 0.35f || best < reach - 0.12f) continue;
            float score = facing + best * 0.5f;
            if (score > bestScore)
            {
                bestScore = score;
                surface.Point = eye + direction * best;
                surface.Normal = (Vector3.Dot(normal, direction) > 0f ? -normal : normal).normalized;
                surface.Renderer = owner;
            }
        }
        if (bestScore == float.MinValue) return false;
        surface.Eye = eye;
        NearestTriangle(root, ref surface);
        return true;
    }

    /// <summary>
    /// The cabin's triangles in car space, read once, for many visibility rays at build time (a part placed on the dash
    /// checks what the eye sees of it). Readable meshes only; both faces count.
    /// </summary>
    public sealed class Occluders
    {
        private readonly List<Vector3[]> vertices = new List<Vector3[]>();
        private readonly List<int[]> triangles = new List<int[]>();
        private readonly List<Bounds> boxes = new List<Bounds>();

        /// <param name="skipUnder">Renderers under this transform are left out (the steering wheel), unless listed in
        /// <paramref name="extra"/>.</param>
        public Occluders(Transform root, List<MeshRenderer> renderers, Transform skipUnder, MeshRenderer[] extra)
        {
            Matrix4x4 rootFromWorld = root.worldToLocalMatrix;
            int count = renderers != null ? renderers.Count : 0;
            int total = count + (extra != null ? extra.Length : 0);
            for (int r = 0; r < total; r++)
            {
                MeshRenderer renderer = r < count ? renderers[r] : extra[r - count];
                if (renderer == null) continue;
                if (r < count && skipUnder != null && renderer.transform.IsChildOf(skipUnder)) continue;
                MeshFilter filter = renderer.GetComponent<MeshFilter>();
                Mesh mesh = filter != null ? filter.sharedMesh : null;
                if (mesh == null || !mesh.isReadable) continue;
                Matrix4x4 toCar = rootFromWorld * renderer.transform.localToWorldMatrix;
                Vector3[] v = mesh.vertices;
                for (int i = 0; i < v.Length; i++) v[i] = toCar.MultiplyPoint3x4(v[i]);
                vertices.Add(v);
                triangles.Add(mesh.triangles);
                boxes.Add(TestDriveWheelRig.CarBox(toCar, mesh.bounds));
            }
        }

        /// <summary>True when a triangle lies on the segment more than 20 cm from <paramref name="from"/> and more than
        /// 4 mm short of <paramref name="to"/>.</summary>
        public bool Blocked(Vector3 from, Vector3 to)
        {
            Vector3 d = to - from;
            float reach = d.magnitude;
            if (reach < 0.25f) return false;
            d /= reach;
            var ray = new Ray(from, d);
            float near = 0.2f, far = reach - 0.004f;
            for (int m = 0; m < vertices.Count; m++)
            {
                if (!boxes[m].IntersectRay(ray)) continue;
                Vector3[] v = vertices[m];
                int[] t = triangles[m];
                for (int i = 0; i + 2 < t.Length; i += 3)
                {
                    // Moller-Trumbore, both faces.
                    Vector3 a = v[t[i]], e1 = v[t[i + 1]] - a, e2 = v[t[i + 2]] - a;
                    Vector3 p = Vector3.Cross(d, e2);
                    float det = Vector3.Dot(e1, p);
                    if (det > -1e-9f && det < 1e-9f) continue;
                    float inv = 1f / det;
                    Vector3 s = from - a;
                    float u = Vector3.Dot(s, p) * inv;
                    if (u < 0f || u > 1f) continue;
                    Vector3 q = Vector3.Cross(s, e1);
                    float w = Vector3.Dot(d, q) * inv;
                    if (w < 0f || u + w > 1f) continue;
                    float dist = Vector3.Dot(e2, q) * inv;
                    if (dist > near && dist < far) return true;
                }
            }
            return false;
        }
    }

    /// <summary>Sub-mesh and UV of the triangle nearest the hit point (centroid distance, facing the same way).</summary>
    private static void NearestTriangle(Transform root, ref DashSurface surface)
    {
        surface.SubMesh = 0;
        surface.Uv = Vector2.zero;
        MeshFilter filter = surface.Renderer != null ? surface.Renderer.GetComponent<MeshFilter>() : null;
        Mesh mesh = filter != null ? filter.sharedMesh : null;
        if (mesh == null || !mesh.isReadable) return;
        Vector3[] vertices = mesh.vertices;
        Vector2[] uvs = mesh.uv;
        if (uvs == null || uvs.Length != vertices.Length) return;
        Matrix4x4 toCar = root.worldToLocalMatrix * surface.Renderer.transform.localToWorldMatrix;
        float bestDistance = float.MaxValue;
        for (int s = 0; s < mesh.subMeshCount; s++)
        {
            if (mesh.GetTopology(s) != MeshTopology.Triangles) continue;
            int[] tris = mesh.GetTriangles(s);
            for (int t = 0; t + 2 < tris.Length; t += 3)
            {
                Vector3 a = toCar.MultiplyPoint3x4(vertices[tris[t]]);
                Vector3 b = toCar.MultiplyPoint3x4(vertices[tris[t + 1]]);
                Vector3 c = toCar.MultiplyPoint3x4(vertices[tris[t + 2]]);
                Vector3 centre = (a + b + c) / 3f;
                float d = (centre - surface.Point).sqrMagnitude;
                if (d >= bestDistance) continue;
                Vector3 n = Vector3.Cross(b - a, c - a);
                if (n.sqrMagnitude < 1e-12f || Mathf.Abs(Vector3.Dot(n.normalized, surface.Normal)) < 0.5f) continue;
                bestDistance = d;
                surface.SubMesh = s;
                surface.Uv = (uvs[tris[t]] + uvs[tris[t + 1]] + uvs[tris[t + 2]]) / 3f;
            }
        }
    }
}
