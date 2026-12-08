using UnityEngine;

/// <summary>
/// One hand of a seated driver: the finger chains of the humanoid rig with their bind rotations, the bend axis of every
/// joint (so a positive angle curls the finger toward the palm) and the hand's frame (fingers forward, little finger to
/// index across). On a steering-wheel rim each phalanx bends until the next joint lies on the rim's surface, finger
/// thickness included; off the rim the fingers take fixed grip angles scaled by a curl value per finger. Used by
/// <see cref="TestDriveDriver"/> for the visitor and the traffic drivers; about 30 local-rotation writes per hand.
/// </summary>
public sealed class TestDriveHandPose
{
    /// <summary>The steering wheel's rim in world space at one moment: its plane centre, the unturned wheel frame, the
    /// turn and the measured shape. Angles are clockwise as the driver sees the wheel, 12 o'clock = 0.</summary>
    public struct RimFrame
    {
        public Vector3 centre;              // the rim plane's centre (pivot + PlaneOffset along the column)
        public Vector3 right, up, normal;   // the unturned wheel frame; normal is the column axis, away from the driver
        public float turn;                  // the wheel's clockwise angle, degrees
        public float scale;                 // world metres per car-space metre
        public TestDriveCabin.RimShape shape;

        public float Tube => shape.Tube * scale;

        /// <summary>Centreline radius at a world angle (the shape turns with the wheel).</summary>
        public float Radius(float worldAngle) => shape.RadiusAt(worldAngle - turn) * scale;

        /// <summary>The centreline point at a world angle, optionally lifted outward and along the column.</summary>
        public Vector3 Point(float worldAngle, float radialExtra = 0f, float axialExtra = 0f)
        {
            float r = worldAngle * Mathf.Deg2Rad;
            Vector3 radial = Mathf.Sin(r) * right + Mathf.Cos(r) * up;
            return centre + radial * (Radius(worldAngle) + radialExtra) + normal * axialExtra;
        }

        /// <summary>Unit tangent toward increasing (clockwise) angle.</summary>
        public Vector3 Tangent(float worldAngle)
        {
            float r = worldAngle * Mathf.Deg2Rad;
            return Mathf.Cos(r) * right - Mathf.Sin(r) * up;
        }

        /// <summary>World angle of a point around the column.</summary>
        public float AngleOf(Vector3 point)
        {
            Vector3 q = point - centre;
            return Mathf.Atan2(Vector3.Dot(q, right), Vector3.Dot(q, up)) * Mathf.Rad2Deg;
        }

        /// <summary>Distance from the rim's tube axis (its centreline): sqrt((in-plane distance - R)^2 + axial^2).</summary>
        public float TubeDistance(Vector3 point)
        {
            Vector3 q = point - centre;
            float x = Vector3.Dot(q, right), y = Vector3.Dot(q, up), axial = Vector3.Dot(q, normal);
            float radial = Mathf.Sqrt(x * x + y * y) - Radius(Mathf.Atan2(x, y) * Mathf.Rad2Deg);
            return Mathf.Sqrt(radial * radial + axial * axial);
        }
    }

    // Grip angles (degrees) for index, middle, ring, little at MCP, PIP, DIP, on a 35-45 mm rim; MCP spread toward the
    // little finger (removes the bind pose's splay); the thumb's opposition and flex.
    private static readonly float[,] Flex = { { 55f, 80f, 45f }, { 60f, 85f, 50f }, { 65f, 90f, 50f }, { 70f, 95f, 55f } };
    private static readonly float[] Spread = { 4f, 0f, -4f, -8f };
    private const float ThumbOpposition = 25f, ThumbFlexProximal = 15f, ThumbFlexIntermediate = 30f, ThumbFlexDistal = 20f;
    /// <summary>Finger half thickness: on the rim, joints land this far outside the tube's surface (metres).</summary>
    public const float FingerRadius = 0.009f;

    private sealed class Chain
    {
        public readonly Transform[] bones = new Transform[3];
        public Transform tip;
        public Vector3 tipLocal;                              // distal-local tip when the rig has no tip bone
        public readonly Quaternion[] bind = new Quaternion[3];
        public readonly Vector3[] bend = new Vector3[3];      // joint-local: +angle curls toward the palm
        public Vector3 spread;                                // proximal-local, about the palm normal: +angle toward the little finger
        public Vector3 opposition;                            // thumb only: proximal-local, about the hand's length

