using System.Collections.Generic;
using System.Text;
using UnityEngine;

// The assembly sequence of ICarExplorerModel: the car built from the exploded showcase stage by stage in engineering
// build order (CarExplorerAssemblyStage: frame, suspension, wheels, powertrain, interior, body, glass, trim), and taken
// apart in the reverse order.
//
// Stages. Every node of the tree belongs to one stage, set once after the tree is built (SetUpAssemblyStages). An
// assembly goes by its kind or its system: the underbody, the floor tub and the internals' structure (sills and rails,
// roll structure, cross-car beam, crash structure) are the frame; the corners, the subframes, the anti-roll bars and the
// steering the suspension; the wheels with their brakes and the brake hydraulics the wheels; the V6 and the internals'
// powertrain, driveline (the half shafts too: they join the hubs to the transaxle once both are in), exhaust, fuel,
// cooling and electrics the powertrain; the seats, the cockpit, the seat frames and the pedal box the interior; the body
// frame, the doors and the front and rear sections the body; the windscreen and a glazed roof the glass. A node of the
// car's own skin goes in later than its parent where its name or material says so: the glazing (the doors' side windows,
// the rear side windows, the tailgate's window) in the glass stage, the exterior trim (lights, mirrors, handles, plate,
// wipers, grille) in the trim stage, the floor mats and the console with the interior. A node never belongs to a stage
// before its parent's. A system the explorer does not know joins the powertrain inside the body and the body outside it.
// Development builds log the mapping once.
//
// Order inside a stage. A stage's movers (its assemblies, and its levels that go in later than their parent) go in by
// phases, each once every mover of the phases before it has landed: the supports (mounts, subframes, a seat's frames),
// the stage's backbone (the underbody and the floor tub, the V6, the body frame), what couples to the backbone (the
// clutch and flywheel), the transmission, everything else, and last the connections, which join what is in: the drive
// shafts and the powertrain's routed lines (fuel lines, the harness, the coolant and refrigerant circuits, the power
// distribution). Inside a phase they start from the floor up, AssemblyStaggerStep apart (a left and right pair together), and
// one that sits mostly inside a larger one's box above its bottom (mounted on it) waits until that one has landed.
//
// Layout. The sequence has none of its own. A node whose stage is built stands at rest; one that waits stands where the
// exploded showcase has it (its ExplodeOffset), but once its parent is home it waits beside its own slot instead, out
// along its own showcase way (GetApproach: a window over its frame, a light off its section), and the half shafts wait
// straight under their slots once the hubs are in (they would stand in the wheels' way). So the car between two
// stages is the showcase with the stages built so far at home, and ExplodeAmount reads the share of stages still apart.
// Stages AssemblyGlassAhead or more ahead of the one under way wait as the X-ray glass, so the stages being built read
// from a distance; they turn solid one stage before their turn.
//
// Motion. Each stage is one timed move of the explorer (BeginMotion, AnimateParts, FinishTransition) in the exploded
// view, so IsMoving, the inner content's drawing, the grabs' wait and the exact landing are those of every move. A
// mover glides for a time that grows with its way (GetGlideSpan): one of the car's own tiers in two overlapping eased
// legs (from above it is carried over its slot and lowered in; beside the car, a door, it comes down beside its
// opening and then goes straight in), the inner content's assemblies (the V6's systems, the internals) straight back
// in, as the explode spread them about the car's centre (two legs would sweep them sideways through their neighbours
// at nearly their own height), and a level that waits beside its slot straight in. Every level under a mover rides with
// it and closes on its first leg (one that waits for a later stage closes to its place beside its own slot). The stage
// then rests AssemblyPause and the next one starts in the same frame. Taking apart runs every stage's glides backwards
// in time.
//
// Commands. PlayAssembly starts from the car as it is: the whole car is taken apart, the full showcase is built, a
// sequence stopped part way goes on from its stages, and any other state (an assembly out, levels apart, part way
// through Expand) first moves (the prelude: the whole car and the full showcase by the timed explode, anything else
// quickly) to where the sequence starts, which then holds AssemblyPreludeHold. It ends a slider gesture, the isolation
// and the section first. StopAssembly, a new selection (Select at once, any other by PollAssembly), and every other
// command (each calls EndAdjust first) stop the sequence where it is: the stage under way finishes quickly
// (AssemblySettle) along its own glides and the stages built so far stay, solid. A command that moves the car
// (BeginMotion, the Expand scrub) then plans from its own state and takes over from where the parts are
// (ReleaseAssembly).
public sealed partial class CarExplorerController
{
    private static readonly CarExplorerAssemblyStage[] AssemblyStages =
    {
        CarExplorerAssemblyStage.Frame, CarExplorerAssemblyStage.Suspension, CarExplorerAssemblyStage.Wheels,
        CarExplorerAssemblyStage.Powertrain, CarExplorerAssemblyStage.Interior, CarExplorerAssemblyStage.Body,
        CarExplorerAssemblyStage.Glass, CarExplorerAssemblyStage.Trim
    };

    // The sequence's own timed moves (BeginMotion reads it): the move to where the sequence starts, and a stage.
    private enum AssemblyMove { None, Prelude, Stage }

