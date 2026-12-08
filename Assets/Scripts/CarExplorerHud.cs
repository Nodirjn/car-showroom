using System.Collections.Generic;
using TMPro;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.UI;

/// <summary>
/// The Car Explorer's information interface, built at runtime on ICarExplorerModel only. One panel serves both
/// platforms (CarExplorerPanel): a glass frame with a tab rail (Adjust, Explore, Engineer, Options), the card's strip
/// on top of every tab and one page at a time; the Engineer tab's callouts label the parts in the room
/// (CarExplorerCallouts). The panel always sits on a world-space canvas with the Touch metrics, placed by
/// CarExplorerPanelPlacement: in XR and on the desktop it stands in the room beside the car on the visitor's side,
/// outside the car's silhouette, turned toward the eye and scaled with its distance so it keeps one size in the view;
/// it stays put while the visitor turns the head or looks at parts and moves round the car only once the visitor has
/// walked round it or come much nearer or gone further. Where the car fills the view the panel folds to its strip, a
/// pill at the edge of the view; the strip's chevron, a press on the pill and C fold and open it by hand (the choice
/// lasts for the Play session). In XR it is moved with its grab bar (then it stays where it was put, under the XR
/// Origin), rays and fingertips pressing it; on the desktop it is used with the mouse (its help, H, opens in its page
/// area as in XR). The desktop keeps a screen-space overlay only for the key hint row and the eye button (I hides the
/// panel). DesktopScreenDock puts the
/// desktop panel back in the earlier flat dock at the top right of that overlay, with its own help overlay; small
/// windows (CarExplorerHudScaler.Compact) give the dock the compact metrics and the hint row its short sets.
/// The HUD owns the bootstrap (created when an explorer registers in CarExplorerModels; nothing is saved in the
/// scene), the binding and the allocation-free Refresh diff (HudSnapshot), presence near the car, the desktop keys,
/// the EventSystem, and the statics it publishes: PointerOverHud, HudSafeViewport (the desktop's free view beside the
/// panel), HudOccluder (the part of the XR view the panel covers) and, through CarExplorerHudPointer, HudHands.
/// </summary>
[DisallowMultipleComponent]
public sealed class CarExplorerHud : MonoBehaviour, ICarExplorerHudHost
{
    public const string RootName = "Car Explorer HUD";
    public const string ScreenCanvasName = "Car Explorer HUD (Screen)";
    public const string WorldCanvasName = "Car Explorer HUD (XR)";
    public const string EventSystemName = "Car Explorer HUD Event System";
    public const string CalloutsCanvasName = "Car Explorer HUD (Callouts)";

    // Desktop layout, in canvas units of the 1920 x 1080 reference; compact windows use tighter margins.
    private const float Margin = 24f;
    private const float Gap = 16f;
    private const float CompactMargin = 16f;
    private const float CompactGap = 12f;
    private const float HintHeight = 40f;
    private const float EyeWidth = 48f;
    private const float HelpWidth = 760f;
    private const float HelpTwoColumnWidth = 1160f;
    // The desktop help splits its rows into two columns on canvases shorter than this.
    private const float HelpTwoColumnsBelow = 900f;

    // The world canvas (XR and the desktop's floating panel): 840 x 560 units of 0.5 mm (0.42 x 0.28 m) at scale 1;
    // the placement scales it with its distance.
    private const float WorldUnit = 0.0005f;
    // The XR hint line scales down beyond this width.
    private const float HintLineMaxWidth = 1040f;
    // XR: the occluder grows by this much of the viewport; a near grab of the bar starts within this depth (canvas
    // units) of the bar's plane.
    private const float OccluderGrowth = 0.02f;
    private const float NearGrabDepth = 60f;
    // The editor's XR preview puts the panel this far in front of the view camera.
    private const float PreviewDistance = 0.47f;
    // A ray highlights the node under it after resting on its row or crumb this long; the mouse at once.
    private const float RayHoverDwell = 0.15f;
    private const int HoverPairCount = 4;
    // The one-pointer HoverNode(node) counts as the mouse with this id.
    private const int LegacyHoverPointer = int.MinValue + 1;

    // The panel shows near the car (with hysteresis), and whenever the visitor is engaged with the explorer.
    private const float NearDistance = 8f;
    private const float FarDistance = 9.5f;

    // Changes after which sizes may differ (texts, the shown page, the hint set).
    private const HudChange LayoutChanges = HudChange.Root | HudChange.Language | HudChange.Selection |
                                            HudChange.Path | HudChange.Inspect | HudChange.InputSet |
                                            HudChange.Metrics | HudChange.Tab;

    private static CarExplorerHud instance;
    // The visitor's choices last for the Play session.
    private static bool panelsHidden;
    private static bool panelFolded;
    private static CarExplorerPanelTab activeTab = CarExplorerPanelTab.Explore;
    // The callouts: -1 follows the explorer's state (on while something is exploded, out or apart), 0 off, 1 on (the
    // visitor's choice, until the explorer is back at rest).
    private static int calloutsChoice = -1;

    /// <summary>
    /// True puts the desktop panel back in the earlier flat dock at the top right of the screen overlay (with the
    /// Pointer metrics and the help overlay); false, the default, floats it in the room. Read once per frame; reset
    /// for every Play session.
    /// </summary>
    public static bool DesktopScreenDock;

#if UNITY_EDITOR
    /// <summary>
    /// Editor only, for checks that render the XR layout without a headset: while true and XR is not running, the
    /// panel is laid out with the Touch metrics on the world canvas, 0.47 m in front of the view camera and facing
    /// it. False changes nothing.
    /// </summary>
    public static bool EditorPreviewXrLayout;

    /// <summary>
    /// Editor only, with EditorPreviewXrLayout: the preview's panel turned this many degrees to the right of the view
    /// (round the eye), where the XR satellite would stand beside the car; 0, the default, centres it.
    /// </summary>
    public static float EditorPreviewPanelYaw;
#endif

    private ICarExplorerModel model;
    private bool built;
    private bool dirty;
    private bool layoutDirty;
    private bool relayouting;
    private bool modeApplied;
    // The panel is on the world canvas: XR, the editor's preview of it, or the desktop's floating panel.
    private bool worldLayout;
    // XR proper (model.IsXr) when the mode was applied.
    private bool xrActive;
    // The editor's preview of the XR layout (EditorPreviewXrLayout on the desktop) when the mode was applied.
    private bool previewActive;
    // The desktop's floating panel: the world canvas beside the view camera, the desktop's keys and tools.
    private bool floating;
    private CarExplorerHudMetrics metrics = CarExplorerHudMetrics.Pointer;
    private bool compact;
    private HudChange pendingChanges;

    private Canvas screenCanvas;
    private RectTransform screenRoot;
    private CarExplorerHudScaler scaler;
    private CarExplorerHudHover screenHover;
    private Canvas worldCanvas;
    private RectTransform worldRect;
    private CarExplorerHudHover worldHover;
    private CarExplorerPanel panel;
    private CarExplorerHudFader panelFader;
    private CarExplorerPanelPlacement placement;
    private CarExplorerCallouts callouts;
    // The vehicle's estimated mass has been measured (asked for once per frame from the bind until it is).
    private bool massWarm;
    private readonly Vector3[] cornerBuffer = new Vector3[4];
    private readonly CarExplorerHudXrRig xrRig = new CarExplorerHudXrRig();
    private Vector2 lastScreenSize;
    private bool exploreShown;

    // The desktop hint row and the eye button; the XR hint line under the grab bar.
    private RectTransform hintPanel;
    private HintRow screenHint;
    private CarExplorerHudFader hintFader;
    private RectTransform xrHintRoot;
    private HintRow xrHint;
    private HudKey[] hintSet;
    private bool hintUzbek;
    private int tabHintIndex = -1;
    private bool cursorLocked;
    private RectTransform panelsButtonPanel;
    private CarExplorerHudButton panelsButton;
    private CarExplorerHudFader panelsButtonFader;

    // The desktop help overlay (XR shows the help in the panel's page area).
    private RectTransform helpRoot;
    private RectTransform helpPanel;
    private readonly RectTransform[] helpColumns = new RectTransform[2];
    private TextMeshProUGUI helpTitle;
    private TextMeshProUGUI helpSection;
    private TextMeshProUGUI helpFooter;
    private readonly List<RectTransform> helpRows = new List<RectTransform>();
    private readonly List<TextMeshProUGUI> helpKeys = new List<TextMeshProUGUI>();
    private readonly List<TextMeshProUGUI> helpActions = new List<TextMeshProUGUI>();
    private CarExplorerHudFader helpFader;
    private bool helpOpen;
    private int helpRowsUsed;
    private int helpSplit = -1;

    // What the HUD last showed, so a Changed event only rebuilds what differs.
    private bool stateValid;
    private HudSnapshot last;
    private readonly List<CarStructureNode> lastOpenPath = new List<CarStructureNode>();
    private readonly List<CarStructureNode> crumbNodes = new List<CarStructureNode>();

    // Presence.
    private Transform carRoot;
    private Vector3 carCentre;
    // The placement's plan the fold was last decided for, and whether the visitor opened the tucked pill by hand
    // (until the next plan).
    private int foldPlan = -1;
    private bool tuckOpened;
    private bool near = true;
    private bool panelShown = true;
    private bool snapPending;

    // XR: the rig, the canvases' camera, drags of the bar and near grabs.
    private float xrSince;
    private float nextEventSystemCheck;
    private GameObject ownEventSystem;
    private Camera canvasCamera;
    private Camera originCamera;
    private Transform rigOrigin;
    private readonly List<Canvas> canvasBuffer = new List<Canvas>();
    private bool detachPending;
    private bool barDragging;
    private int nearGrabber = -1;
    private CarExplorerHands nearHand;
    private bool dragLook;
    private CarExplorerPanelPlacement.Mode lastMode = CarExplorerPanelPlacement.Mode.Auto;

    // Nodes under the pointers (tree rows, crumbs), at most one per pointer: the latest live one is highlighted.
    private struct HoverPair
    {
        public bool Used;
        public bool Live;
        public bool Ray;
        public int Pointer;
        public int Order;
        public float Since;
        public CarStructureNode Node;
    }

    private readonly HoverPair[] hoverPairs = new HoverPair[HoverPairCount];
    private int hoverOrder;
    private CarStructureNode highlighted;

    /// <summary>The HUD in the scene, or null before an explorer registers.</summary>
    public static CarExplorerHud Instance => instance;

    /// <summary>True while the HUD draws the desktop key hint, so the walkthrough leaves its own out.</summary>
    public static bool DrawsDesktopHint =>
        instance != null && instance.isActiveAndEnabled && instance.model != null && !instance.model.IsXr &&
        !PreviewXr;

    /// <summary>
    /// True while the HUD's help overlay covers the screen (the walkthrough hides its crosshair): the docked desktop
    /// panel's help only; the floating panel shows its help in its page area.
    /// </summary>
    public static bool HelpShown => DrawsDesktopHint && instance.helpOpen && !instance.worldLayout;

