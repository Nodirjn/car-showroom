using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The drivable car: a rigid body on four wheel colliders with an engine (torque curve, automatic gearbox, rev limiter)
/// or an electric motor, brakes, anti-roll bars and air drag. The wheel colliders carry only the suspension and the
/// ground contact: the tyres, wheel spin, differentials, ABS and traction control are <see cref="TestDriveTyreModel"/>
/// (parameters per car in <see cref="TestDriveHandlingProfile"/>), the driver aids and the driving modes
/// (Comfort, Sport, Drift) are <see cref="TestDriveHandlingAssist"/>. It also moves the
/// visible wheels, the steering wheel and the driver's door. Built by <see cref="TestDriveCarBuilder"/>.
/// Damage comes from the car's crash lattice (<see cref="TestDriveLattice"/>, after each published step): the six crush
/// colliders (<see cref="CrushBoxes"/>) move their outer faces in with the crushed structure, the engine health and the
/// coolant leak follow the radiator, the engine mounts and the firewall, and the wheels take the hubs' toe (physics at
/// most 7 deg, shown up to 20), camber (up to 12) and setback (up to 0.15 m); a broken suspension arm softens the corner
/// and all its arms broken take the wheel off (the corner then scrapes on a 0.12 m sphere). <see cref="SetCrush"/> and
/// <see cref="DamageWheel"/> remain for tools. The car always stays drivable, and <see cref="Repair"/> restores it
/// without a launch (the rest-size colliders are pushed clear of what they would overlap first).
/// </summary>
[DisallowMultipleComponent]
public sealed class TestDriveVehicle : MonoBehaviour
{
    public enum Selector { P, R, N, D }

    public sealed class WheelState
    {
        public WheelCollider collider;
        public TestDriveWheelRig.Wheel rig;
        public bool front, left, driven;
        public float spinAngle;
        public float baseSideStiffness;
        // Damage (DamageWheel), all back to rest on Repair.
        public float toe;            // degrees added to the road-wheel angle (positive turns right), at most 7
        public float camber;         // degrees, visual only
        public float frictionScale = 1f;
        public bool broken;
        public float baseDamping, baseRadius;
        public JointSpring baseSpring;
        /// <summary>A repair eases a broken corner's spring and radius back (restoreFrom*), so the car does not hop.</summary>
        public bool restoring;
        public float restoreFromRadius;
        public JointSpring restoreFromSpring;
        // Structure (the crash lattice's wheel geometry), all back to rest on Repair.
        /// <summary>Visual toe (deg, up to 20): the road wheel shows it, the physics steers with <see cref="toe"/>.</summary>
        public float visualToe;
        /// <summary>How far the hub was pushed back (m, at most 0.15): the wheel collider and the visual hub move with it.</summary>
        public float setback;
        /// <summary>Every suspension arm of this hub broke: the wheel came off and the corner rests on a skid sphere.</summary>
        public bool off;
        public Vector3 restLocalPosition;
        public float manualToe, manualCamber;     // from DamageWheel
        public SphereCollider skid;
        public int armsBroken;
    }

    // ------------------------------------------------------------------ set by the builder
    public TestDriveCarProfile Profile;
    public Rigidbody Body;
    public readonly List<WheelState> Wheels = new List<WheelState>(4);
    public Transform EyeAnchor;
    public Transform HudAnchor;
    public Transform HandlePoint;
    public Transform ExitPoint;
    public Transform DoorHinge;
    public float DoorOpenAngle = 66f;
    public Transform SteeringPivot;
    public float SteeringRadius = 0.18f;
    public float SeatCushion = float.NaN;
    public float HalfWidth = 0.9f, HalfLength = 2.3f, Height = 1.4f;
    public float WheelBase = 2.7f, Track = 1.55f, WheelRadius = 0.32f;
    public float SuspensionDistance = 0.16f;
    public Light[] Headlights = new Light[0];
    public Light CabinLight;
    /// <summary>Car-space positions of the cabin fill light by day (over the console) and at night (at the centre
    /// screen); <see cref="SetCabinDaylight"/> blends between them.</summary>
    public Vector3 CabinDayPosition, CabinScreenPosition;
    /// <summary>Runtime copies of the cabin interior's materials with a flat occlusion term (set by the builder):
    /// <see cref="SetCabinDaylight"/> fades it in at night, when the roof hides the open sky from the trim.</summary>
    public Material[] CabinMaterials = new Material[0];
    public TestDriveAudio Audio;
    public TestDriveTraffic.Mover TrafficMover;
    public TestDriveDriver VisitorBody;
    /// <summary>The car's head-up display, set by the manager; may be null.</summary>
    public TestDriveDashboard Dashboard;
    /// <summary>The core crush collider between the axle lines (<see cref="CrushBoxes"/>[2]).</summary>
    public BoxCollider BodyBox => crushBoxes.Count > 2 ? crushBoxes[2] : null;
    /// <summary>The cabin crush collider, the safety cell above the belt (<see cref="CrushBoxes"/>[5]).</summary>
    public BoxCollider CabinBox => crushBoxes.Count > 5 ? crushBoxes[5] : null;
    /// <summary>The six crush colliders, in <see cref="TestDriveRegion"/> order: NoseLeft, NoseRight, Core, TailLeft,
    /// TailRight, Cabin. Children of the car root with identity transforms, so their centres and sizes are car space.
    /// All have modifiable contacts (the crash pulse).</summary>
    public IReadOnlyList<BoxCollider> CrushBoxes => crushBoxes;
    /// <summary>Height of the window line, car space.</summary>
    public float BeltY;

    // ------------------------------------------------------------------ driver input
    private float acceleratorPedal, brakePedalRaw;   // what the driver presses
    private float throttleInput, brakeInput, steerInput; // what the drivetrain gets (swapped in reverse)
    private float reverseHold;
    private bool handbrakeInput;
    private bool hornInput;

    // ------------------------------------------------------------------ state
    private Selector selector = Selector.P;
    private int gear;
    private float rpm;
    private float shiftTimer;
    private float starterTimer;
    private bool engineRunning;
    private bool limiterCut;
    private float steerAngle;
    private float driverSteer, assistSteer;   // the driver's road-wheel angle and the counter-steer aid's
    private float escThrottle = 1f;           // throttle share the stability control leaves
    private TestDriveTyreModel tyres;
    private TestDriveHandlingAssist.Mode appliedMode;
    private bool modeApplied;
    private float forwardSpeed;
    private float throttleApplied;
    private float maxSlip;
    private float doorT, doorTarget;
    private Quaternion doorClosedRotation = Quaternion.identity;
    private Quaternion steeringRestRotation = Quaternion.identity;
    private bool lightsOn;
    private float shiftFlash;
    private float cabinShade = -1f;
    private static readonly int GltfOcclusionStrength = Shader.PropertyToID("occlusionTexture_strength");
    private static readonly int LitOcclusionStrength = Shader.PropertyToID("_OcclusionStrength");

    // ------------------------------------------------------------------ steering wheel held by the hands (VR)
    private bool wheelHeld;
    private float heldDeg;
    private float wheelAngleApplied;

    // ------------------------------------------------------------------ damage
    private float crushFront, crushRear, crushLeft, crushRight;
    private bool restCaptured;
    private bool damageToastShown, powerToastShown;
    private readonly List<BoxCollider> crushBoxes = new List<BoxCollider>(6);
    private const int BoxCount = 6;
    private readonly Vector3[] boxRestMin = new Vector3[BoxCount], boxRestMax = new Vector3[BoxCount];
    private readonly Vector3[] boxMin = new Vector3[BoxCount], boxMax = new Vector3[BoxCount];
    private readonly Vector3[] growFromMin = new Vector3[BoxCount], growFromMax = new Vector3[BoxCount];
    private float growT = -1f;
    /// <summary>Repair: 0..1 while broken corners' springs and radii ease back to their base values (WheelRestoreSeconds).</summary>
    private float wheelRestoreT = -1f;
    private const float WheelRestoreSeconds = 0.8f;
    /// <summary>After a repair on a dynamic body, whatever the restored shape still touches is left at a walking pace
    /// (RepairDepenetration m/s) for RepairSettleSeconds instead of the solver's default, so nothing launches the car;
    /// the body's own value is put back after.</summary>
    private const float RepairDepenetration = 0.1f, RepairSettleSeconds = 1f;
    private float repairSettleUntil = -1f, savedDepenetration = -1f;
    private const float GrowSeconds = 1f, BoxEpsilon = 0.001f;
    private TestDriveLattice lattice;
    private Action<TestDriveLattice> steppedHandler;
    private float manualHealth = 1f, structureHealth = 1f;
    private bool coolantHitSent;
    private static readonly RaycastHit[] castHits = new RaycastHit[24];

