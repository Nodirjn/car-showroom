using UnityEngine;

/// <summary>
/// The showroom's slow motion at rest, so the first seconds in front of the hero car are not a still image: the studio
/// rig's two rim spots swing slowly round the car (<see cref="AurelleHeroLightSweep"/>), and the rear wall's three
/// backlit posters drift (<see cref="AurelleDisplayDrift"/>). Both run at every quality level. They are added at scene
/// load to one new object, "Aurelle Ambient Motion", where the scene has the studio rig ("Showroom Lighting"); nothing
/// in the scene is edited. The check and shot tools set <see cref="Paused"/> for repeatable images; paused, every
/// ambient effect stands at its authored state.
/// </summary>
public static class AurelleAmbientMotion
{
    /// <summary>
    /// True while the check and shot tools render: the ambient effects stand still at their authored state (the rims
    /// back on their authored transforms, the posters without their property blocks). Reset to false at every start
    /// of play.
    /// </summary>
    public static bool Paused;

    // Scene names (a contract with the render setup tool).
    internal const string LightingRootName = "Showroom Lighting";
    private const string HostName = "Aurelle Ambient Motion";

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        Paused = false;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Boot()
    {
        // Runs for whatever scene loads first; scenes without the studio rig get no ambient motion.
        if (GameObject.Find(LightingRootName) == null || Object.FindAnyObjectByType<AurelleHeroLightSweep>() != null)
            return;
        var host = new GameObject(HostName);
        host.AddComponent<AurelleHeroLightSweep>();
        host.AddComponent<AurelleDisplayDrift>();
    }
}
