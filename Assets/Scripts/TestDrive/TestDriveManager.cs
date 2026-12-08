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
/// the headset). A car that comes to rest on its roof or side is put back on its wheels where it lies, automatically
/// and without repairing it; a beached or stuck car is offered the same recovery by that hold. In the headset a
/// rollover fades the view to black until the car is back on its wheels. Every visitor starts with a pristine car.
/// The Car Explorer and Remy pause while the visitor is out.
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
    // Repair and recover.
    private float recenterHeld, repairHeld;
    private bool repairLatch;
    private float settledTime, beachedTime, stuckTime, recoverHintAt, flippedTime, smoothSpeed;
    private bool recoverOffered, comfortBlack;
    private readonly RaycastHit[] groundHits = new RaycastHit[16];
    private readonly Collider[] overlap = new Collider[16];
    // Recovery: settled below these speeds for this long; a roll rate or tilt that fades the headset view to black.
    private const float SettleSpeed = 0.6f, SettleSeconds = 1f, BeachedSeconds = 1.5f, StuckSeconds = 3f;
    private const float ComfortRollRate = 1.5f, ComfortUpright = 0.3f, ComfortFadeSeconds = 0.2f;
    private const float RecoverLift = 0.06f, SpiralStep = 0.5f, SpiralRadius = 5f;
    // A car on its roof that never quite rests (rocking on a kerb, wedged against a wall): recovered after this long
    // upside down once its smoothed speed is low.
    private const float FlippedFallbackSeconds = 2f, FlippedFallbackSpeed = 1f;
    // The six crush boxes at rest (car space), taken when the pristine car starts a drive: the recovery's clearance.
    private readonly Vector3[] restBoxCentre = new Vector3[6], restBoxHalf = new Vector3[6];
    private readonly Quaternion[] restBoxRotation = new Quaternion[6];
    private int restBoxes;

    /// <summary>For the checks: while true the seat does not write the controls to the car (a script drives it).</summary>
    public static bool ScriptedDriving;
    /// <summary>For the checks: the headset's comfort fade also on the desktop.</summary>
    public static bool ForceComfortFade;
    /// <summary>For the crash tools: no automatic recovery and no recovery hold while true (a crash run is watched to
    /// its end).</summary>
    public static bool SuppressRecovery;
    /// <summary>Recoveries done in this session, and when the last one started (Time.time), for the checks.</summary>
    public int Recoveries { get; private set; }
    public float LastRecoverStartedAt { get; private set; } = -10f;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        ScriptedDriving = false;
        ForceComfortFade = false;
        SuppressRecovery = false;
    }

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
        float throttle = TestDriveInput.Read(input.Throttle);
        if (!ScriptedDriving)
        {
            float steer = TestDriveInput.Read(input.Steer);
            float magnitude = Mathf.Clamp01((Mathf.Abs(steer) - 0.08f) / 0.92f);
            steer = Mathf.Sign(steer) * Mathf.Pow(magnitude, 1.35f);
            car.SetDriverInput(throttle, TestDriveInput.Read(input.Brake), steer,
                TestDriveInput.Held(input.Handbrake), TestDriveInput.Held(input.Horn));
        }
        // A stalled engine starts again on the accelerator.
        if (!car.EngineRunning && !car.EngineStarting && throttle > 0.1f) car.StartEngine();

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

        bool flipped;
        bool recover = WatchForRecover(car, xr, out flipped);
        if (flipped)
        {
            // On its roof or side and at rest: back on its wheels at once, no button (a visitor is never stuck).
            current.dashboard.SetHold(0f);
            StartCoroutine(RecoverSequence());
            return;
        }
        float repair = UpdateRepairHold(car, xr);
        if (repair >= 1f)
        {
            current.dashboard.SetHold(0f);
            StartCoroutine(recover ? RecoverSequence() : RepairSequence());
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
    /// Watches the car: at rest (under 0.6 m/s and 0.6 rad/s for 1 s) on its roof or side it is flipped back at once
    /// (<paramref name="flipped"/>); beached (at most one wheel on the ground for 1.5 s at rest) or stuck (accelerator
    /// down and not moving for 3 s), the hold is offered. In the headset (or when forced for the checks) a rollover
    /// (a roll rate above 1.5 rad/s or the car tipped past 73 degrees) fades the view to black until the car is back on
    /// its wheels. True while the hold is offered.
    /// </summary>
    private bool WatchForRecover(TestDriveVehicle car, bool xr, out bool flipped)
    {
        flipped = false;
        float dt = Time.deltaTime;
        Rigidbody body = car.Body;
        Transform t = car.transform;
        float upright = Vector3.Dot(t.up, Vector3.up);
        Vector3 w = body.angularVelocity;
        bool still = body.linearVelocity.sqrMagnitude < SettleSpeed * SettleSpeed && w.sqrMagnitude < SettleSpeed * SettleSpeed;
        settledTime = still ? settledTime + dt : 0f;
        bool settled = settledTime >= SettleSeconds;
        smoothSpeed += (body.linearVelocity.magnitude - smoothSpeed) * Mathf.Clamp01(dt / 0.5f);
        flippedTime = upright < 0.5f ? flippedTime + dt : 0f;

        if (xr || ForceComfortFade)
        {
            float roll = Mathf.Abs(Vector3.Dot(w, t.forward));
            if (roll > ComfortRollRate || upright < ComfortUpright) comfortBlack = true;
            if (comfortBlack)
            {
                // Back on its wheels by itself: the view comes back once it rests.
                if (upright >= 0.5f && settled) comfortBlack = false;
                else fader.FadeTo(player.Head, 1f, ComfortFadeSeconds);
            }
            if (!comfortBlack && fader.Alpha > 0f) fader.FadeTo(player.Head, 0f, 0.5f);
        }
        else if (comfortBlack)
        {
            comfortBlack = false;
            fader.FadeTo(player.Head, 0f, 0f);
        }

        if (SuppressRecovery)
        {
            recoverOffered = false;
            beachedTime = stuckTime = 0f;
            return false;
        }
        if (upright < 0.5f && (settled || flippedTime >= FlippedFallbackSeconds && smoothSpeed < FlippedFallbackSpeed))
        {
            flipped = true;
            return false;
        }
        int grounded = 0;
        for (int i = 0; i < car.Wheels.Count; i++)
        {
            WheelCollider wheel = car.Wheels[i].collider;
            if (wheel != null && wheel.isGrounded) grounded++;
        }
        beachedTime = settled && upright >= 0.5f && grounded <= 1 ? beachedTime + dt : 0f;
        stuckTime = car.Throttle > 0.5f && car.SpeedKmh < 0.5f ? stuckTime + dt : 0f;
        if (beachedTime >= BeachedSeconds || stuckTime >= StuckSeconds) recoverOffered = true;
        else if (recoverOffered && upright > 0.8f && car.SpeedKmh > 3f) recoverOffered = false;
        if (recoverOffered && Time.time >= recoverHintAt)
        {
            recoverHintAt = Time.time + 1.2f;
            current.dashboard.Toast(xr ? "Hold the left stick to recover" : "Hold T to recover", 1.5f);
        }
        return recoverOffered;
    }

    /// <summary>Fade out, repair the car where it stands, fade back in.</summary>
    private IEnumerator RepairSequence()
    {
        state = State.Busy;
        TestDriveVehicle car = current.vehicle;
        car.ClearDriverInput();
        yield return fader.FadeOut(player.Head, 0.25f);
        car.Repair();
        recoverOffered = comfortBlack = false;
        settledTime = beachedTime = stuckTime = flippedTime = 0f;
        yield return null;
        yield return fader.FadeIn(player.Head, 0.25f);
        if (state == State.Busy && current != null && current.vehicle == car) state = State.Seated;
        if (current != null && current.dashboard != null) current.dashboard.Toast("Repaired", 2f);
    }

    /// <summary>
    /// Puts the car back on its wheels where it lies, without repairing it (dents, crush, broken wheels and glass
    /// stay): under a fade, the centre of mass projected down to the ground, the car's heading, the rest-size body
    /// boxes checked for room (a spiral out to 5 m in 0.5 m steps if not, the road surface first, the nearest lane as
    /// the last resort); the engine keeps running.
    /// </summary>
    private IEnumerator RecoverSequence()
    {
        state = State.Busy;
        LastRecoverStartedAt = Time.time;
        TestDriveVehicle car = current.vehicle;
        car.ClearDriverInput();
        if (!fader.Opaque) yield return fader.FadeOut(player.Head, 0.35f);
        Rigidbody body = car.Body;
        body.isKinematic = true;
        Transform t = car.transform;
        Quaternion rotation = Quaternion.LookRotation(FlatHeading(t), Vector3.up);
        Vector3 centre = body.worldCenterOfMass;
        Vector3 offset = rotation * new Vector3(body.centerOfMass.x, 0f, body.centerOfMass.z);
        Vector3 position;
        if (!FindRecoverSpot(car, centre, offset, rotation, out position))
        {
            Quaternion laneRotation;
            if (FindLanePoint(car, out position, out laneRotation)) rotation = laneRotation;
            else position = new Vector3(centre.x, centre.y + 0.5f, centre.z) - offset;
        }
        car.PlaceOnRoad(position, rotation);
        body.linearVelocity = Vector3.zero;
        body.angularVelocity = Vector3.zero;
        if (player.IsXr) player.Recenter(car);
        recoverOffered = comfortBlack = false;
        settledTime = beachedTime = stuckTime = flippedTime = 0f;
        yield return null;
        yield return fader.FadeIn(player.Head, 0.5f);
        Recoveries++;
        if (state == State.Busy && current != null && current.vehicle == car) state = State.Seated;
        if (current != null && current.dashboard != null) current.dashboard.Toast("Car back on its wheels", 2f);
    }

    /// <summary>Where the recovered car goes: the ground under its centre of mass if the rest-size body boxes fit there,
    /// else the first free spot on a 0.5 m spiral out to 5 m (on the road surface first, then anywhere).</summary>
    private bool FindRecoverSpot(TestDriveVehicle car, Vector3 centre, Vector3 offset, Quaternion rotation, out Vector3 position)
    {
        Transform t = car.transform;
        float road;
        position = Vector3.zero;
        if (!GroundUnder(centre, centre.y + 1f, t, out road)) return false;
        Vector3 here = new Vector3(centre.x, road + RecoverLift, centre.z) - offset;
        if (!RecoverBlocked(here, rotation, car))
        {
            position = here;
            return true;
        }
        for (int pass = 0; pass < 2; pass++)
            for (float r = SpiralStep; r <= SpiralRadius + 1e-3f; r += SpiralStep)
            {
                int steps = Mathf.Max(6, Mathf.CeilToInt(2f * Mathf.PI * r / SpiralStep));
                for (int k = 0; k < steps; k++)
                {
                    float a = (k + 0.5f * (Mathf.RoundToInt(r / SpiralStep) & 1)) * (2f * Mathf.PI / steps);
                    Vector3 p = new Vector3(centre.x + Mathf.Cos(a) * r, centre.y, centre.z + Mathf.Sin(a) * r);
                    float y;
                    if (!GroundUnder(p, centre.y + 1.5f, t, out y)) continue;
                    // The road first: no higher than the ground the car lies on (kerbs and sidewalks are higher).
                    if (pass == 0 && y > road + 0.05f) continue;
                    Vector3 candidate = new Vector3(p.x, y + RecoverLift, p.z) - offset;
                    if (RecoverBlocked(candidate, rotation, car)) continue;
                    position = candidate;
                    return true;
                }
            }
        return false;
    }

    /// <summary>The highest ground below <paramref name="top"/> under a point: the car's own colliders, loose debris,
    /// moving bodies and triggers are ignored.</summary>
    private bool GroundUnder(Vector3 p, float top, Transform car, out float y)
    {
        int count = Physics.RaycastNonAlloc(new Vector3(p.x, top, p.z), Vector3.down, groundHits, 12f,
            Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        y = float.NegativeInfinity;
        for (int i = 0; i < count; i++)
        {
            Collider c = groundHits[i].collider;
            if (c == null || c.transform.IsChildOf(car) || c.gameObject.layer == TestDriveCarParts.DebrisLayer) continue;
            if (c.attachedRigidbody != null && !c.attachedRigidbody.isKinematic) continue;
            if (groundHits[i].point.y > y) y = groundHits[i].point.y;
        }
        return !float.IsNegativeInfinity(y);
    }

    /// <summary>The rest-size body boxes at a pose overlap something (not the car itself, not loose debris).</summary>
    private bool RecoverBlocked(Vector3 position, Quaternion rotation, TestDriveVehicle car)
    {
        if (restBoxes == 0) CaptureRestBoxes(car);
        for (int b = 0; b < restBoxes; b++)
        {
            Vector3 c = position + rotation * restBoxCentre[b];
            Vector3 half = new Vector3(Mathf.Max(0.05f, restBoxHalf[b].x - 0.02f), Mathf.Max(0.05f, restBoxHalf[b].y - 0.02f), Mathf.Max(0.05f, restBoxHalf[b].z - 0.02f));
            int count = Physics.OverlapBoxNonAlloc(c, half, overlap, rotation * restBoxRotation[b], Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                Collider o = overlap[i];
                if (o == null || o.transform.IsChildOf(car.transform) || o.gameObject.layer == TestDriveCarParts.DebrisLayer) continue;
                return true;
            }
        }
        return false;
    }

    /// <summary>The six crush boxes of the pristine car (nose, core, tail and cabin), in car space.</summary>
    private void CaptureRestBoxes(TestDriveVehicle car)
    {
        restBoxes = 0;
        Transform t = car.transform;
        IReadOnlyList<BoxCollider> boxes = car.CrushBoxes;
        for (int b = 0; b < boxes.Count && restBoxes < restBoxCentre.Length; b++)
        {
            BoxCollider box = boxes[b];
            if (box == null) continue;
            Transform bt = box.transform;
            Vector3 s = bt.lossyScale;
            restBoxCentre[restBoxes] = t.InverseTransformPoint(bt.TransformPoint(box.center));
            restBoxHalf[restBoxes] = new Vector3(Mathf.Abs(box.size.x * s.x), Mathf.Abs(box.size.y * s.y), Mathf.Abs(box.size.z * s.z)) * 0.5f;
            restBoxRotation[restBoxes] = Quaternion.Inverse(t.rotation) * bt.rotation;
            restBoxes++;
        }
        if (restBoxes == 0)
        {
            restBoxCentre[0] = new Vector3(0f, car.Height * 0.5f + 0.1f, 0f);
            restBoxHalf[0] = new Vector3(car.HalfWidth, car.Height * 0.5f - 0.1f, car.HalfLength);
            restBoxRotation[0] = Quaternion.identity;
            restBoxes = 1;
        }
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
        recoverOffered = repairLatch = comfortBlack = false;
        settledTime = beachedTime = stuckTime = flippedTime = recenterHeld = repairHeld = 0f;
        car.Park(GroundedSpawn(), Quaternion.LookRotation(SpawnHeading, Vector3.up));
        // The pristine body boxes: the recovery checks for room with these (the crush shrinks the live ones).
        CaptureRestBoxes(car);
        if (world != null) { lastNight = world.IsNight; car.SetLights(lastNight); }
        RaiseDriveStarted(car);
        if (night != null) night.SetRunning(true, car);
        // The GLB traffic cars' deformers are built here in the fade, not in the physics step of their first hit
        // (after the night lights, which give them their lamp meshes).
        TestDriveDeform.PrewarmTraffic();
        entry.dashboard.SetVisible(false);
        yield return new WaitForFixedUpdate();
        player.StandAt(car.ExitPoint.position, car.ExitPoint.forward);
        // Under the first start fade: every material drawn with the day, dusk and night keyword sets (and the crash,
        // damage, instrument and bay materials), so nothing compiles mid-drive at nightfall or at the first crash.
        if (world != null)
        {
            yield return TestDriveShaderWarmup.Run(world, car, player);
            lastNight = world.IsNight;
            car.SetLights(lastNight);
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
