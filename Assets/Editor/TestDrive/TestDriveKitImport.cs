#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using AurelleRealism;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Prepares the Poly Haven CC0 facade kits for the test drive city (TestDriveKitFacades).
/// Menu: Aurelle/Test Drive/Import Facade Kits. Batch:
///   Unity -batchmode -projectPath PROJECT -executeMethod TestDriveKitImport.Run   (exit code 0 = all done)
/// Idempotent (assets are overwritten in place, their GUIDs kept).
/// - Reads each kit's .gltf/.bin (Assets/ThirdParty/PolyHaven/&lt;id&gt;, the files glTFast imports) into the Unity frame
///   (x mirrored, as glTFast does), writes the piece table (name, triangles, submesh materials, bounds) to
///   AAC_KIT_TABLES (default: the scratch folder of the city round) and compares it with the reference tables.
/// - Piece frame: x across, y up, z out of the wall; origin at the bottom centre of the module on the wall plane.
///   Inserts (window_*, door_*) take the frame of the wall they sit in (matched by their bounds centre lying in the
///   wall's opening).
/// - Walls are simplified facet by facet: coplanar triangles of one UV island become one polygon (boundary loops,
///   collinear points dropped under 0.5 deg, holes bridged, ear-clipped), with UVs from an affine fit (rejected when
///   the fit is off by 1 mm or more on the wall); other facets keep their triangles.
/// - Glass submeshes are cut from the inserts and stored as pane rectangles, one per opening.
/// - Meshes go to Resources/TestDrive/Kit/Meshes/&lt;kit&gt;_&lt;piece&gt;.asset, the catalogue to
///   Resources/TestDrive/Kit/KitCatalogue.asset, materials (kit materials, wall re-skins at the measured UV density,
///   light trims) to Resources/TestDrive/Kit/Materials. 'Aurelle/Kit Lit' when it exists, else URP Lit.
/// </summary>
public static class TestDriveKitImport
{
    private const string MenuPath = "Aurelle/Test Drive/Import Facade Kits";
    private const string LogPrefix = "[Test Drive Kit Import] ";
    private const string PolyHaven = "Assets/ThirdParty/PolyHaven/";
    private const string OutRoot = "Assets/Resources/TestDrive/Kit";
    private const string MeshFolder = OutRoot + "/Meshes";
    private const string MaterialFolder = OutRoot + "/Materials";
    private const string CataloguePath = OutRoot + "/KitCatalogue.asset";
    private const string DefaultTables = "Temp/KitImport";
    private const string ReferenceTables = "Temp/KitImport/reference";

    private static int errors;
    private static readonly StringBuilder log = new StringBuilder();

    [MenuItem(MenuPath)]
    private static void MenuRun()
    {
        int failures = Apply();
        Debug.Log(LogPrefix + (failures == 0 ? "done" : failures + " problem(s), see the log"));
    }

    public static void Run()
    {
        int code = 1;
        try { code = Apply() == 0 ? 0 : 1; }
        catch (Exception e) { Debug.LogException(e); code = 1; }
        Debug.Log(LogPrefix + "exit " + code);
        EditorApplication.Exit(code);
    }

    private static void Fail(string message)
    {
        errors++;
        Line("ERROR " + message);
        Debug.LogError(LogPrefix + message);
    }

    private static void Line(string text)
    {
        log.AppendLine(text);
        Debug.Log(LogPrefix + text);
    }

    // =================================================================== glTF

    [Serializable] private sealed class GAttr { public int POSITION = -1, NORMAL = -1, TEXCOORD_0 = -1; }
    [Serializable] private sealed class GPrim { public GAttr attributes; public int indices = -1; public int material = -1; }
    [Serializable] private sealed class GMesh { public string name; public GPrim[] primitives; }
    [Serializable] private sealed class GNode { public string name; public int mesh = -1; public float[] translation; public float[] rotation; public float[] scale; }
    [Serializable] private sealed class GAcc { public int bufferView = -1; public int byteOffset; public int componentType; public int count; public string type; }
    [Serializable] private sealed class GView { public int buffer; public int byteOffset; public int byteLength; public int byteStride; }
    [Serializable] private sealed class GMat { public string name; }
    [Serializable] private sealed class GBuf { public string uri; }
    [Serializable] private sealed class GRoot { public GNode[] nodes; public GMesh[] meshes; public GAcc[] accessors; public GView[] bufferViews; public GMat[] materials; public GBuf[] buffers; }

    /// <summary>One primitive of a node, already in the Unity frame (x mirrored, v flipped, winding reversed).</summary>
    private sealed class Prim
    {
        public string slot;
        public Vector3[] pos, nor;
        public Vector2[] uv;
        public int[] tri;
    }

    private sealed class Node
    {
        public string name;
        public Vector3 t;
        public List<Prim> prims = new List<Prim>();
        public Bounds local;   // node-local bounds
        public int Triangles { get { int n = 0; foreach (Prim p in prims) n += p.tri.Length / 3; return n; } }
        public Bounds World => new Bounds(local.center + t, local.size);
    }

    private static List<Node> LoadKit(string id, string prefix)
    {
        string dir = PolyHaven + id + "/";
        string json = File.ReadAllText(dir + id + ".gltf");
        var root = JsonUtility.FromJson<GRoot>(json);
        byte[] bin = File.ReadAllBytes(dir + root.buffers[0].uri);
        var nodes = new List<Node>();
        foreach (GNode gn in root.nodes)
        {
            if (gn.mesh < 0 || gn.mesh >= root.meshes.Length) continue;
            if (gn.rotation != null && gn.rotation.Length == 4 && (Mathf.Abs(gn.rotation[0]) + Mathf.Abs(gn.rotation[1]) + Mathf.Abs(gn.rotation[2]) > 1e-4f))
                Fail(id + ": node " + gn.name + " is rotated (not supported)");
            var node = new Node { name = gn.name };
            if (gn.translation != null && gn.translation.Length == 3) node.t = new Vector3(-gn.translation[0], gn.translation[1], gn.translation[2]);
            bool first = true;
            foreach (GPrim gp in root.meshes[gn.mesh].primitives)
            {
                string m = gp.material >= 0 ? root.materials[gp.material].name : "none";
                if (m.StartsWith(prefix, StringComparison.Ordinal)) m = m.Substring(prefix.Length);
                var p = new Prim { slot = m };
                float[] pos = Floats(root, bin, gp.attributes.POSITION, 3);
                float[] nor = Floats(root, bin, gp.attributes.NORMAL, 3);
                float[] uv = Floats(root, bin, gp.attributes.TEXCOORD_0, 2);
                int n = pos.Length / 3;
                p.pos = new Vector3[n];
                p.nor = new Vector3[n];
                p.uv = new Vector2[n];
                for (int i = 0; i < n; i++)
                {
                    p.pos[i] = new Vector3(-pos[i * 3], pos[i * 3 + 1], pos[i * 3 + 2]);
                    p.nor[i] = nor != null ? new Vector3(-nor[i * 3], nor[i * 3 + 1], nor[i * 3 + 2]) : Vector3.forward;
                    p.uv[i] = uv != null ? new Vector2(uv[i * 2], 1f - uv[i * 2 + 1]) : Vector2.zero;
                    if (first) { node.local = new Bounds(p.pos[i], Vector3.zero); first = false; }
                    else node.local.Encapsulate(p.pos[i]);
                }
                int[] idx = Ints(root, bin, gp.indices);
                p.tri = new int[idx.Length];
                for (int i = 0; i + 2 < idx.Length; i += 3)
                {
                    p.tri[i] = idx[i];
                    p.tri[i + 1] = idx[i + 2];
                    p.tri[i + 2] = idx[i + 1];
                }
                node.prims.Add(p);
            }
            nodes.Add(node);
        }
        return nodes;
    }

