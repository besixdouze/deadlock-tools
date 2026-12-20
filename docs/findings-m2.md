# Milestone 2: the Blender add-on

Build 6916, Blender 5.2.2 LTS, VRF 21.2.7894. Acceptance (brief, section 10): one command sends Haze from the
command line into an open Blender; she arrives in her own collection, playing idle, with readable action names that
survive save and reopen; automated add-on tests pass.

## Result

```
> deadlock-tools export haze --out exports --overwrite --send
...
Imported Haze into collection "Haze": 4 objects, 197 clips, 9.1 s.
Playing "Haze | weapon_stand_idle" (frames 0 to 55 at 30 fps)
```

The export part (left out above) wrote the full package, all clips: 24 files and 28.9 MB, in about 5 s. The command
exits 1, not 0, because the export carries its two known warnings: `ui_hero_reveal.vnmclip` is not in the game files,
and physics is left out.

In the open Blender: collection "Haze" holds the armature and three meshes. The sidebar's Deadlock Tools tab shows
the hero, the build, the listener, a searchable list of 197 clips with Play and Stop, the weapon (high confidence,
both guns) and the export warnings. Play was clicked in the real window and the idle ran at 30 fps.

Save and reopen with the real Haze package (`test_real_package`, background): 197 actions named
`Haze | <clip>`, each with a fake user; the idle stays assigned with its slot. The .blend is 16 MB, and saving and
reopening take 0.5 s.

```
blender --background --factory-startup --python-exit-code 1 --python blender/tests/run_tests.py
ADDON TESTS: 37 run, 0 failed, 0 errors, 1 skipped          (the skip is the real package, unless one is given)
dotnet test tests/DeadlockTools.Tests                       Passed 142, Skipped 9
dotnet test ... --filter Category=RequiresBlender           all pass, including a real send into a background Blender
deadlock-tools doctor --blender ...                          42 released heroes, each imported with the add-on: clean, exit 0
```

## What was built

- **The add-on** `blender/deadlock_tools_blender`, a Blender extension licensed GPL-3.0-or-later. It offers
  File > Import > Deadlock Tools package, which works without the app. Each hero gets its own collection; a second
  import is named `Haze.001` and leaves the first alone. Each clip becomes an action named `action_name`, with a
  fake user and the hero and clip stored on it. The start clip plays with its slot. The weapon can be shown or
  hidden, including weapon sections inside the body mesh, which use a Mask modifier. A failed import removes
  everything it added.
- **Name checks.** The add-on reads which action each glTF animation became from the importer's NLA tracks. A clip
  that did not arrive, an extra animation or a second armature becomes a warning in the panel.
- **Frame rate.** An empty scene takes the clips' rate. A scene that already has animation at another rate is
  asked first (keep or switch): a dialog in the GUI, an answer field over the listener, a `--fps` option on the CLI.
- **Listener.** It listens on 127.0.0.1 only, on a random port, with a random token in
  `%LOCALAPPDATA%\DeadlockTools\blender.json`. Web pages (an `Origin` header) and DNS rebinding (a foreign `Host`)
  are refused. It accepts only an absolute path to a valid `manifest.json`, with bounded bodies and a bounded
  queue. The web thread only queues; a `bpy.app.timers` callback imports on the main thread.
- **App side.** `Core/Blender/BlenderLink` handles the connection file, status, import and job polling. The CLI
  gains `send`, `export --send`, `blender status` and `blender install`. When Blender is closed or was killed,
  `status` says so and names the dead process.
- **Doctor** now imports every hero through the add-on, so a Blender or game change that breaks the add-on shows up
  on patch day.
- **Tests.** In Blender: a synthetic rig with a body, a holster section, a gun on a weapon bone, a cape and four
  actions, one with a 63-byte name. The tests cover import, names, slot assignment, the gun staying on its bone
  through a clip, save and reopen, two imports, frame-rate answers, weapon visibility and undo on failure. Other
  tests cover the manifest checks, the listener's refusals, the HTTP contract and a real send from the C# side.

## Findings

- Blender keeps 255-byte names. The 63-byte cut is the glTF importer's, on animation names only. M1's
  `PackageValidator` and docs said otherwise; they were corrected.
- The importer stashes every animation on an NLA track named after it, per object. That gives an exact
  clip-to-action map even when Blender suffixes action names. Matching by name would break on the second import.
- Blender 5 actions need their slot. Assigning only the action leaves the rig in its rest pose.
- Game clip rates are frames over a rounded duration (30.0005 fps). Taken as is, the first live send set the scene
  to 30.001 fps. Rates within 0.05 of a whole number now count as that number.
- `JsonContent` sends chunked bodies. The listener requires `Content-Length`, answered 411 and closed the socket;
  Windows then reset the connection, so the app saw only "Error while copying content". The app now sends sized
  bodies, and a test checks it.
- Background Blender runs no timers, so the tests drive the job queue themselves. The listener never starts in
  background runs, so tests and doctor never replace the app's connection file.
- Mo & Krill: some clips move only Krill. The add-on imports them as they are. A per-clip "moves only part of the
  rig" note in the panel is a possible addition.

## What is not done or not verified

- The frame-rate dialog was run in tests (operator and answers), not clicked in the GUI.
- Typing into the clip search with screen automation did not reach Blender's text field. The search logic is a
  plain function with its own test; it was not tried by hand.
- The add-on was installed and enabled in the owner's Blender 5.2 by `deadlock-tools blender install`. It
  changes `userpref.blend`; a copy from before is kept outside the repository.
