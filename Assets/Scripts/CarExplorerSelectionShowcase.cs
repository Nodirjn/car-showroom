using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.XR;

/// <summary>
/// The selection as a product shot. The selected part keeps its own material (no tint, no property block: it stays in
/// the SRP Batcher); instead it gets:
/// <list type="bullet">
/// <item>Outline: a thin blue line (CarExplorerHudStyle.Blue, with a brighter core) round the selected node as a
/// whole, and a thinner, half-transparent one round the hovered node. An inverted hull (Resources/
/// AurelleSelectionOutline.shader) drawn every frame with Graphics.RenderMesh: a copy of each mesh with its normals
/// averaged by position (made once per mesh, a few per frame after a selection, and cached), pushed out on screen
/// about 2.5 pixels at 1080 lines on the desktop and about 0.08 degrees in XR. On the desktop a stencil union comes
/// first: every outlined renderer of the set writes its stencil bit wherever it covers the screen (no colour, no depth
/// test), and the hulls draw only where that bit is clear, so an assembly of many parts (the V6's valves, brackets
/// and hoses) gets one line round the silhouette of the whole node instead of one round every part. Each hull also
/// sets the bit where it draws, so every pixel of the line is drawn once. Quest draws only the hull (one extra draw
/// per outlined renderer). Hidden, isolated-away, cut-away and glass renderers get none; at most OutlineMaxRenderers
/// renderers (the largest on screen) are outlined.</item>
/// <item>Product light: runtime spots 'Car Explorer Selection Key' (4800 K, from the viewer's side, 35 degrees left and
/// 25 up), 'Car Explorer Selection Rim' (6500 K, behind the part, a little above) and, on the desktop high tier,
/// 'Car Explorer Selection Sweep', a narrow spot that glides once over the part on each new selection (elsewhere the
/// rim makes that swing; on Quest the key, by less). The key gives the part about 1.5 times the irradiance the hall's
/// key gives the car, with soft shadows on the desktop high tier only. Quest gets the key alone, without shadows.</item>
/// <item>Focus (desktop high tier, cameras with post-processing): a runtime global volume 'Car Explorer Selection Focus'
/// (priority 21) lowers the exposure by FocusExposureDrop and adds a light vignette relative to whatever the hall's and
/// the exhibit's volumes give; the key makes up for it on the part.</item>
/// <item>Idle turn: a taken-out assembly that is selected turns slowly (IdleTurnSpeed) through its own turn (UserYaw)
/// once nothing has touched it for IdleTurnDelay, only where its whole turn circle has room (HasTurnRoom, the Rotate
/// slider's rule) and while no callouts label it; any grab, slider, press or new selection stops it where it is.
/// Paused with the ambient motion (AurelleAmbientMotion.Paused, the check and shot tools).</item>
/// </list>
/// Lights fade in over ProductFadeIn and out over ProductFadeOut; with nothing selected they, the volume and the outline
/// are off and nothing runs. Allocation-free per frame; it allocates at the first use and when the selection or the
/// hover changes.
/// </summary>
public sealed partial class CarExplorerController
{
    private const string OutlineShaderResource = "AurelleSelectionOutline";
    private const string OutlineShaderName = "Aurelle/Selection Outline";
    private const string ProductKeyName = "Car Explorer Selection Key";
    private const string ProductRimName = "Car Explorer Selection Rim";
    private const string ProductSweepName = "Car Explorer Selection Sweep";
    private const string SelectionFocusName = "Car Explorer Selection Focus";
    private const string RigKeyPath = "Showroom Lighting/Showroom Key Spot";
    private const string HallPostVolumePath = "Showroom Lighting/Aurelle Post Volume";

    // Outline: widths in pixels at 1080 lines (desktop) and in degrees (XR); the core is the brighter inner part of the
    // line; the hover's line is thinner and half transparent.
    private const float OutlinePixels = 2.5f;
    private const float OutlineCorePixels = 1.1f;
    private const float HoverOutlinePixels = 1.5f;
    private const float OutlineDegreesXr = 0.08f;
    private const float OutlineCoreDegreesXr = 0.035f;
    private const float HoverOutlineDegreesXr = 0.05f;
    private const float HoverOutlineAlpha = 0.5f;
    // The hull sits a hair behind the part's surface (metres along the eye's ray).
    private const float OutlineHullDepthPush = 0.001f;
    // Without the mask (Quest) the hull sits this far behind instead.
    private const float OutlineLeanDepthPush = 0.03f;
    private const int OutlineMaxRenderers = 400;
    // Smoothed meshes made per frame after a selection (vertices), and the weld distance (mesh units).
    private const int OutlineWeldBudget = 60000;
    // Quest: a smaller weld budget, so the welding stays near a millisecond of the frame.
    private const int OutlineWeldBudgetLean = 8000;
    private const float OutlineWeldEpsilon = 1e-4f;
    // After the opaque and alpha-tested geometry, inside URP's opaque pass (sorted by queue first): both masks, then
    // the selection's core, the selection's line round it, and the hover's line last (it never covers the selection's).
    private const int OutlineMaskQueue = (int)RenderQueue.AlphaTest + 20;
    private const int OutlineCoreQueue = (int)RenderQueue.AlphaTest + 30;
    private const int OutlineHullQueue = (int)RenderQueue.AlphaTest + 35;
    private const int HoverHullQueue = (int)RenderQueue.AlphaTest + 40;
    // Stencil bits no URP 17.3 feature uses in this project's camera targets (user bits 0-1; bits 2-3 are stencil
    // LOD cross-fade, 4-6 the deferred renderer, 7 reserved): the selection's union and line, the hover's.
    private const int OutlineSelectionBit = 1 << 1;
    private const int OutlineHoverBit = 1 << 0;
    private static readonly Color OutlineCoreColor = new Color(0.46f, 0.8f, 0.97f, 1f);

