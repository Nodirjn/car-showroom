using System.Collections.Generic;
using System.Runtime.InteropServices;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;
using UnityEngine.Rendering;
using MassClass = CarExplorerMaterialClass;

// The estimated mass of ICarExplorerModel (TryGetEstimatedMass, TryGetEstimatedMaterial): from the parts' meshes and
// materials, the way a weight estimate is made from a CAD model before anything is weighed.
//
// Geometry. The first request measures every renderer of the car once, on a worker thread (MassMeasureJob over
// Mesh.AcquireReadOnlyMeshData), in world units: its mesh through the 3 x 3 linear part of the renderer's
// local-to-world matrix, so any scale counts. Per mesh: the surface area A (and each submesh's share of it), the vector
// area (the sum of the triangles' oriented areas, near A for a single open skin, near zero for anything closed or
// closed but for its ends), and the volume V it bounds: the sum of signed tetrahedra from the vertices' mean, with its
// border closed. Positions are welded, an edge used by one triangle only is on the border, its loops are found
// (union-find) and each is capped with a fan from its centroid, so a shaft or a spring drawn without end caps, a tyre
// open at its beads or a pane drawn as two loose faces bounds the volume it shows. A mesh whose every face is drawn
// twice, back to back (its edges in four triangles on average), counts one copy. A mesh is open (a single skin) when
// its vector area is more than OpenShare of A.
// Material. A part's class comes from its node's material text (CarPartInfo: "Pressed steel, e-coated", "Glass-filled
// nylon PA66"): the class of the keyword found first in the text (a longer keyword wins at the same place, so
// "glass-filled" is a plastic, not glass); a stated sheet thickness ("Steel S355, 3 mm") replaces the class's. A part
// whose own text names no class takes the class of its render materials' names (CarConcept's "Paint", "Tyre", "Rim",
// the V6's "Crankshaft"), each submesh by its own material and weighted by its share of the area; then its nearest
// ancestor's text; else Unknown (1000 kg/m3). Such a class is assumed (TryGetEstimatedMaterial says so).
// Mass, by the first rule that applies. A sheet (glass, or a part whose text or name says pressed, stamped, sheet,
// panel, pan or skin): one sheet of the class's thickness over its faces (the whole area of a single skin, half the
// area of anything else). A single skin, or a closed mesh too thin to hold a volume: the same. A pipe (its text or name
// says pipe, tube, tubing, hose or duct): its wall (the stated one, "Ø48 x 1.8", else PipeWallShare of the class's
// sheet) over its area, at most its volume, so a tube drawn solid or as one surface weighs as a tube. A plate or shell
// (filling less than PlateFill of its box, its drawn thickness 2V / A within the class's solid limit): a wall of the
// drawn thickness, at most the class's wall, over half its area, so a part drawn thicker than it is made does not count
// its drawing. A part whose mean thickness V / A is within the class's solid limit: solid. Above it the part is hollow,
// as tyres, silencers, castings and seats are: a wall of the class's thickness over the area, plus the class's core
// (air, or foam in a seat) in the rest. A part is never heavier than its box filled with its material. A node sums its
// parts. The measuring job's results are classified on the main thread within MassBudgetSeconds per frame, in the
// parts' order, so a node whose parts are done is known before the whole car is; nodes and parts are cached for the
// session (their scale never changes). A mesh that is not readable is counted from its box.
public sealed partial class CarExplorerController
{
    private struct MassClassInfo
    {
        public float Density, Sheet, SolidLimit, Wall, Core;
    }

    private struct MassKeyword
    {
        public string Word;
        public MassClass Class;
    }

    // How a part's largest renderer was counted (for the checks' notes).
    private enum MassRule : byte { None, Sheet, Open, Flat, Pipe, Plate, Solid, Hollow, Box }

    private struct PartMassRecord
    {
        public float Mass;
        // The class most of its mass was counted with, whether that class was assumed, and the rule of its largest
        // renderer.
        public MassClass Class;
        public bool Assumed;
        public MassRule Rule;
    }

    // One renderer to measure: its mesh's index in the read-only mesh data, the renderer's local-to-world matrix and
    // where its submeshes' areas go.
    private struct MassMeshTask
    {
        public int Mesh;
        public Matrix4x4 World;
        public int SubmeshStart;
    }

    // What the job measured for a task, in world units: the volume it bounds (its border capped), the area, the
    // length of the vector area and of the border (0 for a closed mesh).
    private struct MassMeshMeasure
    {
        public double Volume, Area, VectorArea, Boundary;
    }

    private static MassClassInfo C(float density, float sheetMm, float solidLimitMm, float wallMm, float core) =>
        new MassClassInfo
        {
            Density = density, Sheet = sheetMm * 0.001f, SolidLimit = solidLimitMm * 0.001f, Wall = wallMm * 0.001f,
            Core = core
        };

    private static MassKeyword K(string word, MassClass massClass) =>
        new MassKeyword { Word = word, Class = massClass };

    // Per class, in CarExplorerMaterialClass order: the material's density (kg/m3), the sheet thickness of an open
    // surface (mm), the mean thickness V / A above which a closed part counts as hollow (mm), the wall of a hollow part
    // (mm), and the density of what fills a hollow part (kg/m3; air counts as nothing, a seat's foam does).
    private static readonly MassClassInfo[] MassClasses =
    {
        C(1000f, 2f, 15f, 3f, 0f), // Unknown
        C(7850f, 1f, 15f, 2f, 0f), // Steel
        C(7200f, 4f, 8f, 6f, 0f), // CastIron
        C(2700f, 2f, 15f, 4f, 0f), // Aluminium
        C(1800f, 2.5f, 15f, 3f, 0f), // Magnesium
        C(4500f, 1.5f, 12f, 2f, 0f), // Titanium
        C(7100f, 2f, 12f, 2.5f, 0f), // Zinc
        C(8900f, 1f, 12f, 1.5f, 0f), // Copper
        C(8600f, 1f, 12f, 1.5f, 0f), // CopperAlloy
        C(4500f, 1.5f, 10f, 2f, 0f), // Cable
        C(1150f, 3f, 12f, 10f, 0f), // Rubber
        C(1200f, 2.5f, 8f, 3f, 0f), // Plastic
        C(1400f, 2.5f, 8f, 3f, 0f), // ReinforcedPlastic
        C(2500f, 4.5f, 10f, 5f, 0f), // Glass
        C(900f, 1.5f, 6f, 1.5f, 60f), // Upholstery
        C(650f, 4f, 6f, 4f, 30f), // Textile
        C(1550f, 2f, 8f, 2.5f, 0f), // CarbonFibre
        C(2400f, 3f, 25f, 5f, 0f), // Ceramic
        C(450f, 1f, 10f, 2f, 100f) // FilterMedia
    };

