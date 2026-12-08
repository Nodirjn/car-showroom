using System;
using UnityEngine;

/// <summary>
/// Synthesised crash sounds of the test car (build step 710). Nothing is sampled: the impacts heard on the crash bus
/// become a body thump (low damped modes and a short click), a metal crunch (noise grains through narrow band-passes
/// with the panel's ringing modes) and, while the car slides along something, a scrape loop. The damage packages add
/// plastic cracks and breaking glass through <see cref="PlayPlastic"/> and <see cref="PlayGlass"/>. While the crash
/// structure yields, a crunch layer follows its plastic work per step (30 ms attack, 200 ms release), and a member that
/// breaks (a latch, hinge, clip, suspension arm or engine mount) snaps, at most once per 60 ms.
/// The sound plays from its own source on a child ("Crash Audio"), so the engine sound is untouched. The main thread
/// passes cues to the audio thread through a 16-slot ring; the audio thread runs six preallocated voices and never
/// allocates.
/// </summary>
[DisallowMultipleComponent]
public sealed class TestDriveCrashAudio : MonoBehaviour
{
    private Voice voice;
    private TestDriveCrashHaptics haptics;
    private float lastScrapeTime = -10f, scrapeSlip;
    private TestDriveLattice lattice;
    private float latticeLookAt, lastSnap = -10f, latticeStepAt = -10f;
    private int latticeVersion = -1;
    private bool structureSubscribed;
    // Plastic work of a crash step (J) that sounds the crunch layer at full level: a 50 km/h wall hit absorbs about 150 kJ
    // over some ten steps.
    private const float CrunchFullWork = 15000f, CrunchMax = 0.5f, SnapEvery = 0.06f;
    /// <summary>The crunch layer's last target level (0..0.5) and the snaps played, for the checks.</summary>
    public float CrunchLevel { get; private set; }
    public int SnapsPlayed { get; private set; }

    public static void Attach(TestDriveCarBuildInfo info)
    {
        if (info.Root == null || info.Root.GetComponent<TestDriveCrashAudio>() != null) return;
        TestDriveCrashAudio audio = info.Root.gameObject.AddComponent<TestDriveCrashAudio>();
        var child = new GameObject("Crash Audio");
        child.transform.SetParent(info.Root, false);
        // Low in the middle of the car, where the body takes the blows.
        child.transform.localPosition = new Vector3(0f, Mathf.Max(0.3f, info.BeltY * 0.6f), (info.FrontZ + info.RearZ) * 0.5f);
        AudioSource source = child.AddComponent<AudioSource>();
        source.playOnAwake = false;
        source.loop = true;
        source.spatialBlend = 0.65f;
        source.dopplerLevel = 0f;
        source.rolloffMode = AudioRolloffMode.Logarithmic;
        source.minDistance = 4f;
        source.maxDistance = 120f;
        source.volume = 1f;
        source.priority = 64;
        audio.voice = child.AddComponent<Voice>();
    }

    /// <summary>The crash sound of a car: on its root (or, failing that, anywhere under it).</summary>
    public static TestDriveCrashAudio Of(Transform car)
    {
        if (car == null) return null;
        TestDriveCrashAudio audio = car.GetComponent<TestDriveCrashAudio>();
        if (audio == null) audio = car.GetComponentInChildren<TestDriveCrashAudio>(true);
        return audio;
    }

    private void OnEnable()
    {
        TestDriveCrashBus.Impact += OnImpact;
        if (!structureSubscribed)
        {
            TestDriveStructureBus.Changed += OnStructure;
            structureSubscribed = true;
        }
    }

    private void OnDisable()
    {
        TestDriveCrashBus.Impact -= OnImpact;
        if (structureSubscribed)
        {
            TestDriveStructureBus.Changed -= OnStructure;
            structureSubscribed = false;
        }
        lastScrapeTime = -10f;
        CrunchLevel = 0f;
        if (voice != null && voice.Synth != null)
        {
            voice.Synth.SetScrape(0f, 900f);
            voice.Synth.SetCrunch(0f);
        }
    }