    // Product light. Fades; the key's place (degrees left and up from the line from the part to the eye), the rim's
    // (round from that line, and above the horizontal), their distance (at least ProductMinDistance, else
    // ProductDistanceShare of the selection's bounding radius), their colour temperatures and their irradiance at the
    // part as shares of what the hall's key gives the car (ProductRigFallback when the hall has none).
    private const float ProductFadeIn = 0.35f;
    private const float ProductFadeOut = 0.25f;
    private const float ProductKeyYaw = 35f;
    private const float ProductKeyPitch = 25f;
    private const float ProductRimYaw = -150f;
    private const float ProductRimPitch = 20f;
    private const float ProductSweepPitch = 12f;
    private const float ProductMinDistance = 1.2f;
    private const float ProductDistanceShare = 2.5f;
    private const float ProductRangeShare = 1.5f;
    // Cone edges as shares of the bounding radius (the inner and the outer edge): the key and the rim just cover the
    // part, so little falls on the floor and the car round it; the sweep is narrower.
    private const float ProductConeInner = 0.55f;
    private const float ProductConeOuter = 1f;
    private const float ProductSweepConeInner = 0.45f;
    private const float ProductSweepConeOuter = 0.9f;
    private const float ProductKeyTemperature = 4800f;
    private const float ProductRimTemperature = 6500f;
    private const float ProductKeyShare = 1.5f;
    private const float ProductRimShare = 1f;
    private const float ProductSweepShare = 2f;
    private const float ProductRigFallback = 3.1f;
    private const float ProductKeyShadowStrength = 0.85f;
    // The sweep: once per new selection over ProductSweepSeconds, ProductSweepAngle round the part along the view's
    // right (Quest: the key, by ProductSweepAngleQuest); the rim's swing peaks at ProductRimPeak of its own level.
    private const float ProductSweepSeconds = 1.1f;
    private const float ProductSweepAngle = 70f;
    private const float ProductSweepAngleQuest = 25f;
    private const float ProductRimPeak = 2f;
    private const float ProductKeyPeakQuest = 1.5f;
    // Bounds are read again while anything can move them, else at this interval.
    private const float ProductBoundsInterval = 0.25f;

    // Focus: relative to the hall's (and the exhibit's) post-processing.
    private const float FocusExposureDrop = 0.3f;
    private const float FocusVignette = 0.22f;
    private const float FocusVignetteSmoothness = 0.5f;
    private const float FocusPriority = 21f;
    private const int HighTierLevel = 5;
    private const int QuestTierLevel = 1;

    // Idle turn.
    private const float IdleTurnDelay = 1.5f;
    private const float IdleTurnSpeed = 10f;
    private const float IdleTurnRoomInterval = 0.5f;
    private const float IdleTurnNotifyInterval = 1f;

    private static readonly int OutlineColorId = Shader.PropertyToID("_OutlineColor");
    private static readonly int OutlinePixelsId = Shader.PropertyToID("_OutlinePixels");
    private static readonly int OutlineAngleId = Shader.PropertyToID("_OutlineAngle");
    private static readonly int OutlinePushId = Shader.PropertyToID("_OutlinePush");
    private static readonly int OutlineDepthPushId = Shader.PropertyToID("_OutlineDepthPush");
    private static readonly int OutlineCullId = Shader.PropertyToID("_Cull");
    private static readonly int OutlineZTestId = Shader.PropertyToID("_ZTest");
    private static readonly int OutlineSrcBlendId = Shader.PropertyToID("_SrcBlend");
    private static readonly int OutlineDstBlendId = Shader.PropertyToID("_DstBlend");
    private static readonly int OutlineColorMaskId = Shader.PropertyToID("_ColorMask");
    private static readonly int OutlineStencilRefId = Shader.PropertyToID("_StencilRef");
    private static readonly int OutlineStencilReadMaskId = Shader.PropertyToID("_StencilReadMask");
    private static readonly int OutlineStencilWriteMaskId = Shader.PropertyToID("_StencilWriteMask");
    private static readonly int OutlineStencilCompId = Shader.PropertyToID("_StencilComp");
    private static readonly int OutlineStencilPassId = Shader.PropertyToID("_StencilPass");
    private static readonly int GhostHighlightColorId = Shader.PropertyToID("_HighlightColor");
    private static readonly OutlineDrawOrder OutlineByWeight = new OutlineDrawOrder();

    // One outlined renderer: its part, its own mesh and the smoothed copy (null until made; its own mesh when it is
    // not readable), and its size on screen when the set was made (the cap keeps the largest).
    private struct OutlineDraw
    {
        public Renderer Renderer;
        public Part Part;
        public Mesh Source;
        public Mesh Smoothed;
        public int SubMeshes;
        public float Weight;
    }

    private sealed class OutlineDrawOrder : IComparer<OutlineDraw>
    {
        public int Compare(OutlineDraw a, OutlineDraw b) => b.Weight.CompareTo(a.Weight);
    }

    private bool productResolved;
    private Shader outlineShader;
    private Material outlineMaskMaterial, outlineHullMaterial, outlineCoreMaterial, hoverMaskMaterial,
        hoverHullMaterial;
    private RenderParams outlineMaskParams, outlineHullParams, outlineCoreParams, hoverMaskParams, hoverHullParams;
    private bool outlineXr;
    private bool outlineXrKnown;
    private bool outlineLean;
    private bool outlineLeanKnown;
    private OutlineDraw[] selectionDraws = new OutlineDraw[0];
    private int selectionDrawCount;
    private OutlineDraw[] hoverDraws = new OutlineDraw[0];
    private int hoverDrawCount;
    // The nodes the two sets were made for (the selection as seen by the showcase, and the hover).
    private Node productNode;
    private Node hoverOutlineNode;
    private bool outlineCapLogged;
    // Smoothed copies by source mesh (a mesh that is not readable maps to itself), and the meshes waiting for one.
    private readonly Dictionary<Mesh, Mesh> outlineMeshes = new Dictionary<Mesh, Mesh>();
    private readonly List<Mesh> outlinePending = new List<Mesh>();
    private readonly HashSet<Mesh> outlinePendingSet = new HashSet<Mesh>();
    // The planar mirror's layer (AurellePlanarReflection moves the car there at Ultra); the outline is drawn on
    // Default instead, so the mirror camera, which renders only that layer, does not reflect it. -1 when none.
    private int planarMirrorLayer = -1;
    private readonly Dictionary<Vector3Int, int> weldCells = new Dictionary<Vector3Int, int>();
    private readonly List<Vector3> weldVertices = new List<Vector3>();
    private readonly List<Vector3> weldNormals = new List<Vector3>();
    private readonly List<Vector3> weldSums = new List<Vector3>();
    private readonly List<int> weldCellOf = new List<int>();
    private readonly List<int> weldIndices = new List<int>();
    private readonly List<int> weldTriangles = new List<int>();

    // Product light: the tier it was set up for, the lights, the fade, the sweep and the selection's bounds.
    private bool productQuest;
    private bool productHigh;
    private Light productKey, productRim, productSweep;
    private bool productLightsOn;
    private float productLevel;
    private float productSweepClock = -1f;
    private Bounds productBounds;
    private bool productBoundsValid;
    private float productBoundsNext;
    private Light rigKeyLight;
    private Camera focusCamera;
    private UniversalAdditionalCameraData focusCameraData;

