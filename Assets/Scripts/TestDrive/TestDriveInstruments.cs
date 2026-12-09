using System;
using System.Collections.Generic;
using System.Reflection;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>Which instruments a test car shows.</summary>
public enum InstrumentKind
{
    /// <summary>No cluster behind the wheel (the Model 3): centre screen (build step 200) and the head-up display.</summary>
    CentreScreenAndHud,
    /// <summary>The model's own cluster artwork brought to life (the M4).</summary>
    ModelScreen,
    /// <summary>A built analogue cluster with needles (the E30, whose model has no instruments).</summary>
    AnalogDials,
    /// <summary>The Concept's display pod.</summary>
    ConceptPod,
    /// <summary>Nothing (an unknown car).</summary>
    None
}

/// <summary>
/// Real working instruments in the test cars (build step 205, "instruments"):
/// - M4: the dash's own atlas gets the Aurelle/InstrumentScreen shader; the cluster band's painted P / 0 mph are
///   replaced by live speed and gear, the rev arc and the (relabelled) speed arc light up, the coolant arc moves, and
///   the screens glow (backlight 1.0 by day, 0.4 at night). No extra draws.
/// - E30: an M3-style binnacle (hood, dial plate, four sprung needles) placed on the dash past the wheel.
/// - Concept: the pod display, upright, with live arcs, digits, gear and READY / SYSTEM FAULT.
/// It also reacts to damage (engine tell-tale, SRS, coolant, limp red zone, oil and charge lamps) and, in the headset,
/// shows the test drive's messages on the car's own display (<see cref="Message"/>, <see cref="SetHold"/>).
/// Values reach the shader through one Vector4 of state and one of warnings per frame, set on the car's own material
/// instance (SRP Batcher friendly). Nothing allocates per frame.
/// </summary>
public sealed class TestDriveInstruments : MonoBehaviour
{
    public const string Folder = "TestDrive/Instruments/";
    public const float NeedleA0 = -125f, NeedleSweep = 250f;          // clockwise degrees from 12 o'clock
    public const float SubA0 = -50f, SubSweep = 100f;
    public const float SpeedoMaxKmh = 260f, TachMaxRpm = 8000f;
    public const float FuelLevel = 0.7f, CoolantNormal = 0.45f;

    private static readonly int StateId = Shader.PropertyToID("_State");
    private static readonly int WarnId = Shader.PropertyToID("_Warn");
    private static readonly int GlowId = Shader.PropertyToID("_Glow");
    private static readonly int GlowColorId = Shader.PropertyToID("_GlowColor");
    private static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");
    private static readonly int BandMapId = Shader.PropertyToID("_BandMap");
    private static readonly int MaskMapId = Shader.PropertyToID("_MaskMap");
    private static readonly int GlyphMapId = Shader.PropertyToID("_GlyphMap");
    private static readonly int ColorId = Shader.PropertyToID("_Color");
    private static readonly int CullId = Shader.PropertyToID("_Cull");
    private static readonly int AmbientId = Shader.PropertyToID("_Ambient");

    private static Material baseMaterial;
    private static bool baseChecked;
    // The vehicle's coolant leak, read when that member exists.
    private static MemberInfo coolantMember;
    private static bool coolantChecked;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        baseMaterial = null;
        baseChecked = false;
        coolantMember = null;
        coolantChecked = false;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Register()
    {
        TestDriveCarBuilder.AddBuildStep("instruments", 205, Attach);
    }

    public static InstrumentKind KindOf(TestDriveCarProfile profile)
    {
        if (profile == null) return InstrumentKind.None;
        if (!profile.HasDriverCluster) return InstrumentKind.CentreScreenAndHud;
        switch (profile.Key)
        {
            case "M4": return InstrumentKind.ModelScreen;
            case "E30": return InstrumentKind.AnalogDials;
            case "Concept": return InstrumentKind.ConceptPod;
            default: return InstrumentKind.None;
        }
    }

    /// <summary>Needle angle (clockwise degrees from 12 o'clock) of a main dial for <paramref name="value"/> of
    /// <paramref name="max"/>.</summary>
    public static float DialAngle(float value, float max) => NeedleA0 + NeedleSweep * Mathf.Clamp01(value / max);

    // ------------------------------------------------------------------ state

    private TestDriveVehicle vehicle;
    private TestDriveDayNight world;
    private float nextWorldLookup;
    private Vector4 state = new Vector4(0f, 100f, 0f, 0f), warn = new Vector4(0f, 0.9f, CoolantNormal, 0f);
    private Vector4 shownState = new Vector4(-1f, -1f, -1f, -1f), shownWarn = new Vector4(-1f, -1f, -1f, -1f);
    private float daylight = 1f;
    private bool ignition;
    private float coolant = CoolantNormal;
    private bool srs, drivetrainToastShown;
    private float glow, shownGlow = -1f;

    // E30 parts.
    private Material plateMaterial, needleMaterial;
    private Transform speedNeedle, tachNeedle, fuelNeedle, coolantNeedle;
    private Needle speedSpring, tachSpring, fuelSpring, coolantSpring;

    // The headset's message label on the car's display.
    private RectTransform labelRoot;
    private TextMeshProUGUI labelText;
    private RectTransform holdFill;
    private GameObject holdBar;
    private string message = string.Empty;
    private float messageUntil;
    private bool persistent;

