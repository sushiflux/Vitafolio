// Screenshots of the setup of the Windows program for the user manuals (docs/handbuch/<lang>/bilder). Not a regression test: it runs only with
// HANDBOOK_CAPTURE=1, for example
//   $env:HANDBOOK_CAPTURE = '1'; .\scripts\e2e-desktop.ps1 handbook-capture.spec.ts
//
// The setup page of the program exists only inside the program (the server's desktop mode needs the per-run secret and the exact Host of the
// program's own window), so it is photographed here, in the real WebView2, and not by the browser capture (e2e/handbuch/capture.spec.ts).
// Two figures, each in German and English:
//   einrichtung-windows         first start on an empty data folder: the sections "Admin-Konto" and "Ihr Konto"
//   einrichtung-windows-update  first start after an update from a version without sign-in: the same page with the hint about the existing data
//                               and the display name of the former local owner filled in
// The data folder of the second one is built from scratch in the test's own temp folder: the program is started once (it creates the database),
// closed, the owner account of the old versions (IsLocalOwner, no password) is written into it (support/legacy-owner.ts) and the program is
// started again. Nothing of the real data folder is touched (support/guards.ts), nothing in the product is changed.
//
// Look: the whole page of the shell (name, claim, card, version) in a 1024 px wide window (the narrowest the app supports) at device scale 2 like the browser figures; only made-up
// people. The window of the program keeps its own size - the page is laid out with a device-metrics override of the DevTools protocol, so
// nothing that belongs to this PC (window frame, taskbar, monitor) is in the picture. The development build marks its version with "(</>)";
// the manual shows the release look, so that mark is taken off the version text in the page before it is photographed.
import { mkdirSync, writeFileSync } from 'node:fs'
import { join } from 'node:path'
import type { Page } from '@playwright/test'
import { field } from '../e2e/support'
import { expect, test } from './support/fixtures'
import { REPO_ROOT } from './support/desktop-app'
import type { LaunchedApp } from './support/desktop-app'
import { seedLegacyOwner } from './support/legacy-owner'

test.skip(process.env.HANDBOOK_CAPTURE !== '1', 'Manual screenshots are only taken with HANDBOOK_CAPTURE=1')

type Lang = 'de' | 'en'
const LANGS: readonly Lang[] = ['de', 'en']

// Made-up demo data (the same people as the manual's other figures)
const ADMIN_PASSWORD = 'Ein Verwaltungs-Beispielsatz 2026'
const PERSON = { username: 'mira', displayName: 'Mira Beispiel', password: 'Ein langer Beispielsatz 2026' }

function outFile(lang: Lang, name: string): string {
  const dir = join(REPO_ROOT, 'docs', 'handbuch', lang, 'bilder')
  mkdirSync(dir, { recursive: true })
  return join(dir, `${name}.png`)
}

/** What a program on a PC in this language shows at its first start (the language comes from the system; the suite pins German unless told otherwise). */
async function showInLanguage(page: Page, lang: Lang): Promise<void> {
  // The manual shows the light look (the browser figures pin it the same way); the program otherwise follows the Windows colour mode
  await page.evaluate((value) => {
    localStorage.setItem('cv.language', value)
    localStorage.setItem('cv.theme', 'light')
  }, lang)
  await page.reload()
  await page.waitForLoadState('domcontentloaded')
}

/**
 * The page of the shell as one picture, as the manual describes it: the name, the claim, the card and the version below it. The window is 1024 px
 * wide (the narrowest the app supports) and as tall as the page needs, so nothing scrolls; the picture is cut to the column of 640 px, because the
 * page centres itself on the window height and a tall window only adds empty space on top. Device scale 2.
 */
