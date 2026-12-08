using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// What a traffic or parked car does when the test car hits it.
/// Before the hit (each FixedUpdate, the moving traffic and the parked cars within 12 m of the test car): a 2D swept
/// box test (closest approach within 0.35 s, then a separating-axis test of the two footprints, the test car's grown by
/// 0.15 m) predicts the contact, and the car is armed: its agent stops driving it and it becomes a real dynamic body
/// (<see cref="TestDriveTraffic.Arm"/>: 1350 kg, 9000 kg for a bus, fire engine, garbage truck, tow truck, ambulance or
/// utility van; 1300 kg on the handbrake for a parked car) whose velocity is held at its own speed and heading, rolling
/// free, until something touches it (its solid box grown by 3 cm overlaps the test car's crush boxes, or its velocity was
/// pushed off by 0.3 m/s), so the physics engine exchanges momentum between the two real masses. At most 2
/// armed cars on the headset and 6 on desktop. If nothing touches it within 1 s it goes back to its route. Rolling free
/// after the hit its tyres still grip sideways (F = -m v_lat / 0.25 s, at most 0.8 g), so it does not skate.
/// On the hit (the crash intake's mirrored event, Vehicle null, raised after the deformation has dented it): the agent
/// stays off (and halts), the hazard lights come on, the lamp rules break or flicker its lamps
/// (<see cref="TestDriveCarGlass.ForTraffic"/>), and after half a second's reaction its wheels brake (friction 0.75,
/// 0.9 static). Once it stands still on its wheels (under 0.2 m/s and 0.2 rad/s with 3 of its 4 wheel spheres on the
/// ground and clear of the test car, for 1 s; 3 s for a parked car) it becomes a kinematic wreck, and stays registered as a
/// <see cref="TestDriveTraffic.Mover"/>, so the other cars queue behind it or pass it. One that is not on its wheels 12 s
/// after the hit stays a dynamic body and is left to sleep (never frozen in the air).
/// Tow: once the visitor is more than 60 m away and the wreck is outside their view (dot below 0.3), it is repaired
/// (dents, lamps, hazards) and put back on its route at the waypoint farthest from every other car, out of view, to
/// drive on; a parked car goes back to its bay. When the drive ends every wreck is towed at once.
/// </summary>
public sealed class TestDriveTrafficCrash : MonoBehaviour
{
    private const float ScanRange = 12f, Lookahead = 0.35f, Grow = 0.15f, AgentHalfWidth = 0.95f;
    private const float CarMass = 1350f, HeavyMass = 9000f, ParkedMass = 1300f;
    private const float StopSpeed = 0.2f, StopTime = 1f, ParkedStopTime = 3f, NoContactTime = 1f;
    private const float TowDistance = 60f, TowDot = 0.3f, ReactionTime = 0.5f;
    private const int QuestArmed = 2, DesktopArmed = 6;
    private static readonly string[] HeavyWords = { "bus", "fire", "garbage", "tow", "ambulance", "utility" };

    /// <summary>Momentum exchange on: cars are armed before the hit. Off: the minimum response (a hit car stops dead).</summary>
    public static bool FullResponse = true;

    public enum Phase { Armed, Hit, Wreck }

    public sealed class Car
    {
        public Transform root;
        public ExteriorTrafficCarAgent agent;
        public bool parked, heavy;
        public Phase phase;
        public Rigidbody body;
        public float halfLength, halfWidth;
        public Vector3 heading;
        public float speedAtArm, armedAt, stillFor, hitAt;
        public bool contact, braking;
        public TestDriveTraffic.Mover mover;
        public Vector3 restPosition;
        public Quaternion restRotation;
        public int hits;
        public float maxDv;
        public BoxCollider solid;           // its 'Test Drive Solid Body'
        public bool resting;                // not grounded at the timeout: left dynamic to sleep
    }

    /// <summary>A hit car's sideways tyre grip while it rolls free: F = -m v_lat / 0.25 s, at most 0.8 m g.</summary>
    private const float LateralTime = 0.25f, LateralMaxG = 0.8f;
    /// <summary>The armed car's solid box grows by this much for the touch test against the test car's crush boxes.</summary>
    private const float TouchGrow = 0.03f;
    private const float StopAngular = 0.2f, HitTimeout = 12f;