    // A mover glides AssemblyGlideBase plus AssemblyGlidePerMetre for every metre of its way, within AssemblyGlideMin and
    // AssemblyGlideMax (seconds).
    private const float AssemblyGlideBase = 0.8f;
    private const float AssemblyGlidePerMetre = 0.45f;
    private const float AssemblyGlideMin = 1f;
    private const float AssemblyGlideMax = 1.6f;
    // Inside a phase the movers start this far apart by their places, all within AssemblyStaggerMax.
    private const float AssemblyStaggerStep = 0.15f;
    private const float AssemblyStaggerMax = 1.5f;
    // The rest after a stage, and after the prelude (the showcase stands before the first stage).
    private const float AssemblyPause = 0.6f;
    private const float AssemblyPreludeHold = 1f;
    // A prelude from any state but the whole car or the full showcase runs this share of explodeDuration; the longest a
    // stopped stage still takes to finish (seconds).
    private const float AssemblyQuickShare = 0.6f;
    private const float AssemblySettle = 0.35f;
    // Each of a glide's two legs takes this share of it (they overlap in the middle); a leg shorter than
    // AssemblyLegMin (metres) is none, and the glide is one eased leg.
    private const float AssemblyLegShare = 0.6f;
    private const float AssemblyLegMin = 0.05f;
    // A level whose parent is home waits out of its slot along its own showcase way: at least AssemblyApproach once its
    // parent stood apart in the showcase, at most AssemblyApproachMax (metres).
    private const float AssemblyApproach = 0.25f;
    private const float AssemblyApproachMax = 0.4f;
    // A slot further out than this share of the car's half width is on its side (a door comes in from beside it).
    private const float AssemblySideShare = 0.55f;
    // Movers of a phase whose rest centres lie within this height of each other start together (a left and right pair).
    private const float AssemblyRankTolerance = 0.02f;
    // A mover with more than AssemblySupportShare of its rest box inside a larger one's of its phase, and its bottom more
    // than AssemblySupportFloat over that one's, is mounted on it. A mover whose way is shorter than AssemblyTravelMin
    // holds nothing back.
    private const float AssemblySupportShare = 0.5f;
    private const float AssemblySupportFloat = 0.03f;
    private const float AssemblyTravelMin = 0.05f;
    // The half shafts wait this far under their slots (at most, FloorClearance over the floor) once the hubs are in.
    private const float AssemblyParkDrop = 0.18f;
    // Stages this many or more ahead of the one under way wait as glass of this opacity (the X-ray shader's scale).
    private const int AssemblyGlassAhead = 2;
    private const float AssemblyGlassOpacity = 0.5f;

    // A stage's phases, in the order they go in.
    private const int PhaseSupports = 0;
    private const int PhaseBackbone = 1;
    private const int PhaseCoupling = 2;
    private const int PhaseTransmission = 3;
    private const int PhaseGeneral = 4;
    private const int PhaseConnections = 5;
    private const int AssemblyPhaseCount = 6;

    // Names (English, any case) of the car's own glazing, exterior trim and cabin trim, and of a stage's supports, its
    // couplings, transmissions and routed lines.
    private static readonly string[] GlazingTerms = { "window", "windscreen", "windshield", "glass" };
    private static readonly string[] ExteriorTrimTerms =
    {
        "light", "lamp", "turn signal", "indicator", "mirror", "handle", "badge", "licence plate", "license plate",
        "wiper", "grille"
    };
    private static readonly string[] CabinTrimTerms = { "floor mat", "console" };
    private static readonly string[] SupportTerms = { "mount", "subframe" };
    private static readonly string[] CouplingTerms = { "clutch", "flywheel", "torque converter" };
    private static readonly string[] TransmissionTerms = { "transaxle", "gearbox", "transmission" };
    private static readonly string[] LineTerms = { "lines", "harness", "circuit", "distribution" };

    // Per node (by Index): its stage (-1 for the vehicle and the systems); a mover's phase, its place in its phase's
    // stagger and the movers of its phase it is mounted on; per half-shaft assembly the drop it waits under its slot.
    private int[] assemblyStageOf;
    private int[] assemblyPhase;
    private int[] assemblyRank;
    private Node[][] assemblySupports;
    private float[] assemblyParkDrop;
    // Per stage its movers in building order, and per stage and phase the number of places in the stagger.
    private Node[][] assemblyMovers;
    private int[] assemblyPhaseRanks;
    // The running stage's glides (by Index): the node whose start and time it takes (itself for a mover and a lone
    // move, the mover above it for a level that rides with it), its time, one eased leg or the first of two, and a
    // mover's way while the stage is planned.
    private Node[] assemblyLead;
    private float[] assemblySpan;
    private bool[] assemblyPlain;
    private Vector3[] assemblyLeg;
    private float[] assemblyTravel;
    // Glass records for every part's renderers, made on the first play (EnsureAssemblyGhosts).
    private bool assemblyGhostsReady;

    // The sequence's state: it holds the car (GetPlannedOffset follows it) and plays, its direction, the stages at home
    // in the state it heads for, the stage moving now (-1 in the prelude), the explode amount it set, and the progress
    // shown while it does not play.
    private bool assemblyHeld;
    private bool assemblyPlaying;
    private bool assemblyForward;
    private int assemblyHome;
    private int assemblyStage = -1;
    private float assemblyAmount;
    private float assemblyProgressKept;
    // The move BeginMotion starts for the sequence (None: a command's) and whether its prelude runs the timed explode,
    // whether the running move glides (AnimateParts), and the selection the sequence last saw (a new one stops it).
    private AssemblyMove assemblyMove;
    private bool assemblyPreludeFull;
    private bool assemblyMotion;
    private Node assemblySeenSelection;

    // ---------------------------------------------------------------- ICarExplorerModel: assembly sequence

    public int AssemblyStageCount => AssemblyStages.Length;

    public int AssemblyStage => assemblyPlaying ? assemblyStage : -1;

