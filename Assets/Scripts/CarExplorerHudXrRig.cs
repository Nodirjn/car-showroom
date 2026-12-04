using System.Collections.Generic;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Inputs;
using UnityEngine.XR.Interaction.Toolkit.Inputs.Readers;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR.Interaction.Toolkit.Interactors.Casters;
using UnityEngine.XR.Interaction.Toolkit.UI;

/// <summary>The XR input set the hint line and the help describe.</summary>
public enum CarExplorerHudInputSet { Controllers = 0, Hands = 1 }

/// <summary>
/// The HUD's view of the XR rig: the XR Origin, whether the visitor uses hands or controllers, the UI module's XR
/// settings, and the near grabs of the panel's grab bar.
/// </summary>
public sealed class CarExplorerHudXrRig
{
    // Near-Far slots, so a grabber index stays the same for the whole rig: the hands, then the controllers.
    private const int LeftHandSlot = 0;
    private const int RightHandSlot = 1;
    private const int LeftControllerSlot = 2;
    private const int RightControllerSlot = 3;
    private const int GrabberCount = 4;

    private readonly NearFarInteractor[] grabbers = new NearFarInteractor[GrabberCount];
    private readonly List<NearFarInteractor> nearFarScratch = new List<NearFarInteractor>(4);
    private readonly List<XRGazeInteractor> gazeScratch = new List<XRGazeInteractor>(2);
    private Camera viewCamera;
    private Transform origin;
    private GameObject leftHand, rightHand, leftController, rightController;
    private bool hasModality;
    private XRUIInputModule configuredModule;
    // The event system Refresh last handed to ConfigureModule, so a frame without a change costs no component lookup.
    private EventSystem seenSystem;

    /// <summary>
    /// The XR Origin's transform for the current view camera (else the camera's root when the camera has a parent),
    /// or null.
    /// </summary>
    public Transform Origin => origin;

    /// <summary>Hands or controllers, for the hint line and the help.</summary>
    public CarExplorerHudInputSet InputSet { get; private set; } = CarExplorerHudInputSet.Controllers;

    /// <summary>The pointer id a near grab of the bar presses the HUD with (CarExplorerHudPointer.NotePress).</summary>
    public static int NearGrabPointerId(int grabber) => -100 - grabber;

    /// <summary>
    /// Every XR frame. Resolves the rig when the camera changes (GetComponentInParent of XROrigin, the
    /// XRInputModalityManager, the four Near-Fars); switches the rig's gaze UI interaction off once per rig;
    /// configures the active XRUIInputModule when the current event system changes; computes InputSet; ends the
    /// panel's presses and drags whose hand or controller went away (CarExplorerHudControl.ReleaseLostPointers); no
    /// allocation in steady state.
    /// </summary>
    public void Refresh(Camera view)
    {
        // A new camera, or the rig destroyed under the same camera: look again.
        if (view != viewCamera || (view != null && origin == null && !ReferenceEquals(origin, null)))
            Resolve(view);
        EventSystem system = EventSystem.current;
        if (system != seenSystem)
        {
            seenSystem = system;
            ConfigureModule(system);
        }
        if (hasModality)
            UpdateInputSet();
        // A hand that lost tracking (or was swapped for a controller) never releases what it held on the panel.
        CarExplorerHudControl.ReleaseLostPointers();
    }

    /// <summary>
    /// Applies the HUD's XR settings to the system's XRUIInputModule once per module instance (again after Reset):
    /// XR input on; mouse, touch, gamepad and joystick off; drag threshold multiplier 2, scroll multiplier 5.
    /// </summary>
    public void ConfigureModule(EventSystem system)
    {
        if (system == null || !system.TryGetComponent(out XRUIInputModule module) || module == configuredModule)
            return;
        configuredModule = module;
        module.enableXRInput = true;
        module.enableMouseInput = false;
        module.enableTouchInput = false;
        module.enableGamepadInput = false;
        module.enableJoystickInput = false;
        module.trackedDeviceDragThresholdMultiplier = 2f;
        module.trackedScrollDeltaMultiplier = 5f;
    }

    /// <summary>
    /// A Near-Far whose select went down this frame with its near cast origin over `zone` (zone-local x and y inside
    /// zone.rect, |z| at most `depth` canvas units). The press is the bar's: whatever the same Near-Far selected with
    /// it this frame (a car part in reach of the fingers) is let go of as a cancel, so it is neither carried along with
    /// the panel nor held unseen until the pinch opens.
    /// </summary>
    public bool TryBeginGrab(RectTransform zone, float depth, out int grabber)
    {
        grabber = -1;
        if (zone == null)
            return false;
        Rect rect = zone.rect;
        for (int i = 0; i < GrabberCount; i++)
        {
            NearFarInteractor nearFar = grabbers[i];
            if (nearFar == null || !nearFar.isActiveAndEnabled)
                continue;
            XRInputButtonReader select = nearFar.selectInput;
            if (select == null || !select.ReadWasPerformedThisFrame() || !TryGetNearPoint(nearFar, out Vector3 point))
                continue;
            Vector3 local = zone.InverseTransformPoint(point);
            if (Mathf.Abs(local.z) > depth || !rect.Contains(new Vector2(local.x, local.y)))
                continue;
            // XRI handled this frame's select before the HUD: a selection it made cannot stay with the bar's grab.
            if (nearFar.hasSelection)
            {
                XRInteractionManager manager = nearFar.interactionManager;
                if (manager == null)
                    continue;
                manager.CancelInteractorSelection((IXRSelectInteractor)nearFar);
            }
            grabber = i;
            return true;
        }
        return false;
    }

