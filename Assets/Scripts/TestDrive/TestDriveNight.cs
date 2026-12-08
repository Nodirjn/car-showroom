using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Night lighting of the cars while a test drive is on. Every car gets lens glare on its four lamps
/// (<c>Resources/TestDriveGlare.shader</c>: one instanced sprite mesh per car) that follows its state: head lamps at
/// night, tail lamps, brighter brake lamps, reversing lamps, broken and flickering lamps and hazard blinkers from its
/// <see cref="TestDriveLampState"/>. The test car's own lamps, headlights and rear light are <see cref="TestDriveLamps"/>;
/// its real cookie low beams light the road, so it carries no fake pool. Traffic cars add an additive pool of light
/// on the road shaped like the low beam's footprint, a faint beam through the air and, while braking, a red sheen
/// behind them; the GLB-based traffic models also light their own lamp meshes (<see cref="TestDriveLamps.AttachTraffic"/>).
/// On desktop the three nearest oncoming traffic cars within 60 m get a real cookie low beam, cross-faded with their
/// pool; on the headset no traffic car has a real light. Street lighting is <c>TestDriveStreetLights</c>'s.
/// It follows <see cref="TestDriveDayNight.Daylight"/>.
/// </summary>
public sealed class TestDriveNight : MonoBehaviour
{
    public static readonly Color TailColour = new Color(1f, 0.012f, 0.006f);
    private static readonly Color HazardColour = new Color(1f, 0.45f, 0.05f);

    private const int RealLightsDesktop = 3, NearBrakeCars = 12;
    private const float RealLightRange = 60f, RealLightIntensity = 5000f;

    private sealed class CarLights
    {
        public Transform car;
        public TestDriveVehicle vehicle;       // the test car: its own switch and pedals decide
        public TestDriveLamps lamps;           // lamp meshes (test car and GLB-based traffic)
        public ExteriorTrafficCarAgent agent;
        public TestDriveLampState state;
        public GameObject glow;                // glare, and for traffic the pool, beams and rear sheen
        public MeshRenderer glare, pool, beams, rearGlow;
        public Mesh poolMesh, beamMesh, rearMesh;  // traffic: runtime meshes owned by this CarLights (destroyed on release)
        public Light spot;                     // traffic: real low beam, only on the nearest few (desktop)
        public Color headColour;
        public MaterialPropertyBlock glareBlock, poolBlock, beamBlock, rearBlock;
        public readonly float[] gains = { 1f, 1f, 1f, 1f };
        public readonly Vector4[] glareColour = new Vector4[4];
        public bool glareSet;
        public float distance;
        public bool wantLight, near, braking;
        public float blend, lastPool = -1f, lastBeam = -1f, lastRear = -1f;
        public float speed, decel, lastTime, nextBrake;
        public Vector3 lastPosition;
    }

    private TestDriveDayNight world;
    private Material glareMaterial, poolMaterial, beamMaterial, rearMaterial;
    private Mesh glareMesh, beamCone;
    private readonly List<CarLights> cars = new List<CarLights>();
    private readonly List<CarLights> traffic = new List<CarLights>();
    private System.Comparison<CarLights> byDistance;
    private bool running, quest;
    private float level = -1f, nextSort;
    private Transform head;

    private static readonly int Col0 = Shader.PropertyToID("_Col0"), Col1 = Shader.PropertyToID("_Col1"),
        Col2 = Shader.PropertyToID("_Col2"), Col3 = Shader.PropertyToID("_Col3");
    private static readonly int Pos0 = Shader.PropertyToID("_Pos0"), Pos1 = Shader.PropertyToID("_Pos1"),
        Pos2 = Shader.PropertyToID("_Pos2"), Pos3 = Shader.PropertyToID("_Pos3");
    private static readonly int HideId = Shader.PropertyToID("_Hide"), ColorId = Shader.PropertyToID("_Color");

