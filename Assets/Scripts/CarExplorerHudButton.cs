using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// A Car Explorer HUD button: a rounded background with hover, press, selected and disabled states, an optional
/// label and icon, and callbacks for clicks and hover (CarExplorerHudControl). The background is the only raycast
/// target and never moves; the label and icon sit on a Face child that shrinks a little while pressed.
/// </summary>
[DisallowMultipleComponent]
public sealed class CarExplorerHudButton : CarExplorerHudControl
{
    /// <summary>
    /// Secondary, Primary, Segment and Ghost are the older panels' buttons; Tile (icon over label), Pill, Action (the
    /// white pill), Tab (a rail capsule) and Icon (square or round, an icon or "?") are the panel's.
    /// </summary>
    public enum Variant { Secondary, Primary, Segment, Ghost, Tile, Pill, Action, Tab, Icon }

    private const float PressedScale = 0.96f;
    private const int MaxCapsuleRadius = 32;

    // A selected or disabled-and-selected look that the tokens do not name.
    private static readonly Color SubtleSelectedFill = new Color(1f, 1f, 1f, 0.14f);
    private static readonly Color BlueDisabled = new Color(0.165f, 0.447f, 0.859f, 0.45f);
    private static readonly Color SelectedDisabledContent = new Color(1f, 1f, 1f, 0.55f);

    public Variant Style;
    /// <summary>The fill: the only raycast target, never moved or scaled.</summary>
    public Image Background;
    /// <summary>
    /// A ring over the fill: Secondary's light border, and on the panel's buttons the BlueRim shown while Selected.
    /// </summary>
    public Image Border;
    /// <summary>Holds the label and the icon; scaled to 0.96 while pressed (the background never moves).</summary>
    public RectTransform Face;
    public TextMeshProUGUI Label;
    public Image Icon;
    /// <summary>Label and icon colour when idle; Ghost and Segment buttons use it, the others their own.</summary>
    public Color IdleContent = CarExplorerHudStyle.TextSecondary;
    /// <summary>
    /// A selected Segment shows a light fill instead of the accent (secondary switches such as EN / UZ).
    /// </summary>
    public bool SubtleSelection;

    // Shape: a fixed corner radius, or a capsule (or circle) that follows the rect's height; the radius the sprites
    // were last resolved for, whether the ring's sprite still has to follow it (it is set only while the ring is
    // drawn), and whether ApplyMetrics is running (a capsule waits for the layout of the new metrics).
    private int radius;
    private bool capsule;
    private float ringWidth = 1.5f;
    private int shapeHeight = -1;
    private int shapeRadius;
    private bool ringStale;
    private bool applyingMetrics;
    // Label sizes from the metrics, for SetLabel's fitting.
    private float labelSize;
    private float labelMinSize;
    private string fittedText;
    private float fittedWidthRequest;
    private float fittedWidth = -1f;

