using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Crash particles of the test car (build step 700): sparks thrown off along the surface at a hard hit on a pole, a car or
/// a fixed object (above 4 m/s; a wall above 8 m/s) or while metal scrapes on something hard, steam from under the
/// bonnet once a front hit hurt the engine (strong for 20 s, wisps until 60 s, then gone; grey smoke for at most 30 s
/// when it is badly hurt, never on an electric car), and at a hard hit a puff of dust and a scatter of dark paint and
/// plastic chips. Everything listens to <see cref="TestDriveCrashBus.Impact"/> for this
/// car only, emits without allocating, and stops on <see cref="TestDriveVehicle.Repairing"/>. The materials are
/// runtime copies of <c>Resources/TestDrive/Fx/CrashSparks.mat</c> (additive) and <c>CrashSmoke.mat</c> (alpha),
/// which keep the particle shader's variants in player builds; their textures are generated here. On the headset
/// there are only two particle draws (sparks, and steam that also carries the dust) and fewer particles.
/// </summary>
[DisallowMultipleComponent]
public sealed class TestDriveCrashFx : MonoBehaviour
{
    private TestDriveVehicle vehicle;
    private Transform root;
    private bool quest, subscribed;
    private ParticleSystem sparks, steam, chips;
    private Material sparkMaterial, smokeMaterial, chipMaterial;
    private float scrapeCarry;
    private int steamState = -1;   // -1 unknown, 0 off, 1 steam, 2 smoke, 3 wisps
    private float smokeLight = -1f;
    private TestDriveCrash intake;
    private bool electric;
    // The steam timeline: strong for 20 s after the hit (or coolant hit) that started it, wisps at a quarter of the rate
    // until 60 s, then off. Grey smoke for at most 30 s after the hit that caused it.
    private const float SteamStrong = 20f, SteamWisps = 60f, SmokeSeconds = 30f, WispShare = 0.25f;
    private float steamFrom = float.NegativeInfinity, smokeUntil = float.NegativeInfinity, seenHealth = 1f;
    private Vector3 steamOrigin;

    // The particles are unlit: steam and dust take the district's daylight (TestDriveDayNight's shader global) so they
    // do not glow grey in the dark.
    private static readonly int DaylightId = Shader.PropertyToID("_TestDriveDaylight");
    private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");

    /// <summary>Totals since the car was built (for the checks): sparks emitted, impact debris bursts.</summary>
    public int SparksEmitted { get; private set; }
    public int DebrisBursts { get; private set; }
#if UNITY_EDITOR || DEVELOPMENT_BUILD
    private int loggedSparks, loggedDebris, loggedSteam = -1, loggedScrapes;
    private float nextLog;
#endif
    /// <summary>Spark bursts from impacts (not scrapes), sparks from scrapes, for the checks.</summary>
    public int ImpactSparkBursts { get; private set; }
    public int ScrapeSparks { get; private set; }
    /// <summary>0 off, 1 steam, 2 grey smoke, 3 steam wisps.</summary>
    public int SteamState => steamState < 0 ? 0 : steamState;
    public int SteamParticles => steam != null ? steam.particleCount : 0;
    public int SparkParticles => sparks != null ? sparks.particleCount : 0;
    /// <summary>Grey smoke was made at least once since the car was built (for the checks).</summary>
    public bool SmokeEver { get; private set; }

    private static Texture2D sparkTexture, puffTexture;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Register()
    {
        TestDriveCarBuilder.AddBuildStep("crash fx", 700, Attach);
    }

    public static void Attach(TestDriveCarBuildInfo info)
    {
        if (info.Root == null || info.Vehicle == null) return;
        TestDriveCrashFx fx = info.Root.GetComponent<TestDriveCrashFx>();
        if (fx == null) fx = info.Root.gameObject.AddComponent<TestDriveCrashFx>();
        fx.Setup(info);
    }

