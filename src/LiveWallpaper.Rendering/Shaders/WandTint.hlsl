// Tints the pixels the magic wand grabbed over the preview. One quad covers the image; the mask is an R8 texture
// sampled with linear filtering, so its gradient gives a 1-px brighter edge that reads on snow and on dark needles.

cbuffer Tint : register(b0)
{
    float4 bounds;     // image rectangle in target pixels: x, y, width, height
    float4 tint;       // rgb tint colour, a = opacity
    float2 resolution; // target size in pixels
    float2 padding;
};

Texture2D<float> grabMask : register(t0);
SamplerState maskSampler : register(s0);

struct VSOut
{
    float4 position : SV_Position;
    float2 uv : TEXCOORD0;
};

VSOut VSMain(uint vertexId : SV_VertexID)
{
    float2 corner = float2(float(vertexId & 1u), float(vertexId >> 1u));
    float2 px = bounds.xy + corner * bounds.zw;

    VSOut o;
    o.position = float4(px.x / resolution.x * 2.0 - 1.0, 1.0 - px.y / resolution.y * 2.0, 0.0, 1.0);
    o.uv = corner;
    return o;
}

float4 PSMain(VSOut input) : SV_Target
{
    float mask = grabMask.Sample(maskSampler, input.uv);
    float edge = saturate(fwidth(mask) * 2.0);
    float alpha = max(tint.a * mask, edge * 0.9);
    float3 colour = lerp(tint.rgb, float3(1.0, 1.0, 1.0), edge);
    return float4(colour, alpha); // straight alpha
}
