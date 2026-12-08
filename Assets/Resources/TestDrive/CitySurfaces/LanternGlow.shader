// Additive glow of the street lanterns (TestDriveStreetLights): every pool of light on the ground in one mesh, every
// lamp head in another, so all lanterns cost two draws (the shops' sidewalk spill is a third mesh with this shader).
// The vertex colour's rgb is the lamp's own colour (by street class: 4000 K LED, 2100 K sodium, 3000 K), multiplied
// with _Tint. The pool's vertex alpha is its share of the lantern's light
// (0 while the real light does the lighting, so the two never add up; such a pool is culled in the vertex stage). _Billboard 1 turns each quad to the camera
// around its vertices' common centre (corner offsets in uv1): the Quest's lamp halo. Depth tested, never written,
// pulled slightly towards the camera so a pool lying on the road does not flicker against it; fogged to black (it
// only adds light). Single-pass instanced and multiview variants for Meta Quest.
Shader "Hidden/Aurelle/Test Drive Lantern Glow"
{
    Properties
    {
        _MainTex ("Mask (R)", 2D) = "white" {}
        _Tint ("Colour (linear)", Vector) = (1, 1, 1, 1)
        _Billboard ("Billboard", Float) = 0
        _NearFade ("Near fade distance", Float) = 0
    }

    SubShader
    {
        Tags { "Queue"="Transparent+20" "IgnoreProjector"="True" "RenderType"="Transparent" "RenderPipeline"="UniversalPipeline" }
        Cull Off ZWrite Off ZTest LEqual
        Blend One One
        Offset -1, -1

        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #pragma multi_compile _ UNITY_SINGLE_PASS_STEREO STEREO_INSTANCING_ON STEREO_MULTIVIEW_ON
            #pragma multi_compile_fog
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);

            CBUFFER_START(UnityPerMaterial)
            float4 _MainTex_ST;
            float4 _Tint;
            float _Billboard;
            float _NearFade;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                float2 corner : TEXCOORD1;
                half4 colour : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
                half4 colour : COLOR;
                half fog : TEXCOORD2;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float3 p = TransformObjectToWorld(v.positionOS.xyz);
                if (_Billboard > 0.5)
                {
                    float3 right = UNITY_MATRIX_V[0].xyz;
                    float3 up = UNITY_MATRIX_V[1].xyz;
                    p += right * v.corner.x + up * v.corner.y;
                }
                o.positionWS = p;
                o.positionCS = TransformWorldToHClip(p);
                // A pool whose real light is fully on adds 0: all four vertices outside the clip volume, so the GPU
                // drops the quad before rasterising it.
                if (_Billboard < 0.5 && v.colour.a <= 0.0) o.positionCS = float4(2.0, 2.0, 2.0, 1.0);
                o.uv = v.uv;
                o.colour = v.colour;
                o.fog = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                half mask = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv).r;
                float distance = length(_WorldSpaceCameraPos - i.positionWS);
                half near = _NearFade > 0.001 ? saturate((distance - 0.3) / _NearFade) : 1.0;
                half3 colour = _Tint.rgb * i.colour.rgb * (mask * i.colour.a * near);
                colour = MixFogColor(colour, half3(0, 0, 0), i.fog);
                return half4(colour, 0);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
