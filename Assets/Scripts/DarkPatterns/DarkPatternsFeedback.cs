using UnityEngine;
using UnityEngine.XR;

/// <summary>
/// The feedback the demo plays: the configurator's reward for an expensive option (a soft three-pulse vibration on
/// the controllers in the headset, a short premium chime and a warm light pulse at the stand), the dry click of a
/// cheap one, and the street's approving murmur and whistle. Every sound is synthesised once, in Awake (no audio assets).
/// In batch mode the haptic pulses are written to the log instead of a controller.
/// </summary>
[DisallowMultipleComponent]
public sealed class DarkPatternsFeedback : MonoBehaviour
{
    private struct Pulse
    {
        public float at, amplitude, duration;
    }

    public static DarkPatternsFeedback Instance { get; private set; }

    private static AudioClip chime, click, whistle, murmur;
    private const int MaxPending = 8;
    private readonly Pulse[] pending = new Pulse[MaxPending];
    private int pendingCount;
    private AudioSource kioskSource;
    private AudioSource[] streetSources;
    private int nextStreet;
    private Light warm;
    private float warmStart = -1f, warmPeak;
    private static readonly Color WarmColour = new Color(1f, 0.66f, 0.34f);
    private const float WarmSeconds = 1.2f;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        Instance = null;
        chime = click = whistle = murmur = null;
    }

    private void Awake()
    {
        Instance = this;
        kioskSource = MakeSource("Dark Patterns Kiosk Sound", 0.85f, 1.5f, 14f);
        streetSources = new AudioSource[3];
        for (int i = 0; i < streetSources.Length; i++) streetSources[i] = MakeSource("Dark Patterns Street Sound " + i, 1f, 4f, 45f);
        var lightObject = new GameObject("Dark Patterns Warm Light");
        lightObject.transform.SetParent(transform, false);
        warm = lightObject.AddComponent<Light>();
        warm.type = LightType.Point;
        warm.color = WarmColour;
        warm.range = 3.2f;
        warm.intensity = 0f;
        warm.shadows = LightShadows.None;
        warm.enabled = false;
        // Every clip is synthesised now, under the scene load: built on first use, the murmur alone (about 1.6 million
        // harmonic steps) cost a long frame mid-drive on the Quest, the chime one at the first expensive option.
        _ = Chime;
        _ = Click01;
        _ = Whistle01;
        _ = Murmur01;
    }

    private void OnDestroy()
    {
        if (Instance == this) Instance = null;
    }

    private AudioSource MakeSource(string name, float spatial, float min, float max)
    {
        var go = new GameObject(name);
        go.transform.SetParent(transform, false);
        AudioSource s = go.AddComponent<AudioSource>();
        s.playOnAwake = false;
        s.spatialBlend = spatial;
        s.rolloffMode = AudioRolloffMode.Linear;
        s.minDistance = min;
        s.maxDistance = max;
        s.dopplerLevel = 0f;
        return s;
    }

    // ------------------------------------------------------------------ the configurator

    /// <summary>An expensive option: the soft vibration, the chime and the warm light pulse at <paramref name="at"/>.</summary>
    public void Reward(Vector3 at, string what)
    {
        bool xr = XRSettings.isDeviceActive;
        Schedule(0f, 0.18f, 0.05f);
        Schedule(0.09f, 0.32f, 0.07f);
        Schedule(0.2f, 0.22f, 0.12f);
        kioskSource.transform.position = at;
        kioskSource.PlayOneShot(Chime, 0.6f);
        warm.transform.position = at;
        warmPeak = DarkPatternsSession.Quest ? 1.6f : 2.6f;
        warmStart = Time.time;
        warm.enabled = true;
        DarkPatternsSession.Log("REWARD " + what + ": haptic 3 soft pulses (0.18, 0.32, 0.22) on both controllers" +
                                (xr ? "" : " (no XR device: logged only)") + ", chime, warm light pulse " +
                                warmPeak.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " at the stand");
    }

    /// <summary>A cheap option (or any option in honest mode): a dry click, no vibration, no light.</summary>
    public void Click(Vector3 at, string what)
    {
        kioskSource.transform.position = at;
        kioskSource.PlayOneShot(Click01, 0.45f);
        DarkPatternsSession.Log("CLICK " + what + ": dry click only (no haptic, no chime, no light)");
    }

    /// <summary>0 when the warm light is out, up to 1 at its peak (the panel's glow follows it).</summary>
    public float WarmLevel => warm != null && warm.enabled && warmPeak > 0f ? warm.intensity / warmPeak : 0f;

    // ------------------------------------------------------------------ the street

    public void Murmur(Vector3 at, float volume) => PlayStreet(at, Murmur01, volume);
    public void Whistle(Vector3 at, float volume) => PlayStreet(at, Whistle01, volume);

    private void PlayStreet(Vector3 at, AudioClip clip, float volume)
    {
        AudioSource s = streetSources[nextStreet];
        nextStreet = (nextStreet + 1) % streetSources.Length;
        s.transform.position = at;
        s.pitch = 0.94f + 0.12f * Random.value;
        s.PlayOneShot(clip, Mathf.Clamp01(volume));
    }

    // ------------------------------------------------------------------ frame

    private void Schedule(float delay, float amplitude, float duration)
    {
        if (pendingCount >= MaxPending) return;
        pending[pendingCount++] = new Pulse { at = Time.unscaledTime + delay, amplitude = amplitude, duration = duration };
    }

    private void Update()
    {
        if (warmStart >= 0f)
        {
            float t = Time.time - warmStart;
            if (t >= WarmSeconds)
            {
                warmStart = -1f;
                warm.intensity = 0f;
                warm.enabled = false;
            }
            else warm.intensity = warmPeak * (t < 0.12f ? t / 0.12f : Mathf.Exp(-(t - 0.12f) * 3.2f));
        }
        if (pendingCount == 0) return;
        float now = Time.unscaledTime;
        for (int i = pendingCount - 1; i >= 0; i--)
        {
            if (pending[i].at > now) continue;
            Pulse p = pending[i];
            pending[i] = pending[--pendingCount];
            if (!XRSettings.isDeviceActive) continue;
            Impulse(XRNode.LeftHand, p.amplitude * 0.7f, p.duration);
            Impulse(XRNode.RightHand, p.amplitude, p.duration);
        }
    }

    private static void Impulse(XRNode node, float amplitude, float duration)
    {
        InputDevice device = InputDevices.GetDeviceAtXRNode(node);
        if (device.isValid) device.SendHapticImpulse(0u, Mathf.Clamp01(amplitude), duration);
    }

    // ------------------------------------------------------------------ synthesised sounds

    private const int Rate = 44100;

    /// <summary>A short premium chime: a bell arpeggio (C6 E6 G6 C7) with a soft inharmonic partial.</summary>
    private static AudioClip Chime
    {
        get
        {
            if (chime != null) return chime;
            int n = (int)(Rate * 1.5f);
            var data = new float[n];
            float[] notes = { 1046.5f, 1318.5f, 1568f, 2093f };
            for (int k = 0; k < notes.Length; k++)
            {
                int start = (int)(Rate * 0.07f * k);
                float f = notes[k];
                for (int i = start; i < n; i++)
                {
                    float t = (i - start) / (float)Rate;
                    float attack = 1f - Mathf.Exp(-t * 400f);
                    data[i] += attack * (0.22f * Mathf.Exp(-t * 3.2f) * Mathf.Sin(2f * Mathf.PI * f * t) +
                                         0.05f * Mathf.Exp(-t * 7f) * Mathf.Sin(2f * Mathf.PI * f * 2.76f * t));
                }
            }
            chime = Make("Dark Patterns Chime", data, 0.6f);
            return chime;
        }
    }

    /// <summary>A dry 30 ms click.</summary>
    private static AudioClip Click01
    {
        get
        {
            if (click != null) return click;
            int n = (int)(Rate * 0.03f);
            var data = new float[n];
            var random = new System.Random(3);
            for (int i = 0; i < n; i++)
            {
                float t = i / (float)Rate;
                data[i] = 0.6f * Mathf.Exp(-t / 0.0015f) * (float)(random.NextDouble() * 2.0 - 1.0) +
                          0.4f * Mathf.Exp(-t / 0.004f) * Mathf.Sin(2f * Mathf.PI * 2600f * t);
            }
            click = Make("Dark Patterns Click", data, 0.7f);
            return click;
        }
    }

    /// <summary>A two-part wolf whistle.</summary>
    private static AudioClip Whistle01
    {
        get
        {
            if (whistle != null) return whistle;
            int n = (int)(Rate * 1f);
            var data = new float[n];
            var random = new System.Random(5);
            double phase = 0.0;
            for (int i = 0; i < n; i++)
            {
                float t = i / (float)Rate;
                float f, env;
                if (t < 0.28f)
                {
                    float x = t / 0.28f;
                    f = Mathf.Lerp(1100f, 2500f, Mathf.SmoothStep(0f, 1f, x));
                    env = Mathf.Sqrt(Mathf.Sin(Mathf.PI * x));
                }
                else if (t > 0.42f && t < 0.95f)
                {
                    float x = (t - 0.42f) / 0.53f;
                    f = x < 0.4f ? Mathf.Lerp(1300f, 2700f, Mathf.SmoothStep(0f, 1f, x / 0.4f))
                                 : Mathf.Lerp(2700f, 1050f, Mathf.SmoothStep(0f, 1f, (x - 0.4f) / 0.6f));
                    env = Mathf.Sqrt(Mathf.Sin(Mathf.PI * x));
                }
                else { f = 1500f; env = 0f; }
                f *= 1f + 0.006f * Mathf.Sin(2f * Mathf.PI * 6f * t);
                phase += 2.0 * System.Math.PI * f / Rate;
                data[i] = env * (0.45f * (float)System.Math.Sin(phase) + 0.03f * (float)(random.NextDouble() * 2.0 - 1.0));
            }
            whistle = Make("Dark Patterns Whistle", data, 0.55f);
            return whistle;
        }
    }

    /// <summary>An approving "ooh" of a few voices: harmonics shaped by the formants of a rounded vowel.</summary>
    private static AudioClip Murmur01
    {
        get
        {
            if (murmur != null) return murmur;
            const int rate = 22050;
            int n = (int)(rate * 1.4f);
            var data = new float[n];
            float[] f0s = { 118f, 142f, 176f, 204f, 231f };
            float[] offsets = { 0f, 0.08f, 0.15f, 0.05f, 0.2f };
            for (int v = 0; v < f0s.Length; v++)
            {
                int start = (int)(offsets[v] * rate);
                float length = 1.4f - offsets[v];
                double[] phases = new double[12];
                for (int i = start; i < n; i++)
                {
                    float t = (i - start) / (float)rate;
                    float x = t / length;
                    float env = Mathf.Clamp01(t / 0.15f) * Mathf.Clamp01((length - t) / 0.45f);
                    float f0 = f0s[v] * (1f + 0.1f * Mathf.Sin(Mathf.PI * x) + 0.01f * Mathf.Sin(2f * Mathf.PI * 5f * t + v));
                    float sample = 0f;
                    for (int k = 1; k <= 12; k++)
                    {
                        float fk = f0 * k;
                        if (fk > 2400f) break;
                        float a = Mathf.Exp(-Sq((fk - 360f) / 170f)) + 0.45f * Mathf.Exp(-Sq((fk - 780f) / 240f)) + 0.04f;
                        phases[k - 1] += 2.0 * System.Math.PI * fk / rate;
                        sample += a * (float)System.Math.Sin(phases[k - 1]) / k;
                    }
                    data[i] += env * sample * 0.2f;
                }
            }
            murmur = Make("Dark Patterns Murmur", data, 0.5f, rate);
            return murmur;
        }
    }

    private static float Sq(float x) => x * x;

    private static AudioClip Make(string name, float[] data, float peak, int rate = Rate)
    {
        float max = 1e-6f;
        for (int i = 0; i < data.Length; i++) max = Mathf.Max(max, Mathf.Abs(data[i]));
        float gain = peak / max;
        for (int i = 0; i < data.Length; i++) data[i] *= gain;
        AudioClip clip = AudioClip.Create(name, data.Length, 1, rate, false);
        clip.SetData(data, 0);
        return clip;
    }
}
