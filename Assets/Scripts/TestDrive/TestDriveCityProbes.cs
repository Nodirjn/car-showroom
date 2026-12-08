using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Local reflections for the city on a PC: box-projected realtime reflection probes along the streets
/// (<see cref="TestDriveCity.Streets"/>) every 60 m and one per junction, 48 at most (the avenue first, then Ocean Drive,
/// the south street, the junctions and the rest). Each is 128 px HDR, refreshed by script and time-sliced face by face;
/// its box is 60 m along the street, 26 m across and 30 m tall from the ground, captured from 2 m up; blend distance 4,
/// importance 1 (above the city-wide sky probe, below the showroom's). Windows and paint then reflect the buildings
/// opposite instead of the open sky.
/// Rendering: each probe once at the start, nearest first, at most one probe in flight (so never more than one rendered
/// per frame). The car must not capture itself: when the visitor's car is within 25 m of a probe's capture point, the
/// point slides along the street inside the probe's own box (box projection keeps the parallax right) to stay 25 m
/// away; when no such point exists the probe waits until the car has moved on. No probe box reaches into the showroom
/// pavilion (its own probes light it).
/// A probe is rendered again when the daylight has moved by more than 0.08 since its last render or the lanterns
/// switched. Until its first render a probe's box is empty, so an unrendered probe never shows black.
/// Made by <see cref="TestDriveDayNight"/> with the drive (not on the Quest), destroyed with it.
/// </summary>
public sealed class TestDriveCityProbes : MonoBehaviour
{
    public const int MaxProbes = 48, Resolution = 128;
    private const float Spacing = 60f, Height = 2f, CarClearance = 25f, DaylightStep = 0.08f;
    private static readonly Vector3 TinyBox = new Vector3(0.001f, 0.001f, 0.001f);

    private sealed class Probe
    {
        public ReflectionProbe probe;
        public Vector3 position, size;   // the box's centre (2 m up) and size
        public Vector3 axis;              // along the street
        public float daylight = -1f;
        public bool lamps;
        public bool rendered;
    }

    private readonly List<Probe> probes = new List<Probe>();
    private Probe inFlight;
    private int renderId = -1;
    private float daylight = 1f;
    private bool lampsOn;
    private Transform car;
    private float nextCarLookup;

    /// <summary>Probes made, and renders done so far (for checks).</summary>
    public int Count => probes.Count;
    public int Renders { get; private set; }
    public int RenderedOnce { get; private set; }

    public static TestDriveCityProbes Create(Transform parent, Bounds pavilion)
    {
        var go = new GameObject("Test Drive City Probes");
        go.transform.SetParent(parent, false);
        var p = go.AddComponent<TestDriveCityProbes>();
        p.pavilion = pavilion;
        p.Build();
        return p;
    }

    private Bounds pavilion;

    /// <summary>The time of day the probes follow.</summary>
    public void Track(float day, bool lamps)
    {
        daylight = day;
        lampsOn = lamps;
    }

    private void Build()
    {
        var points = new List<Vector3>();
        var sizes = new List<Vector3>();
        int skipped = 0;
        // The avenue (z 60), Ocean Drive (z -118), the south street (z -47), then the junctions and the other streets.
        AddStreets(points, sizes, s => s.eastWest && Mathf.Abs(s.centre - 60f) < 1f);
        AddStreets(points, sizes, s => s.eastWest && Mathf.Abs(s.centre + 118f) < 1f);
        AddStreets(points, sizes, s => s.eastWest && Mathf.Abs(s.centre + 47f) < 1f);
        foreach (Vector2 j in TestDriveCity.Junctions) Add(points, sizes, new Vector3(j.x, Height, j.y), new Vector3(30f, 30f, 30f));
        AddStreets(points, sizes, s => !(s.eastWest && (Mathf.Abs(s.centre - 60f) < 1f || Mathf.Abs(s.centre + 118f) < 1f || Mathf.Abs(s.centre + 47f) < 1f)));
        for (int i = 0; i < points.Count && probes.Count < MaxProbes; i++)
        {
            var box = new Bounds(new Vector3(points[i].x, sizes[i].y * 0.5f, points[i].z), sizes[i]);
            if (box.Intersects(pavilion)) { skipped++; continue; }
            var go = new GameObject("City Probe " + probes.Count);
            go.transform.SetParent(transform, false);
            go.transform.position = points[i];
            var rp = go.AddComponent<ReflectionProbe>();
            rp.mode = ReflectionProbeMode.Realtime;
            rp.refreshMode = ReflectionProbeRefreshMode.ViaScripting;
            rp.timeSlicingMode = ReflectionProbeTimeSlicingMode.IndividualFaces;
            rp.resolution = Resolution;
            rp.hdr = true;
            rp.boxProjection = true;
            rp.blendDistance = 4f;
            rp.importance = 1;
            rp.nearClipPlane = 0.3f;
            rp.farClipPlane = 600f;
            rp.shadowDistance = 0f;
            rp.clearFlags = ReflectionProbeClearFlags.Skybox;
            rp.cullingMask = ~(1 << TestDriveStreetLights.StreakLayer);   // no wet streaks laid out for the probe's viewpoint
            rp.size = TinyBox;
            rp.center = Vector3.zero;
            probes.Add(new Probe { probe = rp, position = points[i], size = sizes[i], axis = sizes[i].x >= sizes[i].z ? Vector3.right : Vector3.forward });
        }
        Debug.Log("[Test Drive] City probes: " + probes.Count + " realtime reflection probes (" + Resolution + " px, box projected), one rendered at a time" +
                  (skipped > 0 ? "; " + skipped + " left out at the showroom pavilion" : "") + ".");
    }

