using System;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

/// <summary>
/// The crash pulse: PhysX keeps the contacts, but while a car crushes, contact modification caps the contact impulse at
/// F(s) * dt from per-region force-deflection curves (<see cref="TestDriveLatticeTemplate.CurveForce"/>), so the car
/// decelerates over the crush (about 90 ms at 16-20 g at 50 km/h) instead of stopping in one or two steps.
/// The separation PhysX sees is corrected by the crush that the collider does not yet show, so a crushed nose comes back
/// to the wall, and a gentle elastic rebound replaces the explosive push-out of a deep penetration.
/// The callbacks run on PhysX threads: no Unity API, no allocation, no locks; they read plain arrays that the main
/// thread writes in FixedUpdate (before the simulation) and when the lattice publishes.
/// </summary>
[DisallowMultipleComponent]
public sealed class TestDriveCrashPulse : MonoBehaviour
{
    private const int MaxCars = 8, MaxColliders = 48, MaxObstacles = 48, Classes = 5; // front, side left, rear, roof, side right
    private const int CFront = 0, CSideLeft = 1, CRear = 2, CRoof = 3, CSideRight = 4;
    private const float ClosingMin = 2.5f, MinObstacleMass = 150f, FloorClearance = 0.18f, SurfaceTolerance = 0.05f;

    private struct CarSlot
    {
        public bool Used;
        public int RootId;
        public float3 Pos, Right, Up, Fwd;
        public float3 Vel;
        public float Mass, Factor, EngineGap;
        public float FrontZ, RearZ, RoofY, RailX;
        public float CrushFront, CrushRear, CrushLeft, CrushRight, CrushRoof;
        public float RetreatFront, RetreatRear, RetreatLeft, RetreatRight, RetreatRoof;
        // the lattice's own crush and retreat per class (the values above are these, bounded by the travel)
        public float LatFront, LatRear, LatLeft, LatRight, LatRoof;
        public float LatRetFront, LatRetRear, LatRetLeft, LatRetRight, LatRetRoof;
        /// <summary>How far the car has moved into a static obstacle per class while in crushing contact, m.</summary>
        public float TravelFront, TravelRear, TravelLeft, TravelRight, TravelRoof;
        /// <summary>Set by the callbacks: a crushing contact in that class this step (1), against another car (2).</summary>
        public int HitFront, HitRear, HitLeft, HitRight, HitRoof;
        public int CarFront, CarRear, CarLeft, CarRight, CarRoof;
        public int CapFront, CapRear, CapSide, CapRoof;
        /// <summary>Contacts capped since the main thread last cleared it (written by the PhysX callbacks).</summary>
        public int Capped;
        public float Dt;
        /// <summary>Instance ID of the car's Rigidbody (0: none).</summary>
        public int BodyId;
    }

    private struct CrushCollider
    {
        public int Id, Car, Box;
        public int Region;          // TestDriveRegion, or -1: classify each contact
        public float OffFront, OffRear, OffLeft, OffRight, OffRoof;
        /// <summary>How far the car's rest shape (the lattice) reaches beyond this box per class, m.</summary>
        public float LeadFront, LeadRear, LeadLeft, LeadRight, LeadRoof;
        /// <summary>Contact classes for which this box is the car's outer surface (bits 1 front, 2 rear, 4 left, 8 right, 16 roof):
        /// there the contact is moved out to the real shape, so the bumper and not the box meets the obstacle.</summary>
        public int Outer;
    }

    private struct ObstacleInfo
    {
        public int Id;
        public byte Kind;            // 0 primitive, 1 convex mesh, 2 mesh, 3 car box
        public bool Static;
        public float Mass, Width, Thickness, Limit;
        public int Car;              // car slot of a car box, else -1
        public int Seen;             // fixed step count when last seen
    }

