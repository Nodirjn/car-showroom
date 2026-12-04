using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// The structure tree of the panel's Explore page: the vehicle, its systems, assemblies, sub-assemblies and parts as
/// an expandable list. Only the rows in view exist, a pool re-bound as the list scrolls (row k always shows the
/// indices k, k + pool, ...), so scrolling one row rebinds one row and a tree of a thousand nodes costs what a short
/// one does. The path to the selection, the assembly that is out and every level that is apart open by themselves.
/// A name too long for its row is cut so that it still tells the row from its siblings ("Rocker Arm A... 5"); fitted
/// names are cached per node, language and width. Each row is one raycast target with three zones (chevron, name,
/// open icon) told apart by the press position: the chevron expands or collapses, the name selects (a second press
/// on the selected row shows its card), the open icon takes the node out or apart. There is no double click. The
/// list sits on its own nested canvas, so scrolling and row hover re-batch only the rows; sizes come from the
/// panel's metrics (touch-size rows in XR).
/// </summary>
public sealed class CarExplorerHudTree
{
    /// <summary>Row height of the desktop (Pointer) metrics.</summary>
    public const float RowHeight = 32f;
    public const float HeaderHeight = 48f;
    public const float BottomPadding = 8f;
    // The older layout's steps: systems and assemblies 14 units a level, deeper levels 10.
    private const float Indent = 14f;
    private const float DeepIndent = 10f;
    private const float RowInset = 8f;
    public const string Ellipsis = "…";

    public readonly RectTransform Panel;
    // The panel's host (the HUD).
    private readonly ICarExplorerHudHost host;
    private readonly Canvas canvas;
    private readonly RectTransform viewport;
    private readonly RectTransform content;
    private readonly ScrollRect scroll;
    private readonly CarExplorerHudScrollbar scrollbar;
    private readonly List<CarExplorerHudRow> rows = new List<CarExplorerHudRow>();
    private readonly List<int> rowIndex = new List<int>();
    private readonly List<CarStructureNode> visible = new List<CarStructureNode>();
    private readonly HashSet<CarStructureNode> pathOpen = new HashSet<CarStructureNode>();
    private readonly HashSet<CarStructureNode> userOpen = new HashSet<CarStructureNode>();
    private readonly HashSet<CarStructureNode> userClosed = new HashSet<CarStructureNode>();
    private readonly System.Action<CarExplorerHudRow, CarExplorerHudRow.Zone> onZoneClicked;
    private readonly System.Action<CarExplorerHudRow, CarExplorerHudPointerInfo, bool> onPointerHover;
    private CarStructureNode root;
    private float viewportHeight;
    private bool collapsed;
    private bool headerShown = true;
    private bool narrow;
    private float panelWidth;
    // Never drawn: measures names for fitting (measuring a shown text would replace what it draws).
    private readonly TextMeshProUGUI probe;
    private readonly Dictionary<CarStructureNode, FittedName> fitted = new Dictionary<CarStructureNode, FittedName>();

    // Sizes from the metrics, in row units.
    private CarExplorerHudMetrics metrics;
    private float rowHeight;
    private float rowInset;
    private float nameLead;
    private float countWidth;
    private float countRight;
    private float dotRight;
    private float ringRightBranch;
    private float ringRightLeaf;
    private float trailBranch;
    private float trailLeaf;
    private float barSpace;

    private struct FittedName
    {
        public bool Uzbek;
        public float Width;
        public string Text;
    }