    /// <summary>A structural member of this car broke: a latch, hinge, clip, arm or mount snaps.</summary>
    private void OnStructure(TestDriveStructureEvent e)
    {
        if (!e.Broken || e.Car != transform || voice == null || voice.Synth == null) return;
        switch (e.Member)
        {
            case TestDriveMember.BonnetLatch:
            case TestDriveMember.BootLatch:
            case TestDriveMember.DoorLatch:
            case TestDriveMember.BonnetHinge:
            case TestDriveMember.DoorHinge:
            case TestDriveMember.BumperClip:
            case TestDriveMember.SuspensionArm:
            case TestDriveMember.EngineMount:
                break;
            default:
                return;
        }
        float now = Time.time;
        if (now - lastSnap < SnapEvery) return;
        lastSnap = now;
        SnapsPlayed++;
        float level = e.Member == TestDriveMember.SuspensionArm || e.Member == TestDriveMember.EngineMount ? 1f :
            e.Member == TestDriveMember.BumperClip ? 0.45f : 0.75f;
        voice.Synth.Push(Synth.Snap, level);
    }

    private void OnImpact(TestDriveCrashEvent e)
    {
        // Only this car's own events: the mirrored event of a car-to-car collision is the same crash.
        if (e.Car != transform || voice == null || voice.Synth == null) return;
        if (e.Scrape)
        {
            lastScrapeTime = Time.time;
            scrapeSlip = e.Slip;
            return;
        }
        float dv = e.DeltaV;
        if (dv < 0.6f) return;
        voice.Synth.Push(Synth.Thump, dv);
        if (dv >= 2.5f) voice.Synth.Push(Synth.Crunch, dv);
    }

    private void Update()
    {
        if (voice == null || voice.Synth == null) return;
        // The scrape holds while scrape events keep coming (every 0.07 s) and releases 0.15 s after the last one.
        bool scraping = Time.time - lastScrapeTime < 0.15f;
        float level = scraping ? Mathf.Clamp01(scrapeSlip / 12f) * 0.35f : 0f;
        voice.Synth.SetScrape(level, Mathf.Min(900f + 70f * scrapeSlip, 3000f));
        // The crunch layer follows the structure's plastic work of its last step.
        if (lattice == null && Time.unscaledTime >= latticeLookAt)
        {
            latticeLookAt = Time.unscaledTime + 1f;
            lattice = TestDriveLattice.Of(transform);
        }
        // Only a live step counts: a sleeping lattice keeps its last value, so a value older than 0.1 s is silence.
        float work = 0f;
        if (lattice != null && lattice.Active)
        {
            if (lattice.Version != latticeVersion)
            {
                latticeVersion = lattice.Version;
                latticeStepAt = Time.time;
            }
            if (Time.time - latticeStepAt < 0.1f) work = lattice.PlasticWorkLastStep;
        }
        float crunch = work > 0f ? CrunchMax * Mathf.Sqrt(Mathf.Clamp01(work / CrunchFullWork)) : 0f;
        if (crunch != CrunchLevel)
        {
            CrunchLevel = crunch;
            voice.Synth.SetCrunch(crunch);
        }
    }

    /// <summary>Glass breaking: laminated (the windscreen: a bright click and a creak) or tempered (side and rear
    /// glass: a shower of tinkles). <paramref name="level"/> 0..1.</summary>
    public void PlayGlass(bool tempered, float level)
    {
        if (voice != null && voice.Synth != null)
            voice.Synth.Push(tempered ? Synth.GlassTempered : Synth.GlassLaminated, Mathf.Clamp01(level));
        if (haptics == null) haptics = GetComponent<TestDriveCrashHaptics>();
        if (haptics != null) haptics.Glass();
    }

    /// <summary>A plastic part cracking or coming loose. <paramref name="level"/> 0..1.</summary>
    public void PlayPlastic(float level)
    {
        if (voice != null && voice.Synth != null) voice.Synth.Push(Synth.Plastic, Mathf.Clamp01(level));
    }

    // ------------------------------------------------------------------ audio thread

