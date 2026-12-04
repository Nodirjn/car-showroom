using UnityEngine;

/// <summary>
/// Where the panel's world canvas is (XR and the floating desktop panel). Auto: a satellite of the car, world-locked in
/// the room beside the car on the visitor's side, just outside the car's silhouette as seen from the visitor (never
/// between the visitor and the car), a little nearer than the car's centre and a little below the eye, turned toward
/// the eye (yaw only). The canvas is scaled with its distance, so the panel keeps one size in the view (desktop: 32 %
/// of the width of a 16:9 view; XR: the size 0.42 m has at 0.47 m), within limits. The pose stays while the visitor
/// turns the head or looks at parts. The spot is planned again, and glided to in 0.5 s, only once the visitor's
/// bearing round the car changed by 30 degrees, the distance to it by 35 %, or the panel would cover the car from where
/// the visitor now stands; the first pose, a new camera, field of view or aspect and a jump of the eye of 2 m put it
/// there at once. A press, a drag or a poke hover on the panel holds it. Where the car fills the view (its middle and
/// the whole panel no longer fit in it) the plan tucks the panel: Tucked asks the HUD to fold it to its strip, a pill
/// at the edge of the view (SetFolded picks the pill's pose or the open panel's). Placed: where a drag of the grab bar
/// left it (XR: a ray, a fingertip or a near grab, then under the XR Origin, so teleport, snap turn and stick moves
/// carry it; desktop: the mouse slides it in its plane) or where Follow me was turned off; it re-aims its yaw lazily
/// and goes back beside the car once the visitor walks away from it. BringBack (Bring panel to me) puts it back beside
/// the car. The HUD reads the viewport rectangle it covers. Every pose is a world pose.
/// </summary>
internal sealed class CarExplorerPanelPlacement
{
    public enum Mode { Auto, Placed }

    // The satellite: the panel's near edge this many degrees outside the car's silhouette (the footprint of its rest
    // box as seen from the eye), its distance the eye's distance to the car's centre less 0.3 of the car's radius
    // (within 0.8 and 4 m), its centre 0.1 of that distance below the eye and never lower than 0.9 m above the car's
    // floor. Without a car it stands beside a point 3 m ahead of the eye.
    private const float Gap = 4f;
    private const float RadiusInset = 0.3f;
    private const float MinDistance = 0.8f;
    private const float MaxDistance = 4f;
    private const float DropShare = 0.1f;
    private const float MinHeight = 0.9f;
    private const float NoCarDistance = 3f;
    // Planned again once the bearing round the car turned this far, the distance to it changed by this share, or the
    // panel reaches this many degrees into the car's silhouette; glided to in this time. A jump of the eye of this
    // many metres in a frame puts it there at once.
    private const float ReplanBearing = 30f;
    private const float ReplanDistance = 0.35f;
    private const float CoverTolerance = 2f;
    private const float GlideSeconds = 0.5f;
    private const float Jump = 2f;
    // A change of the field of view (degrees) or the aspect (hundredths) beyond this is a new view: planned at once.
    private const float ViewChange = 0.5f;
    // The view: the car's middle and the whole panel must fit in its width less this margin at each edge, else the
    // panel is tucked; it opens again with 3 degrees to spare. The tucked pill keeps the margin from the view's edge
    // and comes in front of the car: at most 0.75 of the eye's distance to the footprint, not nearer than 0.6 m.
    private const float ViewMargin = 2f;
    private const float TuckSpare = 3f;
    private const float TuckDepthShare = 0.75f;
    private const float TuckMinDistance = 0.6f;
    // The side is kept; it changes when the other side has this many degrees more room in the view, or when a static
    // collider stands between the eye and the panel's outer edge on this side and not on the other.
    private const float SideRoom = 15f;
    // Size in the view. Desktop: this share of the width of a 16:9 view with the camera's vertical field of view; XR:
    // the width 0.42 m has at 0.47 m. Scale limits relative to the canvas's unit.
    private const float DeskWidthShare = 0.32f;
    private const float DeskAspect = 16f / 9f;
    private const float XrWidthPerMetre = 0.42f / 0.47f;
    private const float DeskMinScale = 0.6f;
    private const float DeskMaxScale = 5.5f;
    private const float XrMinScale = 1f;
    private const float XrMaxScale = 4f;

    // Placed facing: the yaw holds while the panel is nearly above or below the eye; the pitch stays readable.
    private const float FlatHold = 0.15f;
    private const float MinPitch = -15f;
    private const float MaxPitch = 55f;

    // Placed: the yaw re-aims once it is clearly off; a panel the visitor walked away from goes back to the car.
    private const float ReaimError = 25f;
    private const float ReaimEnd = 1f;
    private const float ReaimRate = 6f;
    private const float RecallDistance = 1.5f;
    private const float RecallSeconds = 2f;

