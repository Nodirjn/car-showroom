using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// A seated person in a car, made from one of the city's pedestrians: hips on the seat, back against the reclined
/// seat back, feet on the pedals and hands gripping the steering wheel's rim at about 9:15. The rim is measured from the
/// wheel's vertices (<see cref="TestDriveCabin.MeasureRim"/>); each hand's palm wraps the rim from outside with its
/// fingers curled round the tube (<see cref="TestDriveHandPose"/>), the arms reach it with a two-bone solve and the
/// wrist twist is shared with the forearm. The visitor's hands follow the wheel through full lock, letting go and
/// re-gripping one hand at a time (push-pull, hand over hand past 120 degrees), and let the rim slide through them when
/// it self-centres fast. In VR the hands follow the controllers and can grab the rim to steer
/// (<see cref="TestDriveWheelGrab"/>); with tracked hands only the forearms are shown. The visitor's head is hidden
/// while the camera is at the driver's eye. Traffic drivers sit behind their own car's steering wheel (found by
/// <see cref="TestDriveCabin"/>) in the same grip, posed once; a car without a recognisable cabin is left empty.
/// </summary>
[DefaultExecutionOrder(100)]   // after the vehicle's LateUpdate has turned the steering wheel
public sealed class TestDriveDriver : MonoBehaviour
{
    /// <summary>What drives the visitor's hands: the steering (desktop and gamepad), the VR controllers, or tracked hands.</summary>
    public enum Mode { Desktop, XrControllers, XrHands }

    private const float HomeAngle = 80f;          // 9:15, degrees from 12 o'clock
    private const float PalmForward = 15f;        // the palm turned slightly forward about the rim tangent
    private const float HandScale = 0.85f;        // the template's hands are 13% of its height; real hands about 11%
    private const float ClavicleProtraction = 10f;
    private const float SlipRate = 500f;          // deg/s of self-centring above which the rim slides through the hands
    private const float CrossOverTurn = 120f;     // past this the released hand crosses over the top
    private const float SlideMargin = 10f;        // a held hand goes at most this far past its window while the other re-grips

    private enum Grip { Held, Moving, Slip }

    private sealed class Arm
    {
        public float side;                 // +1 left, -1 right: palm normal = side * Cross(tangent, fingers)
        public float home, min, max;       // world angles: rest position and comfort window
        public float reachMin = -360f, reachMax = 360f;   // world angles the wrist reaches with the elbow still bent
        public float Low => Mathf.Max(min, reachMin);     // the comfort window within reach
        public float High => Mathf.Min(max, reachMax);
        public Transform clavicle, upper, lower, hand;
        public Quaternion upperBase, lowerBase, handBase;
        public Vector3 handScale = Vector3.one;
        public TestDriveHandPose pose;
        public Grip state;
        public float rimAngle;             // Held: where on the rim (turns with the wheel)
        public float angle;                // current world angle
        public float from, to, t, duration;
        public float curl = 1f;
        public int regrips;
    }

    private Transform car;
    private Transform hips, spine, neck, head;
    private Transform leftThigh, leftShin, leftFoot, leftToe, rightThigh, rightShin, rightFoot, rightToe;
    private readonly Arm left = new Arm { side = 1f, home = -HomeAngle, min = -170f, max = 35f };
    private readonly Arm right = new Arm { side = -1f, home = HomeAngle, min = -35f, max = 170f };
    private TestDriveVehicle vehicle;
    private TestDriveWheelGrab grab;
    private bool fingers;                          // both hands' finger chains were found
    private bool onWheel;                          // there is a rim to hold (visitor with a steering pivot, traffic)
    private TestDriveCabin.RimShape rim;
    private Quaternion pivotRest = Quaternion.identity; // the visitor's pivot local rotation at a straight wheel
    private Vector3 wheelCentre;                   // traffic: car space
    private Quaternion wheelFrame = Quaternion.identity; // traffic: car space
    private Vector3 staticLeftGrip, staticRightGrip; // car space, when there is no steering pivot
    private Vector3 headScale = Vector3.one;
    private bool hideHead;
    private float lastTurn, slipHold, smoothRate;
    private bool steerChecked;
    private Mode appliedMode = Mode.Desktop;

    /// <summary>The current mode of the visitor's hands (set from the VR rig each frame by the wheel grab).</summary>
    public Mode HandMode => appliedMode;

    /// <summary>True when the hands hold a measured rim (the visitor's car has a steering pivot).</summary>
    public bool HasRim => onWheel;

    /// <summary>The steering wheel's rim in world space now.</summary>
    public TestDriveHandPose.RimFrame RimNow => Frame();

    /// <summary>
    /// Set by the player when the visitor sits down: Desktop (keyboard, gamepad: the hands follow the steering) or,
    /// in VR, XrControllers with the rig's controllers and hand meshes (the wheel grab then switches between
    /// XrControllers and XrHands with the input modality).
    /// </summary>
    public void SetMode(Mode mode, TestDriveWheelGrab.Rig rig = null)
    {
        if (grab == null) return;
        if (mode == Mode.Desktop || rig == null) grab.End();
        else grab.Begin(rig);
    }

    /// <summary>World distance from wrist to middle knuckle of one hand (left when <paramref name="leftHand"/>).</summary>
    public float PalmLength(bool leftHand)
    {
        Arm arm = leftHand ? left : right;
        return arm.pose != null ? arm.pose.PalmLength : 0.09f;
    }

    // ------------------------------------------------------------------ templates

    private static readonly List<GameObject> templates = new List<GameObject>();
    private static Transform templateHolder;

    /// <summary>Copies a few of the scene's walking people (inactive, components stripped) while they are all there.</summary>
    public static void CollectTemplates()
    {
        if (templates.Count > 0) return;
        if (templateHolder == null)
        {
            var holderObject = new GameObject("Test Drive Driver Templates");
            holderObject.SetActive(false);
            templateHolder = holderObject.transform;
        }
        var sources = new List<Animator>();
        foreach (ExteriorPedestrianAgent agent in Object.FindObjectsByType<ExteriorPedestrianAgent>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            Animator animator = agent.GetComponentInChildren<Animator>(true);
            if (animator != null && agent.GetComponentInChildren<SkinnedMeshRenderer>(true) != null && HasHumanRig(animator)) sources.Add(animator);
            if (sources.Count >= 6) break;
        }
        if (sources.Count == 0)
        {
            foreach (Animator animator in Object.FindObjectsByType<Animator>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (animator.avatar == null || !animator.avatar.isHuman) continue;
                if (animator.GetComponentInChildren<SkinnedMeshRenderer>(true) == null) continue;
                sources.Add(animator);
                if (sources.Count >= 3) break;
            }
        }
        for (int i = 0; i < sources.Count; i++)
        {
            GameObject copy = Object.Instantiate(sources[i].gameObject, templateHolder);
            copy.name = "Driver Template " + i;
            Strip(copy);
            templates.Add(copy);
        }
    }

    private static bool HasHumanRig(Animator animator)
    {
        if (animator.avatar != null && animator.avatar.isHuman) return true;
        foreach (Transform t in animator.GetComponentsInChildren<Transform>(true))
            if (t.name == "Hips" || t.name.EndsWith(":Hips", System.StringComparison.Ordinal)) return true;
        return false;
    }

    private static void Strip(GameObject copy)
    {
        foreach (MonoBehaviour behaviour in copy.GetComponentsInChildren<MonoBehaviour>(true)) Object.DestroyImmediate(behaviour);
        foreach (Collider collider in copy.GetComponentsInChildren<Collider>(true)) Object.DestroyImmediate(collider);
        foreach (Rigidbody body in copy.GetComponentsInChildren<Rigidbody>(true)) Object.DestroyImmediate(body);
        foreach (LODGroup lod in copy.GetComponentsInChildren<LODGroup>(true)) Object.DestroyImmediate(lod);
        foreach (AudioSource audio in copy.GetComponentsInChildren<AudioSource>(true)) Object.DestroyImmediate(audio);
    }

    // ------------------------------------------------------------------ seating

