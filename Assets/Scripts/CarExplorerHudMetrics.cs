/// <summary>
/// The Car Explorer panel's sizes for one kind of pointer, in canvas units: Touch for the world canvas (XR and the
/// floating desktop panel; 0.5 mm per unit before the canvas is scaled with its distance), Pointer for the desktop
/// dock, PointerCompact for desktop windows below 1440 x 810 (CarExplorerHudScaler.Compact). Font sizes are in canvas
/// units too; 0 means the element shows no text (or no icon). The folded panel (the strip as a pill) exists only on
/// the world canvas: Pointer and PointerCompact leave its sizes at 0.
/// </summary>
public struct CarExplorerHudMetrics
{
    public bool Xr, RailIconsOnly;
    public float PanelWidth, PanelMinHeight, Padding, RimWidth, RailWidth, RailPillHeight, RailGap, TabLabelSize,
        RailIconSize, ContentX, ContentWidth, StripHeight, StripButton, NameSize, CaptionSize, ChipTextSize, PageTop,
        TileWidth, TileHeight, TileGapX, TileGapY, TileIcon, TileLabelSize, SliderRowHeight, SliderGap, SliderTrack,
        SliderLabelWidth, SliderLabelSize, SliderGrabSlop, PillWidth, PillHeight, PillGapX, PillGapY, PillLabelSize,
        RowHeight, RowChevron, RowOpen, RowIndent, RowIndentDeep, RowDragSlop, RowNameSize, RowCountSize, BodySize,
        ContextSize, FactsSize, ExcerptSize, SegmentHeight, CrumbHeight, CrumbMinWidth, CrumbTextSize, ScrollbarHit,
        ScrollbarVisible, HintTextSize, HelpRowSize, FoldedWidth, FoldedHeight;
    public int PillColumns, PanelRadius, TileRadius, PillRadius, RowRadius, FoldedRadius;

    /// <summary>
    /// The world canvas's panel: 840 x 560 units (0.42 x 0.28 m at scale 1, poked and pointed at from about 0.47 m);
    /// folded, a 520 x 80 pill.
    /// </summary>
    public static readonly CarExplorerHudMetrics Touch = new CarExplorerHudMetrics
    {
        Xr = true,
        PanelWidth = 840f, PanelMinHeight = 560f,
        Padding = 20f, PanelRadius = 32, RimWidth = 1.5f,
        RailWidth = 144f, RailPillHeight = 64f, RailGap = 12f, RailIconsOnly = false,
        TabLabelSize = 18f, RailIconSize = 0f,
        ContentX = 180f, ContentWidth = 640f,
        StripHeight = 60f, StripButton = 56f, NameSize = 22f, CaptionSize = 12f, ChipTextSize = 11f,
        PageTop = 92f,
        TileWidth = 200f, TileHeight = 96f, TileGapX = 20f, TileGapY = 16f, TileIcon = 40f, TileLabelSize = 15f,
        TileRadius = 20,
        SliderRowHeight = 52f, SliderGap = 16f, SliderTrack = 28f, SliderLabelWidth = 200f, SliderLabelSize = 16f,
        SliderGrabSlop = 24f,
        PillWidth = 152f, PillHeight = 56f, PillColumns = 4, PillGapX = 10f, PillGapY = 0f, PillLabelSize = 15f,
        PillRadius = 16,
        RowHeight = 52f, RowChevron = 48f, RowOpen = 48f, RowIndent = 24f, RowIndentDeep = 16f, RowDragSlop = 24f,
        RowNameSize = 18f, RowCountSize = 14f, RowRadius = 12,
        BodySize = 16f, ContextSize = 16f, FactsSize = 15f, ExcerptSize = 15f,
        SegmentHeight = 48f, CrumbHeight = 48f, CrumbMinWidth = 48f, CrumbTextSize = 15f,
        ScrollbarHit = 32f, ScrollbarVisible = 8f,
        HintTextSize = 15f, HelpRowSize = 15f,
        FoldedWidth = 520f, FoldedHeight = 80f, FoldedRadius = 32
    };

