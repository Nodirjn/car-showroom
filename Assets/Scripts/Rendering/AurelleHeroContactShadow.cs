using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Soft ambient-occlusion shadow under the hero car: a transparent quad on the podium deck carrying a texture the
/// render setup tool generates from the car's footprint (Assets/Materials/Realism/Rendering). It works at every
/// quality level (URP Unlit, alpha blended). The car's parts move, the footprint does not, so the shadow fades out
/// while the Car Explorer has anything out of the car or exploded, or draws one node alone (isolated), stays out while
/// those parts travel back, and fades back in once the car is whole and at rest. The X-ray view keeps it (the car is
/// still there). In the exploded view a second, larger and softer quad made at runtime (a plain elliptical pool, 0.6 m
/// wider on each side) fades in instead, so the sculpture of parts still stands on a dark ground; it is drawn only while
/// the rest quad is hidden. Reads <see cref="CarExplorerModels.Current"/> only; allocation-free per frame.
/// </summary>
[DisallowMultipleComponent]
public sealed class AurelleHeroContactShadow : MonoBehaviour
{
    public Renderer shadowQuad;
    [Tooltip("Opacity of the shadow while the car is whole and at rest.")]
    [Range(0f, 1f)] public float opacity = 1f;
    [Tooltip("Seconds for a full fade in or out.")]
    public float fadeSeconds = 0.45f;
    [Tooltip("Opacity of the ground pool under the exploded car.")]
    [Range(0f, 1f)] public float explodedOpacity = 0.45f;
    [Tooltip("Seconds for the ground pool's full fade in or out.")]
    public float explodedFadeSeconds = 0.9f;

    private const string ExplodedName = "Hero Exploded Shadow (runtime)";
    private const int ExplodedTextureSize = 128;
    private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
    private static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");
    private MaterialPropertyBlock block;
    private float current = -1f;
    private bool partsWereOut;
    // The exploded view's ground pool (play mode only), its level and its own block.
    private MeshRenderer explodedQuad;
    private Material explodedMaterial;
    private Texture2D explodedTexture;
    private MaterialPropertyBlock explodedBlock;
    private float currentExploded;
    private bool explodedMade;

    private void OnEnable()
    {
        if (shadowQuad == null) shadowQuad = GetComponentInChildren<Renderer>(true);
        current = -1f;
        if (Application.isPlaying && !explodedMade && shadowQuad != null)
        {
            explodedMade = true;
            MakeExplodedQuad();
        }
    }

    private void OnDisable()
    {
        // Nothing updates the pool while this is off: it goes at once.
        currentExploded = 0f;
        if (explodedQuad != null) explodedQuad.enabled = false;
    }

    private void OnDestroy()
    {
        if (explodedQuad != null) Destroy(explodedQuad.gameObject);
        if (explodedMaterial != null) Destroy(explodedMaterial);
        if (explodedTexture != null) Destroy(explodedTexture);
    }

    private void LateUpdate()
    {
        if (shadowQuad == null) return;
        UpdateExploded();
        float target = TargetOpacity();
        float next = current < 0f ? target : Mathf.MoveTowards(current, target, Time.deltaTime / Mathf.Max(0.01f, fadeSeconds));
        if (Mathf.Approximately(next, current)) return;
        current = next;
        Apply(current);
    }

    private float TargetOpacity()
    {
        ICarExplorerModel model = CarExplorerModels.Current;
        if (model == null) { partsWereOut = false; return opacity; }
        // An isolated car is not the whole car either (only one node's parts are drawn).
        bool partsOut = model.View == CarExplorerView.Exploded || model.TakenOut != null || model.IsIsolated;
        if (partsOut) { partsWereOut = true; return 0f; }
        // Parts that are still travelling back keep the shadow off until the car is whole again.
        if (model.IsMoving && partsWereOut) return 0f;
        if (!model.IsMoving) partsWereOut = false;
        return opacity;
    }

    private void Apply(float alpha)
    {
        bool visible = alpha > 0.002f;
        if (shadowQuad.enabled != visible) shadowQuad.enabled = visible;
        if (!visible) return;
        if (block == null) block = new MaterialPropertyBlock();
        if (alpha >= opacity - 0.002f && Mathf.Approximately(opacity, 1f))
        {
            // At rest the material's own colour applies: no block, so the quad stays SRP Batcher compatible.
            shadowQuad.SetPropertyBlock(null);
            return;
        }
        block.SetColor(BaseColorId, new Color(0f, 0f, 0f, alpha));
        shadowQuad.SetPropertyBlock(block);
    }

