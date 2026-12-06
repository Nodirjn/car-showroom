using System.Collections.Generic;
using UnityEngine;
using Stopwatch = System.Diagnostics.Stopwatch;

/// <summary>
/// Crash intake of the test car (build step 600): turns the physics contacts of the car's body colliders into impacts
/// on <see cref="TestDriveCrashBus"/>. The first contact opens a 60 ms window in which the impulses add up (dv = the
/// summed impulse vector / mass) and the contact points gather into at most three clusters (per collider); then one event goes out with
/// the point where the strongest cluster's collider hit (the impulse-weighted centre of its clusters), a direction into
/// the car (the contact normal blended with the relative velocity), the dv and the class of what was hit (wall, pole,
/// car or anything else). Hitting a traffic or parked car also raises the mirrored
/// event for that car. While the car slides along something faster than 1.5 m/s, a scrape tick goes out every 70 ms.
/// Contacts low on the body (kerbs, which belong to the wheel colliders) and ground contacts are ignored. Severity is the
/// listeners' call: below 1 m/s a tick, 1 to 2.5 a scuff, 2.5 and above a dent. Nothing here allocates per contact.
/// </summary>
[DisallowMultipleComponent]
public sealed class TestDriveCrash : MonoBehaviour
{
    private const float Window = 0.06f, ClusterRadius = 0.35f, ScrapeEvery = 0.07f, ScrapeSlip = 1.5f, MinimumDeltaV = 0.25f;
    // The body collider's bottom face is at WheelRadius * 0.62 too: contacts on its lower edge (a wall, a pole, another
    // car's bumper) sit right at that height, so they are kept within this tolerance; real kerb strikes are lower.
    private const float FloorTolerance = 0.03f;
    // Once the car no longer closes on what it hit (approach below this, m/s, before a step), that step's contact impulse
    // only holds it there (spinning wheels still push it on): it is left out of the dv.
    private const float RestingSpeed = 0.3f;
    private const float TrafficMass = 1350f, HeavyMass = 9000f, TrafficDentDeltaV = 2.5f;
    private static readonly string[] HeavyWords = { "bus", "fire", "garbage", "tow", "ambulance", "utility" };

    private struct Cluster
    {
        public Vector3 pointSum;     // car space, weighted by impulse
        public float weight;         // summed impulse magnitude
        public Vector3 normalSum;    // world, into the car, weighted by impulse
        public int count;
        public int collider;         // instance id of the collider the contacts are with
    }

    private enum Shape : byte { Other, Box, Capsule, Sphere, Mesh }

    private struct OtherInfo
    {
        public Shape shape;
        public bool isStatic;
        public Transform carRoot;
        public float carMass;
        public float poleRadius;
    }

    private TestDriveVehicle vehicle;
    private Rigidbody body;
    private float floorY = 0.2f;
    private readonly ContactPoint[] contacts = new ContactPoint[16];
    private readonly Cluster[] clusters = new Cluster[3];
    private int clusterCount;
    private bool open;
    private float openedAt;
    private Vector3 windowImpulse;
    private float restingImpulse;
    private Collider strongestOther;
    private Rigidbody strongestBody;
    private float strongestImpulse;
    private Vector3 relativeVelocity;
    private Vector3 contactMin, contactMax;
    private float lastScrape = -10f;
    private Vector3 velocityBefore, lastStepVelocity;
    private float filteredLow, filteredGround;
    private readonly Dictionary<int, OtherInfo> others = new Dictionary<int, OtherInfo>(128);

    // The half span of the last wall impact, read by the deformer for the same event.
    private static Transform spanCar;
    private static float spanHalf = 0.5f;

    /// <summary>Lateral half width of the contact patch of the impact just raised for this car (walls), in metres.</summary>
    public static float HalfSpanFor(Transform car, Vector3 point) => car == spanCar ? spanHalf : 0.5f;

