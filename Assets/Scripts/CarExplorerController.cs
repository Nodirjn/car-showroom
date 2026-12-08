using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.XR;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Attachment;
using UnityEngine.XR.Interaction.Toolkit.Filtering;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

/// <summary>
/// VR/desktop explorer of the CarConcept and its V6 as a structure tree (vehicle, systems, assemblies,
/// sub-assemblies, parts), in three views:
/// <list type="bullet">
/// <item>Normal - the complete car.</item>
/// <item>X-ray (T) - the body shell fades into tinted glass (Resources/AurelleXRayGhost.shader) and the engine,
/// cabin, wheels, floor and internals show through it in their own materials.</item>
/// <item>Exploded (O) - every assembly out of the car as one unit, in 3D around it.</item>
/// </list>
/// In the normal and X-ray views a section plane can cut the car open toward the visitor (CarExplorerSection).
/// A click on a part only selects (the outline and the product light, CarExplorerSelectionShowcase); nothing moves.
/// The first click selects the part's assembly as a whole (inside a level that is apart, the unit of that level), every
/// further click on the selection the next level down along the clicked part's chain, down to the single part; a click
/// on a sibling of the selection selects that sibling. Taking an assembly out and apart are the panel's commands (Open,
/// Explode, Place in front of me). A part can be moved by hand: dragged on the desktop (CarExplorerDrag), grabbed in
/// XR; let go of, it stays there with a ghost in its slot. Every transform and material is restored exactly.
/// Implements <see cref="ICarExplorerModel"/> for the HUD, which owns every on-screen panel.
/// </summary>
public sealed partial class CarExplorerController : MonoBehaviour, ICarExplorerModel
{
    [SerializeField] private Transform carRoot;
    [SerializeField] private Camera viewCamera;
    [SerializeField, Min(0.1f)] private float transitionDuration = 0.9f;
    [SerializeField, Min(0.1f)] private float explodeDuration = 1.5f;
    [SerializeField, Min(0.1f)] private float ghostFadeDuration = 0.6f;
    [SerializeField, Min(1f)] private float rayDistance = 20f;
    // A soft top light over the car in the X-ray view, so the dark cabin and the engine read through the glass.
    [SerializeField, Min(0f)] private float xrayLightIntensity = 2.4f;

    // A mesh object of the car: the renderers on one transform.
    private sealed class Part
    {
        public Transform Target;
        public string DisplayName;
        public string Path;
        public Collider SelectionCollider;
        public Renderer[] Renderers;
        public bool OwnsCollider;
        // Mesh bounds in the target's own space, so the box turns with the part.
        public Bounds LocalBounds;
        public bool IsV6Part;
        // The V6 and the generated internals: inside the body, drawn only where they can be seen.
        public bool IsInner;
        // Body skin: turns to glass in the X-ray view.
        public bool IsShell;
        public Node Leaf;
        public Node Assembly;
        // Exact mesh collider in the explorer's own physics scene (ProcessRay); null for a part without a readable
        // mesh (its box picks it).
        public MeshCollider PickCollider;
        public XRGrabInteractable GrabInteractable;
        // Highlight: 0 none, 1 hover (HUD), 2 selected, 3 dimmed (outside the level that is apart).
        public int Tint;
        // Equal to placementStamp while the part is an obstacle for the node being placed (GatherPartBoxes).
        public int PlacementStamp;
        // Pose a grabbed part glides back to after release (local to its parent).
        public Vector3 HomeLocalPosition;
        public Quaternion HomeLocalRotation;
        public Vector3 HomeLocalScale;
        public Vector3 ReturnFromPosition;
        public Quaternion ReturnFromRotation;
        public Vector3 ReturnFromScale;
        public float ReturnT = 1f;
        // Panel manipulation (CarExplorerManipulation, CarExplorerXrInput): hidden by the isolation, left where it was
        // released, moved aside by a dropped part, held still by a hand's pinch that is not a hold yet, and the ghost
        // that marks its slot while it is out.
        public bool IsolationHidden, Dropped, DisplacedByDrop, GrabFrozen;
        public GameObject SlotGhost;
        // The section view (CarExplorerSection): what the cut does to it, its row in the section's tables, its track,
        // whether it is on the move or stands away from its place, and its glass records (made with the tables).
        public SectionCut Section;
        public int SectionIndex = -1;
        public MotionTrack Track;
        public bool SectionMoving, SectionAway, SectionBoxQueued;
        public GhostRenderer[] Ghosts;
    }

    private enum AssemblyKind
    {
        Generic, Wheel, Door, Front, Rear, Roof, Windscreen, BodyFrame, Seats, Cockpit, Floor, Chassis, Engine
    }

    // A node of the structure tree with its motion: its offset from its parent's place (world space), which is the
    // assembly's move out of the car for an assembly and the spread of its level for the nodes below.
    private sealed class Node
    {
        public readonly CarStructureNode Info = new CarStructureNode();
        public Node Parent;
        public readonly List<Node> Children = new List<Node>();
        // Parts that are this node's own (leaves), and every part under it.
        public readonly List<Part> Parts = new List<Part>();
        public readonly List<Part> AllParts = new List<Part>();
        public Node Assembly;
        public AssemblyKind Kind;
        public string Key;
        public CarPartInfo PartInfo;
        public Transform Source;
        public bool Generated;
        public SpreadHint Hint;
        public bool HintIsWorld;
        public float Distance = 1f;
        public Bounds RestBounds;
        public int Index;
        // Sibling order: rule groups by their table position, everything else by creation.
        public int Order;
        public int Created;
        public Vector3 SpreadOffset;
        // While this node is apart it stands this much further out of its parent's cluster (ComputePull).
        public Vector3 PullOffset;
        public Vector3 Offset, From, Target, World;
        public bool Moving, Spreading;
        public float Delay;
        // Assemblies only.
        public float Yaw, FromYaw, TargetYaw;
        public Vector3 YawPivot;
        public Vector3 FocusOffset;
        // Some of its parts hang under another assembly's parts, so it cannot turn as a whole (GetFocusYaw).
        public bool TurnBlocked;
        // Its way between places (offsets; BuildPath) while it moves, and when on it it turns.
        public Vector3[] Path;
        public int PathCount;
        public float PathLength, PathTurnStart, PathTurnEnd;
        // The stretch of a move's time this node moves in (SetMoveWindows).
        public float WindowStart, WindowEnd = 1f;
        public float FocusYaw;
        public Vector3 FocusPivot;
        public Vector3 ExplodeOffset;
        public float ExplodeDelay;
        // -1 / +1: the car's left / right side; 0: on the centre line.
        public float Side;
        // Inside the body: taking it out runs through the shell, so the normal view turns to X-ray for it.
        public bool Enclosed;
        // False: it stays in place and only comes apart (the floor tub, the underbody that carries the car).
        public bool Relocates = true;
        public bool Inner;
        public bool InBay;
        public Vector3 Axle;
        // Inner content: its renderers as found, and whether they are drawn now.
        public Renderer[] InnerRenderers;
        public bool[] InnerEnabled;
        public ShadowCastingMode[] InnerShadows;
        public Collider[] InnerColliders;
        public bool InnerShown = true;
        public bool InnerNeededDuringMove;
        // Panel manipulation (CarExplorerManipulation): the visitor's turn of a taken-out assembly, what the isolation
        // draws, parts of other assemblies it carries, a scrub's touch, and its inner parts.
        public float UserYaw;
        public bool IsolationShows, CarriesForeign, ScrubChanged;
        public Part[] InnerParts;
    }

    private sealed class ControllerPose
    {
        public InputAction AimPosition;
        public InputAction AimRotation;
        public InputAction DevicePosition;
        public InputAction DeviceRotation;
    }

    // One animated transform (a part). Its pose is its rest pose plus its owner's world offset; a part under another
    // moving part keeps its offset relative to that one (and turns with it).
    private sealed class MotionTrack
    {
        public Transform Node;
        public MotionTrack ParentTrack;
        public Node Owner;
        public Node Assembly;
        public Vector3 RestLocalPosition;
        public Quaternion RestLocalRotation;
        public Vector3 RestLocalScale;
        public Vector3 RestWorldPosition;
        // The parent's world -> local matrix and world rotation at rest (a static or only moved parent).
        public Matrix4x4 ParentWorldToLocal;
        public Quaternion ParentRestRotation;
        // What a grab or an interrupted return left on top of the computed pose, faded out by the move.
        public Vector3 FromResidual;
        public Quaternion FromRotationResidual;
        public Vector3 FromScale;
        public bool Moving;
        // The part this track moves, or null.
        public Part Part;
        // A scrub measured a residual on it (CaptureResiduals): written while the residual fades.
        public bool ScrubResidual;
    }

    // One renderer of the body shell and its glass state (X-ray view).
    private sealed class GhostRenderer
    {
        public Renderer Renderer;
        public Part Part;
        // The renderer's own materials, read when it turns to glass and put back exactly when it turns back.
        public Material[] Original;
        public Material[] SolidPhase;
        public Material[] GlassPhase;
        public MaterialPropertyBlock[] Blocks;
        public ShadowCastingMode OriginalShadows;
        public bool Swapped;
        public bool GlassPhaseActive;
        // Inner layers (trims, inner hood and hatch panels, seals) are fainter glass than the outer skin.
        public float GlassOpacity = 1f;
        // The section's glass (CarExplorerSection.GetGhostOpacity): its opacity, and whether it holds the glass now.
        public float CutOpacity;
        public bool CutLook;
        public float Amount;
        public float Target;
    }

    private struct RayHitEntry
    {
        public float Distance;
        public Collider Collider;
        public Vector3 Point;
        public bool Precise;
    }

    [Serializable]
    private sealed class PartVoiceCue
    {
        public string componentName;
        public AudioClip clip;
    }

    [SerializeField] private Transform presenterRoot;
    [SerializeField] private AudioSource presenterAudioSource;
    [SerializeField] private AudioClip greetingClip;
    [SerializeField] private List<PartVoiceCue> partVoiceCues = new List<PartVoiceCue>();
    [SerializeField, Min(0.5f)] private float greetingDistance = 2.8f;
    [SerializeField, Min(1f)] private float greetingDisplayDuration = 7f;
    private ShowroomPresenterAgent presenterAgent;

    // Declared first: tools look the parts up by their Target field.
    private readonly List<Part> parts = new List<Part>();
    private readonly List<Node> assemblies = new List<Node>();
    private readonly List<Node> allNodes = new List<Node>();
    private readonly List<MotionTrack> motionTracks = new List<MotionTrack>();
    private readonly List<Node> movingNodes = new List<Node>();
    private readonly List<MotionTrack> movingTracks = new List<MotionTrack>();
    private readonly Dictionary<Transform, MotionTrack> trackByTransform = new Dictionary<Transform, MotionTrack>();
    private readonly Dictionary<Transform, Part> partByTransform = new Dictionary<Transform, Part>();
    private readonly Dictionary<Collider, Part> partByCollider = new Dictionary<Collider, Part>();
    private readonly Dictionary<Collider, Part> partByPickCollider = new Dictionary<Collider, Part>();
    private readonly Dictionary<CarStructureNode, Node> nodeByInfo = new Dictionary<CarStructureNode, Node>();
    private readonly Dictionary<Transform, CarPartInfo> taggedByTransform = new Dictionary<Transform, CarPartInfo>();
    private readonly Dictionary<string, Node> nodesByKey = new Dictionary<string, Node>();
    private readonly Dictionary<string, Node> systemsByName = new Dictionary<string, Node>();
    private readonly HashSet<string> usedIds = new HashSet<string>();
    private int createdNodes;
    private readonly List<Transform> hierarchyScratch = new List<Transform>();
    private readonly List<Renderer> hiddenFineDetail = new List<Renderer>();
    private readonly List<InputAction> actions = new List<InputAction>();
    private readonly List<GhostRenderer> ghostRenderers = new List<GhostRenderer>();
    private readonly Dictionary<Renderer, GhostRenderer> ghostByRenderer = new Dictionary<Renderer, GhostRenderer>();
    private readonly List<Bounds> spreadBoxes = new List<Bounds>();
    private readonly List<Node> spreadOrder = new List<Node>();
    private readonly List<Bounds> explodeBoxes = new List<Bounds>();
    private readonly List<Node> explodeOrder = new List<Node>();
    private readonly List<Node> chainScratch = new List<Node>();
    private readonly List<Node> openPath = new List<Node>();
    private readonly List<CarStructureNode> openPathInfo = new List<CarStructureNode>();

