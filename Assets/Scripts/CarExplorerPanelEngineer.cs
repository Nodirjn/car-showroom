using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// The panel's Engineer page, top to bottom: three tiles (Callouts, Assemble, Disassemble); the assembly sequence's
/// caption ("Stage 3 of 8: Powertrain", or the number of stages while none plays) over its progress bar (a slider's
/// track and fill that take no pointer, shown only while a sequence plays); the section block (the Section tile, the
/// Length | Width | Height segment and the Cut at slider beside it); and the engineering data of the card's node (the
/// vehicle with nothing selected): its estimated mass (the vehicle's as modelled parts, dry), its parts, its material
/// (for a part without one, the class the estimate assumed) or systems, and its heaviest unit or its share of the
/// unit above, on hairline rows like the card's facts. Every enabled and selected state is the model's (the Callouts tile shows the
/// HUD's switch); the assembly and section controls stay disabled while the model cannot play or cut. The Cut at
/// slider is one gesture of the model, as Expand is: BeginAdjust(Section) on the press and every frame while held, the
/// setter on every new value, EndAdjust on every way the drag ends. A mass the model is still measuring shows as
/// "measuring..." and is asked for again each frame while the page shows.
/// </summary>
internal sealed class CarExplorerPanelEngineer
{
    private const int FactRowCount = 4;
    // HudSnapshot.Abilities bits of CanPlayAssembly and CanSection.
    private const int AbilityAssembly = 64;
    private const int AbilitySection = 128;
    private const HudChange DataChanges = HudChange.Root | HudChange.Language | HudChange.Selection |
                                          HudChange.Inspect | HudChange.Metrics;
    private const HudChange ControlChanges = HudChange.Engineer | HudChange.Abilities | HudChange.Language |
                                             HudChange.Root | HudChange.Metrics;

    // Magnetic values of the Cut at slider: the ends and the middle of the car.
    private static readonly float[] CutDetents = { 0f, 0.5f, 1f };
    private static readonly float[] CutRanges = { 0.02f, 0.02f, 0.02f };

    private readonly ICarExplorerHudHost host;
    private readonly RectTransform root;
    private readonly CarExplorerHudButton calloutsTile;
    private readonly CarExplorerHudButton assembleTile;
    private readonly CarExplorerHudButton disassembleTile;
    private readonly TextMeshProUGUI stageText;
    private readonly Image progressTrack;
    private readonly Image progressFill;
    private readonly CarExplorerHudButton sectionTile;
    private readonly CarExplorerHudButton[] axisSegments = new CarExplorerHudButton[3];
    private readonly RectTransform sliderRoot;
    private readonly Canvas sliderCanvas;
    private readonly CarExplorerHudSlider cut;
    private readonly TextMeshProUGUI dataCaption;
    private readonly Image[] factRules = new Image[FactRowCount];
    private readonly TextMeshProUGUI[] factCaptions = new TextMeshProUGUI[FactRowCount];
    private readonly TextMeshProUGUI[] factValues = new TextMeshProUGUI[FactRowCount];
    private CarExplorerHudMetrics metrics;
    private Vector2 size;
    private HudSnapshot last;
    private Camera seenCamera;
    // The model the running Cut at gesture began on, so its end reaches that model even after an unbind.
    private ICarExplorerModel cutModel;

    // What the texts were last set for.
    private bool textsValid;
    private bool textUzbek;
    private int shownStage = int.MinValue;
    private int shownStageCount = -1;
    private bool shownStageUzbek;
    private float shownProgress = -1f;
    private bool valuesValid;
    // The data's node and language, and whether a mass it shows is still being measured.
    private CarStructureNode dataNode;
    private bool dataUzbek;
    private bool dataValid;
    private bool dataPending;
    private int factCount;

    // Layout, per metrics.
    private float stageTop;
    private float stageHeight;
    private float barTop;
    private float barHeight;
    private float sectionTop;
    private float sectionHeight;
    private float segmentHeight;
    private float sliderHeight;
    private float captionTop;
    private float captionHeight;
    private float factsTop;
    private float factRowHeight;
    private float factRule;
    private float factCaptionWidth;

