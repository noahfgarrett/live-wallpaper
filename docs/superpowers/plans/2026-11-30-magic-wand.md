# Magic Wand Selector Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A Photoshop-style magic wand in the region editor: click or brush to grab similar colours, Alt to remove, and the result becomes ordinary editable vertices with the strength arrow kept, while corners the user placed by hand survive later grabs.

**Architecture:** All selection logic is pure Core code in `src/LiveWallpaper.Core/Regions/Wand/` working on a ≤ 2048 px BGRA copy of the photo: flood fill → pixel mask ops → contour trace → simplify to ≤ 64 points → stitch into the existing outline. `RegionEditor` gains one `ApplyGrab` entry point that decides where a grab goes and commits one undo step. A small Core `WandTool` holds the on/off/Esc/W rules so they're testable. The App wires the toggle, slider, keys, pointer routing and a work-image decode; Rendering gains a tint renderer for the live grab.

**Tech Stack:** .NET 10, C#, WPF + WPF-UI 4.3.0, Vortice D3D11, HLSL (runtime-compiled embedded resources), xunit.v3.

**Spec:** `docs/superpowers/specs/2026-11-30-magic-wand-design.md`

## Global Constraints

- No new dependencies. No engine, IPC, settings-file or `EngineProtocol` change.
- TreatWarningsAsErrors; no `!` / null-forgiving without a reason in a comment; nullable on.
- `RegionSet.MaxRegions` 16, `RegionSet.MaxPoints` 64, `RegionGeometry.MinPoints` 3 — every region the wand produces obeys them.
- Work image: whole uncropped photo, long side ≤ **2048** px, aspect kept.
- Seed colour: mean of the **3 × 3** pixels around the seed. Match: max(|ΔR|,|ΔG|,|ΔB|) ≤ threshold. Tolerance slider **0–100, default 30**, threshold = round(tolerance × 128 / 100).
- Flood: **8-connected**, limited to the desktop-visible part of the photo (`RegionView(imageBoundsOnRender, _renderSize, 1).VisibleBounds`, not the zoomed view).
- Brush: pointer path sampled every **4 screen px**; samples already inside the stroke's grab are skipped.
- Gap closing radius: **6 px at a 2048 px long side**, scaled by `workLongSide / 2048`, min 1. Specks: pieces < **0.05 %** of the image area are dropped. Only outer boundaries are traced (no holes).
- Wind tab: an adding grab is dilated by **1 % of the image height** before merging. Removing grabs and other tabs are never grown.
- Changed zone for hand-point preservation = old XOR new mask, grown by closing radius + **2** px.
- Over-budget: simplify new stretches harder first; only if kept corners alone exceed 64, re-simplify everything and report "The outline was simplified to fit 64 corners."
- 16-region overflow message: "That would need more than 16 regions; the smallest pieces were left out."
- Decode messages: tooltip "Getting the photo ready…" while decoding; "The magic wand couldn't read this photo." on failure (logged with `Log.Error("editor", "event=wand-decode-failed", ex)`).
- One undo step per completed click/stroke; undo restores the exact previous `RegionSet`.
- Speed: on a 2048 × 1365 work image, one click (flood + outline) ≤ 100 ms; one brush-sample flood ≤ 16 ms (Release). CI tests assert 3× these.
- Where a grab goes: Shift → new region; else the region the stroke **started inside** (topmost); else the selected region if touched; else the topmost touched region; else new region (`EffectRules.DefaultFlowFor` on Flow tabs). "Touched" = overlap after gap closing. Receiver becomes selected.
- Remove: from the selected region, or every overlapped region if none selected. Splits → each kept piece its own region with a copy of `Flow`; fully removed → region deleted.
- Keys: **W** toggles the wand; **Esc** clears the selection, or with none selected turns the wand off; tab switch and hiding outlines turn it off. Glass tab: no wand.
- In wand mode a press on the selected region's corner handle or arrow handle drags it as today; any other left press grabs. Right/middle/Space pan and right-click corner removal are unchanged.
- Core tests: `PATH="$HOME/.dotnet:$PATH" dotnet test tests/LiveWallpaper.Core.Tests -c Release --filter "FullyQualifiedName~<Class>"`. Windows tests run only on CI (windows-latest, WARP).
- Conventional commits ending with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.