    public ICarExplorerModel Model => model;
    public bool Uzbek => model != null && model.Uzbek;
    /// <summary>
    /// True while the panel shows the XR controls and tools (controllers or hands, Follow me, Return parts): in XR and
    /// in the editor's preview of it. The desktop's floating panel has the same sizes (Metrics.Xr) on the same world
    /// canvas, with the desktop's keys and tools.
    /// </summary>
    public bool IsXr => xrActive || previewActive;
    /// <summary>True while the desktop panel floats in the room beside the view camera (not docked, not XR).</summary>
    public bool Floating => floating;
    /// <summary>
    /// The panel's sizes: Touch on the world canvas (XR and the floating desktop panel), Pointer or PointerCompact in
    /// the desktop dock.
    /// </summary>
    public CarExplorerHudMetrics Metrics => metrics;
    /// <summary>The Explore page's structure tree.</summary>
    public CarExplorerHudTree Tree => panel != null ? panel.Explore.Tree : null;
    /// <summary>
    /// The node whose card is shown: the inspected node while the inspect camera is on, else the selection.
    /// </summary>
    public CarStructureNode CardNode => model == null ? null : InspectTarget() ?? model.Selected;
    /// <summary>The breadcrumb's nodes, vehicle first (for tests).</summary>
    public IReadOnlyList<CarStructureNode> CrumbNodes => crumbNodes;
    /// <summary>The keys the hint line shows (for tests).</summary>
    public IReadOnlyList<HudKey> HintKeys => hintSet;
    public Canvas ScreenCanvas => screenCanvas;
    public Canvas WorldCanvas => worldCanvas;
    public bool HelpOpen => helpOpen;
    /// <summary>True while the visitor has hidden the desktop panel (I); kept for the Play session.</summary>
    public bool PanelsHidden => panelsHidden;
    /// <summary>True while the desktop dock uses the compact layout (a small window).</summary>
    public bool Compact => compact && !worldLayout;
    /// <summary>
    /// True while the Explore tab shows Structure (the tree) instead of About; the Explore page keeps the choice for
    /// the Play session.
    /// </summary>
    public bool TreeOpen => panel != null && panel.Explore.StructureShown;
    /// <summary>The panel's tab; the choice lasts for the Play session.</summary>
    public CarExplorerPanelTab ActiveTab => activeTab;
    /// <summary>True while the XR panel stays where the visitor put it (not beside the car).</summary>
    public bool PanelPlaced =>
        xrActive && placement != null && placement.State == CarExplorerPanelPlacement.Mode.Placed;
    /// <summary>
    /// World canvas: true while the panel shows only its strip, as a pill (folded by hand, or tucked because the car
    /// fills the view).
    /// </summary>
    public bool PanelFolded => panel != null && panel.Folded;
    /// <summary>True while the visitor has folded the panel by hand; kept for the Play session.</summary>
    public bool PanelFoldedByHand => panelFolded;
    /// <summary>
    /// True while the panel stands beside the car and its plan has tucked it (the car fills the view); it folds unless
    /// the visitor opened it by hand.
    /// </summary>
    public bool PanelTucked => placement != null && (xrActive || floating) && placement.Tucked;
    /// <summary>How many times the panel's spot beside the car was planned (for tests).</summary>
    public int PanelPlans => placement != null ? placement.PlanCount : 0;

    private static bool PreviewXr
    {
        get
        {
#if UNITY_EDITOR
            return EditorPreviewXrLayout;
#else
            return false;
#endif
        }
    }

    private float DesktopMargin => compact ? CompactMargin : Margin;
    private float DesktopGap => compact ? CompactGap : Gap;
    // The screen overlay's own sizes (the hint row, the eye, the dock): Pointer, or PointerCompact in a small window.
    private CarExplorerHudMetrics ScreenMetrics =>
        compact ? CarExplorerHudMetrics.PointerCompact : CarExplorerHudMetrics.Pointer;

    // ------------------------------------------------------------------ creation

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        CarExplorerModels.CurrentChanged -= OnCurrentModelChanged;
        CarExplorerModels.PointerOverHud = false;
        instance = null;
        panelsHidden = false;
        panelFolded = false;
        activeTab = CarExplorerPanelTab.Explore;
        calloutsChoice = -1;
        DesktopScreenDock = false;
#if UNITY_EDITOR
        EditorPreviewXrLayout = false;
        EditorPreviewPanelYaw = 0f;
#endif
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Hook()
    {
        CarExplorerModels.CurrentChanged -= OnCurrentModelChanged;
        CarExplorerModels.CurrentChanged += OnCurrentModelChanged;
        OnCurrentModelChanged();
    }

    private static void OnCurrentModelChanged()
    {
        ICarExplorerModel current = CarExplorerModels.Current;
        if (instance == null)
        {
            if (current == null) return;
            instance = new GameObject(RootName).AddComponent<CarExplorerHud>();
        }
        instance.Bind(current);
    }

    private void Awake()
    {
        if (instance != null && instance != this)
        {
            Destroy(gameObject);
            return;
        }
        instance = this;
        Build();
        CarExplorerInspect.ActiveChanged += OnModelChanged;
    }

    private void OnDestroy()
    {
        CarExplorerInspect.ActiveChanged -= OnModelChanged;
        if (model != null)
        {
            EndInteraction();
            model.Changed -= OnModelChanged;
        }
        model = null;
        // The world canvas may still hang under the XR Origin; it goes with the HUD (no reparenting while the
        // hierarchy is being destroyed).
        if (worldRect != null && worldRect.parent != transform) Destroy(worldRect.gameObject);
        if (instance == this)
        {
            instance = null;
            CarExplorerHudPointer.ClearPresses();
            CarExplorerModels.PointerOverHud = false;
            CarExplorerModels.HudSafeViewport = new Rect(0f, 0f, 1f, 1f);
            CarExplorerModels.HudOccluder = Rect.zero;
        }
    }

    private void Bind(ICarExplorerModel next)
    {
        if (model == next) return;
        if (model != null)
        {
            // The old model's gestures end before it is unhooked (the sliders call its EndAdjust).
            EndInteraction();
            model.Changed -= OnModelChanged;
        }
        ResetWorld(true);
        model = next;
        stateValid = false;
        massWarm = false;
        callouts?.Reset();
        pendingChanges = HudChange.All;
        lastOpenPath.Clear();
        crumbNodes.Clear();
        if (model != null) model.Changed += OnModelChanged;
        dirty = true;
        modeApplied = false;
        bool live = model != null;
        if (screenCanvas != null) screenCanvas.gameObject.SetActive(live);
        CarExplorerModels.PointerOverHud = false;
        CarExplorerModels.HudSafeViewport = new Rect(0f, 0f, 1f, 1f);
        CarExplorerModels.HudOccluder = Rect.zero;
        // Only a live model needs the car; on unregister (the explorer's OnDisable, also while the scene unloads)
        // GameObject.Find would assert.
        if (live) FindCar();
    }

    private void OnModelChanged() => dirty = true;

    private void FindCar()
    {
        GameObject car = GameObject.Find("CarConcept");
        carRoot = car != null ? car.transform : null;
        if (carRoot == null) return;
        // The car's rest centre, once: it decides when the panel shows.
        var renderers = carRoot.GetComponentsInChildren<Renderer>();
        bool any = false;
        Bounds bounds = new Bounds(carRoot.position, Vector3.zero);
        foreach (Renderer renderer in renderers)
        {
            if (!renderer.enabled) continue;
            if (!any) { bounds = renderer.bounds; any = true; }
            else bounds.Encapsulate(renderer.bounds);
        }
        carCentre = any ? bounds.center : carRoot.position;
        if (!any) bounds = new Bounds(carCentre, Vector3.one);
        // The rest box is also what the panel stands beside.
        placement.SetCar(carRoot, bounds);
    }

    private void Build()
    {
        if (built) return;
        built = true;

        var screenObject = new GameObject(ScreenCanvasName, typeof(RectTransform));
        screenObject.layer = CarExplorerHudStyle.UiLayer;
        screenObject.transform.SetParent(transform, false);
        screenCanvas = screenObject.AddComponent<Canvas>();
        screenCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
        screenCanvas.sortingOrder = 40;
        scaler = screenObject.AddComponent<CarExplorerHudScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
        scaler.matchWidthOrHeight = 0.5f;
        screenObject.AddComponent<GraphicRaycaster>();
        screenHover = screenObject.AddComponent<CarExplorerHudHover>();
        screenRoot = (RectTransform)screenObject.transform;

        var worldObject = new GameObject(WorldCanvasName, typeof(RectTransform));
        worldObject.layer = CarExplorerHudStyle.UiLayer;
        worldObject.transform.SetParent(transform, false);
        worldCanvas = worldObject.AddComponent<Canvas>();
        worldCanvas.renderMode = RenderMode.WorldSpace;
        worldRect = (RectTransform)worldObject.transform;
        worldRect.pivot = new Vector2(0.5f, 0.5f);
        worldRect.sizeDelta = new Vector2(CarExplorerHudMetrics.Touch.PanelWidth,
            CarExplorerHudMetrics.Touch.PanelMinHeight);
        worldRect.localScale = Vector3.one * WorldUnit;
        worldObject.AddComponent<CanvasScaler>().dynamicPixelsPerUnit = 2f;
        // Both raycasters, as on every nested canvas of the panel: rays and pokes, and the desktop's mouse.
        worldObject.AddComponent<TrackedDeviceGraphicRaycaster>();
        worldObject.AddComponent<GraphicRaycaster>();
        worldHover = worldObject.AddComponent<CarExplorerHudHover>();
        worldObject.SetActive(false);
        placement = new CarExplorerPanelPlacement(worldRect, WorldUnit, CarExplorerHudMetrics.Touch.PanelWidth,
            CarExplorerHudMetrics.Touch.FoldedWidth);

        metrics = CarExplorerHudMetrics.Pointer;
        panel = new CarExplorerPanel(this, screenRoot);
        panel.Mount(screenRoot, false);
        panelFader = new CarExplorerHudFader(panel.Group, true);
        panel.GrabBar.DragBegan = OnBarDragBegan;
        panel.GrabBar.Dragged = OnBarDragged;
        panel.GrabBar.DragEnded = OnBarDragEnded;
        panel.FoldRequested = SetPanelFolded;
        panel.SetTab(activeTab);
        exploreShown = panel.Explore.StructureShown;

        BuildHint();
        BuildPanelsButton();
        BuildHelp();
        callouts = new CarExplorerCallouts(this, transform);
        placement.SetCoverRect(panel.NearGrabZone);
        screenObject.SetActive(model != null);
    }

    // ------------------------------------------------------------------ hint, eye button, help

    private void BuildHint()
    {
        hintPanel = CarExplorerHudStyle.Rect("Hint", screenRoot);
        hintPanel.anchorMin = hintPanel.anchorMax = Vector2.zero;
        hintPanel.pivot = new Vector2(0.5f, 0f);
        AddGlass(hintPanel, 14, 1f, false);
        screenHint = new HintRow(CarExplorerHudStyle.Rect("Keys", hintPanel, new Vector2(0.5f, 0.5f)));
        hintFader = new CarExplorerHudFader(CarExplorerHudStyle.Group(hintPanel), false);
        hintFader.Group.blocksRaycasts = false;

        // XR: a line of the same keys under the grab bar, on a glass capsule so it reads against the showroom.
        xrHintRoot = CarExplorerHudStyle.Rect("Line", panel.HintLine);
        CarExplorerHudStyle.Stretch(xrHintRoot);
        CarExplorerHudGlass back = CreateGlass("Glass", xrHintRoot, CarExplorerHudStyle.Rounded(16),
            CarExplorerHudStyle.GlassTop, CarExplorerHudStyle.GlassBottom, false);
        CarExplorerHudStyle.Stretch(back.rectTransform, 0f, 0f, -4f, -4f);
        xrHint = new HintRow(CarExplorerHudStyle.Rect("Keys", xrHintRoot, new Vector2(0.5f, 0.5f)));
    }

