using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// The section view of ICarExplorerModel: a cutting plane across the car's rest box, perpendicular to one of the car's
// own axes (CarExplorerSectionAxis: length, width, height), as on a cutaway drawing.
// - The side of the plane where the visitor's eye is comes off, so the cut opens toward them: a part wholly on that
//   side is not drawn (forceRenderingOff) and its own selection box is off, so rays, XR casts and grabs pass it (the
//   boxes switch in batches of SectionBoxesPerFrame; picking skips a part that is not drawn meanwhile).
// - A part the plane runs through turns to the X-ray glass (the shell's glass path: GhostRenderer, Swap, the fade), so
//   what it holds shows through it, while the parts wholly behind the cut stay as they are and carry the read: the
//   glass of a cut part is fainter than the X-ray shell's, faintest for the body shell and a sheet or a run that spans
//   the car (the body frame, the harness). The inner content (the V6, the internals) is drawn in every view
//   meanwhile, as the isolation draws it.
// - The plane is scene geometry under the car, "Car Explorer Section Plane": an almost clear sheet over the car's box
//   on the plane with faint major lines every 0.5 m from the car's centre lines (a bright cross where they meet), a
//   bright frame and a ruler along the frame's inner edge (a tick every 0.1 m, a long one every 0.5 m); one mesh and
//   one material on the X-ray glass shader (always in the build), its grid texture made once at runtime, drawn after
//   the solid parts and before the glass.
// The removed side is chosen for the eye when the cut starts or changes axis, and turns over once the eye has stood
// clearly on the other side (SectionSideHysteresis) for SectionFlipDelay, never while the slider moves the plane.
// Every part's box at rest is measured once along the car's three axes (its mesh box at its rest pose) and sorted, so
// a move of the plane looks only at the parts whose ends it passes and changes only those whose state changes. A part
// away from its place (the taken-out assembly, a part left where it was released) is classified by its box where it
// stands, and only inside the car's rest box: what stands outside the car is never cut. A part on the move (a command's
// move, the Rotate scrub, a grab, a glide home) is drawn as it is until it stops, then classified where it stopped.
// The section ends with ResetAll, Back (its first step), on entering the exploded view (CanSection is false there and
// while the assembly sequence plays) and with the explorer. Every state ends exactly: renderer flags and colliders at
// once, materials once their glass has faded back (Unswap); the low proxies stay off meanwhile (IsLowProxyClean).
public sealed partial class CarExplorerController
{
    // What the cut does to a part: nothing, glass (the plane runs through it) or not drawn (wholly on the removed side).
    private enum SectionCut : byte { None, Glass, Hidden }

    private const string SectionPlaneName = "Car Explorer Section Plane";
    // The eye turns the cut over once it has stood this far (metres) past the plane on the kept side for
    // SectionFlipDelay seconds (a lean or a step does not), and not within SectionHoldTime of a move of the plane (a
    // slider without a gesture).
    private const float SectionSideHysteresis = 0.3f;
    private const float SectionFlipDelay = 0.75f;
    private const float SectionHoldTime = 0.5f;
    // Selection boxes switched per frame: a flip of the cut changes several hundred, which the physics takes in
    // batches rather than in one frame.
    private const int SectionBoxesPerFrame = 150;
    // A part away from its place is cut only where its box reaches this far (metres) into the car's rest box.
    private const float SectionVolumeMargin = 0.02f;
    // The sheet: past the car's box by SectionPlaneMargin on every side (not below the floor), its frame
    // SectionFrameWidth wide, its grid's major cell SectionGridCell (one texture tile), the bright cross at a major
    // node SectionGridCrossTexels long each way (about 2 cm).
    private const float SectionPlaneMargin = 0.06f;
    private const float SectionFrameWidth = 0.012f;
    private const float SectionGridCell = 0.5f;
    private const int SectionGridTexels = 320;
    private const int SectionGridCrossTexels = 13;
    // The ruler along the frame's inner edge: a tick every SectionTickStep from the car's centre lines, a long and wide
    // one on every major line, none closer to a corner than a long tick's length.
    private const float SectionTickStep = 0.1f;
    private const int SectionTicksPerCell = 5;
    private const float SectionTickLength = 0.03f;
    private const float SectionMajorTickLength = 0.06f;
    private const float SectionTickWidth = 0.004f;
    private const float SectionMajorTickWidth = 0.006f;
    // Glass of a cut part, as a scale of the X-ray glass. The body shell (skin, floor tub, cabin trims) and any sheet
    // or run that spans the car along the cut (SectionSheetAlong of the axis) and across it (SectionSheetAcross of
    // another: the body frame, the harness, the brake lines) are faintest, so they keep the car's outline without
    // veiling the cut; any other cut part (the V6's block, a seat, a wheel) is a little stronger. A selected cut part
    // rises to SectionHighlightOpacity at most: its tint shows the selection, full glass would hide the cut.
    private const float SectionGlassOpacity = 0.35f;
    private const float SectionSheetOpacity = 0.18f;
    private const float SectionHighlightOpacity = 0.5f;
    private const float SectionSheetAlong = 0.7f;
    private const float SectionSheetAcross = 0.5f;
    // The sheet's tint (blue engineering ink, above 1 so the frame, the ruler and the crosses stay bright in a dim
    // room).
    private static readonly Color SectionPlaneTint = new Color(0.62f, 0.9f, 1.35f, 1f);