    private static int Components(string type) => type == "SCALAR" ? 1 : type == "VEC2" ? 2 : type == "VEC3" ? 3 : type == "VEC4" ? 4 : 1;

    private static float[] Floats(GRoot root, byte[] bin, int accessor, int want)
    {
        if (accessor < 0) return null;
        GAcc a = root.accessors[accessor];
        GView v = root.bufferViews[a.bufferView];
        int c = Components(a.type);
        int stride = v.byteStride > 0 ? v.byteStride : c * 4;
        var result = new float[a.count * want];
        for (int i = 0; i < a.count; i++)
            for (int k = 0; k < want && k < c; k++)
                result[i * want + k] = BitConverter.ToSingle(bin, v.byteOffset + a.byteOffset + i * stride + k * 4);
        return result;
    }

    private static int[] Ints(GRoot root, byte[] bin, int accessor)
    {
        GAcc a = root.accessors[accessor];
        GView v = root.bufferViews[a.bufferView];
        var result = new int[a.count];
        int o = v.byteOffset + a.byteOffset;
        for (int i = 0; i < a.count; i++)
        {
            switch (a.componentType)
            {
                case 5125: result[i] = (int)BitConverter.ToUInt32(bin, o + i * 4); break;
                case 5123: result[i] = BitConverter.ToUInt16(bin, o + i * 2); break;
                default: result[i] = bin[o + i]; break;
            }
        }
        return result;
    }

    // =================================================================== the kits

    private sealed class KitDef
    {
        public string id, key, prefix;
        public float metresPerUv = 3f;
    }

    private static readonly KitDef[] Kits =
    {
        new KitDef { id = "modular_urban_apartments_facade", key = "apartment", prefix = "modular_urban_apartments_facade_" },
        new KitDef { id = "modular_factory_facade", key = "factory", prefix = "modular_factory_facade_" },
        new KitDef { id = "modular_metal_gutter", key = "gutter", prefix = "" },
        new KitDef { id = "modular_fire_escape", key = "fireescape", prefix = "" },
    };

    /// <summary>Pieces the city uses (the rest is listed in the tables but not saved, so it does not ship).</summary>
    private static bool Wanted(string kit, string name)
    {
        if (kit == "gutter" || kit == "fireescape") return true;
        if (name.Contains("angled") || name.Contains("corner_small") || name.StartsWith("door", StringComparison.Ordinal)
            || name.StartsWith("wall_door", StringComparison.Ordinal) || name.StartsWith("base", StringComparison.Ordinal)
            || name.Contains("garage") || name.StartsWith("dado_door", StringComparison.Ordinal))
            return false;
        return true;
    }

    private static string Family(string kit, string name)
    {
        if (kit == "gutter") return "gutter";
        if (kit == "fireescape") return "fire escape";
        if (name.StartsWith("wall_pier", StringComparison.Ordinal)) return "pier";
        if (name.StartsWith("wall_standard_corner", StringComparison.Ordinal)) return "corner";
        if (name.StartsWith("wall_", StringComparison.Ordinal)) return "wall";
        if (name.StartsWith("window_", StringComparison.Ordinal) || name.StartsWith("door_", StringComparison.Ordinal)) return "insert";
        if (name.StartsWith("cornice", StringComparison.Ordinal)) return "cornice";
        if (name.StartsWith("crown", StringComparison.Ordinal)) return "crown";
        if (name.StartsWith("dado", StringComparison.Ordinal)) return "dado";
        if (name.StartsWith("base", StringComparison.Ordinal)) return "base";
        return "other";
    }

    /// <summary>The module origin's x in node-local coordinates: the middle of a 3 m (or 2 m) module, 0 for ends,
    /// piers and the loose gutter and fire escape parts.</summary>
    private static float OriginX(string kit, Node n)
    {
        if (kit == "gutter" || kit == "fireescape") return 0f;
        float min = n.local.min.x, max = n.local.max.x;
        if (n.name.StartsWith("window_", StringComparison.Ordinal) || n.name.StartsWith("door_", StringComparison.Ordinal)) return 1.5f;
        if (max - min > 1.8f && min > -0.2f) return max > 2.5f ? 1.5f : 1.0f;
        return 0f;
    }

    // =================================================================== apply

