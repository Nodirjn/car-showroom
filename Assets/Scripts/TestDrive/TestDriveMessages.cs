using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// The desktop test drive's messages, on a screen-space overlay canvas in the Car Explorer HUD font: one line at the
/// bottom centre (the controls hint for the first 8 s in the seat, then toasts, the repair hint at a stop, and holds
/// with a 3 px progress line under the text) and, while F1 is held, the full controls card at the bottom left on a
/// 35 % black backing. Everything fades over 0.6 s; the canvas is disabled when nothing shows. Text is set only when
/// it changes: no allocation per frame.
/// </summary>
public sealed class TestDriveMessages : MonoBehaviour
{
    public const string Hint = "W/S drive   A/D steer   R drive/reverse   F1 all controls";
    public const float IntroSeconds = 8f;
    public const float FadeSeconds = 0.6f;

    private static readonly string[,] Rows =
    {
        { "W / S", "Accelerate / brake" }, { "A / D", "Steer" }, { "R", "Drive / Reverse" },
        { "Space", "Handbrake" }, { "E", "Get out (stopped)" }, { "H  /  L", "Horn  /  Lights" },
        { "V  /  C", "Camera  /  Recentre" }, { "Mouse", "Look around" }, { "Hold T", "Repair / recover" },
        { "Hold F1", "Show controls" }, { "Hold Backspace", "Back to showroom" }
    };

    private Canvas canvas;
    private CanvasGroup lineGroup, cardGroup;
    private TextMeshProUGUI line;
    private RectTransform lineBack;
    private RectTransform holdTrack, holdFill;
    private string shown = string.Empty;
    private string toast = string.Empty;
    private float toastUntil;
    private float introUntil = -1f;
    private string persistent;
    private string holdLabel;
    private float hold;
    private bool help, visible;

    public bool LineShowing => canvas != null && canvas.enabled && lineGroup.alpha > 0.01f;
    public float LineAlpha => lineGroup != null ? lineGroup.alpha : 0f;
    public string LineText => shown;
    public bool CardShowing => canvas != null && canvas.enabled && cardGroup.alpha > 0.01f;
    public bool HoldShowing => holdTrack != null && holdTrack.gameObject.activeSelf && LineShowing;
    public float HoldProgress => hold;
    /// <summary>The controls hint is (still) due: the first <see cref="IntroSeconds"/> in the seat.</summary>
    public bool IntroShowing => visible && Time.time < introUntil;

    public static TestDriveMessages Create(Transform parent)
    {
        var go = new GameObject("Test Drive Messages", typeof(RectTransform)) { layer = CarExplorerHudStyle.UiLayer };
        go.transform.SetParent(parent, false);
        TestDriveMessages messages = go.AddComponent<TestDriveMessages>();
        messages.Build();
        return messages;
    }

