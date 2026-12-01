<#
  Runs the end-to-end suite of the REAL Windows program (frontend\e2e-desktop, Playwright against the program's WebView2) natively on this PC.
  Windows PowerShell 5.1 compatible, console output is German and ASCII-only.
  Aufruf:  .\scripts\e2e-desktop.ps1 [-SkipBuild] [-CheckOnly] [Playwright-Argumente...]   oder  npm run test:e2e:desktop   (aus frontend\)

  What happens:
    1. Unless -SkipBuild: the web UI is built (npm run build) and the program is built (Release) into artifacts\e2e-desktop, with the channel marker
       "dev" next to it (no update check over the network), and a stamp file records the newest build input at that moment. With -SkipBuild the
       stamp must be at least as new as every build input (sources, project files, the web UI's sources, branding.json - never documents),
       otherwise the run stops. The check that the program knows the inactive window (CV_TEST_WINDOW) always runs.
    2. Resolves the monitor before anything starts (scripts\monitor-pick.ps1): "auto" (devMonitor in dev.local.json, recommended, also a missing key)
       = the largest landscape monitor that is not the main screen; a named monitor that is the main screen or does not exist is replaced by that,
       with a note; the program gets the resolved device name. Stops when there is only ONE monitor, or when the debugging port (5247) is busy.
    3. Playwright starts the program once per test, on a data folder of its own in the temp folder (removed afterwards), with a window that is
       visible on the monitor resolved in step 2, but can
       never be activated and has no taskbar button. The foreground window is checked before, while and after every test; if it changes the whole
       run stops. The program's debugging port (WebView2, --remote-debugging-port, set for the test process only) listens on 127.0.0.1 only.
    4. Afterwards every process of the run is ended, the temporary data and the folder of the run are deleted.
  -CheckOnly: build and check as above, then stop (no Playwright, no program start).
  The real data of the installed program (%LOCALAPPDATA%\SushiFlux\Vitafolio) is never read or written, and an installed program that is running
  is neither blocked nor brought to the front (the test copy has an instance name of its own because of its data folder).
  Further arguments go to "playwright test", e.g.  .\scripts\e2e-desktop.ps1 -SkipBuild first-start.spec.ts
#>
param(
    [switch]$SkipBuild,
    [switch]$CheckOnly,
    [Parameter(ValueFromRemainingArguments = $true)][string[]]$PlaywrightArgs = @()
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'dev-common.ps1')
Set-Location $script:RootDir

$cdpPort = [int]$Ports['e2e-desktop-cdp']
$frontendDir = Join-Path $RootDir 'frontend'
$outDir = Join-Path $RootDir 'artifacts\e2e-desktop'
$product = $script:ProductName
$exe = Join-Path $outDir "$product.exe"
$assembly = Join-Path $outDir "$product.dll"
$stampFile = Join-Path $outDir 'build-stamp.txt'
$tempRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('cv-e2e-desktop-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
$stopFile = Join-Path ([System.IO.Path]::GetTempPath()) 'cv-e2e-desktop-STOP'
$exitCode = 1

# Processes (not this script) that carry the run's temporary folder in their command line: the program's WebView2 children.
function Get-RunProcesses {
    $pattern = $tempRoot.ToLowerInvariant()
    return @(Get-CimInstance Win32_Process -ErrorAction SilentlyContinue | Where-Object {
            $_.CommandLine -and $_.ProcessId -ne $PID -and $_.Name -notin @('powershell.exe', 'pwsh.exe', 'conhost.exe') -and $_.CommandLine.ToLowerInvariant().Contains($pattern)
        })
}

# The newest write time (UTC ticks) of everything the built program is made from: the sources and project files of the program and of the
# server it bundles, the shared build settings, branding.json and the web UI's sources. Documents, tests of the UI and output folders do not count.
function Get-NewestBuildInput {
    $files = New-Object System.Collections.Generic.List[System.IO.FileInfo]
    $codeExtensions = @('.cs', '.csproj', '.props', '.targets', '.json', '.typ', '.ico', '.png', '.svg', '.ttf', '.otf', '.woff2', '.resx', '.xml')
    foreach ($folder in @('src\Cv.Desktop', 'src\Cv.Server')) {
        foreach ($file in @(Get-ChildItem -LiteralPath (Join-Path $RootDir $folder) -Recurse -File -ErrorAction SilentlyContinue)) {
            if ($file.FullName -match '\\(obj|bin)\\') { continue }
            if ($codeExtensions -contains $file.Extension.ToLowerInvariant()) { $files.Add($file) }
        }
    }
    foreach ($name in @('Directory.Build.props', 'Directory.Packages.props', 'global.json', 'branding.json')) {
        $path = Join-Path $RootDir $name
        if (Test-Path -LiteralPath $path) { $files.Add((Get-Item -LiteralPath $path)) }
    }
    foreach ($folder in @('src', 'public')) {
        foreach ($file in @(Get-ChildItem -LiteralPath (Join-Path $frontendDir $folder) -Recurse -File -ErrorAction SilentlyContinue)) {
            if ($file.Name -match '\.test\.(ts|tsx)$') { continue }
            $files.Add($file)
        }
    }
    foreach ($name in @('index.html', 'package.json', 'package-lock.json', 'vite.config.ts', 'tsconfig.json', 'tsconfig.app.json', 'tsconfig.node.json')) {
        $path = Join-Path $frontendDir $name
        if (Test-Path -LiteralPath $path) { $files.Add((Get-Item -LiteralPath $path)) }
    }
    $newest = [long]0
    foreach ($file in $files) { if ($file.LastWriteTimeUtc.Ticks -gt $newest) { $newest = $file.LastWriteTimeUtc.Ticks } }
    return $newest
}

# True when the assembly contains the text as the UTF-16 string literal the compiler writes: the program knows that switch.
function Test-AssemblyKnows([string]$Path, [string]$Text) {
    $latin1 = [System.Text.Encoding]::GetEncoding(28591)
    $content = $latin1.GetString([System.IO.File]::ReadAllBytes($Path))
    return $content.Contains($latin1.GetString([System.Text.Encoding]::Unicode.GetBytes($Text)))
}

try {
    # ---- before anything starts ---------------------------------------------------------------------------------------------------
    # The monitor is decided now, before any program starts, and handed over by its device name: never the main screen, and no start at all
    # when there is no other screen (Resolve-DevMonitor throws). devMonitor "auto" or a missing key = the largest landscape non-main screen.
    $resolved = Resolve-DevMonitor (Get-DevMonitor)
    if ($resolved.Note) { Write-Warn $resolved.Note }
    $monitor = $resolved.Device
    Write-Step "Die Fenster oeffnen auf: $($resolved.Description)"
    $null = Assert-PortAvailable $cdpPort 'Debug-Port des Windows-Programms (Test)' $null $null

    # The data of the test runs lives in the temp folder; a temp folder inside the real data place of the program is refused
    $local = $env:LOCALAPPDATA
    if ($local) {
        $localFull = [System.IO.Path]::GetFullPath($local).TrimEnd('\') + '\'
        $tempFull = [System.IO.Path]::GetFullPath($tempRoot).TrimEnd('\') + '\'
        $tempArea = [System.IO.Path]::GetFullPath((Join-Path $local 'Temp')).TrimEnd('\') + '\'
        if ($tempFull.StartsWith($localFull, [System.StringComparison]::OrdinalIgnoreCase) -and -not $tempFull.StartsWith($tempArea, [System.StringComparison]::OrdinalIgnoreCase)) {
            throw "Der Temp-Ordner ($tempRoot) liegt in %LOCALAPPDATA%, aber nicht in dessen Unterordner Temp: dort koennten echte Programmdaten liegen. Abbruch."
        }
    }

    # ---- build ----------------------------------------------------------------------------------------------------------------------
    if (-not $SkipBuild) {
        # Taken before the build: an edit while it runs counts as newer than the build
        $inputStamp = Get-NewestBuildInput
        if (-not (Test-Path -LiteralPath (Join-Path $frontendDir 'node_modules'))) {
            Write-Step 'Installiere die Abhaengigkeiten der Oberflaeche (npm ci)...'
            $null = Invoke-Native 'npm.cmd' @('ci', '--no-fund', '--no-audit') -WorkingDirectory $frontendDir
        }
        Write-Step 'Baue die Oberflaeche...'
        $null = Invoke-Native 'npm.cmd' @('run', 'build') -WorkingDirectory $frontendDir
        Write-Step 'Baue das Windows-Programm (Release) fuer die Suite...'
        $null = Invoke-Native 'dotnet' @('build', 'src\Cv.Desktop\Cv.Desktop.csproj', '-c', 'Release', '--nologo', '-v', 'q', '-o', $outDir)
        if (-not (Test-Path -LiteralPath $exe) -or -not (Test-Path -LiteralPath $assembly)) { throw "Das Programm fehlt nach dem Bau ($exe)." }
        [System.IO.File]::WriteAllText($stampFile, "$inputStamp", (New-Object System.Text.UTF8Encoding($false)))
    }
    else {
        if (-not (Test-Path -LiteralPath $exe) -or -not (Test-Path -LiteralPath $assembly) -or -not (Test-Path -LiteralPath $stampFile)) {
            throw "Es gibt noch keinen Bau fuer die Suite ($outDir). Einmal ohne -SkipBuild bauen."
        }
        # An older build must not be used: it could lack the inactive window or the instance name of the test copy
        $builtFrom = [long](Get-Content -LiteralPath $stampFile -Raw).Trim()
        if ((Get-NewestBuildInput) -gt $builtFrom) {
            throw 'Der Bau ist aelter als seine Quellen (Quelltext, Projektdateien oder Oberflaeche wurden danach geaendert). Ohne -SkipBuild neu bauen.'
        }
    }
    if (-not (Test-AssemblyKnows $assembly 'CV_TEST_WINDOW')) {
        throw "$assembly kennt CV_TEST_WINDOW nicht: dieser Bau wuerde ein Fenster mit Fokus oeffnen. Ohne -SkipBuild neu bauen."
    }
    # No update check over the network in a test run: the "dev" channel skips it (src\Cv.Desktop\Hosting\DesktopVersion.cs)
    [System.IO.File]::WriteAllText((Join-Path $outDir 'release-channel.txt'), 'dev', (New-Object System.Text.UTF8Encoding($false)))

    if ($CheckOnly) {
        Write-Ok 'Pruefung bestanden (Bau aktuell, kennt CV_TEST_WINDOW). Es wurde nichts gestartet (-CheckOnly).'
        $exitCode = 0
    }
    else {
        # ---- run ----------------------------------------------------------------------------------------------------------------
        New-Item -ItemType Directory -Force -Path $tempRoot | Out-Null
        Remove-Item -LiteralPath $stopFile -Force -ErrorAction SilentlyContinue
        $env:CV_E2E_DESKTOP_ROOT = $tempRoot
        $env:CV_E2E_DESKTOP_EXE = $exe
        $env:CV_E2E_DESKTOP_CDP_PORT = "$cdpPort"
        # Only the process of the tests gets these; the program is started by the tests with its own environment
        $env:CV_DEV_MONITOR = $monitor
        Write-Step "Starte die Suite (Monitor: $monitor, Debug-Port $cdpPort, temporaere Daten: $tempRoot)..."
        Write-Warn 'Die Fenster oeffnen sich ohne Fokus auf dem zweiten Bildschirm; der Vordergrund wird laufend geprueft.'
        $arguments = @('exec', '--', 'playwright', 'test', '-c', 'playwright.desktop.config.ts') + $PlaywrightArgs
        $exitCode = Invoke-Native 'npm.cmd' $arguments -AllowFail -WorkingDirectory $frontendDir
        if (Test-Path -LiteralPath $stopFile) {
            Write-Host "Die Suite wurde wegen einer Fokus-Verletzung gestoppt: $((Get-Content -LiteralPath $stopFile -Raw).Trim())" -ForegroundColor Red
            $exitCode = 1
        }
        if ($exitCode -eq 0) { Write-Host 'Desktop-Suite: bestanden.' -ForegroundColor Green }
        else { Write-Host "Desktop-Suite: fehlgeschlagen (Exit Code $exitCode)." -ForegroundColor Red }
    }
}
catch {
    Write-Host ''
    Write-Host "Fehler: $($_.Exception.Message)" -ForegroundColor Red
    $exitCode = 1
}
finally {
    Write-Step 'Raeume auf...'
    Remove-Item Env:CV_E2E_DESKTOP_ROOT, Env:CV_E2E_DESKTOP_EXE, Env:CV_E2E_DESKTOP_CDP_PORT, Env:CV_DEV_MONITOR -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $stopFile -Force -ErrorAction SilentlyContinue
    # Whatever of this run is still alive (a crashed test worker, a timeout): ended, with everything it started
    foreach ($process in (Get-RunProcesses)) {
        Write-Warn "Prozess $($process.Name) ($($process.ProcessId)) lief noch und wird beendet."
        Stop-ProcessTree ([int]$process.ProcessId)
    }
    for ($i = 0; $i -lt 10 -and (Test-Path -LiteralPath $tempRoot); $i++) {
        Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
        if (Test-Path -LiteralPath $tempRoot) { Start-Sleep -Milliseconds 500 }
    }
    if (Test-Path -LiteralPath $tempRoot) { Write-Warn "Die temporaeren Daten konnten nicht geloescht werden: $tempRoot" }
    if ((Get-PortListener $cdpPort).Count -gt 0) { Write-Warn "Der Debug-Port $cdpPort lauscht noch: ein Prozess der Suite lebt noch." }
}
exit $exitCode