    private bool sectionOn;
    private CarExplorerSectionAxis sectionAxis = CarExplorerSectionAxis.Length;
    private float sectionPosition = 0.5f;
    // +1: the side of larger coordinates along the axis (the front, the right, the top) comes off; -1: the other.
    private float sectionSide = 1f;
    // When the plane last moved, and whether a slider's gesture moved it (its consequences wait for its end).
    private float sectionTouchTime = float.NegativeInfinity;
    private bool sectionSettleAfterGesture;
    // A move ran (or a grab ended): every part is classified again once nothing moves.
    private bool sectionRescanPending;
    private int sectionHiddenCount, sectionGlassCount;
    // Since when the eye has stood past the plane on the kept side (negative: it does not).
    private float sectionEyePastTime = -1f;
    // Parts whose own selection box waits for its switch (Part.SectionBoxQueued), in the order their state changed.
    private readonly List<Part> sectionBoxQueue = new List<Part>();

    // The tables, built once on the first cut: the car's axes (forward, right, up), its rest box along them (origin
    // and length, metres), every part's rest extent along each axis as shares of that box (by SectionIndex), and the
    // same extents sorted with the parts' indices in that order.
    private bool sectionReady;
    private readonly Vector3[] sectionAxes = new Vector3[3];
    private readonly float[] sectionOrigin = new float[3];
    private readonly float[] sectionLength = new float[3];
    private float[][] sectionRestMin, sectionRestMax;
    private float[][] sectionSortedMin, sectionSortedMax;
    private int[][] sectionByMin, sectionByMax;
    // Parts classified by their box where they stand (away from their place, not moving).
    private readonly List<Part> sectionAway = new List<Part>();

    // The sheet: its object, mesh, material and grid texture. The mesh holds the grid (vertices 0-3), the frame (4-11)
    // and room for the most ruler ticks any axis needs (4 vertices each), made once with the tables and rewritten in
    // place; only the ticks in use are indexed.
    private GameObject sectionPlane;
    private Mesh sectionPlaneMesh;
    private Material sectionPlaneMaterial;
    private Texture2D sectionGridTexture;
    private Vector3[] sectionPlaneVertices;
    private Vector3[] sectionPlaneNormals;
    private Vector2[] sectionPlaneUvs;
    private int[] sectionPlaneIndices;
    private int sectionTickCapacity;
    private const int SectionPlaneFixedVertices = 12;
    private const int SectionPlaneFixedIndices = 30;

    // ---------------------------------------------------------------- ICarExplorerModel: section view

    public bool CanSection =>
        initialized && root != null && view != CarExplorerView.Exploded && !AssemblyPlaying && !ghostShaderUnavailable;

    public bool SectionActive => sectionOn;

    public CarExplorerSectionAxis SectionAxis => sectionAxis;

    public float SectionPosition => sectionPosition;

    // For tools: parts the cut does not draw, parts it draws as glass, and selection boxes still waiting for their
    // switch.
    public int SectionHiddenCount => sectionHiddenCount;
    public int SectionGlassCount => sectionGlassCount;
    public int SectionBoxBacklog => sectionBoxQueue.Count;

    public void SetSection(bool on)
    {
        if (!initialized || on == sectionOn || (on && !CanSection))
            return;
        EndAdjust();
        if (on)
        {
            if (!BeginSection())
                return;
        }
        else
            EndSection();
        NotifyChanged();
    }

    public void SetSectionAxis(CarExplorerSectionAxis axis)
    {
        if (!initialized || axis == sectionAxis || axis < CarExplorerSectionAxis.Length ||
            axis > CarExplorerSectionAxis.Height)
            return;
        EndAdjust();
        sectionAxis = axis;
        if (sectionOn)
        {
            ChooseSectionSide();
            PlaceSectionPlane();
            ClassifySection();
            SettleSection();
        }
        NotifyChanged();
    }

    public void SetSectionPosition(float position)
    {
        if (!initialized || float.IsNaN(position))
            return;
        position = Mathf.Clamp01(position);
        TouchAdjust(CarExplorerAdjust.Section);
        sectionTouchTime = Time.unscaledTime;
        if (position == sectionPosition)
            return;
        float from = sectionPosition;
        sectionPosition = position;
        bool gesture = adjusting && adjustKind == CarExplorerAdjust.Section;
        if (sectionOn)
        {
            PlaceSectionPlane();
            SweepSection(from, position);
            if (gesture)
                sectionSettleAfterGesture = true;
            else
                SettleSection();
        }
        if (!gesture)
            NotifyChanged();
    }

    // ---------------------------------------------------------------- on and off

    // The cut starts for the visitor's eye where they stand. False when the glass shader is missing (CanSection turns
    // false with it).
    private bool BeginSection()
    {
        if (!EnsureGhostMaterials())
        {
            NotifyChanged();
            return false;
        }
        EnsureSectionTables();
        EnsureSectionPlane();
        // The proxies draw the whole car; the parts draw themselves before any of them is cut.
        SetLowProxyShown(false);
        sectionOn = true;
        sectionRescanPending = false;
        sectionSettleAfterGesture = false;
        ChooseSectionSide();
        PlaceSectionPlane();
        sectionPlane.SetActive(true);
        // The inner content comes out first (IsInnerNeededAtRest), so the cut decides what of it is drawn.
        UpdateInnerRendering();
        ClassifySection();
        SetSectionBlocker(true);
        SettleSection();
        return true;
    }

    // Every part as it was: drawn, its own box on as its other states have it, its glass fading back to its own
    // materials. Raises no Changed (the caller does).
    private void EndSection()
    {
        if (!sectionOn)
            return;
        sectionOn = false;
        sectionRescanPending = false;
        sectionSettleAfterGesture = false;
        foreach (Part part in parts)
        {
            part.SectionMoving = false;
            part.SectionAway = false;
            SetPartSection(part, SectionCut.None);
        }
        // Every box as its other states have it, now: nothing of the cut is left once it has ended.
        SwitchSectionBoxes(int.MaxValue);
        sectionAway.Clear();
        if (sectionPlane != null)
            sectionPlane.SetActive(false);
        SetSectionBlocker(false);
        // The inner content goes back under the body where nothing else draws it (the V6 in the normal view): a part
        // held there is let go of and glides home, as when the isolation ends.
        UpdateInnerRendering();
        CancelGrabs(false, false, true);
        UpdateSlotGhosts();
        SettleSection();
    }

