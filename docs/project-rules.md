# Project rules

The architecture and game rules every change follows. How the parts fit and where fixes go:
`docs/developer-guide.md`. The tests check what they can.

## Architecture rules

- `DeadlockTools.Core`: own types and pure logic (clip grouping, weapon scoring, manifest, overrides, failure kinds).
  No VRF, no Avalonia.
- `DeadlockTools.Source2`: the **only** project that references VRF for parsing and export. Its public API must not
  expose VRF types. VRF is referenced with `PrivateAssets="compile"`, so other projects cannot even compile against it.
- `DeadlockTools.Viewport`: hosts the VRF renderer (Milestone 3). The only other project allowed to reference VRF.
- `DeadlockTools.Cli`, `DeadlockTools.App`: talk to Core interfaces and Source2's public API only.
- `ArchitectureTests` enforces the above; it was checked to fail on a leaked VRF type.
- Source2 is split by job: `Vpk/` (archive access, error classification), `Heroes/`, `Models/`, `Skeletons/`,
  `Animations/`, `Weapons/`, `Materials/`, `Textures/`, `Props/`, `Maps/`, `Audio/`, `Export/`, `Index/`, `Doctor/`. A format change should touch
  one folder. Core holds the pure parts: `Index/` (SQLite store, differ), `Doctor/` (baseline, comparer, report),
  `Export/PackageValidator`, `Compatibility/` (overrides, provider).
- Export goes through `IExportTarget`. The intermediate format is the package itself: glTF 2.0 + `manifest.json`
  (schema in `schemas/manifest.schema.json`, bump `schema` on breaking changes). Blender reads it; another
  destination would read the same package or add a target.
- Failures carry a `FailureKind` (unsupported format, corrupted resource, missing dependency, broken relationship,
  export conversion, Blender import, game not found). Catch at the asset level; never fail silently.
- Never hardcode heroes, clips, weapons or asset lists. Data corrections go in `data/overrides.json`, which also holds
  `last_tested_build` (the Deadlock compatibility version, separate from the app version) and `revision` (raise it on
  every change). Every correction states its evidence in `notes`; never invent assets or data.
- `baselines/last-good.json` is committed (names, counts, CRCs, measurements only). Update it only with
  `doctor --update-baseline` after a run without failures.
- Product name, exe name, data folder and add-on ID live in `Directory.Build.props` (read by `Core/Branding.cs`),
  and for the add-on in `blender/deadlock_tools_blender/branding.py` and `blender_manifest.toml`; a test checks they
  agree. The name is final: "Deadlock Tools", site deadlock.tools.
- The Blender add-on (`blender/deadlock_tools_blender`) is a separate GPL-3.0-or-later program. Only it touches bpy;
  its listener thread never does. `package.py` and `listener.py` stay pure Python.
- The Unreal Engine plugin (`unreal/DeadlockTools`) is MIT: Unreal's licence does not allow GPL code in a plugin, so
  never paste add-on code into it (its `listener.py` and `package.py` are the owner's own files, re-used). Python and
  a descriptor only, no C++ module. `package.py` must equal the add-on's below its header; a test checks.
- The Unity package (`unity/tools.deadlock.unity`) is MIT, editor-only and has no dependencies: C# 9, `#nullable
  disable`, every file with its `.meta`. The files that touch no Unity type are compiled into the app's tests too.
- Package versions are pinned exactly in `Directory.Packages.props`. ValveResourceFormat and
  ValveResourceFormat.Renderer always share one version.

## Game and repository rules

- Open game files read-only. Never write inside the Deadlock folder. Never touch the running game.
- Never commit game files, extracted textures, portraits, models, sounds or renders, including in tests. `exports/`,
  `renders/`, `reference/` and glTF/bin/vpk files are git-ignored.
- `reference/vrf` is VRF cloned at tag 21.2 for reading only (MIT). Do not copy FortnitePorting or RivalsPorting code
  (GPL-3). Credit anything reused in `THIRD_PARTY_NOTICES.md`.
- Before calling a VRF method, confirm it exists in `reference/vrf` at the pinned tag.