## Review Focus

1. **Grab on a region that sits partly outside the desktop-visible crop (Center scaling):** kept corners outside the crop must stay exactly where they were; new corners land inside. Test in Task 4.
2. **A grab that touches nothing and is smaller than the speck limit (a click on a 1-px star):** nothing changes, no empty region, no undo step. Test in Task 5.
3. **Undo/redo mid-stroke or tab switch mid-stroke:** the stroke is cancelled, no half-grab is committed, the tint disappears. Test in Task 6 (`WandTool`).
4. **Region already at 64 points receives a grab:** stays ≤ 64, polygon remains simple. Test in Task 4.
5. **Photo replaced while the editor is open, or decode still running when a click arrives:** the wand is disabled until the new image is ready; a click before then does nothing. Test in Task 6.

---

### Task 1: Pixel masks and the work image

**Files:**
- Create: `src/LiveWallpaper.Core/Regions/Wand/WandImage.cs`
- Create: `src/LiveWallpaper.Core/Regions/Wand/PixelMask.cs`
- Test: `tests/LiveWallpaper.Core.Tests/Regions/Wand/PixelMaskTests.cs`, `tests/LiveWallpaper.Core.Tests/Regions/Wand/WandImageTests.cs`

**Interfaces:**
- Produces:
  - `public sealed record WandImage(int Width, int Height, byte[] Bgra)` (tight stride = Width × 4); `public static (int Width, int Height) WorkSize(int sourceWidth, int sourceHeight)` (long side ≤ 2048, never upscales, min 1); `public static WandImage FromBgra(ReadOnlySpan<byte> bgra, int width, int height, int stride)`.
  - `public sealed class PixelMask` with `int Width`, `int Height`, `bool this[int x, int y]` (get/set), `int Count`, `static PixelMask Rasterize(IReadOnlyList<RegionPoint> polygon, int width, int height)` (normalized points; pixel centres inside by nonzero winding), `PixelMask Clone()`, `void UnionWith(PixelMask)`, `void ExceptWith(PixelMask)`, `PixelMask Dilate(int radius)`, `PixelMask Erode(int radius)`, `PixelMask Close(int radius)` (dilate then erode, disc structuring element), `bool Overlaps(PixelMask)`, `PixelMask Xor(PixelMask)`, `IReadOnlyList<PixelMask> Pieces(int minPixels)` (8-connected components, each with holes filled, pieces below `minPixels` dropped, largest first).

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void WorkSize_CapsLongSideAt2048() { Assert.Equal((2048, 1365), WandImage.WorkSize(6000, 4000)); Assert.Equal((800, 600), WandImage.WorkSize(800, 600)); }
[Fact] public void FromBgra_DropsRowPadding() { /* 2x2 image, stride 12: Bgra.Length == 16 and pixel (1,1) bytes copied */ }
[Fact] public void Rasterize_SquareCoversItsPixels() { var m = PixelMask.Rasterize([new(0.25,0.25), new(0.75,0.25), new(0.75,0.75), new(0.25,0.75)], 100, 100); Assert.InRange(m.Count, 2401, 2601); Assert.True(m[50,50]); Assert.False(m[10,10]); }
[Fact] public void Close_BridgesAGapNarrowerThanTwiceTheRadius() { /* two 20x20 blocks 4 px apart → Close(3).Pieces(1).Count == 1 */ }
[Fact] public void Close_KeepsAGapWiderThanTwiceTheRadius() { /* blocks 20 px apart → Close(3).Pieces(1).Count == 2 */ }
[Fact] public void Pieces_FillHoles() { /* ring: outer disc r=30 minus inner r=10 → single piece whose [centre] is true */ }
[Fact] public void Pieces_DropSpecksBelowMinimum() { /* 30x30 block + 3 single pixels → Pieces(10).Count == 1 */ }
[Fact] public void Pieces_AreLargestFirst() { /* 10x10 and 30x30 blocks → Pieces(1)[0].Count == 900 */ }
[Fact] public void ExceptWith_RemovesOverlap() { /* a.ExceptWith(b) leaves a's pixels not in b */ }
```

- [ ] **Step 2: Run to verify they fail** — `... --filter "FullyQualifiedName~Wand"` → compile errors (types missing).
- [ ] **Step 3: Implement `WandImage` and `PixelMask`.** Store bits as `byte[]` (0/1) for speed. Dilate/Erode with a disc via a precomputed per-row half-width table (separable is not exact for discs; per-row spans are). Hole fill = flood the background from the mask border inside the piece's bounding box + 1, then invert.
- [ ] **Step 4: Run to verify they pass.**
- [ ] **Step 5: Commit** — `feat(wand): pixel masks and the work image`

### Task 2: Flood grab and brush strokes

**Files:**
- Create: `src/LiveWallpaper.Core/Regions/Wand/WandGrab.cs`
- Test: `tests/LiveWallpaper.Core.Tests/Regions/Wand/WandGrabTests.cs`

**Interfaces:**
- Consumes: `WandImage`, `PixelMask` (Task 1).
- Produces:
  - `public readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)` (exclusive Right/Bottom) with `static PixelRect From(NormalizedRect r, int width, int height)`.
  - `public static class WandGrab`: `int ThresholdFor(double tolerancePct)`; `int ClosingRadiusFor(int width, int height)` (max(1, round(6 × longSide / 2048))); `int MinPiecePixels(int width, int height)` (max(1, ceil(0.0005 × width × height))); `(byte B, byte G, byte R) SeedColour(WandImage image, int x, int y)` (3 × 3 mean, clipped at edges); `void Flood(WandImage image, int x, int y, int threshold, PixelRect limit, PixelMask into)` (adds to `into`; no-op when the seed is outside `limit`).
  - `public sealed class WandStroke(WandImage image, int threshold, PixelRect limit)`: `PixelMask Grab { get; }`, `void AddSample(int x, int y)` (skips when `Grab[x,y]` is already set), `static IReadOnlyList<RegionPoint> SamplePath(RegionPoint fromScreen, RegionPoint toScreen, double spacingPx = 4)` (points after `from`, every 4 px, always including `to`).

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void ThresholdFor_MapsSliderToChannelDifference() { Assert.Equal(0, WandGrab.ThresholdFor(0)); Assert.Equal(38, WandGrab.ThresholdFor(30)); Assert.Equal(128, WandGrab.ThresholdFor(100)); }
[Fact] public void Flood_GrabsTheDiscOnly() { /* 200x200 white bg, red disc r=50 at centre; flood at centre, threshold 38 → Count within 2% of π·50² and [5,5] false */ }
[Fact] public void Flood_ToleranceZeroGrabsExactColourOnly() { /* left half (100,100,100), right half (110,100,100); threshold 0 from left → Count == left half */ }
[Fact] public void Flood_HigherToleranceCrossesAGradientStep() { /* same image, threshold 10 → Count == whole image */ }
[Fact] public void Flood_IsEightConnected() { /* diagonal line of red pixels on white → whole line grabbed */ }
[Fact] public void Flood_StopsAtTheLimit() { /* uniform image, limit = left half → no pixel with x ≥ 100 */ }
[Fact] public void SeedColour_AveragesTheNeighbourhood() { /* centre pixel black, 8 neighbours white → mean ≈ (227,227,227) */ }
[Fact] public void Stroke_AcrossTwoTouchingPatchesGrabsBoth() { /* left red, right blue; samples along a horizontal line → Grab covers both */ }
[Fact] public void ClosingRadiusAndSpeckSize_ScaleWithTheWorkImage() { Assert.Equal(6, WandGrab.ClosingRadiusFor(2048, 1365)); Assert.Equal(3, WandGrab.ClosingRadiusFor(1024, 768)); Assert.Equal(1398, WandGrab.MinPiecePixels(2048, 1365)); }
[Fact] public void SamplePath_StepsEveryFourPixelsAndEndsAtTarget() { var p = WandStroke.SamplePath(new(0,0), new(10,0)); Assert.Equal([new(4,0), new(8,0), new(10,0)], p); }
```