    /// <summary>The source's generator: a silent looping clip keeps the source playing, the filter adds the synth.</summary>
    private sealed class Voice : MonoBehaviour
    {
        public Synth Synth;

        private void Awake()
        {
            int rate = AudioSettings.outputSampleRate;
            Synth = new Synth(rate > 0 ? rate : 48000, (uint)(GetInstanceID() * 2654435761u) | 1u);
            AudioSource source = GetComponent<AudioSource>();
            AudioClip silence = AudioClip.Create("Test Drive Crash Silence", 1024, 1, rate > 0 ? rate : 48000, false);
            silence.SetData(new float[1024], 0);
            source.clip = silence;
        }

        private void OnEnable()
        {
            AudioSource source = GetComponent<AudioSource>();
            if (source != null && !source.isPlaying) source.Play();
        }

        private void OnAudioFilterRead(float[] data, int channels)
        {
            Synth synth = Synth;
            if (synth != null) synth.Render(data, channels);
        }
    }

    // SYNTH BEGIN (plain C#, no Unity types: also built and rendered offline by the audio checks)
    /// <summary>
    /// The crash synthesiser. <see cref="Push"/> and <see cref="SetScrape"/> are called from the main thread,
    /// <see cref="Render"/> from the audio thread. Six voices, RBJ-cookbook biquads, damped resonators; no allocation
    /// after construction.
    /// </summary>
    public sealed class Synth
    {
        public const int Thump = 0, Crunch = 1, Plastic = 2, GlassLaminated = 3, GlassTempered = 4, Snap = 5;
        private const int RingSize = 16, VoiceCount = 6, GrainCount = 8, TinkleCount = 48;
        private const float Pi = 3.14159265f;

        private struct Cue
        {
            public int kind;
            public float value;
        }

        private struct Biquad
        {
            public float b0, b1, b2, a1, a2, z1, z2;

            public float Run(float x)
            {
                float y = b0 * x + z1;
                z1 = b1 * x - a1 * y + z2;
                z2 = b2 * x - a2 * y;
                return y;
            }

            public void Reset() { z1 = z2 = 0f; }

            /// <summary>RBJ band-pass, 0 dB peak gain.</summary>
            public void BandPass(float rate, float f, float q)
            {
                float w = 2f * Pi * Math.Min(f, rate * 0.45f) / rate;
                float alpha = (float)Math.Sin(w) / (2f * q);
                float a0 = 1f + alpha;
                b0 = alpha / a0; b1 = 0f; b2 = -alpha / a0;
                a1 = -2f * (float)Math.Cos(w) / a0; a2 = (1f - alpha) / a0;
            }

            /// <summary>RBJ high-pass.</summary>
            public void HighPass(float rate, float f, float q)
            {
                float w = 2f * Pi * f / rate;
                float cos = (float)Math.Cos(w), alpha = (float)Math.Sin(w) / (2f * q);
                float a0 = 1f + alpha;
                b0 = (1f + cos) * 0.5f / a0; b1 = -(1f + cos) / a0; b2 = b0;
                a1 = -2f * cos / a0; a2 = (1f - alpha) / a0;
            }

            /// <summary>RBJ low-pass.</summary>
            public void LowPass(float rate, float f, float q)
            {
                float w = 2f * Pi * f / rate;
                float cos = (float)Math.Cos(w), alpha = (float)Math.Sin(w) / (2f * q);
                float a0 = 1f + alpha;
                b0 = (1f - cos) * 0.5f / a0; b1 = (1f - cos) / a0; b2 = b0;
                a1 = -2f * cos / a0; a2 = (1f - alpha) / a0;
            }
        }

        /// <summary>A damped sine, A r^n sin(w n), run as a two-pole recursion (no sin per sample).</summary>
        private struct Resonator
        {
            public float c1, c2, y1, y2;

            public void Start(float rate, float f, float decayPerSecond, float amplitude)
            {
                float w = 2f * Pi * f / rate;
                float r = (float)Math.Exp(-decayPerSecond / rate);
                c1 = 2f * r * (float)Math.Cos(w);
                c2 = r * r;
                y1 = 0f;
                y2 = -amplitude * (float)Math.Sin(w) / r;
            }

