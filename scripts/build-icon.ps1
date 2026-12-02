<#
  Builds src\Cv.Desktop\Assets\app.ico (16-256 px) and branding\logo-512.png (512 x 512 px, transparent background, the icon of the
  Unraid template) from branding\logo.svg in the on-demand Playwright container (no local browser install). Both files are committed;
  run this again whenever the logo changes:  .\scripts\build-icon.ps1
#>
$ErrorActionPreference = 'Stop'
$RootDir = Split-Path -Parent $PSScriptRoot

$image = 'mcr.microsoft.com/playwright:v1.65.2-noble'
$repo = $RootDir -replace '\\', '/'
# The script is TypeScript (Node in the container runs it directly); the temporary package must be an ES module
$inner = 'mkdir -p /tmp/ic && cd /tmp/ic && npm init -y >/dev/null 2>&1 && npm pkg set type=module' +
    ' && npm i --no-audit --no-fund playwright@1.65.2 >/dev/null 2>&1' +
    ' && cp /repo/scripts/build-icon.ts /tmp/ic/ && node /tmp/ic/build-icon.ts /repo/branding/logo.svg /repo/src/Cv.Desktop/Assets/app.ico /repo/branding/logo-512.png'

New-Item -ItemType Directory -Force -Path (Join-Path $RootDir 'src\Cv.Desktop\Assets') | Out-Null
Write-Host 'Erzeuge src\Cv.Desktop\Assets\app.ico und branding\logo-512.png (Playwright-Container) ...'
& docker run --rm -v "${repo}:/repo" $image sh -c $inner
if ($LASTEXITCODE -ne 0) {
    throw "Die Icon-Erzeugung ist fehlgeschlagen (docker beendet mit Code $LASTEXITCODE). Die Ausgabe oben nennt den Grund."
}
Write-Host 'src\Cv.Desktop\Assets\app.ico und branding\logo-512.png sind aktuell.'
