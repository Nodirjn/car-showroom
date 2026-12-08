using UnityEngine;
using UnityEngine.XR;

/// <summary>
/// Crash haptics in the headset (build step 720, on the test car): an impact buzzes both controllers, the hand on
/// the side that was hit harder; hard impacts add an aftershock; a scrape rumbles; breaking glass gives three short
/// ticks. An impact's pulse lasts from the first contact to the moment the car stopped closing on what it hit (the
/// crash intake's window) and its strength follows the peak deceleration. Only the controllers move: no camera shake
/// and no field-of-view change in XR.
/// </summary>
[DisallowMultipleComponent]
public sealed class TestDriveCrashHaptics : MonoBehaviour
{
    private struct Pulse
    {
        public float at, amplitude, duration;
        public bool left, right;
        public float otherShare;   // amplitude share of the hand away from the impact
    }

    private const int MaxPending = 8;
    private readonly Pulse[] pending = new Pulse[MaxPending];
    private int pendingCount;
    private float nextScrape;
    private TestDriveCrash intake;

    public static void Attach(TestDriveCarBuildInfo info)
    {
        if (info.Root == null || info.Vehicle == null) return;
        if (!XRSettings.isDeviceActive && Application.platform != RuntimePlatform.Android) return;
        if (info.Root.GetComponent<TestDriveCrashHaptics>() == null) info.Root.gameObject.AddComponent<TestDriveCrashHaptics>();
    }

    private void OnEnable()
    {
        if (intake == null) intake = GetComponent<TestDriveCrash>();
        TestDriveCrashBus.Impact += OnImpact;
        pendingCount = 0;
    }

    private void OnDisable()
    {
        TestDriveCrashBus.Impact -= OnImpact;
        pendingCount = 0;
    }

    private void OnImpact(TestDriveCrashEvent e)
    {
        if (e.Car != transform || !XRSettings.isDeviceActive) return;
        // The impact direction points into the car: from the left it points to the car's right.
        bool fromLeft = Vector3.Dot(e.Direction, transform.right) > 0f;
        if (e.Scrape)
        {
            if (Time.time < nextScrape) return;
            nextScrape = Time.time + 0.07f;
            float level = Mathf.Clamp01(e.Slip / 12f);
            Send(fromLeft, 0.12f + 0.15f * level, 0.07f, 0.6f);
            return;
        }
        if (e.DeltaV < 1f) return;
        float a, duration;
        if (intake != null && intake.LastPeakDeceleration > 0f && Mathf.Approximately(intake.LastDeltaV, e.DeltaV))
        {
            // The crash pulse itself: first contact to stop, as strong as the peak deceleration (30 g and more: full).
            a = Mathf.Clamp01(0.25f + intake.LastPeakDeceleration / (9.81f * 40f));
            duration = Mathf.Clamp(intake.LastPulseSeconds, 0.04f, 0.35f);
        }
        else
        {
            a = Mathf.Clamp01(0.3f + e.DeltaV / 14f);
            duration = Mathf.Clamp(0.05f + 0.018f * e.DeltaV, 0.05f, 0.35f);
        }
        Send(fromLeft, a, duration, 0.6f);
        if (e.DeltaV > 6f) Schedule(Time.time + 0.12f, fromLeft, 0.5f * a, duration, 0.6f);
    }

    /// <summary>Glass shattering: three ticks of 0.25, 40 ms apart, on both hands.</summary>
    public void Glass()
    {
        if (!XRSettings.isDeviceActive) return;
        for (int i = 0; i < 3; i++) Schedule(Time.time + i * 0.04f, true, 0.25f, 0.025f, 1f);
    }

    private void Schedule(float at, bool fromLeft, float amplitude, float duration, float otherShare)
    {
        if (pendingCount >= MaxPending) return;
        pending[pendingCount++] = new Pulse { at = at, amplitude = amplitude, duration = duration, left = fromLeft, right = !fromLeft, otherShare = otherShare };
    }

    private void Update()
    {
        if (pendingCount == 0) return;
        float now = Time.time;
        for (int i = pendingCount - 1; i >= 0; i--)
        {
            if (pending[i].at > now) continue;
            Pulse p = pending[i];
            Send(p.left, p.amplitude, p.duration, p.otherShare);
            pending[i] = pending[--pendingCount];
        }
    }

    /// <summary>The hand on the impact side gets the full amplitude, the other <paramref name="otherShare"/> of it.</summary>
    private static void Send(bool leftSide, float amplitude, float duration, float otherShare)
    {
        float a = Mathf.Clamp01(amplitude);
        Impulse(XRNode.LeftHand, leftSide ? a : a * otherShare, duration);
        Impulse(XRNode.RightHand, leftSide ? a * otherShare : a, duration);
    }

    private static void Impulse(XRNode node, float amplitude, float duration)
    {
        if (amplitude <= 0.001f) return;
        InputDevice device = InputDevices.GetDeviceAtXRNode(node);
        if (device.isValid) device.SendHapticImpulse(0u, amplitude, duration);
    }
}
