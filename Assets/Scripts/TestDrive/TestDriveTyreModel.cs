using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The test car's tyres, wheels and differentials (owned by <see cref="TestDriveVehicle"/>, stepped in its FixedUpdate).
/// The WheelColliders keep only the suspension and the ground contact (their friction is switched off); every tyre
/// force comes from here and goes in with Rigidbody.AddForceAtPosition at the contact.
///
/// Tyre: a simplified Pacejka magic formula F = D sin(C atan(B s)) on the combined, normalised slip
/// s = |(slip ratio / peak ratio, tan(slip angle) / tan(peak angle))|, so the longitudinal and lateral forces share one
/// friction ellipse; the lateral force peaks at the profile's slip angle (6.5-7.5 deg) and falls only to about 82 % at
/// large slip (a drift plateau, no collapse), a locked or spinning wheel keeps about 77 %. Friction falls slightly with
/// load; weight transfer comes from the suspension (the contact force plus the wheel's own weight), and the forces go
/// in where the contact is now (the WheelCollider's hit is one physics step old). Wheel spin is integrated linearly-implicitly
/// in four sub-steps (stable at any speed) with drive, brake and tyre torques; the driven axle has a limited-slip
/// differential, an all-wheel-drive car an open front differential. Traction control and ABS act per wheel on the
/// slip ratio. At walking pace the tyre force never more than cancels the contact's sliding velocity in one step.
/// No allocation per step.
/// </summary>
public sealed class TestDriveTyreModel
{
    public enum Surface : byte { Unknown, Hard, Soft }

    public sealed class Wheel
    {
        /// <summary>Brake torque (N m, at least 0), set by the vehicle every step.</summary>
        public float BrakeTorque;
        /// <summary>Wheel spin (rad/s, positive rolling forward).</summary>
        public float Omega;
        /// <summary>Traction control and ABS scales (0..1).</summary>
        public float TractionScale = 1f, AbsScale = 1f;
        // Contact, from the last step.
        public bool Grounded;
        public Vector3 Point, Normal, Forward, Side;
        public Surface Ground;
        public float Radius = 0.32f;
        /// <summary>Contact force (N), slip ratio, slip angle (deg), normalised combined slip (1 = the peak).</summary>
        public float Load, SlipRatio, SlipAngle, CombinedSlip;
        /// <summary>Speed (m/s) of the tread sliding over the road.</summary>
        public float SlideSpeed;
        /// <summary>Speed (m/s) of the contact over the ground.</summary>
        public float ContactSpeed;
        /// <summary>Forces (N) along the wheel's heading and to its right.</summary>
        public float LongForce, LatForce;
        /// <summary>Drive torque (N m) that reached this wheel.</summary>
        public float DriveTorque;
        /// <summary>0..1: how hard the tyre slides (tyre marks), and how much it smokes.</summary>
        public float Mark, Smoke;
        internal float staticLoad, massShare, inertia;
    }

    public readonly Wheel[] Wheels;
    public readonly TestDriveHandlingProfile Profile;

    /// <summary>Total drive torque at the wheels (N m, after the gearbox), set by the vehicle every step.</summary>
    public float DriveTorque;
    /// <summary>Overall drive ratio (gear times final drive), 0 when no gear is engaged.</summary>
    public float DriveRatio;
    public bool Handbrake;
    /// <summary>Accelerator (0..1), set by the vehicle every step (Drift mode eases the rear's grip on the throttle).</summary>
    public float Throttle;
    public TestDriveHandlingAssist.Settings Assist = TestDriveHandlingAssist.For(TestDriveHandlingAssist.Mode.Comfort);

