using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

/// <summary>
/// Exhibit lighting of the exploded showcase and the assembly sequence: the hall dims by about half a stop through a
/// runtime global volume (exposure, a little more contrast and vignette) while the hero rig's key and rims rise so the
/// car's lit side stays as bright as at rest, and four warm uplights at the podium ring light the car and the
/// undersides of the lifted parts, like a lit display base. It fades with the move and ends with every rig light back
/// at exactly its rest intensity and the volume and uplights off. Desktop high tier with post-processing only: Quest
/// (level 1, no post) and PC VR (its XR camera renders no post, so a dimmed exposure could not apply) never get it.
/// Allocation-free after the first use; the rig lights may be missing (each is skipped).
/// </summary>
public sealed partial class CarExplorerController
{
    private const string ExhibitVolumeName = "Car Explorer Exhibit Volume";
    private const string ExhibitUplightName = "Car Explorer Exhibit Uplight ";
    private const int ExhibitUplightCount = 4;
    private const float ExhibitFadeSeconds = 1.2f;
    // Volume: exposure and contrast relative to the hall's own post volume, and the vignette it fades to.
    private const float ExhibitExposureDrop = 0.5f;
    private const float ExhibitContrastRise = 4f;
    private const float ExhibitVignette = 0.3f;
    private const float ExhibitVignetteSmoothness = 0.45f;
    private const float ExhibitBaseExposureFallback = 0.35f;
    private const float ExhibitBaseContrastFallback = 10f;
    // Rig: the key rises more than the rims, so the key-lit parts keep their brightness under the lower exposure.
    private const float ExhibitKeyRise = 0.6f;
    private const float ExhibitRimRise = 0.4f;
    // Uplights: on a ring at the podium's edge just above the deck, aimed at a point over the car. The aim sits high
    // and the cone is wide, so the beams reach the undersides of the lifted tiers (the roof at about 2.9 m, the front
    // section at about 1.5 m), not only the chassis and the cabin under them.
    private const float ExhibitUplightRadius = 2.6f;
    private const float ExhibitUplightLift = 0.05f;
    private const float ExhibitUplightAimHeight = 1.9f;
    private const float ExhibitUplightSpotAngle = 80f;
    private const float ExhibitUplightInnerSpotAngle = 40f;
    private const float ExhibitUplightRange = 6f;
    private const float ExhibitUplightTemperature = 4700f;
    private const float ExhibitUplightIntensity = 10f;
    // The lower cone edge stays this far above the deck plane, so the deck gets no hotspot.
    private const float ExhibitUplightDeckClearance = 2f;

    // 0 at rest, 1 in the full exhibit look.
    private float exhibitLevel;
    private bool exhibitResolved;
    // The camera the post-processing test was made for, and its URP data (null: none, so no post).
    private Camera exhibitCamera;
    private UniversalAdditionalCameraData exhibitCameraData;
    // Key, rim, rim right, and their intensities when the exhibit look started from rest.
    private readonly Light[] exhibitRig = new Light[3];
    private readonly float[] exhibitRigRest = new float[3];
    private GameObject exhibitVolumeObject;
    private Volume exhibitVolume;
    private VolumeProfile exhibitProfile;
    private readonly Light[] exhibitUplights = new Light[ExhibitUplightCount];