    private void Setup(TestDriveCarBuildInfo info)
    {
        vehicle = info.Vehicle;
        root = info.Root;
        quest = TestDriveLamps.Quest;
        intake = info.Root.GetComponent<TestDriveCrash>();
        electric = vehicle.Profile != null && vehicle.Profile.IsElectric;
        ResetTimeline();
        if (subscribed) vehicle.Repairing += OnRepairing;   // enabled before it knew its car
        Material sparkAsset = Resources.Load<Material>("TestDrive/Fx/CrashSparks");
        Material smokeAsset = Resources.Load<Material>("TestDrive/Fx/CrashSmoke");
        sparkMaterial = Copy(sparkAsset, true, "Crash Sparks");
        smokeMaterial = Copy(smokeAsset, false, "Crash Smoke");
        if (sparkMaterial == null || smokeMaterial == null)
        {
            Debug.LogWarning("[Test Drive] Crash particle materials are missing (Resources/TestDrive/Fx); no sparks or steam.");
            enabled = false;
            return;
        }
        sparkMaterial.SetTexture("_BaseMap", SparkTexture());
        sparkMaterial.SetColor("_BaseColor", quest ? new Color(1f, 0.62f, 0.28f, 1f) : new Color(4f, 2.4f, 0.9f, 1f));
        smokeMaterial.SetTexture("_BaseMap", PuffTexture());
        smokeMaterial.SetColor(BaseColorId, Color.white);
        smokeLight = -1f;

        sparks = BuildSparks();
        steam = BuildSteam(info);
        if (!quest)
        {
            chipMaterial = Copy(smokeAsset, false, "Crash Chips");
            chipMaterial.SetTexture("_BaseMap", Texture2D.whiteTexture);
            chipMaterial.SetColor("_BaseColor", Color.white);
            chips = BuildChips();
        }
    }

    private static Material Copy(Material asset, bool additive, string name)
    {
        Material m;
        if (asset != null) m = new Material(asset);
        else
        {
            // Fallback when the assets were never generated (editor only; a player build would lose the variant).
            Shader shader = Shader.Find("Universal Render Pipeline/Particles/Unlit");
            if (shader == null) return null;
            m = new Material(shader);
            m.SetFloat("_Surface", 1f);
            m.SetFloat("_Blend", additive ? 2f : 0f);
            m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            m.SetFloat("_DstBlend", additive ? (float)BlendMode.One : (float)BlendMode.OneMinusSrcAlpha);
            m.SetFloat("_ZWrite", 0f);
            m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            m.SetOverrideTag("RenderType", "Transparent");
            m.renderQueue = (int)RenderQueue.Transparent;
        }
        m.name = name;
        return m;
    }

    // ------------------------------------------------------------------ systems

