using System;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Leaks and steam after a front crash (P7 I9). The crash steam (TestDriveCrashFx) rises from the radiator: the
/// Concept's radiator pack or a kit's radiator stack, moved there whenever it moves. Once the vehicle reports a coolant
/// leak, puddles form under the radiator (green or pink coolant) and, on petrol cars, under the engine (brown oil): each
/// grows from 0.05 to 0.6 m over 40-60 s while the car stands over it, and a moving car leaves a drip every 0.5 m.
/// All puddles are particles of one ParticleSystem in horizontal-billboard mode (one draw) with a lit, transparent,
/// glossy material (Resources/TestDrive/Fx/CrashPuddle), so they take the street's light and never glow at night.
/// At most 24 puddles on Quest and 64 on desktop. Repair clears them.
/// </summary>
[DisallowMultipleComponent]
public sealed class TestDriveCrashLeaks : MonoBehaviour
{
    private const string Log = "[Test Drive] ";
    private const float DripSpacing = 0.5f, MinRadius = 0.05f, MaxRadius = 0.6f;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        puddleMaterial = null;
        puddleTexture = null;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Register() => TestDriveCarBuilder.AddBuildStep("P7 crash leaks", 360, BuildStep);

    private static Material puddleMaterial;
    private static Texture2D puddleTexture;
    private static readonly int BaseMapId = Shader.PropertyToID("_BaseMap"), MainTexId = Shader.PropertyToID("_MainTex");

    private static void BuildStep(TestDriveCarBuildInfo info)
    {
        if (info.Root == null || info.Vehicle == null) return;
        var leaks = info.Root.gameObject.AddComponent<TestDriveCrashLeaks>();
        leaks.Setup(info);
    }

    // ------------------------------------------------------------------ state

    private struct Puddle
    {
        public Vector3 Position;      // world, on the road
        public float Born, Grow, Max; // time born, seconds to full size, full radius
        public float Radius;
        public Color Colour;
        public float Rotation;
        public bool Main, Oil, Growing;
    }

    private TestDriveVehicle vehicle;
    private Transform root;
    private TestDriveCarBay bay;
    private TestDriveCrashKit kit;
    private TestDriveCrashFx fx;
    private TestDriveLattice lattice;
    private ParticleSystem system;
    private ParticleSystem.Particle[] buffer;
    private Puddle[] puddles;
    private int count, cap;
    private bool petrol, quest;
    private Color coolant;
    private Vector3 steamRest, lastSteam;
    private bool haveSteam;
    private Vector3 lastDrip;
    private bool leaking;
    private float leakSince, nextUpdate, oilAt;
    private int mainCoolant = -1, mainOil = -1;
    private Action<TestDriveVehicle> repairHandler;
    private Action<TestDriveLattice> steppedHandler;
    private readonly RaycastHit[] hits = new RaycastHit[8];
    private string carName = string.Empty;
    private float halfLength, frontZ, wheelRadius;
    private int loggedCount = -1;

    public int PuddleCount => count;
    public float LargestRadius
    {
        get
        {
            float r = 0f;
            for (int i = 0; i < count; i++) r = Mathf.Max(r, puddles[i].Radius);
            return r;
        }
    }
    public Vector3 SteamOrigin => lastSteam;

    private void Setup(TestDriveCarBuildInfo info)
    {
        vehicle = info.Vehicle;
        root = info.Root;
        quest = TestDriveCarBay.QuestNow;
        cap = quest ? 24 : 64;
        puddles = new Puddle[cap];
        buffer = new ParticleSystem.Particle[cap];
        petrol = vehicle.Profile == null || !vehicle.Profile.IsElectric;
        string key = vehicle.Profile != null ? vehicle.Profile.Key : string.Empty;
        carName = vehicle.Profile != null ? vehicle.Profile.DisplayName : root.name;
        // BMW coolant is blue-green, the others' pink (G48 / HOAT)
        coolant = key == "E30" || key == "M4" ? new Color(0.20f, 0.62f, 0.32f, 0.72f) : new Color(0.86f, 0.32f, 0.52f, 0.72f);
        halfLength = vehicle.HalfLength;
        frontZ = info.FrontZ;
        wheelRadius = info.WheelRadius;
        steamRest = new Vector3(0f, 1.7f * info.WheelRadius, halfLength - 0.4f);
        BuildSystem();
    }