            public float Next()
            {
                float y = c1 * y1 - c2 * y2;
                y2 = y1;
                y1 = y;
                return y2;
            }

            public void Stop() { c1 = c2 = y1 = y2 = 0f; }
        }

        private struct Grain
        {
            public Biquad filter;
            public float gain;
            public int position, length;
        }

        private sealed class VoiceState
        {
            public bool active;
            public int kind;
            public int t, length;                 // samples
            public float level, param, decay;
            public readonly Resonator[] modes = new Resonator[3];
            public readonly Grain[] grains = new Grain[GrainCount];
            public readonly Resonator[] tinkles = new Resonator[TinkleCount];
            public int nextTinkle;
            public Biquad f1, f2;
            public float pulse;                   // creak pulse envelope
        }

        private readonly float rate;
        private readonly Cue[] ring = new Cue[RingSize];
        private volatile int written;
        private int read;
        private readonly VoiceState[] voices = new VoiceState[VoiceCount];
        private uint random;

        // Scrape loop.
        private volatile float scrapeTarget, scrapeFrequency = 900f;
        private float scrapeLevel, scrapeFreqNow = 900f;
        private Biquad scrapeBand, stickSlip;
        private readonly float attack, release;
        // Crunch layer: band-passed noise with sparse crackles, following the structure's plastic work.
        private volatile float crunchTarget;
        private float crunchLevel, crackle;
        private Biquad crunchBand, crackleBand;
        private readonly float crunchAttack, crunchRelease, crackleDecay, crunchGain, crackleGain;
        private readonly int fade;
        private readonly float fadeScale;

        public Synth(int sampleRate, uint seed)
        {
            rate = sampleRate;
            random = seed != 0u ? seed : 0x9E3779B9u;
            for (int i = 0; i < VoiceCount; i++) voices[i] = new VoiceState();
            scrapeBand.BandPass(rate, 900f, 2f);
            stickSlip.LowPass(rate, 35f, 0.707f);
            attack = 1f - (float)Math.Exp(-1f / (0.02f * rate));
            release = 1f - (float)Math.Exp(-1f / (0.08f * rate));
            crunchBand.BandPass(rate, 520f, 1.2f);
            crackleBand.BandPass(rate, 2600f, 2.5f);
            crunchAttack = 1f - (float)Math.Exp(-1f / (0.03f * rate));
            crunchRelease = 1f - (float)Math.Exp(-1f / (0.2f * rate));
            crackleDecay = (float)Math.Exp(-1f / (0.002f * rate));
            crunchGain = (float)Math.Sqrt(1.2f * rate / (Pi * 520f));
            crackleGain = (float)Math.Sqrt(2.5f * rate / (Pi * 2600f));
            fade = Math.Max(1, (int)(0.005f * rate));
            fadeScale = 1f / fade;
        }

        /// <summary>Main thread: one cue. Thump and Crunch take the impact's delta-v in m/s, the others a level 0..1.</summary>
        public void Push(int kind, float value)
        {
            int w = written;
            ring[w & (RingSize - 1)] = new Cue { kind = kind, value = value };
            written = w + 1;   // volatile write publishes the slot
        }

        /// <summary>Main thread: the scrape loop's level (0 releases it over 80 ms) and band-pass centre.</summary>
        public void SetScrape(float level, float frequency)
        {
            scrapeFrequency = frequency;
            scrapeTarget = level;
        }

        /// <summary>Main thread: the crunch layer's level (0..1; 30 ms attack, 200 ms release).</summary>
        public void SetCrunch(float level)
        {
            crunchTarget = level;
        }

        /// <summary>True while anything still sounds.</summary>
        public bool Busy
        {
            get
            {
                for (int i = 0; i < VoiceCount; i++) if (voices[i].active) return true;
                return scrapeLevel > 1e-5f || scrapeTarget > 0f || crunchLevel > 1e-5f || crunchTarget > 0f;
            }
        }

        private float Noise()
        {
            uint x = random;
            x ^= x << 13; x ^= x >> 17; x ^= x << 5;
            random = x;
            return (x & 0xFFFFFF) * (2f / 16777216f) - 1f;
        }