    /// <summary>The grabber's pinch or grip point (its near cast origin), world space.</summary>
    public bool TryGetGrabPoint(int grabber, out Vector3 world)
    {
        world = default;
        NearFarInteractor nearFar = GetGrabber(grabber);
        return nearFar != null && nearFar.isActiveAndEnabled && TryGetNearPoint(nearFar, out world);
    }

    /// <summary>True while the grabber is active and its select (pinch or grip) is held.</summary>
    public bool IsGrabHeld(int grabber)
    {
        NearFarInteractor nearFar = GetGrabber(grabber);
        if (nearFar == null || !nearFar.isActiveAndEnabled)
            return false;
        XRInputButtonReader select = nearFar.selectInput;
        return select != null && select.ReadIsPerformed();
    }

    /// <summary>The hand the grabber belongs to (None for an unknown grabber).</summary>
    public CarExplorerHands GrabberHand(int grabber)
    {
        NearFarInteractor nearFar = GetGrabber(grabber);
        return nearFar != null ? CarExplorerHudPointer.ToHands(nearFar.handedness) : CarExplorerHands.None;
    }

    /// <summary>Forgets the rig (mode switch, unbind); the module is configured again on the next call.</summary>
    public void Reset()
    {
        ForgetRig();
        viewCamera = null;
        configuredModule = null;
        seenSystem = null;
    }

    private void ForgetRig()
    {
        origin = null;
        leftHand = rightHand = leftController = rightController = null;
        hasModality = false;
        for (int i = 0; i < GrabberCount; i++)
            grabbers[i] = null;
    }

    // Once per camera (and per rig): the origin, the modality manager's four objects, their Near-Fars, and the gaze.
    private void Resolve(Camera view)
    {
        ForgetRig();
        viewCamera = view;
        if (view == null)
            return;
        Transform head = view.transform;
        XROrigin xrOrigin = head.GetComponentInParent<XROrigin>(true);
        if (xrOrigin != null)
            origin = xrOrigin.transform;
        else if (head.root != head)
            origin = head.root;
        if (origin == null)
            return;

        XRInputModalityManager modality = origin.GetComponentInChildren<XRInputModalityManager>(true);
        if (modality != null)
        {
            hasModality = true;
            leftHand = modality.leftHand;
            rightHand = modality.rightHand;
            leftController = modality.leftController;
            rightController = modality.rightController;
            grabbers[LeftHandSlot] = FindNearFar(leftHand);
            grabbers[RightHandSlot] = FindNearFar(rightHand);
            grabbers[LeftControllerSlot] = FindNearFar(leftController);
            grabbers[RightControllerSlot] = FindNearFar(rightController);
        }
        else
        {
            // A rig without a modality manager: its Near-Fars in hierarchy order.
            origin.GetComponentsInChildren(true, nearFarScratch);
            for (int i = 0; i < nearFarScratch.Count && i < GrabberCount; i++)
                grabbers[i] = nearFarScratch[i];
            nearFarScratch.Clear();
        }

        // The head gaze hovers (and dwell-clicks) whatever the head points at; the panel is for hands only.
        origin.GetComponentsInChildren(true, gazeScratch);
        foreach (XRGazeInteractor gaze in gazeScratch)
            if (gaze != null && gaze.enableUIInteraction)
                gaze.enableUIInteraction = false;
        gazeScratch.Clear();
    }

    // Hands if a hand object is active and no controller object is; controllers in the opposite case; mixed: the
    // modality manager's current mode. Nothing active keeps the last set.
    private void UpdateInputSet()
    {
        bool hand = IsActive(leftHand) || IsActive(rightHand);
        bool controller = IsActive(leftController) || IsActive(rightController);
        if (hand && !controller)
            InputSet = CarExplorerHudInputSet.Hands;
        else if (controller && !hand)
            InputSet = CarExplorerHudInputSet.Controllers;
        else if (hand)
        {
            XRInputModalityManager.InputMode mode = XRInputModalityManager.currentInputMode.Value;
            if (mode == XRInputModalityManager.InputMode.TrackedHand)
                InputSet = CarExplorerHudInputSet.Hands;
            else if (mode == XRInputModalityManager.InputMode.MotionController)
                InputSet = CarExplorerHudInputSet.Controllers;
        }
    }

    private NearFarInteractor GetGrabber(int grabber) =>
        grabber >= 0 && grabber < GrabberCount ? grabbers[grabber] : null;

    private static bool IsActive(GameObject target) => target != null && target.activeInHierarchy;

    private static NearFarInteractor FindNearFar(GameObject side) =>
        side != null ? side.GetComponentInChildren<NearFarInteractor>(true) : null;

    private static bool TryGetNearPoint(NearFarInteractor nearFar, out Vector3 point)
    {
        point = default;
        IInteractionCaster caster = nearFar.nearInteractionCaster;
        Transform pinch = caster != null ? caster.effectiveCastOrigin : null;
        if (pinch == null)
            return false;
        point = pinch.position;
        return true;
    }
}
