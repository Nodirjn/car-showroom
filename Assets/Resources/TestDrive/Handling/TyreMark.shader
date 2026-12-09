// Tyre marks of the test drive (TestDriveSkidMarks): one strip mesh per car, darkening the road by a multiply blend so
// the marks read the same by day and at night. Vertex alpha is the mark's strength, uv.x runs across the tread (soft
// edges, faint ribs), uv.y holds the time the segment was laid; the mark fades out over _FadeSeconds after it.
Shader "Aurelle/TestDrive/TyreMark"
{
    Properties
    {
        _Tint ("Mark colour (multiplied)", Color) = (0.34, 0.34, 0.36, 0.85)
        _SkidNow ("Now (s)", Float) = 0
        _FadeSeconds ("Fade (s)", Float) = 60
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent-60" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }
        Pass
        {
            Name "TyreMark"
            Tags { "LightMode" = "UniversalForward" }
            Blend DstColor Zero
            ZWrite Off
            ZTest LEqual
            Cull Off
            Offset -2, -2

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_fog
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Tint;
                float _SkidNow;
                float _FadeSeconds;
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
                half fog : TEXCOORD1;
                half fade : TEXCOORD2;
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
                output.fog = ComputeFogFactor(output.positionCS.z);
                output.fade = saturate(1.0 - (_SkidNow - input.uv.y) / max(_FadeSeconds, 0.01));
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                half across = saturate(input.uv.x);
                half edge = saturate(min(across, 1.0h - across) * 7.0h);
                half ribs = 0.9h + 0.1h * cos(across * 6.2831853h * 4.0h);
                half strength = saturate(input.color.a * input.fade * edge * ribs * _Tint.a);
                half3 multiply = lerp(half3(1.0h, 1.0h, 1.0h), _Tint.rgb, strength);
                multiply = MixFogColor(multiply, half3(1.0h, 1.0h, 1.0h), input.fog);
                return half4(multiply, 1.0h);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