    public InstrumentKind Kind { get; private set; } = InstrumentKind.None;
    /// <summary>The screen material instance (M4 dash, Concept pod) or the E30 dial plate's.</summary>
    public Material ScreenMaterial { get; private set; }
    public Renderer ScreenRenderer { get; private set; }
    /// <summary>Last values sent to the shader: (speed km/h, gear code, rpm 0..1, backlight).</summary>
    public Vector4 State => state;
    /// <summary>Last warnings sent: M4 and Concept (flags, red from, coolant or power, regeneration); E30 (oil lamp,
    /// charge lamp, check-engine lamp, 0).</summary>
    public Vector4 Warn => warn;
    public bool Ignition => ignition;
    public float Coolant01 => coolant;
    public bool EngineLamp { get; private set; }
    public bool SrsLamp => srs;
    public bool SystemFault { get; private set; }
    /// <summary>E30 needle angles, clockwise degrees from 12 o'clock.</summary>
    public float SpeedNeedleDeg => speedSpring.angle;
    public float TachNeedleDeg => tachSpring.angle;
    public float FuelNeedleDeg => fuelSpring.angle;
    public float CoolantNeedleDeg => coolantSpring.angle;
    public bool MessageActive => labelRoot != null && labelRoot.gameObject.activeSelf;

    private struct Needle
    {
        public float angle, velocity, lastTarget, targetRate;
        public float omega, zeta;
        public bool primed;

        public void Step(float target, float dt)
        {
            if (!primed) { angle = target; lastTarget = target; primed = true; return; }
            if (dt <= 0f) return;
            // Critically damped (or slightly under-damped) follower of a moving target: the damping acts on the
            // velocity error, so a steadily climbing speed is followed without lag.
            float rate = (target - lastTarget) / dt;
            targetRate = Mathf.Lerp(targetRate, rate, Mathf.Clamp01(dt * 12f));
            lastTarget = target;
            int steps = Mathf.Clamp(Mathf.CeilToInt(dt / 0.004f), 1, 16);
            float h = dt / steps;
            for (int i = 0; i < steps; i++)
            {
                float accel = omega * omega * (target - angle) + 2f * zeta * omega * (targetRate - velocity);
                velocity += accel * h;
                angle += velocity * h;
            }
        }
    }

    // ------------------------------------------------------------------ build step

    public static void Attach(TestDriveCarBuildInfo info)
    {
        TestDriveVehicle vehicle = info.Vehicle;
        if (vehicle == null || info.Root == null) return;
        InstrumentKind kind = KindOf(vehicle.Profile);
        if (kind == InstrumentKind.CentreScreenAndHud || kind == InstrumentKind.None) return;
        if (!EnsureBase()) return;
        TestDriveInstruments instruments = info.Root.gameObject.AddComponent<TestDriveInstruments>();
        instruments.vehicle = vehicle;
        instruments.Kind = kind;
        bool built;
        try
        {
            built = kind == InstrumentKind.ModelScreen ? instruments.BuildM4(info)
                : kind == InstrumentKind.AnalogDials ? instruments.BuildE30(info)
                : instruments.BuildPod(info);
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            built = false;
        }
        if (!built)
        {
            Debug.LogWarning("[Test Drive] " + vehicle.Profile.DisplayName + ": no " + kind + " instruments built.");
            instruments.Kind = InstrumentKind.None;
            Destroy(instruments);
            return;
        }
        instruments.speedSpring = new Needle { omega = 9f, zeta = 1f };
        instruments.tachSpring = new Needle { omega = 16f, zeta = 0.75f };
        instruments.fuelSpring = new Needle { omega = 4f, zeta = 1f };
        instruments.coolantSpring = new Needle { omega = 4f, zeta = 1f };
        vehicle.Repairing += instruments.OnRepair;
        instruments.Apply(true);
    }

    private static bool EnsureBase()
    {
        if (baseMaterial != null) return true;
        if (baseChecked) return false;
        baseChecked = true;
        baseMaterial = Resources.Load<Material>(Folder + "InstrumentScreen");
        if (baseMaterial == null || baseMaterial.shader == null || !baseMaterial.shader.isSupported)
        {
            Debug.LogWarning("[Test Drive] Resources/" + Folder + "InstrumentScreen.mat is missing or its shader is unsupported; no live instruments.");
            baseMaterial = null;
            return false;
        }
        return true;
    }

    private static Material NewMaterial(string name, string keyword)
    {
        var m = new Material(baseMaterial) { name = name };
        m.DisableKeyword("_INSTR_M4");
        m.DisableKeyword("_INSTR_POD");
        if (!string.IsNullOrEmpty(keyword)) m.EnableKeyword(keyword);
        // No lamps and no glow until the instruments set them (the needles and the hood never light a lamp).
        m.SetVector(WarnId, Vector4.zero);
        m.SetFloat(GlowId, 0f);
        return m;
    }

    private static bool FindMaterialSlot(Transform root, Func<Renderer, Material, bool> match, out MeshRenderer renderer, out int slot)
    {
        foreach (MeshRenderer r in root.GetComponentsInChildren<MeshRenderer>(true))
        {
            Material[] mats = r.sharedMaterials;
            for (int i = 0; i < mats.Length; i++)
                if (mats[i] != null && match(r, mats[i]))
                {
                    renderer = r;
                    slot = i;
                    return true;
                }
        }
        renderer = null;
        slot = -1;
        return false;
    }

    private void SwapMaterial(MeshRenderer renderer, int slot, Material material)
    {
        Material[] mats = renderer.sharedMaterials;
        mats[slot] = material;
        renderer.sharedMaterials = mats;
        ScreenRenderer = renderer;
        ScreenMaterial = material;
    }

    // ------------------------------------------------------------------ M4

