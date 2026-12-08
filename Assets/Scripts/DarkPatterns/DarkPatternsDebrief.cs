using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// The reveal: a glass panel in front of the visitor listing the three dark patterns used on them, with their own
/// numbers (pedestrians who admired them by script and their photos, seconds of gaze before the "personal" offer,
/// expensive options rewarded by vibration and what the options added to the price) and a line on how to recognise
/// each. It appears when the visitor gets out of the test car, again when they are back in the showroom, and when they
/// open the Car Explorer's Options tab (or press its button there). It closes with its button or when the visitor
/// walks away from it.
/// </summary>
public sealed class DarkPatternsDebrief : MonoBehaviour
{
    public static DarkPatternsDebrief Instance { get; private set; }
    /// <summary>The darker backing under the demo's glass panels, so they read against a bright sky or showroom.</summary>
    public static readonly Color Backing = new Color(0.025f, 0.03f, 0.045f, 0.62f);
    private static readonly Color CardFill = new Color(1f, 1f, 1f, 0.07f);
    // The debrief is read in front of other windows (the stand's): nearly opaque.
    private static readonly Color DebriefBacking = new Color(0.025f, 0.03f, 0.045f, 0.86f);

    private Transform root;
    private TextMeshProUGUI eyebrow, title, footer, closeText;
    private readonly TextMeshProUGUI[] names = new TextMeshProUGUI[3];
    private readonly TextMeshProUGUI[] numbers = new TextMeshProUGUI[3];
    private readonly TextMeshProUGUI[] hows = new TextMeshProUGUI[3];
    private bool wasSeated;
    private float showAt = -1f;
    private string pendingReason;
    private bool shownUzbek;
    private float shownAt;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics() => Instance = null;

    /// <summary>Design decision: the reveal is not shown to visitors; the techniques act unannounced. Flip to true to
    /// bring the debrief back (Options tile and the Options-tab trigger both honour it).</summary>
    public static readonly bool RevealEnabled = false;

    public bool Visible => root != null && root.gameObject.activeSelf;
    public Transform Panel => root;

    private void Awake()
    {
        Instance = this;
        TestDriveManager.DriveEnded += OnDriveEnded;
        DarkPatternsSession.Changed += OnChanged;
    }

    private void OnDestroy()
    {
        TestDriveManager.DriveEnded -= OnDriveEnded;
        DarkPatternsSession.Changed -= OnChanged;
        if (Instance == this) Instance = null;
    }

    private void OnDriveEnded() => Schedule("back in the showroom", 1.4f);

    private void OnChanged()
    {
        if (Visible) ApplyTexts();
    }

    private void Schedule(string reason, float delay)
    {
        pendingReason = reason;
        showAt = Time.time + delay;
    }

    private void Update()
    {
        TestDriveManager manager = TestDriveManager.Instance;
        bool seated = manager != null && manager.TryGetDrive(out _, out _, out _);
        if (wasSeated && !seated) Schedule("left the car", 1.3f);
        wasSeated = seated;
        if (showAt > 0f && Time.time >= showAt)
        {
            showAt = -1f;
            if (!seated) Show(pendingReason);
        }
        if (!Visible) return;
        if (DarkPatternsSession.Uzbek != shownUzbek) ApplyTexts();
        Camera view = Camera.main;
        // Gone when the visitor walks away from it, or sits in the car again.
        if (seated || (view != null && Time.time - shownAt > 1f && (view.transform.position - root.position).sqrMagnitude > 5f * 5f))
            Hide();
    }

    /// <summary>Shows the debrief in front of the visitor, with the numbers as they are now.</summary>
    public void Show(string reason)
    {
        if (!RevealEnabled) return;
        Camera view = Camera.main;
        if (view == null) return;
        if (root == null) Build();
        Transform head = view.transform;
        Vector3 forward = head.forward;
        forward.y = 0f;
        if (forward.sqrMagnitude < 1e-4f) forward = Vector3.forward;
        forward.Normalize();
        Vector3 at = head.position + forward * 1.0f + Vector3.down * 0.08f;
        root.SetPositionAndRotation(at, Quaternion.LookRotation(forward, Vector3.up));
        root.gameObject.SetActive(true);
        shownAt = Time.time;
        ApplyTexts();
        DarkPatternsSession.Log("DEBRIEF shown (" + reason + "): admirers " + DarkPatternsSession.Admirers + ", photos " +
                                DarkPatternsSession.Photos + ", gaze before offer " + DarkPatternsSession.OfferGazeSeconds.ToString("0.0") +
                                " s (" + (DarkPatternsSession.OfferCarName ?? "no offer") + "), gaze total " +
                                DarkPatternsSession.GazeTotalSeconds.ToString("0.0") + " s, expensive rewards " +
                                DarkPatternsSession.ExpensiveRewards + ", cheap clicks " + DarkPatternsSession.CheapClicks +
                                ", options " + DarkPatternsSession.Price(DarkPatternsSession.ExtrasPrice, false) + ", honest " +
                                DarkPatternsSession.HonestMode);
    }

    public void Hide()
    {
        if (root != null) root.gameObject.SetActive(false);
    }

