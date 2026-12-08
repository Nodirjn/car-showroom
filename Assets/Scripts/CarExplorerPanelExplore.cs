using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.UI;

/// <summary>
/// The panel's Explore page: the breadcrumb, the About | Structure switch, then either the card (context, the
/// description, the facts right under it, and the footer actions Take out or Take apart and Put back at the foot) or
/// the structure tree with the card's excerpt line at its foot. The strip above the page is the card's header (kind, status, name,
/// close), so About does not repeat it. With nothing selected the card is the overview of the car. The choice of
/// About or Structure lasts for the Play session (About first). A hidden part of the page is only marked stale and
/// rebuilt once when it shows.
/// </summary>
internal sealed class CarExplorerPanelExplore
{
    private const float CardFlashSeconds = 0.15f;
    private const float CardFlashFrom = 0.35f;
    // The card's facts: at most this many rows.
    private const int FactRowCount = 3;
    // The card is read from about 0.47 m in XR: its text there is at least this large (the description above the
    // context line, which is above the facts' values).
    private const float XrBodySize = 20f;
    private const float XrContextSize = 17f;
    private const float XrFactsSize = 16f;

    // About or Structure, for the Play session.
    private static bool structureShown;

    private readonly ICarExplorerHudHost host;
    private readonly RectTransform root;
    private CarExplorerHudMetrics metrics;
    private Vector2 size;
    private HudSnapshot last;
    private float preferredHeight;
    private Camera seenCamera;

    // Header.
    private readonly RectTransform breadcrumb;
    private readonly List<CarExplorerHudButton> crumbs = new List<CarExplorerHudButton>();
    private readonly List<TextMeshProUGUI> separators = new List<TextMeshProUGUI>();
    private readonly List<CarStructureNode> crumbNodes = new List<CarStructureNode>();
    // The node each crumb last reported as hovered, so a crumb that changes node under a resting pointer moves it.
    private readonly List<CarStructureNode> crumbHovered = new List<CarStructureNode>();
    private readonly List<float> crumbWidths = new List<float>();
    private readonly List<float> crumbNatural = new List<float>();
    private readonly Dictionary<CarStructureNode, CrumbText> crumbCache = new Dictionary<CarStructureNode, CrumbText>();
    private readonly CarExplorerHudButton crumbEllipsis;
    private CarStructureNode ellipsisTarget;
    private readonly TextMeshProUGUI crumbProbe;
    private readonly CarExplorerHudButton aboutSegment;
    private readonly CarExplorerHudButton structureSegment;

    // About.
    private readonly RectTransform about;
    private readonly CanvasGroup aboutGroup;
    private readonly TextMeshProUGUI context;
    private readonly RectTransform descriptionViewport;
    private readonly RectTransform descriptionContent;
    private readonly ScrollRect descriptionScroll;
    private readonly TextMeshProUGUI description;
    private readonly TextMeshProUGUI descriptionProbe;
    private readonly CarExplorerHudScrollbar descriptionScrollbar;
    // Facts: rows of a caption (blue capitals) and a value, each on a hairline, filled on a card rebuild only.
    private readonly RectTransform factsBlock;
    private readonly Image[] factRules = new Image[FactRowCount];
    private readonly TextMeshProUGUI[] factCaptions = new TextMeshProUGUI[FactRowCount];
    private readonly TextMeshProUGUI[] factValues = new TextMeshProUGUI[FactRowCount];
    private int factCount;
    private float factCaptionWidth;
    private readonly CarExplorerHudButton actionPill;
    private readonly CarExplorerHudButton putBackPill;
    // Which footer pills show (the overview has nothing to open, and its way back shows only while a unit is out).
    private bool actionShown = true;
    private bool putBackShown = true;
    private CarStructureNode cardSubject;
    private bool cardOverview;
    private bool cardUzbek;
    private bool cardBuilt;
    private bool cardXrHint;
    private float descriptionHeight;
    // The whole description's height at the area's full width (what the desktop panel would like to show).
    private float descriptionFull;
    private float descriptionFullWidth = -1f;
    private float descriptionLayoutWidth = -1f;
    private float descriptionLayoutArea = -1f;
    private float minDescriptionHeight;
    private float flashTime = -1f;

    // Structure.
    private readonly RectTransform structure;
    private readonly CarExplorerHudTree tree;
    private CarStructureNode treeRoot;
    private readonly TextMeshProUGUI excerpt;
    private CarStructureNode excerptNode;
    private bool excerptUzbek;
    private bool excerptValid;

    // What the hidden part of the page still has to catch up on.
    private bool cardStale = true;
    private bool treePathStale = true;
    private bool treeTextsStale = true;
    private bool treeStatesStale = true;

    // Layout, per metrics.
    private float crumbWidth;
    private float bodyTop;
    private float contextHeight;
    private float descriptionTop;
    private float factsGap;
    private float factRowHeight;
    private float factPad;
    private float factRule;
    private float factCaptionMin;
    private float footerGap;
    private float footerHeight;
    private float footerWidth;
    private float footerSecondX;
    private float excerptHeight;
    private float barSpace;

    private struct CrumbText
    {
        public bool Uzbek;
        public bool Bold;
        public float Size;
        public float Natural;
        public float FitWidth;
        public string Fitted;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics() => structureShown = false;