    private static TestDriveTrafficCrash instance;
    private static TestDriveVehicle testCar;

    private readonly List<Car> cars = new List<Car>();
    private readonly List<Transform> parked = new List<Transform>();
    private readonly Dictionary<Transform, Car> byRoot = new Dictionary<Transform, Car>();

    /// <summary>Diagnostics for the checks.</summary>
    public static int Armings { get; private set; }
    public static int Disarmings { get; private set; }
    public static int Tows { get; private set; }
    public static int Wrecks { get; private set; }
    /// <summary>The last thing the response did, formatted on demand (the crash bus listener must not build strings).</summary>
    public static string LastEvent
    {
        get
        {
            if (lastWhat == What.None) return string.Empty;
            string car = lastCar != null ? lastCar.name : "a car";
            switch (lastWhat)
            {
                case What.Hit: return car + " hit at dv " + lastValue.ToString("0.0") + " m/s (" + lastPhase + ")";
                case What.Wreck: return car + " is a wreck at (" + lastAt.x.ToString("0.0") + ", " + lastAt.z.ToString("0.0") + ")";
                case What.Armed: return car + " armed at " + lastValue.ToString("0.0") + " m/s";
                default: return car + " towed to " + lastWhere;
            }
        }
    }

    private enum What { None, Hit, Wreck, Armed, Towed }
    private static What lastWhat;
    private static Transform lastCar;
    private static float lastValue;
    private static Phase lastPhase;
    private static Vector3 lastAt;
    private static string lastWhere = string.Empty;

    private static void Note(What what, Transform car, float value, Phase phase, Vector3 at)
    {
        lastWhat = what;
        lastCar = car;
        lastValue = value;
        lastPhase = phase;
        lastAt = at;
    }
    public static TestDriveTrafficCrash Instance => instance;
    /// <summary>True while the crash response owns this city car (armed, hit or a wreck awaiting its tow).</summary>
    public static bool Holds(Transform car) => instance != null && car != null && instance.byRoot.ContainsKey(car);

    /// <summary>True when the car was static-batched (TestDriveCity.Batch): its drawn mesh can no longer move or deform,
    /// so it is a fixed obstacle, not a car to arm, dent or decal.</summary>
    public static bool IsStaticBatched(Transform car)
    {
        foreach (MeshRenderer r in car.GetComponentsInChildren<MeshRenderer>(true))
            if (r.isPartOfStaticBatch) return true;
        return false;
    }
    public IReadOnlyList<Car> Cars => cars;
    public static bool Quest => QualitySettings.GetQualityLevel() <= 1 || Application.platform == RuntimePlatform.Android;

    // ------------------------------------------------------------------ registration

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        instance = null;
        testCar = null;
        FullResponse = true;
        Armings = Disarmings = Tows = Wrecks = 0;
        lastWhat = What.None;
        lastCar = null;
        lastWhere = string.Empty;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Register()
    {
        TestDriveManager.DriveStarted -= OnDriveStarted;
        TestDriveManager.DriveStarted += OnDriveStarted;
        TestDriveManager.DriveEnded -= OnDriveEnded;
        TestDriveManager.DriveEnded += OnDriveEnded;
    }

    private static void OnDriveStarted(TestDriveVehicle car)
    {
        testCar = car;
        if (instance == null)
        {
            var go = new GameObject("Test Drive Traffic Crash");
            instance = go.AddComponent<TestDriveTrafficCrash>();
        }
        instance.enabled = true;
        instance.CollectParked();
    }

    private static void OnDriveEnded()
    {
        if (instance != null)
        {
            instance.ReleaseAll();
            instance.enabled = false;
        }
        testCar = null;
    }

    private void OnEnable()
    {
        TestDriveCrashBus.Impact += OnImpact;
    }

    private void OnDisable()
    {
        TestDriveCrashBus.Impact -= OnImpact;
    }

    private void OnDestroy()
    {
        if (instance == this) instance = null;
    }

    private void CollectParked()
    {
        parked.Clear();
        GameObject exterior = GameObject.Find("Exterior Environment");
        var roots = new List<Transform>();
        if (exterior != null) roots.Add(exterior.transform);
        GameObject city = GameObject.Find("City Expansion");
        if (city != null) roots.Add(city.transform);
        foreach (Transform r in roots)
            foreach (Transform t in r.GetComponentsInChildren<Transform>(true))
                if ((t.name == "Parked Customer Vehicle" || t.name == "Parked Car") && !IsStaticBatched(t) && !parked.Contains(t)) parked.Add(t);
    }

