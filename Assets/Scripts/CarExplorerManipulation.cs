using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

// The panel's manipulation: Expand, Rotate, Isolate, Place in front of me, parts left where released.
// Expand and Rotate drive the parts with a direct follow of their planned offsets and turn (the scrub, AnimateScrub)
// instead of a timed move. The scrub reads the same planned functions as the timed moves (GetPlannedOffset,
// GetPlannedYaw), so a command's move takes over from a scrub at any frame, and a scrub from the exploded view's
// staggered move, with no jump. A slider's gesture (BeginAdjust to EndAdjust) keeps IsMoving true and raises no
// Changed for its values. Isolate draws one node's parts alone, where they are. A part the visitor pulls out of its
// place and lets go of away from it stays there (dropped), with a pale ghost in its slot, until the next move brings
// it home. Every one of these states ends exactly: the authored transforms, renderer flags and colliders come back
// (FinishTransition, EndScrub, UpdateGrabReturns, ApplyIsolation(null), SnapToRest).
public sealed partial class CarExplorerController
{
    // The exploded view's amount the car heads for (0 outside the exploded view; 0 inside it only during a gesture),
    // the view an amount of 0 returns to, and the largest stagger delay (found on first use).
    private float explodeTarget;
    private CarExplorerView viewBeforeExplode = CarExplorerView.Normal;
    private float maxExplodeDelay = -1f;
    // The scrub: the nodes follow their planned offsets and turn directly; only this assembly (Rotate) or every node
    // (Expand, null). Its clock fades the residuals a grab or a halted move left.
    private bool scrubbing;
    private Node scrubOnly;
    private float scrubClock;
    // A slider's gesture: its kind, its last call (time and frame), whether it turned the taken-out assembly, and a
    // turn outside a gesture that settles once its scrub ends.
    private bool adjusting;
    private CarExplorerAdjust adjustKind;
    private float adjustTouchTime;
    private int adjustTouchFrame;
    private bool adjustTurned;
    private bool pendingTurnSettle;
    // Rotate: the taken-out assembly that was moved in this placement to have room to turn, whether no such place was
    // found, and whether that move still runs (Rotate stays allowed through it: the turn waits for its end).
    private Node turnRoomNode;
    private bool turnRoomRefused;
    private bool turnRoomMoving;
    // The node drawn alone, or null, and the box that keeps walking bodies out of the car meanwhile (the hidden shell's
    // own colliders are off).
    private Node isolated;
    private GameObject isolationBlocker;
    private BoxCollider isolationBlockerBox;
    // Walking bodies (the visitor's rig, the desktop body, Remy) that stood inside the blocker when it came on: they
    // pass through it until the isolation ends instead of being pushed out at once. The overlap query's buffer: it
    // grows until it holds everything in the box (the car's own part boxes alone, about 1,300 with the inner content,
    // would crowd a body out of a small one).
    private readonly List<CharacterController> blockerIgnored = new List<CharacterController>(4);
    private Collider[] blockerOverlaps = new Collider[256];
    // Parts left where released, their ghosts' material (arrays for one and two submeshes), and whether grabs are being
    // cancelled by a command (and whether a move follows that brings them home).
    private readonly List<Part> droppedParts = new List<Part>();
    private Material slotGhostMaterial;
    private Material[] slotGhostMaterials1;
    private Material[] slotGhostMaterials2;
    private bool cancellingGrabs;
    private bool cancellingForMove;

    // The scrub: an exponential approach (ScrubFollowRate per second) capped at ScrubMaxSpeed and ScrubMaxTurnSpeed;
    // within ScrubTail of its target a node closes in at ScrubTailSpeed, within ScrubSnap (ScrubSnapYaw) it takes it
    // exactly.
    private const float ScrubFollowRate = 12f;
    private const float ScrubMaxSpeed = 4f;
    private const float ScrubMaxTurnSpeed = 270f;
    private const float ScrubSnap = 0.002f;
    private const float ScrubTail = 0.01f;
    private const float ScrubTailSpeed = 0.2f;
    private const float ScrubSnapYaw = 0.05f;
    // A gesture without a call for this long (and this many frames) ends by itself (a lost pointer-up).
    private const float AdjustTimeout = 0.5f;
    private const int AdjustTimeoutFrames = 30;
    // A part let go of within max(DropSnapDistance, DropSnapShare of the hand-to-part distance) and DropSnapAngle of
    // its slot glides home; further away it stays where it was let go of.
    private const float DropSnapDistance = 0.05f;
    private const float DropSnapShare = 0.03f;
    private const float DropSnapAngle = 20f;
    private const string SlotGhostName = "Car Explorer Slot Ghost";
    private const string IsolationBlockerName = "Car Explorer Isolation Blocker";
    private const int IgnoreRaycastLayer = 2;
    // After a move for room to turn, the eye's clearance from the turn circle counts with this slack, so the visitor's
    // small steps and head movements do not ask for another move.
    private const float TurnRoomSlack = 0.15f;
    // The reference's pale-blue slot (#ABC8EA) on the X-ray glass shader, fully glass.
    private static readonly Color SlotGhostTint = new Color(0.671f, 0.784f, 0.918f, 1f);
    private static readonly Color SlotGhostRim = new Color(0.86f, 0.93f, 1f, 1f);
    private const float SlotGhostAlpha = 0.35f;
    private static readonly int GhostAlphaId = Shader.PropertyToID("_GhostAlpha");
    private static readonly int GhostRimColorId = Shader.PropertyToID("_RimColor");

    // ---------------------------------------------------------------- ICarExplorerModel: the panel's manipulation

    public float ExplodeAmount => view == CarExplorerView.Exploded ? explodeTarget : 0f;
    public bool CanExpand => initialized && !(transitionT < 1f && windowedMotion);
    public float TakenOutYaw => takenOut != null && view != CarExplorerView.Exploded ? takenOut.UserYaw : 0f;

    public bool CanRotateTakenOut =>
        initialized && takenOut != null && view != CarExplorerView.Exploded && takenOut.Relocates &&
        !takenOut.TurnBlocked && !takenOut.CarriesForeign && !(turnRoomRefused && turnRoomNode == takenOut) &&
        !(transitionT < 1f && windowedMotion && !turnRoomMoving);

    public bool IsIsolated => isolated != null;
    public CarStructureNode IsolatedNode => isolated != null ? isolated.Info : null;
    public bool CanIsolate => initialized && (isolated != null || IsIsolationSubject(GetIsolationSubject()));

    public bool CanPlaceInFront
    {
        get
        {
            Node assembly = initialized ? GetPlaceSubject() : null;
            return assembly != null && assembly.Relocates && view != CarExplorerView.Exploded &&
                   !(transitionT < 1f && windowedMotion);
        }
    }

    public int DroppedCount => droppedParts.Count;