    /// <summary>A tree on the panel's host, under `parent` (the Explore page's Structure part).</summary>
    public CarExplorerHudTree(ICarExplorerHudHost host, Transform parent)
    {
        this.host = host;
        onZoneClicked = OnZoneClicked;
        onPointerHover = OnPointerHover;

        Panel = CarExplorerHudStyle.Rect("Structure", parent, new Vector2(0f, 1f));
        // Scrolling and row hover re-batch only this canvas; it carries both raycasters (desktop and XR).
        canvas = CarExplorerPageKit.NestedCanvas(Panel);

        viewport = CarExplorerHudStyle.Rect("Viewport", Panel);
        viewport.gameObject.AddComponent<RectMask2D>();
        // Catches wheel and drag events over the empty part of the list.
        Image hit = CarExplorerHudStyle.Image("Hit", viewport, null, CarExplorerHudStyle.Clear, true);
        CarExplorerHudStyle.Stretch(hit.rectTransform);

        content = CarExplorerHudStyle.Rect("Rows", viewport);
        content.anchorMin = new Vector2(0f, 1f);
        content.anchorMax = new Vector2(1f, 1f);
        content.pivot = new Vector2(0.5f, 1f);
        content.sizeDelta = new Vector2(0f, 0f);

        scroll = viewport.gameObject.AddComponent<ScrollRect>();
        scroll.viewport = viewport;
        scroll.content = content;
        scroll.horizontal = false;
        scroll.vertical = true;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.inertia = true;
        scroll.decelerationRate = 0.08f;
        scroll.onValueChanged.AddListener(OnScrolled);

        scrollbar = CarExplorerHudScrollbar.Create("Scrollbar", Panel, scroll);
        RectTransform bar = (RectTransform)scrollbar.transform;
        bar.anchorMin = new Vector2(1f, 0f);
        bar.anchorMax = new Vector2(1f, 1f);
        bar.pivot = new Vector2(1f, 0.5f);
        scrollbar.gameObject.SetActive(false);

        probe = CarExplorerHudStyle.Text("Measure", Panel, CarExplorerHudStyle.RowSize, CarExplorerHudStyle.Clear);
        probe.enabled = false;

        ApplyMetrics(CarExplorerHudMetrics.Pointer);
    }

    /// <summary>Row height, indents, zones, slop, type sizes and the scrollbar for the panel's metrics.</summary>
    public void ApplyMetrics(in CarExplorerHudMetrics value)
    {
        metrics = value;
        rowHeight = Mathf.Max(8f, value.RowHeight);
        // The compact desktop layout drops the part-count column, so names keep the room.
        narrow = value.RailIconsOnly;
        UpdateColumns();
        probe.fontSize = value.RowNameSize;
        // Three rows per wheel notch (the Input System UI module reports 6 per notch).
        scroll.scrollSensitivity = rowHeight * 0.5f;
        scrollbar.ApplyMetrics(value);
        PlaceViewport();
        fitted.Clear();
        for (int i = 0; i < rows.Count; i++)
        {
            CarExplorerHudRow row = rows[i];
            row.ApplyMetrics(value);
            row.TextNode = null;
        }
        content.sizeDelta = new Vector2(0f, visible.Count * rowHeight);
        if (viewportHeight > 0f) SetViewportHeight(viewportHeight);
        else UpdateScrollbar();
    }

    // The right side of a row, from its edge: the open icon's zone, the part count, the out / apart dot and the
    // dropped ring; the name ends before them. Leaves carry only the ring.
    private void UpdateColumns()
    {
        bool xr = metrics.Xr;
        float gap = xr ? 6f : 4f;
        float dot = xr ? 14f : 10f;
        float ring = xr ? 20f : 12f;
        rowInset = xr ? 10f : RowInset;
        nameLead = metrics.RowChevron + (xr ? 4f : 2f);
        countWidth = narrow ? 0f : xr ? 44f : 36f;
        countRight = metrics.RowOpen + 4f;
        dotRight = countRight + countWidth + (countWidth > 0f ? 6f : 0f);
        ringRightBranch = dotRight + dot + gap;
        ringRightLeaf = xr ? 12f : 8f;
        trailBranch = ringRightBranch + ring + gap;
        trailLeaf = ringRightLeaf + ring + gap;
        barSpace = metrics.ScrollbarHit + (xr ? 16f : 4f);
    }