    // ------------------------------------------------------------------ the hit

    /// <summary>The crash intake's mirrored event: this car was hit by the test car. No allocation after its first hit.</summary>
    private void OnImpact(TestDriveCrashEvent e)
    {
        if (e.Vehicle != null || e.Car == null || e.Scrape) return;
        Car c = Get(e.Car);
        if (c == null) return;
        c.hits++;
        c.maxDv = Mathf.Max(c.maxDv, e.DeltaV);
        if (c.agent != null)
        {
            if (c.agent.enabled) c.agent.enabled = false;
            c.agent.Halt();
        }
        TestDriveLampState lamps = TestDriveLampState.Of(c.root);
        if (lamps != null && !c.parked) lamps.Hazard = true;
        TestDriveCarGlass glass = TestDriveCarGlass.ForTraffic(c.root);
        if (glass != null) glass.Hit(e);
        Note(What.Hit, c.root, e.DeltaV, c.phase, Vector3.zero);
        if (c.phase == Phase.Armed)
        {
            // Touched: the physics carries it on; its driver brakes after a moment's reaction (FixedUpdate).
            c.contact = true;
            c.phase = Phase.Hit;
            c.hitAt = Time.time;
            c.stillFor = 0f;
            c.braking = c.parked;
        }
        else if (c.phase == Phase.Hit)
        {
            c.hitAt = Time.time;
            c.resting = false;
        }
        else if (c.phase == Phase.Wreck && c.mover == null) Wreck(c);
    }

    /// <summary>The state of a city car, made on its first hit or arming (null for anything that is not a city car).</summary>
    private Car Get(Transform root)
    {
        if (byRoot.TryGetValue(root, out Car c)) return c;
        ExteriorTrafficCarAgent agent = root.GetComponent<ExteriorTrafficCarAgent>();
        bool isParked = agent == null && root.name.StartsWith("Parked");
        if (agent == null && (!isParked || IsStaticBatched(root))) return null;
        c = new Car
        {
            root = root, agent = agent, parked = isParked, heavy = Heavy(root), phase = Phase.Wreck,
            restPosition = root.position, restRotation = root.rotation
        };
        if (TestDriveTraffic.LocalBox(root, out Bounds box))
        {
            c.halfLength = box.extents.z;
            c.halfWidth = Mathf.Max(box.extents.x, 0.8f);
        }
        else
        {
            c.halfLength = 2.3f;
            c.halfWidth = AgentHalfWidth;
        }
        if (agent != null) c.halfWidth = AgentHalfWidth;
        cars.Add(c);
        byRoot[root] = c;
        return c;
    }

    private static bool Heavy(Transform root)
    {
        for (int i = 0; i < HeavyWords.Length; i++)
            if (root.name.IndexOf(HeavyWords[i], System.StringComparison.OrdinalIgnoreCase) >= 0) return true;
        for (int k = 0; k < root.childCount; k++)
            for (int i = 0; i < HeavyWords.Length; i++)
                if (root.GetChild(k).name.IndexOf(HeavyWords[i], System.StringComparison.OrdinalIgnoreCase) >= 0) return true;
        return false;
    }

    /// <summary>Stands still: kinematic, registered as a mover so the others queue or pass.</summary>
    private void Wreck(Car c)
    {
        if (TestDriveTraffic.IsHeld(c.root)) TestDriveTraffic.Release(c.root);
        c.body = null;
        c.phase = Phase.Wreck;
        if (c.mover == null)
        {
            c.mover = new TestDriveTraffic.Mover { Root = c.root, HalfLength = c.halfLength, HalfWidth = c.halfWidth };
            TestDriveTraffic.Register(c.mover);
        }
        else
        {
            c.mover.Body = null;
            c.mover.Root = c.root;
            c.mover.ManualVelocity = Vector3.zero;
        }
        Wrecks++;
        Note(What.Wreck, c.root, 0f, Phase.Wreck, c.root.position);
    }

    // ------------------------------------------------------------------ arming

