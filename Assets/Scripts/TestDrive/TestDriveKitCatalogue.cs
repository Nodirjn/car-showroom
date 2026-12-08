using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The facade kit pieces prepared by the editor tool TestDriveKitImport (menu Aurelle/Test Drive/Import Facade Kits)
/// from the Poly Haven CC0 kits modular_urban_apartments_facade, modular_factory_facade, modular_metal_gutter and
/// modular_fire_escape, saved as Resources/TestDrive/Kit/KitCatalogue.asset and read by <see cref="TestDriveKitFacades"/>.
/// Piece frame: x across the facade, y up, z out of the wall towards the street; the origin is the bottom centre of the
/// module on the wall plane (inserts take the frame of the wall they sit in). Glass is not part of the meshes: each
/// insert carries its pane rectangles instead (drawn with the room shader at run time).
/// </summary>
public sealed class TestDriveKitCatalogue : ScriptableObject
{
    public const string ResourcePath = "TestDrive/Kit/KitCatalogue";

    [Serializable]
    public sealed class Pane
    {
        public Vector3 centre;   // piece frame, on the glass plane
        public Vector2 size;     // width, height (m)
    }

    [Serializable]
    public sealed class Piece
    {
        public string kit;        // apartment, factory, gutter, fireescape
        public string name;       // node name in the kit file, e.g. wall_window_centered_small_01
        public string family;     // wall, insert, cornice, crown, pier, base, dado, corner, gutter, fire escape
        public Mesh mesh;
        public Material[] materials;   // per submesh, the kit's own materials
        public string[] slots;         // per submesh, the kit material name (plaster, brick, trim_01, objects, ...)
        public Vector3 size;           // bounds size in the piece frame
        public Vector3 boundsMin, boundsMax;
        public string insert;          // walls: the matching insert piece (empty when none)
        public Vector3 insertOffset;   // the insert's frame origin in this wall's frame
        public Rect[] openings;        // walls: the openings on the wall plane (piece frame x, y)
        public bool ownReveals;        // walls: the opening sides are modelled (not a flat plane)
        public Pane[] panes;           // inserts: the glass rectangles
        public int triangles, rawTriangles;
    }

    public float apartmentMetresPerUv = 3f, factoryMetresPerUv = 3f;
    public List<Piece> pieces = new List<Piece>();

    [NonSerialized] private Dictionary<string, Piece> byKey;

    public Piece Find(string kit, string name)
    {
        if (byKey == null)
        {
            byKey = new Dictionary<string, Piece>();
            foreach (Piece p in pieces) if (p != null) byKey[p.kit + "/" + p.name] = p;
        }
        return byKey.TryGetValue(kit + "/" + name, out Piece piece) ? piece : null;
    }

    /// <summary>All pieces of a kit whose name starts with <paramref name="prefix"/>, in name order.</summary>
    public List<Piece> All(string kit, string prefix)
    {
        var list = new List<Piece>();
        foreach (Piece p in pieces)
            if (p != null && p.kit == kit && p.name.StartsWith(prefix, StringComparison.Ordinal)) list.Add(p);
        list.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
        return list;
    }
}