    private ParticleSystem NewSystem(string name, Transform parent, Vector3 localPosition)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = localPosition;
        ParticleSystem ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        ParticleSystem.MainModule main = ps.main;
        main.playOnAwake = false;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.scalingMode = ParticleSystemScalingMode.Hierarchy;
        ParticleSystem.EmissionModule emission = ps.emission;
        emission.rateOverTime = 0f;
        ParticleSystemRenderer r = go.GetComponent<ParticleSystemRenderer>();
        r.shadowCastingMode = ShadowCastingMode.Off;
        r.receiveShadows = false;
        r.lightProbeUsage = LightProbeUsage.Off;
        r.reflectionProbeUsage = ReflectionProbeUsage.Off;
        return ps;
    }

    private ParticleSystem BuildSparks()
    {
        ParticleSystem ps = NewSystem("Crash Sparks", root, Vector3.zero);
        ParticleSystem.MainModule main = ps.main;
        main.loop = false;
        main.duration = 0.6f;
        main.startLifetime = new ParticleSystem.MinMaxCurve(0.25f, 0.5f);
        main.startSpeed = new ParticleSystem.MinMaxCurve(3f, 9f);
        main.startSize = new ParticleSystem.MinMaxCurve(0.01f, 0.025f);
        main.gravityModifier = 1.2f;
        main.maxParticles = quest ? 48 : 150;
        main.startColor = Color.white;
        ParticleSystem.ShapeModule shape = ps.shape;
        shape.enabled = true;
        shape.shapeType = ParticleSystemShapeType.Cone;
        shape.angle = 35f;
        shape.radius = 0.02f;
        shape.radiusThickness = 1f;
        ParticleSystem.ColorOverLifetimeModule col = ps.colorOverLifetime;
        col.enabled = true;
        // The material carries the HDR start colour (4, 2.4, 0.9); this fades it to (1.5, 0.4, 0.1).
        var g = new Gradient();
        g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(new Color(0.375f, 0.167f, 0.111f), 1f) },
            new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(1f, 0.7f), new GradientAlphaKey(0f, 1f) });
        col.color = g;
        ParticleSystemRenderer r = ps.GetComponent<ParticleSystemRenderer>();
        r.renderMode = ParticleSystemRenderMode.Stretch;
        r.velocityScale = 0.04f;
        r.lengthScale = 2f;
        r.sharedMaterial = sparkMaterial;
        return ps;
    }

    private ParticleSystem BuildSteam(TestDriveCarBuildInfo info)
    {
        float halfLength = info.Vehicle.HalfLength;
        float wheel = info.WheelRadius > 0.05f ? info.WheelRadius : info.Vehicle.WheelRadius;
        steamOrigin = new Vector3(0f, 1.7f * wheel, halfLength - 0.4f);
        ParticleSystem ps = NewSystem("Crash Steam", root, steamOrigin);
        ParticleSystem.MainModule main = ps.main;
        main.loop = true;
        main.duration = 1f;
        main.startLifetime = quest ? 1.5f : 2.2f;
        main.startSpeed = 0.6f;
        main.startSize = 1.4f;
        main.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
        main.gravityModifier = 0f;
        main.maxParticles = quest ? 26 : 50;   // steam 16 / 40, plus room for a dust puff
        main.startColor = new Color(1f, 1f, 1f, 0.22f);
        ParticleSystem.ShapeModule shape = ps.shape;
        shape.enabled = true;
        shape.shapeType = ParticleSystemShapeType.Cone;
        shape.angle = 15f;
        shape.radius = 0.22f;
        shape.rotation = new Vector3(-90f, 0f, 0f);   // up
        ParticleSystem.SizeOverLifetimeModule size = ps.sizeOverLifetime;
        size.enabled = true;
        size.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 0.3f / 1.4f, 1f, 1f));
        ParticleSystem.ColorOverLifetimeModule col = ps.colorOverLifetime;
        col.enabled = true;
        var g = new Gradient();
        g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
            new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.08f), new GradientAlphaKey(0f, 1f) });
        col.color = g;
        if (!quest)
        {
            ParticleSystem.NoiseModule noise = ps.noise;
            noise.enabled = true;
            noise.strength = 0.35f;
            noise.frequency = 0.6f;
            noise.scrollSpeed = 0.4f;
            noise.quality = ParticleSystemNoiseQuality.Low;
        }
        ParticleSystemRenderer r = ps.GetComponent<ParticleSystemRenderer>();
        r.renderMode = ParticleSystemRenderMode.Billboard;
        r.sharedMaterial = smokeMaterial;
        r.sortingFudge = 10f;
        return ps;
    }

    private ParticleSystem BuildChips()
    {
        ParticleSystem ps = NewSystem("Crash Chips", root, Vector3.zero);
        ParticleSystem.MainModule main = ps.main;
        main.loop = false;
        main.duration = 0.5f;
        main.startLifetime = new ParticleSystem.MinMaxCurve(1.5f, 2.5f);
        main.startSize = new ParticleSystem.MinMaxCurve(0.015f, 0.045f);
        main.startRotation3D = true;
        main.gravityModifier = 1f;
        main.maxParticles = 36;
        main.startColor = new Color(0.06f, 0.06f, 0.065f, 1f);
        ParticleSystem.ShapeModule shape = ps.shape;
        shape.enabled = false;
        ParticleSystem.RotationOverLifetimeModule spin = ps.rotationOverLifetime;
        spin.enabled = true;
        spin.separateAxes = true;
        spin.x = new ParticleSystem.MinMaxCurve(-8f, 8f);
        spin.y = new ParticleSystem.MinMaxCurve(-8f, 8f);
        spin.z = new ParticleSystem.MinMaxCurve(-8f, 8f);
        ParticleSystem.CollisionModule collision = ps.collision;
        collision.enabled = true;
        collision.type = ParticleSystemCollisionType.World;
        collision.mode = ParticleSystemCollisionMode.Collision3D;
        collision.quality = ParticleSystemCollisionQuality.Medium;
        collision.dampen = 0.45f;
        collision.bounce = 0.25f;
        collision.radiusScale = 0.5f;
        ParticleSystemRenderer r = ps.GetComponent<ParticleSystemRenderer>();
        r.renderMode = ParticleSystemRenderMode.Mesh;
        r.mesh = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
        r.sharedMaterial = chipMaterial;
        return ps;
    }

    // ------------------------------------------------------------------ events

    private void OnEnable()
    {
        if (subscribed) return;
        TestDriveCrashBus.Impact += OnImpact;
        if (vehicle != null) vehicle.Repairing += OnRepairing;
        subscribed = true;
    }

    private void OnDisable()
    {
        if (!subscribed) return;
        TestDriveCrashBus.Impact -= OnImpact;
        if (vehicle != null) vehicle.Repairing -= OnRepairing;
        subscribed = false;
        StopAll();
    }

    private void OnImpact(TestDriveCrashEvent e)
    {
        if (e.Car != root || sparks == null) return;
        Vector3 n = e.Direction.sqrMagnitude > 1e-6f ? e.Direction.normalized : -root.forward;
        Vector3 velocity = Vector3.zero;
        if (vehicle != null && vehicle.Body != null) velocity = vehicle.Body.GetPointVelocity(e.Point);
        if (e.OtherBody != null) velocity -= e.OtherBody.GetPointVelocity(e.Point);

        int count;
        if (e.Scrape)
        {
            // A scrape keeps a stream going where metal meets something hard: 30 to 60 sparks a second.
            if (intake == null || intake.LastScrapeMetal)
            {
                float level = Mathf.Clamp01(0.5f + e.Slip / 20f);
                scrapeCarry += 60f * level * 0.07f;
                count = Mathf.FloorToInt(scrapeCarry);
                scrapeCarry -= count;
                ScrapeSparks += count;
            }
            else count = 0;
        }
        else if (e.Class == TestDriveCrashClass.Wall) count = e.DeltaV > 8f ? Mathf.RoundToInt(Mathf.Clamp(5f * (e.DeltaV - 4f), 0f, 60f)) : 0;
        else if (e.Class == TestDriveCrashClass.Generic && e.OtherBody != null && !e.OtherBody.isKinematic) count = 0;
        else count = Mathf.RoundToInt(Mathf.Clamp(5f * (e.DeltaV - 4f), 0f, 60f));
        if (!e.Scrape && count > 0) ImpactSparkBursts++;

        if (count > 0)
        {
            // Along the surface: the sliding part of the contact velocity, with a little of the rebound and lift.
            float vn = Vector3.Dot(velocity, n);
            Vector3 tangential = velocity - vn * n;
            Vector3 dir = tangential + n * (Mathf.Abs(vn) * 0.35f) + Vector3.up * (0.25f * velocity.magnitude + 0.5f);
            if (dir.sqrMagnitude < 1e-4f) dir = n + Vector3.up;
            Transform t = sparks.transform;
            t.SetPositionAndRotation(e.Point + n * 0.02f, Quaternion.LookRotation(dir.normalized));
            if (!sparks.isPlaying) sparks.Play(false);
            sparks.Emit(count);
            SparksEmitted += count;
        }

        if (!e.Scrape && e.DeltaV > 6f)
        {
            Debris(e.Point, n);
            DebrisBursts++;
        }
    }

    private void Debris(Vector3 point, Vector3 n)
    {
        // Dust: ten slow grey puffs (through the steam system, so the headset keeps two particle draws).
        if (steam != null)
        {
            if (!steam.isPlaying) steam.Play(false);
            var p = new ParticleSystem.EmitParams { applyShapeToPosition = false };
            for (int i = 0; i < 10; i++)
            {
                p.position = point + Random.insideUnitSphere * 0.25f;
                p.velocity = (n * Random.Range(0.2f, 0.9f) + Random.insideUnitSphere * 0.5f + Vector3.up * 0.25f);
                p.startSize = Random.Range(0.5f, 1.0f);
                p.startLifetime = Random.Range(1.2f, 1.8f);
                p.startColor = new Color(0.55f, 0.53f, 0.5f, 0.32f);
                p.rotation = Random.Range(0f, 360f);
                steam.Emit(p, 1);
            }
        }
        // Chips: a dozen dark cubes of paint and plastic, bouncing off the road (desktop).
        if (chips != null)
        {
            if (!chips.isPlaying) chips.Play(false);
            var p = new ParticleSystem.EmitParams { applyShapeToPosition = false };
            for (int i = 0; i < 12; i++)
            {
                Vector3 side = Vector3.Cross(n, Vector3.up);
                if (side.sqrMagnitude < 1e-4f) side = Vector3.right;
                side.Normalize();
                p.position = point + Random.insideUnitSphere * 0.15f;
                p.velocity = (n * Random.Range(0.5f, 2f) + side * Random.Range(-2.5f, 2.5f) + Vector3.up * Random.Range(1f, 3f));
                p.rotation3D = new Vector3(Random.Range(0f, 360f), Random.Range(0f, 360f), Random.Range(0f, 360f));
                chips.Emit(p, 1);
            }
        }
    }

    private void Update()
    {
        if (vehicle == null || steam == null) return;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        // One line at most twice a second, only when something changed: what the crash effects did.
        if (Time.unscaledTime >= nextLog && (SparksEmitted != loggedSparks || DebrisBursts != loggedDebris || steamState != loggedSteam))
        {
            nextLog = Time.unscaledTime + 0.5f;
            loggedSparks = SparksEmitted;
            loggedDebris = DebrisBursts;
            loggedSteam = steamState;
            string last = "none";
            int scrapes = 0;
            string scrapeOther = "none";
            if (intake != null)
            {
                if (intake.LastImpactTime > -5f)
                    last = intake.LastClass + " " + PathOf(intake.LastOther) + " dv " + intake.LastDeltaV.ToString("0.00") + " m/s at " +
                           intake.LastLocalPoint.ToString("F2") + " slip " + intake.LastSlip.ToString("0.0") + " m/s";
                scrapes = intake.ScrapesRaised - loggedScrapes;
                loggedScrapes = intake.ScrapesRaised;
                if (scrapes > 0) scrapeOther = PathOf(intake.LastScrapeOther) + " slip " + intake.LastScrapeSlip.ToString("0.0") + " m/s" +
                                               (intake.LastScrapeMetal ? " metal" : " plastic");
            }
            Debug.Log("[Test Drive] Crash FX: sparks " + SparksEmitted + " emitted (" + sparks.particleCount + " alive), debris bursts " +
                      DebrisBursts + ", engine health " + vehicle.EngineHealth.ToString("0.00") + ", " +
                      (steamState == 2 ? "smoke" : steamState == 1 ? "steam" : steamState == 3 ? "steam wisps" : "no steam") + " (" + steam.particleCount +
                      " alive); last impact " + last + "; scrape ticks " + scrapes + " since the last line, last scrape " + scrapeOther);
        }
#endif
        float light = Mathf.Lerp(0.35f, 1f, Mathf.Clamp01(Shader.GetGlobalFloat(DaylightId)));
        if (Mathf.Abs(light - smokeLight) > 0.02f)
        {
            smokeLight = light;
            smokeMaterial.SetColor(BaseColorId, new Color(light, light, light, 1f));
        }
        float health = vehicle.EngineHealth;
        float now = Time.time;
        // A hit that hurt the engine (into the steam range) starts the timeline again; a bad one adds 30 s of smoke.
        if (health < seenHealth - 0.005f && health < 0.7f)
        {
            steamFrom = now;
            if (health < 0.3f && !electric) smokeUntil = now + SmokeSeconds;
        }
        seenHealth = health;
        float since = now - steamFrom;
        int want = 0;
        if (!electric && health < 0.3f && now < smokeUntil) want = 2;
        else if (since < SteamStrong) want = 1;
        else if (since < SteamWisps) want = 3;
        if (want == steamState) return;
        steamState = want;
        ParticleSystem.EmissionModule emission = steam.emission;
        ParticleSystem.MainModule main = steam.main;
        if (want == 0)
        {
            emission.rateOverTime = 0f;
            return;
        }
        float rate = quest ? 5f : 10f;
        emission.rateOverTime = want == 3 ? rate * WispShare : rate;
        if (want == 2) SmokeEver = true;
        main.startColor = want == 2 ? new Color(0.35f, 0.33f, 0.30f, 0.35f) : new Color(1f, 1f, 1f, 0.22f);
        if (!steam.isPlaying) steam.Play(false);
    }

    private void ResetTimeline()
    {
        steamFrom = smokeUntil = float.NegativeInfinity;
        seenHealth = 1f;
    }

    // ------------------------------------------------------------------ API

    /// <summary>Where the steam rises, in car space (default: 1.7 wheel radii up, 0.4 m behind the nose). The bay
    /// package moves it to the radiator.</summary>
    public void SetSteamOrigin(Vector3 carSpace)
    {
        steamOrigin = carSpace;
        if (steam != null) steam.transform.localPosition = carSpace;
    }

    /// <summary>The radiator was crushed: the steam timeline starts again (strong for 20 s, wisps until 60 s).</summary>
    public void CoolantHit(float strength01)
    {
        if (strength01 <= 0f) return;
        steamFrom = Time.time;
    }

    /// <summary>One particle from each crash system at a point (sparks, steam, chips), so their materials and pipeline
    /// states are drawn once during the shader warm-up. <see cref="ClearWarmUp"/> takes them away again.</summary>
    public void WarmUp(Vector3 worldPoint)
    {
        var p = new ParticleSystem.EmitParams { applyShapeToPosition = false, position = worldPoint, velocity = Vector3.zero, startLifetime = 2f };
        if (sparks != null)
        {
            if (!sparks.isPlaying) sparks.Play(false);
            sparks.Emit(p, 1);
        }
        if (steam != null)
        {
            if (!steam.isPlaying) steam.Play(false);
            steam.Emit(p, 1);
        }
        if (chips != null)
        {
            if (!chips.isPlaying) chips.Play(false);
            chips.Emit(p, 1);
        }
    }

    /// <summary>Clears the warm-up particles (and any other crash particles); the steam timeline is kept.</summary>
    public void ClearWarmUp()
    {
        if (sparks != null) sparks.Clear(true);
        if (chips != null) chips.Clear(true);
        if (steam != null) steam.Clear(true);
    }

    private void OnRepairing(TestDriveVehicle v) => StopAll();

