<#
.SYNOPSIS
Builds one version's installer and update packages.

.DESCRIPTION
Publishes the app self-contained (a clean Windows needs no .NET install), then packs it with Velopack's vpk at the
version pinned in dotnet-tools.json. Writes to releases/ (git-ignored):
  <PackId>-win-Setup.exe   the installer (per user, no administrator rights)
  <PackId>-<v>-full.nupkg  the full package, plus a -delta package when the previous version is in releases/
  releases.win.json        the feed the app's updater reads, with each package's SHA-256
The package id, title and exe name come from Directory.Build.props. Release notes come from -Notes, or from the
"## <version>" section of CHANGELOG.md when there is one.

.EXAMPLE
tools/release/pack.ps1                   # the version in Directory.Build.props
.EXAMPLE
tools/release/pack.ps1 -Version 0.1.1    # another version, for testing an update against a local folder
#>
param(
    [string]$Version,
    [string]$Out = "releases",
    [string]$Notes
)

$ErrorActionPreference = "Stop"
$root = (Resolve-Path (Join-Path $PSScriptRoot "../..")).Path
Push-Location $root
try {
    [xml]$props = Get-Content -Raw Directory.Build.props
    function Get-Prop([string]$name) {
        $node = $props.SelectSingleNode("/Project/PropertyGroup/$name")
        if (-not $node) { throw "Directory.Build.props has no $name" }
        return $node.InnerText.Trim()
    }

    $packId = Get-Prop "DtPackId"
    $title = Get-Prop "DtProductName"
    $exe = "$(Get-Prop 'DtExeName')-app.exe"
    if (-not $Version) { $Version = Get-Prop "Version" }
    if ($packId -ieq (Get-Prop "DtDataFolderName")) {
        throw "DtPackId equals DtDataFolderName: the installer would empty the app's data folder."
    }

    $publish = Join-Path $root "artifacts/publish/$Version"
    if (Test-Path $publish) { Remove-Item -Recurse -Force $publish }
    Write-Host "Publishing $title $Version to $publish"
    dotnet publish src/DeadlockTools.App -c Release -r win-x64 --self-contained true "-p:Version=$Version" -o $publish
    if ($LASTEXITCODE) { throw "dotnet publish failed" }
    foreach ($needed in @($exe, "LICENSE.txt", "THIRD_PARTY_NOTICES.md", "data/overrides.json", "blender/deadlock_tools_blender/__init__.py", "unreal/DeadlockTools/DeadlockTools.uplugin", "unity/tools.deadlock.unity/package.json")) {
        if (-not (Test-Path (Join-Path $publish $needed))) { throw "The published app is missing $needed" }
    }

    if (-not $Notes -and (Test-Path CHANGELOG.md)) {
        $section = [regex]::Match((Get-Content -Raw CHANGELOG.md), "(?ms)^## \[?$([regex]::Escape($Version))\]?[^\n]*\n(.*?)(?=^## |\z)")
        if ($section.Success -and $section.Groups[1].Value.Trim()) {
            $Notes = Join-Path $publish "..\notes-$Version.md"
            # One line per paragraph and item: GitHub and the website show every line break in the notes.
            $text = [regex]::Replace($section.Groups[1].Value.Trim(), "(?<=\S)[ ]*\r?\n[ ]*(?![-*#\s])", " ")
            Set-Content -Path $Notes -Value $text -Encoding utf8
        }
    }

    $vpkArgs = @("pack", "--packId", $packId, "--packVersion", $Version, "--packDir", $publish, "--mainExe", $exe,
        "--packTitle", $title, "--packAuthors", "$title contributors", "--icon", "src/DeadlockTools.App/Assets/deadlock-tools.ico", "--outputDir", $Out)
    if ($Notes) { $vpkArgs += @("--releaseNotes", $Notes) }
    dotnet tool restore
    if ($LASTEXITCODE) { throw "dotnet tool restore failed" }
    Write-Host "Packing with vpk $($vpkArgs -join ' ')"
    dotnet vpk @vpkArgs
    if ($LASTEXITCODE) { throw "vpk pack failed" }
    Get-ChildItem $Out | Format-Table Name, Length -AutoSize
}
finally {
    Pop-Location
}