    private static readonly CarSlot[] cars = new CarSlot[MaxCars];
    private static readonly CrushCollider[] colliders = new CrushCollider[MaxColliders];
    private static int colliderCount;
    private static readonly ObstacleInfo[] obstacles = new ObstacleInfo[MaxObstacles];
    private static int obstacleCount;
    private static int fixedSteps;
    private static bool installed;
    private static Action<PhysicsScene, NativeArray<ModifiableContactPair>> discrete, ccd;
    /// <summary>Contact pairs modified so far, and contacts capped or only offset (diagnostics).</summary>
    public static int ModifiedPairs, CappedContacts, RigidContacts;
    private static bool trace;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        if (discrete != null) Physics.ContactModifyEvent -= discrete;
        if (ccd != null) Physics.ContactModifyEventCCD -= ccd;
        installed = false;
        Array.Clear(cars, 0, cars.Length);
        Array.Clear(colliders, 0, colliders.Length);
        Array.Clear(obstacles, 0, obstacles.Length);
        colliderCount = obstacleCount = fixedSteps = 0;
        ModifiedPairs = CappedContacts = RigidContacts = FallbackSteps = Unsticks = 0;
    }

    private static void Install()
    {
        if (installed) return;
        installed = true;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        trace = Environment.GetEnvironmentVariable("AAC_PULSE_TRACE") == "1";
#endif
        discrete = OnModify;
        ccd = OnModifyCCD;
        Physics.ContactModifyEvent += discrete;
        Physics.ContactModifyEventCCD += ccd;
        // dv now builds over about 90 ms: widen the crash intake's window (the field arrives with the crash intake package)
        System.Reflection.FieldInfo f = typeof(TestDriveCrash).GetField("WindowSeconds",
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
        if (f != null && f.FieldType == typeof(float)) f.SetValue(null, 0.15f);
    }

    // ------------------------------------------------------------------ per car

    private TestDriveVehicle vehicle;
    private TestDriveLattice lattice;
    private Rigidbody body;
    private int slot = -1;
    private TestDriveLatticeTemplate template;
    private readonly Collider[] overlap = new Collider[16];
    private BoxCollider[] crushBoxes = new BoxCollider[0];
    private int[] crushRegions = new int[0];
    private Vector3[] restCentre = new Vector3[0], restSize = new Vector3[0];
    /// <summary>Contact offset each crush box needs (re-applied: the value set at build did not survive to the drive).</summary>
    private float[] wantedOffset = new float[0];
    private bool isTraffic;

    // measurement (editor and development builds log one line per pulse)
    private bool measuring;
    private int measureSteps, stopStep;
    private float3 axis, prevVel;
    private float v0, peakDecel, rebound, lastAxisSpeed, upMax;
    private float otherMass;
    private Rigidbody otherBody;
    private bool reboundDone;
    /// <summary>The elastic spring-back as a fraction of the impact speed, clamped to 0.5-3 m/s.</summary>
    private const float ReboundFraction = 0.1f, ReboundMin = 0.5f, ReboundMax = 3f;

    /// <summary>Build step (called by the lattice step, order 390): the test car's crush colliders and its slot.</summary>
    public static void Attach(TestDriveCarBuildInfo info, TestDriveLattice lattice)
    {
        if (info.Root == null || info.Vehicle == null) return;
        Install();
        TestDriveCrashPulse pulse = info.Root.GetComponent<TestDriveCrashPulse>();
        if (pulse == null) pulse = info.Root.gameObject.AddComponent<TestDriveCrashPulse>();
        pulse.vehicle = info.Vehicle;
        pulse.lattice = lattice;
        pulse.body = info.Vehicle.Body;
        pulse.template = lattice != null && lattice.Template != null ? lattice.Template : TestDriveLatticeTemplate.For(info.Vehicle.Profile?.Key);
        pulse.CollectCrushBoxes(info);
    }

    /// <summary>A traffic or parked car's solid box as a crush collider (its own slot, front curve, its lattice-lite).</summary>
    public static void AttachTraffic(Transform car)
    {
        if (car == null) return;
        Install();
        TestDriveCrashPulse pulse = car.GetComponent<TestDriveCrashPulse>();
        if (pulse != null) return;
        Transform solid = car.Find("Test Drive Solid Body");
        BoxCollider box = solid != null ? solid.GetComponent<BoxCollider>() : null;
        if (box == null) return;
        pulse = car.gameObject.AddComponent<TestDriveCrashPulse>();
        pulse.isTraffic = true;
        pulse.body = car.GetComponent<Rigidbody>();
        if (pulse.body == null) pulse.body = car.GetComponentInParent<Rigidbody>();
        pulse.lattice = TestDriveLattice.EnsureTraffic(car);
        pulse.template = TestDriveLatticeTemplate.For("Generic");
        box.hasModifiableContacts = true;
        pulse.crushBoxes = new[] { box };
        pulse.crushRegions = new[] { -1 };
        pulse.RecordRest();
        pulse.Register();
    }

    private void CollectCrushBoxes(TestDriveCarBuildInfo info)
    {
        // The vehicle's crush colliders when it has them (read through reflection so this compiles before they land),
        // else the body and cabin boxes.
        var list = new System.Collections.Generic.List<BoxCollider>();
        var regions = new System.Collections.Generic.List<int>();
        System.Reflection.PropertyInfo prop = typeof(TestDriveVehicle).GetProperty("CrushBoxes");
        System.Reflection.MethodInfo regionOf = typeof(TestDriveVehicle).GetMethod("RegionOf", new[] { typeof(Collider) });
        if (prop != null && regionOf != null && prop.GetValue(vehicle) is System.Collections.Generic.IReadOnlyList<BoxCollider> boxes && boxes.Count > 0)
        {
            foreach (BoxCollider b in boxes)
            {
                if (b == null) continue;
                list.Add(b);
                regions.Add(Convert.ToInt32(regionOf.Invoke(vehicle, new object[] { b })));
            }
        }
        else
        {
            if (info.BodyBox != null) { list.Add(info.BodyBox); regions.Add(-1); }
            if (info.CabinBox != null) { list.Add(info.CabinBox); regions.Add((int)TestDriveRegion.Cabin); }
        }
        foreach (BoxCollider b in list) b.hasModifiableContacts = true;
        crushBoxes = list.ToArray();
        crushRegions = regions.ToArray();
        RecordRest();
        Register();
    }

    private void RecordRest()
    {
        wantedOffset = new float[crushBoxes.Length];
        restCentre = new Vector3[crushBoxes.Length];
        restSize = new Vector3[crushBoxes.Length];
        for (int i = 0; i < crushBoxes.Length; i++)
        {
            restCentre[i] = crushBoxes[i].center;
            restSize[i] = crushBoxes[i].size;
        }
    }

    private void Register()
    {
        Unregister();
        for (int s = 0; s < MaxCars; s++)
        {
            if (cars[s].Used) continue;
            slot = s;
            break;
        }
        if (slot < 0) return;
        Transform t = transform;
        cars[slot] = new CarSlot
        {
            Used = true,
            RootId = t.GetInstanceID(),
            BodyId = body != null ? body.GetInstanceID() : 0,
            Mass = body != null ? body.mass : 1500f,
            Factor = template != null ? template.PulseFactor : 1f,
            EngineGap = template != null && template.EngineBacksNose && lattice != null && lattice.EngineGap >= 0f ? lattice.EngineGap : -1f,
            FrontZ = vehicle != null ? vehicle.HalfLength * 0.35f : 0.5f,
            RearZ = vehicle != null ? -vehicle.HalfLength * 0.35f : -0.5f,
            RoofY = vehicle != null ? vehicle.Height - 0.15f : 1.2f,
            RailX = 0.5f,
            Dt = Time.fixedDeltaTime
        };
        for (int i = 0; i < crushBoxes.Length && colliderCount < MaxColliders; i++)
        {
            colliders[colliderCount++] = new CrushCollider { Id = crushBoxes[i].GetInstanceID(), Car = slot, Box = i, Region = crushRegions[i] };
        }
        UpdatePose();
        MeasureLeads();
        if (lattice != null) Snapshot(lattice);
    }

    private void Unregister()
    {
        if (slot < 0) return;
        int w = 0;
        for (int i = 0; i < colliderCount; i++)
            if (colliders[i].Car != slot) colliders[w++] = colliders[i];
        colliderCount = w;
        cars[slot] = default;
        slot = -1;
    }

    private void OnDestroy()
    {
        EndUnstick();
        Unregister();
    }

    private void OnDisable() => EndUnstick();

    // ------------------------------------------------------------------ un-stick

    /// <summary>
    /// Safety net, main thread, about ten times a second while the car is slow and its lattice asleep: a crush box that
    /// overlaps a static or kinematic collider (a prop, a pole, a facade; not the car, its debris or the ground under it)
    /// deeper than the crush the box does not show plus 5 cm means the car is stuck in it (a deep hit, a repair or a
    /// recovery next to it, a wreck pushed in by traffic). Then the car stops colliding with that obstacle and slides out
    /// of it horizontally at 2.5 m/s (away from a small prop's centre, else along the overlap's horizontal way out), never
    /// up onto it; the collisions come back as soon as no box overlaps it, or after 4 m.
    /// </summary>
    private const float UnstickMaxSpeed = 4f, UnstickSlack = 0.05f, UnstickPush = 2.5f, UnstickScan = 0.1f, UnstickGiveUp = 4f, SmallProp = 4f;
    private const int UnstickMax = 4;
    private readonly Collider[] unstickObstacles = new Collider[UnstickMax];
    private int unstickCount;
    private Vector3 unstickDir;
    private float unstickNextScan, unstickTravel, unstickDepth, unstickStarted;
    /// <summary>Times a car was slid out of something it was stuck in (diagnostics; reset per play session).</summary>
    public static int Unsticks;

    private bool Unstuckable(Collider o)
    {
        if (o == null || !o.enabled || o.isTrigger || o is WheelCollider || o is CharacterController) return false;
        if (o.gameObject.layer == TestDriveCarParts.DebrisLayer || o.transform.IsChildOf(transform)) return false;
        Rigidbody rb = o.attachedRigidbody;
        if (rb != null && (rb == body || !rb.isKinematic)) return false;
        // the road, sidewalks and kerbs: their top below the car's floor
        return o.bounds.max.y >= transform.position.y + FloorClearance;
    }

    /// <summary>The overlap this crush box may have: the crush it does not show yet, plus its region's own crush (a nose
    /// folded round a pole still overlaps it with the box: the wreck rests wrapped round it, it is not stuck), plus the slack.</summary>
    private float Allowance(int box)
    {
        float a = 0f;
        for (int i = 0; i < colliderCount; i++)
        {
            CrushCollider cc = colliders[i];
            if (cc.Car != slot || cc.Box != box) continue;
            a = Mathf.Max(a, Mathf.Max(Mathf.Max(cc.OffFront, cc.OffRear), Mathf.Max(Mathf.Max(cc.OffLeft, cc.OffRight), cc.OffRoof)));
        }
        float crush = 0f;
        if (lattice != null)
        {
            int region = box >= 0 && box < crushRegions.Length ? crushRegions[box] : -1;
            if (region >= 0 && region <= (int)TestDriveRegion.Roof) crush = lattice.Crush((TestDriveRegion)region);
            else
                for (int r = 0; r <= (int)TestDriveRegion.Roof; r++) crush = Mathf.Max(crush, lattice.Crush((TestDriveRegion)r));
        }
        return a + crush + UnstickSlack;
    }

    private void Unstick()
    {
        if (body == null || slot < 0) return;
        if (body.isKinematic)
        {
            EndUnstick();
            return;
        }
        float now = Time.fixedTime;
        if (unstickCount == 0)
        {
            if (now < unstickNextScan || (lattice != null && lattice.Active) || body.linearVelocity.sqrMagnitude > UnstickMaxSpeed * UnstickMaxSpeed) return;
            unstickNextScan = now + UnstickScan;
            FindStuck();
            if (unstickCount == 0) return;
        }
        // still inside? (the boxes against each flagged obstacle)
        bool inside = false;
        for (int i = 0; i < unstickCount && !inside; i++)
        {
            Collider o = unstickObstacles[i];
            if (o == null || !o.enabled) continue;
            for (int b = 0; b < crushBoxes.Length && !inside; b++)
            {
                BoxCollider box = crushBoxes[b];
                if (box == null || !box.enabled) continue;
                Transform bt = box.transform;
                if (Physics.ComputePenetration(box, bt.position, bt.rotation, o, o.transform.position, o.transform.rotation, out Vector3 _, out float d) && d > 0.005f)
                    inside = true;
            }
        }
        if (!inside || unstickTravel >= UnstickGiveUp)
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            Debug.Log("[Test Drive] Un-stick " + (vehicle != null && vehicle.Profile != null ? vehicle.Profile.Key : name) + ": " +
                      (unstickObstacles[0] != null ? unstickObstacles[0].name : "?") + " (" + unstickCount + " obstacles) overlapped " + F(unstickDepth) +
                      " m; slid out " + F(unstickTravel) + " m along " + unstickDir.ToString("F2") + " in " + F(now - unstickStarted) + " s" +
                      (inside ? ", gave up" : ""));
#endif
            EndUnstick();
            unstickNextScan = now + (inside ? 2f : UnstickScan);
            return;
        }
        float step = UnstickPush * Time.fixedDeltaTime;
        body.position += unstickDir * step;
        unstickTravel += step;
        // no speed into what it is leaving
        Vector3 v = body.linearVelocity;
        float into = -Vector3.Dot(v, unstickDir);
        if (into > 0f) body.linearVelocity = v + unstickDir * into;
    }

    /// <summary>Scans the crush boxes for an overlap beyond their allowance; flags those obstacles (their collisions with
    /// the boxes off) and picks the way out.</summary>
    private void FindStuck()
    {
        float deepest = 0f;
        Collider worst = null;
        Vector3 worstDir = Vector3.zero;
        int mask = ~(1 << TestDriveCarParts.DebrisLayer);
        for (int b = 0; b < crushBoxes.Length; b++)
        {
            BoxCollider box = crushBoxes[b];
            if (box == null || !box.enabled) continue;
            Transform bt = box.transform;
            Vector3 half = Vector3.Scale(box.size, bt.lossyScale) * 0.5f;
            half = new Vector3(Mathf.Abs(half.x), Mathf.Abs(half.y), Mathf.Abs(half.z));
            int n = Physics.OverlapBoxNonAlloc(bt.TransformPoint(box.center), half, overlap, bt.rotation, mask, QueryTriggerInteraction.Ignore);
            float allowed = -1f;
            for (int i = 0; i < n; i++)
            {
                Collider o = overlap[i];
                if (!Unstuckable(o)) continue;
                if (!Physics.ComputePenetration(box, bt.position, bt.rotation, o, o.transform.position, o.transform.rotation, out Vector3 dir, out float d)) continue;
                if (allowed < 0f) allowed = Allowance(b);
                if (d <= allowed) continue;
                if (unstickCount < UnstickMax && Array.IndexOf(unstickObstacles, o, 0, unstickCount) < 0) unstickObstacles[unstickCount++] = o;
                if (d > deepest) { deepest = d; worst = o; worstDir = dir; }
            }
        }
        if (unstickCount == 0) return;
        for (int i = 0; i < unstickCount; i++)
            for (int b = 0; b < crushBoxes.Length; b++)
                if (crushBoxes[b] != null) Physics.IgnoreCollision(crushBoxes[b], unstickObstacles[i], true);
        // the way out: away from a small prop's centre, else the overlap's own horizontal way out, else backwards
        Vector3 away;
        Bounds ob = worst.bounds;
        if (Mathf.Max(ob.size.x, ob.size.z) < SmallProp) away = body.worldCenterOfMass - ob.center;
        else away = worstDir;
        away.y = 0f;
        if (away.sqrMagnitude < 0.01f) { away = worstDir; away.y = 0f; }
        if (away.sqrMagnitude < 0.01f) away = -transform.forward;
        unstickDir = away.normalized;
        unstickTravel = 0f;
        unstickDepth = deepest;
        unstickStarted = Time.fixedTime;
        Unsticks++;
    }

    private void EndUnstick()
    {
        for (int i = 0; i < unstickCount; i++)
        {
            Collider o = unstickObstacles[i];
            if (o != null)
                for (int b = 0; b < crushBoxes.Length; b++)
                    if (crushBoxes[b] != null) Physics.IgnoreCollision(crushBoxes[b], o, false);
            unstickObstacles[i] = null;
        }
        unstickCount = 0;
        unstickTravel = 0f;
    }

    private void UpdatePose()
    {
        if (slot < 0) return;
        Transform t = transform;
        CarSlot c = cars[slot];
        c.Pos = t.position;
        c.Right = t.right;
        c.Up = t.up;
        c.Fwd = t.forward;
        c.Vel = body != null ? (float3)body.linearVelocity : float3.zero;
        c.Dt = Time.fixedDeltaTime;
        if (body != null) c.Mass = body.mass;
        cars[slot] = c;
    }

    /// <summary>The lattice published a step (or was repaired): the crush per contact class for F(s) and the separation offsets.</summary>
    public static void Snapshot(TestDriveLattice l)
    {
        if (l == null) return;
        if (!l.TryGetComponent(out TestDriveCrashPulse p) || p.slot < 0) return;
        CarSlot c = cars[p.slot];
        c.LatFront = Mathf.Max(l.Crush(TestDriveRegion.NoseLeft), l.Crush(TestDriveRegion.NoseRight));
        c.LatRear = Mathf.Max(l.Crush(TestDriveRegion.TailLeft), l.Crush(TestDriveRegion.TailRight));
        float side = Mathf.Max(l.Crush(TestDriveRegion.Core), l.Crush(TestDriveRegion.Cabin));
        c.LatLeft = c.LatRight = side;
        c.LatRoof = l.Crush(TestDriveRegion.Roof);
        // how far the crushed shape's outer faces retreated (the frontmost point of the nose, and so on)
        Bounds nl = l.RegionBounds(TestDriveRegion.NoseLeft), nr = l.RegionBounds(TestDriveRegion.NoseRight);
        Bounds rnl = l.RestRegionBounds(TestDriveRegion.NoseLeft), rnr = l.RestRegionBounds(TestDriveRegion.NoseRight);
        c.LatRetFront = Mathf.Max(0f, Mathf.Max(rnl.max.z, rnr.max.z) - Mathf.Max(nl.max.z, nr.max.z));
        Bounds tl = l.RegionBounds(TestDriveRegion.TailLeft), tr = l.RegionBounds(TestDriveRegion.TailRight);
        Bounds rtl = l.RestRegionBounds(TestDriveRegion.TailLeft), rtr = l.RestRegionBounds(TestDriveRegion.TailRight);
        c.LatRetRear = Mathf.Max(0f, Mathf.Min(tl.min.z, tr.min.z) - Mathf.Min(rtl.min.z, rtr.min.z));
        Bounds core = l.RegionBounds(TestDriveRegion.Core), rcore = l.RestRegionBounds(TestDriveRegion.Core);
        c.LatRetLeft = Mathf.Max(0f, core.min.x - rcore.min.x);
        c.LatRetRight = Mathf.Max(0f, rcore.max.x - core.max.x);
        Bounds roof = l.RegionBounds(TestDriveRegion.Roof), rroof = l.RestRegionBounds(TestDriveRegion.Roof);
        c.LatRetRoof = Mathf.Max(0f, rroof.max.y - roof.max.y);
        if (p.template != null && p.template.EngineBacksNose && l.EngineGap >= 0f) c.EngineGap = l.EngineGap;
        // the crush curve stays engaged while the lattice is solving
        bool on = l.Active;
        c.CapFront = on && c.LatFront > 0.005f ? 1 : 0;
        c.CapRear = on && c.LatRear > 0.005f ? 1 : 0;
        c.CapSide = on && side > 0.005f ? 1 : 0;
        c.CapRoof = on && c.LatRoof > 0.005f ? 1 : 0;
        cars[p.slot] = c;
        p.Bound();
        p.UpdateOffsets();
    }

    // the classes in a crush against a static obstacle (engaged), and whether PhysX capped a contact there last step
    private bool engFront, engRear, engLeft, engRight;
    private bool lastHitFront, lastHitRear, lastHitLeft, lastHitRight;

    /// <summary>
    /// Safety net, main thread, before the simulation: while a class is engaged in a crush against a static obstacle that
    /// the lattice still holds, and PhysX reported no contact for it last step (the body box, pulled back with the crush,
    /// lost the pair), the car still decelerates at the crush force, F(s) * dt, but never past a stop. Without it the car
    /// coasts into the obstacle for a few steps and the box then meets it rigidly.
    /// </summary>
    private void Fallback()
    {
        if (slot < 0 || body == null || body.isKinematic) return;
        bool holding = lattice != null && lattice.Active && HoldsObstacle(lattice);
        if (!holding) { engFront = engRear = engLeft = engRight = false; return; }
        CarSlot c = cars[slot];
        Transform t = transform;
        float3 vel = body.linearVelocity;
        float dt = Time.fixedDeltaTime;
        bool changed = false;
        Apply(ref engFront, lastHitFront, c.CarFront, t.forward, TestDriveLatticeTemplate.PulseFront, c.CrushFront, ref c.TravelFront, c, vel, dt, ref changed);
        Apply(ref engRear, lastHitRear, c.CarRear, -t.forward, TestDriveLatticeTemplate.PulseRear, c.CrushRear, ref c.TravelRear, c, vel, dt, ref changed);
        Apply(ref engLeft, lastHitLeft, c.CarLeft, -t.right, TestDriveLatticeTemplate.PulseSide, c.CrushLeft, ref c.TravelLeft, c, vel, dt, ref changed);
        Apply(ref engRight, lastHitRight, c.CarRight, t.right, TestDriveLatticeTemplate.PulseSide, c.CrushRight, ref c.TravelRight, c, vel, dt, ref changed);
        if (!changed) return;
        c.Capped = cars[slot].Capped;
        cars[slot] = c;
    }

    private void Apply(ref bool engaged, bool hitLastStep, int againstCar, Vector3 outward, int pulseClass, float s, ref float travel, CarSlot c,
        float3 vel, float dt, ref bool changed)
    {
        if (!engaged) return;
        float closing = Vector3.Dot((Vector3)vel, outward);
        if (closing <= 0.05f || againstCar != 0 || s >= TestDriveLatticeTemplate.MaxCrush(pulseClass)) { engaged = false; return; }
        if (hitLastStep) return;
        float f = TestDriveLatticeTemplate.CurveForce(pulseClass, s, pulseClass == TestDriveLatticeTemplate.PulseFront ? c.EngineGap : -1f) *
                  (c.Mass / 1500f) * c.Factor;
        float impulse = Mathf.Min(f * dt, body.mass * closing);
        body.AddForce(-outward * impulse, ForceMode.Impulse);
        travel += closing * dt;
        cars[slot].Capped++;
        FallbackSteps++;
        changed = true;
    }

    private static bool HoldsObstacle(TestDriveLattice l)
    {
        for (int i = 0; i < l.ObstacleCount; i++) if (!l.Obstacles[i].Ground) return true;
        return false;
    }

    /// <summary>Steps in which the safety net decelerated a car (diagnostics).</summary>
    public static int FallbackSteps;

    private float3 travelVel;
    private bool haveTravelVel;
    /// <summary>Crush beyond the travel is the lattice overshooting (a node flung ahead of the obstacle): bounded here.</summary>
    private const float TravelMargin = 0.03f;

    /// <summary>Main thread, before the simulation: the car's motion into the obstacle during the step just simulated, per
    /// class that had a crushing contact in it.</summary>
    private void Integrate()
    {
        if (slot < 0) return;
        CarSlot c = cars[slot];
        float3 vel = body != null ? (float3)body.linearVelocity : float3.zero;
        float3 avg = haveTravelVel ? 0.5f * (vel + travelVel) : vel;
        travelVel = vel;
        haveTravelVel = true;
        float dt = Time.fixedDeltaTime;
        Transform t = transform;
        float3 fwd = t.forward, right = t.right, up = t.up;
        if (c.HitFront > 0) { c.TravelFront += math.max(0f, math.dot(avg, fwd)) * dt; c.CarFront = c.HitFront == 2 ? 1 : c.CarFront; }
        if (c.HitRear > 0) { c.TravelRear += math.max(0f, -math.dot(avg, fwd)) * dt; c.CarRear = c.HitRear == 2 ? 1 : c.CarRear; }
        if (c.HitLeft > 0) { c.TravelLeft += math.max(0f, -math.dot(avg, right)) * dt; c.CarLeft = c.HitLeft == 2 ? 1 : c.CarLeft; }
        if (c.HitRight > 0) { c.TravelRight += math.max(0f, math.dot(avg, right)) * dt; c.CarRight = c.HitRight == 2 ? 1 : c.CarRight; }
        if (c.HitRoof > 0) { c.TravelRoof += math.max(0f, math.dot(avg, up)) * dt; c.CarRoof = c.HitRoof == 2 ? 1 : c.CarRoof; }
        lastHitFront = c.HitFront > 0; lastHitRear = c.HitRear > 0; lastHitLeft = c.HitLeft > 0; lastHitRight = c.HitRight > 0;
        engFront |= c.HitFront == 1; engRear |= c.HitRear == 1; engLeft |= c.HitLeft == 1; engRight |= c.HitRight == 1;
        c.HitFront = c.HitRear = c.HitLeft = c.HitRight = c.HitRoof = 0;
        // repaired (or never hit): the lattice shows no crush and sleeps
        bool rest = lattice == null || !lattice.Active;
        if (rest && c.LatFront < 0.003f && c.LatRear < 0.003f && c.LatLeft < 0.003f && c.LatRoof < 0.003f)
        {
            c.TravelFront = c.TravelRear = c.TravelLeft = c.TravelRight = c.TravelRoof = 0f;
            c.CarFront = c.CarRear = c.CarLeft = c.CarRight = c.CarRoof = 0;
        }
        cars[slot] = c;
    }

    /// <summary>The crush and retreat the callbacks use: the lattice's, but never more than the travel into a static obstacle
    /// plus the part of the rest shape that reaches beyond the box.</summary>
    private void Bound()
    {
        if (slot < 0) return;
        CarSlot c = cars[slot];
        if (lattice == null)
        {
            c.CrushFront = c.LatFront; c.CrushRear = c.LatRear; c.CrushLeft = c.LatLeft; c.CrushRight = c.LatRight; c.CrushRoof = c.LatRoof;
            c.RetreatFront = c.LatRetFront; c.RetreatRear = c.LatRetRear; c.RetreatLeft = c.LatRetLeft; c.RetreatRight = c.LatRetRight;
            c.RetreatRoof = c.LatRetRoof;
            cars[slot] = c;
            return;
        }
        c.CrushFront = BoundBy(c.LatFront, c.TravelFront, leadFront, c.CarFront);
        c.CrushRear = BoundBy(c.LatRear, c.TravelRear, leadRear, c.CarRear);
        c.CrushLeft = BoundBy(c.LatLeft, c.TravelLeft, leadSide, c.CarLeft);
        c.CrushRight = BoundBy(c.LatRight, c.TravelRight, leadSide, c.CarRight);
        c.CrushRoof = BoundBy(c.LatRoof, c.TravelRoof, leadRoof, c.CarRoof);
        c.RetreatFront = BoundBy(c.LatRetFront, c.TravelFront, leadFront, c.CarFront);
        c.RetreatRear = BoundBy(c.LatRetRear, c.TravelRear, leadRear, c.CarRear);
        c.RetreatLeft = BoundBy(c.LatRetLeft, c.TravelLeft, leadSide, c.CarLeft);
        c.RetreatRight = BoundBy(c.LatRetRight, c.TravelRight, leadSide, c.CarRight);
        c.RetreatRoof = BoundBy(c.LatRetRoof, c.TravelRoof, leadRoof, c.CarRoof);
        cars[slot] = c;
    }

    private static float BoundBy(float lattice, float travel, float lead, int againstCar) =>
        againstCar != 0 ? lattice : Mathf.Min(lattice, travel + lead + TravelMargin);

    // how far the rest shape reaches beyond the main crush box, per class (the largest box: the body box)
    private float leadFront, leadRear, leadSide, leadRoof;

    private void MeasureLeads()
    {
        leadFront = leadRear = leadSide = leadRoof = 0f;
        if (lattice == null || !lattice.Ready || crushBoxes.Length == 0) return;
        Transform root = transform;
        Bounds shape = lattice.RestRegionBounds(TestDriveRegion.Core);
        for (int r = 0; r < 7; r++)
        {
            Bounds b = lattice.RestRegionBounds((TestDriveRegion)r);
            if (b.size.sqrMagnitude > 0f) shape.Encapsulate(b);
        }
        // the lattice's surface is its nodes' contact spheres
        shape.Expand(2f * TestDriveLattice.ContactRadius);
        bool any = false;
        for (int i = 0; i < colliderCount; i++)
        {
            CrushCollider cc = colliders[i];
            if (cc.Car != slot) continue;
            BoxCollider box = FindBox(cc.Id);
            if (box == null) continue;
            Bounds bb = CarBounds(root, box);
            cc.LeadFront = Mathf.Max(0f, shape.max.z - bb.max.z);
            cc.LeadRear = Mathf.Max(0f, bb.min.z - shape.min.z);
            cc.LeadLeft = Mathf.Max(0f, bb.min.x - shape.min.x);
            cc.LeadRight = Mathf.Max(0f, shape.max.x - bb.max.x);
            cc.LeadRoof = Mathf.Max(0f, shape.max.y - bb.max.y);
            cc.Outer = OuterOf(cc.Region);
            float reach = 0f;
            if ((cc.Outer & 1) != 0) reach = Mathf.Max(reach, cc.LeadFront);
            if ((cc.Outer & 2) != 0) reach = Mathf.Max(reach, cc.LeadRear);
            if ((cc.Outer & 4) != 0) reach = Mathf.Max(reach, cc.LeadLeft);
            if ((cc.Outer & 8) != 0) reach = Mathf.Max(reach, cc.LeadRight);
            if ((cc.Outer & 16) != 0) reach = Mathf.Max(reach, cc.LeadRoof);
            // PhysX reports a pair only within the contact offset: wide enough to see the real shape's contact
            float wanted = (cc.Outer & 3) != 0 ? OuterContactOffset : Mathf.Min(reach, 0.15f) + 0.03f;
            if (cc.Box >= 0 && cc.Box < wantedOffset.Length) wantedOffset[cc.Box] = Mathf.Max(wantedOffset[cc.Box], wanted);
            box.contactOffset = Mathf.Max(box.contactOffset, wanted);
            colliders[i] = cc;
            // the box that reaches furthest out on each side sets the car's lead there
            float side = Mathf.Min(cc.LeadLeft, cc.LeadRight);
            if (!any)
            {
                leadFront = cc.LeadFront; leadRear = cc.LeadRear; leadSide = side; leadRoof = cc.LeadRoof;
                any = true;
            }
            else
            {
                leadFront = Mathf.Min(leadFront, cc.LeadFront);
                leadRear = Mathf.Min(leadRear, cc.LeadRear);
                leadSide = Mathf.Min(leadSide, side);
                leadRoof = Mathf.Min(leadRoof, cc.LeadRoof);
            }
        }
    }

    private static Bounds CarBounds(Transform root, BoxCollider box)
    {
        Transform bt = box.transform;
        Vector3 c = box.center, h = box.size * 0.5f;
        var b = new Bounds(root.InverseTransformPoint(bt.TransformPoint(c)), Vector3.zero);
        for (int k = 0; k < 8; k++)
        {
            var corner = new Vector3((k & 1) != 0 ? h.x : -h.x, (k & 2) != 0 ? h.y : -h.y, (k & 4) != 0 ? h.z : -h.z);
            b.Encapsulate(root.InverseTransformPoint(bt.TransformPoint(c + corner)));
        }
        return b;
    }

    /// <summary>The crush each crush collider does not show yet (the collider may already have shrunk by part of it).</summary>
    private void UpdateOffsets()
    {
        if (slot < 0) return;
        CarSlot c = cars[slot];
        for (int i = 0; i < colliderCount; i++)
        {
            CrushCollider cc = colliders[i];
            if (cc.Car != slot) continue;
            int b = cc.Box;
            if (b < 0 || b >= crushBoxes.Length || crushBoxes[b] == null) continue;
            BoxCollider box = crushBoxes[b];
            Vector3 rc = restCentre[b], rs = restSize[b], cc0 = box.center, cs = box.size;
            float shrinkFront = (rc.z + rs.z * 0.5f) - (cc0.z + cs.z * 0.5f);
            float shrinkRear = (cc0.z - cs.z * 0.5f) - (rc.z - rs.z * 0.5f);
            float shrinkLeft = (cc0.x - cs.x * 0.5f) - (rc.x - rs.x * 0.5f);
            float shrinkRight = (rc.x + rs.x * 0.5f) - (cc0.x + cs.x * 0.5f);
            float shrinkTop = (rc.y + rs.y * 0.5f) - (cc0.y + cs.y * 0.5f);
            // the crushed shape's face lies (retreat - lead) behind where the box's face was at rest
            // negative: the real shape still reaches beyond the box (the bumper ahead of the box, or a box that the
            // body colliders pulled back by the whole retreat), so the contact must come earlier than the box's
            cc.OffFront = Off(c.RetreatFront - cc.LeadFront - shrinkFront, cc.LeadFront, (cc.Outer & 1) != 0);
            cc.OffRear = Off(c.RetreatRear - cc.LeadRear - shrinkRear, cc.LeadRear, (cc.Outer & 2) != 0);
            cc.OffLeft = Off(c.RetreatLeft - cc.LeadLeft - shrinkLeft, cc.LeadLeft, (cc.Outer & 4) != 0);
            cc.OffRight = Off(c.RetreatRight - cc.LeadRight - shrinkRight, cc.LeadRight, (cc.Outer & 8) != 0);
            cc.OffRoof = Off(c.RetreatRoof - cc.LeadRoof - shrinkTop, cc.LeadRoof, (cc.Outer & 16) != 0);
            colliders[i] = cc;
        }
    }

    /// <summary>Largest distance a contact is moved out beyond its box, m, and the contact offset of the outer boxes that lets
    /// PhysX report a pair that far out. The body colliders follow the crushed lattice by its whole retreat, so they lag
    /// the real surface by the lead (bumper ahead of the box) plus any lattice overshoot; the true separation (box
    /// separation + offset) still puts the contact where the real, travel-bounded surface is.</summary>
    private const float MaxLead = 0.18f, OuterContactOffset = 0.2f;

    private static float Off(float raw, float lead, bool outer) =>
        outer ? Mathf.Max(raw, -MaxLead) : Mathf.Max(0f, raw);

    private static int OuterOf(int region)
    {
        switch (region)
        {
            case (int)TestDriveRegion.NoseLeft: return 1 | 4;
            case (int)TestDriveRegion.NoseRight: return 1 | 8;
            case (int)TestDriveRegion.TailLeft: return 2 | 4;
            case (int)TestDriveRegion.TailRight: return 2 | 8;
            case (int)TestDriveRegion.Core: return 4 | 8;
            case (int)TestDriveRegion.Cabin: return 4 | 8 | 16;
            case (int)TestDriveRegion.Roof: return 16;
            default: return 31;
        }
    }

    private BoxCollider FindBox(int id)
    {
        for (int i = 0; i < crushBoxes.Length; i++) if (crushBoxes[i] != null && crushBoxes[i].GetInstanceID() == id) return crushBoxes[i];
        return null;
    }

    private void FixedUpdate()
    {
        if (slot < 0) return;
        if (!isTraffic) fixedSteps++;
        for (int i = 0; i < crushBoxes.Length && i < wantedOffset.Length; i++)
        {
            BoxCollider b = crushBoxes[i];
            if (b != null && wantedOffset[i] > 0f && b.contactOffset < wantedOffset[i] - 1e-4f) b.contactOffset = wantedOffset[i];
        }
        Integrate();
        UpdatePose();
        Bound();
        UpdateOffsets();
        if (!isTraffic) Fallback();
        float speed = body != null ? body.linearVelocity.magnitude : 0f;
        if (speed > ClosingMin && !isTraffic) Sweep(speed);
        Measure();
        if (!isTraffic) Unstick();
    }

    /// <summary>The crush boxes swept ahead by max(1 m, v * 0.1 s): every collider found becomes a known obstacle.</summary>
    private void Sweep(float speed)
    {
        Vector3 dir = body.linearVelocity / speed;
        float ahead = Mathf.Max(1f, speed * 0.1f);
        Transform t = transform;
        for (int b = 0; b < crushBoxes.Length; b++)
        {
            BoxCollider box = crushBoxes[b];
            if (box == null || !box.enabled) continue;
            Transform bt = box.transform;
            Vector3 half = Vector3.Scale(box.size, bt.lossyScale) * 0.5f + Vector3.one * (ahead * 0.5f);
            Vector3 centre = bt.TransformPoint(box.center) + dir * (ahead * 0.5f);
            int n = Physics.OverlapBoxNonAlloc(centre, half, overlap, bt.rotation, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                Collider o = overlap[i];
                if (o == null || o.isTrigger || o is WheelCollider || o is CharacterController || o.transform.IsChildOf(t)) continue;
                Record(o, dir);
            }
        }
        // forget obstacles not seen for 2 s
        int w = 0;
        for (int i = 0; i < obstacleCount; i++)
            if (fixedSteps - obstacles[i].Seen < 180 || obstacles[i].Car >= 0) obstacles[w++] = obstacles[i];
        obstacleCount = w;
    }

    private void Record(Collider o, Vector3 dir)
    {
        int id = o.GetInstanceID();
        int at = -1;
        for (int i = 0; i < obstacleCount; i++) if (obstacles[i].Id == id) { at = i; break; }
        if (at >= 0)
        {
            ObstacleInfo known = obstacles[at];
            known.Seen = fixedSteps;
            obstacles[at] = known;
            return;
        }
        Rigidbody rb = o.attachedRigidbody;
        // the road and kerbs (their top below the car's floor): the wheels' business, not a crush obstacle
        if (rb == null && o.bounds.max.y < transform.position.y + FloorClearance) return;
        bool isStatic = rb == null || rb.isKinematic;
        float mass = rb != null && !rb.isKinematic ? rb.mass : float.PositiveInfinity;
        Bounds wb = o.bounds;
        Vector3 right = Vector3.Cross(Vector3.up, dir).normalized;
        float width = 2f * (Mathf.Abs(right.x) * wb.extents.x + Mathf.Abs(right.y) * wb.extents.y + Mathf.Abs(right.z) * wb.extents.z);
        float thick = 2f * (Mathf.Abs(dir.x) * wb.extents.x + Mathf.Abs(dir.y) * wb.extents.y + Mathf.Abs(dir.z) * wb.extents.z);
        byte kind = 0;
        float limit = 0.15f;
        int car = -1;
        if (rb != null && TestDriveLattice.IsSolidBody(o))
        {
            kind = 3;
            AttachTraffic(rb.transform);
            if (rb.TryGetComponent(out TestDriveCrashPulse other)) car = other.slot;
        }
        else if (rb != null && rb.TryGetComponent(out TestDriveCrashPulse otherCar))
        {
            kind = 3;
            car = otherCar.slot;
        }
        else if (o is MeshCollider mc && !mc.convex) { kind = 2; limit = 0.05f; }
        else if (o is MeshCollider) kind = 1;
        else if (o is TerrainCollider) { kind = 2; limit = 0.05f; }
        // light dynamic bodies and thin kinematic movers keep the rigid contact
        if (kind != 3 && !isStatic && mass < MinObstacleMass) return;
        if (kind != 3 && rb != null && rb.isKinematic && thick < 0.3f) return;
        if (obstacleCount >= MaxObstacles) return;
        // runtime flag only: every pair with this obstacle reaches the callback, which leaves pairs without a car alone
        if (!o.hasModifiableContacts) o.hasModifiableContacts = true;
        obstacles[obstacleCount++] = new ObstacleInfo
        {
            Id = id, Kind = kind, Static = isStatic, Mass = mass, Width = width, Thickness = thick, Limit = limit, Car = car, Seen = fixedSteps
        };
    }

    // ------------------------------------------------------------------ measurement

    private void OnCollisionEnter(Collision collision) => StartMeasure(collision);
    // the outer boxes report pairs up to their contact offset ahead of the real contact: the pulse starts at a touch
    private void OnCollisionStay(Collision collision) => StartMeasure(collision);

    private void StartMeasure(Collision collision)
    {
        if (isTraffic || measuring || body == null || slot < 0) return;
        Collider other = collision.collider;
        if (other == null || !Known(other.GetInstanceID())) return;
        Vector3 n = Vector3.zero;
        int count = collision.contactCount;
        bool touching = false;
        for (int i = 0; i < count; i++)
        {
            ContactPoint cp = collision.GetContact(i);
            n += cp.normal;
            // the bumper reaches about 0.1 m beyond the box: that close is a touch
            if (cp.separation < 0.15f) touching = true;
        }
        if (!touching || n.sqrMagnitude < 1e-6f) return;
        n.Normalize();
        // the axis along which the car closes on the obstacle
        Vector3 rel = (Vector3)prevVel - (other.attachedRigidbody != null ? other.attachedRigidbody.linearVelocity : Vector3.zero);
        if (Vector3.Dot(rel, n) > 0f) n = -n;
        float closing = -Vector3.Dot(rel, n);
        if (closing < ClosingMin) return;
        measuring = true;
        axis = -(float3)n;
        v0 = closing;
        measureSteps = 0;
        stopStep = -1;
        peakDecel = 0f;
        rebound = 0f;
        upMax = 0f;
        lastAxisSpeed = closing;
        otherMass = other.attachedRigidbody != null ? other.attachedRigidbody.mass : 0f;
        otherBody = other.attachedRigidbody;
        reboundDone = false;
    }

    private bool Known(int id)
    {
        for (int i = 0; i < obstacleCount; i++) if (obstacles[i].Id == id) return true;
        return false;
    }

    private void Measure()
    {
        Vector3 vel = body != null ? body.linearVelocity : Vector3.zero;
        if (measuring)
        {
            measureSteps++;
            float along = Vector3.Dot(vel, (Vector3)axis);
            float dt = Time.fixedDeltaTime;
            float decel = (lastAxisSpeed - along) / dt;
            if (stopStep < 0 && decel > peakDecel) peakDecel = decel;
            if (stopStep < 0 && along <= 0.05f)
            {
                stopStep = measureSteps;
                Rebound();
            }
            if (stopStep >= 0 && -along > rebound) rebound = -along;
            if (vel.y > upMax) upMax = vel.y;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (trace && measureSteps <= 30)
            {
                CarSlot c = cars[slot];
                Debug.Log("[Test Drive] Pulse trace step " + measureSteps + ": along " + F(along) + " m/s, decel " + F(decel / 9.81f) + " g, crush F " +
                          F(c.CrushFront) + " (lattice " + F(c.LatFront) + ", travel " + F(c.TravelFront) + ", lead " + F(leadFront) + ") cap " + c.CapFront +
                          ", capped " + CappedContacts + ", rigid " + RigidContacts + ", fallback " + FallbackSteps + ", known obstacles " + obstacleCount + "; " + BoxTrace());
            }
#endif
            lastAxisSpeed = along;
            if (measureSteps >= 60 || (stopStep >= 0 && measureSteps - stopStep > 36)) Report();
        }
        prevVel = vel;
    }

    /// <summary>The crushed structure springs back: once the car has stopped against the obstacle after a capped (crushing)
    /// contact, it gets a separating speed of a tenth of the impact speed (0.5-3 m/s), shared by mass with a movable obstacle.</summary>
    private void Rebound()
    {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        if (trace)
            Debug.Log("[Test Drive] Pulse rebound check: done " + reboundDone + ", kinematic " + (body != null && body.isKinematic) + ", slot " + slot +
                      ", capped " + (slot >= 0 ? cars[slot].Capped : -1) + ", v0 " + F(v0) + ", axis " + (Vector3)axis);
#endif
        if (reboundDone || body == null || body.isKinematic || slot < 0 || cars[slot].Capped == 0) return;
        reboundDone = true;
        float vr = Mathf.Clamp(ReboundFraction * v0, ReboundMin, ReboundMax);
        Vector3 dir = -(Vector3)axis;
        bool movable = otherBody != null && !otherBody.isKinematic;
        float share = movable ? otherBody.mass / (otherBody.mass + body.mass) : 1f;
        // the velocity itself (an AddForce velocity change was lost on the cars with a driven, gripping drivetrain)
        body.linearVelocity += dir * (vr * share);
        if (movable) otherBody.linearVelocity -= dir * (vr * (1f - share));
    }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
    private string BoxTrace()
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < colliderCount; i++)
        {
            CrushCollider cc = colliders[i];
            if (cc.Car != slot || (cc.Outer & 1) == 0) continue;
            BoxCollider b = cc.Box >= 0 && cc.Box < crushBoxes.Length ? crushBoxes[cc.Box] : null;
            if (b == null) continue;
            sb.Append(b.name).Append(" front ").Append(F(CarBounds(transform, b).max.z)).Append(" off ").Append(F(cc.OffFront))
              .Append(" co ").Append(F(b.contactOffset)).Append(b.enabled ? "" : " disabled").Append("; ");
        }
        return sb.ToString();
    }