    private void FixedUpdate()
    {
        if (testCar == null || !testCar.isActiveAndEnabled || testCar.Body == null) return;
        float dt = Time.fixedDeltaTime;
        float now = Time.time;
        // Armed and hit cars.
        int armed = 0;
        for (int i = 0; i < cars.Count; i++)
        {
            Car c = cars[i];
            if (c.root == null) continue;
            if (c.phase == Phase.Armed)
            {
                armed++;
                if (c.body == null || c.body.isKinematic) { Disarm(c); continue; }
                Vector3 v = c.body.linearVelocity;
                // Touching the test car (its solid box grown by 3 cm against the crush boxes), or pushed since the last
                // step: from now on the physics carries it, or the hold would make it an unmoving wall (a 9000 kg bus
                // only deviates by 0.3 m/s at 2700 N s per step).
                Vector3 target = c.heading * c.speedAtArm;
                if (TouchesTestCar(c) || new Vector2(v.x - target.x, v.z - target.z).sqrMagnitude > 0.3f * 0.3f)
                {
                    c.contact = true;
                    c.phase = Phase.Hit;
                    c.hitAt = now;
                    c.stillFor = 0f;
                    c.braking = c.parked;
                    continue;
                }
                // Held at its own speed and heading, no yaw, until something touches it.
                c.body.linearVelocity = c.heading * c.speedAtArm + Vector3.up * v.y;
                Vector3 w = c.body.angularVelocity;
                c.body.angularVelocity = new Vector3(w.x, 0f, w.z);
                if (now - c.armedAt > NoContactTime) Disarm(c);
            }
            else if (c.phase == Phase.Hit)
            {
                if (c.resting) continue;
                armed++;
                // An armed parked car the test car passed without touching or moving it: released, not a wreck to tow.
                if (c.parked && c.hits == 0 && now - c.armedAt > ParkedStopTime &&
                    (Ground(c.root.position) - Ground(c.restPosition)).sqrMagnitude < 0.05f * 0.05f)
                {
                    Disarm(c);
                    continue;
                }
                if (!c.braking && now - c.hitAt > ReactionTime)
                {
                    c.braking = true;
                    TestDriveTraffic.SetGrip(c.root, 1);
                }
                if (c.body == null) { Wreck(c); continue; }
                int grounded = TestDriveTraffic.GroundedWheels(c.root);
                // Rolling free its tyres still grip sideways, so a hit car does not skate.
                if (!c.braking && grounded >= 2) LateralGrip(c);
                // A wreck freezes only at rest on its wheels and clear of the test car (never in the air).
                bool still = c.body.linearVelocity.magnitude < StopSpeed && c.body.angularVelocity.magnitude < StopAngular && grounded >= 3 &&
                             !TouchesTestCar(c);
                c.stillFor = still ? c.stillFor + dt : 0f;
                if (c.stillFor >= (c.parked ? ParkedStopTime : StopTime)) Wreck(c);
                else if (now - c.hitAt > HitTimeout)
                {
                    // Not on its wheels by now (on its side, on its roof): it stays a dynamic body and is left to sleep.
                    if (grounded >= 3 && !TouchesTestCar(c)) Wreck(c);
                    else
                    {
                        c.resting = true;
                        Note(What.Wreck, c.root, 0f, Phase.Hit, c.root.position);
                    }
                }
            }
        }
        if (!FullResponse) return;
        int budget = Quest ? QuestArmed : DesktopArmed;
        if (armed >= budget) return;

        Rigidbody body = testCar.Body;
        Vector3 p0 = Ground(body.position), v0 = body.linearVelocity;
        v0.y = 0f;
        Vector3 f0 = Flat(testCar.transform.forward);
        float hl0 = testCar.HalfLength + Grow, hw0 = testCar.HalfWidth + Grow;
        if (v0.sqrMagnitude < 0.25f) return;
        List<ExteriorTrafficCarAgent> agents = ExteriorTrafficCarAgent.Active;
        for (int i = 0; i < agents.Count && armed < budget; i++)
        {
            ExteriorTrafficCarAgent a = agents[i];
            if (a == null || !a.isActiveAndEnabled) continue;
            Transform t = a.transform;
            Vector3 p1 = Ground(t.position);
            if ((p1 - p0).sqrMagnitude > ScanRange * ScanRange) continue;
            Vector3 heading = a.Heading;
            Vector3 v1 = heading * a.Speed;
            byRoot.TryGetValue(t, out Car known);
            float hl1 = known != null ? known.halfLength : 2.25f;
            if (!Predict(p0, v0, f0, hl0, hw0, p1, v1, heading, hl1, AgentHalfWidth)) continue;
            if (Arm(t, a, heading, a.Speed)) armed++;
        }
        for (int i = 0; i < parked.Count && armed < budget; i++)
        {
            Transform t = parked[i];
            if (t == null || !t.gameObject.activeInHierarchy) continue;
            Vector3 p1 = Ground(t.position);
            if ((p1 - p0).sqrMagnitude > ScanRange * ScanRange) continue;
            if (byRoot.TryGetValue(t, out Car known) && known.phase != Phase.Wreck) continue;
            float hl1 = known != null ? known.halfLength : 2.2f, hw1 = known != null ? known.halfWidth : 0.9f;
            if (!Predict(p0, v0, f0, hl0, hw0, p1, Vector3.zero, Flat(t.forward), hl1, hw1)) continue;
            if (Arm(t, null, Flat(t.forward), 0f)) armed++;
        }
    }

