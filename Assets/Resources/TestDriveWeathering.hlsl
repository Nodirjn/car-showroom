// Aurelle: weathering and wetness for the city's surfaces, shared by 'Aurelle/World Box Lit' (TestDriveWorldLit.shader)
// and 'Aurelle/Kit Lit' (TestDriveKitLit.shader).
// Include it after LitInput.hlsl: it defines AurelleWeather and, with AURELLE_WORLD_BOX_PAINT, the road paint sampler.
// The forward fragment that calls it, AurelleLitFragment (URP 17.3's LitPassFragment with one call to AurelleWeather
// after the surface data), sits in TestDriveWorldBox.hlsl, included after LitForwardPass.hlsl (Unity's shader
// preprocessor includes a guarded file only once per pass, so this file cannot carry it).
//
// Per material (reused fields of the untouched UnityPerMaterial CBUFFER, unused by Lit):
//   _ClearCoatMask       weathering amount, 0..1 (base grime, contact AO, streaks, ageing of up-facing surfaces)
//   _ClearCoatSmoothness how wettable the surface is, 0..1 (damp sheen and puddles at night)
// Globals (TestDriveSurfaceFx):
//   _TestDriveMacroNoise  grey fbm (MacroNoise.png, mean 0.5, about +-0.12 linear), wrap repeat
//   _TestDriveLeakMask    streak mask from ambientCG Leaking016A, wrap repeat (R = streak)
//   _TestDriveWetness     0 dry .. 1 after rain
//   _TestDriveSurfaceFx   1 once the two textures are bound; 0 makes the macro noise a flat mid grey and drops the
//                         streaks, so an unset texture changes nothing
// Cost over URP Lit: two macro noise fetches, one leak fetch on weathered walls only (dynamic branch, coherent per
// face), about 30 ALU. The road paint path (World Box Lit, alpha clip) adds one macro fetch and a hash.
#ifndef AURELLE_WEATHERING_INCLUDED
#define AURELLE_WEATHERING_INCLUDED

TEXTURE2D(_TestDriveMacroNoise);
SAMPLER(sampler_TestDriveMacroNoise);
TEXTURE2D(_TestDriveLeakMask);
SAMPLER(sampler_TestDriveLeakMask);
float _TestDriveWetness;
float _TestDriveSurfaceFx;

// Macro noise at a world position: x = 1/37 m scale, y = 1/11 m scale, both remapped to about 0..1 (0.5 when unset).
half2 AurelleMacroNoise(float3 positionWS, half3 n)
{
    // Floors and roofs use the ground plane; walls run along x + z (one of them is constant on an axis-aligned wall).
    float2 p = abs(n.y) > 0.5 ? positionWS.xz : float2(positionWS.x + positionWS.z, positionWS.y);
    half a = SAMPLE_TEXTURE2D(_TestDriveMacroNoise, sampler_TestDriveMacroNoise, p * (1.0 / 37.0)).r;
    half b = SAMPLE_TEXTURE2D(_TestDriveMacroNoise, sampler_TestDriveMacroNoise, p * (1.0 / 11.0) + float2(0.37, 0.61)).r;
    half k = 4.0 * (half)_TestDriveSurfaceFx;
    return saturate(half2(0.5, 0.5) + (half2(a, b) - 0.5) * k);
}

