using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Lets the city react to the visitor's test-drive car: the traffic agents read <see cref="Movers"/> and yield to it
/// like to a rider, and <see cref="EnsureTrafficColliders"/> gives the traffic and parked cars a solid body, so the
/// driven car cannot pass through them. For a crash (<see cref="TestDriveTrafficCrash"/>), <see cref="Arm"/> turns a
/// city car into a real dynamic body for a moment (on four wheel spheres, its box floating clear of the road), so the
/// test car and it exchange momentum; <see cref="Release"/> makes it kinematic again. The solid boxes have modifiable
/// contacts (the crash pulse caps their impulses), an armed body eases out of overlaps at 1.5 m/s at most, and
/// <see cref="GroundedWheels"/> tells how many of its wheel spheres stand on something.
/// </summary>
public static class TestDriveTraffic
{
    public sealed class Mover
    {
        public Rigidbody Body;
        /// <summary>For a car moved by script rather than physics (a traffic car pulling in to the kerb).</summary>
        public Transform Root;
        public Vector3 ManualVelocity;
        public float HalfLength = 2.3f;
        public float HalfWidth = 0.95f;

        private Transform Frame => Body != null ? Body.transform : Root;
        public bool IsAlive => Frame != null && Frame.gameObject.activeInHierarchy;
        public Vector3 Position => Body != null ? Body.position : Root.position;

        public Vector3 Velocity
        {
            get
            {
                Vector3 v = Body != null ? Body.linearVelocity : ManualVelocity;
                return new Vector3(v.x, 0f, v.z);
            }
        }

        public Vector3 Heading
        {
            get
            {
                Vector3 f = Frame.forward;
                f.y = 0f;
                return f.sqrMagnitude > 0.0001f ? f.normalized : Vector3.forward;
            }
        }
    }

    public static readonly List<Mover> Movers = new List<Mover>();

    private const string ColliderName = "Test Drive Solid Body";
    private static bool collidersAdded;

    public static void Register(Mover mover)
    {
        if (mover != null && !Movers.Contains(mover)) Movers.Add(mover);
    }

    public static void Unregister(Mover mover)
    {
        Movers.Remove(mover);
    }

    /// <summary>One box per moving or parked city car (sized to its renderers), with a kinematic body on the movers
    /// so the physics engine sweeps them correctly. Runs once.</summary>
    public static void EnsureTrafficColliders()
    {
        if (collidersAdded) return;
        collidersAdded = true;
        ExteriorTrafficCarAgent[] agents = Object.FindObjectsByType<ExteriorTrafficCarAgent>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        for (int i = 0; i < agents.Length; i++) AddBox(agents[i].transform, true);

        GameObject exterior = GameObject.Find("Exterior Environment");
        if (exterior == null) return;
        foreach (Transform t in exterior.GetComponentsInChildren<Transform>(true))
            if (t.name == "Parked Customer Vehicle") AddBox(t, false);
    }

    // ------------------------------------------------------------------ crash response

    private sealed class Held
    {
        public Rigidbody body;
        public bool addedBody, wasKinematic;
        public float mass, depenetration;
        public RigidbodyInterpolation interpolation;
        public CollisionDetectionMode detection;
        public readonly SphereCollider[] wheels = new SphereCollider[4];
    }