    /// <summary>A button with a label (and optional leading icon), sized by the caller.</summary>
    public static CarExplorerHudButton Create(string name, Transform parent, Variant style, string label,
        float fontSize, Sprite icon = null, int radius = CarExplorerHudStyle.ControlRadius)
    {
        RectTransform rect = CarExplorerHudStyle.Rect(name, parent);
        var button = rect.gameObject.AddComponent<CarExplorerHudButton>();
        button.Style = style;
        button.radius = radius;
        button.shapeRadius = radius;
        button.labelSize = button.labelMinSize = fontSize;
        button.Background = CarExplorerHudStyle.Image("Fill", rect, CarExplorerHudStyle.Rounded(radius), Color.clear,
            true);
        CarExplorerHudStyle.Stretch(button.Background.rectTransform);
        if (style == Variant.Secondary)
        {
            button.Border = CarExplorerHudStyle.Image("Border", rect, CarExplorerHudStyle.Rounded(radius, 1f),
                CarExplorerHudStyle.ButtonBorder);
            CarExplorerHudStyle.Stretch(button.Border.rectTransform);
        }
        else if (style == Variant.Segment || style >= Variant.Tile && style != Variant.Action)
        {
            button.Border = CarExplorerHudStyle.Image("Rim", rect, CarExplorerHudStyle.Rounded(radius, 1.5f),
                CarExplorerHudStyle.BlueRim);
            CarExplorerHudStyle.Stretch(button.Border.rectTransform);
            button.Border.enabled = false;
        }
        button.Face = CarExplorerHudStyle.Rect("Face", rect);
        CarExplorerHudStyle.Stretch(button.Face);
        if (icon != null)
        {
            button.Icon = CarExplorerHudStyle.Image("Icon", button.Face, icon, Color.white);
            button.Icon.preserveAspect = true;
            RectTransform iconRect = button.Icon.rectTransform;
            iconRect.anchorMin = iconRect.anchorMax = iconRect.pivot = new Vector2(0.5f, 0.5f);
            iconRect.sizeDelta = new Vector2(20f, 20f);
        }
        if (label != null)
        {
            FontStyles weight = style == Variant.Ghost || style == Variant.Tile || style == Variant.Pill ||
                style == Variant.Action ? FontStyles.Normal : FontStyles.Bold;
            button.Label = CarExplorerHudStyle.Text("Label", button.Face, fontSize, Color.white, weight,
                TextAlignmentOptions.Center);
            CarExplorerHudStyle.Stretch(button.Label.rectTransform, 12f, 12f);
            button.Label.text = label;
        }
        button.Apply();
        return button;
    }

    /// <summary>A tile of the panel: an icon over a label, with a toggle look while Selected.</summary>
    public static CarExplorerHudButton CreateTile(string name, Transform parent, Sprite icon, string label)
    {
        CarExplorerHudButton button = CreatePanelButton(name, parent, Variant.Tile, label, icon);
        button.ApplyMetrics(CarExplorerHudMetrics.Pointer);
        return button;
    }

    /// <summary>A rounded pill with a label; `action` makes it the white primary pill.</summary>
    public static CarExplorerHudButton CreatePill(string name, Transform parent, string label, bool action)
    {
        CarExplorerHudButton button = CreatePanelButton(name, parent, action ? Variant.Action : Variant.Pill, label,
            null);
        button.ApplyMetrics(CarExplorerHudMetrics.Pointer);
        return button;
    }

    /// <summary>A capsule of the panel's rail: a label, or only the icon when the metrics say so.</summary>
    public static CarExplorerHudButton CreateTab(string name, Transform parent, string label, Sprite icon)
    {
        CarExplorerHudButton button = CreatePanelButton(name, parent, Variant.Tab, label, icon);
        button.ApplyMetrics(CarExplorerHudMetrics.Pointer);
        return button;
    }

    /// <summary>A square or circular button with an icon only, or a short text such as "?".</summary>
    public static CarExplorerHudButton CreateIcon(string name, Transform parent, Sprite icon, string text,
        bool circle)
    {
        CarExplorerHudButton button = CreatePanelButton(name, parent, Variant.Icon, text, icon);
        button.capsule = circle;
        button.ApplyMetrics(CarExplorerHudMetrics.Pointer);
        return button;
    }

    private static CarExplorerHudButton CreatePanelButton(string name, Transform parent, Variant style, string label,
        Sprite icon)
    {
        CarExplorerHudButton button = Create(name, parent, style, label, CarExplorerHudStyle.LabelSize, icon);
        button.IdleContent = CarExplorerHudStyle.TextPrimary;
        return button;
    }

