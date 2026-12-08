using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.UI;

/// <summary>
/// The Car Explorer panel: the glass frame with the rail (Adjust, Explore, Engineer, Options, and the help button at
/// its foot), the card's strip on top of the content column (Back, kind caption and status chip, name, fold, close),
/// one page at a time, and on the world canvas the grab bar, the zone a near grab of it is tested in and the hint line.
/// The same object serves the world canvas (XR and the floating desktop panel, the Touch metrics) and the desktop dock;
/// only the metrics differ (what a page offers follows ICarExplorerHudHost.IsXr). On the world canvas the panel folds
/// to its strip (SetFolded): a glass pill with the kind caption, the name and a chevron; a press anywhere on the pill,
/// or on the strip's fold chevron, asks the HUD to open or fold it (FoldRequested). Every page has its own nested
/// canvas with both raycasters, so a page's changes re-batch only that page and the panel moves between the screen and
/// the world canvas without swapping anything. Hidden pages (and every page while folded) are only marked stale and
/// catch up when shown.
/// </summary>
internal sealed class CarExplorerPanel
{
    private const int AdjustPage = 0;
    private const int ExplorePage = 1;
    private const int EngineerPage = 2;
    private const int OptionsPage = 3;
    private const int HelpPage = 4;
    private const int PageCount = 5;
    // HudSnapshot.Abilities bit of CanGoBack.
    private const int AbilityGoBack = 32;
    private const float PageFadeSeconds = 0.1f;
    // The desktop panel's one shadow: soft, 6 units down.
    private const int ShadowBlur = 16;
    private const float ShadowDrop = 6f;
    // XR elements outside the glass, in canvas units relative to the panel's bottom edge and centre line.
    private const float BarGap = 4f;
    private const float BarHitWidth = 280f;
    private const float BarHitHeight = 64f;
    private const float BarVisualWidth = 200f;
    private const float BarVisualHeight = 16f;
    private const float BarVisualTop = 20f;
    private const float NearZoneWidth = 360f;
    private const float NearZoneHeight = 104f;
    private const float HintLineTop = 76f;
    private const float HintLineHeight = 24f;
    // Kind caption, then the status chip 8 units after it.
    private const float ChipGap = 8f;
    private const float ChipPadding = 8f;
    // The fold chevron 8 units left of the close button's slot; on the pill, its text starts 28 units in and the
    // chevron keeps 12 units from the right edge.
    private const float FoldGap = 8f;
    private const float FoldedTextX = 28f;
    private const float FoldedInset = 12f;

    private const HudChange StripChanges = HudChange.Root | HudChange.Language | HudChange.Selection |
                                           HudChange.Path | HudChange.Inspect | HudChange.Isolate |
                                           HudChange.Dropped | HudChange.View | HudChange.Abilities |
                                           HudChange.Metrics;

    // Rail icons in the compact layout, by CarExplorerPanelTab.
    private static readonly string[] TabIcons = { "sliders", "info", "measure", "gear" };

    private readonly ICarExplorerHudHost host;
    private CarExplorerHudMetrics metrics;
    private HudSnapshot state;
    private bool hasState;

    private readonly Image shadow;
    private readonly CarExplorerHudGlass glass;
    private readonly CarExplorerHudGlass rim;
    private readonly CarExplorerHudButton[] tabs = new CarExplorerHudButton[4];
    private readonly Image badge;
    private readonly CarExplorerHudButton helpButton;
    private readonly CarExplorerHudButton back;
    private readonly CarExplorerHudButton close;
    private readonly CarExplorerHudButton fold;
    private readonly CarExplorerHudButton foldedHit;
    private readonly RectTransform caption;
    private readonly TextMeshProUGUI kindText;
    private readonly RectTransform chip;
    private readonly Image chipFill;
    private readonly TextMeshProUGUI chipText;
    private readonly TextMeshProUGUI nameText;
    private readonly TextMeshProUGUI nameProbe;
    private readonly Image divider;
    private readonly RectTransform pageArea;
    private readonly RectTransform[] pageRoots = new RectTransform[PageCount];
    private readonly CanvasGroup[] pageGroups = new CanvasGroup[PageCount];
    private readonly Vector2[] pageSizes = new Vector2[PageCount];
    private readonly CarExplorerPanelAdjust adjust;
    private readonly CarExplorerPanelExplore explore;
    private readonly CarExplorerPanelEngineer engineer;
    private readonly CarExplorerPanelOptions options;
    private readonly CarExplorerPanelHelp help;

    private CarExplorerPanelTab tab = CarExplorerPanelTab.Explore;
    private bool helpRequested;
    private bool badgeShown;
    private int visiblePage = -1;
    private int fadingPage = -1;
    private Vector2 pageSize;
    private float height;
    private bool rimActive;
    private bool folded;

