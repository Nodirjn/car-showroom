using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;
using UnityEngine.XR.Hands;
using UnityEngine.XR.Interaction.Toolkit.Inputs;
using UnityEngine.XR.Management;

/// <summary>
/// The visitor's hands in VR, on the driver's body while seated. With controllers the avatar's hands follow them (the
/// OpenXR grip pose: forward along the closed fist, up toward the wrist, right out of the left palm) with the fingers
/// from the triggers, grips and thumb rests. Gripping (0.55 or more) with the palm within 10 cm of the rim's tube
/// takes hold of the steering wheel there: the hand snaps onto the rim in 80 ms with a short haptic pulse, and the held
/// hands' turns about the column, averaged, steer the wheel one to one (TestDriveVehicle.HoldSteeringWheel). A hand
/// lets go below 0.4 grip or 25 cm away from where it holds; with no hand on the rim the thumbstick steers again. With
/// tracked hands (no controllers) the XR Hands mesh is shown in the body's skin and the avatar keeps its forearms only;
/// a toast asks for the controllers every 8 s.
/// </summary>
[DefaultExecutionOrder(80)]   // before the vehicle's and the driver's LateUpdate, so the wheel turns this frame
public sealed class TestDriveWheelGrab : MonoBehaviour
{
    /// <summary>The XR rig's parts the hands use, found by the player when the visitor sits down.</summary>
    public sealed class Rig
    {
        public Transform LeftController, RightController;   // tracked grip poses
        public Transform TrackingSpace;                     // XR Origin's floor offset: tracking space to world
        public readonly List<GameObject> HandVisuals = new List<GameObject>();   // XR Hands meshes that were shown
    }

    public sealed class HandState
    {
        public Transform Controller;
        public bool IsLeft;
        public bool Attached;
        /// <summary>Rim angle (clockwise, turns with the wheel) where the hand holds.</summary>
        public float RimAngle;
        /// <summary>0 following the controller, 1 on the rim.</summary>
        public float Blend;
        public float IndexCurl, GripCurl, ThumbCurl;
        public float LastAngle;

        public bool Tracked => Controller != null && Controller.gameObject.activeInHierarchy;

        /// <summary>Wrist position and hand frame from the controller: t along the fist, f = -up, p into the palm.</summary>
        public void ControllerTarget(float palmLength, float side, out Vector3 wrist, out Quaternion rotation, Quaternion handOffset)
        {
            Vector3 t = Controller.forward, f = -Controller.up, p = side * Controller.right;
            wrist = Controller.position - f * (0.8f * palmLength) - p * 0.035f;
            rotation = Quaternion.LookRotation(f, t) * handOffset;
        }

        /// <summary>The middle of the palm.</summary>
        public Vector3 Palm(float palmLength, float side)
        {
            Vector3 f = -Controller.up, p = side * Controller.right;
            return Controller.position - f * (0.8f * palmLength) - p * 0.035f + f * 0.08f;
        }
    }

    private const float AttachGrip = 0.55f, ReleaseGrip = 0.4f, AttachDistance = 0.10f, ReleaseDistance = 0.25f, SnapTime = 0.08f;
    private const float ToastEvery = 8f;

    public readonly HandState Left = new HandState { IsLeft = true }, Right = new HandState();

    /// <summary>Controllers or tracked hands, from the XR Interaction Toolkit's input modality.</summary>
    public TestDriveDriver.Mode Mode { get; private set; } = TestDriveDriver.Mode.XrControllers;

    private TestDriveVehicle vehicle;
    private TestDriveDriver driver;
    private Rig rig;
    private bool holding;
    private float heldTurn;
    private float toastAt;
    private XRHandSubsystem handSubsystem;
    private float subsystemLookAt;
    private Material skin;
    private readonly List<Renderer> reskinned = new List<Renderer>();
    private readonly List<Material[]> reskinnedMaterials = new List<Material[]>();
    private bool visualsShown;

    public void Setup(TestDriveVehicle car, TestDriveDriver body)
    {
        vehicle = car;
        driver = body;
        enabled = false;
    }

