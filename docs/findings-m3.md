# Milestone 3: the app

Build 6916, VRF 21.2.7894, Avalonia 12.2.2, Blender 5.2.2 LTS, Windows 11 at 1920 x 1080 and 100% scaling.
Acceptance (brief, section 10): the owner can complete all seven points of section 1 for Haze without touching a
terminal, and the window never freezes.

## Result: the seven points for Haze, in the app

Everything below was done in the app's window with the mouse. No command line was used.

| Point | What the app showed |
| --- | --- |
| View the actual 3D character | Haze with her own model and textures, framed head to feet, from the game files |
| See its skeleton | The Skeleton button draws the 120 bones with their names; the panel says "120 bones; roots root_motion, pelvis" |
| Browse its animations | 198 clips in groups, with search, length, fps and an "offset" tag; one is missing from the game files (`ui_hero_reveal`), marked as such |
| Preview walk/run, jump and idle | Opens playing `weapon_stand_idle`, not the bind pose; `weapon_run_n` (17 f) and `jump_ground` (26 f) played |
| Identify its weapon | "haze_gun_l, haze_gun_r", High confidence, with the reason (100% of each mesh's skin weight on weapon bones) |
| Export model, skeleton, animations, textures | "Send to Blender" with the Essentials preset wrote `Haze_6916` (5 clips, 5.7 MB) to the export folder |
| Open in Blender, correctly aligned | The add-on answered: In Blender as "Haze.001": 4 objects, 5 clips |

The same package was then checked in a background Blender:

```
blender --background --factory-startup --python-exit-code 1 --python tools/blender/doctor_check.py -- renders/app-check "hero_haze=<export folder>/Haze_6916"
DOCTOR 1/1 Haze: ok
armatures 1, bones 120, meshes 3, unbound meshes 0, actions 5, frozen share 0, problems [], warnings []
```

The front render shows Haze rigged and facing the camera. The live Blender window itself was not inspected: a
background Blender window could not be captured fresh by the screen automation.

```
dotnet build DeadlockTools.slnx                                       Build succeeded, 0 warnings
dotnet test tests/DeadlockTools.Tests                                 Passed 167, Skipped 11
dotnet test ... --filter Category=RequiresGame                        Passed 9
```

## The viewport: off-screen, and why

The first spike built both presentations from brief 4.7:

| | Off-screen (copied into an Avalonia bitmap) | Native child window |
| --- | --- | --- |
| Haze, maximized, 100% | 59 fps (capped at 60), 5.3% CPU | 240 fps (vsync), 6.1% CPU |
| Flicker, stolen focus | none | none |
| Keyboard focus | takes it: arrows orbit, Shift+arrows pan, +/- zoom | never takes keyboard focus |
| Avalonia content over it | yes: loading, error and status overlays | covered by the child window |
| Page fades | fades with the page | cannot fade |

The app uses off-screen rendering. It is the only one of the two that meets the brief's keyboard, focus and state
requirements for the hero screen. `--viewport native` still starts the native child, to compare when something
looks wrong. **150% scaling was not tested** with either presentation: that needs a change to the Windows display
setting, and I am asking before making it.

## Responsiveness

A monitor on the interface thread (`ResponsivenessMonitor`) logs every pause over 100 ms, and every 30 s it logs the
worst delay and the memory in use. It starts after the first paint.

- **Debug build, ten heroes opened in a row, no diagnostics.** The worst delay was 30 to 36 ms in every
  30-second window while the heroes loaded. Loading, decoding and exporting run off the interface thread.
- **Release build.** Each page pauses once the first time it is shown: the first Characters display took 229 ms,
  the first hero 361 ms and the first Back 132 ms. Two more pauses, of 362 and 218 ms, came around the time the
  minimized window was restored. Opening Haze a second time stayed under 100 ms (worst 75 ms). Idle runs 30 to
  34 ms.
- The window opens 1.7 s after start (Debug, warm), and 4.3 s on the first launch of a fresh Release build.

Nothing freezes. The longest pause measured was 0.36 s, once per page, the first time it was used. It is the cost of
first use, mostly compiling code just in time. Precompiling the app (ReadyToRun) when it is packaged in Milestone 4
should cut it; that will be measured then.

The memory diagnostic (`DEADLOCK_TOOLS_MEMORY_CHECK=1`) runs a full garbage collection after each hero closes, and
that collection itself pauses the interface for 120 to 300 ms. It is off by default.

## Memory over ten heroes

The test opened and closed Abrams, Apollo, Bebop, Billy, Calico, Celeste, Deadman Danny, Drifter, Dynamo and
Graves with `DEADLOCK_TOOLS_MEMORY_CHECK=1`. The log then gives the memory after each hero's viewport is freed and
collected.

| | Managed | Private | Working set |
| --- | --- | --- | --- |
| First run | 204 MB, rising to 624 MB | 748 MB, rising to 1464 MB | 673 MB, rising to 1389 MB |
| After the fix | 190 to 221 MB, no trend | 766 to 989 MB, no trend | 681 to 898 MB, no trend |

Each closed hero leaked 40 to 100 MB. The off-screen control held its `HeroViewport`, and with it VRF's scene,
meshes and decoded clips, after the page had closed. Something outside the page kept the control alive; the
accessibility clients used by the screen automation are a likely holder, but that is not proven. The fix needs no
answer to that question: the control lets go of the viewport when it leaves the window. The hero view lets go of
its model at the same point, and the hero model drops its clips and facts after the page fades out.

## What was built

- **Shell.** A sidebar with Home, Characters, Exports and Settings, the version and the "unofficial, not affiliated
  with Valve" line. Ctrl+1 to 4 change page and Escape goes back to Characters. Every colour, size, radius and fade
  is a token in `Theme/Tokens.axaml`, and the line icons were drawn for the app (`Theme/Icons.axaml`). Fades take
  120 to 180 ms and stop when Windows reduces motion.
- **Home.** The game and its build, compatibility with the tested build, and the data revision. "What changed in
  the last patch" comes from the asset index, refreshed on its own read-only session after the game opens
  (0.5 to 0.8 s on an unchanged build, 159,099 files). It lists files changed per kind, the heroes affected (each
  opens its hero) and released heroes the index could not read. Below that: recent heroes (the last six opened,
  kept in settings), the Blender add-on with Install and Check again, and the last four exports.
- **Characters.** A portrait grid from the game's own card images, cached by checksum. It has instant search and
  virtualised rows; unreleased heroes sit behind a filter that is off by default. Arrow keys move between cards,
  Ctrl+F searches, and Down from the search box goes to the first card.
- **Hero.** On the left, clips with search, groups, multi-select, the presets Essentials, All movement and
  Everything, and per-clip length, fps, offset tag and missing badge. In the centre, the viewport with Reset, Grid,
  Wireframe, Skeleton, Textures and Weapon above it, and a timeline below with play, scrub, frame stepping, speed,
  loop and frame count. On the right: the weapon with its confidence and reason, the bone count, materials and
  file paths with copy buttons, warnings, the export options and the main button. The button reads "Send to
  Blender" when the add-on answers, otherwise "Export files". A note says which folder the export will write or
  replace. Copy report puts the hero's details and errors on the clipboard. Keys: Space, comma and period, and
  Home.
- **Export queue.** A slim bar along the bottom that expands into the queue. It has Cancel, Retry, Open folder, Send
  again and Copy report, and shows each job's real step.
- **Exports.** Packages found in the export folder, read from each `manifest.json`, with Open and Send.
- **Settings.** Game folder (choose or detect), export folder, Blender, what Blender does with another frame rate,
  the image cache size with Clear, log folder, notices and version.
- **First run.** Finds the game, confirms the folder, offers the add-on and lands on Characters.
- Every page has its loading, empty and error states. Failures carry their `FailureKind` and are logged to
  `%LOCALAPPDATA%\DeadlockTools\logs`.

## Findings

- VRF's `Camera.FieldOfView` is horizontal at 4:3. The projection derives the vertical angle from it at every
  aspect: vertical = 2 atan(tan(h/2) x 3/4). Treated as vertical, narrow viewports cut off Haze's feet. Framing now
  fits both height and width and holds through resizes until the user moves the camera.
- One `HeroViewport` per hero visit. Its `Dispose` joins the render thread, so it runs off the interface thread.
  Anything that shows a viewport must drop it when it leaves the window.
- Screen automation can press Avalonia controls through accessibility while the window is in the background.
  Blender's background windows can be neither clicked nor captured fresh.
- Avalonia 12.2.2: `TextBox.Watermark` is obsolete (use `PlaceholderText`). XY focus navigation exists only in part,
  so the grid has its own arrow keys. `TryFindResource` is an extension in `Avalonia.Controls`.

## What is not done or not verified

- **150% and 200% display scaling** were not tested. Doing so changes a Windows setting; I will ask first.
- **Keyboard focus** was not checked on screen in this milestone: keys sent by the screen automation need the
  whole screen, and the owner was using the app at the time. The focus ring style and every shortcut above are in
  place.
- **The condensed serif for hero names** is not bundled. Hero names use Inter SemiBold until an open-licence font
  is chosen and its download approved.
- **Game updates while the app is open** (brief section 7) are not watched. The index is refreshed at start and by
  "Scan again".
- Not clicked in this milestone: Install the add-on from the app (it was installed by the CLI in Milestone 2),
  Clear cache, and Send from the Exports page. Cancel and Retry in the export bar were not run against a real
  failure.
- The pause on first use (up to 0.36 s per page) remains until the app is precompiled.
