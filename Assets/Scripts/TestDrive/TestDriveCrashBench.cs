#if UNITY_EDITOR || DEVELOPMENT_BUILD
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Crash bench for tuning the damage (editor and development builds only; added to the test car by the crash intake).
/// While seated: F5 launches the car at a test wall, F6 at a pole (a capsule of radius 0.15 m), F7 at a parked car
/// (1300 kg, free to be shoved), each set up 25 m ahead of the test drive's spawn point (1, 0, 41.5); the car starts from
/// the spawn at 40 km/h, with Shift at 20 km/h and with Ctrl at 60 km/h; with Alt the obstacle stands in front of the
/// car's front-left corner. The launch speed is held until just before the obstacle, so the impact speed is exact.
/// F8 repairs the car, F9 shows or hides the readout (dv, class, depth, moved vertices, job and main-thread time).
/// More scenarios (plain key: the scenario's standard speed; Shift 20, Ctrl 60 km/h): F1 offset wall (40 % of the car's
/// width overlapping on the driver's side, 64 km/h), F2 side pole (radius 0.127 m at the driver's eye, the car sliding
/// sideways driver side first, 32 km/h), F3 rear of a parked car (30 km/h), F4 the side of a 9000 kg city bus parked
/// across the path (20 km/h), Alt+F12 corkscrew ramp under the left wheels (40 km/h), F12 the north wall of South
/// Apartments (50 km/h); F10 turns the car upside down at rest where it stands. (F11 belongs to the lattice overlay.)
/// The crash checks and the crash sequences drive the same bench from code (<see cref="Launch"/>, <see cref="LaunchAt"/>,
/// <see cref="LaunchScrape"/>, <see cref="LaunchOffset"/>, <see cref="LaunchSideways"/>, <see cref="LaunchRear"/>,
/// <see cref="LaunchHeavy"/>, <see cref="LaunchRoll"/>, <see cref="LaunchBuilding"/>, <see cref="FlipAtRest()"/>).
/// </summary>
[DisallowMultipleComponent]
public sealed class TestDriveCrashBench : MonoBehaviour
{
    public enum Target { None, Wall, Pole, Parked, Scrape, Offset, SidePole, Rear, Heavy, Roll, Building }

    public static readonly Vector3 SpawnPosition = new Vector3(1f, 0f, 41.5f);
    public static readonly Vector3 SpawnHeading = Vector3.forward;
    public const float ObstacleDistance = 25f;
    private const string ParkedModel = "TestDrive/Traffic/sedan_beige";
    private const string HeavyModel = "TestDrive/Traffic/citybus";
    private const float HeavyMass = 9000f;
    private const float WallWidth = 4f;
    private const float SidePoleRadius = 0.127f, SidePoleHeight = 4f;
    private const float RampLength = 3.5f, RampHeight = 0.75f, RampWidth = 1.2f, RampRoll = 15f;
    /// <summary>The start pose the crash checks use for their building runs: along the x = 96 street, heading -Z, into
    /// the north wall of South Apartments.</summary>
    public static readonly Vector3 BuildingStart = new Vector3(94.1f, 0f, -50f);
    public static readonly Vector3 BuildingHeading = Vector3.back;

    private TestDriveVehicle vehicle;
    private GameObject obstacle;
    private Material obstacleMaterial;
    private bool holding, scraping;
    private Vector3 holdHeading, holdFrom, holdSide;
    private float holdSpeed, holdDistance, holdUntil;
    private string readout = string.Empty;
    private int readoutFrame = -1;
    private TestDriveCrash crash;
    private int impactsAtLaunch = -1;
    private float brakeUntil;
    private const float BrakeDeceleration = 8f;
    private Collider obstacleCollider, aheadCollider;
    private bool holdNoYaw;
    private Quaternion holdRotation = Quaternion.identity;
    private bool rollAssist;
    private float rollFront, rollStart, rollTip, rollCarryUntil;
    private const float RollCarrySeconds = 0.6f, RollCarryAngle = 100f;
    private Mesh rampMesh;
    private PhysicsMaterial handbrake;
    private readonly RaycastHit[] castHits = new RaycastHit[128];
    private readonly System.Collections.Generic.List<BoxCollider> ownBoxes = new System.Collections.Generic.List<BoxCollider>(8);

    /// <summary>On-screen readout of the last impact.</summary>
    public bool ShowReadout { get; set; }
    /// <summary>True while the bench still holds the launch speed (until just before the obstacle).</summary>
    public bool Holding => holding;
    public GameObject Obstacle => obstacle;
    public Target Current { get; private set; }
    public float LaunchKmh { get; private set; }
    public float ReleaseKmh { get; private set; }
    public string LastObstacleAhead { get; private set; } = "nothing";
    /// <summary>What the launched car is meant to hit: the bench's own obstacle (its body box for a parked car or the
    /// bus, the ramp for a roll), else the first collider ahead found at the launch (a building wall); null when none.</summary>
    public Collider ObstacleCollider => obstacleCollider != null ? obstacleCollider : aheadCollider;
    /// <summary>The direction of travel of the last launch (for the side pole: the car's left).</summary>
    public Vector3 TravelDirection => holdHeading;

    private void Awake()
    {
        vehicle = GetComponent<TestDriveVehicle>();
        crash = GetComponent<TestDriveCrash>();
    }

    private void OnDisable()
    {
        holding = false;
    }

