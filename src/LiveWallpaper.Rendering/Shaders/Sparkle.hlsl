// Brief star-shaped glints on the bright parts of the photo (docs/effects-model.md, "Sparkle"): a full-screen triangle,
// additive. Each pixel sums the glints of its own cell and its 8 neighbours.
// Resources: the frame constants at b0, the photo at t0, the sparkle region mask at t1 and the sampler at s0.

// Field for field the same as LiveWallpaper.Core.Sparkle.SparkleFrameConstants (byte offsets on the right).
cbuffer Frame : register(b0)
{
    float4 imageDest;   // 0: where the photo texture is drawn, in target pixels
    float2 resolution;  // 16
    float timePhase;    // 24: elapsed time in [0, 1) of the period
    float scale;        // 28: target height / 1080
    float amount;       // 32: in [0, 1]
    float intensity;    // 36: brightness / 100 × 1.2
    uint noRegions;     // 40: 1 when there are no sparkle regions, so glints land everywhere
    float padding;      // 44
};

Texture2D image : register(t0);
Texture2D regionMask : register(t1);
SamplerState linearClamp : register(s0);

#include "Noise.hlsli"

static const float Period = 3600.0;              // SparkleClock.PeriodSeconds
static const float Pi = 3.14159265;
static const float CellPx = 12.0;
static const float FireChance = 0.35;            // a glint fires in a cycle when Rnd < amount × this
static const float2 CycleSeconds = float2(2.0, 6.0);
static const float2 GlintSeconds = float2(0.18, 0.40);
static const float2 CorePx = float2(0.8, 2.0);
static const float2 ArmPx = float2(4.0, 9.0);
static const float ArmHalfWidthPx = 0.6;
static const float StarGain = 1.0;
static const float2 Gate = float2(0.45, 0.75);   // smoothstep on the photo's luminance at the glint centre
static const float3 Rec709 = float3(0.2126, 0.7152, 0.0722);
static const float3 Tint = float3(0.92, 0.96, 1.0);
static const float TintPhoto = 0.3;
static const float MinVisible = 0.002;

float3 Img(float2 px)
{
    return image.SampleLevel(linearClamp, (px - imageDest.xy) / imageDest.zw, 0).rgb;
}

// The region mask at px (inverted already when the regions are); 1 everywhere when there are no regions.
float MaskAt(float2 px)
{
    if (noRegions != 0u)
    {
        return 1.0;
    }
    return regionMask.SampleLevel(linearClamp, px / resolution, 0).r;
}

float4 VSMain(uint id : SV_VertexID) : SV_Position
{
    float2 p = float2(float((id << 1) & 2u), float(id & 2u));
    return float4(p * 2.0 - 1.0, 0.0, 1.0);
}

float4 PSMain(float4 position : SV_Position) : SV_Target
{
    float2 px = position.xy;
    // Glints stay on the photo.
    float2 uv = (px - imageDest.xy) / imageDest.zw;
    if (any(uv < 0.0) || any(uv > 1.0))
    {
        discard;
    }
    float cellPx = CellPx * scale;
    float2 c0 = floor(px / cellPx);
    float threshold = amount * FireChance;
    float sw2 = ArmHalfWidthPx * scale * ArmHalfWidthPx * scale;
    float3 sum = float3(0.0, 0.0, 0.0);
    for (int j = -1; j <= 1; j++)
    {
        for (int i = -1; i <= 1; i++)
        {
            float2 c = c0 + float2(i, j);
            uint id = Cell(c);

            // Whole cycles per period, so the time phase wraps cleanly; each cycle holds at most one glint.
            float n = max(1.0, round(Period / lerp(CycleSeconds.x, CycleSeconds.y, Rnd(id, 0u))));
            float tq = Period / n;
            float cyc = timePhase * n;
            float k = floor(cyc);
            float u = cyc - k;
            if (k >= n)
            {
                // timePhase * n can round up to n in float; that is the start of cycle 0.
                k = 0.0;
            }
            uint h = Hash(id ^ (uint(k) * 0x9e3779b9u + 0x632be5abu));
            if (Rnd(h, 1u) >= threshold)
            {
                continue;
            }
            float len = lerp(GlintSeconds.x, GlintSeconds.y, Rnd(h, 2u));
            float tt = u * tq - Rnd(h, 3u) * max(0.0, tq - len);
            if (tt <= 0.0 || tt >= len)
            {
                continue;
            }
            float a = sin(Pi * tt / len);
            a *= a;

            float2 centre = (c + float2(Rnd(h, 4u), Rnd(h, 5u))) * cellPx;
            float3 photo = Img(centre);
            float gate = smoothstep(Gate.x, Gate.y, dot(photo, Rec709)) * MaskAt(centre);
            if (gate <= 0.0)
            {
                continue;
            }

            float2 d = px - centre;
            if (Rnd(h, 6u) < 0.5)
            {
                d = float2(d.x + d.y, d.y - d.x) * 0.70710678;
            }
            float rc = lerp(CorePx.x, CorePx.y, Rnd(h, 7u)) * scale;
            float arm = lerp(ArmPx.x, ArmPx.y, Rnd(h, 8u)) * scale;
            float ax = max(0.0, 1.0 - abs(d.x) / arm);
            float ay = max(0.0, 1.0 - abs(d.y) / arm);
            float star = exp(-d.y * d.y / sw2) * ax * ax + exp(-d.x * d.x / sw2) * ay * ay;
            float core = exp(-dot(d, d) / (rc * rc));
            float3 colour = lerp(Tint, photo, TintPhoto);
            sum += colour * (core + StarGain * star) * a * gate;
        }
    }
    sum *= intensity;
    if (max(sum.r, max(sum.g, sum.b)) < MinVisible)
    {
        discard;
    }
    // Additive (ONE, ONE) with alpha 0: never darker than the photo, and the target's alpha is untouched.
    return float4(sum, 0.0);
}
