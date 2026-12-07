# Windows test checklist

Everything the engine does on a real desktop has to be checked on a real Windows machine. CI can only build the engine and run tests. Work through each item, write what you saw in **Result**, and send the results back (plus `desktop.json` from step 3).

Logs are in `%LOCALAPPDATA%\LiveWallpaper\logs\engine.log`. Set `LIVEWALLPAPER_DEBUG=1` before starting the engine for more detail.

## Milestone 1: still image behind the icons

Run the commands from PowerShell in the folder you unzipped.

1. **Get the build.** Download `LiveWallpaper-win-x64` from the latest green run on the repo's Actions page, or run `gh run download -R noahfgarrett/live-wallpaper -n LiveWallpaper-win-x64`. Unzip it. The first launch shows a SmartScreen warning, because the build isn't signed. Click **More info → Run anyway**.
   - Result:
2. **List monitors.** Run `.\LiveWallpaper.Engine.exe --list-monitors`.
   - Expected: all three displays are listed, each with a long id, its bounds and a DPI (for example 96, 120 or 144). One is marked primary.
   - Result:
3. **Dump the desktop.** Run `.\LiveWallpaper.Engine.exe --dump-desktop desktop.json`.
   - Expected: it prints `Desktop layout: ProgmanChild { ... }` on 24H2, and `desktop.json` is created. Send the file back.
   - Result:
4. **Show a photo.** Run `.\LiveWallpaper.Engine.exe --set "C:\path\to\photo.jpg" --monitor all --scaling fill`, then `.\LiveWallpaper.Engine.exe`.
   - Expected: the photo fills all three displays, behind the icons. The icons are still visible on top, and nothing flickers.
   - Result:
5. **Icons and shell still work.**
   - Expected: you can click, drag and rename icons. Right-clicking the desktop opens the menu. The taskbar is unaffected. Alt+Tab shows no Live Wallpaper window. The engine doesn't appear in the taskbar.
   - Result:
6. **Scaling modes.** Run `--set <photo> --monitor <one id> --scaling fit`, then repeat with `stretch` and `center`.
   - Expected: the change appears on that monitor only, within about a second. Fit shows black bars; Center shows the photo at its native size.
   - Result:
7. **Explorer restart.** In Task Manager, find **Windows Explorer** and choose **Restart**.
   - Expected: the wallpaper comes back within about 2–6 seconds, still behind the icons.
   - Result:
8. **Unplug and replug a monitor.** Unplug one external monitor, wait, then plug it back in.
   - Expected: the remaining displays keep their wallpaper. After replugging, the returning monitor gets its wallpaper again, with no window stranded in the wrong place.
   - Result:
9. **Change DPI.** In Settings → Display, change one monitor's scale (for example to 150%).
   - Expected: the image still exactly fills that monitor, with no gap and no overflow onto its neighbour.
   - Result:
10. **Second launch.** Run `.\LiveWallpaper.Engine.exe` again while it's already running.
    - Expected: nothing changes, and Task Manager still shows exactly one `LiveWallpaper.Engine`.
    - Result:
11. **Stop.** Run `.\LiveWallpaper.Engine.exe --stop`.
    - Expected: it prints "Live Wallpaper stopped.", your normal Windows wallpaper is back, and no `LiveWallpaper` process remains.
    - Result:
12. **Crash recovery.** Start the engine, then end `LiveWallpaper.Engine` in Task Manager.
    - Expected: after the kill the desktop may show stale content until Explorer repaints. Start the engine again: the desktop is restored and the wallpaper reappears.
    - Result:
13. **Bad files.** Run `--set` with a path that doesn't exist, then with a `.txt` file renamed to `.jpg`.
    - Expected: each gives a clear one-line error, and a running engine is unaffected.
    - Result:
14. **Phone photo orientation.** Set a portrait photo taken on a phone.
    - Expected: it's upright, the same way the Photos app shows it.
    - Result:
15. **Slideshow or Spotlight users.** If your normal background is a slideshow or Windows Spotlight, start and then `--stop` the engine.
    - Expected: the slideshow or Spotlight is still active afterwards (Settings → Personalization → Background).
    - Result:
16. **New monitor to the left.** With the engine running, add or arrange a monitor to the left of the primary in Settings → Display.
    - Expected: every display's wallpaper lines up with its own screen afterwards.
    - Result:
17. **Resource use.** With the wallpaper showing on all monitors for 1 minute, read Task Manager's **Details** tab.
    - Expected: note the **Memory (private working set)** and **CPU** for `LiveWallpaper.Engine.exe`. CPU should be about 0%, since M1 draws once.
    - Result:

## Milestones 2 + 3: the app and live snow

Start fresh: run `LiveWallpaper.Engine.exe --stop` from an older build if one is running, then open **LiveWallpaper.exe** from the new zip.

1. **First launch.**
   - Expected: a dark window with Library, Settings and Performance on the left. The status line at the bottom turns green within a few seconds, and a snowflake icon appears in the tray.
   - Result:
2. **Import.** Use **Import images** to add `photo.png`, then drag another photo onto the window.
   - Expected: both appear as cards with thumbnails.
   - Result:
3. **Bad file.** Import a `.txt` file renamed to `.jpg`.
   - Expected: a "file was skipped" message naming it, and no card for it.
   - Result:
4. **Editor preview.** Click **Edit** on a card.
   - Expected: the photo fills the preview and snow falls smoothly. Dragging any slider changes it immediately, with no stutter.
   - Result:
5. **Apply to all displays.** In the editor, choose **Apply to desktop → All displays → Apply**.
   - Expected: snow falls behind the icons on all three screens, and the card shows "On desktop".
   - Result:
6. **Apply to one display.** Apply a different photo to one display only.
   - Expected: only that screen changes.
   - Result:
7. **Live changes.** With the image applied, move the Density and Wind sliders.
   - Expected: the desktop snow changes within a moment.
   - Result:
8. **Icons and shell.**
   - Expected: icons stay clickable and draggable, right-click and drag-select on the desktop still work, and nothing shows in Alt+Tab.
   - Result:
9. **Close the app.**
   - Expected: the window closes, the snow keeps falling, and the tray icon stays.
   - Result:
10. **Second launch.** Open LiveWallpaper.exe twice.
    - Expected: the second launch brings the existing window forward. There's still one app window.
    - Result:
11. **Tray menu.** Right-click the tray icon and try each item: Open, Pause animation (snow freezes), Resume, Change wallpaper, Settings.
    - Expected: each does what it says.
    - Result:
12. **Remove while applied.** Remove the applied image from the library.
    - Expected: that display goes back to your normal wallpaper, and the original photo file is still where it was.
    - Result:
13. **Settings.** Turn on Start with Windows, sign out and back in, then turn it off again. Set the frame rate to 30 fps.
    - Expected: the wallpaper comes back after signing in. At 30 fps the Performance page shows about 30 fps.
    - Result:
14. **Exit.** Choose **Exit** from the tray.
    - Expected: the app and engine both close, your normal wallpaper is back, and no LiveWallpaper process remains in Task Manager.
    - Result:
15. **Resources.** With snow on all three displays at the default settings for 5 minutes, open the Performance page.
    - Expected: note the frame rate, engine memory and engine CPU. The targets are roughly 60 fps, under 150 MB and a few percent CPU.
    - Result:

## Milestone 4: effect regions

Use the v0.3.1-m4 zip. Pick a photo with a window or a clear sky, and open it in the editor.

0. **Upgrade over a running older engine.** Start an older build's engine (for example `LiveWallpaper.Engine.exe` from v0.1.0-m1 or v0.2.0-m3) and leave it running. Then, without stopping it, open **LiveWallpaper.exe** from the new zip.
   - Expected: within about 10 seconds the status line turns green and the old engine is gone from Task Manager (one `LiveWallpaper.Engine` process remains, from the new folder). Applying an image works. You never see "The wallpaper engine couldn't be started."
   - Result:
1. **Old library.** Before anything else, check the library from v0.2.0-m3.
   - Expected: every image is still there with its snow settings. Nothing was reset.
   - Result:
2. **Add a region.** Click **Add region**.
   - Expected: a 4-corner outline with round handles appears in the middle of the preview, and snow now falls only inside it.
   - Result:
3. **Keystone.** Drag each corner onto the corners of a window or the sky.
   - Expected: only the dragged corner moves, the shape follows like a projector keystone, and the handles stay exactly under the mouse.
   - Result:
4. **Invert.** Turn on **Snow everywhere except the regions**.
   - Expected: snow falls everywhere except inside the outline.
   - Result:
5. **Soft edge.** Move **Soft edge** from 0 to 10%.
   - Expected: at 0% the snow stops at a sharp line, and higher values fade it more and more gradually across the outline.
   - Result:
6. **Add and remove corners.** Hover an edge of the selected region until a dot appears, click and drag it. Then right-click a corner. Then click a corner and press Delete. Try to go below 3 corners.
   - Expected: a corner is added where you clicked, right-click and Delete each remove one, and a triangle can't lose another corner.
   - Result:
7. **Move and limits.** Set scaling to **Fill** on a photo of a different shape than your screen, drag the region body far past the edge of the preview, then drag a corner outside the preview.
   - Expected: the region stops at the edge of the visible picture, and the corner stops at the edge. Nothing ends up out of sight.
   - Result:
8. **Several regions.** Add a second region overlapping the first.
   - Expected: snow falls in both, including where they overlap.
   - Result:
9. **Undo and redo.** Make three changes (a drag, invert, a soft-edge change), then press **Undo** three times and **Redo** three times, and try Ctrl+Z, Ctrl+Y and Ctrl+Shift+Z. Then start dragging a corner and press Ctrl+Z before releasing.
   - Expected: each step undoes one whole change (one per drag), no handle stays selected after undo or redo, and Ctrl+Z mid-drag puts the corner back and stops the drag.
   - Result:
10. **Hide outlines.** Turn off **Show outlines**, then click and drag on the preview.
    - Expected: no outlines or handles, and nothing changes when you click or drag. **Add region** turns the outlines back on.
    - Result:
11. **Scaling.** Switch scaling between Fill, Fit, Stretch and Center.
    - Expected: the regions stay on the same part of the photo in every mode.
    - Result:
12. **Apply.** **Apply to desktop → All displays**.
    - Expected: on every display, snow follows the regions exactly as in the preview, on the same part of the photo even on a display with a different shape.
    - Result:
13. **Live drag.** With the image applied, drag a corner and move **Soft edge** to 10% while watching the desktop. Repeat with **Soft edge** at 0% and at 0.1%, ideally on a 4K display.
    - Expected: the desktop follows within a moment and the snow keeps falling smoothly at every soft edge, with no long freezes.
    - Result:
14. **Saved.** Close the app, reopen it and edit the same image. Then choose tray → **Exit**, start the app again and look at the desktop.
    - Expected: the regions, invert and soft edge are all as you left them, both in the editor and on the desktop.
    - Result:
15. **High DPI.** Set a display to 150% scaling, move the app there and edit regions.
    - Expected: the handles are a comfortable size and sit exactly under the mouse.
    - Result:
16. **Resources.** With regions on all three displays for 5 minutes, open the Performance page.
    - Expected: note the frame rate, engine memory and CPU. They should be close to the Milestone 2 + 3 readings.
    - Result:

