using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;

/// <summary>
/// Real facade modules on the street faces of the test drive city's KitApartment and KitBrick buildings (every
/// <see cref="TestDriveCity.Blocks"/> entry of those typologies, the scene's old district included), from the Poly Haven
/// CC0 kits prepared by the editor tool TestDriveKitImport (<see cref="TestDriveKitCatalogue"/>). Called by
/// <see cref="TestDriveCityBuildings"/> at PreBatch, before <see cref="TestDriveFacadeKit.Decorate"/>.
/// Per building (frame: x across, y up, front face at z = depth/2):
/// - the kit plane 0.25 m in front of the box, from y0 (above the ground floor and its canopy or awning) to the top;
///   upper storeys of (top - y0) / (floors - 1), modules scaled up to 1.15 high (a plain band fills the rest) and to
///   0.9..1.12 wide; exposed ends wrap 3 m round the side, party-wall ends get a return strip;
/// - apartments: one window family, dado at y0, a cornice at every storey line, the dentil crown, piers on some;
///   brick: tall steel windows (or medium ones), cornice01 at y0, cornice02 and the crown at the top;
/// - panes: one quad per opening on the glass plane, drawn by the room shader (TestDriveCityBuildings.WindowMaterial)
///   with TEXCOORD2 = (width, height, seed, 0.25 sash or 0 steel) and the facade's right in the tangent;
/// - reveal quads (jambs, head, sill) in the wall material; on a PC one LODGroup per building holds the window and
///   door inserts (LOD0, down to 0.22 of the screen) and the reveals (LOD1); the Quest gets no inserts, only reveals,
///   and a cornice with a coping instead of the crown;
/// - downpipes at both ends of the front; fire escapes on a PC on 30 % of brick buildings with 4+ floors, on an
///   exposed side;
/// - what the skin covers is switched off ('Upper Floor Window', 'Window Head', balcony slabs, floor reveals), the
///   box gets a world-box finish of the same family on its sides.
/// Merged per building and material (UInt32; the kit pieces natively through Mesh.CombineMeshes, the quads and mirrored
/// pieces in C#); the kit's assets are requested asynchronously at scene load. Generated buildings: under the building;
/// scene buildings: world space
/// under 'Kit Facades' below the city root (TestDriveCity's batching takes both). No colliders; on the Quest no
/// shadow casters. <see cref="Skinned"/> tells TestDriveFacadeKit which faces it must not decorate.
/// </summary>
public static class TestDriveKitFacades
{
    public const string RootName = "Kit Facades";
    private const float Proud = 0.25f;

    /// <summary>What was skinned on one building (read by TestDriveFacadeKit).</summary>
    public sealed class Skin
    {
        public TestDriveCity.Typology typology;
        public float y0, y1;          // the skinned height range (building space)
        public float parapet;         // the kit crown's height above y1 (the parapet ring is made as high)
        public bool left, right;      // exposed ends wrapped round the side
        public int fireEscape;        // the side with a fire escape: -1 left (-x), 1 right (+x), 0 none
    }

    public static readonly Dictionary<Transform, Skin> Skinned = new Dictionary<Transform, Skin>();
    public static double LastMs { get; private set; }
    public static int Apartments { get; private set; }
    public static int Brick { get; private set; }
    public static int SceneSkinned { get; private set; }
    public static long Triangles { get; private set; }