    // XR drags: the reach and height the panel may be moved to, and how fast it follows the grab point (and comes to
    // scale 1, its size in the hand).
    private const float MinReach = 0.35f;
    private const float MaxReach = 0.75f;
    private const float BelowEye = 0.70f;
    private const float AboveEye = 0.10f;
    private const float RayFollowRate = 25f;
    private const float NearFollowRate = 40f;
    private const float TurnFollowRate = 15f;
    // A mouse drag of the bar keeps the panel within this reach of the eye.
    private const float DeskDragMin = 0.5f;
    private const float DeskDragMax = 6f;
    // A drag that moved the panel further than this leaves it Placed.
    private const float PlacedMove = 0.02f;

    // New presses are refused for a moment after a jump, a fast glide frame or the end of a drag.
    private const float GuardMove = 0.02f;
    private const float GuardSeconds = 0.25f;

    private enum DragKind { None, Ray, Poke, Near }

    // The car's side the satellite stands on, as the visitor sees it: right (+1) until a plan or a drag changes it.
    // Kept for the Play session.
    private static float side = 1f;
    private static readonly RaycastHit[] wallHits = new RaycastHit[8];

    private readonly Transform canvas;
    private readonly RectTransform canvasRect;
    // Metres per canvas unit at scale 1, and the open panel's and the pill's widths in metres at scale 1.
    private readonly float unit;
    private readonly float openWidth;
    private readonly float foldedWidth;
    private readonly Vector3[] corners = new Vector3[4];
    private RectTransform coverBelow;

    private Mode mode = Mode.Auto;
    private bool desk;
    private bool hasPose;
    private bool reaiming;
    private float recallTime;
    // A desktop drag or Follow me off may leave the panel further away: it goes back to the car once the visitor is
    // this much further from it than RecallDistance (0 for XR drags, which leave it within reach).
    private float placedReach;
    private float clock;
    private float guardUntil = -1f;
    private Vector3 lastEye;
    private Vector3 lastForward = Vector3.forward;
    private bool hasView;
    private Vector3 stepEye;
    private bool hasStepEye;
    private float scale = 1f;

    // The car: its rest centre, the half sizes of its rest box's footprint, its radius (half the footprint's
    // diagonal), its floor (the box's bottom) and its root (the wall test leaves its colliders out).
    private bool hasCar;
    private Vector3 carCentre;
    private float carHalfX, carHalfZ, carRadius, carFloor;
    private Transform carRoot;

    // The plan: the centre, bearing (centre to eye, flat) and distance it was made at, the open panel's and the pill's
    // poses with the canvas's scale, whether it is tucked, which pose shows, and the camera it was made for.
    private bool planned;
    private bool replanRequested;
    private int snapFrame = -1;
    private int planCount;
    private Vector3 planCentre;
    private Vector3 planBearing = Vector3.back;
    private float planDistance = 1f;
    private Vector3 openPosition, foldedPosition;
    private Quaternion openRotation = Quaternion.identity, foldedRotation = Quaternion.identity;
    private float planScale = 1f;
    private bool tucked;
    private bool folded;
    private Camera planCamera;
    private float planFov = -1f, planAspect = -1f;

    // The glide to the plan's pose.
    private bool gliding;
    private float glideTime;
    private Vector3 fromPosition;
    private Quaternion fromRotation = Quaternion.identity;
    private float fromScale = 1f;

    private DragKind drag;
    // Canvas centre from the grab point, in the canvas's rotation, in metres at scale 1.
    private Vector3 grabOffset;
    private Vector3 dragPoint;
    private Vector3 dragStartPoint;
    private Vector3 dragStartPosition;
    private Quaternion dragStartRotation;
    private Vector3 dragPlaneNormal;

    /// <summary>
    /// `unit`: metres per canvas unit at scale 1; `openUnits` and `foldedUnits`: the open panel's and the pill's widths
    /// in canvas units.
    /// </summary>
    public CarExplorerPanelPlacement(Transform canvas, float unit, float openUnits, float foldedUnits)
    {
        this.canvas = canvas;
        canvasRect = canvas as RectTransform;
        this.unit = unit;
        openWidth = openUnits * unit;
        foldedWidth = foldedUnits * unit;
    }

    public Mode State => mode;
    /// <summary>True once the panel has been placed since the last Reset (the canvas shows only then).</summary>
    public bool HasPose => hasPose;
    public bool Dragging => drag != DragKind.None;
    /// <summary>
    /// True for 0.25 s after a snap or glide moved the panel more than 2 cm in a frame, or after a drag ended.
    /// </summary>
    public bool MoveGuardActive => clock < guardUntil;
    /// <summary>True while the panel glides to the plan's pose (presses wait).</summary>
    public bool Gliding => gliding;
    /// <summary>
    /// True while the panel is beside the car and the plan has tucked it: the car fills the view, so the HUD folds it
    /// to the pill at the edge of the view.
    /// </summary>
    public bool Tucked => tucked && mode == Mode.Auto;
    /// <summary>Counts the plans (the HUD forgets a tucked panel the visitor opened by hand at the next one).</summary>
    public int PlanCount => planCount;
    /// <summary>The canvas's scale, relative to its unit.</summary>
    public float Scale => scale;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics() => side = 1f;

