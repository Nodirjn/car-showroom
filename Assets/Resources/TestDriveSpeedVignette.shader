// Comfort tunnel vignette for the test drive in VR (TestDriveSpeedFx): a ring of triangles on a sphere of radius
// _VignetteRadius round the eye, parented to the XR camera. Each vertex carries its direction round the view axis
// (position.xy = cos, sin) and its angle out from the edge of the opening (position.z, degrees); the vertex shader
// puts it at the opening's current half-angle plus that, so only the darkened periphery is drawn (no full-screen
// quad, no overdraw in the clear centre). Black, feathered over _VignetteFeather degrees, drawn after the scene with
// ZTest Always. Single-pass instanced and multiview, so one draw covers both eyes on Quest.
Shader "Hidden/Aurelle/Test Drive Speed Vignette"
{
    Properties
    {
        _VignetteAperture ("Opening half-angle (deg)", Float) = 70
        _VignetteFeather ("Feather (deg)", Float) = 20
        _VignetteRadius ("Sphere radius (m)", Float) = 0.3
        _VignetteOpacity ("Opacity", Range(0, 1)) = 1
    }

    SubShader
    {
        Tags { "Queue"="Overlay+5" "RenderType"="Transparent" "IgnoreProjector"="True" "RenderPipeline"="UniversalPipeline" }
        ZTest Always ZWrite Off Cull Off
        Blend SrcAlpha OneMinusSrcAlpha

        Pass
        {
            Name "Test Drive Speed Vignette"
            Tags { "LightMode"="SRPDefaultUnlit" }

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma multi_compile _ STEREO_INSTANCING_ON STEREO_MULTIVIEW_ON
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _VignetteAperture;
                float _VignetteFeather;
                float _VignetteRadius;
                float _VignetteOpacity;
            CBUFFER_END

            struct Attributes
            {
                float3 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float beyond : TEXCOORD0;   // degrees past the edge of the opening
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes input)
            {
                Varyings output = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                float theta = radians(_VignetteAperture + input.positionOS.z);
                float s, c;
                sincos(theta, s, c);
                float3 local = _VignetteRadius * float3(input.positionOS.x * s, input.positionOS.y * s, c);
                output.positionCS = TransformWorldToHClip(TransformObjectToWorld(local));
                output.beyond = input.positionOS.z;
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float t = saturate(input.beyond / max(_VignetteFeather, 0.01));
                // Smootherstep: no visible edge where the feather starts or where it turns solid.
                float alpha = t * t * t * (t * (t * 6.0 - 15.0) + 10.0);
                return half4(0.0, 0.0, 0.0, alpha * _VignetteOpacity);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