    // Material text keywords (lower case) and their classes. The keyword found first in the text decides; at the same
    // place the longer one.
    private static readonly MassKeyword[] MassTextKeywords =
    {
        K("steel", MassClass.Steel), K("stainless", MassClass.Steel), K("iron", MassClass.CastIron),
        K("cast iron", MassClass.CastIron), K("aluminium", MassClass.Aluminium), K("aluminum", MassClass.Aluminium),
        K("magnesium", MassClass.Magnesium), K("titanium", MassClass.Titanium), K("zinc alloy", MassClass.Zinc),
        K("zamak", MassClass.Zinc), K("copper", MassClass.Copper), K("copper-nickel", MassClass.CopperAlloy),
        K("brass", MassClass.CopperAlloy), K("bronze", MassClass.CopperAlloy), K("rubber", MassClass.Rubber),
        K("epdm", MassClass.Rubber), K("fkm", MassClass.Rubber), K("nbr", MassClass.Rubber),
        K("chloroprene", MassClass.Rubber), K("neoprene", MassClass.Rubber), K("silicone", MassClass.Rubber),
        K("elastomer", MassClass.Rubber), K("polyurethane", MassClass.Rubber), K("plastic", MassClass.Plastic),
        K("polymer", MassClass.Plastic), K("thermoplastic", MassClass.Plastic), K("nylon", MassClass.Plastic),
        K("polyamide", MassClass.Plastic), K("pa6", MassClass.Plastic), K("pa12", MassClass.Plastic),
        K("pa66", MassClass.Plastic), K("pbt", MassClass.Plastic), K("pom", MassClass.Plastic),
        K("acetal", MassClass.Plastic), K("pvc", MassClass.Plastic), K("ptfe", MassClass.Plastic),
        K("polypropylene", MassClass.Plastic), K("polycarbonate", MassClass.Plastic), K("abs", MassClass.Plastic),
        K("pmma", MassClass.Plastic), K("acrylic", MassClass.Plastic), K("glass", MassClass.Glass),
        K("glass-filled", MassClass.ReinforcedPlastic), K("glass filled", MassClass.ReinforcedPlastic),
        K("glass fibre", MassClass.ReinforcedPlastic), K("glass-fibre", MassClass.ReinforcedPlastic),
        K("laminated", MassClass.Glass), K("leather", MassClass.Upholstery), K("alcantara", MassClass.Upholstery),
        K("suede", MassClass.Upholstery), K("vinyl", MassClass.Upholstery), K("foam", MassClass.Upholstery),
        K("fabric", MassClass.Textile), K("textile", MassClass.Textile), K("carpet", MassClass.Textile),
        K("felt", MassClass.Textile), K("wool", MassClass.Textile), K("carbon fibre", MassClass.CarbonFibre),
        K("carbon-fibre", MassClass.CarbonFibre), K("carbon fiber", MassClass.CarbonFibre),
        K("cfrp", MassClass.CarbonFibre), K("carbon steel", MassClass.Steel), K("ceramic", MassClass.Ceramic),
        K("cordierite", MassClass.Ceramic), K("filter media", MassClass.FilterMedia), K("paper", MassClass.FilterMedia)
    };

    // Render material name keywords (lower case), tried in order; the first one found decides. CarConcept's materials
    // ("Car_Concept_Paint_Carmine"), the V6's ("Car_V6_Crankshaft") and the internals' palette.
    private static readonly MassKeyword[] MassRenderKeywords =
    {
        K("glass", MassClass.Glass), K("windscreen", MassClass.Glass), K("windshield", MassClass.Glass),
        K("mirror", MassClass.Glass), K("tyre", MassClass.Rubber), K("tire", MassClass.Rubber),
        K("rubber", MassClass.Rubber), K("hose", MassClass.Rubber), K("belt", MassClass.Rubber),
        K("seal", MassClass.Rubber), K("brakedisc", MassClass.CastIron), K("brake_disc", MassClass.CastIron),
        K("exhaustiron", MassClass.CastIron), K("iron", MassClass.CastIron), K("caliper", MassClass.Aluminium),
        K("trim", MassClass.Plastic), K("rim", MassClass.Aluminium), K("wheel", MassClass.Aluminium),
        K("hub", MassClass.Steel), K("alcantara", MassClass.Upholstery), K("leather", MassClass.Upholstery),
        K("fabric", MassClass.Upholstery), K("carpet", MassClass.Textile), K("carbon", MassClass.CarbonFibre),
        K("chrome", MassClass.Steel), K("paint", MassClass.Steel), K("licenseplate", MassClass.Aluminium),
        K("piston", MassClass.Aluminium), K("castaluminium", MassClass.Aluminium), K("aluminium", MassClass.Aluminium),
        K("aluminum", MassClass.Aluminium), K("intake", MassClass.Aluminium), K("oilpan", MassClass.Steel),
        K("crankshaft", MassClass.Steel), K("camshaft", MassClass.Steel), K("pulley", MassClass.Steel),
        K("valvespring", MassClass.Steel), K("valvesteel", MassClass.Steel), K("steel", MassClass.Steel),
        K("fastener", MassClass.Steel), K("mechanical", MassClass.Steel), K("bronze", MassClass.CopperAlloy),
        K("airfilter_element", MassClass.FilterMedia), K("housing", MassClass.Plastic),
        K("valvecover", MassClass.Plastic), K("dashboard", MassClass.Plastic), K("dash", MassClass.Plastic),
        K("plastic", MassClass.Plastic), K("headlight", MassClass.Plastic), K("taillight", MassClass.Plastic),
        K("indicator", MassClass.Plastic), K("lens", MassClass.Plastic), K("lamp", MassClass.Plastic),
        K("led", MassClass.Plastic), K("reflector", MassClass.Plastic), K("badge", MassClass.Plastic),
        K("emblem", MassClass.Plastic), K("grille", MassClass.Plastic), K("lcd", MassClass.Plastic),
        K("button", MassClass.Plastic), K("interior", MassClass.Plastic)
    };

    // Words of a material text or of a part's name that make the part a sheet: pressed, stamped or cut from sheet;
    // and those that make it a pipe (a wall round a bore, however it is drawn).
    private static readonly string[] MassSheetWords =
        { "pressed", "pressing", "stamped", "sheet", "panel", "pan", "skin" };
    private static readonly string[] MassPipeWords = { "pipe", "tube", "tubing", "hose", "duct" };
    // A pipe's wall without a stated one: this many times its class's sheet.
    private const double PipeWallShare = 1.5d;