    /// <summary>`pageRoot` has its own Canvas.</summary>
    public CarExplorerPanelExplore(ICarExplorerHudHost host, RectTransform pageRoot)
    {
        this.host = host;
        root = pageRoot;
        CarExplorerPageKit.NestedCanvas(root);

        // Breadcrumb and the About | Structure switch.
        breadcrumb = CarExplorerPageKit.Rect("Breadcrumb", root);
        crumbEllipsis = CreateCrumb("Crumb Ellipsis");
        crumbEllipsis.Label.text = "\u2026";
        crumbEllipsis.Clicked = () => { if (ellipsisTarget != null) host.NavigateTo(ellipsisTarget); };
        crumbEllipsis.gameObject.SetActive(false);
        // Never drawn: measures crumb names (measuring a shown label would replace what it draws).
        crumbProbe = CarExplorerHudStyle.Text("Measure", breadcrumb, CarExplorerHudStyle.RowSize,
            CarExplorerHudStyle.Clear);
        crumbProbe.enabled = false;

        aboutSegment = CarExplorerHudButton.Create("About", root, CarExplorerHudButton.Variant.Segment,
            CarExplorerHudText.About.English, CarExplorerHudStyle.LabelSize, null, 16);
        aboutSegment.Clicked = () => SetStructureShown(false);
        structureSegment = CarExplorerHudButton.Create("Structure", root, CarExplorerHudButton.Variant.Segment,
            CarExplorerHudText.StructureTab.English, CarExplorerHudStyle.LabelSize, null, 16);
        structureSegment.Clicked = () => SetStructureShown(true);

        // About: the card's body.
        about = CarExplorerPageKit.Rect("About", root);
        aboutGroup = CarExplorerHudStyle.Group(about);
        context = CarExplorerHudStyle.Text("Context", about, CarExplorerHudStyle.LabelSize,
            CarExplorerHudStyle.TextSecondaryGlass, FontStyles.Normal, TextAlignmentOptions.MidlineLeft);

        descriptionViewport = CarExplorerPageKit.Rect("Description", about);
        RectMask2D mask = descriptionViewport.gameObject.AddComponent<RectMask2D>();
        mask.softness = new Vector2Int(0, 8);
        // Catches wheel and drag events over the text and the empty part of the area.
        Image hit = CarExplorerHudStyle.Image("Hit", descriptionViewport, null, CarExplorerHudStyle.Clear, true);
        CarExplorerHudStyle.Stretch(hit.rectTransform);
        descriptionContent = CarExplorerHudStyle.Rect("Content", descriptionViewport);
        descriptionContent.anchorMin = new Vector2(0f, 1f);
        descriptionContent.anchorMax = new Vector2(1f, 1f);
        descriptionContent.pivot = new Vector2(0.5f, 1f);
        description = CreateDescriptionText("Text", descriptionContent);
        CarExplorerHudStyle.Stretch(description.rectTransform);
        // Never drawn: measures the description (measuring the shown text would redraw it).
        descriptionProbe = CreateDescriptionText("Measure", about);
        descriptionProbe.enabled = false;
        descriptionScroll = descriptionViewport.gameObject.AddComponent<ScrollRect>();
        descriptionScroll.viewport = descriptionViewport;
        descriptionScroll.content = descriptionContent;
        descriptionScroll.horizontal = false;
        descriptionScroll.vertical = true;
        descriptionScroll.movementType = ScrollRect.MovementType.Clamped;
        descriptionScroll.inertia = true;
        descriptionScroll.decelerationRate = 0.08f;
        descriptionScrollbar = CarExplorerHudScrollbar.Create("Scrollbar", about, descriptionScroll);
        descriptionScrollbar.gameObject.SetActive(false);

        // Facts: a hairline over each row, the caption in blue capitals, the value in the primary colour (one line).
        factsBlock = CarExplorerPageKit.Rect("Facts", about);
        for (int i = 0; i < FactRowCount; i++)
        {
            factRules[i] = CarExplorerHudStyle.Image("Rule " + i, factsBlock, CarExplorerHudStyle.Rounded(2),
                CarExplorerHudStyle.GlassDivider);
            factCaptions[i] = CarExplorerPageKit.Caption("Caption " + i, factsBlock);
            factCaptions[i].fontStyle = FontStyles.Bold | FontStyles.UpperCase;
            factValues[i] = CarExplorerHudStyle.Text("Value " + i, factsBlock, CarExplorerHudStyle.LabelSize,
                CarExplorerHudStyle.TextPrimary, FontStyles.Normal, TextAlignmentOptions.MidlineLeft);
        }
        factsBlock.gameObject.SetActive(false);

        actionPill = CarExplorerHudButton.CreatePill("Open", about, CarExplorerHudText.TakeOut.English, true);
        actionPill.Clicked = () =>
        {
            ICarExplorerModel model = host.Model;
            CarStructureNode node = host.CardNode;
            if (model != null && node != null && host.CanOpen(node)) model.Open(node);
        };
        putBackPill = CarExplorerHudButton.CreatePill("Put Back", about, CarExplorerHudText.PutBack.English, false);
        putBackPill.Clicked = () =>
        {
            ICarExplorerModel model = host.Model;
            if (model != null && model.TakenOut != null) model.PutBack();
        };

        // Structure: the tree on its own nested canvas, and the card's excerpt under it.
        structure = CarExplorerPageKit.Rect("Structure Page", root);
        tree = new CarExplorerHudTree(host, structure);
        excerpt = CarExplorerHudStyle.Text("Excerpt", structure, CarExplorerHudStyle.LabelSize,
            CarExplorerHudStyle.TextSecondaryGlass, FontStyles.Normal, TextAlignmentOptions.MidlineLeft);

        ApplyView();
        ApplyMetrics(CarExplorerHudMetrics.Pointer);
        Stale = true;
    }

    private static TextMeshProUGUI CreateDescriptionText(string name, Transform parent)
    {
        TextMeshProUGUI text = CarExplorerHudStyle.Text(name, parent, CarExplorerHudStyle.BodySize,
            CarExplorerHudStyle.TextDescription, FontStyles.Normal, TextAlignmentOptions.TopLeft);
        text.textWrappingMode = TextWrappingModes.Normal;
        text.overflowMode = TextOverflowModes.Overflow;
        text.lineSpacing = 6f;
        return text;
    }

    private CarExplorerHudButton CreateCrumb(string name)
    {
        CarExplorerHudButton crumb = CarExplorerHudButton.Create(name, breadcrumb,
            CarExplorerHudButton.Variant.Ghost, string.Empty, CarExplorerHudStyle.RowSize, null, 8);
        RectTransform rect = (RectTransform)crumb.transform;
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 0.5f);
        return crumb;
    }

    public bool Stale { get; set; }

    /// <summary>True while the tree's list or the description's scrollbar is dragged.</summary>
    public bool DragActive =>
        (structureShown && tree.Dragging) ||
        (descriptionScrollbar.gameObject.activeInHierarchy && descriptionScrollbar.IsPressed);

    /// <summary>
    /// The height this page would like (desktop): the card with its whole description, or everything available
    /// while Structure is shown. XR pages have the fixed page area.
    /// </summary>
    public float PreferredHeight => preferredHeight;

    public CarExplorerHudTree Tree => tree;

    /// <summary>True while Structure is shown instead of About.</summary>
    public bool StructureShown => structureShown;

