using UnityEngine;

/// <summary>
/// Per-car data of the crash lattice (<see cref="TestDriveLattice"/>) and the crash pulse (<see cref="TestDriveCrashPulse"/>):
/// the engine box and mass, the yield-force scales, the force-deflection curves of the crush pulse and the acceptance
/// ranges the crash checks read. Keyed by <see cref="TestDriveCarProfile.Key"/> (E30, M4, Tesla, Concept, Generic).
/// Car space: nose +Z, wheels on y = 0.
/// </summary>
public sealed class TestDriveLatticeTemplate
{
    public string Key = "Generic";

    // Engine box. EngineFromModel: the box comes from the car's own engine meshes (the Concept's V6).
    public bool HasEngine = true;
    public bool EngineFromModel;
    /// <summary>Front of the engine box behind the front axle line (negative: ahead of it), m.</summary>
    public float EngineFrontFromAxle = -0.05f;
    public float EngineLength = 0.75f, EngineWidth = 0.55f, EngineBottom = 0.30f, EngineTop = 0.95f;
    public float EngineMass = 210f;
    /// <summary>A battery pack spread over the floor nodes (the Tesla), kg.</summary>
    public float FloorPackMass;

    // Yield-force scales.
    public float FyScale = 1f;
    public float BPillarScale = 1f;

    // Crush pulse: the force-deflection curves are multiplied by mass / 1500 and by this factor.
    public float PulseFactor = 1f;
    /// <summary>Concept: an engine that backs the nose. After the gap closes the front force climbs to 600 kN.</summary>
    public bool EngineBacksNose;

    // Acceptance ranges read by the crash checks (50 km/h full-width wall).
    public float Wall50CrushMin = 0.50f, Wall50CrushMax = 0.70f;
    public float PulseMsMin = 70f, PulseMsMax = 120f;
    public float MeanGMin = 12f, MeanGMax = 25f;
    public float ReboundMin = 0.5f, ReboundMax = 3f;

    public static TestDriveLatticeTemplate For(string key)
    {
        switch (key)
        {
            case "E30":
                return new TestDriveLatticeTemplate
                {
                    Key = "E30", EngineLength = 0.70f, EngineMass = 140f, FyScale = 0.8f, PulseFactor = 0.8f,
                    Wall50CrushMin = 0.55f, Wall50CrushMax = 0.75f
                };
            case "M4":
                return new TestDriveLatticeTemplate { Key = "M4" };
            case "Tesla":
                return new TestDriveLatticeTemplate
                {
                    Key = "Tesla", HasEngine = false, EngineMass = 0f, FloorPackMass = 480f, BPillarScale = 1.2f
                };
            case "Concept":
                return new TestDriveLatticeTemplate
                {
                    // PulseFactor 1.0: its V6 sits 9 cm behind the fascia, so the nose has little to fold before the
                    // engine stack (desktop wall50 crush 0.28-0.30 m at 1.07 with the stack solid 0.20 m after the gap)
                    Key = "Concept", EngineFromModel = true, EngineMass = 200f, EngineBacksNose = true, PulseFactor = 1.0f,
                    Wall50CrushMin = 0.30f, Wall50CrushMax = 0.50f, PulseMsMin = 40f, PulseMsMax = 90f, MeanGMin = 18f, MeanGMax = 40f
                };
            default:
                return new TestDriveLatticeTemplate { Key = string.IsNullOrEmpty(key) ? "Generic" : key };
        }
    }

    /// <summary>Contact classes of the crush pulse.</summary>
    public const int PulseFront = 0, PulseSide = 1, PulseRear = 2, PulseRoof = 3;

    /// <summary>Crush force of a 1500 kg car at crush <paramref name="s"/> (m), N, before the mass and template factors.
    /// <paramref name="engineGap"/>: the Concept's engine gap to the nose (negative when the engine does not back it).</summary>
    public static float CurveForce(int pulseClass, float s, float engineGap)
    {
        if (s < 0f) s = 0f;
        switch (pulseClass)
        {
            case PulseSide:
                if (s < 0.25f) return 60e3f + s / 0.25f * 90e3f;
                if (s < 0.45f) return 150e3f + (s - 0.25f) / 0.2f * 100e3f;
                return 250e3f + (s - 0.45f) * 4e6f;
            case PulseRear:
                if (s < 0.5f) return 120e3f + s / 0.5f * 180e3f;
                return 300e3f + (s - 0.5f) * 4e6f;
            case PulseRoof:
                // A roof that holds about four times a 1500 kg car's weight from the start (a modern roof's strength-to-weight
                // ratio; the old 40 kN, under three, let a car landing on its roof at 40 km/h sink 0.16-0.28 m), 170 kN at
                // 0.15 m, then the pillars stand.
                if (s < 0.15f) return 70e3f + s / 0.15f * 100e3f;
                return 170e3f + (s - 0.15f) * 4e6f;
            default:
            {
                float f;
                if (s < 0.15f) f = 150e3f + s / 0.15f * 100e3f;
                else if (s < 0.6f) f = 250e3f + (s - 0.15f) / 0.45f * 100e3f;
                else f = 350e3f + (s - 0.6f) * 4e6f;
                if (engineGap >= 0f)
                {
                    // The engine backs the nose: after the gap (plus 3 cm) closes, the force climbs to 600 kN within
                    // 0.10 m, and the stack goes solid 0.30 m after the gap (the radiator pack folds round the block and
                    // the block, its mounts torn, slides about 0.1 m back toward the firewall before it stands).
                    float g = engineGap + 0.03f;
                    if (s > g)
                    {
                        float atGap = s < 0.15f ? 150e3f + g / 0.15f * 100e3f : 250e3f + (g - 0.15f) / 0.45f * 100e3f;
                        float rise = s < g + 0.10f ? atGap + (s - g) / 0.10f * (600e3f - atGap) : 600e3f;
                        float solid = engineGap + 0.30f;
                        if (s > solid) rise = 600e3f + (s - solid) * 4e6f;
                        f = Mathf.Max(f, rise);
                    }
                }
                return f;
            }
        }
    }

    /// <summary>The crush beyond which the contact goes back to rigid, m.</summary>
    public static float MaxCrush(int pulseClass)
    {
        switch (pulseClass)
        {
            case PulseSide: return 0.6f;
            case PulseRear: return 0.8f;
            case PulseRoof: return 0.4f;
            default: return 1.1f;
        }
    }

    /// <summary>The template's own front-force scale for car-to-car hits and traffic: the curve times mass / 1500 times the factor.</summary>
    public float Force(int pulseClass, float s, float mass, float engineGap)
    {
        return CurveForce(pulseClass, s, EngineBacksNose ? engineGap : -1f) * (mass / 1500f) * PulseFactor;
    }
}
