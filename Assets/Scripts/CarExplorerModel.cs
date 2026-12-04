using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>The Car Explorer's three views of the hero car.</summary>
public enum CarExplorerView { Normal = 0, XRay = 1, Exploded = 2 }

/// <summary>
/// The continuous adjustments of the panel: Expand and Rotate on the Adjust tab, the section plane's position on the
/// Engineer tab.
/// </summary>
public enum CarExplorerAdjust { Expand = 0, Rotate = 1, Section = 2 }

/// <summary>
/// The stages of the assembly sequence, in build order: what the car is put together from (and taken apart into, in
/// the reverse order). Ids, not texts: the HUD names them in both languages.
/// </summary>
public enum CarExplorerAssemblyStage { Frame, Suspension, Wheels, Powertrain, Interior, Body, Glass, Trim }

/// <summary>
/// The axis a section plane cuts across, in the car's own frame: front to back, side to side, floor to roof.
/// </summary>
public enum CarExplorerSectionAxis { Length = 0, Width = 1, Height = 2 }

/// <summary>
/// The material classes of the estimated mass (each with its density): ids, not texts; the HUD names them in both
/// languages. Reinforced plastic is a glass-filled one, Cable copper with its jacket, Upholstery leather or vinyl over
/// foam, FilterMedia paper or felt.
/// </summary>
public enum CarExplorerMaterialClass
{
    Unknown, Steel, CastIron, Aluminium, Magnesium, Titanium, Zinc, Copper, CopperAlloy, Cable, Rubber, Plastic,
    ReinforcedPlastic, Glass, Upholstery, Textile, CarbonFibre, Ceramic, FilterMedia
}

/// <summary>The visitor's hands in XR, as flags.</summary>
[Flags]
public enum CarExplorerHands { None = 0, Left = 1, Right = 2 }

/// <summary>
/// One node of the hero car's structure tree as the HUD shows it: the vehicle, a system, an assembly, a sub-assembly
/// or a part. Built by the explorer; the HUD only reads it.
/// </summary>
public sealed class CarStructureNode
{
    public string Id;
    public CarNodeKind Kind;
    public string NameEnglish;
    public string NameUzbek;
    public string DescriptionEnglish;
    public string DescriptionUzbek;
    /// <summary>English system name (CarSystems); empty for the vehicle.</summary>
    public string SystemName;
    /// <summary>Main material in English, or empty.</summary>
    public string Material;
    public CarStructureNode Parent;
    public readonly List<CarStructureNode> Children = new List<CarStructureNode>();
    /// <summary>Number of parts (leaves) under this node; 1 for a part.</summary>
    public int PartCount;
    /// <summary>0 for the vehicle, 1 for systems, 2 for assemblies, and so on.</summary>
    public int Depth;
    /// <summary>True when the node can come apart one more level (it has children that move).</summary>
    public bool CanOpen;

    public string Name(bool uzbek) => uzbek && !string.IsNullOrEmpty(NameUzbek) ? NameUzbek : NameEnglish;
    public string Description(bool uzbek) =>
        uzbek && !string.IsNullOrEmpty(DescriptionUzbek) ? DescriptionUzbek : DescriptionEnglish;
}

/// <summary>
/// What the Car Explorer's HUD reads and calls. CarExplorerController implements it and registers itself in
/// CarExplorerModels; the HUD never touches the controller's internals.
/// </summary>
public interface ICarExplorerModel
{
    /// <summary>
    /// Raised after anything the HUD shows changes: view, open path, selection, language, motion, greeting, explode
    /// amount, turn, isolation, dropped parts. Not raised for slider values inside BeginAdjust/EndAdjust.
    /// </summary>
    event Action Changed;