async function shotPage(app: LaunchedApp, lang: Lang, name: string): Promise<void> {
  const page = app.page
  const session = await page.context().newCDPSession(page)
  const apply = (height: number) => session.send('Emulation.setDeviceMetricsOverride', { width: 1024, height, deviceScaleFactor: 2, mobile: false })
  const scrolls = () => page.evaluate(() => document.documentElement.scrollHeight - document.documentElement.clientHeight > 0)
  try {
    let height = 800
    await apply(height)
    // Fonts loaded
    await page.evaluate(async () => {
      await document.fonts.ready
    })
    if (await scrolls()) {
      // Growing the window grows the top space by half as much: the height that fits is twice the content height minus the 800 px used here
      const first = await page.evaluate(() => document.documentElement.scrollHeight)
      height = 2 * first - 800
      await apply(height)
      for (let attempt = 0; attempt < 12 && (await scrolls()); attempt++) {
        height = await page.evaluate(() => document.documentElement.scrollHeight)
        await apply(height)
      }
    }
    expect(await scrolls(), `${name}: the page still scrolls`).toBe(false)
    // Entrance animations over
    await page.evaluate(
      () =>
        new Promise<void>((done) => {
          requestAnimationFrame(() => requestAnimationFrame(() => done()))
        }),
    )
    // The release look of the version at the foot (see the header)
    await page.evaluate(() => {
      const version = document.querySelector('[data-testid="version"]')
      if (version?.textContent) version.textContent = version.textContent.replace(/\s*\(<\/>\)\s*$/, '')
    })
    // No blinking text caret in the picture (the browser figures hide it as well)
    await page.addStyleTag({ content: '* { caret-color: transparent !important }' })
    const clip = await page.evaluate(() => {
      const top = document.querySelector('.auth-page header')!.getBoundingClientRect().top
      const bottom = document.querySelector('.auth-page footer')!.getBoundingClientRect().bottom
      const y = Math.max(0, Math.floor(top - 48))
      return { x: Math.floor((document.documentElement.clientWidth - 640) / 2), y, width: 640, height: Math.ceil(bottom + 24 - y) }
    })
    // Straight from the DevTools protocol at the override's device scale of 2, so 2 image pixels per CSS pixel whatever the monitor's own scaling is
    const picture = await session.send('Page.captureScreenshot', { format: 'png', clip: { ...clip, scale: 1 }, captureBeyondViewport: false })
    writeFileSync(outFile(lang, name), Buffer.from(picture.data, 'base64'))
  } finally {
    await session.send('Emulation.clearDeviceMetricsOverride')
    await session.detach()
  }
}

/** Fills the whole setup form with the demo data; `withPerson` is false when the page has no section "Ihr Konto". */
async function fillSetup(page: Page, options: { displayName: boolean }): Promise<void> {
  await field(page, 'adminPassword').fill(ADMIN_PASSWORD)
  await field(page, 'adminRepeat').fill(ADMIN_PASSWORD)
  if (options.displayName) await field(page, 'displayName').fill(PERSON.displayName)
  await field(page, 'username').fill(PERSON.username)
  await field(page, 'password').fill(PERSON.password)
  await field(page, 'repeat').fill(PERSON.password)
}

for (const lang of LANGS) {
  test(`figure: the setup of the Windows program (${lang})`, async ({ desktop }) => {
    const app = await desktop.launch()
    const page = app.page
    await expect(page).toHaveURL(/\/setup$/)
    await showInLanguage(page, lang)
    await expect(page.getByTestId('desktop-setup')).toBeVisible()
    // A fresh install: two sections, no hint about existing data
    await expect(page.getByTestId('legacy-owner-hint')).toHaveCount(0)
    await expect(page.locator('#setup-person-title')).toBeVisible()
    await fillSetup(page, { displayName: true })
    await shotPage(app, lang, 'einrichtung-windows')
    expect(app.pageErrors).toEqual([])
  })

  test(`figure: the setup after an update from a version without sign-in (${lang})`, async ({ desktop }) => {
    // First start only creates the database; then the old version's owner account is put into it and the program starts again on that folder
    const first = await desktop.launch()
    await expect(first.page).toHaveURL(/\/setup$/)
    expect(await first.close()).toEqual([])
    seedLegacyOwner(desktop.dataDir, PERSON.displayName)

    const app = await desktop.launch()
    const page = app.page
    await expect(page).toHaveURL(/\/setup$/)
    await showInLanguage(page, lang)
    await expect(page.getByTestId('desktop-setup')).toBeVisible()
    // The page knows the former owner: the hint is there and the display name is already filled in
    await expect(page.getByTestId('legacy-owner-hint')).toBeVisible()
    await expect(field(page, 'displayName')).toHaveValue(PERSON.displayName)
    await fillSetup(page, { displayName: false })
    await shotPage(app, lang, 'einrichtung-windows-update')
    expect(app.pageErrors).toEqual([])
  })
}
