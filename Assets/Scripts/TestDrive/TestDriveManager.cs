using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.XR.Interaction.Toolkit.UI;

/// <summary>
/// The showroom test drive. Each car of the premium collection gets a "Test drive" stand; choosing it fades out,
/// builds a drivable copy of that car (once), parks it on the dealership driveway and stands the visitor beside the
/// driver's door. The visitor opens the door (grip the handle, or A / E), gets in (A / E), drives through the
/// district with the head tracked (Quest) or the mouse (desktop), gets out when stopped (B / E) and holds the menu
/// button (Backspace) to return to the showroom. A damaged car is repaired by holding T (the left thumbstick click in
/// the headset); a car on its roof or stuck is recovered onto the nearest lane by the same hold. Every visitor starts
/// with a pristine car. The Car Explorer and Remy pause while the visitor is out.
/// </summary>
[DefaultExecutionOrder(50)]
public sealed class TestDriveManager : MonoBehaviour
{
    private enum State { Showroom, Busy, Outside, Seated }

    // The plaza in front of the dealership, short of the avenue's sidewalk, nose towards the avenue (+Z).
    private static readonly Vector3 SpawnPosition = new Vector3(1f, 0f, 41.5f);
    private static readonly Vector3 SpawnHeading = Vector3.forward;
    private const float HoldToLeave = 1.2f;
    private const float RecenterTap = 0.4f;      // VR: a shorter stick click recentres the seat on release
    private const float VrRepairHold = 1.5f;     // VR: holding the left stick click this long repairs or recovers
    private const float DesktopRepairHold = 1f;  // T or the gamepad's Select
    private const float LaneOffset = 1.9f;       // from the street's centre line to the middle of the right lane
    private const float FixedStepWhileDriving = 1f / 90f;

    private sealed class Entry
    {
        public Transform display;
        public TestDriveCarProfile profile;
        public GameObject template;
        public TestDriveVehicle vehicle;
        public TestDriveDashboard dashboard;
        public TestDriveKiosk kiosk;
    }

    public static TestDriveManager Instance { get; private set; }

    private readonly List<Entry> entries = new List<Entry>();
    private readonly List<Behaviour> paused = new List<Behaviour>();
    private TestDrivePlayer player;
    private TestDriveInput input;
    private TestDriveFader fader;
    private TestDriveHint hint;
    private Transform templates;
    private State state = State.Showroom;
    private Entry current;
    private float holdTimer;
    private float savedFixedStep = -1f;
    private TestDriveDayNight world;
    private TestDriveNight night;
    private bool lastNight;
    /// <summary>The dusk and night lighting states were drawn once under a start fade (shader variants loaded).</summary>
    private bool nightVariantsWarm;
    // Repair and recover.
    private float recenterHeld, repairHeld;
    private bool repairLatch;
    private float flippedTime, stuckTime, recoverHintAt;
    private bool recoverOffered;
    private readonly RaycastHit[] groundHits = new RaycastHit[16];
    private readonly Collider[] overlap = new Collider[16];

    public bool Driving => state == State.Seated || state == State.Outside;

    /// <summary>Raised when a test drive starts, with the (repaired, parked) car, before the visitor stands beside it.</summary>
    public static event System.Action<TestDriveVehicle> DriveStarted;
    /// <summary>Raised when the visitor is back in the showroom and the car is put away.</summary>
    public static event System.Action DriveEnded;

