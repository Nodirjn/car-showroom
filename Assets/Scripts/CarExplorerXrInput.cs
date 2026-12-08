using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Inputs;
using UnityEngine.XR.Interaction.Toolkit.Inputs.Readers;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR.Interaction.Toolkit.Interactors.Casters;
using UnityEngine.XR.Interaction.Toolkit.Transformers;
using UnityEngine.XR.Interaction.Toolkit.UI;

// The explorer's XR input: trigger picks, a tracked hand's pinch on the car (a quick tap picks exactly along the aim
// taken before the fingers closed; a pinch that lasts or moves is the XRI grab, held still until then), and which
// hand is busy with a UI or with something it holds.
public sealed partial class CarExplorerController
{
    // How a grab of a part ended: not by a tracked hand, a short pinch, a pinch held still, or a real hold.
    private enum HandRelease { NotHand, Tap, StillHold, Hold }

    // A pinch shorter than this, moving the pinch point less and turning the aim less, is a tap; anything else holds.
    private const float PinchTapSeconds = 0.5f;
    private const float PinchTapTravel = 0.025f;
    private const float PinchTapAngle = 3f;
    // A hold whose pinch point and aim stayed within this many times the tap limits never really moved the part: let
    // go of, it glides home (the drift of a still pinch, or a quick one that just passed a limit, never drops it).
    private const float StillHoldShare = 2f;
    // Closing the fingers dips the aim: the ray seen when the pinch value first passed PreAimThreshold (and not
    // older than PreAimMaxAge) is the one a tap picks along. Below PreAimReset the fingers count as open again.
    private const float PreAimThreshold = 0.5f;
    private const float PreAimReset = 0.3f;
    private const float PreAimMaxAge = 0.3f;

    // One tracked hand's pinch, read from the hand's own Near-Far interactor (its select input is the pinch, its
    // curve origin the ray the visitor sees, its near cast origin the pinch point).
    private sealed class HandPinch
    {
        public InteractorHandedness Hand;
        public CarExplorerHands Bit;
        public NearFarInteractor Interactor;
        // The pinch counts for the car (not blocked by a UI, the HUD or a gesture when it closed).
        public bool Armed;
        // The pinch turned into a hold (time, travel or turn over the tap limits); LatchedByTime: by time alone.
        public bool Hold, LatchedByTime;
        // The XRI grab of this pinch is a near one (the part was in reach of the fingers); NearDown: a part was in
        // reach of the fingers when the pinch closed, whether or not XRI let the grab start.
        public bool Near, NearDown;
        // Set on release: a tap waiting for UpdateXrPicks; a hold that never really moved (StillHoldShare).
        public bool TapReady, StillHoldReady;
        public float DownTime;
        public Ray DownRay;
        public Vector3 DownForward, DownPinch;
        // The nearest UI hit along this hand's ray when the pinch closed (a tap picks only in front of it).
        public float DownUiDistance;
        public float MaxTravel, MaxAngle;
        public bool PreArmed;
        public Ray PreRay;
        public float PreTime;
        // The UI hit along the ray before the fingers closed (the dip can carry the ray off the panel's edge).
        public float PreUiDistance = float.PositiveInfinity;
        // The HUD took this hand at some point of the pinch (a press, a drag, a near grab of the bar).
        public bool SawHudBusy;
        // Grabbed: the part this pinch grabbed, held still and not yet announced; HeldPart: the same part after the
        // hold latched; TapPart: the part a near tap clicks.
        public Part Grabbed, HeldPart, TapPart;
        public int Frame = -1;
    }

    private readonly HandPinch[] handPinches =
    {
        new HandPinch { Hand = InteractorHandedness.Left, Bit = CarExplorerHands.Left },
        new HandPinch { Hand = InteractorHandedness.Right, Bit = CarExplorerHands.Right }
    };
    // The rig's Near-Fars and pokes (hands and controllers), cached per rig.
    private readonly List<NearFarInteractor> rigNearFars = new List<NearFarInteractor>(4);
    private readonly List<XRPokeInteractor> rigPokes = new List<XRPokeInteractor>(4);
    private Transform xrInputRig;
    // What a hand's near cast finds at the pinch point (HasNearPart), reused.
    private readonly Collider[] nearOverlaps = new Collider[16];