    // The eye at the bottom right: hides the panel (I) and shows it again; the hint stays.
    private void BuildPanelsButton()
    {
        panelsButtonPanel = CarExplorerHudStyle.Rect("Panels Toggle", screenRoot, new Vector2(1f, 0f));
        AddGlass(panelsButtonPanel, 14, 1f, true);
        panelsButtonPanel.sizeDelta = new Vector2(EyeWidth, HintHeight);
        panelsButton = CarExplorerHudButton.CreateIcon("Toggle", panelsButtonPanel, CarExplorerHudStyle.Icon("eye"),
            null, false);
        CarExplorerHudStyle.Stretch((RectTransform)panelsButton.transform, 4f, 4f, 4f, 4f);
        if (panelsButton.Icon != null) panelsButton.Icon.rectTransform.sizeDelta = new Vector2(24f, 24f);
        panelsButton.Clicked = () => SetPanelsHidden(!panelsHidden);
        panelsButtonFader = new CarExplorerHudFader(CarExplorerHudStyle.Group(panelsButtonPanel), true);
        HideAtOnce(panelsButtonFader);
        ApplyPanelsButton();
    }

    private void ApplyPanelsButton()
    {
        if (panelsButton.Icon != null)
            panelsButton.Icon.sprite = CarExplorerHudStyle.Icon(panelsHidden ? "eye-off" : "eye");
        panelsButton.Selected = panelsHidden;
    }

    private void BuildHelp()
    {
        helpRoot = CarExplorerHudStyle.Rect("Help", screenRoot);
        CarExplorerHudStyle.Stretch(helpRoot);
        Image dim = CarExplorerHudStyle.Image("Dim", helpRoot, null, CarExplorerHudStyle.Dim, true);
        CarExplorerHudStyle.Stretch(dim.rectTransform);
        // Clicking around the panel closes it; the dim has no hover look of its own.
        var dimButton = dim.gameObject.AddComponent<CarExplorerHudButton>();
        dimButton.Style = CarExplorerHudButton.Variant.Ghost;
        dimButton.Clicked = () => SetHelp(false);

        helpPanel = CarExplorerHudStyle.Rect("Panel", helpRoot, new Vector2(0.5f, 0.5f));
        CreateGlass("Glass", helpPanel, CarExplorerHudStyle.Rounded(18), CarExplorerHudStyle.GlassTop,
            CarExplorerHudStyle.GlassBottom, true);
        CreateGlass("Rim", helpPanel, CarExplorerHudStyle.Rounded(18, 1f), CarExplorerHudStyle.GlassRimTop,
            CarExplorerHudStyle.GlassRimBottom, false);
        // Swallow clicks on the panel so they do not reach the dim behind it.
        var block = helpPanel.gameObject.AddComponent<CarExplorerHudButton>();
        block.Style = CarExplorerHudButton.Variant.Ghost;
        var layout = helpPanel.gameObject.AddComponent<VerticalLayoutGroup>();
        layout.padding = new RectOffset(32, 32, 24, 28);
        layout.spacing = 6f;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;
        var fitter = helpPanel.gameObject.AddComponent<ContentSizeFitter>();
        fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        helpPanel.sizeDelta = new Vector2(HelpWidth, 400f);

        RectTransform header = CarExplorerHudStyle.Rect("Header", helpPanel);
        CarExplorerHudStyle.Layout(header, -1f, 44f);
        helpTitle = CarExplorerHudStyle.Text("Title", header, 24f, CarExplorerHudStyle.TextPrimary, FontStyles.Bold,
            TextAlignmentOptions.MidlineLeft);
        CarExplorerHudStyle.Stretch(helpTitle.rectTransform, 0f, 48f);
        CarExplorerHudButton close = CarExplorerHudButton.CreateIcon("Close", header,
            CarExplorerHudStyle.Icon("close"), null, true);
        RectTransform closeRect = (RectTransform)close.transform;
        closeRect.anchorMin = closeRect.anchorMax = closeRect.pivot = new Vector2(1f, 0.5f);
        closeRect.sizeDelta = new Vector2(36f, 36f);
        closeRect.anchoredPosition = new Vector2(8f, 0f);
        close.Clicked = () => SetHelp(false);

        helpSection = CarExplorerHudStyle.Text("Section", helpPanel, CarExplorerHudStyle.CaptionSize,
            CarExplorerHudStyle.BlueText, FontStyles.Bold, TextAlignmentOptions.MidlineLeft);
        helpSection.characterSpacing = 8f;
        CarExplorerHudStyle.Layout(helpSection, -1f, 32f);

        // Rows in one column, or split into two on a short canvas.
        RectTransform columns = CarExplorerHudStyle.Rect("Columns", helpPanel);
        var columnsLayout = columns.gameObject.AddComponent<HorizontalLayoutGroup>();
        columnsLayout.spacing = 32f;
        columnsLayout.childAlignment = TextAnchor.UpperLeft;
        columnsLayout.childControlWidth = true;
        columnsLayout.childControlHeight = true;
        columnsLayout.childForceExpandWidth = true;
        columnsLayout.childForceExpandHeight = false;
        for (int c = 0; c < helpColumns.Length; c++)
        {
            RectTransform column = CarExplorerHudStyle.Rect("Column " + c, columns);
            var columnLayout = column.gameObject.AddComponent<VerticalLayoutGroup>();
            columnLayout.spacing = 6f;
            columnLayout.childControlWidth = true;
            columnLayout.childControlHeight = true;
            columnLayout.childForceExpandWidth = true;
            columnLayout.childForceExpandHeight = false;
            CarExplorerHudStyle.Layout(column, 0f, -1f, 1f);
            helpColumns[c] = column;
        }
        helpColumns[1].gameObject.SetActive(false);

        for (int i = 0; i < CarExplorerHudText.HelpDesktopKeys.Length; i++)
        {
            RectTransform row = CarExplorerHudStyle.Rect("Row " + i, helpColumns[0]);
            var rowLayout = row.gameObject.AddComponent<HorizontalLayoutGroup>();
            rowLayout.spacing = 16f;
            rowLayout.childAlignment = TextAnchor.MiddleLeft;
            rowLayout.childControlWidth = true;
            rowLayout.childControlHeight = true;
            rowLayout.childForceExpandWidth = false;
            rowLayout.childForceExpandHeight = false;
            CarExplorerHudStyle.Layout(row, -1f, -1f, -1f, 34f);
            RectTransform keyCell = CarExplorerHudStyle.Rect("Key Cell", row);
            // A fixed key column: a long action wraps instead of squeezing it.
            CarExplorerHudStyle.Layout(keyCell, 120f, 30f).minWidth = 120f;
            Image chip = CarExplorerHudStyle.Image("Chip", keyCell,
                CarExplorerHudStyle.Rounded(CarExplorerHudStyle.ChipRadius), CarExplorerHudStyle.KeyFill);
            chip.rectTransform.anchorMin = new Vector2(0f, 0f);
            chip.rectTransform.anchorMax = new Vector2(0f, 1f);
            chip.rectTransform.pivot = new Vector2(0f, 0.5f);
            TextMeshProUGUI key = CarExplorerHudStyle.Text("Key", chip.transform, CarExplorerHudStyle.CaptionSize,
                CarExplorerHudStyle.TextPrimary, FontStyles.Bold, TextAlignmentOptions.Midline);
            CarExplorerHudStyle.Stretch(key.rectTransform, 8f, 8f);
            TextMeshProUGUI action = CarExplorerHudStyle.Text("Action", row, CarExplorerHudStyle.BodySize - 1f,
                CarExplorerHudStyle.TextSecondaryGlass, FontStyles.Normal, TextAlignmentOptions.MidlineLeft);
            action.textWrappingMode = TextWrappingModes.Normal;
            CarExplorerHudStyle.Layout(action, -1f, -1f, 1f);
            helpRows.Add(row);
            helpKeys.Add(key);
            helpActions.Add(action);
        }

        helpFooter = CarExplorerHudStyle.Text("Footer", helpPanel, CarExplorerHudStyle.CaptionSize,
            CarExplorerHudStyle.TextTertiaryGlass, FontStyles.Normal, TextAlignmentOptions.MidlineLeft);
        CarExplorerHudStyle.Layout(helpFooter, -1f, 36f);
        helpFader = new CarExplorerHudFader(CarExplorerHudStyle.Group(helpRoot), true);
        HideAtOnce(helpFader);
    }

    private void RebuildHelp()
    {
        bool uzbek = Uzbek;
        HudKey[] keys = CarExplorerHudText.HelpDesktopKeys;
        SetText(helpTitle, CarExplorerHudText.HelpTitle.Get(uzbek));
        SetText(helpSection, CarExplorerHudText.HelpDesktop.Get(uzbek));
        SetText(helpFooter, CarExplorerHudText.HelpCloseDesktop.Get(uzbek));
        float size = metrics.Xr ? CarExplorerHudMetrics.Pointer.HelpRowSize : metrics.HelpRowSize;
        helpRowsUsed = Mathf.Min(keys.Length, helpRows.Count);
        for (int i = 0; i < helpRows.Count; i++)
        {
            bool used = i < helpRowsUsed;
            if (helpRows[i].gameObject.activeSelf != used) helpRows[i].gameObject.SetActive(used);
            if (!used) continue;
            SetText(helpKeys[i], keys[i].Key.Get(uzbek));
            SetText(helpActions[i], keys[i].Action.Get(uzbek));
            helpKeys[i].fontSize = size - 1f;
            helpActions[i].fontSize = size;
            float width = helpKeys[i].GetPreferredValues(helpKeys[i].text, 400f, 30f).x + 18f;
            RectTransform chip = (RectTransform)helpKeys[i].transform.parent;
            chip.sizeDelta = new Vector2(Mathf.Ceil(Mathf.Max(34f, width)), 0f);
            chip.anchoredPosition = Vector2.zero;
        }
        helpSplit = -1;
        layoutDirty = true;
    }

    /// <summary>
    /// Opens or closes the help: in the panel's page area on the world canvas (XR and the floating desktop panel), the
    /// screen-centred overlay with the desktop dock.
    /// </summary>
    public void SetHelp(bool open)
    {
        // On the world canvas the help is a page of the panel: a folded or tucked panel opens to show it.
        if (open) OpenFolded();
        if (helpOpen == open) return;
        helpOpen = open;
        ApplyHelpState();
        pendingChanges |= HudChange.Tab;
        dirty = true;
        layoutDirty = true;
    }

    private void ApplyHelpState()
    {
        helpFader.Show(helpOpen && !worldLayout);
        panel.SetHelpOpen(helpOpen);
    }

    // ------------------------------------------------------------------ hint sets

    // XR (and its editor preview): hands or controllers; on the desktop the inspect camera's controls while it orbits
    // a node, the walking keys away from the car, I to show the panel while it is hidden, and near the car the
    // explorer's keys (F, X and B while something is selected). A small window gets the short sets.
    private HudKey[] DesiredHintSet()
    {
        if (IsXr)
            return xrRig.InputSet == CarExplorerHudInputSet.Hands
                ? CarExplorerHudText.HintXrHands
                : CarExplorerHudText.HintXr;
        if (InspectTarget() != null) return CarExplorerHudText.HintInspect;
        bool small = compact;
        if (!near) return small ? CarExplorerHudText.HintFarCompact : CarExplorerHudText.HintFar;
        if (panelsHidden) return small ? CarExplorerHudText.HintHiddenCompact : CarExplorerHudText.HintHidden;
        if (model.Selected != null)
            return small ? CarExplorerHudText.HintNearSelectedCompact : CarExplorerHudText.HintNearSelected;
        return small ? CarExplorerHudText.HintNearCompact : CarExplorerHudText.HintNear;
    }

    private void RebuildHint()
    {
        HudKey[] set = DesiredHintSet();
        bool uzbek = Uzbek;
        hintSet = set;
        hintUzbek = uzbek;
        tabHintIndex = -1;
        if (IsXr)
        {
            // Shown first, so the row measures its texts where they are drawn.
            ApplyXrHintShown();
            xrHint.SetSizes(metrics.HintTextSize, 22f);
            xrHint.Show(set, uzbek);
        }
        else
        {
            // The desktop's row at the foot of the screen overlay, in the overlay's sizes (also under the floating
            // panel, which has the Touch metrics).
            ApplyXrHintShown();
            screenHint.SetSizes(ScreenMetrics.HintTextSize, 26f);
            screenHint.Show(set, uzbek);
            for (int i = 0; i < set.Length; i++)
                if (set[i].Key.English == "Tab") tabHintIndex = i;
            cursorLocked = Cursor.lockState == CursorLockMode.Locked;
            ApplyTabHint();
        }
        layoutDirty = true;
    }

    // While the cursor is locked the Tab key glows: it is how the panel becomes clickable.
    private void ApplyTabHint()
    {
        if (IsXr || tabHintIndex < 0) return;
        bool locked = cursorLocked;
        HudString action = locked ? CarExplorerHudText.CursorLocked : CarExplorerHudText.CursorFree;
        screenHint.SetEntry(tabHintIndex, action.Get(hintUzbek),
            locked ? CarExplorerHudStyle.Blue : CarExplorerHudStyle.KeyFill,
            locked ? Color.white : CarExplorerHudStyle.TextPrimary,
            locked ? CarExplorerHudStyle.BlueText : CarExplorerHudStyle.TextSecondaryGlass);
        layoutDirty = true;
    }

    // The XR hint line shows only while nothing is selected and nothing is out (the space under the panel stays
    // quiet during work); never under the floating desktop panel (the desktop's keys are in the row at the foot of
    // the screen).
    private void ApplyXrHintShown()
    {
        bool shown = IsXr && model != null && model.Selected == null && model.TakenOut == null && !panel.Folded;
        if (xrHintRoot.gameObject.activeSelf != shown) xrHintRoot.gameObject.SetActive(shown);
    }

    // ------------------------------------------------------------------ ICarExplorerHudHost and commands

    public bool IsApart(CarStructureNode node) => IndexInOpenPath(node) >= 0;

    public int IndexInOpenPath(CarStructureNode node)
    {
        if (node == null || model == null) return -1;
        IReadOnlyList<CarStructureNode> path = model.OpenPath;
        if (path == null) return -1;
        for (int i = 0; i < path.Count; i++)
            if (path[i] == node) return i;
        return -1;
    }

    /// <summary>
    /// True when Open would do something for the node: take its assembly out or take it apart a level.
    /// </summary>
    public bool CanOpen(CarStructureNode node)
    {
        if (model == null || node == null || node.Kind < CarNodeKind.Assembly || IsApart(node)) return false;
        return node.CanOpen || (node.Kind == CarNodeKind.Assembly && model.TakenOut != node);
    }

    /// <summary>The mouse's hover of a node (null: none), as one pointer; highlights at once.</summary>
    public void HoverNode(CarStructureNode node) =>
        HoverNode(node, new CarExplorerHudPointerInfo(LegacyHoverPointer, CarExplorerHudPointerKind.Mouse,
            CarExplorerHands.None), node != null);

    /// <summary>
    /// A row or crumb reports a pointer entering (true) or leaving its node. Pokes never highlight; the mouse
    /// highlights at once, a ray after resting on the node for 0.15 s; the latest live pointer's node wins.
    /// </summary>
    public void HoverNode(CarStructureNode node, CarExplorerHudPointerInfo pointer, bool hovered)
    {
        if (model == null) return;
        int index = FindHoverPair(pointer.Id);
        if (!hovered || node == null || pointer.Kind == CarExplorerHudPointerKind.Poke ||
            pointer.Kind == CarExplorerHudPointerKind.Gaze)
        {
            // A pointer that already moved on to another node keeps that one.
            if (index >= 0 && (hovered || node == null || hoverPairs[index].Node == node))
                hoverPairs[index] = default;
            UpdateHighlight();
            return;
        }
        if (index >= 0 && hoverPairs[index].Node == node) return;
        if (index < 0) index = FreeHoverPair();
        bool ray = pointer.Kind == CarExplorerHudPointerKind.Ray;
        hoverPairs[index] = new HoverPair
        {
            Used = true, Live = !ray, Ray = ray, Pointer = pointer.Id, Order = ++hoverOrder,
            Since = Time.unscaledTime, Node = node
        };
        UpdateHighlight();
    }

    public void SelectNode(CarStructureNode node) => model?.Select(node);

    public void OpenNode(CarStructureNode node)
    {
        if (model == null || node == null) return;
        if (model.Selected != node) model.Select(node);
        model.Open(node);
    }

    /// <summary>
    /// A breadcrumb click goes back to that level: the vehicle or a system puts the assembly back; an assembly or a
    /// deeper level keeps its own level apart and closes the ones below it.
    /// </summary>
    public void NavigateTo(CarStructureNode node)
    {
        if (model == null || node == null) return;
        if (node.Kind <= CarNodeKind.System)
        {
            if (model.TakenOut != null) model.PutBack();
            model.Select(node.Kind == CarNodeKind.Vehicle ? null : node);
            return;
        }
        IReadOnlyList<CarStructureNode> path = model.OpenPath;
        int keep = 0;
        if (path != null)
            for (int i = 0; i < path.Count; i++)
                if (IsSelfOrAncestor(path[i], node)) keep = i + 1;
        if (path != null && keep < path.Count) model.CloseTo(keep);
        model.Select(node);
    }

    private static bool IsSelfOrAncestor(CarStructureNode ancestor, CarStructureNode node)
    {
        for (CarStructureNode n = node; n != null; n = n.Parent)
            if (n == ancestor) return true;
        return false;
    }

    /// <summary>Selects the node and shows its card: the Explore tab, About.</summary>
    public void ShowCard(CarStructureNode node)
    {
        if (model == null) return;
        if (model.Selected != node) model.Select(node);
        SetTab(CarExplorerPanelTab.Explore);
        SetStructure(false);
    }

    /// <summary>Shows a tab of the panel (and closes the XR help); the choice lasts for the Play session.</summary>
    public void SetTab(CarExplorerPanelTab tab)
    {
        bool changed = tab != activeTab;
        activeTab = tab;
        if (helpOpen && worldLayout) SetHelp(false);
        if (panel != null) panel.SetTab(tab);
        if (!changed) return;
        pendingChanges |= HudChange.Tab;
        dirty = true;
        layoutDirty = true;
    }

    /// <summary>Opens or closes Structure on the Explore tab (P); the choice lasts for the session.</summary>
    public void ToggleTree() => SetTreeOpen(!TreeOpen);

    /// <summary>
    /// True shows the Explore tab with Structure (and the panel if it was hidden); false shows About.
    /// </summary>
    public void SetTreeOpen(bool open)
    {
        if (open)
        {
            if (panelsHidden) SetPanelsHidden(false);
            OpenFolded();
            SetTab(CarExplorerPanelTab.Explore);
        }
        SetStructure(open);
    }

    private void SetStructure(bool open)
    {
        if (panel != null)
        {
            panel.Explore.SetStructureShown(open);
            exploreShown = panel.Explore.StructureShown;
        }
        layoutDirty = true;
    }

    /// <summary>Hides or shows the desktop panel (the eye button, I); the hint stays. Kept for the session.</summary>
    public void SetPanelsHidden(bool hidden)
    {
        if (panelsHidden == hidden) return;
        panelsHidden = hidden;
        ApplyPanelsButton();
        pendingChanges |= HudChange.Tab;
        dirty = true;
        layoutDirty = true;
    }

    /// <summary>
    /// The panel goes back beside the car on the visitor's side (Options, Bring panel to me), from wherever the grab
    /// bar left it: planned again and glided to.
    /// </summary>
    public void BringPanelToVisitor()
    {
        if (!xrActive && !floating) return;
        placement.BringBack();
        NotePlacementMode();
    }

    /// <summary>
    /// World canvas: folds the panel to its strip, a pill (true), or opens it (the strip's chevron, a press on the
    /// pill, C). Folding is the visitor's choice for the Play session; opening a pill the car's closeness tucked keeps
    /// it open until the panel is next planned.
    /// </summary>
    public void SetPanelFolded(bool fold)
    {
        panelFolded = fold;
        if (!fold && placement != null && placement.Tucked) tuckOpened = true;
        ApplyFold();
    }

    // A request for a page (a key, the help) opens the panel folded to its strip or tucked to its pill, as a press on
    // the pill does; nothing off the world canvas.
    private void OpenFolded()
    {
        if (worldLayout && panel != null && panel.Folded) SetPanelFolded(false);
    }

    /// <summary>XR: true stands beside the car (Auto), false leaves the panel where it is (Options, Follow me).</summary>
    public void SetPanelFollow(bool follow)
    {
        if (!xrActive) return;
        placement.SetFollow(follow);
        NotePlacementMode();
    }

    /// <summary>
    /// The callouts in the room are on: by default while something is exploded, out of the car or apart; the
    /// visitor's choice (the Engineer tab's Callouts tile) overrides that until the explorer is back at rest or the
    /// car is complete again.
    /// </summary>
    public bool CalloutsOn
    {
        get
        {
            if (calloutsChoice >= 0) return calloutsChoice == 1;
            if (model == null) return false;
            IReadOnlyList<CarStructureNode> path = model.OpenPath;
            return model.View == CarExplorerView.Exploded || model.TakenOut != null || (path != null && path.Count > 0);
        }
    }

    /// <summary>Turns the callouts on or off until the explorer is back at rest or the car is complete again.</summary>
    public void SetCalloutsOn(bool on)
    {
        calloutsChoice = on ? 1 : 0;
        pendingChanges |= HudChange.Engineer;
        dirty = true;
    }

    /// <summary>The callouts laid out now (shown, or fading in or out).</summary>
    public int CalloutCount => callouts != null ? callouts.Count : 0;

    /// <summary>True once the callouts have faded in and stand still.</summary>
    public bool CalloutsSettled => callouts != null && callouts.Settled;

    /// <summary>
    /// The node whose parts the callouts label (the vehicle for the exploded view's assemblies), or null.
    /// </summary>
    public CarStructureNode CalloutFocus => callouts != null ? callouts.Focus : null;

    /// <summary>
    /// The callout at `index` (0..CalloutCount-1): the part it names, its label on the callouts' world canvas and
    /// where its leader line ends (world), for tests.
    /// </summary>
    public bool TryGetCallout(int index, out CarStructureNode node, out RectTransform label, out Vector3 anchor)
    {
        node = null;
        label = null;
        anchor = default;
        return callouts != null && callouts.TryGet(index, out node, out label, out anchor);
    }

    /// <summary>
    /// The viewport rectangle (origin bottom-left) of `view` that the panel covers while it shows: the published
    /// occluder in XR, the floating panel's spot with its bar zone, the editor preview's canvas, or the desktop dock.
    /// </summary>
    internal bool TryGetPanelViewportRect(Camera view, out Rect rect)
    {
        rect = default;
        if (view == null || panel == null || !panelShown || panelFader.Target <= 0f) return false;
        if (xrActive)
        {
            rect = CarExplorerModels.HudOccluder;
            return rect.width > 0f && rect.height > 0f;
        }
        if (floating) return placement.TryGetDeskViewportRect(view, out rect);
        if (previewActive)
        {
            worldRect.GetWorldCorners(cornerBuffer);
            return CornersToViewport(view, false, out rect);
        }
        panel.Root.GetWorldCorners(cornerBuffer);
        return CornersToViewport(view, true, out rect);
    }

    /// <summary>The share of the view's height at its foot that the desktop's key row keeps (0 in XR).</summary>
    internal float CalloutBottomReserve
    {
        get
        {
            if (IsXr || screenRoot == null) return 0f;
            float height = screenRoot.rect.height;
            return height > 1f ? (DesktopMargin + HintHeight + DesktopGap) / height : 0f;
        }
    }

    // The four corners in cornerBuffer as a viewport rectangle: world points, or the screen overlay's points.
    private bool CornersToViewport(Camera view, bool screen, out Rect rect)
    {
        rect = default;
        Camera overlay = screenCanvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : screenCanvas.worldCamera;
        Rect pixels = view.pixelRect;
        float xMin = float.MaxValue, yMin = float.MaxValue, xMax = float.MinValue, yMax = float.MinValue;
        for (int i = 0; i < cornerBuffer.Length; i++)
        {
            Vector3 point;
            if (screen)
            {
                Vector2 at = RectTransformUtility.WorldToScreenPoint(overlay, cornerBuffer[i]);
                point = new Vector3((at.x - pixels.x) / Mathf.Max(1f, pixels.width),
                    (at.y - pixels.y) / Mathf.Max(1f, pixels.height), 1f);
            }
            else
            {
                point = view.WorldToViewportPoint(cornerBuffer[i]);
            }
            if (point.z <= 0f) return false;
            xMin = Mathf.Min(xMin, point.x);
            yMin = Mathf.Min(yMin, point.y);
            xMax = Mathf.Max(xMax, point.x);
            yMax = Mathf.Max(yMax, point.y);
        }
        rect = Rect.MinMaxRect(xMin, yMin, xMax, yMax);
        return true;
    }

    /// <summary>A page's size or content height changed: lay the panel out again (once per frame).</summary>
    public void OnLayoutChanged()
    {
        if (!relayouting) layoutDirty = true;
    }

    // The node the inspect camera frames, or null (never in XR).
    private CarStructureNode InspectTarget() =>
        CarExplorerInspect.Active && model != null && !model.IsXr ? CarExplorerInspect.Target : null;

    // ------------------------------------------------------------------ per frame

    private void Update()
    {
        if (detachPending)
        {
            detachPending = false;
            if (placement != null && model == null) placement.Detach(transform);
        }
        if (model == null || !built) return;
        bool xr = model.IsXr;
        bool preview = !xr && PreviewXr;
        bool world = xr || preview || !DesktopScreenDock;
        if (!modeApplied || xr != xrActive || preview != previewActive || world != worldLayout)
            ApplyMode(xr, preview, world);
        float deltaTime = Time.unscaledDeltaTime;
        Camera view = model.ViewCamera;
        if (worldLayout && view != canvasCamera) SetCanvasCameras(view);
        if (xr)
        {
            xrRig.Refresh(view);
            if (stateValid && xrRig.InputSet != last.InputSet) dirty = true;
        }
        else
        {
            UpdateDesktop();
            Keyboard keyboard = Keyboard.current;
            if (keyboard != null) HandleKeys(keyboard);
        }
        SyncStructure();
        if (dirty) Refresh();

        UpdatePresence(view);
        if (xr) UpdateXr(view, deltaTime);
        else if (preview) PoseForPreview(view);
        else if (floating) UpdateFloating(view, deltaTime);
        if (layoutDirty) Relayout();
        // The vehicle's estimate is measured in the background from the start (the model spreads it over frames), so
        // the data and the callouts have it when first asked.
        if (!massWarm && model.Root != null) massWarm = model.TryGetEstimatedMass(model.Root, out _);
        callouts.Tick(model, view, CalloutsOn && panelShown, deltaTime);
        panel.Tick(deltaTime);
        UpdateNodeHover();
        StepFades(deltaTime);
        EnsureEventSystem(xr);
        WriteFlags(view);
    }

    // Desktop: the compact metrics below 1440 x 810 (the dock's panel; the hint row's short sets), the Tab hint's
    // cursor state, the screen's size.
    private void UpdateDesktop()
    {
        bool small = scaler != null && scaler.Compact;
        if (small != compact)
        {
            compact = small;
            if (!worldLayout)
            {
                metrics = small ? CarExplorerHudMetrics.PointerCompact : CarExplorerHudMetrics.Pointer;
                panel.ApplyMetrics(metrics);
                pendingChanges |= HudChange.Metrics;
                dirty = true;
            }
            else if (!IsXr && stateValid)
            {
                // The floating panel keeps its sizes; only the hint row changes.
                RebuildHint();
            }
            layoutDirty = true;
        }
        bool locked = Cursor.lockState == CursorLockMode.Locked;
        if (locked != cursorLocked)
        {
            cursorLocked = locked;
            ApplyTabHint();
        }
        Vector2 size = screenRoot.rect.size;
        if (size != lastScreenSize)
        {
            lastScreenSize = size;
            layoutDirty = true;
        }
    }

    // The desktop keys of the panel; each does what its control does, and nothing while a panel drag runs. The
    // explorer keeps its own keys (T, O, R, Q, U, Esc, brackets, Page Up and Down).
    private void HandleKeys(Keyboard keyboard)
    {
        if (panel.DragActive) return;
        if (keyboard.hKey.wasPressedThisFrame) SetHelp(!helpOpen);
        if (keyboard.iKey.wasPressedThisFrame) SetPanelsHidden(!panelsHidden);
        // C folds the floating panel to its strip and opens it again (only while it shows: C also recentres the
        // test drive's seat).
        if (keyboard.cKey.wasPressedThisFrame && floating && panelShown) SetPanelFolded(!panel.Folded);
        if (keyboard.pKey.wasPressedThisFrame)
        {
            // P shows Explore with Structure, and on Explore toggles Structure and About (a folded panel opens first).
            if (activeTab != CarExplorerPanelTab.Explore || panelsHidden || PanelFolded) SetTreeOpen(true);
            else ToggleTree();
        }
        // 1 to 4 follow the rail, top to bottom.
        if (keyboard.digit1Key.wasPressedThisFrame) ShowTabFromKey(CarExplorerPanelTab.Adjust);
        if (keyboard.digit2Key.wasPressedThisFrame) ShowTabFromKey(CarExplorerPanelTab.Explore);
        if (keyboard.digit3Key.wasPressedThisFrame) ShowTabFromKey(CarExplorerPanelTab.Engineer);
        if (keyboard.digit4Key.wasPressedThisFrame) ShowTabFromKey(CarExplorerPanelTab.Options);
        if (keyboard.xKey.wasPressedThisFrame && model.CanIsolate) model.SetIsolated(!model.IsIsolated);
        if (keyboard.bKey.wasPressedThisFrame && model.CanPlaceInFront) model.PlaceInFrontOfVisitor();
        bool less = keyboard.minusKey.wasPressedThisFrame;
        bool more = keyboard.equalsKey.wasPressedThisFrame;
        if ((less || more) && model.CanExpand)
        {
            float step = Mathf.Round(model.ExplodeAmount * 10f) / 10f;
            model.SetExplodeAmount(Mathf.Clamp01(step + (more ? 0.1f : -0.1f)));
        }
        bool left = keyboard.commaKey.wasPressedThisFrame;
        bool right = keyboard.periodKey.wasPressedThisFrame;
        if ((left || right) && model.CanRotateTakenOut)
            model.SetTakenOutYaw(model.TakenOutYaw + (right ? 15f : -15f));
        if (keyboard.homeKey.wasPressedThisFrame) model.ResetAll();
    }

    private void ShowTabFromKey(CarExplorerPanelTab tab)
    {
        if (panelsHidden) SetPanelsHidden(false);
        OpenFolded();
        SetTab(tab);
    }

    // The Explore page's own About | Structure switch changes the session's choice too.
    private void SyncStructure()
    {
        bool shown = panel.Explore.StructureShown;
        if (shown == exploreShown) return;
        exploreShown = shown;
        layoutDirty = true;
    }

    private void Refresh()
    {
        dirty = false;
        HudSnapshot now = Capture();
        HudChange changes = pendingChanges;
        pendingChanges = HudChange.None;
        if (!stateValid) changes = HudChange.All;
        else changes |= Diff(now);
        // Changed also fires for motion; when nothing the HUD shows differs there is nothing to do.
        if (changes == HudChange.None) return;
        // The visitor's callouts choice lasts until the explorer comes back to rest (nothing exploded, out or apart)
        // or to the complete car (Home, the Menu button's reset): the next visitor finds the default.
        if (stateValid && calloutsChoice >= 0 &&
            ((Showing(last) && !Showing(now)) || (!Complete(last) && Complete(now))))
        {
            calloutsChoice = -1;
            now.CalloutsOn = CalloutsOn;
            changes |= HudChange.Engineer;
        }
        last = now;
        stateValid = true;
        lastOpenPath.Clear();
        IReadOnlyList<CarStructureNode> path = model.OpenPath;
        if (path != null)
            for (int i = 0; i < path.Count; i++) lastOpenPath.Add(path[i]);
        Dispatch(changes, now);
    }

    private HudSnapshot Capture()
    {
        var state = new HudSnapshot
        {
            Root = model.Root,
            Selected = model.Selected,
            TakenOut = model.TakenOut,
            IsolatedNode = model.IsolatedNode,
            InspectTarget = InspectTarget(),
            View = model.View,
            Uzbek = model.Uzbek,
            ExplodePercent = Mathf.RoundToInt(model.ExplodeAmount * 100f),
            YawDegrees = Mathf.RoundToInt(model.TakenOutYaw),
            DroppedCount = model.DroppedCount,
            InputSet = xrActive ? xrRig.InputSet : CarExplorerHudInputSet.Controllers
        };
        state.Inspecting = state.InspectTarget != null;
        state.SelectedDropped = state.Selected != null && model.IsDropped(state.Selected);
        int abilities = 0;
        if (model.CanExpand) abilities |= 1;
        if (model.CanRotateTakenOut) abilities |= 2;
        if (model.CanIsolate) abilities |= 4;
        if (model.CanPlaceInFront) abilities |= 8;
        if (model.CanResetPose) abilities |= 16;
        if (model.CanGoBack) abilities |= 32;
        if (model.CanPlayAssembly) abilities |= 64;
        if (model.CanSection) abilities |= 128;
        state.Abilities = abilities;
        state.AssemblyStage = model.AssemblyStage;
        state.AssemblyPercent = Mathf.RoundToInt(model.AssemblyProgress * 100f);
        state.AssemblyPlaying = model.AssemblyPlaying;
        state.SectionActive = model.SectionActive;
        state.SectionAxis = model.SectionAxis;
        state.SectionPercent = Mathf.RoundToInt(model.SectionPosition * 100f);
        state.CalloutsOn = CalloutsOn;
        return state;
    }

