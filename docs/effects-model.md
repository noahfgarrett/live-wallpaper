# Rain, glass, water, wind, lights and sparkle model

The source for the Milestone 5 and 6 shaders, in the style of `docs/snow-model.md`. The builder tuned these values in throwaway WebGL2 pages: Milestone 5 on public photos (a twin waterfall, forest light), Milestone 6 on the user's Christmas cabin photo. The shaders are ported to HLSL with the same math. All sizes are at a 1080 px reference height and are multiplied by `scale = targetHeight / 1080`. P = 3600 s throughout.

Values marked **†** were tuned by the builder in the Milestone 6 spike and may still change after the user tries the page.

## Defaults

| Effect | Setting | Default |
|---|---|---|
| Rain | on, density, speed, wind, length, brightness | off, 50, 50, 20, 50, 50 |
| Glass | on, drops, drop size, sliding, fog | off, 50, 50, 40, 30 |
| Water | on, stretch, foam, mist | off, 50, 30, 40 |
| Wind | on, sway, gusts, flutter | off, 50, 50, 40 |
| Lights | on, how often, intensity, sensitivity | off, 40, 60, 50 |
| Sparkle | on, amount, brightness | off, 40, 60 |

## Rain

Rain uses the same stateless instancing as snow: hash randoms per instance, a layer picked by cumulative share, and `y = span.y × fract(r3 + k × fallPhase) − margin` with `k = max(1, round(fall × P / span.y))`.

| Layer | Share | Width (px) | Fall (px/s) | Opacity | Wind response |
|---|---|---|---|---|---|
| far | 0.62 | 0.9–1.2 | 900–1200 | 0.10–0.20 | 0.7 |
| mid | 0.30 | 1.2–1.7 | 1300–1700 | 0.16–0.28 | 0.9 |
| near | 0.08 | 2.0–3.0 | 1900–2500 | 0.10–0.20 | 1.1 |

**Settings mapping**
- Count: `min(9000, round(1400 × (density/100)^1.4 × megapixels))`.
- Speed multiplier: `0.5 + speed/100`. The fall clock is `fallTime += dt × speedMultiplier`.
- Exposure (s): `0.008 + 0.042 × length/100`.
- Opacity multiplier: `0.4 + 1.6 × brightness/100`.
- Wind follows snow's model, but with `base = 520 × wind/100 × height/1080` px/s. The gusts and the integration are the same.

**Per-streak geometry**
- The velocity is `(windPxPerSec × windResponse, (k × span.y / P) × speedMultiplier)`, using the *quantized* fall speed, so the streak points where it actually moves.
- `length = max(|v| × exposure × lerp(0.8, 1.2, r5), 2 × width)`.
- The quad runs from the head back along the velocity, and is `2 × width` wide.

**Look**
- Cross-section: `(1 − |2u − 1|)²`.
- Along the streak: `smoothstep(0, 0.25, v) × smoothstep(1, 0.45, v)`, where v = 0 at the head.
- Colour: (0.82, 0.87, 0.94), premultiplied.
- The streak doesn't take its colour from the photo. Low premultiplied alpha already makes rain near-invisible on a bright sky and visible on dark backgrounds, as in real rain photos.

**Wrap margin:** `(2500 × speedMul(100) × exposure(100) × 1.2 + 9 + 40) × scale`. It is independent of every setting.

## Glass

**Pane space**
- Each pane maps the unit square to its 4 corners, in order top-left, top-right, bottom-right, bottom-left, using the square-to-quad homography (Heckbert).
- The shader takes the inverse to find `uv`, then works in `Pref = uv × panePx / scale`. `panePx` is the average length of the pane's opposite edges, so drops are measured in reference pixels of the pane's apparent size, and they foreshorten with perspective.
- With no panes, one pane covers the whole target.

**Beads:** two jittered grids, one bead per cell.
- Each cell's life lasts `cycles = max(1, round(P / lerp(25, 70, r1)))` cycles per period. A new hash is drawn per life (`floor(timePhase × cycles + r2) mod cycles`, so the hash doesn't jump when the period wraps), and beads reappear in new places.
- Alpha over a life: `smoothstep(0, 0.04, lp) × smoothstep(1, 0.55, lp)`. The bead shrinks to 75 % as it evaporates.