    private void OnDestroy()
    {
        ClearObstacle();
        if (rampMesh != null) Destroy(rampMesh);
        rampMesh = null;
    }

    private bool Seated()
    {
        TestDriveManager manager = TestDriveManager.Instance;
        return manager != null && manager.TryGetDrive(out TestDriveVehicle car, out Camera _, out bool _) && car == vehicle;
    }

    private void Update()
    {
        Keyboard k = Keyboard.current;
        if (k == null || vehicle == null || !Seated()) return;
        float kmh = k.shiftKey.isPressed ? 20f : k.ctrlKey.isPressed ? 60f : 40f;
        float lateral = k.altKey.isPressed ? -vehicle.HalfWidth * 0.8f : 0f;
        if (k.f5Key.wasPressedThisFrame) { Launch(Target.Wall, kmh, lateral); ShowReadout = true; }
        if (k.f6Key.wasPressedThisFrame) { Launch(Target.Pole, kmh, lateral); ShowReadout = true; }
        if (k.f7Key.wasPressedThisFrame) { Launch(Target.Parked, kmh, lateral); ShowReadout = true; }
        if (k.f8Key.wasPressedThisFrame) vehicle.Repair();
        if (k.f9Key.wasPressedThisFrame) ShowReadout = !ShowReadout;
        if (k.f1Key.wasPressedThisFrame) { LaunchOffset(Speed(k, 64f)); ShowReadout = true; }
        if (k.f2Key.wasPressedThisFrame) { LaunchSideways(Speed(k, 32f)); ShowReadout = true; }
        if (k.f3Key.wasPressedThisFrame) { LaunchRear(Speed(k, 30f)); ShowReadout = true; }
        if (k.f4Key.wasPressedThisFrame) { LaunchHeavy(Speed(k, 20f)); ShowReadout = true; }
        if (k.f12Key.wasPressedThisFrame)
        {
            if (k.altKey.isPressed) LaunchRoll(Speed(k, 40f));
            else LaunchBuilding(Speed(k, 50f));
            ShowReadout = true;
        }
        if (k.f10Key.wasPressedThisFrame) FlipAtRest();
    }

    private static float Speed(Keyboard k, float standard) => k.shiftKey.isPressed ? 20f : k.ctrlKey.isPressed ? 60f : standard;

    // ------------------------------------------------------------------ launches

    /// <summary>The car at the spawn, the obstacle 25 m ahead (shifted <paramref name="lateral"/> metres to the car's
    /// right, negative to its left), launched at <paramref name="kmh"/>.</summary>
    public void Launch(Target target, float kmh, float lateral)
    {
        Vector3 start = Grounded(SpawnPosition) + Vector3.up * 0.04f;
        Vector3 right = Vector3.Cross(Vector3.up, SpawnHeading).normalized;
        Place(target, SpawnPosition + SpawnHeading * ObstacleDistance + right * lateral, SpawnHeading);
        LaunchAt(start, SpawnHeading, kmh);
    }

    /// <summary>Parks the car at a pose and launches it straight ahead in N with the engine on and no pedals; the speed
    /// is held until the nose is 0.8 m short of the first obstacle ahead.</summary>
    public void LaunchAt(Vector3 at, Vector3 heading, float kmh)
    {
        heading.y = 0f;
        heading.Normalize();
        LaunchCore(at, Quaternion.LookRotation(heading, Vector3.up), heading, kmh, -1f, false);
    }

    /// <summary>Parks the car at a pose and launches it along <paramref name="travel"/>. The speed is held until the
    /// nose is 0.8 m short of the first obstacle ahead (<paramref name="holdGap"/> negative), or until the car's body
    /// boxes are <paramref name="holdGap"/> metres short of <see cref="ObstacleCollider"/>; <paramref name="noYaw"/>
    /// holds the yaw rate at zero meanwhile.</summary>
    private void LaunchCore(Vector3 at, Quaternion rotation, Vector3 travel, float kmh, float holdGap, bool noYaw)
    {
        Vector3 heading = travel;
        vehicle.Park(at, rotation);
        vehicle.StartEngine();
        vehicle.SetSelector(TestDriveVehicle.Selector.N);
        vehicle.SetDriverInput(0f, 0f, 0f, false, false);
        Rigidbody body = vehicle.Body;
        body.isKinematic = false;
        holdSpeed = kmh / 3.6f;
        holdHeading = heading;
        holdFrom = at;
        if (holdGap < 0f) holdDistance = FreeRun(heading);
        else
        {
            float gap = GapTo(obstacleCollider, heading, 60f, out Vector3 _);
            holdDistance = float.IsInfinity(gap) ? 45f : Mathf.Max(0f, gap - holdGap);
            LastObstacleAhead = obstacleCollider != null ? obstacleCollider.name + " at " + (float.IsInfinity(gap) ? "?" : gap.ToString("0.00")) + " m" : "nothing";
        }
        holdUntil = Time.time + 20f;
        scraping = false;
        holdNoYaw = noYaw;
        holdRotation = rotation;
        rollAssist = false;
        holding = true;
        body.linearVelocity = heading * holdSpeed;
        body.angularVelocity = Vector3.zero;
        LaunchKmh = kmh;
        ReleaseKmh = -1f;
        impactsAtLaunch = crash != null ? crash.ImpactsRaised : -1;
        brakeUntil = 0f;
    }