    // The isolation's box keeps walking bodies out of the car while parts are hidden (their boxes are off), as it
    // does while something is isolated; it stays while either needs it.
    private void SetSectionBlocker(bool on)
    {
        if (on)
        {
            EnsureIsolationBlocker();
            if (isolationBlocker == null || isolationBlocker.activeSelf)
                return;
            isolationBlocker.SetActive(true);
            IgnoreBodiesInBlocker();
            return;
        }
        if (isolated != null || isolationBlocker == null || !isolationBlocker.activeSelf)
            return;
        RestoreBlockerCollisions();
        isolationBlocker.SetActive(false);
    }

    // What the new cut hides is no longer explained (as after a move: FinishTransition).
    private void SettleSection()
    {
        if (selected != null && !IsNodeVisible(selected))
            SelectNode(null, null);
    }

    // ---------------------------------------------------------------- every frame (CarExplorerController.Update)

    // No allocation; with nothing moving and the eye on the removed side, nothing is done.
    private void UpdateSection()
    {
        if (!sectionOn)
            return;
        // Entered the exploded view, or the assembly sequence started, by a path that did not end the cut.
        if (!CanSection)
        {
            EndSection();
            NotifyChanged();
            return;
        }
        SwitchSectionBoxes(SectionBoxesPerFrame);
        bool gesture = adjusting && adjustKind == CarExplorerAdjust.Section;
        if (sectionSettleAfterGesture && !gesture)
        {
            sectionSettleAfterGesture = false;
            SettleSection();
        }
        if (!gesture)
            FollowSectionEye();
        else
            sectionEyePastTime = -1f;

        // Parts on the move are drawn as they are; once nothing moves, every part is classified where it stands.
        bool moving = transitionT < 1f || scrubbing || returningParts.Count > 0;
        if (moving)
        {
            if (transitionT < 1f)
                foreach (MotionTrack track in movingTracks)
                    MarkSectionMoving(track.Part);
            if (scrubbing)
            {
                if (scrubOnly != null)
                    foreach (Part part in scrubOnly.AllParts)
                        MarkSectionMoving(part);
                else
                    foreach (MotionTrack track in motionTracks)
                        if (track.Moving)
                            MarkSectionMoving(track.Part);
            }
            foreach (Part part in returningParts)
                MarkSectionMoving(part);
            sectionRescanPending = true;
            return;
        }
        if (!sectionRescanPending)
            return;
        sectionRescanPending = false;
        ClassifySection();
        SettleSection();
    }

    private void MarkSectionMoving(Part part)
    {
        if (part == null || part.SectionMoving)
            return;
        part.SectionMoving = true;
        SetPartSection(part, SectionCut.None);
    }

    // A grab (CarExplorerController.OnPartGrabbed) moves the part with the hand; its release asks for a new look.
    private void OnSectionGrab(Part part, bool held)
    {
        if (!sectionOn)
            return;
        if (held)
            MarkSectionMoving(part);
        else
            sectionRescanPending = true;
    }

    // The removed side turns over once the eye has stood clearly on the kept side for SectionFlipDelay, not while the
    // plane is being moved.
    private void FollowSectionEye()
    {
        if (viewCamera == null || Time.unscaledTime - sectionTouchTime < SectionHoldTime)
        {
            sectionEyePastTime = -1f;
            return;
        }
        int axis = (int)sectionAxis;
        float eye = Vector3.Dot(viewCamera.transform.position, sectionAxes[axis]);
        float plane = sectionOrigin[axis] + sectionPosition * sectionLength[axis];
        if ((eye - plane) * sectionSide >= -SectionSideHysteresis)
        {
            sectionEyePastTime = -1f;
            return;
        }
        if (sectionEyePastTime < 0f)
            sectionEyePastTime = Time.unscaledTime;
        if (Time.unscaledTime - sectionEyePastTime < SectionFlipDelay)
            return;
        sectionEyePastTime = -1f;
        sectionSide = -sectionSide;
        ClassifySection();
        SettleSection();
        NotifyChanged();
    }

    private void ChooseSectionSide()
    {
        sectionEyePastTime = -1f;
        if (viewCamera == null)
        {
            sectionSide = 1f;
            return;
        }
        int axis = (int)sectionAxis;
        float eye = Vector3.Dot(viewCamera.transform.position, sectionAxes[axis]);
        float plane = sectionOrigin[axis] + sectionPosition * sectionLength[axis];
        sectionSide = eye >= plane ? 1f : -1f;
    }

    // ---------------------------------------------------------------- classification

    // Every part: on the move, away from its place, or home.
    private void ClassifySection()
    {
        sectionAway.Clear();
        int axis = (int)sectionAxis;
        foreach (Part part in parts)
        {
            part.SectionMoving = IsSectionPartMoving(part);
            part.SectionAway = !part.SectionMoving && !IsSectionPartHome(part);
            if (part.SectionMoving)
                SetPartSection(part, SectionCut.None);
            else if (part.SectionAway)
            {
                sectionAway.Add(part);
                SetPartSection(part, ClassifySectionAway(part));
            }
            else
                SetPartSection(part, ClassifySectionExtent(sectionRestMin[axis][part.SectionIndex],
                    sectionRestMax[axis][part.SectionIndex]));
        }
        UpdateSlotGhosts();
    }

