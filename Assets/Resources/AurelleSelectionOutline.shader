// The Car Explorer's selection outline (CarExplorerSelectionShowcase): an inverted hull. The selected renderer's mesh
// (a copy with its normals averaged by position, so hard edges open no gaps) is pushed out on screen along those
// normals, so the line has the same width wherever the part stands: _OutlinePixels pixels at 1080 lines on a flat
// screen, an angle in XR (_OutlineAngle, radians; it wins when above 0). Loaded with
// Resources.Load("AurelleSelectionOutline"), so it is in every build.
//
// Three material set-ups use this shader (render state from the material, see CarExplorerSelectionShowcase):
//   mask: no push, no colour, Cull Off, ZTest Always, Pass Replace: it sets the set's stencil bit wherever any of its
//         renderers covers the screen, occluded or not, so the bits hold the union silhouette of the whole node
//         (desktop only);
//   hull: Cull Front, pushed out and a hair away from the eye, drawn only where the set's bit (and, for the hover, the
//         selection's) is clear, and it sets the bit as it draws, so the union gets one line round its silhouette,
//         each pixel of the line is drawn once (no doubled blending where hulls overlap) and the line never covers the
//         selection itself;
//   core: a narrower, brighter hull drawn before the hull (desktop only); the hull then fills the rest of the line.
// Stencil bits: URP 17.3 uses bits 2-3 for stencil LOD cross-fade (off in this project), 4-6 for the deferred
// renderer's lights and material types (this project renders Forward+ on the desktop and Forward on Android) and
// reserves bit 7; bit 0 is written only by the XR motion-vector pass, into its own target. The outline uses the user
// bits 0 and 1 (CarExplorerSelectionShowcase: OutlineSelectionBit, OutlineHoverBit), read and written through masks.
// Depth: tested, never written, after the opaque and alpha-tested geometry (queues AlphaTest+20 mask, +30 core, +35
// hull, +40 hover hull, so the order is explicit inside URP's opaque pass), so the line hides behind whatever stands
// in front of the part and adds nothing to the depth that later passes read. On Quest only the hull is drawn: its back
// faces sit behind the part's own front faces, which the depth test keeps clear.
Shader "Aurelle/Selection Outline"
{
    Properties
    {
        _OutlineColor ("Colour", Color) = (0.165, 0.639, 0.878, 1)
        _OutlinePixels ("Width (pixels at 1080 lines)", Float) = 2.5
        _OutlineAngle ("Width (radians, XR; 0 uses the pixels)", Float) = 0
        _OutlinePush ("Push out (0 mask, 1 hull)", Float) = 1
        _OutlineDepthPush ("Depth push (metres away from the eye)", Float) = 0.001
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull", Float) = 1
        [Enum(UnityEngine.Rendering.CompareFunction)] _ZTest ("Depth Test", Float) = 4
        [Enum(UnityEngine.Rendering.BlendMode)] _SrcBlend ("Source Blend", Float) = 5
        [Enum(UnityEngine.Rendering.BlendMode)] _DstBlend ("Destination Blend", Float) = 10
        _ColorMask ("Colour Mask", Float) = 15
        _StencilRef ("Stencil Reference", Float) = 2
        _StencilReadMask ("Stencil Read Mask", Float) = 2
        _StencilWriteMask ("Stencil Write Mask", Float) = 2
        [Enum(UnityEngine.Rendering.CompareFunction)] _StencilComp ("Stencil Compare", Float) = 6
        [Enum(UnityEngine.Rendering.StencilOp)] _StencilPass ("Stencil Pass", Float) = 2
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "Queue" = "AlphaTest+35"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector" = "True"
        }

        Pass
        {
            Name "SelectionOutline"
            Tags { "LightMode" = "SRPDefaultUnlit" }

            Cull [_Cull]
            ZWrite Off
            ZTest [_ZTest]
            Blend [_SrcBlend] [_DstBlend]
            ColorMask [_ColorMask]
            Stencil
            {
                Ref [_StencilRef]
                ReadMask [_StencilReadMask]
                WriteMask [_StencilWriteMask]
                Comp [_StencilComp]
                Pass [_StencilPass]
            }

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex OutlineVertex
            #pragma fragment OutlineFragment

            // Single-pass instanced (D3D11, Metal) and multiview (Vulkan / Quest) stereo, as the URP shaders.
            #pragma multi_compile_instancing
            #pragma multi_compile _ STEREO_INSTANCING_ON STEREO_MULTIVIEW_ON

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _OutlineColor;
                float _OutlinePixels;
                float _OutlineAngle;
                float _OutlinePush;
                float _OutlineDepthPush;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings OutlineVertex(Attributes input)
            {
                Varyings output = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

                float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
                // Along the eye's ray the point stays where it is on screen; only its depth changes (the hull a hair
                // behind the part's own surface).
                float3 fromEye = positionWS - GetCameraPositionWS();
                positionWS += fromEye * (_OutlineDepthPush * rsqrt(max(dot(fromEye, fromEye), 1e-8)));
                float4 positionCS = TransformWorldToHClip(positionWS);

                // The normal's direction on screen at this point (the derivative of x/w and y/w along it), in pixels:
                // clip x and y have different pixel sizes.
                float3 normalWS = TransformObjectToWorldNormal(input.normalOS);
                float4 normalCS = mul(GetWorldToHClipMatrix(), float4(normalWS, 0.0));
                float w = abs(positionCS.w) > 1e-6 ? positionCS.w : 1e-6;
                float2 screenNormal = normalCS.xy - positionCS.xy * (normalCS.w / w);
                float2 halfSize = max(_ScreenParams.xy * 0.5, float2(1.0, 1.0));
                float2 normalPixels = screenNormal * halfSize;
                float lengthPixels = length(normalPixels);
                float2 direction = lengthPixels > 1e-6 ? normalPixels / lengthPixels : float2(0.0, 0.0);

                // Pixels: _OutlinePixels at 1080 lines, scaled with the target's height. XR: an angle, in pixels of
                // this eye's projection (a small angle a covers a * P11 of the half height).
                float widthPixels = _OutlineAngle > 0.0
                    ? _OutlineAngle * abs(UNITY_MATRIX_P._m11) * halfSize.y
                    : _OutlinePixels * _ScreenParams.y / 1080.0;
                positionCS.xy += direction * (widthPixels * _OutlinePush) / halfSize * positionCS.w;

                output.positionCS = positionCS;
                return output;
            }

            half4 OutlineFragment(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                return _OutlineColor;
            }
            ENDHLSL
        }
    }

    Fallback Off
}