        public Vector3 Tip => tip != null ? tip.position : bones[2].TransformPoint(tipLocal);
        public Vector3 Next(int k) => k < 2 ? bones[k + 1].position : Tip;
    }

    private readonly Chain[] fingers = new Chain[4];  // index, middle, ring, little
    private Chain thumb;
    private Transform hand, middleProximal;
    private float side;

    /// <summary>Maps the frame LookRotation(fingers forward, little-to-index across) to the hand bone's rotation.</summary>
    public Quaternion HandOffset { get; private set; } = Quaternion.identity;

    /// <summary>World distance from the wrist to the middle finger's knuckle.</summary>
    public float PalmLength => middleProximal != null ? Vector3.Distance(hand.position, middleProximal.position) : 0.09f;

    public Transform Hand => hand;

    /// <summary>Finds the finger bones under <paramref name="handBone"/> (humanoid first, Mixamo names as the fallback)
    /// and measures their bend axes in the current (bind) pose. Null when the middle finger cannot be found.</summary>
    public static TestDriveHandPose Bind(Animator human, Transform handBone, bool left)
    {
        if (handBone == null) return null;
        var pose = new TestDriveHandPose { hand = handBone, side = left ? 1f : -1f };
        string s = left ? "Left" : "Right";
        pose.fingers[0] = FindChain(human, handBone, left ? HumanBodyBones.LeftIndexProximal : HumanBodyBones.RightIndexProximal, s + "HandIndex");
        pose.fingers[1] = FindChain(human, handBone, left ? HumanBodyBones.LeftMiddleProximal : HumanBodyBones.RightMiddleProximal, s + "HandMiddle");
        pose.fingers[2] = FindChain(human, handBone, left ? HumanBodyBones.LeftRingProximal : HumanBodyBones.RightRingProximal, s + "HandRing");
        pose.fingers[3] = FindChain(human, handBone, left ? HumanBodyBones.LeftLittleProximal : HumanBodyBones.RightLittleProximal, s + "HandPinky");
        pose.thumb = FindChain(human, handBone, left ? HumanBodyBones.LeftThumbProximal : HumanBodyBones.RightThumbProximal, s + "HandThumb");
        if (pose.fingers[1] == null) return null;
        pose.middleProximal = pose.fingers[1].bones[0];

        // The hand's frame: fingers along the wrist-to-middle-knuckle line, 'across' from the little to the index knuckle.
        Chain outer = pose.fingers[0] ?? pose.fingers[1], inner = pose.fingers[3] ?? pose.fingers[2] ?? pose.fingers[1];
        Vector3 forward = (pose.middleProximal.position - handBone.position).normalized;
        Vector3 across = Vector3.ProjectOnPlane(outer.bones[0].position - inner.bones[0].position, forward);
        if (across.sqrMagnitude < 1e-10f) across = Vector3.ProjectOnPlane(handBone.up, forward);
        across.Normalize();
        Quaternion toLocal = Quaternion.Inverse(handBone.rotation);
        pose.HandOffset = Quaternion.Inverse(Quaternion.LookRotation(toLocal * forward, toLocal * across));
        // Palm normal (Unity's left-handed cross product): Cross(across, forward) for the left hand, the opposite for the
        // right. The thumb, which sits on the palm side, confirms it.
        Vector3 palm = (pose.side * Vector3.Cross(across, forward)).normalized;

        for (int i = 0; i < 4; i++)
        {
            Chain chain = pose.fingers[i];
            if (chain == null) continue;
            BindAxes(chain, palm);
            chain.spread = Quaternion.Inverse(chain.bones[0].rotation) * Vector3.Cross(across, (chain.Next(0) - chain.bones[0].position).normalized).normalized;
        }
        if (pose.thumb != null)
        {
            BindAxes(pose.thumb, palm);
            Vector3 v = pose.thumb.Next(0) - pose.thumb.bones[0].position;
            Vector3 axis = Vector3.Dot(Vector3.Cross(forward, v), palm) >= 0f ? forward : -forward;
            pose.thumb.opposition = Quaternion.Inverse(pose.thumb.bones[0].rotation) * axis;
        }
        return pose;
    }