## Milestone 5: rain, glass and water

Use the v0.4.0-m5 zip. Three photos help: a street or landscape for rain, a window seen at an angle for glass, and a waterfall for water. The editor now has four tabs, **Snow**, **Rain**, **Glass** and **Water**. Each tab has its own on/off switch, sliders, regions and undo history, and every effect that's switched on runs in the preview at the same time.

0. **Upgrade over a running v0.3.1-m4 engine.** Apply an image with v0.3.1-m4 and leave its engine running. Then, without stopping it, open **LiveWallpaper.exe** from the new zip.
   - Expected: within about 10 seconds the status line turns green, and Task Manager shows exactly one `LiveWallpaper.Engine` process, from the new folder. The image that was on the desktop comes back with its snow. You never see "The wallpaper engine couldn't be started." or "An older Live Wallpaper engine is running and couldn't be replaced."
   - Result:
1. **Old library.** Before changing anything, look at the library from v0.3.1-m4, then edit an image that has snow regions.
   - Expected: every image is still there with its snow settings, and the Snow tab shows its regions, invert and soft edge as before. Rain, Glass and Water are all off.
   - Result:
2. **Tabs.** Look at the four tabs at the window's default size, then drag the window as narrow as it goes. Switch each effect on and off, and open each tab.
   - Expected: at both sizes the four pills fit on one row, with icon and label uncut. A small dot shows on the tab of each effect that's on, and goes away when it's turned off. The editor opens on Snow. On **Glass** there's no "everywhere except" switch and no line about adding corners. On **Water** there's no "everywhere except" switch. On **Rain** the switch reads "Rain everywhere except the regions".
   - Result:
3. **Rain look.** On the Rain tab, turn rain on and move each slider: Density, Speed, Wind, Streak length and Brightness.
   - Expected: thin streaks fall in depth layers at different speeds, not identical lines at one speed. Each slider changes the preview immediately, with no stutter.
   - Result:
4. **Rain and wind.** Move **Wind** from 0 to 100% and watch for a minute.
   - Expected: at 0% the rain falls straight down. Higher values slant the streaks more, and gusts sweep the slant back and forth. The streaks point the way they move.
   - Result:
5. **Rain regions.** Add a region, drag its corners onto the sky, then turn on **Rain everywhere except the regions**.
   - Expected: rain falls only inside the region, then everywhere except inside it, just as snow does in Milestone 4.
   - Result:
6. **Glass in perspective.** On a photo of a window seen at an angle, open the Glass tab, turn glass on, click **Add pane** and drag the four corners onto the window's corners.
   - Expected: drops appear only inside the pane, and they look smaller and squashed toward the far side of the window, following its perspective. Each drop shows a small, upside-down view of the scene behind it, with a bright rim. Without any pane, the whole picture is the glass.
   - Result:
7. **Fog.** Move **Fog** from 0 to 100%.
   - Expected: at 0% the glass between drops is clear. Higher values blur and lighten the scene behind it more and more, until at 100% it's heavily misted. The drops still show the scene behind them.
   - Result:
8. **Sliding drops.** Set **Sliding** to 100% and watch for a minute, then set it to 0%.
   - Expected: larger drops sit still for a while, then slide down in stop-start runs with a slight sideways wobble. They don't all move at once. Each leaves a trail of tiny beads and a clear streak through the fog that fades the further it is behind the drop. After a drop slides off the bottom, its trail and beads fade away rather than vanish at once, and the next sliding drop fades in where it sits. No drop, trail or bead pops in or out. At 0% no drop slides, and the small beads still come and go.
   - Result:
9. **Panes keep 4 corners.** Select a pane, hover its edges, click an edge, right-click a corner, then click a corner and press Delete. Drag a corner and drag inside the pane.
   - Expected: no dot appears on the edges, and no corner is ever added or removed. Dragging a corner moves only that corner (keystone), and dragging inside moves the whole pane.
   - Result:
10. **Water flows.** On a waterfall photo, open the Water tab, turn water on and click **Add water region**. Drag its corners around the falling water, keeping a little above the top of the fall in view. Watch it for a minute.
    - Expected: the region comes with an arrow pointing down. The water flows along the arrow smoothly and continuously, with no visible reset, pulse or jump. Rock or sky above the region isn't dragged down into the water. Outside the region the photo doesn't move.
    - Result:
11. **Arrow.** Drag the arrow's round head to point along the river or the fall. Make it as short as it goes, then as long as it goes, then drag it past the edge of the preview.
    - Expected: the water flows the way the arrow points. A longer arrow flows faster. The arrow stops at a shortest and a longest length, and its head stops at the edge of the visible picture.
    - Result:
12. **Water regions.** Add a second water region with its own arrow, for example where the river turns. Add and remove corners as on the Snow tab. Click elsewhere to deselect.
    - Expected: each region flows its own way. Corners are added and removed as for snow (at least 3). Every region shows its arrow, and only the selected one has the round head to drag. With water on but no regions, nothing in the photo moves.
    - Result:
13. **Stretch and foam.** Move **Stretch** from 0 to 100%, then **Foam** from 0 to 100%.
    - Expected: low Stretch gives a tight shimmer, and high Stretch long streaming streaks, while the water flows at the same speed. Foam adds churning white streaks on bright white water, and dark water stays calm.
    - Result:
14. **Mist.** Move **Mist** from 0 to 100% and look at the base of the waterfall, where its region ends.
    - Expected: at 0% there's no spray. Higher values add a drifting spray that rises from the base and softens the hard line where the region ends. It reaches further at higher values, and moving the slider never makes the water jump.
    - Result:
15. **Regions per tab.** Give Snow a region, then switch to the Rain, Glass and Water tabs in turn.
    - Expected: only the open tab's outlines and arrows are drawn, and you can only edit those. Snow still falls only in its own region while another tab is open. Each tab keeps its own regions and soft edge, and Snow and Rain their own invert.
    - Result:
16. **Undo per tab.** Make a change on the Snow tab and another on the Water tab. On Water, press **Undo** (and Ctrl+Z), then switch to Snow and press Undo. Try Redo (Ctrl+Y) on each.
    - Expected: Undo and Redo on each tab change only that tab's regions, one whole change at a time, and Snow's change can still be undone after working on Water.
    - Result:
17. **All four at once.** Turn on snow, rain, glass and water on one image, each with its region.
    - Expected: all four run together in the preview. Water flows under the rain and snow, and the glass drops show the rain and snow behind them.
    - Result:
18. **Live on the desktop.** **Apply to desktop → All displays**. Then, on each tab in turn, switch the effect off and on, move every slider, and drag a region's corner (and the water arrow).
    - Expected: on every display, the desktop matches the preview and follows each change within a moment, with the effects on the same part of the photo.
    - Result:
19. **Library badges.** Go back to the library.
    - Expected: the image's card shows a badge for each effect that's on: Snow and Rain when on with a density above 0, Glass when on, Water when on with at least one region. Turning an effect off removes its badge.
    - Result:
20. **Saved.** Close the app, reopen it and edit the same image. Then choose tray → **Exit**, start the app again and look at the desktop.
    - Expected: every tab's settings, regions and arrows are as you left them, both in the editor and on the desktop.
    - Result:
21. **Resources.** With snow only on all three displays for 5 minutes, write down the GPU and CPU of `LiveWallpaper.Engine` from Task Manager's **Processes** tab (add the GPU column if it's hidden) and the frame rate from the Performance page. Then turn all four effects on and repeat. Do this on the laptop's own screen and on the external 4K or 1440p monitor.
    - Expected: record all the numbers for both cases. The frame rate stays near 60 fps with all four on. (The Performance page's Particles count is snowflakes plus rain streaks.)
    - Result:
22. **Overnight.** Leave all four effects running on the desktop overnight.
    - Expected: in the morning the snow, rain, glass drops and water all still move as smoothly as when you started, with no jumps, jitter or stalls.
    - Result:

### Sharp, zoomable preview

Use a large photo with fine detail (leaves, fur, or text), and run these on the laptop and on an external monitor.

23. **Sharp at Fit.** Open the photo in the editor, with the zoom at **Fit**. Apply it to the desktop and compare fine detail (leaves or text) in the preview with the same spot on the desktop.
    - Expected: the preview is sharp, with no blur or shimmering, and shows the same detail as the desktop, just smaller. Snow, rain, glass drops and water look the same size relative to the photo as on the desktop.
    - Then resize the window so Fit is around 60–70 %, compare fine detail (text or leaves) again, and zoom slowly across 50 % with the wheel or the bar.
    - Expected: at 60–70 % fine detail shows no shimmer, moiré or beat pattern. Sharpness doesn't jump when the zoom crosses 50 %.
    - Result:
24. **Wheel zoom at the cursor.** Put the cursor on a small feature (a leaf, a letter) and roll the wheel up a few notches, then down.
    - Expected: each notch zooms by about a quarter, and the feature under the cursor stays under it. A notch that would cross 100 % stops at exactly 100 % (the bar reads "100 %"), and the next notch carries on. Zooming out stops at Fit, and zooming in stops at 400 %. At 100 % the picture is pixel-exact: one screen pixel per desktop pixel, and finer detail than at Fit.
    - Result:
25. **Zoom bar.** Look at the bar under the preview at Fit, then click **+** until it stops, then **−** until it stops, then zoom in and click **Fit**.
    - Expected: the bar shows the zoom as a percentage of the desktop's size (for example "47 %"). At Fit, **−** and **Fit** are disabled. At the maximum, **+** is disabled. **Fit** returns to the fitted view.
    - Result:
26. **Zoom shortcuts.** Open the editor and, without clicking anything, press Ctrl+= and Ctrl+− a few times, then Ctrl++ (Ctrl+Shift+=), then Ctrl+1, then Ctrl+0.
    - Expected: the shortcuts work straight away, with no click first. Ctrl+= and Ctrl++ zoom in and Ctrl+− zooms out. Ctrl+1 shows 100 %, centred on the preview. Ctrl+0 returns to Fit. The percentage on the bar follows each.
    - Result:
27. **Pan with the right and middle buttons.** Zoom in to 200 %. Drag the picture with the right button held, then with the middle button. Then add a region, and right-click one of its corners without moving the mouse.
    - Expected: both drags move the picture, and it can't be dragged past its edges. A right-click on a corner without a drag removes the corner (not below 3, and never on a glass pane), and does not move the picture. A right-drag that starts on a corner pans instead of removing it.
    - Result:
28. **Pan with Space.** Zoom in, hold Space and drag with the left button. Then click one of the switches in the side panel (for example the effect's on/off switch), move the cursor onto the preview, and hold Space and drag again.
    - Expected: Space plus a left-drag pans the picture, and no region, corner or arrow moves. After clicking the switch, Space and a drag over the preview still pans, and the switch does **not** flip.
    - Result:
29. **Space still toggles a switch.** Click a switch in the side panel so it has focus, keep the cursor over the side panel, and press Space.
    - Expected: the switch flips, as it always did. Space only pans when the cursor is on the preview.
    - Result:
30. **Wheel with "Scroll inactive windows" off.** In Windows Settings, go to **Bluetooth & devices → Mouse** and turn **Scroll inactive windows when I hover over them** off. With the editor window focused, roll the wheel over the preview. Then click on a different window, bring the editor back without clicking the preview, and roll the wheel over the preview again. Turn the setting back on afterwards.
    - Expected: the wheel zooms the preview at the cursor each time, whichever part of the editor had focus. It doesn't scroll the side panel while the cursor is on the preview.
    - Result:
31. **Handles at 400 %.** Zoom to 400 % on a region corner. Drag the corner, drag the region's inside, then switch to the Water tab and drag an arrowhead. Drag each one toward and past the edge of the preview.
    - Expected: the handles, outlines and arrows stay the same on-screen size as at Fit and line up with the photo. Dragging is smooth and precise. A drag stops at the edge of the visible part of the zoomed view, so a corner can't be lost off-screen, and a click-and-pan afterwards reveals the rest.
    - Result:
32. **Resize while zoomed.** Zoom to 200 % on a feature near the middle and drag the window's edge wider and narrower. Then press Ctrl+0 and resize it again.
    - Expected: while zoomed, the feature at the centre of the preview stays at the centre as the window changes. At Fit, the picture stays fitted to the new size and the bar reads the new fit percentage.
    - Result:
33. **Zoom resets.** Zoom in, then switch to another image in the library and back, then zoom in again and change **Scaling** (for example from Fill to Center).
    - Expected: the zoom is Fit each time the editor opens, and after an image change or a scaling change. It isn't remembered between sessions.
    - Result:
34. **Center scaling crop.** Use a photo larger than your primary display, set **Scaling** to **Center**, and compare the preview at Fit with the desktop.
    - Expected: the preview shows the same crop of the photo as the desktop, and the region outlines sit on the same features. Do this on a 4K monitor too, if you have one.
    - Result:
35. **GPU with the editor open.** Close the editor (go back to the library) and note the GPU of `LiveWallpaper.exe` and `LiveWallpaper.Engine` in Task Manager's **Processes** tab. Then open an image with snow, rain, glass and water on, leave the editor open for a minute at Fit, and note it again. Repeat at 400 %.
    - Expected: record the numbers. The preview renders at the size of your primary display, so the editor uses more GPU than the library, and more on a 4K display. The preview stays smooth, and the desktop engine doesn't slow down. GPU drops back when you return to the library.
    - On a 4K screen, set **Soft edge** to 0 and drag a region corner around the preview for a few seconds.
    - Expected: the drag follows the mouse with no hitching.
    - Result:

## Milestone 6: wind, lights and sparkle

Use the v0.6.0-m6 zip, and the snowy alpine cabin photo: string lights on a big pine on the left, lit eaves, lanterns along a fence, a valley village and a snowy foreground. The editor now has seven tabs: **Snow**, **Rain**, **Glass**, **Water**, **Wind**, **Lights** and **Sparkle**, in two rows. Each tab has its own on/off switch, sliders, regions and undo history.

0. **Upgrade over a running v0.5.x engine.** Apply an image with the v0.5.x build and leave its engine running. Then, without stopping it, open **LiveWallpaper.exe** from the new zip.
   - Expected: within about 10 seconds the status line turns green, and Task Manager shows exactly one `LiveWallpaper.Engine` process, from the new folder (the new engine speaks protocol 3 and replaces the old one, which spoke protocol 2). The image that was on the desktop comes back with its effects. You never see "The wallpaper engine couldn't be started." or "An older Live Wallpaper engine is running and couldn't be replaced."
   - Result:
1. **Old library.** Before changing anything, look at the library from v0.5.x, then edit an image that has snow or rain.
   - Expected: every image is still there with its settings and regions. Wind, Lights and Sparkle are all off.
   - Result:
2. **Tabs.** Look at the seven tabs at the window's default size, then drag the window as narrow as it goes. Switch each effect on and off, and open each tab.
   - Expected: the tabs sit in two rows, four above three, with icon and label uncut at both sizes. A small dot shows on the tab of each effect that's on. On **Wind**, **Lights** and **Water** there is no "everywhere except" switch. On **Sparkle** the switch reads "Sparkle everywhere except the regions".
   - Result:
3. **Lights on the pine.** On the Lights tab, turn lights on, click **Add region** and drag its corners around the string lights on the big pine on the left.
   - Expected: after a moment a line under the sliders reads "Found N lights" (or "Found 1 light"). The bulbs on the string twinkle in their own colours, each at its own pace, and the tree and snow between them stay as in the photo. With no region, no bulb twinkles and no "Found" line shows.
   - Result:
4. **Lights on the eaves and fence.** Move the region (or add a second one) to take in the lit eaves of the cabin, then the lanterns along the fence.
   - Expected: the lanterns twinkle. On the eaves, the bulbs on the roof line twinkle, but the densely packed icicle lights may be missed in places. If so, raise **Sensitivity** and see whether more of them come in. Lit windows twinkle only at high Sensitivity. Snow specks aren't picked up as bulbs. The count follows each change to the region.
   - Result:
5. **Sensitivity.** Move **Sensitivity** from 0 to 100% with the region on the pine, then the eaves.
   - Expected: a low value finds only the clear, bright bulbs. Higher values find more, then start to take in bright patches that aren't bulbs. "Found N lights" changes with the slider, and "No lights found here. Try a higher sensitivity." shows if there are none. The preview never freezes while it searches.
   - Result:
6. **How often and Intensity.** Move **How often** from 0 to 100%, then **Intensity**.
   - Expected: How often changes how quickly the bulbs twinkle, and no bulb jumps when you move it. At 100% each twinkle still fades out smoothly, with no flicker or pop. Intensity changes how bright and large the glow is. A bulb is never darker than in the photo.
   - Result:
7. **Wind on the pine.** On the Wind tab, turn wind on, click **Add region** and draw it around the left pine, a little larger than the tree. The new region's arrow points sideways, to the left; drag its head to the right.
   - Expected: the arrow starts out pointing left, not down. The tree rocks back and forth slowly (about once every two seconds), with the tips moving most and the base staying still. Branches move a little out of step with each other. Slow gusts make it swing further for a moment. The string lights twinkle and sway with their branches, staying on the same branches. Outside the region the photo doesn't move.
   - Result:
8. **Sway, Gusts and Flutter.** Move each from 0 to 100%.
   - Expected: Sway sets how far the tree swings. Gusts sets how much the swing builds and fades. Flutter adds a small, quick shiver in the needles. At 0 for all three the tree is still.
   - Result:
9. **Arrow direction and strength.** Aim the arrow left, up and diagonally. Make it short, then long.
   - Expected: the tree leans the way the arrow points. A longer arrow moves it further. The arrow stops at a shortest and a longest length.
   - Result:
10. **No seams.** Look closely at the region's edge, with **Soft edge** at 0%, 1% and 10%. Zoom in with Ctrl+= if it helps. Also move a region so it touches the left edge of the photo.
    - Expected: no visible line, tear or jump where the region ends, only a smooth fade into the still photo. A region at the edge of the photo behaves the same way, with nothing wrapping around.
    - Result:
11. **Overlapping wind regions.** Keep the pine's region and add a second wind region over the snowy ground, overlapping the lower third of the pine (draw it after the pine's). Leave both arrows pointing the same way, at Sway 50% and then 100%. Then drag the ground's arrow to point the other way, and then up.
    - Expected: where the ground's region starts inside the pine, there is no line, shear or tear across the tree: the pine's sway changes smoothly into the ground's over a short band. With arrows pointing different ways, the band between them moves less, but still never tears or folds.
    - Result:
12. **Folding.** Set **Sway** to 100% and draw a long arrow, then watch for a minute.
    - Expected: the photo bends and stretches, but never folds over itself, shows a mirrored copy of itself or tears.
    - Result:
13. **Sparkle on the snow.** On the Sparkle tab, turn sparkle on with no regions, then move **Amount** and **Brightness**.
    - Expected: glints appear all over the snowy foreground and the roofs, and none on the dark sky, trees or the cabin's walls. Amount changes how many, and Brightness how bright. The glints come and go without popping.
    - Result:
14. **Sparkle region and invert.** Add a region over the snow in the foreground. Then turn on **Sparkle everywhere except the regions**.
    - Expected: with a region, glints appear only inside it. With the switch on, they appear everywhere on bright pixels except inside it. **Soft edge** fades them at the border.
    - Result:
15. **Regions per tab.** Give each of Wind, Lights and Sparkle a region, then switch between the tabs. Make a change on Wind and another on Lights, press **Undo** (and Ctrl+Z) on Lights, then on Wind. Try Redo (Ctrl+Y).
    - Expected: only the open tab's outlines and arrows are drawn and can be edited. Undo and Redo on each tab change only that tab's regions, one whole change at a time.
    - Result:
16. **Live on the desktop.** **Apply to desktop → All displays**. Then, on each of the three tabs, switch the effect off and on, move every slider, and drag a region's corner (and the wind arrow).
    - Expected: on every display, the desktop matches the preview and follows each change within a moment, with the effects on the same part of the photo.
    - Then apply again, change the display resolution, and restart Explorer (as in Milestone 1, step 7). Each time the wallpaper is rebuilt, the bulbs stay lit (or, the first time an image is shown, appear within about half a second).
    - Result:
17. **Two monitors.** With two displays at different resolutions (for example 1080p and 4K), apply the image to both.
    - Expected: the same bulbs twinkle in the same places on the photo on both displays, the same number on each, and the tree sways the same way on both.
    - Result:
18. **Center scaling.** Set **Scaling** to **Center** with a photo larger than the display, and apply it.
    - Expected: the bulbs, the swaying tree and the sparkle sit on the same features as in the preview, even when part of the photo is cropped. Only the bulbs inside the visible crop twinkle.
    - Result:
19. **Library badges.** Go back to the library.
    - Expected: the card shows a badge for each effect that's on: Wind and Lights when on with at least one region, Sparkle when on. Turning an effect off removes its badge.
    - Result:
20. **Saved.** Close the app, reopen it and edit the same image. Then choose tray → **Exit**, start the app again and look at the desktop.
    - Expected: every tab's settings, regions and arrows are as you left them, both in the editor and on the desktop, and the same bulbs twinkle.
    - Result:
21. **Resources.** With snow only on all displays for 5 minutes, write down the GPU and CPU of `LiveWallpaper.Engine` from Task Manager's **Processes** tab (add the GPU column if it's hidden) and the frame rate from the Performance page. Then turn on Wind, Lights and Sparkle as well (with snow) and repeat. Do this on the laptop's own screen and on the external 4K or 1440p monitor.
    - Expected: record all the numbers for both cases. The frame rate stays near 60 fps with all three on.
    - Result:
22. **An hour.** Leave wind, lights and sparkle running on the desktop for an hour, then look.
    - Expected: the tree still sways as smoothly as at the start, and the bulbs still twinkle in the same places. No drift, no jumps, no popping and no stalls.
    - Result:

## Magic wand

Use the snowy alpine cabin photo. Open the editor on the Wind tab. The wand button sits between **Add region** and **Delete** on every tab except Glass.

1. **The toggle.** Look at the buttons under the tab on Snow, Wind and Water, with the editor at its default size and at its narrowest.
   - Expected: the wand is an icon-only button between **Add region** and **Delete**, with the tooltip "Magic wand (W)". It looks like a sibling of the other two, with the same height, and **Add water region** on the Water tab isn't truncated. On the Glass tab the wand isn't shown.
   - Result:
2. **First click.** Open a photo and, as soon as the wand button enables (before that its tooltip reads "Getting the photo ready…"), turn it on and click the left pine.
   - Expected: the first click grabs, with no need to click twice. **Tolerance** (default 30) and the help line appear under the buttons.
   - Result:
3. **Left pine.** On the Wind tab with the wand on at the default tolerance, grab the whole left pine by clicking on it.
   - Expected: the pine becomes one region in 5 clicks or fewer, and the region is selected. A blue tint shows over the grab while you press and is replaced by the outline when you release.
   - Result:
4. **Smoke as water.** On the Water tab, grab the chimney smoke with the wand.
   - Expected: it becomes a water region with the default arrow, pointing down.
   - Result:
5. **Hand-tuned corner.** On the Wind tab, drag one corner of the pine's region to a place of your own, well away from the branch you'll click next, and note it. Also add a corner on the far side and drag it out into a long, thin spike. Then click a branch the region doesn't cover yet.
   - Expected: the branch joins the region, and the corner you moved and the spike's tip stay exactly where you put them.
   - Result:
6. **Shift-click.** With the pine's region selected, Shift-click the roof.
   - Expected: the roof becomes a new region, which is then selected. The pine's region is unchanged.
   - Result:
7. **Esc twice.** With a region selected and the wand on, press Esc, then Esc again.
   - Expected: the first Esc clears the selection and the wand stays on. The second turns the wand off, and the toggle pops up and **Tolerance** and the help line go away. With the wand off and a region selected, Esc clears the selection.
   - Result:
8. **Alt-remove.** Turn the wand on, then Alt-drag across the middle of a tall region. Then, with a different region selected, Alt-click inside the tall region's part that is left. Finally, after Alt-dragging a small region away completely, Alt-click the same spot again.
   - Expected: a red tint shows while you press. The region splits into two, each with its own arrow on the Wind or Water tab. Releasing Alt doesn't open the window's menu bar or move focus to it. Alt-dragging across a small region removes it completely. The Alt-click with another region selected removes from the region you clicked in, and the selected region is unchanged. The second Alt-click on the small region's spot changes nothing, and the status line says "Nothing was removed."
   - Result:
9. **Undo.** Press Ctrl+Z after the grab in step 3, after step 8, and once more.
   - Expected: each click or stroke is one undo step, and Undo returns the regions to exactly how they were before it (same corners). Ctrl+Y brings the change back.
   - Result:
10. **17th region.** Make 16 regions with Shift-clicks on separate parts of the photo, then Shift-click a 17th.
    - Expected: no 17th region appears, and the status line shows "That would need more than 16 regions; the smallest pieces were left out." The message goes away on the next stroke.
    - Result:
11. **Nothing grabbed.** Set **Tolerance** to 0 and click a busy, speckled part of the photo, such as the snowy needles.
    - Expected: if the click grabs only a speck, no region changes, there is no undo step, and the status line says "Nothing was grabbed. Try a higher Tolerance." At the default tolerance, clicks on the needles grab.
    - Result:
12. **A stroke reaching another region.** With the pine's region selected, press on the pine and brush onto another region, such as the roof.
    - Expected: the pine's region grows where you brushed on the pine, and the roof's region grows where you brushed on the roof, keeping its own corners elsewhere. Anything grabbed in between joins the region it touches, or becomes a new region. One Ctrl+Z undoes all of it.
    - Result:
13. **Tint alignment.** Hold the mouse down on the pine without releasing, at Fit and then at 400 % zoom.
    - Expected: the tint sits exactly over the pixels under the cursor and lines up with the photo at both zooms. Scrolling the wheel or panning with the middle button during a held stroke cancels the stroke and leaves the regions unchanged.
    - Result:
14. **Center scaling.** Set **Scaling** to **Center** with a photo larger than the display. Grab the pine, then apply it. Then set **Scaling** to **Fit** with a photo whose shape differs from the display, so bars show beside it, and click on a bar.
    - Expected: the wand grabs only what the desktop shows, and the region lands on the same part of the photo in the preview and on the desktop. On the Wind tab, the region's outline doesn't reach past the part the desktop shows. The click on a bar does nothing: no tint, no change, no message.
    - Result:
15. **W toggle.** Press W with the focus not in a text box, then again. Switch tabs, and turn **Show outlines** off. Then, with the wand on and a region selected, open the **Scaling** dropdown and press Esc.
    - Expected: W turns the wand on and off. Switching tabs and hiding the outlines turn it off. Esc with the dropdown open only closes the dropdown: the region stays selected and the wand stays on.
    - Result:
16. **Handles.** With the wand on, drag a corner of the selected region, then its arrowhead, then press anywhere else in the photo.
    - Expected: the corner and the arrowhead drag as they do with the wand off. Any other left press grabs. Right-drag, middle-drag and Space-drag pan the photo and never grab.
    - Result:
17. **Glass.** Open the Glass tab.
    - Expected: there is no wand button, and W does nothing. Going back to Wind shows it again.
    - Result:
18. **Brushing feels smooth.** Zoom to Fit on a large photo (4000 pixels or more), and brush a long stroke across the snowy foreground, and then across the sky.
    - Expected: the tint follows the cursor with no stalls or lag, and the preview keeps animating.
    - Result:
19. **A photo it can't read.** Replace a library photo's file with a damaged one (or use a corrupt file) and open it in the editor.
    - Expected: the wand button stays disabled with the tooltip "The magic wand couldn't read this photo." and the rest of the editor should still be usable.
    - Result:

## In-app updater

