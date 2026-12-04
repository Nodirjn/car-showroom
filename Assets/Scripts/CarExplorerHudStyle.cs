using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// The Car Explorer HUD's look: colours, type sizes, the sprites it draws in code (rounded 9-slice panels, rings,
/// soft shadows and small icons) and helpers that create its UI objects. Sizes are canvas units of the 1920 x 1080
/// reference, on an 8-unit grid.
/// </summary>
public static class CarExplorerHudStyle
{
    // Colours are sRGB, as the inspector shows them. The project blends in linear space, where even 3 % of a bright
    // background (a poster, a lamp) reads clearly through a dark panel, so panel and plate fills are opaque; the soft
    // shadow and the hairline border keep them light.
    public static readonly Color PanelFill = new Color(0.051f, 0.059f, 0.075f, 1f);
    public static readonly Color PanelBorder = new Color(1f, 1f, 1f, 0.09f);
    public static readonly Color PlateFill = new Color(0.035f, 0.04f, 0.051f, 1f);
    public static readonly Color Shadow = new Color(0f, 0f, 0f, 0.42f);
    public static readonly Color Divider = new Color(1f, 1f, 1f, 0.08f);
    public static readonly Color TextPrimary = new Color(0.95f, 0.96f, 0.97f, 1f);
    public static readonly Color TextSecondary = new Color(0.68f, 0.71f, 0.76f, 1f);
    public static readonly Color TextTertiary = new Color(0.5f, 0.53f, 0.58f, 1f);
    public static readonly Color TextDisabled = new Color(1f, 1f, 1f, 0.28f);
    public static readonly Color Accent = new Color(0.949f, 0.639f, 0.227f, 1f);
    public static readonly Color AccentText = new Color(0.106f, 0.071f, 0.024f, 1f);
    public static readonly Color AccentSoft = new Color(0.949f, 0.639f, 0.227f, 0.17f);
    public static readonly Color AccentBorder = new Color(0.949f, 0.639f, 0.227f, 0.55f);
    public static readonly Color Hover = new Color(1f, 1f, 1f, 0.06f);
    public static readonly Color Pressed = new Color(1f, 1f, 1f, 0.11f);
    public static readonly Color ButtonFill = new Color(1f, 1f, 1f, 0.065f);
    public static readonly Color ButtonBorder = new Color(1f, 1f, 1f, 0.13f);
    public static readonly Color KeyFill = new Color(1f, 1f, 1f, 0.08f);
    public static readonly Color Dim = new Color(0.01f, 0.012f, 0.016f, 0.55f);
    public static readonly Color Clear = new Color(1f, 1f, 1f, 0f);

