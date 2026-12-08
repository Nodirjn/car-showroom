using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.UI;

/// <summary>
/// Technical-illustration callouts in the room, owned by the HUD: a small glass label per part (its name, its material
/// and its estimated mass, "x4" for a group of twins) with a thin leader line to a point of the part that the eye sees,
/// laid out like an engineering poster around what the visitor is looking at.
/// <para>What is labelled (the focus): the selected node's children when it has any that are drawn, else the deepest
/// open level's, else the taken-out assembly's, else in the exploded view the car's assemblies; the heaviest first, at
/// most MaxCallouts (the Quest's budget; MaxCalloutsSmall in a desktop view under 1440 x 810). Twins share one label:
/// siblings whose names differ only by a number or by the words of their side and end (Front Left Wheel, Rear Right
/// Wheel: "Wheel x4", each mass shown once) and whose estimates agree within TwinTolerance; the widest grouping that
/// holds wins (all four corners, else the two of one end), so mirrored parts free their slots for others.</para>
/// <para>The layout's frame: on the desktop the view camera; in XR a comfort window round the line of sight (ComfortYaw
/// left and right, ComfortDown and ComfortUp; turned toward the focus when it lies further off), so no label stands
/// where the lenses blur. The labels stand on one plane facing the eye, in front of the focus's nearest point, at a
/// constant angular size (one canvas unit subtends what one unit of the panel does; on the desktop never smaller than
/// MinNamePixels and MinDetailPixels). Each leader ends on a point the model reports as seen
/// (ICarExplorerModel.TryGetVisibleAnchor: the line of sight to it meets that part first), never inside the panel's
/// cover and never within MinDotPixels of another leader's end; a part with no such point is not labelled. The labels
/// form two columns left and right of the focus's projected silhouette, right-aligned on the left and left-aligned on
/// the right, inside the frame, above the desktop's key row and never over the panel (CarExplorerModels.HudOccluder in
/// XR, the floating panel's cover on the desktop): a column the panel reaches is either moved beside it or cut into the
/// spans above and below it. Every split of the parts between the columns (each column by its anchors' order) and both
/// column placings are tried: each column is sorted by its anchors' height and relaxed so the labels keep their order
/// and spacing, neighbours whose leaders would cross trade places, and the try is scored by the leaders' length, three
/// times the labels' shift from their anchors' height, leaders steeper than SteepAngle or longer than LongLeader,
/// labels over the parts' boxes, leaders across the panel and labels left out; the best is kept (a few dozen tries of
/// twelve labels, nothing allocated). A leader steeper than SteepAngle costs more than two labels left out: while every
/// split of a placing has one, the lightest label is left out and the shorter columns are tried again (a split with
/// fewer labels counts only when it has no steep leader). A leader still longer than LongLeader then tries its part's
/// further seen points for one nearer its label, and the search runs once more if one moved.</para>
/// <para>Timing: laid out again only when the focus or what it holds changes, when the parts settle after a move, when
/// the language changes, when a part is left where it was released or sent home or the isolation changes (its leader's
/// end is looked for again), when the panel comes over a label, and on the desktop when the eye has moved RelayoutMove
/// or turned RelayoutTurn or the view's shape changed; in XR only when the eye has moved RelayoutMoveXr (turning the head to read a side label leaves
/// them where they are). A new layout of the same parts glides there, a new set fades in. The labels hide while the
/// parts move (IsMoving) and fade back when they settle. Nothing is rebuilt or allocated per frame at rest.</para>
/// <para>One world-space canvas holds every label and the leaders (CarExplorerCalloutLines), all on the HUD atlas and
/// its materials, so the plates and leaders draw in one batch and the texts in another. The canvas is depth-tested, so
/// the labels keep above the floor where it reaches in front of their plane, and a leader's end is drawn a little
/// toward the eye. A click, ray or poke on a label selects its part, and hovering one highlights the part as a
/// structure row does.</para>
/// </summary>
internal sealed class CarExplorerCallouts
{
    /// <summary>The most labels shown at once (the Quest's budget of draws and text).</summary>
    public const int MaxCallouts = 12;
    /// <summary>The most labels in a desktop view under SmallView.</summary>
    public const int MaxCalloutsSmall = 6;
    private static readonly Vector2Int SmallView = new Vector2Int(1440, 810);

    // One canvas unit subtends what one unit of the panel does: 0.5 mm seen from 0.47 m; on the desktop the name and
    // the detail never fall under these heights in pixels.
    private const float UnitAngle = 0.0005f / 0.47f;
    private const float MinNamePixels = 14f;
    private const float MinDetailPixels = 12f;
    // The label, in canvas units: padding, the name and the detail lines, the width's limits and the corner radius.
    private const float PadX = 12f;
    private const float PadY = 7f;
    private const float NameSize = 16f;
    private const float DetailSize = 13f;
    private const float NameLine = 20f;
    private const float DetailLine = 17f;
    private const float LabelHeight = PadY * 2f + NameLine + DetailLine;
    private const float MinWidth = 120f;
    private const float MaxWidth = 300f;
    private const int LabelRadius = 12;
    // Layout, in canvas units: a column's gap from the focus's silhouette, the gap between labels, the leader's
    // shoulder, and the margins kept from the view's edges and from the panel.
    private const float ColumnGap = 32f;
    private const float RowGap = 8f;
    private const float Shoulder = 14f;
    private const float EdgeMargin = 16f;
    private const float PanelMargin = 16f;
    // The leaders, in canvas units at the label plane (kept as angles): the line, its underlay and the dot.
    private const float LineWidth = 1.5f;
    private const float UnderlayWidth = 4f;
    private const float DotSize = 7f;
    // A leader's end is drawn this share of its distance toward the eye.
    private const float EndPull = 0.02f;
    // The label plane stands at this share of the focus's nearest depth, between the nearest distances (desktop, XR)
    // and the farthest.
    private const float PlaneShare = 0.85f;
    private const float PlaneNearestDesktop = 0.5f;
    private const float PlaneNearestXr = 0.6f;
    private const float PlaneFarthest = 8f;
    // Labels keep this far (m) above the floor at the plane.
    private const float FloorClearance = 0.05f;
    // XR: the comfort window round the line of sight when the layout is made, in degrees, turned toward the focus
    // until the focus's centre is at most ComfortFocus from its middle.
    private const float ComfortYaw = 28f;
    private const float ComfortDown = 25f;
    private const float ComfortUp = 18f;
    private const float ComfortFocus = 20f;
    // Laid out again once the eye has moved this far (m) or turned this much (degrees) since the last layout; in XR
    // only once it has moved RelayoutMoveXr.
    private const float RelayoutMove = 0.25f;
    private const float RelayoutTurn = 18f;
    private const float RelayoutMoveXr = 0.5f;
    private const float GlideSeconds = 0.35f;
    private const float FadeSeconds = 0.2f;
    // A part sent home from where it was released glides 0.35 s (the explorer's GrabReturnDuration): its leader's new
    // end is looked for after that.
    private const float GrabSettleSeconds = 0.4f;
    // How often (frames) the labels are checked against the panel's cover while nothing else asks for a layout.
    private const int CoverCheckFrames = 10;
    // A leader's end stays this far (viewport) inside the desktop view's edges, or its part is not labelled; two ends
    // stay this many pixels apart (a part's next seen point is tried, at most AnchorTries in all).
    private const float AnchorMargin = 0.02f;
    private const float MinDotPixels = 12f;
    private const int AnchorTries = 4;
    // Twins: their estimates agree within this share.
    private const float TwinTolerance = 0.05f;
    // The layout's score, in view heights: three times a label's shift from its anchor's height, a leader steeper than
    // SteepAngle (more than two labels left out cost, and a little more per degree), a label wholly over the parts'
    // boxes, a leader that turns back across its label, one across the panel, and a label left out.
    private const float ShiftWeight = 3f;
    private const float SteepAngle = 40f;
    private const float SteepPenalty = 3.5f;
    private const float SteepWeight = 0.02f;
    private const float CoverWeight = 2f;
    private const float BackWeight = 1f;
    private const float PanelCrossWeight = 2f;
    private const float DropWeight = 1.5f;
    // A leader longer than this share of the frame's width: each extra view height costs LongWeight, and its part's
    // further seen points (at most RefineTries) are tried for a nearer end.
    private const float LongLeader = 0.32f;
    private const float LongWeight = 4f;
    private const int RefineTries = 6;

