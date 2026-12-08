using UnityEditor;
using UnityEditor.Android;
using UnityEditor.Build;
using UnityEngine;

/// <summary>
/// Sets the application icon (Assets/Branding/AppIcon.png) as the default icon and as the Android adaptive icon,
/// so the Quest library shows it. The Quest APK build calls Apply; it can also be run from the menu.
/// Batch: Unity -batchmode -projectPath &lt;project&gt; -executeMethod AurelleAppIcon.ApplyBatch
/// </summary>
public static class AurelleAppIcon
{
    public const string IconPath = "Assets/Branding/AppIcon.png";

    [MenuItem("Aurelle/Build/Apply App Icon")]
    public static void ApplyMenu()
    {
        Debug.Log(Apply() ? "App icon applied from " + IconPath : "App icon not found at " + IconPath);
    }

    public static void ApplyBatch()
    {
        bool ok = Apply();
        AssetDatabase.SaveAssets();
        EditorApplication.Exit(ok ? 0 : 1);
    }

    public static bool Apply()
    {
        var importer = AssetImporter.GetAtPath(IconPath) as TextureImporter;
        if (importer == null)
            return false;
        bool changed = false;
        if (importer.textureType != TextureImporterType.Default) { importer.textureType = TextureImporterType.Default; changed = true; }
        if (importer.mipmapEnabled) { importer.mipmapEnabled = false; changed = true; }
        if (importer.textureCompression != TextureImporterCompression.Uncompressed) { importer.textureCompression = TextureImporterCompression.Uncompressed; changed = true; }
        if (importer.npotScale != TextureImporterNPOTScale.None) { importer.npotScale = TextureImporterNPOTScale.None; changed = true; }
        if (changed)
            importer.SaveAndReimport();

        var icon = AssetDatabase.LoadAssetAtPath<Texture2D>(IconPath);
        if (icon == null)
            return false;

        PlayerSettings.SetIcons(NamedBuildTarget.Unknown, new[] { icon }, IconKind.Any);

        SetAndroid(AndroidPlatformIconKind.Adaptive, icon);
        return true;
    }

    private static void SetAndroid(PlatformIconKind kind, Texture2D icon)
    {
        PlatformIcon[] icons = PlayerSettings.GetPlatformIcons(NamedBuildTarget.Android, kind);
        if (icons == null || icons.Length == 0)
            return;
        foreach (PlatformIcon slot in icons)
        {
            // Adaptive icons have a background and a foreground layer: the picture fills both.
            for (int layer = 0; layer < slot.maxLayerCount; layer++)
                slot.SetTexture(icon, layer);
        }
        PlayerSettings.SetPlatformIcons(NamedBuildTarget.Android, kind, icons);
    }
}