- [ ] **Step 2: Run to verify they fail.**
- [ ] **Step 3: Implement.** Flood with an explicit `int` stack of pixel indices and a visited `byte[]` reused per stroke (no recursion).
- [ ] **Step 4: Run to verify they pass.**
- [ ] **Step 5: Commit** — `feat(wand): flood grab and brush strokes`

### Task 3: Tracing and simplifying outlines

**Files:**
- Create: `src/LiveWallpaper.Core/Regions/Wand/OutlineTracer.cs`
- Test: `tests/LiveWallpaper.Core.Tests/Regions/Wand/OutlineTracerTests.cs`

**Interfaces:**
- Consumes: `PixelMask` (Task 1).
- Produces: `public static class OutlineTracer`:
  - `IReadOnlyList<RegionPoint> Trace(PixelMask piece)` — the outer boundary of a single hole-free piece as pixel-corner points in **normalized** coordinates (x / Width, y / Height), clockwise, no repeated closing point.
  - `IReadOnlyList<RegionPoint> Simplify(IReadOnlyList<RegionPoint> closed, int maxPoints, double startTolerancePx, int width, int height)` — Douglas–Peucker on the closed ring (anchor = the two mutually farthest points), raising the tolerance ×1.5 until `Count ≤ maxPoints`; result has ≥ 3 points and is simple. If a pass yields a self-intersection, raise the tolerance and retry.
  - `bool IsSimple(IReadOnlyList<RegionPoint> polygon)` — no two non-adjacent edges intersect.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void Disc_TracesAndSimplifiesWithinTwoPercentArea() { /* disc r=60 on 256²; Simplify(Trace, 64, 1, 256, 256) → ≤ 64 pts, shoelace area within 2% of π·60²/256² */ }