    /// <summary>True when the thumb lies on the palm side of the hand in the bind pose (a check of the palm normal's sign).</summary>
    public bool ThumbOnPalmSide(out float dot)
    {
        dot = 0f;
        if (thumb == null) return true;
        Vector3 forward = (middleProximal.position - hand.position).normalized;
        Vector3 palm = PalmNormal(forward);
        dot = Vector3.Dot((thumb.bones[1].position - hand.position).normalized, palm);
        return dot > 0f;
    }

    private Vector3 PalmNormal(Vector3 forward)
    {
        Chain outer = fingers[0] ?? fingers[1], inner = fingers[3] ?? fingers[2] ?? fingers[1];
        Vector3 across = Vector3.ProjectOnPlane(outer.bones[0].position - inner.bones[0].position, forward).normalized;
        return (side * Vector3.Cross(across, forward)).normalized;
    }

    private static void BindAxes(Chain chain, Vector3 palm)
    {
        for (int k = 0; k < 3; k++)
        {
            Transform bone = chain.bones[k];
            chain.bind[k] = bone.localRotation;
            Vector3 along = (chain.Next(k) - bone.position).normalized;
            Vector3 axis = Vector3.Cross(along, palm);
            if (axis.sqrMagnitude < 1e-8f) axis = Vector3.Cross(along, palm + bone.up * 0.1f);
            chain.bend[k] = Quaternion.Inverse(bone.rotation) * axis.normalized;
        }
    }

    private static Chain FindChain(Animator human, Transform handBone, HumanBodyBones proximal, string mixamoStem)
    {
        var chain = new Chain();
        for (int k = 0; k < 3; k++)
        {
            Transform bone = human != null ? human.GetBoneTransform(proximal + k) : null;
            if (bone == null) bone = FindNamed(handBone, mixamoStem + (k + 1));
            if (bone == null) return null;
            chain.bones[k] = bone;
        }
        chain.tip = FindNamed(chain.bones[2], mixamoStem + "4");
        if (chain.tip == null && chain.bones[2].childCount > 0) chain.tip = chain.bones[2].GetChild(0);
        if (chain.tip == null)
        {
            // No end bone: extend the distal phalanx by 0.85 of the middle one.
            Vector3 direction = chain.bones[2].position - chain.bones[1].position;
            chain.tipLocal = chain.bones[2].InverseTransformPoint(chain.bones[2].position + direction * 0.85f);
        }
        return chain;
    }

    private static Transform FindNamed(Transform under, string name)
    {
        foreach (Transform t in under.GetComponentsInChildren<Transform>(true))
            if (t.name == name || t.name.EndsWith(":" + name, System.StringComparison.Ordinal)) return t;
        return null;
    }

    // ------------------------------------------------------------------ posing

    // The last on-rim solution (12 bend angles) and where it was solved: a hand that holds the rim keeps its fingers
    // while the wheel turns less than SolveStep degrees under it, so a steady grip costs only the rotation writes.
    private readonly float[] solved = new float[12];
    private float solvedAt = float.NaN, solvedCurl = -1f;
    private const float SolveStep = 3f;

    /// <summary>All fingers with one curl (0 open, 1 full grip). On a rim (<paramref name="onRim"/>) every phalanx bends
    /// until the next joint lies on the rim's surface, scaled by the curl; otherwise the fixed grip angles.
    /// <paramref name="rimAngle"/>: where on the rim the hand is (world degrees); within 3 degrees of the last solve,
    /// at the same curl, the solved bends are reused. NaN always solves.</summary>
    public void Pose(float curl, bool onRim, in RimFrame rim, float rimAngle = float.NaN)
    {
        bool reuse = onRim && !float.IsNaN(rimAngle) && !float.IsNaN(solvedAt) &&
                     Mathf.Abs(Mathf.DeltaAngle(rimAngle, solvedAt)) < SolveStep && Mathf.Abs(curl - solvedCurl) < 0.02f;
        for (int i = 0; i < 4; i++) PoseFinger(i, curl, onRim, rim, reuse);
        if (onRim && !reuse)
        {
            solvedAt = rimAngle;
            solvedCurl = curl;
        }
        else if (!onRim) solvedAt = float.NaN;
        PoseThumb(onRim ? Mathf.Max(curl, 0.85f) : curl);
    }

