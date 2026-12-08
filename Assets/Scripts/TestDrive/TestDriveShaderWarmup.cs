using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.XR.Interaction.Toolkit.Locomotion;

/// <summary>
/// Shader warm-up under the first start fade of a test drive (once per session, while the view is black). Every lit
/// material in the district needs its dusk and night variants (lantern shadows and cookies, the night fog, the lantern
/// glow), and the crash particles, glass, instruments and bay materials need theirs: drawn for the first time mid-drive,
/// the Editor shows them flat cyan until its asynchronous compile finishes, and a player hitches. So here, for each
/// lighting state (the current hour, 19.95 and 22, and 22 again with the car's own lamps dark, as when they are switched
/// off or broken in a crash: without their soft shadows the lit materials use other keyword sets), the street lights and
/// the night glow are applied at once, two real
/// frames are drawn (the stereo path included) and a temporary camera renders the six faces of a cube from the eye,
/// from 3 m up 40 m ahead and 40 m behind the car, and from the driver's seat (with the dashboard and the seated body
/// shown for the moment): everything within the far clip is drawn with the day and the night keyword sets. A shelf of 3 cm quads in front of the visitor carries one quad per material found in
/// Resources/TestDrive/Fx, Damage, Instruments and Bays, and the crash particles emit one particle each. In the Editor
/// the compile is made synchronous for the duration (and only then), so the variants are ready before the fade-in.
/// Everything is restored exactly afterwards; nothing runs per frame. Batch runs (the checks and shot tools) skip it
/// unless the environment variable AAC_WARMUP is 1: a cold shader cache compiled synchronously there takes minutes.
/// A time budget (Editor 120 s, players 10 s, AAC_WARMUP_BUDGET seconds when set) stops it early.
/// In the headset player a camera with a target texture renders without XR (no stereo variants, not the eye buffer's
/// pipelines), so there the head itself is swept instead: the rig's camera offset carries it to the same four points
/// and turns it through six headings and a look down and up, one real frame each, behind the black fade (the rig's
/// locomotion and body capsule paused meanwhile, the offset put back exactly).
/// </summary>
public static class TestDriveShaderWarmup
{
    private static readonly string[] ShelfFolders = { "TestDrive/Fx", "TestDrive/Damage", "TestDrive/Instruments", "TestDrive/Bays", "TestDrive/Handling" };
    private const int MaxShelf = 400;
    private static readonly float[] NightHours = { 19.95f, 22f };
    private const int FaceSize = 128;
    private const float QuadSize = 0.03f, ShelfDistance = 1.5f;

    private static bool done;
    private static Mesh quad;
    private static System.Reflection.FieldInfo rendererIndexField;

    /// <summary>True once the warm-up ran in this session.</summary>
    public static bool Done => done;
    /// <summary>Results of the last run, for the checks: materials on the shelf, cube-face renders, milliseconds.</summary>
    public static int LastMaterials { get; private set; }
    public static int LastRenders { get; private set; }
    public static float LastMs { get; private set; }
    /// <summary>True when the last run stopped at its time budget before every render was done.</summary>
    public static bool LastCut { get; private set; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        done = false;
        LastMaterials = LastRenders = 0;
        LastMs = 0f;
        LastCut = false;
    }

    /// <summary>False in batch runs unless AAC_WARMUP=1 asks for it.</summary>
    public static bool Enabled
    {
        get
        {
            if (!Application.isBatchMode) return true;
            return System.Environment.GetEnvironmentVariable("AAC_WARMUP") == "1";
        }
    }

    private static float Budget()
    {
        string set = System.Environment.GetEnvironmentVariable("AAC_WARMUP_BUDGET");
        if (!string.IsNullOrEmpty(set) && float.TryParse(set, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out float seconds) && seconds > 0f) return seconds;
        return Application.isEditor ? 120f : 10f;
    }