    // Called once per frame from Update: a trigger press picks along that controller's ray; a tracked hand's tap
    // picks along the aim it had before the fingers closed (or clicks the part a near tap grabbed).
    private void UpdateXrPicks()
    {
        RefreshXrInputRig();
        if (selectAction != null && selectAction.WasPressedThisFrame() && CanPick(CarExplorerHands.Right) &&
            !IsHandBlocked(InteractorHandedness.Right, false, out float rightUi))
            ProcessRay(GetSelectionRay(rightControllerPose), rightUi);
        if (leftSelectAction != null && leftSelectAction.WasPressedThisFrame() && CanPick(CarExplorerHands.Left) &&
            !IsHandBlocked(InteractorHandedness.Left, false, out float leftUi))
            ProcessRay(GetSelectionRay(leftControllerPose), leftUi);

        foreach (HandPinch hand in handPinches)
        {
            EvaluatePinch(hand);
            if (!hand.TapReady) continue;
            hand.TapReady = false;
            Part tapPart = hand.TapPart;
            hand.TapPart = null;
            if (!CanPick(hand.Bit)) continue;
            if (tapPart != null)
                OnPartClicked(tapPart);
            else if (hand.Near || hand.NearDown)
            {
                // A near pinch that grabbed nothing (a part was in reach of the fingers, but XRI took none: a move or
                // a gesture ran, or only glass was there): from the eye through the pinch point.
                if (viewCamera == null) continue;
                Vector3 eye = viewCamera.transform.position;
                Vector3 toPinch = hand.DownPinch - eye;
                if (toPinch.sqrMagnitude > 1e-8f)
                    ProcessRay(new Ray(eye, toPinch.normalized));
            }
            else
                ProcessRay(hand.DownRay, hand.DownUiDistance);
        }
    }

    // Neither a gesture on the panel nor a HUD press of this hand is running.
    private bool CanPick(CarExplorerHands bit) => !adjusting && (CarExplorerModels.HudHands & bit) == 0;

    // The rig's interactors, looked up again only when the view camera's XR Origin changes. The explorer is off
    // during a test drive, the only time the rig is not a scene root.
    private void RefreshXrInputRig()
    {
        Transform rig = GetXrOrigin(viewCamera);
        if (rig == xrInputRig) return;
        xrInputRig = rig;
        ResetXrInput();
        rigNearFars.Clear();
        rigPokes.Clear();
        foreach (HandPinch hand in handPinches)
            hand.Interactor = null;
        if (rig == null) return;
        rig.GetComponentsInChildren(true, rigNearFars);
        rig.GetComponentsInChildren(true, rigPokes);
        XRInputModalityManager modality = rig.GetComponentInChildren<XRInputModalityManager>(true);
        if (modality == null) return;
        handPinches[0].Interactor = modality.leftHand != null
            ? modality.leftHand.GetComponentInChildren<NearFarInteractor>(true) : null;
        handPinches[1].Interactor = modality.rightHand != null
            ? modality.rightHand.GetComponentInChildren<NearFarInteractor>(true) : null;
    }