    // A single open skin: a vector area above this share of the area.
    private const double OpenShare = 0.5d;
    // A closed mesh whose drawn thickness 2V / A is under this share of its class's sheet holds no volume (a sliver,
    // two coincident faces): a sheet.
    private const double SheetShare = 0.25d;
    // A closed mesh filling less than this share of its box (a plate, a shell) counts as a wall of its drawn thickness.
    private const double PlateFill = 0.2d;
    // A mesh that is not readable counts its bounds' box: this share of the box's volume as a solid.
    private const float UnreadableFill = 0.3f;
    // Classifying measured parts takes at most this long per frame.
    private const double MassBudgetSeconds = 0.001;

    // The caches: per node its mass and its packed material (class | 0x100 when assumed), per part its record.
    private Dictionary<Node, float> nodeMass;
    private Dictionary<Part, PartMassRecord> partMass;
    private Dictionary<Node, int> nodeMaterial;
    private readonly double[] massClassScratch = new double[MassClasses.Length];
    private readonly double[] massAssumedScratch = new double[MassClasses.Length];
    private List<Material> massMaterials;

    // What the pass gathered on its first frame and schedules on its second.
    private sealed class MassGathered
    {
        public List<Mesh> Meshes;
        public List<MassMeshTask> Tasks;
        public int SubmeshTotal, MaxVertices, MaxIndices;
    }

    // The measuring pass: started on the first request, gathered and waiting to be scheduled, its job running, every
    // part classified; the frame it was last stepped in.
    private bool massStarted, massMeasuring, massDone;
    private MassGathered massGathered;
    private int massFrame = -1;
    private JobHandle massHandle;
    private Mesh.MeshDataArray massMeshData;
    private bool massMeshDataHeld;
    private NativeArray<MassMeshTask> massTasks;
    private NativeArray<MassMeshMeasure> massMeasures;
    private NativeArray<double> massSubmeshAreas;
    private NativeArray<Vector3> massScratchVertices;
    private NativeArray<int> massScratchCanonical, massScratchSlots, massScratchIndices, massScratchEdgeCounts;
    private NativeArray<int> massScratchParent;
    private NativeArray<long> massScratchEdgeKeys;
    private NativeArray<byte> massScratchEdgeForward;
    private NativeArray<Vector4> massScratchLoops;
    // Per part (in the parts' order) where its renderers' task indices start in massRendererTask (-1: counted from
    // the renderer's box), and the next part to classify.
    private int[] massPartFirst;
    private int[] massRendererTask;
    private int massFinishCursor;

    // ---------------------------------------------------------------- ICarExplorerModel: engineering data

    public bool TryGetEstimatedMass(CarStructureNode node, out float kilograms)
    {
        kilograms = 0f;
        Node target = initialized ? NodeOf(node) : null;
        if (target == null || target.AllParts.Count == 0)
            return false;
        if (nodeMass != null && nodeMass.TryGetValue(target, out kilograms))
            return true;
        StepMass();
        double sum = 0d;
        List<Part> under = target.AllParts;
        for (int i = 0; i < under.Count; i++)
        {
            if (!partMass.TryGetValue(under[i], out PartMassRecord record))
            {
                // A part the pass does not know (none should) is classified from its renderers' boxes once the pass
                // has done every other one.
                if (!massDone)
                    return false;
                record = ClassifyPart(under[i], -1);
            }
            sum += record.Mass;
        }
        kilograms = (float)sum;
        nodeMass.Add(target, kilograms);
        return true;
    }

    public bool TryGetEstimatedMaterial(CarStructureNode node, out MassClass material, out bool assumed)
    {
        material = MassClass.Unknown;
        assumed = true;
        if (!TryGetEstimatedMass(node, out _))
            return false;
        Node target = NodeOf(node);
        if (!nodeMaterial.TryGetValue(target, out int packed))
        {
            System.Array.Clear(massClassScratch, 0, massClassScratch.Length);
            System.Array.Clear(massAssumedScratch, 0, massAssumedScratch.Length);
            List<Part> under = target.AllParts;
            for (int i = 0; i < under.Count; i++)
            {
                if (!partMass.TryGetValue(under[i], out PartMassRecord record))
                    continue;
                massClassScratch[(int)record.Class] += record.Mass;
                if (record.Assumed)
                    massAssumedScratch[(int)record.Class] += record.Mass;
            }
            int best = 0;
            for (int c = 1; c < massClassScratch.Length; c++)
                if (massClassScratch[c] > massClassScratch[best])
                    best = c;
            packed = best | (massAssumedScratch[best] > massClassScratch[best] * 0.5d ? 0x100 : 0);
            nodeMaterial.Add(target, packed);
        }
        material = (MassClass)(packed & 0xff);
        assumed = (packed & 0x100) != 0;
        return true;
    }

    // ---------------------------------------------------------------- the measuring pass

    // Once per frame: starts the pass on the first call, takes the job's results once it is done, then classifies
    // parts within the frame's budget.
    private void StepMass()
    {
        if (partMass == null)
        {
            nodeMass = new Dictionary<Node, float>();
            partMass = new Dictionary<Part, PartMassRecord>(parts.Count);
            nodeMaterial = new Dictionary<Node, int>();
        }
        if (massDone || massFrame == Time.frameCount)
            return;
        massFrame = Time.frameCount;
        // The pass starts over two frames (the meshes gathered, then the job scheduled), so neither stalls one.
        if (!massStarted)
        {
            massStarted = true;
            GatherMassTasks();
            return;
        }
        if (massGathered != null)
        {
            ScheduleMassJob();
            return;
        }
        if (massMeasuring)
        {
            if (!massHandle.IsCompleted)
                return;
            massHandle.Complete();
            massMeasuring = false;
            ReleaseMassScratch();
        }
        long budget = (long)(MassBudgetSeconds * System.Diagnostics.Stopwatch.Frequency);
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        while (massFinishCursor < parts.Count)
        {
            Part part = parts[massFinishCursor];
            partMass[part] = ClassifyPart(part, massFinishCursor);
            massFinishCursor++;
            if (System.Diagnostics.Stopwatch.GetTimestamp() - start >= budget)
                break;
        }
        if (massFinishCursor < parts.Count)
            return;
        massDone = true;
        ReleaseMassResults();
    }