    public static TestDriveNight Create(Transform parent, TestDriveDayNight world)
    {
        var go = new GameObject("Test Drive Night Lights");
        go.transform.SetParent(parent, false);
        TestDriveNight night = go.AddComponent<TestDriveNight>();
        night.world = world;
        night.quest = TestDriveLamps.Quest;
        night.enabled = false;
        return night;
    }

    public void SetRunning(bool on, TestDriveVehicle testCar)
    {
        running = on;
        enabled = on;
        if (on)
        {
            if (!EnsureMaterials()) { enabled = false; return; }
            Collect(testCar);
            level = -1f;
            nextSort = 0f;
        }
        else
        {
            ApplyLevel(0f);
            ReleaseTraffic();
        }
    }

    public void SetHead(Transform viewer) => head = viewer;

    /// <summary>Applies at once what <see cref="Update"/> would apply for the current hour (the night level, the traffic
    /// lamps, pools, beams and glare, the nearest cars' real lights) on this frame: for the shader warm-up and tools.</summary>
    public void ApplyNow()
    {
        if (!running) return;
        nextSort = 0f;
        Update();
    }

    // ------------------------------------------------------------------ materials and meshes

    private bool EnsureMaterials()
    {
        if (glareMaterial != null) return true;
        Shader glow = Resources.Load<Shader>("TestDriveGlow");
        Shader glare = Resources.Load<Shader>("TestDriveGlare");
        if (glow == null || !glow.isSupported || glare == null || !glare.isSupported)
        {
            Debug.LogWarning("[Test Drive] Resources/TestDriveGlow.shader or TestDriveGlare.shader is missing; night glow is off (real lights still work).");
            return false;
        }
        glareMaterial = new Material(glare) { name = "Test Drive Glare", enableInstancing = true };
        poolMaterial = Glow(glow, TestDriveLampCookie.RoadPool(), Color.black, 0f, 1f);
        beamMaterial = Glow(glow, ConeTexture(16, 96), Color.black, 2f, 6f);
        rearMaterial = Glow(glow, TestDriveLampCookie.RearGlow(), Color.black, 0f, 0.5f);
        glareMesh = GlareMesh();
        beamCone = Cone(0.1f, 1.5f, 11f, 14);
        byDistance = (a, b) => a.distance.CompareTo(b.distance);
        return true;
    }

    private static Material Glow(Shader shader, Texture texture, Color colour, float edge, float nearFade)
    {
        var m = new Material(shader) { name = "Test Drive Glow", mainTexture = texture };
        m.SetColor("_Color", colour);
        m.SetFloat("_Edge", edge);
        m.SetFloat("_NearFade", nearFade);
        return m;
    }

    /// <summary>A beam cone's haze along its length (v): rises over the first metre, fades out towards the end.</summary>
    private static Texture2D ConeTexture(int w, int h)
    {
        var t = new Texture2D(w, h, TextureFormat.R8, false, true) { wrapMode = TextureWrapMode.Clamp, name = "Glow Cone" };
        var px = new Color32[w * h];
        for (int y = 0; y < h; y++)
        {
            float v = (y + 0.5f) / h;
            float along = Mathf.SmoothStep(0f, 1f, v / 0.1f) * Mathf.Pow(1f - v, 1.6f);
            byte b = (byte)Mathf.RoundToInt(Mathf.Clamp01(along * 1.6f) * 255f);
            for (int x = 0; x < w; x++) px[y * w + x] = new Color32(b, b, b, 255);
        }
        t.SetPixels32(px);
        t.Apply(false, true);
        return t;
    }

