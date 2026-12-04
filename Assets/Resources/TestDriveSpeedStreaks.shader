// Speed streaks for the test drive (TestDriveSpeedFx): about forty thin camera-facing quads in one mesh, one draw.
// Additive white-blue; each streak is brightest at its leading end and fades to nothing at its tail (uv.x 0 to 1),
// soft across its width (uv.y), with its own fade in the vertex colour's alpha. Depth tested against the scene (the
// car's pillars and roof hide them) without writing depth. Single-pass instanced and multiview for Quest.
Shader "Hidden/Aurelle/Test Drive Speed Streaks"
{
    Properties
    {
        _StreakColor ("Colour", Color) = (0.72, 0.86, 1, 1)
        _StreakIntensity ("Intensity", Float) = 0
    }

    SubShader
    {
        Tags { "Queue"="Transparent+20" "RenderType"="Transparent" "IgnoreProjector"="True" "RenderPipeline"="UniversalPipeline" }
        ZTest LEqual ZWrite Off Cull Off
        Blend One One

        Pass
        {
            Name "Test Drive Speed Streaks"
            Tags { "LightMode"="SRPDefaultUnlit" }

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma multi_compile _ STEREO_INSTANCING_ON STEREO_MULTIVIEW_ON
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _StreakColor;
                half _StreakIntensity;
            CBUFFER_END

            struct Attributes
            {
                float3 positionOS : POSITION;
                half4 color : COLOR;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half4 color : COLOR;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes input)
            {
                Varyings output = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionCS = TransformObjectToHClip(input.positionOS);
                output.color = input.color;
                output.uv = input.uv;
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                half along = 1.0 - input.uv.x;               // 1 at the leading end, 0 at the tail
                half across = 1.0 - abs(input.uv.y * 2.0 - 1.0);
                half lightness = along * (0.35 + 0.65 * along) * across * input.color.a * _StreakIntensity;
                return half4(_StreakColor.rgb * lightness, 0.0);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
