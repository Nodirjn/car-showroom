using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// The test drive's driver information. Only the car without a cluster behind the wheel (the Model 3,
/// <see cref="InstrumentKind.CentreScreenAndHud"/>) keeps the head-up display 2.3 m ahead of the eye: speed, the town
/// speed limit, the selector, a power bar and a status line. Every other car shows its own instruments
/// (<see cref="TestDriveInstruments"/>). Messages keep this class's API (<see cref="Toast"/>, <see cref="SetHold"/>,
/// <see cref="SetHelp"/>, <see cref="SetVisible"/>, <see cref="ResetIntro"/>) and go where the driver looks:
/// on the desktop to the bottom message line and controls card (<see cref="TestDriveMessages"/>); in the headset to the
/// Model 3's head-up display, or to the car's own display (depth tested) in the other cars.
/// </summary>
public sealed class TestDriveDashboard : MonoBehaviour
{
    public const int SpeedLimitKmh = 60;
    private const int Segments = 22;

    private TestDriveVehicle vehicle;
    private bool xr;
    private InstrumentKind kind = InstrumentKind.None;
    private TestDriveInstruments instruments;
    private TestDriveMessages messages;
    private RectTransform root;
    private CanvasGroup group;
    private TextMeshProUGUI speed, unit, gear, status, limit, rpmLabel;
    private int shownSpeed = int.MinValue;
    private int shownRpmTenths = int.MinValue;
    private readonly TextMeshProUGUI[] selector = new TextMeshProUGUI[4];
    private readonly Image[] segments = new Image[Segments];
    private Image limitRing, holdFill;
    private RectTransform holdBar;
    private TextMeshProUGUI holdLabel;
    private RectTransform helpCard;
    private CanvasGroup helpGroup;
    private bool helpRequested;
    private float introUntil = -1f;
    // The controls hint introduces itself once per test drive (the first time the visitor sits in a car).
    private static bool introShown;
    private TextMeshProUGUI toast;
    private float toastUntil;
    private float visible;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics() => introShown = false;

    /// <summary>True when the visitor drives in the headset (the hints name the controller buttons).</summary>
    public bool Xr => xr;
    /// <summary>The instruments this car shows (the head-up display only for <see cref="InstrumentKind.CentreScreenAndHud"/>).</summary>
    public InstrumentKind Kind => kind;
    /// <summary>The head-up display's speed panel exists (the Model 3 only).</summary>
    public bool HasHud => kind == InstrumentKind.CentreScreenAndHud && root != null;
    /// <summary>The desktop message line and controls card (null in the headset).</summary>
    public TestDriveMessages Messages => messages;

    public static TestDriveDashboard Create(TestDriveVehicle vehicle, bool xr)
    {
        TestDriveDashboard dash = vehicle.HudAnchor.gameObject.AddComponent<TestDriveDashboard>();
        dash.vehicle = vehicle;
        dash.xr = xr;
        dash.kind = TestDriveInstruments.KindOf(vehicle.Profile);
        dash.instruments = vehicle.GetComponent<TestDriveInstruments>();
        dash.Build();
        dash.SetVisible(false);
        return dash;
    }

    private bool Hud => kind == InstrumentKind.CentreScreenAndHud;

    private void Build()
    {
        if (!xr) messages = TestDriveMessages.Create(transform);
        if (Hud) BuildHud();
        else if (xr) BuildHeadsetCard();
    }

    // ------------------------------------------------------------------ Model 3 head-up display