    private void BuildSystem()
    {
        Material mat = PuddleMaterial();
        var go = new GameObject("Crash Puddles");
        go.transform.SetParent(root, false);
        system = go.AddComponent<ParticleSystem>();
        system.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        ParticleSystem.MainModule main = system.main;
        main.loop = false;
        main.playOnAwake = false;
        main.duration = 1f;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.startLifetime = 100000f;
        main.startSpeed = 0f;
        main.gravityModifier = 0f;
        main.maxParticles = cap;
        main.scalingMode = ParticleSystemScalingMode.Shape;
        ParticleSystem.EmissionModule emission = system.emission;
        emission.enabled = false;
        ParticleSystem.ShapeModule shape = system.shape;
        shape.enabled = false;
        var r = go.GetComponent<ParticleSystemRenderer>();
        r.renderMode = ParticleSystemRenderMode.HorizontalBillboard;
        r.sharedMaterial = mat;
        r.shadowCastingMode = ShadowCastingMode.Off;
        r.receiveShadows = false;
        r.sortMode = ParticleSystemSortMode.None;
        r.minParticleSize = 0f;
        r.maxParticleSize = 50f;
        r.alignment = ParticleSystemRenderSpace.World;
        r.lightProbeUsage = LightProbeUsage.BlendProbes;
        r.reflectionProbeUsage = ReflectionProbeUsage.BlendProbes;
        r.sortingFudge = -10f;
    }

    /// <summary>The shared puddle material: CrashPuddle.mat with a soft round mask made once at run time.</summary>
    private static Material PuddleMaterial()
    {
        if (puddleMaterial != null) return puddleMaterial;
        Material asset = Resources.Load<Material>("TestDrive/Fx/CrashPuddle");
        if (asset == null)
        {
            Debug.LogWarning(Log + "Resources/TestDrive/Fx/CrashPuddle.mat is missing; puddles use a plain lit particle material.");
            Shader s = Shader.Find("Universal Render Pipeline/Particles/Lit");
            asset = new Material(s != null ? s : Shader.Find("Sprites/Default"));
        }
        puddleMaterial = new Material(asset) { name = "Crash Puddle (run time)" };
        if (puddleTexture == null) puddleTexture = MakeMask(64);
        if (puddleMaterial.HasProperty(BaseMapId)) puddleMaterial.SetTexture(BaseMapId, puddleTexture);
        if (puddleMaterial.HasProperty(MainTexId)) puddleMaterial.SetTexture(MainTexId, puddleTexture);
        return puddleMaterial;
    }