    private struct Target
    {
        public CarStructureNode Node;
        // Twins counted together, the heaviest of them standing for the rest, and how widely they were grouped (0 by a
        // number, 1 by the side, 2 by the side and the end).
        public int Count;
        public int Level;
        // One piece's estimate (kg) and the group's together, the order's key.
        public float Mass;
        public float Total;
        public Bounds Bounds;
    }

    private sealed class Label
    {
        public RectTransform Rect;
        public CarExplorerHudGlass Glass;
        public CarExplorerHudGlass Rim;
        public CarExplorerHudButton Button;
        public TextMeshProUGUI Name;
        public TextMeshProUGUI Detail;
        public CarStructureNode Node;
        public float Width;
        public bool Left;
        public bool Selected;
        public Vector3 Anchor;
        // In the layout's frame (viewport units): the anchor, the part's projected box and the label's centre height.
        public Vector2 AnchorView;
        public Rect PartView;
        public float CentreY;
        // The pose it glides from and to (world position, rotation, metres per canvas unit).
        public Vector3 FromPosition, ToPosition;
        public Quaternion FromRotation, ToRotation;
        public float FromScale, ToScale;
        // What the texts were built for.
        public CarStructureNode TextNode;
        public int TextCount;
        public int TextLevel;
        public bool TextUzbek;
    }

    // The layout's frame: an eye, its axes and the tangents of its half extents (the view camera's, or XR's comfort
    // window); viewport coordinates as a camera's, origin bottom left.
    private struct Frame
    {
        public Vector3 Eye, Right, Up, Forward;
        public Quaternion Rotation;
        public float TanX, TanY;

        public static Frame Of(Vector3 eye, Quaternion rotation, float tanX, float tanY) => new Frame
        {
            Eye = eye, Rotation = rotation, Right = rotation * Vector3.right, Up = rotation * Vector3.up,
            Forward = rotation * Vector3.forward, TanX = tanX, TanY = tanY
        };

        // x, y in the frame's viewport, z the depth along its forward (at most 0 behind the eye).
        public Vector3 ToView(Vector3 world)
        {
            Vector3 d = world - Eye;
            float z = Vector3.Dot(d, Forward);
            if (z <= 1e-4f) return new Vector3(0.5f, 0.5f, z);
            return new Vector3(0.5f + 0.5f * Vector3.Dot(d, Right) / (z * TanX),
                0.5f + 0.5f * Vector3.Dot(d, Up) / (z * TanY), z);
        }

        public Vector3 ToWorld(float x, float y, float depth) => Eye + Forward * depth +
                                                                 Right * ((x - 0.5f) * 2f * TanX * depth) +
                                                                 Up * ((y - 0.5f) * 2f * TanY * depth);
    }

    // One placing of the two columns: the left one's right edge and the right one's left edge, and the spans the
    // panel's cover leaves each (cut: two spans, below `Low` and above `High`).
    private struct Columns
    {
        public float LeftEdge, RightEdge;
        public bool LeftCut, RightCut;
        public float LeftLow, LeftHigh, RightLow, RightHigh;
        public int LeftCapacity, RightCapacity;
    }

    private readonly ICarExplorerHudHost host;
    private readonly CarExplorerHud hud;
    private readonly RectTransform root;
    private readonly Canvas canvas;
    private readonly CanvasGroup group;
    private readonly CarExplorerCalloutLines lines;
    private readonly Label[] labels = new Label[MaxCallouts];
    private readonly List<Target> targets = new List<Target>(64);
    // Per node its grouping keys (0: by a number, 1: by the side too, 2: by the end too), made once.
    private readonly Dictionary<CarStructureNode, string[]> stems = new Dictionary<CarStructureNode, string[]>();
    private readonly List<int> members = new List<int>(16);
    private readonly Vector3[] corners = new Vector3[4];
    // Layout scratch (one per label): order by anchor x, a column by anchor y, the relaxation's pools, and the best
    // try's sides and heights.
    private readonly int[] order = new int[MaxCallouts];
    private readonly int[] column = new int[MaxCallouts];
    private readonly float[] desired = new float[MaxCallouts];
    private readonly float[] placed = new float[MaxCallouts];
    private readonly float[] blockValue = new float[MaxCallouts];
    private readonly int[] blockSize = new int[MaxCallouts];
    private readonly bool[] bestLeft = new bool[MaxCallouts];
    private readonly float[] bestCentre = new float[MaxCallouts];
    private readonly Columns[] placings = new Columns[4];

    private CarStructureNode focus;
    private bool targetsDirty = true;
    private bool massPending;
    private bool setChanged;
    // A layout of the same set is due at this time (unscaled; negative: none): the texts' language changed, or what
    // is seen of the parts (one left where it was released or sent home, the isolation).
    private float relayoutAt = -1f;
    private bool laidOut;
    private int count;
    private float alpha;
    private float glide = 1f;
    private Vector3 layoutEye;
    private Vector3 layoutForward;
    private float layoutAspect;
    private float layoutFov;
    private bool layoutXr;
    private CarStructureNode shownSelection;
    private Camera seenCamera;

    public CarExplorerCallouts(CarExplorerHud hud, Transform parent)
    {
        this.hud = hud;
        host = hud;
        var canvasObject = new GameObject(CarExplorerHud.CalloutsCanvasName, typeof(RectTransform))
        {
            layer = CarExplorerHudStyle.UiLayer
        };
        root = (RectTransform)canvasObject.transform;
        root.SetParent(parent, false);
        canvas = canvasObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        root.sizeDelta = new Vector2(100f, 100f);
        canvasObject.AddComponent<CanvasScaler>().dynamicPixelsPerUnit = 2f;
        // Both raycasters, as on the panel: rays and pokes, and the desktop's mouse.
        canvasObject.AddComponent<TrackedDeviceGraphicRaycaster>();
        canvasObject.AddComponent<GraphicRaycaster>();
        Hover = canvasObject.AddComponent<CarExplorerHudHover>();
        group = CarExplorerHudStyle.Group(root);
        group.alpha = 0f;
        group.blocksRaycasts = false;

        // The leaders under the labels, on the same atlas texture and material as the plates (one batch with them).
        RectTransform linesRect = CarExplorerHudStyle.Rect("Leaders", root);
        linesRect.anchorMin = linesRect.anchorMax = linesRect.pivot = new Vector2(0.5f, 0.5f);
        linesRect.sizeDelta = new Vector2(100f, 100f);
        lines = linesRect.gameObject.AddComponent<CarExplorerCalloutLines>();
        lines.raycastTarget = false;
        lines.color = new Color(1f, 1f, 1f, 0.92f);
        lines.SetSprite(CarExplorerHudStyle.Rounded(8));
        lines.SetLook(LineWidth * UnitAngle, UnderlayWidth * UnitAngle, DotSize * UnitAngle,
            CarExplorerHudStyle.BlueDot);

        for (int i = 0; i < MaxCallouts; i++) labels[i] = CreateLabel(i);
        canvasObject.SetActive(false);
    }

    /// <summary>The pointers over the labels (the HUD adds them to PointerOverHud).</summary>
    public CarExplorerHudHover Hover { get; }

    /// <summary>
    /// The node whose children (or, for the vehicle in the exploded view, assemblies) are labelled, or null.
    /// </summary>
    public CarStructureNode Focus => focus;

    /// <summary>Labels laid out now (shown or fading).</summary>
    public int Count => laidOut ? count : 0;

    /// <summary>True once the labels have faded in and stand still (no glide).</summary>
    public bool Settled => laidOut && alpha >= 1f && glide >= 1f;

    /// <summary>The callout at `index` (0..Count-1): its part, its label and where its leader ends (world).</summary>
    public bool TryGet(int index, out CarStructureNode node, out RectTransform label, out Vector3 anchor)
    {
        node = null;
        label = null;
        anchor = default;
        if (!laidOut || index < 0 || index >= count) return false;
        Label item = labels[index];
        node = item.Node;
        label = item.Rect;
        anchor = item.Anchor;
        return true;
    }

