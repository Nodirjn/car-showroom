using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

/// <summary>
/// Turns a copy of a showroom display car into a <see cref="TestDriveVehicle"/>: the copy is set nose along +Z with
/// its wheels on y = 0, its wheels are rigged and given wheel colliders, its driver's door gets a hinge (the model's
/// own door node, or a door cut out of a one-piece body mesh), the steering wheel a pivot, and the driver's eye point
/// is found from the cabin geometry (seat cushion and headlining). Everything is done once per car, at run time.
/// Other systems (lamps, centre screen, mirrors, damage, crash sound) hook in with <see cref="AddBuildStep"/>.
/// </summary>
public static class TestDriveCarBuilder
{
    private const float DoorDepth = 0.17f;
    /// <summary>Half the driver's seat's width round the eye's x, m (the M4's buckets reach 0.27 m out from it).</summary>
    private const float SeatHalfWidth = 0.27f;
    private const float SuspensionTarget = 0.5f;

    private struct BuildStep
    {
        public int order;
        public Action<TestDriveCarBuildInfo> run;
    }

    private static readonly Dictionary<string, BuildStep> steps = new Dictionary<string, BuildStep>();

    static TestDriveCarBuilder()
    {
        // The vehicle core's own steps; the other systems register theirs the same way.
        AddBuildStep("core.centre-screen", 200, TestDriveCenterScreen.Attach);
        AddBuildStep("core.mirrors", 210, TestDriveCarMirrors.Attach);
        AddBuildStep("core.crash-audio", 710, TestDriveCrashAudio.Attach);
        AddBuildStep("core.crash-haptics", 720, TestDriveCrashHaptics.Attach);
    }

    /// <summary>
    /// Registers a step that runs on every car built from now on, after the car is complete (physics, lights, sound)
    /// and before the vehicle is initialised, in ascending <paramref name="order"/>. Registering the same key again
    /// replaces the step. Reserved orders: 100 lamps, 200 centre screen, 210 mirrors, 300 detachable parts,
    /// 400 deformation, 500 glass, 600 crash intake, 700 crash effects, 710 crash audio, 720 haptics.
    /// </summary>
    public static void AddBuildStep(string key, int order, Action<TestDriveCarBuildInfo> step)
    {
        if (string.IsNullOrEmpty(key)) throw new ArgumentException("A build step needs a key.", nameof(key));
        if (step == null) { steps.Remove(key); return; }
        steps[key] = new BuildStep { order = order, run = step };
    }

    private static void RunBuildSteps(TestDriveCarBuildInfo info)
    {
        if (steps.Count == 0) return;
        var keys = new List<string>(steps.Keys);
        keys.Sort((a, b) =>
        {
            int c = steps[a].order.CompareTo(steps[b].order);
            return c != 0 ? c : string.CompareOrdinal(a, b);
        });
        for (int i = 0; i < keys.Count; i++)
        {
            try { steps[keys[i]].run(info); }
            catch (Exception e) { Debug.LogException(e); }
        }
    }

    public static TestDriveVehicle Build(GameObject template, TestDriveCarProfile profile)
    {
        var rootObject = new GameObject("Test Drive Car - " + profile.DisplayName);
        rootObject.SetActive(false);
        Transform root = rootObject.transform;
        template.transform.SetParent(root, true);
        template.name = "Model";
        StripShowroomComponents(template);
        HideInternals(template.transform, profile);
        template.SetActive(true);

        Normalise(root, template.transform, profile);
        List<TestDriveWheelRig.Wheel> rig = TestDriveWheelRig.Build(root);

        Bounds body = ModelBounds(root, template.transform, true);
        var vehicle = rootObject.AddComponent<TestDriveVehicle>();
        vehicle.Profile = profile;
        vehicle.HalfLength = body.size.z * 0.5f;
        vehicle.Height = body.max.y;

        // Axles from the rigged wheels, or typical proportions when the model has no recognisable wheels.
        float frontZ = 0f, rearZ = 0f, radius = 0f, track = 0f;
        int fronts = 0, rears = 0;
        for (int i = 0; i < rig.Count; i++)
        {
            radius += rig[i].radius;
            track += Mathf.Abs(rig[i].hub.x) * 2f;
            if (rig[i].front) { frontZ += rig[i].hub.z; fronts++; }
            else { rearZ += rig[i].hub.z; rears++; }
        }
        bool rigged = fronts == 2 && rears == 2;
        if (rigged)
        {
            frontZ /= fronts;
            rearZ /= rears;
            radius /= rig.Count;
            track /= rig.Count;
        }
        else
        {
            if (rig.Count > 0) Debug.LogWarning("[Test Drive] " + profile.DisplayName + ": found " + rig.Count +
                                                " wheels; the visible wheels will not turn.");
            frontZ = body.max.z - body.size.z * 0.19f;
            rearZ = body.min.z + body.size.z * 0.2f;
            radius = 0.32f;
            track = body.size.x * 0.82f;
        }
        vehicle.WheelBase = frontZ - rearZ;
        vehicle.Track = track;
        vehicle.WheelRadius = radius;

        List<MeshRenderer> bodyRenderers = BodyRenderers(root);
        SideProfile side = SideProfile.Measure(bodyRenderers, root, rearZ + radius + 0.2f, frontZ - radius - 0.2f, body.max.y);
        vehicle.HalfWidth = side.HalfWidth(body.max.y * 0.45f, body.extents.x);

        BuildSteering(root, template.transform, vehicle, bodyRenderers, frontZ, rearZ, body.max.y);
        BuildEye(root, vehicle, bodyRenderers, frontZ, track, body.max.y);
        BuildDoor(root, template.transform, vehicle, profile, bodyRenderers, side, frontZ, rearZ, radius, body.max.y);
        // A car without a driver's cluster (the Model 3) shows its instruments on the centre screen (build step 200).
        if (profile.HasDriverCluster) TestDriveCluster.Create(root, vehicle, bodyRenderers);
        ClearGlass(root);
        BuildPhysics(root, vehicle, profile, rig, rigged, frontZ, rearZ, radius, track, body);
        BuildLights(root, vehicle, radius);
        ShadeCabin(root, vehicle, bodyRenderers, frontZ, rearZ, radius, body);

        rootObject.AddComponent<AudioSource>();
        vehicle.Audio = rootObject.AddComponent<TestDriveAudio>();
        vehicle.TrafficMover = new TestDriveTraffic.Mover
        {
            Body = vehicle.Body,
            HalfLength = vehicle.HalfLength,
            HalfWidth = vehicle.HalfWidth
        };
        RunBuildSteps(new TestDriveCarBuildInfo
        {
            Root = root,
            Model = template.transform,
            Vehicle = vehicle,
            BodyRenderers = bodyRenderers,
            FrontZ = frontZ,
            RearZ = rearZ,
            WheelRadius = radius,
            Track = track,
            BeltY = vehicle.BeltY,
            Body = body,
            BodyBox = vehicle.BodyBox,
            CabinBox = vehicle.CabinBox
        });
        vehicle.Initialise();
        return vehicle;
    }

    // ------------------------------------------------------------------ model

    private static void StripShowroomComponents(GameObject model)
    {
        foreach (Collider c in model.GetComponentsInChildren<Collider>(true)) Object.DestroyImmediate(c);
        foreach (Rigidbody r in model.GetComponentsInChildren<Rigidbody>(true)) Object.DestroyImmediate(r);
        foreach (LODGroup l in model.GetComponentsInChildren<LODGroup>(true)) Object.DestroyImmediate(l);
        foreach (MonoBehaviour m in model.GetComponentsInChildren<MonoBehaviour>(true)) Object.DestroyImmediate(m);
        foreach (Renderer r in model.GetComponentsInChildren<Renderer>(true))
        {
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
            r.receiveShadows = true;
            r.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.BlendProbes;
            r.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.BlendProbes;
            r.probeAnchor = null;
            r.allowOcclusionWhenDynamic = true;
        }
    }

    /// <summary>Names of the model children that hold the cut-away internals (the Concept's chassis members and its V6):
    /// never drawn in the test drive, never measured as body, never taken for a part.</summary>
    public static readonly string[] InternalRoots = { "Internals", "V6_Engine_Prototype(Clone)" };