    /// <summary>What else the viewport rectangle covers besides the panel: the zone under it (bar, hint).</summary>
    public void SetCoverRect(RectTransform below) => coverBelow = below;

    /// <summary>
    /// The car the satellite stands beside: its root (null: no car, the satellite stands beside a point ahead of the
    /// eye) and its rest box. Planned again on the next frame.
    /// </summary>
    public void SetCar(Transform root, Bounds rest)
    {
        carRoot = root;
        hasCar = root != null;
        carCentre = rest.center;
        carHalfX = rest.extents.x;
        carHalfZ = rest.extents.z;
        carRadius = Mathf.Sqrt(carHalfX * carHalfX + carHalfZ * carHalfZ);
        carFloor = rest.min.y;
        replanRequested = true;
    }

    /// <summary>
    /// XR: the canvas hangs under the XR Origin while Placed (rig moves carry it) and in the room under `home` while it
    /// stands beside the car (world pose kept).
    /// </summary>
    public void Anchor(Transform origin, Transform home)
    {
        Transform parent = mode == Mode.Placed && origin != null ? origin : home;
        if (parent != null && canvas.parent != parent) canvas.SetParent(parent, true);
    }

    /// <summary>
    /// Back under the HUD root, inactive (it must not ride along with the rig into a test-drive car).
    /// </summary>
    public void Detach(Transform home)
    {
        if (canvas.parent != home) canvas.SetParent(home, false);
        if (canvas.gameObject.activeSelf) canvas.gameObject.SetActive(false);
        Reset();
    }

    /// <summary>Auto, no pose, no plan, no drag, scale 1; the side is kept for the session.</summary>
    public void Reset()
    {
        mode = Mode.Auto;
        desk = false;
        hasPose = false;
        reaiming = false;
        recallTime = 0f;
        placedReach = 0f;
        guardUntil = -1f;
        drag = DragKind.None;
        hasView = false;
        hasStepEye = false;
        planned = false;
        replanRequested = false;
        snapFrame = -1;
        tucked = false;
        folded = false;
        gliding = false;
        planCamera = null;
        planFov = planAspect = -1f;
        SetScale(1f);
    }

    /// <summary>
    /// XR: places the panel now (the first pose, and whenever it shows again): beside the car, or, Placed, where it is
    /// while the visitor is within reach of it (else it goes back beside the car).
    /// </summary>
    public void Snap(Camera view)
    {
        if (view == null) return;
        desk = false;
        SnapTo(view);
    }

    /// <summary>
    /// Desktop: places the panel now (the first pose, after a mode change, whenever it shows again), as Snap.
    /// </summary>
    public void SnapDesk(Camera view)
    {
        if (view == null) return;
        desk = true;
        SnapTo(view);
    }

    /// <summary>
    /// XR, once per frame (after Snap gave it a pose): beside the car it plans again when needed and glides; Placed it
    /// re-aims and is recalled; a drag moves it. `interacting` (a press, a drag or a poke hover on the panel) holds
    /// it.
    /// </summary>
    public void Tick(Camera view, float deltaTime, bool interacting)
    {
        clock += deltaTime;
        if (view == null || !hasPose) return;
        desk = false;
        Step(view, deltaTime, interacting);
    }

    /// <summary>Desktop, once per frame: as Tick; places the panel first when it has no pose yet.</summary>
    public void TickDesk(Camera view, float deltaTime, bool hold)
    {
        clock += deltaTime;
        if (view == null) return;
        if (!hasPose || !desk)
        {
            SnapDesk(view);
            return;
        }
        Step(view, deltaTime, hold);
    }

    /// <summary>
    /// Shows the pill (true) or the open panel: beside the car the panel glides to the plan's pose for it (at once in
    /// the frame of a snap); Placed it folds where it is.
    /// </summary>
    public void SetFolded(bool value)
    {
        if (folded == value) return;
        folded = value;
        if (mode != Mode.Auto || !planned || !hasPose || drag != DragKind.None) return;
        if (snapFrame == Time.frameCount) PlaceAtPlan();
        else StartGlide();
    }

    /// <summary>Bring panel to me: back beside the car (Auto), planned again and glided to on the next frame.</summary>
    public void BringBack()
    {
        if (drag != DragKind.None) return;
        mode = Mode.Auto;
        recallTime = 0f;
        reaiming = false;
        replanRequested = true;
    }

    /// <summary>True: beside the car (Auto), planned again now. False: Placed where it is.</summary>
    public void SetFollow(bool follow)
    {
        if (follow)
        {
            if (mode != Mode.Auto) BringBack();
            return;
        }
        mode = Mode.Placed;
        gliding = false;
        recallTime = 0f;
        placedReach = hasView ? FlatDistance(canvas.position, lastEye) : 0f;
    }