    // The strip's fitted name, cached per node, language and width (fitting measures the text).
    private CarStructureNode nameNode;
    private bool nameUzbek;
    private float nameFittedWidth = -1f;
    private string nameFitted = string.Empty;
    private float nameRoom;
    private float captionRoom;
    private bool captionDirty = true;

    public CarExplorerPanel(ICarExplorerHudHost host, Transform parent)
    {
        this.host = host;
        metrics = host.Metrics;
        Root = CarExplorerHudStyle.Rect("Car Explorer Panel", parent);
        Group = CarExplorerHudStyle.Group(Root);

        shadow = CarExplorerHudStyle.Image("Shadow", Root, null, CarExplorerHudStyle.GlassShadow);
        glass = CarExplorerHudGlass.Create("Glass", Root, null, CarExplorerHudStyle.GlassTop,
            CarExplorerHudStyle.GlassBottom, true);
        CarExplorerHudStyle.Stretch(glass.rectTransform);
        rim = CarExplorerHudGlass.Create("Rim", Root, null, CarExplorerHudStyle.GlassRimTop,
            CarExplorerHudStyle.GlassRimBottom, false);
        CarExplorerHudStyle.Stretch(rim.rectTransform);
        // Folded, the whole pill opens the panel (under the texts and the chevron, over the glass).
        foldedHit = CarExplorerHudButton.Create("Open", Root, CarExplorerHudButton.Variant.Ghost, null,
            CarExplorerHudStyle.LabelSize);
        CarExplorerHudStyle.Stretch((RectTransform)foldedHit.transform);
        foldedHit.Clicked = () => FoldRequested?.Invoke(false);
        foldedHit.gameObject.SetActive(false);

        // The rail, top to bottom: Adjust, Explore, Engineer, Options; a press on the active pill does nothing.
        for (int i = 0; i < tabs.Length; i++)
        {
            var page = (CarExplorerPanelTab)i;
            tabs[i] = CarExplorerHudButton.CreateTab("Tab " + page, Root, CarExplorerHudText.Tabs[i].English,
                CarExplorerHudStyle.Icon(TabIcons[i]));
            tabs[i].Clicked = () => host.SetTab(page);
        }
        // The badge on the Explore pill: the selection changed while Explore was not shown.
        badge = CarExplorerHudStyle.Image("Badge", tabs[ExplorePage].transform, null, CarExplorerHudStyle.BlueDot);
        RectTransform badgeRect = badge.rectTransform;
        badgeRect.anchorMin = badgeRect.anchorMax = new Vector2(1f, 1f);
        badgeRect.pivot = new Vector2(0.5f, 0.5f);
        badge.gameObject.SetActive(false);
        helpButton = CarExplorerHudButton.CreateIcon("Help", Root, null, "?", true);
        helpButton.Clicked = () => host.SetHelp(!helpRequested);

        // The strip: the card's header on every tab.
        back = CarExplorerHudButton.CreateIcon("Back", Root, CarExplorerHudStyle.Icon("back"), null, false);
        back.Clicked = () => host.Model?.Back();
        close = CarExplorerHudButton.CreateIcon("Close", Root, CarExplorerHudStyle.Icon("close"), null, false);
        close.Clicked = () =>
        {
            // While the inspect camera frames a node the card is that node's: x ends the inspection too.
            if (CarExplorerInspect.Active) CarExplorerInspect.RequestExit();
            host.Model?.Select(null);
        };
        // World canvas only: folds the panel to its strip, and on the pill opens it again.
        fold = CarExplorerHudButton.CreateIcon("Fold", Root, CarExplorerHudStyle.Icon("chevron"), null, false);
        fold.Clicked = () => FoldRequested?.Invoke(!folded);
        caption = CarExplorerHudStyle.Rect("Caption", Root);
        kindText = CarExplorerHudStyle.Text("Kind", caption, CarExplorerHudStyle.CaptionSize,
            CarExplorerHudStyle.BlueText, FontStyles.Bold, TextAlignmentOptions.MidlineLeft);
        kindText.characterSpacing = 8f;
        SetTopLeft(kindText.rectTransform);
        chip = CarExplorerHudStyle.Rect("Status", caption);
        SetTopLeft(chip);
        chipFill = CarExplorerHudStyle.Image("Fill", chip, null, CarExplorerHudStyle.ControlIdle);
        CarExplorerHudStyle.Stretch(chipFill.rectTransform);
        chipText = CarExplorerHudStyle.Text("Text", chip, CarExplorerHudStyle.CaptionSize, CarExplorerHudStyle.BlueText,
            FontStyles.Bold, TextAlignmentOptions.Midline);
        chipText.characterSpacing = 4f;
        CarExplorerHudStyle.Stretch(chipText.rectTransform, ChipPadding, ChipPadding);
        chip.gameObject.SetActive(false);
        nameText = CarExplorerHudStyle.Text("Name", Root, CarExplorerHudStyle.TitleSize,
            CarExplorerHudStyle.TextPrimary, FontStyles.Bold, TextAlignmentOptions.MidlineLeft);
        // Never drawn: measures names for the strip (measuring the shown text would replace what it draws).
        nameProbe = CarExplorerHudStyle.Text("Measure", Root, CarExplorerHudStyle.TitleSize,
            CarExplorerHudStyle.Clear, FontStyles.Bold);
        nameProbe.enabled = false;
        divider = CarExplorerHudStyle.Image("Divider", Root, null, CarExplorerHudStyle.GlassDivider);

        // One nested canvas per page; only the shown one is active.
        pageArea = CarExplorerHudStyle.Rect("Pages", Root);
        pageRoots[AdjustPage] = CreatePageRoot("Adjust");
        pageRoots[ExplorePage] = CreatePageRoot("Explore");
        pageRoots[EngineerPage] = CreatePageRoot("Engineer");
        pageRoots[OptionsPage] = CreatePageRoot("Options");
        pageRoots[HelpPage] = CreatePageRoot("Help");
        for (int i = 0; i < PageCount; i++)
        {
            pageGroups[i] = CarExplorerHudStyle.Group(pageRoots[i]);
            pageRoots[i].gameObject.SetActive(false);
            pageSizes[i] = new Vector2(-1f, -1f);
        }
        adjust = new CarExplorerPanelAdjust(host, pageRoots[AdjustPage]);
        explore = new CarExplorerPanelExplore(host, pageRoots[ExplorePage]);
        engineer = new CarExplorerPanelEngineer(host, pageRoots[EngineerPage]);
        options = new CarExplorerPanelOptions(host, pageRoots[OptionsPage]);
        help = new CarExplorerPanelHelp(host, pageRoots[HelpPage]);
        for (int i = 0; i < PageCount; i++) SetStale(i, true);

        // XR only: the grab bar under the glass, the zone a near grab of it is tested in and the hint line under the
        // bar.
        GrabBar = CarExplorerHudGrabBar.Create("Grab Bar", Root);
        EnsureBarGraphics();
        NearGrabZone = CarExplorerHudStyle.Rect("Near Grab Zone", Root);
        HintLine = CarExplorerHudStyle.Rect("Hint Line", Root);
        SetTopLeft(GrabBar.transform as RectTransform);
        SetTopLeft(NearGrabZone);
        HintLine.anchorMin = HintLine.anchorMax = new Vector2(0f, 1f);
        HintLine.pivot = new Vector2(0.5f, 1f);

        ApplyMetrics(metrics);
        SetTab(tab);
    }