    // The panel: semi-transparent smoked glass (an even dark tint, the room shows through) with a bright rim, translucent white
    // controls, blue for "on" and a white pill for the main action. The room shows through the glass, so every text on
    // it gets a soft shadow (GlassTextMaterial) to stay readable over bright walls and posters.
    // One even tint, as on the reference: a vertical ramp this subtle shows as a visible 8-bit step across the
    // panel (vertex colours), so top and bottom are the same; the rim keeps its light-to-faint ramp.
    public static readonly Color GlassTop = new Color(0.10f, 0.12f, 0.15f, 0.62f);
    public static readonly Color GlassBottom = new Color(0.10f, 0.12f, 0.15f, 0.62f);
    public static readonly Color GlassRimTop = new Color(1f, 1f, 1f, 0.60f);
    public static readonly Color GlassRimBottom = new Color(1f, 1f, 1f, 0.20f);
    // The rim while the panel moves.
    public static readonly Color GlassRimActive = new Color(1f, 1f, 1f, 0.85f);
    // Under a panel that floats over the screen.
    public static readonly Color GlassShadow = new Color(0f, 0f, 0f, 0.22f);
    // The callouts' label plates: the glass's hue, near opaque (a small plate over a lit room would let a poster or a
    // ceiling light read through its text), a touch darker at the foot.
    public static readonly Color CalloutPlateTop = new Color(0.10f, 0.12f, 0.15f, 0.88f);
    public static readonly Color CalloutPlateBottom = new Color(0.08f, 0.095f, 0.12f, 0.9f);
    public static readonly Color GlassDivider = new Color(1f, 1f, 1f, 0.22f);
    public static readonly Color ControlIdle = new Color(1f, 1f, 1f, 0.14f);
    public static readonly Color ControlHover = new Color(1f, 1f, 1f, 0.24f);
    public static readonly Color ControlPressed = new Color(1f, 1f, 1f, 0.11f);
    public static readonly Color ControlDisabled = new Color(1f, 1f, 1f, 0.07f);
    public static readonly Color Blue = new Color(0.165f, 0.639f, 0.878f, 1f);                  // #2AA3E0
    public static readonly Color BlueHover = new Color(0.267f, 0.710f, 0.918f, 1f);             // #44B5EA
    public static readonly Color BluePressed = new Color(0.122f, 0.541f, 0.765f, 1f);           // #1F8AC3
    // The ring on selected controls.
    public static readonly Color BlueRim = new Color(1f, 1f, 1f, 0.75f);
    public static readonly Color BlueText = new Color(0.800f, 0.925f, 1f, 1f);                  // #CCECFF
    // Out and apart dots, the Explore badge.
    public static readonly Color BlueDot = new Color(0.353f, 0.784f, 1f, 1f);                   // #5AC8FF
    public static readonly Color ActionFill = new Color(1f, 1f, 1f, 0.92f);
    public static readonly Color ActionHover = new Color(1f, 1f, 1f, 1f);
    public static readonly Color ActionPressed = new Color(0.835f, 0.859f, 0.890f, 1f);         // #D5DBE3
    public static readonly Color ActionText = new Color(0.059f, 0.078f, 0.110f, 1f);            // #0F141C
    public static readonly Color TrackFill = new Color(0f, 0f, 0f, 0.32f);
    public static readonly Color TrackHover = new Color(0f, 0f, 0f, 0.40f);
    public static readonly Color SliderFill = new Color(1f, 1f, 1f, 0.95f);
    public static readonly Color SliderFillDisabled = new Color(1f, 1f, 1f, 0.30f);
    public static readonly Color GrabBar = new Color(1f, 1f, 1f, 0.85f);
    public static readonly Color GrabBarActive = new Color(1f, 1f, 1f, 1f);
    // A selected tree row also gets a 4-unit Blue bar.
    public static readonly Color RowSelected = new Color(0.165f, 0.639f, 0.878f, 0.50f);        // #2AA3E0
    public static readonly Color RowHover = new Color(1f, 1f, 1f, 0.14f);
    public static readonly Color TextSecondaryGlass = new Color(0.910f, 0.925f, 0.945f, 1f);    // #E8ECF1
    public static readonly Color TextTertiaryGlass = new Color(0.820f, 0.843f, 0.875f, 1f);     // #D1D7DF
    public static readonly Color TextDescription = new Color(0.965f, 0.973f, 0.984f, 1f);       // #F6F8FB
    public static readonly Color TextDisabledGlass = new Color(1f, 1f, 1f, 0.45f);

    // Type scale.
    public const float TitleSize = 28f;
    public const float BodySize = 19f;
    public const float RowSize = 18f;
    public const float LabelSize = 17f;
    public const float CaptionSize = 15f;

    // Geometry.
    public const int PanelRadius = 14;
    public const int ControlRadius = 10;
    public const int ChipRadius = 6;
    public const float FadeSeconds = 0.15f;

    /// <summary>The built-in UI layer, so world-space panels render on the default culling masks.</summary>
    public const int UiLayer = 5;

    /// <summary>
    /// The rounded sprites the atlas holds, as Rounded's keys (radius * 1000 + ring * 100): every radius 2..32 solid
    /// (the panel's radii and capsules, Test Drive's 3, 5, 18, 26, 31 and its kiosk's 32 button), the rings the panel
    /// draws (1 for borders and the desktop rim, 1.5 for the XR rim and the desktop selection ring, 2 for the XR
    /// selection ring and the Test Drive kiosk's 26 rim), the borders of the older panels (Test Drive's 22) and Test
    /// Drive's 40 / 9 ring.
    /// </summary>
    public static readonly int[] PrewarmRounded = BuildPrewarmRounded();