    private void PlaceViewport()
    {
        float top = TopInset, bottom = BottomInset;
        CarExplorerHudStyle.Stretch(viewport, 0f, barSpace, top, bottom);
        RectTransform bar = (RectTransform)scrollbar.transform;
        bar.offsetMin = new Vector2(-metrics.ScrollbarHit, bottom);
        bar.offsetMax = new Vector2(0f, -top);
    }

    /// <summary>The view camera of the list's nested canvas, for its raycasters.</summary>
    public void SetCamera(Camera camera)
    {
        if (canvas != null && canvas.worldCamera != camera) canvas.worldCamera = camera;
    }

    /// <summary>Called after the owner sized the tree (list and scrollbar): names fit the new width.</summary>
    public void SetWidth(float width)
    {
        if (Mathf.Approximately(panelWidth, width)) return;
        panelWidth = width;
        Rebind(true);
    }

    /// <summary>
    /// The narrow layout (small windows): rows show no part count, which leaves the names more room. Re-fits every name.
    /// </summary>
    public void SetNarrow(bool value)
    {
        if (narrow == value) return;
        narrow = value;
        UpdateColumns();
        fitted.Clear();
        for (int i = 0; i < rows.Count; i++)
        {
            rows[i].TextDepth = -1;
            rows[i].TextWidth = -1f;
        }
        Rebind(true);
    }

    public bool Narrow => narrow;

    // Rows end before the scrollbar's strip, so the open icon and the scrollbar never share an edge.
    private float RowWidth => panelWidth - barSpace;

    private float Trail(bool branch) => branch ? trailBranch : trailLeaf;

    /// <summary>Left edge of a row's chevron or bullet at this depth in the desktop (Pointer) metrics.</summary>
    public static float IndentOf(int depth) =>
        RowInset + Mathf.Min(depth, 2) * Indent + Mathf.Max(0, depth - 2) * DeepIndent;

    /// <summary>Left edge of a row's chevron or bullet at this depth in the current metrics.</summary>
    public float IndentAt(int depth) =>
        rowInset + Mathf.Min(depth, 2) * metrics.RowIndent + Mathf.Max(0, depth - 2) * metrics.RowIndentDeep;

    /// <summary>The text the node's row shows in that language: its name, fitted to the row (for tests too).</summary>
    public string LabelFor(CarStructureNode node, bool uzbek) => node == null ? string.Empty : Fitted(node, uzbek);

    /// <summary>Width the node's name has in its row at the current width; 0 before the first layout.</summary>
    public float NameWidth(CarStructureNode node)
    {
        if (panelWidth <= 0f || node == null) return 0f;
        return RowWidth - IndentAt(node.Depth) - nameLead - Trail(node.Children.Count > 0);
    }

    private string Fitted(CarStructureNode node, bool uzbek)
    {
        float width = NameWidth(node);
        if (width <= 0f) return node.Name(uzbek);
        if (fitted.TryGetValue(node, out FittedName cached) && cached.Uzbek == uzbek &&
            Mathf.Approximately(cached.Width, width))
            return cached.Text;
        probe.fontStyle = node.Kind == CarNodeKind.Vehicle ? FontStyles.Bold : FontStyles.Normal;
        // A unit of slack against rounding, so TMP's own ellipsis never cuts a fitted name again.
        string text = FitName(probe, node, uzbek, width - 1f);
        fitted[node] = new FittedName { Uzbek = uzbek, Width = width, Text = text };
        return text;
    }

    /// <summary>Single-line width of the text in the probe's font, size and style.</summary>
    public static float Measure(TMP_Text probe, string text) =>
        string.IsNullOrEmpty(text) ? 0f : probe.GetPreferredValues(text).x;