    /// <summary>
    /// What the HUD shows changed: the focus and its parts are collected again on the next Tick. A new language gets
    /// its texts at once; a part left where it was released or sent home, or the isolation, gets new leader ends
    /// once a glide home is over (GrabSettleSeconds).
    /// </summary>
    public void OnChanged(HudChange changes)
    {
        const HudChange relevant = HudChange.Root | HudChange.Language | HudChange.View | HudChange.Path |
                                   HudChange.Selection | HudChange.Isolate | HudChange.Dropped | HudChange.Engineer;
        if ((changes & relevant) != 0) targetsDirty = true;
        if ((changes & HudChange.Language) != 0) RequestRelayout(0f);
        if ((changes & (HudChange.Dropped | HudChange.Isolate)) != 0) RequestRelayout(GrabSettleSeconds);
    }

    private void RequestRelayout(float delay)
    {
        float at = Time.unscaledTime + delay;
        relayoutAt = relayoutAt < 0f ? at : Mathf.Max(relayoutAt, at);
    }

    /// <summary>Hides at once and forgets the layout (an unbind, a mode change).</summary>
    public void Reset()
    {
        targetsDirty = true;
        laidOut = false;
        setChanged = false;
        relayoutAt = -1f;
        focus = null;
        targets.Clear();
        alpha = 0f;
        group.alpha = 0f;
        group.blocksRaycasts = false;
        if (root.gameObject.activeSelf) root.gameObject.SetActive(false);
    }

    /// <summary>
    /// Once per frame after the panel's layout: collects the focus when the model changed, decides whether the
    /// callouts show (`allowed`: switched on and the panel's presence; never while parts move), lays them out when
    /// needed and steps the glide and the fade.
    /// </summary>
    public void Tick(ICarExplorerModel model, Camera view, bool allowed, float deltaTime)
    {
        if (model == null || view == null)
        {
            Reset();
            return;
        }
        if (view != seenCamera)
        {
            seenCamera = view;
            canvas.worldCamera = view;
        }
        // Switched off (or the panel away): nothing is collected or laid out until the callouts are wanted again.
        if (!allowed)
        {
            FadeTo(0f, deltaTime);
            if (alpha <= 0f) laidOut = false;
            return;
        }
        if (targetsDirty || (massPending && Time.frameCount % 4 == 0))
        {
            targetsDirty = false;
            Collect(model);
        }
        bool want = targets.Count > 0 && !massPending && !model.IsMoving;
        if (!want)
        {
            FadeTo(0f, deltaTime);
            if (alpha <= 0f) laidOut = false;
            return;
        }
        if (!root.gameObject.activeSelf) root.gameObject.SetActive(true);
        if (!laidOut || setChanged)
        {
            // A new set fades the old one out first, then appears where it belongs.
            if (laidOut && alpha > 0f)
            {
                FadeTo(0f, deltaTime);
                return;
            }
            setChanged = false;
            Layout(model, view, true);
        }
        else if ((relayoutAt >= 0f && Time.unscaledTime >= relayoutAt) || Moved(view) ||
                 (Time.frameCount % CoverCheckFrames == 0 && UnderPanel(view)))
        {
            Layout(model, view, false);
        }
        UpdateSelection(model);
        StepGlide(view, deltaTime);
        FadeTo(1f, deltaTime);
    }

    // ------------------------------------------------------------------ focus and targets

    // The first focus in order that has drawn parts to label; twins grouped; the set counts as changed when its nodes
    // differ.
    private void Collect(ICarExplorerModel model)
    {
        CarStructureNode previousFocus = focus;
        int previousCount = targets.Count;
        CarStructureNode firstBefore = previousCount > 0 ? targets[0].Node : null;
        CarStructureNode lastBefore = previousCount > 0 ? targets[previousCount - 1].Node : null;
        targets.Clear();
        massPending = false;
        focus = null;

        CarStructureNode selected = model.Selected;
        if (selected != null && selected.Children.Count > 0 && CollectChildren(model, selected)) focus = selected;
        IReadOnlyList<CarStructureNode> path = model.OpenPath;
        if (focus == null && path != null && path.Count > 0 && CollectChildren(model, path[path.Count - 1]))
            focus = path[path.Count - 1];
        if (focus == null && model.TakenOut != null && CollectChildren(model, model.TakenOut)) focus = model.TakenOut;
        if (focus == null && model.View == CarExplorerView.Exploded && model.Root != null &&
            CollectAssemblies(model, model.Root))
            focus = model.Root;
        if (!massPending)
            for (int level = 2; level >= 0; level--)
                GroupTwins(level);

        // The heaviest first (a group by its whole).
        targets.Sort((a, b) => b.Total.CompareTo(a.Total));
        int now = targets.Count;
        if (focus != previousFocus || now != previousCount ||
            (now > 0 && (targets[0].Node != firstBefore || targets[now - 1].Node != lastBefore)))
            setChanged = true;
    }

    private bool CollectChildren(ICarExplorerModel model, CarStructureNode parent)
    {
        targets.Clear();
        List<CarStructureNode> children = parent.Children;
        for (int i = 0; i < children.Count; i++) AddTarget(model, children[i]);
        return targets.Count > 0;
    }

    private bool CollectAssemblies(ICarExplorerModel model, CarStructureNode vehicle)
    {
        targets.Clear();
        List<CarStructureNode> systems = vehicle.Children;
        for (int s = 0; s < systems.Count; s++)
        {
            List<CarStructureNode> assemblies = systems[s].Children;
            for (int i = 0; i < assemblies.Count; i++)
                if (assemblies[i].Kind == CarNodeKind.Assembly) AddTarget(model, assemblies[i]);
        }
        return targets.Count > 0;
    }

    // A drawn node joins the targets with its mass when known.
    private void AddTarget(ICarExplorerModel model, CarStructureNode node)
    {
        if (node == null || !model.TryGetNodeBounds(node, out Bounds bounds)) return;
        if (!model.TryGetEstimatedMass(node, out float mass))
        {
            massPending = true;
            mass = 0f;
        }
        targets.Add(new Target { Node = node, Count = 1, Level = -1, Mass = mass, Total = mass, Bounds = bounds });
    }

    // Groups the ungrouped siblings that share their key at `level` when all of them agree within TwinTolerance: the
    // heaviest stands for the group, the others leave the list.
    private void GroupTwins(int level)
    {
        for (int i = 0; i < targets.Count; i++)
        {
            Target first = targets[i];
            if (first.Count > 1) continue;
            string key = Stems(first.Node)[level];
            members.Clear();
            members.Add(i);
            float least = first.Mass, most = first.Mass;
            for (int j = i + 1; j < targets.Count; j++)
            {
                Target other = targets[j];
                if (other.Count > 1 || other.Node.Parent != first.Node.Parent ||
                    !string.Equals(Stems(other.Node)[level], key)) continue;
                members.Add(j);
                least = Mathf.Min(least, other.Mass);
                most = Mathf.Max(most, other.Mass);
            }
            if (members.Count < 2 || least <= 0f || most > least * (1f + TwinTolerance)) continue;
            Target merged = first;
            merged.Count = members.Count;
            merged.Level = level;
            merged.Total = 0f;
            for (int k = 0; k < members.Count; k++)
            {
                Target member = targets[members[k]];
                merged.Total += member.Mass;
                if (member.Mass <= merged.Mass && k > 0) continue;
                merged.Node = member.Node;
                merged.Mass = member.Mass;
                merged.Bounds = member.Bounds;
            }
            targets[i] = merged;
            for (int k = members.Count - 1; k > 0; k--) targets.RemoveAt(members[k]);
        }
    }

    // A node's grouping keys, made once: its English name without a trailing number, then without the side words,
    // then without the end words too ("Front Left Wheel 2": "Front Left Wheel", "Front Wheel", "Wheel").
    private string[] Stems(CarStructureNode node)
    {
        if (stems.TryGetValue(node, out string[] keys)) return keys;
        string name = node.NameEnglish ?? string.Empty;
        keys = new[]
        {
            TrimNumber(name), Shorten(name, 1, CarExplorerHudText.SideWordsEnglish),
            Shorten(name, 2, CarExplorerHudText.SideWordsEnglish)
        };
        stems.Add(node, keys);
        return keys;
    }

