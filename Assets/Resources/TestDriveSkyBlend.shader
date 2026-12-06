// The test drive's sky: two equirectangular HDR panoramas blended by the time of day (TestDriveDayNight).
// Day: the scene's daytime panorama with the same exposure, tint and rotation math as Unity's Skybox/Panoramic, so the
// day looks exactly as before. Night: a moonlit, starry panorama (Poly Haven kloppenheim_02_puresky, CC0), its
// photographed glare round the moon faded by angle and clamped so the moon blooms but stays finite and moon-sized, plus a faint warm city glow low on the horizon. Last, the lowest few degrees blend
// into the fog colour, so fogged distant blocks meet the sky without a line. Both panoramas are read at mip 0 (no
// derivative across the atan2 seam, so no seam line). Single-pass instanced and multiview variants for Meta Quest.
Shader "Aurelle/Test Drive Sky Blend"
{
    Properties
    {
        [NoScaleOffset] _DayTex ("Day panorama (HDR)", 2D) = "grey" {}
        _DayTint ("Day tint", Color) = (0.5, 0.5, 0.5, 0.5)
        _DayExposure ("Day exposure", Range(0, 8)) = 1.0
        _DayRotation ("Day rotation", Range(0, 360)) = 0
        [NoScaleOffset] _NightTex ("Night panorama (HDR)", 2D) = "black" {}
        _NightExposure ("Night exposure", Float) = 0.08
        _NightRotation ("Night rotation", Range(0, 360)) = 0
        _NightMax ("Night clamp", Float) = 40
        _Night ("Night", Range(0, 1)) = 0
        _GlowColor ("City glow (linear)", Vector) = (0.035, 0.022, 0.012, 0)
        _GlowFalloff ("City glow falloff", Float) = 7
    }

    SubShader
    {
        Tags { "Queue"="Background" "RenderType"="Background" "PreviewType"="Skybox" "RenderPipeline"="UniversalPipeline" }
        Cull Off ZWrite Off

        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #pragma multi_compile _ UNITY_SINGLE_PASS_STEREO STEREO_INSTANCING_ON STEREO_MULTIVIEW_ON
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_DayTex);
            SAMPLER(sampler_DayTex);
            TEXTURE2D(_NightTex);
            SAMPLER(sampler_NightTex);

            CBUFFER_START(UnityPerMaterial)
            float4 _DayTex_HDR;
            float4 _NightTex_HDR;
            float4 _DayTint;
            float _DayExposure;
            float _DayRotation;
            float _NightExposure;
            float _NightRotation;
            float _NightMax;
            float _Night;
            float4 _GlowColor;
            float _GlowFalloff;
            CBUFFER_END

            #ifdef UNITY_COLORSPACE_GAMMA
                #define AURELLE_COLORSPACE_DOUBLE 2.0
            #else
                #define AURELLE_COLORSPACE_DOUBLE 4.59479380
            #endif

            // The night panorama's moon (SOURCE.txt and TestDriveDayNight.MoonU/MoonElevation: u = 0.599, elevation 17 deg)
            // in Equirect's turned frame (x, y, z) = (cos(el) cos(lon), sin(el), cos(el) sin(lon)), lon = (0.5 - u) * 2 pi.
            static const float3 NightMoonDir = float3(0.7772, 0.2924, -0.5572);

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 direction : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                o.direction = v.positionOS.xyz;
                return o;
            }

            // Skybox/Panoramic's latitude-longitude lookup. Panoramic turns the sky mesh by +rotation about +Y and
            // samples with the unturned vertex, so a view direction reads the texture at the direction turned by
            // -rotation; then u = 0.5 - atan2(z, x) / 2pi, v = 1 - acos(y) / pi.
            float2 Equirect(float3 d, float degrees)
            {
                float s, c;
                sincos(radians(-degrees), s, c);
                float2 xz = float2(c * d.x - s * d.z, s * d.x + c * d.z);
                float longitude = atan2(xz.y, xz.x);
                float latitude = acos(clamp(d.y, -1.0, 1.0));
                return float2(0.5 - longitude * (0.5 / PI), 1.0 - latitude * (1.0 / PI));
            }

            float3 Decode(float4 encoded, float4 instructions)
            {
                // DecodeHDREnvironment: a no-op for float formats (BC6H, RGB9E5, half), RGBM/dLDR elsewhere.
                float alpha = max(instructions.w * (encoded.a - 1.0) + 1.0, 0.0);
                return (instructions.x * pow(alpha, instructions.y)) * encoded.rgb;
            }

            half4 frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float3 d = normalize(i.direction);
                // At full night (_Night == 1, set exactly by TestDriveDayNight from about 20:20 to 05:40) the lerp below
                // discards the day term, so its lookup is skipped.
                float3 day = 0;
                UNITY_BRANCH
                if (_Night < 1.0)
                {
                    day = Decode(SAMPLE_TEXTURE2D_LOD(_DayTex, sampler_DayTex, Equirect(d, _DayRotation), 0), _DayTex_HDR);
                    day *= _DayTint.rgb * AURELLE_COLORSPACE_DOUBLE * _DayExposure;
                }
                float3 colour = day;
                UNITY_BRANCH
                if (_Night > 0.001)
                {
                    float3 night = Decode(SAMPLE_TEXTURE2D_LOD(_NightTex, sampler_NightTex, Equirect(d, _NightRotation), 0), _NightTex_HDR);
                    // The photo's glare round the moon is above 1.0 out to about 1.2 deg at this exposure and saturated
                    // into a 2-3 deg ball. Fade it by angle: w = (1 + (6 deg / theta)^2)^-0.375, about
                    // (theta / 6 deg)^0.75 inside 6 deg and 1 beyond. The aureole stays smooth and monotonic, the 0.5 deg
                    // disc stays above the clamp, and stars more than 6 deg away are untouched.
                    float ms, mc;
                    sincos(radians(-_NightRotation), ms, mc);
                    float3 p = float3(mc * d.x - ms * d.z, d.y, ms * d.x + mc * d.z);
                    float chord2 = max(2.0 - 2.0 * dot(p, NightMoonDir), 1e-7);   // (angle in radians)^2 for small angles
                    night *= pow(1.0 + 0.010966 / chord2, -0.375);                 // 0.010966 = radians(6)^2
                    night = min(night * _NightExposure, _NightMax);
                    colour = lerp(day, night, _Night);
                    colour += _GlowColor.rgb * exp(-max(d.y, 0.0) * _GlowFalloff) * _Night;
                }
                colour = lerp(unity_FogColor.rgb, colour, saturate(d.y * 6.0 + 0.15));
                return half4(colour, 1.0);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
