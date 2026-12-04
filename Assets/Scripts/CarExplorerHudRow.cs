using System;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// One pooled row of the panel's structure tree. The tree binds it to a node as the list scrolls. The row's
/// background is its only raycast target; the chevron, bullet, name, count, status dot, dropped marker and open icon
/// are drawn on it without taking hits, and the press position tells the three zones apart: the chevron (expand or
/// collapse), the open icon (take the node out or apart) and the name (select). A press stays a press until the
/// pointer has moved DragSlop units over the list; then the row gives up its click and hands the gesture to the
/// list's ScrollRect, so a jittery pinch still selects and a deliberate drag still scrolls. The scroll wheel and the
/// thumbstick go to the ScrollRect at once.
/// </summary>
[DisallowMultipleComponent]
public sealed class CarExplorerHudRow : CarExplorerHudControl, IInitializePotentialDragHandler, IBeginDragHandler,
    IDragHandler, IEndDragHandler, IScrollHandler
{
    /// <summary>The part of the row a press falls on.</summary>
    public enum Zone { Name, Chevron, Open }

    private const float RowHeightDefault = 32f;

    public RectTransform Rect;
    public Image Background, AccentBar, Chevron, Bullet, StatusDot, DroppedMark, OpenIcon;
    public TextMeshProUGUI Name, Count;

    /// <summary>The bound node, or null while the row is unused.</summary>
    public CarStructureNode Node;
    /// <summary>The list the row's drags, scroll wheel and thumbstick go to.</summary>
    public ScrollRect Scroll;
    /// <summary>Zone edges in row units: the chevron from Indent, the open icon at the right edge.</summary>
    public float Indent, ChevronWidth, OpenWidth, DragSlop;
    public bool HasChevron, HasOpen;
    /// <summary>The zone of the current (or last) press.</summary>
    public Zone PressedZone { get; private set; }
    /// <summary>A press on the row ended in a click (never after the row handed its gesture to the list).</summary>
    public Action<CarExplorerHudRow, Zone> ZoneClicked;
    /// <summary>A pointer came over the row (true) or left it (false); gaze pointers are not reported.</summary>
    public Action<CarExplorerHudRow, CarExplorerHudPointerInfo, bool> PointerHover;

    // What the row's texts were last set for, so rebinding while scrolling only touches rows that changed.
    public CarStructureNode TextNode;
    public bool TextUzbek;
    public float TextWidth = -1f;
    public int TextDepth = -1;

    // The gesture of the current press: where it started over the list, whether the row gave it to the list (and
    // its click with it), and whether the rest of it is ignored (a cancel, or presses blocked when it began).
    private Vector2 dragStart;
    private bool dragStartKnown;
    private bool forwarding;
    private bool handedOff;
    private bool dragIgnored;
    private PointerEventData dragEvent;

    /// <summary>True while the row's gesture is scrolling the list.</summary>
    public bool ScrollDragging => forwarding;

    /// <summary>A row with its background, marks and texts; the tree sizes it (ApplyMetrics) and binds it.</summary>
    public static CarExplorerHudRow Create(string name, Transform parent)
    {
        RectTransform rect = CarExplorerHudStyle.Rect(name, parent);
        rect.anchorMin = new Vector2(0f, 1f);
        rect.anchorMax = new Vector2(1f, 1f);
        rect.pivot = new Vector2(0.5f, 1f);
        rect.sizeDelta = new Vector2(0f, RowHeightDefault);
        var row = rect.gameObject.AddComponent<CarExplorerHudRow>();
        row.Rect = rect;

        // The only raycast target; it never moves or scales while pressed.
        row.Background = CarExplorerHudStyle.Image("Fill", rect, CarExplorerHudStyle.Rounded(6),
            CarExplorerHudStyle.Clear, true);
        CarExplorerHudStyle.Stretch(row.Background.rectTransform);

        row.AccentBar = CarExplorerHudStyle.Image("Accent", rect, CarExplorerHudStyle.Rounded(2),
            CarExplorerHudStyle.Blue);
        SetAnchor(row.AccentBar.rectTransform, 0f);
        row.AccentBar.enabled = false;

        row.Chevron = CarExplorerHudStyle.Image("Chevron", rect, CarExplorerHudStyle.Icon("chevron"),
            CarExplorerHudStyle.TextTertiaryGlass);
        row.Chevron.preserveAspect = true;
        // Turned about its own centre: right while the node is folded, down while it is expanded.
        RectTransform chevron = row.Chevron.rectTransform;
        chevron.anchorMin = chevron.anchorMax = new Vector2(0f, 0.5f);
        chevron.pivot = new Vector2(0.5f, 0.5f);

        row.Bullet = CarExplorerHudStyle.Image("Leaf", rect, CarExplorerHudStyle.Icon("square"),
            CarExplorerHudStyle.TextTertiaryGlass);
        RectTransform bullet = row.Bullet.rectTransform;
        bullet.anchorMin = bullet.anchorMax = new Vector2(0f, 0.5f);
        bullet.pivot = new Vector2(0.5f, 0.5f);

        row.Name = CarExplorerHudStyle.Text("Name", rect, CarExplorerHudStyle.RowSize, CarExplorerHudStyle.TextPrimary,
            FontStyles.Normal, TextAlignmentOptions.MidlineLeft);
        RectTransform nameRect = row.Name.rectTransform;
        nameRect.anchorMin = new Vector2(0f, 0f);
        nameRect.anchorMax = new Vector2(1f, 1f);
        nameRect.pivot = new Vector2(0f, 0.5f);

        row.Count = CarExplorerHudStyle.Text("Count", rect, CarExplorerHudStyle.CaptionSize,
            CarExplorerHudStyle.TextTertiaryGlass, FontStyles.Normal, TextAlignmentOptions.MidlineRight);
        SetAnchor(row.Count.rectTransform, 1f);

        row.StatusDot = CarExplorerHudStyle.Image("Out", rect, CarExplorerHudStyle.Icon("dot"),
            CarExplorerHudStyle.BlueDot);
        SetAnchor(row.StatusDot.rectTransform, 1f);
        row.StatusDot.enabled = false;

        row.DroppedMark = CarExplorerHudStyle.Image("Dropped", rect, CarExplorerHudStyle.Rounded(6, 1f),
            CarExplorerHudStyle.BlueDot);
        SetAnchor(row.DroppedMark.rectTransform, 1f);
        row.DroppedMark.enabled = false;

        row.OpenIcon = CarExplorerHudStyle.Image("Open", rect, CarExplorerHudStyle.Icon("explode"),
            CarExplorerHudStyle.BlueText);
        row.OpenIcon.preserveAspect = true;
        RectTransform open = row.OpenIcon.rectTransform;
        open.anchorMin = open.anchorMax = new Vector2(1f, 0.5f);
        open.pivot = new Vector2(0.5f, 0.5f);
        row.OpenIcon.enabled = false;

        row.ApplyMetrics(CarExplorerHudMetrics.Pointer);
        return row;
    }

    // Anchored at the vertical middle of the left (0) or right (1) edge, pivot on that edge.
    private static void SetAnchor(RectTransform rect, float side)
    {
        rect.anchorMin = rect.anchorMax = new Vector2(side, 0.5f);
        rect.pivot = new Vector2(side, 0.5f);
    }

    /// <summary>
    /// Height, zone widths, drag slop, type sizes and mark sizes for the panel's metrics. The tree places what
    /// depends on the node's depth when it binds the row.
    /// </summary>
    public void ApplyMetrics(in CarExplorerHudMetrics metrics)
    {
        bool xr = metrics.Xr;
        float height = metrics.RowHeight;
        // As wide as the list (the row stretches across it), as high as the metrics say.
        Rect.sizeDelta = new Vector2(0f, height);
        ChevronWidth = metrics.RowChevron;
        OpenWidth = metrics.RowOpen;
        DragSlop = metrics.RowDragSlop;

        Background.sprite = CarExplorerHudStyle.Rounded(metrics.RowRadius);
        // Rows touch in the list; a thin seam keeps two selected or hovered rows apart.
        float seam = xr ? 2f : 1f;
        CarExplorerHudStyle.Stretch(Background.rectTransform, 0f, 0f, seam, seam);

        RectTransform bar = AccentBar.rectTransform;
        bar.sizeDelta = new Vector2(4f, Mathf.Round(height * 0.5f));
        bar.anchoredPosition = new Vector2(xr ? 4f : 3f, 0f);

        float chevron = xr ? 24f : 18f;
        Chevron.rectTransform.sizeDelta = new Vector2(chevron, chevron);
        float bullet = xr ? 12f : 10f;
        Bullet.rectTransform.sizeDelta = new Vector2(bullet, bullet);

        Name.fontSize = metrics.RowNameSize;
        Count.fontSize = metrics.RowCountSize;
        Count.rectTransform.sizeDelta = new Vector2(Count.rectTransform.sizeDelta.x, height);

        float dot = xr ? 14f : 10f;
        StatusDot.rectTransform.sizeDelta = new Vector2(dot, dot);
        // A ring the size of the atlas sprite, so its round ends stay round.
        DroppedMark.sprite = CarExplorerHudStyle.Rounded(xr ? 10 : 6, xr ? 1.5f : 1f);
        float ring = xr ? 20f : 12f;
        DroppedMark.rectTransform.sizeDelta = new Vector2(ring, ring);

        float open = xr ? 28f : 18f;
        OpenIcon.rectTransform.sizeDelta = new Vector2(open, open);
        OpenIcon.rectTransform.anchoredPosition = new Vector2(-OpenWidth * 0.5f, 0f);
        TextDepth = -1;
        TextWidth = -1f;
    }

    // ------------------------------------------------------------------ hover, per pointer

    // The control's hover set (gaze excluded) tells the tree which node each pointer is over; on disable it reports
    // every pointer as gone, so a row scrolled away or reused stops hovering its old node.
    protected override void OnPointerHoverChanged(CarExplorerHudPointerInfo pointer, bool hovered)
    {
        base.OnPointerHoverChanged(pointer, hovered);
        PointerHover?.Invoke(this, pointer, hovered);
    }

    // ------------------------------------------------------------------ press and zones

    protected override void OnPressBegan(PointerEventData eventData)
    {
        PressedZone = ResolveZone(eventData);
        // A list still gliding from a flick stops, so the row does not move under the finger.
        if (Scroll != null) Scroll.StopMovement();
    }

    protected override void OnClick(PointerEventData eventData)
    {
        if (handedOff) return;
        ZoneClicked?.Invoke(this, PressedZone);
    }

    // The zone under the press, from its x across the row.
    private Zone ResolveZone(PointerEventData eventData)
    {
        if (!TryGetPoint(eventData, Rect, out Vector2 local)) return Zone.Name;
        Rect rect = Rect.rect;
        float x = local.x - rect.xMin;
        if (HasOpen && x >= rect.width - OpenWidth) return Zone.Open;
        if (HasChevron && x >= Indent && x < Indent + ChevronWidth) return Zone.Chevron;
        return Zone.Name;
    }

    // The pointer in the rect's local space: the HUD's reading of tracked pointers, else the screen position.
    private static bool TryGetPoint(PointerEventData eventData, RectTransform rect, out Vector2 local)
    {
        if (CarExplorerHudPointer.TryGetLocalPoint(eventData, rect, out local)) return true;
        return RectTransformUtility.ScreenPointToLocalPointInRectangle(rect, eventData.position,
            eventData.pressEventCamera, out local);
    }

    // ------------------------------------------------------------------ drag hand-off and scrolling

    public void OnInitializePotentialDrag(PointerEventData eventData)
    {
        // No threshold: the row measures the slop itself, in list units, so a press never turns into a drag early.
        eventData.useDragThreshold = false;
        forwarding = false;
        handedOff = false;
        dragEvent = null;
        // One drag at a time on the panel: a gesture that starts while another runs never scrolls.
        dragIgnored = Scroll == null || PressesBlocked;
        dragStartKnown = !dragIgnored && TryGetListPoint(eventData, out dragStart);
        if (Scroll != null) Scroll.StopMovement();
    }

    public void OnBeginDrag(PointerEventData eventData)
    {
        // The hand-off waits for the slop (OnDrag).
    }

    public void OnDrag(PointerEventData eventData)
    {
        if (dragIgnored || Scroll == null) return;
        if (!forwarding)
        {
            if (!TryGetListPoint(eventData, out Vector2 point)) return;
            if (!dragStartKnown)
            {
                dragStart = point;
                dragStartKnown = true;
                return;
            }
            if ((point - dragStart).sqrMagnitude < DragSlop * DragSlop) return;
            // Past the slop: no click for this press, and the list scrolls from here on (without a jump). The row
            // keeps holding the pointer for the scroll (a pointer that goes away ends it, OnPointerLost).
            forwarding = true;
            handedOff = true;
            if (IsPressed) CancelPress();
            HoldPointer(eventData);
            Scroll.OnBeginDrag(eventData);
        }
        dragEvent = eventData;
        Scroll.OnDrag(eventData);
    }

    public void OnEndDrag(PointerEventData eventData)
    {
        if (!forwarding) return;
        forwarding = false;
        dragEvent = null;
        if (Scroll != null) Scroll.OnEndDrag(eventData);
    }

    public void OnScroll(PointerEventData eventData)
    {
        if (Scroll != null) Scroll.OnScroll(eventData);
    }

    // The scroll the row handed to the list holds the pointer too, after the press has ended.
    protected override bool HoldsPointer => IsPressed || forwarding;

    protected override void OnPointerLost() => CancelDrag();

    /// <summary>Ends the row's gesture: the press without a click, and a scroll it handed to the list.</summary>
    public void CancelDrag()
    {
        if (IsPressed) CancelPress();
        dragIgnored = true;
        handedOff = true;
        StopForwarding();
    }

    private void StopForwarding()
    {
        if (!forwarding) return;
        forwarding = false;
        PointerEventData last = dragEvent;
        dragEvent = null;
        if (Scroll != null && last != null) Scroll.OnEndDrag(last);
    }

    // The pointer over the list's viewport, in its units (the slop is measured there, not on the moving row).
    private bool TryGetListPoint(PointerEventData eventData, out Vector2 local)
    {
        RectTransform list = Scroll.viewport != null ? Scroll.viewport : (RectTransform)Scroll.transform;
        return TryGetPoint(eventData, list, out local);
    }

    // ------------------------------------------------------------------ look and lifetime

    // Background and selection bar from the control's state; the tree sets the content (name colour, marks).
    protected override void ApplyState()
    {
        if (Background == null) return;
        Color fill;
        if (Selected)
        {
            Color selected = CarExplorerHudStyle.RowSelected;
            selected.a = IsPressed ? 0.46f : IsHovered ? 0.38f : selected.a;
            fill = selected;
        }
        else
        {
            fill = IsPressed ? CarExplorerHudStyle.ControlPressed
                : IsHovered ? CarExplorerHudStyle.RowHover
                : CarExplorerHudStyle.Clear;
        }
        if (Background.color != fill) Background.color = fill;
        if (AccentBar != null && AccentBar.enabled != Selected) AccentBar.enabled = Selected;
    }

    protected override void OnDisable()
    {
        base.OnDisable();
        StopForwarding();
        dragIgnored = true;
    }
}
