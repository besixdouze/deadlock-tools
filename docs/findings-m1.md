# Milestone 1 findings

Measured on 20 December 2026 against Deadlock build **6916**, ValveResourceFormat **21.2.7894** and Blender **5.2.2
LTS**. Every number comes from a command that was run; the commands are at the end.

## Result

`deadlock-tools doctor --blender <blender.exe>` checks all **42 released heroes** and compares them with
`baselines/last-good.json`. Against the accepted baseline it reports **clean (exit 0)**.

| Check | Result |
| --- | --- |
| Hero loads, bones and clips counted | 42 of 42; 63 to 622 bones; 91 to 318 graph clips, 7,254 in all |
| Weapon found | 39 by detection, all High; 3 confirmed by hand to have no weapon mesh (overrides.json) |
| Every texture the materials name exists | 42 of 42 |
| Test export of the start clip | 42 of 42, 0.3 to 4.9 s each, 5 to 115 MB |
| Package structure (one skin, every mesh skinned, clip has channels, images on disk, manifest matches) | 42 of 42 |
| Blender: one armature, meshes bound and weighted, clip imports and moves, textures load | 42 of 42 |
| Blender: weapon to nearest hand in the start clip | median 7 cm, 39 heroes; only Solomon over 15 cm (0.32 m, his chessboard floats) |
| Height in the start clip | 1.80 m (Rem) to 3.20 m (Rat King), in the units the export writes |

Time: 59 to 64 s for the hero pass and about 70 s more for Blender (one process, about 1.5 s per hero).
Pictures: `renders/doctor-6916/contact_sheet.png`, every hero in its start clip with its name (local only).

Every failure doctor can report names a `FailureKind` and the asset. This run had none; the unit tests feed it
each kind (`BaselineComparerTests`, `PackageValidatorTests`), and an altered baseline produced each checklist
category with its numbers (heroes added, models moved, clip drop over 10%, newly missing clip, unknown shader).

## Checked by hand

Each was exported with **every** graph clip and imported in Blender with `tools/blender/clip_sheet.py`: every clip
arrives as exactly one action, and six sample clips were rendered (`hand/check/clip_sheet.png` in the scratch run).

| Hero | Clips / actions | What was checked |
| --- | --- | --- |
| Haze | 197 / 197 | Two SMG meshes, `haze_gun_l` and `haze_gun_r`, rigid on `weapon_hand_L/R`; 4 cm from the hand. |
| Ivy | 139 / 139 | Model in `models/heroes_wip/ivy/`, every clip from `models/heroes_staging/tengu/tengu_v2/clips/`. The `vines` mesh is hidden by default. |
| Yamato | 153 / 153 | `yamato_weapon_shortsword` in hand (9 cm); long hilt and belt scabbard are separate visible meshes; the both-sheathed body group is hidden. |
| Viscous | 173 / 173 | 170 clips from `models/heroes_staging/kelvin_v2/clip/`, 3 from his own folder. His ball form is a hidden mesh. |
| Grey Talon | 132 / 132 | `archer_bow_model` plus the arrow clip in the bow; quiver meshes are not weapon parts. |
| Mo & Krill | 113 / 113 | One model, two characters: Krill's `body` and Mo's `rider` mesh with `rider_*` bones. The gun is a material section of Mo's mesh (`rider:digger_rider_gun`), 4 cm from `rider_hand_R`. |
| Abrams | 217 / 217 | `gun_model` is the weapon (4 cm from the hand); `models/heroes_wip/abrams/abrams_gun.vmdl` is listed as a related model, not attached. `book_model` is a separate visible mesh. |
| Sinclair | 91 / 91 | The longest clip paths; before the fix below, 44 of them would have merged in Blender. |

In the bind pose several weapons lie at the feet (Abrams, Grey Talon, Ivy): their bones hang under `root_motion`.
Every clip puts them in the hands.

## What the runs found and what changed

- **Blender's glTF importer cuts animation names at 63 bytes** (`find_unused_name` in io_scene_gltf2; Blender
  itself keeps 255) and numbers clashes `.001`, `.002`. 35 heroes have clip paths longer than that, and in 12 of them
  several clips would have arrived as the same cut name with a number, so they could not be matched to their clips
  (Sinclair 44, Seven 40, Holliday 18, Mina 15, Calico 14, Ivy 11, ...). An earlier version of this note said they would
  merge; they do not, they become ambiguous. The package now renames such glTF animations: leading folders are dropped until the name fits; a name that still does not fit or
  would clash is cut and ends in `~` and a hash. `manifest.json` `gltf_name` is the name in the glTF, `path` the full
  clip path. The package check fails any animation name over 63 bytes. Mesh, node, material and image names are
  not cut.