    /// <summary>Seated in VR: the hands follow this rig.</summary>
    public void Begin(Rig xrRig)
    {
        rig = xrRig;
        Left.Controller = rig != null ? rig.LeftController : null;
        Right.Controller = rig != null ? rig.RightController : null;
        Left.Attached = Right.Attached = false;
        Left.Blend = Right.Blend = 0f;
        Mode = TestDriveDriver.Mode.XrControllers;
        visualsShown = false;
        toastAt = Time.time + 1.5f;
        enabled = true;
    }

    /// <summary>Out of the seat (or desktop): lets go of the wheel and gives the XR Hands meshes their materials back.</summary>
    public void End()
    {
        Release();
        RestoreSkin();
        rig = null;
        Left.Controller = Right.Controller = null;
        enabled = false;
    }

    private void OnDisable()
    {
        Release();
    }

    private void Update()
    {
        if (vehicle == null || driver == null || rig == null) return;
        var modality = XRInputModalityManager.currentInputMode.Value;
        TestDriveDriver.Mode mode = modality == XRInputModalityManager.InputMode.TrackedHand ? TestDriveDriver.Mode.XrHands : TestDriveDriver.Mode.XrControllers;
        if (mode != Mode) Mode = mode;
        ShowHandVisuals(mode == TestDriveDriver.Mode.XrHands);
        if (mode == TestDriveDriver.Mode.XrHands)
        {
            Release();
            Left.Attached = Right.Attached = false;
            if (Time.time >= toastAt)
            {
                toastAt = Time.time + ToastEvery;
                if (vehicle.Dashboard != null) vehicle.Dashboard.Toast("Pick up the controllers to drive", 4f);
            }
            return;
        }
        if (!driver.HasRim) return;
        TestDriveHandPose.RimFrame frame = driver.RimNow;
        TestDriveInput input = TestDriveInput.Current;
        float dt = Time.deltaTime;
        UpdateHand(Left, input, frame, dt);
        UpdateHand(Right, input, frame, dt);

        // The held hands' turn about the column, averaged, turns the wheel.
        int count = 0;
        float sum = 0f;
        foreach (HandState hand in Hands())
        {
            if (!hand.Attached) continue;
            float angle = frame.AngleOf(hand.Palm(driver.PalmLength(hand.IsLeft), hand.IsLeft ? 1f : -1f));
            sum += Mathf.DeltaAngle(hand.LastAngle, angle);
            hand.LastAngle = angle;
            count++;
        }
        if (count > 0)
        {
            if (!holding)
            {
                holding = true;
                heldTurn = frame.turn;
            }
            float lockDeg = vehicle.Profile != null ? vehicle.Profile.MaxSteerAngle * vehicle.Profile.SteeringRatio : 540f;
            heldTurn = Mathf.Clamp(heldTurn + sum / count, -lockDeg, lockDeg);
            vehicle.HoldSteeringWheel(-heldTurn);
        }
        else Release();
    }

    private HandState[] hands;
    private HandState[] Hands() => hands ?? (hands = new[] { Left, Right });

    private void UpdateHand(HandState hand, TestDriveInput input, in TestDriveHandPose.RimFrame frame, float dt)
    {
        float grip = 0f, trigger = 0f;
        bool triggerTouch = false, thumbTouch = false;
        if (input != null)
        {
            grip = TestDriveInput.Read(hand.IsLeft ? input.LeftGrip : input.RightGrip);
            trigger = TestDriveInput.Read(hand.IsLeft ? input.LeftTrigger : input.RightTrigger);
            triggerTouch = TestDriveInput.Held(hand.IsLeft ? input.LeftTriggerTouch : input.RightTriggerTouch);
            thumbTouch = TestDriveInput.Held(hand.IsLeft ? input.LeftThumbTouch : input.RightThumbTouch);
        }
        hand.IndexCurl = Mathf.Max(trigger, triggerTouch ? 0.3f : 0f);
        hand.GripCurl = grip;
        hand.ThumbCurl = thumbTouch ? 0.8f : 0.2f;
        if (!hand.Tracked)
        {
            hand.Attached = false;
            hand.Blend = 0f;
            return;
        }
        float side = hand.IsLeft ? 1f : -1f;
        Vector3 palm = hand.Palm(driver.PalmLength(hand.IsLeft), side);
        if (!hand.Attached)
        {
            if (grip >= AttachGrip && frame.TubeDistance(palm) <= AttachDistance)
            {
                float angle = frame.AngleOf(palm);
                hand.RimAngle = angle - frame.turn;
                hand.LastAngle = angle;
                hand.Attached = true;
                InputDevices.GetDeviceAtXRNode(hand.IsLeft ? XRNode.LeftHand : XRNode.RightHand).SendHapticImpulse(0u, 0.2f, 0.03f);
            }
        }
        else if (grip < ReleaseGrip || Vector3.Distance(palm, frame.Point(hand.RimAngle + frame.turn)) > ReleaseDistance)
        {
            hand.Attached = false;
        }
        hand.Blend = Mathf.MoveTowards(hand.Blend, hand.Attached ? 1f : 0f, dt / SnapTime);
    }

