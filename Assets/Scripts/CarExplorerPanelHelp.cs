using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// The help: in XR it replaces the panel's page area and lists the active input set only (hands or controllers); on
/// the floating desktop panel (the XR layout with the desktop's keys) it lists the keyboard and mouse in two columns
/// of short rows in the same page area; for an overlay it lays the keyboard and mouse rows out in one column, or two
/// when one does not fit the height it gets. Each row is a key chip and what it does (up to two lines). The row
/// heights and, in the page area, the type size that makes the rows fit are worked out once per language and input
/// set.
/// </summary>
internal sealed class CarExplorerPanelHelp
{
    // XR page area (page units): rows between the title row and the footer.
    private const float XrRowsTop = 56f;
    private const float XrRowsBottom = 412f;
    private const float XrRowGap = 4f;
    private const float XrKeyCell = 140f;
    private const float XrActionLeft = 152f;
    // Floating desktop panel (page units): two columns, each with a key cell as wide as its widest key.
    private const float FloatingColumnGap = 24f;
    private const float FloatingRowGap = 4f;
    private const float FloatingChip = 26f;
    private const float FloatingSingle = 30f;
    private const float FloatingDouble = 48f;
    private const float FloatingActionGap = 10f;
    // Desktop overlay.
    private const float DesktopRowsTop = 84f;
    private const float DesktopRowGap = 6f;
    private const float DesktopKeyCell = 120f;
    private const float DesktopActionLeft = 136f;
    private const float DesktopColumnWidth = 696f;
    private const float DesktopColumnGap = 40f;
    private const float DesktopTwoColumnWidth = 1080f;

    private readonly ICarExplorerHudHost host;
    private readonly RectTransform root;
    private readonly TextMeshProUGUI title;
    private readonly TextMeshProUGUI section;
    private readonly CarExplorerHudButton close;
    private readonly TextMeshProUGUI footer;
    // Never drawn: measures the action texts.
    private readonly TextMeshProUGUI probe;
    private readonly List<Row> rows = new List<Row>();
    private CarExplorerHudMetrics metrics;
    private Vector2 size;
    private HudSnapshot last;

    // What the rows show, and what they were built for.
    private HudKey[] keys = CarExplorerHudText.HelpXrKeys;
    private bool requestedXr;
    private CarExplorerHudInputSet requestedSet;
    private bool builtXr;
    // The page area with the desktop's keys (the floating desktop panel).
    private bool builtFloating;
    private int floatingSplit;
    private readonly float[] floatingKeyCell = new float[2];
    private CarExplorerHudInputSet builtSet;
    private bool builtUzbek;
    private bool built;
    private float actionSize;
    private int columns = 1;

    private sealed class Row
    {
        public RectTransform Rect;
        public Image Chip;
        public TextMeshProUGUI Key;
        public TextMeshProUGUI Action;
        public float KeyWidth;
        public float Height;
    }

    /// <summary>`pageRoot` has its own Canvas.</summary>
    public CarExplorerPanelHelp(ICarExplorerHudHost host, RectTransform pageRoot)
    {
        this.host = host;
        root = pageRoot;
        CarExplorerPageKit.NestedCanvas(root);

        title = CarExplorerHudStyle.Text("Title", root, 20f, CarExplorerHudStyle.TextPrimary, FontStyles.Bold,
            TextAlignmentOptions.MidlineLeft);
        section = CarExplorerPageKit.Caption("Section", root);
        close = CarExplorerHudButton.CreateIcon("Close", root, CarExplorerHudStyle.Icon("close"), null, true);
        close.Clicked = () => host.SetHelp(false);
        footer = CarExplorerHudStyle.Text("Footer", root, 13f, CarExplorerHudStyle.TextTertiaryGlass,
            FontStyles.Normal, TextAlignmentOptions.MidlineLeft);
        probe = CarExplorerHudStyle.Text("Measure", root, 15f, CarExplorerHudStyle.Clear);
        probe.textWrappingMode = TextWrappingModes.Normal;
        probe.enabled = false;

        ApplyMetrics(CarExplorerHudMetrics.Pointer);
        Stale = true;
    }

    public bool Stale { get; set; }

    public bool DragActive => false;

    /// <summary>The height the rows need: the page area in XR, the overlay's content on the desktop.</summary>
    public float PreferredHeight { get; private set; }

    /// <summary>The desktop overlay's content width: one column, or two when one does not fit the height.</summary>
    public float PreferredWidth { get; private set; }

