using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR.Interaction.Toolkit.UI;

/// <summary>What a pointer event on the HUD comes from.</summary>
public enum CarExplorerHudPointerKind { Mouse = 0, Ray = 1, Poke = 2, Gaze = 3 }

/// <summary>A pointer on the HUD as the controls see it: its event id, its kind and the hand it belongs to.</summary>
public readonly struct CarExplorerHudPointerInfo
{
    public readonly int Id;
    public readonly CarExplorerHudPointerKind Kind;
    public readonly CarExplorerHands Hand;

    public CarExplorerHudPointerInfo(int id, CarExplorerHudPointerKind kind, CarExplorerHands hand)
    {
        Id = id;
        Kind = kind;
        Hand = hand;
    }

    /// <summary>True for XR rays and pokes (tracked device events).</summary>
    public bool Tracked => Kind == CarExplorerHudPointerKind.Ray || Kind == CarExplorerHudPointerKind.Poke;
}

/// <summary>
/// The HUD's pointer helpers: what a pointer event comes from, where it is in a control's rect, and the presses that
/// tell the explorer which hands are busy on the HUD (CarExplorerModels.HudHands).
/// </summary>
public static class CarExplorerHudPointer
{
    // Presses held on the HUD right now: pointer ids and their hands (mouse presses are never kept). Two hands with a
    // ray and a poke each, plus the near grabs of the bar, fit with room to spare.
    private const int PressCapacity = 16;
    private static readonly int[] pressIds = new int[PressCapacity];
    private static readonly CarExplorerHands[] pressHands = new CarExplorerHands[PressCapacity];
    private static int pressCount;

    // A rect's plane holds a hit that lies within this many local units of it (the panel's graphics are coplanar).
    private const float PlaneTolerance = 2f;

    /// <summary>What a pointer event comes from. No allocation.</summary>
    public static CarExplorerHudPointerInfo Classify(PointerEventData eventData)
    {
        if (eventData == null)
            return new CarExplorerHudPointerInfo(0, CarExplorerHudPointerKind.Mouse, CarExplorerHands.None);
        if (!(eventData is TrackedDeviceEventData tracked))
            return new CarExplorerHudPointerInfo(eventData.pointerId, CarExplorerHudPointerKind.Mouse,
                CarExplorerHands.None);
        IUIInteractor interactor = tracked.interactor;
        CarExplorerHudPointerKind kind = interactor is XRGazeInteractor ? CarExplorerHudPointerKind.Gaze
            : interactor is XRPokeInteractor ? CarExplorerHudPointerKind.Poke
            : CarExplorerHudPointerKind.Ray;
        CarExplorerHands hand = interactor is IXRInteractor xrInteractor
            ? ToHands(xrInteractor.handedness) : CarExplorerHands.None;
        return new CarExplorerHudPointerInfo(eventData.pointerId, kind, hand);
    }

    // The hand flag of an XRI handedness (None for anything but left and right).
    internal static CarExplorerHands ToHands(InteractorHandedness handedness)
    {
        switch (handedness)
        {
            case InteractorHandedness.Left: return CarExplorerHands.Left;
            case InteractorHandedness.Right: return CarExplorerHands.Right;
            default: return CarExplorerHands.None;
        }
    }

    /// <summary>
    /// The pointer in the rect's local space: tracked pointers from their raycast world position, else the
    /// intersection of their ray polyline (or the poke tip's foot) with the rect's plane; the mouse through
    /// ScreenPointToLocalPointInRectangle with pressEventCamera. False keeps the last value.
    /// </summary>
    public static bool TryGetLocalPoint(PointerEventData eventData, RectTransform rect, out Vector2 local)
    {
        local = default;
        if (eventData == null || rect == null)
            return false;
        if (!(eventData is TrackedDeviceEventData tracked))
            return RectTransformUtility.ScreenPointToLocalPointInRectangle(rect, eventData.position,
                eventData.pressEventCamera, out local);

        // The hit on the panel, when the pointer is still on it: every graphic of the panel lies in the rect's plane.
        RaycastResult hit = tracked.pointerCurrentRaycast;
        if (hit.isValid && hit.gameObject != null)
        {
            Vector3 onRect = rect.InverseTransformPoint(hit.worldPosition);
            if (Mathf.Abs(onRect.z) <= PlaneTolerance)
            {
                local = onRect;
                return true;
            }
        }

        // Off the panel (or on another canvas behind it): where the pointer crosses the rect's plane.
        List<Vector3> points = tracked.rayPoints;
        if (points == null || points.Count == 0)
            return false;
        Plane plane = new Plane(rect.forward, rect.position);
        Vector3 world;
        if (tracked.interactor is XRPokeInteractor)
            world = plane.ClosestPointOnPlane(points[0]);
        else if (!TryCutPolyline(points, plane, out world))
            return false;
        local = rect.InverseTransformPoint(world);
        return true;
    }

