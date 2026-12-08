// The wet road's light streaks at night (TestDriveStreetLights): the reflection of every lamp head and lit shop front
// on a damp road, one quad each, all in one mesh. Every corner of a quad sits on the road below its light; the vertex
// shader lays it on the road along the line from that point towards the camera (GetCameraPositionWS, so each eye gets
// its own in single-pass stereo), from the light's foot to a little past the point where the light's mirror image
// (the light mirrored across the road plane) is seen: that point lies at eye / (eye + height) of the way from the
// camera, so a lamp's streak reaches as far below the horizon as the lamp stands above it, as on a real wet road.
// The fragment shader puts the brightness where the mirror image is (by the angle below the horizon: a short fall
// towards the camera, a long one towards the foot) and narrows it across. uv: across -1..1, along 0 (foot) .. 1;
// uv1: the light's half width and its height above the road (m). Strength = _TestDriveWetness x
// (1 - _TestDriveDaylight) x _Strength x _Tint, the colour the vertex colour's (the lamp's colour temperature), its
// alpha a weight. Blended by max (the brighter of the road and the streak, so crossing streaks never pile up), depth
// tested, never written, pulled slightly towards the camera so it does not flicker against the road; fogged to black.
// Single-pass instanced and multiview variants for Meta Quest.
Shader "Hidden/Aurelle/Test Drive Wet Streak"
{
    Properties
    {
        _Tint ("Colour (linear)", Vector) = (1, 1, 1, 1)
        _Strength ("Strength", Float) = 1
    }

    SubShader
    {
        Tags { "Queue"="Transparent+19" "IgnoreProjector"="True" "RenderType"="Transparent" "RenderPipeline"="UniversalPipeline" }
        Cull Off ZWrite Off ZTest LEqual
        // The brighter of the road and the streak: streaks that cross (a row of lamps in line) never pile up to white.
        BlendOp Max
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

            CBUFFER_START(UnityPerMaterial)
            float4 _Tint;
            float _Strength;
            CBUFFER_END

            float _TestDriveWetness;
            float _TestDriveDaylight;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                float2 size : TEXCOORD1;
                half4 colour : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                half4 colour : COLOR;
                float3 positionWS : TEXCOORD1;
                // x: the mirror image's angle below the horizon (radians), y: the fade with the light's distance, z: fog
                float3 mirror : TEXCOORD2;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float3 foot = TransformObjectToWorld(v.positionOS.xyz);
                float3 camera = GetCameraPositionWS();
                float eye = max(camera.y - foot.y, 0.3);
                float height = max(v.size.y, 0.3);
                float2 toFoot = foot.xz - camera.xz;
                float distance = max(length(toFoot), 0.5);
                float2 along = toFoot / distance;
                float2 side = float2(-along.y, along.x);
                // The mirror point, and the streak from the foot to a little past it (towards the camera).
                float mirrorAt = distance * eye / (eye + height);
                float nearEnd = max(mirrorAt * 0.45, 0.6);
                float s = lerp(distance, nearEnd, v.uv.y);
                // As wide as the light at its foot, narrowing towards the camera (about 1 degree either side).
                float halfWidth = s * max(0.018, v.size.x / distance);
                float2 xz = camera.xz + along * s + side * (v.uv.x * halfWidth);
                float3 p = float3(xz.x, foot.y, xz.y);
                o.positionWS = p;
                o.positionCS = TransformWorldToHClip(p);
                // Only lights within about 70 m leave a streak (fading out from 50 m): a damp road is no mirror, and a
                // row of far lamps would otherwise pile its streaks up near the camera.
                float reach = saturate((70.0 - distance) / 20.0);
                float strength = _TestDriveWetness * (1.0 - _TestDriveDaylight) * reach;
                if (strength <= 0.001) o.positionCS = float4(2.0, 2.0, 2.0, 1.0);   // dry or too far: dropped before rasterising
                o.uv = v.uv;
                o.colour = v.colour;
                // Fogged by the light's own distance (the reflected light travels at least that far).
                o.mirror = float3(atan2(eye + height, distance), reach, ComputeFogFactor(TransformWorldToHClip(foot).z));
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float3 camera = GetCameraPositionWS();
                float eye = max(camera.y - i.positionWS.y, 0.3);
                float distance = max(length(i.positionWS.xz - camera.xz), 0.05);
                // This point's angle below the horizon against the mirror image's: brightest there, falling fast
                // towards the camera and slowly towards the light's foot (a damp road's long, soft streak).
                float angle = atan2(eye, distance);
                float mirrorAngle = i.mirror.x;
                float delta = angle - mirrorAngle;
                // (a near lamp's streak is no longer than about 4 degrees towards the camera and 8 towards the foot)
                float sigma = (delta > 0.0 ? min(mirrorAngle * 0.28, 0.07) : min(mirrorAngle * 0.55, 0.14)) + 0.004;
                float glow = exp(-(delta * delta) / (sigma * sigma));
                float across = i.uv.x;
                float a = exp(-across * across * 2.5);
                // No hard ends: fade in over the first and last few percent of the quad.
                float ends = smoothstep(0.0, 0.04, i.uv.y) * (1.0 - smoothstep(0.85, 1.0, i.uv.y));
                float strength = _TestDriveWetness * (1.0 - _TestDriveDaylight) * _Strength * i.mirror.y;
                half3 colour = _Tint.rgb * i.colour.rgb * (a * glow * ends * i.colour.a * strength);
                colour = MixFogColor(colour, half3(0, 0, 0), i.mirror.z);
                return half4(colour, 0);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
