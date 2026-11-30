# Milestone 6: wind, twinkling lights and snow sparkle — design

Date: 2026-11-30. Status: draft for the user's review. Branch `feat/m6-wind-lights-sparkle`, stacked on `feat/in-app-updater`.

## 1. Intent

The user's Christmas wallpaper is a snowy alpine cabin at dusk. It has string lights on a big pine (left), lit eaves on the cabin, lanterns along a fence, a valley village glowing in the distance, a snowman, snowy pines and dry twigs in the snow. They already run Snow plus Water on the chimney smoke ("working really well"). They asked for three new effects:

- **Wind:** "something for grass or to make leaves in the trees rustle." The user wants it to be "separate, similar to the water": you draw regions around the trees or grass yourself. It never selects them automatically. They want to keep the arrow handle ("the strength grab handle / arrow is amazing").
- **Twinkling lights:** "the lights … would be cool if they twinkled and to set how often they twinkle and the intensity."
- **One extra idea (builder's pick, accepted):** **snow sparkle**, tiny glints on the snow surface.

Success means the Christmas photo feels alive: the string lights shimmer bulb by bulb, the pines rustle in gusts (with their lights moving with them), and the snow glitters. It all still costs almost nothing and stays the same after a month of running.

## 2. Goals, non-goals, anti-goals

**Goals**
- Three new effects: **Wind**, **Lights** and **Sparkle**. Each gets its own editor tab, on/off switch, sliders, regions and undo history, like the existing four.
- **Wind:**
  - It moves the photo itself inside user-drawn regions: a slow sway with gusts, plus fine flutter for needles and leaves.
  - Each region has a direction-and-strength arrow, edited exactly like Water's.
  - Region bottoms stay put; tips move most.
- **Lights:**
  - Inside user-drawn regions, the app finds the bright spots (bulbs) in the photo. Each bulb twinkles on its own timing, brightening with a soft glow.
  - Sliders: **How often**, **Intensity** and **Sensitivity** (which spots count as lights).
  - Bulbs inside a Wind region move with the wind.
- **Sparkle:** short star-shaped glints at random spots, only on bright pixels (snow), inside regions or everywhere.
- Old library files load unchanged, with the new effects off.

**Non-goals**
- Automatic selection of trees, grass or lights. The smart selector is the next milestone.
- Placing or deleting individual bulbs by hand, or changing bulb colours. Bulbs keep the photo's own colour.
- Dimming bulbs. Lights only ever add light, so with the effect off the photo is untouched.
- Sharing one wind between Wind and the Snow/Rain wind sliders (the user chose separate).
- Fog drift (the runner-up extra idea) and video sources.

**Anti-goals** (failure even if it works)
- Visible seams, smearing or tearing at a wind region's edge.
- Bulbs or glints that pop, blink in lockstep, or drift out of place after hours or days of running.
- Any per-frame allocation, or noticeable GPU or CPU cost while an effect is off.
- Bulb detection stalling the desktop or the editor (no long hitches on the render thread).
- Breaking existing saved libraries or settings.

## 3. Constraints

- Same as M5 §3: no new dependencies; no GPL or non-commercial shader code; Core logic is test-first on the Mac; shaders are verified on CI with WARP; real-desktop behaviour is verified by the user with `docs/windows-test-checklist.md`.
- **The engine keeps no CPU copy of the photo.** `EngineHost` uploads the decoded image to a GPU texture and drops the pixels (`DecodedImage(Width, Height, Stride, byte[] Pixels)`, BGRA). Bulb detection must work with that (§5.5).
- **Precision rules (M5 §5.7) are binding** for every new clock: keep the clock in double on the CPU, pass `frac(clock / P)` with P = 3600 s, quantize every per-instance frequency to whole cycles per P, use no setting-dependent wrap spans, and test that the values stay bounded after 30 simulated days.
- **Region limits:** at most 16 regions per effect and 64 points per region (`RegionSet`).
- **Library file:** `LibraryDocument.CurrentSchemaVersion` stays 1. New slots are init properties that default when missing (the M5 pattern), and older builds ignore them.
- **IPC:** `EngineProtocol.Current` goes from 2 (the updater) to **3**, so an engine that doesn't know the new messages is replaced.

## 4. Approaches

| Part | Options | Chosen |
|---|---|---|
| Lights | **A. Find the bulbs once on the CPU (a list of positions, sizes and colours), then draw one glow sprite per bulb with its own twinkle clock.** B. No detection: brighten bright pixels with noise that varies in space and time. | **A.** Each bulb twinkles as one piece, the glow can bloom past the bulb, and detection is testable on the Mac. B makes neighbouring bulbs pulse together in patches and can't glow beyond the bulb, so it reads as shimmering, not string lights. |
| Wind | **Displacement:** each pixel in a wind region samples the photo from a slightly offset point. Mesh bending was considered. | **Displacement** (the only sensible way): at these small movements a bent mesh looks the same and is much more work. |
| Sparkle | Stateless glints on a jittered grid, gated by photo brightness. | The only sensible way: no state, no allocation, and its cost doesn't depend on the number of glints. |

The user picked these ("Go with your picks").

## 5. Design

### 5.1 Data model (Core)

```
EffectKind: Snow, Rain, Glass, Water, Wind ("wind"), Lights ("lights"), Sparkle ("sparkle")

LibraryItem
  … existing Snow / Rain / Glass / Water slots …
  Wind    : WindSlot(WindSettings Settings, RegionSet Regions)       = WindSlot.Default
  Lights  : LightsSlot(LightsSettings Settings, RegionSet Regions)   = LightsSlot.Default
  Sparkle : SparkleSlot(SparkleSettings Settings, RegionSet Regions) = SparkleSlot.Default
```

| Effect | Setting (0–100) | Default | Meaning |
|---|---|---|---|
| Wind | Enabled | off | |
| | Sway | 50 | how far tips bend; multiplies each region's arrow |
| | Gusts | 50 | how much the wind rises and falls (0 = steady breeze) |
| | Flutter | 40 | fine, fast rustle of needles and leaves |
| Lights | Enabled | off | |
| | How often | 40 | how often each bulb twinkles |
| | Intensity | 60 | how much brighter it gets, and how wide the glow blooms |
| | Sensitivity | 50 | which bright spots count as lights |
| Sparkle | Enabled | off | |
| | Amount | 40 | how many glints at once |
| | Brightness | 60 | how bright each glint is |

- Each settings record has `IsValid` (finite, 0–100), like the existing ones.
- **Regions:**
  - **Wind** uses `RegionEditMode.Flow`. Every region carries `Flow` (the arrow), and there is no invert. A missing arrow is repaired to the default; an invalid one makes the file invalid (the same rules as Water, via `EffectRules`).
  - **Lights** uses `Free` regions with no invert. No regions means **no lights**, because detecting over the whole photo would catch the bright sky and snow.
  - **Sparkle** uses `Free` regions with invert allowed. No regions means **everywhere** (still gated by brightness), like Snow.
- `LibraryStore.Validate`, `RepairItem` and `ValidateEffects`, and `EffectRules.Repair` and `IsValid`, gain the three kinds. Every `switch` over `EffectKind` gets the new cases. Many of these throw on an unknown kind today, so each new switch arm needs a test.

### 5.2 IPC

- New messages: `UpdateWind(Guid LibraryItemId, WindSettings Wind)`, `UpdateLights(…, LightsSettings Lights)` and `UpdateSparkle(…, SparkleSettings Sparkle)`. Their discriminators are `"wind"`, `"lights"` and `"sparkle"`.
- `UpdateRegions` already carries an `EffectKind`, so it covers the new kinds.
- `EngineProtocol.Current = 3`.

### 5.3 Rendering pipeline

**Draw order:** Wind, Water, Lights, Sparkle, Rain, Snow, Glass (`WallpaperScene.DrawOrder`).
- Wind and Water redraw parts of the photo, so they come first.
- Lights and Sparkle add light to that photo.
- Falling particles and the glass pane stay on top.

**The wind field is shared.** The Wind effect publishes its field texture through `EffectInputs` (a new nullable `WindField` and its size). Lights samples the same field at each bulb, so a bulb on a swaying pine moves exactly as the tree's pixels do. With Wind off, or with no wind regions, the field is null and bulbs stay still.

New effects follow the existing patterns:
- Expensive work happens only on geometry or settings changes.
- Constants go in a reused struct built by a `*FrameBuilder`, with no per-frame allocation.
- `Render` returns at once when an effect is off or has no work.
- `IsAnimated` is true only when the effect is on and has something to draw.

### 5.4 Wind

**Field (Core: `WindField.Build(RegionSet wind, RectangleF imageBounds, Size target)`)**
- A quarter-resolution image (one cell per 4 × 4 target pixels, the same layout as `FlowField`) with four channels per cell:
  - the arrow's unit direction on screen (2 channels);
  - the arrow's length mapped to a peak amplitude in pixels;
  - the **height weight**.
- The height weight is `h = (regionBottom − y) / (regionBottom − regionTop)` within that region's on-screen bounding box. It is shaped as `h^1.5`, so the bottom (trunk, roots) stays still and the tips move most.
- Cells outside every region are zero. Where regions overlap, the last region wins (as in `FlowField`).
- Amplitude: `peakPx = |arrow|aspect × 0.08 × displayedImageHeight` before the Sway multiplier, a **starting value tuned in §6**. The default arrow (0.12) gives about 10 px at the tips on a 1080 px image.
- Arrow limits and editing are shared with Water: `WaterModel.ClampArrow` is reused, renamed or moved into a shared `ArrowModel` (builder's call).

**Motion (CPU, per frame)**
- `WindGustClock` holds a gust value `g(t)` in 0..1, built from three sines like `WindModel`, with seeded phases and frequencies quantized to whole cycles per P.
  - Gusts = 0 holds g at 0.5 (a steady breeze).
  - Gusts = 100 uses the full swing.
- It passes `frac(t / P)` phases to the shader, never raw time.

**Shader (`Wind.hlsl`, full-screen triangle):** for each pixel `px` with field `(dir, peak, h)`:
- `sway = peak × h × swayMul × (0.35 + 0.65 × g(t − (px · dir) / waveSpeed))`. Gusts travel across the scene along the arrow instead of moving every tree in lockstep. In the shader, the travel delay is a per-pixel offset into the quantized gust phase.
- `flutter = flutterMul × h × scale × 1.2 px × (Noise(px/scale / 6 + phaseA) − 0.5)`, a two-phase cross-fade as in Water, so the noise never jumps when the phase wraps.
- `offset = dir × sway + perp(dir) × flutter`. Output `photo(px − offset)`, blended over the background by `smoothstep(0, 0.05, h) × mask(px)`. The region's soft edge (feather) and the zero height at the bottom fade the displacement out, so there's no seam.
- **Help text:** "Draw the region a little larger than the tree, including some sky, so its edges can move." Sampling sky into the region is wanted here: that's the silhouette moving. This is unlike Water, which weights samples by the mask at the sample point.
- `discard` where the field is zero.

**Swaying bulbs:** Lights computes the same `offset` at each bulb's centre (same field, same gust phase), using a shared HLSL include `WindMotion.hlsli`.

### 5.5 Lights

**Detection (Core: `LightFinder.Find(ReadOnlySpan<byte> bgra, int width, int height, int stride, RegionSet regions, double sensitivityPct) → LightList`)**
- **It runs on the whole, uncropped photo**, never on a monitor's crop. The engine and the preview hold only per-monitor crops (`EngineHost.PrepareImages` decodes `ScalingMath.ComputeSourceCrop` at roughly monitor size), so detection decodes the source file separately.
  - The decode is capped at a long side of 4096 px (`WicImageLoader` scaled decode), so a 48 MP phone photo costs about 64 MB of BGRA, once, transiently.
  - All sizes below ("imageHeight") refer to this detection image.
- **Results are stored normalized:** bulb positions in 0..1 image coordinates, and the radius as a fraction of image height. So **one `LightList` per library item** is shared by every monitor and by the preview. It's mapped to the screen through each scene's image bounds, and through Center-scaling crops, which simply leave off-screen bulbs out. The editor's "Found N lights" therefore matches the desktop.
- It only scans pixels inside the lights regions (rasterize the region mask in detection-image space, reusing `RegionMask` geometry).
- Steps:
  1. Compute luminance `L` (Rec. 709) and a local background `B` (box blur, radius `round(8 × imageHeight/1080)` px, built from a summed-area table).
  2. A pixel is a **peak** if `L ≥ Lmin`, `L − B ≥ ΔL`, and it is the maximum of its 5 × 5 neighbourhood (ties broken by position).
  3. Non-maximum suppression keeps peaks at least `max(2, 2.5 × imageHeight/1080)` px apart, brightest first.
  4. A bulb's radius is the count of pixels within 7 × 7 that are above `B + 0.5 × (L − B)`, as an equivalent circle (`sqrt(count/π)`), clamped to 1..`Rmax`.
  5. Its colour is the average of the 3 × 3 colour around the peak, normalized so the brightest channel is 1.
- **Sensitivity** `s = pct/100` (starting values, tuned in §6):
  - `Lmin = lerp(0.92, 0.55, s)` and `ΔL = lerp(0.30, 0.10, s)`;
  - `Rmax = lerp(4, 14, s) × imageHeight/1080`. Low sensitivity keeps only small bright bulbs; high sensitivity also takes bigger glows like lit windows and lanterns.
- **Cap:** 4,000 bulbs, keeping the brightest. The editor shows "Found 312 lights" under the sliders (or "No lights found here. Try a higher sensitivity.").
- `LightList` holds per bulb: normalized x, y, radius, colour (r, g, b) and a stable seed. The seed comes from the bulb's position rounded to 1/2048 of the image, so the same bulb keeps its timing across re-detections.

**When detection runs**
- **Engine:**
  - It runs once per library item that has Lights on with regions, when the wallpapers are built: decode the source at the 4096 px cap, detect, then drop the pixels. The result is shared by that item's monitors.
  - It runs again when the Lights regions or Sensitivity change: debounced by 300 ms, on a worker thread. The render thread swaps the finished list in atomically and uploads it to an immutable instance buffer. While detection runs, the previous bulbs keep twinkling.
- **Editor preview:** the same, from its own capped decode of the whole photo, debounced by 150 ms, so dragging the Sensitivity slider feels live. It gets the same result as the engine, because the input and the code are the same.
- Detection on the 4096 px-capped image (about 16 MP at most, typically far less) is expected to take tens of milliseconds. A test asserts that an 8 MP image with 16 regions finishes in under 250 ms on CI.

**Twinkle (Core `LightsFrameBuilder` + `Lights.hlsl`, `DrawInstanced(4, bulbCount)`, additive premultiplied)**
- Each bulb has its own period `T = lerp(9, 0.9, howOften)` s × `lerp(0.6, 1.4, rand)`, quantized to whole cycles per P.
- Within each cycle, a twinkle starts at a random point (a new hash per cycle, as with Glass beads). It rises over 0.12 s and decays as `exp(−t / 0.35 s)`. That reads as a sparkle-and-settle, never a hard blink.
- Between twinkles a gentle shimmer continues: `±8 % × intensity`, at 0.5–1.5 Hz (quantized).
- Drawn sprite: `colour × (core + halo) × brightness`.
  - The core is the bulb's radius, boosted by up to `+0.9 × intensity`.
  - The halo is a Gaussian of radius `r × (2 + 5 × intensity)` at `0.35 × intensity`.
  - Everything is additive, so the bulb is never darker than the photo.
- Screen position: the normalized bulb position is mapped through the scene's full-image bounds (`ImageBounds`, the whole photo as displayed, not the decoded crop), plus the wind offset (§5.4). The radius is `r × displayed image height`.
- `ActiveParticles` reports the bulb count.

### 5.6 Sparkle

`Sparkle.hlsl` is a full-screen triangle: `Draw(3, 0)`, additive.
- A jittered grid with cells of `12 × scale` px. Each pixel checks its own cell and its 8 neighbours.
- Each cell has a quantized cycle of `lerp(2, 6, rand)` s. A glint fires in that cycle only if `rand < amount × 0.35`, at a random point in the cycle (a new hash per cycle).
- A glint lasts 0.18–0.40 s and is shaped `sin(π · t/len)²`.
- **Gate:** the photo's luminance at the glint's centre, `smoothstep(0.55, 0.8, L)`, times the region mask (everywhere when there are no regions). That puts glints on snow, not on shadows or the dark sky.
- **Shape:** a bright core of radius `(0.8–2.0) × scale`, plus a four-point star.
  - The star's two thin cross arms run 4–9 px, and are rotated 0° or 45° per glint.
  - Colour: `(0.92, 0.96, 1.0)` lerped 30 % toward the photo colour.
  - Intensity: `brightness/100 × 1.2`.

### 5.7 Precision rules (binding)

These are M5 §5.7 unchanged, applied to:
- `WindGustClock`;
- the flutter phase;
- each bulb's twinkle and shimmer frequency;
- the sparkle cell cycles.

Each frame builder has the 30-simulated-day boundedness test, and a test that a slider change alters a rate but never jumps a phase.

### 5.8 Editor

```
[ Snow ] [ Rain ] [ Glass ] [ Water ]
[ Wind ] [ Lights ] [ Sparkle ]          ← tabs wrap to two rows (UniformGrid Columns=4)

Lights tab
  Lights ......................... (on)
  How often     ───────●────  40
  Intensity     ─────────●──  60
  Sensitivity   ───────●────  50
  Found 312 lights
  Regions: draw around the lights you want to twinkle.   [Add region] [Delete]
  Soft edge ───●──     Show outlines (on)     Undo  Redo
```

- **Wind tab:**
  - Switch plus the Sway, Gusts and Flutter sliders.
  - Regions in Flow mode, with the arrow as in Water.
  - Help text: "Draw around a tree or grass, a little larger than it. Drag the arrow to set the wind's direction and strength."
- **Lights tab:** as sketched. The count updates after each detection.
- **Sparkle tab:**
  - Switch plus the Amount and Brightness sliders.
  - Free regions with an "Everywhere except these" invert.
  - Help text: "Sparkle shows on bright snow. Leave it with no regions to sparkle everywhere, or draw where you want it."
- **Icons** are from WPF-UI's Fluent set: Wind uses a weather wind or squall symbol, Lights `Lightbulb24`, Sparkle `Sparkle24`. Use whichever exist in the shipped WPF-UI version.
- **Tab dots** show which effects are on.
- **Library card badges** appear for each of the three when it is enabled and, for Wind and Lights, has regions.
- Saving, live updates on the desktop (coalesced at 33 ms) and undo history all reuse the existing per-effect machinery.

### 5.9 Testing

**Core (Mac, test-first)**
- Settings validity and defaults; slot defaults when missing from a file; an M5-era `library.json` loads with the three effects off.
- `EffectRules` for each new kind; each new `EffectKind` switch arm.
- `WindField`: zero outside regions, the height weight at the bottom (0) and top (1), last region wins, the amplitude scales with the arrow.
- `LightFinder`, on synthetic images:
  - finds isolated dots on a dark gradient;
  - ignores a bright but flat area;
  - takes a large blob only at high sensitivity;
  - respects regions;
  - is capped at 4,000, keeping the brightest;
  - keeps the same seed for the same bulb after the regions change;
  - meets the performance bound.
- Frame builders: bounded after 30 days, and a slider never jumps a phase.

**Windows (CI, WARP)**
- Each new shader compiles.
- Wind: pixels outside regions equal the background; inside, they change over time; a region's bottom row doesn't move.
- Lights: never darker than the background anywhere; brighter near a bulb at some time; a bulb in a wind region moves.
- Sparkle: nothing on a dark image; glints on a bright image.
- Scene: everything off equals the background; draw order includes the new kinds.

**User checklist:** a new section "Milestone 6: wind, lights and sparkle" on the Christmas photo. Cover:
- lights on the left pine, the eaves and the fence lanterns;
- wind on the left pine (its bulbs sway too);
- sparkle on the snow;
- the Sensitivity slider;
- an hour of running without drift;
- CPU and GPU numbers in the Performance view.

### 5.10 Delivery

- **Order:** M6 starts once the updater branch is complete (its PR open), then branches from its tip. That avoids conflicts in `EngineMessages`, `EngineHost`, `AppSettings` and `SettingsView`, which both change. The updater takes `EngineProtocol.Current` to 2, and M6 to 3.
- Branch `feat/m6-wind-lights-sparkle`, stacked on `feat/in-app-updater`. Its PR targets that branch, and the user merges.
- Pre-release `v0.6.0-m6`, published after the updater's own release (`v0.5.0-…`). It's then the first build delivered through **Check for updates**.
- Docs:
  - `docs/effects-model.md` gains Wind, Lights and Sparkle sections with the tuned constants;
  - `docs/regions.md` gets the wind field;
  - `README.md` gets the effect list.

## 6. Tuning the look

As in M5, a **throwaway WebGL2 page** runs the three shaders on the user's own Christmas photo. Lights detection is ported to JS for the spike. Its controls:
- sliders for every setting;
- draggable wind regions and arrows;
- a lights region over the left pine and eaves.

- **The builder tunes the spike first**, as in M5, on the user's photo. A copy is saved as `christmas-cabin.webp` in the session notes folder `side-session-notes/local_9eab4aac-0be7-4f8b-b445-01ec5e144331/`.
- **Then the user gets the page to try.** Their reaction is a checkpoint before the three shaders are ported to HLSL, and before the `LightFinder` threshold defaults are fixed.
- Core work goes ahead meanwhile: data model, IPC, wind field, detection structure and editor plumbing.
- Starting values in this doc are marked "tuned in §6". The final numbers go to `docs/effects-model.md`, and the spike stays outside the repo (in the session notes folder).

**Adopted from the spike (2026-11-30).** The tuned constants replace this doc's starting values: wind amplitude 0.12, gust sines at 0.11, 0.23 and 0.047 Hz, flutter 3 px, gust fronts at 300 px/s at 1080 p; `Lmin = lerp(0.97, 0.80, s)` and a 7 × 7 colour window; the sparkle gate 0.45–0.75. The spike's additions were adopted too: `coreGrow` 0.6, `haloIdle` 0.15 and an **isolation ring test** in `LightFinder` (§5.5's steps plus one: reject a peak whose surroundings are bright like snow). Core counts bright arcs on the ring (keep at most 2 arcs covering at most 25 %) instead of the spike's plain 10 % fraction, which dropped strings of closely spaced bulbs. `docs/effects-model.md` has the final formulas and numbers; the steps in §5.5 stay as the starting design.

## 7. Left to the builder

- Texture formats and whether the wind field shares `FlowTexture`'s class.
- The exact gust-clock frequencies, keeping `WindModel`'s character.
- How the engine finds the image path for re-decoding (the library item's stored image).
- Thread plumbing for detection (a `Task` plus a volatile swap, or a small worker), within the rules above.
- Icons and minor wording within the existing style.
- Whether `ActiveParticles` also counts sparkle glints (it may stay 0).
