using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The drivable car: a rigid body on four wheel colliders with an engine (torque curve, automatic gearbox, rev limiter)
/// or an electric motor, brakes with a simple ABS, traction control, anti-roll bars and air drag. It also moves the
/// visible wheels, the steering wheel and the driver's door. Built by <see cref="TestDriveCarBuilder"/>.
/// Damage enters through <see cref="SetCrush"/> (the body collider shrinks, the engine loses power) and
/// <see cref="DamageWheel"/> (toe, camber, grip); the car always stays drivable, and <see cref="Repair"/> restores it.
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
        public float toe;            // degrees added to the road-wheel angle (positive turns right)
        public float camber;         // degrees, visual only
        public float frictionScale = 1f;
        public bool broken;
        public float baseDamping, baseRadius;
        public JointSpring baseSpring;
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
    /// <summary>The lower body collider (shrinks with the crush) and the cabin collider (the safety cell, never changes).</summary>
    public BoxCollider BodyBox, CabinBox;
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
    private Vector3 bodyRestCentre, bodyRestSize, cabinRestCentre, cabinRestSize;
    private bool restCaptured;
    private bool damageToastShown, powerToastShown;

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
    /// <summary>Degrees about the steering pivot's local +Z: exactly the turn LateUpdate applies to the wheel.</summary>
    public float SteeringWheelAngle => wheelAngleApplied;
    /// <summary>True while the visitor's hands hold the steering wheel (VR); the stick then does not steer.</summary>
    public bool WheelHeld => wheelHeld;
    /// <summary>1 for a healthy engine, falling with the front crush.</summary>
    public float EngineHealth { get; private set; } = 1f;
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
            w.baseSideStiffness = w.collider.sidewaysFriction.stiffness;
            w.baseDamping = w.collider.wheelDampingRate;
            w.baseRadius = w.collider.radius;
            w.baseSpring = w.collider.suspensionSpring;
        }
        CaptureColliderRest();
    }

    private void CaptureColliderRest()
    {
        if (BodyBox != null) { bodyRestCentre = BodyBox.center; bodyRestSize = BodyBox.size; }
        if (CabinBox != null) { cabinRestCentre = CabinBox.center; cabinRestSize = CabinBox.size; }
        restCaptured = true;
    }

    private void OnEnable()
    {
        if (TrafficMover != null) TestDriveTraffic.Register(TrafficMover);
        // Finer wheel sub-steps below 5 m/s keep the car from creeping or jittering at a standstill.
        if (Wheels.Count > 0 && Wheels[0].collider != null) Wheels[0].collider.ConfigureVehicleSubsteps(5f, 12, 15);
    }

    private void OnDisable()
    {
        if (TrafficMover != null) TestDriveTraffic.Unregister(TrafficMover);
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
        steerAngle = 0f;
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
    /// Accumulated crush in metres at the front, rear, left and right (from the deformer). The lower body collider
    /// shrinks with it (front up to 0.25 m, rear 0.2 m, sides 0.06 m); the cabin collider never changes. A crushed
    /// front costs engine power.
    /// </summary>
    public void SetCrush(float front, float rear, float left, float right)
    {
        crushFront = Mathf.Max(crushFront, Mathf.Max(0f, front));
        crushRear = Mathf.Max(crushRear, Mathf.Max(0f, rear));
        crushLeft = Mathf.Max(crushLeft, Mathf.Max(0f, left));
        crushRight = Mathf.Max(crushRight, Mathf.Max(0f, right));
        if (!restCaptured) CaptureColliderRest();
        if (BodyBox != null)
        {
            float cf = Mathf.Min(crushFront, 0.25f), cr = Mathf.Min(crushRear, 0.2f);
            float cl = Mathf.Min(crushLeft, 0.06f), cRight = Mathf.Min(crushRight, 0.06f);
            Vector3 centre = bodyRestCentre, size = bodyRestSize;
            centre.z += -cf * 0.5f + cr * 0.5f;
            size.z -= cf + cr;
            centre.x += cl * 0.5f - cRight * 0.5f;
            size.x -= cl + cRight;
            size.x = Mathf.Max(0.2f, size.x);
            size.z = Mathf.Max(0.5f, size.z);
            BodyBox.center = centre;
            BodyBox.size = size;
        }

        EngineHealth = 1f - Mathf.Clamp01((crushFront - 0.18f) / 0.42f);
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
        if (crushFront > 0.04f || crushRear > 0.04f || crushLeft > 0.025f || crushRight > 0.025f) MarkDamaged();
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
        w.toe = Mathf.Clamp(w.toe - side * Mathf.Min(0.55f * e, 6f), -7f, 7f);
        w.camber = Mathf.Min(6f, w.camber + Mathf.Min(0.5f * e, 6f));
        w.frictionScale = Mathf.Max(w.broken ? 0.5f : 0.65f, w.frictionScale * (1f - Mathf.Min(0.04f * e, 0.3f)));
        if (w.collider != null)
        {
            w.collider.wheelDampingRate = Mathf.Max(w.collider.wheelDampingRate, w.baseDamping + Mathf.Min(0.35f * e, 4f));
            if (e > 11f && !w.broken)
            {
                w.broken = true;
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
            w.frictionScale = 1f;
            w.broken = false;
            if (w.collider == null) continue;
            if (w.baseRadius > 0f)
            {
                w.collider.wheelDampingRate = w.baseDamping;
                w.collider.radius = w.baseRadius;
                w.collider.suspensionSpring = w.baseSpring;
            }
            if (w.baseSideStiffness > 0f)
            {
                WheelFrictionCurve sideways = w.collider.sidewaysFriction;
                sideways.stiffness = w.baseSideStiffness;
                w.collider.sidewaysFriction = sideways;
            }
        }
        if (restCaptured)
        {
            if (BodyBox != null) { BodyBox.center = bodyRestCentre; BodyBox.size = bodyRestSize; }
            if (CabinBox != null) { CabinBox.center = cabinRestCentre; CabinBox.size = cabinRestSize; }
        }
        crushFront = crushRear = crushLeft = crushRight = 0f;
        EngineHealth = 1f;
        PowerFactor = 1f;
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

    // ------------------------------------------------------------------ simulation

    private void FixedUpdate()
    {
        if (Body == null || Wheels.Count == 0 || Body.isKinematic) return;
        float dt = Time.fixedDeltaTime;
        Vector3 velocity = Body.linearVelocity;
        forwardSpeed = Vector3.Dot(velocity, transform.forward);
        float kmh = Mathf.Abs(forwardSpeed) * 3.6f;

        MapPedals(dt);
        UpdateEngineState(dt);
        Steer(kmh, dt);
        Drive(kmh, dt);
        Brake(kmh);
        AntiRoll();
        Aero(velocity);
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
        float maxAngle = Mathf.Lerp(Profile.MaxSteerAngle, 6.5f, Mathf.InverseLerp(12f, 170f, kmh));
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
            rate = Mathf.Lerp(240f, 80f, Mathf.InverseLerp(0f, 140f, kmh));
            // The steering wheel turns at most 720 deg/s, as fast as a quick driver's hands (lock to lock in about
            // 0.5 s on the Tesla, 0.95 s on the E30).
            rate = Mathf.Min(rate, 720f / ratio);
            // Self-centring: the wheel comes back faster than the driver can turn it, up to 1000 deg/s.
            if (Mathf.Abs(target) < Mathf.Abs(steerAngle)) rate = Mathf.Min(rate * 1.4f, 1000f / ratio);
        }
        steerAngle = Mathf.MoveTowards(steerAngle, target, rate * dt);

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
            drivenRpm += Wheels[i].collider.rpm;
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
        float perWheel = wheelTorque / driven;
        maxSlip = 0f;
        for (int i = 0; i < Wheels.Count; i++)
        {
            WheelState w = Wheels[i];
            WheelHit hit;
            bool grounded = w.collider.GetGroundHit(out hit);
            if (grounded) maxSlip = Mathf.Max(maxSlip, Mathf.Max(Mathf.Abs(hit.forwardSlip) * 0.8f, Mathf.Abs(hit.sidewaysSlip)));
            if (!w.driven) { w.collider.motorTorque = 0f; continue; }
            float torque = perWheel;
            // Traction control: cut drive on a wheel that spins up.
            if (grounded && torque * Mathf.Sign(ratio) > 0f)
            {
                float slip = Mathf.Abs(hit.forwardSlip);
                if (slip > 0.62f) torque *= Mathf.Clamp(1f - (slip - 0.62f) * 1.6f, 0.35f, 1f);
            }
            w.collider.motorTorque = torque;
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
            WheelHit hit;
            // ABS: release a wheel that is about to lock.
            if (torque > 0f && kmh > 8f && w.collider.GetGroundHit(out hit) && Mathf.Abs(hit.forwardSlip) > 0.42f) torque *= 0.35f;
            if (!w.front && (handbrakeInput || selector == Selector.P)) torque = Mathf.Max(torque, Profile.BrakeTorque * 1.1f);
            if (hold) torque = Mathf.Max(torque, Profile.BrakeTorque * 0.5f);
            w.collider.brakeTorque = torque;

            // The handbrake lets the rear slide; a damaged wheel grips less.
            float targetStiffness = w.baseSideStiffness * w.frictionScale;
            if (!w.front && handbrakeInput && kmh > 10f) targetStiffness *= 0.55f;
            WheelFrictionCurve side = w.collider.sidewaysFriction;
            if (!Mathf.Approximately(side.stiffness, targetStiffness))
            {
                side.stiffness = Mathf.MoveTowards(side.stiffness, targetStiffness, 0.08f);
                w.collider.sidewaysFriction = side;
            }
        }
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
        float dt = Time.deltaTime;
        for (int i = 0; i < Wheels.Count; i++)
        {
            WheelState w = Wheels[i];
            if (w.rig == null || w.rig.steer == null) continue;
            Vector3 position;
            Quaternion rotation;
            w.collider.GetWorldPose(out position, out rotation);
            w.rig.steer.localPosition = transform.InverseTransformPoint(position);
            Quaternion steer = Quaternion.AngleAxis(w.collider.steerAngle - w.rig.restSteer, Vector3.up);
            // A damaged wheel leans (camber), its top tipping out.
            if (w.camber != 0f) steer *= Quaternion.AngleAxis(w.camber * (w.left ? 1f : -1f), Vector3.forward);
            w.rig.steer.localRotation = steer;
            w.spinAngle = Mathf.Repeat(w.spinAngle + w.collider.rpm * 6f * dt, 360f);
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
            Audio.SetState(Profile, engineRunning, starterTimer > 0f, rpm, throttleApplied, Mathf.Abs(forwardSpeed), maxSlip, hornInput);
    }

    private void ApplyDoor()
    {
        if (DoorHinge == null) return;
        // Ease in and out; the closing door accelerates into the latch.
        float t = doorTarget > 0f ? Mathf.SmoothStep(0f, 1f, doorT) : doorT * doorT * (3f - 2f * doorT);
        DoorHinge.localRotation = doorClosedRotation * Quaternion.AngleAxis(DoorOpenAngle * t, Vector3.up);
    }
}