    private void Build()
    {
        canvas = gameObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 400;
        CanvasScaler scaler = gameObject.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 1f;
        var root = (RectTransform)transform;

        // Bottom-centre line.
        RectTransform lineRoot = CarExplorerHudStyle.Rect("Line", root);
        lineRoot.anchorMin = lineRoot.anchorMax = new Vector2(0.5f, 0f);
        lineRoot.pivot = new Vector2(0.5f, 0f);
        lineRoot.anchoredPosition = new Vector2(0f, 42f);
        lineRoot.sizeDelta = new Vector2(1200f, 44f);
        lineGroup = CarExplorerHudStyle.Group(lineRoot);
        lineGroup.alpha = 0f;
        Image back = TestDriveUi.Rounded(lineRoot, "Backing", 12, new Color(0f, 0f, 0f, 0.35f));
        lineBack = back.rectTransform;
        lineBack.anchorMin = lineBack.anchorMax = new Vector2(0.5f, 0.5f);
        lineBack.pivot = new Vector2(0.5f, 0.5f);
        lineBack.sizeDelta = new Vector2(400f, 44f);
        line = TestDriveUi.Label(lineRoot, "Text", string.Empty, 22f, TestDriveUi.HudWhite, TextAlignmentOptions.Center, FontStyles.Bold);
        CarExplorerHudStyle.Stretch(line.rectTransform, 0f, 0f, 0f, 4f);
        holdTrack = CarExplorerHudStyle.Rect("Hold", lineRoot);
        holdTrack.anchorMin = holdTrack.anchorMax = new Vector2(0.5f, 0f);
        holdTrack.pivot = new Vector2(0.5f, 0f);
        holdTrack.anchoredPosition = new Vector2(0f, 2f);
        holdTrack.sizeDelta = new Vector2(360f, 3f);
        Image track = CarExplorerHudStyle.Image("Track", holdTrack, null, new Color(1f, 1f, 1f, 0.2f));
        CarExplorerHudStyle.Stretch(track.rectTransform);
        Image fill = CarExplorerHudStyle.Image("Fill", holdTrack, null, TestDriveUi.HudCyan);
        holdFill = fill.rectTransform;
        holdFill.anchorMin = Vector2.zero;
        holdFill.anchorMax = new Vector2(0f, 1f);
        holdFill.pivot = new Vector2(0f, 0.5f);
        holdFill.offsetMin = holdFill.offsetMax = Vector2.zero;
        holdTrack.gameObject.SetActive(false);

        // Controls card, bottom left.
        RectTransform card = CarExplorerHudStyle.Rect("Controls", root);
        card.anchorMin = card.anchorMax = Vector2.zero;
        card.pivot = Vector2.zero;
        card.anchoredPosition = new Vector2(36f, 36f);
        int rows = Rows.GetLength(0);
        card.sizeDelta = new Vector2(420f, 58f + rows * 28f);
        cardGroup = CarExplorerHudStyle.Group(card);
        cardGroup.alpha = 0f;
        Image cardBack = TestDriveUi.Rounded(card, "Backing", 16, new Color(0f, 0f, 0f, 0.35f));
        CarExplorerHudStyle.Stretch(cardBack.rectTransform);
        TestDriveUi.Place(TestDriveUi.Label(card, "Title", "CONTROLS", 18f, TestDriveUi.HudCyan, TextAlignmentOptions.Left, FontStyles.Bold)
            .rectTransform, 22f, 16f, 360f, 24f);
        for (int i = 0; i < rows; i++)
        {
            float y = 48f + i * 28f;
            TestDriveUi.Place(TestDriveUi.Label(card, "Key " + i, Rows[i, 0], 19f, TestDriveUi.HudWhite, TextAlignmentOptions.Left,
                FontStyles.Bold).rectTransform, 22f, y, 170f, 26f);
            TestDriveUi.Place(TestDriveUi.Label(card, "Action " + i, Rows[i, 1], 19f, TestDriveUi.HudDim, TextAlignmentOptions.Left)
                .rectTransform, 196f, y, 210f, 26f);
        }
        canvas.enabled = false;
    }

    /// <summary>Seated (true) or not: nothing shows while the visitor is out of the car.</summary>
    public void SetVisible(bool on)
    {
        visible = on;
        if (!on)
        {
            introUntil = -1f;
            toastUntil = 0f;
            hold = 0f;
        }
    }

    /// <summary>The controls hint, for <see cref="IntroSeconds"/> from now.</summary>
    public void ShowIntro() => introUntil = Time.time + IntroSeconds;

    public void Toast(string text, float seconds)
    {
        toast = text ?? string.Empty;
        toastUntil = Time.time + seconds;
    }

    /// <summary>Progress (0..1) of a hold, shown as a 3 px line under its label; 0 hides it.</summary>
    public void SetHold(float progress, string label)
    {
        hold = progress > 0.01f ? Mathf.Clamp01(progress) : 0f;
        holdLabel = label;
    }

    public void SetHelp(bool on) => help = on;

    /// <summary>A hint that shows while nothing else does (null clears it).</summary>
    public void SetPersistent(string text) => persistent = text;

    private void LateUpdate()
    {
        if (canvas == null) return;
        float now = Time.time;
        string text = string.Empty;
        bool holding = visible && hold > 0f;
        if (holding) text = string.IsNullOrEmpty(holdLabel) ? "Hold" : holdLabel;
        else if (visible && now < toastUntil && toast.Length > 0) text = toast;
        else if (visible && !string.IsNullOrEmpty(persistent)) text = persistent;
        else if (visible && now < introUntil) text = Hint;

        float step = Time.unscaledDeltaTime / FadeSeconds;
        if (text.Length > 0 && !ReferenceEquals(text, shown))
        {
            shown = text;
            line.text = text;
            lineBack.sizeDelta = new Vector2(Mathf.Min(1180f, line.GetPreferredValues(text).x + 44f), 44f);
            holdTrack.sizeDelta = new Vector2(Mathf.Max(120f, lineBack.sizeDelta.x - 44f), 3f);
        }
        lineGroup.alpha = Mathf.MoveTowards(lineGroup.alpha, text.Length > 0 ? 1f : 0f, step);
        if (holdTrack.gameObject.activeSelf != holding) holdTrack.gameObject.SetActive(holding);
        if (holding) holdFill.anchorMax = new Vector2(hold, 1f);
        cardGroup.alpha = Mathf.MoveTowards(cardGroup.alpha, visible && help ? 1f : 0f, step * 2f);
        bool any = lineGroup.alpha > 0f || cardGroup.alpha > 0f;
        if (canvas.enabled != any) canvas.enabled = any;
    }
}