    private HudChange Diff(in HudSnapshot now)
    {
        HudChange changes = HudChange.None;
        if (now.Root != last.Root) changes |= HudChange.Root;
        if (now.Uzbek != last.Uzbek) changes |= HudChange.Language;
        if (now.View != last.View) changes |= HudChange.View;
        if (now.TakenOut != last.TakenOut || !SameOpenPath()) changes |= HudChange.Path;
        if (now.Selected != last.Selected) changes |= HudChange.Selection;
        if (now.InspectTarget != last.InspectTarget || now.Inspecting != last.Inspecting)
            changes |= HudChange.Inspect;
        if (now.ExplodePercent != last.ExplodePercent) changes |= HudChange.Explode;
        if (now.YawDegrees != last.YawDegrees) changes |= HudChange.Yaw;
        if (now.IsolatedNode != last.IsolatedNode) changes |= HudChange.Isolate;
        if (now.DroppedCount != last.DroppedCount || now.SelectedDropped != last.SelectedDropped)
            changes |= HudChange.Dropped;
        if (now.Abilities != last.Abilities) changes |= HudChange.Abilities;
        if (now.InputSet != last.InputSet) changes |= HudChange.InputSet;
        if (now.AssemblyStage != last.AssemblyStage || now.AssemblyPercent != last.AssemblyPercent ||
            now.AssemblyPlaying != last.AssemblyPlaying || now.SectionActive != last.SectionActive ||
            now.SectionAxis != last.SectionAxis || now.SectionPercent != last.SectionPercent ||
            now.CalloutsOn != last.CalloutsOn)
            changes |= HudChange.Engineer;
        return changes;
    }

    // Something is exploded, out of the car or apart (the open levels start with the taken-out assembly).
    private static bool Showing(in HudSnapshot state) =>
        state.View == CarExplorerView.Exploded || state.TakenOut != null;

    // The complete car at rest: the normal view, nothing out, isolated or selected.
    private static bool Complete(in HudSnapshot state) =>
        state.View == CarExplorerView.Normal && state.TakenOut == null && state.IsolatedNode == null &&
        state.Selected == null;

    private bool SameOpenPath()
    {
        IReadOnlyList<CarStructureNode> path = model.OpenPath;
        int count = path != null ? path.Count : 0;
        if (count != lastOpenPath.Count) return false;
        for (int i = 0; i < count; i++)
            if (path[i] != lastOpenPath[i]) return false;
        return true;
    }

    private void Dispatch(HudChange changes, in HudSnapshot now)
    {
        if ((changes & (HudChange.Root | HudChange.Path | HudChange.Selection)) != 0) RebuildCrumbs(now);
        panel.Apply(changes, now);
        callouts.OnChanged(changes);
        if ((changes & (HudChange.Language | HudChange.Root | HudChange.Metrics)) != 0) RebuildHelp();
        if (DesiredHintSet() != hintSet || (changes & (HudChange.Language | HudChange.Metrics)) != 0)
            RebuildHint();
        if ((changes & (HudChange.Root | HudChange.Path | HudChange.Selection)) != 0) ApplyXrHintShown();
        if ((changes & LayoutChanges) != 0) layoutDirty = true;
        // Pages may add nested canvases while they build (the tree's list, the sliders): give them the camera too.
        if (worldLayout && (changes & (HudChange.Root | HudChange.Metrics)) != 0) canvasCamera = null;
    }

    // The breadcrumb's nodes: from the vehicle down to the selection (else the deepest open level, else the
    // taken-out assembly).
    private void RebuildCrumbs(in HudSnapshot now)
    {
        crumbNodes.Clear();
        CarStructureNode target = now.Selected;
        IReadOnlyList<CarStructureNode> path = model.OpenPath;
        if (target == null && path != null && path.Count > 0) target = path[path.Count - 1];
        if (target == null) target = now.TakenOut;
        if (target == null) target = now.Root;
        for (CarStructureNode n = target; n != null; n = n.Parent) crumbNodes.Add(n);
        crumbNodes.Reverse();
    }

    // The panel shows near the car (8 m in, 9.5 m out) and whenever the visitor is engaged; on the desktop not while
    // hidden (I). Hiding ends the panel's interaction; in XR and on the floating desktop panel showing it again snaps
    // it to its spot.
    private void UpdatePresence(Camera view)
    {
        bool engaged = model.Selected != null || model.TakenOut != null || model.View != CarExplorerView.Normal ||
                       helpOpen || InspectTarget() != null || model.IsIsolated || model.DroppedCount > 0;
        bool wasNear = near;
        if (engaged || carRoot == null || view == null)
        {
            near = true;
        }
        else
        {
            Vector3 offset = view.transform.position - carCentre;
            offset.y = 0f;
            near = offset.magnitude < (near ? FarDistance : NearDistance);
        }
        bool show = IsXr ? near : near && !panelsHidden;
        if (show != panelShown)
        {
            panelShown = show;
            if (!show)
            {
                panel.CancelInteraction();
                EndNearGrab();
            }
            else if (xrActive || floating)
            {
                snapPending = true;
            }
            layoutDirty = true;
        }
        panelFader.Show(show);
        if (!IsXr)
        {
            hintFader.Show(true);
            panelsButtonFader.Show(near);
        }
        if (near != wasNear)
        {
            if (!IsXr && DesiredHintSet() != hintSet) RebuildHint();
            layoutDirty = true;
        }
    }

    private void StepFades(float deltaTime)
    {
        panelFader.Step(deltaTime);
        hintFader.Step(deltaTime);
        panelsButtonFader.Step(deltaTime);
        helpFader.Step(deltaTime);
    }

    // PointerOverHud: on the desktop the free cursor over the floating panel (or a drag of it), the hint row or the
    // eye, or over the dock, and a locked cursor's crosshair over the floating panel (its click is not the car's: Tab
    // frees the cursor for the panel); in XR, informational: a hand's pointer over the panel or a drag of it. Presses
    // wait while the XR panel or the floating panel moves or any drag of it runs.
    private void WriteFlags(Camera view)
    {
        bool drag = panel.DragActive;
        // A label of the callouts counts as the HUD too (it selects its part).
        CarExplorerHudHover labels = callouts.Hover;
        bool over;
        if (xrActive)
            over = (worldCanvas.gameObject.activeInHierarchy &&
                    (worldHover.Hands != CarExplorerHands.None || drag || placement.Dragging)) ||
                   labels.Hands != CarExplorerHands.None;
        else if (floating)
            over = cursorLocked
                ? TryGetPanelViewportRect(view, out Rect seen) && seen.Contains(new Vector2(0.5f, 0.5f))
                : worldHover.Any || screenHover.Any || labels.Any || drag || placement.Dragging;
        else if (previewActive)
            over = (worldHover.Any || labels.Any) && !cursorLocked;
        else
            over = (screenHover.Any || labels.Any) && !cursorLocked;
        CarExplorerModels.PointerOverHud = over;
        CarExplorerHudControl.PressesBlocked = xrActive || floating
            ? placement.MoveGuardActive || placement.Dragging || placement.Gliding || drag
            : drag;
    }

    // ------------------------------------------------------------------ XR

    private void UpdateXr(Camera view, float deltaTime)
    {
        if (view == null) return;
        // Beside the car the canvas stands in the room; placed by the visitor it rides with the XR Origin.
        placement.Anchor(ResolveOrigin(view), transform);
        // The canvas appears once placed.
        if (!placement.HasPose || snapPending)
        {
            placement.Snap(view);
            snapPending = false;
        }
        UpdateNearGrab();
        bool interacting = CarExplorerHudControl.ActivePresses > 0 || placement.Dragging || panel.DragActive ||
                           worldHover.AnyPoke;
        placement.Tick(view, deltaTime, interacting);
        ApplyFold();
        bool moving = placement.Dragging;
        if (moving != dragLook)
        {
            dragLook = moving;
            panel.GrabBar.SetActiveLook(moving);
            panel.SetRimActive(moving);
        }
        NotePlacementMode();
        PublishOccluder(view);
    }

    // Folded while the visitor folded it, or while the plan beside the car tucks it (the car fills the view) and the
    // visitor has not opened it since that plan; on the world canvas only. The placement glides to the pose for it.
    private void ApplyFold()
    {
        if (placement == null || panel == null) return;
        int plan = placement.PlanCount;
        if (plan != foldPlan)
        {
            foldPlan = plan;
            tuckOpened = false;
        }
        bool fold = worldLayout && (panelFolded || placement.Tucked && !tuckOpened && (xrActive || floating));
        placement.SetFolded(fold);
        if (fold == panel.Folded) return;
        panel.SetFolded(fold);
        ApplyXrHintShown();
        layoutDirty = true;
    }

    // A change between Auto and Placed: Options shows it.
    private void NotePlacementMode()
    {
        CarExplorerPanelPlacement.Mode mode = placement.State;
        if (mode == lastMode) return;
        lastMode = mode;
        pendingChanges |= HudChange.Placement;
        dirty = true;
    }

    // The part of the view camera's viewport the panel (with the bar zone) covers, grown a little; zero while the
    // panel's body is hidden or a corner is behind the camera.
    private void PublishOccluder(Camera view)
    {
        Rect occluder = Rect.zero;
        if (panelShown && placement.TryGetViewportRect(view, out Rect rect))
            occluder = Rect.MinMaxRect(Mathf.Clamp01(rect.xMin - OccluderGrowth),
                Mathf.Clamp01(rect.yMin - OccluderGrowth), Mathf.Clamp01(rect.xMax + OccluderGrowth),
                Mathf.Clamp01(rect.yMax + OccluderGrowth));
        if (CarExplorerModels.HudOccluder != occluder) CarExplorerModels.HudOccluder = occluder;
    }

    // The XR Origin above the view camera (cached per camera), else the camera's root; never the camera itself.
    private Transform ResolveOrigin(Camera view)
    {
        if (view == originCamera) return rigOrigin;
        originCamera = view;
        Transform found = xrRig.Origin;
        if (found == null)
        {
            XROrigin origin = view.GetComponentInParent<XROrigin>(true);
            if (origin != null) found = origin.transform;
            else if (view.transform.parent != null) found = view.transform.root;
        }
        rigOrigin = found;
        return found;
    }

    // A pinch (hands) or grip (controllers) of a Near-Far at the zone under the panel grabs the panel; the drag
    // follows the pinch point until the select is released or the interactor goes inactive.
    private void UpdateNearGrab()
    {
        if (nearGrabber >= 0)
        {
            if (xrRig.IsGrabHeld(nearGrabber) && xrRig.TryGetGrabPoint(nearGrabber, out Vector3 point))
                placement.Drag(point);
            else
                EndNearGrab();
            return;
        }
        if (!panelShown || !placement.HasPose || placement.Dragging || panel.DragActive) return;
        if (!xrRig.TryBeginGrab(panel.NearGrabZone, NearGrabDepth, out int grabber)) return;
        if (!xrRig.TryGetGrabPoint(grabber, out Vector3 start) || !placement.BeginDrag(start, false, true)) return;
        nearGrabber = grabber;
        nearHand = xrRig.GrabberHand(grabber);
        CarExplorerHudPointer.NotePress(CarExplorerHudXrRig.NearGrabPointerId(grabber), nearHand, true);
    }

    private void EndNearGrab()
    {
        if (nearGrabber < 0) return;
        int grabber = nearGrabber;
        nearGrabber = -1;
        placement.EndDrag(false);
        CarExplorerHudPointer.NotePress(CarExplorerHudXrRig.NearGrabPointerId(grabber), nearHand, false);
    }

    // The bar's drags: a ray carries the panel in 3D, a poke slides it in its plane, and on the floating desktop
    // panel the mouse slides it in its plane too. A drag that starts while another one runs is ignored to its end.
    private void OnBarDragBegan(CarExplorerHudGrabBar.DragStart start)
    {
        barDragging = (xrActive || floating) && placement.BeginDrag(start.Point, start.Poke || floating, false);
    }

    private void OnBarDragged(Vector3 point)
    {
        if (barDragging) placement.Drag(point);
    }

    private void OnBarDragEnded()
    {
        if (!barDragging) return;
        barDragging = false;
        placement.EndDrag(false);
    }