    // Gathers every readable mesh of the car's renderers and the renderers' tasks (ScheduleMassJob sends them).
    private void GatherMassTasks()
    {
        var meshes = new List<Mesh>(parts.Count);
        var meshIndex = new Dictionary<Mesh, int>(parts.Count);
        var tasks = new List<MassMeshTask>(parts.Count);
        var rendererTasks = new List<int>(parts.Count * 2);
        massPartFirst = new int[parts.Count + 1];
        massFinishCursor = 0;
        int submeshTotal = 0, maxVertices = 0, maxIndices = 0;
        for (int p = 0; p < parts.Count; p++)
        {
            massPartFirst[p] = rendererTasks.Count;
            Renderer[] renderers = parts[p].Renderers;
            for (int r = 0; r < renderers.Length; r++)
            {
                Mesh mesh = renderers[r] != null ? GetMassMesh(renderers[r]) : null;
                if (mesh == null || !mesh.isReadable || mesh.vertexCount < 3)
                {
                    rendererTasks.Add(-1);
                    continue;
                }
                if (!meshIndex.TryGetValue(mesh, out int index))
                {
                    index = meshes.Count;
                    meshes.Add(mesh);
                    meshIndex.Add(mesh, index);
                    maxVertices = Mathf.Max(maxVertices, mesh.vertexCount);
                    int indices = 0;
                    for (int s = 0; s < mesh.subMeshCount; s++)
                        if (mesh.GetTopology(s) == MeshTopology.Triangles)
                            indices += (int)mesh.GetIndexCount(s);
                    maxIndices = Mathf.Max(maxIndices, indices);
                }
                rendererTasks.Add(tasks.Count);
                tasks.Add(new MassMeshTask
                {
                    Mesh = index, World = renderers[r].transform.localToWorldMatrix, SubmeshStart = submeshTotal
                });
                submeshTotal += mesh.subMeshCount;
            }
        }
        massPartFirst[parts.Count] = rendererTasks.Count;
        massRendererTask = rendererTasks.ToArray();
        if (tasks.Count == 0)
            return;
        massGathered = new MassGathered
        {
            Meshes = meshes, Tasks = tasks, SubmeshTotal = submeshTotal, MaxVertices = maxVertices,
            MaxIndices = maxIndices
        };
    }

    // Acquires the gathered meshes' data, allocates the job's memory and schedules it on a worker thread.
    private void ScheduleMassJob()
    {
        List<Mesh> meshes = massGathered.Meshes;
        List<MassMeshTask> tasks = massGathered.Tasks;
        int submeshTotal = massGathered.SubmeshTotal, maxVertices = massGathered.MaxVertices;
        int maxIndices = massGathered.MaxIndices;
        massGathered = null;
        massMeshData = Mesh.AcquireReadOnlyMeshData(meshes);
        massMeshDataHeld = true;
        massTasks = new NativeArray<MassMeshTask>(tasks.ToArray(), Allocator.Persistent);
        massMeasures = new NativeArray<MassMeshMeasure>(tasks.Count, Allocator.Persistent);
        massSubmeshAreas = new NativeArray<double>(Mathf.Max(1, submeshTotal), Allocator.Persistent);
        const NativeArrayOptions raw = NativeArrayOptions.UninitializedMemory;
        massScratchVertices = new NativeArray<Vector3>(maxVertices, Allocator.Persistent, raw);
        massScratchCanonical = new NativeArray<int>(maxVertices, Allocator.Persistent, raw);
        massScratchSlots = new NativeArray<int>(MassTableSize(maxVertices), Allocator.Persistent, raw);
        massScratchIndices = new NativeArray<int>(Mathf.Max(3, maxIndices), Allocator.Persistent, raw);
        massScratchEdgeKeys = new NativeArray<long>(MassTableSize(maxIndices), Allocator.Persistent, raw);
        massScratchEdgeCounts = new NativeArray<int>(MassTableSize(maxIndices), Allocator.Persistent, raw);
        massScratchEdgeForward = new NativeArray<byte>(MassTableSize(maxIndices), Allocator.Persistent, raw);
        massScratchParent = new NativeArray<int>(maxVertices, Allocator.Persistent, raw);
        massScratchLoops = new NativeArray<Vector4>(maxVertices, Allocator.Persistent, raw);
        massHandle = new MassMeasureJob
        {
            Meshes = massMeshData, Tasks = massTasks, Measures = massMeasures, SubmeshAreas = massSubmeshAreas,
            Vertices = massScratchVertices, Canonical = massScratchCanonical, Slots = massScratchSlots,
            Indices = massScratchIndices, EdgeKeys = massScratchEdgeKeys, EdgeCounts = massScratchEdgeCounts,
            EdgeForward = massScratchEdgeForward, Parent = massScratchParent, LoopSums = massScratchLoops
        }.Schedule();
        JobHandle.ScheduleBatchedJobs();
        massMeasuring = true;
    }

    // An open-addressing table's size for `count` entries: a power of two, at most half full.
    private static int MassTableSize(int count) => Mathf.NextPowerOfTwo(Mathf.Max(16, count * 2));

    private void ReleaseMassScratch()
    {
        if (massMeshDataHeld)
        {
            massMeshData.Dispose();
            massMeshDataHeld = false;
        }
        if (massScratchVertices.IsCreated) massScratchVertices.Dispose();
        if (massScratchCanonical.IsCreated) massScratchCanonical.Dispose();
        if (massScratchSlots.IsCreated) massScratchSlots.Dispose();
        if (massScratchIndices.IsCreated) massScratchIndices.Dispose();
        if (massScratchEdgeKeys.IsCreated) massScratchEdgeKeys.Dispose();
        if (massScratchEdgeCounts.IsCreated) massScratchEdgeCounts.Dispose();
        if (massScratchEdgeForward.IsCreated) massScratchEdgeForward.Dispose();
        if (massScratchParent.IsCreated) massScratchParent.Dispose();
        if (massScratchLoops.IsCreated) massScratchLoops.Dispose();
    }

    private void ReleaseMassResults()
    {
        if (massTasks.IsCreated) massTasks.Dispose();
        if (massMeasures.IsCreated) massMeasures.Dispose();
        if (massSubmeshAreas.IsCreated) massSubmeshAreas.Dispose();
        massPartFirst = null;
        massRendererTask = null;
    }

    // Waits for a running pass and frees its memory (the explorer goes away).
    private void DisposeMassJob()
    {
        if (massMeasuring)
        {
            massHandle.Complete();
            massMeasuring = false;
        }
        ReleaseMassScratch();
        ReleaseMassResults();
    }

    // Forgets every estimate and stops a pass (the checks time a fresh one).
    private void ResetMassEstimate()
    {
        DisposeMassJob();
        massGathered = null;
        nodeMass = null;
        partMass = null;
        nodeMaterial = null;
        massStarted = false;
        massDone = false;
        massFrame = -1;
        massFinishCursor = 0;
    }