    public bool CanResetPose =>
        initialized && (view == CarExplorerView.Exploded || isolated != null || droppedParts.Count > 0 || sectionOn ||
                        (takenOut != null && takenOut.UserYaw != 0f));

    public bool CanGoBack =>
        initialized && (sectionOn || isolated != null || droppedParts.Count > 0 || openPath.Count > 0 ||
                        takenOut != null || view != CarExplorerView.Normal);

    public void BeginAdjust(CarExplorerAdjust kind)
    {
        if (!initialized)
            return;
        // A press on a slider is a command: the assembly sequence stops where it is first.
        StopAssemblyForCommand();
        // The heartbeat while the slider is held (the same kind only).
        if (adjusting)
        {
            TouchAdjust(kind);
            return;
        }
        if (!CanAdjust(kind))
            return;
        // No room to turn where it stands: it moves to a place with room and the gesture starts now; its turn waits
        // for the end of that move (SetTakenOutYaw, FinishTransition). Refused (no such place): no gesture.
        if (kind == CarExplorerAdjust.Rotate && !HasTurnRoom())
        {
            MakeTurnRoom();
            if (!CanRotateTakenOut)
                return;
        }
        adjusting = true;
        adjustKind = kind;
        adjustTurned = false;
        TouchAdjust(kind);
        // IsMoving turned true.
        NotifyChanged();
    }

    public void SetExplodeAmount(float amount)
    {
        if (!CanExpand || float.IsNaN(amount))
            return;
        amount = Mathf.Clamp01(amount);
        TouchAdjust(CarExplorerAdjust.Expand);
        bool closed = false;
        if (view != CarExplorerView.Exploded)
        {
            if (amount <= 0f)
                return;
            EnterExplodedForScrub();
        }
        else if (takenOut != null)
        {
            // An assembly taken apart in place closes and joins the layout (as entering the exploded view does).
            takenOut.UserYaw = 0f;
            takenOut = null;
            openPath.Clear();
            SyncOpenPathInfo();
            UpdateDimming();
            closed = true;
            NotifyChanged();
        }
        if (!closed && amount == explodeTarget && (scrubbing || transitionT >= 1f))
            return;
        explodeTarget = amount;
        bool gesture = adjusting && adjustKind == CarExplorerAdjust.Expand;
        // An amount of 0 exists only inside a gesture; a one-shot 0 goes back by the timed collapse.
        if (amount <= 0f && !gesture)
        {
            ChangeView(viewBeforeExplode);
            return;
        }
        StartScrub(null);
        if (!gesture)
            NotifyChanged();
    }

    public void SetTakenOutYaw(float degrees)
    {
        if (!CanRotateTakenOut || float.IsNaN(degrees))
            return;
        TouchAdjust(CarExplorerAdjust.Rotate);
        bool gesture = adjusting && adjustKind == CarExplorerAdjust.Rotate;
        degrees = Mathf.Clamp(degrees, -180f, 180f);
        if (!gesture && !HasTurnRoom())
        {
            // One press (a key): the assembly moves once to a place with room to turn and turns there in the same
            // move (the turn circle does not depend on the turn); refused, it stays as it was.
            float before = takenOut.UserYaw;
            takenOut.UserYaw = degrees;
            MakeTurnRoom();
            if (turnRoomRefused && turnRoomNode == takenOut)
                takenOut.UserYaw = before;
            return;
        }
        if (degrees == takenOut.UserYaw)
            return;
        takenOut.UserYaw = degrees;
        if (gesture)
            adjustTurned = true;
        else
            pendingTurnSettle = true;
        // Still on its way to the place with room to turn: the turn follows once it is there (FinishTransition); a
        // scrub now would halt that move half way.
        if (transitionT < 1f)
        {
            if (!gesture)
                NotifyChanged();
            return;
        }
        StartScrub(takenOut);
        if (!gesture)
            NotifyChanged();
    }

    public void EndAdjust()
    {
        // Every command ends the gesture first, and so stops a playing assembly sequence where it is first.
        StopAssemblyForCommand();
        if (!adjusting)
            return;
        adjusting = false;
        bool turned = adjustTurned;
        adjustTurned = false;
        // A gesture that ends at 0 goes back to the view it came from by the timed collapse.
        if (view == CarExplorerView.Exploded && explodeTarget <= 0f)
            ChangeView(viewBeforeExplode);
        else if (turned)
            SettleTakenOut();
        NotifyChanged();
    }

    public void SetIsolated(bool on)
    {
        if (!initialized)
            return;
        EndAdjust();
        Node next = on ? GetIsolationSubject() : null;
        if (on && !IsIsolationSubject(next))
            return;
        if (next == isolated)
            return;
        ApplyIsolation(next);
        NotifyChanged();
    }

    public void PlaceInFrontOfVisitor()
    {
        // The visitor's own word: the take-out rule's place for their eye, not one by the car (NearCarReach).
        placingInFront = true;
        try
        {
            PlaceInFrontOfVisitorNow();
        }
        finally
        {
            placingInFront = false;
        }
    }

    private void PlaceInFrontOfVisitorNow()
    {
        if (!initialized)
            return;
        EndAdjust();
        if (!CanPlaceInFront)
            return;
        Node assembly = GetPlaceSubject();
        if (isolated != null && !SharesParts(isolated, assembly))
            ApplyIsolation(null);
        turnRoomNode = null;
        turnRoomRefused = false;
        if (takenOut != assembly)
        {
            // Out of the car in one piece; the selection (inside it) stays and is not selected again.
            Node keep = selected != null && selected.Assembly == assembly ? selected : assembly;
            TakeOut(assembly, keep, keep == selected ? selectedPart : null);
            NotifyChanged();
            return;
        }
        // Already out: a new place for the visitor's eye now, by the take-out rule, from where it stands (what
        // OpenTo does only when it is out of view or behind the car). The visitor's turn is kept.
        PreparePlacementView();
        Bounds spread = GetPlannedBounds(takenOut, false);
        Bounds placed = RotateBounds(spread, GetPlannedYaw(takenOut), takenOut.FocusPivot);
        placed.center += takenOut.FocusOffset;
        takenOut.FocusOffset = ComputeFocusOffset(takenOut, spread, placed.center);
        foreach (Node node in openPath)
            ComputePull(node);
        foreach (Node node in openPath)
            KeepSpreadInRoom(node);
        KeepOutOfFootprint();
        StartStateMove(false);
        NotifyChanged();
    }