    /// <summary>The visitor's body in the test car. Returns null when the scene has no people to copy.</summary>
    public static TestDriveDriver SeatVisitor(TestDriveVehicle vehicle)
    {
        CollectTemplates();
        if (templates.Count == 0 || vehicle.EyeAnchor == null) return null;
        Transform root = vehicle.transform;
        Vector3 eye = vehicle.EyeAnchor.localPosition;
        TestDriveDriver driver = Create(templates[0], root, "Driver Body");
        if (driver == null) return null;
        driver.vehicle = vehicle;
        string label = vehicle.Profile != null && !string.IsNullOrEmpty(vehicle.Profile.Key) ? vehicle.Profile.Key : vehicle.name;
        if (vehicle.SteeringPivot != null && driver.fingers)
        {
            Transform pivot = vehicle.SteeringPivot;
            driver.pivotRest = pivot.localRotation * Quaternion.Euler(0f, 0f, -vehicle.SteeringWheelAngle);
            driver.rim = MeasurePivotRim(pivot, driver.pivotRest);
            driver.onWheel = true;
            Vector3 column = vehicle.transform.InverseTransformDirection(
                (pivot.parent != null ? pivot.parent.rotation : Quaternion.identity) * driver.pivotRest * Vector3.forward);
            Debug.Log("[Test Drive] " + label + " rim Rc=" + F3(driver.rim.Rc) + " tube=" + F3(driver.rim.Tube) + " outer=" +
                      F3(driver.rim.Rout) + " plane=" + F3(driver.rim.PlaneOffset) + ", column yaw " +
                      F1(Mathf.Atan2(column.x, column.z) * Mathf.Rad2Deg) + " pitch " + F1(Mathf.Asin(Mathf.Clamp(-column.y, -1f, 1f)) * Mathf.Rad2Deg) +
                      " deg, bins " + RadiiText(driver.rim));
        }
        else
        {
            driver.staticLeftGrip = eye + new Vector3(-0.19f, -0.3f, 0.45f);
            driver.staticRightGrip = eye + new Vector3(0.19f, -0.3f, 0.45f);
            Debug.Log("[Test Drive] " + label + " has no steering pivot" + (driver.fingers ? "" : " or finger bones") + "; static hand grips");
        }
        driver.SeatAt(eye, vehicle.SeatCushion, label);
        if (driver.head != null)
        {
            driver.headScale = driver.head.localScale;
            driver.head.localScale = driver.headScale * 0.001f;
            driver.hideHead = true;
        }
        driver.WidenBounds();
        driver.grab = driver.gameObject.AddComponent<TestDriveWheelGrab>();
        driver.grab.Setup(vehicle, driver);
#if UNITY_EDITOR
        ListenForDiagnostics();
#endif
        return driver;
    }

    /// <summary>Puts a driver behind the steering wheel of every traffic car that has none yet.</summary>
    public static void PopulateTraffic()
    {
        CollectTemplates();
        if (templates.Count == 0) return;
        bool quest = QualitySettings.GetQualityLevel() <= 1 || Application.platform == RuntimePlatform.Android;
        int index = 0;
        foreach (ExteriorTrafficCarAgent agent in Object.FindObjectsByType<ExteriorTrafficCarAgent>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            Transform car = agent.transform;
            if (car.Find("Traffic Driver") != null) continue;
            var renderers = CarRenderers(car);
            Bounds local;
            if (!LocalBounds(car, renderers, out local) || local.size.z < 3f || local.size.x < 1.4f) continue;
            // The model's own steering wheel and seat; a car without a recognisable cabin stays without a driver
            // rather than getting one guessed onto its roof.
            TestDriveCabin.Layout layout = TestDriveCabin.ForTraffic(car, renderers, local);
            if (layout == null) continue;
            TestDriveDriver driver = Create(templates[index++ % templates.Count], car, "Traffic Driver");
            if (driver == null) continue;
            TestDriveCabin.SteeringWheel wheel = layout.wheel;
            Quaternion frame = Quaternion.LookRotation(wheel.axis, Vector3.up);
            if (driver.fingers)
            {
                driver.wheelCentre = wheel.centre;
                driver.wheelFrame = frame;
                driver.rim = wheel.rim.Rc > 0.05f ? wheel.rim : TestDriveCabin.RimShape.Round(wheel.radius);
                driver.onWheel = true;
            }
            else
            {
                float r = wheel.radius;
                driver.staticLeftGrip = wheel.centre + frame * new Vector3(-r * 0.94f, r * 0.34f, -0.02f);
                driver.staticRightGrip = wheel.centre + frame * new Vector3(r * 0.94f, r * 0.34f, -0.02f);
            }
            driver.SeatAt(layout.eye, layout.cushion, null);
            // Last check: the head must be inside the cabin.
            Vector3 headLocal = car.InverseTransformPoint(driver.head != null ? driver.head.position : driver.neck.position);
            if (headLocal.y > local.max.y - 0.04f || headLocal.y < local.min.y + 0.5f)
            {
                Debug.LogWarning("[Test Drive] Driver did not fit in " + car.name + "; left empty.");
                Object.Destroy(driver.gameObject);
                continue;
            }
            driver.WidenBounds();
            driver.enabled = false;   // static pose: nothing to update per frame
            foreach (SkinnedMeshRenderer skin in driver.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                skin.shadowCastingMode = quest ? UnityEngine.Rendering.ShadowCastingMode.Off : UnityEngine.Rendering.ShadowCastingMode.On;
            LODGroup lod = driver.gameObject.AddComponent<LODGroup>();
            lod.SetLODs(new[] { new LOD(quest ? 0.03f : 0.012f, driver.GetComponentsInChildren<Renderer>(true)) });
            lod.RecalculateBounds();
        }
    }

    // The visitor's rim, measured in the steering pivot's rest frame from every mesh under the pivot (at most 12k
    // vertices, by a uniform stride).
    private static TestDriveCabin.RimShape MeasurePivotRim(Transform pivot, Quaternion restLocal)
    {
        var filters = pivot.GetComponentsInChildren<MeshFilter>(true);
        int total = 0;
        foreach (MeshFilter filter in filters)
            if (filter.sharedMesh != null && filter.sharedMesh.isReadable) total += filter.sharedMesh.vertexCount;
        if (total == 0) return TestDriveCabin.RimShape.Round(0.18f);
        int stride = Mathf.Max(1, Mathf.CeilToInt(total / 12000f));
        // Pivot space with the wheel straight: rest rotation about the pivot's position.
        Transform parent = pivot.parent;
        Quaternion restWorld = (parent != null ? parent.rotation : Quaternion.identity) * restLocal;
        Matrix4x4 toRest = Matrix4x4.TRS(pivot.position, restWorld, pivot.lossyScale).inverse;
        var points = new List<Vector3>(Mathf.Min(total, 12000) + 8);
        int counter = 0;
        foreach (MeshFilter filter in filters)
        {
            Mesh mesh = filter.sharedMesh;
            if (mesh == null || !mesh.isReadable) continue;
            Matrix4x4 m = toRest * filter.transform.localToWorldMatrix;
            Vector3[] vertices = mesh.vertices;
            for (int i = 0; i < vertices.Length; i++, counter++)
                if (counter % stride == 0) points.Add(m.MultiplyPoint3x4(vertices[i]));
        }
        return TestDriveCabin.MeasureRim(points, Vector3.zero, Vector3.forward);
    }

    private static List<MeshRenderer> CarRenderers(Transform car)
    {
        var list = new List<MeshRenderer>();
        foreach (MeshRenderer renderer in car.GetComponentsInChildren<MeshRenderer>())
        {
            if (TestDriveWheelRig.IsWheelPart(renderer.transform, car)) continue;
            bool skip = false;
            for (Transform t = renderer.transform; t != null && t != car; t = t.parent)
                if (t.name.Contains("Wheel") || t.name == "Traffic Driver") { skip = true; break; }
            if (!skip) list.Add(renderer);
        }
        return list;
    }

    /// <summary>
    /// Seats the person for an eye point and seat cushion (car space): hips sunk a little into the cushion, the head
    /// joint 8 cm under and 7 cm behind the eye, the back reclined 14 degrees, a 1.75 m person. When the hands cannot
    /// reach the rim comfortably (beyond 0.93 of the arm's length) the body slides up to 4 cm forward, then the arms
    /// are lengthened by at most 10%.
    /// </summary>
    private void SeatAt(Vector3 eye, float cushion, string label)
    {
        const float torsoLength = 0.58f, recline = 14f;
        Vector3 headAt = eye + new Vector3(0f, -0.08f, -0.07f);
        float hipY = Mathf.Min(float.IsNaN(cushion) ? eye.y - 0.6f : Mathf.Max(cushion + 0.05f, eye.y - 0.66f), eye.y - 0.56f);
        var hip = new Vector3(eye.x, hipY, headAt.z + Mathf.Sin(recline * Mathf.Deg2Rad) * torsoLength);
        Pose(hip, torsoLength, recline);
        float shift = 0f, stretchLeft = 1f, stretchRight = 1f;
        if (onWheel) ReachGuard(out shift, out stretchLeft, out stretchRight);
        if (onWheel) ReachLimits();
        ResetHands();
        Arms();
        if (label != null && onWheel)
        {
            TestDriveHandPose.RimFrame frame = Frame();
            float dl, tl, dr, tr;
            left.pose.Contact(frame, out dl, out tl);
            right.pose.Contact(frame, out dr, out tr);
            bool thumbL = left.pose.ThumbOnPalmSide(out float dotL), thumbR = right.pose.ThumbOnPalmSide(out float dotR);
            Debug.Log("[Test Drive] " + label + " arms elbow L=" + F1(ElbowAngle(left)) + " R=" + F1(ElbowAngle(right)) +
                      " deg, shoulder-wrist L=" + F3(Vector3.Distance(left.upper.position, left.hand.position)) + " R=" +
                      F3(Vector3.Distance(right.upper.position, right.hand.position)) + " m, arm L=" + F3(ArmLength(left)) +
                      " m, body shift " + F3(shift) + " m, stretch L=" + F3(stretchLeft) + " R=" + F3(stretchRight) +
                      "; distal joints from the tube axis L=" + F3(dl) + " R=" + F3(dr) + " m, fingertips L=" + F3(tl) +
                      " R=" + F3(tr) + " m (limit " + F3(frame.Tube + 0.012f) + "); reach windows L " + F1(left.Low) + ".." + F1(left.High) + " R " +
                      F1(right.Low) + ".." + F1(right.High) + " deg; thumb on palm side " + thumbL + "/" + thumbR +
                      " (" + F3(dotL) + "/" + F3(dotR) + "), palm " + F3(left.pose.PalmLength) + " m; shoulders from the rim centre L " +
                      InWheel(frame, left.upper.position) + " R " + InWheel(frame, right.upper.position) + ", eye " +
                      InWheel(frame, vehicle != null && vehicle.EyeAnchor != null ? vehicle.EyeAnchor.position : car.TransformPoint(eye)) + " (right, up, along the column)");
        }
    }

    private static string InWheel(in TestDriveHandPose.RimFrame frame, Vector3 point)
    {
        Vector3 q = point - frame.centre;
        return "(" + F3(Vector3.Dot(q, frame.right)) + ", " + F3(Vector3.Dot(q, frame.up)) + ", " + F3(Vector3.Dot(q, frame.normal)) + ")";
    }

    private void WidenBounds()
    {
        foreach (SkinnedMeshRenderer skin in GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            Transform bone = skin.rootBone != null ? skin.rootBone : skin.transform;
            skin.localBounds = new Bounds(Vector3.zero, Vector3.one * (2.5f / Mathf.Max(0.0001f, bone.lossyScale.x)));
            skin.updateWhenOffscreen = false;
        }
    }

    private static bool LocalBounds(Transform root, List<MeshRenderer> renderers, out Bounds bounds)
    {
        bounds = new Bounds();
        bool found = false;
        Matrix4x4 toLocal = root.worldToLocalMatrix;
        foreach (MeshRenderer renderer in renderers)
        {
            MeshFilter filter = renderer.GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null) continue;
            Bounds b = TestDriveWheelRig.CarBox(toLocal * renderer.transform.localToWorldMatrix, filter.sharedMesh.bounds);
            if (!found) { bounds = b; found = true; }
            else bounds.Encapsulate(b);
        }
        return found;
    }

