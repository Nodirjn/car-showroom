using System.Diagnostics;
using UnityEngine;
using Debug = UnityEngine.Debug;

/// <summary>
/// The test drive city's buildings made less of a toy, through <see cref="TestDriveCity"/>'s hooks:
/// - PreInstall: every upper-floor window in the scene (inactive ones too) gets the room-behind-the-glass material
///   Resources/TestDrive/CityBuildings/Window_Interior (TestDriveWindow.shader); <see cref="TestDriveCity"/> then
///   looks the window material up by name, so the generated blocks' windows get it as well. Also the defaults of the
///   shader globals the windows read (_TestDriveDaylight 1, _TestDriveWindowLit 0.12; TestDriveDayNight drives them
///   afterwards).
/// - PreBatch: <see cref="TestDriveKitFacades.Build"/> (the Poly Haven kit modules on the KitApartment and KitBrick street
///   faces), then <see cref="TestDriveFacadeKit.Decorate"/> (sills, heads, jambs, cornices, parapets, gravel roofs, rooftop
///   plant, balconies, and the panes rebuilt with their exact room data).
/// - Installed: <see cref="TestDriveGrassTufts"/> along the verges, trunks and park kerbs.
/// Logs the time the whole city took to load and this part's share of it.
/// </summary>
public static class TestDriveCityBuildings
{
    public const string Folder = "TestDrive/CityBuildings/";
    public const string WindowName = "Upper Floor Window";
    public const float DayWindowLit = 0.12f;
    private static readonly int DaylightId = Shader.PropertyToID("_TestDriveDaylight");
    private static readonly int WindowLitId = Shader.PropertyToID("_TestDriveWindowLit");

    private static Material window;
    private static Stopwatch cityClock;
    private static double ownMs;

    /// <summary>Scene window renderers given the room material at PreInstall (for the logs and checks).</summary>
    public static int WindowsRetargeted { get; private set; }
    /// <summary>Milliseconds from PreInstall to Installed (the whole city), and this package's part of it.</summary>
    public static double CityLoadMs { get; private set; }
    public static double OwnMs => ownMs;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void Register()
    {
        window = null;
        cityClock = null;
        ownMs = 0;
        WindowsRetargeted = 0;
        CityLoadMs = 0;
        TestDriveCity.PreInstall -= OnPreInstall;
        TestDriveCity.PreBatch -= OnPreBatch;
        TestDriveCity.Installed -= OnInstalled;
#if UNITY_EDITOR
        // Editor check runs only: AAC_P7_OFF=1 builds the city without this package, for before/after statistics.
        if (System.Environment.GetEnvironmentVariable("AAC_P7_OFF") == "1")
        {
            Debug.Log("[Test Drive] Buildings: off for this run (AAC_P7_OFF=1).");
            return;
        }
#endif
        TestDriveCity.PreInstall += OnPreInstall;
        TestDriveCity.PreBatch += OnPreBatch;
        TestDriveCity.Installed += OnInstalled;
    }

    /// <summary>The room-behind-the-glass material: the asset, else one made from the shader, else null.</summary>
    public static Material WindowMaterial()
    {
        if (window != null) return window;
        window = Resources.Load<Material>(Folder + "Window_Interior");
        if (window == null)
        {
            Shader shader = Shader.Find("Aurelle/Test Drive Window");
            if (shader == null) shader = Resources.Load<Shader>("TestDriveWindow");
            if (shader != null && shader.isSupported) window = new Material(shader) { name = "Window_Interior (runtime)" };
        }
        return window;
    }

    private static void OnPreInstall()
    {
        cityClock = Stopwatch.StartNew();
        var own = Stopwatch.StartNew();
        Shader.SetGlobalFloat(DaylightId, 1f);
        Shader.SetGlobalFloat(WindowLitId, DayWindowLit);
        Material m = WindowMaterial();
        if (m != null)
        {
            foreach (Renderer r in Object.FindObjectsByType<Renderer>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (r.gameObject.name != WindowName || r.sharedMaterials.Length > 1) continue;
                if (r.sharedMaterial == m) continue;
                r.sharedMaterial = m;
                WindowsRetargeted++;
            }
        }
        own.Stop();
        ownMs += own.Elapsed.TotalMilliseconds;
        Debug.Log("[Test Drive] Buildings: " + WindowsRetargeted + " scene windows given " + (m != null ? m.name : "no room material (missing)") + ".");
    }

    private static void OnPreBatch(Transform root)
    {
        var own = Stopwatch.StartNew();
        TestDriveKitFacades.Build(root);
        TestDriveFacadeKit.Decorate(root);
        TestDriveKitFacades.Audit();
        own.Stop();
        ownMs += own.Elapsed.TotalMilliseconds;
    }

    private static void OnInstalled(Transform root)
    {
        var own = Stopwatch.StartNew();
        TestDriveGrassTufts.Install(root);
        own.Stop();
        ownMs += own.Elapsed.TotalMilliseconds;
        CityLoadMs = cityClock != null ? cityClock.Elapsed.TotalMilliseconds : 0;
        double rest = CityLoadMs - ownMs;
        Debug.Log("[Test Drive] Buildings: city load " + CityLoadMs.ToString("0") + " ms, of which buildings " + ownMs.ToString("0") + " ms (facade kit "
                  + TestDriveFacadeKit.LastMs.ToString("0") + " ms, kit facades " + TestDriveKitFacades.LastMs.ToString("0") + " ms, grass " + TestDriveGrassTufts.LastMs.ToString("0") + " ms) = +"
                  + (rest > 1 ? (100.0 * ownMs / rest).ToString("0") : "?") + " % on the rest of the city.");
    }
}
