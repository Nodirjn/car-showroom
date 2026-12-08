using System.Collections.Generic;
using System.Reflection;
using TMPro;
using UnityEngine;

/// <summary>
/// The city, made bigger and more lived-in at load:
/// - New streets in the scene's own materials: Ocean Drive along a new beach (z = -118), the avenue and the south street
///   carried out to x = ±320, two outer north-south streets at x = ±320 and the x = ±96 streets run down to the sea.
/// - New blocks along them (about seventy on a PC, a third of that on the headset), each with a shop on the ground
///   floor: clothing, gun shops, cafés, markets, bakeries, bookshops, furniture, pharmacies, surf shops, offices.
/// - Every ground-floor shop window in the city, old and new, shows a real room behind the glass (interior mapping,
///   Resources/TestDriveShopWindow.shader with the shop atlases in Resources/TestDrive/Shops).
/// - A beach: sand sloping into an animated sea (Resources/TestDriveWater.shader) with surf, umbrellas, loungers,
///   lifeguard towers and people; gulls over the water and pigeons on the forecourt (<see cref="TestDriveBirds"/>).
/// - Litter bins, recycling bins and dumpsters along the sidewalks and beside the buildings.
/// - Lanterns and trees along the new streets, a traffic loop round the new streets, walkers on the promenade.
/// Also the registry other parts read: <see cref="Streets"/>, <see cref="Junctions"/> and <see cref="ShopDoors"/>.
/// </summary>
public static class TestDriveCity
{
    public struct Street
    {
        public bool eastWest;   // along x (true) or along z
        public float centre;    // z of an east-west street, x of a north-south one
        public float from, to;  // extent along the street
    }

    public struct ShopDoor
    {
        public Vector3 position; // on the sidewalk in front of the door
        public Vector3 inward;   // into the shop
        public string kind;
    }

    public static readonly List<Street> Streets = new List<Street>();
    public static readonly List<Vector2> Junctions = new List<Vector2>();
    public static readonly List<ShopDoor> ShopDoors = new List<ShopDoor>();

    /// <summary>A building with a shop on its ground floor, for <see cref="TestDriveShopInteriors"/> to open up.</summary>
    public sealed class ShopBuilding
    {
        public Transform root;
        public float width, depth, height;
        public string kind;
        public Renderer mass;
        public Collider massCollider;
        public Material wall;
        public readonly List<Renderer> panes = new List<Renderer>();
        public Transform door;
        public Renderer doorPull;
        public float doorX;
    }

    public static readonly List<ShopBuilding> Shops = new List<ShopBuilding>();

    // ------------------------------------------------------------------ the block registry (other city parts build on it)
    /// <summary>What a building is built as: rendered walls, the facade kit's apartment or brick modules, a glass office,
    /// a one- or two-storey pavilion, or a plain backdrop block (back rows, skyline, no shops and no window boxes).</summary>
    public enum Typology { Render, KitApartment, KitBrick, OfficeGlass, Pavilion, Backdrop }

    /// <summary>
    /// One building of the city. Its local frame: x across the front, y up, the street face at local z = +depth/2,
    /// 'Facade Mass' centred at (0, height/2, 0). exposedLeft / exposedRight: the side face at local -x / +x can be
    /// seen (a gap of 1 m or more, or a street corner); a party wall is not exposed. groundFloor and storey in metres.
    /// generated: built here (false for the scene's own buildings).
    /// </summary>
    public sealed class BlockInfo
    {
        public Transform root;
        public float width, depth, height;
        public int floors;
        public float groundFloor, storey;
        public string kind;
        public Typology typology;
        public int seed;
        public bool exposedLeft, exposedRight, generated;
    }

