using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Technique 3, social proof on the street: while the visitor drives, the pedestrians near the car react to it. Four
/// times a second the people (walkers with TestDriveGait, standing and sitting TestDriveIdlePerson) within reach are
/// scored by proximity, the car's speed and the engine (throttle times revs); the best ones up to a budget (8 on the
/// Quest, 20 on the desktop) react through DarkPatternsAdmirer: heads turn and follow the car, some stop, some point,
/// some raise a phone and take a photo (a flash at night, a bright screen by day). Now and then an approving murmur or
/// a whistle. Each person who looked at the car is counted once per drive as an admirer for the debrief. Nothing
/// reacts in honest mode or outside the car. No allocation per frame: fixed arrays, the reacting people reuse their
/// component.
/// </summary>
[DefaultExecutionOrder(900)]
public sealed class DarkPatternsAdmirers : MonoBehaviour
{
    public static DarkPatternsAdmirers Instance { get; private set; }
    /// <summary>Where people look: the visitor's car (its middle, at waist height).</summary>
    public static Vector3 Target;
    public static bool Night;

    private const float ScanInterval = 0.25f;
    private const int MaxCandidates = 512;
    private readonly Component[] candidates = new Component[MaxCandidates];
    private readonly float[] scores = new float[MaxCandidates];
    private readonly List<DarkPatternsAdmirer> engaged = new List<DarkPatternsAdmirer>(32);
    private int budget;
    private float nextScan, nextSound;
    private TestDriveDayNight world;
    private readonly Light[] flashes = new Light[2];
    private readonly float[] flashStart = { -1f, -1f };
    private int nextFlash;
    private int soundsLogged;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        Instance = null;
        Target = Vector3.zero;
        Night = false;
    }

    /// <summary>The people reacting now.</summary>
    public int ReactingCount => engaged.Count;
    public int Budget => budget;

    private void Awake()
    {
        Instance = this;
        budget = DarkPatternsSession.Quest ? 8 : 20;
        for (int i = 0; i < flashes.Length; i++)
        {
            var go = new GameObject("Dark Patterns Photo Flash " + i);
            go.transform.SetParent(transform, false);
            Light l = go.AddComponent<Light>();
            l.type = LightType.Point;
            l.color = new Color(0.92f, 0.95f, 1f);
            l.range = 7f;
            l.intensity = 0f;
            l.shadows = LightShadows.None;
            l.enabled = false;
            flashes[i] = l;
        }
        TestDriveManager.DriveStarted += OnDriveStarted;
        TestDriveManager.DriveEnded += OnDriveEnded;
    }

    private void OnDestroy()
    {
        TestDriveManager.DriveStarted -= OnDriveStarted;
        TestDriveManager.DriveEnded -= OnDriveEnded;
        if (Instance == this) Instance = null;
    }

    private void OnDriveStarted(TestDriveVehicle car)
    {
        DarkPatternsSession.BeginDrive();
        if (world == null) world = FindAnyObjectByType<TestDriveDayNight>();
        DarkPatternsSession.Log("drive " + DarkPatternsSession.Drives + " started: social proof budget " + budget + " people" +
                                (DarkPatternsSession.HonestMode ? " (honest mode: off)" : ""));
    }

    private void OnDriveEnded()
    {
        ReleaseAll();
        DarkPatternsSession.Log("drive ended: " + DarkPatternsSession.Admirers + " pedestrians admired the car, " +
                                DarkPatternsSession.Photos + " photos");
    }

    private void Update()
    {
        UpdateFlashes();
        TestDriveManager manager = TestDriveManager.Instance;
        TestDriveVehicle car = null;
        bool active = manager != null && !DarkPatternsSession.HonestMode && manager.TryGetDrive(out car, out _, out _);
        if (!active)
        {
            if (engaged.Count > 0) ReleaseAll();
            return;
        }
        Target = car.transform.position + Vector3.up * 0.9f;
        Night = world != null && world.IsNight;
        if (Time.time >= nextScan)
        {
            nextScan = Time.time + ScanInterval;
            Scan(car);
            Murmurs();
        }
    }

    private void Scan(TestDriveVehicle car)
    {
        float kmh = car.SpeedKmh;
        float redline = car.Profile != null && car.Profile.RedlineRpm > 0f ? car.Profile.RedlineRpm : 7000f;
        float engine = car.EngineRunning ? Mathf.Clamp01(car.Throttle) * Mathf.Clamp01(car.Rpm / redline) : 0f;
        float activity = Mathf.Clamp01(0.22f + Mathf.Clamp01(kmh / 60f) * 0.5f + engine * 0.35f);
        float radius = Mathf.Clamp(16f + kmh * 0.3f + engine * 6f, 16f, 36f);
        Vector3 at = car.transform.position;
        int n = 0;
        List<TestDriveGait> walkers = TestDriveGait.All;
        for (int i = 0; i < walkers.Count && n < MaxCandidates; i++)
        {
            TestDriveGait g = walkers[i];
            if (g == null || g.Head == null) continue;
            float s = Score(g.Head.position, at, radius, activity);
            if (s <= 0f) continue;
            candidates[n] = g;
            scores[n++] = s;
        }
        List<TestDriveIdlePerson> idle = TestDriveIdlePerson.All;
        for (int i = 0; i < idle.Count && n < MaxCandidates; i++)
        {
            TestDriveIdlePerson p = idle[i];
            // Not the shop staff and desk workers behind the facades: they cannot see the car.
            if (p == null || p.Head == null || p.Indoors) continue;
            float s = Score(p.Head.position, at, radius, activity);
            if (s <= 0f) continue;
            candidates[n] = p;
            scores[n++] = s;
        }
        // The best ones up to the budget (partial selection, in place).
        int take = Mathf.Min(budget, n);
        for (int k = 0; k < take; k++)
        {
            int best = k;
            for (int j = k + 1; j < n; j++) if (scores[j] > scores[best]) best = j;
            if (best == k) continue;
            Component c = candidates[k]; candidates[k] = candidates[best]; candidates[best] = c;
            float f = scores[k]; scores[k] = scores[best]; scores[best] = f;
        }
        for (int i = 0; i < engaged.Count; i++) if (engaged[i] != null) engaged[i].Wanted = false;
        for (int k = 0; k < take; k++)
        {
            Component c = candidates[k];
            if (c == null) continue;
            if (!c.TryGetComponent(out DarkPatternsAdmirer admirer)) admirer = c.gameObject.AddComponent<DarkPatternsAdmirer>();
            if (!admirer.Bound)
            {
                bool ok = c is TestDriveGait gait ? admirer.Setup(gait) : admirer.Setup((TestDriveIdlePerson)c);
                if (!ok)
                {
                    Destroy(admirer);
                    continue;
                }
            }
            admirer.Engage(scores[k]);
            admirer.Wanted = true;
            if (!engaged.Contains(admirer)) engaged.Add(admirer);
        }
        for (int i = engaged.Count - 1; i >= 0; i--)
        {
            DarkPatternsAdmirer a = engaged[i];
            if (a == null) { engaged.RemoveAt(i); continue; }
            if (!a.Wanted) a.Disengage();
            if (!a.isActiveAndEnabled) engaged.RemoveAt(i);
        }
        for (int i = 0; i < n; i++) candidates[i] = null;
    }

    /// <summary>Proximity (full within 5 m, none at the radius) times the car's activity; 0 below a floor.</summary>
    private static float Score(Vector3 head, Vector3 car, float radius, float activity)
    {
        float dx = head.x - car.x, dz = head.z - car.z;
        float d2 = dx * dx + dz * dz;
        if (d2 > radius * radius || Mathf.Abs(head.y - car.y) > 6f) return 0f;
        float proximity = 1f - Mathf.SmoothStep(0f, 1f, (Mathf.Sqrt(d2) - 5f) / (radius - 5f));
        float s = proximity * activity;
        return s >= 0.12f ? s : 0f;
    }

    private void Murmurs()
    {
        if (Time.time < nextSound || engaged.Count == 0 || DarkPatternsFeedback.Instance == null) return;
        DarkPatternsAdmirer loudest = null;
        float best = 0.35f;
        for (int i = 0; i < engaged.Count; i++)
        {
            DarkPatternsAdmirer a = engaged[i];
            if (a != null && a.Wanted && a.Strength > best && a.Looking > 0.5f) { best = a.Strength; loudest = a; }
        }
        if (loudest == null) return;
        nextSound = Time.time + Random.Range(2.5f, 5f);
        bool whistle = Random.value < 0.25f;
        float volume = 0.35f + 0.6f * best;
        Vector3 p = loudest.HeadPosition;
        if (whistle) DarkPatternsFeedback.Instance.Whistle(p, volume);
        else DarkPatternsFeedback.Instance.Murmur(p, volume);
        if (soundsLogged++ < 6) DarkPatternsSession.Log((whistle ? "whistle" : "murmur") + " from " + loudest.name + ", volume " + volume.ToString("0.00"));
    }

    private void ReleaseAll()
    {
        for (int i = 0; i < engaged.Count; i++) if (engaged[i] != null) { engaged[i].Wanted = false; engaged[i].Disengage(); }
        engaged.Clear();
    }

    /// <summary>A phone's photo flash at night: a short bright point light at the phone.</summary>
    public void Flash(Vector3 at)
    {
        Light l = flashes[nextFlash];
        flashStart[nextFlash] = Time.time;
        nextFlash = (nextFlash + 1) % flashes.Length;
        l.transform.position = at;
        l.enabled = true;
    }

    private void UpdateFlashes()
    {
        for (int i = 0; i < flashes.Length; i++)
        {
            if (flashStart[i] < 0f) continue;
            float t = Time.time - flashStart[i];
            if (t > 0.18f)
            {
                flashStart[i] = -1f;
                flashes[i].intensity = 0f;
                flashes[i].enabled = false;
                continue;
            }
            flashes[i].intensity = 9f * (t < 0.03f ? t / 0.03f : Mathf.Exp(-(t - 0.03f) * 22f));
        }
    }
}
