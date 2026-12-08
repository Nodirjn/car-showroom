using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// The Model 3's 15.4-inch centre screen, brought to life (build step 200, cars without a driver's cluster). The
/// screen face is found by casting from the driver's eye toward the middle of the dashboard; a world-space canvas
/// the size of the real screen is laid 3 mm in front of it, over the model's painted "Charging Complete" picture.
/// Left: the speed, P R N D with the current one lit, the lights and parking brake tell-tales and a top view of the
/// car. Right: a map of the district's streets, drawn once, that follows the car with an arrow for its heading.
/// Dark theme at night. Text changes only when its value does; the map moves only when the car does.
/// </summary>
public sealed class TestDriveCenterScreen : MonoBehaviour
{
    private const float ScreenWidth = 0.332f, ScreenHeight = 0.207f;   // 15.4 in, 16:10
    private const int CanvasWidth = 1280, CanvasHeight = 800;
    private const int MapTexWidth = 1024, MapTexHeight = 512;
    private const float MetresPerTexel = 1.5f;
    private const float MapViewMetres = 220f;                           // across the visible map
    private static readonly Rect MapRect = new Rect(440f, 12f, 828f, 776f);

    private static Texture2D mapTexture;
    private static Vector2 mapOrigin;                                  // world x, z of texel (0, 0)
    private static Texture2D sheet;
    private static Sprite arrowSprite, carSprite, lampSprite;

    private TestDriveVehicle vehicle;
    private TestDriveDayNight world;
    private Image backing, divider, carOutline, lampIcon;
    private RawImage map;
    private RectTransform arrow;
    private TextMeshProUGUI speed, unit, parkBrake;
    private readonly TextMeshProUGUI[] letters = new TextMeshProUGUI[4];
    private int lastSpeed = -1, lastSelector = -1, lastTheme = -1;
    private int lastLights = -1, lastBrake = -1;
    private Vector3 lastMapPosition = new Vector3(float.MaxValue, 0f, 0f);
    private float lastHeading = float.NaN;                            // NaN: the arrow is not turned yet
    private float nextThemeCheck;

    /// <summary>Car-space centre of the screen face, and its normal toward the driver (zero when not found).</summary>
    public Vector3 Centre { get; private set; }
    public Vector3 Normal { get; private set; }

    // ------------------------------------------------------------------ build step

    public static void Attach(TestDriveCarBuildInfo info)
    {
        TestDriveVehicle vehicle = info.Vehicle;
        if (vehicle == null || vehicle.Profile == null || vehicle.Profile.HasDriverCluster || vehicle.EyeAnchor == null) return;
        Vector3 point, normal;
        float width, height, chin;
        if (!FindScreen(info, out point, out normal, out width, out height, out chin))
        {
            Debug.Log("[Test Drive] " + vehicle.Profile.DisplayName + ": no centre screen surface found.");
            return;
        }
        var holder = new GameObject("Centre Screen Display").transform;
        holder.SetParent(info.Root, false);
        holder.localPosition = point + normal * 0.003f;
        holder.localRotation = Quaternion.LookRotation(-normal, Vector3.up);
        TestDriveCenterScreen screen = holder.gameObject.AddComponent<TestDriveCenterScreen>();
        screen.vehicle = vehicle;
        screen.Centre = point;
        screen.Normal = normal;
        float metresPerPixel = Mathf.Min(width / CanvasWidth, height / CanvasHeight);
        screen.Build(holder, metresPerPixel, chin / metresPerPixel);
        // At night the cabin fill light becomes the screen's glow, just in front of it.
        vehicle.CabinScreenPosition = point + normal * 0.06f;
        Debug.Log("[Test Drive] " + vehicle.Profile.DisplayName + ": centre screen at " + point.ToString("F3") + ", facing " +
                  normal.ToString("F2") + ", " + (width * 100f).ToString("F1") + " x " + (height * 100f).ToString("F1") + " cm (" + (chin * 100f).ToString("F1") + " cm of face below it).");
    }

    // ------------------------------------------------------------------ finding the screen

    private struct MeshCache
    {
        public MeshRenderer renderer;
        public Vector3[] vertices;   // car space
        public int[] triangles;      // all triangle submeshes
    }

    private struct Hit
    {
        public float distance;
        public Vector3 normal;
        public int mesh, triangle;
    }