        private float Uniform(float lo, float hi) => lo + (Noise() * 0.5f + 0.5f) * (hi - lo);

        /// <summary>Audio thread: adds the crash sound to <paramref name="data"/> (interleaved).</summary>
        public void Render(float[] data, int channels)
        {
            Drain();
            float target = scrapeTarget;
            float crunchWanted = crunchTarget;
            bool anyVoice = false;
            for (int i = 0; i < VoiceCount; i++) anyVoice |= voices[i].active;
            bool crunching = crunchWanted > 0f || crunchLevel > 1e-5f;
            if (!crunching) crunchLevel = 0f;
            if (!anyVoice && !crunching && scrapeLevel < 1e-5f && target <= 0f) { scrapeLevel = 0f; return; }

            // The scrape's band follows the slip, eased once per block.
            float wanted = scrapeFrequency;
            if (Math.Abs(wanted - scrapeFreqNow) > scrapeFreqNow * 0.01f)
            {
                scrapeFreqNow += (wanted - scrapeFreqNow) * 0.3f;
                float z1 = scrapeBand.z1, z2 = scrapeBand.z2;
                scrapeBand.BandPass(rate, scrapeFreqNow, 2f);
                scrapeBand.z1 = z1; scrapeBand.z2 = z2;
            }
            float scrapeGain = (float)Math.Sqrt(2f * rate / (Pi * scrapeFreqNow));

            int frames = data.Length / Math.Max(1, channels);
            for (int n = 0; n < frames; n++)
            {
                float s = 0f;
                if (anyVoice)
                    for (int i = 0; i < VoiceCount; i++)
                    {
                        VoiceState v = voices[i];
                        if (!v.active) continue;
                        // The last 5 ms fade out, so a voice never stops on a step.
                        int left = v.length - v.t;
                        s += left < fade ? Next(v) * left * fadeScale : Next(v);
                        if (++v.t >= v.length) v.active = false;
                    }
                if (target > 0f || scrapeLevel > 1e-5f)
                {
                    scrapeLevel += (target - scrapeLevel) * (target > scrapeLevel ? attack : release);
                    float band = scrapeBand.Run(Noise()) * scrapeGain;
                    float stick = stickSlip.Run(Noise());
                    float am = 0.5f + 14f * stick;
                    if (am < 0f) am = 0f;
                    s += scrapeLevel * am * band * 0.55f;
                }
                if (crunching)
                {
                    crunchLevel += (crunchWanted - crunchLevel) * (crunchWanted > crunchLevel ? crunchAttack : crunchRelease);
                    // Crackles: onsets about 400 per second at full level, each a 2 ms decaying burst.
                    if ((Noise() * 0.5f + 0.5f) < 400f / rate * crunchLevel * 2f) crackle = 1f;
                    else crackle *= crackleDecay;
                    s += crunchLevel * (crunchBand.Run(Noise()) * crunchGain * 0.35f + crackleBand.Run(Noise()) * crackle * crackleGain * 0.6f);
                }
                // Soft limit above 0.6 so pile-ups do not clip hard.
                float a = s < 0f ? -s : s;
                if (a > 0.6f) s = (s < 0f ? -1f : 1f) * (0.6f + 0.4f * (float)Math.Tanh((a - 0.6f) / 0.4f));
                int k = n * channels;
                for (int c = 0; c < channels; c++) data[k + c] += s;
            }
        }

        private void Drain()
        {
            int w = written;
            if (w - read > RingSize) read = w - RingSize;
            while (read != w)
            {
                Cue cue = ring[read & (RingSize - 1)];
                read++;
                Start(cue.kind, cue.value);
            }
        }

        private VoiceState Allocate()
        {
            VoiceState oldest = voices[0];
            for (int i = 0; i < VoiceCount; i++)
            {
                if (!voices[i].active) return voices[i];
                if ((float)voices[i].t / Math.Max(1, voices[i].length) > (float)oldest.t / Math.Max(1, oldest.length)) oldest = voices[i];
            }
            return oldest;
        }

