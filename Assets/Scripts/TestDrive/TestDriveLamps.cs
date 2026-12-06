using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

/// <summary>
/// The lamps of one car, driven by its state: head lamps (and daytime running lamps), tail lamps that brighten into
/// brake lamps, brake-only lamps (the centre high-mounted one), reversing lamps, a cabin dome light, and everything
/// that must stay dark (indicators, fog lamps, the red bumper reflectors). The models are recognised by their renderer
/// names (glTF node names); a lamp mesh that holds several lamps is sorted by position (M4 LED strips) or by texture
/// region (the E30's one-piece lens), with <see cref="TestDriveMeshCut.Regroup"/> moving each lamp into a sub-mesh of
/// its own. The test car (build step 100) gets emissive material copies driven per sub-mesh through
/// MaterialPropertyBlocks, cookie low-beam headlights (<see cref="TestDriveLampCookie"/>), a red spot on the road
/// behind it (desktop) or an additive sheen (Quest). The GLB-based traffic cars get shared material variants that are
/// swapped only when their state changes (driven by <see cref="TestDriveNight"/>). Every car writes its lamp centres
/// into <see cref="TestDriveLampState.Centres"/>, and broken, flickering and hazard lamps come from that state.
/// </summary>
[DisallowMultipleComponent]
public sealed class TestDriveLamps : MonoBehaviour
{
    public enum Role { Head, Tail, Brake, Reverse, Off, Interior }
    public enum Kind { Unknown, Tesla, M4, E30, Concept }

    // ------------------------------------------------------------------ levels (linear; desktop is HDR with bloom at 1.1)

    public static readonly Color TailTint = new Color(1f, 0.012f, 0.006f);
    public static readonly Color BrakeTint = new Color(1f, 0.006f, 0.003f);   // the tiny green and blue keep ACES from going orange
    public static readonly Color ReverseTint = new Color(1f, 0.97f, 0.92f);
    private static readonly Color InteriorTint = new Color(1f, 0.78f, 0.55f);

    public static bool Quest => QualitySettings.GetQualityLevel() <= 1 || Application.platform == RuntimePlatform.Android;

    /// <summary>Normalised colour of a correlated colour temperature (largest channel 1).</summary>
    public static Color Cct(float kelvin)
    {
        Color c = Mathf.CorrelatedColorTemperatureToRGB(kelvin);
        float m = Mathf.Max(c.r, Mathf.Max(c.g, c.b));
        return m > 1e-4f ? new Color(c.r / m, c.g / m, c.b / m, 1f) : Color.white;
    }

    public static Color HeadColourOf(Kind kind) => Cct(kind == Kind.E30 ? 3400f : 5700f);

    private static float HeadLevel => Quest ? 1f : 7f;
    private static float DrlLevel => Quest ? 0.8f : 2.5f;
    private static float TailLevel => Quest ? 0.55f : 2.2f;
    private static float BrakeLevel => Quest ? 1f : 7f;
    private static float ReverseLevel => Quest ? 1f : 5f;

    // ------------------------------------------------------------------ recognition tables

    private enum Split { Whole, M4Led, E30Lens }

    private struct Rule
    {
        public Split split;
        public Role role;
        public float scale;
        public bool drl, beam;
        public bool flat;         // emits a flat colour: the texture under it is dark (the Tesla's brake strips)
        public float lensAlpha;   // > 0: a lens whose base alpha is replaced (no emission change)
    }

    private struct LampKind
    {
        public Role role;
        public float scale;
        public bool drl, beam, flat;
        public LampKind(Role role, float scale, bool drl, bool beam, bool flat = false)
        {
            this.role = role; this.scale = scale; this.drl = drl; this.beam = beam; this.flat = flat;
        }
    }

    private static Rule Whole(Role role, float scale = 1f, bool drl = false, bool beam = false) =>
        new Rule { split = Split.Whole, role = role, scale = scale, drl = drl, beam = beam };

    private static Rule Flat(Role role) => new Rule { split = Split.Whole, role = role, scale = 1f, flat = true };

    private static Rule Lens(float alpha) => new Rule { split = Split.Whole, role = Role.Off, scale = 0f, lensAlpha = alpha };

    private static Dictionary<string, Rule> teslaRules, m4Rules, e30Rules, conceptRules;

    private static Dictionary<string, Rule> RulesOf(Kind kind)
    {
        switch (kind)
        {
            case Kind.Tesla:
                if (teslaRules == null)
                    teslaRules = new Dictionary<string, Rule>
                    {
                        { "chrome_Lights_head_l_left front light_0", Whole(Role.Head, 1f, true, true) },
                        { "chrome_Lights_head_l_right front light_0", Whole(Role.Head, 1f, true, true) },
                        { "rear_lights_right rear light_0", Whole(Role.Tail, 1f, false, true) },
                        { "rear_lightsr_right rear light_0", Whole(Role.Tail, 1f, false, true) },
                        { "rear_lightsl_left rear light_0", Whole(Role.Tail, 1f, false, true) },
                        // Both brake strips sample an almost black part of the atlas (18, 4, 4): they emit flat red.
                        { "light_breake_breaklight l_0", Flat(Role.Brake) },
                        { "breake_int_breaklight l_0", Flat(Role.Brake) },
                        { "lightrevese_boot_revlight L_0", Whole(Role.Reverse) },
                        { "light_pantulan_light_pantulan.0_0", Whole(Role.Off) },
                        { "pantulans_pantulans.0_0", Whole(Role.Off) },   // side reflectors, a constant red 0.5 today
                        { "foglights_l_foglight l_0", Whole(Role.Off) },
                        { "foglights_r_foglight r_0", Whole(Role.Off) },
                        { "interiorlights_light night_0", Whole(Role.Interior) },
                        { "tembus_belakang_tembus red.0_0", Lens(0.30f) },
                        { "tembus_boot_ok_tembus red.0_0", Lens(0.30f) },
                        { "tembus red_tembus red.0_0", Lens(0.30f) },
                        { "tembus_depan_ok_tembus red.0_0", Lens(0.15f) },
                    };
                return teslaRules;
            case Kind.M4:
                if (m4Rules == null)
                    m4Rules = new Dictionary<string, Rule>
                    {
                        { "Object_27", Whole(Role.Head, 1f, true, true) },
                        { "Object_20", Whole(Role.Head, 0.5f / 7f, false, true) },
                        { "Object_22", new Rule { split = Split.M4Led } },
                        { "Object_17", Whole(Role.Tail, 1f, false, true) },
                    };
                return m4Rules;
            case Kind.E30:
                if (e30Rules == null)
                    e30Rules = new Dictionary<string, Rule> { { "Object_13", new Rule { split = Split.E30Lens } } };
                return e30Rules;
            case Kind.Concept:
                if (conceptRules == null)
                    conceptRules = new Dictionary<string, Rule>
                    {
                        { "BodyHeadlights", Whole(Role.Head, 1f, true, true) },
                        { "BodyTaillights", Whole(Role.Tail, 1f, false, true) },
                        { "BodyTurnsignalsRear", Whole(Role.Off) },
                    };
                return conceptRules;
        }
        return null;
    }

    private static bool OffByPrefix(Kind kind, string name) =>
        kind == Kind.Tesla && (name.StartsWith("turn_indicat_") || name.StartsWith("indicator_lights_") || name.StartsWith("light_turn_"));

    public static Kind KindOfKey(string key)
    {
        switch (key)
        {
            case "Tesla": return Kind.Tesla;
            case "M4": return Kind.M4;
            case "E30": return Kind.E30;
            case "Concept": return Kind.Concept;
        }
        return Kind.Unknown;
    }

    /// <summary>The model under <paramref name="root"/>, from its renderer names (for traffic, which has no profile).</summary>
    public static Kind KindOfModel(Transform root)
    {
        bool o10 = false, o13 = false, o22 = false, o27 = false;
        foreach (MeshRenderer r in root.GetComponentsInChildren<MeshRenderer>(true))
        {
            string n = r.name;
            if (n == "tembus_boot_ok_tembus red.0_0" || n == "rear_lights_right rear light_0") return Kind.Tesla;
            if (n == "BodyTaillights" || n == "BodyHeadlights") return Kind.Concept;
            if (n == "Object_10") o10 = true;
            else if (n == "Object_13") o13 = true;
            else if (n == "Object_22") o22 = true;
            else if (n == "Object_27") o27 = true;
        }
        if (o22 && o27) return Kind.M4;
        if (o13 && o10) return Kind.E30;
        return Kind.Unknown;
    }

    // ------------------------------------------------------------------ mesh analysis (cached per mesh)

    private sealed class Analysis
    {
        public Matrix4x4 toCar;
        public LampKind[] kinds;
        public bool sides;                 // the kinds are split left/right into their own sub-meshes
        public Mesh mesh;                  // regrouped copy, null when the renderer keeps its mesh
        public readonly List<Vector2Int> appended = new List<Vector2Int>();
        public int stayKind = -1, staySide;      // what the original sub-meshes are, when every triangle is a lamp
        public Vector3[] posSum, nrmSum;   // per kind*2 + side(0 left, 1 right)
        public float[] area;
        public Vector3[] facePosSum;       // centroid sums weighted by how squarely a triangle faces out (the lens face)
        public float[] faceArea;
        public Vector3 boundsCentre, boundsSize;
    }

    private static readonly Dictionary<long, Analysis> analyses = new Dictionary<long, Analysis>();

    private static Analysis Analyse(MeshRenderer renderer, Mesh mesh, Matrix4x4 toCar, Rule rule, Vector3 bodyCentre, float halfLength, bool sides)
    {
        long key = ((long)mesh.GetInstanceID() << 8) ^ ((long)rule.split << 2) ^ (sides ? 1L : 0L);
        Analysis cached;
        if (analyses.TryGetValue(key, out cached) && cached != null && SameSpace(cached.toCar, toCar) && (cached.mesh != null || cached.posSum != null))
            return cached;

        var a = new Analysis { toCar = toCar };
        Bounds box = TestDriveWheelRig.CarBox(toCar, mesh.bounds);
        a.boundsCentre = box.center;
        a.boundsSize = box.size;
        switch (rule.split)
        {
            case Split.M4Led:
                a.kinds = new[] { new LampKind(Role.Head, 4f / 7f, true, false), new LampKind(Role.Tail, 1f, false, true) };
                break;
            case Split.E30Lens:
                // The rear lens is long thin triangles that run across the red, amber and reversing parts of its
                // texture, so the rear is one tail group whose emission texture masks out the amber and reversing
                // squares per texel (E30Emission); the reversing lamps are an additive overlay (BuildE30Reverse).
                a.kinds = new[]
                {
                    new LampKind(Role.Head, 1f, false, true),      // outer round lamps: the low beam
                    new LampKind(Role.Head, 0.15f, false, false),  // inner round lamps
                    new LampKind(Role.Tail, 1f, false, true),
                };
                break;
            default:
                a.kinds = new[] { new LampKind(rule.role, rule.scale, rule.drl, rule.beam, rule.flat) };
                break;
        }
        // Lamps on both sides in one mesh are split left/right on the test car, so a broken lamp goes dark alone.
        bool wide = box.size.x > 1.0f;
        a.sides = sides && (rule.split != Split.Whole || (wide && rule.role != Role.Off && rule.role != Role.Interior));
        int kindCount = a.kinds.Length;
        a.posSum = new Vector3[kindCount * 2];
        a.nrmSum = new Vector3[kindCount * 2];
        a.area = new float[kindCount * 2];
        a.facePosSum = new Vector3[kindCount * 2];
        a.faceArea = new float[kindCount * 2];

        if (!mesh.isReadable)
        {
            // No triangles to sort: a whole-lamp renderer still works as one piece; its statistics are its bounds.
            if (rule.split == Split.Whole)
            {
                int side = box.center.x < bodyCentre.x ? 0 : 1;
                a.posSum[side] = box.center;
                a.nrmSum[side] = box.center.z >= 0f ? Vector3.forward : Vector3.back;
                a.area[side] = 1f;
                a.stayKind = 0;
                a.staySide = Mathf.Abs(box.center.x - bodyCentre.x) < 0.15f || wide ? 0 : (box.center.x < bodyCentre.x ? -1 : 1);
            }
            analyses[key] = a;
            return a;
        }

        Vector3[] vertices = mesh.vertices;
        for (int v = 0; v < vertices.Length; v++) vertices[v] = toCar.MultiplyPoint3x4(vertices[v]);
        var uv = new List<Vector2>(vertices.Length);
        mesh.GetUVs(0, uv);
        bool hasUv = uv.Count == vertices.Length;
        bool flip = toCar.determinant < 0f;
        int subCount = mesh.subMeshCount;
        var kindOf = new int[subCount][];
        var sideOf = new int[subCount][];
        bool anyUnclassified = false;
        for (int s = 0; s < subCount; s++)
        {
            int[] tris = mesh.GetTopology(s) == MeshTopology.Triangles ? mesh.GetTriangles(s) : new int[0];
            kindOf[s] = new int[tris.Length / 3];
            sideOf[s] = new int[tris.Length / 3];
            for (int t = 0, i = 0; t + 2 < tris.Length; t += 3, i++)
            {
                Vector3 p0 = vertices[tris[t]], p1 = vertices[tris[t + 1]], p2 = vertices[tris[t + 2]];
                Vector3 c = (p0 + p1 + p2) / 3f;
                Vector3 rel = new Vector3(c.x - bodyCentre.x, c.y, c.z - bodyCentre.z);   // from the body's middle
                Vector3 n = Vector3.Cross(p1 - p0, p2 - p0);
                if (flip) n = -n;
                float area2 = n.magnitude;
                int k;
                switch (rule.split)
                {
                    case Split.M4Led:
                        k = rel.z > 0.35f * 2f * halfLength ? 0 : rel.z < -0.35f * 2f * halfLength ? 1 : -1;
                        break;
                    case Split.E30Lens:
                        Vector2 m = hasUv ? (uv[tris[t]] + uv[tris[t + 1]] + uv[tris[t + 2]]) / 3f : Vector2.zero;
                        k = hasUv ? E30Kind(m.x, 1f - m.y, rel) : -1;
                        break;
                    default:
                        k = 0;
                        break;
                }
                int side = rel.x < 0f ? 0 : 1;
                kindOf[s][i] = k;
                sideOf[s][i] = side;
                if (k < 0) { anyUnclassified = true; continue; }
                int slot = k * 2 + side;
                a.posSum[slot] += c * area2;
                a.nrmSum[slot] += n;
                a.area[slot] += area2;
                // The face that looks out of the car (forward for head lamps, backward for the rest) marks where the
                // lamp shines from: the glare and the headlight sit on it rather than at the housing's middle.
                if (area2 > 1e-12f)
                {
                    float facing = (a.kinds[k].role == Role.Head ? n.z : -n.z) / area2;
                    if (facing > 0f)
                    {
                        float w = area2 * facing * facing;
                        a.facePosSum[slot] += c * w;
                        a.faceArea[slot] += w;
                    }
                }
            }
        }

        // Sub-mesh groups: kind (and side) + 1. When every triangle is a lamp, the first group stays in place.
        int groupCount = a.sides ? kindCount * 2 : kindCount;
        int stayGroup = 0;
        if (!anyUnclassified)
        {
            for (int s = 0; s < subCount && stayGroup == 0; s++)
                if (kindOf[s].Length > 0) stayGroup = (a.sides ? kindOf[s][0] * 2 + sideOf[s][0] : kindOf[s][0]) + 1;
        }
        var groups = new int[subCount][];
        bool moves = false;
        for (int s = 0; s < subCount; s++)
        {
            groups[s] = new int[kindOf[s].Length];
            for (int i = 0; i < groups[s].Length; i++)
            {
                int k = kindOf[s][i];
                int g = k < 0 ? 0 : (a.sides ? k * 2 + sideOf[s][i] : k) + 1;
                if (g == stayGroup) g = 0;
                groups[s][i] = g;
                if (g != 0) moves = true;
            }
        }
        if (stayGroup > 0)
        {
            int sg = stayGroup - 1;
            a.stayKind = a.sides ? sg / 2 : sg;
            a.staySide = a.sides ? (sg % 2 == 0 ? -1 : 1) : SideOf(a, a.stayKind);
        }
        if (moves)
        {
            a.mesh = TestDriveMeshCut.Regroup(mesh, groups, groupCount, mesh.name + " Lamps", a.appended);
            if (a.mesh == null) a.appended.Clear();
        }
        analyses[key] = a;
        return a;
    }

