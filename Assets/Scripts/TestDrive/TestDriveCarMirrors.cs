using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The car's mirror glass (build step 210). The showroom models paint the mirrors flat black, so from the driver's
/// seat they read as holes. Each mirror (a small, flat, upright renderer with "mirror" in its name, such as the
/// Tesla's door_lf_mirror_inside, door_rf_mirror_inside and mirror_inside) gets a grey, fully metallic and smooth
/// URP Lit material, so it shows the reflection probes' view of the street on both platforms at no extra cost; at
/// night, when that view is only the black sky, a faint fill keeps the glass from reading as a hole
/// (<see cref="SetDaylight"/>, driven by <see cref="TestDriveVehicle.SetCabinDaylight"/>). Live render-texture
/// mirrors are left for later.
/// </summary>
public static class TestDriveCarMirrors
{
    private const float MaxExtent = 0.35f;      // m: a mirror glass is small
    private const float Flatness = 0.25f;       // thickness below this share of the largest extent
    private const float MirrorReflectance = 0.55f;
    // The street has no reflection probe of its own, so the glass reflects the sky, and the night sky is black: then
    // the mirrors read as holes beside a street that is lit. At night a faint fill stands in for the dim view the glass
    // would show (linear; set so that after the night exposure it reads about as dark as the street seen beside it);
    // the street lamps' own highlights still show on top. The door mirrors are seen through the tinted side windows;
    // the rear-view mirror is seen directly and shows the dark cabin and the rear window, so its fill is lower.
    private static readonly Vector4 DoorNightFill = new Vector4(0.045f, 0.047f, 0.06f, 1f);
    private static readonly Vector4 InsideNightFill = new Vector4(0.013f, 0.0135f, 0.017f, 1f);
    private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");
    private static Material doorGlass, insideGlass;
    private static float fillDaylight = -1f;