    // The plane moved from `from` to `to`: only a part with an end between the two can change.
    private void SweepSection(float from, float to)
    {
        int axis = (int)sectionAxis;
        float low = Mathf.Min(from, to), high = Mathf.Max(from, to);
        SweepSorted(sectionSortedMin[axis], sectionByMin[axis], axis, low, high);
        SweepSorted(sectionSortedMax[axis], sectionByMax[axis], axis, low, high);
        // A part that started moving since it was classified (a move, a hand) is drawn as it is until it stops.
        foreach (Part part in sectionAway)
            if (!part.SectionMoving)
                SetPartSection(part, ClassifySectionAway(part));
        UpdateSlotGhosts();
    }

    private void SweepSorted(float[] sorted, int[] order, int axis, float low, float high)
    {
        // The first entry not below `low`.
        int first = 0, last = sorted.Length;
        while (first < last)
        {
            int middle = (first + last) >> 1;
            if (sorted[middle] < low) first = middle + 1;
            else last = middle;
        }
        for (int k = first; k < sorted.Length && sorted[k] <= high; k++)
        {
            Part part = parts[order[k]];
            if (part.SectionMoving || part.SectionAway)
                continue;
            SetPartSection(part, ClassifySectionExtent(sectionRestMin[axis][part.SectionIndex],
                sectionRestMax[axis][part.SectionIndex]));
        }
    }

    // An extent along the axis, as shares of the car's box: through the plane, wholly on the removed side, or kept.
    private SectionCut ClassifySectionExtent(float min, float max)
    {
        float plane = sectionPosition;
        if (min < plane && max > plane)
            return SectionCut.Glass;
        bool removed = sectionSide > 0f ? min >= plane : max <= plane;
        return removed ? SectionCut.Hidden : SectionCut.None;
    }

    // A part away from its place, by its mesh box where it stands; untouched where that box lies outside the car's.
    private SectionCut ClassifySectionAway(Part part)
    {
        return part.Target == null
            ? SectionCut.None
            : ClassifySectionBox(part.Target.localToWorldMatrix, part.LocalBounds);
    }

    // True when the cut removes a dropped part's slot ghost (its mesh box in its slot, as a part away is classified).
    private bool IsSlotGhostCut(Part part)
    {
        return sectionOn && sectionReady && part.SlotGhost != null &&
               ClassifySectionBox(part.SlotGhost.transform.localToWorldMatrix, part.LocalBounds) == SectionCut.Hidden;
    }

    // A box in a transform's space against the cut; untouched where it lies outside the car's rest box.
    private SectionCut ClassifySectionBox(Matrix4x4 toWorld, Bounds local)
    {
        float axisMin = 0f, axisMax = 0f;
        for (int a = 0; a < 3; a++)
        {
            GetSectionExtent(toWorld, local, a, out float min, out float max);
            float margin = SectionVolumeMargin / sectionLength[a];
            if (max <= margin || min >= 1f - margin)
                return SectionCut.None;
            if (a != (int)sectionAxis)
                continue;
            axisMin = min;
            axisMax = max;
        }
        return ClassifySectionExtent(axisMin, axisMax);
    }

    // The box's extent along a car axis, as shares of the car's rest box.
    private void GetSectionExtent(Matrix4x4 toWorld, Bounds local, int axis, out float min, out float max)
    {
        ProjectSectionBox(toWorld, local, sectionAxes[axis], out min, out max);
        float length = sectionLength[axis];
        min = (min - sectionOrigin[axis]) / length;
        max = (max - sectionOrigin[axis]) / length;
    }

    // A box in a transform's space, along a world direction (metres): its centre's coordinate less and plus the reach
    // of its three turned and scaled half axes (exact for an oriented box).
    private static void ProjectSectionBox(Matrix4x4 toWorld, Bounds local, Vector3 d, out float min, out float max)
    {
        Vector3 e = local.extents;
        float center = Vector3.Dot(d, toWorld.MultiplyPoint3x4(local.center));
        float reach = Mathf.Abs(d.x * toWorld.m00 + d.y * toWorld.m10 + d.z * toWorld.m20) * e.x +
                      Mathf.Abs(d.x * toWorld.m01 + d.y * toWorld.m11 + d.z * toWorld.m21) * e.y +
                      Mathf.Abs(d.x * toWorld.m02 + d.y * toWorld.m12 + d.z * toWorld.m22) * e.z;
        min = center - reach;
        max = center + reach;
    }

    // A move under way (its track), the Rotate scrub, a glide home or a hand: the part does not stand still.
    private bool IsSectionPartMoving(Part part)
    {
        MotionTrack track = part.Track;
        if (track != null && track.Moving && (transitionT < 1f || scrubbing))
            return true;
        if (part.GrabInteractable != null && part.GrabInteractable.isSelected)
            return true;
        return returningParts.Count > 0 && returningParts.Contains(part);
    }

    // In its slot: its levels and its assembly at home, unturned, not left where it was released (or hung under one).
    private static bool IsSectionPartHome(Part part)
    {
        if (part.DisplacedByDrop)
            return false;
        if (part.Leaf == null)
            return true;
        Vector3 world = part.Leaf.World;
        return world.x == 0f && world.y == 0f && world.z == 0f && (part.Assembly == null || part.Assembly.Yaw == 0f);
    }

