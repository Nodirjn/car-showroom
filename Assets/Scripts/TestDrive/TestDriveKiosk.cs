using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// A "Test drive" window beside each showroom display: a semi-transparent glass panel floating in the air (in the
/// style of the Car Explorer panel, with its grab-bar line under it) with the car's figures and a button. The button
/// works with a fingertip, the XR rays and the desktop mouse; on the desktop, G while looking at the car or the
/// window does the same. An invisible box under the window keeps the walking body out of it.
/// </summary>
public sealed class TestDriveKiosk : MonoBehaviour
{
    public int Index;
    public Transform Display;
    public TestDriveCarProfile Profile;
    public System.Action<int> Requested;

    private Image buttonFill;
    private TextMeshProUGUI buttonText;
    private float pulse;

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
        var pivot = new GameObject("Panel Tilt").transform;
        pivot.SetParent(transform, false);
        pivot.localPosition = new Vector3(0f, 1.16f, 0.02f);
        pivot.localRotation = Quaternion.Euler(-10f, 0f, 0f);

        // 520 x 400 px at 1 mm per px: a 52 x 40 cm screen.
        RectTransform canvas = TestDriveUi.WorldCanvas("Test Drive Panel", pivot, new Vector2(520f, 400f), 0.001f, true);
        canvas.localPosition = new Vector3(0f, 0.2f, 0f);
        canvas.localRotation = Quaternion.Euler(0f, 180f, 0f);
        RectTransform panel = CarExplorerHudStyle.Rect("Panel", canvas);
        CarExplorerHudStyle.Stretch(panel);
        // The glass takes rays, pokes and clicks, as the Car Explorer panel's does: nothing behind the window (the hero
        // car's parts) is picked or grabbed through it.
        CarExplorerHudStyle.Glass(panel, 26, 2f, true);
        // The grab-bar line under the floating window, as under the Car Explorer panel (a look, not a handle).
        TestDriveUi.Place(TestDriveUi.Rounded(canvas, "Grab Bar", 7, CarExplorerHudStyle.GrabBar).rectTransform,
            200f, 416f, 120f, 14f);

        TestDriveUi.Place(TestDriveUi.Label(panel, "Eyebrow", "TEST DRIVE", 17f, CarExplorerHudStyle.BlueText,
            TextAlignmentOptions.Left, FontStyles.Bold).rectTransform, 30f, 26f, 460f, 24f);
        TextMeshProUGUI title = TestDriveUi.Label(panel, "Model", Profile.DisplayName, 36f, CarExplorerHudStyle.TextPrimary,
            TextAlignmentOptions.Left, FontStyles.Bold);
        TestDriveUi.Place(title.rectTransform, 30f, 54f, 460f, 46f);
        TestDriveUi.Place(TestDriveUi.Label(panel, "Tagline", Profile.Tagline, 17f, CarExplorerHudStyle.TextSecondaryGlass,
            TextAlignmentOptions.Left).rectTransform, 30f, 104f, 460f, 24f);

        string[] values = { Profile.PowerText, Profile.SprintText, Profile.TopSpeedText };
        string[] labels = { "Power", "0–100 km/h", "Top speed" };
        for (int i = 0; i < 3; i++)
        {
            float x = 30f + i * 156f;
            Image cell = TestDriveUi.Rounded(panel, "Figure " + i, 14, CarExplorerHudStyle.ControlIdle);
            TestDriveUi.Place(cell.rectTransform, x, 146f, 144f, 92f);
            TestDriveUi.Place(TestDriveUi.Label(cell.transform, "Value", values[i], 27f, CarExplorerHudStyle.TextPrimary,
                TextAlignmentOptions.Left, FontStyles.Bold).rectTransform, 16f, 14f, 120f, 34f);
            TestDriveUi.Place(TestDriveUi.Label(cell.transform, "Label", labels[i], 15f, CarExplorerHudStyle.TextTertiaryGlass,
                TextAlignmentOptions.Left).rectTransform, 16f, 54f, 120f, 22f);
        }

        // Radius 32 (the atlas's largest solid one) on the 72-unit button: a pill that batches with the panel.
        buttonFill = TestDriveUi.Rounded(panel, "Start Button", 32, CarExplorerHudStyle.Blue, true);
        TestDriveUi.Place(buttonFill.rectTransform, 30f, 266f, 460f, 72f);
        Button button = buttonFill.gameObject.AddComponent<Button>();
        button.transition = Selectable.Transition.None;
        button.onClick.AddListener(() => { if (Requested != null) Requested(Index); });
        var hover = buttonFill.gameObject.AddComponent<EventTrigger>();
        AddTrigger(hover, EventTriggerType.PointerEnter, () => pulse = 1f);
        AddTrigger(hover, EventTriggerType.PointerExit, () => pulse = 0f);
        buttonText = TestDriveUi.Label(buttonFill.transform, "Label", "Start test drive", 26f, CarExplorerHudStyle.TextPrimary,
            TextAlignmentOptions.Center, FontStyles.Bold);
        CarExplorerHudStyle.Stretch(buttonText.rectTransform);

        TestDriveUi.Place(TestDriveUi.Label(panel, "Hint", "Tap or point at the button  \u00b7  desktop: look here and press G",
            14f, CarExplorerHudStyle.TextTertiaryGlass, TextAlignmentOptions.Center).rectTransform, 30f, 350f, 460f, 24f);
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
        float glow = pulse > 0f ? 0.18f + 0.08f * Mathf.Sin(Time.unscaledTime * 6f) : 0f;
        buttonFill.color = Color.Lerp(CarExplorerHudStyle.Blue, Color.white, glow);
    }
}