    public void ReturnDroppedParts()
    {
        if (!initialized)
            return;
        EndAdjust();
        if (droppedParts.Count == 0)
            return;
        // A dropped part held again is let go of first; it glides home from the hand (OnPartReleased).
        CancelGrabs(false, true);
        for (int i = droppedParts.Count - 1; i >= 0; i--)
        {
            Part part = droppedParts[i];
            part.Dropped = false;
            if (part.SlotGhost != null)
                part.SlotGhost.SetActive(false);
            if (part.Target != null)
                StartGlideHome(part, part.Target);
        }
        droppedParts.Clear();
        RefreshDisplaced();
        SetGhostTargets();
        NotifyChanged();
    }

    public bool IsDropped(CarStructureNode info)
    {
        // The tree asks for every row it shows: nothing to walk while nothing is dropped.
        if (droppedParts.Count == 0)
            return false;
        Node node = NodeOf(info);
        if (node == null)
            return false;
        foreach (Part part in droppedParts)
            if (Contains(node, part))
                return true;
        return false;
    }

    public void ResetPose()
    {
        if (!initialized)
            return;
        EndAdjust();
        if (!CanResetPose)
            return;
        EndSection();
        if (isolated != null)
            ApplyIsolation(null);
        // Flags and ghosts only: the move below brings the parts home on their residuals.
        ClearAllDrops();
        if (takenOut != null && takenOut.UserYaw != 0f)
        {
            takenOut.UserYaw = 0f;
            // Turned back, levels opened while it was turned swing with it: the hard rules again (outside the
            // footprint, clear of the eye), as after a turn.
            if (view != CarExplorerView.Exploded)
            {
                foreach (Node node in openPath)
                    KeepSpreadInRoom(node);
                KeepOutOfFootprint();
            }
        }
        if (view == CarExplorerView.Exploded)
            ChangeView(viewBeforeExplode);
        else
            StartStateMove(false);
        NotifyChanged();
    }

    /// <summary>
    /// For tools and checks (desktop has no grabs): what a controller's grab of the part, a move to this pose and a
    /// release there would do. The part glides home when let go of near its slot (or when it may not stay out now),
    /// else it stays there with a ghost in its slot. True when it stays.
    /// </summary>
    public bool DropPartForTools(Transform partTransform, Vector3 worldPosition, Quaternion worldRotation)
    {
        if (!initialized || partTransform == null || !partByTransform.TryGetValue(partTransform, out Part part))
            return false;
        // The grab filter's rule: between moves, scrubs and gestures, and only what can be seen and is not glass.
        if (transitionT < 1f || scrubbing || adjusting || !IsPartVisible(part) || IsGhosted(part))
            return false;
        bool wasReturning = returningParts.Remove(part);
        if (!wasReturning && !part.Dropped)
        {
            part.HomeLocalPosition = partTransform.localPosition;
            part.HomeLocalRotation = partTransform.localRotation;
            part.HomeLocalScale = partTransform.localScale;
        }
        SelectNode(part.Leaf, part);
        if (part.Target != carRoot)
            partTransform.SetPositionAndRotation(worldPosition, worldRotation);
        // The controller holds the part where it is: the plain snap radius.
        if (IsNearSlot(part, partTransform, partTransform.position) || !CanDrop(part))
        {
            if (part.Dropped)
            {
                ClearDrop(part);
                NotifyChanged();
            }
            StartGlideHome(part, partTransform);
            return false;
        }
        MarkDropped(part);
        return true;
    }

    // Whether a gesture of this kind may start now: Expand while no command's move runs, Rotate while the taken-out
    // assembly may turn, the section's plane while the cut is shown.
    private bool CanAdjust(CarExplorerAdjust kind)
    {
        switch (kind)
        {
            case CarExplorerAdjust.Expand: return CanExpand;
            case CarExplorerAdjust.Rotate: return CanRotateTakenOut;
            case CarExplorerAdjust.Section: return CanSection && SectionActive;
            default: return false;
        }
    }

    // ---------------------------------------------------------------- planned turn and explode amount

    // The heading an assembly is heading for: the explorer's turn (the cockpit toward the visitor) plus the visitor's
    // own (Rotate) while it is taken out, wrapped to -180..180; none in the car and in the exploded view.
    private float GetPlannedYaw(Node assembly)
    {
        return view != CarExplorerView.Exploded && assembly == takenOut
            ? Mathf.DeltaAngle(0f, assembly.FocusYaw + assembly.UserYaw) : 0f;
    }

    // Turns go the short way round.
    private static float LerpYaw(float from, float to, float t)
    {
        return from + Mathf.DeltaAngle(from, to) * t;
    }

    // A node's share of its showcase offset at an amount: the timed explode's stagger (ExplodeDelay over the move's
    // span) read at amount x the showcase's explode length (explodeDuration, at least ShowcaseExplodeSeconds), so the
    // roof and the body come off first and each deeper level after the one above it; 1 at an amount of 1.
    private float GetExplodeShare(Node node, float amount)
    {
        if (amount >= 1f)
            return 1f;
        if (amount <= 0f)
            return 0f;
        if (maxExplodeDelay < 0f)
        {
            maxExplodeDelay = 0f;
            foreach (Node other in allNodes)
                if (other.Assembly != null)
                    maxExplodeDelay = Mathf.Max(maxExplodeDelay, other.ExplodeDelay);
        }
        float timeBase = Mathf.Max(explodeDuration, ShowcaseExplodeSeconds);
        float span = Mathf.Max(0.3f, timeBase - maxExplodeDelay);
        return Smooth(Mathf.Clamp01((amount * timeBase - node.ExplodeDelay) / span));
    }

    // An assembly's partial amounts lift first, then move out, so a part stopped half way hangs over the car, not at
    // face height.
    private static Vector3 ShapeExplode(Node node, float share)
    {
        if (share >= 1f) return node.ExplodeOffset;
        if (share <= 0f) return Vector3.zero;
        Vector3 offset = node.ExplodeOffset;
        if (offset.y < 0.3f) return offset * share;
        Vector3 up = new Vector3(0f, offset.y, 0f), across = new Vector3(offset.x, 0f, offset.z);
        return up * Smooth(Mathf.Clamp01(share / 0.6f)) + across * Smooth(Mathf.Clamp01((share - 0.4f) / 0.6f));
    }

    // Where a part's transform will stand, and how it will be turned, when the current move ends: its rest pose moved
    // by its planned offsets and turned with its assembly (only whole assemblies turn, rigidly, about their pivot).
    private Vector3 GetPlannedTrackPosition(MotionTrack track)
    {
        Node assembly = track.Assembly;
        Vector3 world = GetPlannedWorld(track.Owner);
        float yaw = assembly != null ? GetPlannedYaw(assembly) : 0f;
        if (yaw == 0f)
            return track.RestWorldPosition + world;
        Vector3 move = GetPlannedOffset(assembly);
        return assembly.FocusPivot + move +
               Quaternion.AngleAxis(yaw, Vector3.up) * (track.RestWorldPosition + world - move - assembly.FocusPivot);
    }

