using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

/// <summary>
/// Crash-structure kits for the cars without internals of their own (M4, E30, Tesla; P7 I6-lite): what a real front
/// crash shows behind a torn bumper cover. Build step 'P7 crash kit' (350) takes the hero car's own parts from the
/// showroom original (the rear impact beam and crash boxes turned to the front, the condenser and radiator cores, the
/// fan shroud and rotors) and places them by measurement: rays from inside the car find the bumper cover's inner
/// surface, the beam sits 3 cm behind it at 85 % of its width, the crash boxes run back on the lattice's rail lines to
/// 0.30 m behind the front face, and the radiator stack stands 5 cm behind them, sized to the opening. The E30 gets an
/// inline-4 proxy (bevelled block, ribbed valve cover, plenum, air box and the hero car's pulleys, alternator and
/// starter) so an opened bonnet never shows a void; the Tesla keeps its frunk. Everything is merged per material into
/// darkened copies, hidden until the nose opens, and embedded in the crash lattice (the beam and crash boxes fold).
/// </summary>
[DisallowMultipleComponent]
public sealed class TestDriveCrashKit : MonoBehaviour
{
    private const string Log = "[Test Drive] ";

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Register() => TestDriveCarBuilder.AddBuildStep("P7 crash kit", 350, BuildStep);

    public static TestDriveCrashKit Of(Transform car) => car != null && car.TryGetComponent(out TestDriveCrashKit k) ? k : null;

    // ------------------------------------------------------------------ the hero car's parts, in its internals frame

    private sealed class Source
    {
        public readonly List<Mesh> Meshes = new List<Mesh>();
        public readonly List<Matrix4x4> ToFrame = new List<Matrix4x4>();
        public readonly List<Material[]> Materials = new List<Material[]>();
        public Bounds Bounds;
        public bool Valid;
    }

    private static readonly string[] SourceIds =
    {
        "structure.rear-crash.beam", "structure.rear-crash.crash-box-left", "cooling.ac-circuit.condenser.core",
        "cooling.radiator-module.radiator", "cooling.radiator-module.fans", "cooling.belt-drive.crank-pulley",
        "cooling.coolant-circuit.water-pump.pulley", "electrical.charging-starting.alternator", "electrical.charging-starting.starter"
    };

    private static Dictionary<string, Source> Sources(Transform exclude, bool quest, out Material dark, out Material metal, out Material black)
    {
        dark = metal = black = null;
        Transform original = TestDriveCarBay.FindOriginal(exclude);
        Transform frame = original != null ? original.Find("Internals") : null;
        var found = new Dictionary<string, Source>();
        if (frame == null) return found;
        Matrix4x4 toFrame = frame.worldToLocalMatrix;
        foreach (CarPartInfo info in frame.GetComponentsInChildren<CarPartInfo>(true))
        {
            string id = info.id;
            if (string.IsNullOrEmpty(id) || Array.IndexOf(SourceIds, id) < 0) continue;
            var src = new Source();
            foreach (MeshRenderer r in info.GetComponentsInChildren<MeshRenderer>(true))
            {
                MeshFilter f = r.GetComponent<MeshFilter>();
                if (f == null || f.sharedMesh == null) continue;
                if (quest && IsFine(r.transform, info.transform)) continue;
                Matrix4x4 m = toFrame * r.transform.localToWorldMatrix;
                src.Meshes.Add(f.sharedMesh);
                src.ToFrame.Add(m);
                src.Materials.Add(r.sharedMaterials);
                Bounds b = TestDriveCarBay.CarBounds(m, f.sharedMesh.bounds);
                if (!src.Valid) { src.Bounds = b; src.Valid = true; }
                else src.Bounds.Encapsulate(b);
            }
            if (src.Valid) found[id] = src;
        }
        foreach (MeshRenderer r in frame.GetComponentsInChildren<MeshRenderer>(true))
            foreach (Material m in r.sharedMaterials)
            {
                if (m == null) continue;
                if (dark == null && m.name.StartsWith("CI_Iron_Cast", StringComparison.Ordinal)) dark = m;
                if (metal == null && m.name.StartsWith("CI_Aluminium_Cast", StringComparison.Ordinal)) metal = m;
                if (black == null && m.name.StartsWith("CI_Plastic_Black", StringComparison.Ordinal)) black = m;
            }
        return found;
    }

    private static bool IsFine(Transform t, Transform stop)
    {
        for (Transform p = t; p != null; p = p.parent)
        {
            if (p.TryGetComponent(out CarPartInfo i) && i.fineDetail) return true;
            if (p == stop) break;
        }
        return false;
    }

    // ------------------------------------------------------------------ state