    private static TestDriveDriver Create(GameObject template, Transform parent, string name)
    {
        GameObject person = Object.Instantiate(template, templateHolder);
        person.name = name;
        Transform t = person.transform;
        t.SetParent(parent, false);
        t.localPosition = Vector3.zero;
        t.localRotation = Quaternion.identity;
        person.SetActive(true);
        TestDriveDriver driver = person.AddComponent<TestDriveDriver>();
        driver.car = parent;
        if (!driver.Bind()) { Object.Destroy(person); return null; }
        return driver;
    }

    private bool Bind()
    {
        Animator animator = GetComponent<Animator>();
        if (animator == null) animator = GetComponentInChildren<Animator>(true);
        Animator human = null;
        if (animator != null)
        {
            animator.enabled = true;
            if (animator.isHuman) human = animator;
        }
        hips = Bone(human, HumanBodyBones.Hips, "Hips");
        spine = Bone(human, HumanBodyBones.Spine, "Spine");
        neck = Bone(human, HumanBodyBones.Neck, "Neck");
        head = Bone(human, HumanBodyBones.Head, "Head");
        left.clavicle = Bone(human, HumanBodyBones.LeftShoulder, "LeftShoulder");
        left.upper = Bone(human, HumanBodyBones.LeftUpperArm, "LeftArm");
        left.lower = Bone(human, HumanBodyBones.LeftLowerArm, "LeftForeArm");
        left.hand = Bone(human, HumanBodyBones.LeftHand, "LeftHand");
        right.clavicle = Bone(human, HumanBodyBones.RightShoulder, "RightShoulder");
        right.upper = Bone(human, HumanBodyBones.RightUpperArm, "RightArm");
        right.lower = Bone(human, HumanBodyBones.RightLowerArm, "RightForeArm");
        right.hand = Bone(human, HumanBodyBones.RightHand, "RightHand");
        leftThigh = Bone(human, HumanBodyBones.LeftUpperLeg, "LeftUpLeg");
        leftShin = Bone(human, HumanBodyBones.LeftLowerLeg, "LeftLeg");
        leftFoot = Bone(human, HumanBodyBones.LeftFoot, "LeftFoot");
        leftToe = Bone(human, HumanBodyBones.LeftToes, "LeftToeBase");
        rightThigh = Bone(human, HumanBodyBones.RightUpperLeg, "RightUpLeg");
        rightShin = Bone(human, HumanBodyBones.RightLowerLeg, "RightLeg");
        rightFoot = Bone(human, HumanBodyBones.RightFoot, "RightFoot");
        rightToe = Bone(human, HumanBodyBones.RightToes, "RightToeBase");
        bool ok = hips != null && spine != null && neck != null && leftThigh != null && rightThigh != null &&
                  leftShin != null && rightShin != null && leftFoot != null && rightFoot != null &&
                  left.upper != null && left.lower != null && left.hand != null && right.upper != null && right.lower != null && right.hand != null;
        if (ok)
        {
            // Fingers in the bind pose, then the hands down to a real hand's size.
            left.pose = TestDriveHandPose.Bind(human, left.hand, true);
            right.pose = TestDriveHandPose.Bind(human, right.hand, false);
            fingers = left.pose != null && right.pose != null;
            left.hand.localScale *= HandScale;
            right.hand.localScale *= HandScale;
            left.handScale = left.hand.localScale;
            right.handScale = right.hand.localScale;
        }
        if (animator != null) animator.enabled = false;
        return ok;
    }

    private Transform Bone(Animator human, HumanBodyBones bone, string mixamoName)
    {
        Transform found = human != null ? human.GetBoneTransform(bone) : null;
        if (found != null) return found;
        foreach (Transform t in GetComponentsInChildren<Transform>(true))
            if (t.name == mixamoName || t.name.EndsWith(":" + mixamoName, System.StringComparison.Ordinal)) return t;
        return null;
    }

    /// <summary>Scales the person to <paramref name="torsoLength"/> (hips to head joint), sits the hips at
    /// <paramref name="hipPoint"/> (car space) and solves the torso and legs; the arms keep their rest pose as the base
    /// of every later solve, with the shoulders drawn slightly forward.</summary>
    private void Pose(Vector3 hipPoint, float torsoLength, float recline)
    {
        Vector3 right = car.right, up = car.up, forward = car.forward;
        Transform top = head != null ? head : neck;
        float torso = Vector3.Distance(hips.position, top.position);
        if (torso > 1e-5f) transform.localScale *= torsoLength / torso;

        // Pelvis square to the car, tipped back with the seat.
        Vector3 across = rightThigh.position - leftThigh.position;
        hips.rotation = Quaternion.FromToRotation(across, right) * hips.rotation;
        Vector3 spineUp = Vector3.ProjectOnPlane(spine.position - hips.position, right);
        if (spineUp.sqrMagnitude > 1e-6f)
            hips.rotation = Quaternion.FromToRotation(spineUp, Quaternion.AngleAxis(-recline * 0.6f, right) * up) * hips.rotation;
        transform.position += car.TransformPoint(hipPoint) - hips.position;

        // Back against the seat back, head upright.
        Vector3 back = Quaternion.AngleAxis(-recline, right) * up;
        spine.rotation = Quaternion.FromToRotation(neck.position - spine.position, back) * spine.rotation;
        if (head != null)
            neck.rotation = Quaternion.FromToRotation(head.position - neck.position, Quaternion.AngleAxis(-4f, right) * up) * neck.rotation;

        // Legs out to the pedals, knees up and a little apart.
        Leg(leftThigh, leftShin, leftFoot, leftToe, -1f, forward, up, right);
        Leg(rightThigh, rightShin, rightFoot, rightToe, 1f, forward, up, right);

        // Shoulders a little forward, toward the wheel.
        if (onWheel)
        {
            Transform l = this.left.clavicle, r = this.right.clavicle;
            if (l != null) l.rotation = Quaternion.AngleAxis(ClavicleProtraction, up) * l.rotation;
            if (r != null) r.rotation = Quaternion.AngleAxis(-ClavicleProtraction, up) * r.rotation;
        }

        // The arms' rest pose: the base every solve starts from.
        foreach (Arm arm in Both)
        {
            arm.upperBase = arm.upper.localRotation;
            arm.lowerBase = arm.lower.localRotation;
            arm.handBase = arm.hand.localRotation;
        }
    }