    /// <summary>The desktop dock with the mouse, in units of the 1920 x 1080 reference.</summary>
    public static readonly CarExplorerHudMetrics Pointer = new CarExplorerHudMetrics
    {
        Xr = false,
        PanelWidth = 520f, PanelMinHeight = 440f,
        Padding = 16f, PanelRadius = 18, RimWidth = 1f,
        RailWidth = 108f, RailPillHeight = 40f, RailGap = 8f, RailIconsOnly = false,
        TabLabelSize = 14f, RailIconSize = 0f,
        ContentX = 136f, ContentWidth = 368f,
        StripHeight = 56f, StripButton = 40f, NameSize = 24f, CaptionSize = 12f, ChipTextSize = 12f,
        PageTop = 84f,
        TileWidth = 116f, TileHeight = 80f, TileGapX = 10f, TileGapY = 8f, TileIcon = 24f, TileLabelSize = 14f,
        TileRadius = 12,
        SliderRowHeight = 36f, SliderGap = 8f, SliderTrack = 14f, SliderLabelWidth = 136f, SliderLabelSize = 15f,
        SliderGrabSlop = 8f,
        PillWidth = 180f, PillHeight = 36f, PillColumns = 2, PillGapX = 8f, PillGapY = 8f, PillLabelSize = 15f,
        PillRadius = 10,
        RowHeight = 32f, RowChevron = 24f, RowOpen = 28f, RowIndent = 14f, RowIndentDeep = 10f, RowDragSlop = 6f,
        RowNameSize = 17f, RowCountSize = 14f, RowRadius = 6,
        BodySize = 18f, ContextSize = 16f, FactsSize = 15f, ExcerptSize = 14f,
        SegmentHeight = 32f, CrumbHeight = 32f, CrumbMinWidth = 24f, CrumbTextSize = 15f,
        ScrollbarHit = 12f, ScrollbarVisible = 6f,
        HintTextSize = 16f, HelpRowSize = 16f
    };

    /// <summary>The desktop dock in small windows: a narrower panel with an icon rail.</summary>
    public static readonly CarExplorerHudMetrics PointerCompact = new CarExplorerHudMetrics
    {
        Xr = false,
        PanelWidth = 400f, PanelMinHeight = 400f,
        Padding = 12f, PanelRadius = 16, RimWidth = 1f,
        RailWidth = 44f, RailPillHeight = 40f, RailGap = 6f, RailIconsOnly = true,
        TabLabelSize = 0f, RailIconSize = 22f,
        ContentX = 64f, ContentWidth = 324f,
        StripHeight = 48f, StripButton = 36f, NameSize = 22f, CaptionSize = 13f, ChipTextSize = 12f,
        PageTop = 70f,
        TileWidth = 100f, TileHeight = 76f, TileGapX = 12f, TileGapY = 6f, TileIcon = 22f, TileLabelSize = 14f,
        TileRadius = 12,
        SliderRowHeight = 34f, SliderGap = 6f, SliderTrack = 14f, SliderLabelWidth = 120f, SliderLabelSize = 14f,
        SliderGrabSlop = 8f,
        PillWidth = 158f, PillHeight = 34f, PillColumns = 2, PillGapX = 8f, PillGapY = 6f, PillLabelSize = 14f,
        PillRadius = 10,
        RowHeight = 30f, RowChevron = 24f, RowOpen = 28f, RowIndent = 14f, RowIndentDeep = 10f, RowDragSlop = 6f,
        RowNameSize = 16f, RowCountSize = 13f, RowRadius = 6,
        BodySize = 17f, ContextSize = 15f, FactsSize = 14f, ExcerptSize = 13f,
        SegmentHeight = 30f, CrumbHeight = 30f, CrumbMinWidth = 24f, CrumbTextSize = 14f,
        ScrollbarHit = 12f, ScrollbarVisible = 6f,
        HintTextSize = 14f, HelpRowSize = 14f
    };
}
