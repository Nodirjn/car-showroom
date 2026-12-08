using System;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

/// <summary>
/// Flattens the city ground under the test-drive city. 'Rolling City Ground' (ExteriorCityGround.asset, the mesh
/// 'Exterior City Ground Relief') rose up to 1.1 m where |x| &gt; 125 or z &lt; -75, which is where the test drive's
/// new streets lie: grass showed through the asphalt and the cars bumped over the mounds. Every vertex south of
/// z = 150 at street level is set to -0.05 (the showroom pit at -0.2 is left alone); only the northern hills, where
/// nothing was built, keep their relief. The scene's MeshFilter and MeshCollider both use the asset, so the picture
/// and the physics change together, with no scene edit. Idempotent.
/// Menu: Aurelle > Fix > Flatten City Ground. Batch: -executeMethod TestDriveCityGroundFlatten.Run (exits 0 or 1).
/// </summary>
public static class TestDriveCityGroundFlatten
{
    private const string MeshPath = "Assets/Models/Exterior/ExteriorCityGround.asset";
    private const string MeshName = "Exterior City Ground Relief";
    private const float StreetLevel = -0.05f, FlatSouthOf = 150f, PitBelow = -0.1f;

    [MenuItem("Aurelle/Fix/Flatten City Ground")]
    private static void FromMenu()
    {
        try { Flatten(); }
        catch (Exception exception) { Debug.LogException(exception); }
    }

    /// <summary>Batch entry point.</summary>
    public static void Run()
    {
        int code = 0;
        try { Flatten(); }
        catch (Exception exception)
        {
            Debug.LogException(exception);
            code = 1;
        }
        if (Application.isBatchMode) EditorApplication.Exit(code);
    }

    public static int Flatten()
    {
        Mesh mesh = null;
        foreach (Object o in AssetDatabase.LoadAllAssetsAtPath(MeshPath))
            if (o is Mesh m && (m.name == MeshName || mesh == null)) mesh = m;
        if (mesh == null) throw new InvalidOperationException("No mesh in " + MeshPath);
        Vector3[] v = mesh.vertices;
        if (v.Length == 0) throw new InvalidOperationException(MeshPath + " has no vertices (not readable?)");
        // The builder's grid: rows of equal z, 'columns' vertices each (index = row * columns + column).
        int columns = 1;
        while (columns < v.Length && Mathf.Approximately(v[columns].z, v[0].z)) columns++;
        int rows = v.Length / columns;
        if (columns * rows != v.Length) throw new InvalidOperationException("Not a grid: " + v.Length + " vertices, " + columns + " per row");

        int changed = 0;
        float highest = float.NegativeInfinity;
        for (int i = 0; i < v.Length; i++)
        {
            if (v[i].z >= FlatSouthOf || v[i].y <= PitBelow) continue;
            highest = Mathf.Max(highest, v[i].y);
            if (Mathf.Abs(v[i].y - StreetLevel) < 1e-5f) continue;
            v[i].y = StreetLevel;
            changed++;
        }
        // The showroom pit and the ring of vertices round it keep upward normals (the step faces would tilt them).
        int x0 = int.MaxValue, x1 = -1, z0 = int.MaxValue, z1 = -1;
        for (int i = 0; i < v.Length; i++)
        {
            if (v[i].y > PitBelow) continue;
            int x = i % columns, z = i / columns;
            x0 = Mathf.Min(x0, x); x1 = Mathf.Max(x1, x);
            z0 = Mathf.Min(z0, z); z1 = Mathf.Max(z1, z);
        }
        mesh.vertices = v;
        mesh.RecalculateNormals();
        Vector3[] normals = mesh.normals;
        int ring = 0;
        if (x1 >= 0)
            for (int z = Mathf.Max(0, z0 - 1); z <= Mathf.Min(rows - 1, z1 + 1); z++)
                for (int x = Mathf.Max(0, x0 - 1); x <= Mathf.Min(columns - 1, x1 + 1); x++)
                {
                    normals[z * columns + x] = Vector3.up;
                    ring++;
                }
        mesh.normals = normals;
        mesh.RecalculateBounds();
        EditorUtility.SetDirty(mesh);
        AssetDatabase.SaveAssets();
        Debug.Log("[Flatten City Ground] " + MeshPath + ": " + changed + " of " + v.Length + " vertices set to y " + StreetLevel +
                  " (south of z " + FlatSouthOf + ", highest before " + highest.ToString("0.###") + "), grid " + columns + " x " + rows +
                  ", " + ring + " pit-ring normals up, bounds " + mesh.bounds);
        return changed;
    }
}