    public float AssemblyProgress
    {
        get
        {
            if (!assemblyPlaying)
                return assemblyProgressKept;
            if (assemblyStage < 0)
                return 0f;
            int stages = AssemblyStages.Length;
            int done = assemblyForward ? assemblyStage : stages - 1 - assemblyStage;
            float share = transitionT < 1f ? Mathf.Clamp01(transitionClock / Mathf.Max(1e-3f, transitionMoveEnd)) : 1f;
            return (done + share) / stages;
        }
    }

    // A part gliding home from a hand does not hold it back: the sequence's first move takes it on its residual
    // (BeginMotion, ReleaseGrabbedParts).
    public bool CanPlayAssembly =>
        initialized && root != null && assemblyStageOf != null && !assemblyPlaying && !IsMoving;

    public bool AssemblyPlaying => assemblyPlaying;

    public CarExplorerAssemblyStage GetAssemblyStage(int index)
    {
        return AssemblyStages[Mathf.Clamp(index, 0, AssemblyStages.Length - 1)];
    }

    public void PlayAssembly(bool assemble)
    {
        if (!CanPlayAssembly)
            return;
        // A slider gesture, the isolation and the cut end first: the sequence shows the whole car.
        EndAdjust();
        if (isolated != null)
            ApplyIsolation(null);
        if (SectionActive)
            SetSection(false);
        // Their glass now fades back (IsMoving with it), which the sequence's own glass targets take over, and a part
        // they let go of glides home until the first move takes it; only a move or a scrub keeps it from starting.
        if (transitionT < 1f || scrubbing)
            return;
        int stages = AssemblyStages.Length;
        int home = GetAssemblyHomeNow();
        bool partway = home > 0 && home < stages;
        int start = partway ? home : assemble ? 0 : stages;
        // From the whole car or the full showcase the prelude is the timed explode (or its collapse).
        assemblyPreludeFull = home == stages || home == 0;
        // Into the exploded view as the sequence shows it: the shell solid, the inner content drawn, every assembly in
        // the layout (one taken apart in place closes into it). The layout is fitted once per entry, for the visitor as
        // they stand now; an exploded view already shown keeps its own.
        if (view != CarExplorerView.Exploded)
        {
            view = CarExplorerView.Exploded;
            currentLevel = (int)view;
            FitExplodeLayout();
        }
        viewBeforeExplode = CarExplorerView.Normal;
        if (takenOut != null)
            takenOut.UserYaw = 0f;
        takenOut = null;
        turnRoomNode = null;
        turnRoomRefused = false;
        openPath.Clear();
        SyncOpenPathInfo();
        EnsureAssemblyGhosts();
        assemblyForward = assemble;
        assemblyPlaying = true;
        assemblyHeld = true;
        assemblyStage = -1;
        assemblySeenSelection = selected;
        assemblyHome = start;
        if (home != start)
            StartAssemblyMove(AssemblyMove.Prelude);
        else
            StartNextAssemblyStage();
        NotifyChanged();
    }

    public void StopAssembly()
    {
        if (!assemblyPlaying)
            return;
        HaltAssembly();
        NotifyChanged();
    }

    /// <summary>
    /// For tools: the assembly sequence's stage (index into its stages) of the part on this transform and the node of
    /// its assembly; false for a transform that is no part, a part outside every assembly, and before the tree is built.
    /// </summary>
    public bool TryGetAssemblyStageOfPart(Transform target, out int stage, out CarStructureNode assembly)
    {
        stage = -1;
        assembly = null;
        if (assemblyStageOf == null || target == null || !partByTransform.TryGetValue(target, out Part part) ||
            part.Leaf == null || part.Assembly == null)
            return false;
        stage = assemblyStageOf[part.Leaf.Index];
        assembly = part.Assembly.Info;
        return stage >= 0;
    }

    // ---------------------------------------------------------------- playing

    // The car as stages at home: a held sequence's, the whole car at rest outside the exploded view (every stage), the
    // full showcase (none), or -1 for any other state.
    private int GetAssemblyHomeNow()
    {
        if (assemblyHeld)
            return assemblyHome;
        if (takenOut != null || openPath.Count > 0)
            return -1;
        if (view != CarExplorerView.Exploded)
            return AssemblyStages.Length;
        return explodeTarget >= 1f ? 0 : -1;
    }

    // The next stage starts (true), or the sequence has come to its end (false).
    private bool StartNextAssemblyStage()
    {
        int next = assemblyForward ? assemblyHome : assemblyHome - 1;
        if (next < 0 || next >= AssemblyStages.Length)
            return false;
        assemblyStage = next;
        assemblyHome = assemblyForward ? next + 1 : next;
        StartAssemblyMove(AssemblyMove.Stage);
        return true;
    }

    // One of the sequence's moves toward assemblyHome, as every state move starts (StartStateMove), with the explode
    // amount of the state it heads for. The prelude is the timed explode's staggered move (from the whole car or the
    // full showcase) or a quick one, and holds AssemblyPreludeHold; a stage glides (PlanAssemblyGlides).
    private void StartAssemblyMove(AssemblyMove kind)
    {
        int stages = AssemblyStages.Length;
        assemblyAmount = (stages - assemblyHome) / (float)stages;
        explodeTarget = assemblyAmount;
        UpdateDimming();
        CaptureInnerNeeds();
        assemblyMove = kind;
        bool prelude = kind == AssemblyMove.Prelude;
        BeginMotion(prelude ? explodeDuration * (assemblyPreludeFull ? 1f : AssemblyQuickShare) : AssemblyGlideMin,
            true, prelude && assemblyHome >= stages);
        // A move with nothing to do ends at once and may have started a later stage: the glass follows the stage that
        // stands now (RetargetGhost: the stages AssemblyGlassAhead or more ahead are glass, IsAssemblyGlass).
        SetGhostTargets();
        FinishInnerNeeds();
        UpdateInnerRendering();
    }