    private Transform root;
    private TestDriveVehicle vehicle;
    private string carName = string.Empty;
    private readonly List<MeshRenderer> renderers = new List<MeshRenderer>();
    private readonly List<MeshRenderer> engineRenderers = new List<MeshRenderer>();
    private readonly List<Mesh> meshes = new List<Mesh>();
    private Transform engineNode;
    private Vector3 engineCentre, radiatorCentre;
    private Bounds engineBounds;
    private int triangles, engineTriangles;
    private MeshRenderer hiddenRadiator;
    private bool hiddenRadiatorWasEnabled;
    private bool revealed, engineShown, visible, engineVisible, anyRevealed;
    private TestDriveLattice lattice;
    private TestDriveDeform deform;
    private TestDriveCarParts parts;
    private TestDriveLampState lamps;
    private Action<TestDriveLattice> steppedHandler;
    private Action<Renderer, Vector3, int> tornHandler;
    private Action<TestDriveVehicle> repairHandler;
    private bool bound, engineBound;
    private TestDriveLatticeCoord engineCoord;
    private float3 engineRestEval;
    private quaternion engineRestRotInv;
    private float nextPoll, frontZ, halfLength;
    private bool quest;

    public bool Revealed => revealed;
    public bool EngineShown => engineShown;
    public bool HasEngine => engineNode != null;
    public int DrawsShown => (revealed ? renderers.Count : 0) + (engineShown ? engineRenderers.Count : 0);
    public int TrianglesShown => (revealed ? triangles : 0) + (engineShown ? engineTriangles : 0);
    /// <summary>The radiator stack's rest centre in car space.</summary>
    public Vector3 RadiatorRest => radiatorCentre;
    /// <summary>Where the engine (proxy or lattice engine box) sits now, car space.</summary>
    public Vector3 EnginePosition => engineNode != null ? engineNode.localPosition : engineCentre;

    /// <summary>The radiator stack's current centre (it is embedded in the lattice, so it moves with the structure).</summary>
    public Vector3 RadiatorPosition
    {
        get
        {
            if (lattice == null || !lattice.Ready) return radiatorCentre;
            float3 p = radiatorCentre;
            if (!lattice.Locate(p, 0, out TestDriveLatticeCoord c)) return radiatorCentre;
            // displacement only: the rest evaluation of an extrapolated point is not the point itself
            float3 now = lattice.Evaluate(c);
            float3 rest = RestEval(c);
            float3 r = p + now - rest;
            return math.all(math.isfinite(r)) ? (Vector3)r : radiatorCentre;
        }
    }

    private float3 RestEval(TestDriveLatticeCoord c)
    {
        int o = c.Cell * 8;
        float3 uvw = c.Uvw;
        float3 r = float3.zero;
        for (int k = 0; k < 8; k++)
        {
            float wx = (k & 1) != 0 ? uvw.x : 1f - uvw.x;
            float wy = (k & 2) != 0 ? uvw.y : 1f - uvw.y;
            float wz = (k & 4) != 0 ? uvw.z : 1f - uvw.z;
            r += wx * wy * wz * lattice.RestNodes[lattice.CellCorners[o + k]];
        }
        return r;
    }

    // ------------------------------------------------------------------ build

    private static void BuildStep(TestDriveCarBuildInfo info)
    {
        if (info.Root == null || info.Vehicle == null || info.Model == null) return;
        if (info.Model.Find("Internals") != null) return;            // the Concept shows its own bay
        try
        {
            var kit = info.Root.gameObject.AddComponent<TestDriveCrashKit>();
            if (!kit.Build(info)) Destroy(kit);
        }
        catch (Exception e) { Debug.LogException(e); }
    }