    /// <summary>
    /// Radius, font and icon sizes by variant, and where the label and icon sit on the face. The caller sizes and
    /// places the button itself.
    /// </summary>
    public void ApplyMetrics(in CarExplorerHudMetrics metrics)
    {
        applyingMetrics = true;
        ringWidth = metrics.Xr ? 2f : 1.5f;
        float pad = metrics.Xr ? 12f : 10f;
        switch (Style)
        {
            case Variant.Tile:
                SetShape(metrics.TileRadius, false);
                SetLabelSizes(metrics.TileLabelSize, 2f);
                LayoutTile(metrics);
                break;
            case Variant.Tab:
                SetShape(0, true);
                SetLabelSizes(metrics.TabLabelSize, 1f);
                bool iconOnly = metrics.RailIconsOnly && Icon != null;
                if (Label != null)
                {
                    Label.gameObject.SetActive(!iconOnly && metrics.TabLabelSize > 0f);
                    CarExplorerHudStyle.Stretch(Label.rectTransform, pad, pad);
                }
                if (Icon != null)
                {
                    Icon.gameObject.SetActive(iconOnly);
                    CenterIcon(metrics.RailIconSize > 0f ? metrics.RailIconSize : metrics.TileIcon);
                }
                break;
            case Variant.Icon:
            {
                SetShape(capsule ? 0 : metrics.Xr ? 16 : metrics.PillRadius, capsule);
                // The "?" text and the icon at about half the button.
                SetLabelSizes(metrics.Xr ? 22f : 18f, 0f);
                if (Label != null) CarExplorerHudStyle.Stretch(Label.rectTransform);
                if (Icon != null) CenterIcon(Mathf.Round(metrics.StripButton * 0.5f));
                break;
            }
            case Variant.Segment:
                SetShape(0, true);
                SetLabelSizes(metrics.PillLabelSize, 2f);
                if (Label != null) CarExplorerHudStyle.Stretch(Label.rectTransform, pad, pad);
                break;
            case Variant.Ghost:
                SetShape(metrics.PillRadius, false);
                SetLabelSizes(metrics.CrumbTextSize, 0f);
                if (Label != null) CarExplorerHudStyle.Stretch(Label.rectTransform, pad * 0.75f, pad * 0.75f);
                break;
            default:
                // Secondary, Primary, Pill and Action: rounded rectangles with a label.
                SetShape(metrics.PillRadius, false);
                SetLabelSizes(metrics.PillLabelSize, 2f);
                if (Label != null) CarExplorerHudStyle.Stretch(Label.rectTransform, pad, pad);
                break;
        }
        // The label is fitted again on the next SetLabel (the caller's width for these metrics); a label fitted to
        // its own width is fitted now.
        fittedWidth = -1f;
        if (Label != null && fittedText != null && fittedWidthRequest <= 0f) SetLabel(fittedText, 0f);
        Apply();
        applyingMetrics = false;
    }

    /// <summary>
    /// Assigns the label when it differs, then fits it to `maxWidth` (the label's own width when 0 or less) by
    /// CarExplorerHudStyle.FitSize from the metrics' size. Measures only when the text or the width changes.
    /// </summary>
    public void SetLabel(string text, float maxWidth)
    {
        if (Label == null) return;
        if (Label.text != text) Label.text = text;
        // A hidden label (the compact rail shows icons only) is fitted when the metrics show it again.
        if (!Label.gameObject.activeSelf)
        {
            fittedText = text;
            fittedWidthRequest = maxWidth;
            fittedWidth = -1f;
            return;
        }
        float width = maxWidth > 0f ? maxWidth : Label.rectTransform.rect.width;
        if (string.Equals(fittedText, text) && Mathf.Approximately(fittedWidth, width)) return;
        fittedText = text;
        fittedWidthRequest = maxWidth;
        fittedWidth = width;
        CarExplorerHudStyle.FitSize(Label, width, labelSize, labelMinSize);
    }

    /// <summary>Width that fits the label with the button's padding (16 units each side), at least `minimum`.</summary>
    public float PreferredWidth(float minimum)
    {
        if (Label == null) return minimum;
        float width = Label.GetPreferredValues(Label.text, 4000f, 100f).x + 32f;
        return Mathf.Max(minimum, Mathf.Ceil(width / 8f) * 8f);
    }

    protected override void ApplyState() => Apply();

    // A capsule follows its rect's height: the sprite changes only when the rounded height does.
    private void OnRectTransformDimensionsChange()
    {
        if (capsule) UpdateShape();
    }

    private void OnEnable()
    {
        if (capsule) UpdateShape();
    }