    // ------------------------------------------------------------------ install

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        if (Instance != null) return;
        GameObject collection = GameObject.Find("Showroom Premium Collection");
        if (collection == null) return;
        var go = new GameObject("Test Drive");
        TestDriveManager manager = go.AddComponent<TestDriveManager>();
        manager.Setup(collection.transform);
    }

    private void Awake()
    {
        Instance = this;
        player = new TestDrivePlayer();
        input = new TestDriveInput();
        input.Enable();
        fader = gameObject.AddComponent<TestDriveFader>();
        hint = TestDriveHint.Create(transform);
        gameObject.AddComponent<TestDriveSpeedFx>();
    }

    /// <summary>The car the visitor sits in at the wheel, the camera they see through and whether it is the headset;
    /// false (and nulls) whenever they are not seated (outside, in the showroom, or in a transition).</summary>
    public bool TryGetDrive(out TestDriveVehicle vehicle, out Camera view, out bool xr)
    {
        bool seated = state == State.Seated && current != null && current.vehicle != null;
        vehicle = seated ? current.vehicle : null;
        view = seated ? player.ViewCamera : null;
        xr = seated && player.IsXr;
        return seated && view != null;
    }

    private void OnDestroy()
    {
        if (Instance == this) Instance = null;
        if (input != null) input.Dispose();
        if (savedFixedStep > 0f) Time.fixedDeltaTime = savedFixedStep;
    }

    /// <summary>Copies every display car now, before the Quest budget merges or culls the originals, and puts a
    /// stand beside each.</summary>
    private void Setup(Transform collection)
    {
        var holder = new GameObject("Test Drive Templates");
        holder.SetActive(false);
        holder.transform.SetParent(transform, false);
        templates = holder.transform;
        Material postMaterial = MakePostMaterial();
        for (int i = 0; i < collection.childCount; i++)
        {
            Transform display = collection.GetChild(i);
            if (!display.gameObject.activeInHierarchy || display.GetComponentInChildren<MeshRenderer>() == null) continue;
            var entry = new Entry
            {
                display = display,
                profile = TestDriveCarProfile.ForDisplay(display.name),
                template = Instantiate(display.gameObject, display.position, display.rotation, templates)
            };
            entry.template.name = display.name + " (test drive copy)";
            entry.template.transform.localScale = display.lossyScale;
            entries.Add(entry);
            CreateKiosk(entry, entries.Count - 1, postMaterial);
        }
        // The hero car in the middle of the showroom (the open "Car Concept") can be driven too.
        GameObject hero = GameObject.Find("CarConcept");
        if (hero == null)
        {
            CarExplorerController explorer = Object.FindAnyObjectByType<CarExplorerController>(FindObjectsInactive.Include);
            if (explorer != null) hero = explorer.gameObject;
        }
        if (hero == null) Debug.LogWarning("[Test Drive] The showroom's hero car (CarConcept) was not found; it has no test drive stand.");
        else Debug.Log("[Test Drive] Hero car found for a test drive: " + hero.name);
        if (hero != null && hero.GetComponentInChildren<MeshRenderer>() != null)
        {
            var entry = new Entry
            {
                display = hero.transform,
                profile = TestDriveCarProfile.ForDisplay("CarConcept"),
                template = Instantiate(hero, hero.transform.position, NoseForward(hero), templates)
            };
            entry.template.name = "CarConcept (test drive copy)";
            entry.template.transform.localScale = hero.transform.lossyScale;
            entries.Add(entry);
            CreateKiosk(entry, entries.Count - 1, postMaterial);
        }
        if (entries.Count > 0)
            Debug.Log("[Test Drive] " + entries.Count + " cars ready for a test drive.");
        // People to seat in the cars, copied while every pedestrian is still in the scene; real trees; the sky.
        TestDriveGait.Install();
        TestDriveDriver.CollectTemplates();
        TestDriveTrees.ReplaceStreetTrees();
        world = TestDriveDayNight.Create(transform);
        night = TestDriveNight.Create(transform, world);
        TestDriveCity.Install();
        TestDriveTrafficVariety.Install();
        TestDrivePeople.Install();
    }

    /// <summary>
    /// The hero car's rotation turned about the vertical only, so it stays upright (its import carries its own
    /// tilt correction) with the nose along +Z like the other cars. The nose is where the bonnet is.
    /// </summary>
    private static Quaternion NoseForward(GameObject car)
    {
        Quaternion r = car.transform.rotation;
        Bounds b = new Bounds(car.transform.position, Vector3.zero);
        bool found = false;
        foreach (Renderer rend in car.GetComponentsInChildren<Renderer>())
        {
            if (!found) { b = rend.bounds; found = true; }
            else b.Encapsulate(rend.bounds);
        }
        Vector3 nose = Vector3.zero;
        foreach (Transform t in car.GetComponentsInChildren<Transform>(true))
        {
            string n = t.name.ToLowerInvariant();
            if ((n.Contains("hood") || n.Contains("bonnet") || n.Contains("headlight")) && t.GetComponent<Renderer>() != null)
            {
                nose = t.GetComponent<Renderer>().bounds.center - b.center;
                break;
            }
        }
        nose.y = 0f;
        if (nose.sqrMagnitude < 0.01f)
        {
            // No bonnet by name: the car's long horizontal axis, pointing the way its local +Z goes.
            nose = b.size.x > b.size.z ? Vector3.right : Vector3.forward;
            Vector3 localZ = r * Vector3.forward; localZ.y = 0f;
            if (Vector3.Dot(nose, localZ) < 0f) nose = -nose;
        }
        return Quaternion.AngleAxis(Vector3.SignedAngle(nose, Vector3.forward, Vector3.up), Vector3.up) * r;
    }

    private void CreateKiosk(Entry entry, int index, Material postMaterial)
    {
        Bounds b = new Bounds(entry.display.position, Vector3.zero);
        bool found = false;
        foreach (Renderer r in entry.display.GetComponentsInChildren<Renderer>())
        {
            if (!r.enabled) continue;
            if (!found) { b = r.bounds; found = true; }
            else b.Encapsulate(r.bounds);
        }
        // Beside the driver's door, towards the front, turned to the visitor coming down the hall.
        Vector3 at = new Vector3(b.min.x - 0.42f, b.min.y, b.center.z + b.extents.z * 0.3f);
        RaycastHit hit;
        if (Physics.Raycast(at + Vector3.up * 1.5f, Vector3.down, out hit, 4f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            at.y = hit.point.y;
        Quaternion facing = Quaternion.LookRotation(new Vector3(-0.45f, 0f, 1f).normalized, Vector3.up);
        entry.kiosk = TestDriveKiosk.Create(transform, index, entry.display, entry.profile, at, facing, postMaterial);
        entry.kiosk.Requested = Request;
    }

    private static Material MakePostMaterial()
    {
        Shader lit = Shader.Find("Universal Render Pipeline/Lit");
        if (lit == null) return null;
        var m = new Material(lit) { name = "Test Drive Stand Metal" };
        m.SetColor("_BaseColor", new Color(0.2f, 0.21f, 0.23f));
        m.SetFloat("_Metallic", 0.85f);
        m.SetFloat("_Smoothness", 0.62f);
        return m;
    }

    // ------------------------------------------------------------------ frame

    private void Update()
    {
        player.Resolve();
        if (night != null) night.SetHead(player.Head);
        if (current != null && current.vehicle != null)
            current.vehicle.SetCabinDaylight(world != null && Driving ? world.Daylight : 1f);
        // Headlights follow the time of day.
        if (world != null && current != null && current.vehicle != null && Driving && world.IsNight != lastNight)
        {
            lastNight = world.IsNight;
            current.vehicle.SetLights(lastNight);
            if (current.dashboard != null && state == State.Seated) current.dashboard.Toast(lastNight ? "Night: headlights on" : "Morning: headlights off", 2.5f);
        }
        Transform head = player.Head;
        fader.Follow(head);
        switch (state)
        {
            case State.Showroom: UpdateShowroom(head); break;
            case State.Outside: UpdateOutside(head); break;
            case State.Seated: UpdateSeated(); break;
        }
        if (state != State.Outside) hint.Hide();
        else hint.Track(head);
    }

    private void UpdateShowroom(Transform head)
    {
        if (!player.IsXr) EnsureEventSystem(false);
        if (!TestDriveInput.Pressed(input.SelectCar) || head == null) return;
        RaycastHit hit;
        if (!Physics.Raycast(head.position, head.forward, out hit, 14f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Collide)) return;
        for (int i = 0; i < entries.Count; i++)
        {
            Entry e = entries[i];
            if (hit.transform.IsChildOf(e.display) || (e.kiosk != null && hit.transform.IsChildOf(e.kiosk.transform)))
            {
                Request(i);
                return;
            }
        }
    }

    private void UpdateOutside(Transform head)
    {
        TestDriveVehicle car = current.vehicle;
        if (car == null || head == null) return;
        Vector3 handle = car.HandlePoint.position;
        Vector3 flat = handle - head.position;
        flat.y = 0f;
        bool near = flat.magnitude < (player.IsXr ? 1.6f : 2.6f);
        bool xr = player.IsXr;

        if (UpdateHold(null)) return;

        if (!car.DoorOpen && !car.DoorClosed)
        {
            hint.Show(car.HandlePoint, new Vector3(-0.15f, 0.35f, 0f), "…", "");
            return;
        }
        if (car.DoorClosed)
        {
            hint.Show(car.HandlePoint, new Vector3(-0.15f, 0.35f, 0f), "Open the door",
                xr ? "Grip the handle, or press A" : (near ? "Press E" : "Walk to the driver's door"));
            bool grabbed = xr && (Grabbed(input.LeftGrip, input.LeftHandPosition, handle) || Grabbed(input.RightGrip, input.RightHandPosition, handle));
            if (grabbed || (near && TestDriveInput.Pressed(input.Interact))) car.SetDoor(true);
            return;
        }
        hint.Show(car.HandlePoint, new Vector3(-0.15f, 0.35f, 0f), "Get in",
            xr ? "Press A, or step into the seat" : "Press E");
        bool stepIn = xr && Vector3.Distance(head.position, car.EyeAnchor.position) < 0.55f;
        if (stepIn || (near && TestDriveInput.Pressed(input.Interact))) StartCoroutine(EnterCar());
    }

    private bool Grabbed(UnityEngine.InputSystem.InputAction grip, UnityEngine.InputSystem.InputAction position, Vector3 handle)
    {
        if (TestDriveInput.Read(grip) < 0.6f) return false;
        Vector3 hand;
        return player.TryGetHand(position, out hand) && Vector3.Distance(hand, handle) < 0.32f;
    }

    private void UpdateSeated()
    {
        TestDriveVehicle car = current.vehicle;
        if (car == null) return;
        float steer = TestDriveInput.Read(input.Steer);
        float magnitude = Mathf.Clamp01((Mathf.Abs(steer) - 0.08f) / 0.92f);
        steer = Mathf.Sign(steer) * Mathf.Pow(magnitude, 1.35f);
        car.SetDriverInput(TestDriveInput.Read(input.Throttle), TestDriveInput.Read(input.Brake), steer,
            TestDriveInput.Held(input.Handbrake), TestDriveInput.Held(input.Horn));

        if (TestDriveInput.Pressed(input.Gear))
        {
            if (!car.EngineRunning) car.StartEngine();
            else if (!car.ToggleDirection()) current.dashboard.Toast("Stop the car to change direction", 2f);
        }
        if (TestDriveInput.Pressed(input.Lights)) car.ToggleLights();
        bool xr = player.IsXr;
        if (!xr && TestDriveInput.Pressed(input.Recenter)) player.Recenter(car);
        player.UpdateDesktopSeat(input, car);
        current.dashboard.SetHelp(TestDriveInput.Held(input.Help) || (xr && TestDriveInput.Held(input.Menu)));

        bool recover = WatchForRecover(car, xr);
        float repair = UpdateRepairHold(car, xr);
        if (repair >= 1f)
        {
            current.dashboard.SetHold(0f);
            StartCoroutine(RepairSequence(recover));
            return;
        }
        if (UpdateHold(current.dashboard, repair, recover ? "Hold to recover" : "Hold to repair")) return;
        if (TestDriveInput.Pressed(input.Exit))
        {
            if (car.SpeedKmh < 3f) StartCoroutine(ExitCar());
            else current.dashboard.Toast("Stop the car to get out", 2f);
        }
    }

    /// <summary>Holding the menu button (Backspace) returns to the showroom. The bar shows that hold, or the repair
    /// hold (<paramref name="repair"/>, with its label) while that one is under way.</summary>
    private bool UpdateHold(TestDriveDashboard dashboard, float repair = 0f, string repairLabel = null)
    {
        if (TestDriveInput.Held(input.Menu)) holdTimer += Time.deltaTime;
        else holdTimer = 0f;
        if (dashboard != null)
        {
            if (repair > 0.01f) dashboard.SetHold(repair, repairLabel);
            else dashboard.SetHold(holdTimer / HoldToLeave, "Back to showroom");
        }
        if (holdTimer < HoldToLeave) return false;
        holdTimer = 0f;
        if (dashboard != null) dashboard.SetHold(0f);
        StartCoroutine(ReturnToShowroom());
        return true;
    }

    // ------------------------------------------------------------------ repair and recover

    /// <summary>
    /// Progress (0..1) of the repair hold: T or the gamepad's Select for 1 s, or in the headset the left thumbstick
    /// click for 1.5 s (a click shorter than 0.4 s recentres the seat on release instead). After a repair the button
    /// must be let go before it counts again.
    /// </summary>
    private float UpdateRepairHold(TestDriveVehicle car, bool xr)
    {
        float dt = Time.deltaTime;
        bool desktopHeld = TestDriveInput.Held(input.Repair);
        bool stickHeld = xr && TestDriveInput.Held(input.Recenter);
        if (xr)
        {
            if (stickHeld) recenterHeld += dt;
            else
            {
                if (recenterHeld > 0f && recenterHeld < RecenterTap && !repairLatch) player.Recenter(car);
                recenterHeld = 0f;
            }
        }
        repairHeld = desktopHeld ? repairHeld + dt : 0f;
        if (repairLatch)
        {
            if (!desktopHeld && !stickHeld) repairLatch = false;
            return 0f;
        }
        float progress = Mathf.Clamp01(repairHeld / DesktopRepairHold);
        if (xr && recenterHeld > RecenterTap)
            progress = Mathf.Max(progress, Mathf.Clamp01((recenterHeld - RecenterTap) / (VrRepairHold - RecenterTap)));
        if (progress >= 1f)
        {
            repairLatch = true;
            repairHeld = 0f;
        }
        return progress;
    }

    /// <summary>
    /// Watches for a car on its roof or side (2 s) or stuck with the accelerator down (4 s), and then offers the
    /// recovery: the same hold repairs the car and puts it back on the nearest lane. True while it is offered.
    /// </summary>
    private bool WatchForRecover(TestDriveVehicle car, bool xr)
    {
        float dt = Time.deltaTime;
        float upright = Vector3.Dot(car.transform.up, Vector3.up);
        flippedTime = upright < 0.35f ? flippedTime + dt : 0f;
        stuckTime = car.SpeedKmh < 0.5f && car.Throttle > 0.5f ? stuckTime + dt : 0f;
        if (flippedTime >= 2f || stuckTime >= 4f) recoverOffered = true;
        else if (recoverOffered && upright > 0.8f && car.SpeedKmh > 3f) recoverOffered = false;
        if (recoverOffered && Time.time >= recoverHintAt)
        {
            recoverHintAt = Time.time + 1.2f;
            current.dashboard.Toast(xr ? "Hold the left stick to recover" : "Hold T to recover", 1.5f);
        }
        return recoverOffered;
    }

    /// <summary>Fade out, restore the car (and when recovering, put it on the nearest lane with the engine
    /// running), fade back in.</summary>
    private IEnumerator RepairSequence(bool recover)
    {
        state = State.Busy;
        TestDriveVehicle car = current.vehicle;
        car.ClearDriverInput();
        yield return fader.FadeOut(player.Head, 0.25f);
        car.Repair();
        if (recover)
        {
            Vector3 position;
            Quaternion rotation;
            if (FindLanePoint(car, out position, out rotation)) car.PlaceOnRoad(position, rotation);
            else car.PlaceOnRoad(car.transform.position + Vector3.up * 0.3f,
                Quaternion.LookRotation(FlatHeading(car.transform), Vector3.up));
            if (player.IsXr) player.Recenter(car);
        }
        recoverOffered = false;
        flippedTime = stuckTime = 0f;
        yield return null;
        yield return fader.FadeIn(player.Head, 0.25f);
        if (state == State.Busy && current != null && current.vehicle == car) state = State.Seated;
        if (current != null && current.dashboard != null) current.dashboard.Toast("Repaired", 2f);
    }

    private static Vector3 FlatHeading(Transform car)
    {
        Vector3 f = Vector3.ProjectOnPlane(car.forward, Vector3.up);
        if (f.sqrMagnitude < 0.01f) f = Vector3.ProjectOnPlane(car.up, Vector3.up);
        if (f.sqrMagnitude < 0.0001f) f = Vector3.forward;
        return f.normalized;
    }

    /// <summary>
    /// The nearest lane: on the closest street (kept 8 m from its ends), in the travel direction nearest the car's
    /// heading, 1.9 m right of the centre line, on the ground; moved along the street when something stands there.
    /// </summary>
    private bool FindLanePoint(TestDriveVehicle car, out Vector3 position, out Quaternion rotation)
    {
        position = Vector3.zero;
        rotation = Quaternion.identity;
        List<TestDriveCity.Street> streets = TestDriveCity.Streets;
        if (streets == null || streets.Count == 0) return false;
        Vector3 at = car.transform.position;
        Vector3 heading = FlatHeading(car.transform);
        int best = -1;
        float bestDistance = float.MaxValue, bestAlong = 0f;
        for (int i = 0; i < streets.Count; i++)
        {
            TestDriveCity.Street s = streets[i];
            float a0 = Mathf.Min(s.from, s.to) + 8f, a1 = Mathf.Max(s.from, s.to) - 8f;
            if (a1 < a0) a0 = a1 = (s.from + s.to) * 0.5f;
            float along = Mathf.Clamp(s.eastWest ? at.x : at.z, a0, a1);
            Vector3 p = s.eastWest ? new Vector3(along, 0f, s.centre) : new Vector3(s.centre, 0f, along);
            float d = new Vector2(p.x - at.x, p.z - at.z).sqrMagnitude;
            if (d < bestDistance) { bestDistance = d; best = i; bestAlong = along; }
        }
        if (best < 0) return false;
        TestDriveCity.Street street = streets[best];
        Vector3 axis = street.eastWest ? Vector3.right : Vector3.forward;
        Vector3 direction = Vector3.Dot(axis, heading) >= 0f ? axis : -axis;
        Vector3 right = Vector3.Cross(Vector3.up, direction);
        float lo = Mathf.Min(street.from, street.to) + 8f, hi = Mathf.Max(street.from, street.to) - 8f;
        if (hi < lo) lo = hi = (street.from + street.to) * 0.5f;
        rotation = Quaternion.LookRotation(direction, Vector3.up);
        // Try the point itself, then further along the lane (both ways) if a car or a wall is in the way.
        for (int attempt = 0; attempt < 7; attempt++)
        {
            float shift = attempt == 0 ? 0f : ((attempt + 1) / 2) * 7f * (attempt % 2 == 1 ? 1f : -1f);
            float along = Mathf.Clamp(bestAlong + shift, lo, hi);
            Vector3 p = (street.eastWest ? new Vector3(along, 0f, street.centre) : new Vector3(street.centre, 0f, along)) + right * LaneOffset;
            p.y = GroundBelow(p, car.transform);
            if (attempt < 6 && Blocked(p, rotation, car)) continue;
            position = p + Vector3.up * 0.04f;
            return true;
        }
        return false;
    }

    private float GroundBelow(Vector3 p, Transform car)
    {
        int count = Physics.RaycastNonAlloc(new Vector3(p.x, 40f, p.z), Vector3.down, groundHits, 80f,
            Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        float bestY = float.NegativeInfinity;
        for (int i = 0; i < count; i++)
        {
            Collider c = groundHits[i].collider;
            if (c == null || c.transform.IsChildOf(car) || c.attachedRigidbody != null && !c.attachedRigidbody.isKinematic) continue;
            // The road surface: the highest hit no more than 3 m above the street level (skips canopies and wires).
            float y = groundHits[i].point.y;
            if (y < 3f && y > bestY) bestY = y;
        }
        return float.IsNegativeInfinity(bestY) ? 0f : bestY;
    }

    private bool Blocked(Vector3 p, Quaternion rotation, TestDriveVehicle car)
    {
        Vector3 centre = p + Vector3.up * 1f;
        Vector3 half = new Vector3(car.HalfWidth + 0.3f, 0.45f, car.HalfLength + 0.5f);
        int count = Physics.OverlapBoxNonAlloc(centre, half, overlap, rotation, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < count; i++)
            if (overlap[i] != null && !overlap[i].transform.IsChildOf(car.transform)) return true;
        return false;
    }

    // ------------------------------------------------------------------ transitions

    public void Request(int index)
    {
        if (state != State.Showroom || index < 0 || index >= entries.Count) return;
        StartCoroutine(StartTestDrive(entries[index]));
    }

    private IEnumerator StartTestDrive(Entry entry)
    {
        state = State.Busy;
        yield return fader.FadeOut(player.Head, 0.45f);
        PauseShowroom(true);
        // Building takes a moment the first time (wheels, door, cabin); the view stays black meanwhile.
        yield return null;
        if (entry.vehicle == null)
        {
            entry.vehicle = TestDriveCarBuilder.Build(entry.template, entry.profile);
            entry.template = null;
            entry.vehicle.transform.SetParent(transform, false);
            entry.dashboard = TestDriveDashboard.Create(entry.vehicle, player.IsXr);
            entry.vehicle.Dashboard = entry.dashboard;
            entry.vehicle.VisitorBody = TestDriveDriver.SeatVisitor(entry.vehicle);
            if (entry.vehicle.VisitorBody != null) entry.vehicle.VisitorBody.gameObject.SetActive(false);
        }
        if (current != null && current != entry && current.vehicle != null) current.vehicle.gameObject.SetActive(false);
        current = entry;
        TestDriveTraffic.EnsureTrafficColliders();
        TestDriveDriver.PopulateTraffic();
        if (world != null) world.SetRunning(true);
        if (savedFixedStep < 0f) savedFixedStep = Time.fixedDeltaTime;
        Time.fixedDeltaTime = FixedStepWhileDriving;

        TestDriveVehicle car = entry.vehicle;
        car.gameObject.SetActive(true);
        // Every visitor gets a pristine car, and the controls card introduces itself again.
        car.Repair();
        TestDriveDashboard.ResetIntro();
        recoverOffered = repairLatch = false;
        flippedTime = stuckTime = recenterHeld = repairHeld = 0f;
        car.Park(GroundedSpawn(), Quaternion.LookRotation(SpawnHeading, Vector3.up));
        if (world != null) { lastNight = world.IsNight; car.SetLights(lastNight); }
        RaiseDriveStarted(car);
        if (night != null) night.SetRunning(true, car);
        // The GLB traffic cars' deformers are built here in the fade, not in the physics step of their first hit
        // (after the night lights, which give them their lamp meshes).
        TestDriveDeform.PrewarmTraffic();
        entry.dashboard.SetVisible(false);
        yield return new WaitForFixedUpdate();
        player.StandAt(car.ExitPoint.position, car.ExitPoint.forward);
        // Draw the dusk and night lighting states once under the first start fade, so their shader variants are loaded
        // and their pipelines created here and not mid-drive at nightfall.
        if (world != null && !nightVariantsWarm)
        {
            nightVariantsWarm = true;
            float keepHour = world.Hour;
            // 19.95: lantern and headlight cookies on, the sun still casting cascaded shadows (_LIGHT_COOKIES with
            // _MAIN_LIGHT_SHADOWS_CASCADE). 22: moonlight; on the Quest no moon shadows, so an empty shadowmap
            // (_MAIN_LIGHT_SHADOWS with _LIGHT_COOKIES).
            foreach (float h in new[] { 19.95f, 22f })
            {
                world.SetHour(h);
                lastNight = world.IsNight;
                car.SetLights(lastNight);
                // The street lights and night glow switch in their own Update: 3 frames let every light render once.
                for (int i = 0; i < 3; i++) yield return null;
            }
            world.SetHour(keepHour);
            lastNight = world.IsNight;
            car.SetLights(lastNight);
            yield return null;
        }
        state = State.Outside;
        yield return null;
        yield return fader.FadeIn(player.Head, 0.6f);
    }

    private static void RaiseDriveStarted(TestDriveVehicle car)
    {
        try { DriveStarted?.Invoke(car); }
        catch (System.Exception e) { Debug.LogException(e); }
    }

    private static void RaiseDriveEnded()
    {
        try { DriveEnded?.Invoke(); }
        catch (System.Exception e) { Debug.LogException(e); }
    }

    private static Vector3 GroundedSpawn()
    {
        RaycastHit hit;
        Vector3 p = SpawnPosition;
        if (Physics.Raycast(p + Vector3.up * 5f, Vector3.down, out hit, 12f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            p.y = hit.point.y;
        return p + Vector3.up * 0.04f;
    }

    private IEnumerator EnterCar()
    {
        state = State.Busy;
        TestDriveVehicle car = current.vehicle;
        yield return fader.FadeOut(player.Head, 0.3f);
        player.Seat(car);
        if (car.VisitorBody != null) car.VisitorBody.gameObject.SetActive(true);
        car.SetDoor(false);
        current.dashboard.SetVisible(true);
        yield return null;
        player.Recenter(car);
        yield return fader.FadeIn(player.Head, 0.45f);
        state = State.Seated;
        yield return new WaitForSeconds(0.6f);
        if (state == State.Seated && !car.EngineRunning) car.StartEngine();
        current.dashboard.Toast(player.IsXr ? "Right trigger: go, left trigger: brake (hold when stopped to reverse)" : "W: go, S: brake (hold when stopped to reverse)", 6f);
    }

    private IEnumerator ExitCar()
    {
        state = State.Busy;
        TestDriveVehicle car = current.vehicle;
        car.ClearDriverInput();
        car.SetSelector(TestDriveVehicle.Selector.P);
        car.StopEngine();
        car.SetDoor(true);
        yield return new WaitForSeconds(0.55f);
        yield return fader.FadeOut(player.Head, 0.3f);
        current.dashboard.SetVisible(false);
        if (car.VisitorBody != null) car.VisitorBody.gameObject.SetActive(false);
        player.StandAt(car.ExitPoint.position, car.ExitPoint.forward);
        yield return null;
        yield return fader.FadeIn(player.Head, 0.45f);
        car.SetDoor(false);
        state = State.Outside;
    }

    private IEnumerator ReturnToShowroom()
    {
        state = State.Busy;
        yield return fader.FadeOut(player.Head, 0.5f);
        if (current != null && current.vehicle != null)
        {
            current.vehicle.ClearDriverInput();
            if (current.dashboard != null) current.dashboard.SetVisible(false);
            if (current.vehicle.VisitorBody != null) current.vehicle.VisitorBody.gameObject.SetActive(false);
            Transform kiosk = current.kiosk != null ? current.kiosk.transform : current.display;
            Vector3 front = kiosk.position + kiosk.forward * 1.3f;
            player.StandAt(front, -kiosk.forward);
            current.vehicle.Repair();
            current.vehicle.gameObject.SetActive(false);
            RaiseDriveEnded();
            // Traffic deformers go before the night lights hand the traffic its own lamp meshes back.
            TestDriveDeform.ReleaseTraffic();
        }
        if (savedFixedStep > 0f) Time.fixedDeltaTime = savedFixedStep;
        PauseShowroom(false);
        if (world != null) world.SetRunning(false);
        if (night != null) night.SetRunning(false, null);
        state = State.Showroom;
        yield return null;
        yield return fader.FadeIn(player.Head, 0.6f);
    }

    // ------------------------------------------------------------------ showroom systems

    /// <summary>The Car Explorer (its controller buttons would act on the hero car from the city) and Remy (he
    /// would follow the visitor out) pause during the drive.</summary>
    private void PauseShowroom(bool pause)
    {
        if (pause)
        {
            paused.Clear();
            foreach (CarExplorerController explorer in FindObjectsByType<CarExplorerController>(FindObjectsSortMode.None))
                if (explorer.enabled) { explorer.enabled = false; paused.Add(explorer); }
            foreach (ShowroomPresenterAgent presenter in FindObjectsByType<ShowroomPresenterAgent>(FindObjectsSortMode.None))
                if (presenter.enabled) { presenter.enabled = false; paused.Add(presenter); }
            return;
        }
        for (int i = 0; i < paused.Count; i++)
            if (paused[i] != null) paused[i].enabled = true;
        paused.Clear();
    }

    private void EnsureEventSystem(bool xr)
    {
        if (EventSystem.current != null) return;
        var go = new GameObject("Test Drive Event System");
        go.transform.SetParent(transform, false);
        go.AddComponent<EventSystem>().sendNavigationEvents = false;
        if (xr) go.AddComponent<XRUIInputModule>();
        else
        {
            InputSystemUIInputModule module = go.AddComponent<InputSystemUIInputModule>();
            module.cursorLockBehavior = InputSystemUIInputModule.CursorLockBehavior.ScreenCenter;
        }
    }
}
