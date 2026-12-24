# Changelog

Each version's section is the "what's new" text the app shows before updating. Patch days add the Deadlock build,
what changed in the game and how it was fixed.

## 0.1.0

First release, tested against Deadlock build 6916.

- Browse every released hero, with the game's own names, portraits and art read from your install.
- Preview a hero in 3D with any of its animations, the weapon on or off, minimal or studio look.
- Export a hero with the clips you pick as glTF 2.0 plus a manifest, rigged, into a folder or straight into an
  open Blender with the add-on.
- Export options: which clips start ticked, every frame or only the needed ones, and how Blender takes the hero
  (A pose or a clip, bone direction, at the 3D cursor, timeline, frame rate).
- See what the last game patch changed, and a console with the app's log.
- Help (F1) with keys, answers and a report to paste into an issue; a Debug section in Settings.
- Send a hero into an open Unreal Engine project with the plugin: one skeletal mesh, its skeleton, materials,
  textures and an animation sequence per clip. Tested with Unreal Engine 5.8 only.
- Send a hero into an open Unity project with the package: one prefab with its skeleton, meshes, avatar and clips,
  plus materials for the Built-in, Universal or High Definition pipeline. Tested with Unity 6000.3 and 6000.7.
- A Plugins page that installs and shows the Blender add-on, the Unreal Engine plugin and the Unity package.
- The package says which clips repeat (idles, runs), read from the game's animation graphs.
- Exporting a hero again replaces the earlier export whole, also in a folder OneDrive syncs; if another program
  holds the earlier files, they stay as they were and the export says why.
- Updates itself: Settings, or the button at the bottom left.