    /// <summary>Four camera-facing sprites (head left/right, rear left/right) whose centres come per car from the
    /// property block; uv = (corner x, corner y, slot, head lamp).</summary>
    private static Mesh GlareMesh()
    {
        var vertices = new List<Vector3>(16);
        var uvs = new List<Vector4>(16);
        var tris = new List<int>(24);
        for (int slot = 0; slot < 4; slot++)
        {
            int b = vertices.Count;
            float headLamp = slot < 2 ? 1f : 0f;
            uvs.Add(new Vector4(-1f, -1f, slot, headLamp));
            uvs.Add(new Vector4(1f, -1f, slot, headLamp));
            uvs.Add(new Vector4(1f, 1f, slot, headLamp));
            uvs.Add(new Vector4(-1f, 1f, slot, headLamp));
            for (int k = 0; k < 4; k++) vertices.Add(Vector3.zero);
            tris.Add(b); tris.Add(b + 2); tris.Add(b + 1);
            tris.Add(b); tris.Add(b + 3); tris.Add(b + 2);
        }
        var m = new Mesh { name = "Glare Sprites" };
        m.SetVertices(vertices);
        m.SetUVs(0, uvs);
        m.SetTriangles(tris, 0, false);
        // The sprites move in the vertex shader: bounds that hold any vehicle, a bus included.
        m.bounds = new Bounds(new Vector3(0f, 1.5f, 0f), new Vector3(8f, 5f, 18f));
        return m;
    }

