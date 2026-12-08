using System;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// A slider of the panel's Adjust tab (Expand, Rotate): a label and its value, a capsule track with a fill, dragged
/// with no threshold. The value follows the pointer, quantised and snapped to detents; DragBegan, ValueChanging and
/// DragEnded tell the page about the gesture, which drives the model. The fill shows Value, which only SetValue
/// changes (the page writes the model's read-back), never the finger directly.
/// </summary>
[DisallowMultipleComponent]
public sealed class CarExplorerHudSlider : CarExplorerHudControl, IInitializePotentialDragHandler, IBeginDragHandler,
    IDragHandler, IEndDragHandler
{
    // At the minimum the fill is a short stub this many track thicknesses long; its rounded end is the handle.
    private const float StubLengths = 1.7f;
    private const float ValueGap = 8f;
    // XR pointers: a move back against the last change of less than DeadbandUnits (2 mm on the XR panel) is tracking
    // jitter and changes nothing; on the release, a value the finger reached in the last RollbackSeconds is taken back
    // (the fingers opening move the hit), as the pre-aim does for taps. HistoryLength values cover that time.
    private const float DeadbandUnits = 4f;
    private const float RollbackSeconds = 0.1f;
    private const int HistoryLength = 16;

    // The centre tick (Rotate's 0): light on the bare track, dark where the fill covers it.
    private static readonly Color TickOnTrack = new Color(1f, 1f, 1f, 0.5f);

    /// <summary>Expand: 0, 1, 0.01, 100; Rotate: -180, 180, 1, 1.</summary>
    public float Min, Max = 1f, Quantum = 0.01f, DisplayScale = 100f;
    /// <summary>"{0}%" (Expand) or "{0}" with U+00B0, the degree sign (Rotate).</summary>
    public string ValueFormat = "{0}%";
    /// <summary>
    /// The label column's width in canvas units for a slider beside other controls (the Engineer tab's Cut at);
    /// 0 or less takes the metrics' SliderLabelWidth. Applied by ApplyMetrics.
    /// </summary>
    public float LabelWidth;
    public TextMeshProUGUI Label, ValueText;
    public Image Track, Fill, Tick;

    /// <summary>Shown by the fill and the value text.</summary>
    public float Value { get; private set; }
    /// <summary>The finger's quantised value while dragging.</summary>
    public float DragValue { get; private set; }
    public bool Dragging { get; private set; }

    public Action DragBegan;
    public Action<float> ValueChanging;
    public Action DragEnded;

    private Image hit;
    private float[] detentValues, detentRanges;
    // Geometry from the metrics.
    private float thickness = 14f;
    private float dragGrowth = 2f;
    private float grabSlop = 8f;
    private float labelColumn = 136f;
    private float tickSize = 4f;
    private float shownThickness = -1f;
    // The gesture: the pointer's offset from the handle when the press grabbed it, and the last value sent, with the
    // track x it was sent at and the way the pointer was moving then (-1, 1; 0 before the first move).
    private float grabOffset;
    private int sentStep;
    private float sentX;
    private float sentDirection;
    // The values sent during the gesture and when (a ring, oldest first from historyStart), for the release.
    private readonly float[] historyTime = new float[HistoryLength];
    private readonly float[] historyValue = new float[HistoryLength];
    private int historyStart;
    private int historyCount;
    // What the value text and the label show, so they are rebuilt only on a change.
    private int shownNumber = int.MinValue;
    private string shownFormat;
    private string labelText;
    private float labelWidth;

    public static CarExplorerHudSlider Create(string name, Transform parent, bool centreTick)
    {
        RectTransform rect = CarExplorerHudStyle.Rect(name, parent);
        var slider = rect.gameObject.AddComponent<CarExplorerHudSlider>();
        // The hit strip: from just left of the track to the row's right end, the row's full height. Transparent but
        // drawn (not culled), so it always takes the pointer; its atlas sprite keeps it in the panel's batch.
        slider.hit = CarExplorerHudStyle.Image("Hit", rect, CarExplorerHudStyle.Rounded(2), CarExplorerHudStyle.Clear,
            true);
        slider.hit.canvasRenderer.cullTransparentMesh = false;
        RectTransform hitRect = slider.hit.rectTransform;
        hitRect.anchorMin = Vector2.zero;
        hitRect.anchorMax = Vector2.one;
        hitRect.pivot = new Vector2(0.5f, 0.5f);

        slider.Label = CarExplorerHudStyle.Text("Label", rect, 15f, CarExplorerHudStyle.TextPrimary,
            FontStyles.Normal, TextAlignmentOptions.MidlineLeft);
        SetColumn(slider.Label.rectTransform, 0f, 136f);
        slider.ValueText = CarExplorerHudStyle.Text("Value", rect, 15f, CarExplorerHudStyle.TextSecondaryGlass,
            FontStyles.Normal, TextAlignmentOptions.MidlineLeft);
        SetColumn(slider.ValueText.rectTransform, 0f, 64f);

        slider.Track = CarExplorerHudStyle.Image("Track", rect, CarExplorerHudStyle.Capsule(14f),
            CarExplorerHudStyle.TrackFill);
        RectTransform trackRect = slider.Track.rectTransform;
        trackRect.anchorMin = new Vector2(0f, 0.5f);
        trackRect.anchorMax = new Vector2(1f, 0.5f);
        trackRect.pivot = new Vector2(0.5f, 0.5f);
        slider.Fill = CarExplorerHudStyle.Image("Fill", trackRect, CarExplorerHudStyle.Capsule(14f),
            CarExplorerHudStyle.SliderFill);
        RectTransform fillRect = slider.Fill.rectTransform;
        fillRect.anchorMin = new Vector2(0f, 0f);
        fillRect.anchorMax = new Vector2(0f, 1f);
        fillRect.pivot = new Vector2(0f, 0.5f);
        fillRect.anchoredPosition = Vector2.zero;
        if (centreTick)
        {
            slider.Tick = CarExplorerHudStyle.Image("Tick", trackRect, CarExplorerHudStyle.Rounded(2), TickOnTrack);
            RectTransform tickRect = slider.Tick.rectTransform;
            tickRect.anchorMin = tickRect.anchorMax = new Vector2(0f, 0.5f);
            tickRect.pivot = new Vector2(0.5f, 0.5f);
        }
        slider.ApplyMetrics(CarExplorerHudMetrics.Pointer);
        return slider;
    }

    /// <summary>Values the drag snaps to, and how near each one snaps (arrays kept, not copied).</summary>
    public void SetDetents(float[] values, float[] ranges)
    {
        detentValues = values;
        detentRanges = ranges;
    }

    /// <summary>Display only, no events.</summary>
    public void SetValue(float value)
    {
        value = Mathf.Clamp(value, Mathf.Min(Min, Max), Mathf.Max(Min, Max));
        if (value != Value)
        {
            Value = value;
            LayoutFill();
        }
        UpdateValueText();
    }

    /// <summary>The value text sits after the label at the label's cached width.</summary>
    public void SetLabel(string label)
    {
        if (Label == null || string.Equals(labelText, label)) return;
        labelText = label;
        Label.text = label;
        MeasureLabel();
    }

    public void ApplyMetrics(in CarExplorerHudMetrics metrics)
    {
        thickness = metrics.SliderTrack;
        dragGrowth = metrics.Xr ? 4f : 2f;
        grabSlop = metrics.SliderGrabSlop;
        labelColumn = LabelWidth > 0f ? LabelWidth : metrics.SliderLabelWidth;
        tickSize = Mathf.Max(4f, Mathf.Round(thickness * 0.3f));
        // The track starts a gap after the label column; the hit strip a little before the track.
        float trackX = labelColumn + (metrics.Xr ? 20f : 8f);
        float hitX = trackX - (metrics.Xr ? 8f : 4f);

        if (hit != null)
        {
            hit.rectTransform.offsetMin = new Vector2(hitX, 0f);
            hit.rectTransform.offsetMax = Vector2.zero;
        }
        if (Label != null)
        {
            Label.fontSize = metrics.SliderLabelSize;
            SetColumn(Label.rectTransform, 0f, labelColumn);
        }
        if (ValueText != null) ValueText.fontSize = metrics.SliderLabelSize;
        if (Track != null)
        {
            RectTransform trackRect = Track.rectTransform;
            trackRect.anchoredPosition = new Vector2(trackX * 0.5f, 0f);
            trackRect.sizeDelta = new Vector2(-trackX, thickness);
        }
        if (Tick != null)
        {
            Tick.sprite = CarExplorerHudStyle.Capsule(tickSize);
            Tick.rectTransform.sizeDelta = new Vector2(tickSize, tickSize);
        }
        shownThickness = -1f;
        MeasureLabel();
        LayoutFill();
        UpdateValueText();
        ApplyState();
    }

    public void OnInitializePotentialDrag(PointerEventData eventData)
    {
        // The fill follows from the first frame: no drag threshold.
        eventData.useDragThreshold = false;
    }

    public void OnBeginDrag(PointerEventData eventData) => Follow(eventData);

    public void OnDrag(PointerEventData eventData) => Follow(eventData);

    public void OnEndDrag(PointerEventData eventData)
    {
        // The release normally ends the gesture first (pointer up comes before end drag); this covers the rest.
        if (IsPressed && eventData.pointerId == PressPointer.Id) CancelPress();
    }

    // The drag goes on wherever the pointer goes until the release.
    protected override bool KeepsPressOnExit => true;

    protected override void OnPressBegan(PointerEventData eventData)
    {
        Dragging = true;
        grabOffset = 0f;
        sentStep = StepOf(Value);
        DragValue = Value;
        sentX = 0f;
        sentDirection = 0f;
        historyCount = 0;
        if (Track != null && CarExplorerHudPointer.TryGetLocalPoint(eventData, Track.rectTransform, out Vector2 local))
        {
            // A press on the handle (the fill's rounded end, give or take the slop) takes it as it is; anywhere else
            // the value jumps to the pointer.
            float handle = HandleX(Value);
            float end = handle + thickness * 0.5f;
            if (local.x >= end - thickness - grabSlop && local.x <= end + grabSlop) grabOffset = handle - local.x;
            DragValue = ValueAt(local.x);
            sentX = local.x;
        }
        DragBegan?.Invoke();
        if (!Dragging) return;
        // The press's own value (after a jump) is the oldest the release can go back to.
        Remember(DragValue);
        SendIfChanged(sentX);
    }

    protected override void OnPressEnded(bool cancelled)
    {
        if (!Dragging) return;
        // A release (not a cancel) by an XR pointer keeps the value from just before the fingers opened.
        if (!cancelled && PressPointer.Tracked) RollBack();
        Dragging = false;
        grabOffset = 0f;
        historyCount = 0;
        DragEnded?.Invoke();
    }

    protected override void ApplyState()
    {
        bool live = Interactable;
        if (Track != null)
            Track.color = live && (IsHovered || Dragging)
                ? CarExplorerHudStyle.TrackHover
                : CarExplorerHudStyle.TrackFill;
        if (Fill != null) Fill.color = live ? CarExplorerHudStyle.SliderFill : CarExplorerHudStyle.SliderFillDisabled;
        if (Label != null) Label.color = live ? CarExplorerHudStyle.TextPrimary : CarExplorerHudStyle.TextDisabledGlass;
        if (ValueText != null)
            ValueText.color = live ? CarExplorerHudStyle.TextSecondaryGlass : CarExplorerHudStyle.TextDisabledGlass;

        // Dragging thickens the track and the fill (a child of the track); the hit strip never changes.
        float shown = thickness + (Dragging ? dragGrowth : 0f);
        if (Track == null || Mathf.Approximately(shown, shownThickness)) return;
        shownThickness = shown;
        RectTransform trackRect = Track.rectTransform;
        trackRect.sizeDelta = new Vector2(trackRect.sizeDelta.x, shown);
        Sprite capsule = CarExplorerHudStyle.Capsule(shown);
        Track.sprite = capsule;
        if (Fill != null) Fill.sprite = capsule;
    }

    // The fill and the tick follow the slider's width.
    private void OnRectTransformDimensionsChange() => LayoutFill();

    // ------------------------------------------------------------------ value

    private void Follow(PointerEventData eventData)
    {
        if (!Dragging || eventData.pointerId != PressPointer.Id || Track == null) return;
        if (!CarExplorerHudPointer.TryGetLocalPoint(eventData, Track.rectTransform, out Vector2 local)) return;
        float value = ValueAt(local.x);
        // XR: a small move that does not go on the way the last change went is jitter; the finger's value (which the
        // heartbeat sends again) stays where it was until the move passes the deadband.
        if (PressPointer.Tracked && StepOf(value) != sentStep)
        {
            float moved = local.x - sentX;
            if (Mathf.Abs(moved) < DeadbandUnits && moved * sentDirection <= 0f) return;
        }
        DragValue = value;
        SendIfChanged(local.x);
    }

    private void SendIfChanged(float x)
    {
        int step = StepOf(DragValue);
        if (step == sentStep) return;
        if (x != sentX) sentDirection = x > sentX ? 1f : -1f;
        sentX = x;
        sentStep = step;
        Remember(DragValue);
        ValueChanging?.Invoke(DragValue);
    }

    // A value sent now, for RollBack; the oldest is dropped when the ring is full.
    private void Remember(float value)
    {
        int index;
        if (historyCount < HistoryLength)
            index = (historyStart + historyCount++) % HistoryLength;
        else
        {
            index = historyStart;
            historyStart = (historyStart + 1) % HistoryLength;
        }
        historyTime[index] = Time.unscaledTime;
        historyValue[index] = value;
    }

    // The value the finger held RollbackSeconds ago (the press's own value for a younger drag) is sent again when the
    // last one differs: the motion of the fingers opening does not count.
    private void RollBack()
    {
        if (historyCount == 0) return;
        float before = Time.unscaledTime - RollbackSeconds;
        float value = historyValue[historyStart];
        for (int i = 0; i < historyCount; i++)
        {
            int index = (historyStart + i) % HistoryLength;
            if (historyTime[index] > before) break;
            value = historyValue[index];
        }
        int step = StepOf(value);
        if (step == sentStep) return;
        sentStep = step;
        DragValue = value;
        ValueChanging?.Invoke(value);
    }

    // The value whose handle (the centre of the fill's rounded end) sits at track x, after the grab offset.
    private float ValueAt(float x)
    {
        Rect rect = Track.rectTransform.rect;
        float stub = Mathf.Min(rect.width, thickness * StubLengths);
        float start = rect.xMin + stub - thickness * 0.5f;
        float travel = rect.width - stub;
        float t = travel > 0f ? Mathf.Clamp01((x + grabOffset - start) / travel) : 0f;
        return Snap(Mathf.Lerp(Min, Max, t));
    }

    // Where the handle of a value sits on the track (track-local x).
    private float HandleX(float value)
    {
        Rect rect = Track.rectTransform.rect;
        return rect.xMin + FillWidth(rect.width, value) - thickness * 0.5f;
    }

    private float FillWidth(float trackWidth, float value)
    {
        float t = Max != Min ? Mathf.Clamp01((value - Min) / (Max - Min)) : 0f;
        float stub = Mathf.Min(trackWidth, thickness * StubLengths);
        return Mathf.Lerp(stub, trackWidth, t);
    }

    // Detents first (a value near one becomes it), then the quantum, within Min..Max.
    private float Snap(float value)
    {
        if (detentValues != null && detentRanges != null)
        {
            int count = Mathf.Min(detentValues.Length, detentRanges.Length);
            for (int i = 0; i < count; i++)
            {
                if (Mathf.Abs(value - detentValues[i]) > detentRanges[i]) continue;
                value = detentValues[i];
                break;
            }
        }
        float quantum = QuantumStep;
        value = StepOf(value) * quantum;
        if (value >= Max - quantum * 0.5f) return Max;
        if (value <= Min + quantum * 0.5f) return Min;
        return value;
    }

    private float QuantumStep => Quantum > 0f ? Quantum : 0.0001f;

    private int StepOf(float value) => Mathf.RoundToInt(value / QuantumStep);

    // ------------------------------------------------------------------ layout

    private void LayoutFill()
    {
        if (Track == null || Fill == null) return;
        float width = Track.rectTransform.rect.width;
        if (width <= 0f) return;
        float fill = FillWidth(width, Value);
        RectTransform fillRect = Fill.rectTransform;
        if (!Mathf.Approximately(fillRect.sizeDelta.x, fill)) fillRect.sizeDelta = new Vector2(fill, 0f);
        if (Tick == null) return;
        float zero = Mathf.Clamp(0f, Mathf.Min(Min, Max), Mathf.Max(Min, Max));
        float tickX = FillWidth(width, zero) - thickness * 0.5f;
        RectTransform tickRect = Tick.rectTransform;
        if (!Mathf.Approximately(tickRect.anchoredPosition.x, tickX))
            tickRect.anchoredPosition = new Vector2(tickX, 0f);
        Tick.color = fill >= tickX + tickSize * 0.5f ? CarExplorerHudStyle.TrackFill : TickOnTrack;
    }

    private void UpdateValueText()
    {
        if (ValueText == null || ValueFormat == null) return;
        // Whole numbers only: TMP's float formatting would print every decimal of a value such as 56.99999.
        int number = Mathf.RoundToInt(Value * DisplayScale);
        if (number == shownNumber && ReferenceEquals(ValueFormat, shownFormat)) return;
        shownNumber = number;
        shownFormat = ValueFormat;
        ValueText.SetText(ValueFormat, number);
    }

    // The label's width at its size, measured on a text or size change; the value text starts right after it.
    private void MeasureLabel()
    {
        if (Label == null || ValueText == null) return;
        labelWidth = string.IsNullOrEmpty(labelText) ? 0f : Mathf.Ceil(Label.GetPreferredValues(labelText).x);
        float x = Mathf.Min(labelWidth + ValueGap, Mathf.Max(0f, labelColumn - 24f));
        SetColumn(ValueText.rectTransform, x, Mathf.Max(24f, labelColumn - x));
    }

    // A full-height text column from x, `width` wide, at the row's left.
    private static void SetColumn(RectTransform rect, float x, float width)
    {
        rect.anchorMin = new Vector2(0f, 0f);
        rect.anchorMax = new Vector2(0f, 1f);
        rect.pivot = new Vector2(0f, 0.5f);
        rect.anchoredPosition = new Vector2(x, 0f);
        rect.sizeDelta = new Vector2(width, 0f);
    }
}