    public static IEnumerator Run(TestDriveDayNight world, TestDriveVehicle car, TestDrivePlayer player)
    {
        if (done || world == null || car == null || player == null) yield break;
        done = true;
        if (!Enabled)
        {
            Debug.Log("[Test Drive] Shader warm-up: skipped in a batch run (AAC_WARMUP is not 1)");
            yield break;
        }
        float started = Time.realtimeSinceStartup;
        float deadline = started + Budget();
        bool cut = false;
#if UNITY_EDITOR
        bool savedAsync = UnityEditor.ShaderUtil.allowAsyncCompilation;
        UnityEditor.ShaderUtil.allowAsyncCompilation = false;
#endif
        float keepHour = world.Hour;
        GameObject shelf = null, cameraObject = null;
        RenderTexture face = null;
        TestDriveCrashFx fx = car.GetComponent<TestDriveCrashFx>();
        int materials = 0, renders = 0;
        // The cabin as the seated visitor sees it: the manager hid the dashboard and the seated body just before this
        // (in the start fade); they are shown for the warm-up and hidden again after it.
        TestDriveDashboard dashboard = car.Dashboard;
        GameObject body = car.VisitorBody != null ? car.VisitorBody.gameObject : null;
        bool bodyWasActive = body != null && body.activeSelf;
        if (dashboard != null) dashboard.SetVisible(true);
        if (body != null) body.SetActive(true);
        bool stereoSweep = player.IsXr && !Application.isEditor;
        Transform offset = null;
        Vector3 offsetPos = Vector3.zero;
        Quaternion offsetRot = Quaternion.identity;
        List<Behaviour> pausedProviders = null;
        List<CharacterController> pausedControllers = null;
        try
        {
            Transform head = player.Head;
            Camera view = player.ViewCamera;
            Vector3 eye = head != null ? head.position : car.transform.position + Vector3.up * 1.2f;
            Vector3 forward = head != null ? head.forward : car.transform.forward;
            shelf = BuildShelf(eye, forward, car.transform, out materials);
            if (fx != null) fx.WarmUp(eye + forward * ShelfDistance);

            if (stereoSweep && head != null && head.parent != null)
            {
                offset = head.parent;
                offsetPos = offset.localPosition;
                offsetRot = offset.localRotation;
                // The body capsule follows the head: at a swept point it would collide and move the rig.
                Transform rigRoot = offset.parent != null ? offset.parent : offset;
                pausedProviders = new List<Behaviour>();
                foreach (LocomotionProvider provider in rigRoot.GetComponentsInChildren<LocomotionProvider>())
                    if (provider.enabled) { provider.enabled = false; pausedProviders.Add(provider); }
                pausedControllers = new List<CharacterController>();
                foreach (CharacterController controller in rigRoot.GetComponentsInChildren<CharacterController>())
                    if (controller.enabled) { controller.enabled = false; pausedControllers.Add(controller); }
            }

            Camera cam = null;
            if (view != null && offset == null)
            {
                cameraObject = new GameObject("Test Drive Shader Warm-up Camera");
                cameraObject.SetActive(false);
                cam = cameraObject.AddComponent<Camera>();
                cam.CopyFrom(view);
                cam.enabled = false;
                cam.fieldOfView = 90f;
                cam.aspect = 1f;
                CopyUrpData(view, cam);
                face = new RenderTexture(FaceSize, FaceSize, 24, RenderTextureFormat.ARGB32) { name = "Test Drive Shader Warm-up" };
                face.Create();
                cam.targetTexture = face;
                cameraObject.SetActive(true);
            }

            Vector3 heading = Vector3.ProjectOnPlane(car.transform.forward, Vector3.up);
            if (heading.sqrMagnitude < 1e-4f) heading = Vector3.forward;
            heading.Normalize();
            Vector3 carAt = car.transform.position;
            for (int state = 0; state < NightHours.Length + 2 && !cut; state++)
            {
                // The last state: the latest night hour with the car's lamps dark (switched off or broken).
                bool lampsDark = state == NightHours.Length + 1;
                float hour = state == 0 ? keepHour : NightHours[lampsDark ? NightHours.Length - 1 : state - 1];
                world.SetHour(hour);
                car.SetLights(world.IsNight && !lampsDark);
                ApplyLightsNow(world);
                yield return null;
                yield return null;
                if (offset != null)
                {
                    // Headset: the stereo eye buffer itself, one frame a pose.
                    for (int point = 0; point < 4 && !cut; point++)
                    {
                        Vector3 at = point == 0 ? eye : point == 3 ? (car.EyeAnchor != null ? car.EyeAnchor.position : carAt + Vector3.up * 1.2f) :
                            carAt + Vector3.up * 3f + heading * (point == 1 ? 40f : -40f);
                        for (int f = 0; f < 8; f++)
                        {
                            if (Time.realtimeSinceStartup > deadline) { cut = true; break; }
                            offset.localPosition = offsetPos;
                            offset.localRotation = offsetRot;
                            Vector3 h = head.position;
                            if (f < 6) offset.RotateAround(h, Vector3.up, 60f * f);
                            else
                            {
                                // a look down, then up, about the head's own level right axis
                                Vector3 look = Vector3.ProjectOnPlane(head.forward, Vector3.up);
                                Vector3 side = look.sqrMagnitude > 1e-4f ? Vector3.Cross(Vector3.up, look.normalized) : Vector3.right;
                                offset.RotateAround(h, side, f == 6 ? 80f : -80f);
                            }
                            offset.position += at - head.position;
                            renders++;
                            yield return null;
                        }
                    }
                    continue;
                }
                if (cam == null) continue;
                for (int point = 0; point < 4 && !cut; point++)
                {
                    Vector3 at = point == 0 ? eye : point == 3 ? (car.EyeAnchor != null ? car.EyeAnchor.position : carAt + Vector3.up * 1.2f) :
                        carAt + Vector3.up * 3f + heading * (point == 1 ? 40f : -40f);
                    for (int f = 0; f < 6; f++)
                    {
                        if (Time.realtimeSinceStartup > deadline) { cut = true; break; }
                        cam.transform.SetPositionAndRotation(at, Face(f));
                        cam.Render();
                        renders++;
                    }
                    // at most six renders in one frame
                    yield return null;
                }
            }
        }
        finally
        {
            if (offset != null)
            {
                offset.localPosition = offsetPos;
                offset.localRotation = offsetRot;
            }
            if (pausedControllers != null)
                for (int i = 0; i < pausedControllers.Count; i++)
                    if (pausedControllers[i] != null) pausedControllers[i].enabled = true;
            if (pausedProviders != null)
                for (int i = 0; i < pausedProviders.Count; i++)
                    if (pausedProviders[i] != null) pausedProviders[i].enabled = true;
            world.SetHour(keepHour);
            car.SetLights(world.IsNight);
            ApplyLightsNow(world);
            if (fx != null) fx.ClearWarmUp();
            if (dashboard != null)
            {
                dashboard.SetVisible(false);
                TestDriveDashboard.ResetIntro();
            }
            if (body != null) body.SetActive(bodyWasActive);
            if (shelf != null) Object.Destroy(shelf);
            if (cameraObject != null)
            {
                Camera cam = cameraObject.GetComponent<Camera>();
                if (cam != null) cam.targetTexture = null;
                Object.Destroy(cameraObject);
            }
            if (face != null)
            {
                face.Release();
                Object.Destroy(face);
            }
#if UNITY_EDITOR
            UnityEditor.ShaderUtil.allowAsyncCompilation = savedAsync;
#endif
        }
        LastMaterials = materials;
        LastRenders = renders;
        LastCut = cut;
        LastMs = (Time.realtimeSinceStartup - started) * 1000f;
        Debug.Log("[Test Drive] Shader warm-up: " + materials + " materials, " + renders + " renders, " + LastMs.ToString("0") + " ms" +
                  (cut ? " (stopped at the time budget)" : ""));
        yield return null;
    }