#endif

    private void Report()
    {
        measuring = false;
        if (slot >= 0) cars[slot].Capped = 0;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        float dt = Time.fixedDeltaTime;
        int stop = stopStep >= 0 ? stopStep : measureSteps;
        float ms = stop * dt * 1000f;
        float meanG = ms > 0f ? v0 / (stop * dt) / 9.81f : 0f;
        string key = vehicle != null && vehicle.Profile != null ? vehicle.Profile.Key : name;
        float crushF = lattice != null ? Mathf.Max(lattice.Crush(TestDriveRegion.NoseLeft), lattice.Crush(TestDriveRegion.NoseRight)) : 0f;
        float crushR = lattice != null ? Mathf.Max(lattice.Crush(TestDriveRegion.TailLeft), lattice.Crush(TestDriveRegion.TailRight)) : 0f;
        float crushS = lattice != null ? Mathf.Max(lattice.Crush(TestDriveRegion.Core), lattice.Crush(TestDriveRegion.Cabin)) : 0f;
        Debug.Log("[Test Drive] Pulse " + key + ": impact " + F(v0) + " m/s (" + F(v0 * 3.6f) + " km/h)" + (otherMass > 0f ? " into a " + F(otherMass) + " kg body" : "") +
                  ", pulse " + F(ms) + " ms" + (stopStep < 0 ? " (still closing)" : "") + ", mean " + F(meanG) + " g, peak " + F(peakDecel / 9.81f) +
                  " g, rebound " + F(rebound) + " m/s, max upward " + F(upMax) + " m/s; crush front " + F(crushF) + " rear " + F(crushR) + " side " +
                  F(crushS) + " m; lattice " + (lattice != null ? lattice.StepsThisImpact + " steps, activations " + lattice.Activations : "none") +
                  "; modified pairs " + ModifiedPairs);
#endif
    }

    private static string F(float f) => f.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------ PhysX callbacks (worker threads)

    private static void OnModify(PhysicsScene scene, NativeArray<ModifiableContactPair> pairs) => Modify(pairs, false);
    private static void OnModifyCCD(PhysicsScene scene, NativeArray<ModifiableContactPair> pairs) => Modify(pairs, true);

    private static void Modify(NativeArray<ModifiableContactPair> pairs, bool isCcd)
    {
        if (colliderCount == 0) return;
        Span<int> counts = stackalloc int[MaxCars * Classes];
        counts.Clear();
        // pass 1: count the capped contacts per car and class, so the class force is shared among them
        for (int p = 0; p < pairs.Length; p++)
        {
            ModifiableContactPair pair = pairs[p];
            if (!Resolve(pair, out CrushCollider cc, out bool swapped, out int obstacle, out int otherCrush)) continue;
            CarSlot car = cars[cc.Car];
            int n = pair.contactCount;
            float off = 0f;
            for (int i = 0; i < n; i++)
            {
                int cls = Classify(car, cc.Region, pair.GetPoint(i), pair.GetNormal(i));
                if (cls < 0) continue;
                off = cls == CFront ? cc.OffFront : cls == CRear ? cc.OffRear : cls == CRoof ? cc.OffRoof : cls == CSideLeft ? cc.OffLeft : cc.OffRight;
                if (obstacle >= 0) off = math.min(off, math.max(0f, obstacles[obstacle].Thickness - 0.05f));
                // every contact that can push this step shares the class force: a speculative one (true separation
                // smaller than this step's approach) pushes too, so only the clearly distant ones stay out
                // (the normal's sign differs between discrete and CCD pairs: the approach is taken either way)
                float approach = math.abs(math.dot((float3)pair.bodyVelocity - (float3)pair.otherBodyVelocity, (float3)pair.GetNormal(i))) * cars[cc.Car].Dt;
                if (pair.GetSeparation(i) + off > approach + 0.01f) continue;
                counts[cc.Car * Classes + cls]++;
            }
        }
        // pass 2: cap and correct
        for (int p = 0; p < pairs.Length; p++)
        {
            ModifiableContactPair pair = pairs[p];
            if (!Resolve(pair, out CrushCollider cc, out bool swapped, out int obstacle, out int otherCrush)) continue;
            CarSlot car = cars[cc.Car];
            ObstacleInfo info = obstacle >= 0 ? obstacles[obstacle] : default;
            float3 vOur = swapped ? (float3)pair.otherBodyVelocity : (float3)pair.bodyVelocity;
            float3 vOther = swapped ? (float3)pair.bodyVelocity : (float3)pair.otherBodyVelocity;
            float3 rel = vOur - vOther;
            int n = pair.contactCount;
            bool modified = false;
            for (int i = 0; i < n; i++)
            {
                float3 point = pair.GetPoint(i);
                int cls = Classify(car, cc.Region, point, pair.GetNormal(i));
                if (cls < 0) continue;
                float3 outward = cls == CFront ? car.Fwd : cls == CRear ? -car.Fwd : cls == CRoof ? car.Up : cls == CSideLeft ? -car.Right : car.Right;
                float closing = math.dot(rel, outward);
                float s = cls == CFront ? car.CrushFront : cls == CRear ? car.CrushRear : cls == CRoof ? car.CrushRoof : cls == CSideLeft ? car.CrushLeft : car.CrushRight;
                int pc = cls == CFront ? TestDriveLatticeTemplate.PulseFront : cls == CRear ? TestDriveLatticeTemplate.PulseRear :
                    cls == CRoof ? TestDriveLatticeTemplate.PulseRoof : TestDriveLatticeTemplate.PulseSide;
                int capOn = cls == CFront ? car.CapFront : cls == CRear ? car.CapRear : cls == CRoof ? car.CapRoof : car.CapSide;
                float offset = cls == CFront ? cc.OffFront : cls == CRear ? cc.OffRear : cls == CRoof ? cc.OffRoof : cls == CSideLeft ? cc.OffLeft : cc.OffRight;
                if (otherCrush >= 0)
                {
                    // car to car: the other car's own crush that its box does not show adds to the gap
                    CrushCollider oc = colliders[otherCrush];
                    offset += math.max(math.max(oc.OffFront, oc.OffRear), math.max(oc.OffLeft, oc.OffRight));
                }
                else if (obstacle >= 0) offset = math.min(offset, math.max(0f, info.Thickness - 0.05f));
                float sep = pair.GetSeparation(i);
                float limit = obstacle >= 0 ? info.Limit : 0.15f;

                bool crushing = (closing > ClosingMin || capOn != 0) && s < TestDriveLatticeTemplate.MaxCrush(pc) && (obstacle >= 0 || otherCrush >= 0);
                // springing back off the obstacle (the elastic rebound): the contact has nothing to do; left in, the
                // pushed-out overlap and the capped impulse ate the rebound within one step
                if (crushing && closing < -0.2f)
                {
                    pair.IgnoreContact(i);
                    modified = true;
                    continue;
                }
                if (crushing)
                {
                    float f = TestDriveLatticeTemplate.CurveForce(pc, s, pc == TestDriveLatticeTemplate.PulseFront ? car.EngineGap : -1f) *
                              (car.Mass / 1500f) * car.Factor;
                    // a narrow obstacle between the rails misses them
                    if ((pc == TestDriveLatticeTemplate.PulseFront || pc == TestDriveLatticeTemplate.PulseRear) && obstacle >= 0 && info.Width < 0.6f)
                    {
                        float3 local = point - car.Pos;
                        if (math.abs(math.dot(local, car.Right)) < car.RailX) f *= 0.6f;
                    }
                    if (otherCrush >= 0)
                    {
                        CarSlot oc = cars[colliders[otherCrush].Car];
                        float fo = TestDriveLatticeTemplate.CurveForce(TestDriveLatticeTemplate.PulseFront, math.max(oc.CrushFront, oc.CrushRear), -1f) *
                                   (oc.Mass / 1500f) * oc.Factor;
                        f = math.min(f, fo);
                    }
                    int count = math.max(1, counts[cc.Car * Classes + cls]);
                    pair.SetMaxImpulse(i, f * car.Dt / count);
                    // the travel bound holds only against static or heavy obstacles (car to car: the lattice decides)
                    int hit = otherCrush >= 0 || info.Kind == 3 ? 2 : 1;
                    if (cls == CFront) cars[cc.Car].HitFront = math.max(cars[cc.Car].HitFront, hit);
                    else if (cls == CRear) cars[cc.Car].HitRear = math.max(cars[cc.Car].HitRear, hit);
                    else if (cls == CSideLeft) cars[cc.Car].HitLeft = math.max(cars[cc.Car].HitLeft, hit);
                    else if (cls == CSideRight) cars[cc.Car].HitRight = math.max(cars[cc.Car].HitRight, hit);
                    else cars[cc.Car].HitRoof = math.max(cars[cc.Car].HitRoof, hit);
                    System.Threading.Interlocked.Increment(ref CappedContacts);
                    System.Threading.Interlocked.Increment(ref cars[cc.Car].Capped);
                    pair.SetBounciness(i, 0.1f);
                    // While the box touches and the car still closes, the contact always pushes, at the capped impulse: the
                    // crush curve alone decides how fast the car stops (the crush offset must not open a gap in which the
                    // car coasts on into the obstacle). A speculative contact (box not touching yet) stays as it is.
                    float trueSep = sep + offset;
                    // within SurfaceTolerance of the real surface the contact pushes: the lattice's nodes sit a contact radius
                    // and a little overshoot behind the obstacle, and the body colliders follow them, so a crushing car that
                    // is still driven (throttle, a slow push) must not creep on through that last gap unresisted
                    float reported = trueSep > SurfaceTolerance ? trueSep : math.clamp(trueSep, -limit, -0.001f);
                    // nearly stopped: no push-out of the remaining overlap; the elastic spring-back is one velocity change
                    // on the main thread (Measure), so it does not depend on how deep the box overlaps
                    if (capOn != 0 && closing < 0.3f) reported = trueSep > SurfaceTolerance ? trueSep : math.clamp(trueSep, -0.005f, -0.0005f);
                    pair.SetSeparation(i, reported);
                    modified = true;
                }
                else if ((obstacle >= 0 || otherCrush >= 0 ? math.abs(offset) : offset) > 0.001f && sep < 0.05f - math.min(0f, offset))
                {
                    // an unknown collider meets the box itself (no negative offset: the bumper does not reach out to it)
                    if (obstacle < 0 && otherCrush < 0) offset = math.max(0f, offset);
                    System.Threading.Interlocked.Increment(ref RigidContacts);
                    // rigid, but against the crushed shape: no push-out for crush the collider does not show
                    pair.SetSeparation(i, math.max(sep + offset, -limit));
                    modified = true;
                }
            }
            if (modified) ModifiedPairs++;
        }
    }

    /// <summary>Finds our crush collider in the pair and the obstacle (a known obstacle or another car's crush collider).</summary>
    private static bool Resolve(in ModifiableContactPair pair, out CrushCollider cc, out bool swapped, out int obstacle, out int otherCrush)
    {
        int a = pair.colliderInstanceID, b = pair.otherColliderInstanceID;
        cc = default; obstacle = -1; otherCrush = -1; swapped = false;
        int ca = FindCollider(a), cb = FindCollider(b);
        if (ca >= 0) { cc = colliders[ca]; otherCrush = cb; }
        else if (cb >= 0) { cc = colliders[cb]; swapped = true; }
        else
        {
            // another collider of a car's body (a skid sphere where a wheel came off): the crush response without offsets,
            // so it does not stop the car rigidly in the middle of the pulse; only against a known obstacle
            int sa = FindCarByBody(pair.bodyInstanceID), sb = FindCarByBody(pair.otherBodyInstanceID);
            if (sa >= 0 && sb < 0) cc = new CrushCollider { Id = a, Car = sa, Box = -1, Region = -1 };
            else if (sb >= 0 && sa < 0) { cc = new CrushCollider { Id = b, Car = sb, Box = -1, Region = -1 }; swapped = true; }
            else return false;
            int other = swapped ? a : b;
            for (int i = 0; i < obstacleCount; i++) if (obstacles[i].Id == other) { obstacle = i; break; }
            return obstacle >= 0;
        }
        int otherId = swapped ? a : b;
        if (otherCrush >= 0)
        {
            if (colliders[otherCrush].Car == cc.Car) return false;
            return true;
        }
        for (int i = 0; i < obstacleCount; i++) if (obstacles[i].Id == otherId) { obstacle = i; break; }
        if (obstacle < 0)
        {
            // unknown: only the crush offset applies, as a rigid contact
            return math.abs(cc.OffFront) + math.abs(cc.OffRear) + math.abs(cc.OffLeft) + math.abs(cc.OffRight) + math.abs(cc.OffRoof) > 0.001f;
        }
        return true;
    }

    private static int FindCarByBody(int bodyId)
    {
        if (bodyId == 0) return -1;
        for (int s = 0; s < MaxCars; s++) if (cars[s].Used && cars[s].BodyId == bodyId) return s;
        return -1;
    }

    private static int FindCollider(int id)
    {
        for (int i = 0; i < colliderCount; i++) if (colliders[i].Id == id) return i;
        return -1;
    }

    /// <summary>Contact class from the collider's region, or from the contact's car-space point and normal.</summary>
    private static int Classify(in CarSlot car, int region, float3 point, float3 normal)
    {
        float3 d = point - car.Pos;
        float x = math.dot(d, car.Right), y = math.dot(d, car.Up), z = math.dot(d, car.Fwd);
        float nx = math.abs(math.dot(normal, car.Right)), ny = math.abs(math.dot(normal, car.Up)), nz = math.abs(math.dot(normal, car.Fwd));
        // the road or a kerb under a box (the outer boxes reach 0.38 m out): not a crush
        if (ny > 0.7f && y < car.RoofY) return -1;
        switch (region)
        {
            case (int)TestDriveRegion.NoseLeft: case (int)TestDriveRegion.NoseRight: return CFront;
            case (int)TestDriveRegion.TailLeft: case (int)TestDriveRegion.TailRight: return CRear;
            case (int)TestDriveRegion.Roof: return CRoof;
        }
        if (region == (int)TestDriveRegion.Cabin)
        {
            if (ny > nx && ny > nz) return y > car.RoofY ? CRoof : -1;
            if (nz > nx) return z > 0f ? CFront : CRear;
            return x < 0f ? CSideLeft : CSideRight;
        }
        if (ny > nx && ny > nz) return y > car.RoofY ? CRoof : -1;
        if (nz >= nx) return z > 0f ? CFront : CRear;
        return x < 0f ? CSideLeft : CSideRight;
    }
}