    // The name without its trailing number and, from `level` 1, without its side words (left, right), from 2 its end
    // words too (front, rear); its first letter capitalised. Allocates (only when a label's text is built).
    private static string Shorten(string name, int level, string[] sideWords)
    {
        if (level <= 0) return TrimNumber(name);
        var kept = new System.Text.StringBuilder(name.Length);
        string[] words = name.Split(' ');
        for (int w = 0; w < words.Length; w++)
        {
            string word = words[w];
            if (word.Length == 0) continue;
            bool drop = false;
            for (int s = level >= 2 ? 0 : 2; s < sideWords.Length && !drop; s++)
                drop = string.Equals(word, sideWords[s], System.StringComparison.OrdinalIgnoreCase);
            if (drop) continue;
            if (kept.Length > 0) kept.Append(' ');
            kept.Append(word);
        }
        string shortened = TrimNumber(kept.ToString());
        if (shortened.Length == 0) return TrimNumber(name);
        return char.ToUpperInvariant(shortened[0]) + shortened.Substring(1);
    }

    private static string TrimNumber(string name)
    {
        int end = name.Length;
        while (end > 0 && (char.IsDigit(name[end - 1]) || name[end - 1] == ' ' || name[end - 1] == '#')) end--;
        return end > 0 && end < name.Length ? name.Substring(0, end) : name;
    }

    // ------------------------------------------------------------------ layout

    // Lays the labels out for the view as it is now; `snap` puts them there at once, else they glide from where they
    // are. Allocates only for label texts that changed.
    private void Layout(ICarExplorerModel model, Camera view, bool snap)
    {
        relayoutAt = -1f;
        bool xr = hud.IsXr;
        bool small = !xr && (view.pixelWidth < SmallView.x || view.pixelHeight < SmallView.y);
        int limit = small ? MaxCalloutsSmall : MaxCallouts;
        count = Mathf.Min(targets.Count, limit);
        bool uzbek = model.Uzbek;
        Transform eyeTransform = view.transform;
        Frame frame = MakeFrame(view, xr);
        layoutEye = frame.Eye;
        layoutForward = eyeTransform.forward;
        layoutAspect = view.aspect;
        layoutFov = view.fieldOfView;
        layoutXr = xr;

        // The plane: in front of the nearest point of what is labelled.
        float nearest = float.MaxValue;
        for (int i = 0; i < count; i++)
        {
            Vector3 min = targets[i].Bounds.min, max = targets[i].Bounds.max;
            for (int c = 0; c < 8; c++)
            {
                var corner = new Vector3((c & 1) == 0 ? min.x : max.x, (c & 2) == 0 ? min.y : max.y,
                    (c & 4) == 0 ? min.z : max.z);
                nearest = Mathf.Min(nearest, Vector3.Dot(corner - frame.Eye, frame.Forward));
            }
        }
        float closest = Mathf.Max(xr ? PlaneNearestXr : PlaneNearestDesktop, view.nearClipPlane + 0.05f);
        float plane = Mathf.Clamp(nearest * PlaneShare, closest, PlaneFarthest);
        // A canvas unit's angle: the panel's, and on the desktop at least what keeps the texts readable in pixels.
        float cameraTanY = Mathf.Tan(view.fieldOfView * 0.5f * Mathf.Deg2Rad);
        float unitAngle = UnitAngle;
        if (!xr)
            unitAngle = Mathf.Max(UnitAngle, Mathf.Max(MinNamePixels / NameSize, MinDetailPixels / DetailSize) *
                                             2f * cameraTanY / Mathf.Max(1, view.pixelHeight));
        float metres = unitAngle * plane;
        float ux = unitAngle / (2f * frame.TanX), uy = unitAngle / (2f * frame.TanY);
        float aspect = frame.TanX / frame.TanY;
        // Pixels per frame unit, for the leaders' ends' spacing.
        float pixelsX = view.pixelWidth * frame.TanX / (cameraTanY * view.aspect);
        float pixelsY = view.pixelHeight * frame.TanY / cameraTanY;

        // The panel's cover in the frame.
        bool covered = TryGetCover(view, frame, out Rect cover);
        if (covered)
            cover = Rect.MinMaxRect(cover.xMin - PanelMargin * ux, cover.yMin - PanelMargin * uy,
                cover.xMax + PanelMargin * ux, cover.yMax + PanelMargin * uy);

        // Texts, the parts' boxes and the leaders' ends; a part without a seen point is left out.
        int kept = 0;
        for (int i = 0; i < count; i++)
        {
            Target target = targets[i];
            if (!Project(frame, target.Bounds, out Rect box)) continue;
            if (!FindAnchor(model, target.Node, frame, xr, covered, cover, kept, pixelsX, pixelsY,
                    out Vector3 anchor, out Vector2 anchorView)) continue;
            if (kept != i) Swap(i, kept);
            Label label = labels[kept];
            SetTexts(label, targets[kept], uzbek);
            label.Anchor = anchor;
            label.AnchorView = anchorView;
            label.PartView = box;
            kept++;
        }
        count = kept;
        if (count == 0)
        {
            // Nothing is seen from here: nothing to show until the view changes.
            for (int i = 0; i < MaxCallouts; i++) CarExplorerPageKit.SetActive(labels[i].Rect, false);
            laidOut = true;
            glide = 1f;
            BuildLines(view);
            return;
        }

        // The silhouette, the free frame and the label's size in it.
        float fxMin = 1f, fxMax = 0f;
        for (int i = 0; i < count; i++)
        {
            fxMin = Mathf.Min(fxMin, labels[i].PartView.xMin);
            fxMax = Mathf.Max(fxMax, labels[i].PartView.xMax);
        }
        fxMin = Mathf.Clamp01(fxMin);
        fxMax = Mathf.Clamp01(Mathf.Max(fxMax, fxMin));
        float left = xr ? 0f : EdgeMargin * ux, right = xr ? 1f : 1f - EdgeMargin * ux;
        float bottom = xr ? 0f : Mathf.Max(EdgeMargin * uy, hud.CalloutBottomReserve);
        float top = xr ? 1f : 1f - EdgeMargin * uy;
        float height = LabelHeight * uy, gap = RowGap * uy;
        bottom = Mathf.Max(bottom, Mathf.Min(AboveFloor(frame, plane), top - height));
        float widest = 0f;
        for (int i = 0; i < count; i++) widest = Mathf.Max(widest, labels[i].Width);
        float span = (widest + Shoulder) * ux;

        // The columns' placings: outside the silhouette (cut by the panel where it reaches them), and for a column
        // the panel reaches, moved beside it instead.
        float leftEdge = Mathf.Clamp(fxMin - ColumnGap * ux, left + span, right);
        float rightEdge = Mathf.Clamp(fxMax + ColumnGap * ux, left, right - span);
        float leftMoved = leftEdge, rightMoved = rightEdge;
        // A column the cover reaches ends at the cover's near edge, or starts at its far one, whichever keeps it on
        // its side of the cover's middle.
        if (covered && leftEdge > cover.xMin && leftEdge - span < cover.xMax)
            leftMoved = cover.center.x > leftEdge - span * 0.5f ? cover.xMin : cover.xMax + span;
        if (covered && rightEdge < cover.xMax && rightEdge + span > cover.xMin)
            rightMoved = cover.center.x > rightEdge + span * 0.5f ? cover.xMin - span : cover.xMax;
        int placingCount = 0;
        for (int l = 0; l < 2; l++)
        for (int r = 0; r < 2; r++)
        {
            float le = l == 0 ? leftEdge : leftMoved, re = r == 0 ? rightEdge : rightMoved;
            if ((l == 1 && Mathf.Approximately(le, leftEdge)) || (r == 1 && Mathf.Approximately(re, rightEdge)))
                continue;
            if (le - span < left - 1e-4f || le > right + 1e-4f || re < left - 1e-4f || re + span > right + 1e-4f ||
                le > re + 1e-4f)
                continue;
            placings[placingCount++] = MakeColumns(le, re, span, covered, cover, bottom, top, height, gap);
        }
        if (placingCount == 0)
            placings[placingCount++] = MakeColumns(leftEdge, rightEdge, span, covered, cover, bottom, top, height,
                gap);

        // Every placing and split, scored; the best is kept. A leader still longer than LongLeader then tries its
        // part's further seen points for one nearer its label, and the search runs once more if one moved.
        int all = count;
        int chosenPlacing = Arrange(all, placingCount, ux, height, gap, bottom, top, aspect, covered, cover,
            out int arranged);
        if (Nearer(model, frame, xr, all, arranged, placings[chosenPlacing], ux, aspect, covered, cover, pixelsX,
                pixelsY))
            chosenPlacing = Arrange(all, placingCount, ux, height, gap, bottom, top, aspect, covered, cover,
                out arranged);
        count = arranged;
        Columns chosen = placings[chosenPlacing];

        // The plane faces the eye; the labels stand on it at their places in the frame.
        root.SetPositionAndRotation(frame.Eye + frame.Forward * plane, frame.Rotation);
        root.localScale = new Vector3(metres, metres, metres);
        for (int i = 0; i < count; i++)
        {
            Label label = labels[i];
            float halfWidth = label.Width * 0.5f * ux;
            float x = label.Left ? chosen.LeftEdge - halfWidth : chosen.RightEdge + halfWidth;
            label.ToPosition = frame.ToWorld(x, label.CentreY, plane);
            label.ToRotation = frame.Rotation;
            label.ToScale = metres;
            if (snap || alpha <= 0f || !label.Rect.gameObject.activeSelf)
            {
                label.FromPosition = label.ToPosition;
                label.FromRotation = label.ToRotation;
                label.FromScale = label.ToScale;
            }
            else
            {
                label.FromPosition = label.Rect.position;
                label.FromRotation = label.Rect.rotation;
                label.FromScale = label.Rect.lossyScale.x;
            }
        }
        for (int i = 0; i < MaxCallouts; i++)
            CarExplorerPageKit.SetActive(labels[i].Rect, i < count);
        laidOut = true;
        glide = snap ? 1f : 0f;
        shownSelection = null;
        UpdateSelection(model);
        ApplyPoses(view, glide);
    }