    // Diagnostics for the crash bench and the checks.
    public int ImpactsRaised { get; private set; }
    public int ScrapesRaised { get; private set; }
    public float LastDeltaV { get; private set; }
    public TestDriveCrashClass LastClass { get; private set; }
    public Collider LastOther { get; private set; }
    public float LastHalfSpan { get; private set; }
    /// <summary>Main-thread time of the last impact in the intake itself, the bus listeners left out (ms).</summary>
    public float LastCloseMs { get; private set; }
    /// <summary>Main-thread time the crash-bus listeners took for the last impact (ms), the deformer included.</summary>
    public float LastRaiseMs { get; private set; }
    /// <summary>Speed along the impact direction just before the window opened and when it closed (m/s), and the
    /// summed impulse of the contacts left out as kerb strikes or ground (N s), for the checks.</summary>
    public float LastSpeedBefore { get; private set; }
    public float LastSpeedAfter { get; private set; }
    public float LastFilteredLow { get; private set; }
    public float LastFilteredGround { get; private set; }
    /// <summary>Impulse of the window's steps after the car had stopped closing on what it hit (N s), left out of dv.</summary>
    public float LastRestingImpulse { get; private set; }
    /// <summary>Time the other car's deformer took to set up on this hit (its first), ms; 0 when it was ready.</summary>
    public float LastTrafficSetupMs { get; private set; }
    public int StayCallbacks { get; private set; }
    public int StaySliding { get; private set; }
    public float LastImpactTime { get; private set; } = -10f;
    public Vector3 LastPoint { get; private set; }
    public Vector3 LastDirection { get; private set; }

    /// <summary>Diagnostics for the crash checks: while on, the managed bytes allocated on the main thread inside the crash
    /// intake (contact callbacks, the impact and every bus listener it calls) and the deformer (scheduling, picking up
    /// and uploading) add up in <see cref="ProbedBytes"/>; nested measurements count once. The byte count comes from
    /// <see cref="AllocatedBytes"/> when the checks set it (a running count within the frame, such as the profiler's
    /// 'GC Allocated In Frame' counter), else from GC.GetAllocatedBytesForCurrentThread.</summary>
    public static bool ProbeAllocations;
    public static long ProbedBytes;
    /// <summary>Probed code regions, and how many of them allocated.</summary>
    public static int ProbedRegions, AllocatingRegions;
    public static System.Func<long> AllocatedBytes;
    private static int probeDepth, probeFrame;

    private static long ReadAllocated() => AllocatedBytes != null ? AllocatedBytes() : System.GC.GetAllocatedBytesForCurrentThread();

    internal static long ProbeBegin()
    {
        if (!ProbeAllocations) return 0;
        if (probeDepth++ != 0) return 0;
        probeFrame = Time.frameCount;
        return ReadAllocated();
    }