    private void BuildHud()
    {
        root = TestDriveUi.WorldCanvas("Head Up Display", transform, new Vector2(760f, 300f), 0.00085f, false, 500);
        root.localRotation = Quaternion.identity;
        group = CarExplorerHudStyle.Group(root);

        Image back = TestDriveUi.Rounded(root, "Backing", 26, TestDriveUi.HudBacking);
        CarExplorerHudStyle.Stretch(back.rectTransform);

        // Speed.
        speed = TestDriveUi.Label(root, "Speed", "0", 150f, TestDriveUi.HudWhite, TextAlignmentOptions.Right, FontStyles.Bold);
        TestDriveUi.Place(speed.rectTransform, 18f, 18f, 260f, 150f);
        unit = TestDriveUi.Label(root, "Unit", "km/h", 26f, TestDriveUi.HudDim, TextAlignmentOptions.Right);
        TestDriveUi.Place(unit.rectTransform, 18f, 166f, 260f, 32f);

        // Town speed limit sign.
        limitRing = CarExplorerHudStyle.Image("Limit Ring", root, CarExplorerHudStyle.Rounded(40, 9f), TestDriveUi.HudRed);
        TestDriveUi.Place(limitRing.rectTransform, 292f, 40f, 80f, 80f);
        Image limitFace = CarExplorerHudStyle.Image("Limit Face", limitRing.transform, CarExplorerHudStyle.Rounded(31), new Color(1f, 1f, 1f, 0.92f));
        TestDriveUi.Place(limitFace.rectTransform, 9f, 9f, 62f, 62f);
        limit = TestDriveUi.Label(limitRing.transform, "Limit", SpeedLimitKmh.ToString(), 30f, new Color(0.08f, 0.08f, 0.1f),
            TextAlignmentOptions.Center, FontStyles.Bold);
        CarExplorerHudStyle.Stretch(limit.rectTransform);

        // Selector and gear.
        Image gearBox = TestDriveUi.Rounded(root, "Gear Box", 18, new Color(1f, 1f, 1f, 0.07f));
        TestDriveUi.Place(gearBox.rectTransform, 392f, 24f, 140f, 120f);
        gear = TestDriveUi.Label(gearBox.transform, "Gear", "P", 72f, TestDriveUi.HudCyan, TextAlignmentOptions.Center, FontStyles.Bold);
        CarExplorerHudStyle.Stretch(gear.rectTransform);
        string[] letters = { "P", "R", "N", "D" };
        for (int i = 0; i < 4; i++)
        {
            selector[i] = TestDriveUi.Label(root, "Selector " + letters[i], letters[i], 26f, TestDriveUi.HudDim,
                TextAlignmentOptions.Center, FontStyles.Bold);
            TestDriveUi.Place(selector[i].rectTransform, 392f + i * 35f, 150f, 35f, 34f);
        }

        // Rev bar (or power bar).
        rpmLabel = TestDriveUi.Label(root, "Rev Label", "×1000 r/min", 20f, TestDriveUi.HudDim, TextAlignmentOptions.Left);
        TestDriveUi.Place(rpmLabel.rectTransform, 556f, 30f, 190f, 26f);
        for (int i = 0; i < Segments; i++)
        {
            Image segment = TestDriveUi.Rounded(root, "Rev " + i, 3, new Color(1f, 1f, 1f, 0.12f));
            float h = 30f + i * 2.6f;
            TestDriveUi.Place(segment.rectTransform, 556f + i * 8.6f, 150f - h, 6f, h);
            segments[i] = segment;
        }

        status = TestDriveUi.Label(root, "Status", "", 24f, TestDriveUi.HudDim, TextAlignmentOptions.Left);
        TestDriveUi.Place(status.rectTransform, 556f, 160f, 190f, 34f);

        // In the headset the head-up display also carries the toasts, the hold bar and the controls card; on the
        // desktop they are on the message line (TestDriveMessages).
        if (xr)
        {
            BuildToastAndHold(root);
            BuildHelp(root, -420f, 0f);
        }
        TestDriveUi.MakeOverlay(root);
    }

    private void BuildToastAndHold(RectTransform parent)
    {
        toast = TestDriveUi.Label(parent, "Toast", "", 26f, TestDriveUi.HudAmber, TextAlignmentOptions.Center, FontStyles.Bold);
        TestDriveUi.Place(toast.rectTransform, 20f, 214f, 720f, 34f);

        holdBar = CarExplorerHudStyle.Rect("Hold Bar", parent);
        TestDriveUi.Place(holdBar, 180f, 258f, 400f, 10f);
        Image holdBack = TestDriveUi.Rounded(holdBar, "Back", 5, new Color(1f, 1f, 1f, 0.15f));
        CarExplorerHudStyle.Stretch(holdBack.rectTransform);
        holdFill = TestDriveUi.Rounded(holdBar, "Fill", 5, TestDriveUi.HudCyan);
        holdFill.rectTransform.anchorMin = new Vector2(0f, 0f);
        holdFill.rectTransform.anchorMax = new Vector2(0f, 1f);
        holdFill.rectTransform.pivot = new Vector2(0f, 0.5f);
        holdFill.rectTransform.offsetMin = Vector2.zero;
        holdFill.rectTransform.offsetMax = Vector2.zero;
        holdLabel = TestDriveUi.Label(holdBar, "Label", "", 20f, TestDriveUi.HudWhite, TextAlignmentOptions.Right, FontStyles.Bold);
        TestDriveUi.Place(holdLabel.rectTransform, -170f, -9f, 160f, 28f);
        holdBar.gameObject.SetActive(false);
    }

    /// <summary>
    /// Headset, cars with their own instruments: the controls card (and, if the car's display cannot carry them, the
    /// toasts and hold bar) on a depth-tested panel where the head-up display was. Nothing here draws over the cabin.
    /// </summary>
    private void BuildHeadsetCard()
    {
        root = TestDriveUi.WorldCanvas("Controls Panel", transform, new Vector2(760f, 300f), 0.00085f, false, 500);
        root.localRotation = Quaternion.identity;
        root.localPosition = new Vector3(0f, 0.12f, 0f);
        group = CarExplorerHudStyle.Group(root);
        if (instruments == null) BuildToastAndHold(root);
        BuildHelp(root, 180f, -40f);
    }