    private bool Build(TestDriveCarBuildInfo info)
    {
        float t0 = Time.realtimeSinceStartup;
        root = info.Root;
        vehicle = info.Vehicle;
        quest = TestDriveCarBay.QuestNow;
        carName = vehicle.Profile != null ? vehicle.Profile.DisplayName : root.name;
        string key = vehicle.Profile != null ? vehicle.Profile.Key : string.Empty;
        frontZ = info.FrontZ;
        halfLength = vehicle.HalfLength;
        Dictionary<string, Source> src = Sources(root, quest, out Material darkSrc, out Material metalSrc, out Material blackSrc);
        if (!src.ContainsKey("structure.rear-crash.beam"))
        {
            Debug.LogWarning(Log + carName + ": crash kit: the hero car's crash structure was not found; no kit");
            return false;
        }

        // measurements: the front face, the bumper cover's inner surface, the rail lines
        float zFront = info.Body.max.z;
        float skinX = Mathf.Max(0.5f, vehicle.HalfWidth);
        float railX = Mathf.Min(0.5f, 0.28f * skinX * 2f);
        float sillY = info.WheelRadius * 0.62f;
        float beltY = info.BeltY > 0f ? info.BeltY : info.Body.max.y * 0.6f;
        float railY = Mathf.Clamp(0.45f, sillY + 0.1f, beltY - 0.1f);
        TestDriveCarParts p = root.GetComponent<TestDriveCarParts>();
        TestDriveCarParts.Part bumper = p != null ? p.Find(TestDriveCarParts.Kind.FrontBumper) : null;
        Bounds cover = new Bounds(new Vector3(0f, railY, zFront - 0.1f), new Vector3(skinX * 1.8f, 0.4f, 0.2f));
        if (bumper != null) cover = new Bounds(bumper.origin + bumper.localBox.center, bumper.localBox.size);
        int hits = 0;
        float inner = float.PositiveInfinity;
        if (bumper != null)
        {
            Matrix4x4 toRoot = root.worldToLocalMatrix;
            var filters = bumper.node.GetComponentsInChildren<MeshFilter>(true);
            float startZ = Mathf.Min(cover.min.z, zFront - 0.35f) - 0.05f;
            // 5 x 3 rays along +z from inside the car; each mesh is read once (a ray test per triangle)
            var origins = new Vector2[15];
            var best = new float[15];
            for (int ix = 0; ix < 5; ix++)
                for (int iy = 0; iy < 3; iy++)
                {
                    origins[ix * 3 + iy] = new Vector2(Mathf.Lerp(-0.6f, 0.6f, ix / 4f) * cover.extents.x,
                        Mathf.Lerp(cover.min.y + 0.25f * cover.size.y, cover.max.y - 0.2f * cover.size.y, iy / 2f));
                    best[ix * 3 + iy] = float.PositiveInfinity;
                }
            var vertices = new List<Vector3>();
            var tris = new List<int>();
            for (int f = 0; f < filters.Length; f++)
            {
                Mesh mesh = filters[f].sharedMesh;
                if (mesh == null || !mesh.isReadable) continue;
                Matrix4x4 toCar = toRoot * filters[f].transform.localToWorldMatrix;
                mesh.GetVertices(vertices);
                for (int v = 0; v < vertices.Count; v++) vertices[v] = toCar.MultiplyPoint3x4(vertices[v]);
                for (int sm = 0; sm < mesh.subMeshCount; sm++)
                {
                    if (mesh.GetTopology(sm) != MeshTopology.Triangles) continue;
                    mesh.GetTriangles(tris, sm);
                    for (int t = 0; t + 2 < tris.Count; t += 3)
                    {
                        Vector3 a = vertices[tris[t]], b = vertices[tris[t + 1]], c = vertices[tris[t + 2]];
                        float minX = Mathf.Min(a.x, Mathf.Min(b.x, c.x)), maxX = Mathf.Max(a.x, Mathf.Max(b.x, c.x));
                        float minY = Mathf.Min(a.y, Mathf.Min(b.y, c.y)), maxY = Mathf.Max(a.y, Mathf.Max(b.y, c.y));
                        for (int r = 0; r < 15; r++)
                        {
                            Vector2 o = origins[r];
                            if (o.x < minX || o.x > maxX || o.y < minY || o.y > maxY) continue;
                            // the triangle's z at (x, y), by barycentric coordinates in the xy plane
                            float d = (b.y - c.y) * (a.x - c.x) + (c.x - b.x) * (a.y - c.y);
                            if (Mathf.Abs(d) < 1e-9f) continue;
                            float l1 = ((b.y - c.y) * (o.x - c.x) + (c.x - b.x) * (o.y - c.y)) / d;
                            float l2 = ((c.y - a.y) * (o.x - c.x) + (a.x - c.x) * (o.y - c.y)) / d;
                            float l3 = 1f - l1 - l2;
                            if (l1 < 0f || l2 < 0f || l3 < 0f) continue;
                            float hz = l1 * a.z + l2 * b.z + l3 * c.z;
                            if (hz > startZ && hz < best[r]) best[r] = hz;
                        }
                    }
                }
            }
            for (int r = 0; r < 15; r++)
            {
                if (float.IsInfinity(best[r])) continue;
                hits++;
                inner = Mathf.Min(inner, best[r]);
            }
        }
        if (float.IsInfinity(inner)) inner = zFront - 0.06f;
        float innerWidth = Mathf.Min(cover.size.x, 2f * (skinX - 0.05f));

        // layout (car space)
        float beamFront = Mathf.Min(inner - 0.03f, zFront - 0.05f);
        float beamBack = Mathf.Min(zFront - 0.12f, beamFront - 0.07f);
        float boxEnd = Mathf.Min(zFront - 0.30f, beamBack - 0.12f);
        float stackFront = boxEnd - 0.05f;
        float openingW = Mathf.Max(0.5f, 2f * railX - 0.1f);
        float openingBottom = Mathf.Max(sillY + 0.05f, 0.22f);
        float openingTop = Mathf.Max(openingBottom + 0.25f, Mathf.Min(beltY - 0.12f, railY + 0.32f));
        float openingH = openingTop - openingBottom;

        var node = new GameObject("Kit - Front Structure").transform;
        node.SetParent(root, false);
        var members = new TestDriveCarBay.Merger();
        var stack = new TestDriveCarBay.Merger();
        Quaternion turn = Quaternion.Euler(0f, 180f, 0f);

        // beam: the rear impact beam turned to face forward, 85 % of the inner width
        Source beam = src["structure.rear-crash.beam"];
        Vector3 beamSize = new Vector3(0.85f * innerWidth, Mathf.Clamp(beam.Bounds.size.y, 0.08f, 0.14f), beamFront - beamBack);
        Place(members, beam, new Vector3(0f, railY, 0.5f * (beamFront + beamBack)), beamSize, turn);
        // crash boxes on the rail lines
        if (src.TryGetValue("structure.rear-crash.crash-box-left", out Source box))
        {
            Vector3 size = new Vector3(Mathf.Clamp(box.Bounds.size.x, 0.07f, 0.14f), Mathf.Clamp(box.Bounds.size.y, 0.07f, 0.14f), beamBack - boxEnd);
            Place(members, box, new Vector3(-railX, railY, 0.5f * (beamBack + boxEnd)), size, turn);
            Place(members, box, new Vector3(railX, railY, 0.5f * (beamBack + boxEnd)), size, Quaternion.identity * turn);
        }
        // the radiator stack: condenser, radiator, fans, 5 cm behind the crash boxes, sized to the opening
        float z = stackFront;
        if (src.TryGetValue("cooling.ac-circuit.condenser.core", out Source condenser))
        {
            float d = Mathf.Clamp(condenser.Bounds.size.z, 0.015f, 0.03f);
            Place(stack, condenser, new Vector3(0f, openingBottom + 0.5f * openingH, z - 0.5f * d), new Vector3(openingW, openingH, d), Quaternion.identity);
            z -= d + 0.01f;
        }
        float radFront = z;
        if (src.TryGetValue("cooling.radiator-module.radiator", out Source radiator))
        {
            float d = Mathf.Clamp(radiator.Bounds.size.z, 0.03f, 0.06f);
            Place(stack, radiator, new Vector3(0f, openingBottom + 0.5f * openingH, z - 0.5f * d), new Vector3(openingW, openingH * 0.95f, d), Quaternion.identity);
            z -= d + 0.005f;
        }
        radiatorCentre = new Vector3(0f, openingBottom + 0.5f * openingH, 0.5f * (stackFront + z));
        if (src.TryGetValue("cooling.radiator-module.fans", out Source fans))
        {
            float d = Mathf.Clamp(fans.Bounds.size.z, 0.05f, 0.1f);
            Place(stack, fans, new Vector3(0f, openingBottom + 0.5f * openingH, z - 0.5f * d), new Vector3(openingW * 0.95f, openingH * 0.9f, d), Quaternion.identity);
            z -= d;
        }
        bool shadows = !quest;
        int before = renderers.Count;
        members.Build(node, "Kit Members", shadows, renderers, meshes);
        int memberDraws = renderers.Count - before;
        for (int i = before; i < renderers.Count; i++)
            TestDriveDeform.AddEmbedded(root, renderers[i].GetComponent<MeshFilter>(), 0.05f, true);
        before = renderers.Count;
        stack.Build(node, "Kit Cooling Stack", shadows, renderers, meshes);
        for (int i = before; i < renderers.Count; i++)
            TestDriveDeform.AddEmbedded(root, renderers[i].GetComponent<MeshFilter>(), 0.09f, true);
        triangles = members.Triangles + stack.Triangles;

        // the E30's inline-4 proxy (the M4 keeps its own bay mesh, the Tesla its frunk)
        string engineNote = "none";
        if (key == "E30")
        {
            float blockFront = Mathf.Min(z - 0.06f, info.FrontZ + 0.25f);
            BuildEngineProxy(info, src, darkSrc, metalSrc, blackSrc, blockFront, beltY, shadows);
            engineNote = "inline-4 proxy " + engineRenderers.Count + " draws " + engineTriangles + " tris, block front z " + F(blockFront);
        }
        else if (key == "M4")
        {
            foreach (MeshRenderer r in info.Model.GetComponentsInChildren<MeshRenderer>(true))
                if (r.name == "Object_9") { hiddenRadiator = r; break; }
            engineNote = "own bay mesh kept" + (hiddenRadiator != null ? ", Object_9 radiator plane hidden once the kit shows" : "");
        }
        else if (vehicle.Profile != null && vehicle.Profile.IsElectric) engineNote = "electric: frunk kept";

        Debug.Log(Log + carName + ": crash kit built in " + F1((Time.realtimeSinceStartup - t0) * 1000f) + " ms: cover inner surface z " + F(inner) + " (" + hits +
                  " of 15 rays), front face z " + F(zFront) + ", beam " + F(beamSize.x) + " m wide z " + F(beamBack) + ".." + F(beamFront) +
                  ", crash boxes x +-" + F(railX) + " y " + F(railY) + " to z " + F(boxEnd) + ", radiator stack " + F(openingW) + " x " + F(openingH) +
                  " m from z " + F(stackFront) + "; " + memberDraws + " member draws + " + (renderers.Count - memberDraws) + " cooling draws, " +
                  triangles + " tris, embedded (fold 0.05 / 0.09); engine: " + engineNote);
        return true;
    }

