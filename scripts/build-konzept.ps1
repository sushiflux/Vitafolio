<#
  Builds the project documents as PDF in the on-demand Playwright container (no local browser install). The two manuals also become one
  self-contained HTML file each: the version the app shows at the section of the page the reader is on (same Markdown; the heading ids
  come from scripts\handbook-anchors.ts, which the frontend test of the help links uses as well):
    docs\handbuch\de\HANDBUCH.md  -> docs\handbuch\de\Vitafolio-Handbuch.pdf and .html   (once the manual exists)
    docs\handbuch\en\HANDBOOK.md  -> docs\handbuch\en\Vitafolio-Handbook.pdf and .html   (once the manual exists)
    intern\Konzept.md             -> intern\Konzept.pdf   (only when that private, git-ignored file exists)
  Missing sources are skipped silently. Run after every change to one of these files:  .\scripts\build-konzept.ps1
#>
$ErrorActionPreference = 'Stop'
$RootDir = Split-Path -Parent $PSScriptRoot

# The Playwright version comes from the one place that defines it (frontend\package.json), so the container image and the library in it always
# match the test runner (scripts\e2e.ps1 reads it the same way)
$packageJson = Get-Content -LiteralPath (Join-Path $RootDir 'frontend\package.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$playwrightVersion = [string]$packageJson.devDependencies.'@playwright/test'
if ($playwrightVersion -notmatch '^\d+\.\d+\.\d+$') { throw "Die Playwright-Version in frontend\package.json muss fest eingetragen sein (ist: '$playwrightVersion')." }
$image = "mcr.microsoft.com/playwright:v$playwrightVersion-noble"
$repo = $RootDir -replace '\\', '/'
$logo = '/repo/branding/logo.svg'

$jobs = @(
    @{ Source = 'docs\handbuch\de\HANDBUCH.md'; Target = 'docs/handbuch/de/Vitafolio-Handbuch.pdf'; Html = 'docs/handbuch/de/Vitafolio-Handbuch.html' },
    @{ Source = 'docs\handbuch\en\HANDBOOK.md'; Target = 'docs/handbuch/en/Vitafolio-Handbook.pdf'; Html = 'docs/handbuch/en/Vitafolio-Handbook.html' },
    @{ Source = 'intern\Konzept.md'; Target = 'intern/Konzept.pdf' }
) | Where-Object { Test-Path -LiteralPath (Join-Path $RootDir $_.Source) }

if (-not $jobs) {
    Write-Host 'Keine Quelldatei gefunden - nichts zu tun.'
    exit 0
}

# The renderer is TypeScript (Node in the container runs it directly); the temporary package must be an ES module
$inner = 'mkdir -p /tmp/kp && cd /tmp/kp && npm init -y >/dev/null 2>&1 && npm pkg set type=module' +
    " && npm i --no-audit --no-fund marked@18 playwright@$playwrightVersion @fontsource/inter@5 @fontsource/jetbrains-mono@5 >/dev/null 2>&1" +
    ' && cp /repo/scripts/konzept-pdf.ts /repo/scripts/handbook-html.ts /repo/scripts/handbook-anchors.ts /tmp/kp/'
foreach ($job in $jobs) {
    $source = '/repo/' + ($job.Source -replace '\\', '/')
    $inner += " && node /tmp/kp/konzept-pdf.ts $source /repo/$($job.Target) $logo"
    if ($job.Html) { $inner += " && node /tmp/kp/handbook-html.ts $source /repo/$($job.Html)" }
}

Write-Host 'Erzeuge die PDFs im Playwright-Container ...'
& docker run --rm -v "${repo}:/repo" $image sh -c $inner
if ($LASTEXITCODE -ne 0) {
    throw "Die PDF-Erzeugung ist fehlgeschlagen (docker beendet mit Code $LASTEXITCODE). Die Ausgabe oben nennt den Grund."
}
foreach ($job in $jobs) {
    Write-Host "Aktuell: $($job.Target)"
    if ($job.Html) { Write-Host "Aktuell: $($job.Html)" }
}