    /// <summary>Controller grip: index from the trigger, middle to little from the grip, the thumb on its own.</summary>
    public void PoseFree(float index, float grip, float thumbCurl)
    {
        var none = new RimFrame();
        PoseFinger(0, index, false, none, false);
        for (int i = 1; i < 4; i++) PoseFinger(i, grip, false, none, false);
        PoseThumb(thumbCurl);
        solvedAt = float.NaN;
    }

    private void PoseFinger(int i, float curl, bool onRim, in RimFrame rim, bool reuse)
    {
        Chain chain = fingers[i];
        if (chain == null) return;
        Quaternion spread = Quaternion.AngleAxis(Spread[i], chain.spread);
        for (int k = 0; k < 3; k++)
        {
            Quaternion straight = k == 0 ? chain.bind[0] * spread : chain.bind[k];
            float angle = Flex[i, k];
            if (onRim && reuse) angle = solved[i * 3 + k];
            else if (onRim)
            {
                chain.bones[k].localRotation = straight;
                angle = Mathf.Clamp(OnRim(chain, k, angle, rim), angle * 0.3f, angle * 1.6f);
                solved[i * 3 + k] = angle;
            }
            chain.bones[k].localRotation = straight * Quaternion.AngleAxis(angle * curl, chain.bend[k]);
        }
    }

    // The bend of joint k (degrees) that puts the next joint on the rim's surface: the first crossing of the target
    // distance as the bend grows, refined by bisection; the closest approach when there is none.
    private static float OnRim(Chain chain, int k, float nominal, in RimFrame rim)
    {
        Transform bone = chain.bones[k];
        Vector3 joint = bone.position, bone0 = chain.Next(k) - joint;
        Vector3 axis = bone.rotation * chain.bend[k];
        float target = rim.Tube + FingerRadius * rim.scale;
        float max = Mathf.Min(140f, nominal * 1.6f);
        const int Steps = 14;
        float previous = 0f;
        if (rim.TubeDistance(joint + bone0) <= target) return 0f;
        float best = nominal, bestDistance = float.MaxValue;
        for (int s = 1; s <= Steps; s++)
        {
            float angle = max * s / Steps;
            float d = rim.TubeDistance(joint + Quaternion.AngleAxis(angle, axis) * bone0);
            if (d <= target)
            {
                float lo = previous, hi = angle;
                for (int b = 0; b < 5; b++)
                {
                    float mid = 0.5f * (lo + hi);
                    if (rim.TubeDistance(joint + Quaternion.AngleAxis(mid, axis) * bone0) <= target) hi = mid;
                    else lo = mid;
                }
                return 0.5f * (lo + hi);
            }
            if (d < bestDistance) { bestDistance = d; best = angle; }
            previous = angle;
        }
        return best;
    }

    private void PoseThumb(float curl)
    {
        if (thumb == null) return;
        thumb.bones[0].localRotation = thumb.bind[0] * Quaternion.AngleAxis(ThumbOpposition * curl, thumb.opposition) *
                                       Quaternion.AngleAxis(ThumbFlexProximal * curl, thumb.bend[0]);
        thumb.bones[1].localRotation = thumb.bind[1] * Quaternion.AngleAxis(ThumbFlexIntermediate * curl, thumb.bend[1]);
        thumb.bones[2].localRotation = thumb.bind[2] * Quaternion.AngleAxis(ThumbFlexDistal * curl, thumb.bend[2]);
    }

    /// <summary>The largest distance of a finger's distal joint, and of a fingertip, from the rim's tube axis.</summary>
    public void Contact(in RimFrame rim, out float distalJoint, out float fingertip)
    {
        distalJoint = fingertip = 0f;
        for (int i = 0; i < 4; i++)
        {
            if (fingers[i] == null) continue;
            distalJoint = Mathf.Max(distalJoint, rim.TubeDistance(fingers[i].bones[2].position));
            fingertip = Mathf.Max(fingertip, rim.TubeDistance(fingers[i].Tip));
        }
    }
}