    /// <summary>F = -m v_lat / 0.25 s across the car, at most 0.8 m g.</summary>
    private static void LateralGrip(Car c)
    {
        Rigidbody body = c.body;
        Transform t = c.root;
        Vector3 right = t.right;
        if (t.up.y < 0.7f) return;
        float lateral = Vector3.Dot(body.linearVelocity, right);
        float m = body.mass;
        float force = Mathf.Clamp(-m * lateral / LateralTime, -LateralMaxG * m * 9.81f, LateralMaxG * m * 9.81f);
        body.AddForce(right * force);
    }

    /// <summary>
    /// True when the car's solid box, grown by 3 cm, overlaps the test car's lower crush boxes (their union) or its
    /// cabin box: two oriented-box tests. No allocation.
    /// </summary>
    private bool TouchesTestCar(Car c)
    {
        if (testCar == null) return false;
        if (c.solid == null)
        {
            Transform solid = c.root.Find("Test Drive Solid Body");
            c.solid = solid != null ? solid.GetComponent<BoxCollider>() : null;
            if (c.solid == null) return false;
        }
        IReadOnlyList<BoxCollider> boxes = testCar.CrushBoxes;
        if (boxes == null || boxes.Count == 0) return false;
        Transform a = c.solid.transform;
        Vector3 aCentre = a.TransformPoint(c.solid.center);
        Vector3 aScale = a.lossyScale;
        Vector3 aHalf = new Vector3(Mathf.Abs(c.solid.size.x * aScale.x), Mathf.Abs(c.solid.size.y * aScale.y), Mathf.Abs(c.solid.size.z * aScale.z)) * 0.5f +
                        new Vector3(TouchGrow, TouchGrow, TouchGrow);
        Transform car = testCar.transform;
        // the lower boxes' union (car space) and the cabin box
        Bounds lower = new Bounds();
        bool any = false;
        BoxCollider cabin = null;
        for (int i = 0; i < boxes.Count; i++)
        {
            BoxCollider b = boxes[i];
            if (b == null) continue;
            if (i == (int)TestDriveRegion.Cabin) { cabin = b; continue; }
            var bb = new Bounds(b.center, b.size);
            if (!any) { lower = bb; any = true; } else lower.Encapsulate(bb);
        }
        if (any && ObbOverlap(aCentre, a.rotation, aHalf, car.TransformPoint(lower.center), car.rotation, lower.extents)) return true;
        return cabin != null && ObbOverlap(aCentre, a.rotation, aHalf, car.TransformPoint(cabin.center), car.rotation, cabin.size * 0.5f);
    }

