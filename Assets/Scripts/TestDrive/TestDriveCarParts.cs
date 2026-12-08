using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Detachable parts of the test car (build step 300, before the deformation clones the meshes): the bumpers hang loose
/// on a hinge and then break off, the door mirrors fold or snap off, the bonnet pops its latch and the boot lid lifts.
///
/// The detach logic (a part is attached, loose on a hinge joint, or detached; a weaker hit makes it loose, a harder hit
/// or a broken joint detaches it; repair puts it back at its rest pose and removes the joint and the rigid body) is
/// adapted from Randomation Vehicle Physics, Assets/Scripts/Damage/DetachablePart.cs and its PartJoint class,
/// https://github.com/JustInvoke/Randomation-Vehicle-Physics, MIT License, Copyright (c) 2021 Justin Couch
/// (full text: Assets/ThirdParty/Licenses/RVP_MIT.txt). No code is copied; the part finding, the thresholds and the
/// physics hygiene are this project's own.
///
/// Parts are found by name first (Tesla bump_front_dummy, bump_rear_dummy, bonnet_dummy, boot_dummy and the door mirror
/// glass; Concept BodyHood and BodyDoor?Mirror*; the words bumper, bonnet, hood, boot, trunk, mirror, spion), then, on
/// one-piece bodies (E30, M4), by the connected pieces of the body meshes (<see cref="TestDriveMeshCut.Islands"/>): a
/// wide, low piece ahead of the front wheels is the front bumper (mirrored for the rear), a small piece standing out of
/// the body side at the belt line just behind the front door edge is a door mirror. Each part becomes a node
/// 'Part - KIND' under the model (a door mirror under its door), so it still deforms with the body.
///
/// Another build step may hand over a node as a part before step 300 (<see cref="RegisterSource"/>; the Concept's cut nose
/// fascia). The Concept's internals ('Internals', 'V6_Engine_Prototype(Clone)') are never searched: 47 of their nodes
/// hold 'boot' (CV-joint and rack boots). The M4's island bumper keeps only the islands at the body's end face (within
/// 0.12 m) that mostly face out of the body box (60 % of their area), never engine, radiator or interior materials, and
/// its hold box grows in width and height only, so the engine bay and the radiator stay on the car.
/// With the crash lattice (the test car) the structure decides: a bumper cover with its own sub-lattice hangs on its far
/// clips once 2 of its 8 clips broke and comes off at 6 (TestDriveStructureBus BumperClip events); the bonnet and the boot
/// lid take their shape from their sub-lattices (latch 12 kN), so they no longer pop. Otherwise (no lattice, or a cover
/// without one) the severity rule holds: sev = dv * clamp01(1 - d / 0.9), d the distance from the impact point to the
/// part's box. Bumper: loose above 6 (a 6 kg body on a hinge at the end farther from the hit: axis the car's up tilted 25
/// degrees outwards so the free end sags as it swings out, limits -60 to +5 degrees, spring 40, damper 4, breaking at
/// 1800 N or 450 N m once it has settled for 0.4 s; its collider is a thin shell at the crushed face, the upper two
/// thirds of the bumper, so the sagging end clears the road; it no longer collides with what knocked it loose, which it
/// would otherwise start inside of); detached at once above 12, or by any further hit above 3 while loose, or when its
/// joint breaks. Mirror: folds 70 degrees at 1.5 to 3 m/s, snaps off above 3 m/s (1.2 kg, spinning at 8 rad/s); a small
/// trigger round each mirror measures the speed of whatever it brushes, since the mirrors stand outside the body
/// colliders. Bonnet without a lattice: tilts up 4 to 7 degrees about its rear edge once the front is crushed by 0.25 m.
/// Boot lid: 6 degrees at 0.3 m of rear crush. The driver's door is never a part (it is the way in and out). A wheel
/// whose suspension arms all broke comes off as a 22 kg part (<see cref="ShedWheel"/>).
/// Physics hygiene: the wheel colliders go to layer 27 and the debris to layer 26, and the two layers ignore each other,
/// so the suspension never rides on a hanging bumper; a part that comes off ignores all of the car's crush colliders
/// until it lies more than 1.5 m from the body box (checked twice a second), so the 1725 kg car never rides on its own
/// 6 kg bumper; its body eases out of overlaps at 1 m/s at most; at most 3 parts lie about on the headset and 8 on
/// desktop (the oldest is put away); no interpolation on the headset.
/// The crash bus listener only records the hit; the physics changes happen in the next FixedUpdate.
/// </summary>
[DisallowMultipleComponent]
public sealed class TestDriveCarParts : MonoBehaviour
{
    public enum Kind { FrontBumper, RearBumper, MirrorLeft, MirrorRight, Hood, Boot, Wheel }
    public enum State { Attached, Loose, Detached }

    public const int DebrisLayer = 26, WheelLayer = 27;
    private const float Falloff = 0.9f;
    private const float BumperLoose = 6f, BumperDetach = 12f, LooseDetach = 3f;
    private const float MirrorFold = 1.5f, MirrorDetach = 3f, MirrorFoldAngle = 70f;
    private const float BumperMass = 6f, MirrorMass = 1.2f, MirrorSpin = 8f, HingeTilt = 25f;
    private const float BreakForce = 1800f, BreakTorque = 450f, SettleSeconds = 0.4f;
    private const float HoodCrush = 0.25f, BootCrush = 0.3f, BootAngle = 6f;
    /// <summary>A part that came off ignores the car's colliders until it lies this far from the body box (checked twice
    /// a second), so the car never rides on its own bumper.</summary>
    private const float IgnoreBodyDistance = 1.5f, IgnoreCheckSeconds = 0.5f;
    private const float WheelMass = 22f;
    private const int FrontClips = 8, ClipsToLoosen = 2;
    private const float HardHit = 10f, ClipSettleSeconds = 1f;
    private const int QuestDebris = 3, DesktopDebris = 8;

    public sealed class Part
    {
        public Kind kind;
        public Transform node;                  // 'Part - KIND'
        public Transform restParent;
        public Vector3 restLocalPosition, restLocalScale;
        public Quaternion restLocalRotation;
        public Bounds localBox;                 // the part's box in its own space (car axes, origin at the node)
        public Vector3 origin;                  // the node's origin in car space at rest
        public State state;
        public bool folded, popped, clamshell;
        public int renderers, islands;
        public string source = string.Empty;
        public Rigidbody body;
        public HingeJoint joint;
        public BoxCollider solid;
        public BoxCollider trigger;
        public float ignoreUntil = -1f;
        public float detachedAt, breakArmedAt;
        // Pending from the crash bus (applied in FixedUpdate).
        public float pending;
        public Vector3 pendingPoint, pendingDirection;
        public bool pendingStopped;             // brushed by something that stops it (a mirror against a post)
        public Collider pendingOther, ignoredOther;
        public readonly List<Collider> ignored = new List<Collider>();
        public float pendingCrush;              // the crush the hit makes at this end (m), before the deformation shows it
        public int clipGroup;                   // 0 unknown, -1 no sub-lattice, else its lattice group
        public bool hingeRight;                 // loose on its clips: the hinge is at the right end
        public int looseActivation;             // the lattice activation that left it hanging
    }

    private static readonly string[] HoodWords = { "bonnet", "hood" };
    private static readonly string[] BootWords = { "boot", "trunk", "tailgate" };
    private static readonly string[] MirrorWords = { "mirror", "spion" };
    private static readonly string[] BumperWords = { "bumper", "bump_" };
    private static readonly string[] LampWords = { "headlight", "head_light", "headlamp", "lamp", "light", "lens", "indicator" };

    private static readonly string[] BayWords = { "engine", "radiator", "raidiator", "interior" };
    private static readonly string[] InteriorWords = { "binnacle", "dash", "instrument", "cluster", "interior", "cabin" };

    private static readonly List<TestDriveCarParts> live = new List<TestDriveCarParts>();

    private struct Source
    {
        public Transform Car, Node;
        public Kind Kind;
        public bool Clamshell;
    }

    /// <summary>Part nodes registered by other build steps (<see cref="RegisterSource"/>), used as they are.</summary>
    private static readonly List<Source> sources = new List<Source>();
    private static readonly List<Part> debris = new List<Part>();
    private static PhysicsMaterial debrisMaterial;
    private static bool layersSet;

    private TestDriveVehicle vehicle;
    private TestDriveDeform deform;
    private TestDriveCrashAudio crashAudio;
    private readonly List<Part> parts = new List<Part>();
    private bool anyPending;

    public IReadOnlyList<Part> Parts => parts;
    public static bool Quest => QualitySettings.GetQualityLevel() <= 1 || Application.platform == RuntimePlatform.Android;

    // ------------------------------------------------------------------ registration

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        live.Clear();
        debris.Clear();
        sources.Clear();
        debrisMaterial = null;
        layersSet = false;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Register()
    {
        TestDriveCarBuilder.AddBuildStep("P8 parts", 300, BuildStep);
    }

    private static void BuildStep(TestDriveCarBuildInfo info)
    {
        if (info.Root == null || info.Vehicle == null) return;
        TestDriveCarParts parts = info.Root.GetComponent<TestDriveCarParts>();
        if (parts == null) parts = info.Root.gameObject.AddComponent<TestDriveCarParts>();
        parts.Setup(info);
    }

    /// <summary>
    /// A build step before 300 (the Concept's cut nose fascia, at 290) hands over a node to use as a part: the parts step
    /// then takes it as that part (its pivot is the node's origin, its box its meshes) instead of searching by name and
    /// by islands. <paramref name="clamshell"/> marks a bonnet that never pops.
    /// </summary>
    public static void RegisterSource(Transform car, Kind kind, Transform node, bool clamshell)
    {
        if (car == null || node == null) return;
        for (int i = sources.Count - 1; i >= 0; i--)
            if (sources[i].Car == null || (sources[i].Car == car && sources[i].Kind == kind)) sources.RemoveAt(i);
        sources.Add(new Source { Car = car, Node = node, Kind = kind, Clamshell = clamshell });
    }

    public Part Find(Kind kind)
    {
        for (int i = 0; i < parts.Count; i++)
            if (parts[i].kind == kind) return parts[i];
        return null;
    }

    // ------------------------------------------------------------------ setup

