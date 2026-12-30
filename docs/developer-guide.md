# Developer guide

How Deadlock Tools reads the game, what it writes, and where to fix things when a patch breaks them. The rules are
`docs/project-rules.md`, the maintenance requirements `docs/requirements/maintenance.md`.

## Build and test

```
dotnet build DeadlockTools.slnx
dotnet test tests/DeadlockTools.Tests                                   # unit + architecture; game tests skip
$env:DEADLOCK_TOOLS_GAME_DIR="C:\Program Files (x86)\Steam\steamapps\common\Deadlock"
dotnet test tests/DeadlockTools.Tests --filter Category=RequiresGame    # needs the game, about 10 s
$env:DEADLOCK_TOOLS_BLENDER="C:\Program Files\Blender Foundation\Blender 5.2\blender.exe"
dotnet test tests/DeadlockTools.Tests --filter Category=RequiresBlender # add-on tests in Blender, about 12 s
$env:DEADLOCK_TOOLS_UNREAL="C:\Program Files\Epic Games\UE_5.8\Engine\Binaries\Win64\UnrealEditor-Cmd.exe"
dotnet test tests/DeadlockTools.Tests --filter Category=RequiresUnreal  # plugin tests in Unreal, needs the game too
$env:DEADLOCK_TOOLS_UNITY="C:\Program Files\Unity\Hub\Editor\6000.7.1f1\Editor\Unity.exe"
dotnet test tests/DeadlockTools.Tests --filter Category=RequiresUnity   # package tests in Unity, needs the game too, about 1 min
```

The add-on tests alone: `blender --background --factory-startup --python-exit-code 1 --python
blender/tests/run_tests.py` (add `-- -k <name>` for some; set `DEADLOCK_TOOLS_TEST_PACKAGE` to an export folder to
also import, save and reopen a real hero). They are unittest cases run by Blender's own Python, because the `bpy`
wheel needs Python 3.13.

The CLI lands in `src/DeadlockTools.Cli/bin/Debug/net11.0-windows/win-x64/deadlock-tools.exe`; `deadlock-tools help`
lists every command. The app is `src/DeadlockTools.App/bin/Debug/net11.0-windows/win-x64/deadlock-tools-app.exe`
(`--viewport native` for the native child window instead of the off-screen copy). Tests never commit or keep game content: game tests write to temp folders and delete them.

## How a hero gets from the VPK to Blender

1. `GameSession` (`Source2/Vpk`) opens `pak01_dir.vpk` read-only. Every load goes through `LoadCompiled`, which turns
   any exception into an `AssetFailureException` with a `FailureKind`.
2. `HeroCatalog` (`Source2/Heroes`) reads `scripts/heroes.vdata` and the localized names, then for one hero the model,
   skeleton, graph clips (`Animations/ClipReader`), skin weights per material section (`Weapons/SkinWeightReader`)
   and materials. It returns `HeroDetail`, a Core type: nothing outside Source2 sees VRF.
3. `WeaponDetector` (Core, pure) scores every material section by the share of its skin weight on weapon bones.
   Weapon bones are bones whose name has a weapon/gun token, plus the chain the model's `muzzle_*` attachments sit
   on, climbed up to the limb. 50% or more is High; a name hint on the mesh or the section's own material is Medium.
   `weapon_meshes` in overrides.json replaces the result; `[]` means "has no weapon mesh". `deadlock-tools hero <id>`
   prints every score and its reason.
   `HeldItems` (Core, pure) finds what a hero carries besides the weapon, such as Abrams's book: the game leaves it at
   the feet in the bind pose, so its material sections climb much further than the body from there to the first frame of
   the start clip (`Skeletons/PoseReader`). `held_items` in overrides.json replaces the result; `[]` means nothing.
4. `GltfPackageExporter` (`Source2/Export`) runs VRF's `GltfModelExporter` with the full clip names as the filter,
   removes the physics glTF, turns the tangents' sign (`GltfTangents`), works out colours as the game's shader does:
   surfaces and the colours painted on the mesh (`GltfColors`), textures that repeat (`GltfRepeats`), glow and the
   surface under it (`GltfGlow`) and see-through parts (`GltfSeeThrough`). Each starts from the one before. VRF writes the textures as they are. It renames
   animation names the glTF importer would cut (below), writes extra textures, the manifest and `report.md` into a
   `.partial` folder, then moves it into place. A failed or cancelled export leaves no folder that looks finished.
5. The Blender add-on (`blender/deadlock_tools_blender`, below) imports the package: File > Import, or the app's
   `send`. `doctor --blender` imports through it too.

### Props

Every model that is not a hero's own is a prop. `PropCatalog` (`Source2/Props`) lists the archive's `.vmdl_c` files and
names the ones the game's own data knows: `npc_units.vdata`, `misc.vdata` and the localized names. `PropRules` (Core,
pure) sorts them into kinds and tidies the file names of the rest; nothing is a fixed list. `PropCatalog.Load` returns
the same `HeroDetail` a hero does (`AssetReader` reads both), so the preview and the export are shared.
`HeroSummary.Kind` and the manifest's `kind` tell them apart: a prop has no weapon, may have no clips and may have no
skeleton. `PackageValidator` still insists on a skeleton for heroes.

- **Whose ability it is.** The game has no list of which hero a turret or a dragon belongs to, but names the files after
  the hero: by ID (`bookworm`), by the hero's model (`mcginnis`) or by the name players see (`calico`). `HeroOwners`
  (Core, pure) reads those three from the hero list. Outside the hero folders an ID alone does not count: `ghost_pigeon`
  is not Lady Geist's, whose ID is `hero_ghost`. A file named after the hero alone is an earlier model, "(other model)".