    private Arm[] both;
    private Arm[] Both => both ?? (both = new[] { left, right });

    private void Leg(Transform thigh, Transform shin, Transform foot, Transform toe, float side, Vector3 forward, Vector3 up, Vector3 right)
    {
        float length = Vector3.Distance(thigh.position, shin.position) + Vector3.Distance(shin.position, foot.position);
        Vector3 reach = Quaternion.AngleAxis(6f, right) * forward;    // thighs along the cushion, shins down to the pedals
        Vector3 ankle = thigh.position + reach * (0.88f * length) + right * (side * 0.04f);
        SolveLimb(thigh, shin, foot, ankle, up * 1.2f + forward * 0.4f + right * (side * 0.25f), true);
        if (toe != null)
            foot.rotation = Quaternion.FromToRotation(toe.position - foot.position, (forward + up * 0.45f).normalized) * foot.rotation;
    }

    // Too far from the rim at 9:15: slide the body forward (at most 4 cm), then lengthen the arms (at most 10%).
    private void ReachGuard(out float shift, out float stretchLeft, out float stretchRight)
    {
        shift = 0f;
        stretchLeft = stretchRight = 1f;
        TestDriveHandPose.RimFrame frame = Frame();
        float excess = Mathf.Max(ReachExcess(left, frame), ReachExcess(right, frame));
        if (excess > 0f)
        {
            Vector3 toWheel = Vector3.ProjectOnPlane(frame.centre - left.upper.position, car.up).normalized;
            float along = Mathf.Max(0.5f, Vector3.Dot(toWheel, car.forward));
            shift = Mathf.Min(0.04f, excess / along);
            transform.position += car.forward * shift;
        }
        stretchLeft = Stretch(left, frame);
        stretchRight = Stretch(right, frame);
    }

    private float ReachExcess(Arm arm, in TestDriveHandPose.RimFrame frame)
    {
        Vector3 wrist, f, t;
        Quaternion rotation;
        RimTarget(arm, frame, arm.home, 0f, out wrist, out f, out t, out rotation);
        return Vector3.Distance(arm.upper.position, wrist) - 0.93f * ArmLength(arm);
    }

    private float Stretch(Arm arm, in TestDriveHandPose.RimFrame frame)
    {
        float excess = ReachExcess(arm, frame);
        if (excess <= 0f) return 1f;
        float length = ArmLength(arm);
        float k = Mathf.Min(1.1f, (excess + 0.93f * length) / (0.93f * length));
        arm.lower.localPosition *= k;
        arm.hand.localPosition *= k;
        return k;
    }

    // How far round the rim each hand reaches from its rest place with the elbow still a little bent (shoulder to wrist
    // at most 0.985 of the arm, an elbow of about 160 degrees, the wrists-on-top-of-the-wheel seat test): the comfort
    // windows end there, so a hand carried across the top never drags a locked-straight arm across the wheel.
    private void ReachLimits()
    {
        TestDriveHandPose.RimFrame frame = Frame();
        frame.turn = 0f;
        foreach (Arm arm in Both)
        {
            float limit = 0.985f * ArmLength(arm);
            arm.reachMin = arm.home;
            arm.reachMax = arm.home;
            for (float a = arm.home; a >= arm.min - SlideMargin; a -= 5f)
            {
                if (WristDistance(arm, frame, a) > limit) break;
                arm.reachMin = a;
            }
            for (float a = arm.home; a <= arm.max + SlideMargin; a += 5f)
            {
                if (WristDistance(arm, frame, a) > limit) break;
                arm.reachMax = a;
            }
        }
    }

    private float WristDistance(Arm arm, in TestDriveHandPose.RimFrame frame, float worldAngle)
    {
        Vector3 wrist, f, t;
        Quaternion rotation;
        RimTarget(arm, frame, worldAngle, 0f, out wrist, out f, out t, out rotation);
        return Vector3.Distance(arm.upper.position, wrist);
    }

    private static float ArmLength(Arm arm) =>
        Vector3.Distance(arm.upper.position, arm.lower.position) + Vector3.Distance(arm.lower.position, arm.hand.position);

    private static float ElbowAngle(Arm arm) =>
        Vector3.Angle(arm.upper.position - arm.lower.position, arm.hand.position - arm.lower.position);

    // ------------------------------------------------------------------ hands

    /// <summary>The rim in world space now: the visitor's steering pivot (turned by the vehicle) or the traffic car's
    /// wheel (straight).</summary>
    private TestDriveHandPose.RimFrame Frame()
    {
        var frame = new TestDriveHandPose.RimFrame { shape = rim };
        Quaternion rest;
        Vector3 centre;
        if (vehicle != null && vehicle.SteeringPivot != null)
        {
            Transform pivot = vehicle.SteeringPivot;
            rest = (pivot.parent != null ? pivot.parent.rotation : Quaternion.identity) * pivotRest;
            centre = pivot.position;
            frame.scale = Mathf.Abs(pivot.lossyScale.x);
            frame.turn = -vehicle.SteeringWheelAngle;
#if UNITY_EDITOR
            if (!float.IsNaN(diagTurn)) frame.turn = diagTurn;
#endif
        }
        else
        {
            rest = car.rotation * wheelFrame;
            centre = car.TransformPoint(wheelCentre);
            frame.scale = Mathf.Abs(car.lossyScale.x);
        }
        frame.right = rest * Vector3.right;
        frame.up = rest * Vector3.up;
        frame.normal = rest * Vector3.forward;
        frame.centre = centre + frame.normal * (rim.PlaneOffset * frame.scale);
        return frame;
    }

    // Where the wrist goes and how the hand turns to hold the rim at a world angle: the palm on the rim's outer side
    // facing in, fingers along the line from the shoulder (square to the rim, turned 15 degrees forward), index toward
    // 12 o'clock. Lift (0..1) raises the hand off the rim toward the driver and outward, for a re-grip.
    private void RimTarget(Arm arm, in TestDriveHandPose.RimFrame frame, float worldAngle, float lift, out Vector3 wrist,
        out Vector3 f, out Vector3 t, out Quaternion rotation)
    {
        float s = frame.scale;
        Vector3 grip = frame.Point(worldAngle, 0.02f * lift * s, -0.035f * lift * s);
        t = frame.Tangent(worldAngle) * arm.side;
        f = Vector3.ProjectOnPlane(grip - arm.upper.position, t);
        if (f.sqrMagnitude < 1e-8f) f = frame.normal;
        f = Quaternion.AngleAxis(-arm.side * PalmForward, t) * f.normalized;
        Vector3 p = arm.side * Vector3.Cross(t, f);
        wrist = grip - f * (0.8f * arm.pose.PalmLength) - p * (frame.Tube + 0.015f * s);
        rotation = Quaternion.LookRotation(f, t) * arm.pose.HandOffset;
    }

    private Vector3 Pole(Arm arm, float crossing)
    {
        return -car.up - 0.4f * arm.side * car.right - 0.1f * car.forward + car.up * (0.6f * crossing);
    }

    // How far the hand has crossed to the other side of 12 o'clock (0..1): the elbow rises to reach over.
    private static float Crossing(Arm arm)
    {
        float a = Mathf.DeltaAngle(0f, arm.angle);
        return Mathf.Clamp01(Mathf.Sign(arm.home) * -a / 30f);
    }

    private void OnRim(Arm arm, in TestDriveHandPose.RimFrame frame, float worldAngle, float lift, float curl)
    {
        Vector3 wrist, f, t;
        Quaternion rotation;
        RimTarget(arm, frame, worldAngle, lift, out wrist, out f, out t, out rotation);
        Reach(arm, wrist, Pole(arm, Crossing(arm)), rotation);
        arm.pose.Pose(curl, lift < 0.15f, frame, lift > 0f ? float.NaN : worldAngle);
    }