    /// <summary>
    /// The rows for the page area (`xr`: the active input set in XR, the keyboard and mouse on the floating desktop
    /// panel) or for an overlay (keyboard and mouse).
    /// </summary>
    public void Build(bool xr, CarExplorerHudInputSet set)
    {
        requestedXr = xr;
        requestedSet = set;
        bool uzbek = host.Uzbek;
        bool floating = xr && !host.IsXr;
        if (built && xr == builtXr && set == builtSet && uzbek == builtUzbek && floating == builtFloating) return;
        built = true;
        builtXr = xr;
        builtFloating = floating;
        builtSet = set;
        builtUzbek = uzbek;
        bool hands = set == CarExplorerHudInputSet.Hands;
        keys = !xr ? CarExplorerHudText.HelpDesktopKeys
            : floating ? CarExplorerHudText.HelpFloatingKeys
            : hands ? CarExplorerHudText.HelpHandsKeys : CarExplorerHudText.HelpXrKeys;
        CarExplorerPageKit.SetText(title, CarExplorerHudText.HelpTitle.Get(uzbek));
        HudString name = !xr || floating ? CarExplorerHudText.HelpDesktop
            : hands ? CarExplorerHudText.HelpHands : CarExplorerHudText.HelpXr;
        CarExplorerPageKit.SetText(section, name.Get(uzbek));
        HudString closing = !xr ? CarExplorerHudText.HelpCloseDesktop
            : floating ? CarExplorerHudText.HelpCloseFloating : CarExplorerHudText.HelpCloseXr;
        CarExplorerPageKit.SetText(footer, closing.Get(uzbek));
        while (rows.Count < keys.Length) rows.Add(CreateRow(rows.Count));
        for (int i = 0; i < rows.Count; i++)
        {
            bool used = i < keys.Length;
            CarExplorerPageKit.SetActive(rows[i].Rect, used);
            if (!used) continue;
            CarExplorerPageKit.SetText(rows[i].Key, keys[i].Key.Get(uzbek));
            CarExplorerPageKit.SetText(rows[i].Action, keys[i].Action.Get(uzbek));
        }
        Measure();
        Layout(size);
    }

    private Row CreateRow(int index)
    {
        var row = new Row();
        row.Rect = CarExplorerPageKit.Rect("Row " + index, root);
        row.Chip = CarExplorerHudStyle.Image("Chip", row.Rect, CarExplorerHudStyle.Rounded(8),
            CarExplorerHudStyle.ControlIdle);
        RectTransform chip = row.Chip.rectTransform;
        chip.anchorMin = chip.anchorMax = chip.pivot = new Vector2(0f, 1f);
        row.Key = CarExplorerHudStyle.Text("Key", row.Chip.transform, 14f, CarExplorerHudStyle.TextPrimary,
            FontStyles.Bold, TextAlignmentOptions.Midline);
        CarExplorerHudStyle.Stretch(row.Key.rectTransform, 6f, 6f);
        row.Action = CarExplorerHudStyle.Text("Action", row.Rect, 15f, CarExplorerHudStyle.TextSecondaryGlass,
            FontStyles.Normal, TextAlignmentOptions.MidlineLeft);
        row.Action.textWrappingMode = TextWrappingModes.Normal;
        row.Action.rectTransform.anchorMin = row.Action.rectTransform.anchorMax = new Vector2(0f, 1f);
        row.Action.rectTransform.pivot = new Vector2(0f, 1f);
        return row;
    }

    public void ApplyMetrics(in CarExplorerHudMetrics value)
    {
        metrics = value;
        requestedXr = value.Xr;
        close.ApplyMetrics(value);
        built = false;
        Stale = true;
        Layout(size);
    }

    public void Layout(Vector2 value)
    {
        bool xr = builtXr;
        // XR: the panel's page area; desktop: the room the overlay offers.
        float width = xr ? metrics.ContentWidth : value.x > 0f ? value.x : DesktopColumnWidth;
        size = value;
        if (xr) LayoutXr(width);
        else LayoutDesktop(width, value.y);
    }

    private void LayoutXr(float width)
    {
        title.fontSize = 20f;
        float titleWidth = Mathf.Min(width - 64f, Mathf.Ceil(title.GetPreferredValues(title.text).x));
        CarExplorerPageKit.Place(title, 0f, 0f, titleWidth, 48f);
        CarExplorerPageKit.Place(section, titleWidth + 16f, 0f, Mathf.Max(0f, width - titleWidth - 72f), 48f);
        CarExplorerPageKit.Place(close, width - 48f, 0f, 48f, 48f);
        if (builtFloating)
        {
            LayoutFloatingRows(width);
        }
        else
        {
            float y = XrRowsTop;
            for (int i = 0; i < keys.Length && i < rows.Count; i++)
            {
                PlaceRow(rows[i], 0f, y, width, XrKeyCell, XrActionLeft, 32f);
                y += rows[i].Height + XrRowGap;
            }
        }
        footer.fontSize = 13f;
        CarExplorerPageKit.Place(footer, 0f, XrRowsBottom + 8f, width, 28f);
        PreferredHeight = 448f;
        PreferredWidth = width;
    }