    private bool BuildM4(TestDriveCarBuildInfo info)
    {
        if (!FindMaterialSlot(info.Root, (r, m) => m.name.StartsWith("Car_M4_Interior_Dash", StringComparison.Ordinal) ||
                                                   m.name.IndexOf("Meshesdash11Mtl", StringComparison.Ordinal) >= 0, out MeshRenderer renderer, out int slot) &&
            !FindMaterialSlot(info.Root, (r, m) => r.name == "Object_15" || r.name == "Object_11", out renderer, out slot))
            return false;
        Material original = renderer.sharedMaterials[slot];
        Texture atlas = original.HasProperty("baseColorTexture") ? original.GetTexture("baseColorTexture")
            : original.HasProperty("_BaseMap") ? original.GetTexture("_BaseMap") : original.mainTexture;
        if (atlas == null) return false;
        Material m = NewMaterial("M4 Instrument Screen", "_INSTR_M4");
        m.SetTexture(BaseMapId, atlas);
        m.SetTexture(BandMapId, Resources.Load<Texture2D>(Folder + "M4ClusterBand"));
        m.SetTexture(MaskMapId, Resources.Load<Texture2D>(Folder + "M4ClusterArcs"));
        m.SetFloat(CullId, 0f);
        SwapMaterial(renderer, slot, m);

        // Message label over the top of the cluster, between the arcs (band pixels -> mesh UV -> car space).
        Vector3 centre, right, up;
        if (FrameOnMesh(info.Root, renderer, new Vector2(500f / 1024f, 120f / 1024f), new Vector2(620f / 1024f, 120f / 1024f),
                new Vector2(500f / 1024f, 60f / 1024f), out centre, out right, out up))
            BuildLabel(info.Root, centre + Vector3.Cross(up, right).normalized * 0.0012f, right, up, 0.19f, 0.032f, 0.0075f,
                new Color(1f, 0.62f, 0.12f, 1f));
        Debug.Log("[Test Drive] Instruments M4: live cluster on " + renderer.name + " (" + original.name + "), atlas " + atlas.name + ".");
        return true;
    }

    // ------------------------------------------------------------------ Concept

    private bool BuildPod(TestDriveCarBuildInfo info)
    {
        if (!FindMaterialSlot(info.Root, (r, m) => m.name.StartsWith("Car_Concept_Dashboard", StringComparison.Ordinal) ||
                                                   (m.name == "Dashboard" && r.name.IndexOf("SteeringDash", StringComparison.Ordinal) >= 0),
                out MeshRenderer renderer, out int slot))
            return false;
        Material m = NewMaterial("Concept Pod Screen", "_INSTR_POD");
        m.SetTexture(BaseMapId, Resources.Load<Texture2D>(Folder + "ConceptDisplayStatic"));
        m.SetTextureScale(BaseMapId, Vector2.one);
        m.SetTextureOffset(BaseMapId, Vector2.zero);
        m.SetTexture(MaskMapId, Resources.Load<Texture2D>(Folder + "ConceptDisplayArcs"));
        m.SetFloat(CullId, 0f);
        SwapMaterial(renderer, slot, m);

        // Message label on the pod's top line (the AURELLE line), generator pixels -> UV (v up).
        Vector3 centre, right, up;
        if (FrameOnMesh(info.Root, renderer, new Vector2(0.5f, 1f - 56f / 256f), new Vector2(0.65f, 1f - 56f / 256f),
                new Vector2(0.5f, 1f - 20f / 256f), out centre, out right, out up))
            BuildLabel(info.Root, centre + Vector3.Cross(up, right).normalized * 0.0012f, right, up, 0.2f, 0.03f, 0.0075f,
                new Color(1f, 0.62f, 0.12f, 1f));
        Debug.Log("[Test Drive] Instruments Concept: live pod on " + renderer.name + ".");
        return true;
    }

    /// <summary>
    /// Car-space point of <paramref name="uv"/> on the renderer's mesh, and unit directions toward the UVs
    /// <paramref name="uvRight"/> and <paramref name="uvUp"/> (so a label can be laid on the face).
    /// </summary>
    private static bool FrameOnMesh(Transform root, MeshRenderer renderer, Vector2 uv, Vector2 uvRight, Vector2 uvUp,
        out Vector3 centre, out Vector3 right, out Vector3 up)
    {
        centre = right = up = Vector3.zero;
        MeshFilter filter = renderer.GetComponent<MeshFilter>();
        Mesh mesh = filter != null ? filter.sharedMesh : null;
        if (mesh == null || !mesh.isReadable) return false;
        Vector3[] v = mesh.vertices;
        Vector2[] t = mesh.uv;
        int[] tris = mesh.triangles;
        if (t == null || t.Length != v.Length) return false;
        Matrix4x4 toCar = root.worldToLocalMatrix * renderer.transform.localToWorldMatrix;
        if (!UvPoint(v, t, tris, uv, toCar, out centre)) return false;
        if (!UvPoint(v, t, tris, uvRight, toCar, out Vector3 r) || !UvPoint(v, t, tris, uvUp, toCar, out Vector3 u)) return false;
        right = (r - centre).normalized;
        up = Vector3.ProjectOnPlane(u - centre, right).normalized;
        return right.sqrMagnitude > 0.5f && up.sqrMagnitude > 0.5f;
    }

    private static bool UvPoint(Vector3[] v, Vector2[] t, int[] tris, Vector2 uv, Matrix4x4 toCar, out Vector3 point)
    {
        for (int i = 0; i + 2 < tris.Length; i += 3)
        {
            Vector2 a = t[tris[i]], b = t[tris[i + 1]], c = t[tris[i + 2]];
            float d = (b.y - c.y) * (a.x - c.x) + (c.x - b.x) * (a.y - c.y);
            if (Mathf.Abs(d) < 1e-10f) continue;
            float l1 = ((b.y - c.y) * (uv.x - c.x) + (c.x - b.x) * (uv.y - c.y)) / d;
            float l2 = ((c.y - a.y) * (uv.x - c.x) + (a.x - c.x) * (uv.y - c.y)) / d;
            float l3 = 1f - l1 - l2;
            if (l1 < -1e-4f || l2 < -1e-4f || l3 < -1e-4f) continue;
            point = toCar.MultiplyPoint3x4(v[tris[i]] * l1 + v[tris[i + 1]] * l2 + v[tris[i + 2]] * l3);
            return true;
        }
        point = Vector3.zero;
        return false;
    }

    // ------------------------------------------------------------------ E30

    private const float PlateW = 0.36f, PlateH = 0.135f;           // 1024 x 384 face pixels
    private const float PxToM = PlateW / 1024f;

    private static Vector3 FacePoint(float px, float py, float z) => new Vector3((px - 512f) * PxToM, (192f - py) * PxToM, z);

