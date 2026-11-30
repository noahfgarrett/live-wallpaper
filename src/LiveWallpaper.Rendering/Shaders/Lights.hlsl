// Twinkling string lights (docs/effects-model.md, "Lights"): one additive sprite per bulb, DrawInstanced(4, bulbCount).
// Resources (all in the vertex shader except b0, which the pixel shader reads too): the frame constants at b0, the
// bulbs at t0, and, when Wind drew this frame, the wind constants at b1, the wind mask at t1 and the field at t2
// (WindMotion.hlsli) with the sampler at s0.

// Field for field the same as LiveWallpaper.Core.Lights.LightsFrameConstants (byte offsets on the right).
cbuffer Frame : register(b0)
{
    float4 imageDest;    // 0: the whole displayed image, in target pixels
    float2 resolution;   // 16
    float twinklePhase;  // 24: the twinkle clock in [0, 1) of the period
    float timePhase;     // 28: unscaled time in [0, 1) of the period, for the shimmer
    float intensity;     // 32: in [0, 1]
    float rate;          // 36: twinkle-clock seconds per real second
    float windOn;        // 40: 1 when Wind drew this frame and its resources are bound
    float padding2;      // 44
};

// The same as LiveWallpaper.Core.Lights.LightInstance (32 bytes).
struct Bulb
{
    float x;       // 0: 0..1 of the image
    float y;       // 4
    float radius;  // 8: a fraction of the image height
    uint seed;     // 12
    float3 color;  // 16: the brightest channel is 1
    float padding; // 28
};

StructuredBuffer<Bulb> bulbs : register(t0);
SamplerState linearClamp : register(s0);

static const float TwoPi = 6.2831853;
static const float Period = 3600.0;         // LightsClock.PeriodSeconds
static const float BasePeriod = 9.0;        // LightsClock.BasePeriodSeconds
static const float2 PeriodJitter = float2(0.6, 1.4);
static const float Rise = 0.12;             // real seconds
static const float Decay = 0.35;            // real seconds
static const float2 ShimmerHz = float2(0.5, 1.5);
static const float Shimmer = 0.08;
static const float CoreBoost = 0.9;
static const float CoreGrow = 0.6;
static const float HaloRadius0 = 2.0;
static const float HaloRadiusGain = 5.0;
static const float HaloAmp = 0.35;
static const float HaloIdle = 0.15;
static const float MinRadiusPx = 0.75;

#include "Noise.hlsli"
#include "WindMotion.hlsli"

struct VSOut
{
    float4 position : SV_Position;
    float2 local : TEXCOORD0;                     // target pixels from the bulb centre
    nointerpolation float3 color : TEXCOORD1;
    nointerpolation float4 shape : TEXCOORD2;     // core radius, halo radius, core amplitude, halo amplitude
};

// The twinkle envelope over real seconds since a twinkle started: a smooth rise, then an exponential decay.
float Env(float e)
{
    if (e < 0.0)
    {
        return 0.0;
    }
    if (e < Rise)
    {
        float a = e / Rise;
        return a * a * (3.0 - 2.0 * a);
    }
    return exp(-(e - Rise) / Decay);
}

// Where the photo's content at rest point x0 shows under the wind. Wind.hlsl draws photo(px - WindOffset(px)), so it
// shows at the q that solves q = x0 + WindOffset(q); WindOffset(x0) alone misses it by about the offset times its
// gradient (several pixels at full sway). Three fixed-point steps, which converge while the gradient stays below 1,
// then two secant steps along the last step, which still converge fast where the gradient nears 1. The secant slope is
// clamped so a step can never run away: the residual's slope along the step is (gradient - 1), in [-2, -0.1].
float2 WindShownAt(float2 x0)
{
    float2 q = x0;
    float2 qPrev = x0;
    float2 rPrev = float2(0.0, 0.0);
    [unroll]
    for (int i = 0; i < 3; i++)
    {
        float2 r = x0 + WindOffset(q) - q;
        qPrev = q;
        rPrev = r;
        q += r;
    }
    [unroll]
    for (int j = 0; j < 2; j++)
    {
        float2 r = x0 + WindOffset(q) - q;
        float2 d = q - qPrev;
        float dd = dot(d, d);
        if (dd > 1e-6)
        {
            float slope = clamp(dot(r - rPrev, d) / dd, -2.0, -0.1);
            qPrev = q;
            rPrev = r;
            q -= r / slope;
        }
    }
    return q;
}

