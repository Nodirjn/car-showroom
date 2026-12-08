using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// A "Test drive" window beside each showroom display: a semi-transparent glass panel floating in the air (in the
/// style of the Car Explorer panel, with its grab-bar line under it) with the car's figures, the driving mode
/// (Comfort, Sport, Drift) and a button. The fictional Aurelle car's window is a configurator instead (paint, wheels,
/// package with prices, and the mode; see DarkPatternsConfigurator); BMW and Tesla keep the figures and never show
/// prices. The buttons work with a fingertip, the XR rays and the desktop mouse; on the desktop, G while looking at
/// the car or the window starts the drive. An invisible box under the window keeps the walking body out of it.
/// Texts in English and Uzbek, following the Car Explorer's language.
/// </summary>
public sealed class TestDriveKiosk : MonoBehaviour
{
    public int Index;
    public Transform Display;
    public TestDriveCarProfile Profile;
    public System.Action<int> Requested;

    private Image buttonFill;
    private TextMeshProUGUI buttonText, eyebrowText, hintText, modeCaption, modeNote;
    private readonly TextMeshProUGUI[] figureLabels = new TextMeshProUGUI[3];
    private readonly Image[] modeFills = new Image[3];
    private readonly TextMeshProUGUI[] modeTexts = new TextMeshProUGUI[3];
    private float pulse;
    private bool textUzbek, textsSet;
    private int shownMode = -1;

    /// <summary>The Aurelle configurator on this stand, or null (BMW, Tesla).</summary>
    public DarkPatternsConfigurator Configurator { get; private set; }

    public static TestDriveKiosk Create(Transform parent, int index, Transform display, TestDriveCarProfile profile,
        Vector3 position, Quaternion rotation, Material postMaterial)
    {
        var go = new GameObject("Test Drive Stand - " + profile.DisplayName);
        go.transform.SetParent(parent, false);
        go.transform.SetPositionAndRotation(position, rotation);
        TestDriveKiosk kiosk = go.AddComponent<TestDriveKiosk>();
        kiosk.Index = index;
        kiosk.Display = display;
        kiosk.Profile = profile;
        kiosk.BuildStand(postMaterial);
        kiosk.BuildPanel();
        return kiosk;
    }

    /// <summary>Starts this stand's test drive (the Start button, the configurator's button).</summary>
    public void RequestDrive()
    {
        if (Requested != null) Requested(Index);
    }

    /// <summary>The fictional Aurelle brand only (the hero CarConcept); never BMW or Tesla.</summary>
    public bool IsAurelle => Profile != null && (Profile.Key == "Concept" || DarkPatternsSession.IsAurelle(Profile.DisplayName));

    // The window floats: no post or foot is drawn (the material stays unused), but one invisible box under it keeps
    // the walking body out and lets the G key find the stand.
    private void BuildStand(Material material)
    {
        BoxCollider box = gameObject.AddComponent<BoxCollider>();
        // Below the panel, so the controller rays reach the button without hitting the box first.
        box.center = new Vector3(0f, 0.48f, 0f);
        box.size = new Vector3(0.4f, 0.96f, 0.26f);
    }