    /// <summary>The soft shadows the atlas holds, as SoftShadow's keys: the desktop panel's (radii 18, 16).</summary>
    internal static readonly int[] PrewarmShadows = { ShadowKey(18, 16), ShadowKey(16, 16) };

    /// <summary>Texels per canvas unit of the rounded sprites and shadows, so they stay sharp at 1440p.</summary>
    internal const int Supersample = 2;

    /// <summary>Texels per side of an icon.</summary>
    internal const int IconTexels = 96;

    private static readonly Dictionary<int, Sprite> rounded = new Dictionary<int, Sprite>();
    private static readonly Dictionary<int, Sprite> shadows = new Dictionary<int, Sprite>();
    private static readonly Dictionary<string, Sprite> icons = new Dictionary<string, Sprite>();
    // Labels already reported as too long for their slot (development builds).
    private static readonly HashSet<string> overflowLogged = new HashSet<string>();
    private static TMP_FontAsset font;
    private static Material glassTextMaterial;

    /// <summary>The glass text material shipped in Resources (Assets/Resources/CarExplorerGlassText.mat).</summary>
    public const string GlassTextResource = "CarExplorerGlassText";

    public static TMP_FontAsset Font
    {
        get
        {
            if (font != null) return font;
            font = TMP_Settings.defaultFontAsset;
            if (font == null) font = Resources.Load<TMP_FontAsset>("Fonts & Materials/LiberationSans SDF");
            return font;
        }
    }