    /// <summary>The glass frame.</summary>
    public RectTransform Root { get; }
    /// <summary>The frame's CanvasGroup: the HUD fades the whole panel (presence, hidden panels) with it.</summary>
    public CanvasGroup Group { get; }
    public CarExplorerPanelTab Tab => tab;
    /// <summary>The help in the page area (on the world canvas).</summary>
    public bool HelpOpen => helpRequested && metrics.Xr;
    /// <summary>A slider, the tree's scroll or the bar drags.</summary>
    public bool DragActive =>
        adjust.DragActive || explore.DragActive || engineer.DragActive || options.DragActive || help.DragActive ||
        (GrabBar != null && GrabBar.Dragging);
    /// <summary>World canvas only (inactive in the desktop dock).</summary>
    public CarExplorerHudGrabBar GrabBar { get; }
    /// <summary>World canvas only.</summary>
    public RectTransform NearGrabZone { get; }
    /// <summary>World canvas only (the HUD shows its line in XR only).</summary>
    public RectTransform HintLine { get; }
    /// <summary>The Explore page (its tree and the About | Structure choice).</summary>
    public CarExplorerPanelExplore Explore => explore;
    /// <summary>The Engineer page (callouts, assembly, section, estimated data).</summary>
    public CarExplorerPanelEngineer Engineer => engineer;
    /// <summary>World canvas: true while the panel shows only its strip, as a pill.</summary>
    public bool Folded => folded;
    /// <summary>The frame's size in canvas units (the pill's while folded), from the last Layout.</summary>
    public Vector2 Size => Root.sizeDelta;
    /// <summary>
    /// The fold chevron or the pill was pressed: true asks to fold the panel, false to open it. The HUD decides.
    /// </summary>
    public System.Action<bool> FoldRequested;

    /// <summary>
    /// Desktop dock: the frame plus the shown page's preferred height (the HUD clamps it); world canvas: the fixed 560.
    /// </summary>
    public float PreferredHeight
    {
        get
        {
            if (metrics.Xr) return metrics.PanelMinHeight;
            float page = PagePreferredHeight(visiblePage);
            if (float.IsNaN(page) || page < 0f) page = 0f;
            return metrics.PageTop + Mathf.Min(page, 100000f) + metrics.Padding;
        }
    }