    private void Build()
    {
        root = new GameObject("Dark Patterns Debrief").transform;
        root.SetParent(transform, false);
        RectTransform canvas = TestDriveUi.WorldCanvas("Debrief Panel", root, new Vector2(700f, 650f), 0.001f, true, 10);
        RectTransform panel = CarExplorerHudStyle.Rect("Panel", canvas);
        CarExplorerHudStyle.Stretch(panel);
        CarExplorerHudStyle.Glass(panel, 26, 2f, true);
        CarExplorerHudStyle.Stretch(TestDriveUi.Rounded(panel, "Backing", 26, DebriefBacking).rectTransform);
        TestDriveUi.Place(TestDriveUi.Rounded(canvas, "Grab Bar", 7, CarExplorerHudStyle.GrabBar).rectTransform, 290f, 666f, 120f, 14f);
        eyebrow = Label(panel, "Eyebrow", 16f, CarExplorerHudStyle.Accent, FontStyles.Bold, 32f, 24f, 636f, 22f);
        title = Label(panel, "Title", 25f, CarExplorerHudStyle.TextPrimary, FontStyles.Bold, 32f, 48f, 636f, 64f);
        for (int i = 0; i < 3; i++)
        {
            float y = 122f + i * 152f;
            Image card = TestDriveUi.Rounded(panel, "Technique " + i, 16, CardFill);
            TestDriveUi.Place(card.rectTransform, 24f, y, 652f, 142f);
            names[i] = Label(card.transform, "Name", 18f, CarExplorerHudStyle.Accent, FontStyles.Bold, 16f, 10f, 620f, 24f);
            numbers[i] = Label(card.transform, "Numbers", 16f, CarExplorerHudStyle.TextPrimary, FontStyles.Normal, 16f, 38f, 620f, 48f);
            hows[i] = Label(card.transform, "How", 14f, CarExplorerHudStyle.TextSecondaryGlass, FontStyles.Italic, 16f, 88f, 620f, 48f);
        }
        footer = Label(panel, "Footer", 13f, CarExplorerHudStyle.TextSecondaryGlass, FontStyles.Normal, 32f, 586f, 470f, 44f);
        Image close = TestDriveUi.Rounded(panel, "Close", 22, CarExplorerHudStyle.Blue, true);
        TestDriveUi.Place(close.rectTransform, 524f, 586f, 152f, 44f);
        Button b = close.gameObject.AddComponent<Button>();
        b.transition = Selectable.Transition.None;
        b.onClick.AddListener(Hide);
        closeText = Label(close.transform, "Label", 16f, CarExplorerHudStyle.TextPrimary, FontStyles.Bold, 0f, 0f, 152f, 44f);
        closeText.alignment = TextAlignmentOptions.Center;
        root.gameObject.SetActive(false);
    }

    private static TextMeshProUGUI Label(Transform parent, string name, float size, Color color, FontStyles style, float x, float y, float w, float h)
    {
        TextMeshProUGUI t = TestDriveUi.Label(parent, name, "", size, color, TextAlignmentOptions.TopLeft, style);
        t.textWrappingMode = TextWrappingModes.Normal;
        t.overflowMode = TextOverflowModes.Ellipsis;
        TestDriveUi.Place(t.rectTransform, x, y, w, h);
        return t;
    }

    private void ApplyTexts()
    {
        if (root == null) return;
        bool uz = DarkPatternsSession.Uzbek;
        shownUzbek = uz;
        eyebrow.text = DarkPatternsText.DebriefEyebrow.Get(uz);
        title.text = DarkPatternsText.DebriefTitle.Get(uz);
        names[0].text = DarkPatternsText.SocialName.Get(uz);
        numbers[0].text = DarkPatternsSession.Drives > 0
            ? string.Format(DarkPatternsText.SocialNumbers.Get(uz), DarkPatternsSession.Admirers, DarkPatternsSession.Photos)
            : DarkPatternsText.SocialNone.Get(uz);
        hows[0].text = DarkPatternsText.SocialHow.Get(uz);
        names[1].text = DarkPatternsText.GazeName.Get(uz);
        int dwell = Mathf.RoundToInt(DarkPatternsSession.OfferDwellSeconds);
        numbers[1].text = DarkPatternsSession.OffersShown > 0
            ? string.Format(DarkPatternsText.GazeNumbers.Get(uz), DarkPatternsSession.OfferCarName,
                DarkPatternsSession.OfferGazeSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture).Replace('.', uz ? ',' : '.'), dwell)
            : string.Format(DarkPatternsText.GazeNone.Get(uz), Mathf.RoundToInt(DarkPatternsSession.GazeTotalSeconds), dwell);
        hows[1].text = DarkPatternsText.GazeHow.Get(uz);
        names[2].text = DarkPatternsText.HapticName.Get(uz);
        numbers[2].text = string.Format(DarkPatternsText.HapticNumbers.Get(uz), DarkPatternsSession.ExpensiveRewards,
            DarkPatternsSession.CheapClicks, DarkPatternsSession.Price(DarkPatternsSession.ExtrasPrice, uz));
        hows[2].text = DarkPatternsText.HapticHow.Get(uz);
        footer.text = (DarkPatternsSession.HonestMode ? DarkPatternsText.HonestOn : DarkPatternsText.HonestOff).Get(uz);
        closeText.text = DarkPatternsText.Close.Get(uz);
    }
}