[Fact] public void Square_SimplifiesToFourCorners() { /* 40x40 block → 4 points */ }
[Fact] public void Ring_TracesTheOuterBoundaryOnly() { /* Pieces(1)[0] of a ring → traced polygon contains the hole centre */ }
[Fact] public void JaggedFoliageShape_StaysSimpleAndWithinLimit() { /* deterministic noisy star (Random(1)), 300 lobes → ≤ 64 and IsSimple */ }
[Fact] public void AllPointsAreInsideTheUnitSquare() { /* block touching the image border → every X,Y in [0,1] */ }
[Fact] public void IsSimple_DetectsABowTie() { Assert.False(OutlineTracer.IsSimple([new(0,0), new(1,1), new(1,0), new(0,1)])); }
```

- [ ] **Step 2: Run to verify they fail.**
- [ ] **Step 3: Implement.** Trace with Moore-neighbour or square tracing on pixel edges (crack following) so the outline sits on pixel corners and contains every piece pixel. `IsSimple` may be O(n²) on the simplified ring (≤ a few hundred points); never run it on raw traces.
- [ ] **Step 4: Run to verify they pass.**
- [ ] **Step 5: Commit** — `feat(wand): trace and simplify outlines`

### Task 4: Stitching new outline into an edited region

**Files:**
- Create: `src/LiveWallpaper.Core/Regions/Wand/OutlineMerge.cs`
- Test: `tests/LiveWallpaper.Core.Tests/Regions/Wand/OutlineMergeTests.cs`

**Interfaces:**
- Consumes: `PixelMask`, `OutlineTracer` (Tasks 1, 3).
- Produces:
  - `public sealed record MergedOutline(IReadOnlyList<RegionPoint> Points, bool WasFullySimplified)`.
  - `public static class OutlineMerge`: `MergedOutline Merge(IReadOnlyList<RegionPoint> oldPoints, PixelMask oldMask, PixelMask newPiece, int closingRadius, int maxPoints)` — returns the new outline for `newPiece` (which descends from the old region). Rules from Global Constraints: old corners outside the changed zone (`oldMask.Xor(newPiece).Dilate(closingRadius + 2)`) are kept exactly and in order; each run of old corners inside the zone is replaced by the simplified traced boundary of `newPiece` between the nearest kept corners on either side (walk the traced ring from the point closest to the kept corner before the run to the point closest to the kept corner after it, in the ring's direction); new stretches are simplified with a rising tolerance until the total ≤ `maxPoints`; if kept corners alone exceed `maxPoints − 3`, fall back to `OutlineTracer.Simplify` on the whole trace with `WasFullySimplified = true`. The result must pass `OutlineTracer.IsSimple`; if stitching produces a self-intersection, fall back to full simplification.
  - When no old corner lies inside the changed zone but the masks differ (growth between two corners), the run is the edge between the two kept corners that the zone touches.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void BumpOnTheRight_KeepsEveryLeftCornerExactly() { /* hand-edited 12-point polygon on 512²; newPiece = oldMask ∪ disc bulging from the right edge → every old corner with X < 0.5 appears in the result with identical coordinates and in the same cyclic order */ }
[Fact] public void UnchangedMask_ReturnsTheOldPointsUntouched() { /* newPiece == oldMask → Points sequence-equal to oldPoints */ }
[Fact] public void SixtyTwoPointRegionPlusBump_StaysWithinLimitAndKeepsFarCorners() { /* 62-pt polygon (circle approximation) + bump → ≤ 64, IsSimple, corners far from the bump kept, WasFullySimplified false */ }
[Fact] public void SixtyFourPointRegionPlusLargeGrowth_FallsBackToFullSimplify() { /* 64-pt polygon + growth that leaves 62+ kept corners and needs > 2 new → ≤ 64, WasFullySimplified true */ }
[Fact] public void ResultIsAlwaysSimple() { /* bump placed across a concave notch of an L-shape → IsSimple */ }
[Fact] public void KeptCornersOutsideTheVisibleCropStayPut() { /* Review Focus 1: old corner at X=0.05 (outside a crop limit 0.25–0.75), bump inside → that corner unchanged */ }
```