    // When a move ends (FinishTransition): a playing sequence's next stage starts at once (true: the move goes on and
    // IsMoving stays true), or the sequence ends where its last move left the car.
    private bool ContinueAssembly()
    {
        if (!assemblyHeld)
            return false;
        if (assemblyPlaying)
        {
            if (StartNextAssemblyStage())
                return true;
            assemblyPlaying = false;
            assemblyStage = -1;
            assemblyProgressKept = 1f;
        }
        SettleAssemblyState();
        return false;
    }

    // A sequence that has ended or stopped and whose last move is over: the whole car is the normal view again (the
    // caller then puts every transform back exactly and hides the inner content), the full showcase is the exploded
    // view at its full amount, and anything between stays held with the share of stages still apart as its amount.
    // Every part turns solid again.
    private void SettleAssemblyState()
    {
        int stages = AssemblyStages.Length;
        if (assemblyHome >= stages)
        {
            assemblyHeld = false;
            view = CarExplorerView.Normal;
            currentLevel = (int)view;
            explodeTarget = 0f;
        }
        else if (assemblyHome <= 0)
        {
            assemblyHeld = false;
            explodeTarget = 1f;
        }
        else
        {
            assemblyAmount = (stages - assemblyHome) / (float)stages;
            explodeTarget = assemblyAmount;
        }
        SetGhostTargets();
    }

    // Stops a playing sequence where it is: the stage under way (or the prelude) finishes quickly along its own glides,
    // without its rest, and the stages built so far stay.
    private void HaltAssembly()
    {
        if (!assemblyPlaying)
            return;
        int stages = AssemblyStages.Length;
        assemblyPlaying = false;
        assemblyStage = -1;
        assemblyProgressKept = (assemblyForward ? assemblyHome : stages - assemblyHome) / (float)stages;
        if (transitionT < 1f)
        {
            transitionLength = Mathf.Max(1e-3f, Mathf.Min(transitionLength, transitionMoveEnd));
            float left = transitionLength - transitionClock;
            transitionRate = left > AssemblySettle ? left / AssemblySettle : 1f;
            return;
        }
        SettleAssemblyState();
        if (view != CarExplorerView.Exploded)
            RestoreExactTransforms();
        UpdateInnerRendering();
    }

    // A command (EndAdjust, BeginAdjust) stops a playing sequence first.
    private void StopAssemblyForCommand()
    {
        if (!assemblyPlaying)
            return;
        HaltAssembly();
        NotifyChanged();
    }

    // A command's move (BeginMotion) or the Expand scrub takes the car from the sequence: GetPlannedOffset follows the
    // command's own state from now on, and every part turns solid. A level opened in place in the exploded view (a click
    // on a part) gets the full showcase under it; the views and Expand set their own amount. The progress is no longer
    // the car's.
    private void ReleaseAssembly(bool forMove)
    {
        assemblyProgressKept = 0f;
        if (!assemblyHeld && !assemblyPlaying)
            return;
        assemblyPlaying = false;
        assemblyHeld = false;
        assemblyStage = -1;
        transitionRate = 1f;
        if (forMove && view == CarExplorerView.Exploded && explodeTarget == assemblyAmount)
            explodeTarget = 1f;
        SetGhostTargets();
    }

    // Every frame (AnimateParts): a new selection (the HUD's tree, a click on empty space) stops the sequence.
    private void PollAssembly()
    {
        if (assemblySeenSelection == selected)
            return;
        assemblySeenSelection = selected;
        StopAssemblyForCommand();
    }

    // Disable and destroy (ResetManipulation): no sequence survives; SnapToRest puts every transform and material back.
    private void ResetAssembly()
    {
        assemblyPlaying = false;
        assemblyHeld = false;
        assemblyStage = -1;
        assemblyProgressKept = 0f;
        assemblyMove = AssemblyMove.None;
        assemblyMotion = false;
        transitionRate = 1f;
    }

    // ---------------------------------------------------------------- glass

    // A part the playing sequence shows as glass: its stage AssemblyGlassAhead or more ahead of the one under way (the
    // next one to build in the prelude). RetargetGhost makes it glass for every caller, and picks, grabs and the
    // callouts see through it (IsGhosted).
    private bool IsAssemblyGlass(Part part)
    {
        if (!assemblyPlaying || !assemblyGhostsReady || part == null || part.Leaf == null || part.Assembly == null)
            return false;
        int current = assemblyStage >= 0 ? assemblyStage : assemblyForward ? assemblyHome : assemblyHome - 1;
        return current >= 0 && assemblyStageOf[part.Leaf.Index] - current >= AssemblyGlassAhead;
    }

    // Once: a glass record (with its slot arrays and property blocks, so the sequence never allocates for its glass)
    // for every renderer of every part that has none (the shell has its own), and the parts outside the shell glass of
    // AssemblyGlassOpacity whenever something other than the section's cut makes them glass. False without the glass
    // shader (the sequence then shows every stage solid).
    private bool EnsureAssemblyGhosts()
    {
        if (assemblyGhostsReady)
            return true;
        if (!EnsureGhostMaterials())
            return false;
        assemblyGhostsReady = true;
        foreach (Part part in parts)
        foreach (Renderer renderer in part.Renderers)
        {
            if (renderer == null)
                continue;
            if (ghostByRenderer.TryGetValue(renderer, out GhostRenderer ghost))
            {
                if (!part.IsShell)
                    ghost.GlassOpacity = AssemblyGlassOpacity;
                continue;
            }
            ghost = new GhostRenderer { Renderer = renderer, Part = part, GlassOpacity = AssemblyGlassOpacity };
            renderer.GetSharedMaterials(materialScratch);
            int slots = materialScratch.Count;
            materialScratch.Clear();
            ghost.Original = new Material[slots];
            ghost.SolidPhase = new Material[slots];
            ghost.GlassPhase = new Material[slots];
            ghost.Blocks = new MaterialPropertyBlock[slots];
            for (int s = 0; s < slots; s++)
                ghost.Blocks[s] = new MaterialPropertyBlock();
            ghostRenderers.Add(ghost);
            ghostByRenderer.Add(renderer, ghost);
        }
        return true;
    }