    private static readonly Dictionary<Transform, Held> held = new Dictionary<Transform, Held>();
    private static PhysicsMaterial slipMaterial, brakeMaterial, handbrakeMaterial;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        held.Clear();
        Movers.Clear();
        collidersAdded = false;
        slipMaterial = brakeMaterial = handbrakeMaterial = null;
    }

    /// <summary>True while the crash response holds the car as a dynamic body.</summary>
    public static bool IsHeld(Transform car) => car != null && held.ContainsKey(car);

    /// <summary>The car's box in its own space: its solid body box (<see cref="AddBox"/>, grown back to the renderers'
    /// size), else its own meshes (not the glow, beams and road pools the lights hang under it, nor crack decals).</summary>
    public static bool LocalBox(Transform car, out Bounds box)
    {
        box = new Bounds();
        Transform solid = car.Find(ColliderName);
        BoxCollider collider = solid != null ? solid.GetComponent<BoxCollider>() : null;
        if (collider != null && collider.transform.parent == car && collider.transform.localRotation == Quaternion.identity &&
            collider.transform.localPosition == Vector3.zero && collider.transform.localScale == Vector3.one)
        {
            Vector3 size = collider.size, centre = collider.center;
            float bottom = centre.y - size.y * 0.5f - 0.18f, top = centre.y + size.y * 0.5f;
            box = new Bounds(new Vector3(centre.x, (bottom + top) * 0.5f, centre.z), new Vector3(size.x / 0.96f, top - bottom, size.z / 0.97f));
            return box.size.z >= 2f;
        }
        bool found = false;
        foreach (MeshFilter filter in car.GetComponentsInChildren<MeshFilter>(true))
        {
            if (filter.sharedMesh == null || filter.GetComponent<MeshRenderer>() == null || Decoration(filter.transform, car)) continue;
            Bounds b = TestDriveWheelRig.CarBox(car.worldToLocalMatrix * filter.transform.localToWorldMatrix, filter.sharedMesh.bounds);
            if (!found) { box = b; found = true; }
            else box.Encapsulate(b);
        }
        return found && box.size.z >= 2f;
    }

    /// <summary>Lamp glow, beams, road pools and crack decals added under a car at run time.</summary>
    private static bool Decoration(Transform t, Transform car)
    {
        for (Transform p = t; p != null && p != car; p = p.parent)
            if (p.name == "Night Glow" || p.name.StartsWith("Crack Decal")) return true;
        return false;
    }

    /// <summary>
    /// Makes a city car a dynamic body of <paramref name="mass"/> kg: centre of mass 0.55 m up, angular damping 0.6,
    /// interpolated, continuous; four spheres of 0.33 m at its wheels carry it (its box floats 0.18 m above the road).
    /// <paramref name="grip"/>: 0 rolling free (the wheels turn), 1 braking hard, 2 on the handbrake (parked).
    /// Returns its body, or null when it has no box to stand on.
    /// </summary>
    public static Rigidbody Arm(Transform car, float mass, int grip)
    {
        if (car == null) return null;
        if (held.TryGetValue(car, out Held existing)) { SetGrip(car, grip); return existing.body; }
        if (!LocalBox(car, out Bounds box)) return null;
        var h = new Held();
        Rigidbody body = car.GetComponent<Rigidbody>();
        h.addedBody = body == null;
        if (body == null) body = car.gameObject.AddComponent<Rigidbody>();
        h.body = body;
        h.wasKinematic = body.isKinematic;
        h.mass = body.mass;
        h.interpolation = body.interpolation;
        h.detection = body.collisionDetectionMode;
        h.depenetration = body.maxDepenetrationVelocity;
        float halfW = box.extents.x, halfL = box.extents.z, ground = box.min.y;
        for (int i = 0; i < 4; i++)
        {
            var go = new GameObject("Test Drive Crash Wheel " + i) { layer = car.gameObject.layer };
            go.transform.SetParent(car, false);
            float x = box.center.x + ((i & 1) == 0 ? -1f : 1f) * Mathf.Max(0.3f, halfW - 0.28f);
            float z = box.center.z + ((i & 2) == 0 ? 1f : -1f) * Mathf.Max(0.5f, halfL - 0.85f);
            go.transform.localPosition = new Vector3(x, ground + 0.33f, z);
            SphereCollider sphere = go.AddComponent<SphereCollider>();
            sphere.radius = 0.33f;
            h.wheels[i] = sphere;
        }
        held[car] = h;
        SetGrip(car, grip);
        body.mass = mass;
        body.isKinematic = false;
        body.useGravity = true;
        body.centerOfMass = new Vector3(box.center.x, ground + 0.55f, box.center.z);
        body.angularDamping = 0.6f;
        body.linearDamping = 0.02f;
        body.interpolation = RigidbodyInterpolation.Interpolate;
        body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        // An overlap at the hit is pushed apart at walking pace, not launched (the project default is 10 m/s).
        body.maxDepenetrationVelocity = 1.5f;
        body.WakeUp();
        return body;
    }

    private static readonly RaycastHit[] groundHits = new RaycastHit[8];

    /// <summary>How many of a held car's four wheel spheres touch something below them (a sphere cast 5 cm down, its own
    /// colliders and triggers left out). No allocation.</summary>
    public static int GroundedWheels(Transform car)
    {
        if (car == null || !held.TryGetValue(car, out Held h)) return 0;
        int grounded = 0;
        for (int i = 0; i < 4; i++)
        {
            SphereCollider s = h.wheels[i];
            if (s == null) continue;
            Transform t = s.transform;
            float radius = s.radius * Mathf.Abs(t.lossyScale.y);
            float probe = radius * 0.9f;
            Vector3 centre = t.TransformPoint(s.center);
            int n = Physics.SphereCastNonAlloc(centre, probe, Vector3.down, groundHits, radius - probe + 0.05f, ~0, QueryTriggerInteraction.Ignore);
            for (int k = 0; k < n; k++)
            {
                Collider c = groundHits[k].collider;
                if (c == null || c.transform.IsChildOf(car) || groundHits[k].distance <= 0f) continue;
                grounded++;
                break;
            }
        }
        return grounded;
    }

    /// <summary>The wheel spheres' friction: 0 rolling free, 1 braking (0.75 dynamic, 0.9 static), 2 handbrake (0.6).</summary>
    public static void SetGrip(Transform car, int grip)
    {
        if (car == null || !held.TryGetValue(car, out Held h)) return;
        if (slipMaterial == null)
        {
            slipMaterial = new PhysicsMaterial("Test Drive Rolling Wheel")
            {
                dynamicFriction = 0f, staticFriction = 0f, bounciness = 0f,
                frictionCombine = PhysicsMaterialCombine.Minimum, bounceCombine = PhysicsMaterialCombine.Minimum
            };
            brakeMaterial = new PhysicsMaterial("Test Drive Braking Wheel")
            {
                dynamicFriction = 0.75f, staticFriction = 0.9f, bounciness = 0f,
                frictionCombine = PhysicsMaterialCombine.Maximum, bounceCombine = PhysicsMaterialCombine.Minimum
            };
            handbrakeMaterial = new PhysicsMaterial("Test Drive Handbrake Wheel")
            {
                dynamicFriction = 0.6f, staticFriction = 0.6f, bounciness = 0f,
                frictionCombine = PhysicsMaterialCombine.Maximum, bounceCombine = PhysicsMaterialCombine.Minimum
            };
        }
        PhysicsMaterial m = grip == 0 ? slipMaterial : grip == 1 ? brakeMaterial : handbrakeMaterial;
        for (int i = 0; i < 4; i++)
            if (h.wheels[i] != null) h.wheels[i].sharedMaterial = m;
    }

    /// <summary>Back to how <see cref="Arm"/> found the car: its spheres gone, its body kinematic (or removed).</summary>
    public static void Release(Transform car)
    {
        if (car == null || !held.TryGetValue(car, out Held h)) return;
        held.Remove(car);
        for (int i = 0; i < 4; i++)
            if (h.wheels[i] != null) Object.Destroy(h.wheels[i].gameObject);
        Rigidbody body = h.body;
        if (body == null) return;
        if (!body.isKinematic)
        {
            body.linearVelocity = Vector3.zero;
            body.angularVelocity = Vector3.zero;
        }
        // Discrete before kinematic: a kinematic body takes no continuous mode but the speculative one.
        body.collisionDetectionMode = h.detection == CollisionDetectionMode.ContinuousSpeculative ? h.detection : CollisionDetectionMode.Discrete;
        body.isKinematic = true;
        body.collisionDetectionMode = h.detection;
        body.interpolation = h.interpolation;
        body.mass = h.mass;
        body.maxDepenetrationVelocity = h.depenetration;
        if (h.addedBody) Object.Destroy(body);
        else if (!h.wasKinematic) body.isKinematic = false;
    }

    private static void AddBox(Transform car, bool moving)
    {
        if (car == null || car.Find(ColliderName) != null) return;
        Bounds local = new Bounds();
        bool found = false;
        foreach (MeshFilter filter in car.GetComponentsInChildren<MeshFilter>(true))
        {
            if (filter.sharedMesh == null) continue;
            Matrix4x4 toCar = car.worldToLocalMatrix * filter.transform.localToWorldMatrix;
            Bounds b = filter.sharedMesh.bounds;
            for (int k = 0; k < 8; k++)
            {
                Vector3 corner = b.center + Vector3.Scale(b.extents, new Vector3((k & 1) == 0 ? -1 : 1, (k & 2) == 0 ? -1 : 1, (k & 4) == 0 ? -1 : 1));
                Vector3 p = toCar.MultiplyPoint3x4(corner);
                if (!found) { local = new Bounds(p, Vector3.zero); found = true; }
                else local.Encapsulate(p);
            }
        }
        if (!found || local.size.z < 2f) return;
        var go = new GameObject(ColliderName);
        go.transform.SetParent(car, false);
        BoxCollider box = go.AddComponent<BoxCollider>();
        // The crash pulse caps this box's contact impulses with the test car (contact modification).
        box.hasModifiableContacts = true;
        // Keep clear of the ground so the box never snags the road.
        float bottom = local.min.y + 0.18f;
        box.center = new Vector3(local.center.x, (bottom + local.max.y) * 0.5f, local.center.z);
        box.size = new Vector3(local.size.x * 0.96f, Mathf.Max(0.3f, local.max.y - bottom), local.size.z * 0.97f);
        if (!moving || car.GetComponent<Rigidbody>() != null) return;
        Rigidbody body = car.gameObject.AddComponent<Rigidbody>();
        body.isKinematic = true;
        body.interpolation = RigidbodyInterpolation.None;
    }
}
