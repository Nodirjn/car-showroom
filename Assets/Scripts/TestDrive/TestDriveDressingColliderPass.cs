using UnityEngine;

/// <summary>Runs <see cref="TestDriveStreetDressing.PropColliders"/> two frames after the city is built (the city's
/// primitives drop their own colliders with Object.Destroy, which only takes effect after the first frame when the city
/// is built at scene load), then removes itself.</summary>
public sealed class TestDriveDressingColliderPass : MonoBehaviour
{
    private int start;

    private void Awake() => start = Time.frameCount;

    private void Update()
    {
        if (Time.frameCount < start + 2) return;
        try { TestDriveStreetDressing.PropColliders(); }
        catch (System.Exception e) { Debug.LogException(e); }
        Destroy(this);
    }
}