    // Focus volume and the hall's own values it is relative to.
    private GameObject selectionFocusObject;
    private Volume selectionFocusVolume;
    private VolumeProfile selectionFocusProfile;
    private ColorAdjustments selectionFocusAdjustments;
    private Vignette selectionFocusVignette;
    private float selectionFocusLevel;
    private float hallExposure;
    private float hallVignette;
    private int hallVolumeLayer;

    // Ghost glass highlight in the panel's blue (set once per glass material pair).
    private Material ghostHighlightBlueFor;

    // Idle turn.
    private bool idleTurning;
    private float idleTurnClock;
    private float idleTurnRoomNext;
    private float idleTurnNotifyNext;
    private readonly List<MotionTrack> idleTurnTracks = new List<MotionTrack>();

    // ---------------------------------------------------------------- every frame (CarExplorerController.Update)

    private void UpdateSelectionShowcase()
    {
        bool selectionChanged = selected != productNode;
        // Nothing selected, hovered, fading or turning: nothing runs.
        if (selected == null && hovered == null && !selectionChanged && hoverOutlineNode == null && productLevel <= 0f &&
            selectionFocusLevel <= 0f && !idleTurning)
            return;
        if (!productResolved)
            ResolveSelectionShowcase();
        float deltaTime = Time.deltaTime;
        UseBlueGhostHighlight();
        if (selectionChanged)
            OnShowcaseSelection();
        if (hovered != hoverOutlineNode)
        {
            hoverOutlineNode = hovered;
            hoverDrawCount = BuildOutlineDraws(hovered, ref hoverDraws);
        }
        BuildPendingOutlineMeshes();
        UpdateIdleTurn(deltaTime, selectionChanged);
        UpdateProductBounds(selectionChanged);
        UpdateProductLights(deltaTime);
        UpdateSelectionFocus(deltaTime);
        DrawSelectionOutlines();
    }

    private void OnShowcaseSelection()
    {
        productNode = selected;
        selectionDrawCount = BuildOutlineDraws(selected, ref selectionDraws);
        productBoundsNext = 0f;
        if (selected == null)
            return;
        int level = QualitySettings.GetQualityLevel();
        productQuest = level <= QuestTierLevel;
        productHigh = level >= HighTierLevel && !XRSettings.isDeviceActive;
        EnsureProductLights();
        productSweepClock = 0f;
    }

    // ---------------------------------------------------------------- set-up and clean-up

    // Once, at the first selection or hover: the shader and its materials, the hall's key and post volume.
    private void ResolveSelectionShowcase()
    {
        productResolved = true;
        AurellePlanarReflection planar = FindAnyObjectByType<AurellePlanarReflection>(FindObjectsInactive.Include);
        planarMirrorLayer = planar != null ? planar.mirrorLayer : -1;
        outlineShader = Resources.Load<Shader>(OutlineShaderResource);
        if (outlineShader == null)
            outlineShader = Shader.Find(OutlineShaderName);
        if (outlineShader == null || !outlineShader.isSupported)
        {
            outlineShader = null;
            Debug.LogWarning("[Car Explorer] Shader '" + OutlineShaderName + "' is unavailable; the selection has no " +
                             "outline.");
        }
        else
        {
            Color blue = CarExplorerHudStyle.Blue;
            Color hoverBlue = new Color(blue.r, blue.g, blue.b, HoverOutlineAlpha);
            // The masks: the set's bit wherever any of its renderers covers the screen (ZTest Always: the union of
            // the whole node, also where another part stands in front of it).
            outlineMaskMaterial = CreateOutlineMaterial("Car Explorer Selection Outline (mask)", OutlineMaskQueue,
                blue, 0f, 0f, CullMode.Off, CompareFunction.Always, false, OutlineSelectionBit, OutlineSelectionBit,
                CompareFunction.Always);
            // The selection's core and line: only where its bit is clear, setting it (each pixel drawn once).
            outlineCoreMaterial = CreateOutlineMaterial("Car Explorer Selection Outline (core)", OutlineCoreQueue,
                OutlineCoreColor, OutlineCorePixels, OutlineHullDepthPush, CullMode.Front, CompareFunction.LessEqual,
                true, OutlineSelectionBit, OutlineSelectionBit, CompareFunction.NotEqual);
            outlineHullMaterial = CreateOutlineMaterial("Car Explorer Selection Outline", OutlineHullQueue, blue,
                OutlinePixels, OutlineHullDepthPush, CullMode.Front, CompareFunction.LessEqual, true,
                OutlineSelectionBit, OutlineSelectionBit, CompareFunction.NotEqual);
            hoverMaskMaterial = CreateOutlineMaterial("Car Explorer Hover Outline (mask)", OutlineMaskQueue, hoverBlue,
                0f, 0f, CullMode.Off, CompareFunction.Always, false, OutlineHoverBit, OutlineHoverBit,
                CompareFunction.Always);
            // The hover's line: only where neither bit is set (reference 1 Greater than the two bits read: both 0), so
            // it covers neither the hovered node nor the selection and its line.
            hoverHullMaterial = CreateOutlineMaterial("Car Explorer Hover Outline", HoverHullQueue, hoverBlue,
                HoverOutlinePixels, OutlineHullDepthPush, CullMode.Front, CompareFunction.LessEqual, true,
                OutlineHoverBit, OutlineHoverBit | OutlineSelectionBit, CompareFunction.Greater);
            outlineMaskParams = CreateOutlineParams(outlineMaskMaterial);
            outlineHullParams = CreateOutlineParams(outlineHullMaterial);
            outlineCoreParams = CreateOutlineParams(outlineCoreMaterial);
            hoverMaskParams = CreateOutlineParams(hoverMaskMaterial);
            hoverHullParams = CreateOutlineParams(hoverHullMaterial);
        }

        GameObject rigKey = GameObject.Find(RigKeyPath);
        if (rigKey != null)
            rigKey.TryGetComponent(out rigKeyLight);
        hallExposure = 0f;
        hallVignette = 0f;
        GameObject post = GameObject.Find(HallPostVolumePath);
        hallVolumeLayer = post != null ? post.layer : 0;
        if (post != null && post.TryGetComponent(out Volume postVolume) && postVolume.sharedProfile != null)
        {
            if (postVolume.sharedProfile.TryGet(out ColorAdjustments adjustments) &&
                adjustments.postExposure.overrideState)
                hallExposure = adjustments.postExposure.value;
            if (postVolume.sharedProfile.TryGet(out Vignette vignette) && vignette.intensity.overrideState)
                hallVignette = vignette.intensity.value;
        }
    }