    // Two-bone solve to the wrist, the hand turned as asked, half of its twist about the forearm moved into the
    // forearm (the rig has no twist bones; this keeps the wrist from wringing like a candy wrapper).
    private static void Reach(Arm arm, Vector3 wrist, Vector3 pole, Quaternion handRotation)
    {
        arm.upper.localRotation = arm.upperBase;
        arm.lower.localRotation = arm.lowerBase;
        arm.hand.localRotation = arm.handBase;
        SolveLimb(arm.upper, arm.lower, arm.hand, wrist, pole, false);
        arm.hand.rotation = handRotation;
        Quaternion deviation = arm.hand.localRotation * Quaternion.Inverse(arm.handBase);
        Vector3 axis = Quaternion.Inverse(arm.lower.rotation) * (arm.hand.position - arm.lower.position);
        if (axis.sqrMagnitude < 1e-10f) return;
        axis.Normalize();
        Vector3 v = new Vector3(deviation.x, deviation.y, deviation.z);
        Vector3 along = Vector3.Dot(v, axis) * axis;
        var twist = new Quaternion(along.x, along.y, along.z, deviation.w);
        float length = Mathf.Sqrt(twist.x * twist.x + twist.y * twist.y + twist.z * twist.z + twist.w * twist.w);
        if (length < 1e-6f) return;
        twist = new Quaternion(twist.x / length, twist.y / length, twist.z / length, twist.w / length);
        arm.lower.localRotation = arm.lower.localRotation * Quaternion.Slerp(Quaternion.identity, twist, 0.5f);
        arm.hand.rotation = handRotation;
    }

    /// <summary>The wrist's remaining twist about the forearm (degrees): a check against candy-wrapper wrists.</summary>
    private static float WristTwist(Arm arm)
    {
        Quaternion deviation = arm.hand.localRotation * Quaternion.Inverse(arm.handBase);
        Vector3 axis = (Quaternion.Inverse(arm.lower.rotation) * (arm.hand.position - arm.lower.position)).normalized;
        float along = Vector3.Dot(new Vector3(deviation.x, deviation.y, deviation.z), axis);
        float degrees = Mathf.Abs(2f * Mathf.Atan2(along, deviation.w) * Mathf.Rad2Deg);
        return degrees > 180f ? 360f - degrees : degrees;
    }

    private void ResetHands()
    {
        float turn = onWheel ? Frame().turn : 0f;
        foreach (Arm arm in Both)
        {
            arm.state = Grip.Held;
            arm.angle = arm.home;
            arm.rimAngle = arm.home - turn;
            arm.curl = 1f;
        }
        lastTurn = turn;
        slipHold = 0f;
        smoothRate = 0f;
    }

    private void OnEnable()
    {
        if (car != null && onWheel && left.pose != null) ResetHands();
    }

    private void Arms()
    {
        if (!onWheel)
        {
            StaticArms();
            return;
        }
        TestDriveHandPose.RimFrame frame = Frame();
        foreach (Arm arm in Both) OnRim(arm, frame, arm.angle, 0f, arm.curl);
    }

    private void LateUpdate()
    {
        if (vehicle == null) return;
#if UNITY_EDITOR
        if (diagRequested && !diagDone && onWheel)
        {
            diagDone = true;
            diagRoutine = Diagnostics();
        }
        if (diagRoutine != null)
        {
            bool more;
            try { more = diagRoutine.MoveNext(); }
            catch (System.Exception e) { Debug.LogWarning("[P1 diag] failed: " + e); more = false; }
            if (more) return;
            diagRoutine = null;
            EndDiagnostics();
        }
#endif
        UpdateHead();
        if (!onWheel) return;   // static grips, posed once
        Mode mode = grab != null && grab.isActiveAndEnabled ? grab.Mode : Mode.Desktop;
        if (mode != appliedMode) SwitchMode(mode);
        TestDriveHandPose.RimFrame frame = Frame();
        float dt = Mathf.Max(Time.deltaTime, 1e-4f);
        if (mode == Mode.XrHands) TrackedHands(frame);
        else if (mode == Mode.XrControllers) Controllers(frame);
        else
        {
            // Steering input held: the visitor turns the wheel (it is not self-centring through loose hands).
            TestDriveInput input = TestDriveInput.Current;
            bool steering = input != null && Mathf.Abs(TestDriveInput.Read(input.Steer)) > 0.1f;
            StepHands(frame.turn, dt, steering);
            PoseHands(frame);
        }
        if (!steerChecked && Mathf.Abs(vehicle.SteerAngle) > 3f && Mathf.Abs(frame.turn) > 10f)
        {
            // Once per car: steering right (positive road angle) must turn the wheel clockwise (growing thetaCW).
            steerChecked = true;
            Debug.Log("[Test Drive] " + (vehicle.Profile != null ? vehicle.Profile.Key : vehicle.name) + " steering check: road wheels " +
                      F1(vehicle.SteerAngle) + " deg (right positive), wheel clockwise " + F1(frame.turn) + " deg: " +
                      (Mathf.Sign(vehicle.SteerAngle) == Mathf.Sign(frame.turn) ? "consistent" : "INVERTED"));
        }
        lastTurn = frame.turn;
    }

    private void PoseHands(in TestDriveHandPose.RimFrame frame)
    {
        foreach (Arm arm in Both)
        {
            float lift = arm.state == Grip.Moving ? Mathf.Sin(Mathf.PI * Mathf.Clamp01(arm.t / arm.duration)) : 0f;
            OnRim(arm, frame, arm.angle, lift, arm.curl);
        }
    }

    // ------------------------------------------------------------------ following the wheel (desktop, gamepad)

    /// <summary>
    /// Per hand: Held keeps its place on the rim; leaving its comfort window (left -170..35, right -35..170 degrees,
    /// narrowed to what the arm reaches with the elbow bent, see <see cref="ReachLimits"/>) while the other hand holds,
    /// it lets go and re-grips upstream of its rest place (push-pull), or past 120 degrees of lock crosses over the top
    /// toward 30 degrees on the other side, as far as it reaches (hand over hand). Never both at once: the hand
    /// further out goes first; while the other hand is in the air, a held hand carried more than 10 degrees past its
    /// window lets the rim slide through it (so a fast lock-to-lock never drags an arm across the body). When the wheel
    /// self-centres (no steering input, the wheel not held) faster than 500 deg/s, the rim slides through loosened hands
    /// that stay near their rest places. <paramref name="steering"/>: the visitor is turning the wheel.
    /// </summary>
    private void StepHands(float turn, float dt, bool steering)
    {
        float rate = (turn - lastTurn) / dt;
        // The wheel moves in fixed steps (90 Hz) under a free frame rate: smooth the rate for the decisions.
        smoothRate = Mathf.Lerp(smoothRate, rate, 1f - Mathf.Exp(-dt / 0.05f));
        bool centring = !steering && (vehicle == null || !vehicle.WheelHeld) && Mathf.Abs(turn) < Mathf.Abs(lastTurn) &&
                        Mathf.Abs(smoothRate) > SlipRate;
        slipHold = centring ? 0.1f : slipHold - dt;
        bool slip = slipHold > 0f;
        bool leftAir = left.state == Grip.Moving, rightAir = right.state == Grip.Moving;   // at the start of this step
        foreach (Arm arm in Both)
        {
            switch (arm.state)
            {
                case Grip.Held:
                    arm.angle = arm.rimAngle + turn;
                    bool sliding = false;
                    if (arm == left ? rightAir : leftAir)
                    {
                        float low = Mathf.Max(arm.min - SlideMargin, arm.reachMin), high = Mathf.Min(arm.max + SlideMargin, arm.reachMax);
                        if (arm.angle < low || arm.angle > high)
                        {
                            arm.angle = Mathf.Clamp(arm.angle, low, high);
                            arm.rimAngle = arm.angle - turn;
                            sliding = true;
                        }
                    }
                    arm.curl = Mathf.MoveTowards(arm.curl, sliding ? 0.7f : 1f, dt * 8f);
                    if (slip) arm.state = Grip.Slip;
                    break;
                case Grip.Moving:
                    arm.t += dt;
                    float u = Mathf.Clamp01(arm.t / arm.duration);
                    arm.angle = Mathf.Lerp(arm.from, arm.to, u * u * (3f - 2f * u));
                    arm.curl = 1f - 0.75f * Mathf.Sin(Mathf.PI * u);
                    if (u >= 1f)
                    {
                        arm.state = Grip.Held;
                        arm.angle = arm.to;
                        arm.rimAngle = arm.to - turn;
                        arm.curl = 1f;
                    }
                    break;
                case Grip.Slip:
                    arm.angle = Mathf.MoveTowardsAngle(arm.angle, arm.home, 720f * dt);
                    arm.curl = Mathf.MoveTowards(arm.curl, 0.6f, dt * 10f);
                    if (!slip)
                    {
                        arm.state = Grip.Held;
                        arm.angle = arm.home + Mathf.DeltaAngle(arm.home, arm.angle);
                        arm.rimAngle = arm.angle - turn;
                    }
                    break;
            }
        }
        if (!slip) Regrip(turn, smoothRate, dt);
    }