    /// <summary>About (false) or Structure (true); the choice lasts for the session.</summary>
    public void SetStructureShown(bool shown)
    {
        if (structureShown == shown) return;
        structureShown = shown;
        ApplyView();
        ICarExplorerModel model = host.Model;
        // On a hidden page (P from another tab) the part catches up when the page shows.
        if (model != null && root.gameObject.activeInHierarchy) RefreshShownPart(model, false);
        else Stale = true;
        UpdatePreferredHeight(true);
    }

    // Shows About or Structure; hiding one ends its drags (its objects go inactive).
    private void ApplyView()
    {
        if (about.gameObject.activeSelf == structureShown) about.gameObject.SetActive(!structureShown);
        if (structure.gameObject.activeSelf != structureShown) structure.gameObject.SetActive(structureShown);
        aboutSegment.Selected = !structureShown;
        structureSegment.Selected = structureShown;
    }

    public void ApplyMetrics(in CarExplorerHudMetrics value)
    {
        metrics = value;
        bool xr = value.Xr;
        crumbWidth = xr ? value.ContentWidth - 220f : value.ContentWidth;
        bodyTop = xr ? 60f : 84f;
        contextHeight = xr ? 24f : 20f;
        descriptionTop = xr ? 92f : 112f;
        factsGap = xr ? 16f : 12f;
        factRowHeight = CarExplorerPageKit.Pick(value, 44f, 30f, 28f);
        factPad = xr ? 4f : 2f;
        factRule = xr ? 2f : 1f;
        factCaptionMin = xr ? 140f : 96f;
        footerGap = xr ? 16f : 12f;
        footerHeight = CarExplorerPageKit.Pick(value, 56f, 40f, 34f);
        footerWidth = xr ? 200f : value.PillWidth;
        footerSecondX = xr ? 216f : value.PillWidth + value.PillGapX;
        excerptHeight = xr ? 24f : value.ExcerptSize + 6f;
        barSpace = value.ScrollbarHit + (xr ? 16f : 4f);

        crumbProbe.fontSize = value.CrumbTextSize;
        crumbCache.Clear();
        crumbEllipsis.ApplyMetrics(value);
        ApplyCrumbMetrics(crumbEllipsis);
        for (int i = 0; i < crumbs.Count; i++)
        {
            crumbs[i].ApplyMetrics(value);
            ApplyCrumbMetrics(crumbs[i]);
            separators[i].fontSize = value.CrumbTextSize;
        }
        aboutSegment.ApplyMetrics(value);
        structureSegment.ApplyMetrics(value);

        float bodySize = xr ? Mathf.Max(value.BodySize, XrBodySize) : value.BodySize;
        context.fontSize = xr ? Mathf.Max(value.ContextSize, XrContextSize) : value.ContextSize;
        description.fontSize = bodySize;
        descriptionProbe.fontSize = bodySize;
        descriptionScroll.scrollSensitivity = bodySize * 1.5f;
        descriptionScrollbar.ApplyMetrics(value);
        // At least three lines of the description stay on the desktop, however short the window.
        minDescriptionHeight = Mathf.Ceil(descriptionProbe.GetPreferredValues("A\nA\nA", 400f, 0f).y);
        descriptionLayoutWidth = -1f;
        descriptionFullWidth = -1f;
        float factsSize = xr ? Mathf.Max(value.FactsSize, XrFactsSize) : value.FactsSize;
        for (int i = 0; i < FactRowCount; i++)
        {
            factCaptions[i].fontSize = value.CaptionSize;
            factValues[i].fontSize = factsSize;
        }
        actionPill.ApplyMetrics(value);
        putBackPill.ApplyMetrics(value);
        excerpt.fontSize = value.ExcerptSize;
        tree.ApplyMetrics(value);

        cardBuilt = false;
        cardStale = true;
        treeTextsStale = true;
        excerptValid = false;
        // The page is as wide as the content column; the panel lays it out again with its height.
        Layout(new Vector2(value.ContentWidth, size.y));
        Stale = true;
    }

    // A crumb's label: centred with 8 units each side, in the crumb text size (set after the button's own metrics).
    private void ApplyCrumbMetrics(CarExplorerHudButton crumb)
    {
        if (crumb.Label == null) return;
        crumb.Label.fontSize = metrics.CrumbTextSize;
        crumb.Label.alignment = TextAlignmentOptions.Midline;
        CarExplorerHudStyle.Stretch(crumb.Label.rectTransform, 8f, 8f);
    }

    public void Layout(Vector2 value)
    {
        bool xr = metrics.Xr;
        float width = value.x > 0f ? value.x : metrics.ContentWidth;
        // Before the panel gave a height, the last one (or a modest one: Structure would like everything).
        float height = xr ? 448f : value.y > 0f ? value.y : size.y > 0f ? size.y : 360f;
        size = new Vector2(width, height);

        // Header: XR one row (crumbs, then the switch at the right); desktop two rows.
        float crumbArea = xr ? Mathf.Min(crumbWidth, width - 220f) : width;
        CarExplorerPageKit.Place(breadcrumb, 0f, 0f, crumbArea, metrics.CrumbHeight);
        if (xr)
        {
            CarExplorerPageKit.Place(aboutSegment, width - 208f, 0f, 104f, metrics.SegmentHeight);
            CarExplorerPageKit.Place(structureSegment, width - 104f, 0f, 104f, metrics.SegmentHeight);
        }
        else
        {
            float half = metrics.PillWidth;
            CarExplorerPageKit.Place(aboutSegment, 0f, 40f, half, metrics.SegmentHeight);
            CarExplorerPageKit.Place(structureSegment, half + metrics.PillGapX, 40f, half, metrics.SegmentHeight);
        }
        FitSegmentLabels();

        // About: the context line; the description, the facts and the footer follow (LayoutDescription).
        CarExplorerPageKit.Place(about, 0f, 0f, width, height);
        CarExplorerPageKit.Place(context, 0f, bodyTop, width, contextHeight);
        PlaceFooter();

        // Structure: the list down to the excerpt line.
        CarExplorerPageKit.Place(structure, 0f, 0f, width, height);
        float excerptTop = xr ? height - 28f : height - excerptHeight;
        float listHeight = Mathf.Max(metrics.RowHeight, excerptTop - 8f - bodyTop);
        CarExplorerPageKit.Place(tree.Panel, 0f, bodyTop, width, listHeight);
        tree.SetWidth(width);
        tree.SetViewportHeight(listHeight);
        CarExplorerPageKit.Place(excerpt, 0f, excerptTop, width, excerptHeight);

        if (crumbNodes.Count > 0) LayoutBreadcrumb();
        if (cardBuilt) LayoutDescription(false);
        if (cardBuilt) FitFooterLabels();
    }