    // Modelled on UpdateXRayLight: on in the exploded view and while the assembly sequence plays, fading over
    // ExhibitFadeSeconds.
    private void UpdateExhibitLighting()
    {
        if (viewCamera != exhibitCamera)
        {
            exhibitCamera = viewCamera;
            exhibitCameraData = null;
            if (viewCamera != null)
                viewCamera.TryGetComponent(out exhibitCameraData);
        }
        bool allowed = QualitySettings.GetQualityLevel() >= 5 && exhibitCameraData != null &&
                       exhibitCameraData.renderPostProcessing;
        float target = allowed && (view == CarExplorerView.Exploded || AssemblyPlaying) ? 1f : 0f;
        if (exhibitLevel == target)
            return;
        if (exhibitLevel <= 0f)
        {
            if (!exhibitResolved)
                ResolveExhibitLighting();
            // The rig as it is now is its rest (a fade that ended put it back exactly).
            for (int i = 0; i < exhibitRig.Length; i++)
                if (exhibitRig[i] != null)
                    exhibitRigRest[i] = exhibitRig[i].intensity;
        }
        exhibitLevel = Mathf.MoveTowards(exhibitLevel, target, Time.deltaTime / ExhibitFadeSeconds);
        if (exhibitLevel <= 0f)
        {
            RestoreExhibitRest();
            return;
        }
        float k = Smooth(exhibitLevel);
        if (exhibitVolume != null)
        {
            exhibitVolume.weight = k;
            exhibitVolume.enabled = true;
        }
        for (int i = 0; i < exhibitRig.Length; i++)
            if (exhibitRig[i] != null)
                exhibitRig[i].intensity = exhibitRigRest[i] * (1f + (i == 0 ? ExhibitKeyRise : ExhibitRimRise) * k);
        for (int i = 0; i < exhibitUplights.Length; i++)
        {
            Light uplight = exhibitUplights[i];
            if (uplight == null) continue;
            uplight.intensity = ExhibitUplightIntensity * k;
            uplight.enabled = true;
        }
    }

    // Every rig light at exactly its rest intensity (plain assignment), the volume and the uplights off.
    private void RestoreExhibitRest()
    {
        exhibitLevel = 0f;
        for (int i = 0; i < exhibitRig.Length; i++)
            if (exhibitRig[i] != null)
                exhibitRig[i].intensity = exhibitRigRest[i];
        if (exhibitVolume != null)
        {
            exhibitVolume.weight = 0f;
            exhibitVolume.enabled = false;
        }
        for (int i = 0; i < exhibitUplights.Length; i++)
        {
            if (exhibitUplights[i] == null) continue;
            exhibitUplights[i].intensity = 0f;
            exhibitUplights[i].enabled = false;
        }
    }

    // At once back to rest (the explorer is switched off): only when the look is (partly) on, so a rig changed by
    // anything else since is left alone.
    private void ResetExhibitLighting()
    {
        if (exhibitLevel > 0f)
            RestoreExhibitRest();
    }

    private void DestroyExhibitLighting()
    {
        ResetExhibitLighting();
        if (exhibitVolumeObject != null)
            Destroy(exhibitVolumeObject);
        if (exhibitProfile != null)
        {
            // The profile's components are instances of their own (VolumeProfile.Add).
            foreach (VolumeComponent component in exhibitProfile.components)
                if (component != null)
                    Destroy(component);
            Destroy(exhibitProfile);
        }
        for (int i = 0; i < exhibitUplights.Length; i++)
            if (exhibitUplights[i] != null)
                Destroy(exhibitUplights[i].gameObject);
        exhibitVolumeObject = null;
        exhibitVolume = null;
        exhibitProfile = null;
        exhibitResolved = false;
    }