    public Selector CurrentSelector => selector;
    public int Gear => gear;
    public float Rpm => rpm;
    public float SpeedKmh => Mathf.Abs(forwardSpeed) * 3.6f;
    public float ForwardSpeed => forwardSpeed;
    public bool EngineRunning => engineRunning;
    public bool EngineStarting => starterTimer > 0f;
    public float Throttle => throttleApplied;
    public float BrakePedal => brakeInput;
    /// <summary>Selector letter alone (P, R, N or D), for the instrument cluster.</summary>
    public string SelectorLetter => selector.ToString();
    public bool Handbrake => handbrakeInput || selector == Selector.P;
    public float SteerAngle => steerAngle;
    public bool LightsOn => lightsOn;
    public float MaxSlip => maxSlip;
    /// <summary>The tyres (forces, slips, wheel spin, contacts); null before <see cref="Initialise"/>.</summary>
    public TestDriveTyreModel Tyres => tyres;
    /// <summary>Angle (deg) of the travel to the nose, positive when the car moves to the right of its nose.</summary>
    public float DriftAngle => tyres != null ? tyres.DriftAngle : 0f;
    /// <summary>Yaw rate (deg/s, positive turning right).</summary>
    public float YawRateDeg => tyres != null ? tyres.YawRate * Mathf.Rad2Deg : 0f;
    /// <summary>0..1 tyre squeal (the hardest sliding tyre).</summary>
    public float TyreSqueal => tyres != null ? tyres.Squeal : 0f;
    /// <summary>The road-wheel angle the driver asks for (deg), without the counter-steer aid.</summary>
    public float DriverSteerAngle => driverSteer;
    /// <summary>The driving mode the car runs in now.</summary>
    public TestDriveHandlingAssist.Mode HandlingMode => modeApplied ? appliedMode : TestDriveHandlingAssist.Current;
    /// <summary>Degrees about the steering pivot's local +Z: exactly the turn LateUpdate applies to the wheel.</summary>
    public float SteeringWheelAngle => wheelAngleApplied;
    /// <summary>True while the visitor's hands hold the steering wheel (VR); the stick then does not steer.</summary>
    public bool WheelHeld => wheelHeld;
    /// <summary>1 for a healthy engine: 1 - 0.35 x the radiator crush (5 to 20 cm) - 0.40 when an engine mount broke
    /// - 0.25 x the firewall intrusion (0 to 10 cm), from the crash lattice; <see cref="SetCrush"/> can only lower it.</summary>
    public float EngineHealth { get; private set; } = 1f;
    /// <summary>0..1 coolant leak: the radiator pushed in by 5 to 20 cm. Rises once, back to 0 on <see cref="Repair"/>.</summary>
    public float CoolantLeak01 { get; private set; }
    /// <summary>Share of the full drive torque the damaged engine still gives.</summary>
    public float PowerFactor { get; private set; } = 1f;
    /// <summary>True once anything is damaged, until <see cref="Repair"/>.</summary>
    public bool Damaged { get; private set; }
    /// <summary>Limp mode: the damaged petrol engine holds the car to 45 km/h.</summary>
    public bool LimpMode => !Profile.IsElectric && EngineHealth < 0.25f;
    /// <summary>Raised by <see cref="Repair"/> after the vehicle's own state is restored; listeners reset meshes,
    /// parts, glass and effects.</summary>
    public event Action<TestDriveVehicle> Repairing;
    public bool DoorOpen => doorT > 0.98f;
    public bool DoorClosed => doorT < 0.02f && doorTarget <= 0f;
    public float DoorAmount => doorT;
    public bool ShiftedRecently => shiftFlash > 0f;

    public string GearLabel
    {
        get
        {
            switch (selector)
            {
                case Selector.P: return "P";
                case Selector.R: return "R";
                case Selector.N: return "N";
                default: return Profile != null && !Profile.IsElectric ? "D" + (gear + 1) : "D";
            }
        }
    }

    private void Awake()
    {
        if (DoorHinge != null) doorClosedRotation = DoorHinge.localRotation;
        if (SteeringPivot != null) steeringRestRotation = SteeringPivot.localRotation;
    }

    /// <summary>Called by the builder once every reference is set.</summary>
    public void Initialise()
    {
        if (DoorHinge != null) doorClosedRotation = DoorHinge.localRotation;
        if (SteeringPivot != null) steeringRestRotation = SteeringPivot.localRotation;
        for (int i = 0; i < Wheels.Count; i++)
        {
            WheelState w = Wheels[i];
            w.baseDamping = w.collider.wheelDampingRate;
            w.baseRadius = w.collider.radius;
            w.baseSpring = w.collider.suspensionSpring;
            w.restLocalPosition = w.collider.transform.localPosition;
            // The colliders keep the suspension and the contact; the tyre forces are TestDriveTyreModel's.
            WheelFrictionCurve forwardCurve = w.collider.forwardFriction;
            forwardCurve.stiffness = 0f;
            w.collider.forwardFriction = forwardCurve;
            WheelFrictionCurve sideCurve = w.collider.sidewaysFriction;
            sideCurve.stiffness = 0f;
            w.collider.sidewaysFriction = sideCurve;
            w.baseSideStiffness = 0f;
            w.collider.motorTorque = 0f;
            w.collider.brakeTorque = 0f;
        }
        tyres = new TestDriveTyreModel(this, TestDriveHandlingProfile.For(Profile));
        modeApplied = false;
        ApplyHandlingMode();
        CaptureColliderRest();
        AttachLattice();
        // Tyre marks, smoke, squeal level, slip rumble and the mode key.
        if (GetComponent<TestDriveSkidMarks>() == null) gameObject.AddComponent<TestDriveSkidMarks>();
        if (GetComponent<TestDriveTyreFx>() == null) gameObject.AddComponent<TestDriveTyreFx>();
    }

    /// <summary>Takes up the mode set with <see cref="TestDriveHandlingAssist.SetMode"/> (checked every physics step).</summary>
    private void ApplyHandlingMode()
    {
        TestDriveHandlingAssist.Mode mode = TestDriveHandlingAssist.Current;
        if (modeApplied && mode == appliedMode) return;
        appliedMode = mode;
        modeApplied = true;
        if (tyres != null) tyres.Assist = TestDriveHandlingAssist.For(mode);
    }

    private void CaptureColliderRest()
    {
        for (int i = 0; i < crushBoxes.Count && i < BoxCount; i++)
        {
            BoxCollider b = crushBoxes[i];
            if (b == null) continue;
            boxRestMin[i] = boxMin[i] = b.center - b.size * 0.5f;
            boxRestMax[i] = boxMax[i] = b.center + b.size * 0.5f;
        }
        restCaptured = true;
    }

    /// <summary>The builder's six crush colliders (NoseLeft, NoseRight, Core, TailLeft, TailRight, Cabin).</summary>
    public void SetCrushBoxes(BoxCollider noseLeft, BoxCollider noseRight, BoxCollider core, BoxCollider tailLeft, BoxCollider tailRight, BoxCollider cabin)
    {
        crushBoxes.Clear();
        crushBoxes.Add(noseLeft);
        crushBoxes.Add(noseRight);
        crushBoxes.Add(core);
        crushBoxes.Add(tailLeft);
        crushBoxes.Add(tailRight);
        crushBoxes.Add(cabin);
        CaptureColliderRest();
    }

    /// <summary>The region a crush collider stands for (<see cref="TestDriveRegion.Core"/> for any other collider).</summary>
    public TestDriveRegion RegionOf(Collider c)
    {
        for (int i = 0; i < crushBoxes.Count; i++)
            if (crushBoxes[i] == c) return (TestDriveRegion)i;
        return TestDriveRegion.Core;
    }

    /// <summary>True for the car's own colliders: crush boxes, wheel colliders, skid spheres and anything else on its body
    /// (not a part that came off).</summary>
    public bool IsOwnCollider(Collider c)
    {
        if (c == null) return false;
        if (Body != null && c.attachedRigidbody == Body) return true;
        return c.transform.IsChildOf(transform);
    }

    private void AttachLattice()
    {
        TestDriveLattice l = TestDriveLattice.Of(transform);
        if (l == lattice) return;
        if (lattice != null && steppedHandler != null) lattice.Stepped -= steppedHandler;
        lattice = l;
        if (lattice == null) return;
        if (steppedHandler == null) steppedHandler = OnLatticeStepped;
        lattice.Stepped += steppedHandler;
        FindHubNodes();
    }

    // The hub triangles in the lattice: the hub node at the wheel centre, the upper joint 0.25 m up and 0.10 m inboard,
    // the lower joint 0.10 m down and 0.15 m inboard (TestDriveLattice.BuildHubs), found once by their rest positions.
    private readonly int[] upperNodes = { -1, -1, -1, -1 }, lowerNodes = { -1, -1, -1, -1 };

    private void FindHubNodes()
    {
        for (int k = 0; k < 4; k++) upperNodes[k] = lowerNodes[k] = -1;
        if (lattice == null || !lattice.Ready || !lattice.RestNodes.IsCreated) return;
        Unity.Collections.NativeArray<Unity.Mathematics.float3> rest = lattice.RestNodes;
        for (int i = 0; i < Wheels.Count; i++)
        {
            WheelState w = Wheels[i];
            int wi = (w.front ? 0 : 2) + (w.left ? 0 : 1);
            Vector3 hub = w.rig != null ? w.rig.hub : new Vector3((w.left ? -1f : 1f) * Track * 0.5f, WheelRadius, w.restLocalPosition.z);
            float inboard = hub.x < 0f ? 1f : -1f;
            upperNodes[wi] = NearestNode(rest, hub + new Vector3(0.10f * inboard, 0.25f, 0f));
            lowerNodes[wi] = NearestNode(rest, hub + new Vector3(0.15f * inboard, -0.10f, 0f));
        }
    }

    private static int NearestNode(Unity.Collections.NativeArray<Unity.Mathematics.float3> rest, Vector3 p)
    {
        int best = -1;
        float bestD = 0.003f * 0.003f;
        for (int i = 0; i < rest.Length; i++)
        {
            Unity.Mathematics.float3 r = rest[i];
            float d = (new Vector3(r.x, r.y, r.z) - p).sqrMagnitude;
            if (d < bestD) { bestD = d; best = i; }
        }
        return best;
    }

    /// <summary>Toe per metre of knuckle setback: the tie rod holds the steering arm while the knuckle is pushed back,
    /// so the wheel toes out (a front-left wheel pushed back 0.1 m points 4.5 deg left and the car pulls left).</summary>
    private const float ToePerSetback = 45f;

