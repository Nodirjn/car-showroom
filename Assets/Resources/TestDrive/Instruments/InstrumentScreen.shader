// Live instruments of the test-drive cars (TestDriveInstruments). URP, unlit plus emission, SRP Batcher compatible,
// single-pass instanced stereo, no fog. Three modes:
//   _INSTR_M4   the M4's own dash atlas: the cluster band comes from the baked M4ClusterBand (painted fields erased),
//               the arcs light from M4ClusterArcs, speed and gear are drawn from the glyph atlas; everything x backlight
//   _INSTR_POD  the Concept's pod: the static display plus lit arc segments, speed and gear digits, READY / SYSTEM FAULT
//   (default)   a dial face or needle: texture x tint x vertex colour, lit by the ambient probe, plus a glow mask
// _State = (speed km/h, gear code, rpm 0..1, backlight); gear code = letter glyph * 10 + gear number (P = 100, D3 = 133).
// _Warn  = (flags, red from 0..1, coolant 0..1 or power 0..1, regeneration 0..1); flags: 1 engine, 2 SRS, 4 READY,
//          8 SYSTEM FAULT; on the dial face: x oil-pressure lamp, y charge lamp, z check-engine lamp.
Shader "Aurelle/InstrumentScreen"
{
    Properties
    {
        _BaseMap ("Artwork", 2D) = "white" {}
        _BandMap ("M4 cluster band", 2D) = "black" {}
        _MaskMap ("Mask (arcs, glow)", 2D) = "white" {}
        _GlyphMap ("Glyphs", 2D) = "black" {}
        _Color ("Tint", Color) = (1, 1, 1, 1)
        _GlowColor ("Glow colour", Color) = (1, 0.45, 0.12, 1)
        _Glow ("Glow", Float) = 0
        _Ambient ("Ambient", Float) = 1
        _State ("Speed, gear code, rpm, backlight", Vector) = (0, 100, 0, 1)
        _Warn ("Flags, red from, coolant or power, regeneration", Vector) = (0, 0.9, 0.45, 0)
        _DebugRects ("Debug: tint the live rects red", Float) = 0
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull", Float) = 2
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        CBUFFER_START(UnityPerMaterial)
            float4 _BaseMap_ST;
            half4 _Color;
            half4 _GlowColor;
            half _Glow;
            half _Ambient;
            float4 _State;
            float4 _Warn;
            half _DebugRects;
        CBUFFER_END
        ENDHLSL

        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }
            Cull [_Cull]
            ZWrite On

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_local _ _INSTR_M4 _INSTR_POD
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            TEXTURE2D(_BaseMap);  SAMPLER(sampler_BaseMap);
            TEXTURE2D(_BandMap);  SAMPLER(sampler_BandMap);
            TEXTURE2D(_MaskMap);  SAMPLER(sampler_MaskMap);
            TEXTURE2D(_GlyphMap); SAMPLER(sampler_GlyphMap);

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
                half4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                half3 normalWS : TEXCOORD1;
                half4 color : COLOR;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes v)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                o.uv = TRANSFORM_TEX(v.uv, _BaseMap);
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                o.color = v.color;
                return o;
            }

            float Bit(float flags, float bit) { return fmod(floor(flags / bit), 2.0); }

            // Coverage of glyph g (0..15, top row of the atlas) at cell coordinate f (x right, y down, 0..1).
            // gx, gy: screen derivatives of f, so the mip level stays continuous across cells.
            half Glyph(float g, float2 f, float2 gx, float2 gy)
            {
                float2 uv = float2((g + clamp(f.x, 0.02, 0.98)) / 16.0, 1.0 - 0.5 * saturate(f.y));
                float2 s = float2(1.0 / 16.0, -0.5);
                return SAMPLE_TEXTURE2D_GRAD(_GlyphMap, sampler_GlyphMap, uv, gx * s, gy * s).r;
            }

            // Word or tell-tale slot (0 km/h, 1 engine, 2 SRS, 3 warning) of the bottom row.
            half Word(float slot, float2 f, float2 gx, float2 gy)
            {
                float2 uv = float2((slot + clamp(f.x, 0.01, 0.99)) / 4.0, 0.5 - 0.5 * saturate(f.y));
                float2 s = float2(0.25, -0.5);
                return SAMPLE_TEXTURE2D_GRAD(_GlyphMap, sampler_GlyphMap, uv, gx * s, gy * s).r;
            }

            // A run of cells (x0, top, cell w, cell h) with n cells; returns the coverage of the glyph whose code the
            // caller computes from the cell index k (via the DIGITS / GEAR helpers below).
            bool InCells(float2 p, float x0, float top, float w, float h, float n, out float k, out float2 f)
            {
                float2 q = (p - float2(x0, top)) / float2(w, h);
                k = floor(q.x);
                f = float2(q.x - k, q.y);
                return q.x >= 0.0 && q.x < n && q.y >= 0.0 && q.y < 1.0;
            }

            float DigitOf(float value, float n, float k)
            {
                return fmod(floor(value / pow(10.0, n - 1.0 - k) + 0.0001), 10.0);
            }

            float Digits(float value) { return value >= 99.5 ? 3.0 : (value >= 9.5 ? 2.0 : 1.0); }

            // Speed (centred) and gear (letter plus number) drawn over col; p in texture pixels, y down.
            half3 DrawLive(half3 col, float2 p, float2 speedAt, float2 speedCell, float2 gearAt, float2 gearCell,
                           half3 ink, half3 gearInk, inout half rects)
            {
                float2 dpx = ddx(p), dpy = ddy(p);
                float speed = round(max(_State.x, 0.0));
                float n = Digits(speed);
                float k; float2 f;
                float top = speedAt.y - 0.875 * speedCell.y;
                if (InCells(p, speedAt.x - n * speedCell.x * 0.5, top, speedCell.x, speedCell.y, n, k, f))
                {
                    half a = Glyph(DigitOf(speed, n, k), f, dpx / speedCell, dpy / speedCell);
                    col = lerp(col, ink, a);
                    rects = 1;
                }
                float code = round(_State.y);
                float letter = floor(code / 10.0);
                float number = code - letter * 10.0;
                float gn = number > 0.5 ? 2.0 : 1.0;
                top = gearAt.y - 0.875 * gearCell.y;
                if (InCells(p, gearAt.x - gn * gearCell.x * 0.5, top, gearCell.x, gearCell.y, gn, k, f))
                {
                    half a = Glyph(k < 0.5 ? letter : number, f, dpx / gearCell, dpy / gearCell);
                    col = lerp(col, gearInk, a);
                    rects = 1;
                }
                return col;
            }

            half Luma(half3 c) { return dot(c, half3(0.2126, 0.7152, 0.0722)); }

            half4 Frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float2 uv = i.uv;
                float2 dx = ddx(uv), dy = ddy(uv);
                half rects = 0;
                half3 col;

            #if defined(_INSTR_M4)
                // Atlas rows 0..383 (texture v 0..0.375) are the cluster band; p is in band pixels, y down the cluster.
                float2 p = uv * 1024.0;
                if (p.y < 384.0 && p.y >= 0.0)
                {
                    float2 buv = float2(uv.x, uv.y / 0.375);
                    float2 bdx = float2(dx.x, dx.y / 0.375), bdy = float2(dy.x, dy.y / 0.375);
                    half3 art = SAMPLE_TEXTURE2D_GRAD(_BandMap, sampler_BandMap, buv, bdx, bdy).rgb;
                    half4 m = SAMPLE_TEXTURE2D_GRAD(_MaskMap, sampler_MaskMap, buv, bdx, bdy);
                    half grey = Luma(art);
                    half3 unlit = grey * 0.35;
                    // Left arc: speed (0-240 km/h); right arc: rpm, red above the red-from mark.
                    bool left = p.x < 512.0;
                    float pos = left ? m.r : m.g;
                    float value = left ? saturate(_State.x / 240.0) : saturate(_State.z);
                    half3 lit = lerp(art, half3(0.92, 0.94, 0.97), 0.72);
                    if (!left && pos > _Warn.y) lit = half3(0.95, 0.10, 0.06);
                    half3 gauge = pos < value ? lit : unlit;
                    col = lerp(art, gauge, m.a);
                    // Coolant arc (B: 1/255 + position).
                    if (m.b > 0.5 / 255.0)
                    {
                        float cpos = (m.b * 255.0 - 1.0) / 253.0;
                        half3 hot = cpos > 0.8 ? half3(0.95, 0.12, 0.06) : lerp(art, half3(0.9, 0.93, 0.96), 0.55);
                        col = cpos < _Warn.z ? hot : unlit;
                    }
                    // Speed in the big centre slot, the selector and gear in the lower slot.
                    col = DrawLive(col, p, float2(501.0, 200.0), float2(36.6, 73.0), float2(501.0, 261.0), float2(22.9, 45.7),
                                   half3(0.95, 0.96, 0.97), half3(0.95, 0.96, 0.97), rects);
                    // Tell-tales either side of the M logo: engine (amber), SRS (red).
                    float2 dpx = ddx(p), dpy = ddy(p);
                    float2 te = (p - float2(392.0, 70.0)) / float2(56.0, 28.0);
                    if (all(te >= 0.0) && all(te < 1.0))
                    {
                        rects = 1;
                        col = lerp(col, half3(1.0, 0.55, 0.05), Word(1.0, te, dpx / float2(56.0, 28.0), dpy / float2(56.0, 28.0)) * Bit(_Warn.x, 1.0));
                    }
                    float2 ts = (p - float2(560.0, 70.0)) / float2(56.0, 28.0);
                    if (all(ts >= 0.0) && all(ts < 1.0))
                    {
                        rects = 1;
                        col = lerp(col, half3(1.0, 0.1, 0.06), Word(2.0, ts, dpx / float2(56.0, 28.0), dpy / float2(56.0, 28.0)) * Bit(_Warn.x, 2.0));
                    }
                }
                else
                {
                    col = SAMPLE_TEXTURE2D_GRAD(_BaseMap, sampler_BaseMap, uv, dx, dy).rgb;
                }
                if (_DebugRects > 0.5 && rects > 0.5) col = lerp(col, half3(1, 0, 0), 0.6);
                col *= _State.w;
                return half4(col, 1);

            #elif defined(_INSTR_POD)
                // Generator pixels of the 1024 x 256 display, y down from the top.
                float2 p = float2(uv.x * 1024.0, (1.0 - uv.y) * 256.0);
                half3 art = SAMPLE_TEXTURE2D_GRAD(_BaseMap, sampler_BaseMap, uv, dx, dy).rgb;
                half4 m = SAMPLE_TEXTURE2D_GRAD(_MaskMap, sampler_MaskMap, uv, dx, dy);
                half3 ice = half3(0.70, 0.86, 1.0);
                col = art;
                // Left arc: rpm, filling from the inner end (segment 19) towards the outer end (segment 0).
                if (m.r > 0.5 / 255.0)
                {
                    float seg = floor((m.r * 255.0 - 1.0) / 253.0 * 20.0);
                    float k = 19.0 - seg;
                    float litCount = round(saturate(_State.z) * 20.0);
                    half3 on = k >= round(_Warn.y * 20.0) ? half3(0.95, 0.10, 0.08) : ice;
                    if (k < litCount) col = on;
                    rects = 1;
                }
                // Right arc: power from the top (segment 11) down the outside, regeneration (green) down the inside.
                if (m.g > 0.5 / 255.0)
                {
                    float seg = floor((m.g * 255.0 - 1.0) / 253.0 * 20.0);
                    float power = round(saturate(_Warn.z) * 11.0);
                    float regen = round(saturate(_Warn.w) * 9.0);
                    if (seg < 11.0 && seg >= 11.0 - power) col = ice;
                    if (seg >= 11.0 && seg < 11.0 + regen) col = half3(0.35, 0.9, 0.55);
                    rects = 1;
                }
                col = lerp(col, half3(0.35, 0.9, 0.55), m.b * Bit(_Warn.x, 4.0));
                col = lerp(col, half3(1.0, 0.3, 0.12), m.a * Bit(_Warn.x, 8.0));
                col = DrawLive(col, p, float2(512.0, 169.0), float2(65.0, 131.0), float2(212.0, 179.0), float2(24.4, 49.0),
                               ice, ice, rects);
                if (_DebugRects > 0.5 && rects > 0.5) col = lerp(col, half3(1, 0, 0), 0.6);
                col *= _State.w;
                return half4(col, 1);

            #else
                half4 t = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, uv) * _Color * i.color;
                half4 g = SAMPLE_TEXTURE2D(_MaskMap, sampler_MaskMap, uv);
                half3 ambient = max(SampleSH(normalize(i.normalWS)), half3(0.02, 0.02, 0.02)) * _Ambient;
                half3 glow = g.r * i.color.a * _Glow * _GlowColor.rgb;
                glow += g.g * _Warn.x * half3(1.0, 0.08, 0.04) * 1.6;
                glow += g.b * _Warn.y * half3(1.0, 0.08, 0.04) * 1.6;
                glow += g.a * _Warn.z * half3(1.0, 0.55, 0.05) * 1.6;
                col = t.rgb * ambient + glow;
                return half4(col, 1);
            #endif
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            Cull [_Cull]
            ZWrite On
            ColorMask R

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes v)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                return 0;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            Cull [_Cull]
            ZWrite On

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half3 normalWS : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes v)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                return half4(NormalizeNormalPerPixel(i.normalWS), 0.0);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
