using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;
using UnityEngine.Rendering.Universal;

/// <summary>
/// The desktop speed blur as a render graph pass (URP 17): the camera colour is copied once, then the radial blur
/// (Resources/TestDriveSpeedBlur.shader) is drawn from the copy back into the camera colour, before post-processing,
/// so bloom and tonemapping apply after it. It reads the camera depth (to keep the cabin sharp). Enqueued by
/// <see cref="TestDriveSpeedFx"/> from RenderPipelineManager.beginCameraRendering for the driving camera only and only
/// while the blur is on; never in XR.
/// </summary>
public sealed class TestDriveSpeedBlurPass : ScriptableRenderPass
{
    private sealed class PassData
    {
        public TextureHandle source;
        public Material material;
    }

    private static readonly int ParamsId = Shader.PropertyToID("_SpeedBlurParams");
    private static readonly Vector4 FullScreen = new Vector4(1f, 1f, 0f, 0f);
    private readonly Material material;

    /// <summary>The blur's x: strength, y: length, z: fringe; w (depth bound) is set per frame by the pass.</summary>
    public Vector4 Parameters;

    public TestDriveSpeedBlurPass(Material material)
    {
        this.material = material;
        renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing;
        requiresIntermediateTexture = true;
        ConfigureInput(ScriptableRenderPassInput.Depth);
        profilingSampler = new ProfilingSampler("Test Drive Speed Blur");
    }

    public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
    {
        if (material == null) return;
        UniversalResourceData resources = frameData.Get<UniversalResourceData>();
        if (resources.isActiveTargetBackBuffer) return;
        TextureHandle color = resources.activeColorTexture;
        if (!color.IsValid()) return;

        TextureDesc desc = renderGraph.GetTextureDesc(color);
        desc.name = "_TestDriveSpeedBlurSource";
        desc.clearBuffer = false;
        desc.msaaSamples = MSAASamples.None;
        TextureHandle copy = renderGraph.CreateTexture(desc);
        renderGraph.AddBlitPass(color, copy, Vector2.one, Vector2.zero, passName: "Test Drive Speed Blur Copy");

        TextureHandle depth = resources.cameraDepthTexture;
        Vector4 parameters = Parameters;
        parameters.w = depth.IsValid() ? 1f : 0f;
        material.SetVector(ParamsId, parameters);

        using (IRasterRenderGraphBuilder builder = renderGraph.AddRasterRenderPass("Test Drive Speed Blur", out PassData data, profilingSampler))
        {
            data.source = copy;
            data.material = material;
            builder.UseTexture(copy, AccessFlags.Read);
            if (depth.IsValid()) builder.UseTexture(depth, AccessFlags.Read);
            builder.SetRenderAttachment(color, 0, AccessFlags.Write);
            builder.SetRenderFunc((PassData pass, RasterGraphContext context) =>
                Blitter.BlitTexture(context.cmd, pass.source, FullScreen, pass.material, 0));
        }
    }
}
