# Requirement 10: long-term maintenance and game update compatibility

Written by the project owner, 20 December 2026. This is a major priority and adds to the original brief.
Where the product is called "Parallax" below, read the current product name from `Directory.Build.props`.

Deadlock is actively developed and receives frequent updates. New characters, animations, weapons, assets,
resource changes and engine updates may break existing extraction. The app is maintained regularly, potentially
every week, so it must be designed for long-term maintenance from the beginning. Do not build a fragile app that
only works with the current version of Deadlock.

## A. Dynamic asset discovery

Never hardcode the game's characters, weapons, items, animation names or asset lists. Discover assets dynamically
from the actual game resources. A new hero should be detected without character-specific code.

Implement a dynamic asset index that:

- detects added, modified and removed resources;
- identifies resource types;
- rebuilds only the necessary indexes;
- keeps a local asset database;
- associates models, skeletons, animations, weapons, textures and materials where possible.

Do not assume every relationship can be discovered automatically. Make uncertain relationships inspectable and
allow for future improvements.

## B. Game update detection

When Deadlock updates: detect changes to the install, identify changed VPK archives, detect new or modified
resources, invalidate affected caches, re-index the relevant resources, run the available compatibility checks,
and report potential issues. Use file hashes, timestamps, archive metadata or other reliable mechanisms. Avoid
reprocessing unchanged resources.

## C. Modular resource parsing

Isolate Source 2 parsing from the interface and the export pipeline, with separate modules for: VPK access,
resource parsing, model extraction, skeleton extraction, animation extraction, weapon and attachment relationships,
texture extraction, material conversion, and Blender export. A change in one resource format should need an update
to the matching parser or converter only. Prefer documented library APIs, stay compatible with upstream
ValveResourceFormat, and avoid forks.

## D. Compatibility diagnostics

A dedicated Compatibility or Diagnostics screen showing: game version and build, parser and library version,
resource format compatibility, model, animation and material conversion compatibility, Blender integration
compatibility, last successful scan, last successful export.

Show a useful error instead of failing silently, and distinguish: unsupported resource format, corrupted resource,
missing dependency, broken resource relationship, export conversion failure, Blender import failure.

## E. Regression testing

Test with a legally obtained, controlled set of representative resources whenever the app or parser changes:
static models, skeletal models, skeleton hierarchy, animation discovery, animation export, animation playback in
Blender, weapon attachment, texture conversion, material conversion, batch export, Blender integration. Keep the
tests modular per subsystem, and prefer structural validation to brittle exact file comparisons.

## F. Upstream dependency maintenance

Track ValveResourceFormat releases and changes, review relevant upstream commits, pin tested versions, test updates
before integrating them, never update blindly in production, document any custom patches, and keep upstream
integration straightforward.

## G. Application auto-updater

Check for new releases, show the current and latest versions and the release notes, download securely, verify the
package, apply safely, keep user settings, and support rollback or recovery when an update fails. Never overwrite
exports or touch the Deadlock install. Use a mechanism such as GitHub Releases, with the update source configurable.

## H. Maintainability and debugging

Structured logging, detailed diagnostic reports, clear exception handling, a developer mode, debug logging controls,
export failure reports, reproducible test cases, clear module boundaries, documentation on adding new resource
types, and a developer guide for investigating and fixing breakage after a Deadlock update.

## I. Future-proofing

The first release supports Blender only, but the export should go through a destination-independent intermediate
representation, so that Unreal Engine support can be added later without rewriting the Source 2 extraction. Do not
implement Unreal support now.

## J. Maintenance philosophy

Weekly maintenance should mean: update dependencies, read compatibility reports, fix isolated resource handlers,
run regression tests. Adding a hero must not need a rewrite. Prefer this architecture over prototype shortcuts.

## Two version numbers

- App version: the software release, e.g. 1.2.0.
- Deadlock compatibility version: the game build the release was tested against.

So the app can say: "1.2.0 supports Deadlock build X; build Y is being investigated."