    // The footer's pills at the card's foot, the shown ones from the left.
    private void PlaceFooter()
    {
        float top = size.y - footerHeight;
        float x = 0f;
        PlaceFooterPill(actionPill, actionShown, top, ref x);
        PlaceFooterPill(putBackPill, putBackShown, top, ref x);
    }

    private void PlaceFooterPill(CarExplorerHudButton pill, bool shown, float top, ref float x)
    {
        CarExplorerPageKit.SetActive(pill, shown);
        if (!shown) return;
        CarExplorerPageKit.Place(pill, x, top, footerWidth, footerHeight);
        x += footerSecondX;
    }

    public void Apply(HudChange changes, in HudSnapshot state)
    {
        last = state;
        ICarExplorerModel model = host.Model;
        if (model == null || !root.gameObject.activeInHierarchy)
        {
            Stale = true;
            return;
        }
        if (Stale)
        {
            Stale = false;
            changes = HudChange.All;
        }
        const HudChange texts = HudChange.Language | HudChange.Metrics;
        const HudChange path = HudChange.Root | HudChange.Path | HudChange.Selection;
        const HudChange rowStates = path | HudChange.Isolate | HudChange.Dropped | HudChange.View |
                                    HudChange.Abilities | texts;
        const HudChange card = path | HudChange.View | HudChange.Inspect | HudChange.Abilities | texts;
        // A new tree only for a new root: a page that was hidden keeps the rows the visitor opened and its scroll.
        if ((changes & HudChange.Root) != 0 && model.Root != treeRoot)
        {
            treeRoot = model.Root;
            tree.SetRoot(treeRoot);
        }
        if ((changes & texts) != 0)
        {
            ApplyTexts();
            treeTextsStale = true;
        }
        if ((changes & path) != 0) treePathStale = true;
        if ((changes & rowStates) != 0) treeStatesStale = true;
        if ((changes & card) != 0) cardStale = true;
        if ((changes & (path | texts | HudChange.Inspect)) != 0)
        {
            RebuildBreadcrumb(model);
            excerptValid = false;
        }
        RefreshShownPart(model, (changes & (HudChange.Selection | HudChange.Inspect)) != 0);
    }

    // The part of the page on show catches up; the other keeps its stale marks until it shows.
    private void RefreshShownPart(ICarExplorerModel model, bool selectionChanged)
    {
        if (structureShown)
        {
            if (treePathStale)
            {
                treePathStale = false;
                treeStatesStale = false;
                treeTextsStale = false;
                tree.SyncPath(model);
                tree.Reveal(model.Selected);
            }
            if (treeTextsStale)
            {
                treeTextsStale = false;
                treeStatesStale = false;
                tree.RefreshAll();
            }
            if (treeStatesStale)
            {
                treeStatesStale = false;
                tree.RefreshStates();
            }
            UpdateExcerpt(model);
        }
        else if (cardStale)
        {
            cardStale = false;
            RebuildCard(model, selectionChanged);
        }
    }

    public void Tick(float deltaTime)
    {
        if (!root.gameObject.activeInHierarchy) return;
        ICarExplorerModel model = host.Model;
        if (Stale && model != null) Apply(HudChange.All, last);
        Camera view = model != null ? model.ViewCamera : null;
        if (view != seenCamera)
        {
            seenCamera = view;
            tree.SetCamera(view);
        }
        // The card flashes in when its node changes.
        if (flashTime >= 0f)
        {
            flashTime += deltaTime;
            float t = Mathf.Clamp01(flashTime / CardFlashSeconds);
            aboutGroup.alpha = Mathf.Lerp(CardFlashFrom, 1f, t);
            if (t >= 1f) flashTime = -1f;
        }
    }

    public void CancelInteraction()
    {
        tree.CancelDrag();
        if (descriptionScrollbar.IsPressed) descriptionScrollbar.CancelPress();
        descriptionScroll.StopMovement();
    }

    // ------------------------------------------------------------------ texts

    private void ApplyTexts()
    {
        bool uzbek = host.Uzbek;
        aboutSegment.SetLabel(CarExplorerHudText.About.Get(uzbek), SegmentLabelWidth);
        structureSegment.SetLabel(CarExplorerHudText.StructureTab.Get(uzbek), SegmentLabelWidth);
        putBackPill.SetLabel(CarExplorerHudText.PutBack.Get(uzbek), footerWidth - 24f);
        crumbCache.Clear();
    }

    private float SegmentLabelWidth => (metrics.Xr ? 104f : metrics.PillWidth) - 16f;

    private void FitSegmentLabels()
    {
        if (aboutSegment.Label == null || structureSegment.Label == null) return;
        aboutSegment.SetLabel(aboutSegment.Label.text, SegmentLabelWidth);
        structureSegment.SetLabel(structureSegment.Label.text, SegmentLabelWidth);
    }

    private void FitFooterLabels()
    {
        if (actionPill.Label != null) actionPill.SetLabel(actionPill.Label.text, footerWidth - 24f);
        if (putBackPill.Label != null) putBackPill.SetLabel(putBackPill.Label.text, footerWidth - 24f);
    }

    // ------------------------------------------------------------------ breadcrumb