    /// <summary>`pageRoot` has its own Canvas.</summary>
    public CarExplorerPanelEngineer(ICarExplorerHudHost host, RectTransform pageRoot)
    {
        this.host = host;
        root = pageRoot;
        CarExplorerPageKit.NestedCanvas(root);

        calloutsTile = CreateTile("Callouts", "callouts", CarExplorerHudText.Callouts,
            () => host.SetCalloutsOn(!host.CalloutsOn));
        assembleTile = CreateTile("Assemble", "assemble", CarExplorerHudText.Assemble, () => OnPlay(true));
        disassembleTile = CreateTile("Disassemble", "disassemble", CarExplorerHudText.Disassemble,
            () => OnPlay(false));

        stageText = CarExplorerHudStyle.Text("Stage", root, CarExplorerHudStyle.LabelSize,
            CarExplorerHudStyle.TextSecondaryGlass, FontStyles.Normal, TextAlignmentOptions.MidlineLeft);
        // The progress bar: a slider's track and fill, with no raycast target (it only shows the sequence).
        progressTrack = CarExplorerHudStyle.Image("Progress", root, CarExplorerHudStyle.Capsule(8f),
            CarExplorerHudStyle.TrackFill);
        progressFill = CarExplorerHudStyle.Image("Fill", progressTrack.rectTransform, CarExplorerHudStyle.Capsule(8f),
            CarExplorerHudStyle.SliderFill);
        RectTransform fillRect = progressFill.rectTransform;
        fillRect.anchorMin = new Vector2(0f, 0f);
        fillRect.anchorMax = new Vector2(0f, 1f);
        fillRect.pivot = new Vector2(0f, 0.5f);
        fillRect.anchoredPosition = Vector2.zero;
        fillRect.sizeDelta = Vector2.zero;
        progressFill.enabled = false;
        CarExplorerPageKit.SetActive(progressTrack, false);

        sectionTile = CreateTile("Section", "section", CarExplorerHudText.Section, OnSection);
        for (int i = 0; i < axisSegments.Length; i++)
        {
            var axis = (CarExplorerSectionAxis)i;
            axisSegments[i] = CarExplorerHudButton.Create("Axis " + axis, root, CarExplorerHudButton.Variant.Segment,
                CarExplorerHudText.SectionAxes[i].English, CarExplorerHudStyle.LabelSize, null, 16);
            axisSegments[i].Clicked = () => host.Model?.SetSectionAxis(axis);
        }
        // The slider on its own nested canvas: a drag re-batches only it.
        sliderRoot = CarExplorerPageKit.Rect("Cut", root);
        sliderCanvas = CarExplorerPageKit.NestedCanvas(sliderRoot);
        cut = CarExplorerHudSlider.Create("Cut At", sliderRoot, false);
        cut.Min = 0f;
        cut.Max = 1f;
        cut.Quantum = 0.01f;
        cut.DisplayScale = 100f;
        cut.ValueFormat = "{0}%";
        cut.SetDetents(CutDetents, CutRanges);
        cut.DragBegan = OnCutBegan;
        cut.ValueChanging = OnCutChanging;
        cut.DragEnded = OnCutEnded;

        // The data: a caption, then rows of a caption (blue capitals) and a value, each on a hairline.
        dataCaption = CarExplorerPageKit.Caption("Data", root);
        for (int i = 0; i < FactRowCount; i++)
        {
            factRules[i] = CarExplorerHudStyle.Image("Rule " + i, root, CarExplorerHudStyle.Rounded(2),
                CarExplorerHudStyle.GlassDivider);
            factCaptions[i] = CarExplorerPageKit.Caption("Caption " + i, root);
            factCaptions[i].fontStyle = FontStyles.Bold | FontStyles.UpperCase;
            factValues[i] = CarExplorerHudStyle.Text("Value " + i, root, CarExplorerHudStyle.LabelSize,
                CarExplorerHudStyle.TextPrimary, FontStyles.Normal, TextAlignmentOptions.MidlineLeft);
        }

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

    public bool Stale { get; set; }

    /// <summary>True while the Cut at slider is dragged.</summary>
    public bool DragActive => cut.Dragging;

    public float PreferredHeight { get; private set; }

    public void ApplyMetrics(in CarExplorerHudMetrics value)
    {
        metrics = value;
        bool xr = value.Xr;
        calloutsTile.ApplyMetrics(value);
        assembleTile.ApplyMetrics(value);
        disassembleTile.ApplyMetrics(value);
        sectionTile.ApplyMetrics(value);
        for (int i = 0; i < axisSegments.Length; i++) axisSegments[i].ApplyMetrics(value);
        // The slider shares its row with the Section tile: a narrower label column leaves the track its length.
        cut.LabelWidth = CarExplorerPageKit.Pick(value, 140f, 96f, 88f);
        cut.ApplyMetrics(value);
        stageText.fontSize = CarExplorerPageKit.Pick(value, 16f, 15f, 14f);
        dataCaption.fontSize = value.CaptionSize;
        float factsSize = xr ? Mathf.Max(value.FactsSize, 16f) : value.FactsSize;
        for (int i = 0; i < FactRowCount; i++)
        {
            factCaptions[i].fontSize = value.CaptionSize;
            factValues[i].fontSize = factsSize;
        }

        // The rows of the page, top to bottom: tiles, the sequence's caption and bar, the section block, the data.
        float tilesBottom = value.TileHeight;
        stageTop = tilesBottom + CarExplorerPageKit.Pick(value, 10f, 8f, 6f);
        stageHeight = CarExplorerPageKit.Pick(value, 24f, 20f, 18f);
        barTop = stageTop + stageHeight + (xr ? 4f : 2f);
        barHeight = xr ? 10f : 6f;
        progressTrack.sprite = CarExplorerHudStyle.Capsule(barHeight);
        progressFill.sprite = CarExplorerHudStyle.Capsule(barHeight);
        sectionTop = barTop + barHeight + CarExplorerPageKit.Pick(value, 16f, 12f, 10f);
        segmentHeight = value.SegmentHeight;
        sliderHeight = value.SliderRowHeight;
        // The Section tile is as tall as the segment over the slider, and never shorter than a tile.
        sectionHeight = Mathf.Max(value.TileHeight, segmentHeight + sliderHeight);
        captionTop = sectionTop + sectionHeight + CarExplorerPageKit.Pick(value, 16f, 12f, 10f);
        captionHeight = xr ? 20f : 18f;
        factsTop = captionTop + captionHeight + (xr ? 6f : 4f);
        factRowHeight = CarExplorerPageKit.Pick(value, 36f, 30f, 28f);
        factRule = xr ? 2f : 1f;
        factCaptionWidth = CarExplorerPageKit.Pick(value, 168f, 112f, 100f);
        PreferredHeight = factsTop + FactRowCount * factRowHeight;

        textsValid = false;
        valuesValid = false;
        dataValid = false;
        shownStage = int.MinValue;
        shownProgress = -1f;
        // The page is as wide as the content column; the panel lays it out again with its height.
        Layout(new Vector2(value.ContentWidth, size.y));
        Stale = true;
    }

    public void Layout(Vector2 value)
    {
        float width = value.x > 0f ? value.x : metrics.ContentWidth;
        size = new Vector2(width, value.y);
        float tileWidth = metrics.TileWidth, gapX = metrics.TileGapX;
        CarExplorerPageKit.Place(calloutsTile, 0f, 0f, tileWidth, metrics.TileHeight);
        CarExplorerPageKit.Place(assembleTile, tileWidth + gapX, 0f, tileWidth, metrics.TileHeight);
        CarExplorerPageKit.Place(disassembleTile, 2f * (tileWidth + gapX), 0f, tileWidth, metrics.TileHeight);

        CarExplorerPageKit.Place(stageText, 0f, stageTop, width, stageHeight);
        CarExplorerPageKit.Place(progressTrack, 0f, barTop, width, barHeight);
        shownProgress = -1f;

        CarExplorerPageKit.Place(sectionTile, 0f, sectionTop, tileWidth, sectionHeight);
        float right = tileWidth + gapX;
        float rightWidth = Mathf.Max(0f, width - right);
        float segmentGap = metrics.Xr ? 8f : 6f;
        float segment = (rightWidth - segmentGap * (axisSegments.Length - 1)) / axisSegments.Length;
        for (int i = 0; i < axisSegments.Length; i++)
            CarExplorerPageKit.Place(axisSegments[i], right + i * (segment + segmentGap), sectionTop, segment,
                segmentHeight);
        CarExplorerPageKit.Place(sliderRoot, right, sectionTop + sectionHeight - sliderHeight, rightWidth,
            sliderHeight);
        CarExplorerPageKit.Place(cut, 0f, 0f, rightWidth, sliderHeight);

        CarExplorerPageKit.Place(dataCaption, 0f, captionTop, width, captionHeight);
        float pad = metrics.Xr ? 4f : 2f;
        for (int i = 0; i < FactRowCount; i++)
        {
            float y = factsTop + i * factRowHeight;
            CarExplorerPageKit.Place(factRules[i], 0f, y, width, factRule);
            CarExplorerPageKit.Place(factCaptions[i], pad, y + factRule, factCaptionWidth - 8f,
                factRowHeight - factRule);
            CarExplorerPageKit.Place(factValues[i], pad + factCaptionWidth, y + factRule,
                Mathf.Max(0f, width - factCaptionWidth - pad * 2f), factRowHeight - factRule);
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
        if ((changes & ControlChanges) != 0 || !valuesValid) ApplyControls(model, state);
        if ((changes & DataChanges) != 0 || !dataValid) ApplyData(model);
    }

    public void Tick(float deltaTime)
    {
        if (!root.gameObject.activeInHierarchy) return;
        ICarExplorerModel model = host.Model;
        if (Stale && model != null) Apply(HudChange.All, last);
        if (model == null) return;
        Camera view = model.ViewCamera;
        if (view != seenCamera)
        {
            seenCamera = view;
            if (sliderCanvas != null) sliderCanvas.worldCamera = view;
        }
        // A slider whose hand or controller went away ends its gesture before the heartbeat could keep it alive.
        CarExplorerHudControl.ReleaseLostPointers();
        if (cut.Dragging) Heartbeat(model);
        // The sequence's bar follows the model while it plays (a value, not a Changed).
        if (model.AssemblyPlaying && progressTrack.gameObject.activeSelf) ShowProgress(model.AssemblyProgress);
        // A mass still being measured is asked for again (which measures on) until the rows can show it.
        if (dataPending && PendingMeasured(model)) ApplyData(model);
        // The Callouts tile follows the HUD's switch, which also turns on and off by itself (a bool).
        calloutsTile.Selected = host.CalloutsOn;
    }

    public void CancelInteraction()
    {
        if (cut.Dragging) cut.CancelPress();
        // A gesture whose drag already ended without telling the page still ends on the model.
        if (cutModel != null) OnCutEnded();
    }

    // ------------------------------------------------------------------ states

    private void ApplyTexts()
    {
        bool uzbek = host.Uzbek;
        textUzbek = uzbek;
        textsValid = true;
        float tileLabel = metrics.TileWidth - 16f;
        calloutsTile.SetLabel(CarExplorerHudText.Callouts.Get(uzbek), tileLabel);
        assembleTile.SetLabel(CarExplorerHudText.Assemble.Get(uzbek), tileLabel);
        disassembleTile.SetLabel(CarExplorerHudText.Disassemble.Get(uzbek), tileLabel);
        sectionTile.SetLabel(CarExplorerHudText.Section.Get(uzbek), tileLabel);
        float rightWidth = Mathf.Max(0f, size.x - metrics.TileWidth - metrics.TileGapX);
        float segment = rightWidth / axisSegments.Length - 24f;
        for (int i = 0; i < axisSegments.Length; i++)
            axisSegments[i].SetLabel(CarExplorerHudText.SectionAxes[i].Get(uzbek), segment);
        cut.SetLabel(CarExplorerHudText.SectionAt.Get(uzbek));
        CarExplorerPageKit.SetText(dataCaption, CarExplorerHudText.DataCaption.Get(uzbek));
        shownStage = int.MinValue;
        dataValid = false;
    }

    private void ApplyControls(ICarExplorerModel model, in HudSnapshot state)
    {
        valuesValid = true;
        calloutsTile.Interactable = true;
        calloutsTile.Selected = host.CalloutsOn;

        // Assemble and Disassemble start a sequence; while one plays either stops it.
        bool canPlay = (state.Abilities & AbilityAssembly) != 0;
        bool playing = state.AssemblyPlaying;
        assembleTile.Interactable = canPlay || playing;
        disassembleTile.Interactable = canPlay || playing;
        assembleTile.Selected = false;
        disassembleTile.Selected = false;
        ShowStage(model, state.AssemblyStage, canPlay || playing);
        // The bar shows only while a sequence plays: idle, an empty track would read as a slider that does nothing.
        CarExplorerPageKit.SetActive(progressTrack, playing);
        if (playing) ShowProgress(model.AssemblyProgress);

        // The section: its tile, the axis and the plane's place, all the model's.
        bool canCut = (state.Abilities & AbilitySection) != 0;
        sectionTile.Interactable = canCut;
        sectionTile.Selected = state.SectionActive;
        for (int i = 0; i < axisSegments.Length; i++)
        {
            axisSegments[i].Interactable = canCut;
            axisSegments[i].Selected = (int)state.SectionAxis == i;
        }
        bool slide = canCut && state.SectionActive;
        if (!slide && cut.Dragging) cut.CancelPress();
        cut.Interactable = slide;
        if (!cut.Dragging) cut.SetValue(model.SectionPosition);
    }

    // "Stage 3 of 8: Powertrain" while a stage runs, else the number of stages; rebuilt only when it changes.
    private void ShowStage(ICarExplorerModel model, int stage, bool live)
    {
        int count = model.AssemblyStageCount;
        bool uzbek = textUzbek;
        Color colour = live ? CarExplorerHudStyle.TextSecondaryGlass : CarExplorerHudStyle.TextDisabledGlass;
        if (stageText.color != colour) stageText.color = colour;
        if (stage == shownStage && count == shownStageCount && uzbek == shownStageUzbek) return;
        shownStage = stage;
        shownStageCount = count;
        shownStageUzbek = uzbek;
        string text;
        if (stage >= 0 && stage < count)
        {
            int id = Mathf.Clamp((int)model.GetAssemblyStage(stage), 0, CarExplorerHudText.AssemblyStages.Length - 1);
            text = string.Format(CarExplorerHudText.StageFormat.Get(uzbek), stage + 1, count,
                CarExplorerHudText.AssemblyStages[id].Get(uzbek));
        }
        else
        {
            text = string.Format(CarExplorerHudText.StagesIdleFormat.Get(uzbek), count);
        }
        CarExplorerPageKit.SetText(stageText, text);
    }

    private void ShowProgress(float progress)
    {
        progress = Mathf.Clamp01(progress);
        float width = progressTrack.rectTransform.rect.width;
        if (Mathf.Abs(progress - shownProgress) < 0.002f || width <= 0f) return;
        shownProgress = progress;
        // At 0 the bar shows no fill; above it at least its rounded end.
        float fill = progress <= 0f ? 0f : Mathf.Lerp(Mathf.Min(width, barHeight), width, progress);
        progressFill.rectTransform.sizeDelta = new Vector2(fill, 0f);
        if (progressFill.enabled != fill > 0f) progressFill.enabled = fill > 0f;
    }

    // ------------------------------------------------------------------ data

    // The card's node (the vehicle with nothing selected): its estimated mass, its parts, its material (or the
    // vehicle's systems), and its heaviest unit, or for a part its share of the unit above. Built when the node or the
    // language changes, and again each frame while a mass is being measured.
    private void ApplyData(ICarExplorerModel model)
    {
        CarStructureNode node = host.CardNode ?? model.Root;
        bool uzbek = host.Uzbek;
        if (dataValid && !dataPending && node == dataNode && uzbek == dataUzbek) return;
        dataValid = true;
        dataNode = node;
        dataUzbek = uzbek;
        dataPending = false;
        factCount = 0;
        if (node == null)
        {
            ShowFacts();
            return;
        }
        bool known = model.TryGetEstimatedMass(node, out float mass);
        string massText = MassText(known, mass, node, model, uzbek);
        // The vehicle's figure says what it counts: the modelled parts, dry (no fluids, no charge, no paint).
        if (known && node.Kind == CarNodeKind.Vehicle)
            massText = string.Format(CarExplorerHudText.VehicleMassFormat.Get(uzbek), massText);
        AddFact(CarExplorerHudText.MassCaption.Get(uzbek), massText);
        if (node.Kind == CarNodeKind.Vehicle)
        {
            AddFact(CarExplorerHudText.Parts.Get(uzbek), node.PartCount.ToString());
            AddFact(CarExplorerHudText.Systems.Get(uzbek), node.Children.Count.ToString());
            AddHeaviest(model, node, uzbek);
        }
        else if (node.Children.Count > 0)
        {
            AddFact(CarExplorerHudText.Parts.Get(uzbek), node.PartCount.ToString());
            if (!string.IsNullOrEmpty(node.Material))
                AddFact(CarExplorerHudText.Material.Get(uzbek),
                    CarExplorerHudText.MaterialName(node.Material, uzbek));
            AddHeaviest(model, node, uzbek);
        }
        else
        {
            AddFact(CarExplorerHudText.Material.Get(uzbek), MaterialText(model, node, uzbek));
            AddShare(model, node, known, mass, uzbek);
        }
        ShowFacts();
    }

    // The part's own material, else the class the estimate counted it as, marked as assumed ("Plastic (assumed)"),
    // else "Not given".
    private static string MaterialText(ICarExplorerModel model, CarStructureNode node, bool uzbek)
    {
        if (!string.IsNullOrEmpty(node.Material)) return CarExplorerHudText.MaterialName(node.Material, uzbek);
        if (!model.TryGetEstimatedMaterial(node, out CarExplorerMaterialClass material, out bool assumed))
            return CarExplorerHudText.NotGiven.Get(uzbek);
        int index = Mathf.Clamp((int)material, 0, CarExplorerHudText.MaterialClasses.Length - 1);
        string name = CarExplorerHudText.MaterialClasses[index].Get(uzbek);
        return assumed ? string.Format(CarExplorerHudText.AssumedFormat.Get(uzbek), name) : name;
    }

    // True once every mass the rows wait for is known: the node's, then its children's (for the heaviest) or, for a
    // part, the unit's above it.
    private bool PendingMeasured(ICarExplorerModel model)
    {
        CarStructureNode node = dataNode;
        if (node == null) return true;
        if (!model.TryGetEstimatedMass(node, out _) && node.PartCount > 0) return false;
        List<CarStructureNode> children = node.Children;
        for (int i = 0; i < children.Count; i++)
            if (!model.TryGetEstimatedMass(children[i], out _) && children[i].PartCount > 0) return false;
        CarStructureNode parent = node.Parent;
        return children.Count > 0 || parent == null || parent.Kind <= CarNodeKind.System ||
               model.TryGetEstimatedMass(parent, out _);
    }

    private string MassText(bool known, float mass, CarStructureNode node, ICarExplorerModel model, bool uzbek)
    {
        if (known) return CarExplorerHudText.EstimatedMass(mass, uzbek);
        // Not measured yet (ask again next frame), or a node without parts the estimate cannot count.
        if (node.PartCount > 0 && model.Root != null)
        {
            dataPending = true;
            return CarExplorerHudText.Measuring.Get(uzbek);
        }
        return CarExplorerHudText.NotDrawn.Get(uzbek);
    }

    // The heaviest child: "Cylinder block  ·  est. 39.3 kg" (only when every child is measured).
    private void AddHeaviest(ICarExplorerModel model, CarStructureNode node, bool uzbek)
    {
        List<CarStructureNode> children = node.Children;
        if (children.Count < 2) return;
        CarStructureNode heaviest = null;
        float most = -1f;
        for (int i = 0; i < children.Count; i++)
        {
            if (!model.TryGetEstimatedMass(children[i], out float kg))
            {
                if (children[i].PartCount > 0) dataPending = true;
                continue;
            }
            if (kg <= most) continue;
            most = kg;
            heaviest = children[i];
        }
        if (heaviest == null || dataPending) return;
        AddFact(CarExplorerHudText.Heaviest.Get(uzbek), heaviest.Name(uzbek) + "  ·  " +
                                                        CarExplorerHudText.EstimatedMass(most, uzbek));
    }

    // A part's share of the unit above: "12% of Crank Train" (the percent written as the Cut at slider writes it).
    private void AddShare(ICarExplorerModel model, CarStructureNode node, bool known, float mass, bool uzbek)
    {
        CarStructureNode parent = node.Parent;
        if (!known || parent == null || parent.Kind <= CarNodeKind.System) return;
        if (!model.TryGetEstimatedMass(parent, out float whole))
        {
            dataPending = true;
            return;
        }
        if (whole <= 0f) return;
        float percent = mass / whole * 100f;
        string share = (percent < 10f ? percent.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)
            : Mathf.RoundToInt(percent).ToString()) + "%";
        if (uzbek) share = share.Replace('.', ',');
        AddFact(CarExplorerHudText.ShareCaption.Get(uzbek),
            string.Format(CarExplorerHudText.ShareFormat.Get(uzbek), share, parent.Name(uzbek)));
    }

    private void AddFact(string caption, string value)
    {
        if (factCount >= FactRowCount) return;
        CarExplorerPageKit.SetText(factCaptions[factCount], caption);
        CarExplorerPageKit.SetText(factValues[factCount], value);
        factCount++;
    }

    private void ShowFacts()
    {
        for (int i = 0; i < FactRowCount; i++)
        {
            bool shown = i < factCount;
            CarExplorerPageKit.SetActive(factRules[i], shown);
            CarExplorerPageKit.SetActive(factCaptions[i], shown);
            CarExplorerPageKit.SetActive(factValues[i], shown);
        }
    }

    // ------------------------------------------------------------------ tiles

    private void OnPlay(bool assemble)
    {
        ICarExplorerModel model = host.Model;
        if (model == null) return;
        if (model.AssemblyPlaying) model.StopAssembly();
        else if (model.CanPlayAssembly) model.PlayAssembly(assemble);
    }

    private void OnSection()
    {
        ICarExplorerModel model = host.Model;
        if (model != null && model.CanSection) model.SetSection(!model.SectionActive);
    }

    // ------------------------------------------------------------------ slider gesture

    private void OnCutBegan()
    {
        cutModel = host.Model;
        if (cutModel != null) cutModel.BeginAdjust(CarExplorerAdjust.Section);
    }

    private void OnCutChanging(float value)
    {
        ICarExplorerModel model = cutModel;
        if (model == null) return;
        model.SetSectionPosition(value);
        cut.SetValue(model.SectionPosition);
    }

    private void OnCutEnded()
    {
        ICarExplorerModel model = cutModel;
        cutModel = null;
        if (model == null) return;
        model.EndAdjust();
        cut.SetValue(model.SectionPosition);
    }

    // Every frame while held: the gesture goes on, and a value the model refused earlier is sent again until the model
    // holds the finger's value.
    private void Heartbeat(ICarExplorerModel current)
    {
        ICarExplorerModel model = cutModel ?? current;
        model.BeginAdjust(CarExplorerAdjust.Section);
        float kept = model.SectionPosition;
        float finger = cut.DragValue;
        if (Mathf.Abs(kept - finger) >= cut.Quantum * 0.5f)
        {
            model.SetSectionPosition(finger);
            kept = model.SectionPosition;
        }
        if (!Mathf.Approximately(cut.Value, kept)) cut.SetValue(kept);
    }
}