    /// <summary>True when <paramref name="node"/> lies under one of the model's <see cref="InternalRoots"/>.</summary>
    public static bool IsInternal(Transform node, Transform root)
    {
        for (Transform t = node; t != null && t != root; t = t.parent)
        {
            Transform parent = t.parent;
            if (parent == null || parent == root || parent.name == "Model")
                for (int i = 0; i < InternalRoots.Length; i++)
                    if (t.name == InternalRoots[i]) return true;
        }
        return false;
    }

    /// <summary>
    /// The copy's internals (the Concept's 'Internals' and 'V6_Engine_Prototype(Clone)') are switched off here, whatever
    /// the Car Explorer did before: renderers disabled and casting no shadow. A Quest player would otherwise draw about
    /// 1,200 extra renderers and 910k triangles.
    /// </summary>
    private static void HideInternals(Transform model, TestDriveCarProfile profile)
    {
        int hidden = 0;
        for (int i = 0; i < InternalRoots.Length; i++)
        {
            Transform inner = model.Find(InternalRoots[i]);
            if (inner == null) continue;
            foreach (Renderer r in inner.GetComponentsInChildren<Renderer>(true))
            {
                r.enabled = false;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                hidden++;
            }
        }
        if (hidden > 0) Debug.Log("[Test Drive] " + profile.DisplayName + ": " + hidden + " inner renderers hidden");
    }

    /// <summary>Centres the model on the root, wheels on y = 0, and rescales it when its length is implausible for
    /// the profile (a model imported in centimetres, for example).</summary>
    private static void Normalise(Transform root, Transform model, TestDriveCarProfile profile)
    {
        for (int pass = 0; pass < 2; pass++)
        {
            Bounds b = ModelBounds(root, model, false);
            if (b.size.z <= 0.01f) return;
            float scale = profile.Length / b.size.z;
            if (pass == 0 && (scale < 0.85f || scale > 1.15f))
            {
                model.localScale *= scale;
                model.localPosition *= scale;
                continue;
            }
            model.localPosition -= new Vector3(b.center.x, b.min.y, b.center.z);
            return;
        }
        Bounds last = ModelBounds(root, model, false);
        model.localPosition -= new Vector3(last.center.x, last.min.y, last.center.z);
    }

    private static Bounds ModelBounds(Transform root, Transform model, bool enabledOnly)
    {
        Matrix4x4 toCar = root.worldToLocalMatrix;
        bool found = false;
        Bounds bounds = new Bounds();
        foreach (MeshFilter filter in model.GetComponentsInChildren<MeshFilter>(true))
        {
            if (filter.sharedMesh == null) continue;
            MeshRenderer renderer = filter.GetComponent<MeshRenderer>();
            if (renderer == null || (enabledOnly && !renderer.enabled)) continue;
            Bounds b = TestDriveWheelRig.CarBox(toCar * filter.transform.localToWorldMatrix, filter.sharedMesh.bounds);
            if (!found) { bounds = b; found = true; }
            else bounds.Encapsulate(b);
        }
        return bounds;
    }