    /// <summary>
    /// The node's name fitted to one line of `width` units in `probe`'s font: whole when it fits; otherwise cut with
    /// an ellipsis that keeps the words telling it from its siblings. A name that parts from them early keeps its
    /// start ("Front Left Suspensi…"); one that parts only near the end keeps the end after a middle ellipsis
    /// ("Rocker Arm A… 5", "Wheel stud M1… 3"). Two siblings with different names never read the same.
    /// </summary>
    public static string FitName(TMP_Text probe, CarStructureNode node, bool uzbek, float width)
    {
        string name = node.Name(uzbek) ?? string.Empty;
        if (name.Length < 2 || Measure(probe, name) <= width) return name;

        // How far the name runs together with its most similar sibling, from the start and from the end.
        int prefix = 0, suffix = 0;
        CarStructureNode parent = node.Parent;
        if (parent != null)
        {
            List<CarStructureNode> siblings = parent.Children;
            for (int i = 0; i < siblings.Count; i++)
            {
                if (siblings[i] == node) continue;
                string other = siblings[i].Name(uzbek);
                if (string.IsNullOrEmpty(other) || other == name) continue;
                prefix = Mathf.Max(prefix, CommonPrefix(name, other));
                suffix = Mathf.Max(suffix, CommonSuffix(name, other));
            }
        }
        int length = name.Length;

        // The start, cut after the word where the name first parts from its siblings.
        int firstDiffer = Mathf.Min(prefix, length - 1);
        int wordEnd = name.IndexOf(' ', firstDiffer);
        if (wordEnd < 0) wordEnd = length;
        int head = LongestHead(probe, name, string.Empty, width, length - 1);
        if (head >= wordEnd) return Head(name, head) + Ellipsis;

        // Otherwise the end, from the word where it last parts from them, after a middle ellipsis.
        int lastDiffer = Mathf.Clamp(length - 1 - suffix, 0, length - 1);
        int tailStart = name.LastIndexOf(' ', lastDiffer);
        if (tailStart <= 0) tailStart = lastDiffer;
        string tail = name.Substring(tailStart);
        int kept = LongestHead(probe, name, tail, width, tailStart);
        if (kept > 0) return Head(name, kept) + Ellipsis + tail;

        // Very narrow: as much of the end as fits, still from the last differing character.
        for (int start = tailStart; start <= lastDiffer; start++)
        {
            string end = Ellipsis + name.Substring(start).TrimStart();
            if (Measure(probe, end) <= width || start == lastDiffer) return end;
        }
        return Ellipsis + name.Substring(lastDiffer);
    }

