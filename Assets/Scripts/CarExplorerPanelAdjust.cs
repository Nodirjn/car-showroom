using System.Collections.Generic;
using TMPro;
using UnityEngine;

/// <summary>
/// The panel's Adjust page: six tiles (Explode, X-ray, Isolate, Take out or Take apart, Place in front of me, and
/// Inspect on the desktop or Return parts in XR), the Expand and Rotate sliders, the card's excerpt line and four
/// pills (Collapse, Put back, Reset pose, Reset all). The sixth tile follows the platform (ICarExplorerHudHost.IsXr),
/// not the sizes: the floating desktop panel has the XR sizes and Inspect. Every enabled and selected state is the
/// model's (a toggle shows the new state after the next refresh, never a guess). A slider drag is one gesture of the
/// model: BeginAdjust on the press and every frame while held, the setter on every new value, EndAdjust on every way
/// the drag ends.
/// </summary>
internal sealed class CarExplorerPanelAdjust
{
    private const int TileCount = 6;
    private const int PillCount = 4;
    private const int ExplodeTile = 0, XRayTile = 1, IsolateTile = 2, OpenTile = 3, PlaceTile = 4, SixthTile = 5;
    private const int CollapsePill = 0, PutBackPill = 1, ResetPosePill = 2, ResetAllPill = 3;

    // Magnetic values while dragging: Expand at none and full; Rotate at straight, a quarter and half a turn.
    private static readonly float[] ExpandDetents = { 0f, 1f };
    private static readonly float[] ExpandRanges = { 0.03f, 0.03f };
    private static readonly float[] RotateDetents = { 0f, -180f, -90f, 90f, 180f };
    private static readonly float[] RotateRanges = { 4f, 3f, 3f, 3f, 3f };

    private readonly ICarExplorerHudHost host;
    private readonly RectTransform root;
    private readonly CarExplorerHudButton[] tiles = new CarExplorerHudButton[TileCount];
    private readonly CarExplorerHudButton[] pills = new CarExplorerHudButton[PillCount];
    private readonly RectTransform slidersRoot;
    private readonly Canvas slidersCanvas;
    private readonly CarExplorerHudSlider expand;
    private readonly CarExplorerHudSlider rotate;
    private readonly TextMeshProUGUI excerpt;
    private CarExplorerHudMetrics metrics;
    private Vector2 size;
    private HudSnapshot last;
    private Camera seenCamera;

    // The model each running gesture began on, so its end reaches that model even after an unbind; and the
    // taken-out assembly the Rotate press was made on.
    private ICarExplorerModel expandModel;
    private ICarExplorerModel rotateModel;
    private CarStructureNode rotatePressNode;

    // What the texts and values were last set for.
    private bool textsValid;
    private bool textUzbek;
    private bool openTakesOut = true;
    private bool sixthExit;
    private bool sixthBounds;
    private bool valuesValid;
    private CarStructureNode excerptNode;
    private bool excerptUzbek;
    private bool excerptValid;

    // Layout, per metrics.
    private float slidersTop;
    private float excerptTop;
    private float excerptHeight;
    private float pillsTop;