    /// <summary>Separating-axis test of two oriented boxes (15 axes).</summary>
    private static bool ObbOverlap(Vector3 ca, Quaternion ra, Vector3 ha, Vector3 cb, Quaternion rb, Vector3 hb)
    {
        Vector3 a0 = ra * Vector3.right, a1 = ra * Vector3.up, a2 = ra * Vector3.forward;
        Vector3 b0 = rb * Vector3.right, b1 = rb * Vector3.up, b2 = rb * Vector3.forward;
        Vector3 d = cb - ca;
        for (int i = 0; i < 15; i++)
        {
            Vector3 axis;
            if (i < 3) axis = i == 0 ? a0 : i == 1 ? a1 : a2;
            else if (i < 6) axis = i == 3 ? b0 : i == 4 ? b1 : b2;
            else
            {
                int k = i - 6;
                Vector3 u = k / 3 == 0 ? a0 : k / 3 == 1 ? a1 : a2;
                Vector3 w = k % 3 == 0 ? b0 : k % 3 == 1 ? b1 : b2;
                axis = Vector3.Cross(u, w);
                if (axis.sqrMagnitude < 1e-8f) continue;
            }
            float ra2 = ha.x * Mathf.Abs(Vector3.Dot(a0, axis)) + ha.y * Mathf.Abs(Vector3.Dot(a1, axis)) + ha.z * Mathf.Abs(Vector3.Dot(a2, axis));
            float rb2 = hb.x * Mathf.Abs(Vector3.Dot(b0, axis)) + hb.y * Mathf.Abs(Vector3.Dot(b1, axis)) + hb.z * Mathf.Abs(Vector3.Dot(b2, axis));
            if (Mathf.Abs(Vector3.Dot(d, axis)) > ra2 + rb2) return false;
        }
        return true;
    }

    /// <summary>A position on the ground plane (y dropped).</summary>
    private static Vector3 Ground(Vector3 p) => new Vector3(p.x, 0f, p.z);

    /// <summary>A direction on the ground plane, normalised.</summary>
    private static Vector3 Flat(Vector3 v)
    {
        v.y = 0f;
        float m = v.magnitude;
        return m > 1e-5f ? v / m : Vector3.forward;
    }

    /// <summary>Closest approach of the two footprints within <see cref="Lookahead"/>, then a separating-axis test there.</summary>
    public static bool Predict(Vector3 p0, Vector3 v0, Vector3 f0, float hl0, float hw0, Vector3 p1, Vector3 v1, Vector3 f1, float hl1, float hw1)
    {
        Vector3 r = p1 - p0, v = v1 - v0;
        float vv = v.sqrMagnitude;
        float t = vv > 1e-6f ? Mathf.Clamp(-Vector3.Dot(r, v) / vv, 0f, Lookahead) : 0f;
        Vector3 a = p0 + v0 * t, b = p1 + v1 * t;
        Vector2 ca = new Vector2(a.x, a.z), cb = new Vector2(b.x, b.z);
        Vector2 fa = new Vector2(f0.x, f0.z), ra = new Vector2(f0.z, -f0.x);
        Vector2 fb = new Vector2(f1.x, f1.z), rb = new Vector2(f1.z, -f1.x);
        Vector2 d = cb - ca;
        return OverlapOn(d, fa, fa, ra, hl0, hw0, fb, rb, hl1, hw1) && OverlapOn(d, ra, fa, ra, hl0, hw0, fb, rb, hl1, hw1) &&
               OverlapOn(d, fb, fa, ra, hl0, hw0, fb, rb, hl1, hw1) && OverlapOn(d, rb, fa, ra, hl0, hw0, fb, rb, hl1, hw1);
    }

    /// <summary>True when the two boxes overlap along <paramref name="axis"/> (no separation there).</summary>
    private static bool OverlapOn(Vector2 d, Vector2 axis, Vector2 fa, Vector2 ra, float hla, float hwa, Vector2 fb, Vector2 rb, float hlb, float hwb)
    {
        float ea = Mathf.Abs(Vector2.Dot(fa, axis)) * hla + Mathf.Abs(Vector2.Dot(ra, axis)) * hwa;
        float eb = Mathf.Abs(Vector2.Dot(fb, axis)) * hlb + Mathf.Abs(Vector2.Dot(rb, axis)) * hwb;
        return Mathf.Abs(Vector2.Dot(d, axis)) <= ea + eb;
    }