    private static List<MeshRenderer> BodyRenderers(Transform root)
    {
        var list = new List<MeshRenderer>();
        foreach (MeshRenderer renderer in root.GetComponentsInChildren<MeshRenderer>(true))
        {
            if (!renderer.enabled) continue;
            MeshFilter filter = renderer.GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null) continue;
            if (IsInternal(renderer.transform, root)) continue;
            if (TestDriveWheelRig.IsWheelPart(renderer.transform, root) || UnderWheelPivot(renderer.transform, root)) continue;
            list.Add(renderer);
        }
        return list;
    }

    private static bool UnderWheelPivot(Transform node, Transform root)
    {
        for (Transform t = node; t != null && t != root; t = t.parent)
            if (t.name.EndsWith(" Wheel Steer") || t.name.EndsWith(" Wheel Spin")) return true;
        return false;
    }

    // ------------------------------------------------------------------ cabin

    /// <summary>The outer surface of the body seen from the left: for each 2.5 cm of height, how far out (−x) the
    /// left side reaches over the doors' length. Mirrors, which sit at the front of the door, are left out.</summary>
    private sealed class SideProfile
    {
        private const float Bin = 0.025f;
        private float[] reach = new float[0];

        public static SideProfile Measure(List<MeshRenderer> renderers, Transform root, float zMin, float zMax, float height)
        {
            var profile = new SideProfile();
            int bins = Mathf.Max(1, Mathf.CeilToInt((height + 0.1f) / Bin));
            profile.reach = new float[bins];
            if (zMax <= zMin) return profile;
            float z0 = zMin, z1 = zMin + (zMax - zMin) * 0.7f;
            Matrix4x4 toCar = root.worldToLocalMatrix;
            for (int r = 0; r < renderers.Count; r++)
            {
                Mesh mesh = renderers[r].GetComponent<MeshFilter>().sharedMesh;
                if (!mesh.isReadable) continue;
                Matrix4x4 m = toCar * renderers[r].transform.localToWorldMatrix;
                Vector3[] vertices = mesh.vertices;
                for (int v = 0; v < vertices.Length; v++)
                {
                    Vector3 p = m.MultiplyPoint3x4(vertices[v]);
                    if (p.x >= 0f || p.z < z0 || p.z > z1 || p.y < 0f) continue;
                    int bin = Mathf.Min(bins - 1, (int)(p.y / Bin));
                    if (-p.x > profile.reach[bin]) profile.reach[bin] = -p.x;
                }
            }
            return profile;
        }

        /// <summary>Outer reach at a height, the largest of the neighbouring bins.</summary>
        public float At(float y)
        {
            if (reach.Length == 0) return 0f;
            int bin = Mathf.Clamp((int)(y / Bin), 0, reach.Length - 1);
            float best = 0f;
            for (int k = -2; k <= 2; k++)
            {
                int i = bin + k;
                if (i >= 0 && i < reach.Length) best = Mathf.Max(best, reach[i]);
            }
            return best;
        }

        public float HalfWidth(float y, float fallback)
        {
            float w = At(y);
            return w > 0.3f ? w : fallback;
        }
    }

    private static Transform FindNode(Transform root, System.Predicate<string> match)
    {
        foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
            if (match(t.name)) return t;
        return null;
    }

    /// <summary>A pivot at the steering wheel's centre whose local Z is the column axis (pointing forward), found
    /// from the wheel's vertices: the axis is the direction of least spread of the rim.</summary>
    private static void BuildSteering(Transform root, Transform model, TestDriveVehicle vehicle, List<MeshRenderer> bodyRenderers,
        float frontZ, float rearZ, float height)
    {
        // The rim itself when the model names it ("SteeringWheel"), else any steering node.
        Transform node = FindNode(model, n => TestDriveWheelRig.Has(n, "steeringwheel") || TestDriveWheelRig.Has(n, "steering_wheel") || TestDriveWheelRig.Has(n, "steering wheel"));
        if (node != null && node.parent != null && node.parent != model && TestDriveWheelRig.Has(node.parent.name, "steering") &&
            !TestDriveWheelRig.Has(node.parent.name, "column") && !TestDriveWheelRig.Has(node.parent.name, "dash"))
            node = node.parent;   // the rim's parts sit under one steering node: take them all
        if (node == null) node = FindNode(model, n => TestDriveWheelRig.Has(n, "steering") && !TestDriveWheelRig.Has(n, "column"));
        if (node == null)
        {
            BuildSteeringFromIsland(root, vehicle, bodyRenderers, frontZ, rearZ, height);
            return;
        }
        Matrix4x4 toCar = root.worldToLocalMatrix;
        var points = new List<Vector3>();
        foreach (MeshFilter filter in node.GetComponentsInChildren<MeshFilter>(true))
        {
            Mesh mesh = filter.sharedMesh;
            if (mesh == null || !mesh.isReadable) continue;
            Matrix4x4 m = toCar * filter.transform.localToWorldMatrix;
            Vector3[] vertices = mesh.vertices;
            int step = Mathf.Max(1, vertices.Length / 4000);
            for (int v = 0; v < vertices.Length; v += step) points.Add(m.MultiplyPoint3x4(vertices[v]));
        }
        Vector3 pivot = root.InverseTransformPoint(node.position);
        Vector3 axis = Vector3.forward;
        if (points.Count > 30)
        {
            Vector3 mean = Vector3.zero;
            for (int i = 0; i < points.Count; i++) mean += points[i];
            mean /= points.Count;
            float radius;
            TestDriveCabin.Fit(points, mean, out axis, out radius);
            vehicle.SteeringRadius = radius;
            // A dummy node usually sits at the hub; otherwise use the rim's centre.
            if ((pivot - mean).magnitude > 0.12f) pivot = mean;
        }
        if (Vector3.Dot(axis, Vector3.forward) < 0f) axis = -axis;
        // The column leans back toward the driver; a plane that came out sideways is not a steering wheel.
        if (Vector3.Dot(axis, Vector3.forward) < 0.5f) return;
        if (pivot.x > 0.05f || pivot.y < 0.4f) return;   // driver on the left, or in the middle (the concept car)

        var pivotObject = new GameObject("Steering Wheel Pivot");
        Transform p = pivotObject.transform;
        p.SetParent(root, false);
        p.localPosition = pivot;
        p.localRotation = Quaternion.LookRotation(axis, Vector3.up);
        node.SetParent(p, true);
        vehicle.SteeringPivot = p;
    }

    /// <summary>
    /// Models without a steering node (the E30, the M4) still model the wheel as its own ring of triangles inside a
    /// body mesh: it is found, moved into a mesh of its own and hung on a pivot, so it turns with the steering.
    /// </summary>
    private static void BuildSteeringFromIsland(Transform root, TestDriveVehicle vehicle, List<MeshRenderer> bodyRenderers,
        float frontZ, float rearZ, float height)
    {
        TestDriveCabin.SteeringWheel wheel = TestDriveCabin.FindWheelIsland(root, bodyRenderers, 0f, frontZ, rearZ, height, true);
        if (wheel == null) return;
        var pivotObject = new GameObject("Steering Wheel Pivot");
        Transform p = pivotObject.transform;
        p.SetParent(root, false);
        p.localPosition = wheel.centre;
        p.localRotation = Quaternion.LookRotation(wheel.axis, Vector3.up);
        vehicle.SteeringPivot = p;
        vehicle.SteeringRadius = wheel.radius;

        MeshRenderer renderer = wheel.renderer;
        Mesh source = renderer.GetComponent<MeshFilter>().sharedMesh;
        var islands = new HashSet<int> { wheel.island };
        if (wheel.map.Pick(islands) == 0) return;
        Matrix4x4 toCar = root.worldToLocalMatrix * renderer.transform.localToWorldMatrix;
        Mesh rim = TestDriveMeshCut.Extract(source, toCar, wheel.map.selection, wheel.centre, source.name + " Steering Wheel");
        Mesh rest = TestDriveMeshCut.Remainder(source, wheel.map.selection, source.name + " Without Steering Wheel");
        var part = new GameObject("Steering Wheel") { layer = renderer.gameObject.layer };
        part.transform.SetParent(p, false);
        part.transform.localRotation = Quaternion.Inverse(p.localRotation);   // vertices are in car axes
        part.AddComponent<MeshFilter>().sharedMesh = rim;
        MeshRenderer copy = part.AddComponent<MeshRenderer>();
        copy.sharedMaterials = renderer.sharedMaterials;
        copy.shadowCastingMode = renderer.shadowCastingMode;
        copy.lightProbeUsage = renderer.lightProbeUsage;
        copy.reflectionProbeUsage = renderer.reflectionProbeUsage;
        renderer.GetComponent<MeshFilter>().sharedMesh = rest;
    }

    /// <summary>The driver's eye: behind the steering wheel (or at typical proportions), 0.7 m above the seat cushion
    /// and at least 10 cm under the headlining, both measured from the cabin's triangles.</summary>
    private static void BuildEye(Transform root, TestDriveVehicle vehicle, List<MeshRenderer> bodyRenderers, float frontZ,
        float track, float height)
    {
        float driverX, eyeZ;
        if (vehicle.SteeringPivot != null)
        {
            Vector3 s = vehicle.SteeringPivot.localPosition;
            driverX = s.x;
            eyeZ = s.z - 0.5f;
        }
        else
        {
            driverX = -track * 0.5f * 0.52f;
            eyeZ = frontZ - vehicle.WheelBase * 0.615f;
        }
        float guess = height - 0.27f;
        // Seat cushion: upward faces just in front of the hip point (a percentile, so a bolster does not count);
        // headlining: downward faces above and ahead of the head (the headrest's underside is behind it).
        var cushions = new List<float>();
        float liner = float.PositiveInfinity;
        Matrix4x4 toCar = root.worldToLocalMatrix;
        for (int r = 0; r < bodyRenderers.Count; r++)
        {
            Mesh mesh = bodyRenderers[r].GetComponent<MeshFilter>().sharedMesh;
            if (!mesh.isReadable) continue;
            float localLiner = liner;
            TestDriveMeshCut.Select(mesh, toCar * bodyRenderers[r].transform.localToWorldMatrix, (a, b, c, n) =>
            {
                Vector3 m = (a + b + c) / 3f;
                if (Mathf.Abs(m.x - driverX) < 0.08f && Mathf.Abs(m.z - (eyeZ - 0.1f)) < 0.12f
                    && m.y > 0.18f && m.y < Mathf.Min(guess - 0.38f, height - 0.8f) && n.y > 0.6f)
                    cushions.Add(m.y);
                if (Mathf.Abs(m.x - driverX) < 0.16f && m.z > eyeZ - 0.05f && m.z < eyeZ + 0.3f
                    && m.y > guess + 0.02f && n.y < -0.4f && m.y < localLiner)
                    localLiner = m.y;
                return false;
            });
            liner = localLiner;
        }
        float eyeY = guess;
        if (cushions.Count > 0)
        {
            cushions.Sort();
            float cushion = cushions[Mathf.Min(cushions.Count - 1, (int)(cushions.Count * 0.6f))];
            vehicle.SeatCushion = cushion;
            eyeY = Mathf.Clamp(cushion + 0.68f, guess - 0.12f, guess + 0.05f);
        }
        if (!float.IsInfinity(liner)) eyeY = Mathf.Min(eyeY, liner - 0.12f);

        var eye = new GameObject("Driver Eye").transform;
        eye.SetParent(root, false);
        eye.localPosition = new Vector3(driverX, eyeY, eyeZ);
        vehicle.EyeAnchor = eye;

        // Head-up display: projected 2.3 m ahead, a little under the line of sight.
        var hud = new GameObject("Head Up Display Anchor").transform;
        hud.SetParent(root, false);
        hud.localPosition = eye.localPosition + new Vector3(0f, -0.2f, 2.3f);
        hud.localRotation = Quaternion.LookRotation(hud.localPosition - eye.localPosition, Vector3.up);
        vehicle.HudAnchor = hud;
    }

    // ------------------------------------------------------------------ door

    private static void BuildDoor(Transform root, Transform model, TestDriveVehicle vehicle, TestDriveCarProfile profile,
        List<MeshRenderer> bodyRenderers, SideProfile side, float frontZ, float rearZ, float radius, float height)
    {
        float doorFront, doorRear, outer, beltY = height * 0.6f;
        Transform hinge = null;

        // A model with its own driver's door node (the Tesla): hinge it at the node, which sits at the front edge.
        Transform node = FindNode(model, n =>
        {
            string l = n.ToLowerInvariant();
            return l.Contains("door") && (l.Contains("lf") || l.Contains("fl") || l.Contains("left_front") || l.Contains("front_left") || l.Contains("doorl"))
                   && !l.Contains("handle") && !l.Contains("glass");
        });
        if (node != null)
        {
            Bounds b = new Bounds();
            bool found = false;
            Matrix4x4 toCar = root.worldToLocalMatrix;
            foreach (MeshFilter filter in node.GetComponentsInChildren<MeshFilter>(true))
            {
                if (filter.sharedMesh == null) continue;
                Bounds fb = TestDriveWheelRig.CarBox(toCar * filter.transform.localToWorldMatrix, filter.sharedMesh.bounds);
                if (!found) { b = fb; found = true; }
                else b.Encapsulate(fb);
            }
            if (found && b.center.x < 0f && b.size.z > 0.6f)
            {
                var pivot = new GameObject("Driver Door Hinge").transform;
                pivot.SetParent(root, false);
                Vector3 at = root.InverseTransformPoint(node.position);
                pivot.localPosition = new Vector3(Mathf.Min(at.x, b.min.x + 0.05f), beltY, Mathf.Max(at.z, b.max.z - 0.05f));
                node.SetParent(pivot, true);
                hinge = pivot;
                doorFront = b.max.z;
                doorRear = b.min.z;
                outer = -b.min.x;
                FinishDoor(root, vehicle, hinge, doorFront, doorRear, outer, beltY);
                return;
            }
        }

        // A body modelled with the door as its own pieces (the M4): take those pieces whole, with the model's own edges.
        if (BuildIslandDoor(root, vehicle, bodyRenderers, side, frontZ, rearZ, radius, height, beltY)) return;

        // One-piece body: cut the door's skin, glass and trim out of the body meshes.
        doorFront = frontZ - radius - 0.2f;
        doorRear = Mathf.Max(doorFront - profile.DoorLength, rearZ + radius + 0.3f);
        // the crash lattice keeps its B-pillar station where it was tuned (TestDriveLattice reads the marker, set below)
        float tunedRear = doorRear;
        // The door's own window says where the door ends: its rear frame post stands just behind the door glass (the E30's
        // profile length left the rear 30 cm of the door, with its handle and the frame post, standing in the opening).
        bool hasPane = DoorPane(root, bodyRenderers, frontZ, rearZ, radius, beltY, out Bounds pane);
        if (hasPane)
            doorRear = Mathf.Clamp(pane.min.z - 0.04f, Mathf.Max(doorFront - 1.5f, rearZ + radius + 0.1f), doorFront - 0.7f);
        float glassFront = hasPane ? pane.max.z + 0.07f : float.PositiveInfinity;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        Debug.Log("[Test Drive] Door cut of " + profile.DisplayName + ": front " + doorFront.ToString("F3") + ", rear " + doorRear.ToString("F3") +
                  (hasPane ? " (door glass " + pane.min.ToString("F2") + "-" + pane.max.ToString("F2") + ")" : " (profile length, no door glass found)"));
#endif
        float sill = Mathf.Max(radius * 0.85f, 0.2f), top = height - 0.07f;
        outer = side.At(beltY);
        if (outer < 0.4f || doorFront - doorRear < 0.6f)
        {
            FinishDoor(root, vehicle, null, doorFront, doorRear, Mathf.Max(outer, vehicle.HalfWidth), beltY);
            return;
        }
        Vector3 hingePosition = new Vector3(-outer + 0.03f, beltY, doorFront - 0.03f);
        // The door's outer skin, glass and inner trim: faces turned sideways within DoorDepth of the body's side.
        TestDriveMeshCut.TrianglePredicate band = (a, b, c, n) =>
        {
            Vector3 m = (a + b + c) / 3f;
            // above the belt nothing ahead of the door glass's frame: the windscreen's corner and the A-pillar stay
            if (m.x >= -0.05f || -m.x <= side.At(m.y) - DoorDepth || (m.y >= beltY + 0.02f && m.z > glassFront)) return false;
            if (Mathf.Abs(n.x) >= 0.3f) return true;
            // faces turned up or down (the door card's top, the belt moulding, a pocket's floor): inside the door's body only,
            // clear of the sill and of the dashboard's end (left in the opening they were a bar across it)
            return m.y > sill + 0.1f && m.y < beltY + 0.1f && m.z < doorFront - 0.08f && m.z > doorRear + 0.05f;
        };
        // Cut along straight lines: the door's front and rear edges, the sill and just under the roof.
        Vector4[] planes =
        {
            new Vector4(0f, 0f, -1f, doorFront), new Vector4(0f, 0f, 1f, -doorRear),
            new Vector4(0f, 1f, 0f, -sill), new Vector4(0f, -1f, 0f, top)
        };
        Matrix4x4 rootFromWorld = root.worldToLocalMatrix;
        var doors = new List<Mesh>();
        var remainders = new List<Mesh>();
        var owners = new List<MeshRenderer>();
        int total = 0;
        for (int r = 0; r < bodyRenderers.Count; r++)
        {
            Mesh mesh = bodyRenderers[r].GetComponent<MeshFilter>().sharedMesh;
            Matrix4x4 toCar = rootFromWorld * bodyRenderers[r].transform.localToWorldMatrix;
            // Only meshes that reach the door's box are worth cutting.
            Bounds reach = TestDriveWheelRig.CarBox(toCar, mesh.bounds);
            if (reach.min.x > -0.05f || reach.max.z < doorRear || reach.min.z > doorFront || reach.max.y < sill || reach.min.y > top) continue;
            Mesh door, rest;
            int count;
            if (!TestDriveMeshCut.CutRegion(mesh, toCar, band, planes, out door, out rest, out count)) continue;
            doors.Add(door);
            remainders.Add(rest);
            owners.Add(bodyRenderers[r]);
            total += count;
        }
        if (total < 150)
        {
            FinishDoor(root, vehicle, null, doorFront, doorRear, outer, beltY);
            return;
        }
        var hingeObject = new GameObject("Driver Door Hinge");
        hinge = hingeObject.transform;
        hinge.SetParent(root, false);
        hinge.localPosition = hingePosition;
        for (int i = 0; i < owners.Count; i++)
        {
            MeshRenderer renderer = owners[i];
            // The door part sits exactly where its body mesh sits, then hangs on the hinge.
            var part = new GameObject(renderer.name + " Driver Door") { layer = renderer.gameObject.layer };
            part.transform.SetParent(renderer.transform, false);
            part.transform.SetParent(hinge, true);
            part.AddComponent<MeshFilter>().sharedMesh = doors[i];
            MeshRenderer copy = part.AddComponent<MeshRenderer>();
            copy.sharedMaterials = renderer.sharedMaterials;
            copy.shadowCastingMode = renderer.shadowCastingMode;
            copy.receiveShadows = renderer.receiveShadows;
            copy.lightProbeUsage = renderer.lightProbeUsage;
            copy.reflectionProbeUsage = renderer.reflectionProbeUsage;
            renderer.GetComponent<MeshFilter>().sharedMesh = remainders[i];
        }
        StructureRear(root, tunedRear);
        FinishDoor(root, vehicle, hinge, doorFront, doorRear, outer, beltY);
    }

    /// <summary>Also picks the triangles (all three corners) inside <paramref name="body"/> of the islands neither taken whole
    /// nor rejected (the seat's, the sill's); returns how many.</summary>
    private static int PickInside(Mesh mesh, Matrix4x4 toCar, TestDriveMeshCut.IslandMap map, HashSet<int> whole, HashSet<int> rejected, Bounds body)
    {
        if (!mesh.isReadable) return 0;
        Vector3[] v = null;
        int picked = 0;
        for (int s = 0; s < map.island.Length; s++)
        {
            int[] tris = map.selection.triangles[s];
            bool[] pick = map.selection.picked[s];
            int[] ids = map.island[s];
            for (int t = 0, i = 0; t + 2 < tris.Length; t += 3, i++)
            {
                if (pick[i] || whole.Contains(ids[i]) || rejected.Contains(ids[i]) || !map.bounds[ids[i]].Intersects(body)) continue;
                if (v == null) v = mesh.vertices;
                if (!body.Contains(toCar.MultiplyPoint3x4(v[tris[t]])) || !body.Contains(toCar.MultiplyPoint3x4(v[tris[t + 1]])) ||
                    !body.Contains(toCar.MultiplyPoint3x4(v[tris[t + 2]]))) continue;
                pick[i] = true;
                picked++;
            }
        }
        map.selection.count += picked;
        return picked;
    }

    /// <summary>The driver's door glass of a one-piece body: of the glass panes (connected pieces of the glass materials'
    /// triangles) standing on the left side above the belt between the wheels, the front-most one at least 25 cm long.</summary>
    private static bool DoorPane(Transform root, List<MeshRenderer> bodyRenderers, float frontZ, float rearZ, float radius, float beltY, out Bounds pane)
    {
        pane = default;
        bool found = false;
        Matrix4x4 rootFromWorld = root.worldToLocalMatrix;
        for (int r = 0; r < bodyRenderers.Count; r++)
        {
            MeshRenderer renderer = bodyRenderers[r];
            MeshFilter filter = renderer.GetComponent<MeshFilter>();
            Material[] mats = renderer.sharedMaterials;
            if (filter == null || filter.sharedMesh == null || !filter.sharedMesh.isReadable) continue;
            Mesh mesh = filter.sharedMesh;
            bool anyGlass = false;
            for (int s = 0; s < mats.Length && s < mesh.subMeshCount; s++) if (mats[s] != null && IsGlass(mats[s])) anyGlass = true;
            if (!anyGlass) continue;
            Matrix4x4 toCar = rootFromWorld * renderer.transform.localToWorldMatrix;
            TestDriveMeshCut.IslandMap map = TestDriveMeshCut.Islands(mesh, toCar);
            Vector3[] v = mesh.vertices;
            var glass = new Dictionary<int, Bounds>();
            for (int s = 0; s < map.island.Length && s < mats.Length; s++)
            {
                if (mats[s] == null || !IsGlass(mats[s])) continue;
                int[] tris = map.selection.triangles[s];
                for (int t = 0, i = 0; t + 2 < tris.Length; t += 3, i++)
                {
                    int id = map.island[s][i];
                    Vector3 a = toCar.MultiplyPoint3x4(v[tris[t]]), b = toCar.MultiplyPoint3x4(v[tris[t + 1]]), c = toCar.MultiplyPoint3x4(v[tris[t + 2]]);
                    Bounds box = glass.TryGetValue(id, out Bounds known) ? known : new Bounds(a, Vector3.zero);
                    box.Encapsulate(a); box.Encapsulate(b); box.Encapsulate(c);
                    glass[id] = box;
                }
            }
            foreach (Bounds b in glass.Values)
            {
                Vector3 c = b.center, size = b.size;
                if (c.x > -0.3f || size.x > 0.3f * size.z || size.z < 0.25f || size.y < 0.15f || c.y < beltY - 0.05f) continue;
                if (c.z > frontZ - radius + 0.2f || c.z < rearZ + radius - 0.3f) continue;
                if (!found || b.max.z > pane.max.z) { pane = b; found = true; }
            }
        }
        return found;
    }

    private static bool BuildIslandDoor(Transform root, TestDriveVehicle vehicle, List<MeshRenderer> bodyRenderers, SideProfile side,
        float frontZ, float rearZ, float radius, float height, float beltY)
    {
        Matrix4x4 rootFromWorld = root.worldToLocalMatrix;
        var maps = new List<TestDriveMeshCut.IslandMap>();
        var owners = new List<MeshRenderer>();
        var matrices = new List<Matrix4x4>();
        Bounds panel = new Bounds();
        int panelTriangles = 0;
        for (int r = 0; r < bodyRenderers.Count; r++)
        {
            MeshFilter filter = bodyRenderers[r].GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null || !filter.sharedMesh.isReadable) continue;
            Matrix4x4 toCar = rootFromWorld * bodyRenderers[r].transform.localToWorldMatrix;
            Bounds reach = TestDriveWheelRig.CarBox(toCar, filter.sharedMesh.bounds);
            if (reach.min.x > -0.3f || reach.max.z < rearZ + radius || reach.min.z > frontZ - radius) continue;
            TestDriveMeshCut.IslandMap map = TestDriveMeshCut.Islands(filter.sharedMesh, toCar);
            maps.Add(map);
            owners.Add(bodyRenderers[r]);
            matrices.Add(toCar);
            // The door's outer panel: a large, thin, door-sized piece low on the driver's side between the wheels.
            for (int i = 0; i < map.bounds.Count; i++)
            {
                Bounds b = map.bounds[i];
                Vector3 size = b.size, centre = b.center;
                if (centre.x < -0.45f && size.z > 0.8f && size.z < 1.7f && size.y > 0.4f && size.y < 1.1f && size.x < 0.4f &&
                    centre.y < beltY && centre.z < frontZ - radius && centre.z > rearZ + radius &&
                    map.triangles[i] > 60 && map.triangles[i] > panelTriangles)
                {
                    panel = b;
                    panelTriangles = map.triangles[i];
                }
            }
        }
        if (panelTriangles == 0) return false;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        Debug.Log("[Test Drive] Door panel " + panel.min.ToString("F3") + "-" + panel.max.ToString("F3") + " (" + panelTriangles + " triangles), eye " +
                  (vehicle.EyeAnchor != null ? vehicle.EyeAnchor.localPosition.ToString("F3") : "?") + ", belt " +
                  beltY.ToString("F2") + ", side reach at the belt " + side.At(beltY).ToString("F3") + " and 0.4 m " + side.At(0.4f).ToString("F3") +
                  ", driver x " + (vehicle.EyeAnchor != null ? vehicle.EyeAnchor.localPosition.x.ToString("F3") : "?") + ", seat cushion " +
                  vehicle.SeatCushion.ToString("F3"));