    private void LayoutDesktop(float width, float height)
    {
        title.fontSize = 24f;
        int count = Mathf.Min(keys.Length, rows.Count);
        float rowSize = DesktopRowSize;
        float one = Mathf.Min(width, DesktopColumnWidth);
        MeasureRows(one - DesktopActionLeft, rowSize);
        float single = DesktopRowsTop + ColumnHeight(0, count) + 8f + 28f;
        columns = height > 0f && single > height && count > 1 ? 2 : 1;
        float full = columns == 1 ? one : Mathf.Min(width, DesktopTwoColumnWidth);
        float column = columns == 1 ? full : (full - DesktopColumnGap) * 0.5f;
        // Two columns wrap differently: measure again for the narrower column.
        if (columns == 2) MeasureRows(column - DesktopActionLeft, rowSize);
        CarExplorerPageKit.Place(title, 0f, 0f, full - 48f, 44f);
        CarExplorerPageKit.Place(close, full - 36f, 4f, 36f, 36f);
        CarExplorerPageKit.Place(section, 0f, 48f, full, 28f);
        int split = columns == 1 ? count : (count + 1) / 2;
        float bottom = DesktopRowsTop;
        for (int c = 0; c < columns; c++)
        {
            float x = c * (column + DesktopColumnGap);
            float y = DesktopRowsTop;
            int start = c == 0 ? 0 : split, end = c == 0 ? split : count;
            for (int i = start; i < end; i++)
            {
                PlaceRow(rows[i], x, y, column, DesktopKeyCell, DesktopActionLeft, 28f);
                y += rows[i].Height + DesktopRowGap;
            }
            bottom = Mathf.Max(bottom, y - DesktopRowGap);
        }
        footer.fontSize = 14f;
        CarExplorerPageKit.Place(footer, 0f, bottom + 8f, full, 28f);
        PreferredHeight = bottom + 8f + 28f;
        PreferredWidth = full;
    }

    private float DesktopRowSize => metrics.HelpRowSize > 0f ? metrics.HelpRowSize : 16f;

    private float ColumnHeight(int start, int end)
    {
        float total = 0f;
        for (int i = start; i < end; i++) total += rows[i].Height + DesktopRowGap;
        return Mathf.Max(0f, total - DesktopRowGap);
    }

    // A row: the key chip at the top of its cell, the action beside it (one or two lines).
    private void PlaceRow(Row row, float x, float y, float width, float keyCell, float actionLeft, float chipHeight)
    {
        CarExplorerPageKit.Place(row.Rect, x, y, width, row.Height);
        float chipTop = Mathf.Max(0f, (Mathf.Min(row.Height, chipHeight + 8f) - chipHeight) * 0.5f);
        RectTransform chip = row.Chip.rectTransform;
        chip.sizeDelta = new Vector2(Mathf.Min(keyCell, row.KeyWidth), chipHeight);
        chip.anchoredPosition = new Vector2(0f, -chipTop);
        RectTransform action = row.Action.rectTransform;
        action.sizeDelta = new Vector2(Mathf.Max(0f, width - actionLeft), row.Height);
        action.anchoredPosition = new Vector2(actionLeft, 0f);
    }

    // Row heights: one line or two. In XR the rows must fit the page area: when they do not at 15 the actions use
    // 14, and rows that still do not fit share the room (each keeps its lines, a little tighter). The desktop
    // measures in its layout, which also picks the columns.
    private void Measure()
    {
        if (!builtXr) return;
        float rowSize = metrics.HelpRowSize > 0f ? metrics.HelpRowSize : 15f;
        float room = XrRowsBottom - XrRowsTop;
        if (builtFloating)
        {
            FitFloatingRows(size.x > 0f ? size.x : metrics.ContentWidth, rowSize, room);
            return;
        }
        float width = (size.x > 0f ? size.x : metrics.ContentWidth) - XrActionLeft;
        float total = MeasureRows(width, rowSize);
        if (total > room) total = MeasureRows(width, rowSize - 1f);
        int count = Mathf.Min(keys.Length, rows.Count);
        float gaps = Mathf.Max(0, count - 1) * XrRowGap;
        if (total <= room || total <= gaps) return;
        float scale = (room - gaps) / (total - gaps);
        for (int i = 0; i < count; i++) rows[i].Height = Mathf.Floor(rows[i].Height * scale);
    }