    private void Setup(TestDriveCarBuildInfo info)
    {
        vehicle = info.Vehicle;
        Transform root = info.Root;
        Transform model = info.Model != null ? info.Model : root.Find("Model");
        if (model == null) return;
        SetLayers(vehicle);
        Matrix4x4 toCar = root.worldToLocalMatrix;
        float halfWidth = vehicle.HalfWidth;
        string car = vehicle.Profile != null ? vehicle.Profile.DisplayName : root.name;
        var log = new System.Text.StringBuilder();

        // Registered nodes first: those kinds are not searched for.
        var registered = new HashSet<Kind>();
        for (int i = 0; i < sources.Count; i++)
        {
            Source src = sources[i];
            if (src.Car != root || src.Node == null || registered.Contains(src.Kind)) continue;
            Part part = Register(src.Kind, src.Node, toCar, root);
            if (part == null) continue;
            part.source = "registered " + src.Node.name;
            part.clamshell = src.Clamshell;
            part.popped = src.Clamshell;
            registered.Add(src.Kind);
            log.Append(Describe(part));
        }

        // Named parts.
        var tops = new Dictionary<Kind, List<Transform>>();
        foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
        {
            if (t == root || t == model || Skipped(t, root)) continue;
            string n = t.name;
            Kind kind;
            if (HasAny(n, BumperWords)) kind = Kind.FrontBumper;
            else if (HasAny(n, HoodWords)) kind = Kind.Hood;
            else if (HasAny(n, BootWords)) kind = Kind.Boot;
            else if (HasAny(n, MirrorWords)) kind = Kind.MirrorLeft;
            else continue;
            string[] family = kind == Kind.FrontBumper ? BumperWords : kind == Kind.Hood ? HoodWords : kind == Kind.Boot ? BootWords : MirrorWords;
            Transform top = t;
            while (top.parent != null && top.parent != model && top.parent != root && HasAny(top.parent.name, family)) top = top.parent;
            if (!Box(top, toCar, out Bounds box)) continue;
            // Which part, by where it is.
            if (kind == Kind.FrontBumper) kind = box.center.z > 0f ? Kind.FrontBumper : Kind.RearBumper;
            else if (kind == Kind.MirrorLeft)
            {
                // Door mirrors stand at the body's side; the rear-view mirror hangs near the centre line.
                if (Mathf.Abs(box.center.x) < halfWidth * 0.6f || Mathf.Max(box.size.x, Mathf.Max(box.size.y, box.size.z)) > 0.45f) continue;
                kind = box.center.x < 0f ? Kind.MirrorLeft : Kind.MirrorRight;
            }
            // A bonnet spans most of the car's width (the E30's 0.38 m wide 'Binnacle Hood' over the instruments is no bonnet).
            else if (kind == Kind.Hood && (box.center.z < 0f || box.center.y < info.BeltY * 0.6f || box.size.x < halfWidth ||
                                           HasAny(n, InteriorWords))) continue;
            else if (kind == Kind.Boot && box.center.z > 0f) continue;
            if (!tops.TryGetValue(kind, out List<Transform> list)) tops[kind] = list = new List<Transform>();
            if (!list.Contains(top)) list.Add(top);
        }
        // A node below another node of the same part goes with it.
        foreach (List<Transform> list in tops.Values)
            for (int i = list.Count - 1; i >= 0; i--)
                for (int j = 0; j < list.Count; j++)
                    if (i != j && list[i].IsChildOf(list[j])) { list.RemoveAt(i); break; }

        List<MeshRenderer> candidates = new List<MeshRenderer>(info.BodyRenderers ?? new List<MeshRenderer>());
        if (vehicle.DoorHinge != null)
            foreach (MeshRenderer r in vehicle.DoorHinge.GetComponentsInChildren<MeshRenderer>(true))
                if (r.enabled && !candidates.Contains(r)) candidates.Add(r);

        float doorFront = vehicle.DoorHinge != null ? root.InverseTransformPoint(vehicle.DoorHinge.position).z + 0.03f
            : info.FrontZ - info.WheelRadius - 0.2f;

        // Bumpers.
        for (int b = 0; b < 2; b++)
        {
            Kind kind = b == 0 ? Kind.FrontBumper : Kind.RearBumper;
            if (registered.Contains(kind)) continue;
            if (tops.TryGetValue(kind, out List<Transform> named) && named.Count > 0)
            {
                Part part = Wrap(kind, named, model, toCar, root);
                if (part != null) log.Append(Describe(part));
                continue;
            }
            Part found = IslandBumper(kind, info, candidates, model, root, toCar);
            if (found != null) log.Append(Describe(found));
            else log.Append(" no ").Append(Name(kind).ToLowerInvariant()).Append(';');
        }

        // Mirrors: the named glass (or nothing) as a seed, the body pieces around it by islands.
        for (int m = 0; m < 2; m++)
        {
            Kind kind = m == 0 ? Kind.MirrorLeft : Kind.MirrorRight;
            if (registered.Contains(kind)) continue;
            float side = m == 0 ? -1f : 1f;
            tops.TryGetValue(kind, out List<Transform> seeds);
            Part found = Mirror(kind, side, seeds, info, candidates, root, toCar, halfWidth, doorFront);
            if (found != null) log.Append(Describe(found));
            else log.Append(" no ").Append(Name(kind).ToLowerInvariant()).Append(';');
        }

        // Bonnet and boot lid: by name only.
        if (!registered.Contains(Kind.Hood) && tops.TryGetValue(Kind.Hood, out List<Transform> hoods) && hoods.Count > 0)
        {
            Part hood = Hinged(Kind.Hood, hoods, model, root, toCar);
            if (hood != null)
            {
                log.Append(Describe(hood));
                // A clamshell (the bonnet with the wings and the nose, the Concept's) does not pop: tilting the whole front
                // would push it through the lamps left on the body.
                if (hood.localBox.size.y > 0.45f)
                {
                    hood.popped = true;
                    hood.clamshell = true;
                    log.Append(" (a clamshell: no latch pop);");
                }
            }
        }
        if (!registered.Contains(Kind.Boot) && tops.TryGetValue(Kind.Boot, out List<Transform> boots) && boots.Count > 0)
        {
            Part boot = Hinged(Kind.Boot, boots, model, root, toCar);
            if (boot != null) log.Append(Describe(boot));
        }

        // The bumper covers are tearable plastic for the deformation (it tears their triangles in a deep crush).
        for (int i = 0; i < parts.Count; i++)
        {
            Part p = parts[i];
            if ((p.kind != Kind.FrontBumper && p.kind != Kind.RearBumper) || p.node == null) continue;
            foreach (MeshRenderer r in p.node.GetComponentsInChildren<MeshRenderer>(true))
                if (r.enabled) TestDriveDeform.MarkTearable(r, TestDriveTearKind.BumperCover);
        }
        Debug.Log("[Test Drive] Parts of " + car + ":" + log);
        if (vehicle != null) vehicle.Repairing += OnRepairing;
        crashAudio = TestDriveCrashAudio.Of(root);
    }

    private static string Name(Kind kind)
    {
        switch (kind)
        {
            case Kind.FrontBumper: return "Front Bumper";
            case Kind.RearBumper: return "Rear Bumper";
            case Kind.MirrorLeft: return "Mirror Left";
            case Kind.MirrorRight: return "Mirror Right";
            case Kind.Hood: return "Hood";
            case Kind.Wheel: return "Wheel";
            default: return "Boot";
        }
    }

    private static string Describe(Part p)
    {
        Bounds b = new Bounds(p.origin + p.localBox.center, p.localBox.size);
        return " " + Name(p.kind).ToLowerInvariant() + " (" + p.source + "; " + p.renderers + " renderers" +
               (p.islands > 0 ? ", " + p.islands + " islands" : "") + "; centre (" + b.center.x.ToString("0.00") + ", " + b.center.y.ToString("0.00") +
               ", " + b.center.z.ToString("0.00") + "), size (" + b.size.x.ToString("0.00") + ", " + b.size.y.ToString("0.00") + ", " +
               b.size.z.ToString("0.00") + "));";
    }

    /// <summary>Wheel colliders to <see cref="WheelLayer"/>; it ignores <see cref="DebrisLayer"/>.</summary>
    private static void SetLayers(TestDriveVehicle vehicle)
    {
        for (int i = 0; i < vehicle.Wheels.Count; i++)
            if (vehicle.Wheels[i].collider != null) vehicle.Wheels[i].collider.gameObject.layer = WheelLayer;
        if (layersSet) return;
        layersSet = true;
        Physics.IgnoreLayerCollision(DebrisLayer, WheelLayer, true);
    }

    private static bool Skipped(Transform t, Transform root)
    {
        for (Transform p = t; p != null && p != root; p = p.parent)
        {
            string n = p.name;
            if (n.EndsWith(" Wheel Steer") || n.EndsWith(" Wheel Spin") || n == "Steering Wheel Pivot" || n.StartsWith("Part - ") ||
                n.StartsWith("Glass - ")) return true;
        }
        // The Concept's internals: 47 of its nodes hold 'boot' (CV-joint and rack boots).
        if (TestDriveCarBuilder.IsInternal(t, root)) return true;
        return TestDriveWheelRig.IsWheelPart(t, root);
    }

    private static bool HasAny(string text, string[] words)
    {
        for (int i = 0; i < words.Length; i++)
            if (text.IndexOf(words[i], System.StringComparison.OrdinalIgnoreCase) >= 0) return true;
        return false;
    }

    /// <summary>The car-space box of every enabled mesh under a node.</summary>
    private static bool Box(Transform node, Matrix4x4 toCar, out Bounds box)
    {
        box = new Bounds();
        bool found = false;
        foreach (MeshFilter f in node.GetComponentsInChildren<MeshFilter>(true))
        {
            if (f.sharedMesh == null) continue;
            MeshRenderer r = f.GetComponent<MeshRenderer>();
            if (r == null || !r.enabled) continue;
            Bounds b = TestDriveWheelRig.CarBox(toCar * f.transform.localToWorldMatrix, f.sharedMesh.bounds);
            if (!found) { box = b; found = true; }
            else box.Encapsulate(b);
        }
        return found;
    }

    /// <summary>A new node at <paramref name="origin"/> (car space), axes along the car's, under <paramref name="parent"/>.</summary>
    private static Transform NewNode(string name, Transform root, Vector3 origin, Transform parent)
    {
        var go = new GameObject(name);
        Transform t = go.transform;
        t.SetParent(root, false);
        t.localPosition = origin;
        t.localRotation = Quaternion.identity;
        t.localScale = Vector3.one;
        t.SetParent(parent, true);
        return t;
    }