    /// <summary>
    /// A drag of the panel starts at this world point (a ray's hit on the bar, a poke tip's foot on it, a near grab's
    /// pinch point, or the mouse's hit on the bar). False when another drag runs or the panel has no pose yet.
    /// </summary>
    public bool BeginDrag(Vector3 point, bool poke, bool near)
    {
        if (drag != DragKind.None || !hasPose) return false;
        drag = poke ? DragKind.Poke : near ? DragKind.Near : DragKind.Ray;
        dragStartPosition = canvas.position;
        dragStartRotation = canvas.rotation;
        dragStartPoint = point;
        dragPoint = point;
        dragPlaneNormal = canvas.forward;
        grabOffset = Quaternion.Inverse(canvas.rotation) * (canvas.position - point) / Mathf.Max(1e-4f, scale);
        gliding = false;
        reaiming = false;
        recallTime = 0f;
        return true;
    }

    /// <summary>Stores the drag's current point; Tick moves the panel toward it.</summary>
    public void Drag(Vector3 point)
    {
        if (drag != DragKind.None) dragPoint = point;
    }

    /// <summary>
    /// The drag ends (also when cancelled): the panel is Placed when it moved more than 2 cm, and the side it was left
    /// on becomes the satellite's side; otherwise it glides back to the plan's pose. New presses wait 0.25 s.
    /// </summary>
    public void EndDrag(bool cancelled)
    {
        if (drag == DragKind.None) return;
        drag = DragKind.None;
        guardUntil = clock + GuardSeconds;
        if ((canvas.position - dragStartPosition).sqrMagnitude <= PlacedMove * PlacedMove)
        {
            if (mode == Mode.Auto && planned) StartGlide();
            return;
        }
        mode = Mode.Placed;
        recallTime = 0f;
        placedReach = desk && hasView ? FlatDistance(canvas.position, lastEye) : 0f;
        if (!hasView) return;
        Vector3 toCar = (hasCar ? carCentre : lastEye + lastForward) - lastEye;
        Vector3 toPanel = canvas.position - lastEye;
        toCar.y = 0f;
        toPanel.y = 0f;
        if (toCar.sqrMagnitude > 1e-4f && toPanel.sqrMagnitude > 1e-4f)
            side = SignedAngle(toCar.normalized, toPanel.normalized) >= 0f ? 1f : -1f;
    }

    /// <summary>
    /// The viewport rectangle (origin bottom-left) that the panel and the zone under it cover for this camera where
    /// the panel is now; false when any corner is behind the camera.
    /// </summary>
    public bool TryGetViewportRect(Camera view, out Rect rect)
    {
        rect = default;
        if (view == null || canvasRect == null || !hasPose) return false;
        return Cover(view, canvas.position, canvas.rotation, canvas.lossyScale.x, out rect);
    }

    /// <summary>
    /// Desktop: the same rectangle where the panel stands once a glide ends (the plan's pose beside the car, or the
    /// pose a drag left), so the free view stays put while it glides; false before the first pose or when a corner is
    /// behind the camera.
    /// </summary>
    public bool TryGetDeskViewportRect(Camera view, out Rect rect)
    {
        rect = default;
        if (view == null || canvasRect == null || !hasPose || !desk) return false;
        if (mode == Mode.Auto && planned && drag == DragKind.None)
            return Cover(view, folded ? foldedPosition : openPosition, folded ? foldedRotation : openRotation,
                unit * planScale, out rect);
        return Cover(view, canvas.position, canvas.rotation, canvas.lossyScale.x, out rect);
    }

    // The covered rectangle with the canvas at this pose and world size per canvas unit (the cover rects lie in the
    // canvas plane).
    private bool Cover(Camera view, Vector3 position, Quaternion rotation, float worldUnit, out Rect rect)
    {
        rect = default;
        Rect local = canvasRect.rect;
        float xMin = local.xMin, yMin = local.yMin, xMax = local.xMax, yMax = local.yMax;
        Include(coverBelow, ref xMin, ref yMin, ref xMax, ref yMax);
        corners[0] = position + rotation * new Vector3(xMin * worldUnit, yMin * worldUnit, 0f);
        corners[1] = position + rotation * new Vector3(xMin * worldUnit, yMax * worldUnit, 0f);
        corners[2] = position + rotation * new Vector3(xMax * worldUnit, yMax * worldUnit, 0f);
        corners[3] = position + rotation * new Vector3(xMax * worldUnit, yMin * worldUnit, 0f);
        float left = float.MaxValue, bottom = float.MaxValue, right = float.MinValue, top = float.MinValue;
        for (int i = 0; i < corners.Length; i++)
        {
            Vector3 point = view.WorldToViewportPoint(corners[i]);
            if (point.z <= 0f) return false;
            left = Mathf.Min(left, point.x);
            right = Mathf.Max(right, point.x);
            bottom = Mathf.Min(bottom, point.y);
            top = Mathf.Max(top, point.y);
        }
        rect = Rect.MinMaxRect(left, bottom, right, top);
        return true;
    }