    private void BuildHelp(RectTransform parent, float x, float y)
    {
        helpCard = CarExplorerHudStyle.Rect("Controls", parent);
        TestDriveUi.Place(helpCard, x, y, 400f, 362f);
        helpGroup = CarExplorerHudStyle.Group(helpCard);
        helpGroup.alpha = 0f;
        Image back = TestDriveUi.Rounded(helpCard, "Backing", 22, TestDriveUi.HudBacking);
        CarExplorerHudStyle.Stretch(back.rectTransform);
        TestDriveUi.Place(TestDriveUi.Label(helpCard, "Title", "CONTROLS", 18f, TestDriveUi.HudCyan, TextAlignmentOptions.Left,
            FontStyles.Bold).rectTransform, 22f, 16f, 360f, 24f);
        string[,] rows =
        {
            { "Right trigger", "Accelerate" }, { "Left trigger", "Brake" }, { "Thumbstick", "Steer" },
            { "Grips", "Hold the wheel" }, { "A", "Drive / Reverse" }, { "R stick click", "Handbrake" },
            { "B", "Get out (stopped)" }, { "Y  /  X", "Horn  /  Lights" }, { "L stick click", "Recentre seat" },
            { "Hold L stick", "Repair / recover" }, { "Hold Menu", "Back to showroom" }
        };
        for (int i = 0; i < rows.GetLength(0); i++)
        {
            float row = 48f + i * 27f;
            TestDriveUi.Place(TestDriveUi.Label(helpCard, "Key " + i, rows[i, 0], 19f, TestDriveUi.HudWhite, TextAlignmentOptions.Left,
                FontStyles.Bold).rectTransform, 22f, row, 160f, 26f);
            TestDriveUi.Place(TestDriveUi.Label(helpCard, "Action " + i, rows[i, 1], 19f, TestDriveUi.HudDim, TextAlignmentOptions.Left)
                .rectTransform, 186f, row, 200f, 26f);
        }
    }

    // ------------------------------------------------------------------ API (unchanged call sites)

    public void SetVisible(bool on)
    {
        if (root != null) root.gameObject.SetActive(on);
        if (messages != null) messages.SetVisible(on);
        if (instruments != null) instruments.SetIgnition(on);
        if (on && !introShown)
        {
            introShown = true;
            if (messages != null) messages.ShowIntro();
            else introUntil = Time.time + 10f;
        }
        visible = on ? 1f : 0f;
    }

    /// <summary>A new test drive: the controls hint introduces itself again at the visitor's first time in the seat.</summary>
    public static void ResetIntro() => introShown = false;

    /// <summary>Show the controls card while true (F1 held, or the menu button held in the headset). Call every frame.</summary>
    public void SetHelp(bool on)
    {
        helpRequested = on;
        if (messages != null) messages.SetHelp(on);
    }

    public void Toast(string text, float seconds)
    {
        if (messages != null)
        {
            // The seating toast ("W: go, S: brake ...") repeats what the controls hint already says: keep the hint.
            if (messages.IntroShowing && text != null && text.StartsWith("W: go", System.StringComparison.Ordinal)) return;
            messages.Toast(text, seconds);
            return;
        }
        if (toast == null && instruments != null) { instruments.Message(text, seconds); return; }
        if (toast == null) return;
        toast.text = text;
        toastUntil = Time.time + seconds;
    }

    /// <summary>Progress (0..1) of the "back to showroom" hold; 0 hides the bar.</summary>
    public void SetHold(float progress) => SetHold(progress, null);

    /// <summary>Progress (0..1) of a hold, with what it does ("Hold to repair"); 0 hides the bar.</summary>
    public void SetHold(float progress, string label)
    {
        if (messages != null) { messages.SetHold(progress, label); return; }
        if (holdBar == null && instruments != null) { instruments.SetHold(progress, label); return; }
        if (holdBar == null) return;
        bool on = progress > 0.01f;
        if (holdBar.gameObject.activeSelf != on) holdBar.gameObject.SetActive(on);
        if (!on) return;
        holdFill.rectTransform.anchorMax = new Vector2(Mathf.Clamp01(progress), 1f);
        string text = label ?? string.Empty;
        if (!string.Equals(holdLabel.text, text)) holdLabel.text = text;
    }

    // ------------------------------------------------------------------ per frame

