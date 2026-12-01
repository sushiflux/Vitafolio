<#
  Builds the Windows program and its installer:

    artifacts\windows\<Product>.<version>[.Beta|.Nightly].exe    the installer (Velopack; installs per user, no administrator rights needed)
    artifacts\windows\<Product>-<package version>-<channel>-full.nupkg, releases.<channel>.json, RELEASES-<channel> (RELEASES for a release), assets.<channel>.json
                                                                 the update feed files
    artifacts\windows\<Product>-<channel>-Portable.zip           the program as a plain ZIP (no installation)

  Name of the installer: the tag of the release without the leading "v" and without the channel suffix, then the label of a beta or a nightly:
    release  Vitafolio.2026.11.12.exe                  (tag v2026.11.12)
    beta     Vitafolio.2026.11.12.13.557.Beta.exe      (tag v2026.11.12.13.557-beta)
    nightly  Vitafolio.2026.11.12.13.557.Nightly.exe   (tag v2026.11.12.13.557-nightly)
  Velopack itself writes <packId>-<channel>-Setup.exe (the default channel of a release is "win", it is packed without --channel); this script renames
  exactly that one file after "vpk pack" and fails when it is missing. Every other file keeps Velopack's name: the program's update check reads
  releases.<channel>.json and the *-full.nupkg it lists, and Velopack's updater needs those names. Nothing in the program refers to the Setup.exe name.
  .github\workflows\release.yml checks exactly these names.

  Steps: "dotnet publish" of src\Cv.Desktop (win-x64, self-contained; the built web UI from frontend\dist is part of it), the channel marker
  next to the program, then Velopack's "vpk pack" (the vpk tool is pinned in .config\dotnet-tools.json and restored on the first run).
  The product name is read from branding.json - it is never typed here. The version comes from version.txt (written by the pre-commit hook);
  without it (before the first commit) 0.0.1 is used and a warning is printed.

  Switches: -Beta     channel "beta"     (package version 2026.11.12-13.557.Beta, release tag v2026.11.12.13.557-beta)
            -Nightly  channel "nightly"  (package version 2026.11.12-13.557.Nightly, release tag v2026.11.12.13.557-nightly)
            -SkipFrontend  do not run "npm run build" first (frontend\dist must exist then)
  Without a switch the channel is "release" (package version 2026.11.12, release tag v2026.11.12). There is no installer for a development build:
  that runs from the source folder.
  The package version is what Velopack's setup dialog ("Version X is installed, update to version Y?") shows, so it reads like the name of the installer:
  the core of the tag, then the two build counters, then the channel word last. The shape is fixed by Velopack 1.2.161: "vpk pack --packVersion" accepts
  exactly three numeric core parts (a fourth, 2026.11.12.13.557.Nightly, is refused) and the setup program parses the version with the Rust "semver" crate,
  so the label may only hold ASCII letters, digits, "-" and "." (no alpha symbol), and a number in it may not start with a zero. The counters are
  therefore dot-separated parts of the pre-release label. Order: the core (year.month.commit) grows with every build and decides first; a label sorts below
  the release of the same core. A nightly and a beta of the same core do not occur (every commit word makes a new commit); if they did, the counters
  would decide and then the word, not the channel (the program's own update rule works on the tag and ranks the channel first).
  The Windows entry in "Installed apps" shows only the core (Velopack writes major.minor.patch there), there is no override for it.
  The program folder carries LICENSE, THIRD-PARTY-NOTICES.md and the three customer changelogs CHANGELOG.md, CHANGELOG.beta.md, CHANGELOG.nightly.md (checked below), so every installer contains the licence texts.
  Not signed: the exe and the installer carry no code signature, so Windows SmartScreen warns on first start. Signing needs a certificate
  and is a separate step of the release process.

  Windows PowerShell 5.1 compatible. Console output is German and ASCII-only.
  Aufruf:  .\scripts\build-windows.ps1 [-Beta | -Nightly] [-SkipFrontend]
#>
param(
    [switch]$Beta,
    [switch]$Nightly,
    [switch]$SkipFrontend
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root 'artifacts'
$publish = Join-Path $artifacts 'windows-cache\publish'
$out = Join-Path $artifacts 'windows'

function Invoke-Native([string]$File, [string[]]$Arguments) {
    & $File @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$File $($Arguments -join ' ') ist fehlgeschlagen (Exitcode $LASTEXITCODE)." }
}

if ($Beta -and $Nightly) { throw 'Nur einer der Schalter -Beta oder -Nightly darf gesetzt sein.' }
$channel = if ($Beta) { 'beta' } elseif ($Nightly) { 'nightly' } else { 'release' }

# ---- product name (branding.json is the only place) -----------------------------------------------------------------------------
$branding = Get-Content -LiteralPath (Join-Path $root 'branding.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$product = $branding.name
if (-not $product) { throw 'branding.json enthaelt keinen Namen.' }
$company = $branding.company
if (-not $company) { throw 'branding.json enthaelt keine Firma.' }

# ---- version: version.txt line 1 = vYear.Month.Commit, line 2 = vYear.Month.Commit.Prompts.Lines --------------------------------
$versionFile = Join-Path $root 'version.txt'
$semver = '0.0.1'
# The version of the tag without "v" and without the channel suffix (2026.11.12 for a release, 2026.11.12.13.557 for a beta or a nightly): in the name of the installer
$fileVersion = $semver
if (Test-Path -LiteralPath $versionFile) {
    # [0-9], not \d: .NET's \d also matches other scripts' digits, which must never reach the package version or the file name
    $lines =@(Get-Content -LiteralPath $versionFile | ForEach-Object { $_.Trim() } | Where-Object { $_ })
    if ($lines.Count -gt 0 -and $lines[0] -match '^v?([0-9]+\.[0-9]+\.[0-9]+)$') {
        $semver = $Matches[1]
        $fileVersion = $semver
        if ($channel -ne 'release') {
            $counters = ''
            if ($lines.Count -gt 1 -and $lines[1] -match ('^v?' + [regex]::Escape($semver) + '\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$')) { $counters = "$($Matches[1]).$($Matches[2])" }
            $fileVersion = if ($counters) { "$semver.$counters" } else { $semver }
            # Package version: core, counters, channel word last (2026.11.12-13.557.Nightly); see the header for why it is not 2026.11.12.13.557.Nightly.
            # (The Velopack channel stays lower case: only the package version carries the capitalised word.)
            $label = if ($channel -eq 'nightly') { 'Nightly' } else { 'Beta' }
            $semver = if ($counters) { "$semver-$counters.$label" } else { "$semver-$label" }
        }
    }
    else { Write-Warning "version.txt Zeile 1 hat nicht die Form vJahr.Monat.Commit - es wird $semver verwendet." }
}
else { Write-Warning "version.txt fehlt (vor dem ersten Commit) - es wird die Version $semver verwendet." }
Write-Host "== $product $semver (Kanal $channel)"

# ---- 1. web UI --------------------------------------------------------------------------------------------------------------------
$dist = Join-Path $root 'frontend\dist'
if (-not $SkipFrontend) {
    Push-Location (Join-Path $root 'frontend')
    try {
        if (-not (Test-Path -LiteralPath 'node_modules')) { Invoke-Native 'npm' @('ci', '--no-fund', '--no-audit') }
        Write-Host '== Baue die Oberflaeche (npm run build) ...'
        Invoke-Native 'npm' @('run', 'build')
    }
    finally { Pop-Location }
}
if (-not (Test-Path -LiteralPath (Join-Path $dist 'index.html'))) { throw 'frontend\dist\index.html fehlt (Oberflaeche nicht gebaut).' }

# ---- 2. program -------------------------------------------------------------------------------------------------------------------
if (Test-Path -LiteralPath $publish) { Remove-Item -LiteralPath $publish -Recurse -Force }
Write-Host '== Veroeffentliche das Programm (win-x64, eigenstaendig) ...'
$numeric = ($semver -split '-')[0]
Invoke-Native 'dotnet' @('publish', (Join-Path $root 'src\Cv.Desktop\Cv.Desktop.csproj'), '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
    '-o', $publish, '-p:DebugType=none', "-p:Version=$numeric")
$exeName = "$product.exe"
if (-not (Test-Path -LiteralPath (Join-Path $publish $exeName))) { throw "$exeName wurde nicht erzeugt." }
# Development settings of the server are not part of the program
Remove-Item -LiteralPath (Join-Path $publish 'appsettings.Development.json') -Force -ErrorAction SilentlyContinue
# Every installer carries the licence texts and the changelogs of all channels
foreach ($legal in @('LICENSE', 'THIRD-PARTY-NOTICES.md', 'CHANGELOG.md', 'CHANGELOG.beta.md', 'CHANGELOG.nightly.md', 'version.txt')) {
    if (-not (Test-Path -LiteralPath (Join-Path $publish $legal))) { throw "$legal fehlt im Programmordner (der Installer muss die Lizenztexte enthalten)." }
}
# The channel marker the program reads (release / beta / nightly)
[IO.File]::WriteAllText((Join-Path $publish 'release-channel.txt'), $channel, (New-Object System.Text.UTF8Encoding($false)))

# ---- 3. installer -----------------------------------------------------------------------------------------------------------------
Write-Host '== Erzeuge den Installer (Velopack) ...'
Push-Location $root
try {
    Invoke-Native 'dotnet' @('tool', 'restore')
    New-Item -ItemType Directory -Force -Path $out | Out-Null
    # Velopack's own name of the installer (the default channel of a release is "win"); a file of an earlier run must not be mistaken for the new one
    $velopackChannel = if ($channel -eq 'release') { 'win' } else { $channel }
    $velopackSetup = Join-Path $out "$product-$velopackChannel-Setup.exe"
    Remove-Item -LiteralPath $velopackSetup -Force -ErrorAction SilentlyContinue
    $pack = @('tool', 'run', 'vpk', 'pack',
        '--packId', $product, '--packTitle', $product, '--packAuthors', $company,
        '--packVersion', $semver, '--packDir', $publish, '--mainExe', $exeName,
        '--icon', (Join-Path $root 'src\Cv.Desktop\Assets\app.ico'), '--outputDir', $out, '--runtime', 'win-x64')
    if ($channel -ne 'release') { $pack += @('--channel', $channel) }
    Invoke-Native 'dotnet' $pack

    # The installer carries the name of the release (see the top); only this one file is renamed
    if (-not (Test-Path -LiteralPath $velopackSetup)) { throw "Velopack hat den Installer $([IO.Path]::GetFileName($velopackSetup)) nicht erzeugt." }
    $suffix = switch ($channel) { 'beta' { '.Beta' } 'nightly' { '.Nightly' } default { '' } }
    $installerName = "$product.$fileVersion$suffix.exe"
    Move-Item -LiteralPath $velopackSetup -Destination (Join-Path $out $installerName) -Force
    Write-Host "== Installer: $installerName"
}
finally { Pop-Location }

Write-Host "== Fertig: $out"
Get-ChildItem -LiteralPath $out | ForEach-Object { Write-Host ("   {0}  ({1} MB)" -f $_.Name, [math]::Round($_.Length / 1MB, 1)) }
Write-Warning 'Nicht signiert: Windows SmartScreen warnt beim ersten Start. Die Signatur ist ein eigener Schritt des Release-Prozesses.'