void AurelleWeather(inout SurfaceData s, float3 positionWS, float3 normalWS, half amount, half wettable)
{
    half3 n = (half3)normalize(normalWS);
    half2 macro = AurelleMacroNoise(positionWS, n);
    half noise = macro.x * 0.6 + macro.y * 0.4;

    // Macro variation: value +-8 %, hue +-3 % (a warm/cool swing between the two scales).
    half hue = 0.06 * (macro.x - macro.y);
    s.albedo *= (1.0 + 0.16 * (noise - 0.5)) * half3(1.0 + hue, 1.0, 1.0 - hue);

    float y = positionWS.y;
    half wall = abs(n.y) < 0.5 ? amount : 0.0;
    UNITY_BRANCH
    if (wall > 0.0)
    {
        // Ground grime and contact AO at the foot of the wall.
        half g = (1.0 - smoothstep(0.0, 1.4, y)) * (0.55 + 0.45 * noise) * wall;
        s.albedo = lerp(s.albedo, s.albedo * half3(0.55, 0.52, 0.48), g);
        s.occlusion *= lerp(1.0, 0.6, (1.0 - smoothstep(0.0, 0.9, y)) * wall);

        // Streaks: u along the wall (the world-box axis of the facing) / 2.4 m, v = height / 6 m.
        float u = abs(n.x) > abs(n.z) ? positionWS.z : positionWS.x;
        half leak = SAMPLE_TEXTURE2D(_TestDriveLeakMask, sampler_TestDriveLeakMask, float2(u * (1.0 / 2.4), y * (1.0 / 6.0))).r;
        half k = 0.35 * wall * (0.5 + noise) * leak * (half)_TestDriveSurfaceFx;
        half lum = dot(s.albedo, half3(0.2126, 0.7152, 0.0722));
        s.albedo = lerp(s.albedo, lum.xxx * 0.6, k);
    }

    if (n.y > 0.5)
    {
        // Ageing of up-facing surfaces.
        s.albedo *= lerp(1.0, 0.9, amount * noise);
        // Wetness: a damp sheen everywhere, puddles where the 11 m noise is high.
        half wet = (half)_TestDriveWetness * wettable * (n.y > 0.7 ? 1.0 : 0.0);
        half damp = wet * 0.6;
        half w = wet * smoothstep(0.55, 0.75, macro.y);
        s.albedo *= lerp(1.0, 0.55, max(0.5 * damp, w));
        s.smoothness = max(lerp(s.smoothness, 0.55, damp), lerp(s.smoothness, 0.9, w));
        s.normalTS = normalize(lerp(s.normalTS, half3(0.0, 0.0, 1.0), w));
    }
}

#if defined(AURELLE_WORLD_BOX_PAINT)
// Road paint (World Box Lit, alpha-clip path): the wear texture rotated by 31 deg and offset per 1.9 m cell, so
// neighbouring stripes do not carry the same chips; the wear density scales with the macro noise (0.6..1.4).
// It replaces SampleAlbedoAlpha in every pass of World Box Lit (forward, depth, depth normals, shadow), so the
// cut-out is the same in all of them. The world position comes back from the world-box UV (floors: uv = xz * scale +
// offset), so the depth passes need no extra interpolator. Opaque variants sample as URP does.
half4 AurellePaintAlbedoAlpha(float2 uv, TEXTURE2D_PARAM(albedoAlphaMap, sampler_albedoAlphaMap))
{
#if defined(_ALPHATEST_ON)
    float2 scale = _BaseMap_ST.xy;
    float2 p = (uv - _BaseMap_ST.zw) / scale; // world metres (the material's scale is never 0)
    float2 cell = floor(p * (1.0 / 1.9));
    float2 h = frac(sin(float2(dot(cell, float2(127.1, 311.7)), dot(cell, float2(269.5, 183.3)))) * 43758.5453);
    const float c = 0.8571673, s = 0.5150381; // cos, sin 31 deg
    float2 r = float2(c * p.x - s * p.y, s * p.x + c * p.y) * scale;
    half2 macro = AurelleMacroNoise(float3(p.x, 0.0, p.y), half3(0.0, 1.0, 0.0));
    half density = 0.6 + 0.8 * macro.y;
    // Gradients of the continuous UV: no mip seam along the cell edges where the offset jumps.
    half4 a = SAMPLE_TEXTURE2D_GRAD(albedoAlphaMap, sampler_albedoAlphaMap, r + h * 7.0, ddx(r), ddy(r));
    a.a = saturate(a.a + (1.0 - density) * 0.3);
    return a;
#else
    return half4(SAMPLE_TEXTURE2D(albedoAlphaMap, sampler_albedoAlphaMap, uv));
#endif
}
#define SampleAlbedoAlpha AurellePaintAlbedoAlpha
#endif

#endif // AURELLE_WEATHERING_INCLUDED
