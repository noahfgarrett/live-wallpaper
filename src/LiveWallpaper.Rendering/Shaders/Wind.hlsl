// Sways the photo's own pixels inside each wind region (docs/effects-model.md, "Wind").
// Resources: the photo at t0, the wind mask at t1 and the wind field at t2; the constants at b1 (WindMotion.hlsli).

Texture2D image : register(t0);
SamplerState linearClamp : register(s0);

#include "Noise.hlsli"
#include "WindMotion.hlsli"

// The photo at px, clamped to the displayed image: a region at the photo's edge never samples past it.
float3 Img(float2 px)
{
    float2 uv = saturate((px - windImageDest.xy) / windImageDest.zw);
    return image.SampleLevel(linearClamp, uv, 0).rgb;
}

float4 VSMain(uint id : SV_VertexID) : SV_Position
{
    float2 p = float2(float((id << 1) & 2u), float(id & 2u));
    return float4(p * 2.0 - 1.0, 0.0, 1.0);
}

float4 PSMain(float4 position : SV_Position) : SV_Target
{
    float2 px = position.xy;
    float2 uv = (px - windImageDest.xy) / windImageDest.zw;
    if (any(uv < 0.0) || any(uv > 1.0))
    {
        discard;
    }
    float4 field = WindFieldAt(px);
    if (field.z <= 0.0)
    {
        discard;
    }
    float weight = WindWeight(px, field);
    if (weight <= 0.0)
    {
        discard;
    }
    return float4(lerp(Img(px), Img(px - WindOffset(px)), weight), 1.0);
}