    private bool BuildE30(TestDriveCarBuildInfo info)
    {
        if (!TestDriveCluster.FindDashSurface(info.Root, vehicle, info.BodyRenderers, out TestDriveCluster.DashSurface surface)) return false;
        Vector3 toEye = (surface.Eye - surface.Point).normalized;
        // Face the eye, standing a little more upright than the dash surface; the plate sits 1 cm in front of it.
        Vector3 forward = Vector3.Slerp(-surface.Normal, -toEye, 0.7f).normalized;
        forward = Vector3.ProjectOnPlane(forward, Vector3.right * Mathf.Sign(1f)).sqrMagnitude > 0.01f ? forward : -toEye;
        var holder = new GameObject("Analogue Cluster").transform;
        holder.SetParent(info.Root, false);
        holder.localRotation = Quaternion.LookRotation(forward, Vector3.up);
        // 1 cm in front of the surface, or as much nearer the eye (up to 12 cm more) as it takes for the dash top not
        // to hide the plate's upper edge (the E30's dash has no recess for a cluster).
        var dash = new TestDriveCluster.Occluders(info.Root, info.BodyRenderers, vehicle.SteeringPivot, null);
        MeshRenderer[] wheelParts = vehicle.SteeringPivot != null ? vehicle.SteeringPivot.GetComponentsInChildren<MeshRenderer>() : null;
        var cabin = new TestDriveCluster.Occluders(info.Root, info.BodyRenderers, vehicle.SteeringPivot, wheelParts);
        float pull = 0.01f;
        int tries = 0;
        for (; tries <= 12; tries++)
        {
            pull = 0.01f + tries * 0.01f;
            Vector3 at = surface.Point + toEye * pull + holder.localRotation * new Vector3(0f, 0.02f, 0f);
            if (PlateVisible(dash, surface.Eye, at, holder.localRotation)) break;
        }
        if (tries > 12) pull = 0.07f;
        // Then fit the dials into the steering wheel's upper opening as the eye sees it: lower the binnacle (up to
        // 6 cm) and shrink it (to 80 %) until the tops of both dials clear the rim, keeping the best fit found.
        Vector3 start = surface.Point + toEye * pull + holder.localRotation * new Vector3(0f, 0.02f, 0f);
        Vector3 down = holder.localRotation * Vector3.down;
        float[] scales = { 1f, 0.9f, 0.8f };
        int bestSeen = -1;
        float bestDrop = 0f, bestScale = 1f;
        for (int k = 0; k < scales.Length && bestSeen < DialSamples; k++)
            for (float drop = 0f; drop <= 0.0601f; drop += 0.01f)
            {
                int seen = DialsSeen(cabin, surface.Eye, start + down * drop, holder.localRotation, scales[k]);
                if (seen > bestSeen) { bestSeen = seen; bestDrop = drop; bestScale = scales[k]; }
                if (seen >= DialSamples) break;
            }
        holder.localPosition = start + down * bestDrop;
        holder.localScale = Vector3.one * bestScale;

        // Dial plate.
        plateMaterial = NewMaterial("E30 Dial Plate", null);
        plateMaterial.SetTexture(BaseMapId, Resources.Load<Texture2D>(Folder + "E30ClusterFace"));
        plateMaterial.SetTexture(MaskMapId, Resources.Load<Texture2D>(Folder + "E30ClusterGlow"));
        plateMaterial.SetColor(GlowColorId, new Color(1f, 0.45f, 0.12f, 1f));
        plateMaterial.SetFloat(CullId, 0f);
        plateMaterial.SetFloat(AmbientId, 0.9f);
        var plateMesh = new Mesh { name = "E30 Dial Plate" };
        plateMesh.SetVertices(new List<Vector3> { FacePoint(0f, 384f, 0f), FacePoint(1024f, 384f, 0f), FacePoint(1024f, 0f, 0f), FacePoint(0f, 0f, 0f) });
        plateMesh.SetNormals(new List<Vector3> { Vector3.back, Vector3.back, Vector3.back, Vector3.back });
        plateMesh.SetUVs(0, new List<Vector2> { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(0f, 1f) });
        plateMesh.SetColors(new List<Color> { Color.white, Color.white, Color.white, Color.white });
        plateMesh.SetTriangles(new[] { 0, 2, 1, 0, 3, 2 }, 0);
        plateMesh.RecalculateBounds();
        MeshRenderer plate = Part("Dial Plate", holder, plateMesh, plateMaterial);
        ScreenRenderer = plate;
        ScreenMaterial = plateMaterial;

        // Hood: a half-shell of the dash's own material and palette colour (or dark plastic).
        Material hoodMaterial;
        Vector2 hoodUv = surface.Uv;
        if (surface.Renderer != null && surface.SubMesh < surface.Renderer.sharedMaterials.Length && surface.Renderer.sharedMaterials[surface.SubMesh] != null)
            hoodMaterial = surface.Renderer.sharedMaterials[surface.SubMesh];
        else
        {
            hoodMaterial = NewMaterial("E30 Binnacle", null);
            hoodMaterial.SetColor(ColorId, new Color(0.035f, 0.035f, 0.04f, 1f));
            hoodMaterial.SetFloat(CullId, 0f);
        }
        Part("Binnacle Hood", holder, HoodMesh(hoodUv), hoodMaterial);

        // Needles with their hubs.
        needleMaterial = NewMaterial("E30 Needles", null);
        needleMaterial.SetColor(GlowColorId, new Color(0.95f, 0.25f, 0.08f, 1f));
        needleMaterial.SetFloat(CullId, 0f);
        needleMaterial.SetFloat(AmbientId, 1.2f);
        speedNeedle = NeedlePart("Speed Needle", holder, FacePoint(TestDriveInstrumentsLayout.SpeedX, TestDriveInstrumentsLayout.DialY, -0.004f), 0.049f, 0.0045f, 0.0065f);
        tachNeedle = NeedlePart("Tach Needle", holder, FacePoint(TestDriveInstrumentsLayout.TachX, TestDriveInstrumentsLayout.DialY, -0.004f), 0.049f, 0.0045f, 0.0065f);
        coolantNeedle = NeedlePart("Coolant Needle", holder, FacePoint(TestDriveInstrumentsLayout.CoolantX, TestDriveInstrumentsLayout.SubY, -0.003f),
            TestDriveInstrumentsLayout.SmallR * 0.9f * PxToM, 0.0022f, 0.003f);
        fuelNeedle = NeedlePart("Fuel Needle", holder, FacePoint(TestDriveInstrumentsLayout.FuelX, TestDriveInstrumentsLayout.SubY, -0.003f),
            TestDriveInstrumentsLayout.SubR * 0.9f * PxToM, 0.0026f, 0.0035f);

        // Message label on the hood, above the plate, facing the eye.
        BuildLabel(info.Root, holder.localPosition + holder.localRotation * (new Vector3(0f, PlateH * 0.5f + HoodRise + 0.04f, -HoodReach - 0.004f) * bestScale),
            holder.localRotation * Vector3.right, holder.localRotation * Vector3.up, 0.32f, 0.054f, 0.015f, new Color(1f, 0.62f, 0.12f, 1f));
        Debug.Log("[Test Drive] Instruments E30: binnacle at " + holder.localPosition.ToString("F3") + " facing " + forward.ToString("F2") +
                  ", " + (pull * 100f).ToString("F0") + " cm in front of the dash" + (tries > 12 ? " (the top edge stays hidden)" : "") +
                  ", lowered " + (bestDrop * 100f).ToString("F0") + " cm, scale " + bestScale.ToString("F2") + ", " + bestSeen + " of " + DialSamples + " dial points in view" +
                  " on " + (surface.Renderer != null ? surface.Renderer.name : "?") + " (sub-mesh " + surface.SubMesh + ", uv " + surface.Uv.ToString("F3") + ").");
        return true;
    }

