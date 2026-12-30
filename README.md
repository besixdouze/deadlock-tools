# Deadlock Tools

Browse, preview and export the heroes, creatures and props of Valve's Deadlock to Blender, Unreal Engine and Unity:
the real model, its skeleton, every animation the game uses, the weapon and the textures, rigged and aligned. Its maps
go to Blender.

**Website: [deadlock.tools](https://deadlock.tools)**, with the download, Deadlock's status and its patch notes.

**Unofficial, not affiliated with Valve.** Deadlock and everything in it belong to Valve Corporation. Deadlock Tools
reads the copy of the game installed on your own computer, read-only. It ships no game files, textures, models,
fonts or art; the app shows the game's own fonts and hero art by reading them from your install while it runs.

Free and open source. No ads, no accounts, no paid features.

## What it does

- **Characters:** every released hero, read from your game files, with search. Unreleased records sit behind a
  filter.
- **Hero:** a live 3D preview with the skeleton, the clips the hero's animation graphs use (grouped, searchable,
  with presets), the weapon and how sure the match is, materials and file paths.
- **Props:** the other models of the game, about 5,900: neutral camp creatures, Sinner's Sacrifice, troopers,
  Guardians, Walkers and the mid boss, every hero's weapon and held items (Haze's guns, Mina's umbrella), what heroes throw,
  build and summon (Paige's dragon, McGinnis's turret), crates and breakables, pickups, scenery and building pieces, with
  search and pictures drawn from your files. Creatures and weapons come with their skeleton and clips; a crate has none in
  the game and is exported as a still mesh. Only a model's default skin is exported.
- **Maps:** Midtown, the hideout and the practice maps, with their materials, decals and breakable boxes. Pick squares
  on a picture of the map from above to take a part of Midtown, or take a map whole. Maps go to Blender only and bring no
  lighting. Whole Midtown is 40 million triangles: fine in solid view, too much with materials for a PC with 32 GB.
- **Audio:** the voice lines of every hero, the patrons, the shopkeepers and the announcers, about 80,000, with the text
  the game has for them. Listen to a line or a whole conversation, search the words, and export as MP3 or WAV with a list
  of what is said. The sounds of a hero's abilities, weapon and steps are there too. English only.
- **Export:** a glTF 2.0 package plus `manifest.json` per hero. The Blender add-on imports it in one collection,
  with one action per clip. With the add-on running, "Send to Blender" puts the hero straight into the open
  Blender.
- **Unreal Engine:** a plugin for your project takes the same package: "Send to Unreal Engine" makes a skeletal
  mesh, its skeleton, materials, textures and one animation sequence per clip in the Content Browser.
- **Unity:** a package for your project takes it too: "Send to Unity" makes a prefab with its skeleton, skinned
  meshes, avatar and one animation clip per clip, and materials for the project's render pipeline (Built-in,
  Universal or High Definition).
- **After a patch:** the app scans the game archive and shows what changed. `deadlock-tools doctor` checks every
  released hero against the last good results.

There is also a command-line tool, `deadlock-tools`, with the same features (`deadlock-tools help`). It is not in the
installer yet: build it from this repository.

## Download

Get `DeadlockToolsApp-win-Setup.exe` from [the latest release](https://github.com/besixdouze/deadlock-tools/releases/latest).
It is the only file you need: it brings everything, .NET included, and the app updates itself after that. It installs for
your Windows user only, without administrator rights.

The installer is not code-signed yet, so Windows may warn that it does not recognise it: choose "More info", then "Run
anyway". Download it only from this repository. If your antivirus reports it, do not run it: open an issue with the name
it gives and the version you downloaded, and it gets checked.

## Requirements

- Windows 10 or 11, 64-bit, with OpenGL 4.6 for the preview
- Deadlock installed through Steam
- Blender 5.2 or later for the add-on
- Unreal Engine 5.8 for the plugin (the only version it has been tested with)
- Unity 6 for the package (tested with 6000.3 and 6000.7)

## Build

You need the .NET 11 SDK (`global.json` pins the version).

```
dotnet build DeadlockTools.slnx
dotnet test tests/DeadlockTools.Tests
```

The app is `src/DeadlockTools.App/bin/Debug/net11.0-windows/win-x64/deadlock-tools-app.exe` and the CLI
`src/DeadlockTools.Cli/bin/Debug/net11.0-windows/win-x64/deadlock-tools.exe`. Tests that need the game,
Blender, Unreal Engine or Unity skip unless `DEADLOCK_TOOLS_GAME_DIR`, `DEADLOCK_TOOLS_BLENDER`,
`DEADLOCK_TOOLS_UNREAL` or `DEADLOCK_TOOLS_UNITY` is set; see `docs/developer-guide.md`.

The Blender add-on installs from the app (first run, or the Plugins page) or with
`deadlock-tools blender install`. The Unreal Engine plugin installs into a project from the Plugins page or with
`deadlock-tools unreal install <project.uproject>`; it is Python only, so nothing is compiled. The Unity package
installs the same way, or with `deadlock-tools unity install <project folder>`.

## How it is built

- `DeadlockTools.Core`: own types and pure logic.
- `DeadlockTools.Source2`: reads the game through [ValveResourceFormat](https://github.com/ValveResourceFormat/ValveResourceFormat).
- `DeadlockTools.Viewport`: the 3D preview, ValveResourceFormat's renderer.
- `DeadlockTools.App` (Avalonia) and `DeadlockTools.Cli`.
- `blender/deadlock_tools_blender`: the Blender add-on.
- `unreal/DeadlockTools`: the Unreal Engine plugin.
- `unity/tools.deadlock.unity`: the Unity package.

Data corrections that patches need (a moved weapon, a renamed clip) live in `data/overrides.json`, which the app
downloads from this repository, so most patches need no new release. `docs/developer-guide.md` explains where each
kind of fix goes.

## Licence

The app, the CLI and everything outside `blender/` are MIT licensed (`LICENSE`), the Unreal Engine plugin in
`unreal/DeadlockTools` and the Unity package in `unity/tools.deadlock.unity` included. The Blender add-on in `blender/deadlock_tools_blender` is a separate program under
GPL-3.0-or-later, as Blender requires; its licence is in its own folder. Third-party code and assets are listed in `THIRD_PARTY_NOTICES.md`.

## Contributing

Bug reports and fixes are welcome: see `CONTRIBUTING.md`. When something fails in the app, press **Copy report** and
paste the text into the issue.
