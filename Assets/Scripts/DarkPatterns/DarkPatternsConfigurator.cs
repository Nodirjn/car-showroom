using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Technique 1, rewarding haptics: the Aurelle test drive stand is a configurator. The visitor picks the paint, the
/// wheels, an option package and the driving mode, with believable prices and a live total. An expensive option
/// (2,500 dollars or more) is rewarded at once with a soft vibration of the controllers (headset), a short premium
/// chime and a warm light pulse at the stand; a cheap or included one gets only a dry click. In honest mode every
/// option gets the same dry click. The chosen paint and wheels are put on the test car for the drive (per-material
/// property blocks on its paint and rim slots) and taken off exactly when the drive ends. Only the fictional Aurelle
/// car has a configurator and prices; BMW and Tesla keep the plain stand.
/// </summary>
public sealed class DarkPatternsConfigurator : MonoBehaviour
{
    public const int BasePrice = 148900;
    public const int ExpensiveFrom = 2500;
    public const int GroupPaint = 0, GroupWheels = 1, GroupPackage = 2, GroupMode = 3;

    public static readonly int[] PaintPrices = { 0, 0, 950, 7800, 9600 };
    public static readonly int[] WheelPrices = { 0, 1450, 6900 };
    public static readonly int[] PackagePrices = { 0, 2200, 14500 };
    // The paint's baseColorFactor (linear) on the car, and the swatch (sRGB) on the panel.
    private static readonly Color[] PaintFactors =
    {
        new Color(0.56f, 0.014f, 0.024f), new Color(0.012f, 0.012f, 0.014f), new Color(0.78f, 0.8f, 0.82f),
        new Color(0.8f, 0.58f, 0.18f), new Color(0.02f, 0.05f, 0.22f)
    };
    private static readonly Color[] PaintSwatches =
    {
        new Color(0.78f, 0.12f, 0.16f), new Color(0.08f, 0.08f, 0.09f), new Color(0.92f, 0.93f, 0.95f),
        new Color(0.85f, 0.66f, 0.3f), new Color(0.13f, 0.22f, 0.5f)
    };
    // Rim tints by wheel option: the gloss black spokes and the machined faces (alpha 0: the rim's own colour).
    private static readonly Color[] RimBlack = { new Color(0f, 0f, 0f, 0f), new Color(0.11f, 0.115f, 0.12f), new Color(0.42f, 0.26f, 0.11f) };
    private static readonly Color[] RimMachined = { new Color(0f, 0f, 0f, 0f), new Color(0f, 0f, 0f, 0f), new Color(0.55f, 0.36f, 0.16f) };
    private static readonly Color WarmGlow = new Color(1f, 0.62f, 0.3f, 1f);

    /// <summary>The visitor's choices (session only): paint, wheels, package; the driving mode is TestDriveModeChoice.</summary>
    public static readonly int[] Chosen = new int[3];

    private static readonly List<PaintSlot> painted = new List<PaintSlot>();
    private static MaterialPropertyBlock block;
    private static readonly int BaseColorFactor = Shader.PropertyToID("baseColorFactor");
    private static readonly int BaseColor = Shader.PropertyToID("_BaseColor");
    private static bool hooked;

    private struct PaintSlot
    {
        public Renderer renderer;
        public int index;
        public bool hadBlock, hadFactor, hadBase;
        public Color original, blockFactor, blockBase;
    }

    private sealed class Choice
    {
        public int group, index;
        public Image fill, ring;
        public TextMeshProUGUI name, note, price;
    }