    // How far a held hand is (or, carried by the wheel, will be next frame) past its window: a fast wheel moves 10
    // degrees a frame, so waiting until the hand is out would start the re-grip from a rim point the arm cannot reach.
    private static float Outside(Arm arm, float ahead)
    {
        if (arm.state != Grip.Held) return 0f;
        float next = arm.angle + ahead;
        return Mathf.Max(0f, Mathf.Max(next - arm.High, arm.Low - next));
    }

    private void Regrip(float turn, float rate, float dt)
    {
        if (left.state != Grip.Held || right.state != Grip.Held) return;
        float ahead = rate * dt;
        float outLeft = Outside(left, ahead), outRight = Outside(right, ahead);
        if (outLeft <= 0f && outRight <= 0f) return;
        Arm arm = outLeft >= outRight ? left : right;
        // The way the wheel turns (clockwise positive); at rest, the way the hand was carried out.
        float way = Mathf.Abs(rate) > 15f ? Mathf.Sign(rate) : Mathf.Sign(arm.angle - arm.home);
        bool overTop = Mathf.Abs(turn) > CrossOverTurn && Mathf.Abs(rate) > 15f && Mathf.Sign(rate) == Mathf.Sign(turn) &&
                       Mathf.Sign(arm.home) == way;
        float to, from;
        if (overTop)
        {
            // The hand carried down its own side crosses over the top to the other side, 30 degrees from 12 (or as
            // far as it reaches with the elbow bent).
            to = Mathf.Clamp(-Mathf.Sign(arm.home) * 30f, arm.Low, arm.High);
            from = Mathf.Repeat(arm.angle + 180f, 360f) - 180f;
            if (Mathf.Sign(arm.home) > 0f && from < 0f) from += 360f;
            if (Mathf.Sign(arm.home) < 0f && from > 0f) from -= 360f;
        }
        else
        {
            to = Mathf.Clamp(arm.home - 35f * way, arm.Low, arm.High);
            from = to + Mathf.DeltaAngle(to, arm.angle);
        }
        arm.state = Grip.Moving;
        arm.from = from;
        arm.to = to;
        arm.angle = from;
        arm.t = 0f;
        arm.duration = Mathf.Clamp(Mathf.Abs(to - from) / 600f, 0.15f, 0.3f);
        arm.regrips++;
    }

    // ------------------------------------------------------------------ VR

    private void SwitchMode(Mode mode)
    {
        appliedMode = mode;
        foreach (Arm arm in Both)
        {
            // Tracked hands: the XR Hands mesh is the hand; the avatar keeps its forearm only.
            arm.hand.localScale = mode == Mode.XrHands ? arm.handScale * 0.001f : arm.handScale;
        }
        ResetHands();
    }

    private void Controllers(in TestDriveHandPose.RimFrame frame)
    {
        foreach (Arm arm in Both)
        {
            TestDriveWheelGrab.HandState hand = arm.side > 0f ? grab.Left : grab.Right;
            if (!hand.Tracked)
            {
                // Controller lost or put down: the hand rests on the rim.
                arm.state = Grip.Held;
                arm.angle = arm.home;
                OnRim(arm, frame, arm.home, 0f, 1f);
                continue;
            }
            float worldAngle = hand.RimAngle + frame.turn;
            arm.angle = worldAngle;
            Vector3 rimWrist, f, t;
            Quaternion rimRotation;
            RimTarget(arm, frame, worldAngle, 0f, out rimWrist, out f, out t, out rimRotation);
            float b = hand.Blend;
            if (b >= 0.999f)
            {
                Reach(arm, rimWrist, Pole(arm, Crossing(arm)), rimRotation);
                arm.pose.Pose(1f, true, frame, worldAngle);
                continue;
            }
            Vector3 wrist;
            Quaternion rotation;
            hand.ControllerTarget(arm.pose.PalmLength, arm.side, out wrist, out rotation, arm.pose.HandOffset);
            if (b > 0f)
            {
                wrist = Vector3.Lerp(wrist, rimWrist, b);
                rotation = Quaternion.Slerp(rotation, rimRotation, b);
            }
            Reach(arm, wrist, Pole(arm, 0f), rotation);
            if (b > 0.5f) arm.pose.Pose(1f, true, frame);
            else arm.pose.PoseFree(hand.IndexCurl, hand.GripCurl, hand.ThumbCurl);
        }
    }

    private void TrackedHands(in TestDriveHandPose.RimFrame frame)
    {
        foreach (Arm arm in Both)
        {
            Vector3 position;
            Quaternion wrist;
            if (!grab.TryGetWrist(arm.side > 0f, out position, out wrist))
            {
                OnRim(arm, frame, arm.home, 0f, 1f);
                continue;
            }
            // XR Hands joints: +Z toward the fingers, +Y out of the back of the hand.
            Vector3 f = wrist * Vector3.forward, p = -(wrist * Vector3.up);
            Vector3 t = arm.side * Vector3.Cross(f, p);
            Reach(arm, position, Pole(arm, 0f), Quaternion.LookRotation(f, t) * arm.pose.HandOffset);
        }
    }

    // ------------------------------------------------------------------ head

    // The visitor's head is hidden at the driver's eye (the headset and the seat camera are inside it) and shown when
    // the camera is elsewhere (the chase camera, outside shots).
    private void UpdateHead()
    {
        if (!hideHead || head == null) return;
        Camera main = Camera.main;
        bool away = main != null && vehicle.EyeAnchor != null &&
                    (main.transform.position - vehicle.EyeAnchor.position).sqrMagnitude > 0.36f;
        Vector3 want = away ? headScale : headScale * 0.001f;
        if (head.localScale != want) head.localScale = want;
    }

    // ------------------------------------------------------------------ cars without a steering pivot

    private void StaticArms()
    {
        foreach (Arm arm in Both)
        {
            arm.upper.localRotation = arm.upperBase;
            arm.lower.localRotation = arm.lowerBase;
            arm.hand.localRotation = arm.handBase;
        }
        Vector3 leftGrip = car.TransformPoint(staticLeftGrip), rightGrip = car.TransformPoint(staticRightGrip);
        Vector3 down = -car.up;
        Vector3 leftWrist = SolveLimb(left.upper, left.lower, left.hand, leftGrip, down - car.right * 0.7f, false);
        Vector3 rightWrist = SolveLimb(right.upper, right.lower, right.hand, rightGrip, down + car.right * 0.7f, false);
        // Hands continue the forearm, bent slightly over the rim, fingers half closed.
        AlignHand(left, leftWrist, car.forward);
        AlignHand(right, rightWrist, car.forward);
    }

    private static void AlignHand(Arm arm, Vector3 wrist, Vector3 wheelNormal)
    {
        Vector3 along = (wrist - arm.lower.position).normalized;
        Vector3 target = Vector3.Slerp(along, wheelNormal, 0.35f);
        if (arm.pose != null)
        {
            Vector3 toMiddle = arm.hand.rotation * Quaternion.Inverse(arm.pose.HandOffset) * Vector3.forward;
            arm.hand.rotation = Quaternion.FromToRotation(toMiddle, target) * arm.hand.rotation;
            arm.pose.PoseFree(0.6f, 0.6f, 0.4f);
            return;
        }
        if (arm.hand.childCount == 0) return;
        Transform finger = arm.hand.GetChild(0);
        arm.hand.rotation = Quaternion.FromToRotation(finger.position - arm.hand.position, target) * arm.hand.rotation;
    }

    // Two-bone solve (as the cyclists use): the end joint lands on the target with the middle joint bending toward the
    // pole; with squareHinge the upper bone also turns about its length so the knee folds as a hinge.
    private static Vector3 SolveLimb(Transform upperBone, Transform lowerBone, Transform end, Vector3 target, Vector3 pole, bool squareHinge)
    {
        Vector3 root = upperBone.position, toTarget = target - root;
        float upper = Vector3.Distance(root, lowerBone.position), lower = Vector3.Distance(lowerBone.position, end.position);
        if (upper < 0.0001f || lower < 0.0001f || toTarget.sqrMagnitude < 0.000001f) return end.position;
        Vector3 axis = toTarget.normalized;
        float reach = Mathf.Clamp(toTarget.magnitude, Mathf.Abs(upper - lower) + 0.001f, (upper + lower) * 0.999f);
        float cos = Mathf.Clamp((upper * upper + reach * reach - lower * lower) / (2f * upper * reach), -1f, 1f);
        Vector3 bend = Vector3.ProjectOnPlane(pole, axis).normalized;
        Vector3 middle = root + upper * (cos * axis + Mathf.Sqrt(1f - cos * cos) * bend);
        upperBone.rotation = Quaternion.FromToRotation(lowerBone.position - root, middle - root) * upperBone.rotation;
        if (squareHinge)
        {
            Vector3 hinge = Vector3.ProjectOnPlane(upperBone.right, middle - root), normal = Vector3.Cross(axis, bend);
            upperBone.rotation = Quaternion.FromToRotation(hinge, Vector3.Dot(hinge, normal) < 0f ? -normal : normal) * upperBone.rotation;
        }
        Vector3 tip = root + axis * reach;
        lowerBone.rotation = Quaternion.FromToRotation(end.position - lowerBone.position, tip - lowerBone.position) * lowerBone.rotation;
        return tip;
    }