    /// <summary>
    /// A hub's toe (deg, positive turns right), camber (deg, top outward positive) and setback (m, pushed back) from its
    /// knuckle: the upper and lower joints, which the suspension arms hold. The hub node itself swings freely about the
    /// joint axis in the lattice (there is no tie rod), so its own position and turn are left out: the setback is the
    /// joints' midpoint moving back, the camber the joint axis tilting, and the toe follows the setback through the tie rod.
    /// Falls back to <see cref="TestDriveLattice.WheelGeometry"/>.
    /// </summary>
    private void HubGeometry(TestDriveLattice l, int wi, bool left, out float toe, out float camber, out float setback)
    {
        int u = upperNodes[wi], lo = lowerNodes[wi];
        if (u < 0 || lo < 0 || !l.Nodes.IsCreated)
        {
            l.WheelGeometry(wi, out toe, out camber, out setback);
            return;
        }
        Vector3 u1 = V(l.Nodes[u]), l1 = V(l.Nodes[lo]);
        Vector3 u0 = V(l.RestNodes[u]), l0 = V(l.RestNodes[lo]);
        setback = (u0.z + l0.z - u1.z - l1.z) * 0.5f;
        float outward = left ? -1f : 1f;
        Vector3 k1 = u1 - l1, k0 = u0 - l0;
        float tilt = Mathf.Atan2(k1.x * outward, k1.y) - Mathf.Atan2(k0.x * outward, k0.y);
        // the upper joint moving outward against the lower one tips the wheel's top out (positive)
        camber = tilt * Mathf.Rad2Deg;
        // toe-out as the knuckle goes back: a left wheel turns left (negative), a right wheel right
        toe = (left ? -1f : 1f) * ToePerSetback * setback;
    }

    private static Vector3 V(Unity.Mathematics.float3 f) => new Vector3(f.x, f.y, f.z);


    private void OnDestroy()
    {
        if (lattice != null && steppedHandler != null) lattice.Stepped -= steppedHandler;
    }

    private Action<TestDriveStructureEvent> structureHandler;

    private void OnEnable()
    {
        if (structureHandler == null) structureHandler = OnStructure;
        TestDriveStructureBus.Changed -= structureHandler;
        TestDriveStructureBus.Changed += structureHandler;
        if (TrafficMover != null) TestDriveTraffic.Register(TrafficMover);
        // Finer wheel sub-steps below 5 m/s keep the car from creeping or jittering at a standstill.
        if (Wheels.Count > 0 && Wheels[0].collider != null) Wheels[0].collider.ConfigureVehicleSubsteps(5f, 12, 15);
    }

    private void OnDisable()
    {
        if (structureHandler != null) TestDriveStructureBus.Changed -= structureHandler;
        if (TrafficMover != null) TestDriveTraffic.Unregister(TrafficMover);
        if (savedDepenetration >= 0f && Body != null) Body.maxDepenetrationVelocity = savedDepenetration;
        savedDepenetration = -1f;
    }

    // ------------------------------------------------------------------ commands

    public void SetDriverInput(float throttle, float brake, float steer, bool handbrake, bool horn)
    {
        acceleratorPedal = Mathf.Clamp01(throttle);
        brakePedalRaw = Mathf.Clamp01(brake);
        steerInput = Mathf.Clamp(steer, -1f, 1f);
        handbrakeInput = handbrake;
        hornInput = horn;
    }

    public void ClearDriverInput()
    {
        acceleratorPedal = brakePedalRaw = throttleInput = brakeInput = steerInput = 0f;
        reverseHold = 0f;
        handbrakeInput = hornInput = false;
    }

    /// <summary>Puts the car at rest at a pose (wheels on the ground, engine off, in P).</summary>
    public void Park(Vector3 position, Quaternion rotation)
    {
        Body.isKinematic = true;
        transform.SetPositionAndRotation(position, rotation);
        Body.position = position;
        Body.rotation = rotation;
        Body.isKinematic = false;
        Body.linearVelocity = Vector3.zero;
        Body.angularVelocity = Vector3.zero;
        selector = Selector.P;
        gear = 0;
        rpm = 0f;
        engineRunning = false;
        starterTimer = 0f;
        steerAngle = driverSteer = assistSteer = 0f;
        escThrottle = 1f;
        if (tyres != null) tyres.SyncSpin();
        ClearDriverInput();
        SetDoor(false, true);
        SetLights(false);
        Physics.SyncTransforms();
    }

    /// <summary>Recovery: puts the car at rest at a pose like <see cref="Park"/>, but a running engine keeps running
    /// and the lights stay as they were.</summary>
    public void PlaceOnRoad(Vector3 position, Quaternion rotation)
    {
        bool running = engineRunning || starterTimer > 0f;
        bool lights = lightsOn;
        Park(position, rotation);
        SetLights(lights);
        if (!running) return;
        engineRunning = true;
        rpm = Profile.IsElectric ? 0f : Profile.IdleRpm;
    }

    public void StartEngine()
    {
        if (engineRunning || starterTimer > 0f) return;
        starterTimer = Profile.IsElectric ? 0.35f : 0.95f;
        if (Audio != null) Audio.PlayStart(Profile.IsElectric);
    }

    public void StopEngine()
    {
        engineRunning = false;
        starterTimer = 0f;
        if (Audio != null) Audio.PlayStop(Profile.IsElectric);
    }

    /// <summary>D and R swap only when the car is (nearly) standing; from P or N the first press selects D.</summary>
    public bool ToggleDirection()
    {
        if (Mathf.Abs(forwardSpeed) > 1.5f) return false;
        selector = selector == Selector.D ? Selector.R : Selector.D;
        gear = 0;
        shiftFlash = 0.6f;
        if (Audio != null) Audio.PlayClick();
        return true;
    }

    public void SetSelector(Selector value)
    {
        if (selector == value) return;
        selector = value;
        gear = 0;
        shiftFlash = 0.6f;
        if (Audio != null) Audio.PlayClick();
    }

    public void SetDoor(bool open, bool instant = false)
    {
        float target = open ? 1f : 0f;
        if (DoorHinge == null)
        {
            doorT = doorTarget = target;
            return;
        }
        if (!instant && !Mathf.Approximately(target, doorTarget) && Audio != null)
        {
            if (open) Audio.PlayDoorOpen();
            else Audio.PlayDoorCloseSoon(0.75f);
        }
        doorTarget = target;
        if (instant)
        {
            doorT = target;
            ApplyDoor();
        }
    }

    public void ToggleLights() => SetLights(!lightsOn);

    public void SetLights(bool on)
    {
        lightsOn = on;
        Light[] lights = Headlights;
        if (lights == null) return;
        for (int i = 0; i < lights.Length; i++)
            if (lights[i] != null) lights[i].enabled = on;
    }

    /// <summary>
    /// The cabin for the time of day (1 day, 0 night). By day the fill light stands in for light bounced in through the
    /// glass; at night it moves down to the centre screen and becomes its dim, cool glow, and the trim keeps only a
    /// share of the sky's ambient light, so the pale trim and the A-pillars no longer shine.
    /// </summary>
    public void SetCabinDaylight(float daylight)
    {
        float d = Mathf.Clamp01(daylight);
        TestDriveCarMirrors.SetDaylight(d);
        // The trim loses the open sky's ambient light and reflections as night falls (see the builder's cabin shade).
        float shade = 1f - d;
        if (Mathf.Abs(shade - cabinShade) > 0.004f || (shade == 0f && cabinShade != 0f))
        {
            cabinShade = shade;
            Material[] materials = CabinMaterials;
            for (int i = 0; materials != null && i < materials.Length; i++)
            {
                if (materials[i] == null) continue;
                materials[i].SetFloat(GltfOcclusionStrength, shade);
                materials[i].SetFloat(LitOcclusionStrength, shade);
            }
        }
        if (CabinLight == null) return;
        Transform t = CabinLight.transform;
        Vector3 position = Vector3.Lerp(CabinScreenPosition, CabinDayPosition, d);
        if ((t.localPosition - position).sqrMagnitude > 1e-8f) t.localPosition = position;
        CabinLight.color = Color.Lerp(new Color(0.75f, 0.85f, 1f), new Color(1f, 0.95f, 0.9f), d);
        CabinLight.intensity = Mathf.Lerp(0.07f, 0.7f, d);
        CabinLight.range = Mathf.Lerp(1.1f, 1.9f, d);
    }

    // ------------------------------------------------------------------ steering wheel in the hands

    /// <summary>The hands hold the steering wheel at <paramref name="degrees"/> (about the pivot's local +Z, the same
    /// convention as <see cref="SteeringWheelAngle"/>); the road wheels follow and the stick is ignored.</summary>
    public void HoldSteeringWheel(float degrees)
    {
        wheelHeld = true;
        heldDeg = float.IsNaN(degrees) ? 0f : degrees;
    }

    public void ReleaseSteeringWheel()
    {
        wheelHeld = false;
    }

    // ------------------------------------------------------------------ damage and repair

    /// <summary>
    /// Accumulated crush in metres at the front, rear, left and right. With a crash lattice the colliders and the engine
    /// follow the structure (<see cref="OnLatticeStepped"/>); a call here can then only lower the engine health (the old
    /// rule, 0.18 to 0.6 m of front crush). Without a lattice the crush colliders shrink too (front up to 0.25 m, rear
    /// 0.2 m, sides 0.06 m), written only when a face moves by more than 1 mm; the cabin collider never changes.
    /// </summary>
    public void SetCrush(float front, float rear, float left, float right)
    {
        crushFront = Mathf.Max(crushFront, Mathf.Max(0f, front));
        crushRear = Mathf.Max(crushRear, Mathf.Max(0f, rear));
        crushLeft = Mathf.Max(crushLeft, Mathf.Max(0f, left));
        crushRight = Mathf.Max(crushRight, Mathf.Max(0f, right));
        if (!restCaptured) CaptureColliderRest();
        if ((lattice == null || !lattice.Ready) && crushBoxes.Count == BoxCount)
        {
            float cf = Mathf.Min(crushFront, 0.25f), cr = Mathf.Min(crushRear, 0.2f);
            float cl = Mathf.Min(crushLeft, 0.06f), cRight = Mathf.Min(crushRight, 0.06f);
            for (int i = 0; i < BoxCount - 1; i++)
            {
                Vector3 mn = boxRestMin[i], mx = boxRestMax[i];
                if (i <= 1) mx.z -= cf;
                if (i == 3 || i == 4) mn.z += cr;
                if (i == 0 || i == 2 || i == 3) mn.x += cl;
                if (i == 1 || i == 2 || i == 4) mx.x -= cRight;
                LimitBox(ref mn, ref mx);
                WriteBox(i, mn, mx);
            }
        }
        manualHealth = Mathf.Min(manualHealth, 1f - Mathf.Clamp01((crushFront - 0.18f) / 0.42f));
        UpdateEngine();
        if (crushFront > 0.04f || crushRear > 0.04f || crushLeft > 0.025f || crushRight > 0.025f) MarkDamaged();
    }

