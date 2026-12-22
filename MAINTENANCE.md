# Maintaining Deadlock Tools

One page, for the owner. The details are in `docs/developer-guide.md`.

## When Deadlock patches

1. **You get told.** The `Watch Deadlock builds` workflow checks the public game-tracking repository every six hours.
   When a build newer than the one the app was tested against appears, it opens an issue titled
   "Deadlock build N" listing heroes added or removed, hero models and skeletons that moved or changed, and how many
   animation clips changed. It copies no game files. GitHub pauses scheduled workflows after 60 days without a
   commit; if the issues stop coming, re-enable it on the repository's Actions tab.
2. **Update Steam** so the game on this PC is the new build.
3. **Run the doctor:** `deadlock-tools doctor --blender <path to blender.exe>` loads, exports and imports into Blender
   every released hero, in about 3 minutes. Read its report, fix what broke, then update the baseline
   (`--update-baseline`) and the changelog.
4. **Look at the result before releasing**: the report, the contact sheet of every hero in Blender, and the changelog
   entry.

## The three kinds of fix

| What broke | The fix | Needs a new app release? |
| --- | --- | --- |
| A wrong name, weapon part or start clip; a hero to hide | an edit to `data/overrides.json` (raise `revision`) | **No.** Apps download the new file at their next start once it is on GitHub. |
| A file the game loads fails to parse | a newer ValveResourceFormat (VRF), the library that reads the files | Yes |
| Anything else | a code fix in the folder for that file type | Yes |

`deadlock-tools detect` shows the installed build next to the build the app was last tested against.

## What to keep an eye on

- **ValveResourceFormat** releases (github.com/ValveResourceFormat/ValveResourceFormat). Update only when a patch
  needs it or a release fixes something we use, and always both packages together.
- **Blender** releases. After a new version, run the add-on tests (the command is in `docs/developer-guide.md`).
- **Issues from users.** Ask for the text of **Copy a report** (the Help page): versions, options and the latest
  warnings. For more, Settings, Debug, **Detailed log**, then the log file.

## Releasing a new version

1. Raise `Version` in `Directory.Build.props` and add a `## <version>` section to `CHANGELOG.md`. That section is
   the "what's new" text people see in the app before they update.
2. Commit, then create and push the tag `v<version>` (for example `v0.1.1`), only after the doctor is clean.
3. The **Release** workflow builds, runs the tests, packs the installer and the update packages, and uploads them to
   a **draft** release on GitHub. Nobody gets it yet.
4. Open the draft on GitHub, check the notes and files, and press **Publish release**. Installed apps find it the
   next time they start (or when someone presses Check for updates) and update after a restart.

The installer is per user and needs no administrator rights. It installs to `%LOCALAPPDATA%\DeadlockToolsApp`;
settings, logs and the index stay in `%LOCALAPPDATA%\DeadlockTools` and survive updates and uninstalling. The
installer is not code-signed yet, so Windows SmartScreen warns on the first run until a signing option is chosen.

## Two version numbers

- **App version** (`Directory.Build.props`): goes up with each release of the app.
- **Tested game build** (`last_tested_build` in `data/overrides.json`): goes up after each patch day, even when the
  app does not change.

## Never

- Commit or publish game files, textures, models, portraits, renders, exports or Valve's fonts. The baseline holds
  names, counts and checksums only.
- Write inside the Deadlock folder or touch the running game.
- Push or release without looking at the doctor's result first.
