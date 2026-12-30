<#
.SYNOPSIS
Scans one version's installer and update packages with Microsoft Defender, and fails when it reports anything.

.DESCRIPTION
Looks at the files people download: <PackId>-win-Setup.exe, <PackId>-<version>-full.nupkg and, when there is one,
the -delta package. Packages of earlier versions in the same folder are left out. Defender also reads the files
inside the installer and the packages. Nothing is removed, quarantined or excluded (-DisableRemediation), and no
Defender setting is changed.

A detection stops the release. MAINTENANCE.md says what to do then: never change a file only to get past the scan.

.PARAMETER Path
Scans these files instead of a version's.

.PARAMETER SelfTest
First gets the newest signatures and checks that Defender really scans here, with the harmless EICAR test file inside
a zip: it must be reported. For build machines, where Defender may be turned down. On a normal PC it can cause a
Defender notification.

.EXAMPLE
tools/release/scan.ps1                             # the version in Directory.Build.props, in releases/
.EXAMPLE
tools/release/scan.ps1 -Path "$HOME\Downloads\DeadlockToolsApp-win-Setup.exe"
#>
param(
    [string]$Version,
    [string]$Out = "releases",
    [string[]]$Path,
    [switch]$SelfTest
)

$ErrorActionPreference = "Stop"

# The newest platform folder has the engine in use; the copy in Program Files is the one Windows shipped with.
$scanner = @(Get-ChildItem "$env:ProgramData\Microsoft\Windows Defender\Platform\*\MpCmdRun.exe" -ErrorAction SilentlyContinue |
        Sort-Object { $v = $null; if ([version]::TryParse(($_.Directory.Name -replace "-", "."), [ref]$v)) { $v } else { [version]"0.0" } } |
        ForEach-Object FullName)[-1]
if (-not $scanner) { $scanner = "$env:ProgramFiles\Windows Defender\MpCmdRun.exe" }
if (-not (Test-Path $scanner)) { throw "Microsoft Defender's MpCmdRun.exe is not on this machine: nothing was scanned." }

# Returns the names of what Defender found, or nothing. Throws when the file could not be scanned: exit code 2 means
# "found something" as well as "the scan failed", so only a report that names a threat counts as a detection.
function Find-Threat([string]$file) {
    $output = & $scanner -Scan -ScanType 3 -File $file -DisableRemediation | Out-String
    $code = $LASTEXITCODE
    $names = @([regex]::Matches($output, "(?m)^Threat\s*:\s*(\S.*?)\s*$") | ForEach-Object { $_.Groups[1].Value } | Select-Object -Unique)
    if ($code -eq 0 -and -not $names) { return }
    if (-not $names) { throw "Defender could not scan $file (exit code $code):`n$output" }
    $where = @([regex]::Matches($output, "(?m)^\s*(?:container)?file\s*:\s*(\S.*?)\s*$") | ForEach-Object { $_.Groups[1].Value } | Select-Object -Unique)
    foreach ($place in $where) { Write-Host "    in $place" }
    return $names
}

if ($SelfTest) {
    & $scanner -SignatureUpdate | Out-Null
    if ($LASTEXITCODE) { Write-Host "Defender could not get newer signatures (exit code $LASTEXITCODE)." }

    # Put together here, so that this script is not taken for the test file itself.
    $eicar = "X5O!P%@AP[4\PZX54(P^)7CC)7}" + '$' + "EICAR-STANDARD-" + "ANTIVIRUS-TEST-FILE" + '!$H+H*'
    $zip = Join-Path ([IO.Path]::GetTempPath()) "defender-self-test-$PID.zip"
    Add-Type -AssemblyName System.IO.Compression
    try {
        $stream = [IO.File]::Create($zip)
        $archive = New-Object IO.Compression.ZipArchive($stream, [IO.Compression.ZipArchiveMode]::Create)
        $entry = $archive.CreateEntry("test.com").Open()
        $entry.Write([Text.Encoding]::ASCII.GetBytes($eicar), 0, $eicar.Length)
        $entry.Dispose(); $archive.Dispose(); $stream.Dispose()
        $found = Find-Threat $zip
        if (-not $found) { throw "Defender did not report the test file, so a scan on this machine proves nothing." }
        Write-Host "Self-test passed: Defender reports the harmless test file as $($found -join ', ')."
    }
    finally {
        Remove-Item $zip -Force -ErrorAction SilentlyContinue
    }
}

if (-not $Path) {
    $root = (Resolve-Path (Join-Path $PSScriptRoot "../..")).Path
    [xml]$props = Get-Content -Raw (Join-Path $root "Directory.Build.props")
    $packId = $props.SelectSingleNode("/Project/PropertyGroup/DtPackId").InnerText.Trim()
    if (-not $Version) { $Version = $props.SelectSingleNode("/Project/PropertyGroup/Version").InnerText.Trim() }
    if (-not [IO.Path]::IsPathRooted($Out)) { $Out = Join-Path $root $Out }
    $Path = @("$packId-win-Setup.exe", "$packId-$Version-full.nupkg") | ForEach-Object { Join-Path $Out $_ }
    $delta = Join-Path $Out "$packId-$Version-delta.nupkg"
    if (Test-Path $delta) { $Path += $delta }
}

$status = Get-MpComputerStatus
Write-Host "Microsoft Defender engine $($status.AMEngineVersion), signatures $($status.AntivirusSignatureVersion) of $($status.AntivirusSignatureLastUpdated)"
if ($status.AntivirusSignatureAge -gt 3) { throw "Defender's signatures are $($status.AntivirusSignatureAge) days old: update them first." }

$detected = @()
foreach ($file in $Path) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "There is no file $file to scan." }
    $file = (Resolve-Path -LiteralPath $file).ProviderPath
    $threats = Find-Threat $file
    if ($threats) {
        $hash = (Get-FileHash -LiteralPath $file -Algorithm SHA256 -ErrorAction SilentlyContinue).Hash
        Write-Host "DETECTED  $(Split-Path -Leaf $file): $($threats -join ', ')$(if ($hash) { "  SHA-256 $($hash.ToLower())" })"
        $detected += Split-Path -Leaf $file
    }
    else {
        Write-Host "clean     $(Split-Path -Leaf $file)"
    }
}
if ($detected) {
    throw "Microsoft Defender reports $($detected -join ', '). Do not release it: see 'When Microsoft Defender reports the app' in MAINTENANCE.md."
}