    private InputAction selectAction;
    private InputAction leftSelectAction;
    private InputAction explodeAction;
    private InputAction restoreAction;
    private InputAction resetAction;
    private ControllerPose rightControllerPose;
    private ControllerPose leftControllerPose;
    private Transform engineRoot;
    private Transform internalsRoot;
    private Part carRootPart;
    private Node root;
    // The car's rest geometry centre and bounds (world), and its horizontal axes: toward the front section / V6,
    // and to the car's right.
    private Vector3 carRestCenter;
    private Bounds carRestBounds;
    private Vector3 carForward = Vector3.forward;
    private Vector3 carRight = Vector3.right;
    private XRInteractionManager ownedInteractionManager;
    private XRInteractionManager interactionManager;
    private XRSelectFilterDelegate partGrabFilter;
    private readonly List<Part> returningParts = new List<Part>();
    private readonly List<Material> materialScratch = new List<Material>();
    private MaterialPropertyBlock highlightBlock;
    private Camera[] cameraBuffer = new Camera[4];
    private Camera originCamera;
    private Transform originCameraParent;
    private Transform originCache;
    private float showroomFloorHeight;
    // The view, the assembly out of the car (as one unit or apart; in the exploded view the one taken apart in
    // place), the levels that are apart (openPath, outermost first), the selection and the HUD's hover.
    private CarExplorerView view = CarExplorerView.Normal;
    private Node takenOut;
    private Node selected;
    private Node hovered;
    // The deepest level that is apart; everything outside it is dimmed (null: nothing dimmed).
    private Node dimFocus;
    // The part last clicked or grabbed inside the selection (for voice cues and tools), or null.
    private Part selectedPart;
    // 0 normal, 1 X-ray, 2 exploded: kept as an int for tools that read the explorer's view.
    private int currentLevel;
    // Progress of the running move (1 = at rest in the current configuration).
    private float transitionT = 1f;
    private float transitionLength = 1f;
    // The part of the move each node takes (the move's length minus the largest start delay).
    private float transitionSpan = 1f;
    private float transitionClock;
    private bool phasedMotion;
    private bool ghostAnimating;
    private bool wasMoving;
    private Light xrayLight;
    private float xrayLightLevel;
    // Whether the drawn inner content casts its authored shadows now (UpdateInnerRendering).
    private bool innerCastOn;
    private float nextGreetingCheck;
    private float greetingHideTime;
    private float greetingShownTime;
    private bool greetingShown;
    private bool greetingCompleted;
    private bool showUzbek;
    private bool ownsAudioSource;
    private bool initialized;
    private bool registered;
    private Vector3 cameraPivot;
    private Vector3 cameraUp = Vector3.up;
    private float cameraOrbitDistance = 8f;
    // X-ray glass: the shared shader and its two render-state set-ups (see AurelleXRayGhost.shader).
    private Shader ghostShader;
    private bool ghostShaderUnavailable;
    private Material ghostSolidMaterial;
    private Material ghostGlassMaterial;
    // Exact picking: the car's meshes as colliders in a physics scene of their own, so nothing else (walkers, Remy,
    // XR casts) collides with them. Cooked on worker threads after start; until then the part boxes are used.
    private static int pickSceneCount;
    private Scene pickScene;
    private PhysicsScene pickPhysics;
    private JobHandle pickBakeHandle;
    private NativeArray<EntityId> pickBakeMeshIds;
    private bool pickBakeScheduled;
    private int pickBakeFrames;
    private bool pickReady;
    private bool applicationQuitting;
    private readonly List<Part> pickParts = new List<Part>();
    private readonly RaycastHit[] mainHits = new RaycastHit[96];
    private readonly RaycastHit[] pickHits = new RaycastHit[64];
    private RayHitEntry[] rayEntries = new RayHitEntry[160];
    private readonly Collider[] keepOutBuffer = new Collider[96];
    private GameObject premiumCollection;
    private readonly List<Bounds> keepOuts = new List<Bounds>();
    // Planned boxes of the drawn parts around a node being placed, and their parts (GatherPartBoxes).
    private readonly List<Bounds> partBoxes = new List<Bounds>();
    private readonly List<Part> partBoxOwners = new List<Part>();
    private int placementStamp;
    private readonly Collider[] overlapBuffer = new Collider[128];
    // The car's footprint and box in its own axes (MeasureFootprint) and its top seen from above (EnsureBodyHeights).
    private float bodyCenterF, bodyHalfF, bodyCenterR, bodyHalfR;
    private float footprintCenterF, footprintHalfF, footprintCenterR, footprintHalfR;
    private float[] bodyHeights;
    private int bodyCellsF, bodyCellsR;
    private float bodyCellOriginF, bodyCellOriginR;
    private readonly RaycastHit[] heightHits = new RaycastHit[128];
    // An assembly's path while it is built (BuildPath); whether the move runs its kinds one after another.
    private readonly List<Vector3> pathScratch = new List<Vector3>();
    private bool windowedMotion;
    // The view placement works for (PreparePlacementView): the camera's, or, while the desktop inspect camera is away
    // from the body and flies back to it, the walking view it left (recorded every frame while it follows the body).
    private bool placementFromWalk;
    private Vector3 placementEye;
    // Where the visitor's eye is now; placementEye is where it will be once a step back (planned in this command, or
    // under way) is done, and then placementShifted is true (the view is then projected by hand, like the walking
    // view). pendingStepBack: planned in this command, started with the move (BeginMotion).
    private Vector3 placementBodyEye;
    private bool placementShifted;
    private Vector3 pendingStepBack;
    private Quaternion placementRotation = Quaternion.identity;
    private Quaternion placementInverse = Quaternion.identity;
    private float placementTanX = 1f, placementTanY = 0.5f, placementNear = 0.05f;
    // XR: the part of the view the HUD's panel covers (CarExplorerModels.HudOccluder), zero size when none counts.
    private Rect placementOccluder;
    private bool walkViewKnown;
    private Camera walkCamera;
    private Vector3 walkEye;
    private Quaternion walkRotation = Quaternion.identity;
    private float walkTanX = 1f, walkTanY = 0.5f, walkNear = 0.05f;
    private bool inspectSeen;
    private bool inspectReturnPending;
    private float inspectReturnClock;
    private Vector3 inspectReturnLocal;
    private int inspectStillFrames;
    // The podium under the car (Circular Display), seen from above: the exploded view keeps the tagged assemblies on it.
    private bool hasPodium;
    private Vector2 podiumCenter;
    private float podiumRadius;
    // A desktop press while the inspect camera orbits: it picks on release unless the pointer was dragged.
    private bool pointerArmed;
    // The second press of a double click belongs to the walkthrough's inspect camera (it frames what the first
    // press selected); the same window as DesktopWalkthroughController's.
    private float lastPressTime = float.NegativeInfinity;
    private Vector2 lastPressPosition;
    private Vector2 pointerTravel;
    private Vector2 pointerPressPosition;
    private float pointerMaxTravel;
    // Walking: the press's time, whether its ray was the car's (no UI took it), and the part it picked and where.
    private float pointerPressTime;
    private bool pointerPressPicked;
    private Part pointerPressPart;
    private Vector3 pointerPressPoint;

    private const float GhostFadeShadowsAt = 0.5f;
    // A taken-out assembly comes to the visitor (ComputeFocusOffset): its centre comfortably this far ahead of the eye
    // (horizontally; not nearer than FocusEyeDistanceMinXr in XR), as far as it needs to fill about FocusFill of the
    // view's height and fit FocusFreeFit of the free view, further by up to FocusDistanceStretch; nearer, in
    // FocusDistanceStep steps, down to the near limit: its box FocusNearClearance (FocusNearClearanceXr in XR) from the
    // eye horizontally and at most FocusFillLimit of the view's height.
    private const float FocusEyeDistanceMin = 1.4f;
    private const float FocusEyeDistanceMinXr = 0.9f;
    private const float FocusEyeDistanceMax = 2.6f;
    private const float FocusDistanceStretch = 0.4f;
    private const float FocusFill = 0.375f;
    private const float FocusFreeFit = 0.9f;
    private const float FocusDistanceStep = 0.15f;
    // In XR the distances are tried in finer steps: a big assembly fits between a visitor and the car only within a
    // few centimetres (the V6, 0.93 m deep, 1.5 m from the car's side: 0.82-0.89 m from the eye).
    private const float FocusDistanceStepXr = 0.05f;
    private const float FocusNearClearance = 0.5f;
    private const float FocusNearClearanceXr = 0.35f;
    private const float FocusFillLimit = 0.65f;
    // At about chest height: its centre between these depths below the eye where the middle of the free view allows,
    // its top at most FocusTopAboveEye over the eye; FocusLifts higher or lower when that is taken.
    private const float FocusChestBelowEye = 0.75f;
    private const float FocusTopAboveEye = 0.1f;
    private static readonly float[] FocusLifts = { 0f, -0.15f, 0.15f, -0.3f, 0.3f };
    // Its place lies on the horizontal line from the assembly to the eye; only when nothing there keeps the rules does
    // it turn round the eye by these angles (either way). The costs: per degree of turn (more than any change of
    // distance or height, so it comes toward the visitor instead of across the view), per metre nearer or further than
    // the comfortable distance, per metre off the chest height.
    private static readonly float[] FocusTurns =
        { 0f, 3f, 6f, 10f, 14f, 18f, 23f, 29f, 36f, 44f, 53f, 63f, 74f, 86f, 98f, 112f, 128f, 146f, 165f, 180f };
    private const float FocusTurnCost = 1f;
    private const float FocusNearerCost = 0.4f;
    private const float FocusFurtherCost = 1.2f;
    private const float FocusLiftCost = 1f;
    // The car's footprint (its rest bounds in its own axes, seen from above) grown by this much: a taken-out assembly,
    // with every open level, ends outside it (over the roof or the bonnet counts as inside).
    private const float FootprintMargin = 0.15f;
    // Desktop framing: with no place keeping every rule for the visitor's eye, the walking body glides straight back
    // from the car during the move (CarExplorerStepBack), the least number of StepBackStep steps up to StepBackMax
    // that gives one.
    private const float StepBackMax = 1.5f;
    private const float StepBackStep = 0.15f;
    // The car's top is sampled on a grid of this cell size (EnsureBodyHeights); a travelling assembly's bottom clears it
    // by PathClearance, and its path's corners are rounded over PathCornerRadius (BuildPath).
    private const float BodyCell = 0.1f;
    private const float PathClearance = 0.12f;
    private const float PathCornerRadius = 0.1f;
    // A door or a wheel leaves its place sideways only when that keeps its box this far (horizontally) from the eye.
    private const float PathViewerClearance = 0.35f;
    // BuildPath checks the path it built at this many points and, where it runs into another part after leaving its
    // place, raises the way over the car by PathRaiseStep, at most PathRaiseTries times.
    private const int PathCheckSamples = 240;
    private const float PathRaiseStep = 0.15f;
    private const int PathRaiseTries = 3;
    // Shares of transitionDuration: an assembly's travel on its path (each, when one goes home while another comes out),
    // and a level's opening or closing before or after it (SetMoveWindows).
    private const float MoveTravelWeight = 1f;
    private const float MoveTravelSharedWeight = 0.75f;
    private const float MoveLevelWeight = 0.2f;
    // A taken-out assembly further than FocusEyeDistanceMax + FocusRefitSlack from the eye comes to the visitor again
    // when a level opens or closes, and a new place is never more than FocusRefitFurther further from the eye than the
    // one it has (RefitTakenOut).
    private const float FocusRefitSlack = 1f;
    private const float FocusRefitFurther = 1f;
    // Back from the inspect camera: its flight to the body ends within this time (TrackWalkingView).
    private const float InspectReturnTimeout = 2f;
    private const float FocusMaxHeight = 3.3f;
    private const float ExplodeMaxHeight = 3.95f;
    // Parts stay this far above the floor or display (the display's LED ring stands 0.07 m proud).
    private const float FloorClearance = 0.09f;
    private const float ViewerCapsuleRadius = 0.55f;
    // Children of a node that comes apart keep this gap between their boxes; assemblies in the exploded view this one.
    private const float SiblingGap = 0.03f;
    private const float ExplodeGap = 0.05f;
    // A level pulled out toward the viewer keeps this far (horizontally) from their eye.
    private const float PullViewerClearance = 0.6f;
    private const float PullMinHeight = 0.8f;
    // An open level below the assembly comes toward the eye, to about this far from it (horizontally), but in the
    // exploded view never more than PullTravelMax from where it was; it turns around the eye by these steps (either
    // way) to find room.
    private const float PullEyeDistance = 1.3f;
    // In XR a level comes as near as the assembly does (FocusEyeDistanceMinXr) and keeps the XR clearance.
    private const float PullEyeDistanceXr = 0.9f;
    private const float PullViewerClearanceXr = 0.35f;
    // In XR an opened assembly too big for the view so near backs toward the car by these steps, at most this far
    // (KeepOutOfFootprint).
    private const float FocusBackStep = 0.1f;
    private const float FocusBackMax = 1.5f;
    private const float PullTravelMax = 2.5f;
    // A taken-out assembly stays by the car: its box within NearCarReach (horizontally) of the grown footprint, unless
    // the visitor asked for it (Place in front of me: placingInFront). Its open levels come at most PullNearTravel
    // toward the eye and end within PullNearMax of where they stood; with no such place they take the nearest clear
    // one in PullClearStep steps (FindClearPull).
    private const float NearCarReach = 0.8f;
    private const float PullNearTravel = 0.6f;
    private const float PullNearMax = 1.4f;
    private const float PullClearStep = 0.1f;
    private bool placingInFront;
    private static readonly float[] PullTurns = { 0f, 12f, 24f, 36f, 50f };
    // Nearer first, then further (a visitor looking up sees a level below the eye only further away).
    private static readonly float[] PullDistanceSteps = { 0f, -0.25f, 0.35f, 0.7f };
    // What is placed for the visitor stays below the eye by this much, so it is looked at, not up to.
    private const float BelowEye = 0.25f;
    // A placement counts as in view when this share of its screen box lies in the free part of the view: the part the
    // HUD leaves free on the desktop (CarExplorerModels.HudSafeViewport), the central 70 % of the field of view in XR.
    private const float ViewShareRequired = 0.85f;
    private static readonly Rect XrViewArea = new Rect(0.15f, 0.15f, 0.7f, 0.7f);
    private static readonly float[] GenericTurns = { 0f, 30f, -30f, 60f, -60f, 90f, -90f, 120f, -120f, 150f, -150f, 180f };
    // Tagged assemblies in the exploded view stay this far inside the podium's edge, on tiers this far apart.
    private const float PodiumInset = 0.2f;
    private const float ExplodeTierStep = 0.6f;
    private const int ExplodeTiers = 6;
    // While the inspect camera orbits on a left drag, a press that moves this far (pixels) is no click; the
    // walkthrough starts the orbit at the same travel (DesktopWalkthroughController.DragThresholdPixels).
    private const float ClickSlop = 4f;
    // Assembly move, then spread (or spread collapses, then the move back): the share of the move each takes.
    private const float FirstPhaseShare = 0.62f;
    private const float SecondPhaseStart = 0.32f;
    // The selection and the hover keep their own materials: CarExplorerSelectionShowcase outlines and lights them.
    // While a level is apart, the rest of the car darkens this much, so the open level reads clearly.
    private const float DimAmount = 0.4f;
    private static readonly int GltfBaseColorId = Shader.PropertyToID("baseColorFactor");
    private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
    private static readonly int ColorId = Shader.PropertyToID("_Color");
    private static readonly int GltfBaseMapId = Shader.PropertyToID("baseColorTexture");
    private static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");
    private static readonly int MainTexId = Shader.PropertyToID("_MainTex");
    private static readonly int GltfMetallicId = Shader.PropertyToID("metallicFactor");
    private static readonly int GltfRoughnessId = Shader.PropertyToID("roughnessFactor");
    private static readonly int MetallicId = Shader.PropertyToID("_Metallic");
    private static readonly int SmoothnessId = Shader.PropertyToID("_Smoothness");
    private static readonly int GhostApproxColorId = Shader.PropertyToID("_ApproxColor");
    private static readonly int GhostApproxMapId = Shader.PropertyToID("_ApproxMap");
    private static readonly int GhostApproxMapStId = Shader.PropertyToID("_ApproxMap_ST");
    private static readonly int GhostApproxSmoothnessId = Shader.PropertyToID("_ApproxSmoothness");
    private static readonly int GhostApproxMetallicId = Shader.PropertyToID("_ApproxMetallic");
    private static readonly int GhostFadeId = Shader.PropertyToID("_Fade");
    private static readonly int GhostHighlightId = Shader.PropertyToID("_Highlight");
    private static readonly int GhostZWriteId = Shader.PropertyToID("_ZWrite");
    private static readonly int GhostGlassOpacityId = Shader.PropertyToID("_GlassOpacity");
    private static readonly int GhostCullId = Shader.PropertyToID("_Cull");
    private const string GhostShaderResource = "AurelleXRayGhost";
    private const string GhostShaderName = "Aurelle/X-Ray Ghost";
    private const float GrabReturnDuration = 0.35f;
    // CarConcept node names: words that run together or are abbreviated, and the few names the rules cannot word well.
    private static readonly Dictionary<string, string> PartNameWords = new Dictionary<string, string>
    {
        { "Topgrill", "Top Grille" }, { "Floormats", "Floor Mats" }, { "Taillights", "Tail Lights" },
        { "Turnsignals", "Turn Signals" }, { "Rearwindow", "Rear Window" }, { "Dash", "Dashboard" },
        { "Accel", "Accelerator" }, { "Gasket", "Seal" }, { "Mid", "Centre" }, { "Under", "Underside" }
    };
    private static readonly string[] CabinPartWords = { "Dash", "Seats", "Steering", "Pedal", "Floormats" };
    private static readonly Dictionary<string, string> PartNameOverrides = new Dictionary<string, string>
    {
        { "CarConcept", "Underbody" }, { "BodyPanelsColor2", "Lower Body Panels" },
        { "BodyWindowsRearSides", "Rear Side Windows" }, { "BodyTaillightsPanels", "Tail Light Panels" },
        { "BodyWindshieldWipersBase", "Wiper Base" }, { "InteriorSteeringDashColumn", "Steering Column" },
        { "InteriorSeatsColor2", "Seat Trim" }, { "InteriorSeatsFrame", "Seat Frame" }
    };

    // ---------------------------------------------------------------- ICarExplorerModel

    public event Action Changed;

    public CarStructureNode Root => root != null ? root.Info : null;
    public CarExplorerView View => view;
    public CarStructureNode TakenOut => takenOut != null ? takenOut.Info : null;
    public IReadOnlyList<CarStructureNode> OpenPath => openPathInfo;
    public CarStructureNode Selected => selected != null ? selected.Info : null;
    public bool Uzbek => showUzbek;
    public bool IsMoving => transitionT < 1f || ghostAnimating || scrubbing || adjusting;
    public bool IsXr => IsXrView();
    public Camera ViewCamera => viewCamera;
    public bool GreetingShown => greetingShown;

    // Every command that starts a move or ends the isolation ends a slider's gesture first (EndAdjust).

    public void SetView(CarExplorerView next)
    {
        if (!initialized)
            return;
        EndAdjust();
        ChangeView(next);
    }

    public void Select(CarStructureNode node)
    {
        if (!initialized)
            return;
        Node target = NodeOf(node);
        // A new selection stops the assembly sequence where it is, now rather than on the next frame (PollAssembly).
        if (target != selected)
            StopAssemblyForCommand();
        // A node outside the isolated one ends the isolation; inside it, an ancestor, or nothing keep it.
        if (isolated != null && target != null && !SharesParts(isolated, target))
        {
            EndAdjust();
            ApplyIsolation(null);
            NotifyChanged();
        }
        SelectNode(target, null);
    }

    public void Open(CarStructureNode node)
    {
        if (!initialized)
            return;
        Node target = NodeOf(node);
        if (target == null)
            return;
        EndAdjust();
        if (isolated != null && !SharesParts(isolated, target))
        {
            ApplyIsolation(null);
            NotifyChanged();
        }
        if (target.Assembly == null)
        {
            // The vehicle and the systems never move as a unit: they are only explained.
            SelectNode(target, null);
            return;
        }
        OpenTo(target, null, true);
    }

    public void CloseTo(int levels)
    {
        if (!initialized)
            return;
        EndAdjust();
        if (levels < 0 || levels >= openPath.Count)
            return;
        openPath.RemoveRange(levels, openPath.Count - levels);
        AfterLevelsChanged();
        SelectNode(levels > 0 ? openPath[levels - 1] : takenOut, null);
    }

    public void PutBack()
    {
        if (!initialized)
            return;
        EndAdjust();
        if (takenOut == null)
            return;
        Node assembly = takenOut;
        // It turns back home on the way (the planned turn is 0 in the car).
        assembly.UserYaw = 0f;
        turnRoomNode = null;
        turnRoomRefused = false;
        takenOut = null;
        openPath.Clear();
        SyncOpenPathInfo();
        StartStateMove(false);
        if (selected != null && selected.Assembly == assembly)
            SelectNode(null, null);
        NotifyChanged();
    }

    public void Back()
    {
        if (!initialized)
            return;
        EndAdjust();
        HideGreeting(greetingShown);
        StopVoice();
        // The section and the isolation are usually the last things turned on, and their end the most visible single
        // step; the section first, since it is drawn over everything else (the isolated node too).
        if (sectionOn)
            EndSection();
        else if (isolated != null)
            ApplyIsolation(null);
        else if (droppedParts.Count > 0)
            ReturnDroppedParts();
        else if (openPath.Count > 0)
            CloseTo(openPath.Count - 1);
        else if (takenOut != null)
            PutBack();
        else if (view == CarExplorerView.Exploded)
            ChangeView(CarExplorerView.XRay);
        else if (view == CarExplorerView.XRay)
            ChangeView(CarExplorerView.Normal);
        NotifyChanged();
    }

    public void ResetAll()
    {
        if (!initialized)
            return;
        EndAdjust();
        SelectNode(null, null);
        StopVoice();
        EndSection();
        if (isolated != null)
            ApplyIsolation(null);
        // Flags and ghosts only: the move below brings every dropped part home (the explode amount and any scrub end
        // with ChangeView and BeginMotion).
        ClearAllDrops();
        if (takenOut != null)
            takenOut.UserYaw = 0f;
        turnRoomNode = null;
        turnRoomRefused = false;
        takenOut = null;
        openPath.Clear();
        SyncOpenPathInfo();
        ChangeView(CarExplorerView.Normal, true);
    }

    public void SetLanguage(bool uzbek)
    {
        if (showUzbek == uzbek)
            return;
        showUzbek = uzbek;
        NotifyChanged();
    }

    public void Highlight(CarStructureNode node)
    {
        if (!initialized)
            return;
        Node next = NodeOf(node);
        if (next == hovered)
            return;
        Node previous = hovered;
        hovered = next;
        RefreshTints(previous);
        RefreshTints(hovered);
    }

    public void DismissGreeting()
    {
        HideGreeting(greetingShown);
    }

    public bool TryGetNodeBounds(CarStructureNode info, out Bounds bounds)
    {
        Node node = NodeOf(info);
        bounds = default;
        if (node == null || node.AllParts.Count == 0)
            return false;
        // Inner content the current state does not draw (the V6 in the closed car) has nothing to frame (the
        // isolation can draw it: IsInnerNeededAtRest).
        if (node.Assembly != null && node.Assembly.Inner && !IsInnerNeededAtRest(node.Assembly))
            return false;
        // Nor has a node the isolation hides.
        if (isolated != null && !SharesParts(isolated, node))
            return false;
        // Nor one the section hides: while either hides parts only the drawn ones count (false when none is drawn).
        return TryGetPlannedBounds(node, true, isolated != null || sectionHiddenCount > 0, true, out bounds);
    }

    private Node NodeOf(CarStructureNode info)
    {
        return info != null && nodeByInfo.TryGetValue(info, out Node node) ? node : null;
    }

    private void NotifyChanged()
    {
        try
        {
            Changed?.Invoke();
        }
        catch (Exception exception)
        {
            Debug.LogException(exception);
        }
    }

    private void SyncOpenPathInfo()
    {
        openPathInfo.Clear();
        foreach (Node node in openPath)
            openPathInfo.Add(node.Info);
    }

    // ---------------------------------------------------------------- lifecycle

    private void Awake()
    {
        if (carRoot == null)
        {
            GameObject car = GameObject.Find("CarConcept");
            if (car != null)
                carRoot = car.transform;
        }

        viewCamera = ResolveActiveViewCamera();

        if (presenterRoot == null)
        {
            GameObject presenter = GameObject.Find("Remy Presenter");
            if (presenter != null)
                presenterRoot = presenter.transform;
        }
        if (presenterRoot != null)
            presenterAgent = presenterRoot.GetComponent<ShowroomPresenterAgent>();
        if (presenterAudioSource == null && presenterRoot != null)
            presenterAudioSource = presenterRoot.GetComponent<AudioSource>();

        if (carRoot != null)
        {
            engineRoot = carRoot.Find("V6_Engine_Prototype(Clone)");
            if (engineRoot == null)
            {
                foreach (Transform candidate in carRoot.GetComponentsInChildren<Transform>(true))
                    if (candidate.name.IndexOf("V6", StringComparison.OrdinalIgnoreCase) >= 0 &&
                        candidate.GetComponentInChildren<Renderer>(true) != null)
                    { engineRoot = candidate; break; }
            }
            internalsRoot = carRoot.Find("Internals");
        }

        if (carRoot == null)
        {
            Debug.LogError("[Car Explorer] Could not find the existing CarConcept root.");
            enabled = false;
            return;
        }

        BuildComponentRegistry();
        if (parts.Count == 0)
        {
            Debug.LogError("[Car Explorer] No enabled mesh components were found.");
            enabled = false;
            return;
        }
        showroomFloorHeight = GetShowroomFloorHeight();
        BuildStructure();
        FindPodium();
        BuildGhostRenderers();
        UpdateInnerRendering(true);
        EnsureXRGrabbables();
        SchedulePickScene();
        InitializeCameraNavigation();
        DestroyStaleRuntimeObjects();
        BuildInputActions();
        initialized = true;
    }

    private void OnEnable()
    {
        foreach (InputAction action in actions)
            action.Enable();
        if (!initialized)
            return;
        SetFineDetailHidden(true);
        UpdateInnerRendering(true);
        RegisterModel();
        NotifyChanged();
    }

    private void OnDisable()
    {
        foreach (InputAction action in actions)
            action.Disable();
        UnregisterModel();
        if (!initialized)
            return;

        // Leave no highlight, pointing gesture or voice behind while the explorer is off, and the car exactly as
        // authored: assembled, in its own materials, every renderer as found.
        SetLowProxyShown(false);
        EndSection();
        hovered = null;
        dimFocus = null;
        SelectNode(null, null);
        foreach (Part part in parts)
            ClearHighlight(part);
        StopVoice();
        ReleaseGrabbedParts();
        ResetXrInput();
        ResetManipulation();
        SnapToRest();
        SyncOpenPathInfo();
        RestoreInnerRendering();
        SetFineDetailHidden(false);
        ResetExhibitLighting();
    }

    private void RegisterModel()
    {
        if (registered)
            return;
        registered = true;
        CarExplorerModels.Register(this);
    }

    private void UnregisterModel()
    {
        if (!registered)
            return;
        registered = false;
        CarExplorerModels.Unregister(this);
    }

    private void Update()
    {
        if (!initialized)
            return;

        // The view can move to another camera at runtime (the player's XR -> desktop fallback, or back);
        // everything below reads only the resolved one.
        Camera activeViewCamera = ResolveActiveViewCamera();
        if (activeViewCamera != null && activeViewCamera != viewCamera)
        {
            viewCamera = activeViewCamera;
            cameraOrbitDistance = Mathf.Max(2f, Vector3.Distance(viewCamera.transform.position, cameraPivot));
            NotifyChanged();
        }

        TrackWalkingView();
        CompletePickScene();
        AnimateParts();
        AnimateScrub();
        UpdateGhosts();
        UpdateXRayLight();
        UpdateExhibitLighting();
        UpdateGrabReturns();
        UpdateSection();
        UpdateCameraNavigation();
        UpdatePresenterGreeting();
        bool moving = IsMoving;
        if (moving != wasMoving)
        {
            wasMoving = moving;
            NotifyChanged();
        }
        // A gesture the HUD no longer feeds (a lost pointer-up) ends by itself.
        if (adjusting && Time.unscaledTime - adjustTouchTime > AdjustTimeout &&
            Time.frameCount - adjustTouchFrame > AdjustTimeoutFrames)
            EndAdjust();

        // While a slider's gesture runs the explorer's own state keys, buttons and picks wait (the panel owns the
        // moment); the language and Esc stay.
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null)
        {
            if (!adjusting)
            {
                if (keyboard.tKey.wasPressedThisFrame) ToggleXRay();
                if (keyboard.oKey.wasPressedThisFrame) ExplodeAll();
                if (keyboard.rKey.wasPressedThisFrame) Back();
                // Arrow keys belong to the walkthrough.
                if (keyboard.rightBracketKey.wasPressedThisFrame || keyboard.pageUpKey.wasPressedThisFrame)
                    ExplodeAll();
                if (keyboard.leftBracketKey.wasPressedThisFrame || keyboard.pageDownKey.wasPressedThisFrame)
                    Back();
            }
            if (keyboard.qKey.wasPressedThisFrame) SetLanguage(false);
            if (keyboard.uKey.wasPressedThisFrame) SetLanguage(true);
            if (keyboard.escapeKey.wasPressedThisFrame)
            {
                DismissGreeting();
                // A drag under way: Esc puts the parts back where they came from (they glide home); the selection
                // stays. While inspecting, Esc only takes the camera back to walking (DesktopWalkthroughController
                // publishes the change after this frame's Updates); the selection stays.
                if (desktopDragging)
                    EndDesktopDrag(true);
                else if (!CarExplorerInspect.Active)
                    SelectNode(null, null);
            }
        }

        Mouse mouse = Mouse.current;
        if (mouse != null && viewCamera != null)
            HandleDesktopPointer(mouse.leftButton.wasPressedThisFrame,
                mouse.leftButton.wasReleasedThisFrame || !mouse.leftButton.isPressed, mouse.delta.ReadValue(),
                mouse.position.ReadValue(), mouse.scroll.ReadValue().y);
        else
        {
            pointerArmed = false;
            if (desktopDragging && !dragByTools)
                EndDesktopDrag(false);
        }

        UpdateXrPicks();

        if (!adjusting)
        {
            if (explodeAction != null && explodeAction.WasPressedThisFrame()) Explode();
            if (restoreAction != null && restoreAction.WasPressedThisFrame()) Back();
            if (resetAction != null && resetAction.WasPressedThisFrame()) ResetAll();
        }
        UpdateSelectionShowcase();
    }

    // The left button on the car. A locked cursor sits under the walkthrough crosshair; Mouse.position can be stale then
    // (macOS). A free pointer over the HUD clicks the HUD, not the car (CarExplorerModels.PointerOverHud is the HUD's
    // own word for it, EventSystem covers any other UI); so does the crosshair over the floating panel. Walking, the
    // press picks the part under the pointer: held (DragHoldSeconds) or moved (DragStartPixels, DragStartLookPixels
    // with the locked cursor, whose movement turns the view) it is dragged (CarExplorerDrag); released before that it
    // is a click that selects (OnPartClicked). A press on empty space clears the selection on release, unless the
    // pointer travelled WalkClickSlop. While the inspect camera orbits on a left drag (CarExplorerInspect.Active), the
    // click picks on release, and only when the pointer moved less than ClickSlop pixels since the press; nothing is
    // dragged then.
    private void HandleDesktopPointer(bool pressed, bool released, Vector2 delta, Vector2 position, float scroll)
    {
        bool locked = Cursor.lockState == CursorLockMode.Locked;
        // A drag the tools drive is theirs alone.
        if (dragByTools)
            return;
        if (desktopDragging)
        {
            if (released || adjusting)
                EndDesktopDrag(false);
            else
                UpdateDesktopDrag(GetPointerRay(locked, position), scroll);
            return;
        }
        if (pressed)
        {
            pointerArmed = false;
            pointerPressPart = null;
            // Locked, the click is at the crosshair: over the floating panel it is the panel's (PointerOverHud), not
            // the car's.
            if (adjusting || (locked ? CarExplorerModels.PointerOverHud : IsPointerOverUi()))
                return;
            Vector2 at = locked ? new Vector2(Screen.width * 0.5f, Screen.height * 0.5f) : position;
            bool second = Time.unscaledTime - lastPressTime <= 0.4f && (at - lastPressPosition).sqrMagnitude <= 36f;
            lastPressTime = second ? float.NegativeInfinity : Time.unscaledTime;
            lastPressPosition = at;
            // The second press of a double click belongs to the walkthrough's inspect camera.
            if (second && !CarExplorerInspect.Active)
                return;
            pointerArmed = true;
            pointerTravel = Vector2.zero;
            pointerPressPosition = position;
            pointerMaxTravel = 0f;
            pointerPressTime = Time.unscaledTime;
            pointerPressPicked = false;
            if (!CarExplorerInspect.Active)
                pointerPressPicked = PickPart(GetPointerRay(locked, position), float.PositiveInfinity,
                    out pointerPressPart, out pointerPressPoint);
        }
        else if (pointerArmed)
            pointerTravel += delta;
        if (!pointerArmed)
            return;
        float travel = pointerTravel.magnitude;
        if (!locked)
            travel = Mathf.Max(travel, (position - pointerPressPosition).magnitude);
        pointerMaxTravel = Mathf.Max(pointerMaxTravel, travel);
        bool inspecting = CarExplorerInspect.Active;
        if (!inspecting && !released && pointerPressPart != null)
        {
            bool moved = pointerMaxTravel >= (locked ? DragStartLookPixels : DragStartPixels);
            bool held = Time.unscaledTime - pointerPressTime >= DragHoldSeconds;
            if (moved || held)
            {
                Part part = pointerPressPart;
                pointerArmed = false;
                pointerPressPart = null;
                if (BeginDesktopDrag(part, pointerPressPoint))
                    UpdateDesktopDrag(GetPointerRay(locked, position), scroll);
                return;
            }
        }
        if (!released)
            return;
        pointerArmed = false;
        if (inspecting)
        {
            if (pointerMaxTravel < ClickSlop && (locked || !IsPointerOverUi()))
                ProcessRay(GetPointerRay(locked, position));
            return;
        }
        Part clicked = pointerPressPart;
        pointerPressPart = null;
        if (pointerPressPicked && (clicked != null || pointerMaxTravel < WalkClickSlop))
            OnPartClicked(clicked);
    }

    private static bool IsPointerOverUi()
    {
        return CarExplorerModels.PointerOverHud ||
               (EventSystem.current != null && EventSystem.current.IsPointerOverGameObject());
    }

    private Ray GetPointerRay(bool locked, Vector2 position)
    {
        return locked ? viewCamera.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f)) : viewCamera.ScreenPointToRay(position);
    }

    private Ray GetSelectionRay(ControllerPose pose)
    {
        if (XRSettings.isDeviceActive && TryGetControllerRay(pose, out Ray controllerRay))
            return controllerRay;
        return viewCamera != null ? viewCamera.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f)) : default;
    }

    private bool TryGetControllerRay(ControllerPose pose, out Ray ray)
    {
        ray = default;
        if (pose == null)
            return false;
        InputAction position = pose.AimPosition.controls.Count > 0 ? pose.AimPosition : pose.DevicePosition;
        InputAction rotation = pose.AimRotation.controls.Count > 0 ? pose.AimRotation : pose.DeviceRotation;
        if (position.controls.Count == 0 || rotation.controls.Count == 0)
            return false;

        Quaternion trackedRotation = rotation.ReadValue<Quaternion>();
        float lengthSquared = trackedRotation.x * trackedRotation.x + trackedRotation.y * trackedRotation.y +
                              trackedRotation.z * trackedRotation.z + trackedRotation.w * trackedRotation.w;
        if (lengthSquared < 0.5f)
            return false;
        trackedRotation = Quaternion.Normalize(trackedRotation);

        // Controller and head poses share the XR Origin's tracking space (Camera Offset).
        Vector3 trackedPosition = position.ReadValue<Vector3>();
        Transform trackingSpace = viewCamera != null ? viewCamera.transform.parent : null;
        Vector3 origin = trackingSpace != null ? trackingSpace.TransformPoint(trackedPosition) : trackedPosition;
        Quaternion worldRotation = trackingSpace != null ? trackingSpace.rotation * trackedRotation : trackedRotation;
        ray = new Ray(origin, worldRotation * Vector3.forward);
        return true;
    }

    private bool IsXrView()
    {
        return XRSettings.isDeviceActive || GetXrOrigin(viewCamera) != null;
    }

    // The 'XR Origin' / 'XR Rig' above a camera, cached per camera and parent: Transform.name allocates a
    // new string on every read, and this is asked several times a frame.
    private Transform GetXrOrigin(Camera camera)
    {
        if (camera == null)
            return null;
        Transform parent = camera.transform.parent;
        if (camera != originCamera || parent != originCameraParent)
        {
            originCamera = camera;
            originCameraParent = parent;
            originCache = FindXrOrigin(camera.transform);
        }
        return originCache;
    }

    private static Transform FindXrOrigin(Transform node)
    {
        for (; node != null; node = node.parent)
        {
            string nodeName = node.name;
            if (nodeName.IndexOf("XR Origin", StringComparison.OrdinalIgnoreCase) >= 0 ||
                nodeName.IndexOf("XR Rig", StringComparison.OrdinalIgnoreCase) >= 0)
                return node;
        }
        return null;
    }

    private Camera ResolveActiveViewCamera()
    {
        // Keep the current camera while it is still the right one; enumerate only when it is not, e.g. after the
        // XR rig or the desktop camera was switched off. In XR a head camera under the rig wins.
        bool xr = XRSettings.isDeviceActive;
        bool cachedActive = viewCamera != null && viewCamera.isActiveAndEnabled;
        if (cachedActive && (!xr || GetXrOrigin(viewCamera) != null))
            return viewCamera;

        if (cameraBuffer.Length < Camera.allCamerasCount)
            cameraBuffer = new Camera[Camera.allCamerasCount];
        int count = Camera.GetAllCameras(cameraBuffer);
        if (xr)
        {
            // The cached camera was checked above; skipping it keeps the rig-less XR fallback allocation-free.
            for (int i = 0; i < count; i++)
                if (cameraBuffer[i] != null && cameraBuffer[i] != viewCamera && cameraBuffer[i].isActiveAndEnabled &&
                    FindXrOrigin(cameraBuffer[i].transform) != null)
                    return cameraBuffer[i];
        }

        if (cachedActive)
            return viewCamera;
        Camera mainCamera = Camera.main;
        if (mainCamera != null && mainCamera.isActiveAndEnabled)
            return mainCamera;
        return count > 0 ? cameraBuffer[0] : null;
    }

    // ---------------------------------------------------------------- views and drill-down

    /// <summary>
    /// The next view: normal -> X-ray -> exploded (XR A button). In the exploded view below the full amount (Expand)
    /// it finishes the explode; at the full amount it does nothing.
    /// </summary>
    public void Explode()
    {
        if (!initialized)
            return;
        EndAdjust();
        if (view == CarExplorerView.Normal)
            ChangeView(CarExplorerView.XRay);
        else if (view == CarExplorerView.XRay)
            ChangeView(CarExplorerView.Exploded);
        else if (view == CarExplorerView.Exploded && explodeTarget < 1f)
            ChangeView(CarExplorerView.Exploded);
    }

    /// <summary>Straight to the full exploded view from any view (O, ] or PageUp).</summary>
    public void ExplodeAll()
    {
        if (!initialized)
            return;
        EndAdjust();
        if (view == CarExplorerView.Exploded && explodeTarget >= 1f)
            return;
        ChangeView(CarExplorerView.Exploded);
    }

    /// <summary>
    /// X-ray view on or off (T). An assembly that is out stays out; from the exploded view the car comes back
    /// together as the normal car.
    /// </summary>
    public void ToggleXRay()
    {
        if (!initialized)
            return;
        EndAdjust();
        ChangeView(view == CarExplorerView.Normal ? CarExplorerView.XRay : CarExplorerView.Normal);
    }

    /// <summary>One step back (R, [ or PageDown, XR B button): see <see cref="Back"/>.</summary>
    public void Restore()
    {
        Back();
    }

    /// <summary>The complete car in its own materials, nothing selected (XR left Menu button).</summary>
    public void ResetExplorer()
    {
        ResetAll();
    }

    /// <summary>Puts the assembly that is out back into the car and clears the selection.</summary>
    public void ReturnFocus()
    {
        if (!initialized)
            return;
        EndAdjust();
        PutBack();
        SelectNode(null, null);
    }

    private void ChangeView(CarExplorerView next, bool force = false)
    {
        CarExplorerView previous = view;
        // In the exploded view below the full amount (Expand), the exploded view again finishes the explode, staggered
        // from where the parts are.
        if (next == CarExplorerView.Exploded && previous == CarExplorerView.Exploded && explodeTarget < 1f)
        {
            explodeTarget = 1f;
            StartStateMove(true);
            NotifyChanged();
            return;
        }
        if (next == previous && !force)
            return;
        // The exploded view draws no cut (CanSection).
        if (next == CarExplorerView.Exploded)
            EndSection();
        bool before = previous == CarExplorerView.Exploded;
        // The exploded view shows every assembly as one unit; leaving it, they all go home.
        if (next == CarExplorerView.Exploded || before)
        {
            if (next == CarExplorerView.Exploded)
            {
                // An amount of 0 (Expand) returns to the view the exploded view was entered from.
                if (!before)
                    viewBeforeExplode = previous;
                if (takenOut != null)
                    takenOut.UserYaw = 0f;
                turnRoomNode = null;
                turnRoomRefused = false;
            }
            takenOut = null;
            openPath.Clear();
            SyncOpenPathInfo();
        }
        view = next;
        currentLevel = (int)next;
        explodeTarget = next == CarExplorerView.Exploded ? 1f : 0f;
        if (next == CarExplorerView.Exploded)
            FitExplodeLayout();
        bool staggered = next == CarExplorerView.Exploded || before;
        StartStateMove(staggered, before && next != CarExplorerView.Exploded);
        if (selected != null && takenOut == null && next == CarExplorerView.Normal && selected.Assembly != null &&
            selected.Assembly.Inner && !IsInnerNeededAtRest(selected.Assembly))
            SelectNode(null, null);
        NotifyChanged();
    }

    // Moves everything to the current state: the move, the glass and the inner content's drawing.
    private void StartStateMove(bool staggered, bool collapsing = false)
    {
        UpdateDimming();
        CaptureInnerNeeds();
        BeginMotion(staggered ? explodeDuration : transitionDuration, staggered, collapsing);
        SetGhostTargets();
        FinishInnerNeeds();
        UpdateInnerRendering();
    }

    // A click on a part (desktop, XR trigger, a hand's tap) selects; nothing moves (taking out and apart are the
    // panel's commands). Empty space clears the selection.
    private void OnPartClicked(Part part)
    {
        if (part == null || part.Leaf == null)
        {
            SelectNode(null, null);
            return;
        }
        SelectNode(GetClickSelection(part), part);
    }

    // What a click on the part selects, along its chain [assembly, ..., leaf]: below every level of the chain that is
    // apart (its children stand as units of their own), the outermost node; with the selection on the chain, the
    // next node down (the leaf stays the leaf); with the selection beside the chain in the same assembly, the node of
    // the chain at the selection's depth (a sibling unit).
    private Node GetClickSelection(Part part)
    {
        Node leaf = part.Leaf;
        BuildChain(leaf, chainScratch);
        int count = chainScratch.Count;
        if (count == 0)
            return leaf;
        int least = 0;
        for (int i = 0; i < count - 1; i++)
            if (openPath.Contains(chainScratch[i]))
                least = i + 1;
        int depth = least;
        if (selected != null && selected.Assembly != null && selected.Assembly == leaf.Assembly)
        {
            int at = chainScratch.IndexOf(selected);
            if (at >= 0)
                depth = Mathf.Max(least, at + 1);
            else
            {
                int selectedDepth = 0;
                for (Node node = selected; node != null && node != selected.Assembly; node = node.Parent)
                    selectedDepth++;
                depth = Mathf.Max(least, selectedDepth);
            }
        }
        return chainScratch[Mathf.Min(depth, count - 1)];
    }

    // One step toward `target`: from the tree (fromTree) every level above the node opens and the node itself comes
    // apart; from a click on a part, only the next level along the part's chain opens.
    private void OpenTo(Node target, Part clicked, bool fromTree)
    {
        Node assembly = target.Assembly;
        if (assembly == null)
            return;
        bool changed = false;
        if (takenOut != assembly)
        {
            // Another assembly goes back while this one comes out (or, in the exploded view, comes apart in place).
            if (view != CarExplorerView.Exploded && (!fromTree || target == assembly))
            {
                TakeOut(assembly, assembly, clicked);
                return;
            }
            PrepareTakeOut(assembly);
            changed = true;
        }

        BuildChain(target, chainScratch);
        int common = 0;
        while (common < openPath.Count && common < chainScratch.Count && openPath[common] == chainScratch[common])
            common++;
        if (common < openPath.Count)
        {
            openPath.RemoveRange(common, openPath.Count - common);
            changed = true;
        }
        Node select = target;
        if (fromTree)
        {
            // Every level down to the node opens; the node itself comes apart when it can.
            for (int i = openPath.Count; i < chainScratch.Count; i++)
            {
                Node level = chainScratch[i];
                if (level.Children.Count < 2)
                    break;
                OpenLevel(level);
                changed = true;
            }
        }
        else
        {
            Node next = openPath.Count < chainScratch.Count ? chainScratch[openPath.Count] : target;
            if (next.Children.Count >= 2)
            {
                OpenLevel(next);
                changed = true;
                select = next;
            }
            else
                select = next;
        }
        if (changed)
            AfterLevelsChanged();
        else if (takenOut == assembly && view != CarExplorerView.Exploded && RefitTakenOut())
        {
            // Clicked again from where the visitor now stands, out of view or behind the car: it comes to them.
            foreach (Node node in openPath)
                ComputePull(node);
            foreach (Node node in openPath)
                KeepSpreadInRoom(node);
            KeepOutOfFootprint();
            StartStateMove(false);
            NotifyChanged();
        }
        SelectNode(select, clicked);
    }

    private void OpenLevel(Node node)
    {
        openPath.Add(node);
        ComputeSpread(node);
        ComputePull(node);
    }

    private void AfterLevelsChanged()
    {
        SyncOpenPathInfo();
        // Other open levels turn another circle: room to turn is looked for again.
        ForgetTurnRoom();
        // When the taken-out assembly has to move to a new place, its open levels come out again from there.
        if (RefitTakenOut())
            foreach (Node node in openPath)
                ComputePull(node);
        foreach (Node node in openPath)
            KeepSpreadInRoom(node);
        KeepOutOfFootprint();
        StartStateMove(false);
        NotifyChanged();
    }

    // [assembly, ..., node]
    private static void BuildChain(Node node, List<Node> chain)
    {
        chain.Clear();
        for (Node at = node; at != null && at.Info.Kind != CarNodeKind.System && at.Info.Kind != CarNodeKind.Vehicle;
             at = at.Parent)
            chain.Add(at);
        chain.Reverse();
    }

    // ---------------------------------------------------------------- inner content (V6, internals)

    private void CaptureInnerRendering(Node assembly)
    {
        List<Renderer> renderers = new List<Renderer>();
        List<Part> owners = new List<Part>();
        List<Collider> colliders = new List<Collider>();
        foreach (Part part in assembly.AllParts)
        {
            renderers.AddRange(part.Renderers);
            for (int i = 0; i < part.Renderers.Length; i++)
                owners.Add(part);
            if (part.OwnsCollider && part.SelectionCollider != null)
                colliders.Add(part.SelectionCollider);
        }
        assembly.InnerRenderers = renderers.ToArray();
        // The part of each renderer (the isolation hides parts, not renderers).
        assembly.InnerParts = owners.ToArray();
        assembly.InnerColliders = colliders.ToArray();
        assembly.InnerEnabled = new bool[assembly.InnerRenderers.Length];
        assembly.InnerShadows = new ShadowCastingMode[assembly.InnerRenderers.Length];
        for (int i = 0; i < assembly.InnerRenderers.Length; i++)
        {
            assembly.InnerEnabled[i] = assembly.InnerRenderers[i].enabled;
            assembly.InnerShadows[i] = assembly.InnerRenderers[i].shadowCastingMode;
        }
    }

    // Content inside the body (the V6 alone is 182 draws of 627k triangles) is drawn only where it can be seen: in the
    // X-ray and exploded views, while its assembly is out, while the front section over the bay is out (the bay's
    // content), while the isolated node lies in it or holds it (of it only the isolated parts are drawn), while the
    // section cuts the car (of it only what the cut keeps), and during a move that starts or ends in such a state.
    // While drawn it casts its authored shadows on the desktop high tier (InnerShadowsAllowed: the floating parts shadow
    // each other and the deck), except under the section, whose cut parts would cast uncut shadows; otherwise none.
    private bool IsInnerNeededAtRest(Node assembly)
    {
        if ((isolated != null && assembly.IsolationShows) || sectionOn)
            return true;
        if (view != CarExplorerView.Normal || takenOut == assembly)
            return true;
        return takenOut != null && takenOut.Kind == AssemblyKind.Front && assembly.InBay;
    }

    private void CaptureInnerNeeds()
    {
        foreach (Node assembly in assemblies)
            if (assembly.Inner)
                assembly.InnerNeededDuringMove = assembly.InnerShown;
    }

    private void FinishInnerNeeds()
    {
        foreach (Node assembly in assemblies)
            if (assembly.Inner)
                assembly.InnerNeededDuringMove |= IsInnerNeededAtRest(assembly);
    }

    // The inner content's own shadows: desktop high tier only. PC VR keeps today's cost, and Quest (level 1) never
    // gets them.
    private static bool InnerShadowsAllowed => QualitySettings.GetQualityLevel() >= 5 && !XRSettings.isDeviceActive;

    private void UpdateInnerRendering(bool force = false)
    {
        bool moving = transitionT < 1f;
        bool dropsCleared = false;
        // The section turns casting off: its cut parts would cast uncut shadows.
        bool cast = InnerShadowsAllowed && !sectionOn;
        bool castChanged = cast != innerCastOn;
        innerCastOn = cast;
        foreach (Node assembly in assemblies)
        {
            if (!assembly.Inner || assembly.InnerRenderers == null)
                continue;
            bool visible = IsInnerNeededAtRest(assembly) || (moving && assembly.InnerNeededDuringMove);
            if (visible == assembly.InnerShown && !force)
            {
                // Only the casting changed (the section, or the tier): the drawn content follows it; nothing else does.
                if (castChanged && visible)
                    for (int i = 0; i < assembly.InnerRenderers.Length; i++)
                        if (assembly.InnerRenderers[i] != null)
                            SetInnerShadow(assembly.InnerRenderers[i],
                                cast ? assembly.InnerShadows[i] : ShadowCastingMode.Off);
                continue;
            }
            assembly.InnerShown = visible;
            for (int i = 0; i < assembly.InnerRenderers.Length; i++)
            {
                Renderer renderer = assembly.InnerRenderers[i];
                if (renderer == null) continue;
                renderer.enabled = visible && assembly.InnerEnabled[i] && !assembly.InnerParts[i].IsolationHidden;
                // The authored modes: the builder already set the fine-detail parts to Off.
                SetInnerShadow(renderer, visible && cast ? assembly.InnerShadows[i] : ShadowCastingMode.Off);
            }
            // Hidden parts must not catch rays or grabs either (the own colliders of AllParts are InnerColliders).
            foreach (Part part in assembly.AllParts)
                if (part.OwnsCollider && part.SelectionCollider != null)
                    part.SelectionCollider.enabled =
                        visible && !part.IsolationHidden && part.Section != SectionCut.Hidden;
            // A part left where it was released that is no longer drawn is home at once (it is hidden).
            if (!visible && droppedParts.Count > 0)
                dropsCleared |= SnapDroppedPartsHome(assembly);
        }
        // A forced pass follows the isolation's change, which switched every part's box by its own rule.
        if (force)
            KeepSectionBoxesOff();
        if (dropsCleared)
            NotifyChanged();
    }

    // A renderer in glass (Swap captured its mode and keeps its own Off override) takes the new mode back when it
    // turns back to its own materials (Unswap); only Off applies to it at once.
    private void SetInnerShadow(Renderer renderer, ShadowCastingMode mode)
    {
        if (ghostByRenderer.TryGetValue(renderer, out GhostRenderer ghost) && ghost.Swapped)
        {
            ghost.OriginalShadows = mode;
            if (mode != ShadowCastingMode.Off)
                return;
        }
        renderer.shadowCastingMode = mode;
    }

    private bool SnapDroppedPartsHome(Node assembly)
    {
        bool any = false;
        for (int i = droppedParts.Count - 1; i >= 0; i--)
        {
            Part part = droppedParts[i];
            if (part.Assembly != assembly)
                continue;
            ClearDrop(part);
            returningParts.Remove(part);
            if (part.Target != null)
            {
                part.Target.localPosition = part.HomeLocalPosition;
                part.Target.localRotation = part.HomeLocalRotation;
                part.Target.localScale = part.HomeLocalScale;
            }
            any = true;
        }
        return any;
    }

    private void RestoreInnerRendering()
    {
        foreach (Node assembly in assemblies)
        {
            if (!assembly.Inner || assembly.InnerRenderers == null)
                continue;
            for (int i = 0; i < assembly.InnerRenderers.Length; i++)
            {
                Renderer renderer = assembly.InnerRenderers[i];
                if (renderer == null) continue;
                renderer.enabled = assembly.InnerEnabled[i];
                renderer.shadowCastingMode = assembly.InnerShadows[i];
            }
            foreach (Collider collider in assembly.InnerColliders)
                if (collider != null) collider.enabled = true;
            assembly.InnerShown = true;
        }
    }

    private static bool IsNodeVisible(Node node)
    {
        foreach (Part part in node.AllParts)
            if (IsPartVisible(part))
                return true;
        return node.AllParts.Count == 0;
    }

    // ---------------------------------------------------------------- X-ray glass

    private void BuildGhostRenderers()
    {
        foreach (Part part in parts)
        {
            if (!part.IsShell)
                continue;
            foreach (Renderer renderer in part.Renderers)
            {
                if (renderer == null || ghostByRenderer.ContainsKey(renderer))
                    continue;
                GhostRenderer ghost = new GhostRenderer
                {
                    Renderer = renderer, Part = part,
                    GlassOpacity = IsInnerShell(part.Target.name) || part.Target == carRoot ? 0.3f : 1f
                };
                ghostRenderers.Add(ghost);
                ghostByRenderer.Add(renderer, ghost);
            }
        }
    }

    private bool EnsureGhostMaterials()
    {
        if (ghostSolidMaterial != null && ghostGlassMaterial != null)
            return true;
        if (ghostShaderUnavailable)
            return false;
        if (ghostShader == null)
        {
            ghostShader = Resources.Load<Shader>(GhostShaderResource);
            if (ghostShader == null)
                ghostShader = Shader.Find(GhostShaderName);
            if (ghostShader == null || !ghostShader.isSupported)
            {
                ghostShader = null;
                ghostShaderUnavailable = true;
                Debug.LogWarning("[Car Explorer] Shader '" + GhostShaderName +
                                 "' is unavailable; the X-ray view hides the body shell instead.");
                return false;
            }
        }
        // While fading the nearest panel hides what is behind it, as the solid body does; as glass the far side
        // shows through (see AurelleXRayGhost.shader).
        ghostSolidMaterial = new Material(ghostShader) { name = "Car Explorer X-Ray (fading)" };
        ghostSolidMaterial.SetFloat(GhostZWriteId, 1f);
        ghostSolidMaterial.SetFloat(GhostCullId, (float)CullMode.Back);
        ghostSolidMaterial.renderQueue = (int)RenderQueue.Transparent;
        ghostGlassMaterial = new Material(ghostShader) { name = "Car Explorer X-Ray (glass)" };
        ghostGlassMaterial.SetFloat(GhostZWriteId, 0f);
        ghostGlassMaterial.SetFloat(GhostCullId, (float)CullMode.Off);
        ghostGlassMaterial.renderQueue = (int)RenderQueue.Transparent;
        return true;
    }

    // Glass for the shell in the X-ray view, except the assembly that is out, a part left where it was released (or
    // hung under one) and, while something is isolated, every part it shows (shown solid: the glass is there to see
    // inside the body; alone, the part is what is looked at); for any part the section's plane runs through, in
    // every view; and while the assembly sequence plays, for the stages it shows as glass (IsAssemblyGlass); solid
    // everywhere else.
    private void SetGhostTargets()
    {
        foreach (GhostRenderer ghost in ghostRenderers)
            RetargetGhost(ghost);
    }

    private void RetargetGhost(GhostRenderer ghost)
    {
        if (ghost == null)
            return;
        Part part = ghost.Part;
        bool xray = part.IsShell && view == CarExplorerView.XRay && part.Assembly != takenOut &&
                    !part.DisplacedByDrop && (isolated == null || part.IsolationHidden);
        ghost.Target = xray || part.Section == SectionCut.Glass || IsAssemblyGlass(part) ? 1f : 0f;
        if (ghost.Amount != ghost.Target)
            ghostAnimating = true;
    }

    // Fades with the glass; a downward spot over the car, so it lights the cabin and the bay (and the display
    // just around the car, as a showroom spot would) without reaching the rest of the room. The section's cut opens the
    // same cabin and bay, so it is on with it too.
    private void UpdateXRayLight()
    {
        float target = (view == CarExplorerView.XRay || sectionOn) && xrayLightIntensity > 0f ? 1f : 0f;
        if (xrayLightLevel == target)
            return;
        xrayLightLevel = Mathf.MoveTowards(xrayLightLevel, target, Time.deltaTime / Mathf.Max(0.05f, ghostFadeDuration));
        if (xrayLight == null)
        {
            GameObject lightObject = new GameObject("Car Explorer X-Ray Light");
            // Over the front of the cabin, so the engine bay gets its share.
            Vector3 over = carRestCenter + carForward * (Vector3.Dot(carRestBounds.extents, Abs(carForward)) * 0.3f);
            lightObject.transform.SetPositionAndRotation(
                new Vector3(over.x, carRestBounds.max.y + 1.1f, over.z),
                Quaternion.LookRotation(Vector3.down, carForward));
            xrayLight = lightObject.AddComponent<Light>();
            xrayLight.type = LightType.Spot;
            xrayLight.spotAngle = 105f;
            xrayLight.innerSpotAngle = 60f;
            xrayLight.range = carRestBounds.max.y + 2.4f;
            xrayLight.color = new Color(0.88f, 0.94f, 1f, 1f);
            xrayLight.shadows = LightShadows.None;
        }
        xrayLight.intensity = xrayLightIntensity * Smooth(xrayLightLevel);
        xrayLight.enabled = xrayLightLevel > 0f;
    }

    private static Vector3 Abs(Vector3 v)
    {
        return new Vector3(Mathf.Abs(v.x), Mathf.Abs(v.y), Mathf.Abs(v.z));
    }

    private void UpdateGhosts()
    {
        if (!ghostAnimating)
            return;
        float step = Time.deltaTime / Mathf.Max(0.05f, ghostFadeDuration);
        bool any = false;
        foreach (GhostRenderer ghost in ghostRenderers)
        {
            if (ghost.Amount == ghost.Target)
                continue;
            ghost.Amount = Mathf.MoveTowards(ghost.Amount, ghost.Target, step);
            ApplyGhost(ghost);
            if (ghost.Amount != ghost.Target)
                any = true;
        }
        ghostAnimating = any;
    }

    private void ApplyGhost(GhostRenderer ghost)
    {
        Renderer renderer = ghost.Renderer;
        if (renderer == null)
            return;
        // A part the section's cut hides stays hidden whatever its glass does.
        bool cutAway = ghost.Part.Section == SectionCut.Hidden;
        if (ghost.Amount <= 0f)
        {
            if (ghost.Swapped)
                Unswap(ghost);
            renderer.forceRenderingOff = cutAway;
            return;
        }
        if (!ghost.Swapped && !Swap(ghost))
        {
            // No glass shader on this platform: the shell is simply hidden past half way.
            renderer.forceRenderingOff = cutAway || ghost.Amount >= 0.5f;
            return;
        }
        bool glass = ghost.Amount >= 1f;
        if (glass != ghost.GlassPhaseActive)
        {
            renderer.sharedMaterials = glass ? ghost.GlassPhase : ghost.SolidPhase;
            ghost.GlassPhaseActive = glass;
        }
        WriteGhostBlocks(ghost, GetGhostHighlight(ghost.Part));
    }

    private static float GetGhostHighlight(Part part)
    {
        return part.Tint == 2 ? 1f : part.Tint == 1 ? 0.45f : 0f;
    }

    // Puts the glass materials on, keeping the renderer's own materials (whatever they are now) to put back.
    private bool Swap(GhostRenderer ghost)
    {
        if (!EnsureGhostMaterials())
            return false;
        Renderer renderer = ghost.Renderer;
        renderer.GetSharedMaterials(materialScratch);
        int count = materialScratch.Count;
        if (ghost.Original == null || ghost.Original.Length != count)
        {
            ghost.Original = new Material[count];
            ghost.SolidPhase = new Material[count];
            ghost.GlassPhase = new Material[count];
            ghost.Blocks = new MaterialPropertyBlock[count];
        }
        for (int i = 0; i < count; i++)
        {
            ghost.Original[i] = materialScratch[i];
            ghost.SolidPhase[i] = ghostSolidMaterial;
            ghost.GlassPhase[i] = ghostGlassMaterial;
            if (ghost.Blocks[i] == null)
                ghost.Blocks[i] = new MaterialPropertyBlock();
            else
                ghost.Blocks[i].Clear();
            FillSolidLook(ghost.Blocks[i], materialScratch[i]);
            // The highlight tint of the own materials goes; the glass carries its own highlight.
            renderer.SetPropertyBlock(null, i);
        }
        // The fading material casts a shadow until half way; panels whose own materials cast none (the windows) keep
        // casting none.
        bool castsShadows = false;
        for (int i = 0; i < count; i++)
        {
            Material material = materialScratch[i];
            if (material != null && material.FindPass("ShadowCaster") >= 0 &&
                material.GetShaderPassEnabled("ShadowCaster"))
                castsShadows = true;
        }
        ghost.OriginalShadows = renderer.shadowCastingMode;
        if (!castsShadows)
            renderer.shadowCastingMode = ShadowCastingMode.Off;
        materialScratch.Clear();
        renderer.sharedMaterials = ghost.SolidPhase;
        ghost.GlassPhaseActive = false;
        ghost.Swapped = true;
        return true;
    }

    private void Unswap(GhostRenderer ghost)
    {
        Renderer renderer = ghost.Renderer;
        ghost.Swapped = false;
        ghost.GlassPhaseActive = false;
        if (renderer == null)
            return;
        for (int i = 0; i < ghost.Original.Length; i++)
            renderer.SetPropertyBlock(null, i);
        renderer.sharedMaterials = ghost.Original;
        renderer.shadowCastingMode = ghost.OriginalShadows;
        if (ghost.Part.Tint > 0)
            TintRenderer(renderer, ghost.Part.Tint);
    }

    private static readonly int GltfClearcoatId = Shader.PropertyToID("clearcoatFactor");
    private static readonly int GltfClearcoatRoughnessId = Shader.PropertyToID("clearcoatRoughnessFactor");
    private static readonly int GhostApproxClearCoatId = Shader.PropertyToID("_ApproxClearCoat");
    private static readonly int GhostApproxClearCoatSmoothnessId = Shader.PropertyToID("_ApproxClearCoatSmoothness");

    // The glass shader's solid look stands in for the own material at the start of the fade: its base colour,
    // texture, metallic, smoothness and clear coat, whichever of the glTF, URP or legacy names it uses.
    private static void FillSolidLook(MaterialPropertyBlock block, Material material)
    {
        if (material == null)
        {
            block.SetColor(GhostApproxColorId, new Color(0.5f, 0.5f, 0.5f, 1f));
            return;
        }
        int colorId = GetBaseColorProperty(material);
        Color color = colorId != -1 ? material.GetColor(colorId) : new Color(0.5f, 0.5f, 0.5f, 1f);
        if (material.renderQueue < (int)RenderQueue.GeometryLast + 1)
            color.a = 1f;
        block.SetColor(GhostApproxColorId, color);
        int textureId = material.HasProperty(GltfBaseMapId) ? GltfBaseMapId
            : material.HasProperty(BaseMapId) ? BaseMapId : material.HasProperty(MainTexId) ? MainTexId : -1;
        Texture texture = textureId != -1 ? material.GetTexture(textureId) : null;
        if (texture != null)
        {
            Vector2 scale = material.GetTextureScale(textureId);
            Vector2 offset = material.GetTextureOffset(textureId);
            block.SetTexture(GhostApproxMapId, texture);
            block.SetVector(GhostApproxMapStId, new Vector4(scale.x, scale.y, offset.x, offset.y));
        }
        float metallic = material.HasProperty(GltfMetallicId) ? material.GetFloat(GltfMetallicId)
            : material.HasProperty(MetallicId) ? material.GetFloat(MetallicId) : 0f;
        float smoothness = material.HasProperty(GltfRoughnessId) ? 1f - material.GetFloat(GltfRoughnessId)
            : material.HasProperty(SmoothnessId) ? material.GetFloat(SmoothnessId) : 0.5f;
        block.SetFloat(GhostApproxMetallicId, Mathf.Clamp01(metallic));
        block.SetFloat(GhostApproxSmoothnessId, Mathf.Clamp01(smoothness));
        // glTF KHR_materials_clearcoat (the car paint): without it the stand-in loses the paint's mirror finish.
        float clearCoat = material.HasProperty(GltfClearcoatId) ? material.GetFloat(GltfClearcoatId) : 0f;
        float coatSmoothness = material.HasProperty(GltfClearcoatRoughnessId)
            ? 1f - material.GetFloat(GltfClearcoatRoughnessId) : 1f;
        block.SetFloat(GhostApproxClearCoatId, Mathf.Clamp01(clearCoat));
        block.SetFloat(GhostApproxClearCoatSmoothnessId, Mathf.Clamp01(coatSmoothness));
    }

    private void WriteGhostBlocks(GhostRenderer ghost, float highlight)
    {
        Renderer renderer = ghost.Renderer;
        if (renderer == null || ghost.Blocks == null)
            return;
        for (int i = 0; i < ghost.Blocks.Length; i++)
        {
            MaterialPropertyBlock block = ghost.Blocks[i];
            block.SetFloat(GhostFadeId, ghost.Amount);
            block.SetFloat(GhostHighlightId, highlight);
            block.SetFloat(GhostGlassOpacityId, GetGhostOpacity(ghost, highlight));
            renderer.SetPropertyBlock(block, i);
        }
    }

    // Every shell renderer back in its own materials at once (disable / destroy / snap to rest).
    private void RestoreAllGhosts()
    {
        xrayLightLevel = 0f;
        if (xrayLight != null)
            xrayLight.enabled = false;
        foreach (GhostRenderer ghost in ghostRenderers)
        {
            ghost.Target = 0f;
            ghost.Amount = 0f;
            if (ghost.Swapped)
                Unswap(ghost);
            if (ghost.Renderer != null)
                ghost.Renderer.forceRenderingOff = false;
        }
        ghostAnimating = false;
    }

    // Glass now or heading for it: the X-ray shell, a part the section's plane runs through, a stage the assembly
    // sequence shows as glass.
    private bool IsGhosted(Part part)
    {
        if (part == null || (!part.IsShell && part.Section != SectionCut.Glass && !IsAssemblyGlass(part)))
            return false;
        foreach (Renderer renderer in part.Renderers)
            if (renderer != null && ghostByRenderer.TryGetValue(renderer, out GhostRenderer ghost) &&
                ghost.Target >= 0.5f)
                return true;
        return false;
    }

    // ---------------------------------------------------------------- exact picking

    private struct PickBakeJob : IJobParallelFor
    {
        [ReadOnly] public NativeArray<EntityId> MeshIds;

        public void Execute(int index)
        {
            Physics.BakeMesh(MeshIds[index], false);
        }
    }

    // Every part's readable mesh (the car's, the V6's and the generated internals') is cooked for exact picking on
    // worker threads; the colliders are created once that is done (CompletePickScene). A part without a readable mesh
    // keeps its box.
    private void SchedulePickScene()
    {
        List<EntityId> ids = new List<EntityId>();
        HashSet<Mesh> seen = new HashSet<Mesh>();
        foreach (Part part in parts)
        {
            Mesh mesh = GetPickMesh(part);
            if (mesh != null && seen.Add(mesh))
                ids.Add(mesh.GetEntityId());
        }
        if (ids.Count == 0)
            return;
        pickBakeMeshIds = new NativeArray<EntityId>(ids.ToArray(), Allocator.Persistent);
        pickBakeHandle = new PickBakeJob { MeshIds = pickBakeMeshIds }.Schedule(ids.Count, 1);
        JobHandle.ScheduleBatchedJobs();
        pickBakeScheduled = true;
    }

    private static Mesh GetPickMesh(Part part)
    {
        if (part.Renderers.Length == 0 || !(part.Renderers[0] is MeshRenderer))
            return null;
        MeshFilter filter = part.Target.GetComponent<MeshFilter>();
        Mesh mesh = filter != null ? filter.sharedMesh : null;
        return mesh != null && mesh.isReadable && mesh.vertexCount > 0 ? mesh : null;
    }

    private void CompletePickScene()
    {
        if (!pickBakeScheduled)
            return;
        // The cooking's temporary job memory may live four frames: it is waited for on the third at the latest.
        if (!pickBakeHandle.IsCompleted && ++pickBakeFrames < 3)
            return;
        pickBakeHandle.Complete();
        pickBakeScheduled = false;
        if (pickBakeMeshIds.IsCreated)
            pickBakeMeshIds.Dispose();

        pickScene = SceneManager.CreateScene("Car Explorer Picking " + (++pickSceneCount),
            new CreateSceneParameters(LocalPhysicsMode.Physics3D));
        pickPhysics = pickScene.GetPhysicsScene();
        foreach (Part part in parts)
        {
            Mesh mesh = GetPickMesh(part);
            if (mesh == null)
                continue;
            GameObject picker = new GameObject("Pick " + part.Target.name);
            SceneManager.MoveGameObjectToScene(picker, pickScene);
            MeshCollider collider = picker.AddComponent<MeshCollider>();
            collider.sharedMesh = mesh;
            part.PickCollider = collider;
            partByPickCollider[collider] = part;
            pickParts.Add(part);
        }
        pickReady = pickParts.Count > 0;
        // The car's top for the assemblies' paths, once, while everything is still at rest.
        EnsureBodyHeights();
    }

    private void SyncPickColliders()
    {
        foreach (Part part in pickParts)
        {
            Transform picker = part.PickCollider != null ? part.PickCollider.transform : null;
            if (picker == null)
                continue;
            Transform source = part.Target;
            picker.SetPositionAndRotation(source.position, source.rotation);
            picker.localScale = source.lossyScale;
        }
    }

    private void DestroyPickScene()
    {
        if (pickBakeScheduled)
        {
            pickBakeHandle.Complete();
            pickBakeScheduled = false;
        }
        if (pickBakeMeshIds.IsCreated)
            pickBakeMeshIds.Dispose();
        foreach (Part part in pickParts)
            part.PickCollider = null;
        pickParts.Clear();
        partByPickCollider.Clear();
        pickReady = false;
        // On quit (and leaving Play Mode) every scene goes anyway.
        if (!applicationQuitting && pickScene.IsValid() && pickScene.isLoaded)
            SceneManager.UnloadSceneAsync(pickScene);
    }

    private void OnApplicationQuit()
    {
        applicationQuitting = true;
    }

    // ---------------------------------------------------------------- selection rays

    // The nearest visible part wins. Parts with a readable mesh are hit exactly (their meshes in the picking scene),
    // the others by their boxes. In the X-ray view the glass shell lets the ray through to the solid parts behind it
    // and is chosen only when nothing solid is behind it. Any other geometry in front blocks
    // the selection; a world-space UI in front (UI layer) takes the click, and so does a UI that the caller saw
    // nearer along the ray (uiDistance).
    private void ProcessRay(Ray ray, float uiDistance = float.PositiveInfinity)
    {
        if (PickPart(ray, uiDistance, out Part part, out _))
            OnPartClicked(part);
    }

    // The part a ray picks by ProcessRay's rule and the point where it meets it (part null: empty space or other
    // geometry in front). False when a UI takes the ray (nothing is to happen) or the explorer is not ready.
    private bool PickPart(Ray ray, float uiDistance, out Part picked, out Vector3 point)
    {
        picked = null;
        point = default;
        if (!initialized || ray.direction.sqrMagnitude < 0.5f)
            return false;

        if (pickReady)
            SyncPickColliders();
        Physics.SyncTransforms();
        int count = CollectRayHits(ray);

        Part chosen = null;
        Part glass = null;
        Vector3 chosenPoint = default, glassPoint = default;
        for (int i = 0; i < count; i++)
        {
            if (rayEntries[i].Distance > uiDistance)
            {
                if (glass != null)
                    break;
                return false;
            }
            Collider hitCollider = rayEntries[i].Collider;
            if (hitCollider == null)
                continue;
            Part part;
            if (rayEntries[i].Precise)
                part = partByPickCollider.TryGetValue(hitCollider, out Part exact) ? exact : null;
            else
            {
                if (hitCollider.gameObject.layer == UiLayer)
                {
                    if (glass != null)
                        break;
                    return false;
                }
                if (hitCollider.isTrigger)
                    continue;
                if (!partByCollider.TryGetValue(hitCollider, out part))
                    part = null;
                // A part with an exact collider is picked by that one; its box only stands in until it exists.
                else if (part.PickCollider != null)
                    continue;
            }

            if (part != null)
            {
                if (!IsPartVisible(part))
                    continue;
                if (IsGhosted(part))
                {
                    if (glass == null)
                    {
                        glass = part;
                        glassPoint = rayEntries[i].Point;
                    }
                    continue;
                }
                chosen = part;
                chosenPoint = rayEntries[i].Point;
                break;
            }

            if (!IsIgnoredByRay(hitCollider))
                break;
        }

        picked = chosen ?? glass;
        point = chosen != null ? chosenPoint : glassPoint;
        return true;
    }

    private const int UiLayer = 5;

    // Main-scene hits (UI, part boxes, the room) and exact car hits, in one list nearest first.
    private int CollectRayHits(Ray ray)
    {
        int count = 0;
        int mainCount = Physics.RaycastNonAlloc(ray, mainHits, rayDistance, Physics.DefaultRaycastLayers,
            QueryTriggerInteraction.Collide);
        for (int i = 0; i < mainCount && count < rayEntries.Length; i++)
            rayEntries[count++] = new RayHitEntry
                { Distance = mainHits[i].distance, Collider = mainHits[i].collider, Point = mainHits[i].point };
        if (pickReady && pickPhysics.IsValid())
        {
            int pickCount = pickPhysics.Raycast(ray.origin, ray.direction, pickHits, rayDistance,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < pickCount && count < rayEntries.Length; i++)
                rayEntries[count++] = new RayHitEntry
                {
                    Distance = pickHits[i].distance, Collider = pickHits[i].collider, Point = pickHits[i].point,
                    Precise = true
                };
        }
        // Insertion sort: a few dozen entries, no allocation.
        for (int i = 1; i < count; i++)
        {
            RayHitEntry entry = rayEntries[i];
            int j = i - 1;
            while (j >= 0 && rayEntries[j].Distance > entry.Distance)
            {
                rayEntries[j + 1] = rayEntries[j];
                j--;
            }
            rayEntries[j + 1] = entry;
        }
        return count;
    }

    private static bool IsPartVisible(Part part)
    {
        foreach (Renderer renderer in part.Renderers)
            if (renderer != null && renderer.enabled && (!renderer.forceRenderingOff || IsHiddenByLowProxy(renderer)) &&
                renderer.gameObject.activeInHierarchy)
                return true;
        return false;
    }

    private bool IsIgnoredByRay(Collider hitCollider)
    {
        // Player and presenter capsules, the XR rig and the explorer's own objects never block a selection.
        // Everything else in front does: the podium's MeshColliders, the walls, and the boxes that
        // ShowroomCollisionSetup gives the other display cars and the furniture.
        if (hitCollider is CharacterController)
            return true;
        Transform node = hitCollider.transform;
        if (node.IsChildOf(carRoot))
            return true;
        Transform rig = GetXrOrigin(viewCamera);
        return rig != null && node.IsChildOf(rig);
    }

    // ---------------------------------------------------------------- selection and highlight

    private void SelectNode(Node node, Part clicked)
    {
        // Switched off (OnDisable): no Update fades the showcase's lights and focus out, so they go at once.
        if (node == null && !isActiveAndEnabled)
            ResetSelectionShowcase();
        selectedPart = node != null ? clicked : null;
        if (selected == node)
            return;
        Node previous = selected;
        selected = node;
        RefreshTints(previous);
        RefreshTints(selected);
        // The selection takes Remy's attention; a greeting seen only briefly returns once it clears.
        if (selected != null && greetingShown)
            HideGreeting(Time.unscaledTime - greetingShownTime >= 1.5f);
        UpdatePresenterTarget();
        StopVoice();
        if (selected != null)
            PlayVoiceCue(selected);
        NotifyChanged();
    }

    private void PlayVoiceCue(Node node)
    {
        if (partVoiceCues == null)
            return;
        foreach (PartVoiceCue cue in partVoiceCues)
        {
            // Cues may name the node as shown or by its object name.
            if (cue != null && cue.clip != null && (cue.componentName == node.Info.NameEnglish ||
                                                    (node.Source != null && cue.componentName == node.Source.name)))
            {
                PlayVoice(cue.clip);
                break;
            }
        }
    }

    // Each part of `node` gets the tint of the strongest of the selection, the hover and the dimming that hold it.
    private void RefreshTints(Node node)
    {
        if (node == null)
            return;
        foreach (Part part in node.AllParts)
            RefreshTint(part);
    }

    private void RefreshTint(Part part)
    {
        int tint = Contains(selected, part) ? 2 : Contains(hovered, part) ? 1
            : dimFocus != null && !Contains(dimFocus, part) ? 3 : 0;
        if (tint == part.Tint)
            return;
        ClearHighlight(part);
        part.Tint = tint;
        if (tint > 0)
            ApplyHighlight(part, tint);
    }

    // The dimming follows the deepest level that is apart (none while nothing is apart).
    private void UpdateDimming()
    {
        Node focus = openPath.Count > 0 ? openPath[openPath.Count - 1] : null;
        if (focus == dimFocus)
            return;
        dimFocus = focus;
        foreach (Part part in parts)
            RefreshTint(part);
    }

    private static bool Contains(Node node, Part part)
    {
        if (node == null)
            return false;
        for (Node at = part.Leaf; at != null; at = at.Parent)
            if (at == node)
                return true;
        return false;
    }

    // Remy looks and points at the selected node's geometry, not its pivot (often the car origin at floor level).
    // The point is kept in the node's own space, so he follows it while it moves.
    private void UpdatePresenterTarget()
    {
        if (presenterAgent == null)
            return;
        if (selected == null || selected.AllParts.Count == 0)
        {
            presenterAgent.SetExplanationTarget(null);
            return;
        }
        Transform anchor = selected.AllParts[0].Target;
        Bounds bounds = GetVisibleBounds(selected);
        presenterAgent.SetExplanationTarget(anchor, bounds.center);
    }

    // World bounds of the node's enabled renderers, or a point at its first part when none is enabled.
    private static Bounds GetVisibleBounds(Node node)
    {
        bool found = false;
        Bounds bounds = default;
        foreach (Part part in node.AllParts)
        foreach (Renderer renderer in part.Renderers)
        {
            if (renderer == null || !renderer.enabled) continue;
            if (!found) { bounds = renderer.bounds; found = true; }
            else bounds.Encapsulate(renderer.bounds);
        }
        if (found) return bounds;
        return new Bounds(node.AllParts.Count > 0 ? node.AllParts[0].Target.position : Vector3.zero, Vector3.zero);
    }

    // Glass keeps its own highlight (in the panel's blue); of the solid parts only the dimmed ones (3) get a block. The
    // selected (2) and hovered (1) parts keep their materials untouched, and so stay in the SRP Batcher.
    private void ApplyHighlight(Part part, int tint)
    {
        foreach (Renderer renderer in part.Renderers)
        {
            if (renderer == null)
                continue;
            if (ghostByRenderer.TryGetValue(renderer, out GhostRenderer ghost) && ghost.Swapped)
                WriteGhostBlocks(ghost, GetGhostHighlight(part));
            else if (tint == 3)
                TintRenderer(renderer, tint);
        }
    }

    // The dimming (3): the base colour each material actually has (glTFast, URP or legacy), slot by slot and starting
    // from that material's own colour, toward black, so textures and transparency are kept. The selection (2) and the
    // hover (1) get no block: their real materials show.
    private void TintRenderer(Renderer renderer, int tint)
    {
        if (tint != 3)
            return;
        if (highlightBlock == null)
            highlightBlock = new MaterialPropertyBlock();
        renderer.GetSharedMaterials(materialScratch);
        Material previous = null;
        bool tinted = false;
        for (int i = 0; i < materialScratch.Count; i++)
        {
            Material material = materialScratch[i];
            if (material == null)
                continue;
            if (material != previous)
            {
                previous = material;
                int colorId = GetBaseColorProperty(material);
                tinted = colorId != -1;
                if (!tinted)
                    continue;
                highlightBlock.Clear();
                Color original = material.GetColor(colorId);
                Color highlight = Color.Lerp(original, Color.black, DimAmount);
                highlight.a = original.a;
                highlightBlock.SetColor(colorId, highlight);
            }
            if (tinted)
                renderer.SetPropertyBlock(highlightBlock, i);
        }
        materialScratch.Clear();
    }

    private static int GetBaseColorProperty(Material material)
    {
        if (material.HasProperty(GltfBaseColorId)) return GltfBaseColorId;
        if (material.HasProperty(BaseColorId)) return BaseColorId;
        if (material.HasProperty(ColorId)) return ColorId;
        return -1;
    }

    private void ClearHighlight(Part part)
    {
        if (part == null || part.Tint == 0)
            return;
        // Only the dimming added per-slot blocks; dropping them restores the original renderer state and its
        // SRP Batcher compatibility. Glass keeps its blocks, with the highlight off.
        foreach (Renderer renderer in part.Renderers)
        {
            if (renderer == null)
                continue;
            if (ghostByRenderer.TryGetValue(renderer, out GhostRenderer ghost) && ghost.Swapped)
            {
                WriteGhostBlocks(ghost, 0f);
                continue;
            }
            if (part.Tint != 3)
                continue;
            renderer.GetSharedMaterials(materialScratch);
            for (int i = 0; i < materialScratch.Count; i++)
                renderer.SetPropertyBlock(null, i);
        }
        materialScratch.Clear();
        part.Tint = 0;
    }

    // ---------------------------------------------------------------- greeting and voice

    private void UpdatePresenterGreeting()
    {
        if (greetingShown && Time.unscaledTime >= greetingHideTime &&
            (presenterAudioSource == null || !presenterAudioSource.isPlaying))
            HideGreeting(true);

        // Remy greets once he has arrived (or the viewer walks up to him) and is in view. It waits while something
        // is selected instead of being cancelled by an early click.
        if (greetingCompleted || greetingShown || selected != null || presenterRoot == null ||
            !presenterRoot.gameObject.activeInHierarchy || viewCamera == null ||
            Time.unscaledTime < nextGreetingCheck)
            return;

        nextGreetingCheck = Time.unscaledTime + 0.25f;
        float distance = HorizontalDistance(presenterRoot.position, viewCamera.transform.position);
        // HasArrived also turns true when his approach times out far away; it counts only near the follow ring.
        bool arrived = presenterAgent != null && presenterAgent.HasArrived && distance <= greetingDistance + 1.7f;
        if ((!arrived && distance > greetingDistance) || !IsInHorizontalView(presenterRoot.position))
            return;

        greetingShown = true;
        greetingShownTime = Time.unscaledTime;
        greetingHideTime = Time.unscaledTime + Mathf.Max(greetingDisplayDuration,
            greetingClip != null ? greetingClip.length : 0f);
        if (greetingClip != null)
            PlayVoice(greetingClip);
        NotifyChanged();
    }

    // Inside the camera's horizontal field of view, a few degrees in from the edge.
    private bool IsInHorizontalView(Vector3 point)
    {
        Vector3 look = Vector3.ProjectOnPlane(viewCamera.transform.forward, Vector3.up);
        Vector3 toPoint = Vector3.ProjectOnPlane(point - viewCamera.transform.position, Vector3.up);
        if (look.sqrMagnitude < 0.0001f || toPoint.sqrMagnitude < 0.0001f)
            return true;
        float halfView = Mathf.Atan(Mathf.Tan(viewCamera.fieldOfView * 0.5f * Mathf.Deg2Rad) *
                                    Mathf.Max(0.1f, viewCamera.aspect)) * Mathf.Rad2Deg;
        return Mathf.Abs(Vector3.SignedAngle(look, toPoint, Vector3.up)) <= halfView - 3f;
    }

    private void HideGreeting(bool completeGreeting)
    {
        if (completeGreeting)
            greetingCompleted = true;
        if (!greetingShown)
            return;
        greetingShown = false;
        greetingHideTime = 0f;
        NotifyChanged();
    }

    private void PlayVoice(AudioClip clip)
    {
        if (clip == null || presenterRoot == null)
            return;
        if (presenterAudioSource == null)
            presenterAudioSource = presenterRoot.GetComponent<AudioSource>();
        if (presenterAudioSource == null)
        {
            presenterAudioSource = presenterRoot.gameObject.AddComponent<AudioSource>();
            presenterAudioSource.playOnAwake = false;
            presenterAudioSource.spatialBlend = 1f;
            presenterAudioSource.minDistance = 1f;
            presenterAudioSource.maxDistance = 8f;
            ownsAudioSource = true;
        }

        presenterAudioSource.Stop();
        presenterAudioSource.clip = clip;
        presenterAudioSource.Play();
    }

    private void StopVoice()
    {
        if (presenterAudioSource != null)
            presenterAudioSource.Stop();
    }

    // ---------------------------------------------------------------- XR grabs

    private void EnsureXRGrabbables()
    {
        // In XR the rig is already active here. XRI defers creating its own default manager until the
        // scene has loaded, so a manager created here is also the one the rig's interactors adopt.
        interactionManager = FindAnyObjectByType<XRInteractionManager>();
        if (interactionManager == null || !interactionManager.isActiveAndEnabled)
        {
            GameObject managerObject = new GameObject("Car Explorer XR Interaction Manager");
            ownedInteractionManager = managerObject.AddComponent<XRInteractionManager>();
            interactionManager = ownedInteractionManager;
        }
        // A held part stays held (XRI re-tests the filter every frame for held selections and would end the grab
        // without a cancel); new grabs wait for moves, scrubs and gestures to end, and never take hidden or glass parts
        // (the X-ray glass lets grabs through to the solid parts behind it, as it lets the selection ray through).
        partGrabFilter = new XRSelectFilterDelegate((interactor, interactable) =>
            (interactable.isSelected && interactable.interactorsSelecting.Contains(interactor)) ||
            (transitionT >= 1f && !scrubbing && !adjusting &&
             (!partByTransform.TryGetValue(interactable.transform, out Part part) ||
              (IsPartVisible(part) && !IsGhosted(part)))));

        foreach (Part part in parts)
        {
            Transform target = part.Target;
            // Prevent XRI's default descendant-collider scan from claiming the
            // colliders of child components. Detach children for the synchronous
            // AddComponent registration, then restore their exact local transforms.
            List<Transform> children = new List<Transform>();
            for (int i = 0; i < target.childCount; i++) children.Add(target.GetChild(i));
            foreach (Transform child in children) child.SetParent(null, false);

            XRGrabInteractable grab = target.GetComponent<XRGrabInteractable>();
            if (grab == null) grab = target.gameObject.AddComponent<XRGrabInteractable>();
            if (grab.enabled) grab.enabled = false;
            ConfigurePartGrab(grab, part);
            if (target == carRoot)
            {
                // The root carries the whole car: gripping it selects the body but never lifts the car.
                grab.trackPosition = false;
                grab.trackRotation = false;
                grab.trackScale = false;
            }

            foreach (Transform child in children) child.SetParent(target, false);

            Rigidbody body = target.GetComponent<Rigidbody>();
            if (body == null) body = target.gameObject.AddComponent<Rigidbody>();
            body.isKinematic = true;
            body.useGravity = false;
            grab.enabled = true;
            part.GrabInteractable = grab;
        }
    }

    private void ConfigurePartGrab(XRGrabInteractable grab, Part part)
    {
        grab.interactionManager = interactionManager;
        grab.colliders.Clear();
        if (part.SelectionCollider != null) grab.colliders.Add(part.SelectionCollider);
        // Kinematic bodies: hold where grabbed, never throw, and keep the car's hierarchy while held.
        grab.useDynamicAttach = true;
        // A far grab (the ray) holds the part where the ray met it and moves it with the hand, turning with it; it
        // never flies to the hand.
        grab.farAttachMode = InteractableFarAttachMode.Far;
        grab.throwOnDetach = false;
        grab.unparentTransformOnGrab = false;
        grab.retainTransformParent = false;
        grab.selectFilters.Add(partGrabFilter);
        grab.firstSelectEntered.AddListener(args => OnPartGrabbed(part, grab.transform, args));
        grab.lastSelectExited.AddListener(args => OnPartReleased(part, grab.transform, args));
    }

    private void OnPartGrabbed(Part part, Transform grabbed, SelectEnterEventArgs args)
    {
        if (this == null || grabbed == null || !isActiveAndEnabled) return;
        // In the hand the part is drawn as it is (the section classifies it again where it is let go of).
        OnSectionGrab(part, true);
        // Grabs only start between moves, so the current pose is the pose of the current state, unless the part is
        // still gliding back from an earlier release, or was left where it was released: its slot stays its home (and
        // keeps its ghost).
        bool wasReturning = returningParts.Remove(part);
        if (!wasReturning && !part.Dropped)
        {
            part.HomeLocalPosition = grabbed.localPosition;
            part.HomeLocalRotation = grabbed.localRotation;
            part.HomeLocalScale = grabbed.localScale;
        }
        // A hand's pinch is held still until it turns out to be a hold (CarExplorerXrInput); it is selected then.
        if (BeginHandGrab(part, args)) return;
        // A grab explains the part; nothing else moves.
        SelectNode(part.Leaf, part);
    }

    // Let go of far enough from its slot, the part stays where it is (dropped, CarExplorerManipulation); else, and
    // after any grab a command, tracking loss or the select filter cut, it goes home.
    private void OnPartReleased(Part part, Transform released, SelectExitEventArgs args)
    {
        // First, always: a hand's pinch held still is let go of (tracking back on) and classified.
        HandRelease kind = EndHandGrab(part, args);
        if (this == null || released == null) return;
        ResolveRelease(part, released, args, kind);
        OnSectionGrab(part, false);
    }

    private void UpdateGrabReturns()
    {
        for (int i = returningParts.Count - 1; i >= 0; i--)
        {
            Part part = returningParts[i];
            Transform target = part.GrabInteractable != null ? part.GrabInteractable.transform : null;
            if (target == null) { returningParts.RemoveAt(i); continue; }
            part.ReturnT = Mathf.Min(1f, part.ReturnT + Time.deltaTime / GrabReturnDuration);
            if (part.ReturnT >= 1f)
            {
                // The slot exactly (a lerp to 1 can end a hair off).
                target.localPosition = part.HomeLocalPosition;
                target.localRotation = part.HomeLocalRotation;
                target.localScale = part.HomeLocalScale;
                returningParts.RemoveAt(i);
                continue;
            }
            float eased = part.ReturnT * part.ReturnT * (3f - 2f * part.ReturnT);
            target.localPosition = Vector3.Lerp(part.ReturnFromPosition, part.HomeLocalPosition, eased);
            target.localRotation = Quaternion.Slerp(part.ReturnFromRotation, part.HomeLocalRotation, eased);
            target.localScale = Vector3.Lerp(part.ReturnFromScale, part.HomeLocalScale, eased);
        }
    }

    // Every held part is let go of. forMove: a move (or a scrub) follows that brings them home on their residuals, and
    // the parts gliding home finish on it too; else (the isolation) a cancelled part glides home.
    private void ReleaseGrabbedParts(bool forMove = true)
    {
        CancelDesktopDrag(forMove);
        CancelGrabs(forMove, false);
        if (!forMove)
            return;
        // The move animates every track on from wherever it is now; a part transform that is not a track (none
        // today) keeps gliding back to its place on its parent.
        for (int i = returningParts.Count - 1; i >= 0; i--)
        {
            Transform target = returningParts[i].Target;
            if (target == null || trackByTransform.ContainsKey(target))
                returningParts.RemoveAt(i);
        }
    }

    // XRI raises the exit synchronously from the cancel, with cancellingGrabs set, so a grab a command cut never
    // counts as the visitor letting go (OnPartReleased). droppedOnly: only parts left where they were released and held
    // again; hiddenOnly: only parts no longer drawn.
    private void CancelGrabs(bool forMove, bool droppedOnly, bool hiddenOnly = false)
    {
        bool wasCancelling = cancellingGrabs, wasForMove = cancellingForMove;
        cancellingGrabs = true;
        cancellingForMove = forMove;
        try
        {
            foreach (Part part in parts)
            {
                XRGrabInteractable grab = part.GrabInteractable;
                if (grab == null || !grab.isSelected || (droppedOnly && !part.Dropped) ||
                    (hiddenOnly && IsPartVisible(part)))
                    continue;
                XRInteractionManager manager = grab.interactionManager != null ? grab.interactionManager
                    : interactionManager;
                if (manager != null) manager.CancelInteractableSelection((IXRSelectInteractable)grab);
            }
        }
        finally
        {
            cancellingGrabs = wasCancelling;
            cancellingForMove = wasForMove;
        }
    }

    // ---------------------------------------------------------------- helpers

    private static Bounds GetWorldRendererBounds(Renderer[] renderers)
    {
        Bounds result = renderers[0].bounds;
        for (int i = 1; i < renderers.Length; i++) result.Encapsulate(renderers[i].bounds);
        return result;
    }

    private static int GetTransformDepth(Transform target)
    {
        int depth = 0;
        while (target != null) { depth++; target = target.parent; }
        return depth;
    }

    private static Collider CreateBoundsCollider(Transform target, Bounds localBounds)
    {
        BoxCollider collider = target.gameObject.AddComponent<BoxCollider>();
        collider.center = localBounds.center;
        collider.size = Vector3.Max(localBounds.size, Vector3.one * 0.025f);
        return collider;
    }

    // Mesh bounds of the renderers in the space of `space`: an oriented box that turns with it, not the
    // world AABB of a rotated mesh. Renderers without a MeshFilter fall back to their world bounds.
    private static bool TryGetLocalGeometryBounds(Transform space, Renderer[] renderers, out Bounds bounds)
    {
        bool found = false;
        bounds = new Bounds(Vector3.zero, Vector3.zero);
        foreach (Renderer renderer in renderers)
        {
            if (renderer == null) continue;
            MeshFilter filter = renderer is MeshRenderer ? renderer.GetComponent<MeshFilter>() : null;
            bool hasMesh = filter != null && filter.sharedMesh != null;
            Bounds source = hasMesh ? filter.sharedMesh.bounds : renderer.bounds;
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = GetBoxCorner(source, i);
                if (!hasMesh)
                    corner = space.InverseTransformPoint(corner);
                else if (renderer.transform != space)
                    corner = space.InverseTransformPoint(renderer.transform.TransformPoint(corner));
                if (!found) { bounds = new Bounds(corner, Vector3.zero); found = true; }
                else bounds.Encapsulate(corner);
            }
        }
        return found;
    }

    // The explorer's runtime scene objects (the X-ray light, slot ghosts, the isolation blocker, the section plane,
    // the exhibit look's volume and lights), found in one pass.
    private static readonly string[] StaleRuntimeObjectNames =
    {
        "Car Explorer X-Ray Light", SlotGhostName, IsolationBlockerName, SectionPlaneName, ExhibitVolumeName,
        ExhibitUplightName + "1", ExhibitUplightName + "2", ExhibitUplightName + "3", ExhibitUplightName + "4",
        ExhibitFrontName
    };

    private static void DestroyStaleRuntimeObjects()
    {
        // Runtime objects can survive Enter Play Mode without a scene reload; never touch assets.
        foreach (GameObject candidate in Resources.FindObjectsOfTypeAll<GameObject>())
        {
            if (candidate == null || !candidate.scene.IsValid() ||
                Array.IndexOf(StaleRuntimeObjectNames, candidate.name) < 0)
                continue;
            candidate.SetActive(false);
            Destroy(candidate);
        }
    }

    private void BuildInputActions()
    {
        selectAction = CreateAction("Car Explorer Select", InputActionType.Button,
            "<XRController>{RightHand}/trigger");
        leftSelectAction = CreateAction("Car Explorer Left Select", InputActionType.Button,
            "<XRController>{LeftHand}/trigger");
        explodeAction = CreateAction("Car Explorer Explode", InputActionType.Button,
            "<XRController>{RightHand}/primaryButton");
        restoreAction = CreateAction("Car Explorer Restore", InputActionType.Button,
            "<XRController>{RightHand}/secondaryButton");
        resetAction = CreateAction("Car Explorer Reset", InputActionType.Button,
            "<XRController>{LeftHand}/menuButton");
        rightControllerPose = CreateControllerPose("Right", "<XRController>{RightHand}/");
        leftControllerPose = CreateControllerPose("Left", "<XRController>{LeftHand}/");
        // OnEnable enables every action.
    }

    private ControllerPose CreateControllerPose(string label, string device)
    {
        string prefix = "Car Explorer " + label + " ";
        return new ControllerPose
        {
            AimPosition = CreateAction(prefix + "Aim Position", InputActionType.Value,
                device + "pointerPosition", "Vector3"),
            AimRotation = CreateAction(prefix + "Aim Rotation", InputActionType.Value,
                device + "pointerRotation", "Quaternion"),
            DevicePosition = CreateAction(prefix + "Device Position", InputActionType.Value,
                device + "devicePosition", "Vector3"),
            DeviceRotation = CreateAction(prefix + "Device Rotation", InputActionType.Value,
                device + "deviceRotation", "Quaternion")
        };
    }

    private InputAction CreateAction(string actionName, InputActionType type, string binding,
        string expectedControlType = null)
    {
        InputAction action = new InputAction(actionName, type, binding, expectedControlType: expectedControlType);
        actions.Add(action);
        return action;
    }

    // ---------------------------------------------------------------- camera navigation (no walkthrough)

    private void InitializeCameraNavigation()
    {
        cameraPivot = carRestCenter;
        cameraUp = carRoot.TransformDirection(Vector3.forward).normalized;
        if (cameraUp.sqrMagnitude < 0.5f) cameraUp = Vector3.up;
        if (viewCamera != null)
            cameraOrbitDistance = Mathf.Max(2f, Vector3.Distance(viewCamera.transform.position, cameraPivot));
    }

    private void UpdateCameraNavigation()
    {
        // Existing XR locomotion, snap turn, head tracking and controller
        // bindings remain in charge in headset mode; mouse navigation is desktop-only.
        if (viewCamera == null || DesktopWalkthroughController.IsDesktopActive || IsXrView()) return;
        Mouse mouse = Mouse.current;
        if (mouse == null) return;

        Vector2 delta = mouse.delta.ReadValue();
        if (mouse.rightButton.isPressed && delta.sqrMagnitude > 0.001f) OrbitCamera(delta);
        if (mouse.middleButton.isPressed && delta.sqrMagnitude > 0.001f) PanCamera(delta);
        float scroll = mouse.scroll.ReadValue().y;
        if (Mathf.Abs(scroll) > 0.01f) ZoomCamera(scroll);
    }

    private void OrbitCamera(Vector2 delta)
    {
        Transform cameraTransform = viewCamera.transform;
        Vector3 offset = cameraTransform.position - cameraPivot;
        float distance = Mathf.Clamp(offset.magnitude, 2f, 100f);
        offset = Quaternion.AngleAxis(delta.x * 0.24f, cameraUp) *
                 Quaternion.AngleAxis(-delta.y * 0.24f, cameraTransform.right) * offset;
        float elevation = Mathf.Asin(Mathf.Clamp(Vector3.Dot(offset.normalized, cameraUp), -1f, 1f))
                          * Mathf.Rad2Deg;
        elevation = Mathf.Clamp(elevation, -25f, 78f);
        Vector3 horizontal = Vector3.ProjectOnPlane(offset, cameraUp);
        if (horizontal.sqrMagnitude < 0.0001f)
            horizontal = Vector3.ProjectOnPlane(cameraTransform.forward, cameraUp);
        horizontal.Normalize();
        float radians = elevation * Mathf.Deg2Rad;
        offset = (horizontal * Mathf.Cos(radians) + cameraUp * Mathf.Sin(radians)) * distance;
        cameraTransform.position = cameraPivot + offset;
        cameraTransform.rotation = Quaternion.LookRotation(-offset.normalized, cameraUp);
        cameraOrbitDistance = distance;
    }

    private void PanCamera(Vector2 delta)
    {
        Transform cameraTransform = viewCamera.transform;
        float scale = Mathf.Clamp(cameraOrbitDistance, 2f, 100f) * 0.0016f;
        Vector3 movement = (-cameraTransform.right * delta.x + cameraTransform.up * delta.y) * scale;
        cameraTransform.position += movement;
        cameraPivot += movement;
    }

    private void ZoomCamera(float scroll)
    {
        Transform cameraTransform = viewCamera.transform;
        Vector3 offset = cameraTransform.position - cameraPivot;
        cameraOrbitDistance = Mathf.Clamp(offset.magnitude * Mathf.Exp(-scroll * 0.0012f), 2f, 100f);
        cameraTransform.position = cameraPivot + offset.normalized * cameraOrbitDistance;
        cameraTransform.rotation = Quaternion.LookRotation(-offset.normalized, cameraUp);
    }

    private void OnDestroy()
    {
        foreach (InputAction action in actions)
        {
            action.Disable();
            action.Dispose();
        }
        actions.Clear();
        UnregisterModel();

        StopVoice();
        DestroyLowProxy();
        if (initialized)
        {
            EndSection();
            ReleaseGrabbedParts();
            ResetXrInput();
            ResetManipulation();
            SnapToRest();
            RestoreInnerRendering();
            SetFineDetailHidden(false);
        }
        DestroyManipulationObjects();
        DestroySectionObjects();
        DestroyPickScene();
        DisposeMassJob();
        foreach (Part part in parts)
            if (part.OwnsCollider && part.SelectionCollider != null)
                Destroy(part.SelectionCollider);
        if (ownsAudioSource && presenterAudioSource != null)
            Destroy(presenterAudioSource);
        if (ownedInteractionManager != null)
        {
            // In XR the rig's interactors adopted this manager; it stays for them.
            List<IXRInteractor> interactors = new List<IXRInteractor>();
            ownedInteractionManager.GetRegisteredInteractors(interactors);
            if (interactors.Count == 0)
                Destroy(ownedInteractionManager.gameObject);
        }
        if (ghostSolidMaterial != null)
            Destroy(ghostSolidMaterial);
        if (ghostGlassMaterial != null)
            Destroy(ghostGlassMaterial);
        if (xrayLight != null)
            Destroy(xrayLight.gameObject);
        DestroyExhibitLighting();
        DestroySelectionShowcase();
    }
}
