using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Keeps traffic out of buildings. Once the city is built (<see cref="TestDriveCity.Install"/>) it collects the solid
/// colliders a car could drive into: enabled, not triggers, reaching from below 2.2 m to above 0.6 m, not a vehicle or a
/// person, and not a ground, road or pavement piece by name. With that set:
/// - <see cref="SegmentClear"/> walks a lane every metre with a car-sized box at bonnet height and checks that the road
///   is under it. The city refuses a street through a solid, the block loops of <see cref="TestDriveTrafficVariety"/>
///   use only edges whose both lanes are clear, <see cref="TestDriveCurbStops"/> rejects a kerb spot behind a solid and
///   the road audit (Aurelle/Checks/Test Drive Road Audit) reports every blocked route.
/// - <see cref="BlockedAhead"/> is the traffic agents' look-ahead: one box cast along the heading, every sixth frame.
/// Cost: the collection runs once (a few milliseconds); the look-ahead is about five box casts per frame.
/// </summary>
public static class TestDriveLaneGuard
{
    private static readonly HashSet<Collider> solids = new HashSet<Collider>();
    private static readonly Collider[] overlaps = new Collider[32];
    private static readonly RaycastHit[] casts = new RaycastHit[16];
    private static readonly RaycastHit[] downs = new RaycastHit[16];
    private static readonly Vector3 ProbeHalf = new Vector3(1.0f, 0.8f, 0.6f);
    private static readonly Vector3 CastHalf = new Vector3(0.9f, 0.7f, 0.1f);
    private const float ProbeY = 1.1f;

    private static readonly string[] OpenNames =
        { "Asphalt", "Sidewalk", "Ground", "Curb", "Plaza", "Paving", "Sand", "Lane", "Parking", "Cycle", "Ramp", "Road", "Lawn", "Path" };
    private static readonly string[] RoadNames =
        { "Asphalt", "Road", "Zebra", "Crossing", "Stop Line", "Lane", "Parking", "Junction", "Cycle" };

