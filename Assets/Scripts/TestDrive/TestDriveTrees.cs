using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Real trees for the district. The environment builder plants "Street Tree" stand-ins (a cylinder trunk and three
/// sphere canopies); at load each one keeps its collider but stops rendering, and a generated tree takes its place:
/// branching trunk, thousands of alpha-tested leaf cards (ez-tree, MIT). Three oak models, chosen by position so the
/// same street always looks the same, each scaled to 7.5-11 m and turned at random.
/// - Leaves: one copy of Resources/TestDrive/Trees/Leaves.mat (URP Lit, alpha clip with alpha to coverage, both sides)
///   per source leaf material, carrying that model's leaf texture.
/// - Bark: Resources/TestDrive/Trees/Bark_Platanus.mat (Poly Haven bark_platanus, CC0) on the trunks and branches.
/// - A soft canopy: once per leaf mesh, a copy whose normals lean 80 % towards "out of the crown" (from a point a little
///   below the crown's centre), so the crown shades as one volume instead of a scatter of flat cards.
/// - On a PC half as many leaf cards again (copies of existing cards, turned up to 35 degrees, scaled 0.8-1.1 and moved a
///   little), and each tree disappears below 1.2 % of the screen height. On the headset the leaves cast no shadows,
///   the trees disappear below 3.5 %, and every seventh leaf card is left out so the trees cost no more triangles than the
///   four models (one of them a sparse aspen) did before.
/// - Shrubs: the builder's 'Trimmed Evergreen Shrub' spheres stop rendering; a bush of leaf cards (60, 30 on the
///   headset) fills each sphere's ellipsoid, the bushes merged per 40 m cell.
/// - Once the city is built (<see cref="DressStreetTrees"/>, called by <see cref="TestDriveStreetDressing"/>): every street
///   tree varied by position (scale 0.8-1.25, turn, one of three leaf tints), gaps and shifts in the long rows, tree grates
///   in paving, hedges, and on the headset one soft shade blob per tree in place of the leaf shadows.
/// </summary>
public static class TestDriveTrees
{
    private static readonly string[] Models = { "TestDrive/Trees/oak_a", "TestDrive/Trees/oak_b", "TestDrive/Trees/oak_c" };
    private const float DesktopCull = 0.012f, QuestCull = 0.035f, ShrubCell = 40f, LeafShade = 0.8f;
    // On the headset one leaf card in seven is left out: the three oaks have more leaves than the aspen they replace, and
    // the 47 trees then stay under the triangles of the previous four-model mix (road audit, TREES line).
    private const int QuestDropEvery = 7;

    public static int Replaced { get; private set; }
    public static int ShrubsReplaced { get; private set; }

    private static Material leafTemplate, bark, shrubLeaves;
    private static readonly Dictionary<Material, Material> leafCopies = new Dictionary<Material, Material>();
    private static readonly Dictionary<Mesh, Mesh> canopies = new Dictionary<Mesh, Mesh>();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        Replaced = 0;
        ShrubsReplaced = 0;
        leafTemplate = bark = shrubLeaves = null;
        leafCopies.Clear();
        canopies.Clear();
    }

    public static void ReplaceStreetTrees()
    {
        var prefabs = new List<GameObject>();
        var heights = new List<float>();
        var bases = new List<float>();
        for (int i = 0; i < Models.Length; i++)
        {
            GameObject model = Resources.Load<GameObject>(Models[i]);
            if (model == null) continue;
            Bounds b;
            if (!ModelBounds(model, out b) || b.size.y < 0.01f) continue;
            prefabs.Add(model);
            heights.Add(b.size.y);
            bases.Add(b.min.y);
        }
        if (prefabs.Count == 0)
        {
            Debug.LogWarning("[Test Drive] No tree models in Resources/TestDrive/Trees; the street trees stay as they are.");
            return;
        }
        bool quest = QualitySettings.GetQualityLevel() <= 1 || Application.platform == RuntimePlatform.Android;
        leafTemplate = Resources.Load<Material>("TestDrive/Trees/Leaves");
        bark = Resources.Load<Material>("TestDrive/Trees/Bark_Platanus");
        var stand = new List<Transform>();
        foreach (Transform t in Object.FindObjectsByType<Transform>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            if (t.name == "Street Tree" && t.Find("Tapered Tree Trunk") != null) stand.Add(t);

        int triangles = 0;
        foreach (Transform tree in stand)
        {
            if (tree.Find("Generated Tree") != null) continue;
            float height = 0f;
            foreach (Renderer r in tree.GetComponentsInChildren<Renderer>(true))
            {
                height = Mathf.Max(height, r.bounds.max.y - tree.position.y);
                r.enabled = false;
            }
            Vector3 p = tree.position;
            int hash = Mathf.Abs(Mathf.RoundToInt(p.x * 7.13f) * 73856093 ^ Mathf.RoundToInt(p.z * 3.71f) * 19349663);
            var random = new System.Random(hash);
            int pick = random.Next(prefabs.Count);
            float target = Mathf.Clamp(height * 1.35f, 7.5f, 11f) * (0.9f + 0.2f * (float)random.NextDouble());
            GameObject copy = Object.Instantiate(prefabs[pick], tree, false);
            copy.name = "Generated Tree";
            Transform ct = copy.transform;
            ct.rotation = Quaternion.Euler(0f, (float)random.NextDouble() * 360f, 0f);
            Vector3 parentScale = tree.lossyScale;
            float s = target / heights[pick];
            ct.localScale = new Vector3(s / Mathf.Max(1e-4f, parentScale.x), s / Mathf.Max(1e-4f, parentScale.y), s / Mathf.Max(1e-4f, parentScale.z));
            // Trunk base on the stand-in's root (the ground).
            ct.position = tree.position - Vector3.up * (bases[pick] * s);
            foreach (Collider c in copy.GetComponentsInChildren<Collider>(true)) Object.Destroy(c);
            var renderers = copy.GetComponentsInChildren<Renderer>(true);
            foreach (Renderer r in renderers)
            {
                bool leaves = r.name.ToLowerInvariant().Contains("lea") || HasMaskedMaterial(r);
                MeshFilter filter = r.GetComponent<MeshFilter>();
                if (leaves)
                {
                    if (filter != null && filter.sharedMesh != null) filter.sharedMesh = Canopy(filter.sharedMesh, quest);
                    r.sharedMaterials = LeafMaterials(r.sharedMaterials);
                }
                else if (bark != null) r.sharedMaterials = BarkMaterials(r.sharedMaterials);
                if (filter != null && filter.sharedMesh != null) triangles += TriangleCount(filter.sharedMesh);
                r.shadowCastingMode = quest && leaves ? ShadowCastingMode.Off : ShadowCastingMode.On;
                r.receiveShadows = !quest;
                r.lightProbeUsage = LightProbeUsage.BlendProbes;
            }
            LODGroup lod = copy.AddComponent<LODGroup>();
            lod.SetLODs(new[] { new LOD(quest ? QuestCull : DesktopCull, renderers) });
            lod.RecalculateBounds();
            Replaced++;
        }
        if (Replaced > 0)
            Debug.Log("[Test Drive] " + Replaced + " street trees replaced with generated trees (" + triangles + " triangles in all, " +
                      (Replaced > 0 ? triangles / Replaced : 0) + " a tree; " + (quest ? "headset" : "PC") + ").");
        ReplaceShrubs(quest);
    }

    private static int TriangleCount(Mesh mesh)
    {
        long n = 0;
        for (int i = 0; i < mesh.subMeshCount; i++) n += mesh.GetIndexCount(i);
        return (int)(n / 3);
    }

    private static bool HasMaskedMaterial(Renderer r)
    {
        foreach (Material m in r.sharedMaterials)
            if (m != null && (m.IsKeywordEnabled("_ALPHATEST_ON") || m.name.ToLowerInvariant().Contains("lea"))) return true;
        return false;
    }

    // ------------------------------------------------------------------ materials

    private static Material[] LeafMaterials(Material[] source)
    {
        var result = new Material[source.Length];
        for (int i = 0; i < source.Length; i++) result[i] = LeafMaterial(source[i]);
        return result;
    }

    /// <summary>The leaf template with this model's leaf texture and tint; one copy per source material.</summary>
    private static Material LeafMaterial(Material source)
    {
        if (source == null || leafTemplate == null) return source;
        if (leafCopies.TryGetValue(source, out Material copy)) return copy;
        Texture texture = MainTexture(source);
        if (texture == null)
        {
            leafCopies[source] = source;
            return source;
        }
        copy = new Material(leafTemplate) { name = "Leaves (" + source.name + ")" };
        copy.SetTexture("_BaseMap", texture);
        if (copy.HasProperty("_MainTex")) copy.SetTexture("_MainTex", texture);
        Color tint = Color.white;
        if (source.HasProperty("baseColorFactor")) tint = source.GetColor("baseColorFactor");
        else if (source.HasProperty("_BaseColor")) tint = source.GetColor("_BaseColor");
        // The crown-shaped normals turn most cards towards the sky and the sun, so the canopy catches about 1.6 times the
        // light it did with the cards' own normals; a darker tint keeps it the deep green of a real crown.
        tint *= LeafShade;
        tint.a = 1f;
        copy.SetColor("_BaseColor", tint);
        leafCopies[source] = copy;
        return copy;
    }

    private static Texture MainTexture(Material m)
    {
        foreach (string name in new[] { "baseColorTexture", "_BaseMap", "_MainTex", "_BaseColorMap" })
            if (m.HasProperty(name) && m.GetTexture(name) != null) return m.GetTexture(name);
        foreach (string name in m.GetTexturePropertyNames())
            if (m.GetTexture(name) != null) return m.GetTexture(name);
        return null;
    }

    private static Material[] BarkMaterials(Material[] source)
    {
        var result = new Material[source.Length];
        for (int i = 0; i < source.Length; i++)
        {
            string n = source[i] != null ? source[i].name.ToLowerInvariant() : "";
            result[i] = n.Contains("bark") || n.Contains("trunk") || n.Contains("branch") ? bark : source[i];
        }
        return result;
    }

    // ------------------------------------------------------------------ canopy

    /// <summary>
    /// The leaf mesh with crown-shaped normals; on a PC with half as many cards again, on the headset with every seventh card
    /// left out. Made once per source mesh.
    /// </summary>
    private static Mesh Canopy(Mesh source, bool quest)
    {
        if (canopies.TryGetValue(source, out Mesh made)) return made;
        if (!source.isReadable || source.subMeshCount != 1)
        {
            canopies[source] = source;
            return source;
        }
        Vector3[] v = source.vertices;
        Vector3[] n = source.normals;
        Vector2[] uv = source.uv;
        int[] tris = source.triangles;
        if (n == null || n.Length != v.Length || uv == null || uv.Length != v.Length)
        {
            canopies[source] = source;
            return source;
        }
        // The cards: triangles joined by shared vertices.
        int[] parent = new int[v.Length];
        for (int i = 0; i < parent.Length; i++) parent[i] = i;
        for (int t = 0; t < tris.Length; t += 3)
        {
            Union(parent, tris[t], tris[t + 1]);
            Union(parent, tris[t], tris[t + 2]);
        }
        var cardOf = new Dictionary<int, int>();
        var cardTris = new List<List<int>>();
        for (int t = 0; t < tris.Length; t += 3)
        {
            int root = Find(parent, tris[t]);
            if (!cardOf.TryGetValue(root, out int card))
            {
                card = cardTris.Count;
                cardOf[root] = card;
                cardTris.Add(new List<int>());
            }
            cardTris[card].Add(t);
        }

        var outV = new List<Vector3>(v.Length * 3 / 2);
        var outN = new List<Vector3>(v.Length * 3 / 2);
        var outUv = new List<Vector2>(v.Length * 3 / 2);
        var outT = new List<int>(tris.Length * 3 / 2);
        var map = new Dictionary<int, int>();
        var random = new System.Random(source.vertexCount);
        for (int card = 0; card < cardTris.Count; card++)
        {
            if (quest && card % QuestDropEvery == QuestDropEvery - 1) continue;
            map.Clear();
            foreach (int t in cardTris[card])
                for (int k = 0; k < 3; k++)
                {
                    int i = tris[t + k];
                    if (!map.TryGetValue(i, out int o))
                    {
                        o = outV.Count;
                        map[i] = o;
                        outV.Add(v[i]);
                        outN.Add(n[i]);
                        outUv.Add(uv[i]);
                    }
                    outT.Add(o);
                }
            if (quest || random.NextDouble() >= 0.5) continue;
            // A copy of the card: turned about its centre up to 35 degrees, scaled 0.8-1.1, moved up to half its radius.
            Vector3 centre = Vector3.zero;
            foreach (int i in map.Keys) centre += v[i];
            centre /= Mathf.Max(1, map.Count);
            float radius = 0f;
            foreach (int i in map.Keys) radius = Mathf.Max(radius, (v[i] - centre).magnitude);
            Vector3 axis = new Vector3((float)random.NextDouble() - 0.5f, (float)random.NextDouble() - 0.5f, (float)random.NextDouble() - 0.5f);
            if (axis.sqrMagnitude < 1e-4f) axis = Vector3.up;
            Quaternion turn = Quaternion.AngleAxis((float)random.NextDouble() * 35f, axis.normalized);
            float scale = 0.8f + 0.3f * (float)random.NextDouble();
            Vector3 shift = new Vector3((float)random.NextDouble() - 0.5f, (float)random.NextDouble() - 0.5f, (float)random.NextDouble() - 0.5f) * radius;
            var copyMap = new Dictionary<int, int>();
            foreach (int t in cardTris[card])
                for (int k = 0; k < 3; k++)
                {
                    int i = tris[t + k];
                    if (!copyMap.TryGetValue(i, out int o))
                    {
                        o = outV.Count;
                        copyMap[i] = o;
                        outV.Add(centre + shift + turn * ((v[i] - centre) * scale));
                        outN.Add(turn * n[i]);
                        outUv.Add(uv[i]);
                    }
                    outT.Add(o);
                }
        }
        // Normals leaning out of the crown, from a point 15 % of the crown's height below its centre.
        Bounds b = source.bounds;
        Vector3 c = b.center - new Vector3(0f, 0.15f * b.size.y, 0f);
        for (int i = 0; i < outV.Count; i++)
        {
            Vector3 radial = outV[i] - c;
            Vector3 normal = outN[i].sqrMagnitude > 1e-8f ? outN[i].normalized : Vector3.up;
            outN[i] = radial.sqrMagnitude > 1e-8f ? Vector3.Lerp(normal, radial.normalized, 0.8f).normalized : normal;
        }
        var mesh = new Mesh { name = source.name + (quest ? " (soft, headset)" : " (soft, dense)") };
        if (outV.Count > 65000) mesh.indexFormat = IndexFormat.UInt32;
        mesh.SetVertices(outV);
        mesh.SetNormals(outN);
        mesh.SetUVs(0, outUv);
        mesh.SetTriangles(outT, 0);
        mesh.RecalculateBounds();
        canopies[source] = mesh;
        return mesh;
    }

    private static int Find(int[] parent, int i)
    {
        while (parent[i] != i)
        {
            parent[i] = parent[parent[i]];
            i = parent[i];
        }
        return i;
    }

    private static void Union(int[] parent, int a, int b)
    {
        a = Find(parent, a);
        b = Find(parent, b);
        if (a != b) parent[b] = a;
    }

    // ------------------------------------------------------------------ shrubs

    /// <summary>
    /// The builder's 'Trimmed Evergreen Shrub' spheres become bushes of leaf cards (the oak leaves, a darker evergreen
    /// tint): 60 double-sided cards (30 on the headset) inside each sphere's ellipsoid, normals pointing out of it, merged
    /// into one mesh per 40 m cell.
    /// </summary>
    private static void ReplaceShrubs(bool quest)
    {
        Material leaves = null;
        foreach (Material m in leafCopies.Values)
            if (m != null && m.shader == (leafTemplate != null ? leafTemplate.shader : null)) { leaves = m; break; }
        if (leaves == null) return;
        if (shrubLeaves == null)
        {
            shrubLeaves = new Material(leaves) { name = "Shrub Leaves" };
            shrubLeaves.SetColor("_BaseColor", new Color(0.42f, 0.52f, 0.36f, 1f));
        }
        var cells = new Dictionary<Vector2Int, List<Renderer>>();
        foreach (Renderer r in Object.FindObjectsByType<Renderer>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            if (r.name != "Trimmed Evergreen Shrub" || !r.enabled) continue;
            Vector3 p = r.transform.position;
            var key = new Vector2Int(Mathf.FloorToInt(p.x / ShrubCell), Mathf.FloorToInt(p.z / ShrubCell));
            if (!cells.TryGetValue(key, out List<Renderer> list)) cells[key] = list = new List<Renderer>();
            list.Add(r);
        }
        if (cells.Count == 0) return;
        var root = new GameObject("Test Drive Shrubs").transform;
        int cards = quest ? 30 : 60;
        foreach (var pair in cells)
        {
            var v = new List<Vector3>();
            var n = new List<Vector3>();
            var uv = new List<Vector2>();
            var t = new List<int>();
            Vector3 origin = new Vector3((pair.Key.x + 0.5f) * ShrubCell, 0f, (pair.Key.y + 0.5f) * ShrubCell);
            foreach (Renderer r in pair.Value)
            {
                Transform s = r.transform;
                Vector3 centre = s.position - origin;
                Vector3 radii = s.lossyScale * 0.5f;
                var random = new System.Random(Mathf.RoundToInt(s.position.x * 13f) ^ Mathf.RoundToInt(s.position.z * 7f));
                float size = Mathf.Clamp((radii.x + radii.y + radii.z) * 0.55f, 0.3f, 0.9f);
                for (int k = 0; k < cards; k++)
                {
                    // A point in the upper part of the ellipsoid, mostly near its surface.
                    Vector3 d = RandomDirection(random);
                    if (d.y < -0.35f) d.y = -d.y * 0.5f;
                    d.Normalize();
                    float reach = 0.55f + 0.4f * Mathf.Sqrt((float)random.NextDouble());
                    Vector3 local = Vector3.Scale(d * reach, radii);
                    Quaternion facing = Quaternion.LookRotation(Vector3.Slerp(d, RandomDirection(random), 0.45f).normalized + new Vector3(0f, 0.001f, 0f), Vector3.up)
                                        * Quaternion.Euler(0f, 0f, (float)random.NextDouble() * 360f);
                    float half = size * (0.4f + 0.25f * (float)random.NextDouble());
                    int b = v.Count;
                    for (int c = 0; c < 4; c++)
                    {
                        Vector3 corner = new Vector3(c == 1 || c == 2 ? half : -half, c >= 2 ? half : -half, 0f);
                        Vector3 p = local + facing * corner;
                        v.Add(centre + p);
                        Vector3 outward = new Vector3(p.x / Mathf.Max(0.05f, radii.x), p.y / Mathf.Max(0.05f, radii.y), p.z / Mathf.Max(0.05f, radii.z));
                        n.Add(outward.sqrMagnitude > 1e-6f ? outward.normalized : Vector3.up);
                        uv.Add(new Vector2(c == 1 || c == 2 ? 1f : 0f, c >= 2 ? 1f : 0f));
                    }
                    t.Add(b); t.Add(b + 2); t.Add(b + 1);
                    t.Add(b); t.Add(b + 3); t.Add(b + 2);
                }
                r.enabled = false;
                ShrubsReplaced++;
            }
            var mesh = new Mesh { name = "Shrub Foliage " + pair.Key };
            if (v.Count > 65000) mesh.indexFormat = IndexFormat.UInt32;
            mesh.SetVertices(v);
            mesh.SetNormals(n);
            mesh.SetUVs(0, uv);
            mesh.SetTriangles(t, 0);
            mesh.RecalculateBounds();
            var go = new GameObject("Shrub Foliage");
            go.transform.SetParent(root, false);
            go.transform.position = origin;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = shrubLeaves;
            renderer.shadowCastingMode = quest ? ShadowCastingMode.Off : ShadowCastingMode.On;
            renderer.receiveShadows = !quest;
            renderer.lightProbeUsage = LightProbeUsage.BlendProbes;
        }
        Debug.Log("[Test Drive] " + ShrubsReplaced + " shrubs replaced with leaf bushes (" + cells.Count + " meshes, " + cards + " cards each).");
    }

    private static Vector3 RandomDirection(System.Random random)
    {
        float z = (float)random.NextDouble() * 2f - 1f, a = (float)random.NextDouble() * Mathf.PI * 2f, r = Mathf.Sqrt(1f - z * z);
        return new Vector3(r * Mathf.Cos(a), z, r * Mathf.Sin(a));
    }

    private static bool ModelBounds(GameObject model, out Bounds bounds)
    {
        bounds = new Bounds();
        bool found = false;
        Matrix4x4 toRoot = model.transform.worldToLocalMatrix;
        foreach (MeshFilter filter in model.GetComponentsInChildren<MeshFilter>(true))
        {
            if (filter.sharedMesh == null) continue;
            Bounds b = TestDriveWheelRig.CarBox(toRoot * filter.transform.localToWorldMatrix, filter.sharedMesh.bounds);
            if (!found) { bounds = b; found = true; }
            else bounds.Encapsulate(b);
        }
        return found;
    }
    // ------------------------------------------------------------------ street dressing (TestDriveStreetDressing)

    public static int Varied { get; private set; }
    public static int Scaled { get; private set; }
    public static int Removed { get; private set; }
    public static int Shifted { get; private set; }
    public static int Grates { get; private set; }
    public static int Blobs { get; private set; }
    public static float HedgeMetres { get; private set; }
    private static Material hedgeLeaves;
    private static readonly Dictionary<(Material, int), Material> tinted = new Dictionary<(Material, int), Material>();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetDressing()
    {
        Varied = Scaled = Removed = Shifted = Grates = Blobs = 0;
        HedgeMetres = 0f;
        hedgeLeaves = null;
        tinted.Clear();
    }

    /// <summary>The leaf material for hedges and planter shrubs: a copy of a tree leaf material in a dark clipped-hedge green.</summary>
    public static Material HedgeLeaves()
    {
        if (hedgeLeaves != null) return hedgeLeaves;
        Material leaves = null;
        foreach (Material m in leafCopies.Values)
            if (m != null && leafTemplate != null && m.shader == leafTemplate.shader) { leaves = m; break; }
        if (leaves == null) return null;
        hedgeLeaves = new Material(leaves) { name = "Hedge Leaves" };
        hedgeLeaves.SetColor("_BaseColor", new Color(0.36f, 0.47f, 0.3f, 1f));
        return hedgeLeaves;
    }

    private static float Hash01(Vector3 p, int salt)
    {
        unchecked
        {
            uint h = (uint)(Mathf.RoundToInt(p.x * 10f) * 73856093) ^ (uint)(Mathf.RoundToInt(p.z * 10f) * 19349663) ^ (uint)(salt * 83492791);
            h ^= h >> 13; h *= 0x5bd1e995; h ^= h >> 15;
            return (h & 0xffffff) / (float)0x1000000;
        }
    }

    /// <summary>The leaf tint multiplier of variant i (Leaves_A, B, C made by TestDriveTreeMaterials), or the same values computed.</summary>
    private static Color VariantTint(int i)
    {
        Material m = Resources.Load<Material>("TestDrive/Trees/Leaves_" + (char)('A' + i));
        if (m != null && m.HasProperty("_BaseColor")) return m.GetColor("_BaseColor");
        Vector2[] shifts = { new Vector2(-0.04f, 0.92f), new Vector2(0f, 1f), new Vector2(0.05f, 1.06f) };
        var green = new Color(0.3f, 0.42f, 0.16f);
        Color.RGBToHSV(green, out float h, out float s, out float v);
        Color c = Color.HSVToRGB(Mathf.Repeat(h + shifts[i].x, 1f), s, Mathf.Clamp01(v * shifts[i].y));
        return new Color(c.r / green.r, c.g / green.g, c.b / green.b, 1f);
    }

    private static Material Tinted(Material source, int variant, Color factor)
    {
        if (source == null || variant == 1) return source;
        if (tinted.TryGetValue((source, variant), out Material m)) return m;
        m = new Material(source) { name = source.name + " " + (char)('A' + variant) };
        Color c = source.HasProperty("_BaseColor") ? source.GetColor("_BaseColor") : Color.white;
        m.SetColor("_BaseColor", new Color(c.r * factor.r, c.g * factor.g, c.b * factor.b, c.a));
        tinted[(source, variant)] = m;
        return m;
    }

    /// <summary>
    /// Variety and ground dressing for every generated street tree, deterministic by position:
    /// - scale 0.8-1.25 and a turn about the trunk; one of three leaf tints (Leaves_A, B, C);
    /// - in the long rows along the new streets about one tree in ten left out, and others moved up to 1.5 m along the
    ///   street where the spot is free;
    /// - a 1.2 m cast-iron grate under trees standing in paving;
    /// - on the Quest, one soft shade blob per tree (diameter 0.8 of the crown, centre alpha 0.55, 0.6 m away from the
    ///   13:00 sun), all in one mesh with the contact-shade shader (the leaves cast no shadows there);
    /// - hedges 0.9 m tall and 0.7 m deep (a dark core and a shell of leaf cards) along the parks' long edges, the parking
    ///   lots and in front of residential lobbies.
    /// </summary>
    public static void DressStreetTrees(Transform cityRoot, Transform dressing, TestDriveDressingBatches batches, bool quest)
    {
        var trees = new List<Transform>();
        foreach (Transform t in Object.FindObjectsByType<Transform>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            if (t.name.StartsWith("Street Tree", System.StringComparison.Ordinal) && t.Find("Generated Tree") != null) trees.Add(t);   // and the city's copies, 'Street Tree(Clone)'
        trees.Sort((a, b) => a.position.x != b.position.x ? a.position.x.CompareTo(b.position.x) : a.position.z.CompareTo(b.position.z));
        var factors = new Color[3];
        for (int i = 0; i < 3; i++) factors[i] = VariantTint(i);
        Material grate = Resources.Load<Material>("TestDrive/Props/Props_TreeGrate");
        Vector3 sunAway = Vector3.forward;
        if (RenderSettings.sun != null)
        {
            Vector3 f = RenderSettings.sun.transform.forward;
            f.y = 0f;
            if (f.sqrMagnitude > 1e-4f) sunAway = f.normalized;
        }
        var blobV = new List<Vector3>();
        var blobC = new List<Color>();
        var blobUv = new List<Vector2>();
        var blobT = new List<int>();
        foreach (Transform tree in trees)
        {
            Vector3 p0 = tree.position;
            bool inRow = tree.parent != null && tree.parent.name == "Bins, Lanterns and Trees";
            if (inRow && Hash01(p0, 1) < 0.1f)
            {
                tree.gameObject.SetActive(false);
                Removed++;
                continue;
            }
            Transform g = tree.Find("Generated Tree");
            LODGroup lod = g.GetComponent<LODGroup>();
            // The crown's width from the size the tree was made with (renderer bounds are the merged mesh's once the
            // city has static-batched a copy).
            float crownWidth = lod != null ? Mathf.Clamp(lod.size * MaxScale(g) * 0.7f, 3f, 14f) : 6f;
            // A copy the city has static-batched keeps its place, size and turn (its mesh is merged); it still gets a
            // tint and may be left out of its row.
            bool batched = false;
            foreach (Renderer r in g.GetComponentsInChildren<Renderer>(true)) batched |= r.isPartOfStaticBatch;
            float scale = 1f;
            if (!batched)
            {
                if (inRow && Hash01(p0, 2) < 0.6f) Shift(tree);
                scale = 0.8f + 0.45f * Hash01(p0, 3);
                float drop = tree.position.y - g.position.y;
                g.localScale *= scale;
                g.position = new Vector3(g.position.x, tree.position.y - drop * scale, g.position.z);
                g.RotateAround(tree.position, Vector3.up, Hash01(p0, 4) * 360f);
                // Same cull distance as before the scale: the group's size is local and its world size grows with the
                // scale, so it shrinks by the scale (a bigger tree must not stay drawn farther away: about 13k triangles
                // each on the Quest).
                if (lod != null) lod.size /= scale;
                crownWidth *= scale;
                Scaled++;
            }
            int variant = Mathf.Min(2, (int)(Hash01(p0, 5) * 3f));
            bool any = false;
            foreach (Renderer r in g.GetComponentsInChildren<Renderer>(true))
            {
                Material[] mats = r.sharedMaterials;
                bool leaf = false;
                for (int i = 0; i < mats.Length; i++)
                {
                    if (mats[i] == null || !leafCopies.ContainsValue(mats[i])) continue;
                    leaf = true;
                    mats[i] = Tinted(mats[i], variant, factors[variant]);
                }
                if (!leaf) continue;
                r.sharedMaterials = mats;
                any = true;
            }
            Varied++;
            Vector3 p = tree.position;
            // The ground under the tree, not its own trunk collider.
            var own = tree.GetComponentsInChildren<Collider>();
            foreach (Collider c in own) c.enabled = false;
            bool grounded = Physics.Raycast(new Vector3(p.x, 3f, p.z), Vector3.down, out RaycastHit hit, 6f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            foreach (Collider c in own) c.enabled = true;
            if (grounded)
            {
                string n = hit.collider.name;
                if (grate != null && (n.Contains("Sidewalk") || n.Contains("Plaza") || n.Contains("Paving")))
                {
                    Vector3 at = new Vector3(p.x, hit.point.y + 0.006f, p.z);
                    TestDriveMeshBuilder b = batches.At(grate, at, Matrix4x4.Translate(at));
                    b.Quad(new Vector3(-0.6f, 0f, -0.6f), new Vector3(-0.6f, 0f, 0.6f), new Vector3(0.6f, 0f, 0.6f), new Vector3(0.6f, 0f, -0.6f),
                        new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(1f, 0f));
                    Grates++;
                }
                if (quest && any)
                {
                    Blob(blobV, blobC, blobUv, blobT, new Vector3(p.x, hit.point.y + 0.02f, p.z) + sunAway * 0.6f, 0.4f * crownWidth, 0.55f);
                    Blobs++;
                }
            }
        }
        if (blobV.Count > 0) ShadeMesh(dressing, blobV, blobC, blobUv, blobT);
        Hedges(cityRoot, batches, quest);
        Debug.Log("[Test Drive] Street trees: " + Varied + " varied (3 leaf tints; " + Scaled + " also scaled 0.8-1.25 and turned, the others are static-batched copies), " + Removed + " left out of long rows, " + Shifted +
                  " moved along the street, " + Grates + " tree grates, " + Blobs + " canopy shade blobs, " + HedgeMetres.ToString("0") + " m of hedge.");
    }

    private static float MaxScale(Transform t)
    {
        Vector3 s = t.lossyScale;
        return Mathf.Max(Mathf.Abs(s.x), Mathf.Max(Mathf.Abs(s.y), Mathf.Abs(s.z)));
    }

    /// <summary>Up to 1.5 m along its street (the axis of the row it stands in), where the spot is free.</summary>
    private static void Shift(Transform tree)
    {
        Vector3 p = tree.position;
        Vector3 axis = Vector3.zero;
        foreach (TestDriveCity.Street s in TestDriveCity.Streets)
        {
            float along = s.eastWest ? p.x : p.z, lat = Mathf.Abs(s.eastWest ? p.z - s.centre : p.x - s.centre);
            if (lat < 6.8f || lat > 14f || along < Mathf.Min(s.from, s.to) || along > Mathf.Max(s.from, s.to)) continue;
            axis = s.eastWest ? Vector3.right : Vector3.forward;
            break;
        }
        if (axis == Vector3.zero) return;
        float d = (Hash01(p, 6) * 2f - 1f) * 1.5f;
        if (Mathf.Abs(d) < 0.3f) return;
        Vector3 q = p + axis * d;
        var colliders = tree.GetComponentsInChildren<Collider>();
        foreach (Collider c in colliders) c.enabled = false;
        bool free = TestDriveCity.Free(q, 0.6f) && !TestDriveCity.OnWalkLine(q, 1.2f);
        foreach (Collider c in colliders) c.enabled = true;
        if (!free) return;
        tree.position = q;
        Shifted++;
    }

    private static void Blob(List<Vector3> v, List<Color> c, List<Vector2> uv, List<int> t, Vector3 centre, float radius, float alpha)
    {
        // An 8-sided fan with a second ring: dark over the inner 60 % and fading to clear at the rim (24 triangles; every
        // view sees the one merged mesh).
        const int segments = 8;
        int start = v.Count;
        v.Add(centre);
        c.Add(new Color(0f, 0f, 0f, alpha));
        uv.Add(new Vector2(0.5f, 0.5f));
        float[] rings = { 0.6f, 1f };
        float[] alphas = { alpha * 0.82f, 0f };
        for (int k = 0; k < 2; k++)
            for (int i = 0; i < segments; i++)
            {
                float a = (i + 0.5f * k) / segments * Mathf.PI * 2f;
                Vector3 d = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
                v.Add(centre + d * radius * rings[k]);
                c.Add(new Color(0f, 0f, 0f, alphas[k]));
                uv.Add(new Vector2(0.5f + d.x * 0.5f * rings[k], 0.5f + d.z * 0.5f * rings[k]));
            }
        for (int i = 0; i < segments; i++)
        {
            int a = start + 1 + i, b = start + 1 + (i + 1) % segments;
            t.Add(start); t.Add(b); t.Add(a);
            // The outer ring is turned half a step: outer vertex i sits between inner vertices i and i + 1.
            int o = a + segments, o2 = start + 1 + segments + (i + 1) % segments;
            t.Add(a); t.Add(b); t.Add(o);
            t.Add(b); t.Add(o2); t.Add(o);
        }
    }

    private static void ShadeMesh(Transform parent, List<Vector3> v, List<Color> c, List<Vector2> uv, List<int> t)
    {
        Shader shade = Shader.Find("Aurelle/Test Drive Contact Shade");
        Material m;
        if (shade != null && shade.isSupported)
        {
            m = new Material(shade) { name = "Canopy Shade" };
            // A tree's shade is deeper than a car's or a kerb's contact shade: multiply by about 0.57 at the centre.
            if (m.HasProperty("_Tint")) m.SetColor("_Tint", new Color(0.2f, 0.21f, 0.23f, 1f));
        }
        else m = Resources.Load<Material>("TestDrive/Props/Props_ShadeBlob");
        if (m == null) return;
        var mesh = new Mesh { name = "Canopy Shade" };
        if (v.Count > 65000) mesh.indexFormat = IndexFormat.UInt32;
        mesh.SetVertices(v);
        mesh.SetColors(c);
        mesh.SetUVs(0, uv);
        var n = new List<Vector3>(v.Count);
        for (int i = 0; i < v.Count; i++) n.Add(Vector3.up);
        mesh.SetNormals(n);
        mesh.SetTriangles(t, 0);
        mesh.RecalculateBounds();
        var go = new GameObject("Canopy Shade");
        go.transform.SetParent(parent, false);
        // The vertices are in world space.
        go.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        MeshRenderer r = go.AddComponent<MeshRenderer>();
        r.sharedMaterial = m;
        r.shadowCastingMode = ShadowCastingMode.Off;
        r.receiveShadows = false;
        r.lightProbeUsage = LightProbeUsage.Off;
    }

    // ------------------------------------------------------------------ hedges

    private static void Hedges(Transform cityRoot, TestDriveDressingBatches batches, bool quest)
    {
        Material leaves = HedgeLeaves();
        Material core = Resources.Load<Material>("TestDrive/Props/Props_HedgeCore");
        if (leaves == null || core == null) return;
        int cardsPerMetre = quest ? 11 : 30;
        foreach (Transform t in cityRoot.GetComponentsInChildren<Transform>(false))
        {
            bool lawn = t.name == "Park Lawn", lot = t.name == "Parking Lot";
            if (!lawn && !lot) continue;
            Vector3 c = t.position, size = t.lossyScale;
            bool alongX = size.x >= size.z;
            float length = alongX ? size.x : size.z, half = (alongX ? size.z : size.x) * 0.5f;
            float inset = lawn ? 0.65f : -0.75f;   // inside the park's kerb, outside the lot's edge
            foreach (int side in new[] { -1, 1 })
            {
                float lateral = side * (half - inset);
                Vector3 axis = alongX ? Vector3.right : Vector3.forward, across = alongX ? Vector3.forward : Vector3.right;
                Vector3 mid = c + across * lateral;
                mid.y = 0f;
                // Runs between the gaps: the park's cross path, and anything in the way.
                float start = float.NaN;
                for (float a = -length * 0.5f + 1f; a <= length * 0.5f - 1f + 1e-3f; a += 1f)
                {
                    Vector3 p = mid + axis * a;
                    bool gap = lawn && Mathf.Abs(a) < 2.2f;
                    bool ok = !gap && TestDriveCity.Free(p, 0.36f) && !TestDriveCity.OnWalkLine(p, 0.9f) && !TestDriveStreetDressing.OnCarriageway(p, 0.4f);
                    if (ok && float.IsNaN(start)) start = a;
                    bool last = a + 1f > length * 0.5f - 1f + 1e-3f;
                    if ((!ok || last) && !float.IsNaN(start))
                    {
                        float end = ok ? a : a - 1f;
                        if (end - start >= 1.9f) Hedge(batches, core, leaves, mid + axis * start, mid + axis * end, cardsPerMetre);
                        start = float.NaN;
                    }
                }
            }
        }
        // In front of residential lobbies.
        foreach (TestDriveCity.BlockInfo block in TestDriveCity.Blocks)
        {
            if (block.root == null || block.kind != "home") continue;
            Transform b = block.root;
            foreach (int s in new[] { -1, 1 })
            {
                Vector3 a = b.TransformPoint(new Vector3(s * 1.6f, 0f, block.depth * 0.5f + 0.55f));
                Vector3 e = b.TransformPoint(new Vector3(s * Mathf.Min(4.6f, block.width * 0.5f - 0.5f), 0f, block.depth * 0.5f + 0.55f));
                if ((e - a).magnitude < 1.5f) continue;
                Vector3 m = (a + e) * 0.5f;
                if (!TestDriveCity.Free(m, 0.36f) || TestDriveCity.OnWalkLine(m, 1.2f)) continue;
                Hedge(batches, core, leaves, new Vector3(a.x, 0f, a.z), new Vector3(e.x, 0f, e.z), cardsPerMetre);
            }
        }
    }

    /// <summary>A hedge from a to b (ground points): a dark bevelled core 0.84 x 0.64 m and leaf cards on its top and sides.</summary>
    private static void Hedge(TestDriveDressingBatches batches, Material core, Material leaves, Vector3 a, Vector3 b, int cardsPerMetre)
    {
        Vector3 d = b - a;
        d.y = 0f;
        float length = d.magnitude;
        if (length < 0.5f) return;
        Quaternion q = Quaternion.LookRotation(d / length, Vector3.up);
        Vector3 mid = (a + b) * 0.5f;
        if (Physics.Raycast(new Vector3(mid.x, 3f, mid.z), Vector3.down, out RaycastHit hit, 6f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) mid.y = Mathf.Min(hit.point.y, 0.2f);
        Matrix4x4 m = Matrix4x4.TRS(mid, q, Vector3.one);
        TestDriveMeshBuilder c = batches.At(core, mid, m);
        c.BevelBox(new Vector3(0f, 0.42f, 0f), new Vector3(0.64f, 0.84f, length), 0.08f, false);
        TestDriveMeshBuilder l = batches.At(leaves, mid, m);
        int cards = Mathf.Max(4, Mathf.RoundToInt(length * cardsPerMetre));
        for (int i = 0; i < cards; i++)
        {
            Vector3 seed = mid + new Vector3(i * 0.37f, 0f, i * 0.73f);
            float u = Hash01(seed, 11), v = Hash01(seed, 12), w = Hash01(seed, 13);
            // On the top (40 %) or one of the long sides.
            Vector3 pos, normal;
            float z = (u - 0.5f) * length;
            if (w < 0.4f) { pos = new Vector3((v - 0.5f) * 0.66f, 0.86f, z); normal = Vector3.up; }
            else { float side = w < 0.7f ? 1f : -1f; pos = new Vector3(side * 0.34f, 0.08f + v * 0.78f, z); normal = new Vector3(side, 0.2f, 0f).normalized; }
            Quaternion facing = Quaternion.LookRotation(normal + new Vector3(Hash01(seed, 14) - 0.5f, Hash01(seed, 15) - 0.5f, Hash01(seed, 16) - 0.5f) * 0.9f, Mathf.Abs(normal.y) > 0.9f ? Vector3.forward : Vector3.up)
                                * Quaternion.Euler(0f, 0f, Hash01(seed, 17) * 360f);
            float h = 0.15f + 0.1f * Hash01(seed, 18);
            Vector3 x = facing * new Vector3(h, 0f, 0f), y = facing * new Vector3(0f, h, 0f);
            int k = l.Vertex(pos - x - y, normal, new Vector2(0f, 0f));
            l.Vertex(pos + x - y, normal, new Vector2(1f, 0f));
            l.Vertex(pos + x + y, normal, new Vector2(1f, 1f));
            l.Vertex(pos - x + y, normal, new Vector2(0f, 1f));
            l.Tri(k, k + 1, k + 2);
            l.Tri(k, k + 2, k + 3);
        }
        HedgeMetres += length;
    }
}
