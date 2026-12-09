using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Bakes the Concept's V6 crash shell for the headset: the outer V6 groups (block, heads and valve covers, intake
/// and superchargers, exhaust manifolds, timing covers and pulleys, oil pan; never the valve trains or the crank train)
/// combined per material in the V6 root's space from copies of the meshes (the shared model assets are never touched),
/// given automatic mesh LODs (MeshLodUtility), and saved as Assets/Resources/TestDrive/Bays/Shell_*.asset. On Quest the
/// bay draws these at LOD 2 (Renderer.forceMeshLod) instead of the 213k-triangle originals.
/// Menu: Aurelle > Test Drive > Bake Bay V6 Shell. Batch: -executeMethod TestDriveBayBake.Run (writes assets: unity_run.sh).
/// </summary>
public static class TestDriveBayBake
{
    private const string ScenePath = "Assets/Scenes/SampleScene.unity";
    private const string Folder = "Assets/Resources/TestDrive/Bays";
    private const string Log = "[Test Drive Bay Bake] ";

    private static readonly string[] Never =
    {
        "powertrain.engine.valves", "powertrain.engine.rockers", "powertrain.engine.camshaft", "powertrain.engine.crank-train",
        "powertrain.engine.valvetrain"
    };

    [MenuItem("Aurelle/Test Drive/Bake Bay V6 Shell")]
    public static void Run()
    {
        int code = 1;
        try { code = Bake() ? 0 : 1; }
        catch (Exception e) { Debug.LogException(e); }
        if (Application.isBatchMode) EditorApplication.Exit(code);
    }

    private static bool Bake()
    {
        if (EditorSceneManager.GetActiveScene().path != ScenePath) EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        GameObject hero = GameObject.Find("CarConcept");
        Transform v6 = hero != null ? hero.transform.Find("V6_Engine_Prototype(Clone)") : null;
        if (v6 == null)
        {
            Debug.LogError(Log + "CarConcept/V6_Engine_Prototype(Clone) not found");
            return false;
        }
        Matrix4x4 toV6 = v6.worldToLocalMatrix;
        var byMaterial = new Dictionary<Material, List<CombineInstance>>();
        var verts = new Dictionary<Material, int>();
        int kept = 0, skipped = 0, sourceTris = 0;
        foreach (MeshRenderer r in v6.GetComponentsInChildren<MeshRenderer>(true))
        {
            MeshFilter f = r.GetComponent<MeshFilter>();
            if (f == null || f.sharedMesh == null) continue;
            string id = IdOf(r.transform, v6);
            bool never = id == null;
            if (id != null)
                for (int i = 0; i < Never.Length; i++)
                    if (id.StartsWith(Never[i], StringComparison.Ordinal)) { never = true; break; }
            if (never) { skipped++; continue; }
            Mesh copy = UnityEngine.Object.Instantiate(f.sharedMesh);
            Material[] mats = r.sharedMaterials;
            for (int s = 0; s < copy.subMeshCount; s++)
            {
                if (copy.GetTopology(s) != MeshTopology.Triangles) continue;
                Material m = mats.Length > 0 ? mats[Mathf.Min(s, mats.Length - 1)] : null;
                if (m == null) continue;
                if (!byMaterial.TryGetValue(m, out List<CombineInstance> list))
                {
                    list = new List<CombineInstance>();
                    byMaterial[m] = list;
                    verts[m] = 0;
                }
                list.Add(new CombineInstance { mesh = copy, subMeshIndex = s, transform = toV6 * r.transform.localToWorldMatrix });
                verts[m] += copy.vertexCount;
                sourceTris += (int)(copy.GetIndexCount(s) / 3);
            }
            kept++;
        }
        if (!AssetDatabase.IsValidFolder(Folder))
        {
            if (!AssetDatabase.IsValidFolder("Assets/Resources/TestDrive")) AssetDatabase.CreateFolder("Assets/Resources", "TestDrive");
            AssetDatabase.CreateFolder("Assets/Resources/TestDrive", "Bays");
        }
        foreach (string old in Directory.GetFiles(Folder, "Shell_*.asset"))
            AssetDatabase.DeleteAsset(old.Replace('\\', '/'));
        var report = new System.Text.StringBuilder();
        int total0 = 0, total2 = 0;
        foreach (KeyValuePair<Material, List<CombineInstance>> kv in byMaterial)
        {
            var mesh = new Mesh { name = "Shell " + kv.Key.name };
            if (verts[kv.Key] > 65000) mesh.indexFormat = IndexFormat.UInt32;
            mesh.CombineMeshes(kv.Value.ToArray(), true, true, false);
            mesh.RecalculateBounds();
            MeshLodUtility.GenerateMeshLods(mesh, (MeshLodUtility.LodGenerationFlags)0, 4);
            int lods = mesh.lodCount;
            int t0 = (int)(mesh.GetIndexCount(0) / 3);
            int t2 = lods > 2 ? (int)(mesh.GetLod(0, 2).indexCount / 3) : lods > 1 ? (int)(mesh.GetLod(0, lods - 1).indexCount / 3) : t0;
            if (lods > 1) t0 = (int)(mesh.GetLod(0, 0).indexCount / 3);
            total0 += t0;
            total2 += t2;
            string file = Folder + "/Shell_" + Safe(kv.Key.name) + ".asset";
            AssetDatabase.CreateAsset(mesh, file);
            report.Append(report.Length > 0 ? "; " : "").Append(mesh.name).Append(": ").Append(lods).Append(" LODs, ").Append(t0).Append(" -> ").Append(t2).Append(" tris at LOD 2");
        }
        AssetDatabase.SaveAssets();
        Debug.Log(Log + kept + " outer V6 meshes (" + skipped + " valve and crank train meshes left out), " + sourceTris + " source tris, " + byMaterial.Count +
                  " shell meshes: " + total0 + " tris at LOD 0, " + total2 + " at LOD 2. " + report);
        return byMaterial.Count > 0;
    }

