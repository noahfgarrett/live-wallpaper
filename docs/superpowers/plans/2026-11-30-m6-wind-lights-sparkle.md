# Milestone 6: Wind, Lights and Sparkle Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Three new region effects: Wind (the photo sways inside regions, each with an arrow), Lights (bulbs found in the photo, each twinkling, swaying with the wind), and Sparkle (glints on bright snow).

**Architecture:** This follows the M5 pattern end to end. New `EffectKind` members, settings and slots in Core; IPC messages; per-effect `IEffect` classes with HLSL in Rendering; engine and preview wiring; and editor tabs. All math that can be portable goes in Core and is tested on the Mac:
- the wind field;
- the gust clock;
- bulb detection;
- the twinkle and sparkle frame builders.

Shaders are verified on CI with WARP, after a throwaway WebGL2 tuning spike on the user's photo.

**Tech Stack:** C# / .NET 10, Direct3D 11 via Vortice (HLSL compiled at runtime, `ps_5_0`), WPF + WPF-UI, xunit.v3. No new packages.

**Spec:** `docs/superpowers/specs/2026-11-30-m6-wind-lights-sparkle-design.md` (approved 2026-11-30, "Approve it"). Read it, plus M5's `docs/superpowers/specs/2026-11-19-m5-rain-glass-water-design.md` §5.7, and `docs/effects-model.md`.

## Global Constraints

- **Base:** branch `feat/m6-wind-lights-sparkle` from the final tip of `feat/in-app-updater` (whose `EngineProtocol.Current` is 2). M6 sets it to **3**.
- **No new packages.** No `!` without a reason comment. TreatWarningsAsErrors stays on, with 0 warnings on CI.
- **Library file:** `LibraryDocument.CurrentSchemaVersion` stays 1. New slots are init properties of the form `init => _x = value ?? XSlot.Default`. The JSON source generator sets missing properties to `default`, so never rely on an initializer for a missing field (this bit the updater too).
- **Precision rules (M5 §5.7) are binding:**
  - clocks are kept in double on the CPU;
  - the shader gets `frac(clock / 3600)`;
  - per-instance frequencies are quantized to whole cycles per 3600 s;
  - there are no setting-dependent wrap spans;
  - each frame builder has a test that the values stay bounded after 30 simulated days, and a test that a slider never jumps a phase.
- **Performance:**
  - no allocations per frame;
  - `Render` returns at once when the effect is off or has nothing to draw;
  - expensive work happens only on a geometry or settings change;
  - bulb detection never runs on a render thread.
- **Caps:** 4,000 bulbs; a 4096 px long side for the detection decode; 16 regions and 64 points (the existing `RegionSet` limits).
- **Copy, exactly as in the spec §5.8:**
  - "Found {n} lights" / "No lights found here. Try a higher sensitivity.";
  - Wind help: "Draw around a tree or grass, a little larger than it. Drag the arrow to set the wind's direction and strength.";
  - Sparkle help: "Sparkle shows on bright snow. Leave it with no regions to sparkle everywhere, or draw where you want it."
- **Tests:** run the Mac tests with `PATH="$HOME/.dotnet:$PATH" dotnet test -c Release`. Windows tests run on CI.

## Review Focus

1. **An M5 or updater-era `library.json`:** it loads with Wind, Lights and Sparkle off, and nothing else changes (Task 1).
2. **Lights inside a Wind region:** the bulb's glow moves exactly with the swaying pixels, not one frame behind and not at a different amplitude (Task 7 WARP test: a bulb in a wind region moves, and the shader shares `WindMotion.hlsli`).
3. **Center scaling, and two monitors at different resolutions:** the same bulbs appear in the same places on both, and bulbs outside the crop aren't drawn. The bulb list is normalized and shared (Task 4 maps it; Task 8 shares it per item).
4. **Dragging the Sensitivity slider quickly:** detection is debounced, runs off the render thread, keeps the old bulbs until the new list is ready, and never piles up concurrent runs (Task 8: the latest-request-wins test on the detection scheduler).
5. **A wind region at the photo's edge, or overlapping another:** no tearing or smearing, and no sampling outside the image. Sampling is clamped to the image bounds (Task 7 WARP test: a pixel outside the regions equals the background, even next to a region).

