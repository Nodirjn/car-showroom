using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Procedural meshes for the street dressing (<see cref="TestDriveStreetDressing"/>, <see cref="TestDriveSignalDressing"/>):
/// a mesh builder that writes transformed geometry (lathes, lofts round a rounded rectangle, swept tubes, bevelled boxes,
/// sign panels with atlas UVs, ribbons) into one vertex list, and the shapes of the props built from it (hydrant,
/// bollard, parking meter, bike rack, newspaper box, dumpster, bus shelter parts, visor). UVs are in metres (u round the
/// shape, v along it) unless a shape takes atlas rectangles. Everything is built once at load; nothing here runs per frame.
/// </summary>
public sealed class TestDriveMeshBuilder
{
    public readonly List<Vector3> Vertices = new List<Vector3>();
    public readonly List<Vector3> Normals = new List<Vector3>();
    public readonly List<Vector2> Uvs = new List<Vector2>();
    public readonly List<int> Triangles = new List<int>();
    /// <summary>Where the next shapes go (object to cell space).</summary>
    public Matrix4x4 M = Matrix4x4.identity;
    /// <summary>Segments round a lathe are multiplied by this (0.6 on the Quest).</summary>
    public float Detail = 1f;

    public int TriangleCount => Triangles.Count / 3;
    public bool Empty => Triangles.Count == 0;

    private Vector3 P(Vector3 p) => M.MultiplyPoint3x4(p);
    private Vector3 N(Vector3 n)
    {
        Vector3 w = M.MultiplyVector(n);
        return w.sqrMagnitude > 1e-12f ? w.normalized : Vector3.up;
    }

    public int Vertex(Vector3 p, Vector3 n, Vector2 uv)
    {
        Vertices.Add(P(p));
        Normals.Add(N(n));
        Uvs.Add(uv);
        return Vertices.Count - 1;
    }

    public void Tri(int a, int b, int c)
    {
        Triangles.Add(a); Triangles.Add(b); Triangles.Add(c);
    }

