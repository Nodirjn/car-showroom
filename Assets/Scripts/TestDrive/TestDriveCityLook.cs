using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The city's surfaces for the test drive, by name, through <see cref="TestDriveCity"/>'s hooks:
/// - Before the city is built (PreInstall), on the scene's 'Exterior Environment': floor reveals, window heads and
///   balcony slabs become stone trim (they were shiny metal), plinths, parapets, roof screens and planters granite,
///   curbs concrete (they were facade limestone with its checker), bench slats wood (they were brick), the lantern
///   heads, signal housings, bins and utility cabinets dark metal (they were gold, or the graphite facade's panels),
///   planting beds granite, and the painted sidewalk control joints go (the paving has its own joints).
///   The city then looks its materials up by name and builds with the new ones. The new buildings' facades come from
///   a palette of seventeen: the scene's four facade finishes, cream plaster, white plaster, dark brick, old brick, and
///   painted, yellow and red plaster in three tones each (base, _B darker, _C lighter, hue +-3 %), all weathered by
///   the World Box Lit shader (TestDriveWeathering.hlsl: base grime, streaks, macro variation).
/// - After the city is built, before it is static-batched (PreBatch), the same overrides on the new streets and blocks.
/// Only sharedMaterial changes on renderers (also fine on static-batched ones); the material assets are never
/// edited at run time. The materials live in Resources/TestDrive/CitySurfaces (made by TestDriveCityMaterials).
/// </summary>
public static class TestDriveCityLook
{
    public const string Folder = "TestDrive/CitySurfaces/";
    private static readonly int DaylightId = Shader.PropertyToID("_TestDriveDaylight");
    private static readonly int WindowLitId = Shader.PropertyToID("_TestDriveWindowLit");

    private static readonly Dictionary<string, string> Overrides = new Dictionary<string, string>
    {
        { "Continuous Floor Reveal", "Trim_Stone" },
        { "Window Head", "Trim_Stone" },
        { "Slim Balcony Slab", "Trim_Stone" },
        { "Ground Floor Plinth", "Plinth_Granite" },
        { "Roof Parapet", "Plinth_Granite" },
        { "Roof Mechanical Screen", "Plinth_Granite" },
        { "Stone Landscape Planter", "Plinth_Granite" },
        { "Raised Granite Curb", "Curb_Concrete" },
        { "Park Kerb", "Curb_Concrete" },
        { "Oak Bench Slat", "Bench_Wood" },
        { "LED Luminaire", "Luminaire_Dark" },
        // Small street props share Facade_Graphite with the building plinths (a concrete wall finish).
        { "Signal Head Housing", "Luminaire_Dark" },
        { "Pedestrian Signal Housing", "Luminaire_Dark" },
        { "City Waste Bin", "Luminaire_Dark" },
        { "Street Utility Cabinet", "Luminaire_Dark" },
        { "Linear Ornamental Planting Bed", "Plinth_Granite" },
    };
    private const string HiddenJoint = "Sidewalk Control Joint";
    private static readonly string[] ExtraFacades =
    {
        "Facade_Plaster_Cream", "Facade_Plaster_White", "Facade_Brick_Dark", "Facade_Brick_Old",
        "Facade_Painted_Plaster", "Facade_Painted_Plaster_B", "Facade_Painted_Plaster_C",
        "Facade_Yellow_Plaster", "Facade_Yellow_Plaster_B", "Facade_Yellow_Plaster_C",
        "Facade_Red_Plaster", "Facade_Red_Plaster_B", "Facade_Red_Plaster_C",
    };

    private static readonly Dictionary<string, Material> loaded = new Dictionary<string, Material>();
    private static readonly List<Renderer> scratch = new List<Renderer>();

