# Magic wand selector — design

Status: draft for approval · 2026-11-30 · branch `feat/magic-wand-selector` (stacked on `feat/m6-wind-lights-sparkle`)

## Why

Drawing a region around a tree or a waterfall by hand means starting from a 4-corner quad and adding and dragging dozens of corners. The user wants a Photoshop-style **magic wand** that makes the first selection quick: click the leaves a few times, or brush across them, and get a region. They love the vertices and the strength arrow and want to keep both: the wand's result must be ordinary vertices they can grab and fine-tune afterwards, and the wand must be able to add a missed branch to a region they have already fine-tuned without undoing that work.

The motivating cases are the Christmas cabin photo: the big snowy pine on the left (wind), and the chimney smoke (water). Waterfalls are the other named case.

## Goals

- Click to grab the connected area of similar colour under the cursor; drag to brush (many grabs along the path).
- Alt-click / Alt-drag removes from a region instead.
- A **Tolerance** slider sets how close a colour has to be.
- While grabbing, the area is tinted live in the preview so leaks into sky or snow are visible.
- Every grab updates the region's outline immediately: ordinary vertices (≤ 64), with the strength arrow kept.
- Adding to an existing region keeps the user's existing corners wherever the outline didn't change ("hand points survive").
- Works on every tab with free-shape regions: Snow, Rain, Water, Wind, Lights, Sparkle.
- No new dependency. No engine, IPC or settings-file change: regions stay plain polygons.

## Non-goals

- AI / model-based segmentation (the user chose the plain wand; no model dependency).
- Edge-aware "quick selection" that learns colours from a stroke (approach B below) — the upgrade path if A struggles on trees, not part of this work.
- Hover preview of what a click would grab; adjustable brush size; partial (soft) selection.
- The wand on the Glass tab: panes must stay exactly 4 corners.
- Holes inside a region: a region is one outline, so grabbed snow clumps inside a tree are simply inside.

## Anti-goals (would be a failure even if it technically works)

- A wand grab that silently wipes corners the user placed by hand on parts of the outline it didn't touch.
- A wand grab that loses or resets a region's strength arrow.
- A grab that freezes the editor noticeably (target below).
- Anything that changes how regions are stored or rendered on the desktop.

## Constraints from the project