    /// <summary>The engine health from the structure and any manual crush; the power it leaves; the toasts.</summary>
    private void UpdateEngine()
    {
        EngineHealth = Mathf.Min(structureHealth, manualHealth);
        if (Profile != null && Profile.IsElectric)
        {
            PowerFactor = EngineHealth < 0.5f ? 0.6f : 1f;
            if (PowerFactor < 1f && !powerToastShown)
            {
                powerToastShown = true;
                if (Dashboard != null) Dashboard.Toast("Reduced power", 3f);
            }
        }
        else
        {
            PowerFactor = Mathf.Lerp(0.35f, 1f, EngineHealth);
            if (EngineHealth < 0.25f && !powerToastShown)
            {
                powerToastShown = true;
                if (Dashboard != null) Dashboard.Toast("Engine damaged: limp mode", 3f);
            }
        }
    }

    /// <summary>A box never thinner than 5 cm on any axis (its far faces stay where they are).</summary>
    private static void LimitBox(ref Vector3 mn, ref Vector3 mx)
    {
        for (int a = 0; a < 3; a++)
            if (mx[a] - mn[a] < 0.05f)
            {
                float c = (mx[a] + mn[a]) * 0.5f;
                mn[a] = c - 0.025f;
                mx[a] = c + 0.025f;
            }
    }

    /// <summary>Sets crush box i to the car-space span when any face moved by more than 1 mm.</summary>
    private void WriteBox(int i, Vector3 mn, Vector3 mx)
    {
        BoxCollider b = i < crushBoxes.Count ? crushBoxes[i] : null;
        if (b == null) return;
        Vector3 dMin = mn - boxMin[i], dMax = mx - boxMax[i];
        if (Mathf.Abs(dMin.x) <= BoxEpsilon && Mathf.Abs(dMin.y) <= BoxEpsilon && Mathf.Abs(dMin.z) <= BoxEpsilon &&
            Mathf.Abs(dMax.x) <= BoxEpsilon && Mathf.Abs(dMax.y) <= BoxEpsilon && Mathf.Abs(dMax.z) <= BoxEpsilon) return;
        boxMin[i] = mn;
        boxMax[i] = mx;
        b.center = (mn + mx) * 0.5f;
        b.size = mx - mn;
    }

    // ------------------------------------------------------------------ structure (the crash lattice)

    /// <summary>
    /// After each published lattice step: the crush colliders' outer faces move in with the crushed shape (never out while
    /// driving, the floor never up), the engine health and the coolant leak follow the radiator, the mounts and the
    /// firewall, and the wheels take the hubs' toe, camber and setback (an arm that broke softens the corner; all its arms
    /// broken and the wheel comes off). No allocation.
    /// </summary>
    private void OnLatticeStepped(TestDriveLattice l)
    {
        if (l == null || !l.Ready) return;
        // Only a solving lattice (a crash) does damage; while it eases back after a repair, the wheels just follow it.
        bool solving = l.Active;
        if (solving && growT < 0f && crushBoxes.Count == BoxCount) FollowStructure(l);
        if (solving) StructureEngine(l);
        StructureWheels(l, solving);
    }

    private void FollowStructure(TestDriveLattice l)
    {
        // inward movement of each region's outer faces since rest
        for (int i = 0; i < BoxCount; i++)
        {
            Vector3 mn = boxMin[i], mx = boxMax[i];
            Vector3 rmn = boxRestMin[i], rmx = boxRestMax[i];
            if (i == 5)
            {
                Bounds roof0 = l.RestRegionBounds(TestDriveRegion.Roof), roof = l.RegionBounds(TestDriveRegion.Roof);
                Bounds cab0 = l.RestRegionBounds(TestDriveRegion.Cabin), cab = l.RegionBounds(TestDriveRegion.Cabin);
                mx.y = Mathf.Min(mx.y, rmx.y - Mathf.Max(0f, roof0.max.y - roof.max.y));
                mn.x = Mathf.Max(mn.x, rmn.x + Mathf.Max(0f, cab.min.x - cab0.min.x));
                mx.x = Mathf.Min(mx.x, rmx.x - Mathf.Max(0f, cab0.max.x - cab.max.x));
            }
            else
            {
                var region = (TestDriveRegion)i;
                Bounds r0 = l.RestRegionBounds(region), r = l.RegionBounds(region);
                float inLeft = Mathf.Max(0f, r.min.x - r0.min.x), inRight = Mathf.Max(0f, r0.max.x - r.max.x);
                float inFront = Mathf.Max(0f, r0.max.z - r.max.z), inRear = Mathf.Max(0f, r.min.z - r0.min.z);
                switch (i)
                {
                    case 0: mx.z = Mathf.Min(mx.z, rmx.z - inFront); mn.x = Mathf.Max(mn.x, rmn.x + inLeft); break;
                    case 1: mx.z = Mathf.Min(mx.z, rmx.z - inFront); mx.x = Mathf.Min(mx.x, rmx.x - inRight); break;
                    case 2: mn.x = Mathf.Max(mn.x, rmn.x + inLeft); mx.x = Mathf.Min(mx.x, rmx.x - inRight); break;
                    case 3: mn.z = Mathf.Max(mn.z, rmn.z + inRear); mn.x = Mathf.Max(mn.x, rmn.x + inLeft); break;
                    case 4: mn.z = Mathf.Max(mn.z, rmn.z + inRear); mx.x = Mathf.Min(mx.x, rmx.x - inRight); break;
                }
            }
            // the floor never rises, and nothing grows while driving
            mn.y = rmn.y;
            LimitBox(ref mn, ref mx);
            WriteBox(i, mn, mx);
        }
        float front = Mathf.Max(l.Crush(TestDriveRegion.NoseLeft), l.Crush(TestDriveRegion.NoseRight));
        float rear = Mathf.Max(l.Crush(TestDriveRegion.TailLeft), l.Crush(TestDriveRegion.TailRight));
        crushFront = Mathf.Max(crushFront, front);
        crushRear = Mathf.Max(crushRear, rear);
        Bounds core0 = l.RestRegionBounds(TestDriveRegion.Core), core = l.RegionBounds(TestDriveRegion.Core);
        crushLeft = Mathf.Max(crushLeft, core.min.x - core0.min.x);
        crushRight = Mathf.Max(crushRight, core0.max.x - core.max.x);
        if (crushFront > 0.04f || crushRear > 0.04f || crushLeft > 0.025f || crushRight > 0.025f) MarkDamaged();
    }

    private void StructureEngine(TestDriveLattice l)
    {
        float radiator = l.Intrusion("Radiator"), firewall = l.Intrusion("Firewall");
        bool mount = l.Broken(TestDriveMember.EngineMount, 0) || l.Broken(TestDriveMember.EngineMount, 1) || l.Broken(TestDriveMember.EngineMount, 2);
        float leak = Mathf.Clamp01((radiator - 0.05f) / 0.15f);
        float health = 1f - 0.35f * leak - (mount ? 0.40f : 0f) - 0.25f * Mathf.Clamp01(firewall / 0.10f);
        // plastic: the health only falls until the repair
        if (health < structureHealth - 1e-4f)
        {
            structureHealth = Mathf.Max(0f, health);
            UpdateEngine();
            MarkDamaged();
        }
        if (leak > CoolantLeak01)
        {
            CoolantLeak01 = leak;
            if (!coolantHitSent)
            {
                coolantHitSent = true;
                TestDriveCrashFx fx = GetComponent<TestDriveCrashFx>();
                if (fx != null) fx.CoolantHit(leak);
            }
        }
    }

    private void StructureWheels(TestDriveLattice l, bool solving)
    {
        for (int i = 0; i < Wheels.Count; i++)
        {
            WheelState w = Wheels[i];
            if (w.collider == null) continue;
            int wi = (w.front ? 0 : 2) + (w.left ? 0 : 1);
            HubGeometry(l, wi, w.left, out float toe, out float camber, out float setback);
            if (!float.IsFinite(toe) || !float.IsFinite(camber) || !float.IsFinite(setback)) continue;
            bool arm = l.Broken(TestDriveMember.SuspensionArm, wi);
            // the physics steers with at most 7 deg so the car stays drivable; the road wheel shows up to 20
            float total = toe + w.manualToe;
            w.toe = Mathf.Clamp(total, -7f, 7f);
            w.visualToe = Mathf.Clamp(total, -20f, 20f);
            w.camber = Mathf.Clamp(camber + w.manualCamber, -12f, 12f);
            // The 1 mm dead band only limits how often the collider moves; a setback under it snaps to 0 and is always
            // written, so the eased repair ends with the collider exactly at rest.
            float back = setback < BoxEpsilon ? 0f : Mathf.Clamp(setback, 0f, 0.15f);
            if (Mathf.Abs(back - w.setback) > BoxEpsilon || (back == 0f && w.setback != 0f))
            {
                w.setback = back;
                w.collider.transform.localPosition = w.restLocalPosition + Vector3.back * back;
            }
            if (!solving) continue;
            float bent = Mathf.Abs(toe) + 0.5f * Mathf.Abs(camber);
            if (bent > 1f)
            {
                // a bent corner scrubs and drags
                w.frictionScale = Mathf.Min(w.frictionScale, Mathf.Max(0.65f, 1f - 0.02f * bent));
                float damping = w.baseDamping + Mathf.Min(0.12f * bent, 4f);
                if (damping > w.collider.wheelDampingRate + 0.01f) w.collider.wheelDampingRate = damping;
                MarkDamaged();
            }
            if (arm && !w.broken) BreakWheel(w);
            if (arm && !w.off && l.Broken(TestDriveMember.SuspensionArm, wi + 4) && w.armsBroken >= 2) WheelOff(w);
        }
    }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
    private bool latticeWasActive;