    private static int Apply()
    {
        errors = 0;
        log.Length = 0;
        EnsureFolder(MeshFolder);
        EnsureFolder(MaterialFolder);
        string tables = Environment.GetEnvironmentVariable("AAC_KIT_TABLES");
        if (string.IsNullOrEmpty(tables)) tables = DefaultTables;

        var catalogue = AssetDatabase.LoadAssetAtPath<TestDriveKitCatalogue>(CataloguePath);
        if (catalogue == null)
        {
            catalogue = ScriptableObject.CreateInstance<TestDriveKitCatalogue>();
            AssetDatabase.CreateAsset(catalogue, CataloguePath);
        }
        catalogue.pieces.Clear();
        Dictionary<string, Material> materials = Materials();

        foreach (KitDef kit in Kits)
        {
            List<Node> nodes;
            try { nodes = LoadKit(kit.id, kit.prefix); }
            catch (Exception e) { Fail(kit.id + ": cannot read the glTF (" + e.Message + ")"); continue; }
            Table(kit, nodes, tables);

            // UV density of the wall material, measured on wall_standard_standard.
            Node standard = nodes.Find(n => n.name.StartsWith("wall_standard_standard", StringComparison.Ordinal));
            if (standard != null)
            {
                kit.metresPerUv = MetresPerUv(standard.prims[0]);
                Line(kit.key + ": wall UV density " + kit.metresPerUv.ToString("0.000", CultureInfo.InvariantCulture) + " m per UV unit (on " + standard.name + ")");
                if (kit.key == "apartment") catalogue.apartmentMetresPerUv = kit.metresPerUv;
                else if (kit.key == "factory") catalogue.factoryMetresPerUv = kit.metresPerUv;
            }

            // Walls first (simplified; their openings found), then the inserts matched to them.
            var pieceOf = new Dictionary<Node, TestDriveKitCatalogue.Piece>();
            var simplified = new Dictionary<Node, List<Prim>>();
            var openings = new Dictionary<Node, List<Rect>>();
            var reveals = new Dictionary<Node, bool>();
            long before = 0, after = 0;
            foreach (Node n in nodes)
            {
                if (!Wanted(kit.key, n.name) || !n.name.StartsWith("wall_", StringComparison.Ordinal)) continue;
                var prims = new List<Prim>();
                var holes = new List<Rect>();
                bool own = false;
                foreach (Prim p in n.prims)
                {
                    var stats = new SimplifyStats();
                    Prim s = Simplify(p, kit.metresPerUv, holes, stats);
                    prims.Add(s);
                    own |= stats.ownReveals;
                    before += p.tri.Length / 3;
                    after += s.tri.Length / 3;
                    Line(kit.key + " " + n.name + " (" + p.slot + "): " + p.tri.Length / 3 + " -> " + s.tri.Length / 3 + " triangles; facets " + stats.facets
                         + ", simplified " + stats.simplified + " (" + stats.simplifiedTriangles + " tris), kept " + stats.kept + " (" + stats.keptTriangles + " tris)"
                         + (stats.uvRejected > 0 ? ", UV fit rejected on " + stats.uvRejected : "") + ", openings " + holes.Count + (own ? ", own reveals" : ""));
                }
                simplified[n] = prims;
                openings[n] = holes;
                reveals[n] = own;
            }
            Line(kit.key + ": walls " + before + " -> " + after + " triangles after simplification");

            // Insert matching.
            var insertOf = new Dictionary<Node, Node>();
            foreach (Node w in simplified.Keys)
            {
                if (!w.name.StartsWith("wall_window_", StringComparison.Ordinal) && !w.name.StartsWith("wall_door_", StringComparison.Ordinal)) continue;
                string family = Regex.Replace(w.name.Substring(5), @"_\d+$", "");
                Bounds wb = w.World;
                Node best = null;
                float bestD = float.MaxValue;
                foreach (Node c in nodes)
                {
                    if (!c.name.StartsWith(family + "_", StringComparison.Ordinal) || Regex.Replace(c.name, @"_\d+$", "") != family) continue;
                    Bounds cb = c.World;
                    Vector3 cc = cb.center;
                    bool inside = false;
                    foreach (Rect o in openings[w])
                        if (o.Contains(new Vector2(cc.x - w.t.x, cc.y - w.t.y))) inside = true;
                    if (!inside && (cc.x < wb.min.x || cc.x > wb.max.x || cc.y < wb.min.y || cc.y > wb.max.y)) continue;
                    if (Mathf.Abs(cc.z - wb.center.z) > 1f) continue;
                    float d = (new Vector2(cc.x, cc.y) - new Vector2(wb.center.x, wb.center.y)).sqrMagnitude + (inside ? 0f : 100f);
                    if (d < bestD) { bestD = d; best = c; }
                }
                if (best != null)
                {
                    insertOf[w] = best;
                    // An opening that runs to the module's edge is a notch, not a hole: take the insert's outline then.
                    if (openings[w].Count == 0)
                    {
                        Bounds ib = best.local;
                        Vector3 d = best.t - w.t;
                        openings[w].Add(Rect.MinMaxRect(ib.min.x + d.x, Mathf.Max(0f, ib.min.y + d.y), ib.max.x + d.x, Mathf.Min(3f, ib.max.y + d.y)));
                        Line(kit.key + " " + w.name + ": opening from the insert " + best.name);
                    }
                }
            }

            int saved = 0, inserts = 0;
            foreach (Node n in nodes)
            {
                if (!Wanted(kit.key, n.name)) continue;
                float ox = OriginX(kit.key, n);
                Node wall = null;
                foreach (KeyValuePair<Node, Node> pair in insertOf) if (pair.Value == n) wall = pair.Key;
                if (wall != null) ox = OriginX(kit.key, wall);
                Vector3 shift = new Vector3(-ox, 0f, 0f);
                var piece = new TestDriveKitCatalogue.Piece
                {
                    kit = kit.key, name = n.name, family = Family(kit.key, n.name), rawTriangles = n.Triangles,
                    insert = "", openings = new Rect[0], panes = new TestDriveKitCatalogue.Pane[0]
                };
                List<Prim> prims = simplified.TryGetValue(n, out List<Prim> s) ? s : n.prims;
                // Inserts: glass out, one pane per opening of the wall it sits in.
                var kept = new List<Prim>();
                var glass = new List<Prim>();
                foreach (Prim p in prims) (p.slot.Contains("glass") ? glass : kept).Add(p);
                if (glass.Count > 0)
                {
                    var wallOpenings = new List<Rect>();
                    if (wall != null)
                        foreach (Rect o in openings[wall])
                            wallOpenings.Add(new Rect(o.x + wall.t.x - n.t.x, o.y + wall.t.y - n.t.y, o.width, o.height));
                    piece.panes = Panes(glass, wallOpenings, shift);
                    inserts++;
                }
                if (simplified.ContainsKey(n))
                {
                    var rects = new List<Rect>();
                    foreach (Rect o in openings[n]) rects.Add(new Rect(o.x - ox, o.y, o.width, o.height));
                    piece.openings = rects.ToArray();
                    piece.ownReveals = reveals[n];
                    if (insertOf.TryGetValue(n, out Node ins))
                    {
                        piece.insert = ins.name;
                        piece.insertOffset = ins.t - n.t;   // both meshes are shifted by the wall's origin
                    }
                }
                if (kept.Count == 0) { Line(kit.key + " " + n.name + ": nothing left after the glass, skipped"); continue; }
                Mesh mesh = SaveMesh(kit.key + "_" + n.name, kept, shift, out Bounds b);
                piece.mesh = mesh;
                piece.boundsMin = b.min;
                piece.boundsMax = b.max;
                piece.size = b.size;
                piece.slots = new string[kept.Count];
                piece.materials = new Material[kept.Count];
                for (int i = 0; i < kept.Count; i++)
                {
                    piece.slots[i] = kept[i].slot;
                    materials.TryGetValue(kit.key + "/" + kept[i].slot, out piece.materials[i]);
                    if (piece.materials[i] == null) materials.TryGetValue(kit.key + "/*", out piece.materials[i]);
                }
                piece.triangles = 0;
                foreach (Prim p in kept) piece.triangles += p.tri.Length / 3;
                catalogue.pieces.Add(piece);
                saved++;
            }
            Line(kit.key + ": " + saved + " pieces saved (" + inserts + " inserts with panes), " + insertOf.Count + " walls matched to an insert");
            foreach (KeyValuePair<Node, Node> pair in insertOf)
                if (pair.Key.name.Contains("window_centered_small") || pair.Key.name.Contains("window_tall_small"))
                    Line("  " + pair.Key.name + " <- " + pair.Value.name);
        }

        // The gutter's straight pipe, elbow and hopper by name, and a light 8-sided pipe for long runs.
        foreach (string want in new[] { "modular_metal_gutter_section", "modular_metal_gutter_bend", "modular_metal_gutter_funnel", "modular_metal_gutter_outlet" })
        {
            TestDriveKitCatalogue.Piece p = catalogue.pieces.Find(x => x.kit == "gutter" && x.name == want);
            Line("gutter " + want + ": " + (p != null ? p.triangles + " triangles, bounds " + p.boundsMin.ToString("F3") + " .. " + p.boundsMax.ToString("F3") : "MISSING"));
            if (p == null) Fail("gutter piece " + want + " missing");
        }
        LitePipe(catalogue, materials);

        EditorUtility.SetDirty(catalogue);
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        Line("catalogue " + CataloguePath + ": " + catalogue.pieces.Count + " pieces");
        try { File.WriteAllText(Path.Combine(tables, "kit_import_log.txt"), log.ToString()); } catch (Exception) { }
        return errors;
    }

    // =================================================================== tables