    /// <summary>`pageRoot` has its own Canvas.</summary>
    public CarExplorerPanelAdjust(ICarExplorerHudHost host, RectTransform pageRoot)
    {
        this.host = host;
        root = pageRoot;
        CarExplorerPageKit.NestedCanvas(root);

        tiles[ExplodeTile] = CreateTile("Explode", "explode", CarExplorerHudText.ViewButtons[2], OnExplode);
        tiles[XRayTile] = CreateTile("X-ray", "xray", CarExplorerHudText.ViewButtons[1], OnXRay);
        tiles[IsolateTile] = CreateTile("Isolate", "isolate", CarExplorerHudText.Isolate, OnIsolate);
        tiles[OpenTile] = CreateTile("Take Out", "takeout", CarExplorerHudText.TakeOut, OnOpen);
        tiles[PlaceTile] = CreateTile("Place In Front", "place", CarExplorerHudText.PlaceInFront, OnPlace);
        tiles[SixthTile] = CreateTile("Inspect", "focus", CarExplorerHudText.Inspect, OnSixth);

        // Both slider rows on one nested canvas: a drag re-batches only them.
        slidersRoot = CarExplorerPageKit.Rect("Sliders", root);
        slidersCanvas = CarExplorerPageKit.NestedCanvas(slidersRoot);
        expand = CarExplorerHudSlider.Create("Expand", slidersRoot, false);
        expand.Min = 0f;
        expand.Max = 1f;
        expand.Quantum = 0.01f;
        expand.DisplayScale = 100f;
        expand.ValueFormat = "{0}%";
        expand.SetDetents(ExpandDetents, ExpandRanges);
        expand.DragBegan = OnExpandBegan;
        expand.ValueChanging = OnExpandChanging;
        expand.DragEnded = OnExpandEnded;
        rotate = CarExplorerHudSlider.Create("Rotate", slidersRoot, true);
        rotate.Min = -180f;
        rotate.Max = 180f;
        rotate.Quantum = 1f;
        rotate.DisplayScale = 1f;
        rotate.ValueFormat = "{0}\u00B0";
        rotate.SetDetents(RotateDetents, RotateRanges);
        rotate.DragBegan = OnRotateBegan;
        rotate.ValueChanging = OnRotateChanging;
        rotate.DragEnded = OnRotateEnded;

        excerpt = CarExplorerHudStyle.Text("Excerpt", root, CarExplorerHudStyle.LabelSize,
            CarExplorerHudStyle.TextSecondaryGlass, FontStyles.Normal, TextAlignmentOptions.MidlineLeft);

        pills[CollapsePill] = CreatePill("Collapse", CarExplorerHudText.Collapse, OnCollapse);
        pills[PutBackPill] = CreatePill("Put Back", CarExplorerHudText.PutBack, OnPutBack);
        pills[ResetPosePill] = CreatePill("Reset Pose", CarExplorerHudText.ResetPose, OnResetPose);
        pills[ResetAllPill] = CreatePill("Reset All", CarExplorerHudText.ResetAll, OnResetAll);

        ApplyMetrics(CarExplorerHudMetrics.Pointer);
        Stale = true;
    }

    private CarExplorerHudButton CreateTile(string name, string icon, HudString label, System.Action clicked)
    {
        CarExplorerHudButton tile = CarExplorerHudButton.CreateTile(name, root, CarExplorerHudStyle.Icon(icon),
            label.English);
        tile.Clicked = clicked;
        return tile;
    }

    private CarExplorerHudButton CreatePill(string name, HudString label, System.Action clicked)
    {
        CarExplorerHudButton pill = CarExplorerHudButton.CreatePill(name, root, label.English, false);
        pill.Clicked = clicked;
        return pill;
    }

    public bool Stale { get; set; }

    /// <summary>True while the Expand or the Rotate slider is dragged.</summary>
    public bool DragActive => expand.Dragging || rotate.Dragging;

    public float PreferredHeight { get; private set; }

    public void ApplyMetrics(in CarExplorerHudMetrics value)
    {
        metrics = value;
        bool xr = value.Xr;
        for (int i = 0; i < TileCount; i++) tiles[i].ApplyMetrics(value);
        for (int i = 0; i < PillCount; i++) pills[i].ApplyMetrics(value);
        expand.ApplyMetrics(value);
        rotate.ApplyMetrics(value);
        excerpt.fontSize = value.ExcerptSize;
        // Slot 6 is the platform's own tool: the inspect camera on the desktop, parts left in the air in XR.
        CarExplorerPageKit.SetSprite(tiles[SixthTile].Icon, CarExplorerHudStyle.Icon(host.IsXr ? "return" : "focus"));

        // The rows of the page, top to bottom: tiles, the two sliders, the excerpt, the pills.
        float tilesBottom = value.TileHeight * 2f + value.TileGapY;
        slidersTop = tilesBottom + (xr ? 16f : 12f);
        float slidersBottom = slidersTop + value.SliderRowHeight * 2f + value.SliderGap;
        excerptTop = slidersBottom + (xr ? 12f : 8f);
        excerptHeight = CarExplorerPageKit.Pick(value, 24f, 20f, 18f);
        pillsTop = excerptTop + excerptHeight + CarExplorerPageKit.Pick(value, 12f, 12f, 10f);
        int columns = Mathf.Max(1, value.PillColumns);
        int pillRows = (PillCount + columns - 1) / columns;
        PreferredHeight = pillsTop + pillRows * value.PillHeight + (pillRows - 1) * value.PillGapY;

        textsValid = false;
        valuesValid = false;
        excerptValid = false;
        // The page is as wide as the content column; the panel lays it out again with its height.
        Layout(new Vector2(value.ContentWidth, size.y));
        Stale = true;
    }