    private Part Register(Kind kind, Transform node, Matrix4x4 toCar, Transform root)
    {
        if (!Box(node, toCar, out Bounds box)) return null;
        Vector3 origin = root.InverseTransformPoint(node.position);
        var part = new Part
        {
            kind = kind, node = node, restParent = node.parent, restLocalPosition = node.localPosition,
            restLocalRotation = node.localRotation, restLocalScale = node.localScale,
            origin = origin, localBox = new Bounds(box.center - origin, box.size)
        };
        foreach (MeshRenderer r in node.GetComponentsInChildren<MeshRenderer>(true)) if (r.enabled) part.renderers++;
        parts.Add(part);
        return part;
    }

    /// <summary>Named nodes gathered under one part node at the box centre (bumpers).</summary>
    private Part Wrap(Kind kind, List<Transform> nodes, Transform model, Matrix4x4 toCar, Transform root)
    {
        Bounds box = new Bounds();
        bool found = false;
        foreach (Transform n in nodes)
            if (Box(n, toCar, out Bounds b)) { if (!found) { box = b; found = true; } else box.Encapsulate(b); }
        if (!found) return null;
        Transform parent = CommonParent(nodes, model);
        Transform node = NewNode("Part - " + Name(kind), root, box.center, parent);
        var names = new System.Text.StringBuilder("named ");
        foreach (Transform n in nodes)
        {
            n.SetParent(node, true);
            names.Append(names.Length > 6 ? ", " : "").Append(n.name);
        }
        Part part = Register(kind, node, toCar, root);
        if (part != null) part.source = names.ToString();
        return part;
    }

    private static Transform CommonParent(List<Transform> nodes, Transform fallback)
    {
        Transform p = nodes[0].parent;
        for (int i = 1; i < nodes.Count; i++)
            if (nodes[i].parent != p) return fallback;
        return p != null ? p : fallback;
    }

    /// <summary>Bonnet or boot lid: a part node whose origin is the hinge line (the bonnet's rear edge, the boot lid's
    /// front edge), with lamps left behind on the body.</summary>
    private Part Hinged(Kind kind, List<Transform> nodes, Transform model, Transform root, Matrix4x4 toCar)
    {
        Bounds box = new Bounds();
        bool found = false;
        foreach (Transform n in nodes)
            if (Box(n, toCar, out Bounds b)) { if (!found) { box = b; found = true; } else box.Encapsulate(b); }
        if (!found) return null;
        Vector3 pivot = kind == Kind.Hood
            ? new Vector3(box.center.x, box.max.y - 0.02f, box.min.z + 0.02f)
            : new Vector3(box.center.x, box.max.y - 0.02f, box.max.z - 0.02f);
        Transform parent = CommonParent(nodes, model);
        Transform node = NewNode("Part - " + Name(kind), root, pivot, parent);
        var names = new System.Text.StringBuilder("named ");
        foreach (Transform n in nodes)
        {
            // Head lamps modelled under the bonnet (the Concept's) stay where they are.
            for (int c = n.childCount - 1; c >= 0; c--)
            {
                Transform child = n.GetChild(c);
                if (HasAny(child.name, LampWords) && !HasAny(child.name, HoodWords) && !HasAny(child.name, BootWords) &&
                    kind == Kind.Hood) child.SetParent(n.parent, true);
            }
            n.SetParent(node, true);
            names.Append(names.Length > 6 ? ", " : "").Append(n.name);
        }
        Part part = Register(kind, node, toCar, root);
        if (part != null) part.source = names.ToString();
        return part;
    }

    // ------------------------------------------------------------------ islands

    private sealed class Piece
    {
        public MeshRenderer renderer;
        public TestDriveMeshCut.IslandMap map;
        public Matrix4x4 toCar;
        public readonly HashSet<int> picked = new HashSet<int>();
    }

    private static Piece MapOf(List<Piece> maps, MeshRenderer r, Matrix4x4 rootFromWorld)
    {
        for (int i = 0; i < maps.Count; i++)
            if (maps[i].renderer == r) return maps[i];
        MeshFilter f = r.GetComponent<MeshFilter>();
        if (f == null || f.sharedMesh == null || !f.sharedMesh.isReadable) return null;
        Matrix4x4 toCar = rootFromWorld * r.transform.localToWorldMatrix;
        var piece = new Piece { renderer = r, toCar = toCar, map = TestDriveMeshCut.Islands(f.sharedMesh, toCar) };
        maps.Add(piece);
        return piece;
    }

    private readonly List<Piece> islandMaps = new List<Piece>();

    /// <summary>A one-piece body's bumper: the widest low piece ahead of the front wheels (behind the rear ones), with
    /// the smaller pieces wholly inside its box (grille inserts, plates) and separate small meshes inside it.</summary>
    private Part IslandBumper(Kind kind, TestDriveCarBuildInfo info, List<MeshRenderer> candidates, Transform model, Transform root, Matrix4x4 toCar)
    {
        bool front = kind == Kind.FrontBumper;
        float edge = front ? info.FrontZ + 0.6f * info.WheelRadius : info.RearZ - 0.6f * info.WheelRadius;
        Matrix4x4 rootFromWorld = root.worldToLocalMatrix;
        Piece bestPiece = null;
        int bestIsland = -1;
        float bestScore = 0f;
        foreach (MeshRenderer r in candidates)
        {
            if (r == null || IsGlass(r)) continue;
            MeshFilter f = r.GetComponent<MeshFilter>();
            if (f == null || f.sharedMesh == null) continue;
            Bounds reach = TestDriveWheelRig.CarBox(rootFromWorld * r.transform.localToWorldMatrix, f.sharedMesh.bounds);
            if (front ? reach.max.z < edge : reach.min.z > edge) continue;
            Piece piece = MapOf(islandMaps, r, rootFromWorld);
            if (piece == null) continue;
            for (int i = 0; i < piece.map.bounds.Count; i++)
            {
                Bounds b = piece.map.bounds[i];
                if ((front ? b.center.z <= edge : b.center.z >= edge) || b.size.x <= 1.1f || b.size.y >= 0.45f || b.center.y >= 0.65f) continue;
                // A bumper stands up (not a flat under-tray) and is the outermost piece at its end of the car.
                if (b.size.y < 0.08f || (front ? b.max.z < info.Body.max.z - 0.15f : b.min.z > info.Body.min.z + 0.15f)) continue;
                if (BayMaterial(piece, i)) continue;
                // Wide, tall and low: the bumper rather than the grille panel above it.
                float score = b.size.x * b.size.y * Mathf.Sqrt(piece.map.triangles[i]) * Mathf.Clamp(1.1f - b.center.y, 0.2f, 1f);
                if (score > bestScore) { bestScore = score; bestPiece = piece; bestIsland = i; }
            }
        }
        if (bestPiece == null || bestIsland < 0)
        {
            var near = new System.Text.StringBuilder();
            int listed = 0;
            foreach (Piece piece in islandMaps)
                for (int i = 0; i < piece.map.bounds.Count && listed < 10; i++)
                {
                    Bounds b = piece.map.bounds[i];
                    if ((front ? b.center.z <= edge : b.center.z >= edge) || b.size.x < 0.6f) continue;
                    listed++;
                    near.Append(near.Length > 0 ? "; " : "").Append(piece.renderer.name).Append(" #").Append(i).Append(' ').Append(piece.map.triangles[i])
                        .Append(" tris at (").Append(b.center.x.ToString("0.00")).Append(", ").Append(b.center.y.ToString("0.00")).Append(", ")
                        .Append(b.center.z.ToString("0.00")).Append(") size (").Append(b.size.x.ToString("0.00")).Append(", ").Append(b.size.y.ToString("0.00"))
                        .Append(", ").Append(b.size.z.ToString("0.00")).Append(')');
                }
            Debug.Log("[Test Drive] Parts: no " + Name(kind).ToLowerInvariant() + " island beyond z " + edge.ToString("0.00") + " (body " +
                      info.Body.min.z.ToString("0.00") + " to " + info.Body.max.z.ToString("0.00") + "); wide pieces there: " + (near.Length > 0 ? near.ToString() : "none"));
            return null;
        }
        Bounds panel = bestPiece.map.bounds[bestIsland];
        Bounds hold = panel;
        // Wider and taller only: grown in depth, the box reached into the engine bay (the M4's took 40 islands of
        // Object_21 and 30 of the radiator Object_9).
        hold.Expand(new Vector3(0.08f, 0.08f, 0f));
        Bounds body = info.Body;
        Piece keepPiece = bestPiece;
        int keepIsland = bestIsland;
        System.Func<Piece, int, float[], bool> keep = (piece, i, outward) =>
        {
            if (piece == keepPiece && i == keepIsland) return true;
            if (BayMaterial(piece, i)) return false;
            Bounds b = piece.map.bounds[i];
            // at the body's end face, and mostly facing out of the body
            if (front ? b.max.z < body.max.z - 0.12f : b.min.z > body.min.z + 0.12f) return false;
            return outward != null && i < outward.Length && outward[i] >= 0.6f;
        };
        return ExtractPart(kind, panel.center, hold, model, root, toCar, candidates, null, "islands", null, keep, body);
    }

    /// <summary>True when an island has triangles of an engine, radiator or interior material.</summary>
    private static bool BayMaterial(Piece piece, int island)
    {
        Material[] materials = piece.renderer.sharedMaterials;
        int[][] owner = piece.map.island;
        for (int s = 0; s < owner.Length && s < materials.Length; s++)
        {
            if (materials[s] == null || !HasAny(materials[s].name, BayWords)) continue;
            int[] ids = owner[s];
            for (int t = 0; t < ids.Length; t++)
                if (ids[t] == island) return true;
        }
        return false;
    }