    // One hand's pinch for this frame. Runs at most once per frame: from UpdateXrPicks, and from the grab and release
    // callbacks, which XRI raises before Update.
    private void EvaluatePinch(HandPinch hand)
    {
        int frame = Time.frameCount;
        if (hand.Frame == frame) return;
        hand.Frame = frame;

        NearFarInteractor nearFar = hand.Interactor;
        if (nearFar == null || !nearFar.isActiveAndEnabled)
        {
            ClearHand(hand);
            return;
        }
        XRInputButtonReader pinch = nearFar.selectInput;
        Transform aim = nearFar.farInteractionCaster != null ? nearFar.curveOrigin : null;
        Transform pinchPose = nearFar.nearInteractionCaster != null
            ? nearFar.nearInteractionCaster.effectiveCastOrigin : null;
        if (pinch == null || aim == null || pinchPose == null)
        {
            ClearHand(hand);
            return;
        }
        float now = Time.unscaledTime;
        Vector3 forward = aim.forward;
        Vector3 pinchPoint = pinchPose.position;
        bool hudBusy = (CarExplorerModels.HudHands & hand.Bit) != 0;

        // The aim from before the fingers closed: the reader fires only once the pinch is complete.
        float closing = pinch.ReadValue();
        if (closing >= PreAimThreshold && !hand.PreArmed)
        {
            hand.PreArmed = true;
            hand.PreRay = new Ray(aim.position, forward);
            hand.PreTime = now;
            hand.PreUiDistance = nearFar.TryGetCurrentUIRaycastResult(out RaycastResult ui)
                ? Vector3.Distance(aim.position, ui.worldPosition)
                : float.PositiveInfinity;
        }
        else if (closing < PreAimReset)
            hand.PreArmed = false;

        if (pinch.ReadWasPerformedThisFrame())
        {
            if (hand.Grabbed != null && hand.Grabbed.GrabFrozen) Unfreeze(hand.Grabbed);
            hand.Grabbed = hand.HeldPart = hand.TapPart = null;
            hand.Armed = initialized && !adjusting && !hudBusy &&
                         !IsHandBlocked(hand.Hand, true, out hand.DownUiDistance);
            if (!hand.Armed) hand.DownUiDistance = float.PositiveInfinity;
            bool preAim = hand.PreArmed && now - hand.PreTime <= PreAimMaxAge;
            hand.DownRay = preAim ? hand.PreRay : new Ray(aim.position, forward);
            // The tap picks along the ray from before the dip: a panel that ray met stops it, even when the dipped
            // ray passed below the panel's edge.
            if (hand.Armed && preAim) hand.DownUiDistance = Mathf.Min(hand.DownUiDistance, hand.PreUiDistance);
            hand.DownForward = forward;
            hand.DownPinch = pinchPoint;
            hand.DownTime = now;
            hand.Hold = hand.LatchedByTime = false;
            hand.Near = hand.TapReady = hand.StillHoldReady = false;
            hand.NearDown = hand.Armed && HasNearPart(nearFar, pinchPoint);
            hand.MaxTravel = hand.MaxAngle = 0f;
            hand.SawHudBusy = hudBusy;
        }
        else if (pinch.ReadIsPerformed())
        {
            // The HUD's near grab of the bar registers in its own Update, which may run after this one in the down
            // frame; one later frame is enough to see it.
            hand.SawHudBusy |= hudBusy;
            if (hand.Armed)
            {
                hand.MaxTravel = Mathf.Max(hand.MaxTravel, Vector3.Distance(pinchPoint, hand.DownPinch));
                hand.MaxAngle = Mathf.Max(hand.MaxAngle, Vector3.Angle(forward, hand.DownForward));
                // A pinch the HUD took never turns into a hold on the car: its frozen part stays where it is.
                if (!hand.Hold && !hand.SawHudBusy)
                {
                    bool byTime = now - hand.DownTime > PinchTapSeconds;
                    if (byTime || hand.MaxTravel > PinchTapTravel || hand.MaxAngle > PinchTapAngle)
                        LatchHold(hand, nearFar, byTime);
                }
            }
        }

        if (nearFar.hasSelection)
            hand.Near = nearFar.selectionRegion.Value == NearFarInteractor.Region.Near;

        if (pinch.ReadWasCompletedThisFrame())
        {
            hand.TapReady = hand.Armed && !hand.Hold && !hand.SawHudBusy && now - hand.DownTime <= PinchTapSeconds;
            hand.TapPart = hand.TapReady && hand.Near ? hand.Grabbed : null;
            hand.StillHoldReady = hand.Armed && hand.Hold && hand.MaxTravel < StillHoldShare * PinchTapTravel &&
                                  hand.MaxAngle < StillHoldShare * PinchTapAngle;
            hand.Armed = false;
        }
    }