    // Every set-up writes its own bit where it passes (Pass Replace, write mask = the bit) and reads readMask.
    private Material CreateOutlineMaterial(string materialName, int queue, Color color, float pixels, float depthPush,
        CullMode cull, CompareFunction depthTest, bool drawsColour, int stencilBit, int readMask,
        CompareFunction stencilCompare)
    {
        var material = new Material(outlineShader) { name = materialName, hideFlags = HideFlags.DontSave };
        material.SetColor(OutlineColorId, color);
        material.SetFloat(OutlinePixelsId, pixels);
        material.SetFloat(OutlineAngleId, 0f);
        material.SetFloat(OutlinePushId, pixels > 0f ? 1f : 0f);
        material.SetFloat(OutlineDepthPushId, depthPush);
        material.SetFloat(OutlineCullId, (float)cull);
        material.SetFloat(OutlineZTestId, (float)depthTest);
        material.SetFloat(OutlineSrcBlendId, (float)(drawsColour ? BlendMode.SrcAlpha : BlendMode.One));
        material.SetFloat(OutlineDstBlendId, (float)(drawsColour ? BlendMode.OneMinusSrcAlpha : BlendMode.Zero));
        material.SetFloat(OutlineColorMaskId, drawsColour ? 15f : 0f);
        material.SetFloat(OutlineStencilRefId, stencilBit);
        material.SetFloat(OutlineStencilReadMaskId, readMask);
        material.SetFloat(OutlineStencilWriteMaskId, stencilBit);
        material.SetFloat(OutlineStencilCompId, (float)stencilCompare);
        material.SetFloat(OutlineStencilPassId, (float)StencilOp.Replace);
        material.enableInstancing = true;
        material.renderQueue = queue;
        return material;
    }

    private static RenderParams CreateOutlineParams(Material material)
    {
        return new RenderParams(material)
        {
            shadowCastingMode = ShadowCastingMode.Off,
            receiveShadows = false,
            lightProbeUsage = LightProbeUsage.Off,
            reflectionProbeUsage = ReflectionProbeUsage.Off,
            motionVectorMode = MotionVectorGenerationMode.ForceNoMotion
        };
    }

    // The tier's lights, made once each (disabled until the fade starts).
    private void EnsureProductLights()
    {
        if (productKey == null)
            productKey = CreateProductLight(ProductKeyName, ProductKeyTemperature);
        if (!productQuest && productRim == null)
            productRim = CreateProductLight(ProductRimName, ProductRimTemperature);
        if (productHigh && productSweep == null)
            productSweep = CreateProductLight(ProductSweepName, ProductKeyTemperature);
        productKey.shadows = productHigh ? LightShadows.Soft : LightShadows.None;
    }

    private static Light CreateProductLight(string lightName, float temperature)
    {
        var lightObject = new GameObject(lightName);
        lightObject.SetActive(false);
        Light light = lightObject.AddComponent<Light>();
        light.type = LightType.Spot;
        light.color = Color.white;
        light.useColorTemperature = true;
        light.colorTemperature = temperature;
        light.shadows = LightShadows.None;
        light.shadowStrength = ProductKeyShadowStrength;
        light.shadowNearPlane = 0.05f;
        light.renderMode = LightRenderMode.ForcePixel;
        light.intensity = 0f;
        light.enabled = false;
        lightObject.SetActive(true);
        return light;
    }

    // At once off (the explorer is switched off): lights, volume, sweep and turn; the outline sets are dropped.
    private void ResetSelectionShowcase()
    {
        productLevel = 0f;
        selectionFocusLevel = 0f;
        productSweepClock = -1f;
        productBoundsValid = false;
        TurnProductLightsOff();
        if (selectionFocusVolume != null)
        {
            selectionFocusVolume.weight = 0f;
            selectionFocusVolume.enabled = false;
        }
        idleTurning = false;
        idleTurnClock = 0f;
        idleTurnTracks.Clear();
        productNode = null;
        hoverOutlineNode = null;
        selectionDrawCount = 0;
        hoverDrawCount = 0;
        Array.Clear(selectionDraws, 0, selectionDraws.Length);
        Array.Clear(hoverDraws, 0, hoverDraws.Length);
    }

    // Everything the showcase made (OnDestroy).
    private void DestroySelectionShowcase()
    {
        ResetSelectionShowcase();
        if (productKey != null) Destroy(productKey.gameObject);
        if (productRim != null) Destroy(productRim.gameObject);
        if (productSweep != null) Destroy(productSweep.gameObject);
        productKey = productRim = productSweep = null;
        if (selectionFocusObject != null) Destroy(selectionFocusObject);
        if (selectionFocusProfile != null)
        {
            // The profile's components are instances of their own (VolumeProfile.Add).
            foreach (VolumeComponent component in selectionFocusProfile.components)
                if (component != null)
                    Destroy(component);
            Destroy(selectionFocusProfile);
        }
        selectionFocusObject = null;
        selectionFocusVolume = null;
        selectionFocusProfile = null;
        selectionFocusAdjustments = null;
        selectionFocusVignette = null;
        DestroyOutlineMaterial(ref outlineMaskMaterial);
        DestroyOutlineMaterial(ref outlineHullMaterial);
        DestroyOutlineMaterial(ref outlineCoreMaterial);
        DestroyOutlineMaterial(ref hoverMaskMaterial);
        DestroyOutlineMaterial(ref hoverHullMaterial);
        foreach (KeyValuePair<Mesh, Mesh> pair in outlineMeshes)
            if (pair.Value != null && pair.Value != pair.Key)
                Destroy(pair.Value);
        outlineMeshes.Clear();
        outlinePending.Clear();
        outlinePendingSet.Clear();
        planarMirrorLayer = -1;
        outlineXrKnown = false;
        outlineLeanKnown = false;
        productResolved = false;
    }

    private static void DestroyOutlineMaterial(ref Material material)
    {
        if (material != null)
            Destroy(material);
        material = null;
    }

    // The X-ray glass's own highlight (the selection's and the hover's glow on the shell) in the panel's blue.
    private void UseBlueGhostHighlight()
    {
        if (ghostSolidMaterial == null || ghostGlassMaterial == null || ghostHighlightBlueFor == ghostSolidMaterial)
            return;
        ghostHighlightBlueFor = ghostSolidMaterial;
        ghostSolidMaterial.SetColor(GhostHighlightColorId, CarExplorerHudStyle.Blue);
        ghostGlassMaterial.SetColor(GhostHighlightColorId, CarExplorerHudStyle.Blue);
    }

    // ---------------------------------------------------------------- outline

