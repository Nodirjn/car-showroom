using System.Collections.Generic;
using UnityEngine;

// Moving parts by hand on the desktop. Walking (not inspecting), a press on a part that is held for DragHoldSeconds or
// moved (HandleDesktopPointer) picks up a unit: the selection when the pressed part lies in it, else what a click on the
// part would select (GetClickSelection), which becomes the selection; a unit of more than DragGroupMaxParts parts gives
// way to the pressed part alone. Only parts that move with the explorer (a track; never the car's root, which carries
// the whole car), drawn, solid (not the X-ray glass) and not hidden by the isolation or the cut come along; of those,
// only the top ones are moved (the rest hang under them). The grab point stays under the pointer (the crosshair while
// the cursor is locked, so turning and walking carry the unit) on a plane facing the camera at the press's depth; the
// wheel pushes it away or pulls it nearer (DragScrollRate per step, DragMinDepth to DragMaxDepth); the parts keep
// their turn and never go below the floor. Let go of near its slot (IsNearSlot, the eye as the hand) the unit glides
// home; elsewhere it stays there, every moved part left where it was released with a ghost in its slot, exactly as an
// XR grab leaves it (CarExplorerManipulation: Return parts, Reset pose, Back and every move bring it home exactly).
// Esc puts it back at once (it glides home). A command's move, a scrub or the isolation ends the drag
// (ReleaseGrabbedParts). Nothing is allocated per frame: the lists keep their capacity.
public sealed partial class CarExplorerController
{
    private const float DragStartPixels = 6f;
    private const float DragStartLookPixels = 14f;
    private const float DragHoldSeconds = 0.35f;
    // Walking, a press on empty space clears the selection on release unless the pointer travelled this far.
    private const float WalkClickSlop = 24f;
    private const float DragMinDepth = 0.3f;
    private const float DragMaxDepth = 15f;
    private const float DragScrollRate = 0.12f;
    private const float DragScrollClamp = 3f;
    private const int DragGroupMaxParts = 400;

    private bool desktopDragging;
    // The drag was started by the tools calls: the mouse (up in a batch run) does not end it.
    private bool dragByTools;
    private readonly List<Part> dragParts = new List<Part>(16);
    private readonly List<Vector3> dragOffsets = new List<Vector3>(16);
    private readonly List<Quaternion> dragRotations = new List<Quaternion>(16);
    private readonly HashSet<Part> dragCandidates = new HashSet<Part>();
    // The moved part the release is judged by (the one holding the pressed part), the grab point's depth along the
    // camera's forward, how far the unit reaches below the grab point, and where the grab point is.
    private Part dragPrimary;
    private float dragDepth;
    private float dragLowest;
    private Vector3 dragGrab;

    /// <summary>For tools: a desktop drag is under way, and how many parts it moves.</summary>
    public bool IsDraggingParts => desktopDragging;
    public int DraggedPartCount => desktopDragging ? dragParts.Count : 0;

    /// <summary>
    /// For tools and checks: what a press on the part the ray picks and a hold would do (the drag starts at the point
    /// where the ray meets the part). True when a drag started.
    /// </summary>
    public bool BeginDragForTools(Ray ray)
    {
        if (desktopDragging || !PickPart(ray, float.PositiveInfinity, out Part part, out Vector3 point) || part == null)
            return false;
        dragByTools = BeginDesktopDrag(part, point);
        return dragByTools;
    }

    /// <summary>For tools and checks: the pointer's ray and wheel during the drag (as one frame of the mouse).</summary>
    public void DragForTools(Ray ray, float scroll) => UpdateDesktopDrag(ray, scroll);

    /// <summary>For tools and checks: the release (putBack: Esc, the unit glides home).</summary>
    public void EndDragForTools(bool putBack) => EndDesktopDrag(putBack);

    private bool CanDragPart(Part part)
    {
        return part != null && part.Target != null && part.Target != carRoot && part.Leaf != null &&
               trackByTransform.ContainsKey(part.Target) && !part.IsolationHidden &&
               part.Section != SectionCut.Hidden && IsPartVisible(part) && !IsGhosted(part) &&
               !(part.GrabInteractable != null && part.GrabInteractable.isSelected);
    }

    private bool BeginDesktopDrag(Part pressed, Vector3 point)
    {
        if (desktopDragging || !initialized || !isActiveAndEnabled || viewCamera == null || pressed == null ||
            pressed.Leaf == null || transitionT < 1f || scrubbing || adjusting || !CanDragPart(pressed))
            return false;
        Node unit = selected != null && Contains(selected, pressed) ? selected : GetClickSelection(pressed);
        GatherDragGroup(unit, pressed);
        if (dragParts.Count == 0)
            return false;
        SelectNode(unit, pressed);
        // SelectNode may stop the assembly sequence or end something that moves: the parts must stand still.
        if (transitionT < 1f || scrubbing || adjusting)
        {
            dragParts.Clear();
            return false;
        }

        dragPrimary = dragParts[0];
        dragLowest = 0f;
        bool lowestFound = false;
        foreach (Part part in dragParts)
        {
            Transform target = part.Target;
            if (pressed.Target == target || pressed.Target.IsChildOf(target))
                dragPrimary = part;
            OnSectionGrab(part, true);
            // As an XR grab: the pose of the current state is the slot, unless the part is still gliding back or was
            // left out earlier (its slot stays its home, with its ghost).
            bool wasReturning = returningParts.Remove(part);
            if (!wasReturning && !part.Dropped)
            {
                part.HomeLocalPosition = target.localPosition;
                part.HomeLocalRotation = target.localRotation;
                part.HomeLocalScale = target.localScale;
            }
            dragOffsets.Add(target.position - point);
            dragRotations.Add(target.rotation);
            foreach (Renderer renderer in part.Renderers)
            {
                if (renderer == null || !renderer.enabled)
                    continue;
                float low = renderer.bounds.min.y - point.y;
                dragLowest = lowestFound ? Mathf.Min(dragLowest, low) : low;
                lowestFound = true;
            }
        }
        Transform eye = viewCamera.transform;
        dragDepth = Mathf.Clamp(Vector3.Dot(point - eye.position, eye.forward), DragMinDepth, DragMaxDepth);
        dragGrab = point;
        desktopDragging = true;
        NotifyChanged();
        return true;
    }

