# Milestone 0 findings

Measured on 20 December 2026 against Deadlock build **6916** (`ClientVersion=6916`, VersionDate Dec 20 2026),
ValveResourceFormat **21.2.7894**, .NET SDK 11.0.101 and **Blender 5.2.2 LTS** (the spec recipe was tested on
5.3.1; it works unchanged on 5.2.2). Hero: Haze (`hero_haze`, `models/heroes_staging/haze/haze.vmdl`).

Every number below comes from a command that was run; the commands are at the end.

## Result

`deadlock-tools export hero_haze --clips weapon_stand_idle,weapon_run_n,jump_ground --out exports` produces
`exports/Haze_6916`, and `tools/blender/verify_package.py` imports it headless in Blender 5.2.2 and passes every check:

| Check | Result |
| --- | --- |
| One armature | 1 (`haze`, 120 bones) |
| At least one mesh | 3: `haze.body`, `haze.haze_gun_l`, `haze.haze_gun_r` |
| Height 1.2 to 2.5 m | 2.244 m in `weapon_stand_idle` (2.413 m in the bind pose, hair included) |
| Three actions, expected length at 30 fps | idle 0 to 55, run 0 to 16, jump 0 to 25: frames - 1 each, one slot each |
| Every material has a colour texture that loads | 5 of 5 |
| Save and reopen | 3 actions survive |

Pictures: `renders/m0/contact_sheet.png` (local only, not committed). Top row front, bottom row side; columns:
bind pose, `weapon_stand_idle`, `weapon_run_n`, `jump_ground`, each at its middle frame.

## The questions

### Weapon mesh and bone names

- Haze has **no bone named `weapon`**. Her two SMGs are separate meshes inside the hero model,
  `haze_gun_l` and `haze_gun_r` (glTF names `haze.haze_gun_l`, `haze.haze_gun_r`), both using
  `models/heroes_staging/haze_v2/materials/haze_v2_gun.vmat`.
- Each gun is rigidly skinned (one influence per vertex, `BoneWeightCount = 1`, no weight attribute) to:
  `weapon_hand_L` 82.7 %, `magazine_L` 15.2 %, `cocking_handle_L` 2.1 % (mirrored on the right).
  `weapon_hand_L` is a child of `hand_L`.
- Other weapon-like bones that carry no gun weight: `weaponHier_JNT` (under `chestHier_OFFSET`),
  `weaponHier_R_IKTARGET`, `weaponHier_L_IKTARGET`.
- The section 4.4 detection rules find both guns with **High** confidence (100 % of their weight on
  `weapon_*` bones and their children). No override needed.
- **Alignment in `weapon_stand_idle`, frame 27**: nearest gun vertex to the hand bone is **0.0435 m** (left)
  and **0.0433 m** (right); gun centroid to hand bone is 0.155 m. The renders show both guns gripped and aimed.
- **The gun does not lie at the feet in the bind pose for Haze.** Because her weapon bones hang under the hands,
  the bind pose has the guns at her sides (centroid 1.19 m high), and the gun-to-hand distance is the same in
  every pose. The "gun at the feet" behaviour in the spec belongs to models with a root-level `weapon` bone;
  Milestone 1 checks which heroes have that.

### Are the `+non_additive` twins reachable?

**No.** Haze's clip folder holds 288 clip files, 34 of them `+non_additive` twins. Her two graphs
(`hero.vnmgraph+haze.vnmgraph` and `hero_ui.vnmgraph+haze.vnmgraph`) reference **198** clips, none of them a twin;
91 files in the folder are referenced by no graph. So `ComposeAdditiveAnimations = true` is used.

From the VRF 21.2 source (`GltfModelExporter.Anim.cs`, `DecodeRetargetedFrameLocals`): graph clips are always
written through the retargeting path, which composes additive frames over the bind pose regardless of that flag.
The flag only changes legacy sequences, which this app never exports (see "Legacy sequences" below).

Note on the spec's numbers: "Haze has 288 clips, 34 of them twins" is the folder count. The graphs give 198,
of which 31 are additive and 197 load.

### Which body groups are hidden?

**None, for Haze.** Her model declares no mesh groups (`m_meshGroups` is empty and the default mask is all ones), so
all three meshes are visible and exported. Other heroes are surveyed in Milestone 1.

### What do the materials lose?

All five materials use `pbr.vfx` with `F_USE_NPR_LIGHTING = 1`. The glTF keeps base colour, metallic/roughness,
normal and occlusion for every material; there is no emissive texture because Haze's self-illumination masks are
the game's default placeholders.

Lost from the glTF, and handled:

- `g_tTintMaskRimLightMask` (R: tint mask, G: rim light mask, as VRF's own Deadlock shader reads it) and
  `g_tNprTransmissiveColor` (the colour that tints bounce light in shadow, sRGB). Both are written as PNG in
  `extra_textures/` and listed per material in `manifest.json`. `g_tNprOutlineMask` is handled the same way,
  but Haze's outline masks are all the default.
- Every shader parameter survives in each material's `extras.vmat` (name, shader, int, float, vector and
  texture parameters).

Lost and not handled yet:

- The NPR lighting model itself (rim light, stepped shading, shadow tint). That is the later toon-material work.
- `g_tAltColor_Reveal`, `g_tJitterMask` and the other effect textures: only their paths, in `extras.vmat`.
- The head smoke (`hazev2_headsmoke`) becomes an alpha-masked, double-sided material (cutoff 0.599); in the
  game it is an effect, so it looks solid in Blender.
- Not a loss but worth knowing: 9 of the 15 glTF PNGs and all 5 extra textures are **1 x 1**. They are real:
  the game ships them as 4 x 4, 2 KB constant-colour textures (for example the gun's `g_tColor` is a flat dark
  grey, its detail is in the AO map; the normal maps are flat). So for Haze the extra NPR textures are constants;
  heroes with painted rim masks are checked in Milestone 1.

### How long did it take?

| Step | Time |
| --- | --- |
| `clips hero_haze` (graphs plus all 198 clip headers) | 0.5 s |
| Export of three clips | 1.1 s (1.4 s wall clock with process start) |
| Export of all 197 loadable graph clips | 4.3 s |
| Blender import of the three-clip package | 1.85 s |
| Whole verification run (import, checks, 8 renders, save and reopen) | about 10 s |

### How large is it?

- Three clips: 24 files, **5.4 MB** (`haze.bin` 3.5 MB, `haze.gltf` 0.36 MB, the rest textures;
  `extra_textures/` 9 KB).
- All 197 clips: 24 files, 28.9 MB.

## Other things learned

- **Released heroes**: 42 of 68 records, as the spec says. Every released hero has a localized name and a model path.
  Many models live in `models/heroes_wip/`, not `heroes_staging/` (Abrams, Ivy, Lady Geist, Lash, Pocket and more).
- **Missing clip in this build**: Haze's UI graph references `models/heroes_staging/haze/clips/ui_hero_reveal.vnmclip`,
  which is not in the game files. It is reported as a warning and left out.
- **Five aim clips claim 60 s at 1 fps** (`aim_hideout_idle_down`, `aim_hideout_idle_up`, `aim_invis_idle`,
  `aim_invis_idle_down`, `aim_invis_idle_up`): 61 or 62 frames with `m_flDuration = 60`. These are additive aim poses
  and the file says so; the app shows the values as they are.
- **Legacy sequences**: `Model.GetAllAnimations` returns 444 animations for Haze, of which 197 are graph clips and
  247 are legacy sequences on the `.vmdl` skeleton (`primary_run_n`, `stun_medium_forward`, `bindpose`...). The
  exporter's filter is filled with full glTF names (the clip path without its extension), so a legacy sequence
  with the same leaf name can never slip in.
- **Facing**: Haze faces -Y in Blender, which is the glTF convention (+Z forward) after Blender's Y-up to Z-up
  conversion. Root motion in `weapon_run_n` moves her along -Y.
- **Roots**: two parentless bones, `root_motion` and `pelvis`, as the spec expects.
- **Skinning**: the body uses 4 influences per vertex, the guns 1. No mesh needed the 8-weight path, so 8-weight
  skinning is still untested on real data.
- **Action names** arrive in Blender 5.2.2 as the full glTF name (about 50 characters), not truncated. Renaming them
  to `action_name` is Milestone 2 work.
- **Collision**: the exporter writes `haze_physics.gltf`; the app deletes it and says so in `report.md`.
- **Python**: Python 3.15 is installed, and the `bpy` wheel needs 3.13, so the headless checks run in
  Blender's own Python 3.13 (`blender --background --python`). No extra install needed.
- `Material.use_nodes` prints a deprecation warning in Blender 5.2 ("removed in Blender 6.0"); the check script
  still reads it and will need a change for Blender 6.

## Commands that produced these numbers

```
deadlock-tools detect
deadlock-tools heroes
deadlock-tools clips hero_haze
deadlock-tools export hero_haze --clips weapon_stand_idle,weapon_run_n,jump_ground --out exports
"C:\Program Files\Blender Foundation\Blender 5.2\blender.exe" --background --factory-startup --python tools/blender/verify_package.py -- exports/Haze_6916 renders/m0
dotnet test tests/DeadlockTools.Tests                                   (53 passed, 5 skipped without the game)
DEADLOCK_TOOLS_GAME_DIR=<install> dotnet test --filter Category=RequiresGame   (5 passed)
```

The skin-weight, texture-size and twin counts came from throwaway VRF scripts run against the game, not kept in
the repository; the shipped code computes the same weights in `SkinWeightReader`.