    // ---------------------------------------------------------------- planned offsets and glides

    // The offset a node heads for while the sequence holds the car (GetPlannedOffset): at rest once its stage is built;
    // waiting, where the exploded showcase has it, beside its own slot once its parent is home (GetApproach), and the
    // half shafts under their slots once the hubs are in.
    private Vector3 GetAssemblyOffset(Node node)
    {
        if (assemblyStageOf[node.Index] < assemblyHome)
            return Vector3.zero;
        Node assembly = node.Assembly;
        if (IsAssemblyParked(assembly))
            return node == assembly ? Vector3.down * assemblyParkDrop[assembly.Index] : Vector3.zero;
        if (node != assembly && assemblyStageOf[node.Parent.Index] < assemblyHome)
            return GetApproach(node);
        return node.ExplodeOffset;
    }

    // A pair of half shafts waits under its slot from the stage its hubs go in (the suspension) until its own.
    private bool IsAssemblyParked(Node assembly)
    {
        return assemblyParkDrop[assembly.Index] > 0f && assemblyHome > (int)CarExplorerAssemblyStage.Suspension &&
               assemblyStageOf[assembly.Index] >= assemblyHome;
    }

    // The node's showcase offset from its rest place: its own and every level's above it, up to its assembly.
    private static Vector3 GetShowcaseWorld(Node node)
    {
        Vector3 world = Vector3.zero;
        for (Node at = node; at != null && at.Assembly != null; at = at.Parent)
            world += at.ExplodeOffset;
        return world;
    }

    // Where a level that waits for a later stage than its parent's stands while its parent is home: out of its slot
    // along its own showcase way, at least AssemblyApproach once its parent stood apart (only its own way when the
    // parent's showcase leaves it in place), at most AssemblyApproachMax.
    private Vector3 GetApproach(Node node)
    {
        Vector3 way = node.ExplodeOffset;
        float distance = way.magnitude;
        if (distance < 0.01f)
            return Vector3.zero;
        if ((GetShowcaseWorld(node) - way).magnitude >= AssemblyLegMin)
            distance = Mathf.Max(distance, AssemblyApproach);
        distance = Mathf.Min(distance, AssemblyApproachMax);
        return way * (distance / way.magnitude);
    }

    // A stage's move (BeginMotion, once the nodes' targets are known). Planned as the building direction runs (toward
    // home): a mover of the stage glides on its own legs for its own time (an assembly beside the car comes down beside
    // its slot first, any other is carried over it first; a level goes straight in), every level under a moving node
    // rides with it and closes on its first leg, and any other move (the half shafts going to or from their wait under
    // their slots) is one eased leg from the stage's start. The movers start by phases and places (AssemblyMovers);
    // taking apart runs the stage backwards in time: each glide ends where its building one started, its second leg
    // first. Returns the end of the stage's moves. No allocation.
    private float PlanAssemblyGlides()
    {
        int stage = assemblyStage;
        bool forward = assemblyForward;
        foreach (Node node in allNodes)
        {
            int index = node.Index;
            assemblyLead[index] = null;
            if (node.Assembly == null || !node.Moving)
                continue;
            bool own = node == node.Assembly;
            Vector3 build = forward ? node.Target - node.From : node.From - node.Target;
            Vector3 leg = build;
            Node lead = null;
            if (assemblyStageOf[index] == stage && IsAssemblyMover(node))
            {
                lead = node;
                leg = own && node.Kind != AssemblyKind.Generic ? GetAssemblyFirstLeg(node, build) : Vector3.zero;
                bool plain = leg.magnitude < AssemblyLegMin || (build - leg).magnitude < AssemblyLegMin;
                assemblyPlain[index] = plain;
                assemblyTravel[index] = plain ? build.magnitude : leg.magnitude + (build - leg).magnitude;
            }
            else
            {
                // Rides with the nearest moving node above it in its assembly, else moves on its own.
                for (Node at = node.Parent; !own && at != null && at.Assembly != null && lead == null; at = at.Parent)
                    lead = assemblyLead[at.Index];
                if (lead == null)
                {
                    lead = node;
                    assemblyPlain[index] = true;
                    assemblyTravel[index] = build.magnitude;
                }
            }
            assemblyLead[index] = lead;
            if (lead == node)
            {
                assemblySpan[index] = GetGlideSpan(assemblyTravel[index]);
                node.Delay = 0f;
            }
            // Taking apart: the building glide backwards in time (its second leg first, reversed).
            assemblyLeg[index] = forward ? leg : leg - build;
        }

        // The movers' starts by phases: a phase once every real move of the phases before it has landed, its places
        // AssemblyStaggerStep apart, a mover mounted on another once that one has landed.
        float end = 0f;
        float ready = 0f;
        float phaseStart = 0f;
        float step = 0f;
        int phase = -1;
        foreach (Node mover in assemblyMovers[Mathf.Clamp(stage, 0, assemblyMovers.Length - 1)])
        {
            int index = mover.Index;
            if (assemblyPhase[index] != phase)
            {
                phase = assemblyPhase[index];
                phaseStart = ready;
                step = GetStaggerStep(assemblyPhaseRanks[stage * AssemblyPhaseCount + phase]);
            }
            if (assemblyLead[index] != mover)
                continue;
            float delay = phaseStart + step * assemblyRank[index];
            Node[] supports = assemblySupports[index];
            if (supports != null)
                foreach (Node support in supports)
                    if (assemblyLead[support.Index] == support && assemblyTravel[support.Index] >= AssemblyTravelMin)
                        delay = Mathf.Max(delay, support.Delay + assemblySpan[support.Index]);
            mover.Delay = delay;
            float landed = delay + assemblySpan[index];
            if (assemblyTravel[index] >= AssemblyTravelMin)
                ready = Mathf.Max(ready, landed);
            end = Mathf.Max(end, landed);
        }
        foreach (Node node in movingNodes)
            if (assemblyLead[node.Index] == node)
                end = Mathf.Max(end, node.Delay + assemblySpan[node.Index]);

        // Taking apart mirrors the stage in time; the levels riding with a node take its start and time.
        if (!forward)
            foreach (Node node in movingNodes)
                if (assemblyLead[node.Index] == node)
                    node.Delay = end - node.Delay - assemblySpan[node.Index];
        foreach (Node node in movingNodes)
        {
            int index = node.Index;
            Node lead = assemblyLead[index];
            if (lead == null || lead == node)
                continue;
            node.Delay = lead.Delay;
            assemblySpan[index] = assemblySpan[lead.Index];
            assemblyPlain[index] = assemblyPlain[lead.Index];
        }
        return end;
    }