    private bool Arm(Transform root, ExteriorTrafficCarAgent agent, Vector3 heading, float speed)
    {
        Car c = Get(root);
        if (c == null || c.phase != Phase.Wreck || c.mover != null && agent != null) return false;
        if (agent != null) agent.enabled = false;
        float mass = c.parked ? ParkedMass : c.heavy ? HeavyMass : CarMass;
        Rigidbody body = TestDriveTraffic.Arm(root, mass, c.parked ? 2 : 0);
        if (body == null)
        {
            if (agent != null) agent.enabled = true;
            return false;
        }
        c.body = body;
        c.heading = heading;
        c.speedAtArm = speed;
        c.armedAt = Time.time;
        c.contact = false;
        c.stillFor = 0f;
        c.phase = Phase.Armed;
        c.resting = false;
        if (!c.parked) body.linearVelocity = heading * speed;
        if (c.mover == null)
        {
            c.mover = new TestDriveTraffic.Mover { Body = body, HalfLength = c.halfLength, HalfWidth = c.halfWidth };
            TestDriveTraffic.Register(c.mover);
        }
        else c.mover.Body = body;
        // A parked car on its handbrake simply waits to be hit.
        if (c.parked) { c.phase = Phase.Hit; c.hitAt = Time.time; c.contact = true; c.braking = true; }
        Armings++;
        Note(What.Armed, root, speed, Phase.Armed, root.position);
        return true;
    }

    /// <summary>Nothing touched it: back to its route as it was.</summary>
    private void Disarm(Car c)
    {
        TestDriveTraffic.Release(c.root);
        c.body = null;
        if (c.mover != null) { TestDriveTraffic.Unregister(c.mover); c.mover = null; }
        c.phase = Phase.Wreck;
        Disarmings++;
        if (c.agent != null && c.hits == 0)
        {
            // Wheels on its lane again: the agent drives on from here at the speed it had.
            c.agent.enabled = true;
            Forget(c);
        }
        else if (c.hits > 0) Wreck(c);
        else Forget(c);
    }

    private void Forget(Car c)
    {
        cars.Remove(c);
        byRoot.Remove(c.root);
    }

    // ------------------------------------------------------------------ tow

    private float nextTowCheck;

    private void Update()
    {
        float now = Time.time;
        if (now < nextTowCheck || cars.Count == 0) return;
        nextTowCheck = now + 0.5f;
        if (!Viewer(out Vector3 eye, out Vector3 look)) return;
        for (int i = cars.Count - 1; i >= 0; i--)
        {
            Car c = cars[i];
            if (c.root == null)
            {
                if (c.mover != null) TestDriveTraffic.Unregister(c.mover);
                byRoot.Remove(c.root);
                cars.RemoveAt(i);
                continue;
            }
            if ((c.phase != Phase.Wreck && !c.resting) || c.mover == null) continue;
            if (!OutOfSight(c.root.position, eye, look)) continue;
            Tow(c, eye, look);
        }
    }

    /// <summary>Where the visitor looks from: the driving camera when seated, else the main camera.</summary>
    private static bool Viewer(out Vector3 eye, out Vector3 look)
    {
        Camera cam = null;
        TestDriveManager m = TestDriveManager.Instance;
        if (m != null && m.TryGetDrive(out TestDriveVehicle _, out Camera view, out bool _)) cam = view;
        if (cam == null) cam = Camera.main;
        if (cam != null)
        {
            eye = cam.transform.position;
            look = cam.transform.forward;
            return true;
        }
        if (testCar != null)
        {
            eye = testCar.transform.position;
            look = testCar.transform.forward;
            return true;
        }
        eye = look = Vector3.zero;
        return false;
    }

    private static bool OutOfSight(Vector3 p, Vector3 eye, Vector3 look)
    {
        Vector3 to = p - eye;
        float d = to.magnitude;
        return d > TowDistance && Vector3.Dot(look, to / Mathf.Max(d, 1e-4f)) < TowDot;
    }

    /// <summary>Repaired and put back: on its route at the waypoint farthest from every other car (out of sight), or a
    /// parked car in its bay.</summary>
    private void Tow(Car c, Vector3 eye, Vector3 look)
    {
        TestDriveTraffic.Release(c.root);
        TestDriveDeform deform = c.root.GetComponent<TestDriveDeform>();
        if (deform != null) deform.RepairAll(false);
        TestDriveCarGlass glass = c.root.GetComponent<TestDriveCarGlass>();
        if (glass != null) glass.RepairAll();
        TestDriveLampState lamps = c.root.GetComponent<TestDriveLampState>();
        if (lamps != null) lamps.Clear();
        if (c.mover != null) { TestDriveTraffic.Unregister(c.mover); c.mover = null; }
        string where;
        if (c.agent != null && Respawn(c, eye, look, out where)) { }
        else
        {
            c.root.SetPositionAndRotation(c.restPosition, c.restRotation);
            if (c.agent != null)
            {
                c.agent.Halt();
                c.agent.SetStartIndex(ExteriorTrafficCarAgent.NearestTargetIndex(c.agent.Route, c.root.position, Flat(c.root.forward)));
                c.agent.enabled = true;
            }
            where = "its own place";
        }
        Physics.SyncTransforms();
        Tows++;
        lastWhere = where;
        Note(What.Towed, c.root, 0f, Phase.Wreck, c.root.position);
        Debug.Log("[Test Drive] Traffic crash: " + LastEvent + " (hit " + c.hits + " times, dv up to " + c.maxDv.ToString("0.0") + " m/s)");
        Forget(c);
    }

