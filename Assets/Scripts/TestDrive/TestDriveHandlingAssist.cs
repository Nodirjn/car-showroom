using System;
using UnityEngine;

/// <summary>
/// The driving modes and the Forza-like driver aids of the test drive.
///
/// Modes (the kiosk sets one with <see cref="SetMode"/>; desktop: M cycles them while seated):
/// - Comfort (default): very hard to spin. The steering lock shrinks with speed so the front tyres work near their peak,
///   counter-steer catches a sliding rear, stability control holds the yaw rate to what the steering asks for and the
///   drift angle under 7 degrees, traction control keeps the driven wheels near peak slip. A little more grip at both
///   axles and a light limited-slip coupling: about 1.0-1.08 g at full lock (a 15 m junction at 40-45 km/h, a 60 m
///   bend at about 90 km/h); the stability control does not act in a steady corner.
/// - Sport: the rear may slide up to about 20 degrees and is caught; looser traction control.
/// - Drift: easy to start (handbrake or a burst of throttle) and to hold drifts up to about 45 degrees; strong
///   counter-steer, no traction control, throttle holds and grows the angle, a little drive along the slide keeps the
///   speed up.
///
/// All yaw help is a yaw acceleration (as stability control braking single wheels would give) and a throttle cut;
/// the tyres themselves are <see cref="TestDriveTyreModel"/>.
/// </summary>
public static class TestDriveHandlingAssist
{
    public enum Mode { Comfort, Sport, Drift }

    /// <summary>The settings of one mode (all angles in degrees, yaw rates in rad/s).</summary>
    public struct Settings
    {
        /// <summary>0: the legacy speed curve for the steering lock; 1: the lock that keeps the fronts near peak slip.</summary>
        public float SteerAssist;
        /// <summary>Share of the rear slip angle (beyond <see cref="CounterDeadzone"/>) the front wheels steer against.</summary>
        public float CounterSteer, CounterDeadzone;
        /// <summary>Allowed yaw rate: the steering's target times <see cref="YawMargin"/> plus <see cref="YawSlack"/>
        /// (rad/s); YawMargin above 50 switches the yaw-rate limit off.</summary>
        public float YawMargin, YawSlack;
        /// <summary>Drift angle the stability control allows (deg).</summary>
        public float MaxDrift;
        /// <summary>Stability control gain (1/s) and its largest yaw acceleration (rad/s^2).</summary>
        public float EscGain, MaxYawAccel;
        /// <summary>How much of the throttle the stability control takes away when it acts (0..1).</summary>
        public float EscThrottleCut;
        /// <summary>Traction control: the slip ratio a driven wheel may reach (large: off).</summary>
        public float TractionSlip;
        /// <summary>ABS: the slip ratio a braked wheel may reach.</summary>
        public float AbsSlip;
        /// <summary>Axle grip multipliers (balance) and the rear grip while the handbrake is pulled.</summary>
        public float FrontGrip, RearGrip, HandbrakeRearGrip;
        /// <summary>Drift mode: drive along the slide at full throttle (m/s^2), and the gain (1/s^2) that pulls the
        /// drift angle toward the throttle's target angle (<see cref="HoldAngleLow"/>..<see cref="HoldAngleHigh"/>).</summary>
        public float DriftPush, AngleHold, HoldAngleLow, HoldAngleHigh;
        /// <summary>Counter-steer rate (road-wheel degrees per second).</summary>
        public float CounterRate;
        /// <summary>Drift mode: rear grip at full throttle while the rear slides (1: no change).</summary>
        public float DriftRearGrip;
        /// <summary>Share of an all-wheel-drive car's front torque kept (Drift sends most of it to the rear, like a
        /// track mode).</summary>
        public float FrontDriveScale;
        /// <summary>Scale of the limited-slip coupling (1: the car's own; Comfort keeps it light so the locked rear axle
        /// does not push the car wide through steady corners).</summary>
        public float LsdScale;
        /// <summary>Drift mode: damping (1/s) of the drift angle's growth while the throttle holds the angle.</summary>
        public float HoldDamping;
    }

    private static Mode current = Mode.Comfort;

    /// <summary>The driving mode in force (Comfort by default).</summary>
    public static Mode Current => current;