    // The part's renderers, own selection box and glass follow its state; only a change is written. The renderers
    // switch at once, the box joins the queue (SwitchSectionBoxes), the glass fades.
    private void SetPartSection(Part part, SectionCut state)
    {
        SectionCut previous = part.Section;
        if (previous == state)
        {
            // Still cut, perhaps across another axis: its glass may be a sheet's now, or no longer.
            if (state == SectionCut.Glass)
                SetSectionGlassOpacity(part, false);
            return;
        }
        part.Section = state;
        bool hidden = state == SectionCut.Hidden;
        if (hidden != (previous == SectionCut.Hidden))
        {
            sectionHiddenCount += hidden ? 1 : -1;
            foreach (Renderer renderer in part.Renderers)
                if (renderer != null)
                    renderer.forceRenderingOff = hidden;
            if (part.OwnsCollider && part.SelectionCollider != null && !part.SectionBoxQueued)
            {
                part.SectionBoxQueued = true;
                sectionBoxQueue.Add(part);
            }
        }
        bool glass = state == SectionCut.Glass;
        if (glass != (previous == SectionCut.Glass))
        {
            sectionGlassCount += glass ? 1 : -1;
            if (glass)
                SetSectionGlassOpacity(part, true);
            if (part.Ghosts != null)
                foreach (GhostRenderer ghost in part.Ghosts)
                {
                    RetargetGhost(ghost);
                    // Glass already (the X-ray shell): from the cut's opacity to its own, or back, at once.
                    if (ghost != null && ghost.Swapped)
                        WriteGhostBlocks(ghost, GetGhostHighlight(part));
                }
        }
    }

    // The cut's glass opacity for each of the part's renderers (the shell's and a sheet's, or another cut part's, never
    // above the renderer's own); written at once where it is glass already. `starting`: the part has just been cut.
    private void SetSectionGlassOpacity(Part part, bool starting)
    {
        if (part.Ghosts == null)
            return;
        float opacity = IsSectionSheet(part) ? SectionSheetOpacity : SectionGlassOpacity;
        foreach (GhostRenderer ghost in part.Ghosts)
        {
            if (ghost == null)
                continue;
            float cut = Mathf.Min(ghost.GlassOpacity, opacity);
            if (!starting && ghost.CutLook && ghost.CutOpacity == cut)
                continue;
            ghost.CutOpacity = cut;
            ghost.CutLook = true;
            if (!starting && ghost.Swapped)
                WriteGhostBlocks(ghost, GetGhostHighlight(part));
        }
    }

    // The body shell, or a sheet or a run across the car: the part's rest extent spans most of the cut's axis and much
    // of another.
    private bool IsSectionSheet(Part part)
    {
        int i = part.SectionIndex, a = (int)sectionAxis;
        if (part.IsShell)
            return true;
        if (i < 0)
            return false;
        float along = sectionRestMax[a][i] - sectionRestMin[a][i];
        int b = (a + 1) % 3, c = (a + 2) % 3;
        float across = Mathf.Max(sectionRestMax[b][i] - sectionRestMin[b][i],
            sectionRestMax[c][i] - sectionRestMin[c][i]);
        return along > SectionSheetAlong && across > SectionSheetAcross;
    }

    // The glass's opacity under the highlight (CarExplorerController.WriteGhostBlocks): the cut's while the part is cut
    // and while its glass fades back from the cut (a selected part's up to SectionHighlightOpacity); the renderer's
    // own, raised by the highlight, once the X-ray shell holds it as glass without the cut.
    private static float GetGhostOpacity(GhostRenderer ghost, float highlight)
    {
        if (ghost.CutLook && ghost.Part.Section != SectionCut.Glass && ghost.Target >= 1f)
            ghost.CutLook = false;
        return ghost.CutLook
            ? Mathf.Max(ghost.CutOpacity, SectionHighlightOpacity * highlight)
            : Mathf.Max(ghost.GlassOpacity, highlight);
    }

    // Up to `budget` queued selection boxes as the part's states have them now. No allocation.
    private void SwitchSectionBoxes(int budget)
    {
        int count = Mathf.Min(budget, sectionBoxQueue.Count);
        if (count <= 0)
            return;
        for (int i = 0; i < count; i++)
        {
            Part part = sectionBoxQueue[i];
            part.SectionBoxQueued = false;
            if (part.SelectionCollider != null)
                part.SelectionCollider.enabled = part.Section != SectionCut.Hidden && IsPartBoxWanted(part);
        }
        sectionBoxQueue.RemoveRange(0, count);
    }

    // The part's own selection box as its other states have it: off while the isolation hides it, and for the inner
    // content while it is not drawn (UpdateInnerRendering, ApplyIsolation).
    private static bool IsPartBoxWanted(Part part)
    {
        if (part.IsolationHidden)
            return false;
        return !(part.IsInner && part.Assembly != null && part.Assembly.Inner) || part.Assembly.InnerShown;
    }

    // The isolation's change (ApplyIsolation) and the inner content's (UpdateInnerRendering) switch the parts' own boxes
    // by their rules; a part the cut hides keeps its box off.
    private void KeepSectionBoxesOff()
    {
        if (sectionHiddenCount == 0)
            return;
        foreach (Part part in parts)
            if (part.Section == SectionCut.Hidden && part.OwnsCollider && part.SelectionCollider != null)
                part.SelectionCollider.enabled = false;
    }

    // ---------------------------------------------------------------- the tables (once)