    // ---------------------------------------------------------------- parts

    // A part's mass, its main class and its rule, from its renderers' measures (`index`: its place in the parts'
    // order, -1 for a part the pass does not know: its renderers count their boxes).
    private PartMassRecord ClassifyPart(Part part, int index)
    {
        string text = GetMassText(part, out bool own);
        MassClass textClass = ClassifyText(text);
        // The render materials decide where the part's own text names no class.
        bool byRender = !own || textClass == MassClass.Unknown;
        float sheet = own ? ParseThickness(text) : 0f;
        float pipeWall = own ? ParseWall(text) : 0f;
        string name = part.Leaf != null ? part.Leaf.Info.NameEnglish : null;
        bool sheetHint = HasWord(text, MassSheetWords) || HasWord(name, MassSheetWords);
        bool pipeHint = !sheetHint && (HasWord(text, MassPipeWords) || HasWord(name, MassPipeWords));
        System.Array.Clear(massClassScratch, 0, massClassScratch.Length);
        if (massMaterials == null)
            massMaterials = new List<Material>(8);
        int first = index >= 0 && massPartFirst != null ? massPartFirst[index] : -1;
        double sum = 0d, largest = -1d;
        MassRule rule = MassRule.None;
        Renderer[] renderers = part.Renderers;
        for (int r = 0; r < renderers.Length; r++)
        {
            if (renderers[r] == null)
                continue;
            int task = first >= 0 ? massRendererTask[first + r] : -1;
            double mass = MeasureRendererMass(renderers[r], task, textClass, byRender, sheet, pipeWall, sheetHint,
                pipeHint, out MassRule renderRule);
            sum += mass;
            if (mass > largest)
            {
                largest = mass;
                rule = renderRule;
            }
        }
        int best = 0;
        for (int c = 1; c < massClassScratch.Length; c++)
            if (massClassScratch[c] > massClassScratch[best])
                best = c;
        return new PartMassRecord
        {
            Mass = (float)sum, Class = (MassClass)best, Assumed = byRender, Rule = rule
        };
    }

    // The part's own material text (its leaf's), else its nearest ancestor's; `own` is true for the part's own text.
    private static string GetMassText(Part part, out bool own)
    {
        own = false;
        Node leaf = part.Leaf;
        if (leaf != null && !string.IsNullOrEmpty(leaf.Info.Material))
        {
            own = true;
            return leaf.Info.Material;
        }
        for (Node node = leaf != null ? leaf.Parent : null; node != null; node = node.Parent)
            if (!string.IsNullOrEmpty(node.Info.Material))
                return node.Info.Material;
        return string.Empty;
    }

    // A renderer's mass from its measure (or its box: `task` -1), each submesh with its class (the text's, or where
    // `byRender` the submesh's render material's when it names one), weighted by the submesh's share of the area.
    private double MeasureRendererMass(Renderer renderer, int task, MassClass textClass, bool byRender, float sheet,
        float pipeWall, bool sheetHint, bool pipeHint, out MassRule rule)
    {
        rule = MassRule.None;
        Mesh mesh = GetMassMesh(renderer);
        if (mesh == null)
            return 0d;
        Matrix4x4 world = renderer.transform.localToWorldMatrix;
        Vector3 size = mesh.bounds.size;
        Vector3 worldSize = new Vector3(world.MultiplyVector(new Vector3(size.x, 0f, 0f)).magnitude,
            world.MultiplyVector(new Vector3(0f, size.y, 0f)).magnitude,
            world.MultiplyVector(new Vector3(0f, 0f, size.z)).magnitude);
        double boxVolume = (double)worldSize.x * worldSize.y * worldSize.z;
        int submeshes = mesh.subMeshCount;
        bool measured = task >= 0 && massMeasures.IsCreated;
        MassMeshMeasure measure;
        if (measured)
        {
            measure = massMeasures[task];
        }
        else
        {
            // Counted as a solid filling part of its box, the area from the box's faces, shared evenly.
            measure = new MassMeshMeasure
            {
                Volume = boxVolume * UnreadableFill,
                Area = 2d * ((double)worldSize.x * worldSize.y + (double)worldSize.y * worldSize.z +
                             (double)worldSize.z * worldSize.x)
            };
        }
        if (measure.Area <= 0d)
            return 0d;

        if (byRender)
            GetOriginalMaterials(renderer, massMaterials);
        int submeshStart = measured ? massTasks[task].SubmeshStart : 0;
        double total = 0d;
        for (int s = 0; s < submeshes; s++)
        {
            double share = measured ? massSubmeshAreas[submeshStart + s] / measure.Area : 1d / submeshes;
            if (share <= 0d)
                continue;
            MassClass massClass = textClass;
            if (byRender)
            {
                MassClass rendered = s < massMaterials.Count
                    ? ClassifyRenderMaterial(massMaterials[s])
                    : MassClass.Unknown;
                if (rendered != MassClass.Unknown)
                    massClass = rendered;
            }
            double mass = share * ClassMass(massClass, measure, boxVolume, sheet, pipeWall, sheetHint, pipeHint,
                out rule);
            massClassScratch[(int)massClass] += mass;
            total += mass;
        }
        if (!measured)
            rule = MassRule.Box;
        if (byRender)
            massMaterials.Clear();
        return total;
    }

    private static Mesh GetMassMesh(Renderer renderer)
    {
        if (renderer is SkinnedMeshRenderer skinned)
            return skinned.sharedMesh;
        MeshFilter filter = renderer.GetComponent<MeshFilter>();
        return filter != null ? filter.sharedMesh : null;
    }

    // The renderer's own materials, also while the X-ray view or the section has swapped them for glass.
    private void GetOriginalMaterials(Renderer renderer, List<Material> into)
    {
        into.Clear();
        if (ghostByRenderer.TryGetValue(renderer, out GhostRenderer ghost) && ghost.Swapped && ghost.Original != null)
        {
            into.AddRange(ghost.Original);
            return;
        }
        renderer.GetSharedMaterials(into);
    }