    /// <summary>
    /// The one material of every text made by Text: the font's material with a soft dark underlay, so white text
    /// stays readable on the see-through glass. A session copy of the shipped GlassTextResource (an asset, so the
    /// build keeps the shader's UNDERLAY_ON variant, which no other material of the font uses alone); made from the
    /// font's own material when that asset is missing.
    /// </summary>
    public static Material GlassTextMaterial
    {
        get
        {
            if (glassTextMaterial != null) return glassTextMaterial;
            TMP_FontAsset asset = Font;
            if (asset == null || asset.material == null) return null;
            // A copy, so the text's own updates (TMP writes its scale ratios) never touch the asset; only when it was
            // made for this font (its atlas and shader).
            Material shipped = Resources.Load<Material>(GlassTextResource);
            if (shipped != null && shipped.IsKeywordEnabled("UNDERLAY_ON") && shipped.shader == asset.material.shader &&
                shipped.mainTexture == asset.material.mainTexture)
            {
                glassTextMaterial = new Material(shipped) { name = shipped.name };
                return glassTextMaterial;
            }
            glassTextMaterial = new Material(asset.material) { name = asset.material.name + " (Glass Text)" };
            glassTextMaterial.EnableKeyword("UNDERLAY_ON");
            glassTextMaterial.SetColor("_UnderlayColor", new Color(0f, 0f, 0f, 0.55f));
            glassTextMaterial.SetFloat("_UnderlayOffsetX", 0f);
            glassTextMaterial.SetFloat("_UnderlayOffsetY", -0.35f);
            glassTextMaterial.SetFloat("_UnderlayDilate", 0.15f);
            glassTextMaterial.SetFloat("_UnderlaySoftness", 0.55f);
            return glassTextMaterial;
        }
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics() => overflowLogged.Clear();

    // ------------------------------------------------------------------ sprites

    /// <summary>
    /// A white rounded rectangle for a sliced Image: radius in canvas units, ring > 0 draws only an inner border of
    /// that width. From the atlas when it holds the pair (PrewarmRounded), else drawn on its own texture.
    /// </summary>
    public static Sprite Rounded(int radius, float ring = 0f)
    {
        Sprite atlased = CarExplorerHudAtlas.Rounded(radius, ring);
        if (atlased != null) return atlased;
        int key = RoundedKey(radius, ring);
        if (rounded.TryGetValue(key, out Sprite cached) && cached != null) return cached;

        int size = RoundedTexels(radius);
        var pixels = new Color32[size * size];
        DrawRounded(pixels, size, 0, 0, radius, ring);
        int r = radius * Supersample;
        Sprite sprite = MakeSprite("HUD Rounded " + key, pixels, size, size, new Vector4(r, r, r, r));
        rounded[key] = sprite;
        NoteAtlasMiss(sprite.name);
        return sprite;
    }

    /// <summary>
    /// A capsule (or circle) for an element `height` units high: Rounded with half the height as its radius.
    /// </summary>
    public static Sprite Capsule(float height, float ring = 0f) =>
        Rounded(Mathf.Max(1, Mathf.RoundToInt(height * 0.5f)), ring);

    /// <summary>A soft shadow for a rounded panel: the panel's shape blurred over `blur` units, 9-sliced.</summary>
    public static Sprite SoftShadow(int radius, int blur)
    {
        Sprite atlased = CarExplorerHudAtlas.Shadow(radius, blur);
        if (atlased != null) return atlased;
        int key = ShadowKey(radius, blur);
        if (shadows.TryGetValue(key, out Sprite cached) && cached != null) return cached;

        int size = ShadowTexels(radius, blur);
        var pixels = new Color32[size * size];
        DrawShadow(pixels, size, 0, 0, radius, blur);
        int border = (radius + blur) * Supersample;
        var borders = new Vector4(border, border, border, border);
        Sprite sprite = MakeSprite("HUD Shadow " + key, pixels, size, size, borders);
        shadows[key] = sprite;
        NoteAtlasMiss(sprite.name);
        return sprite;
    }

    /// <summary>
    /// Small line icons drawn as distance fields (CarExplorerHudIcons.Names): chevron (pointing right), close,
    /// explode, focus, dot, square, tree (an indented list), eye, eye-off and the panel's icons. An unknown name gives
    /// an empty sprite.
    /// </summary>
    public static Sprite Icon(string name)
    {
        Sprite atlased = CarExplorerHudAtlas.Icon(name);
        if (atlased != null) return atlased;
        string key = name ?? string.Empty;
        if (icons.TryGetValue(key, out Sprite cached) && cached != null) return cached;

        const int size = IconTexels;
        var pixels = new Color32[size * size];
        DrawIcon(pixels, size, 0, 0, CarExplorerHudIcons.IndexOf(name));
        Sprite sprite = MakeSprite("HUD Icon " + key, pixels, size, size, Vector4.zero);
        icons[key] = sprite;
        NoteAtlasMiss(sprite.name);
        return sprite;
    }

    internal static int RoundedKey(int radius, float ring) => radius * 1000 + Mathf.RoundToInt(ring * 100f);

    internal static int ShadowKey(int radius, int blur) => radius * 1000 + blur;

    /// <summary>Texels per side of Rounded(radius).</summary>
    internal static int RoundedTexels(int radius) => radius * Supersample * 2 + 2;

    /// <summary>Texels per side of SoftShadow(radius, blur).</summary>
    internal static int ShadowTexels(int radius, int blur) => (radius + blur) * Supersample * 2 + 2;

    /// <summary>Draws Rounded(radius, ring) into `pixels` (rows of `stride`, y up) from (x0, y0).</summary>
    internal static void DrawRounded(Color32[] pixels, int stride, int x0, int y0, int radius, float ring)
    {
        int r = radius * Supersample;
        int size = r * 2 + 2;
        float half = size * 0.5f;
        float band = ring * Supersample;
        for (int y = 0; y < size; y++)
        {
            int row = (y0 + y) * stride + x0;
            for (int x = 0; x < size; x++)
            {
                float d = RoundedDistance(x + 0.5f - half, y + 0.5f - half, half, r);
                float a = Mathf.Clamp01(0.5f - d);
                if (band > 0f) a *= Mathf.Clamp01(0.5f + d + band);
                pixels[row + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(a * 255f));
            }
        }
    }

    /// <summary>Draws SoftShadow(radius, blur) into `pixels` with its lower left at (x0, y0).</summary>
    internal static void DrawShadow(Color32[] pixels, int stride, int x0, int y0, int radius, int blur)
    {
        int r = radius * Supersample;
        int b = blur * Supersample;
        int size = (r + b) * 2 + 2;
        float half = size * 0.5f;
        for (int y = 0; y < size; y++)
        {
            int row = (y0 + y) * stride + x0;
            for (int x = 0; x < size; x++)
            {
                float d = RoundedDistance(x + 0.5f - half, y + 0.5f - half, half - b, r);
                float t = Mathf.Clamp01((d + b * 0.25f) / (b * 1.25f));
                float a = 1f - t * t * (3f - 2f * t);
                pixels[row + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(a * a * 255f));
            }
        }
    }

    /// <summary>
    /// Draws icon `index` of CarExplorerHudIcons.Names (IconTexels square, one texel of anti-aliasing) into `pixels`
    /// with its lower left at (x0, y0); an index of -1 draws nothing visible.
    /// </summary>
    internal static void DrawIcon(Color32[] pixels, int stride, int x0, int y0, int index)
    {
        const int size = IconTexels;
        const float half = size * 0.5f;
        for (int y = 0; y < size; y++)
        {
            int row = (y0 + y) * stride + x0;
            float py = (y + 0.5f) / half - 1f;
            for (int x = 0; x < size; x++)
            {
                // -1..1 icon space, y up; one texel is 1 / half of it.
                float px = (x + 0.5f) / half - 1f;
                float d = CarExplorerHudIcons.Distance(index, px, py) * half;
                float a = Mathf.Clamp01(0.5f - d);
                pixels[row + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(a * 255f));
            }
        }
    }

    private static int[] BuildPrewarmRounded()
    {
        int[] ringOne = { 6, 8, 10, 12, 14, 16, 18, 22, 24 };
        int[] ringOneHalf = { 8, 10, 12, 15, 16, 17, 18, 20, 24, 32 };
        int[] ringTwo = { 16, 20, 24, 26, 28, 32 };
        var keys = new List<int>();
        for (int radius = 2; radius <= 32; radius++) keys.Add(RoundedKey(radius, 0f));
        foreach (int radius in ringOne) keys.Add(RoundedKey(radius, 1f));
        foreach (int radius in ringOneHalf) keys.Add(RoundedKey(radius, 1.5f));
        foreach (int radius in ringTwo) keys.Add(RoundedKey(radius, 2f));
        keys.Add(RoundedKey(40, 9f));
        return keys.ToArray();
    }

    // A sprite the atlas does not hold costs its own texture and breaks the batch: say so once per sprite.
    private static void NoteAtlasMiss(string name)
    {
        if (Debug.isDebugBuild)
            Debug.Log("[Car Explorer HUD] " + name + " is not in the sprite atlas; drawn on its own texture.");
    }

    // Signed distance from a point (relative to the centre) to a rounded square of half size `half` and radius r.
    private static float RoundedDistance(float px, float py, float half, float r)
    {
        float qx = Mathf.Abs(px) - (half - r), qy = Mathf.Abs(py) - (half - r);
        float outside = Mathf.Sqrt(Mathf.Max(qx, 0f) * Mathf.Max(qx, 0f) + Mathf.Max(qy, 0f) * Mathf.Max(qy, 0f));
        return outside + Mathf.Min(Mathf.Max(qx, qy), 0f) - r;
    }

    private static Sprite MakeSprite(string name, Color32[] pixels, int width, int height, Vector4 border)
    {
        var texture = new Texture2D(width, height, TextureFormat.RGBA32, false)
        {
            name = name,
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
            hideFlags = HideFlags.DontSave
        };
        texture.SetPixels32(pixels);
        texture.Apply(false, true);
        // 200 texels per unit against the canvas's 100 reference pixels: one canvas unit is two texels.
        Sprite sprite = Sprite.Create(texture, new Rect(0f, 0f, width, height), new Vector2(0.5f, 0.5f),
            100f * Supersample, 0, SpriteMeshType.FullRect, border);
        sprite.name = name;
        sprite.hideFlags = HideFlags.DontSave;
        return sprite;
    }

    // ------------------------------------------------------------------ factories

    public static RectTransform Rect(string name, Transform parent)
    {
        var go = new GameObject(name, typeof(RectTransform)) { layer = UiLayer };
        var rect = (RectTransform)go.transform;
        rect.SetParent(parent, false);
        return rect;
    }

    /// <summary>A rect anchored and pivoted at one point of its parent (0..1 on each axis).</summary>
    public static RectTransform Rect(string name, Transform parent, Vector2 anchor)
    {
        RectTransform rect = Rect(name, parent);
        rect.anchorMin = rect.anchorMax = rect.pivot = anchor;
        return rect;
    }

    public static void Stretch(RectTransform rect, float left = 0f, float right = 0f, float top = 0f, float bottom = 0f)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.offsetMin = new Vector2(left, bottom);
        rect.offsetMax = new Vector2(-right, -top);
    }