    // A glide's time for a way of this length (metres).
    private static float GetGlideSpan(float travel)
    {
        return Mathf.Clamp(AssemblyGlideBase + AssemblyGlidePerMetre * travel, AssemblyGlideMin, AssemblyGlideMax);
    }

    private static float GetStaggerStep(int places)
    {
        return places > 1 ? Mathf.Min(AssemblyStaggerStep, AssemblyStaggerMax / (places - 1)) : 0f;
    }

    // An assembly's first leg on its way home from the showcase (`build`): one beside the car whose way out runs across
    // it (a door) first comes down (or up) beside its slot and along the car to face it, then goes straight in; any
    // other first crosses over its slot, then comes down (or up) into it.
    private Vector3 GetAssemblyFirstLeg(Node assembly, Vector3 build)
    {
        Vector3 horizontal = new Vector3(build.x, 0f, build.z);
        GetExtentAlong(carRestBounds, carRight, out float carCenter, out float carHalf);
        float side = Vector3.Dot(assembly.RestBounds.center, carRight) - carCenter;
        float across = Vector3.Dot(horizontal, carRight);
        bool beside = Mathf.Abs(side) > AssemblySideShare * carHalf &&
                      Mathf.Abs(across) >= Mathf.Abs(Vector3.Dot(horizontal, carForward));
        return beside ? build - carRight * across : horizontal;
    }

    // Where a node of the running stage stands `t` (0..1) into its glide: one eased leg, or two that overlap, the second
    // (the touchdown into its slot) on the smoother curve, so it sets down without a jolt.
    private Vector3 GetAssemblyGlide(Node node, float t)
    {
        int index = node.Index;
        if (assemblyPlain[index])
            return Vector3.LerpUnclamped(node.From, node.Target, Smooth(t));
        Vector3 leg = assemblyLeg[index];
        float first = Smooth(Mathf.Clamp01(t / AssemblyLegShare));
        float second = Smoother(Mathf.Clamp01((t - (1f - AssemblyLegShare)) / AssemblyLegShare));
        return node.From + leg * first + (node.Target - node.From - leg) * second;
    }

    // ---------------------------------------------------------------- stages

    // Once, after the tree and the showcase are built: every node's stage, each stage's movers in building order, and
    // the half shafts' wait under their slots.
    private void SetUpAssemblyStages()
    {
        int count = allNodes.Count;
        assemblyStageOf = new int[count];
        assemblyPhase = new int[count];
        assemblyRank = new int[count];
        assemblySupports = new Node[count][];
        assemblyParkDrop = new float[count];
        assemblyLead = new Node[count];
        assemblySpan = new float[count];
        assemblyPlain = new bool[count];
        assemblyLeg = new Vector3[count];
        assemblyTravel = new float[count];
        assemblyMovers = new Node[AssemblyStages.Length][];
        assemblyPhaseRanks = new int[AssemblyStages.Length * AssemblyPhaseCount];
        // Parents first: a node's stage is never before its parent's.
        float lowest = GetFloorTop() + FloorClearance;
        foreach (Node node in allNodes)
        {
            int stage = -1;
            if (node.Assembly != null)
                stage = node == node.Assembly ? (int)GetAssemblyStageOf(node)
                    : GetLaterStage(node, assemblyStageOf[node.Parent.Index]);
            assemblyStageOf[node.Index] = stage;
            if (node.Assembly == node && IsHalfShafts(node))
                assemblyParkDrop[node.Index] = Mathf.Clamp(node.RestBounds.min.y - lowest, 0f, AssemblyParkDrop);
        }
        OrderAssemblyMovers();
        if (Debug.isDebugBuild)
            Debug.Log(DescribeAssemblyStages());
    }

