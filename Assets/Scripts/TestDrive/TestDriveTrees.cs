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
}
