using UnityEngine;
using UnityEngine.EventSystems;

/// <summary>
/// Sits on a HUD canvas and keeps the pointers that are over any of its controls: the mouse, and the XR rays and
/// pokes of each hand. The head gaze never counts. The HUD publishes it as CarExplorerModels.PointerOverHud (on the
/// desktop the explorer leaves those clicks to the HUD; in XR it is informational) and reads its pokes as
/// interaction with the XR panel.
/// </summary>
[DisallowMultipleComponent]
public sealed class CarExplorerHudHover : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
{
    // The mouse, two rays and two pokes fit; a pointer beyond the capacity is not kept.
    private const int Capacity = 8;

    private readonly int[] ids = new int[Capacity];
    private readonly CarExplorerHudPointerKind[] kinds = new CarExplorerHudPointerKind[Capacity];
    private readonly CarExplorerHands[] hands = new CarExplorerHands[Capacity];
    private int count;

    /// <summary>True while any pointer but the head gaze is over the canvas.</summary>
    public bool Any { get; private set; }

    /// <summary>The hands of the tracked pointers (XR rays and pokes) over the canvas.</summary>
    public CarExplorerHands Hands { get; private set; }

    /// <summary>True while a poke is over the canvas.</summary>
    public bool AnyPoke { get; private set; }

    /// <summary>True while the mouse is over the canvas.</summary>
    public bool AnyMouse { get; private set; }

    public void OnPointerEnter(PointerEventData eventData)
    {
        CarExplorerHudPointerInfo pointer = CarExplorerHudPointer.Classify(eventData);
        if (pointer.Kind == CarExplorerHudPointerKind.Gaze)
            return;
        int index = IndexOf(pointer.Id);
        if (index < 0)
        {
            if (count == Capacity)
                return;
            index = count++;
            ids[index] = pointer.Id;
        }
        kinds[index] = pointer.Kind;
        hands[index] = pointer.Hand;
        Recount();
    }

    public void OnPointerExit(PointerEventData eventData)
    {
        if (eventData == null)
            return;
        int index = IndexOf(eventData.pointerId);
        if (index < 0)
            return;
        count--;
        ids[index] = ids[count];
        kinds[index] = kinds[count];
        hands[index] = hands[count];
        Recount();
    }

    private void OnDisable()
    {
        count = 0;
        Recount();
    }

    private int IndexOf(int id)
    {
        for (int i = 0; i < count; i++)
            if (ids[i] == id)
                return i;
        return -1;
    }

    private void Recount()
    {
        CarExplorerHands tracked = CarExplorerHands.None;
        bool poke = false, mouse = false;
        for (int i = 0; i < count; i++)
        {
            if (kinds[i] == CarExplorerHudPointerKind.Mouse)
                mouse = true;
            else
                tracked |= hands[i];
            if (kinds[i] == CarExplorerHudPointerKind.Poke)
                poke = true;
        }
        Any = count > 0;
        Hands = tracked;
        AnyPoke = poke;
        AnyMouse = mouse;
    }
}
