using System.Collections.Generic;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.XR;
using UnityEngine.XR.Interaction.Toolkit.Inputs.Haptics;

/// <summary>
/// The feeling of speed while the visitor drives (seated in the test car), different on a screen and in a headset.
///
/// Desktop (no XR device): a radial zoom blur round the point the car is heading for, sharp in the centre and on the
/// cabin (<see cref="TestDriveSpeedBlurPass"/>), from 35 km/h, complete at 190 km/h, eased over 0.4 s; the field of
/// view widens by up to 8 degrees (eased over 0.6 s); above 120 km/h a light road shake (Perlin noise, at most 0.25
/// degrees and 2 mm). Both camera changes are put on after the camera's own update (LateUpdate) and taken off again
/// at the start of the next frame (this component runs its Update before the test drive's), so the camera's own
/// values come back exactly.
///
/// VR (an XR device, or Quest): no blur, no field of view change, no shake. Instead a comfort tunnel vignette (a ring
/// mesh on the XR camera, one draw, nothing drawn in the clear centre, switched off when fully open) that closes from
/// fully open at 30 km/h to about 70 % of the view at top speed and more under a strong yaw rate, a drift angle (from
/// 12 km/h) or hard braking, and a light continuous rumble on both controllers above 120 km/h, a stronger buzz while
/// the tyres slide, with short knocks when a wheel hits a kerb.
///
/// Both: speed streaks (thin additive lines, forty in one mesh and one draw, on a cylinder round the direction of
/// travel 2.5 to 6 m from the head, never within 35 degrees of it in VR and 16 on the desktop, from 60 km/h; subtler on
/// the desktop) and the wind: a procedural noise loop (built once, at scene load) on an AudioSource in the car whose
/// volume and low-pass cut-off rise with speed; while it plays, the car sound's own wind layer (<see cref="TestDriveAudio"/>) is muted.
///
/// Everything is off, and restored, whenever the visitor is not seated: the camera's field of view and pose, the
/// car sound's wind layer, the renderers (disabled) and the wind source (stopped). Nothing allocates per frame.
/// Added by <see cref="TestDriveManager"/>.
/// </summary>
[DefaultExecutionOrder(-900)]
public sealed class TestDriveSpeedFx : MonoBehaviour
{
    // ------------------------------------------------------------------ tuning
    private const float OffAtOrBelowKmh = 30f;
    private const float TopKmh = 240f;                    // the field of view, the vignette and the rumble peak here
    private const float BlurFromKmh = 35f, BlurFullKmh = 190f, BlurEase = 0.4f;
    private const float BlurLength = 0.12f;               // span at full strength, fraction of the distance to the centre
    private const float BlurFringePixels = 1.5f;
    private const float BlurCabinMetres = 2.6f, BlurFarMetres = 6f;
    private const float BlurSharpRadius = 0.12f, BlurFullRadius = 0.78f; // in screen heights from the centre
    private const float FovKickDegrees = 8f, FovEase = 0.6f;
    private const float ShakeFromKmh = 120f, ShakeDegrees = 0.25f, ShakeMetres = 0.002f, ShakeEase = 0.3f;
    private const float VignetteOpen = 72f, VignetteTop = 36f, VignetteMin = 30f, VignetteFeather = 20f, VignetteEase = 0.35f;
    private const float VignetteRadius = 0.3f;
    private const float StreaksFromKmh = 60f, StreaksFullKmh = 150f, StreakEase = 0.3f;
    private const float StreakDesktop = 0.8f, StreakVr = 2f;   // intensity at full speed
    private const float StreakInner = 2.5f, StreakOuter = 6f, StreakCone = 35f, StreakBehind = 1f;
    // The desktop view is narrower than a headset's (about 40 degrees to either side): its streaks start closer to the
    // travel axis so they cross the frame. The 35-degree cone (the vignette's clear centre) applies to VR.
    private const float StreakConeDesktop = 16f;
    private const float StreakWidth = 0.026f;
    private const int StreakCount = 40;
    private const float WindClipSeconds = 2.5f;
    private const float RumbleFromKmh = 120f, RumbleMin = 0.05f, RumbleMax = 0.15f, RumbleInterval = 0.1f;
    private const float KnockInterval = 0.15f;