    /// <summary>The vehicle node (systems as its children), or null until the tree is built.</summary>
    CarStructureNode Root { get; }
    CarExplorerView View { get; }
    /// <summary>The assembly that has come out of the car (as one unit or apart), or null.</summary>
    CarStructureNode TakenOut { get; }
    /// <summary>
    /// Nodes that have come apart (their children spread), outermost first. When not empty it starts with TakenOut:
    /// [engine, cylinder head, valve train]. Empty while the taken-out assembly is still in one piece.
    /// </summary>
    IReadOnlyList<CarStructureNode> OpenPath { get; }
    /// <summary>The node whose card is shown, or null.</summary>
    CarStructureNode Selected { get; }
    bool Uzbek { get; }
    /// <summary>True while parts move, the X-ray fades, or a slider gesture runs (BeginAdjust to EndAdjust).</summary>
    bool IsMoving { get; }
    /// <summary>True when the visitor uses the XR rig rather than the desktop walkthrough.</summary>
    bool IsXr { get; }
    /// <summary>The camera the visitor sees through (desktop or XR).</summary>
    Camera ViewCamera { get; }
    /// <summary>True while Remy's welcome should be shown.</summary>
    bool GreetingShown { get; }

    void SetView(CarExplorerView view);
    /// <summary>
    /// Highlights the node and shows its card without moving anything. A node that shares no part with the isolated
    /// node ends the isolation.
    /// </summary>
    void Select(CarStructureNode node);
    /// <summary>
    /// One step further into the node: an assembly still in the car comes out as one unit; a node that is out, or
    /// already separate from its siblings, comes apart one level. Steps along the way (parents) happen first. A node
    /// that shares no part with the isolated node ends the isolation.
    /// </summary>
    void Open(CarStructureNode node);
    /// <summary>Keeps the first `levels` entries of OpenPath apart and puts the deeper ones back together.</summary>
    void CloseTo(int levels);
    /// <summary>Puts the taken-out assembly back into the car (all its levels close).</summary>
    void PutBack();
    /// <summary>One step back: the section ends first, then the isolation; then the deepest apart level closes; then
    /// the taken-out assembly goes back; then the view steps back (exploded, X-ray, normal).</summary>
    void Back();
    /// <summary>
    /// Complete vehicle in the normal view: nothing out, isolated, turned or left out, nothing selected.
    /// </summary>
    void ResetAll();
    void SetLanguage(bool uzbek);
    /// <summary>Hover highlight from the HUD (null clears it); weaker than the selection highlight.</summary>
    void Highlight(CarStructureNode node);
    /// <summary>
    /// World bounds of the node's parts where they will be when the current move ends (where they are when nothing
    /// moves), turned with the taken-out assembly; a part left where it was released counts where it floats. False
    /// for a node without parts, and for inner content (the V6, the internals) that the current state does not draw,
    /// so there is nothing to frame; while the isolation or the section hides parts only drawn parts count, and a node
    /// the isolation or the section hides gives false.
    /// </summary>
    bool TryGetNodeBounds(CarStructureNode node, out Bounds bounds);
    void DismissGreeting();

    /// <summary>The exploded view's amount the car is heading for, 0..1: 0 outside the exploded view, 1 for the full
    /// exploded layout (what the Explode view gives). Any value above 0 is the exploded view. While the assembly
    /// sequence holds the car it is the share of its stages still apart.</summary>
    float ExplodeAmount { get; }
    /// <summary>False while a command's move other than the exploded view's own staggered move runs, and before the
    /// tree is built.</summary>
    bool CanExpand { get; }
    /// <summary>The visitor's turn of the taken-out assembly with its open levels, degrees -180..180 (clockwise seen
    /// from above), on top of the heading the explorer gave it; 0 with nothing out and in the exploded view.</summary>
    float TakenOutYaw { get; }
    /// <summary>True when an assembly is out of the car (not in the exploded view), may turn as a whole, has room to
    /// turn (or may be moved to a place that has it), and no path move runs other than that move to its room to turn
    /// (a turn asked for during it follows when it ends).</summary>
    bool CanRotateTakenOut { get; }
    /// <summary>True while only one node's parts are drawn.</summary>
    bool IsIsolated { get; }
    /// <summary>The node drawn alone, or null.</summary>
    CarStructureNode IsolatedNode { get; }
    /// <summary>True while something is isolated, or when SetIsolated(true) has a subject: the selection, else the
    /// deepest open level, else the taken-out assembly (never the vehicle).</summary>
    bool CanIsolate { get; }
    /// <summary>True when PlaceInFrontOfVisitor has an assembly to bring (the selection's, else the taken-out one)
    /// that relocates, outside the exploded view, with no path move running.</summary>
    bool CanPlaceInFront { get; }
    /// <summary>Parts the visitor pulled out and released where they now float (XR grabs only).</summary>
    int DroppedCount { get; }
    /// <summary>True when ResetPose would change something: exploded, turned, isolated, cut by the section or a part
    /// left out.</summary>
    bool CanResetPose { get; }
    /// <summary>True when Back would change something.</summary>
    bool CanGoBack { get; }