| Grid | Cell (px) | Radius (px) | Density |
|---|---|---|---|
| small | 16 | 1.5–4.5 (r² bias) | drops/100 |
| large | 44 | 4–12 | 0.8 × drops/100 |

The bead is placed so it stays inside its cell.

**Sliding drops:** one column per `80 × sizeMul` px. Each pixel checks its own column and the two next to it.
- **Timing:** each column runs `cycles = max(1, round(P / lerp(6, 16, r1)))` cycles per period, with a new hash per run (`floor(timePhase × cycles + r2) mod cycles`, as for beads). A run slides only if `r3 < sliding/100`.
- **Path:**
  - The drop stays stuck until `start = lerp(0.25, 0.55, r4)` of the cycle. A new run's drop fades in over the first 4 % of the cycle and out over the last 12 %: its alpha is `smoothstep(0, 0.04, ph) × (1 − smoothstep(0.88, 1, ph))`.
  - Then `u = saturate((ph − start) / (0.88 − start))` goes from 0 to 1, so the slide ends at 0.88 of the cycle, and `prog = u − sin(2π·hops·u) / (2π·hops) × 0.9`, with hops 3–7. That gives stop-start motion that never reverses.
  - `y = y0 + prog × (1.15 × paneH − y0 + 20)`, where `y0 = r6 × 0.6 × paneH − 10`.
  - `x = baseX + sin(y × f + φ) × a`, with f 0.03–0.07 and a 1–4 px.
- **Drop shape:** radius 7–13 × sizeMul px. Above its centre it is stretched by 1/0.72 into a teardrop.
- **Trail:**
  - It fades with `exp(−behind / (0.35 × paneH))`, and with the drop's own fade, `smoothstep(0, 0.04, ph) × (1 − smoothstep(0.88, 1, ph))`. That fade applies to both the fog clearing and the trail beads, so nothing pops when a run starts or ends.
  - It clears fog within `0.55 r` of the path (soft from 0.4 r).
  - Trail beads are spaced every `7 × sizeMul` px with probability 0.55, radius 0.14–0.32 r.

**Drop shading**
- **Lens:** the drop shows the frame at `centre − (p − centre) × 2.6 + (0, −1.2 r)`, at mip 0.6. That is a flipped and magnified view of the scene behind.
- **Rim:** darkened by `lerp(1.08, 0.55, smoothstep(0.55, 1, d))`.
- **Highlight:** `0.45 × smoothstep(0.32, 0, |n − (−0.32, −0.42)|)`.
- **Edge anti-aliasing:** `smoothstep(0, 1, (1 − d) × rPx / 1.2)`.

**Fog**
- `fogged = frame(mip lerp(1.5, 6, fog)) × 0.9 + 0.08 × fog + 0.02`.
- `amount = smoothstep(0, 0.15, fog) × 0.92 × (1 − trailClear)`.
- The slider mostly sets the blur radius. A blend weight alone looked unfogged at 30 %.

**Size multiplier:** `0.6 + 0.8 × size/100`.

## Water

**Flow**
- The arrow is stored in normalized image coordinates. Its speed in image heights per second is `|(flow.x × imageAspect, flow.y)| / 4` (`ArrowSeconds = 4`).
- In target pixels per second, that speed is multiplied by the image's displayed height, along the arrow's on-screen direction.
- The editor clamps the aspect-corrected length to 0.02–0.5, then keeps the normalized length within the valid 0.002–1.

**Cycle (Stretch):** `C = 0.5 + 2.5 × stretch/100` seconds. The phase is integrated on the CPU: `phase = frac(phase + dt / C)`.

**Shader**, in screen pixels `px`:
- `q = (px·perp, px·dir) / scale`.
- Phase noise: `n = Noise(q / (70, 140))`, `p0 = fract(phase + n)`, `p1 = fract(p0 + 0.5)`, and the cross-fade weight is `w = |2·p0 − 1|`.
- Wobble across the flow, per sample with its own phase p: `wobble(p) = perp × (Noise(q / (9, 30) − (0, 4·p)) − 0.5) × 2 × scale`.
- The two samples are `a = px − flow·C·p0 + wobble(p0)` and `b = px − flow·C·p1 + wobble(p1)`, so each sample's wobble resets while its weight is 0.
- Each sample is weighted by the water mask *at the sample point*: `wa = (1 − w) × mask(a)`, `wb = w × mask(b)`, plus `0.02 ×` the undisplaced pixel.
  - This stops rock above a waterfall being dragged into the water. It was the most visible artifact in tuning.