    private void RebuildBreadcrumb(ICarExplorerModel model)
    {
        crumbNodes.Clear();
        CarStructureNode target = model.Selected;
        IReadOnlyList<CarStructureNode> path = model.OpenPath;
        if (target == null && path != null && path.Count > 0) target = path[path.Count - 1];
        if (target == null) target = model.TakenOut;
        if (target == null) target = model.Root;
        for (CarStructureNode n = target; n != null; n = n.Parent) crumbNodes.Add(n);
        crumbNodes.Reverse();
        // Until the explorer has built its tree there is nothing to show.
        if (breadcrumb.gameObject.activeSelf != crumbNodes.Count > 0)
            breadcrumb.gameObject.SetActive(crumbNodes.Count > 0);
        while (crumbs.Count < crumbNodes.Count)
        {
            int index = crumbs.Count;
            CarExplorerHudButton crumb = CreateCrumb("Crumb " + index);
            crumb.ApplyMetrics(metrics);
            ApplyCrumbMetrics(crumb);
            crumb.Clicked = () => { if (index < crumbNodes.Count) host.NavigateTo(crumbNodes[index]); };
            crumb.PointerHovered = (pointer, on) => OnCrumbHover(index, pointer, on);
            crumbs.Add(crumb);
            crumbHovered.Add(null);
            TextMeshProUGUI separator = CarExplorerHudStyle.Text("Separator", breadcrumb, metrics.CrumbTextSize,
                CarExplorerHudStyle.TextTertiaryGlass, FontStyles.Normal, TextAlignmentOptions.Midline);
            separator.text = "\u203A";
            RectTransform separatorRect = separator.rectTransform;
            separatorRect.anchorMin = separatorRect.anchorMax = separatorRect.pivot = new Vector2(0f, 0.5f);
            separators.Add(separator);
        }
        for (int i = 0; i < crumbs.Count; i++)
        {
            bool used = i < crumbNodes.Count;
            if (crumbs[i].gameObject.activeSelf != used) crumbs[i].gameObject.SetActive(used);
            if (!used) continue;
            bool lastCrumb = i == crumbNodes.Count - 1;
            // The text is set by LayoutBreadcrumb, whole or fitted to the room it gets.
            FontStyles style = lastCrumb ? FontStyles.Bold : FontStyles.Normal;
            if (crumbs[i].Label.fontStyle != style) crumbs[i].Label.fontStyle = style;
            Color idle = lastCrumb ? CarExplorerHudStyle.TextPrimary : CarExplorerHudStyle.TextSecondaryGlass;
            if (crumbs[i].IdleContent != idle)
            {
                crumbs[i].IdleContent = idle;
                crumbs[i].Apply();
            }
            // The last crumb is the node in view.
            crumbs[i].Selected = lastCrumb;
            // A crumb that now shows another node under resting pointers hovers that node instead.
            CarStructureNode hovered = crumbHovered[i];
            if (hovered != null && hovered != crumbNodes[i])
            {
                crumbHovered[i] = crumbNodes[i];
                for (int p = 0; p < crumbs[i].HoverCount; p++)
                {
                    CarExplorerHudPointerInfo pointer = crumbs[i].HoverPointer(p);
                    host.HoverNode(hovered, pointer, false);
                    host.HoverNode(crumbNodes[i], pointer, true);
                }
            }
        }
        LayoutBreadcrumb();
    }

    // Each pointer over a crumb hovers its node (the HUD decides: the mouse at once, a ray after a dwell, a poke
    // never); a pointer leaving it lets go of the node the crumb showed.
    private void OnCrumbHover(int index, CarExplorerHudPointerInfo pointer, bool on)
    {
        if (index >= crumbHovered.Count || index >= crumbs.Count) return;
        if (on)
        {
            CarStructureNode node = index < crumbNodes.Count ? crumbNodes[index] : null;
            crumbHovered[index] = node;
            if (node != null) host.HoverNode(node, pointer, true);
            return;
        }
        CarStructureNode before = crumbHovered[index];
        if (before != null) host.HoverNode(before, pointer, false);
        if (crumbs[index].HoverCount == 0) crumbHovered[index] = null;
    }

    // Places the crumbs left to right in the breadcrumb's width; when they do not fit, the middle levels fold into
    // "..." (which goes to the deepest folded level). A middle crumb takes at most 40 % of the width; the last one (the
    // node in view) takes whatever room is left, and only then is its name cut, so that it still tells it from its
    // siblings ("Rocker Arm A... 5").
    private void LayoutBreadcrumb()
    {
        int count = crumbNodes.Count;
        if (count == 0) return;
        for (int i = 0; i < separators.Count; i++)
            if (separators[i].gameObject.activeSelf) separators[i].gameObject.SetActive(false);
        bool uzbek = host.Uzbek;
        float minimum = metrics.CrumbMinWidth;
        float maxWidth = breadcrumb.sizeDelta.x;
        float middleMax = Mathf.Max(minimum * 2f, maxWidth * 0.4f);
        crumbWidths.Clear();
        crumbNatural.Clear();
        for (int i = 0; i < count; i++)
        {
            bool lastCrumb = i == count - 1;
            float natural = Mathf.Max(minimum, NaturalWidth(crumbNodes[i], lastCrumb, uzbek));
            crumbNatural.Add(natural);
            crumbWidths.Add(lastCrumb ? natural : Mathf.Min(middleMax, natural));
        }
        float separatorWidth = metrics.Xr ? 20f : 16f;
        float ellipsisWidth = Mathf.Max(minimum, 36f);
        int foldEnd = 0; // crumbs [1, foldEnd) are folded
        float total = TotalWidth(1, count, separatorWidth, ellipsisWidth, out float lastWidth);
        while (total > maxWidth && foldEnd < count - 1)
        {
            foldEnd = foldEnd == 0 ? 2 : foldEnd + 1;
            if (foldEnd > count - 1) foldEnd = count - 1;
            total = TotalWidth(foldEnd, count, separatorWidth, ellipsisWidth, out lastWidth);
            if (foldEnd == count - 1) break;
        }
        // Still too wide: the vehicle (always the first crumb) gives way first, then the node in view.
        if (total > maxWidth && count > 1)
        {
            float shrink = Mathf.Min(total - maxWidth, Mathf.Max(0f, crumbWidths[0] - Mathf.Max(minimum, 72f)));
            crumbWidths[0] -= shrink;
            total -= shrink;
        }
        if (total > maxWidth) lastWidth = Mathf.Max(Mathf.Max(minimum, 72f), lastWidth - (total - maxWidth));

        float x = 0f;
        bool folded = foldEnd > 1;
        ellipsisTarget = folded ? crumbNodes[foldEnd - 1] : null;
        if (crumbEllipsis.gameObject.activeSelf != folded) crumbEllipsis.gameObject.SetActive(folded);
        int separatorIndex = 0;
        for (int i = 0; i < count; i++)
        {
            CarExplorerHudButton crumb = crumbs[i];
            if (folded && i >= 1 && i < foldEnd)
            {
                if (crumb.gameObject.activeSelf) crumb.gameObject.SetActive(false);
                if (i != 1) continue;
                PlaceSeparator(separatorIndex++, ref x, separatorWidth);
                PlaceCrumb(crumbEllipsis, ref x, ellipsisWidth);
                continue;
            }
            if (i > 0) PlaceSeparator(separatorIndex++, ref x, separatorWidth);
            float width = i == count - 1 ? lastWidth : crumbWidths[i];
            SetCrumbText(i, width, uzbek);
            PlaceCrumb(crumb, ref x, width);
        }
    }

