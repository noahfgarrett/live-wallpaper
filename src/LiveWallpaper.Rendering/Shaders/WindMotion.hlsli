// Shared wind motion (docs/effects-model.md, "Wind"). Wind.hlsl displaces the photo with it, and Lights.hlsl solves it
// for where each bulb's pixels show (WindShownAt), so a bulb on a swaying tree moves exactly as the tree's pixels do.
// ShaderCompiler inlines this file. Before the #include, the shader must declare SamplerState linearClamp and include
// Noise.hlsli (includes are one level deep, so this file cannot include it). Bind the wind constants at b1, the wind
// region mask at t1 and the wind field at t2 (WindEffect.Published carries all three).

// Field for field the same as LiveWallpaper.Core.Wind.WindFrameConstants (byte offsets on the right).
cbuffer WindFrame : register(b1)
{
    float4 windImageDest;    // 0: where the decoded image is drawn, in target pixels
    float2 windResolution;   // 16
    float windPhase0;        // 24: gust sine phases in cycles, frac(N * frac(t / P) + seed)
    float windPhase1;        // 28
    float windPhase2;        // 32
    float windFlutterPhase;  // 36
    float windGusts;         // 40
    float windSway;          // 44
    float windFlutter;       // 48
    float windScale;         // 52: target height / 1080
    float windWaveSpeed;     // 56: target pixels per second
    float windRockPhase;     // 60: rock phase in cycles, frac(2160 * frac(t / P))
    float2 windFieldUvPerPx; // 64
    float windRockHz;        // 72: rock cycles per second (2160 / 3600)
    float windRockAmp;       // 76: rocking amplitude as a share of the peak
    float windBranchCell;    // 80: branch noise cell, pixels at 1080 p
    float windBranchSpread;  // 84: rock cycles of phase spread across branches
    float2 windTravel;       // 88: the unit direction gust fronts cross the scene in, one for every region
    float windRockSlope;     // 96: how much the rock's spatial phase is slowed, in (0, 1]
    float windPadding0;      // 100
    float windPadding1;      // 104
    float windPadding2;      // 108
};

Texture2D windMask : register(t1);
Texture2D windField : register(t2);

// Whole gust cycles per 3600 s period, divided by the period; must match WindGustClock.CyclesPerPeriod.
static const float3 WindGustCyclesPerSecond = float3(396.0, 828.0, 169.0) / 3600.0;
static const float3 WindGustWeights = float3(1.0, 0.6, 0.4);

// The field at px: the sway vector, the arrow's direction times its peak amplitude in target pixels times the height
// weight (xy); the same product as a length before arrows that point different ways cancel where regions blend (z); and
// the height weight (w).
float4 WindFieldAt(float2 px)
{
    return windField.SampleLevel(linearClamp, px * windFieldUvPerPx, 0);
}

// How much of the displacement shows at px: none at a region's bottom, and fading in over the inner half of the
// mask's feather (the mask is 0.5 on the polygon edge), so pixels on and outside the edge never move.
float WindWeight(float2 px, float4 field)
{
    float mask = windMask.SampleLevel(linearClamp, px / windResolution, 0).r;
    return smoothstep(0.0, 0.05, field.w) * smoothstep(0.5, 1.0, mask);
}

// How far the content at px is moved, in target pixels, before WindWeight. All the motion math lives here.
float2 WindOffset(float2 px)
{
    float4 field = WindFieldAt(px);
    float len = length(field.xy);
    if (field.z <= 0.0 || len < 1e-4)
    {
        return float2(0.0, 0.0);
    }
    float2 dir = field.xy / len;
    float2 perp = float2(-dir.y, dir.x);
    float heightWeight = field.w;
    // 1 inside a region; where regions whose arrows point different ways blend, the sway vector partly cancels and so
    // does the flutter, so its sideways direction never flips with a visible jump.
    float coherence = saturate(len / field.z);

    // Gusts: the three sines, each delayed by the time a gust front takes to reach px. The fronts cross every region the
    // same way (windTravel), so the phases are one smooth wave where regions with different arrows blend.
    float delay = dot(px, windTravel) / max(windWaveSpeed, 1e-3);
    float3 phases = frac(float3(windPhase0, windPhase1, windPhase2) - WindGustCyclesPerSecond * delay);
    float swing = dot(WindGustWeights, sin(6.2831853 * phases)) / dot(WindGustWeights, float3(1.0, 1.0, 1.0));
    float gust = 0.5 + 0.5 * windGusts * swing;
    // Rock: the tree swings back and forth, the swing travelling with the gust front and put out of step from branch
    // to branch by low-frequency noise; gusts rock it harder. When the field's largest peak is longer than the default
    // arrow's, windRockSlope slows the spatial phase by the same factor so the offset's gradient (amplitude times phase
    // gradient) never grows past the default's, and the photo never folds; at the default and shorter arrows it is 1 and
    // the rock is unchanged. It is one value for the field, never a slider, so neither a blend nor moving Sway ever
    // jumps the rock's phase.
    float branch = Noise(px / (windScale * windBranchCell));
    float rock = sin(6.2831853 * frac(windRockPhase - windRockSlope * windRockHz * delay + windRockSlope * windBranchSpread * branch));
    float sway = len * 2.0 * windSway * (0.35 + 0.65 * gust + windRockAmp * (0.4 + 0.6 * gust) * rock);

    // Flutter: two phases of scrolling noise, cross-faded so neither phase's wrap shows.
    float2 q = px / (10.0 * windScale);
    float p0 = frac(windFlutterPhase);
    float p1 = frac(p0 + 0.5);
    float blend = abs(2.0 * p0 - 1.0);
    float2 drift = float2(1.0, 0.43) * 5.0;
    float n = lerp(Noise(q + drift * p0), Noise(q + drift * p1 + float2(17.3, 5.1)), blend);
    float flutter = windFlutter * 5.0 * windScale * heightWeight * coherence * (n - 0.5);

    return dir * sway + perp * flutter;
}