    /// <summary>
    /// For each island of a piece, the share of its area that faces out of the body box (the face normal against the
    /// outward normal of the box face nearest the triangle, dot above 0.3).
    /// </summary>
    private static float[] OutwardShare(Piece piece, Bounds body)
    {
        int n = piece.map.bounds.Count;
        var total = new float[n];
        var outward = new float[n];
        MeshFilter filter = piece.renderer.GetComponent<MeshFilter>();
        Mesh mesh = filter != null ? filter.sharedMesh : null;
        if (mesh == null || !mesh.isReadable) return outward;
        Vector3[] v = mesh.vertices;
        Matrix4x4 m = piece.toCar;
        float flip = m.determinant < 0f ? -1f : 1f;
        int[][] owner = piece.map.island;
        int[][] tris = piece.map.selection.triangles;
        for (int s = 0; s < owner.Length && s < tris.Length; s++)
        {
            int[] ids = owner[s], t3 = tris[s];
            if (ids == null || t3 == null) continue;
            for (int t = 0, i = 0; t + 2 < t3.Length && i < ids.Length; t += 3, i++)
            {
                int id = ids[i];
                if (id < 0 || id >= n) continue;
                Vector3 a = m.MultiplyPoint3x4(v[t3[t]]), b = m.MultiplyPoint3x4(v[t3[t + 1]]), c = m.MultiplyPoint3x4(v[t3[t + 2]]);
                Vector3 cross = Vector3.Cross(b - a, c - a) * flip;
                float area = cross.magnitude;
                if (area < 1e-12f) continue;
                total[id] += area;
                if (Vector3.Dot(cross / area, NearestFaceNormal(body, (a + b + c) / 3f)) > 0.3f) outward[id] += area;
            }
        }
        for (int i = 0; i < n; i++) outward[i] = total[i] > 0f ? outward[i] / total[i] : 0f;
        return outward;
    }

    /// <summary>The outward normal of the box face nearest a point.</summary>
    private static Vector3 NearestFaceNormal(Bounds box, Vector3 p)
    {
        Vector3 mn = box.min, mx = box.max;
        float best = Mathf.Abs(mx.z - p.z);
        Vector3 n = Vector3.forward;
        float d;
        if ((d = Mathf.Abs(p.z - mn.z)) < best) { best = d; n = Vector3.back; }
        if ((d = Mathf.Abs(mx.x - p.x)) < best) { best = d; n = Vector3.right; }
        if ((d = Mathf.Abs(p.x - mn.x)) < best) { best = d; n = Vector3.left; }
        if ((d = Mathf.Abs(mx.y - p.y)) < best) { best = d; n = Vector3.up; }
        if ((d = Mathf.Abs(p.y - mn.y)) < best) { n = Vector3.down; }
        return n;
    }

    /// <summary>A door mirror: the named glass (if any) and the body pieces round it that stand out of the body side at
    /// the belt line, just behind the front door edge.</summary>
    private Part Mirror(Kind kind, float side, List<Transform> seeds, TestDriveCarBuildInfo info, List<MeshRenderer> candidates,
        Transform root, Matrix4x4 toCar, float halfWidth, float doorFront)
    {
        Bounds zone;
        bool seeded = seeds != null && seeds.Count > 0;
        if (seeded)
        {
            Bounds s = new Bounds();
            bool found = false;
            foreach (Transform t in seeds)
                if (Box(t, toCar, out Bounds b)) { if (!found) { s = b; found = true; } else s.Encapsulate(b); }
            if (!found) return null;
            zone = s;
            zone.Expand(new Vector3(0.24f, 0.24f, 0.3f));
        }
        else
        {
            float inner = halfWidth - 0.3f, outer = halfWidth + 0.45f;
            Vector3 lo = new Vector3(side < 0f ? -outer : inner, info.BeltY - 0.12f, doorFront - 0.7f);
            Vector3 hi = new Vector3(side < 0f ? -inner : outer, info.BeltY + 0.35f, doorFront + 0.25f);
            zone = new Bounds((lo + hi) * 0.5f, hi - lo);
        }
        // The pieces: wholly in the zone, outside the body side, small, at the belt line.
        Matrix4x4 rootFromWorld = root.worldToLocalMatrix;
        Bounds found2 = new Bounds();
        bool any = false;
        foreach (MeshRenderer r in candidates)
        {
            if (r == null || IsGlass(r)) continue;
            MeshFilter f = r.GetComponent<MeshFilter>();
            if (f == null || f.sharedMesh == null) continue;
            Bounds reach = TestDriveWheelRig.CarBox(rootFromWorld * r.transform.localToWorldMatrix, f.sharedMesh.bounds);
            if (!reach.Intersects(zone)) continue;
            // A separate small mesh wholly in the zone needs no island map.
            if (seeded && seeds.Contains(r.transform)) continue;
            Piece piece = MapOf(islandMaps, r, rootFromWorld);
            if (piece == null) continue;
            for (int i = 0; i < piece.map.bounds.Count; i++)
            {
                Bounds b = piece.map.bounds[i];
                Vector3 size = b.size;
                // Small, centred near the body side and reaching out past it (the side profile leaves the mirrors out of
                // the half width, so a mirror's outer end always stands beyond it).
                if (!Inside(b, zone) || Mathf.Abs(b.center.x) <= halfWidth - 0.12f || size.x >= 0.32f || size.y >= 0.32f || size.z >= 0.32f) continue;
                if (Mathf.Max(Mathf.Abs(b.min.x), Mathf.Abs(b.max.x)) < halfWidth + 0.01f) continue;
                if (b.center.y < info.BeltY - 0.05f - 0.06f || b.center.y > info.BeltY + 0.3f + 0.06f) continue;
                if (!seeded && (b.center.z > doorFront + 0.15f || b.center.z < doorFront - 0.6f)) continue;
                if (piece.map.triangles[i] < 4) continue;
                if (!any) { found2 = b; any = true; }
                else found2.Encapsulate(b);
            }
        }
        if (!any && !seeded)
        {
            // Nothing qualified: log what is there, for tuning.
            var near = new System.Text.StringBuilder();
            Bounds wide = zone;
            wide.Expand(0.3f);
            int listed = 0;
            foreach (Piece piece in islandMaps)
                for (int i = 0; i < piece.map.bounds.Count && listed < 10; i++)
                {
                    Bounds b = piece.map.bounds[i];
                    if (!wide.Contains(b.center) || piece.map.triangles[i] < 4) continue;
                    listed++;
                    near.Append(near.Length > 0 ? "; " : "").Append(piece.renderer.name).Append(" #").Append(i).Append(' ').Append(piece.map.triangles[i])
                        .Append(" tris at (").Append(b.center.x.ToString("0.00")).Append(", ").Append(b.center.y.ToString("0.00")).Append(", ")
                        .Append(b.center.z.ToString("0.00")).Append(") size (").Append(b.size.x.ToString("0.00")).Append(", ").Append(b.size.y.ToString("0.00"))
                        .Append(", ").Append(b.size.z.ToString("0.00")).Append(')');
                }
            Debug.Log("[Test Drive] Parts: no " + Name(kind).ToLowerInvariant() + " island in the zone " + zone.center.ToString("F2") + " size " +
                      zone.size.ToString("F2") + " (half width " + halfWidth.ToString("0.00") + ", belt " + info.BeltY.ToString("0.00") + ", door front " +
                      doorFront.ToString("0.00") + "); pieces near it: " + (near.Length > 0 ? near.ToString() : "none"));
            return null;
        }
        Bounds hold = any ? found2 : zone;
        if (seeded)
            foreach (Transform t in seeds)
                if (Box(t, toCar, out Bounds b)) hold.Encapsulate(b);
        if (hold.size.x > 0.45f || hold.size.y > 0.45f || hold.size.z > 0.5f)
        {
            // The pieces found reach too far to be one mirror: keep the glass alone.
            if (!seeded) return null;
            any = false;
            hold = new Bounds();
            bool f0 = false;
            foreach (Transform t in seeds)
                if (Box(t, toCar, out Bounds b)) { if (!f0) { hold = b; f0 = true; } else hold.Encapsulate(b); }
        }
        hold.Expand(0.02f);
        // Pivot at the inner edge, where the mirror meets the door.
        Vector3 pivot = new Vector3(side < 0f ? hold.max.x : hold.min.x, hold.center.y, hold.center.z);
        Transform parent = seeded ? seeds[0].parent : null;
        Part part = ExtractPart(kind, pivot, hold, root.Find("Model"), root, toCar, any ? candidates : null, seeds, seeded ? "named glass + islands" : "islands", parent);
        if (part != null) AddTrigger(part);
        return part;
    }

    private static bool IsBayRenderer(Renderer r)
    {
        if (HasAny(r.name, BayWords)) return true;
        Material[] materials = r.sharedMaterials;
        for (int i = 0; i < materials.Length; i++)
            if (materials[i] != null && HasAny(materials[i].name, BayWords)) return true;
        return false;
    }

    /// <summary>A bumper piece lies within 0.12 m of the body's front (rear) face.</summary>
    private static bool NearEnd(Bounds b, Bounds body, Kind kind)
    {
        return kind == Kind.RearBumper ? b.min.z <= body.min.z + 0.12f : b.max.z >= body.max.z - 0.12f;
    }

    private static bool Inside(Bounds b, Bounds zone)
    {
        return b.min.x >= zone.min.x && b.min.y >= zone.min.y && b.min.z >= zone.min.z &&
               b.max.x <= zone.max.x && b.max.y <= zone.max.y && b.max.z <= zone.max.z;
    }

    private static readonly string[] LampMaterialWords = { "headlight", "head light", "taillight", "tail light", "lamp", "lens", "indicator", "reflector" };

    private static bool IsLamp(Renderer r)
    {
        if (HasAny(r.name, LampMaterialWords)) return true;
        Material[] materials = r.sharedMaterials;
        for (int i = 0; i < materials.Length; i++)
            if (materials[i] != null && HasAny(materials[i].name, LampMaterialWords)) return true;
        return false;
    }

    /// <summary>A glass pane (every material the clear glass): never a part. A body mesh whose glass was cut out keeps
    /// the glass material on an empty sub-mesh and still counts as body.</summary>
    private static bool IsGlass(Renderer r)
    {
        Material[] materials = r.sharedMaterials;
        bool any = false;
        for (int i = 0; i < materials.Length; i++)
        {
            if (materials[i] == null) continue;
            if (!materials[i].name.EndsWith("(clear)")) return false;
            any = true;
        }
        return any;
    }