    /// <summary>Angle (deg) of the car's velocity to its nose, positive when it moves to the right of the nose.</summary>
    public float DriftAngle { get; private set; }
    /// <summary>The same at the rear axle: the rear slip angle (deg).</summary>
    public float RearSlipAngle { get; private set; }
    /// <summary>Yaw rate (rad/s, positive turning right).</summary>
    public float YawRate { get; private set; }
    /// <summary>Forward speed (m/s) and planar speed (m/s).</summary>
    public float ForwardSpeed { get; private set; }
    public float PlanarSpeed { get; private set; }
    /// <summary>0..1: the hardest sliding tyre, and the tyre squeal level.</summary>
    public float MaxSlide { get; private set; }
    public float Squeal { get; private set; }
    /// <summary>The rear slides more than 10 degrees at speed.</summary>
    public bool Drifting { get; private set; }
    /// <summary>How fast the drift angle grows (deg/s, positive: |angle| grows), smoothed over about 0.05 s.</summary>
    public float DriftAngleRate { get; private set; }

    private readonly TestDriveVehicle vehicle;
    private readonly float lateralB, lateralC, longB, longC, tanPeakAngle;
    private int frontLeft = -1, frontRight = -1, rearLeft = -1, rearRight = -1;
    private float rearAxleZ, frontAxleZ, subStep = 0.003f;
    private readonly float[] vx = new float[4], vy = new float[4], muLoad = new float[4], sumFx = new float[4], sumFy = new float[4];

    private static readonly Dictionary<Collider, Surface> surfaces = new Dictionary<Collider, Surface>(64);

    // ------------------------------------------------------------------ allocation probe (checks only)