    // One class's mass for a measured surface, by the first rule that applies (see the file's head); never more than
    // its box full of the material. The volume is the capped one (the border's loops closed).
    private static double ClassMass(MassClass massClass, in MassMeshMeasure measure, double boxVolume,
        float statedSheet, float statedWall, bool sheetHint, bool pipeHint, out MassRule rule)
    {
        MassClassInfo info = MassClasses[(int)massClass];
        double density = info.Density;
        double sheet = statedSheet > 0f ? statedSheet : info.Sheet;
        double wall = statedSheet > 0f ? statedSheet : info.Wall;
        double area = measure.Area, volume = measure.Volume;
        double drawn = 2d * volume / area;
        // A single open surface (a panel's skin): most of its faces point one way. Anything else is closed, or closed
        // by its border's caps, and has two faces over its area.
        bool open = measure.VectorArea / area > OpenShare;
        bool flat = drawn < sheet * SheetShare;
        double faces = open ? area : area * 0.5d;
        if (sheetHint || massClass == MassClass.Glass)
        {
            rule = MassRule.Sheet;
            return density * System.Math.Min(faces * sheet, boxVolume);
        }
        if (open || flat)
        {
            rule = open ? MassRule.Open : MassRule.Flat;
            return density * System.Math.Min(faces * sheet, boxVolume);
        }
        if (pipeHint)
        {
            // A wall round a bore: drawn as one surface its area is the wall's, drawn with its bore the volume is.
            rule = MassRule.Pipe;
            double pipe = statedWall > 0f ? statedWall : info.Sheet * PipeWallShare;
            return density * System.Math.Min(System.Math.Min(volume, area * pipe), boxVolume);
        }
        if (volume < PlateFill * boxVolume && drawn <= info.SolidLimit)
        {
            rule = MassRule.Plate;
            return density * System.Math.Min(area * 0.5d * System.Math.Min(drawn, wall), boxVolume);
        }
        if (volume / area <= info.SolidLimit)
        {
            rule = MassRule.Solid;
            return density * System.Math.Min(volume, boxVolume);
        }
        rule = MassRule.Hollow;
        double shell = System.Math.Min(area * wall, volume);
        return density * System.Math.Min(shell, boxVolume) + info.Core * System.Math.Max(0d, volume - shell);
    }

    // For the checks' notes: how a measured part was counted ("Steel, assumed, Sheet").
    private string DescribeMass(CarStructureNode info)
    {
        Node node = NodeOf(info);
        if (node == null || node.AllParts.Count == 0 || partMass == null ||
            !partMass.TryGetValue(node.AllParts[0], out PartMassRecord record))
            return "-";
        return record.Class + (record.Assumed ? ", assumed, " : ", ") + record.Rule;
    }

    // ---------------------------------------------------------------- the measuring job

    // Measures every task's mesh in world units (see the file's head). Runs on a worker thread; its scratch arrays are
    // sized for the largest mesh.
    private struct MassMeasureJob : IJob
    {
        [ReadOnly] public Mesh.MeshDataArray Meshes;
        [ReadOnly] public NativeArray<MassMeshTask> Tasks;
        public NativeArray<MassMeshMeasure> Measures;
        public NativeArray<double> SubmeshAreas;
        public NativeArray<Vector3> Vertices;
        public NativeArray<int> Canonical;
        public NativeArray<int> Slots;
        public NativeArray<int> Indices;
        public NativeArray<long> EdgeKeys;
        public NativeArray<int> EdgeCounts;
        public NativeArray<byte> EdgeForward;
        public NativeArray<int> Parent;
        public NativeArray<Vector4> LoopSums;

        public void Execute()
        {
            for (int t = 0; t < Tasks.Length; t++)
                Measures[t] = Measure(Tasks[t]);
        }