    // The pinch is a hold now: the part it grabbed starts to follow the hand from where it stands (no jump by the
    // drift of the aim and the pinch while it was held still) and is announced (card, voice).
    private void LatchHold(HandPinch hand, NearFarInteractor nearFar, bool byTime)
    {
        hand.Hold = true;
        hand.LatchedByTime = byTime;
        Part part = hand.Grabbed;
        if (part == null) return;
        hand.Grabbed = null;
        Unfreeze(part);
        XRGrabInteractable grab = part.GrabInteractable;
        if (grab == null || !nearFar.IsSelecting(grab)) return;
        Reanchor(grab);
        hand.HeldPart = part;
        SelectNode(part.Leaf, part);
    }

    // The grab is taken again where the part and the hand are now: every single-hand grab transformer runs its own
    // OnGrab (XRI's grab start, which captures the object's and the interactor's attach poses), so the next update
    // keeps the part where it stands and it follows the hand from there. While the part was held still the far
    // anchor went on with the aim; without this the part would jump to it (about 5 % of the distance at 3 deg).
    private static void Reanchor(XRGrabInteractable grab)
    {
        if (grab.interactorsSelecting.Count != 1) return;
        int count = grab.singleGrabTransformersCount;
        for (int i = 0; i < count; i++)
        {
            IXRGrabTransformer transformer = grab.GetSingleGrabTransformerAt(i);
            if (transformer != null && transformer.canProcess) transformer.OnGrab(grab);
        }
    }

    // A part was in reach of the fingers when the pinch closed: the hand's near cast (its sphere at the pinch point,
    // its layers and trigger rule) finds a part's selection collider, whether or not XRI's grab filter let a grab
    // start. No allocation.
    private bool HasNearPart(NearFarInteractor nearFar, Vector3 pinchPoint)
    {
        if (!nearFar.enableNearCasting || !(nearFar.nearInteractionCaster is SphereInteractionCaster sphere))
            return false;
        int count = Physics.OverlapSphereNonAlloc(pinchPoint, sphere.castRadius, nearOverlaps,
            sphere.physicsLayerMask, sphere.physicsTriggerInteraction);
        bool found = false;
        for (int i = 0; i < count; i++)
        {
            Collider hit = nearOverlaps[i];
            nearOverlaps[i] = null;
            if (!found && hit != null && partByCollider.TryGetValue(hit, out Part part) && IsPartVisible(part))
                found = true;
        }
        return found;
    }

    // True when the grab is a hand's pinch that is not a hold yet: the part stays put and is not selected.
    private bool BeginHandGrab(Part part, SelectEnterEventArgs args)
    {
        HandPinch hand = FindHandPinch(args.interactorObject);
        if (hand == null) return false;
        EvaluatePinch(hand);
        if (!hand.Armed || hand.Hold) return false;
        if (hand.Grabbed != null && hand.Grabbed != part && hand.Grabbed.GrabFrozen) Unfreeze(hand.Grabbed);
        Freeze(part);
        hand.Grabbed = part;
        return true;
    }

    // Ends what BeginHandGrab started (the part always tracks again) and tells how the grab ended.
    private HandRelease EndHandGrab(Part part, SelectExitEventArgs args)
    {
        if (part.GrabFrozen) Unfreeze(part);
        HandPinch hand = FindHandPinch(args.interactorObject);
        if (hand == null) return HandRelease.NotHand;
        EvaluatePinch(hand);
        HandRelease kind;
        if (hand.TapReady && (hand.Grabbed == part || hand.TapPart == part))
            kind = HandRelease.Tap;
        else if (hand.StillHoldReady && hand.HeldPart == part)
            kind = HandRelease.StillHold;
        else
            kind = HandRelease.Hold;
        if (hand.Grabbed == part) hand.Grabbed = null;
        if (hand.HeldPart == part) hand.HeldPart = null;
        return kind;
    }

    // Forgets every pinch and lets every held-still part track again (OnDisable, rig change).
    private void ResetXrInput()
    {
        foreach (HandPinch hand in handPinches)
        {
            ClearHand(hand);
            hand.Frame = -1;
        }
        foreach (Part part in parts)
            if (part.GrabFrozen)
                Unfreeze(part);
    }

