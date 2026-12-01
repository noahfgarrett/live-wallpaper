# Effect regions

Regions confine an effect to part of the photo, or keep it out of part of the photo. Each of the seven effects (snow, rain, glass, water, wind, lights and sparkle) has its own regions. The rules here come from the approved browser preview (`prototype/` on `feat/m0-preview`), section 5.8 of the design, and the Milestone 5 design (`docs/superpowers/specs/2026-11-19-m5-rain-glass-water-design.md`).

## Model

- A **region** is a polygon in normalized image coordinates: 0–1 across the whole source image after EXIF orientation. It stays on the same part of the picture under every scaling mode, including the crop that Center makes when the photo is larger than the display.
- Each library item has one region set per effect, saved in `library.json`:
  - Snow: `LibraryItem.Regions` (the name is kept so older files still load).
  - Rain, Glass, Water, Wind, Lights and Sparkle: `Rain.Regions`, `Glass.Regions`, `Water.Regions`, `Wind.Regions`, `Lights.Regions` and `Sparkle.Regions`, next to each effect's settings.
- A region set holds:
  - `regions`: the polygons.
  - `invert`: the effect everywhere *except* the regions. Only snow, rain and sparkle offer it; for glass, water, wind and lights it is always off.
  - `featherPct`: soft edge, 0–10 % (default 1 %).
- Limits, per effect: at most 16 regions and 64 points per region, at least 3 points. Data outside these limits, or with points outside the image or not finite, is rejected when the library loads and when the engine receives it.
- **Glass panes** have exactly 4 corners, in the order they were created: top-left, top-right, bottom-right, bottom-left.
- **Water regions** each carry a `flow`: the arrow from the region's centroid (the average of its corners) to the arrowhead, in normalized image coordinates. Other effects' regions have none.
- Shape rules on load and over IPC:
  - When the library loads, a set that an old or hand-edited file could hold but the editor can't produce is repaired: glass and water have `invert` turned off, a glass region without exactly 4 corners is dropped, and a water region without a flow gets the default arrow (straight down, 0.12 image heights).
  - A valid flow is finite, with a length of 0.002–1 in normalized coordinates. On load, a finite flow outside that length is scaled to fit, keeping its direction; a zero flow gets the default arrow.
  - Anything unsafe still rejects the file, as above, including a flow that isn't finite.
  - The engine never repairs. It answers `Failed` to a region set that breaks these rules.
- A library saved before regions existed loads with no regions, and one saved before Milestone 5 loads with rain, glass and water off and without regions.

## Mask

The engine and the editor preview build the same mask (`RegionMask` in Core, `RegionMaskTexture` in Rendering). Each effect has its own mask, rebuilt only when that effect's regions or the target size change.

- The mask covers the render target, letterbox bars included. Each polygon is mapped through the rectangle where the **whole** image lands (`ScalingMath.ComputeDestination(imageSize, target, scaling)`), not the rectangle of the cropped texture.
- Each region is filled on its own (nonzero winding, 4 sub-scanlines and exact horizontal coverage for anti-aliased edges), and the fills are united.
- Soft edge: `featherPx = featherPct / 100 × displayed image width`. The mask is blurred with σ = `featherPx / 2`, approximated by three box blurs per axis. Edges under 0.5 px aren't blurred.
- Inverted: `255 − value`, so the regions become holes in white.
- How each effect uses its mask:
  - Snow and rain multiply their alpha by the mask's red channel.
  - Glass multiplies its whole contribution by it, so a soft edge fades the drops and fog into the window frame.
  - Water blends its moving pixels over the photo by the mask, and also weights each displaced sample by the mask at the sample point, so rock above a waterfall isn't dragged into the water.
- With no regions, the mask is one white pixel: snow and rain show everywhere, and the whole picture is the glass. Water with no regions draws nothing.
- A change of target size or scaling rebuilds the scene, and with it every mask. While running, snow, rain and glass read their mask once per pixel they draw; water also reads it at its displaced samples and along the flow for the mist.

### Deliberate differences from the preview

- **Overlapping regions are united.** The preview filled every region in one path with the nonzero rule, so two overlapping regions drawn in opposite directions cancelled where they overlapped.
- **The blur extends the frame border** (clamp to edge). A region that touches the edge of the screen stays solid there; the preview faded it.
- **Soft edges use a smaller mask.** When σ is over 1 px, the mask is rasterized at `max(1/8, 1/σ)` of the render size, so σ is about one mask pixel, and the GPU's linear filtering softens it a little more as it scales the mask up. The difference doesn't show on a soft edge, and it keeps the mask cheap to rebuild while you drag a corner with the image on the desktop. A hard edge (0 %) is always rasterized at full resolution.

