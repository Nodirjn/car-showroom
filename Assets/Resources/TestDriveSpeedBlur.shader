// Desktop speed blur for the test drive (TestDriveSpeedFx, TestDriveSpeedBlurPass): a radial zoom blur round the
// focus of expansion (where the car is heading on the screen). The centre stays sharp and the blur grows toward the
// edges. 12 taps along the line to the centre, their positions jittered per pixel with interleaved gradient noise so
// no double images show. Taps on the cabin (closer than _SpeedBlurDepth.x metres) are left out and the cabin itself
// is not blurred, so the dashboard, the pillars and the bonnet stay sharp while the street rushes past. A light
// chromatic fringe toward the edges (_SpeedBlurParams.z pixels at full strength). Never used in XR or on Quest.
Shader "Hidden/Aurelle/Test Drive Speed Blur"
{
    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" }
        ZTest Always ZWrite Off Cull Off Blend Off

        Pass
        {
            Name "Test Drive Speed Blur"

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma target 3.5

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            #define SPEED_BLUR_TAPS 12

            // xy: focus of expansion (UV), z: width / height, w: noise offset for this frame (pixels).
            float4 _SpeedBlurCenter;
            // x: strength 0..1, y: blur length at full strength (fraction of the distance to the centre),
            // z: chromatic fringe at full strength (pixels), w: 1 when the camera depth texture is bound.
            float4 _SpeedBlurParams;
            // x: cabin depth (m), y: depth where the blur is complete (m), z: sharp radius, w: full-blur radius
            // (both in units of the screen height from the centre).
            float4 _SpeedBlurDepth;
            // x, y: target size in pixels, z, w: one over it.
            float4 _SpeedBlurScreen;

            float FarWeight(float2 uv)
            {
                float eye = LinearEyeDepth(SampleSceneDepth(uv), _ZBufferParams);
                return smoothstep(_SpeedBlurDepth.x, _SpeedBlurDepth.y, eye);
            }

            float Ign(float2 pixel)
            {
                return frac(52.9829189 * frac(dot(pixel, float2(0.06711056, 0.00583715))));
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float2 uv = input.texcoord;
                half4 source = SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp, uv, 0);

                float2 toPixel = uv - _SpeedBlurCenter.xy;
                float radius = length(toPixel * float2(_SpeedBlurCenter.z, 1.0));
                float radial = smoothstep(_SpeedBlurDepth.z, _SpeedBlurDepth.w, radius);
                bool useDepth = _SpeedBlurParams.w > 0.5;
                float far = useDepth ? FarWeight(uv) : 1.0;
                float amount = _SpeedBlurParams.x * radial * far;
                if (amount < 0.003)
                    return source;

                // Taps spread evenly over a span centred on the pixel along the line to the centre (a zoom blur that
                // does not shift edges), each pushed by up to one tap spacing with the pixel's own noise value. The
                // pixel itself gets no extra weight: a sharp copy of thin poles would show through the blur.
                float span = amount * _SpeedBlurParams.y;
                float jitter = Ign(input.positionCS.xy + _SpeedBlurCenter.ww);
                // Chromatic fringe: every tap reads red a little further out and blue a little further in, up to
                // _SpeedBlurParams.z pixels; below a fifth of a pixel one read per tap.
                float fringe = _SpeedBlurParams.z * amount;
                float2 offset = toPixel / max(length(toPixel * _SpeedBlurScreen.xy), 1e-4) * fringe;
                bool split = fringe > 0.2;
                half3 sum = 0.0;
                float weights = 0.0;
                [unroll]
                for (int i = 0; i < SPEED_BLUR_TAPS; i++)
                {
                    float s = ((i + jitter) / SPEED_BLUR_TAPS) * 2.0 - 1.0;   // -1..1 across the span
                    float2 p = uv - toPixel * (s * span * 0.5);
                    // A tent: taps near the pixel count more, so the blur's ends fade out instead of stopping.
                    float w = 1.0 - 0.55 * abs(s);
                    if (useDepth) w *= FarWeight(p);
                    half3 c = SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp, p, 0).rgb;
                    if (split)
                    {
                        c.r = SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp, p + offset, 0).r;
                        c.b = SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp, p - offset, 0).b;
                    }
                    sum += c * w;
                    weights += w;
                }
                if (weights < 1e-3)
                    return source;
                half3 blurred = sum / weights;
                return half4(blurred, source.a);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