    private static TestDriveKitCatalogue catalogue;
    private static bool quest;
    private static Material window;
    private static readonly Dictionary<string, Material> materials = new Dictionary<string, Material>();
    private static int pieces, panes, hidden, renderers, fireEscapes, pipes;
    private static long trisStatic, trisLod0, trisLod1;
    private static bool paneLogged;
#if UNITY_EDITOR
    // Editor check runs only: AAC_KIT_INSERTS=0 leaves the window and door inserts out (to compare the glass).
    private static readonly bool noInserts = System.Environment.GetEnvironmentVariable("AAC_KIT_INSERTS") == "0";
#else
    private const bool noInserts = false;
#endif
    private static readonly Stopwatch hideClock = new Stopwatch(), emitClock = new Stopwatch(), loadClock = new Stopwatch();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        Skinned.Clear();
        catalogue = null;
        window = null;
        materials.Clear();
        caches.Clear();
        LastMs = 0;
        Apartments = Brick = SceneSkinned = 0;
        Triangles = 0;
        paneLogged = false;
        catalogueRequest = null;
        materialRequests.Clear();
        sceneFinishes.Clear();
    }

    // The kit's assets (the catalogue with its meshes and kit materials, the wall re-skins and light trims) are
    // requested asynchronously while the scene loads, so their file reads overlap the scene load instead of
    // stalling the city build (Build waits for whatever has not arrived yet).
    private static ResourceRequest catalogueRequest;
    private static readonly Dictionary<string, ResourceRequest> materialRequests = new Dictionary<string, ResourceRequest>();
    private static readonly string[] PreloadMaterials =
    {
        "Kit_Apartment_Plaster", "Kit_Factory_Brick", "Kit_Wall_BeigeWall001", "Kit_Wall_WhiteStucco", "Kit_Wall_RedBricks04",
        "Kit_Wall_BrickWall001", "Kit_Apartment_Trim01", "Kit_Apartment_Trim02", "Kit_Apartment_Trim01_Light", "Kit_Apartment_Trim02_Light",
        "Kit_Factory_Trim01", "Kit_Factory_Trim01_Light",
    };

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Preload()
    {
        if (catalogueRequest == null) catalogueRequest = Resources.LoadAsync<TestDriveKitCatalogue>(TestDriveKitCatalogue.ResourcePath);
        foreach (string name in PreloadMaterials)
            if (!materialRequests.ContainsKey(name)) materialRequests[name] = Resources.LoadAsync<Material>("TestDrive/Kit/Materials/" + name);
    }

    // ------------------------------------------------------------------ merged parts

    private enum Group { Static, Insert, Reveal }

    private sealed class Part
    {
        public readonly List<Vector3> v = new List<Vector3>();
        public readonly List<Vector3> n = new List<Vector3>();
        public readonly List<Vector4> t = new List<Vector4>();
        public readonly List<Vector2> uv = new List<Vector2>();
        public List<Vector4> pane;
        public readonly List<int> tri = new List<int>();
        // Kit pieces, merged natively by Mesh.CombineMeshes at Emit (the C# lists above hold the quads and the
        // mirrored pieces only): copying the 2-3 million kit triangles vertex by vertex in C# took seconds.
        public readonly List<CombineInstance> pieces = new List<CombineInstance>();
        public bool cast;
    }

    private sealed class Kit
    {
        public Matrix4x4 m;   // building space to the mesh's space
        public readonly Dictionary<(Material, Group), Part> parts = new Dictionary<(Material, Group), Part>();
        public Part Of(Material mat, Group g, bool cast)
        {
            if (!parts.TryGetValue((mat, g), out Part p)) parts[(mat, g)] = p = new Part { cast = cast };
            return p;
        }
    }

    private sealed class Cache
    {
        public Vector3[] v, n;
        public Vector4[] t;
        public Vector2[] uv;
        public int[][] verts;   // per submesh: the vertices it uses
        public int[][] local;   // per submesh: its triangles as indices into verts
    }

    private static readonly Dictionary<Mesh, Cache> caches = new Dictionary<Mesh, Cache>();

    private static Cache Data(Mesh mesh)
    {
        if (caches.TryGetValue(mesh, out Cache c)) return c;
        int count = mesh.subMeshCount;
        c = new Cache { v = mesh.vertices, n = mesh.normals, t = mesh.tangents, uv = mesh.uv, verts = new int[count][], local = new int[count][] };
        for (int i = 0; i < count; i++)
        {
            int[] tris = mesh.GetTriangles(i);
            var map = new Dictionary<int, int>();
            var verts = new List<int>();
            var local = new int[tris.Length];
            for (int k = 0; k < tris.Length; k++)
            {
                if (!map.TryGetValue(tris[k], out int l)) { l = verts.Count; map[tris[k]] = l; verts.Add(tris[k]); }
                local[k] = l;
            }
            c.verts[i] = verts.ToArray();
            c.local[i] = local;
        }
        caches[mesh] = c;
        return c;
    }

    /// <summary>One submesh of a piece into a part, through <paramref name="m"/> (building space, then b.m).</summary>
    private static void Add(Kit b, Part p, Mesh mesh, int sub, Matrix4x4 m)
    {
        Cache c = Data(mesh);
        if (sub >= c.verts.Length) return;
        Matrix4x4 full = b.m * m;
        Matrix4x4 nm = full.inverse.transpose;
        bool flip = full.determinant < 0f;
        int baseIndex = p.v.Count;
        foreach (int i in c.verts[sub])
        {
            p.v.Add(full.MultiplyPoint3x4(c.v[i]));
            p.n.Add(c.n.Length > i ? nm.MultiplyVector(c.n[i]).normalized : Vector3.up);
            if (c.t.Length > i)
            {
                Vector3 tw = full.MultiplyVector(c.t[i]).normalized;
                p.t.Add(new Vector4(tw.x, tw.y, tw.z, flip ? -c.t[i].w : c.t[i].w));
            }
            else p.t.Add(new Vector4(1f, 0f, 0f, 1f));
            p.uv.Add(c.uv.Length > i ? c.uv[i] : Vector2.zero);
        }
        int[] local = c.local[sub];
        for (int k = 0; k + 2 < local.Length; k += 3)
        {
            p.tri.Add(baseIndex + local[k]);
            if (flip) { p.tri.Add(baseIndex + local[k + 2]); p.tri.Add(baseIndex + local[k + 1]); }
            else { p.tri.Add(baseIndex + local[k + 1]); p.tri.Add(baseIndex + local[k + 2]); }
        }
    }

    /// <summary>A quad facing <paramref name="n"/> in building space, u along <paramref name="u"/>, v along cross(u, n);
    /// UVs in metres / <paramref name="mpu"/> from (<paramref name="u0"/>, <paramref name="v0"/>), or 0..1 when mpu is 0.</summary>
    private static void Quad(Kit b, Part p, Vector3 c, Vector3 n, Vector3 u, float hu, float hv, float mpu, float u0 = 0f, float v0 = 0f, Vector4? data = null)
    {
        if (hu <= 0f || hv <= 0f) return;
        Vector3 v = Vector3.Cross(u, n);
        int k = p.v.Count;
        Matrix4x4 m = b.m;
        p.v.Add(m.MultiplyPoint3x4(c - u * hu - v * hv));
        p.v.Add(m.MultiplyPoint3x4(c - u * hu + v * hv));
        p.v.Add(m.MultiplyPoint3x4(c + u * hu + v * hv));
        p.v.Add(m.MultiplyPoint3x4(c + u * hu - v * hv));
        Vector3 nw = m.MultiplyVector(n).normalized, uw = m.MultiplyVector(u).normalized;
        for (int i = 0; i < 4; i++)
        {
            p.n.Add(nw);
            p.t.Add(new Vector4(uw.x, uw.y, uw.z, 1f));
        }
        if (mpu > 0f)
        {
            float su = 2f * hu / mpu, sv = 2f * hv / mpu;
            p.uv.Add(new Vector2(u0, v0)); p.uv.Add(new Vector2(u0, v0 + sv)); p.uv.Add(new Vector2(u0 + su, v0 + sv)); p.uv.Add(new Vector2(u0 + su, v0));
        }
        else
        {
            p.uv.Add(new Vector2(0f, 0f)); p.uv.Add(new Vector2(0f, 1f)); p.uv.Add(new Vector2(1f, 1f)); p.uv.Add(new Vector2(1f, 0f));
        }
        if (p.pane != null) for (int i = 0; i < 4; i++) p.pane.Add(data ?? Vector4.zero);
        p.tri.Add(k); p.tri.Add(k + 1); p.tri.Add(k + 2);
        p.tri.Add(k); p.tri.Add(k + 2); p.tri.Add(k + 3);
    }

    /// <summary>An axis-aligned box in building space, all faces but the ones in <paramref name="skip"/> (bit 0 +x,
    /// 1 -x, 2 +y, 3 -y, 4 +z, 5 -z).</summary>
    private static void Box(Kit b, Part p, Vector3 c, Vector3 size, float mpu, int skip = 0)
    {
        Vector3 h = size * 0.5f;
        if ((skip & 1) == 0) Quad(b, p, c + new Vector3(h.x, 0f, 0f), Vector3.right, Vector3.back, h.z, h.y, mpu);
        if ((skip & 2) == 0) Quad(b, p, c - new Vector3(h.x, 0f, 0f), Vector3.left, Vector3.forward, h.z, h.y, mpu);
        if ((skip & 4) == 0) Quad(b, p, c + new Vector3(0f, h.y, 0f), Vector3.up, Vector3.right, h.x, h.z, mpu);
        if ((skip & 8) == 0) Quad(b, p, c - new Vector3(0f, h.y, 0f), Vector3.down, Vector3.right, h.x, h.z, mpu);
        if ((skip & 16) == 0) Quad(b, p, c + new Vector3(0f, 0f, h.z), Vector3.forward, Vector3.left, h.x, h.y, mpu);
        if ((skip & 32) == 0) Quad(b, p, c - new Vector3(0f, 0f, h.z), Vector3.back, Vector3.right, h.x, h.y, mpu);
    }

    // ------------------------------------------------------------------ materials

    private static Material Mat(string name)
    {
        if (materials.TryGetValue(name, out Material m)) return m;
        loadClock.Start();
        m = materialRequests.TryGetValue(name, out ResourceRequest request) ? request.asset as Material : null;
        if (m == null) m = Resources.Load<Material>("TestDrive/Kit/Materials/" + name);
        loadClock.Stop();
        materials[name] = m;
        return m;
    }

    // ------------------------------------------------------------------ entry

    public static void Build(Transform cityRoot)
    {
        var clock = Stopwatch.StartNew();
        quest = TestDriveCity.IsQuest;
        Skinned.Clear();
        Apartments = Brick = SceneSkinned = 0;
        pieces = panes = hidden = renderers = fireEscapes = pipes = 0;
        paneLogged = false;
        hideClock.Reset();
        emitClock.Reset();
        loadClock.Reset();
        trisStatic = trisLod0 = trisLod1 = 0;
        loadClock.Start();
        if (catalogue == null && catalogueRequest != null) catalogue = catalogueRequest.asset as TestDriveKitCatalogue;
        if (catalogue == null) catalogue = Resources.Load<TestDriveKitCatalogue>(TestDriveKitCatalogue.ResourcePath);
        loadClock.Stop();
        window = TestDriveCityBuildings.WindowMaterial();
        if (catalogue == null || catalogue.pieces.Count == 0)
        {
            Debug.LogWarning("[Test Drive] Kit facades: Resources/" + TestDriveKitCatalogue.ResourcePath + " is missing (run Aurelle/Test Drive/Import Facade Kits); buildings keep their boxes.");
            return;
        }
        Transform sceneRoot = null;
        int streetFront = 0, kitTypology = 0, failed = 0;
        var blocks = new List<TestDriveCity.BlockInfo>(TestDriveCity.Blocks);
        int fallback = SceneFallback(blocks, cityRoot);
        foreach (TestDriveCity.BlockInfo info in blocks)
        {
            if (info == null || info.root == null) continue;
            if (info.typology != TestDriveCity.Typology.Backdrop) streetFront++;
            if (info.typology != TestDriveCity.Typology.KitApartment && info.typology != TestDriveCity.Typology.KitBrick) continue;
            kitTypology++;
            try
            {
                Transform parent = info.generated ? info.root : null;
                if (!info.generated)
                {
                    if (sceneRoot == null)
                    {
                        sceneRoot = new GameObject(RootName).transform;
                        if (cityRoot != null) sceneRoot.SetParent(cityRoot, false);
                    }
                    parent = sceneRoot;
                }
                if (!Building(info, parent)) { failed++; continue; }
                if (info.typology == TestDriveCity.Typology.KitApartment) Apartments++; else Brick++;
                if (!info.generated) SceneSkinned++;
            }
            catch (System.Exception e) { Debug.LogException(e); failed++; }
        }
        if (sceneRoot != null && cityRoot == null)
        {
            var statics = new List<GameObject>();
            foreach (MeshRenderer r in sceneRoot.GetComponentsInChildren<MeshRenderer>()) statics.Add(r.gameObject);
            if (statics.Count > 0) StaticBatchingUtility.Combine(statics.ToArray(), sceneRoot.gameObject);
        }
        clock.Stop();
        LastMs = clock.Elapsed.TotalMilliseconds;
        Triangles = trisStatic + trisLod0 + trisLod1;
        int skinned = Apartments + Brick;
        Debug.Log("[Test Drive] Kit facades (" + (quest ? "Quest" : "PC") + "): " + skinned + " buildings skinned (KitApartment " + Apartments + ", KitBrick " + Brick
                  + ", scene " + SceneSkinned + "), " + skinned + " of " + streetFront + " street-front buildings = " + (streetFront > 0 ? (100f * skinned / streetFront).ToString("0") : "0")
                  + " % (" + kitTypology + " of kit typology, " + failed + " failed); " + pieces + " pieces, " + panes + " panes, " + pipes + " downpipes, " + fireEscapes
                  + " fire escapes; triangles always " + trisStatic + ", LOD0 inserts " + trisLod0 + ", LOD1 reveals " + trisLod1 + "; " + renderers + " renderers, "
                  + hidden + " covered renderers switched off, " + LastMs.ToString("0") + " ms (assets " + loadClock.Elapsed.TotalMilliseconds.ToString("0") + " ms, hiding " + hideClock.Elapsed.TotalMilliseconds.ToString("0")
                  + " ms, meshes " + emitClock.Elapsed.TotalMilliseconds.ToString("0") + " ms).");
        Release();
    }

    /// <summary>Build runs once: every kit piece is copied into the buildings' own meshes (CombineMeshes copies, the
    /// mirrored pieces went through the C# caches), so the catalogue, its 209 readable meshes (CPU and GPU copies) and
    /// the caches are let go instead of staying resident for the session (Quest memory). The kit materials stay: the
    /// renderers use them.</summary>
    private static void Release()
    {
        if (Application.isPlaying && catalogue != null)
            foreach (TestDriveKitCatalogue.Piece piece in catalogue.pieces)
                if (piece != null && piece.mesh != null) Resources.UnloadAsset(piece.mesh);
        caches.Clear();
        catalogue = null;
        catalogueRequest = null;
        materialRequests.Clear();
    }

    /// <summary>Scene buildings missing from <see cref="TestDriveCity.Blocks"/> (their 'Facade Mass' sits deeper than a
    /// direct child of 'Exterior Environment'), registered here with the registry's own rules: floors from the
    /// 'Continuous Floor Reveal' boxes, both ends exposed, 'Office' in the name gives OfficeGlass, a warm brick or
    /// graphite box KitBrick, anything else KitApartment.</summary>
    private static int SceneFallback(List<TestDriveCity.BlockInfo> blocks, Transform cityRoot)
    {
        foreach (TestDriveCity.BlockInfo info in blocks) if (info != null && !info.generated) return 0;   // the registry has them
        GameObject exterior = GameObject.Find("Exterior Environment");
        if (exterior == null) return 0;
        var known = new HashSet<Transform>();
        foreach (TestDriveCity.BlockInfo info in blocks) if (info != null && info.root != null) known.Add(info.root);
        int added = 0;
        foreach (Transform mass in exterior.GetComponentsInChildren<Transform>(true))
        {
            if (mass.name != "Facade Mass" || mass.parent == null) continue;
            if (cityRoot != null && mass.IsChildOf(cityRoot)) continue;
            Transform b = mass.parent;
            if (known.Contains(b)) continue;
            known.Add(b);
            Vector3 size = mass.localScale;
            int reveals = 0;
            foreach (Transform child in b) if (child.name == "Continuous Floor Reveal") reveals++;
            int floors = reveals > 0 ? reveals + 1 : Mathf.Max(1, Mathf.RoundToInt(size.y / 3.6f));
            Renderer r = mass.GetComponent<Renderer>();
            string material = r != null && r.sharedMaterial != null ? r.sharedMaterial.name : string.Empty;
            TestDriveCity.Typology typology = b.name.Contains("Office") ? TestDriveCity.Typology.OfficeGlass
                : material.Contains("Facade_Warm_Brick") || material.Contains("Facade_Graphite") ? TestDriveCity.Typology.KitBrick
                : TestDriveCity.Typology.KitApartment;
            int seed;
            unchecked { seed = (Mathf.RoundToInt(b.position.x * 10f) * 73856093 ^ Mathf.RoundToInt(b.position.z * 10f) * 19349663 ^ 0x2C2) & 0x7fffffff; }
            blocks.Add(new TestDriveCity.BlockInfo
            {
                root = b, width = size.x, height = size.y, depth = size.z, floors = floors, groundFloor = size.y / floors, storey = size.y / floors,
                kind = "scene", typology = typology, seed = seed, exposedLeft = true, exposedRight = true, generated = false
            });
            added++;
        }
        if (added > 0) Debug.Log("[Test Drive] Kit facades: " + added + " scene buildings were not in the block registry; registered here with its rules.");
        return added;
    }

    // ------------------------------------------------------------------ one building

    private sealed class Style
    {
        public string kit;
        public Material wall, trim, crown, side;
        public float mpu;
        public float flag;
    }

    private static readonly Dictionary<string, Material> sceneFinishes = new Dictionary<string, Material>();

    /// <summary>A finish used by a scene building's 'Facade Mass' (looked up once per name).</summary>
    private static Material FindSceneFinish(string name)
    {
        if (sceneFinishes.TryGetValue(name, out Material found)) return found;
        GameObject exterior = GameObject.Find("Exterior Environment");
        if (exterior != null)
            foreach (Renderer r in exterior.GetComponentsInChildren<Renderer>(true))
            {
                if (r.name != "Facade Mass" || r.sharedMaterial == null) continue;
                if (r.sharedMaterial.name.StartsWith(name, System.StringComparison.Ordinal)) { found = r.sharedMaterial; break; }
            }
        sceneFinishes[name] = found;
        return found;
    }

    private static Style Pick(TestDriveCity.BlockInfo info, System.Random random, Material current)
    {
        var s = new Style();
        bool light = random.NextDouble() < 0.5;
        if (info.typology == TestDriveCity.Typology.KitApartment)
        {
            s.kit = "apartment";
            s.mpu = catalogue.apartmentMetresPerUv;
            s.flag = 0.25f;
            double w = random.NextDouble();
            s.wall = w < 0.4 ? Mat("Kit_Apartment_Plaster") : w < 0.7 ? Mat("Kit_Wall_BeigeWall001") : Mat("Kit_Wall_WhiteStucco");
            s.trim = Mat(light ? "Kit_Apartment_Trim01_Light" : "Kit_Apartment_Trim01");
            s.crown = Mat(light ? "Kit_Apartment_Trim02_Light" : "Kit_Apartment_Trim02");
            // The box's sides in the finish closest to the kit wall: the kit's own (terracotta) plaster matches
            // red_plaster_weathered, the re-skins use the same textures as the cream and white finishes.
            s.side = w < 0.4 ? TestDriveCityLook.Load("Facade_Red_Plaster") : null;
            if (s.side == null) s.side = TestDriveCityLook.Load(w >= 0.7 ? "Facade_Plaster_White" : "Facade_Plaster_Cream");
        }
        else
        {
            s.kit = "factory";
            s.mpu = catalogue.factoryMetresPerUv;
            s.flag = 0f;
            double w = random.NextDouble();
            s.wall = w < 0.5 ? Mat("Kit_Factory_Brick") : w < 0.75 ? Mat("Kit_Wall_RedBricks04") : Mat("Kit_Wall_BrickWall001");
            s.trim = Mat(light ? "Kit_Factory_Trim01_Light" : "Kit_Factory_Trim01");
            s.crown = s.trim;
            // Sides: red_bricks_04 is the scene's warm brick, brick_wall_001 the dark brick finish; the kit's own
            // brick is closest to the old brick finish.
            Material warm = current != null && current.name.StartsWith("Facade_Warm_Brick", System.StringComparison.Ordinal) ? current : null;
            if (w < 0.5) s.side = TestDriveCityLook.Load("Facade_Brick_Old");
            else if (w < 0.75) s.side = warm != null ? warm : FindSceneFinish("Facade_Warm_Brick");
            if (s.side == null) s.side = TestDriveCityLook.Load("Facade_Brick_Dark");
        }
        return s;
    }

    private static Material Slot(TestDriveKitCatalogue.Piece piece, int i, Style s)
    {
        string slot = piece.slots != null && i < piece.slots.Length ? piece.slots[i] : "";
        if (slot == "plaster" || slot == "brick") return s.wall;
        if (slot == "trim_01") return s.trim;
        if (slot == "trim_02") return s.crown;
        return piece.materials != null && i < piece.materials.Length ? piece.materials[i] : null;
    }

    /// <summary>Every submesh of a piece at <paramref name="m"/> (building space).</summary>
    private static void Piece(Kit b, TestDriveKitCatalogue.Piece piece, Matrix4x4 m, Style s, Group g, bool cast)
    {
        if (piece == null || piece.mesh == null) return;
        Matrix4x4 full = b.m * m;
        bool mirrored = full.determinant < 0f;   // CombineMeshes keeps the winding: mirrored pieces go the C# way
        for (int i = 0; i < piece.mesh.subMeshCount; i++)
        {
            Material mat = Slot(piece, i, s);
            if (mat == null) continue;
            Part part = b.Of(mat, g, cast);
            if (mirrored) Add(b, part, piece.mesh, i, m);
            else part.pieces.Add(new CombineInstance { mesh = piece.mesh, subMeshIndex = i, transform = full });
        }
        pieces++;
    }

    private static TestDriveKitCatalogue.Piece P(string kit, string name) => catalogue.Find(kit, name);

    private static bool Building(TestDriveCity.BlockInfo info, Transform parent)
    {
        Transform bt = info.root;
        Transform mass = bt.Find("Facade Mass");
        if (mass == null || Quaternion.Angle(mass.localRotation, Quaternion.identity) > 0.5f) return false;
        Vector3 mc = mass.localPosition, ms = mass.localScale;
        float width = ms.x, depth = ms.z;
        float top = mc.y + ms.y * 0.5f, bottom = mc.y - ms.y * 0.5f;
        float fz = mc.z + depth * 0.5f, kz = fz + Proud;
        if (width < 6f || info.floors < 2) return false;
        var random = new System.Random(info.seed ^ 0x5eed);
        Renderer massRenderer = mass.GetComponent<Renderer>();
        Style s = Pick(info, random, massRenderer != null ? massRenderer.sharedMaterial : null);
        if (s.wall == null || s.trim == null) return false;
        Matrix4x4 toLocal = bt.worldToLocalMatrix;

        // ---- vertical range: above the ground floor and its canopy or awning
        float y0 = bottom + info.groundFloor;
        foreach (Renderer r in bt.GetComponentsInChildren<Renderer>(true))
        {
            if (r.name != "Street Side Canopy" && r.name != "Shop Awning") continue;
            Bounds lb = LocalBounds(r.bounds, toLocal);
            if (lb.max.z < fz - 0.5f) continue;
            y0 = Mathf.Max(y0, lb.max.y + 0.05f);
        }
        float y1 = top;
        int upper = info.floors - 1;
        if (y1 - y0 < 2.4f) return false;
        if ((y1 - y0) / upper < 2.5f) upper = Mathf.Max(1, Mathf.FloorToInt((y1 - y0) / 2.7f));
        float storey = (y1 - y0) / upper;
        float sy = Mathf.Min(storey / 3f, 1.15f);

        // ---- columns: the front plus 0.25 m round each exposed corner
        bool left = info.exposedLeft, right = info.exposedRight;
        float xL = mc.x - width * 0.5f - (left ? Proud : 0f), xR = mc.x + width * 0.5f + (right ? Proud : 0f);
        float span = xR - xL;
        int n = Mathf.Max(2, Mathf.RoundToInt(span / 3f));
        float sx = span / (3f * n);
        if (sx < 0.9f && n > 2) n--;
        else if (sx > 1.12f) n++;
        sx = span / (3f * n);
        float bay = 3f * sx;

        bool generated = info.generated;
        var b = new Kit { m = generated ? Matrix4x4.identity : bt.localToWorldMatrix };
        bool cast = !quest;
        Part wallPart = b.Of(s.wall, Group.Static, cast);
        Part revealPart = b.Of(s.wall, Group.Reveal, false);
        Part panePart = window != null ? b.Of(window, Group.Static, false) : null;
        if (panePart != null && panePart.pane == null) panePart.pane = new List<Vector4>();
        Matrix4x4 world = bt.localToWorldMatrix;

        // ---- composition
        bool apt = s.kit == "apartment";
        var walls = new string[n];
        string topWall = null;
        if (apt)
        {
            string[] families = { "wall_window_centered_small_0", "wall_window_centered_large_0", "wall_window_centered_double_0", "alt" };
            string fam = families[random.Next(families.Length)];
            string variant = random.NextDouble() < 0.5 ? "1" : "2";
            bool offsetEnds = random.NextDouble() < 0.3 && n >= 4;
            for (int i = 0; i < n; i++)
            {
                string f = fam == "alt" ? (i % 2 == 0 ? "wall_window_centered_small_0" : "wall_window_centered_large_0") : fam;
                walls[i] = f + variant;
                if (offsetEnds && (i == 0 || i == n - 1)) walls[i] = "wall_window_offset_small_0" + (i == 0 ? "1" : "2");
            }
        }
        else
        {
            double r = random.NextDouble();
            string fam = r < 0.3 ? "medium" : r < 0.65 ? "tall_small" : "tall_large";
            for (int i = 0; i < n; i++) walls[i] = fam == "medium" ? "wall_window_centered_medium_01" : "wall_window_" + fam + "_03";
            if (fam != "medium") topWall = quest ? "wall_window_centered_medium_01" : "wall_window_" + fam + "_05";
        }
        bool piers = apt && random.NextDouble() < 0.4 && n >= 4;
        int pierEvery = 2 + random.Next(2);

        // ---- walls, inserts, panes, reveals per storey
        for (int k = 0; k < upper; k++)
        {
            float yk = y0 + k * storey;
            for (int i = 0; i < n; i++)
            {
                string name = !apt && k == upper - 1 && topWall != null ? topWall : walls[i];
                if (!apt && k == 0 && upper > 1 && name.StartsWith("wall_window_tall", System.StringComparison.Ordinal)) name = name.Replace("_03", "_01");
                TestDriveKitCatalogue.Piece wp = P(s.kit, name) ?? P(s.kit, "wall_standard_standard_01");
                float x = xL + (i + 0.5f) * bay;
                Matrix4x4 m = Matrix4x4.TRS(new Vector3(x, yk, kz), Quaternion.identity, new Vector3(sx, sy, 1f));
                Piece(b, wp, m, s, Group.Static, cast);
                Openings(b, s, wp, m, x, yk, kz, sx, sy, wallPart, revealPart, panePart, world, generated);
            }
            // plain band under the storey line when the storey is taller than the scaled module
            float band = storey - 3f * sy;
            if (band > 0.01f) Quad(b, wallPart, new Vector3((xL + xR) * 0.5f, yk + 3f * sy + band * 0.5f, kz), Vector3.forward, Vector3.left, span * 0.5f, band * 0.5f, s.mpu, 0f, (yk + 3f * sy) / s.mpu);
        }

        // ---- corner wraps (3 m round the side) and party-wall returns
        float wrap = Mathf.Min(3f, depth * 0.5f);
        TestDriveKitCatalogue.Piece plain = P(s.kit, "wall_standard_standard_01");
        for (int side = 0; side < 2; side++)
        {
            bool exposed = side == 0 ? left : right;
            float sign = side == 0 ? -1f : 1f;
            float xe = side == 0 ? xL : xR;
            if (exposed)
            {
                Quaternion rot = Quaternion.Euler(0f, 90f * sign, 0f);
                for (int k = 0; k < upper; k++)
                {
                    float yk = y0 + k * storey;
                    Matrix4x4 m = Matrix4x4.TRS(new Vector3(xe, yk, kz - wrap * 0.5f), rot, new Vector3(wrap / 3f, sy, 1f));
                    Piece(b, plain, m, s, Group.Static, cast);
                    float band = storey - 3f * sy;
                    if (band > 0.01f) Quad(b, wallPart, new Vector3(xe, yk + 3f * sy + band * 0.5f, kz - wrap * 0.5f), new Vector3(sign, 0f, 0f), new Vector3(0f, 0f, -sign), wrap * 0.5f, band * 0.5f, s.mpu);
                }
                // the back end of the wrap and its underside
                Quad(b, wallPart, new Vector3(xe - sign * Proud * 0.5f, (y0 + y1) * 0.5f, kz - wrap), Vector3.back, Vector3.right * sign, Proud * 0.5f, (y1 - y0) * 0.5f, s.mpu);
                Quad(b, wallPart, new Vector3(xe - sign * Proud * 0.5f, y0, kz - wrap * 0.5f), Vector3.down, Vector3.forward, wrap * 0.5f, Proud * 0.5f, s.mpu);
            }
            else
            {
                Quad(b, wallPart, new Vector3(xe, (y0 + y1) * 0.5f, fz + Proud * 0.5f), new Vector3(sign, 0f, 0f), new Vector3(0f, 0f, -sign), Proud * 0.5f, (y1 - y0) * 0.5f, s.mpu);
            }
        }
        // underside of the skin at y0
        Quad(b, wallPart, new Vector3((xL + xR) * 0.5f, y0, fz + Proud * 0.5f), Vector3.down, Vector3.right, span * 0.5f, Proud * 0.5f, s.mpu);

        // ---- trims
        Matrix4x4 Row(float x, float y, float zOff = 0f) => Matrix4x4.TRS(new Vector3(x, y, kz + zOff), Quaternion.identity, new Vector3(sx, 1f, 1f));
        void TrimRow(string name, float y)
        {
            TestDriveKitCatalogue.Piece tp = P(s.kit, name);
            if (tp == null) return;
            // exposed corners: the kit's corner piece (3 m round the side) on the end bay, mirrored on the left
            TestDriveKitCatalogue.Piece corner = wrap >= 2.95f ? P(s.kit, name.Replace("_standard_standard_01", "_standard_corner_large_01")) : null;
            for (int i = 0; i < n; i++)
            {
                float x = xL + (i + 0.5f) * bay;
                if (corner != null && i == n - 1 && right) Piece(b, corner, Row(x, y), s, Group.Static, cast);
                else if (corner != null && i == 0 && left) Piece(b, corner, Matrix4x4.TRS(new Vector3(x, y, kz), Quaternion.identity, new Vector3(-sx, 1f, 1f)), s, Group.Static, cast);
                else Piece(b, tp, Row(x, y), s, Group.Static, cast);
            }
            if (corner != null) return;
            // no corner piece: the same piece turned along the wrap
            for (int side = 0; side < 2; side++)
            {
                if (side == 0 ? !left : !right) continue;
                float sign = side == 0 ? -1f : 1f;
                float xe = side == 0 ? xL : xR;
                Piece(b, tp, Matrix4x4.TRS(new Vector3(xe, y, kz - wrap * 0.5f), Quaternion.Euler(0f, 90f * sign, 0f), new Vector3(wrap / 3f, 1f, 1f)), s, Group.Static, cast);
            }
        }
        float parapet;
        if (apt)
        {
            TrimRow("dado_standard_standard_01", y0);
            for (int k = 1; k < upper; k++) TrimRow("cornice_standard_standard_01", y0 + k * storey);
            if (quest)
            {
                TrimRow("cornice_standard_standard_01", y1);
                parapet = 0.5f;
            }
            else
            {
                TrimRow("crown_standard_standard_01", y1);
                parapet = 0.75f;
            }
            if (piers)
                for (int i = pierEvery; i < n; i += pierEvery)
                {
                    float x = xL + i * bay;
                    for (int k = 0; k < upper; k++)
                        Piece(b, P(s.kit, "wall_pier_standard_01"), Matrix4x4.TRS(new Vector3(x, y0 + k * storey, kz), Quaternion.identity, new Vector3(1f, sy, 1f)), s, Group.Static, cast);
                }
        }
        else
        {
            TrimRow("cornice01_standard_standard_01", y0);
            TrimRow("cornice02_standard_standard_01", y1 - 0.16f);
            TrimRow("crown_standard_standard_01", y1);
            parapet = 0.32f;
        }
        // coping (Quest apartments) and the parapet behind the crown, in the wall finish
        Part trimPart = b.Of(s.trim, Group.Static, cast);
        if (apt && quest)
        {
            Box(b, wallPart, new Vector3((xL + xR) * 0.5f, y1 + 0.25f, (fz - 0.25f + kz) * 0.5f), new Vector3(span, 0.5f, kz - fz + 0.25f), s.mpu, 8);
            Box(b, trimPart, new Vector3((xL + xR) * 0.5f, y1 + 0.53f, (fz - 0.25f + kz + 0.06f) * 0.5f), new Vector3(span + 0.08f, 0.06f, kz + 0.06f - fz + 0.25f), s.mpu, 8);
        }
        else Box(b, wallPart, new Vector3((xL + xR) * 0.5f, y1 + (parapet - 0.03f) * 0.5f, (fz - 0.25f + kz - 0.09f) * 0.5f), new Vector3(span - 0.02f, parapet - 0.03f, kz - 0.09f - fz + 0.25f), s.mpu, 8);

        // ---- downpipes at both ends of the front
        foreach (float px in new[] { xL + (left ? Proud : 0f) + 0.3f, xR - (right ? Proud : 0f) - 0.3f })
            Downpipe(b, s, new Vector3(px, 0f, kz + 0.18f), bottom + 0.3f, y1 - 0.02f);

        // ---- fire escape on an exposed side (PC, brick, 4+ floors, 30 %)
        int escapeSide = 0;
        if (!quest && !apt && info.floors >= 4 && (left || right) && random.NextDouble() < 0.3)
        {
            bool onRight = right && (!left || random.NextDouble() < 0.5);
            FireEscape(b, s, onRight, onRight ? xR : xL, kz, y0, storey, upper);
            escapeSide = onRight ? 1 : -1;
        }

        // ---- the box: sides in the same family; covered detail off
        if (massRenderer != null && s.side != null)
        {
            massRenderer.sharedMaterial = s.side;
            foreach (TestDriveCity.ShopBuilding shop in TestDriveCity.Shops)
                if (shop != null && shop.root == bt) shop.wall = s.side;
        }
        hideClock.Start();
        hidden += Hide(bt, toLocal, mc, width, fz, y0, y1, left, right, wrap);
        hideClock.Stop();

        // ---- the meshes
        emitClock.Start();
        Emit(b, bt, parent, generated);
        emitClock.Stop();
        Skinned[bt] = new Skin { typology = info.typology, y0 = y0, y1 = y1, parapet = parapet, left = left, right = right, fireEscape = escapeSide };
        return true;
    }

    /// <summary>After TestDriveFacadeKit: counts what is still drawn in front of the kit's glass on skinned fronts
    /// (anything but the kit, the box and the facade kit's own meshes), for the log.</summary>
    public static void Audit()
    {
        int count = 0;
        var names = new SortedDictionary<string, int>();
        foreach (KeyValuePair<Transform, Skin> pair in Skinned)
        {
            Transform bt = pair.Key;
            Transform mass = bt != null ? bt.Find("Facade Mass") : null;
            if (mass == null) continue;
            float fz = mass.localPosition.z + mass.localScale.z * 0.5f, hw = mass.localScale.x * 0.5f, cx = mass.localPosition.x;
            Matrix4x4 toLocal = bt.worldToLocalMatrix;
            foreach (Renderer r in bt.GetComponentsInChildren<Renderer>())
            {
                if (!r.enabled) continue;
                string name = r.name;
                if (name == "Facade Mass" || name.StartsWith("Kit Facade", System.StringComparison.Ordinal) || name.StartsWith("Facade Kit", System.StringComparison.Ordinal)) continue;
                Bounds lb = LocalBounds(r.bounds, toLocal);
                if (lb.max.z <= fz + 0.12f || lb.min.z >= fz + 2.5f) continue;
                if (lb.max.y <= pair.Value.y0 + 0.3f || lb.min.y >= pair.Value.y1 - 0.3f) continue;
                if (lb.max.x <= cx - hw || lb.min.x >= cx + hw) continue;
                count++;
                names.TryGetValue(name, out int n);
                names[name] = n + 1;
            }
        }
        var text = new System.Text.StringBuilder();
        foreach (KeyValuePair<string, int> pair in names) text.Append(text.Length > 0 ? ", " : "").Append(pair.Key).Append(' ').Append(pair.Value);
        Debug.Log("[Test Drive] Kit facades: " + count + " other renderers in front of the kit glass on skinned fronts" + (count > 0 ? " (" + text + ")" : "") + ".");
    }

    private static Bounds LocalBounds(Bounds world, Matrix4x4 toLocal)
    {
        var lb = new Bounds(toLocal.MultiplyPoint3x4(world.center), Vector3.zero);
        for (int i = 0; i < 8; i++)
        {
            Vector3 c = world.center + Vector3.Scale(world.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
            lb.Encapsulate(toLocal.MultiplyPoint3x4(c));
        }
        return lb;
    }

    /// <summary>The insert (PC), the panes and the reveals of one wall module.</summary>
    private static void Openings(Kit b, Style s, TestDriveKitCatalogue.Piece wp, Matrix4x4 m, float x, float yk, float kz, float sx, float sy,
                                 Part wallPart, Part revealPart, Part panePart, Matrix4x4 world, bool generated)
    {
        if (wp.openings == null || wp.openings.Length == 0) return;
        TestDriveKitCatalogue.Piece ins = string.IsNullOrEmpty(wp.insert) ? null : P(s.kit, wp.insert);
        Matrix4x4 im = m * Matrix4x4.Translate(wp.insertOffset);
        if (ins != null && !quest && !noInserts) Piece(b, ins, im, s, Group.Insert, true);
        foreach (Rect o in wp.openings)
        {
            // the pane of this opening (insert frame = wall frame + offset)
            float paneZ = -0.15f;
            TestDriveKitCatalogue.Pane pane = null;
            if (ins != null && ins.panes != null)
                foreach (TestDriveKitCatalogue.Pane p in ins.panes)
                {
                    Vector3 c = p.centre + wp.insertOffset;
                    if (o.Contains(new Vector2(c.x, c.y))) { pane = p; break; }
                }
            float w, h;
            Vector3 centre;
            if (pane != null) paneZ = (pane.centre + wp.insertOffset).z;
            if (pane != null && !quest)
            {
                Vector3 c = pane.centre + wp.insertOffset;
                w = pane.size.x * sx;
                h = pane.size.y * sy;
                centre = new Vector3(x + c.x * sx, yk + c.y * sy, kz + c.z);
            }
            else
            {
                w = o.width * sx;
                h = o.height * sy;
                centre = new Vector3(x + o.center.x * sx, yk + o.center.y * sy, kz + paneZ);
            }
            if (panePart != null)
            {
                Vector3 n = Vector3.forward, u = Vector3.Cross(n, Vector3.up);
                Vector3 wc = (generated ? world : b.m).MultiplyPoint3x4(centre);
                var data = new Vector4(w, h, Seed(wc), s.flag);
                Quad(b, panePart, centre, n, u, w * 0.5f, h * 0.5f, 0f, 0f, 0f, data);
                panes++;
            }
            float ox0 = x + o.xMin * sx, ox1 = x + o.xMax * sx, oy0 = yk + o.yMin * sy, oy1 = yk + o.yMax * sy;
            // PC, far: the frame between the opening and the glass, on the glass plane (the insert is not drawn)
            if (!quest && ins != null)
            {
                Part fp = b.Of(s.trim, Group.Reveal, false);
                float px0 = centre.x - w * 0.5f, px1 = centre.x + w * 0.5f, py0 = centre.y - h * 0.5f, py1 = centre.y + h * 0.5f, z = kz + paneZ + 0.002f;
                Quad(b, fp, new Vector3((ox0 + px0) * 0.5f, (oy0 + oy1) * 0.5f, z), Vector3.forward, Vector3.left, (px0 - ox0) * 0.5f, (oy1 - oy0) * 0.5f, s.mpu);
                Quad(b, fp, new Vector3((px1 + ox1) * 0.5f, (oy0 + oy1) * 0.5f, z), Vector3.forward, Vector3.left, (ox1 - px1) * 0.5f, (oy1 - oy0) * 0.5f, s.mpu);
                Quad(b, fp, new Vector3((px0 + px1) * 0.5f, (py1 + oy1) * 0.5f, z), Vector3.forward, Vector3.left, (px1 - px0) * 0.5f, (oy1 - py1) * 0.5f, s.mpu);
                Quad(b, fp, new Vector3((px0 + px1) * 0.5f, (oy0 + py0) * 0.5f, z), Vector3.forward, Vector3.left, (px1 - px0) * 0.5f, (py0 - oy0) * 0.5f, s.mpu);
            }
            // reveals: jambs, head and sill from the kit plane back to the pane (the flat walls only)
            if (wp.ownReveals) continue;
            float d = -paneZ, zc = kz - d * 0.5f;
            float oh = (oy1 - oy0) * 0.5f, ow = (ox1 - ox0) * 0.5f, oyc = (oy0 + oy1) * 0.5f, oxc = (ox0 + ox1) * 0.5f;
            Part rp = quest ? wallPart : revealPart;
            Quad(b, rp, new Vector3(ox0, oyc, zc), Vector3.right, Vector3.back, d * 0.5f, oh, s.mpu);
            Quad(b, rp, new Vector3(ox1, oyc, zc), Vector3.left, Vector3.forward, d * 0.5f, oh, s.mpu);
            Quad(b, rp, new Vector3(oxc, oy1, zc), Vector3.down, Vector3.right, ow, d * 0.5f, s.mpu);
            Quad(b, rp, new Vector3(oxc, oy0, zc), Vector3.up, Vector3.right, ow, d * 0.5f, s.mpu);
        }
    }

    private static void Downpipe(Kit b, Style s, Vector3 at, float yBottom, float yTop)
    {
        TestDriveKitCatalogue.Piece lite = P("gutter", "pipe_lite");
        if (lite == null) return;
        TestDriveKitCatalogue.Piece funnel = quest ? null : P("gutter", "modular_metal_gutter_funnel");
        TestDriveKitCatalogue.Piece outlet = quest ? null : P("gutter", "modular_metal_gutter_outlet");
        Quaternion turn = Quaternion.Euler(0f, 180f, 0f);
        float runTop = yTop, runBottom = yBottom;
        if (funnel != null)
        {
            Vector3 fc = (funnel.boundsMin + funnel.boundsMax) * 0.5f;
            float fy = yTop - funnel.boundsMax.y;
            Piece(b, funnel, Matrix4x4.TRS(at + new Vector3(0f, fy, 0f), turn, Vector3.one) * Matrix4x4.Translate(new Vector3(-fc.x, 0f, -fc.z)), s, Group.Static, !quest);
            runTop = fy + funnel.boundsMin.y + 0.02f;
        }
        if (outlet != null)
        {
            Vector3 oc = (outlet.boundsMin + outlet.boundsMax) * 0.5f;
            float oy = yBottom - outlet.boundsMin.y;
            Piece(b, outlet, Matrix4x4.TRS(at + new Vector3(0f, oy, 0f), turn, Vector3.one) * Matrix4x4.Translate(new Vector3(-oc.x, 0f, -oc.z)), s, Group.Static, !quest);
            runBottom = oy + outlet.boundsMax.y - 0.02f;
        }
        float length = runTop - runBottom;
        if (length <= 0.1f) return;
        int count = Mathf.Max(1, Mathf.CeilToInt(length / 1.0f));
        float seg = length / count;
        for (int i = 0; i < count; i++)
            Piece(b, lite, Matrix4x4.TRS(at + new Vector3(0f, runBottom + i * seg, 0f), Quaternion.identity, new Vector3(1f, seg, 1f)), s, Group.Static, !quest);
        pipes++;
    }

    private static void FireEscape(Kit b, Style s, bool right, float xe, float kz, float y0, float storey, int upper)
    {
        TestDriveKitCatalogue.Piece platform = P("fireescape", "modular_fire_escape_platform_middle");
        TestDriveKitCatalogue.Piece railing = P("fireescape", "modular_fire_escape_railing_middle");
        TestDriveKitCatalogue.Piece stairs = P("fireescape", "modular_fire_escape_stairs");
        TestDriveKitCatalogue.Piece bottomPlatform = P("fireescape", "modular_fire_escape_platform_bottom") ?? platform;
        TestDriveKitCatalogue.Piece bottomRailing = P("fireescape", "modular_fire_escape_railing_bottom") ?? railing;
        TestDriveKitCatalogue.Piece ladder = P("fireescape", "modular_fire_escape_ladder_bottom");
        if (platform == null || railing == null || stairs == null) return;
        // The escape's own frame: wall at its platform's back (min z), out along +z, centred on the platform.
        float sign = right ? 1f : -1f;
        Quaternion rot = Quaternion.Euler(0f, 90f * sign, 0f);
        float cx = (platform.boundsMin.x + platform.boundsMax.x) * 0.5f;
        float back = platform.boundsMin.z;
        Vector3 origin = new Vector3(xe, 0f, kz - 3.1f);
        Matrix4x4 frame = Matrix4x4.TRS(origin, rot, Vector3.one);
        for (int k = 0; k < upper; k++)
        {
            float deck = y0 + k * storey + 0.05f;
            TestDriveKitCatalogue.Piece pf = k == 0 ? bottomPlatform : platform;
            TestDriveKitCatalogue.Piece rl = k == 0 ? bottomRailing : railing;
            Piece(b, pf, frame * Matrix4x4.Translate(new Vector3(-cx, deck - pf.boundsMax.y, -pf.boundsMin.z)), s, Group.Static, true);
            Piece(b, rl, frame * Matrix4x4.Translate(new Vector3(-cx, deck - rl.boundsMin.y, -rl.boundsMin.z)), s, Group.Static, true);
            if (k < upper - 1)
            {
                float scaleY = storey / Mathf.Max(0.5f, stairs.size.y);
                float mirror = k % 2 == 0 ? 1f : -1f;
                Piece(b, stairs, frame * Matrix4x4.TRS(new Vector3(0f, deck, -stairs.boundsMin.z), Quaternion.identity, new Vector3(mirror, scaleY, 1f))
                                 * Matrix4x4.Translate(new Vector3(-(stairs.boundsMin.x + stairs.boundsMax.x) * 0.5f, -stairs.boundsMin.y, 0f)), s, Group.Static, true);
            }
        }
        if (ladder != null)
        {
            float deck = y0 + 0.05f;
            float length = Mathf.Max(1f, deck - 2.2f);
            float scaleY = length / Mathf.Max(0.5f, ladder.size.y);
            float pz = platform.boundsMax.z - back - 0.12f;
            Piece(b, ladder, frame * Matrix4x4.TRS(new Vector3(-1.9f, deck + 1.0f - length, pz), Quaternion.identity, new Vector3(1f, scaleY, 1f))
                             * Matrix4x4.Translate(new Vector3(-(ladder.boundsMin.x + ladder.boundsMax.x) * 0.5f, -ladder.boundsMin.y, -(ladder.boundsMin.z + ladder.boundsMax.z) * 0.5f)), s, Group.Static, true);
        }
        fireEscapes++;
    }

    /// <summary>Switches off what the skin covers; returns how many renderers.</summary>
    private static int Hide(Transform bt, Matrix4x4 toLocal, Vector3 mc, float width, float fz, float y0, float y1, bool left, bool right, float wrap)
    {
        int count = 0;
        foreach (Renderer r in bt.GetComponentsInChildren<Renderer>(true))
        {
            if (!r.enabled) continue;
            string name = r.name;
            if (name == "Facade Mass" || name.StartsWith("Facade Kit", System.StringComparison.Ordinal) || name.StartsWith("Kit Facade", System.StringComparison.Ordinal)) continue;
            if (name == "Continuous Floor Reveal") { r.enabled = false; count++; continue; }
            Bounds lb = LocalBounds(r.bounds, toLocal);
            if (lb.min.y < y0 - 0.1f || lb.max.y > y1 + 0.1f) continue;
            // Balconies on the skinned front, slabs and their rails (they stand out further than the band below).
            if (name.Contains("Balcony") && lb.max.z > fz - 0.05f && lb.min.z < fz + 2.5f && lb.max.x > mc.x - width * 0.5f && lb.min.x < mc.x + width * 0.5f)
            {
                r.enabled = false;
                count++;
                continue;
            }
            bool front = lb.max.z >= fz - 0.02f && lb.max.z <= fz + 0.6f && lb.min.z >= fz - 0.6f;
            bool wrapL = left && lb.max.x <= mc.x - width * 0.5f + 0.6f && lb.min.x >= mc.x - width * 0.5f - 0.6f && lb.min.z >= fz - wrap - 0.05f;
            bool wrapR = right && lb.min.x >= mc.x + width * 0.5f - 0.6f && lb.max.x <= mc.x + width * 0.5f + 0.6f && lb.min.z >= fz - wrap - 0.05f;
            if (!front && !wrapL && !wrapR) continue;
            if (lb.size.x > width * 0.9f && lb.size.z > 1f) continue;   // something spanning the building (a slab), not front detail
            r.enabled = false;
            count++;
        }
        return count;
    }

    private static void Emit(Kit b, Transform bt, Transform parent, bool generated)
    {
        var lod0 = new List<Renderer>();
        var lod1 = new List<Renderer>();
        foreach (KeyValuePair<(Material, Group), Part> pair in b.parts)
        {
            Part p = pair.Value;
            Material mat = pair.Key.Item1;
            Group g = pair.Key.Item2;
            if ((p.v.Count == 0 && p.pieces.Count == 0) || mat == null) continue;
            string label = "Kit Facade " + (g == Group.Insert ? "Inserts " : g == Group.Reveal ? "Reveals " : "") + mat.name;
            Mesh proc = null;
            if (p.v.Count > 0)
            {
                proc = new Mesh { name = label + (generated ? "" : " " + bt.name), indexFormat = IndexFormat.UInt32 };
                proc.SetVertices(p.v);
                proc.SetNormals(p.n);
                proc.SetTangents(p.t);
                proc.SetUVs(0, p.uv);
                if (p.pane != null) proc.SetUVs(2, p.pane);
                proc.SetTriangles(p.tri, 0, true);
            }
            Mesh mesh = proc;
            if (p.pieces.Count > 0)
            {
                if (proc != null) p.pieces.Add(new CombineInstance { mesh = proc, subMeshIndex = 0, transform = Matrix4x4.identity });
                mesh = new Mesh { name = label + (generated ? "" : " " + bt.name), indexFormat = IndexFormat.UInt32 };
                mesh.CombineMeshes(p.pieces.ToArray(), true, true, false);
                if (proc != null)
                {
                    if (Application.isPlaying) Object.Destroy(proc);
                    else Object.DestroyImmediate(proc);
                }
            }
            var go = new GameObject(generated ? label : label + " " + bt.name);
            go.transform.SetParent(parent, false);
            go.isStatic = true;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = mat;
            r.shadowCastingMode = !quest && p.cast && g != Group.Reveal && mat != window ? ShadowCastingMode.On : ShadowCastingMode.Off;
            r.receiveShadows = true;
            r.lightProbeUsage = LightProbeUsage.BlendProbes;
            r.reflectionProbeUsage = ReflectionProbeUsage.BlendProbes;
            int tris = (int)(mesh.GetIndexCount(0) / 3);
            if (p.pane != null && !paneLogged && p.v.Count > 0)
            {
                // One line per run on the first pane mesh: its data as the window shader will read it.
                paneLogged = true;
                Vector3 outward = (generated ? bt.localToWorldMatrix : b.m).MultiplyVector(Vector3.forward).normalized;
                Vector3 nWorld = go.transform.TransformDirection(p.n[0]);
                Vector3 tWorld = go.transform.TransformDirection(new Vector3(p.t[0].x, p.t[0].y, p.t[0].z));
                Debug.Log("[Test Drive] Kit facades: first pane on " + bt.name + ": normal " + nWorld.ToString("F2") + " (outward " + outward.ToString("F2")
                          + ", dot " + Vector3.Dot(nWorld, outward).ToString("F2") + "), tangent " + tWorld.ToString("F2") + ", data " + p.pane[0].ToString("F3")
                          + ", " + p.v.Count / 4 + " panes in the mesh, first seeds " + p.pane[0].z.ToString("F3") + " " + (p.pane.Count > 4 ? p.pane[4].z.ToString("F3") : "-")
                          + " " + (p.pane.Count > 8 ? p.pane[8].z.ToString("F3") : "-") + ".");
            }
            if (g == Group.Insert) { trisLod0 += tris; lod0.Add(r); }
            else if (g == Group.Reveal) { trisLod1 += tris; lod1.Add(r); }
            else trisStatic += tris;
            renderers++;
        }
        if (lod0.Count > 0 || lod1.Count > 0)
        {
            var holder = new GameObject("Kit Facade LOD" + (generated ? "" : " " + bt.name));
            holder.transform.SetParent(parent, false);
            holder.isStatic = true;
            foreach (Renderer r in lod0) r.transform.SetParent(holder.transform, true);
            foreach (Renderer r in lod1) r.transform.SetParent(holder.transform, true);
            LODGroup group = holder.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(0.22f, lod0.ToArray()), new LOD(0f, lod1.ToArray()) });
            group.RecalculateBounds();
        }
    }

    // ------------------------------------------------------------------ hashing (as TestDriveFacadeKit, so the rooms stay put)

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

    private static float Seed(Vector3 world)
    {
        int h = Hash(Mathf.RoundToInt(world.x * 100f), Mathf.RoundToInt(world.y * 100f), Mathf.RoundToInt(world.z * 100f));
        return (h & 0xffffff) / 16777216f;
    }
}
