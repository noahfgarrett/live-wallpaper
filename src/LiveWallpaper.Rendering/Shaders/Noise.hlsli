// Shared hashing and value noise (docs/effects-model.md, "Water", Noise): Water, Wind, Lights and Sparkle use these.
// ShaderCompiler inlines this file; it declares no resources, so include it anywhere before its first use.
// A shader that also uses WindMotion.hlsli includes this file first (includes are one level deep).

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