---

### Task 1: Data model for the three new kinds

**Files:**
- Modify:
  - `src/LiveWallpaper.Core/Models/EffectKind.cs`
  - `Models/EffectSlots.cs`
  - `Models/LibraryItem.cs`
  - `Models/EffectRules.cs`
  - `src/LiveWallpaper.Core/Library/LibraryStore.cs` (`Validate`, `RepairItem`, `ValidateEffects`)
- Create: `Models/WindSettings.cs`, `Models/LightsSettings.cs`, `Models/SparkleSettings.cs`
- Modify the switch arms over `EffectKind` that throw on unknown kinds, so the app still runs with no effect classes yet:
  - `src/LiveWallpaper.Rendering/WallpaperScene.cs` `DrawOrder`, in the order Wind 0, Water 1, Lights 2, Sparkle 3, Rain 4, Snow 5, Glass 6;
  - `src/LiveWallpaper.App/Preview/PreviewRenderer.cs` `SetRegions` (store the regions; no effect yet);
  - `src/LiveWallpaper.App/Views/EditorView.xaml.cs`: `ModeOf` (Wind → Flow, Lights → Free, Sparkle → Free), `RegionsOf`, `WithRegions` and `RegionCopy.For`.
- Test:
  - `tests/LiveWallpaper.Core.Tests/EffectSettingsTests.cs`
  - `LibraryStoreTests.cs`
  - a new `Regions/EffectRulesNewKindsTests.cs`

**Interfaces (produces):**
- `EffectKind.Wind` / `.Lights` / `.Sparkle`, with JSON names `"wind"`, `"lights"` and `"sparkle"`.
- `WindSettings(bool Enabled = false, double SwayPct = 50, double GustsPct = 50, double FlutterPct = 40)`.
- `LightsSettings(bool Enabled = false, double HowOftenPct = 40, double IntensityPct = 60, double SensitivityPct = 50)`.
- `SparkleSettings(bool Enabled = false, double AmountPct = 40, double BrightnessPct = 60)`.
- Each has `IsValid`, like `WaterSettings`.
- `WindSlot`, `LightsSlot` and `SparkleSlot` `(XSettings Settings, RegionSet Regions)`, each with `Default`.
- `LibraryItem.Wind`, `.Lights` and `.Sparkle`.
- `EffectRules`:
  - Wind follows Water's rules: no invert, a missing `Flow` repaired to `DefaultFlow`, a finite `Flow` clamped, an invalid `Flow` makes the file invalid;
  - Lights: no invert (repair sets it to false);
  - Sparkle: free, invert allowed.

- [ ] **Step 1: Failing tests**
  - `Settings_Defaults_AreSpecValues` (for each of the three);
  - `Settings_RejectOutOfRange` (−1, 101, NaN for each field);
  - `Load_M5LibraryWithoutNewSlots_HasThemOff`: use the existing M5 fixture style; assert `Wind.Settings.Enabled == false` and `Lights.Regions.Regions` is empty;
  - `SaveThenLoad_RoundTripsNewSlots`;
  - `Repair_WindMissingFlow_GetsDefault`;
  - `IsValid_WindInvalidFlow_False`;
  - `Repair_LightsInvert_Cleared`;
  - `Repair_SparkleInvert_Kept`;
  - `EffectKind_JsonNames` (`"wind"`, `"lights"`, `"sparkle"`, round trip; an integer is rejected).