    private Quaternion GetPlannedTrackRotation(MotionTrack track)
    {
        Quaternion rest = track.ParentRestRotation * track.RestLocalRotation;
        float yaw = track.Assembly != null ? GetPlannedYaw(track.Assembly) : 0f;
        return yaw != 0f ? Quaternion.AngleAxis(yaw, Vector3.up) * rest : rest;
    }

    // World bounds of the node's parts in the planned state, relative to its assembly's own move (as if the assembly
    // stood in the car, unturned), or including it (turned with the taken-out assembly). drawnOnly leaves out the
    // parts the isolation or the section hides; forFraming counts a part left where it was released (or hung under
    // one) where it floats, for TryGetNodeBounds only: planning always uses the slots, since every move brings dropped
    // parts home.
    // False when no part counted (the bounds are then the node's rest bounds).
    private bool TryGetPlannedBounds(Node node, bool includeAssemblyMove, bool drawnOnly, bool forFraming,
        out Bounds bounds)
    {
        Node assembly = node.Assembly;
        Vector3 assemblyMove = assembly != null && !includeAssemblyMove ? GetPlannedOffset(assembly) : Vector3.zero;
        bool found = false;
        bounds = node.RestBounds;
        // The vehicle and the systems hold parts of several assemblies: each part turns with its own.
        Node turnOwner = null;
        float yaw = 0f;
        Vector3 pivot = Vector3.zero;
        foreach (Part part in node.AllParts)
        {
            if (drawnOnly && (part.IsolationHidden || part.Section == SectionCut.Hidden))
                continue;
            if (includeAssemblyMove && part.Assembly != turnOwner)
            {
                turnOwner = part.Assembly;
                yaw = turnOwner != null ? GetPlannedYaw(turnOwner) : 0f;
                pivot = yaw != 0f ? turnOwner.FocusPivot + GetPlannedOffset(turnOwner) : Vector3.zero;
            }
            Vector3 move = GetPlannedWorld(part.Leaf) - assemblyMove;
            foreach (Renderer renderer in part.Renderers)
            {
                if (renderer == null) continue;
                Bounds box;
                if (forFraming && part.DisplacedByDrop)
                    box = renderer.bounds;
                else
                {
                    box = GetRestRendererBounds(part, renderer);
                    box.center += move;
                    if (yaw != 0f)
                        box = RotateBounds(box, yaw, pivot);
                }
                if (!found) { bounds = box; found = true; }
                else bounds.Encapsulate(box);
            }
        }
        return found;
    }

    // ---------------------------------------------------------------- the scrub (Expand, Rotate)

    // Starts (or widens) a scrub. A staggered move (the exploded view coming or going) stops where it is and the scrub
    // goes on from there; other moves never reach here (CanExpand and CanRotateTakenOut are false during them). Held
    // parts are let go of and dropped parts come home on their residuals, as at the start of every move.
    private void StartScrub(Node only)
    {
        // The scrub follows the slider's state: the assembly sequence no longer holds the car.
        ReleaseAssembly(false);
        // Already following with the same or a wider scope: the new targets are read every frame.
        if (scrubbing && (scrubOnly == null || scrubOnly == only))
            return;
        if (transitionT < 1f)
            HaltMotion();
        ReleaseGrabbedParts();
        ClearAllDrops();
        CaptureResiduals(only);
        scrubOnly = only;
        scrubbing = true;
        scrubClock = 0f;
    }

    // The running move stops where it is (no FinishTransition: nothing snaps); its residuals are measured again.
    private void HaltMotion()
    {
        turnRoomMoving = false;
        foreach (Node node in movingNodes)
        {
            node.Moving = false;
            node.PathCount = 0;
        }
        movingNodes.Clear();
        foreach (MotionTrack track in movingTracks)
            track.Moving = false;
        movingTracks.Clear();
        transitionT = 1f;
    }

    // What a grab, an interrupted glide or a halted move left on top of each track's computed pose: faded out by the
    // scrub over GrabReturnDuration. In scope (Moving): every track for Expand (levels of an assembly apart in place
    // close too), the assembly's own for Rotate, and any track with a residual.
    private void CaptureResiduals(Node only)
    {
        UpdateWorldOffsets();
        foreach (MotionTrack track in motionTracks)
        {
            if (track.Node == null)
            {
                track.Moving = false;
                continue;
            }
            track.FromResidual = track.Node.localPosition - GetTrackLocalPosition(track);
            track.FromRotationResidual = Quaternion.Inverse(GetTrackLocalRotation(track)) * track.Node.localRotation;
            track.FromScale = track.Node.localScale;
            track.ScrubResidual = track.FromResidual.sqrMagnitude > 1e-10f ||
                                  track.FromRotationResidual != Quaternion.identity ||
                                  track.FromScale != track.RestLocalScale;
            track.Moving = only == null || track.Assembly == only || track.ScrubResidual;
        }
    }

    // Every frame after AnimateParts. Each node in scope follows its planned offset (and an assembly its planned turn);
    // only tracks whose owner chain or parent track changed this frame, or whose residual still fades, are written.
    // With the finger still and every node on its target nothing is written. No allocation.
    private void AnimateScrub()
    {
        if (!scrubbing || transitionT < 1f)
            return;
        float dt = Time.deltaTime;
        scrubClock += dt;
        float follow = 1f - Mathf.Exp(-ScrubFollowRate * dt);
        float maxStep = ScrubMaxSpeed * dt, maxTurn = ScrubMaxTurnSpeed * dt, tailStep = ScrubTailSpeed * dt;
        bool changed = false, settled = true;
        // allNodes lists parents first, so a node's flag also says whether anything above it changed.
        foreach (Node node in allNodes)
        {
            node.ScrubChanged = node.Parent != null && node.Parent.ScrubChanged;
            if (node.Assembly == null || (scrubOnly != null && node != scrubOnly))
                continue;
            Vector3 target = GetPlannedOffset(node);
            Vector3 delta = target - node.Offset;
            float distance = delta.magnitude;
            if (distance > 0f)
            {
                node.ScrubChanged = true;
                changed = true;
                if (distance <= ScrubSnap)
                    node.Offset = target;
                else
                {
                    node.Offset = distance <= ScrubTail ? Vector3.MoveTowards(node.Offset, target, tailStep)
                        : node.Offset + Vector3.ClampMagnitude(delta * follow, maxStep);
                    settled = false;
                }
            }
            if (node == node.Assembly)
            {
                float yaw = GetPlannedYaw(node);
                if (node.Yaw != yaw)
                {
                    node.ScrubChanged = true;
                    changed = true;
                    float turn = Mathf.DeltaAngle(node.Yaw, yaw);
                    if (Mathf.Abs(turn) <= ScrubSnapYaw)
                        node.Yaw = yaw;
                    else
                    {
                        node.Yaw += Mathf.Clamp(turn * follow, -maxTurn, maxTurn);
                        settled = false;
                    }
                    if (node.Yaw != 0f)
                        node.YawPivot = node.FocusPivot;
                }
            }
        }
        // The residuals fade in GrabReturnDuration; the frame that reaches the end writes them once more, exactly.
        float settle = Smooth(Mathf.Clamp01(scrubClock / GrabReturnDuration));
        bool fading = scrubClock - dt < GrabReturnDuration;
        if (changed || fading)
        {
            UpdateWorldOffsets();
            foreach (MotionTrack track in motionTracks)
            {
                if (!track.Moving || track.Node == null)
                    continue;
                bool residual = fading && track.ScrubResidual;
                if (!residual && !track.Owner.ScrubChanged &&
                    (track.ParentTrack == null || !track.ParentTrack.Owner.ScrubChanged))
                    continue;
                if (residual && settle < 1f)
                {
                    track.Node.localPosition = GetTrackLocalPosition(track) + track.FromResidual * (1f - settle);
                    track.Node.localRotation = GetTrackLocalRotation(track) *
                        Quaternion.SlerpUnclamped(track.FromRotationResidual, Quaternion.identity, settle);
                    track.Node.localScale = Vector3.LerpUnclamped(track.FromScale, track.RestLocalScale, settle);
                }
                else
                {
                    track.Node.localPosition = GetTrackLocalPosition(track);
                    track.Node.localRotation = GetTrackLocalRotation(track);
                    track.Node.localScale = track.RestLocalScale;
                }
            }
        }
        // A gesture keeps the scrub (and IsMoving) alive while the finger rests.
        if (settled && settle >= 1f && !adjusting)
            EndScrub();
    }