    // The ground pool fades in over explodedFadeSeconds while the explorer shows the exploded view, and out otherwise.
    private void UpdateExploded()
    {
        if (explodedQuad == null) return;
        ICarExplorerModel model = CarExplorerModels.Current;
        float target = model != null && model.View == CarExplorerView.Exploded ? explodedOpacity : 0f;
        if (currentExploded == target) return;
        float rate = Mathf.Max(0.05f, explodedOpacity) / Mathf.Max(0.01f, explodedFadeSeconds);
        currentExploded = Mathf.MoveTowards(currentExploded, target, Time.deltaTime * rate);
        bool visible = currentExploded > 0.002f;
        if (explodedQuad.enabled != visible) explodedQuad.enabled = visible;
        if (!visible) return;
        explodedBlock.SetColor(BaseColorId, new Color(0f, 0f, 0f, currentExploded));
        explodedQuad.SetPropertyBlock(explodedBlock);
    }

    // Once, at the first play-mode enable: a sibling of the rest quad on the same spot, 0.6 m larger on each side, with
    // the rest quad's mesh and a copy of its material carrying a plain elliptical falloff (opaque core, soft edge).
    private void MakeExplodedQuad()
    {
        if (!shadowQuad.TryGetComponent(out MeshFilter restFilter) || restFilter.sharedMesh == null ||
            shadowQuad.sharedMaterial == null)
            return;
        Transform rest = shadowQuad.transform;
        var quad = new GameObject(ExplodedName) { hideFlags = HideFlags.DontSave };
        quad.layer = shadowQuad.gameObject.layer;
        quad.SetActive(false);
        Transform pool = quad.transform;
        pool.SetParent(rest.parent, false);
        pool.SetLocalPositionAndRotation(rest.localPosition, rest.localRotation);
        pool.localScale = rest.localScale + new Vector3(1.2f, 1.2f, 0f);
        quad.AddComponent<MeshFilter>().sharedMesh = restFilter.sharedMesh;
        explodedQuad = quad.AddComponent<MeshRenderer>();
        explodedQuad.shadowCastingMode = ShadowCastingMode.Off;
        explodedQuad.receiveShadows = false;
        explodedQuad.lightProbeUsage = LightProbeUsage.Off;
        explodedQuad.reflectionProbeUsage = ReflectionProbeUsage.Off;
        explodedQuad.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;

        explodedTexture = new Texture2D(ExplodedTextureSize, ExplodedTextureSize, TextureFormat.RGBA32, false)
        {
            name = ExplodedName,
            hideFlags = HideFlags.DontSave,
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear
        };
        var pixels = new Color32[ExplodedTextureSize * ExplodedTextureSize];
        for (int y = 0; y < ExplodedTextureSize; y++)
        {
            float v = (y + 0.5f) / ExplodedTextureSize * 2f - 1f;
            for (int x = 0; x < ExplodedTextureSize; x++)
            {
                float u = (x + 0.5f) / ExplodedTextureSize * 2f - 1f;
                // Elliptical distance from the centre: 1 at the quad's edge, whatever its aspect.
                float d = Mathf.Sqrt(u * u + v * v);
                float t = Mathf.Clamp01((d - 0.35f) / (1f - 0.35f));
                float alpha = 1f - t * t * (3f - 2f * t);
                pixels[y * ExplodedTextureSize + x] = new Color32(0, 0, 0, (byte)Mathf.RoundToInt(alpha * 255f));
            }
        }
        explodedTexture.SetPixels32(pixels);
        explodedTexture.Apply(false, true);

        explodedMaterial = new Material(shadowQuad.sharedMaterial) { name = ExplodedName, hideFlags = HideFlags.DontSave };
        explodedMaterial.SetColor(BaseColorId, new Color(0f, 0f, 0f, 1f));
        explodedMaterial.SetTexture(BaseMapId, explodedTexture);
        explodedQuad.sharedMaterial = explodedMaterial;
        explodedQuad.enabled = false;
        explodedBlock = new MaterialPropertyBlock();
        currentExploded = 0f;
        quad.SetActive(true);
    }
}