    /// <summary>A long wall along the car's right side and the car sliding along it at <paramref name="kmh"/>, pressed
    /// lightly against it, for <paramref name="seconds"/>.</summary>
    public void LaunchScrape(float kmh, float seconds)
    {
        Vector3 start = Grounded(SpawnPosition) + Vector3.up * 0.04f;
        Vector3 right = Vector3.Cross(Vector3.up, SpawnHeading).normalized;
        float ground = start.y - 0.04f;
        ClearObstacle();
        // Low enough (0.9 m) for the door mirrors to pass over it, as they would along a parapet.
        obstacle = Block("Crash Bench Scrape Wall", new Vector3(0.3f, 0.9f, 30f), new Color(0.55f, 0.55f, 0.53f));
        Vector3 centre = start + right * (vehicle.HalfWidth + 0.15f + 0.02f) + SpawnHeading * 14f;
        centre.y = ground + 0.45f;
        obstacle.transform.SetPositionAndRotation(centre, Quaternion.LookRotation(SpawnHeading, Vector3.up));
        Physics.SyncTransforms();
        Current = Target.Scrape;
        vehicle.Park(start, Quaternion.LookRotation(SpawnHeading, Vector3.up));
        vehicle.StartEngine();
        vehicle.SetSelector(TestDriveVehicle.Selector.N);
        vehicle.Body.isKinematic = false;
        holdSpeed = kmh / 3.6f;
        holdHeading = SpawnHeading;
        holdSide = right;
        holdFrom = start;
        holdDistance = 27f;
        holdUntil = Time.time + seconds;
        scraping = true;
        holdNoYaw = false;
        rollAssist = false;
        holding = true;
        impactsAtLaunch = -1;
        vehicle.Body.linearVelocity = SpawnHeading * holdSpeed + right * 0.6f;
        LaunchKmh = kmh;
        ReleaseKmh = -1f;
    }

    /// <summary>The wall block placed so that <paramref name="overlap01"/> of the car's width overlaps it on the car's
    /// left (driver's) side, or its right with <paramref name="left"/> false.</summary>
    public void LaunchOffset(float kmh, float overlap01 = 0.4f, bool left = true)
    {
        float overlap = Mathf.Clamp01(overlap01) * 2f * vehicle.HalfWidth;
        float lateral = (vehicle.HalfWidth - overlap + WallWidth * 0.5f) * (left ? -1f : 1f);
        Launch(Target.Wall, kmh, lateral);
        Current = Target.Offset;
    }

    /// <summary>Side pole: a pole of radius 0.127 m and 4 m tall beside the path at the car-space z of the driver's eye;
    /// the car parked across its path and launched sideways, driver's (left) side first, the lateral speed held with
    /// zero yaw rate (heading and attitude held, as on a sled) until its body is 0.3 m from the pole. The pole stands
    /// 23 m ahead of the spawn, on the road short of the kerb.</summary>
    public void LaunchSideways(float kmh)
    {
        ClearObstacle();
        Vector3 travel = SpawnHeading;
        Vector3 forward = Vector3.Cross(Vector3.up, travel).normalized;   // the car's left faces the travel
        float eyeZ = vehicle.EyeAnchor != null ? vehicle.transform.InverseTransformPoint(vehicle.EyeAnchor.position).z : 0f;
        Vector3 start = Grounded(SpawnPosition) + Vector3.up * 0.04f;
        // 2 m nearer than the other obstacles: the sliding car's wheels stay off the kerb there.
        Vector3 ground = Grounded(SpawnPosition + travel * (ObstacleDistance - 2f) + forward * eyeZ);
        obstacle = GameObject.CreatePrimitive(PrimitiveType.Capsule);
        obstacle.name = "Crash Bench Side Pole";
        obstacle.transform.localScale = new Vector3(SidePoleRadius * 2f, SidePoleHeight * 0.5f, SidePoleRadius * 2f);
        obstacle.transform.SetPositionAndRotation(ground + Vector3.up * (SidePoleHeight * 0.5f), Quaternion.identity);
        Paint(obstacle, new Color(0.25f, 0.26f, 0.28f));
        obstacleCollider = MainCollider(obstacle);
        Physics.SyncTransforms();
        Current = Target.SidePole;
        LaunchCore(start, Quaternion.LookRotation(forward, Vector3.up), travel, kmh, 0.3f, true);
    }

    /// <summary>The parked sedan facing away from the car, struck in its rear.</summary>
    public void LaunchRear(float kmh)
    {
        Vector3 start = Grounded(SpawnPosition) + Vector3.up * 0.04f;
        Place(Target.Parked, SpawnPosition + SpawnHeading * ObstacleDistance, SpawnHeading);
        // The traffic models face +Z; turn one that does not so its tail lamps face the car.
        if (obstacle != null && FrontSign(obstacle.transform) < 0f)
        {
            Vector3 pivot = obstacleCollider != null ? obstacleCollider.bounds.center : obstacle.transform.position;
            obstacle.transform.RotateAround(pivot, Vector3.up, 180f);
            Physics.SyncTransforms();
        }
        LaunchAt(start, SpawnHeading, kmh);
        Current = Target.Rear;
    }