    // Every track in scope gets its pose exactly as FinishTransition writes it (the authored pose where it is at rest).
    private void EndScrub()
    {
        scrubbing = false;
        scrubOnly = null;
        UpdateWorldOffsets();
        foreach (MotionTrack track in motionTracks)
        {
            if (track.Moving && track.Node != null)
            {
                bool atRest = track.Owner.World == Vector3.zero && (track.Assembly == null || track.Assembly.Yaw == 0f);
                track.Node.localPosition = atRest ? track.RestLocalPosition : GetTrackLocalPosition(track);
                track.Node.localRotation = atRest ? track.RestLocalRotation : GetTrackLocalRotation(track);
                track.Node.localScale = track.RestLocalScale;
            }
            track.FromResidual = Vector3.zero;
            track.FromRotationResidual = Quaternion.identity;
            track.ScrubResidual = false;
            track.Moving = false;
        }
        foreach (Node node in allNodes)
            node.ScrubChanged = false;
        if (takenOut == null && view != CarExplorerView.Exploded)
            RestoreExactTransforms();
        if (pendingTurnSettle)
        {
            pendingTurnSettle = false;
            SettleTakenOut();
        }
        NotifyChanged();
    }

    private void TouchAdjust(CarExplorerAdjust kind)
    {
        if (!adjusting || kind != adjustKind)
            return;
        adjustTouchTime = Time.unscaledTime;
        adjustTouchFrame = Time.frameCount;
    }

    // Into the exploded view at an amount above 0 without the timed move (the scrub follows): what ChangeView does on
    // entering it, apart from the move. Its layout is fitted once per entry, for the visitor as they stand now.
    private void EnterExplodedForScrub()
    {
        // The exploded view draws no cut (CanSection).
        EndSection();
        viewBeforeExplode = view;
        if (takenOut != null)
            takenOut.UserYaw = 0f;
        turnRoomNode = null;
        turnRoomRefused = false;
        takenOut = null;
        openPath.Clear();
        SyncOpenPathInfo();
        view = CarExplorerView.Exploded;
        currentLevel = (int)view;
        explodeTarget = 0f;
        FitExplodeLayout();
        UpdateDimming();
        // The shell turns solid and the inner content is drawn, as in the exploded view.
        SetGhostTargets();
        UpdateInnerRendering();
        NotifyChanged();
    }

    // ---------------------------------------------------------------- Rotate: room to turn

    // After a turn: the hard rules again (outside the footprint, clear of the eye), as a normal move when it moves; a
    // turn the scrub has not finished runs on as that move.
    private void SettleTakenOut()
    {
        if (takenOut == null || view == CarExplorerView.Exploded)
            return;
        Vector3 before = takenOut.FocusOffset;
        foreach (Node node in openPath)
            KeepSpreadInRoom(node);
        KeepOutOfFootprint();
        if (takenOut.FocusOffset != before || takenOut.Yaw != GetPlannedYaw(takenOut) || scrubbing)
            StartStateMove(false);
        NotifyChanged();
    }

    // The cylinder (as a box) the assembly with its open levels sweeps as it turns about its pivot's vertical: in the
    // rest frame (as if it stood in the car), or where it is planned to stand (world).
    private Bounds GetTurnCircle(Node assembly, bool world)
    {
        Bounds spread = GetPlannedBounds(assembly, false);
        Vector3 pivot = assembly.FocusPivot;
        float radius = 0f;
        for (int i = 0; i < 4; i++)
        {
            Vector3 corner = new Vector3((i & 1) == 0 ? spread.min.x : spread.max.x, pivot.y,
                (i & 2) == 0 ? spread.min.z : spread.max.z);
            radius = Mathf.Max(radius, HorizontalDistance(corner, pivot));
        }
        Bounds circle = new Bounds(new Vector3(pivot.x, spread.center.y, pivot.z),
            new Vector3(2f * radius, spread.size.y, 2f * radius));
        if (world)
            circle.center += GetPlannedOffset(assembly);
        return circle;
    }

    // Whatever the turn, the taken-out assembly stays outside the car's grown footprint, clear of the eye (its turn
    // circle itself, not the circle's box) and off the floor. Once it moved for room in this placement, the eye's
    // clearance counts with TurnRoomSlack: the visitor's small steps and head movements (and the open levels settling
    // with that move) do not ask for another one.
    private bool HasTurnRoom()
    {
        if (takenOut == null)
            return false;
        PreparePlacementView();
        Bounds circle = GetTurnCircle(takenOut, true);
        float clearance = (IsXrView() ? FocusNearClearanceXr : FocusNearClearance) -
                          (turnRoomNode == takenOut ? TurnRoomSlack : 0f);
        return IsOutsideFootprint(circle) && GetTurnClearance(circle, placementEye) >= clearance &&
               circle.min.y >= GetFloorTop() + FloorClearance - 0.01f;
    }

