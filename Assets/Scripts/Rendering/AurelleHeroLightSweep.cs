using UnityEngine;

/// <summary>
/// The studio rig's rim spots ('Showroom Lighting/Showroom Rim Spot' and 'Showroom Rim Spot Right', either may be
/// missing) swing slowly round a vertical axis through the hero car's footprint (the centre of the contact shadow quad
/// 'Showroom Lighting/Aurelle Hero Studio/Hero Contact Shadow', else of the CarConcept renderers), both by the same
/// yaw (the pair turns together, keeping its spacing, so the two rims never stack into one double backlight),
/// yaw = 28 deg x sin(2 pi t / 26 s): the paint's highlights glide along the doors, the roof and the clam while the car
/// stands still. Each light keeps its authored aim relative to the car (position and
/// rotation turn together). The key light is never moved (it casts the desktop shadow). The lighting is Baked Indirect,
/// so only the rims' real-time direct light moves; the rims cast no shadows. Their short range (7 m, set by the render
/// setup) keeps their mirror image off the polished deck and tiles round the car's front half over the whole swing.
/// While <see cref="AurelleAmbientMotion.Paused"/> is set, and when disabled, the rims stand exactly on their authored
/// local transforms and the clock starts again from 0 (yaw 0: the motion resumes without a jump). A rendering helper
/// created by <see cref="AurelleAmbientMotion"/>; allocation-free per frame.
/// </summary>
[DisallowMultipleComponent]
public sealed class AurelleHeroLightSweep : MonoBehaviour
{
    /// <summary>Largest swing either side, degrees.</summary>
    public const float Amplitude = 28f;
    /// <summary>One full swing there and back, seconds.</summary>
    public const float Period = 26f;

    // Scene names (a contract with the render setup tool).
    private const string RimName = "Showroom Rim Spot";
    private const string RimRightName = "Showroom Rim Spot Right";
    private const string ContactShadowPath = "Aurelle Hero Studio/Hero Contact Shadow";
    private const string CarName = "CarConcept";
    private const int RimCount = 2;

    // Left rim, right rim: the swing's sign, the transform and its authored pose (local, restored exactly; world, the
    // swing's start).
    private static readonly float[] Signs = { 1f, 1f };
    private readonly Transform[] rims = new Transform[RimCount];
    private readonly Vector3[] authoredLocalPosition = new Vector3[RimCount];
    private readonly Quaternion[] authoredLocalRotation = new Quaternion[RimCount];
    private readonly Vector3[] authoredPosition = new Vector3[RimCount];
    private readonly Quaternion[] authoredRotation = new Quaternion[RimCount];
    private Vector3 pivot;
    private bool ready;
    private bool atAuthored = true;
    private float clock;

    /// <summary>The swing's vertical axis passes through this point (world).</summary>
    public Vector3 Pivot => pivot;

    /// <summary>The left rim's current swing in degrees (the right one swings by the same); 0 at rest.</summary>
    public float Yaw { get; private set; }

    /// <summary>True once the rims were found and their authored poses stored.</summary>
    public bool Ready => ready;

    /// <summary>0: the left rim, 1: the right rim; null where the scene has none.</summary>
    public Transform GetRim(int index) => index >= 0 && index < RimCount ? rims[index] : null;

    private void Start()
    {
        GameObject root = GameObject.Find(AurelleAmbientMotion.LightingRootName);
        Transform rig = root != null ? root.transform : null;
        if (rig != null)
        {
            rims[0] = rig.Find(RimName);
            rims[1] = rig.Find(RimRightName);
        }
        if ((rims[0] == null && rims[1] == null) || !TryFindPivot(rig, out pivot))
        {
            enabled = false;
            return;
        }
        for (int i = 0; i < RimCount; i++)
        {
            Transform rim = rims[i];
            if (rim == null) continue;
            rim.GetLocalPositionAndRotation(out authoredLocalPosition[i], out authoredLocalRotation[i]);
            rim.GetPositionAndRotation(out authoredPosition[i], out authoredRotation[i]);
        }
        ready = true;
        atAuthored = true;
        clock = 0f;
    }

    // The centre of the car's footprint: the contact shadow quad on the podium deck, else the car's renderers.
    private static bool TryFindPivot(Transform rig, out Vector3 centre)
    {
        Transform shadow = rig != null ? rig.Find(ContactShadowPath) : null;
        Renderer quad = shadow != null ? shadow.GetComponentInChildren<Renderer>(true) : null;
        if (quad != null)
        {
            Bounds box = quad.bounds;
            centre = box.extents.sqrMagnitude > 0f ? box.center : quad.transform.position;
            return true;
        }
        GameObject car = GameObject.Find(CarName);
        Renderer[] parts = car != null ? car.GetComponentsInChildren<Renderer>() : null;
        if (parts != null && parts.Length > 0)
        {
            Bounds box = parts[0].bounds;
            for (int i = 1; i < parts.Length; i++) box.Encapsulate(parts[i].bounds);
            centre = box.center;
            return true;
        }
        centre = default;
        return false;
    }

    private void LateUpdate()
    {
        if (!ready) return;
        if (AurelleAmbientMotion.Paused)
        {
            if (!atAuthored) Restore();
            return;
        }
        clock += Time.deltaTime;
        if (clock >= Period) clock -= Period;
        float yaw = Amplitude * Mathf.Sin(clock * (2f * Mathf.PI / Period));
        Yaw = yaw;
        for (int i = 0; i < RimCount; i++)
        {
            Transform rim = rims[i];
            if (rim == null) continue;
            Quaternion turn = Quaternion.AngleAxis(Signs[i] * yaw, Vector3.up);
            rim.SetPositionAndRotation(pivot + turn * (authoredPosition[i] - pivot), turn * authoredRotation[i]);
        }
        atAuthored = false;
    }

    private void OnDisable()
    {
        if (ready && !atAuthored) Restore();
    }

    // Every rim exactly on its authored local transform; the clock back at the swing's start.
    private void Restore()
    {
        for (int i = 0; i < RimCount; i++)
            if (rims[i] != null)
                rims[i].SetLocalPositionAndRotation(authoredLocalPosition[i], authoredLocalRotation[i]);
        atAuthored = true;
        clock = 0f;
        Yaw = 0f;
    }
}