    // The crumb's whole name width with its padding, cached per node, language, weight and size.
    private float NaturalWidth(CarStructureNode node, bool bold, bool uzbek)
    {
        float textSize = metrics.CrumbTextSize;
        if (crumbCache.TryGetValue(node, out CrumbText cached) && cached.Uzbek == uzbek && cached.Bold == bold &&
            Mathf.Approximately(cached.Size, textSize))
            return cached.Natural;
        crumbProbe.fontStyle = bold ? FontStyles.Bold : FontStyles.Normal;
        float natural = Mathf.Ceil(CarExplorerHudTree.Measure(crumbProbe, node.Name(uzbek))) + 16f;
        crumbCache[node] = new CrumbText
        {
            Uzbek = uzbek, Bold = bold, Size = textSize, Natural = natural, FitWidth = -1f, Fitted = null
        };
        return natural;
    }

    // The crumb's name, whole when its width allows, else fitted (the label has 8 units of padding each side).
    private void SetCrumbText(int index, float width, bool uzbek)
    {
        CarStructureNode node = crumbNodes[index];
        string text;
        if (width >= crumbNatural[index] - 0.5f)
        {
            text = node.Name(uzbek);
        }
        else
        {
            bool bold = index == crumbNodes.Count - 1;
            crumbCache.TryGetValue(node, out CrumbText cached);
            if (cached.Fitted != null && Mathf.Approximately(cached.FitWidth, width) && cached.Bold == bold &&
                cached.Uzbek == uzbek)
            {
                text = cached.Fitted;
            }
            else
            {
                crumbProbe.fontStyle = bold ? FontStyles.Bold : FontStyles.Normal;
                text = CarExplorerHudTree.FitName(crumbProbe, node, uzbek, width - 17f);
                cached.FitWidth = width;
                cached.Fitted = text;
                crumbCache[node] = cached;
            }
        }
        TextMeshProUGUI label = crumbs[index].Label;
        if (label != null) CarExplorerPageKit.SetText(label, text);
    }

    private float TotalWidth(int foldEnd, int count, float separatorWidth, float ellipsisWidth, out float lastWidth)
    {
        float total = 0f;
        lastWidth = crumbWidths[count - 1];
        for (int i = 0; i < count; i++)
        {
            if (foldEnd > 1 && i >= 1 && i < foldEnd)
            {
                if (i == 1) total += separatorWidth + ellipsisWidth;
                continue;
            }
            if (i > 0) total += separatorWidth;
            total += crumbWidths[i];
        }
        return total;
    }

    private void PlaceSeparator(int index, ref float x, float width)
    {
        TextMeshProUGUI separator = separators[index];
        if (!separator.gameObject.activeSelf) separator.gameObject.SetActive(true);
        separator.rectTransform.sizeDelta = new Vector2(width, metrics.CrumbHeight);
        separator.rectTransform.anchoredPosition = new Vector2(x, 0f);
        x += width;
    }

    private void PlaceCrumb(CarExplorerHudButton button, ref float x, float width)
    {
        if (!button.gameObject.activeSelf) button.gameObject.SetActive(true);
        var rect = (RectTransform)button.transform;
        rect.sizeDelta = new Vector2(width, metrics.CrumbHeight);
        rect.anchoredPosition = new Vector2(x, 0f);
        x += width;
    }

    // ------------------------------------------------------------------ card

    private void RebuildCard(ICarExplorerModel model, bool animate)
    {
        bool uzbek = host.Uzbek;
        CarStructureNode node = host.CardNode;
        CarStructureNode carRoot = model.Root;
        bool overview = node == null;
        CarStructureNode subject = node ?? carRoot;
        bool xrHint = host.IsXr;
        bool changedSubject = subject != cardSubject || overview != cardOverview;
        bool rebuildTexts = !cardBuilt || changedSubject || uzbek != cardUzbek || xrHint != cardXrHint;
        if (animate && cardBuilt && changedSubject && aboutGroup.alpha > 0.5f)
        {
            aboutGroup.alpha = CardFlashFrom;
            flashTime = 0f;
        }
        cardSubject = subject;
        cardOverview = overview;
        cardUzbek = uzbek;
        cardXrHint = xrHint;
        cardBuilt = true;

        // Context: the view's name on the overview, else "system - parent".
        string contextText = subject == null ? string.Empty
            : overview ? CarExplorerHudText.ViewNames[(int)model.View].Get(uzbek)
            : CarExplorerPageKit.Context(subject, uzbek);
        CarExplorerPageKit.SetText(context, contextText);

        // Footer: what to do with the node (take it out or apart), then the way back (put the unit back). The
        // overview has nothing to open, and its way back shows only while a unit is out.
        bool showAction = !overview;
        bool showPutBack = !overview || model.TakenOut != null;
        bool footerChanged = showAction != actionShown || showPutBack != putBackShown;
        actionShown = showAction;
        putBackShown = showPutBack;
        if (footerChanged) PlaceFooter();
        actionPill.Interactable = host.CanOpen(node);
        HudString openLabel = TakesOut(model, node) ? CarExplorerHudText.TakeOut : CarExplorerHudText.TakeApart;
        actionPill.SetLabel(openLabel.Get(uzbek), footerWidth - 24f);
        putBackPill.Interactable = model.TakenOut != null;

        if (rebuildTexts)
        {
            string text = subject == null ? string.Empty : subject.Description(uzbek) ?? string.Empty;
            if (overview)
            {
                string hint = (xrHint ? CarExplorerHudText.OverviewHintXr : CarExplorerHudText.OverviewHintDesktop)
                    .Get(uzbek);
                text = text.Length == 0 ? hint : text + "\n\n" + hint;
            }
            CarExplorerPageKit.SetText(description, text);
            SetFacts(subject, overview, uzbek);
            if (changedSubject) descriptionContent.anchoredPosition = Vector2.zero;
            LayoutDescription(true);
        }
        else if (footerChanged)
        {
            LayoutDescription(false);
        }
    }

    /// <summary>
    /// True when Open on the node would take its assembly out of the car (the label Take out), false when it takes
    /// the node apart where it is (Take apart).
    /// </summary>
    public static bool TakesOut(ICarExplorerModel model, CarStructureNode node)
    {
        CarStructureNode assembly = node;
        while (assembly != null && assembly.Kind != CarNodeKind.Assembly) assembly = assembly.Parent;
        return assembly == null || model == null || model.TakenOut != assembly;
    }