    private void Release()
    {
        if (!holding) return;
        holding = false;
        if (vehicle != null) vehicle.ReleaseSteeringWheel();
    }

    /// <summary>The tracked wrist in world space (XR Hands), when the hand is tracked.</summary>
    public bool TryGetWrist(bool left, out Vector3 position, out Quaternion rotation)
    {
        position = Vector3.zero;
        rotation = Quaternion.identity;
        if (rig == null || rig.TrackingSpace == null) return false;
        if ((handSubsystem == null || !handSubsystem.running) && Time.unscaledTime >= subsystemLookAt)
        {
            subsystemLookAt = Time.unscaledTime + 1f;
            XRGeneralSettings settings = XRGeneralSettings.Instance;
            if (settings != null && settings.Manager != null && settings.Manager.activeLoader != null)
                handSubsystem = settings.Manager.activeLoader.GetLoadedSubsystem<XRHandSubsystem>();
        }
        if (handSubsystem == null || !handSubsystem.running) return false;
        XRHand hand = left ? handSubsystem.leftHand : handSubsystem.rightHand;
        if (!hand.isTracked) return false;
        Pose pose;
        if (!hand.GetJoint(XRHandJointID.Wrist).TryGetPose(out pose)) return false;
        position = rig.TrackingSpace.TransformPoint(pose.position);
        rotation = rig.TrackingSpace.rotation * pose.rotation;
        return true;
    }

    // Tracked hands: the XR Hands meshes the player hid come back, in the driver body's skin.
    private void ShowHandVisuals(bool show)
    {
        if (rig == null || show == visualsShown) return;
        visualsShown = show;
        foreach (GameObject visual in rig.HandVisuals)
            if (visual != null) visual.SetActive(show);
        if (show) ApplySkin();
    }

    private void ApplySkin()
    {
        if (skin == null)
        {
            foreach (SkinnedMeshRenderer body in driver.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                foreach (Material material in body.sharedMaterials)
                    if (material != null && material.name.IndexOf("skin", System.StringComparison.OrdinalIgnoreCase) >= 0) { skin = material; break; }
                if (skin != null) break;
            }
        }
        if (skin == null || reskinned.Count > 0) return;
        foreach (GameObject visual in rig.HandVisuals)
        {
            if (visual == null) continue;
            foreach (Renderer renderer in visual.GetComponentsInChildren<Renderer>(true))
            {
                if (!(renderer is SkinnedMeshRenderer) && !(renderer is MeshRenderer)) continue;
                reskinned.Add(renderer);
                reskinnedMaterials.Add(renderer.sharedMaterials);
                var materials = new Material[renderer.sharedMaterials.Length];
                for (int i = 0; i < materials.Length; i++) materials[i] = skin;
                renderer.sharedMaterials = materials;
            }
        }
    }

    private void RestoreSkin()
    {
        for (int i = 0; i < reskinned.Count; i++)
            if (reskinned[i] != null) reskinned[i].sharedMaterials = reskinnedMaterials[i];
        reskinned.Clear();
        reskinnedMaterials.Clear();
    }
}