#endif

        // Every piece that lies wholly within the panel's box (reaching inwards for the door card and its pull handle, up to
        // the window frame; no further fore and aft than the panel, so the pillars' trims stay) moves with the door, except
        // the driver's seat (a piece centred in the cushion or the backrest: its side trims, levers and bolsters) and the
        // low strips at or under the door's bottom edge (the sill plates and the floor trim along it): those swung out with
        // the M4's door and hung from it in the opening.
        Vector3 lo = new Vector3(panel.min.x - 0.12f, panel.min.y - 0.05f, panel.min.z - 0.05f);
        Vector3 hi = new Vector3(panel.max.x + 0.32f, Mathf.Max(panel.max.y, height - 0.04f), panel.max.z + 0.08f);
        Vector3 eye = vehicle.EyeAnchor != null ? vehicle.EyeAnchor.localPosition : new Vector3(-0.36f, height - 0.27f, 0f);
        float cushion = float.IsNaN(vehicle.SeatCushion) ? Mathf.Max(0.3f, eye.y - 0.7f) : vehicle.SeatCushion;
        // the seat: 0.54 m wide round the eye's x; the cushion up to 15 cm over its top from 0.65 m behind the eye to 0.45 m
        // ahead of it, the backrest up to 0.9 m over the cushion behind the eye
        float seatOuter = eye.x - SeatHalfWidth, seatInner = eye.x + SeatHalfWidth;
        System.Func<Bounds, bool> inSeat = b =>
        {
            Vector3 c = b.center;
            if (c.x < seatOuter || c.x > seatInner || c.z < eye.z - 0.65f) return false;
            if (c.z <= eye.z + 0.45f && c.y <= cushion + 0.15f) return true;
            return c.z <= eye.z + 0.05f && c.y <= cushion + 0.9f;
        };
        System.Func<Bounds, bool> lowStrip = b =>
            b.max.y < panel.min.y + 0.14f && (b.size.y < 0.06f || b.center.x > seatOuter);
        // the door's body up to the window's bottom: from the mirror outside its skin to 6 cm inside the panel, 9 cm over its
        // bottom (over the sill plates) to 20 cm over the belt, 3 cm in from its front and rear edges; nothing of the body can be in there with the
        // door shut (the M4's belt-line trim and mirror base, one piece with the window surround, stood there as a bar)
        var doorBody = new Bounds();
        doorBody.SetMinMax(new Vector3(panel.min.x - 0.15f, panel.min.y + 0.09f, panel.min.z + 0.03f),
                           new Vector3(Mathf.Min(panel.max.x + 0.06f, seatOuter - 0.02f), Mathf.Max(panel.min.y + 0.2f, beltY + 0.2f), panel.max.z - 0.03f));
        Vector3 hingePosition = new Vector3(panel.min.x + 0.04f, beltY, panel.max.z - 0.02f);
        var hingeObject = new GameObject("Driver Door Hinge");
        Transform hinge = hingeObject.transform;
        hinge.SetParent(root, false);
        hinge.localPosition = hingePosition;
        int total = 0;
        for (int m = 0; m < maps.Count; m++)
        {
            TestDriveMeshCut.IslandMap map = maps[m];
            var door = new HashSet<int>();
            var rejected = new HashSet<int>();
            for (int i = 0; i < map.bounds.Count; i++)
            {
                Bounds b = map.bounds[i];
                if (inSeat(b) || lowStrip(b)) rejected.Add(i);
                else if (b.min.x >= lo.x && b.min.y >= lo.y && b.min.z >= lo.z && b.max.x <= hi.x && b.max.y <= hi.y && b.max.z <= hi.z)
                    door.Add(i);
            }
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (Environment.GetEnvironmentVariable("AAC_DOOR_TRACE") == "1") LogDoorIslands(owners[m], map, door, lo, hi);
#endif
            map.Pick(door);
            MeshRenderer renderer = owners[m];
            Mesh source = renderer.GetComponent<MeshFilter>().sharedMesh;
            // A piece that runs through the door's body and on past it (the M4's trim line from the dash along the door card
            // to the rear panel) would stay standing in the opening as a bar: its triangles inside the door's body go too.
            int through = PickInside(source, matrices[m], map, door, rejected, doorBody);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (through > 0) Debug.Log("[Test Drive] Door of " + renderer.name + ": " + through + " triangles of longer pieces inside the door's body go with it");
#endif
            if (map.selection.count == 0) continue;
            Mesh doorMesh = TestDriveMeshCut.Extract(source, matrices[m], map.selection, hingePosition, source.name + " Driver Door");
            Mesh rest = TestDriveMeshCut.Remainder(source, map.selection, source.name + " Without Door");
            total += map.selection.count;
            var part = new GameObject(renderer.name + " Driver Door") { layer = renderer.gameObject.layer };
            part.transform.SetParent(hinge, false);
            part.AddComponent<MeshFilter>().sharedMesh = doorMesh;
            MeshRenderer copy = part.AddComponent<MeshRenderer>();
            copy.sharedMaterials = renderer.sharedMaterials;
            copy.shadowCastingMode = renderer.shadowCastingMode;
            copy.receiveShadows = renderer.receiveShadows;
            copy.lightProbeUsage = renderer.lightProbeUsage;
            copy.reflectionProbeUsage = renderer.reflectionProbeUsage;
            renderer.GetComponent<MeshFilter>().sharedMesh = rest;
        }
        if (total == 0)
        {
            Object.Destroy(hingeObject);
            return false;
        }
        // the crash lattice's B-pillar station where it was tuned: the old door box reached 10 cm behind the panel
        StructureRear(root, panel.min.z - 0.1f);
        FinishDoor(root, vehicle, hinge, panel.max.z, panel.min.z, -panel.min.x, beltY);
        return true;
    }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
    /// <summary>One line per body mesh (AAC_DOOR_TRACE=1): the islands that go with the door and those that reach into its
    /// box without lying wholly inside it (they stay on the body), with their size, place and material.</summary>
    private static void LogDoorIslands(MeshRenderer renderer, TestDriveMeshCut.IslandMap map, HashSet<int> door, Vector3 lo, Vector3 hi)
    {
        var sub = new int[map.bounds.Count];
        for (int i = 0; i < sub.Length; i++) sub[i] = -1;
        for (int s = 0; s < map.island.Length; s++)
            foreach (int id in map.island[s])
                if (sub[id] < 0) sub[id] = s;
        Material[] mats = renderer.sharedMaterials;
        var sb = new System.Text.StringBuilder();
        var box = new Bounds();
        box.SetMinMax(lo, hi);
        for (int i = 0; i < map.bounds.Count; i++)
        {
            Bounds b = map.bounds[i];
            bool taken = door.Contains(i);
            if (!taken && (!box.Intersects(b) || map.triangles[i] < 12 || !box.Contains(b.center))) continue;
            string mat = sub[i] >= 0 && sub[i] < mats.Length && mats[sub[i]] != null ? mats[sub[i]].name : "?";
            sb.Append(taken ? " +" : " -").Append('#').Append(i).Append(' ').Append(map.triangles[i]).Append("t ")
              .Append(b.min.ToString("F2")).Append('-').Append(b.max.ToString("F2")).Append(' ').Append(mat).Append(';');
        }
        if (sb.Length > 0) Debug.Log("[Test Drive] Door islands of " + renderer.name + " (box " + lo.ToString("F2") + "-" + hi.ToString("F2") + "):" + sb);
    }
