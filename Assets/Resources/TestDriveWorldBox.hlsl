// Aurelle: world-space box mapping for 'Aurelle/World Box Lit' (TestDriveWorldLit.shader). Each vertex stage rewrites
// the base UV (texcoord0) and the tangent from the world position and the world normal, then calls URP Lit's own
// vertex function of that pass, so everything after it (lighting, shadows, fog, keywords) is URP Lit unchanged.
//
// Projection along the dominant axis of the world normal:
//   floor/roof (|n.y| largest): uv = (x, z),               tangent +X
//   wall facing +-X:            uv = (z * sign(n.x), y),   tangent (0, 0, sign(n.x))
//   wall facing +-Z:            uv = (-x * sign(n.z), y),  tangent (-sign(n.z), 0, 0)
// so u runs to the viewer's right on every wall (no mirrored text or bricks) and v runs up. The bitangent sign is -1
// for all three (cross(n, t) points down the wall / towards -Z on the floor), corrected for mirrored transforms.
// TRANSFORM_TEX applies _BaseMap_ST afterwards: its scale is 1 / the texture's size in metres. Coplanar faces that
// overlap (junctions, stacked boxes) get identical texels. Lightmap UVs (texcoord1) are left alone.
#ifndef AURELLE_WORLD_BOX_INCLUDED
#define AURELLE_WORLD_BOX_INCLUDED

void AurelleWorldBox(float3 positionOS, float3 normalOS, out float2 uv, out float4 tangentOS)
{
    float3 positionWS = TransformObjectToWorld(positionOS);
    float3 n = TransformObjectToWorldNormal(normalOS);
    float3 a = abs(n);
    float3 t;
    if (a.y >= max(a.x, a.z))
    {
        uv = positionWS.xz;
        t = float3(1.0, 0.0, 0.0);
    }
    else if (a.x >= a.z)
    {
        float s = n.x >= 0.0 ? 1.0 : -1.0;
        uv = float2(positionWS.z * s, positionWS.y);
        t = float3(0.0, 0.0, s);
    }
    else
    {
        float s = n.z >= 0.0 ? 1.0 : -1.0;
        uv = float2(-positionWS.x * s, positionWS.y);
        t = float3(-s, 0.0, 0.0);
    }
    // URP builds the bitangent as tangentOS.w * GetOddNegativeScale() * cross(n, t): cancel the mirror term so the
    // world bitangent always points along +v.
    tangentOS = float4(TransformWorldToObjectDir(t), -1.0 * GetOddNegativeScale());
}

#if defined(UNIVERSAL_FORWARD_LIT_PASS_INCLUDED) && !defined(AURELLE_WORLD_BOX_FORWARD)
#define AURELLE_WORLD_BOX_FORWARD
Varyings WorldBoxVertex(Attributes input)
{
    UNITY_SETUP_INSTANCE_ID(input); // the instance's matrices before reading them (URP's function repeats it)
    float2 uv;
    float4 tangentOS;
    AurelleWorldBox(input.positionOS.xyz, input.normalOS, uv, tangentOS);
    input.texcoord = uv;
    input.tangentOS = tangentOS;
    return LitPassVertex(input);
}
#endif

#if defined(UNIVERSAL_FORWARD_LIT_DEPTH_NORMALS_PASS_INCLUDED) && !defined(AURELLE_WORLD_BOX_DEPTH_NORMALS)
#define AURELLE_WORLD_BOX_DEPTH_NORMALS
Varyings WorldBoxDepthNormalsVertex(Attributes input)
{
    UNITY_SETUP_INSTANCE_ID(input);
    float2 uv;
    float4 tangentOS;
    AurelleWorldBox(input.positionOS.xyz, input.normal, uv, tangentOS);
    input.texcoord = uv;
    input.tangentOS = tangentOS;
    return DepthNormalsVertex(input);
}
#endif

#if defined(UNIVERSAL_SHADOW_CASTER_PASS_INCLUDED) && !defined(AURELLE_WORLD_BOX_SHADOW)
#define AURELLE_WORLD_BOX_SHADOW
// Only alpha-tested materials read the UV here; the same cut-out as the forward pass.
Varyings WorldBoxShadowVertex(Attributes input)
{
#if defined(_ALPHATEST_ON)
    UNITY_SETUP_INSTANCE_ID(input);
    float2 uv;
    float4 tangentOS;
    AurelleWorldBox(input.positionOS.xyz, input.normalOS, uv, tangentOS);
    input.texcoord = uv;
#endif
    return ShadowPassVertex(input);
}
#endif

#if defined(UNIVERSAL_DEPTH_ONLY_PASS_INCLUDED) && !defined(AURELLE_WORLD_BOX_DEPTH_ONLY)
#define AURELLE_WORLD_BOX_DEPTH_ONLY
// URP's depth-only Attributes carries no normal, so this pass reads its own vertex layout and hands URP's vertex
// function the world-mapped UV (needed for the alpha-tested cut-out to match the forward pass).
struct WorldBoxDepthOnlyAttributes
{
    float4 position     : POSITION;
    float3 normal       : NORMAL;
    float2 texcoord     : TEXCOORD0;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

Varyings WorldBoxDepthOnlyVertex(WorldBoxDepthOnlyAttributes input)
{
    UNITY_SETUP_INSTANCE_ID(input);
    Attributes a = (Attributes)0;
    UNITY_TRANSFER_INSTANCE_ID(input, a);
    a.position = input.position;
    a.texcoord = input.texcoord;
#if defined(_ALPHATEST_ON)
    float4 tangentOS;
    AurelleWorldBox(input.position.xyz, input.normal, a.texcoord, tangentOS);
#endif
    return DepthOnlyVertex(a);
}
#endif

#endif // AURELLE_WORLD_BOX_INCLUDED
