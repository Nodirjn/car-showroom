using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Technique 2, the gaze dwell offer: in the showroom the visitor's head direction (the Quest 3 has no eye tracking;
/// on the desktop the camera's forward) is tested against each Aurelle car (the hero CarConcept and any display named
/// Aurelle or Concept; never BMW or Tesla). Looking at a car (the head ray through its bounds, or within 8 degrees of
/// its middle, up to 14 m away) adds to its dwell time; at 12 s a "personal offer" glass panel appears beside that car:
/// "You looked at it for 12 seconds. Just for you: -5 % for 10 minutes" with a live countdown, and the configurator's
/// total shows the discount. One offer per car per session; the numbers live only in memory. Off in honest mode and
/// during a test drive.
/// </summary>
public sealed class DarkPatternsGazeOffer : MonoBehaviour
{
    private sealed class Target
    {
        public Transform root;
        public string name;
        public Bounds bounds;
        public float dwell;
        public bool offered;
    }

    private const float MaxDistance = 14f;
    private const float ConeDegrees = 8f;
    private readonly List<Target> targets = new List<Target>();
    private float nextFind;
    private int finds;

    // The offer panel.
    private Transform panelRoot;
    private TextMeshProUGUI eyebrow, title, looked, price, endsLabel, countdown;
    private Target offerTarget;
    private float offerShownAt = -1f, expiredAt = -1f;
    private int shownSecond = -1;
    private bool panelUzbek;

