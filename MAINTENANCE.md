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
3. The **Release** workflow builds, runs the tests, packs the installer and the update packages (signed, once there is
   a certificate), scans them with Microsoft Defender, and uploads them to a **draft** release on GitHub. Nobody gets it
   yet. If the scan reports something, it stops before the upload: see below.
4. Download the draft's installer and scan it on this PC too, where Defender also asks Microsoft's cloud, which GitHub's
   machines do not: `tools/release/scan.ps1 -Path "$HOME\Downloads\DeadlockToolsApp-win-Setup.exe"`.
5. Check the notes and files of the draft, and press **Publish release**. Installed apps find it the next time they
   start (or when someone presses Check for updates) and update after a restart.

To try all of this without a release, open Actions, **Release**, **Run workflow**: it builds, signs and scans, and
uploads nothing.

The installer is per user and needs no administrator rights. It installs to `%LOCALAPPDATA%\DeadlockToolsApp`;
settings, logs and the index stay in `%LOCALAPPDATA%\DeadlockTools` and survive updates and uninstalling.

## Signing

Releases are not signed yet, so Windows SmartScreen warns on the first run. Signing is built in and optional: without a
certificate everything works as before. With one, Velopack signs the app, its libraries, the launcher, the updater and
the installer, and `pack.ps1` stops when one of them has no valid signature.

To turn it on with **Azure Artifact Signing** (about 10 dollars a month; individuals in the United States and Canada):

1. In Azure, make a pay-as-you-go subscription, an Artifact Signing account, an identity validation (individual, public
   trust, with a government ID) and a certificate profile of the type Public Trust. **The certificate shows your legal
   name, city and state to everyone who opens the file's properties.**
2. In Microsoft Entra, register an application and give it the role **Artifact Signing Certificate Profile Signer** on
   the signing account. Add a federated credential for GitHub Actions: this repository, entity type **Environment**,
   name `release`. There is no password to store.
3. On GitHub, open Settings, Environments, `release` (make it if it is not there) and add six **secrets**:
   `AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID`, `SIGNING_ENDPOINT` (such as
   `https://eus.codesigning.azure.net`), `SIGNING_ACCOUNT` and `SIGNING_PROFILE`. Never put them in a file here.
4. Run the workflow by hand once. The Pack and sign step lists what it signed and by whom.

Another certificate, in the Windows store or on a hardware key, works on this PC with `pack.ps1 -SignParams`. To stop
signing, delete the secret `AZURE_CLIENT_ID`.

A signature does not promise that Defender or SmartScreen stay quiet. It tells people who made the file, and lets trust
build up from one release to the next, so keep using the same identity.

## When Microsoft Defender reports the app

Defender guesses with machine learning (names that end in `!ml`), and unsigned installers and launchers that few people
have are often guessed wrong. It reported 0.1.0 as `Trojan:Win32/Wacatac` because of the launcher, a file of Velopack's
that gets the app's icon and version details. Treat every report as real until this is checked:

1. **See which file it is.** `tools/release/scan.ps1 -Path <file>` names it, also inside the installer or a package. It
   removes nothing. When the scan stopped a release, the files are on that run's page, under Artifacts, for 7 days.
2. **Compare it with its original.** The launcher (`*_ExecutionStub.exe`), the updater (`Squirrel.exe`) and the front of
   the installer must equal `stub.exe`, `update.exe` and `setup_x64.exe` in the `vpk` package from nuget.org, in every
   section but the icon and version details (`.rsrc`) and, in the installer, the few bytes that say where the package
   starts. Compare the hashes with GitHub's too. **Anything else that differs is not a false alarm:** take the release
   down and look for the cause.
3. **Report it** at https://www.microsoft.com/en-us/wdsi/filesubmission as **Software developer** (it asks for a Microsoft
   account): the file that was reported, "Incorrectly detected as malware/malicious", the detection name, the signature
   version, and why it is wrong. The page takes files up to 50 MB, so send the launcher and not the installer; put it
   in a ZIP with the password `infected`, or Defender removes it first.
4. **Wait for the answer**, get the newest signatures, and scan again. Do not publish a release that is reported, and
   do not change, pack or rebuild files only until the scan is quiet.

Never tell people to turn off their antivirus, to add an exclusion or to restore a file. Say what was found, that it was
reported to Microsoft, and which version to get instead.

## Two version numbers

- **App version** (`Directory.Build.props`): goes up with each release of the app.
- **Tested game build** (`last_tested_build` in `data/overrides.json`): goes up after each patch day, even when the
  app does not change.

## Never

- Commit or publish game files, textures, models, portraits, renders, exports or Valve's fonts. The baseline holds
  names, counts and checksums only.
- Write inside the Deadlock folder or touch the running game.
- Push or release without looking at the doctor's result first.