- `Region` is one polygon (`Points`, normalized 0–1) plus an optional `Flow` arrow (`src/LiveWallpaper.Core/Regions/RegionModel.cs`). Limits: `RegionSet.MaxRegions` 16, `MaxPoints` 64, `RegionGeometry.MinPoints` 3.
- Editing rules live in `RegionEditor` (Core, pure, unit-tested); `EditorView` routes pointer events from `PreviewHost` (a Win32 child window — WPF can't draw over it), and handles/outlines are drawn by the preview's Direct3D renderer (`RegionOverlayRenderer`). See docs/regions.md "Why the handles are drawn by the preview renderer".
- Edit modes: `Free` (Snow, Rain, Lights, Sparkle), `Plane` (Glass), `Flow` (Water, Wind — regions carry an arrow; new ones start at `EffectRules.DefaultFlowFor(kind, aspect)`).
- One undo step per completed gesture (`History<RegionSet>`, 100 entries).
- Right-drag and middle-drag pan, Space+left-drag pans, right-click removes a corner. The wand must not take any of these.
- Pixels: `WicImageLoader.Load(path, size)` (LiveWallpaper.Media) decodes to BGRA; Core algorithms take `ReadOnlySpan<byte> bgra, width, height, stride` (as `LightFinder.Find` does).
- TDD, TreatWarningsAsErrors, xunit.v3; Core tests run on the Mac, App/Windows tests on CI.

## Approaches considered

| | How | Trade-off |
|---|---|---|
| **A. Classic magic wand** ✅ chosen | Click floods out from the clicked pixel to connected pixels within the tolerance of its colour; brushing is many clicks along the drag. Pixels are traced to an outline, small gaps closed, thinned to ≤ 64 points. | Predictable (same click → same result), easy to test, fast. Textured areas (snowy needles) need a few clicks or more tolerance. |
| B. Quick-select brush | The stroke collects colours and grows to pixels near any of them, stopping at strong edges. | Handles mixed colours in one stroke; harder to predict, tune and test. |
| C. Superpixels | Pre-cut the photo into a few thousand edge-following patches; clicks add whole patches. | Neat edges; most code, chunky selections, ~1 s cut-up when a photo opens. |

The user picked **A**: it's the Photoshop tool they described, and the easiest to make solid.

## What the user sees

In each Regions panel except Glass, next to **Add region**, a **Magic wand** toggle (shortcut **W**). While it's on, a **Tolerance** slider shows under it, and the corner help text changes to wand help.

```
┌ Regions ───────────────────────────────┐
│ [ + Add region ] [ 🪄 Magic wand ✓ ]   │
│ Tolerance ─────────●────────── 30      │
│ Click to grab similar colours; drag to │
│ brush. Alt-click to remove. Drag a     │
│ corner or the arrow to fine-tune.      │
│ ...Soft edge, invert, etc. as today... │
└────────────────────────────────────────┘
```

With the wand on:

- **Left-click** on the picture grabs. **Left-drag** brushes. While the button is down, the grabbed pixels are tinted in the tab's accent colour over the photo; on release the tint goes away and the region's outline shows the result.
- **Alt + left-click / drag** removes instead (tinted in a contrasting colour while held).
- A press on a **corner handle** or the **arrow handle** of the selected region still drags it, so fine-tuning never needs the wand turned off. Clicking an edge does not add a corner in wand mode (that click grabs).
- Pan, zoom, right-click to remove a corner, Undo/Redo, Delete all work as today.
- **Shift + click / drag** always starts a new region, even next to or inside another one.
- **Esc** first clears the selection; with nothing selected, Esc turns the wand off. **W** toggles the wand. Switching tabs turns it off. Hiding outlines turns it off (editing is disabled then).
- Each completed click or stroke is **one undo step**.

### Where a grab goes

1. With **Shift** held, it becomes a **new region**, whatever it touches.
2. If the click (for a stroke: where the stroke started) lands **inside an existing region**, it joins that region (the topmost one there). This is how you pick a different target without leaving the wand.
3. Otherwise, if it touches the **selected** region, it joins that region.
4. Otherwise, if it touches **another existing** region, it joins the topmost one it touches.
5. Otherwise it becomes a **new region** (with the tab's default arrow on Water/Wind).

*(Rules 1–2 and the Esc behaviour are the user's pick from the builder check.)*

"Touches" means the grabbed pixels and the region's filled area overlap or come within the gap-closing distance (below). The region that received the grab becomes the selected one, so the next click keeps adding to it. If one grab produces several separate pieces, each piece follows the rule on its own.

Removing (Alt) works on the selected region, or on every region the removed pixels overlap when none is selected. If removing splits a region into pieces, each piece big enough to keep becomes its own region with a copy of the arrow; a region removed entirely is deleted.

If a grab would need more than 16 regions, the largest new pieces are kept up to the limit and the editor shows "That would need more than 16 regions; the smallest pieces were left out."

### Arrow

A region the wand adds to keeps its `Flow` value. New regions get `EffectRules.DefaultFlowFor`. Pieces split off by removing copy the original's `Flow`.

## How it works

### The working image

When the editor opens a photo (and when the photo changes), the whole uncropped photo is decoded on a worker thread at most **2048 px** on the long side (aspect kept) into a Core `WandImage` (BGRA). Until it's ready the wand toggle is disabled with the tooltip "Getting the photo ready…"; if decoding fails it stays disabled with "The magic wand couldn't read this photo." and the error is logged. The work image is freed when the editor closes or the photo changes.

### Grabbing pixels (Core, pure)

- **Seed colour:** the mean of the 3 × 3 pixels around the click (reduces noise on textured photos).
- **Match test:** a pixel matches when the largest of its |ΔR|, |ΔG|, |ΔB| from the seed colour is ≤ the threshold. Tolerance slider 0–100, default **30**, maps linearly to threshold 0–128. (Photoshop's per-channel test; predictable to explain.)
- **Flood:** 8-connected from the seed pixel, limited to the part of the photo the **desktop** shows (the image bounds at Fit under the current scaling — not the zoomed preview's `RegionView.VisibleBounds`), so a grab at 400 % doesn't get a straight cut where the screen ends. *(Builder-check answer; my call.)*
- **Brush:** pointer moves are sampled every **4 screen pixels** along the path; each sample is a flood with its own seed colour. A sample whose pixel is already in the stroke's grab is skipped (keeps long strokes cheap).
- The grab for a click or stroke is the union of its floods.

### Wind margin

Wind regions should be "a little larger than the tree" (docs/regions.md), because anything outside a region stays still. On the **Wind** tab, an adding grab is grown outward by **1 % of the image height** (dilation of the grab mask, before it is merged with the region) so needle tips and edge branches move. Only the grab is grown, never the existing region, so kept corners are unaffected. Removing grabs are not grown, and no other tab is grown; water relies on Soft edge. *(User's pick from the builder check.)*

### Pixels → outline

For each region the grab affects:

1. Rasterize the region's current polygon into a mask at work-image resolution.
2. Union (or subtract) the grab.
3. **Close gaps:** morphological closing with radius **6 px** at 2048 (scales with work size; ≈ 0.3 % of the long side) so speckled foliage reads as one shape and a branch separated by a thin snow line still connects.
4. **Drop specks:** pieces smaller than **0.05 %** of the image area are ignored.
5. **Fill holes:** only the outer boundary of each piece is traced.
6. **Trace** the boundary to a pixel contour.
7. **Simplify** to ≤ 64 points (Douglas–Peucker with a tolerance that is raised until the point limit fits; the result must be a simple, non-self-intersecting polygon with ≥ 3 points).

### Hand points survive (user's choice "a")

When a grab changes an existing region, corners on parts of the outline the grab didn't change are kept exactly:

- The **changed zone** is where the old and new masks differ, grown by the closing radius plus 2 px.
- Existing corners **outside** the changed zone are kept as they are, in order.
- Each run of the old outline that enters the changed zone is replaced by the simplified traced contour between the points where the old outline leaves and re-enters agreement with the new boundary.
- If the result is over 64 points, the **new stretches** are simplified harder first. Only if kept corners alone would exceed the budget is the whole outline re-simplified, and the editor shows "The outline was simplified to fit 64 corners."
- Undo restores the previous outline exactly.

The exact stitching algorithm is left to the builder; the tests below define what it must do.

### Live tint

During a gesture the grab mask (work resolution) is uploaded as a single-channel texture and drawn by the preview renderer as a translucent tint over the image rectangle, under the outlines and handles. It's updated at most once per rendered frame. After the gesture the texture is released.

### Speed

On a 2048 × 1365 work image, a single click (flood + outline for the affected region) completes in **≤ 100 ms**, and each brush sample's flood in ≤ 16 ms, on the CI runner's Release build. Floods run off the UI thread if needed to meet this; outlines commit on pointer release. Whether the work runs on the UI thread or a worker is left to the builder as long as the targets hold and a release always commits the full stroke.

## Where things live

- **Core** (`src/LiveWallpaper.Core/Regions/Wand/`, pure, Mac-testable): `WandImage`, the flood/brush grab, mask ops (rasterize polygon, union/subtract, closing, specks, holes), contour tracing, simplification, the hand-point-preserving merge, and the "where a grab goes" rules as a `RegionEditor` addition (e.g. `ApplyGrab(GrabMask, isRemove)` committing one history step). Builder chooses the exact type split.
- **App:** `EditorView` (toggle, slider, W/Esc keys, Alt detection, routing pointer events to the wand while it's on, decoding the work image), `RegionOverlayRenderer`/`PreviewRenderer` (tint texture).
- **Docs:** docs/regions.md gets a "Magic wand" section; README editing section; the manual Windows checklist gets a "Magic wand" section.
- Nothing in Engine, Rendering of the desktop, IPC or settings changes. No `EngineProtocol` bump.

## Tests (what must be proven)

Core, on synthetic images:

- A click on a solid disc on a contrasting background gives one region whose area is within 2 % of the disc's and ≤ 64 points.
- Tolerance 0 grabs only the exact colour; raising tolerance grabs a gradient step it previously didn't.
- A brush stroke across two touching patches of different colours grabs both.
- A disc speckled with 1-px noise of another colour still gives one region (gap closing), and the noise specks outside it give none.
- A ring (disc with a hole) gives a region without a hole.
- Shift-grab next to the selected region makes a new region; a grab starting inside region B while A is selected joins B.
- On the Wind tab, an added grab's outline extends ≈ 1 % of the image height beyond the grabbed pixels; on other tabs it doesn't.
- Adding a bump on one side of a hand-edited polygon keeps every corner on the far side exactly (same coordinates, same order).
- Adding to a region with 62 points stays ≤ 64 and keeps the kept-corner guarantee when the budget allows.
- A grab not touching any region creates a new region with the tab's default flow; a grab touching the selected region keeps its `Flow`.
- Alt-removing a strip across a region splits it into two regions that both carry the original `Flow`; removing all of it deletes the region.
- A grab needing a 17th region keeps 16 and reports it.
- Every produced polygon is simple (no self-intersections) and within 0–1; every corner the wand creates lies within the desktop-visible part of the photo (kept corners stay wherever they were).
- One gesture = one undo step; undo restores the exact previous `RegionSet`.
- The speed targets, as a Release-build test with a generous CI margin.

App (CI): toggle disabled until the work image is ready; W; Esc deselects then turns the wand off; tab switch turns it off.

Manual (Windows checklist): the cabin photo — wind region on the left pine in ≤ 5 clicks at default tolerance; chimney smoke as a water region; a hand-tuned corner survives adding a branch; Alt-remove; undo; tint visible and aligned at Fit and 400 %.

## Left to the builder

- Type and file split inside Core; whether flood work runs on a worker.
- The stitching algorithm for hand-point preservation, within the rules above.
- Tint colours (must contrast on both light and dark photos; add vs remove distinguishable).
- The wand icon (a WPF-UI `SymbolIcon`).

## Calls made without asking the user (check these)

- Tolerance is Photoshop's per-channel test, 0–100, default 30.
- Work image 2048 px long side; gap closing 6 px; specks < 0.05 % dropped.
- No Done button: each click/stroke commits straight to the region's vertices.
- Wand mode still lets you drag corners and the arrow; clicking an edge grabs rather than adding a corner.
- Grabs are limited to the part of the photo the desktop shows (not the zoomed view).
- The W shortcut; the wand turns off on tab switch.
