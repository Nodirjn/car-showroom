using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

/// <summary>
/// The city's grade on a PC while a test drive runs: a global Volume (priority 20, above the showroom's 'Aurelle Post
/// Volume' at 10) with a runtime profile, made by <see cref="TestDriveDayNight"/> when the drive starts and destroyed
/// when it ends. By the time of day: post exposure (relative to the showroom's: <see cref="DayExposure"/> and on),
/// white balance (noon 0, golden +8, dusk -4, night -10), bloom (0.15 by day, 0.3 at night); always a little
/// more contrast, a cool shadow and warm highlight split, a light vignette and a fine film grain. The showroom's ACES
/// tone mapper stays as it is. The Quest renderer has no post, so the grade is not made there.
/// </summary>
public sealed class TestDriveCityGrade : MonoBehaviour
{
    private Volume volume;
    private VolumeProfile profile;
    private ColorAdjustments colour;
    private WhiteBalance white;
    private Bloom bloom;
    private float basePostExposure = 0.35f;
    /// <summary>Post exposure against the showroom's, by the time of day (calibrated against the before captures:
    /// the clear sky is darker than the old overcast one, so the day sits higher than the brief's -0.2 start).</summary>
    /// <summary>Contrast (the brief's +12 start, eased so the sunlit to shaded facade ratio stays at 4-6 on screen).</summary>
    public const float Contrast = 8f;
    public const float DayExposure = 0.52f, GoldenExposure = 0.55f, DuskExposure = 0.45f, NightExposure = 0.5f;

    public static TestDriveCityGrade Create(Transform parent)
    {
        var go = new GameObject("Test Drive City Grade");
        go.transform.SetParent(parent, false);
        var grade = go.AddComponent<TestDriveCityGrade>();
        grade.Build();
        return grade;
    }

    private void Build()
    {
        // The showroom's own exposure, which this grade replaces in the stack (a higher priority overrides it).
        foreach (Volume v in FindObjectsByType<Volume>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            if (v.name != "Aurelle Post Volume" || v.sharedProfile == null) continue;
            if (v.sharedProfile.TryGet(out ColorAdjustments c) && c.postExposure.overrideState) basePostExposure = c.postExposure.value;
            gameObject.layer = v.gameObject.layer;
            break;
        }
        profile = ScriptableObject.CreateInstance<VolumeProfile>();
        profile.name = "Test Drive City Grade";
        colour = profile.Add<ColorAdjustments>();
        colour.postExposure.Override(basePostExposure);
        colour.contrast.Override(Contrast);
        colour.saturation.Override(-4f);
        white = profile.Add<WhiteBalance>();
        white.temperature.Override(0f);
        var split = profile.Add<ShadowsMidtonesHighlights>();
        split.shadows.Override(new Vector4(0.98f, 1.0f, 1.04f, 0f));
        split.highlights.Override(new Vector4(1.03f, 1.0f, 0.97f, 0f));
        bloom = profile.Add<Bloom>();
        bloom.threshold.Override(1.0f);
        bloom.scatter.Override(0.7f);
        bloom.intensity.Override(0.15f);
        var vignette = profile.Add<Vignette>();
        vignette.intensity.Override(0.18f);
        var grain = profile.Add<FilmGrain>();
        grain.type.Override(FilmGrainLookup.Medium1);
        grain.intensity.Override(0.12f);
        grain.response.Override(0.8f);
        volume = gameObject.AddComponent<Volume>();
        volume.isGlobal = true;
        volume.priority = 20f;
        volume.weight = 1f;
        volume.sharedProfile = profile;
        Debug.Log("[Test Drive] City grade: global volume, priority 20, base post exposure " + basePostExposure.ToString("0.##") + ".");
    }

    /// <summary>The grade for the time of day: <paramref name="day"/> 0..1, <paramref name="golden"/> 0..1 (low sun),
    /// <paramref name="night"/> 0..1 (the night sky's share).</summary>
    public void Apply(float day, float golden, float night)
    {
        if (profile == null) return;
        float dusk = (1f - day) * (1f - night);
        float exposure = Mathf.Lerp(Mathf.Lerp(Mathf.Lerp(DayExposure, GoldenExposure, golden), DuskExposure, dusk), NightExposure, night);
        colour.postExposure.value = basePostExposure + exposure;
        float temperature = Mathf.Lerp(Mathf.Lerp(Mathf.Lerp(0f, 8f, golden), -4f, dusk), -10f, night);
        white.temperature.value = temperature;
        bloom.intensity.value = Mathf.Lerp(0.15f, 0.3f, Mathf.Max(night, dusk * 0.5f));
    }

    public void Restore()
    {
        if (volume != null) Destroy(volume);
        if (profile != null) Destroy(profile);
        volume = null;
        profile = null;
    }

    private void OnDestroy() => Restore();
}