- **Weapons and held items.** Few are models of their own; most are parts of a hero's. `HeroThings` (Core, pure) sorts what
  `WeaponDetector` and the held items found into things: the weapon, then one for each mesh or shared material, plus
  visible parts the game names after a weapon although no weapon bone moves them (Yamato's sheath, Grey Talon's quiver).
  Names come from the mesh and material names without the hero's own words. Of the choices of one body group only the one
  the hero shows counts, unless the thing is hidden as a whole (Bebop's gun, Harrow's flask).
- **They are props with a `#` in the ID** (`heroes_wip/vampirebat/vampirebat#umbrella`, `PropSummary.CutOut`). Finding them takes
  reading every hero, so the asset index keeps them (column `things`) and `PropCatalog.UseIndex` lists them; the app does
  that again after its scan. An ID also works without the index. Raise `HeroThings.Rules` when the rules change: heroes
  indexed by older rules are then read again.
- **Cutting one out.** ValveResourceFormat exports whole meshes, but Mina's gun is two materials of her body. So
  `Source2/Export/GltfCut` takes the written glTF and keeps only the thing's triangles, their corners, the bones that
  move them with their parents, and the materials and pictures in use. Nothing is moved or changed: every corner is where the
  hero has it, in every clip. The preview hides the other parts and frames the rest with `PartBounds`.
- **What stays out.** Heroes themselves, the pieces a model breaks into, pieces of the menus, and effect meshes no hero is
  named in: swirls, tubes and dust that only make sense inside their particle effect (`PropRules.Unlisted`).
- **Pictures.** The game has none, so `HeroViewport.TakePictureAsync` draws each card once and `PropPictures` (App)
  keeps it in the image cache as WebP under the model's checksum (31 MB for all 5,758). `PrepareAsync` draws the missing
  ones in list order as soon as the game is open, one at a time on a thread of low priority, and rests between them; it
  stops while an export runs, a 3D preview is open, a map is drawn or Deadlock runs. All took 18 minutes on a PC
  that was busy for most of it; the last 3,000 took three. Raise `PropPictures.Look` when the pictures themselves change.
- **What a picture costs.** Mostly shaders: a new variant takes 1 to 5 s to compile the first time on a PC, then the
  graphics driver keeps it. After that about 55 ms with textures cut to 512 px, which look the same at this size. A
  renderer holds on to every model it drew, so it is replaced after 600 and closed when idle.
- **Flat pieces have one side.** End caps and ceilings turn it away from the camera, so an empty picture is tried from
  three more angles. 14 models draw nothing at all: shapes of effects. An empty file in the cache stands for them.
- **The list reuses its cards.** `Views/CardList` keeps the rows that scroll out and gives them the next row's cards.
  Building new ones cost pauses of 400 ms while scrolling, most of it garbage collection.
- **A clip can move a model out of its box** (creatures that fly, containers on the zipline): the camera frames the
  posed box, then the pixels drawn.
- **Virtualised lists need their panel passed on.** An `ItemsControl` with its own template must write
  `<ItemsPresenter ItemsPanel="{TemplateBinding ItemsPanel}" />`; without it a plain stack panel builds every card.
- **Unreal Engine** makes a static mesh (`SM_<Prop>`) and Unity a plain prefab when the glTF has no skin.

### Maps

A map is a VPK of its own in `game/citadel/maps`, with its geometry and its own materials; pak01 holds the rest.
`Source2/Maps` reads it: `MapCatalog` (list, minimap), `MapReader` (placed objects of the world, its entities and the
skybox), `MapMaterials` (what each shader's textures mean), `MapTextures` (bakes a layer to glTF's pictures),
`MapGeometry` (vertices, split by layer), `MapPackageExporter` (joins everything by square and material, writes the
package), `MapTopView` (the picture from above). `Core/Maps` holds the grid, the names and the canvas.

- **Why not VRF's own map export.** It keeps the whole map in memory (13.7 GB for Midtown) and takes only the first
  layer of a blended material. This writer streams the `.bin` files as it goes.
- **Axes.** glTF is (game y, game z, game x) x 0.0254, as for heroes; in Blender that is (game y, -game x, game z). The
  minimap has game x to the east and y to the north, which a render from above confirmed wall by wall.
- **Squares.** The grid is 1792 units (46 m), so Midtown's minimap is exactly 12 x 12. A part takes every object that
  reaches into a picked square, whole, and is named "<Map> part". The skyline and clouds come with the whole map only.
- **The minimap** is the texture of `materials/minimap/<id>.vmat`; two `citadel_minimap_boundary` entities say what ground
  it covers. The hideout has neither. The picture is black with see-through buildings: the app uses it as a mask.
- **The map from above.** The game has no detailed picture of a map, only that plan. `MapTopView` draws one from the
  same geometry, baked colours and tints the export uses, on `Core/Maps/TopDownCanvas`: no graphics card, highest surface
  wins, decals after that, then sun, shadows and sky from the height map. It leaves out the skyline, sheets of plain
  black (they keep light out of buildings) and what is more see-through than 0.4. `MapViews` (App) keeps the result per
  game build; the minimap shows meanwhile. Midtown: 20 s on half of 12 threads, up to 3 GB, given back afterwards.
- **What ground it shows.** The minimap's, and every square with at least 0.5 % of the map's triangles, as a square block.
  `deadlock-tools maps <map> --picture <file>` writes the same picture.