    /// <summary>The city bus as a dynamic 9000 kg body (a box fitted to its meshes) parked broadside across the path.</summary>
    public void LaunchHeavy(float kmh)
    {
        ClearObstacle();
        Vector3 start = Grounded(SpawnPosition) + Vector3.up * 0.04f;
        Vector3 across = Vector3.Cross(Vector3.up, SpawnHeading).normalized;
        obstacle = Bus(Grounded(SpawnPosition + SpawnHeading * (ObstacleDistance + 1.3f)), Quaternion.LookRotation(across, Vector3.up));
        obstacleCollider = MainCollider(obstacle);
        Physics.SyncTransforms();
        Current = Target.Heavy;
        LaunchCore(start, Quaternion.LookRotation(SpawnHeading, Vector3.up), SpawnHeading, kmh, 0.8f, false);
    }

    /// <summary>A corkscrew ramp under the left wheels only (a wedge 3.5 m long rising to 0.75 m, 1.2 m wide, rolled 15 deg
    /// about the travel axis, left side up): the car rolls onto its side or roof. The speed is held until the front
    /// wheels reach the ramp, then speed and roll rate while the left wheels climb (<see cref="RollAssist"/>); no braking
    /// afterwards.</summary>
    public void LaunchRoll(float kmh)
    {
        ClearObstacle();
        Vector3 heading = SpawnHeading;
        Vector3 right = Vector3.Cross(Vector3.up, heading).normalized;
        Vector3 start = Grounded(SpawnPosition) + Vector3.up * 0.04f;
        float rampStart = ObstacleDistance - RampLength;
        Vector3 foot = Grounded(SpawnPosition + heading * rampStart - right * (vehicle.Track * 0.5f));
        obstacle = Ramp();
        obstacle.transform.SetPositionAndRotation(foot, Quaternion.LookRotation(heading, Vector3.up) * Quaternion.Euler(0f, 0f, -RampRoll));
        obstacleCollider = obstacle.GetComponent<Collider>();
        Physics.SyncTransforms();
        Current = Target.Roll;
        Quaternion facing = Quaternion.LookRotation(heading, Vector3.up);
        LaunchCore(start, facing, heading, kmh, 0f, false);
        // Hold until the front wheels are at the foot of the ramp.
        float front = vehicle.HalfLength * 0.6f;
        for (int i = 0; i < vehicle.Wheels.Count; i++)
            if (vehicle.Wheels[i].collider != null)
                front = Mathf.Max(front, Vector3.Dot(vehicle.Wheels[i].collider.transform.position - start, heading));
        holdDistance = Mathf.Max(0f, rampStart - front - 0.05f);
        LastObstacleAhead = "roll ramp at " + rampStart.ToString("0.0") + " m";
        impactsAtLaunch = -1;
        rollFront = front;
        rollStart = rampStart;
        // The static stability angle: past it the car falls onto its side by itself.
        Rigidbody body = vehicle.Body;
        float cgHeight = Mathf.Max(0.2f, vehicle.transform.TransformPoint(body.centerOfMass).y - (start.y - 0.04f));
        rollTip = Mathf.Atan2(Mathf.Max(0.3f, vehicle.Track * 0.5f), cgHeight) * Mathf.Rad2Deg;
        rollCarryUntil = -1f;
        rollAssist = true;
    }

    /// <summary>While the left wheels climb the roll ramp: the launch speed is kept, and the roll rate toward the right is
    /// held at least at what the ramp's rise gives a car lifting off its right wheels (speed x slope / half track, about
    /// 3 rad/s at 40 km/h, as in real corkscrew-ramp rollovers): the rigid wheel suspension alone soaks up most of the lift.
    /// Off the ramp the roll rate is carried on (the speed no longer held) until the car leans past 100 deg (and at least
    /// 10 deg past its static stability angle, atan of half track over the height of the centre of mass), for at most
    /// 0.6 s, so every car goes over onto its roof: a wide, low car (the Concept) would otherwise fall back onto its wheels
    /// from about 50 deg.</summary>
    private void RollAssist()
    {
        Rigidbody body = vehicle.Body;
        if (body.isKinematic)
        {
            rollAssist = false;
            return;
        }
        float wheel = Vector3.Dot(body.position - holdFrom, holdHeading) + rollFront;
        if (wheel < rollStart) return;
        if (wheel > rollStart + RampLength)
        {
            if (rollCarryUntil < 0f) rollCarryUntil = Time.time + RollCarrySeconds;
            float tilt = Vector3.Angle(body.rotation * Vector3.up, Vector3.up);
            if (tilt >= Mathf.Max(rollTip + 10f, RollCarryAngle) || Time.time > rollCarryUntil)
            {
                rollAssist = false;
                return;
            }
        }
        else
        {
            Vector3 v = body.linearVelocity;
            body.linearVelocity = holdHeading * holdSpeed + Vector3.up * v.y;
        }
        Vector3 w = body.angularVelocity;
        float about = Vector3.Dot(w, holdHeading);
        float target = -holdSpeed * (RampHeight / RampLength) / Mathf.Max(0.3f, vehicle.Track * 0.5f);
        if (about > target) body.angularVelocity = w + holdHeading * (target - about);
    }

    /// <summary>The start pose of the crash checks' building runs: into the north wall of South Apartments.</summary>
    public void LaunchBuilding(float kmh)
    {
        ClearObstacle();
        LaunchAt(Grounded(BuildingStart) + Vector3.up * 0.04f, BuildingHeading, kmh);
        Current = Target.Building;
        // What the body meets first is the facade's plinth or shop front, which can stand in front of the block that
        // the launch cast finds at bumper height.
        float gap = Cast(null, holdHeading, 60f, out Vector3 _, out Collider first);
        if (first != null)
        {
            obstacleCollider = first;
            LastObstacleAhead += "; the body meets " + first.name + " at " + gap.ToString("0.00") + " m";
        }
    }

