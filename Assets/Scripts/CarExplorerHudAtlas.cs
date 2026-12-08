using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// One texture for every sprite the HUD draws in code (rounded rectangles and rings, the desktop shadow, the icons),
/// so the panel batches. A request it does not hold returns null; CarExplorerHudStyle then draws a standalone sprite.
/// </summary>
public static class CarExplorerHudAtlas
{
    private const int Size = 1024;
    // Every sprite's edge texels are repeated this far outward, so filtering and mips 1 to 3 never mix neighbours.
    private const int Gutter = 8;

    private enum Kind { Rounded, Shadow, Icon }

    private struct Item
    {
        public Kind Kind;
        public int Key;
        public int Icon;
        public int Width, Height;
        public int X, Y;
    }

    private static readonly Dictionary<int, Sprite> rounded = new Dictionary<int, Sprite>();
    private static readonly Dictionary<int, Sprite> shadows = new Dictionary<int, Sprite>();
    private static readonly Dictionary<string, Sprite> icons = new Dictionary<string, Sprite>();
    private static Texture2D texture;
    private static bool built;

    /// <summary>
    /// Builds the atlas on first use (any request): 1024 x 1024 RGBA32 with mips, shelf packer, 8-texel extruded
    /// gutters, every radius and ring in CarExplorerHudStyle.PrewarmRounded, the desktop shadow and every icon in
    /// CarExplorerHudIcons.Names; Apply(true, true).
    /// </summary>
    public static void Ensure()
    {
        if (built) return;
        built = true;
        Build();
    }

    /// <summary>Null when not in the atlas.</summary>
    public static Sprite Rounded(int radius, float ring)
    {
        Ensure();
        return rounded.TryGetValue(CarExplorerHudStyle.RoundedKey(radius, ring), out Sprite sprite) && sprite != null
            ? sprite
            : null;
    }

    /// <summary>Null when not in the atlas.</summary>
    public static Sprite Shadow(int radius, int blur)
    {
        Ensure();
        return shadows.TryGetValue(CarExplorerHudStyle.ShadowKey(radius, blur), out Sprite sprite) && sprite != null
            ? sprite
            : null;
    }

    /// <summary>Null when not in the atlas.</summary>
    public static Sprite Icon(string name)
    {
        Ensure();
        return name != null && icons.TryGetValue(name, out Sprite sprite) && sprite != null ? sprite : null;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        // Entering Play Mode without a domain reload keeps statics alive between sessions: free the last session's
        // atlas and build it again on first use.
        DestroySprites(rounded);
        DestroySprites(shadows);
        foreach (Sprite sprite in icons.Values)
            if (sprite != null) Object.Destroy(sprite);
        icons.Clear();
        if (texture != null) Object.Destroy(texture);
        texture = null;
        built = false;
    }

    private static void DestroySprites(Dictionary<int, Sprite> sprites)
    {
        foreach (Sprite sprite in sprites.Values)
            if (sprite != null) Object.Destroy(sprite);
        sprites.Clear();
    }

    // ------------------------------------------------------------------ building

    private static void Build()
    {
        List<Item> items = CollectItems();
        // Tallest first, so each shelf wastes little height.
        items.Sort((a, b) => b.Height != a.Height ? b.Height.CompareTo(a.Height) : a.Key.CompareTo(b.Key));
        int left = Pack(items);
        if (left > 0 && Debug.isDebugBuild)
            Debug.LogWarning("[Car Explorer HUD] The sprite atlas is full; " + left +
                " sprites are drawn on their own textures.");

        // Transparent white, so filtering at a gutter's outer edge never darkens a sprite's rim.
        var pixels = new Color32[Size * Size];
        var clear = new Color32(255, 255, 255, 0);
        for (int i = 0; i < pixels.Length; i++) pixels[i] = clear;
        for (int i = 0; i < items.Count; i++)
        {
            Item item = items[i];
            if (item.X < 0) continue;
            switch (item.Kind)
            {
                case Kind.Rounded:
                    CarExplorerHudStyle.DrawRounded(pixels, Size, item.X, item.Y, item.Key / 1000,
                        item.Key % 1000 / 100f);
                    break;
                case Kind.Shadow:
                    CarExplorerHudStyle.DrawShadow(pixels, Size, item.X, item.Y, item.Key / 1000, item.Key % 1000);
                    break;
                default:
                    CarExplorerHudStyle.DrawIcon(pixels, Size, item.X, item.Y, item.Icon);
                    break;
            }
            Extrude(pixels, item.X, item.Y, item.Width, item.Height);
        }

        texture = new Texture2D(Size, Size, TextureFormat.RGBA32, true)
        {
            name = "HUD Atlas",
            wrapMode = TextureWrapMode.Clamp,
            // Blends between mips too, so world-space panels do not pop as the head moves.
            filterMode = FilterMode.Trilinear,
            hideFlags = HideFlags.DontSave
        };
        texture.SetPixels32(pixels);
        texture.Apply(true, true);

        for (int i = 0; i < items.Count; i++)
        {
            Item item = items[i];
            if (item.X < 0) continue;
            var rect = new Rect(item.X, item.Y, item.Width, item.Height);
            switch (item.Kind)
            {
                case Kind.Rounded:
                {
                    float border = item.Key / 1000 * CarExplorerHudStyle.Supersample;
                    rounded[item.Key] = MakeSprite("HUD Rounded " + item.Key, rect, border);
                    break;
                }
                case Kind.Shadow:
                {
                    float border = (item.Key / 1000 + item.Key % 1000) * CarExplorerHudStyle.Supersample;
                    shadows[item.Key] = MakeSprite("HUD Shadow " + item.Key, rect, border);
                    break;
                }
                default:
                {
                    string name = CarExplorerHudIcons.Names[item.Icon];
                    icons[name] = MakeSprite("HUD Icon " + name, rect, 0f);
                    break;
                }
            }
        }
    }

    private static List<Item> CollectItems()
    {
        var items = new List<Item>();
        int[] roundedKeys = CarExplorerHudStyle.PrewarmRounded;
        for (int i = 0; i < roundedKeys.Length; i++)
        {
            int size = CarExplorerHudStyle.RoundedTexels(roundedKeys[i] / 1000);
            items.Add(new Item { Kind = Kind.Rounded, Key = roundedKeys[i], Width = size, Height = size });
        }
        int[] shadowKeys = CarExplorerHudStyle.PrewarmShadows;
        for (int i = 0; i < shadowKeys.Length; i++)
        {
            int size = CarExplorerHudStyle.ShadowTexels(shadowKeys[i] / 1000, shadowKeys[i] % 1000);
            items.Add(new Item { Kind = Kind.Shadow, Key = shadowKeys[i], Width = size, Height = size });
        }
        for (int i = 0; i < CarExplorerHudIcons.Names.Length; i++)
        {
            int size = CarExplorerHudStyle.IconTexels;
            items.Add(new Item { Kind = Kind.Icon, Key = -1 - i, Icon = i, Width = size, Height = size });
        }
        return items;
    }

    // Shelf packing in item order. Sets each item's inner origin (inside its gutter), or X = -1 when it does not fit;
    // returns how many did not fit.
    private static int Pack(List<Item> items)
    {
        int x = 0, y = 0, shelf = 0, left = 0;
        for (int i = 0; i < items.Count; i++)
        {
            Item item = items[i];
            int width = item.Width + Gutter * 2, height = item.Height + Gutter * 2;
            if (x + width > Size)
            {
                y += shelf;
                x = 0;
                shelf = 0;
            }
            if (width > Size || y + height > Size)
            {
                item.X = item.Y = -1;
                left++;
            }
            else
            {
                item.X = x + Gutter;
                item.Y = y + Gutter;
                x += width;
                shelf = Mathf.Max(shelf, height);
            }
            items[i] = item;
        }
        return left;
    }

    // Repeats a sprite's edge texels over its gutter: first sideways along each row, then whole rows up and down.
    private static void Extrude(Color32[] pixels, int x, int y, int width, int height)
    {
        for (int j = 0; j < height; j++)
        {
            int row = (y + j) * Size;
            Color32 first = pixels[row + x], last = pixels[row + x + width - 1];
            for (int g = 1; g <= Gutter; g++)
            {
                pixels[row + x - g] = first;
                pixels[row + x + width - 1 + g] = last;
            }
        }
        int from = x - Gutter, count = width + Gutter * 2;
        for (int g = 1; g <= Gutter; g++)
        {
            System.Array.Copy(pixels, y * Size + from, pixels, (y - g) * Size + from, count);
            System.Array.Copy(pixels, (y + height - 1) * Size + from, pixels, (y + height - 1 + g) * Size + from,
                count);
        }
    }

    // Same pixels per unit and pivot as CarExplorerHudStyle's standalone sprites, so swapping one for the other
    // changes nothing on screen.
    private static Sprite MakeSprite(string name, Rect rect, float border)
    {
        Sprite sprite = Sprite.Create(texture, rect, new Vector2(0.5f, 0.5f), 100f * CarExplorerHudStyle.Supersample,
            0, SpriteMeshType.FullRect, new Vector4(border, border, border, border));
        sprite.name = name;
        sprite.hideFlags = HideFlags.DontSave;
        return sprite;
    }
}