- [ ] **Step 2: Run to verify they fail.**
- [ ] **Step 3: Implement `OutlineMerge.Merge`.**
- [ ] **Step 4: Run to verify they pass.**
- [ ] **Step 5: Commit** — `feat(wand): keep hand-placed corners when a grab changes a region`

### Task 5: Applying grabs in the region editor

**Files:**
- Modify: `src/LiveWallpaper.Core/Regions/RegionEditor.cs` (new public members only; existing behaviour unchanged)
- Create: `src/LiveWallpaper.Core/Regions/Wand/WandGrabRequest.cs`
- Test: `tests/LiveWallpaper.Core.Tests/Regions/Wand/RegionEditorGrabTests.cs`

**Interfaces:**
- Consumes: Tasks 1–4.
- Produces:
  - `public sealed record WandGrabRequest(PixelMask Grab, RegionPoint StartImage, bool IsRemove, bool IsNewRegion, int GrowPx)` — `StartImage` is the stroke's first point in normalized image coordinates; `GrowPx` is the wind margin in work pixels (0 elsewhere).
  - `public abstract record GrabOutcome` with `sealed record Unchanged`, `sealed record Applied(bool WasFullySimplified, bool HitRegionLimit)`.
  - On `RegionEditor`: `GrabOutcome ApplyGrab(WandGrabRequest request)` — implements "where a grab goes", remove/split/delete, Flow keep/default/copy, `MaxRegions` cap (largest new pieces kept), one `Commit()`, receiver selected; returns `Unchanged` (and pushes nothing) when the closed, speck-filtered grab is empty or the `RegionSet` doesn't change. Does nothing (`Unchanged`) in `Plane` mode or when disabled.
  - On `RegionEditor`: `bool IsOverHandle(RegionPoint screen)` (the selected region's corner or arrow handle — reuses `HandleAt` / `ArrowHandleAt`), `void ClearSelection()` (cancels a drag, raises `Changed`).
  - Closing radius and speck size come from `WandGrab.ClosingRadiusFor` / `MinPiecePixels` (Task 2) on the grab mask's size.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void GrabTouchingNothing_AddsARegionWithTheDefaultFlow() { /* Flow editor with defaultFlow (-0.1,0); disc grab → 1 region, Flow == (-0.1,0), selected 0 */ }
[Fact] public void GrabTouchingTheSelectedRegion_JoinsItAndKeepsItsFlow() { /* region with Flow (0.05,0.1) selected; overlapping grab → still 1 region, same Flow, larger area */ }
[Fact] public void GrabStartingInsideAnotherRegion_JoinsThatOne() { /* A selected, B elsewhere; grab starting inside B and touching A → B grows, A unchanged, selection == B */ }
[Fact] public void ShiftGrab_AlwaysMakesANewRegion() { /* overlapping the selected region with IsNewRegion → 2 regions */ }
[Fact] public void GrabTouchingAnUnselectedRegion_JoinsTheTopmost() { /* nothing selected, grab overlaps regions 0 and 1 → region 1 grows */ }
[Fact] public void RemoveStripAcrossARegion_SplitsItAndCopiesFlow() { /* 2 regions, both Flow equal to the original */ }
[Fact] public void RemovingAllOfARegion_DeletesIt() { }
[Fact] public void RemoveWithNothingSelected_AffectsEveryOverlappedRegion() { /* 2 regions, none selected, remove grab across both → both shrink */ }
[Fact] public void RemoveWithASelection_AffectsOnlyTheSelectedRegion() { }
[Fact] public void GrabNeedingASeventeenthRegion_KeepsSixteenAndReportsIt() { /* 15 regions + a grab with 3 separate pieces touching none → 16 regions, HitRegionLimit true, only the largest piece added */ }
[Fact] public void SpeckGrab_ChangesNothingAndAddsNoUndoStep() { /* Review Focus 2: 1-pixel grab → Unchanged, CanUndo false */ }
[Fact] public void OneGrab_IsOneUndoStep_AndUndoRestoresExactly() { }
[Fact] public void WindGrowth_ExtendsTheOutlineBeyondTheGrab() { /* GrowPx = 1% of 512 → bounding box ≥ grab box + 4 px each side; GrowPx 0 → not */ }
[Fact] public void PlaneMode_IgnoresGrabs() { }
[Fact] public void EveryProducedRegion_IsValid() { /* after a mixed sequence: State.IsValid and each polygon OutlineTracer.IsSimple */ }
[Fact] public void IsOverHandle_TrueOnACornerOfTheSelectedRegionOnly() { }
```

- [ ] **Step 2: Run to verify they fail.**
- [ ] **Step 3: Implement.** Per affected region: `PixelMask.Rasterize(region.Points, w, h)` → union/except grab (grown by `GrowPx` when adding) → `Close` → `Pieces(minPixels)` → for the piece overlapping the old mask most, `OutlineMerge.Merge`; other pieces → `OutlineTracer.Simplify(Trace(piece), 64, 1, w, h)`.
- [ ] **Step 4: Run to verify they pass; run the whole `Regions` filter to confirm no regressions.**
- [ ] **Step 5: Commit** — `feat(wand): apply grabs to regions with one undo step`

### Task 6: Wand tool state and speed

**Files:**
- Create: `src/LiveWallpaper.Core/Regions/Wand/WandTool.cs`
- Test: `tests/LiveWallpaper.Core.Tests/Regions/Wand/WandToolTests.cs`, `tests/LiveWallpaper.Core.Tests/Regions/Wand/WandSpeedTests.cs`

**Interfaces:**
- Consumes: `WandImage`, `WandStroke`, `WandGrabRequest`, `RegionEditor` (Tasks 1–5).
- Produces: `public sealed class WandTool`:
  - `bool IsOn`, `bool IsAvailable` (image ready and tab not Plane), `double TolerancePct` (0–100, default 30, not saved), `PixelMask? LiveGrab` (current stroke's grab for the tint, null when idle), `bool IsRemoving`, `event EventHandler? Changed`.
  - `void SetImage(WandImage? image)` (null = not ready/failed; cancels a stroke; turns the wand off when null), `void SetMode(RegionEditMode mode)` (Plane → off and unavailable), `void Toggle()` (no-op when unavailable), `void TurnOff()` (cancels stroke), `bool Escape(RegionEditor editor)` (clears the editor's selection if any, else turns off; returns true when handled), `void CancelStroke()`.
  - `void BeginStroke(RegionView view, NormalizedRect desktopVisible, RegionPoint screen, bool isRemove, bool isNewRegion)`, `void ExtendStroke(RegionPoint screen)` (samples via `WandStroke.SamplePath`, converts screen → image → work pixel), `WandGrabRequest? EndStroke(bool isWindTab)` (null when no stroke; GrowPx = round(0.01 × image.Height) when `isWindTab && !isRemove`).

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void Toggle_DoesNothingUntilTheImageIsReady() { }
[Fact] public void PlaneMode_TurnsTheWandOffAndMakesItUnavailable() { }
[Fact] public void Escape_ClearsTheSelectionFirstThenTurnsOff() { }
[Fact] public void SettingANewImage_CancelsTheStrokeInProgress() { /* Review Focus 5 */ }
[Fact] public void TurnOffMidStroke_ClearsTheLiveGrab() { /* Review Focus 3: tab switch path */ }
[Fact] public void EndStroke_OnWindAddsTheOnePercentMargin() { /* image height 1000 → GrowPx 10; remove → 0; non-wind → 0 */ }
[Fact] public void Stroke_IsLimitedToTheDesktopVisiblePart() { /* desktopVisible x 0.25–0.75 → LiveGrab has no pixel outside */ }
// WandSpeedTests (Release only; skip in Debug via a [Fact(Skip=...)] guard on `#if DEBUG`):
[Fact] public void Click_On2048Image_CompletesWithinBudget() { /* synthetic 2048x1365 with a noisy 900 px blob; BeginStroke+EndStroke+ApplyGrab < 300 ms (3 × 100) */ }
[Fact] public void BrushSample_On2048Image_CompletesWithinBudget() { /* single AddSample flood < 48 ms (3 × 16) */ }
```

- [ ] **Step 2: Run to verify they fail.**
- [ ] **Step 3: Implement `WandTool`.**
- [ ] **Step 4: Run to verify they pass (Release).** If the speed tests fail, profile before changing algorithms; record the numbers in the report.
- [ ] **Step 5: Commit** — `feat(wand): wand tool state, keys and speed budget`

### Task 7: Live tint renderer

**Files:**
- Create: `src/LiveWallpaper.Rendering/WandTintRenderer.cs`, `src/LiveWallpaper.Rendering/Shaders/WandTint.hlsl`
- Test: `tests/LiveWallpaper.Windows.Tests/WandTintRendererTests.cs`

**Interfaces:**
- Consumes: `PixelMask` (Task 1), `RegionMaskTexture` pattern (`src/LiveWallpaper.Rendering/RegionMaskTexture.cs`) for the R8 upload.
- Produces: `public sealed class WandTintRenderer(GpuDevice gpu) : IDisposable` with `const string ShaderResource = "WandTint.hlsl"`, `void Update(PixelMask? grab, bool isRemove)` (uploads only when the instance changes), `void Draw(ID3D11RenderTargetView target, Size targetPixels, RectangleF imageBounds)` (no-op when no grab). Add tint is the accent blue `(0.25, 0.55, 1.0)` at 45 % alpha; remove tint is `(1.0, 0.35, 0.3)` at 45 % alpha; a 1-px brighter edge (mask gradient) so the boundary reads on snow and on dark needles.

- [ ] **Step 1: Write the failing tests** — `Shaders_Compile`; `Draw_TintsOnlyGrabbedPixels` (100² target, left-half grab on black → left pixels blue-dominant, right pixels black); `Draw_WithNoGrabLeavesTheTargetUntouched`; `RemoveTint_IsRedDominant`. Use `OffscreenTarget` and `GpuDevice.Create(useWarp: true)` as `RegionOverlayRendererTests` does, with `WindowsOnly.Require()`.
- [ ] **Step 2: Run** — Mac: `dotnet build -c Release` must pass with zero warnings; tests run on CI.
- [ ] **Step 3: Implement.** Draw one quad over `imageBounds` (like the overlay's instanced quads), sample the R8 mask with linear filtering.
- [ ] **Step 4: Build; push and confirm the Windows job is green before Task 8 lands on CI.**
- [ ] **Step 5: Commit** — `feat(wand): live tint renderer`

### Task 8: Editor wiring

**Files:**
- Modify: `src/LiveWallpaper.App/Views/EditorView.xaml` (Regions panel: `MagicWandToggle` ToggleButton with a WPF-UI wand `SymbolIcon` next to `AddRegionButton`; `WandTolerancePanel` with label "Tolerance", value text and `WandTolerance` Slider 0–100 step 1, collapsed unless on; `WandHelp` text "Click to grab similar colours; drag to brush. Alt-click to remove, Shift-click for a new region. Drag a corner or the arrow to fine-tune.")
- Modify: `src/LiveWallpaper.App/Views/EditorView.xaml.cs`
- Modify: `src/LiveWallpaper.App/Preview/PreviewHost.cs`, `src/LiveWallpaper.App/Preview/PreviewRenderer.cs` (`SetWandTint(PixelMask? grab, bool isRemove)` passed through with `Volatile` like `SetOverlay`; drawn after `presenter.Present` and before `overlay.Draw`, with `camera.MapRect(scene.ImageBounds)`)

**Interfaces:**
- Consumes: `WandTool`, `RegionEditor.ApplyGrab`, `RegionEditor.IsOverHandle`, `WandTintRenderer`, `WandImage.WorkSize/FromBgra`, `WicImageLoader.ReadSize/Load`.

- [ ] **Step 1: Decode the work image** when the editor opens a photo and when it changes: `Task.Run` → `WicImageLoader.ReadSize` → `WandImage.WorkSize` → `WicImageLoader.Load` → `WandImage.FromBgra`; back on the dispatcher, ignore the result if the image path changed meanwhile; `_wand.SetImage(...)`. Failure → `SetImage(null)`, tooltip "The magic wand couldn't read this photo.", log per Global Constraints. Toggle disabled with "Getting the photo ready…" until ready. Release the image in `Close()`.
- [ ] **Step 2: Toggle, slider, keys.** `MagicWandToggle` ↔ `_wand.Toggle()`; hidden on Glass; `ShowTabLayout` calls `_wand.SetMode(ModeOf(_activeTab))` and `_wand.TurnOff()` on tab change; `OnOutlinesChanged` hidden → `TurnOff()`. In `OnPreviewKeyDown`: `W` (no modifiers) → toggle; `Escape` → `_wand.Escape(ActiveEditor)`. While on, `CornerHelp` is replaced by `WandHelp`.
- [ ] **Step 3: Pointer routing in `OnPreviewPointer`.** When `_wand.IsOn`: `Pressed` → if `editor.IsOverHandle(pos)` route to the editor as today; else `_wand.BeginStroke(view, desktopVisible, pos, isRemove: Keyboard.Modifiers has Alt, isNewRegion: has Shift)` where `desktopVisible = new RegionView(imageBoundsOnRender, _renderSize, 1).VisibleBounds`. `Moved` → `ExtendStroke`; `Released` → `EndStroke(_activeTab == EffectKind.Wind)` → `ActiveEditor.ApplyGrab(...)`; show the outcome's message in `StatusText` (`WasFullySimplified` / `HitRegionLimit` copy from Global Constraints), else clear it. `SecondaryClicked` unchanged. Undo/Redo call `_wand.CancelStroke()` first. Check that Alt+left-press reaches `PreviewHost` (WM_LBUTTONDOWN still arrives with Alt held; if the WPF menu-key handling steals focus, mark the `SystemKey == LeftAlt` KeyDown handled while the wand is on).
- [ ] **Step 4: Tint.** `_wand.Changed` → `Preview.SetWandTint(_wand.LiveGrab, _wand.IsRemoving)`.
- [ ] **Step 5: Build** `dotnet build -c Release` with zero warnings; run all Core tests.
- [ ] **Step 6: Commit** — `feat(wand): magic wand in the region editor`

### Task 9: Docs and checklist

**Files:**
- Modify: `docs/regions.md` (new "### Magic wand" under "## Editing": the controls, where a grab goes, hand-point preservation, wind margin, limits, why the tint is drawn by the preview renderer)
- Modify: `README.md` ("Using it": one paragraph on the wand)
- Modify: `docs/windows-test-checklist.md` (new "## Magic wand" section: cabin photo — left pine wind region in ≤ 5 clicks at default tolerance; chimney smoke as water; hand-tuned corner survives adding a branch; Shift-click new region; Esc twice; Alt-remove splits; undo; 17th-region message; tint aligned at Fit and 400 %; Center-scaling crop; W toggle; Glass has no wand)

- [ ] **Step 1: Write the docs** — describe only what was built.
- [ ] **Step 2: Commit** — `docs: magic wand in regions, README and checklist`