    /// <summary>Raised after the mode changes.</summary>
    public static event Action<Mode> ModeChanged;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        current = Mode.Comfort;
        ModeChanged = null;
    }

    public static void SetMode(Mode mode)
    {
        if (mode == current) return;
        current = mode;
        Action<Mode> handlers = ModeChanged;
        if (handlers != null) handlers(mode);
    }

    /// <summary>Comfort, Sport, Drift, Comfort...; returns the new mode.</summary>
    public static Mode Cycle()
    {
        SetMode(current == Mode.Comfort ? Mode.Sport : current == Mode.Sport ? Mode.Drift : Mode.Comfort);
        return current;
    }

    public static string Name(Mode mode, bool uzbek = false)
    {
        switch (mode)
        {
            case Mode.Sport: return "Sport";
            case Mode.Drift: return uzbek ? "Drift" : "Drift";
            default: return uzbek ? "Qulay" : "Comfort";
        }
    }

    /// <summary>One line for the kiosk or a toast.</summary>
    public static string Description(Mode mode, bool uzbek = false)
    {
        switch (mode)
        {
            case Mode.Sport:
                return uzbek ? "Orqa g‘ildiraklar sirpanadi, tizim ushlab qoladi" : "The rear slides, the car catches it";
            case Mode.Drift:
                return uzbek ? "Oson drift: qo‘l tormozi yoki gaz bilan boshlang" : "Easy drifts: start with the handbrake or throttle";
            default:
                return uzbek ? "Barqaror va xavfsiz, aylanib ketmaydi" : "Stable and safe, very hard to spin";
        }
    }

    public static Settings For(Mode mode)
    {
        switch (mode)
        {
            case Mode.Sport:
                return new Settings
                {
                    SteerAssist = 0.85f, CounterSteer = 0.55f, CounterDeadzone = 6f, YawMargin = 1.45f, YawSlack = 0.1f,
                    MaxDrift = 20f, EscGain = 6f, MaxYawAccel = 5f, EscThrottleCut = 0.6f, TractionSlip = 0.3f, AbsSlip = 0.16f,
                    FrontGrip = 1.02f, RearGrip = 1f, HandbrakeRearGrip = 0.85f, DriftPush = 0f, AngleHold = 0f,
                    HoldAngleLow = 0f, HoldAngleHigh = 0f, CounterRate = 300f, DriftRearGrip = 1f, FrontDriveScale = 0.8f,
                    LsdScale = 0.7f, HoldDamping = 0f
                };
            case Mode.Drift:
                return new Settings
                {
                    SteerAssist = 0.7f, CounterSteer = 0.9f, CounterDeadzone = 4f, YawMargin = 99f, YawSlack = 0f,
                    MaxDrift = 45f, EscGain = 7f, MaxYawAccel = 6f, EscThrottleCut = 0.7f, TractionSlip = 10f, AbsSlip = 0.18f,
                    FrontGrip = 1.04f, RearGrip = 0.93f, HandbrakeRearGrip = 0.7f, DriftPush = 3.5f, AngleHold = 10f,
                    HoldAngleLow = 20f, HoldAngleHigh = 38f, CounterRate = 420f, DriftRearGrip = 0.82f, FrontDriveScale = 0.3f,
                    LsdScale = 1f, HoldDamping = 4f
                };
            default:
                return new Settings
                {
                    SteerAssist = 1f, CounterSteer = 0.6f, CounterDeadzone = 4f, YawMargin = 1.12f, YawSlack = 0.04f,
                    MaxDrift = 7f, EscGain = 9f, MaxYawAccel = 6f, EscThrottleCut = 0.9f, TractionSlip = 0.12f, AbsSlip = 0.14f,
                    FrontGrip = 1.07f, RearGrip = 1.09f, HandbrakeRearGrip = 1f, DriftPush = 0f, AngleHold = 0f,
                    HoldAngleLow = 0f, HoldAngleHigh = 0f, CounterRate = 260f, DriftRearGrip = 1f, FrontDriveScale = 1f,
                    LsdScale = 0.3f, HoldDamping = 0f
                };
        }
    }

    // ------------------------------------------------------------------ steering

    /// <summary>Road-wheel lock (deg) at a speed: the legacy curve, or (with the steering assist) the angle that asks
    /// the front tyres for no more than their peak: the grip-limited kinematic angle plus the peak slip angle.</summary>
    public static float SteerLock(in Settings s, float profileMax, float speed, float wheelBase, float mu, float peakSlip)
    {
        float kmh = Mathf.Abs(speed) * 3.6f;
        float legacy = Mathf.Lerp(profileMax, 6.5f, Mathf.InverseLerp(12f, 170f, kmh));
        float v2 = Mathf.Max(speed * speed, 1f);
        float grip = Mathf.Atan(Mathf.Max(0.5f, wheelBase) * mu * 0.85f * 9.81f / v2) * Mathf.Rad2Deg + peakSlip * 1.05f;
        float assisted = Mathf.Clamp(grip, 4.5f, profileMax);
        return Mathf.Lerp(legacy, Mathf.Min(legacy, assisted), Mathf.Clamp01(s.SteerAssist));
    }

    /// <summary>Counter-steer (deg, positive right) for a rear axle sliding at <paramref name="rearSlipDeg"/> (the angle
    /// of the rear axle's velocity to the car's nose, positive to the right).</summary>
    public static float CounterSteerAngle(in Settings s, float rearSlipDeg, float speed, float profileMax)
    {
        if (speed < 3f || s.CounterSteer <= 0f) return 0f;
        float excess = Mathf.Abs(rearSlipDeg) - s.CounterDeadzone;
        if (excess <= 0f) return 0f;
        float fade = Mathf.Clamp01((speed - 3f) / 3f);
        return Mathf.Sign(rearSlipDeg) * Mathf.Min(excess * s.CounterSteer * fade, profileMax);
    }

    // ------------------------------------------------------------------ stability

    /// <summary>
    /// Stability control and drift aids: the yaw acceleration (rad/s^2, positive turns right) to add, and the share of
    /// the throttle to keep. <paramref name="yawRate"/> rad/s positive right; <paramref name="drift"/> deg, the angle
    /// of the velocity to the nose (positive: moving to the right of the nose); <paramref name="driverSteer"/> the
    /// road-wheel angle the driver asks for (deg, without counter-steer).
    /// </summary>
    public static float YawAid(in Settings s, float speed, float yawRate, float drift, float driverSteer, float throttle,
        float wheelBase, float mu, out float throttleScale) =>
        YawAid(s, speed, yawRate, drift, 0f, driverSteer, throttle, wheelBase, mu, out throttleScale);

    /// <summary>The same with <paramref name="driftRate"/>: how fast |drift| grows (deg/s), which Drift mode damps
    /// while the throttle holds the angle.</summary>
    public static float YawAid(in Settings s, float speed, float yawRate, float drift, float driftRate, float driverSteer, float throttle,
        float wheelBase, float mu, out float throttleScale)
    {
        throttleScale = 1f;
        if (speed < 4f) return 0f;
        float fade = Mathf.Clamp01((speed - 4f) / 4f);
        float accel = 0f;

        // Yaw rate the steering asks for: kinematic, limited by the grip.
        float wanted = speed * Mathf.Tan(driverSteer * Mathf.Deg2Rad) / Mathf.Max(0.5f, wheelBase);
        float limit = mu * 9.81f / speed * 1.05f;
        wanted = Mathf.Clamp(wanted, -limit, limit);
        if (s.YawMargin < 50f)
        {
            // Yawing against the steering (a spin starting) is allowed only the slack.
            bool against = wanted * yawRate < 0f;
            float allowed = against ? s.YawSlack : Mathf.Abs(wanted) * s.YawMargin + s.YawSlack;
            float excess = Mathf.Abs(yawRate) - allowed;
            if (excess > 0f)
            {
                accel -= Mathf.Sign(yawRate) * excess * s.EscGain;
                throttleScale = Mathf.Min(throttleScale, 1f - Mathf.Clamp01(excess / 0.25f) * s.EscThrottleCut);
            }
        }

        // Drift angle beyond the mode's limit: yaw the nose back toward the travel and cut the throttle.
        float beyond = Mathf.Abs(drift) - s.MaxDrift;
        if (beyond > 0f)
        {
            float sign = Mathf.Sign(drift);
            accel += sign * beyond * Mathf.Deg2Rad * s.EscGain * 3f;
            // Damp the yaw that grows the angle (a positive drift grows while the car yaws left).
            if (yawRate * sign < 0f) accel -= yawRate * s.EscGain * 0.7f;
            throttleScale = Mathf.Min(throttleScale, 1f - Mathf.Clamp01(beyond / 8f) * s.EscThrottleCut);
        }
        else if (s.AngleHold > 0f && Mathf.Abs(drift) > 6f && throttle > 0.15f)
        {
            // Drift mode: the throttle sets the angle to hold (more throttle, more angle).
            float target = Mathf.Lerp(s.HoldAngleLow, s.HoldAngleHigh, Mathf.InverseLerp(0.15f, 1f, throttle));
            float error = (target - Mathf.Abs(drift)) * Mathf.Deg2Rad;
            // Pull toward the target and damp the angle's growth (without the damping the angle swung 35-47 degrees).
            float hold = -error * s.AngleHold + driftRate * Mathf.Deg2Rad * s.HoldDamping;
            accel += Mathf.Sign(drift) * hold * Mathf.Clamp01((Mathf.Abs(drift) - 6f) / 6f);
        }
        accel *= fade;
        return Mathf.Clamp(accel, -s.MaxYawAccel, s.MaxYawAccel);
    }
}