    // Tries every placing and split of labels[0..all) and leaves the best on the labels (sides and heights); returns
    // its placing, `kept` the labels it holds (the heaviest; the rest are left out).
    private int Arrange(int all, int placingCount, float ux, float height, float gap, float bottom, float top,
        float aspect, bool covered, Rect cover, out int kept)
    {
        for (int i = 0; i < all; i++) order[i] = i;
        SortBy(order, all, true);
        float bestScore = float.MaxValue;
        int bestPlacing = 0;
        kept = 0;
        for (int p = 0; p < placingCount; p++)
        {
            Columns columns = placings[p];
            // The parts kept are the heaviest n that fit; fewer (the lightest left out, so the columns shorten and
            // their labels come nearer their anchors' height) only while every split leaves a leader steeper than
            // SteepAngle, and only a split without one counts then (a steep leader no label left out can avoid keeps
            // every label).
            int most = Mathf.Min(all, columns.LeftCapacity + columns.RightCapacity);
            for (int n = most; n > 0; n--)
            {
                bool steepFree = false;
                // Their order by anchor x.
                for (int onLeft = Mathf.Max(0, n - columns.RightCapacity);
                     onLeft <= Mathf.Min(n, columns.LeftCapacity);
                     onLeft++)
                {
                    int seenLeft = 0;
                    for (int k = 0; k < all; k++)
                    {
                        int index = order[k];
                        if (index >= n) continue;
                        labels[index].Left = seenLeft < onLeft;
                        seenLeft++;
                    }
                    Stack(true, n, bottom, top, columns.LeftCut, columns.LeftLow, columns.LeftHigh, height, gap);
                    Stack(false, n, bottom, top, columns.RightCut, columns.RightLow, columns.RightHigh, height, gap);
                    Untangle(true, n, columns.LeftEdge + Shoulder * ux);
                    Untangle(false, n, columns.RightEdge - Shoulder * ux);
                    float score = Score(columns, n, ux, height, aspect, covered, cover, out bool steep) +
                                  DropWeight * (all - n);
                    steepFree |= !steep;
                    if ((steep && n < most) || score >= bestScore) continue;
                    bestScore = score;
                    bestPlacing = p;
                    kept = n;
                    for (int i = 0; i < n; i++)
                    {
                        bestLeft[i] = labels[i].Left;
                        bestCentre[i] = labels[i].CentreY;
                    }
                }
                if (steepFree) break;
            }
        }
        for (int i = 0; i < kept; i++)
        {
            labels[i].Left = bestLeft[i];
            labels[i].CentreY = bestCentre[i];
        }
        return bestPlacing;
    }

    // For each of labels[0..kept) whose leader is longer than LongLeader of the frame's width, the part's further
    // seen points (up to RefineTries) for the one nearest its label's shoulder; true when an anchor moved.
    private bool Nearer(ICarExplorerModel model, Frame frame, bool xr, int all, int kept, in Columns columns,
        float ux, float aspect, bool covered, Rect cover, float pixelsX, float pixelsY)
    {
        bool moved = false;
        float shoulder = Shoulder * ux;
        for (int i = 0; i < kept; i++)
        {
            Label label = labels[i];
            float ex = label.Left ? columns.LeftEdge + shoulder : columns.RightEdge - shoulder;
            float length = Reach(ex, label.CentreY, label.AnchorView, aspect);
            if (length <= LongLeader * aspect) continue;
            for (int skip = 1; skip <= RefineTries; skip++)
            {
                if (!model.TryGetVisibleAnchor(label.Node, frame.Eye, skip, out Vector3 anchor)) break;
                Vector3 point = frame.ToView(anchor);
                var view = new Vector2(point.x, point.y);
                if (!Usable(point, xr, covered, cover) || Crowded(view, i, all, pixelsX, pixelsY)) continue;
                float shorter = Reach(ex, label.CentreY, view, aspect);
                if (shorter >= length - 0.02f) continue;
                length = shorter;
                label.Anchor = anchor;
                label.AnchorView = view;
                moved = true;
            }
        }
        return moved;
    }

    private static float Reach(float x, float y, Vector2 anchor, float aspect)
    {
        float dx = (anchor.x - x) * aspect, dy = anchor.y - y;
        return Mathf.Sqrt(dx * dx + dy * dy);
    }

    // A leader's end in the frame may stand here: in front, in the view (the desktop's, with a margin; XR's frame may
    // leave it) and outside the panel's cover.
    private static bool Usable(Vector3 point, bool xr, bool covered, Rect cover)
    {
        if (point.z <= 0f) return false;
        float margin = xr ? -0.5f : AnchorMargin;
        if (point.x < margin || point.x > 1f - margin || point.y < margin || point.y > 1f - margin) return false;
        return !covered || !cover.Contains(new Vector2(point.x, point.y));
    }

    // True when the point is within MinDotPixels of another leader's end (labels[0..count) but `except`).
    private bool Crowded(Vector2 point, int except, int count, float pixelsX, float pixelsY)
    {
        for (int i = 0; i < count; i++)
        {
            if (i == except) continue;
            float dx = (labels[i].AnchorView.x - point.x) * pixelsX;
            float dy = (labels[i].AnchorView.y - point.y) * pixelsY;
            if (dx * dx + dy * dy < MinDotPixels * MinDotPixels) return true;
        }
        return false;
    }

    // The desktop: the view camera. XR: the comfort window round the line of sight, turned toward the focus's centre
    // until that is within ComfortFocus of it (the window's middle a little below it, as the window reaches further
    // down than up).
    private Frame MakeFrame(Camera view, bool xr)
    {
        Transform eye = view.transform;
        if (!xr)
        {
            float tanY = Mathf.Tan(view.fieldOfView * 0.5f * Mathf.Deg2Rad);
            return Frame.Of(eye.position, eye.rotation, tanY * view.aspect, tanY);
        }
        Bounds all = targets.Count > 0 ? targets[0].Bounds : new Bounds(eye.position + eye.forward, Vector3.zero);
        for (int i = 1; i < count; i++) all.Encapsulate(targets[i].Bounds);
        Vector3 toFocus = all.center - eye.position;
        Vector3 sight = eye.forward;
        if (toFocus.sqrMagnitude > 1e-4f)
        {
            float apart = Vector3.Angle(sight, toFocus);
            if (apart > ComfortFocus)
                sight = Vector3.Slerp(sight.normalized, toFocus.normalized, (apart - ComfortFocus) / apart);
        }
        if (Mathf.Abs(Vector3.Dot(sight.normalized, Vector3.up)) > 0.98f) sight = toFocus;
        Quaternion look = Quaternion.LookRotation(sight, Vector3.up);
        Quaternion rotation = look * Quaternion.Euler((ComfortDown - ComfortUp) * 0.5f, 0f, 0f);
        return Frame.Of(eye.position, rotation, Mathf.Tan(ComfortYaw * Mathf.Deg2Rad),
            Mathf.Tan((ComfortDown + ComfortUp) * 0.5f * Mathf.Deg2Rad));
    }