    // The node's renderers with a mesh; above OutlineMaxRenderers only the largest on screen (when the set is made).
    private int BuildOutlineDraws(Node node, ref OutlineDraw[] draws)
    {
        Array.Clear(draws, 0, draws.Length);
        if (node == null)
            return 0;
        int count = 0;
        foreach (Part part in node.AllParts)
        {
            if (part.Renderers == null)
                continue;
            foreach (Renderer renderer in part.Renderers)
            {
                if (!(renderer is MeshRenderer) || !renderer.TryGetComponent(out MeshFilter filter) ||
                    filter.sharedMesh == null)
                    continue;
                if (count == draws.Length)
                    Array.Resize(ref draws, Mathf.Max(16, count * 2));
                Mesh mesh = filter.sharedMesh;
                draws[count++] = new OutlineDraw
                {
                    Renderer = renderer, Part = part, Source = mesh, SubMeshes = mesh.subMeshCount
                };
            }
        }
        if (count > OutlineMaxRenderers)
        {
            Vector3 eye = viewCamera != null ? viewCamera.transform.position : carRestCenter;
            for (int i = 0; i < count; i++)
            {
                Bounds bounds = draws[i].Renderer.bounds;
                draws[i].Weight = bounds.extents.magnitude / Mathf.Max(0.1f, Vector3.Distance(eye, bounds.center));
            }
            Array.Sort(draws, 0, count, OutlineByWeight);
            if (!outlineCapLogged)
            {
                outlineCapLogged = true;
                Debug.Log("[Car Explorer] Selection outline: " + count + " renderers in '" + node.Info.NameEnglish +
                          "'; the " + OutlineMaxRenderers + " largest on screen are outlined.");
            }
            Array.Clear(draws, OutlineMaxRenderers, count - OutlineMaxRenderers);
            count = OutlineMaxRenderers;
        }
        // The smoothed copies made so far (the product light uses the set without the outline's shader too); the
        // missing ones are queued by DrawOutlineSet, only for renderers that are actually outlined.
        for (int i = 0; i < count && outlineShader != null; i++)
            if (outlineMeshes.TryGetValue(draws[i].Source, out Mesh smoothed))
                draws[i].Smoothed = smoothed;
        return count;
    }

    // A few smoothed meshes per frame (OutlineWeldBudget vertices, OutlineWeldBudgetLean on Quest), so a big
    // selection does not stall a frame: a mesh that would overrun the budget waits for the next frame unless it is the
    // first of this one. Until its copy is made a renderer is outlined with its own normals.
    private void BuildPendingOutlineMeshes()
    {
        int budget = QualitySettings.GetQualityLevel() <= QuestTierLevel ? OutlineWeldBudgetLean : OutlineWeldBudget;
        bool first = true;
        while (outlinePending.Count > 0)
        {
            int last = outlinePending.Count - 1;
            Mesh source = outlinePending[last];
            if (source == null || outlineMeshes.ContainsKey(source))
            {
                outlinePending.RemoveAt(last);
                outlinePendingSet.Remove(source);
                continue;
            }
            int cost = Mathf.Max(1, source.vertexCount);
            if (!first && cost > budget)
                break;
            outlinePending.RemoveAt(last);
            outlinePendingSet.Remove(source);
            outlineMeshes.Add(source, BuildOutlineMesh(source));
            budget -= cost;
            first = false;
        }
    }

    // A copy of the mesh for the hull: its positions, one submesh with every triangle, and normals averaged over the
    // vertices that share a position (within OutlineWeldEpsilon), so the pushed hull stays closed over hard edges.
    private Mesh BuildOutlineMesh(Mesh source)
    {
        if (!source.isReadable || source.vertexCount == 0)
            return source;
        source.GetVertices(weldVertices);
        source.GetNormals(weldNormals);
        int vertexCount = weldVertices.Count;
        bool hasNormals = weldNormals.Count == vertexCount;
        weldIndices.Clear();
        for (int s = 0; s < source.subMeshCount; s++)
        {
            if (source.GetTopology(s) != MeshTopology.Triangles)
                continue;
            source.GetTriangles(weldTriangles, s);
            weldIndices.AddRange(weldTriangles);
        }
        if (weldIndices.Count == 0)
            return source;

        weldCells.Clear();
        weldSums.Clear();
        weldCellOf.Clear();
        float scale = 1f / OutlineWeldEpsilon;
        for (int i = 0; i < vertexCount; i++)
        {
            Vector3 p = weldVertices[i];
            var key = new Vector3Int(Mathf.RoundToInt(p.x * scale), Mathf.RoundToInt(p.y * scale),
                Mathf.RoundToInt(p.z * scale));
            if (!weldCells.TryGetValue(key, out int cell))
            {
                cell = weldSums.Count;
                weldCells.Add(key, cell);
                weldSums.Add(Vector3.zero);
            }
            weldCellOf.Add(cell);
            if (hasNormals)
                weldSums[cell] += weldNormals[i];
        }
        if (!hasNormals)
        {
            // No normals: the faces' own (area weighted).
            for (int t = 0; t + 2 < weldIndices.Count; t += 3)
            {
                int a = weldIndices[t], b = weldIndices[t + 1], c = weldIndices[t + 2];
                Vector3 face = Vector3.Cross(weldVertices[b] - weldVertices[a], weldVertices[c] - weldVertices[a]);
                weldSums[weldCellOf[a]] += face;
                weldSums[weldCellOf[b]] += face;
                weldSums[weldCellOf[c]] += face;
            }
        }
        weldNormals.Clear();
        for (int i = 0; i < vertexCount; i++)
        {
            Vector3 sum = weldSums[weldCellOf[i]];
            weldNormals.Add(sum.sqrMagnitude > 1e-12f ? sum.normalized : Vector3.up);
        }

        var mesh = new Mesh
        {
            name = source.name + " (outline)",
            hideFlags = HideFlags.DontSave,
            indexFormat = vertexCount > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16
        };
        mesh.SetVertices(weldVertices);
        mesh.SetNormals(weldNormals);
        mesh.SetTriangles(weldIndices, 0, false);
        mesh.bounds = source.bounds;
        mesh.UploadMeshData(true);
        weldVertices.Clear();
        weldNormals.Clear();
        weldSums.Clear();
        weldCellOf.Clear();
        weldIndices.Clear();
        weldTriangles.Clear();
        weldCells.Clear();
        return mesh;
    }

