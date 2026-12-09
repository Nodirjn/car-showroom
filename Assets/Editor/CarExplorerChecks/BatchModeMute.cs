using UnityEditor;
using UnityEngine;

/// <summary>
/// Keeps batch-mode tool runs silent: the check and shot tools enter Play Mode (the showroom, a test drive with
/// engine and wind sound), and batch mode would otherwise play that audio through the machine's speakers.
/// Only the runtime listener volume is lowered: EditorUtility.audioMasterMute is a machine-wide editor preference,
/// so setting it here would also mute the interactive editor afterwards. Has no effect outside batch mode.
/// </summary>
[InitializeOnLoad]
internal static class BatchModeMute
{
    static BatchModeMute()
    {
        if (!Application.isBatchMode)
            return;
        EditorApplication.playModeStateChanged -= OnPlayModeChanged;
        EditorApplication.playModeStateChanged += OnPlayModeChanged;
    }

    private static void OnPlayModeChanged(PlayModeStateChange change)
    {
        if (change == PlayModeStateChange.EnteredPlayMode)
            AudioListener.volume = 0f;
    }
}