    // Horizontal distance from the eye to the turn circle (the box GetTurnCircle gives: its centre on the pivot's
    // vertical, its half width the radius), or more when it floats over the head, as GetViewerClearance counts it.
    private static float GetTurnClearance(Bounds circle, Vector3 eye)
    {
        if (circle.min.y > eye.y + 0.25f)
            return 10f;
        return Mathf.Max(0f, HorizontalDistance(eye, circle.center) - circle.extents.x);
    }

    // The assembly moves to a place where its whole turn circle keeps the rules (FindVisitorPlace with the circle as
    // its box). The rules a turn needs are the hard ones: outside the footprint, clear of the eye, off the floor
    // (HasTurnRoom); a place partly out of the free view (tier 2) still has that room, since the circle is wider than
    // the assembly and the visitor is turning it on purpose. Where no such place is found (in a keep-out, too near the
    // eye), Rotate is refused until the assembly is placed again or its open levels change; a later press with no room
    // (the visitor walked up to it) looks again.
    private void MakeTurnRoom()
    {
        if (takenOut == null)
            return;
        PreparePlacementView();
        EnsureBodyHeights();
        GatherFocusKeepOuts();
        Bounds circle = GetTurnCircle(takenOut, false);
        Vector3 place = FindVisitorPlace(circle, circle.center + takenOut.FocusOffset, float.PositiveInfinity,
            out int tier);
        if (tier > 2)
        {
            turnRoomNode = takenOut;
            turnRoomRefused = true;
            NotifyChanged();
            return;
        }
        takenOut.FocusOffset = place - circle.center;
        foreach (Node node in openPath)
            ComputePull(node);
        foreach (Node node in openPath)
            KeepSpreadInRoom(node);
        KeepOutOfFootprint();
        // Set after KeepOutOfFootprint, which forgets the room when it has to take a whole new place.
        turnRoomNode = takenOut;
        turnRoomRefused = false;
        StartStateMove(false);
        turnRoomMoving = transitionT < 1f;
        NotifyChanged();
    }

    // A new place for the taken-out assembly (not one made for room to turn) or a change of its open levels: the
    // room to turn is looked for again, and a refusal no longer holds.
    private void ForgetTurnRoom()
    {
        turnRoomNode = null;
        turnRoomRefused = false;
    }

    // ---------------------------------------------------------------- Isolate

    // The selection, else the deepest open level, else the taken-out assembly.
    private Node GetIsolationSubject()
    {
        if (selected != null)
            return selected;
        return openPath.Count > 0 ? openPath[openPath.Count - 1] : takenOut;
    }

    private bool IsIsolationSubject(Node node)
    {
        return node != null && node != root && node.AllParts.Count > 0;
    }

    // Only `next`'s parts are drawn, where they are (null: the whole car). Hidden parts: renderers off and their own
    // selection colliders off, so rays and XR casts pass them; the inner content of every assembly that holds the
    // isolated node or lies in it is drawn even in the normal view; a shown shell part is solid in X-ray. Instant.
    private void ApplyIsolation(Node next)
    {
        // A held part may be about to vanish; nothing moves after this, so a cancelled part glides home.
        if (next != null)
            ReleaseGrabbedParts(false);
        isolated = next;
        foreach (Node assembly in assemblies)
            assembly.IsolationShows = next != null &&
                                      (IsSelfOrAncestor(assembly, next) || IsSelfOrAncestor(next, assembly));
        foreach (Part part in parts)
        {
            bool hidden = next != null && !Contains(next, part);
            if (hidden == part.IsolationHidden)
                continue;
            part.IsolationHidden = hidden;
            // Inner content follows its own drawn rule and the isolation in UpdateInnerRendering.
            if (!(part.IsInner && part.Assembly != null && part.Assembly.Inner))
                SetCarPartDrawn(part, !hidden);
        }
        UpdateInnerRendering(true);
        // Ending it can send inner content back under the body (the V6 in the normal view): a part held there is let
        // go of, and a selection there is no longer explained (as after a move, FinishTransition).
        if (next == null)
        {
            CancelGrabs(false, false, true);
            if (selected != null && !IsNodeVisible(selected))
                SelectNode(null, null);
        }
        SetGhostTargets();
        UpdateSlotGhosts();
        if (next != null)
            EnsureIsolationBlocker();
        // The section's cut keeps the box while it is on (its hidden parts' boxes are off too).
        bool block = next != null || sectionOn;
        if (isolationBlocker != null && isolationBlocker.activeSelf != block)
        {
            if (!block)
                RestoreBlockerCollisions();
            isolationBlocker.SetActive(block);
            if (block)
                IgnoreBodiesInBlocker();
        }
    }

    // A walking body already inside the box when it comes on would be pushed out of it at once by the physics (a jump
    // of the whole XR rig): its collisions with the box stay off until the isolation ends, so it walks out by itself.
    // The box is the car's rest bounds, which reach past the side panels (mirrors, wheel arches). No allocation once
    // the buffer has grown to the box's colliders.
    private void IgnoreBodiesInBlocker()
    {
        BoxCollider box = isolationBlockerBox;
        if (box == null)
            return;
        Transform frame = box.transform;
        Vector3 half = Vector3.Scale(box.size, frame.lossyScale) * 0.5f;
        half = new Vector3(Mathf.Abs(half.x), Mathf.Abs(half.y), Mathf.Abs(half.z));
        Vector3 center = frame.TransformPoint(box.center);
        int count;
        // A full buffer may have left a body out: queried again with room for more.
        while ((count = Physics.OverlapBoxNonAlloc(center, half, blockerOverlaps, frame.rotation, Physics.AllLayers,
                   QueryTriggerInteraction.Ignore)) >= blockerOverlaps.Length)
            blockerOverlaps = new Collider[blockerOverlaps.Length * 2];
        for (int i = 0; i < count; i++)
        {
            if (blockerOverlaps[i] is CharacterController body && !blockerIgnored.Contains(body))
            {
                Physics.IgnoreCollision(box, body, true);
                blockerIgnored.Add(body);
            }
            blockerOverlaps[i] = null;
        }
    }

    // The isolation ends: the bodies let through collide with the box again (before it goes inactive).
    private void RestoreBlockerCollisions()
    {
        BoxCollider box = isolationBlockerBox;
        foreach (CharacterController body in blockerIgnored)
            if (box != null && body != null)
                Physics.IgnoreCollision(box, body, false);
        blockerIgnored.Clear();
    }

    // The registry takes only enabled renderers and the explorer's box colliders start enabled, so drawn = true puts
    // back exactly what was there.
    private static void SetCarPartDrawn(Part part, bool drawn)
    {
        foreach (Renderer renderer in part.Renderers)
            if (renderer != null) renderer.enabled = drawn;
        if (part.OwnsCollider && part.SelectionCollider != null)
            part.SelectionCollider.enabled = drawn;
    }