    // The longest start of the name (at most `limit` characters) that fits with the ellipsis and `tail`; -1 if none.
    private static int LongestHead(TMP_Text probe, string name, string tail, float width, int limit)
    {
        int low = 1, high = Mathf.Min(limit, name.Length), best = -1;
        while (low <= high)
        {
            int mid = (low + high) / 2;
            if (Measure(probe, Head(name, mid) + Ellipsis + tail) <= width)
            {
                best = mid;
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }
        return best;
    }

    private static string Head(string name, int length) => name.Substring(0, length).TrimEnd();

    private static int CommonPrefix(string a, string b)
    {
        int n = Mathf.Min(a.Length, b.Length), i = 0;
        while (i < n && a[i] == b[i]) i++;
        return i;
    }

    private static int CommonSuffix(string a, string b)
    {
        int n = Mathf.Min(a.Length, b.Length), i = 0;
        while (i < n && a[a.Length - 1 - i] == b[b.Length - 1 - i]) i++;
        return i;
    }

    /// <summary>Height above the first row (none: the page places the list).</summary>
    public float TopInset => 0f;

    // Height under the last row (none: the page places the list).
    private float BottomInset => 0f;

    /// <summary>Height that shows every visible row (none while folded in the older layout).</summary>
    public float PreferredHeight =>
        collapsed ? HeaderHeight : TopInset + Mathf.Max(1, visible.Count) * rowHeight + BottomInset;

    /// <summary>Height of a tree that shows `rows` rows.</summary>
    public float HeightForRows(int rows) => TopInset + rows * rowHeight + BottomInset;

    /// <summary>The height of one row in the current metrics.</summary>
    public float CurrentRowHeight => rowHeight;

    public bool Collapsed => collapsed;

    /// <summary>Kept for the older layout; the tree draws no header of its own (the Explore page has one).</summary>
    public bool HeaderShown => headerShown;

    public void ToggleCollapsed() => SetCollapsed(!collapsed);

    /// <summary>Folds the list away (the older desktop layout's STRUCTURE tab).</summary>
    public void SetCollapsed(bool fold)
    {
        if (collapsed == fold) return;
        collapsed = fold;
        if (collapsed) CancelDrag();
        viewport.gameObject.SetActive(!collapsed);
        UpdateScrollbar();
    }

    /// <summary>Kept for the older layout; it only records the choice.</summary>
    public void SetHeaderShown(bool shown) => headerShown = shown;

    public int VisibleCount => visible.Count;

    /// <summary>Row objects in the pool (for tests: stays near the number of rows in view).</summary>
    public int PoolSize => rows.Count;

    /// <summary>The visible rows' nodes, top to bottom (for tests).</summary>
    public IReadOnlyList<CarStructureNode> VisibleNodes => visible;

    /// <summary>True while a row's drag or the scrollbar scrolls the list.</summary>
    public bool Dragging
    {
        get
        {
            if (scrollbar.gameObject.activeInHierarchy && scrollbar.IsPressed) return true;
            for (int i = 0; i < rows.Count; i++)
                if (rows[i].ScrollDragging) return true;
            return false;
        }
    }

    /// <summary>Ends every press and drag on the list (no click) and stops a flick.</summary>
    public void CancelDrag()
    {
        for (int i = 0; i < rows.Count; i++) rows[i].CancelDrag();
        if (scrollbar.IsPressed) scrollbar.CancelPress();
        scroll.StopMovement();
    }

    /// <summary>A new tree from the explorer: everything closed except the vehicle.</summary>
    public void SetRoot(CarStructureNode node)
    {
        root = node;
        userOpen.Clear();
        userClosed.Clear();
        pathOpen.Clear();
        fitted.Clear();
        content.anchoredPosition = Vector2.zero;
        Flatten();
    }

    /// <summary>Opens the path to the selection, the assembly that is out and the levels that are apart.</summary>
    public void SyncPath(ICarExplorerModel model)
    {
        pathOpen.Clear();
        if (root != null) pathOpen.Add(root);
        if (model != null)
        {
            AddAncestors(model.Selected, false);
            AddAncestors(model.TakenOut, false);
            IReadOnlyList<CarStructureNode> path = model.OpenPath;
            if (path != null)
                for (int i = 0; i < path.Count; i++) AddAncestors(path[i], true);
        }
        // A path the visitor follows in the car overrides rows they closed by hand.
        foreach (CarStructureNode node in pathOpen) userClosed.Remove(node);
        Flatten();
    }

    private void AddAncestors(CarStructureNode node, bool includeSelf)
    {
        if (node == null) return;
        for (CarStructureNode n = includeSelf ? node : node.Parent; n != null; n = n.Parent) pathOpen.Add(n);
    }

    public bool IsExpanded(CarStructureNode node) =>
        node != null && !userClosed.Contains(node) && (userOpen.Contains(node) || pathOpen.Contains(node));

    public void Toggle(CarStructureNode node)
    {
        if (node == null || node.Children.Count == 0) return;
        if (IsExpanded(node))
        {
            userOpen.Remove(node);
            userClosed.Add(node);
        }
        else
        {
            userClosed.Remove(node);
            userOpen.Add(node);
        }
        Flatten();
    }

    private void Flatten()
    {
        visible.Clear();
        if (root != null) AddVisible(root);
        content.sizeDelta = new Vector2(0f, visible.Count * rowHeight);
        ClampScroll();
        Rebind(true);
        UpdateScrollbar();
    }

    private void AddVisible(CarStructureNode node)
    {
        // A system without parts on this car (CarSystems lists them all) is left out.
        if (node.Kind == CarNodeKind.System && node.Children.Count == 0) return;
        visible.Add(node);
        if (!IsExpanded(node)) return;
        List<CarStructureNode> children = node.Children;
        for (int i = 0; i < children.Count; i++) AddVisible(children[i]);
    }

    /// <summary>Called after the owner sized the tree: the list's height; grows the row pool to fill it.</summary>
    public void SetViewportHeight(float height)
    {
        viewportHeight = Mathf.Max(rowHeight, height);
        int needed = Mathf.CeilToInt(viewportHeight / rowHeight) + 1;
        while (rows.Count < needed)
        {
            rows.Add(CreateRow());
            rowIndex.Add(-1);
        }
        // A smaller viewport (a resized window, or a size seen for one frame while the canvas rescales) gives rows
        // back.
        while (rows.Count > needed)
        {
            int last = rows.Count - 1;
            Object.Destroy(rows[last].gameObject);
            rows.RemoveAt(last);
            rowIndex.RemoveAt(last);
        }
        ClampScroll();
        Rebind(true);
        UpdateScrollbar();
    }

    private void ClampScroll()
    {
        float max = Mathf.Max(0f, visible.Count * rowHeight - viewportHeight);
        Vector2 position = content.anchoredPosition;
        if (position.y > max || position.y < 0f)
        {
            content.anchoredPosition = new Vector2(position.x, Mathf.Clamp(position.y, 0f, max));
            scroll.velocity = Vector2.zero;
        }
    }

    /// <summary>Scrolls the node's row into view if it is outside it.</summary>
    public void Reveal(CarStructureNode node)
    {
        if (node == null) return;
        int index = visible.IndexOf(node);
        if (index < 0) return;
        float top = content.anchoredPosition.y;
        float rowTop = index * rowHeight;
        if (rowTop >= top && rowTop + rowHeight <= top + viewportHeight) return;
        float max = Mathf.Max(0f, visible.Count * rowHeight - viewportHeight);
        // Whole rows, so the list does not start with half a row.
        float target = Mathf.Round((rowTop - viewportHeight * 0.4f) / rowHeight) * rowHeight;
        content.anchoredPosition = new Vector2(0f, Mathf.Clamp(target, 0f, max));
        scroll.velocity = Vector2.zero;
        Rebind(false);
        if (scrollbar.gameObject.activeSelf) scrollbar.Refresh();
    }

    /// <summary>Every row's texts for the current language; row states for the current model.</summary>
    public void RefreshAll() => Rebind(true);

    // The scrollbar follows the list by itself (it listens to the same event).
    private void OnScrolled(Vector2 _) => Rebind(false);

    // The scrollbar shows only while the list is longer than its view, so no dead strip takes presses.
    private void UpdateScrollbar()
    {
        bool show = !collapsed && viewportHeight > 0f && visible.Count * rowHeight > viewportHeight + 1f;
        if (scrollbar.gameObject.activeSelf != show) scrollbar.gameObject.SetActive(show);
        if (show) scrollbar.Refresh();
    }

    private void Rebind(bool force)
    {
        if (rows.Count == 0) return;
        float top = Mathf.Max(0f, content.anchoredPosition.y);
        int first = Mathf.FloorToInt(top / rowHeight);
        int count = rows.Count;
        for (int i = 0; i < count; i++)
        {
            int index = first + i;
            int slot = index % count;
            CarExplorerHudRow row = rows[slot];
            if (index >= visible.Count)
            {
                // Deactivating first: the row tells the host its pointers left its node.
                if (row.gameObject.activeSelf) row.gameObject.SetActive(false);
                row.Node = null;
                rowIndex[slot] = -1;
                continue;
            }
            CarStructureNode node = visible[index];
            if (!force && rowIndex[slot] == index && row.Node == node) continue;
            rowIndex[slot] = index;
            CarStructureNode before = row.Node;
            if (!row.gameObject.activeSelf) row.gameObject.SetActive(true);
            row.Rect.anchoredPosition = new Vector2(0f, -index * rowHeight);
            Bind(row, node);
            // A row that moved under a resting pointer now shows another node: hover that one instead.
            if (before != node && before != null)
            {
                for (int p = 0; p < row.HoverCount; p++)
                {
                    CarExplorerHudPointerInfo pointer = row.HoverPointer(p);
                    OwnerHover(before, pointer, false);
                    OwnerHover(node, pointer, true);
                }
            }
        }
    }

    private void Bind(CarExplorerHudRow row, CarStructureNode node)
    {
        row.Node = node;
        bool uzbek = OwnerUzbek;
        bool branch = node.Children.Count > 0;
        float nameWidth = NameWidth(node);
        if (row.TextNode != node || row.TextUzbek != uzbek || !Mathf.Approximately(row.TextWidth, nameWidth))
        {
            row.TextNode = node;
            row.TextUzbek = uzbek;
            row.TextWidth = nameWidth;
            row.Name.text = Fitted(node, uzbek);
            row.Name.fontStyle = node.Kind == CarNodeKind.Vehicle ? FontStyles.Bold : FontStyles.Normal;
            if (branch) row.Count.SetText("{0}", node.PartCount);
            else row.Count.SetText(string.Empty);
        }
        if (row.TextDepth != node.Depth || row.HasChevron != branch)
        {
            row.TextDepth = node.Depth;
            row.HasChevron = branch;
            float x = IndentAt(node.Depth);
            row.Indent = x;
            if (row.Chevron.gameObject.activeSelf != branch) row.Chevron.gameObject.SetActive(branch);
            if (row.Bullet.gameObject.activeSelf == branch) row.Bullet.gameObject.SetActive(!branch);
            float centre = x + metrics.RowChevron * 0.5f;
            row.Chevron.rectTransform.anchoredPosition = new Vector2(centre, 0f);
            row.Bullet.rectTransform.anchoredPosition = new Vector2(centre, 0f);
            RectTransform name = row.Name.rectTransform;
            name.offsetMin = new Vector2(x + nameLead, 0f);
            name.offsetMax = new Vector2(-Trail(branch), 0f);
            RectTransform countRect = row.Count.rectTransform;
            countRect.sizeDelta = new Vector2(countWidth, rowHeight);
            countRect.anchoredPosition = new Vector2(-countRight, 0f);
            row.Count.enabled = branch && countWidth > 0f;
            row.StatusDot.rectTransform.anchoredPosition = new Vector2(-dotRight, 0f);
            row.DroppedMark.rectTransform.anchoredPosition =
                new Vector2(-(branch ? ringRightBranch : ringRightLeaf), 0f);
        }
        if (branch)
            row.Chevron.rectTransform.localEulerAngles = new Vector3(0f, 0f, IsExpanded(node) ? -90f : 0f);
        ApplyState(row);
    }

    /// <summary>Selection, marks, the open icon and the name's colour of a bound row.</summary>
    public void ApplyState(CarExplorerHudRow row)
    {
        CarStructureNode node = row.Node;
        if (node == null) return;
        ICarExplorerModel model = OwnerModel;
        bool selected = model != null && model.Selected == node;
        row.Selected = selected;
        bool active = model != null && (model.TakenOut == node || OwnerIsApart(node));
        if (row.StatusDot.enabled != active) row.StatusDot.enabled = active;
        bool dropped = model != null && model.IsDropped(node);
        if (row.DroppedMark.enabled != dropped) row.DroppedMark.enabled = dropped;
        bool open = OwnerCanOpen(node);
        row.HasOpen = open;
        if (row.OpenIcon.enabled != open) row.OpenIcon.enabled = open;

        // While something is isolated, rows outside its branch (not it, above it or under it) step back.
        CarStructureNode isolated = model != null ? model.IsolatedNode : null;
        bool outside = isolated != null && !IsSelfOrAncestor(isolated, node) && !IsSelfOrAncestor(node, isolated);
        Color colour = outside ? CarExplorerHudStyle.TextTertiaryGlass
            : selected || node.Kind != CarNodeKind.Part ? CarExplorerHudStyle.TextPrimary
            : CarExplorerHudStyle.TextSecondaryGlass;
        if (row.Name.color != colour) row.Name.color = colour;
    }

    private static bool IsSelfOrAncestor(CarStructureNode ancestor, CarStructureNode node)
    {
        for (CarStructureNode n = node; n != null; n = n.Parent)
            if (n == ancestor) return true;
        return false;
    }

    /// <summary>Re-applies selection and markers to the rows in view (after a selection or open-path change).</summary>
    public void RefreshStates()
    {
        for (int i = 0; i < rows.Count; i++)
        {
            CarExplorerHudRow row = rows[i];
            if (row.Node == null) continue;
            if (row.HasChevron)
            {
                float angle = IsExpanded(row.Node) ? -90f : 0f;
                row.Chevron.rectTransform.localEulerAngles = new Vector3(0f, 0f, angle);
            }
            ApplyState(row);
        }
    }

    /// <summary>The row currently showing the node, or null when it is scrolled out of view or collapsed.</summary>
    public CarExplorerHudRow FindRow(CarStructureNode node)
    {
        for (int i = 0; i < rows.Count; i++)
            if (rows[i].Node == node && rows[i].gameObject.activeSelf) return rows[i];
        return null;
    }

    // The chevron expands or collapses; the open icon takes the node out or apart; the name selects, and a second
    // press on the selected row shows its card.
    private void OnZoneClicked(CarExplorerHudRow row, CarExplorerHudRow.Zone zone)
    {
        CarStructureNode node = row.Node;
        if (node == null) return;
        switch (zone)
        {
            case CarExplorerHudRow.Zone.Chevron:
                Toggle(node);
                break;
            case CarExplorerHudRow.Zone.Open:
                OwnerOpen(node);
                break;
            default:
                ICarExplorerModel model = OwnerModel;
                if (model != null && model.Selected == node) OwnerShowCard(node);
                else OwnerSelect(node);
                break;
        }
    }

    private void OnPointerHover(CarExplorerHudRow row, CarExplorerHudPointerInfo pointer, bool hovered)
    {
        if (row.Node != null) OwnerHover(row.Node, pointer, hovered);
    }

    // The tree's owner, the panel's host.
    private ICarExplorerModel OwnerModel => host?.Model;

    private bool OwnerUzbek => host != null && host.Uzbek;

    private bool OwnerIsApart(CarStructureNode node) => host != null && host.IsApart(node);

    private bool OwnerCanOpen(CarStructureNode node) => host != null && host.CanOpen(node);

    private void OwnerHover(CarStructureNode node, CarExplorerHudPointerInfo pointer, bool hovered) =>
        host?.HoverNode(node, pointer, hovered);

    private void OwnerSelect(CarStructureNode node) => host?.SelectNode(node);

    private void OwnerShowCard(CarStructureNode node) => host?.ShowCard(node);

    private void OwnerOpen(CarStructureNode node) => host?.OpenNode(node);

    private CarExplorerHudRow CreateRow()
    {
        CarExplorerHudRow row = CarExplorerHudRow.Create("Row", content);
        row.Scroll = scroll;
        row.ZoneClicked = onZoneClicked;
        row.PointerHover = onPointerHover;
        row.ApplyMetrics(metrics);
        row.gameObject.SetActive(false);
        return row;
    }
}