    // The facts, on a card rebuild only: the material; what a unit holds (units and parts; on the overview the car's
    // systems and parts); for a part, the unit it is in and its place among that unit's pieces. Three rows at most.
    private void SetFacts(CarStructureNode subject, bool overview, bool uzbek)
    {
        factCount = 0;
        if (subject != null && overview)
        {
            AddFact(CarExplorerHudText.Systems.Get(uzbek), subject.Children.Count.ToString());
            AddFact(CarExplorerHudText.Parts.Get(uzbek), subject.PartCount.ToString());
        }
        else if (subject != null)
        {
            if (!string.IsNullOrEmpty(subject.Material))
                AddFact(CarExplorerHudText.Material.Get(uzbek),
                    CarExplorerHudText.MaterialName(subject.Material, uzbek));
            int children = subject.Children.Count;
            if (children > 0)
                AddFact(CarExplorerHudText.Contains.Get(uzbek),
                    (children != subject.PartCount
                        ? children + CarExplorerHudText.UnitsSuffix.Get(uzbek) + "  \u00B7  "
                        : string.Empty) + subject.PartCount + CarExplorerHudText.PartsSuffix.Get(uzbek));
            // The unit above (the context line names the system): an assembly or a sub-assembly.
            CarStructureNode parent = subject.Parent;
            if (parent != null && parent.Kind >= CarNodeKind.Assembly)
                AddFact(KindName(parent.Kind, uzbek), parent.Name(uzbek));
            if (children == 0 && parent != null && parent.Children.Count > 1)
                AddFact(KindName(subject.Kind, uzbek),
                    (parent.Children.IndexOf(subject) + 1) + " / " + parent.Children.Count);
        }

        // The values start after the widest caption shown (at least factCaptionMin, at most 45 % of the width).
        CarExplorerPageKit.SetActive(factsBlock, factCount > 0);
        float widest = 0f;
        for (int i = 0; i < FactRowCount; i++)
        {
            bool shown = i < factCount;
            CarExplorerPageKit.SetActive(factRules[i], shown);
            CarExplorerPageKit.SetActive(factCaptions[i], shown);
            CarExplorerPageKit.SetActive(factValues[i], shown);
            if (shown) widest = Mathf.Max(widest, factCaptions[i].GetPreferredValues(factCaptions[i].text).x);
        }
        float width = size.x > 0f ? size.x : metrics.ContentWidth;
        factCaptionWidth = Mathf.Min(Mathf.Max(factCaptionMin, Mathf.Ceil(widest) + (metrics.Xr ? 24f : 16f)),
            width * 0.45f);
    }

    private void AddFact(string caption, string value)
    {
        if (factCount >= FactRowCount) return;
        CarExplorerPageKit.SetText(factCaptions[factCount], caption);
        CarExplorerPageKit.SetText(factValues[factCount], value);
        factCount++;
    }

    private static string KindName(CarNodeKind kind, bool uzbek)
    {
        HudString[] kinds = CarExplorerHudText.Kinds;
        int index = (int)kind;
        return index >= 0 && index < kinds.Length ? kinds[index].Get(uzbek) : string.Empty;
    }

    // The card from the top: the description as tall as its text (it scrolls only when the room down to the facts and
    // the footer is too small), the facts right under it, the footer pinned at the foot (PlaceFooter). A scrollbar
    // strip shows only when the description overflows. Measured once per text, language and size.
    private void LayoutDescription(bool textChanged)
    {
        float width = size.x > 0f ? size.x : metrics.ContentWidth;
        float factsHeight = factCount * factRowHeight;
        float bottom = actionShown || putBackShown ? size.y - footerHeight - footerGap : size.y;
        float available = Mathf.Max(0f, bottom - descriptionTop - (factCount > 0 ? factsGap + factsHeight : 0f));
        if (!textChanged && Mathf.Approximately(width, descriptionLayoutWidth) &&
            Mathf.Approximately(available, descriptionLayoutArea))
            return;
        descriptionLayoutWidth = width;
        descriptionLayoutArea = available;
        string text = description.text;
        if (textChanged || !Mathf.Approximately(width, descriptionFullWidth))
        {
            descriptionFullWidth = width;
            descriptionFull = MeasureDescription(text, width);
        }
        // A short desktop window still shows three lines of a longer text (the facts and the footer then overlap it
        // rather than hide it all).
        float floor = metrics.Xr ? 0f : Mathf.Min(minDescriptionHeight, descriptionFull);
        float shown = Mathf.Max(floor, Mathf.Min(descriptionFull, available));
        bool overflow = descriptionFull > shown + 1f;
        float textWidth = overflow ? width - barSpace : width;
        descriptionHeight = overflow ? MeasureDescription(text, textWidth) : descriptionFull;
        CarExplorerPageKit.Place(descriptionViewport, 0f, descriptionTop, width, shown);
        description.rectTransform.offsetMax = new Vector2(-(width - textWidth), 0f);
        descriptionContent.sizeDelta = new Vector2(0f, Mathf.Max(shown, descriptionHeight));
        if (descriptionScrollbar.gameObject.activeSelf != overflow)
            descriptionScrollbar.gameObject.SetActive(overflow);
        if (overflow)
        {
            RectTransform bar = (RectTransform)descriptionScrollbar.transform;
            CarExplorerPageKit.Place(bar, width - metrics.ScrollbarHit, descriptionTop, metrics.ScrollbarHit, shown);
            descriptionScrollbar.Refresh();
        }
        else
        {
            descriptionContent.anchoredPosition = Vector2.zero;
        }
        LayoutFacts(shown > 0f ? descriptionTop + shown + factsGap : descriptionTop, width);
        UpdatePreferredHeight(!structureShown);
    }

    // The facts' rows from `top`: a hairline over each, the caption at the left, the value from the caption column.
    private void LayoutFacts(float top, float width)
    {
        if (factCount == 0) return;
        CarExplorerPageKit.Place(factsBlock, 0f, top, width, factCount * factRowHeight);
        float valueX = factPad + factCaptionWidth;
        for (int i = 0; i < factCount; i++)
        {
            float y = i * factRowHeight;
            CarExplorerPageKit.Place(factRules[i], 0f, y, width, factRule);
            CarExplorerPageKit.Place(factCaptions[i], factPad, y + factRule, factCaptionWidth - 8f,
                factRowHeight - factRule);
            CarExplorerPageKit.Place(factValues[i], valueX, y + factRule, Mathf.Max(0f, width - valueX - factPad),
                factRowHeight - factRule);
        }
    }