    /// <summary>
    /// Casts from the eye toward car-local (0, eye.y - 0.28, eye.z + 0.62) and takes the first surface that stands
    /// upright (|n.y| &lt; 0.5), faces the driver and lies within 15 cm of the car's centre line. The face's own
    /// coplanar triangles then give its centre and size, when they look like a screen.
    /// </summary>
    private static bool FindScreen(TestDriveCarBuildInfo info, out Vector3 point, out Vector3 normal, out float width, out float height,
        out float chin)
    {
        point = normal = Vector3.zero;
        width = ScreenWidth;
        height = ScreenHeight;
        chin = 0f;
        TestDriveVehicle vehicle = info.Vehicle;
        Vector3 eye = vehicle.EyeAnchor.localPosition;
        Vector3 target = new Vector3(0f, eye.y - 0.28f, eye.z + 0.62f);
        Vector3 direction = (target - eye).normalized;
        var ray = new Ray(eye, direction);
        Matrix4x4 rootFromWorld = info.Root.worldToLocalMatrix;

        var meshes = new List<MeshCache>();
        List<MeshRenderer> renderers = info.BodyRenderers;
        if (renderers == null) return false;
        for (int r = 0; r < renderers.Count; r++)
        {
            MeshRenderer renderer = renderers[r];
            if (renderer == null || (vehicle.SteeringPivot != null && renderer.transform.IsChildOf(vehicle.SteeringPivot))) continue;
            MeshFilter filter = renderer.GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null || !filter.sharedMesh.isReadable) continue;
            Matrix4x4 toCar = rootFromWorld * renderer.transform.localToWorldMatrix;
            Bounds box = TestDriveWheelRig.CarBox(toCar, filter.sharedMesh.bounds);
            box.Expand(0.02f);
            float enter;
            if (!box.IntersectRay(ray, out enter) || enter > 1.6f) continue;
            Mesh mesh = filter.sharedMesh;
            Vector3[] vertices = mesh.vertices;
            for (int v = 0; v < vertices.Length; v++) vertices[v] = toCar.MultiplyPoint3x4(vertices[v]);
            var triangles = new List<int>();
            for (int s = 0; s < mesh.subMeshCount; s++)
                if (mesh.GetTopology(s) == MeshTopology.Triangles) triangles.AddRange(mesh.GetTriangles(s));
            meshes.Add(new MeshCache { renderer = renderer, vertices = vertices, triangles = triangles.ToArray() });
        }

