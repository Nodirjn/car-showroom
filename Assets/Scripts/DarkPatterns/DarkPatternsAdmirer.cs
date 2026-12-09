using UnityEngine;

/// <summary>
/// One pedestrian reacting to the visitor's car (DarkPatternsAdmirers picks them): the head and neck turn and
/// follow the car (yaw within 75 degrees, pitch within 20 up and 30 down, eased in and out); by a role fixed per
/// person some only look, some stop walking and turn towards it, some point, some raise a phone and take photos (a
/// flash at night, a bright screen by day). Strength (proximity, speed, engine) sets how fully they react. Applied in
/// LateUpdate after the gait or idle pose; the bones it turns are put back in the next Update, so the walking and
/// talking poses never drift. When the car has gone the person eases back, walks on and the component sleeps.
/// </summary>
[DefaultExecutionOrder(1100)]
public sealed class DarkPatternsAdmirer : MonoBehaviour
{
    private enum Role { Look, Stop, Point, Phone }

    private static Mesh cubeMesh;
    private static Material phoneBody, phoneScreen;
    private static MaterialPropertyBlock screenBlock;
    private static readonly int ColorId = Shader.PropertyToID("_Color");

    private Transform head, neck, upper, lower, hand;
    private ExteriorPedestrianAgent agent;
    private bool seated, agentPaused, applied;
    private Role role;
    private float strength, look, arm, photoTimer, screenFlash;
    private int countedDrive = -1;
    private Quaternion headRec, neckRec, upperRec, lowerRec, handRec;
    private float armLength = 0.55f;
    private Transform phone;
    private Renderer screen;
    private bool engaged;