    // ------------------------------------------------------------------ per frame

    private void SnapTo(Camera view)
    {
        Vector3 eye = ReadView(view);
        stepEye = eye;
        hasStepEye = true;
        if (hasPose && mode == Mode.Placed)
        {
            if (FlatDistance(canvas.position, eye) <= RecallReach)
            {
                Show();
                return;
            }
            mode = Mode.Auto;
        }
        Plan(view, true);
        Show();
    }

    private void Step(Camera view, float deltaTime, bool hold)
    {
        Vector3 eye = ReadView(view);
        bool jumped = hasStepEye && (eye - stepEye).sqrMagnitude > Jump * Jump;
        stepEye = eye;
        hasStepEye = true;
        Vector3 before = canvas.position;
        if (drag != DragKind.None)
        {
            if (desk) FollowDeskDrag(eye, deltaTime);
            else FollowDrag(eye, deltaTime);
            return;
        }
        if (mode == Mode.Placed)
        {
            // A jump leaves a desktop panel behind (XR's rig carries a placed one along): back beside the car.
            if (jumped && desk)
            {
                mode = Mode.Auto;
                Plan(view, true);
            }
            else
            {
                StepPlaced(view, eye, deltaTime, hold);
            }
        }
        else if (!planned || jumped || view != planCamera || Mathf.Abs(view.fieldOfView - planFov) > ViewChange ||
                 Mathf.Abs(view.aspect - planAspect) > ViewChange * 0.01f)
        {
            Plan(view, true);
        }
        else if (!hold && !gliding && (replanRequested || NeedsPlan(eye)))
        {
            Plan(view, false);
        }
        if (gliding && !hold) StepGlide(deltaTime);
        if ((canvas.position - before).sqrMagnitude > GuardMove * GuardMove) guardUntil = clock + GuardSeconds;
    }

    // Placed: a panel the visitor stays away from for 2 s goes back beside the car; otherwise its yaw re-aims.
    private void StepPlaced(Camera view, Vector3 eye, float deltaTime, bool hold)
    {
        if (hold)
        {
            recallTime = 0f;
            reaiming = false;
            return;
        }
        recallTime = FlatDistance(canvas.position, eye) > RecallReach ? recallTime + deltaTime : 0f;
        if (recallTime < RecallSeconds)
        {
            Reaim(eye, deltaTime);
            return;
        }
        mode = Mode.Auto;
        recallTime = 0f;
        Plan(view, false);
    }

    private float RecallReach => RecallDistance + placedReach;

    // Planned again once the visitor walked 30 degrees round the car, came 35 % nearer or went 35 % further, or the
    // open panel (beside the car, not tucked) reaches into the car's silhouette from where the visitor now stands.
    private bool NeedsPlan(Vector3 eye)
    {
        Vector3 offset = eye - planCentre;
        offset.y = 0f;
        float distance = offset.magnitude;
        if (distance < 0.05f) return false;
        if (Vector3.Angle(offset, planBearing) > ReplanBearing) return true;
        if (Mathf.Abs(distance - planDistance) > ReplanDistance * planDistance) return true;
        return hasCar && !tucked && CoversCar(eye);
    }

    // True when the panel reaches more than 2 degrees into the car's silhouette as seen from this eye.
    private bool CoversCar(Vector3 eye)
    {
        Vector3 toCar = carCentre - eye;
        toCar.y = 0f;
        float distance = toCar.magnitude;
        Vector3 toPanel = canvas.position - eye;
        toPanel.y = 0f;
        float panelDistance = toPanel.magnitude;
        if (distance < 0.05f || panelDistance < 0.05f) return false;
        Vector3 forward = toCar / distance;
        Silhouette(eye, forward, out float right, out float left);
        float angle = SignedAngle(forward, toPanel / panelDistance);
        float half = HalfAngle(folded ? foldedWidth : openWidth, scale, panelDistance);
        return angle - half < right - CoverTolerance && angle + half > CoverTolerance - left;
    }

    // ------------------------------------------------------------------ the plan

