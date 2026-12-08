using System.Collections.Generic;
using UnityEngine;

// Where a callout's leader may end (ICarExplorerModel.TryGetVisibleAnchor): a point of a node's drawn surface that the
// eye sees. The node's heaviest drawn parts (by the mass estimate, by their boxes' volume until it is known; at most
// AnchorParts of them, none hidden by the isolation, the section or the low proxies, none turned to glass) are tried
// heaviest first, each at AnchorSamples points of its world box: the centre, the centres of its six faces drawn in to
// a third, then the centres of its eight eighths. A point counts when the line of sight to it meets the node first: the
// same walk along the ray as a selection (ProcessRay), so the exact meshes of the picking scene, the boxes of parts
// without one, the X-ray glass seen through, the explorer's own objects and the visitor's rig ignored, and anything
// else in front (the room, a UI) blocking it. The point is where the ray meets the node. A layout asks for a dozen
// nodes at most, so the rays stay within AnchorRays per node and the picking colliders are synced once per frame.
public sealed partial class CarExplorerController
{
    private const int AnchorParts = 4;
    private const int AnchorSamples = 15;
    private const int AnchorRays = 30;

    private readonly Part[] anchorParts = new Part[AnchorParts];
    private readonly float[] anchorWeights = new float[AnchorParts];
    private int anchorSyncFrame = -1;

    public bool TryGetVisibleAnchor(CarStructureNode info, Vector3 eye, int skip, out Vector3 point)
    {
        point = default;
        Node node = initialized ? NodeOf(info) : null;
        if (node == null || node.AllParts.Count == 0)
            return false;
        int candidates = GatherAnchorParts(node);
        if (candidates == 0)
            return false;
        SyncAnchorPicking();
        int rays = 0, seen = 0;
        for (int i = 0; i < candidates; i++)
        {
            Bounds box = GetWorldRendererBounds(anchorParts[i].Renderers);
            for (int sample = 0; sample < AnchorSamples && rays < AnchorRays; sample++, rays++)
            {
                if (!TrySeePart(eye, AnchorSample(box, sample), node, out Vector3 hit))
                    continue;
                if (seen++ < skip)
                    continue;
                point = hit;
                return true;
            }
        }
        return false;
    }

    // The node's heaviest drawn solid parts, heaviest first, into anchorParts; their number.
    private int GatherAnchorParts(Node node)
    {
        int count = 0;
        List<Part> under = node.AllParts;
        for (int i = 0; i < under.Count; i++)
        {
            Part part = under[i];
            if (part.Renderers == null || part.Renderers.Length == 0 || !IsPartVisible(part) || IsGhosted(part))
                continue;
            float weight;
            if (partMass != null && partMass.TryGetValue(part, out PartMassRecord record))
            {
                weight = record.Mass;
            }
            else
            {
                Vector3 size = GetWorldRendererBounds(part.Renderers).size;
                weight = size.x * size.y * size.z;
            }
            if (count == AnchorParts && weight <= anchorWeights[count - 1])
                continue;
            int at = count < AnchorParts ? count++ : count - 1;
            while (at > 0 && anchorWeights[at - 1] < weight)
            {
                anchorParts[at] = anchorParts[at - 1];
                anchorWeights[at] = anchorWeights[at - 1];
                at--;
            }
            anchorParts[at] = part;
            anchorWeights[at] = weight;
        }
        return count;
    }

    // Sample `index` of a box: its centre, its faces' centres drawn in to a third, its eighths' centres.
    private static Vector3 AnchorSample(Bounds box, int index)
    {
        Vector3 centre = box.center, extents = box.extents;
        if (index == 0)
            return centre;
        if (index <= 6)
        {
            int axis = (index - 1) >> 1;
            float sign = ((index - 1) & 1) == 0 ? 1f : -1f;
            centre[axis] += sign * extents[axis] * 0.66f;
            return centre;
        }
        int octant = index - 7;
        return centre + new Vector3((octant & 1) == 0 ? -0.5f * extents.x : 0.5f * extents.x,
            (octant & 2) == 0 ? -0.5f * extents.y : 0.5f * extents.y,
            (octant & 4) == 0 ? -0.5f * extents.z : 0.5f * extents.z);
    }

    // The picking scene's colliders follow the parts once per frame of anchor or pick requests.
    private void SyncAnchorPicking()
    {
        if (anchorSyncFrame == Time.frameCount)
            return;
        anchorSyncFrame = Time.frameCount;
        if (pickReady)
            SyncPickColliders();
        Physics.SyncTransforms();
    }

    // True when the line of sight from the eye through `target` first meets a drawn solid part under `node`: `hit` is
    // where.
    private bool TrySeePart(Vector3 eye, Vector3 target, Node node, out Vector3 hit)
    {
        hit = default;
        Vector3 direction = target - eye;
        float distance = direction.magnitude;
        if (distance < 1e-3f)
            return false;
        if (!TryFirstVisiblePart(new Ray(eye, direction / distance), out Part part, out hit))
            return false;
        for (Node at = part.Leaf; at != null; at = at.Parent)
            if (at == node)
                return true;
        return false;
    }

    // The first drawn solid part along the ray, as a selection would find it (ProcessRay), and where it is met; false
    // when something else blocks the ray first or nothing is met.
    private bool TryFirstVisiblePart(Ray ray, out Part found, out Vector3 point)
    {
        found = null;
        point = default;
        int count = CollectRayHits(ray);
        for (int i = 0; i < count; i++)
        {
            Collider hitCollider = rayEntries[i].Collider;
            if (hitCollider == null)
                continue;
            Part part;
            if (rayEntries[i].Precise)
            {
                part = partByPickCollider.TryGetValue(hitCollider, out Part exact) ? exact : null;
            }
            else
            {
                if (hitCollider.gameObject.layer == UiLayer)
                    return false;
                if (hitCollider.isTrigger)
                    continue;
                if (!partByCollider.TryGetValue(hitCollider, out part))
                    part = null;
                else if (part.PickCollider != null)
                    continue;
            }
            if (part != null)
            {
                if (!IsPartVisible(part) || IsGhosted(part))
                    continue;
                found = part;
                point = rayEntries[i].Point;
                return true;
            }
            if (!IsIgnoredByRay(hitCollider))
                return false;
        }
        return false;
    }

    // For the checks: the node of the first drawn solid part the eye sees along the ray, and where; null when none.
    private CarStructureNode PickVisibleNode(Vector3 origin, Vector3 direction, out Vector3 point)
    {
        point = default;
        if (!initialized || direction.sqrMagnitude < 1e-8f)
            return null;
        SyncAnchorPicking();
        return TryFirstVisiblePart(new Ray(origin, direction.normalized), out Part part, out point) &&
               part.Leaf != null
            ? part.Leaf.Info
            : null;
    }
}