    /// <summary>One line per impact when the lattice falls asleep (editor and development builds).</summary>
    private void LogStructure()
    {
        var sb = new System.Text.StringBuilder(512);
        sb.Append("[Test Drive] Structure ").Append(Profile != null ? Profile.Key : name).Append(": wheels");
        for (int i = 0; i < Wheels.Count; i++)
        {
            WheelState w = Wheels[i];
            int wi = (w.front ? 0 : 2) + (w.left ? 0 : 1);
            HubGeometry(lattice, wi, w.left, out float toe, out float camber, out float setback);
            lattice.WheelGeometry(wi, out float toeL, out float camberL, out float setbackL);
            sb.Append(' ').Append(w.front ? 'F' : 'R').Append(w.left ? 'L' : 'R').Append(" raw toe ").Append(toe.ToString("0.00"))
              .Append(" camber ").Append(camber.ToString("0.00")).Append(" setback ").Append(setback.ToString("0.000"))
              .Append(" (applied toe ").Append(w.toe.ToString("0.00")).Append(" visual ").Append(w.visualToe.ToString("0.00"))
              .Append(", arms ").Append(w.armsBroken).Append(w.off ? ", off" : "").Append("; lattice toe ").Append(toeL.ToString("0.00"))
              .Append(" camber ").Append(camberL.ToString("0.00")).Append(");");
        }
        sb.Append(" boxes");
        for (int i = 0; i < BoxCount; i++)
            sb.Append(' ').Append((TestDriveRegion)i).Append(" in ").Append((boxRestMax[i] - boxMax[i]).ToString("F3")).Append('/')
              .Append((boxMin[i] - boxRestMin[i]).ToString("F3"));
        sb.Append("; engine ").Append(EngineHealth.ToString("0.00")).Append(" (radiator ").Append(lattice.Intrusion("Radiator").ToString("0.000"))
          .Append(", firewall ").Append(lattice.Intrusion("Firewall").ToString("0.000")).Append(", mounts ")
          .Append(lattice.Broken(TestDriveMember.EngineMount, 0) ? 'x' : '-').Append(lattice.Broken(TestDriveMember.EngineMount, 1) ? 'x' : '-')
          .Append(lattice.Broken(TestDriveMember.EngineMount, 2) ? 'x' : '-').Append("), coolant ").Append(CoolantLeak01.ToString("0.00"))
          .Append("; bonnet latch ").Append(lattice.Broken(TestDriveMember.BonnetLatch, 0) ? "broken" : "holds")
          .Append(", boot latch ").Append(lattice.Broken(TestDriveMember.BootLatch, 0) ? "broken" : "holds")
          .Append(", driver door latch strain ").Append(lattice.Strain(TestDriveMember.DoorLatch, 0).ToString("0.000"));
        Debug.Log(sb.ToString());
    }
#endif

    /// <summary>A suspension arm broke: the corner goes soft and low and loses grip.</summary>
    private void BreakWheel(WheelState w)
    {
        w.broken = true;
        w.restoring = false;
        JointSpring spring = w.collider.suspensionSpring;
        spring.spring = w.baseSpring.spring * 0.6f;
        w.collider.suspensionSpring = spring;
        w.collider.radius = Mathf.Max(0.1f, w.baseRadius - 0.03f);
        w.frictionScale = Mathf.Min(w.frictionScale, 0.5f);
        w.collider.wheelDampingRate = Mathf.Max(w.collider.wheelDampingRate, w.baseDamping + 3f);
        MarkDamaged();
    }

    /// <summary>
    /// Every arm of the hub broke: the wheel collider is switched off, the visible wheel becomes a 22 kg piece of debris
    /// (<see cref="TestDriveCarParts.ShedWheel"/>, inside the debris cap), and the corner rests on a 0.12 m sphere at the
    /// hub, which scrapes along the road (metal at sill height).
    /// </summary>
    private void WheelOff(WheelState w)
    {
        w.off = true;
        Vector3 hub = (w.rig != null ? w.rig.hub : w.restLocalPosition - Vector3.up * (SuspensionDistance * 0.5f)) + Vector3.back * w.setback;
        w.collider.enabled = false;
        if (w.skid == null)
        {
            var go = new GameObject("Skid Sphere " + (w.front ? "Front " : "Rear ") + (w.left ? "Left" : "Right"));
            go.transform.SetParent(transform, false);
            w.skid = go.AddComponent<SphereCollider>();
            w.skid.radius = 0.12f;
            BoxCollider core = BodyBox;
            if (core != null) w.skid.sharedMaterial = core.sharedMaterial;
        }
        w.skid.transform.localPosition = hub;
        w.skid.enabled = true;
        TestDriveCarParts parts = GetComponent<TestDriveCarParts>();
        if (parts != null && w.rig != null && w.rig.steer != null) parts.ShedWheel(w.rig.steer, w.left);
        if (tyres != null) tyres.SyncSpin();
        MarkDamaged();
    }

    /// <summary>Structure events: counts the broken suspension arms of each hub (an upper and a lower one).</summary>
    private void OnStructure(TestDriveStructureEvent e)
    {
        if (e.Car != transform || !e.Broken || e.Member != TestDriveMember.SuspensionArm) return;
        for (int i = 0; i < Wheels.Count; i++)
        {
            WheelState w = Wheels[i];
            if ((w.front ? 0 : 2) + (w.left ? 0 : 1) == e.Index) w.armsBroken++;
        }
    }

    /// <summary>
    /// A wheel took an impact <paramref name="excess"/> m/s above what it shrugs off. The wheel turns toward the side
    /// it was hit from (<paramref name="sideSign"/>: the sign of the car-space x of the impact direction into the car,
    /// so +1 is a hit from the left), so the car pulls toward the damaged corner; it also leans (visual), loses grip
    /// and drags. Above 11 m/s the corner is broken: soft and low. The car always stays drivable.
    /// </summary>
    public void DamageWheel(int wheelIndex, float excess, float sideSign)
    {
        if (wheelIndex < 0 || wheelIndex >= Wheels.Count || !(excess > 0f)) return;
        WheelState w = Wheels[wheelIndex];
        float e = excess;
        float side = sideSign > 0f ? 1f : sideSign < 0f ? -1f : 0f;
        // A hit from the left (+1) turns the wheel left (a negative road-wheel angle).
        float turn = side * Mathf.Min(0.55f * e, 6f), lean = Mathf.Min(0.5f * e, 6f);
        w.manualToe = Mathf.Clamp(w.manualToe - turn, -7f, 7f);
        w.manualCamber = Mathf.Min(6f, w.manualCamber + lean);
        w.toe = Mathf.Clamp(w.toe - turn, -7f, 7f);
        w.visualToe = Mathf.Clamp(w.visualToe - turn, -20f, 20f);
        w.camber = Mathf.Clamp(w.camber + lean, -12f, 12f);
        w.frictionScale = Mathf.Max(w.broken ? 0.5f : 0.65f, w.frictionScale * (1f - Mathf.Min(0.04f * e, 0.3f)));
        if (w.collider != null)
        {
            w.collider.wheelDampingRate = Mathf.Max(w.collider.wheelDampingRate, w.baseDamping + Mathf.Min(0.35f * e, 4f));
            if (e > 11f && !w.broken)
            {
                w.broken = true;
                w.restoring = false;
                JointSpring spring = w.collider.suspensionSpring;
                spring.spring *= 0.6f;
                w.collider.suspensionSpring = spring;
                w.collider.radius = Mathf.Max(0.1f, w.collider.radius - 0.03f);
                w.frictionScale = Mathf.Max(0.5f, w.frictionScale);
            }
        }
        MarkDamaged();
    }

    private void MarkDamaged()
    {
        Damaged = true;
        if (damageToastShown) return;
        damageToastShown = true;
        if (Dashboard != null)
            Dashboard.Toast(Dashboard.Xr ? "Damaged: hold the left stick to repair" : "Damaged: hold T to repair", 4f);
    }

