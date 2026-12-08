// Upper-floor windows of the test drive city with a room behind the glass (interior mapping), for
// TestDriveCityBuildings and TestDriveFacadeKit. Unlit plus fog, single-pass instanced and multiview for Meta Quest,
// no textures.
//
// Each front face of a window box is a pane: the view ray enters a virtual room behind it (W + 1.2 m wide, floor 0.9 m
// under the window, ceiling 2.9 m above the floor, 4.5 m deep or 6 m for an office) and the face it hits picks the
// colour: back wall (one of six paints, with a dark 0.8 m furniture block standing against it), side walls, a wooden
// floor or the ceiling with its lamp. A hash of the pane decides the room: whether its lamp is on (a share
// _TestDriveWindowLit of the rooms, set by TestDriveDayNight), the lamp's colour (2700 K, 3500 K or a TV's blue),
// blinds or side curtains. Unlit rooms get a dim share of the daylight (_TestDriveDaylight, 0 night .. 1 day: ambient
// 0.012 .. 0.06, so by day a window reads darker than the street, as real ones do), and a lit room's lamp is scaled by
// lerp(1, 0.35, daylight). The glass adds a Fresnel reflection (F0 0.04) of the environment cube (unity_SpecCube0, so
// the city's reflection probes show by themselves), with a per-pane roughness of 0.02-0.10 and a normal tilt of up to
// 0.6 deg (seeded), plus a faint second image 0.6 deg off (double glazing, 3 %); at night the reflection is scaled by
// lerp(0.25, 1, daylight). An 8 cm border reads as the frame, with a 1.5 cm shadow line inside it. Sash windows (flag
// 0.25) get a 5 cm meeting rail at half height and a 3 cm glazing bar down each sash; rooms (flag 0) get, by seed, a
// transom bar at 75 % height (35 %) and a centre mullion (25 %). Curtain-wall panes (offices) get mullions every 1.5 m.
//
// The pane's frame (its width W, height H, right T and up B) comes from one of two sources:
// - Per-vertex data written by TestDriveFacadeKit for every pane it rebuilds: TEXCOORD2 = (W, H, seed, flags), TANGENT
//   = T (the direction u grows; v grows along cross(T, N)). Flags: 0 a room, 0.25 a sash window, 0.5 an office room,
//   1 a curtain-wall pane.
//   Exact, so the room a pane shows never changes from one pixel or frame to the next.
// - Otherwise from screen-space derivatives of the world position and the face UVs (the 0..1 of a cube face), which
//   needs no object space and so also works on static-batched windows:
//     det  = ddx(uv).x * ddy(uv).y - ddx(uv).y * ddy(uv).x (kept away from 0)
//     dPdu = (ddx(P) * ddy(uv).y - ddy(P) * ddx(uv).y) / det,  dPdv = (ddy(P) * ddx(uv).x - ddx(P) * ddy(uv).x) / det
//     W = |dPdu|, H = |dPdv|; pane centre C = P - dPdu (u - 0.5) - dPdv (v - 0.5); seed = hash(floor(C * 4 + 0.5)).
// Faces narrower than 0.12 m (the box's edges) draw as the dark frame.
// _WINDOW_SIMPLE: a flat lit or unlit pane with a vignette, no ray cast (a fallback for slow GPUs; off by default).
Shader "Aurelle/Test Drive Window"
{
    Properties
    {
        _FrameColor ("Frame colour (linear)", Color) = (0.05, 0.05, 0.05, 1)
        _GlassTint ("Glass tint (linear)", Color) = (0.84, 0.9, 0.9, 1)
        _NightGain ("Lamp gain at night", Float) = 1.3
        _Roughness ("Glass perceptual roughness", Float) = 0.05
    }

    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry" "RenderPipeline"="UniversalPipeline" "IgnoreProjector"="True" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        CBUFFER_START(UnityPerMaterial)
        half4 _FrameColor;
        half4 _GlassTint;
        half _NightGain;
        half _Roughness;
        CBUFFER_END
        ENDHLSL

        Pass
        {
            Name "Forward"
            Tags { "LightMode"="UniversalForward" }
            Cull Back ZWrite On ZTest LEqual

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #pragma multi_compile _ UNITY_SINGLE_PASS_STEREO STEREO_INSTANCING_ON STEREO_MULTIVIEW_ON
            #pragma multi_compile_fog
            #pragma multi_compile _ _WINDOW_SIMPLE
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/EntityLighting.hlsl"

            float _TestDriveDaylight;
            float _TestDriveWindowLit;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float4 tangentOS : TANGENT;
                float2 uv : TEXCOORD0;
                float4 pane : TEXCOORD2;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float4 uvFog : TEXCOORD2;
                float4 pane : TEXCOORD3;
                float3 tangentWS : TEXCOORD4;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float3 p = TransformObjectToWorld(v.positionOS.xyz);
                o.positionWS = p;
                o.positionCS = TransformWorldToHClip(p);
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                o.tangentWS = TransformObjectToWorldDir(v.tangentOS.xyz);
                o.uvFog = float4(v.uv, ComputeFogFactor(o.positionCS.z), 0);
                o.pane = v.pane;
                return o;
            }

            // Hashes without sine (stable on mobile GPUs).
            float Hash11(float p)
            {
                p = frac(p * 0.1031);
                p *= p + 33.33;
                p *= p + p;
                return frac(p);
            }

            float Hash13(float3 p3)
            {
                p3 = frac(p3 * 0.1031);
                p3 += dot(p3, p3.zyx + 31.32);
                return frac((p3.x + p3.y) * p3.z);
            }

            // Share of [x - w/2, x + w/2] where frac(t) < 0.5: a box-filtered square wave, so thin stripes average out
            // to grey in the distance instead of shimmering.
            float StripeCover(float x, float w)
            {
                w = max(w, 1e-4);
                float a = x - 0.5 * w, b = x + 0.5 * w;
                float fa = floor(a) * 0.5 + min(frac(a), 0.5);
                float fb = floor(b) * 0.5 + min(frac(b), 0.5);
                return saturate((fb - fa) / w);
            }

            float3 Paint(float r)
            {
                // Six wall paints (linear).
                if (r < 1.0 / 6.0) return float3(0.62, 0.58, 0.50);   // warm white
                if (r < 2.0 / 6.0) return float3(0.55, 0.45, 0.33);   // beige
                if (r < 3.0 / 6.0) return float3(0.40, 0.45, 0.50);   // grey blue
                if (r < 4.0 / 6.0) return float3(0.38, 0.45, 0.35);   // sage
                if (r < 5.0 / 6.0) return float3(0.55, 0.34, 0.25);   // terracotta
                return float3(0.50, 0.50, 0.48);                      // light grey
            }

            float3 LampColour(float r)
            {
                if (r < 0.6) return float3(1.0, 0.72, 0.42);          // 2700 K
                if (r < 0.9) return float3(1.0, 0.85, 0.66);          // 3500 K
                return float3(0.7, 0.8, 1.0);                         // a TV's blue
            }

            half4 frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float3 P = i.positionWS;
                float2 uv = i.uvFog.xy;
                float3 N = normalize(i.normalWS);
                float3 rd = normalize(P - GetCameraPositionWS());       // view ray, camera to pane
                float daylight = saturate(_TestDriveDaylight);
                float night = 1.0 - daylight;
                half3 frame = _FrameColor.rgb * lerp(0.35, 1.0, daylight);

                // ---- the pane's frame: the facade kit's exact data when present, else from derivatives (computed
                // either way, outside any branch, so the derivatives stay well defined).
                float3 dpx = ddx(P), dpy = ddy(P);
                float2 dux = ddx(uv), duy = ddy(uv);
                float det = dux.x * duy.y - dux.y * duy.x;
                det = abs(det) < 1e-12 ? (det < 0.0 ? -1e-12 : 1e-12) : det;
                float3 dPdu = (dpx * duy.y - dpy * dux.y) / det;
                float3 dPdv = (dpy * dux.x - dpx * duy.x) / det;
                float dW = length(dPdu), dH = length(dPdv);
                float3 C = P - dPdu * (uv.x - 0.5) - dPdv * (uv.y - 0.5);
                bool exact = i.pane.x > 0.0;
                float W = exact ? i.pane.x : dW;
                float H = exact ? i.pane.y : dH;
                float seed = exact ? i.pane.z : Hash13(floor(C * 4.0 + 0.5));
                float office = exact ? i.pane.w : (dH > 2.2 ? 1.0 : 0.0);   // a curtain-wall pane is about a storey tall
                float3 T = exact ? normalize(i.tangentWS) : dPdu / max(dW, 1e-6);
                float3 B = exact ? cross(T, N) : dPdv / max(dH, 1e-6);       // the kit's faces: v runs along cross(T, N)
                // NaN, a degenerate (edge-on) quad or a box edge narrower than 0.12 m: the frame.
                bool valid = W > 1e-4 && W < 100.0 && H > 1e-4 && H < 100.0;
                bool edgeFace = !valid || min(W, H) < 0.12;
                W = valid ? W : 1.0;
                H = valid ? H : 1.0;

                // Pane-local point on the glass and ray: x along T, y along B, z out of the wall.
                float3 p = float3((uv.x - 0.5) * W, (uv.y - 0.5) * H, 0.0);
                float3 d = float3(dot(rd, T), dot(rd, B), min(dot(rd, N), -1e-4));
                float2 edge = float2(W, H) * 0.5 - abs(p.xy);
                float border = min(edge.x, edge.y);
                float aa = max(fwidth(border), 1e-4);
                float frameMask = 1.0 - smoothstep(0.08 - aa, 0.08 + aa, border);
                // A 1.5 cm shadow line on the glass just inside the frame (the reveal of the sash).
                float shadowLine = 1.0 - smoothstep(0.095 - aa, 0.095 + aa, border);
                float slats = p.y * 12.0;
                float slatWidth = fwidth(slats);
                float mullion = abs(frac(p.x / 1.5 + 0.5) - 0.5) * 1.5;
                float mullionAa = max(fwidth(mullion), 1e-4);

                float r0 = Hash11(seed * 7919.0 + 1.0);
                float r1 = Hash11(seed * 7919.0 + 2.0);
                float r2 = Hash11(seed * 7919.0 + 3.0);
                float r3 = Hash11(seed * 7919.0 + 4.0);
                float r4 = Hash11(seed * 7919.0 + 5.0);
                float r5 = Hash11(seed * 7919.0 + 6.0);
                bool lit = r0 < _TestDriveWindowLit;
                bool officeRoom = office > 0.25 || r5 < 0.12;              // flags: 0.5 an office room, 1 a curtain-wall pane
                float gain = lerp(1.0, _NightGain, night) * lerp(1.0, 0.35, daylight);
                float3 lamp = officeRoom ? float3(1.0, 0.95, 0.88) : LampColour(r1);
                float ambient = lerp(0.012, 0.06, daylight);
                float3 paint = Paint(r2);

                float3 room;
            #if defined(_WINDOW_SIMPLE)
                float2 c = uv - 0.5;
                float vignette = saturate(1.0 - 1.6 * dot(c, c));
                room = paint * (lit ? lamp * gain * (0.35 + 0.65 * vignette) : ambient * (0.5 + 0.5 * vignette));
            #else
                float hw = W * 0.5 + 0.6;
                float yf = -H * 0.5 - (H > 2.2 ? 0.3 : 0.9);
                float yc = max(yf + 2.9, H * 0.5 + 0.15);
                float depth = officeRoom ? 6.0 : 4.5;
                float3 sd = sign(d);
                sd += 1.0 - abs(sd);                                            // no zero signs
                float3 inv = 1.0 / (sd * max(abs(d), 1e-5));
                float tx = (sd.x * hw - p.x) * inv.x;
                float ty = ((d.y > 0.0 ? yc : yf) - p.y) * inv.y;
                float tz = (-depth - p.z) * inv.z;
                float t = min(tx, min(ty, tz));
                float3 h = p + d * t;

                float3 albedo;
                if (t == tz) albedo = paint;                                   // back wall
                else if (t == tx) albedo = paint * 0.8;                        // side wall
                else if (d.y < 0.0) albedo = float3(0.25, 0.17, 0.10);         // wooden floor
                else albedo = float3(0.8, 0.8, 0.8);                           // ceiling

                // The furniture block against the back wall: 0.8 m tall, 0.6 m deep, over 50-80 % of the width.
                float fw = hw * lerp(0.5, 0.8, r3);
                float fx = (r4 - 0.5) * (2.0 * hw - 2.0 * fw);
                float3 bmin = float3(fx - fw, yf, -depth), bmax = float3(fx + fw, yf + (officeRoom ? 0.75 : 0.8), -depth + 0.6);
                float3 ta = (bmin - p) * inv, tb = (bmax - p) * inv;
                float3 tmin = min(ta, tb), tmax = max(ta, tb);
                float tn = max(max(tmin.x, tmin.y), tmin.z);
                float tf = min(min(tmax.x, tmax.y), tmax.z);
                if (tn <= tf && tn > 0.0 && tn < t)
                {
                    t = tn;
                    h = p + d * t;
                    float3 wood = lerp(float3(0.07, 0.05, 0.04), float3(0.12, 0.12, 0.13), r5);
                    albedo = tn == tmin.y ? wood * 1.6 : wood;                  // the top catches more light
                }

                // Light: the lamp under the ceiling's middle, softly falling off; unlit rooms only get the daylight,
                // darker towards the back.
                float3 lampPos = float3(0.0, yc - 0.05, -depth * 0.45);
                float3 toLamp = h - lampPos;
                float fall = 1.0 / (1.0 + 0.09 * dot(toLamp, toLamp));
                float back = saturate(1.0 + h.z / depth);
                float3 light = ambient * lerp(0.45, 1.0, back) * float3(0.95, 1.0, 1.05);
                if (lit) light += lamp * gain * (0.12 + 0.8 * fall);
                room = albedo * light;
                if (lit && t == ty && d.y > 0.0)
                {
                    float rr = length(h.xz - lampPos.xz);
                    if (officeRoom)
                    {
                        // Office ceilings: rows of panel lights.
                        float panel = step(frac(h.x / 1.2 + 0.25), 0.5) * step(frac(h.z / 1.8), 0.35);
                        room += lamp * gain * panel * 0.9;
                    }
                    else room += lamp * gain * exp(-rr * 6.0) * 2.0;
                }
            #endif

                // Blinds (30 %) or side curtains (30 %) on the glass.
                float kind = Hash11(seed * 7919.0 + 7.0);
                float coverRand = Hash11(seed * 7919.0 + 8.0);
                float3 inside = lit ? lamp * gain : float3(ambient, ambient, ambient);
                if (kind < 0.3)
                {
                    float lowered = H * 0.5 - lerp(0.25, 1.0, coverRand) * H;
                    if (p.y > lowered)
                    {
                        float slat = StripeCover(slats, slatWidth);
                        float3 blind = float3(0.55, 0.53, 0.48) * inside * (lit ? 0.45 : 0.8);
                        room = lerp(room, blind, slat);
                    }
                }
                else if (kind < 0.6)
                {
                    float side = abs(p.x) - 0.3 * W;
                    if (side > 0.0)
                    {
                        float3 fabric = lerp(float3(0.45, 0.40, 0.33), float3(0.30, 0.12, 0.10), step(0.6, coverRand));
                        float folds = 0.85 + 0.15 * sin(p.x * 25.0);
                        room = fabric * folds * (lit ? lamp * gain * 0.6 : float3(ambient, ambient, ambient));
                    }
                }

                // Curtain-wall mullions every 1.5 m.
                if (office > 0.75)
                {
                    frameMask = max(frameMask, 1.0 - smoothstep(0.035 - mullionAa, 0.035 + mullionAa, mullion));
                }
                // Glazing bars: sash windows a meeting rail and a bar down each sash; rooms by seed a transom, a mullion.
                float barX = abs(p.x), barAaX = max(fwidth(p.x), 1e-4);
                float rail = 0.0, bar = 0.0;
                if (abs(office - 0.25) < 0.1)
                {
                    rail = 1.0 - smoothstep(0.025 - barAaX, 0.025 + barAaX, abs(p.y));
                    bar = 1.0 - smoothstep(0.015 - barAaX, 0.015 + barAaX, barX);
                }
                else if (office < 0.1)
                {
                    float rb = Hash11(seed * 7919.0 + 9.0);
                    float transom = p.y - 0.25 * H;                              // 75 % of the height
                    if (rb < 0.35) rail = 1.0 - smoothstep(0.022 - barAaX, 0.022 + barAaX, abs(transom));
                    if (Hash11(seed * 7919.0 + 10.0) < 0.25) bar = 1.0 - smoothstep(0.025 - barAaX, 0.025 + barAaX, barX);
                }
                frameMask = max(frameMask, max(rail, bar));

                // Glass (F0 0.04): each pane is slightly tilted (up to 0.6 deg) and has its own roughness (0.02-0.10),
                // so a facade's reflections break up from pane to pane; a faint second image 0.6 deg off is the inner
                // pane of the double glazing. _Roughness scales the per-pane value (0.05 = as seeded).
                float g0 = Hash11(seed * 7919.0 + 11.0), g1 = Hash11(seed * 7919.0 + 12.0), g2 = Hash11(seed * 7919.0 + 13.0);
                float2 tilt = float2(g0 - 0.5, g1 - 0.5);
                tilt *= 0.0105 / max(length(tilt), 0.5);                        // tan(0.6 deg), at most
                float3 Ng = normalize(N + T * tilt.x + B * tilt.y);
                float ndv = saturate(dot(Ng, -rd));
                float fresnel = 0.04 + 0.96 * pow(1.0 - ndv, 5.0);
                float fresnel2 = 0.03 + 0.97 * pow(1.0 - ndv, 5.0);
                half perceptual = (half)saturate(lerp(0.02, 0.10, g2) * _Roughness * 20.0);
                half mip = perceptual * (1.7 - 0.7 * perceptual) * 6.0;   // URP's PerceptualRoughnessToMipmapLevel
                float3 reflected = reflect(rd, Ng);
                float3 reflected2 = reflect(rd, normalize(Ng + B * 0.0105));
                half3 sky = DecodeHDREnvironment(SAMPLE_TEXTURECUBE_LOD(unity_SpecCube0, samplerunity_SpecCube0, reflected, mip), unity_SpecCube0_HDR);
                half3 sky2 = DecodeHDREnvironment(SAMPLE_TEXTURECUBE_LOD(unity_SpecCube0, samplerunity_SpecCube0, reflected2, mip + 0.5), unity_SpecCube0_HDR);
                float nightReflect = lerp(0.25, 1.0, daylight);
                float3 colour = room * _GlassTint.rgb * (1.0 - fresnel - fresnel2) + (sky * fresnel + sky2 * fresnel2) * nightReflect;
                colour *= 1.0 - 0.6 * saturate(shadowLine - frameMask);
                colour = lerp(colour, frame, frameMask);
                colour = edgeFace ? frame : max(colour, 0.0);
                return half4(MixFog(colour, i.uvFog.z), 1);
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode"="DepthOnly" }
            ZWrite On
            ColorMask R

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #pragma multi_compile _ UNITY_SINGLE_PASS_STEREO STEREO_INSTANCING_ON STEREO_MULTIVIEW_ON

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

            Varyings vert(Attributes v)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                return o;
            }

            half frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                return 0;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode"="DepthNormals" }
            ZWrite On

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #pragma multi_compile _ UNITY_SINGLE_PASS_STEREO STEREO_INSTANCING_ON STEREO_MULTIVIEW_ON
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 normalWS : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
            #if defined(_GBUFFER_NORMALS_OCT)
                float3 n = normalize(i.normalWS);
                float2 oct = PackNormalOctQuadEncode(n);
                return half4(PackFloat2To888(saturate(oct * 0.5 + 0.5)), 0.0);
            #else
                return half4(NormalizeNormalPerPixel(i.normalWS), 0.0);
            #endif
            }
            ENDHLSL
        }
    }
    Fallback Off
}