    // The lowest height in the frame where a label on the plane stands above the floor (taken as the lowest point of
    // what is labelled): the canvas is depth-tested, and the floor reaches in front of the plane low in a wide view.
    private float AboveFloor(Frame frame, float plane)
    {
        float floor = float.MaxValue;
        for (int i = 0; i < count; i++) floor = Mathf.Min(floor, targets[i].Bounds.min.y);
        if (floor == float.MaxValue || frame.Up.y < 0.2f) return 0f;
        float rise = floor + FloorClearance - frame.Eye.y - plane * frame.Forward.y;
        return 0.5f + 0.5f * rise / (frame.TanY * plane * frame.Up.y);
    }

    // The panel's cover (the view camera's viewport) in the frame.
    private bool TryGetCover(Camera view, Frame frame, out Rect cover)
    {
        cover = default;
        if (!hud.TryGetPanelViewportRect(view, out Rect seen)) return false;
        float xMin = float.MaxValue, yMin = float.MaxValue, xMax = float.MinValue, yMax = float.MinValue;
        for (int c = 0; c < 4; c++)
        {
            Vector3 world = view.ViewportToWorldPoint(new Vector3((c & 1) == 0 ? seen.xMin : seen.xMax,
                (c & 2) == 0 ? seen.yMin : seen.yMax, 1f));
            Vector3 point = frame.ToView(world);
            if (point.z <= 0f) return false;
            xMin = Mathf.Min(xMin, point.x);
            yMin = Mathf.Min(yMin, point.y);
            xMax = Mathf.Max(xMax, point.x);
            yMax = Mathf.Max(yMax, point.y);
        }
        cover = Rect.MinMaxRect(xMin, yMin, xMax, yMax);
        return true;
    }

    // A point of the node the eye sees, in the view (the desktop's, with a margin; XR's frame may leave it), not in
    // the panel's cover and not within MinDotPixels of the ends found before (labels[0..before)).
    private bool FindAnchor(ICarExplorerModel model, CarStructureNode node, Frame frame, bool xr, bool covered,
        Rect cover, int before, float pixelsX, float pixelsY, out Vector3 anchor, out Vector2 anchorView)
    {
        anchorView = default;
        for (int skip = 0; skip < AnchorTries; skip++)
        {
            if (!model.TryGetVisibleAnchor(node, frame.Eye, skip, out anchor)) return false;
            Vector3 point = frame.ToView(anchor);
            var view = new Vector2(point.x, point.y);
            if (!Usable(point, xr, covered, cover) || Crowded(view, -1, before, pixelsX, pixelsY)) continue;
            anchorView = view;
            return true;
        }
        anchor = default;
        return false;
    }

    private static Columns MakeColumns(float leftEdge, float rightEdge, float span, bool covered, Rect cover,
        float bottom, float top, float height, float gap)
    {
        var columns = new Columns { LeftEdge = leftEdge, RightEdge = rightEdge };
        columns.LeftCut = Cut(covered, cover, leftEdge - span, leftEdge, out columns.LeftLow, out columns.LeftHigh);
        columns.RightCut = Cut(covered, cover, rightEdge, rightEdge + span, out columns.RightLow,
            out columns.RightHigh);
        columns.LeftCapacity = Capacity(bottom, top, columns.LeftCut, columns.LeftLow, columns.LeftHigh, height, gap);
        columns.RightCapacity = Capacity(bottom, top, columns.RightCut, columns.RightLow, columns.RightHigh, height,
            gap);
        return columns;
    }

    // The column's free vertical spans: the panel's cover cuts one when it overlaps the column's horizontal span.
    private static bool Cut(bool covered, Rect cover, float x0, float x1, out float low, out float high)
    {
        low = high = 0f;
        if (!covered || x1 <= cover.xMin || x0 >= cover.xMax) return false;
        low = cover.yMin;
        high = cover.yMax;
        return true;
    }

    private static int Capacity(float bottom, float top, bool cut, float low, float high, float height, float gap)
    {
        if (!cut) return Fit(top - bottom, height, gap);
        return Fit(top - Mathf.Clamp(high, bottom, top), height, gap) +
               Fit(Mathf.Clamp(low, bottom, top) - bottom, height, gap);
    }

    private static int Fit(float room, float height, float gap) =>
        room < height ? 0 : Mathf.Min(MaxCallouts, Mathf.FloorToInt((room + gap) / (height + gap)));

    // The try's score (lower is better, in view heights; see the class's summary). The labels are labels[0..n);
    // `steep`: a leader is steeper than SteepAngle.
    private float Score(in Columns columns, int n, float ux, float height, float aspect, bool covered, Rect cover,
        out bool steep)
    {
        float score = 0f;
        steep = false;
        float shoulder = Shoulder * ux;
        for (int i = 0; i < n; i++)
        {
            Label label = labels[i];
            float width = label.Width * ux;
            float x0 = label.Left ? columns.LeftEdge - width : columns.RightEdge;
            float x1 = x0 + width;
            float y0 = label.CentreY - height * 0.5f, y1 = label.CentreY + height * 0.5f;
            float ex = label.Left ? columns.LeftEdge + shoulder : columns.RightEdge - shoulder;
            float dx = (label.AnchorView.x - ex) * aspect, dy = label.AnchorView.y - label.CentreY;
            float length = Mathf.Sqrt(dx * dx + dy * dy);
            score += length + ShiftWeight * Mathf.Abs(dy);
            if (length > LongLeader * aspect) score += LongWeight * (length - LongLeader * aspect);
            float angle = Mathf.Atan2(Mathf.Abs(dy), Mathf.Abs(dx)) * Mathf.Rad2Deg;
            if (angle > SteepAngle)
            {
                score += SteepPenalty + SteepWeight * (angle - SteepAngle);
                steep = true;
            }
            if (label.Left ? dx < 0f : dx > 0f) score += BackWeight;
            // The share of the label over the parts' boxes.
            float area = Mathf.Max(1e-6f, (x1 - x0) * (y1 - y0)), over = 0f;
            for (int t = 0; t < n; t++)
            {
                Rect part = labels[t].PartView;
                float w = Mathf.Min(x1, part.xMax) - Mathf.Max(x0, part.xMin);
                float h = Mathf.Min(y1, part.yMax) - Mathf.Max(y0, part.yMin);
                if (w > 0f && h > 0f) over += w * h;
            }
            score += CoverWeight * Mathf.Min(1f, over / area);
            if (covered && SegmentHitsRect(ex, label.CentreY, label.AnchorView.x, label.AnchorView.y, cover))
                score += PanelCrossWeight;
        }
        return score;
    }

    // True when the segment (x0, y0)-(x1, y1) passes through the rectangle (Liang-Barsky clipping).
    private static bool SegmentHitsRect(float x0, float y0, float x1, float y1, Rect rect)
    {
        float t0 = 0f, t1 = 1f, dx = x1 - x0, dy = y1 - y0;
        return Clip(-dx, x0 - rect.xMin, ref t0, ref t1) && Clip(dx, rect.xMax - x0, ref t0, ref t1) &&
               Clip(-dy, y0 - rect.yMin, ref t0, ref t1) && Clip(dy, rect.yMax - y0, ref t0, ref t1);
    }

    private static bool Clip(float p, float q, ref float t0, ref float t1)
    {
        if (Mathf.Abs(p) < 1e-9f) return q >= 0f;
        float t = q / p;
        if (p < 0f)
        {
            if (t > t1) return false;
            if (t > t0) t0 = t;
        }
        else
        {
            if (t < t0) return false;
            if (t < t1) t1 = t;
        }
        return true;
    }