    /// <summary>Checks only: while true, the handling code (vehicle step and visuals, tyre marks, smoke, speed effects)
    /// adds the bytes it allocates to <see cref="ProbedBytes"/>, read from <see cref="AllocatedBytes"/> (for example the
    /// running 'GC Allocated In Frame' counter), else from GC.GetAllocatedBytesForCurrentThread.</summary>
    public static bool ProbeAllocations;
    public static long ProbedBytes;
    public static int ProbedRegions, AllocatingRegions;
    /// <summary>Checks only: probed regions left out because they filled the ground-surface cache (the first contact
    /// with a collider reads its name and material name once; later contacts are a dictionary hit).</summary>
    public static int ProbeCacheFills;
    public static System.Func<long> AllocatedBytes;
    /// <summary>Checks only: the probed bytes by region (0 vehicle step and visuals, 1 tyre marks, 2 smoke, 3 speed
    /// effects), and the same regions measured with this thread's own allocation counter (other threads, such as the
    /// audio mixer or the editor, cannot show up in it).</summary>
    public static readonly long[] ProbedBytesByRegion = new long[4];
    public static long ProbedThreadBytes;
    private static int probeFrame;
    private static bool probeMiss;
    private static long probeThreadBegin;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        surfaces.Clear();
        ProbeAllocations = false;
        ProbedBytes = 0;
        ProbedRegions = AllocatingRegions = ProbeCacheFills = 0;
        AllocatedBytes = null;
        probeMiss = false;
        ClearProbe();
    }

    /// <summary>Checks only: zero the probe's counters.</summary>
    public static void ClearProbe()
    {
        ProbedBytes = ProbedThreadBytes = 0;
        ProbedRegions = AllocatingRegions = ProbeCacheFills = 0;
        for (int i = 0; i < ProbedBytesByRegion.Length; i++) ProbedBytesByRegion[i] = 0;
    }

    private static long ReadAllocated() => AllocatedBytes != null ? AllocatedBytes() : System.GC.GetAllocatedBytesForCurrentThread();

    internal static long ProbeBegin()
    {
        if (!ProbeAllocations) return 0;
        probeFrame = Time.frameCount;
        probeMiss = false;
        probeThreadBegin = System.GC.GetAllocatedBytesForCurrentThread();
        return ReadAllocated();
    }

    internal static void ProbeEnd(long begin) => ProbeEnd(begin, 0);

    internal static void ProbeEnd(long begin, int region)
    {
        if (!ProbeAllocations) return;
        long bytes = ReadAllocated() - begin;
        long threadBytes = System.GC.GetAllocatedBytesForCurrentThread() - probeThreadBegin;
        if (Time.frameCount != probeFrame || bytes < 0) return;
        if (probeMiss && bytes > 0)
        {
            ProbeCacheFills++;
            return;
        }
        ProbedRegions++;
        if (threadBytes > 0) ProbedThreadBytes += threadBytes;
        if (bytes <= 0) return;
        ProbedBytes += bytes;
        if (region >= 0 && region < ProbedBytesByRegion.Length) ProbedBytesByRegion[region] += bytes;
        AllocatingRegions++;
    }

    public TestDriveTyreModel(TestDriveVehicle owner, TestDriveHandlingProfile profile)
    {
        vehicle = owner;
        Profile = profile ?? new TestDriveHandlingProfile();
        lateralC = Mathf.Clamp(Profile.LateralShape, 1.05f, 1.9f);
        longC = Mathf.Clamp(Profile.LongitudinalShape, 1.05f, 1.9f);
        // B puts the peak of sin(C atan(B s)) at s = 1.
        lateralB = Mathf.Tan(Mathf.PI / (2f * lateralC));
        longB = Mathf.Tan(Mathf.PI / (2f * longC));
        tanPeakAngle = Mathf.Tan(Mathf.Clamp(Profile.PeakSlipAngle, 2f, 20f) * Mathf.Deg2Rad);
        int count = Mathf.Min(4, owner.Wheels.Count);
        Wheels = new Wheel[count];
        float mass = owner.Body != null ? owner.Body.mass : 1500f;
        float weightFront = owner.Profile != null ? owner.Profile.WeightFront : 0.5f;
        int fronts = 0, rears = 0;
        for (int i = 0; i < count; i++)
        {
            TestDriveVehicle.WheelState ws = owner.Wheels[i];
            if (ws.front) fronts++; else rears++;
        }
        for (int i = 0; i < count; i++)
        {
            TestDriveVehicle.WheelState ws = owner.Wheels[i];
            float share = ws.front ? weightFront / Mathf.Max(1, fronts) : (1f - weightFront) / Mathf.Max(1, rears);
            var w = new Wheel
            {
                Radius = ws.collider != null ? ws.collider.radius : owner.WheelRadius,
                massShare = mass * share,
                staticLoad = mass * share * 9.81f,
                inertia = Profile.WheelInertia
            };
            Wheels[i] = w;
            if (ws.front) { if (ws.left) frontLeft = i; else frontRight = i; }
            else { if (ws.left) rearLeft = i; else rearRight = i; }
            ws.driven = ws.front ? Profile.AllWheelDrive : Profile.FrontDriveShare < 0.99f;
            if (ws.collider != null)
            {
                float z = ws.collider.transform.localPosition.z;
                if (ws.front) frontAxleZ += z / Mathf.Max(1, fronts); else rearAxleZ += z / Mathf.Max(1, rears);
            }
        }
    }

    /// <summary>Wheels roll with the car again (after a teleport or a launch), aids reset.</summary>
    public void SyncSpin()
    {
        Rigidbody body = vehicle.Body;
        for (int i = 0; i < Wheels.Length; i++)
        {
            Wheel w = Wheels[i];
            WheelCollider wc = vehicle.Wheels[i].collider;
            w.Omega = 0f;
            if (body != null && wc != null && !body.isKinematic)
                w.Omega = Vector3.Dot(body.GetPointVelocity(wc.transform.position), vehicle.transform.forward) / Mathf.Max(0.1f, wc.radius);
            w.TractionScale = w.AbsScale = 1f;
            w.Mark = w.Smoke = w.SlideSpeed = w.LongForce = w.LatForce = 0f;
        }
        MaxSlide = Squeal = DriftAngleRate = 0f;
        Drifting = false;
    }

    // ------------------------------------------------------------------ the tyre

    private float Shape(float s, float wx)
    {
        float b = Mathf.Lerp(lateralB, longB, wx), c = Mathf.Lerp(lateralC, longC, wx);
        return Mathf.Sin(c * Mathf.Atan(b * s));
    }

    /// <summary>Combined forces (N): along the heading and to the right, for a slip ratio and tan(slip angle).</summary>
    private void Force(float kappa, float tanAlpha, float muFz, out float fx, out float fy, out float combined)
    {
        float sx = kappa / Profile.PeakSlipRatio, sy = tanAlpha / tanPeakAngle;
        float s2 = sx * sx + sy * sy;
        if (s2 < 1e-10f)
        {
            fx = fy = combined = 0f;
            return;
        }
        float s = Mathf.Sqrt(s2);
        float f = muFz * Shape(s, sx * sx / s2) / s;
        fx = f * sx;
        fy = -f * sy;
        combined = s;
    }

    public static Surface Classify(Collider c)
    {
        if (c == null) return Surface.Unknown;
        if (surfaces.TryGetValue(c, out Surface known)) return known;
        probeMiss = true;
        Surface result = Surface.Hard;
        if (c.attachedRigidbody != null && !c.attachedRigidbody.isKinematic) result = Surface.Unknown;
        else if (Soft(c.gameObject.name)) result = Surface.Soft;
        else
        {
            Renderer r = c.GetComponent<Renderer>();
            Material m = r != null ? r.sharedMaterial : null;
            if (m != null && Soft(m.name)) result = Surface.Soft;
        }
        surfaces[c] = result;
        return result;
    }

    private static bool Soft(string name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        return Has(name, "Grass") || Has(name, "Lawn") || Has(name, "Sand") || Has(name, "Beach") || Has(name, "Soil") || Has(name, "Dirt")
               || Has(name, "Gravel") || (Has(name, "Ground") && !Has(name, "Floor") && !Has(name, "Plinth") && !Has(name, "Test"));
    }

    private static bool Has(string name, string word) => name.IndexOf(word, System.StringComparison.OrdinalIgnoreCase) >= 0;

    // ------------------------------------------------------------------ step

    public void Step(float dt)
    {
        Rigidbody body = vehicle.Body;
        Transform car = vehicle.transform;
        int n = Wheels.Length;
        if (body == null || n == 0 || dt <= 0f) return;

        Vector3 velocity = body.linearVelocity;
        Vector3 local = car.InverseTransformDirection(velocity);
        ForwardSpeed = local.z;
        PlanarSpeed = Mathf.Sqrt(local.x * local.x + local.z * local.z);
        YawRate = Vector3.Dot(body.angularVelocity, car.up);
        bool forward = local.z > 1f;
        float previousDrift = DriftAngle;
        DriftAngle = forward ? Mathf.Atan2(local.x, local.z) * Mathf.Rad2Deg : 0f;
        float growth = forward ? (Mathf.Abs(DriftAngle) - Mathf.Abs(previousDrift)) / dt : 0f;
        DriftAngleRate = Mathf.Lerp(DriftAngleRate, Mathf.Clamp(growth, -400f, 400f), Mathf.Clamp01(dt / 0.05f));
        Vector3 rearLocal = car.InverseTransformDirection(body.GetPointVelocity(car.TransformPoint(new Vector3(0f, 0f, rearAxleZ))));
        RearSlipAngle = forward && rearLocal.z > 0.5f ? Mathf.Atan2(rearLocal.x, rearLocal.z) * Mathf.Rad2Deg : 0f;

        TestDriveHandlingAssist.Settings assist = Assist;
        float lowSpeed = Mathf.Max(0.5f, Profile.LowSpeed);

        // Contacts.
        for (int i = 0; i < n; i++)
        {
            Wheel w = Wheels[i];
            TestDriveVehicle.WheelState ws = vehicle.Wheels[i];
            WheelCollider wc = ws.collider;
            sumFx[i] = sumFy[i] = 0f;
            WheelHit hit = default;
            w.Grounded = wc != null && wc.enabled && wc.gameObject.activeInHierarchy && wc.GetGroundHit(out hit);
            if (wc != null) w.Radius = Mathf.Max(0.1f, wc.radius);
            // Right after a teleport the hit still lies where the car was: no tyre force from there.
            if (w.Grounded)
            {
                float reach = wc.radius + wc.suspensionDistance + 0.75f + velocity.magnitude * dt;
                if ((hit.point - wc.transform.position).sqrMagnitude > reach * reach) w.Grounded = false;
            }
            if (!w.Grounded)
            {
                w.Load = w.SlipRatio = w.SlipAngle = w.CombinedSlip = w.SlideSpeed = w.ContactSpeed = 0f;
                w.Mark = w.Smoke = 0f;
                vx[i] = vy[i] = muLoad[i] = 0f;
                continue;
            }
            Transform t = wc.transform;
            Vector3 normal = hit.normal;
            Vector3 heading = Quaternion.AngleAxis(wc.steerAngle, t.up) * t.forward;
            Vector3 fwd = Vector3.ProjectOnPlane(heading, normal);
            float fwdLength = fwd.magnitude;
            fwd = fwdLength > 1e-4f ? fwd / fwdLength : car.forward;
            Vector3 side = Vector3.Cross(normal, fwd);
            // The ground hit comes from the last simulation step's suspension raycast, made before the body moved on by
            // v dt; the contact has moved with the body since. Left where the raycast found it, it lags v dt behind the
            // wheel (28 cm at 90 km/h and 90 Hz), and the tyre forces applied there add a yaw moment against every turn
            // that grows with speed and with the cornering force: the cars understeered at about 0.75 g whatever the
            // steering did. Carried along with the body it is under the wheel again.
            Vector3 point = hit.point + body.GetPointVelocity(hit.point) * dt;
            Vector3 v = body.GetPointVelocity(point);
            w.Point = point;
            w.Normal = normal;
            w.Forward = fwd;
            w.Side = side;
            w.Ground = Classify(hit.collider);
            vx[i] = Vector3.Dot(v, fwd);
            vy[i] = Vector3.Dot(v, side);
            w.ContactSpeed = Mathf.Sqrt(vx[i] * vx[i] + vy[i] * vy[i]);
            // The suspension force carries the body; the tyre also carries the wheel itself (without it every tyre
            // gripped about 7 % less than the car's weight allows).
            float load = Mathf.Clamp(hit.force + wc.mass * 9.81f, 0f, w.staticLoad * 4f);
            w.Load = load;
            float relative = load / Mathf.Max(1f, w.staticLoad);
            float mu = Profile.Mu * Mathf.Clamp(1f - Profile.LoadSensitivity * (relative - 1f), 0.75f, 1.15f);
            mu *= ws.front ? Profile.FrontGrip * assist.FrontGrip : Profile.RearGrip * assist.RearGrip;
            if (!ws.front && Handbrake) mu *= assist.HandbrakeRearGrip;
            // Drift mode: once the rear slides, the throttle keeps it sliding (the angle is then held by the aids).
            if (!ws.front && Drifting && assist.DriftRearGrip < 1f) mu *= Mathf.Lerp(1f, assist.DriftRearGrip, Mathf.Clamp01(Throttle));
            if (w.Ground == Surface.Soft) mu *= 0.75f;
            mu *= Mathf.Clamp(ws.frictionScale, 0.2f, 1.5f);
            muLoad[i] = mu * load;
        }

        // Reflected engine inertia on the driven wheels.
        int drivenCount = 0;
        for (int i = 0; i < n; i++) if (vehicle.Wheels[i].driven) drivenCount++;
        float reflected = drivenCount > 0 ? Profile.EngineInertia * DriveRatio * DriveRatio / drivenCount : 0f;
        for (int i = 0; i < n; i++)
            Wheels[i].inertia = Profile.WheelInertia + (vehicle.Wheels[i].driven ? Mathf.Min(reflected, 30f) : 0f);

        // Traction control and ABS from the last step's slip.
        for (int i = 0; i < n; i++)
        {
            Wheel w = Wheels[i];
            bool driving = DriveTorque * Mathf.Sign(w.Omega + 1e-3f) > 0f;
            float tcLimit = assist.TractionSlip;
            if (w.Grounded && driving && Mathf.Abs(w.SlipRatio) > tcLimit && w.SlipRatio * Mathf.Sign(DriveTorque) > 0f)
                w.TractionScale = Mathf.Max(0.05f, w.TractionScale - dt * 12f * Mathf.Clamp01((Mathf.Abs(w.SlipRatio) - tcLimit) / tcLimit + 0.2f));
            else w.TractionScale = Mathf.Min(1f, w.TractionScale + dt * 4f);
            bool absActive = w.Grounded && w.BrakeTorque > 0f && PlanarSpeed > 2.2f && !(Handbrake && !vehicle.Wheels[i].front);
            if (absActive && w.SlipRatio < -assist.AbsSlip) w.AbsScale = Mathf.Max(0.15f, w.AbsScale - dt * 25f);
            else w.AbsScale = Mathf.Min(1f, w.AbsScale + dt * 10f);
        }

        // Sub-steps: differentials, wheel spin, tyre forces.
        const int SubSteps = 4;
        float h = dt / SubSteps;
        subStep = h;
        float frontShare = Mathf.Clamp01(Profile.FrontDriveShare * assist.FrontDriveScale);
        for (int step = 0; step < SubSteps; step++)
        {
            SplitAxle(frontLeft, frontRight, DriveTorque * frontShare, true);
            SplitAxle(rearLeft, rearRight, DriveTorque * (1f - frontShare), false);
            for (int i = 0; i < n; i++)
            {
                Wheel w = Wheels[i];
                float torque = w.DriveTorque * w.TractionScale;
                float brake = w.BrakeTorque * w.AbsScale;
                float inertia = Mathf.Max(0.2f, w.inertia);
                float r = w.Radius;
                if (!w.Grounded)
                {
                    // In the air: drive and brake only, with a little bearing drag.
                    float free = w.Omega + h * torque / inertia;
                    float stop = h * brake / inertia;
                    w.Omega = Mathf.Abs(free) <= stop ? 0f : free - Mathf.Sign(free) * stop;
                    w.Omega *= 1f - 0.2f * h;
                    continue;
                }
                float denominator = Mathf.Max(Mathf.Abs(vx[i]), lowSpeed);
                float tanAlpha = vy[i] / denominator;
                Force((w.Omega * r - vx[i]) / denominator, tanAlpha, muLoad[i], out float fx, out float _, out float _);
                // Linearly implicit: the tyre's largest slope stands in for dFx/d(omega), so the spin settles without
                // overshoot at any speed.
                float slope = muLoad[i] * longB * longC / Profile.PeakSlipRatio * r / denominator;
                float a = 1f + h * r * slope / inertia;
                float freeSpin = w.Omega + h * (torque - r * fx) / inertia / a;
                float brakeStep = h * brake / inertia / a;
                w.Omega = Mathf.Abs(freeSpin) <= brakeStep ? 0f : freeSpin - Mathf.Sign(freeSpin) * brakeStep;
                Force((w.Omega * r - vx[i]) / denominator, tanAlpha, muLoad[i], out fx, out float fy, out float _);
                sumFx[i] += fx;
                sumFy[i] += fy;
            }
        }

        // Apply the mean forces; report slips.
        float maxSlide = 0f, squeal = 0f;
        for (int i = 0; i < n; i++)
        {
            Wheel w = Wheels[i];
            if (!w.Grounded)
            {
                w.LongForce = w.LatForce = 0f;
                continue;
            }
            float fx = sumFx[i] / SubSteps, fy = sumFy[i] / SubSteps;
            float m = w.massShare;
            // Never more than cancel the contact's sliding in one step (walking pace, a standstill).
            float stopLat = m * Mathf.Abs(vy[i]) / dt;
            if (Mathf.Abs(fy) > stopLat) fy = Mathf.Sign(fy) * stopLat;
            if (w.Omega == 0f)
            {
                float stopLong = m * Mathf.Abs(vx[i]) / dt;
                if (fx * vx[i] < 0f && Mathf.Abs(fx) > stopLong) fx = Mathf.Sign(fx) * stopLong;
            }
            w.LongForce = fx;
            w.LatForce = fy;
            WheelCollider wc = vehicle.Wheels[i].collider;
            float lift = wc != null ? Mathf.Clamp(wc.forceAppPointDistance, 0f, w.Radius) : 0f;
            body.AddForceAtPosition(w.Forward * fx + w.Side * fy, w.Point + w.Normal * lift);

            float denominator = Mathf.Max(Mathf.Abs(vx[i]), lowSpeed);
            float slipVelocity = w.Omega * w.Radius - vx[i];
            w.SlipRatio = slipVelocity / denominator;
            w.SlipAngle = Mathf.Atan2(vy[i], Mathf.Max(Mathf.Abs(vx[i]), 0.5f)) * Mathf.Rad2Deg;
            float sx = w.SlipRatio / Profile.PeakSlipRatio, sy = (vy[i] / denominator) / tanPeakAngle;
            w.CombinedSlip = Mathf.Sqrt(sx * sx + sy * sy);
            w.SlideSpeed = Mathf.Sqrt(slipVelocity * slipVelocity + vy[i] * vy[i]);
            float beyondPeak = Mathf.Clamp01((w.CombinedSlip - 1.15f) / 0.6f);
            w.Mark = Mathf.Clamp01((w.SlideSpeed - 1.5f) / 5f) * beyondPeak;
            w.Smoke = Mathf.Clamp01((w.SlideSpeed - 3f) / 8f) * beyondPeak * (w.Ground == Surface.Soft ? 0.3f : 1f);
            maxSlide = Mathf.Max(maxSlide, w.Mark);
            if (w.Ground != Surface.Soft)
                squeal = Mathf.Max(squeal, Mathf.Clamp01((w.CombinedSlip - 0.85f) / 1.2f) * Mathf.Clamp01((w.SlideSpeed - 0.6f) / 3f));
        }
        MaxSlide = maxSlide;
        Squeal = squeal;
        Drifting = PlanarSpeed > 5f && Mathf.Abs(RearSlipAngle) > 10f;
    }

    /// <summary>One axle's differential: an open split, with a limited-slip coupling on the driven rear axle (and a light
    /// one on an all-wheel-drive front axle).</summary>
    private void SplitAxle(int left, int right, float torque, bool front)
    {
        if (left < 0 || right < 0)
        {
            if (left >= 0) Wheels[left].DriveTorque = vehicle.Wheels[left].driven ? torque : 0f;
            if (right >= 0) Wheels[right].DriveTorque = vehicle.Wheels[right].driven ? torque : 0f;
            return;
        }
        Wheel l = Wheels[left], r = Wheels[right];
        if (!vehicle.Wheels[left].driven || !vehicle.Wheels[right].driven)
        {
            l.DriveTorque = r.DriveTorque = 0f;
            return;
        }
        // The coupling is explicit within a sub-step: keep it below what the lighter wheel can follow in one sub-step.
        // The mode scales it: a locked rear axle pushes the inner wheel through every steady corner and turns the
        // car out of it (Comfort keeps a light coupling, Drift the full one that keeps both rears spinning).
        float scale = Mathf.Clamp(Assist.LsdScale, 0f, 1.5f);
        float stiffness = Mathf.Min((front ? 15f : Profile.LsdStiffness) * scale, 0.6f * Mathf.Min(l.inertia, r.inertia) / Mathf.Max(1e-4f, subStep));
        float locking = (front ? 20f + 0.1f * Mathf.Abs(torque) : Profile.LsdPreload + Profile.LsdLocking * Mathf.Abs(torque)) * scale;
        float transfer = Mathf.Clamp(stiffness * (l.Omega - r.Omega), -locking, locking);
        l.DriveTorque = torque * 0.5f - transfer;
        r.DriveTorque = torque * 0.5f + transfer;
    }
}