This needs two releases built by CI: the first updater build (for example `v0.5.0-updater`) and a later one where only the version number changed (for example `v0.5.1-test`). Both are pre-releases. Logs for this section are in `%LOCALAPPDATA%\LiveWallpaper\logs\app.log`; look for lines starting with `[update]`.

0. **Fresh install.** Download the `v0.5.0-…` zip by hand (this is the last manual download), unzip it into a folder you own, such as `Documents\LiveWallpaper`, and run **LiveWallpaper.exe**. Apply a wallpaper with snow, and turn on **Start with Windows** in Settings.
   - Expected: everything works as before. **Settings → Updates** reads `Live Wallpaper 0.5.0 (…)`.
   - Result:
1. **Check for updates.** Choose **Check for updates**.
   - Expected: it says "**0.5.1** is available: …" with **Update** and **Release notes** buttons. **Release notes** opens the release page in your browser.
   - Result:
2. **Update.** Choose **Update**.
   - Expected:
     - The bar fills while it downloads ("Downloading 12 of 67 MB").
     - Then it shows "Installing. Live Wallpaper will restart."
     - The wallpaper may go back to your normal one for a moment. Then the app reopens on Settings, showing "Updated to 0.5.1."
     - The snow wallpaper comes back on every display.
     - There's no SmartScreen prompt.
   - Result:
3. **What's left behind.** Look in the app folder.
   - Expected: there's no `.update` folder, and no files other than the build's. `%LOCALAPPDATA%\LiveWallpaper\updates` has no `download.zip`.
   - Result:
4. **Start with Windows still works.** Sign out and back in (or restart).
   - Expected: the wallpaper comes back by itself, from the same folder, now running 0.5.1 (Settings shows the version).
   - Result:
5. **Up to date.** Choose **Check for updates** again.
   - Expected: "You're up to date."
   - Result:
6. **Test builds off.** Unzip a second copy of the 0.5.0 zip into another folder. Close the 0.5.1 window (only one Live Wallpaper window can be open), run the 0.5.0 copy, turn off **Get test builds**, and check.
   - Expected: "You're up to date." Both releases are pre-releases, so nothing is offered.
   - Result:
7. **Cancel.** In that 0.5.0 copy, turn **Get test builds** back on, choose **Update**, then choose **Cancel** while it downloads.
   - Expected: it goes back to "**0.5.1** is available", nothing in the folder changed, and the wallpaper never stopped.
   - Result:
8. **Offline.** Turn off Wi-Fi and choose **Check for updates**.
   - Expected: "Couldn't reach GitHub. Check your connection and try again." Nothing changes.
   - Result:
9. **A file in use.** In PowerShell, in the 0.5.0 copy's folder, run `$f = [IO.File]::Open("$PWD\LiveWallpaper.deps.json", 'Open', 'Read', 'Read')` to hold a file open. Then choose **Update** in the app. Afterwards, run `$f.Close()`.
   - Expected: "A file was in use, so the update was undone. …" The 0.5.0 copy still works and still shows 0.5.0, the wallpaper comes back, and there's no `.update` folder.
   - Result:
10. **Check when the app opens.** Turn on **Check when the app opens** in the 0.5.0 copy, close the window and open it again.
    - Expected: a banner at the top says "Live Wallpaper 0.5.1 is available." **View** opens Settings with the update shown. With the switch off, no banner appears and the log shows no `event=checked` line.
    - Result:
11. **Start with Windows from an older folder.** If **Start with Windows** was set up from a v0.3 or v0.4 folder, turn it off and on once in the updated build, so it points at this folder.
    - Result:

**If an updated build ever fails to start:** close any Live Wallpaper windows. In the app folder, copy everything from `.update\backup` back into the app folder, replacing files, then delete the `.update` folder and run **LiveWallpaper.exe**.

## Frame rate and covered screens

Use all three screens, each with an animated wallpaper (snow plus wind or water). Keep the app's **Performance** page open on one screen, restored (not maximized), unless a step says otherwise.

1. **Frame rate.** Set **Frame rate** to 60 in Settings and leave the desktop visible on every screen for 10 seconds.
   - Expected: the Performance page shows close to 60 fps. Under the cards, a line reads "Drawing all screens takes … ms per frame. Frames start … ms late on average, … ms at worst." Each display shows "Per frame: drawing … ms · Present … ms · graphics card … ms".
   - Result (copy all the numbers, they show where frame time goes if it's still below 60):
2. **One screen covered.** Maximize any window (a browser, say) on one of the other screens.
   - Expected: within about a second, that display says "Paused: covered by a window" with no timings, and the other two keep animating. The log has `event=screen-covered`.
   - Result:
3. **Revealed.** Minimize that window, then maximize it again and restore it with the restore button.
   - Expected: after minimizing, the wallpaper animates again at once. After restoring, it animates again within about a second.
   - Result:
4. **Full screen.** Play a video full screen (F11 or the player's full-screen button) on one screen.
   - Expected: that screen pauses. When you leave full screen it resumes within about a second.
   - Result:
5. **Every screen covered.** Maximize a window on each of the three screens and wait 5 seconds.
   - Expected: every display says "Paused: covered by a window", and **Engine CPU** drops to about 0 %.
   - Result:
6. **Show desktop.** With the windows from step 5 still maximized, press Win+D.
   - Expected: every wallpaper animates again. Press Win+D again: they pause again within about a second.
   - Result:
7. **Not paused by mistake.** Snap two windows side by side so they fill one screen together, and keep an overlay running if you use one (a game or GPU overlay, for example).
   - Expected: that screen keeps animating: only one window that covers the whole screen pauses it.
   - Result:
8. **Dragging a slider.** Open the editor on a photo and drag the **Sway** slider back and forth for 10 seconds.
   - Expected: the wallpaper keeps animating smoothly the whole time and after you let go, with no freeze.
   - Result:
