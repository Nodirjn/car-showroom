using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Tyre marks of the test car: while a tyre slides on a hard surface (not grass or sand) it lays a strip, 4 mm above
/// the road, its strength from how hard the tyre slides: dark straight marks from locked wheels, arcs in a drift, light
/// marks at the limit. All marks of the car are one ring buffer of quads in one mesh (one material, one draw call),
/// fixed in size (2400 segments on the desktop, 900 on Quest); a new segment overwrites the oldest. Each mark fades
/// out over <see cref="FadeSeconds"/> in the shader (Resources/TestDrive/Handling/TyreMark.shader). Only the changed
/// part of the vertex buffer is uploaded; no allocation per frame.
/// </summary>
[DisallowMultipleComponent]
public sealed class TestDriveSkidMarks : MonoBehaviour
{
    public const float FadeSeconds = 60f;
    private const int DesktopSegments = 2400, QuestSegments = 900;
    private const float MinSegment = 0.2f, MaxSegment = 3f, Lift = 0.004f, MinStrength = 0.04f;

    [StructLayout(LayoutKind.Sequential)]
    private struct Vertex
    {
        public Vector3 position;
        public Color32 color;
        public Vector2 uv;
    }

    private TestDriveVehicle vehicle;
    private GameObject holder;
    private Mesh mesh;
    private Material material;
    private Vertex[] vertices;
    private int capacity, next, dirtyStart = -1, dirtyCount;
    private readonly bool[] hasLast = new bool[4];
    private readonly Vector3[] lastPoint = new Vector3[4], lastLeft = new Vector3[4], lastRight = new Vector3[4];
    private readonly bool[] lastEdge = new bool[4];
    private readonly byte[] lastAlpha = new byte[4];
    // Mark strength per wheel: rises at once, falls over about a third of a second (ABS pulses and short grip
    // recoveries leave one continuous, fading mark instead of dashes).
    private readonly float[] strength = new float[4];
    private float tyreWidth = 0.23f;

    private static readonly int NowId = Shader.PropertyToID("_SkidNow");
    private static readonly int FadeId = Shader.PropertyToID("_FadeSeconds");

    /// <summary>Segments laid since the start (for the checks), and the ring buffer's size.</summary>
    public int SegmentsLaid { get; private set; }
    public int Capacity => capacity;
    /// <summary>Segments laid by each wheel (front left, front right, rear left, rear right as the vehicle lists them).</summary>
    public readonly int[] SegmentsPerWheel = new int[4];
    public Renderer MarkRenderer { get; private set; }