    // The satellite's spot for this eye: the side (kept unless the other has clearly more room in the view or this
    // one is walled off), the distance and scale, whether the car leaves room for the panel in the view (else
    // tucked: nearer, in front of the car, at the view's edge), and the open panel's and the pill's poses. `snap`
    // puts the panel there at once; otherwise it glides.
    private void Plan(Camera view, bool snap)
    {
        Transform head = view.transform;
        Vector3 eye = head.position;
        planCamera = view;
        planFov = view.fieldOfView;
        planAspect = view.aspect;
        replanRequested = false;
        float tanV = Mathf.Tan(Mathf.Clamp(planFov, 10f, 150f) * 0.5f * Mathf.Deg2Rad);
        float halfFov = Mathf.Clamp(Mathf.Atan(tanV * Mathf.Max(0.2f, planAspect)) * Mathf.Rad2Deg, 15f, 80f);
        float perMetre = desk ? DeskWidthShare * 2f * tanV * DeskAspect : XrWidthPerMetre;

        Vector3 centre = hasCar ? carCentre : eye + lastForward * NoCarDistance;
        Vector3 toCar = centre - eye;
        toCar.y = 0f;
        float carDistance = toCar.magnitude;
        Vector3 forward = carDistance > 0.05f ? toCar / carDistance : lastForward;
        carDistance = Mathf.Max(carDistance, 0.05f);
        Silhouette(eye, forward, out float rightHalf, out float leftHalf);
        float distance = Mathf.Clamp(carDistance - RadiusInset * (hasCar ? carRadius : 0f), MinDistance,
            MaxDistance);
        float floor = hasCar ? carFloor : eye.y - 1.7f;
        float height = Mathf.Max(eye.y - DropShare * distance, floor + MinHeight);
        float fitted = ScaleAt(distance, perMetre);
        float half = HalfAngle(openWidth, fitted, distance);

        // The side: the room each leaves in the view, with the head's yaw from the car's centre.
        Vector3 look = head.forward;
        look.y = 0f;
        float lookAngle = look.sqrMagnitude > 1e-4f ? SignedAngle(forward, look.normalized) : 0f;
        float here = side;
        float hereHalf = here > 0f ? rightHalf : leftHalf, thereHalf = here > 0f ? leftHalf : rightHalf;
        float roomHere = halfFov - hereHalf + here * lookAngle;
        float roomThere = halfFov - thereHalf - here * lookAngle;
        bool walledHere = Walled(eye, forward, here * (hereHalf + 2f * half + Gap), distance, half, height);
        if ((walledHere || roomThere > roomHere + SideRoom) &&
            !Walled(eye, forward, -here * (thereHalf + 2f * half + Gap), distance, half, height))
            side = -here;
        float silhouette = side > 0f ? rightHalf : leftHalf;

        // Tucked while the car's middle and the whole panel do not fit in the view's width.
        float need = silhouette + 2f * half + Gap;
        float limit = 2f * (halfFov - ViewMargin);
        tucked = tucked ? need > limit - TuckSpare : need > limit;
        if (tucked)
        {
            float footprint = hasCar ? FootprintDistance(eye) : carDistance;
            distance = Mathf.Clamp(Mathf.Min(distance, footprint * TuckDepthShare), TuckMinDistance, MaxDistance);
            height = Mathf.Max(eye.y - DropShare * distance, floor + MinHeight);
            fitted = ScaleAt(distance, perMetre);
            half = HalfAngle(openWidth, fitted, distance);
        }
        float foldedHalf = HalfAngle(foldedWidth, fitted, distance);
        float openYaw = silhouette + half + Gap;
        float foldedYaw = silhouette + foldedHalf + Gap;
        if (tucked)
        {
            openYaw = Mathf.Min(openYaw, Mathf.Max(0f, halfFov - ViewMargin - half));
            foldedYaw = Mathf.Min(foldedYaw, Mathf.Max(0f, halfFov - ViewMargin - foldedHalf));
        }
        openPosition = Spot(eye, forward, side * openYaw, distance, height, out openRotation);
        foldedPosition = Spot(eye, forward, side * foldedYaw, distance, height, out foldedRotation);
        planScale = fitted;
        planCentre = centre;
        planBearing = -forward;
        planDistance = carDistance;
        planned = true;
        planCount++;
        if (snap || !hasPose) PlaceAtPlan();
        else StartGlide();
    }

    // The canvas at the plan's pose now (a snap).
    private void PlaceAtPlan()
    {
        Vector3 before = canvas.position;
        canvas.SetPositionAndRotation(folded ? foldedPosition : openPosition, folded ? foldedRotation : openRotation);
        SetScale(planScale);
        bool moved = !hasPose || (canvas.position - before).sqrMagnitude > GuardMove * GuardMove;
        hasPose = true;
        gliding = false;
        snapFrame = Time.frameCount;
        if (moved) guardUntil = clock + GuardSeconds;
    }

    private void StartGlide()
    {
        gliding = true;
        glideTime = 0f;
        fromPosition = canvas.position;
        fromRotation = canvas.rotation;
        fromScale = scale;
    }

    // Eased over 0.5 s to the plan's pose for what shows (the pill or the open panel).
    private void StepGlide(float deltaTime)
    {
        glideTime += deltaTime;
        float t = Mathf.Clamp01(glideTime / GlideSeconds);
        float eased = t * t * (3f - 2f * t);
        canvas.SetPositionAndRotation(Vector3.Lerp(fromPosition, folded ? foldedPosition : openPosition, eased),
            Quaternion.Slerp(fromRotation, folded ? foldedRotation : openRotation, eased));
        SetScale(Mathf.Lerp(fromScale, planScale, eased));
        if (t < 1f) return;
        gliding = false;
        guardUntil = clock + GuardSeconds;
    }