        private static float Clamp01(float x) => x < 0f ? 0f : x > 1f ? 1f : x;

        private void Start(int kind, float value)
        {
            VoiceState v = Allocate();
            v.active = true;
            v.kind = kind;
            v.t = 0;
            v.param = value;
            v.f1.Reset();
            v.f2.Reset();
            for (int i = 0; i < 3; i++) v.modes[i].Stop();
            for (int i = 0; i < GrainCount; i++) v.grains[i].length = 0;
            switch (kind)
            {
                case Thump:
                {
                    // Body modes at 58/83/121 Hz (+-8 %), decaying 9/13/18 per second, and a 4 ms click.
                    float a = (float)Math.Pow(Clamp01(value / 14f), 0.7) * 0.9f;
                    v.level = a;
                    v.modes[0].Start(rate, 58f * Uniform(0.92f, 1.08f), 9f, a * 0.62f);
                    v.modes[1].Start(rate, 83f * Uniform(0.92f, 1.08f), 13f, a * 0.36f);
                    v.modes[2].Start(rate, 121f * Uniform(0.92f, 1.08f), 18f, a * 0.24f);
                    v.f1.HighPass(rate, 800f, 0.707f);
                    v.length = (int)(0.8f * rate);
                    break;
                }
                case Crunch:
                {
                    // Grains for T = 0.12 + 0.03 dv s (at most 0.6), and the panel ringing at 410/1090/2270 Hz.
                    float dv = value;
                    v.decay = Math.Min(0.12f + 0.03f * dv, 0.6f);
                    v.level = (float)Math.Pow(Clamp01((dv - 2.5f) / 11f), 0.7) * 0.75f;
                    float ring = v.level * (0.35f + 0.65f * Clamp01((dv - 4f) / 10f));
                    v.modes[0].Start(rate, 410f * Uniform(0.96f, 1.04f), 7f, ring * 0.3f);
                    v.modes[1].Start(rate, 1090f * Uniform(0.96f, 1.04f), 12f, ring * 0.2f);
                    v.modes[2].Start(rate, 2270f * Uniform(0.96f, 1.04f), 20f, ring * 0.12f);
                    v.length = (int)(Math.Max(v.decay * 1.2f, 0.75f) * rate);
                    break;
                }
                case Plastic:
                {
                    // 15-25 ms of noise through a 1.2 kHz band-pass, Q 1.5.
                    v.level = Clamp01(value) * 0.6f * (float)Math.Sqrt(1.5f * rate / (Pi * 1200f));
                    v.f1.BandPass(rate, 1200f, 1.5f);
                    v.length = (int)(Uniform(0.015f, 0.025f) * rate);
                    break;
                }
                case GlassLaminated:
                {
                    // A 30 ms bright click, then a 120 ms creak (noise at 1.6 kHz in a jittered pulse train).
                    v.level = Clamp01(value) * 0.55f;
                    v.f1.HighPass(rate, 2500f, 0.707f);
                    v.f2.BandPass(rate, 1600f, 3f);
                    v.pulse = 0f;
                    v.length = (int)(0.17f * rate);
                    break;
                }
                case Snap:
                {
                    // A metal snap: a 3 ms high-passed click and two bright modes (1.9 and 3.4 kHz) dying in 60 ms.
                    float a = Clamp01(value) * 0.5f;
                    v.level = a;
                    v.modes[0].Start(rate, 1900f * Uniform(0.9f, 1.1f), 45f, a * 0.35f);
                    v.modes[1].Start(rate, 3400f * Uniform(0.9f, 1.1f), 70f, a * 0.25f);
                    v.f1.HighPass(rate, 3000f, 0.707f);
                    v.length = (int)(0.12f * rate);
                    break;
                }
                case GlassTempered:
                {
                    // 120-180 tinkles over 0.9 s, onsets thinning as exp(-t / 0.25 s).
                    v.level = Clamp01(value);
                    v.param = Uniform(120f, 180f) / (0.25f * (1f - (float)Math.Exp(-3.6f)));
                    for (int i = 0; i < TinkleCount; i++) v.tinkles[i].Stop();
                    v.nextTinkle = 0;
                    v.length = (int)(1.0f * rate);
                    break;
                }
            }
        }

