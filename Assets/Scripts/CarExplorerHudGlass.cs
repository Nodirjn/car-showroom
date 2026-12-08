using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// The panel's tinted glass: a sliced rounded Image whose vertex colours run from Top (upper edge) to Bottom (lower
/// edge), a vertical gradient with no extra texture or material, so it batches with the rest of the panel. The Image
/// colour tints the gradient (white by default).
/// </summary>
[DisallowMultipleComponent]
public sealed class CarExplorerHudGlass : Image
{
    /// <summary>Vertex colours along the rect's height; change them with SetGradient.</summary>
    public Color Top, Bottom;

    /// <summary>The rim drawn over this fill by CarExplorerHudStyle.Glass, or null.</summary>
    public CarExplorerHudGlass Rim;

    public static CarExplorerHudGlass Create(string name, Transform parent, Sprite sprite, Color top, Color bottom,
        bool raycast)
    {
        RectTransform rect = CarExplorerHudStyle.Rect(name, parent);
        var glass = rect.gameObject.AddComponent<CarExplorerHudGlass>();
        glass.Top = top;
        glass.Bottom = bottom;
        glass.sprite = sprite;
        glass.color = Color.white;
        glass.raycastTarget = raycast;
        glass.pixelsPerUnitMultiplier = 1f;
        if (sprite != null && sprite.border != Vector4.zero) glass.type = Type.Sliced;
        return glass;
    }

    /// <summary>New gradient colours; rebuilds the mesh only when they change.</summary>
    public void SetGradient(Color top, Color bottom)
    {
        if (Top == top && Bottom == bottom) return;
        Top = top;
        Bottom = bottom;
        SetVerticesDirty();
    }

    protected override void OnPopulateMesh(VertexHelper toFill)
    {
        base.OnPopulateMesh(toFill);
        Rect rect = GetPixelAdjustedRect();
        if (rect.height <= 0f) return;

        // Every vertex of the sliced quads gets the gradient at its height, so the colour runs linearly over the
        // whole panel whatever the slicing.
        Color tint = color;
        var vertex = new UIVertex();
        int count = toFill.currentVertCount;
        for (int i = 0; i < count; i++)
        {
            toFill.PopulateUIVertex(ref vertex, i);
            float t = Mathf.Clamp01((vertex.position.y - rect.yMin) / rect.height);
            vertex.color = Color.Lerp(Bottom, Top, t) * tint;
            toFill.SetUIVertex(vertex, i);
        }
    }
}
