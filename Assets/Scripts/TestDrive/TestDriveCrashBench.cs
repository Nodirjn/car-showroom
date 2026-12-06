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
/// The crash checks drive the same bench from code (<see cref="Launch"/>, <see cref="LaunchAt"/>, <see cref="LaunchScrape"/>).
/// </summary>
[DisallowMultipleComponent]
public sealed class TestDriveCrashBench : MonoBehaviour
{
    public enum Target { None, Wall, Pole, Parked, Scrape }

    public static readonly Vector3 SpawnPosition = new Vector3(1f, 0f, 41.5f);
    public static readonly Vector3 SpawnHeading = Vector3.forward;
    public const float ObstacleDistance = 25f;
    private const string ParkedModel = "TestDrive/Traffic/sedan_beige";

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

    /// <summary>On-screen readout of the last impact.</summary>
    public bool ShowReadout { get; set; }
    /// <summary>True while the bench still holds the launch speed (until just before the obstacle).</summary>
    public bool Holding => holding;
    public GameObject Obstacle => obstacle;
    public Target Current { get; private set; }
    public float LaunchKmh { get; private set; }
    public float ReleaseKmh { get; private set; }
    public string LastObstacleAhead { get; private set; } = "nothing";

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
    }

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
        vehicle.Park(at, Quaternion.LookRotation(heading, Vector3.up));
        vehicle.StartEngine();
        vehicle.SetSelector(TestDriveVehicle.Selector.N);
        vehicle.SetDriverInput(0f, 0f, 0f, false, false);
        Rigidbody body = vehicle.Body;
        body.isKinematic = false;
        holdSpeed = kmh / 3.6f;
        holdHeading = heading;
        holdFrom = at;
        holdDistance = FreeRun(heading);
        holdUntil = Time.time + 20f;
        scraping = false;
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
        holding = true;
        impactsAtLaunch = -1;
        vehicle.Body.linearVelocity = SpawnHeading * holdSpeed + right * 0.6f;
        LaunchKmh = kmh;
        ReleaseKmh = -1f;
    }

    private void FixedUpdate()
    {
        if (vehicle == null) return;
        if (!holding)
        {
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
        Physics.SyncTransforms();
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
        GUI.Box(new Rect(10f, 10f, 820f, 96f), GUIContent.none);
        GUI.Label(new Rect(16f, 14f, 810f, 92f), readout);
    }
}
#endif
