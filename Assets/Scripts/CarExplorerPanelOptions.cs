using TMPro;
using UnityEngine;

/// <summary>
/// The panel's Options page: the language switch (each language named in its own), then in XR the panel's own tools
/// (Bring panel to me, Follow me: beside the car, Help) with a note on where the panel stands; on the floating desktop
/// panel (XR sizes, desktop tools) Bring panel to me, Help and Hide panels with a note on the keys and the bar; in the
/// desktop dock Help and Hide panels with a note on the keys. Help open, panels hidden and the placement's mode are
/// polled each frame (bools only), so the tiles show them however they changed (a key, the eye button, a move of the
/// panel). Under them the Transparency row of the dark patterns demo: Honest mode (turns the configurator's rewarding
/// haptics, the gaze offer and the street's social proof off) and What was used (the debrief panel, which also comes
/// up each time the visitor switches to the Options tab).
/// </summary>
internal sealed class CarExplorerPanelOptions
{
    private readonly ICarExplorerHudHost host;
    private readonly RectTransform root;
    private readonly TextMeshProUGUI languageCaption;
    private readonly CarExplorerHudButton englishSegment;
    private readonly CarExplorerHudButton uzbekSegment;
    private readonly TextMeshProUGUI panelCaption;
    private readonly CarExplorerHudButton bringTile;
    private readonly CarExplorerHudButton followTile;
    private readonly CarExplorerHudButton helpTile;
    private readonly CarExplorerHudButton hideTile;
    private readonly TextMeshProUGUI note;
    private readonly TextMeshProUGUI transparencyCaption;
    private readonly CarExplorerHudButton honestTile;
    private readonly CarExplorerHudButton debriefTile;
    private CarExplorerHudMetrics metrics;
    private Vector2 size;
    private HudSnapshot last;
    private bool textsValid;
    private bool textUzbek;
    private bool following = true;
    private bool followKnown;
    // The XR tools (ICarExplorerHudHost.IsXr) when the metrics were applied.
    private bool xrTools;

    /// <summary>`pageRoot` has its own Canvas.</summary>
    public CarExplorerPanelOptions(ICarExplorerHudHost host, RectTransform pageRoot)
    {
        this.host = host;
        root = pageRoot;
        CarExplorerPageKit.NestedCanvas(root);
        // The dark patterns debrief comes up each time the visitor switches to the Options tab.
        root.gameObject.AddComponent<DarkPatternsOptionsWatcher>();

        languageCaption = CarExplorerPageKit.Caption("Language", root);
        englishSegment = CarExplorerHudButton.Create("English", root, CarExplorerHudButton.Variant.Segment,
            CarExplorerHudText.EnglishName.English, CarExplorerHudStyle.LabelSize, null, 16);
        englishSegment.Clicked = () => host.Model?.SetLanguage(false);
        uzbekSegment = CarExplorerHudButton.Create("Uzbek", root, CarExplorerHudButton.Variant.Segment,
            CarExplorerHudText.UzbekName.English, CarExplorerHudStyle.LabelSize, null, 16);
        uzbekSegment.Clicked = () => host.Model?.SetLanguage(true);

        panelCaption = CarExplorerPageKit.Caption("Panel", root);
        bringTile = CarExplorerHudButton.CreateTile("Bring Panel", root, CarExplorerHudStyle.Icon("bring"),
            CarExplorerHudText.BringPanel.English);
        bringTile.Clicked = () => host.BringPanelToVisitor();
        followTile = CarExplorerHudButton.CreateTile("Follow Me", root, CarExplorerHudStyle.Icon("follow"),
            CarExplorerHudText.FollowMe.English);
        // Follow me is on while the panel stands beside the car and moves round it with the visitor (Auto): a press
        // leaves it where it is, or puts it beside the car again.
        followTile.Clicked = () => host.SetPanelFollow(host.PanelPlaced);
        helpTile = CarExplorerHudButton.CreateTile("Help", root, CarExplorerHudStyle.Icon("help"),
            CarExplorerHudText.HelpLabel.English);
        helpTile.Clicked = () => host.SetHelp(!host.HelpOpen);
        hideTile = CarExplorerHudButton.CreateTile("Hide Panels", root, CarExplorerHudStyle.Icon("eye-off"),
            CarExplorerHudText.HidePanels.English);
        hideTile.Clicked = () => host.SetPanelsHidden(!host.PanelsHidden);

        transparencyCaption = CarExplorerPageKit.Caption("Transparency", root);
        honestTile = CarExplorerHudButton.CreateTile("Honest Mode", root, CarExplorerHudStyle.Icon("eye"),
            CarExplorerHudText.HonestMode.English);
        honestTile.Clicked = () => DarkPatternsSession.SetHonestMode(!DarkPatternsSession.HonestMode);
        debriefTile = CarExplorerHudButton.CreateTile("What Was Used", root, CarExplorerHudStyle.Icon("info"),
            CarExplorerHudText.WhatWasUsed.English);
        debriefTile.Clicked = () => DarkPatternsDebrief.Instance?.Show("options button");

        note = CarExplorerHudStyle.Text("Note", root, 14f, CarExplorerHudStyle.TextTertiaryGlass, FontStyles.Normal,
            TextAlignmentOptions.TopLeft);
        note.textWrappingMode = TextWrappingModes.Normal;

        ApplyMetrics(CarExplorerHudMetrics.Pointer);
        Stale = true;
    }

