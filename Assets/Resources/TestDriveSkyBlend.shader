// The test drive's sky: equirectangular HDR panoramas blended by the time of day (TestDriveDayNight).
// Day: two sun-matched day keys (Poly Haven Qwantani panoramas, CC0, their suns painted out; TestDriveSkySet) blended
// by the sun's elevation, each turned so its painted-out sun lies where the light comes from (_DayKeys 1); without the
// key set, the scene's daytime panorama with Skybox/Panoramic's exposure, tint and rotation math (_DayKeys 0). An
// analytic sun disc (0.27 deg, limb darkened, clamped by _SunDiscMax) is drawn at _TestDriveSunDir, so the sky's sun
// always agrees with the shadows. Night: a moonlit, starry panorama (Poly Haven kloppenheim_02_puresky, CC0): the
// photographed glare round the moon is taken out outside its 0.3 deg disc (a fitted glare model, a faint aureole kept),
// the moon clamped by _NightMax, faint stars cut by _StarCut (their excess over the neighbouring sky), plus a warm city
// glow low on the horizon and a faint zenith term. Last, the lowest few degrees blend into the fog colour, so fogged
// distant blocks meet the sky without a line. Panoramas are read at mip 0 (no derivative across the atan2 seam, so no
// seam line). Single-pass instanced and multiview variants for Meta Quest.
Shader "Aurelle/Test Drive Sky Blend"
{
    Properties
    {
        [NoScaleOffset] _DayTex ("Day panorama (HDR, fallback)", 2D) = "grey" {}
        [NoScaleOffset] _DayTexA ("Day key A (HDR)", 2D) = "grey" {}
        [NoScaleOffset] _DayTexB ("Day key B (HDR)", 2D) = "grey" {}
        _DayKeys ("Use the day keys", Float) = 0
        _DayBlend ("Day key blend (A to B)", Range(0, 1)) = 0
        _DayRotationA ("Day key A rotation", Float) = 0
        _DayRotationB ("Day key B rotation", Float) = 0
        _DayExposureA ("Day key A exposure", Float) = 1
        _DayExposureB ("Day key B exposure", Float) = 1
        _SunDisc ("Sun disc colour x level (linear)", Vector) = (0, 0, 0, 0)
        _SunDiscMax ("Sun disc radiance", Float) = 60
        _SunDiscSize ("Sun disc radius (deg)", Float) = 0.27
        _StarCut ("Star cut (panorama units)", Float) = 0
        _SkyHaze ("City haze: horizon colour (linear), amount", Vector) = (0, 0, 0, 0)
        _SkyLift ("City haze: sky brightness", Float) = 1.3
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
        _GlowZenith ("City glow at the zenith (linear)", Vector) = (0, 0, 0, 0)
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
            TEXTURE2D(_DayTexA);
            SAMPLER(sampler_DayTexA);
            TEXTURE2D(_DayTexB);
            SAMPLER(sampler_DayTexB);
            TEXTURE2D(_NightTex);
            SAMPLER(sampler_NightTex);
            float4 _TestDriveSunDir;

            CBUFFER_START(UnityPerMaterial)
            float4 _DayTex_HDR;
            float4 _NightTex_HDR;
            float4 _NightTex_TexelSize;
            float4 _DayTexA_HDR;
            float4 _DayTexB_HDR;
            float _DayKeys;
            float _DayBlend;
            float _DayRotationA;
            float _DayRotationB;
            float _DayExposureA;
            float _DayExposureB;
            float4 _SunDisc;
            float _SunDiscMax;
            float _SunDiscSize;
            float _StarCut;
            float4 _GlowZenith;
            float4 _SkyHaze;
            float _SkyLift;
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

            // The night photo's glare round the moon, fitted outside its disc: about 13 x theta^-1.4 (theta in degrees)
            // over a sky of about 0.1 (both in panorama units). Outside 0.42 deg the glare is scaled down to 3 % (a faint
            // aureole stays); inside 0.25 deg (the disc) nothing changes.
            float MoonGlareWeight(float3 p)
            {
                float chord2 = max(2.0 - 2.0 * dot(p, NightMoonDir), 1e-9);
                float theta = sqrt(chord2) * 57.29578;
                float q = 130.0 * pow(max(theta, 0.05), -1.4);
                float w = (1.0 + 0.03 * q) / (1.0 + q);
                return lerp(1.0, w, smoothstep(0.25, 0.42, theta));
            }

            half4 frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float3 d = normalize(i.direction);
                // At full night (_Night == 1) the lerp below discards the day term, so its lookups are skipped.
                float3 day = 0;
                UNITY_BRANCH
                if (_Night < 1.0)
                {
                    UNITY_BRANCH
                    if (_DayKeys > 0.5)
                    {
                        day = Decode(SAMPLE_TEXTURE2D_LOD(_DayTexA, sampler_DayTexA, Equirect(d, _DayRotationA), 0), _DayTexA_HDR) * _DayExposureA;
                        UNITY_BRANCH
                        if (_DayBlend > 0.001)
                        {
                            float3 b = Decode(SAMPLE_TEXTURE2D_LOD(_DayTexB, sampler_DayTexB, Equirect(d, _DayRotationB), 0), _DayTexB_HDR) * _DayExposureB;
                            day = lerp(day, b, _DayBlend);
                        }
                        day *= _DayExposure;   // the keys carry their own colour: no tint
                        // City haze: brighter than the pure sky (x _SkyLift, as the sky's share of the ambient) and paler
                        // towards the horizon's colour, more near the horizon than overhead.
                        day = lerp(day * _SkyLift, _SkyHaze.rgb, _SkyHaze.a * lerp(1.0, 0.45, saturate(d.y)));
                    }
                    else
                    {
                        day = Decode(SAMPLE_TEXTURE2D_LOD(_DayTex, sampler_DayTex, Equirect(d, _DayRotation), 0), _DayTex_HDR);
                        day *= _DayTint.rgb * AURELLE_COLORSPACE_DOUBLE * _DayExposure;
                    }
                    // The sun: a 0.27 deg disc with limb darkening (I = 1 - 0.6 (1 - mu)), its edge anti-aliased.
                    UNITY_BRANCH
                    if (_SunDisc.a > 0.0)
                    {
                        float chord2 = max(2.0 - 2.0 * dot(d, normalize(_TestDriveSunDir.xyz)), 0.0);
                        float r = sqrt(chord2) / radians(_SunDiscSize);
                        float mu = sqrt(saturate(1.0 - r * r));
                        float edge = saturate((1.0 - r) * 6.0);
                        day += _SunDisc.rgb * (_SunDiscMax * (1.0 - 0.6 * (1.0 - mu)) * edge);
                    }
                }
                float3 colour = day;
                UNITY_BRANCH
                if (_Night > 0.001)
                {
                    float2 uv = Equirect(d, _NightRotation);
                    float3 night = Decode(SAMPLE_TEXTURE2D_LOD(_NightTex, sampler_NightTex, uv, 0), _NightTex_HDR);
                    // Faint stars out: a star's excess over the sky 3 texels to either side is kept only when it is above
                    // _StarCut (fully above twice that), so about a fifth of the visible stars remain.
                    UNITY_BRANCH
                    if (_StarCut > 0.0)
                    {
                        float2 o = float2(_NightTex_TexelSize.x * 3.0, 0.0);
                        float3 l = Decode(SAMPLE_TEXTURE2D_LOD(_NightTex, sampler_NightTex, uv - o, 0), _NightTex_HDR);
                        float3 r = Decode(SAMPLE_TEXTURE2D_LOD(_NightTex, sampler_NightTex, uv + o, 0), _NightTex_HDR);
                        float3 bg = min(night, min(l, r));
                        float3 star = night - bg;
                        float excess = dot(star, float3(0.2126, 0.7152, 0.0722));
                        night = bg + star * smoothstep(_StarCut, _StarCut * 2.0, excess);
                    }
                    float ms, mc;
                    sincos(radians(-_NightRotation), ms, mc);
                    float3 p = float3(mc * d.x - ms * d.z, d.y, ms * d.x + mc * d.z);
                    night *= MoonGlareWeight(p);
                    night = min(night * _NightExposure, _NightMax);
                    colour = lerp(day, night, _Night);
                    colour += (_GlowColor.rgb * exp(-max(d.y, 0.0) * _GlowFalloff) + _GlowZenith.rgb) * _Night;
                }
                colour = lerp(unity_FogColor.rgb, colour, saturate(d.y * 6.0 + 0.15));
                return half4(colour, 1.0);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
