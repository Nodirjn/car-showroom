using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;

/// <summary>
/// Facade detail for every building of the test drive city (called by <see cref="TestDriveCityBuildings"/> from
/// <see cref="TestDriveCity.PreBatch"/>): the scene's eighteen buildings ('Facade Mass' under 'Exterior Environment',
/// built into one world-space root 'Facade Kit' under the city root) and the generated blocks (built under each
/// building); TestDriveCity's own static batching takes both along right after.
/// Per window ('Upper Floor Window', read through renderer.bounds and the building's frame, so static-batched scene
/// windows work too):
/// - a stone sill under it, a head over it (when the building has no 'Window Head' of its own) and, on a PC, jambs
///   either side so the glass reads 8 cm recessed;
/// - the pane itself rebuilt with its exact room data for TestDriveWindow.shader (width, height, seed, office flag in
///   uv2, its right in the tangent) and the original renderer switched off (a generated window also loses its mesh,
///   so it is not batched for nothing). Curtain-wall panes of the office towers get no sill, head or jambs.
/// Per building: a two-step stone cornice, the solid 'Roof Parapet' slab replaced by a ring wall in the facade's own
/// finish with a stone coping (the slab's collider stays), a gravel roof membrane (Roof_Gravel), AC units, a stair
/// overrun, a water tank on tall buildings and antenna masts, seeded by the building's position and kept clear of
/// the plant already on the roof (whose floating units get supports). Balconies on generated non-office blocks (40 %),
/// every other bay from the third storey: a slab with a glass railing on a PC, three rails on the Quest.
/// All pieces of a building are merged into one mesh per material (3-6 renderers per building), hidden faces left out.
/// No colliders, nothing at ground-floor level (TestDriveShopInteriors opens the shops there), no shadow casters and no
/// jambs on the Quest path.
/// </summary>
public static class TestDriveFacadeKit
{
    public const string KitRootName = "Facade Kit";
    private const string WindowName = TestDriveCityBuildings.WindowName;

    public static double LastMs { get; private set; }
    public static int Buildings { get; private set; }
    public static int Panes { get; private set; }
    public static int Balconies { get; private set; }
    public static int Renderers { get; private set; }
    public static long Triangles { get; private set; }