    /// <summary>E30 lens by triangle (u and glTF v, which is 1 - Unity uv.y): the head lamp circles at the front (outer
    /// pair the low beam), the whole rear lens as tail lamps; -1 keeps the rest (the front indicators) unlit.</summary>
    private static int E30Kind(float u, float v, Vector3 centre)
    {
        if (centre.z < 0f) return 2;
        if (v >= 0.365f && v <= 0.691f && ((u >= 0.189f && u <= 0.515f) || (u >= 0.528f && u <= 0.851f)))
            return Mathf.Abs(centre.x) >= 0.5f ? 0 : 1;
        return -1;
    }

    private static bool E30Reversing(float u, float v) =>
        (u >= 0.608f && u <= 0.753f && v >= 0.215f && v <= 0.355f) || (u >= 0.031f && u <= 0.176f && v >= 0.732f && v <= 0.875f);

    private static bool E30Amber(float u, float v) =>
        (u <= 0.176f && v >= 0.311f && v <= 0.616f) || (u >= 0.489f && u <= 0.805f && v >= 0.005f && v <= 0.173f) ||
        (u >= 0.577f && u <= 0.952f && v >= 0.704f && v <= 0.901f) || (u >= 0.864f && u <= 0.968f && v >= 0.311f && v <= 0.600f);

    // Per base texture: the lens texture with its amber and reversing squares black (the lit lamps' emission), and the
    // reversing squares alone as a linear mask (the reversing lamp overlay).
    private static readonly Dictionary<Texture, Texture2D> e30Emission = new Dictionary<Texture, Texture2D>();
    private static readonly Dictionary<Texture, Texture2D> e30Reverse = new Dictionary<Texture, Texture2D>();
    private static readonly Dictionary<Material, Texture2D> emissionOverride = new Dictionary<Material, Texture2D>();