    // One column of labels[0..n), top to bottom in its anchors' order: split between the spans above and below the
    // panel's cover (the split that moves the labels least), then relaxed in each span.
    private void Stack(bool leftColumn, int n, float bottom, float top, bool cut, float low, float high,
        float height, float gap)
    {
        int m = 0;
        for (int i = 0; i < n; i++)
            if (labels[i].Left == leftColumn) column[m++] = i;
        if (m == 0) return;
        SortBy(column, m, false);
        if (!cut)
        {
            Relax(0, m, bottom, top, height, gap);
            return;
        }
        float upperBottom = Mathf.Clamp(high, bottom, top), lowerTop = Mathf.Clamp(low, bottom, top);
        int upperFits = Fit(top - upperBottom, height, gap), lowerFits = Fit(lowerTop - bottom, height, gap);
        int best = -1;
        float bestCost = float.MaxValue;
        for (int k = Mathf.Max(0, m - lowerFits); k <= Mathf.Min(m, upperFits); k++)
        {
            float cost = 0f;
            for (int j = 0; j < m; j++)
            {
                float y = labels[column[j]].AnchorView.y;
                cost += j < k ? Mathf.Max(0f, upperBottom - y) : Mathf.Max(0f, y - lowerTop);
            }
            if (cost >= bestCost) continue;
            bestCost = cost;
            best = k;
        }
        if (best < 0) best = Mathf.Min(m, upperFits);
        Relax(0, best, upperBottom, top, height, gap);
        Relax(best, m, bottom, lowerTop, height, gap);
    }

    // Labels column[from..to) top to bottom: each as near its anchor's height as the spacing allows, inside
    // [bottom, top] (isotonic fit of the anchors' heights shifted by the spacing, then clamped).
    private void Relax(int from, int to, float bottom, float top, float height, float gap)
    {
        int n = to - from;
        if (n <= 0) return;
        float step = height + gap;
        float highest = top - height * 0.5f, lowest = bottom + height * 0.5f + (n - 1) * step;
        for (int j = 0; j < n; j++) desired[j] = labels[column[from + j]].AnchorView.y + j * step;
        // Pool adjacent violators: the shifted heights must not rise down the column.
        int blocks = 0;
        for (int j = 0; j < n; j++)
        {
            blockValue[blocks] = desired[j];
            blockSize[blocks] = 1;
            blocks++;
            while (blocks > 1 && blockValue[blocks - 2] < blockValue[blocks - 1])
            {
                int a = blockSize[blocks - 2], b = blockSize[blocks - 1];
                blockValue[blocks - 2] = (blockValue[blocks - 2] * a + blockValue[blocks - 1] * b) / (a + b);
                blockSize[blocks - 2] = a + b;
                blocks--;
            }
        }
        int at = 0;
        for (int b = 0; b < blocks; b++)
        for (int j = 0; j < blockSize[b]; j++)
            placed[at++] = blockValue[b];
        for (int j = 0; j < n; j++)
        {
            float shifted = lowest <= highest ? Mathf.Clamp(placed[j], lowest, highest) : highest;
            labels[column[from + j]].CentreY = shifted - j * step;
        }
    }

    // A column's leaders (labels[0..n)), from the shoulder's end (x, the label's centre height) to the anchor, must
    // not cross: two neighbours whose leaders cross trade places (their slots stay), until none do.
    private void Untangle(bool leftColumn, int n, float shoulderX)
    {
        int m = 0;
        for (int i = 0; i < n; i++)
            if (labels[i].Left == leftColumn) column[m++] = i;
        // Slot order, top first.
        for (int i = 1; i < m; i++)
        {
            int item = column[i];
            int j = i - 1;
            while (j >= 0 && labels[column[j]].CentreY < labels[item].CentreY)
            {
                column[j + 1] = column[j];
                j--;
            }
            column[j + 1] = item;
        }
        for (int pass = 0; pass < m; pass++)
        {
            bool swapped = false;
            for (int j = 0; j + 1 < m; j++)
            {
                Label upper = labels[column[j]], lower = labels[column[j + 1]];
                if (!Cross(shoulderX, upper.CentreY, upper.AnchorView, shoulderX, lower.CentreY, lower.AnchorView))
                    continue;
                float y = upper.CentreY;
                upper.CentreY = lower.CentreY;
                lower.CentreY = y;
                int item = column[j];
                column[j] = column[j + 1];
                column[j + 1] = item;
                swapped = true;
            }
            if (!swapped) break;
        }
    }

    // True when the segments (ax, ay)-a2 and (bx, by)-b2 cross (touching ends do not count).
    private static bool Cross(float ax, float ay, Vector2 a2, float bx, float by, Vector2 b2)
    {
        float d1 = Side(bx, by, b2, ax, ay), d2 = Side(bx, by, b2, a2.x, a2.y);
        float d3 = Side(ax, ay, a2, bx, by), d4 = Side(ax, ay, a2, b2.x, b2.y);
        return d1 * d2 < 0f && d3 * d4 < 0f;
    }

    private static float Side(float ox, float oy, Vector2 to, float px, float py) =>
        (to.x - ox) * (py - oy) - (to.y - oy) * (px - ox);

    // Insertion sort of label indices by anchor x (ascending) or anchor y (descending, top first).
    private void SortBy(int[] items, int n, bool byX)
    {
        for (int i = 1; i < n; i++)
        {
            int item = items[i];
            float key = byX ? labels[item].AnchorView.x : -labels[item].AnchorView.y;
            int j = i - 1;
            while (j >= 0 && (byX ? labels[items[j]].AnchorView.x : -labels[items[j]].AnchorView.y) > key)
            {
                items[j + 1] = items[j];
                j--;
            }
            items[j + 1] = item;
        }
    }

    // Keeps targets and their labels in step when a part is left out.
    private void Swap(int a, int b)
    {
        Target target = targets[a];
        targets[a] = targets[b];
        targets[b] = target;
        Label label = labels[a];
        labels[a] = labels[b];
        labels[b] = label;
    }

    // The frame's rectangle of a box's eight corners; false when one is behind the eye.
    private static bool Project(Frame frame, Bounds box, out Rect rect)
    {
        float xMin = float.MaxValue, yMin = float.MaxValue, xMax = float.MinValue, yMax = float.MinValue;
        Vector3 min = box.min, max = box.max;
        for (int c = 0; c < 8; c++)
        {
            Vector3 point = frame.ToView(new Vector3((c & 1) == 0 ? min.x : max.x, (c & 2) == 0 ? min.y : max.y,
                (c & 4) == 0 ? min.z : max.z));
            if (point.z <= 0f)
            {
                rect = default;
                return false;
            }
            xMin = Mathf.Min(xMin, point.x);
            yMin = Mathf.Min(yMin, point.y);
            xMax = Mathf.Max(xMax, point.x);
            yMax = Mathf.Max(yMax, point.y);
        }
        rect = Rect.MinMaxRect(xMin, yMin, xMax, yMax);
        return true;
    }

    // ------------------------------------------------------------------ per frame

    // True when the eye has moved (or on the desktop turned) enough since the layout for the labels to be laid out
    // again, or the view's shape changed (a resized window).
    private bool Moved(Camera view)
    {
        Transform eye = view.transform;
        float moved = (eye.position - layoutEye).sqrMagnitude;
        if (layoutXr) return moved > RelayoutMoveXr * RelayoutMoveXr;
        return moved > RelayoutMove * RelayoutMove || Vector3.Angle(eye.forward, layoutForward) > RelayoutTurn ||
               Mathf.Abs(view.aspect - layoutAspect) > 0.01f || Mathf.Abs(view.fieldOfView - layoutFov) > 0.5f;
    }

    // True when the panel's cover reaches over a label (the panel moved, or the desktop's free view changed).
    private bool UnderPanel(Camera view)
    {
        if (!hud.TryGetPanelViewportRect(view, out Rect cover)) return false;
        for (int i = 0; i < count; i++)
        {
            labels[i].Rect.GetWorldCorners(corners);
            float xMin = float.MaxValue, yMin = float.MaxValue, xMax = float.MinValue, yMax = float.MinValue;
            bool behind = false;
            for (int c = 0; c < 4 && !behind; c++)
            {
                Vector3 point = view.WorldToViewportPoint(corners[c]);
                // Behind the eye (or across its plane): never under a panel, which stands in front of it.
                behind = point.z <= 0f;
                xMin = Mathf.Min(xMin, point.x);
                yMin = Mathf.Min(yMin, point.y);
                xMax = Mathf.Max(xMax, point.x);
                yMax = Mathf.Max(yMax, point.y);
            }
            if (!behind && xMin < cover.xMax && cover.xMin < xMax && yMin < cover.yMax && cover.yMin < yMax)
                return true;
        }
        return false;
    }