    /// <summary>
    /// Back to the pristine car: wheels, colliders and engine to their rest values, lamps whole; then
    /// <see cref="Repairing"/> lets the other systems restore meshes, parts, glass and effects.
    /// </summary>
    public void Repair()
    {
        for (int i = 0; i < Wheels.Count; i++)
        {
            WheelState w = Wheels[i];
            w.toe = 0f;
            w.camber = 0f;
            w.visualToe = 0f;
            w.manualToe = w.manualCamber = 0f;
            w.frictionScale = 1f;
            w.broken = false;
            w.off = false;
            w.armsBroken = 0;
            w.setback = 0f;
            if (w.skid != null) w.skid.enabled = false;
            if (w.collider == null) continue;
            w.collider.enabled = true;
            w.collider.transform.localPosition = w.restLocalPosition;
            if (w.baseRadius > 0f)
            {
                w.collider.wheelDampingRate = w.baseDamping;
                JointSpring now = w.collider.suspensionSpring;
                bool differs = w.collider.radius != w.baseRadius || now.spring != w.baseSpring.spring || now.damper != w.baseSpring.damper ||
                               now.targetPosition != w.baseSpring.targetPosition;
                // A softened, lowered corner put back at once lifts the car (a hop of half a metre a second); on a
                // dynamic body it eases back over WheelRestoreSeconds instead (exact at the end).
                if (differs && Body != null && !Body.isKinematic)
                {
                    w.restoring = true;
                    w.restoreFromRadius = w.collider.radius;
                    w.restoreFromSpring = now;
                    wheelRestoreT = 0f;
                }
                else
                {
                    w.restoring = false;
                    w.collider.radius = w.baseRadius;
                    w.collider.suspensionSpring = w.baseSpring;
                }
            }
        }
        if (restCaptured) RestoreBoxes();
        if (Body != null && !Body.isKinematic)
        {
            if (savedDepenetration < 0f) savedDepenetration = Body.maxDepenetrationVelocity;
            Body.maxDepenetrationVelocity = Mathf.Min(savedDepenetration, RepairDepenetration);
            repairSettleUntil = Time.time + RepairSettleSeconds;
        }
        // The tyres' own state: aids and wheel spin back to rolling with the car.
        if (tyres != null) tyres.SyncSpin();
        escThrottle = 1f;
        crushFront = crushRear = crushLeft = crushRight = 0f;
        structureHealth = manualHealth = 1f;
        EngineHealth = 1f;
        PowerFactor = 1f;
        CoolantLeak01 = 0f;
        coolantHitSent = false;
        Damaged = false;
        damageToastShown = powerToastShown = false;
        TestDriveLampState lamps = GetComponent<TestDriveLampState>();
        if (lamps == null) lamps = TestDriveLampState.Of(transform);
        lamps.Clear();

        Action<TestDriveVehicle> handlers = Repairing;
        if (handlers == null) return;
        // One failing listener must not stop the others from restoring their part of the car.
        Delegate[] list = handlers.GetInvocationList();
        for (int i = 0; i < list.Length; i++)
        {
            try { ((Action<TestDriveVehicle>)list[i])(this); }
            catch (Exception ex) { Debug.LogException(ex); }
        }
    }

    /// <summary>
    /// The crush colliders back to their rest size without a launch. On a moving body the regrowing boxes are tested at
    /// the body's pose first: what they would overlap (not the car itself, not debris on layer 26, not triggers) moves the
    /// body back along the regrowing faces' axes plus 1 cm (<see cref="RestPenetration"/>), and the
    /// velocities are zeroed. Then the boxes regrow at once when nothing but the car is in their way, otherwise over 1 s.
    /// </summary>
    private void RestoreBoxes()
    {
        if (crushBoxes.Count != BoxCount) return;
        bool crushed = false;
        for (int i = 0; i < BoxCount; i++)
            if ((boxMin[i] - boxRestMin[i]).sqrMagnitude > 1e-8f || (boxMax[i] - boxRestMax[i]).sqrMagnitude > 1e-8f) crushed = true;
        growT = -1f;
        if (!crushed) return;
        if (Body != null && !Body.isKinematic)
        {
            Vector3 push = Vector3.zero;
            for (int pass = 0; pass < 2; pass++)
            {
                Vector3 more = RestPenetration(Body.position + push, Body.rotation);
                if (more.sqrMagnitude < 1e-8f) break;
                push += more;
            }
            if (push.sqrMagnitude > 1e-8f)
            {
                Vector3 at = Body.position + push;
                Body.position = at;
                transform.position = at;
                Body.linearVelocity = Vector3.zero;
                Body.angularVelocity = Vector3.zero;
                Physics.SyncTransforms();
            }
        }
        if (Body == null || Body.isKinematic || RestPenetration(Body.position, Body.rotation).sqrMagnitude < 1e-6f)
        {
            for (int i = 0; i < BoxCount; i++) WriteBox(i, boxRestMin[i], boxRestMax[i]);
            return;
        }
        // something is still in the way: grow over a second (FixedUpdate), gently pushed by the 1.5 m/s depenetration cap
        for (int i = 0; i < BoxCount; i++)
        {
            growFromMin[i] = boxMin[i];
            growFromMax[i] = boxMax[i];
        }
        growT = 0f;
    }

    /// <summary>
    /// The push that takes the regrowing crush boxes clear of whatever they would overlap at a pose. Each crushed box regrows
    /// along the face its crush moved in most (the nose forward, the tail back, a side out, the roof up); its rest-size box
    /// is swept along that axis from where it would sit with the car backed off by the regrow (the crushed face rests on
    /// the obstacle at most a few centimetres deep), and the car is pushed back along that axis by what the sweep finds in
    /// the way, plus 1 cm. Only along the axis: the shortest way out of a facade band can point up or sideways, and a car
    /// lifted or shoved sideways by a repair drops or slides off afterwards. The box's floor is raised 4 cm for the sweep
    /// (the road and kerbs under it are not the obstacle); boxes on the same axis share the push (the larger one).
    /// </summary>
    private Vector3 RestPenetration(Vector3 position, Quaternion rotation)
    {
        Vector3 push = Vector3.zero;
        for (int a = 0; a < 3; a++)
        for (int sgn = -1; sgn <= 1; sgn += 2)
        {
            float need = 0f;
            for (int i = 0; i < BoxCount; i++)
            {
                if (crushBoxes[i] == null) continue;
                int axisIndex = -1;
                float most = 0f, sign = 0f;
                for (int b = 0; b < 3; b++)
                {
                    float outMax = boxRestMax[i][b] - boxMax[i][b], outMin = boxMin[i][b] - boxRestMin[i][b];
                    if (outMax > most) { most = outMax; axisIndex = b; sign = 1f; }
                    if (outMin > most) { most = outMin; axisIndex = b; sign = -1f; }
                }
                if (axisIndex != a || (int)sign != sgn || most < 1e-4f) continue;
                Vector3 mn = boxRestMin[i], mx = boxRestMax[i];
                if (a != 1) mn.y = Mathf.Min(mx.y - 0.05f, mn.y + 0.04f);
                Vector3 half = (mx - mn) * 0.5f, centre = (mx + mn) * 0.5f;
                var grow = Vector3.zero;
                grow[a] = sign;
                Vector3 outward = rotation * grow;
                float back = most + 0.05f;
                Vector3 start = position + rotation * centre - outward * back;
                int n = Physics.BoxCastNonAlloc(start, half, outward, castHits, rotation, back, ~(1 << TestDriveCarParts.DebrisLayer), QueryTriggerInteraction.Ignore);
                for (int k = 0; k < n; k++)
                {
                    Collider other = castHits[k].collider;
                    // an overlap at the start (distance 0) was there before the crush: not this regrow's
                    if (other == null || IsOwnCollider(other) || castHits[k].distance <= 0f) continue;
                    need = Mathf.Max(need, back - castHits[k].distance + 0.01f);
                }
            }
            if (need > 0f)
            {
                var axis = Vector3.zero;
                axis[a] = sgn;
                push -= rotation * axis * need;
            }
        }
        return push;
    }

    /// <summary>Crush boxes growing back after a repair against an obstacle (1 s).</summary>
    private void Regrow(float dt)
    {
        if (growT < 0f) return;
        growT = Mathf.Min(1f, growT + dt / GrowSeconds);
        float k = Mathf.SmoothStep(0f, 1f, growT);
        for (int i = 0; i < BoxCount; i++)
            WriteBox(i, Vector3.Lerp(growFromMin[i], boxRestMin[i], k), Vector3.Lerp(growFromMax[i], boxRestMax[i], k));
        if (growT >= 1f)
        {
            for (int i = 0; i < BoxCount; i++) WriteBox(i, boxRestMin[i], boxRestMax[i]);
            growT = -1f;
        }
    }

    /// <summary>Broken corners easing back after a repair: spring, damper and radius from their broken values to the base.</summary>
    private void RestoreWheels(float dt)
    {
        wheelRestoreT = Mathf.Min(1f, wheelRestoreT + dt / WheelRestoreSeconds);
        float k = Mathf.SmoothStep(0f, 1f, wheelRestoreT);
        bool done = wheelRestoreT >= 1f;
        for (int i = 0; i < Wheels.Count; i++)
        {
            WheelState w = Wheels[i];
            if (!w.restoring || w.collider == null) continue;
            if (done)
            {
                w.collider.radius = w.baseRadius;
                w.collider.suspensionSpring = w.baseSpring;
                w.restoring = false;
                continue;
            }
            w.collider.radius = Mathf.Lerp(w.restoreFromRadius, w.baseRadius, k);
            JointSpring spring = w.baseSpring;
            spring.spring = Mathf.Lerp(w.restoreFromSpring.spring, w.baseSpring.spring, k);
            spring.damper = Mathf.Lerp(w.restoreFromSpring.damper, w.baseSpring.damper, k);
            spring.targetPosition = Mathf.Lerp(w.restoreFromSpring.targetPosition, w.baseSpring.targetPosition, k);
            w.collider.suspensionSpring = spring;
        }
        if (done) wheelRestoreT = -1f;
    }

    // ------------------------------------------------------------------ simulation

    private void FixedUpdate()
    {
        long probe = TestDriveTyreModel.ProbeBegin();
        if (growT >= 0f) Regrow(Time.fixedDeltaTime);
        if (wheelRestoreT >= 0f) RestoreWheels(Time.fixedDeltaTime);
        if (savedDepenetration >= 0f && Time.time >= repairSettleUntil && Body != null)
        {
            Body.maxDepenetrationVelocity = savedDepenetration;
            savedDepenetration = -1f;
        }
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        if (lattice != null)
        {
            bool active = lattice.Active;
            if (latticeWasActive && !active) LogStructure();
            latticeWasActive = active;
        }
#endif
        Simulate();
        TestDriveTyreModel.ProbeEnd(probe);
    }