// Where in cycle k a bulb's twinkle starts, as a fraction of the cycle.
float CycleStart(uint id, uint k)
{
    return Rnd(Hash(id ^ (k * 0x27d4eb2du + 0x165667b1u)), 1u);
}

VSOut VSMain(uint vertexId : SV_VertexID, uint instance : SV_InstanceID)
{
    Bulb bulb = bulbs[instance];
    uint id = bulb.seed;

    // Twinkle: whole cycles per period, so the phase wraps cleanly; each cycle holds one twinkle.
    float n = max(1.0, round(Period / (BasePeriod * lerp(PeriodJitter.x, PeriodJitter.y, Rnd(id, 0u)))));
    float tq = Period / n;
    float c = twinklePhase * n;
    float k = floor(c);
    float u = c - k;
    if (k >= n)
    {
        // twinklePhase * n can round up to n in float; that is the start of cycle 0.
        k = 0.0;
    }
    // The tails of the two cycles before this one: at How often 100 the shortest cycle is 0.54 real seconds, so a
    // twinkle two cycles back can still be at Env 0.30 when this cycle starts; three back is at most 0.064.
    float kp = k > 0.0 ? k - 1.0 : n - 1.0;
    float kpp = kp > 0.0 ? kp - 1.0 : n - 1.0;
    float eCur = (u - CycleStart(id, uint(k))) * tq / rate;
    float ePrev = (u + 1.0 - CycleStart(id, uint(kp))) * tq / rate;
    float ePrev2 = (u + 2.0 - CycleStart(id, uint(kpp))) * tq / rate;
    float level = max(Env(eCur), max(Env(ePrev), Env(ePrev2)));

    // Shimmer: whole cycles per period, 0.5 to 1.5 Hz.
    float ns = max(1.0, round(Period * lerp(ShimmerHz.x, ShimmerHz.y, Rnd(id, 2u))));
    float sh = sin(TwoPi * (frac(timePhase * ns) + Rnd(id, 3u)));

    float2 centre = imageDest.xy + float2(bulb.x, bulb.y) * imageDest.zw;
    if (windOn > 0.5)
    {
        // The photo blends its displaced copy in by the weight where it shows, so the bulb moves that share of the way.
        float2 shown = WindShownAt(centre);
        centre += (shown - centre) * WindWeight(shown, WindFieldAt(shown));
    }

    float r = max(bulb.radius * imageDest.w, MinRadiusPx);
    float rc = r * (1.0 + CoreGrow * level);
    float rh = r * (HaloRadius0 + HaloRadiusGain * intensity);
    float coreAmp = CoreBoost * intensity * level + Shimmer * intensity * (1.0 + sh);
    float haloAmp = HaloAmp * intensity * (HaloIdle + (1.0 - HaloIdle) * level) * (1.0 + Shimmer * sh);
    float extent = max(1.6 * rh, 3.0 * rc) + 1.0;

    float2 corner = float2(float(vertexId & 1u), float(vertexId >> 1u)) * 2.0 - 1.0;
    float2 local = corner * extent;
    float2 px = centre + local;
    VSOut o;
    o.position = float4(px.x / resolution.x * 2.0 - 1.0, 1.0 - px.y / resolution.y * 2.0, 0.0, 1.0);
    o.local = local;
    o.color = bulb.color;
    o.shape = float4(rc, rh, coreAmp, haloAmp);
    return o;
}

float4 PSMain(VSOut input) : SV_Target
{
    // Glows stay on the photo.
    float2 uv = (input.position.xy - imageDest.xy) / imageDest.zw;
    if (any(uv < 0.0) || any(uv > 1.0))
    {
        discard;
    }
    float d2 = dot(input.local, input.local);
    float rc = input.shape.x;
    float rh = input.shape.y;
    float core = exp(-d2 / (rc * rc));
    float halo = exp(-2.0 * d2 / (rh * rh));
    // Additive (ONE, ONE) with alpha 0: never darker than the photo, and the target's alpha is untouched.
    return float4(input.color * (input.shape.z * core + input.shape.w * halo), 0.0);
}