    /// <summary>True once <see cref="CollectSolids"/> has run in this play session.</summary>
    public static bool Collected { get; private set; }
    public static int SolidCount => solids.Count;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        solids.Clear();
        Collected = false;
    }

    /// <summary>Collects the solids. Call after Physics.SyncTransforms, once the city stands.</summary>
    public static void CollectSolids()
    {
        solids.Clear();
        foreach (Collider c in Object.FindObjectsByType<Collider>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            if (IsSolid(c)) solids.Add(c);
        Collected = true;
    }

    public static bool IsSolid(Collider c)
    {
        if (c == null || !c.enabled || c.isTrigger || c is CharacterController) return false;
        Bounds b = c.bounds;
        if (b.max.y <= 0.6f || b.min.y >= 2.2f) return false;
        if (IsMover(c)) return false;
        return !NameHas(c.name, OpenNames);
    }

    /// <summary>Vehicles and people, which move and are never part of the street.</summary>
    public static bool IsMover(Collider c)
    {
        if (c is CharacterController) return true;
        Rigidbody body = c.attachedRigidbody;
        if (body != null && !body.isKinematic) return true;
        return c.GetComponentInParent<ExteriorTrafficCarAgent>(true) != null || c.GetComponentInParent<TestDriveVehicle>(true) != null
            || c.GetComponentInParent<ExteriorPedestrianAgent>(true) != null || c.GetComponentInParent<ExteriorCyclistAgent>(true) != null;
    }

    /// <summary>A collider cars may drive on: asphalt, crossings, stop lines, parking, the cycle tracks (painted on the
    /// carriageway, 2 cm proud).</summary>
    public static bool IsRoad(Collider c) => c != null && NameHas(c.name, RoadNames);

    public static bool Contains(Collider c) => c != null && solids.Contains(c);

    /// <summary>Adds a solid placed after the collection (a road block, a test cube).</summary>
    public static void AddSolid(Collider c)
    {
        if (c != null) solids.Add(c);
    }

    public static void RemoveSolid(Collider c)
    {
        if (c != null) solids.Remove(c);
    }

    private static bool NameHas(string name, string[] parts)
    {
        for (int i = 0; i < parts.Length; i++)
            if (name.IndexOf(parts[i], System.StringComparison.Ordinal) >= 0) return true;
        return false;
    }

    /// <summary>
    /// A car-sized box at bonnet height (1 m either side, 0.3-1.9 m up, 0.6 m along) at <paramref name="p"/>, turned to
    /// <paramref name="rotation"/>: false when it touches a solid, or when the first thing under it is not road.
    /// </summary>
    public static bool PointClear(Vector3 p, Quaternion rotation, out Collider hit)
    {
        hit = null;
        int n = Physics.OverlapBoxNonAlloc(new Vector3(p.x, ProbeY, p.z), ProbeHalf, overlaps, rotation, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++)
            if (solids.Contains(overlaps[i])) { hit = overlaps[i]; return false; }
        Collider ground = TopNonMover(new Vector3(p.x, 5f, p.z), 10f);
        if (ground != null && !IsRoad(ground)) { hit = ground; return false; }
        return ground != null;
    }

    /// <summary>The first collider under <paramref name="from"/> that is not a vehicle or a person.</summary>
    public static Collider TopNonMover(Vector3 from, float distance)
    {
        int n = Physics.RaycastNonAlloc(from, Vector3.down, downs, distance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        Collider best = null;
        float bestDistance = float.PositiveInfinity;
        for (int i = 0; i < n; i++)
        {
            if (downs[i].distance >= bestDistance || IsMover(downs[i].collider)) continue;
            bestDistance = downs[i].distance;
            best = downs[i].collider;
        }
        return best;
    }

    /// <summary>
    /// Walks the lane from <paramref name="a"/> to <paramref name="b"/> every metre (<see cref="PointClear"/>). False at the
    /// first blocked point, with the collider and the point.
    /// </summary>
    public static bool SegmentClear(Vector3 a, Vector3 b, out Collider hit, out Vector3 at)
    {
        hit = null;
        at = a;
        Vector3 d = new Vector3(b.x - a.x, 0f, b.z - a.z);
        float length = d.magnitude;
        Quaternion rotation = length > 1e-3f ? Quaternion.LookRotation(d / length, Vector3.up) : Quaternion.identity;
        int steps = Mathf.Max(1, Mathf.CeilToInt(length));
        for (int i = 0; i <= steps; i++)
        {
            Vector3 p = new Vector3(a.x, 0f, a.z) + d * (i / (float)steps);
            if (PointClear(p, rotation, out hit)) continue;
            at = p;
            return false;
        }
        return true;
    }

    public static bool SegmentClear(Vector3 a, Vector3 b) => SegmentClear(a, b, out _, out _);

    /// <summary>
    /// A box (1.8 m wide, 1.4 m tall) swept from the car's centre along <paramref name="heading"/> for
    /// <paramref name="distance"/>: the distance to the first solid, or infinity. A solid the car already stands in counts
    /// at distance 0.
    /// </summary>
    public static float BlockedAhead(Vector3 position, Vector3 heading, float distance, out Collider hit)
    {
        hit = null;
        heading.y = 0f;
        if (!Collected || heading.sqrMagnitude < 1e-6f) return float.PositiveInfinity;
        heading.Normalize();
        int n = Physics.BoxCastNonAlloc(new Vector3(position.x, position.y + ProbeY, position.z), CastHalf, heading, casts,
            Quaternion.LookRotation(heading, Vector3.up), distance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        float nearest = float.PositiveInfinity;
        for (int i = 0; i < n; i++)
        {
            if (!solids.Contains(casts[i].collider) || casts[i].distance >= nearest) continue;
            nearest = casts[i].distance;
            hit = casts[i].collider;
        }
        return nearest;
    }

    public static bool BlockedAhead(Vector3 position, Vector3 heading, float distance) =>
        BlockedAhead(position, heading, distance, out _) < float.PositiveInfinity;

    /// <summary>"Building/Part" for logs.</summary>
    public static string Describe(Collider c)
    {
        if (c == null) return "nothing";
        Transform t = c.transform;
        return t.parent != null ? t.parent.name + "/" + t.name : t.name;
    }
}