    // ------------------------------------------------------------------ gizmo and text

    private void OnDrawGizmosSelected()
    {
        if (!onWheel || car == null) return;
        TestDriveHandPose.RimFrame frame = Frame();
        Gizmos.color = new Color(1f, 0.55f, 0.1f);
        Vector3 previous = frame.Point(0f);
        for (int i = 1; i <= 96; i++)
        {
            Vector3 next = frame.Point(i * 3.75f);
            Gizmos.DrawLine(previous, next);
            previous = next;
        }
        // The tube: a ring of the tube radius every 15 degrees.
        for (int k = 0; k < 24; k++)
        {
            float a = k * 15f;
            Vector3 c = frame.Point(a), radial = (c - frame.centre).normalized, n = frame.normal;
            float r = frame.Tube;
            Vector3 last = c + radial * r;
            for (int j = 1; j <= 12; j++)
            {
                float u = j * Mathf.PI / 6f;
                Vector3 p = c + (radial * Mathf.Cos(u) + n * Mathf.Sin(u)) * r;
                Gizmos.DrawLine(last, p);
                last = p;
            }
        }
    }

    private static string F1(float v) => v.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
    private static string F3(float v) => v.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture);

    private static string RadiiText(TestDriveCabin.RimShape shape)
    {
        if (!shape.Measured) return "round";
        var text = new System.Text.StringBuilder();
        for (int k = 0; k < TestDriveCabin.RimShape.Bins; k++) text.Append(k == 0 ? "" : " ").Append(F3(shape.Radii[k]));
        return text.ToString();
    }