    private void StepGlide(Camera view, float deltaTime)
    {
        if (glide >= 1f) return;
        glide = Mathf.Min(1f, glide + deltaTime / GlideSeconds);
        ApplyPoses(view, glide);
    }

    // Each label between its two poses (smoothstep of t), then the leaders from where the labels are now.
    private void ApplyPoses(Camera view, float t)
    {
        float s = t * t * (3f - 2f * t);
        float rootScale = Mathf.Max(1e-6f, root.localScale.x);
        for (int i = 0; i < count; i++)
        {
            Label label = labels[i];
            label.Rect.SetPositionAndRotation(Vector3.Lerp(label.FromPosition, label.ToPosition, s),
                Quaternion.Slerp(label.FromRotation, label.ToRotation, s));
            float scale = Mathf.Lerp(label.FromScale, label.ToScale, s) / rootScale;
            label.Rect.localScale = new Vector3(scale, scale, scale);
        }
        BuildLines(view);
    }

    // The leaders in the canvas's space: from the label's inner edge, a shoulder toward the part, then the anchor,
    // drawn a little toward the eye (EndPull of its distance: the same place on screen) so the part's own surface
    // does not hide the dot.
    private void BuildLines(Camera view)
    {
        Vector3 eye = view.transform.position;
        lines.Begin(root.InverseTransformPoint(eye));
        for (int i = 0; i < count; i++)
        {
            Label label = labels[i];
            float side = label.Left ? 1f : -1f;
            float half = label.Width * 0.5f;
            Vector3 edge = label.Rect.TransformPoint(new Vector3(side * half, 0f, 0f));
            Vector3 elbow = label.Rect.TransformPoint(new Vector3(side * (half + Shoulder), 0f, 0f));
            Vector3 end = Vector3.Lerp(label.Anchor, eye, EndPull);
            lines.Add(root.InverseTransformPoint(edge), root.InverseTransformPoint(elbow),
                root.InverseTransformPoint(end), label.Selected);
        }
        lines.End();
    }

    // The selected part's label and leader turn blue.
    private void UpdateSelection(ICarExplorerModel model)
    {
        CarStructureNode selected = model.Selected;
        if (selected == shownSelection) return;
        shownSelection = selected;
        bool changed = false;
        for (int i = 0; i < count; i++)
        {
            Label label = labels[i];
            bool on = selected != null && label.Node == selected;
            if (on == label.Selected) continue;
            label.Selected = on;
            label.Rim.SetGradient(on ? CarExplorerHudStyle.Blue : CarExplorerHudStyle.GlassRimTop,
                on ? CarExplorerHudStyle.Blue : CarExplorerHudStyle.GlassRimBottom);
            changed = true;
        }
        if (changed && laidOut && seenCamera != null) BuildLines(seenCamera);
    }

    private void FadeTo(float target, float deltaTime)
    {
        if (Mathf.Approximately(alpha, target))
        {
            if (target <= 0f && root.gameObject.activeSelf) root.gameObject.SetActive(false);
            return;
        }
        alpha = Mathf.MoveTowards(alpha, target, deltaTime / FadeSeconds);
        group.alpha = alpha;
        bool interactive = target > 0f && alpha > 0.5f;
        if (group.blocksRaycasts != interactive) group.blocksRaycasts = interactive;
    }

    // ------------------------------------------------------------------ labels

    private Label CreateLabel(int index)
    {
        var label = new Label();
        RectTransform rect = CarExplorerHudStyle.Rect("Callout " + index, root, new Vector2(0.5f, 0.5f));
        label.Rect = rect;
        rect.sizeDelta = new Vector2(MinWidth, LabelHeight);
        // A near-opaque plate of the glass's hue under the panel's rim: the texts stay readable over a lit room.
        label.Glass = CarExplorerHudGlass.Create("Glass", rect, CarExplorerHudStyle.Rounded(LabelRadius),
            CarExplorerHudStyle.CalloutPlateTop, CarExplorerHudStyle.CalloutPlateBottom, false);
        CarExplorerHudStyle.Stretch(label.Glass.rectTransform);
        label.Rim = CarExplorerHudGlass.Create("Rim", rect, CarExplorerHudStyle.Rounded(LabelRadius, 1.5f),
            CarExplorerHudStyle.GlassRimTop, CarExplorerHudStyle.GlassRimBottom, false);
        CarExplorerHudStyle.Stretch(label.Rim.rectTransform);
        // The press area over the glass: transparent, lighter while hovered; the texts sit on its face.
        label.Button = CarExplorerHudButton.Create("Press", rect, CarExplorerHudButton.Variant.Ghost, null,
            CarExplorerHudStyle.LabelSize, null, LabelRadius);
        CarExplorerHudStyle.Stretch((RectTransform)label.Button.transform);
        label.Button.Clicked = () =>
        {
            if (label.Node != null) host.Model?.Select(label.Node);
        };
        label.Button.PointerHovered = (pointer, hovered) =>
        {
            if (label.Node != null) host.HoverNode(label.Node, pointer, hovered);
        };
        label.Name = CarExplorerHudStyle.Text("Name", label.Button.Face, NameSize, CarExplorerHudStyle.TextPrimary,
            FontStyles.Bold, TextAlignmentOptions.MidlineLeft);
        PlaceLine(label.Name.rectTransform, PadY, NameLine);
        label.Detail = CarExplorerHudStyle.Text("Detail", label.Button.Face, DetailSize,
            CarExplorerHudStyle.TextSecondaryGlass, FontStyles.Normal, TextAlignmentOptions.MidlineLeft);
        PlaceLine(label.Detail.rectTransform, PadY + NameLine, DetailLine);
        rect.gameObject.SetActive(false);
        return label;
    }

    private static void PlaceLine(RectTransform rect, float top, float height)
    {
        rect.anchorMin = new Vector2(0f, 1f);
        rect.anchorMax = new Vector2(1f, 1f);
        rect.pivot = new Vector2(0.5f, 1f);
        rect.anchoredPosition = new Vector2(0f, -top);
        rect.sizeDelta = new Vector2(-PadX * 2f, height);
    }

    // The name ("Wheel x4" for a group) over the material and the estimate ("Cast aluminium  ·  est. 0.5 kg each"),
    // rebuilt and measured only when the part, the group or the language changes.
    private void SetTexts(Label label, Target target, bool uzbekNow)
    {
        label.Node = target.Node;
        if (label.TextNode == target.Node && label.TextCount == target.Count && label.TextLevel == target.Level &&
            label.TextUzbek == uzbekNow) return;
        label.TextNode = target.Node;
        label.TextCount = target.Count;
        label.TextLevel = target.Level;
        label.TextUzbek = uzbekNow;
        CarStructureNode node = target.Node;
        string name = node.Name(uzbekNow);
        if (target.Count > 1)
            name = Shorten(name, target.Level,
                uzbekNow ? CarExplorerHudText.SideWordsUzbek : CarExplorerHudText.SideWordsEnglish) + " x" +
                target.Count;
        string detail = CarExplorerHudText.EstimatedMass(target.Mass, uzbekNow);
        if (target.Count > 1) detail += CarExplorerHudText.Each.Get(uzbekNow);
        if (!string.IsNullOrEmpty(node.Material))
            detail = CarExplorerHudText.MaterialName(node.Material, uzbekNow) + "  ·  " + detail;
        CarExplorerPageKit.SetText(label.Name, name);
        CarExplorerPageKit.SetText(label.Detail, detail);
        float width = Mathf.Max(label.Name.GetPreferredValues(name).x, label.Detail.GetPreferredValues(detail).x);
        label.Width = Mathf.Clamp(Mathf.Ceil(width) + PadX * 2f + 2f, MinWidth, MaxWidth);
        label.Rect.sizeDelta = new Vector2(label.Width, LabelHeight);
    }
}