The mask is built on the render thread. On an Apple-silicon Mac, a 4K mask takes about 2–7 ms for one or two regions at any soft edge. The worst case, 16 frame-sized regions of 64 points with a hard edge, takes about 50 ms, which shows as a brief hitch while dragging.

### Water flow field

- Next to its mask, water has a flow texture (`FlowField` in Core, `FlowTexture` in Rendering) with one cell per 4 × 4 target pixels. Each cell inside a water region holds that region's flow speed in target pixels per second. Where regions overlap, the later region wins.
- Cells outside every region, but within 0.14 × the displayed image height of one, take the nearest region's flow, so the mist at the base of a waterfall knows which way to drift. That reach is the mist's maximum, so moving the Mist slider never rebuilds the texture.
- It isn't blurred; the mask provides the soft edge. It is rebuilt with the water mask.

## Editing

The editor has a tab per effect, and each tab's **Regions** panel edits that effect's regions only. All effects that are on run in the preview, but only the open tab's outlines, handles and arrows are drawn and can be edited.

In the **Regions** panel (Snow and Rain; Glass and Water differ as described below):

- **Add region** drops a 4-corner quad over the middle of the visible picture (35–65 % of it). Drag a corner to move just that corner, like a projector keystone. Drag inside a region to move it.
- Hovering an edge of the selected region shows a dot; click there to add a corner and drag it. Right-click a corner, or click it and press Delete, to remove it (minimum 3).
- **Snow everywhere except the regions** (on the Rain tab, **Rain everywhere except the regions**), **Soft edge** and **Show outlines** do what they say. **Show outlines** is shared by all tabs.
- **Undo**/**Redo** (Ctrl+Z, Ctrl+Y or Ctrl+Shift+Z) go back up to 99 steps, one per completed drag. Each effect has its own history, and the keys act on the open tab.
- Switching tabs commits a pending soft-edge change and ends a drag in progress on the tab being left.
- **Zoom and pan** let you place corners and arrows precisely:
  - Zoom with the mouse wheel (the point under the cursor stays put), the zoom bar under the preview (**−**, the percentage, **+** and **Fit**), or Ctrl+= and Ctrl+− to step, Ctrl+1 for 100 % and Ctrl+0 for Fit. The percentage is measured against desktop pixels, so 100 % is one screen pixel per desktop pixel.
  - The range runs from Fit to 400 %. (On a display larger than 4K, 100 % is one screen pixel per pixel of the preview, which is rendered at most 3840 × 2160.)
  - Pan by dragging with the middle button, dragging with the right button (a right-click without a drag still removes a corner), or holding Space and dragging with the left button. The picture can't be dragged past its edges.
  - Handles, outlines and arrows keep their on-screen size at every zoom, and drags are limited to the part of the image visible in the zoomed view.
  - The zoom returns to Fit when the editor opens and when the image or the scaling changes. It isn't saved.
- The preview shows the photo as your primary display will, scaled down. Under Center scaling it crops at the display's size, not the preview's, so the part you can edit is the part the desktop shows.
- Changes show in the preview right away, are saved half a second after you stop, and go to the desktop live when the image is applied.

### Glass panes

- **Add pane** drops a 4-corner quad, the same as **Add region**. Drag a corner to keystone it onto a window, or drag inside to move it.
- A pane always has exactly 4 corners: hovering an edge shows no dot, clicking an edge adds nothing, and right-click or Delete on a corner does nothing. There is no invert switch.
- Core maps the unit square onto the pane's corners with a homography (`Homography` in Core), and the glass shader maps each pixel back through its inverse. The drops are made in pane space, so they foreshorten with the window's perspective, and they slide from the pane's top edge (its first two corners) toward the bottom edge.
- A pane that isn't convex (corners dragged across each other or folded inward) has no homography and isn't drawn until it is convex again.
- Without panes, one pane covers the whole target.

### Water regions

- **Add water region** drops a 4-corner quad with the default arrow, pointing down. Corners are added, removed and dragged as for snow, and there is no invert switch.
- Every water region draws its arrow from its centroid. The selected region's arrowhead has a round handle; drag it to aim and lengthen the arrow. The handle is checked before the corners, so it wins where they overlap.
- **The arrow's length is the speed:** the water crosses one arrow length every 4 seconds. The length is measured in image heights after correcting for the image's aspect ratio, so a horizontal and a vertical arrow of the same on-screen length flow at the same speed.
- While dragging, the arrowhead is held to the visible part of the image, and the editor clamps the aspect-corrected length to 0.02–0.5 image heights. On a very tall or wide image it then also keeps the normalized length within 0.002–1, so every arrow it saves is valid.
- The arrow is stored on its region, so moving, undoing or deleting a region carries its arrow with it.

### Wind regions

- **Add region** on the Wind tab drops a 4-corner quad whose arrow points sideways, to the left, with the default length (0.12 image heights after aspect correction, so `flow = (-0.12 / imageAspect, 0)`; `EffectRules.DefaultFlowFor`). Corners, the arrow handle and undo work as they do for Water. A wind region loaded without a flow still gets the repair default (straight down).
- The arrow sets the wind: its direction is the way the tree or grass leans, and its length is the strength. A longer arrow bends it further.
- Draw the region a little larger than the tree, so the tips and the edge of the foliage are inside it. Content outside the region doesn't move, so a region that cuts through a branch leaves the cut part still.
- The wind field (`WindField` in Core, `WindTexture` in Rendering) has one cell per 4 × 4 target pixels. Each cell inside a region holds that region's arrow, and where regions overlap the later one wins. The motion is weighted by height within the region's bounding box: zero at the bottom and full at the top (`h^1.5`), so the base stays still and the tips move most. Even a region that stops short of the ground is anchored at its own bottom edge.
- Where regions overlap or touch, their motions blend over a band of cells (wider for longer arrows), so there is no shear line where the later region starts. Each region's field also carries on a little past its edge, so the Soft edge alone fades the motion out there. Gust fronts cross every region in one direction (mostly the biggest region's arrow).
- Soft edge fades the motion in over the inner half of the border, so there is no seam where the region ends. A region at the edge of the photo is fine.
- The formulas and constants are in [effects-model.md](effects-model.md#wind).
- Bulbs from the Lights effect that sit inside a wind region sway with it. Without wind regions nothing moves. There is no invert switch.

### Lights and Sparkle regions

- **Lights:** the regions are where the app looks for bulbs, on the whole photo. With no regions there are no lights, and there is no invert switch. Draw around the string lights, eaves or lanterns you want to twinkle. The Sensitivity slider decides how readily a bright spot counts as a bulb.
- **Sparkle:** with no regions it sparkles everywhere, but only on bright pixels. With regions it sparkles only inside them. **Sparkle everywhere except the regions** turns that around. Soft edge applies.

### Magic wand

The wand grabs the part of the photo that looks like the spot you click, and turns it into a region, or adds it to one, so you don't have to place every corner by hand. It works on every tab except Glass.

- **Controls:** the wand toggle is an icon-only button (tooltip and screen-reader name "Magic wand") between **Add region** and **Delete**. **W** also toggles it. While it is on, a **Tolerance** slider (0–100, default 30) and a line of help appear under the buttons. A higher tolerance grabs a wider range of colours.
- **Getting the photo ready:** the wand reads its own copy of the whole, uncropped photo, at most 2048 pixels on the long side. The toggle is disabled with the tooltip "Getting the photo ready…" while that copy is decoded, and with "The magic wand couldn't read this photo." if it can't be (the error is logged as `wand-decode-failed`).
- **Click or brush:** click to grab the connected pixels whose colour is close to the clicked spot (the average of the 3 × 3 pixels around it, within the tolerance on every colour channel). When the clicked pixel itself is further than the tolerance from that average, as with a speck of snow among dark needles, its own colour is used instead, so a click always grabs the pixel under it and the connected pixels like it. Drag to brush: each new spot along the path grabs with its own colour, reaching through what earlier spots grabbed, and a spot already inside the stroke's grab is skipped. The whole stroke is one grab and one undo step. The grab covers only the part of the photo the desktop shows, however far the preview is zoomed in. A press outside that part, such as on the bars beside the photo, does nothing; once a stroke has started, dragging past the photo's edge keeps grabbing at the edge.
- **Alt-click or Alt-drag removes** the grab from regions instead of adding it. **Shift-click** always starts a new region.
- **Where an adding grab goes:** a new region if Shift is held; otherwise the topmost region the stroke started inside; otherwise the selected region if the grab touches it; otherwise the topmost region it touches; otherwise a new region. "Touches" means overlapping or within twice the gap-closing radius. The region that receives it becomes selected. A new region on the Water or Wind tab gets that tab's default arrow. When the grab is in several pieces (with Shift, every piece is a new region), each piece that ends up apart from the receiving region goes on its own into the topmost other region it touches, which keeps its corners and arrow, or else becomes a new region.
- **Removing:** with no region selected, from every region the removal overlaps. With a region selected, from that region if the removal overlaps it; if it misses the selected region, from the topmost region the stroke started inside if it overlaps that one, and otherwise from every region it overlaps. A region cut in two becomes two regions, each with a copy of the arrow. A region removed entirely is deleted. A removal stays removed after the gaps are closed.
- **Handles still work:** a left press on the selected region's corner or arrow handle drags it as before, even with the wand on. Any other left press grabs. Right-drag, middle-drag and Space-drag still pan and never grab, and right-click still removes a corner. Zooming or panning during a held stroke cancels that stroke.
- **Esc** clears the region selection first, even with the wand off. With nothing selected and the wand on, Esc turns it off. While a dropdown such as **Scaling** is open, Esc only closes it. Switching tabs or turning **Show outlines** off also turns the wand off.
- **Cleaning up the grab:** small gaps in the grab are closed (a radius of 6 pixels at 2048 pixels, scaled down for smaller copies, at least 1), and pieces smaller than 0.05 % of the photo are dropped. Closing is applied only near the grab, so the rest of an existing outline is never reshaped. Pieces that touch only at a corner pixel count as joined. Only outer boundaries are traced, so a hole inside a grab is filled. On the Wind tab an adding grab is first grown by 1 % of the photo's height, so a tree's tips and the edge of its foliage end up inside the region (see [Wind regions](#wind-regions)); the growth stops at the edge of the part of the photo the desktop shows. Removing grabs and other tabs are never grown.
- **Your corners are kept.** When a grab changes an existing region, corners you placed on the parts of the outline the grab didn't change stay exactly where they are, in the same order. Only the changed stretch (the part where the old and new shapes differ near the grab, plus the closing radius and 2 pixels) is replaced by the traced edge, simplified to as few corners as fit. Tidying the pixels far from the grab doesn't count as a change: joining pixels that touch at a corner, and dropping specks such as the stray pixels a thin spike you drew leaves at its tip. A part of the region that is already apart from the rest in pixels, far from the grab (beyond a neck thinner than a pixel), stays in the region. Corners are lost only where the grab changed the shape, on a part a removal cut away, or when the whole outline has to be re-simplified (below).
- **Limits:** the usual limits apply (16 regions, 3 to 64 points). If the new stretches won't fit in 64 corners, they are simplified harder first; if the corners you placed can't be kept (too many to fit in 64, or the stitched outline would cross itself), the whole outline is re-simplified and the status line says "The outline was simplified to fit 64 corners." If a grab would need more than 16 regions, the smallest pieces are left out and the status line says "That would need more than 16 regions; the smallest pieces were left out." When both happen, both messages show, one per line.
- **Nothing changed:** when a click or stroke leaves the regions as they were (for example it grabbed only specks, or only pixels already inside the region), the status line says "Nothing was grabbed. Try a higher Tolerance." for an add, or "Nothing was removed." for a remove, and there is no undo step.
- **Speed:** the flood is vectorized and the morphology works on row runs, and the tint redraws at most about 60 times a second while you brush. On a 2048 × 1365 copy a click aims for about 100 ms (Release).

#### Why the tint is drawn by the preview renderer

While you click or brush, the grab shows as a tint over the preview: blue for an add, red for a remove, with a brighter edge. It is drawn by the preview's own Direct3D renderer (`WandTintRenderer`) for the same airspace reason as the handles, described in [Why the handles are drawn by the preview renderer](#why-the-handles-are-drawn-by-the-preview-renderer): a WPF element can't draw over the preview's child window, and drawing in the renderer keeps the tint aligned with the photo at any zoom, DPI or window size. When the stroke ends, the outline it made replaces the tint.

### Fixes over the preview

These preview bugs are fixed in the app (tests in `RegionEditorTests`):

- Undo and Redo drop the selection, because the selected region may no longer exist.
- Undo during a drag cancels the drag. Undo with an uncommitted soft-edge change reverts only that change instead of also stepping back.
- Drags stay on the visible part of the image, so a corner can't be lost off-screen under Fill or Center cropping.
- With **Show outlines** off nothing can be edited, because you can't see what you'd be changing. **Add region** turns the outlines back on.

## Why the handles are drawn by the preview renderer

The preview is a Win32 child window in an `HwndHost`, and WPF can't draw over it (airspace). The two options were a transparent layered window over the preview, or drawing the handles in the preview's own Direct3D renderer.

The app draws them in the renderer (`RegionOverlayRenderer`) and reads the mouse from the child window's messages (`PreviewHost.WndProc`), because:

- **It always lines up.** The renderer draws the handles with the same image rectangle it uses for the photo and the snow, so they stay pixel-aligned at any DPI. The scene is drawn at the desktop's resolution and doesn't depend on the preview's size, so resizing the window only resizes the swap chain, and the handles stay aligned throughout.
- **There's no second window to keep in sync.** A layered window would have to follow every move, resize, minimize, DPI change and virtual-desktop switch, hide when the Apply panel hides the preview, and it would visibly lag behind while the main window moves.

The cost is a small SDF shader for lines and circles, and mouse capture through `SetCapture`.

## Homography

Rain on glass is the effect that uses 4-corner planes. Its panes are mapped with the square-to-quad homography described under **Glass panes** above, and the shader's pane-space constants are in `docs/effects-model.md`. Snow, rain and water use only their masks (and water its flow field). Wind, lights and sparkle are described in the same document.
