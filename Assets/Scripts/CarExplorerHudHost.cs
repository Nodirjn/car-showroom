using System;

/// <summary>The tabs of the Car Explorer panel's rail, top to bottom.</summary>
public enum CarExplorerPanelTab { Adjust = 0, Explore = 1, Engineer = 2, Options = 3 }

/// <summary>
/// What the panel, its pages and the structure tree read from and ask of the HUD. CarExplorerHud implements it. Public,
/// because the public CarExplorerHudTree takes it in its public constructor.
/// </summary>
public interface ICarExplorerHudHost
{
    ICarExplorerModel Model { get; }
    bool Uzbek { get; }
    /// <summary>
    /// The platform's controls and tools (controllers or hands, Follow me, Return parts) rather than the desktop's.
    /// Metrics.Xr is about sizes only: the floating desktop panel has the XR sizes with the desktop's keys and tools.
    /// </summary>
    bool IsXr { get; }
    CarExplorerHudMetrics Metrics { get; }
    /// <summary>
    /// The node whose card is shown: the inspected node while the inspect camera is on, else the selection.
    /// </summary>
    CarStructureNode CardNode { get; }
    bool IsApart(CarStructureNode node);
    bool CanOpen(CarStructureNode node);
    int IndexInOpenPath(CarStructureNode node);
    void HoverNode(CarStructureNode node, CarExplorerHudPointerInfo pointer, bool hovered);
    void SelectNode(CarStructureNode node);
    void OpenNode(CarStructureNode node);
    void NavigateTo(CarStructureNode node);
    /// <summary>Selects the node and shows its card: the Explore tab, About.</summary>
    void ShowCard(CarStructureNode node);
    void SetTab(CarExplorerPanelTab tab);
    void SetHelp(bool open);
    /// <summary>A page's size or content height changed: the panel is laid out again (once per frame).</summary>
    void OnLayoutChanged();

    /// <summary>The help is open (in the page area on the world canvas, or the desktop dock's overlay).</summary>
    bool HelpOpen { get; }
    /// <summary>Desktop: the visitor has hidden the panel (I, Hide panels).</summary>
    bool PanelsHidden { get; }
    /// <summary>XR: the panel stays where the visitor put it (Follow me is off).</summary>
    bool PanelPlaced { get; }
    /// <summary>Desktop: hides or shows the panel (the hint row stays).</summary>
    void SetPanelsHidden(bool hidden);
    /// <summary>
    /// XR and the floating desktop panel: the panel glides to its spot beside the visitor's view now; the XR mode
    /// stays, the desktop forgets where its bar was dragged to.
    /// </summary>
    void BringPanelToVisitor();
    /// <summary>XR: true follows the view (Auto), false leaves the panel where it is (Placed).</summary>
    void SetPanelFollow(bool follow);

    /// <summary>
    /// The callouts in the room are on: by default while something is exploded, out of the car or apart; the
    /// visitor's choice (SetCalloutsOn) overrides that until the explorer is back at rest or the car is complete.
    /// </summary>
    bool CalloutsOn { get; }
    /// <summary>The Engineer tab's Callouts tile: on or off until the explorer is back at rest.</summary>
    void SetCalloutsOn(bool on);
}

/// <summary>What changed since the panel last showed the model, so a refresh touches only what differs.</summary>
[Flags]
internal enum HudChange
{
    None = 0, Root = 1 << 0, Language = 1 << 1, View = 1 << 2, Path = 1 << 3, Selection = 1 << 4,
    Inspect = 1 << 6, Explode = 1 << 7, Yaw = 1 << 8, Isolate = 1 << 9, Dropped = 1 << 10,
    Abilities = 1 << 11, InputSet = 1 << 12, Tab = 1 << 13, Placement = 1 << 14, Metrics = 1 << 15,
    /// <summary>The assembly sequence, the section or the callouts' switch.</summary>
    Engineer = 1 << 16,
    All = ~0
}

/// <summary>The model's state as the panel last showed it.</summary>
internal struct HudSnapshot
{
    public CarStructureNode Root, Selected, TakenOut, IsolatedNode, InspectTarget;
    public CarExplorerView View;
    public bool Uzbek, Inspecting, SelectedDropped;
    /// <summary>Mathf.RoundToInt(ExplodeAmount * 100f).</summary>
    public int ExplodePercent;
    /// <summary>Mathf.RoundToInt(TakenOutYaw).</summary>
    public int YawDegrees;
    public int DroppedCount;
    /// <summary>
    /// Bits: CanExpand 1, CanRotateTakenOut 2, CanIsolate 4, CanPlaceInFront 8, CanResetPose 16, CanGoBack 32,
    /// CanPlayAssembly 64, CanSection 128.
    /// </summary>
    public int Abilities;
    /// <summary>AssemblyStage (-1 idle) and Mathf.RoundToInt(AssemblyProgress * 100f).</summary>
    public int AssemblyStage, AssemblyPercent;
    public bool AssemblyPlaying, SectionActive, CalloutsOn;
    public CarExplorerSectionAxis SectionAxis;
    /// <summary>Mathf.RoundToInt(SectionPosition * 100f).</summary>
    public int SectionPercent;
    public CarExplorerHudInputSet InputSet;
}