    private static Mesh Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 normal)
    {
        var m = new Mesh { name = "Glow Quad" };
        m.vertices = new[] { a, b, c, d };
        m.normals = new[] { normal, normal, normal, normal };
        m.uv = new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1) };
        m.triangles = new[] { 0, 2, 1, 0, 3, 2 };
        m.RecalculateBounds();
        return m;
    }

    /// <summary>Open cone along +Z from <paramref name="r0"/> to <paramref name="r1"/>; UV v along the length.</summary>
    private static Mesh Cone(float r0, float r1, float length, int segments)
    {
        var v = new List<Vector3>();
        var n = new List<Vector3>();
        var uv = new List<Vector2>();
        var tri = new List<int>();
        for (int i = 0; i <= segments; i++)
        {
            float a = i / (float)segments * Mathf.PI * 2f;
            var dir = new Vector3(Mathf.Cos(a), Mathf.Sin(a), 0f);
            v.Add(dir * r0); n.Add(dir); uv.Add(new Vector2(i / (float)segments, 0f));
            v.Add(dir * r1 + Vector3.forward * length); n.Add(dir); uv.Add(new Vector2(i / (float)segments, 1f));
        }
        for (int i = 0; i < segments; i++)
        {
            int k = i * 2;
            tri.Add(k); tri.Add(k + 1); tri.Add(k + 2);
            tri.Add(k + 1); tri.Add(k + 3); tri.Add(k + 2);
        }
        var m = new Mesh { name = "Glow Cone" };
        m.SetVertices(v); m.SetNormals(n); m.SetUVs(0, uv); m.SetTriangles(tri, 0);
        m.RecalculateBounds();
        return m;
    }

    /// <summary>Both headlamps' beams in one mesh (one draw per car).</summary>
    private Mesh Beams(Vector3 left, Vector3 right)
    {
        var combine = new CombineInstance[2];
        Quaternion down = Quaternion.Euler(4f, 0f, 0f);
        combine[0] = new CombineInstance { mesh = beamCone, transform = Matrix4x4.TRS(left + Vector3.forward * 0.05f, down, Vector3.one) };
        combine[1] = new CombineInstance { mesh = beamCone, transform = Matrix4x4.TRS(right + Vector3.forward * 0.05f, down, Vector3.one) };
        var m = new Mesh { name = "Glow Beams" };
        m.CombineMeshes(combine, true, true, false);
        return m;
    }

    private static MeshRenderer Part(string name, Transform parent, Mesh mesh, Material material, Vector3 position, Quaternion rotation)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = position;
        go.transform.localRotation = rotation;
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        MeshRenderer r = go.AddComponent<MeshRenderer>();
        r.sharedMaterial = material;
        r.shadowCastingMode = ShadowCastingMode.Off;
        r.receiveShadows = false;
        r.lightProbeUsage = LightProbeUsage.Off;
        r.reflectionProbeUsage = ReflectionProbeUsage.Off;
        return r;
    }

    // ------------------------------------------------------------------ cars

    private void Collect(TestDriveVehicle testCar)
    {
        cars.RemoveAll(c => c.car == null);
        if (testCar != null && cars.Find(c => c.car == testCar.transform) == null)
        {
            CarLights own = Build(testCar.transform, testCar, null);
            if (own != null) cars.Add(own);
        }
        foreach (ExteriorTrafficCarAgent agent in Object.FindObjectsByType<ExteriorTrafficCarAgent>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            if (cars.Find(c => c.car == agent.transform) != null) continue;
            CarLights lights = Build(agent.transform, null, agent);
            if (lights != null) cars.Add(lights);
        }
        int glb = 0;
        string kinds = string.Empty;
        foreach (CarLights c in cars)
        {
            if (c.vehicle != null || c.lamps == null) continue;
            glb++;
            string k = c.lamps.ModelKind.ToString();
            if (!kinds.Contains(k)) kinds += (kinds.Length > 0 ? ", " : "") + k;
        }
        Debug.Log("[Test Drive] Night lights on " + cars.Count + " cars: " + glb + " traffic cars with lamp meshes (" + kinds + "), " +
                  (cars.Count - glb - (testCar != null ? 1 : 0)) + " with glare only; " + (quest ? "headset" : "desktop") + " budget");
    }

    private CarLights Build(Transform car, TestDriveVehicle vehicle, ExteriorTrafficCarAgent agent)
    {
        Bounds local;
        if (!LocalBounds(car, out local) || local.size.z < 2.5f) return null;
        var lights = new CarLights
        {
            car = car,
            vehicle = vehicle,
            agent = agent,
            state = TestDriveLampState.Of(car),
            glareBlock = new MaterialPropertyBlock(),
            lastTime = Time.time,
            lastPosition = car.position
        };
        lights.lamps = vehicle != null ? car.GetComponent<TestDriveLamps>() : TestDriveLamps.AttachTraffic(car, local.extents.z, local.extents.x);
        lights.headColour = lights.lamps != null ? lights.lamps.HeadColour : TestDriveLamps.HeadColourOf(TestDriveLamps.Kind.Unknown);

        // Lamp centres: the lamp meshes (GLB models), else the model's own markers (the generic traffic models carry
        // them), else the usual layout.
        var centres = new Vector3[4];
        var normals = new[] { Vector3.forward, Vector3.forward, Vector3.back, Vector3.back };
        if (lights.lamps != null)
            for (int i = 0; i < 4; i++) { centres[i] = lights.lamps.Centre(i); normals[i] = lights.lamps.Normal(i); }
        else
        {
            float halfW = local.extents.x;
            float lampY = Mathf.Clamp(local.min.y + local.size.y * 0.45f, local.min.y + 0.55f, local.min.y + 0.95f);
            centres[0] = Marker(car, "Headlight Left", new Vector3(local.center.x - (halfW - 0.33f), lampY, local.max.z - 0.12f));
            centres[1] = Marker(car, "Headlight Right", new Vector3(local.center.x + (halfW - 0.33f), lampY, local.max.z - 0.12f));
            centres[2] = Marker(car, "Taillight Left", new Vector3(local.center.x - (halfW - 0.25f), lampY + 0.12f, local.min.z + 0.08f));
            centres[3] = Marker(car, "Taillight Right", new Vector3(local.center.x + (halfW - 0.25f), lampY + 0.12f, local.min.z + 0.08f));
            // The car's own left is -x; a model whose markers are swapped still gets its slots by side.
            if (centres[0].x > centres[1].x) { Vector3 t = centres[0]; centres[0] = centres[1]; centres[1] = t; }
            if (centres[2].x > centres[3].x) { Vector3 t = centres[2]; centres[2] = centres[3]; centres[3] = t; }
            for (int i = 0; i < 4; i++) lights.state.Centres[i] = centres[i];
        }

        var glow = new GameObject("Night Glow");
        glow.transform.SetParent(car, false);
        lights.glow = glow;
        Transform g = glow.transform;

        lights.glare = Part("Glare", g, glareMesh, glareMaterial, Vector3.zero, Quaternion.identity);
        lights.glare.allowOcclusionWhenDynamic = false;
        MaterialPropertyBlock gb = lights.glareBlock;
        gb.SetVector(Pos0, centres[0] + normals[0] * 0.03f);
        gb.SetVector(Pos1, centres[1] + normals[1] * 0.03f);
        gb.SetVector(Pos2, centres[2] + normals[2] * 0.03f);
        gb.SetVector(Pos3, centres[3] + normals[3] * 0.03f);
        // The test car's own glare hides while the camera is inside its body (the driver's seat in VR).
        gb.SetVector(HideId, vehicle != null ? new Vector4(vehicle.HalfWidth, vehicle.HalfLength, vehicle.Height, 1f) : Vector4.zero);
        for (int i = 0; i < 4; i++) lights.glareColour[i] = Vector4.zero;
        SetGlareColours(lights);

        if (vehicle == null)
        {
            float ground = local.min.y + 0.035f;
            float front = local.max.z;
            float centre = local.center.x;
            // The pool on the road: the low beam's footprint, x -9..+9 m, from just ahead of the bumper to 30 m.
            Mesh pool = Quad(new Vector3(centre - TestDriveLampCookie.RoadPoolHalfWidth, 0f, front + TestDriveLampCookie.RoadPoolNear),
                new Vector3(centre + TestDriveLampCookie.RoadPoolHalfWidth, 0f, front + TestDriveLampCookie.RoadPoolNear),
                new Vector3(centre + TestDriveLampCookie.RoadPoolHalfWidth, 0f, front + TestDriveLampCookie.RoadPoolFar),
                new Vector3(centre - TestDriveLampCookie.RoadPoolHalfWidth, 0f, front + TestDriveLampCookie.RoadPoolFar), Vector3.up);
            lights.pool = Part("Road Pool", g, pool, poolMaterial, new Vector3(0f, ground, 0f), Quaternion.identity);
            lights.poolMesh = pool;
            lights.poolBlock = new MaterialPropertyBlock();
            // Faint beams through the air.
            Mesh beamMesh = Beams(centres[0], centres[1]);
            lights.beams = Part("Beams", g, beamMesh, beamMaterial, Vector3.zero, Quaternion.identity);
            lights.beamMesh = beamMesh;
            lights.beamBlock = new MaterialPropertyBlock();
            // Red sheen behind the car while it brakes.
            lights.rearGlow = TestDriveLamps.RearGlowQuad("Rear Glow", g, local.min.z, ground, rearMaterial);
            lights.rearMesh = lights.rearGlow.GetComponent<MeshFilter>().sharedMesh;
            lights.rearBlock = new MaterialPropertyBlock();
            lights.pool.enabled = lights.beams.enabled = lights.rearGlow.enabled = false;

            // One real lamp per traffic car (between the headlamps), switched on only for the nearest few (desktop).
            var go = new GameObject("Traffic Headlight");
            go.transform.SetParent(car, false);
            go.transform.localPosition = (centres[0] + centres[1]) * 0.5f + Vector3.forward * 0.1f;
            go.transform.localRotation = Quaternion.identity;
            Light l = go.AddComponent<Light>();
            l.type = LightType.Spot;
            l.color = lights.headColour;
            l.intensity = RealLightIntensity;
            l.range = 80f;
            l.spotAngle = 100f;
            l.innerSpotAngle = 96f;
            l.cookie = TestDriveLampCookie.LowBeam(256, 100f);
            l.renderMode = LightRenderMode.Auto;
            l.shadows = LightShadows.None;
            l.enabled = false;
            lights.spot = l;
        }
        return lights;
    }

    private static Vector3 Marker(Transform car, string name, Vector3 fallback)
    {
        foreach (Transform t in car.GetComponentsInChildren<Transform>(true))
            if (t.name == name && t.GetComponent<Light>() == null) return car.InverseTransformPoint(t.position);
        return fallback;
    }

    /// <summary>The car's model bounds in its own space, without the night glow and the driver's avatar.</summary>
    public static bool LocalBounds(Transform root, out Bounds bounds)
    {
        bounds = new Bounds();
        bool found = false;
        Matrix4x4 toLocal = root.worldToLocalMatrix;
        foreach (MeshRenderer r in root.GetComponentsInChildren<MeshRenderer>())
        {
            string n = r.name;
            if (n.StartsWith("Glare") || n.StartsWith("Beam") || n == "Road Pool" || n == "Rear Glow") continue;
            if (r.transform.IsChildOf(root) && r.GetComponentInParent<TestDriveDriver>() != null) continue;
            MeshFilter f = r.GetComponent<MeshFilter>();
            if (f == null || f.sharedMesh == null) continue;
            Bounds b = TestDriveWheelRig.CarBox(toLocal * r.transform.localToWorldMatrix, f.sharedMesh.bounds);
            if (!found) { bounds = b; found = true; }
            else bounds.Encapsulate(b);
        }
        return found;
    }

    /// <summary>The drive is over: traffic lamps get their own meshes and materials back, the glow goes.</summary>
    private void ReleaseTraffic()
    {
        for (int i = cars.Count - 1; i >= 0; i--)
        {
            CarLights c = cars[i];
            if (c.vehicle != null)
            {
                if (c.glow != null) c.glow.SetActive(false);
                continue;
            }
            if (c.lamps != null)
            {
                c.lamps.RestoreTraffic();
                Destroy(c.lamps);
            }
            // Destroying the glow object does not free the runtime meshes it showed: they are rebuilt on every drive.
            // (Not whatever the filters hold now, which may be a deformer's clone; the glare mesh is shared.)
            if (c.poolMesh != null) Destroy(c.poolMesh);
            if (c.beamMesh != null) Destroy(c.beamMesh);
            if (c.rearMesh != null) Destroy(c.rearMesh);
            if (c.glow != null) Destroy(c.glow);
            if (c.spot != null) Destroy(c.spot.gameObject);
            cars.RemoveAt(i);
        }
        traffic.Clear();
    }

    // ------------------------------------------------------------------ frame

    private void Update()
    {
        if (!running || world == null) return;
        float target = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.15f, 0.55f, world.Daylight));
        if (Mathf.Abs(target - level) > 0.02f) ApplyLevel(target);
        bool night = level > 0.05f;
        float now = Time.time;

        // Every half second: the nearest traffic cars evaluate their brakes every frame, and on desktop the nearest
        // three coming towards the viewer within 60 m get a real low beam. The headset gets none.
        if (now >= nextSort && head != null)
        {
            nextSort = now + 0.5f;
            Vector3 eye = head.position;
            traffic.Clear();
            foreach (CarLights c in cars)
            {
                if (c.car == null || c.vehicle != null || !c.car.gameObject.activeInHierarchy) continue;
                c.distance = (c.car.position - eye).sqrMagnitude;
                traffic.Add(c);
            }
            traffic.Sort(byDistance);
            int budget = quest || !night ? 0 : RealLightsDesktop;
            for (int i = 0; i < traffic.Count; i++)
            {
                CarLights c = traffic[i];
                c.near = i < NearBrakeCars;
                bool want = false;
                if (budget > 0 && c.distance < RealLightRange * RealLightRange)
                {
                    Vector3 toEye = eye - c.car.position;
                    if (toEye.sqrMagnitude > 1e-4f && Vector3.Dot(c.car.forward, toEye.normalized) > 0.3f)
                    {
                        want = true;
                        budget--;
                    }
                }
                c.wantLight = want;
            }
            LogLights();
        }

        float dt = Time.deltaTime;
        for (int i = 0; i < cars.Count; i++)
        {
            CarLights c = cars[i];
            if (c.car == null || !c.car.gameObject.activeInHierarchy) continue;
            if (c.vehicle != null)
            {
                // The test car's lamps already rolled this frame's flicker: the glare follows the same values.
                if (c.lamps != null) for (int k = 0; k < 4; k++) c.gains[k] = c.lamps.Gain(k);
                else TestDriveLamps.SlotGains(c.state, c.gains);
                SetGlareColours(c);
                continue;
            }
            TestDriveLamps.SlotGains(c.state, c.gains);

            // Traffic brakes: standing (under 0.4 m/s) or slowing harder than 1 m/s^2, smoothed over 0.2 s.
            if (c.near || now >= c.nextBrake)
            {
                c.nextBrake = now + 0.5f;
                UpdateBrake(c, now);
            }
            if (c.lamps != null) c.lamps.ApplyTraffic(night, c.braking, c.gains);

            float headGain = (c.gains[0] + c.gains[1]) * 0.5f;
            float rearGain = (c.gains[2] + c.gains[3]) * 0.5f;
            c.blend = Mathf.MoveTowards(c.blend, c.wantLight && night ? 1f : 0f, dt / 0.5f);
            if (c.spot != null)
            {
                bool on = c.blend > 0.001f && night && headGain > 0.01f;
                if (c.spot.enabled != on) c.spot.enabled = on;
                if (on) c.spot.intensity = RealLightIntensity * c.blend * level * headGain;
            }
            float poolLevel = night ? (1f - c.blend) * level * headGain : 0f;
            if (c.pool != null && Mathf.Abs(poolLevel - c.lastPool) > 0.004f)
            {
                c.lastPool = poolLevel;
                c.pool.enabled = poolLevel > 0.004f;
                c.poolBlock.SetColor(ColorId, c.headColour * ((quest ? 0.4f : 0.5f) * poolLevel));
                c.pool.SetPropertyBlock(c.poolBlock);
            }
            float beamLevel = night ? level * headGain : 0f;
            if (c.beams != null && Mathf.Abs(beamLevel - c.lastBeam) > 0.004f)
            {
                c.lastBeam = beamLevel;
                c.beams.enabled = beamLevel > 0.004f;
                c.beamBlock.SetColor(ColorId, c.headColour * (0.02f * beamLevel));
                c.beams.SetPropertyBlock(c.beamBlock);
            }
            float rearLevel = night && c.braking ? level * rearGain : 0f;
            if (c.rearGlow != null && Mathf.Abs(rearLevel - c.lastRear) > 0.004f)
            {
                c.lastRear = rearLevel;
                c.rearGlow.enabled = rearLevel > 0.004f;
                c.rearBlock.SetColor(ColorId, Color.red * (0.12f * rearLevel));
                c.rearGlow.SetPropertyBlock(c.rearBlock);
            }
            SetGlareColours(c);
        }
    }

    private int loggedOwn = -1, loggedTraffic = -1;
    private readonly List<Light> lightBuffer = new List<Light>();

    /// <summary>One log line whenever the number of real lights on cars changes (the headset budget: the test car's
    /// low beam and cabin fill, nothing on traffic).</summary>
    private void LogLights()
    {
        int own = 0, other = 0;
        foreach (CarLights c in cars)
        {
            if (c.car == null || !c.car.gameObject.activeInHierarchy) continue;
            if (c.vehicle != null)
            {
                c.car.GetComponentsInChildren(false, lightBuffer);
                foreach (Light l in lightBuffer)
                    if (l.isActiveAndEnabled) own++;
            }
            else if (c.spot != null && (c.spot.enabled || c.wantLight)) other++;
        }
        if (own == loggedOwn && other == loggedTraffic) return;
        loggedOwn = own;
        loggedTraffic = other;
        Debug.Log("[Test Drive] Car lights: test car " + own + " real lights, traffic " + other + " (level " + level.ToString("0.00") + ", " +
                  (quest ? "headset budget" : "desktop budget") + ")");
    }

    private static void UpdateBrake(CarLights c, float now)
    {
        float dt = now - c.lastTime;
        Vector3 p = c.car.position;
        if (dt > 1e-4f)
        {
            Vector3 d = p - c.lastPosition;
            d.y = 0f;
            float measured = d.magnitude / dt;
            float speed = c.agent != null && c.agent.isActiveAndEnabled ? c.agent.Speed : measured;
            float accel = (speed - c.speed) / dt;
            float k = 1f - Mathf.Exp(-dt / 0.2f);
            c.decel = Mathf.Lerp(c.decel, -accel, k);
            c.speed = speed;
        }
        c.lastTime = now;
        c.lastPosition = p;
        c.braking = c.speed < 0.4f || c.decel > 1f;
    }

    /// <summary>The four glare sprites of a car: colour x intensity (rgb) and size (a), only uploaded on change.</summary>
    private void SetGlareColours(CarLights c)
    {
        if (c.glare == null) return;
        bool night = level > 0.05f;
        float fade = Mathf.Clamp01(level);
        bool lights, braking, reversing;
        if (c.vehicle != null)
        {
            lights = c.lamps != null ? c.lamps.LightsOn : c.vehicle.LightsOn;
            braking = c.lamps != null ? c.lamps.Braking : c.vehicle.BrakePedal > 0.05f;
            reversing = c.lamps != null && c.lamps.Reversing;
        }
        else
        {
            lights = night;
            braking = c.braking;
            reversing = false;
        }
        bool hazardOn = c.state != null && c.state.Hazard && Mathf.Repeat(Time.time * 1.5f, 1f) < 0.5f;
        bool any = false;
        for (int slot = 0; slot < 4; slot++)
        {
            Vector4 v = Vector4.zero;
            float gain = c.gains[slot];
            if (gain > 0f)
            {
                if (hazardOn)
                    v = Sprite(HazardColour, quest ? 0.9f : 2f, quest ? 0.35f : 0.45f, gain);
                else if (slot < 2)
                {
                    if (lights && night) v = Sprite(c.headColour, quest ? 1f : 3f, quest ? 0.4f : 0.55f, gain * fade);
                }
                else if (night)
                {
                    if (reversing) v = Sprite(TestDriveLamps.ReverseTint, quest ? 0.8f : 1.5f, quest ? 0.3f : 0.35f, gain * fade);
                    else if (braking) v = Sprite(TailColour, quest ? 1f : 2.4f, quest ? 0.42f : 0.5f, gain * fade);
                    else if (lights) v = Sprite(TailColour, quest ? 0.45f : 0.8f, quest ? 0.28f : 0.32f, gain * fade);
                }
            }
            if (v.w > 0f) any = true;
            if (c.glareSet && v == c.glareColour[slot]) continue;
            c.glareColour[slot] = v;
            c.glareSet = false;
        }
        if (c.glare.enabled != any) c.glare.enabled = any;
        if (c.glareSet) return;
        c.glareSet = true;
        MaterialPropertyBlock b = c.glareBlock;
        b.SetVector(Col0, c.glareColour[0]);
        b.SetVector(Col1, c.glareColour[1]);
        b.SetVector(Col2, c.glareColour[2]);
        b.SetVector(Col3, c.glareColour[3]);
        c.glare.SetPropertyBlock(b);
    }

    private static Vector4 Sprite(Color colour, float intensity, float size, float gain)
    {
        if (gain <= 0.001f) return Vector4.zero;
        return new Vector4(colour.r * intensity * gain, colour.g * intensity * gain, colour.b * intensity * gain, size);
    }

    private void ApplyLevel(float value)
    {
        level = value;
        bool on = value > 0.05f;
        foreach (CarLights c in cars)
        {
            if (c.car == null) continue;
            if (c.glow != null && c.glow.activeSelf != running) c.glow.SetActive(running);
            if (c.vehicle != null) continue;
            if (!on)
            {
                c.wantLight = false;
                c.blend = 0f;
                if (c.spot != null) c.spot.enabled = false;
            }
        }
    }
}