#if UNITY_EDITOR
    // ------------------------------------------------------------------ development check (editor only)

    // With the environment variable P1_HAND_SHOTS set to a folder, the visitor's driver renders close-ups of its hands
    // and of the nearest traffic driver, then runs a steering sweep through full lock both ways and a fast self-centring
    // (logging re-grips, wrist twist and elbow angles, and saving a contact sheet), the first time the look-shot tool
    // reports its 01 seat shot. Nothing happens without the variable, and none of it is in a player build.
    private float diagTurn = float.NaN;
    private static bool diagRequested, diagDone, diagListening;
    private static string diagFolder;

    private static void ListenForDiagnostics()
    {
        diagFolder = System.Environment.GetEnvironmentVariable("P1_HAND_SHOTS");
        if (string.IsNullOrEmpty(diagFolder) || diagListening) return;
        diagListening = true;
        Application.logMessageReceived += (message, stack, type) =>
        {
            if (!diagRequested && message.Contains("Look Shots] shot 01_driver_")) diagRequested = true;
        };
    }

    private System.Collections.IEnumerator diagRoutine;

    // Skinned meshes are skinned once a frame, after LateUpdate: a pose set now shows in renders from the next frame's
    // LateUpdate on. So every shot of a new pose waits one frame (yield), with the steering wheel put back where it was.
    private System.Collections.IEnumerator Diagnostics()
    {
        System.IO.Directory.CreateDirectory(diagFolder);
        string label = vehicle.Profile != null ? vehicle.Profile.Key : vehicle.name;
        ResetHands();
        TestDriveHandPose.RimFrame frame = Frame();
        PoseHands(frame);
        yield return null;
        frame = Frame();
        Vector3 eye = vehicle.EyeAnchor.position, c = frame.centre, n = frame.normal, x = frame.right, y = frame.up;
        Vector3 gl = frame.Point(left.angle), gr = frame.Point(right.angle);
        Save("hands_eye", Render(eye, c - y * 0.02f, car.up, 50f, 1280, 960));
        Save("hands_left_inside", Render(gl + x * 0.32f - n * 0.18f + y * 0.06f, gl, car.up, 40f, 960, 720));
        Save("hands_left_outside", Render(gl - x * 0.30f - n * 0.16f + y * 0.10f, gl, car.up, 40f, 960, 720));
        // From between the rim and the dashboard: the fingers' side of the grip.
        Save("hands_left_front", Render(gl + n * 0.10f + y * 0.04f + x * 0.05f, gl, car.up, 75f, 960, 720));
        Save("hands_right_inside", Render(gr - x * 0.32f - n * 0.18f + y * 0.06f, gr, car.up, 40f, 960, 720));
        Save("hands_side", Render(c + car.right * 0.9f + car.up * 0.15f - car.forward * 0.25f, c, car.up, 45f, 1280, 960));

        // Geometry: wrists outside the rim circle, fingers on the rim, elbows, wrist twist.
        foreach (Arm arm in Both)
        {
            Vector3 q = arm.hand.position - frame.centre;
            float radial = Vector3.ProjectOnPlane(q, frame.normal).magnitude;
            float distal, tip;
            arm.pose.Contact(frame, out distal, out tip);
            Debug.Log("[P1 diag] " + label + " " + (arm.side > 0f ? "left" : "right") + " wrist radial " + F3(radial) + " m (rim " +
                      F3(frame.Radius(arm.angle)) + ", outside " + (radial > frame.Radius(arm.angle)) + "), wrist behind rim plane " +
                      F3(-Vector3.Dot(q, frame.normal)) + " m, distal joints max " + F3(distal) + " m, fingertips max " + F3(tip) +
                      " m (limit " + F3(frame.Tube + 0.012f) + "), elbow " + F1(ElbowAngle(arm)) + " deg, wrist twist " +
                      F1(WristTwist(arm)) + " deg, palm over spokes " + (radial < frame.Radius(arm.angle) - frame.Tube));
        }

        // Cost of both hands per frame in this editor (Mono, not the device): solving the fingers every frame (a hand
        // carried by a turning wheel) and a steady grip (the solved bends reused).
        {
            const int Runs = 300;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            for (int r = 0; r < Runs; r++)
                foreach (Arm arm in Both)
                {
                    RimTarget(arm, frame, arm.angle, 0f, out Vector3 w, out Vector3 fw, out Vector3 tw, out Quaternion qw);
                    Reach(arm, w, Pole(arm, Crossing(arm)), qw);
                    arm.pose.Pose(arm.curl, true, frame);
                }
            double solving = watch.Elapsed.TotalMilliseconds / Runs;
            PoseHands(frame);
            watch.Restart();
            for (int r = 0; r < Runs; r++) PoseHands(frame);
            double steady = watch.Elapsed.TotalMilliseconds / Runs;
            Debug.Log("[P1 diag] " + label + " hands cost per frame in the editor: fingers solved " + solving.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture) +
                      " ms, steady grip " + steady.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture) + " ms");
        }

        // The head, seen from outside the driver's window (shown whenever the camera is away from the eye).
        if (head != null)
        {
            head.localScale = headScale;
            yield return null;
            float sideSign = car.InverseTransformPoint(eye).x < 0f ? -1f : 1f;
            Vector3 from = eye + car.right * (sideSign * 1.1f) + car.forward * 0.35f + car.up * 0.05f;
            Save("head_outside", Render(from, eye - car.up * 0.12f, car.up, 45f, 960, 720));
            head.localScale = headScale * 0.001f;
        }
        TrafficCloseUp(label);

        // The steering sweep: one simulation step at a time; frames only where a contact-sheet cell is shot.
        float lockDeg = vehicle.Profile.MaxSteerAngle * vehicle.Profile.SteeringRatio;
        const float dt = 1f / 72f;
        var keys = new List<Vector3>   // (time, turn clockwise degrees, 1 while the visitor steers toward it)
        {
            new Vector3(0f, 0f, 0f), new Vector3(0.2f, 0f, 0f)
        };
        float t = 0.2f;
        void To(float turn, float rate, bool steer) { float last = keys[keys.Count - 1].y; t += Mathf.Abs(turn - last) / rate; keys.Add(new Vector3(t, turn, steer ? 1f : 0f)); }
        void Hold(float seconds) { t += seconds; keys.Add(new Vector3(t, keys[keys.Count - 1].y, 1f)); }
        // A held, D held (through the centre at 720 deg/s), then let go: self-centring at 1000 deg/s.
        To(-lockDeg, 720f, true); Hold(0.4f); To(lockDeg, 720f, true); Hold(0.4f); To(0f, 1000f, false); Hold(0.4f);
        float end = t;
        int steps = Mathf.CeilToInt(end / dt);
        const int Cells = 30, Columns = 6, W = 384, H = 288;
        var sheet = new Texture2D(W * Columns, H * (Cells / Columns), TextureFormat.RGB24, false);
        int cell = 0;
        ResetHands();
        lastTurn = 0f;
        int bothOff = 0, regripsL0 = left.regrips, regripsR0 = right.regrips;
        float maxTwist = 0f, maxHeldTwist = 0f, minElbow = 180f, maxElbow = 0f, maxSlipGap = 0f, maxOutside = 0f;
        string twistAt = "", elbowAt = "";
        Grip lastL = left.state, lastR = right.state;
        var events = new System.Text.StringBuilder();
        Transform pivot = vehicle.SteeringPivot;
        for (int i = 0; i <= steps; i++)
        {
            float time = i * dt, turn = 0f;
            bool steering = false;
            for (int k = 1; k < keys.Count; k++)
            {
                if (time > keys[k].x && k < keys.Count - 1) continue;
                float u = Mathf.InverseLerp(keys[k - 1].x, keys[k].x, time);
                turn = Mathf.Lerp(keys[k - 1].y, keys[k].y, u);
                steering = keys[k].z > 0.5f;
                break;
            }
            diagTurn = turn;
            pivot.localRotation = pivotRest * Quaternion.Euler(0f, 0f, -turn);
            StepHands(turn, dt, steering);
            frame = Frame();
            PoseHands(frame);
            lastTurn = turn;
            if (left.state == Grip.Moving && right.state == Grip.Moving) bothOff++;   // both hands in the air
            foreach (Arm arm in Both)
            {
                float twist = WristTwist(arm);
                if (arm.state == Grip.Held) maxHeldTwist = Mathf.Max(maxHeldTwist, twist);
                if (twist > maxTwist)
                {
                    maxTwist = twist;
                    twistAt = (arm.side > 0f ? "L " : "R ") + arm.state + " at " + F1(arm.angle) + ", turn " + F1(turn);
                }
                float e = ElbowAngle(arm);
                minElbow = Mathf.Min(minElbow, e);
                if (e > maxElbow)
                {
                    maxElbow = e;
                    elbowAt = (arm.side > 0f ? "L " : "R ") + arm.state + " at " + F1(arm.angle) + ", turn " + F1(turn);
                }
                if (arm.state == Grip.Held) maxOutside = Mathf.Max(maxOutside, Mathf.Max(arm.angle - arm.High, arm.Low - arm.angle));
            }
            if (left.state != lastL || right.state != lastR)
            {
                events.Append(" t=").Append(F3(time)).Append(" turn=").Append(F1(turn)).Append(" L:").Append(left.state).Append('@').Append(F1(left.state == Grip.Moving ? left.to : left.angle))
                      .Append(" R:").Append(right.state).Append('@').Append(F1(right.state == Grip.Moving ? right.to : right.angle)).Append(';');
                lastL = left.state;
                lastR = right.state;
            }
            if (left.state == Grip.Slip) maxSlipGap = Mathf.Max(maxSlipGap, Mathf.Abs(Mathf.DeltaAngle(left.angle, left.home)));
            if (cell < Cells && time >= cell * end / (Cells - 1) - 1e-4f)
            {
                string note = "t=" + F3(time) + " turn=" + F1(turn) + " L " + left.state + " " + F1(left.angle) + " R " + right.state + " " + F1(right.angle);
                yield return null;   // let the pose be skinned
                pivot.localRotation = pivotRest * Quaternion.Euler(0f, 0f, -turn);
                Texture2D shot = Render(vehicle.EyeAnchor.position, frame.centre - frame.up * 0.02f, car.up, 58f, W, H);
                sheet.SetPixels32((cell % Columns) * W, (Cells / Columns - 1 - cell / Columns) * H, W, H, shot.GetPixels32());
                Object.DestroyImmediate(shot);
                Debug.Log("[P1 diag] sweep cell " + cell + " " + note);
                cell++;
            }
        }
        sheet.Apply();
        Save("sweep_" + label, sheet);
        Debug.Log("[P1 diag] " + label + " sweep lock " + F1(lockDeg) + " deg: re-grips L=" + (left.regrips - regripsL0) + " R=" +
                  (right.regrips - regripsR0) + ", frames with both hands in the air " + bothOff + ", max wrist twist " + F1(maxTwist) +
                  " deg (" + twistAt + "), held " + F1(maxHeldTwist) + " deg, elbow " + F1(minElbow) + ".." + F1(maxElbow) + " deg (max " +
                  elbowAt + "), held hand at most " + F1(maxOutside) + " deg past its window, slip gap " + F1(maxSlipGap) + " deg; events" + events);
    }

    private void EndDiagnostics()
    {
        diagTurn = float.NaN;
        if (vehicle.SteeringPivot != null) vehicle.SteeringPivot.localRotation = pivotRest * Quaternion.Euler(0f, 0f, vehicle.SteeringWheelAngle);
        if (head != null) head.localScale = headScale * 0.001f;
        ResetHands();
        PoseHands(Frame());
    }

    private void TrafficCloseUp(string label)
    {
        TestDriveDriver best = null;
        float bestDistance = float.MaxValue;
        foreach (TestDriveDriver other in Object.FindObjectsByType<TestDriveDriver>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            if (other == this || other.vehicle != null || !other.onWheel) continue;
            float d = (other.transform.position - transform.position).sqrMagnitude;
            if (d < bestDistance) { bestDistance = d; best = other; }
        }
        if (best == null)
        {
            Debug.Log("[P1 diag] no traffic driver near " + label);
            return;
        }
        TestDriveHandPose.RimFrame frame = best.Frame();
        Transform other2 = best.car;
        Vector3 c = frame.centre;
        Save("traffic_passenger", Render(c + other2.right * 0.75f + other2.up * 0.22f - other2.forward * 0.35f, c, other2.up, 50f, 1280, 960));
        Save("traffic_front", Render(c + other2.forward * 0.55f + other2.up * 0.32f + other2.right * 0.05f, c - other2.up * 0.05f, other2.up, 55f, 1280, 960));
        foreach (Arm arm in best.Both)
        {
            float distal, tip;
            arm.pose.Contact(frame, out distal, out tip);
            Debug.Log("[P1 diag] traffic " + other2.name + " " + (arm.side > 0f ? "left" : "right") + " rim Rc " + F3(best.rim.Rc) +
                      " elbow " + F1(ElbowAngle(arm)) + " deg, distal joints max " + F3(distal) + " m, fingertips " + F3(tip) + " m");
        }
    }

    private Texture2D Render(Vector3 position, Vector3 lookAt, Vector3 up, float fov, int width, int height)
    {
        Camera view = Camera.main;
        Transform t = view.transform;
        Transform parent = t.parent;
        Vector3 localPosition = t.localPosition;
        Quaternion localRotation = t.localRotation;
        float savedFov = view.fieldOfView, savedNear = view.nearClipPlane;
        RenderTexture target = new RenderTexture(width * 2, height * 2, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { antiAliasing = 4 };
        RenderTexture small = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        RenderTexture previous = RenderTexture.active, previousTarget = view.targetTexture;
        var image = new Texture2D(width, height, TextureFormat.RGB24, false);
        try
        {
            t.SetPositionAndRotation(position, Quaternion.LookRotation(lookAt - position, up));
            view.fieldOfView = fov;
            view.nearClipPlane = 0.01f;
            view.targetTexture = target;
            view.aspect = (float)width / height;
            view.Render();
            Graphics.Blit(target, small);
            RenderTexture.active = small;
            image.ReadPixels(new Rect(0f, 0f, width, height), 0, 0, false);
            image.Apply(false);
        }
        finally
        {
            RenderTexture.active = previous;
            view.targetTexture = previousTarget;
            view.ResetAspect();
            view.fieldOfView = savedFov;
            view.nearClipPlane = savedNear;
            t.SetParent(parent, false);
            t.localPosition = localPosition;
            t.localRotation = localRotation;
            target.Release();
            small.Release();
            Object.DestroyImmediate(target);
            Object.DestroyImmediate(small);
        }
        return image;
    }

    private static void Save(string name, Texture2D image)
    {
        string path = System.IO.Path.Combine(diagFolder, name + ".png");
        System.IO.File.WriteAllBytes(path, image.EncodeToPNG());
        Object.DestroyImmediate(image);
        Debug.Log("[P1 diag] wrote " + path);
    }
#endif
}