    // ------------------------------------------------------------------ test hooks (the shot tool)
    /// <summary>Test tools only: take the VR path (vignette, streaks, no blur or camera change) on the desktop camera.</summary>
    public static bool ForceVrLookForShots;
    /// <summary>Test tools only: the effects use this speed (km/h) instead of the car's; negative = off.</summary>
    public static float ForceSpeedKmhForShots = -1f;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        ForceVrLookForShots = false;
        ForceSpeedKmhForShots = -1f;
    }

    // ------------------------------------------------------------------ read-outs (the shot tool)
    public bool Active => active;
    public bool VrPath => vrPath;
    public float SpeedKmh { get; private set; }
    public float BlurStrength => blur;
    public float FovKick => fovKick;
    public float ShakeAmount => shake;
    public Vector2 BlurCentre => centre;
    public float VignetteAperture => aperture;
    public bool VignetteVisible => vignetteRenderer != null && vignetteRenderer.enabled;
    public float StreakAlpha => streakAlpha;
    public bool StreaksVisible => streakRenderer != null && streakRenderer.enabled;
    public float WindVolume => windSource != null ? windSource.volume : 0f;
    public float WindCutoff => windFilter != null ? windFilter.cutoffFrequency : 0f;
    public bool WindPlaying => windSource != null && windSource.isPlaying;
    public float RumbleAmplitude { get; private set; }
    /// <summary>Smoothed drift angle (deg) and tyre slip (0..1) the vignette and the rumble follow.</summary>
    public float DriftAngleSmoothed => driftAngle;
    public float TyreSlipSmoothed => tyreSlip;
    public int HapticTargets => haptics.Count;
    public int Knocks { get; private set; }

    // ------------------------------------------------------------------ state
    private bool active, vrPath, realXr;
    private TestDriveVehicle vehicle;
    private Camera view;
    private float blur, fovKick, shake, aperture = VignetteOpen, streakAlpha;
    private float lastKmh, decel, yawRate, driftAngle, tyreSlip;
    private Vector2 centre = new Vector2(0.5f, 0.45f);
    private bool centreValid;

    // The camera values under the effects, and what the effects set, so they come off exactly.
    private bool fovApplied, poseApplied;
    private float baseFov, appliedFov;
    private Vector3 basePosition, appliedPosition;
    private Quaternion baseRotation, appliedRotation;

    private Material blurMaterial, vignetteMaterial, streakMaterial;
    private TestDriveSpeedBlurPass blurPass;
    private MeshRenderer vignetteRenderer, streakRenderer;
    private Mesh vignetteMesh, streakMesh;
    private AudioSource windSource;
    private AudioLowPassFilter windFilter;
    private AudioClip windClip;
    private bool resourcesReady;

    private readonly Vector3[] streakVertices = new Vector3[StreakCount * 4];
    private readonly Color32[] streakColors = new Color32[StreakCount * 4];
    private readonly float[] streakRadius = new float[StreakCount];
    private readonly float[] streakCos = new float[StreakCount];
    private readonly float[] streakSin = new float[StreakCount];
    private readonly float[] streakFront = new float[StreakCount];
    private readonly float[] streakStart = new float[StreakCount];
    private readonly float[] streakLength = new float[StreakCount];
    private readonly float[] streakBright = new float[StreakCount];

    private readonly List<HapticImpulsePlayer> haptics = new List<HapticImpulsePlayer>(4);
    private readonly float[] wheelTravel = new float[8];
    private float rumbleTimer, knockTimer;

    private static readonly int BlurCentreId = Shader.PropertyToID("_SpeedBlurCenter");
    private static readonly int BlurDepthId = Shader.PropertyToID("_SpeedBlurDepth");
    private static readonly int BlurScreenId = Shader.PropertyToID("_SpeedBlurScreen");
    private static readonly int ApertureId = Shader.PropertyToID("_VignetteAperture");
    private static readonly int FeatherId = Shader.PropertyToID("_VignetteFeather");
    private static readonly int RadiusId = Shader.PropertyToID("_VignetteRadius");
    private static readonly int OpacityId = Shader.PropertyToID("_VignetteOpacity");
    private static readonly int StreakIntensityId = Shader.PropertyToID("_StreakIntensity");

    // ------------------------------------------------------------------ lifetime

    private void OnEnable()
    {
        RenderPipelineManager.beginCameraRendering += OnBeginCamera;
    }

    /// <summary>The resources (wind clip, meshes, materials) are built at scene load, so the first seated frame of a
    /// drive, already in view, does not pay for them. Nothing is drawn or played until a drive starts.</summary>
    private void Start()
    {
        EnsureResources();
    }

    private void OnDisable()
    {
        RenderPipelineManager.beginCameraRendering -= OnBeginCamera;
        // Torn down (leaving Play Mode, unloading): everything off, but no re-parenting while the hierarchy goes.
        End(false);
    }

    private void OnDestroy()
    {
        End(false);
        Discard(blurMaterial);
        Discard(vignetteMaterial);
        Discard(streakMaterial);
        Discard(vignetteMesh);
        Discard(streakMesh);
        Discard(windClip);
    }

    private static void Discard(Object item)
    {
        if (item != null) Destroy(item);
    }

    /// <summary>The start of the frame: last frame's field of view and shake come off before anything reads the
    /// camera (this runs before the test drive's own Update).</summary>
    private void Update()
    {
        RestoreCamera();
    }

    private void LateUpdate()
    {
        TestDriveManager manager = TestDriveManager.Instance;
        TestDriveVehicle car = null;
        Camera camera = null;
        bool xr = false;
        if (manager == null || !manager.TryGetDrive(out car, out camera, out xr) || car == null || camera == null ||
            !car.isActiveAndEnabled)
        {
            if (active) End(true);
            return;
        }
        bool wantVr = xr || ForceVrLookForShots || XRSettings.isDeviceActive || Application.platform == RuntimePlatform.Android;
        if (!active || car != vehicle || camera != view || wantVr != vrPath)
        {
            End(true);
            Begin(car, camera, wantVr, xr);
        }
        long probe = TestDriveTyreModel.ProbeBegin();
        Tick(Mathf.Max(Time.deltaTime, 1e-4f));
        TestDriveTyreModel.ProbeEnd(probe, 3);
    }

    private void Begin(TestDriveVehicle car, Camera camera, bool vr, bool xr)
    {
        EnsureResources();
        active = true;
        vehicle = car;
        view = camera;
        vrPath = vr;
        realXr = xr && vr;
        blur = fovKick = shake = streakAlpha = 0f;
        aperture = VignetteOpen;
        decel = yawRate = driftAngle = tyreSlip = 0f;
        lastKmh = CurrentKmh();
        centreValid = false;
        rumbleTimer = knockTimer = 0f;
        RumbleAmplitude = 0f;
        for (int i = 0; i < wheelTravel.Length; i++) wheelTravel[i] = -1f;

        if (vignetteRenderer != null)
        {
            vignetteRenderer.transform.SetParent(camera.transform, false);
            vignetteRenderer.transform.localPosition = Vector3.zero;
            vignetteRenderer.transform.localRotation = Quaternion.identity;
            vignetteRenderer.enabled = false;
        }
        if (streakRenderer != null)
        {
            streakRenderer.transform.SetParent(car.transform, false);
            streakRenderer.transform.localPosition = Vector3.zero;
            streakRenderer.transform.localRotation = Quaternion.identity;
            streakRenderer.transform.localScale = Vector3.one;
            streakRenderer.enabled = false;
            Vector3 head = car.transform.InverseTransformPoint(camera.transform.position);
            for (int i = 0; i < StreakCount; i++) Respawn(i, head.y, true);
        }
        if (windSource != null)
        {
            windSource.transform.SetParent(car.EyeAnchor != null ? car.EyeAnchor : car.transform, false);
            windSource.transform.localPosition = Vector3.zero;
            windSource.volume = 0f;
            windFilter.cutoffFrequency = 500f;
            windSource.gameObject.SetActive(true);
            if (!windSource.isPlaying) windSource.Play();
        }
        if (car.Audio != null) car.Audio.SetWindScale(0f);

        haptics.Clear();
        if (realXr)
        {
            XROrigin origin = camera.GetComponentInParent<XROrigin>();
            if (origin != null) origin.GetComponentsInChildren(true, haptics);
        }
    }

    /// <summary>Everything off and restored; with <paramref name="detach"/>, the ring, the streaks and the wind
    /// source also come back under this object (off the camera and the car).</summary>
    private void End(bool detach)
    {
        RestoreCamera();
        if (vehicle != null && vehicle.Audio != null) vehicle.Audio.SetWindScale(1f);
        if (vignetteRenderer != null)
        {
            vignetteRenderer.enabled = false;
            if (detach) vignetteRenderer.transform.SetParent(transform, false);
        }
        if (streakRenderer != null)
        {
            streakRenderer.enabled = false;
            if (detach) streakRenderer.transform.SetParent(transform, false);
        }
        if (windSource != null)
        {
            windSource.Stop();
            windSource.volume = 0f;
            if (detach)
            {
                windSource.transform.SetParent(transform, false);
                windSource.gameObject.SetActive(false);
            }
        }
        haptics.Clear();
        blur = fovKick = shake = streakAlpha = 0f;
        aperture = VignetteOpen;
        RumbleAmplitude = 0f;
        SpeedKmh = 0f;
        active = false;
        vrPath = realXr = false;
        vehicle = null;
        view = null;
    }

    // ------------------------------------------------------------------ frame

    private float CurrentKmh()
    {
        if (ForceSpeedKmhForShots >= 0f) return ForceSpeedKmhForShots;
        return vehicle != null ? vehicle.SpeedKmh : 0f;
    }

    private static float Ease(float value, float target, float seconds, float dt)
    {
        // Exponential approach that covers 95 % of the way in the given time.
        return Mathf.Lerp(value, target, 1f - Mathf.Exp(-3f * dt / seconds));
    }

    private static float Smooth(float from, float to, float value) => Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(from, to, value));

    private void Tick(float dt)
    {
        float kmh = CurrentKmh();
        SpeedKmh = kmh;
        float forced = ForceSpeedKmhForShots;
        // Deceleration (m/s^2) and yaw rate (deg/s), smoothed, for the vignette.
        float measuredDecel = forced >= 0f ? 0f : Mathf.Max(0f, (lastKmh - kmh) / 3.6f / dt);
        lastKmh = kmh;
        decel = Ease(decel, measuredDecel, 0.25f, dt);
        float measuredYaw = forced >= 0f || vehicle.Body == null ? 0f : Mathf.Abs(vehicle.Body.angularVelocity.y) * Mathf.Rad2Deg;
        yawRate = Ease(yawRate, measuredYaw, 0.25f, dt);
        // Drift angle (deg) and tyre slip (0..1), smoothed: a sliding car narrows the vignette and rumbles the hands.
        float measuredDrift = forced >= 0f ? 0f : Mathf.Abs(vehicle.DriftAngle);
        driftAngle = Ease(driftAngle, measuredDrift, 0.2f, dt);
        tyreSlip = Ease(tyreSlip, forced >= 0f ? 0f : vehicle.TyreSqueal, 0.12f, dt);
        bool moving = kmh > OffAtOrBelowKmh;
        float travelSign = forced >= 0f || vehicle.ForwardSpeed >= 0f ? 1f : -1f;

        if (!vrPath)
        {
            // The depth mask keeps only a cockpit sharp; from the chase camera (V, unparented) the car itself would
            // smear, so the blur runs only from the seat. The cut is instant, so the blur goes at once too.
            bool cockpit = view.transform.IsChildOf(vehicle.transform);
            blur = cockpit ? Ease(blur, moving ? Smooth(BlurFromKmh, BlurFullKmh, kmh) : 0f, BlurEase, dt) : 0f;
            if (blur < 0.0005f) blur = 0f;
            fovKick = Ease(fovKick, moving ? FovKickDegrees * Smooth(OffAtOrBelowKmh, TopKmh, kmh) : 0f, FovEase, dt);
            if (fovKick < 0.001f) fovKick = 0f;
            shake = Ease(shake, Mathf.InverseLerp(ShakeFromKmh, TopKmh, kmh), ShakeEase, dt);
            if (shake < 0.001f) shake = 0f;
            ApplyCamera();
            UpdateCentre(travelSign, dt);
        }
        else
        {
            blur = fovKick = shake = 0f;
            UpdateVignette(kmh, dt);
            UpdateHaptics(kmh, dt);
        }
        UpdateStreaks(kmh, travelSign, dt);
        UpdateWind(kmh);
    }

    // ------------------------------------------------------------------ desktop camera

    private void ApplyCamera()
    {
        if (view == null) return;
        if (fovKick > 0f)
        {
            baseFov = view.fieldOfView;
            appliedFov = baseFov + fovKick;
            view.fieldOfView = appliedFov;
            appliedFov = view.fieldOfView;
            fovApplied = true;
        }
        if (shake > 0f)
        {
            Transform t = view.transform;
            basePosition = t.localPosition;
            baseRotation = t.localRotation;
            float time = Time.time;
            var angles = new Vector3(Noise(time * 11.3f, 0.37f), Noise(time * 9.1f, 4.71f), Noise(time * 13.7f, 8.13f) * 0.6f);
            angles = Vector3.ClampMagnitude(angles * ShakeDegrees, ShakeDegrees) * shake;
            var offset = new Vector3(Noise(time * 8.3f, 12.9f), Noise(time * 10.7f, 17.3f), 0f);
            offset = Vector3.ClampMagnitude(offset * ShakeMetres, ShakeMetres) * shake;
            t.localPosition = basePosition + baseRotation * offset;
            t.localRotation = baseRotation * Quaternion.Euler(angles);
            appliedPosition = t.localPosition;
            appliedRotation = t.localRotation;
            poseApplied = true;
        }
    }

    private static float Noise(float x, float y) => Mathf.Clamp((Mathf.PerlinNoise(x, y) - 0.5f) * 2.2f, -1f, 1f);

    /// <summary>Takes this frame's field of view and shake off again, where nothing else has changed them since.</summary>
    private void RestoreCamera()
    {
        if (view != null)
        {
            if (poseApplied)
            {
                Transform t = view.transform;
                if (t.localPosition == appliedPosition && t.localRotation == appliedRotation)
                {
                    t.localPosition = basePosition;
                    t.localRotation = baseRotation;
                }
            }
            if (fovApplied && view.fieldOfView == appliedFov) view.fieldOfView = baseFov;
        }
        poseApplied = fovApplied = false;
    }

    /// <summary>The focus of expansion: where the direction of travel lands on the screen.</summary>
    private void UpdateCentre(float travelSign, float dt)
    {
        Vector3 travel = vehicle.transform.forward * travelSign;
        Vector3 point = view.WorldToViewportPoint(view.transform.position + travel * 100f);
        var target = new Vector2(0.5f, 0.45f);
        if (point.z > 0.1f) target = new Vector2(Mathf.Clamp(point.x, 0.2f, 0.8f), Mathf.Clamp(point.y, 0.2f, 0.8f));
        centre = centreValid ? Vector2.Lerp(centre, target, 1f - Mathf.Exp(-dt / 0.08f)) : target;
        centreValid = true;
    }

    private void OnBeginCamera(ScriptableRenderContext context, Camera camera)
    {
        if (!active || vrPath || camera != view || blur <= 0.001f || blurPass == null) return;
        UniversalAdditionalCameraData data = camera.GetUniversalAdditionalCameraData();
        if (data == null || data.scriptableRenderer == null) return;
        float width = Mathf.Max(1, camera.pixelWidth), height = Mathf.Max(1, camera.pixelHeight);
        blurMaterial.SetVector(BlurCentreId, new Vector4(centre.x, centre.y, width / height, (Time.frameCount & 63) * 5.588238f));
        blurMaterial.SetVector(BlurDepthId, new Vector4(BlurCabinMetres, BlurFarMetres, BlurSharpRadius, BlurFullRadius));
        blurMaterial.SetVector(BlurScreenId, new Vector4(width, height, 1f / width, 1f / height));
        blurPass.Parameters = new Vector4(blur, BlurLength, BlurFringePixels, 0f);
        data.scriptableRenderer.EnqueuePass(blurPass);
    }

    // ------------------------------------------------------------------ VR vignette and haptics

    private void UpdateVignette(float kmh, float dt)
    {
        float target = VignetteOpen;
        if (kmh > OffAtOrBelowKmh)
        {
            target = Mathf.Lerp(VignetteOpen, VignetteTop, Smooth(OffAtOrBelowKmh, TopKmh, kmh));
            // A little narrower when braking hard.
            float speedScale = Mathf.InverseLerp(OffAtOrBelowKmh, 80f, kmh);
            target -= 5f * Mathf.InverseLerp(2f, 8f, decel) * speedScale;
        }
        // Narrower when turning hard and when the car slides at an angle to its nose (a drift): the moments that
        // unsettle most; from 12 km/h, as drifts happen at moderate speed.
        float turnScale = Mathf.InverseLerp(12f, 40f, kmh);
        float turn = (7f * Mathf.InverseLerp(10f, 50f, yawRate) + 8f * Mathf.InverseLerp(6f, 32f, driftAngle)) * turnScale;
        target -= turn;
        if (target < VignetteOpen) target = Mathf.Max(VignetteMin, target);
        aperture = Ease(aperture, target, VignetteEase, dt);
        bool show = aperture < VignetteOpen - 0.5f;
        if (vignetteRenderer == null) return;
        if (show) vignetteMaterial.SetFloat(ApertureId, aperture);
        if (vignetteRenderer.enabled != show) vignetteRenderer.enabled = show;
    }

    private void UpdateHaptics(float kmh, float dt)
    {
        RumbleAmplitude = kmh > RumbleFromKmh ? Mathf.Lerp(RumbleMin, RumbleMax, Mathf.InverseLerp(RumbleFromKmh, TopKmh, kmh)) : 0f;
        // Sliding tyres buzz through the wheel: a rumble that grows with the slip.
        if (tyreSlip > 0.08f) RumbleAmplitude = Mathf.Max(RumbleAmplitude, Mathf.Lerp(0.12f, 0.45f, Mathf.InverseLerp(0.08f, 0.8f, tyreSlip)));
        if (!realXr) return;
        rumbleTimer -= dt;
        knockTimer -= dt;
        float knock = KerbKnock(kmh);
        if (knock > 0f && knockTimer <= 0f)
        {
            knockTimer = KnockInterval;
            rumbleTimer = RumbleInterval;
            Knocks++;
            SendHaptics(Mathf.Lerp(0.3f, 0.75f, knock), 0.07f);
        }
        else if (RumbleAmplitude > 0f && rumbleTimer <= 0f)
        {
            rumbleTimer = RumbleInterval;
            SendHaptics(RumbleAmplitude, RumbleInterval * 1.3f);
        }
    }

    /// <summary>A wheel's suspension compressing sharply between two frames (a kerb or a drop): 0 none, 1 hard.</summary>
    private float KerbKnock(float kmh)
    {
        float knock = 0f;
        int count = Mathf.Min(vehicle.Wheels.Count, wheelTravel.Length);
        for (int i = 0; i < count; i++)
        {
            WheelCollider wheel = vehicle.Wheels[i].collider;
            if (wheel == null) continue;
            float travel = 1f;
            WheelHit hit;
            if (wheel.GetGroundHit(out hit) && wheel.suspensionDistance > 0.001f)
                travel = Mathf.Clamp01((-wheel.transform.InverseTransformPoint(hit.point).y - wheel.radius) / wheel.suspensionDistance);
            float previous = wheelTravel[i];
            wheelTravel[i] = travel;
            if (previous < 0f || kmh < 8f) continue;
            knock = Mathf.Max(knock, Mathf.InverseLerp(0.3f, 0.9f, previous - travel));
        }
        return knock;
    }

    private void SendHaptics(float amplitude, float duration)
    {
        bool sent = false;
        for (int i = 0; i < haptics.Count; i++)
        {
            HapticImpulsePlayer player = haptics[i];
            if (player == null || !player.isActiveAndEnabled) continue;
            sent |= player.SendHapticImpulse(amplitude, duration);
        }
        if (sent) return;
        InputDevice left = InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);
        if (left.isValid) left.SendHapticImpulse(0u, amplitude, duration);
        InputDevice right = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
        if (right.isValid) right.SendHapticImpulse(0u, amplitude, duration);
    }

    // ------------------------------------------------------------------ streaks

    private void Respawn(int i, float headHeight, bool anywhere)
    {
        float radius = Random.Range(StreakInner, StreakOuter);
        // Round the travel axis, at the sides and above (below the eye the car's body hides them), never under the
        // road (the head is about 1.1 m above it).
        float angle = Random.Range(-0.3f, Mathf.PI + 0.3f);
        if (headHeight + radius * Mathf.Sin(angle) <= 0.35f) angle = -angle;
        streakRadius[i] = radius;
        streakCos[i] = Mathf.Cos(angle);
        streakSin[i] = Mathf.Sin(angle);
        // The leading end never inside the central cone (StreakCone in VR, StreakConeDesktop on the desktop): ahead by
        // at most radius / tan(cone + 3 degrees).
        float start = radius / Mathf.Tan(((vrPath ? StreakCone : StreakConeDesktop) + 3f) * Mathf.Deg2Rad);
        streakStart[i] = start;
        streakFront[i] = anywhere ? Random.Range(-StreakBehind, start) : start - Random.Range(0f, 0.3f);
        streakLength[i] = Random.Range(0.6f, 1.25f);
        streakBright[i] = Random.Range(0.45f, 1f);
    }

    private void UpdateStreaks(float kmh, float travelSign, float dt)
    {
        float target = Smooth(StreaksFromKmh, StreaksFullKmh, kmh) * (vrPath ? StreakVr : StreakDesktop);
        streakAlpha = Ease(streakAlpha, target, StreakEase, dt);
        if (streakAlpha < 0.002f) streakAlpha = 0f;
        bool show = streakAlpha > 0f && streakRenderer != null;
        if (streakRenderer != null && streakRenderer.enabled != show) streakRenderer.enabled = show;
        if (!show) return;

        Transform car = vehicle.transform;
        Vector3 eye = car.InverseTransformPoint(view.transform.position);
        float metres = kmh / 3.6f;
        float move = metres * 0.85f * dt;
        float length = Mathf.Clamp(metres * 0.075f, 0.6f, 5.5f);
        float along = travelSign;
        for (int i = 0; i < StreakCount; i++)
        {
            streakFront[i] -= move;
            // Gone once its trailing (front) end is behind the eye.
            if (streakFront[i] < -StreakBehind) Respawn(i, eye.y, false);
            float front = streakFront[i];
            float back = front - streakLength[i] * length;
            var offset = new Vector3(streakCos[i] * streakRadius[i], streakSin[i] * streakRadius[i], 0f);
            Vector3 head = eye + offset + new Vector3(0f, 0f, front * along);
            Vector3 tail = eye + offset + new Vector3(0f, 0f, back * along);
            Vector3 axis = head - tail;
            Vector3 side = Vector3.Cross(axis, (head + tail) * 0.5f - eye);
            float sideLength = side.magnitude;
            side = sideLength > 1e-5f ? side * (StreakWidth * 0.5f / sideLength) : Vector3.zero;
            int v = i * 4;
            streakVertices[v] = head + side;
            streakVertices[v + 1] = head - side;
            streakVertices[v + 2] = tail + side;
            streakVertices[v + 3] = tail - side;
            // Fade in over the first 3 m of travel from where it appeared.
            float fadeIn = Mathf.Clamp01((streakStart[i] - front) / 3f);
            byte a = (byte)(255f * Mathf.Clamp01(fadeIn * streakBright[i]));
            streakColors[v].a = a;
            streakColors[v + 1].a = a;
            streakColors[v + 2].a = a;
            streakColors[v + 3].a = a;
        }
        streakMesh.SetVertices(streakVertices, 0, streakVertices.Length, UnityEngine.Rendering.MeshUpdateFlags.DontRecalculateBounds);
        streakMesh.SetColors(streakColors, 0, streakColors.Length, UnityEngine.Rendering.MeshUpdateFlags.DontRecalculateBounds);
        streakMaterial.SetFloat(StreakIntensityId, streakAlpha);
    }

    // ------------------------------------------------------------------ wind

    private void UpdateWind(float kmh)
    {
        if (windSource == null) return;
        float t = Mathf.InverseLerp(25f, TopKmh, kmh);
        windSource.volume = 0.75f * t * Mathf.Sqrt(t);
        windFilter.cutoffFrequency = Mathf.Lerp(450f, 5200f, t * t * (3f - 2f * t));
        windSource.pitch = Mathf.Lerp(0.9f, 1.12f, t);
    }

    // ------------------------------------------------------------------ resources (built once)

    private void EnsureResources()
    {
        if (resourcesReady) return;
        resourcesReady = true;
        Shader blurShader = Resources.Load<Shader>("TestDriveSpeedBlur");
        if (blurShader != null && blurShader.isSupported)
        {
            blurMaterial = new Material(blurShader) { name = "Test Drive Speed Blur", hideFlags = HideFlags.DontSave };
            blurPass = new TestDriveSpeedBlurPass(blurMaterial);
        }
        else Debug.LogWarning("[Test Drive] The speed blur shader is missing or not supported; no radial blur.");

        Shader vignetteShader = Resources.Load<Shader>("TestDriveSpeedVignette");
        if (vignetteShader != null)
        {
            vignetteMaterial = new Material(vignetteShader) { name = "Test Drive Speed Vignette", hideFlags = HideFlags.DontSave };
            vignetteMaterial.SetFloat(FeatherId, VignetteFeather);
            vignetteMaterial.SetFloat(RadiusId, VignetteRadius);
            vignetteMaterial.SetFloat(OpacityId, 1f);
            vignetteMaterial.SetFloat(ApertureId, VignetteOpen);
            vignetteMesh = BuildVignetteMesh();
            vignetteRenderer = MakeRenderer("Test Drive Speed Vignette", vignetteMesh, vignetteMaterial);
        }
        Shader streakShader = Resources.Load<Shader>("TestDriveSpeedStreaks");
        if (streakShader != null)
        {
            streakMaterial = new Material(streakShader) { name = "Test Drive Speed Streaks", hideFlags = HideFlags.DontSave };
            streakMaterial.SetFloat(StreakIntensityId, 0f);
            streakMesh = BuildStreakMesh();
            streakRenderer = MakeRenderer("Test Drive Speed Streaks", streakMesh, streakMaterial);
        }

        var wind = new GameObject("Test Drive Wind");
        wind.transform.SetParent(transform, false);
        wind.SetActive(false);
        windSource = wind.AddComponent<AudioSource>();
        windSource.playOnAwake = false;
        windSource.loop = true;
        windSource.spatialBlend = 0f;
        windSource.dopplerLevel = 0f;
        windSource.volume = 0f;
        windSource.priority = 96;
        windFilter = wind.AddComponent<AudioLowPassFilter>();
        windFilter.cutoffFrequency = 500f;
        windFilter.lowpassResonanceQ = 1.1f;
        windClip = BuildWindClip();
        windSource.clip = windClip;
    }

    private MeshRenderer MakeRenderer(string name, Mesh mesh, Material material)
    {
        var go = new GameObject(name);
        go.transform.SetParent(transform, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        MeshRenderer renderer = go.AddComponent<MeshRenderer>();
        renderer.sharedMaterial = material;
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        renderer.lightProbeUsage = LightProbeUsage.Off;
        renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
        renderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
        renderer.allowOcclusionWhenDynamic = false;
        renderer.enabled = false;
        return renderer;
    }

    /// <summary>The ring: rows at fixed angles out from the edge of the opening (dense in the feather), columns round
    /// the view axis. position.xy = (cos, sin) of the direction round the axis, position.z = degrees past the edge.</summary>
    private static Mesh BuildVignetteMesh()
    {
        float[] rows = { 0f, 2f, 4.5f, 7f, 9.5f, 12f, 14.5f, 17f, 20f, 26f, 36f, 50f, 70f, 95f };
        const int columns = 48;
        var vertices = new Vector3[rows.Length * columns];
        for (int r = 0; r < rows.Length; r++)
            for (int c = 0; c < columns; c++)
            {
                float a = c * Mathf.PI * 2f / columns;
                vertices[r * columns + c] = new Vector3(Mathf.Cos(a), Mathf.Sin(a), rows[r]);
            }
        var triangles = new int[(rows.Length - 1) * columns * 6];
        int t = 0;
        for (int r = 0; r < rows.Length - 1; r++)
            for (int c = 0; c < columns; c++)
            {
                int a = r * columns + c, b = r * columns + (c + 1) % columns;
                int d = a + columns, e = b + columns;
                triangles[t++] = a; triangles[t++] = d; triangles[t++] = b;
                triangles[t++] = b; triangles[t++] = d; triangles[t++] = e;
            }
        var mesh = new Mesh { name = "Test Drive Speed Vignette", hideFlags = HideFlags.DontSave };
        mesh.vertices = vertices;
        mesh.triangles = triangles;
        // The vertex shader places the ring; the bounds only have to hold the sphere round the eye.
        mesh.bounds = new Bounds(Vector3.zero, Vector3.one * (VignetteRadius * 2.5f));
        return mesh;
    }

    private Mesh BuildStreakMesh()
    {
        var uv = new Vector2[StreakCount * 4];
        var triangles = new int[StreakCount * 6];
        for (int i = 0; i < StreakCount; i++)
        {
            int v = i * 4;
            // Leading end (the one moving away rearward) bright at uv.x = 0; the tail toward the front at 1.
            uv[v] = new Vector2(1f, 0f);
            uv[v + 1] = new Vector2(1f, 1f);
            uv[v + 2] = new Vector2(0f, 0f);
            uv[v + 3] = new Vector2(0f, 1f);
            int t = i * 6;
            triangles[t] = v; triangles[t + 1] = v + 2; triangles[t + 2] = v + 1;
            triangles[t + 3] = v + 1; triangles[t + 4] = v + 2; triangles[t + 5] = v + 3;
            for (int k = 0; k < 4; k++) streakColors[v + k] = new Color32(255, 255, 255, 0);
        }
        var mesh = new Mesh { name = "Test Drive Speed Streaks", hideFlags = HideFlags.DontSave };
        mesh.MarkDynamic();
        mesh.vertices = streakVertices;
        mesh.colors32 = streakColors;
        mesh.uv = uv;
        mesh.triangles = triangles;
        // Streaks stay within StreakOuter of the eye, which stays within the car: one fixed box round the car.
        mesh.bounds = new Bounds(new Vector3(0f, 1f, 0f), new Vector3(16f, 16f, 22f));
        return mesh;
    }

    /// <summary>
    /// The wind: 2.5 s of noise shaped like air rushing past a car (a pink-ish body, a hollow band near 300 Hz, a hiss
    /// that comes and goes in slow gusts), its two ends cross-faded so the loop has no seam.
    /// </summary>
    private static AudioClip BuildWindClip()
    {
        int rate = AudioSettings.outputSampleRate > 0 ? AudioSettings.outputSampleRate : 48000;
        int length = Mathf.RoundToInt(rate * WindClipSeconds);
        int fade = rate / 4;
        var raw = new float[length + fade];
        uint state = 0x9E3779B9u;
        float b0 = 0f, b1 = 0f, b2 = 0f, low = 0f, band1 = 0f, band2 = 0f, hiss = 0f;
        float aBand1 = 1f - Mathf.Exp(-2f * Mathf.PI * 420f / rate), aBand2 = 1f - Mathf.Exp(-2f * Mathf.PI * 190f / rate);
        float aLow = 1f - Mathf.Exp(-2f * Mathf.PI * 900f / rate), aHiss = 1f - Mathf.Exp(-2f * Mathf.PI * 3200f / rate);
        for (int i = 0; i < raw.Length; i++)
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            float white = (state & 0xFFFFFF) / 8388608f - 1f;
            // Pink-ish body (three leaky integrators).
            b0 = 0.99765f * b0 + white * 0.0990460f;
            b1 = 0.96300f * b1 + white * 0.2965164f;
            b2 = 0.57000f * b2 + white * 1.0526913f;
            float pink = (b0 + b1 + b2 + white * 0.1848f) * 0.16f;
            low += aLow * (pink - low);
            // The hollow band: a difference of two low-passes.
            band1 += aBand1 * (white - band1);
            band2 += aBand2 * (band1 - band2);
            float hollow = (band1 - band2) * 1.6f;
            hiss += aHiss * (white - hiss);
            float hissBand = (white - hiss) * 0.05f;
            // Slow gusts, periodic over the loop (whole cycles), so the loop's ends match.
            float phase = (float)(i % length) / length * Mathf.PI * 2f;
            float gust = 0.78f + 0.14f * Mathf.Sin(phase * 2f + 0.6f) + 0.08f * Mathf.Sin(phase * 5f + 2.1f);
            float hissGust = 0.6f + 0.4f * Mathf.Sin(phase * 3f + 1.3f);
            raw[i] = (low * 0.9f + hollow * 0.55f) * gust + hissBand * hissGust;
        }
        var data = new float[length];
        for (int i = 0; i < length; i++) data[i] = raw[i];
        // Equal-power cross-fade: the loop's start blends from the noise that follows its end.
        for (int i = 0; i < fade; i++)
        {
            float w = (float)i / fade;
            data[i] = raw[i] * Mathf.Sqrt(w) + raw[length + i] * Mathf.Sqrt(1f - w);
        }
        float peak = 1e-4f;
        for (int i = 0; i < length; i++) peak = Mathf.Max(peak, Mathf.Abs(data[i]));
        float gain = 0.7f / peak;
        for (int i = 0; i < length; i++) data[i] *= gain;
        AudioClip clip = AudioClip.Create("Test Drive Wind", length, 1, rate, false);
        clip.SetData(data, 0);
        clip.hideFlags = HideFlags.DontSave;
        return clip;
    }
}