        private float Next(VoiceState v)
        {
            float time = v.t / rate;
            switch (v.kind)
            {
                case Snap:
                {
                    float s = v.modes[0].Next() + v.modes[1].Next();
                    if (time < 0.003f) s += v.f1.Run(Noise()) * (1f - time / 0.003f) * v.level * 0.8f;
                    return s;
                }
                case Thump:
                {
                    float s = v.modes[0].Next() + v.modes[1].Next() + v.modes[2].Next();
                    if (time < 0.004f)
                    {
                        float x = time / 0.004f;
                        float window = 4f * x * (1f - x);
                        s += v.f1.Run(Noise()) * window * window * v.level * 0.35f;
                    }
                    return s;
                }
                case Crunch:
                {
                    float T = v.decay;
                    float env = (float)Math.Exp(-3f * time / T);
                    float s = v.modes[0].Next() + v.modes[1].Next() + v.modes[2].Next();
                    // Poisson onsets at 220 per second, thinning with the envelope.
                    if (time < T * 1.2f && (Noise() * 0.5f + 0.5f) < 220f / rate * env)
                        for (int i = 0; i < GrainCount; i++)
                        {
                            if (v.grains[i].length > 0) continue;
                            float f = Uniform(700f, 4800f), q = Uniform(5f, 9f);
                            v.grains[i].filter.Reset();
                            v.grains[i].filter.BandPass(rate, f, q);
                            v.grains[i].gain = (float)Math.Sqrt(q * rate / (Pi * f)) * Uniform(0.4f, 1f) * env * v.level * 0.55f;
                            v.grains[i].position = 0;
                            v.grains[i].length = (int)(Uniform(0.003f, 0.012f) * rate);
                            break;
                        }
                    for (int i = 0; i < GrainCount; i++)
                    {
                        if (v.grains[i].length <= 0) continue;
                        float x = (float)v.grains[i].position / v.grains[i].length;
                        float w = 4f * x * (1f - x);
                        s += v.grains[i].filter.Run(Noise()) * w * w * v.grains[i].gain;
                        if (++v.grains[i].position >= v.grains[i].length) v.grains[i].length = 0;
                    }
                    return s;
                }
                case Plastic:
                {
                    float x = (float)v.t / v.length;
                    float env = x < 0.05f ? x / 0.05f : (1f - x) * (1f - x) / 0.9025f;
                    return v.f1.Run(Noise()) * env * v.level;
                }
                case GlassLaminated:
                {
                    float s = 0f;
                    if (time < 0.03f)
                    {
                        float att = time < 0.0005f ? time / 0.0005f : 1f;
                        s += v.f1.Run(Noise()) * att * (float)Math.Exp(-time / 0.006f) * v.level;
                    }
                    if (time > 0.02f && time < 0.15f)
                    {
                        // Creak: pulses about 55 per second with jitter, each a 2 ms burst.
                        if ((Noise() * 0.5f + 0.5f) < 55f / rate) v.pulse = 1f;
                        v.pulse *= 0.9896f;   // about 2 ms at 48 kHz
                        float x = (time - 0.02f) / 0.13f;
                        float env = 4f * x * (1f - x);
                        s += v.f2.Run(Noise()) * v.pulse * env * v.level * 6f;
                    }
                    return s;
                }
                case GlassTempered:
                {
                    if (time < 0.9f && (Noise() * 0.5f + 0.5f) < v.param * (float)Math.Exp(-time / 0.25f) / rate)
                    {
                        int k = v.nextTinkle;
                        v.nextTinkle = (k + 1) % TinkleCount;
                        v.tinkles[k].Start(rate, Uniform(3000f, 9500f), Uniform(35f, 80f), v.level * Uniform(0.035f, 0.11f));
                    }
                    float s = 0f;
                    for (int i = 0; i < TinkleCount; i++) s += v.tinkles[i].Next();
                    return s;
                }
            }
            return 0f;
        }
    }
    // SYNTH END
}