    private static string IdOf(Transform t, Transform stop)
    {
        for (Transform p = t; p != null; p = p.parent)
        {
            if (p.TryGetComponent(out CarPartInfo info) && !string.IsNullOrEmpty(info.id)) return info.id;
            if (p == stop) break;
        }
        return null;
    }

    private static string Safe(string n)
    {
        var sb = new System.Text.StringBuilder(n.Length);
        foreach (char c in n) sb.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_');
        return sb.ToString();
    }
}

/// <summary>
/// Front views of the bay for the crash sequences (P7 verification, editor only). With AAC_BAY_VIEW=front (or
/// frontleft, frontright) set, the crash-sequence tool's 'side' camera is moved, just before each of its renders, to look
/// into the test car's nose from 2.6 m ahead (from the front-left or front-right corner), and the bench obstacle is left
/// out of that one render so a nose pressed against the wall can be seen. Nothing happens without the variable.
/// </summary>
[InitializeOnLoad]
public static class TestDriveBayView
{
    private static readonly string Mode = Environment.GetEnvironmentVariable("AAC_BAY_VIEW");
    private static readonly List<Renderer> hidden = new List<Renderer>();

    static TestDriveBayView()
    {
        if (string.IsNullOrEmpty(Mode)) return;
        RenderPipelineManager.beginCameraRendering += Begin;
        RenderPipelineManager.endCameraRendering += End;
    }

    private static void Begin(ScriptableRenderContext context, Camera cam)
    {
        if (!Application.isPlaying || cam == null || cam.name != "Crash Sequence Camera side") return;
        TestDriveVehicle car = null;
        foreach (TestDriveVehicle v in UnityEngine.Object.FindObjectsByType<TestDriveVehicle>(FindObjectsSortMode.None))
            if (v.isActiveAndEnabled) { car = v; break; }
        if (car == null) return;
        Transform root = car.transform;
        float h = car.HalfLength;
        Vector3 eye = Mode == "frontleft" ? new Vector3(-1.5f, 1.05f, h + 1.9f) : Mode == "frontright" ? new Vector3(1.5f, 1.05f, h + 1.9f) : new Vector3(0.35f, 1.0f, h + 2.6f);
        Vector3 at = new Vector3(Mode == "frontleft" ? -0.35f : Mode == "frontright" ? 0.35f : 0f, 0.45f, h - 0.5f);
        Vector3 e = root.TransformPoint(eye), a = root.TransformPoint(at);
        cam.transform.SetPositionAndRotation(e, Quaternion.LookRotation(a - e, Vector3.up));
        hidden.Clear();
        foreach (Renderer r in UnityEngine.Object.FindObjectsByType<Renderer>(FindObjectsSortMode.None))
        {
            if (!r.enabled || !r.gameObject.name.StartsWith("Crash Bench", StringComparison.Ordinal)) continue;
            if ((r.bounds.ClosestPoint(e) - e).magnitude > 6f && (r.bounds.ClosestPoint(a) - a).magnitude > 3f) continue;
            r.enabled = false;
            hidden.Add(r);
        }
    }

    private static void End(ScriptableRenderContext context, Camera cam)
    {
        if (hidden.Count == 0 || cam == null || cam.name != "Crash Sequence Camera side") return;
        for (int i = 0; i < hidden.Count; i++) if (hidden[i] != null) hidden[i].enabled = true;
        hidden.Clear();
    }
}
