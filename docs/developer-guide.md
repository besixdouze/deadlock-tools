# Developer guide

How Deadlock Tools reads the game, what it writes, and where to fix things when a patch breaks them. The rules are
`docs/project-rules.md`, the maintenance requirements `docs/requirements/maintenance.md`.

## Build and test

```
dotnet build DeadlockTools.slnx
dotnet test tests/DeadlockTools.Tests                                   # unit + architecture; game tests skip
$env:DEADLOCK_TOOLS_GAME_DIR="D:\Program Files\Steam Library\steamapps\common\Deadlock"
dotnet test tests/DeadlockTools.Tests --filter Category=RequiresGame    # needs the game, about 10 s
```

The CLI lands in `src/DeadlockTools.Cli/bin/Debug/net11.0-windows/win-x64/deadlock-tools.exe`; `deadlock-tools help`
lists every command. Tests never commit or keep game content: game tests write to temp folders and delete them.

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
4. `GltfPackageExporter` (`Source2/Export`) runs VRF's `GltfModelExporter` with the full clip names as the filter,
   removes the physics glTF, renames animation names the glTF importer would cut (below), writes extra textures, the manifest
   and `report.md` into a `.partial` folder, then moves it into place. A failed or cancelled export leaves no folder
   that looks finished.
5. `tools/blender/verify_package.py` shows the import recipe the add-on will use; `doctor_check.py` and
   `clip_sheet.py` reuse it.

### Rules that bite

- **Blender's glTF importer keeps 63 bytes of an animation name** and numbers clashes (Blender itself keeps 255).
  Clip paths are often longer. `ClipNames.FitForBlender` drops leading folders
  until a name fits, and cuts and hashes one that still does not fit or would clash. Use `manifest.clips[].gltf_name`
  to find an action; never rebuild it from the path. `PackageValidator` fails an animation name over 63 bytes.
- **Graph clips only.** `GetAllAnimations` also returns legacy sequences with the same leaf names, so the filter uses
  full names.
- **Clips may drive part of a rig.** Mo & Krill clips share one skeleton, yet 11 move only Krill.
- **Bind pose is not a clip.** Some weapons lie at the feet in the bind pose; the start clip
  (`StartClip.Choose`) is never the bind pose.
- Booleans in vdata are text "0"/"1"; textures can genuinely be 1 x 1.

## The index

`deadlock-tools index` scans the VPK directory into SQLite (`%LOCALAPPDATA%\DeadlockTools\index.db`; `--db` for
another file). An entry is path, type, CRC32, size and archive, straight from the directory, so a scan reads no file
data (8 s first time, under 1 s after). Each scan stores what was added, removed or modified, and the last ten
scans are kept for `changes` and the future "What changed" page.

A hero is read again only when it is new, its record or model path changed, or one of its dependencies changed:
model, graphs, clips, materials and textures (`AssetIndex.DependenciesOf`). `index --full` reads every hero again.
The schema version is in `IndexStore`; bump it when the tables change, and the cache rebuilds itself.

## Overrides

`data/overrides.json` (schema `schemas/overrides.schema.json`) holds data corrections only: display name, hidden,
weapon parts, default clip, notes, plus `last_tested_build` and `revision`. `OverridesFile.Validate` rejects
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
3. With `--blender`: one Blender process runs `tools/blender/doctor_check.py` on every package. It checks one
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

## Where a fix goes

| Symptom | Fix |
| --- | --- |
| Wrong name, weapon or start clip; a hero that should be hidden | `data/overrides.json`, raise `revision` |
| `UnsupportedFormat` or `CorruptedResource` on files that load in the game | newer ValveResourceFormat: update `ValveResourceFormat` and `ValveResourceFormat.Renderer` together in `Directory.Packages.props`, check every VRF call against `reference/vrf` at the new tag, fix compile errors in Source2 (and Viewport) only |
| `MissingDependency`, `BrokenRelationship` | read the hero with `deadlock-tools hero <id>` and `clips <id> -v`; usually a moved file, a code fix in the Source2 folder for that format |
| `ExportConversion` | `Source2/Export` or `Source2/Textures` |
| `BlenderImport` | `tools/blender/` and the package contract (`schemas/manifest.schema.json`, bump `schema` when breaking) |

Patch day as a whole: `MAINTENANCE.md`.

## Versions

Two numbers. The app version is in `Directory.Build.props`. The Deadlock compatibility version is
`last_tested_build` in `data/overrides.json`, and it can move without an app release. `detect` compares it with
the installed build.