    private void Start()
    {
        vehicle = GetComponent<TestDriveVehicle>();
        Shader shader = Resources.Load<Shader>("TestDrive/Handling/TyreMark");
        if (vehicle == null || shader == null || !shader.isSupported)
        {
            if (shader == null) Debug.LogWarning("[Test Drive] Tyre mark shader missing (Resources/TestDrive/Handling/TyreMark); no tyre marks.");
            enabled = false;
            return;
        }
        if (vehicle.Tyres != null) tyreWidth = vehicle.Tyres.Profile.TyreWidth;
        capacity = TestDriveLamps.Quest ? QuestSegments : DesktopSegments;
        vertices = new Vertex[capacity * 4];

        mesh = new Mesh { name = "Tyre Marks" };
        mesh.MarkDynamic();
        mesh.SetVertexBufferParams(capacity * 4,
            new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3),
            new VertexAttributeDescriptor(VertexAttribute.Color, VertexAttributeFormat.UNorm8, 4),
            new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float32, 2));
        var indices = new ushort[capacity * 6];
        for (int q = 0; q < capacity; q++)
        {
            int v = q * 4, k = q * 6;
            indices[k] = (ushort)v; indices[k + 1] = (ushort)(v + 2); indices[k + 2] = (ushort)(v + 1);
            indices[k + 3] = (ushort)(v + 1); indices[k + 4] = (ushort)(v + 2); indices[k + 5] = (ushort)(v + 3);
        }
        mesh.SetIndexBufferParams(indices.Length, IndexFormat.UInt16);
        const MeshUpdateFlags quiet = MeshUpdateFlags.DontValidateIndices | MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontNotifyMeshUsers;
        mesh.SetIndexBufferData(indices, 0, 0, indices.Length, quiet);
        mesh.SetVertexBufferData(vertices, 0, 0, vertices.Length, 0, quiet);
        mesh.subMeshCount = 1;
        mesh.SetSubMesh(0, new SubMeshDescriptor(0, indices.Length), quiet);
        mesh.bounds = new Bounds(Vector3.zero, new Vector3(20000f, 2000f, 20000f));

        material = new Material(shader) { name = "Tyre Marks" };
        material.SetFloat(FadeId, FadeSeconds);
        holder = new GameObject("Tyre Marks - " + name);
        holder.AddComponent<MeshFilter>().sharedMesh = mesh;
        MeshRenderer r = holder.AddComponent<MeshRenderer>();
        r.sharedMaterial = material;
        r.shadowCastingMode = ShadowCastingMode.Off;
        r.receiveShadows = false;
        r.lightProbeUsage = LightProbeUsage.Off;
        r.reflectionProbeUsage = ReflectionProbeUsage.Off;
        r.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
        r.allowOcclusionWhenDynamic = false;
        MarkRenderer = r;
    }

    private void OnDisable()
    {
        for (int i = 0; i < hasLast.Length; i++)
        {
            hasLast[i] = false;
            strength[i] = 0f;
        }
    }

    private void OnDestroy()
    {
        if (holder != null) Destroy(holder);
        if (mesh != null) Destroy(mesh);
        if (material != null) Destroy(material);
    }

    /// <summary>Removes every mark (tools).</summary>
    public void Clear()
    {
        if (vertices == null) return;
        System.Array.Clear(vertices, 0, vertices.Length);
        dirtyStart = 0;
        dirtyCount = capacity;
        next = 0;
        for (int i = 0; i < hasLast.Length; i++) hasLast[i] = false;
        Upload();
    }

    private void LateUpdate()
    {
        long probe = TestDriveTyreModel.ProbeBegin();
        Lay();
        TestDriveTyreModel.ProbeEnd(probe, 1);
    }

    private void Lay()
    {
        TestDriveTyreModel tyres = vehicle.Tyres;
        if (tyres == null || mesh == null) return;
        float now = Time.time;
        float dt = Time.deltaTime;
        material.SetFloat(NowId, now);
        bool moving = vehicle.Body != null && !vehicle.Body.isKinematic;
        int count = Mathf.Min(4, tyres.Wheels.Length);
        for (int i = 0; i < count; i++)
        {
            TestDriveTyreModel.Wheel w = tyres.Wheels[i];
            bool contact = moving && w.Grounded && w.Ground == TestDriveTyreModel.Surface.Hard;
            strength[i] = contact ? Mathf.Max(w.Mark, strength[i] - dt * 3f) : 0f;
            if (strength[i] <= MinStrength)
            {
                hasLast[i] = false;
                continue;
            }
            Vector3 p = w.Point + w.Normal * Lift;
            byte alpha = (byte)Mathf.Clamp(Mathf.RoundToInt(strength[i] * 255f), 0, 255);
            if (!hasLast[i])
            {
                hasLast[i] = true;
                lastEdge[i] = false;
                lastPoint[i] = p;
                lastAlpha[i] = 0;   // the strip fades in from its first point
                continue;
            }
            Vector3 d = p - lastPoint[i];
            float length = d.magnitude;
            if (length < MinSegment) continue;
            if (length > MaxSegment)
            {
                lastPoint[i] = p;
                lastEdge[i] = false;
                continue;
            }
            Vector3 along = d / length;
            Vector3 across = Vector3.Cross(w.Normal, along);
            float acrossLength = across.magnitude;
            if (acrossLength < 1e-4f) continue;
            // A tyre sliding sideways smears a wider band than one rolling straight.
            float sideways = Mathf.Abs(Mathf.Sin(w.SlipAngle * Mathf.Deg2Rad));
            float half = tyreWidth * 0.5f * Mathf.Lerp(1f, 1.6f, sideways);
            across *= half / acrossLength;
            Vector3 left1 = p - across, right1 = p + across;
            Vector3 left0 = lastEdge[i] ? lastLeft[i] : lastPoint[i] - across;
            Vector3 right0 = lastEdge[i] ? lastRight[i] : lastPoint[i] + across;
            AddQuad(left0, right0, left1, right1, lastAlpha[i], alpha, now);
            SegmentsLaid++;
            SegmentsPerWheel[i]++;
            lastPoint[i] = p;
            lastLeft[i] = left1;
            lastRight[i] = right1;
            lastEdge[i] = true;
            lastAlpha[i] = alpha;
        }
        Upload();
    }

    private void AddQuad(Vector3 left0, Vector3 right0, Vector3 left1, Vector3 right1, byte alpha0, byte alpha1, float now)
    {
        int quad = next;
        next = (next + 1) % capacity;
        int v = quad * 4;
        vertices[v] = new Vertex { position = left0, color = new Color32(255, 255, 255, alpha0), uv = new Vector2(0f, now) };
        vertices[v + 1] = new Vertex { position = right0, color = new Color32(255, 255, 255, alpha0), uv = new Vector2(1f, now) };
        vertices[v + 2] = new Vertex { position = left1, color = new Color32(255, 255, 255, alpha1), uv = new Vector2(0f, now) };
        vertices[v + 3] = new Vertex { position = right1, color = new Color32(255, 255, 255, alpha1), uv = new Vector2(1f, now) };
        if (dirtyCount == 0) dirtyStart = quad;
        dirtyCount = Mathf.Min(capacity, dirtyCount + 1);
    }

    private void Upload()
    {
        if (dirtyCount <= 0 || dirtyStart < 0) return;
        const MeshUpdateFlags quiet = MeshUpdateFlags.DontValidateIndices | MeshUpdateFlags.DontRecalculateBounds |
                                      MeshUpdateFlags.DontNotifyMeshUsers | MeshUpdateFlags.DontResetBoneBounds;
        int first = Mathf.Min(dirtyCount, capacity - dirtyStart);
        mesh.SetVertexBufferData(vertices, dirtyStart * 4, dirtyStart * 4, first * 4, 0, quiet);
        int rest = dirtyCount - first;
        if (rest > 0) mesh.SetVertexBufferData(vertices, 0, 0, rest * 4, 0, quiet);
        dirtyStart = -1;
        dirtyCount = 0;
    }
}