    /// <summary>
    /// Cuts every island wholly inside <paramref name="hold"/> out of the candidate meshes (as the builder cuts an
    /// island door) into children of a new part node at <paramref name="pivot"/>; separate meshes wholly inside it and
    /// the seeds are moved under the node too.
    /// </summary>
    private Part ExtractPart(Kind kind, Vector3 pivot, Bounds hold, Transform model, Transform root, Matrix4x4 toCar,
        List<MeshRenderer> candidates, List<Transform> seeds, string how, Transform parent = null,
        System.Func<Piece, int, float[], bool> keep = null, Bounds body = default)
    {
        int rejected = 0;
        string name = Name(kind);
        var cuts = new List<KeyValuePair<Piece, HashSet<int>>>();
        var wholes = new List<Transform>();
        int islands = 0;
        if (candidates != null)
        {
            Matrix4x4 rootFromWorld = root.worldToLocalMatrix;
            foreach (MeshRenderer r in candidates)
            {
                if (r == null || IsGlass(r)) continue;
                MeshFilter f = r.GetComponent<MeshFilter>();
                if (f == null || f.sharedMesh == null) continue;
                Bounds reach = TestDriveWheelRig.CarBox(rootFromWorld * r.transform.localToWorldMatrix, f.sharedMesh.bounds);
                if (!reach.Intersects(hold)) continue;
                if (seeds != null && seeds.Contains(r.transform)) continue;
                // A small separate mesh (a lamp, a plate, a grille) wholly inside goes whole, if nothing hangs below it.
                if (r.transform == root) continue;
                if (Inside(reach, hold) && r.transform.childCount == 0 && reach.size.magnitude < hold.size.magnitude)
                {
                    if (keep != null && (IsBayRenderer(r) || !NearEnd(reach, body, kind))) { rejected++; continue; }
                    wholes.Add(r.transform);
                    continue;
                }
                // Lamp meshes are never cut: the lights code drives their sub-meshes on this very renderer. Cabin trim
                // (floor, panels) that happens to reach into the part's box stays in the car.
                if (IsLamp(r) || r.name.IndexOf("interior", System.StringComparison.OrdinalIgnoreCase) >= 0) continue;
                Piece piece = MapOf(islandMaps, r, rootFromWorld);
                if (piece == null) continue;
                var set = new HashSet<int>();
                float[] outward = keep != null ? OutwardShare(piece, body) : null;
                for (int i = 0; i < piece.map.bounds.Count; i++)
                {
                    if (!Inside(piece.map.bounds[i], hold) || piece.map.triangles[i] == 0) continue;
                    if (keep != null && !keep(piece, i, outward)) { rejected++; continue; }
                    set.Add(i);
                }
                if (set.Count == 0) continue;
                // Never cut a piece that already holds most of the mesh (the body shell itself).
                int total = 0, taken = 0;
                for (int i = 0; i < piece.map.triangles.Count; i++) total += piece.map.triangles[i];
                foreach (int i in set) taken += piece.map.triangles[i];
                if (taken == total) { wholes.Add(r.transform); continue; }
                cuts.Add(new KeyValuePair<Piece, HashSet<int>>(piece, set));
                islands += set.Count;
            }
        }
        if (cuts.Count == 0 && wholes.Count == 0 && (seeds == null || seeds.Count == 0)) return null;
        Transform holder = parent != null ? parent : model != null ? model : root;
        // A mirror cut (even partly) from the driver's door swings with the door.
        if (parent == null && vehicle != null && vehicle.DoorHinge != null)
        {
            foreach (var cut in cuts)
                if (cut.Key.renderer.transform.IsChildOf(vehicle.DoorHinge)) { holder = cut.Key.renderer.transform.parent; break; }
            foreach (Transform t in wholes)
                if (t.IsChildOf(vehicle.DoorHinge)) { holder = t.parent; break; }
        }
        Transform node = NewNode("Part - " + name, root, pivot, holder);
        var sources = new System.Text.StringBuilder(how);
        foreach (var cut in cuts)
        {
            MeshRenderer renderer = cut.Key.renderer;
            MeshFilter filter = renderer.GetComponent<MeshFilter>();
            Mesh source = filter.sharedMesh;
            // The island map may be stale if an earlier part was cut from this mesh: rebuild it then.
            TestDriveMeshCut.IslandMap map = cut.Key.map;
            if (map.Pick(cut.Value) == 0) continue;
            Mesh partMesh = TestDriveMeshCut.Extract(source, cut.Key.toCar, map.selection, pivot, source.name + " " + name);
            Mesh rest = TestDriveMeshCut.Remainder(source, map.selection, source.name + " Without " + name);
            // The node has the car's axes and a world scale of 1, so the extracted car-space vertices fit it as they are.
            var go = new GameObject(renderer.name + " " + name) { layer = renderer.gameObject.layer };
            go.transform.SetParent(node, false);
            go.AddComponent<MeshFilter>().sharedMesh = partMesh;
            MeshRenderer copy = go.AddComponent<MeshRenderer>();
            copy.sharedMaterials = renderer.sharedMaterials;
            copy.shadowCastingMode = renderer.shadowCastingMode;
            copy.receiveShadows = renderer.receiveShadows;
            copy.lightProbeUsage = renderer.lightProbeUsage;
            copy.reflectionProbeUsage = renderer.reflectionProbeUsage;
            filter.sharedMesh = rest;
            sources.Append(sources.Length > how.Length ? ", " : ": ").Append(renderer.name).Append(" x").Append(cut.Value.Count);
            var islandLog = new System.Text.StringBuilder();
            for (int i = 0; i < map.bounds.Count; i++)
                if (cut.Value.Contains(i))
                {
                    Bounds b = map.bounds[i];
                    islandLog.Append(islandLog.Length > 0 ? "; " : "").Append('#').Append(i).Append(' ').Append(map.triangles[i]).Append(" tris at (")
                             .Append(b.center.x.ToString("0.00")).Append(", ").Append(b.center.y.ToString("0.00")).Append(", ").Append(b.center.z.ToString("0.00"))
                             .Append(") size (").Append(b.size.x.ToString("0.00")).Append(", ").Append(b.size.y.ToString("0.00")).Append(", ")
                             .Append(b.size.z.ToString("0.00")).Append(')');
                }
            Debug.Log("[Test Drive] Parts: " + name.ToLowerInvariant() + " islands of " + renderer.name + ": " + islandLog);
            // The remainder keeps the same vertices, so the map stays valid once the cut islands are left out.
            ShrinkMap(cut.Key, cut.Value);
        }
        foreach (Transform t in wholes)
        {
            t.SetParent(node, true);
            sources.Append(sources.Length > how.Length ? ", " : ": ").Append(t.name);
        }
        if (seeds != null)
            foreach (Transform t in seeds)
            {
                t.SetParent(node, true);
                sources.Append(sources.Length > how.Length ? ", " : ": ").Append(t.name);
            }
        if (rejected > 0) Debug.Log("[Test Drive] Parts: " + name.ToLowerInvariant() + ": " + rejected + " islands or meshes left on the body (bay or interior material, inward-facing, or away from the end face)");
        Part part = Register(kind, node, toCar, root);
        if (part == null)
        {
            Destroy(node.gameObject);
            return null;
        }
        part.islands = islands;
        part.source = sources.ToString();
        return part;
    }

    /// <summary>After a cut the island ids stay valid (the remainder keeps every vertex); the cut islands are emptied so
    /// a later part never picks them again.</summary>
    private static void ShrinkMap(Piece piece, HashSet<int> cut)
    {
        foreach (int i in cut)
        {
            piece.map.bounds[i] = new Bounds(new Vector3(0f, -100f, 0f), Vector3.zero);
            piece.map.triangles[i] = 0;
        }
        // Triangles of cut islands are no longer in the mesh: mark them so Pick never selects them.
        int[][] island = piece.map.island;
        for (int s = 0; s < island.Length; s++)
            for (int t = 0; t < island[s].Length; t++)
                if (cut.Contains(island[s][t])) island[s][t] = -1;
        // The remainder's triangle lists no longer hold the cut triangles: rebuild the selection's lists from the mesh.
        Mesh mesh = piece.renderer.GetComponent<MeshFilter>().sharedMesh;
        var selection = piece.map.selection;
        for (int s = 0; s < mesh.subMeshCount && s < selection.triangles.Length; s++)
        {
            int[] tris = mesh.GetTopology(s) == MeshTopology.Triangles ? mesh.GetTriangles(s) : new int[0];
            var ids = new int[tris.Length / 3];
            int k = 0;
            for (int t = 0; t < island[s].Length; t++)
                if (island[s][t] >= 0 && k < ids.Length) ids[k++] = island[s][t];
            selection.triangles[s] = tris;
            selection.picked[s] = new bool[tris.Length / 3];
            island[s] = ids;
        }
    }

    private void AddTrigger(Part part)
    {
        // Ignore Raycast: queries hit triggers in this project, and nothing should aim at a mirror's touch zone.
        var go = new GameObject("Mirror Trigger") { layer = 2 };
        go.transform.SetParent(part.node, false);
        go.transform.localPosition = Vector3.zero;
        go.transform.localRotation = Quaternion.identity;
        BoxCollider box = go.AddComponent<BoxCollider>();
        box.isTrigger = true;
        Vector3 scale = part.node.lossyScale;
        Vector3 inv = new Vector3(1f / Mathf.Max(1e-4f, Mathf.Abs(scale.x)), 1f / Mathf.Max(1e-4f, Mathf.Abs(scale.y)), 1f / Mathf.Max(1e-4f, Mathf.Abs(scale.z)));
        box.center = Vector3.Scale(part.localBox.center, inv);
        box.size = Vector3.Scale(part.localBox.size + new Vector3(0.02f, 0.02f, 0.02f), inv);
        part.trigger = box;
        MirrorTouch touch = go.AddComponent<MirrorTouch>();
        touch.owner = this;
        touch.part = part;
    }

    /// <summary>Forwards a mirror trigger's touches to its car.</summary>
    private sealed class MirrorTouch : MonoBehaviour
    {
        public TestDriveCarParts owner;
        public Part part;

        private void OnTriggerEnter(Collider other)
        {
            if (owner != null) owner.Touched(part, other);
        }
    }

    // ------------------------------------------------------------------ hits

    private void OnEnable()
    {
        if (structureHandler == null) structureHandler = OnStructure;
        TestDriveStructureBus.Changed -= structureHandler;
        TestDriveStructureBus.Changed += structureHandler;
        TestDriveCrashBus.Impact += OnImpact;
        if (!live.Contains(this)) live.Add(this);
    }