    /// <summary>The car at rest where it stands, turned 180 deg about its long axis (resting on its roof).</summary>
    public void FlipAtRest()
    {
        FlipAtRest(vehicle.transform.position, vehicle.transform.forward);
    }

    /// <summary>The car at rest at <paramref name="at"/>, heading <paramref name="heading"/>, upside down.</summary>
    public void FlipAtRest(Vector3 at, Vector3 heading)
    {
        holding = false;
        scraping = false;
        holdNoYaw = false;
        rollAssist = false;
        impactsAtLaunch = -1;
        brakeUntil = 0f;
        heading.y = 0f;
        if (heading.sqrMagnitude < 1e-6f) heading = Vector3.forward;
        heading.Normalize();
        float top = vehicle.Height;
        if (vehicle.CabinBox != null) top = Mathf.Max(top, vehicle.CabinBox.center.y + vehicle.CabinBox.size.y * 0.5f);
        Quaternion upsideDown = Quaternion.LookRotation(heading, Vector3.up) * Quaternion.AngleAxis(180f, Vector3.forward);
        vehicle.Park(Grounded(at) + Vector3.up * (top + 0.03f), upsideDown);
    }

    /// <summary>How far the car's body boxes can move along <paramref name="direction"/> before they touch
    /// <paramref name="target"/> (infinity when they do not within <paramref name="maxDistance"/>); the first point of
    /// contact in <paramref name="point"/>.</summary>
    public float GapTo(Collider target, Vector3 direction, float maxDistance, out Vector3 point)
    {
        point = Vector3.zero;
        if (target == null) return float.PositiveInfinity;
        return Cast(target, direction, maxDistance, out point, out Collider _);
    }

    /// <summary>Sweeps the car's crush boxes along <paramref name="direction"/>: the distance to <paramref name="target"/>,
    /// or with no target to the first collider that is not the car's own (in <paramref name="hit"/>).</summary>
    private float Cast(Collider target, Vector3 direction, float maxDistance, out Vector3 point, out Collider hit)
    {
        point = Vector3.zero;
        hit = null;
        if (vehicle == null) return float.PositiveInfinity;
        ownBoxes.Clear();
        // All six crush boxes: the core box ends at the front axle line, the nose boxes reach the bumper.
        System.Collections.Generic.IReadOnlyList<BoxCollider> boxes = vehicle.CrushBoxes;
        for (int i = 0; i < boxes.Count; i++) if (boxes[i] != null) ownBoxes.Add(boxes[i]);
        float best = float.PositiveInfinity;
        for (int b = 0; b < ownBoxes.Count; b++)
        {
            BoxCollider box = ownBoxes[b];
            if (!box.enabled) continue;
            Transform t = box.transform;
            Vector3 s = t.lossyScale;
            Vector3 half = new Vector3(Mathf.Abs(box.size.x * s.x), Mathf.Abs(box.size.y * s.y), Mathf.Abs(box.size.z * s.z)) * 0.5f;
            int n = Physics.BoxCastNonAlloc(t.TransformPoint(box.center), half, direction, castHits, t.rotation, maxDistance,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                Collider c = castHits[i].collider;
                if (castHits[i].distance >= best) continue;
                if (target != null ? c != target : castHits[i].distance <= 0f || c.transform.IsChildOf(transform)) continue;
                best = castHits[i].distance;
                hit = c;
                point = castHits[i].distance > 0f ? castHits[i].point : c.ClosestPoint(t.TransformPoint(box.center));
            }
        }
        return best;
    }

    private void FixedUpdate()
    {
        if (vehicle == null) return;
        if (!holding)
        {
            if (rollAssist) RollAssist();
            Brake();
            return;
        }
        Rigidbody body = vehicle.Body;
        float travelled = Vector3.Dot(body.position - holdFrom, holdHeading);
        if (travelled >= holdDistance || Time.time > holdUntil || body.isKinematic)
        {
            holding = false;
            ReleaseKmh = body.linearVelocity.magnitude * 3.6f;
            return;
        }
        Vector3 v = body.linearVelocity;
        if (scraping)
        {
            // Along the wall at the set speed, pressed into it at 0.15 m/s; no yaw from the wall's friction.
            body.linearVelocity = holdHeading * holdSpeed + holdSide * 0.15f + Vector3.up * v.y;
            body.angularVelocity = new Vector3(body.angularVelocity.x, 0f, body.angularVelocity.z);
        }
        else body.linearVelocity = holdHeading * holdSpeed + Vector3.up * v.y;
        if (holdNoYaw)
        {
            // A sled under the sliding car: the tyres' side forces would spin and trip it, so its heading and attitude
            // are held (zero yaw rate) until the release.
            body.angularVelocity = Vector3.zero;
            body.rotation = holdRotation;
        }
    }

