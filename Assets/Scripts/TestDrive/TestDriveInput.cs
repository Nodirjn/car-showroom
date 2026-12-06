using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Every control of the test drive, on the Meta Quest Touch controllers, a keyboard and a gamepad.
///
/// Quest: right trigger = accelerator, left trigger = brake, left (or right) thumbstick = steering, the grips take
/// hold of the steering wheel, right thumbstick click = handbrake, A = drive / reverse (outside: open the door, get
/// in), B = get out, Y = horn, X = headlights, left thumbstick click = recentre the seat (hold it to repair or
/// recover the car), hold the menu button = back to the showroom (and shows the controls card meanwhile).
/// The trigger and thumb touch sensors tell the hand poses when a finger rests on a control.
/// Keyboard: W/S or arrows, A/D steer, Space handbrake, R drive / reverse, E door / get in / get out, H horn,
/// L lights, C recentre, V camera, hold T = repair or recover, hold F1 = controls, G test-drive the car you look at,
/// hold Backspace = showroom. Gamepad: as listed per action, Select (View) held = repair or recover.
/// </summary>
public sealed class TestDriveInput
{
    /// <summary>The input of the running test drive (the latest one created).</summary>
    public static TestDriveInput Current { get; private set; }

    public readonly InputAction Throttle, Brake, Steer, Handbrake, Gear, Interact, Exit, Horn, Lights, Recenter,
        Menu, LeftGrip, RightGrip, LeftHandPosition, RightHandPosition, SelectCar, Camera;

    /// <summary>Hold to repair the car, or to recover it when it is stuck or upside down (desktop and gamepad; in the
    /// headset, hold <see cref="Recenter"/>).</summary>
    public readonly InputAction Repair;
    /// <summary>Hold to show the controls card.</summary>
    public readonly InputAction Help;
    /// <summary>The Touch controllers' triggers alone (no keyboard or gamepad), for the hand poses.</summary>
    public readonly InputAction LeftTrigger, RightTrigger;
    /// <summary>A finger resting on the trigger or on the thumbstick / face buttons (Touch capacitive sensors).</summary>
    public readonly InputAction LeftTriggerTouch, RightTriggerTouch, LeftThumbTouch, RightThumbTouch;

    private readonly List<InputAction> all = new List<InputAction>();

    public TestDriveInput()
    {
        Current = this;
        Throttle = Value("Throttle", "<XRController>{RightHand}/trigger", "<Keyboard>/w", "<Keyboard>/upArrow", "<Gamepad>/rightTrigger");
        Brake = Value("Brake", "<XRController>{LeftHand}/trigger", "<Keyboard>/s", "<Keyboard>/downArrow", "<Gamepad>/leftTrigger");
        Steer = Value("Steer", "<XRController>{LeftHand}/thumbstick/x", "<XRController>{RightHand}/thumbstick/x", "<Gamepad>/leftStick/x");
        Steer.AddCompositeBinding("1DAxis").With("Negative", "<Keyboard>/a").With("Positive", "<Keyboard>/d");
        Steer.AddCompositeBinding("1DAxis").With("Negative", "<Keyboard>/leftArrow").With("Positive", "<Keyboard>/rightArrow");
        // The grips hold the steering wheel, so the handbrake is on the right thumbstick click.
        Handbrake = Button("Handbrake", "<XRController>{RightHand}/thumbstickClicked", "<Keyboard>/space", "<Gamepad>/buttonEast");
        Gear = Button("Gear", "<XRController>{RightHand}/primaryButton", "<Keyboard>/r", "<Gamepad>/buttonNorth");
        Interact = Button("Interact", "<XRController>{RightHand}/primaryButton", "<Keyboard>/e", "<Gamepad>/buttonSouth");
        Exit = Button("Exit", "<XRController>{RightHand}/secondaryButton", "<Keyboard>/e", "<Gamepad>/buttonWest");
        Horn = Button("Horn", "<XRController>{LeftHand}/secondaryButton", "<Keyboard>/h", "<Gamepad>/leftStickPress");
        Lights = Button("Lights", "<XRController>{LeftHand}/primaryButton", "<Keyboard>/l", "<Gamepad>/dpad/up");
        Recenter = Button("Recenter", "<XRController>{LeftHand}/thumbstickClicked", "<Keyboard>/c", "<Gamepad>/rightStickPress");
        Menu = Button("Showroom", "<XRController>{LeftHand}/menuButton", "<XRController>{LeftHand}/menu", "<Keyboard>/backspace", "<Gamepad>/start");
        LeftGrip = Value("Left Grip", "<XRController>{LeftHand}/grip");
        RightGrip = Value("Right Grip", "<XRController>{RightHand}/grip");
        LeftHandPosition = Pose("Left Hand Position", "<XRController>{LeftHand}/devicePosition");
        RightHandPosition = Pose("Right Hand Position", "<XRController>{RightHand}/devicePosition");
        SelectCar = Button("Select Car", "<Keyboard>/g");
        Camera = Button("Camera", "<Keyboard>/v");
        Repair = Button("Repair", "<Keyboard>/t", "<Gamepad>/select");
        Help = Button("Help", "<Keyboard>/f1");
        LeftTrigger = Value("Left Trigger", "<XRController>{LeftHand}/trigger");
        RightTrigger = Value("Right Trigger", "<XRController>{RightHand}/trigger");
        LeftTriggerTouch = Button("Left Trigger Touch", "<XRController>{LeftHand}/triggerTouched");
        RightTriggerTouch = Button("Right Trigger Touch", "<XRController>{RightHand}/triggerTouched");
        LeftThumbTouch = Button("Left Thumb Touch", "<XRController>{LeftHand}/thumbstickTouched",
            "<XRController>{LeftHand}/primaryTouched", "<XRController>{LeftHand}/secondaryTouched");
        RightThumbTouch = Button("Right Thumb Touch", "<XRController>{RightHand}/thumbstickTouched",
            "<XRController>{RightHand}/primaryTouched", "<XRController>{RightHand}/secondaryTouched");
    }

    public void Enable()
    {
        for (int i = 0; i < all.Count; i++) all[i].Enable();
    }

    public void Disable()
    {
        for (int i = 0; i < all.Count; i++) all[i].Disable();
    }

    public void Dispose()
    {
        for (int i = 0; i < all.Count; i++) all[i].Dispose();
        all.Clear();
        if (Current == this) Current = null;
    }

    public static float Read(InputAction action) => action.enabled ? Mathf.Clamp(action.ReadValue<float>(), -1f, 1f) : 0f;

    public static bool Pressed(InputAction action) => action.enabled && action.WasPressedThisFrame();

    public static bool Held(InputAction action) => action.enabled && action.IsPressed();

    private InputAction Value(string name, params string[] bindings)
    {
        var action = new InputAction("Test Drive " + name, InputActionType.Value, expectedControlType: "Axis");
        for (int i = 0; i < bindings.Length; i++) action.AddBinding(bindings[i]);
        all.Add(action);
        return action;
    }

    private InputAction Button(string name, params string[] bindings)
    {
        var action = new InputAction("Test Drive " + name, InputActionType.Button);
        for (int i = 0; i < bindings.Length; i++) action.AddBinding(bindings[i]);
        all.Add(action);
        return action;
    }

    private InputAction Pose(string name, string binding)
    {
        var action = new InputAction("Test Drive " + name, InputActionType.Value, binding, expectedControlType: "Vector3");
        all.Add(action);
        return action;
    }
}