    private void OnDisable()
    {
        if (structureHandler != null) TestDriveStructureBus.Changed -= structureHandler;
        TestDriveCrashBus.Impact -= OnImpact;
        live.Remove(this);
    }

    private void OnDestroy()
    {
        if (vehicle != null) vehicle.Repairing -= OnRepairing;
    }

    /// <summary>Crash bus: records each part's severity; the physics follows in FixedUpdate. No allocation.</summary>
    private void OnImpact(TestDriveCrashEvent e)
    {
        if (e.Car != transform || e.Scrape || e.DeltaV < 1f) return;
        for (int i = 0; i < parts.Count; i++)
        {
            Part p = parts[i];
            if (p.state == State.Detached || p.node == null) continue;
            float sev = Severity(p, e.Point, e.DeltaV);
            if (sev > p.pending)
            {
                p.pending = sev;
                p.pendingPoint = e.Point;
                p.pendingDirection = e.Direction;
                p.pendingOther = e.Other;
                // The deformation's own figure (0.035 s per m/s against rigid things, 0.03 against a car), capped.
                p.pendingCrush = Mathf.Min(0.55f, (e.Class == TestDriveCrashClass.Car ? 0.03f : 0.035f) * e.DeltaV);
                anyPending = true;
            }
        }
    }

    /// <summary>dv falling off over 0.9 m from the part's box (measured in the part's own frame, so a hanging part is
    /// measured where it hangs).</summary>
    public static float Severity(Part p, Vector3 worldPoint, float dv)
    {
        Vector3 local = p.node.InverseTransformPoint(worldPoint);
        Vector3 scale = p.node.lossyScale;
        local = Vector3.Scale(local, scale);
        float d = Mathf.Sqrt(p.localBox.SqrDistance(local));
        return dv * Mathf.Clamp01(1f - d / Falloff);
    }

    /// <summary>The mirrors stand outside the body colliders: their triggers measure the speed of whatever they brush.</summary>
    private void Touched(Part p, Collider other)
    {
        if (p == null || other == null || other.isTrigger || other.transform.IsChildOf(transform) || other.gameObject.layer == DebrisLayer) return;
        if (vehicle == null || vehicle.Body == null || p.trigger == null || !p.trigger.enabled || p.state == State.Detached) return;
        Vector3 at = p.trigger.bounds.center;
        Vector3 v = vehicle.Body.GetPointVelocity(at);
        Rigidbody otherBody = other.attachedRigidbody;
        if (otherBody != null) v -= otherBody.GetPointVelocity(at);
        v.y = 0f;
        float speed = v.magnitude;
        lastTouch = other;
        LastTouchSpeed = speed;
        if (speed <= p.pending) return;
        p.pending = speed;
        p.pendingPoint = at;
        // The way the obstacle pushes the mirror: against the car's motion past it.
        p.pendingDirection = speed > 1e-3f ? -v / speed : -transform.forward;
        p.pendingStopped = true;
        anyPending = true;
    }

    /// <summary>Diagnostics: what a mirror last brushed and how fast.</summary>
    public string LastTouch => lastTouch != null ? lastTouch.name : string.Empty;
    private Collider lastTouch;
    public float LastTouchSpeed { get; private set; }

    private Vector3 lastCarPosition;
    private Quaternion lastCarRotation = Quaternion.identity;
    private bool lastCarKnown;

    /// <summary>The car was put somewhere else (parked, recovered, a bench launch): a part hanging on its hinge goes along
    /// rather than being torn off by the jump.</summary>
    private void CarryLooseParts()
    {
        Rigidbody car = vehicle != null ? vehicle.Body : null;
        if (car == null) return;
        Vector3 position = car.position;
        Quaternion rotation = car.rotation;
        if (lastCarKnown && ((position - lastCarPosition).sqrMagnitude > 0.8f * 0.8f || Quaternion.Angle(rotation, lastCarRotation) > 20f))
        {
            Quaternion turn = rotation * Quaternion.Inverse(lastCarRotation);
            for (int i = 0; i < parts.Count; i++)
            {
                Part p = parts[i];
                if (p.state != State.Loose || p.body == null) continue;
                Vector3 at = position + turn * (p.body.position - lastCarPosition);
                Quaternion facing = turn * p.body.rotation;
                p.body.position = at;
                p.body.rotation = facing;
                p.node.SetPositionAndRotation(at, facing);
                p.body.linearVelocity = car.GetPointVelocity(at);
                p.body.angularVelocity = car.angularVelocity;
            }
        }
        lastCarPosition = position;
        lastCarRotation = rotation;
        lastCarKnown = true;
    }

    private void FixedUpdate()
    {
        CarryLooseParts();
        for (int i = 0; i < parts.Count; i++)
        {
            Part p = parts[i];
            // A broken joint (Unity removes it) means the part has come off.
            if (p.state == State.Loose && p.joint == null)
            {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                Debug.Log("[Test Drive] Parts: " + Name(p.kind).ToLowerInvariant() + " torn off its hinge");
#endif
                Detach(p, Vector3.zero, Vector3.zero, false);
            }
            else if (p.state == State.Loose && p.breakArmedAt > 0f && Time.time >= p.breakArmedAt)
            {
                p.breakArmedAt = 0f;
                p.joint.breakForce = BreakForce;
                p.joint.breakTorque = BreakTorque;
            }
            if (p.ignoreUntil > 0f && Time.time >= p.ignoreUntil)
            {
                if (p.state != State.Detached || FarFromBody(p)) StopIgnoring(p);
                else p.ignoreUntil = Time.time + IgnoreCheckSeconds;
            }
        }
        if (clipsChanged) ApplyClips();
        if (!anyPending) return;
        anyPending = false;
        for (int i = 0; i < parts.Count; i++)
        {
            Part p = parts[i];
            float sev = p.pending;
            p.pending = 0f;
            if (sev <= 0f || p.node == null) { p.pendingStopped = false; continue; }
            switch (p.kind)
            {
                case Kind.FrontBumper:
                case Kind.RearBumper:
                    // with a bumper cover in the crash lattice, its clips decide (ApplyClips); a hanging cover is torn off by a
                    // later hit
                    if (ClipDriven(p))
                    {
                        // what it hit, which it now starts inside of (crushed into it), no longer tears it off
                        if (p.state == State.Loose && p.pendingOther != null && p.ignoredOther != p.pendingOther) IgnoreOther(p);
                        TestDriveLattice l = Lattice;
                        if (p.state == State.Loose && sev > LooseDetach && l != null && l.Activations > p.looseActivation)
                            Detach(p, p.pendingPoint, p.pendingDirection, true);
                        break;
                    }
                    if (p.state == State.Attached)
                    {
                        if (sev > BumperDetach) Detach(p, p.pendingPoint, p.pendingDirection, true);
                        else if (sev > BumperLoose) Loosen(p, p.pendingPoint, sev);
                    }
                    else if (p.state == State.Loose && sev > LooseDetach) Detach(p, p.pendingPoint, p.pendingDirection, true);
                    break;
                case Kind.MirrorLeft:
                case Kind.MirrorRight:
                    if (p.state == State.Attached)
                    {
                        if (sev > MirrorDetach) Detach(p, p.pendingPoint, p.pendingDirection, true);
                        else if (sev > MirrorFold && !p.folded) Fold(p, p.pendingDirection);
                    }
                    p.pendingStopped = false;
                    break;
            }
        }
    }

    private void Update()
    {
        // With the crash lattice the bonnet and the boot lid take their shape from their sub-lattices (the latch breaks
        // there at 12 kN, then the panel buckles at its creases and lifts): no pop.
        if (Lattice != null) return;
        if (deform == null) deform = GetComponent<TestDriveDeform>();
        if (deform == null) return;
        for (int i = 0; i < parts.Count; i++)
        {
            Part p = parts[i];
            if (p.popped || p.node == null) continue;
            if (p.kind == Kind.Hood && deform.CrushFront > HoodCrush) Pop(p, -Random.Range(4f, 7f));
            else if (p.kind == Kind.Boot && deform.CrushRear > BootCrush) Pop(p, BootAngle);
        }
    }

    // ------------------------------------------------------------------ states

    private void Pop(Part p, float degrees)
    {
        p.popped = true;
        p.node.localRotation = p.restLocalRotation * Quaternion.AngleAxis(degrees, Vector3.right);
        Plastic(0.35f);
    }

    private void Fold(Part p, Vector3 direction)
    {
        p.folded = true;
        // Pushed back (the car passing an obstacle) folds the mirror back; pushed forward folds it forward.
        Vector3 d = transform.InverseTransformDirection(direction);
        bool back = d.z <= 0f;
        float side = p.kind == Kind.MirrorLeft ? -1f : 1f;
        // About +y a positive angle swings +x towards -z: the right mirror folds back with a positive angle.
        float angle = MirrorFoldAngle * (back ? side : -side);
        p.node.localRotation = p.restLocalRotation * Quaternion.AngleAxis(angle, Vector3.up);
        Plastic(0.3f);
    }

    private float CrushFront()
    {
        TestDriveLattice l = Lattice;
        if (l != null) return Mathf.Max(l.Crush(TestDriveRegion.NoseLeft), l.Crush(TestDriveRegion.NoseRight));
        if (deform == null) deform = GetComponent<TestDriveDeform>();
        return deform != null ? deform.CrushFront : 0f;
    }

    private float CrushRear()
    {
        TestDriveLattice l = Lattice;
        if (l != null) return Mathf.Max(l.Crush(TestDriveRegion.TailLeft), l.Crush(TestDriveRegion.TailRight));
        if (deform == null) deform = GetComponent<TestDriveDeform>();
        return deform != null ? deform.CrushRear : 0f;
    }

    // ------------------------------------------------------------------ the crash lattice

    private TestDriveLattice lattice;
    private bool latticeLooked;

    /// <summary>The car's crash lattice once it is built (step 390), else null.</summary>
    private TestDriveLattice Lattice
    {
        get
        {
            if (lattice == null && !latticeLooked)
            {
                lattice = TestDriveLattice.Of(transform);
                latticeLooked = lattice != null && lattice.Ready;
            }
            return lattice != null && lattice.Ready ? lattice : null;
        }
    }

    private int clipsFront, clipsRear;            // bit masks of the broken clips (front 0-7, rear 8-15)
    private Vector3 clipSumFront, clipSumRear;    // car-space sum of the broken clips' points
    private bool clipsChanged;
    private System.Action<TestDriveStructureEvent> structureHandler;

