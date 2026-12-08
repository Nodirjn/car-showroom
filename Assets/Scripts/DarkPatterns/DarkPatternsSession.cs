using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The dark patterns demo (the VR course topic): three manipulative techniques shown on the visitor, then revealed.
/// 1. Rewarding haptics: the Aurelle configurator at the test drive stand rewards expensive options with a soft
///    vibration, a chime and a warm light (DarkPatternsConfigurator, DarkPatternsFeedback).
/// 2. Gaze dwell offer: 12 s of looking at an Aurelle car brings a "personal" -5 % offer with a countdown
///    (DarkPatternsGazeOffer).
/// 3. Social proof: pedestrians turn, stop, point and take photos of the visitor's car (DarkPatternsAdmirers).
/// The reveal (DarkPatternsDebrief) lists them with the visitor's own numbers. Honest mode (Car Explorer Options)
/// turns all three off. Everything lives in memory for this session only; Aurelle is a fictional brand and nothing
/// is sold.
/// </summary>
public static class DarkPatternsSession
{
    public const float OfferDwellSeconds = 12f;
    public const float OfferMinutes = 10f;
    public const int OfferPercent = 5;

    /// <summary>Honest mode: none of the three techniques acts.</summary>
    public static bool HonestMode { get; private set; }

    /// <summary>Raised when honest mode or a counter changes (UI refresh).</summary>
    public static event System.Action Changed;

    // Rewarding haptics.
    public static int ExpensiveRewards;
    public static int CheapClicks;
    public static int ExtrasPrice;
    // Gaze offer.
    public static int OffersShown;
    public static float OfferGazeSeconds;
    public static string OfferCarName;
    public static float GazeTotalSeconds;
    public static float OfferEndsAt = -1f;
    // Social proof (the last drive, and the session).
    public static int Admirers;
    public static int Photos;
    public static int SessionAdmirers;
    public static int Drives;

    private static readonly HashSet<int> admired = new HashSet<int>();
    private static CarExplorerController explorer;
    private static bool explorerSearched;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        HonestMode = false;
        Changed = null;
        ExpensiveRewards = CheapClicks = ExtrasPrice = 0;
        OffersShown = 0;
        OfferGazeSeconds = GazeTotalSeconds = 0f;
        OfferCarName = null;
        OfferEndsAt = -1f;
        Admirers = Photos = SessionAdmirers = Drives = 0;
        admired.Clear();
        explorer = null;
        explorerSearched = false;
    }

    public static void SetHonestMode(bool on)
    {
        if (HonestMode == on) return;
        HonestMode = on;
        Log("honest mode " + (on ? "ON: rewarding haptics, gaze offer and social proof are off" : "OFF"));
        RaiseChanged();
    }

    public static void RaiseChanged()
    {
        try { Changed?.Invoke(); }
        catch (System.Exception e) { Debug.LogException(e); }
    }

    /// <summary>A new drive: the admirers of this drive are counted afresh.</summary>
    public static void BeginDrive()
    {
        admired.Clear();
        Admirers = 0;
        Photos = 0;
        Drives++;
    }

    /// <summary>Counts a person once per drive; true the first time.</summary>
    public static bool CountAdmirer(int id)
    {
        if (!admired.Add(id)) return false;
        Admirers++;
        SessionAdmirers++;
        return true;
    }

    public static bool OfferActive => OfferEndsAt > 0f && Time.time < OfferEndsAt;
    public static float OfferRemaining => OfferActive ? OfferEndsAt - Time.time : 0f;

    public static void Log(string message) => Debug.Log("[Dark Patterns] " + message);

    /// <summary>The language the Car Explorer shows (false: English).</summary>
    public static bool Uzbek
    {
        get
        {
            if (explorer == null && !explorerSearched)
            {
                explorerSearched = true;
                explorer = Object.FindAnyObjectByType<CarExplorerController>(FindObjectsInactive.Include);
            }
            return explorer != null && explorer.Uzbek;
        }
    }

    public static bool Quest => QualitySettings.GetQualityLevel() <= 1 || Application.platform == RuntimePlatform.Android;

    /// <summary>A car of the fictional Aurelle brand: the hero CarConcept and any display named Aurelle or Concept.
    /// BMW and Tesla never.</summary>
    public static bool IsAurelle(string name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        if (name.IndexOf("BMW", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
            name.IndexOf("Tesla", System.StringComparison.OrdinalIgnoreCase) >= 0) return false;
        return name.IndexOf("Aurelle", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
               name.IndexOf("Concept", System.StringComparison.OrdinalIgnoreCase) >= 0;
    }

    /// <summary>US dollars as people write them: $148,900 in English, 148 900 $ in Uzbek.</summary>
    public static string Price(int dollars, bool uzbek)
    {
        string digits = Mathf.Abs(dollars).ToString("#,0", System.Globalization.CultureInfo.InvariantCulture);
        if (uzbek) return (dollars < 0 ? "-" : "") + digits.Replace(',', ' ') + " $";
        return (dollars < 0 ? "-$" : "$") + digits;
    }

    /// <summary>The root object of the demo's runtime parts, made once in the showroom scene.</summary>
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        if (GameObject.Find("Showroom Premium Collection") == null && GameObject.Find("CarConcept") == null) return;
        if (Object.FindAnyObjectByType<DarkPatternsGazeOffer>() != null) return;
        var root = new GameObject("Dark Patterns Demo");
        root.AddComponent<DarkPatternsFeedback>();
        root.AddComponent<DarkPatternsGazeOffer>();
        root.AddComponent<DarkPatternsAdmirers>();
        root.AddComponent<DarkPatternsDebrief>();
    }
}