    private static void AddStreets(List<Vector3> points, List<Vector3> sizes, System.Predicate<TestDriveCity.Street> which)
    {
        foreach (TestDriveCity.Street s in TestDriveCity.Streets)
        {
            if (!which(s)) continue;
            float length = s.to - s.from;
            int n = Mathf.Max(1, Mathf.RoundToInt(length / Spacing));
            float step = length / n;
            for (int i = 0; i < n; i++)
            {
                float along = s.from + step * (i + 0.5f);
                Vector3 p = s.eastWest ? new Vector3(along, Height, s.centre) : new Vector3(s.centre, Height, along);
                Vector3 size = s.eastWest ? new Vector3(step, 30f, 26f) : new Vector3(26f, 30f, step);
                Add(points, sizes, p, size);
            }
        }
    }

    private static void Add(List<Vector3> points, List<Vector3> sizes, Vector3 p, Vector3 size)
    {
        foreach (Vector3 q in points)
            if ((q - p).sqrMagnitude < 20f * 20f) return;
        points.Add(p);
        sizes.Add(size);
    }

    private void Update()
    {
        if (probes.Count == 0) return;
        if (inFlight != null)
        {
            if (inFlight.probe == null || !inFlight.probe.IsFinishedRendering(renderId)) return;
            if (!inFlight.rendered)
            {
                // First render done: its box goes live (its bottom on the ground, 2 m below the capture point).
                inFlight.rendered = true;
                inFlight.probe.size = inFlight.size;
                inFlight.probe.center = inFlight.position + new Vector3(0f, inFlight.size.y * 0.5f - Height, 0f) - inFlight.probe.transform.position;
                RenderedOnce++;
                if (RenderedOnce == probes.Count)
                    Debug.Log("[Test Drive] City probes: all " + probes.Count + " rendered once, " + Renders + " renders, " + Time.unscaledTime.ToString("0.0") + " s.");
            }
            inFlight = null;
        }
        Vector3 carAt = CarPosition();
        Camera eye = Camera.main;
        Vector3 view = eye != null ? eye.transform.position : carAt;
        Probe next = null;
        float best = float.MaxValue;
        for (int i = 0; i < probes.Count; i++)
        {
            Probe p = probes[i];
            if (p.probe == null) continue;
            bool due = !p.rendered || Mathf.Abs(p.daylight - daylight) > DaylightStep || p.lamps != lampsOn;
            if (!due) continue;
            if (!CapturePoint(p, carAt, out _)) continue;
            float distance = (p.position - view).sqrMagnitude;
            if (distance < best) { best = distance; next = p; }
        }
        if (next == null) return;
        next.daylight = daylight;
        next.lamps = lampsOn;
        // Capture from a point 25 m or more from the car; the box stays where it is.
        CapturePoint(next, carAt, out Vector3 at);
        next.probe.transform.position = at;
        if (next.rendered) next.probe.center = next.position + new Vector3(0f, next.size.y * 0.5f - Height, 0f) - at;
        renderId = next.probe.RenderProbe();
        inFlight = next;
        Renders++;
    }

    /// <summary>
    /// Where to capture a probe from: its box centre when the car is 25 m or more away, else the point along the street
    /// inside its box (3 m from the ends) farthest from the car, if that is 25 m away. False when there is none.
    /// </summary>
    private static bool CapturePoint(Probe p, Vector3 car, out Vector3 at)
    {
        at = p.position;
        if (Flat(at - car) >= CarClearance * CarClearance) return true;
        float half = Mathf.Max(0f, Vector3.Dot(p.size, p.axis) * 0.5f - 3f);
        Vector3 a = p.position + p.axis * half, b = p.position - p.axis * half;
        at = Flat(a - car) >= Flat(b - car) ? a : b;
        return Flat(at - car) >= CarClearance * CarClearance;
    }

    private static float Flat(Vector3 d) => d.x * d.x + d.z * d.z;

    /// <summary>The visitor's car: the active test-drive vehicle nearest the camera (looked up every 2 s).</summary>
    private Vector3 CarPosition()
    {
        if (Time.unscaledTime >= nextCarLookup || car == null || !car.gameObject.activeInHierarchy)
        {
            nextCarLookup = Time.unscaledTime + 2f;
            car = null;
            Camera eye = Camera.main;
            Vector3 view = eye != null ? eye.transform.position : Vector3.zero;
            float best = float.MaxValue;
            foreach (TestDriveVehicle v in FindObjectsByType<TestDriveVehicle>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                float d = (v.transform.position - view).sqrMagnitude;
                if (d < best) { best = d; car = v.transform; }
            }
            if (car == null && eye != null) car = eye.transform;
        }
        return car != null ? car.position : new Vector3(1e6f, 0f, 0f);
    }

    public void Restore()
    {
        foreach (Probe p in probes)
            if (p.probe != null) Destroy(p.probe.gameObject);
        probes.Clear();
        inFlight = null;
    }

    private void OnDestroy() => Restore();
}