    private void LateUpdate()
    {
        if (vehicle == null) return;
        // The repair hint whenever the damaged car stands still.
        bool repairHint = visible > 0f && vehicle.Damaged && vehicle.SpeedKmh < 1f;
        if (messages != null) messages.SetPersistent(repairHint ? "Hold T to repair" : null);
        else if (instruments != null && toast == null) instruments.SetPersistent("Hold the left stick to repair", repairHint);

        if (root == null || !root.gameObject.activeSelf) return;
        if (helpGroup != null)
        {
            // Controls card (headset): for the first 10 s of the test drive, then only on request.
            bool showHelp = helpRequested || Time.time < introUntil;
            helpGroup.alpha = Mathf.MoveTowards(helpGroup.alpha, showHelp ? 1f : 0f, Time.deltaTime * 2.5f);
        }
        if (toast != null && Time.time > toastUntil && toast.text.Length > 0) toast.text = "";
        group.alpha = Mathf.MoveTowards(group.alpha, visible, Time.deltaTime * 3f);
        if (Hud) UpdateHud();
    }

    // "Sport mode" / "Drift mode" in the otherwise empty status line (H1's driving modes), built once.
    private static readonly string[] modeLines = new string[3];

    private static string ModeLine()
    {
        TestDriveHandlingAssist.Mode mode = TestDriveHandlingAssist.Current;
        if (mode == TestDriveHandlingAssist.Mode.Comfort) return string.Empty;
        int i = (int)mode;
        if (i < 0 || i >= modeLines.Length) return string.Empty;
        return modeLines[i] ?? (modeLines[i] = TestDriveHandlingAssist.Name(mode) + " mode");
    }

    private void UpdateHud()
    {
        TestDriveCarProfile profile = vehicle.Profile;
        int kmh = Mathf.RoundToInt(vehicle.SpeedKmh);
        if (kmh != shownSpeed)
        {
            // SetText formats into TMP's own buffer: no string per frame.
            shownSpeed = kmh;
            speed.SetText("{0}", kmh);
        }
        bool speeding = kmh > SpeedLimitKmh + 2;
        speed.color = speeding ? TestDriveUi.HudAmber : TestDriveUi.HudWhite;
        limitRing.color = speeding ? Color.Lerp(TestDriveUi.HudRed, Color.white, 0.5f + 0.5f * Mathf.Sin(Time.time * 8f)) : TestDriveUi.HudRed;

        gear.text = vehicle.GearLabel;
        gear.color = vehicle.ShiftedRecently ? Color.white : (vehicle.CurrentSelector == TestDriveVehicle.Selector.R ? TestDriveUi.HudAmber : TestDriveUi.HudCyan);
        for (int i = 0; i < 4; i++)
            selector[i].color = (int)vehicle.CurrentSelector == i ? TestDriveUi.HudCyan : new Color(1f, 1f, 1f, 0.3f);

        float fraction;
        if (profile.IsElectric)
        {
            if (shownRpmTenths != -1)
            {
                shownRpmTenths = -1;
                rpmLabel.text = "POWER";
            }
            fraction = vehicle.EngineRunning ? Mathf.Clamp01(vehicle.Throttle * Mathf.Clamp01(vehicle.SpeedKmh / 8f + 0.2f)) : 0f;
        }
        else
        {
            // Only when the shown value changes, formatted into TMP's buffer: no string per frame.
            int tenths = Mathf.RoundToInt(vehicle.Rpm / 100f);
            if (tenths != shownRpmTenths)
            {
                shownRpmTenths = tenths;
                rpmLabel.SetText("{0:1}  ×1000 r/min", tenths / 10f);
            }
            fraction = Mathf.Clamp01(vehicle.Rpm / (profile.RedlineRpm * 1.05f));
        }
        int lit = Mathf.RoundToInt(fraction * Segments);
        for (int i = 0; i < Segments; i++)
        {
            float at = (i + 0.5f) / Segments;
            Color on = at > 0.86f ? TestDriveUi.HudRed : at > 0.72f ? TestDriveUi.HudAmber : TestDriveUi.HudCyan;
            if (profile.IsElectric) on = TestDriveUi.HudGreen;
            segments[i].color = i < lit ? on : new Color(1f, 1f, 1f, 0.1f);
        }

        // One assignment per frame (the same literal when nothing changed, so TMP does not rebuild).
        string line;
        if (vehicle.EngineStarting) line = profile.IsElectric ? "Starting…" : "Cranking…";
        else if (!vehicle.EngineRunning) line = "Engine off";
        else if (vehicle.Handbrake && vehicle.CurrentSelector != TestDriveVehicle.Selector.P) line = "Handbrake";
        else if (vehicle.CurrentSelector == TestDriveVehicle.Selector.P) line = xr ? "Ready · press A" : "Ready · press R";
        else line = vehicle.LightsOn ? "Lights on" : ModeLine();
        if (!ReferenceEquals(status.text, line)) status.text = line;
    }
}