    /// <summary>Renderers retargeted and joints hidden by the last calls (for the logs and checks).</summary>
    public static int Retargeted { get; private set; }
    public static int JointsHidden { get; private set; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void Register()
    {
        loaded.Clear();
        Retargeted = JointsHidden = 0;
        TestDriveCity.PreInstall -= OnPreInstall;
        TestDriveCity.PreInstall += OnPreInstall;
        TestDriveCity.PreBatch -= OnPreBatch;
        TestDriveCity.PreBatch += OnPreBatch;
    }

    private static void OnPreInstall()
    {
        Shader.SetGlobalFloat(DaylightId, 1f);
        Shader.SetGlobalFloat(WindowLitId, TestDriveDayNight.DayWindowLit);
        GameObject exterior = GameObject.Find("Exterior Environment");
        if (exterior != null) ApplyOverrides(exterior.transform);
        Material[] palette = Palette(exterior != null ? exterior.transform : null);
        if (palette.Length > 0) TestDriveCity.FacadePalette = palette;
        Debug.Log("[Test Drive] City look: " + Retargeted + " scene renderers retargeted, " + JointsHidden + " joints hidden, "
                  + palette.Length + " facade finishes.");
    }

    private static void OnPreBatch(Transform root)
    {
        int before = Retargeted;
        if (root != null) ApplyOverrides(root);
        GameObject exterior = GameObject.Find("Exterior Environment");
        int masses = 0, world = 0;
        CountFacades(root, ref masses, ref world);
        if (exterior != null) CountFacades(exterior.transform, ref masses, ref world);
        Debug.Log("[Test Drive] City look: " + (Retargeted - before) + " new city renderers retargeted; " + world + " of " + masses
                  + " facade masses drawn with " + WorldShader + ".");
    }

    private const string WorldShader = "Aurelle/World Box Lit";

    /// <summary>Counts the 'Facade Mass' renderers under <paramref name="scope"/> and those on the world-box shader.</summary>
    private static void CountFacades(Transform scope, ref int masses, ref int world)
    {
        if (scope == null) return;
        scratch.Clear();
        scope.GetComponentsInChildren(true, scratch);
        foreach (Renderer r in scratch)
        {
            if (r.gameObject.name != "Facade Mass") continue;
            masses++;
            Material m = r.sharedMaterial;
            if (m != null && m.shader != null && m.shader.name == WorldShader) world++;
        }
        scratch.Clear();
    }

    /// <summary>Retargets every renderer under <paramref name="scope"/> whose name has an override.</summary>
    public static void ApplyOverrides(Transform scope)
    {
        if (scope == null) return;
        scratch.Clear();
        scope.GetComponentsInChildren(true, scratch);
        foreach (Renderer r in scratch)
        {
            string name = r.gameObject.name;
            if (name == HiddenJoint)
            {
                if (r.enabled) { r.enabled = false; JointsHidden++; }
                continue;
            }
            if (!Overrides.TryGetValue(name, out string materialName)) continue;
            Material m = Load(materialName);
            if (m == null) continue;
            int slots = r.sharedMaterials.Length;
            if (slots <= 1)
            {
                if (r.sharedMaterial == m) continue;
                r.sharedMaterial = m;
            }
            else
            {
                var all = new Material[slots];
                for (int i = 0; i < slots; i++) all[i] = m;
                r.sharedMaterials = all;
            }
            Retargeted++;
        }
        scratch.Clear();
    }

    /// <summary>The scene's facade finishes (from its building masses) and the extra ones (<see cref="ExtraFacades"/>).</summary>
    public static Material[] Palette(Transform exterior)
    {
        var found = new List<Material>();
        if (exterior != null)
        {
            scratch.Clear();
            exterior.GetComponentsInChildren(true, scratch);
            foreach (Renderer r in scratch)
            {
                if (r.gameObject.name != "Facade Mass") continue;
                Material m = r.sharedMaterial;
                if (m != null && m.name.StartsWith("Facade_", System.StringComparison.Ordinal) && !found.Contains(m)) found.Add(m);
            }
            scratch.Clear();
            found.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
        }
        foreach (string name in ExtraFacades)
        {
            Material m = Load(name);
            if (m != null && !found.Contains(m)) found.Add(m);
        }
        return found.ToArray();
    }

    /// <summary>A city material from Resources/TestDrive/CitySurfaces (null, with a warning once, when missing).</summary>
    public static Material Load(string name)
    {
        if (loaded.TryGetValue(name, out Material m)) return m;
        m = Resources.Load<Material>(Folder + name);
        if (m == null) Debug.LogWarning("[Test Drive] Resources/" + Folder + name + ".mat is missing; that part keeps its material.");
        loaded[name] = m;
        return m;
    }
}