        private MassMeshMeasure Measure(MassMeshTask task)
        {
            var result = new MassMeshMeasure();
            Mesh.MeshData data = Meshes[task.Mesh];
            int submeshes = data.subMeshCount;
            for (int s = 0; s < submeshes; s++)
                SubmeshAreas[task.SubmeshStart + s] = 0d;
            int vertexCount = data.vertexCount;
            if (vertexCount < 3)
                return result;
            NativeArray<Vector3> vertices = Vertices.GetSubArray(0, vertexCount);
            data.GetVertices(vertices);

            // Weld equal positions (a seam's or a hard edge's copies); the centre is the vertices' mean.
            int slotMask = MassTableSize(vertexCount) - 1;
            for (int i = 0; i <= slotMask; i++)
                Slots[i] = -1;
            double cx = 0d, cy = 0d, cz = 0d;
            for (int i = 0; i < vertexCount; i++)
            {
                Vector3 p = vertices[i];
                cx += p.x;
                cy += p.y;
                cz += p.z;
                int slot = HashPosition(p) & slotMask;
                while (true)
                {
                    int stored = Slots[slot];
                    if (stored < 0)
                    {
                        Slots[slot] = i;
                        Canonical[i] = i;
                        break;
                    }
                    Vector3 q = vertices[stored];
                    if (q.x == p.x && q.y == p.y && q.z == p.z)
                    {
                        Canonical[i] = stored;
                        break;
                    }
                    slot = (slot + 1) & slotMask;
                }
            }
            cx /= vertexCount;
            cy /= vertexCount;
            cz /= vertexCount;

            // Volume, area and vector area, per triangle in world offsets from the centre (rotation and scale only).
            Matrix4x4 m = task.World;
            double m00 = m.m00, m01 = m.m01, m02 = m.m02;
            double m10 = m.m10, m11 = m.m11, m12 = m.m12;
            double m20 = m.m20, m21 = m.m21, m22 = m.m22;
            double six = 0d, twice = 0d, sx = 0d, sy = 0d, sz = 0d;
            int total = 0;
            for (int s = 0; s < submeshes; s++)
            {
                SubMeshDescriptor descriptor = data.GetSubMesh(s);
                int count = descriptor.indexCount - descriptor.indexCount % 3;
                if (descriptor.topology != MeshTopology.Triangles || count < 3 ||
                    total + descriptor.indexCount > Indices.Length)
                    continue;
                NativeArray<int> indices = Indices.GetSubArray(total, descriptor.indexCount);
                data.GetIndices(indices, s, true);
                double submeshTwice = 0d;
                for (int k = 0; k < count; k += 3)
                {
                    int ia = indices[k], ib = indices[k + 1], ic = indices[k + 2];
                    if ((uint)ia >= (uint)vertexCount || (uint)ib >= (uint)vertexCount ||
                        (uint)ic >= (uint)vertexCount)
                        continue;
                    Vector3 a = vertices[ia], b = vertices[ib], c = vertices[ic];
                    double ax = a.x - cx, ay = a.y - cy, az = a.z - cz;
                    double bx = b.x - cx, by = b.y - cy, bz = b.z - cz;
                    double qx = c.x - cx, qy = c.y - cy, qz = c.z - cz;
                    double pax = m00 * ax + m01 * ay + m02 * az, pay = m10 * ax + m11 * ay + m12 * az,
                        paz = m20 * ax + m21 * ay + m22 * az;
                    double pbx = m00 * bx + m01 * by + m02 * bz, pby = m10 * bx + m11 * by + m12 * bz,
                        pbz = m20 * bx + m21 * by + m22 * bz;
                    double pcx = m00 * qx + m01 * qy + m02 * qz, pcy = m10 * qx + m11 * qy + m12 * qz,
                        pcz = m20 * qx + m21 * qy + m22 * qz;
                    six += pax * (pby * pcz - pbz * pcy) + pay * (pbz * pcx - pbx * pcz) +
                           paz * (pbx * pcy - pby * pcx);
                    double ux = pbx - pax, uy = pby - pay, uz = pbz - paz;
                    double vx = pcx - pax, vy = pcy - pay, vz = pcz - paz;
                    double nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;
                    submeshTwice += System.Math.Sqrt(nx * nx + ny * ny + nz * nz);
                    sx += nx;
                    sy += ny;
                    sz += nz;
                }
                SubmeshAreas[task.SubmeshStart + s] = submeshTwice * 0.5d;
                twice += submeshTwice;
                total += count;
            }

            // The border: every edge of the welded mesh counted over all submeshes; one used once is on it.
            int edgeMask = MassTableSize(total) - 1;
            for (int i = 0; i <= edgeMask; i++)
                EdgeKeys[i] = -1L;
            for (int k = 0; k + 2 < total; k += 3)
            {
                int ia = Indices[k], ib = Indices[k + 1], ic = Indices[k + 2];
                if ((uint)ia >= (uint)vertexCount || (uint)ib >= (uint)vertexCount || (uint)ic >= (uint)vertexCount)
                    continue;
                int a = Canonical[ia], b = Canonical[ib], c = Canonical[ic];
                CountEdge(a, b, edgeMask);
                CountEdge(b, c, edgeMask);
                CountEdge(c, a, edgeMask);
            }
            // The border's loops (union-find over its vertices), each capped with a fan from its centroid: the
            // volume is then the one the mesh bounds, also where it is open at its ends (an uncapped shaft, a
            // spring's wire, a pipe, a tyre at its beads, a pane drawn as two loose faces).
            double border = 0d;
            long edges = 0L, uses = 0L;
            for (int i = 0; i < vertexCount; i++)
                Parent[i] = -1;
            for (int i = 0; i <= edgeMask; i++)
            {
                long key = EdgeKeys[i];
                if (key < 0L)
                    continue;
                edges++;
                uses += EdgeCounts[i];
                if (EdgeCounts[i] != 1)
                    continue;
                int a = (int)(key >> 32), b = (int)(key & 0xffffffffL);
                Vector3 d = vertices[b] - vertices[a];
                double wx = m00 * d.x + m01 * d.y + m02 * d.z, wy = m10 * d.x + m11 * d.y + m12 * d.z,
                    wz = m20 * d.x + m21 * d.y + m22 * d.z;
                border += System.Math.Sqrt(wx * wx + wy * wy + wz * wz);
                int ra = Find(Touch(a)), rb = Find(Touch(b));
                if (ra != rb)
                    Parent[ra] = rb;
            }
            if (border > 0d)
            {
                for (int i = 0; i <= edgeMask; i++)
                {
                    long key = EdgeKeys[i];
                    if (key < 0L || EdgeCounts[i] != 1)
                        continue;
                    Vector3 pa = vertices[(int)(key >> 32)], pb = vertices[(int)(key & 0xffffffffL)];
                    float length = (pb - pa).magnitude;
                    int root = Find((int)(key >> 32));
                    Vector3 middle = (pa + pb) * (0.5f * length);
                    LoopSums[root] += new Vector4(middle.x, middle.y, middle.z, length);
                }
                for (int i = 0; i <= edgeMask; i++)
                {
                    long key = EdgeKeys[i];
                    if (key < 0L || EdgeCounts[i] != 1)
                        continue;
                    int a = (int)(key >> 32), b = (int)(key & 0xffffffffL);
                    Vector4 sum = LoopSums[Find(a)];
                    if (sum.w <= 0f)
                        continue;
                    // The cap runs along the edge the other way round from its triangle: (to, from, centroid).
                    bool forward = EdgeForward[i] != 0;
                    Vector3 from = vertices[forward ? a : b], to = vertices[forward ? b : a];
                    Vector3 centroid = new Vector3(sum.x, sum.y, sum.z) / sum.w;
                    six += SignedSix(to, from, centroid, cx, cy, cz, m);
                }
            }

            result.Volume = System.Math.Abs(six) / 6d;
            result.Area = twice * 0.5d;
            result.VectorArea = System.Math.Sqrt(sx * sx + sy * sy + sz * sz) * 0.5d;
            result.Boundary = border;
            // Every face drawn twice, back to back (an edge in four triangles on average rather than two): one copy
            // counts.
            if (edges > 0L && uses * 2L >= edges * 7L)
            {
                result.Volume *= 0.5d;
                result.Area *= 0.5d;
                result.VectorArea *= 0.5d;
                for (int s = 0; s < submeshes; s++)
                    SubmeshAreas[task.SubmeshStart + s] *= 0.5d;
            }
            return result;
        }

        // A welded vertex joins the border's union-find (its own loop at first).
        private int Touch(int vertex)
        {
            if (Parent[vertex] < 0)
            {
                Parent[vertex] = vertex;
                LoopSums[vertex] = Vector4.zero;
            }
            return vertex;
        }

        private int Find(int vertex)
        {
            while (Parent[vertex] != vertex)
            {
                Parent[vertex] = Parent[Parent[vertex]];
                vertex = Parent[vertex];
            }
            return vertex;
        }

        // Six times the signed volume of the tetrahedron (centre, a, b, c), in world offsets from the centre.
        private static double SignedSix(Vector3 a, Vector3 b, Vector3 c, double cx, double cy, double cz,
            Matrix4x4 m)
        {
            double ax = a.x - cx, ay = a.y - cy, az = a.z - cz;
            double bx = b.x - cx, by = b.y - cy, bz = b.z - cz;
            double qx = c.x - cx, qy = c.y - cy, qz = c.z - cz;
            double pax = m.m00 * ax + m.m01 * ay + m.m02 * az, pay = m.m10 * ax + m.m11 * ay + m.m12 * az,
                paz = m.m20 * ax + m.m21 * ay + m.m22 * az;
            double pbx = m.m00 * bx + m.m01 * by + m.m02 * bz, pby = m.m10 * bx + m.m11 * by + m.m12 * bz,
                pbz = m.m20 * bx + m.m21 * by + m.m22 * bz;
            double pcx = m.m00 * qx + m.m01 * qy + m.m02 * qz, pcy = m.m10 * qx + m.m11 * qy + m.m12 * qz,
                pcz = m.m20 * qx + m.m21 * qy + m.m22 * qz;
            return pax * (pby * pcz - pbz * pcy) + pay * (pbz * pcx - pbx * pcz) + paz * (pbx * pcy - pby * pcx);
        }