    public static void Attach(TestDriveCarBuildInfo info)
    {
        if (info.Root == null) return;
        Matrix4x4 rootFromWorld = info.Root.worldToLocalMatrix;
        float halfWidth = info.Vehicle != null && info.Vehicle.HalfWidth > 0f ? info.Vehicle.HalfWidth : info.Body.extents.x;
        int count = 0;
        string names = string.Empty;
        foreach (MeshRenderer renderer in info.Root.GetComponentsInChildren<MeshRenderer>(true))
        {
            if (renderer.name.IndexOf("mirror", System.StringComparison.OrdinalIgnoreCase) < 0) continue;
            MeshFilter filter = renderer.GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null) continue;
            Matrix4x4 toCar = rootFromWorld * renderer.transform.localToWorldMatrix;
            if (!IsMirrorGlass(filter.sharedMesh, toCar)) continue;
            // The rear-view mirror hangs near the centre line; the door mirrors stand outside the body.
            bool inside = Mathf.Abs(TestDriveWheelRig.CarBox(toCar, filter.sharedMesh.bounds).center.x) < halfWidth * 0.5f;
            Material m = Glass(inside);
            if (m == null) return;
            Material[] materials = renderer.sharedMaterials;
            for (int i = 0; i < materials.Length; i++) materials[i] = m;
            renderer.sharedMaterials = materials;
            renderer.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.BlendProbes;
            count++;
            names += (names.Length > 0 ? ", " : "") + renderer.name + (inside ? " (inside)" : "");
        }
        string car = info.Vehicle != null && info.Vehicle.Profile != null ? info.Vehicle.Profile.DisplayName : info.Root.name;
        Debug.Log("[Test Drive] " + car + ": " + count + " mirror glass surfaces" + (count > 0 ? " (" + names + ")" : "") + ".");
    }

    /// <summary>Small, flat and upright, in car space. Flatness is measured across the vertices (the least-spread
    /// direction), so a glass turned at an angle still counts; without readable vertices the box decides.</summary>
    private static bool IsMirrorGlass(Mesh mesh, Matrix4x4 toCar)
    {
        Bounds box = TestDriveWheelRig.CarBox(toCar, mesh.bounds);
        Vector3 size = box.size;
        float largest = Mathf.Max(size.x, Mathf.Max(size.y, size.z));
        if (largest <= 0.01f || largest >= MaxExtent) return false;
        if (!mesh.isReadable)
        {
            float smallest = Mathf.Min(size.x, Mathf.Min(size.y, size.z));
            return smallest < Flatness * largest && size.y > smallest + 1e-4f;
        }
        Vector3[] vertices = mesh.vertices;
        if (vertices.Length < 3) return false;
        var points = new List<Vector3>(Mathf.Min(vertices.Length, 4000));
        int step = Mathf.Max(1, vertices.Length / 4000);
        Vector3 mean = Vector3.zero;
        for (int v = 0; v < vertices.Length; v += step)
        {
            Vector3 p = toCar.MultiplyPoint3x4(vertices[v]);
            points.Add(p);
            mean += p;
        }
        mean /= points.Count;
        Vector3 normal = LeastSpread(points, mean);
        float lo = float.MaxValue, hi = float.MinValue;
        for (int i = 0; i < points.Count; i++)
        {
            float d = Vector3.Dot(points[i] - mean, normal);
            lo = Mathf.Min(lo, d);
            hi = Mathf.Max(hi, d);
        }
        float thickness = hi - lo;
        // Upright: the glass faces sideways or backwards, not up or down.
        return thickness < Flatness * largest && Mathf.Abs(normal.y) < 0.6f;
    }

    /// <summary>The eigenvector of the smallest eigenvalue of the points' covariance (power iteration on the
    /// shifted matrix).</summary>
    private static Vector3 LeastSpread(List<Vector3> points, Vector3 mean)
    {
        float xx = 0f, xy = 0f, xz = 0f, yy = 0f, yz = 0f, zz = 0f;
        for (int i = 0; i < points.Count; i++)
        {
            Vector3 d = points[i] - mean;
            xx += d.x * d.x; xy += d.x * d.y; xz += d.x * d.z;
            yy += d.y * d.y; yz += d.y * d.z; zz += d.z * d.z;
        }
        float trace = xx + yy + zz;
        if (trace <= 1e-12f) return Vector3.up;
        // M = trace*I - C has the same eigenvectors, with the smallest eigenvalue of C now the largest.
        float a = trace - xx, b = -xy, c = -xz, e = trace - yy, f = -yz, g = trace - zz;
        Vector3 v = new Vector3(0.577f, 0.577f, 0.577f);
        for (int k = 0; k < 64; k++)
        {
            Vector3 n = new Vector3(a * v.x + b * v.y + c * v.z, b * v.x + e * v.y + f * v.z, c * v.x + f * v.y + g * v.z);
            float m = n.magnitude;
            if (m < 1e-12f) break;
            v = n / m;
        }
        return v;
    }

    private static Material Glass(bool inside)
    {
        Material existing = inside ? insideGlass : doorGlass;
        if (existing != null) return existing;
        Shader lit = Shader.Find("Universal Render Pipeline/Lit");
        if (lit == null) return null;
        var glass = new Material(lit) { name = inside ? "Test Drive Mirror Glass (inside)" : "Test Drive Mirror Glass" };
        // A metal's reflectance is its base colour, so a near-black base (0.02) reflects nothing and the glass stays
        // black; 0.55 shows the probe's view of the street, dimmed as a tinted mirror glass would.
        glass.SetColor("_BaseColor", new Color(MirrorReflectance, MirrorReflectance, MirrorReflectance, 1f));
        glass.SetFloat("_Metallic", 1f);
        glass.SetFloat("_Smoothness", 0.95f);
        if (glass.HasProperty("_EnvironmentReflections")) glass.SetFloat("_EnvironmentReflections", 1f);
        if (glass.HasProperty("_SpecularHighlights")) glass.SetFloat("_SpecularHighlights", 1f);
        // The night fill (see SetDaylight); black until the time of day is known.
        glass.EnableKeyword("_EMISSION");
        glass.SetVector(EmissionColorId, Vector4.zero);
        if (inside) insideGlass = glass;
        else doorGlass = glass;
        fillDaylight = -1f;
        return glass;
    }

    /// <summary>The time of day for the mirror glass (1 day, 0 night): by day the probe's reflection alone, at night
    /// the faint fill for the dim view behind. Cheap to call every frame: the materials change only with the light.</summary>
    public static void SetDaylight(float daylight)
    {
        if (doorGlass == null && insideGlass == null) return;
        float d = Mathf.Clamp01(daylight);
        bool reachesEnd = (d == 0f || d == 1f) && d != fillDaylight;
        if (!reachesEnd && Mathf.Abs(d - fillDaylight) < 0.004f) return;
        fillDaylight = d;
        if (doorGlass != null) doorGlass.SetVector(EmissionColorId, DoorNightFill * (1f - d));
        if (insideGlass != null) insideGlass.SetVector(EmissionColorId, InsideNightFill * (1f - d));
    }
}