    // Once, at the first use: the only place the exhibit look allocates.
    private void ResolveExhibitLighting()
    {
        exhibitResolved = true;
        exhibitRig[0] = FindSceneLight("Showroom Lighting/Showroom Key Spot");
        exhibitRig[1] = FindSceneLight("Showroom Lighting/Showroom Rim Spot");
        exhibitRig[2] = FindSceneLight("Showroom Lighting/Showroom Rim Spot Right");

        // The hall's own exposure and contrast, which the exhibit look is relative to.
        float baseExposure = ExhibitBaseExposureFallback;
        float baseContrast = ExhibitBaseContrastFallback;
        GameObject post = GameObject.Find("Showroom Lighting/Aurelle Post Volume");
        if (post != null && post.TryGetComponent(out Volume postVolume) && postVolume.sharedProfile != null &&
            postVolume.sharedProfile.TryGet(out ColorAdjustments postAdjustments))
        {
            if (postAdjustments.postExposure.overrideState)
                baseExposure = postAdjustments.postExposure.value;
            if (postAdjustments.contrast.overrideState)
                baseContrast = postAdjustments.contrast.value;
        }

        exhibitProfile = ScriptableObject.CreateInstance<VolumeProfile>();
        exhibitProfile.name = ExhibitVolumeName;
        ColorAdjustments adjustments = exhibitProfile.Add<ColorAdjustments>();
        adjustments.postExposure.Override(baseExposure - ExhibitExposureDrop);
        adjustments.contrast.Override(baseContrast + ExhibitContrastRise);
        Vignette vignette = exhibitProfile.Add<Vignette>();
        vignette.intensity.Override(ExhibitVignette);
        vignette.smoothness.Override(ExhibitVignetteSmoothness);

        exhibitVolumeObject = new GameObject(ExhibitVolumeName);
        exhibitVolumeObject.layer = 0;
        exhibitVolumeObject.SetActive(false);
        exhibitVolume = exhibitVolumeObject.AddComponent<Volume>();
        exhibitVolume.isGlobal = true;
        exhibitVolume.priority = 20f;
        exhibitVolume.weight = 0f;
        exhibitVolume.sharedProfile = exhibitProfile;
        exhibitVolume.enabled = false;
        exhibitVolumeObject.SetActive(true);

        // The podium ring: the inset deck's centre and top (the car's rest box without it).
        Vector3 center = new Vector3(carRestCenter.x, carRestBounds.min.y, carRestCenter.z);
        GameObject deck = GameObject.Find("Showroom Environment/Circular Display/Inset Display Surface");
        if (deck != null && deck.TryGetComponent(out Renderer deckRenderer))
        {
            Bounds deckBounds = deckRenderer.bounds;
            center = new Vector3(deckBounds.center.x, deckBounds.max.y, deckBounds.center.z);
        }
        Vector3 aimPoint = carRestCenter + Vector3.up * ExhibitUplightAimHeight;
        float minRise = Mathf.Tan((ExhibitUplightSpotAngle * 0.5f + ExhibitUplightDeckClearance) * Mathf.Deg2Rad);
        for (int i = 0; i < ExhibitUplightCount; i++)
        {
            float angle = (45f + 90f * i) * Mathf.Deg2Rad;
            Vector3 position = center + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * ExhibitUplightRadius;
            position.y = center.y + ExhibitUplightLift;
            Vector3 aim = aimPoint - position;
            // An uplight far from the car aims higher, so its lower cone edge stays above the deck plane.
            float across = Mathf.Sqrt(aim.x * aim.x + aim.z * aim.z);
            aim.y = Mathf.Max(aim.y, across * minRise);
            GameObject lightObject = new GameObject(ExhibitUplightName + (i + 1));
            lightObject.layer = 0;
            lightObject.SetActive(false);
            lightObject.transform.SetPositionAndRotation(position, Quaternion.LookRotation(aim));
            Light uplight = lightObject.AddComponent<Light>();
            uplight.type = LightType.Spot;
            uplight.spotAngle = ExhibitUplightSpotAngle;
            uplight.innerSpotAngle = ExhibitUplightInnerSpotAngle;
            uplight.range = ExhibitUplightRange;
            uplight.color = Color.white;
            uplight.useColorTemperature = true;
            uplight.colorTemperature = ExhibitUplightTemperature;
            uplight.shadows = LightShadows.None;
            uplight.intensity = 0f;
            uplight.enabled = false;
            lightObject.SetActive(true);
            exhibitUplights[i] = uplight;
        }
    }

    private static Light FindSceneLight(string path)
    {
        GameObject found = GameObject.Find(path);
        return found != null && found.TryGetComponent(out Light light) ? light : null;
    }
}