    // Two nodes of the tree share parts when one lies in the other.
    private static bool SharesParts(Node a, Node b)
    {
        return a != null && b != null && (IsSelfOrAncestor(a, b) || IsSelfOrAncestor(b, a));
    }

    private static bool IsSelfOrAncestor(Node ancestor, Node node)
    {
        for (Node at = node; at != null; at = at.Parent)
            if (at == ancestor)
                return true;
        return false;
    }

    // One box over the car's rest footprint, from the floor to its top, on Ignore Raycast (layer 2): it never takes a
    // pick (not in the default raycast layers nor in the XR casts' masks) and, under the car's root, never counts as a
    // keep-out; walking bodies collide with it.
    private void EnsureIsolationBlocker()
    {
        if (isolationBlocker != null || carRoot == null)
            return;
        isolationBlocker = new GameObject(IsolationBlockerName);
        isolationBlocker.SetActive(false);
        isolationBlocker.layer = IgnoreRaycastLayer;
        Transform blocker = isolationBlocker.transform;
        blocker.SetParent(carRoot, false);
        float bottom = GetFloorTop();
        float top = Mathf.Max(bottom + 0.1f, carRestBounds.max.y);
        blocker.SetPositionAndRotation(
            new Vector3(carRestBounds.center.x, 0.5f * (bottom + top), carRestBounds.center.z), Quaternion.identity);
        Vector3 scale = blocker.lossyScale;
        BoxCollider box = isolationBlocker.AddComponent<BoxCollider>();
        isolationBlockerBox = box;
        box.center = Vector3.zero;
        box.size = new Vector3(carRestBounds.size.x / Mathf.Max(1e-4f, Mathf.Abs(scale.x)),
            (top - bottom) / Mathf.Max(1e-4f, Mathf.Abs(scale.y)),
            carRestBounds.size.z / Mathf.Max(1e-4f, Mathf.Abs(scale.z)));
    }

    // ---------------------------------------------------------------- Place in front of me

    // The selection's assembly, else the taken-out one.
    private Node GetPlaceSubject()
    {
        return selected != null && selected.Assembly != null ? selected.Assembly : takenOut;
    }

    // An assembly comes out of the car in one piece (another one that was out goes back on the same move), and the
    // node to select is selected (once: a node already selected plays no cue again).
    private void TakeOut(Node assembly, Node select, Part clicked)
    {
        PrepareTakeOut(assembly);
        SyncOpenPathInfo();
        StartStateMove(false);
        SelectNode(select, clicked);
    }

    // The assembly becomes the taken-out one, in one piece, with no turn of the visitor's; outside the exploded view it
    // gets its place for the visitor (an enclosed one turns the normal view to X-ray). No move yet.
    private void PrepareTakeOut(Node assembly)
    {
        takenOut = assembly;
        openPath.Clear();
        assembly.UserYaw = 0f;
        turnRoomNode = null;
        turnRoomRefused = false;
        if (view == CarExplorerView.Exploded)
            return;
        if (assembly.Enclosed && view == CarExplorerView.Normal)
        {
            view = CarExplorerView.XRay;
            currentLevel = (int)view;
        }
        assembly.FocusOffset = ComputeFocusOffset(assembly, assembly.RestBounds);
    }

    // ---------------------------------------------------------------- parts left where released, the slot ghost

    // A grab ended: how the part gets home, or whether it stays. Called by OnPartReleased.
    private void ResolveRelease(Part part, Transform released, SelectExitEventArgs args, HandRelease kind)
    {
        // A command took it from the hand: its move brings it home on the residual; with no move (the isolation) it
        // glides.
        if (cancellingGrabs)
        {
            if (!cancellingForMove)
            {
                if (part.Dropped)
                {
                    ClearDrop(part);
                    NotifyChanged();
                }
                StartGlideHome(part, released);
            }
            return;
        }
        // A hand's tap held the part still: it never moved; only a glide the grab interrupted is finished. The tap
        // itself runs in UpdateXrPicks.
        if (kind == HandRelease.Tap)
        {
            if (!part.Dropped)
                StartGlideHome(part, released);
            return;
        }
        // Let go of by the visitor (the pinch or grip really opened), not cut by tracking loss or the select filter.
        IXRSelectInteractor holder = args.interactorObject;
        bool alive = holder != null && (!(holder is Object unityHolder) || unityHolder != null);
        bool user = !args.isCanceled && !(alive && holder.isSelectActive);
        Vector3 hand = alive ? holder.transform.position : released.position;
        if (!user || kind == HandRelease.StillHold || IsNearSlot(part, released, hand) || !CanDrop(part))
        {
            if (part.Dropped)
            {
                ClearDrop(part);
                NotifyChanged();
            }
            StartGlideHome(part, released);
            return;
        }
        MarkDropped(part);
    }

    // Within the snap radius (it grows with the hand's distance from the part, for far grabs) and angle of its slot.
    private bool IsNearSlot(Part part, Transform released, Vector3 hand)
    {
        Transform parent = released.parent;
        Vector3 slot = parent != null ? parent.TransformPoint(part.HomeLocalPosition) : part.HomeLocalPosition;
        Quaternion slotRotation = parent != null ? parent.rotation * part.HomeLocalRotation : part.HomeLocalRotation;
        float radius = Mathf.Max(DropSnapDistance, DropSnapShare * Vector3.Distance(hand, released.position));
        return (released.position - slot).sqrMagnitude <= radius * radius &&
               Quaternion.Angle(released.rotation, slotRotation) <= DropSnapAngle;
    }

    // A part may stay where it was let go of only between moves, scrubs and gestures, and only a part that moves with
    // the explorer (a track; the car's root never moves).
    private bool CanDrop(Part part)
    {
        return isActiveAndEnabled && part.Target != carRoot && trackByTransform.ContainsKey(part.Target) &&
               transitionT >= 1f && !scrubbing && !adjusting;
    }

    // Glides back to its slot in GrabReturnDuration (UpdateGrabReturns ends on the slot exactly); nothing to do when it
    // is exactly there.
    private void StartGlideHome(Part part, Transform target)
    {
        if (target == null)
            return;
        if (target.localPosition.Equals(part.HomeLocalPosition) &&
            target.localRotation.Equals(part.HomeLocalRotation) && target.localScale.Equals(part.HomeLocalScale))
            return;
        part.ReturnFromPosition = target.localPosition;
        part.ReturnFromRotation = target.localRotation;
        part.ReturnFromScale = target.localScale;
        part.ReturnT = 0f;
        if (!returningParts.Contains(part))
            returningParts.Add(part);
    }

    private void MarkDropped(Part part)
    {
        if (!part.Dropped)
        {
            part.Dropped = true;
            droppedParts.Add(part);
        }
        RefreshDisplaced();
        ShowSlotGhost(part);
        // A dropped shell part (and one hung under it) is solid, not glass.
        SetGhostTargets();
        NotifyChanged();
    }

