using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// A thin scrollbar for a ScrollRect of the panel (the tree, a long description): a wide hit strip with a narrow
/// visible thumb, dragged with no threshold. A press on the thumb drags it from where it was taken; a press elsewhere
/// on the strip brings the thumb's centre under the pointer first. The scroll wheel over the strip scrolls the list.
/// </summary>
[DisallowMultipleComponent]
public sealed class CarExplorerHudScrollbar : CarExplorerHudControl, IInitializePotentialDragHandler,
    IBeginDragHandler, IDragHandler, IEndDragHandler, IScrollHandler
{
    private static readonly Color TrackColor = new Color(1f, 1f, 1f, 0.06f);
    private static readonly Color ThumbIdle = new Color(1f, 1f, 1f, 0.3f);
    private static readonly Color ThumbHover = new Color(1f, 1f, 1f, 0.45f);
    private static readonly Color ThumbPressed = new Color(1f, 1f, 1f, 0.6f);

    private ScrollRect scroll;
    private UnityAction<Vector2> onScrolled;
    private Image track, thumb;
    private float visibleWidth = 6f;
    private bool scrollable;
    // The thumb, in strip units from the strip's top.
    private float thumbTop, thumbLength, travel;
    private bool dragging;
    private float grabOffset;

    public static CarExplorerHudScrollbar Create(string name, Transform parent, ScrollRect scroll)
    {
        RectTransform rect = CarExplorerHudStyle.Rect(name, parent);
        var bar = rect.gameObject.AddComponent<CarExplorerHudScrollbar>();
        // Transparent but drawn (not culled), so it always takes the pointer; the atlas sprite keeps the batch.
        Image hit = CarExplorerHudStyle.Image("Hit", rect, CarExplorerHudStyle.Rounded(2), CarExplorerHudStyle.Clear,
            true);
        hit.canvasRenderer.cullTransparentMesh = false;
        CarExplorerHudStyle.Stretch(hit.rectTransform);
        bar.track = CarExplorerHudStyle.Image("Track", rect, CarExplorerHudStyle.Capsule(6f), TrackColor);
        RectTransform trackRect = bar.track.rectTransform;
        trackRect.anchorMin = new Vector2(0.5f, 0f);
        trackRect.anchorMax = new Vector2(0.5f, 1f);
        trackRect.pivot = new Vector2(0.5f, 0.5f);
        bar.thumb = CarExplorerHudStyle.Image("Thumb", rect, CarExplorerHudStyle.Capsule(6f), ThumbIdle);
        RectTransform thumbRect = bar.thumb.rectTransform;
        thumbRect.anchorMin = thumbRect.anchorMax = thumbRect.pivot = new Vector2(0.5f, 1f);
        bar.scroll = scroll;
        if (scroll != null)
        {
            bar.onScrolled = bar.OnScrolled;
            scroll.onValueChanged.AddListener(bar.onScrolled);
        }
        bar.ApplyMetrics(CarExplorerHudMetrics.Pointer);
        return bar;
    }

    /// <summary>
    /// The thumb from the ScrollRect. Create already calls it from the ScrollRect's onValueChanged; call it after
    /// the list's size changes too. Hidden when everything fits.
    /// </summary>
    public void Refresh()
    {
        if (scroll == null || scroll.content == null || thumb == null) return;
        RectTransform viewport = scroll.viewport != null ? scroll.viewport : (RectTransform)scroll.transform;
        float view = viewport.rect.height, content = scroll.content.rect.height;
        float length = ((RectTransform)transform).rect.height;
        scrollable = content > view + 0.5f && length > 0f;
        if (thumb.enabled != scrollable) thumb.enabled = scrollable;
        if (track != null && track.enabled != scrollable) track.enabled = scrollable;
        if (!scrollable) return;

        float minimum = Mathf.Min(length, Mathf.Max(24f, visibleWidth * 3f));
        thumbLength = Mathf.Clamp(length * view / content, minimum, length);
        travel = length - thumbLength;
        thumbTop = travel * (1f - Mathf.Clamp01(scroll.verticalNormalizedPosition));
        RectTransform thumbRect = thumb.rectTransform;
        var position = new Vector2(0f, -thumbTop);
        var size = new Vector2(visibleWidth, thumbLength);
        if (thumbRect.anchoredPosition != position) thumbRect.anchoredPosition = position;
        if (thumbRect.sizeDelta != size) thumbRect.sizeDelta = size;
    }

    /// <summary>The visible width from the metrics; the strip's own width is the hit width.</summary>
    public void ApplyMetrics(in CarExplorerHudMetrics metrics)
    {
        visibleWidth = metrics.ScrollbarVisible;
        ((RectTransform)transform).SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, metrics.ScrollbarHit);
        Sprite capsule = CarExplorerHudStyle.Capsule(visibleWidth);
        if (track != null)
        {
            track.sprite = capsule;
            track.rectTransform.sizeDelta = new Vector2(visibleWidth, 0f);
        }
        if (thumb != null) thumb.sprite = capsule;
        Refresh();
        ApplyState();
    }

    public void OnInitializePotentialDrag(PointerEventData eventData)
    {
        eventData.useDragThreshold = false;
    }

    public void OnBeginDrag(PointerEventData eventData) => Follow(eventData);

    public void OnDrag(PointerEventData eventData) => Follow(eventData);

    public void OnEndDrag(PointerEventData eventData)
    {
        if (IsPressed && eventData.pointerId == PressPointer.Id) CancelPress();
    }

    public void OnScroll(PointerEventData eventData)
    {
        if (scroll != null) scroll.OnScroll(eventData);
    }

    protected override bool KeepsPressOnExit => true;

    protected override void OnPressBegan(PointerEventData eventData)
    {
        dragging = false;
        if (scroll == null) return;
        scroll.StopMovement();
        Refresh();
        if (!scrollable || !TryGetDepth(eventData, out float depth)) return;
        grabOffset = depth >= thumbTop && depth <= thumbTop + thumbLength ? depth - thumbTop : thumbLength * 0.5f;
        dragging = true;
        ScrollTo(depth - grabOffset);
    }

    protected override void OnPressEnded(bool cancelled) => dragging = false;

    protected override void ApplyState()
    {
        if (thumb == null) return;
        bool live = Interactable;
        thumb.color = live && (IsPressed || dragging) ? ThumbPressed : live && IsHovered ? ThumbHover : ThumbIdle;
    }

    private void OnDestroy()
    {
        if (scroll != null && onScrolled != null) scroll.onValueChanged.RemoveListener(onScrolled);
    }

    private void OnScrolled(Vector2 position) => Refresh();

    private void Follow(PointerEventData eventData)
    {
        if (!dragging || !IsPressed || eventData.pointerId != PressPointer.Id) return;
        if (TryGetDepth(eventData, out float depth)) ScrollTo(depth - grabOffset);
    }

    // The pointer's distance below the strip's top, in strip units.
    private bool TryGetDepth(PointerEventData eventData, out float depth)
    {
        var rect = (RectTransform)transform;
        if (!CarExplorerHudPointer.TryGetLocalPoint(eventData, rect, out Vector2 local))
        {
            depth = 0f;
            return false;
        }
        depth = rect.rect.yMax - local.y;
        return true;
    }

    private void ScrollTo(float top)
    {
        if (scroll == null) return;
        float position = travel > 0f ? 1f - Mathf.Clamp01(top / travel) : 1f;
        if (!Mathf.Approximately(scroll.verticalNormalizedPosition, position))
            scroll.verticalNormalizedPosition = position;
        Refresh();
    }
}