    public static Image Image(string name, Transform parent, Sprite sprite, Color color, bool raycast = false)
    {
        RectTransform rect = Rect(name, parent);
        var image = rect.gameObject.AddComponent<Image>();
        image.sprite = sprite;
        image.color = color;
        image.raycastTarget = raycast;
        if (sprite != null && sprite.border != Vector4.zero) image.type = UnityEngine.UI.Image.Type.Sliced;
        image.pixelsPerUnitMultiplier = 1f;
        return image;
    }

    /// <summary>
    /// A rounded panel: soft shadow, translucent fill and a thin border, all behind the panel's content.
    /// </summary>
    public static Image Panel(RectTransform panel, Color fill, int radius = PanelRadius, bool shadow = true)
    {
        if (shadow)
        {
            Image shade = Image("Shadow", panel, SoftShadow(radius, 24), Shadow);
            Stretch(shade.rectTransform, -24f, -24f, -18f, -30f);
            shade.rectTransform.SetAsFirstSibling();
            var ignore = shade.gameObject.AddComponent<LayoutElement>();
            ignore.ignoreLayout = true;
        }
        Image back = Image("Fill", panel, Rounded(radius), fill, true);
        Stretch(back.rectTransform);
        back.rectTransform.SetSiblingIndex(shadow ? 1 : 0);
        back.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
        Image border = Image("Border", panel, Rounded(radius, 1f), PanelBorder);
        Stretch(border.rectTransform);
        border.rectTransform.SetSiblingIndex(shadow ? 2 : 1);
        border.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
        return back;
    }