    // The angles (degrees, from the line to the car's centre) of the car's footprint on its right and on its left as
    // seen from the eye: its rest box's four corners seen from above.
    private void Silhouette(Vector3 eye, Vector3 forward, out float right, out float left)
    {
        right = left = 0f;
        if (!hasCar) return;
        for (int i = 0; i < 4; i++)
        {
            float x = carCentre.x + ((i & 1) == 0 ? -carHalfX : carHalfX) - eye.x;
            float z = carCentre.z + ((i & 2) == 0 ? -carHalfZ : carHalfZ) - eye.z;
            float angle = Mathf.Atan2(x * forward.z - z * forward.x, x * forward.x + z * forward.z) * Mathf.Rad2Deg;
            right = Mathf.Max(right, angle);
            left = Mathf.Max(left, -angle);
        }
    }

    // The eye's distance to the car's footprint, seen from above.
    private float FootprintDistance(Vector3 eye)
    {
        float dx = Mathf.Max(0f, Mathf.Abs(eye.x - carCentre.x) - carHalfX);
        float dz = Mathf.Max(0f, Mathf.Abs(eye.z - carCentre.z) - carHalfZ);
        return Mathf.Sqrt(dx * dx + dz * dz);
    }

    // True when a static collider (not the car's, not a trigger, not a body) stands between the eye and the panel's
    // outer edge, `edgeYaw` degrees from the line to the car's centre, at the panel's height.
    private bool Walled(Vector3 eye, Vector3 forward, float edgeYaw, float distance, float half, float height)
    {
        Vector3 direction = Quaternion.AngleAxis(edgeYaw, Vector3.up) * forward;
        float reach = distance / Mathf.Max(0.2f, Mathf.Cos(half * Mathf.Deg2Rad));
        Vector3 end = new Vector3(eye.x + direction.x * reach, height, eye.z + direction.z * reach);
        Vector3 ray = end - eye;
        float length = ray.magnitude;
        if (length < 0.05f) return false;
        int mask = Physics.DefaultRaycastLayers & ~(1 << CarExplorerHudStyle.UiLayer);
        int count = Physics.RaycastNonAlloc(eye, ray / length, wallHits, length, mask, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < count; i++)
        {
            Collider hit = wallHits[i].collider;
            if (hit == null || hit is CharacterController) continue;
            if (carRoot != null && hit.transform.IsChildOf(carRoot)) continue;
            Rigidbody body = hit.attachedRigidbody;
            if (body != null && !body.isKinematic) continue;
            return true;
        }
        return false;
    }

    private float ScaleAt(float distance, float perMetre) =>
        Mathf.Clamp(perMetre * distance / Mathf.Max(1e-4f, openWidth), desk ? DeskMinScale : XrMinScale,
            desk ? DeskMaxScale : XrMaxScale);

    private static float HalfAngle(float width, float scale, float distance) =>
        Mathf.Atan(0.5f * width * scale / Mathf.Max(0.05f, distance)) * Mathf.Rad2Deg;

    // The point `distance` from the eye (seen from above), `yaw` degrees right of `forward`, at `height`, and the
    // upright rotation that turns the panel's face to the eye.
    private static Vector3 Spot(Vector3 eye, Vector3 forward, float yaw, float distance, float height,
        out Quaternion rotation)
    {
        Vector3 direction = Quaternion.AngleAxis(yaw, Vector3.up) * forward;
        rotation = Quaternion.LookRotation(direction, Vector3.up);
        return new Vector3(eye.x + direction.x * distance, height, eye.z + direction.z * distance);
    }

    // Degrees from `from` to `to` (both flat and of unit length), right positive.
    private static float SignedAngle(Vector3 from, Vector3 to) =>
        Mathf.Atan2(from.z * to.x - from.x * to.z, from.x * to.x + from.z * to.z) * Mathf.Rad2Deg;

    private static float FlatDistance(Vector3 a, Vector3 b)
    {
        float dx = a.x - b.x, dz = a.z - b.z;
        return Mathf.Sqrt(dx * dx + dz * dz);
    }

    private void SetScale(float value)
    {
        scale = value;
        float size = unit * value;
        var local = new Vector3(size, size, size);
        if (canvas.localScale != local) canvas.localScale = local;
    }

    // ------------------------------------------------------------------ drags

    // The mouse slides the panel in the plane it had when the drag began, within reach of the eye.
    private void FollowDeskDrag(Vector3 eye, float deltaTime)
    {
        Vector3 goal = dragStartPosition + Vector3.ProjectOnPlane(dragPoint - dragStartPoint, dragPlaneNormal);
        Vector3 offset = goal - eye;
        float distance = offset.magnitude;
        if (distance > 1e-4f) goal = eye + offset * (Mathf.Clamp(distance, DeskDragMin, DeskDragMax) / distance);
        float follow = 1f - Mathf.Exp(-NearFollowRate * deltaTime);
        canvas.SetPositionAndRotation(Vector3.Lerp(canvas.position, goal, follow), dragStartRotation);
    }