    /// <summary>The look for the current state (hover, press, selected, disabled).</summary>
    public void Apply()
    {
        // A capsule whose metrics changed takes its shape at its new height: from the layout (the rect's size
        // changes), or here when that layout kept its height.
        if (capsule && shapeHeight < 0 && !applyingMetrics) UpdateShape();
        bool live = Interactable;
        bool hovered = IsHovered && live;
        bool pressed = IsPressed;
        bool selected = Selected;
        Color fill, content;
        bool rim = false;
        switch (Style)
        {
            case Variant.Primary:
            case Variant.Action:
                fill = !live ? CarExplorerHudStyle.ControlDisabled
                    : pressed ? CarExplorerHudStyle.ActionPressed
                    : hovered ? CarExplorerHudStyle.ActionHover
                    : CarExplorerHudStyle.ActionFill;
                content = live ? CarExplorerHudStyle.ActionText : CarExplorerHudStyle.TextDisabledGlass;
                break;
            case Variant.Segment:
                if (selected && SubtleSelection)
                {
                    fill = SubtleSelectedFill;
                    content = live ? CarExplorerHudStyle.TextPrimary : CarExplorerHudStyle.TextDisabledGlass;
                }
                else if (selected)
                {
                    fill = SelectedFill(live, hovered, pressed);
                    content = live ? Color.white : SelectedDisabledContent;
                    rim = true;
                }
                else
                {
                    fill = ControlFill(live, hovered, pressed);
                    content = !live ? CarExplorerHudStyle.TextDisabledGlass
                        : hovered ? CarExplorerHudStyle.TextPrimary
                        : IdleContent;
                }
                break;
            case Variant.Ghost:
                fill = !live ? CarExplorerHudStyle.Clear
                    : pressed ? CarExplorerHudStyle.ControlPressed
                    : hovered ? CarExplorerHudStyle.ControlHover
                    : CarExplorerHudStyle.Clear;
                content = !live ? CarExplorerHudStyle.TextDisabledGlass
                    : hovered || selected ? CarExplorerHudStyle.TextPrimary
                    : IdleContent;
                break;
            case Variant.Secondary:
                fill = selected ? SelectedFill(live, hovered, pressed) : ControlFill(live, hovered, pressed);
                content = selected ? (live ? Color.white : SelectedDisabledContent)
                    : live ? CarExplorerHudStyle.TextPrimary
                    : CarExplorerHudStyle.TextDisabledGlass;
                if (Border != null)
                    Border.color = selected ? CarExplorerHudStyle.BlueRim
                        : live ? CarExplorerHudStyle.ButtonBorder
                        : CarExplorerHudStyle.Divider;
                break;
            default:
                // Tile, Pill, Tab and Icon: raised controls that turn blue with a light rim while Selected.
                if (selected)
                {
                    fill = SelectedFill(live, hovered, pressed);
                    content = live ? Color.white : SelectedDisabledContent;
                    rim = true;
                }
                else
                {
                    fill = ControlFill(live, hovered, pressed);
                    content = live ? IdleContent : CarExplorerHudStyle.TextDisabledGlass;
                }
                break;
        }
        if (Background != null) Background.color = fill;
        if (Label != null) Label.color = content;
        if (Icon != null) Icon.color = content;
        if (Border != null && Style != Variant.Secondary && Border.enabled != rim) Border.enabled = rim;
        UpdateRing();
        // Only the face (no raycast target on it) shrinks; the fill that takes the pointer stays put.
        if (Face != null)
        {
            float scale = pressed ? PressedScale : 1f;
            if (Face.localScale.x != scale) Face.localScale = new Vector3(scale, scale, 1f);
        }
    }

    private static Color ControlFill(bool live, bool hovered, bool pressed) =>
        !live ? CarExplorerHudStyle.ControlDisabled
        : pressed ? CarExplorerHudStyle.ControlPressed
        : hovered ? CarExplorerHudStyle.ControlHover
        : CarExplorerHudStyle.ControlIdle;

    private static Color SelectedFill(bool live, bool hovered, bool pressed) =>
        !live ? BlueDisabled
        : pressed ? CarExplorerHudStyle.BluePressed
        : hovered ? CarExplorerHudStyle.BlueHover
        : CarExplorerHudStyle.Blue;

    // ------------------------------------------------------------------ shape and layout