    /// <summary>Builds (once per texture) the E30 lens emission and reversing mask textures from the lens material's
    /// base colour texture, read back through the GPU (the imported texture need not be readable).</summary>
    private static void PrepareE30(Material lens)
    {
        if (lens == null || emissionOverride.ContainsKey(lens) || !lens.HasProperty("baseColorTexture")) return;
        Texture baseMap = lens.GetTexture("baseColorTexture");
        if (baseMap == null) return;
        Texture2D emission;
        if (!e30Emission.TryGetValue(baseMap, out emission) || emission == null)
        {
            Vector4 st = lens.HasProperty("baseColorTexture_ST") ? lens.GetVector("baseColorTexture_ST") : new Vector4(1f, 1f, 0f, 0f);
            if (Mathf.Abs(st.x) < 1e-5f || Mathf.Abs(st.y) < 1e-5f) st = new Vector4(1f, 1f, 0f, 0f);
            int n = Mathf.Clamp(Mathf.Max(baseMap.width, baseMap.height), 64, Quest ? 512 : 1024);   // 1.4 MB with mips on the headset
            RenderTexture rt = RenderTexture.GetTemporary(n, n, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            RenderTexture previous = RenderTexture.active;
            Graphics.Blit(baseMap, rt);
            RenderTexture.active = rt;
            var read = new Texture2D(n, n, TextureFormat.RGBA32, false, false);
            read.ReadPixels(new Rect(0, 0, n, n), 0, 0, false);
            read.Apply(false);
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(rt);
            Color32[] px = read.GetPixels32();
            if (Application.isPlaying) Object.Destroy(read);
            else Object.DestroyImmediate(read);
            var mask = new byte[n * n];
            for (int y = 0; y < n; y++)
            {
                // Texel -> mesh UV (undo the material's texture transform) -> glTF (u, v).
                float uvY = ((y + 0.5f) / n - st.w) / st.y;
                for (int x = 0; x < n; x++)
                {
                    float uvX = ((x + 0.5f) / n - st.z) / st.x;
                    float u = uvX, v = 1f - uvY;
                    int i = y * n + x;
                    if (E30Reversing(u, v))
                    {
                        Color c = px[i];
                        mask[i] = (byte)Mathf.RoundToInt(Mathf.Clamp01(c.linear.grayscale) * 255f);
                        px[i] = new Color32(0, 0, 0, 255);
                    }
                    else if (E30Amber(u, v)) px[i] = new Color32(0, 0, 0, 255);
                }
            }
            emission = new Texture2D(n, n, TextureFormat.RGBA32, true, false) { name = "E30 Lens Emission", wrapMode = TextureWrapMode.Clamp };
            emission.SetPixels32(px);
            emission.Apply(true, true);
            var reverse = new Texture2D(n, n, TextureFormat.R8, true, true) { name = "E30 Reversing Mask", wrapMode = TextureWrapMode.Clamp };
            reverse.SetPixelData(mask, 0);
            reverse.Apply(true, true);
            e30Emission[baseMap] = emission;
            e30Reverse[baseMap] = reverse;
        }
        emissionOverride[lens] = emission;
    }

    /// <summary>-1 left, +1 right, 0 both, from where a kind's triangles lie.</summary>
    private static int SideOf(Analysis a, int kind)
    {
        float l = a.area[kind * 2], r = a.area[kind * 2 + 1];
        if (l > 0f && r > 0f) return Mathf.Min(l, r) > 0.1f * Mathf.Max(l, r) ? 0 : (l > r ? -1 : 1);
        return l > 0f ? -1 : r > 0f ? 1 : 0;
    }

    private static bool SameSpace(Matrix4x4 a, Matrix4x4 b)
    {
        for (int i = 0; i < 16; i++)
            if (Mathf.Abs(a[i] - b[i]) > 1e-3f) return false;
        return true;
    }

    // ------------------------------------------------------------------ channels

    private sealed class Channel
    {
        public Renderer renderer;
        public int index;            // material slot
        public Role role;
        public float scale = 1f;
        public bool drl, flat;
        public int side;             // -1 left, +1 right, 0 both
        public bool front;
        public Material source;      // the slot's original material
        public Color last = new Color(-1f, -1f, -1f, -1f);
        public int lastVariant = -1;
    }

    private sealed class RendererState
    {
        public MeshRenderer renderer;
        public MeshFilter filter;
        public Mesh originalMesh;
        public Material[] original, working;
        public bool dirty;
    }

    private Kind kind;
    private bool traffic;
    private Transform car;
    private TestDriveVehicle vehicle;
    private TestDriveLampState lampState;
    private readonly List<Channel> channels = new List<Channel>();
    private readonly List<RendererState> renderers = new List<RendererState>();
    private readonly Dictionary<Material, Material> emitters = new Dictionary<Material, Material>();
    private readonly Dictionary<Material, Material> flatEmitters = new Dictionary<Material, Material>();
    private MaterialPropertyBlock block;
    private Color headColour = Color.white;

    private readonly Vector3[] centres = new Vector3[4];
    private readonly Vector3[] normals = { Vector3.forward, Vector3.forward, Vector3.back, Vector3.back };
    private readonly bool[] hasCentre = new bool[4];
    private readonly float[] gains = { 1f, 1f, 1f, 1f };

    // Test car only.
    private Light[] heads = new Light[0];
    private Light rearLight;
    private MeshRenderer rearGlow;
    private Material rearGlowMaterial;
    private Color lastRearGlow = new Color(-1f, 0f, 0f, 0f);
    private int rearMode = -1;
    private float rearModeGain = -1f;
    private static readonly Color RearRed = new Color(1f, 0.03f, 0.015f);
    // E30: the reversing lamps sit inside the one-piece rear lens; an additive overlay of its tail triangles lights them.
    private MeshRenderer reverseOverlay;
    private Material reverseMaterial;
    private Mesh reverseMesh;
    private readonly int[] reverseSide = new int[2];
    private int reverseCount;
    private readonly float[] reverseLast = { -1f, -1f };
    private MaterialPropertyBlock reverseBlock;
    private static readonly int GlowColorId = Shader.PropertyToID("_Color");
    private static Color ReverseLightColour => Cct(4000f);
    private float headIntensity;

    public Kind ModelKind => kind;
    public Color HeadColour => headColour;
    public bool HasCentre(int slot) => hasCentre[slot];
    public Vector3 Centre(int slot) => centres[slot];
    public Vector3 Normal(int slot) => normals[slot];
    public float Gain(int slot) => gains[slot];

    // Test-car state of this frame, for the glare.
    public bool LightsOn { get; private set; }
    public bool Braking { get; private set; }
    public bool Reversing { get; private set; }

    // ------------------------------------------------------------------ build step 100: the test car

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Register()
    {
        TestDriveCarBuilder.AddBuildStep("lamps", 100, Attach);
    }

    public static void Attach(TestDriveCarBuildInfo info)
    {
        if (info.Root == null || info.Vehicle == null) return;
        TestDriveLamps lamps = info.Root.GetComponent<TestDriveLamps>();
        if (lamps == null) lamps = info.Root.gameObject.AddComponent<TestDriveLamps>();
        Kind kind = info.Vehicle.Profile != null ? KindOfKey(info.Vehicle.Profile.Key) : Kind.Unknown;
        if (kind == Kind.Unknown) kind = KindOfModel(info.Model != null ? info.Model : info.Root);
        lamps.vehicle = info.Vehicle;
        lamps.Setup(info.Root, info.Model != null ? info.Model : info.Root, kind, false, info.Vehicle.HalfLength, info.Vehicle.HalfWidth);
        lamps.BuildHeadlights(info);
        lamps.BuildRear(info);
        Debug.Log("[Test Drive] Lamps " + (info.Vehicle.Profile != null ? info.Vehicle.Profile.Key : kind.ToString()) + ": " + lamps.Summary());
    }

    /// <summary>Lamp meshes of a GLB-based traffic car (shared material variants); null when the model is not known.</summary>
    public static TestDriveLamps AttachTraffic(Transform car, float halfLength, float halfWidth)
    {
        Kind kind = KindOfModel(car);
        if (kind == Kind.Unknown) return null;
        TestDriveLamps lamps = car.GetComponent<TestDriveLamps>();
        if (lamps == null) lamps = car.gameObject.AddComponent<TestDriveLamps>();
        lamps.enabled = false;   // driven by TestDriveNight
        if (lamps.channels.Count == 0) lamps.Setup(car, car, kind, true, halfLength, halfWidth);
        return lamps;
    }

    private void Setup(Transform root, Transform model, Kind modelKind, bool isTraffic, float halfLength, float halfWidth)
    {
        car = root;
        kind = modelKind;
        traffic = isTraffic;
        headColour = HeadColourOf(kind);
        lampState = TestDriveLampState.Of(root);
        block = new MaterialPropertyBlock();
        // The body's middle and length: lamps are told apart by where they sit from it (the root need not be centred).
        Bounds body;
        bool hasBody = TestDriveNight.LocalBounds(root, out body);
        Vector3 bodyCentre = hasBody ? new Vector3(body.center.x, 0f, body.center.z) : Vector3.zero;
        float bodyHalfLength = hasBody && body.extents.z > 0.5f ? body.extents.z : halfLength;
        Dictionary<string, Rule> rules = RulesOf(kind);
        var beamPos = new Vector3[4];
        var beamNrm = new Vector3[4];
        var beamArea = new float[4];
        var anyPos = new Vector3[4];
        var anyArea = new float[4];
        var facePos = new Vector3[4];
        var faceArea = new float[4];
        if (rules != null)
        {
            Matrix4x4 toRoot = root.worldToLocalMatrix;
            foreach (MeshRenderer r in model.GetComponentsInChildren<MeshRenderer>(true))
            {
                Rule rule;
                if (!rules.TryGetValue(r.name, out rule))
                {
                    if (!OffByPrefix(kind, r.name)) continue;
                    rule = Whole(Role.Off);
                }
                MeshFilter f = r.GetComponent<MeshFilter>();
                if (f == null || f.sharedMesh == null) continue;
                var state = new RendererState { renderer = r, filter = f, originalMesh = f.sharedMesh, original = r.sharedMaterials };
                if (rule.lensAlpha > 0f)
                {
                    state.working = (Material[])state.original.Clone();
                    for (int i = 0; i < state.working.Length; i++)
                        if (state.working[i] != null) state.working[i] = LensCopy(state.working[i], rule.lensAlpha);
                    r.sharedMaterials = state.working;
                    renderers.Add(state);
                    continue;
                }
                Matrix4x4 toCar = toRoot * r.transform.localToWorldMatrix;
                Analysis a = Analyse(r, f.sharedMesh, toCar, rule, bodyCentre, bodyHalfLength, !isTraffic);
                if (rule.split == Split.E30Lens)
                    foreach (Material m in state.original) PrepareE30(m);
                AddChannels(state, a);
                renderers.Add(state);
                if (rule.split == Split.E30Lens && !isTraffic) BuildE30Reverse(state, a);
                // Lamp centres: area-weighted triangle centroids per side, from the beam lamps (head) and tail lamps.
                for (int k = 0; k < a.kinds.Length; k++)
                {
                    Role role = a.kinds[k].role;
                    if (role != Role.Head && role != Role.Tail && role != Role.Brake) continue;
                    for (int side = 0; side < 2; side++)
                    {
                        int i = k * 2 + side;
                        if (a.area[i] <= 0f) continue;
                        bool front = role == Role.Head;
                        int slot = (front ? 0 : 2) + side;
                        anyPos[slot] += a.posSum[i];
                        anyArea[slot] += a.area[i];
                        if (!a.kinds[k].beam) continue;
                        beamPos[slot] += a.posSum[i];
                        beamNrm[slot] += a.nrmSum[i];
                        beamArea[slot] += a.area[i];
                        facePos[slot] += a.facePosSum[i];
                        faceArea[slot] += a.faceArea[i];
                    }
                }
            }
        }
        for (int slot = 0; slot < 4; slot++)
        {
            if (beamArea[slot] > 0f)
            {
                // The outward face's centroid when the lamp has one (a housing's middle sits inside the body).
                centres[slot] = faceArea[slot] > 0.05f * beamArea[slot] ? facePos[slot] / faceArea[slot] : beamPos[slot] / beamArea[slot];
                Vector3 n = beamNrm[slot];
                if (n.sqrMagnitude > 1e-8f) normals[slot] = n.normalized;
                hasCentre[slot] = true;
            }
            else if (anyArea[slot] > 0f)
            {
                centres[slot] = anyPos[slot] / anyArea[slot];
                hasCentre[slot] = true;
            }
        }
        // A lamp normal that points sideways or backwards (a lens seen from inside) is not useful: keep it along the axis.
        for (int slot = 0; slot < 4; slot++)
        {
            Vector3 axis = slot < 2 ? Vector3.forward : Vector3.back;
            if (Vector3.Dot(normals[slot], axis) < 0.3f) normals[slot] = axis;
        }
        // Fallback layout where a model gave no lamps (the same guesses the night glow always used).
        if (hasBody)
        {
            float lampY = Mathf.Clamp(body.min.y + body.size.y * 0.45f, body.min.y + 0.55f, body.min.y + 0.95f);
            float hw = Mathf.Min(halfWidth, body.extents.x);
            if (!hasCentre[0]) centres[0] = new Vector3(-(hw - 0.32f), lampY, body.max.z - 0.12f);
            if (!hasCentre[1]) centres[1] = new Vector3(hw - 0.32f, lampY, body.max.z - 0.12f);
            if (!hasCentre[2]) centres[2] = new Vector3(-(hw - 0.25f), lampY + 0.12f, body.min.z + 0.08f);
            if (!hasCentre[3]) centres[3] = new Vector3(hw - 0.25f, lampY + 0.12f, body.min.z + 0.08f);
        }
        for (int slot = 0; slot < 4; slot++) lampState.Centres[slot] = centres[slot];
        Refresh(true);
    }

    private void AddChannels(RendererState state, Analysis a)
    {
        MeshRenderer r = state.renderer;
        Material[] mats = state.original;
        var list = new List<Material>(mats);
        if (a.mesh != null)
        {
            state.filter.sharedMesh = a.mesh;
            // Original sub-meshes keep their material (unlit) unless every triangle is a lamp of the stay group.
            int subCount = state.originalMesh.subMeshCount;
            while (list.Count < subCount) list.Add(mats.Length > 0 ? mats[mats.Length - 1] : null);
            if (list.Count > subCount) list.RemoveRange(subCount, list.Count - subCount);
            if (a.stayKind >= 0)
                for (int s = 0; s < subCount; s++) AddChannel(state, s, list, a.kinds[a.stayKind], a.staySide);
            foreach (Vector2Int pair in a.appended)
            {
                int g = pair.x - 1;
                int k = a.sides ? g / 2 : g;
                int side = a.sides ? (g % 2 == 0 ? -1 : 1) : SideOf(a, k);
                Material src = pair.y < mats.Length ? mats[pair.y] : (mats.Length > 0 ? mats[mats.Length - 1] : null);
                list.Add(src);
                AddChannel(state, list.Count - 1, list, a.kinds[k], side);
            }
        }
        else if (a.stayKind >= 0)
        {
            for (int s = 0; s < list.Count; s++) AddChannel(state, s, list, a.kinds[a.stayKind], a.staySide);
        }
        state.working = list.ToArray();
        r.sharedMaterials = state.working;
    }

    private void AddChannel(RendererState state, int index, List<Material> list, LampKind k, int side)
    {
        Material src = list[index];
        if (src == null) return;
        var ch = new Channel
        {
            renderer = state.renderer,
            index = index,
            role = k.role,
            scale = k.scale,
            drl = k.drl,
            flat = k.flat,
            side = side,
            front = k.role == Role.Head,
            source = src
        };
        if (!traffic) list[index] = Emitter(src, k.flat);
        else list[index] = Variant(src, Color.black, k.flat);
        channels.Add(ch);
    }

    /// <summary>The E30's reversing lamps: the rear lens's tail triangles again (one sub-mesh per side), drawn
    /// additively with the reversing squares of its texture as the mask. Off unless the car reverses.</summary>
    private void BuildE30Reverse(RendererState state, Analysis a)
    {
        Mesh mesh = state.filter != null ? state.filter.sharedMesh : null;
        if (mesh == null || !mesh.isReadable || a.mesh == null) return;
        Material lens = null;
        foreach (Material m in state.original)
            if (m != null && emissionOverride.ContainsKey(m)) { lens = m; break; }
        Texture2D mask;
        if (lens == null || !e30Reverse.TryGetValue(lens.GetTexture("baseColorTexture"), out mask) || mask == null) return;
        Shader glow = Resources.Load<Shader>("TestDriveGlow");
        if (glow == null || !glow.isSupported) return;

        int subCount = state.originalMesh.subMeshCount;
        var left = new List<int>();
        var right = new List<int>();
        for (int i = 0; i < a.appended.Count; i++)
        {
            int g = a.appended[i].x - 1;
            int k = a.sides ? g / 2 : g;
            if (a.kinds[k].role != Role.Tail) continue;
            bool isRight = a.sides && g % 2 == 1;
            (isRight ? right : left).AddRange(mesh.GetTriangles(subCount + i));
        }
        if (left.Count + right.Count == 0) return;

        reverseMesh = Object.Instantiate(mesh);
        reverseMesh.name = "E30 Reversing Lamps";
        int count = 0;
        var lists = new List<int>[2];
        if (left.Count > 0) { lists[count] = left; reverseSide[count] = a.sides ? -1 : 0; count++; }
        if (right.Count > 0) { lists[count] = right; reverseSide[count] = 1; count++; }
        reverseMesh.subMeshCount = count;
        reverseCount = count;
        for (int i = 0; i < count; i++) reverseMesh.SetTriangles(lists[i], i, false);
        reverseMesh.RecalculateBounds();

        reverseMaterial = new Material(glow) { name = "E30 Reversing Lamps", mainTexture = mask };
        if (lens.HasProperty("baseColorTexture_ST"))
        {
            Vector4 st = lens.GetVector("baseColorTexture_ST");
            reverseMaterial.mainTextureScale = new Vector2(st.x, st.y);
            reverseMaterial.mainTextureOffset = new Vector2(st.z, st.w);
        }
        reverseMaterial.SetVector(GlowColorId, Vector4.zero);
        reverseMaterial.SetFloat("_Edge", 0f);
        reverseMaterial.SetFloat("_NearFade", 0.3f);

        var go = new GameObject("Reversing Lamp Glow");
        go.transform.SetParent(state.renderer.transform, false);
        go.AddComponent<MeshFilter>().sharedMesh = reverseMesh;
        reverseOverlay = go.AddComponent<MeshRenderer>();
        var mats = new Material[count];
        for (int i = 0; i < count; i++) mats[i] = reverseMaterial;
        reverseOverlay.sharedMaterials = mats;
        reverseOverlay.shadowCastingMode = ShadowCastingMode.Off;
        reverseOverlay.receiveShadows = false;
        reverseOverlay.lightProbeUsage = LightProbeUsage.Off;
        reverseOverlay.reflectionProbeUsage = ReflectionProbeUsage.Off;
        reverseOverlay.enabled = false;
        reverseBlock = new MaterialPropertyBlock();
    }

    // ------------------------------------------------------------------ materials

    private static readonly int EmissiveFactor = Shader.PropertyToID("emissiveFactor");
    private static readonly int BaseColorFactor = Shader.PropertyToID("baseColorFactor");

    /// <summary>An emissive copy of a lamp material (the test car's own; its emission is set per slot by blocks).</summary>
    private Material Emitter(Material src, bool flat)
    {
        Dictionary<Material, Material> cache = flat ? flatEmitters : emitters;
        Material copy;
        if (cache.TryGetValue(src, out copy) && copy != null) return copy;
        copy = MakeEmissive(src, Color.black, flat);
        cache[src] = copy;
        return copy;
    }

    /// <summary>An emissive copy: the emission texture is the base colour texture when the source has none (the lamp
    /// graphic glows), or flat white (<paramref name="flat"/>: the colour comes from the factor alone).</summary>
    private static Material MakeEmissive(Material src, Color linear, bool flat)
    {
        var copy = new Material(src) { name = src.name + (flat ? " (flat lamp)" : " (lamp)") };
        copy.EnableKeyword("_EMISSIVE");
        Texture2D masked;
        if (flat && copy.HasProperty("emissiveTexture")) copy.SetTexture("emissiveTexture", Texture2D.whiteTexture);
        else if (emissionOverride.TryGetValue(src, out masked) && masked != null && copy.HasProperty("emissiveTexture"))
        {
            // The E30 lens: its own texture with the amber and reversing squares masked out, on the base texture's UVs.
            copy.SetTexture("emissiveTexture", masked);
            if (copy.HasProperty("baseColorTexture_ST") && copy.HasProperty("emissiveTexture_ST"))
                copy.SetVector("emissiveTexture_ST", copy.GetVector("baseColorTexture_ST"));
            if (copy.HasProperty("baseColorTexture_Rotation") && copy.HasProperty("emissiveTexture_Rotation"))
                copy.SetVector("emissiveTexture_Rotation", copy.GetVector("baseColorTexture_Rotation"));
            if (copy.HasProperty("baseColorTexture_texCoord") && copy.HasProperty("emissiveTexture_texCoord"))
                copy.SetFloat("emissiveTexture_texCoord", copy.GetFloat("baseColorTexture_texCoord"));
        }
        else if (copy.HasProperty("emissiveTexture") && copy.GetTexture("emissiveTexture") == null && copy.HasProperty("baseColorTexture"))
        {
            Texture baseMap = copy.GetTexture("baseColorTexture");
            if (baseMap != null)
            {
                copy.SetTexture("emissiveTexture", baseMap);
                if (copy.HasProperty("baseColorTexture_ST") && copy.HasProperty("emissiveTexture_ST"))
                    copy.SetVector("emissiveTexture_ST", copy.GetVector("baseColorTexture_ST"));
                if (copy.HasProperty("baseColorTexture_Rotation") && copy.HasProperty("emissiveTexture_Rotation"))
                    copy.SetVector("emissiveTexture_Rotation", copy.GetVector("baseColorTexture_Rotation"));
                if (copy.HasProperty("baseColorTexture_texCoord") && copy.HasProperty("emissiveTexture_texCoord"))
                    copy.SetFloat("emissiveTexture_texCoord", copy.GetFloat("baseColorTexture_texCoord"));
            }
        }
        if (copy.HasProperty(EmissiveFactor)) copy.SetColor(EmissiveFactor, linear.gamma);
        copy.globalIlluminationFlags = MaterialGlobalIlluminationFlags.EmissiveIsBlack;
        return copy;
    }

    private static readonly Dictionary<Material, Material> lensCopies = new Dictionary<Material, Material>();

    /// <summary>A clearer copy of a smoked lens (shared: the colour and alpha are the same on every car).</summary>
    private static Material LensCopy(Material src, float alpha)
    {
        Material copy;
        if (lensCopies.TryGetValue(src, out copy) && copy != null) return copy;
        copy = new Material(src) { name = src.name + " (clear lens)" };
        if (copy.HasProperty(BaseColorFactor))
        {
            Color c = copy.GetColor(BaseColorFactor);
            c.a = alpha;
            copy.SetColor(BaseColorFactor, c);
        }
        lensCopies[src] = copy;
        return copy;
    }

    // Traffic: one shared variant per source material and emission level, so the SRP Batcher keeps batching them.
    private static readonly Dictionary<long, Material> variants = new Dictionary<long, Material>();

    private static Material Variant(Material src, Color linear, bool flat)
    {
        int code = Quantise(linear);
        long key = ((long)src.GetInstanceID() << 32) ^ (uint)code ^ (flat ? 1L << 31 : 0L);
        Material m;
        if (variants.TryGetValue(key, out m) && m != null) return m;
        m = MakeEmissive(src, linear, flat);
        if (code == 0) m.DisableKeyword("_EMISSIVE");
        variants[key] = m;
        return m;
    }

    private static int Quantise(Color c)
    {
        int r = Mathf.Clamp(Mathf.RoundToInt(c.r * 40f), 0, 1023);
        int g = Mathf.Clamp(Mathf.RoundToInt(c.g * 40f), 0, 1023);
        int b = Mathf.Clamp(Mathf.RoundToInt(c.b * 40f), 0, 1023);
        return (r << 20) | (g << 10) | b;
    }

    // ------------------------------------------------------------------ headlights and rear lights (test car)

    private static readonly System.Reflection.FieldInfo ShadowTierField = typeof(UniversalAdditionalLightData).GetField(
        "m_AdditionalLightsShadowResolutionTier", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

    private void BuildHeadlights(TestDriveCarBuildInfo info)
    {
        TestDriveVehicle v = info.Vehicle;
        bool lit = false;
        var gone = new HashSet<GameObject>();
        foreach (Light old in v.Headlights)
        {
            if (old == null || !gone.Add(old.gameObject)) continue;
            lit |= old.enabled;
            if (old.gameObject == info.Root.gameObject) Destroy(old);
            else Destroy(old.gameObject);
        }
        foreach (Light l in info.Root.GetComponentsInChildren<Light>(true))
            if ((l.name == "Left Headlight" || l.name == "Right Headlight") && gone.Add(l.gameObject)) Destroy(l.gameObject);

        Texture2D cookie = TestDriveLampCookie.LowBeam(256, 100f);
        if (Quest)
        {
            // One merged lamp: with the cabin fill light the car uses two per-pixel lights.
            Vector3 p = (centres[0] + centres[1]) * 0.5f;
            Light merged = Spot("Headlights", info.Root, new Vector3(0f, p.y, p.z + 0.08f), Quaternion.identity, headColour, 5000f, 100f, 100f, 96f, cookie);
            merged.renderMode = LightRenderMode.ForcePixel;
            merged.shadows = LightShadows.None;
            merged.enabled = lit;
            heads = new[] { merged };
            headIntensity = 5000f;
        }
        else
        {
            heads = new Light[2];
            for (int i = 0; i < 2; i++)
            {
                Vector3 p = centres[i] + Vector3.forward * 0.08f;
                Light l = Spot(i == 0 ? "Low Beam Left" : "Low Beam Right", info.Root, p, Quaternion.identity, headColour, 2500f, 100f, 100f, 96f, cookie);
                l.renderMode = LightRenderMode.ForcePixel;
                l.shadows = LightShadows.Soft;
                l.shadowStrength = 0.9f;
                l.shadowNearPlane = 0.25f;
                l.shadowBias = 0.03f;
                l.shadowNormalBias = 0.4f;
                UniversalAdditionalLightData data = l.GetUniversalAdditionalLightData();
                if (data != null)
                {
                    data.usePipelineSettings = false;
                    // The tier has no public setter; it is the component's serialized field.
                    if (ShadowTierField != null) ShadowTierField.SetValue(data, UniversalAdditionalLightData.AdditionalLightsShadowResolutionTierMedium);
                    data.softShadowQuality = SoftShadowQuality.Medium;
                }
                l.enabled = lit;
                heads[i] = l;
            }
            headIntensity = 2500f;
        }
        v.Headlights = heads;
    }

    private void BuildRear(TestDriveCarBuildInfo info)
    {
        float rearZ = info.Body.size.z > 0.1f ? info.Body.min.z : -info.Vehicle.HalfLength;
        float tailY = hasCentre[2] || hasCentre[3] ? (centres[2].y + centres[3].y) * 0.5f : 0.85f;
        if (!Quest)
        {
            // Just behind the bumper at the lamps' height, aimed 10 deg down: real tail lamps shine almost level, so
            // their light reaches the road as a faint wash from about half a metre to a few metres behind the car (and
            // reddens whatever stands behind it). Aimed steeper (35 deg), it gathered into one bright red spot.
            rearLight = Spot("Rear Lamp Light", info.Root, new Vector3(0f, tailY - 0.05f, rearZ - 0.05f), Quaternion.Euler(10f, 180f, 0f),
                TailTint, 1.5f, 5f, 100f, 40f, null);
            rearLight.renderMode = LightRenderMode.Auto;
            rearLight.shadows = LightShadows.None;
            rearLight.enabled = false;
            return;
        }
        // Quest: no light, an additive sheen on the road behind the bumper.
        Shader glow = Resources.Load<Shader>("TestDriveGlow");
        if (glow == null || !glow.isSupported) return;
        rearGlowMaterial = new Material(glow) { name = "Rear Glow", mainTexture = TestDriveLampCookie.RearGlow() };
        rearGlowMaterial.SetColor("_Color", Color.black);
        rearGlowMaterial.SetFloat("_Edge", 0f);
        rearGlowMaterial.SetFloat("_NearFade", 0.5f);
        float y = info.Body.size.y > 0.1f ? info.Body.min.y + 0.035f : 0.035f;
        rearGlow = RearGlowQuad("Rear Glow", info.Root, rearZ, y, rearGlowMaterial);
        rearGlow.gameObject.SetActive(false);
    }

    /// <summary>The road sheen behind a car: 2.4 m wide, from 0.3 m under the bumper to 1.9 m behind it.</summary>
    public static MeshRenderer RearGlowQuad(string name, Transform parent, float rearZ, float y, Material material)
    {
        var mesh = new Mesh { name = "Rear Glow Quad" };
        mesh.vertices = new[]
        {
            new Vector3(-1.2f, 0f, rearZ - 1.9f), new Vector3(1.2f, 0f, rearZ - 1.9f),
            new Vector3(1.2f, 0f, rearZ + 0.3f), new Vector3(-1.2f, 0f, rearZ + 0.3f)
        };
        mesh.normals = new[] { Vector3.up, Vector3.up, Vector3.up, Vector3.up };
        mesh.uv = new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1) };
        mesh.triangles = new[] { 0, 2, 1, 0, 3, 2 };
        mesh.RecalculateBounds();
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = new Vector3(0f, y, 0f);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        MeshRenderer r = go.AddComponent<MeshRenderer>();
        r.sharedMaterial = material;
        r.shadowCastingMode = ShadowCastingMode.Off;
        r.receiveShadows = false;
        r.lightProbeUsage = LightProbeUsage.Off;
        r.reflectionProbeUsage = ReflectionProbeUsage.Off;
        return r;
    }