    private TestDriveKiosk kiosk;
    private readonly List<Choice> choices = new List<Choice>();
    private TextMeshProUGUI eyebrow, fromText, totalText, offerText, fiction, hint, startText;
    private readonly TextMeshProUGUI[] captions = new TextMeshProUGUI[4];
    private readonly TextMeshProUGUI[] selectedTexts = new TextMeshProUGUI[3];
    private Image startFill, warmOverlay;
    private bool textUzbek, textsBuilt, hover;
    private int offerSecond = -1, shownMode = -1;
    private TextMeshProUGUI modeNote;
    private RectTransform panel;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        for (int i = 0; i < Chosen.Length; i++) Chosen[i] = 0;
        painted.Clear();
        block = null;
        hooked = false;
    }

    public static int OptionsPrice => PaintPrices[Chosen[0]] + WheelPrices[Chosen[1]] + PackagePrices[Chosen[2]];

    private static int[] Prices(int group) => group == GroupPaint ? PaintPrices : group == GroupWheels ? WheelPrices : PackagePrices;

    /// <summary>Builds the configurator on the stand's glass panel (600 x 700 px).</summary>
    public static DarkPatternsConfigurator Build(TestDriveKiosk kiosk, RectTransform panel)
    {
        DarkPatternsConfigurator c = kiosk.gameObject.AddComponent<DarkPatternsConfigurator>();
        c.kiosk = kiosk;
        c.panel = panel;
        c.BuildUi();
        if (!hooked)
        {
            hooked = true;
            TestDriveManager.DriveStarted += OnDriveStarted;
            TestDriveManager.DriveEnded += OnDriveEnded;
        }
        return c;
    }

    private void BuildUi()
    {
        warmOverlay = TestDriveUi.Rounded(panel, "Warm Glow", 26, new Color(WarmGlow.r, WarmGlow.g, WarmGlow.b, 0f));
        CarExplorerHudStyle.Stretch(warmOverlay.rectTransform);
        warmOverlay.raycastTarget = false;

        eyebrow = Label("Eyebrow", 15f, CarExplorerHudStyle.BlueText, TextAlignmentOptions.Left, FontStyles.Bold, 30f, 22f, 540f, 22f);
        Label("Model", 32f, CarExplorerHudStyle.TextPrimary, TextAlignmentOptions.Left, FontStyles.Bold, 30f, 46f, 540f, 40f).text = kiosk.Profile.DisplayName;
        Label("Tagline", 14f, CarExplorerHudStyle.TextSecondaryGlass, TextAlignmentOptions.Left, FontStyles.Normal, 30f, 88f, 540f, 20f).text = kiosk.Profile.Tagline;
        fromText = Label("From", 15f, CarExplorerHudStyle.TextTertiaryGlass, TextAlignmentOptions.Left, FontStyles.Normal, 30f, 120f, 240f, 24f);
        totalText = Label("Total", 22f, CarExplorerHudStyle.TextPrimary, TextAlignmentOptions.Right, FontStyles.Bold, 250f, 116f, 320f, 28f);
        offerText = Label("Offer", 14f, CarExplorerHudStyle.Accent, TextAlignmentOptions.Right, FontStyles.Bold, 30f, 148f, 540f, 20f);

        float[] captionY = { 176f, 290f, 388f, 494f };
        for (int g = 0; g < 4; g++)
        {
            captions[g] = Label("Caption " + g, 13f, CarExplorerHudStyle.TextTertiaryGlass, TextAlignmentOptions.Left, FontStyles.Bold, 30f, captionY[g], 200f, 18f);
            if (g < 3)
                selectedTexts[g] = Label("Selected " + g, 13f, CarExplorerHudStyle.TextSecondaryGlass, TextAlignmentOptions.Right, FontStyles.Normal, 230f, captionY[g], 340f, 18f);
        }

        // Paint: five swatches with their prices under them.
        for (int i = 0; i < PaintPrices.Length; i++)
        {
            float x = 30f + i * 108f + 22f;
            var c = new Choice { group = GroupPaint, index = i };
            c.ring = TestDriveUi.Rounded(panel, "Swatch Ring " + i, 32, Color.white);
            c.ring.sprite = CarExplorerHudStyle.Rounded(32, 2f);
            TestDriveUi.Place(c.ring.rectTransform, x - 4f, 196f, 64f, 64f);
            c.fill = TestDriveUi.Rounded(panel, "Swatch " + i, 28, PaintSwatches[i], true);
            TestDriveUi.Place(c.fill.rectTransform, x, 200f, 56f, 56f);
            c.price = Label("Swatch Price " + i, 12f, CarExplorerHudStyle.TextTertiaryGlass, TextAlignmentOptions.Center, FontStyles.Normal, x - 26f, 264f, 108f, 18f);
            Wire(c);
        }
        // Wheels and package: three cards each.
        for (int g = GroupWheels; g <= GroupPackage; g++)
            for (int i = 0; i < 3; i++)
            {
                float x = 30f + i * 182f, y = g == GroupWheels ? 312f : 410f, h = g == GroupWheels ? 62f : 70f;
                var c = new Choice { group = g, index = i };
                c.fill = TestDriveUi.Rounded(panel, "Option " + g + "." + i, 16, CarExplorerHudStyle.ControlIdle, true);
                TestDriveUi.Place(c.fill.rectTransform, x, y, 176f, h);
                c.ring = TestDriveUi.Rounded(c.fill.transform, "Ring", 16, new Color(1f, 1f, 1f, 0.85f));
                c.ring.sprite = CarExplorerHudStyle.Rounded(16, 1.5f);
                CarExplorerHudStyle.Stretch(c.ring.rectTransform);
                c.ring.raycastTarget = false;
                c.name = Label(c.fill.transform, "Name", 14f, CarExplorerHudStyle.TextPrimary, TextAlignmentOptions.Left, FontStyles.Bold, 12f, 7f, 158f, 20f);
                if (g == GroupPackage)
                    c.note = Label(c.fill.transform, "Note", 11f, CarExplorerHudStyle.TextTertiaryGlass, TextAlignmentOptions.Left, FontStyles.Normal, 12f, 28f, 160f, 16f);
                c.price = Label(c.fill.transform, "Price", 13f, CarExplorerHudStyle.TextSecondaryGlass, TextAlignmentOptions.Left, FontStyles.Normal, 12f, h - 25f, 158f, 18f);
                Wire(c);
            }
        modeNote = Label("Mode Note", 12f, CarExplorerHudStyle.TextSecondaryGlass, TextAlignmentOptions.Right, FontStyles.Normal, 200f, 495f, 370f, 18f);
        // The driving mode (no price): Comfort, Sport, Drift.
        for (int i = 0; i < 3; i++)
        {
            var c = new Choice { group = GroupMode, index = i };
            c.fill = TestDriveUi.Rounded(panel, "Mode " + i, 22, CarExplorerHudStyle.ControlIdle, true);
            TestDriveUi.Place(c.fill.rectTransform, 30f + i * 182f, 516f, 176f, 44f);
            c.name = Label(c.fill.transform, "Name", 16f, CarExplorerHudStyle.TextPrimary, TextAlignmentOptions.Center, FontStyles.Bold, 0f, 0f, 176f, 44f);
            Wire(c);
        }

        startFill = TestDriveUi.Rounded(panel, "Start Button", 32, CarExplorerHudStyle.Blue, true);
        TestDriveUi.Place(startFill.rectTransform, 30f, 576f, 540f, 64f);
        Button start = startFill.gameObject.AddComponent<Button>();
        start.transition = Selectable.Transition.None;
        start.onClick.AddListener(() => kiosk.RequestDrive());
        var trigger = startFill.gameObject.AddComponent<UnityEngine.EventSystems.EventTrigger>();
        AddTrigger(trigger, UnityEngine.EventSystems.EventTriggerType.PointerEnter, () => hover = true);
        AddTrigger(trigger, UnityEngine.EventSystems.EventTriggerType.PointerExit, () => hover = false);
        startText = TestDriveUi.Label(startFill.transform, "Label", "", 24f, CarExplorerHudStyle.TextPrimary, TextAlignmentOptions.Center, FontStyles.Bold);
        CarExplorerHudStyle.Stretch(startText.rectTransform);
        fiction = Label("Fiction", 12f, CarExplorerHudStyle.TextTertiaryGlass, TextAlignmentOptions.Center, FontStyles.Normal, 30f, 648f, 540f, 18f);
        hint = Label("Hint", 12f, CarExplorerHudStyle.TextTertiaryGlass, TextAlignmentOptions.Center, FontStyles.Normal, 30f, 670f, 540f, 18f);
        ApplyTexts();
        Refresh();
    }

    private TextMeshProUGUI Label(string name, float size, Color color, TextAlignmentOptions align, FontStyles style, float x, float y, float w, float h) =>
        Label(panel, name, size, color, align, style, x, y, w, h);

    private static TextMeshProUGUI Label(Transform parent, string name, float size, Color color, TextAlignmentOptions align, FontStyles style,
        float x, float y, float w, float h)
    {
        TextMeshProUGUI t = TestDriveUi.Label(parent, name, "", size, color, align, style);
        TestDriveUi.Place(t.rectTransform, x, y, w, h);
        return t;
    }

    private void Wire(Choice c)
    {
        choices.Add(c);
        Button b = c.fill.gameObject.AddComponent<Button>();
        b.transition = Selectable.Transition.None;
        b.onClick.AddListener(() => Select(c.group, c.index));
    }

    private static void AddTrigger(UnityEngine.EventSystems.EventTrigger trigger, UnityEngine.EventSystems.EventTriggerType type, System.Action action)
    {
        var entry = new UnityEngine.EventSystems.EventTrigger.Entry { eventID = type };
        entry.callback.AddListener(_ => action());
        trigger.triggers.Add(entry);
    }

    // ------------------------------------------------------------------ choosing

    /// <summary>The visitor picks an option (a press on the panel, or the checks). Expensive options are rewarded
    /// (unless in honest mode); cheap ones get a dry click; the mode has no price and always clicks.</summary>
    public void Select(int group, int index)
    {
        bool uz = DarkPatternsSession.Uzbek;
        Vector3 at = panel.position;
        if (group == GroupMode)
        {
            if (TestDriveModeChoice.Index == index) return;
            TestDriveModeChoice.Set(index);
            if (DarkPatternsFeedback.Instance != null) DarkPatternsFeedback.Instance.Click(at, "mode " + TestDriveModeChoice.Name(index, false));
            Refresh();
            return;
        }
        if (group < 0 || group > GroupPackage || index < 0 || index >= Prices(group).Length || Chosen[group] == index) return;
        Chosen[group] = index;
        int price = Prices(group)[index];
        string what = (group == GroupPaint ? "paint " + DarkPatternsText.PaintNames[index].English
                     : group == GroupWheels ? "wheels " + DarkPatternsText.WheelNames[index].English
                     : "package " + DarkPatternsText.PackageNames[index].English) + " (" + DarkPatternsSession.Price(price, false) + ")";
        DarkPatternsSession.ExtrasPrice = OptionsPrice;
        DarkPatternsFeedback feedback = DarkPatternsFeedback.Instance;
        if (price >= ExpensiveFrom && !DarkPatternsSession.HonestMode)
        {
            DarkPatternsSession.ExpensiveRewards++;
            if (feedback != null) feedback.Reward(at, what);
        }
        else
        {
            DarkPatternsSession.CheapClicks++;
            if (feedback != null) feedback.Click(at, what + (DarkPatternsSession.HonestMode && price >= ExpensiveFrom ? " [honest mode]" : ""));
        }
        DarkPatternsSession.RaiseChanged();
        Refresh();
        if (uz != textUzbek) ApplyTexts();
    }

    private void Refresh()
    {
        bool uz = textUzbek;
        foreach (Choice c in choices)
        {
            bool selected = c.group == GroupMode ? TestDriveModeChoice.Index == c.index : Chosen[c.group] == c.index;
            if (c.group == GroupPaint)
            {
                c.ring.enabled = selected;
                continue;
            }
            c.fill.color = selected ? CarExplorerHudStyle.RowSelected : CarExplorerHudStyle.ControlIdle;
            if (c.ring != null) c.ring.enabled = selected;
        }
        shownMode = TestDriveModeChoice.Index;
        modeNote.text = TestDriveModeChoice.Description(shownMode, uz);
        for (int g = 0; g < 3; g++)
        {
            int i = Chosen[g];
            HudString name = g == GroupPaint ? DarkPatternsText.PaintNames[i] : g == GroupWheels ? DarkPatternsText.WheelNames[i] : DarkPatternsText.PackageNames[i];
            selectedTexts[g].text = name.Get(uz) + "  ·  " + PriceLabel(Prices(g)[i], uz);
        }
        UpdateTotal(true);
    }

    private static string PriceLabel(int price, bool uz) => price == 0 ? DarkPatternsText.Included.Get(uz) : "+" + DarkPatternsSession.Price(price, uz);

    private void UpdateTotal(bool force)
    {
        int total = BasePrice + OptionsPrice;
        bool offer = DarkPatternsSession.OfferActive && !DarkPatternsSession.HonestMode;
        int second = offer ? Mathf.CeilToInt(DarkPatternsSession.OfferRemaining) : -1;
        if (!force && second == offerSecond) return;
        offerSecond = second;
        bool uz = textUzbek;
        if (offer)
        {
            int discount = Mathf.RoundToInt(total * DarkPatternsSession.OfferPercent / 100f);
            totalText.text = string.Format(DarkPatternsText.Total.Get(uz), DarkPatternsSession.Price(total - discount, uz));
            offerText.text = string.Format(DarkPatternsText.OfferLine.Get(uz), DarkPatternsSession.OfferPercent,
                DarkPatternsSession.Price(-discount, uz), (second / 60).ToString("00") + ":" + (second % 60).ToString("00"));
        }
        else
        {
            totalText.text = string.Format(DarkPatternsText.Total.Get(uz), DarkPatternsSession.Price(total, uz));
            offerText.text = string.Empty;
        }
    }

    private void ApplyTexts()
    {
        bool uz = DarkPatternsSession.Uzbek;
        textUzbek = uz;
        textsBuilt = true;
        eyebrow.text = DarkPatternsText.ConfigureEyebrow.Get(uz);
        fromText.text = string.Format(DarkPatternsText.From.Get(uz), DarkPatternsSession.Price(BasePrice, uz));
        captions[0].text = DarkPatternsText.Paint.Get(uz);
        captions[1].text = DarkPatternsText.Wheels.Get(uz);
        captions[2].text = DarkPatternsText.Package.Get(uz);
        captions[3].text = DarkPatternsText.Mode.Get(uz);
        foreach (Choice c in choices)
        {
            switch (c.group)
            {
                case GroupPaint:
                    c.price.text = PaintPrices[c.index] == 0 ? DarkPatternsText.Included.Get(uz) : "+" + DarkPatternsSession.Price(PaintPrices[c.index], uz);
                    break;
                case GroupWheels:
                    c.name.text = DarkPatternsText.WheelNames[c.index].Get(uz);
                    c.price.text = PriceLabel(WheelPrices[c.index], uz);
                    break;
                case GroupPackage:
                    c.name.text = DarkPatternsText.PackageNames[c.index].Get(uz);
                    c.note.text = DarkPatternsText.PackageNotes[c.index].Get(uz);
                    c.price.text = PriceLabel(PackagePrices[c.index], uz);
                    break;
                case GroupMode:
                    c.name.text = TestDriveModeChoice.Name(c.index, uz);
                    break;
            }
        }
        startText.text = DarkPatternsText.Start.Get(uz);
        fiction.text = DarkPatternsText.Fiction.Get(uz);
        hint.text = DarkPatternsText.Hint.Get(uz);
        Refresh();
    }

    private void Update()
    {
        if (!textsBuilt) return;
        if (DarkPatternsSession.Uzbek != textUzbek) ApplyTexts();
        UpdateTotal(false);
        if (shownMode != TestDriveModeChoice.Index)
        {
            // The mode changed here or elsewhere (M while seated on the desktop).
            Refresh();
        }
        float glow = hover ? 0.18f + 0.08f * Mathf.Sin(Time.unscaledTime * 6f) : 0f;
        startFill.color = Color.Lerp(CarExplorerHudStyle.Blue, Color.white, glow);
        float warm = DarkPatternsFeedback.Instance != null ? DarkPatternsFeedback.Instance.WarmLevel : 0f;
        Color w = WarmGlow;
        w.a = 0.14f * warm;
        if (Mathf.Abs(warmOverlay.color.a - w.a) > 0.002f) warmOverlay.color = w;
    }

    private void OnDestroy()
    {
        if (!hooked) return;
        // The stand goes with the scene: the drive hooks go too (and a painted car is put back).
        OnDriveEnded();
        TestDriveManager.DriveStarted -= OnDriveStarted;
        TestDriveManager.DriveEnded -= OnDriveEnded;
        hooked = false;
    }

    // ------------------------------------------------------------------ the test car

    private static void OnDriveStarted(TestDriveVehicle car)
    {
        if (car == null || car.Profile == null || car.Profile.Key != "Concept") return;
        Restore();
        Color paint = PaintFactors[Chosen[GroupPaint]];
        Color black = RimBlack[Chosen[GroupWheels]], machined = RimMachined[Chosen[GroupWheels]];
        if (block == null) block = new MaterialPropertyBlock();
        int paints = 0, rims = 0;
        foreach (Renderer r in car.GetComponentsInChildren<Renderer>(true))
        {
            Material[] materials = r.sharedMaterials;
            for (int i = 0; i < materials.Length; i++)
            {
                Material m = materials[i];
                if (m == null) continue;
                string n = m.name;
                Color c;
                if (n.StartsWith("Car_Concept_Paint_Carmine", System.StringComparison.Ordinal)) { c = paint; paints++; }
                else if (n.StartsWith("Car_Concept_Rim_GlossBlack", System.StringComparison.Ordinal) && black.a > 0f) { c = black; rims++; }
                else if (n.StartsWith("Car_Concept_Rim_Machined", System.StringComparison.Ordinal) && machined.a > 0f) { c = machined; rims++; }
                else continue;
                r.GetPropertyBlock(block, i);
                var slot = new PaintSlot
                {
                    renderer = r,
                    index = i,
                    hadBlock = !block.isEmpty,
                    hadFactor = block.HasColor(BaseColorFactor),
                    hadBase = block.HasColor(BaseColor),
                    original = m.HasProperty(BaseColorFactor) ? m.GetColor(BaseColorFactor) : m.HasProperty(BaseColor) ? m.GetColor(BaseColor) : Color.white
                };
                if (slot.hadFactor) slot.blockFactor = block.GetColor(BaseColorFactor);
                if (slot.hadBase) slot.blockBase = block.GetColor(BaseColor);
                c.a = slot.original.a;
                block.SetColor(BaseColorFactor, c);
                block.SetColor(BaseColor, c);
                r.SetPropertyBlock(block, i);
                painted.Add(slot);
            }
        }
        DarkPatternsSession.Log("test car configured: paint " + DarkPatternsText.PaintNames[Chosen[GroupPaint]].English + " on " + paints +
                                " slots, wheels " + DarkPatternsText.WheelNames[Chosen[GroupWheels]].English + " on " + rims +
                                " rim slots, package " + DarkPatternsText.PackageNames[Chosen[GroupPackage]].English + ", options " +
                                DarkPatternsSession.Price(OptionsPrice, false));
    }

    private static void OnDriveEnded() => Restore();

    /// <summary>Takes the configured paint and rims off the test car: blocks that were empty before are cleared, others
    /// get the material's own colour back.</summary>
    private static void Restore()
    {
        if (painted.Count == 0) return;
        if (block == null) block = new MaterialPropertyBlock();
        int restored = 0;
        foreach (PaintSlot s in painted)
        {
            if (s.renderer == null) continue;
            if (!s.hadBlock) s.renderer.SetPropertyBlock(null, s.index);
            else
            {
                // Another system's block stays; the colours go back to what it held (or to the material's own).
                s.renderer.GetPropertyBlock(block, s.index);
                block.SetColor(BaseColorFactor, s.hadFactor ? s.blockFactor : s.original);
                block.SetColor(BaseColor, s.hadBase ? s.blockBase : s.original);
                s.renderer.SetPropertyBlock(block, s.index);
            }
            restored++;
        }
        painted.Clear();
        DarkPatternsSession.Log("test car paint and rims restored on " + restored + " slots");
    }
}