    // Every part's mesh box at its rest pose (its track's rest pose under its parent's rest matrix; the car's root never
    // moves), along the car's axes; the car's rest box is their union. Every part also gets glass records for all its
    // renderers (the shell's own, new ones for the rest), their slot arrays and property blocks made here, so cutting
    // never allocates.
    private void EnsureSectionTables()
    {
        if (sectionReady)
            return;
        sectionReady = true;
        sectionAxes[0] = carForward;
        sectionAxes[1] = carRight;
        sectionAxes[2] = Vector3.up;
        int count = parts.Count;
        sectionAway.Capacity = Mathf.Max(sectionAway.Capacity, count);
        sectionBoxQueue.Capacity = Mathf.Max(sectionBoxQueue.Capacity, count);
        sectionRestMin = new float[3][];
        sectionRestMax = new float[3][];
        sectionSortedMin = new float[3][];
        sectionSortedMax = new float[3][];
        sectionByMin = new int[3][];
        sectionByMax = new int[3][];
        for (int a = 0; a < 3; a++)
        {
            sectionRestMin[a] = new float[count];
            sectionRestMax[a] = new float[count];
        }
        for (int i = 0; i < count; i++)
        {
            Part part = parts[i];
            part.SectionIndex = i;
            part.Track = trackByTransform.TryGetValue(part.Target, out MotionTrack track) ? track : null;
            Matrix4x4 rest = track != null
                ? track.ParentWorldToLocal.inverse *
                  Matrix4x4.TRS(track.RestLocalPosition, track.RestLocalRotation, track.RestLocalScale)
                : part.Target.localToWorldMatrix;
            // Metres first; the shares follow once the car's box is known.
            for (int a = 0; a < 3; a++)
            {
                ProjectSectionBox(rest, part.LocalBounds, sectionAxes[a], out float min, out float max);
                sectionRestMin[a][i] = min;
                sectionRestMax[a][i] = max;
            }
            BuildSectionGhosts(part);
        }
        for (int a = 0; a < 3; a++)
        {
            float low = float.PositiveInfinity, high = float.NegativeInfinity;
            for (int i = 0; i < count; i++)
            {
                low = Mathf.Min(low, sectionRestMin[a][i]);
                high = Mathf.Max(high, sectionRestMax[a][i]);
            }
            sectionOrigin[a] = low;
            sectionLength[a] = Mathf.Max(0.01f, high - low);
            for (int i = 0; i < count; i++)
            {
                sectionRestMin[a][i] = (sectionRestMin[a][i] - low) / sectionLength[a];
                sectionRestMax[a][i] = (sectionRestMax[a][i] - low) / sectionLength[a];
            }
            sectionSortedMin[a] = (float[])sectionRestMin[a].Clone();
            sectionSortedMax[a] = (float[])sectionRestMax[a].Clone();
            sectionByMin[a] = NewSectionOrder(count);
            sectionByMax[a] = NewSectionOrder(count);
            Array.Sort(sectionSortedMin[a], sectionByMin[a]);
            Array.Sort(sectionSortedMax[a], sectionByMax[a]);
        }
    }

    private static int[] NewSectionOrder(int count)
    {
        int[] order = new int[count];
        for (int i = 0; i < count; i++)
            order[i] = i;
        return order;
    }

    private void BuildSectionGhosts(Part part)
    {
        part.Ghosts = new GhostRenderer[part.Renderers.Length];
        for (int r = 0; r < part.Renderers.Length; r++)
        {
            Renderer renderer = part.Renderers[r];
            if (renderer == null)
                continue;
            if (!ghostByRenderer.TryGetValue(renderer, out GhostRenderer ghost))
            {
                // Not the shell's: glass only while cut, at the cut's opacity (no own limit).
                ghost = new GhostRenderer { Renderer = renderer, Part = part };
                ghostRenderers.Add(ghost);
                ghostByRenderer.Add(renderer, ghost);
            }
            part.Ghosts[r] = ghost;
            renderer.GetSharedMaterials(materialScratch);
            int slots = materialScratch.Count;
            materialScratch.Clear();
            if (ghost.Original != null && ghost.Original.Length == slots)
                continue;
            ghost.Original = new Material[slots];
            ghost.SolidPhase = new Material[slots];
            ghost.GlassPhase = new Material[slots];
            ghost.Blocks = new MaterialPropertyBlock[slots];
            for (int s = 0; s < slots; s++)
                ghost.Blocks[s] = new MaterialPropertyBlock();
        }
    }

    // ---------------------------------------------------------------- the sheet

    private void EnsureSectionPlane()
    {
        if (sectionPlane != null)
            return;
        if (sectionGridTexture == null)
            sectionGridTexture = BuildSectionGrid();
        if (sectionPlaneMaterial == null)
        {
            // The glass shader's solid stand-in alone (_Fade 0) draws the grid texture in the tint, lit as the shell's
            // stand-in is; two-sided, no depth written, after the solid parts and before the glass, so a cut part's
            // glass lies over the sheet where it reaches toward the eye.
            sectionPlaneMaterial = new Material(ghostShader) { name = SectionPlaneName };
            sectionPlaneMaterial.SetColor(GhostApproxColorId, SectionPlaneTint);
            sectionPlaneMaterial.SetTexture(GhostApproxMapId, sectionGridTexture);
            sectionPlaneMaterial.SetFloat(GhostApproxSmoothnessId, 0f);
            sectionPlaneMaterial.SetFloat(GhostApproxMetallicId, 0f);
            sectionPlaneMaterial.SetFloat(GhostApproxClearCoatId, 0f);
            sectionPlaneMaterial.SetFloat(GhostFadeId, 0f);
            sectionPlaneMaterial.SetFloat(GhostGlassOpacityId, 1f);
            sectionPlaneMaterial.SetFloat(GhostHighlightId, 0f);
            sectionPlaneMaterial.SetFloat(GhostZWriteId, 0f);
            sectionPlaneMaterial.SetFloat(GhostCullId, (float)CullMode.Off);
            sectionPlaneMaterial.renderQueue = (int)RenderQueue.Transparent - 1;
        }
        if (sectionPlaneMesh == null)
            BuildSectionPlaneMesh();
        sectionPlane = new GameObject(SectionPlaneName);
        sectionPlane.SetActive(false);
        sectionPlane.layer = carRoot.gameObject.layer;
        sectionPlane.transform.SetParent(carRoot, false);
        sectionPlane.AddComponent<MeshFilter>().sharedMesh = sectionPlaneMesh;
        MeshRenderer renderer = sectionPlane.AddComponent<MeshRenderer>();
        renderer.sharedMaterial = sectionPlaneMaterial;
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        renderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
        renderer.lightProbeUsage = LightProbeUsage.Off;
    }