    private void DrawSelectionOutlines()
    {
        if (outlineShader == null)
            return;
        bool xr = IsXrView();
        if (xr != outlineXr || !outlineXrKnown)
        {
            outlineXr = xr;
            outlineXrKnown = true;
            outlineHullMaterial.SetFloat(OutlineAngleId, xr ? OutlineDegreesXr * Mathf.Deg2Rad : 0f);
            outlineCoreMaterial.SetFloat(OutlineAngleId, xr ? OutlineCoreDegreesXr * Mathf.Deg2Rad : 0f);
            hoverHullMaterial.SetFloat(OutlineAngleId, xr ? HoverOutlineDegreesXr * Mathf.Deg2Rad : 0f);
        }
        // Quest: the hull alone (one draw per renderer), pushed further behind the part, so the line of a part over
        // another part of the selection just behind it stays hidden. Elsewhere the masks first (the union of each set),
        // then the core and the line round it (the queues order the draws, not the submission).
        bool lean = QualitySettings.GetQualityLevel() <= QuestTierLevel;
        if (lean != outlineLean || !outlineLeanKnown)
        {
            outlineLean = lean;
            outlineLeanKnown = true;
            float push = lean ? OutlineLeanDepthPush : OutlineHullDepthPush;
            outlineHullMaterial.SetFloat(OutlineDepthPushId, push);
            hoverHullMaterial.SetFloat(OutlineDepthPushId, push);
        }
        if (selected != null && selectionDrawCount > 0)
            DrawOutlineSet(selectionDraws, selectionDrawCount, ref outlineMaskParams, ref outlineHullParams,
                ref outlineCoreParams, lean, true);
        if (hovered != null && hoverDrawCount > 0 && !Contains(selected, hovered))
            DrawOutlineSet(hoverDraws, hoverDrawCount, ref hoverMaskParams, ref hoverHullParams,
                ref hoverHullParams, lean, false);
    }

    // True when `inner` is `outer` or lies under it (its hover outline would only repeat the selection's).
    private static bool Contains(Node outer, Node inner)
    {
        for (Node at = inner; at != null; at = at.Parent)
            if (at == outer)
                return true;
        return false;
    }