    /// <summary>
    /// Tracked rays: the point at `distance` along the current rayPoints polyline (past its end, along its last
    /// segment). False for other pointers.
    /// </summary>
    public static bool TryGetPointAlongRay(PointerEventData eventData, float distance, out Vector3 world)
    {
        world = default;
        if (!TryGetRayPoints(eventData, out List<Vector3> points))
            return false;
        float left = Mathf.Max(0f, distance);
        for (int i = 1; i < points.Count; i++)
        {
            Vector3 from = points[i - 1];
            Vector3 segment = points[i] - from;
            float length = segment.magnitude;
            if (length < 1e-6f)
                continue;
            if (left <= length || i == points.Count - 1)
            {
                world = from + segment * (left / length);
                return true;
            }
            left -= length;
        }
        return false;
    }

    /// <summary>Tracked rays: the distance along rayPoints from its first point to `world` (the hit).</summary>
    public static float GetRayDistance(PointerEventData eventData, Vector3 world)
    {
        if (!TryGetRayPoints(eventData, out List<Vector3> points))
            return 0f;
        // The segment that passes nearest to the point holds it; the distance runs along the polyline up to there.
        float travelled = 0f;
        float best = float.PositiveInfinity;
        float bestDistance = 0f;
        for (int i = 1; i < points.Count; i++)
        {
            Vector3 from = points[i - 1];
            Vector3 segment = points[i] - from;
            float length = segment.magnitude;
            if (length < 1e-6f)
                continue;
            float along = Mathf.Clamp(Vector3.Dot(world - from, segment) / length, 0f, length);
            float offset = (from + segment * (along / length) - world).sqrMagnitude;
            if (offset < best)
            {
                best = offset;
                bestDistance = travelled + along;
            }
            travelled += length;
        }
        return bestDistance;
    }

    /// <summary>Poke pointers: the fingertip (rayPoints[0]).</summary>
    public static bool TryGetPokeTip(PointerEventData eventData, out Vector3 world)
    {
        world = default;
        if (!(eventData is TrackedDeviceEventData tracked) || !(tracked.interactor is XRPokeInteractor))
            return false;
        List<Vector3> points = tracked.rayPoints;
        if (points == null || points.Count == 0)
            return false;
        world = points[0];
        return true;
    }

    /// <summary>
    /// A HUD press by this pointer started (true) or ended (false); updates CarExplorerModels.HudHands at once. Hand
    /// None (mouse) is ignored. Near grabs of the bar use ids -100 - grabber.
    /// </summary>
    public static void NotePress(int pointerId, CarExplorerHands hand, bool pressed)
    {
        int index = -1;
        for (int i = 0; i < pressCount; i++)
            if (pressIds[i] == pointerId)
            {
                index = i;
                break;
            }
        if (pressed && hand != CarExplorerHands.None)
        {
            if (index < 0)
            {
                if (pressCount == PressCapacity)
                    return;
                index = pressCount++;
                pressIds[index] = pointerId;
            }
            pressHands[index] = hand;
        }
        else if (index >= 0)
        {
            pressCount--;
            pressIds[index] = pressIds[pressCount];
            pressHands[index] = pressHands[pressCount];
        }
        else
            return;
        CarExplorerHands hands = CarExplorerHands.None;
        for (int i = 0; i < pressCount; i++)
            hands |= pressHands[i];
        CarExplorerModels.HudHands = hands;
    }

    /// <summary>Forgets every press and sets HudHands to None (unbind, mode switch, destroy).</summary>
    public static void ClearPresses()
    {
        pressCount = 0;
        CarExplorerModels.HudHands = CarExplorerHands.None;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics() => ClearPresses();

    // The ray polyline of a tracked ray pointer (not a poke, not the mouse), with at least one segment.
    private static bool TryGetRayPoints(PointerEventData eventData, out List<Vector3> points)
    {
        points = null;
        if (!(eventData is TrackedDeviceEventData tracked) || tracked.interactor is XRPokeInteractor)
            return false;
        points = tracked.rayPoints;
        return points != null && points.Count >= 2;
    }

    // Where the polyline first crosses the plane.
    private static bool TryCutPolyline(List<Vector3> points, Plane plane, out Vector3 world)
    {
        world = default;
        for (int i = 1; i < points.Count; i++)
        {
            Vector3 from = points[i - 1];
            Vector3 segment = points[i] - from;
            float length = segment.magnitude;
            if (length < 1e-6f)
                continue;
            Ray ray = new Ray(from, segment / length);
            if (plane.Raycast(ray, out float enter) && enter <= length)
            {
                world = ray.GetPoint(enter);
                return true;
            }
        }
        return false;
    }
}
