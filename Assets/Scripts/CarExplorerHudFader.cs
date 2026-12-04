using UnityEngine;

/// <summary>
/// Fades one CanvasGroup of the HUD in and out over CarExplorerHudStyle.FadeSeconds. A group that has faded out is
/// deactivated; showing it activates it at alpha 0 first. Raycasts are blocked only while visible and Interactive.
/// </summary>
public sealed class CarExplorerHudFader
{
    public readonly CanvasGroup Group;
    public readonly bool Interactive;

    /// <summary>The alpha the group heads for: 1 shown, 0 hidden.</summary>
    public float Target { get; private set; } = 1f;

    public CarExplorerHudFader(CanvasGroup group, bool interactive)
    {
        Group = group;
        Interactive = interactive;
    }

    public void Show(bool visible)
    {
        float target = visible ? 1f : 0f;
        if (Mathf.Approximately(Target, target) && Group.gameObject.activeSelf == visible) return;
        Target = target;
        Group.blocksRaycasts = visible && Interactive;
        Group.interactable = visible;
        if (visible && !Group.gameObject.activeSelf)
        {
            Group.alpha = 0f;
            Group.gameObject.SetActive(true);
        }
    }

    public void Step(float deltaTime)
    {
        if (Mathf.Approximately(Group.alpha, Target))
        {
            if (Target <= 0f && Group.gameObject.activeSelf) Group.gameObject.SetActive(false);
            return;
        }
        Group.alpha = Mathf.MoveTowards(Group.alpha, Target, deltaTime / CarExplorerHudStyle.FadeSeconds);
    }
}
