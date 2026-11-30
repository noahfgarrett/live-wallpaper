// Sways the photo's own pixels inside each wind region (docs/effects-model.md, "Wind").
// Resources: the photo at t0, the wind mask at t1 and the wind field at t2; the constants at b1 (WindMotion.hlsli).

Texture2D image : register(t0);
SamplerState linearClamp : register(s0);

uint Hash(uint x)
{
    x ^= x >> 16;
    x *= 0x7feb352du;
    x ^= x >> 15;
    x *= 0x846ca68bu;
    x ^= x >> 16;
    return x;
}

float Rnd(uint id, uint k)
{
    return float(Hash(id * 0x9e3779b9u + k * 0x85ebca6bu) & 0xffffffu) / 16777216.0;
}

uint Cell(float2 c)
{
    return Hash(uint(int(c.x) + 32768) * 0x10001u ^ Hash(uint(int(c.y) + 32768)));
}

float H2(float2 c)
{
    return Rnd(Cell(c), 0u);
}

float Noise(float2 p)
{
    float2 i = floor(p);
    float2 f = frac(p);
    f = f * f * (3.0 - 2.0 * f);
    return lerp(lerp(H2(i), H2(i + float2(1, 0)), f.x), lerp(H2(i + float2(0, 1)), H2(i + float2(1, 1)), f.x), f.y);
}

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
