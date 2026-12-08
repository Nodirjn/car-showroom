using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The rear wall's three backlit posters (the MeshRenderers named 'Wall display N • illuminated advertising panel')
/// drift slowly, a camera move over a still: each zooms in by up to 6 % and back over 18 s (smooth turns) while the
/// zoomed window wanders round the poster's centre, the screens 6 s apart. URP Lit samples the poster's emission map
/// with the base map's tiling and offset, so the drift is the material's own _BaseMap_ST scaled and offset in a
/// per-renderer property block on the poster's material slot; the window always stays inside the poster.
/// Cost: the three poster faces leave SRP batching (three draws through the per-object path), about 0.01 ms CPU.
/// While <see cref="AurelleAmbientMotion.Paused"/> is set, and when disabled, the property blocks are removed (the
/// posters exactly as authored, SRP batched again) and the clock starts again from 0; the drift eases in over its first
/// 3 s, so it resumes without a jump. A rendering helper created by <see cref="AurelleAmbientMotion"/>;
/// allocation-free per frame.
/// </summary>
[DisallowMultipleComponent]
public sealed class AurelleDisplayDrift : MonoBehaviour
{
    // Scene names (a contract with the interior realism tool).
    private const string NamePrefix = "Wall display ";
    private const string NameSuffix = "illuminated advertising panel";
    private const string ZonesRootName = "Showroom Interior Zones";
    private const int MaxScreens = 3;

    // PingPong over 9 s: an 18 s zoom cycle; the zoom's depth; the window's wander (share of the spare margin round
    // the centre, radians per second); the screens' time offset; the ease-in.
    private const float HalfCycle = 9f;
    private const float Zoom = 0.06f;
    private const float Wander = 0.175f;
    private const float WanderRate = 0.05f;
    private const float ScreenStagger = 6f;
    private const float EaseIn = 3f;

    private static readonly int BaseMapStId = Shader.PropertyToID("_BaseMap_ST");
    private static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");
    private static readonly int EmissionMapId = Shader.PropertyToID("_EmissionMap");

    private readonly MeshRenderer[] screens = new MeshRenderer[MaxScreens];
    private readonly int[] slots = new int[MaxScreens];
    private readonly Vector4[] authoredSt = new Vector4[MaxScreens];
    private readonly MaterialPropertyBlock[] blocks = new MaterialPropertyBlock[MaxScreens];
    private int count;
    private float clock;
    private bool cleared = true;

    /// <summary>The posters found (at most 3), in name order.</summary>
    public int ScreenCount => count;

    /// <summary>A poster's renderer, in name order.</summary>
    public MeshRenderer GetScreen(int index) => index >= 0 && index < count ? screens[index] : null;

    /// <summary>The material slot of a poster's renderer that carries the poster (and its property block).</summary>
    public int GetSlot(int index) => index >= 0 && index < count ? slots[index] : -1;

    private void Start()
    {
        // Once: the interior zones first (where the displays are), else the whole scene.
        GameObject zones = GameObject.Find(ZonesRootName);
        MeshRenderer[] candidates = zones != null
            ? zones.GetComponentsInChildren<MeshRenderer>(true)
            : FindObjectsByType<MeshRenderer>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        Collect(candidates);
        if (count == 0 && zones != null)
            Collect(FindObjectsByType<MeshRenderer>(FindObjectsInactive.Include, FindObjectsSortMode.None));
        if (count == 0) enabled = false;
    }

    private void Collect(MeshRenderer[] candidates)
    {
        var found = new List<MeshRenderer>(MaxScreens);
        foreach (MeshRenderer candidate in candidates)
        {
            string name = candidate.name;
            if (name.StartsWith(NamePrefix, StringComparison.Ordinal) &&
                name.EndsWith(NameSuffix, StringComparison.Ordinal))
                found.Add(candidate);
        }
        // In name order (display 1, 2, 3), so each screen's phase is the same in every run.
        found.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
        count = 0;
        foreach (MeshRenderer screen in found)
        {
            if (count == MaxScreens) break;
            if (!TryPosterSlot(screen, out int slot, out Vector4 st)) continue;
            screens[count] = screen;
            slots[count] = slot;
            authoredSt[count] = st;
            blocks[count] = new MaterialPropertyBlock();
            count++;
        }
    }

    // The slot whose material shows the poster (an emission map), else the first with a base map; its tiling and offset.
    private static bool TryPosterSlot(MeshRenderer screen, out int slot, out Vector4 st)
    {
        Material[] materials = screen.sharedMaterials;
        slot = -1;
        for (int i = 0; i < materials.Length && slot < 0; i++)
        {
            Material material = materials[i];
            if (material != null && material.HasProperty(BaseMapId) && material.HasProperty(EmissionMapId) &&
                material.GetTexture(EmissionMapId) != null)
                slot = i;
        }
        for (int i = 0; i < materials.Length && slot < 0; i++)
            if (materials[i] != null && materials[i].HasProperty(BaseMapId))
                slot = i;
        if (slot < 0)
        {
            st = default;
            return false;
        }
        Vector2 scale = materials[slot].GetTextureScale(BaseMapId), offset = materials[slot].GetTextureOffset(BaseMapId);
        st = new Vector4(scale.x, scale.y, offset.x, offset.y);
        return true;
    }

    private void LateUpdate()
    {
        if (count == 0) return;
        if (AurelleAmbientMotion.Paused)
        {
            if (!cleared) Clear();
            return;
        }
        clock += Time.deltaTime;
        float ease = clock >= EaseIn ? 1f : Mathf.SmoothStep(0f, 1f, clock / EaseIn);
        for (int i = 0; i < count; i++)
        {
            MeshRenderer screen = screens[i];
            if (screen == null) continue;
            float phase = clock + ScreenStagger * i;
            float p = Mathf.PingPong(phase / HalfCycle, 1f);
            float k = p * p * (3f - 2f * p) * ease;
            float scale = 1f / (1f + Zoom * k);
            float u = WanderRate * phase + i;
            float margin = 1f - scale;
            float ox = margin * (0.5f + Wander * Mathf.Cos(u));
            float oy = margin * (0.5f + Wander * Mathf.Sin(u));
            Vector4 st = authoredSt[i];
            blocks[i].SetVector(BaseMapStId, new Vector4(st.x * scale, st.y * scale, st.z + st.x * ox, st.w + st.y * oy));
            screen.SetPropertyBlock(blocks[i], slots[i]);
        }
        cleared = false;
    }

    private void OnDisable()
    {
        if (!cleared) Clear();
    }

    // Every poster exactly as authored (no property block, SRP batched); the clock back at the start.
    private void Clear()
    {
        for (int i = 0; i < count; i++)
            if (screens[i] != null)
                screens[i].SetPropertyBlock(null, slots[i]);
        cleared = true;
        clock = 0f;
    }
}
