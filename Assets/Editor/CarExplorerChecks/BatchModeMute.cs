using UnityEditor;
using UnityEngine;

/// <summary>
/// Keeps batch-mode tool runs silent: the check and shot tools enter Play Mode (the showroom, a test drive with
/// engine and wind sound), and batch mode would otherwise play that audio through the machine's speakers.
/// Has no effect in the interactive editor.
/// </summary>
[InitializeOnLoad]
internal static class BatchModeMute
{
    static BatchModeMute()
    {
        if (!Application.isBatchMode)
            return;
        EditorUtility.audioMasterMute = true;
        EditorApplication.playModeStateChanged -= OnPlayModeChanged;
        EditorApplication.playModeStateChanged += OnPlayModeChanged;
    }

    private static void OnPlayModeChanged(PlayModeStateChange change)
    {
        if (change != PlayModeStateChange.EnteredPlayMode)
            return;
        EditorUtility.audioMasterMute = true;
        AudioListener.volume = 0f;
    }
}