    private static Light Spot(string name, Transform parent, Vector3 position, Quaternion rotation, Color colour, float intensity, float range,
        float angle, float inner, Texture cookie)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = position;
        go.transform.localRotation = rotation;
        Light l = go.AddComponent<Light>();
        l.type = LightType.Spot;
        l.color = colour;
        l.intensity = intensity;
        l.range = range;
        l.spotAngle = angle;
        l.innerSpotAngle = inner;
        if (cookie != null) l.cookie = cookie;
        return l;
    }

    // ------------------------------------------------------------------ frame (test car)

    private void Update()
    {
        if (traffic || vehicle == null) return;
        Refresh(false);
    }

    private void Refresh(bool force)
    {
        if (traffic)
        {
            ApplyTraffic(LightsOn, Braking, null, true);
            return;
        }
        if (vehicle == null) return;
        bool running = vehicle.EngineRunning;
        LightsOn = vehicle.LightsOn;
        Braking = vehicle.BrakePedal > 0.05f;
        Reversing = running && vehicle.CurrentSelector == TestDriveVehicle.Selector.R;
        SlotGains(lampState, gains);

        for (int i = 0; i < channels.Count; i++)
        {
            Channel ch = channels[i];
            Color c = Level(ch, LightsOn, running, Braking, Reversing, vehicle.DoorAmount > 0.1f) * ChannelGain(ch);
            if (!force && c == ch.last) continue;
            ch.last = c;
            if (ch.renderer == null) continue;
            ch.renderer.GetPropertyBlock(block, ch.index);
            block.SetColor(EmissiveFactor, c.gamma);
            ch.renderer.SetPropertyBlock(block, ch.index);
        }

        // Headlights: a broken lamp goes out, a damaged one flickers.
        if (heads.Length == 2)
        {
            for (int i = 0; i < 2; i++)
            {
                if (heads[i] == null) continue;
                SetHead(heads[i], LightsOn && gains[i] > 0.01f, headIntensity * gains[i]);
            }
        }
        else if (heads.Length == 1 && heads[0] != null)
        {
            // The headset's merged lamp: half as bright with one front lamp broken, off with both.
            float g = (gains[0] + gains[1]) * 0.5f;
            SetHead(heads[0], LightsOn && g > 0.01f, headIntensity * g);
        }

        float rearGain = (gains[2] + gains[3]) * 0.5f;
        if (reverseOverlay != null)
        {
            bool on = Reversing && (gains[2] > 0.01f || gains[3] > 0.01f);
            if (reverseOverlay.enabled != on) reverseOverlay.enabled = on;
            if (on)
                for (int i = 0; i < reverseCount; i++)
                {
                    float g = reverseSide[i] < 0 ? gains[2] : reverseSide[i] > 0 ? gains[3] : Mathf.Max(gains[2], gains[3]);
                    if (g == reverseLast[i]) continue;
                    reverseLast[i] = g;
                    Color c = ReverseTint * (ReverseLevel * g);
                    reverseBlock.SetVector(GlowColorId, new Vector4(c.r, c.g, c.b, 1f));
                    reverseOverlay.SetPropertyBlock(reverseBlock, i);
                }
        }
        if (rearLight != null)
        {
            // Reversing wins over braking; the light only changes when its state does.
            int mode = rearGain <= 0.01f || (!Reversing && !Braking && !LightsOn) ? 0 : Reversing ? 3 : Braking ? 2 : 1;
            float gain = mode == 0 ? 0f : rearGain;
            if (mode != rearMode || gain != rearModeGain)
            {
                rearMode = mode;
                rearModeGain = gain;
                rearLight.enabled = mode != 0;
                if (mode == 3) { rearLight.color = ReverseLightColour; rearLight.intensity = 25f * gain; rearLight.range = 9f; }
                else if (mode == 2) { rearLight.color = RearRed; rearLight.intensity = 12f * gain; rearLight.range = 6f; }
                else if (mode == 1) { rearLight.color = RearRed; rearLight.intensity = 1.5f * gain; rearLight.range = 5f; }
            }
        }
        if (rearGlow != null)
        {
            Color c = Reversing ? Color.white * 0.10f : Braking ? Color.red * 0.16f : LightsOn ? Color.red * 0.025f : Color.black;
            c *= rearGain;
            if (c != lastRearGlow)
            {
                lastRearGlow = c;
                bool on = c.maxColorComponent > 0.0005f;
                if (rearGlow.gameObject.activeSelf != on) rearGlow.gameObject.SetActive(on);
                if (on) rearGlowMaterial.SetColor("_Color", c);
            }
        }
    }

    private static void SetHead(Light l, bool on, float intensity)
    {
        if (l.enabled != on) l.enabled = on;
        if (on && l.intensity != intensity) l.intensity = intensity;
    }

    private Color Level(Channel ch, bool lights, bool running, bool braking, bool reversing, bool doorOpen)
    {
        switch (ch.role)
        {
            case Role.Head:
                if (lights) return headColour * (HeadLevel * ch.scale);
                if (running && ch.drl) return headColour * (DrlLevel * ch.scale);
                return Color.black;
            case Role.Tail:
                if (braking) return BrakeTint * (BrakeLevel * ch.scale);
                if (lights) return TailTint * (TailLevel * ch.scale);
                return Color.black;
            case Role.Brake:
                return braking ? BrakeTint * (BrakeLevel * ch.scale) : Color.black;
            case Role.Reverse:
                return reversing ? ReverseTint * (ReverseLevel * ch.scale) : Color.black;
            case Role.Interior:
                return doorOpen ? InteriorTint * 0.5f : Color.black;
        }
        return Color.black;
    }

    private float ChannelGain(Channel ch)
    {
        if (ch.role == Role.Off || ch.role == Role.Interior) return 1f;
        int a = ch.front ? 0 : 2;
        if (ch.role == Role.Brake || ch.role == Role.Reverse || ch.role == Role.Tail) a = 2;
        if (ch.side < 0) return gains[a];
        if (ch.side > 0) return gains[a + 1];
        return Mathf.Max(gains[a], gains[a + 1]);
    }

    /// <summary>Per-slot multipliers this frame: 0 broken, a random 1 or 0.1 while flickering, else 1.</summary>
    public static void SlotGains(TestDriveLampState state, float[] gains)
    {
        for (int i = 0; i < 4; i++)
        {
            if (state == null) { gains[i] = 1f; continue; }
            if (state.Broken[i]) gains[i] = 0f;
            else if (state.FlickerUntil[i] > Time.time) gains[i] = Random.value > 0.35f ? 1f : 0.1f;
            else gains[i] = 1f;
        }
    }

    // ------------------------------------------------------------------ traffic

    /// <summary>Traffic: lamps lit by night level, brakes from the car's motion, per-slot gains from damage.
    /// Swaps shared material variants only where a lamp's level changed.</summary>
    public void ApplyTraffic(bool lights, bool braking, float[] slotGains, bool force = false)
    {
        if (slotGains != null) for (int i = 0; i < 4; i++) gains[i] = slotGains[i];
        LightsOn = lights;
        Braking = braking;
        Reversing = false;
        for (int i = 0; i < channels.Count; i++)
        {
            Channel ch = channels[i];
            float g = ChannelGain(ch) > 0.5f ? 1f : 0f;
            Color c = Level(ch, lights, !lights, braking, false, false) * g;
            int code = Quantise(c);
            if (!force && code == ch.lastVariant) continue;
            ch.lastVariant = code;
            foreach (RendererState s in renderers)
            {
                if (s.renderer != ch.renderer) continue;
                s.working[ch.index] = Variant(ch.source, c, ch.flat);
                s.dirty = true;
                break;
            }
        }
        foreach (RendererState s in renderers)
        {
            if (!s.dirty || s.renderer == null) continue;
            s.dirty = false;
            s.renderer.sharedMaterials = s.working;
        }
    }

    /// <summary>Puts a traffic car's meshes and materials back as they were (the test drive is over).</summary>
    public void RestoreTraffic()
    {
        foreach (RendererState s in renderers)
        {
            if (s.renderer == null) continue;
            if (s.filter != null && s.originalMesh != null) s.filter.sharedMesh = s.originalMesh;
            s.renderer.sharedMaterials = s.original;
        }
        renderers.Clear();
        channels.Clear();
    }

    private void OnDestroy()
    {
        foreach (Material m in emitters.Values) if (m != null) Destroy(m);
        foreach (Material m in flatEmitters.Values) if (m != null) Destroy(m);
        emitters.Clear();
        flatEmitters.Clear();
        if (rearGlowMaterial != null) Destroy(rearGlowMaterial);
        if (reverseMaterial != null) Destroy(reverseMaterial);
        if (reverseMesh != null) Destroy(reverseMesh);
    }

    private string Summary()
    {
        int head = 0, tail = 0, brake = 0, reverse = 0, off = 0, interior = 0, split = 0;
        foreach (RendererState r in renderers)
            if (r.working != null && r.original != null) split += r.working.Length - r.original.Length;
        foreach (Channel ch in channels)
            switch (ch.role)
            {
                case Role.Head: head++; break;
                case Role.Tail: tail++; break;
                case Role.Brake: brake++; break;
                case Role.Reverse: reverse++; break;
                case Role.Off: off++; break;
                case Role.Interior: interior++; break;
            }
        return kind + " head " + head + ", tail " + tail + ", brake " + brake + ", reverse " + reverse + ", off " + off + ", interior " + interior +
               "; centres FL " + Show(0) + " FR " + Show(1) + " RL " + Show(2) + " RR " + Show(3) + "; headlights " + heads.Length +
               (rearLight != null ? ", rear lamp light" : "") + (rearGlow != null ? ", rear glow" : "") +
               (reverseOverlay != null ? ", reversing overlay" : "") + "; " + split + " material slots added by lamp splits";
    }

    private string Show(int slot) => (hasCentre[slot] ? "" : "~") + "(" + centres[slot].x.ToString("0.00") + ", " + centres[slot].y.ToString("0.00") + ", " +
                                     centres[slot].z.ToString("0.00") + ")";
}