    /// <summary>After the first impact of a launch the driver brakes hard (8 m/s2) until the car stops, so a car still
    /// rolling after hitting a parked car does not run into it a second time.</summary>
    private void Brake()
    {
        if (impactsAtLaunch < 0 || crash == null) return;
        Rigidbody body = vehicle.Body;
        if (brakeUntil == 0f)
        {
            if (crash.ImpactsRaised == impactsAtLaunch) return;
            brakeUntil = Time.time + 4f;
        }
        if (Time.time > brakeUntil || body.isKinematic)
        {
            impactsAtLaunch = -1;
            return;
        }
        Vector3 v = body.linearVelocity;
        Vector3 flat = new Vector3(v.x, 0f, v.z);
        float speed = flat.magnitude;
        if (speed < 0.05f) return;
        float slower = Mathf.Max(0f, speed - BrakeDeceleration * Time.fixedDeltaTime);
        body.linearVelocity = flat * (slower / speed) + Vector3.up * v.y;
    }

    /// <summary>How far the car can run before its nose is 0.8 m short of the first collider ahead (45 m when clear).</summary>
    private float FreeRun(Vector3 heading)
    {
        Vector3 origin = vehicle.transform.position + Vector3.up * 0.75f;
        Vector3 half = new Vector3(vehicle.HalfWidth * 0.9f, 0.35f, 0.1f);
        RaycastHit[] hits = Physics.BoxCastAll(origin, half, heading, Quaternion.LookRotation(heading, Vector3.up), 60f,
            Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        float best = float.PositiveInfinity;
        Collider first = null;
        foreach (RaycastHit hit in hits)
        {
            if (hit.collider.transform.IsChildOf(transform) || hit.distance <= 0f) continue;
            if (hit.distance < best)
            {
                best = hit.distance;
                first = hit.collider;
            }
        }
        aheadCollider = first;
        if (first == null)
        {
            LastObstacleAhead = "nothing";
            return 45f;
        }
        LastObstacleAhead = first.name + " at " + best.ToString("0.00") + " m";
        return Mathf.Max(0f, best - vehicle.HalfLength + 0.1f - 0.8f);
    }

    // ------------------------------------------------------------------ obstacles

    /// <summary>Removes the bench's obstacle (and the dented parked car with it).</summary>
    public void ClearObstacle()
    {
        if (obstacle != null) Destroy(obstacle);
        obstacle = null;
        obstacleCollider = null;
        aheadCollider = null;
        Current = Target.None;
    }

    private void Place(Target target, Vector3 at, Vector3 heading)
    {
        ClearObstacle();
        Current = target;
        if (target == Target.None) return;
        Vector3 ground = Grounded(at);
        Quaternion facing = Quaternion.LookRotation(heading, Vector3.up);
        switch (target)
        {
            case Target.Wall:
                obstacle = Block("Crash Bench Wall", new Vector3(4f, 2f, 0.5f), new Color(0.55f, 0.55f, 0.53f));
                obstacle.transform.SetPositionAndRotation(ground + Vector3.up * 1f, facing);
                break;
            case Target.Pole:
                obstacle = GameObject.CreatePrimitive(PrimitiveType.Capsule);
                obstacle.name = "Crash Bench Pole";
                obstacle.transform.localScale = new Vector3(0.3f, 1.5f, 0.3f);
                obstacle.transform.SetPositionAndRotation(ground + Vector3.up * 1.5f, facing);
                Paint(obstacle, new Color(0.25f, 0.26f, 0.28f));
                break;
            case Target.Parked:
                obstacle = ParkedCar(ground, facing);
                break;
        }
        obstacleCollider = MainCollider(obstacle);
        Physics.SyncTransforms();
    }

    /// <summary>The obstacle's solid body box when it has one (a parked car, the bus), else its first solid collider.</summary>
    private static Collider MainCollider(GameObject go)
    {
        if (go == null) return null;
        Collider first = null;
        foreach (Collider c in go.GetComponentsInChildren<Collider>())
        {
            if (c.isTrigger) continue;
            if (c.name == "Test Drive Solid Body") return c;
            if (first == null) first = c;
        }
        return first;
    }

    private GameObject Block(string name, Vector3 size, Color colour)
    {
        GameObject block = GameObject.CreatePrimitive(PrimitiveType.Cube);
        block.name = name;
        block.transform.localScale = size;
        Paint(block, colour);
        return block;
    }

    private void Paint(GameObject go, Color colour)
    {
        if (obstacleMaterial == null)
        {
            Shader lit = Shader.Find("Universal Render Pipeline/Lit");
            if (lit != null) obstacleMaterial = new Material(lit) { name = "Crash Bench" };
        }
        if (obstacleMaterial == null) return;
        var block = new MaterialPropertyBlock();
        block.SetColor("_BaseColor", colour);
        MeshRenderer r = go.GetComponent<MeshRenderer>();
        r.sharedMaterial = obstacleMaterial;
        r.SetPropertyBlock(block);
    }

    /// <summary>A parked car: a traffic model with a solid body box and 1300 kg on the handbrake (friction 0.6), named
    /// so the crash intake classes it as a car and dents it too.</summary>
    private GameObject ParkedCar(Vector3 ground, Quaternion facing)
    {
        GameObject model = Resources.Load<GameObject>(ParkedModel);
        GameObject car;
        if (model != null) car = Instantiate(model);
        else
        {
            car = GameObject.CreatePrimitive(PrimitiveType.Cube);
            car.transform.localScale = new Vector3(1.8f, 1.4f, 4.4f);
            Object.Destroy(car.GetComponent<Collider>());
        }
        car.name = "Parked Bench Car";
        car.transform.SetPositionAndRotation(ground, facing);
        Bounds local = new Bounds();
        bool found = false;
        foreach (MeshFilter filter in car.GetComponentsInChildren<MeshFilter>(true))
        {
            if (filter.sharedMesh == null) continue;
            Bounds b = TestDriveWheelRig.CarBox(car.transform.worldToLocalMatrix * filter.transform.localToWorldMatrix, filter.sharedMesh.bounds);
            if (!found) { local = b; found = true; }
            else local.Encapsulate(b);
        }
        if (!found) local = new Bounds(new Vector3(0f, 0.7f, 0f), new Vector3(1.8f, 1.4f, 4.4f));
        // Stand the model on the ground.
        car.transform.position = ground - car.transform.up * local.min.y;
        var boxObject = new GameObject("Test Drive Solid Body");
        boxObject.transform.SetParent(car.transform, false);
        BoxCollider box = boxObject.AddComponent<BoxCollider>();
        float bottom = local.min.y + 0.02f;
        box.center = new Vector3(local.center.x, (bottom + local.max.y) * 0.5f, local.center.z);
        box.size = new Vector3(local.size.x * 0.96f, Mathf.Max(0.3f, local.max.y - bottom), local.size.z * 0.97f);
        box.sharedMaterial = new PhysicsMaterial("Crash Bench Handbrake")
        {
            dynamicFriction = 0.6f, staticFriction = 0.6f, bounciness = 0f,
            frictionCombine = PhysicsMaterialCombine.Average, bounceCombine = PhysicsMaterialCombine.Minimum
        };
        Rigidbody body = car.AddComponent<Rigidbody>();
        body.mass = 1300f;
        body.centerOfMass = new Vector3(local.center.x, 0.55f, local.center.z);
        body.angularDamping = 0.6f;
        body.interpolation = RigidbodyInterpolation.Interpolate;
        return car;
    }

    /// <summary>+1 when the model's headlamps are on its +Z side, -1 when on its -Z side, 0 when it has none.</summary>
    private static float FrontSign(Transform root)
    {
        float head = 0f, tail = 0f;
        foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
        {
            string n = t.name;
            float z = root.InverseTransformPoint(t.position).z;
            if (n.IndexOf("Headlight", System.StringComparison.OrdinalIgnoreCase) >= 0) head += z;
            else if (n.IndexOf("Taillight", System.StringComparison.OrdinalIgnoreCase) >= 0) tail += z;
        }
        return Mathf.Sign(head - tail) * (head == tail ? 0f : 1f);
    }

    /// <summary>The city bus: a dynamic 9000 kg body with a box fitted to its meshes, on the handbrake, named so the
    /// crash intake classes it as a (heavy) car.</summary>
    private GameObject Bus(Vector3 ground, Quaternion facing)
    {
        GameObject model = Resources.Load<GameObject>(HeavyModel);
        GameObject bus;
        if (model != null) bus = Instantiate(model);
        else
        {
            bus = GameObject.CreatePrimitive(PrimitiveType.Cube);
            bus.transform.localScale = new Vector3(2.5f, 3f, 10f);
            Object.Destroy(bus.GetComponent<Collider>());
            Paint(bus, new Color(0.8f, 0.6f, 0.1f));
        }
        bus.name = "Parked Bench Bus";
        bus.transform.SetPositionAndRotation(ground, facing);
        Bounds local = new Bounds();
        bool found = false;
        Matrix4x4 toRoot = bus.transform.worldToLocalMatrix;
        foreach (MeshFilter filter in bus.GetComponentsInChildren<MeshFilter>(true))
        {
            if (filter.sharedMesh == null) continue;
            Bounds b = filter.sharedMesh.bounds;
            Matrix4x4 m = toRoot * filter.transform.localToWorldMatrix;
            for (int c = 0; c < 8; c++)
            {
                Vector3 corner = b.center + Vector3.Scale(b.extents, new Vector3((c & 1) == 0 ? -1f : 1f, (c & 2) == 0 ? -1f : 1f, (c & 4) == 0 ? -1f : 1f));
                Vector3 p = m.MultiplyPoint3x4(corner);
                if (!found) { local = new Bounds(p, Vector3.zero); found = true; }
                else local.Encapsulate(p);
            }
        }
        if (!found) local = new Bounds(new Vector3(0f, 1.5f, 0f), new Vector3(2.5f, 3f, 10f));
        bus.transform.position = ground - bus.transform.up * local.min.y;
        var boxObject = new GameObject("Test Drive Solid Body");
        boxObject.transform.SetParent(bus.transform, false);
        BoxCollider box = boxObject.AddComponent<BoxCollider>();
        float bottom = local.min.y + 0.02f;
        box.center = new Vector3(local.center.x, (bottom + local.max.y) * 0.5f, local.center.z);
        box.size = new Vector3(local.size.x, Mathf.Max(0.3f, local.max.y - bottom), local.size.z);
        if (handbrake == null)
            handbrake = new PhysicsMaterial("Crash Bench Bus Handbrake")
            {
                dynamicFriction = 0.6f, staticFriction = 0.6f, bounciness = 0f,
                frictionCombine = PhysicsMaterialCombine.Average, bounceCombine = PhysicsMaterialCombine.Minimum
            };
        box.sharedMaterial = handbrake;
        Rigidbody body = bus.AddComponent<Rigidbody>();
        body.mass = HeavyMass;
        body.centerOfMass = new Vector3(local.center.x, local.min.y + 0.9f, local.center.z);
        body.angularDamping = 0.6f;
        body.interpolation = RigidbodyInterpolation.Interpolate;
        return bus;
    }

    /// <summary>The roll ramp: a wedge (static convex collider) whose pivot is the middle of its foot.</summary>
    private GameObject Ramp()
    {
        if (rampMesh == null)
        {
            float w = RampWidth * 0.5f, l = RampLength, h = RampHeight;
            Vector3 a = new Vector3(-w, 0f, 0f), b = new Vector3(w, 0f, 0f), c = new Vector3(-w, 0f, l), d = new Vector3(w, 0f, l);
            Vector3 e = new Vector3(-w, h, l), f = new Vector3(w, h, l);
            Vector3[] tri =
            {
                a, e, f, a, f, b,   // the slope
                c, d, f, c, f, e,   // the back
                a, c, e,            // the left side
                b, f, d,            // the right side
                a, b, d, a, d, c    // the bottom
            };
            var indices = new int[tri.Length];
            for (int i = 0; i < indices.Length; i++) indices[i] = i;
            rampMesh = new Mesh { name = "Crash Bench Roll Ramp" };
            rampMesh.vertices = tri;
            rampMesh.triangles = indices;
            rampMesh.RecalculateNormals();
            rampMesh.RecalculateBounds();
        }
        var ramp = new GameObject("Crash Bench Roll Ramp");
        ramp.AddComponent<MeshFilter>().sharedMesh = rampMesh;
        ramp.AddComponent<MeshRenderer>();
        Paint(ramp, new Color(0.62f, 0.5f, 0.2f));
        MeshCollider collider = ramp.AddComponent<MeshCollider>();
        collider.convex = true;
        collider.sharedMesh = rampMesh;
        return ramp;
    }

    private Vector3 Grounded(Vector3 p)
    {
        RaycastHit[] hits = Physics.RaycastAll(new Vector3(p.x, 8f, p.z), Vector3.down, 30f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        float best = float.PositiveInfinity, y = p.y;
        foreach (RaycastHit hit in hits)
        {
            if (hit.collider.transform.IsChildOf(transform) || (obstacle != null && hit.collider.transform.IsChildOf(obstacle.transform))) continue;
            if (hit.point.y > 2f || hit.distance >= best) continue;
            best = hit.distance;
            y = hit.point.y;
        }
        return new Vector3(p.x, y, p.z);
    }

    // ------------------------------------------------------------------ readout

    private void OnGUI()
    {
        if (!ShowReadout || vehicle == null) return;
        TestDriveDeform deform = GetComponent<TestDriveDeform>();
        TestDriveCrash crash = GetComponent<TestDriveCrash>();
        int frame = deform != null ? deform.Last.Frame : -1;
        if (frame != readoutFrame || readout.Length == 0)
        {
            readoutFrame = frame;
            var sb = new System.Text.StringBuilder();
            sb.Append("CRASH BENCH  F5 wall  F6 pole  F7 parked car  (Shift 20, Ctrl 60, else 40 km/h; Alt front-left)  F8 repair  F9 hide\n");
            sb.Append("F1 offset 64  F2 side pole 32  F3 rear 30  F4 bus 20  F12 building 50  Alt+F12 roll 40 km/h (Shift 20, Ctrl 60)  F10 flip\n");
            if (crash != null)
                sb.Append("impact: dv ").Append(crash.LastDeltaV.ToString("0.0")).Append(" m/s  class ").Append(crash.LastClass)
                  .Append("  other ").Append(crash.LastOther != null ? crash.LastOther.name : "-").Append("  span ").Append(crash.LastHalfSpan.ToString("0.00"))
                  .Append(" m  intake ").Append(crash.LastCloseMs.ToString("0.00")).Append(" ms  scrapes ").Append(crash.ScrapesRaised).Append('\n');
            if (deform != null)
            {
                TestDriveDeform.Report r = deform.Last;
                sb.Append("deform: D ").Append(r.Depth.ToString("0.000")).Append(" m  R ").Append(r.Radius.ToString("0.00"))
                  .Append("  moved ").Append(r.Moved).Append(" vertices, ").Append(r.Groups).Append(" groups  job ")
                  .Append(r.JobMs >= 0f ? r.JobMs.ToString("0.00") + " ms" : "async").Append("  main ").Append(r.MainMs.ToString("0.00"))
                  .Append(" ms\ncrush F ").Append(deform.CrushFront.ToString("0.00")).Append(" R ").Append(deform.CrushRear.ToString("0.00"))
                  .Append(" L ").Append(deform.CrushLeft.ToString("0.00")).Append(" R ").Append(deform.CrushRight.ToString("0.00"))
                  .Append(" m   mesh ").Append(deform.DeformableVertices).Append(" vertices in ").Append(deform.DeformableMeshes).Append(" meshes");
            }
            sb.Append("\nlaunch ").Append(LaunchKmh.ToString("0")).Append(" km/h, released at ").Append(ReleaseKmh.ToString("0.0")).Append(" km/h; ahead ").Append(LastObstacleAhead);
            readout = sb.ToString();
        }
        GUI.color = Color.white;
        GUI.Box(new Rect(10f, 10f, 820f, 112f), GUIContent.none);
        GUI.Label(new Rect(16f, 14f, 810f, 108f), readout);
    }
}
#endif
