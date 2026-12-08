using UnityEngine;

/// <summary>
/// Tyre and drivetrain parameters of each test-drive car for <see cref="TestDriveTyreModel"/>, keyed by
/// <see cref="TestDriveCarProfile.Key"/> (the car profile keeps the real-world figures; these are the handling ones).
/// The tyre is a simplified Pacejka magic formula on the combined, normalised slip: the lateral force peaks at
/// <see cref="PeakSlipAngle"/> and falls only to about 82 % at large slip (a drift plateau, no collapse), the
/// longitudinal force peaks at <see cref="PeakSlipRatio"/> and falls to about 77 % for a locked or spinning wheel.
/// </summary>
public sealed class TestDriveHandlingProfile
{
    public string Key = "Generic";

    // Tyre.
    /// <summary>Peak friction coefficient at the nominal load.</summary>
    public float Mu = 1.0f;
    /// <summary>Grip of each axle relative to <see cref="Mu"/> (the balance: more rear grip understeers).</summary>
    public float FrontGrip = 1f, RearGrip = 1f;
    /// <summary>Slip angle (deg) of the lateral peak, slip ratio of the longitudinal peak.</summary>
    public float PeakSlipAngle = 7f, PeakSlipRatio = 0.1f;
    /// <summary>Magic formula shape C: lateral 1.39 falls to 0.82 of the peak at large slip, longitudinal 1.45 to 0.77.</summary>
    public float LateralShape = 1.39f, LongitudinalShape = 1.45f;
    /// <summary>Friction falls by this share for each extra nominal load (0.1: twice the load grips 10 % less per kg).</summary>
    public float LoadSensitivity = 0.1f;
    /// <summary>Tread width (m), for the tyre marks.</summary>
    public float TyreWidth = 0.23f;

    // Wheels and drivetrain.
    /// <summary>Rotational inertia of one wheel and tyre (kg m^2).</summary>
    public float WheelInertia = 1.2f;
    /// <summary>Engine and gearbox inertia at the crank (kg m^2); it reaches the driven wheels times the overall ratio squared.</summary>
    public float EngineInertia = 0.12f;
    /// <summary>Share of the drive torque on the front axle: 0 rear-wheel drive, 0.4 a dual-motor split.</summary>
    public float FrontDriveShare = 0f;
    /// <summary>Limited-slip differential (driven rear axle): viscous coupling (N m per rad/s of wheel speed difference),
    /// locking torque as a share of the input torque, and the preload (N m).</summary>
    public float LsdStiffness = 140f, LsdLocking = 0.4f, LsdPreload = 90f;
    /// <summary>Speed (m/s) under which the slips are measured against this speed instead (no singularity at a standstill).</summary>
    public float LowSpeed = 2.5f;

    public bool AllWheelDrive => FrontDriveShare > 0.01f;

    public static TestDriveHandlingProfile For(TestDriveCarProfile car)
    {
        string key = car != null ? car.Key : null;
        switch (key)
        {
            // BMW M3 E30: light, narrow tyres, rear-wheel drive with a 25 % limited-slip differential.
            case "E30":
                return new TestDriveHandlingProfile
                {
                    Key = key, Mu = 1.05f, FrontGrip = 1f, RearGrip = 1f, PeakSlipAngle = 6.5f, TyreWidth = 0.205f,
                    WheelInertia = 1.0f, EngineInertia = 0.11f, LsdStiffness = 120f, LsdLocking = 0.25f, LsdPreload = 60f
                };
            // BMW M4 Competition: wide performance tyres, rear-wheel drive with the Active M Differential.
            case "M4":
                return new TestDriveHandlingProfile
                {
                    Key = key, Mu = 1.12f, FrontGrip = 1f, RearGrip = 1.02f, PeakSlipAngle = 7f, TyreWidth = 0.275f,
                    WheelInertia = 1.4f, EngineInertia = 0.16f, LsdStiffness = 180f, LsdLocking = 0.5f, LsdPreload = 120f
                };
            // Tesla Model 3: a dual-motor all-wheel drive (40 % front, open front differential, rear limited-slip by the
            // motor's traction control), heavy and planted.
            case "Tesla":
                return new TestDriveHandlingProfile
                {
                    Key = key, Mu = 1.05f, FrontGrip = 1f, RearGrip = 1.03f, PeakSlipAngle = 7.5f, TyreWidth = 0.235f,
                    WheelInertia = 1.3f, EngineInertia = 0.05f, FrontDriveShare = 0.4f, LsdStiffness = 120f, LsdLocking = 0.3f,
                    LsdPreload = 60f
                };
            // Aurelle GT Concept: mid-engined hybrid grand tourer, rear-wheel drive with an electronic differential.
            case "Concept":
                return new TestDriveHandlingProfile
                {
                    Key = key, Mu = 1.15f, FrontGrip = 1f, RearGrip = 1.03f, PeakSlipAngle = 6.5f, TyreWidth = 0.295f,
                    WheelInertia = 1.4f, EngineInertia = 0.14f, LsdStiffness = 200f, LsdLocking = 0.5f, LsdPreload = 120f
                };
            default:
                return new TestDriveHandlingProfile { Key = key ?? "Generic" };
        }
    }
}