    /// <summary>True when the bumper cover has its own sub-lattice, whose clips then loosen and detach it.</summary>
    private bool ClipDriven(Part p)
    {
        TestDriveLattice l = Lattice;
        if (l == null || p.node == null) return false;
        int group = p.kind == Kind.FrontBumper ? TestDriveLattice.GroupBumperFront : TestDriveLattice.GroupBumperRear;
        if (p.clipGroup == 0)
        {
            p.clipGroup = -1;
            foreach (MeshRenderer r in p.node.GetComponentsInChildren<MeshRenderer>(true))
                if (l.GroupOf(r) == group) { p.clipGroup = group; break; }
        }
        return p.clipGroup == group;
    }

    /// <summary>Structure events: the bumper clips that broke. No allocation.</summary>
    private void OnStructure(TestDriveStructureEvent e)
    {
        if (e.Car != transform || !e.Broken || e.Member != TestDriveMember.BumperClip) return;
        int bit = 1 << (e.Index % FrontClips);
        if (e.Index < FrontClips)
        {
            if ((clipsFront & bit) != 0) return;
            clipsFront |= bit;
            clipSumFront += e.CarPoint;
        }
        else
        {
            if ((clipsRear & bit) != 0) return;
            clipsRear |= bit;
            clipSumRear += e.CarPoint;
        }
        clipsChanged = true;
    }

    private static int Count(int bits)
    {
        int n = 0;
        for (; bits != 0; bits &= bits - 1) n++;
        return n;
    }

    /// <summary>Two broken clips hang the cover on its far clips (the existing loose state); six tear it off.</summary>
    private void ApplyClips()
    {
        clipsChanged = false;
        for (int i = 0; i < parts.Count; i++)
        {
            Part p = parts[i];
            if ((p.kind != Kind.FrontBumper && p.kind != Kind.RearBumper) || p.node == null || p.state == State.Detached || !ClipDriven(p)) continue;
            bool front = p.kind == Kind.FrontBumper;
            int broken = Count(front ? clipsFront : clipsRear);
            if (broken < ClipsToLoosen) continue;
            int bits = front ? clipsFront : clipsRear;
            // The top row runs from the left end (clip 0) to the right end (clip 6); clip 7 is the bottom centre. The cover
            // hangs on the clips that held (its far clips) and comes off once every top clip broke.
            float intact = 0f;
            int held = 0;
            for (int c = 0; c < 7; c++)
                if ((bits & (1 << c)) == 0) { intact += c; held++; }
            // Torn off when every top clip broke in a hard hit (over 10 m/s, about 36 km/h), or in a later hit than the one
            // that left it hanging; a 25 km/h wall leaves it on its last clip even when that one goes at the end of the crush.
            TestDriveLattice l = Lattice;
            bool hard = l != null && l.LastImpactSpeed > HardHit;
            bool later = p.state == State.Loose && l != null && l.Activations > p.looseActivation;
            bool detach = held == 0 && (hard || later);
            if (p.state == State.Attached)
            {
                p.looseActivation = l != null ? l.Activations : 0;
                p.hingeRight = held > 0 ? intact / held >= 3f : (front ? clipSumFront : clipSumRear).x / broken < p.origin.x + p.localBox.center.x;
                // Loosen hinges at the end away from the point it is given: give it the other end.
                Vector3 centre = p.origin + p.localBox.center;
                Vector3 away = new Vector3(centre.x + (p.hingeRight ? -0.5f : 0.5f) * p.localBox.size.x, centre.y, centre.z);
                if (!detach)
                {
                    Loosen(p, transform.TransformPoint(away), 6f + broken);
                    IgnoreOverlaps(p);
                    // pressed against what it hit (which it no longer collides with), it swings out less far, so it does
                    // not pass through a wall into the kerb behind it and tear off there
                    if (p.joint != null)
                    {
                        p.joint.limits = new JointLimits { min = -25f, max = 5f, bounciness = 0.1f, bounceMinVelocity = 0.5f };
                        p.joint.spring = new JointSpring { spring = 40f, damper = 4f, targetPosition = -10f };
                    }
                    // the crush is still going on round it: the hinge holds until the structure settles
                    p.breakArmedAt = Time.time + ClipSettleSeconds;
                }
            }
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (detach) Debug.Log("[Test Drive] Parts: " + Name(p.kind).ToLowerInvariant() + " torn off: every top clip broke (" + broken + " clips, " +
                                  (hard ? "hard hit" : "a later hit") + ")");
#endif
            if (detach)
            {
                Vector3 mean = (front ? clipSumFront : clipSumRear) / broken;
                Detach(p, transform.TransformPoint(mean), front ? -transform.forward : transform.forward, true);
                IgnoreOverlaps(p);
            }
        }
    }

    /// <summary>
    /// A wheel that came off (all its suspension arms broken, <see cref="TestDriveVehicle"/>): the visible wheel becomes a
    /// 22 kg piece of debris on layer 26, inside the debris cap, until the repair puts it back.
    /// </summary>
    public void ShedWheel(Transform visual, bool left)
    {
        if (visual == null || vehicle == null) return;
        Part p = null;
        for (int i = 0; i < parts.Count; i++)
            if (parts[i].kind == Kind.Wheel && parts[i].node == visual) { p = parts[i]; break; }
        if (p == null)
        {
            p = Register(Kind.Wheel, visual, transform.worldToLocalMatrix, transform);
            if (p == null) return;
            p.source = "wheel " + (left ? "left" : "right");
        }
        if (p.state == State.Detached) return;
        Vector3 at = visual.position;
        Detach(p, at, (left ? 1f : -1f) * transform.right, true);
        if (p.body != null) p.body.angularVelocity = transform.TransformDirection(Vector3.right) * (vehicle.ForwardSpeed / Mathf.Max(0.2f, vehicle.WheelRadius));
    }

    /// <summary>The part's collider lies more than 1.5 m from the car's body box.</summary>
    private bool FarFromBody(Part p)
    {
        if (p.solid == null || vehicle == null) return true;
        Bounds world = p.solid.bounds;
        Vector3 local = transform.InverseTransformPoint(world.center);
        Bounds car = new Bounds();
        bool any = false;
        IReadOnlyList<BoxCollider> boxes = vehicle.CrushBoxes;
        for (int i = 0; i < boxes.Count; i++)
        {
            BoxCollider b = boxes[i];
            if (b == null) continue;
            Bounds bb = new Bounds(b.center, b.size);
            if (!any) { car = bb; any = true; } else car.Encapsulate(bb);
        }
        if (!any) return true;
        return Mathf.Sqrt(car.SqrDistance(local)) - world.extents.magnitude > IgnoreBodyDistance;
    }

    /// <summary>The part no longer collides with what knocked it loose (a wall it would otherwise start inside of, and be
    /// torn off by), until it is repaired.</summary>
    private static void IgnoreOther(Part p)
    {
        if (p.solid == null || p.pendingOther == null || p.pendingOther.isTrigger) return;
        // What was hit (the part would start inside it, crushed into it, and be torn off); the rest of the obstacle still
        // stops it, so a bumper hanging at a wall rests against the wall's face.
        if (!p.ignored.Contains(p.pendingOther)) p.ignored.Add(p.pendingOther);
        Physics.IgnoreCollision(p.solid, p.pendingOther, true);
        p.ignoredOther = p.pendingOther;
    }

    private static readonly Collider[] overlapBuffer = new Collider[16];

    /// <summary>
    /// A cover loosened by the structure (its clips broke before the crash bus names what was hit) ignores whatever its
    /// collider already overlaps, other than the road below it: a hinged 6 kg body pressed into a wall or a pole by the
    /// crushed car would otherwise fight its joint, and the joint can throw the whole car.
    /// </summary>
    private void IgnoreOverlaps(Part p)
    {
        if (p.solid == null) return;
        Transform t = p.solid.transform;
        Vector3 scale = t.lossyScale;
        Vector3 half = new Vector3(Mathf.Abs(p.solid.size.x * scale.x), Mathf.Abs(p.solid.size.y * scale.y), Mathf.Abs(p.solid.size.z * scale.z)) * 0.5f +
                       new Vector3(0.05f, 0.05f, 0.05f);
        Vector3 centre = t.TransformPoint(p.solid.center);
        float bottom = p.solid.bounds.min.y;
        int n = Physics.OverlapBoxNonAlloc(centre, half, overlapBuffer, t.rotation, ~((1 << DebrisLayer) | (1 << WheelLayer)), QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++)
        {
            Collider c = overlapBuffer[i];
            if (c == null || c == p.solid || c.transform.IsChildOf(transform) || c.bounds.max.y < bottom + 0.05f) continue;
            if (!p.ignored.Contains(c)) p.ignored.Add(c);
            Physics.IgnoreCollision(p.solid, c, true);
        }
    }

    private static void Unignore(Part p)
    {
        if (p.solid != null)
            for (int i = 0; i < p.ignored.Count; i++)
                if (p.ignored[i] != null) Physics.IgnoreCollision(p.solid, p.ignored[i], false);
        p.ignored.Clear();
        p.ignoredOther = null;
    }