- **Start clip.** "The shortest-named Idle clip" picked `sleep_idle` for Haze and a one-frame `icebeam_idle` for
  Viscous. Now: an Idle clip with more than one frame, preferring the name tokens `weapon` and `stand`. Every released
  hero has `weapon_stand_idle` (Ivy `weapon_idle`, Mina `vampirebat_weapon_stand_idle`). `default_clip` overrides it.
- **Mo & Krill clips drive one character or both.** All 113 clips are on the combined skeleton
  `models/heroes_staging/digger/mo_krill.vnmskel`. 99 move both characters, 11 move only Krill (`item_stand_idle`,
  `wall_attach_*`, `loco_lean_*`, `corner_lean_*`, `rope_climb_down`) while Mo's bones hold one key, and 3 hold a pose
  for both. The game presumably layers Mo's pose from another part of the graph. In Blender those 11 clips show Mo
  standing still beside Krill. This is the game data, not an export error. For Milestone 2: the add-on could say
  which bones a clip moves, so Krill-only clips can be combined with a Mo clip.
- **The missing `ui_hero_reveal.vnmclip`** is referenced by 31 of the 42 heroes' graphs and is not in the game files;
  Seven also lacks `item_crouch_idle.vnmclip`. The baseline records them, so only newly missing clips are reported.
- **Materials only on hidden meshes** no longer warn and no longer get extra textures written.
- **Every hero material uses one shader, `pbr.vfx`.** A new shader after a patch will stand out.
- **No weapon mesh:** Calico (`hero_nano`), Drifter and Infernus. Their muzzle attachments sit on the hands or a
  finger, no section is weighted to weapon bones, and no separate weapon model exists in the pak. Infernus's two
  flasks are hidden body-group meshes without skin weights. Recorded in `data/overrides.json` with the evidence.
- **Weapon distance** is measured from bones named `hand_L/R` (also `rider_hand_R`), excluding helpers that carry
  the weapon (`weapon_hand_R`, `rider_object_hand_R`, `prop_hand_R`). Fingers are not required: Bebop's left hand has
  none.

## The index

| Measure | Result |
| --- | --- |
| First scan | 8.0 s: 159,099 VPK entries, 68 hero records with a model, 42 released |
| Scan with nothing changed | 0.79 s, 0 heroes read |
| Database | 30 MB, `%LOCALAPPDATA%\DeadlockTools\index.db` |
| Fake patch (one of Haze's clip CRCs altered in the database) | 1 file modified, only Haze read again, "1 clip modified" (game test `IndexRereadsOnlyTheHeroAPatchTouches`) |

The VPK directory's CRC32 and size are the checksum, so a scan reads no file data. Four unreleased records point at
models that are not in the game files (Boho, Druid, Graf, Fortuna); the index records them as missing dependencies.

## Overrides

`data/overrides.json` revision 2. No download URL is set yet: it needs the GitHub repository. With
`DEADLOCK_TOOLS_OVERRIDES_URL` or `DtOverridesUrl` set, the app downloads over https (5 s, 256 KB at most),
validates, keeps the highest valid revision, and falls back to the last good copy, then the bundled copy.

## Commands that produced these numbers

```
dotnet test tests/DeadlockTools.Tests                                         # 135 passed, 6 skipped
$env:DEADLOCK_TOOLS_GAME_DIR="D:\Program Files\Steam Library\steamapps\common\Deadlock"
dotnet test tests/DeadlockTools.Tests --filter Category=RequiresGame          # 7 passed
deadlock-tools doctor --offline --blender "C:\Program Files\Blender Foundation\Blender 5.2\blender.exe" --update-baseline
deadlock-tools doctor --offline --blender "C:\Program Files\Blender Foundation\Blender 5.2\blender.exe"   # clean, exit 0
deadlock-tools export hero_haze --out <folder>                                # and the six others plus Sinclair
blender --background --factory-startup --python tools/blender/clip_sheet.py -- <out> <package> ...
deadlock-tools clips krill -v                                                 # skeleton per clip
deadlock-tools index ; deadlock-tools index                                    # first scan, then nothing changed
```
