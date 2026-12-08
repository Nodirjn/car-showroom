using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;

/// <summary>
/// Tyre smoke and the driving-mode key of the test car. Smoke: one world-space particle system per car, puffs
/// emitted at each sliding tyre's contact (dense on the desktop, light on Quest), soft grey billows that grow and fade
/// in about two seconds. The squeal is <see cref="TestDriveAudio"/> (fed the tyre model's squeal level by the vehicle)
/// and the slip rumble in VR is <see cref="TestDriveSpeedFx"/>. Desktop: M cycles the driving mode
/// (<see cref="TestDriveHandlingAssist"/>) while seated, with a toast. No allocation per frame.
/// </summary>
[DisallowMultipleComponent]
public sealed class TestDriveTyreFx : MonoBehaviour
{
    private const float DesktopRate = 85f, QuestRate = 14f;   // puffs per second per fully smoking tyre

    private TestDriveVehicle vehicle;
    private ParticleSystem smoke;
    private Material smokeMaterial;
    private Texture2D puff;
    private bool quest;
    private readonly float[] debt = new float[4];

    /// <summary>Puffs emitted since the start, and alive now (for the checks).</summary>
    public int PuffsEmitted { get; private set; }
    public int SmokeAlive => smoke != null ? smoke.particleCount : 0;

    private void Start()
    {
        vehicle = GetComponent<TestDriveVehicle>();
        if (vehicle == null)
        {
            enabled = false;
            return;
        }
        quest = TestDriveLamps.Quest;
        BuildSmoke();
    }

    private void OnDestroy()
    {
        if (smoke != null) Destroy(smoke.gameObject);
        if (smokeMaterial != null) Destroy(smokeMaterial);
        if (puff != null) Destroy(puff);
    }

    private void OnDisable()
    {
        if (smoke != null) smoke.Clear(true);
        for (int i = 0; i < debt.Length; i++) debt[i] = 0f;
    }

    private void Update()
    {
        ModeKey();
        long probe = TestDriveTyreModel.ProbeBegin();
        Emit(Time.deltaTime);
        TestDriveTyreModel.ProbeEnd(probe, 2);
    }

    // ------------------------------------------------------------------ driving mode key

    private void ModeKey()
    {
        Keyboard keyboard = Keyboard.current;
        if (keyboard == null || !keyboard.mKey.wasPressedThisFrame) return;
        TestDriveManager manager = TestDriveManager.Instance;
        if (manager == null || !manager.TryGetDrive(out TestDriveVehicle driven, out Camera _, out bool xr) || driven != vehicle || xr) return;
        TestDriveHandlingAssist.Mode mode = TestDriveHandlingAssist.Cycle();
        if (vehicle.Dashboard != null)
            vehicle.Dashboard.Toast("Driving mode: " + TestDriveHandlingAssist.Name(mode) + ". " + TestDriveHandlingAssist.Description(mode), 2.5f);
    }

    // ------------------------------------------------------------------ smoke

    private void BuildSmoke()
    {
        Material asset = Resources.Load<Material>("TestDrive/Fx/CrashSmoke");
        if (asset != null) smokeMaterial = new Material(asset) { name = "Tyre Smoke" };
        else
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Particles/Unlit");
            if (shader == null) return;
            smokeMaterial = new Material(shader) { name = "Tyre Smoke" };
            smokeMaterial.SetFloat("_Surface", 1f);
            smokeMaterial.SetFloat("_Blend", 0f);
            smokeMaterial.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            smokeMaterial.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            smokeMaterial.SetFloat("_ZWrite", 0f);
            smokeMaterial.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            smokeMaterial.SetOverrideTag("RenderType", "Transparent");
            smokeMaterial.renderQueue = (int)RenderQueue.Transparent;
        }
        puff = PuffTexture();
        smokeMaterial.SetTexture("_BaseMap", puff);
        smokeMaterial.SetColor("_BaseColor", Color.white);