    private void Simulate()
    {
        if (Body == null || Wheels.Count == 0 || Body.isKinematic) return;
        float dt = Time.fixedDeltaTime;
        Vector3 velocity = Body.linearVelocity;
        forwardSpeed = Vector3.Dot(velocity, transform.forward);
        float kmh = Mathf.Abs(forwardSpeed) * 3.6f;

        MapPedals(dt);
        UpdateEngineState(dt);
        ApplyHandlingMode();
        Steer(kmh, dt);
        Drive(kmh, dt);
        Brake(kmh);
        if (tyres != null)
        {
            tyres.Throttle = selector == Selector.D || selector == Selector.R ? throttleInput : 0f;
            tyres.Step(dt);
            maxSlip = tyres.MaxSlide;
            Aids();
        }
        AntiRoll();
        Aero(velocity);
    }

    /// <summary>Stability control and the drift aids (yaw acceleration, throttle share, drive along the slide).</summary>
    private void Aids()
    {
        TestDriveHandlingAssist.Settings s = tyres.Assist;
        int grounded = 0;
        for (int i = 0; i < tyres.Wheels.Length; i++) if (tyres.Wheels[i].Grounded) grounded++;
        if (grounded < 3 || tyres.ForwardSpeed < 1f)
        {
            escThrottle = 1f;
            return;
        }
        float yaw = TestDriveHandlingAssist.YawAid(s, tyres.PlanarSpeed, tyres.YawRate, tyres.DriftAngle, tyres.DriftAngleRate, driverSteer,
            throttleInput, WheelBase, tyres.Profile.Mu, out float keep);
        escThrottle = keep;
        if (yaw != 0f) Body.AddTorque(transform.up * yaw, ForceMode.Acceleration);
        // Drift mode: a little drive along the slide keeps the speed up while the throttle holds the angle.
        if (s.DriftPush > 0f && tyres.Drifting && selector == Selector.D && throttleInput > 0.1f)
        {
            Vector3 v = Body.linearVelocity;
            Vector3 flat = Vector3.ProjectOnPlane(v, transform.up);
            float speed = flat.magnitude;
            if (speed > 4f)
            {
                float angle = Mathf.Clamp01((Mathf.Abs(tyres.DriftAngle) - 8f) / 10f);
                Body.AddForce(flat / speed * (s.DriftPush * throttleInput * angle), ForceMode.Acceleration);
            }
        }
    }

    /// <summary>
    /// Arcade-style direction change, as in most driving games: holding the brake with the car standing selects R and
    /// the brake trigger then drives backwards (the accelerator brakes); the accelerator at a standstill selects D again.
    /// The gear button still toggles D and R directly.
    /// </summary>
    private void MapPedals(float dt)
    {
        bool standing = Mathf.Abs(forwardSpeed) < 0.6f;
        if (selector == Selector.R)
        {
            throttleInput = brakePedalRaw;
            brakeInput = acceleratorPedal;
            reverseHold = 0f;
            if (engineRunning && standing && acceleratorPedal > 0.3f && brakePedalRaw < 0.1f)
            {
                SetSelector(Selector.D);
                throttleInput = acceleratorPedal;
                brakeInput = 0f;
            }
            return;
        }
        throttleInput = acceleratorPedal;
        brakeInput = brakePedalRaw;
        if (engineRunning && standing && brakePedalRaw > 0.35f && acceleratorPedal < 0.05f)
        {
            reverseHold += dt;
            if (reverseHold > 0.45f)
            {
                SetSelector(Selector.R);
                reverseHold = 0f;
                throttleInput = brakePedalRaw;
                brakeInput = 0f;
            }
        }
        else reverseHold = 0f;
    }

    private void UpdateEngineState(float dt)
    {
        if (starterTimer > 0f)
        {
            starterTimer -= dt;
            if (starterTimer <= 0f)
            {
                engineRunning = true;
                rpm = Profile.IsElectric ? 0f : Profile.IdleRpm * 1.5f;
            }
        }
        // Pressing the accelerator in P or N with the engine running selects D, like a modern automatic's
        // "shift by wire" when the driver's foot is on the brake: here the brake is not required.
        if (engineRunning && (selector == Selector.P || selector == Selector.N) && throttleInput > 0.25f && brakeInput < 0.2f)
            SetSelector(Selector.D);
        if (shiftTimer > 0f) shiftTimer -= dt;
        if (shiftFlash > 0f) shiftFlash -= dt;
    }

    private void Steer(float kmh, float dt)
    {
        float speed = Mathf.Abs(forwardSpeed);
        float maxAngle = tyres != null
            ? TestDriveHandlingAssist.SteerLock(tyres.Assist, Profile.MaxSteerAngle, speed, WheelBase, tyres.Profile.Mu, tyres.Profile.PeakSlipAngle)
            : Mathf.Lerp(Profile.MaxSteerAngle, 6.5f, Mathf.InverseLerp(12f, 170f, kmh));
        float ratio = Mathf.Max(1f, Profile.SteeringRatio);
        float target, rate;
        if (wheelHeld)
        {
            // The hands turn the wheel: the road wheels follow it closely, the stick is ignored.
            target = Mathf.Clamp(-heldDeg / ratio, -maxAngle, maxAngle);
            rate = 600f;
        }
        else
        {
            target = steerInput * maxAngle;
            // Keys and thumbsticks: the road wheels reach the lock of the moment in about 0.16 s whatever the car's
            // steering ratio, so the car answers at once (the old hand-speed cap, 720 deg/s at the steering wheel, took
            // 0.55 s to the lock on the E30 and made every turn-in late); they come back to the centre in 0.12 s.
            // At walking pace (a lock of 30 degrees and more) the rate stays under 150 deg/s at the road wheels so the
            // steering wheel and the driver's hands do not whip round.
            bool centring = Mathf.Abs(target) < Mathf.Abs(driverSteer) || target * driverSteer < 0f;
            rate = Mathf.Min(Mathf.Max(maxAngle, 6f) / (centring ? 0.12f : 0.16f), centring ? 200f : 150f);
        }
        driverSteer = Mathf.MoveTowards(driverSteer, target, rate * dt);
        // Counter-steer aid: the front wheels turn against a sliding rear (fast, like a wheel spinning back on caster).
        float counter = tyres != null && forwardSpeed > 0f
            ? TestDriveHandlingAssist.CounterSteerAngle(tyres.Assist, tyres.RearSlipAngle, speed, Profile.MaxSteerAngle)
            : 0f;
        assistSteer = Mathf.MoveTowards(assistSteer, counter, (tyres != null ? tyres.Assist.CounterRate : 300f) * dt);
        steerAngle = Mathf.Clamp(driverSteer + assistSteer, -Profile.MaxSteerAngle, Profile.MaxSteerAngle);

        float angle = Mathf.Abs(steerAngle);
        float inner = steerAngle, outer = steerAngle;
        if (angle > 0.1f && WheelBase > 0.5f)
        {
            float radius = WheelBase / Mathf.Tan(angle * Mathf.Deg2Rad);
            float innerAngle = Mathf.Atan(WheelBase / Mathf.Max(0.5f, radius - Track * 0.5f)) * Mathf.Rad2Deg;
            float outerAngle = Mathf.Atan(WheelBase / (radius + Track * 0.5f)) * Mathf.Rad2Deg;
            float sign = Mathf.Sign(steerAngle);
            inner = sign * innerAngle;
            outer = sign * outerAngle;
        }
        for (int i = 0; i < Wheels.Count; i++)
        {
            WheelState w = Wheels[i];
            // Damage toe is added on top of the steering (and is the only angle of a rear wheel).
            if (!w.front) { w.collider.steerAngle = w.toe; continue; }
            // Turning right (positive) the right wheel is the inner one.
            bool isInner = (steerAngle > 0f && !w.left) || (steerAngle < 0f && w.left);
            w.collider.steerAngle = (isInner ? inner : outer) + w.toe;
        }
    }

    private float RatioForGear()
    {
        if (selector == Selector.R) return -Profile.ReverseGear * Profile.FinalDrive;
        if (selector != Selector.D) return 0f;
        return Profile.Gears[Mathf.Clamp(gear, 0, Profile.Gears.Length - 1)] * Profile.FinalDrive;
    }