- **What is not exported**, and `report.md` says so: lighting, stains that the world shader lays over surfaces, smoke and
  glows, creatures. A triangle shows the layer that covers most of it. Windows are one flat picture.
- **In Blender** the add-on reads maps itself (`map_import.py`, numpy): 3 s for the hideout, 45 s with Blender's importer.
  It refuses any layout but the one this app writes. A 1024 px picture costs Blender about 9 MB.
- **Unreal Engine and Unity** refuse a map with a message.

### Audio

`SoundCatalog` (`Source2/Audio`) lists who has sounds and which: voice lines in `sounds/vo/<hero>`, and the sounds of
abilities, weapons and steps in folders named after the hero (`HeroOwners` tells whose). `SoundRules` (Core, pure) reads
the file names: who speaks, about whom, when, which group, which conversation. No line or hero is listed in the code.
`SoundReader` gives a sound's length, its file and its samples; `SoundExporter` writes files and the list of texts.

- **What is said** comes from the game's subtitles, `citadel_generated_vo_english.txt`. About 2,000 of 80,000 spoken lines
  have none, mostly breaths and shouts: those show a name made from the file's, and `SoundLine.Text` stays null.
- **Conversations** are lines whose names share a key (`..._convo01_02`); the number after it is the order. A page shows
  what the others say in them; the list of an export has those lines only when they were exported.
- **Format.** Every sound of build 6965 is MP3 at 44.1 kHz inside its `.vsnd_c`. An MP3 export copies those bytes; WAV and
  the player decode them with NLayer. Four effect files are empty in the game: length 0, "empty".
- **What stays out:** ambience, music, items and physics, which belong to nobody.
- **Cost.** 57 speakers with 91,376 sounds are listed in about 2 s, on the first visit to the page only. Lengths need each
  file's header, so they are read afterwards in blocks, from the top of the list.

### Clips the game names but does not have

Graphs reference clips whose files Valve has not shipped (`ui_hero_reveal` in 31 heroes; searched in build 6956 in every
archive and model). `ClipInfo.Shipped` is false for them: the app says "not in the game" instead of an error, and they
cannot be exported. A file that exists but fails to load stays an error.

### Rules that bite

- **Blender's glTF importer keeps 63 bytes of an animation name** and numbers clashes (Blender itself keeps 255).
  Clip paths are often longer. `ClipNames.FitForBlender` drops leading folders
  until a name fits, and cuts and hashes one that still does not fit or would clash. Use `manifest.clips[].gltf_name`
  to find an action; never rebuild it from the path. `PackageValidator` fails an animation name over 63 bytes.
- **Graph clips only.** `GetAllAnimations` also returns legacy sequences with the same leaf names, so the filter uses
  full names.
- **Clips may drive part of a rig.** Mo & Krill clips share one skeleton, yet 11 move only Krill.
- **Bind pose is not a clip.** The preview's A pose button shows it. Some weapons and held items lie at the feet in it; the start clip
  (`StartClip.Choose`) is never the bind pose. Blender opens on the bind pose (manifest `start_pose: rest`) and hides
  the weapon and `held_items` there unless the export asked otherwise (`rest_pose_weapon`); the app's viewport opens on
  the start clip and hides the same parts in its A pose.
- Booleans in vdata are text "0"/"1"; textures can genuinely be 1 x 1.
- **Never delete a package to replace it.** The export folder is in Documents by default, and OneDrive marks the
  folders it syncs read-only: Windows then deletes the files and refuses the folder, which once left an export
  half removed and blocked the next one. `PackageFolders.Replace` (Core) renames the earlier package aside, moves
  the new one in and only then removes the old one; a package another program holds open stays whole and the
  export says so. Anything else that removes a folder tree uses `FolderTree.Delete`, which clears read-only marks,
  retries while a file is briefly held, and never follows a link out of the folder.

## The Blender add-on

A separate program, GPL-3.0-or-later, packaged as a Blender 5.2 extension (`blender_manifest.toml`). Install it with
`deadlock-tools blender install`, which builds it with `blender --command extension build` and installs it with
`extension install-file --repo user_default --enable`.

| File | Job |
| --- | --- |
| `package.py` | Reads and checks `manifest.json`; pure Python, names every problem. Unknown keys are ignored within schema 1 |
| `importer.py` | One collection per hero; every clip one action named `action_name`, with a fake user; the A pose after import (`show_rest_pose`, hiding the weapon and held items if the package asks) or the start clip playing with its slot; weapon toggle; frame-rate rule |
| `map_import.py` | Reads a map's glTF into numpy arrays; one collection per kind of object, the skyline hidden; removes everything again when a file is bad |
| `listener.py` | HTTP on 127.0.0.1, random port, token in `%LOCALAPPDATA%\DeadlockTools\blender.json`; never touches bpy |
| `jobs.py` | A `bpy.app.timers` callback takes queued requests and imports them on the main thread |
| `properties.py`, `operators.py`, `ui.py` | Data saved in the .blend, the operators, the sidebar panel (View3D > Sidebar > Deadlock Tools) |
| `branding.py` | Names shared with the app; `AddonContractTests` checks them against `Directory.Build.props` |

How the import maps clips: the glTF importer puts each animation on an NLA track named after it, on every object it
moves. The add-on reads the armature's tracks (track name = `gltf_name`), keeps the action and its slot identifier,
then removes the tracks. A second copy of a hero gets `.001` names from Blender and still maps correctly. Never
match actions by name.

Rules:

- **Slots.** Blender 5 actions have slots; assigning an action without its slot moves nothing. `importer.play` sets
  both.
- **Frame rate.** The glTF importer turns seconds into frames at the scene's rate (`fps * fps_base`), so the rate is
  set before import. An empty scene takes the clips' rate. A scene that already has animation at another rate is
  asked first: keep (clips converted, timing right) or switch. Game clip rates are frames over a rounded duration
  (30.0005); within 0.05 of a whole number they count as it.
- **Weapon sections** inside a body mesh are hidden by an inverted Mask modifier on a vertex group of their faces;
  whole weapon meshes by `hide_viewport` and `hide_render`. Showing the weapon never reveals a mesh hidden by default.
- **Listener security.** Loopback only; the token on every request (compared in constant time); requests with an
  `Origin` header (web pages) or another `Host` (DNS rebinding) are refused; only an absolute path to a valid
  `manifest.json` is accepted; bodies need `Content-Length` and stay under 16 KB; at most 4 queued imports. A
  refusal closes the connection. The connection file is removed when the listener stops, only if it is still ours.
- **Background Blender runs no timers.** Tests and `serve_once.py` call `jobs.process_one` themselves. The listener
  never starts in background runs, so tests and doctor never replace the app's connection file.

The app side is `Core/Blender/BlenderLink` (connection file, status, import, job polling) and the CLI's `send`,
`export --send`, `blender status` and `blender install`. The contract: `manifest.json` (schema 1) and listener
protocol 1 (`listener.py` docstring). `blender/tests/fixtures/app_manifest.json` must equal the app's sample
manifest; regenerate it with `DEADLOCK_TOOLS_UPDATE_FIXTURES=1` after a deliberate change.

## The Unreal Engine plugin

`unreal/DeadlockTools` is a project plugin made of Python and a descriptor: no C++ module, so nothing is compiled and
it works in a Blueprint-only project. It is MIT like the app, because Unreal Engine's licence does not allow GPL
code in a plugin; `listener.py` and `package.py` are the add-on's files, re-used by their author under MIT.
`deadlock-tools unreal install <project.uproject>` (or the Plugins page) copies the folder into
`<project>\Plugins\DeadlockTools` and leaves the `.uproject` alone: `EnabledByDefault` turns it on, and the plugins
it lists (Python, Interchange) with it.

| File | Job |
| --- | --- |
| `Content/Python/init_unreal.py` | Run by Unreal at start-up: starts the listener, except in a commandlet |
| `package.py` | The same manifest reader as the add-on; `TheTwoManifestReadersStayInStep` keeps the two equal below their headers |
| `names.py` | Pure: asset names (`SK_<Hero>`, `SKEL_<Hero>`, `A_<Hero>_<clip>`, unique without case), the sample rate, the content folder check |
| `importer.py` | One Interchange import of the package's glTF: forced skeletal, meshes combined by skeleton, the game's normals and tangents kept, no physics asset, a fixed sample rate; a Python pipeline names the assets and puts the clips under `Animations` |
| `listener.py` | The add-on's listener with the plugin's words: 127.0.0.1, random port, token in `%LOCALAPPDATA%\DeadlockTools\unreal.json`; never touches `unreal` |
| `jobs.py` | A Slate tick callback takes queued requests and imports them on the game thread |
| `branding.py` | Names shared with the app; `UnrealContractTests` checks them |

Rules:

- **One import, all assets.** A hero lands in `/Game/DeadlockTools/<Hero>` (the request's `destination` changes the
  parent). Sending it again imports over the same assets, so references in the project keep working. Interchange
  does not list materials it kept in its result: count assets from the folder.
- **Names.** Interchange would name each animation sequence after the whole glTF animation path. The naming
  pipeline (a Python `InterchangePythonPipelineBase`) renames the factory nodes; Interchange copies pipeline objects,
  so the plan reaches it through a module-level table keyed by the source file.
- **Frame rate.** Unreal imports every clip of a file at one rate, and heroes mix rates (Mo & Krill has 51 clips
  at 24 and 50 at 30). `names.sample_rate` picks the whole rate that keeps the most: one point for each clip at
  that rate (its key count equals the manifest's `frames`), half for each slower clip (same motion, keys between
  its own), none for a faster clip (it loses keys), the higher rate on a tie. That is 30 for the six heroes
  tried (Haze, Mo & Krill, Ivy, Lash, Infernus, McGinnis). The import's answer warns with the number of clips
  sampled below their own rate. A one-frame pose becomes two keys; the few clips stored at about one frame a
  second become one key per sampled frame. Keeping each clip's own rate would need one import per rate, which is
  not built.
- **Units.** Interchange converts metres to centimetres and the axes; nothing is scaled by hand.
- **Commandlets.** `init_unreal.py` runs in them too, so the listener checks the command line for `-run=`. Tests
  and `serve_once.py` call `jobs.process_one` themselves. Never ask `LevelEditorSubsystem` whether a game is
  playing in a commandlet: the engine crashes; `UnrealEditorSubsystem.get_game_world()` is safe.
- **`-script=` takes forward slashes.** Unreal reads a backslash there as an escape.

