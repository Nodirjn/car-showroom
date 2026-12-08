using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// The callouts' leader lines as one UI mesh on the callouts' world canvas: per callout an elbow (a short shoulder out
/// of the label's edge, then straight to its anchor on the part) and a dot at the anchor, each drawn twice, a dark
/// underlay under a light line, so it reads on bright and dark surfaces alike. Every segment is a quad turned to the
/// eye with a width that grows with its distance from the eye, so a line keeps one apparent width from the label to the
/// part however deep the part is. The mesh uses the HUD atlas (an opaque texel of a rounded sprite for the lines, the
/// whole sprite for the dots), so it batches with the labels' glass. The mesh is built only when SetVerticesDirty is
/// called (a new layout, a glide, a fade), never per frame at rest. Takes no pointer.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(CanvasRenderer))]
public sealed class CarExplorerCalloutLines : MaskableGraphic
{
    /// <summary>The most leaders the mesh holds.</summary>
    public const int Capacity = 16;

    private static readonly Color Underlay = new Color(0f, 0f, 0f, 0.42f);

    private readonly Vector3[] starts = new Vector3[Capacity];
    private readonly Vector3[] elbows = new Vector3[Capacity];
    private readonly Vector3[] ends = new Vector3[Capacity];
    private readonly bool[] highlighted = new bool[Capacity];
    private int count;
    private Vector3 eye;
    // Half widths as a share of the distance from the eye (local units per local unit): the line, its underlay and the
    // dot's radius.
    private float lineShare;
    private float underlayShare;
    private float dotShare;
    private Color highlight = Color.white;
    private Sprite sprite;
    private Vector2 solidUv;
    private Vector4 dotUv;

    protected override void Awake()
    {
        base.Awake();
        // The VertexHelper path, as Image and Text use.
        useLegacyMeshGeneration = false;
    }

    public override Texture mainTexture => sprite != null ? sprite.texture : s_WhiteTexture;

    /// <summary>Vertices of the mesh as last built (for tests).</summary>
    public int BuiltVertices { get; private set; }

    /// <summary>
    /// The sprite the lines take their texel from and the dots their shape (a rounded square drawn round).
    /// </summary>
    public void SetSprite(Sprite value)
    {
        if (sprite == value) return;
        sprite = value;
        if (sprite != null && sprite.texture != null)
        {
            Rect rect = sprite.textureRect;
            float w = sprite.texture.width, h = sprite.texture.height;
            dotUv = new Vector4(rect.xMin / w, rect.yMin / h, rect.xMax / w, rect.yMax / h);
            solidUv = new Vector2(rect.center.x / w, rect.center.y / h);
        }
        else
        {
            dotUv = new Vector4(0f, 0f, 1f, 1f);
            solidUv = new Vector2(0.5f, 0.5f);
        }
        SetMaterialDirty();
        SetVerticesDirty();
    }

    /// <summary>
    /// Widths as angles (radians): the line's, its underlay's and the dot's diameter, and the colour of a highlighted
    /// leader (the selected part's).
    /// </summary>
    public void SetLook(float lineAngle, float underlayAngle, float dotAngle, Color highlightColour)
    {
        lineShare = lineAngle * 0.5f;
        underlayShare = underlayAngle * 0.5f;
        dotShare = dotAngle * 0.5f;
        highlight = highlightColour;
        SetVerticesDirty();
    }

    /// <summary>Starts a new set of leaders seen from `eyeLocal` (this graphic's local space).</summary>
    public void Begin(Vector3 eyeLocal)
    {
        eye = eyeLocal;
        count = 0;
    }

    /// <summary>One leader in local space: label edge, elbow, anchor on the part.</summary>
    public void Add(Vector3 start, Vector3 elbow, Vector3 end, bool isHighlighted)
    {
        if (count >= Capacity) return;
        starts[count] = start;
        elbows[count] = elbow;
        ends[count] = end;
        highlighted[count] = isHighlighted;
        count++;
    }

    /// <summary>Ends the set: the mesh is built on the canvas's next update.</summary>
    public void End() => SetVerticesDirty();


    protected override void OnPopulateMesh(VertexHelper vh)
    {
        vh.Clear();
        // The underlays first, so every light line and dot is drawn over them.
        for (int i = 0; i < count; i++)
        {
            AddSegment(vh, starts[i], elbows[i], underlayShare, Underlay);
            AddSegment(vh, elbows[i], ends[i], underlayShare, Underlay);
            AddDot(vh, ends[i], dotShare + (underlayShare - lineShare), Underlay);
        }
        Color line = color;
        for (int i = 0; i < count; i++)
        {
            Color tint = highlighted[i] ? highlight : line;
            AddSegment(vh, starts[i], elbows[i], lineShare, tint);
            AddSegment(vh, elbows[i], ends[i], lineShare, tint);
            AddDot(vh, ends[i], dotShare, tint);
        }
        BuiltVertices = vh.currentVertCount;
    }

    // A quad from a to b turned to the eye, its half width `share` of each end's distance from the eye.
    private void AddSegment(VertexHelper vh, Vector3 a, Vector3 b, float share, Color tint)
    {
        Vector3 along = b - a;
        if (along.sqrMagnitude < 1e-10f) return;
        Vector3 side = Vector3.Cross(along, a - eye);
        if (side.sqrMagnitude < 1e-12f) side = Vector3.Cross(along, Vector3.up);
        side.Normalize();
        Vector3 sa = side * (share * Vector3.Distance(a, eye));
        Vector3 sb = side * (share * Vector3.Distance(b, eye));
        int first = vh.currentVertCount;
        vh.AddVert(a - sa, tint, solidUv);
        vh.AddVert(a + sa, tint, solidUv);
        vh.AddVert(b + sb, tint, solidUv);
        vh.AddVert(b - sb, tint, solidUv);
        vh.AddTriangle(first, first + 1, first + 2);
        vh.AddTriangle(first + 2, first + 3, first);
    }

    // A round dot at p facing the eye, its radius `share` of its distance from the eye.
    private void AddDot(VertexHelper vh, Vector3 p, float share, Color tint)
    {
        Vector3 view = p - eye;
        float distance = view.magnitude;
        if (distance < 1e-5f) return;
        Vector3 forward = view / distance;
        Vector3 right = Vector3.Cross(Vector3.up, forward);
        if (right.sqrMagnitude < 1e-8f) right = Vector3.right;
        right.Normalize();
        Vector3 up = Vector3.Cross(forward, right);
        float radius = share * distance;
        right *= radius;
        up *= radius;
        int first = vh.currentVertCount;
        vh.AddVert(p - right - up, tint, new Vector2(dotUv.x, dotUv.y));
        vh.AddVert(p - right + up, tint, new Vector2(dotUv.x, dotUv.w));
        vh.AddVert(p + right + up, tint, new Vector2(dotUv.z, dotUv.w));
        vh.AddVert(p + right - up, tint, new Vector2(dotUv.z, dotUv.y));
        vh.AddTriangle(first, first + 1, first + 2);
        vh.AddTriangle(first + 2, first + 3, first);
    }
}