    internal static void ProbeEnd(long begin)
    {
        if (probeDepth == 0) return;
        if (--probeDepth != 0 || !ProbeAllocations) return;
        long bytes = ReadAllocated() - begin;
        // A per-frame count starts again at 0 with the next frame: a region never spans frames, but be safe.
        if (Time.frameCount != probeFrame || bytes < 0) return;
        ProbedRegions++;
        if (bytes == 0) return;
        ProbedBytes += bytes;
        AllocatingRegions++;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        spanCar = null;
        spanHalf = 0.5f;
        ProbeAllocations = false;
        ProbedBytes = 0;
        ProbedRegions = AllocatingRegions = 0;
        AllocatedBytes = null;
        probeDepth = probeFrame = 0;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Register()
    {
        TestDriveCarBuilder.AddBuildStep("P6 crash intake", 600, BuildStep);
    }

    /// <summary>Build step 600: crash intake on the test car (and the crash bench in editor and development builds).</summary>
    private static void BuildStep(TestDriveCarBuildInfo info)
    {
        if (info.Root == null || info.Vehicle == null) return;
        TestDriveCrash crash = info.Root.GetComponent<TestDriveCrash>();
        if (crash == null) crash = info.Root.gameObject.AddComponent<TestDriveCrash>();
        crash.vehicle = info.Vehicle;
        crash.body = info.Vehicle.Body;
        crash.floorY = info.WheelRadius * 0.62f - FloorTolerance;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        if (info.Root.GetComponent<TestDriveCrashBench>() == null) info.Root.gameObject.AddComponent<TestDriveCrashBench>();
#endif
    }

    // ------------------------------------------------------------------ contacts

    private void OnCollisionEnter(Collision collision)
    {
        long probe = ProbeBegin();
        Collect(collision, true);
        ProbeEnd(probe);
    }

    private void OnCollisionStay(Collision collision)
    {
        long probe = ProbeBegin();
        Collect(collision, false);
        ProbeEnd(probe);
    }

    private void Collect(Collision collision, bool enter)
    {
        if (body == null) return;
        int count = collision.GetContacts(contacts);
        if (count == 0) return;
        Vector3 centre = body.worldCenterOfMass;
        Vector3 relative = collision.relativeVelocity;
        Collider other = collision.collider;
        if (!enter) StayCallbacks++;

        // Ground and kerb contacts out first.
        int valid = 0;
        for (int i = 0; i < count; i++)
        {
            ContactPoint c = contacts[i];
            if (Mathf.Abs(c.normal.y) > 0.75f) continue;
            if (transform.InverseTransformPoint(c.point).y < floorY) continue;
            valid++;
        }
        if (valid == 0)
        {
            if (open) Filtered(count);
            return;
        }

        if (enter && !open)
        {
            open = true;
            openedAt = Time.fixedTime;
            velocityBefore = lastStepVelocity;
            windowImpulse = Vector3.zero;
            restingImpulse = 0f;
            filteredLow = filteredGround = 0f;
            clusterCount = 0;
            strongestImpulse = -1f;
            strongestOther = null;
            strongestBody = null;
            contactMin = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
            contactMax = -contactMin;
        }

        int otherId = other != null ? other.GetInstanceID() : 0;
        Vector3 stepImpulse = Vector3.zero;
        float bestSlip = 0f, slipWeight = 0f;
        Vector3 slipPoint = Vector3.zero, slipNormal = Vector3.zero;
        for (int i = 0; i < count; i++)
        {
            ContactPoint c = contacts[i];
            if (Mathf.Abs(c.normal.y) > 0.75f)
            {
                if (open) filteredGround += c.impulse.magnitude;
                continue;
            }
            Vector3 local = transform.InverseTransformPoint(c.point);
            if (local.y < floorY)
            {
                if (open) filteredLow += c.impulse.magnitude;
                continue;
            }
            Vector3 inward = c.normal;
            if (Vector3.Dot(inward, centre - c.point) < 0f) inward = -inward;
            // The impulse on the car points into it.
            Vector3 impulse = c.impulse;
            if (Vector3.Dot(impulse, inward) < 0f) impulse = -impulse;
            stepImpulse += impulse;
            if (open) AddContact(local, c.impulse.magnitude, inward, otherId);
            Vector3 tangential = relative - Vector3.Dot(relative, inward) * inward;
            float slip = tangential.magnitude;
            bestSlip = Mathf.Max(bestSlip, slip);
            if (slip > ScrapeSlip)
            {
                // The sliding contacts' centre: a box sliding along a wall touches it at the corners of the overlap.
                float w = c.impulse.magnitude + 1e-3f;
                slipPoint += c.point * w;
                slipNormal += inward * w;
                slipWeight += w;
            }
        }
        float stepMagnitude = stepImpulse.magnitude;
        if (open)
        {
            // Closing speed before this step, along this step's impulse: the impact phase, or a car held against a wall.
            Rigidbody otherBody = collision.rigidbody;
            Vector3 closing = lastStepVelocity - (otherBody != null ? otherBody.linearVelocity : Vector3.zero);
            float approach = stepMagnitude > 1e-6f ? -Vector3.Dot(closing, stepImpulse / stepMagnitude) : 0f;
            if (enter || approach > RestingSpeed) windowImpulse += stepImpulse;
            else restingImpulse += stepMagnitude;
            if (stepMagnitude > strongestImpulse)
            {
                strongestImpulse = stepMagnitude;
                strongestOther = other;
                strongestBody = collision.rigidbody;
                relativeVelocity = relative;
            }
        }

        // A sustained slide: a scrape tick every 70 ms.
        if (!enter && bestSlip > ScrapeSlip && slipWeight > 0f)
        {
            StaySliding++;
            slipPoint /= slipWeight;
            slipNormal = slipNormal.sqrMagnitude > 1e-12f ? slipNormal.normalized : (centre - slipPoint).normalized;
            if (Time.fixedTime - lastScrape >= ScrapeEvery - 1e-4f)
            {
                lastScrape = Time.fixedTime;
                ScrapesRaised++;
                TestDriveCrashBus.Raise(new TestDriveCrashEvent
                {
                    Car = transform,
                    Vehicle = vehicle,
                    Point = slipPoint,
                    Direction = slipNormal,
                    DeltaV = stepMagnitude / body.mass,
                    Slip = bestSlip,
                    Class = Classify(other, slipNormal),
                    Other = other,
                    OtherBody = collision.rigidbody,
                    Scrape = true
                });
            }
        }
    }

    private void Filtered(int count)
    {
        for (int i = 0; i < count; i++)
        {
            ContactPoint c = contacts[i];
            if (Mathf.Abs(c.normal.y) > 0.75f) filteredGround += c.impulse.magnitude;
            else filteredLow += c.impulse.magnitude;
        }
    }

    private void AddContact(Vector3 local, float impulse, Vector3 inward, int collider)
    {
        contactMin = Vector3.Min(contactMin, local);
        contactMax = Vector3.Max(contactMax, local);
        float weight = Mathf.Max(impulse, 1e-3f);
        int best = -1, nearest = -1;
        float bestDistance = float.PositiveInfinity, nearestDistance = float.PositiveInfinity;
        for (int k = 0; k < clusterCount; k++)
        {
            Vector3 centre = clusters[k].pointSum / clusters[k].weight;
            float distance = (centre - local).sqrMagnitude;
            if (distance < nearestDistance)
            {
                nearestDistance = distance;
                nearest = k;
            }
            if (clusters[k].collider == collider && distance < bestDistance)
            {
                bestDistance = distance;
                best = k;
            }
        }
        // Same collider within the cluster radius joins; otherwise a new cluster while there is room; otherwise the
        // nearest cluster takes it.
        if (best < 0 || bestDistance > ClusterRadius * ClusterRadius)
        {
            if (clusterCount < clusters.Length)
            {
                best = clusterCount++;
                clusters[best] = new Cluster { collider = collider };
            }
            else best = best >= 0 ? best : nearest;
        }
        clusters[best].pointSum += local * weight;
        clusters[best].weight += weight;
        clusters[best].normalSum += inward * weight;
        clusters[best].count++;
    }

    private void FixedUpdate()
    {
        if (open && Time.fixedTime - openedAt >= Window - 1e-4f)
        {
            long probe = ProbeBegin();
            Close();
            ProbeEnd(probe);
        }
        // The velocity before this step's contacts, for the next window's diagnostics.
        if (body != null) lastStepVelocity = body.linearVelocity;
    }

    // ------------------------------------------------------------------ the impact

    private void Close()
    {
        long start = Stopwatch.GetTimestamp();
        open = false;
        if (body == null || clusterCount == 0) return;
        // dv: the window's summed contact impulse on the car over its mass, the momentum the hit took out.
        float momentum = windowImpulse.magnitude;
        float dv = momentum / body.mass;
        if (dv < MinimumDeltaV) return;

        // The strongest cluster names what was hit; the impact point is the impulse-weighted centre of every cluster
        // on that collider (a box face meets a wall or a bumper at four corners: their centre is where it hit).
        int strongest = 0;
        for (int k = 1; k < clusterCount; k++)
            if (clusters[k].weight > clusters[strongest].weight) strongest = k;
        int hitCollider = clusters[strongest].collider;
        Vector3 pointSum = Vector3.zero, normalSum = Vector3.zero;
        float weight = 0f;
        for (int k = 0; k < clusterCount; k++)
        {
            if (clusters[k].collider != hitCollider) continue;
            pointSum += clusters[k].pointSum;
            normalSum += clusters[k].normalSum;
            weight += clusters[k].weight;
        }
        Vector3 local = pointSum / weight;
        Vector3 point = transform.TransformPoint(local);
        Vector3 centre = body.worldCenterOfMass;
        Vector3 inward = normalSum.sqrMagnitude > 1e-8f ? normalSum.normalized : (centre - point).normalized;
        if (Vector3.Dot(inward, centre - point) < 0f) inward = -inward;
        Vector3 velocity = relativeVelocity;
        if (Vector3.Dot(velocity, inward) < 0f) velocity = -velocity;
        Vector3 along = velocity.sqrMagnitude > 1e-4f ? velocity.normalized : inward;
        Vector3 direction = (0.65f * inward + 0.35f * along).normalized;
        Vector3 tangential = relativeVelocity - Vector3.Dot(relativeVelocity, inward) * inward;

        // Half span of the contact patch across the impact direction (car space), measured from the impact point.
        Vector3 d = transform.InverseTransformDirection(direction);
        float half = 0f;
        for (int k = 0; k < 8; k++)
        {
            Vector3 corner = new Vector3((k & 1) == 0 ? contactMin.x : contactMax.x, (k & 2) == 0 ? contactMin.y : contactMax.y,
                (k & 4) == 0 ? contactMin.z : contactMax.z);
            Vector3 rel = corner - local;
            half = Mathf.Max(half, (rel - Vector3.Dot(rel, d) * d).magnitude);
        }
        spanCar = transform;
        spanHalf = half;

        Collider other = strongestOther;
        TestDriveCrashClass kind = Classify(other, direction);
        LastDeltaV = dv;
        LastClass = kind;
        LastOther = other;
        LastHalfSpan = half;
        LastImpactTime = Time.time;
        LastPoint = point;
        LastDirection = direction;
        LastSpeedBefore = -Vector3.Dot(velocityBefore, direction);
        LastSpeedAfter = -Vector3.Dot(body.linearVelocity, direction);
        LastFilteredLow = filteredLow;
        LastFilteredGround = filteredGround;
        LastRestingImpulse = restingImpulse;
        ImpactsRaised++;
        long raiseStart = Stopwatch.GetTimestamp();
        TestDriveCrashBus.Raise(new TestDriveCrashEvent
        {
            Car = transform,
            Vehicle = vehicle,
            Point = point,
            Direction = direction,
            DeltaV = dv,
            Slip = tangential.magnitude,
            Class = kind,
            Other = other,
            OtherBody = strongestBody,
            Scrape = false
        });
        long raised = Stopwatch.GetTimestamp() - raiseStart, setup = 0;

        // The other car takes the same hit the other way round.
        if (kind == TestDriveCrashClass.Car && other != null)
        {
            OtherInfo info = Info(other);
            if (info.carRoot != null)
            {
                float otherDv = momentum / info.carMass;
                if (otherDv >= TrafficDentDeltaV)
                {
                    long setupStart = Stopwatch.GetTimestamp();
                    TestDriveDeform.EnsureTraffic(info.carRoot);
                    setup = Stopwatch.GetTimestamp() - setupStart;
                }
                long mirrorStart = Stopwatch.GetTimestamp();
                TestDriveCrashBus.Raise(new TestDriveCrashEvent
                {
                    Car = info.carRoot,
                    Vehicle = null,
                    Point = point,
                    Direction = -direction,
                    DeltaV = otherDv,
                    Slip = tangential.magnitude,
                    Class = TestDriveCrashClass.Car,
                    Other = vehicle != null && vehicle.BodyBox != null ? vehicle.BodyBox : null,
                    OtherBody = body,
                    Scrape = false
                });
                raised += Stopwatch.GetTimestamp() - mirrorStart;
            }
        }
        LastRaiseMs = (float)(raised * 1000.0 / Stopwatch.Frequency);
        LastTrafficSetupMs = (float)(setup * 1000.0 / Stopwatch.Frequency);
        LastCloseMs = (float)((Stopwatch.GetTimestamp() - start - raised - setup) * 1000.0 / Stopwatch.Frequency);
    }

    // ------------------------------------------------------------------ what was hit

    private TestDriveCrashClass Classify(Collider other, Vector3 direction)
    {
        if (other == null) return TestDriveCrashClass.Generic;
        OtherInfo info = Info(other);
        if (info.carRoot != null) return TestDriveCrashClass.Car;
        if (info.poleRadius > 0f) return TestDriveCrashClass.Pole;
        if (!info.isStatic || (info.shape != Shape.Box && info.shape != Shape.Mesh)) return TestDriveCrashClass.Generic;
        // A wall: wider than 1 m across the impact.
        Vector3 across = Vector3.Cross(Vector3.up, direction);
        if (across.sqrMagnitude < 1e-4f) across = Vector3.Cross(Vector3.forward, direction);
        across.Normalize();
        float width;
        if (info.shape == Shape.Box)
        {
            var box = (BoxCollider)other;
            Transform t = box.transform;
            Vector3 s = t.lossyScale;
            Vector3 e = new Vector3(Mathf.Abs(box.size.x * s.x), Mathf.Abs(box.size.y * s.y), Mathf.Abs(box.size.z * s.z)) * 0.5f;
            width = 2f * (Mathf.Abs(Vector3.Dot(t.right, across)) * e.x + Mathf.Abs(Vector3.Dot(t.up, across)) * e.y +
                          Mathf.Abs(Vector3.Dot(t.forward, across)) * e.z);
        }
        else
        {
            Vector3 e = other.bounds.extents;
            width = 2f * (Mathf.Abs(across.x) * e.x + Mathf.Abs(across.y) * e.y + Mathf.Abs(across.z) * e.z);
        }
        return width > 1f ? TestDriveCrashClass.Wall : TestDriveCrashClass.Generic;
    }

    /// <summary>What does not change about a collider, worked out once (names allocate) and cached.</summary>
    private OtherInfo Info(Collider other)
    {
        int id = other.GetInstanceID();
        OtherInfo info;
        if (others.TryGetValue(id, out info)) return info;
        info = new OtherInfo { shape = Shape.Other, carMass = TrafficMass };
        if (other is BoxCollider) info.shape = Shape.Box;
        else if (other is CapsuleCollider) info.shape = Shape.Capsule;
        else if (other is SphereCollider) info.shape = Shape.Sphere;
        else if (other is MeshCollider) info.shape = Shape.Mesh;
        Rigidbody attached = other.attachedRigidbody;
        info.isStatic = attached == null || attached.isKinematic;

        ExteriorTrafficCarAgent agent = other.GetComponentInParent<ExteriorTrafficCarAgent>(true);
        if (agent != null) info.carRoot = agent.transform;
        else
            for (Transform t = other.transform; t != null; t = t.parent)
                if (t.name.StartsWith("Parked"))
                {
                    // A static-batched parked car cannot move or deform: it is hit as a fixed obstacle.
                    if (!TestDriveTrafficCrash.IsStaticBatched(t)) info.carRoot = t;
                    break;
                }
        if (info.carRoot != null)
        {
            if (Heavy(info.carRoot.name)) info.carMass = HeavyMass;
            else
                for (int i = 0; i < info.carRoot.childCount; i++)
                    if (Heavy(info.carRoot.GetChild(i).name)) { info.carMass = HeavyMass; break; }
        }
        else
        {
            Vector3 s = other.transform.lossyScale;
            float horizontal = Mathf.Max(Mathf.Abs(s.x), Mathf.Abs(s.z));
            if (info.shape == Shape.Capsule)
            {
                float r = ((CapsuleCollider)other).radius * horizontal;
                if (r < 0.45f) info.poleRadius = r;
            }
            else if (info.shape == Shape.Sphere)
            {
                float r = ((SphereCollider)other).radius * Mathf.Max(horizontal, Mathf.Abs(s.y));
                if (r < 0.45f) info.poleRadius = r;
            }
            else if (info.shape == Shape.Box)
            {
                var box = (BoxCollider)other;
                Vector3 e = new Vector3(Mathf.Abs(box.size.x * s.x), Mathf.Abs(box.size.y * s.y), Mathf.Abs(box.size.z * s.z)) * 0.5f;
                if (e.x < 0.6f && e.y < 0.6f && e.z < 0.6f) info.poleRadius = Mathf.Max(0.03f, Mathf.Min(e.x, e.z));
            }
            else if (info.isStatic)
            {
                // A post, trunk or lamp standard of any shape: narrow and tall.
                Vector3 size = other.bounds.size;
                if (size.x < 0.9f && size.z < 0.9f && size.y > 1.2f) info.poleRadius = Mathf.Max(0.03f, Mathf.Min(size.x, size.z) * 0.5f);
            }
        }
        others[id] = info;
        return info;
    }

    private static bool Heavy(string name)
    {
        for (int i = 0; i < HeavyWords.Length; i++)
            if (name.IndexOf(HeavyWords[i], System.StringComparison.OrdinalIgnoreCase) >= 0) return true;
        return false;
    }
}
