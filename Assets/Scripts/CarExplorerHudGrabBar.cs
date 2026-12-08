using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// The white capsule under the XR panel: a drag handle with no collider and no XRI interactable. It only reports
/// points (a ray's point at its grab distance, or a poke tip's foot on the panel's plane); the panel's placement
/// moves the panel.
/// </summary>
[DisallowMultipleComponent]
public sealed class CarExplorerHudGrabBar : CarExplorerHudControl, IInitializePotentialDragHandler, IBeginDragHandler,
    IDragHandler, IEndDragHandler
{
    /// <summary>Where and how a drag of the bar starts.</summary>
    public struct DragStart
    {
        public Vector3 Point;
        public bool Poke;
        public int PointerId;
        public CarExplorerHands Hand;
    }

    // Canvas units: the visible capsule (thicker while bright), raised a little within the larger hit area.
    private const float VisualWidth = 200f, VisualHeight = 16f, ActiveHeight = 20f, VisualRise = 4f;
    private const float HitWidth = 280f, HitHeight = 64f;

    public Image Visual;
    public RectTransform Hit;
    public Action<DragStart> DragBegan;
    public Action<Vector3> Dragged;
    /// <summary>Once per DragBegan, also on cancel and disable.</summary>
    public Action DragEnded;

    public bool Dragging { get; private set; }

    private bool activeLook;
    private float shownHeight = -1f;
    // The drag: the pointer kind, a ray's grab distance along its points, and the bar's plane when it began.
    private CarExplorerHudPointerKind dragKind;
    private float grabDistance;
    private Vector3 planePoint, planeNormal;

    public static CarExplorerHudGrabBar Create(string name, Transform parent)
    {
        RectTransform rect = CarExplorerHudStyle.Rect(name, parent);
        var bar = rect.gameObject.AddComponent<CarExplorerHudGrabBar>();
        // Transparent but drawn (not culled), so it always takes the pointer; the atlas sprite keeps the batch.
        Image hit = CarExplorerHudStyle.Image("Hit", rect, CarExplorerHudStyle.Rounded(2), CarExplorerHudStyle.Clear,
            true);
        hit.canvasRenderer.cullTransparentMesh = false;
        bar.Hit = hit.rectTransform;
        CarExplorerHudStyle.Stretch(bar.Hit);
        bar.Visual = CarExplorerHudStyle.Image("Bar", rect, CarExplorerHudStyle.Capsule(VisualHeight),
            CarExplorerHudStyle.GrabBar);
        RectTransform visual = bar.Visual.rectTransform;
        visual.anchorMin = visual.anchorMax = visual.pivot = new Vector2(0.5f, 0.5f);
        visual.anchoredPosition = new Vector2(0f, VisualRise);
        bar.ApplyMetrics(CarExplorerHudMetrics.Touch);
        return bar;
    }

    /// <summary>The bright look while hovered and while any drag of the panel runs (near grabs too).</summary>
    public void SetActiveLook(bool active)
    {
        if (activeLook == active) return;
        activeLook = active;
        ApplyState();
    }

    /// <summary>Ends a drag (DragEnded once); nothing without one.</summary>
    public void CancelDrag() => CancelPress();

    /// <summary>The bar's fixed sizes (XR units; the bar is shown only in XR). The panel places it.</summary>
    public void ApplyMetrics(in CarExplorerHudMetrics metrics)
    {
        var rect = (RectTransform)transform;
        rect.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, HitWidth);
        rect.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, HitHeight);
        shownHeight = -1f;
        ApplyState();
    }

    public void OnInitializePotentialDrag(PointerEventData eventData)
    {
        // The move starts at once.
        eventData.useDragThreshold = false;
    }

    public void OnBeginDrag(PointerEventData eventData) => Follow(eventData);

    public void OnDrag(PointerEventData eventData) => Follow(eventData);

    public void OnEndDrag(PointerEventData eventData)
    {
        if (IsPressed && eventData.pointerId == PressPointer.Id) CancelPress();
    }

    // The bar moves with the panel and may slip from under the pointer; the drag lasts until the release.
    protected override bool KeepsPressOnExit => true;

    protected override void OnPressBegan(PointerEventData eventData)
    {
        dragKind = PressPointer.Kind;
        planePoint = transform.position;
        planeNormal = transform.forward;
        Vector3 point = eventData.pointerPressRaycast.worldPosition;
        if (dragKind == CarExplorerHudPointerKind.Poke)
        {
            // The fingertip's foot on the bar's plane.
            if (CarExplorerHudPointer.TryGetPokeTip(eventData, out Vector3 tip)) point = OnPlane(tip);
        }
        else if (dragKind == CarExplorerHudPointerKind.Ray)
        {
            // The hit, and how far along the ray it is: the drag keeps that distance.
            grabDistance = CarExplorerHudPointer.GetRayDistance(eventData, point);
        }
        Dragging = true;
        DragBegan?.Invoke(new DragStart
        {
            Point = point,
            Poke = dragKind == CarExplorerHudPointerKind.Poke,
            PointerId = PressPointer.Id,
            Hand = PressPointer.Hand
        });
    }

    protected override void OnPressEnded(bool cancelled)
    {
        if (!Dragging) return;
        Dragging = false;
        DragEnded?.Invoke();
    }

    protected override void ApplyState()
    {
        if (Visual == null) return;
        bool bright = activeLook || IsPressed || IsHovered && Interactable;
        Visual.color = bright ? CarExplorerHudStyle.GrabBarActive : CarExplorerHudStyle.GrabBar;
        float height = bright ? ActiveHeight : VisualHeight;
        if (Mathf.Approximately(height, shownHeight)) return;
        shownHeight = height;
        Visual.sprite = CarExplorerHudStyle.Capsule(height);
        Visual.rectTransform.sizeDelta = new Vector2(VisualWidth, height);
    }

    private void Follow(PointerEventData eventData)
    {
        if (!Dragging || eventData.pointerId != PressPointer.Id) return;
        if (TryGetDragPoint(eventData, out Vector3 point)) Dragged?.Invoke(point);
    }

    // Ray: the point at the grab distance along the current ray; poke: the fingertip's foot on the plane the bar had
    // when the drag began; mouse (the editor's world-space preview): the cursor's ray on that plane.
    private bool TryGetDragPoint(PointerEventData eventData, out Vector3 point)
    {
        switch (dragKind)
        {
            case CarExplorerHudPointerKind.Ray:
                return CarExplorerHudPointer.TryGetPointAlongRay(eventData, grabDistance, out point);
            case CarExplorerHudPointerKind.Poke:
                if (CarExplorerHudPointer.TryGetPokeTip(eventData, out Vector3 tip))
                {
                    point = OnPlane(tip);
                    return true;
                }
                point = default;
                return false;
            default:
            {
                point = default;
                Camera camera = eventData.pressEventCamera;
                if (camera == null) return false;
                Ray ray = camera.ScreenPointToRay(eventData.position);
                var plane = new Plane(planeNormal, planePoint);
                if (!plane.Raycast(ray, out float enter)) return false;
                point = ray.GetPoint(enter);
                return true;
            }
        }
    }

    private Vector3 OnPlane(Vector3 world) => world - planeNormal * Vector3.Dot(world - planePoint, planeNormal);
}