    /// <summary>Set by the manager on each scan: still among the chosen.</summary>
    public bool Wanted { get; set; }
    /// <summary>False on a copy made from a reacting walker (its bones are not bound yet).</summary>
    public bool Bound => head != null;
    public float Strength => strength;
    public float Looking => look;
    public Vector3 HeadPosition => head != null ? head.position : transform.position;
    public bool HasPhoneUp => role == Role.Phone && arm > 0.6f;
    public bool Pointing => role == Role.Point && arm > 0.6f;
    public bool Stopped => agentPaused;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        cubeMesh = null;
        phoneBody = phoneScreen = null;
        screenBlock = null;
    }

    public bool Setup(TestDriveGait gait)
    {
        agent = GetComponent<ExteriorPedestrianAgent>();
        return Bind(gait.Head, gait.Neck, gait.RightUpperArm, gait.RightLowerArm, gait.RightHand, false);
    }

    public bool Setup(TestDriveIdlePerson person) =>
        Bind(person.Head, person.Neck, person.RightUpperArm, person.RightLowerArm, person.RightHand, person.Seated);

    private bool Bind(Transform h, Transform n, Transform u, Transform l, Transform r, bool sitting)
    {
        head = h; neck = n; upper = u; lower = l; hand = r;
        seated = sitting;
        if (head == null || neck == null || upper == null || lower == null || hand == null) return false;
        armLength = Vector3.Distance(upper.position, lower.position) + Vector3.Distance(lower.position, hand.position);
        // A role fixed per person: 30 % phone, 22 % point, 24 % stop and look, 24 % only look.
        uint hash = (uint)GetInstanceID() * 2654435761u;
        int roll = (int)((hash >> 8) % 100u);
        role = roll < 30 ? Role.Phone : roll < 52 ? Role.Point : roll < 76 ? Role.Stop : Role.Look;
        if (seated && role == Role.Stop) role = Role.Look;
        photoTimer = 0.6f + (hash % 7u) * 0.25f;
        enabled = false;
        return true;
    }

    public void Engage(float s)
    {
        strength = s;
        engaged = true;
        if (!enabled) enabled = true;
    }

    public void Disengage()
    {
        engaged = false;
        strength = 0f;
    }

    private void Update()
    {
        if (!applied) return;
        applied = false;
        if (head == null) return;
        head.localRotation = headRec;
        neck.localRotation = neckRec;
        upper.localRotation = upperRec;
        lower.localRotation = lowerRec;
        hand.localRotation = handRec;
    }

    private void LateUpdate()
    {
        if (head == null) { enabled = false; return; }
        float dt = Time.deltaTime;
        float wantLook = engaged ? Mathf.Clamp01(0.45f + strength * 1.5f) : 0f;
        look = Mathf.MoveTowards(look, wantLook, dt * (wantLook > look ? 1.8f : 0.9f));
        bool armRole = role == Role.Point || role == Role.Phone;
        float wantArm = engaged && armRole && strength > 0.2f && look > 0.4f ? 1f : 0f;
        arm = Mathf.MoveTowards(arm, wantArm, dt * 1.5f);

        // Walkers with a stopping role stand still while they watch; they walk on once the car has gone. Never on the
        // carriageway or a crossing: a disabled agent leaves ExteriorPedestrianAgent.Active, the only list traffic and
        // cyclists yield to, so a walker stopped there would be driven through (they keep walking and only look).
        if (agent != null)
        {
            bool stop = engaged && role != Role.Look && strength > 0.2f;
            if (stop && agent.enabled && !TestDriveStreetDressing.OnCarriageway(transform.position, 0.5f)) { agent.enabled = false; agentPaused = true; }
            else if (!stop && agentPaused && look < 0.25f) { agent.enabled = true; agentPaused = false; }
        }
        if (!engaged && look <= 0.001f && arm <= 0.001f)
        {
            Release();
            return;
        }
        if (look > 0.6f && countedDrive != DarkPatternsSession.Drives)
        {
            countedDrive = DarkPatternsSession.Drives;
            DarkPatternsSession.CountAdmirer(GetInstanceID());
        }
        Apply(dt);
    }

    private void Apply(float dt)
    {
        headRec = head.localRotation;
        neckRec = neck.localRotation;
        upperRec = upper.localRotation;
        lowerRec = lower.localRotation;
        handRec = hand.localRotation;
        applied = true;

        Vector3 target = DarkPatternsAdmirers.Target;
        Vector3 to = target - head.position;
        Vector3 flat = new Vector3(to.x, 0f, to.z);
        float flatLength = flat.magnitude;
        if (flatLength < 0.05f) return;
        flat /= flatLength;
        Vector3 up = Vector3.up;
        Vector3 body = transform.forward;
        body.y = 0f;
        if (body.sqrMagnitude < 1e-4f) body = flat;
        body.Normalize();

        // A stopped walker turns the body towards the car when it is well to the side; the head does the rest.
        if (agentPaused && Vector3.Angle(body, flat) > 50f)
        {
            Quaternion want = Quaternion.LookRotation(flat, up);
            transform.rotation = Quaternion.RotateTowards(transform.rotation, want, 70f * dt * look);
            body = transform.forward;
            body.y = 0f;
            body.Normalize();
        }

        float yaw = Mathf.Clamp(Vector3.SignedAngle(body, flat, up), -75f, 75f) * look;
        float pitch = Mathf.Clamp(Mathf.Atan2(-to.y, flatLength) * Mathf.Rad2Deg, -20f, 30f) * look;
        Vector3 side = Vector3.Cross(up, Quaternion.AngleAxis(yaw, up) * body);
        neck.rotation = Quaternion.AngleAxis(yaw * 0.35f, up) * Quaternion.AngleAxis(pitch * 0.35f, side) * neck.rotation;
        head.rotation = Quaternion.AngleAxis(yaw * 0.65f, up) * Quaternion.AngleAxis(pitch * 0.65f, side) * head.rotation;

        if (arm > 0.001f)
        {
            Vector3 lookRight = Vector3.Cross(up, flat);
            Vector3 shoulder = upper.position;
            Vector3 goal, pole;
            if (role == Role.Point)
            {
                Vector3 dir = (target - shoulder).normalized;
                goal = shoulder + dir * (armLength * 0.97f) + up * 0.04f;
                pole = -up - dir * 0.3f + lookRight * 0.3f;
            }
            else
            {
                // The phone up in front of the face, towards the car.
                goal = head.position + flat * (armLength * 0.55f) + lookRight * 0.05f - up * 0.04f;
                pole = -up + lookRight * 0.7f;
            }
            float e = Mathf.SmoothStep(0f, 1f, arm);
            SolveLimb(upper, lower, hand, Vector3.Lerp(hand.position, goal, e), pole);
        }
        UpdatePhone(flat, dt);
    }

    private void UpdatePhone(Vector3 flat, float dt)
    {
        bool show = role == Role.Phone && arm > 0.55f;
        if (show && phone == null) MakePhone();
        if (phone == null) return;
        if (phone.gameObject.activeSelf != show) phone.gameObject.SetActive(show);
        if (!show) return;
        // Held upright in the hand, the back to the car, the screen to the person.
        Vector3 at = hand.position + Vector3.up * 0.05f + flat * 0.02f;
        phone.SetPositionAndRotation(at, Quaternion.LookRotation(flat, Vector3.up));
        photoTimer -= dt;
        if (photoTimer <= 0f && arm > 0.95f && look > 0.8f)
        {
            photoTimer = 2.2f + Random.value * 2.5f;
            screenFlash = 1f;
            DarkPatternsSession.Photos++;
            if (DarkPatternsAdmirers.Night && !DarkPatternsSession.Quest && DarkPatternsAdmirers.Instance != null)
                DarkPatternsAdmirers.Instance.Flash(at + flat * 0.05f);
        }
        screenFlash = Mathf.MoveTowards(screenFlash, 0f, dt * 4f);
        float glow = 0.35f + 3.5f * screenFlash;
        screenBlock.SetColor(ColorId, new Color(0.55f * glow, 0.75f * glow, 1f * glow, 1f));
        screen.SetPropertyBlock(screenBlock);
    }

    private void MakePhone()
    {
        if (cubeMesh == null) cubeMesh = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
        if (phoneBody == null)
        {
            Shader lit = Shader.Find("Universal Render Pipeline/Lit");
            phoneBody = new Material(lit != null ? lit : Shader.Find("Standard")) { name = "Dark Patterns Phone" };
            if (phoneBody.HasProperty("_BaseColor")) phoneBody.SetColor("_BaseColor", new Color(0.03f, 0.03f, 0.035f));
            if (phoneBody.HasProperty("_Smoothness")) phoneBody.SetFloat("_Smoothness", 0.8f);
        }
        if (phoneScreen == null)
        {
            Shader glow = Resources.Load<Shader>("TestDriveGlow");
            phoneScreen = new Material(glow != null ? glow : Shader.Find("Universal Render Pipeline/Unlit")) { name = "Dark Patterns Phone Screen" };
            if (phoneScreen.HasProperty("_NearFade")) phoneScreen.SetFloat("_NearFade", 0.2f);
        }
        if (screenBlock == null) screenBlock = new MaterialPropertyBlock();
        var root = new GameObject("Admirer Phone").transform;
        root.SetParent(transform.parent, false);
        root.localScale = Vector3.one;
        var bodyObject = new GameObject("Body");
        bodyObject.transform.SetParent(root, false);
        bodyObject.transform.localScale = new Vector3(0.075f, 0.15f, 0.009f);
        bodyObject.AddComponent<MeshFilter>().sharedMesh = cubeMesh;
        MeshRenderer body = bodyObject.AddComponent<MeshRenderer>();
        body.sharedMaterial = phoneBody;
        body.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        var screenObject = new GameObject("Screen");
        screenObject.transform.SetParent(root, false);
        screenObject.transform.localPosition = new Vector3(0f, 0f, -0.0052f);
        screenObject.transform.localScale = new Vector3(0.066f, 0.138f, 0.001f);
        screenObject.AddComponent<MeshFilter>().sharedMesh = cubeMesh;
        screen = screenObject.AddComponent<MeshRenderer>();
        screen.sharedMaterial = phoneScreen;
        screen.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        phone = root;
    }

    private void Release()
    {
        if (agentPaused && agent != null) agent.enabled = true;
        agentPaused = false;
        if (phone != null) phone.gameObject.SetActive(false);
        enabled = false;
    }

    private void OnDisable()
    {
        if (phone != null) phone.gameObject.SetActive(false);
    }

    private void OnDestroy()
    {
        if (phone != null) Destroy(phone.gameObject);
    }

    private static void SolveLimb(Transform upperBone, Transform lowerBone, Transform end, Vector3 target, Vector3 pole)
    {
        Vector3 root = upperBone.position, toTarget = target - root;
        float a = Vector3.Distance(root, lowerBone.position), b = Vector3.Distance(lowerBone.position, end.position);
        if (a < 0.0001f || b < 0.0001f || toTarget.sqrMagnitude < 0.000001f) return;
        Vector3 axis = toTarget.normalized;
        float reach = Mathf.Clamp(toTarget.magnitude, Mathf.Abs(a - b) + 0.001f, (a + b) * 0.999f);
        float cos = Mathf.Clamp((a * a + reach * reach - b * b) / (2f * a * reach), -1f, 1f);
        Vector3 bend = Vector3.ProjectOnPlane(pole, axis).normalized;
        Vector3 middle = root + a * (cos * axis + Mathf.Sqrt(1f - cos * cos) * bend);
        upperBone.rotation = Quaternion.FromToRotation(lowerBone.position - root, middle - root) * upperBone.rotation;
        Vector3 tip = root + axis * reach;
        lowerBone.rotation = Quaternion.FromToRotation(end.position - lowerBone.position, tip - lowerBone.position) * lowerBone.rotation;
    }
}