    /// <summary>A slider gesture starts, or goes on: call on press and every frame while the slider is held. Until
    /// EndAdjust (or 0.5 s without a call), IsMoving stays true and slider values raise no Changed. Ignored when
    /// the kind is not allowed now (CanExpand, CanRotateTakenOut, CanSection with the section on); a Rotate press
    /// may first move the assembly to a place with room to turn: the gesture starts at once and its turn follows
    /// when that move ends.</summary>
    void BeginAdjust(CarExplorerAdjust kind);
    /// <summary>Sets the exploded view's amount (0..1). Above 0 from the normal or X-ray view enters the exploded
    /// view (an assembly that is out closes and joins it). 0 outside a gesture, or a gesture ending at 0, returns to
    /// the view it came from. Read ExplodeAmount back for the value kept.</summary>
    void SetExplodeAmount(float amount);
    /// <summary>Turns the taken-out assembly with its open levels (degrees, clamped to -180..180). Read TakenOutYaw
    /// back for the value kept.</summary>
    void SetTakenOutYaw(float degrees);
    /// <summary>The slider gesture ends (also when cancelled). No-op without a gesture.</summary>
    void EndAdjust();
    /// <summary>True: draw only the subject (see CanIsolate) where it is; false: draw the whole car again.</summary>
    void SetIsolated(bool isolated);
    /// <summary>Brings the selection's assembly (else the taken-out one) to the visitor: out of the car when it is in
    /// it, else to a new place in front of the visitor by the same rule.</summary>
    void PlaceInFrontOfVisitor();
    /// <summary>Every part left where it was released glides back to its place.</summary>
    void ReturnDroppedParts();
    /// <summary>True when the node's part, or a part under the node, was left where it was released.</summary>
    bool IsDropped(CarStructureNode node);
    /// <summary>Explode amount 0 (back to the view before), no turn, no isolation, no section, every part back in its
    /// place; the selection, the taken-out assembly and its open levels stay (levels opened in the exploded view close
    /// as it is left).</summary>
    void ResetPose();

    // ---------------------------------------------------------------- engineering data

    /// <summary>
    /// An estimate of the node's mass in kilograms, from its parts' geometry and materials (not a measured or
    /// published figure: the HUD labels it as an estimate). Each part counts its mesh's volume at its world scale
    /// (one sheet for an open surface, a pressed part or glass, a wall for a thin or a large closed one) times the
    /// density of its material class; a node sums its parts. The first request starts measuring every mesh of the car
    /// on a worker thread; the parts are then classified on the main thread within about 1 ms per frame, and
    /// everything is cached for the session. Until a node's parts are all done it gives false: ask again on a later
    /// frame (the whole car takes well under a second). False also for null, a node of another tree, a node without
    /// parts, and before the tree is built.
    /// </summary>
    bool TryGetEstimatedMass(CarStructureNode node, out float kilograms);
    /// <summary>
    /// The material class that most of the node's estimated mass was counted with, and whether that class was assumed:
    /// read from the names of the parts' render materials or from an ancestor's material text rather than the part's
    /// own text. False whenever TryGetEstimatedMass(node) is false.
    /// </summary>
    bool TryGetEstimatedMaterial(CarStructureNode node, out CarExplorerMaterialClass material, out bool assumed);

    // ---------------------------------------------------------------- callouts

    /// <summary>
    /// A point of the node's drawn surface that is seen from `eye`: where a callout's leader may end. The node's
    /// heaviest drawn parts are tried in turn, each at its box's centre, then the centres of its faces and of its
    /// eighth parts; a candidate counts when the line of sight to it first meets a drawn, solid part of this node
    /// (exact meshes; the X-ray glass is seen through, anything else in front blocks it), and the point is where it
    /// meets it.
    /// `skip` passes over that many points that count (0 for the best one: ask for the next when two leaders would end
    /// on one spot). False when no candidate is seen, for a node without drawn parts and before the tree is built.
    /// Meant for a layout, not for every frame (it casts a few rays per candidate).
    /// </summary>
    bool TryGetVisibleAnchor(CarStructureNode node, Vector3 eye, int skip, out Vector3 point);