    // An assembly's stage, by its kind (CarConcept's own) or its system (tagged content), a few by name.
    private CarExplorerAssemblyStage GetAssemblyStageOf(Node assembly)
    {
        switch (assembly.Kind)
        {
            case AssemblyKind.Chassis:
            case AssemblyKind.Floor:
                return CarExplorerAssemblyStage.Frame;
            case AssemblyKind.BodyFrame:
            case AssemblyKind.Door:
            case AssemblyKind.Front:
            case AssemblyKind.Rear:
                return CarExplorerAssemblyStage.Body;
            case AssemblyKind.Windscreen:
                return CarExplorerAssemblyStage.Glass;
            case AssemblyKind.Roof:
                return IsGlazed(assembly) ? CarExplorerAssemblyStage.Glass : CarExplorerAssemblyStage.Body;
            case AssemblyKind.Seats:
            case AssemblyKind.Cockpit:
                return CarExplorerAssemblyStage.Interior;
            case AssemblyKind.Wheel:
                return CarExplorerAssemblyStage.Wheels;
            case AssemblyKind.Engine:
                return CarExplorerAssemblyStage.Powertrain;
        }
        string name = assembly.Info.NameEnglish;
        switch (assembly.Info.SystemName)
        {
            case "Structure":
                return Has(name, "seat") ? CarExplorerAssemblyStage.Interior : CarExplorerAssemblyStage.Frame;
            case "Suspension":
            case "Steering":
                return CarExplorerAssemblyStage.Suspension;
            case "Wheels":
                return CarExplorerAssemblyStage.Wheels;
            case "Brakes":
                return Has(name, "pedal") ? CarExplorerAssemblyStage.Interior : CarExplorerAssemblyStage.Wheels;
            case "Powertrain":
            case "Driveline":
            case "Exhaust":
            case "Fuel":
            case "Cooling":
            case "Electrical":
                return CarExplorerAssemblyStage.Powertrain;
            case "Interior":
                return CarExplorerAssemblyStage.Interior;
            case "Closures":
                return CarExplorerAssemblyStage.Body;
            case "Body":
                return ContainsAny(name, ExteriorTrimTerms) ? CarExplorerAssemblyStage.Trim
                    : ContainsAny(name, GlazingTerms) || IsGlazed(assembly) ? CarExplorerAssemblyStage.Glass
                    : CarExplorerAssemblyStage.Body;
        }
        return assembly.Inner ? CarExplorerAssemblyStage.Powertrain : CarExplorerAssemblyStage.Body;
    }

    // A level's stage: its parent's, or a later one for the car's own glazing, exterior trim and cabin trim.
    private int GetLaterStage(Node node, int parentStage)
    {
        if (node.Assembly.Inner)
            return parentStage;
        string name = node.Info.NameEnglish;
        int own = parentStage;
        if (ContainsAny(name, ExteriorTrimTerms))
            own = (int)CarExplorerAssemblyStage.Trim;
        else if (ContainsAny(name, GlazingTerms) || IsGlazed(node))
            own = (int)CarExplorerAssemblyStage.Glass;
        else if (parentStage == (int)CarExplorerAssemblyStage.Frame && ContainsAny(name, CabinTrimTerms))
            own = (int)CarExplorerAssemblyStage.Interior;
        return Mathf.Max(parentStage, own);
    }

    // Glass all through: every material of every part under the node is a glazing material (a mirror's is not).
    private static bool IsGlazed(Node node)
    {
        bool any = false;
        foreach (Part part in node.AllParts)
        foreach (Renderer renderer in part.Renderers)
        {
            if (renderer == null)
                continue;
            foreach (Material material in renderer.sharedMaterials)
            {
                if (material == null || !Has(material.name, "glass") || Has(material.name, "mirror"))
                    return false;
                any = true;
            }
        }
        return any;
    }

    // A stage's movers are its assemblies and its levels that go in later than their parent.
    private bool IsAssemblyMover(Node node)
    {
        return node.Assembly != null &&
               (node == node.Assembly || assemblyStageOf[node.Index] != assemblyStageOf[node.Parent.Index]);
    }

    // The stage's backbone: the underbody, the cabin floor, the body frame, the V6.
    private static bool IsStageBackbone(Node node)
    {
        return node == node.Assembly && (node.Kind == AssemblyKind.Chassis || node.Kind == AssemblyKind.Floor ||
                                         node.Kind == AssemblyKind.BodyFrame || node.Kind == AssemblyKind.Engine);
    }

    // A mover's phase in its stage: the half shafts and the powertrain's routed lines last (the brake lines, whose ends
    // the wheels slide over, go with the rest); an assembly by name or system (the structure's own outside the frame
    // stage is a support, as a mount or a subframe is), or as the backbone; a level with the rest.
    private int GetAssemblyPhase(Node mover, int stage)
    {
        if (mover != mover.Assembly)
            return PhaseGeneral;
        string name = mover.Info.NameEnglish;
        if (assemblyParkDrop[mover.Index] > 0f ||
            (stage == (int)CarExplorerAssemblyStage.Powertrain && ContainsAny(name, LineTerms)))
            return PhaseConnections;
        if (ContainsAny(name, SupportTerms) ||
            (mover.Info.SystemName == "Structure" && stage != (int)CarExplorerAssemblyStage.Frame &&
             mover.Kind == AssemblyKind.Generic))
            return PhaseSupports;
        if (IsStageBackbone(mover))
            return PhaseBackbone;
        if (ContainsAny(name, CouplingTerms))
            return PhaseCoupling;
        if (ContainsAny(name, TransmissionTerms))
            return PhaseTransmission;
        return PhaseGeneral;
    }