    /// <summary>
    /// Puts the panel on its canvas: docked at the top right of the screen canvas (the HUD sets the margin), or
    /// filling the world canvas.
    /// </summary>
    public void Mount(RectTransform parent, bool xr)
    {
        Root.SetParent(parent, false);
        Root.localScale = Vector3.one;
        Root.localRotation = Quaternion.identity;
        Vector2 anchor = xr ? new Vector2(0.5f, 0.5f) : Vector2.one;
        Root.anchorMin = Root.anchorMax = Root.pivot = anchor;
        Root.anchoredPosition3D = Vector3.zero;
    }

    /// <summary>
    /// World canvas only: shows just the strip as a pill (true) or the whole panel. The shown page's interaction ends
    /// first; the HUD lays the panel out again.
    /// </summary>
    public void SetFolded(bool value)
    {
        value &= metrics.Xr;
        if (folded == value) return;
        if (value && visiblePage >= 0) CancelPage(visiblePage);
        folded = value;
        ApplyFoldLook();
    }

    /// <summary>Cancels the hidden page's interaction; the new page fades in over 0.1 s.</summary>
    public void SetTab(CarExplorerPanelTab next)
    {
        tab = next;
        for (int i = 0; i < tabs.Length; i++) tabs[i].Selected = i == (int)next;
        ShowPages();
    }

    /// <summary>
    /// The help is open: on the world canvas it replaces the page area; in the desktop dock (the HUD's overlay) only
    /// the help button shows it as selected.
    /// </summary>
    public void SetHelpOpen(bool open)
    {
        helpRequested = open;
        helpButton.Selected = open;
        ShowPages();
    }

    public void ApplyMetrics(in CarExplorerHudMetrics next)
    {
        metrics = next;
        bool xr = next.Xr;
        int radius = next.PanelRadius;
        SetSprite(glass, CarExplorerHudStyle.Rounded(radius));
        SetSprite(rim, CarExplorerHudStyle.Rounded(radius, next.RimWidth));
        rim.Top = rimActive ? CarExplorerHudStyle.GlassRimActive : CarExplorerHudStyle.GlassRimTop;
        rim.Bottom = rimActive ? CarExplorerHudStyle.GlassRimActive : CarExplorerHudStyle.GlassRimBottom;
        rim.SetVerticesDirty();
        // No shadow quads in XR; one soft shadow under the desktop panel.
        shadow.gameObject.SetActive(!xr);
        if (!xr)
        {
            SetSprite(shadow, CarExplorerHudStyle.SoftShadow(radius, ShadowBlur));
            CarExplorerHudStyle.Stretch(shadow.rectTransform, -ShadowBlur, -ShadowBlur, -ShadowBlur + ShadowDrop,
                -ShadowBlur - ShadowDrop);
        }

        for (int i = 0; i < tabs.Length; i++) tabs[i].ApplyMetrics(next);
        helpButton.ApplyMetrics(next);
        back.ApplyMetrics(next);
        close.ApplyMetrics(next);
        fold.ApplyMetrics(next);
        foldedHit.ApplyMetrics(next);
        if (helpButton.Label != null)
        {
            helpButton.Label.fontSize = xr ? 22f : 18f;
            helpButton.Label.fontStyle = FontStyles.Bold;
        }
        float badgeSize = xr ? 14f : 10f;
        SetSprite(badge, CarExplorerHudStyle.Rounded(Mathf.RoundToInt(badgeSize * 0.5f)));
        badge.rectTransform.sizeDelta = new Vector2(badgeSize, badgeSize);
        float badgeInset = xr ? 16f : next.RailIconsOnly ? 7f : 10f;
        badge.rectTransform.anchoredPosition = new Vector2(-badgeInset, -badgeInset);

        kindText.fontSize = next.CaptionSize;
        chipText.fontSize = next.ChipTextSize;
        nameText.fontSize = next.NameSize;
        nameProbe.fontSize = next.NameSize;
        SetSprite(divider, CarExplorerHudStyle.Rounded(2));
        SetSprite(chipFill, CarExplorerHudStyle.Rounded(10));
        nameFittedWidth = -1f;
        captionDirty = true;

        GrabBar.gameObject.SetActive(xr);
        NearGrabZone.gameObject.SetActive(xr);
        GrabBar.ApplyMetrics(next);
        if (!xr) folded = false;
        ApplyFoldLook();

        adjust.ApplyMetrics(next);
        explore.ApplyMetrics(next);
        engineer.ApplyMetrics(next);
        options.ApplyMetrics(next);
        help.ApplyMetrics(next);
        for (int i = 0; i < PageCount; i++) pageSizes[i] = new Vector2(-1f, -1f);
        ApplyRailLabels(hasState ? state.Uzbek : host.Uzbek);
    }