    private void FollowDrag(Vector3 eye, float deltaTime)
    {
        float rate = drag == DragKind.Ray ? RayFollowRate : NearFollowRate;
        // Picked up, the panel comes to its size in the hand.
        SetScale(Mathf.Lerp(scale, XrMinScale, 1f - Mathf.Exp(-rate * deltaTime)));
        if (drag == DragKind.Poke)
        {
            // A fingertip slides the panel in its own plane; its rotation stays as it was when the drag began.
            Vector3 slide = Vector3.ProjectOnPlane(dragPoint - dragStartPoint, dragPlaneNormal);
            Vector3 goal = ClampReach(dragStartPosition + slide, eye);
            float follow = 1f - Mathf.Exp(-NearFollowRate * deltaTime);
            canvas.SetPositionAndRotation(Vector3.Lerp(canvas.position, goal, follow), dragStartRotation);
            return;
        }
        // A ray or a near grab carries the panel in 3D at the grab point, turned to face the eye, within reach.
        Vector3 offset = grabOffset * scale;
        Quaternion rotation = Facing(dragPoint + canvas.rotation * offset, eye);
        Vector3 target = ClampHeight(ClampReach(ClampHeight(dragPoint + rotation * offset, eye), eye), eye);
        Vector3 position = Vector3.Lerp(canvas.position, target, 1f - Mathf.Exp(-rate * deltaTime));
        Quaternion turned = Quaternion.Slerp(canvas.rotation, rotation, 1f - Mathf.Exp(-TurnFollowRate * deltaTime));
        canvas.SetPositionAndRotation(position, turned);
    }

    private Vector3 ClampReach(Vector3 position, Vector3 eye)
    {
        Vector3 offset = position - eye;
        float distance = offset.magnitude;
        if (distance < 1e-4f) return eye + lastForward * MinReach;
        return eye + offset * (Mathf.Clamp(distance, MinReach, MaxReach) / distance);
    }

    private static Vector3 ClampHeight(Vector3 position, Vector3 eye)
    {
        position.y = Mathf.Clamp(position.y, eye.y - BelowEye, eye.y + AboveEye);
        return position;
    }

    // ------------------------------------------------------------------ maths

    // The eye and the flattened head forward (the last good one while the head looks straight up or down).
    private Vector3 ReadView(Camera view)
    {
        Transform head = view.transform;
        Vector3 forward = head.forward;
        forward.y = 0f;
        if (forward.sqrMagnitude > 1e-4f) lastForward = forward.normalized;
        lastEye = head.position;
        hasView = true;
        return lastEye;
    }

    // The rotation whose forward runs from the eye to the panel: yaw from the flat part (held while the panel is
    // nearly straight above or below the eye), pitch clamped, no roll.
    private Quaternion Facing(Vector3 centre, Vector3 eye)
    {
        Vector3 direction = centre - eye;
        Vector3 flat = direction;
        flat.y = 0f;
        float flatLength = flat.magnitude;
        float yaw = flatLength >= FlatHold ? Mathf.Atan2(flat.x, flat.z) * Mathf.Rad2Deg : canvas.eulerAngles.y;
        float pitch = Mathf.Atan2(-direction.y, Mathf.Max(flatLength, 1e-4f)) * Mathf.Rad2Deg;
        return Quaternion.Euler(Mathf.Clamp(pitch, MinPitch, MaxPitch), yaw, 0f);
    }

    // Placed: once the panel faces more than 25 degrees away from the eye, it turns back toward it (in place).
    private void Reaim(Vector3 eye, float deltaTime)
    {
        Quaternion facing = Facing(canvas.position, eye);
        float error = Quaternion.Angle(canvas.rotation, facing);
        if (!reaiming && error > ReaimError) reaiming = true;
        if (!reaiming) return;
        if (error < ReaimEnd)
        {
            reaiming = false;
            return;
        }
        canvas.rotation = Quaternion.Slerp(canvas.rotation, facing, 1f - Mathf.Exp(-ReaimRate * deltaTime));
    }

    // Grows the canvas-local rectangle by a child rect (both lie in the canvas plane).
    private void Include(RectTransform child, ref float xMin, ref float yMin, ref float xMax, ref float yMax)
    {
        if (child == null || !child.gameObject.activeInHierarchy) return;
        Rect rect = child.rect;
        Vector3 a = canvasRect.InverseTransformPoint(child.TransformPoint(new Vector3(rect.xMin, rect.yMin, 0f)));
        Vector3 b = canvasRect.InverseTransformPoint(child.TransformPoint(new Vector3(rect.xMax, rect.yMax, 0f)));
        xMin = Mathf.Min(xMin, Mathf.Min(a.x, b.x));
        xMax = Mathf.Max(xMax, Mathf.Max(a.x, b.x));
        yMin = Mathf.Min(yMin, Mathf.Min(a.y, b.y));
        yMax = Mathf.Max(yMax, Mathf.Max(a.y, b.y));
    }

    private void Show()
    {
        if (!canvas.gameObject.activeSelf) canvas.gameObject.SetActive(true);
    }
}