    private const int DialSamples = 10;

    /// <summary>How many of the dials' sample points (each dial's centre, top and upper sides, and the sub-gauges) the
    /// eye sees past the dash and the steering wheel, with the binnacle at <paramref name="at"/> scaled by
    /// <paramref name="scale"/>.</summary>
    private static int DialsSeen(TestDriveCluster.Occluders cabin, Vector3 eye, Vector3 at, Quaternion rotation, float scale)
    {
        int seen = 0;
        for (int dial = 0; dial < 2; dial++)
        {
            float cx = dial == 0 ? TestDriveInstrumentsLayout.SpeedX : TestDriveInstrumentsLayout.TachX;
            float r = TestDriveInstrumentsLayout.DialR * 0.8f;
            for (int i = 0; i < 5; i++)
            {
                float px = cx, py = TestDriveInstrumentsLayout.DialY;
                if (i == 1) py -= r;
                else if (i == 2) { px -= r * 0.75f; py -= r * 0.5f; }
                else if (i == 3) { px += r * 0.75f; py -= r * 0.5f; }
                else if (i == 4) { px = dial == 0 ? TestDriveInstrumentsLayout.FuelX : TestDriveInstrumentsLayout.CoolantX; py = TestDriveInstrumentsLayout.SubY; }
                Vector3 point = at + rotation * (FacePoint(px, py, -0.002f) * scale);
                if (!cabin.Blocked(eye, point)) seen++;
            }
        }
        return seen;
    }

    /// <summary>The plate's upper edge (centre and both quarters, 4 mm in) and its centre seen from the eye.</summary>
    private static bool PlateVisible(TestDriveCluster.Occluders dash, Vector3 eye, Vector3 at, Quaternion rotation)
    {
        float top = PlateH * 0.5f - 0.004f;
        for (int i = 0; i < 4; i++)
        {
            Vector3 local = i == 3 ? Vector3.zero : new Vector3((i - 1) * PlateW * 0.3f, top, 0f);
            if (dash.Blocked(eye, at + rotation * local)) return false;
        }
        return true;
    }