    // The world canvas and every nested canvas under it raycast with the view camera.
    private void SetCanvasCameras(Camera view)
    {
        canvasCamera = view;
        worldRect.GetComponentsInChildren(true, canvasBuffer);
        for (int i = 0; i < canvasBuffer.Count; i++)
            if (canvasBuffer[i].worldCamera != view) canvasBuffer[i].worldCamera = view;
        canvasBuffer.Clear();
    }

    // The editor's XR preview: the panel square in front of the view camera, at scale 1.
    private void PoseForPreview(Camera view)
    {
        if (view == null) return;
        ApplyFold();
        Transform head = view.transform;
        Vector3 forward = head.forward;
#if UNITY_EDITOR
        forward = Quaternion.AngleAxis(EditorPreviewPanelYaw, head.up) * forward;
#endif
        worldRect.SetPositionAndRotation(head.position + forward * PreviewDistance,
            Quaternion.LookRotation(forward, head.up));
        if (!worldCanvas.gameObject.activeSelf) worldCanvas.gameObject.SetActive(true);
    }

    // ------------------------------------------------------------------ desktop: the floating panel

    // The floating desktop panel: put beside the car on its first frame, after a mode change and whenever it shows
    // again; from there it stays in the room and moves round the car only as the visitor does
    // (CarExplorerPanelPlacement), never while the mouse presses, drags or rests on the panel. The free view beside it
    // is published every frame (it moves with the view).
    private void UpdateFloating(Camera view, float deltaTime)
    {
        if (view == null) return;
        if (!placement.HasPose || snapPending)
        {
            placement.SnapDesk(view);
            snapPending = false;
        }
        bool hold = CarExplorerHudControl.ActivePresses > 0 || panel.DragActive || placement.Dragging ||
                    worldHover.Any && !cursorLocked;
        placement.TickDesk(view, deltaTime, hold);
        ApplyFold();
        bool moving = placement.Dragging;
        if (moving != dragLook)
        {
            dragLook = moving;
            panel.GrabBar.SetActiveLook(moving);
            panel.SetRimActive(moving);
        }
        PublishSafeViewport();
    }

    // ------------------------------------------------------------------ mode and layout

    // Desktop (floating or docked) or XR (or the editor's preview of it): the same cancel as an unbind, the metrics,
    // the panel on the screen or the world canvas.
    private void ApplyMode(bool xr, bool preview, bool world)
    {
        modeApplied = true;
        EndInteraction();
        ResetWorld(false);
        callouts.Reset();
        xrActive = xr;
        previewActive = preview;
        worldLayout = world;
        floating = world && !xr && !preview;
        xrSince = Time.unscaledTime;
        compact = scaler != null && scaler.Compact;
        metrics = worldLayout ? CarExplorerHudMetrics.Touch
            : compact ? CarExplorerHudMetrics.PointerCompact : CarExplorerHudMetrics.Pointer;
        // The desktop keeps the screen overlay (the hint row and the eye; the dock); XR and its preview do not.
        screenCanvas.gameObject.SetActive(!xr && !preview);
        panel.Mount(worldLayout ? worldRect : screenRoot, worldLayout);
        if (!worldLayout) panel.Root.SetAsFirstSibling();
        if (!worldLayout) helpRoot.SetAsLastSibling();
        panel.ApplyMetrics(metrics);
        ApplyHelpState();
        foldPlan = -1;
        ApplyFold();
        ApplyXrHintShown();
        if (xr && EventSystem.current != null) xrRig.ConfigureModule(EventSystem.current);
        snapPending = xr || floating;
        canvasCamera = null;
        pendingChanges = HudChange.All;
        dirty = true;
        layoutDirty = true;
    }

    // Ends whatever the visitor is doing on the panel: sliders and the bar (the sliders call EndAdjust on the
    // current model), near grabs, presses, hovered nodes.
    private void EndInteraction()
    {
        if (panel != null && panel.Root != null) panel.CancelInteraction();
        barDragging = false;
        if (placement != null)
        {
            EndNearGrab();
            if (placement.Dragging) placement.EndDrag(true);
        }
        CarExplorerHudPointer.ClearPresses();
        ClearHover();
    }

    // The world canvas leaves the rig: the placement forgets its pose, and the canvas goes back under the HUD root,
    // inactive (deferred to the next frame on unbind, which may run while the scene unloads).
    private void ResetWorld(bool deferDetach)
    {
        if (placement != null)
        {
            placement.Reset();
            if (deferDetach)
            {
                if (worldCanvas != null) worldCanvas.gameObject.SetActive(false);
                detachPending = true;
            }
            else
            {
                placement.Detach(transform);
            }
        }
        lastMode = CarExplorerPanelPlacement.Mode.Auto;
        originCamera = null;
        rigOrigin = null;
        canvasCamera = null;
        snapPending = false;
        if (dragLook && panel != null)
        {
            dragLook = false;
            panel.GrabBar.SetActiveLook(false);
            panel.SetRimActive(false);
        }
        xrRig.Reset();
        CarExplorerModels.HudOccluder = Rect.zero;
    }

    private void Relayout()
    {
        layoutDirty = false;
        relayouting = true;
        if (worldLayout) RelayoutWorld();
        else RelayoutDesktop();
        relayouting = false;
        PublishSafeViewport();
    }

    // The panel on the world canvas: its fixed 560 units, the XR hint line under the bar; under the floating desktop
    // panel the screen overlay keeps only its bottom row (the hint centred, the eye at the right).
    private void RelayoutWorld()
    {
        panel.Layout(metrics.PanelMinHeight);
        // The canvas is the frame's size (the pill's while folded): the covered rectangle and the raycasts follow it.
        Vector2 frame = panel.Size;
        if (worldRect.sizeDelta != frame) worldRect.sizeDelta = frame;
        float width = xrHint.Width + 24f;
        panel.HintLine.sizeDelta = new Vector2(width, panel.HintLine.sizeDelta.y);
        float scale = Mathf.Min(1f, HintLineMaxWidth / Mathf.Max(1f, width));
        xrHintRoot.localScale = new Vector3(scale, scale, 1f);
        if (!floating) return;
        float screenWidth = screenRoot.rect.width;
        LayoutBottomRow(screenWidth, DesktopMargin, DesktopGap, screenWidth, false);
    }

    // The panel docks at the top right, as tall as its page wants within the space above the bottom row; the hint
    // is centred in the free band left of it, the eye at the bottom right.
    private void RelayoutDesktop()
    {
        float width = screenRoot.rect.width;
        float height = screenRoot.rect.height;
        float margin = DesktopMargin, gap = DesktopGap;
        panel.Layout(height - margin - (margin + HintHeight + gap));
        panel.Root.anchoredPosition = new Vector2(-margin, -margin);
        float panelLeft = width - margin - metrics.PanelWidth;
        bool panelVisible = panelFader.Target > 0f;
        float bandRight = panelVisible ? panelLeft - gap : width;
        LayoutBottomRow(width, margin, gap, bandRight, panelVisible);
        if (helpRoot.gameObject.activeInHierarchy) LayoutHelp(width, height, margin);
    }

    private void LayoutBottomRow(float width, float margin, float gap, float bandRight, bool panelVisible)
    {
        panelsButtonPanel.anchoredPosition = new Vector2(-margin, margin);
        float hintWidth = screenHint.Width + 32f;
        hintPanel.sizeDelta = new Vector2(hintWidth, HintHeight);
        float left = margin;
        float right = width - margin - (panelsButtonFader.Target > 0f ? EyeWidth + gap : 0f);
        float scale = Mathf.Min(1f, Mathf.Max(1f, right - left) / hintWidth);
        float half = hintWidth * scale * 0.5f;
        float centre = panelVisible ? (margin + bandRight) * 0.5f : width * 0.5f;
        if (centre - half < left) centre = left + half;
        if (centre + half > right) centre = Mathf.Max(left + half, right - half);
        hintPanel.anchoredPosition = new Vector2(centre, margin);
        hintPanel.localScale = new Vector3(scale, scale, 1f);
    }

    // The desktop help stays screen-centred; on a short canvas its rows split into two columns.
    private void LayoutHelp(float width, float height, float margin)
    {
        bool two = height < HelpTwoColumnsBelow;
        int split = two ? (helpRowsUsed + 1) / 2 : helpRowsUsed;
        if (split != helpSplit)
        {
            helpSplit = split;
            for (int i = 0; i < helpRows.Count; i++)
                helpRows[i].SetParent(helpColumns[i < split ? 0 : 1], false);
            helpColumns[1].gameObject.SetActive(two);
        }
        helpPanel.sizeDelta = new Vector2(Mathf.Min(two ? HelpTwoColumnWidth : HelpWidth, width - margin * 2f),
            helpPanel.sizeDelta.y);
        LayoutRebuilder.ForceRebuildLayoutImmediate(helpPanel);
        float scale = Mathf.Min(1f, (height - margin * 2f) / Mathf.Max(1f, helpPanel.rect.height));
        helpPanel.localScale = new Vector3(scale, scale, 1f);
    }

    /// <summary>
    /// Publishes CarExplorerModels.HudSafeViewport, the desktop's free view. Floating panel: near the car with the
    /// panel shown, the wider band of the view beside the rectangle the panel covers at its spot (with the bar's zone;
    /// less the gap), usually left of it, above the bottom row and below the top margin; the spot, not a glide's pose,
    /// so the free view stays put while the panel catches up with the view. Dock: left of the panel's column (less the
    /// gap), above the bottom row and below the top margin. Either way: with the panel hidden (I) everything above the
    /// bottom row, away from the car the whole view, and never less than 20 % x 30 % of the view. The panel is kept
    /// clear with nothing selected too, because the explorer's commands select what they move. The whole view in XR
    /// (the panel's cover there is CarExplorerModels.HudOccluder) and without a model.
    /// </summary>
    private void PublishSafeViewport()
    {
        Rect safe = new Rect(0f, 0f, 1f, 1f);
        float width = screenRoot != null ? screenRoot.rect.width : 0f;
        float height = screenRoot != null ? screenRoot.rect.height : 0f;
        if (floating)
        {
            if (model != null && screenCanvas.gameObject.activeSelf && width > 1f && height > 1f)
                safe = FloatingSafeViewport(width, height);
        }
        else if (model != null && !worldLayout && near && screenCanvas.gameObject.activeSelf && width > 1f &&
                 height > 1f)
        {
            float margin = DesktopMargin, gap = DesktopGap;
            bool panels = panelFader.Target > 0f;
            float left = 0f;
            float right = panels ? width - margin - metrics.PanelWidth - gap : width;
            float bottom = margin + HintHeight + gap;
            float top = panels ? margin : 0f;
            // A window too small for a free band still gets one, centred where the band would be.
            float minWidth = width * 0.2f, minHeight = height * 0.3f;
            if (right - left < minWidth)
            {
                float middle = (left + right) * 0.5f;
                left = middle - minWidth * 0.5f;
                right = middle + minWidth * 0.5f;
            }
            float upper = height - top;
            if (upper - bottom < minHeight)
            {
                float middle = (upper + bottom) * 0.5f;
                bottom = middle - minHeight * 0.5f;
                upper = middle + minHeight * 0.5f;
            }
            safe = Rect.MinMaxRect(Mathf.Clamp01(left / width), Mathf.Clamp01(bottom / height),
                Mathf.Clamp01(right / width), Mathf.Clamp01(upper / height));
        }
        // A turning camera moves the floating panel's spot by float noise only: that is no change.
        if (Differs(CarExplorerModels.HudSafeViewport, safe)) CarExplorerModels.HudSafeViewport = safe;
    }