    /// <summary>A quad a-b-c-d (counter-clockwise seen from the front, so the face points along the cross product).</summary>
    public void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector2 ua, Vector2 ub, Vector2 uc, Vector2 ud)
    {
        Vector3 n = Vector3.Cross(b - a, d - a);
        if (n.sqrMagnitude < 1e-12f) n = Vector3.up;
        n.Normalize();
        int i = Vertex(a, n, ua), j = Vertex(b, n, ub), k = Vertex(c, n, uc), l = Vertex(d, n, ud);
        Tri(i, j, k);
        Tri(i, k, l);
    }

    public void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
    {
        float w = (b - a).magnitude, h = (d - a).magnitude;
        Quad(a, b, c, d, Vector2.zero, new Vector2(w, 0f), new Vector2(w, h), new Vector2(0f, h));
    }

    /// <summary>An axis-aligned box (local to M) centred at c.</summary>
    public void Box(Vector3 c, Vector3 size)
    {
        Vector3 h = size * 0.5f;
        Vector3 p000 = c + new Vector3(-h.x, -h.y, -h.z), p100 = c + new Vector3(h.x, -h.y, -h.z), p010 = c + new Vector3(-h.x, h.y, -h.z), p110 = c + new Vector3(h.x, h.y, -h.z);
        Vector3 p001 = c + new Vector3(-h.x, -h.y, h.z), p101 = c + new Vector3(h.x, -h.y, h.z), p011 = c + new Vector3(-h.x, h.y, h.z), p111 = c + new Vector3(h.x, h.y, h.z);
        Quad(p001, p101, p111, p011);   // +z
        Quad(p100, p000, p010, p110);   // -z
        Quad(p101, p100, p110, p111);   // +x
        Quad(p000, p001, p011, p010);   // -x
        Quad(p011, p111, p110, p010);   // +y
        Quad(p000, p100, p101, p001);   // -y
    }

    /// <summary>A box with every vertical edge rounded and the top and bottom edges chamfered by <paramref name="bevel"/>.</summary>
    public void BevelBox(Vector3 c, Vector3 size, float bevel, bool bottom = true)
    {
        bevel = Mathf.Min(bevel, Mathf.Min(size.x, Mathf.Min(size.y, size.z)) * 0.45f);
        float y0 = c.y - size.y * 0.5f, y1 = c.y + size.y * 0.5f;
        var profile = bottom
            ? new[] { new Vector2(-bevel, y0), new Vector2(0f, y0 + bevel), new Vector2(0f, y1 - bevel), new Vector2(-bevel, y1) }
            : new[] { new Vector2(0f, y0), new Vector2(0f, y1 - bevel), new Vector2(-bevel, y1) };
        RoundedLoft(new Vector2(c.x, c.z), new Vector2(size.x, size.z), bevel, profile, true, true);
    }

    /// <summary>
    /// A loft round a rounded rectangle (centre, full size, corner radius): each profile point (r, y) is a ring at
    /// offset r outwards from the rectangle's outline, at height y. Caps close the first and last rings.
    /// </summary>
    public void RoundedLoft(Vector2 centre, Vector2 size, float radius, Vector2[] profile, bool capBottom, bool capTop)
    {
        int perCorner = Detail < 0.8f ? 2 : 3;
        var core = new List<Vector2>();
        var dirs = new List<Vector2>();
        float hx = Mathf.Max(0f, size.x * 0.5f - radius), hz = Mathf.Max(0f, size.y * 0.5f - radius);
        Vector2[] corners = { new Vector2(hx, hz), new Vector2(-hx, hz), new Vector2(-hx, -hz), new Vector2(hx, -hz) };
        for (int k = 0; k < 4; k++)
            for (int i = 0; i <= perCorner; i++)
            {
                float a = (k * 90f + i * 90f / perCorner) * Mathf.Deg2Rad;
                core.Add(centre + corners[k]);
                dirs.Add(new Vector2(Mathf.Cos(a), Mathf.Sin(a)));
            }
        // Offsets are measured from the rounded outline, so the ring radius is radius + r.
        var prof = new Vector2[profile.Length];
        for (int i = 0; i < profile.Length; i++) prof[i] = new Vector2(radius + profile[i].x, profile[i].y);
        Loft(core, dirs, prof, capBottom, capTop);
    }

    /// <summary>A lathe round the local y axis: profile points (radius, y), from the bottom up.</summary>
    public void Lathe(Vector2[] profile, int segments, bool capBottom, bool capTop)
    {
        segments = Mathf.Max(5, Mathf.RoundToInt(segments * Detail));
        var core = new List<Vector2>(segments + 1);
        var dirs = new List<Vector2>(segments + 1);
        for (int i = 0; i <= segments; i++)
        {
            float a = i / (float)segments * Mathf.PI * 2f;
            core.Add(Vector2.zero);
            dirs.Add(new Vector2(Mathf.Cos(a), Mathf.Sin(a)));
        }
        Loft(core, dirs, profile, capBottom, capTop);
    }

    /// <summary>
    /// Rings p = core + dir * r at height y for every profile point; flat across profile segments (each segment its own
    /// vertices, so bevels read as crisp edges), smooth round the outline. core/dirs: a closed outline (the last point
    /// may repeat the first).
    /// </summary>
    public void Loft(List<Vector2> core, List<Vector2> dirs, Vector2[] profile, bool capBottom, bool capTop)
    {
        int n = core.Count;
        bool closedRepeat = (core[0] - core[n - 1]).sqrMagnitude < 1e-10f && (dirs[0] - dirs[n - 1]).sqrMagnitude < 1e-10f;
        int ring = closedRepeat ? n : n + 1;
        // Distance along the outline, for u.
        var u = new float[ring];
        for (int i = 1; i < ring; i++)
        {
            Vector2 a = core[(i - 1) % n] + dirs[(i - 1) % n] * profile[0].x, b = core[i % n] + dirs[i % n] * profile[0].x;
            u[i] = u[i - 1] + Mathf.Max((b - a).magnitude, 1e-4f);
        }
        float v = 0f;
        for (int s = 0; s + 1 < profile.Length; s++)
        {
            Vector2 p0 = profile[s], p1 = profile[s + 1];
            float dr = p1.x - p0.x, dy = p1.y - p0.y, len = Mathf.Sqrt(dr * dr + dy * dy);
            if (len < 1e-6f) continue;
            // Outward normal of the segment in the (r, y) plane.
            float nr = dy / len, ny = -dr / len;
            int start = Vertices.Count;
            for (int i = 0; i < ring; i++)
            {
                Vector2 c = core[i % n], d = dirs[i % n];
                Vector3 normal = new Vector3(d.x * nr, ny, d.y * nr);
                Vertex(new Vector3(c.x + d.x * p0.x, p0.y, c.y + d.y * p0.x), normal, new Vector2(u[i], v));
                Vertex(new Vector3(c.x + d.x * p1.x, p1.y, c.y + d.y * p1.x), normal, new Vector2(u[i], v + len));
            }
            for (int i = 0; i + 1 < ring; i++)
            {
                int a = start + i * 2, b = a + 1, c2 = a + 2, d2 = a + 3;
                Tri(a, b, d2);
                Tri(a, d2, c2);
            }
            v += len;
        }
        bool area = false;
        for (int i = 1; i < n && !area; i++) area = (core[i] - core[0]).sqrMagnitude > 1e-8f;
        if (capBottom && (area || profile[0].x > 1e-4f)) Cap(core, dirs, profile[0], false);
        if (capTop && (area || profile[profile.Length - 1].x > 1e-4f)) Cap(core, dirs, profile[profile.Length - 1], true);
    }

    private void Cap(List<Vector2> core, List<Vector2> dirs, Vector2 at, bool up)
    {
        int n = core.Count;
        Vector3 normal = up ? Vector3.up : Vector3.down;
        Vector2 mid = Vector2.zero;
        for (int i = 0; i < n; i++) mid += core[i];
        mid /= n;
        int centre = Vertex(new Vector3(mid.x, at.y, mid.y), normal, mid);
        int first = Vertices.Count;
        for (int i = 0; i < n; i++)
        {
            Vector2 p = core[i] + dirs[i] * at.x;
            Vertex(new Vector3(p.x, at.y, p.y), normal, p);
        }
        for (int i = 0; i < n; i++)
        {
            int a = first + i, b = first + (i + 1) % n;
            if (a == b) continue;
            if (up) Tri(centre, b, a);
            else Tri(centre, a, b);
        }
    }

    /// <summary>A tube of <paramref name="sides"/> sides along a path (rotation-minimising frames), with end caps.</summary>
    public void Tube(Vector3[] path, float radius, int sides, bool caps)
    {
        sides = Mathf.Max(4, Mathf.RoundToInt(sides * Detail));
        int count = path.Length;
        if (count < 2) return;
        Vector3 t0 = (path[1] - path[0]).normalized;
        Vector3 side = Vector3.Cross(t0, Mathf.Abs(t0.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
        var rings = new int[count];
        float v = 0f;
        for (int k = 0; k < count; k++)
        {
            Vector3 t = k == 0 ? t0 : k == count - 1 ? (path[k] - path[k - 1]).normalized : (path[k + 1] - path[k - 1]).normalized;
            side = (side - Vector3.Dot(side, t) * t).normalized;   // parallel transport
            Vector3 up = Vector3.Cross(t, side);
            if (k > 0) v += (path[k] - path[k - 1]).magnitude;
            rings[k] = Vertices.Count;
            for (int i = 0; i <= sides; i++)
            {
                float a = i / (float)sides * Mathf.PI * 2f;
                Vector3 d = side * Mathf.Cos(a) + up * Mathf.Sin(a);
                Vertex(path[k] + d * radius, d, new Vector2(i / (float)sides * radius * 6.283f, v));
            }
        }
        for (int k = 0; k + 1 < count; k++)
            for (int i = 0; i < sides; i++)
            {
                int a = rings[k] + i, b = rings[k] + i + 1, c = rings[k + 1] + i, d = rings[k + 1] + i + 1;
                Tri(a, b, d);
                Tri(a, d, c);
            }
        if (!caps) return;
        for (int end = 0; end < 2; end++)
        {
            int k = end == 0 ? 0 : count - 1;
            Vector3 t = end == 0 ? -(path[1] - path[0]).normalized : (path[count - 1] - path[count - 2]).normalized;
            int centre = Vertex(path[k], t, Vector2.zero);
            int first = Vertices.Count;
            for (int i = 0; i <= sides; i++)
            {
                Vector3 p = M.inverse.MultiplyPoint3x4(Vertices[rings[k] + i]);
                Vertex(p, t, Vector2.zero);
            }
            for (int i = 0; i < sides; i++)
                if (end == 0) Tri(centre, first + i + 1, first + i);
                else Tri(centre, first + i, first + i + 1);
        }
    }

    /// <summary>
    /// A thin sign panel (width x height x depth, centred, facing +z) with the front in atlas rectangle
    /// <paramref name="front"/> (u0, v0, u1, v1), the back in <paramref name="back"/> and the edges in <paramref name="edge"/>.
    /// </summary>
    public void SignPanel(Vector3 c, float width, float height, float depth, Vector4 front, Vector4 back, Vector4 edge)
    {
        float hx = width * 0.5f, hy = height * 0.5f, hz = depth * 0.5f;
        Vector3 a = c + new Vector3(-hx, -hy, hz), b = c + new Vector3(hx, -hy, hz), cc = c + new Vector3(hx, hy, hz), d = c + new Vector3(-hx, hy, hz);
        // The front faces +z: seen from +z, +x is on the viewer's left, so u starts at +x and the text reads.
        Quad(a, b, cc, d, new Vector2(front.z, front.y), new Vector2(front.x, front.y), new Vector2(front.x, front.w), new Vector2(front.z, front.w));
        Vector3 a2 = c + new Vector3(-hx, -hy, -hz), b2 = c + new Vector3(hx, -hy, -hz), c2 = c + new Vector3(hx, hy, -hz), d2 = c + new Vector3(-hx, hy, -hz);
        Quad(b2, a2, d2, c2, new Vector2(back.z, back.y), new Vector2(back.x, back.y), new Vector2(back.x, back.w), new Vector2(back.z, back.w));
        Vector2 e0 = new Vector2(edge.x, edge.y), e1 = new Vector2(edge.z, edge.y), e2 = new Vector2(edge.z, edge.w), e3 = new Vector2(edge.x, edge.w);
        Quad(d, cc, c2, d2, e0, e1, e2, e3);   // top
        Quad(a2, b2, b, a, e0, e1, e2, e3);    // bottom
        Quad(b2, c2, cc, b, e0, e1, e2, e3);   // +x
        Quad(a, d, d2, a2, e0, e1, e2, e3);    // -x
    }

    /// <summary>A ribbon along a polyline, <paramref name="width"/> wide across <paramref name="across"/>; both faces.</summary>
    public void Ribbon(Vector3[] path, Vector3 across, float width)
    {
        Vector3 h = across.normalized * (width * 0.5f);
        for (int face = 0; face < 2; face++)
        {
            int start = Vertices.Count;
            for (int k = 0; k < path.Length; k++)
            {
                Vector3 t = (path[Mathf.Min(k + 1, path.Length - 1)] - path[Mathf.Max(k - 1, 0)]).normalized;
                Vector3 n = Vector3.Cross(t, across).normalized;
                if (face == 1) n = -n;
                Vertex(path[k] - h, n, new Vector2(0f, k));
                Vertex(path[k] + h, n, new Vector2(1f, k));
            }
            for (int k = 0; k + 1 < path.Length; k++)
            {
                int a = start + k * 2, b = a + 1, c = a + 2, d = a + 3;
                if (face == 0) { Tri(a, c, b); Tri(b, c, d); }
                else { Tri(a, b, c); Tri(b, d, c); }
            }
        }
    }

    /// <summary>Another mesh's submesh, through M.</summary>
    public void AddMesh(Mesh mesh, int submesh, List<Vector3> v, List<Vector3> n, List<Vector2> uv, List<int> t)
    {
        mesh.GetVertices(v);
        mesh.GetNormals(n);
        mesh.GetUVs(0, uv);
        mesh.GetTriangles(t, submesh);
        int start = Vertices.Count;
        for (int i = 0; i < v.Count; i++) Vertex(v[i], i < n.Count ? n[i] : Vector3.up, i < uv.Count ? uv[i] : Vector2.zero);
        for (int i = 0; i < t.Count; i++) Triangles.Add(start + t[i]);
    }

    public Mesh ToMesh(string name)
    {
        var mesh = new Mesh { name = name };
        if (Vertices.Count > 65000) mesh.indexFormat = IndexFormat.UInt32;
        mesh.SetVertices(Vertices);
        mesh.SetNormals(Normals);
        mesh.SetUVs(0, Uvs);
        mesh.SetTriangles(Triangles, 0);
        mesh.RecalculateBounds();
        mesh.RecalculateTangents();
        return mesh;
    }

    public void Clear()
    {
        Vertices.Clear(); Normals.Clear(); Uvs.Clear(); Triangles.Clear();
        M = Matrix4x4.identity;
    }
}

/// <summary>The prop shapes, each built at the builder's current matrix (origin on the ground, +z towards the viewer).</summary>
public static class TestDriveStreetMeshes
{
    /// <summary>A fire hydrant of about 600 triangles: base flange, 0.22 m barrel, bonnet dome, top nut, two side
    /// nozzles with caps and a front pumper nozzle.</summary>
    public static void Hydrant(TestDriveMeshBuilder b)
    {
        Matrix4x4 m = b.M;
        b.Lathe(new[]
        {
            new Vector2(0.17f, 0f), new Vector2(0.17f, 0.035f), new Vector2(0.14f, 0.05f), new Vector2(0.115f, 0.07f),
            new Vector2(0.11f, 0.09f), new Vector2(0.11f, 0.52f), new Vector2(0.135f, 0.535f), new Vector2(0.135f, 0.575f),
            new Vector2(0.12f, 0.59f), new Vector2(0.1f, 0.64f), new Vector2(0.065f, 0.675f), new Vector2(0.03f, 0.69f)
        }, 16, false, true);
        // Pentagon nut on top.
        b.M = m * Matrix4x4.Translate(new Vector3(0f, 0.69f, 0f));
        b.Lathe(new[] { new Vector2(0.03f, 0f), new Vector2(0.03f, 0.04f) }, 5, false, true);
        // Two side nozzles (along x) and the pumper (along +z).
        Nozzle(b, m, new Vector3(0.1f, 0.42f, 0f), Quaternion.Euler(0f, 0f, -90f), 0.042f, 0.09f);
        Nozzle(b, m, new Vector3(-0.1f, 0.42f, 0f), Quaternion.Euler(0f, 0f, 90f), 0.042f, 0.09f);
        Nozzle(b, m, new Vector3(0f, 0.37f, 0.1f), Quaternion.Euler(90f, 0f, 0f), 0.065f, 0.085f);
        b.M = m;
    }

    private static void Nozzle(TestDriveMeshBuilder b, Matrix4x4 m, Vector3 at, Quaternion turn, float r, float length)
    {
        b.M = m * Matrix4x4.TRS(at, turn, Vector3.one);
        b.Lathe(new[] { new Vector2(r, 0f), new Vector2(r, length * 0.6f), new Vector2(r * 1.2f, length * 0.6f), new Vector2(r * 1.2f, length), new Vector2(r * 0.5f, length * 1.08f) }, 10, false, true);
    }

    /// <summary>A 0.9 m steel bollard with a domed top.</summary>
    public static void Bollard(TestDriveMeshBuilder b)
    {
        b.Lathe(new[]
        {
            new Vector2(0.115f, 0f), new Vector2(0.105f, 0.02f), new Vector2(0.1f, 0.05f), new Vector2(0.1f, 0.8f),
            new Vector2(0.085f, 0.86f), new Vector2(0.05f, 0.89f), new Vector2(0.015f, 0.9f)
        }, 12, false, true);
    }

    /// <summary>A parking meter: post and base (metal), head (dark).</summary>
    public static void MeterPost(TestDriveMeshBuilder b)
    {
        b.Lathe(new[] { new Vector2(0.08f, 0f), new Vector2(0.06f, 0.03f), new Vector2(0.035f, 0.05f), new Vector2(0.035f, 1.05f), new Vector2(0.06f, 1.08f) }, 10, false, true);
    }

    public static void MeterHead(TestDriveMeshBuilder b)
    {
        Matrix4x4 m = b.M;
        b.BevelBox(new Vector3(0f, 1.24f, 0f), new Vector3(0.22f, 0.32f, 0.15f), 0.03f);
        b.M = m * Matrix4x4.Translate(new Vector3(0f, 1.4f, 0f));
        b.Lathe(new[] { new Vector2(0.1f, 0f), new Vector2(0.085f, 0.05f), new Vector2(0.05f, 0.08f), new Vector2(0.01f, 0.09f) }, 10, false, true);
        b.M = m;
    }

    /// <summary>The meter's window, a bright dial face (sign atlas white).</summary>
    public static void MeterFace(TestDriveMeshBuilder b, Vector4 white, Vector4 back)
    {
        b.SignPanel(new Vector3(0f, 1.3f, 0.081f), 0.12f, 0.1f, 0.01f, white, white, back);
    }

    /// <summary>An inverted-U bike rack, 0.85 m tall, 0.7 m wide, in the x-y plane.</summary>
    public static void BikeRack(TestDriveMeshBuilder b)
    {
        var path = new List<Vector3>();
        float w = 0.35f, r = 0.22f, top = 0.85f;
        path.Add(new Vector3(-w, 0f, 0f));
        path.Add(new Vector3(-w, top - r, 0f));
        for (int i = 1; i < 6; i++)
        {
            float a = Mathf.PI - i / 6f * Mathf.PI * 0.5f;
            path.Add(new Vector3(-w + r + Mathf.Cos(a) * r, top - r + Mathf.Sin(a) * r, 0f));
        }
        path.Add(new Vector3(-w + r, top, 0f));
        path.Add(new Vector3(w - r, top, 0f));
        for (int i = 1; i < 6; i++)
        {
            float a = Mathf.PI * 0.5f - i / 6f * Mathf.PI * 0.5f;
            path.Add(new Vector3(w - r + Mathf.Cos(a) * r, top - r + Mathf.Sin(a) * r, 0f));
        }
        path.Add(new Vector3(w, top - r, 0f));
        path.Add(new Vector3(w, 0f, 0f));
        b.Tube(path.ToArray(), 0.027f, 8, false);
    }

    /// <summary>A newspaper vending box (body in the box's colour).</summary>
    public static void NewsBoxBody(TestDriveMeshBuilder b)
    {
        b.BevelBox(new Vector3(0f, 0.62f, 0f), new Vector3(0.45f, 0.62f, 0.4f), 0.03f);
        b.BevelBox(new Vector3(0f, 0.95f, -0.02f), new Vector3(0.47f, 0.06f, 0.44f), 0.02f);
    }

    public static void NewsBoxFrame(TestDriveMeshBuilder b)
    {
        foreach (float x in new[] { -0.18f, 0.18f })
            foreach (float z in new[] { -0.15f, 0.15f })
                b.Box(new Vector3(x, 0.155f, z), new Vector3(0.035f, 0.31f, 0.035f));
        b.Box(new Vector3(0f, 0.72f, 0.205f), new Vector3(0.34f, 0.24f, 0.012f));
        b.Box(new Vector3(0f, 0.56f, 0.21f), new Vector3(0.14f, 0.03f, 0.02f));
    }

    /// <summary>A front-loading dumpster 1.9 x 1.25 m: tapered body with a rim, two lids (one open 15 %), fork pockets.</summary>
    public static void DumpsterBody(TestDriveMeshBuilder b)
    {
        // Tapered: 0.1 m narrower all round at the bottom; a rolled rim at the top.
        b.RoundedLoft(new Vector2(0f, 0f), new Vector2(1.82f, 1.17f), 0.12f, new[]
        {
            new Vector2(-0.1f, 0.14f), new Vector2(0f, 1.12f), new Vector2(0.04f, 1.12f), new Vector2(0.04f, 1.18f), new Vector2(0f, 1.2f)
        }, true, false);
        // Fork pockets on the long sides.
        foreach (float z in new[] { -0.62f, 0.62f })
            b.Box(new Vector3(0f, 0.75f, z), new Vector3(1.6f, 0.16f, 0.12f));
    }

    public static void DumpsterLids(TestDriveMeshBuilder b)
    {
        Matrix4x4 m = b.M;
        // Hinged at the back (-z); the right lid open 15 % (about 14 degrees).
        for (int i = 0; i < 2; i++)
        {
            float x = i == 0 ? -0.47f : 0.47f;
            float open = i == 1 ? 14f : 1.5f;
            b.M = m * Matrix4x4.TRS(new Vector3(x, 1.2f, -0.62f), Quaternion.Euler(-open, 0f, 0f), Vector3.one);
            b.BevelBox(new Vector3(0f, 0.025f, 0.64f), new Vector3(0.92f, 0.05f, 1.3f), 0.015f);
        }
        b.M = m;
    }

    public static void Casters(TestDriveMeshBuilder b)
    {
        Matrix4x4 m = b.M;
        foreach (float x in new[] { -0.75f, 0.75f })
            foreach (float z in new[] { -0.45f, 0.45f })
            {
                b.M = m * Matrix4x4.TRS(new Vector3(x - 0.04f, 0.07f, z), Quaternion.Euler(0f, 0f, 90f), Vector3.one);
                b.Lathe(new[] { new Vector2(0.07f, 0f), new Vector2(0.07f, 0.06f) }, 10, true, true);
                b.M = m;
                b.Box(new Vector3(x, 0.13f, z), new Vector3(0.12f, 0.03f, 0.1f));
            }
        b.M = m;
    }

    /// <summary>A traffic signal visor: a 180-degree half tube (radius r, depth d) over a lamp, open at the bottom,
    /// both faces, from z = 0 forwards.</summary>
    public static void Visor(TestDriveMeshBuilder b, float r, float depth, int segments)
    {
        for (int face = 0; face < 2; face++)
        {
            int start = b.Vertices.Count;
            for (int i = 0; i <= segments; i++)
            {
                float a = i / (float)segments * Mathf.PI;
                Vector3 d = new Vector3(Mathf.Cos(a), Mathf.Sin(a), 0f);
                Vector3 n = face == 0 ? d : -d;
                float rr = face == 0 ? r : r - 0.004f;
                b.Vertex(d * rr, n, new Vector2(a * r, 0f));
                b.Vertex(d * rr + new Vector3(0f, 0f, depth), n, new Vector2(a * r, depth));
            }
            for (int i = 0; i < segments; i++)
            {
                int a = start + i * 2, c = a + 2;
                if (face == 0) { b.Tri(a, c, a + 1); b.Tri(c, c + 1, a + 1); }
                else { b.Tri(a, a + 1, c); b.Tri(c, a + 1, c + 1); }
            }
        }
    }

    /// <summary>A shelter post, 16-sided, 0.08 m across.</summary>
    public static void Post(TestDriveMeshBuilder b, float height, float radius, int sides)
    {
        b.Lathe(new[] { new Vector2(radius, 0f), new Vector2(radius, height) }, sides, false, true);
    }

    /// <summary>A tapered wooden pole 10.5 m tall (0.28 m at the base, 0.22 m at the top).</summary>
    public static void UtilityPole(TestDriveMeshBuilder b, int sides)
    {
        b.Lathe(new[] { new Vector2(0.14f, -0.3f), new Vector2(0.11f, 10.5f), new Vector2(0.07f, 10.56f) }, sides, false, true);
    }

    /// <summary>One cable between two points with a catenary-like sag, as two crossed ribbons.</summary>
    public static void Cable(TestDriveMeshBuilder b, Vector3 a, Vector3 c, float sag, float width, int segments)
    {
        var path = new Vector3[segments + 1];
        for (int i = 0; i <= segments; i++)
        {
            float t = i / (float)segments;
            float cosh = (float)System.Math.Cosh((t - 0.5) * 1.6);
            float drop = sag * (float)((System.Math.Cosh(0.8) - cosh) / (System.Math.Cosh(0.8) - 1.0));
            path[i] = Vector3.Lerp(a, c, t) - Vector3.up * drop;
        }
        Vector3 along = (c - a);
        along.y = 0f;
        Vector3 across = Vector3.Cross(along.sqrMagnitude > 1e-6f ? along.normalized : Vector3.forward, Vector3.up);
        b.Ribbon(path, across, width);
        b.Ribbon(path, Vector3.up, width);
    }
}