- [ ] **Step 2: Run them and see them fail.**
- [ ] **Step 3: Implement.** Add every switch arm listed above. `RegionCopy.For`:
  - Wind: no invert label, "Add region", the Wind help copy;
  - Lights: no invert, "Add region", "Draw around the lights you want to twinkle.";
  - Sparkle: invert "Sparkle everywhere except the regions", the Sparkle help copy.
- [ ] **Step 4: Build the solution (0 warnings) and run all tests.**
- [ ] **Step 5: Commit:** `feat(core): wind, lights and sparkle settings, slots and rules`

### Task 2: IPC messages and protocol 3

**Files:**
- Modify: `src/LiveWallpaper.Core/Ipc/EngineMessages.cs`, `Ipc/EngineProtocol.cs`
- Modify `src/LiveWallpaper.Engine/EngineHost.cs` `Handle`: validate (`IsValid`, otherwise `Failed("X settings must be between 0 and 100%.")`) and store the settings on the matching `ActiveWallpaper`. Applying them to effects comes in Task 9.
- Test: `tests/LiveWallpaper.Core.Tests/Ipc/IpcTests.cs`

**Interfaces (produces):**
- `UpdateWind(Guid LibraryItemId, WindSettings Wind)`, discriminator `"wind"`.
- `UpdateLights(Guid LibraryItemId, LightsSettings Lights)`, discriminator `"lights"`.
- `UpdateSparkle(Guid LibraryItemId, SparkleSettings Sparkle)`, discriminator `"sparkle"`.
- `EngineProtocol.Current = 3`.

- [ ] **Step 1: Failing tests.** Add the three messages to `Requests_RoundTripWithTypeDiscriminator`. Add `UpdateRegions_RoundTripCarriesNewKinds`, and `NeedsReplacement_TrueForProtocol2` (`Assert.Equal(3, EngineProtocol.Current)`).
- [ ] **Step 2: Fail. Step 3: Implement. Step 4: Pass, and build the solution.**
- [ ] **Step 5: Commit:** `feat(ipc): wind, lights and sparkle messages, protocol 3`

### Task 3: Wind field and gust clock (Core)