    private static void Table(KitDef kit, List<Node> nodes, string folder)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# " + kit.id + ": " + nodes.Count + " meshes (Unity frame, node-local bounds)");
        long total = 0;
        var families = new SortedDictionary<string, List<Node>>(StringComparer.Ordinal);
        foreach (Node n in nodes)
        {
            total += n.Triangles;
            var mats = new List<string>();
            foreach (Prim p in n.prims) mats.Add(p.slot);
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "{0,-40} tris {1,6}  mats {2,-34} min {3} max {4}", n.name, n.Triangles, string.Join(",", mats),
                n.local.min.ToString("F3"), n.local.max.ToString("F3")));
            string f = Regex.Replace(Regex.Replace(n.name, @"(\.\d+)$", ""), @"_\d+$", "");
            if (!families.TryGetValue(f, out List<Node> l)) families[f] = l = new List<Node>();
            l.Add(n);
        }
        sb.AppendLine("unique meshes " + nodes.Count + " unique tris " + total);
        try { File.WriteAllText(Path.Combine(folder, "pieces_" + kit.id + ".txt"), sb.ToString()); }
        catch (Exception e) { Line("cannot write the table: " + e.Message); }

        string reference = Path.Combine(ReferenceTables, "kit_pieces_" + kit.id + ".txt");
        if (!File.Exists(reference))
        {
            Line(kit.key + ": " + nodes.Count + " meshes, " + total + " triangles (no reference table)");
            return;
        }
        int match = 0, differ = 0;
        var seen = new HashSet<string>();
        foreach (string line in File.ReadAllLines(reference))
        {
            Match m = Regex.Match(line, @"^(\S+)\s+n=\s*(\d+)\s+tris\s+(\d+)-\s*(\d+)");
            if (!m.Success) continue;
            string f = m.Groups[1].Value;
            int count = int.Parse(m.Groups[2].Value), lo = int.Parse(m.Groups[3].Value), hi = int.Parse(m.Groups[4].Value);
            seen.Add(f);
            if (!families.TryGetValue(f, out List<Node> list)) { differ++; Line(kit.key + " table: family " + f + " missing here"); continue; }
            int mlo = int.MaxValue, mhi = 0;
            foreach (Node n in list) { mlo = Mathf.Min(mlo, n.Triangles); mhi = Mathf.Max(mhi, n.Triangles); }
            if (list.Count == count && mlo == lo && mhi == hi) match++;
            else { differ++; Line(kit.key + " table: " + f + " n " + list.Count + " vs " + count + ", tris " + mlo + "-" + mhi + " vs " + lo + "-" + hi); }
        }
        foreach (string f in families.Keys) if (!seen.Contains(f)) { differ++; Line(kit.key + " table: family " + f + " not in the reference"); }
        Line(kit.key + ": " + nodes.Count + " meshes, " + total + " triangles; reference table: " + match + " families match, " + differ + " differ");
        if (differ > 0) Fail(kit.key + ": the piece table differs from the reference in " + differ + " families");
    }

    private static float MetresPerUv(Prim p)
    {
        // uv = A (x, y) + c on the wall plane: metres per UV unit from the determinant.
        double sxx = 0, sxy = 0, syy = 0, sx = 0, sy = 0, su0 = 0, su1 = 0, sv0 = 0, sv1 = 0, su = 0, sv = 0;
        int n = p.pos.Length;
        for (int i = 0; i < n; i++)
        {
            double x = p.pos[i].x, y = p.pos[i].y, u = p.uv[i].x, v = p.uv[i].y;
            sxx += x * x; sxy += x * y; syy += y * y; sx += x; sy += y;
            su0 += x * u; su1 += y * u; sv0 += x * v; sv1 += y * v; su += u; sv += v;
        }
        double[,] m = { { sxx, sxy, sx }, { sxy, syy, sy }, { sx, sy, n } };
        double[] a = Solve3(m, new[] { su0, su1, su }), b = Solve3(m, new[] { sv0, sv1, sv });
        if (a == null || b == null) return 3f;
        double det = Math.Abs(a[0] * b[1] - a[1] * b[0]);
        return det > 1e-9 ? (float)(1.0 / Math.Sqrt(det)) : 3f;
    }

    private static double[] Solve3(double[,] m, double[] r)
    {
        double det = m[0, 0] * (m[1, 1] * m[2, 2] - m[1, 2] * m[2, 1]) - m[0, 1] * (m[1, 0] * m[2, 2] - m[1, 2] * m[2, 0]) + m[0, 2] * (m[1, 0] * m[2, 1] - m[1, 1] * m[2, 0]);
        if (Math.Abs(det) < 1e-12) return null;
        var x = new double[3];
        for (int c = 0; c < 3; c++)
        {
            var k = (double[,])m.Clone();
            for (int i = 0; i < 3; i++) k[i, c] = r[i];
            x[c] = (k[0, 0] * (k[1, 1] * k[2, 2] - k[1, 2] * k[2, 1]) - k[0, 1] * (k[1, 0] * k[2, 2] - k[1, 2] * k[2, 0]) + k[0, 2] * (k[1, 0] * k[2, 1] - k[1, 1] * k[2, 0])) / det;
        }
        return x;
    }

    // =================================================================== simplification

    private sealed class SimplifyStats
    {
        public int facets, simplified, kept, simplifiedTriangles, keptTriangles, uvRejected;
        public bool ownReveals;
    }

    private struct V2 { public double x, y; public V2(double x, double y) { this.x = x; this.y = y; } }

    private static double Cross(V2 o, V2 a, V2 b) => (a.x - o.x) * (b.y - o.y) - (a.y - o.y) * (b.x - o.x);

    private static double Area(List<int> loop, Dictionary<int, V2> p)
    {
        double s = 0;
        for (int i = 0; i < loop.Count; i++)
        {
            V2 a = p[loop[i]], b = p[loop[(i + 1) % loop.Count]];
            s += a.x * b.y - a.y * b.x;
        }
        return s * 0.5;
    }

    private static int Find(int[] parent, int x)
    {
        while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; }
        return x;
    }

    /// <summary>Facet-wise simplification of one primitive; adds the openings found on the front plane (z = 0,
    /// facing +z) to <paramref name="openings"/>.</summary>
    private static Prim Simplify(Prim src, float metresPerUv, List<Rect> openings, SimplifyStats stats)
    {
        int tc = src.tri.Length / 3;
        var fn = new Vector3[tc];
        var fd = new double[tc];
        var area = new double[tc];
        for (int t = 0; t < tc; t++)
        {
            Vector3 a = src.pos[src.tri[t * 3]], b = src.pos[src.tri[t * 3 + 1]], c = src.pos[src.tri[t * 3 + 2]];
            Vector3 n = Vector3.Cross(b - a, c - a);
            area[t] = n.magnitude;
            fn[t] = area[t] > 1e-12 ? n / (float)area[t] : Vector3.zero;
            fd[t] = Vector3.Dot(fn[t], a);
        }
        // Plane clusters, largest triangles first.
        var order = new List<int>();
        for (int t = 0; t < tc; t++) order.Add(t);
        order.Sort((x, y) => area[y].CompareTo(area[x]));
        var planeN = new List<Vector3>();
        var planeD = new List<double>();
        var plane = new int[tc];
        foreach (int t in order)
        {
            plane[t] = -1;
            if (area[t] < 1e-12) continue;
            for (int k = 0; k < planeN.Count; k++)
                if (Vector3.Dot(planeN[k], fn[t]) > 0.99996f && Math.Abs(planeD[k] - fd[t]) < 0.002) { plane[t] = k; break; }
            if (plane[t] < 0) { planeN.Add(fn[t]); planeD.Add(fd[t]); plane[t] = planeN.Count - 1; }
        }
        // UV islands: triangles sharing (unwelded) vertices.
        int vc = src.pos.Length;
        var parent = new int[vc];
        for (int i = 0; i < vc; i++) parent[i] = i;
        for (int t = 0; t < tc; t++)
        {
            int ra = Find(parent, src.tri[t * 3]);
            parent[Find(parent, src.tri[t * 3 + 1])] = ra;
            parent[Find(parent, src.tri[t * 3 + 2])] = Find(parent, ra);
        }
        var islands = new Dictionary<long, List<int>>();
        var islandOrder = new List<long>();
        for (int t = 0; t < tc; t++)
        {
            if (plane[t] < 0) continue;
            long key = (long)plane[t] * 4000000L + Find(parent, src.tri[t * 3]);
            if (!islands.TryGetValue(key, out List<int> l)) { islands[key] = l = new List<int>(); islandOrder.Add(key); }
            l.Add(t);
        }
        // Welded ids by position (0.1 mm).
        var weld = new Dictionary<Vector3Int, int>();
        var wid = new int[vc];
        var rep = new List<int>();
        for (int i = 0; i < vc; i++)
        {
            Vector3 p = src.pos[i];
            var k = new Vector3Int(Mathf.RoundToInt(p.x * 10000f), Mathf.RoundToInt(p.y * 10000f), Mathf.RoundToInt(p.z * 10000f));
            if (!weld.TryGetValue(k, out int w)) { w = rep.Count; weld[k] = w; rep.Add(i); }
            wid[i] = w;
        }
        foreach (Vector3 p in src.pos) if (p.z < -0.01f) { stats.ownReveals = true; break; }

        var oP = new List<Vector3>();
        var oN = new List<Vector3>();
        var oU = new List<Vector2>();
        var oT = new List<int>();
        var rawMap = new Dictionary<int, int>();
        void Raw(List<int> tris)
        {
            foreach (int t in tris)
                for (int k = 0; k < 3; k++)
                {
                    int v = src.tri[t * 3 + k];
                    if (!rawMap.TryGetValue(v, out int nv))
                    {
                        nv = oP.Count;
                        rawMap[v] = nv;
                        oP.Add(src.pos[v]); oN.Add(src.nor[v]); oU.Add(src.uv[v]);
                    }
                    oT.Add(nv);
                }
            stats.kept++;
            stats.keptTriangles += tris.Count;
        }

        foreach (long key in islandOrder)
        {
            List<int> tl = islands[key];
            stats.facets++;
            if (tl.Count < 4) { Raw(tl); continue; }
            Vector3 n = planeN[(int)(key / 4000000L)];
            Vector3 e1 = Mathf.Abs(n.y) < 0.9f ? Vector3.Cross(n, Vector3.up).normalized : Vector3.Cross(n, Vector3.right).normalized;
            Vector3 e2 = Vector3.Cross(n, e1);
            // Affine UV fit in the plane: uv = A (s, t, 1).
            var verts = new HashSet<int>();
            foreach (int t in tl) { verts.Add(src.tri[t * 3]); verts.Add(src.tri[t * 3 + 1]); verts.Add(src.tri[t * 3 + 2]); }
            double sss = 0, sst = 0, stt = 0, ss = 0, st = 0, cnt = 0, us = 0, ut = 0, u1 = 0, vs = 0, vt = 0, v1 = 0;
            Vector3 normalSum = Vector3.zero;
            foreach (int v in verts)
            {
                double s = Vector3.Dot(src.pos[v], e1), t = Vector3.Dot(src.pos[v], e2);
                double u = src.uv[v].x, w = src.uv[v].y;
                sss += s * s; sst += s * t; stt += t * t; ss += s; st += t; cnt++;
                us += s * u; ut += t * u; u1 += u; vs += s * w; vt += t * w; v1 += w;
                normalSum += src.nor[v];
            }
            double[,] m = { { sss, sst, ss }, { sst, stt, st }, { ss, st, cnt } };
            double[] fu = Solve3(m, new[] { us, ut, u1 }), fv = Solve3(m, new[] { vs, vt, v1 });
            if (fu == null || fv == null) { Raw(tl); continue; }
            double err = 0;
            foreach (int v in verts)
            {
                double s = Vector3.Dot(src.pos[v], e1), t = Vector3.Dot(src.pos[v], e2);
                err = Math.Max(err, Math.Abs(fu[0] * s + fu[1] * t + fu[2] - src.uv[v].x));
                err = Math.Max(err, Math.Abs(fv[0] * s + fv[1] * t + fv[2] - src.uv[v].y));
            }
            if (err * metresPerUv > 0.001) { stats.uvRejected++; Raw(tl); continue; }

            // Boundary loops on welded ids.
            var edges = new HashSet<long>();
            foreach (int t in tl)
                for (int k = 0; k < 3; k++)
                {
                    long a = wid[src.tri[t * 3 + k]], b = wid[src.tri[t * 3 + (k + 1) % 3]];
                    edges.Add(a * 1000000L + b);
                }
            var next = new Dictionary<int, int>();
            bool bad = false;
            foreach (long e in edges)
            {
                int a = (int)(e / 1000000L), b = (int)(e % 1000000L);
                if (edges.Contains((long)b * 1000000L + a)) continue;
                if (next.ContainsKey(a)) { bad = true; break; }
                next[a] = b;
            }
            if (bad || next.Count < 3) { Raw(tl); continue; }
            var p2 = new Dictionary<int, V2>();
            foreach (int w in next.Keys)
            {
                Vector3 p = src.pos[rep[w]];
                p2[w] = new V2(Vector3.Dot(p, e1), Vector3.Dot(p, e2));
            }
            var loops = new List<List<int>>();
            var seen = new HashSet<int>();
            foreach (int s0 in next.Keys)
            {
                if (seen.Contains(s0)) continue;
                var loop = new List<int>();
                int c = s0;
                while (!seen.Contains(c))
                {
                    seen.Add(c);
                    loop.Add(c);
                    if (!next.TryGetValue(c, out c)) { bad = true; break; }
                }
                if (bad || c != s0) { bad = true; break; }
                loops.Add(loop);
            }
            if (bad) { Raw(tl); continue; }
            // Collinear points out.
            foreach (List<int> loop in loops)
            {
                bool changed = true;
                while (changed && loop.Count > 3)
                {
                    changed = false;
                    for (int i = 0; i < loop.Count; i++)
                    {
                        V2 a = p2[loop[(i + loop.Count - 1) % loop.Count]], b = p2[loop[i]], c = p2[loop[(i + 1) % loop.Count]];
                        double ux = b.x - a.x, uy = b.y - a.y, wx = c.x - b.x, wy = c.y - b.y;
                        double la = Math.Sqrt(ux * ux + uy * uy), lb = Math.Sqrt(wx * wx + wy * wy);
                        double turn = Math.Atan2(Math.Abs(ux * wy - uy * wx), ux * wx + uy * wy) * 180.0 / Math.PI;
                        if (la < 1e-6 || lb < 1e-6 || turn < 0.5) { loop.RemoveAt(i); changed = true; break; }
                    }
                }
            }
            // Triangle winding relative to (e1, e2).
            int t0 = tl[0];
            var tw = new List<int> { wid[src.tri[t0 * 3]], wid[src.tri[t0 * 3 + 1]], wid[src.tri[t0 * 3 + 2]] };
            var tp = new Dictionary<int, V2>();
            foreach (int w in tw) { Vector3 p = src.pos[rep[w]]; tp[w] = new V2(Vector3.Dot(p, e1), Vector3.Dot(p, e2)); }
            bool ccw = Area(tw, tp) > 0;
            var outers = new List<List<int>>();
            var holes = new List<List<int>>();
            foreach (List<int> loop in loops)
            {
                double a = Area(loop, p2);
                if (!ccw) { loop.Reverse(); a = -a; }
                (a > 0 ? outers : holes).Add(loop);
            }
            var groups = new List<KeyValuePair<List<int>, List<List<int>>>>();
            foreach (List<int> o in outers) groups.Add(new KeyValuePair<List<int>, List<List<int>>>(o, new List<List<int>>()));
            foreach (List<int> h in holes)
            {
                V2 p = p2[h[0]];
                KeyValuePair<List<int>, List<List<int>>> owner = default;
                double best = double.MaxValue;
                foreach (var g in groups)
                {
                    if (!Inside(p, g.Key, p2)) continue;
                    double a = Math.Abs(Area(g.Key, p2));
                    if (a < best) { best = a; owner = g; }
                }
                if (owner.Key == null) { bad = true; break; }
                owner.Value.Add(h);
            }
            if (bad || outers.Count == 0) { Raw(tl); continue; }
            var newTris = new List<int>();
            foreach (var g in groups)
            {
                var poly = new List<int>(g.Key);
                var hs = new List<List<int>>(g.Value);
                hs.Sort((a, b) => MaxX(b, p2).CompareTo(MaxX(a, p2)));
                foreach (List<int> h in hs)
                {
                    poly = Bridge(poly, h, p2);
                    if (poly == null) { bad = true; break; }
                }
                if (bad) break;
                if (!EarClip(poly, p2, newTris)) { bad = true; break; }
            }
            if (bad || newTris.Count / 3 >= tl.Count) { Raw(tl); continue; }
            // Openings on the front plane.
            if (n.z > 0.99f && Math.Abs(planeD[(int)(key / 4000000L)]) < 0.01)
                foreach (var g in groups)
                    foreach (List<int> h in g.Value)
                    {
                        float x0 = float.MaxValue, x1 = float.MinValue, y0 = float.MaxValue, y1 = float.MinValue;
                        foreach (int w in h) { Vector3 p = src.pos[rep[w]]; x0 = Mathf.Min(x0, p.x); x1 = Mathf.Max(x1, p.x); y0 = Mathf.Min(y0, p.y); y1 = Mathf.Max(y1, p.y); }
                        if (x1 - x0 > 0.2f && y1 - y0 > 0.2f) openings.Add(Rect.MinMaxRect(x0, y0, x1, y1));
                    }
            Vector3 nrm = normalSum.normalized;
            var map = new Dictionary<int, int>();
            for (int i = 0; i < newTris.Count; i += 3)
            {
                // Ear clipping gives counter-clockwise triangles in (e1, e2): flip them when the original ran the other way.
                for (int k = 0; k < 3; k++)
                {
                    int w = newTris[i + (ccw ? k : (3 - k) % 3)];
                    if (!map.TryGetValue(w, out int nv))
                    {
                        nv = oP.Count;
                        map[w] = nv;
                        Vector3 p = src.pos[rep[w]];
                        double s = Vector3.Dot(p, e1), t = Vector3.Dot(p, e2);
                        oP.Add(p);
                        oN.Add(nrm);
                        oU.Add(new Vector2((float)(fu[0] * s + fu[1] * t + fu[2]), (float)(fv[0] * s + fv[1] * t + fv[2])));
                    }
                    oT.Add(nv);
                }
            }
            stats.simplified++;
            stats.simplifiedTriangles += newTris.Count / 3;
        }
        return new Prim { slot = src.slot, pos = oP.ToArray(), nor = oN.ToArray(), uv = oU.ToArray(), tri = oT.ToArray() };
    }

    private static double MaxX(List<int> loop, Dictionary<int, V2> p)
    {
        double m = double.MinValue;
        foreach (int w in loop) m = Math.Max(m, p[w].x);
        return m;
    }

    private static bool Inside(V2 p, List<int> loop, Dictionary<int, V2> pts)
    {
        bool c = false;
        for (int i = 0; i < loop.Count; i++)
        {
            V2 a = pts[loop[(i + loop.Count - 1) % loop.Count]], b = pts[loop[i]];
            if ((a.y > p.y) != (b.y > p.y))
            {
                double x = a.x + (p.y - a.y) / (b.y - a.y) * (b.x - a.x);
                if (x > p.x) c = !c;
            }
        }
        return c;
    }

    private static bool InTri(V2 p, V2 a, V2 b, V2 c)
    {
        double d1 = Cross(a, b, p), d2 = Cross(b, c, p), d3 = Cross(c, a, p);
        bool neg = d1 < -1e-12 || d2 < -1e-12 || d3 < -1e-12;
        bool pos = d1 > 1e-12 || d2 > 1e-12 || d3 > 1e-12;
        return !(neg && pos);
    }

    /// <summary>Joins a hole (opposite orientation) to the polygon through its rightmost point (Eberly).</summary>
    private static List<int> Bridge(List<int> outer, List<int> hole, Dictionary<int, V2> p)
    {
        int m = 0;
        for (int k = 1; k < hole.Count; k++)
            if (p[hole[k]].x > p[hole[m]].x || (p[hole[k]].x == p[hole[m]].x && p[hole[k]].y < p[hole[m]].y)) m = k;
        V2 M = p[hole[m]];
        int n = outer.Count, vi = -1;
        double bx = double.MaxValue;
        bool onEdge = false;
        int edge = -1;
        V2 I = default;
        for (int i = 0; i < n; i++)
        {
            V2 a = p[outer[i]], b = p[outer[(i + 1) % n]];
            if ((a.y - M.y) * (b.y - M.y) > 0) continue;
            if (a.y == b.y)
            {
                if (a.y != M.y) continue;
                if (a.x >= M.x && a.x - M.x < bx) { bx = a.x - M.x; vi = i; onEdge = false; }
                if (b.x >= M.x && b.x - M.x < bx) { bx = b.x - M.x; vi = (i + 1) % n; onEdge = false; }
                continue;
            }
            double t = (M.y - a.y) / (b.y - a.y), x = a.x + t * (b.x - a.x);
            if (x < M.x - 1e-12) continue;
            if (x - M.x < bx)
            {
                bx = x - M.x;
                if (t <= 1e-12) { vi = i; onEdge = false; }
                else if (t >= 1 - 1e-12) { vi = (i + 1) % n; onEdge = false; }
                else { onEdge = true; edge = i; I = new V2(x, M.y); }
            }
        }
        if (onEdge)
        {
            int a = edge, b = (edge + 1) % n;
            vi = p[outer[a]].x > p[outer[b]].x ? a : b;
            V2 P = p[outer[vi]];
            double bestAngle = double.MaxValue, bestDist = double.MaxValue;
            int pick = -1;
            for (int k = 0; k < n; k++)
            {
                if (k == vi) continue;
                V2 q = p[outer[k]], prev = p[outer[(k + n - 1) % n]], nxt = p[outer[(k + 1) % n]];
                if (Cross(prev, q, nxt) > 0) continue;   // convex
                if (!(InTri(q, M, I, P) || InTri(q, M, P, I))) continue;
                double ang = Math.Abs(Math.Atan2(q.y - M.y, q.x - M.x)), d = (q.x - M.x) * (q.x - M.x) + (q.y - M.y) * (q.y - M.y);
                if (ang < bestAngle - 1e-12 || (Math.Abs(ang - bestAngle) <= 1e-12 && d < bestDist)) { bestAngle = ang; bestDist = d; pick = k; }
            }
            if (pick >= 0) vi = pick;
        }
        if (vi < 0) return null;
        var result = new List<int>(outer.Count + hole.Count + 2);
        for (int k = 0; k <= vi; k++) result.Add(outer[k]);
        for (int k = 0; k < hole.Count; k++) result.Add(hole[(m + k) % hole.Count]);
        result.Add(hole[m]);
        result.Add(outer[vi]);
        for (int k = vi + 1; k < n; k++) result.Add(outer[k]);
        return result;
    }

    private static bool EarClip(List<int> poly, Dictionary<int, V2> p, List<int> output)
    {
        var idx = new List<int>(poly);
        int guard = 0;
        while (idx.Count > 3 && guard++ < 100000)
        {
            int n = idx.Count;
            bool found = false;
            for (int i = 0; i < n; i++)
            {
                int a = idx[(i + n - 1) % n], b = idx[i], c = idx[(i + 1) % n];
                V2 A = p[a], B = p[b], C = p[c];
                if (Cross(A, B, C) <= 1e-14) continue;
                bool ok = true;
                foreach (int k in idx)
                {
                    if (k == a || k == b || k == c) continue;
                    V2 Q = p[k];
                    if ((Q.x == A.x && Q.y == A.y) || (Q.x == B.x && Q.y == B.y) || (Q.x == C.x && Q.y == C.y)) continue;
                    if (InTri(Q, A, B, C)) { ok = false; break; }
                }
                if (!ok) continue;
                output.Add(a); output.Add(b); output.Add(c);
                idx.RemoveAt(i);
                found = true;
                break;
            }
            if (found) continue;
            for (int i = 0; i < idx.Count; i++)
            {
                int a = idx[(i + idx.Count - 1) % idx.Count], b = idx[i], c = idx[(i + 1) % idx.Count];
                if (Math.Abs(Cross(p[a], p[b], p[c])) <= 1e-14) { idx.RemoveAt(i); found = true; break; }
            }
            if (!found) return false;
        }
        if (idx.Count == 3) { output.Add(idx[0]); output.Add(idx[1]); output.Add(idx[2]); }
        return true;
    }

    // =================================================================== panes, meshes

    private static TestDriveKitCatalogue.Pane[] Panes(List<Prim> glass, List<Rect> openings, Vector3 shift)
    {
        int groups = Mathf.Max(1, openings.Count);
        var min = new Vector3[groups];
        var max = new Vector3[groups];
        var any = new bool[groups];
        foreach (Prim g in glass)
            for (int t = 0; t + 2 < g.tri.Length; t += 3)
            {
                Vector3 c = (g.pos[g.tri[t]] + g.pos[g.tri[t + 1]] + g.pos[g.tri[t + 2]]) / 3f;
                int k = 0;
                for (int o = 0; o < openings.Count; o++)
                    if (openings[o].Contains(new Vector2(c.x, c.y))) { k = o; break; }
                for (int j = 0; j < 3; j++)
                {
                    Vector3 p = g.pos[g.tri[t + j]];
                    if (!any[k]) { min[k] = max[k] = p; any[k] = true; }
                    else { min[k] = Vector3.Min(min[k], p); max[k] = Vector3.Max(max[k], p); }
                }
            }
        var panes = new List<TestDriveKitCatalogue.Pane>();
        for (int k = 0; k < groups; k++)
        {
            if (!any[k]) continue;
            panes.Add(new TestDriveKitCatalogue.Pane
            {
                centre = new Vector3((min[k].x + max[k].x) * 0.5f, (min[k].y + max[k].y) * 0.5f, min[k].z) + shift,
                size = new Vector2(max[k].x - min[k].x, max[k].y - min[k].y)
            });
        }
        return panes.ToArray();
    }

    private static Mesh SaveMesh(string name, List<Prim> prims, Vector3 shift, out Bounds bounds)
    {
        string path = MeshFolder + "/" + name + ".asset";
        var pos = new List<Vector3>();
        var nor = new List<Vector3>();
        var uv = new List<Vector2>();
        var subs = new List<int[]>();
        foreach (Prim p in prims)
        {
            int b = pos.Count;
            foreach (Vector3 v in p.pos) pos.Add(v + shift);
            nor.AddRange(p.nor);
            uv.AddRange(p.uv);
            var t = new int[p.tri.Length];
            for (int i = 0; i < t.Length; i++) t[i] = p.tri[i] + b;
            subs.Add(t);
        }
        Mesh mesh = AssetDatabase.LoadAssetAtPath<Mesh>(path);
        bool create = mesh == null;
        if (create) mesh = new Mesh();
        mesh.Clear();
        mesh.name = name;
        mesh.indexFormat = pos.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
        mesh.SetVertices(pos);
        mesh.SetNormals(nor);
        mesh.SetUVs(0, uv);
        mesh.subMeshCount = subs.Count;
        for (int i = 0; i < subs.Count; i++) mesh.SetTriangles(subs[i], i, false);
        mesh.RecalculateBounds();
        mesh.RecalculateTangents();
        mesh.UploadMeshData(false);
        if (create) AssetDatabase.CreateAsset(mesh, path);
        else EditorUtility.SetDirty(mesh);
        bounds = mesh.bounds;
        return AssetDatabase.LoadAssetAtPath<Mesh>(path);
    }

    /// <summary>An 8-sided 1 m pipe with the section's radius and UVs taken from its nearest vertices.</summary>
    private static void LitePipe(TestDriveKitCatalogue catalogue, Dictionary<string, Material> materials)
    {
        TestDriveKitCatalogue.Piece section = catalogue.pieces.Find(x => x.kit == "gutter" && x.name == "modular_metal_gutter_section");
        if (section == null || section.mesh == null) return;
        Vector3 c = (section.boundsMin + section.boundsMax) * 0.5f;
        float radius = Mathf.Min(section.size.x, section.size.z) * 0.5f;
        Vector3[] sv = section.mesh.vertices;
        Vector2[] su = section.mesh.uv;
        const int sides = 8;
        var pos = new List<Vector3>();
        var nor = new List<Vector3>();
        var uv = new List<Vector2>();
        var tri = new List<int>();
        for (int i = 0; i <= sides; i++)
        {
            float a = i * Mathf.PI * 2f / sides;
            var dir = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
            for (int j = 0; j < 2; j++)
            {
                float y = j == 0 ? 0f : 1f;
                var p = new Vector3(dir.x * radius, y, dir.z * radius);
                // nearest original vertex at a mid height (avoids the couplers at the ends) for u; v spans the run
                Vector3 probe = new Vector3(c.x + dir.x * radius, section.boundsMin.y + section.size.y * (0.3f + 0.4f * y), c.z + dir.z * radius);
                int best = 0;
                float bd = float.MaxValue;
                for (int k = 0; k < sv.Length; k++)
                {
                    float d = (sv[k] - probe).sqrMagnitude;
                    if (d < bd) { bd = d; best = k; }
                }
                pos.Add(p);
                nor.Add(dir);
                uv.Add(su[best]);
            }
        }
        for (int i = 0; i < sides; i++)
        {
            int b0 = i * 2, t0 = b0 + 1, b1 = b0 + 2, t1 = b0 + 3;
            tri.Add(b0); tri.Add(t0); tri.Add(t1);
            tri.Add(b0); tri.Add(t1); tri.Add(b1);
        }
        var prim = new Prim { slot = section.slots[0], pos = pos.ToArray(), nor = nor.ToArray(), uv = uv.ToArray(), tri = tri.ToArray() };
        Mesh mesh = SaveMesh("gutter_pipe_lite", new List<Prim> { prim }, Vector3.zero, out Bounds b);
        catalogue.pieces.Add(new TestDriveKitCatalogue.Piece
        {
            kit = "gutter", name = "pipe_lite", family = "gutter", mesh = mesh, materials = section.materials, slots = section.slots,
            size = b.size, boundsMin = b.min, boundsMax = b.max, insert = "", openings = new Rect[0], panes = new TestDriveKitCatalogue.Pane[0],
            triangles = tri.Count / 3, rawTriangles = section.triangles
        });
        Line("gutter pipe_lite: " + tri.Count / 3 + " triangles, radius " + radius.ToString("0.000", CultureInfo.InvariantCulture) + " (section " + section.triangles + ")");
    }

    // =================================================================== materials

    private const string KitLitName = "Aurelle/Kit Lit";

    private static Dictionary<string, Material> Materials()
    {
        var map = new Dictionary<string, Material>();
        Shader shader = Shader.Find(KitLitName);
        bool kitLit = shader != null && !ShaderUtil.ShaderHasError(shader);
        if (!kitLit) shader = Shader.Find("Universal Render Pipeline/Lit");
        Line("materials on '" + shader.name + "'" + (kitLit ? "" : " ('" + KitLitName + "' not there yet)"));
        string apt = PolyHaven + "modular_urban_apartments_facade/textures/modular_urban_apartments_facade_";
        string fac = PolyHaven + "modular_factory_facade/textures/modular_factory_facade_";
        string gut = PolyHaven + "modular_metal_gutter/textures/modular_metal_gutter_";
        string fir = PolyHaven + "modular_fire_escape/textures/modular_fire_escape_";
        var white = Color.white;
        var light = new Color(0.75f, 0.72f, 0.66f, 1f);
        map["apartment/plaster"] = Kit("Kit_Apartment_Plaster", shader, apt + "plaster", "2k", white, 1f, 1f);
        map["apartment/objects"] = Kit("Kit_Apartment_Objects", shader, apt + "objects", "2k", white, 1f, 0.3f);
        map["apartment/trim_01"] = Kit("Kit_Apartment_Trim01", shader, apt + "trim_01", "2k", white, 1f, 0.6f);
        map["apartment/trim_02"] = Kit("Kit_Apartment_Trim02", shader, apt + "trim_02", "2k", white, 1f, 0.6f);
        map["apartment/*"] = map["apartment/trim_01"];
        map["apartment/trim_01 light"] = Kit("Kit_Apartment_Trim01_Light", shader, apt + "trim_01", "2k", light, 1f, 0.6f, true);
        map["apartment/trim_02 light"] = Kit("Kit_Apartment_Trim02_Light", shader, apt + "trim_02", "2k", light, 1f, 0.6f, true);
        map["factory/brick"] = Kit("Kit_Factory_Brick", shader, fac + "brick", "2k", white, 1f, 1f);
        map["factory/windows"] = Kit("Kit_Factory_Windows", shader, fac + "windows", "2k", white, 1f, 0.3f);
        map["factory/trim_01"] = Kit("Kit_Factory_Trim01", shader, fac + "trim_01", "2k", white, 1f, 0.6f);
        map["factory/*"] = map["factory/trim_01"];
        map["factory/trim_01 light"] = Kit("Kit_Factory_Trim01_Light", shader, fac + "trim_01", "2k", light, 1f, 0.6f, true);
        map["gutter/modular_metal_gutter"] = Kit("Kit_Gutter", shader, gut.TrimEnd('_'), "2k", white, 1f, 0.3f);
        map["gutter/*"] = map["gutter/modular_metal_gutter"];
        map["fireescape/modular_fire_escape_01"] = Kit("Kit_FireEscape_01", shader, fir + "01", "1k", white, 1f, 0.3f);
        map["fireescape/modular_fire_escape_02"] = Kit("Kit_FireEscape_02", shader, fir + "02", "1k", white, 1f, 0.3f);
        map["fireescape/*"] = map["fireescape/modular_fire_escape_01"];
        // Wall re-skins: tiling = metres per UV / tile size (the kits' walls run 3.0 m per UV unit).
        float mpu = 3f;
        map["reskin/beige_wall_001"] = Reskin("Kit_Wall_BeigeWall001", shader, "beige_wall_001", "beige_wall_001_diff_2k.jpg", "beige_wall_001_nor_gl_2k.jpg", mpu / 3.0f);
        map["reskin/white_stucco"] = Reskin("Kit_Wall_WhiteStucco", shader, "white_stucco", "white_stucco_diff_1k.jpg", "white_stucco_nor_gl_1k.jpg", mpu / 2.0f);
        map["reskin/red_bricks_04"] = Reskin("Kit_Wall_RedBricks04", shader, "red_bricks_04", "red_bricks_04_diff_2k.jpg", "red_bricks_04_nor_gl_2k.jpg", mpu / 2.5f);
        map["reskin/brick_wall_001"] = Reskin("Kit_Wall_BrickWall001", shader, "brick_wall_001", "brick_wall_001_diffuse_2k.jpg", "brick_wall_001_nor_gl_2k.jpg", mpu / 3.0f);
        return map;
    }

    private static Texture2D Tex(string path, InteriorTexKind kind, int pc, int android)
    {
        if (AssetImporter.GetAtPath(path) == null) AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
        if (AssetImporter.GetAtPath(path) == null) { Fail("missing texture " + path); return null; }
        InteriorAssets.ConfigureTexture(path, kind, pc, android);
        return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
    }

    private static Material Kit(string name, Shader shader, string stem, string res, Color tint, float scale, float weather, bool tinted = false)
    {
        Texture2D diff = Tex(stem + "_diff_" + res + ".jpg", InteriorTexKind.Color, 2048, 1024);
        Texture2D nor = Tex(stem + "_nor_gl_" + res + ".jpg", InteriorTexKind.Normal, 2048, 1024);
        Texture2D mask = Tex(stem + "_mask_1k.png", InteriorTexKind.Mask, 1024, 1024);
        return Setup(name, shader, diff, nor, mask, tint, scale, weather);
    }

    private static Material Reskin(string name, Shader shader, string id, string diffName, string norName, float tiling)
    {
        string dir = PolyHaven + id + "/";
        Texture2D diff = AssetDatabase.LoadAssetAtPath<Texture2D>(dir + diffName);
        Texture2D nor = AssetDatabase.LoadAssetAtPath<Texture2D>(dir + norName);
        Texture2D mask = AssetDatabase.LoadAssetAtPath<Texture2D>(dir + id + "_mask_1k.png");
        if (diff == null) Fail("missing " + dir + diffName);
        Material m = Setup(name, shader, diff, nor, mask, Color.white, tiling, 1f);
        Line(name + ": tiling " + tiling.ToString("0.###", CultureInfo.InvariantCulture));
        return m;
    }

    private static Material Setup(string name, Shader shader, Texture2D diff, Texture2D nor, Texture2D mask, Color tint, float tiling, float weather)
    {
        string path = MaterialFolder + "/" + name + ".mat";
        Material m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m == null)
        {
            m = new Material(shader) { name = name };
            AssetDatabase.CreateAsset(m, path);
            m = AssetDatabase.LoadAssetAtPath<Material>(path);
        }
        if (m.shader != shader) m.shader = shader;
        m.SetFloat("_WorkflowMode", 1f);
        m.SetTexture("_BaseMap", diff);
        m.SetTextureScale("_BaseMap", new Vector2(tiling, tiling));
        m.SetTextureOffset("_BaseMap", Vector2.zero);
        m.SetColor("_BaseColor", tint);
        m.SetTexture("_BumpMap", nor);
        m.SetFloat("_BumpScale", 1f);
        m.SetTexture("_MetallicGlossMap", mask);
        m.SetTexture("_OcclusionMap", mask);
        m.SetFloat("_OcclusionStrength", mask != null ? 1f : 0f);
        m.SetFloat("_SmoothnessTextureChannel", 0f);
        m.SetFloat("_Smoothness", 1f);
        m.SetFloat("_Metallic", mask != null ? 1f : 0f);
        m.SetFloat("_ClearCoatMask", weather);
        m.SetFloat("_ClearCoatSmoothness", 0f);
        m.SetFloat("_Cull", 2f);
        m.SetFloat("_SpecularHighlights", 1f);
        m.SetFloat("_EnvironmentReflections", 1f);
        m.SetFloat("_ReceiveShadows", 1f);
        m.enableInstancing = true;
        m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.EmissiveIsBlack;
        m.shaderKeywords = new string[0];
        if (nor != null) m.EnableKeyword("_NORMALMAP");
        if (mask != null) { m.EnableKeyword("_METALLICSPECGLOSSMAP"); m.EnableKeyword("_OCCLUSIONMAP"); }
        EditorUtility.SetDirty(m);
        return m;
    }

    private static void EnsureFolder(string path)
    {
        if (AssetDatabase.IsValidFolder(path)) return;
        string parent = Path.GetDirectoryName(path).Replace('\\', '/');
        EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
    }
}
#endif
