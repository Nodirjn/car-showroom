// Lens glare of a car's lamps: one small camera-facing sprite per lamp (head left/right, rear left/right), all four
// in one shared mesh so a whole street of cars draws as a few instanced batches. Per instance (a car) the lamps'
// centres in car space, their colour x intensity and size, and the player car's own hide box come in through a
// MaterialPropertyBlock. Each sprite is billboarded about its lamp centre in view space and pulled up to 0.3 m towards
// the eye, so the car's own lens and bodywork never clip the halo; its size never drops below 2.5 mm per metre of
// distance, so a far lamp stays a point instead of vanishing. Head lamps fade with the square of their facing and
// add a soft horizontal streak; rear lamps fade over a wider angle. Additive, depth tested, no depth write.
// Single-pass instanced and multiview variants for Meta Quest.
Shader "Hidden/Aurelle/Test Drive Glare"
{
    Properties
    {
        [HideInInspector] _Pos0 ("Head left centre", Vector) = (0,0,0,0)
        [HideInInspector] _Pos1 ("Head right centre", Vector) = (0,0,0,0)
        [HideInInspector] _Pos2 ("Rear left centre", Vector) = (0,0,0,0)
        [HideInInspector] _Pos3 ("Rear right centre", Vector) = (0,0,0,0)
        [HideInInspector] _Col0 ("Head left colour", Vector) = (0,0,0,0)
        [HideInInspector] _Col1 ("Head right colour", Vector) = (0,0,0,0)
        [HideInInspector] _Col2 ("Rear left colour", Vector) = (0,0,0,0)
        [HideInInspector] _Col3 ("Rear right colour", Vector) = (0,0,0,0)
        [HideInInspector] _Hide ("Hide box (half width, half length, height, on)", Vector) = (0,0,0,0)
    }

    SubShader
    {
        Tags { "Queue"="Transparent+25" "IgnoreProjector"="True" "RenderType"="Transparent" }
        Lighting Off Cull Off ZWrite Off ZTest LEqual
        Blend One One

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #pragma multi_compile _ UNITY_SINGLE_PASS_STEREO STEREO_INSTANCING_ON STEREO_MULTIVIEW_ON
            #include "UnityCG.cginc"

            struct appdata_t
            {
                float4 vertex : POSITION;
                float4 texcoord : TEXCOORD0;   // xy: corner (-1..1); z: lamp slot 0..3; w: 1 head lamp, 0 rear lamp
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 vertex : SV_POSITION;
                float3 uv : TEXCOORD0;         // xy: corner; z: head lamp
                float3 colour : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            UNITY_INSTANCING_BUFFER_START(GlareProps)
                UNITY_DEFINE_INSTANCED_PROP(float4, _Pos0)
                UNITY_DEFINE_INSTANCED_PROP(float4, _Pos1)
                UNITY_DEFINE_INSTANCED_PROP(float4, _Pos2)
                UNITY_DEFINE_INSTANCED_PROP(float4, _Pos3)
                UNITY_DEFINE_INSTANCED_PROP(float4, _Col0)
                UNITY_DEFINE_INSTANCED_PROP(float4, _Col1)
                UNITY_DEFINE_INSTANCED_PROP(float4, _Col2)
                UNITY_DEFINE_INSTANCED_PROP(float4, _Col3)
                UNITY_DEFINE_INSTANCED_PROP(float4, _Hide)
            UNITY_INSTANCING_BUFFER_END(GlareProps)

            v2f vert (appdata_t v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                float slot = v.texcoord.z;
                float4 pos, col;
                if (slot < 0.5)      { pos = UNITY_ACCESS_INSTANCED_PROP(GlareProps, _Pos0); col = UNITY_ACCESS_INSTANCED_PROP(GlareProps, _Col0); }
                else if (slot < 1.5) { pos = UNITY_ACCESS_INSTANCED_PROP(GlareProps, _Pos1); col = UNITY_ACCESS_INSTANCED_PROP(GlareProps, _Col1); }
                else if (slot < 2.5) { pos = UNITY_ACCESS_INSTANCED_PROP(GlareProps, _Pos2); col = UNITY_ACCESS_INSTANCED_PROP(GlareProps, _Col2); }
                else                 { pos = UNITY_ACCESS_INSTANCED_PROP(GlareProps, _Pos3); col = UNITY_ACCESS_INSTANCED_PROP(GlareProps, _Col3); }
                float4 hide = UNITY_ACCESS_INSTANCED_PROP(GlareProps, _Hide);
                float head = v.texcoord.w;

                float3 centre = mul(unity_ObjectToWorld, float4(pos.xyz, 1.0)).xyz;
                float3 toEye = _WorldSpaceCameraPos.xyz - centre;
                float dist = max(length(toEye), 1e-4);
                float3 dirEye = toEye / dist;

                // Facing: the lamp looks along the car's +Z (head) or -Z (rear).
                float3 axis = normalize(mul((float3x3)unity_ObjectToWorld, float3(0.0, 0.0, head > 0.5 ? 1.0 : -1.0)));
                float f = dot(axis, dirEye);
                float facing = head > 0.5 ? saturate(f) * saturate(f) : smoothstep(-0.1, 0.5, f);
                float near = saturate((dist - 0.5) / 1.0);

                // The player car's own lamps vanish while the camera sits inside its body (the driver's seat in VR).
                float3 eyeCar = mul(unity_WorldToObject, float4(_WorldSpaceCameraPos.xyz, 1.0)).xyz;
                float inside = (hide.w > 0.5 && abs(eyeCar.x) < hide.x && abs(eyeCar.z) < hide.y && eyeCar.y < hide.z) ? 1.0 : 0.0;

                float gain = facing * near * (1.0 - inside);
                float size = col.w > 0.0 && gain > 0.0 ? max(col.w, dist * 0.0025) : 0.0;

                float3 pulled = centre + dirEye * min(0.3, max(dist - 0.2, 0.0));
                float4 view = mul(UNITY_MATRIX_V, float4(pulled, 1.0));
                view.xy += v.texcoord.xy * (0.5 * size);
                o.vertex = mul(UNITY_MATRIX_P, view);
                o.uv = float3(v.texcoord.xy, head);
                o.colour = col.rgb * gain;
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                float2 p = i.uv.xy;
                float r = length(p);
                float core = exp(-60.0 * r * r);
                float halo = 0.3 * exp(-6.0 * r);
                float streak = i.uv.z > 0.5 ? exp(-40.0 * abs(p.y)) * exp(-3.0 * abs(p.x)) * 0.15 : 0.0;
                float rim = saturate((1.0 - r) * 4.0);      // no square edge at the sprite's border
                return fixed4(i.colour * (core + (halo + streak) * rim), 0.0);
            }
            ENDCG
        }
    }
}