    private float MeasureRows(float width, float textSize)
    {
        actionSize = textSize;
        probe.fontSize = textSize;
        float oneLine = probe.GetPreferredValues("A", width, 0f).y;
        float single = builtXr ? 40f : 34f;
        float twoLines = builtXr ? 58f : 54f;
        float total = 0f;
        int count = Mathf.Min(keys.Length, rows.Count);
        for (int i = 0; i < count; i++)
        {
            Row row = rows[i];
            row.Action.fontSize = textSize;
            float height = width > 0f ? probe.GetPreferredValues(row.Action.text, width, 0f).y : oneLine;
            row.Height = height > oneLine * 1.5f ? twoLines : single;
            float keyWidth = Mathf.Ceil(row.Key.GetPreferredValues(row.Key.text).x) + 20f;
            row.KeyWidth = Mathf.Max(48f, keyWidth);
            total += row.Height + (i > 0 ? XrRowGap : 0f);
        }
        return total;
    }

    // The floating desktop panel's rows, in two columns: at the metrics' size, one smaller when they do not fit, and
    // then each column's rows share the room (each keeps its lines, a little tighter).
    private void FitFloatingRows(float width, float rowSize, float room)
    {
        float total = MeasureFloatingRows(width, rowSize);
        if (total > room) total = MeasureFloatingRows(width, rowSize - 1f);
        if (total <= room) return;
        int count = Mathf.Min(keys.Length, rows.Count);
        float gaps = Mathf.Max(0, floatingSplit - 1) * FloatingRowGap;
        if (total <= gaps) return;
        float scale = (room - gaps) / (total - gaps);
        for (int i = 0; i < count; i++) rows[i].Height = Mathf.Floor(rows[i].Height * scale);
    }

    // Each column's key cell (its widest key) and its rows' heights; the taller column's height.
    private float MeasureFloatingRows(float width, float textSize)
    {
        actionSize = textSize;
        probe.fontSize = textSize;
        int count = Mathf.Min(keys.Length, rows.Count);
        floatingSplit = (count + 1) / 2;
        float column = (width - FloatingColumnGap) * 0.5f;
        float oneLine = probe.GetPreferredValues("A", column, 0f).y;
        float tallest = 0f;
        for (int c = 0; c < 2; c++)
        {
            int start = c == 0 ? 0 : floatingSplit, end = c == 0 ? floatingSplit : count;
            float cell = FloatingChip;
            for (int i = start; i < end; i++)
            {
                Row row = rows[i];
                row.KeyWidth = Mathf.Max(FloatingChip + 8f, Mathf.Ceil(row.Key.GetPreferredValues(row.Key.text).x) + 16f);
                cell = Mathf.Max(cell, row.KeyWidth);
            }
            floatingKeyCell[c] = cell;
            float actionWidth = Mathf.Max(40f, column - cell - FloatingActionGap);
            float height = 0f;
            for (int i = start; i < end; i++)
            {
                Row row = rows[i];
                row.Action.fontSize = textSize;
                float lines = probe.GetPreferredValues(row.Action.text, actionWidth, 0f).y;
                row.Height = lines > oneLine * 1.5f ? FloatingDouble : FloatingSingle;
                height += row.Height + (i > start ? FloatingRowGap : 0f);
            }
            tallest = Mathf.Max(tallest, height);
        }
        return tallest;
    }

    private void LayoutFloatingRows(float width)
    {
        int count = Mathf.Min(keys.Length, rows.Count);
        float column = (width - FloatingColumnGap) * 0.5f;
        for (int c = 0; c < 2; c++)
        {
            int start = c == 0 ? 0 : floatingSplit, end = c == 0 ? floatingSplit : count;
            float x = c * (column + FloatingColumnGap);
            float cell = floatingKeyCell[c];
            float y = XrRowsTop;
            for (int i = start; i < end; i++)
            {
                PlaceRow(rows[i], x, y, column, cell, cell + FloatingActionGap, FloatingChip);
                y += rows[i].Height + FloatingRowGap;
            }
        }
    }

    public void Apply(HudChange changes, in HudSnapshot state)
    {
        last = state;
        if (host.Model == null || !root.gameObject.activeInHierarchy)
        {
            Stale = true;
            return;
        }
        Stale = false;
        // Builds again only when the language, the platform or the input set differ from what the rows show.
        Build(requestedXr, requestedXr ? state.InputSet : requestedSet);
    }

    public void Tick(float deltaTime)
    {
        if (Stale && root.gameObject.activeInHierarchy && host.Model != null) Apply(HudChange.All, last);
    }

    public void CancelInteraction()
    {
    }
}