    public static TextMeshProUGUI Text(string name, Transform parent, float size, Color color,
        FontStyles style = FontStyles.Normal, TextAlignmentOptions alignment = TextAlignmentOptions.Left)
    {
        RectTransform rect = Rect(name, parent);
        var text = rect.gameObject.AddComponent<TextMeshProUGUI>();
        // What the text's Awake sets; a text made under an inactive parent has not woken yet, and until then TMP
        // measures it (GetPreferredValues) as a perspective text, a tenth of its real width.
        text.isOrthographic = true;
        text.font = Font;
        Material material = GlassTextMaterial;
        if (material != null) text.fontSharedMaterial = material;
        text.fontSize = size;
        text.color = color;
        text.fontStyle = style;
        text.alignment = alignment;
        text.raycastTarget = false;
        text.richText = false;
        text.textWrappingMode = TextWrappingModes.NoWrap;
        text.overflowMode = TextOverflowModes.Ellipsis;
        text.margin = Vector4.zero;
        return text;
    }

    public static LayoutElement Layout(Component target, float preferredWidth = -1f, float preferredHeight = -1f,
        float flexibleWidth = -1f, float minHeight = -1f)
    {
        LayoutElement element = target.GetComponent<LayoutElement>();
        if (element == null) element = target.gameObject.AddComponent<LayoutElement>();
        element.preferredWidth = preferredWidth;
        element.preferredHeight = preferredHeight;
        element.flexibleWidth = flexibleWidth;
        element.minHeight = minHeight;
        return element;
    }

