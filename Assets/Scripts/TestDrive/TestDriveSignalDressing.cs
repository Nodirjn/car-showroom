using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Dresses the scene's traffic signals (at <see cref="TestDriveCity.PreInstall"/>): every 'Signal Head' under 'Exterior
/// Environment' gets a 0.75 x 1.85 m black backplate with a 5 cm reflective yellow border behind its housing, a visor over
/// each lamp (a 180-degree half tube, radius 0.16 m, 0.25 m deep, 12 segments, open at the bottom, tilted down 8
/// degrees), a cap on its mast and a collar at the mast's foot; every 'Pedestrian Signal' gets visors and a cap. The lamp
/// spheres become flat lenses (z scale 0.25 of x). They keep their renderers and materials, which ExteriorTrafficSignal
/// switches; when a lamp is part of the scene's static batch (its mesh is merged and cannot be scaled), a flat copy takes
/// its place and this component copies the lamp's material to the copy whenever the signal switches it (no allocation).
/// All dressing is merged per material and per junction into a few static meshes; no shadows on the Quest.
/// </summary>
public sealed class TestDriveSignalDressing : MonoBehaviour
{
    public static int Heads { get; private set; }
    public static int Pedestrian { get; private set; }
    public static int LensesScaled { get; private set; }
    public static int LensesCopied { get; private set; }

    private Renderer[] sources = new Renderer[0];
    private Renderer[] copies = new Renderer[0];
    private Material[] shown = new Material[0];