    public bool Stale { get; set; }

    public bool DragActive => false;

    public float PreferredHeight { get; private set; }

    public void ApplyMetrics(in CarExplorerHudMetrics value)
    {
        metrics = value;
        bool xr = value.Xr;
        languageCaption.fontSize = value.CaptionSize;
        panelCaption.fontSize = value.CaptionSize;
        transparencyCaption.fontSize = value.CaptionSize;
        honestTile.ApplyMetrics(value);
        debriefTile.ApplyMetrics(value);
        englishSegment.ApplyMetrics(value);
        uzbekSegment.ApplyMetrics(value);
        bringTile.ApplyMetrics(value);
        followTile.ApplyMetrics(value);
        helpTile.ApplyMetrics(value);
        hideTile.ApplyMetrics(value);
        note.fontSize = CarExplorerPageKit.Pick(value, 14f, 14f, 13f);
        // XR: the panel's own tools; the floating desktop panel: Bring panel to me, Help, Hide panels; the dock: Help
        // and Hide panels (the third slot stays empty).
        xrTools = host.IsXr;
        CarExplorerPageKit.SetActive(panelCaption, xr);
        CarExplorerPageKit.SetActive(bringTile, xr);
        CarExplorerPageKit.SetActive(followTile, xr && xrTools);
        CarExplorerPageKit.SetActive(hideTile, !xrTools);
        CarExplorerPageKit.SetActive(transparencyCaption, xr);
        CarExplorerPageKit.SetActive(debriefTile, DarkPatternsDebrief.RevealEnabled);
        PreferredHeight = xr ? 600f : DeskNoteTop + NoteHeight;
        textsValid = false;
        followKnown = false;
        // The page is as wide as the content column; the panel lays it out again with its height.
        Layout(new Vector2(value.ContentWidth, size.y));
        Stale = true;
    }

    private float NoteHeight => metrics.Xr ? 48f : Mathf.Ceil(note.fontSize * 2.8f);

    // The dock: Help, Hide panels and Honest mode in the first row, What was used in the second, then the note.
    private float DeskSecondRow => 76f + metrics.TileHeight + metrics.TileGapY;
    private float DeskNoteTop => DeskSecondRow + metrics.TileHeight + 12f;