The plugin's tests are unittest cases in `unreal/tests`: `python unreal/tests/run_tests.py` runs the pure ones
anywhere, and inside Unreal (`UnrealEditor-Cmd.exe <project> -run=pythonscript -script=<repo>/unreal/tests/run_tests.py
-unattended -nullrhi`, with `DEADLOCK_TOOLS_TEST_PACKAGE` set to an export's `manifest.json`) they also import a real
hero twice over real HTTP. `UnrealPluginTests` does that on a temp project and then sends a package from
`UnrealLink` to `serve_once.py`. Unreal's cache server (`zenserver.exe`) outlives the editor by a few seconds and
locks the cache folder, so the tests wait before deleting it.

Those tests run in a commandlet, where the listener is started by hand. The listener a user gets was checked in a
real editor without a window (`UnrealEditor.exe <project> -RenderOffscreen -unattended -nosplash`): it is up about
30 s after the start, `unreal status`, `send --to unreal` and the app's Send to Unreal Engine all reached it, and
after a normal exit `unreal.json` was gone. Such an editor ignores a close request from outside; a script ends it
with `unreal.SystemLibrary.quit_editor()`. When an editor is killed instead, the file stays and `unreal status`
says its process is no longer running.

The app side is `Core/Unreal/UnrealLink` and `UnrealPluginInstaller`, the app's `UnrealService`, and the CLI's
`send --to unreal`, `export --send --to unreal`, `unreal status` and `unreal install`. Only Unreal Engine 5.8 has
been tested (`UnrealPluginInstaller.TestedEngine`).

## The Unity package

`unity/tools.deadlock.unity` is an editor-only package (MIT) without dependencies: Unity ships no glTF importer, so
it reads the package's glTF itself. `deadlock-tools unity install <project folder>` (or the Plugins page) copies it into
`<project>\Packages\tools.deadlock.unity`, where Unity loads it by itself; the project's `manifest.json` is not edited.

| File | Job |
| --- | --- |
| `Editor/Jobs.cs` | Run by Unity when scripts load: starts the listener, except in batch mode and import workers; takes requests on the main thread and survives a script reload |
| `Listener.cs` | The other listeners' protocol: 127.0.0.1, random port, token in `%LOCALAPPDATA%\DeadlockTools\unity.json`; never touches Unity |
| `HeroImport.cs` | One send: textures and materials as files, then the hero file, then the answer with its warnings |
| `HeroFile.cs` | `.deadlockhero`: a binary glTF with the manifest in a block of its own, so Unity keeps one source file per hero |
| `HeroImporter.cs` | The scripted importer: prefab, bones, skinned meshes, Generic avatar, clips and a controller that plays the start clip |
| `HeroMaterials.cs` | Materials for the pipeline in use: Standard, URP Lit or HDRP Lit, with that shader's mask texture |
| `Gltf.cs`, `Json.cs`, `Names.cs`, `PackageManifest.cs`, `Branding.cs` | Pure C#: the app's test project compiles these and `Listener.cs` and `HeroFile.cs` too (`UnityPackageCodeTests`) |

Rules:

- **Ship the `.meta` files.** An imported hero names its importer by the id in `HeroImporter.cs.meta`; a file without
  one gets a new id in every project. After adding a file, open a project with the package in Unity once and copy the
  new `.meta` back (`EveryFileIsMitAndHasItsOwnUnityId`).
- **Handedness.** glTF is right-handed, Unity left-handed: X is mirrored in positions, normals, tangents, bones,
  bind poses and keys, and triangles turn over. Nothing else converts.
- **Sending again updates.** Everything has a fixed id inside the hero file, so references in scenes keep working. A
  material that changed since the last send is kept (its fingerprint is in the importer's `userData`) and the answer
  names it; delete the file to get the game's version again.
- **Limits, said in the answer's warnings:** the Built-in pipeline's Standard shader shows two-sided materials from
  the front only, and in HDRP a part with colours painted on the mesh gets their average, because the Lit shaders ignore
  a mesh's colours. In the other two pipelines such a part gets the particle shader, which is the same surface and
  shows them.
- Raise the version in `[ScriptedImporter(1, ...)]` when a change must re-import heroes already in projects.

`unity/tests/BatchTests.cs` runs inside Unity: `Import` checks clips, skinning, rest pose, materials, avatar, played-back
bone keys and the bump direction against the file; `Listen` serves the app's client. `UnityPackageTests` runs both on a temp
project. The three pipelines and a normal editor window in the background were checked by hand on 6000.7.
The app side is `Core/Unity`, the app's `UnityService` and the CLI's `UnityCommand`. `Core/Editors/EditorClient` is the
client Unreal Engine and Unity share.

## The app

`DeadlockTools.App` is Avalonia 12 with CommunityToolkit.Mvvm and compiled bindings.

- `Services/AppServices` is the composition root: logging (rolling file in `%LOCALAPPDATA%\DeadlockTools\logs`),
  settings (`Core/Settings/AppSettings`, `settings.json`), the image cache, `GameService` (one read-only session for
  browsing, one task at a time on a worker), `BlenderService`, `UnrealService` and `UnityService` (each program's
  connection, checked every 3 s; the last two share `EditorService`), and `ExportQueue` (one export at a time, each on
  its own session, cancellable, with real steps; an `ExportJob` goes to `ExportDestination` Files, Blender, Unreal or
  Unity).
- `ViewModels/` hold the pages; `Views/` the XAML. `MainViewModel` owns navigation; a hero page belongs to
  Characters. `HeroViewModel` creates one `HeroViewport` per visit and disposes it off the interface thread (its
  `Dispose` joins the render thread). Any control that shows a viewport must let go of it when it leaves the
  window, or a hero's VRF scene stays in memory.
- `Theme/Tokens.axaml` holds every colour, size, radius and fade; views use resources only. Icons are drawn in
  `Theme/Icons.axaml` on a 16 x 16 grid. `Theme/Motion` turns fades off when Windows reduces motion.
- Fonts: `Services/GameFonts` reads the game's own `valve*.ttf` from `game/citadel/panorama/fonts` (read-only, into
  memory), adds them as the `fonts:game` collection and swaps the `UiFont`, `BlockFont` and Fluent font resources to
  VALVE Oracle and VALVE Pulp. Before the game is found the bundled open-licence fallback shows. Never commit, bundle
  or copy the game's fonts into the repository or installer.
- Hero art comes from the game at run time and is cached in `%LOCALAPPDATA%\DeadlockTools\cache` (never committed):
  card portraits (`HeroSummary.Portrait`), the hand-lettered name (`NameImage`, a Panorama vector read by
  `PanoramaImages.ReadVector` and parsed by `Core/Images/SvgPaths`) and the background (`BackgroundImage`, from the
  `hero_background_default` stylesheet, `Source2/Heroes/HeroBackgrounds`). `Views/HeroPortrait` falls back to a plain
  card with the name in Pulp; the hero page falls back to the name as text.
- The hero screen's viewport has two looks (`AppSettings.ViewportStyle`): minimal renders with
  `ViewportOptions.Transparent` (no 2D sky, a zero-alpha clear, premultiplied frames shown over the page's art) and
  studio with the renderer's background and grid. `ViewportRenderTests` checks the alpha off-screen.
- The preview draws the full model at every size (`SetOverrideLod(0)`), as it is exported. Left alone, VRF swaps in the
  game's simpler models when a hero is small on screen, and the weapon's parts are not known by name in those.
- The timeline and the toolbar sit at the bottom in both looks and no button moves between them: what does not apply
  is disabled, not hidden.
- Layouts follow the window through container queries in `Theme/Styles.axaml`: `page` (a page's `ScrollViewer`;
  `Views/ColumnsPanel` gets two columns at 720 as `pair` and at 1320 as `wide`, `Views/SettingRow` puts its control
  under the text below 620), `heropage` (side panels to `NarrowPanelWidth` and a tighter toolbar below 1000,
  `WidePanelWidth` from 1600) and `timeline` (the frame slider and number on their own row below 480). The hero grid
  sizes its cards in `CharactersView.axaml.cs`. Pages have no maximum width. Check the hero page at 100%, 150% and 175%
  display scaling after a layout change; 1080p at 175% is the narrowest window the app must fit.
- `Services/SoundPlayer` plays through Windows' own `waveOut`: four buffers of 40 ms, filled on a thread of its own.
  Opening the output takes 50 to 100 ms, so `Play` is called off the interface thread; a jump takes about 10 ms. The Audio
  page pauses when you leave it. Its list is virtualised: rows are view models, headings included.
- The sidebar is a container too (`sidebar`): below 660 its rows move closer, so all eleven pages fit the narrowest window.
- Loop: the clip that plays has its own loop flag in VRF, so `HeroViewport.SetLoop` changes that clip too
  (`ALoopTurnedOffStopsAtTheEndOfTheClip`).
- `ExportOptionsViewModel` and `BlenderPanelViewModel` exist once and are shared by the pages that show them
  (Export options, Plugins, Home, Settings). An option that Blender applies travels in `BlenderImportOptions`; one the
  add-on learned later than 0.1.0 must count in `NeedsNewerAddon`, so the app can say the add-on is too old.
- The hero page's main button sends to the first that listens of Blender, Unreal Engine and Unity, else exports
  files; each other open program gets a second button. The Plugins page's Unreal Engine and Unity cards install into
  the project chosen there (`UnrealProject`, `UnityProject` in the settings), or the one that is open.
- The logo is drawn by `tools/brand/make_logo.py` (needs Pillow): it writes the SVGs beside it and
  `Assets/deadlock-tools.ico`, the icon of the program, its windows and its installer. `Views/LogoMark` shows the same path
  in the sidebar. The small icon sizes leave out the dial's marks. The icon has no background, only a soft dark edge that
  keeps it readable on a light taskbar.
- Home refreshes the asset index after the game opens (`GameService.RefreshIndexAsync`, its own session) and shows
  `IndexStore.LastChangedDiff`.
- `ResponsivenessMonitor` logs `ui: Interface thread stalled N ms` for any pause over 100 ms, and every 30 s the
  worst delay and memory. `DEADLOCK_TOOLS_MEMORY_CHECK=1` also logs memory after each hero closes, after a full
  collection that itself pauses the interface.
- The add-on and `THIRD_PARTY_NOTICES.md` are copied next to the app, so Install the add-on works from the app.
- Updates: `Services/UpdateService` wraps Velopack's `UpdateManager`; `ViewModels/UpdatesViewModel` drives the
  Settings panel, the Home notice and the sidebar button (one command: check, download, or restart, whichever is
  next). The source is the repository's GitHub releases unless `DEADLOCK_TOOLS_UPDATE_SOURCE` names another
  (`Core/Updates/UpdateSource`: a GitHub repository, an https feed, or a local folder). `AppSettings.CheckForUpdates`
  turns the check at start off. Restart refuses while an export runs.
- The Console page shows `Logging/LogBuffer`, a second logger provider that keeps the newest 3000 lines in memory;
  the file logger is unchanged. Settings, Debug, Detailed log lets both take Debug lines and the reader's warnings,
  at once. `AppServices.BuildReport` writes the text for issues; it masks the user folder.
- `Theme/Controls.axaml` holds control themes that replace Fluent's: the scroll bar (one thin shape, no arrows).

## The index

`deadlock-tools index` scans the VPK directory into SQLite (`%LOCALAPPDATA%\DeadlockTools\index.db`; `--db` for
another file). An entry is path, type, CRC32, size and archive, straight from the directory, so a scan reads no file
data (8 s first time, under 1 s after). Each scan stores what was added, removed or modified. The last ten
scans are kept for `changes`, and so is the last scan that found a change, which Home shows as "What changed in the
last patch".

A hero is read again only when it is new, its record or model path changed, or one of its dependencies changed:
model, graphs, clips, materials and textures (`AssetIndex.DependenciesOf`). `index --full` reads every hero again.
The schema version is in `IndexStore`; bump it when the tables change, and the cache rebuilds itself.

## Overrides

`data/overrides.json` (schema `schemas/overrides.schema.json`) holds data corrections only: display name, hidden,
weapon parts, held items, default clip, notes, plus `last_tested_build` and `revision`. `OverridesFile.Validate` rejects
anything that is not data (paths outside the game, `..`, odd hero IDs, oversized files).

At startup `OverridesProvider` reads the bundled copy, the last good copy in the data folder and, if a URL is set
(`DtOverridesUrl` in `Directory.Build.props` or `DEADLOCK_TOOLS_OVERRIDES_URL`), a download over https. The highest
valid revision wins; a rejected download never replaces the last good copy. `--offline` skips the download.
**Raise `revision` on every published change**, or apps that have a copy will keep theirs.

## Doctor

```
deadlock-tools doctor [<hero> ...] [--blender <blender.exe>] [--update-baseline] [--keep | --out <folder>]
```

1. Refreshes the index, so the report can say what changed in the game files.
2. For every released hero (`DoctorRunner`): load, count bones and clips, detect the weapon, check that every texture
   a material names exists, test-export the start clip, and check the package structurally (`PackageValidator`).
3. With `--blender`: one Blender process runs `tools/blender/doctor_check.py` on every package, importing it with the
   add-on (an add-on warning about the package is a failure). It checks one
   armature, bound and weighted meshes, the clip imports and moves the mesh, height, textures load, and measures the
   weapon's distance to the nearest hand. It renders `renders/doctor-<build>/contact_sheet.png`.
4. Compares with `baselines/last-good.json` (`BaselineComparer`) and writes `patch-report.md`.

| Finding | Severity |
| --- | --- |
| Hero fails to load or export, package not rigged, Blender import fails | failure (exit 2) |
| Heroes added or removed, model moved, clip count down more than 10%, newly missing clip, weapon confidence lost, weapon not found, missing texture, unknown shader, game build differs from the tested build | warning (exit 1) |
| Weapon over 30 cm from a hand and not accepted in the baseline (or 10 cm further than accepted), height changed over 10% | warning |
| Model file changed, weapon parts changed, accepted weapon distance | note |

`--update-baseline` accepts the run as the new reference. It refuses a run with failures or one limited to named
heroes. Without `--blender` it keeps the previous Blender measurements. The baseline holds names, paths, counts,
CRCs and two measurements, never game content, so it is committed.

Test packages go to `%TEMP%\DeadlockTools-doctor\<build>` and are deleted unless `--keep` or `--out` is given.
Reports and renders are git-ignored.

## Patch watcher and CI

`.github/workflows/watch-game.yml` runs `tools/watch/game_tracking.py` every six hours. It reads `steam.inf`,
`heroes.vdata` and `pak01_dir.txt` from SteamTracking/GameTracking-Deadlock (public text files the game publishes)
at the newest commit and just before the newest build change. When that build is newer than `last_tested_build`
and no issue titled "Deadlock build N: ..." exists, it opens one: hero records added, removed or changed (old and
new values of the keys `HeroRecordReader` reads), hero models and skeletons added, removed or changed by CRC, and
clip counts. Nothing is written to this repository. `--dry-run` prints the issue locally.

`.github/workflows/build.yml` builds in Release and runs the unit, architecture and watcher tests on every push to
`main` and every pull request. Actions are pinned to commit hashes; update the hash and the version comment together.

## Releases

`.github/workflows/release.yml` runs on a `v*` tag: it checks that the tag matches `Version` in
`Directory.Build.props`, builds, tests, downloads the previous release (so Velopack can make a delta package), runs
`tools/release/pack.ps1`, scans the installer and this version's packages with `tools/release/scan.ps1`, and uploads the
result to a draft GitHub release. Then it takes off the two files nobody needs
(vpk's portable zip and `RELEASES`), so a release has the installer, the update packages and `releases.win.json`, which
the app's updater reads; never delete those. It also puts the line that says which file to download above the notes. `pack.ps1` publishes self-contained for
win-x64, checks the licence, notices, overrides, add-on, Unreal plugin and Unity package are in the folder, and runs `vpk pack`; vpk is a local
tool (`dotnet-tools.json`) at the same version as the `Velopack` package. Keep the two equal. Started by hand, the
workflow is a rehearsal and uploads nothing.

Signing is optional (`MAINTENANCE.md`, Signing): `pack.ps1 -AzureSignFile` or `-SignParams` hands the certificate to vpk,
which signs every program and library that has no trusted signature yet, about 57 files, then the script checks the app,
the launcher, the updater and the installer. To try it with a self-made certificate, add `-TestCertificate`.

`scan.ps1` runs Defender's `MpCmdRun.exe -Scan -ScanType 3 -DisableRemediation`, which ignores exclusions, reads archives
and removes nothing. It leaves earlier versions' packages in `releases/` out. With `-SelfTest` it must first find the
EICAR test file, because GitHub's machines have Defender turned down.

To test an update without GitHub: `pack.ps1` twice (the second with `-Version` one higher), install the first
`releases/DeadlockToolsApp-win-Setup.exe`, set `DEADLOCK_TOOLS_UPDATE_SOURCE` to the `releases` folder and start the
installed app. Uninstall with `%LOCALAPPDATA%\DeadlockToolsApp\Update.exe uninstall`.

## Where a fix goes

| Symptom | Fix |
| --- | --- |
| Wrong name, weapon or start clip; a hero that should be hidden | `data/overrides.json`, raise `revision` |
| `UnsupportedFormat` or `CorruptedResource` on files that load in the game | newer ValveResourceFormat: update `ValveResourceFormat` and `ValveResourceFormat.Renderer` together in `Directory.Packages.props`, check every VRF call against `reference/vrf` at the new tag, fix compile errors in Source2 (and Viewport) only |
| `MissingDependency`, `BrokenRelationship` | read the hero with `deadlock-tools hero <id>` and `clips <id> -v`; usually a moved file, a code fix in the Source2 folder for that format |
| `ExportConversion` | `Source2/Export` or `Source2/Textures` |
| A part is white, too bright or dark in every program, but right in the app's preview | the material's numbers in the glTF's `extras.vmat`, against VRF's `pbr.frag.slang`; the maths is in `Source2/Export/GltfColors.cs`, `GltfRepeats.cs`, `GltfGlow.cs` and `GltfSeeThrough.cs` |
| Hair, skin or metal is white in Unity only | a shader that ignores the mesh's own colours (`COLOR_0`): `HeroMaterials.Make` picks one that shows them |
| An export says the earlier one "is in use by another program", or a `.<Hero>_<build>.old-…` folder stays behind | `Core/Export/PackageFolders.cs` and `Core/FolderTree.cs`; close the program that holds the files (a sync client, a file window, Blender or Unreal Engine) and export again, which also clears the leftover |
| `BlenderImport` | `blender/deadlock_tools_blender/importer.py` (a Blender change), `tools/blender/` (the checks) and the package contract (`schemas/manifest.schema.json`, bump `schema` when breaking) |
| `send` cannot reach Blender | `deadlock-tools blender status`; the add-on panel shows whether it listens |
| `UnrealImport` | `unreal/DeadlockTools/Content/Python/deadlock_tools_unreal/importer.py` (an Interchange change: check the pipeline property names with `dir()` in that engine version), then the tests in `unreal/tests` |
| `send --to unreal` cannot reach Unreal Engine | `deadlock-tools unreal status`; the editor's Output Log has a "Deadlock Tools: listening" line when the plugin started |
| `UnityImport` | `unity/tools.deadlock.unity/Editor` (`HeroImporter.cs`, `HeroMaterials.cs`), then `Category=RequiresUnity` |
| `send --to unity` cannot reach Unity | `deadlock-tools unity status`; Unity's Console has a "Deadlock Tools: listening" line when the package started |
| Viewport blank, wrong or slow | `DeadlockTools.Viewport/HeroViewport.cs`; compare with `--viewport native`; the log's `viewport:` lines |
| The window pauses | the log's `ui:` lines say when and how long; move the work off the interface thread |
| Memory grows per hero | run with `DEADLOCK_TOOLS_MEMORY_CHECK=1` and read `Memory after closing` in the log |
| Plain cards, no hand-lettered name or no background | the log's warnings (`fonts:`, `art`, `background`); `GameTests.EveryReleasedHeroHasAHandLetteredNameAndBackgroundArt` says which file moved; fix in `Source2/Heroes` or `Source2/Textures/PanoramaImages` |
| A prop has the wrong kind or a raw file name | `Core/Props/PropRules.cs` (kinds, tidying) or `Source2/Props/PropCatalog.cs` (the game data that names it) |
| A map's surface has the wrong colour, or none | `Source2/Maps/MapMaterials.cs` (which channel of which texture), compared with the shader in `reference/vrf/Renderer/Shaders` |
| The Maps page shows a plan instead of a picture, or nothing | the log's `maps:` line; `Source2/Maps/MapTopView.cs`; for the plan `MapCatalog.Overview` (the minimap's material or its boundary entities moved) |
| Something hides the map from above, or a colour in it is wrong | `MapTopView` (what is left out), `MapMaterials` (colour, opacity); draw it with `deadlock-tools maps <map> --picture` |
| A voice line is in the wrong group, has a raw name or is missing from its conversation | `Core/Audio/SoundRules.cs`; `deadlock-tools audio <hero> <word>` prints what it makes of a line |
| No line has its text any more | `SoundCatalog.TextFile` moved; `SoundGameTests` says so |
| A sound does not play or export | the log's `audio:` lines; a new format is a case for `Source2/Audio/SoundReader.cs` |
| Props without a picture | the log's `pictures:` lines; Settings, Clear the picture cache draws all again |
| Interface in the fallback font | the log's `fonts:` line; the game's font folder or file names changed |

Patch day as a whole: `MAINTENANCE.md`.

## Versions

Two numbers. The app version is in `Directory.Build.props`. (The add-on has its own version in
`blender_manifest.toml`, the Unreal plugin in `DeadlockTools.uplugin` and the Unity package in `package.json`.) The Deadlock compatibility version is
`last_tested_build` in `data/overrides.json`, and it can move without an app release. `detect` compares it with
the installed build.