    private void Drive(float kmh, float dt)
    {
        int driven = 0;
        float drivenRpm = 0f;
        for (int i = 0; i < Wheels.Count; i++)
        {
            if (!Wheels[i].driven) continue;
            driven++;
            drivenRpm += tyres != null && i < tyres.Wheels.Length ? tyres.Wheels[i].Omega * (30f / Mathf.PI) : Wheels[i].collider.rpm;
        }
        if (driven == 0) return;
        drivenRpm /= driven;

        float ratio = RatioForGear();
        float wheelRpm = Mathf.Abs(drivenRpm * ratio);
        bool inGear = ratio != 0f && engineRunning;
        float redline = Profile.RedlineRpm;
        float idle = Profile.IdleRpm;

        // Creep: an automatic in D or R pulls gently with the foot off both pedals.
        float throttle = throttleInput;
        if (inGear && throttle < 0.08f && brakeInput < 0.05f && kmh < 7f) throttle = Mathf.Max(throttle, Profile.IsElectric ? 0.05f : 0.07f);

        // Rev limiter with hysteresis.
        if (rpm >= redline) limiterCut = true;
        else if (rpm < redline - 250f) limiterCut = false;
        if (limiterCut || shiftTimer > 0f) throttle = 0f;
        throttle *= escThrottle;
        float topSpeed = LimpMode ? Mathf.Min(Profile.TopSpeedKmh, 45f) : Profile.TopSpeedKmh;
        if (forwardSpeed * 3.6f > topSpeed && selector == Selector.D) throttle = 0f;
        throttleApplied = throttleInput;

        // Engine speed: the wheels set it once the clutch (torque converter) has locked; below that it slips
        // up to a launch speed that grows with the pedal.
        float target;
        if (!engineRunning) target = 0f;
        else if (!inGear) target = Profile.IsElectric ? 0f : Mathf.Lerp(idle, redline * 0.92f, throttleInput);
        else if (Profile.IsElectric) target = wheelRpm;
        else target = Mathf.Max(idle, Mathf.Max(wheelRpm, Mathf.Lerp(idle * 1.05f, Mathf.Min(4300f, redline * 0.6f), throttleInput)));
        float response = inGear ? 16f : 7f;
        rpm = Mathf.Lerp(rpm, target, 1f - Mathf.Exp(-response * dt));
        if (!engineRunning && rpm < 60f) rpm = 0f;

        // Automatic gearbox (D only, petrol): up at a speed that rises with the pedal, down when the engine bogs.
        if (inGear && selector == Selector.D && !Profile.IsElectric && shiftTimer <= 0f)
        {
            float upRpm = Mathf.Max(2300f, Mathf.Lerp(0.5f, 0.94f, throttleInput) * redline);
            // Hold the gear through a drift (spinning rear wheels would shift up and drop the drive).
            if (tyres != null && tyres.Drifting && throttleInput > 0.2f) upRpm = redline * 0.985f;
            float downRpm = Mathf.Lerp(0.27f, 0.56f, throttleInput) * redline;
            if (gear < Profile.Gears.Length - 1 && wheelRpm > upRpm)
            {
                gear++;
                shiftTimer = Profile.ShiftTime;
                shiftFlash = 0.5f;
                if (Audio != null) Audio.PlayShift();
            }
            else if (gear > 0 && wheelRpm < downRpm)
            {
                float lower = wheelRpm * Profile.Gears[gear - 1] / Profile.Gears[gear];
                if (lower < redline * 0.9f)
                {
                    gear--;
                    shiftTimer = Profile.ShiftTime * 0.6f;
                    shiftFlash = 0.5f;
                }
            }
        }
        if (Mathf.Abs(forwardSpeed) < 0.5f && selector == Selector.D) gear = 0;

        float engineTorque = 0f;
        if (inGear)
        {
            engineTorque = Profile.FullLoadTorque(Mathf.Max(rpm, Profile.IsElectric ? 300f : idle)) * throttle * PowerFactor;
            if (throttleInput < 0.03f)
            {
                // Engine braking, or regeneration for the electric motor.
                if (Profile.IsElectric) engineTorque -= 0.22f * Profile.MaxTorque * Mathf.Clamp01(kmh / 18f);
                else engineTorque -= 0.16f * Profile.MaxTorque * Mathf.Clamp01((rpm - idle) / Mathf.Max(1f, redline - idle));
            }
        }
        // Reverse is limited to walking-to-jogging pace.
        if (selector == Selector.R && forwardSpeed < -6f) engineTorque = Mathf.Min(engineTorque, 0f);
        float wheelTorque = engineTorque * ratio * 0.93f;
        // PhysX holds a vehicle whose wheels carry no drive torque at walking pace (its sticky-tyre constraint), so
        // the car would never pull away from rest. A token torque tells it the driver wants to go; with the colliders'
        // friction stiffness at 0 it has no physical effect. With the foot off, in P or N, the hold stays.
        float driveIntent = inGear && throttle > 0.01f && Mathf.Abs(wheelTorque) > 1f ? 1e-4f * Mathf.Sign(wheelTorque) : 0f;
        for (int i = 0; i < Wheels.Count; i++)
            if (Wheels[i].driven && Wheels[i].collider != null) Wheels[i].collider.motorTorque = driveIntent;
        // The differentials, traction control and the wheels' spin are the tyre model's.
        if (tyres != null)
        {
            tyres.DriveTorque = wheelTorque;
            tyres.DriveRatio = inGear ? Mathf.Abs(ratio) : 0f;
        }
    }

    private void Brake(float kmh)
    {
        float pedal = brakeInput;
        bool standing = Mathf.Abs(forwardSpeed) < 0.35f;
        bool hold = standing && throttleInput < 0.05f && (pedal > 0.05f || selector == Selector.P || selector == Selector.N || !engineRunning);
        for (int i = 0; i < Wheels.Count; i++)
        {
            WheelState w = Wheels[i];
            float torque = Profile.BrakeTorque * pedal * (w.front ? 1f : 0.62f);
            // The handbrake locks the rear wheels (and the tyre model lets the rear break away); ABS is the tyre model's.
            if (!w.front && (handbrakeInput || selector == Selector.P)) torque = Mathf.Max(torque, Profile.BrakeTorque * 1.1f);
            if (hold) torque = Mathf.Max(torque, Profile.BrakeTorque * 0.5f);
            // A damaged wheel drags (its collider's damping was raised by DamageWheel).
            if (tyres != null && i < tyres.Wheels.Length && w.collider != null && w.baseRadius > 0f)
                torque += Mathf.Max(0f, w.collider.wheelDampingRate - w.baseDamping) * Mathf.Min(Mathf.Abs(tyres.Wheels[i].Omega), 120f);
            if (tyres != null && i < tyres.Wheels.Length) tyres.Wheels[i].BrakeTorque = torque;
            else w.collider.brakeTorque = torque;
        }
        if (tyres != null) tyres.Handbrake = handbrakeInput && kmh > 3f;
    }

    private void AntiRoll()
    {
        float scale = Profile.Mass / 1500f;
        ApplyAntiRoll(true, 7200f * scale);
        ApplyAntiRoll(false, 5200f * scale);
    }

    private void ApplyAntiRoll(bool front, float stiffness)
    {
        WheelState left = null, right = null;
        for (int i = 0; i < Wheels.Count; i++)
        {
            if (Wheels[i].front != front) continue;
            if (Wheels[i].left) left = Wheels[i];
            else right = Wheels[i];
        }
        if (left == null || right == null) return;
        WheelHit hit;
        float travelLeft = 1f, travelRight = 1f;
        bool groundedLeft = left.collider.GetGroundHit(out hit);
        if (groundedLeft)
            travelLeft = (-left.collider.transform.InverseTransformPoint(hit.point).y - left.collider.radius) / left.collider.suspensionDistance;
        bool groundedRight = right.collider.GetGroundHit(out hit);
        if (groundedRight)
            travelRight = (-right.collider.transform.InverseTransformPoint(hit.point).y - right.collider.radius) / right.collider.suspensionDistance;
        float force = (travelLeft - travelRight) * stiffness;
        if (groundedLeft) Body.AddForceAtPosition(left.collider.transform.up * -force, left.collider.transform.position);
        if (groundedRight) Body.AddForceAtPosition(right.collider.transform.up * force, right.collider.transform.position);
    }

    private void Aero(Vector3 velocity)
    {
        float speed = velocity.magnitude;
        if (speed < 0.05f) return;
        Body.AddForce(-velocity * (0.5f * 1.225f * Profile.DragArea * speed));
        // A little downforce keeps the car planted at speed.
        Body.AddForce(-transform.up * (0.11f * speed * speed));
        // Rolling resistance.
        if (speed > 0.4f) Body.AddForce(-velocity / speed * (0.011f * Profile.Mass * 9.81f));
    }

    // ------------------------------------------------------------------ visuals

    private void LateUpdate()
    {
        long probe = TestDriveTyreModel.ProbeBegin();
        UpdateVisuals();
        TestDriveTyreModel.ProbeEnd(probe);
    }

    private void UpdateVisuals()
    {
        float dt = Time.deltaTime;
        for (int i = 0; i < Wheels.Count; i++)
        {
            WheelState w = Wheels[i];
            if (w.rig == null || w.rig.steer == null || w.off) continue;
            Vector3 position;
            Quaternion rotation;
            w.collider.GetWorldPose(out position, out rotation);
            w.rig.steer.localPosition = transform.InverseTransformPoint(position);
            // The road wheel shows the full structural toe; the physics steers with at most 7 deg of it.
            Quaternion steer = Quaternion.AngleAxis(w.collider.steerAngle - w.rig.restSteer + (w.visualToe - w.toe), Vector3.up);
            // A damaged wheel leans (camber), its top tipping out.
            if (w.camber != 0f) steer *= Quaternion.AngleAxis(w.camber * (w.left ? 1f : -1f), Vector3.forward);
            w.rig.steer.localRotation = steer;
            float spin = tyres != null && i < tyres.Wheels.Length ? tyres.Wheels[i].Omega * Mathf.Rad2Deg : w.collider.rpm * 6f;
            w.spinAngle = Mathf.Repeat(w.spinAngle + spin * dt, 360f);
            if (w.rig.spin != null) w.rig.spin.localRotation = Quaternion.AngleAxis(w.spinAngle, w.rig.axle);
        }
        float lockDeg = Profile.MaxSteerAngle * Profile.SteeringRatio;
        wheelAngleApplied = wheelHeld ? Mathf.Clamp(heldDeg, -lockDeg, lockDeg) : -steerAngle * Profile.SteeringRatio;
        if (SteeringPivot != null)
            SteeringPivot.localRotation = steeringRestRotation * Quaternion.Euler(0f, 0f, wheelAngleApplied);

        if (DoorHinge != null && !Mathf.Approximately(doorT, doorTarget))
        {
            doorT = Mathf.MoveTowards(doorT, doorTarget, dt / (doorTarget > doorT ? 0.85f : 0.6f));
            ApplyDoor();
        }

        if (Audio != null)
            Audio.SetState(Profile, engineRunning, starterTimer > 0f, rpm, throttleApplied, Mathf.Abs(forwardSpeed), TyreSqueal, hornInput);
    }

    private void ApplyDoor()
    {
        if (DoorHinge == null) return;
        // Ease in and out; the closing door accelerates into the latch.
        float t = doorTarget > 0f ? Mathf.SmoothStep(0f, 1f, doorT) : doorT * doorT * (3f - 2f * doorT);
        DoorHinge.localRotation = doorClosedRotation * Quaternion.AngleAxis(DoorOpenAngle * t, Vector3.up);
    }
}
