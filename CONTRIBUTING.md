# Contributing

Thanks for helping. Deadlock Tools is maintained by one person, roughly weekly after game patches, so small,
focused changes are the easiest to take.

## Reporting a problem

- **Something failed:** open a bug report. Every error in the app has a **Copy report** button; paste its text. It
  holds the app version, game build, parser version and the asset that failed, and nothing from your files.
- **A hero looks wrong** (missing weapon, wrong clip, broken textures): open a hero problem. Say which hero, what you
  expected and what you saw, and attach a screenshot if you can.
- Never attach game files, exported models, textures or extracted art. Screenshots are fine.

## Ground rules for code

- Read `docs/project-rules.md` (the architecture and game rules) and `docs/developer-guide.md` (how the parts fit and where
  fixes go) first.
- Only `DeadlockTools.Source2` and `DeadlockTools.Viewport` may reference ValveResourceFormat; the architecture
  tests enforce this.
- Never hardcode heroes, clips, weapons or asset lists. A data correction goes in `data/overrides.json` with its
  evidence in `notes`, and raises `revision`.
- Never commit game content: game files, extracted textures, models, renders, fonts or portraits, including in
  tests. Game tests write to temp folders and delete them.
- Do not copy code from GPL-3 porting tools (FortnitePorting, RivalsPorting) into the MIT part of the project.
  Credit anything you reuse in `THIRD_PARTY_NOTICES.md`.
- Build and run the tests before each commit (`dotnet build DeadlockTools.slnx`, `dotnet test
  tests/DeadlockTools.Tests`). If you have the game, also run the `RequiresGame` tests.
- Keep commits small with clear messages. Pin package versions exactly in `Directory.Packages.props`.

## Licence of contributions

Contributions outside `blender/` are accepted under the MIT licence. Contributions to the Blender add-on
(`blender/deadlock_tools_blender`) are accepted under GPL-3.0-or-later.