- **Foam:**
  - The same two-phase trick runs on a stretched noise: `Noise(q.x / 3.5, (q.y − |flow·C|/scale × p) / 26)` at p0 and p1, cross-faded with w.
  - It is weighted by `smoothstep(0.55, 0.95, foam) × smoothstep(0.35, 0.85, luminance) × foam/100`.
  - The result is mixed toward (0.97, 0.98, 1.0) by `0.55 ×` that weight.
- **Blend:** `(colour × m, m)`, premultiplied over the background, where m is the water mask at `px`.

**Noise:** value noise over the integer-hashed lattice (`Hash(x + 32768) × 0x10001 ^ Hash(y + 32768)`), smoothstep-interpolated. The inputs are screen pixels divided by fixed scales, so they stay small for any running time.

**Mist** (`mist` = MistPct / 100):
- `reach = (0.04 + 0.10 × mist) × displayed image height` (the whole source image as displayed, as for the flow speed).
- **Plume:** for k = 1..6, with f = k/6 and `up = px − dir × reach × f`: `plume = max(plume, max(mask(up), mask(up ± perp × reach × f × 0.45)) × (1 − 0.8 f))`.
- **Base:** `base = plume × (1 − mask(px + dir × reach × 0.3))`.
- **Haze:** a two-phase cross-fade (`mp0 = fract(phase + 0.13)`, `mp1 = fract(mp0 + 0.5)`, weight `|2·mp0 − 1|`) of `0.6 × Noise((s + (0, 19·mp) + dir·10·mp) / 46) + 0.4 × Noise((s + (0, 19·mp)) / 17)`, where `s = px / scale`. The mp1 octaves are offset by 7.3 and 3.1 so the two phases differ.
- **Opacity:** `mistA = mist × smoothstep(0, 0.85, base) × (0.35 + 0.65 × haze) × 0.8`.
- **Colour:** `lerp((0.9, 0.93, 0.97), photo × 0.5 + 0.55, 0.3)`.
- **Output, premultiplied:** `rgb = water × m × (1 − mistA) + mistColour × mistA`, `a = m × (1 − mistA) + mistA`.
- **Discard** when `m < 0.002 && mistA < 0.004`.
- `dir` comes from the flow texture, which is dilated outside the regions to the nearest region's flow, up to 0.14 × the displayed image height.
- The flow texture has one cell per 4 × 4 target pixels (`ceil(target / 4)` cells), so it is sampled at `px / (4 × flowSize)`, which maps exactly for any target size.
- Where the flow is ≈ 0 (beyond the dilation), the pixel is discarded when `m < 0.002`; otherwise it is the mask's soft tail and draws as still water: `(photo × m, m)`.

## Wind