    /// <summary>
    /// Sizes the frame and lays out its parts and the shown page: in the desktop dock the panel is as tall as the shown
    /// page wants, at least the metrics' minimum and at most `availableHeight`; on the world canvas it is the fixed 560.
    /// </summary>
    public void Layout(float availableHeight)
    {
        CarExplorerHudMetrics m = metrics;
        if (folded)
        {
            height = m.FoldedHeight;
            Root.sizeDelta = new Vector2(m.FoldedWidth, height);
            LayoutFolded(m);
            if (hasState) ApplyStrip();
            return;
        }
        height = m.Xr ? m.PanelMinHeight
            : Mathf.Min(Mathf.Max(PreferredHeight, m.PanelMinHeight), Mathf.Max(availableHeight, 160f));
        Root.sizeDelta = new Vector2(m.PanelWidth, height);
        LayoutFrame(m);
        pageSize = new Vector2(m.ContentWidth, Mathf.Max(0f, height - m.PageTop - m.Padding));
        if (visiblePage >= 0) LayoutPage(visiblePage);
        if (hasState) ApplyStrip();
    }

    /// <summary>Strip, badge, visible page; hidden pages are marked stale.</summary>
    public void Apply(HudChange changes, in HudSnapshot snapshot)
    {
        bool first = !hasState;
        state = snapshot;
        hasState = true;
        if (changes == HudChange.None) return;
        if (first || (changes & StripChanges) != 0) ApplyStrip();
        if (first || (changes & (HudChange.Language | HudChange.Metrics)) != 0) ApplyRailLabels(snapshot.Uzbek);
        if (!first && changes != HudChange.All && (changes & HudChange.Selection) != 0 && visiblePage != ExplorePage)
            SetBadge(true);
        for (int i = 0; i < PageCount; i++)
        {
            if (i != visiblePage)
            {
                SetStale(i, true);
                continue;
            }
            if (IsStale(i))
            {
                SetStale(i, false);
                if (i == HelpPage) help.Build(true, snapshot.InputSet);
                ApplyPage(i, HudChange.All);
                continue;
            }
            if (i == HelpPage && (changes & (HudChange.InputSet | HudChange.Metrics)) != 0)
                help.Build(true, snapshot.InputSet);
            ApplyPage(i, changes);
        }
    }

    /// <summary>Slider heartbeat, page fade, card flash, hover dwell (the pages' own Tick).</summary>
    public void Tick(float deltaTime)
    {
        if (fadingPage >= 0)
        {
            CanvasGroup group = pageGroups[fadingPage];
            group.alpha = Mathf.MoveTowards(group.alpha, 1f, deltaTime / PageFadeSeconds);
            if (group.alpha >= 1f) fadingPage = -1;
        }
        switch (visiblePage)
        {
            case AdjustPage: adjust.Tick(deltaTime); break;
            case ExplorePage: explore.Tick(deltaTime); break;
            case EngineerPage: engineer.Tick(deltaTime); break;
            case OptionsPage: options.Tick(deltaTime); break;
            case HelpPage: help.Tick(deltaTime); break;
        }
    }

    /// <summary>Every slider and drag ends once (the sliders' EndAdjust), the bar's drag too.</summary>
    public void CancelInteraction()
    {
        for (int i = 0; i < PageCount; i++) CancelPage(i);
        if (GrabBar != null && GrabBar.Dragging) GrabBar.CancelDrag();
    }

    /// <summary>The rim brightens while the panel is being moved.</summary>
    public void SetRimActive(bool active)
    {
        if (rimActive == active) return;
        rimActive = active;
        rim.Top = active ? CarExplorerHudStyle.GlassRimActive : CarExplorerHudStyle.GlassRimTop;
        rim.Bottom = active ? CarExplorerHudStyle.GlassRimActive : CarExplorerHudStyle.GlassRimBottom;
        rim.SetVerticesDirty();
    }

    // ------------------------------------------------------------------ pages

    private RectTransform CreatePageRoot(string name)
    {
        RectTransform root = CarExplorerHudStyle.Rect(name + " Page", pageArea);
        CarExplorerHudStyle.Stretch(root);
        root.gameObject.AddComponent<Canvas>();
        // Both raycasters: the mouse on the desktop dock, rays and pokes on the world canvas.
        root.gameObject.AddComponent<GraphicRaycaster>();
        root.gameObject.AddComponent<TrackedDeviceGraphicRaycaster>();
        return root;
    }