    private bool Respawn(Car c, Vector3 eye, Vector3 look, out string where)
    {
        where = string.Empty;
        Transform[] route = c.agent.Route;
        if (route == null || route.Length < 2) return false;
        int best = -1;
        float bestDistance = 0f;
        for (int i = 0; i < route.Length; i++)
        {
            if (route[i] == null) continue;
            Vector3 w = route[i].position;
            if (!OutOfSight(w, eye, look)) continue;
            float nearest = float.MaxValue;
            List<ExteriorTrafficCarAgent> agents = ExteriorTrafficCarAgent.Active;
            for (int k = 0; k < agents.Count; k++)
                if (agents[k] != null && agents[k] != c.agent) nearest = Mathf.Min(nearest, (agents[k].transform.position - w).sqrMagnitude);
            for (int k = 0; k < cars.Count; k++)
                if (cars[k] != c && cars[k].root != null) nearest = Mathf.Min(nearest, (cars[k].root.position - w).sqrMagnitude);
            if (testCar != null) nearest = Mathf.Min(nearest, (testCar.transform.position - w).sqrMagnitude);
            if (nearest > bestDistance) { bestDistance = nearest; best = i; }
        }
        if (best < 0) return false;
        Transform from = route[best], to = route[(best + 1) % route.Length];
        if (to == null) return false;
        Vector3 forward = Flat(to.position - from.position);
        Vector3 at = new Vector3(from.position.x, c.root.position.y, from.position.z);
        c.root.SetPositionAndRotation(at, Quaternion.LookRotation(forward, Vector3.up));
        c.agent.Halt();
        c.agent.SetStartIndex(ExteriorTrafficCarAgent.NearestTargetIndex(route, at, forward));
        c.agent.enabled = true;
        where = "waypoint " + best + " at (" + at.x.ToString("0.0") + ", " + at.z.ToString("0.0") + "), " + Mathf.Sqrt(bestDistance).ToString("0") +
                " m from the nearest car";
        return true;
    }

    /// <summary>The drive is over: every wreck repaired and back on its route, every armed body released.</summary>
    public void ReleaseAll()
    {
        Vector3 eye = Vector3.zero, look = Vector3.forward;
        Viewer(out eye, out look);
        for (int i = cars.Count - 1; i >= 0; i--)
        {
            Car c = cars[i];
            if (c.root == null) { cars.RemoveAt(i); continue; }
            Tow(c, eye + Vector3.up * 10000f, look);
        }
        cars.Clear();
        byRoot.Clear();
        // Every traffic deformer is freed too (also those of cars towed mid-drive): TestDriveNight puts the GLB lamp
        // meshes back after this, so a later hit must clone the mesh that is then shown.
        TestDriveDeform.ReleaseTraffic();
    }

    /// <summary>A status line for logs.</summary>
    public string Status()
    {
        var sb = new System.Text.StringBuilder();
        sb.Append(cars.Count).Append(" cars held (armings ").Append(Armings).Append(", disarmed ").Append(Disarmings).Append(", wrecks ").Append(Wrecks)
          .Append(", tows ").Append(Tows).Append(')');
        foreach (Car c in cars)
        {
            if (c.root == null) continue;
            sb.Append("; ").Append(c.root.name).Append(' ').Append(c.phase).Append(" at (").Append(c.root.position.x.ToString("0.0")).Append(", ")
              .Append(c.root.position.z.ToString("0.0")).Append(")");
            if (c.body != null) sb.Append(" v ").Append(c.body.linearVelocity.magnitude.ToString("0.0"));
        }
        return sb.ToString();
    }
}