**Field** (Core `WindField.Build`, one cell per 4 × 4 target pixels, sampled at cell centres):
- Each region's own field is its arrow's unit direction on screen (`dir`), its peak amplitude in target pixels, and the height weight `hw = h^1.5`, where `h = clamp((regionBottom − y) / (regionBottom − regionTop), 0, 1)` in the region's on-screen bounding box.
- Channels: the **sway vector** `dir × peak × hw` (red, green), the same product as a plain length `peak × hw` (blue; it keeps its length where arrows pointing different ways cancel), and `hw` (alpha).
- `peak = |(flow.x × imageAspect, flow.y)| × 0.18† × displayed image height`. The default arrow (0.12) gives a 23.3 px peak on a 1080 px image. The design started at 0.08: with only the gust part of the sway (`0.65 × Δg`) moving, that gave about 3 px of tip swing, and the spike's first tune (0.12, about 5 px at about 2 px/s) still read as "super subtle". 0.18 with the rock (below) swings the tip of a default tree about ±9 px at Sway 50, with a top speed of about 34 px/s.
- **Height cap:** `peak ≤ 0.09 × regionHeightPx / max(|dir.y|, 0.001)`, where `regionHeightPx` is the region's on-screen bounding-box height (Core `WindField.MaxPeakPerRegionHeight`). Along an arrow's vertical part the height weight ramps the sway from 0 to full over the region (up to `1.5 / regionHeightPx` per px), so a long upward or downward arrow on a short region would fold the photo. With the cap, that gradient stays near 0.4 even at Sway 100 with full gusts and rock (`0.09 × 1.5 × 2 × 1.55`). The default arrow on a region taller than about a quarter of the image is never capped, and sideways arrows never are.
- **Territories and blending** (fixes a shear line where regions overlap or touch: with the last region winning cell by cell, a grass region over a tree's lower part jumped the sway by about 18 px within one 4 px cell):
  - Each cell inside a region belongs to it; where regions overlap the later one wins. Empty cells within `reach = blend × √2 + 1` cells of a region (chamfer distance, as Water's flow dilation) belong to the nearest one, so a lone region keeps its own values right across its edge, where the mask fades it out. The field therefore adds no ramp of its own inside the polygon at a narrow Soft edge.
  - Each region's territory (1 inside, 0 outside) is box-blurred with radius `blend` cells (separable running sums, only within its bounding box grown by `blend`), and the field is the sum of each region's own field times its blurred territory. The weights add up to 1 wherever a cell's whole blur window lies in territories, so inside a lone region, and away from seams, the field is the region's own, unblurred: the bottom stays anchored and the default look is unchanged. Across a seam the sway vector blends linearly between the two regions' own values.
  - `blend = max(2, round(featherPx / 8), ceil((J / maxSeamStep − 1) / 2))` cells, with `featherPx` the Soft edge in target pixels and `maxSeamStep = 0.8 × 4 / 3.1 ≈ 1.03` px per cell (Core `WindField.MaxSeamStepPx`). `J` is the largest jump of the sway vector between any two regions or a region and still air: the largest of every peak and every `|peakₐ·dirₐ − peak_b·dir_b|`. So the sway vector changes at most `maxSeamStep` per cell (0.8 px per px of offset at Sway 100 with full gusts and rock, `×2 × 1.55`): 11 cells (44 px) for default arrows at 1080 p, 16 for a default sideways arrow next to a default upward one, 23 for opposite arrows, 47 for a 0.5 arrow.
  - Regions closer than about two blend radii also blend near their facing edges, the same way.
  - Building it takes about 1 ms for one region at 1080 p and 14–32 ms for 16 regions at 4K (dev machine), on geometry changes only.
- **Travel and rock slope for the whole field:** blending only the sway vector would still tear or fold where the motion's *phase* differs between regions, because the phase depends on `px · dir` (absolute screen position) and on the peak through `rockSlope`. So both are one value per field:
  - `travel` (`WindImage.Travel`, `WindFrameConstants.Travel`) is the regions' arrows weighted by the cells each owns, normalized; when they cancel, the largest region's arrow. A single region's is its own arrow.
  - `rockSlope = min(1, rockRefPx / maxPeak)` (`WindFrameConstants.RockSlope`), with `maxPeak` the field's largest peak (`WindImage.MaxPeak`).

**Gusts** (Core `WindGustClock`, kept in double as a fraction of P):
- Three sines with weights (1, 0.6, 0.4) and seeded phases φᵢ. Their frequencies are 0.11, 0.23 and 0.047 Hz† (periods of about 9, 4 and 21 s), quantized to `Nᵢ = round(fᵢ × 3600)` = **396, 828 and 169** cycles per P. WindModel's rain-wind sines (0.071, 0.113, 0.029 Hz) read as no motion on a tree.
- The CPU passes `phaseᵢ = frac(Nᵢ × frac(t / P) + φᵢ)`. The shader hard-codes `Nᵢ / P`, which must match `WindGustClock.CyclesPerPeriod`.
- `g(delay) = 0.5 + 0.5 × gusts × Σ aᵢ sin(2π · frac(phaseᵢ − Nᵢ/P × delay)) / Σ aᵢ`, with `gusts = GustsPct / 100`. Gusts 0 holds g at 0.5.
- **Travel:** `delay = (px · travel) / waveSpeed`, with `waveSpeed = 300† px/s × displayed image height / 1080` (Core `WindFrameConstants.WaveSpeed`). A gust front crosses the scene along the arrow (the field's one travel direction, see Field) instead of moving every tree in lockstep.

**Rock phase:** the tree swings back and forth at 0.6 Hz†, quantized to **2160** cycles per P: `rockPhase = frac(2160 × frac(t / P))` (Core `WindGustClock.RockPhase`, unseeded). The shader gets `rockHz = 2160 / P` in `WindFrameConstants.RockHz`.

**Flutter phase:** one cycle per 1.2 s†, quantized to 3000 cycles per P: `flutterPhase = frac(3000 × frac(t / P))` (Core `WindGustClock.FlutterPhase`).

**Shader**, for each pixel `px` with field `(sway vector v, length z, hw)`: `dir = v / |v|`, and `coherence = saturate(|v| / z)` (1 inside a region, less where arrows pointing different ways blend).
- `swayMul = 2 × sway`, with `sway = SwayPct / 100` (×1 at the default 50, ×2 at 100).
- **Rock**† (a v2 spike addition, after "super subtle"): `branch = Noise(px / (scale × 120†))`, `rock = sin(2π · frac(rockPhase − rockSlope × (rockHz × delay − 0.35† × branch)))`.
  - The swing travels with the gust front (the same `delay`), and the low-frequency branch noise (120 px cells at 1080 p) puts neighbouring branches up to 0.35 of a cycle out of step.
  - `rockSlope = min(1, rockRefPx / maxPeak)`, where `rockRefPx = 0.12 × 0.18 × displayed image height` is the default arrow's peak (`WindFrameConstants.RockSlope`). The offset's sideways gradient is about the rock's amplitude times its spatial phase gradient. Amplitude grows with the peak, so a field with a longer arrow slows the spatial phase by the same factor and the gradient stays at the default arrow's. With default and shorter arrows `rockSlope = 1`, which is the approved look unchanged. It is one value for the field (a per-pixel slope would wind the phase across a blend, by `Δslope × rockHz × delay` with `delay` up to 6 s), and never depends on a slider, so moving Sway never jumps the rock's phase. A short arrow sharing a field with a long one rocks with the long one's slower spatial phase.
  - **What doesn't fold.** "Folding" means `det(I − ∇offset) ≤ 0` somewhere, so neighbouring pixels cross. With the slope and the height cap, a fold model of this shader (1080 p, 15 s) finds no fold in any of 20 cases it tried: arrows up to 0.5 image heights long, pointing sideways, up, diagonally up and down, on 500 px and 0.2 H regions, at Sway 50 to 100, Gusts 50 to 100 and Flutter 40 to 100: minimum det +0.07 (a 0.5 upward arrow at Sway 100, Gusts 100), +0.60 at the defaults. Without them, a 0.25 arrow at Sway 100 or a 0.5 arrow at Sway 50 folded. A raised `branchSpread` or a smaller `branchCell` would steepen the phase and bring folding back; check with a fold model before changing them.
  - **Overlapping regions.** A model of the rasterized field (blend, mask and bilinear sampling as the shader samples them) finds no fold where the photo moves at full weight in 7 overlap cases: a tree and grass over its lower part (both default, blowing left) at Sway 50 (min det +0.64) and at Sway, Gusts and Flutter 100 (+0.26); a 0.12 arrow beside a 0.36 one either way round (+0.21, +0.30); a sideways arrow beside an upward one (+0.58); opposite arrows (+0.12); a 0.5 tree with default grass (+0.37). Its 20 single-region cases give the same minimum det as without blending. Blending only the four channels over 2 cells, with the phase still per pixel, folded in 6 of the 7 (down to −22). The unblended field folded or tore in 6 of 7.
  - Core passes `rockAmp`, `branchCell`, `branchSpread` and `rockSlope` in `WindFrameConstants`.
- `swayPx = |v| × swayMul × (0.35 + 0.65 × g(delay) + 0.55† × (0.4 + 0.6 × g(delay)) × rock)`: the rock is 0.55 of the peak (`rockAmp`), and gusts rock harder.
- **Flutter**†, a two-phase cross-fade of scrolling noise:
  - `q = px / (10 × scale)` (needle clumps, not pixel noise), `p0 = flutterPhase`, `p1 = frac(p0 + 0.5)`, and the cross-fade weight `blend = |2·p0 − 1|`.
  - `drift = (1, 0.43) × 5`: 5 noise cells per 1.2 s cycle.
  - `n0 = Noise(q + drift·p0)` and `n1 = Noise(q + drift·p1 + (17.3, 5.1))`. The offset makes the two phases differ.
  - `n = lerp(n0, n1, blend)`.
  - `flutterPx = flutter × 5 px × scale × hw × coherence × (n − 0.5)`, with `flutter = FlutterPct / 100`. The coherence fades it where opposite arrows cancel, so its sideways direction never flips with a jump. That is ±1 px at the default Flutter 40 and ±2.5 px at 100; the design's 1.2 px couldn't be seen.
  - Noise is Water's value noise.
- `offset = dir × swayPx + perp × flutterPx`, with `perp = (−dir.y, dir.x)`.
- **Weight:** `weight = smoothstep(0, 0.05, hw) × smoothstep(0.5, 1, mask(px))`. The mask is 0.5 on the polygon edge, so the remap pins the content there and fades the displacement in over the inner half of the feather.
- **Output:** `lerp(photo(px), photo(px − offset), weight)`. Discard outside the displayed image, where the field's length `z` is 0, or where `weight ≤ 0`.
- **The mask channel:** read the mask from the channel that actually carries the feathered coverage. In the app that's `.r` of the single-channel `RegionMask` texture, as Water reads it; its feather is the region set's Soft edge (σ = featherPx / 2). The spike's mask was a blurred canvas fill whose colour is white everywhere it drew, so its coverage was only in `.a`. Reading `.r` there gave 1 everywhere: no feather and a hard seam at the region's edge.
- `scale` is `WindFrameConstants.Scale` (target height / 1080). The spike used the displayed image height / 1080, which is the same for an image that isn't cropped vertically.

**Swaying bulbs:** Lights moves each bulb with the same motion (same field, mask and phases, via the shared `WindMotion.hlsli`); see Lights, Sprite.

## Lights

**Detection** (Core `LightFinder.Find`), on the whole photo decoded at a long side of at most 4096 px. Sizes scale with `k = imageHeight / 1080`.
1. Luminance `L` (Rec. 709) and background `B`: a box mean of radius `round(8 × k)` px, from a summed-area table.
2. **Candidates:** pixels inside the lights regions with `L ≥ Lmin`, `L − B ≥ ΔL`, and no brighter pixel in their 5 × 5 neighbourhood (equal pixels don't disqualify, so every pixel of a flat, saturated top is a candidate).
3. Candidates are taken brightest first (ties by y, then x). A candidate is skipped if an earlier measurement claimed its pixel, or if an accepted bulb lies within `max(2, 2.5 × k)` px.
4. **Isolation ring test**†: see below. A rejected candidate claims nothing.
5. **Measuring:** the bulb is the set of pixels above `B + 0.5 × (L − B)` that connect to the peak (8-connected) without rising more than 0.02 on the way down. Every pixel of the set is claimed. If `sqrt(count / π) > Rmax`, it is not a bulb at this sensitivity (a lit window, not a lantern) and is excluded, not clamped. Otherwise the centre is the set's centroid, and the radius is `max(1, sqrt(count / π))` px.
6. **Colour**†: the mean of the 7 × 7 window around the centre pixel, normalized so the brightest channel is 1 (white if it's all zero). The design's 3 × 3 window read white, because bulb cores are clipped; 7 × 7 takes in the warm glow.
7. Seed: from the position rounded to 1/2048 of the image. Cap: 4000 bulbs, brightest first.

**Sensitivity** `s = SensitivityPct / 100`:
- `Lmin = lerp(0.97, 0.80, s)`†. The design's 0.92 → 0.55 counted hundreds of snow specks and snow edges as bulbs.
- `ΔL = lerp(0.30, 0.10, s)`.
- `Rmax = lerp(4, 14, s) × k` px.

**Isolation ring test**†: Core's arc-count variant of the spike's ring test (a spike addition).
- The ring has radius `R = max(4, Rmax + 1)` px, just outside the largest allowed bulb, and `N = max(24, ceil(2πR))` samples (about one per pixel of circumference) at `round(peak + R × (cos, sin)(2π i / N))`.
- A sample is bright when `L > B + 0.5 × (Lpeak − B)`, with B the peak's background. Samples outside the image are dark.
- **Keep the candidate when the bright samples form at most 2 runs (arcs, counted around the circle), covering at most 25 % of the ring.**
  - A bulb on a string: the string crosses the ring as about two narrow arcs.
  - Speckled snow: many short arcs. The edge of a bright area: one long arc.
- **Why not the spike's rule.** The spike used 24 samples and rejected a candidate when more than 10 % (2.4 samples) were bright. In Core tests that rule:
  - lost every bulb of a 6-bulb string at 4 px spacing at Sensitivity 0 (its ring, radius 5, crosses the neighbours' glow as 2 arcs covering about a fifth of the ring);
  - left 79, 187 and 222 "lights" (Sensitivity 0, 50, 100) in a 200 × 200 synthetic snow patch (a quarter of the pixels are specks with L 0.75–1.0, on a 0.5 background).
  The runs variant keeps the string and leaves 31, 3 and 1. Before the ring and the new Lmin, the patch gave 1447, 1680 and 1683.
- **On the user's photo** (the spike's two default regions, Sensitivity 50): 814 before the ring and the new Lmin, 158 with the spike's rule, 150 with the runs variant. On the left pine the variant keeps 17 that the spike's rule drops (most of them on the light string) and drops 3. On the cabin it keeps 23 the spike's rule drops and drops 44: it loses some bulbs of the dense icicle eaves (a curtain of bulbs crosses the ring as many arcs) and lets in a few bright spots on lit window frames. Lowering the 25 % cap to 20 % or 15 % changes little (141 and 129). Detection takes about 3 ms there.

**Twinkle** (Core `LightsClock` in double; shader per bulb `id = seed`):
- `rate = 9 / lerp(9, 0.9, howOften)`, `howOften = HowOftenPct / 100`. The CPU integrates `twinklePhase = frac(twinklePhase + dt × rate / P)`. The shader gets the same rate from `LightsFrameConstants.Rate`, to turn twinkle-clock seconds into real seconds.
- Cycles: `N = max(1, round(P / (9 × lerp(0.6, 1.4, Rnd(id, 0)))))`, `Tq = P / N` (twinkle-clock seconds).
- `c = twinklePhase × N`, `k = floor(c)`, `u = c − k`, `kp = (k + N − 1) mod N`, `kpp = (kp + N − 1) mod N`.
- A twinkle starts at `start(k) = Rnd(Hash(id ^ (k × 0x27d4eb2d + 0x165667b1)), 1)` of its cycle.
- Real seconds since it started: `eCur = (u − start(k)) × Tq / rate`; the tails of the two cycles before: `ePrev = (u + 1 − start(kp)) × Tq / rate` and `ePrev2 = (u + 2 − start(kpp)) × Tq / rate`.
- Envelope: `Env(e) = 0` for e < 0; `a²(3 − 2a)` with `a = e / 0.12` for e < 0.12 s (the rise); `exp(−(e − 0.12) / 0.35)` after (the decay). `level = max(Env(eCur), Env(ePrev), Env(ePrev2))`.
  - Why two tails: at How often 100 (`rate = 10`) the shortest cycle (`9 × 0.6` twinkle-clock seconds) is 0.54 real seconds. A twinkle two cycles back is then at least 0.54 s old when a cycle starts, so with one tail its envelope (up to `exp(−0.42 / 0.35) ≈ 0.30`) would drop to 0 there: a pop. Three cycles back it is at least 1.08 s old, at most `exp(−0.96 / 0.35) ≈ 0.064`, which is what is left to drop at that extreme. At the default rate the cycles are several seconds long and nothing is dropped.
- **Shimmer:** `Ns = max(1, round(P × lerp(0.5, 1.5, Rnd(id, 2))))`, `sh = sin(2π × (frac(timePhase × Ns) + Rnd(id, 3)))`.
- Hash, Rnd and Noise are Water's.

**Sprite** (`DrawInstanced(4, bulbCount)`, additive `ONE, ONE`, so never darker than the photo):
- Centre: the rest point `x0 = ImageDest.xy + (x, y) × ImageDest.zw`, moved by the wind when Wind is on (`WindShownAt` in Lights.hlsl):
  - The photo shows `photo(px − offset(px))`, so the bulb's pixels show at the `q*` that solves `q* = x0 + offset(q*)`, not at `x0 + offset(x0)`. The difference is about the offset times its gradient: at full sway, tens of pixels of swing are off by several pixels, and the bulb slides off its branch.
  - Solve: three fixed-point steps `q ← x0 + offset(q)` from `q = x0` (they converge while the gradient stays below 1, at that rate), then two secant steps along the last step: with residual `r(q) = x0 + offset(q) − q`, step `d` and residual change `Δr`, `slope = clamp(Δr · d / |d|², −2, −0.1)` and `q ← q − r / slope`. The secant still converges quickly where the gradient nears 1; the clamp stops a step running away. Five offset evaluations per vertex.
  - Centre `= x0 + (q* − x0) × weight(q*)`: the photo blends its moved copy in by the weight where it shows.
  - Why five evaluations: the error of evaluating at `x0` alone is about the offset times its gradient, which is several pixels where the tree swings tens of pixels. Fixed-point steps alone shrink the error by the gradient each step, which is slow where it nears 1. In design-time CPU models of the shader, the secant steps closed that to a fraction of a pixel where fixed-point steps alone left pixels.
- `r = max(radius × ImageDest.w, 0.75)` px.
- Core radius `Rc = r × (1 + 0.6† × level)`: the bulb swells by up to 60 % at the peak (coreGrow, a spike addition). Its core is usually clipped already, so the core boost alone changes nothing visible.
- Halo radius `Rh = r × (2 + 5 × intensity)`, with `intensity = IntensityPct / 100`.
- `coreAmp = 0.9 × intensity × level + 0.08 × intensity × (1 + sh)`.
- `haloAmp = 0.35† × intensity × (0.15† + 0.85 × level) × (1 + 0.08 × sh)`. The 0.15 (haloIdle, a spike addition) is a faint constant halo between twinkles, which carries the shimmer.
- Quad half-size: `max(1.6 × Rh, 3 × Rc) + 1` px.
- Pixel: `colour × (coreAmp × exp(−d² / Rc²) + haloAmp × exp(−2d² / Rh²))`, where d is the distance from the centre. Glows are clipped to the displayed image.

## Sparkle

`Sparkle.hlsl` is a full-screen triangle, additive. Each pixel checks its own cell and its 8 neighbours.
- **Cells:** a grid of `12 × scale` px. For cell c: `id = Cell(c)`, `N = max(1, round(P / lerp(2, 6, Rnd(id, 0))))`, `Tq = P / N`, `cyc = timePhase × N`, `k = floor(cyc)`, `u = cyc − k`, and a per-cycle hash `h = Hash(id ^ (k × 0x9e3779b9 + 0x632be5ab))`.
- **Firing:** a glint fires in that cycle only if `Rnd(h, 1) < amount × 0.35†` (`amount = AmountPct / 100`).
- **Timing:** `len = lerp(0.18, 0.40, Rnd(h, 2))` s and `tt = u × Tq − Rnd(h, 3) × max(0, Tq − len)`. It shows for `0 < tt < len`, shaped `a = sin(π · tt / len)²`.
- **Place:** `centre = (c + (Rnd(h, 4), Rnd(h, 5))) × cellPx`.
- **Gate**†: `smoothstep(0.45, 0.75, L)`, where L is the photo's Rec. 709 luminance at the centre, times the region mask there (1 everywhere when there are no regions, `NoRegions`). The design's 0.55–0.8 missed the blue dusk snow (L ≈ 0.6–0.7).
- **Shape:**
  - `d = px − centre`, rotated 45° when `Rnd(h, 6) < 0.5`: `d = (d.x + d.y, d.y − d.x) × 0.70710678`.
  - Core: `exp(−|d|² / rc²)`, with `rc = lerp(0.8, 2.0, Rnd(h, 7)) × scale`.
  - Star: arm length `arm = lerp(4, 9, Rnd(h, 8)) × scale`, half-width `sw = 0.6 × scale`, `ax = max(0, 1 − |d.x| / arm)`, `ay = max(0, 1 − |d.y| / arm)`, and `star = exp(−d.y² / sw²) × ax² + exp(−d.x² / sw²) × ay²`.
- **Colour:** `lerp((0.92, 0.96, 1.0), photo(centre), 0.3)`.
- **Sum:** `Σ colour × (core + 1.0† × star) × a × gate` over the 9 cells, times `Intensity = brightness/100 × 1.2†` (Core `SparkleFrameConstants.Intensity`). The star arms are as strong as the core (starGain 1.0). Discard when the brightest channel is below 0.002.