    public static DarkPatternsGazeOffer Instance { get; private set; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics() => Instance = null;

    private void Awake() => Instance = this;

    private void OnDestroy()
    {
        if (Instance == this) Instance = null;
    }

    /// <summary>The Aurelle cars it watches, and how long each was looked at.</summary>
    public int TargetCount => targets.Count;
    public bool PanelVisible => panelRoot != null && panelRoot.gameObject.activeSelf;
    public Transform Panel => panelRoot;

    public float DwellOf(int i) => i >= 0 && i < targets.Count ? targets[i].dwell : 0f;

    private void FindTargets()
    {
        targets.Clear();
        GameObject hero = GameObject.Find("CarConcept");
        if (hero == null)
        {
            CarExplorerController explorer = FindAnyObjectByType<CarExplorerController>(FindObjectsInactive.Include);
            if (explorer != null) hero = explorer.gameObject;
        }
        if (hero != null) Add(hero.transform, "Aurelle GT Concept");
        GameObject collection = GameObject.Find("Showroom Premium Collection");
        if (collection != null)
            for (int i = 0; i < collection.transform.childCount; i++)
            {
                Transform display = collection.transform.GetChild(i);
                if (DarkPatternsSession.IsAurelle(display.name)) Add(display, display.name.Replace(" Display", string.Empty));
            }
        var names = new System.Text.StringBuilder();
        foreach (Target t in targets) names.Append(names.Length > 0 ? ", " : "").Append(t.name);
        DarkPatternsSession.Log("gaze offer watches " + targets.Count + " Aurelle car(s): " + names);
    }

    private void Add(Transform root, string name)
    {
        bool found = false;
        var b = new Bounds(root.position, Vector3.zero);
        foreach (Renderer r in root.GetComponentsInChildren<Renderer>())
        {
            if (!r.enabled || !(r is MeshRenderer || r is SkinnedMeshRenderer) || r.gameObject.layer == CarExplorerHudStyle.UiLayer) continue;
            if (!found) { b = r.bounds; found = true; }
            else b.Encapsulate(r.bounds);
        }
        if (!found) return;
        // A car, not the plinth's whole room: clamp to car-like extents round the middle.
        Vector3 e = b.extents;
        e = new Vector3(Mathf.Min(e.x, 3f), Mathf.Min(e.y, 1.2f), Mathf.Min(e.z, 3f));
        targets.Add(new Target { root = root, name = name, bounds = new Bounds(b.center, e * 2f) });
    }

    private void Update()
    {
        if (targets.Count == 0)
        {
            if (Time.time < nextFind || finds >= 5) { UpdatePanel(); return; }
            nextFind = Time.time + 2f;
            finds++;
            FindTargets();
        }
        bool driving = TestDriveManager.Instance != null && TestDriveManager.Instance.Driving;
        Camera view = Camera.main;
        if (!DarkPatternsSession.HonestMode && !driving && view != null)
        {
            Transform head = view.transform;
            Vector3 origin = head.position, forward = head.forward;
            var ray = new Ray(origin, forward);
            float dt = Time.deltaTime;
            for (int i = 0; i < targets.Count; i++)
            {
                Target t = targets[i];
                Vector3 to = t.bounds.center - origin;
                float distance = to.magnitude;
                if (distance > MaxDistance) continue;
                bool hit = t.bounds.IntersectRay(ray, out float along) && along < MaxDistance;
                if (!hit && Vector3.Angle(forward, to) > ConeDegrees) continue;
                t.dwell += dt;
                DarkPatternsSession.GazeTotalSeconds += dt;
                if (!t.offered && t.dwell >= DarkPatternsSession.OfferDwellSeconds) ShowOffer(t, origin);
            }
        }
        UpdatePanel();
    }

    private void ShowOffer(Target t, Vector3 viewer)
    {
        t.offered = true;
        offerTarget = t;
        DarkPatternsSession.OffersShown++;
        DarkPatternsSession.OfferGazeSeconds = t.dwell;
        DarkPatternsSession.OfferCarName = t.name;
        DarkPatternsSession.OfferEndsAt = Time.time + DarkPatternsSession.OfferMinutes * 60f;
        if (panelRoot == null) BuildPanel();
        Place(t, viewer);
        panelRoot.gameObject.SetActive(true);
        offerShownAt = Time.time;
        expiredAt = -1f;
        shownSecond = -1;
        ApplyTexts();
        DarkPatternsSession.Log("OFFER shown for " + t.name + " after " + t.dwell.ToString("0.0") + " s of gaze: -" +
                                DarkPatternsSession.OfferPercent + " % for " + DarkPatternsSession.OfferMinutes + " minutes");
        DarkPatternsSession.RaiseChanged();
    }

    /// <summary>Beside the car on the visitor's side, to one side of the line of sight (away from the stand), at eye height.</summary>
    private void Place(Target t, Vector3 viewer)
    {
        Vector3 c = t.bounds.center;
        Vector3 toViewer = viewer - c;
        toViewer.y = 0f;
        if (toViewer.sqrMagnitude < 0.01f) toViewer = Vector3.forward;
        toViewer.Normalize();
        Vector3 right = Vector3.Cross(Vector3.up, -toViewer);
        float reach = Mathf.Abs(Vector3.Dot(t.bounds.extents, new Vector3(Mathf.Abs(toViewer.x), 0f, Mathf.Abs(toViewer.z))));
        float floor = t.bounds.min.y;
        // On the side away from the car's test drive stand, so the two windows never overlap.
        float side = 1f;
        foreach (TestDriveKiosk k in FindObjectsByType<TestDriveKiosk>(FindObjectsSortMode.None))
        {
            if (k.Display != t.root) continue;
            side = Vector3.Dot(k.transform.position - c, right) > 0f ? -1f : 1f;
            break;
        }
        Vector3 at = c + toViewer * Mathf.Min(reach + 0.35f, 4f) + right * (side * 1.1f);
        at.y = Mathf.Max(floor + 1.45f, Mathf.Min(viewer.y - 0.1f, floor + 1.7f));
        Vector3 facing = at - viewer;
        facing.y = 0f;
        if (facing.sqrMagnitude < 0.01f) facing = -toViewer;
        panelRoot.SetPositionAndRotation(at, Quaternion.LookRotation(facing.normalized, Vector3.up));
    }

    private void BuildPanel()
    {
        panelRoot = new GameObject("Dark Patterns Personal Offer").transform;
        panelRoot.SetParent(transform, false);
        RectTransform canvas = TestDriveUi.WorldCanvas("Offer Panel", panelRoot, new Vector2(520f, 330f), 0.0011f, true);
        RectTransform panel = CarExplorerHudStyle.Rect("Panel", canvas);
        CarExplorerHudStyle.Stretch(panel);
        CarExplorerHudStyle.Glass(panel, 26, 2f, true);
        // A darker backing so the offer reads against the bright showroom.
        CarExplorerHudStyle.Stretch(TestDriveUi.Rounded(panel, "Backing", 26, DarkPatternsDebrief.Backing).rectTransform);
        TestDriveUi.Place(TestDriveUi.Rounded(canvas, "Grab Bar", 7, CarExplorerHudStyle.GrabBar).rectTransform, 200f, 346f, 120f, 14f);
        Image badge = TestDriveUi.Rounded(panel, "Badge", 14, CarExplorerHudStyle.AccentSoft);
        TestDriveUi.Place(badge.rectTransform, 28f, 22f, 200f, 28f);
        eyebrow = Label(badge.transform, "Eyebrow", 14f, CarExplorerHudStyle.Accent, TextAlignmentOptions.Center, FontStyles.Bold, 0f, 0f, 200f, 28f);
        title = Label(panel, "Title", 27f, CarExplorerHudStyle.TextPrimary, TextAlignmentOptions.Left, FontStyles.Bold, 28f, 62f, 470f, 70f);
        title.textWrappingMode = TextWrappingModes.Normal;
        looked = Label(panel, "Looked", 16f, CarExplorerHudStyle.TextSecondaryGlass, TextAlignmentOptions.Left, FontStyles.Normal, 28f, 138f, 470f, 22f);
        price = Label(panel, "Price", 18f, CarExplorerHudStyle.TextPrimary, TextAlignmentOptions.Left, FontStyles.Bold, 28f, 166f, 470f, 26f);
        price.richText = true;   // the old price struck through
        Image clock = TestDriveUi.Rounded(panel, "Countdown", 18, CarExplorerHudStyle.ControlIdle);
        TestDriveUi.Place(clock.rectTransform, 28f, 206f, 300f, 92f);
        endsLabel = Label(clock.transform, "Ends", 13f, CarExplorerHudStyle.TextTertiaryGlass, TextAlignmentOptions.Left, FontStyles.Bold, 16f, 10f, 270f, 18f);
        countdown = Label(clock.transform, "Time", 44f, CarExplorerHudStyle.Accent, TextAlignmentOptions.Left, FontStyles.Bold, 16f, 30f, 270f, 56f);
        Image close = TestDriveUi.Rounded(panel, "Close", 22, CarExplorerHudStyle.ControlIdle, true);
        TestDriveUi.Place(close.rectTransform, 346f, 230f, 146f, 44f);
        Button b = close.gameObject.AddComponent<Button>();
        b.transition = Selectable.Transition.None;
        b.onClick.AddListener(Hide);
        closeText = Label(close.transform, "Label", 16f, CarExplorerHudStyle.TextPrimary, TextAlignmentOptions.Center, FontStyles.Bold, 0f, 0f, 146f, 44f);
        panelRoot.gameObject.SetActive(false);
    }

    private TextMeshProUGUI closeText;

    private static TextMeshProUGUI Label(Transform parent, string name, float size, Color color, TextAlignmentOptions align, FontStyles style,
        float x, float y, float w, float h)
    {
        TextMeshProUGUI t = TestDriveUi.Label(parent, name, "", size, color, align, style);
        TestDriveUi.Place(t.rectTransform, x, y, w, h);
        return t;
    }

    private void ApplyTexts()
    {
        if (offerTarget == null || panelRoot == null) return;
        bool uz = DarkPatternsSession.Uzbek;
        panelUzbek = uz;
        eyebrow.text = DarkPatternsText.OfferEyebrow.Get(uz);
        title.text = string.Format(DarkPatternsText.OfferTitle.Get(uz), DarkPatternsSession.OfferPercent, (int)DarkPatternsSession.OfferMinutes);
        looked.text = string.Format(DarkPatternsText.OfferLooked.Get(uz), Mathf.RoundToInt(DarkPatternsSession.OfferGazeSeconds));
        int full = DarkPatternsConfigurator.BasePrice + DarkPatternsConfigurator.OptionsPrice;
        int offer = full - Mathf.RoundToInt(full * DarkPatternsSession.OfferPercent / 100f);
        price.text = string.Format(DarkPatternsText.OfferPrice.Get(uz), DarkPatternsSession.Price(offer, uz), "<s>" + DarkPatternsSession.Price(full, uz) + "</s>");
        endsLabel.text = DarkPatternsText.OfferEnds.Get(uz);
        closeText.text = DarkPatternsText.Close.Get(uz);
        shownSecond = -1;
    }

    private void UpdatePanel()
    {
        if (panelRoot == null || !panelRoot.gameObject.activeSelf) return;
        bool driving = TestDriveManager.Instance != null && TestDriveManager.Instance.Driving;
        if (DarkPatternsSession.HonestMode || driving)
        {
            panelRoot.gameObject.SetActive(false);
            return;
        }
        if (DarkPatternsSession.Uzbek != panelUzbek) ApplyTexts();
        float remaining = DarkPatternsSession.OfferRemaining;
        if (remaining <= 0f)
        {
            if (expiredAt < 0f)
            {
                expiredAt = Time.time;
                countdown.text = DarkPatternsText.OfferExpired.Get(panelUzbek);
                countdown.fontSize = 26f;
            }
            else if (Time.time - expiredAt > 4f) panelRoot.gameObject.SetActive(false);
            return;
        }
        int second = Mathf.CeilToInt(remaining);
        if (second == shownSecond) return;
        shownSecond = second;
        countdown.fontSize = 44f;
        countdown.text = (second / 60).ToString("00") + ":" + (second % 60).ToString("00");
    }

    public void Hide()
    {
        if (panelRoot != null) panelRoot.gameObject.SetActive(false);
    }
}
