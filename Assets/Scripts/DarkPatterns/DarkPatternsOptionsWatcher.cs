using UnityEngine;

/// <summary>
/// Sits on the Car Explorer's Options page: when the visitor opens the Options tab (its root becomes active after
/// another tab) the dark patterns debrief comes up. The page also goes off and on while the XR help covers it or the
/// panel folds or hides; coming back from those (the HUD's tab still Options) does not bring the debrief up again.
/// The first seconds after the scene loads are ignored (the panel builds its pages then).
/// </summary>
public sealed class DarkPatternsOptionsWatcher : MonoBehaviour
{
    private bool fromOtherTab = true;

    private void OnEnable()
    {
        bool chosen = fromOtherTab;
        fromOtherTab = false;
        if (!chosen || Time.timeSinceLevelLoad < 3f || DarkPatternsDebrief.Instance == null) return;
        DarkPatternsDebrief.Instance.Show("Options tab opened");
    }

    private void OnDisable()
    {
        CarExplorerHud hud = CarExplorerHud.Instance;
        fromOtherTab = hud == null || hud.ActiveTab != CarExplorerPanelTab.Options;
    }
}