    private static string F(float v) => v.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture);
    private static string F1(float v) => v.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Adds a source part fitted into a car-space box (centre, size) after a turn (180 deg about y for the rear
    /// parts brought to the front).</summary>
    private static void Place(TestDriveCarBay.Merger merger, Source s, Vector3 centre, Vector3 size, Quaternion turn)
    {
        Bounds b = s.Bounds;
        // the source box after the turn
        Vector3 turned = turn * b.size;
        turned = new Vector3(Mathf.Abs(turned.x), Mathf.Abs(turned.y), Mathf.Abs(turned.z));
        Vector3 scale = new Vector3(size.x / Mathf.Max(1e-3f, turned.x), size.y / Mathf.Max(1e-3f, turned.y), size.z / Mathf.Max(1e-3f, turned.z));
        Matrix4x4 fit = Matrix4x4.Translate(centre) * Matrix4x4.Scale(scale) * Matrix4x4.Rotate(turn) * Matrix4x4.Translate(-b.center);
        for (int i = 0; i < s.Meshes.Count; i++)
        {
            Material[] mats = s.Materials[i];
            Mesh mesh = s.Meshes[i];
            for (int sub = 0; sub < mesh.subMeshCount; sub++)
            {
                Material m = mats.Length > 0 ? mats[Mathf.Min(sub, mats.Length - 1)] : null;
                if (m == null) continue;
                merger.Add(mesh, sub, fit * s.ToFrame[i], TestDriveCarBay.BayMaterial(m));
            }
        }
    }

    // ------------------------------------------------------------------ E30 engine proxy

    private void BuildEngineProxy(TestDriveCarBuildInfo info, Dictionary<string, Source> src, Material darkSrc, Material metalSrc, Material blackSrc,
        float blockFront, float beltY, bool shadows)
    {
        // block 0.45 x 0.55 x 0.60 m; the top kept under the bonnet line
        float bottom = 0.28f;
        float top = Mathf.Min(bottom + 0.55f + 0.09f, beltY - 0.04f);
        float blockH = Mathf.Max(0.3f, top - 0.09f - bottom);
        float blockBack = blockFront - 0.60f;
        engineCentre = new Vector3(0f, bottom + 0.5f * blockH, 0.5f * (blockFront + blockBack));
        engineBounds = new Bounds(engineCentre, new Vector3(0.7f, blockH + 0.2f, 0.75f));
        engineBounds.Encapsulate(new Vector3(0f, engineCentre.y, blockFront + 0.15f));
        engineNode = new GameObject("Kit - Engine Proxy").transform;
        engineNode.SetParent(root, false);
        engineNode.localPosition = engineCentre;
        Material dark = TestDriveCarBay.Darken(darkSrc != null ? darkSrc : DefaultMaterial());
        Material metal = TestDriveCarBay.Darken(metalSrc != null ? metalSrc : DefaultMaterial());
        Material black = TestDriveCarBay.Darken(blackSrc != null ? blackSrc : DefaultMaterial());
        var merger = new TestDriveCarBay.Merger();
        Matrix4x4 toNode = Matrix4x4.Translate(-engineCentre);
        // block, a little tilted like the S14 (30 deg in the car; 0 here keeps it in the box)
        Mesh blockMesh = BevelBox(new Vector3(0.45f, blockH, 0.60f), 0.03f);
        merger.Add(blockMesh, 0, toNode * Matrix4x4.Translate(new Vector3(0f, bottom + 0.5f * blockH, 0.5f * (blockFront + blockBack))), dark);
        // ribbed valve cover
        float vcY = bottom + blockH;
        Mesh cover = BevelBox(new Vector3(0.36f, 0.06f, 0.56f), 0.015f);
        merger.Add(cover, 0, toNode * Matrix4x4.Translate(new Vector3(0f, vcY + 0.03f, engineCentre.z)), metal);
        Mesh rib = BevelBox(new Vector3(0.34f, 0.025f, 0.02f), 0.005f);
        for (int i = 0; i < 6; i++)
            merger.Add(rib, 0, toNode * Matrix4x4.Translate(new Vector3(0f, vcY + 0.07f, blockBack + 0.08f + i * 0.088f)), metal);
        // intake plenum along the left side, and its runners
        Mesh plenum = BevelBox(new Vector3(0.12f, 0.12f, 0.50f), 0.03f);
        merger.Add(plenum, 0, toNode * Matrix4x4.Translate(new Vector3(-0.33f, vcY - 0.06f, engineCentre.z)), metal);
        Mesh runner = BevelBox(new Vector3(0.12f, 0.045f, 0.045f), 0.01f);
        for (int i = 0; i < 4; i++)
            merger.Add(runner, 0, toNode * Matrix4x4.Translate(new Vector3(-0.25f, vcY - 0.12f, blockBack + 0.12f + i * 0.12f)), metal);
        // air box ahead of the plenum
        Mesh airBox = BevelBox(new Vector3(0.30f, 0.16f, 0.24f), 0.03f);
        merger.Add(airBox, 0, toNode * Matrix4x4.Translate(new Vector3(-0.30f, vcY - 0.02f, blockFront + 0.02f)), black);
        // the hero car's belt pulleys, alternator and starter
        AddDetail(merger, src, "cooling.belt-drive.crank-pulley", new Vector3(0f, bottom + 0.08f, blockFront + 0.03f), toNode);
        AddDetail(merger, src, "cooling.coolant-circuit.water-pump.pulley", new Vector3(0f, bottom + 0.30f, blockFront + 0.03f), toNode);
        AddDetail(merger, src, "electrical.charging-starting.alternator", new Vector3(0.30f, bottom + 0.30f, blockFront - 0.08f), toNode);
        AddDetail(merger, src, "electrical.charging-starting.starter", new Vector3(0.28f, bottom + 0.06f, blockBack + 0.12f), toNode);
        merger.Build(engineNode, "Kit Engine Proxy", shadows, engineRenderers, meshes);
        engineTriangles = merger.Triangles;
        Destroy(blockMesh);
        Destroy(cover);
        Destroy(rib);
        Destroy(plenum);
        Destroy(runner);
        Destroy(airBox);
    }

    private static Material DefaultMaterial()
    {
        Shader s = Shader.Find("Universal Render Pipeline/Lit");
        var m = new Material(s != null ? s : Shader.Find("Standard")) { name = "Kit Default" };
        m.color = new Color(0.25f, 0.25f, 0.26f);
        return m;
    }

    private static void AddDetail(TestDriveCarBay.Merger merger, Dictionary<string, Source> src, string id, Vector3 centre, Matrix4x4 toNode)
    {
        if (!src.TryGetValue(id, out Source s)) return;
        Matrix4x4 fit = toNode * Matrix4x4.Translate(centre) * Matrix4x4.Translate(-s.Bounds.center);
        for (int i = 0; i < s.Meshes.Count; i++)
        {
            Mesh mesh = s.Meshes[i];
            Material[] mats = s.Materials[i];
            for (int sub = 0; sub < mesh.subMeshCount; sub++)
            {
                Material m = mats.Length > 0 ? mats[Mathf.Min(sub, mats.Length - 1)] : null;
                if (m != null) merger.Add(mesh, sub, fit * s.ToFrame[i], TestDriveCarBay.BayMaterial(m));
            }
        }
    }

    /// <summary>A box with chamfered edges (a bevel of <paramref name="bevel"/> m), centred on the origin.</summary>
    public static Mesh BevelBox(Vector3 size, float bevel)
    {
        Vector3 h = size * 0.5f;
        float b = Mathf.Min(bevel, Mathf.Min(h.x, Mathf.Min(h.y, h.z)) * 0.5f);
        var v = new List<Vector3>();
        var n = new List<Vector3>();
        var t = new List<int>();
        // 6 faces (inset by the bevel) + 12 edge chamfers + 8 corner triangles
        for (int axis = 0; axis < 3; axis++)
            for (int sign = -1; sign <= 1; sign += 2)
            {
                Vector3 normal = Vector3.zero;
                normal[axis] = sign;
                int u = (axis + 1) % 3, w = (axis + 2) % 3;
                var q = new Vector3[4];
                for (int k = 0; k < 4; k++)
                {
                    Vector3 p = Vector3.zero;
                    p[axis] = sign * h[axis];
                    p[u] = ((k & 1) != 0 ? 1 : -1) * (h[u] - b);
                    p[w] = ((k & 2) != 0 ? 1 : -1) * (h[w] - b);
                    q[k] = p;
                }
                Quad(v, n, t, q[0], q[1], q[3], q[2], normal);
            }
        for (int axis = 0; axis < 3; axis++)
        {
            int u = (axis + 1) % 3, w = (axis + 2) % 3;
            for (int su = -1; su <= 1; su += 2)
                for (int sw = -1; sw <= 1; sw += 2)
                {
                    Vector3 a0 = Vector3.zero, a1 = Vector3.zero, b0 = Vector3.zero, b1 = Vector3.zero;
                    a0[axis] = -(h[axis] - b); a1[axis] = h[axis] - b; b0[axis] = a0[axis]; b1[axis] = a1[axis];
                    a0[u] = a1[u] = su * h[u]; a0[w] = a1[w] = sw * (h[w] - b);
                    b0[u] = b1[u] = su * (h[u] - b); b0[w] = b1[w] = sw * h[w];
                    Vector3 normal = Vector3.zero;
                    normal[u] = su; normal[w] = sw;
                    Quad(v, n, t, a0, a1, b1, b0, normal.normalized);
                }
        }
        for (int c = 0; c < 8; c++)
        {
            float sx = (c & 1) != 0 ? 1 : -1, sy = (c & 2) != 0 ? 1 : -1, sz = (c & 4) != 0 ? 1 : -1;
            Vector3 px = new Vector3(sx * h.x, sy * (h.y - b), sz * (h.z - b));
            Vector3 py = new Vector3(sx * (h.x - b), sy * h.y, sz * (h.z - b));
            Vector3 pz = new Vector3(sx * (h.x - b), sy * (h.y - b), sz * h.z);
            Vector3 normal = new Vector3(sx, sy, sz).normalized;
            Tri(v, n, t, px, py, pz, normal);
        }
        var mesh = new Mesh { name = "Kit Bevel Box" };
        mesh.SetVertices(v);
        mesh.SetNormals(n);
        mesh.SetTriangles(t, 0);
        mesh.RecalculateBounds();
        return mesh;
    }

    private static void Quad(List<Vector3> v, List<Vector3> n, List<int> t, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 normal)
    {
        Tri(v, n, t, a, b, c, normal);
        Tri(v, n, t, a, c, d, normal);
    }

    private static void Tri(List<Vector3> v, List<Vector3> n, List<int> t, Vector3 a, Vector3 b, Vector3 c, Vector3 normal)
    {
        // wind so the face looks along its normal (Unity: clockwise seen from the front)
        if (Vector3.Dot(Vector3.Cross(b - a, c - a), normal) > 0f) { Vector3 x = b; b = c; c = x; }
        int i = v.Count;
        v.Add(a); v.Add(b); v.Add(c);
        n.Add(normal); n.Add(normal); n.Add(normal);
        t.Add(i); t.Add(i + 1); t.Add(i + 2);
    }

    // ------------------------------------------------------------------ runtime

    private void Start()
    {
        if (root == null) root = transform;
        if (vehicle == null) vehicle = GetComponent<TestDriveVehicle>();
        lattice = TestDriveLattice.Of(root);
        deform = TestDriveDeform.Of(root);
        parts = GetComponent<TestDriveCarParts>();
        lamps = TestDriveLampState.Of(root);
        if (lattice != null) { steppedHandler = OnStepped; lattice.Stepped += steppedHandler; }
        if (deform != null) { tornHandler = OnTorn; deform.Torn += tornHandler; }
        if (vehicle != null) { repairHandler = OnRepairing; vehicle.Repairing += repairHandler; }
        bound = true;
    }

    private void OnDestroy()
    {
        if (lattice != null && steppedHandler != null) lattice.Stepped -= steppedHandler;
        if (deform != null && tornHandler != null) deform.Torn -= tornHandler;
        if (vehicle != null && repairHandler != null) vehicle.Repairing -= repairHandler;
        for (int i = 0; i < meshes.Count; i++) if (meshes[i] != null) Destroy(meshes[i]);
    }

    private void OnStepped(TestDriveLattice l)
    {
        if (engineShown) FollowEngine();
        Poll();
    }

    private void Update()
    {
        if (!bound || Time.time < nextPoll) return;
        nextPoll = Time.time + 0.2f;
        Poll();
    }

    private void LateUpdate()
    {
        if (!revealed && !engineShown) return;
        Camera cam = Camera.main;
        bool near = cam == null || (cam.transform.position - root.position).magnitude - halfLength < 8f;
        bool want = revealed && near, wantEngine = engineShown && near;
        if (want != visible)
        {
            visible = want;
            for (int i = 0; i < renderers.Count; i++) renderers[i].enabled = want;
        }
        if (wantEngine != engineVisible)
        {
            engineVisible = wantEngine;
            for (int i = 0; i < engineRenderers.Count; i++) engineRenderers[i].enabled = wantEngine;
        }
    }

    private void OnTorn(Renderer r, Vector3 carCentre, int count)
    {
        if (!revealed && carCentre.z > frontZ) Reveal(true, engineShown, "torn cover");
    }

    private void Poll()
    {
        bool front = revealed, engine = engineShown;
        if (parts == null) parts = GetComponent<TestDriveCarParts>();
        if (parts != null)
        {
            TestDriveCarParts.Part bumper = parts.Find(TestDriveCarParts.Kind.FrontBumper);
            if (bumper != null && bumper.state != TestDriveCarParts.State.Attached) front = true;
            TestDriveCarParts.Part hood = parts.Find(TestDriveCarParts.Kind.Hood);
            if (hood != null && (hood.state != TestDriveCarParts.State.Attached || hood.popped)) engine = true;
        }
        if (lamps != null && (lamps.Broken[TestDriveLampState.FrontLeft] || lamps.Broken[TestDriveLampState.FrontRight])) front = true;
        if (front) engine = true;
        if (front != revealed || engine != engineShown) Reveal(front, engine, front != revealed ? "bumper cover or lamp" : "bonnet");
    }

    private void Reveal(bool front, bool engine, string reason)
    {
        bool wasFront = revealed, wasEngine = engineShown;
        revealed = front;
        engineShown = engine && engineNode != null;
        if (revealed || engineShown) anyRevealed = true;
        if (revealed && hiddenRadiator != null && hiddenRadiator.enabled)
        {
            hiddenRadiatorWasEnabled = true;
            hiddenRadiator.enabled = false;
        }
        if (engineShown) FollowEngine();
        if (revealed != wasFront || engineShown != wasEngine)
            Debug.Log(Log + carName + ": crash kit " + (revealed ? "revealed" : "hidden") + (engineNode != null ? ", engine proxy " + (engineShown ? "shown" : "hidden") : "") +
                      " (" + reason + "): +" + DrawsShown + " draws, +" + TrianglesShown + " tris");
    }

    private void FollowEngine()
    {
        if (engineNode == null || lattice == null || !lattice.Ready) return;
        if (!engineBound)
        {
            if (!lattice.Locate(engineCentre, TestDriveLattice.GroupEngine, out engineCoord) && !lattice.Locate(engineCentre, 0, out engineCoord)) return;
            engineRestEval = TestDriveCarBay.EvaluateRest(lattice, engineCoord);
            engineRestRotInv = quaternion.identity;
            engineBound = true;
        }
        float3 d = lattice.Evaluate(engineCoord) - engineRestEval;
        quaternion q = TestDriveLattice.PolarRotation(lattice.Gradient(engineCoord));
        if (!math.all(math.isfinite(d)) || !math.all(math.isfinite(q.value))) return;
        // pushed back, never thrown forward through the nose; its front stays behind the crushed structure ahead
        for (int k = 0; k < 3; k++)
        {
            float x = k == 0 ? engineBounds.min.x : k == 1 ? 0f : engineBounds.max.x;
            float3 p = new float3(x, engineBounds.center.y, engineBounds.max.z);
            if (!lattice.Locate(p, 0, out TestDriveLatticeCoord c)) continue;
            float push = -(lattice.Evaluate(c) - TestDriveCarBay.EvaluateRest(lattice, c)).z;
            if (math.isfinite(push)) d.z = math.min(d.z, -push);
        }
        d.z = math.clamp(d.z, -0.6f, 0f);
        d.x = math.clamp(d.x, -0.3f, 0.3f);
        d.y = math.clamp(d.y, -0.25f, 0.2f);
        Quaternion rq = q;
        float angle = Quaternion.Angle(Quaternion.identity, rq);
        if (angle > 20f) rq = Quaternion.Slerp(Quaternion.identity, rq, 20f / angle);
        engineNode.localPosition = (Vector3)((float3)engineCentre + d);
        engineNode.localRotation = rq;
    }

    private void OnRepairing(TestDriveVehicle v)
    {
        revealed = engineShown = visible = engineVisible = false;
        for (int i = 0; i < renderers.Count; i++) renderers[i].enabled = false;
        for (int i = 0; i < engineRenderers.Count; i++) engineRenderers[i].enabled = false;
        if (engineNode != null)
        {
            engineNode.localPosition = engineCentre;
            engineNode.localRotation = Quaternion.identity;
        }
        bool had = hiddenRadiatorWasEnabled || anyRevealed;
        if (hiddenRadiator != null && hiddenRadiatorWasEnabled) hiddenRadiator.enabled = true;
        hiddenRadiatorWasEnabled = false;
        if (had) Debug.Log(Log + carName + ": crash kit repaired: hidden and back at rest");
        anyRevealed = false;
    }

    public string Describe()
    {
        Vector3 r = RadiatorPosition;
        return Log + carName + ": crash kit state: " + (revealed ? "revealed" : "hidden") + ", radiator stack push " + F(radiatorCentre.z - r.z) +
               " m" + (engineNode != null ? ", engine proxy " + (engineShown ? "shown" : "hidden") + " setback " + F(engineCentre.z - engineNode.localPosition.z) : "") +
               ", draws added " + DrawsShown + ", tris added " + TrianglesShown;
    }
}