    private float MeasureDescription(string text, float width)
    {
        if (string.IsNullOrEmpty(text) || width <= 0f) return 0f;
        return Mathf.Ceil(descriptionProbe.GetPreferredValues(text, width, 0f).y);
    }

    // The desktop panel hugs the card (up to the screen): its whole description, the facts and the footer; it takes
    // the whole height for Structure. The panel hears about a change only when the number differs.
    private void UpdatePreferredHeight(bool notify)
    {
        float height;
        if (metrics.Xr) height = 448f;
        else if (structureShown) height = 10000f;
        else
        {
            height = descriptionTop + descriptionFull;
            if (factCount > 0) height += (descriptionFull > 0f ? factsGap : 0f) + factCount * factRowHeight;
            if (actionShown || putBackShown) height += footerGap + footerHeight;
        }
        if (Mathf.Abs(height - preferredHeight) < 0.5f) return;
        preferredHeight = height;
        if (notify && !metrics.Xr) host.OnLayoutChanged();
    }

    // The card's one-line excerpt under the tree, cached per node and language.
    private void UpdateExcerpt(ICarExplorerModel model)
    {
        CarStructureNode node = host.CardNode;
        bool uzbek = host.Uzbek;
        if (excerptValid && node == excerptNode && uzbek == excerptUzbek) return;
        excerptValid = true;
        excerptNode = node;
        excerptUzbek = uzbek;
        CarExplorerPageKit.SetText(excerpt, CarExplorerPageKit.Excerpt(node, model.Root, uzbek));
    }
}

/// <summary>
/// Small helpers the panel's pages and the structure tree share: placing rects in a page's top-left space (y down),
/// texts assigned only when they differ, nested canvases with both raycasters, and the card's context and excerpt.
/// </summary>
internal static class CarExplorerPageKit
{
    // Longest excerpt handed to the text (it shows one line anyway).
    private const int ExcerptLimit = 240;

    private static readonly Vector2 TopLeft = new Vector2(0f, 1f);

    /// <summary>A rect anchored and pivoted at its parent's top-left corner.</summary>
    public static RectTransform Rect(string name, Transform parent) => CarExplorerHudStyle.Rect(name, parent, TopLeft);

    /// <summary>Places a rect by its top-left corner, `y` down from its parent's top edge.</summary>
    public static void Place(RectTransform rect, float x, float y, float width, float height)
    {
        if (rect.anchorMin != TopLeft || rect.anchorMax != TopLeft) rect.anchorMin = rect.anchorMax = TopLeft;
        if (rect.pivot != TopLeft) rect.pivot = TopLeft;
        rect.anchoredPosition = new Vector2(x, -y);
        rect.sizeDelta = new Vector2(width, height);
    }

    public static void Place(Component target, float x, float y, float width, float height) =>
        Place((RectTransform)target.transform, x, y, width, height);

    /// <summary>Assigns the text only when it differs (no re-layout and no re-batch otherwise).</summary>
    public static void SetText(TMP_Text text, string value)
    {
        value ??= string.Empty;
        if (text.text != value) text.text = value;
    }

    public static void SetActive(Component target, bool active)
    {
        if (target != null && target.gameObject.activeSelf != active) target.gameObject.SetActive(active);
    }

    public static void SetSprite(Image image, Sprite sprite)
    {
        if (image != null && image.sprite != sprite) image.sprite = sprite;
    }

    /// <summary>The value for XR (Touch), the desktop (Pointer) or a small window (PointerCompact).</summary>
    public static float Pick(in CarExplorerHudMetrics metrics, float xr, float pointer, float compact) =>
        metrics.Xr ? xr : metrics.RailIconsOnly ? compact : pointer;

    /// <summary>
    /// Gives the rect its own canvas (re-batched alone) with both raycasters, so it is hovered and pressed on the
    /// desktop dock and on the XR world canvas alike. Adds only what is missing.
    /// </summary>
    public static Canvas NestedCanvas(RectTransform rect)
    {
        GameObject target = rect.gameObject;
        Canvas canvas = target.GetComponent<Canvas>();
        if (canvas == null) canvas = target.AddComponent<Canvas>();
        if (target.GetComponent<GraphicRaycaster>() == null) target.AddComponent<GraphicRaycaster>();
        if (target.GetComponent<TrackedDeviceGraphicRaycaster>() == null)
            target.AddComponent<TrackedDeviceGraphicRaycaster>();
        return canvas;
    }

    /// <summary>A section caption: small bold capitals, spaced, in the blue text colour.</summary>
    public static TextMeshProUGUI Caption(string name, Transform parent)
    {
        TextMeshProUGUI caption = CarExplorerHudStyle.Text(name, parent, 12f, CarExplorerHudStyle.BlueText,
            FontStyles.Bold, TextAlignmentOptions.MidlineLeft);
        caption.characterSpacing = 8f;
        return caption;
    }

    /// <summary>"System - parent" for the card's context line.</summary>
    public static string Context(CarStructureNode node, bool uzbek)
    {
        if (node == null) return string.Empty;
        CarStructureNode parent = node.Parent;
        if (node.Kind == CarNodeKind.System) return parent != null ? parent.Name(uzbek) : string.Empty;
        string system = string.IsNullOrEmpty(node.SystemName) ? string.Empty
            : uzbek ? CarSystems.ToUzbek(node.SystemName) : node.SystemName;
        if (parent == null || parent.Kind <= CarNodeKind.System) return system;
        return string.IsNullOrEmpty(system) ? parent.Name(uzbek) : system + "  \u00B7  " + parent.Name(uzbek);
    }

    /// <summary>
    /// The card in one line: its context, ": ", then the start of its description (the text's own ellipsis ends it);
    /// with no card node, the car's description.
    /// </summary>
    public static string Excerpt(CarStructureNode node, CarStructureNode carRoot, bool uzbek)
    {
        if (node == null) return FirstLine(carRoot != null ? carRoot.Description(uzbek) : null);
        string context = Context(node, uzbek);
        string description = FirstLine(node.Description(uzbek));
        if (context.Length == 0) return description;
        if (description.Length == 0) return context;
        return context + ": " + description;
    }

    private static string FirstLine(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        int end = text.IndexOf('\n');
        if (end < 0) end = text.Length;
        end = Mathf.Min(end, ExcerptLimit);
        return end == text.Length ? text : text.Substring(0, end);
    }
}