    /// <summary>The lanterns and the night glow as their Update would set them for the current hour, on this frame.</summary>
    private static void ApplyLightsNow(TestDriveDayNight world)
    {
        if (world.StreetLights != null) world.StreetLights.SendMessage("ApplyNow", SendMessageOptions.DontRequireReceiver);
        TestDriveNight night = Object.FindAnyObjectByType<TestDriveNight>();
        if (night != null) night.ApplyNow();
    }

    private static Quaternion Face(int f)
    {
        switch (f)
        {
            case 0: return Quaternion.LookRotation(Vector3.forward, Vector3.up);
            case 1: return Quaternion.LookRotation(Vector3.back, Vector3.up);
            case 2: return Quaternion.LookRotation(Vector3.right, Vector3.up);
            case 3: return Quaternion.LookRotation(Vector3.left, Vector3.up);
            case 4: return Quaternion.LookRotation(Vector3.up, Vector3.back);
            default: return Quaternion.LookRotation(Vector3.down, Vector3.forward);
        }
    }

    private static void CopyUrpData(Camera from, Camera to)
    {
        UniversalAdditionalCameraData source = from.GetComponent<UniversalAdditionalCameraData>();
        if (source == null) return;
        UniversalAdditionalCameraData target = to.GetUniversalAdditionalCameraData();
        if (target == null) return;
        target.renderPostProcessing = source.renderPostProcessing;
        target.antialiasing = source.antialiasing;
        target.antialiasingQuality = source.antialiasingQuality;
        target.renderShadows = source.renderShadows;
        target.requiresColorOption = source.requiresColorOption;
        target.requiresDepthOption = source.requiresDepthOption;
        target.volumeLayerMask = source.volumeLayerMask;
        if (rendererIndexField == null)
            rendererIndexField = typeof(UniversalAdditionalCameraData).GetField("m_RendererIndex",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        if (rendererIndexField != null && rendererIndexField.GetValue(source) is int index) target.SetRenderer(index);
    }

    /// <summary>One 3 cm quad per material of the crash, damage, instrument and bay folders, in a grid 1.5 m ahead of
    /// the eye, facing it.</summary>
    private static GameObject BuildShelf(Vector3 eye, Vector3 forward, Transform carRoot, out int count)
    {
        count = 0;
        var found = new List<Material>(64);
        for (int i = 0; i < ShelfFolders.Length; i++)
        {
            Material[] loaded = Resources.LoadAll<Material>(ShelfFolders[i]);
            if (loaded == null) continue;
            for (int k = 0; k < loaded.Length; k++)
                if (loaded[k] != null && loaded[k].shader != null && !found.Contains(loaded[k])) found.Add(loaded[k]);
        }
        // Materials the cube renders cannot reach: the test car's own renderers that are switched off or inactive until
        // something happens (damage parts, lamps, the cabin), and particle systems, trails and lines in the district
        // (tyre smoke, crash systems with no particle alive).
        Renderer[] renderers = carRoot != null ? carRoot.GetComponentsInChildren<Renderer>(true) : new Renderer[0];
        AddHidden(renderers, found, true);
        AddHidden(Object.FindObjectsByType<ParticleSystemRenderer>(FindObjectsSortMode.None), found, false);
        AddHidden(Object.FindObjectsByType<TrailRenderer>(FindObjectsSortMode.None), found, false);
        AddHidden(Object.FindObjectsByType<LineRenderer>(FindObjectsSortMode.None), found, false);
        if (forward.sqrMagnitude < 1e-4f) forward = Vector3.forward;
        forward.Normalize();
        var shelf = new GameObject("Test Drive Shader Warm-up Shelf");
        Vector3 centre = eye + forward * ShelfDistance;
        Quaternion facing = Quaternion.LookRotation(forward, Vector3.up);
        shelf.transform.SetPositionAndRotation(centre, facing);
        if (found.Count == 0) return shelf;
        Mesh mesh = QuadMesh();
        int columns = Mathf.CeilToInt(Mathf.Sqrt(found.Count));
        float step = QuadSize * 1.2f;
        for (int i = 0; i < found.Count; i++)
        {
            var go = new GameObject(found[i].name);
            go.transform.SetParent(shelf.transform, false);
            int row = i / columns, column = i % columns;
            go.transform.localPosition = new Vector3((column - (columns - 1) * 0.5f) * step, ((columns - 1) * 0.5f - row) * step, 0f);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = found[i];
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = true;
            r.lightProbeUsage = LightProbeUsage.BlendProbes;
            count++;
        }
        return shelf;
    }

    /// <summary>The materials of renderers (only the hidden ones and particles, trails and lines when
    /// <paramref name="hiddenOnly"/>) not on the shelf yet.</summary>
    private static void AddHidden(Renderer[] renderers, List<Material> found, bool hiddenOnly)
    {
        for (int i = 0; i < renderers.Length && found.Count < MaxShelf; i++)
        {
            Renderer r = renderers[i];
            if (r == null) continue;
            if (hiddenOnly && r.enabled && r.gameObject.activeInHierarchy &&
                !(r is ParticleSystemRenderer) && !(r is TrailRenderer) && !(r is LineRenderer)) continue;
            Material[] mats = r.sharedMaterials;
            for (int k = 0; k < mats.Length && found.Count < MaxShelf; k++)
                if (mats[k] != null && mats[k].shader != null && !found.Contains(mats[k])) found.Add(mats[k]);
        }
    }

    private static Mesh QuadMesh()
    {
        if (quad != null) return quad;
        float h = QuadSize * 0.5f;
        quad = new Mesh { name = "Test Drive Warm-up Quad" };
        // Faces -Z, towards the eye (the shelf looks along +Z away from it).
        quad.vertices = new[] { new Vector3(-h, -h, 0f), new Vector3(h, -h, 0f), new Vector3(h, h, 0f), new Vector3(-h, h, 0f) };
        quad.normals = new[] { Vector3.back, Vector3.back, Vector3.back, Vector3.back };
        quad.tangents = new[] { new Vector4(1f, 0f, 0f, -1f), new Vector4(1f, 0f, 0f, -1f), new Vector4(1f, 0f, 0f, -1f), new Vector4(1f, 0f, 0f, -1f) };
        quad.uv = new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(0f, 1f) };
        quad.colors32 = new[] { new Color32(255, 255, 255, 255), new Color32(255, 255, 255, 255), new Color32(255, 255, 255, 255), new Color32(255, 255, 255, 255) };
        quad.triangles = new[] { 0, 2, 1, 0, 3, 2 };
        quad.RecalculateBounds();
        return quad;
    }
}
