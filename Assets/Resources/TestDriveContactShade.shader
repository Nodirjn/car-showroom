// Aurelle: 'Aurelle/Test Drive Contact Shade'. Soft contact shading laid on the ground (building feet, curbs, trees,
// parked and traffic cars): an unlit multiply decal. Vertex colour alpha is the darkness; the result multiplies the
// frame by lerp(1, _Tint, alpha), fading back to 1 with the fog. No lights, no shadows, no depth write, so it costs
// one cheap transparent draw per merged mesh on every platform. Single-pass instanced and multiview stereo.
Shader "Aurelle/Test Drive Contact Shade"
{
    Properties
    {
        _Tint("Shade Tint", Color) = (0.32, 0.33, 0.36, 1)
        _Strength("Strength", Range(0, 2)) = 1
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "Queue" = "Transparent-10"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector" = "True"
        }

        Pass
        {
            Name "ContactShade"
            Tags { "LightMode" = "UniversalForward" }
            Blend DstColor Zero
            ZWrite Off
            ZTest LEqual
            Cull Back
            Offset -1, -1

            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex ContactVertex
            #pragma fragment ContactFragment
            #pragma multi_compile_instancing
            #pragma multi_compile_fog
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
            half4 _Tint;
            half _Strength;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                half4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half2 shadeFog : TEXCOORD0; // x: darkness, y: fog factor
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings ContactVertex(Attributes input)
            {
                Varyings output = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                VertexPositionInputs v = GetVertexPositionInputs(input.positionOS.xyz);
                output.positionCS = v.positionCS;
                output.shadeFog = half2(saturate(input.color.a * _Strength), ComputeFogFactor(v.positionCS.z));
                return output;
            }

            half4 ContactFragment(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                half3 shade = lerp(half3(1.0, 1.0, 1.0), _Tint.rgb, input.shadeFog.x);
                // Fog: blend towards 1 (no change) instead of the fog colour, as a multiply decal must.
                shade = MixFogColor(shade, half3(1.0, 1.0, 1.0), input.shadeFog.y);
                return half4(shade, 1.0);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