    // Shows the page the tab (or the open XR help) asks for: the others are deactivated at once (their interaction
    // ends first), the new one fades in and catches up if it went stale while hidden.
    private void ShowPages()
    {
        int next = HelpOpen ? HelpPage : (int)tab;
        if (next == ExplorePage) SetBadge(false);
        if (next == visiblePage) return;
        if (visiblePage >= 0)
        {
            CancelPage(visiblePage);
            pageRoots[visiblePage].gameObject.SetActive(false);
        }
        visiblePage = next;
        pageGroups[next].alpha = 0f;
        pageRoots[next].gameObject.SetActive(true);
        fadingPage = next;
        if (pageSize.x > 0f) LayoutPage(next);
        if (!hasState) return;
        if (next == HelpPage) help.Build(true, state.InputSet);
        if (IsStale(next) || next == HelpPage)
        {
            SetStale(next, false);
            ApplyPage(next, HudChange.All);
        }
    }

    private void LayoutPage(int page)
    {
        if (pageSizes[page] == pageSize) return;
        pageSizes[page] = pageSize;
        switch (page)
        {
            case AdjustPage: adjust.Layout(pageSize); break;
            case ExplorePage: explore.Layout(pageSize); break;
            case EngineerPage: engineer.Layout(pageSize); break;
            case OptionsPage: options.Layout(pageSize); break;
            case HelpPage: help.Layout(pageSize); break;
        }
    }

    private void ApplyPage(int page, HudChange changes)
    {
        switch (page)
        {
            case AdjustPage: adjust.Apply(changes, state); break;
            case ExplorePage: explore.Apply(changes, state); break;
            case EngineerPage: engineer.Apply(changes, state); break;
            case OptionsPage: options.Apply(changes, state); break;
            case HelpPage: help.Apply(changes, state); break;
        }
    }

    private void CancelPage(int page)
    {
        switch (page)
        {
            case AdjustPage: adjust.CancelInteraction(); break;
            case ExplorePage: explore.CancelInteraction(); break;
            case EngineerPage: engineer.CancelInteraction(); break;
            case OptionsPage: options.CancelInteraction(); break;
            case HelpPage: help.CancelInteraction(); break;
        }
    }

    private float PagePreferredHeight(int page)
    {
        switch (page)
        {
            case AdjustPage: return adjust.PreferredHeight;
            case ExplorePage: return explore.PreferredHeight;
            case EngineerPage: return engineer.PreferredHeight;
            case OptionsPage: return options.PreferredHeight;
            case HelpPage: return help.PreferredHeight;
            default: return 0f;
        }
    }

    private bool IsStale(int page)
    {
        switch (page)
        {
            case AdjustPage: return adjust.Stale;
            case ExplorePage: return explore.Stale;
            case EngineerPage: return engineer.Stale;
            case OptionsPage: return options.Stale;
            case HelpPage: return help.Stale;
            default: return false;
        }
    }

    private void SetStale(int page, bool stale)
    {
        switch (page)
        {
            case AdjustPage: adjust.Stale = stale; break;
            case ExplorePage: explore.Stale = stale; break;
            case EngineerPage: engineer.Stale = stale; break;
            case OptionsPage: options.Stale = stale; break;
            case HelpPage: help.Stale = stale; break;
        }
    }

    private void SetBadge(bool shown)
    {
        if (badgeShown == shown) return;
        badgeShown = shown;
        badge.gameObject.SetActive(shown);
    }

    // ------------------------------------------------------------------ frame

    // Rail, help button, strip, divider, page area and (XR) the bar, the near grab zone and the hint line, from the
    // metrics: canvas units, origin at the panel's top left, y down (section 2.1 and 2.2 of the panel's design).
    private void LayoutFrame(in CarExplorerHudMetrics m)
    {
        bool xr = m.Xr;
        for (int i = 0; i < tabs.Length; i++)
            Place((RectTransform)tabs[i].transform, m.Padding, m.Padding + i * (m.RailPillHeight + m.RailGap),
                m.RailWidth, m.RailPillHeight);
        float helpSize = xr ? m.StripButton : 36f;
        Place((RectTransform)helpButton.transform, m.Padding + (m.RailWidth - helpSize) * 0.5f,
            height - m.Padding - helpSize, helpSize, helpSize);

        float x = m.ContentX;
        float button = m.StripButton;
        float buttonY = m.Padding + (m.StripHeight - button) * 0.5f;
        Place((RectTransform)back.transform, x, buttonY, button, button);
        Place((RectTransform)close.transform, x + m.ContentWidth - button, buttonY, button, button);
        Place((RectTransform)fold.transform, x + m.ContentWidth - 2f * button - FoldGap, buttonY, button, button);
        float textX = x + (xr ? button + 12f : 48f);
        float nameRight = xr ? x + m.ContentWidth - 2f * button - FoldGap - 12f
            : x + (m.RailIconsOnly ? 284f : 320f);
        float room = Mathf.Max(40f, nameRight - textX);
        if (!Mathf.Approximately(room, captionRoom)) captionDirty = true;
        captionRoom = room;
        nameRoom = room;
        Place(caption, textX, m.Padding + 4f, room, xr ? 20f : 18f);
        Place(nameText.rectTransform, textX, m.Padding + (xr ? 26f : 22f), room, xr ? 32f : 30f);
        Place(divider.rectTransform, x, m.Padding + m.StripHeight + (xr ? 6f : 4f), m.ContentWidth, xr ? 2f : 1f);
        Place(pageArea, x, m.PageTop, m.ContentWidth, Mathf.Max(0f, height - m.PageTop - m.Padding));

        if (xr) LayoutUnder(m.PanelWidth);
    }