    // The sheet's mesh with room for the longest ruler any axis needs (every edge of the sheet, a tick per step), its
    // index list made once: the grid (vertices 0-3), the frame as a ring from the inner corners (4-7) to the outer ones
    // (8-11), then the ticks, two triangles each.
    private void BuildSectionPlaneMesh()
    {
        int ticks = 0;
        for (int a = 0; a < 3; a++)
        {
            GetSectionPlaneAxes(a, out int u, out int v);
            float span = sectionLength[u] + sectionLength[v] + 4f * SectionPlaneMargin;
            ticks = Mathf.Max(ticks, 2 * (Mathf.CeilToInt(span / SectionTickStep) + 2));
        }
        sectionTickCapacity = ticks;
        int vertexCount = SectionPlaneFixedVertices + 4 * ticks;
        sectionPlaneVertices = new Vector3[vertexCount];
        sectionPlaneNormals = new Vector3[vertexCount];
        sectionPlaneUvs = new Vector2[vertexCount];
        sectionPlaneIndices = new int[SectionPlaneFixedIndices + 6 * ticks];
        int[] fixedIndices =
        {
            0, 1, 2, 0, 2, 3,
            4, 8, 9, 4, 9, 5, 5, 9, 10, 5, 10, 6, 6, 10, 11, 6, 11, 7, 7, 11, 8, 7, 8, 4
        };
        Array.Copy(fixedIndices, sectionPlaneIndices, SectionPlaneFixedIndices);
        for (int t = 0; t < ticks; t++)
        {
            int first = SectionPlaneFixedVertices + 4 * t, at = SectionPlaneFixedIndices + 6 * t;
            sectionPlaneIndices[at] = first;
            sectionPlaneIndices[at + 1] = first + 1;
            sectionPlaneIndices[at + 2] = first + 2;
            sectionPlaneIndices[at + 3] = first;
            sectionPlaneIndices[at + 4] = first + 2;
            sectionPlaneIndices[at + 5] = first + 3;
        }
        sectionPlaneMesh = new Mesh { name = SectionPlaneName };
        sectionPlaneMesh.MarkDynamic();
        sectionPlaneMesh.SetVertices(sectionPlaneVertices);
        sectionPlaneMesh.SetNormals(sectionPlaneNormals);
        sectionPlaneMesh.SetUVs(0, sectionPlaneUvs);
        sectionPlaneMesh.SetIndices(sectionPlaneIndices, 0, SectionPlaneFixedIndices, MeshTopology.Triangles, 0);
    }

    // The car axes that span the sheet across axis a (length: width and height; width: length and height; height:
    // length and width).
    private static void GetSectionPlaneAxes(int a, out int u, out int v)
    {
        u = a == 0 ? 1 : 0;
        v = a == 2 ? 1 : 2;
    }

    // The sheet for the current axis and position, in the car root's space (so any scale or turn of the root holds):
    // the grid over the car's box on the plane, past it by SectionPlaneMargin (not below the floor), its frame round it
    // and the ruler inside the frame. No allocation.
    private void PlaceSectionPlane()
    {
        if (sectionPlaneMesh == null)
            return;
        int a = (int)sectionAxis;
        GetSectionPlaneAxes(a, out int u, out int v);
        float along = sectionOrigin[a] + sectionPosition * sectionLength[a];
        float u0 = sectionOrigin[u] - SectionPlaneMargin, u1 = sectionOrigin[u] + sectionLength[u] + SectionPlaneMargin;
        float v0 = sectionOrigin[v] - SectionPlaneMargin, v1 = sectionOrigin[v] + sectionLength[v] + SectionPlaneMargin;
        if (v == 2)
            v0 = Mathf.Max(v0, GetFloorTop() + 0.004f);
        float uCenter = sectionOrigin[u] + 0.5f * sectionLength[u];
        float vCenter = sectionOrigin[v] + 0.5f * sectionLength[v];
        Matrix4x4 toLocal = carRoot.worldToLocalMatrix;
        // A normal goes to the root's space by the transpose of its matrix (the renderer takes it back by the inverse).
        Vector3 normal = carRoot.localToWorldMatrix.transpose.MultiplyVector(sectionAxes[a]).normalized;
        for (int corner = 0; corner < 4; corner++)
        {
            bool high = corner == 1 || corner == 2, top = corner >= 2;
            float cu = high ? u1 : u0, cv = top ? v1 : v0;
            float iu = high ? u1 - SectionFrameWidth : u0 + SectionFrameWidth;
            float iv = top ? v1 - SectionFrameWidth : v0 + SectionFrameWidth;
            Vector3 inner = toLocal.MultiplyPoint3x4(SectionPoint(a, along, u, iu, v, iv));
            sectionPlaneVertices[corner] = inner;
            sectionPlaneVertices[corner + 4] = inner;
            sectionPlaneVertices[corner + 8] = toLocal.MultiplyPoint3x4(SectionPoint(a, along, u, cu, v, cv));
            // Major lines on the car's centre lines; the frame takes the grid's brightest texel (a major node).
            sectionPlaneUvs[corner] = new Vector2((iu - uCenter) / SectionGridCell, (iv - vCenter) / SectionGridCell);
            sectionPlaneUvs[corner + 4] = Vector2.zero;
            sectionPlaneUvs[corner + 8] = Vector2.zero;
        }
        // The ruler: along the bottom and top edges, then the near and far ends, each pointing into the sheet.
        float iu0 = u0 + SectionFrameWidth, iu1 = u1 - SectionFrameWidth;
        float iv0 = v0 + SectionFrameWidth, iv1 = v1 - SectionFrameWidth;
        int ticks = AddSectionTicks(0, a, along, toLocal, u, iu0, iu1, uCenter, v, iv0, 1f);
        ticks = AddSectionTicks(ticks, a, along, toLocal, u, iu0, iu1, uCenter, v, iv1, -1f);
        ticks = AddSectionTicks(ticks, a, along, toLocal, v, iv0, iv1, vCenter, u, iu0, 1f);
        ticks = AddSectionTicks(ticks, a, along, toLocal, v, iv0, iv1, vCenter, u, iu1, -1f);
        // The room left over sits on a corner, out of the index range.
        for (int i = SectionPlaneFixedVertices + 4 * ticks; i < sectionPlaneVertices.Length; i++)
        {
            sectionPlaneVertices[i] = sectionPlaneVertices[8];
            sectionPlaneUvs[i] = Vector2.zero;
        }
        for (int i = 0; i < sectionPlaneNormals.Length; i++)
            sectionPlaneNormals[i] = normal;
        sectionPlaneMesh.SetVertices(sectionPlaneVertices);
        sectionPlaneMesh.SetNormals(sectionPlaneNormals);
        sectionPlaneMesh.SetUVs(0, sectionPlaneUvs);
        sectionPlaneMesh.SetIndices(sectionPlaneIndices, 0, SectionPlaneFixedIndices + 6 * ticks,
            MeshTopology.Triangles, 0, false);
        sectionPlaneMesh.RecalculateBounds();
    }