    /// <summary>Every building, scene and generated, filled before <see cref="PreBatch"/> is raised.</summary>
    public static readonly List<BlockInfo> Blocks = new List<BlockInfo>();
    /// <summary>The facade kit's module grid: bay width, storey height and ground-floor height of the kit typologies.</summary>
    public const float KitBay = 3.0f, KitStorey = 3.0f, KitGroundFloor = 4.2f;
    /// <summary>Milliseconds of the last <see cref="Install"/> (the whole city) and of its new blocks and skyline.</summary>
    public static double LastInstallMs { get; private set; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetRegistry()
    {
        Blocks.Clear();
        LastInstallMs = 0;
        ResetLayoutStatics();
        ResetBenchStatics();
    }

    private static int PositionSeed(Vector3 p)
    {
        unchecked
        {
            int h = Mathf.RoundToInt(p.x * 10f) * 73856093 ^ Mathf.RoundToInt(p.z * 10f) * 19349663 ^ 0x2C2;
            return h & 0x7fffffff;
        }
    }

    /// <summary>The scene's buildings (every 'Facade Mass' under 'Exterior Environment', its parent being the building)
    /// into <see cref="Blocks"/>.</summary>
    private static void RegisterSceneBlocks()
    {
        GameObject exterior = GameObject.Find("Exterior Environment");
        if (exterior == null) return;
        int count = 0;
        var seen = new HashSet<Transform>();
        foreach (Transform mass in exterior.GetComponentsInChildren<Transform>(true))
        {
            if (mass.name != "Facade Mass" || mass.parent == null) continue;
            Transform b = mass.parent;
            if (!seen.Add(b)) continue;
            Vector3 size = mass.localScale;
            int reveals = 0;
            foreach (Transform child in b) if (child.name == "Continuous Floor Reveal") reveals++;
            int floors = reveals > 0 ? reveals + 1 : Mathf.Max(1, Mathf.RoundToInt(size.y / 3.6f));
            Renderer r = mass.GetComponent<Renderer>();
            string material = r != null && r.sharedMaterial != null ? r.sharedMaterial.name : string.Empty;
            Typology typology = b.name.Contains("Office") ? Typology.OfficeGlass
                : material.Contains("Facade_Warm_Brick") || material.Contains("Facade_Graphite") ? Typology.KitBrick
                : Typology.KitApartment;
            Blocks.Add(new BlockInfo
            {
                root = b, width = size.x, height = size.y, depth = size.z, floors = floors,
                groundFloor = size.y / floors, storey = size.y / floors, kind = KindFor(b.name), typology = typology,
                seed = PositionSeed(b.position), exposedLeft = true, exposedRight = true, generated = false
            });
            count++;
        }
        Debug.Log("[Test Drive] Block registry: " + count + " scene buildings.");
    }

    // ------------------------------------------------------------------ hooks for the other city parts
    /// <summary>Raised in <see cref="Install"/> once the city root exists, before the scene's materials are looked up by
    /// name (so a handler can swap the scene's materials and the new streets and blocks pick them up).</summary>
    public static event System.Action PreInstall;
    /// <summary>Raised with the city root after everything is built and furnished, before it is static-batched.</summary>
    public static event System.Action<Transform> PreBatch;
    /// <summary>Raised with the city root at the very end of <see cref="Install"/>.</summary>
    public static event System.Action<Transform> Installed;
    /// <summary>When set (before <see cref="Install"/>, e.g. in <see cref="PreInstall"/>), the new buildings pick their
    /// facade from this palette instead of the scene's four finishes. The pick uses the same random draw either way,
    /// so the layout of the city does not change.</summary>
    public static Material[] FacadePalette;
    /// <summary>The Quest path (Low quality or Android): fewer blocks, cars and lights.</summary>
    public static bool IsQuest => installed ? quest : QualitySettings.GetQualityLevel() <= 1 || Application.platform == RuntimePlatform.Android;
    /// <summary>Every building made here, with its kind (shop or office kind, see Kinds).</summary>
    public static readonly Dictionary<Transform, string> BuildingKinds = new Dictionary<Transform, string>();

    private static void Raise(System.Delegate handlers, Transform arg)
    {
        if (handlers == null) return;
        foreach (System.Delegate h in handlers.GetInvocationList())
        {
            try
            {
                if (h is System.Action plain) plain();
                else if (h is System.Action<Transform> withRoot) withRoot(arg);
            }
            catch (System.Exception e) { Debug.LogException(e); }
        }
    }

    public const float OceanZ = -118f, OuterX = 320f, ShoreZ = -147f;
    /// <summary>The walkers' lines on a sidewalk, from the street's centre line; bins, trees and lanterns keep off them.</summary>
    public const float WalkInner = 11.6f, WalkOuter = 13.0f;
    private static readonly List<Vector3[]> walkLines = new List<Vector3[]>();
    private const float HalfRoad = 6.5f, SidewalkOffset = 11.8f;

    private static bool installed, quest;
    private static Material asphalt, curb, sidewalk, line, grass, sand, wallCream, wallBlue, wallWarm, wallGraphite, plinth, metal, glass, signFace, gold;
    private static readonly Dictionary<string, Material> shopMaterials = new Dictionary<string, Material>();
    private static Shader shopShader;
    private static TMP_FontAsset font;
    private static Transform root;

    private static readonly string[] Kinds = { "clothing", "guns", "cafe", "grocery", "bakery", "books", "furniture", "office", "pharmacy", "surf" };
    private static readonly Dictionary<string, string[]> SignNames = new Dictionary<string, string[]>
    {
        { "clothing", new[] { "URBAN THREADS", "LUXE FASHION", "DENIM & CO", "STREETWEAR" } },
        { "guns", new[] { "ARMS & AMMO", "LIBERTY GUNS", "SPORTSMAN ARMS" } },
        { "cafe", new[] { "OCEAN CAFE", "ESPRESSO BAR", "SEAFOOD GRILL", "DINER 66" } },
        { "grocery", new[] { "CORNER MARKET", "24/7 MART", "FRESH FOODS" } },
        { "bakery", new[] { "SUNRISE BAKERY", "DONUTS & COFFEE" } },
        { "books", new[] { "BOOKS & COMICS", "RECORD STORE" } },
        { "furniture", new[] { "HOME & LIVING", "DESIGN FURNITURE" } },
        { "office", new[] { "REAL ESTATE", "INSURANCE", "LAW OFFICE", "BANK" } },
        { "pharmacy", new[] { "CITY PHARMACY", "DRUGSTORE" } },
        { "surf", new[] { "SURF SHOP", "BEACH RENTALS", "SWIMWEAR" } },
    };

    public static void Install()
    {
        if (installed) return;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        installed = true;
        quest = QualitySettings.GetQualityLevel() <= 1 || Application.platform == RuntimePlatform.Android;
        if (GameObject.Find("Rolling City Ground") == null && GameObject.Find("East West Asphalt") == null) return; // no exterior in this scene
        root = new GameObject("City Expansion").transform;
        Raise(PreInstall, root);
        FindMaterials();
        RegisterExistingStreets();
        ShopWindowsInExistingBuildings();
        SceneSurfaces();

        RegisterSceneBlocks();
        BuildStreets();
        BuildGround();
        double blocksStart = clock.Elapsed.TotalMilliseconds;
        BuildBlocks();
        double blocksMs = clock.Elapsed.TotalMilliseconds - blocksStart;
        BuildBeach();
        SceneBenches();
        BuildParks();
        BuildLots();
        Physics.SyncTransforms();
        CollectWalkLines();
        double furnitureStart = clock.Elapsed.TotalMilliseconds;
        StreetFurniture();
        double furnitureMs = clock.Elapsed.TotalMilliseconds - furnitureStart;
        SceneRoadRuns();
        // Back rows, landmark towers, the skyline ring and the horizon (TestDriveSkyline), registered in Blocks.
        double skylineStart = clock.Elapsed.TotalMilliseconds;
        try { TestDriveSkyline.Build(root, quest); }
        catch (System.Exception e) { Debug.LogException(e); }
        double skylineMs = clock.Elapsed.TotalMilliseconds - skylineStart;
        Raise(PreBatch, root);
        Batch(root);
        // Sky and sun for the sea and the shop glass before the time of day takes over.
        Shader.SetGlobalColor("_TestDriveSkyTop", RenderSettings.ambientSkyColor.maxColorComponent > 0.05f ? RenderSettings.ambientSkyColor * 1.3f : new Color(0.45f, 0.6f, 0.8f));
        Shader.SetGlobalColor("_TestDriveSkyHorizon", RenderSettings.fogColor);
        if (RenderSettings.sun != null)
        {
            Shader.SetGlobalVector("_TestDriveSunDir", -RenderSettings.sun.transform.forward);
            Shader.SetGlobalColor("_TestDriveSunColor", RenderSettings.sun.color * RenderSettings.sun.intensity);
        }
        Shader.SetGlobalFloat("_TestDriveShopLight", 0.8f);
        TestDriveBirds.Install(root, quest);
        TestDriveShopInteriors.Install(root);
        // What a car can drive into, for the traffic's lanes and look-ahead (TestDriveLaneGuard).
        Physics.SyncTransforms();
        TestDriveLaneGuard.CollectSolids();
        Debug.Log("[Test Drive] City expansion: " + Streets.Count + " streets, " + ShopDoors.Count + " shop doors, " + TestDriveLaneGuard.SolidCount + " solids for the lane guard.");
        Raise(Installed, root);
        clock.Stop();
        LastInstallMs = clock.Elapsed.TotalMilliseconds;
        Debug.Log("[Test Drive] City load: " + LastInstallMs.ToString("0") + " ms in TestDriveCity.Install (new blocks " + blocksMs.ToString("0") +
                  " ms, skyline and backdrop " + skylineMs.ToString("0") + " ms, street furniture and lanterns " + furnitureMs.ToString("0") + " ms); " + Blocks.Count + " blocks in the registry.");
    }

    // ------------------------------------------------------------------ materials

    private static Material Find(string objectName, Color fallback)
    {
        GameObject go = GameObject.Find(objectName);
        Renderer r = go != null ? go.GetComponent<Renderer>() : null;
        if (r == null)
            foreach (Renderer any in Object.FindObjectsByType<Renderer>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                if (any.name == objectName) { r = any; break; }
        if (r != null && r.sharedMaterial != null) return r.sharedMaterial;
        return Lit(fallback, 0f, 0.4f);
    }

    private static Material Lit(Color colour, float metallic, float smoothness)
    {
        Shader s = Shader.Find("Universal Render Pipeline/Lit");
        var m = new Material(s) { name = "City " + ColorUtility.ToHtmlStringRGB(colour) };
        m.SetColor("_BaseColor", colour);
        m.SetFloat("_Metallic", metallic);
        m.SetFloat("_Smoothness", smoothness);
        return m;
    }

    private static void FindMaterials()
    {
        asphalt = Find("East West Asphalt", new Color(0.12f, 0.12f, 0.13f));
        curb = Find("Raised Granite Curb", new Color(0.7f, 0.68f, 0.63f));
        sidewalk = Find("Concrete Sidewalk", new Color(0.6f, 0.6f, 0.58f));
        line = Find("Broken Center Line", new Color(0.92f, 0.92f, 0.88f));
        grass = Find("Rolling City Ground", new Color(0.34f, 0.39f, 0.29f));
        metal = Find("Tapered Galvanized Pole", new Color(0.5f, 0.52f, 0.55f));
        glass = Find("Upper Floor Window", new Color(0.3f, 0.38f, 0.45f));
        signFace = Find("Storefront Header Band", new Color(0.08f, 0.08f, 0.09f));
        plinth = Find("Ground Floor Plinth", new Color(0.18f, 0.18f, 0.2f));
        gold = Find("Entrance Door Pull", new Color(0.8f, 0.65f, 0.35f));
        // The four facade finishes, from the buildings that wear them.
        wallCream = FacadeOf("Aurelle Quarter Market", new Color(0.82f, 0.78f, 0.7f));
        wallBlue = FacadeOf("NOVA Pharmacy", new Color(0.3f, 0.38f, 0.48f));
        wallWarm = FacadeOf("South Cafe", new Color(0.62f, 0.45f, 0.35f));
        wallGraphite = FacadeOf("North Offices", new Color(0.25f, 0.26f, 0.28f));
        sand = Lit(new Color(0.84f, 0.76f, 0.6f), 0f, 0.12f);
        shopShader = Resources.Load<Shader>("TestDriveShopWindow");
        font = TMP_Settings.defaultFontAsset;
        if (font == null) font = Resources.Load<TMP_FontAsset>("Fonts & Materials/LiberationSans SDF");
    }

    private static Material FacadeOf(string building, Color fallback)
    {
        GameObject b = GameObject.Find(building);
        if (b != null)
        {
            Transform mass = b.transform.Find("Facade Mass");
            if (mass != null && mass.GetComponent<Renderer>() != null) return mass.GetComponent<Renderer>().sharedMaterial;
        }
        return Lit(fallback, 0f, 0.3f);
    }

    private static Material ShopMaterial(string kind)
    {
        Material m;
        if (shopMaterials.TryGetValue(kind, out m)) return m;
        Texture2D atlas = Resources.Load<Texture2D>("TestDrive/Shops/shop_" + kind);
        if (shopShader == null || !shopShader.isSupported || atlas == null) m = glass;
        else
        {
            m = new Material(shopShader) { name = "Shop Window " + kind, mainTexture = atlas };
            m.SetFloat("_Depth", kind == "guns" || kind == "grocery" ? 5f : 4f);
        }
        shopMaterials[kind] = m;
        return m;
    }

    // ------------------------------------------------------------------ shops in the existing buildings

    private static string KindFor(string buildingName)
    {
        string n = buildingName.ToLowerInvariant();
        if (n.Contains("market street")) return "surf";
        if (n.Contains("market")) return "grocery";
        if (n.Contains("pharmacy") || n.Contains("clinic") || n.Contains("courtyard")) return "pharmacy";
        if (n.Contains("cafe")) return "cafe";
        if (n.Contains("bakery") || n.Contains("storefront")) return "bakery";
        if (n.Contains("retail")) return "books";
        if (n.Contains("showroom block")) return "furniture";
        if (n.Contains("office") || n.Contains("hotel")) return n.Contains("hotel") ? "cafe" : "office";
        if (n.Contains("south apartments")) return "guns";
        if (n.Contains("east apartments")) return "cafe";
        return "clothing";
    }

    private static void ShopWindowsInExistingBuildings()
    {
        var done = new HashSet<Transform>();
        foreach (Renderer r in Object.FindObjectsByType<Renderer>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (r.name != "Storefront Reflective Glazing" || r.transform.parent == null) continue;
            Transform building = r.transform.parent;
            string kind = KindFor(building.name);
            // A fresh pane in the same place: the scene's own pane is static-batched (its mesh merged into world
            // space), which the room-behind-the-glass shader cannot work with.
            GameObject pane = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Object.Destroy(pane.GetComponent<Collider>());
            pane.name = "Shop Window";
            pane.transform.SetParent(building, true);
            pane.transform.SetPositionAndRotation(r.transform.position, r.transform.rotation);
            Vector3 lossy = r.transform.lossyScale, parentScale = building.lossyScale;
            pane.transform.localScale = new Vector3(lossy.x / Mathf.Max(1e-4f, parentScale.x), lossy.y / Mathf.Max(1e-4f, parentScale.y), lossy.z / Mathf.Max(1e-4f, parentScale.z));
            Renderer paneRenderer = pane.GetComponent<Renderer>();
            paneRenderer.sharedMaterial = ShopMaterial(kind);
            paneRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.enabled = false;
            ShopBuilding shop = Shops.Find(x => x.root == building);
            if (shop == null)
            {
                Transform massT = building.Find("Facade Mass");
                if (massT != null)
                {
                    shop = new ShopBuilding { root = building, kind = kind, mass = massT.GetComponent<Renderer>(), massCollider = massT.GetComponent<Collider>() };
                    shop.width = massT.localScale.x; shop.height = massT.localScale.y; shop.depth = massT.localScale.z;
                    shop.wall = shop.mass != null ? shop.mass.sharedMaterial : wallCream;
                    Transform pull = building.Find("Entrance Door Pull");
                    if (pull != null) shop.doorPull = pull.GetComponent<Renderer>();
                    Transform oldDoor = building.Find("Shop Entrance Glass");
                    if (oldDoor != null)
                    {
                        // Its own door (the scene's is static-batched and could not slide open).
                        GameObject door = GameObject.CreatePrimitive(PrimitiveType.Cube);
                        Object.Destroy(door.GetComponent<Collider>());
                        door.name = "Shop Door";
                        door.transform.SetParent(building, false);
                        door.transform.localPosition = oldDoor.localPosition;
                        door.transform.localRotation = oldDoor.localRotation;
                        door.transform.localScale = oldDoor.localScale;
                        door.GetComponent<Renderer>().sharedMaterial = ShopMaterial(kind);
                        if (oldDoor.GetComponent<Renderer>() != null) oldDoor.GetComponent<Renderer>().enabled = false;
                        shop.door = door.transform;
                        shop.doorX = oldDoor.localPosition.x;
                    }
                    Shops.Add(shop);
                }
            }
            if (shop != null) shop.panes.Add(paneRenderer);
            if (done.Add(building))
            {
                Transform door = building.Find("Shop Entrance Glass");
                Vector3 p = door != null ? door.position : building.TransformPoint(new Vector3(0f, 1.4f, 9f));
                ShopDoors.Add(new ShopDoor { position = new Vector3(p.x, 0f, p.z) + building.forward * 1.3f, inward = -building.forward, kind = kind });
                // East Apartments' ground floor is a cafe (KindFor): its fascia names the cafe, not the flats.
                if (kind == "cafe" && building.name == "East Apartments") RenameSign(building, "PARKSIDE CAFE");
            }
        }
    }

    /// <summary>The building's own fascia (its 'Sign Text - ...' TextMesh children) reads <paramref name="text"/>.</summary>
    private static void RenameSign(Transform building, string text)
    {
        foreach (Transform child in building)
        {
            if (!child.name.StartsWith("Sign Text - ", System.StringComparison.Ordinal)) continue;
            TextMesh sign = child.GetComponent<TextMesh>();
            if (sign == null) continue;
            sign.text = text;
            child.name = "Sign Text - " + text;
        }
    }

    // ------------------------------------------------------------------ streets

    private static void RegisterExistingStreets()
    {
        foreach (float z in new[] { -47f, 60f, 118f }) Streets.Add(new Street { eastWest = true, centre = z, from = -140f, to = 140f });
        foreach (float x in new[] { -96f, 96f }) Streets.Add(new Street { eastWest = false, centre = x, from = -60f, to = 131f });
        foreach (float x in new[] { -96f, 96f })
            foreach (float z in new[] { -47f, 60f, 118f }) Junctions.Add(new Vector2(x, z));
        Junctions.Add(new Vector2(1f, 60f));   // the dealership crossing
        Junctions.Add(new Vector2(-50f, 60f)); // the parking driveway
    }

    private static void BuildStreets()
    {
        var group = Group("New Streets");
        // The scene's buildings as they stand, so no new street runs through one (TestDriveLaneGuard).
        Physics.SyncTransforms();
        TestDriveLaneGuard.CollectSolids();
        float[] none = new float[0];
        // The x = -96 street runs on down to the sea. The x = 96 one does not: South Apartments stand across its line.
        bool westToSea = CarriagewayClear(false, -96f, OceanZ, -60f);
        // Ocean Drive, the avenue and the south street carried out to the outer streets. Each side of a street has its
        // own crossings (the sidewalk stops only where a street meets that side).
        EastWest(group, OceanZ, -OuterX - HalfRoad, OuterX + HalfRoad, westToSea ? new[] { -OuterX, -96f, OuterX } : new[] { -OuterX, OuterX }, none);
        EastWest(group, 60f, 140f, OuterX + HalfRoad, none, new[] { OuterX });
        EastWest(group, 60f, -OuterX - HalfRoad, -140f, none, new[] { -OuterX });
        EastWest(group, -47f, 140f, OuterX + HalfRoad, new[] { OuterX }, new[] { OuterX });
        EastWest(group, -47f, -OuterX - HalfRoad, -140f, new[] { -OuterX }, new[] { -OuterX });
        NorthSouth(group, OuterX, OceanZ - HalfRoad, 60f + HalfRoad, new[] { OceanZ, -47f, 60f }, none);
        NorthSouth(group, -OuterX, OceanZ - HalfRoad, 60f + HalfRoad, none, new[] { OceanZ, -47f, 60f });
        if (westToSea) NorthSouth(group, -96f, OceanZ, -60f, new[] { OceanZ }, new[] { OceanZ });
        foreach (float x in westToSea ? new[] { -OuterX, -96f, OuterX } : new[] { -OuterX, OuterX }) Junctions.Add(new Vector2(x, OceanZ));
        foreach (float x in new[] { -OuterX, OuterX }) { Junctions.Add(new Vector2(x, -47f)); Junctions.Add(new Vector2(x, 60f)); }
    }

    /// <summary>No solid (a building, a wall) on the carriageway: 6.3 m either side of the centre line, 0.3-1.9 m up.</summary>
    private static bool CarriagewayClear(bool eastWest, float centre, float from, float to)
    {
        if (to < from) { float t = from; from = to; to = t; }
        float mid = (from + to) * 0.5f, half = (to - from) * 0.5f;
        Vector3 c = eastWest ? new Vector3(mid, 1.1f, centre) : new Vector3(centre, 1.1f, mid);
        Vector3 extents = eastWest ? new Vector3(half, 0.8f, 6.3f) : new Vector3(6.3f, 0.8f, half);
        foreach (Collider hit in Physics.OverlapBox(c, extents, Quaternion.identity, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
        {
            if (!TestDriveLaneGuard.Contains(hit)) continue;
            Debug.LogWarning("[Test Drive] Street " + (eastWest ? "z = " : "x = ") + centre + " from " + from + " to " + to +
                             " not built: its carriageway runs into " + TestDriveLaneGuard.Describe(hit) + ".");
            return false;
        }
        return true;
    }

    private static bool EastWest(Transform parent, float z, float x0, float x1, float[] north, float[] south)
    {
        if (!CarriagewayClear(true, z, x0, x1)) return false;
        Streets.Add(new Street { eastWest = true, centre = z, from = x0, to = x1 });
        float[] crossings = Union(north, south);
        Slab(parent, "East West Asphalt", true, z, x0, x1, -0.018f, 0.09f, 13f, asphalt, true);
        for (int side = -1; side <= 1; side += 2)
        {
            float[] gaps = side > 0 ? north : south;
            foreach (Vector2 run in Runs(x0, x1, gaps, 6.8f))
                Slab(parent, "Raised Granite Curb", true, z + side * 6.65f, run.x, run.y, 0.035f, 0.22f, 0.3f, curb, false);
            foreach (Vector2 run in Runs(x0, x1, gaps, 13.8f))
                Slab(parent, "Concrete Sidewalk", true, z + side * SidewalkOffset, run.x, run.y, 0.015f, 0.08f, 4f, sidewalk, true);
        }
        // Markings 4 mm proud of the asphalt (top 0.027).
        for (float x = x0 + 4f; x < x1 - 4f; x += 7.5f)
        {
            if (Near(x, crossings, 8.6f)) continue;
            Box(parent, "Broken Center Line", new Vector3(x, MarkY, z), new Vector3(4.2f, MarkH, 0.13f), line, false);
            Box(parent, "Lane Dash", new Vector3(x, MarkY, z - 3.7f), new Vector3(2.7f, MarkH, 0.1f), line, false);
            Box(parent, "Lane Dash", new Vector3(x, MarkY, z + 3.7f), new Vector3(2.7f, MarkH, 0.1f), line, false);
        }
        return true;
    }

    private static bool NorthSouth(Transform parent, float x, float z0, float z1, float[] west, float[] east)
    {
        if (z1 < z0) { float t = z0; z0 = z1; z1 = t; }
        if (!CarriagewayClear(false, x, z0, z1)) return false;
        Streets.Add(new Street { eastWest = false, centre = x, from = z0, to = z1 });
        float[] crossings = Union(west, east);
        // The asphalt runs between the crossings, which keep the east-west asphalt, so the two never lie one on the other.
        foreach (Vector2 run in Runs(z0, z1, crossings, HalfRoad))
            Slab(parent, "North South Asphalt", false, x, run.x, run.y, -0.018f, 0.09f, 13f, asphalt, true);
        for (int side = -1; side <= 1; side += 2)
        {
            float[] gaps = side < 0 ? west : east;
            foreach (Vector2 run in Runs(z0, z1, gaps, 6.8f))
                Slab(parent, "Raised Granite Curb", false, x + side * 6.65f, run.x, run.y, 0.035f, 0.22f, 0.3f, curb, false);
            // To the cross street's curb line, so the sidewalk fills the corner square.
            foreach (Vector2 run in Runs(z0, z1, gaps, 6.8f))
                Slab(parent, "Concrete Sidewalk", false, x + side * SidewalkOffset, run.x, run.y, 0.015f, 0.08f, 4f, sidewalk, true);
        }
        for (float z = z0 + 4f; z < z1 - 4f; z += 7.5f)
        {
            if (Near(z, crossings, 8.6f)) continue;
            Box(parent, "Broken Center Line", new Vector3(x, MarkY, z), new Vector3(0.13f, MarkH, 4.2f), line, false);
        }
        return true;
    }

    private const float MarkY = 0.029f, MarkH = 0.004f;

    /// <summary>
    /// Every slab of a street (asphalt, curb, sidewalk) in pieces of at most <see cref="SlabLength"/> along it: the Quest's
    /// forward renderer lights each object with at most four lights, and a 650 m slab would get four lanterns along its
    /// whole length. One collider keeps the whole length (no seams for the wheels or the walkers).
    /// </summary>
    private static void Slab(Transform parent, string name, bool alongX, float lateral, float a, float b, float y, float height, float width, Material m, bool collider)
    {
        if (b < a) { float t = a; a = b; b = t; }
        float length = b - a;
        if (length < 0.01f) return;
        if (collider)
        {
            var c = new GameObject(name);
            c.transform.SetParent(parent, false);
            c.transform.localPosition = alongX ? new Vector3((a + b) * 0.5f, y, lateral) : new Vector3(lateral, y, (a + b) * 0.5f);
            c.transform.localScale = alongX ? new Vector3(length, height, width) : new Vector3(width, height, length);
            c.AddComponent<BoxCollider>();
            c.isStatic = true;
        }
        int pieces = Mathf.Max(1, Mathf.CeilToInt(length / SlabLength - 1e-3f));
        float step = length / pieces;
        for (int i = 0; i < pieces; i++)
        {
            float mid = a + step * (i + 0.5f);
            Vector3 p = alongX ? new Vector3(mid, y, lateral) : new Vector3(lateral, y, mid);
            Vector3 size = alongX ? new Vector3(step, height, width) : new Vector3(width, height, step);
            Box(parent, name, p, size, m, false);
        }
    }

    private const float SlabLength = 26f;   // the lantern spacing (StreetFurniture)

    private static float[] Union(float[] a, float[] b)
    {
        var list = new List<float>(a);
        foreach (float v in b) if (!list.Contains(v)) list.Add(v);
        return list.ToArray();
    }

    // ------------------------------------------------------------------ the scene's own street surfaces

    /// <summary>
    /// The scene's street surfaces that lay one on another at the same height (two materials fighting for the same
    /// pixels: a jagged patch that changes as the view moves), or carried a stray piece, put right at load. The scene's
    /// renderers are static-batched, so a changed slab is hidden and drawn again under 'Scene Surface Fixes'; its
    /// collider stays unless said. Each fix acts only where its fault is found, so a scene rebuilt without the faults
    /// (ExteriorEnvironmentBuilder) passes through untouched.
    /// - The dealership crossing's south 'Accessible Ramp' (sidewalk concrete) lay on the forecourt's 'Arrival Plaza
    ///   Paved Apron' (limestone pavers) with both tops at 0.025 m: drawn again from the sidewalk's edge to the kerb
    ///   line, 15 mm proud of the apron, with its own collider at that height.
    /// - The 'Tactile Paving Warning Band', a 9.2 x 0.75 m slab of the dealership's champagne metal lying half on the
    ///   sidewalk (0.5 mm under its top) and half on the ramp, read as a loose brown plank: it goes, and a tactile strip
    ///   in the kerb concrete lies along the ramp's kerb edge, 6 mm proud of it.
    /// - The apron ran 0.1 m under the avenue's asphalt, 2 mm below its top: drawn again to the road's edge.
    /// - The forecourt's painted 'Entry Paver Joint's crossed the 'Warm Stone Entry Walk' 1.5 mm above it: drawn either
    ///   side of the walk.
    /// - The avenue's cycle track lay 0.5 mm over the zebra stripes of the dealership crossing and of the crossings at
    ///   x = +-96: the green stops at each crossing, across the carriageway it crosses (the stripes lie on the asphalt,
    ///   as painted). The tracks keep their colliders.
    /// - The cycle track connectors over the avenue lay on the north track (one material, one top): they stop at the
    ///   long tracks. Lane markings 2-3 mm under the green (at the connectors, and where the north track crosses the
    ///   x = +-96 streets) stop at it.
    /// - Cycle arrows whose spot is no longer on the green (under a sidewalk, or on a crossing) go, and so do drain
    ///   grates sunk 3 mm into a sidewalk or floating 8 cm over the verge (TestDriveSurfaceFx lays gully grates at the
    ///   kerbs).
    /// </summary>
    private static void SceneSurfaces()
    {
        GameObject exterior = GameObject.Find("Exterior Environment");
        if (exterior == null) return;
        // Every flat box of the scene by name, with its bounds as it stands (a hidden one keeps them here).
        var byName = new Dictionary<string, List<MeshRenderer>>();
        var box = new Dictionary<MeshRenderer, Bounds>();
        foreach (MeshRenderer r in exterior.GetComponentsInChildren<MeshRenderer>(false))
        {
            if (!r.enabled || !FlatSceneBox(r)) continue;
            if (!byName.TryGetValue(r.name, out List<MeshRenderer> list)) byName[r.name] = list = new List<MeshRenderer>();
            list.Add(r);
            box[r] = r.bounds;
        }
        var none = new List<MeshRenderer>();
        List<MeshRenderer> Named(string n) => byName.TryGetValue(n, out List<MeshRenderer> l) ? l : none;
        Transform group = null;
        Transform Fixes() => group != null ? group : group = Group("Scene Surface Fixes");
        int redrawn = 0, hidden = 0;
        var log = new System.Text.StringBuilder();

        // The ramp on the apron, and the stray band.
        foreach (MeshRenderer ramp in Named("Accessible Ramp"))
        {
            Bounds rb = box[ramp];
            float apronTop = float.NaN;
            foreach (MeshRenderer a in Named("Arrival Plaza Paved Apron")) if (Coplanar(rb, box[a])) apronTop = box[a].max.y;
            if (float.IsNaN(apronTop)) continue;
            // The kerb line it drops to: the near edge of an east-west carriageway (inward: from the kerb into the ramp).
            float kerb = float.NaN, inward = 0f;
            foreach (Street s in Streets)
                if (s.eastWest && rb.center.x > s.from && rb.center.x < s.to)
                    foreach (int side in new[] { -1, 1 })
                    {
                        float edge = s.centre + side * HalfRoad;
                        if (Mathf.Abs((side < 0 ? rb.max.z : rb.min.z) - edge) < 0.3f) { kerb = edge; inward = side; }
                    }
            float z0 = rb.min.z, z1 = rb.max.z;
            if (!float.IsNaN(kerb))
            {
                // From the kerb out to the sidewalk behind it when that is within 0.6 m (the band lay over the strip
                // between them).
                float far = inward < 0f ? rb.min.z : rb.max.z;
                foreach (MeshRenderer walk in Named("Concrete Sidewalk"))
                {
                    Bounds w = box[walk];
                    if (w.max.x < rb.min.x || w.min.x > rb.max.x) continue;
                    float edge = inward < 0f ? w.max.z : w.min.z;
                    if (Mathf.Abs(edge - far) < 0.6f) far = edge;
                }
                z0 = Mathf.Min(kerb, far);
                z1 = Mathf.Max(kerb, far);
            }
            float top = apronTop + 0.015f;
            Redraw(ramp, new List<Rect> { Rect.MinMaxRect(rb.min.x, z0, rb.max.x, z1) }, apronTop - 0.02f, top, true, Fixes());
            redrawn++;
            log.Append(" ramp at (").Append(rb.center.x.ToString("0.0")).Append(", ").Append(rb.center.z.ToString("0.0")).Append(") z ")
               .Append(z0.ToString("0.00")).Append("..").Append(z1.ToString("0.00")).Append(" top ").Append(top.ToString("0.000"));
            if (float.IsNaN(kerb)) continue;
            // A tactile strip along the kerb edge: 0.6 m deep, 0.15 m in from the ramp's sides, 6 mm proud.
            float back = kerb + inward * 0.6f;
            Box(Fixes(), "Tactile Paving Warning Band", new Vector3(rb.center.x, top + 0.001f, (kerb + back) * 0.5f), new Vector3(rb.size.x - 0.3f, 0.01f, 0.6f), curb, false);
        }
        foreach (MeshRenderer band in Named("Tactile Paving Warning Band"))
        {
            string m = band.sharedMaterial != null ? band.sharedMaterial.name : string.Empty;
            if (!m.Contains("Metal") && !m.Contains("Champagne") && !m.Contains("Gold") && !m.Contains("Brass")) continue;
            band.enabled = false;
            hidden++;
            log.Append(" band of ").Append(m);
        }

        // The apron under the asphalt: back to the road's edge.
        foreach (MeshRenderer apron in Named("Arrival Plaza Paved Apron"))
        {
            Bounds ab = box[apron];
            Rect plan = Plan(ab);
            bool cut = false;
            foreach (string road in new[] { "East West Asphalt", "North South Asphalt" })
                foreach (MeshRenderer r in Named(road))
                {
                    if (!Coplanar(ab, box[r])) continue;
                    Rect rp = Plan(box[r]);
                    if (rp.yMin > plan.center.y) plan.yMax = Mathf.Min(plan.yMax, rp.yMin);
                    else if (rp.yMax < plan.center.y) plan.yMin = Mathf.Max(plan.yMin, rp.yMax);
                    else if (rp.xMin > plan.center.x) plan.xMax = Mathf.Min(plan.xMax, rp.xMin);
                    else plan.xMin = Mathf.Max(plan.xMin, rp.xMax);
                    cut = true;
                }
            if (!cut) continue;
            Redraw(apron, new List<Rect> { plan }, ab.min.y, ab.max.y, false, Fixes());
            redrawn++;
            log.Append(" apron to z ").Append(plan.yMax.ToString("0.00"));
        }

        // Painted joints over the entry walk.
        foreach (MeshRenderer walk in Named("Warm Stone Entry Walk"))
            foreach (MeshRenderer joint in Named("Entry Paver Joint"))
            {
                if (!joint.enabled || !Coplanar(box[joint], box[walk])) continue;
                Bounds jb = box[joint];
                Redraw(joint, Subtract(Plan(jb), new List<Rect> { Plan(box[walk]) }), jb.min.y, jb.max.y, false, Fixes());
                redrawn++;
            }

        // The cycle tracks: stopped at the zebra crossings on them, the connectors at the long tracks.
        var tracks = new List<MeshRenderer>();
        foreach (string n in new[] { "Cycle Track Along Avenue", "North Side Cycle Track", "West Cycle Track Connector", "East Cycle Track Connector" })
            tracks.AddRange(Named(n));
        var crossings = new List<Rect>();
        var green = new List<(Rect plan, float top)>();
        foreach (MeshRenderer track in tracks)
        {
            Bounds tb = box[track];
            Rect plan = Plan(tb);
            bool alongX = plan.width >= plan.height;
            var cuts = new List<Rect>();
            foreach (MeshRenderer stripe in Named("Raised Zebra Crossing Stripe"))
            {
                if (!Coplanar(tb, box[stripe])) continue;
                Rect s = Plan(box[stripe]);
                Rect c = alongX ? Rect.MinMaxRect(s.xMin - 0.15f, plan.yMin, s.xMax + 0.15f, plan.yMax) : Rect.MinMaxRect(plan.xMin, s.yMin - 0.15f, plan.xMax, s.yMax + 0.15f);
                int k = cuts.FindIndex(o => alongX ? o.xMin - 1f < c.xMax && c.xMin < o.xMax + 1f : o.yMin - 1f < c.yMax && c.yMin < o.yMax + 1f);
                if (k < 0) cuts.Add(c);
                else cuts[k] = Rect.MinMaxRect(Mathf.Min(cuts[k].xMin, c.xMin), Mathf.Min(cuts[k].yMin, c.yMin), Mathf.Max(cuts[k].xMax, c.xMax), Mathf.Max(cuts[k].yMax, c.yMax));
            }
            // A cut at a junction takes the whole carriageway the track crosses there.
            for (int k = 0; k < cuts.Count; k++)
                foreach (Street s in Streets)
                {
                    if (s.eastWest == alongX) continue;
                    Rect c = cuts[k];
                    if (Mathf.Abs((alongX ? c.center.x : c.center.y) - s.centre) > HalfRoad + 1f) continue;
                    cuts[k] = alongX ? Rect.MinMaxRect(Mathf.Min(c.xMin, s.centre - HalfRoad), c.yMin, Mathf.Max(c.xMax, s.centre + HalfRoad), c.yMax)
                                     : Rect.MinMaxRect(c.xMin, Mathf.Min(c.yMin, s.centre - HalfRoad), c.xMax, Mathf.Max(c.yMax, s.centre + HalfRoad));
                }
            crossings.AddRange(cuts);
            var all = new List<Rect>(cuts);
            if (track.name.Contains("Connector"))
                foreach (MeshRenderer other in tracks)
                    if (other != track && !other.name.Contains("Connector") && Plan(box[other]).Overlaps(plan)) all.Add(Plan(box[other]));
            if (all.Count == 0) { green.Add((plan, tb.max.y)); continue; }
            List<Rect> parts = Subtract(plan, all);
            Redraw(track, parts, tb.min.y, tb.max.y, false, Fixes());
            foreach (Rect p in parts) green.Add((p, tb.max.y));
            redrawn++;
            log.Append(' ').Append(track.name).Append(" in ").Append(parts.Count).Append(" pieces");
        }

        // Lane markings under the green, within 6 mm of its top: they stop at it.
        foreach (string n in new[] { "Lane Dash", "Broken Center Line", "Approach Stop Line" })
            foreach (MeshRenderer mark in Named(n))
            {
                Bounds mb = box[mark];
                Rect mp = Plan(mb);
                var cuts = new List<Rect>();
                foreach ((Rect plan, float top) g in green)
                    if (g.plan.Overlaps(mp) && mb.max.y < g.top + SameLevel && mb.max.y > g.top - 0.006f) cuts.Add(g.plan);
                if (cuts.Count == 0) continue;
                Redraw(mark, Subtract(mp, cuts), mb.min.y, mb.max.y, false, Fixes());
                redrawn++;
            }

        // Arrows off the green: on a crossing, or under a sidewalk.
        int arrows = 0;
        foreach (Transform arrow in exterior.GetComponentsInChildren<Transform>(false))
        {
            if (arrow.name != "Directional Road Arrow") continue;
            Vector2 p = new Vector2(arrow.position.x, arrow.position.z);
            bool lost = crossings.Exists(c => c.Contains(p));
            if (!lost)
                foreach (MeshRenderer walk in Named("Concrete Sidewalk"))
                    if (walk.enabled && Plan(box[walk]).Contains(p) && box[walk].max.y > arrow.position.y - 0.01f) { lost = true; break; }
            if (!lost) continue;
            arrows++;
            foreach (Renderer r in arrow.GetComponentsInChildren<Renderer>())
                if (r.enabled) { r.enabled = false; hidden++; }
        }
        if (arrows > 0) log.Append(' ').Append(arrows).Append(" arrows off the green");

        // Drain grates sunk in a sidewalk or floating over the ground.
        Physics.SyncTransforms();
        foreach (MeshRenderer grate in Named("Stormwater Drain Grate"))
        {
            Bounds gb = box[grate];
            float under = float.NegativeInfinity;
            foreach (RaycastHit hit in Physics.RaycastAll(new Vector3(gb.center.x, 2f, gb.center.z), Vector3.down, 4f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            {
                string n = hit.collider.name;
                if (n.Contains("Sidewalk") || n.Contains("Ground") || n.Contains("Asphalt") || n.Contains("Plaza") || n.Contains("Curb") || n.Contains("Ramp") || n.Contains("Cycle"))
                    under = Mathf.Max(under, hit.point.y);
            }
            if (float.IsNegativeInfinity(under) || (under <= gb.max.y - SameLevel && under >= gb.min.y - 0.02f)) continue;
            grate.enabled = false;
            hidden++;
            log.Append(" grate at (").Append(gb.center.x.ToString("0")).Append(", ").Append(gb.center.z.ToString("0")).Append(')');
        }
        if (redrawn + hidden > 0)
            Debug.Log("[Test Drive] Scene surfaces: " + redrawn + " slabs drawn again, " + hidden + " renderers hidden:" + log + ".");
    }

    private const float SameLevel = 0.003f;

    private static Rect Plan(Bounds b) => Rect.MinMaxRect(b.min.x, b.min.z, b.max.x, b.max.z);

    /// <summary>Tops less than 3 mm apart and plans that overlap (not only touch).</summary>
    private static bool Coplanar(Bounds a, Bounds b) => Mathf.Abs(a.max.y - b.max.y) < SameLevel && Plan(a).Overlaps(Plan(b));

    /// <summary>A box of the scene turned only about the vertical, by a multiple of 90 degrees, under 0.4 m tall: its
    /// world bounds are the box.</summary>
    private static bool FlatSceneBox(MeshRenderer r)
    {
        Transform t = r.transform;
        Vector3 e = t.rotation.eulerAngles;
        if (Mathf.Abs(Mathf.DeltaAngle(e.x, 0f)) > 0.01f || Mathf.Abs(Mathf.DeltaAngle(e.z, 0f)) > 0.01f) return false;
        float yaw = Mathf.Repeat(e.y + 0.05f, 90f);
        if (yaw > 0.1f) return false;
        bool quarter = Mathf.Abs(Mathf.DeltaAngle(e.y, 90f)) < 0.1f || Mathf.Abs(Mathf.DeltaAngle(e.y, 270f)) < 0.1f;
        Vector3 s = t.lossyScale, b = r.bounds.size;
        float sx = Mathf.Abs(quarter ? s.z : s.x), sz = Mathf.Abs(quarter ? s.x : s.z);
        return b.y < 0.4f && Mathf.Abs(b.x - sx) < 0.005f && Mathf.Abs(b.y - Mathf.Abs(s.y)) < 0.005f && Mathf.Abs(b.z - sz) < 0.005f;
    }

    /// <summary>The parts of a plan outside every hole (up to four per hole).</summary>
    private static List<Rect> Subtract(Rect a, List<Rect> holes)
    {
        var parts = new List<Rect> { a };
        foreach (Rect h in holes)
        {
            var next = new List<Rect>();
            foreach (Rect p in parts)
            {
                if (!p.Overlaps(h)) { next.Add(p); continue; }
                float x0 = Mathf.Max(p.xMin, h.xMin), x1 = Mathf.Min(p.xMax, h.xMax);
                if (h.xMin > p.xMin) next.Add(Rect.MinMaxRect(p.xMin, p.yMin, h.xMin, p.yMax));
                if (h.xMax < p.xMax) next.Add(Rect.MinMaxRect(h.xMax, p.yMin, p.xMax, p.yMax));
                if (h.yMin > p.yMin) next.Add(Rect.MinMaxRect(x0, p.yMin, x1, h.yMin));
                if (h.yMax < p.yMax) next.Add(Rect.MinMaxRect(x0, h.yMax, x1, p.yMax));
            }
            parts = next;
        }
        parts.RemoveAll(p => p.width < 0.02f || p.height < 0.02f);
        return parts;
    }

    /// <summary>A scene slab hidden and drawn again as <paramref name="parts"/> (same name and material, the given
    /// heights) under <paramref name="group"/>; with colliders when <paramref name="collider"/> (the scene's own
    /// collider is then switched off).</summary>
    private static void Redraw(MeshRenderer r, List<Rect> parts, float bottom, float top, bool collider, Transform group)
    {
        r.enabled = false;
        if (collider) foreach (Collider c in r.GetComponents<Collider>()) c.enabled = false;
        foreach (Rect p in parts)
            Box(group, r.name, new Vector3(p.center.x, (bottom + top) * 0.5f, p.center.y), new Vector3(p.width, top - bottom, p.height), r.sharedMaterial, collider);
    }

    /// <summary>
    /// The scene's own road slabs: its north-south asphalt lay across the east-west asphalt at the same height (six
    /// coplanar squares at the old junctions), so it is drawn again in runs between the crossings and the long slab only
    /// keeps its collider. On the Quest every scene slab is drawn in pieces of at most 26 m (four lights per object).
    /// The pieces are renderers only, under 'Quest Road Segments' (Quest) or 'Scene Road Runs' (desktop).
    /// </summary>
    private static void SceneRoadRuns()
    {
        Transform group = null;
        int made = 0, hidden = 0;
        foreach (MeshRenderer r in Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            bool northSouth = r.name == "North South Asphalt", eastWest = r.name == "East West Asphalt";
            if (!northSouth && !eastWest || !r.enabled || r.transform.IsChildOf(root)) continue;
            if (eastWest && !quest) continue;
            Transform t = r.transform;
            Vector3 p = t.position, s = t.lossyScale;
            if (Mathf.Abs(t.eulerAngles.y) > 0.5f && Mathf.Abs(t.eulerAngles.y - 360f) > 0.5f) continue;   // only axis-aligned slabs
            if (group == null) group = Group(quest ? "Quest Road Segments" : "Scene Road Runs");
            var runs = new List<Vector2>();
            if (northSouth)
            {
                var crossings = new List<float>();
                foreach (Street st in Streets)
                    if (st.eastWest && p.x >= st.from && p.x <= st.to) crossings.Add(st.centre);
                runs = Runs(p.z - s.z * 0.5f, p.z + s.z * 0.5f, crossings.ToArray(), HalfRoad);
            }
            else runs.Add(new Vector2(p.x - s.x * 0.5f, p.x + s.x * 0.5f));
            foreach (Vector2 run in runs)
            {
                float length = run.y - run.x;
                int pieces = quest ? Mathf.Max(1, Mathf.CeilToInt(length / SlabLength - 1e-3f)) : 1;
                float step = length / pieces;
                for (int i = 0; i < pieces; i++)
                {
                    float mid = run.x + step * (i + 0.5f);
                    if (northSouth)
                        Box(group, r.name, new Vector3(p.x, p.y, mid), new Vector3(s.x, s.y, step), r.sharedMaterial, false);
                    else Box(group, r.name, new Vector3(mid, p.y, p.z), new Vector3(step, s.y, s.z), r.sharedMaterial, false);
                    made++;
                }
            }
            r.enabled = false;
            hidden++;
        }
        if (hidden > 0) Debug.Log("[Test Drive] Scene road slabs: " + hidden + " redrawn as " + made + " pieces (" + (quest ? "Quest, 26 m" : "between the crossings") + ").");
    }

    private static List<Vector2> Runs(float a, float b, float[] gaps, float halfGap)
    {
        var cuts = new List<Vector2>();
        foreach (float g in gaps) cuts.Add(new Vector2(g - halfGap, g + halfGap));
        cuts.Sort((p, q) => p.x.CompareTo(q.x));
        var runs = new List<Vector2>();
        float start = a;
        foreach (Vector2 c in cuts)
        {
            if (c.y <= start || c.x >= b) continue;
            if (c.x > start + 0.5f) runs.Add(new Vector2(start, Mathf.Min(c.x, b)));
            start = Mathf.Max(start, c.y);
        }
        if (b > start + 0.5f) runs.Add(new Vector2(start, b));
        return runs;
    }

    private static bool Near(float v, float[] list, float d)
    {
        foreach (float x in list) if (Mathf.Abs(v - x) < d) return true;
        return false;
    }

    // ------------------------------------------------------------------ ground

    private static void BuildGround()
    {
        var group = Group("New Ground");
        // East and west of the old district, and a wide apron round everything so the edge of the world is far away.
        // Grass with its texture repeating every 4 m (a stretched box made it one flat grey colour).
        Material lawn = Lit(new Color(0.3f, 0.45f, 0.22f), 0f, 0.12f);
        // A world-mapped grass (Aurelle/World Box Lit) tiles by itself; a copy with a texture scale would fight that.
        if (WorldMapped(grass)) lawn = grass;
        else if (grass != null && grass.HasProperty("_BaseMap") && grass.GetTexture("_BaseMap") != null)
        {
            lawn = new Material(grass) { name = "Tiled City Grass" };
            lawn.SetTextureScale("_BaseMap", Vector2.one);
            lawn.SetColor("_BaseColor", grass.GetColor("_BaseColor") * new Color(0.95f, 1.08f, 0.9f));
        }
        // The grass stops under the promenade (its sea edge is at z -131.8), so the beach is sand right up to it.
        Plane(group, "Outer City Ground", new Rect(-700f, PromenadeEdge, 1400f, 380f - PromenadeEdge), -0.06f, lawn);
        Plane(group, "East District Ground", new Rect(OuterX - 118f, PromenadeEdge, 160f, 95f - PromenadeEdge), 0.005f, lawn);
        Plane(group, "West District Ground", new Rect(-OuterX - 42f, PromenadeEdge, 160f, 95f - PromenadeEdge), 0.005f, lawn);
        // 5 mm under the district grounds where they overlap (no coplanar fight).
        Plane(group, "Ocean Drive Verge", new Rect(-OuterX - 15f, OceanZ - 12f, 2 * OuterX + 30f, 30f), 0f, lawn);
    }

    private const float PromenadeEdge = -131.6f;

    private static bool WorldMapped(Material m) => m != null && m.shader != null && m.shader.name == "Aurelle/World Box Lit";

    private static void Plane(Transform parent, string name, Rect r, float y, Material m)
    {
        var mesh = new Mesh { name = name };
        mesh.vertices = new[] { new Vector3(r.xMin, y, r.yMin), new Vector3(r.xMax, y, r.yMin), new Vector3(r.xMax, y, r.yMax), new Vector3(r.xMin, y, r.yMax) };
        mesh.uv = new[] { new Vector2(r.xMin, r.yMin) / 4f, new Vector2(r.xMax, r.yMin) / 4f, new Vector2(r.xMax, r.yMax) / 4f, new Vector2(r.xMin, r.yMax) / 4f };
        mesh.normals = new[] { Vector3.up, Vector3.up, Vector3.up, Vector3.up };
        mesh.triangles = new[] { 0, 2, 1, 0, 3, 2 };
        mesh.RecalculateBounds();
        mesh.RecalculateTangents();
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        go.AddComponent<MeshRenderer>().sharedMaterial = m;
        BoxCollider c = go.AddComponent<BoxCollider>();
        c.center = new Vector3(r.center.x, y - 0.05f, r.center.y);
        c.size = new Vector3(r.width, 0.1f, r.height);
    }

    // ------------------------------------------------------------------ blocks

    private enum RowKind { Ocean, Avenue, South }
    private enum GroundUse { Shop, Home, Service, Lobby }
    private enum SignStyle { Band, Letters, Lightbox, Awning, Roof }

    // Layout draws (typology, gap, ground floor, sign) come from their own random, seeded 4242.
    private static System.Random layout;
    private static readonly int[] typologyMix = new int[6], useMix = new int[4], signMix = new int[5];
    private static int partyWalls, passages, alleys, bladeSigns, rowBuildings;
    private static readonly Dictionary<string, Material> litCache = new Dictionary<string, Material>();
    private static Mesh unitCube;
    private static Material shutterDoor, shutterWindow;
    private static Mesh shutterDoorMesh, shutterWindowMesh;
    private static Material[] awningMaterials;

    private static readonly Color[] BandColours =
    {
        new Color(0.08f, 0.08f, 0.09f), new Color(0.015f, 0.015f, 0.018f), new Color(0.05f, 0.08f, 0.18f),
        new Color(0.25f, 0.05f, 0.07f), new Color(0.85f, 0.85f, 0.82f), new Color(0.05f, 0.15f, 0.09f),
    };
    private static readonly Color Brass = new Color(0.78f, 0.6f, 0.3f);
    private static readonly Color[] DoorPaints = { new Color(0.04f, 0.16f, 0.09f), new Color(0.02f, 0.02f, 0.022f), new Color(0.24f, 0.05f, 0.04f) };

    private static void ResetLayoutStatics()
    {
        layout = null;
        System.Array.Clear(typologyMix, 0, typologyMix.Length);
        System.Array.Clear(useMix, 0, useMix.Length);
        System.Array.Clear(signMix, 0, signMix.Length);
        partyWalls = passages = alleys = bladeSigns = rowBuildings = 0;
        litCache.Clear();
        unitCube = null;
        shutterDoor = shutterWindow = null;
        shutterDoorMesh = shutterWindowMesh = null;
        awningMaterials = null;
    }

    /// <summary>One URP Lit per colour and finish, shared by every building (fewer materials, fewer batches).</summary>
    private static Material LitShared(Color colour, float metallic, float smoothness, float emission = 0f)
    {
        string key = ColorUtility.ToHtmlStringRGB(colour) + metallic.ToString("0.00") + smoothness.ToString("0.00") + emission.ToString("0.00");
        if (litCache.TryGetValue(key, out Material m) && m != null) return m;
        m = Lit(colour, metallic, smoothness);
        if (emission > 0f)
        {
            m.EnableKeyword("_EMISSION");
            m.SetColor("_EmissionColor", colour * emission);
            m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.None;
            m.name += " Glow";
        }
        litCache[key] = m;
        return m;
    }

    private static void BuildBlocks()
    {
        var group = Group("New Blocks");
        var random = new System.Random(2026);
        layout = new System.Random(4242);
        int kindIndex = 0, made = 0;
        // Ocean Drive's north side faces the sea (yaw 180: front towards -z).
        // The east part starts at x 84 (no street at x 96 down to the sea); its houses stand 5 m clear of South Apartments.
        foreach (Vector2 span in new[] { new Vector2(-306f, -112f), new Vector2(-80f, 80f), new Vector2(84f, 306f) })
            made += Row(group, span, OceanZ + HalfRoad + 5.5f, 180f, random, ref kindIndex, RowKind.Ocean);
        foreach (float side in new[] { 1f, -1f })
        {
            Vector2 span = side > 0 ? new Vector2(150f, 306f) : new Vector2(-306f, -150f);
            made += Row(group, span, 60f + HalfRoad + 5.5f, 180f, random, ref kindIndex, RowKind.Avenue);   // avenue, north side
            made += Row(group, span, 60f - HalfRoad - 5.5f, 0f, random, ref kindIndex, RowKind.Avenue);     // avenue, south side
            if (!quest)
            {
                made += Row(group, span, -47f + HalfRoad + 5.5f, 180f, random, ref kindIndex, RowKind.South);
                made += Row(group, span, -47f - HalfRoad - 5.5f, 0f, random, ref kindIndex, RowKind.South);
            }
        }
        int gaps = partyWalls + passages + alleys;
        Debug.Log("[Test Drive] Blocks: " + made + " buildings (" + (quest ? "Quest" : "PC") + "); typologies Render " + typologyMix[0] + ", KitApartment " + typologyMix[1] +
                  ", KitBrick " + typologyMix[2] + ", OfficeGlass " + typologyMix[3] + ", Pavilion " + typologyMix[4] + "; gaps " + gaps + ": party walls " + partyWalls +
                  " (" + (gaps > 0 ? (100 * partyWalls / gaps) : 0) + " %), passages " + passages + ", alleys " + alleys + "; ground floors shop " + useMix[0] + ", home " +
                  useMix[1] + ", service " + useMix[2] + ", lobby " + useMix[3] + "; signs band " + signMix[0] + ", letters " + signMix[1] + ", lightbox " + signMix[2] +
                  ", awning " + signMix[3] + ", roof letters " + signMix[4] + ", blade " + bladeSigns + ".");
    }

    private static Typology PickTypology(RowKind row)
    {
        double r = layout.NextDouble();
        switch (row)
        {
            case RowKind.Ocean: return r < 0.40 ? Typology.KitApartment : r < 0.70 ? Typology.Render : r < 0.90 ? Typology.Pavilion : Typology.KitBrick;
            case RowKind.Avenue: return r < 0.30 ? Typology.KitApartment : r < 0.55 ? Typology.KitBrick : r < 0.75 ? Typology.OfficeGlass : r < 0.90 ? Typology.Render : Typology.Pavilion;
            default: return r < 0.35 ? Typology.KitBrick : r < 0.65 ? Typology.KitApartment : r < 0.90 ? Typology.Render : Typology.Pavilion;
        }
    }

    /// <summary>
    /// Buildings side by side along x, their street faces on the line <paramref name="frontZ"/>: a continuous street wall
    /// (70 % party walls), with a gated passage (18 %) or an open alley (12 %) now and then.
    /// </summary>
    private static int Row(Transform parent, Vector2 span, float frontZ, float yaw, System.Random random, ref int kindIndex, RowKind row)
    {
        bool seaside = row == RowKind.Ocean;
        int count = 0;
        float x = span.x;
        bool lowOpen = true;   // the side towards -x: the start of the span is a corner
        float back = yaw > 90f ? 1f : -1f;   // the row extends from the front line towards +z (north side of a street) or -z
        while (x < span.y - 14f)
        {
            Typology typology = PickTypology(row);
            float rest = span.y - x;
            float depth = 16f + (float)random.NextDouble() * 4f;
            float width, groundFloor, storey, height;
            int floors;
            switch (typology)
            {
                case Typology.KitApartment:
                case Typology.KitBrick:
                {
                    int bays = Mathf.Min(5 + layout.Next(6), Mathf.FloorToInt(rest / KitBay));
                    width = bays * KitBay;
                    floors = seaside ? 2 + layout.Next(4) : 3 + layout.Next(4);
                    groundFloor = KitGroundFloor;
                    storey = KitStorey;
                    height = KitGroundFloor + KitStorey * (floors - 1);
                    break;
                }
                case Typology.OfficeGlass:
                    width = Mathf.Min(rest, 16f + (float)layout.NextDouble() * 14f);
                    floors = 5 + layout.Next(5);
                    groundFloor = 4.5f;
                    storey = 3.6f;
                    height = groundFloor + storey * (floors - 1);
                    break;
                case Typology.Pavilion:
                {
                    width = Mathf.Min(rest, 16f + (float)layout.NextDouble() * 14f);
                    bool two = layout.NextDouble() < 0.5;
                    floors = two ? 2 : 1;
                    groundFloor = two ? 4.2f : 5.0f;
                    storey = two ? 3.4f : 5.0f;
                    height = two ? 7.6f : 5.0f;
                    break;
                }
                default:
                    width = Mathf.Min(rest, 16f + (float)layout.NextDouble() * 14f);
                    floors = 2 + layout.Next(seaside ? 5 : 7);
                    height = floors * (3.3f + (float)layout.NextDouble() * 0.4f) + 0.6f;
                    groundFloor = storey = height / floors;
                    break;
            }
            double g = layout.NextDouble();
            int gapKind = g < 0.70 ? 0 : g < 0.88 ? 1 : 2;
            float gap = gapKind == 0 ? 0f : gapKind == 1 ? 1.2f + (float)layout.NextDouble() * 0.6f : 6f + (float)layout.NextDouble() * 2f;
            bool last = x + width + gap >= span.y - 14f;
            bool highOpen = last || gap >= 1f;

            string kind = seaside && random.NextDouble() < 0.45 ? (random.NextDouble() < 0.5 ? "surf" : "cafe") : Kinds[kindIndex++ % Kinds.Length];
            string[] names = SignNames[kind];
            string sign = names[random.Next(names.Length)];
            Material wall = FacadePalette != null && FacadePalette.Length > 0
                ? FacadePalette[random.Next(FacadePalette.Length)]
                : new[] { wallCream, wallBlue, wallWarm, wallGraphite }[random.Next(4)];
            float centreZ = frontZ + back * depth * 0.5f;
            // Local -x is world -x on a south-side row (yaw 0) and world +x on a north-side row (yaw 180).
            bool exposedLeft = yaw > 90f ? highOpen : lowOpen, exposedRight = yaw > 90f ? lowOpen : highOpen;
            int alleySide = !last && gapKind == 2 ? (yaw > 90f ? -1 : 1) : 0;
            Building(parent, sign, new Vector3(x + width * 0.5f, 0f, centreZ), yaw, width, depth, height, floors, wall, kind, sign,
                typology, groundFloor, storey, exposedLeft, exposedRight, alleySide);
            typologyMix[(int)typology]++;
            rowBuildings++;
            count++;
            if (!last)
            {
                float gx = x + width + gap * 0.5f;
                if (gapKind == 0) partyWalls++;
                else if (gapKind == 1)
                {
                    passages++;
                    Gate(parent, "Passage Gate", new Vector3(gx, 0f, frontZ + back * 0.05f), yaw, gap, 2.6f);
                }
                else
                {
                    alleys++;
                    float edge = frontZ - back * (SidewalkOffset + 2f - HalfRoad - 5.5f);   // the sidewalk's outer edge
                    float far = frontZ + back * 20.5f;
                    Box(parent, "Alley Asphalt", new Vector3(gx, 0.012f, (edge + far) * 0.5f), new Vector3(gap, 0.03f, Mathf.Abs(far - edge)), asphalt, false);
                    Gate(parent, "Alley Gate", new Vector3(gx, 0f, frontZ + back * 6f), yaw, gap, 2.0f);
                }
            }
            lowOpen = gap >= 1f;
            x += width + gap;
        }
        return count;
    }

    /// <summary>A steel gate across a gap: two posts, top and bottom rails, 3 cm bars every 12 cm; merged into one mesh.</summary>
    private static void Gate(Transform parent, string name, Vector3 position, float yaw, float width, float height)
    {
        if (unitCube == null)
        {
            GameObject probe = GameObject.CreatePrimitive(PrimitiveType.Cube);
            unitCube = probe.GetComponent<MeshFilter>().sharedMesh;
            Object.Destroy(probe);
        }
        var parts = new List<CombineInstance>();
        void Part(Vector3 c, Vector3 s) => parts.Add(new CombineInstance { mesh = unitCube, transform = Matrix4x4.TRS(c, Quaternion.identity, s) });
        float half = width * 0.5f;
        Part(new Vector3(-half + 0.05f, height * 0.5f, 0f), new Vector3(0.1f, height, 0.1f));
        Part(new Vector3(half - 0.05f, height * 0.5f, 0f), new Vector3(0.1f, height, 0.1f));
        Part(new Vector3(0f, height - 0.05f, 0f), new Vector3(width - 0.2f, 0.06f, 0.05f));
        Part(new Vector3(0f, 0.12f, 0f), new Vector3(width - 0.2f, 0.06f, 0.05f));
        for (float bx = -half + 0.16f; bx < half - 0.12f; bx += 0.12f) Part(new Vector3(bx, height * 0.5f, 0f), new Vector3(0.03f, height - 0.1f, 0.03f));
        var mesh = new Mesh { name = name };
        mesh.CombineMeshes(parts.ToArray(), true, true);
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = position;
        go.transform.localRotation = Quaternion.Euler(0f, yaw, 0f);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        go.AddComponent<MeshRenderer>().sharedMaterial = metal;
        BoxCollider c = go.AddComponent<BoxCollider>();
        c.center = new Vector3(0f, height * 0.5f, 0f);
        c.size = new Vector3(width, height, 0.1f);
        go.isStatic = true;
    }

    /// <summary>A box spanning the building's width plus an overhang on its exposed sides only (party walls stay flush,
    /// so neighbours' plinths, reveals and parapets never overlap).</summary>
    private static GameObject Band(Transform b, string name, float y, float z, float width, float overhang, float height, float depth,
        bool exposedLeft, bool exposedRight, Material m, bool collider)
    {
        float l = exposedLeft ? overhang : 0f, r = exposedRight ? overhang : 0f;
        return Box(b, name, new Vector3((r - l) * 0.5f, y, z), new Vector3(width + l + r, height, depth), m, collider);
    }

    private static void Building(Transform parent, string name, Vector3 position, float yaw, float width, float depth, float height, int floors,
        Material wall, string kind, string sign, Typology typology, float groundFloor, float storey, bool exposedLeft, bool exposedRight, int alleySide)
    {
        Transform b = new GameObject(name).transform;
        b.SetParent(parent, false);
        b.localPosition = position;
        b.localRotation = Quaternion.Euler(0f, yaw, 0f);
        float front = depth * 0.5f;

        // Ground-floor use.
        double u = layout.NextDouble();
        GroundUse use = typology == Typology.Pavilion ? GroundUse.Shop
            : typology == Typology.OfficeGlass ? (u < 0.7 ? GroundUse.Lobby : GroundUse.Shop)
            : u < 0.65 ? GroundUse.Shop : u < 0.80 ? GroundUse.Home : u < 0.90 ? GroundUse.Service : GroundUse.Lobby;
        useMix[(int)use]++;
        string blockKind = use == GroundUse.Shop ? kind : use == GroundUse.Home ? "home" : use == GroundUse.Service ? "service" : "lobby";
        BuildingKinds[b] = blockKind;
        Blocks.Add(new BlockInfo
        {
            root = b, width = width, depth = depth, height = height, floors = floors, groundFloor = groundFloor, storey = storey,
            kind = blockKind, typology = typology, seed = PositionSeed(b.position), exposedLeft = exposedLeft, exposedRight = exposedRight, generated = true
        });

        Box(b, "Facade Mass", new Vector3(0f, height * 0.5f, 0f), new Vector3(width, height, depth), wall, true);
        Band(b, "Ground Floor Plinth", 0.24f, 0f, width, 0.125f, 0.48f, depth + 0.2f, exposedLeft, exposedRight, plinth, false);
        Band(b, "Roof Parapet", height + 0.4f, 0f, width, 0.25f, 0.8f, depth + 0.45f, exposedLeft, exposedRight, plinth, false);

        bool kit = typology == Typology.KitApartment || typology == Typology.KitBrick;
        int bays = kit ? Mathf.Max(1, Mathf.RoundToInt(width / KitBay)) : Mathf.Max(3, Mathf.FloorToInt(width / 3.4f));
        float bay = width / bays;
        int doorBay = bays / 2;
        float doorX = -width * 0.5f + bay * (doorBay + 0.5f);

        switch (use)
        {
            case GroundUse.Shop: ShopFront(b, width, depth, height, kind, sign, wall, typology, bays, bay, doorX, exposedLeft, exposedRight); break;
            case GroundUse.Home: HomeLobby(b, width, front, bays, bay, doorX, doorBay); break;
            case GroundUse.Service: ServiceDoor(b, width, front, bays, bay, doorX); break;
            default: OfficeLobby(b, width, front, groundFloor, bays, bay, doorX, doorBay); break;
        }

        // Upper floors: the windows follow the typology's grid; side windows only where the side can be seen.
        bool curtain = typology == Typology.OfficeGlass;
        for (int floor = 1; floor < floors; floor++)
        {
            float level = groundFloor + storey * (floor - 1);
            Band(b, "Continuous Floor Reveal", level, 0f, width, 0.05f, 0.1f, depth + 0.1f, exposedLeft, exposedRight, metal, false);
            float h = Mathf.Min(1.75f, storey * 0.54f);
            for (int i = 0; i < bays; i++)
            {
                float x = -width * 0.5f + bay * (i + 0.5f);
                if (curtain) Box(b, "Upper Floor Window", new Vector3(x, level + storey * 0.5f, front + 0.045f), new Vector3(bay - 0.12f, storey - 0.55f, 0.08f), glass, false);
                else if (kit) Box(b, "Upper Floor Window", new Vector3(x, level + storey * 0.53f, front + 0.045f), new Vector3(1.5f, h, 0.08f), glass, false);
                else Box(b, "Upper Floor Window", new Vector3(x, level + storey * 0.53f, front + 0.045f), new Vector3(bay * 0.69f, h, 0.08f), glass, false);
            }
            float step = kit ? KitBay : 3.4f;
            for (float z = -depth * 0.5f + 2f; z < depth * 0.5f - 1.5f; z += step)
            {
                if (exposedRight) Box(b, "Upper Floor Window", new Vector3(width * 0.5f + 0.045f, level + storey * 0.53f, z), new Vector3(0.08f, h, kit ? 1.5f : 2.2f), glass, false);
                if (exposedLeft) Box(b, "Upper Floor Window", new Vector3(-width * 0.5f - 0.045f, level + storey * 0.53f, z), new Vector3(0.08f, h, kit ? 1.5f : 2.2f), glass, false);
            }
        }
        Box(b, "Roof Mechanical Screen", new Vector3(-width * 0.23f, height + 1.3f, 0f), new Vector3(width * 0.28f, 1f, depth * 0.52f), plinth, false);
        // A dumpster in the alley beside the building, as behind any American shop.
        if (alleySide != 0) Dumpster(b, new Vector3(alleySide * (width * 0.5f + 1.3f), 0f, -depth * 0.25f), Quaternion.Euler(0f, 90f, 0f));
    }

    // ------------------------------------------------------------------ ground floors

    private static void ShopFront(Transform b, float width, float depth, float height, string kind, string sign, Material wall, Typology typology,
        int bays, float bay, float doorX, bool exposedLeft, bool exposedRight)
    {
        float front = depth * 0.5f;
        bool pavilion = typology == Typology.Pavilion;
        SignStyle style;
        if (pavilion) style = SignStyle.Roof;
        else
        {
            double s = layout.NextDouble();
            style = s < 0.35 ? SignStyle.Band : s < 0.60 ? SignStyle.Letters : s < 0.80 ? SignStyle.Lightbox : SignStyle.Awning;
        }
        signMix[(int)style]++;
        Color colour = BandColours[layout.Next(BandColours.Length)];
        Color ink = kind == "guns" ? new Color(1f, 0.45f, 0.3f) : colour.grayscale > 0.5f ? new Color(0.08f, 0.08f, 0.1f) : new Color(0.93f, 0.81f, 0.61f);

        // Windows (a pavilion's run up to 4 m), mullions and the door.
        Material shop = ShopMaterial(kind);
        float paneBottom = 0.545f, paneTop = pavilion ? 4.0f : 3.095f;
        for (int i = 0; i < bays; i++)
        {
            float x = -width * 0.5f + bay * (i + 0.5f);
            if (Mathf.Abs(x - doorX) < 0.01f) continue; // the entrance
            GameObject pane = Box(b, "Storefront Reflective Glazing", new Vector3(x, (paneBottom + paneTop) * 0.5f, front + 0.045f),
                new Vector3(Mathf.Max(1.25f, bay - 0.22f), paneTop - paneBottom, 0.08f), shop, false);
            pane.GetComponent<Renderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            Box(b, "Storefront Mullion", new Vector3(x - bay * 0.5f + 0.04f, (paneBottom + paneTop) * 0.5f + 0.01f, front + 0.11f), new Vector3(0.11f, paneTop - paneBottom + 0.17f, 0.12f), metal, false);
        }
        GameObject door = Box(b, "Shop Entrance Glass", new Vector3(doorX, 1.42f, front + 0.12f), new Vector3(1.55f, 2.72f, 0.07f), shop, false);
        door.GetComponent<Renderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        Box(b, "Entrance Door Pull", new Vector3(doorX + 0.56f, 1.45f, front + 0.2f), new Vector3(0.055f, 0.7f, 0.05f), gold, false);

        // The sign.
        bool canopy = style == SignStyle.Band || style == SignStyle.Letters || style == SignStyle.Lightbox;
        if (canopy) Box(b, "Street Side Canopy", new Vector3(0f, 3.72f, front + 0.48f), new Vector3(width - 0.4f, 0.18f, 1.05f), metal, false);
        switch (style)
        {
            case SignStyle.Band:
                Box(b, "Storefront Header Band", new Vector3(0f, 3.23f, front + 0.11f), new Vector3(width - 0.18f, 0.78f, 0.18f), LitShared(colour, 0.2f, 0.45f), false);
                Text(b, sign, new Vector3(0f, 3.24f, front + 0.215f), width - 1.2f, 0.5f, ink);
                break;
            case SignStyle.Letters:
            {
                float h = 0.45f + (float)layout.NextDouble() * 0.15f;
                Color letters = layout.NextDouble() < 0.4 ? Brass : (colour.grayscale < 0.03f ? new Color(0.05f, 0.05f, 0.06f) : colour);
                Text(b, sign, new Vector3(0f, 3.37f, front + 0.03f), Mathf.Min(width - 3f, sign.Length * h * 0.85f), h, letters);
                break;
            }
            case SignStyle.Lightbox:
            {
                Color face = layout.NextDouble() < 0.5 ? new Color(0.92f, 0.9f, 0.84f) : colour;
                float w = Mathf.Min(width * 0.6f, sign.Length * 0.38f + 1.2f);
                Box(b, "Shop Lightbox", new Vector3(0f, 3.25f, front + 0.095f), new Vector3(w, 0.6f, 0.15f), LitShared(face, 0f, 0.5f, 1.5f), false);
                Text(b, sign, new Vector3(0f, 3.25f, front + 0.175f), w - 0.4f, 0.42f, face.grayscale > 0.5f ? new Color(0.1f, 0.1f, 0.12f) : new Color(0.98f, 0.95f, 0.88f));
                break;
            }
            case SignStyle.Awning:
                Awning(b, width - 0.4f, front, sign);
                break;
            default:
            {
                // Pavilion: letters on the roof edge.
                // Standing on the parapet's front edge (its top is at height + 0.8), so the parapet does not hide them.
                float h = 1.0f;
                Text(b, sign, new Vector3(0f, height + 0.82f + h * 0.5f, front + 0.12f), Mathf.Min(width - 2f, sign.Length * h * 0.8f), h, layout.NextDouble() < 0.5 ? Brass : new Color(0.95f, 0.94f, 0.9f));
                break;
            }
        }
        // A blade sign on 30 % of the shops (not over an awning or a pavilion's tall glass).
        if (!pavilion && style != SignStyle.Awning && layout.NextDouble() < 0.3)
        {
            bladeSigns++;
            float bx = (layout.NextDouble() < 0.5 ? -1f : 1f) * (width * 0.5f - 0.45f);
            float y = 3.0f + (float)layout.NextDouble() * 0.0f + 0.3f;
            Box(b, "Blade Sign Bracket", new Vector3(bx, y + 0.33f, front + 0.6f), new Vector3(0.04f, 0.04f, 1.0f), metal, false);
            Box(b, "Blade Sign", new Vector3(bx, y, front + 0.75f), new Vector3(0.08f, 0.6f, 0.9f), LitShared(colour, 0.2f, 0.45f), false);
            string shortName = sign.Length > 12 ? sign.Substring(0, sign.IndexOf(' ') > 0 ? sign.IndexOf(' ') : 12) : sign;
            for (int s = -1; s <= 1; s += 2)
            {
                var t = TextGo(b, shortName, new Vector3(bx + s * 0.045f, y, front + 0.75f), 0.82f, 0.4f, ink);
                t.transform.localRotation = Quaternion.Euler(0f, s > 0 ? -90f : 90f, 0f);
            }
        }

        Vector3 doorWorld = b.TransformPoint(new Vector3(doorX, 0f, front + 1.3f));
        var shopBuilding = new ShopBuilding { root = b, width = width, depth = depth, height = height, kind = kind, wall = wall, door = door.transform, doorX = doorX };
        Transform massT = b.Find("Facade Mass");
        shopBuilding.mass = massT.GetComponent<Renderer>();
        shopBuilding.massCollider = massT.GetComponent<Collider>();
        foreach (Transform child in b)
            if (child.name == "Storefront Reflective Glazing") shopBuilding.panes.Add(child.GetComponent<Renderer>());
        Transform pullT = b.Find("Entrance Door Pull");
        if (pullT != null) shopBuilding.doorPull = pullT.GetComponent<Renderer>();
        Shops.Add(shopBuilding);
        ShopDoors.Add(new ShopDoor { position = new Vector3(doorWorld.x, 0f, doorWorld.z), inward = -b.forward, kind = kind });
    }

    /// <summary>A fabric awning over the shop front: a slab 1.3 m deep sloping down at 20 degrees from 3.65 m, and a
    /// 0.25 m valance with the shop's name. u runs in metres / 0.6 (the stripe textures repeat every 0.6 m).</summary>
    private static void Awning(Transform b, float width, float front, string sign)
    {
        if (awningMaterials == null)
        {
            var list = new List<Material>();
            for (int i = 0; i < 8; i++) { Material m = Resources.Load<Material>("TestDrive/Skyline/Awnings/Awning_" + i); if (m != null) list.Add(m); }
            for (int i = 0; i < 3; i++) { Material m = Resources.Load<Material>("TestDrive/Skyline/Awnings/Awning_Stripe_" + i); if (m != null) list.Add(m); }
            if (list.Count == 0)
                foreach (Color c in new[] { new Color(0.55f, 0.08f, 0.07f), new Color(0.06f, 0.2f, 0.12f), new Color(0.07f, 0.1f, 0.25f), new Color(0.12f, 0.12f, 0.12f) })
                    list.Add(LitShared(c, 0f, 0.15f));
            awningMaterials = list.ToArray();
        }
        Material fabric = awningMaterials[layout.Next(awningMaterials.Length)];
        const float Depth = 1.3f, Top = 3.65f, Valance = 0.25f;
        float angle = 20f * Mathf.Deg2Rad, dz = Depth * Mathf.Cos(angle), dy = Depth * Mathf.Sin(angle);
        float half = width * 0.5f, z0 = front + 0.02f, z1 = z0 + dz, y1 = Top - dy;
        var v = new List<Vector3>();
        var uv = new List<Vector2>();
        var tri = new List<int>();
        void Quad(Vector3 a, Vector3 bb, Vector3 c, Vector3 d, float u0, float u1, float v0, float v1)
        {
            int k = v.Count;
            v.Add(a); v.Add(bb); v.Add(c); v.Add(d);
            uv.Add(new Vector2(u0, v0)); uv.Add(new Vector2(u1, v0)); uv.Add(new Vector2(u1, v1)); uv.Add(new Vector2(u0, v1));
            tri.Add(k); tri.Add(k + 2); tri.Add(k + 1); tri.Add(k); tri.Add(k + 3); tri.Add(k + 2);
        }
        float uL = -half / 0.6f, uR = half / 0.6f;
        // Top (seen from the street and above), underside, valance front and back.
        Quad(new Vector3(half, y1, z1), new Vector3(-half, y1, z1), new Vector3(-half, Top, z0), new Vector3(half, Top, z0), uR, uL, 0f, 1f);
        Quad(new Vector3(-half, y1 - 0.01f, z1), new Vector3(half, y1 - 0.01f, z1), new Vector3(half, Top - 0.01f, z0), new Vector3(-half, Top - 0.01f, z0), uL, uR, 0f, 1f);
        Quad(new Vector3(half, y1 - Valance, z1), new Vector3(-half, y1 - Valance, z1), new Vector3(-half, y1, z1), new Vector3(half, y1, z1), uR, uL, 0f, 0.2f);
        Quad(new Vector3(-half, y1 - Valance, z1 - 0.01f), new Vector3(half, y1 - Valance, z1 - 0.01f), new Vector3(half, y1, z1 - 0.01f), new Vector3(-half, y1, z1 - 0.01f), uL, uR, 0f, 0.2f);
        // The side cheeks (triangles under the slope).
        foreach (float sx in new[] { -half, half })
        {
            int k = v.Count;
            v.Add(new Vector3(sx, Top, z0)); v.Add(new Vector3(sx, y1, z1)); v.Add(new Vector3(sx, y1 - Valance, z1));
            uv.Add(new Vector2(0f, 1f)); uv.Add(new Vector2(Depth / 0.6f, 0.2f)); uv.Add(new Vector2(Depth / 0.6f, 0f));
            if (sx > 0) { tri.Add(k); tri.Add(k + 2); tri.Add(k + 1); } else { tri.Add(k); tri.Add(k + 1); tri.Add(k + 2); }
            k = v.Count;
            v.Add(new Vector3(sx, Top, z0)); v.Add(new Vector3(sx, y1, z1)); v.Add(new Vector3(sx, y1 - Valance, z1));
            uv.Add(new Vector2(0f, 1f)); uv.Add(new Vector2(Depth / 0.6f, 0.2f)); uv.Add(new Vector2(Depth / 0.6f, 0f));
            if (sx > 0) { tri.Add(k); tri.Add(k + 1); tri.Add(k + 2); } else { tri.Add(k); tri.Add(k + 2); tri.Add(k + 1); }
        }
        var mesh = new Mesh { name = "Shop Awning" };
        mesh.SetVertices(v);
        mesh.SetUVs(0, uv);
        mesh.SetTriangles(tri, 0);
        mesh.RecalculateNormals();
        mesh.RecalculateTangents();
        mesh.RecalculateBounds();
        var go = new GameObject("Shop Awning");
        go.transform.SetParent(b, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        go.AddComponent<MeshRenderer>().sharedMaterial = fabric;
        go.isStatic = true;
        Color ink = fabric.HasProperty("_BaseColor") && fabric.GetColor("_BaseColor").grayscale > 0.9f ? new Color(0.1f, 0.1f, 0.1f) : new Color(0.96f, 0.94f, 0.88f);
        Text(b, sign, new Vector3(0f, y1 - Valance * 0.5f, z1 + 0.012f), Mathf.Min(width - 1f, sign.Length * 0.2f), 0.19f, ink);
    }

    /// <summary>A residential entrance: a door portal 0.4 m deep with a painted door and a glass light over it, two steps,
    /// a wall lamp, a house number and an intercom; two windows into the ground-floor rooms; the rest solid wall.</summary>
    private static void HomeLobby(Transform b, float width, float front, int bays, float bay, float doorX, int doorBay)
    {
        Material paint = LitShared(DoorPaints[layout.Next(DoorPaints.Length)], 0f, 0.6f);
        Material frame = TestDriveCityLook.Load("Trim_Stone");
        if (frame == null) frame = plinth;
        Box(b, "Entrance Jamb", new Vector3(doorX - 0.75f, 1.89f, front + 0.2f), new Vector3(0.2f, 2.82f, 0.4f), frame, false);
        Box(b, "Entrance Jamb", new Vector3(doorX + 0.75f, 1.89f, front + 0.2f), new Vector3(0.2f, 2.82f, 0.4f), frame, false);
        Box(b, "Entrance Head", new Vector3(doorX, 3.4f, front + 0.2f), new Vector3(1.7f, 0.2f, 0.4f), frame, false);
        Box(b, "Front Door", new Vector3(doorX, 1.63f, front + 0.03f), new Vector3(1.3f, 2.3f, 0.06f), paint, false);
        Box(b, "Door Glass Light", new Vector3(doorX, 3.04f, front + 0.03f), new Vector3(1.3f, 0.44f, 0.05f), glass, false);
        Box(b, "Entrance Step", new Vector3(doorX, 0.16f, front + 0.25f), new Vector3(1.7f, 0.32f, 0.3f), frame, false);
        Box(b, "Entrance Step", new Vector3(doorX, 0.08f, front + 0.55f), new Vector3(1.7f, 0.16f, 0.3f), frame, false);
        Box(b, "Entrance Wall Lamp", new Vector3(doorX + 1.05f, 2.4f, front + 0.06f), new Vector3(0.14f, 0.24f, 0.12f), LitShared(new Color(1f, 0.78f, 0.48f), 0f, 0.5f, 2f), false);
        Box(b, "Intercom Plate", new Vector3(doorX - 1.0f, 1.45f, front + 0.015f), new Vector3(0.12f, 0.2f, 0.03f), metal, false);
        Text(b, (10 + Mathf.Abs(PositionSeed(b.position)) % 190).ToString(), new Vector3(doorX, 3.4f, front + 0.405f), 0.8f, 0.25f, new Color(0.08f, 0.08f, 0.08f));
        // Two windows into the ground-floor rooms, at 1.0-2.6 m, as far from the door as the frontage allows.
        float left = -width * 0.25f, right = width * 0.25f;
        foreach (float x in new[] { left, right })
        {
            if (Mathf.Abs(x - doorX) < 2f) continue;
            Box(b, "Upper Floor Window", new Vector3(x, 1.8f, front + 0.045f), new Vector3(1.4f, 1.6f, 0.08f), glass, false);
        }
    }

    /// <summary>A service entrance: Poly Haven roller shutters (a door, and a window shutter on a wide front) in a plain
    /// wall, with a NO PARKING plate.</summary>
    private static void ServiceDoor(Transform b, float width, float front, int bays, float bay, float doorX)
    {
        if (shutterDoorMesh == null)
        {
            shutterDoorMesh = Resources.Load<Mesh>("TestDrive/Skyline/Shutter_Door_Mesh");
            shutterWindowMesh = Resources.Load<Mesh>("TestDrive/Skyline/Shutter_Window_Mesh");
            shutterDoor = Resources.Load<Material>("TestDrive/Skyline/Shutter_Door");
            shutterWindow = Resources.Load<Material>("TestDrive/Skyline/Shutter_Window");
        }
        // Two door shutters side by side make a 2.2 m service opening.
        foreach (float dx in new[] { -0.55f, 0.55f })
            Shutter(b, "Service Shutter", shutterDoorMesh, shutterDoor, new Vector3(doorX + dx, 0.48f, front), new Vector3(1.08f, 2.4f, 0.3f));
        Box(b, "Service Opening Head", new Vector3(doorX, 2.98f, front + 0.05f), new Vector3(2.5f, 0.16f, 0.1f), metal, false);
        if (width >= 15f)
        {
            float wx = doorX + (doorX <= 0f ? 4.2f : -4.2f);
            Shutter(b, "Window Shutter", shutterWindowMesh, shutterWindow, new Vector3(wx, 0.6f, front), new Vector3(2.1f, 1.85f, 0.3f));
        }
        float px = doorX + 1.75f;
        Box(b, "No Parking Plate", new Vector3(px, 1.7f, front + 0.015f), new Vector3(0.5f, 0.36f, 0.03f), LitShared(new Color(0.9f, 0.9f, 0.88f), 0f, 0.5f), false);
        Text(b, "NO PARKING", new Vector3(px, 1.7f, front + 0.032f), 0.44f, 0.16f, new Color(0.7f, 0.06f, 0.05f));
    }

    private static void Shutter(Transform b, string name, Mesh mesh, Material material, Vector3 local, Vector3 fallbackSize)
    {
        if (mesh != null && material != null)
        {
            var go = new GameObject(name);
            go.transform.SetParent(b, false);
            go.transform.localPosition = local;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = material;
            go.isStatic = true;
            return;
        }
        Box(b, name, local + new Vector3(0f, fallbackSize.y * 0.5f, 0.05f), new Vector3(fallbackSize.x, fallbackSize.y, 0.1f), LitShared(new Color(0.55f, 0.56f, 0.57f), 0.7f, 0.35f), false);
    }

    /// <summary>An office lobby: full-height glazing with the office room behind it, a pair of glass doors and a stone
    /// surround.</summary>
    private static void OfficeLobby(Transform b, float width, float front, float groundFloor, int bays, float bay, float doorX, int doorBay)
    {
        Material office = ShopMaterial("office");
        Material stone = TestDriveCityLook.Load("Trim_Stone");
        if (stone == null) stone = plinth;
        float top = Mathf.Min(groundFloor - 0.35f, 4.1f), bottom = 0.5f;
        for (int i = 0; i < bays; i++)
        {
            float x = -width * 0.5f + bay * (i + 0.5f);
            if (i == doorBay) continue;
            GameObject pane = Box(b, "Storefront Reflective Glazing", new Vector3(x, (bottom + top) * 0.5f, front + 0.045f), new Vector3(bay - 0.16f, top - bottom, 0.08f), office, false);
            pane.GetComponent<Renderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            Box(b, "Storefront Mullion", new Vector3(x - bay * 0.5f + 0.04f, (bottom + top) * 0.5f, front + 0.11f), new Vector3(0.09f, top - bottom, 0.12f), metal, false);
        }
        foreach (float dx in new[] { -0.47f, 0.47f })
        {
            GameObject leaf = Box(b, "Shop Entrance Glass", new Vector3(doorX + dx, 1.62f, front + 0.12f), new Vector3(0.9f, 2.6f, 0.06f), office, false);
            leaf.GetComponent<Renderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }
        Box(b, "Lobby Transom", new Vector3(doorX, (2.95f + top) * 0.5f, front + 0.045f), new Vector3(bay - 0.16f, Mathf.Max(0.1f, top - 2.95f), 0.08f), glass, false);
        // Stone surround: piers at both ends and a head over the glazing.
        Box(b, "Lobby Stone Pier", new Vector3(-width * 0.5f + 0.2f, (top + 0.3f) * 0.5f, front + 0.13f), new Vector3(0.4f, top + 0.3f, 0.26f), stone, false);
        Box(b, "Lobby Stone Pier", new Vector3(width * 0.5f - 0.2f, (top + 0.3f) * 0.5f, front + 0.13f), new Vector3(0.4f, top + 0.3f, 0.26f), stone, false);
        Box(b, "Lobby Stone Head", new Vector3(0f, top + 0.18f, front + 0.13f), new Vector3(width, 0.36f, 0.26f), stone, false);
    }

    private static void Text(Transform parent, string text, Vector3 local, float width, float height, Color colour)
    {
        TextGo(parent, text, local, width, height, colour);
    }

    private static GameObject TextGo(Transform parent, string text, Vector3 local, float width, float height, Color colour)
    {
        var go = new GameObject("Shop Sign");
        go.transform.SetParent(parent, false);
        go.transform.localPosition = local;
        go.transform.localRotation = Quaternion.Euler(0f, 180f, 0f); // TextMeshPro reads along its -Z; the street is at +Z
        TextMeshPro tmp = go.AddComponent<TextMeshPro>();
        if (font != null) tmp.font = font;
        tmp.text = text;
        tmp.alignment = TextAlignmentOptions.Center;
        tmp.enableAutoSizing = true;
        tmp.fontSizeMin = 0.5f;
        tmp.fontSizeMax = 4f;
        tmp.fontStyle = FontStyles.Bold;
        tmp.characterSpacing = 6f;
        tmp.color = colour;
        tmp.rectTransform.sizeDelta = new Vector2(width, height);
        return go;
    }

    // ------------------------------------------------------------------ beach and sea

    private static void BuildBeach()
    {
        var group = Group("Beach and Sea");
        // The umbrellas and towers keep to the city's width; the sand runs the whole width of the outer ground.
        float x0 = -OuterX - 25f, x1 = OuterX + 25f, top = OceanZ - 13.9f, bottom = -205f;
        float sandX0 = -700f, sandX1 = 700f, sandTop = PromenadeEdge + 0.1f;   // tucked 0.3 m under the promenade
        // Sand: from under the promenade's edge down under the water line.
        var mesh = new Mesh { name = "Beach Sand" };
        int nx = 110, nz = 14;
        var v = new Vector3[(nx + 1) * (nz + 1)];
        var uv = new Vector2[v.Length];
        var tris = new List<int>();
        for (int j = 0; j <= nz; j++)
            for (int i = 0; i <= nx; i++)
            {
                float x = Mathf.Lerp(sandX0, sandX1, i / (float)nx), z = Mathf.Lerp(sandTop, bottom, j / (float)nz);
                float depthIn = Mathf.Max(0f, top - z);
                float y = 0.02f - depthIn * 0.024f - Mathf.Max(0f, depthIn - 18f) * 0.03f + Mathf.Sin(x * 0.07f) * 0.08f * Mathf.Clamp01(depthIn / 8f);
                v[j * (nx + 1) + i] = new Vector3(x, y, z);
                uv[j * (nx + 1) + i] = new Vector2(x * 0.25f, z * 0.25f);
            }
        for (int j = 0; j < nz; j++)
            for (int i = 0; i < nx; i++)
            {
                int a = j * (nx + 1) + i, b = a + 1, c = a + nx + 1, d = c + 1;
                tris.Add(a); tris.Add(b); tris.Add(c);
                tris.Add(b); tris.Add(d); tris.Add(c);
            }
        mesh.vertices = v; mesh.uv = uv; mesh.SetTriangles(tris, 0);
        mesh.RecalculateNormals(); mesh.RecalculateBounds();
        var sandGo = new GameObject("Beach Sand");
        sandGo.transform.SetParent(group, false);
        sandGo.AddComponent<MeshFilter>().sharedMesh = mesh;
        sandGo.AddComponent<MeshRenderer>().sharedMaterial = sand;
        sandGo.AddComponent<MeshCollider>().sharedMesh = mesh;

        // The sea.
        Shader water = Resources.Load<Shader>("TestDriveWater");
        Material sea = water != null && water.isSupported ? new Material(water) { name = "Sea" } : Lit(new Color(0.05f, 0.2f, 0.3f), 0f, 0.95f);
        if (water != null) sea.SetFloat("_ShoreZ", ShoreZ);
        var seaMesh = new Mesh { name = "Sea" };
        float sx = 2500f, sz0 = top - 10f, sz1 = -2600f;
        seaMesh.vertices = new[] { new Vector3(-sx, -0.35f, sz1), new Vector3(sx, -0.35f, sz1), new Vector3(sx, -0.35f, sz0), new Vector3(-sx, -0.35f, sz0) };
        seaMesh.triangles = new[] { 0, 2, 1, 0, 3, 2 };
        seaMesh.normals = new[] { Vector3.up, Vector3.up, Vector3.up, Vector3.up };
        seaMesh.RecalculateBounds();
        var seaGo = new GameObject("Sea");
        seaGo.transform.SetParent(group, false);
        seaGo.AddComponent<MeshFilter>().sharedMesh = seaMesh;
        MeshRenderer seaRenderer = seaGo.AddComponent<MeshRenderer>();
        seaRenderer.sharedMaterial = sea;
        seaRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

        // Beach life: umbrellas with loungers, lifeguard towers.
        var random = new System.Random(31);
        Color[] canopies = { new Color(0.85f, 0.2f, 0.18f), new Color(0.1f, 0.45f, 0.75f), new Color(0.95f, 0.8f, 0.2f), new Color(0.95f, 0.95f, 0.92f), new Color(0.1f, 0.6f, 0.5f) };
        Material pole = Lit(new Color(0.85f, 0.85f, 0.82f), 0f, 0.4f);
        Material lounger = Lit(new Color(0.92f, 0.9f, 0.85f), 0f, 0.35f);
        Material towel = Lit(new Color(0.2f, 0.4f, 0.75f), 0f, 0.1f);
        int clusters = quest ? 14 : 30;
        for (int k = 0; k < clusters; k++)
        {
            float x = Mathf.Lerp(x0 + 20f, x1 - 20f, (k + 0.5f) / clusters) + (float)(random.NextDouble() - 0.5) * 10f;
            float z = OceanZ - 20f - (float)random.NextDouble() * 6f;
            float y = SandY(z, x);
            var u = new GameObject("Beach Umbrella").transform;
            u.SetParent(group, false);
            u.position = new Vector3(x, y, z);
            Cylinder(u, "Umbrella Pole", new Vector3(0f, 1.15f, 0f), 0.03f, 2.3f, pole);
            Cone(u, "Umbrella Canopy", new Vector3(0f, 2.3f, 0f), 1.35f, 0.45f, Lit(canopies[random.Next(canopies.Length)], 0f, 0.25f));
            for (int s = -1; s <= 1; s += 2)
            {
                var l = Box(u, "Sun Lounger", new Vector3(s * 0.75f, 0.28f, 0.1f), new Vector3(0.62f, 0.08f, 1.9f), lounger, true);
                Box(u, "Lounger Back", new Vector3(s * 0.75f, 0.55f, -0.72f), new Vector3(0.62f, 0.08f, 0.7f), lounger, false).transform.localRotation = Quaternion.Euler(-50f, 0f, 0f);
                if (random.NextDouble() < 0.5) Box(u, "Beach Towel", new Vector3(s * 0.75f, 0.33f, 0.15f), new Vector3(0.58f, 0.01f, 1.6f), towel, false);
                l.name = "Sun Lounger";
            }
            u.rotation = Quaternion.Euler(0f, (float)(random.NextDouble() - 0.5) * 30f, 0f);
        }
        Material tower = Lit(new Color(0.95f, 0.95f, 0.92f), 0f, 0.3f), red = Lit(new Color(0.8f, 0.15f, 0.12f), 0f, 0.3f);
        foreach (float x in new[] { -220f, -60f, 100f, 250f })
        {
            float z = OceanZ - 30f, y = SandY(z, x);
            var t = new GameObject("Lifeguard Tower").transform;
            t.SetParent(group, false);
            t.position = new Vector3(x, y, z);
            t.rotation = Quaternion.Euler(0f, 180f, 0f);
            for (int a = -1; a <= 1; a += 2) for (int c = -1; c <= 1; c += 2) Cylinder(t, "Tower Leg", new Vector3(a * 0.9f, 1.1f, c * 0.9f), 0.06f, 2.2f, tower);
            Box(t, "Tower Cabin", new Vector3(0f, 3.0f, 0f), new Vector3(2.2f, 1.6f, 2.2f), tower, true);
            Box(t, "Tower Roof", new Vector3(0f, 3.9f, 0f), new Vector3(2.6f, 0.15f, 2.6f), red, false);
            Box(t, "Tower Ramp", new Vector3(0f, 1.1f, -2.2f), new Vector3(0.8f, 0.08f, 3f), tower, false).transform.localRotation = Quaternion.Euler(-40f, 0f, 0f);
        }
    }

    // ------------------------------------------------------------------ parks

    /// <summary>
    /// Green space between the blocks: a pocket park with a playground behind the south street, and two large
    /// parks in the new districts (lawns, paths, trees, benches, a playground, a fountain, a basketball court).
    /// </summary>
    private static void BuildParks()
    {
        var group = Group("Parks and Playgrounds");
        Park(group, new Rect(-27f, -80f, 54f, 17f), false);
        Park(group, new Rect(152f, -12f, 152f, 37f), true);
        Park(group, new Rect(-304f, -12f, 152f, 37f), true);
    }

    private static void Park(Transform parent, Rect area, bool large)
    {
        var park = new GameObject(large ? "City Park" : "Pocket Park").transform;
        park.SetParent(parent, false);
        Vector3 c = new Vector3(area.center.x, Ground(area.center.x, area.center.y), area.center.y);
        // The city's own grass (when it is the world-mapped one) and sidewalk; the kerb in the curb concrete.
        Material lawn = WorldMapped(grass) ? grass : Lit(new Color(0.24f, 0.42f, 0.18f), 0f, 0.15f);
        Material path = sidewalk != null ? sidewalk : Lit(new Color(0.72f, 0.66f, 0.56f), 0f, 0.2f);
        Material border = Resources.Load<Material>("TestDrive/CitySurfaces/Curb_Concrete");
        if (border == null) border = Lit(new Color(0.55f, 0.55f, 0.52f), 0f, 0.3f);
        Material rubber = Lit(new Color(0.55f, 0.18f, 0.15f), 0f, 0.1f);
        Box(park, "Park Lawn", new Vector3(c.x, c.y + 0.03f, c.z), new Vector3(area.width, 0.06f, area.height), lawn, true);
        Box(park, "Park Kerb", new Vector3(c.x, c.y + 0.07f, area.yMin), new Vector3(area.width, 0.14f, 0.2f), border, false);
        Box(park, "Park Kerb", new Vector3(c.x, c.y + 0.07f, area.yMax), new Vector3(area.width, 0.14f, 0.2f), border, false);
        // Paths: one along the length, one across it in two halves that meet it edge to edge at the same level (the
        // across path lay on the long one, 1 mm higher, over their crossing square). With colliders, so feet and wheels
        // stand on them (not 15 mm down in them on the lawn) and the grass tufts keep off them.
        Box(park, "Park Path", new Vector3(c.x, c.y + 0.065f, c.z), new Vector3(area.width - 1f, 0.02f, 2.4f), path, true);
        float across = (area.height - 1f) * 0.5f - 1.2f;
        if (across > 0.05f)
            foreach (int end in new[] { -1, 1 })
                Box(park, "Park Path", new Vector3(c.x, c.y + 0.065f, c.z + end * (1.2f + across * 0.5f)), new Vector3(2.4f, 0.02f, across), path, true);
        // Playground on a rubber pad.
        Vector3 play = new Vector3(c.x - area.width * 0.25f, c.y, c.z + (large ? area.height * 0.22f : 0f));
        Box(park, "Playground Safety Surface", play + new Vector3(0f, 0.075f, 0f), new Vector3(12f, 0.03f, large ? 10f : 7f), rubber, false);
        Playground(park, play);
        if (large)
        {
            Fountain(park, new Vector3(c.x, c.y, c.z));
            Court(park, new Vector3(c.x + area.width * 0.28f, c.y, c.z + area.height * 0.22f));
        }
        // Trees round the edges and benches along the paths.
        List<GameObject> trees = TreeTemplates();
        var random = new System.Random((int)(area.x * 7 + area.y));
        for (float x = area.xMin + 4f; x < area.xMax - 3f; x += large ? 13f : 11f)
            foreach (float z in new[] { area.yMin + 2.2f, area.yMax - 2.2f })
            {
                if (trees.Count == 0) break;
                Vector3 p = new Vector3(x + (float)(random.NextDouble() - 0.5) * 3f, 0f, z);
                if (Mathf.Abs(p.x - play.x) < 8f && Mathf.Abs(p.z - play.z) < 7f) continue;
                GameObject copy = Object.Instantiate(TreeAt(trees, p), park);
                copy.transform.position = new Vector3(p.x, Ground(p.x, p.z), p.z);
                copy.transform.rotation = Quaternion.Euler(0f, (float)random.NextDouble() * 360f, 0f);
            }
        // Benches either side of the long path, facing it, on the lawn (its own height under each bench).
        for (float x = area.xMin + 8f; x < area.xMax - 6f; x += large ? 18f : 14f)
            foreach (int side in new[] { -1, 1 })
            {
                if (Mathf.Abs(x - c.x) < 4f) continue;
                float z = c.z + side * 2.2f;
                BuildBench(park, new Vector3(x, BenchGround(new Vector3(x, 0f, z), c.y + 0.06f), z),
                    Quaternion.LookRotation(new Vector3(0f, 0f, -side), Vector3.up), large ? "city park bench" : "pocket park bench");
            }
    }

    /// <summary>
    /// The open land behind the new blocks: parking lots full of cars, small parks with playgrounds, service lanes;
    /// and along the new streets the things a street has: bus stops with people waiting, fire hydrants, newspaper
    /// boxes and a hot-dog cart.
    /// </summary>
    private static void BuildLots()
    {
        var group = Group("Lots and Street Life");
        foreach (int side in new[] { 1, -1 })
        {
            float x0 = side > 0 ? 152f : -304f;
            // Behind the avenue's north side.
            ParkingLot(group, new Rect(x0, 94f, 70f, 26f));
            Park(group, new Rect(x0 + 78f, 94f, 72f, 30f), false);
            // The service lane behind the south street's south side, in front of the beach blocks' backs.
            Box(group, "Service Lane", new Vector3(x0 + 77f, 0.01f, -83f), new Vector3(152f, 0.04f, 6f), asphalt, false);
        }
        // Behind the beach blocks in the middle.
        Box(group, "Service Lane", new Vector3(0f, 0.01f, -84.5f), new Vector3(150f, 0.04f, 4f), asphalt, false);

        var random = new System.Random(55);
        Material red = Lit(new Color(0.75f, 0.08f, 0.06f), 0.3f, 0.55f), shelterFrame = Lit(new Color(0.2f, 0.22f, 0.24f), 0.8f, 0.5f);
        foreach (Street s in Streets)
        {
            bool isNew = s.from < -141f || s.to > 141f || s.centre <= OceanZ + 1f || (!s.eastWest && s.to <= -59f);
            if (!isNew) continue;
            for (float a = s.from + 22f; a < s.to - 22f; a += 55f)
            {
                if (NearJunction(s, a, 18f)) continue;
                int side = random.NextDouble() < 0.5 ? 1 : -1;
                if (s.eastWest && Mathf.Approximately(s.centre, OceanZ)) side = 1;
                // Fire hydrant at the kerb.
                Vector3 h = StreetPoint(s, a, side * 10.25f);
                if (Free(h, 0.3f) && !OnWalkLine(h, 1f))
                {
                    var hy = new GameObject("Fire Hydrant").transform;
                    hy.SetParent(group, false);
                    hy.position = h + Vector3.up * 0.055f;
                    Cylinder(hy, "Hydrant Body", new Vector3(0f, 0.32f, 0f), 0.11f, 0.6f, red);
                    Cone(hy, "Hydrant Cap", new Vector3(0f, 0.62f, 0f), 0.12f, 0.12f, red);
                    Cylinder(hy, "Hydrant Nozzle", new Vector3(0f, 0.42f, 0f), 0.05f, 0.32f, red).transform.localRotation = Quaternion.Euler(0f, 0f, 90f);
                    Cylinder(hy, "Hydrant Base", new Vector3(0f, 0.03f, 0f), 0.15f, 0.06f, red);
                }
            }
            // A bus stop on each new street.
            float at = (s.from + s.to) * 0.5f + 40f;
            if (!NearJunction(s, at, 20f)) BusStop(group, s, at, s.eastWest && Mathf.Approximately(s.centre, OceanZ) ? 1 : -1, shelterFrame);
        }
        HotDogCart(group, new Vector3(OuterX - 110f, 0f, -47f + 10.6f));
        HotDogCart(group, new Vector3(-OuterX + 110f, 0f, -47f + 10.6f));
        HotDogCart(group, new Vector3(30f, 0f, OceanZ - 10.6f));
    }

    private static void ParkingLot(Transform parent, Rect r)
    {
        Material lineMat = line;
        Box(parent, "Parking Lot", new Vector3(r.center.x, 0.012f, r.center.y), new Vector3(r.width, 0.03f, r.height), asphalt, false);
        GameObject[] models = Resources.LoadAll<GameObject>("TestDrive/Traffic");
        var cars = new List<GameObject>();
        foreach (GameObject m in models) { string n = m.name.ToLowerInvariant(); if (!n.Contains("bus") && !n.Contains("truck") && !n.Contains("garbage") && !n.Contains("fire") && !n.Contains("tow") && !n.Contains("ambulance") && !n.Contains("utility")) cars.Add(m); }
        var random = new System.Random((int)r.x);
        foreach (float row in new[] { r.yMin + 5f, r.yMax - 5f })
            for (float x = r.xMin + 2f; x < r.xMax - 2f; x += 3f)
            {
                Box(parent, "Parking Stall Line", new Vector3(x, 0.03f, row), new Vector3(0.1f, 0.01f, 5f), lineMat, false);
                if (cars.Count == 0 || random.NextDouble() < 0.3 || x + 3f > r.xMax - 2f) continue;
                GameObject car = Object.Instantiate(cars[random.Next(cars.Count)], parent);
                car.name = "Parked Car";
                car.transform.position = new Vector3(x + 1.5f, 0.03f, row);
                car.transform.rotation = Quaternion.Euler(0f, (row < r.center.y ? 0f : 180f) + (float)(random.NextDouble() - 0.5) * 4f, 0f);
                BoxCollider c = car.AddComponent<BoxCollider>();
                c.center = new Vector3(0f, 0.8f, 0f);
                c.size = new Vector3(1.9f, 1.5f, 4.3f);
            }
    }

    private static void BusStop(Transform parent, Street s, float along, int side, Material frame)
    {
        Vector3 p = StreetPoint(s, along, side * 12.6f);
        if (!Free(p, 1.2f)) return;
        Vector3 toRoad = s.eastWest ? new Vector3(0f, 0f, -side) : new Vector3(-side, 0f, 0f);
        var stop = new GameObject("Bus Stop").transform;
        stop.SetParent(parent, false);
        stop.position = p + Vector3.up * 0.055f;
        stop.rotation = Quaternion.LookRotation(toRoad, Vector3.up);
        Material glassPane = Lit(new Color(0.7f, 0.8f, 0.85f), 0f, 0.95f), ad = Lit(new Color(0.95f, 0.85f, 0.6f), 0f, 0.4f);
        ad.EnableKeyword("_EMISSION"); ad.SetColor("_EmissionColor", new Color(0.9f, 0.8f, 0.55f) * 0.6f);
        foreach (float x in new[] { -1.6f, 1.6f }) Box(stop, "Shelter Post", new Vector3(x, 1.2f, -0.6f), new Vector3(0.08f, 2.4f, 0.08f), frame, false);
        Box(stop, "Shelter Roof", new Vector3(0f, 2.45f, 0f), new Vector3(3.6f, 0.08f, 1.6f), frame, false);
        Box(stop, "Shelter Back", new Vector3(0f, 1.3f, -0.62f), new Vector3(3.2f, 1.8f, 0.03f), glassPane, false);
        Box(stop, "Shelter Advert", new Vector3(1.75f, 1.3f, 0f), new Vector3(0.1f, 1.7f, 1.1f), ad, false);
        Box(stop, "Shelter Bench", new Vector3(0f, 0.46f, -0.35f), new Vector3(2.6f, 0.06f, 0.4f), frame, true);
        Box(stop, "Bus Stop Sign", new Vector3(-1.9f, 2.6f, 0.5f), new Vector3(0.5f, 0.5f, 0.04f), Lit(new Color(0.1f, 0.4f, 0.8f), 0f, 0.4f), false);
        Box(stop, "Bus Stop Pole", new Vector3(-1.9f, 1.3f, 0.5f), new Vector3(0.06f, 2.6f, 0.06f), frame, false);
        Label(stop, "BUS", new Vector3(-1.9f, 2.6f, 0.53f), 0.45f, 0.3f, Color.white);
        // The shelter bench's seat for the bench sitters (top 0.49 up, 0.4 deep, no back rest; the street dressing
        // re-registers it when it rebuilds the shelter).
        Seats.Add(new Seat
        {
            back = stop.TransformPoint(new Vector3(0f, 0.49f, -0.55f)), facing = FlatDir(stop.forward), along = FlatDir(stop.right),
            halfLength = 1.25f, depth = 0.4f, groundY = stop.position.y, backRestLean = -1f, kind = "bus shelter"
        });
    }

    private static void HotDogCart(Transform parent, Vector3 at)
    {
        if (!Free(at, 1.2f) || OnWalkLine(at, 1.2f)) return;
        var cart = new GameObject("Hot Dog Cart").transform;
        cart.SetParent(parent, false);
        cart.position = at + Vector3.up * 0.06f;
        Material steel = Lit(new Color(0.8f, 0.82f, 0.84f), 0.9f, 0.7f), black = Lit(new Color(0.05f, 0.05f, 0.05f), 0f, 0.4f);
        Box(cart, "Cart Body", new Vector3(0f, 0.65f, 0f), new Vector3(1.8f, 0.9f, 0.9f), steel, true);
        foreach (float x in new[] { -0.6f, 0.6f }) Cylinder(cart, "Cart Wheel", new Vector3(x, 0.22f, 0.46f), 0.22f, 0.06f, black).transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
        Cylinder(cart, "Umbrella Pole", new Vector3(0f, 1.6f, 0f), 0.025f, 2.1f, steel);
        Cone(cart, "Umbrella", new Vector3(0f, 2.55f, 0f), 1.3f, 0.45f, Lit(new Color(0.95f, 0.75f, 0.1f), 0f, 0.3f));
        Box(cart, "Cart Sign", new Vector3(0f, 0.9f, 0.46f), new Vector3(1.2f, 0.3f, 0.01f), Lit(new Color(0.8f, 0.1f, 0.1f), 0f, 0.4f), false);
        Label(cart, "HOT DOGS", new Vector3(0f, 0.9f, 0.47f), 1.1f, 0.26f, Color.white);
    }

    private static void Playground(Transform parent, Vector3 at)
    {
        Material red = Lit(new Color(0.8f, 0.18f, 0.12f), 0.1f, 0.5f), yellow = Lit(new Color(0.95f, 0.75f, 0.1f), 0.1f, 0.5f);
        Material blue = Lit(new Color(0.12f, 0.35f, 0.7f), 0.1f, 0.5f), steel = Lit(new Color(0.7f, 0.72f, 0.75f), 0.8f, 0.5f), wood = Lit(new Color(0.55f, 0.38f, 0.22f), 0f, 0.3f);
        var p = new GameObject("Playground").transform;
        p.SetParent(parent, false);
        p.position = at;
        // Climbing tower with a slide.
        for (int a = -1; a <= 1; a += 2) for (int b = -1; b <= 1; b += 2) Cylinder(p, "Tower Post", new Vector3(-2.5f + a * 0.8f, 1.2f, b * 0.8f), 0.06f, 2.4f, yellow);
        Box(p, "Tower Deck", new Vector3(-2.5f, 1.3f, 0f), new Vector3(1.8f, 0.08f, 1.8f), wood, true);
        Box(p, "Tower Roof", new Vector3(-2.5f, 2.5f, 0f), new Vector3(2f, 0.1f, 2f), red, false).transform.localRotation = Quaternion.Euler(0f, 45f, 0f);
        var slide = Box(p, "Slide", new Vector3(-0.85f, 0.7f, 0f), new Vector3(2.4f, 0.06f, 0.7f), blue, false);
        slide.transform.localRotation = Quaternion.Euler(0f, 0f, -30f);
        Box(p, "Ladder", new Vector3(-3.5f, 0.7f, 0f), new Vector3(0.08f, 1.4f, 0.6f), steel, false).transform.localRotation = Quaternion.Euler(0f, 0f, 15f);
        // Swings: an A-frame and two seats on chains.
        for (int s = -1; s <= 1; s += 2)
        {
            Cylinder(p, "Swing Leg", new Vector3(2.5f + s * 1.6f, 1.1f, -0.5f), 0.05f, 2.4f, steel).transform.localRotation = Quaternion.Euler(-12f, 0f, 0f);
            Cylinder(p, "Swing Leg", new Vector3(2.5f + s * 1.6f, 1.1f, 0.5f), 0.05f, 2.4f, steel).transform.localRotation = Quaternion.Euler(12f, 0f, 0f);
        }
        Cylinder(p, "Swing Beam", new Vector3(2.5f, 2.25f, 0f), 0.06f, 3.3f, steel).transform.localRotation = Quaternion.Euler(0f, 0f, 90f);
        foreach (float x in new[] { 1.8f, 3.2f })
        {
            Cylinder(p, "Swing Chain", new Vector3(x - 0.2f, 1.45f, 0f), 0.01f, 1.6f, steel);
            Cylinder(p, "Swing Chain", new Vector3(x + 0.2f, 1.45f, 0f), 0.01f, 1.6f, steel);
            Box(p, "Swing Seat", new Vector3(x, 0.62f, 0f), new Vector3(0.5f, 0.05f, 0.22f), red, false);
        }
        // Seesaw and a sandpit.
        Box(p, "Seesaw Pivot", new Vector3(0f, 0.25f, 2.6f), new Vector3(0.3f, 0.5f, 0.3f), yellow, false);
        Box(p, "Seesaw Plank", new Vector3(0f, 0.52f, 2.6f), new Vector3(3f, 0.06f, 0.3f), blue, false).transform.localRotation = Quaternion.Euler(0f, 0f, 8f);
        Box(p, "Sandpit Edge", new Vector3(3f, 0.15f, 2.6f), new Vector3(2.6f, 0.3f, 2.2f), wood, false);
        Box(p, "Sandpit Sand", new Vector3(3f, 0.27f, 2.6f), new Vector3(2.4f, 0.05f, 2f), sand, false);
    }

    private static void Fountain(Transform parent, Vector3 at)
    {
        Material stone = Lit(new Color(0.75f, 0.73f, 0.68f), 0f, 0.35f);
        Material water = Lit(new Color(0.15f, 0.35f, 0.45f), 0f, 0.95f);
        var f = new GameObject("Fountain").transform;
        f.SetParent(parent, false);
        f.position = at;
        Cylinder(f, "Fountain Basin", new Vector3(0f, 0.3f, 0f), 3.2f, 0.6f, stone);
        Cylinder(f, "Fountain Water", new Vector3(0f, 0.58f, 0f), 3.0f, 0.04f, water);
        Cylinder(f, "Fountain Column", new Vector3(0f, 1.1f, 0f), 0.35f, 1.6f, stone);
        Cylinder(f, "Fountain Bowl", new Vector3(0f, 1.9f, 0f), 1.1f, 0.2f, stone);
        var c = f.gameObject.AddComponent<CapsuleCollider>();
        c.radius = 3.2f; c.height = 1.2f; c.center = new Vector3(0f, 0.3f, 0f);
    }

    private static void Court(Transform parent, Vector3 at)
    {
        Material court = Lit(new Color(0.2f, 0.38f, 0.55f), 0f, 0.25f), white = Lit(Color.white, 0f, 0.3f), steel = Lit(new Color(0.3f, 0.3f, 0.32f), 0.6f, 0.4f);
        Material orange = Lit(new Color(0.95f, 0.4f, 0.1f), 0.2f, 0.4f);
        var k = new GameObject("Basketball Court").transform;
        k.SetParent(parent, false);
        k.position = at;
        Box(k, "Court Surface", new Vector3(0f, 0.08f, 0f), new Vector3(28f, 0.03f, 15f), court, false);
        Box(k, "Court Line", new Vector3(0f, 0.1f, 0f), new Vector3(0.08f, 0.01f, 15f), white, false);
        foreach (int s in new[] { -1, 1 })
        {
            Cylinder(k, "Hoop Post", new Vector3(s * 14.6f, 1.6f, 0f), 0.08f, 3.2f, steel);
            Box(k, "Backboard", new Vector3(s * 13.9f, 3.25f, 0f), new Vector3(0.05f, 1.05f, 1.8f), white, false);
            Cylinder(k, "Hoop", new Vector3(s * 13.6f, 3.05f, 0f), 0.23f, 0.02f, orange);
        }
    }

    private static float Ground(float x, float z)
    {
        RaycastHit hit;
        Physics.SyncTransforms();
        if (Physics.Raycast(new Vector3(x, 30f, z), Vector3.down, out hit, 60f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            return hit.point.y < 1f ? hit.point.y : 0f;
        return 0f;
    }

    public static float SandY(float z, float x)
    {
        float top = OceanZ - 13.9f, depthIn = top - z;
        return 0.02f - depthIn * 0.024f - Mathf.Max(0f, depthIn - 18f) * 0.03f + Mathf.Sin(x * 0.07f) * 0.08f * Mathf.Clamp01(depthIn / 8f);
    }

    // ------------------------------------------------------------------ street furniture

    private static void StreetFurniture()
    {
        var group = Group("Bins, Lanterns and Trees");
        GameObject lantern = GameObject.Find("Warm LED Street Lantern");
        List<GameObject> trees = TreeTemplates();
        Material binGreen = Lit(new Color(0.12f, 0.25f, 0.16f), 0.3f, 0.35f), binBlack = Lit(new Color(0.05f, 0.05f, 0.05f), 0.2f, 0.3f);
        Material binBlue = Lit(new Color(0.1f, 0.25f, 0.55f), 0f, 0.4f);
        var random = new System.Random(77);
        int bins = 0;
        foreach (Street s in Streets)
        {
            bool isNew = s.from < -141f || s.to > 141f || s.centre <= OceanZ + 1f || (!s.eastWest && s.to <= -59f);
            // One pair of bins per street, half way along it (tried a little either side if the spot is taken).
            int placedHere = bins;
            float mid = (s.from + s.to) * 0.5f;
            foreach (float shift in new[] { 0f, 9f, -9f, 18f, -18f, 30f, -30f })
            {
                if (bins > placedHere || NearJunction(s, mid + shift, 16f)) continue;
                TryBin(group, s, mid + shift, s.centre > 0f ? 1 : -1, binGreen, binBlack, binBlue, random, ref bins, false);
            }
            for (float a = s.from + 10f; a < s.to - 10f; a += 26f)
            {
                if (NearJunction(s, a, 16f)) continue;
                for (int side = -1; side <= 1; side += 2)
                {
                    if (s.eastWest && Mathf.Approximately(s.centre, OceanZ) && side < 0) continue;
                    if (!isNew) continue;
                    if (lantern != null && ((int)(a / 26f) % 2 == 0)) Place(lantern, group, s, a + 6f, side, 7.65f, true);
                    else if (trees.Count > 0) Place(TreeAt(trees, StreetPoint(s, a + 6f, side * 8.6f)), group, s, a + 6f, side, 8.6f, false);
                }
            }
        }
        Physics.SyncTransforms();
        LightGaps(group, lantern);
        Debug.Log("[Test Drive] Street furniture: " + bins + " bins.");
    }

    private static bool NearJunction(Street s, float along, float d)
    {
        foreach (Vector2 j in Junctions)
        {
            Vector2 p = s.eastWest ? new Vector2(along, s.centre) : new Vector2(s.centre, along);
            if ((p - j).sqrMagnitude < d * d) return true;
        }
        return false;
    }

    /// <summary>
    /// The scene's street trees, already replaced by generated ones (<see cref="TestDriveTrees"/>: three oak models at
    /// several sizes and turns), in a fixed order. The new streets and the parks copy them, picked by position, so the
    /// trees vary along a street and stay the same from run to run.
    /// </summary>
    private static List<GameObject> TreeTemplates()
    {
        var list = new List<GameObject>();
        foreach (Transform t in Object.FindObjectsByType<Transform>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            if (t.name == "Street Tree" && t.Find("Generated Tree") != null) list.Add(t.gameObject);
        list.Sort((a, b) =>
        {
            Vector3 p = a.transform.position, q = b.transform.position;
            return p.x != q.x ? p.x.CompareTo(q.x) : p.z.CompareTo(q.z);
        });
        return list;
    }

    private static GameObject TreeAt(List<GameObject> templates, Vector3 p)
    {
        uint hash = (uint)(Mathf.RoundToInt(p.x * 3.1f) * 73856093) ^ (uint)(Mathf.RoundToInt(p.z * 2.3f) * 19349663);
        return templates[(int)(hash % (uint)templates.Count)];
    }

    private static Vector3 StreetPoint(Street s, float along, float lateral)
    {
        return s.eastWest ? new Vector3(along, 0f, s.centre + lateral) : new Vector3(s.centre + lateral, 0f, along);
    }

    /// <summary>Every walker's route in the scene (and the promenade lines), so street furniture stays off them.</summary>
    private static void CollectWalkLines()
    {
        FieldInfo f = typeof(ExteriorPedestrianAgent).GetField("waypoints", BindingFlags.Instance | BindingFlags.NonPublic);
        if (f != null)
            foreach (ExteriorPedestrianAgent w in Object.FindObjectsByType<ExteriorPedestrianAgent>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                var path = f.GetValue(w) as Transform[];
                if (path == null || path.Length < 2) continue;
                var line = new Vector3[path.Length + 1];
                for (int i = 0; i <= path.Length; i++) line[i] = path[i % path.Length] != null ? path[i % path.Length].position : Vector3.zero;
                walkLines.Add(line);
            }
        float x = OuterX - 20f;
        foreach (float lateral in new[] { WalkInner, WalkOuter, -WalkInner, -WalkOuter })
            walkLines.Add(new[] { new Vector3(-x, 0f, OceanZ + lateral), new Vector3(x, 0f, OceanZ + lateral) });
    }

    public static bool OnWalkLine(Vector3 p, float clearance)
    {
        foreach (Vector3[] line in walkLines)
            for (int i = 0; i + 1 < line.Length; i++)
            {
                Vector3 a = line[i], b = line[i + 1];
                Vector3 ab = new Vector3(b.x - a.x, 0f, b.z - a.z), ap = new Vector3(p.x - a.x, 0f, p.z - a.z);
                float t = ab.sqrMagnitude > 1e-4f ? Mathf.Clamp01(Vector3.Dot(ap, ab) / ab.sqrMagnitude) : 0f;
                if ((ap - ab * t).sqrMagnitude < clearance * clearance) return true;
            }
        return false;
    }

    private static bool Place(GameObject template, Transform parent, Street s, float along, int side, float lateral, bool faceRoad)
    {
        Vector3 p = StreetPoint(s, along, side * lateral);
        if (!Free(p, 0.6f) || OnWalkLine(p, 1.3f)) return false;
        GameObject copy = Object.Instantiate(template, parent);
        copy.transform.position = new Vector3(p.x, template.transform.position.y, p.z);
        // The lantern's arm reaches along its +Z: turn it over the carriageway.
        Vector3 toRoad = s.eastWest ? new Vector3(0f, 0f, -side) : new Vector3(-side, 0f, 0f);
        copy.transform.rotation = faceRoad ? Quaternion.LookRotation(toRoad, Vector3.up) : Quaternion.Euler(0f, along * 37f % 360f, 0f);
        return true;
    }

    /// <summary>
    /// Every street side lit at night: along each side of every street (the original ones, the outer avenue sections
    /// and both sides of Ocean Drive, whose promenade side has no lamps of its own), a lantern at least every 30 m on a
    /// PC and every 40 m on the Quest. A sweep along each side keeps the lanterns already there (scene, first pass) and
    /// adds one as far along as the limit allows wherever the next lantern is too far, kept 11 m off the junctions.
    /// Logs, per street side, the lanterns within 12 m of its lantern line and the largest gap between them.
    /// </summary>
    private static void LightGaps(Transform parent, GameObject lantern)
    {
        if (lantern == null) return;
        var lamps = new List<Vector3>();
        foreach (Transform t in Object.FindObjectsByType<Transform>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            if (t.name.StartsWith("Warm LED Street Lantern", System.StringComparison.Ordinal)) lamps.Add(t.position);
        float maxGap = quest ? 40f : 30f;
        int added = 0, failed = 0;
        float worst = 0f;
        string worstWhere = "none";
        var log = new System.Text.StringBuilder();
        foreach (Street s in Streets)
            for (int side = -1; side <= 1; side += 2)
            {
                List<float> on = LanternSide(s, side, lamps);
                float last = s.from - 6f;
                int i = 0, guard = 0;
                while (guard++ < 200)
                {
                    while (i < on.Count && on[i] <= last + 0.5f) i++;
                    float limit = last + maxGap - 3f;
                    if (i < on.Count && on[i] <= limit) { last = on[i]; continue; }
                    if (limit >= s.to + 6f - 3f || last >= s.to - 8f) break;
                    bool placed = false;
                    for (float c = Mathf.Min(limit, s.to - 8f); c > last + 8f; c -= 2f)
                    {
                        if (NearJunction(s, c, 11f)) continue;
                        if (!Place(lantern, parent, s, c, side, 7.65f, true)) continue;
                        Vector3 p = StreetPoint(s, c, side * 7.65f);
                        lamps.Add(p);
                        on.Add(c);
                        on.Sort();
                        added++;
                        last = c;
                        placed = true;
                        break;
                    }
                    if (!placed) { failed++; last = limit; }
                }
                // The log: lanterns on this side and the largest gap between them (junctions are lit by the cross street).
                on = LanternSide(s, side, lamps);
                float gap = 0f;
                for (int k = 1; k < on.Count; k++) gap = Mathf.Max(gap, on[k] - on[k - 1]);
                float ends = on.Count > 0 ? Mathf.Max(on[0] - s.from, s.to - on[on.Count - 1]) : s.to - s.from;
                string where = (s.eastWest ? "z " + s.centre.ToString("0") + " x " : "x " + s.centre.ToString("0") + " z ") + s.from.ToString("0") + ".." + s.to.ToString("0") +
                               " side " + (s.eastWest ? (side > 0 ? "N" : "S") : (side > 0 ? "E" : "W"));
                log.Append("\n  ").Append(where).Append(": ").Append(on.Count).Append(" lanterns, largest gap ").Append(gap.ToString("0.0")).Append(" m, ends ").Append(ends.ToString("0.0")).Append(" m");
                if (gap > worst) { worst = gap; worstWhere = where; }
            }
        Debug.Log("[Test Drive] Street lighting (" + (quest ? "Quest" : "PC") + ", limit " + maxGap.ToString("0") + " m): " + added + " lanterns added, " + failed +
                  " stretches without room; largest gap " + worst.ToString("0.0") + " m (" + worstWhere + ")" + (worst > maxGap ? " OVER THE LIMIT" : "") + "." + log);
    }

    /// <summary>The positions along the street of the lanterns on one side (within 12 m of its lantern line), sorted.</summary>
    private static List<float> LanternSide(Street s, int side, List<Vector3> lamps)
    {
        var on = new List<float>();
        foreach (Vector3 l in lamps)
        {
            float lateral = (s.eastWest ? l.z : l.x) - s.centre, along = s.eastWest ? l.x : l.z;
            if (Mathf.Abs(lateral - side * 7.65f) > 12f || lateral * side < 1f) continue;
            if (along < s.from - 2f || along > s.to + 2f) continue;
            on.Add(along);
        }
        on.Sort();
        return on;
    }

    private static Material binGreenMat, binBlueMat, binBlackMat, binGreyMat, binWhiteMat;

    private static void BinMaterials()
    {
        if (binGreenMat != null) return;
        binGreenMat = Lit(new Color(0.07f, 0.22f, 0.13f), 0.55f, 0.55f);   // powder-coated park-department green
        binBlueMat = Lit(new Color(0.05f, 0.24f, 0.55f), 0.1f, 0.6f);      // recycling blue
        binBlackMat = Lit(new Color(0.035f, 0.035f, 0.04f), 0.3f, 0.45f);
        binGreyMat = Lit(new Color(0.35f, 0.36f, 0.37f), 0.85f, 0.6f);
        binWhiteMat = Lit(new Color(0.92f, 0.92f, 0.9f), 0f, 0.5f);
    }

    private static void TryBin(Transform parent, Street s, float along, int side, Material green, Material black, Material blue, System.Random random, ref int count, bool promenade)
    {
        BinMaterials();
        // At the very kerb edge of the sidewalk (it runs 9.8-13.8 m from the centre line), clear of the walkers,
        // the shop doors and anything solid.
        float lateral = 10.2f;
        Vector3 p = StreetPoint(s, along, side * lateral);
        foreach (ShopDoor d in ShopDoors) if ((d.position - p).sqrMagnitude < 9f) return;
        if (!Free(p, 0.6f) || OnWalkLine(p, 1.2f)) return;
        Vector3 toRoad = s.eastWest ? new Vector3(0f, 0f, -side) : new Vector3(-side, 0f, 0f);
        var bin = new GameObject("Street Litter Bin").transform;
        bin.SetParent(parent, false);
        bin.position = p + Vector3.up * 0.055f;
        // Its label faces the sidewalk (away from the road), where people use it.
        bin.rotation = Quaternion.LookRotation(-toRoad, Vector3.up);
        WheelieBins(bin, random);
        count++;
    }

    /// <summary>A city litter bin: slatted steel drum, rim, domed lid with a mouth, base ring and a label.</summary>
    private static void RoundBin(Transform bin, Material body, string label)
    {
        Cylinder(bin, "Bin Base", new Vector3(0f, 0.03f, 0f), 0.31f, 0.06f, binBlackMat);
        Cylinder(bin, "Bin Liner", new Vector3(0f, 0.47f, 0f), 0.27f, 0.86f, binBlackMat);
        for (int i = 0; i < 18; i++)
        {
            float a = i / 18f * Mathf.PI * 2f;
            var slat = Box(bin, "Bin Slat", new Vector3(Mathf.Sin(a) * 0.29f, 0.47f, Mathf.Cos(a) * 0.29f), new Vector3(0.07f, 0.84f, 0.025f), body, false);
            slat.transform.localRotation = Quaternion.Euler(0f, a * Mathf.Rad2Deg, 0f);
        }
        Cylinder(bin, "Bin Band", new Vector3(0f, 0.2f, 0f), 0.305f, 0.05f, body);
        Cylinder(bin, "Bin Band", new Vector3(0f, 0.78f, 0f), 0.305f, 0.05f, body);
        Cylinder(bin, "Bin Rim", new Vector3(0f, 0.91f, 0f), 0.32f, 0.04f, binGreyMat);
        Cone(bin, "Bin Lid", new Vector3(0f, 0.93f, 0f), 0.32f, 0.16f, body);
        Box(bin, "Bin Mouth", new Vector3(0f, 0.98f, 0.2f), new Vector3(0.22f, 0.06f, 0.08f), binBlackMat, false);
        Box(bin, "Bin Plaque", new Vector3(0f, 0.55f, 0.305f), new Vector3(0.22f, 0.1f, 0.01f), binWhiteMat, false);
        Label(bin, label, new Vector3(0f, 0.55f, 0.312f), 0.2f, 0.08f, body == binBlueMat ? new Color(0.05f, 0.24f, 0.55f) : new Color(0.07f, 0.22f, 0.13f));
        var c = bin.gameObject.AddComponent<CapsuleCollider>();
        c.height = 1.1f; c.radius = 0.32f; c.center = new Vector3(0f, 0.55f, 0f);
    }

    /// <summary>A pair of 240-litre wheelie bins: trash (black or green lid) and recycling (blue), with handles and wheels.</summary>
    private static void WheelieBins(Transform bin, System.Random random)
    {
        Material[] bodies = { random.NextDouble() < 0.5 ? binBlackMat : binGreenMat, binBlueMat };
        for (int i = 0; i < 2; i++)
        {
            float x = (i - 0.5f) * 0.66f;
            Material body = bodies[i];
            // Slightly tapered body: a lower and an upper block.
            Box(bin, "Wheelie Bin Body", new Vector3(x, 0.32f, 0f), new Vector3(0.54f, 0.56f, 0.66f), body, false);
            Box(bin, "Wheelie Bin Body", new Vector3(x, 0.78f, 0.01f), new Vector3(0.58f, 0.4f, 0.7f), body, false);
            Box(bin, "Wheelie Bin Lid", new Vector3(x, 1.0f, 0.03f), new Vector3(0.62f, 0.045f, 0.76f), body, false);
            Box(bin, "Wheelie Bin Lid Lip", new Vector3(x, 0.975f, 0.4f), new Vector3(0.6f, 0.06f, 0.03f), body, false);
            Cylinder(bin, "Wheelie Bin Handle", new Vector3(x, 0.95f, -0.38f), 0.018f, 0.5f, binBlackMat).transform.localRotation = Quaternion.Euler(0f, 0f, 90f);
            Cylinder(bin, "Wheelie Bin Axle", new Vector3(x, 0.09f, -0.3f), 0.015f, 0.6f, binGreyMat).transform.localRotation = Quaternion.Euler(0f, 0f, 90f);
            foreach (float w in new[] { -0.26f, 0.26f })
                Cylinder(bin, "Wheelie Bin Wheel", new Vector3(x + w, 0.09f, -0.3f), 0.09f, 0.05f, binBlackMat).transform.localRotation = Quaternion.Euler(0f, 0f, 90f);
            Box(bin, "Wheelie Bin Label", new Vector3(x, 0.72f, 0.365f), new Vector3(0.3f, 0.14f, 0.01f), binWhiteMat, false);
            Label(bin, i == 1 ? "RECYCLE" : "TRASH", new Vector3(x, 0.72f, 0.372f), 0.28f, 0.1f, i == 1 ? new Color(0.05f, 0.24f, 0.55f) : new Color(0.1f, 0.1f, 0.1f));
        }
        BoxCollider col = bin.gameObject.AddComponent<BoxCollider>();
        col.center = new Vector3(0f, 0.52f, 0f);
        col.size = new Vector3(1.32f, 1.05f, 0.8f);
    }

    private static void Label(Transform parent, string text, Vector3 local, float width, float height, Color colour)
    {
        var go = new GameObject("Bin Label");
        go.transform.SetParent(parent, false);
        go.transform.localPosition = local;
        go.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);
        TextMeshPro tmp = go.AddComponent<TextMeshPro>();
        if (font != null) tmp.font = font;
        tmp.text = text;
        tmp.alignment = TextAlignmentOptions.Center;
        tmp.enableAutoSizing = true;
        tmp.fontSizeMin = 0.05f;
        tmp.fontSizeMax = 1f;
        tmp.fontStyle = FontStyles.Bold;
        tmp.color = colour;
        tmp.rectTransform.sizeDelta = new Vector2(width, height);
    }

    private static void Dumpster(Transform parent, Vector3 local, Quaternion rotation)
    {
        Material steel = Lit(new Color(0.1f, 0.3f, 0.2f), 0.4f, 0.3f), lid = Lit(new Color(0.08f, 0.08f, 0.08f), 0f, 0.2f);
        var d = new GameObject("Dumpster").transform;
        d.SetParent(parent, false);
        d.localPosition = local;
        d.localRotation = rotation;
        Box(d, "Dumpster Body", new Vector3(0f, 0.65f, 0f), new Vector3(1.9f, 1.2f, 1.25f), steel, true);
        Box(d, "Dumpster Lid", new Vector3(0f, 1.3f, -0.05f), new Vector3(1.95f, 0.08f, 1.3f), lid, false).transform.localRotation = Quaternion.Euler(-6f, 0f, 0f);
    }

    /// <summary>Nothing solid at the spot, except ground.</summary>
    public static bool Free(Vector3 p, float radius)
    {
        Collider[] around = Physics.OverlapCapsule(p + Vector3.up * (radius + 0.15f), p + Vector3.up * 2.2f, radius, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        foreach (Collider c in around)
        {
            string n = c.name;
            if (n.Contains("Ground") || n.Contains("Asphalt") || n.Contains("Sidewalk") || n.Contains("Sand") || n.Contains("Plaza") || n.Contains("Paving")) continue;
            if (c is CharacterController) continue;
            return false;
        }
        return true;
    }

    private static bool InTree(Transform t)
    {
        for (; t != null; t = t.parent) if (t.name == "Street Tree") return true;
        return false;
    }

    /// <summary>Static batching for everything built here that never moves, except the shop windows (their shader
    /// works in each pane's own space) and the signs (TextMeshPro keeps its own mesh).</summary>
    private static void Batch(Transform top)
    {
        var list = new List<GameObject>();
        foreach (MeshRenderer r in top.GetComponentsInChildren<MeshRenderer>(true))
        {
            string n = r.name;
            if (n == "Storefront Reflective Glazing" || n == "Shop Entrance Glass" || n == "Shop Sign" || n == "Sea" || n == "Facade Mass" || n == "Entrance Door Pull" || r.GetComponent<TextMeshPro>() != null) continue;
            if (r.GetComponentInParent<TestDriveBirds>() != null) continue;
            if (r.GetComponentInParent<Light>() != null || r.transform.parent != null && r.transform.parent.GetComponentInChildren<Light>() != null) continue;
            if (r.GetComponent<MeshFilter>() == null) continue;
            if (r.GetComponentInParent<Transform>() != null && InTree(r.transform)) continue;
            if (!r.GetComponent<MeshFilter>().sharedMesh || !r.GetComponent<MeshFilter>().sharedMesh.isReadable) continue;
            list.Add(r.gameObject);
        }
        if (list.Count > 0) StaticBatchingUtility.Combine(list.ToArray(), top.gameObject);
    }

    // ------------------------------------------------------------------ benches and seats

    /// <summary>
    /// A seat people can sit on (<see cref="TestDrivePeople"/>). back: the middle of the seat surface's back edge (world);
    /// facing: where a sitter looks (horizontal, out from the back rest); along: the seat's length (horizontal, a sitter's
    /// right); halfLength and depth: the usable seat; groundY: where the feet rest; backRestLean: the back rest's lean
    /// from the vertical in degrees, or -1 without a back rest.
    /// </summary>
    public struct Seat
    {
        public Vector3 back, facing, along;
        public float halfLength, depth, groundY, backRestLean;
        public string kind;
        public bool HasBackRest => backRestLean >= 0f;
    }

    /// <summary>Every seat in the city: the park benches, the forecourt's benches and the bus shelters' benches.</summary>
    public static readonly List<Seat> Seats = new List<Seat>();

    /// <summary>The park bench, in its own space (origin on the ground under the middle of the seat, +z the way a sitter
    /// faces): 1.8 m long, the seat surface 0.45 m up from z +0.2 back to z -0.22, the back rest leaning 14 degrees.</summary>
    public const float BenchLength = 1.8f, BenchSeatHeight = 0.45f, BenchSeatFront = 0.2f, BenchSeatDepth = 0.42f, BenchBackLean = 14f;
    private const float BenchFrameX = 0.72f;
    private static Mesh benchWoodMesh, benchFrameMesh;
    private static Material benchWood, benchFrame;

    private static void ResetBenchStatics()
    {
        Seats.Clear();
        benchWoodMesh = benchFrameMesh = null;
        benchWood = benchFrame = null;
    }

    /// <summary>Forgets the seats within <paramref name="radius"/> of p (for a bench another part rebuilds and registers again).</summary>
    public static void RemoveSeatsNear(Vector3 p, float radius)
    {
        Seats.RemoveAll(s => new Vector2(s.back.x - p.x, s.back.z - p.z).sqrMagnitude < radius * radius);
    }

    private static Vector3 FlatDir(Vector3 v)
    {
        v.y = 0f;
        return v.sqrMagnitude > 1e-8f ? v.normalized : Vector3.forward;
    }

    /// <summary>The ground under a bench spot: the first surface below 1.5 m above the expected height, if it is within
    /// 0.4 m of it (else the expected height).</summary>
    private static float BenchGround(Vector3 p, float expected)
    {
        Physics.SyncTransforms();
        if (Physics.Raycast(new Vector3(p.x, expected + 1.5f, p.z), Vector3.down, out RaycastHit hit, 3f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) &&
            Mathf.Abs(hit.point.y - expected) < 0.4f)
            return hit.point.y;
        return expected;
    }

    /// <summary>
    /// The scene's own benches were a stack of four slats in two rows (0.44-0.79 m up) with no seat to sit on, and the
    /// sitters' hips ended up between the slats: each is replaced by the park bench where it stood.
    /// </summary>
    private static void SceneBenches()
    {
        var old = new List<Transform>();
        foreach (Transform t in Object.FindObjectsByType<Transform>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            if (t.name == "Street Bench" && t.Find("Oak Bench Slat") != null) old.Add(t);
        foreach (Transform t in old)
        {
            Vector3 p = t.position;
            Quaternion yaw = Quaternion.Euler(0f, t.eulerAngles.y, 0f);
            t.gameObject.SetActive(false);
            BuildBench(t.parent, new Vector3(p.x, BenchGround(p, p.y - 0.05f), p.z), yaw, "forecourt bench");
        }
    }

    /// <summary>
    /// A park bench standing on <paramref name="ground"/>: four seat slats, three back slats on the 14 degree lean, two
    /// cast side frames (two shared meshes, so every bench is two renderers); one box collider round the whole bench (a
    /// car hits it, the walkers step round it); and its seat in <see cref="Seats"/>.
    /// </summary>
    public static Transform BuildBench(Transform parent, Vector3 ground, Quaternion rotation, string kind)
    {
        if (benchWoodMesh == null || benchFrameMesh == null) BenchMeshes();
        if (benchWood == null) benchWood = Resources.Load<Material>("TestDrive/CitySurfaces/Bench_Wood") ?? Lit(new Color(0.45f, 0.3f, 0.18f), 0f, 0.3f);
        if (benchFrame == null) benchFrame = Resources.Load<Material>("TestDrive/CitySurfaces/Luminaire_Dark") ?? Lit(new Color(0.08f, 0.09f, 0.1f), 0.6f, 0.45f);
        var bench = new GameObject("Street Bench").transform;
        bench.SetParent(parent, false);
        bench.SetPositionAndRotation(ground, rotation);
        Vector3 lossy = parent != null ? parent.lossyScale : Vector3.one;
        if (Mathf.Abs(lossy.x - 1f) > 1e-3f && lossy.x > 1e-4f) bench.localScale = Vector3.one / lossy.x;
        foreach (bool wood in new[] { true, false })
        {
            var go = new GameObject(wood ? "Bench Slats" : "Bench Frame");
            go.transform.SetParent(bench, false);
            go.AddComponent<MeshFilter>().sharedMesh = wood ? benchWoodMesh : benchFrameMesh;
            MeshRenderer r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = wood ? benchWood : benchFrame;
            r.shadowCastingMode = quest ? UnityEngine.Rendering.ShadowCastingMode.Off : UnityEngine.Rendering.ShadowCastingMode.On;
            go.isStatic = true;
        }
        BoxCollider c = bench.gameObject.AddComponent<BoxCollider>();
        c.center = new Vector3(0f, 0.42f, -0.07f);
        c.size = new Vector3(BenchLength, 0.84f, 0.56f);
        bench.gameObject.isStatic = true;
        Seats.Add(new Seat
        {
            back = ground + rotation * new Vector3(0f, BenchSeatHeight, BenchSeatFront - BenchSeatDepth),
            facing = FlatDir(rotation * Vector3.forward), along = FlatDir(rotation * Vector3.right),
            halfLength = BenchLength * 0.5f - 0.05f, depth = BenchSeatDepth, groundY = ground.y, backRestLean = BenchBackLean, kind = kind
        });
        return bench;
    }

    private static void BenchMeshes()
    {
        var wood = new TestDriveMeshBuilder();
        var frame = new TestDriveMeshBuilder();
        // Seat: four 35 mm slats with 14 mm gaps, the top at the seat height.
        const float gap = 0.014f;
        float slat = (BenchSeatDepth - 3f * gap) / 4f;
        for (int i = 0; i < 4; i++)
            wood.Box(new Vector3(0f, BenchSeatHeight - 0.0175f, BenchSeatFront - slat * 0.5f - i * (slat + gap)), new Vector3(BenchLength, 0.035f, slat));
        // Back rest: three 30 mm slats on the lean, from 6 cm above the seat's back edge; their front face is the rest's surface.
        Quaternion lean = Quaternion.Euler(-BenchBackLean, 0f, 0f);
        Vector3 up = lean * Vector3.up, front = lean * Vector3.forward;
        Vector3 edge = new Vector3(0f, BenchSeatHeight, BenchSeatFront - BenchSeatDepth);
        for (int j = 0; j < 3; j++)
        {
            wood.M = Matrix4x4.TRS(edge + up * (0.1f + j * 0.115f) - front * 0.015f, lean, Vector3.one);
            wood.Box(Vector3.zero, new Vector3(BenchLength, 0.085f, 0.03f));
        }
        // Side frames: front and rear legs, the seat rail, the back support behind the back slats, a foot rail.
        foreach (float x in new[] { -BenchFrameX, BenchFrameX })
        {
            frame.M = Matrix4x4.identity;
            frame.Box(new Vector3(x, 0.2075f, BenchSeatFront - 0.04f), new Vector3(0.05f, 0.415f, 0.045f));
            frame.Box(new Vector3(x, 0.2075f, BenchSeatFront - BenchSeatDepth + 0.01f), new Vector3(0.05f, 0.415f, 0.045f));
            frame.Box(new Vector3(x, 0.395f, BenchSeatFront - BenchSeatDepth * 0.5f), new Vector3(0.05f, 0.04f, BenchSeatDepth + 0.02f));
            frame.Box(new Vector3(x, 0.012f, BenchSeatFront - BenchSeatDepth * 0.5f), new Vector3(0.06f, 0.024f, BenchSeatDepth + 0.06f));
            frame.M = Matrix4x4.TRS(new Vector3(x, edge.y, edge.z) + up * 0.21f - front * 0.045f, lean, Vector3.one);
            frame.Box(Vector3.zero, new Vector3(0.05f, 0.44f, 0.03f));
        }
        // The wood's grain along the slats (the box faces run u along their first edge).
        for (int i = 0; i < wood.Uvs.Count; i++) wood.Uvs[i] = new Vector2(wood.Uvs[i].y, wood.Uvs[i].x);
        benchWoodMesh = wood.ToMesh("Park Bench Slats");
        benchFrameMesh = frame.ToMesh("Park Bench Frame");
    }

    // ------------------------------------------------------------------ primitives

    private static Transform Group(string name)
    {
        var t = new GameObject(name).transform;
        t.SetParent(root, false);
        return t;
    }

    private static GameObject Box(Transform parent, string name, Vector3 local, Vector3 size, Material material, bool collider)
    {
        GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        go.name = name;
        if (!collider) Object.Destroy(go.GetComponent<Collider>());
        go.transform.SetParent(parent, false);
        go.transform.localPosition = local;
        go.transform.localScale = size;
        Renderer renderer = go.GetComponent<Renderer>();
        renderer.sharedMaterial = material;
        // Flat slabs (roads, sidewalks, markings, lawns) cast no shadow worth its cost.
        if (size.y < 0.1f) renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        go.isStatic = true;
        return go;
    }

    private static GameObject Cylinder(Transform parent, string name, Vector3 local, float radius, float height, Material material)
    {
        GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        go.name = name;
        Object.Destroy(go.GetComponent<Collider>());
        go.transform.SetParent(parent, false);
        go.transform.localPosition = local;
        go.transform.localScale = new Vector3(radius * 2f, height * 0.5f, radius * 2f);
        go.GetComponent<Renderer>().sharedMaterial = material;
        return go;
    }

    private static Mesh coneMesh;

    private static GameObject Cone(Transform parent, string name, Vector3 local, float radius, float height, Material material)
    {
        if (coneMesh == null)
        {
            // Outer surface and underside with their own vertices and normals (a two-sided cone on shared vertices
            // has normals that cancel to zero, which lights as NaN and blooms into white blobs).
            coneMesh = new Mesh { name = "Cone" };
            int n = 24;
            var v = new List<Vector3>();
            var nm = new List<Vector3>();
            var tri = new List<int>();
            for (int i = 0; i < n; i++)
            {
                float a0 = i / (float)n * Mathf.PI * 2f, a1 = (i + 1) / (float)n * Mathf.PI * 2f, am = (a0 + a1) * 0.5f;
                Vector3 r0 = new Vector3(Mathf.Cos(a0), 0f, Mathf.Sin(a0)), r1 = new Vector3(Mathf.Cos(a1), 0f, Mathf.Sin(a1));
                Vector3 n0 = new Vector3(r0.x, 0.6f, r0.z).normalized, n1 = new Vector3(r1.x, 0.6f, r1.z).normalized, nmid = new Vector3(Mathf.Cos(am), 0.6f, Mathf.Sin(am)).normalized;
                int k = v.Count;
                v.Add(Vector3.up); nm.Add(nmid);
                v.Add(r0); nm.Add(n0);
                v.Add(r1); nm.Add(n1);
                tri.Add(k); tri.Add(k + 2); tri.Add(k + 1);
                k = v.Count;
                v.Add(Vector3.up * 0.02f); nm.Add(Vector3.down);
                v.Add(r0); nm.Add(Vector3.down);
                v.Add(r1); nm.Add(Vector3.down);
                tri.Add(k); tri.Add(k + 1); tri.Add(k + 2);
            }
            coneMesh.SetVertices(v); coneMesh.SetNormals(nm); coneMesh.SetTriangles(tri, 0); coneMesh.RecalculateBounds();
        }
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = local;
        go.transform.localScale = new Vector3(radius, height, radius);
        go.AddComponent<MeshFilter>().sharedMesh = coneMesh;
        go.AddComponent<MeshRenderer>().sharedMaterial = material;
        return go;
    }
}