**Files:**
- Create: `src/LiveWallpaper.Core/Wind/WindField.cs`, `Wind/WindGustClock.cs`, `Wind/WindFrameBuilder.cs`
- Move the arrow clamp shared with Water into `src/LiveWallpaper.Core/Regions/ArrowModel.cs`: `ClampArrow(RegionPoint flow, double imageAspect)`, `MinArrow` and `MaxArrow`. Make `WaterModel.ClampArrow` call it, or replace its callers (builder's call), with no behaviour change. `WaterModelTests` stay green.
- Test: `tests/LiveWallpaper.Core.Tests/Wind/WindFieldTests.cs`, `Wind/WindGustClockTests.cs`

**Interfaces (produces):**
- `public sealed record WindImage(int Width, int Height, float[] Pixels)`: RGBA interleaved. RG holds the unit direction on screen, B the peak amplitude in target px (before the Sway multiplier), and A the shaped height weight `h^1.5`. It uses quarter resolution: `Downscale = 4`, `ceil(target / 4)` cells, the same as `FlowField`.
- `public static WindImage? WindField.Build(RegionSet wind, RectangleF imageBounds, Size target)`. It returns null when there are no regions. The peak is `|arrow|aspect × 0.08 × imageBounds.Height` (spec §5.4; the 0.08 is tuned in Task 6). The last region wins where regions overlap.
- `public sealed class WindGustClock(uint seed)`, with `public double Step(double dtSec, double gustsPct)`.
  - It returns a gust value `g` in [0, 1], and exposes `double Phase0`, `Phase1` and `Phase2`: the `frac(t / 3600)`-based phases of three quantized sines (base frequencies 0.071, 0.113 and 0.029 Hz, as in `WindModel`, rounded to whole cycles per 3600 s).
  - Gusts at 0 gives exactly 0.5.
  - It also advances a flutter phase `FlutterPhase` in [0, 1), with a 1.7 s cycle.
- `public struct WindFrameConstants` (16-byte aligned: ImageDest, Resolution, phases, Sway, Flutter, Scale, WaveSpeed, FieldUvPerPx) and `WindFrameBuilder.Build(WindGustClock clock, WindSettings settings, RectangleF imageBounds, Size target, Size fieldSize, ref WindFrameConstants result)`.

- [ ] **Step 1: Failing tests**
  - `Build_NoRegions_ReturnsNull`;
  - `Build_ZeroOutsideRegions`;
  - `Build_HeightWeight_ZeroAtBottomOneAtTop` (a box region: the bottom row's A ≈ 0, the top row's A ≈ 1);
  - `Build_AmplitudeScalesWithArrowLength` (a doubled arrow doubles B, within the clamp);
  - `Build_LastRegionWins`;
  - `Build_DirectionIsUnitAndFollowsArrow`;
  - `GustClock_StaysInUnitRange_After30Days` (step 1/60 s for 30 days at 0, 50 and 100 %: g, every phase and the flutter phase stay in [0, 1], and are finite);
  - `GustClock_ZeroGusts_IsSteady`;
  - `GustClock_SliderChange_DoesNotJumpPhase` (change gustsPct mid-run; the phases are continuous: delta < 2 × dt × the max frequency);
  - `FrameBuilder_ValuesBounded_After30Days`;
  - `ArrowModel_MatchesPreviousWaterClamp` (table of inputs).
- [ ] **Step 2: Fail. Step 3: Implement. Step 4: Pass.**
- [ ] **Step 5: Commit:** `feat(core): wind field and gust clock`

### Task 4: Bulb detection (Core)

**Files:**
- Create: `src/LiveWallpaper.Core/Lights/LightFinder.cs`, `Lights/LightList.cs`
- Test: `tests/LiveWallpaper.Core.Tests/Lights/LightFinderTests.cs`

**Interfaces (produces):**
- `public readonly record struct Bulb(float X, float Y, float Radius, float R, float G, float B, uint Seed)`. X and Y are normalized to 0..1 of the image, and Radius is a fraction of the image height.
- `public sealed record LightList(IReadOnlyList<Bulb> Bulbs)`, with `Empty`.
- `public static LightList LightFinder.Find(ReadOnlySpan<byte> bgra, int width, int height, int stride, RegionSet regions, double sensitivityPct)`. It returns `Empty` when there are no regions.
  - Region mask: `RegionMask.Build(regions, new RectangleF(0, 0, width, height), new Size(width, height))`. The mask may be downscaled (`MaskImage` size); sample it at `x × mask.Width / width`.
  - The algorithm and constants are exactly spec §5.5 steps 1–5 and the Sensitivity mapping.
  - Seed = hash of `(round(X × 2048), round(Y × 2048))`.
  - Cap 4,000, keeping the brightest.
- `public static (int Width, int Height) LightFinder.DetectionSize(int sourceWidth, int sourceHeight)`: scale to a long side of at most 4096, never upscaling.
- `public static RectangleF LightFinder.ToScreen(Bulb bulb, RectangleF imageBounds)`, returning (centre x, centre y, radius px, 0). Used by Task 7 and by tests for Center crops.

- [ ] **Step 1: Failing tests.** Synthetic BGRA images built in the test (a dark gradient background plus drawn dots and blobs):
  - `Find_IsolatedDots_FoundAtTheirCentres` (5 dots: count 5, positions within 1 px);
  - `Find_BrightFlatArea_NotALight`;
  - `Find_LargeBlob_OnlyAtHighSensitivity` (a 20 px blob: 0 at 0 %, 1 at 100 %);
  - `Find_RespectsRegions`;
  - `Find_NoRegions_Empty`;
  - `Find_CapsAt4000_KeepingBrightest`;
  - `Find_SameBulbSameSeed_AfterRegionsChange`;
  - `Find_ColourIsNormalized` (the brightest channel is 1);
  - `Find_8Megapixels16Regions_Under250ms` (a Stopwatch, best of 3);
  - `DetectionSize_CapsLongSideAt4096_NoUpscale`;
  - `ToScreen_MapsThroughImageBounds` (including a Center-style bounds larger than the target).
- [ ] **Step 2: Fail. Step 3: Implement** (summed-area table for B, a 5 × 5 max test, then sort and suppress). **Step 4: Pass.**
- [ ] **Step 5: Commit:** `feat(core): find twinkling lights in a photo`

### Task 5: Twinkle and sparkle frame builders (Core)

**Files:**
- Create: `src/LiveWallpaper.Core/Lights/LightsFrameBuilder.cs`, `src/LiveWallpaper.Core/Sparkle/SparkleFrameBuilder.cs`, `Sparkle/SparkleClock.cs`
- Test: `tests/LiveWallpaper.Core.Tests/Lights/LightsFrameBuilderTests.cs`, `Sparkle/SparkleFrameBuilderTests.cs`

**Interfaces (produces):**
- `LightsClock`, with `double Step(double dtSec)` returning `frac(t / 3600)` in double.
  - The per-bulb period from spec §5.5, `lerp(9, 0.9, howOften) × lerp(0.6, 1.4, rand)`, is quantized in the shader as `cycles = max(1, round(3600 / T))`.
  - A How-often change must not jump a phase, so the shader takes the **time phase** plus a `HowOften` constant, and the period quantization means a changed slider only changes the cycle count. A test pins down that the twinkle value at a fixed bulb is continuous across a slider change, within the 0.12 s rise.
- `public struct LightsFrameConstants` and `LightsFrameBuilder.Build(double timePhase, LightsSettings settings, RectangleF imageBounds, Size target, ref LightsFrameConstants result)`.
- `public static void LightsFrameBuilder.WriteInstances(LightList list, Span<LightInstance> destination)`: blittable per-bulb instance data (position, radius, colour, seed) for an immutable buffer.
- `SparkleClock` (the time phase) and `SparkleFrameBuilder.Build(double timePhase, SparkleSettings settings, RectangleF imageBounds, Size target, bool hasRegions, ref SparkleFrameConstants result)`.

- [ ] **Step 1: Failing tests**
  - `LightsClock_StaysInUnitRange_After30Days`;
  - `SparkleClock_StaysInUnitRange_After30Days`;
  - `LightsFrame_ValuesBounded_After30Days`;
  - `WriteInstances_CopiesEveryBulb`;
  - `WriteInstances_ThrowsWhenDestinationTooSmall`;
  - `SparkleFrame_NoRegionsFlag_Set`;
  - `HowOftenChange_DoesNotJumpTimePhase`.
- [ ] **Step 2: Fail. Step 3: Implement. Step 4: Pass.**
- [ ] **Step 5: Commit:** `feat(core): twinkle and sparkle frame data`

### Task 6: Tuning spike (throwaway, outside the repo) — user checkpoint

**Files:** `side-session-notes/local_9eab4aac-0be7-4f8b-b445-01ec5e144331/m6-spike/index.html` (one file, WebGL2, no network), loading `christmas-cabin.webp` from the same folder.

- [ ] **Step 1: Build the page.** Port to GLSL:
  - Wind, from spec §5.4: the field is computed in JS from draggable quads with arrows.
  - Lights, from §5.5: `LightFinder` ported to JS, with a draggable region and a "Found N" readout.
  - Sparkle, from §5.6.
  - Sliders for every setting.
- [ ] **Step 2: Builder tunes it** on the photo (the left pine with its lights, the eaves, the fence lanterns, the snow in the foreground), adjusting the constants marked "tuned in §6". Record the final values in a `TUNED` block at the top of the file.
- [ ] **Step 3: Send the page to the user** (SendUserFile, render), and ask for their reaction. **The HLSL work in Task 7 waits for this answer.** Tasks 8–9 plumbing may proceed meanwhile.
- [ ] **Step 4: Fold their feedback in.** Write the final constants into `docs/effects-model.md` (new sections "Wind", "Lights" and "Sparkle") and into the `LightFinder` defaults (Task 4's thresholds; re-run its tests). Commit: `docs: wind, lights and sparkle model`.

### Task 7: The three effects (Rendering + HLSL)

**Files:**
- Create:
  - `src/LiveWallpaper.Rendering/WindEffect.cs`, `WindTexture.cs` (R32G32B32A32_Float, recreated only on a size change, like `FlowTexture`)
  - `LightsEffect.cs`, `SparkleEffect.cs`
  - `Shaders/Wind.hlsl`, `Shaders/WindMotion.hlsli`, `Shaders/Lights.hlsl`, `Shaders/Sparkle.hlsl`
- Modify:
  - `IEffect.cs`: `EffectInputs` gains `ID3D11ShaderResourceView? WindField`, the field size, and the wind constants needed by `WindMotion.hlsli`.
  - `WallpaperScene.cs`: after the Wind effect has drawn, put its field into the inputs for later effects.
- Test (Windows):
  - `tests/LiveWallpaper.Windows.Tests/WindEffectTests.cs`, `LightsEffectTests.cs`, `SparkleEffectTests.cs`
  - `ShaderCompilerTests.cs` (+3)
  - `SceneTests.cs` (all seven off equals the background; draw order)

**Interfaces:**
- `WindEffect(GpuDevice gpu, uint seed)`, `LightsEffect(GpuDevice gpu, uint seed)`, `SparkleEffect(GpuDevice gpu, uint seed)`, each with `Apply(XSettings)`, the M5 `Volatile` pattern.
- `LightsEffect.SetLights(LightList list)` is thread-safe: it stores the list, and the render thread uploads it on the next `Render` into an immutable buffer, re-created only when the list changes.
- The shader math is exactly spec §5.4–5.6 with the Task 6 constants.
- `WindMotion.hlsli` exposes `float2 WindOffset(float2 px)`, used by both `Wind.hlsl` (photo sampling, clamped to the image bounds) and `Lights.hlsl` (the bulb centre).

- [ ] **Step 1: Failing WARP tests**
  - Wind:
    - `Wind_OutsideRegion_EqualsBackground`;
    - `Wind_InsideRegion_ChangesOverTime`;
    - `Wind_BottomRowOfRegion_DoesNotMove`;
    - `Wind_NoRegions_DrawsNothing`;
    - `Wind_NextToRegion_PixelsUnchanged` (Review Focus 5).
  - Lights:
    - `Lights_NeverDarkerThanBackground`;
    - `Lights_BrighterNearBulb_AtSomeTime`;
    - `Lights_BulbInWindRegion_Moves` (Review Focus 2);
    - `Lights_NoBulbs_DrawsNothing`.
  - Sparkle:
    - `Sparkle_DarkImage_Nothing`;
    - `Sparkle_BrightImage_HasGlints`.
  - Scene:
    - `Scene_AllSevenOff_FrameEqualsBackground`;
    - the draw order includes the new kinds.
  - Shader compilation: `Wind_Compiles`, `Lights_Compiles`, `Sparkle_Compiles`.
- [ ] **Step 2: Implement** (Mac build only; the HLSL compiles on CI). **Step 3: Push and watch CI** (`gh run watch`). Expected: green, 0 warnings. Re-diagnose any failure from the log; don't patch blind.
- [ ] **Step 4: Commit:** `feat(rendering): wind, lights and sparkle effects` (split per effect if the diff is large).

### Task 8: Detection scheduling and the engine

**Files:**
- Create: `src/LiveWallpaper.Core/Lights/DetectionScheduler.cs`, a debounced latest-wins runner, generic over the work so it can be tested on the Mac.
- Modify: `src/LiveWallpaper.Engine/EngineHost.cs` (`AttachAndShow`, `ActiveWallpaper`, `Handle`, and the per-item light lists)
- Test: `tests/LiveWallpaper.Core.Tests/Lights/DetectionSchedulerTests.cs`

**Interfaces:**
- `public sealed class DetectionScheduler<TInput, TResult>(TimeSpan debounce, Func<TInput, CancellationToken, TResult> work, Action<TResult> publish, TimeProvider time)`.
  - `void Request(TInput input)`: the latest request wins; at most one run at a time; a newer request cancels the token of a run in progress, and that run's result isn't published.
  - `void Dispose()`.
- **Engine:**
  - For each library item with Lights on and regions, it builds one `LightList` on attach: `WicImageLoader.Load(path, null, LightFinder.DetectionSize(…))`, then `LightFinder.Find`, then the pixels are dropped. Every monitor showing that item gets `SetLights(list)`.
  - On `UpdateRegions(Lights)` or `UpdateLights` with a Sensitivity change, it calls `scheduler.Request(...)` with a 300 ms debounce.
  - Wind, Lights and Sparkle effects are constructed in `AttachAndShow`, with seeds `Seed(monitor.Id) ^` distinct constants. `Handle` applies their settings.

- [ ] **Step 1: Failing scheduler tests**
  - `Request_Debounces` (3 requests within 100 ms: 1 run, with the last input);
  - `Request_DuringRun_CancelsAndRunsLatest`;
  - `Result_OfCancelledRun_NotPublished`;
  - `Dispose_StopsPendingRun`.
  - Use `FakeTimeProvider`-style control: the repo has `FixedTimeProvider`; add a small manual one in the tests if needed.
- [ ] **Step 2: Fail. Step 3: Implement the scheduler, then the engine wiring. Step 4: Pass, and build the solution.**
- [ ] **Step 5: Commit:** `feat(engine): wind, lights and sparkle on the desktop`

### Task 9: Preview and editor

**Files:**
- Modify:
  - `src/LiveWallpaper.App/Preview/PreviewRenderer.cs` (settings fields, `SetWind`, `SetLights`, `SetSparkle`, `BuildScene`, `SceneEffects`, and its own `DetectionScheduler` with a 150 ms debounce that publishes the "Found N" count back to the UI)
  - `Preview/PreviewHost.cs` (forwarding and replay)
  - `Views/EditorView.xaml(.cs)`: three tabs; `UniformGrid Columns="4"` wraps to two rows; panels, coalescers, `CurrentX` and `OnXChanged`, `ShowTabLayout`, `UpdateTabDots`, and the lights count text
  - `Views/LibraryCard.cs` and `LibraryView.xaml` (badges)

- [ ] **Step 1: Implement.** It follows the Water tab's code exactly. The tab icons are WPF-UI 4.3.0 symbols:
  - Wind: `WeatherSqualls24` if it exists in `SymbolRegular`, otherwise `WeatherDuststorm24`;
  - Lights: `Lightbulb24`;
  - Sparkle: `Sparkle24`.
  Check each name in `Wpf.Ui.xml` before using it.
- [ ] **Step 2: Build the solution with 0 warnings, and run all tests.**
- [ ] **Step 3: Commit:** `feat(app): editor tabs for wind, lights and sparkle`

### Task 10: Docs, checklist, CI and PR

- [ ] **Docs:**
  - `docs/regions.md`: wind field;
  - `README.md`: the effect list under "Using it";
  - `docs/windows-test-checklist.md`: a new section "Milestone 6: wind, lights and sparkle", covering spec §5.9 on the Christmas photo.
- [ ] **Push, and get CI green** with 0 warnings.
- [ ] **Commit:** `docs: Milestone 6 checklist and effect docs`.
- [ ] **Open the PR** `feat/m6-wind-lights-sparkle` → `feat/in-app-updater`. In the body, say the user publishes the `v0.6.0-m6` pre-release after the updater's.