    // ---------------------------------------------------------------- assembly sequence

    /// <summary>Number of stages of the assembly sequence (CarExplorerAssemblyStage), 0 when there is none.</summary>
    int AssemblyStageCount { get; }
    /// <summary>The stage being built or taken apart now, 0..AssemblyStageCount-1; -1 while no sequence plays and
    /// during its prelude (the move to where it starts).</summary>
    int AssemblyStage { get; }
    /// <summary>How far the whole sequence has come, 0..1 (0 when idle and nothing was played). After a stop or the
    /// end it keeps its value until a command moves the car.</summary>
    float AssemblyProgress { get; }
    /// <summary>True when PlayAssembly would start a sequence: the tree is built, no other move runs and the car can
    /// show the sequence from its current state.</summary>
    bool CanPlayAssembly { get; }
    /// <summary>True while a sequence plays (IsMoving is true meanwhile).</summary>
    bool AssemblyPlaying { get; }
    /// <summary>The stage id at a place in the sequence (index 0..AssemblyStageCount-1, build order).</summary>
    CarExplorerAssemblyStage GetAssemblyStage(int index);
    /// <summary>
    /// true: from the exploded showcase into the whole car, stage by stage in build order (frame, suspension, wheels,
    /// powertrain, interior, body, glass, trim), each stage's parts gliding home while the next wait (stages two or
    /// more ahead of the one under way are drawn as X-ray glass); false: the reverse, from the whole car out to the
    /// exploded showcase. Ends any slider gesture, the isolation and the section first, and starts at once while their
    /// glass still fades back. Raises Changed when the sequence starts, at each stage and when it ends. No-op while
    /// CanPlayAssembly is false.
    /// </summary>
    void PlayAssembly(bool assemble);
    /// <summary>Stops a playing sequence where it is (the stages done so far stay); Changed follows. No-op when
    /// idle.</summary>
    void StopAssembly();

    // ---------------------------------------------------------------- section view

    /// <summary>True when a section can be shown: the tree is built and the view can draw a cut; false in the exploded
    /// view and while the assembly sequence plays.</summary>
    bool CanSection { get; }
    /// <summary>True while the section plane cuts the car: the side toward the visitor's eye is not drawn, parts the
    /// plane runs through are drawn as faint X-ray glass, and the plane is shown.</summary>
    bool SectionActive { get; }
    /// <summary>The axis the plane cuts across (the plane is perpendicular to it).</summary>
    CarExplorerSectionAxis SectionAxis { get; }
    /// <summary>Where the plane stands along its axis, 0..1 across the car's rest bounds on that axis.</summary>
    float SectionPosition { get; }
    /// <summary>Turns the section on or off; Changed follows a change. No-op while CanSection is false.</summary>
    void SetSection(bool on);
    /// <summary>Cuts across another axis (the position stays as a share of the new axis); Changed follows a
    /// change.</summary>
    void SetSectionAxis(CarExplorerSectionAxis axis);
    /// <summary>Moves the plane (clamped to 0..1). A slider drags it as a gesture, as the Expand slider does:
    /// BeginAdjust(CarExplorerAdjust.Section) on the press and every frame while held, this setter on every new value,
    /// EndAdjust when the drag ends; inside the gesture values raise no Changed, outside it a change does. Read
    /// SectionPosition back for the value kept.</summary>
    void SetSectionPosition(float position);
}

/// <summary>Where the HUD finds the active explorer.</summary>
public static class CarExplorerModels
{
    public static ICarExplorerModel Current { get; private set; }
    public static event Action CurrentChanged;

    /// <summary>
    /// True while the visitor's pointer (the mouse with a free cursor, or an XR controller ray) is over the HUD, and
    /// with a locked cursor while the crosshair is over the floating panel. Set by the HUD every frame; on the desktop
    /// the explorer leaves clicks to the HUD while it is true. In XR it is informational: the explorer decides per
    /// hand (its XRI state and HudHands).
    /// </summary>
    public static bool PointerOverHud { get; set; }

