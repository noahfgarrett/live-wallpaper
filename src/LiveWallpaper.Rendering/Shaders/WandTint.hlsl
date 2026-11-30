// Tints the pixels the magic wand grabbed over the preview. One quad covers the image; the mask is an R8 texture
// sampled with linear filtering; a pixel inside the grab with a neighbour one target pixel away outside it gets a brighter 1-px edge that reads on snow and on dark needles.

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
    float mask = grabMask.SampleLevel(maskSampler, input.uv, 0);
    float2 step = 1.0 / bounds.zw; // one target pixel in mask UV
    float neighbours = min(min(grabMask.SampleLevel(maskSampler, input.uv + float2(step.x, 0.0), 0),
                               grabMask.SampleLevel(maskSampler, input.uv - float2(step.x, 0.0), 0)),
                           min(grabMask.SampleLevel(maskSampler, input.uv + float2(0.0, step.y), 0),
                               grabMask.SampleLevel(maskSampler, input.uv - float2(0.0, step.y), 0)));
    bool isEdge = mask >= 0.5 && neighbours < 0.5;

    float alpha = isEdge ? 0.9 : tint.a * mask;
    float3 colour = isEdge ? lerp(tint.rgb, float3(1.0, 1.0, 1.0), 0.5) : tint.rgb;
    return float4(colour * alpha, alpha); // premultiplied, for BlendDescription.AlphaBlend
}