#if UNITY_EDITOR || DEVELOPMENT_BUILD
    private static string PathOf(Component c)
    {
        if (c == null) return "none";
        Transform t = c.transform;
        string path = t.name;
        int depth = 0;
        for (Transform p = t.parent; p != null && depth < 4; p = p.parent, depth++) path = p.name + "/" + path;
        return path;
    }
#endif

    private void StopAll()
    {
        scrapeCarry = 0f;
        steamState = -1;
        ResetTimeline();
        if (sparks != null) sparks.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        if (chips != null) chips.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        if (steam != null)
        {
            ParticleSystem.EmissionModule emission = steam.emission;
            emission.rateOverTime = 0f;
            steam.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        }
    }

    private void OnDestroy()
    {
        if (sparkMaterial != null) Destroy(sparkMaterial);
        if (smokeMaterial != null) Destroy(smokeMaterial);
        if (chipMaterial != null) Destroy(chipMaterial);
    }

    // ------------------------------------------------------------------ textures

    /// <summary>A soft round spark, 32 x 32.</summary>
    private static Texture2D SparkTexture()
    {
        if (sparkTexture != null) return sparkTexture;
        const int n = 32;
        var px = new Color32[n * n];
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float dx = (x + 0.5f) / n * 2f - 1f, dy = (y + 0.5f) / n * 2f - 1f;
                float r = Mathf.Sqrt(dx * dx + dy * dy);
                float v = Mathf.Clamp01(Mathf.Exp(-r * r * 5f) - 0.0067f * r);
                byte b = (byte)Mathf.RoundToInt(v * 255f);
                px[y * n + x] = new Color32(255, 255, 255, b);
            }
        sparkTexture = new Texture2D(n, n, TextureFormat.RGBA32, false) { name = "Crash Spark", wrapMode = TextureWrapMode.Clamp };
        sparkTexture.SetPixels32(px);
        sparkTexture.Apply(false, true);
        return sparkTexture;
    }

    /// <summary>A soft, lumpy puff of steam or smoke, 64 x 64: a round falloff broken up by value noise.</summary>
    private static Texture2D PuffTexture()
    {
        if (puffTexture != null) return puffTexture;
        const int n = 64;
        var px = new Color32[n * n];
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float dx = (x + 0.5f) / n * 2f - 1f, dy = (y + 0.5f) / n * 2f - 1f;
                float r = Mathf.Sqrt(dx * dx + dy * dy);
                float noise = 0.55f * Noise(x / 9f, y / 9f) + 0.3f * Noise(x / 4.5f + 17f, y / 4.5f + 5f) + 0.15f * Noise(x / 2.2f + 3f, y / 2.2f + 29f);
                float falloff = Mathf.Clamp01(1f - r);
                float v = Mathf.Clamp01(falloff * falloff * (0.55f + 0.9f * noise));
                byte b = (byte)Mathf.RoundToInt(v * 255f);
                px[y * n + x] = new Color32(255, 255, 255, b);
            }
        puffTexture = new Texture2D(n, n, TextureFormat.RGBA32, false) { name = "Crash Puff", wrapMode = TextureWrapMode.Clamp };
        puffTexture.SetPixels32(px);
        puffTexture.Apply(false, true);
        return puffTexture;
    }

    private static float Noise(float x, float y)
    {
        int ix = Mathf.FloorToInt(x), iy = Mathf.FloorToInt(y);
        float fx = x - ix, fy = y - iy;
        fx = fx * fx * (3f - 2f * fx);
        fy = fy * fy * (3f - 2f * fy);
        float a = Hash(ix, iy), b = Hash(ix + 1, iy), c = Hash(ix, iy + 1), d = Hash(ix + 1, iy + 1);
        return Mathf.Lerp(Mathf.Lerp(a, b, fx), Mathf.Lerp(c, d, fx), fy);
    }

    private static float Hash(int x, int y)
    {
        unchecked
        {
            uint h = (uint)(x * 374761393 + y * 668265263);
            h = (h ^ (h >> 13)) * 1274126177u;
            return (h ^ (h >> 16)) / (float)uint.MaxValue;
        }
    }
}