    public static CanvasGroup Group(Component target)
    {
        CanvasGroup group = target.GetComponent<CanvasGroup>();
        return group != null ? group : target.gameObject.AddComponent<CanvasGroup>();
    }

    /// <summary>
    /// The panel's glass behind its content: a gradient fill (GlassTop to GlassBottom) stretched over the panel as its
    /// first child, and, when `rim` is above 0, a ring of that width (GlassRimTop to GlassRimBottom) as the fill's
    /// child (CarExplorerHudGlass.Rim). Only the fill can be a raycast target. Returns the fill.
    /// </summary>
    public static CarExplorerHudGlass Glass(RectTransform panel, int radius, float rim, bool raycast)
    {
        CarExplorerHudGlass glass = CarExplorerHudGlass.Create("Glass", panel, Rounded(radius), GlassTop, GlassBottom,
            raycast);
        Stretch(glass.rectTransform);
        glass.rectTransform.SetAsFirstSibling();
        glass.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
        if (rim > 0f)
        {
            glass.Rim = CarExplorerHudGlass.Create("Rim", glass.rectTransform, Rounded(radius, rim), GlassRimTop,
                GlassRimBottom, false);
            Stretch(glass.Rim.rectTransform);
        }
        return glass;
    }

    /// <summary>
    /// A label in a fixed slot: steps the font size down from `size` by 1 until the text fits `maxWidth` (and, for a
    /// wrapping label, the height of its rect), not below `minSize`; what still does not fit ends in an ellipsis and,
    /// in development builds, is logged once per text. Measure once per text and language change, not per frame.
    /// </summary>
    public static void FitSize(TMP_Text text, float maxWidth, float size, float minSize)
    {
        if (text == null) return;
        text.enableAutoSizing = false;
        text.fontSize = size;
        string value = text.text;
        if (string.IsNullOrEmpty(value) || maxWidth <= 0f || size <= 0f) return;
        minSize = Mathf.Min(minSize, size);

        // Glyph advances grow in proportion to the font size, so one measurement at `size` gives every step.
        bool wraps = text.textWrappingMode != TextWrappingModes.NoWrap;
        float height = text.rectTransform.rect.height;
        Vector2 measured = text.GetPreferredValues(value, wraps ? maxWidth : 100000f,
            float.PositiveInfinity);
        float fitted = size;
        while (fitted > minSize && !Fits(text, value, wraps, measured, size, fitted, maxWidth, height))
            fitted = Mathf.Max(minSize, fitted - 1f);
        if (!Mathf.Approximately(fitted, size)) text.fontSize = fitted;
        if (text.overflowMode != TextOverflowModes.Ellipsis && text.overflowMode != TextOverflowModes.Truncate)
            text.overflowMode = TextOverflowModes.Ellipsis;

        if (Debug.isDebugBuild && !Fits(text, value, wraps, measured, size, fitted, maxWidth, height) &&
            overflowLogged.Add(value))
            Debug.LogWarning("[Car Explorer HUD] Label \"" + value + "\" does not fit " + maxWidth +
                " units at size " + fitted + "; it ends in an ellipsis.");
    }

    private static bool Fits(TMP_Text text, string value, bool wraps, Vector2 measured, float size, float fitted,
        float maxWidth, float height)
    {
        if (!wraps) return measured.x * fitted / size <= maxWidth + 0.5f;
        // A wrapping label: the lines change with the size, so measure this step (only while shrinking).
        if (height <= 0f) return true;
        if (Mathf.Approximately(fitted, size)) return measured.y <= height + 0.5f;
        float saved = text.fontSize;
        text.fontSize = fitted;
        float lines = text.GetPreferredValues(value, maxWidth, float.PositiveInfinity).y;
        text.fontSize = saved;
        return lines <= height + 0.5f;
    }
}