    /// <summary>A white puddle mask: a wobbly round edge, soft over the last fifth of the radius.</summary>
    private static Texture2D MakeMask(int size)
    {
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, true) { name = "Crash Puddle Mask", wrapMode = TextureWrapMode.Clamp };
        var px = new Color32[size * size];
        float c = (size - 1) * 0.5f;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float dx = (x - c) / c, dy = (y - c) / c;
                float a = Mathf.Atan2(dy, dx);
                float edge = 0.86f + 0.06f * Mathf.Sin(3f * a + 0.7f) + 0.04f * Mathf.Sin(7f * a + 2.1f) + 0.02f * Mathf.Sin(13f * a);
                float d = Mathf.Sqrt(dx * dx + dy * dy) / edge;
                float alpha = Mathf.Clamp01((1f - d) / 0.2f);
                alpha = alpha * alpha * (3f - 2f * alpha);
                px[y * size + x] = new Color32(255, 255, 255, (byte)(alpha * 255f));
            }
        tex.SetPixels32(px);
        tex.Apply(true, true);
        return tex;
    }

    // ------------------------------------------------------------------ runtime

    private void Start()
    {
        bay = TestDriveCarBay.Of(root);
        kit = TestDriveCrashKit.Of(root);
        fx = GetComponent<TestDriveCrashFx>();
        lattice = TestDriveLattice.Of(root);
        if (vehicle != null)
        {
            repairHandler = OnRepairing;
            vehicle.Repairing += repairHandler;
        }
        if (lattice != null)
        {
            steppedHandler = OnStepped;
            lattice.Stepped += steppedHandler;
        }
        UpdateSteam(true);
    }

    private void OnDestroy()
    {
        if (vehicle != null && repairHandler != null) vehicle.Repairing -= repairHandler;
        if (lattice != null && steppedHandler != null) lattice.Stepped -= steppedHandler;
    }

    private void OnStepped(TestDriveLattice l) => UpdateSteam(false);

    /// <summary>Where the radiator is now, car space.</summary>
    private Vector3 RadiatorNow()
    {
        if (bay != null && bay.HasRadiator) return bay.RadiatorPosition;
        if (kit != null) return kit.RadiatorPosition;
        return steamRest;
    }

    private Vector3 EngineNow()
    {
        if (bay != null && bay.HasEngine) return bay.EnginePosition;
        if (kit != null && kit.HasEngine) return kit.EnginePosition;
        return new Vector3(0f, 0.3f, frontZ - 0.1f);
    }

    private void UpdateSteam(bool force)
    {
        if (fx == null) fx = GetComponent<TestDriveCrashFx>();
        if (fx == null) return;
        Vector3 p = RadiatorNow();
        // the steam leaves the top of the radiator
        p.y += 0.15f;
        if (!force && haveSteam && (p - lastSteam).sqrMagnitude < 1e-4f) return;
        haveSteam = true;
        lastSteam = p;
        fx.SetSteamOrigin(p);
    }

    private void Update()
    {
        if (vehicle == null || Time.time < nextUpdate) return;
        nextUpdate = Time.time + 0.1f;
        float leak = vehicle.CoolantLeak01;
        if (leak > 0f && !leaking)
        {
            leaking = true;
            leakSince = Time.time;
            oilAt = petrol ? Time.time + 4f : float.PositiveInfinity;
            lastDrip = Ground(RadiatorNow(), out _);
            UpdateSteam(true);
            Debug.Log(Log + carName + ": coolant leak " + leak.ToString("0.00") + ": puddles start (cap " + cap + (petrol ? ", oil too" : ", no oil: electric") + ")");
        }
        if (!leaking) return;
        UpdateSteam(false);
        float speed = vehicle.Body != null ? vehicle.Body.linearVelocity.magnitude : 0f;
        Vector3 rad = Ground(RadiatorNow(), out bool radOk);
        if (radOk)
        {
            if (speed > 0.4f)
            {
                // a moving car stops feeding its puddles and drips every 0.5 m
                StopGrowing();
                if ((rad - lastDrip).sqrMagnitude > DripSpacing * DripSpacing)
                {
                    lastDrip = rad;
                    Add(rad, false, false, 0.04f + 0.04f * leak, 6f + 4f * UnityEngine.Random.value);
                }
            }
            else
            {
                if (mainCoolant < 0 || (puddles[mainCoolant].Position - rad).sqrMagnitude > 0.25f)
                    mainCoolant = Add(rad, true, false, MaxRadius * Mathf.Lerp(0.55f, 1f, leak), 40f + 20f * UnityEngine.Random.value);
                if (Time.time >= oilAt)
                {
                    Vector3 eng = Ground(EngineNow(), out bool engOk);
                    if (engOk && (mainOil < 0 || (puddles[mainOil].Position - eng).sqrMagnitude > 0.25f))
                        mainOil = Add(eng, true, true, MaxRadius * 0.7f, 50f + 10f * UnityEngine.Random.value);
                }
                if (mainCoolant >= 0) puddles[mainCoolant].Growing = true;
                if (mainOil >= 0) puddles[mainOil].Growing = true;
            }
        }
        Grow();
        Upload();
        if (count != loggedCount && count > 0 && (count == 1 || count % 8 == 0))
        {
            loggedCount = count;
            Debug.Log(Log + carName + ": puddles " + count + ", largest radius " + LargestRadius.ToString("0.00") + " m");
        }
    }

    private void StopGrowing()
    {
        for (int i = 0; i < count; i++) puddles[i].Growing = false;
        mainCoolant = mainOil = -1;
    }

    /// <summary>The road under a car-space point (world), from a ray down that skips the car itself.</summary>
    private Vector3 Ground(Vector3 carPoint, out bool ok)
    {
        Vector3 top = root.TransformPoint(new Vector3(carPoint.x, 1.0f, carPoint.z));
        Vector3 flat = root.TransformPoint(new Vector3(carPoint.x, 0f, carPoint.z));
        int n = Physics.RaycastNonAlloc(top, Vector3.down, hits, 3f, ~0, QueryTriggerInteraction.Ignore);
        float best = float.PositiveInfinity;
        Vector3 point = flat;
        for (int i = 0; i < n; i++)
        {
            Collider c = hits[i].collider;
            if (c == null || c.transform.IsChildOf(root) || c.attachedRigidbody != null) continue;
            if (hits[i].distance < best) { best = hits[i].distance; point = hits[i].point; }
        }
        ok = true;
        point.y += 0.004f;
        return point;
    }

    private int Add(Vector3 world, bool main, bool oil, float max, float grow)
    {
        int slot;
        if (count < cap) slot = count++;
        else
        {
            // full: the oldest drip makes room, never a growing puddle
            slot = -1;
            float oldest = float.PositiveInfinity;
            for (int i = 0; i < count; i++)
                if (!puddles[i].Main && puddles[i].Born < oldest) { oldest = puddles[i].Born; slot = i; }
            if (slot < 0) return -1;
        }
        puddles[slot] = new Puddle
        {
            Position = world, Born = Time.time, Grow = grow, Max = max, Radius = MinRadius, Main = main, Oil = oil, Growing = true,
            Colour = oil ? new Color(0.10f, 0.06f, 0.03f, 0.86f) : coolant, Rotation = UnityEngine.Random.value * 360f
        };
        return slot;
    }

    private void Grow()
    {
        float dt = 0.1f;
        for (int i = 0; i < count; i++)
        {
            ref Puddle p = ref puddles[i];
            if (!p.Growing || p.Radius >= p.Max) continue;
            // linear in area: fast at first, slower as it spreads
            float rate = (p.Max * p.Max - MinRadius * MinRadius) / Mathf.Max(1f, p.Grow);
            p.Radius = Mathf.Min(p.Max, Mathf.Sqrt(p.Radius * p.Radius + rate * dt));
        }
    }

    private void Upload()
    {
        if (system == null) return;
        for (int i = 0; i < count; i++)
        {
            Puddle p = puddles[i];
            ParticleSystem.Particle q = default;
            q.position = p.Position;
            q.startSize = p.Radius * 2f;
            q.startColor = p.Colour;
            q.rotation = p.Rotation;
            q.startLifetime = 100000f;
            q.remainingLifetime = 100000f;
            q.velocity = Vector3.zero;
            buffer[i] = q;
        }
        if (!system.isPlaying) system.Play(false);
        system.SetParticles(buffer, count);
    }

    private void OnRepairing(TestDriveVehicle v)
    {
        bool had = count > 0 || leaking;
        count = 0;
        mainCoolant = mainOil = -1;
        leaking = false;
        loggedCount = -1;
        if (system != null) system.Clear(false);
        haveSteam = false;
        UpdateSteam(true);
        if (had) Debug.Log(Log + carName + ": leaks repaired: puddles cleared");
    }

    public string Describe() => Log + carName + ": leaks: " + count + " puddles, largest radius " + LargestRadius.ToString("0.00") + " m, steam origin (" +
                                lastSteam.x.ToString("0.00") + ", " + lastSteam.y.ToString("0.00") + ", " + lastSteam.z.ToString("0.00") + ")";
}