    private static readonly string[] LampNames = { "Red Traffic Lamp", "Amber Traffic Lamp", "Green Traffic Lamp", "Walk Indicator", "Wait Indicator" };

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        Heads = Pedestrian = LensesScaled = LensesCopied = 0;
    }

    /// <summary>Copies each lamp's switched material onto its flat lens copy.</summary>
    private void LateUpdate()
    {
        for (int i = 0; i < sources.Length; i++)
        {
            Renderer s = sources[i];
            if (s == null) continue;
            Material m = s.sharedMaterial;
            if (ReferenceEquals(m, shown[i])) continue;
            shown[i] = m;
            if (copies[i] != null) copies[i].sharedMaterial = m;
        }
    }

    public static void Dress()
    {
        if (Heads > 0 || Pedestrian > 0) return;
        GameObject env = GameObject.Find("Exterior Environment");
        if (env == null) return;
        bool quest = TestDriveCity.IsQuest;
        var heads = new List<Transform>();
        var walks = new List<Transform>();
        foreach (Transform t in env.GetComponentsInChildren<Transform>(true))
        {
            if (t.name == "Signal Head") heads.Add(t);
            else if (t.name == "Pedestrian Signal") walks.Add(t);
        }
        if (heads.Count == 0 && walks.Count == 0) return;
        var root = new GameObject("Signal Dressing").transform;
        var batches = new TestDriveDressingBatches(quest, 60f);
        Material paint = TestDriveDressingBatches.Prop("Props_SignalPaint", new Color(0.05f, 0.05f, 0.05f), 0.2f, 0.35f);
        Material yellow = TestDriveDressingBatches.Prop("Props_ReflectiveYellow", new Color(0.85f, 0.7f, 0.1f), 0f, 0.6f);
        var sourceList = new List<Renderer>();
        var copyList = new List<Renderer>();
        Mesh sphere = null;

        foreach (Transform head in heads)
        {
            Matrix4x4 m = head.localToWorldMatrix;
            // Backplate behind the housing (housing: 0.47 x 1.53 x 0.38 at y 5.1), its front 5 mm behind the housing's back.
            TestDriveMeshBuilder b = batches.At(paint, head.position, m);
            b.Box(new Vector3(0f, 5.1f, -0.205f), new Vector3(0.75f, 1.85f, 0.02f));
            // Reflective border, 5 cm, on the plate's front face round the housing.
            TestDriveMeshBuilder y = batches.At(yellow, head.position, m);
            const float bz = -0.1935f, w = 0.75f, h = 1.85f, e = 0.05f, cy = 5.1f;
            Border(y, cy, bz, w, h, e);
            // Visors over the three lamps (lamps at y 5.6, 5.1, 4.6, z 0.205; housing front at z 0.19).
            foreach (float ly in new[] { 5.6f, 5.1f, 4.6f })
            {
                b.M = batches.Local(head.position) * m * Matrix4x4.TRS(new Vector3(0f, ly, 0.19f), Quaternion.Euler(8f, 0f, 0f), Vector3.one);
                TestDriveStreetMeshes.Visor(b, 0.16f, 0.25f, quest ? 8 : 12);
            }
            // Mast cap (mast: radius 0.105, top at 6.2) and base collar.
            b.M = batches.Local(head.position) * m * Matrix4x4.Translate(new Vector3(0f, 6.2f, 0f));
            b.Lathe(new[] { new Vector2(0.125f, -0.04f), new Vector2(0.125f, 0.02f), new Vector2(0.09f, 0.07f), new Vector2(0.03f, 0.1f) }, 12, true, true);
            b.M = batches.Local(head.position) * m;
            b.Lathe(new[] { new Vector2(0.19f, 0f), new Vector2(0.19f, 0.05f), new Vector2(0.15f, 0.09f), new Vector2(0.135f, 0.3f), new Vector2(0.11f, 0.32f) }, 12, false, true);
            Lenses(head, ref sphere, sourceList, copyList);
            Heads++;
        }
        foreach (Transform walk in walks)
        {
            Matrix4x4 m = walk.localToWorldMatrix;
            TestDriveMeshBuilder b = batches.At(paint, walk.position, m);
            // Housing 0.42 x 0.76 x 0.30 at y 2.1; lamps at y 2.28 and 1.90, z 0.17.
            foreach (float ly in new[] { 2.28f, 1.9f })
            {
                b.M = batches.Local(walk.position) * m * Matrix4x4.TRS(new Vector3(0f, ly, 0.15f), Quaternion.Euler(8f, 0f, 0f), Vector3.one);
                TestDriveStreetMeshes.Visor(b, 0.13f, 0.18f, quest ? 8 : 12);
            }
            b.M = batches.Local(walk.position) * m * Matrix4x4.Translate(new Vector3(0f, 2.48f, 0f));
            b.Lathe(new[] { new Vector2(0.23f, 0f), new Vector2(0.23f, 0.03f), new Vector2(0.17f, 0.05f) }, 4, false, true);
            Lenses(walk, ref sphere, sourceList, copyList);
            Pedestrian++;
        }
        batches.Flush(root, "Signal Dressing", !quest);
        if (batches.Made.Count > 0) StaticBatchingUtility.Combine(batches.Made.ToArray(), root.gameObject);
        // The flat copies static-batched too, so lamps showing the same material still draw together.
        if (copyList.Count > 0)
        {
            var gos = new GameObject[copyList.Count];
            for (int i = 0; i < gos.Length; i++) gos[i] = copyList[i].gameObject;
            StaticBatchingUtility.Combine(gos, root.gameObject);
        }
        var mirror = root.gameObject.AddComponent<TestDriveSignalDressing>();
        mirror.sources = sourceList.ToArray();
        mirror.copies = copyList.ToArray();
        mirror.shown = new Material[mirror.sources.Length];
        Debug.Log("[Test Drive] Signal dressing: " + Heads + " signal heads (backplate, border, 3 visors, mast cap and collar), " + Pedestrian +
                  " pedestrian signals; lenses flattened " + LensesScaled + ", static-batched lamps given a flat copy " + LensesCopied + "; " + batches.Summary);
    }

    private static void Border(TestDriveMeshBuilder y, float cy, float z, float w, float h, float e)
    {
        float x0 = -w * 0.5f, x1 = w * 0.5f, y0 = cy - h * 0.5f, y1 = cy + h * 0.5f;
        // Four strips, faces towards +z.
        Strip(y, new Vector3(x0, y1 - e, z), new Vector3(x1, y1, z));
        Strip(y, new Vector3(x0, y0, z), new Vector3(x1, y0 + e, z));
        Strip(y, new Vector3(x0, y0 + e, z), new Vector3(x0 + e, y1 - e, z));
        Strip(y, new Vector3(x1 - e, y0 + e, z), new Vector3(x1, y1 - e, z));
    }

    private static void Strip(TestDriveMeshBuilder b, Vector3 min, Vector3 max)
    {
        // Facing +z.
        b.Quad(new Vector3(min.x, min.y, min.z), new Vector3(max.x, min.y, min.z), new Vector3(max.x, max.y, min.z), new Vector3(min.x, max.y, min.z));
    }

    /// <summary>Each lamp sphere flattened to a lens (z 0.25 of x), or, when it is static-batched, hidden behind a flat copy.</summary>
    private static void Lenses(Transform head, ref Mesh sphere, List<Renderer> sources, List<Renderer> copies)
    {
        foreach (Transform t in head)
        {
            if (System.Array.IndexOf(LampNames, t.name) < 0) continue;
            Renderer r = t.GetComponent<Renderer>();
            if (r == null) continue;
            Vector3 s = t.localScale;
            if (!r.isPartOfStaticBatch)
            {
                t.localScale = new Vector3(s.x, s.y, s.x * 0.25f);
                LensesScaled++;
                continue;
            }
            if (sphere == null)
            {
                GameObject probe = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                sphere = probe.GetComponent<MeshFilter>().sharedMesh;
                Destroy(probe);
            }
            var lens = new GameObject(t.name + " Lens") { isStatic = true };
            lens.transform.SetParent(head, false);
            lens.transform.localPosition = t.localPosition;
            lens.transform.localRotation = t.localRotation;
            lens.transform.localScale = new Vector3(s.x, s.y, s.x * 0.25f);
            lens.AddComponent<MeshFilter>().sharedMesh = sphere;
            MeshRenderer copy = lens.AddComponent<MeshRenderer>();
            copy.sharedMaterial = r.sharedMaterial;
            copy.shadowCastingMode = ShadowCastingMode.Off;
            copy.lightProbeUsage = r.lightProbeUsage;
            r.enabled = false;
            sources.Add(r);
            copies.Add(copy);
            LensesCopied++;
        }
    }
}