    private static Material trim, gravel, metal, glass, window;
    private static bool quest;
    private static int sills, heads, jambs, units, overruns, tanks, masts, supports, underSkin;
    private static readonly Dictionary<string, long> trianglesByMaterial = new Dictionary<string, long>();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        trim = gravel = metal = glass = window = null;
        LastMs = 0;
        Buildings = Panes = Balconies = Renderers = 0;
        Triangles = 0;
        trianglesByMaterial.Clear();
    }

    // ------------------------------------------------------------------ geometry

    private const int PX = 1, NX = 2, PY = 4, NY = 8, PZ = 16, NZ = 32, All = 63;

    /// <summary>Vertices of one material of one building.</summary>
    private sealed class Part
    {
        public readonly List<Vector3> v = new List<Vector3>();
        public readonly List<Vector3> n = new List<Vector3>();
        public readonly List<Vector2> uv = new List<Vector2>();
        public readonly List<Vector4> t;
        public readonly List<Vector4> pane;
        public readonly List<int> tri = new List<int>();
        public Part(bool panes)
        {
            if (!panes) return;
            t = new List<Vector4>();
            pane = new List<Vector4>();
        }
    }

    /// <summary>The pieces of one building, by material, and the frame they are written in.</summary>
    private sealed class Kit
    {
        public Matrix4x4 toOut;   // building space to the mesh's space
        public readonly Dictionary<Material, Part> parts = new Dictionary<Material, Part>();
        public Part Of(Material m, bool panes = false)
        {
            if (!parts.TryGetValue(m, out Part p)) parts[m] = p = new Part(panes);
            return p;
        }
    }

    /// <summary>A quad facing <paramref name="n"/> (building space): u along <paramref name="u"/>, v along cross(u, n),
    /// clockwise from the front as Unity wants it.</summary>
    private static void Face(Part p, Matrix4x4 m, Vector3 c, Vector3 n, Vector3 u, float hu, float hv, Vector4 data)
    {
        Vector3 v = Vector3.Cross(u, n);
        int k = p.v.Count;
        p.v.Add(m.MultiplyPoint3x4(c - u * hu - v * hv));
        p.v.Add(m.MultiplyPoint3x4(c - u * hu + v * hv));
        p.v.Add(m.MultiplyPoint3x4(c + u * hu + v * hv));
        p.v.Add(m.MultiplyPoint3x4(c + u * hu - v * hv));
        Vector3 nw = m.MultiplyVector(n).normalized;
        for (int i = 0; i < 4; i++) p.n.Add(nw);
        p.uv.Add(new Vector2(0f, 0f));
        p.uv.Add(new Vector2(0f, 1f));
        p.uv.Add(new Vector2(1f, 1f));
        p.uv.Add(new Vector2(1f, 0f));
        if (p.t != null)
        {
            Vector3 uw = m.MultiplyVector(u).normalized;
            for (int i = 0; i < 4; i++)
            {
                p.t.Add(new Vector4(uw.x, uw.y, uw.z, 1f));
                p.pane.Add(data);
            }
        }
        p.tri.Add(k); p.tri.Add(k + 1); p.tri.Add(k + 2);
        p.tri.Add(k); p.tri.Add(k + 2); p.tri.Add(k + 3);
    }

    /// <summary>An axis-aligned box in building space; <paramref name="faces"/> picks the sides drawn (PX..NZ).</summary>
    private static void Box(Part p, Matrix4x4 m, Vector3 c, Vector3 size, int faces = All)
    {
        Vector3 h = size * 0.5f;
        if (h.x <= 0f || h.y <= 0f || h.z <= 0f) return;
        Vector4 edge = new Vector4(0.05f, 0.05f, 0f, 0f);
        if ((faces & PX) != 0) Face(p, m, c + new Vector3(h.x, 0f, 0f), Vector3.right, Vector3.forward, h.z, h.y, edge);
        if ((faces & NX) != 0) Face(p, m, c - new Vector3(h.x, 0f, 0f), Vector3.left, Vector3.back, h.z, h.y, edge);
        if ((faces & PZ) != 0) Face(p, m, c + new Vector3(0f, 0f, h.z), Vector3.forward, Vector3.left, h.x, h.y, edge);
        if ((faces & NZ) != 0) Face(p, m, c - new Vector3(0f, 0f, h.z), Vector3.back, Vector3.right, h.x, h.y, edge);
        if ((faces & PY) != 0) Face(p, m, c + new Vector3(0f, h.y, 0f), Vector3.up, Vector3.right, h.x, h.z, edge);
        if ((faces & NY) != 0) Face(p, m, c - new Vector3(0f, h.y, 0f), Vector3.down, Vector3.right, h.x, h.z, edge);
    }

    /// <summary>An upright cylinder standing on <paramref name="bottom"/>: side and top, no bottom.</summary>
    private static void Cylinder(Part p, Matrix4x4 m, Vector3 bottom, float radius, float height, int segments)
    {
        int k = p.v.Count;
        for (int i = 0; i <= segments; i++)
        {
            float a = i * Mathf.PI * 2f / segments;
            var dir = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
            Vector3 nw = m.MultiplyVector(dir).normalized;
            p.v.Add(m.MultiplyPoint3x4(bottom + dir * radius));
            p.v.Add(m.MultiplyPoint3x4(bottom + dir * radius + Vector3.up * height));
            p.n.Add(nw); p.n.Add(nw);
            p.uv.Add(new Vector2(i / (float)segments, 0f)); p.uv.Add(new Vector2(i / (float)segments, 1f));
        }
        for (int i = 0; i < segments; i++)
        {
            int b0 = k + i * 2, t0 = b0 + 1, b1 = b0 + 2, t1 = b0 + 3;
            p.tri.Add(b0); p.tri.Add(t0); p.tri.Add(t1);
            p.tri.Add(b0); p.tri.Add(t1); p.tri.Add(b1);
        }
        int c = p.v.Count;
        Vector3 up = m.MultiplyVector(Vector3.up).normalized;
        p.v.Add(m.MultiplyPoint3x4(bottom + Vector3.up * height)); p.n.Add(up); p.uv.Add(new Vector2(0.5f, 0.5f));
        for (int i = 0; i <= segments; i++)
        {
            float a = i * Mathf.PI * 2f / segments;
            p.v.Add(m.MultiplyPoint3x4(bottom + new Vector3(Mathf.Cos(a) * radius, height, Mathf.Sin(a) * radius)));
            p.n.Add(up);
            p.uv.Add(new Vector2(0.5f + 0.5f * Mathf.Cos(a), 0.5f + 0.5f * Mathf.Sin(a)));
        }
        for (int i = 0; i < segments; i++)
        {
            p.tri.Add(c); p.tri.Add(c + 2 + i); p.tri.Add(c + 1 + i);
        }
    }

    private static int Bit(Vector3 dir)
    {
        if (dir.x > 0.5f) return PX;
        if (dir.x < -0.5f) return NX;
        if (dir.z > 0.5f) return PZ;
        if (dir.z < -0.5f) return NZ;
        return dir.y > 0f ? PY : NY;
    }

    /// <summary>A size given along a facade (along it, up, out of it) as building-space x, y, z.</summary>
    private static Vector3 Size(Vector3 n, float along, float up, float outward) =>
        Mathf.Abs(n.x) > 0.5f ? new Vector3(outward, up, along) : new Vector3(along, up, outward);

    // ------------------------------------------------------------------ materials

    private static Material Lit(string name, Color colour, float metallic, float smoothness)
    {
        Shader s = Shader.Find("Universal Render Pipeline/Lit");
        if (s == null) return null;
        var m = new Material(s) { name = name, enableInstancing = true };
        m.SetColor("_BaseColor", colour);
        m.SetFloat("_Metallic", metallic);
        m.SetFloat("_Smoothness", smoothness);
        return m;
    }

    private static Material Load(string path, string fallbackName, Color fallback, float metallic, float smoothness)
    {
        Material m = Resources.Load<Material>(path);
        return m != null ? m : Lit(fallbackName, fallback, metallic, smoothness);
    }

    private static void Materials()
    {
        if (trim == null) trim = Load(TestDriveCityLook.Folder + "Trim_Stone", "Kit Trim (fallback)", new Color(0.62f, 0.6f, 0.56f), 0f, 0.25f);
        if (gravel == null) gravel = Load(TestDriveCityBuildings.Folder + "Roof_Gravel", "Kit Roof (fallback)", new Color(0.42f, 0.41f, 0.4f), 0f, 0.1f);
        // The street's own galvanised metal (the canopies' and poles'), so the plant joins their batches; else a Lit
        // (0.55, 0.56, 0.58), metallic 0.6.
        if (metal == null)
        {
            GameObject canopy = GameObject.Find("Street Side Canopy");
            Renderer r = canopy != null ? canopy.GetComponent<Renderer>() : null;
            if (r != null && r.sharedMaterial != null && r.sharedMaterials.Length == 1) metal = r.sharedMaterial;
            else metal = Lit("Kit Metal", new Color(0.55f, 0.56f, 0.58f), 0.6f, 0.45f);
        }
        if (glass == null) glass = Resources.Load<Material>(TestDriveCityBuildings.Folder + "Balcony_Glass");
        if (window == null) window = TestDriveCityBuildings.WindowMaterial();
    }

    // ------------------------------------------------------------------ entry

    /// <summary>Decorates the scene's buildings (once) and the generated ones under <paramref name="root"/>.</summary>
    public static void Decorate(Transform root)
    {
        var clock = Stopwatch.StartNew();
        quest = TestDriveCity.IsQuest;
        Materials();
        sills = heads = jambs = units = overruns = tanks = masts = supports = underSkin = 0;
        int sceneBuildings = 0, newBuildings = 0;
        int panesBefore = Panes, renderersBefore = Renderers;

        // The scene's buildings, into one world-space root 'Facade Kit'. It goes under the city root, so TestDriveCity's
        // static batching (right after this) merges it with the new blocks' pieces of the same materials (a root of its
        // own cost about eight more batches); without a city root it is static-batched here.
        GameObject exterior = GameObject.Find("Exterior Environment");
        if (exterior != null && GameObject.Find(KitRootName) == null)
        {
            var kitRoot = new GameObject(KitRootName).transform;
            if (root != null) kitRoot.SetParent(root, false);
            foreach (Transform mass in exterior.GetComponentsInChildren<Transform>(false))
            {
                if (mass.name != "Facade Mass" || mass.parent == null) continue;
                if (root != null && mass.IsChildOf(root)) continue;
                Transform b = mass.parent;
                string kind = b.name.Contains("Office") ? "office" : "scene";
                try
                {
                    if (Building(b, mass, kind, false, kitRoot, b.localToWorldMatrix)) sceneBuildings++;
                }
                catch (System.Exception e) { Debug.LogException(e); }
            }
            if (root == null)
            {
                var statics = new List<GameObject>();
                foreach (MeshRenderer r in kitRoot.GetComponentsInChildren<MeshRenderer>()) statics.Add(r.gameObject);
                if (statics.Count > 0) StaticBatchingUtility.Combine(statics.ToArray(), kitRoot.gameObject);
            }
        }

        // The generated blocks: built under each building; TestDriveCity batches them right after this.
        if (root != null)
        {
            foreach (Transform mass in root.GetComponentsInChildren<Transform>(true))
            {
                if (mass.name != "Facade Mass" || mass.parent == null) continue;
                Transform b = mass.parent;
                if (!TestDriveCity.BuildingKinds.TryGetValue(b, out string kind)) continue;
                try
                {
                    if (Building(b, mass, kind, true, b, Matrix4x4.identity)) newBuildings++;
                }
                catch (System.Exception e) { Debug.LogException(e); }
            }
        }
        clock.Stop();
        LastMs = clock.Elapsed.TotalMilliseconds;
        Buildings += sceneBuildings + newBuildings;
        var byMaterial = new System.Text.StringBuilder();
        foreach (KeyValuePair<string, long> pair in trianglesByMaterial)
            byMaterial.Append(byMaterial.Length > 0 ? ", " : "").Append(pair.Key).Append(' ').Append(pair.Value);
        Debug.Log("[Test Drive] Facade kit (" + (quest ? "Quest" : "PC") + "): " + sceneBuildings + " scene and " + newBuildings + " new buildings, "
                  + (Panes - panesBefore) + " panes rebuilt (" + underSkin + " under kit facades left to the kit), " + sills + " sills, " + heads + " heads, " + jambs + " jambs, " + Balconies + " balconies, "
                  + units + " AC units, " + overruns + " overruns, " + tanks + " tanks, " + masts + " masts, " + supports + " supports; "
                  + (Renderers - renderersBefore) + " renderers, " + Triangles + " triangles (" + byMaterial + "), " + LastMs.ToString("0") + " ms.");
    }

    // ------------------------------------------------------------------ one building

    private struct Pane
    {
        public Renderer renderer;
        public Vector3 centre;    // building space
        public Vector3 size;      // building space
        public Vector3 n;         // outward, building space
        public float width, height, thickness, wall;   // wall: the facade plane's offset along n
    }

    private static bool Building(Transform b, Transform mass, string kind, bool generated, Transform parent, Matrix4x4 toOut)
    {
        Renderer massRenderer = mass.GetComponent<Renderer>();
        Material wall = massRenderer != null ? massRenderer.sharedMaterial : null;
        if (wall == null) wall = trim;
        Vector3 mc = mass.localPosition, ms = mass.localScale;
        if (Quaternion.Angle(mass.localRotation, Quaternion.identity) > 0.5f) return false;   // only upright, unrotated masses
        float width = ms.x, depth = ms.z, top = mc.y + ms.y * 0.5f;
        if (width < 4f || depth < 4f || top < 3f) return false;
        Matrix4x4 toLocal = b.worldToLocalMatrix;
        // Kit facade modules on the street face (TestDriveKitFacades): no sills, heads, jambs, balconies or cornice
        // there, and the parapet ring loses its front segment (the kit crown and its backing replace it).
        TestDriveKitFacades.Skinned.TryGetValue(b, out TestDriveKitFacades.Skin skin);
        var kit = new Kit { toOut = toOut };
        Vector3 wp = b.position;
        var random = new System.Random(Hash(Mathf.RoundToInt(wp.x * 10f), Mathf.RoundToInt(wp.z * 10f), 7));

        // ---- windows
        var panes = new List<Pane>();
        bool ownHeads = false;
        var roofItems = new List<Rect>();
        var floating = new List<Transform>();
        foreach (Transform child in b)
        {
            string name = child.name;
            if (name == "Window Head") ownHeads = true;
            else if (name == "Roof Mechanical Screen" || name == "Rooftop Air Handling Unit") floating.Add(child);
            if (name != WindowName) continue;
            Renderer r = child.GetComponent<Renderer>();
            if (r == null || !r.enabled || !child.gameObject.activeInHierarchy) continue;
            Bounds world = r.bounds;
            if (world.size.sqrMagnitude < 1e-6f) continue;
            Vector3 min = Vector3.positiveInfinity, max = Vector3.negativeInfinity;
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = world.center + Vector3.Scale(world.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                Vector3 local = toLocal.MultiplyPoint3x4(corner);
                min = Vector3.Min(min, local);
                max = Vector3.Max(max, local);
            }
            Vector3 c = (min + max) * 0.5f, s = max - min;
            var pane = new Pane { renderer = r, centre = c, size = s };
            if (s.z <= s.x)
            {
                pane.n = new Vector3(0f, 0f, c.z >= mc.z ? 1f : -1f);
                pane.width = s.x; pane.thickness = s.z;
                pane.wall = (c.z >= mc.z ? mc.z + depth * 0.5f : -(mc.z - depth * 0.5f));
            }
            else
            {
                pane.n = new Vector3(c.x >= mc.x ? 1f : -1f, 0f, 0f);
                pane.width = s.z; pane.thickness = s.x;
                pane.wall = (c.x >= mc.x ? mc.x + width * 0.5f : -(mc.x - width * 0.5f));
            }
            pane.height = s.y;
            if (pane.thickness > 0.4f || pane.width < 0.3f || pane.height < 0.3f) continue;   // not a pane
            panes.Add(pane);
        }

        Part trimPart = kit.Of(trim), metalPart = kit.Of(metal), wallPart = kit.Of(wall);
        Part panePart = window != null ? kit.Of(window, true) : null;
        Matrix4x4 m = kit.toOut;
        int floorsFromRows = 1;
        var rows = new SortedSet<int>();
        foreach (Pane p in panes) rows.Add(Mathf.RoundToInt(p.centre.y * 10f));
        floorsFromRows += rows.Count;
        float buildingFlag = kind == "office" ? 0.5f : 0f;

        foreach (Pane p in panes)
        {
            Vector3 n = p.n, u = Vector3.Cross(n, Vector3.up);
            float glassFace = Vector3.Dot(p.centre, n) + p.thickness * 0.5f - p.wall;   // glass in front of the wall (~0.085)
            Vector3 onWall = p.centre - n * (Vector3.Dot(p.centre, n) - p.wall);
            bool curtain = p.height > 2.2f;
            float bottom = p.centre.y - p.height * 0.5f, topY = p.centre.y + p.height * 0.5f;
            bool skinnedFace = skin != null && n.z > 0.5f && p.centre.y > skin.y0 - 0.1f;
            // Under the kit skin: the kit draws its own panes there (no second pane, no sill, head or jambs).
            if (skinnedFace) { underSkin++; continue; }

            // The pane, rebuilt with its room data: front and the four thin sides (the back is in the wall).
            if (panePart != null)
            {
                Vector3 worldCentre = (generated ? b.localToWorldMatrix : toOut).MultiplyPoint3x4(p.centre);
                float seed = Seed(worldCentre);
                var data = new Vector4(p.width, p.height, seed, curtain ? 1f : buildingFlag);
                Vector3 front = p.centre + n * (p.thickness * 0.5f);
                Face(panePart, m, front, n, u, p.width * 0.5f, p.height * 0.5f, data);
                Box(panePart, m, p.centre, p.size, All & ~Bit(-n) & ~Bit(n));
                Panes++;
            }
            if (curtain || skinnedFace) continue;

            // Sill: 6 cm thick, 5 cm wider than the window each side, from 4 cm inside the wall to 14 cm in front of
            // the glass (TestDriveCity's glass stands 8.5 cm proud of the wall, so the sill is 0.265 m deep).
            float sillOut = glassFace + 0.14f, sillIn = -0.04f;
            Box(trimPart, m, onWall + n * ((sillOut + sillIn) * 0.5f) + Vector3.up * (bottom - 0.03f - p.centre.y),
                Size(n, p.width + 0.10f, 0.06f, sillOut - sillIn), All & ~Bit(-n));
            sills++;
            // Head and jambs: 12 cm deep, their faces 8 cm in front of the glass.
            float frameMid = glassFace + 0.02f;
            if (!ownHeads)
            {
                Box(trimPart, m, onWall + n * frameMid + Vector3.up * (topY + 0.03f - p.centre.y), Size(n, p.width + 0.10f, 0.10f, 0.12f), All & ~Bit(-n));
                heads++;
            }
            if (!quest)
            {
                float jambTop = ownHeads ? topY + 0.02f : topY - 0.02f;
                float jambHeight = jambTop - bottom;
                foreach (float side in new[] { -1f, 1f })
                {
                    Box(trimPart, m, onWall + n * frameMid + u * (side * p.width * 0.5f) + Vector3.up * (bottom + jambHeight * 0.5f - p.centre.y),
                        Size(n, 0.10f, jambHeight, 0.12f), All & ~Bit(-n) & ~PY & ~NY);
                    jambs++;
                }
            }
        }

        // ---- cornice, parapet, coping, roof
        if (skin == null)
        {
            Box(trimPart, m, new Vector3(mc.x, top - 0.11f, mc.z), new Vector3(width + 0.7f, 0.22f, depth + 0.7f));
            Box(trimPart, m, new Vector3(mc.x, top - 0.37f, mc.z), new Vector3(width + 0.35f, 0.30f, depth + 0.35f), All & ~PY);
        }
        Transform parapet = b.Find("Roof Parapet");
        if (parapet != null && parapet.GetComponent<Renderer>() != null) parapet.GetComponent<Renderer>().enabled = false;   // its collider stays
        const float ring = 0.25f;
        float ringHigh = skin != null ? Mathf.Max(0.3f, skin.parapet - 0.03f) : 0.9f;
        float ringY = top + ringHigh * 0.5f;
        if (skin == null) Box(wallPart, m, new Vector3(mc.x, ringY, mc.z + depth * 0.5f - ring * 0.5f), new Vector3(width, ringHigh, ring), All & ~NY);
        Box(wallPart, m, new Vector3(mc.x, ringY, mc.z - depth * 0.5f + ring * 0.5f), new Vector3(width, ringHigh, ring), All & ~NY);
        Box(wallPart, m, new Vector3(mc.x + width * 0.5f - ring * 0.5f, ringY, mc.z), new Vector3(ring, ringHigh, depth - 2f * ring), All & ~NY & ~PZ & ~NZ);
        Box(wallPart, m, new Vector3(mc.x - width * 0.5f + ring * 0.5f, ringY, mc.z), new Vector3(ring, ringHigh, depth - 2f * ring), All & ~NY & ~PZ & ~NZ);
        float copeY = top + ringHigh + 0.03f, cope = ring + 0.08f;
        if (skin == null) Box(trimPart, m, new Vector3(mc.x, copeY, mc.z + depth * 0.5f - ring * 0.5f), new Vector3(width + 0.08f, 0.06f, cope), All & ~NY);
        Box(trimPart, m, new Vector3(mc.x, copeY, mc.z - depth * 0.5f + ring * 0.5f), new Vector3(width + 0.08f, 0.06f, cope), All & ~NY);
        Box(trimPart, m, new Vector3(mc.x + width * 0.5f - ring * 0.5f, copeY, mc.z), new Vector3(cope, 0.06f, depth - 2f * ring - 0.08f), All & ~NY & ~PZ & ~NZ);
        Box(trimPart, m, new Vector3(mc.x - width * 0.5f + ring * 0.5f, copeY, mc.z), new Vector3(cope, 0.06f, depth - 2f * ring - 0.08f), All & ~NY & ~PZ & ~NZ);
        float roofY = top + 0.04f;
        Box(kit.Of(gravel), m, new Vector3(mc.x, top + 0.02f, mc.z), new Vector3(width - 2f * ring, 0.04f, depth - 2f * ring), PY);

        // ---- plant already on the roof: generated screens come down onto it; the scene's (static-batched) units get
        // supports under them.
        foreach (Transform item in floating)
        {
            Vector3 p = item.localPosition, s = item.localScale;
            roofItems.Add(new Rect(p.x - s.x * 0.5f - 0.3f, p.z - s.z * 0.5f - 0.3f, s.x + 0.6f, s.z + 0.6f));
            float bottomY = p.y - s.y * 0.5f;
            if (bottomY <= roofY + 0.01f) continue;
            if (generated)
            {
                item.localPosition = new Vector3(p.x, roofY + s.y * 0.5f, p.z);
                continue;
            }
            if (item.name == "Roof Mechanical Screen")
            {
                Renderer sr = item.GetComponent<Renderer>();
                Material screen = sr != null && sr.sharedMaterial != null ? sr.sharedMaterial : wall;
                Box(kit.Of(screen), m, new Vector3(p.x, (roofY + bottomY) * 0.5f, p.z), new Vector3(s.x, bottomY - roofY, s.z), All & ~PY & ~NY);
            }
            else
            {
                foreach (float side in new[] { -1f, 1f })
                    Box(metalPart, m, new Vector3(p.x + side * (s.x * 0.5f - 0.15f), (roofY + bottomY) * 0.5f, p.z), new Vector3(0.12f, bottomY - roofY, s.z * 0.9f), All & ~PY & ~NY);
            }
            supports++;
        }

        // ---- new rooftop items, seeded by the building's position
        var inner = new Rect(mc.x - width * 0.5f + 0.8f, mc.z - depth * 0.5f + 0.8f, width - 1.6f, depth - 1.6f);
        int count = 1 + random.Next(3);
        for (int i = 0; i < count; i++)
        {
            bool turned = random.NextDouble() < 0.5;
            float sx = turned ? 1.2f : 1.6f, sz = turned ? 1.6f : 1.2f;
            if (!Place(inner, roofItems, sx + 0.6f, sz + 0.6f, random, out Vector2 at)) continue;
            Box(metalPart, m, new Vector3(at.x, roofY + 0.06f, at.y), new Vector3(sx + 0.1f, 0.12f, sz + 0.1f), All & ~NY);
            Box(metalPart, m, new Vector3(at.x, roofY + 0.12f + 0.5f, at.y), new Vector3(sx, 1.0f, sz), All & ~NY);
            units++;
        }
        if (random.NextDouble() < 0.5 && Place(inner, roofItems, 3.6f, 3.6f, random, out Vector2 o))
        {
            Box(wallPart, m, new Vector3(o.x, roofY + 1.6f, o.y), new Vector3(3f, 3.2f, 3f), All & ~NY);
            Box(trimPart, m, new Vector3(o.x, roofY + 3.24f, o.y), new Vector3(3.12f, 0.08f, 3.12f), All & ~NY);
            // A door on the side facing the building's front.
            Box(metalPart, m, new Vector3(o.x, roofY + 1.05f, o.y + 1.52f), new Vector3(0.95f, 2.1f, 0.05f), All & ~NZ);
            overruns++;
        }
        if (floorsFromRows >= 5 && random.NextDouble() < 0.25 && Place(inner, roofItems, 3.0f, 3.0f, random, out Vector2 w))
        {
            float legs = 1.2f;
            foreach (Vector2 leg in new[] { new Vector2(-0.8f, -0.8f), new Vector2(0.8f, -0.8f), new Vector2(-0.8f, 0.8f), new Vector2(0.8f, 0.8f) })
                Box(metalPart, m, new Vector3(w.x + leg.x, roofY + legs * 0.5f, w.y + leg.y), new Vector3(0.15f, legs, 0.15f), All & ~PY & ~NY);
            Box(metalPart, m, new Vector3(w.x, roofY + legs - 0.05f, w.y), new Vector3(2.3f, 0.1f, 2.3f), All & ~PY);
            Cylinder(metalPart, m, new Vector3(w.x, roofY + legs, w.y), 1.2f, 3f, quest ? 10 : 16);
            tanks++;
        }
        int antennas = 1 + random.Next(2);
        for (int i = 0; i < antennas; i++)
        {
            if (!Place(inner, roofItems, 0.8f, 0.8f, random, out Vector2 a)) continue;
            float high = 4f + (float)random.NextDouble() * 2f;
            Box(metalPart, m, new Vector3(a.x, roofY + high * 0.5f, a.y), new Vector3(0.05f, high, 0.05f), All & ~NY);
            Box(metalPart, m, new Vector3(a.x, roofY + high * 0.8f, a.y), new Vector3(0.8f, 0.03f, 0.03f));
            masts++;
        }

        // ---- balconies on the generated homes and shops (not offices)
        if (generated && skin == null && kind != "office" && random.NextDouble() < 0.4) Balconies += AddBalconies(kit, panes, top, floorsFromRows, random);

        // ---- the meshes
        int made = Emit(kit, b, parent, generated);
        if (made == 0) return false;
        // The panes are drawn by the kit now: switch the originals off (a generated one also loses its mesh, so
        // TestDriveCity does not batch it for nothing).
        if (panePart != null)
            foreach (Pane p in panes)
            {
                p.renderer.enabled = false;
                if (generated)
                {
                    MeshFilter f = p.renderer.GetComponent<MeshFilter>();
                    if (f != null) f.sharedMesh = null;
                }
            }
        return true;
    }

    private static int AddBalconies(Kit kit, List<Pane> panes, float top, int floors, System.Random random)
    {
        // Front windows (the street side, +z in building space), by storey and bay.
        var front = new List<Pane>();
        foreach (Pane p in panes) if (p.n.z > 0.5f && p.height <= 2.2f) front.Add(p);
        if (front.Count == 0 || floors < 3) return 0;
        var rows = new SortedDictionary<int, List<Pane>>();
        foreach (Pane p in front)
        {
            int key = Mathf.RoundToInt(p.centre.y * 10f);
            if (!rows.TryGetValue(key, out List<Pane> row)) rows[key] = row = new List<Pane>();
            row.Add(p);
        }
        float storey = top / floors;
        int parity = random.Next(2), made = 0, storeyIndex = 0;
        Part slabPart = kit.Of(trim), metalPart = kit.Of(metal);
        Part glassPart = !quest && glass != null ? kit.Of(glass) : null;
        Matrix4x4 m = kit.toOut;
        foreach (KeyValuePair<int, List<Pane>> pair in rows)
        {
            storeyIndex++;
            if (storeyIndex < 2) continue;   // from the third storey (the first upper floor is under the shop canopy's reach)
            List<Pane> list = pair.Value;
            list.Sort((a, c) => a.centre.x.CompareTo(c.centre.x));
            float bay = list.Count > 1 ? (list[list.Count - 1].centre.x - list[0].centre.x) / (list.Count - 1) : list[0].width / 0.69f;
            for (int i = 0; i < list.Count; i++)
            {
                if (i % 2 != parity) continue;
                Pane p = list[i];
                float level = p.centre.y - storey * 0.53f;
                float wallZ = p.wall, x = p.centre.x, w = bay * 0.8f;
                Box(slabPart, m, new Vector3(x, level - 0.025f, wallZ + 0.6f), new Vector3(w, 0.15f, 1.2f), All & ~NZ);
                float deck = level + 0.05f;
                if (glassPart != null)
                {
                    Box(glassPart, m, new Vector3(x, deck + 0.475f, wallZ + 1.17f), new Vector3(w - 0.06f, 0.95f, 0.02f));
                    Box(glassPart, m, new Vector3(x - w * 0.5f + 0.03f, deck + 0.475f, wallZ + 0.6f), new Vector3(0.02f, 0.95f, 1.12f));
                    Box(glassPart, m, new Vector3(x + w * 0.5f - 0.03f, deck + 0.475f, wallZ + 0.6f), new Vector3(0.02f, 0.95f, 1.12f));
                    Box(metalPart, m, new Vector3(x, deck + 1.0f, wallZ + 1.17f), new Vector3(w, 0.05f, 0.06f));
                    Box(metalPart, m, new Vector3(x - w * 0.5f + 0.03f, deck + 1.0f, wallZ + 0.6f), new Vector3(0.06f, 0.05f, 1.15f), All & ~NZ);
                    Box(metalPart, m, new Vector3(x + w * 0.5f - 0.03f, deck + 1.0f, wallZ + 0.6f), new Vector3(0.06f, 0.05f, 1.15f), All & ~NZ);
                }
                else
                {
                    foreach (float h in new[] { 0.35f, 0.65f, 0.98f })
                        Box(metalPart, m, new Vector3(x, deck + h, wallZ + 1.16f), new Vector3(w, 0.04f, 0.04f));
                }
                made++;
            }
        }
        return made;
    }

    /// <summary>A free spot of <paramref name="sx"/> x <paramref name="sz"/> inside <paramref name="area"/>, clear of
    /// <paramref name="taken"/> (which it is added to).</summary>
    private static bool Place(Rect area, List<Rect> taken, float sx, float sz, System.Random random, out Vector2 at)
    {
        at = Vector2.zero;
        if (area.width < sx || area.height < sz) return false;
        for (int attempt = 0; attempt < 14; attempt++)
        {
            float x = area.xMin + sx * 0.5f + (float)random.NextDouble() * (area.width - sx);
            float z = area.yMin + sz * 0.5f + (float)random.NextDouble() * (area.height - sz);
            var r = new Rect(x - sx * 0.5f, z - sz * 0.5f, sx, sz);
            bool free = true;
            foreach (Rect t in taken)
                if (t.Overlaps(r)) { free = false; break; }
            if (!free) continue;
            taken.Add(r);
            at = new Vector2(x, z);
            return true;
        }
        return false;
    }

    /// <summary>One mesh and renderer per material; returns how many were made.</summary>
    private static int Emit(Kit kit, Transform b, Transform parent, bool generated)
    {
        int made = 0;
        foreach (KeyValuePair<Material, Part> pair in kit.parts)
        {
            Part p = pair.Value;
            if (p.v.Count == 0 || pair.Key == null) continue;
            var mesh = new Mesh { name = "Facade Kit " + b.name + " " + pair.Key.name };
            mesh.indexFormat = p.v.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            mesh.SetVertices(p.v);
            mesh.SetNormals(p.n);
            mesh.SetUVs(0, p.uv);
            if (p.t != null)
            {
                mesh.SetTangents(p.t);
                mesh.SetUVs(2, p.pane);
            }
            mesh.SetTriangles(p.tri, 0, true);
            var go = new GameObject(generated ? "Facade Kit " + pair.Key.name : "Facade Kit " + b.name + " " + pair.Key.name);
            go.transform.SetParent(parent, false);
            go.isStatic = true;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = pair.Key;
            bool flat = pair.Key == gravel || pair.Key == window || pair.Key == glass;
            r.shadowCastingMode = quest || flat ? ShadowCastingMode.Off : ShadowCastingMode.On;
            r.receiveShadows = true;
            r.lightProbeUsage = LightProbeUsage.BlendProbes;
            r.reflectionProbeUsage = ReflectionProbeUsage.BlendProbes;
            int triangles = p.tri.Count / 3;
            Triangles += triangles;
            string key = pair.Key == window ? "windows" : pair.Key == trim ? "trim" : pair.Key == metal ? "metal" : pair.Key == gravel ? "roof"
                : pair.Key == glass ? "glass" : "walls";
            trianglesByMaterial.TryGetValue(key, out long sum);
            trianglesByMaterial[key] = sum + triangles;
            Renderers++;
            made++;
        }
        return made;
    }

    // ------------------------------------------------------------------ hashing

    private static int Hash(int x, int y, int z)
    {
        unchecked
        {
            uint h = (uint)x * 73856093u ^ (uint)y * 19349663u ^ (uint)z * 83492791u;
            h ^= h >> 13;
            h *= 0x5bd1e995u;
            h ^= h >> 15;
            return (int)(h & 0x7fffffff);
        }
    }

    /// <summary>A pane's room seed in [0, 1) from its centre (to the centimetre).</summary>
    private static float Seed(Vector3 world)
    {
        int h = Hash(Mathf.RoundToInt(world.x * 100f), Mathf.RoundToInt(world.y * 100f), Mathf.RoundToInt(world.z * 100f));
        return (h & 0xffffff) / 16777216f;
    }
}