        // Counts the edge a-b of a triangle that runs from a to b; the first triangle's direction is kept.
        private void CountEdge(int a, int b, int mask)
        {
            if (a == b)
                return;
            bool forward = a < b;
            if (!forward)
            {
                int swap = a;
                a = b;
                b = swap;
            }
            long key = ((long)a << 32) | (uint)b;
            int slot = HashEdge(key) & mask;
            while (true)
            {
                long stored = EdgeKeys[slot];
                if (stored < 0L)
                {
                    EdgeKeys[slot] = key;
                    EdgeCounts[slot] = 1;
                    EdgeForward[slot] = forward ? (byte)1 : (byte)0;
                    return;
                }
                if (stored == key)
                {
                    EdgeCounts[slot]++;
                    return;
                }
                slot = (slot + 1) & mask;
            }
        }
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct MassFloatBits
    {
        [FieldOffset(0)] public float Float;
        [FieldOffset(0)] public int Int;
    }

    // A position's hash from its components' bits (0 and -0 alike), non-negative.
    private static int HashPosition(Vector3 p)
    {
        unchecked
        {
            int h = Bits(p.x) * 73856093 ^ Bits(p.y) * 19349663 ^ Bits(p.z) * 83492791;
            h ^= h >> 15;
            h *= 0x2c1b3c6d;
            h ^= h >> 12;
            return h & 0x7fffffff;
        }
    }

    private static int Bits(float value) => value == 0f ? 0 : new MassFloatBits { Float = value }.Int;

    private static int HashEdge(long key)
    {
        unchecked
        {
            ulong x = (ulong)key;
            x ^= x >> 33;
            x *= 0xff51afd7ed558ccdUL;
            x ^= x >> 33;
            return (int)(x & 0x7fffffffUL);
        }
    }

    // ---------------------------------------------------------------- classes

    // The class of the keyword found first in the text (a longer keyword at the same place wins); a plastic named as
    // glass-filled or GF is a reinforced plastic, copper with a jacket or insulation is a cable.
    private static MassClass ClassifyText(string text)
    {
        if (string.IsNullOrEmpty(text))
            return MassClass.Unknown;
        int best = int.MaxValue, bestLength = 0;
        MassClass found = MassClass.Unknown;
        for (int i = 0; i < MassTextKeywords.Length; i++)
        {
            string keyword = MassTextKeywords[i].Word;
            int at = IndexOfWord(text, keyword);
            if (at < 0 || at > best || (at == best && keyword.Length <= bestLength))
                continue;
            best = at;
            bestLength = keyword.Length;
            found = MassTextKeywords[i].Class;
        }
        if (found == MassClass.Plastic && (IndexOfWord(text, "gf") >= 0 || IndexOfWord(text, "gf30") >= 0 ||
                                           Contains(text, "-gf") || Contains(text, "glass")))
            found = MassClass.ReinforcedPlastic;
        if (found == MassClass.Copper && (Contains(text, "pvc") || Contains(text, "jacket") ||
                                          Contains(text, "insulat") || Contains(text, "braid")))
            found = MassClass.Cable;
        return found;
    }

    private static MassClass ClassifyRenderMaterial(Material material)
    {
        if (material == null)
            return MassClass.Unknown;
        string name = material.name;
        for (int i = 0; i < MassRenderKeywords.Length; i++)
            if (Contains(name, MassRenderKeywords[i].Word))
                return MassRenderKeywords[i].Class;
        return MassClass.Unknown;
    }

    // True when the text has one of the words.
    private static bool HasWord(string text, string[] words)
    {
        if (string.IsNullOrEmpty(text))
            return false;
        for (int i = 0; i < words.Length; i++)
            if (IndexOfWord(text, words[i]) >= 0)
                return true;
        return false;
    }

    // A tube's wall the text states after its diameter ("Steel E355, Ø48 x 1.8"), in metres; 0 when none.
    private static float ParseWall(string text)
    {
        if (string.IsNullOrEmpty(text))
            return 0f;
        int diameter = text.IndexOf('\u00d8');
        if (diameter < 0)
            return 0f;
        int times = text.IndexOf(" x ", diameter, System.StringComparison.Ordinal);
        if (times < 0)
            return 0f;
        int start = times + 3, end = start;
        while (end < text.Length && (char.IsDigit(text[end]) || text[end] == '.'))
            end++;
        return end > start && float.TryParse(text.Substring(start, end - start),
            System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture,
            out float millimetres) && millimetres > 0f && millimetres < 20f
            ? millimetres * 0.001f
            : 0f;
    }

    // A thickness the text states in millimetres ("Steel S355, 3 mm", "DP600, 1.2 mm"), in metres; 0 when none.
    private static float ParseThickness(string text)
    {
        if (string.IsNullOrEmpty(text))
            return 0f;
        int unit = text.IndexOf(" mm", System.StringComparison.OrdinalIgnoreCase);
        if (unit <= 0)
            return 0f;
        int start = unit;
        while (start > 0 && (char.IsDigit(text[start - 1]) || text[start - 1] == '.'))
            start--;
        if (start == unit)
            return 0f;
        return float.TryParse(text.Substring(start, unit - start), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out float millimetres) && millimetres > 0f &&
            millimetres < 50f
            ? millimetres * 0.001f
            : 0f;
    }

    // The keyword's place in the text (case ignored) where it starts a word, or -1; a short keyword (a code such as
    // "abs" or "pom") must end one too.
    private static int IndexOfWord(string text, string keyword)
    {
        int from = 0;
        bool whole = keyword.Length <= 4;
        while (from < text.Length)
        {
            int at = text.IndexOf(keyword, from, System.StringComparison.OrdinalIgnoreCase);
            if (at < 0)
                return -1;
            int end = at + keyword.Length;
            if ((at == 0 || !char.IsLetterOrDigit(text[at - 1])) &&
                (!whole || end >= text.Length || !char.IsLetter(text[end])))
                return at;
            from = at + 1;
        }
        return -1;
    }

    private static bool Contains(string text, string part) =>
        text.IndexOf(part, System.StringComparison.OrdinalIgnoreCase) >= 0;
}