    private void BuildPanel()
    {
        bool aurelle = IsAurelle;
        var pivot = new GameObject("Panel Tilt").transform;
        pivot.SetParent(transform, false);
        pivot.localPosition = new Vector3(0f, 1.16f, 0.02f);
        pivot.localRotation = Quaternion.Euler(-10f, 0f, 0f);

        // 520 x 470 px at 1 mm per px (the Aurelle configurator 600 x 700): a 52 x 47 (60 x 70) cm screen.
        Vector2 size = aurelle ? new Vector2(600f, 700f) : new Vector2(520f, 470f);
        RectTransform canvas = TestDriveUi.WorldCanvas("Test Drive Panel", pivot, size, 0.001f, true);
        canvas.localPosition = new Vector3(0f, aurelle ? 0.26f : 0.22f, 0f);
        canvas.localRotation = Quaternion.Euler(0f, 180f, 0f);
        RectTransform panel = CarExplorerHudStyle.Rect("Panel", canvas);
        CarExplorerHudStyle.Stretch(panel);
        // The glass takes rays, pokes and clicks, as the Car Explorer panel's does: nothing behind the window (the hero
        // car's parts) is picked or grabbed through it.
        CarExplorerHudStyle.Glass(panel, 26, 2f, true);
        // The grab-bar line under the floating window, as under the Car Explorer panel (a look, not a handle).
        TestDriveUi.Place(TestDriveUi.Rounded(canvas, "Grab Bar", 7, CarExplorerHudStyle.GrabBar).rectTransform,
            size.x * 0.5f - 60f, size.y + 16f, 120f, 14f);

        if (aurelle)
        {
            Configurator = DarkPatternsConfigurator.Build(this, panel);
            return;
        }

        eyebrowText = TestDriveUi.Label(panel, "Eyebrow", "", 17f, CarExplorerHudStyle.BlueText, TextAlignmentOptions.Left, FontStyles.Bold);
        TestDriveUi.Place(eyebrowText.rectTransform, 30f, 26f, 460f, 24f);
        TextMeshProUGUI title = TestDriveUi.Label(panel, "Model", Profile.DisplayName, 36f, CarExplorerHudStyle.TextPrimary,
            TextAlignmentOptions.Left, FontStyles.Bold);
        TestDriveUi.Place(title.rectTransform, 30f, 54f, 460f, 46f);
        TestDriveUi.Place(TestDriveUi.Label(panel, "Tagline", Profile.Tagline, 17f, CarExplorerHudStyle.TextSecondaryGlass,
            TextAlignmentOptions.Left).rectTransform, 30f, 104f, 460f, 24f);

        string[] values = { Profile.PowerText, Profile.SprintText, Profile.TopSpeedText };
        for (int i = 0; i < 3; i++)
        {
            float x = 30f + i * 156f;
            Image cell = TestDriveUi.Rounded(panel, "Figure " + i, 14, CarExplorerHudStyle.ControlIdle);
            TestDriveUi.Place(cell.rectTransform, x, 146f, 144f, 92f);
            TestDriveUi.Place(TestDriveUi.Label(cell.transform, "Value", values[i], 27f, CarExplorerHudStyle.TextPrimary,
                TextAlignmentOptions.Left, FontStyles.Bold).rectTransform, 16f, 14f, 120f, 34f);
            figureLabels[i] = TestDriveUi.Label(cell.transform, "Label", "", 15f, CarExplorerHudStyle.TextTertiaryGlass, TextAlignmentOptions.Left);
            TestDriveUi.Place(figureLabels[i].rectTransform, 16f, 54f, 120f, 22f);
        }

        // The driving mode: three segments.
        modeCaption = TestDriveUi.Label(panel, "Mode Caption", "", 13f, CarExplorerHudStyle.TextTertiaryGlass, TextAlignmentOptions.Left, FontStyles.Bold);
        TestDriveUi.Place(modeCaption.rectTransform, 30f, 254f, 460f, 18f);
        for (int i = 0; i < 3; i++)
        {
            int mode = i;
            modeFills[i] = TestDriveUi.Rounded(panel, "Mode " + i, 22, CarExplorerHudStyle.ControlIdle, true);
            TestDriveUi.Place(modeFills[i].rectTransform, 30f + i * 156f, 276f, 148f, 40f);
            Button b = modeFills[i].gameObject.AddComponent<Button>();
            b.transition = Selectable.Transition.None;
            b.onClick.AddListener(() => TestDriveModeChoice.Set(mode));
            modeTexts[i] = TestDriveUi.Label(modeFills[i].transform, "Name", "", 16f, CarExplorerHudStyle.TextPrimary, TextAlignmentOptions.Center, FontStyles.Bold);
            CarExplorerHudStyle.Stretch(modeTexts[i].rectTransform);
        }

        modeNote = TestDriveUi.Label(panel, "Mode Note", "", 13f, CarExplorerHudStyle.TextSecondaryGlass, TextAlignmentOptions.Left);
        TestDriveUi.Place(modeNote.rectTransform, 30f, 320f, 460f, 18f);

        // Radius 32 (the atlas's largest solid one) on the 68-unit button: a pill that batches with the panel.
        buttonFill = TestDriveUi.Rounded(panel, "Start Button", 32, CarExplorerHudStyle.Blue, true);
        TestDriveUi.Place(buttonFill.rectTransform, 30f, 346f, 460f, 68f);
        Button button = buttonFill.gameObject.AddComponent<Button>();
        button.transition = Selectable.Transition.None;
        button.onClick.AddListener(RequestDrive);
        var hover = buttonFill.gameObject.AddComponent<EventTrigger>();
        AddTrigger(hover, EventTriggerType.PointerEnter, () => pulse = 1f);
        AddTrigger(hover, EventTriggerType.PointerExit, () => pulse = 0f);
        buttonText = TestDriveUi.Label(buttonFill.transform, "Label", "", 26f, CarExplorerHudStyle.TextPrimary,
            TextAlignmentOptions.Center, FontStyles.Bold);
        CarExplorerHudStyle.Stretch(buttonText.rectTransform);

        hintText = TestDriveUi.Label(panel, "Hint", "", 14f, CarExplorerHudStyle.TextTertiaryGlass, TextAlignmentOptions.Center);
        TestDriveUi.Place(hintText.rectTransform, 30f, 426f, 460f, 24f);
        ApplyTexts();
    }