    public void Layout(Vector2 value)
    {
        float width = value.x > 0f ? value.x : metrics.ContentWidth;
        size = new Vector2(width, value.y);
        for (int i = 0; i < TileCount; i++)
        {
            int column = i % 3, row = i / 3;
            CarExplorerPageKit.Place(tiles[i], column * (metrics.TileWidth + metrics.TileGapX),
                row * (metrics.TileHeight + metrics.TileGapY), metrics.TileWidth, metrics.TileHeight);
        }
        float rowHeight = metrics.SliderRowHeight;
        CarExplorerPageKit.Place(slidersRoot, 0f, slidersTop, width, rowHeight * 2f + metrics.SliderGap);
        CarExplorerPageKit.Place(expand, 0f, 0f, width, rowHeight);
        CarExplorerPageKit.Place(rotate, 0f, rowHeight + metrics.SliderGap, width, rowHeight);
        CarExplorerPageKit.Place(excerpt, 0f, excerptTop, width, excerptHeight);
        int columns = Mathf.Max(1, metrics.PillColumns);
        for (int i = 0; i < PillCount; i++)
        {
            int column = i % columns, row = i / columns;
            CarExplorerPageKit.Place(pills[i], column * (metrics.PillWidth + metrics.PillGapX),
                pillsTop + row * (metrics.PillHeight + metrics.PillGapY), metrics.PillWidth, metrics.PillHeight);
        }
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
        if ((changes & (HudChange.Language | HudChange.Metrics)) != 0 || !textsValid) ApplyTexts();
        ApplyStates(model, changes);
        ApplyValues(model);
        UpdateExcerpt(model);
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
            if (slidersCanvas != null) slidersCanvas.worldCamera = view;
        }
        // A slider whose hand or controller went away ends its gesture before the heartbeat could keep it alive.
        CarExplorerHudControl.ReleaseLostPointers();
        // The gesture's heartbeat: while a slider is held the model keeps it running (and the fill catches up).
        if (expand.Dragging) Heartbeat(expand, expandModel, CarExplorerAdjust.Expand);
        if (rotate.Dragging) Heartbeat(rotate, rotateModel, CarExplorerAdjust.Rotate);
    }

    public void CancelInteraction()
    {
        if (expand.Dragging) expand.CancelPress();
        if (rotate.Dragging) rotate.CancelPress();
        // A gesture whose drag already ended without telling the page still ends on the model.
        if (expandModel != null) OnExpandEnded();
        if (rotateModel != null) OnRotateEnded();
    }

    // ------------------------------------------------------------------ states

    private void ApplyTexts()
    {
        bool uzbek = host.Uzbek;
        textUzbek = uzbek;
        textsValid = true;
        float tileLabel = metrics.TileWidth - 16f;
        tiles[ExplodeTile].SetLabel(CarExplorerHudText.ViewButtons[2].Get(uzbek), tileLabel);
        tiles[XRayTile].SetLabel(CarExplorerHudText.ViewButtons[1].Get(uzbek), tileLabel);
        tiles[IsolateTile].SetLabel(CarExplorerHudText.Isolate.Get(uzbek), tileLabel);
        tiles[OpenTile].SetLabel((openTakesOut ? CarExplorerHudText.TakeOut : CarExplorerHudText.TakeApart)
            .Get(uzbek), tileLabel);
        tiles[PlaceTile].SetLabel(CarExplorerHudText.PlaceInFront.Get(uzbek), tileLabel);
        tiles[SixthTile].SetLabel(SixthLabel.Get(uzbek), tileLabel);
        expand.SetLabel(CarExplorerHudText.Expand.Get(uzbek));
        rotate.SetLabel(CarExplorerHudText.Rotate.Get(uzbek));
        float pillLabel = metrics.PillWidth - 24f;
        pills[CollapsePill].SetLabel(CarExplorerHudText.Collapse.Get(uzbek), pillLabel);
        pills[PutBackPill].SetLabel(CarExplorerHudText.PutBack.Get(uzbek), pillLabel);
        pills[ResetPosePill].SetLabel(CarExplorerHudText.ResetPose.Get(uzbek), pillLabel);
        pills[ResetAllPill].SetLabel(CarExplorerHudText.ResetAll.Get(uzbek), pillLabel);
        excerptValid = false;
    }

    private HudString SixthLabel => host.IsXr ? CarExplorerHudText.ReturnParts
        : sixthExit ? CarExplorerHudText.ExitInspect : CarExplorerHudText.Inspect;

    private void ApplyStates(ICarExplorerModel model, HudChange changes)
    {
        CarExplorerView view = model.View;
        CarStructureNode selected = model.Selected;
        bool exploded = view == CarExplorerView.Exploded;

        // Explode off needs SetExplodeAmount, which a level move refuses.
        SetTile(ExplodeTile, !exploded || model.CanExpand, exploded);
        SetTile(XRayTile, true, view == CarExplorerView.XRay);
        SetTile(IsolateTile, model.CanIsolate, model.IsIsolated);
        SetTile(OpenTile, host.CanOpen(selected), false);
        SetTile(PlaceTile, model.CanPlaceInFront, false);

        // Take out while the node's assembly is in the car, else Take apart.
        bool takesOut = CarExplorerPanelExplore.TakesOut(model, selected);
        if (takesOut != openTakesOut)
        {
            openTakesOut = takesOut;
            tiles[OpenTile].SetLabel((takesOut ? CarExplorerHudText.TakeOut : CarExplorerHudText.TakeApart)
                .Get(textUzbek), metrics.TileWidth - 16f);
            Sprite icon = CarExplorerHudStyle.Icon(takesOut ? "takeout" : "explode");
            CarExplorerPageKit.SetSprite(tiles[OpenTile].Icon, icon);
        }

        if (host.IsXr)
        {
            SetTile(SixthTile, model.DroppedCount > 0, false);
        }
        else
        {
            bool inspecting = InspectTarget(model) != null;
            // Bounds only when the selection, the inspect camera or what is drawn changed (not on a slider value).
            const HudChange bounds = HudChange.Root | HudChange.Path | HudChange.Selection | HudChange.Inspect |
                                     HudChange.View | HudChange.Isolate | HudChange.Dropped | HudChange.Metrics;
            if ((changes & bounds) != 0)
                sixthBounds = selected != null && model.TryGetNodeBounds(selected, out _);
            SetTile(SixthTile, inspecting || sixthBounds, inspecting);
            if (inspecting != sixthExit)
            {
                sixthExit = inspecting;
                tiles[SixthTile].SetLabel(SixthLabel.Get(textUzbek), metrics.TileWidth - 16f);
            }
        }

        SetSliderEnabled(expand, model.CanExpand);
        // The Rotate press that moves the assembly to a place with room to turn keeps its drag through that move.
        if (!RotateWaitsForRoom(model)) SetSliderEnabled(rotate, model.CanRotateTakenOut);

        pills[CollapsePill].Interactable = PathCount(model) > 0;
        pills[PutBackPill].Interactable = model.TakenOut != null;
        pills[ResetPosePill].Interactable = model.CanResetPose;
        pills[ResetAllPill].Interactable = view != CarExplorerView.Normal || model.TakenOut != null ||
                                           selected != null || model.IsIsolated || model.DroppedCount > 0 ||
                                           model.SectionActive;
    }

    // The open path's length (the list may be null before the tree is built).
    private static int PathCount(ICarExplorerModel model)
    {
        IReadOnlyList<CarStructureNode> path = model.OpenPath;
        return path != null ? path.Count : 0;
    }

    private void SetTile(int index, bool enabled, bool selected)
    {
        CarExplorerHudButton tile = tiles[index];
        tile.Interactable = enabled;
        tile.Selected = selected;
    }

    // Rotate's own press asked for room to turn and the model is still moving the same assembly there: the press
    // stays, the heartbeat goes on, and the turn follows the finger once the model takes it (a late start catches
    // up). A refused move ends with nothing moving, and the next refresh cancels the press as usual.
    private bool RotateWaitsForRoom(ICarExplorerModel model) =>
        rotate.Dragging && ReferenceEquals(model, rotateModel) && !model.CanRotateTakenOut && model.IsMoving &&
        model.View != CarExplorerView.Exploded && model.TakenOut != null && model.TakenOut == rotatePressNode;

    // A slider the model no longer allows while it is dragged ends its gesture first (EndAdjust, the model's value).
    private static void SetSliderEnabled(CarExplorerHudSlider slider, bool enabled)
    {
        if (!enabled && slider.Dragging) slider.CancelPress();
        slider.Interactable = enabled;
    }

    // The model's values on the sliders; a slider being dragged shows the model's read-back from its own events.
    private void ApplyValues(ICarExplorerModel model)
    {
        bool force = !valuesValid;
        valuesValid = true;
        if (!expand.Dragging) ShowValue(expand, model.ExplodeAmount, force);
        if (!rotate.Dragging) ShowValue(rotate, model.TakenOutYaw, force);
    }

    private static void ShowValue(CarExplorerHudSlider slider, float value, bool force)
    {
        if (force || !Mathf.Approximately(slider.Value, value)) slider.SetValue(value);
    }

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

    // The node the inspect camera frames, or null (never in XR).
    private static CarStructureNode InspectTarget(ICarExplorerModel model) =>
        CarExplorerInspect.Active && !model.IsXr ? CarExplorerInspect.Target : null;

    // ------------------------------------------------------------------ tiles and pills

    private void OnExplode()
    {
        ICarExplorerModel model = host.Model;
        if (model == null) return;
        if (model.View == CarExplorerView.Exploded) model.SetExplodeAmount(0f);
        else model.SetView(CarExplorerView.Exploded);
    }

    private void OnXRay()
    {
        ICarExplorerModel model = host.Model;
        if (model == null) return;
        model.SetView(model.View == CarExplorerView.XRay ? CarExplorerView.Normal : CarExplorerView.XRay);
    }

    private void OnIsolate()
    {
        ICarExplorerModel model = host.Model;
        if (model != null) model.SetIsolated(!model.IsIsolated);
    }

    private void OnOpen()
    {
        ICarExplorerModel model = host.Model;
        if (model == null) return;
        CarStructureNode node = model.Selected;
        if (node != null && host.CanOpen(node)) model.Open(node);
    }

    private void OnPlace()
    {
        ICarExplorerModel model = host.Model;
        if (model != null && model.CanPlaceInFront) model.PlaceInFrontOfVisitor();
    }

    private void OnSixth()
    {
        ICarExplorerModel model = host.Model;
        if (model == null) return;
        if (host.IsXr)
        {
            model.ReturnDroppedParts();
            return;
        }
        if (model.IsXr) return;
        if (InspectTarget(model) != null)
        {
            CarExplorerInspect.RequestExit();
            return;
        }
        CarStructureNode node = host.CardNode;
        if (node != null) CarExplorerInspect.Request(node);
    }

    private void OnCollapse()
    {
        ICarExplorerModel model = host.Model;
        if (model == null) return;
        int count = PathCount(model);
        if (count == 0) return;
        int index = host.IndexInOpenPath(model.Selected);
        model.CloseTo(index >= 0 ? index : count - 1);
    }

    private void OnPutBack()
    {
        ICarExplorerModel model = host.Model;
        if (model != null && model.TakenOut != null) model.PutBack();
    }

    private void OnResetPose()
    {
        ICarExplorerModel model = host.Model;
        if (model != null) model.ResetPose();
    }

    private void OnResetAll()
    {
        ICarExplorerModel model = host.Model;
        if (model != null) model.ResetAll();
    }

    // ------------------------------------------------------------------ slider gestures

    private void OnExpandBegan()
    {
        expandModel = host.Model;
        if (expandModel != null) expandModel.BeginAdjust(CarExplorerAdjust.Expand);
    }

    private void OnExpandChanging(float value)
    {
        ICarExplorerModel model = expandModel;
        if (model == null) return;
        model.SetExplodeAmount(value);
        expand.SetValue(model.ExplodeAmount);
    }

    private void OnExpandEnded()
    {
        ICarExplorerModel model = expandModel;
        expandModel = null;
        if (model == null) return;
        model.EndAdjust();
        expand.SetValue(model.ExplodeAmount);
    }

    private void OnRotateBegan()
    {
        rotateModel = host.Model;
        rotatePressNode = rotateModel != null ? rotateModel.TakenOut : null;
        if (rotateModel != null) rotateModel.BeginAdjust(CarExplorerAdjust.Rotate);
    }

    private void OnRotateChanging(float value)
    {
        ICarExplorerModel model = rotateModel;
        if (model == null) return;
        model.SetTakenOutYaw(value);
        rotate.SetValue(model.TakenOutYaw);
    }

    private void OnRotateEnded()
    {
        ICarExplorerModel model = rotateModel;
        rotateModel = null;
        rotatePressNode = null;
        if (model == null) return;
        model.EndAdjust();
        rotate.SetValue(model.TakenOutYaw);
    }

    // Every frame while held: the gesture goes on, and a value the model refused earlier (a gesture that started
    // late) is sent again until the model holds the finger's value.
    private static void Heartbeat(CarExplorerHudSlider slider, ICarExplorerModel model, CarExplorerAdjust kind)
    {
        if (model == null) return;
        model.BeginAdjust(kind);
        bool expanding = kind == CarExplorerAdjust.Expand;
        float kept = expanding ? model.ExplodeAmount : model.TakenOutYaw;
        float finger = slider.DragValue;
        if (Mathf.Abs(kept - finger) >= slider.Quantum * 0.5f)
        {
            if (expanding) model.SetExplodeAmount(finger);
            else model.SetTakenOutYaw(finger);
            kept = expanding ? model.ExplodeAmount : model.TakenOutYaw;
        }
        if (!Mathf.Approximately(slider.Value, kept)) slider.SetValue(kept);
    }
}