    // The pill: the kind caption over the name from 28 units in, the chevron at the right, the bar under it.
    private void LayoutFolded(in CarExplorerHudMetrics m)
    {
        float width = m.FoldedWidth;
        float button = m.StripButton;
        float buttonX = width - FoldedInset - button;
        Place((RectTransform)fold.transform, buttonX, (height - button) * 0.5f, button, button);
        float room = Mathf.Max(40f, buttonX - 12f - FoldedTextX);
        if (!Mathf.Approximately(room, captionRoom)) captionDirty = true;
        captionRoom = room;
        nameRoom = room;
        float top = Mathf.Max(0f, (height - 20f - 6f - 32f) * 0.5f);
        Place(caption, FoldedTextX, top, room, 20f);
        Place(nameText.rectTransform, FoldedTextX, top + 22f, room, 32f);
        LayoutUnder(width);
    }

    // World canvas: the grab bar and the near grab zone under the frame, the hint line under the bar.
    private void LayoutUnder(float width)
    {
        Place((RectTransform)GrabBar.transform, (width - BarHitWidth) * 0.5f, height + BarGap, BarHitWidth,
            BarHitHeight);
        Place(NearGrabZone, (width - NearZoneWidth) * 0.5f, height + BarGap, NearZoneWidth, NearZoneHeight);
        HintLine.anchoredPosition = new Vector2(width * 0.5f, -(height + HintLineTop));
        HintLine.sizeDelta = new Vector2(HintLine.sizeDelta.x, HintLineHeight);
    }

    // Open: the rail, the help button, Back, close, the divider and the pages; folded: the pill's hit area instead,
    // with the glass as a pill. The fold chevron (world canvas only) points up to fold and down to open.
    private void ApplyFoldLook()
    {
        bool open = !folded;
        bool xr = metrics.Xr;
        for (int i = 0; i < tabs.Length; i++) SetShown(tabs[i].gameObject, open);
        SetShown(helpButton.gameObject, open);
        SetShown(back.gameObject, open);
        SetShown(divider.gameObject, open);
        SetShown(pageArea.gameObject, open);
        SetShown(HintLine.gameObject, open && xr);
        SetShown(foldedHit.gameObject, folded);
        SetShown(fold.gameObject, xr);
        if (folded) SetShown(close.gameObject, false);
        if (fold.Icon != null) fold.Icon.rectTransform.localRotation = Quaternion.Euler(0f, 0f, folded ? -90f : 90f);
        int radius = folded ? metrics.FoldedRadius : metrics.PanelRadius;
        SetSprite(glass, CarExplorerHudStyle.Rounded(radius));
        SetSprite(rim, CarExplorerHudStyle.Rounded(radius, metrics.RimWidth));
        if (folded) SetSprite(foldedHit.Background, CarExplorerHudStyle.Rounded(radius));
        captionDirty = true;
        nameFittedWidth = -1f;
        if (open && hasState) ApplyStrip();
    }

    private static void SetShown(GameObject item, bool shown)
    {
        if (item.activeSelf != shown) item.SetActive(shown);
    }

    private void ApplyRailLabels(bool uzbek)
    {
        float room = metrics.RailWidth - 16f;
        for (int i = 0; i < tabs.Length; i++) tabs[i].SetLabel(CarExplorerHudText.Tabs[i].Get(uzbek), room);
    }

    // The strip shows the card's node (or VEHICLE and the car's name), one status chip, Back and close.
    private void ApplyStrip()
    {
        if (!hasState) return;
        bool uzbek = state.Uzbek;
        CarStructureNode card = host.CardNode;
        int kind = card != null ? Mathf.Clamp((int)card.Kind, 0, CarExplorerHudText.Kinds.Length - 1) : 0;
        bool changed = SetText(kindText, CarExplorerHudText.Kinds[kind].Get(uzbek));
        changed |= SetText(chipText, StatusText(uzbek));
        if (changed || captionDirty) LayoutCaption();
        SetText(nameText, FittedName(card ?? state.Root, uzbek));
        back.Interactable = (state.Abilities & AbilityGoBack) != 0;
        // The close button's slot stays when it is hidden, so nothing in the strip moves; the pill has none.
        bool closable = card != null && !folded;
        if (close.gameObject.activeSelf != closable) close.gameObject.SetActive(closable);
    }