    // A fixed radius takes its sprites now. A capsule waits for its height: ApplyMetrics runs before the panel lays
    // the new metrics out, so the rect still has the old height, and the old height with the new ring width is a
    // pair the atlas does not hold (each miss draws a texture of its own).
    private void SetShape(int cornerRadius, bool followHeight)
    {
        radius = cornerRadius;
        capsule = followHeight;
        shapeHeight = -1;
        ringStale = true;
        if (!followHeight) UpdateShape();
    }

    private void UpdateShape()
    {
        int r = radius;
        if (capsule)
        {
            RectTransform rect = (RectTransform)transform;
            int height = Mathf.RoundToInt(Mathf.Min(rect.rect.height, rect.rect.width));
            if (height <= 0 || height == shapeHeight) return;
            shapeHeight = height;
            // The atlas holds radii up to 32 (the tallest capsule, the XR rail pill, is 64 high); a taller rect, such
            // as a new button's default 100 x 100 before it is placed, keeps that radius instead of a texture of its
            // own.
            r = Mathf.Clamp(Mathf.RoundToInt(height * 0.5f), 1, MaxCapsuleRadius);
        }
        shapeRadius = r;
        ringStale = true;
        if (Background != null) Background.sprite = CarExplorerHudStyle.Rounded(r);
        UpdateRing();
    }

    // The ring's sprite, only while the ring is drawn (Secondary's border always, the others' rim while Selected): a
    // hidden ring never asks the atlas for a radius and width it is not drawn at.
    private void UpdateRing()
    {
        if (!ringStale || Border == null || shapeRadius <= 0) return;
        if (Style != Variant.Secondary && !Border.enabled) return;
        ringStale = false;
        Border.sprite = CarExplorerHudStyle.Rounded(shapeRadius, Style == Variant.Secondary ? 1f : ringWidth);
    }

    private void SetLabelSizes(float size, float stepsDown)
    {
        if (size <= 0f) return;
        labelSize = size;
        labelMinSize = Mathf.Max(1f, size - stepsDown);
        if (Label != null) Label.fontSize = size;
    }

    // The tile: the icon at the top centre, the label centred below it (one line in XR, up to two on the desktop).
    private void LayoutTile(in CarExplorerHudMetrics metrics)
    {
        float height = metrics.TileHeight;
        float iconTop = Mathf.Round(height * 14f / 96f);
        float labelCentre = Mathf.Round(height * 62f / 96f);
        if (Icon != null)
        {
            RectTransform iconRect = Icon.rectTransform;
            iconRect.anchorMin = iconRect.anchorMax = iconRect.pivot = new Vector2(0.5f, 1f);
            iconRect.anchoredPosition = new Vector2(0f, -iconTop);
            iconRect.sizeDelta = new Vector2(metrics.TileIcon, metrics.TileIcon);
        }
        if (Label == null) return;
        bool twoLines = !metrics.Xr;
        Label.textWrappingMode = twoLines ? TextWrappingModes.Normal : TextWrappingModes.NoWrap;
        RectTransform labelRect = Label.rectTransform;
        labelRect.anchorMin = new Vector2(0f, 1f);
        labelRect.anchorMax = new Vector2(1f, 1f);
        labelRect.pivot = new Vector2(0.5f, 0.5f);
        float lineHeight = metrics.TileLabelSize * 1.2f;
        float labelHeight = twoLines ? lineHeight * 2f : lineHeight;
        // Below the icon at most, so two lines never cover it.
        float centre = Mathf.Max(labelCentre, iconTop + metrics.TileIcon + 2f + labelHeight * 0.5f);
        centre = Mathf.Min(centre, height - 4f - labelHeight * 0.5f);
        labelRect.anchoredPosition = new Vector2(0f, -centre);
        labelRect.sizeDelta = new Vector2(-16f, labelHeight);
    }

    private void CenterIcon(float size)
    {
        RectTransform iconRect = Icon.rectTransform;
        iconRect.anchorMin = iconRect.anchorMax = iconRect.pivot = new Vector2(0.5f, 0.5f);
        iconRect.anchoredPosition = Vector2.zero;
        iconRect.sizeDelta = new Vector2(size, size);
    }
}