#endif

    /// <summary>Name of the marker under the car root whose local z is the B-pillar station the crash lattice was tuned
    /// with (the door's rear edge as the door builder found it before the doors took their real length and pieces).</summary>
    public const string StructureRearName = "Driver Door Structure Rear";

    private static void StructureRear(Transform root, float z)
    {
        Transform mark = root.Find(StructureRearName);
        if (mark == null)
        {
            mark = new GameObject(StructureRearName).transform;
            mark.SetParent(root, false);
        }
        mark.localPosition = new Vector3(0f, 0f, z);
    }

    private static void FinishDoor(Transform root, TestDriveVehicle vehicle, Transform hinge, float doorFront, float doorRear,
        float outer, float beltY)
    {
        vehicle.DoorHinge = hinge;
        // The door's rear edge swings out to −x when the hinge turns positively about +y.
        vehicle.DoorOpenAngle = 64f;

        var handle = new GameObject("Driver Door Handle").transform;
        handle.SetParent(root, false);
        handle.localPosition = new Vector3(-outer - 0.04f, beltY - 0.06f, doorRear + 0.2f);
        vehicle.HandlePoint = handle;

        var exit = new GameObject("Driver Exit Point").transform;
        exit.SetParent(root, false);
        exit.localPosition = new Vector3(-(Mathf.Max(outer, vehicle.HalfWidth) + 0.85f), 0f, (doorFront + doorRear) * 0.5f - 0.15f);
        exit.localRotation = Quaternion.Euler(0f, 90f, 0f);
        vehicle.ExitPoint = exit;
    }

    // ------------------------------------------------------------------ glass

    /// <summary>
    /// Showroom glass is tinted almost black so the cabin reads as a dark volume from outside; from the driver's seat
    /// that hides the city. The test car gets clear, lightly tinted, reflective glass instead (transparent surface,
    /// alpha 0.14), so the street is plainly visible through the side windows and the windscreen.
    /// </summary>
    private static void ClearGlass(Transform root)
    {
        var copies = new Dictionary<Material, Material>();
        foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>(true))
        {
            Material[] materials = renderer.sharedMaterials;
            bool changed = false;
            for (int i = 0; i < materials.Length; i++)
            {
                Material m = materials[i];
                if (m == null || !IsGlass(m)) continue;
                Material clear;
                if (!copies.TryGetValue(m, out clear))
                {
                    clear = new Material(m) { name = m.name + " (clear)" };
                    MakeClear(clear);
                    copies.Add(m, clear);
                }
                materials[i] = clear;
                changed = true;
            }
            if (changed) renderer.sharedMaterials = materials;
        }
    }

    /// <summary>Glass by name (M4 "windows", Tesla "glass"), or any other blended material that is not a lamp lens
    /// (the E30's window material has a generic palette name).</summary>
    private static bool IsGlass(Material m)
    {
        string n = m.name.ToLowerInvariant();
        if (n.Contains("head") || n.Contains("tail") || n.Contains("lamp") || n.Contains("light") || n.Contains("lens") ||
            n.Contains("mirror") || n.Contains("indicator") || n.Contains("clear)")) return false;
        if (n.Contains("glass") || n.Contains("window") || n.Contains("windshield") || n.Contains("windscreen")) return true;
        return m.renderQueue >= 2900 && m.renderQueue < 4000;
    }

    private static void MakeClear(Material m)
    {
        Color tint = new Color(0.62f, 0.68f, 0.7f, 0.14f);
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", tint);
        if (m.HasProperty("_Color")) m.SetColor("_Color", tint);
        if (m.HasProperty("_BaseMap")) m.SetTexture("_BaseMap", null);
        if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", 0f);
        if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", 0.95f);
        if (m.HasProperty("_Surface"))
        {
            // URP Lit transparent, premultiplied so reflections stay bright on clear glass.
            m.SetFloat("_Surface", 1f);
            m.SetFloat("_Blend", 1f);
            m.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.One);
            m.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            if (m.HasProperty("_SrcBlendAlpha")) m.SetFloat("_SrcBlendAlpha", (float)UnityEngine.Rendering.BlendMode.One);
            if (m.HasProperty("_DstBlendAlpha")) m.SetFloat("_DstBlendAlpha", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            m.SetFloat("_ZWrite", 0f);
            if (m.HasProperty("_Cull")) m.SetFloat("_Cull", 0f);
            m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            m.EnableKeyword("_ALPHAPREMULTIPLY_ON");
            m.DisableKeyword("_ALPHATEST_ON");
            m.SetOverrideTag("RenderType", "Transparent");
            m.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
        }
        m.SetShaderPassEnabled("ShadowCaster", false);
    }

    // ------------------------------------------------------------------ cabin shade

    private const float CabinNightOcclusion = 0.3f;   // share of the open sky's ambient light the cabin keeps at night
    private static Texture2D cabinShadeTexture;

    /// <summary>
    /// The cabin sits under a roof, so at night its trim should not take the open sky's ambient light and reflections
    /// the way the bodywork does; otherwise pale trim (the Model 3's white pillars and headliner) glows in the dark.
    /// The interior sub-meshes (inside the cabin, not paint, glass, lamps or screens, and without an occlusion map of
    /// their own) get runtime copies of their materials with a flat ambient-occlusion term, which
    /// <see cref="TestDriveVehicle.SetCabinDaylight"/> fades in as night falls (none by day). Direct light (street
    /// lights through the windows, the headlights' spill, the screen's glow) is untouched. The shared showroom
    /// materials are never changed.
    /// </summary>
    private static void ShadeCabin(Transform root, TestDriveVehicle vehicle, List<MeshRenderer> renderers, float frontZ,
        float rearZ, float radius, Bounds body)
    {
        float halfWidth = vehicle.HalfWidth;
        float front = frontZ - radius + 0.1f, rear = rearZ + radius * 0.2f - 0.1f;
        float low = radius * 0.62f, high = body.max.y * 0.97f;
        Matrix4x4 rootFromWorld = root.worldToLocalMatrix;
        var copies = new Dictionary<Material, Material>();
        int shaded = 0;
        for (int r = 0; r < renderers.Count; r++)
        {
            MeshRenderer renderer = renderers[r];
            if (renderer == null) continue;
            MeshFilter filter = renderer.GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null) continue;
            Mesh mesh = filter.sharedMesh;
            Material[] materials = renderer.sharedMaterials;
            Matrix4x4 toCar = rootFromWorld * renderer.transform.localToWorldMatrix;
            bool changed = false;
            int count = Mathf.Min(materials.Length, mesh.subMeshCount);
            for (int s = 0; s < count; s++)
            {
                Material m = materials[s];
                if (!CabinShadeCandidate(m)) continue;
                Bounds local = mesh.GetSubMesh(s).bounds;
                if (local.size.sqrMagnitude < 1e-8f) local = mesh.bounds;
                Bounds b = TestDriveWheelRig.CarBox(toCar, local);
                Vector3 c = b.center, size = b.size;
                // Centred in the cabin, and not a shell as wide or nearly as long as the car (the headliner with its
                // pillar trims runs from the windscreen to the rear window: 3 m of the Model 3's 4.7 m).
                bool inside = Mathf.Abs(c.x) < halfWidth * 0.86f && c.y > low && c.y < high && c.z > rear && c.z < front &&
                              size.x < halfWidth * 2f * 0.95f && size.z < body.size.z * 0.8f;
                if (!inside) continue;
                Material copy;
                if (!copies.TryGetValue(m, out copy))
                {
                    copy = ShadedCopy(m);
                    copies.Add(m, copy);
                }
                materials[s] = copy;
                changed = true;
                shaded++;
            }
            if (changed) renderer.sharedMaterials = materials;
        }
        var list = new Material[copies.Count];
        copies.Values.CopyTo(list, 0);
        vehicle.CabinMaterials = list;
        Debug.Log("[Test Drive] " + vehicle.Profile.DisplayName + ": cabin shade on " + shaded + " interior surfaces (" + list.Length +
                  " materials).");
    }

    /// <summary>An opaque, unlit-by-itself material that can take a flat occlusion term: glTFast's PBR graph or URP
    /// Lit, without an occlusion map of its own; not paint, glass, a lamp, a mirror or a screen.</summary>
    private static bool CabinShadeCandidate(Material m)
    {
        if (m == null || m.renderQueue >= 2450) return false;
        if (m.IsKeywordEnabled("_EMISSIVE") || m.IsKeywordEnabled("_EMISSION") || m.IsKeywordEnabled("_CLEARCOAT")) return false;
        string n = m.name.ToLowerInvariant();
        if (n.Contains("paint") || n.Contains("glass") || n.Contains("lens") || n.Contains("light") || n.Contains("lamp") ||
            n.Contains("mirror") || n.Contains("lcd") || n.Contains("screen")) return false;
        if (m.HasProperty("occlusionTexture")) return !m.IsKeywordEnabled("_OCCLUSION");
        if (m.HasProperty("_OcclusionMap")) return !m.IsKeywordEnabled("_OCCLUSIONMAP") && m.GetTexture("_OcclusionMap") == null;
        return false;
    }

    private static Material ShadedCopy(Material m)
    {
        if (cabinShadeTexture == null)
        {
            byte v = (byte)Mathf.RoundToInt(CabinNightOcclusion * 255f);
            cabinShadeTexture = new Texture2D(1, 1, TextureFormat.RGBA32, false, true) { name = "Test Drive Cabin Shade" };
            cabinShadeTexture.SetPixels32(new[] { new Color32(v, v, v, 255) });
            cabinShadeTexture.Apply(false, true);
        }
        var copy = new Material(m) { name = m.name + " (cabin)" };
        if (copy.HasProperty("occlusionTexture"))
        {
            copy.SetTexture("occlusionTexture", cabinShadeTexture);
            copy.SetFloat("occlusionTexture_strength", 0f);
            copy.EnableKeyword("_OCCLUSION");
        }
        else
        {
            copy.SetTexture("_OcclusionMap", cabinShadeTexture);
            copy.SetFloat("_OcclusionStrength", 0f);
            copy.EnableKeyword("_OCCLUSIONMAP");
        }
        return copy;
    }

    // ------------------------------------------------------------------ physics

    private static void BuildPhysics(Transform root, TestDriveVehicle vehicle, TestDriveCarProfile profile,
        List<TestDriveWheelRig.Wheel> rig, bool rigged, float frontZ, float rearZ, float radius, float track, Bounds body)
    {
        float height = body.max.y, halfWidth = vehicle.HalfWidth, length = body.size.z;
        float beltY = height * 0.6f;
        var material = new PhysicsMaterial("Test Drive Body")
        {
            dynamicFriction = 0.25f,
            staticFriction = 0.3f,
            bounciness = 0.05f,
            frictionCombine = PhysicsMaterialCombine.Minimum,
            bounceCombine = PhysicsMaterialCombine.Minimum
        };

        // Six crush colliders sharing one material: the nose and the tail split at the centre line (so an offset hit
        // crushes one side only), the core between the axle lines (floor at 0.62 x wheel radius, top at the belt) and the
        // cabin (the safety cell). TestDriveVehicle moves their faces in with the crash lattice.
        float lowY = radius * 0.62f;
        float halfX = halfWidth * 0.97f;
        float zFront = body.center.z + length * 0.97f * 0.5f, zRear = body.center.z - length * 0.97f * 0.5f;
        float axleFront = Mathf.Min(frontZ, zFront - 0.1f), axleRear = Mathf.Max(rearZ, zRear + 0.1f);
        BoxCollider noseLeft = CrushBox(root, "Body Collider Nose Left", material, new Vector3(-halfX, lowY, axleFront), new Vector3(0f, beltY, zFront));
        BoxCollider noseRight = CrushBox(root, "Body Collider Nose Right", material, new Vector3(0f, lowY, axleFront), new Vector3(halfX, beltY, zFront));
        BoxCollider core = CrushBox(root, "Body Collider", material, new Vector3(-halfX, lowY, axleRear), new Vector3(halfX, beltY, axleFront));
        BoxCollider tailLeft = CrushBox(root, "Body Collider Tail Left", material, new Vector3(-halfX, lowY, zRear), new Vector3(0f, beltY, axleRear));
        BoxCollider tailRight = CrushBox(root, "Body Collider Tail Right", material, new Vector3(0f, lowY, zRear), new Vector3(halfX, beltY, axleRear));

        float cabinFront = frontZ - radius - 0.15f, cabinRear = rearZ + radius * 0.2f;
        float cabinLength = Mathf.Max(0.8f, cabinFront - cabinRear), cabinZ = (cabinFront + cabinRear) * 0.5f;
        BoxCollider cabin = CrushBox(root, "Cabin Collider", material,
            new Vector3(-halfWidth * 0.8f, beltY, cabinZ - cabinLength * 0.5f), new Vector3(halfWidth * 0.8f, height * 0.97f, cabinZ + cabinLength * 0.5f));
        vehicle.SetCrushBoxes(noseLeft, noseRight, core, tailLeft, tailRight, cabin);
        vehicle.BeltY = beltY;

        Rigidbody rb = root.gameObject.AddComponent<Rigidbody>();
        rb.mass = profile.Mass;
        rb.linearDamping = 0f;
        rb.angularDamping = 0.08f;
        rb.interpolation = RigidbodyInterpolation.Interpolate;
        rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        rb.maxAngularVelocity = 18f;
        float wheelBase = frontZ - rearZ;
        rb.centerOfMass = new Vector3(0f, profile.CentreOfMassHeight, rearZ + wheelBase * profile.WeightFront);
        float w = halfWidth * 2f, h = 1.1f, l = length;
        rb.inertiaTensor = new Vector3(profile.Mass / 12f * (h * h + l * l), profile.Mass / 12f * (w * w + l * l) * 1.05f,
            profile.Mass / 12f * (w * w + h * h));
        rb.inertiaTensorRotation = Quaternion.identity;
        // The project default (10 m/s) shoves any overlap apart at up to 36 km/h: a crushed nose against a wall, a car
        // resting on a shed part. 1.5 m/s resolves overlaps without launching the car.
        rb.maxDepenetrationVelocity = 1.5f;
        // Six colliders must not move the centre of mass or the inertia set above.
        Debug.Assert(!rb.automaticCenterOfMass && !rb.automaticInertiaTensor, "[Test Drive] the car body must keep its own centre of mass and inertia");
        vehicle.Body = rb;

        // Wheel colliders at the hubs, raised so the springs settle the body at its modelled ride height.
        float suspension = vehicle.SuspensionDistance;
        var hubs = new List<KeyValuePair<Vector3, TestDriveWheelRig.Wheel>>();
        if (rigged)
            for (int i = 0; i < rig.Count; i++) hubs.Add(new KeyValuePair<Vector3, TestDriveWheelRig.Wheel>(rig[i].hub, rig[i]));
        else
        {
            float x = track * 0.5f;
            hubs.Add(new KeyValuePair<Vector3, TestDriveWheelRig.Wheel>(new Vector3(-x, radius, frontZ), null));
            hubs.Add(new KeyValuePair<Vector3, TestDriveWheelRig.Wheel>(new Vector3(x, radius, frontZ), null));
            hubs.Add(new KeyValuePair<Vector3, TestDriveWheelRig.Wheel>(new Vector3(-x, radius, rearZ), null));
            hubs.Add(new KeyValuePair<Vector3, TestDriveWheelRig.Wheel>(new Vector3(x, radius, rearZ), null));
        }
        for (int i = 0; i < hubs.Count; i++)
        {
            Vector3 hub = hubs[i].Key;
            TestDriveWheelRig.Wheel r = hubs[i].Value;
            bool front = r != null ? r.front : hub.z > (frontZ + rearZ) * 0.5f;
            bool left = r != null ? r.left : hub.x < 0f;
            var go = new GameObject((front ? "Front " : "Rear ") + (left ? "Left" : "Right") + " Wheel Collider");
            go.transform.SetParent(root, false);
            go.transform.localPosition = hub + Vector3.up * (suspension * SuspensionTarget);
            WheelCollider wc = go.AddComponent<WheelCollider>();
            wc.radius = r != null ? r.radius : radius;
            wc.mass = 22f;
            wc.wheelDampingRate = 0.3f;
            wc.suspensionDistance = suspension;
            wc.forceAppPointDistance = 0.18f;
            float share = (front ? profile.WeightFront : 1f - profile.WeightFront) * 0.5f;
            float sprung = profile.Mass * share;
            float omega = 2f * Mathf.PI * profile.RideFrequency;
            float k = sprung * omega * omega;
            wc.suspensionSpring = new JointSpring
            {
                spring = k,
                damper = 2f * 0.42f * Mathf.Sqrt(k * sprung),
                targetPosition = SuspensionTarget
            };
            wc.forwardFriction = Curve(0.4f, 1f, 1.0f, 0.72f, front ? 1.7f : 2.1f);
            wc.sidewaysFriction = Curve(0.22f, 1f, 0.6f, 0.78f, front ? 1.6f : 1.8f);
            vehicle.Wheels.Add(new TestDriveVehicle.WheelState
            {
                collider = wc,
                rig = r,
                front = front,
                left = left,
                driven = !front
            });
        }
    }

    /// <summary>A crush collider spanning <paramref name="min"/> to <paramref name="max"/> in car space, with modifiable
    /// contacts (the crash pulse caps its contact impulses).</summary>
    private static BoxCollider CrushBox(Transform root, string name, PhysicsMaterial material, Vector3 min, Vector3 max)
    {
        var box = new GameObject(name).AddComponent<BoxCollider>();
        box.transform.SetParent(root, false);
        Vector3 size = Vector3.Max(max - min, new Vector3(0.05f, 0.05f, 0.05f));
        box.center = (min + max) * 0.5f;
        box.size = size;
        box.sharedMaterial = material;
        box.hasModifiableContacts = true;
        return box;
    }

    private static WheelFrictionCurve Curve(float extremumSlip, float extremumValue, float asymptoteSlip, float asymptoteValue, float stiffness)
    {
        return new WheelFrictionCurve
        {
            extremumSlip = extremumSlip,
            extremumValue = extremumValue,
            asymptoteSlip = asymptoteSlip,
            asymptoteValue = asymptoteValue,
            stiffness = stiffness
        };
    }

    private static void BuildLights(Transform root, TestDriveVehicle vehicle, float radius)
    {
        var lights = new Light[2];
        for (int i = 0; i < 2; i++)
        {
            float x = (i == 0 ? -1f : 1f) * Mathf.Max(0.3f, vehicle.HalfWidth - 0.28f);
            var go = new GameObject(i == 0 ? "Left Headlight" : "Right Headlight");
            go.transform.SetParent(root, false);
            go.transform.localPosition = new Vector3(x, radius * 1.9f, vehicle.HalfLength - 0.12f);
            go.transform.localRotation = Quaternion.Euler(3f, 0f, 0f);
            Light light = go.AddComponent<Light>();
            light.type = LightType.Spot;
            light.color = new Color(1f, 0.96f, 0.88f);
            // About 1.2 (a bright overcast day) on the road 10 m ahead, falling off with distance like real lamps.
            light.intensity = 120f;
            light.range = 70f;
            light.spotAngle = 56f;
            light.innerSpotAngle = 22f;
            light.shadows = LightShadows.None;
            light.renderMode = LightRenderMode.ForcePixel;
            light.enabled = false;
            lights[i] = light;
        }
        vehicle.Headlights = lights;

        // Cabin fill: the cabin is in the roof's shadow, so dark trim reads as a black hole without it. A soft
        // shadowless light above the centre console stands in for light bounced in through the glass.
        if (vehicle.EyeAnchor != null)
        {
            var fill = new GameObject("Cabin Fill Light");
            fill.transform.SetParent(root, false);
            Vector3 eye = vehicle.EyeAnchor.localPosition;
            fill.transform.localPosition = new Vector3(eye.x * 0.4f, eye.y + 0.05f, eye.z + 0.35f);
            // At night it sinks to the centre screen (moved onto the screen itself by the centre screen step).
            vehicle.CabinDayPosition = fill.transform.localPosition;
            vehicle.CabinScreenPosition = new Vector3(0f, eye.y - 0.28f, eye.z + 0.62f);
            Light cabin = fill.AddComponent<Light>();
            cabin.type = LightType.Point;
            cabin.color = new Color(1f, 0.95f, 0.9f);
            cabin.intensity = 0.7f;
            cabin.range = 1.9f;
            cabin.shadows = LightShadows.None;
            cabin.renderMode = LightRenderMode.ForcePixel;
            vehicle.CabinLight = cabin;
        }
    }
}