    // The ticks along one inner edge of the frame: on the car axis `run` from `from` to `to` (metres), one every
    // SectionTickStep from `center` (a long, wide one on every major line), standing on the edge at `at` on the axis
    // `edge` and reaching into the sheet (`inward` +1 or -1). Returns the ticks written so far.
    private int AddSectionTicks(int count, int a, float along, Matrix4x4 toLocal, int run, float from, float to,
        float center, int edge, float at, float inward)
    {
        int first = Mathf.CeilToInt((from + SectionMajorTickLength - center) / SectionTickStep);
        int last = Mathf.FloorToInt((to - SectionMajorTickLength - center) / SectionTickStep);
        for (int k = first; k <= last && count < sectionTickCapacity; k++, count++)
        {
            bool major = k % SectionTicksPerCell == 0;
            float t = center + k * SectionTickStep;
            float half = 0.5f * (major ? SectionMajorTickWidth : SectionTickWidth);
            float reach = at + inward * (major ? SectionMajorTickLength : SectionTickLength);
            int i = SectionPlaneFixedVertices + 4 * count;
            sectionPlaneVertices[i] = toLocal.MultiplyPoint3x4(SectionPoint(a, along, run, t - half, edge, at));
            sectionPlaneVertices[i + 1] = toLocal.MultiplyPoint3x4(SectionPoint(a, along, run, t + half, edge, at));
            sectionPlaneVertices[i + 2] = toLocal.MultiplyPoint3x4(SectionPoint(a, along, run, t + half, edge, reach));
            sectionPlaneVertices[i + 3] = toLocal.MultiplyPoint3x4(SectionPoint(a, along, run, t - half, edge, reach));
            // The grid's brightest texel (a major node), as the frame.
            for (int j = 0; j < 4; j++)
                sectionPlaneUvs[i + j] = Vector2.zero;
        }
        return count;
    }

    // A world point from its coordinates along the car's axes (they are orthonormal).
    private Vector3 SectionPoint(int a, float along, int u, float cu, int v, float cv)
    {
        return sectionAxes[a] * along + sectionAxes[u] * cu + sectionAxes[v] * cv;
    }

    // One tile of the grid (one major cell): an almost clear film, the major lines on the tile's edges (4 texels wide,
    // across the seam) and a bright cross where they meet. Alpha carries the line, colour its brightness; mipmapped and
    // anisotropic, so the lines fade evenly with distance instead of shimmering.
    private static Texture2D BuildSectionGrid()
    {
        const int size = SectionGridTexels;
        var pixels = new Color32[size * size];
        for (int y = 0; y < size; y++)
        {
            float fromY = GetSectionGridDistance(y);
            for (int x = 0; x < size; x++)
            {
                float fromX = GetSectionGridDistance(x);
                bool lineX = fromX <= 2f, lineY = fromY <= 2f;
                bool cross = (lineX && fromY <= SectionGridCrossTexels) || (lineY && fromX <= SectionGridCrossTexels);
                pixels[y * size + x] = lineX && lineY ? new Color32(255, 255, 255, 255)
                    : cross ? new Color32(255, 255, 255, 210)
                    : lineX || lineY ? new Color32(220, 220, 220, 70)
                    : new Color32(140, 140, 140, 3);
            }
        }
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, true, true)
        {
            name = SectionPlaneName + " Grid",
            wrapMode = TextureWrapMode.Repeat,
            filterMode = FilterMode.Trilinear,
            anisoLevel = 8
        };
        texture.SetPixels32(pixels);
        texture.Apply(true, true);
        return texture;
    }

    // A texel's distance (texels, from its centre) to the tile's nearest edge, where the major line runs across the
    // seam.
    private static float GetSectionGridDistance(int texel)
    {
        float center = texel + 0.5f;
        return Mathf.Min(center, SectionGridTexels - center);
    }

    private void DestroySectionObjects()
    {
        if (sectionPlane != null)
            Destroy(sectionPlane);
        sectionPlane = null;
        if (sectionPlaneMesh != null)
            Destroy(sectionPlaneMesh);
        sectionPlaneMesh = null;
        if (sectionPlaneMaterial != null)
            Destroy(sectionPlaneMaterial);
        sectionPlaneMaterial = null;
        if (sectionGridTexture != null)
            Destroy(sectionGridTexture);
        sectionGridTexture = null;
    }
}