    // The unit's parts that can be dragged, top ones only (dragParts); the pressed part alone when the unit is too big.
    private void GatherDragGroup(Node unit, Part pressed)
    {
        dragParts.Clear();
        dragOffsets.Clear();
        dragRotations.Clear();
        dragCandidates.Clear();
        List<Part> source = unit != null ? unit.AllParts : null;
        if (source == null || source.Count > DragGroupMaxParts || !Contains(unit, pressed))
        {
            dragParts.Add(pressed);
            return;
        }
        foreach (Part part in source)
            if (CanDragPart(part))
                dragCandidates.Add(part);
        foreach (Part part in source)
        {
            if (!dragCandidates.Contains(part))
                continue;
            bool top = true;
            for (Transform above = part.Target.parent; above != null && above != carRoot; above = above.parent)
                if (partByTransform.TryGetValue(above, out Part holder) && dragCandidates.Contains(holder))
                {
                    top = false;
                    break;
                }
            if (top)
            {
                dragParts.Add(part);
                // A part listed twice moves once.
                dragCandidates.Remove(part);
            }
        }
        dragCandidates.Clear();
    }

    private void UpdateDesktopDrag(Ray ray, float scroll)
    {
        if (!desktopDragging || viewCamera == null)
            return;
        Transform eye = viewCamera.transform;
        Vector3 forward = eye.forward;
        if (scroll != 0f)
            dragDepth = Mathf.Clamp(
                dragDepth * Mathf.Exp(Mathf.Clamp(scroll, -DragScrollClamp, DragScrollClamp) * DragScrollRate),
                DragMinDepth, DragMaxDepth);
        float along = Vector3.Dot(ray.direction, forward);
        if (along > 0.05f)
        {
            float distance = (dragDepth - Vector3.Dot(ray.origin - eye.position, forward)) / along;
            dragGrab = ray.origin + ray.direction * Mathf.Max(0f, distance);
        }
        float floor = GetFloorTop() + FloorClearance;
        if (dragGrab.y + dragLowest < floor)
            dragGrab.y = floor - dragLowest;
        for (int i = 0; i < dragParts.Count; i++)
        {
            Transform target = dragParts[i].Target;
            if (target != null)
                target.SetPositionAndRotation(dragGrab + dragOffsets[i], dragRotations[i]);
        }
    }

    // The release: near the slot (or putBack, or when parts may not stay out now) the unit glides home; else every
    // moved part is left where it is, with its ghost.
    private void EndDesktopDrag(bool putBack)
    {
        if (!desktopDragging)
            return;
        desktopDragging = false;
        bool canStay = isActiveAndEnabled && transitionT >= 1f && !scrubbing && !adjusting;
        bool home = putBack || !canStay || dragPrimary == null || dragPrimary.Target == null ||
                    viewCamera == null || IsNearSlot(dragPrimary, dragPrimary.Target, viewCamera.transform.position);
        if (home)
            SendDragHome();
        else
        {
            foreach (Part part in dragParts)
                if (!part.Dropped)
                {
                    part.Dropped = true;
                    droppedParts.Add(part);
                }
            RefreshDisplaced();
            foreach (Part part in dragParts)
                ShowSlotGhost(part);
            // A dropped shell part (and one hung under it) is solid, not glass.
            SetGhostTargets();
        }
        foreach (Part part in dragParts)
            OnSectionGrab(part, false);
        ClearDragLists();
        NotifyChanged();
    }

    // A command ends the drag: with a move (forMove) the move brings the parts home on their residuals; else (the
    // isolation) they glide home.
    private void CancelDesktopDrag(bool forMove)
    {
        pointerPressPart = null;
        if (!desktopDragging)
            return;
        desktopDragging = false;
        if (!forMove)
            SendDragHome();
        foreach (Part part in dragParts)
            OnSectionGrab(part, false);
        ClearDragLists();
    }

    private void SendDragHome()
    {
        bool cleared = false;
        foreach (Part part in dragParts)
        {
            if (part.Dropped)
            {
                part.Dropped = false;
                droppedParts.Remove(part);
                if (part.SlotGhost != null)
                    part.SlotGhost.SetActive(false);
                cleared = true;
            }
            StartGlideHome(part, part.Target);
        }
        if (cleared)
        {
            RefreshDisplaced();
            SetGhostTargets();
        }
    }

    private void ClearDragLists()
    {
        dragByTools = false;
        dragParts.Clear();
        dragOffsets.Clear();
        dragRotations.Clear();
        dragPrimary = null;
    }
}