    /// <summary>
    /// The part of the desktop view (viewport coordinates) that the HUD's panels leave free. Set by the HUD; the
    /// explorer places taken-out parts inside it. The whole view when no HUD is shown and in XR.
    /// </summary>
    public static Rect HudSafeViewport { get; set; } = new Rect(0f, 0f, 1f, 1f);

    /// <summary>XR: the hands that press or drag on the HUD right now (a control, a slider, the grab bar, a near grab
    /// of the bar). Written by the HUD when a press starts or ends, so every Update of the frame sees it; the
    /// explorer ignores trigger picks and pinch taps of those hands. None on the desktop and without a HUD.</summary>
    public static CarExplorerHands HudHands { get; set; }

    /// <summary>XR: the viewport rectangle (origin bottom-left) of the view camera that the HUD's panel covers, zero
    /// size when nothing is shown or on the desktop. Written by the HUD every XR frame; placement counts the part of a
    /// box behind it as out of view.</summary>
    public static Rect HudOccluder { get; set; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        HudHands = CarExplorerHands.None;
        HudOccluder = Rect.zero;
    }

    public static void Register(ICarExplorerModel model)
    {
        if (model == null || Current == model) return;
        Current = model;
        CurrentChanged?.Invoke();
    }

    public static void Unregister(ICarExplorerModel model)
    {
        if (Current != model) return;
        Current = null;
        CurrentChanged?.Invoke();
    }
}

/// <summary>
/// The desktop inspect camera: it leaves the walking body, frames a node and orbits around it until the visitor
/// walks on. DesktopWalkthroughController drives it; the HUD asks for it and shows its state.
/// </summary>
public static class CarExplorerInspect
{
    /// <summary>True while the camera orbits an inspected node instead of following the walking body.</summary>
    public static bool Active { get; private set; }
    /// <summary>The node being inspected, or null.</summary>
    public static CarStructureNode Target { get; private set; }

    /// <summary>Asks the camera to frame this node (the HUD's Inspect button, a double click).</summary>
    public static event Action<CarStructureNode> Requested;
    /// <summary>Asks the camera to return to the walking body.</summary>
    public static event Action ExitRequested;
    public static event Action ActiveChanged;

    public static void Request(CarStructureNode node) => Requested?.Invoke(node);
    public static void RequestExit() => ExitRequested?.Invoke();

    /// <summary>Called by the camera's owner when inspecting starts, changes target or ends.</summary>
    public static void SetState(bool active, CarStructureNode target)
    {
        if (Active == active && Target == target) return;
        Active = active;
        Target = active ? target : null;
        ActiveChanged?.Invoke();
    }
}

/// <summary>
/// The desktop walking body, as the explorer's framing sees it. When a taken-out assembly has no place in view from
/// where the visitor stands, the explorer glides the body straight back from the car during the move, to where it
/// has one (CarExplorerController.TryStepBack). DesktopWalkthroughController provides it while it is enabled.
/// </summary>
public interface ICarExplorerStepBackBody
{
    /// <summary>True while the body walks in desktop mode with the inspect camera off (never in XR).</summary>
    bool CanStepBack { get; }
    /// <summary>What is left of the current glide (horizontal), zero when none runs.</summary>
    Vector3 StepBackRemaining { get; }
    /// <summary>How far (up to `max`) the body can glide along a horizontal direction without running into anything.</summary>
    float GetStepBackReach(Vector3 direction, float max);
    /// <summary>Glides the body by this horizontal offset over `duration` s (smoothstep), keeping its yaw and pitch;
    /// a walking key or mouse look ends it.</summary>
    void StepBack(Vector3 offset, float duration);
}

/// <summary>Where the explorer finds the walking body for a step back (null without one, and in XR).</summary>
public static class CarExplorerStepBack
{
    public static ICarExplorerStepBackBody Body { get; private set; }

    public static void Register(ICarExplorerStepBackBody body) => Body = body;

    public static void Unregister(ICarExplorerStepBackBody body)
    {
        if (Body == body) Body = null;
    }
}
