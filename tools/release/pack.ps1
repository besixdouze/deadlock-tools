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

Signing is optional: without a certificate the packages are the same, only unsigned. With one, vpk signs the app's
programs and libraries, the launcher, the updater and the installer, and this script checks the result.
scan.ps1 scans the finished files with Microsoft Defender.

.PARAMETER AzureSignFile
Signs with Azure Artifact Signing: the path of its metadata.json (Endpoint, CodeSigningAccountName,
CertificateProfileName). The account comes from "az login", or from azure/login on GitHub.

.PARAMETER SignParams
Signs with signtool and these parameters, for a certificate in the Windows store or on a hardware key, for example
"/sha1 <thumbprint> /fd sha256 /td sha256 /tr http://timestamp.digicert.com". No password here: vpk shows it on errors.

.PARAMETER TestCertificate
Accepts a certificate Windows does not trust, to try the signing with a self-made one. Never for a release.

.EXAMPLE
tools/release/pack.ps1                   # the version in Directory.Build.props
.EXAMPLE
tools/release/pack.ps1 -Version 0.1.1    # another version, for testing an update against a local folder
#>
param(
    [string]$Version,
    [string]$Out = "releases",
    [string]$Notes,
    [string]$AzureSignFile,
    [string]$SignParams,
    [switch]$TestCertificate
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

    if ($AzureSignFile -and $SignParams) { throw "Give -AzureSignFile or -SignParams, not both." }
    if ($AzureSignFile) { $AzureSignFile = (Resolve-Path -LiteralPath $AzureSignFile).ProviderPath }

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
    if ($AzureSignFile) { $vpkArgs += @("--azureTrustedSignFile", $AzureSignFile) }
    if ($SignParams) { $vpkArgs += @("--signParams", $SignParams) }
    dotnet vpk @vpkArgs
    if ($LASTEXITCODE) { throw "vpk pack failed" }

    if ($AzureSignFile -or $SignParams) {
        # What people run must carry a signature Windows trusts, with a time stamp so that it outlives the certificate.
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $check = Join-Path ([IO.Path]::GetTempPath()) "signature-check-$PID"
        New-Item -ItemType Directory -Path $check | Out-Null
        try {
            $signed = @((Join-Path (Resolve-Path $Out).Path "$packId-win-Setup.exe"))
            $package = [IO.Compression.ZipFile]::OpenRead((Join-Path (Resolve-Path $Out).Path "$packId-$Version-full.nupkg"))
            try {
                foreach ($name in @($exe, "${title}_ExecutionStub.exe", "Squirrel.exe")) {
                    $entry = $package.Entries | Where-Object { [Uri]::UnescapeDataString($_.FullName) -eq "lib/app/$name" }
                    if (-not $entry) { throw "The package has no $name" }
                    [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $check $name))
                    $signed += Join-Path $check $name
                }
            }
            finally { $package.Dispose() }
            foreach ($file in $signed) {
                $signature = Get-AuthenticodeSignature -LiteralPath $file
                $name = Split-Path -Leaf $file
                if (-not $signature.SignerCertificate) { throw "$name is not signed" }
                if (-not $signature.TimeStamperCertificate) { throw "The signature of $name has no time stamp" }
                if ($signature.Status -eq "HashMismatch" -or ($signature.Status -ne "Valid" -and -not $TestCertificate)) {
                    throw "The signature of $name is not valid: $($signature.StatusMessage)"
                }
                Write-Host "Signed: $name ($($signature.SignerCertificate.Subject)), $($signature.Status)"
            }
        }
        finally { Remove-Item -Recurse -Force $check }
    }
    else {
        Write-Host "Not signed: no certificate was given (-AzureSignFile or -SignParams)."
    }
    Get-ChildItem $Out | Format-Table Name, Length -AutoSize
}
finally {
    Pop-Location
}