    private static MeshRenderer Part(string name, Transform parent, Mesh mesh, Material material)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        MeshRenderer r = go.AddComponent<MeshRenderer>();
        r.sharedMaterial = material;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        r.receiveShadows = false;
        r.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.BlendProbes;
        r.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
        return r;
    }

    private Transform NeedlePart(string name, Transform holder, Vector3 pivot, float length, float baseWidth, float hubRadius)
    {
        var p = new GameObject(name + " Pivot").transform;
        p.SetParent(holder, false);
        p.localPosition = pivot;
        var vertices = new List<Vector3>();
        var colours = new List<Color>();
        var normals = new List<Vector3>();
        var tris = new List<int>();
        var red = new Color(0.95f, 0.25f, 0.08f, 1f);
        var black = new Color(0.02f, 0.02f, 0.022f, 0f);
        // Tapered needle along +y: tail, body, tip (8 triangles).
        float tail = length * 0.22f, tip = baseWidth * 0.3f;
        Vector3[] outline =
        {
            new Vector3(-baseWidth * 0.35f, -tail, 0f), new Vector3(baseWidth * 0.35f, -tail, 0f),
            new Vector3(-baseWidth * 0.5f, 0f, 0f), new Vector3(baseWidth * 0.5f, 0f, 0f),
            new Vector3(-baseWidth * 0.4f, length * 0.5f, 0f), new Vector3(baseWidth * 0.4f, length * 0.5f, 0f),
            new Vector3(-tip * 0.5f, length * 0.97f, 0f), new Vector3(tip * 0.5f, length * 0.97f, 0f),
            new Vector3(0f, length, 0f)
        };
        foreach (Vector3 v in outline) { vertices.Add(v); colours.Add(red); normals.Add(Vector3.back); }
        int[] needleTris = { 0, 2, 1, 1, 2, 3, 2, 4, 3, 3, 4, 5, 4, 6, 5, 5, 6, 7, 6, 8, 7 };
        tris.AddRange(needleTris);
        // Black hub disc just in front (12 triangles).
        int centre = vertices.Count;
        vertices.Add(new Vector3(0f, 0f, -0.0008f));
        colours.Add(black);
        normals.Add(Vector3.back);
        for (int i = 0; i < 12; i++)
        {
            float a = i * Mathf.PI * 2f / 12f;
            vertices.Add(new Vector3(Mathf.Cos(a) * hubRadius, Mathf.Sin(a) * hubRadius, -0.0008f));
            colours.Add(black);
            normals.Add(Vector3.back);
        }
        for (int i = 0; i < 12; i++) { tris.Add(centre); tris.Add(centre + 1 + (i + 1) % 12); tris.Add(centre + 1 + i); }
        var mesh = new Mesh { name = name };
        mesh.SetVertices(vertices);
        mesh.SetColors(colours);
        mesh.SetNormals(normals);
        var uvs = new List<Vector2>(vertices.Count);
        for (int i = 0; i < vertices.Count; i++) uvs.Add(new Vector2(0.5f, 0.5f));
        mesh.SetUVs(0, uvs);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateBounds();
        // The needle material's textures are white: tint by vertex colour, glow where alpha is 1.
        Part(name, p, mesh, needleMaterial);
        return p;
    }

    /// <summary>The binnacle's half-shell: an arch over the plate, 1 cm thick, from 1.2 cm in front of the plate to
    /// 8.5 cm behind it, its feet 6 mm below the plate's lower edge (sunk into the dash). About 100 triangles.</summary>
    private const float HoodRise = 0.03f, HoodReach = 0.012f;

    private static Mesh HoodMesh(Vector2 uv)
    {
        const int n = 16;
        // The roof stands 3 cm above the plate and reaches only 1.2 cm in front of it: the eye sits above the hood, so
        // a deeper overhang would hide the top of the dials.
        const float halfW = 0.2f, foot = -PlateH * 0.5f - 0.006f, top = PlateH * 0.5f + HoodRise, thick = 0.01f;
        const float front = -HoodReach, back = 0.085f;
        var inner = new Vector2[n + 1];
        var outer = new Vector2[n + 1];
        for (int i = 0; i <= n; i++)
        {
            float t = Mathf.PI * (1f - (float)i / n);
            float c = Mathf.Cos(t), s = Mathf.Sin(t);
            float y = foot + (top - foot) * Mathf.Pow(Mathf.Max(0f, s), 0.3f);
            inner[i] = new Vector2(halfW * c, y);
            Vector2 dir = new Vector2(c, Mathf.Max(0f, s) * 1.2f + 0.0001f).normalized;
            outer[i] = inner[i] + dir * thick;
            if (i == 0 || i == n) outer[i] = new Vector2(inner[i].x + Mathf.Sign(c) * thick, inner[i].y);
        }
        var vertices = new List<Vector3>();
        var normals = new List<Vector3>();
        var tris = new List<int>();
        void Strip(Vector2[] ring, float z0, float z1, bool inward)
        {
            int start = vertices.Count;
            for (int i = 0; i <= n; i++)
            {
                Vector2 tangent = ring[Mathf.Min(n, i + 1)] - ring[Mathf.Max(0, i - 1)];
                Vector3 nrm = new Vector3(tangent.y, -tangent.x, 0f).normalized;
                if (inward) nrm = -nrm;
                vertices.Add(new Vector3(ring[i].x, ring[i].y, z0)); normals.Add(nrm);
                vertices.Add(new Vector3(ring[i].x, ring[i].y, z1)); normals.Add(nrm);
            }
            for (int i = 0; i < n; i++)
            {
                int a = start + i * 2;
                tris.Add(a); tris.Add(a + 1); tris.Add(a + 2);
                tris.Add(a + 2); tris.Add(a + 1); tris.Add(a + 3);
            }
        }
        Strip(inner, front, back, true);
        Strip(outer, front - 0.004f, back, false);
        int lip = vertices.Count;
        for (int i = 0; i <= n; i++)
        {
            vertices.Add(new Vector3(inner[i].x, inner[i].y, front)); normals.Add(Vector3.back);
            vertices.Add(new Vector3(outer[i].x, outer[i].y, front - 0.004f)); normals.Add(Vector3.back);
        }
        for (int i = 0; i < n; i++)
        {
            int a = lip + i * 2;
            tris.Add(a); tris.Add(a + 2); tris.Add(a + 1);
            tris.Add(a + 1); tris.Add(a + 2); tris.Add(a + 3);
        }
        var uvs = new List<Vector2>(vertices.Count);
        var colours = new List<Color>(vertices.Count);
        for (int i = 0; i < vertices.Count; i++) { uvs.Add(uv); colours.Add(Color.white); }
        var mesh = new Mesh { name = "E30 Binnacle Hood" };
        mesh.SetVertices(vertices);
        mesh.SetNormals(normals);
        mesh.SetUVs(0, uvs);
        mesh.SetColors(colours);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateBounds();
        return mesh;
    }

    // ------------------------------------------------------------------ message label (headset)

    private void BuildLabel(Transform root, Vector3 centre, Vector3 right, Vector3 up, float widthM, float heightM, float capM, Color colour)
    {
        var holder = new GameObject("Instrument Message").transform;
        holder.SetParent(root, false);
        holder.localPosition = centre;
        Vector3 forward = Vector3.Cross(right, up).normalized;
        holder.localRotation = Quaternion.LookRotation(forward, up);
        // A canvas pixel is 0.25 mm: font size = cap height / 0.72 in pixels.
        const float mpp = 0.00025f;
        Vector2 size = new Vector2(widthM / mpp, heightM / mpp);
        labelRoot = TestDriveUi.WorldCanvas("Message Canvas", holder, size, mpp, false, 20);
        labelRoot.localRotation = Quaternion.identity;
        Image back = TestDriveUi.Rounded(labelRoot, "Backing", 12, new Color(0.01f, 0.012f, 0.016f, 0.92f));
        CarExplorerHudStyle.Stretch(back.rectTransform);
        labelText = TestDriveUi.Label(labelRoot, "Text", "", capM / 0.72f / mpp, colour, TextAlignmentOptions.Center, FontStyles.Bold);
        CarExplorerHudStyle.Stretch(labelText.rectTransform, 8f, 8f, 4f, 10f);
        labelText.textWrappingMode = TextWrappingModes.Normal;
        labelText.overflowMode = TextOverflowModes.Ellipsis;
        var bar = CarExplorerHudStyle.Rect("Hold Bar", labelRoot);
        bar.anchorMin = new Vector2(0.06f, 0f);
        bar.anchorMax = new Vector2(0.94f, 0f);
        bar.pivot = new Vector2(0.5f, 0f);
        bar.anchoredPosition = new Vector2(0f, 6f);
        bar.sizeDelta = new Vector2(0f, Mathf.Max(6f, size.y * 0.06f));
        Image track = TestDriveUi.Rounded(bar, "Track", 2, new Color(1f, 1f, 1f, 0.18f));
        CarExplorerHudStyle.Stretch(track.rectTransform);
        Image fill = TestDriveUi.Rounded(bar, "Fill", 2, colour);
        holdFill = fill.rectTransform;
        holdFill.anchorMin = Vector2.zero;
        holdFill.anchorMax = new Vector2(0f, 1f);
        holdFill.pivot = new Vector2(0f, 0.5f);
        holdFill.offsetMin = holdFill.offsetMax = Vector2.zero;
        holdBar = bar.gameObject;
        holdBar.SetActive(false);
        labelRoot.gameObject.SetActive(false);
    }

    /// <summary>Shows <paramref name="text"/> on the car's display for <paramref name="seconds"/> (headset).</summary>
    public void Message(string text, float seconds)
    {
        if (labelText == null) return;
        message = text ?? string.Empty;
        messageUntil = Time.time + seconds;
        persistent = false;
        if (!ReferenceEquals(labelText.text, message)) labelText.text = message;
    }

    /// <summary>A hold in progress (0 hides it), with what it does; shown on the car's display.</summary>
    public void SetHold(float progress, string label)
    {
        if (holdBar == null) return;
        bool on = progress > 0.01f;
        if (holdBar.activeSelf != on) holdBar.SetActive(on);
        if (!on) return;
        holdFill.anchorMax = new Vector2(Mathf.Clamp01(progress), 1f);
        if (!string.IsNullOrEmpty(label) && !ReferenceEquals(labelText.text, label))
        {
            labelText.text = label;
            messageUntil = Time.time + 0.2f;
        }
    }

    /// <summary>A message shown while <paramref name="on"/> is true (the repair hint at a stop), when no other is up.</summary>
    public void SetPersistent(string text, bool on)
    {
        if (labelText == null) return;
        if (on)
        {
            if (Time.time < messageUntil && !persistent) return;
            persistent = true;
            messageUntil = Time.time + 0.25f;
            if (!ReferenceEquals(labelText.text, text)) labelText.text = text;
        }
    }

    /// <summary>The visitor sits in the car (the screens wake) or leaves it.</summary>
    public void SetIgnition(bool on) => ignition = on;

    // ------------------------------------------------------------------ per frame

    private void OnEnable() => TestDriveCrashBus.Impact += OnImpact;
    private void OnDisable() => TestDriveCrashBus.Impact -= OnImpact;

    private void OnDestroy()
    {
        if (vehicle != null) vehicle.Repairing -= OnRepair;
    }

    private void OnImpact(TestDriveCrashEvent e)
    {
        if (e.Vehicle != vehicle || e.Scrape || vehicle == null) return;
        if (e.DeltaV > 7f) srs = true;
    }

    private void OnRepair(TestDriveVehicle v)
    {
        srs = false;
        coolant = CoolantNormal;
        drivetrainToastShown = false;
        EngineLamp = false;
        SystemFault = false;
    }

    private void LateUpdate()
    {
        if (vehicle == null || Kind == InstrumentKind.None) return;
        float dt = Time.deltaTime;
        if (world == null && Time.unscaledTime >= nextWorldLookup)
        {
            nextWorldLookup = Time.unscaledTime + 2f;
            world = FindAnyObjectByType<TestDriveDayNight>();
        }
        daylight = world != null ? world.Daylight : 1f;
        UpdateDamage(dt);
        Apply(false);
        if (Kind == InstrumentKind.AnalogDials) UpdateNeedles(dt);
        UpdateLabel();
    }

    private void UpdateDamage(float dt)
    {
        bool on = ignition || vehicle.EngineRunning;
        EngineLamp = vehicle.EngineHealth < 0.5f;
        SystemFault = vehicle.EngineHealth < 0.5f;
        float leak = CoolantLeak();
        if (leak > 0f) coolant = Mathf.MoveTowards(coolant, 1f, dt * Mathf.Lerp(1f / 60f, 1f / 30f, leak) * (Kind == InstrumentKind.AnalogDials ? 1.15f : 1f));
        if (EngineLamp && on && !drivetrainToastShown && Kind == InstrumentKind.ModelScreen)
        {
            drivetrainToastShown = true;
            if (vehicle.Dashboard != null) vehicle.Dashboard.Toast("Drivetrain malfunction. Drive moderately", 5f);
        }
    }

    /// <summary>The vehicle's coolant leak (0..1): P4's CoolantLeak01 when present, else a front-crush proxy.</summary>
    private float CoolantLeak()
    {
        if (!coolantChecked)
        {
            coolantChecked = true;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public;
            coolantMember = (MemberInfo)typeof(TestDriveVehicle).GetProperty("CoolantLeak01", flags) ?? typeof(TestDriveVehicle).GetField("CoolantLeak01", flags);
            if (coolantMember is PropertyInfo prop && prop.PropertyType == typeof(float) && prop.GetGetMethod() != null)
                coolantGetter = (Func<TestDriveVehicle, float>)Delegate.CreateDelegate(typeof(Func<TestDriveVehicle, float>), prop.GetGetMethod());
        }
        if (coolantGetter != null) return coolantGetter(vehicle);
        if (coolantMember is FieldInfo field)
        {
            // A field cannot be bound without boxing: poll it twice a second.
            if (Time.time >= nextLeakPoll)
            {
                nextLeakPoll = Time.time + 0.5f;
                object value = field.GetValue(vehicle);
                polledLeak = value is float f ? f : 0f;
            }
            return polledLeak;
        }
        return vehicle.EngineHealth < 0.75f ? 1f : 0f;
    }

    private static Func<TestDriveVehicle, float> coolantGetter;
    private float nextLeakPoll, polledLeak;

    private static float GearCode(TestDriveVehicle v)
    {
        switch (v.CurrentSelector)
        {
            case TestDriveVehicle.Selector.P: return 100f;
            case TestDriveVehicle.Selector.R: return 110f;
            case TestDriveVehicle.Selector.N: return 120f;
            default: return v.Profile != null && !v.Profile.IsElectric ? 130f + Mathf.Clamp(v.Gear + 1, 1, 9) : 130f;
        }
    }

    private void Apply(bool force)
    {
        if (ScreenMaterial == null) return;
        bool on = ignition || vehicle.EngineRunning;
        float rpm01 = vehicle.EngineRunning ? Mathf.Clamp01(vehicle.Rpm / TachMaxRpm) : 0f;
        switch (Kind)
        {
            case InstrumentKind.ModelScreen:
                state = new Vector4(vehicle.SpeedKmh, GearCode(vehicle), rpm01, on ? Mathf.Lerp(0.4f, 1f, daylight) : 0f);
                warn = new Vector4((EngineLamp ? 1f : 0f) + (srs ? 2f : 0f), vehicle.LimpMode ? 4000f / TachMaxRpm : 0.9f, coolant, 0f);
                break;
            case InstrumentKind.ConceptPod:
            {
                state = new Vector4(vehicle.SpeedKmh, GearCode(vehicle), rpm01, on ? Mathf.Lerp(0.6f, 1.6f, daylight) : 0f);
                float flags = vehicle.EngineRunning && !SystemFault ? 4f : 0f;
                if (SystemFault && on) flags += 8f;
                float power = vehicle.EngineRunning ? Mathf.Clamp01(vehicle.Throttle * vehicle.PowerFactor) : 0f;
                float regen = vehicle.EngineRunning && vehicle.SpeedKmh > 3f ? Mathf.Clamp01(vehicle.BrakePedal) : 0f;
                warn = new Vector4(flags, vehicle.LimpMode ? 0.5f : 0.75f, power, regen);
                break;
            }
            default:
            {
                state = new Vector4(vehicle.SpeedKmh, GearCode(vehicle), rpm01, on ? 1f : 0f);
                float stalled = on && !vehicle.EngineRunning ? 1f : 0f;
                warn = new Vector4(stalled, stalled, EngineLamp && on ? 1f : 0f, 0f);
                glow = Mathf.MoveTowards(glow, vehicle.LightsOn && on ? 0.6f : 0f, Time.deltaTime * 3f);
                if (force || !Mathf.Approximately(glow, shownGlow))
                {
                    shownGlow = glow;
                    plateMaterial.SetFloat(GlowId, glow);
                    needleMaterial.SetFloat(GlowId, glow * 1.6f);
                }
                break;
            }
        }
        if (force || state != shownState)
        {
            shownState = state;
            ScreenMaterial.SetVector(StateId, state);
        }
        if (force || warn != shownWarn)
        {
            shownWarn = warn;
            ScreenMaterial.SetVector(WarnId, warn);
        }
    }

    private void UpdateNeedles(float dt)
    {
        float speedTarget = DialAngle(vehicle.SpeedKmh, SpeedoMaxKmh);
        float tachTarget = DialAngle(vehicle.EngineRunning ? vehicle.Rpm : 0f, TachMaxRpm);
        bool on = ignition || vehicle.EngineRunning;
        float fuelTarget = SubA0 + SubSweep * (on ? FuelLevel : 0f);
        float coolantTarget = SubA0 + SubSweep * (on ? coolant : 0f);
        speedSpring.Step(speedTarget, dt);
        tachSpring.Step(tachTarget, dt);
        fuelSpring.Step(fuelTarget, dt);
        coolantSpring.Step(coolantTarget, dt);
        // Clockwise as seen from the eye (looking along the holder's +z) is a negative turn about z.
        speedNeedle.localRotation = Quaternion.Euler(0f, 0f, -speedSpring.angle);
        tachNeedle.localRotation = Quaternion.Euler(0f, 0f, -tachSpring.angle);
        fuelNeedle.localRotation = Quaternion.Euler(0f, 0f, -fuelSpring.angle);
        coolantNeedle.localRotation = Quaternion.Euler(0f, 0f, -coolantSpring.angle);
    }

    private void UpdateLabel()
    {
        if (labelRoot == null) return;
        bool show = Time.time < messageUntil || (holdBar != null && holdBar.activeSelf);
        if (labelRoot.gameObject.activeSelf != show) labelRoot.gameObject.SetActive(show);
        if (!show) persistent = false;
    }
}

/// <summary>The E30 dial plate's layout in face pixels (1024 x 384, y down), shared with the texture bake.</summary>
public static class TestDriveInstrumentsLayout
{
    public const float SpeedX = 290f, TachX = 734f, DialY = 196f, DialR = 150f;
    /// <summary>Sub-gauges: fuel under the speedometer (radius SubR); oil temperature (printed) and coolant in the
    /// tachometer's lower part (radius SmallR).</summary>
    public const float SubY = 318f, SubR = 36f, SmallR = 28f;
    public const float FuelX = SpeedX, OilX = TachX - 46f, CoolantX = TachX + 46f;
}