    private void DrawOutlineSet(OutlineDraw[] draws, int count, ref RenderParams mask, ref RenderParams hull,
        ref RenderParams core, bool lean, bool withCore)
    {
        for (int i = 0; i < count; i++)
        {
            Renderer renderer = draws[i].Renderer;
            // Quest: no mask, so the hull of a part that was not drawn (culled by AurelleQuestBudget's cull-only LOD
            // groups, which Graphics.RenderMesh ignores) would show as a solid blob; outline only what was rendered
            // last frame. The parts hidden behind the low proxy keep their outline.
            if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy ||
                (renderer.forceRenderingOff ? !IsHiddenByLowProxy(renderer) : lean && !renderer.isVisible))
                continue;
            Part part = draws[i].Part;
            if (part.IsolationHidden || part.Section == SectionCut.Hidden)
                continue;
            // Glass (the X-ray shell, a part the section's plane runs through) keeps its own highlight.
            if (ghostByRenderer.TryGetValue(renderer, out GhostRenderer ghost) && (ghost.Swapped || ghost.Target > 0f))
                continue;
            if (draws[i].Smoothed == null)
            {
                if (outlineMeshes.TryGetValue(draws[i].Source, out Mesh smoothed))
                    draws[i].Smoothed = smoothed;
                else if (outlinePendingSet.Add(draws[i].Source))
                    outlinePending.Add(draws[i].Source);
            }
            Mesh mesh = draws[i].Smoothed != null ? draws[i].Smoothed : draws[i].Source;
            int subMeshes = mesh == draws[i].Source ? draws[i].SubMeshes : 1;
            Matrix4x4 matrix = renderer.localToWorldMatrix;
            Bounds bounds = renderer.bounds;
            int layer = renderer.gameObject.layer;
            if (layer == planarMirrorLayer)
                layer = 0;
            for (int s = 0; s < subMeshes; s++)
            {
                if (!lean)
                {
                    mask.layer = layer;
                    mask.worldBounds = bounds;
                    Graphics.RenderMesh(in mask, mesh, s, matrix);
                }
                hull.layer = layer;
                hull.worldBounds = bounds;
                Graphics.RenderMesh(in hull, mesh, s, matrix);
                if (!lean && withCore)
                {
                    core.layer = layer;
                    core.worldBounds = bounds;
                    Graphics.RenderMesh(in core, mesh, s, matrix);
                }
            }
        }
    }

    // ---------------------------------------------------------------- product light

    // The selection's drawn bounds: again when the selection changes and while anything can move it, else every
    // ProductBoundsInterval.
    private void UpdateProductBounds(bool selectionChanged)
    {
        if (selected == null)
            return;
        float now = Time.unscaledTime;
        bool moving = transitionT < 1f || scrubbing || adjusting || returningParts.Count > 0 || idleTurning;
        if (!selectionChanged && !moving && now < productBoundsNext)
            return;
        productBoundsNext = now + ProductBoundsInterval;
        bool found = false;
        Bounds bounds = default;
        for (int i = 0; i < selectionDrawCount; i++)
        {
            Renderer renderer = selectionDraws[i].Renderer;
            if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy ||
                (renderer.forceRenderingOff && !IsHiddenByLowProxy(renderer)))
                continue;
            Part part = selectionDraws[i].Part;
            if (part.IsolationHidden || part.Section == SectionCut.Hidden)
                continue;
            if (!found)
            {
                bounds = renderer.bounds;
                found = true;
            }
            else
                bounds.Encapsulate(renderer.bounds);
        }
        productBoundsValid = found;
        if (found)
            productBounds = bounds;
    }

    private void UpdateProductLights(float deltaTime)
    {
        bool want = selected != null && productBoundsValid && productKey != null;
        productLevel = Mathf.MoveTowards(productLevel, want ? 1f : 0f,
            deltaTime / (want ? ProductFadeIn : ProductFadeOut));
        if (productSweepClock >= 0f)
        {
            productSweepClock += deltaTime;
            if (productSweepClock >= ProductSweepSeconds)
                productSweepClock = -1f;
        }
        if (productLevel <= 0f || productKey == null || viewCamera == null)
        {
            if (productLightsOn)
                TurnProductLightsOff();
            return;
        }

        float fade = Smooth(productLevel);
        Vector3 center = productBounds.center;
        float radius = Mathf.Max(0.05f, productBounds.extents.magnitude);
        float distance = Mathf.Max(ProductMinDistance, ProductDistanceShare * radius);
        // From the part toward the eye: its heading and its elevation.
        Vector3 toEye = viewCamera.transform.position - center;
        Vector3 heading = new Vector3(toEye.x, 0f, toEye.z);
        if (heading.sqrMagnitude < 1e-6f)
            heading = carForward;
        float flat = heading.magnitude;
        heading /= flat;
        float eyePitch = Mathf.Atan2(toEye.y, flat) * Mathf.Rad2Deg;

        // The rig key's irradiance at the car (it may be boosted by the exhibit look or trimmed on Quest: read now),
        // and what the focus takes away, which the key gives back.
        float rig = ProductRigFallback;
        if (rigKeyLight != null && rigKeyLight.isActiveAndEnabled)
            rig = rigKeyLight.intensity /
                  Mathf.Max(0.25f, (rigKeyLight.transform.position - carRestCenter).sqrMagnitude);
        float compensate = selectionFocusLevel > 0f
            ? Mathf.Pow(2f, FocusExposureDrop * Smooth(selectionFocusLevel))
            : 1f;
        // Intensity per unit of irradiance at the part's centre: the distance squared, over URP's range window there
        // ((1 - (d^2 / range^2)^2)^2, with range = distance + ProductRangeShare x radius).
        float range = distance + ProductRangeShare * radius;
        float window = 1f - (distance * distance) * (distance * distance) / (range * range * range * range);
        float perIrradiance = rig * distance * distance * fade / Mathf.Max(0.2f, window * window);

        // The sweep: 0..1 through its time (SmoothStep along the arc), and its bump (0, peak half way, 0).
        bool sweeping = productSweepClock >= 0f;
        float sweepT = sweeping ? Mathf.Clamp01(productSweepClock / ProductSweepSeconds) : 1f;
        float sweepArc = Smooth(sweepT);
        float bump = sweeping ? Mathf.Sin(Mathf.PI * sweepT) : 0f;

        float keyYaw = ProductKeyYaw;
        float keyBoost = 1f;
        if (productQuest && sweeping)
        {
            keyYaw += Mathf.Lerp(ProductSweepAngleQuest * 0.5f, -ProductSweepAngleQuest * 0.5f, sweepArc);
            keyBoost = 1f + (ProductKeyPeakQuest - 1f) * bump;
        }
        PlaceProductLight(productKey, center, radius, distance, heading, keyYaw, eyePitch + ProductKeyPitch,
            ProductConeInner, ProductConeOuter);
        productKey.intensity = ProductKeyShare * perIrradiance * compensate * keyBoost;
        if (!productKey.enabled)
            productKey.enabled = true;

        if (productRim != null)
        {
            if (productQuest)
            {
                if (productRim.enabled)
                    productRim.enabled = false;
            }
            else
            {
                float rimYaw = ProductRimYaw;
                float rimShape = 1f;
                if (!productHigh && sweeping)
                {
                    // The rim swings once along the view's right, rising from 0 to its peak and settling on its level.
                    rimYaw += Mathf.Lerp(ProductSweepAngle * 0.5f, -ProductSweepAngle * 0.5f, sweepArc);
                    rimShape = sweepT < 0.5f
                        ? ProductRimPeak * Smooth(sweepT * 2f)
                        : Mathf.Lerp(ProductRimPeak, 1f, Smooth(sweepT * 2f - 1f));
                }
                PlaceProductLight(productRim, center, radius, distance, heading, rimYaw, ProductRimPitch,
                    ProductConeInner, ProductConeOuter);
                productRim.intensity = ProductRimShare * perIrradiance * compensate * rimShape;
                if (!productRim.enabled)
                    productRim.enabled = true;
            }
        }

        if (productSweep != null)
        {
            bool sweepOn = productHigh && sweeping && bump > 0f;
            if (sweepOn)
            {
                float sweepYaw = Mathf.Lerp(ProductSweepAngle * 0.5f, -ProductSweepAngle * 0.5f, sweepArc);
                PlaceProductLight(productSweep, center, radius, distance, heading, sweepYaw,
                    eyePitch + ProductSweepPitch, ProductSweepConeInner, ProductSweepConeOuter);
                productSweep.intensity = ProductSweepShare * perIrradiance * compensate * bump;
            }
            if (productSweep.enabled != sweepOn)
                productSweep.enabled = sweepOn;
            if (!sweepOn)
                productSweep.intensity = 0f;
        }
        productLightsOn = true;
    }

    // A spot `distance` from the part's centre, `yaw` degrees round from the heading toward the eye (positive: to the
    // viewer's left) and `pitch` degrees above the horizontal, aimed at the centre; its cone covers the bounding sphere
    // (inner and outer edges at `inner` and `outer` times its radius) and its range ends a little past the part.
    private static void PlaceProductLight(Light light, Vector3 center, float radius, float distance, Vector3 heading,
        float yaw, float pitch, float inner, float outer)
    {
        pitch = Mathf.Clamp(pitch, -10f, 75f) * Mathf.Deg2Rad;
        Vector3 across = Quaternion.AngleAxis(yaw, Vector3.up) * heading;
        Vector3 direction = across * Mathf.Cos(pitch) + Vector3.up * Mathf.Sin(pitch);
        Vector3 position = center + direction * distance;
        light.transform.SetPositionAndRotation(position, Quaternion.LookRotation(-direction, Vector3.up));
        float outerAngle = 2f * Mathf.Atan(outer * radius / distance) * Mathf.Rad2Deg;
        float innerAngle = 2f * Mathf.Atan(inner * radius / distance) * Mathf.Rad2Deg;
        light.spotAngle = Mathf.Clamp(outerAngle, 8f, 150f);
        light.innerSpotAngle = Mathf.Clamp(innerAngle, 1f, light.spotAngle - 1f);
        light.range = distance + ProductRangeShare * radius;
    }

    private void TurnProductLightsOff()
    {
        productLightsOn = false;
        if (productKey != null)
        {
            productKey.intensity = 0f;
            productKey.enabled = false;
        }
        if (productRim != null)
        {
            productRim.intensity = 0f;
            productRim.enabled = false;
        }
        if (productSweep != null)
        {
            productSweep.intensity = 0f;
            productSweep.enabled = false;
        }
    }

    // ---------------------------------------------------------------- focus

    // Desktop high tier, cameras that render post-processing: the volume's weight follows the product light's fade;
    // its exposure and vignette are relative to what the hall's and the exhibit's volumes give now.
    private void UpdateSelectionFocus(float deltaTime)
    {
        if (viewCamera != focusCamera)
        {
            focusCamera = viewCamera;
            focusCameraData = null;
            if (viewCamera != null)
                viewCamera.TryGetComponent(out focusCameraData);
        }
        bool allowed = productHigh && focusCameraData != null && focusCameraData.renderPostProcessing;
        bool want = allowed && selected != null && productBoundsValid;
        if (!want && selectionFocusLevel <= 0f)
            return;
        selectionFocusLevel = Mathf.MoveTowards(selectionFocusLevel, want ? 1f : 0f,
            deltaTime / (want ? ProductFadeIn : ProductFadeOut));
        if (selectionFocusLevel <= 0f)
        {
            if (selectionFocusVolume != null)
            {
                selectionFocusVolume.weight = 0f;
                selectionFocusVolume.enabled = false;
            }
            return;
        }
        if (selectionFocusVolume == null)
            CreateSelectionFocus();
        float exposure = hallExposure;
        float vignette = hallVignette;
        // The exhibit look (CarExplorerShowcaseLight) under this one.
        if (exhibitVolume != null && exhibitVolume.enabled && exhibitVolume.weight > 0f && exhibitProfile != null)
        {
            float weight = exhibitVolume.weight;
            if (exhibitProfile.TryGet(out ColorAdjustments exhibitAdjustments) &&
                exhibitAdjustments.postExposure.overrideState)
                exposure = Mathf.Lerp(exposure, exhibitAdjustments.postExposure.value, weight);
            if (exhibitProfile.TryGet(out Vignette exhibitVignette) && exhibitVignette.intensity.overrideState)
                vignette = Mathf.Lerp(vignette, exhibitVignette.intensity.value, weight);
        }
        selectionFocusAdjustments.postExposure.value = exposure - FocusExposureDrop;
        selectionFocusVignette.intensity.value = Mathf.Max(vignette, FocusVignette);
        selectionFocusVolume.weight = Smooth(selectionFocusLevel);
        if (!selectionFocusVolume.enabled)
            selectionFocusVolume.enabled = true;
    }

    private void CreateSelectionFocus()
    {
        selectionFocusProfile = ScriptableObject.CreateInstance<VolumeProfile>();
        selectionFocusProfile.name = SelectionFocusName;
        selectionFocusProfile.hideFlags = HideFlags.DontSave;
        selectionFocusAdjustments = selectionFocusProfile.Add<ColorAdjustments>();
        selectionFocusAdjustments.postExposure.Override(hallExposure - FocusExposureDrop);
        selectionFocusVignette = selectionFocusProfile.Add<Vignette>();
        selectionFocusVignette.intensity.Override(FocusVignette);
        selectionFocusVignette.smoothness.Override(FocusVignetteSmoothness);

        selectionFocusObject = new GameObject(SelectionFocusName);
        selectionFocusObject.layer = hallVolumeLayer;
        selectionFocusObject.SetActive(false);
        selectionFocusVolume = selectionFocusObject.AddComponent<Volume>();
        selectionFocusVolume.isGlobal = true;
        selectionFocusVolume.priority = FocusPriority;
        selectionFocusVolume.weight = 0f;
        selectionFocusVolume.sharedProfile = selectionFocusProfile;
        selectionFocusVolume.enabled = false;
        selectionFocusObject.SetActive(true);
    }

    // ---------------------------------------------------------------- idle turn

    // The selected taken-out assembly turns slowly once nothing has touched it for IdleTurnDelay, through its own turn
    // (UserYaw, as the Rotate slider sets it) written straight to its parts, so nothing counts as moving and a grab can
    // start at any moment; only where its whole turn circle has room (HasTurnRoom: the turn needs no move) and no
    // callout labels it. Any grab, slider, press, move or new selection stops it where it is; PutBack, Reset pose and
    // the views' moves take UserYaw home as after a Rotate.
    private void UpdateIdleTurn(float deltaTime, bool selectionChanged)
    {
        bool allowed = !selectionChanged && !AurelleAmbientMotion.Paused && selected != null &&
                       selected == takenOut && CanRotateTakenOut && !adjusting && !scrubbing && transitionT >= 1f &&
                       returningParts.Count == 0 && droppedParts.Count == 0 && !sectionOn &&
                       CarExplorerModels.HudHands == CarExplorerHands.None && !IsPointerHeld() &&
                       !AreCalloutsShown() && !IsTakenOutHeld();
        if (!allowed)
        {
            if (idleTurning)
                StopIdleTurn();
            idleTurnClock = 0f;
            return;
        }
        float now = Time.unscaledTime;
        if (!idleTurning)
        {
            idleTurnClock += deltaTime;
            if (idleTurnClock < IdleTurnDelay)
                return;
            if (!HasTurnRoom())
            {
                // No room where it stands: it waits (the visitor may step back).
                idleTurnClock = 0f;
                return;
            }
            StartIdleTurn();
            idleTurnRoomNext = now + IdleTurnRoomInterval;
            idleTurnNotifyNext = now;
        }
        else if (now >= idleTurnRoomNext)
        {
            idleTurnRoomNext = now + IdleTurnRoomInterval;
            if (!HasTurnRoom())
            {
                StopIdleTurn();
                idleTurnClock = 0f;
                return;
            }
        }
        float yaw = takenOut.UserYaw + IdleTurnSpeed * deltaTime;
        if (yaw > 180f)
            yaw -= 360f;
        ApplyIdleTurn(yaw);
        // The panel's Rotate slider and Reset pose follow now and then (each Changed refreshes the panel).
        if (now >= idleTurnNotifyNext)
        {
            idleTurnNotifyNext = now + IdleTurnNotifyInterval;
            NotifyChanged();
        }
    }

    private void StartIdleTurn()
    {
        idleTurning = true;
        UpdateWorldOffsets();
        idleTurnTracks.Clear();
        // The assembly's top tracks: every other track of it hangs under one of them.
        foreach (MotionTrack track in motionTracks)
            if (track.Assembly == takenOut && track.ParentTrack == null && track.Node != null)
                idleTurnTracks.Add(track);
    }

    private void StopIdleTurn()
    {
        idleTurning = false;
        idleTurnTracks.Clear();
        NotifyChanged();
    }

    // The turn as the scrub writes it once it has caught up: the planned turn, about the assembly's own pivot.
    private void ApplyIdleTurn(float yaw)
    {
        takenOut.UserYaw = yaw;
        float planned = GetPlannedYaw(takenOut);
        takenOut.Yaw = planned;
        if (planned != 0f)
            takenOut.YawPivot = takenOut.FocusPivot;
        foreach (MotionTrack track in idleTurnTracks)
        {
            if (track.Node == null)
                continue;
            track.Node.localPosition = GetTrackLocalPosition(track);
            track.Node.localRotation = GetTrackLocalRotation(track);
        }
    }

    private static bool IsPointerHeld()
    {
        Mouse mouse = Mouse.current;
        return mouse != null && (mouse.leftButton.isPressed || mouse.rightButton.isPressed ||
                                 mouse.middleButton.isPressed);
    }

    // Callouts label where the parts stood when they were laid out: no turn under them.
    private static bool AreCalloutsShown()
    {
        CarExplorerHud hud = CarExplorerHud.Instance;
        return hud != null && hud.CalloutCount > 0;
    }

    private bool IsTakenOutHeld()
    {
        foreach (Part part in takenOut.AllParts)
            if (part.GrabInteractable != null && part.GrabInteractable.isSelected)
                return true;
        return false;
    }
}