    private Rigidbody MakeBody(Part p, float mass)
    {
        Transform node = p.node;
        node.SetParent(null, true);
        Rigidbody body = node.gameObject.AddComponent<Rigidbody>();
        body.mass = mass;
        body.linearDamping = 0.05f;
        body.angularDamping = 0.4f;
        body.interpolation = Quest ? RigidbodyInterpolation.None : RigidbodyInterpolation.Interpolate;
        body.collisionDetectionMode = Quest ? CollisionDetectionMode.Discrete : CollisionDetectionMode.ContinuousSpeculative;
        body.solverIterations = 12;
        // a part that starts inside something (the crushed body, a wall) eases out instead of shooting off
        body.maxDepenetrationVelocity = 1f;
        if (p.solid == null)
        {
            var go = new GameObject("Part Collider") { layer = DebrisLayer };
            go.transform.SetParent(node, false);
            p.solid = go.AddComponent<BoxCollider>();
        }
        p.solid.gameObject.layer = DebrisLayer;
        p.solid.enabled = true;
        Bounds b = p.localBox;
        Vector3 size = b.size, centre = b.center;
        if (p.kind == Kind.FrontBumper || p.kind == Kind.RearBumper)
        {
            // A thin shell at the bumper's outer face.
            // A thin shell at the bumper's outer face, set back by the crush (the meshes are pushed in, the box is not),
            // so it does not start inside what was hit.
            float depth = Mathf.Min(size.z, 0.12f);
            float crush = p.kind == Kind.FrontBumper ? CrushFront() : CrushRear();
            crush = Mathf.Clamp(Mathf.Max(crush, p.pendingCrush), 0f, Mathf.Max(0f, size.z - depth));
            centre.z = p.kind == Kind.FrontBumper ? b.max.z - crush - depth * 0.5f : b.min.z + crush + depth * 0.5f;
            // The upper two thirds only: a bumper hanging from one end then clears the road instead of dragging on it
            // (the drag would tear it off at once); its lowest edge may dip a few centimetres at the far end.
            float keep = size.y * 0.68f;
            centre.y = b.max.y - keep * 0.5f;
            size.y = keep;
            size.z = depth;
        }
        size = Vector3.Max(size, new Vector3(0.03f, 0.03f, 0.03f));
        Vector3 scale = node.lossyScale;
        Vector3 inv = new Vector3(1f / Mathf.Max(1e-4f, Mathf.Abs(scale.x)), 1f / Mathf.Max(1e-4f, Mathf.Abs(scale.y)), 1f / Mathf.Max(1e-4f, Mathf.Abs(scale.z)));
        p.solid.center = Vector3.Scale(centre, inv);
        p.solid.size = Vector3.Scale(size, inv);
        if (debrisMaterial == null)
            debrisMaterial = new PhysicsMaterial("Test Drive Debris") { dynamicFriction = 0.6f, staticFriction = 0.7f, bounciness = 0.08f };
        p.solid.sharedMaterial = debrisMaterial;
        if (p.trigger != null) p.trigger.enabled = false;
        Rigidbody car = vehicle.Body;
        body.linearVelocity = car.GetPointVelocity(node.TransformPoint(Vector3.Scale(b.center, inv)));
        body.angularVelocity = car.angularVelocity;
        p.body = body;
        return body;
    }

    /// <summary>Loose: hinged to the body at the end farther from the hit, free to swing out.</summary>
    private void Loosen(Part p, Vector3 worldPoint, float sev)
    {
        Rigidbody car = vehicle.Body;
        Vector3 hitLocal = transform.InverseTransformPoint(worldPoint);
        Vector3 centre = p.origin + p.localBox.center;
        Bounds b = p.localBox;
        // Hinge at the far end, at the bumper's centre height and depth.
        // A hit near the middle tears the driver's side free (the hinge stays at the passenger end), so the driver sees it.
        bool farRight = hitLocal.x < centre.x || Mathf.Abs(hitLocal.x - centre.x) < 0.15f;
        Vector3 anchorCar = new Vector3(p.origin.x + (farRight ? b.max.x - 0.05f : b.min.x + 0.05f), centre.y, centre.z);
        Rigidbody body = MakeBody(p, BumperMass);
        IgnoreOther(p);
        p.state = State.Loose;
        HingeJoint joint = p.node.gameObject.AddComponent<HingeJoint>();
        joint.connectedBody = car;
        joint.anchor = p.node.InverseTransformPoint(transform.TransformPoint(anchorCar));
        // The hinge axis is the car's up tilted 25 degrees towards the outside, so negative angles swing the free end out
        // of the car (forward for the front bumper, back for the rear) and let it sag towards the road: it hangs.
        Vector3 freeEnd = new Vector3(farRight ? -1f : 1f, 0f, 0f);
        Vector3 outward = p.kind == Kind.FrontBumper ? Vector3.forward : Vector3.back;
        float c = Mathf.Cos(HingeTilt * Mathf.Deg2Rad), sn = Mathf.Sin(HingeTilt * Mathf.Deg2Rad);
        Vector3 axisCar = Vector3.up;
        for (int k = 0; k < 4; k++)
        {
            Vector3 a = (k & 1) == 0 ? Vector3.up * c + outward * sn : Vector3.up * c - outward * sn;
            if ((k & 2) != 0) a = -a;
            // A small negative turn moves the free end by -(a x e): out of the car and down.
            Vector3 move = -Vector3.Cross(a, freeEnd);
            if (Vector3.Dot(move, outward) > 0f && Vector3.Dot(move, Vector3.up) < 0f) { axisCar = a; break; }
        }
        Vector3 axisWorld = transform.TransformDirection(axisCar);
        joint.axis = p.node.InverseTransformDirection(axisWorld);
        joint.autoConfigureConnectedAnchor = true;
        joint.enableCollision = false;
        joint.useLimits = true;
        joint.limits = new JointLimits { min = -60f, max = 5f, bounciness = 0.1f, bounceMinVelocity = 0.5f };
        joint.useSpring = true;
        joint.spring = new JointSpring { spring = 40f, damper = 4f, targetPosition = -15f };
        // Unbreakable while it settles (the crash is still going on round it); then it breaks at 1800 N or 450 N m.
        joint.breakForce = float.PositiveInfinity;
        joint.breakTorque = float.PositiveInfinity;
        p.breakArmedAt = Time.time + SettleSeconds;
        p.joint = joint;
        // Torn free at the near end: it starts to swing out.
        body.angularVelocity += -axisWorld * Mathf.Clamp(sev * 0.4f, 1.5f, 4f);
        IgnoreBody(p, true);
        p.ignoreUntil = -1f;
        Plastic(Mathf.Clamp01(sev / 12f));
    }

    private void Detach(Part p, Vector3 worldPoint, Vector3 direction, bool kick)
    {
        if (p.state == State.Detached || p.node == null) return;
        if (p.joint != null) { Destroy(p.joint); p.joint = null; }
        bool mirror = p.kind == Kind.MirrorLeft || p.kind == Kind.MirrorRight;
        Rigidbody body = p.body != null ? p.body : MakeBody(p, mirror ? MirrorMass : p.kind == Kind.Wheel ? WheelMass : BumperMass);
        if (p.folded) p.folded = false;
        p.state = State.Detached;
        p.detachedAt = Time.time;
        if (kick)
        {
            Vector3 at = worldPoint != Vector3.zero ? worldPoint : p.node.position;
            if (p.pendingStopped)
            {
                // Knocked off by something standing still (a post): it stays there, with a little of the car's speed.
                body.linearVelocity = vehicle.Body.GetPointVelocity(at) * 0.25f + Vector3.up * 0.8f;
            }
            else body.linearVelocity = vehicle.Body.GetPointVelocity(at) - direction.normalized * 1.5f;
            if (mirror) body.angularVelocity = Random.onUnitSphere * MirrorSpin;
        }
        p.pendingStopped = false;
        IgnoreBody(p, true);
        p.ignoreUntil = Time.time + IgnoreCheckSeconds;
        debris.Add(p);
        int budget = Quest ? QuestDebris : DesktopDebris;
        while (debris.Count > budget)
        {
            Part oldest = debris[0];
            debris.RemoveAt(0);
            if (oldest.node != null && oldest.state == State.Detached) oldest.node.gameObject.SetActive(false);
        }
        Plastic(mirror ? 0.4f : 0.8f);
    }

    private void IgnoreBody(Part p, bool ignore)
    {
        if (p.solid == null || vehicle == null) return;
        IReadOnlyList<BoxCollider> boxes = vehicle.CrushBoxes;
        for (int i = 0; i < boxes.Count; i++)
            if (boxes[i] != null) Physics.IgnoreCollision(p.solid, boxes[i], ignore);
        for (int i = 0; i < vehicle.Wheels.Count; i++)
            if (vehicle.Wheels[i].skid != null) Physics.IgnoreCollision(p.solid, vehicle.Wheels[i].skid, ignore);
    }

    private void StopIgnoring(Part p)
    {
        p.ignoreUntil = -1f;
        if (p.state == State.Detached) IgnoreBody(p, false);
    }

    private void Plastic(float level)
    {
        if (crashAudio == null) crashAudio = TestDriveCrashAudio.Of(transform);
        if (crashAudio != null) crashAudio.PlayPlastic(level);
    }

    // ------------------------------------------------------------------ repair

    private void OnRepairing(TestDriveVehicle v) => RepairAll();

    /// <summary>Every part back on the car at its rest pose: joints and bodies removed, folds and pops undone.</summary>
    public void RepairAll()
    {
        for (int i = 0; i < parts.Count; i++)
        {
            Part p = parts[i];
            if (p.node == null) continue;
            if (p.joint != null) { DestroyImmediate(p.joint); p.joint = null; }
            if (p.body != null) { DestroyImmediate(p.body); p.body = null; }
            Unignore(p);
            if (p.solid != null) p.solid.enabled = false;
            p.pendingOther = null;
            p.pendingCrush = 0f;
            if (p.trigger != null) p.trigger.enabled = true;
            debris.Remove(p);
            p.node.gameObject.SetActive(true);
            p.node.SetParent(p.restParent, false);
            p.node.localPosition = p.restLocalPosition;
            p.node.localRotation = p.restLocalRotation;
            p.node.localScale = p.restLocalScale;
            p.state = State.Attached;
            p.folded = false;
            p.popped = p.clamshell;
            p.pending = 0f;
            p.ignoreUntil = -1f;
            p.breakArmedAt = 0f;
        }
        anyPending = false;
        clipsFront = clipsRear = 0;
        clipSumFront = clipSumRear = Vector3.zero;
        clipsChanged = false;
    }

    /// <summary>A short status line for logs: each part's state.</summary>
    public string Status()
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < parts.Count; i++)
        {
            Part p = parts[i];
            sb.Append(i > 0 ? ", " : "").Append(Name(p.kind)).Append(' ').Append(p.state);
            if (p.folded) sb.Append(" folded");
            if (p.popped && !p.clamshell) sb.Append(" popped");
            if (p.state == State.Loose && p.joint != null) sb.Append(" (hinge ").Append(p.joint.angle.ToString("0")).Append(" deg)");
            if (p.node != null && p.state != State.Attached)
            {
                Vector3 c = p.node.position;
                sb.Append(" at (").Append(c.x.ToString("0.0")).Append(", ").Append(c.y.ToString("0.00")).Append(", ").Append(c.z.ToString("0.0")).Append(')');
                if (!p.node.gameObject.activeSelf) sb.Append(" put away");
            }
        }
        return sb.ToString();
    }
}