    private static bool Differs(Rect a, Rect b) =>
        Mathf.Abs(a.xMin - b.xMin) > 1e-4f || Mathf.Abs(a.xMax - b.xMax) > 1e-4f ||
        Mathf.Abs(a.yMin - b.yMin) > 1e-4f || Mathf.Abs(a.yMax - b.yMax) > 1e-4f;

    // The floating panel's free view, in viewport units (width and height: the screen overlay's size in its units).
    private Rect FloatingSafeViewport(float width, float height)
    {
        if (!near) return new Rect(0f, 0f, 1f, 1f);
        bool panels = panelFader.Target > 0f;
        float margin = DesktopMargin, gap = DesktopGap;
        float left = 0f, right = 1f;
        float bottom = (margin + HintHeight + gap) / height;
        float top = panels ? 1f - margin / height : 1f;
        if (panels && placement.TryGetDeskViewportRect(model.ViewCamera, out Rect cover))
        {
            float gapX = gap / width;
            float leftRoom = cover.xMin - gapX;
            float rightRoom = 1f - cover.xMax - gapX;
            if (leftRoom >= rightRoom) right = leftRoom;
            else left = 1f - rightRoom;
        }
        GrowSpan(ref left, ref right, 0.2f);
        GrowSpan(ref bottom, ref top, 0.3f);
        return Rect.MinMaxRect(left, bottom, right, top);
    }

    // Widens [low, high] about its middle to at least `minimum`, kept within 0..1.
    private static void GrowSpan(ref float low, ref float high, float minimum)
    {
        low = Mathf.Clamp01(low);
        high = Mathf.Clamp01(high);
        if (high - low >= minimum) return;
        float middle = (low + high) * 0.5f;
        low = middle - minimum * 0.5f;
        high = middle + minimum * 0.5f;
        if (low < 0f)
        {
            high -= low;
            low = 0f;
        }
        if (high > 1f)
        {
            low -= high - 1f;
            high = 1f;
        }
    }

    // ------------------------------------------------------------------ node hover

    private int FindHoverPair(int pointer)
    {
        for (int i = 0; i < hoverPairs.Length; i++)
            if (hoverPairs[i].Used && hoverPairs[i].Pointer == pointer) return i;
        return -1;
    }

    // A free slot, else the oldest pair's.
    private int FreeHoverPair()
    {
        int oldest = 0;
        for (int i = 0; i < hoverPairs.Length; i++)
        {
            if (!hoverPairs[i].Used) return i;
            if (hoverPairs[i].Order < hoverPairs[oldest].Order) oldest = i;
        }
        return oldest;
    }

    // A ray's pair turns live once it has rested on its node for the dwell time (no allocation, four slots).
    private void UpdateNodeHover()
    {
        float now = Time.unscaledTime;
        bool changed = false;
        for (int i = 0; i < hoverPairs.Length; i++)
        {
            if (!hoverPairs[i].Used || hoverPairs[i].Live || now - hoverPairs[i].Since < RayHoverDwell) continue;
            hoverPairs[i].Live = true;
            changed = true;
        }
        if (changed) UpdateHighlight();
    }

    private void UpdateHighlight()
    {
        CarStructureNode node = null;
        int best = int.MinValue;
        for (int i = 0; i < hoverPairs.Length; i++)
        {
            if (!hoverPairs[i].Used || !hoverPairs[i].Live || hoverPairs[i].Order <= best) continue;
            best = hoverPairs[i].Order;
            node = hoverPairs[i].Node;
        }
        if (node == highlighted || model == null) return;
        highlighted = node;
        model.Highlight(node);
    }

    private void ClearHover()
    {
        for (int i = 0; i < hoverPairs.Length; i++) hoverPairs[i] = default;
        highlighted = null;
        model?.Highlight(null);
    }

    // ------------------------------------------------------------------ input

    // The walkthrough's desktop needs a mouse-driven EventSystem; in XR the rig's interactors register with an XR UI
    // module (XRI makes one if none exists), which the rig helper configures once per module. Only when no
    // EventSystem is active does the HUD add its own.
    private void EnsureEventSystem(bool xr)
    {
        float now = Time.unscaledTime;
        if (now < nextEventSystemCheck) return;
        nextEventSystemCheck = now + 0.5f;
        EventSystem current = EventSystem.current;
        if (current != null && current.isActiveAndEnabled)
        {
            if (xr)
            {
                xrRig.ConfigureModule(current);
            }
            else if (current.TryGetComponent(out XRUIInputModule xrModule) && xrModule.enabled &&
                     !xrModule.enableMouseInput)
            {
                // After the XR fallback the rig's XR UI module may remain; let it read the mouse too.
                xrModule.enableMouseInput = true;
            }
            return;
        }
        if (xr && now - xrSince < 1.5f) return;
        if (ownEventSystem != null)
        {
            ownEventSystem.SetActive(true);
            if (xr) xrRig.ConfigureModule(ownEventSystem.GetComponent<EventSystem>());
            return;
        }
        ownEventSystem = new GameObject(EventSystemName);
        ownEventSystem.transform.SetParent(transform, false);
        var system = ownEventSystem.AddComponent<EventSystem>();
        system.sendNavigationEvents = false;
        if (xr)
        {
            ownEventSystem.AddComponent<XRUIInputModule>();
            xrRig.ConfigureModule(system);
        }
        else
        {
            ownEventSystem.AddComponent<InputSystemUIInputModule>();
        }
    }

    // ------------------------------------------------------------------ helpers

    // Glass behind a HUD element: the gradient fill and a light rim (ring 0: none), outside any layout group.
    private static void AddGlass(RectTransform parent, int radius, float ring, bool raycast)
    {
        CreateGlass("Glass", parent, CarExplorerHudStyle.Rounded(radius), CarExplorerHudStyle.GlassTop,
            CarExplorerHudStyle.GlassBottom, raycast);
        if (ring > 0f)
            CreateGlass("Rim", parent, CarExplorerHudStyle.Rounded(radius, ring), CarExplorerHudStyle.GlassRimTop,
                CarExplorerHudStyle.GlassRimBottom, false);
    }

    private static CarExplorerHudGlass CreateGlass(string name, RectTransform parent, Sprite sprite, Color top,
        Color bottom, bool raycast)
    {
        CarExplorerHudGlass glass = CarExplorerHudGlass.Create(name, parent, sprite, top, bottom, raycast);
        SetSprite(glass, sprite);
        CarExplorerHudStyle.Stretch(glass.rectTransform);
        glass.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
        return glass;
    }

    private static void SetSprite(Image image, Sprite sprite)
    {
        if (image.sprite != sprite) image.sprite = sprite;
        Image.Type type = sprite != null && sprite.border != Vector4.zero ? Image.Type.Sliced : Image.Type.Simple;
        if (image.type != type) image.type = type;
        image.pixelsPerUnitMultiplier = 1f;
    }

    private static void HideAtOnce(CarExplorerHudFader fader)
    {
        fader.Show(false);
        fader.Group.alpha = 0f;
        fader.Group.gameObject.SetActive(false);
    }

    private static bool SetText(TMP_Text text, string value)
    {
        if (text.text == value) return false;
        text.text = value;
        return true;
    }

    /// <summary>
    /// A row of key chips, each followed by what it does, laid out by code (the desktop hint row and the XR hint
    /// line). Measures only when its texts change.
    /// </summary>
    private sealed class HintRow
    {
        private const float ChipPadding = 8f;
        private const float ChipGap = 7f;
        private const float Spacing = 18f;

        private readonly RectTransform root;
        private readonly List<Image> chips = new List<Image>();
        private readonly List<TextMeshProUGUI> keys = new List<TextMeshProUGUI>();
        private readonly List<TextMeshProUGUI> labels = new List<TextMeshProUGUI>();
        private float textSize = 16f;
        private float chipHeight = 26f;
        private int count;

        public HintRow(RectTransform root)
        {
            this.root = root;
        }

        /// <summary>The row's width in its parent's units.</summary>
        public float Width { get; private set; }

        public void SetSizes(float size, float chip)
        {
            textSize = size;
            chipHeight = chip;
        }

        public void Show(HudKey[] set, bool uzbek)
        {
            count = set != null ? set.Length : 0;
            while (chips.Count < count) AddEntry();
            for (int i = 0; i < chips.Count; i++)
            {
                bool used = i < count;
                if (chips[i].gameObject.activeSelf != used) chips[i].gameObject.SetActive(used);
                if (labels[i].gameObject.activeSelf != used) labels[i].gameObject.SetActive(used);
                if (!used) continue;
                keys[i].fontSize = textSize - 1f;
                labels[i].fontSize = textSize;
                SetText(keys[i], set[i].Key.Get(uzbek));
                SetText(labels[i], set[i].Action.Get(uzbek));
                chips[i].color = CarExplorerHudStyle.KeyFill;
                keys[i].color = CarExplorerHudStyle.TextPrimary;
                labels[i].color = CarExplorerHudStyle.TextSecondaryGlass;
            }
            Arrange();
        }

        /// <summary>One entry's action text and colours (the Tab entry follows the cursor).</summary>
        public void SetEntry(int index, string label, Color chip, Color key, Color action)
        {
            if (index < 0 || index >= count) return;
            chips[index].color = chip;
            keys[index].color = key;
            labels[index].color = action;
            if (SetText(labels[index], label)) Arrange();
        }

        private void AddEntry()
        {
            Image chip = CarExplorerHudStyle.Image("Key", root,
                CarExplorerHudStyle.Rounded(CarExplorerHudStyle.ChipRadius), CarExplorerHudStyle.KeyFill);
            RectTransform chipRect = chip.rectTransform;
            chipRect.anchorMin = chipRect.anchorMax = chipRect.pivot = new Vector2(0f, 0.5f);
            TextMeshProUGUI key = CarExplorerHudStyle.Text("Text", chip.transform, textSize - 1f,
                CarExplorerHudStyle.TextPrimary, FontStyles.Bold, TextAlignmentOptions.Midline);
            CarExplorerHudStyle.Stretch(key.rectTransform);
            TextMeshProUGUI label = CarExplorerHudStyle.Text("Action", root, textSize,
                CarExplorerHudStyle.TextSecondaryGlass, FontStyles.Normal, TextAlignmentOptions.MidlineLeft);
            RectTransform labelRect = label.rectTransform;
            labelRect.anchorMin = labelRect.anchorMax = labelRect.pivot = new Vector2(0f, 0.5f);
            chips.Add(chip);
            keys.Add(key);
            labels.Add(label);
        }

        private void Arrange()
        {
            float x = 0f;
            for (int i = 0; i < count; i++)
            {
                float keyWidth = Mathf.Max(chipHeight,
                    Mathf.Ceil(keys[i].GetPreferredValues(keys[i].text).x) + ChipPadding * 2f);
                RectTransform chipRect = chips[i].rectTransform;
                chipRect.anchoredPosition = new Vector2(x, 0f);
                chipRect.sizeDelta = new Vector2(keyWidth, chipHeight);
                x += keyWidth + ChipGap;
                float labelWidth = Mathf.Ceil(labels[i].GetPreferredValues(labels[i].text).x) + 1f;
                RectTransform labelRect = labels[i].rectTransform;
                labelRect.anchoredPosition = new Vector2(x, 0f);
                labelRect.sizeDelta = new Vector2(labelWidth, chipHeight + 4f);
                x += labelWidth;
                if (i < count - 1) x += Spacing;
            }
            Width = x;
            root.sizeDelta = new Vector2(x, chipHeight + 4f);
        }
    }
}