    // Flag and ghost only; the caller decides how the part gets home and raises Changed.
    private void ClearDrop(Part part)
    {
        if (!part.Dropped)
            return;
        part.Dropped = false;
        droppedParts.Remove(part);
        if (part.SlotGhost != null)
            part.SlotGhost.SetActive(false);
        RefreshDisplaced();
        SetGhostTargets();
    }

    // Every drop ends (flags and ghosts); the caller's move brings the parts home on their residuals.
    private void ClearAllDrops(bool notify = true)
    {
        if (droppedParts.Count == 0)
            return;
        foreach (Part part in droppedParts)
        {
            part.Dropped = false;
            if (part.SlotGhost != null)
                part.SlotGhost.SetActive(false);
        }
        droppedParts.Clear();
        RefreshDisplaced();
        SetGhostTargets();
        if (notify)
            NotifyChanged();
    }

    // DisplacedByDrop: the part is dropped, or hangs under a dropped part's transform (it floats with it). Only on
    // drop changes.
    private void RefreshDisplaced()
    {
        foreach (Part part in parts)
        {
            bool displaced = false;
            if (droppedParts.Count > 0 && part.Target != null)
                foreach (Part dropped in droppedParts)
                {
                    if (dropped.Target == null ||
                        (part.Target != dropped.Target && !part.Target.IsChildOf(dropped.Target)))
                        continue;
                    displaced = true;
                    break;
                }
            part.DisplacedByDrop = displaced;
        }
    }

    // Shown while its part is dropped and drawn, and the section's cut does not remove its slot.
    private void UpdateSlotGhosts()
    {
        foreach (Part part in droppedParts)
        {
            if (part.SlotGhost == null)
                continue;
            bool shown = IsSlotGhostShown(part);
            if (part.SlotGhost.activeSelf != shown)
                part.SlotGhost.SetActive(shown);
        }
    }

    private bool IsSlotGhostShown(Part part)
    {
        return part.Dropped && !part.IsolationHidden && !IsSlotGhostCut(part);
    }

    // One ghost per part, made on its first drop and reused: a copy of the part's own mesh in its slot (a child of the
    // part's parent at the slot's local pose) with the one shared ghost material, no shadows, no motion vectors, on
    // the part's layer. The part's renderers are never touched. A skinned part gets no ghost.
    private void ShowSlotGhost(Part part)
    {
        if (part.SlotGhost == null)
        {
            MeshRenderer source = part.Renderers.Length > 0 ? part.Renderers[0] as MeshRenderer : null;
            MeshFilter filter = source != null ? source.GetComponent<MeshFilter>() : null;
            Transform parent = part.Target != null ? part.Target.parent : null;
            if (filter == null || filter.sharedMesh == null || parent == null || !EnsureSlotGhostMaterial())
                return;
            GameObject ghost = new GameObject(SlotGhostName);
            ghost.SetActive(false);
            ghost.layer = source.gameObject.layer;
            ghost.transform.SetParent(parent, false);
            ghost.AddComponent<MeshFilter>().sharedMesh = filter.sharedMesh;
            MeshRenderer renderer = ghost.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = GetSlotGhostMaterials(filter.sharedMesh.subMeshCount);
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
            part.SlotGhost = ghost;
        }
        Transform slot = part.SlotGhost.transform;
        slot.localPosition = part.HomeLocalPosition;
        slot.localRotation = part.HomeLocalRotation;
        slot.localScale = part.HomeLocalScale;
        bool shown = IsSlotGhostShown(part);
        if (part.SlotGhost.activeSelf != shown)
            part.SlotGhost.SetActive(shown);
    }

    private Material[] GetSlotGhostMaterials(int count)
    {
        if (count <= 1)
            return slotGhostMaterials1 ??= new[] { slotGhostMaterial };
        if (count == 2)
            return slotGhostMaterials2 ??= new[] { slotGhostMaterial, slotGhostMaterial };
        Material[] materials = new Material[count];
        for (int i = 0; i < count; i++)
            materials[i] = slotGhostMaterial;
        return materials;
    }

    // The X-ray glass shader (Aurelle/X-Ray Ghost) as full glass in the slot's tint: one shared material, every value
    // on the material (no property blocks), so it stays SRP Batcher compatible. Without the shader there is no ghost.
    private bool EnsureSlotGhostMaterial()
    {
        if (slotGhostMaterial != null)
            return true;
        if (!EnsureGhostMaterials())
            return false;
        slotGhostMaterial = new Material(ghostShader) { name = SlotGhostName };
        slotGhostMaterial.SetColor(BaseColorId, SlotGhostTint);
        slotGhostMaterial.SetFloat(GhostAlphaId, SlotGhostAlpha);
        slotGhostMaterial.SetFloat(GhostFadeId, 1f);
        slotGhostMaterial.SetFloat(GhostGlassOpacityId, 1f);
        slotGhostMaterial.SetFloat(GhostHighlightId, 0f);
        slotGhostMaterial.SetColor(GhostRimColorId, SlotGhostRim);
        slotGhostMaterial.SetFloat(GhostZWriteId, 0f);
        slotGhostMaterial.SetFloat(GhostCullId, (float)CullMode.Back);
        slotGhostMaterial.renderQueue = (int)RenderQueue.Transparent;
        slotGhostMaterials1 = null;
        slotGhostMaterials2 = null;
        return true;
    }

    // ---------------------------------------------------------------- lifecycle

    // Disable and destroy: no scrub, gesture, turn, isolation or drop survives; SnapToRest then puts every transform
    // back exactly.
    private void ResetManipulation()
    {
        ResetAssembly();
        scrubbing = false;
        scrubOnly = null;
        adjusting = false;
        adjustTurned = false;
        pendingTurnSettle = false;
        turnRoomMoving = false;
        // Drops first, so the isolation's end finds none to send home on its own.
        ClearAllDrops(false);
        if (isolated != null)
            ApplyIsolation(null);
        foreach (Node assembly in assemblies)
            assembly.UserYaw = 0f;
        explodeTarget = 0f;
        viewBeforeExplode = CarExplorerView.Normal;
        turnRoomNode = null;
        turnRoomRefused = false;
    }

    private void DestroyManipulationObjects()
    {
        foreach (Part part in parts)
        {
            if (part.SlotGhost == null)
                continue;
            Destroy(part.SlotGhost);
            part.SlotGhost = null;
        }
        if (slotGhostMaterial != null)
            Destroy(slotGhostMaterial);
        slotGhostMaterial = null;
        slotGhostMaterials1 = null;
        slotGhostMaterials2 = null;
        if (isolationBlocker != null)
            Destroy(isolationBlocker);
        isolationBlocker = null;
        isolationBlockerBox = null;
        blockerIgnored.Clear();
    }
}