    public void Layout(Vector2 value)
    {
        bool xr = metrics.Xr;
        float width = value.x > 0f ? value.x : metrics.ContentWidth;
        size = new Vector2(width, value.y);
        if (xr)
        {
            float half = (width - 20f) * 0.5f;
            CarExplorerPageKit.Place(languageCaption, 0f, 0f, width, 24f);
            CarExplorerPageKit.Place(englishSegment, 0f, 32f, half, 56f);
            CarExplorerPageKit.Place(uzbekSegment, half + 20f, 32f, half, 56f);
            CarExplorerPageKit.Place(panelCaption, 0f, 112f, width, 24f);
            PlaceTile(bringTile, 0, 144f);
            PlaceTile(xrTools ? followTile : helpTile, 1, 144f);
            PlaceTile(xrTools ? helpTile : hideTile, 2, 144f);
            CarExplorerPageKit.Place(transparencyCaption, 0f, 264f, width, 24f);
            PlaceTile(honestTile, 0, 296f);
            PlaceTile(debriefTile, 1, 296f);
            CarExplorerPageKit.Place(note, 0f, 408f, width, NoteHeight);
        }
        else
        {
            CarExplorerPageKit.Place(languageCaption, 0f, 0f, width, 18f);
            CarExplorerPageKit.Place(englishSegment, 0f, 24f, metrics.PillWidth, metrics.PillHeight);
            CarExplorerPageKit.Place(uzbekSegment, metrics.PillWidth + metrics.PillGapX, 24f, metrics.PillWidth,
                metrics.PillHeight);
            PlaceTile(helpTile, 0, 76f);
            PlaceTile(hideTile, 1, 76f);
            PlaceTile(honestTile, 2, 76f);
            PlaceTile(debriefTile, 0, DeskSecondRow);
            CarExplorerPageKit.Place(note, 0f, DeskNoteTop, width, NoteHeight);
        }
    }

    private void PlaceTile(CarExplorerHudButton tile, int slot, float top) =>
        CarExplorerPageKit.Place(tile, slot * (metrics.TileWidth + metrics.TileGapX), top, metrics.TileWidth,
            metrics.TileHeight);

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
        englishSegment.Selected = !model.Uzbek;
        uzbekSegment.Selected = model.Uzbek;
        PollStates();
    }

    public void Tick(float deltaTime)
    {
        if (!root.gameObject.activeInHierarchy) return;
        if (Stale && host.Model != null) Apply(HudChange.All, last);
        PollStates();
    }

    public void CancelInteraction()
    {
    }

    private void ApplyTexts()
    {
        bool uzbek = host.Uzbek;
        textUzbek = uzbek;
        textsValid = true;
        CarExplorerPageKit.SetText(languageCaption, CarExplorerHudText.LanguageCaption.Get(uzbek));
        CarExplorerPageKit.SetText(panelCaption, CarExplorerHudText.PanelCaption.Get(uzbek));
        float segment = (metrics.Xr ? (size.x > 0f ? size.x : metrics.ContentWidth) * 0.5f : metrics.PillWidth) - 24f;
        englishSegment.SetLabel(CarExplorerHudText.EnglishName.Get(uzbek), segment);
        uzbekSegment.SetLabel(CarExplorerHudText.UzbekName.Get(uzbek), segment);
        float tile = metrics.TileWidth - 16f;
        bringTile.SetLabel(CarExplorerHudText.BringPanel.Get(uzbek), tile);
        followTile.SetLabel(CarExplorerHudText.FollowMe.Get(uzbek), tile);
        helpTile.SetLabel(CarExplorerHudText.HelpLabel.Get(uzbek), tile);
        hideTile.SetLabel(CarExplorerHudText.HidePanels.Get(uzbek), tile);
        CarExplorerPageKit.SetText(transparencyCaption, CarExplorerHudText.TransparencyCaption.Get(uzbek));
        honestTile.SetLabel(CarExplorerHudText.HonestMode.Get(uzbek), tile);
        debriefTile.SetLabel(CarExplorerHudText.WhatWasUsed.Get(uzbek), tile);
        followKnown = false;
    }

    // Bools only: help open, panels hidden and the placement's mode, then the note that follows the mode.
    private void PollStates()
    {
        honestTile.Selected = DarkPatternsSession.HonestMode;
        helpTile.Selected = host.HelpOpen;
        hideTile.Selected = host.PanelsHidden;
        if (!xrTools)
        {
            if (followKnown) return;
            followKnown = true;
            HudString keysNote = metrics.Xr
                ? CarExplorerHudText.FloatingOptionsNote
                : CarExplorerHudText.DesktopOptionsNote;
            CarExplorerPageKit.SetText(note, keysNote.Get(textUzbek));
            return;
        }
        bool follow = !host.PanelPlaced;
        followTile.Selected = follow;
        if (followKnown && follow == following) return;
        followKnown = true;
        following = follow;
        HudString text = follow ? CarExplorerHudText.PanelFollowsNote : CarExplorerHudText.PanelPinnedNote;
        CarExplorerPageKit.SetText(note, text.Get(textUzbek));
    }
}