    private void ClearHand(HandPinch hand)
    {
        if (hand.Grabbed != null && hand.Grabbed.GrabFrozen) Unfreeze(hand.Grabbed);
        hand.Grabbed = hand.HeldPart = hand.TapPart = null;
        hand.Armed = hand.Hold = hand.LatchedByTime = hand.Near = hand.NearDown = false;
        hand.TapReady = hand.StillHoldReady = hand.PreArmed = hand.SawHudBusy = false;
        hand.DownTime = hand.PreTime = 0f;
        hand.DownRay = hand.PreRay = default;
        hand.DownForward = hand.DownPinch = Vector3.zero;
        hand.DownUiDistance = hand.PreUiDistance = float.PositiveInfinity;
        hand.MaxTravel = hand.MaxAngle = 0f;
    }

    // A held-still grab: XRI keeps the selection, but the part does not follow the hand.
    private static void Freeze(Part part)
    {
        part.GrabFrozen = true;
        XRGrabInteractable grab = part.GrabInteractable;
        if (grab == null) return;
        grab.trackPosition = false;
        grab.trackRotation = false;
    }

    // The part follows its grab again (the car root never does).
    private void Unfreeze(Part part)
    {
        part.GrabFrozen = false;
        XRGrabInteractable grab = part.GrabInteractable;
        if (grab == null) return;
        bool track = part.Target != carRoot;
        grab.trackPosition = track;
        grab.trackRotation = track;
    }

    private HandPinch FindHandPinch(IXRSelectInteractor interactor)
    {
        if (interactor == null) return null;
        foreach (HandPinch hand in handPinches)
            if (hand.Interactor != null && ReferenceEquals(hand.Interactor, interactor))
                return hand;
        return null;
    }

    // An XR press of this hand belongs to a UI or to something the hand holds, not to the car: the hand's poke is at
    // a UI, its Near-Far is switched off by its group (a fingertip at a panel), or it hovers or holds something that
    // is not a part (a pinch that has just grabbed a part may hold it). A UI hit along the ray does not block; its
    // distance comes back in uiDistance, so the pick stops only at hits behind it.
    private bool IsHandBlocked(InteractorHandedness hand, bool pinchStart, out float uiDistance)
    {
        uiDistance = float.PositiveInfinity;
        for (int i = 0; i < rigNearFars.Count; i++)
        {
            NearFarInteractor nearFar = rigNearFars[i];
            if (nearFar == null || !nearFar.isActiveAndEnabled || nearFar.handedness != hand) continue;
            if (nearFar.IsBlockedByInteractionWithinGroup()) return true;
            if (nearFar.TryGetCurrentUIRaycastResult(out RaycastResult ui) && nearFar.farInteractionCaster != null)
            {
                Transform origin = nearFar.curveOrigin;
                if (origin != null)
                    uiDistance = Mathf.Min(uiDistance, Vector3.Distance(origin.position, ui.worldPosition));
            }
            List<IXRHoverInteractable> hovered = nearFar.interactablesHovered;
            for (int j = 0; j < hovered.Count; j++)
                if (!IsPartInteractable(hovered[j])) return true;
            List<IXRSelectInteractable> held = nearFar.interactablesSelected;
            for (int j = 0; j < held.Count; j++)
                if (!pinchStart || !IsPartInteractable(held[j])) return true;
        }
        for (int i = 0; i < rigPokes.Count; i++)
        {
            XRPokeInteractor poke = rigPokes[i];
            if (poke != null && poke.isActiveAndEnabled && poke.handedness == hand &&
                TrackedDeviceGraphicRaycaster.IsPokeInteractingWithUI(poke))
                return true;
        }
        return false;
    }

    private bool IsPartInteractable(IXRInteractable interactable)
    {
        if (interactable == null) return false;
        Transform target = interactable.transform;
        return target != null && partByTransform.ContainsKey(target);
    }
}