    // The status chip, the first that applies: with a selection dropped, isolated, apart, out; without one the
    // isolation, else the view (none in the normal view).
    private string StatusText(bool uzbek)
    {
        CarStructureNode selected = state.Selected;
        if (selected != null)
        {
            if (state.SelectedDropped) return CarExplorerHudText.StatusDropped.Get(uzbek);
            if (selected == state.IsolatedNode) return CarExplorerHudText.StatusIsolated.Get(uzbek);
            if (host.IsApart(selected)) return CarExplorerHudText.StatusApart.Get(uzbek);
            if (IsOut(selected, state.TakenOut)) return CarExplorerHudText.StatusOut.Get(uzbek);
            return string.Empty;
        }
        if (state.IsolatedNode != null) return CarExplorerHudText.StatusIsolated.Get(uzbek);
        int view = Mathf.Clamp((int)state.View, 0, CarExplorerHudText.ViewChips.Length - 1);
        return CarExplorerHudText.ViewChips[view].Get(uzbek);
    }

    private static bool IsOut(CarStructureNode node, CarStructureNode takenOut)
    {
        if (takenOut == null) return false;
        for (CarStructureNode n = node; n != null; n = n.Parent)
            if (n == takenOut) return true;
        return false;
    }

    // The kind caption at its own width, then the chip 8 units after it (sized to its text), within the row.
    private void LayoutCaption()
    {
        captionDirty = false;
        float rowHeight = metrics.Xr ? 20f : 18f;
        float kindWidth = Mathf.Ceil(kindText.GetPreferredValues(kindText.text).x) + 2f;
        kindWidth = Mathf.Min(kindWidth, captionRoom);
        RectTransform kindRect = kindText.rectTransform;
        kindRect.anchoredPosition = Vector2.zero;
        kindRect.sizeDelta = new Vector2(kindWidth, rowHeight);
        bool shown = chipText.text.Length > 0;
        if (chip.gameObject.activeSelf != shown) chip.gameObject.SetActive(shown);
        if (!shown) return;
        float chipWidth = Mathf.Ceil(chipText.GetPreferredValues(chipText.text).x) + ChipPadding * 2f + 2f;
        float left = kindWidth + ChipGap;
        chipWidth = Mathf.Max(0f, Mathf.Min(chipWidth, captionRoom - left));
        chip.anchoredPosition = new Vector2(left, 0f);
        chip.sizeDelta = new Vector2(chipWidth, rowHeight);
    }

    private string FittedName(CarStructureNode node, bool uzbek)
    {
        if (node == null) return string.Empty;
        float width = nameRoom - 1f;
        if (node == nameNode && uzbek == nameUzbek && Mathf.Approximately(width, nameFittedWidth)) return nameFitted;
        nameNode = node;
        nameUzbek = uzbek;
        nameFittedWidth = width;
        nameFitted = CarExplorerHudTree.FitName(nameProbe, node, uzbek, width);
        return nameFitted;
    }

    // The bar's graphics when the widget's factory made none: a transparent hit area and a white capsule.
    private void EnsureBarGraphics()
    {
        var bar = (RectTransform)GrabBar.transform;
        if (GrabBar.Hit == null)
        {
            Image hit = CarExplorerHudStyle.Image("Hit", bar, CarExplorerHudStyle.Rounded(8),
                CarExplorerHudStyle.Clear, true);
            CarExplorerHudStyle.Stretch(hit.rectTransform);
            GrabBar.Hit = hit.rectTransform;
        }
        if (GrabBar.Visual != null) return;
        Image visual = CarExplorerHudStyle.Image("Visual", bar, CarExplorerHudStyle.Rounded(8),
            CarExplorerHudStyle.GrabBar);
        RectTransform rect = visual.rectTransform;
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 1f);
        rect.anchoredPosition = new Vector2(0f, -BarVisualTop);
        rect.sizeDelta = new Vector2(BarVisualWidth, BarVisualHeight);
        GrabBar.Visual = visual;
    }

    private static void SetSprite(Image image, Sprite sprite)
    {
        if (image.sprite != sprite) image.sprite = sprite;
        Image.Type type = sprite != null && sprite.border != Vector4.zero ? Image.Type.Sliced : Image.Type.Simple;
        if (image.type != type) image.type = type;
        image.pixelsPerUnitMultiplier = 1f;
    }

    private static bool SetText(TMP_Text text, string value)
    {
        if (text.text == value) return false;
        text.text = value;
        return true;
    }

    private static void SetTopLeft(RectTransform rect)
    {
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
    }

    // A rect at (x, y) from its parent's top left, y down.
    private static void Place(RectTransform rect, float x, float y, float width, float height)
    {
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
        rect.anchoredPosition = new Vector2(x, -y);
        rect.sizeDelta = new Vector2(width, height);
    }
}
