# Changelog

Each version's section is the "what's new" text the app shows before updating. Patch days add the Deadlock build,
what changed in the game and how it was fixed.

## 0.2.0

- New page, Audio: the voice lines of every hero, and of the patrons, shopkeepers and announcers, with what they say.
  Listen to a line or to a whole conversation, search the words, and export one line, what you searched for or everything
  as MP3 or WAV, with a list of the texts. The sounds of a hero's abilities, weapon and steps are there too.
- A hero's page has a Voice lines button that opens them.
- Props has a new group, Weapons and held items: every hero's gun, bow or sword by itself, and what else they carry, such as
  Mina's umbrella, Abrams's book, Harrow's bag and Grey Talon's quiver. Most of them are part of the hero's own model, so
  the app cuts them out, with their bones, materials and textures. They play and export with the hero's animations.
  Search also finds a weapon by the game's name for it, such as Censure & Penance.
- In a low window the pages in the sidebar move closer together, so Settings stays in view.
- Sliders show how far they are.
- Tested against Deadlock build 6968: all 42 released heroes exported and opened in Blender. That update added 144 effects, a
  texture, a material and a sound, and changed no hero, skeleton or animation, so nothing in the app had to be fixed.

## 0.1.1

- Props has a new group, Abilities and old models: what heroes throw, build and summon, such as Paige's dragon, McGinnis's
  turret and Graves's gravestones, and earlier models of heroes that are still in the game. About 230 models, nearly all under
  their hero's name.
- A model whose parts are all switched off by default, like Rat King's armor, shows them all instead of nothing, in the
  preview and in the export.
- With a hero or prop open, a click on the highlighted Characters or Props in the sidebar goes back to the list.
- The installer and the update files are scanned with Microsoft Defender before a release goes out. It reported 0.1.0 because
  of its launcher, a standard file of the installer tool, which was checked against its original and is unchanged.

## 0.1.0

First version, tested against Deadlock build 6965: all 42 released heroes with every animation, 7,254 clips, exported and
opened in Blender one by one.

- Browse every released hero, with the game's own names, portraits and art read from your install.
- Preview a hero in 3D, in full detail at every size, with any of its animations, the weapon on or off, minimal or
  studio look, or in its A pose without an animation.
- In the A pose the game leaves weapons and other held items, such as Abrams's book or Harrow's bag, at the feet. They are
  hidden there, in the preview and in Blender, until an animation plays. One setting shows them.
- Export a hero with the clips you pick as glTF 2.0 plus a manifest, rigged, into a folder or straight into an
  open Blender with the add-on.
- Props: about 5,700 other models of the game, such as camp creatures, troopers, crates, pickups, scenery and building
  pieces, with search, a 3D preview and export. Their images are drawn from the models once, ahead of time while the
  app has nothing else to do. They take about 35 MB, and Settings has a switch for it.
- Maps: Midtown, the hideout and the practice maps, with materials, decals and breakable boxes, into Blender. Every map
  is shown in colour from above, drawn from the map itself: up to half a minute the first time, at once after that.
  Pick squares on it to take a part.
- Export options: which clips start ticked, every frame or only the needed ones, and how Blender takes the hero
  (A pose or a clip, bone direction, at the 3D cursor, timeline, frame rate).
- Animations that the game names but does not have are marked as such.
- Colours as the game shows them: its own contrast, saturation, brightness and tint, and the colours painted on hair,
  skin and metal. Glowing parts are lit from the surface's own colour. In Blender, Solid view with texture colours shows
  every hero's surface.
- Glass and lenses are see-through: Paige's glasses, Dynamo's helmet, and Viscous with his skeleton inside.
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