    // Mounted on the other mover: more than AssemblySupportShare of its rest box inside the other's, larger one, its
    // bottom more than AssemblySupportFloat over the other's (lying at the other's bottom, it goes in first).
    private static bool IsMountedOn(Node mover, Node other)
    {
        Bounds a = mover.RestBounds, b = other.RestBounds;
        Vector3 sa = a.size, sb = b.size;
        return sa.x * sa.y * sa.z < sb.x * sb.y * sb.z && GetOverlapShare(a, b) > AssemblySupportShare &&
               a.min.y > b.min.y + AssemblySupportFloat;
    }

    // Each stage's movers in building order: by phase, then from the floor up by their rest centre's height, a mover
    // after the ones it is mounted on; a mover within AssemblyRankTolerance of the first of a place, and mounted on none
    // of that place, shares it (a left and right pair start together).
    private void OrderAssemblyMovers()
    {
        var movers = new List<Node>();
        var pending = new List<Node>();
        var ordered = new List<Node>();
        var mounts = new List<Node>();
        for (int stage = 0; stage < AssemblyStages.Length; stage++)
        {
            movers.Clear();
            foreach (Node node in allNodes)
                if (IsAssemblyMover(node) && assemblyStageOf[node.Index] == stage)
                    movers.Add(node);
            foreach (Node mover in movers)
                assemblyPhase[mover.Index] = GetAssemblyPhase(mover, stage);
            foreach (Node mover in movers)
            {
                mounts.Clear();
                foreach (Node other in movers)
                    if (other != mover && assemblyPhase[other.Index] == assemblyPhase[mover.Index] &&
                        IsMountedOn(mover, other))
                        mounts.Add(other);
                assemblySupports[mover.Index] = mounts.Count > 0 ? mounts.ToArray() : null;
            }
            ordered.Clear();
            for (int phase = 0; phase < AssemblyPhaseCount; phase++)
            {
                pending.Clear();
                foreach (Node mover in movers)
                    if (assemblyPhase[mover.Index] == phase)
                        pending.Add(mover);
                pending.Sort((a, b) =>
                {
                    int order = a.RestBounds.center.y.CompareTo(b.RestBounds.center.y);
                    return order != 0 ? order : a.Index.CompareTo(b.Index);
                });
                int first = ordered.Count;
                while (pending.Count > 0)
                {
                    int pick = 0;
                    for (int i = 0; i < pending.Count; i++)
                        if (AreSupportsPlaced(pending[i], ordered, first))
                        {
                            pick = i;
                            break;
                        }
                    ordered.Add(pending[pick]);
                    pending.RemoveAt(pick);
                }
                int rank = -1;
                float rankKey = 0f;
                int rankStart = first;
                for (int i = first; i < ordered.Count; i++)
                {
                    Node mover = ordered[i];
                    float key = mover.RestBounds.center.y;
                    if (rank < 0 || Mathf.Abs(key - rankKey) > AssemblyRankTolerance ||
                        IsMountedOnAny(mover, ordered, rankStart, i))
                    {
                        rank++;
                        rankKey = key;
                        rankStart = i;
                    }
                    assemblyRank[mover.Index] = rank;
                }
                assemblyPhaseRanks[stage * AssemblyPhaseCount + phase] = rank + 1;
            }
            assemblyMovers[stage] = ordered.ToArray();
        }
    }

    // Every mover this one is mounted on stands in ordered[from..].
    private bool AreSupportsPlaced(Node mover, List<Node> ordered, int from)
    {
        Node[] supports = assemblySupports[mover.Index];
        if (supports == null)
            return true;
        foreach (Node support in supports)
            if (ordered.IndexOf(support, from) < 0)
                return false;
        return true;
    }

    private bool IsMountedOnAny(Node mover, List<Node> ordered, int from, int to)
    {
        Node[] supports = assemblySupports[mover.Index];
        if (supports == null)
            return false;
        for (int i = from; i < to; i++)
            if (System.Array.IndexOf(supports, ordered[i]) >= 0)
                return true;
        return false;
    }

    // "[Car Explorer] Assembly stages: 1 Frame (n movers): A, B | C; ...": the movers in building order, the phases
    // apart by "|", a level that goes in later than its assembly as "Assembly > level", one mounted on another with
    // "(on X)"; then the half shafts' wait.
    private string DescribeAssemblyStages()
    {
        var text = new StringBuilder("[Car Explorer] Assembly stages:");
        for (int stage = 0; stage < AssemblyStages.Length; stage++)
        {
            Node[] movers = assemblyMovers[stage];
            text.Append(stage == 0 ? " " : "; ").Append(stage + 1).Append(' ').Append(AssemblyStages[stage])
                .Append(" (").Append(movers.Length).Append("):");
            for (int i = 0; i < movers.Length; i++)
            {
                Node mover = movers[i];
                bool newPhase = i > 0 && assemblyPhase[mover.Index] != assemblyPhase[movers[i - 1].Index];
                text.Append(i == 0 ? " " : newPhase ? " | " : ", ");
                if (mover != mover.Assembly)
                    text.Append(mover.Assembly.Info.NameEnglish).Append(" > ");
                text.Append(mover.Info.NameEnglish);
                Node[] supports = assemblySupports[mover.Index];
                if (supports == null)
                    continue;
                text.Append(" (on ");
                for (int s = 0; s < supports.Length; s++)
                    text.Append(s > 0 ? ", " : "").Append(supports[s].Info.NameEnglish);
                text.Append(')');
            }
        }
        foreach (Node assembly in assemblies)
            if (assemblyParkDrop[assembly.Index] > 0f)
                text.Append("; ").Append(assembly.Info.NameEnglish).Append(" wait ")
                    .Append(assemblyParkDrop[assembly.Index].ToString("0.00", System.Globalization.CultureInfo.InvariantCulture))
                    .Append(" m under their slots from the suspension stage on");
        return text.ToString();
    }
}