    private void ApplyTexts()
    {
        bool uz = DarkPatternsSession.Uzbek;
        textUzbek = uz;
        textsSet = true;
        eyebrowText.text = DarkPatternsText.Eyebrow.Get(uz);
        figureLabels[0].text = DarkPatternsText.Power.Get(uz);
        figureLabels[1].text = DarkPatternsText.Sprint.Get(uz);
        figureLabels[2].text = DarkPatternsText.TopSpeed.Get(uz);
        modeCaption.text = DarkPatternsText.Mode.Get(uz);
        for (int i = 0; i < 3; i++) modeTexts[i].text = TestDriveModeChoice.Name(i, uz);
        shownMode = -1;
        buttonText.text = DarkPatternsText.Start.Get(uz);
        hintText.text = DarkPatternsText.Hint.Get(uz);
    }

    private static void AddTrigger(EventTrigger trigger, EventTriggerType type, System.Action action)
    {
        var entry = new EventTrigger.Entry { eventID = type };
        entry.callback.AddListener(_ => action());
        trigger.triggers.Add(entry);
    }

    private void Update()
    {
        if (buttonFill == null) return;
        if (textsSet && DarkPatternsSession.Uzbek != textUzbek) ApplyTexts();
        if (shownMode != TestDriveModeChoice.Index)
        {
            shownMode = TestDriveModeChoice.Index;
            for (int i = 0; i < 3; i++) modeFills[i].color = i == shownMode ? CarExplorerHudStyle.RowSelected : CarExplorerHudStyle.ControlIdle;
            modeNote.text = TestDriveModeChoice.Description(shownMode, textUzbek);
        }
        float glow = pulse > 0f ? 0.18f + 0.08f * Mathf.Sin(Time.unscaledTime * 6f) : 0f;
        buttonFill.color = Color.Lerp(CarExplorerHudStyle.Blue, Color.white, glow);
    }
}

/// <summary>
/// The driving mode chosen at a stand (Comfort, Sport, Drift; Comfort by default): a thin wrapper over the handling's
/// own mode (TestDriveHandlingAssist), so the stands show the mode in force however it changed (M on the desktop while
/// seated cycles it too).
/// </summary>
public static class TestDriveModeChoice
{
    public static int Index => (int)TestDriveHandlingAssist.Current;

    public static void Set(int index)
    {
        var mode = (TestDriveHandlingAssist.Mode)Mathf.Clamp(index, 0, 2);
        if (mode == TestDriveHandlingAssist.Current) return;
        TestDriveHandlingAssist.SetMode(mode);
        Debug.Log("[Test Drive] Driving mode " + mode);
    }

    public static string Name(int index, bool uzbek) => TestDriveHandlingAssist.Name((TestDriveHandlingAssist.Mode)index, uzbek);
    public static string Description(int index, bool uzbek) => TestDriveHandlingAssist.Description((TestDriveHandlingAssist.Mode)index, uzbek);
}