        var hits = new List<Hit>();
        for (int m = 0; m < meshes.Count; m++) CollectHits(meshes[m], m, ray, 1.6f, hits);
        hits.Sort((a, b) => a.distance.CompareTo(b.distance));
        for (int i = 0; i < hits.Count; i++)
        {
            Hit h = hits[i];
            if (h.distance < 0.05f) continue;
            Vector3 n = Vector3.Dot(h.normal, direction) > 0f ? -h.normal : h.normal;   // toward the eye
            Vector3 p = eye + direction * h.distance;
            if (Mathf.Abs(n.y) >= 0.5f || -Vector3.Dot(n, direction) < 0.3f || Mathf.Abs(p.x) >= 0.15f) continue;
            point = p;
            normal = n;
            Refine(meshes[h.mesh], p, n, ref point, ref width, ref height, ref chin);
            return true;
        }
        return false;
    }

    private static void CollectHits(MeshCache cache, int index, Ray ray, float maxDistance, List<Hit> hits)
    {
        Vector3[] v = cache.vertices;
        int[] t = cache.triangles;
        Vector3 o = ray.origin, d = ray.direction;
        for (int i = 0; i + 2 < t.Length; i += 3)
        {
            Vector3 a = v[t[i]], b = v[t[i + 1]], c = v[t[i + 2]];
            Vector3 e1 = b - a, e2 = c - a;
            Vector3 p = Vector3.Cross(d, e2);
            float det = Vector3.Dot(e1, p);
            if (det > -1e-9f && det < 1e-9f) continue;
            float inv = 1f / det;
            Vector3 q = o - a;
            float u = Vector3.Dot(q, p) * inv;
            if (u < 0f || u > 1f) continue;
            Vector3 r = Vector3.Cross(q, e1);
            float w = Vector3.Dot(d, r) * inv;
            if (w < 0f || u + w > 1f) continue;
            float distance = Vector3.Dot(e2, r) * inv;
            if (distance <= 0f || distance > maxDistance) continue;
            hits.Add(new Hit { distance = distance, normal = Vector3.Cross(e1, e2).normalized, mesh = index, triangle = i });
        }
    }

    /// <summary>The coplanar triangles around the hit (within 8 mm of its plane, parallel, within 30 cm): their
    /// extent in the plane gives the screen's centre and size when it is screen-like.</summary>
    private static void Refine(MeshCache cache, Vector3 hit, Vector3 n, ref Vector3 centre, ref float width, ref float height,
        ref float chin)
    {
        Vector3 across = Vector3.Cross(Vector3.up, -n);
        if (across.sqrMagnitude < 1e-6f) return;
        across.Normalize();
        Vector3 up = Vector3.Cross(-n, across).normalized;
        float minA = float.MaxValue, maxA = float.MinValue, minB = float.MaxValue, maxB = float.MinValue;
        int found = 0;
        Vector3[] v = cache.vertices;
        int[] t = cache.triangles;
        for (int i = 0; i + 2 < t.Length; i += 3)
        {
            Vector3 a = v[t[i]], b = v[t[i + 1]], c = v[t[i + 2]];
            Vector3 fn = Vector3.Cross(b - a, c - a);
            if (fn.sqrMagnitude < 1e-12f || Mathf.Abs(Vector3.Dot(fn.normalized, n)) < 0.97f) continue;
            if (Mathf.Abs(Vector3.Dot(a - hit, n)) > 0.008f || Mathf.Abs(Vector3.Dot(b - hit, n)) > 0.008f ||
                Mathf.Abs(Vector3.Dot(c - hit, n)) > 0.008f) continue;
            if ((a - hit).sqrMagnitude > 0.09f && (b - hit).sqrMagnitude > 0.09f && (c - hit).sqrMagnitude > 0.09f) continue;
            for (int k = 0; k < 3; k++)
            {
                Vector3 p = k == 0 ? a : k == 1 ? b : c;
                float x = Vector3.Dot(p - hit, across), y = Vector3.Dot(p - hit, up);
                minA = Mathf.Min(minA, x); maxA = Mathf.Max(maxA, x);
                minB = Mathf.Min(minB, y); maxB = Mathf.Max(maxB, y);
            }
            found++;
        }
        if (found == 0) return;
        float w = maxA - minA, h = maxB - minB;
        if (w < 0.24f || w > 0.42f || h < 0.13f || h > 0.28f) return;
        // A 16:10 display. The flat face can run on below it (the Model 3's housing chin is coplanar with the glass:
        // 33.2 x 26.0 cm), so the display keeps to the face's top edge.
        float display = Mathf.Min(h, w / 1.6f);
        centre = hit + across * ((minA + maxA) * 0.5f) + up * (maxB - display * 0.5f);
        width = w;
        height = display;
        chin = h - display;
    }

    // ------------------------------------------------------------------ content

    /// <param name="chinPixels">How far the flat face runs on below the display, in canvas pixels: covered in black
    /// like a bezel, so none of the model's painted picture shows.</param>
    private void Build(Transform holder, float metresPerPixel, float chinPixels)
    {
        EnsureSheet();
        EnsureMap();
        RectTransform canvas = TestDriveUi.WorldCanvas("Centre Screen Canvas", holder, new Vector2(CanvasWidth, CanvasHeight),
            metresPerPixel, false, 10);
        canvas.localRotation = Quaternion.identity;

        if (chinPixels > 2f)
        {
            Image bezel = TestDriveUi.Rounded(canvas, "Bezel", 24, Color.black);
            TestDriveUi.Place(bezel.rectTransform, 0f, 0f, CanvasWidth, CanvasHeight + chinPixels);
        }
        backing = TestDriveUi.Rounded(canvas, "Screen", 24, Color.black);
        CarExplorerHudStyle.Stretch(backing.rectTransform);
        divider = TestDriveUi.Rounded(canvas, "Divider", 2, Color.gray);
        TestDriveUi.Place(divider.rectTransform, 428f, 40f, 3f, 720f);

        // Map, and the car's arrow at its middle.
        var mapObject = new GameObject("Map", typeof(RectTransform)) { layer = CarExplorerHudStyle.UiLayer };
        mapObject.transform.SetParent(canvas, false);
        map = mapObject.AddComponent<RawImage>();
        map.texture = mapTexture;
        map.raycastTarget = false;
        TestDriveUi.Place(map.rectTransform, MapRect.x, MapRect.y, MapRect.width, MapRect.height);
        Image arrowImage = CarExplorerHudStyle.Image("Car Arrow", canvas, arrowSprite, new Color(0.2f, 0.55f, 1f, 1f));
        arrow = arrowImage.rectTransform;
        arrow.anchorMin = arrow.anchorMax = new Vector2(0f, 1f);
        arrow.pivot = new Vector2(0.5f, 0.5f);
        arrow.anchoredPosition = new Vector2(MapRect.x + MapRect.width * 0.5f, -(MapRect.y + MapRect.height * 0.5f));
        arrow.sizeDelta = new Vector2(64f, 64f);

        // Car status.
        carOutline = CarExplorerHudStyle.Image("Car", canvas, carSprite, Color.white);
        TestDriveUi.Place(carOutline.rectTransform, 150f, 420f, 130f, 260f);
        lampIcon = CarExplorerHudStyle.Image("Lights", canvas, lampSprite, TestDriveUi.HudGreen);
        TestDriveUi.Place(lampIcon.rectTransform, 40f, 318f, 60f, 60f);

        string[] names = { "P", "R", "N", "D" };
        for (int i = 0; i < 4; i++)
        {
            letters[i] = TestDriveUi.Label(canvas, "Selector " + names[i], names[i], 46f, Color.gray, TextAlignmentOptions.Center, FontStyles.Bold);
            TestDriveUi.Place(letters[i].rectTransform, 30f + i * 50f, 26f, 50f, 60f);
        }
        speed = TestDriveUi.Label(canvas, "Speed", "0", 176f, Color.white, TextAlignmentOptions.Left, FontStyles.Bold);
        TestDriveUi.Place(speed.rectTransform, 30f, 84f, 380f, 180f);
        unit = TestDriveUi.Label(canvas, "Unit", "km/h", 36f, Color.gray, TextAlignmentOptions.Left);
        TestDriveUi.Place(unit.rectTransform, 38f, 260f, 200f, 44f);
        parkBrake = TestDriveUi.Label(canvas, "Parking Brake", "(P)", 44f, TestDriveUi.HudRed, TextAlignmentOptions.Left, FontStyles.Bold);
        TestDriveUi.Place(parkBrake.rectTransform, 124f, 320f, 120f, 56f);
    }

    private void Start()
    {
        world = FindAnyObjectByType<TestDriveDayNight>();
    }

    private void LateUpdate()
    {
        if (vehicle == null || speed == null) return;

        if (Time.time >= nextThemeCheck)
        {
            nextThemeCheck = Time.time + 0.5f;
            int theme = world != null && world.Daylight < 0.3f ? 1 : 0;
            if (theme != lastTheme)
            {
                lastTheme = theme;
                ApplyTheme(theme == 1);
            }
        }

        int selector = (int)vehicle.CurrentSelector;
        if (selector != lastSelector)
        {
            lastSelector = selector;
            ColourSelector();
        }
        int kmh = Mathf.RoundToInt(vehicle.SpeedKmh);
        if (kmh != lastSpeed)
        {
            lastSpeed = kmh;
            speed.SetText("{0}", kmh);
        }
        int lights = vehicle.LightsOn ? 1 : 0;
        if (lights != lastLights)
        {
            lastLights = lights;
            lampIcon.enabled = lights == 1;
        }
        int brake = vehicle.Handbrake && vehicle.CurrentSelector != TestDriveVehicle.Selector.P ? 1 : 0;
        if (brake != lastBrake)
        {
            lastBrake = brake;
            parkBrake.enabled = brake == 1;
        }

        // The map follows the car (north up), the arrow turns with it.
        Vector3 position = vehicle.transform.position;
        Vector3 forward = vehicle.transform.forward;
        float heading = Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
        if ((position - lastMapPosition).sqrMagnitude > 0.09f)
        {
            lastMapPosition = position;
            float viewW = MapViewMetres, viewH = MapViewMetres * MapRect.height / MapRect.width;
            float uw = viewW / (MapTexWidth * MetresPerTexel), vh = viewH / (MapTexHeight * MetresPerTexel);
            float u = (position.x - mapOrigin.x) / (MapTexWidth * MetresPerTexel);
            float v = (position.z - mapOrigin.y) / (MapTexHeight * MetresPerTexel);
            map.uvRect = new Rect(u - uw * 0.5f, v - vh * 0.5f, uw, vh);
        }
        if (float.IsNaN(lastHeading) || Mathf.Abs(Mathf.DeltaAngle(heading, lastHeading)) > 1f)
        {
            lastHeading = heading;
            arrow.localRotation = Quaternion.Euler(0f, 0f, -heading);
        }
    }

    private void ApplyTheme(bool dark)
    {
        Color text = dark ? new Color(0.93f, 0.95f, 0.97f) : new Color(0.1f, 0.11f, 0.13f);
        backing.color = dark ? new Color(0.035f, 0.04f, 0.047f, 1f) : new Color(0.93f, 0.94f, 0.95f, 1f);
        divider.color = dark ? new Color(1f, 1f, 1f, 0.08f) : new Color(0f, 0f, 0f, 0.08f);
        map.color = dark ? new Color(0.34f, 0.36f, 0.4f, 1f) : Color.white;
        carOutline.color = dark ? new Color(0.62f, 0.66f, 0.72f, 1f) : new Color(0.42f, 0.45f, 0.5f, 1f);
        speed.color = text;
        unit.color = dark ? new Color(0.6f, 0.64f, 0.7f) : new Color(0.38f, 0.4f, 0.44f);
        lastSelector = -1;
        ColourSelector();
    }

    private void ColourSelector()
    {
        bool dark = lastTheme == 1;
        Color on = dark ? new Color(0.95f, 0.97f, 1f) : new Color(0.08f, 0.09f, 0.1f);
        Color off = dark ? new Color(1f, 1f, 1f, 0.3f) : new Color(0f, 0f, 0f, 0.38f);
        int current = (int)vehicle.CurrentSelector;
        for (int i = 0; i < 4; i++) letters[i].color = i == current ? on : off;
    }

    // ------------------------------------------------------------------ textures (made once)

    /// <summary>The district's streets, dark on grey, 1 texel = 1.5 m, centred on the streets' extent.</summary>
    private static void EnsureMap()
    {
        if (mapTexture != null) return;
        List<TestDriveCity.Street> streets = TestDriveCity.Streets;
        float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
        for (int i = 0; i < streets.Count; i++)
        {
            TestDriveCity.Street s = streets[i];
            float a = Mathf.Min(s.from, s.to), b = Mathf.Max(s.from, s.to);
            if (s.eastWest) { minX = Mathf.Min(minX, a); maxX = Mathf.Max(maxX, b); minZ = Mathf.Min(minZ, s.centre); maxZ = Mathf.Max(maxZ, s.centre); }
            else { minZ = Mathf.Min(minZ, a); maxZ = Mathf.Max(maxZ, b); minX = Mathf.Min(minX, s.centre); maxX = Mathf.Max(maxX, s.centre); }
        }
        if (streets.Count == 0) { minX = maxX = minZ = maxZ = 0f; }
        float spanX = MapTexWidth * MetresPerTexel, spanZ = MapTexHeight * MetresPerTexel;
        mapOrigin = new Vector2((minX + maxX) * 0.5f - spanX * 0.5f, (minZ + maxZ) * 0.5f - spanZ * 0.5f);

        var ground = new Color32(160, 164, 170, 255);
        var block = new Color32(178, 182, 188, 255);
        var road = new Color32(72, 76, 84, 255);
        var pixels = new Color32[MapTexWidth * MapTexHeight];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = ground;
        // Pavements a shade lighter, then the carriageways over them.
        for (int pass = 0; pass < 2; pass++)
        {
            float half = pass == 0 ? 11f : 6f;
            Color32 colour = pass == 0 ? block : road;
            for (int i = 0; i < streets.Count; i++)
            {
                TestDriveCity.Street s = streets[i];
                float a = Mathf.Min(s.from, s.to) - half * 0.5f, b = Mathf.Max(s.from, s.to) + half * 0.5f;
                if (s.eastWest) FillRect(pixels, a, s.centre - half, b, s.centre + half, colour);
                else FillRect(pixels, s.centre - half, a, s.centre + half, b, colour);
            }
        }
        mapTexture = new Texture2D(MapTexWidth, MapTexHeight, TextureFormat.RGBA32, false)
        {
            name = "Test Drive Centre Screen Map",
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
            anisoLevel = 2
        };
        mapTexture.SetPixels32(pixels);
        mapTexture.Apply(false, true);
    }

    private static void FillRect(Color32[] pixels, float x0, float z0, float x1, float z1, Color32 colour)
    {
        int ix0 = Mathf.Clamp(Mathf.FloorToInt((x0 - mapOrigin.x) / MetresPerTexel), 0, MapTexWidth - 1);
        int ix1 = Mathf.Clamp(Mathf.CeilToInt((x1 - mapOrigin.x) / MetresPerTexel), 0, MapTexWidth - 1);
        int iz0 = Mathf.Clamp(Mathf.FloorToInt((z0 - mapOrigin.y) / MetresPerTexel), 0, MapTexHeight - 1);
        int iz1 = Mathf.Clamp(Mathf.CeilToInt((z1 - mapOrigin.y) / MetresPerTexel), 0, MapTexHeight - 1);
        for (int z = iz0; z <= iz1; z++)
        for (int x = ix0; x <= ix1; x++)
            pixels[z * MapTexWidth + x] = colour;
    }

    private delegate bool Shape(float x, float y);

    /// <summary>One small sheet for the arrow, the car's top view and the headlight tell-tale, so they batch.</summary>
    private static void EnsureSheet()
    {
        if (sheet != null) return;
        const int w = 128, h = 192;
        var pixels = new Color32[w * h];
        // Arrow (0..64, 0..64): a navigation chevron pointing up.
        Draw(pixels, w, 0, 0, 64, 64, (x, y) =>
            InTriangle(x, y, 32f, 60f, 8f, 6f, 32f, 20f) || InTriangle(x, y, 32f, 60f, 32f, 20f, 56f, 6f));
        // Headlight (64..128, 0..64): a lamp with three beams to its left.
        Draw(pixels, w, 64, 0, 64, 64, (x, y) =>
        {
            bool lamp = (x >= 34f && x <= 40f && y >= 14f && y <= 50f) ||
                        (x >= 40f && (x - 40f) * (x - 40f) + (y - 32f) * (y - 32f) <= 18f * 18f);
            bool beam = x >= 6f && x <= 28f && (Mathf.Abs(y - 20f) < 2.6f || Mathf.Abs(y - 32f) < 2.6f || Mathf.Abs(y - 44f) < 2.6f);
            return lamp || beam;
        });
        // Car from above (0..64, 64..192): a rounded body outline with the windscreen and rear window.
        Draw(pixels, w, 0, 64, 64, 128, (x, y) =>
        {
            float body = RoundedBox(x - 32f, y - 64f, 26f, 60f, 14f);
            bool outline = body <= 0f && body > -4.5f;
            bool screen = RoundedBox(x - 32f, y - 88f, 18f, 9f, 5f) <= 0f;
            bool rear = RoundedBox(x - 32f, y - 34f, 17f, 6f, 4f) <= 0f;
            return outline || screen || rear;
        });
        sheet = new Texture2D(w, h, TextureFormat.RGBA32, false)
        {
            name = "Test Drive Centre Screen Icons",
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear
        };
        sheet.SetPixels32(pixels);
        sheet.Apply(false, true);
        arrowSprite = Sprite.Create(sheet, new Rect(0f, 0f, 64f, 64f), new Vector2(0.5f, 0.5f), 100f);
        lampSprite = Sprite.Create(sheet, new Rect(64f, 0f, 64f, 64f), new Vector2(0.5f, 0.5f), 100f);
        carSprite = Sprite.Create(sheet, new Rect(0f, 64f, 64f, 128f), new Vector2(0.5f, 0.5f), 100f);
    }

    /// <summary>White with 4x4 supersampled coverage as alpha.</summary>
    private static void Draw(Color32[] pixels, int stride, int x0, int y0, int width, int height, Shape inside)
    {
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int covered = 0;
            for (int sy = 0; sy < 4; sy++)
            for (int sx = 0; sx < 4; sx++)
                if (inside(x + (sx + 0.5f) / 4f, y + (sy + 0.5f) / 4f)) covered++;
            pixels[(y0 + y) * stride + x0 + x] = new Color32(255, 255, 255, (byte)(covered * 255 / 16));
        }
    }

    private static bool InTriangle(float px, float py, float ax, float ay, float bx, float by, float cx, float cy)
    {
        float d1 = (px - bx) * (ay - by) - (ax - bx) * (py - by);
        float d2 = (px - cx) * (by - cy) - (bx - cx) * (py - cy);
        float d3 = (px - ax) * (cy - ay) - (cx - ax) * (py - ay);
        bool negative = d1 < 0f || d2 < 0f || d3 < 0f, positive = d1 > 0f || d2 > 0f || d3 > 0f;
        return !(negative && positive);
    }

    /// <summary>Signed distance to a rounded box of half size (hx, hy) and corner radius r.</summary>
    private static float RoundedBox(float x, float y, float hx, float hy, float r)
    {
        float qx = Mathf.Abs(x) - hx + r, qy = Mathf.Abs(y) - hy + r;
        float outside = new Vector2(Mathf.Max(qx, 0f), Mathf.Max(qy, 0f)).magnitude;
        return outside + Mathf.Min(Mathf.Max(qx, qy), 0f) - r;
    }
}
