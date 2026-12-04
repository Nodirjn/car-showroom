using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.XR.Interaction.Toolkit.UI;

/// <summary>
/// The base of the Car Explorer panel's controls: hover per pointer, one press at a time, a click on release over
/// the control that was pressed, and the visual state on every transition. Not a Selectable, so it never takes
/// keyboard focus or navigation keys from the walkthrough, and XRI's click on press never applies. A press or drag
/// whose XR pointer goes away (tracking lost, hands and controllers swapped, the controller off) or whose app loses
/// focus ends as a cancel, once (ReleaseLostPointers).
/// </summary>
public abstract class CarExplorerHudControl : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler,
    IPointerDownHandler, IPointerUpHandler, IPointerClickHandler
{
    // Pointers counted as hovering at once (two hands with a ray and a poke each).
    private const int MaxHoverPointers = 4;
    // A new press on the same control is refused this soon after its click (pinch bounce, double poke).
    private const float RepressLockout = 0.2f;
    // Controls holding a tracked pointer at once (presses and drags of both hands, with room to spare).
    private const int WatchCapacity = 16;
    // A held tracked pointer counts as gone after this many frames in a row without its select: the UI module sends a
    // real release in the frame the select drops (a poke's one frame later), so only a release that never comes
    // (the interactor switched off or unregistered, its model reset without an up) lasts this long.
    private const int LostPointerFrames = 3;

    // The controls whose press or drag holds a tracked pointer, checked once per frame (ReleaseLostPointers).
    private static readonly CarExplorerHudControl[] watched = new CarExplorerHudControl[WatchCapacity];
    private static int watchedCount;
    private static int watchFrame = -1;

    /// <summary>Written by the HUD every frame (panel moving, a drag active); new presses are refused.</summary>
    public static bool PressesBlocked;

    /// <summary>Presses held right now on any control (the placement treats them as interaction).</summary>
    public static int ActivePresses { get; private set; }

    public Action Clicked;
    public Action<bool> Hovered;
    /// <summary>
    /// A pointer (gaze excepted) came over the control (true) or left it (false), one call per pointer; for controls
    /// that report what is under each pointer (breadcrumb crumbs hovering their node).
    /// </summary>
    public Action<CarExplorerHudPointerInfo, bool> PointerHovered;

    private readonly CarExplorerHudPointerInfo[] hoverPointers = new CarExplorerHudPointerInfo[MaxHoverPointers];
    private int hoverCount;
    private bool interactable = true;
    private bool selected;
    // The press that just ended on a release over this control, waiting for the module's click.
    private bool clickArmed;
    private int clickPointerId;
    private float lastClickTime = float.NegativeInfinity;
    // The tracked pointer the press (or a drag the control keeps after it) holds: its interactor (null for the
    // mouse, which always reports its release), its event id, and how many frames in a row it was found gone.
    private IUIInteractor heldInteractor;
    private int heldPointerId;
    private int heldLostFrames;
    private bool watching;

    /// <summary>False cancels a press; hover still counts.</summary>
    public bool Interactable
    {
        get => interactable;
        set
        {
            if (interactable == value) return;
            interactable = value;
            if (!value)
            {
                clickArmed = false;
                if (IsPressed) EndPress(true);
            }
            ApplyState();
        }
    }

    public bool Selected
    {
        get => selected;
        set
        {
            if (selected == value) return;
            selected = value;
            ApplyState();
        }
    }

    /// <summary>True while at least one pointer (gaze excepted) is over the control.</summary>
    public bool IsHovered => hoverCount > 0;
    /// <summary>Pointers over the control now (gaze excepted).</summary>
    public int HoverCount => hoverCount;
    /// <summary>The i-th pointer over the control (0 to HoverCount - 1).</summary>
    public CarExplorerHudPointerInfo HoverPointer(int index) => hoverPointers[index];
    public bool IsPressed { get; private set; }
    /// <summary>The pointer holding the press (valid while IsPressed).</summary>
    public CarExplorerHudPointerInfo PressPointer { get; private set; }

    /// <summary>
    /// Drag controls (slider, grab bar, scrollbar) keep their press when the pointer leaves them, so a drag goes on
    /// until the release wherever it happens; every other control cancels the press when its pointer slides off.
    /// </summary>
    protected virtual bool KeepsPressOnExit => false;

    /// <summary>True while the control holds its pointer: the press, or (a tree row) the scroll it handed on.</summary>
    protected virtual bool HoldsPointer => IsPressed;

    /// <summary>The held pointer is gone (or the app lost focus): ends what it held as a cancel.</summary>
    protected virtual void OnPointerLost() => CancelPress();

    /// <summary>
    /// Ends every press and drag whose tracked pointer is gone: its interactor destroyed, switched off, no longer
    /// registered with the UI module, or not selecting for LostPointerFrames frames in a row without the module's
    /// release. Runs once per frame however often it is called (the HUD's XR frame and the Adjust page's tick call
    /// it); no allocation.
    /// </summary>
    public static void ReleaseLostPointers()
    {
        int frame = Time.frameCount;
        if (frame == watchFrame) return;
        watchFrame = frame;
        // Backwards: a removal moves the last entry (already checked) into the hole.
        for (int i = watchedCount - 1; i >= 0; i--)
        {
            if (i >= watchedCount) continue;
            CarExplorerHudControl control = watched[i];
            if (control == null || !control.HoldsPointer)
            {
                if (!ReferenceEquals(control, null)) control.watching = false;
                Unwatch(i);
                continue;
            }
            if (IsPointerHeld(control.heldInteractor, control.heldPointerId))
            {
                control.heldLostFrames = 0;
                continue;
            }
            if (++control.heldLostFrames < LostPointerFrames) continue;
            control.watching = false;
            Unwatch(i);
            control.OnPointerLost();
        }
    }

    // A tracked pointer still holds its press: its interactor is alive and enabled, registered with the UI module
    // under the same pointer id, and selecting. The mouse (no interactor) always does.
    private static bool IsPointerHeld(IUIInteractor interactor, int pointerId)
    {
        if (interactor == null) return true;
        if (interactor is UnityEngine.Object unity && unity == null) return false;
        if (interactor is Behaviour behaviour && !behaviour.isActiveAndEnabled) return false;
        return interactor.TryGetUIModel(out TrackedDeviceModel model) && model.pointerId == pointerId && model.select;
    }

    private static void Unwatch(int index)
    {
        watched[index] = watched[--watchedCount];
        watched[watchedCount] = null;
    }

    /// <summary>
    /// The control now holds the pointer behind this event (a press, or a drag it keeps): a tracked one is checked
    /// every frame until the control lets go of it.
    /// </summary>
    protected void HoldPointer(PointerEventData eventData)
    {
        IUIInteractor interactor = eventData is TrackedDeviceEventData tracked ? tracked.interactor : null;
        heldInteractor = interactor;
        heldPointerId = eventData.pointerId;
        heldLostFrames = 0;
        if (interactor == null || watching || watchedCount == WatchCapacity) return;
        watched[watchedCount++] = this;
        watching = true;
    }

    // Leaving the app (the headset's system menu, another window) takes the pointers with it: no release follows.
    private void OnApplicationFocus(bool focus)
    {
        if (!focus && HoldsPointer) OnPointerLost();
    }

    private void OnApplicationPause(bool paused)
    {
        if (paused && HoldsPointer) OnPointerLost();
    }

    /// <summary>Ends the press without a click.</summary>
    public void CancelPress()
    {
        clickArmed = false;
        if (!IsPressed) return;
        EndPress(true);
        ApplyState();
    }

    public void OnPointerEnter(PointerEventData eventData)
    {
        CarExplorerHudPointerInfo pointer = CarExplorerHudPointer.Classify(eventData);
        if (pointer.Kind == CarExplorerHudPointerKind.Gaze) return;
        if (IndexOfHover(pointer.Id) >= 0 || hoverCount >= MaxHoverPointers) return;
        hoverPointers[hoverCount++] = pointer;
        if (hoverCount == 1)
        {
            ApplyState();
            Hovered?.Invoke(true);
        }
        OnPointerHoverChanged(pointer, true);
    }

    public void OnPointerExit(PointerEventData eventData)
    {
        int id = eventData.pointerId;
        bool changed = false;
        if (IsPressed && PressPointer.Id == id && !KeepsPressOnExit)
        {
            clickArmed = false;
            EndPress(true);
            changed = true;
        }
        int index = IndexOfHover(id);
        if (index >= 0)
        {
            CarExplorerHudPointerInfo pointer = hoverPointers[index];
            hoverPointers[index] = hoverPointers[--hoverCount];
            if (hoverCount == 0)
            {
                ApplyState();
                Hovered?.Invoke(false);
                changed = false;
            }
            OnPointerHoverChanged(pointer, false);
        }
        if (changed) ApplyState();
    }

    public void OnPointerDown(PointerEventData eventData)
    {
        if (eventData.button != PointerEventData.InputButton.Left || IsPressed) return;
        clickArmed = false;
        if (!interactable || PressesBlocked || Time.unscaledTime - lastClickTime < RepressLockout) return;
        CarExplorerHudPointerInfo pointer = CarExplorerHudPointer.Classify(eventData);
        if (pointer.Kind == CarExplorerHudPointerKind.Gaze) return;

        IsPressed = true;
        PressPointer = pointer;
        ActivePresses++;
        CarExplorerHudPointer.NotePress(pointer.Id, pointer.Hand, true);
        HoldPointer(eventData);
        OnPressBegan(eventData);
        ApplyState();
    }

    public void OnPointerUp(PointerEventData eventData)
    {
        if (eventData.button != PointerEventData.InputButton.Left || !IsPressed ||
            eventData.pointerId != PressPointer.Id)
            return;
        // A press whose pointer went on to drag something else (a list round the control) ends without a click.
        bool handedOff = eventData.dragging && eventData.pointerDrag != gameObject;
        clickArmed = !handedOff;
        clickPointerId = eventData.pointerId;
        EndPress(handedOff);
        ApplyState();
    }

    public void OnPointerClick(PointerEventData eventData)
    {
        // The module clicks only when the release is over the control that took the press; the armed flag adds that
        // the press was ours and was not cancelled on the way (slid off, refused, disabled).
        if (eventData.button != PointerEventData.InputButton.Left || !clickArmed ||
            eventData.pointerId != clickPointerId)
            return;
        clickArmed = false;
        if (!interactable) return;
        lastClickTime = Time.unscaledTime;
        OnClick(eventData);
    }

    /// <summary>Visuals; called on every transition.</summary>
    protected abstract void ApplyState();

    /// <summary>A press was accepted (IsPressed and PressPointer are set).</summary>
    protected virtual void OnPressBegan(PointerEventData eventData) { }

    /// <summary>The press ended: released (false) or cancelled (true). IsPressed is already false.</summary>
    protected virtual void OnPressEnded(bool cancelled) { }

    protected virtual void OnClick(PointerEventData eventData) => Clicked?.Invoke();

    /// <summary>A pointer came over the control or left it (the hover set is already updated).</summary>
    protected virtual void OnPointerHoverChanged(CarExplorerHudPointerInfo pointer, bool hovered) =>
        PointerHovered?.Invoke(pointer, hovered);

    /// <summary>
    /// Cancels the press, clears hover and raises Hovered(false) once (and PointerHovered(false) per pointer).
    /// </summary>
    protected virtual void OnDisable()
    {
        clickArmed = false;
        bool wasHovered = hoverCount > 0;
        if (IsPressed) EndPress(true);
        while (hoverCount > 0)
        {
            CarExplorerHudPointerInfo pointer = hoverPointers[--hoverCount];
            OnPointerHoverChanged(pointer, false);
        }
        ApplyState();
        if (wasHovered) Hovered?.Invoke(false);
    }

    private void EndPress(bool cancelled)
    {
        IsPressed = false;
        ActivePresses = Mathf.Max(0, ActivePresses - 1);
        CarExplorerHudPointerInfo pointer = PressPointer;
        CarExplorerHudPointer.NotePress(pointer.Id, pointer.Hand, false);
        OnPressEnded(cancelled);
    }

    private int IndexOfHover(int id)
    {
        for (int i = 0; i < hoverCount; i++)
            if (hoverPointers[i].Id == id) return i;
        return -1;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        PressesBlocked = false;
        ActivePresses = 0;
        for (int i = 0; i < WatchCapacity; i++) watched[i] = null;
        watchedCount = 0;
        watchFrame = -1;
    }
}