        var go = new GameObject("Tyre Smoke - " + name);
        smoke = go.AddComponent<ParticleSystem>();
        smoke.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        ParticleSystem.MainModule main = smoke.main;
        main.playOnAwake = false;
        main.loop = true;
        main.duration = 1f;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.startLifetime = quest ? new ParticleSystem.MinMaxCurve(1.2f, 1.7f) : new ParticleSystem.MinMaxCurve(2.2f, 3.2f);
        main.startSpeed = 0f;
        main.startSize = new ParticleSystem.MinMaxCurve(1f, 1.6f);
        main.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
        main.gravityModifier = -0.02f;
        main.maxParticles = quest ? 80 : 900;
        main.startColor = new Color(0.88f, 0.88f, 0.89f, quest ? 0.3f : 0.2f);
        ParticleSystem.EmissionModule emission = smoke.emission;
        emission.rateOverTime = 0f;
        ParticleSystem.ShapeModule shape = smoke.shape;
        shape.enabled = false;
        ParticleSystem.SizeOverLifetimeModule size = smoke.sizeOverLifetime;
        size.enabled = true;
        size.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.EaseInOut(0f, 0.5f, 1f, 3.6f));
        ParticleSystem.ColorOverLifetimeModule colour = smoke.colorOverLifetime;
        colour.enabled = true;
        var g = new Gradient();
        g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
            new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.1f), new GradientAlphaKey(0.55f, 0.5f), new GradientAlphaKey(0f, 1f) });
        colour.color = g;
        ParticleSystem.LimitVelocityOverLifetimeModule drag = smoke.limitVelocityOverLifetime;
        drag.enabled = true;
        drag.drag = 1.6f;
        drag.multiplyDragByParticleSize = false;
        if (!quest)
        {
            ParticleSystem.NoiseModule noise = smoke.noise;
            noise.enabled = true;
            noise.strength = 0.4f;
            noise.frequency = 0.5f;
            noise.scrollSpeed = 0.3f;
            noise.quality = ParticleSystemNoiseQuality.Low;
        }
        ParticleSystemRenderer r = go.GetComponent<ParticleSystemRenderer>();
        r.renderMode = ParticleSystemRenderMode.Billboard;
        r.sharedMaterial = smokeMaterial;
        r.shadowCastingMode = ShadowCastingMode.Off;
        r.receiveShadows = false;
        r.lightProbeUsage = LightProbeUsage.Off;
        r.reflectionProbeUsage = ReflectionProbeUsage.Off;
        r.sortingFudge = 20f;
        // Quest: a puff by the head may not fill the eye (each full-view alpha layer costs the whole eye buffer).
        r.maxParticleSize = quest ? 0.35f : 3f;
        smoke.Play();
    }

    private void Emit(float dt)
    {
        TestDriveTyreModel tyres = vehicle.Tyres;
        if (smoke == null || tyres == null || dt <= 0f) return;
        float rate = quest ? QuestRate : DesktopRate;
        int count = Mathf.Min(debt.Length, tyres.Wheels.Length);
        Vector3 carVelocity = vehicle.Body != null ? vehicle.Body.linearVelocity : Vector3.zero;
        for (int i = 0; i < count; i++)
        {
            TestDriveTyreModel.Wheel w = tyres.Wheels[i];
            if (!w.Grounded || w.Smoke <= 0.02f)
            {
                debt[i] = 0f;
                continue;
            }
            debt[i] += w.Smoke * rate * dt;
            while (debt[i] >= 1f)
            {
                debt[i] -= 1f;
                var p = new ParticleSystem.EmitParams
                {
                    position = w.Point + w.Normal * 0.25f + Random.insideUnitSphere * 0.15f,
                    velocity = carVelocity * 0.25f + w.Normal * Random.Range(0.4f, 1f) + Random.insideUnitSphere * 0.5f,
                    applyShapeToPosition = false
                };
                smoke.Emit(p, 1);
                PuffsEmitted++;
            }
        }
    }

    private static Texture2D PuffTexture()
    {
        const int size = 64;
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { name = "Tyre Smoke Puff", wrapMode = TextureWrapMode.Clamp };
        var pixels = new Color32[size * size];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float u = (x + 0.5f) / size * 2f - 1f, v = (y + 0.5f) / size * 2f - 1f;
            float r = Mathf.Sqrt(u * u + v * v);
            float noise = Mathf.PerlinNoise(x * 0.11f + 3.1f, y * 0.11f + 7.7f) * 0.5f + Mathf.PerlinNoise(x * 0.27f, y * 0.27f) * 0.5f;
            float a = Mathf.Pow(Mathf.Clamp01(1f - r), 1.6f);
            a *= Mathf.Lerp(0.35f, 1f, noise);
            pixels[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(Mathf.Clamp01(a) * 255f));
        }
        texture.SetPixels32(pixels);
        texture.Apply(false, true);
        return texture;
    }
}
