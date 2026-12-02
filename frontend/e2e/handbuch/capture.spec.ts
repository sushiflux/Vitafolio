import { mkdirSync } from 'node:fs'
import { dirname, resolve } from 'node:path'
import { fileURLToPath } from 'node:url'
import { deflateSync } from 'node:zlib'
import { expect, request as playwrightRequest, test } from '@playwright/test'
import type { APIRequestContext, Browser, BrowserContext, Locator, Page } from '@playwright/test'
import { dateIn } from '../labels'
import { contentDe } from '../../src/features/guide/content.de'
import { contentEn } from '../../src/features/guide/content.en'
import { field, HELPER_SEEN, settledLayout, totp } from '../support'

/**
 * Screenshot capture for the user manuals (docs/handbuch/de/bilder and docs/handbuch/en/bilder).
 *
 * This is NOT part of the normal suite: playwright.config.ts only runs it when HANDBOOK_CAPTURE=1 (and then runs nothing else).
 *
 * How it is run: against a FRESH test server with the built UI, in the Playwright browser container - exactly what
 * scripts/e2e.ps1 sets up. The runner starts the server and the browser container, then calls Playwright; this file only needs
 *   HANDBOOK_CAPTURE=1            (environment of the Playwright call; set before calling the runner it is inherited)
 *   PLAYWRIGHT_BASE_URL           (set by the runner)
 *   PLAYWRIGHT_WS_ENDPOINT        (set by the runner, optional)
 *   CV_SETUP_TOKEN               (set by the runner: the one-time setup code of the fresh server, if the server asks for one)
 * The server should run with APP_CHANNEL=release, so the version (sign-in page, About page) is a release version and not "-dev".
 *
 * What it does: one serial run. 1. Photographs the setup page of the still empty server in both languages. 2. Creates made-up
 * demo data through the API (the administrator, three person accounts, backups, a backup schedule, some activity). 3. For German
 * and then English: signs in as the demo person, fills the profile, cover letter, attachments and applications with made-up content
 * in the language of the manual, photographs the person's screens and dialogs (main window, settings, profile, cover letter,
 * tracker, attachments, AI), signs out, then signs in as the demo administrator (who only administers the app and has no
 * application data) and photographs the administration (accounts, settings, log, backups, updates, "What is new", "About").
 * 4. Last, the steps that change something (setting up two-factor sign-in for the demo person and removing it again, a failed
 * sign-in), so both languages see the same data.
 *
 * Three screens cannot show real data on a test server and get made-up answers instead: the update page (the test server has no
 * connection to the release list), the notes of a version ("What is new", the test server's version has no entry) and the sign-in page
 * of a server that has accounts but no administrator (the last administrator cannot be removed from the shared test server, so the one
 * answer that decides it, GET /api/bootstrap, is replaced by the real answer with setupRequired: true). All three are answered by the
 * browser (route mocks); nothing is sent to or stored on the server.
 *
 * The setup of the Windows program (figures einrichtung-windows and einrichtung-windows-update) exists only in the program itself and is
 * photographed by the native desktop suite: frontend/e2e-desktop/handbook-capture.spec.ts (run by scripts/e2e-desktop.ps1).
 *
 * Output: element or clip screenshots at device scale 2, light theme, 1280 x 800 window; the same file names in both folders.
 * The German UI feeds the German manual, the English UI the English one. Only made-up people ("Mira Beispiel" ...) appear;
 * machine-specific text (the backup folder) is replaced in the page before it is photographed.
 */

type Lang = 'de' | 'en'
const LANGS: readonly Lang[] = ['de', 'en']

const BASE_URL = process.env.PLAYWRIGHT_BASE_URL ?? 'http://127.0.0.1:5245'
const SETUP_CODE = process.env.CV_SETUP_TOKEN ?? process.env.E2E_SETUP_CODE
const HEADERS = { 'X-Cv-Request': '1' }
const HERE = dirname(fileURLToPath(import.meta.url))
const OUT_ROOT = resolve(HERE, '..', '..', '..', 'docs', 'handbuch')

interface Person {
  username: string
  displayName: string
  password: string
}

// The administrator only administers the app: it has no profile, letters or applications, so the manual's content screens belong to MIRA.
const ADMIN_DEMO: Person = { username: 'administrator', displayName: 'Administrator', password: 'Ein Verwaltungs-Beispielsatz 2026' }
const MIRA: Person = { username: 'mira', displayName: 'Mira Beispiel', password: 'Ein langer Beispielsatz 2026' }
const JONAS: Person = { username: 'jonas', displayName: 'Jonas Muster', password: 'Noch ein Beispielsatz 2026' }
const LENA: Person = { username: 'lena', displayName: 'Lena Probe', password: 'Dritter Beispielsatz 2026' }

// Other devices of the demo person, so the list of signed-in devices has something to show.
const EDGE_ON_WINDOWS =
  'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36 Edg/130.0.0.0'
const FIREFOX_ON_LINUX = 'Mozilla/5.0 (X11; Linux x86_64; rv:132.0) Gecko/20100101 Firefox/132.0'

test.describe.configure({ mode: 'serial' })
test.skip(process.env.HANDBOOK_CAPTURE !== '1', 'Manual screenshots are only taken with HANDBOOK_CAPTURE=1')

// ---- helpers ------------------------------------------------------------------------------------------------------------------

function outDir(lang: Lang): string {
  const dir = resolve(OUT_ROOT, lang, 'bilder')
  mkdirSync(dir, { recursive: true })
  return dir
}

async function apiContext(userAgent?: string): Promise<APIRequestContext> {
  return playwrightRequest.newContext({ baseURL: BASE_URL, extraHTTPHeaders: HEADERS, ...(userAgent ? { userAgent } : {}) })
}

async function signInApi(person: Person, userAgent?: string): Promise<APIRequestContext> {
  const api = await apiContext(userAgent)
  const response = await api.post('/api/auth/login', { data: { username: person.username, password: person.password } })
  expect(response.ok(), `sign-in of ${person.username} answered ${response.status()}`).toBe(true)
  return api
}

/** The initial password the administrator gives a new demo account; the person replaces it at once (the forced change of a first sign-in). */
const INITIAL_PASSWORD = 'erst-pw1'

/** Creates a person through the admin API and does the forced password change through the API, so the account has `person.password`. */
async function createPerson(admin: APIRequestContext, person: Person): Promise<{ id: string }> {
  const response = await admin.post('/api/admin/users', { data: { ...person, password: INITIAL_PASSWORD, role: 'user' } })
  expect(response.ok(), `creating ${person.username} answered ${response.status()}`).toBe(true)
  const created = (await response.json()) as { id: string }
  const api = await apiContext()
  try {
    const login = await api.post('/api/auth/login', { data: { username: person.username, password: INITIAL_PASSWORD } })
    expect(login.ok(), `first sign-in of ${person.username} answered ${login.status()}`).toBe(true)
    const change = await api.post('/api/account/password', { data: { currentPassword: INITIAL_PASSWORD, newPassword: person.password } })
    expect(change.ok(), `password change of ${person.username} answered ${change.status()}`).toBe(true)
  } finally {
    await api.dispose()
  }
  return created
}

/**
 * What the live helper has seen in a window: everything ("seen", the default: no introduction and no hints in the screenshots), only the
 * introduction ("intro-done": the hints of every page still come by themselves) or nothing ("fresh": a browser that was never here).
 */
type Helper = 'seen' | 'intro-done' | 'fresh'

/** A browser window in the manual's language, light theme, scale 2; signed in when an API session is given. */
async function openWindow(browser: Browser, lang: Lang, api?: APIRequestContext, helper: Helper = 'seen'): Promise<{ context: BrowserContext; page: Page }> {
  const context = await browser.newContext({
    baseURL: BASE_URL,
    locale: lang === 'de' ? 'de-DE' : 'en-GB',
    viewport: { width: 1280, height: 800 },
    deviceScaleFactor: 2,
    colorScheme: 'light',
    ...(api ? { storageState: await api.storageState() } : {}),
  })
  // The live helper counts as seen: no introduction and no hints in the screenshots (the manual shows the plain pages).
  const remembered = helper === 'seen' ? HELPER_SEEN : helper === 'intro-done' ? HELPER_SEEN.slice(0, 1) : []
  await context.addInitScript(
    ([language, ...seen]) => {
      localStorage.setItem('cv.language', language as string)
      localStorage.setItem('cv.theme', 'light')
      for (const entry of seen as { name: string; value: string }[]) localStorage.setItem(entry.name, entry.value)
    },
    [lang, ...remembered] as const,
  )
  // A step that cannot be done fails after 20 s with its own message instead of hanging until the end of the whole run
  context.setDefaultTimeout(20_000)
  return { context, page: await context.newPage() }
}

/** Fonts loaded, entrance animations over, pointer out of the way. */
async function settle(page: Page, keepPointer = false): Promise<void> {
  if (!keepPointer) await page.mouse.move(0, 0)
  await page.evaluate(async () => {
    await document.fonts.ready
  })
  await settledLayout(page)
}

/** Replaces text that belongs to this machine (the backup folder, the time zone name) by neutral demo text. */
async function scrub(page: Page): Promise<void> {
  await page.evaluate(() => {
    const set = (id: string, text: string) => {
      const element = document.querySelector(`[data-testid="${id}"]`)
      if (element) element.textContent = text
    }
    set('backup-directory', '/data/backups')
    set('backup-timezone', 'Europe/Berlin')
  })
}

/** A numbered badge with a frame around the part it explains (drawn over the page, nothing moves). */
async function mark(target: Locator, n: number, placement: 'corner' | 'above' = 'corner'): Promise<void> {
  await target.evaluate(
    (element, args) => {
      const box = element.getBoundingClientRect()
      const x = box.left + window.scrollX
      const y = box.top + window.scrollY
      const frame = document.createElement('div')
      frame.setAttribute('data-capture-mark', '')
      Object.assign(frame.style, {
        position: 'absolute',
        left: `${x - 3}px`,
        top: `${y - 3}px`,
        width: `${box.width + 6}px`,
        height: `${box.height + 6}px`,
        border: '2px solid #b8872a',
        borderRadius: '4px',
        boxSizing: 'border-box',
        pointerEvents: 'none',
        zIndex: '99998',
      })
      const badge = document.createElement('div')
      badge.setAttribute('data-capture-mark', '')
      badge.textContent = String(args.n)
      Object.assign(badge.style, {
        position: 'absolute',
        left: `${args.above ? x + box.width / 2 - 11 : Math.max(x - 8, 2)}px`,
        top: `${args.above ? y - 28 : Math.max(y - 8, 2)}px`,
        width: '22px',
        height: '22px',
        borderRadius: '11px',
        background: '#14213d',
        color: '#f3eee2',
        border: '2px solid #d9ae57',
        boxSizing: 'border-box',
        font: '700 12px/18px Inter, sans-serif',
        textAlign: 'center',
        pointerEvents: 'none',
        zIndex: '99999',
      })
      document.body.append(frame, badge)
    },
    { n, above: placement === 'above' },
  )
}

async function clearMarks(page: Page): Promise<void> {
  await page.evaluate(() => document.querySelectorAll('[data-capture-mark]').forEach((element) => element.remove()))
}

async function shot(target: Locator, lang: Lang, name: string): Promise<void> {
  await settle(target.page())
  await target.screenshot({ path: resolve(outDir(lang), `${name}.png`), animations: 'disabled', caret: 'hide' })
}

/** The whole window (only where the overall layout is the point). */
async function shotWindow(page: Page, lang: Lang, name: string): Promise<void> {
  await settle(page)
  await page.screenshot({ path: resolve(outDir(lang), `${name}.png`), animations: 'disabled', caret: 'hide' })
}

/** The picture of an auth page: from a little above the name to a little below the version, 640 px wide around the centred column (page coordinates = window coordinates, nothing scrolls). */
const AUTH_CLIP = () => {
  const top = document.querySelector('.auth-page header')!.getBoundingClientRect().top
  const bottom = document.querySelector('.auth-page footer')!.getBoundingClientRect().bottom
  const y = Math.max(0, Math.floor(top - 48))
  return { x: Math.floor((document.documentElement.clientWidth - 640) / 2), y, width: 640, height: Math.ceil(bottom + 24 - y) }
}

/**
 * A page of the shell for somebody who is not signed in (sign-in, second step, setup), as the manual describes it: the name, the claim, the card
 * and the version below it. The window is 1024 px wide (the narrowest the app supports) and as tall as the page needs, so nothing scrolls; the
 * picture is cut to the column (AUTH_CLIP), because the page centres itself on the window height and a tall window only adds empty space on top.
 */
async function shotAuthPage(page: Page, lang: Lang, name: string): Promise<void> {
  let height = 800
  await page.setViewportSize({ width: 1024, height })
  await settle(page)
  const scrolls = () => page.evaluate(() => document.documentElement.scrollHeight - document.documentElement.clientHeight > 0)
  if (await scrolls()) {
    // Growing the window grows the top space by half as much: the height that fits is twice the content height minus the 800 px used here
    const first = await page.evaluate(() => document.documentElement.scrollHeight)
    height = 2 * first - 800
    await page.setViewportSize({ width: 1024, height })
    for (let attempt = 0; attempt < 12 && (await scrolls()); attempt++) {
      height = await page.evaluate(() => document.documentElement.scrollHeight)
      await page.setViewportSize({ width: 1024, height })
    }
  }
  try {
    await settle(page)
    expect(await scrolls(), `${name}: the page still scrolls`).toBe(false)
    await page.screenshot({ path: resolve(outDir(lang), `${name}.png`), animations: 'disabled', caret: 'hide', clip: await page.evaluate(AUTH_CLIP) })
  } finally {
    await page.setViewportSize({ width: 1280, height: 800 })
  }
}

/**
 * The page area from the top of the main part down to the bottom of `last` (plus a margin), without the strip of the overlay scrollbar on the
 * right: for a page whose content is shorter than the window, or longer than the part the figure needs.
 */
async function shotMainUpTo(page: Page, lang: Lang, name: string, last: Locator, margin = 32): Promise<void> {
  await settle(page)
  await expect(last, `${name}: the end of the picture is not there`).toBeVisible()
  const main = await page.locator('main').boundingBox()
  const end = await last.boundingBox()
  const scroll = await page.evaluate(() => ({ x: window.scrollX, y: window.scrollY }))
  expect(main, `${name}: no main part`).not.toBeNull()
  expect(end, `${name}: no end`).not.toBeNull()
  await page.screenshot({
    path: resolve(outDir(lang), `${name}.png`),
    fullPage: true,
    animations: 'disabled',
    caret: 'hide',
    clip: { x: main!.x + scroll.x, y: main!.y + scroll.y, width: main!.width - 16, height: end!.y + end!.height - main!.y + margin },
  })
}

/** An element with some room around it (a detail that sits at the edge of its card). */
async function shotPadded(target: Locator, lang: Lang, name: string, pad = 16, padTop = pad): Promise<void> {
  const page = target.page()
  await settle(page)
  await expect(target, `${name}: the part to photograph is not there`).toBeVisible()
  const box = await target.boundingBox()
  const scroll = await page.evaluate(() => ({ x: window.scrollX, y: window.scrollY }))
  expect(box, `${name}: nothing to photograph`).not.toBeNull()
  await page.screenshot({
    path: resolve(outDir(lang), `${name}.png`),
    fullPage: true,
    animations: 'disabled',
    caret: 'hide',
    clip: { x: Math.max(0, box!.x + scroll.x - pad), y: Math.max(0, box!.y + scroll.y - padTop), width: box!.width + 2 * pad, height: box!.height + padTop + pad },
  })
}

/** The top part of an element (a long table): its width, at most `maxHeight` pixels, in page coordinates. */
async function shotTop(target: Locator, lang: Lang, name: string, maxHeight: number): Promise<void> {
  const page = target.page()
  await settle(page)
  await expect(target, `${name}: the part to photograph is not there`).toBeVisible()
  const box = await target.boundingBox()
  expect(box, `${name}: nothing to photograph`).not.toBeNull()
  const scroll = await page.evaluate(() => ({ x: window.scrollX, y: window.scrollY }))
  await page.screenshot({
    path: resolve(outDir(lang), `${name}.png`),
    fullPage: true,
    animations: 'disabled',
    caret: 'hide',
    clip: { x: box!.x + scroll.x, y: box!.y + scroll.y, width: box!.width, height: Math.min(box!.height, maxHeight) },
  })
}

/** An input of a form inside a dialog (the shared `field` helper wants a whole page). */
const inputIn = (scope: Locator, name: string) => scope.locator(`input[name="${name}"]`)

const cards = (page: Page) => page.locator('[role="tabpanel"] section.card')

/** Several neighbouring parts of one page as one picture: the smallest rectangle around them (page coordinates). */
async function shotUnion(targets: Locator[], lang: Lang, name: string, maxHeight = 1400, keepPointer = false): Promise<void> {
  const page = targets[0]!.page()
  await settle(page, keepPointer)
  const scroll = await page.evaluate(() => ({ x: window.scrollX, y: window.scrollY }))
  let left = Infinity
  let top = Infinity
  let right = -Infinity
  let bottom = -Infinity
  for (const target of targets) {
    await expect(target, `${name}: a part to photograph is not there`).toBeVisible()
    const box = await target.boundingBox()
    expect(box, `${name}: nothing to photograph`).not.toBeNull()
    left = Math.min(left, box!.x + scroll.x)
    top = Math.min(top, box!.y + scroll.y)
    right = Math.max(right, box!.x + box!.width + scroll.x)
    bottom = Math.max(bottom, box!.y + box!.height + scroll.y)
  }
  await page.screenshot({
    path: resolve(outDir(lang), `${name}.png`),
    fullPage: true,
    animations: 'disabled',
    caret: 'hide',
    clip: { x: left, y: top, width: right - left, height: Math.min(bottom - top, maxHeight) },
  })
}

/** The texts of the interface that the capture has to find, in both languages (the labels are the ones in de.json and en.json). */
const TEXT = {
  de: {
    discard: 'Verwerfen',
    addPosition: 'Station hinzufügen',
    jobTitle: 'Position / Berufsbezeichnung',
    employer: 'Arbeitgeber / Unternehmen',
    startDate: 'Beginn (Monat/Jahr)',
    gapShow: 'Details & Tipps anzeigen',
    wizardMode: 'Assistenten-Modus',
    wizardSteps: 'Schritt-für-Schritt-Assistent',
    options: 'Optionen',
    jsonResume: 'JSON Resume',
    importMode: 'Importieren',
    recipient: 'Empfänger',
    content: 'Briefinhalt',
    design: 'Design & Format',
    signature: 'Unterschrift & Signatur',
    sender: 'Absenderangaben',
    newApplication: 'Neue Bewerbung',
    applicationJobTitle: 'Stellenbezeichnung',
    applicationCompany: 'Unternehmen',
    applicationLocation: 'Standort / Remote',
    dossierTab: 'Bewerbungs-Dossier',
    applicationEdit: 'Bearbeiten',
    applicationEditTitle: 'Bewerbung bearbeiten',
    dossierView: 'Dossier ansehen',
    attachments: 'Anlagen & Zeugnisse',
    aiSettings: 'KI-Einstellungen',
    aiProvider: 'KI-Anbieter',
    aiModel: 'Modell',
    aiServer: 'KI-Zugang des Servers',
    whatsNew: 'Neuerungen dieser Version',
    adjust: 'Anpassen',
    takeSuggestion: 'Vorschlag übernehmen',
    resetAll: 'Alles vollständig',
    groupExperiences: 'Berufserfahrung',
    groupEducations: 'Ausbildung',
    contentTitle: 'Inhalt des Lebenslaufs',
    suggestionWord: 'Vorschlag',
    introTitle: /Willkommen bei/,
    roleAdmin: 'Administrator',
    roleLocked: 'Dieses Konto hat eigene Bewerbungsdaten und kann deshalb kein Administrator werden.',
  },
  en: {
    discard: 'Discard',
    addPosition: 'Add position',
    jobTitle: 'Position / Job title',
    employer: 'Employer / Company',
    startDate: 'Start (month/year)',
    gapShow: 'Show details & tips',
    wizardMode: 'Wizard mode',
    wizardSteps: 'Step-by-step wizard',
    options: 'Options',
    jsonResume: 'JSON Resume',
    importMode: 'Import',
    recipient: 'Recipient',
    content: 'Letter Content',
    design: 'Design & Format',
    signature: 'Signature',
    sender: 'Sender Information',
    newApplication: 'New Application',
    applicationJobTitle: 'Job Title',
    applicationCompany: 'Company',
    applicationLocation: 'Location / Remote',
    dossierTab: 'Application Dossier',
    applicationEdit: 'Edit',
    applicationEditTitle: 'Edit Application',
    dossierView: 'View Dossier',
    attachments: 'Attachments & certificates',
    aiSettings: 'AI Settings',
    aiProvider: 'AI Provider',
    aiModel: 'Model',
    aiServer: 'AI access of the server',
    whatsNew: 'What is new in this version',
    adjust: 'Adjust',
    takeSuggestion: 'Take suggestion',
    resetAll: 'Everything complete',
    groupExperiences: 'Work experience',
    groupEducations: 'Education',
    contentTitle: 'CV content',
    suggestionWord: 'suggestion',
    introTitle: /Welcome to/,
    roleAdmin: 'Administrator',
    roleLocked: 'This account has application data of its own and therefore cannot become an administrator.',
  },
} as const

/** Closes a dialog with Escape; a form with typed input asks first, and the capture answers "discard". */
async function closeDialog(page: Page, lang: Lang, dialog: Locator): Promise<void> {
  await page.keyboard.press('Escape')
  const question = page.getByRole('alertdialog')
  const asked = await question.waitFor({ state: 'visible', timeout: 800 }).then(
    () => true,
    () => false,
  )
  if (asked) await question.getByRole('button', { name: TEXT[lang].discard }).click()
  await expect(dialog).toBeHidden()
}

/** Runs `act` with a taller window (a long dialog does not fit into 800 pixels) and puts the usual size back. */
async function withTallWindow(page: Page, height: number, act: () => Promise<void>): Promise<void> {
  await page.setViewportSize({ width: 1280, height })
  try {
    await act()
  } finally {
    await page.setViewportSize({ width: 1280, height: 800 })
  }
}

// ---- made-up content of the profile, letter, attachments and applications ---------------------------------------------------------

function crc32(data: Buffer): number {
  let crc = 0xffffffff
  for (const byte of data) {
    crc ^= byte
    for (let bit = 0; bit < 8; bit++) crc = (crc >>> 1) ^ (0xedb88320 & -(crc & 1))
  }
  return (crc ^ 0xffffffff) >>> 0
}

function pngChunk(type: string, data: Buffer): Buffer {
  const length = Buffer.alloc(4)
  length.writeUInt32BE(data.length)
  const body = Buffer.concat([Buffer.from(type, 'ascii'), data])
  const crc = Buffer.alloc(4)
  crc.writeUInt32BE(crc32(body))
  return Buffer.concat([length, body, crc])
}

/** A small valid PNG (a soft grey gradient) - the stand-in for a scanned certificate in the demo attachments. */
function demoPng(width: number, height: number): Buffer {
  const stride = width * 3 + 1
  const rows = Buffer.alloc(stride * height)
  for (let y = 0; y < height; y++) {
    for (let x = 0; x < width; x++) {
      const shade = 225 + Math.round((y / height) * 25)
      const offset = y * stride + 1 + x * 3
      rows[offset] = shade
      rows[offset + 1] = shade
      rows[offset + 2] = shade + (x % 40 === 0 ? 0 : 4)
    }
  }
  const header = Buffer.alloc(13)
  header.writeUInt32BE(width, 0)
  header.writeUInt32BE(height, 4)
  header[8] = 8
  header[9] = 2
  return Buffer.concat([
    Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]),
    pngChunk('IHDR', header),
    pngChunk('IDAT', deflateSync(rows)),
    pngChunk('IEND', Buffer.alloc(0)),
  ])
}

interface DemoContent {
  bio: string
  professionalTitle: string
  experiences: { jobTitle: string; employer: string; employmentType: string; startDate: string; endDate: string | null; isCurrent: boolean; description: string }[]
  education: { degree: string; institution: string; startDate: string; endDate: string; grade: string }
  skills: { name: string; category: string; level: number }[]
  languages: { language: string; level: string }[]
  certificate: { title: string; issuer: string; issueDate: string }
  letter: { title: string; company: string; contact: string; street: string; city: string; subject: string; salutation: string; body: string; closing: string; note: string }
  attachments: { title: string; category: string }[]
  applications: { jobTitle: string; company: string; location: string; status: string; daysAgo: number | null }[]
}

const DEMO: Record<Lang, DemoContent> = {
  de: {
    bio: 'Teamleiterin Buchhaltung mit zehn Jahren Erfahrung in Monats- und Jahresabschlüssen. Ich arbeite genau, gern im Team und bringe Ruhe in volle Fristen.',
    professionalTitle: 'Teamleiterin Buchhaltung',
    experiences: [
      { jobTitle: 'Teamleiterin Buchhaltung', employer: 'Beispiel Handels GmbH', employmentType: 'Vollzeit', startDate: '2021-04', endDate: null, isCurrent: true, description: 'Leitung eines Teams von vier Personen\nMonats- und Jahresabschlüsse\nEinführung eines digitalen Belegflusses' },
      { jobTitle: 'Buchhalterin', employer: 'Muster Logistik AG', employmentType: 'Vollzeit', startDate: '2016-09', endDate: '2021-02', isCurrent: false, description: 'Kreditoren- und Debitorenbuchhaltung\nUmsatzsteuer-Voranmeldungen' },
    ],
    education: { degree: 'Ausbildung zur Bürokauffrau', institution: 'Berufskolleg Musterstadt', startDate: '2013-09', endDate: '2016-07', grade: '1,8' },
    skills: [
      { name: 'Buchführung', category: 'Fachkenntnisse', level: 4 },
      { name: 'Tabellenkalkulation', category: 'Fachkenntnisse', level: 4 },
      { name: 'Teamführung', category: 'Methoden', level: 3 },
    ],
    languages: [
      { language: 'Deutsch', level: 'native' },
      { language: 'Englisch', level: 'B2' },
    ],
    certificate: { title: 'Bilanzbuchhalterin (IHK)', issuer: 'IHK Musterstadt', issueDate: '2019-06' },
    letter: {
      title: 'Bewerbung Buchhalterin bei Beispiel GmbH',
      company: 'Beispiel GmbH',
      contact: 'Frau Dr. Schmidt',
      street: 'Hauptstraße 1',
      city: 'Beispielstadt',
      subject: 'Bewerbung als Buchhalterin',
      salutation: 'Sehr geehrte Frau Dr. Schmidt,',
      body: 'mit großem Interesse habe ich Ihre Stellenanzeige gelesen. Seit zehn Jahren arbeite ich in der Buchhaltung und leite heute ein Team von vier Personen.\n\nGern bringe ich meine Erfahrung bei Ihnen ein.',
      closing: 'Mit freundlichen Grüßen',
      note: 'Lebenslauf, Zeugnisse',
    },
    attachments: [
      { title: 'Arbeitszeugnis Muster Logistik AG', category: 'Zeugnis' },
      { title: 'Zeugnis Bilanzbuchhalterin (IHK)', category: 'Zertifikat' },
    ],
    applications: [
      { jobTitle: 'Buchhalterin', company: 'Beispiel GmbH', location: 'Beispielstadt', status: 'applied', daysAgo: 20 },
      { jobTitle: 'Controllerin', company: 'Muster Consulting AG', location: 'Musterstadt', status: 'interview', daysAgo: 9 },
      { jobTitle: 'Finanzbuchhalterin', company: 'Probe & Söhne KG', location: 'Remote', status: 'draft', daysAgo: null },
      { jobTitle: 'Sachbearbeiterin Rechnungswesen', company: 'Demo Versorgung AG', location: 'Beispielstadt', status: 'acknowledged', daysAgo: 6 },
      { jobTitle: 'Teamleitung Rechnungswesen', company: 'Demo Industrie AG', location: 'Musterstadt', status: 'rejected', daysAgo: 30 },
    ],
  },
  en: {
    bio: 'Head of accounting with ten years of experience in monthly and annual closings. I work precisely, enjoy teamwork and keep calm when deadlines pile up.',
    professionalTitle: 'Head of accounting',
    experiences: [
      { jobTitle: 'Head of accounting', employer: 'Example Trading Ltd', employmentType: 'Full-time', startDate: '2021-04', endDate: null, isCurrent: true, description: 'Leading a team of four people\nMonthly and annual closings\nIntroducing a digital document flow' },
      { jobTitle: 'Accountant', employer: 'Sample Logistics plc', employmentType: 'Full-time', startDate: '2016-09', endDate: '2021-02', isCurrent: false, description: 'Accounts payable and receivable\nVAT returns' },
    ],
    education: { degree: 'Office management apprenticeship', institution: 'Sample Vocational College', startDate: '2013-09', endDate: '2016-07', grade: '1.8' },
    skills: [
      { name: 'Bookkeeping', category: 'Professional skills', level: 4 },
      { name: 'Spreadsheets', category: 'Professional skills', level: 4 },
      { name: 'Team leadership', category: 'Methods', level: 3 },
    ],
    languages: [
      { language: 'German', level: 'native' },
      { language: 'English', level: 'B2' },
    ],
    certificate: { title: 'Certified accountant', issuer: 'Sample Chamber of Commerce', issueDate: '2019-06' },
    letter: {
      title: 'Application accountant at Example Ltd',
      company: 'Example Ltd',
      contact: 'Dr. Smith',
      street: '1 High Street',
      city: 'Exampleton',
      subject: 'Application as accountant',
      salutation: 'Dear Dr. Smith,',
      body: 'I read your job advertisement with great interest. I have worked in accounting for ten years and today lead a team of four people.\n\nI would be glad to bring my experience to your company.',
      closing: 'Sincerely,',
      note: 'CV, references',
    },
    attachments: [
      { title: 'Reference Sample Logistics plc', category: 'Zeugnis' },
      { title: 'Certificate accountant', category: 'Zertifikat' },
    ],
    applications: [
      { jobTitle: 'Accountant', company: 'Example Ltd', location: 'Exampleton', status: 'applied', daysAgo: 20 },
      { jobTitle: 'Controller', company: 'Sample Consulting plc', location: 'Sampletown', status: 'interview', daysAgo: 9 },
      { jobTitle: 'Financial accountant', company: 'Test & Sons', location: 'Remote', status: 'draft', daysAgo: null },
      { jobTitle: 'Accounts clerk', company: 'Demo Utilities plc', location: 'Exampleton', status: 'acknowledged', daysAgo: 6 },
      { jobTitle: 'Head of accounts', company: 'Demo Industries plc', location: 'Sampletown', status: 'rejected', daysAgo: 30 },
    ],
  },
}

async function expectOk(response: { ok(): boolean; status(): number }, what: string): Promise<void> {
  expect(response.ok(), `${what} answered ${response.status()}`).toBe(true)
}

/** Everything the profile holds as lists, with the ids needed to delete it again. */
interface ProfileLists {
  experiences: { id: string }[]
  educations: { id: string }[]
  skills: { id: string }[]
  languages: { id: string }[]
  certificates: { id: string }[]
  interests: { id: string }[]
  customSections: { id: string }[]
}

/**
 * Writes the made-up content of the profile, the cover letter, the attachments and the applications in the language of the
 * manual - first removing what an earlier language left, so both manuals show the same story in their own language.
 */
async function seedDemoContent(api: APIRequestContext, lang: Lang): Promise<void> {
  const demo = DEMO[lang]

  // Remove: applications first (they point at letters and attachments), then letters, attachments and the profile lists
  const applications = (await (await api.get('/api/applications')).json()) as { id: string }[]
  for (const item of applications) await expectOk(await api.delete(`/api/applications/${item.id}`), 'deleting an application')
  const letters = (await (await api.get('/api/cover-letters')).json()) as { id: string }[]
  for (const item of letters) await expectOk(await api.delete(`/api/cover-letters/${item.id}`), 'deleting a cover letter')
  const files = (await (await api.get('/api/attachments')).json()) as { id: string }[]
  for (const item of files) await expectOk(await api.delete(`/api/attachments/${item.id}`), 'deleting an attachment')
  const lists = (await (await api.get('/api/profile')).json()) as ProfileLists
  const areas: [string, { id: string }[]][] = [
    ['experiences', lists.experiences],
    ['educations', lists.educations],
    ['skills', lists.skills],
    ['languages', lists.languages],
    ['certificates', lists.certificates],
    ['interests', lists.interests],
    ['custom-sections', lists.customSections],
  ]
  for (const [path, items] of areas) for (const item of items) await expectOk(await api.delete(`/api/profile/${path}/${item.id}`), `deleting from ${path}`)

  // Profile
  await expectOk(
    await api.put('/api/profile', {
      data: {
        firstName: 'Mira',
        lastName: 'Beispiel',
        professionalTitle: demo.professionalTitle,
        email: 'mira@beispiel.example',
        phone: '+49 30 1234567',
        street: lang === 'de' ? 'Musterweg 12' : '12 Sample Road',
        postalCode: '12345',
        city: lang === 'de' ? 'Musterstadt' : 'Sampletown',
        country: lang === 'de' ? 'Deutschland' : 'Germany',
        bio: demo.bio,
      },
    }),
    'saving the personal data',
  )
  let order = 0
  for (const entry of demo.experiences) {
    await expectOk(
      await api.post('/api/profile/experiences', {
        data: { ...entry, city: lang === 'de' ? 'Musterstadt' : 'Sampletown', country: null, sortOrder: order++ },
      }),
      'adding a position',
    )
  }
  await expectOk(
    await api.post('/api/profile/educations', {
      data: { ...demo.education, fieldOfStudy: null, city: null, country: null, isCurrent: false, description: null, sortOrder: 0 },
    }),
    'adding an education',
  )
  order = 0
  for (const entry of demo.skills) await expectOk(await api.post('/api/profile/skills', { data: { ...entry, sortOrder: order++ } }), 'adding a skill')
  order = 0
  for (const entry of demo.languages) await expectOk(await api.post('/api/profile/languages', { data: { ...entry, sortOrder: order++ } }), 'adding a language')
  await expectOk(
    await api.post('/api/profile/certificates', {
      data: { ...demo.certificate, expiryDate: null, credentialUrl: null, credentialId: null, sortOrder: 0 },
    }),
    'adding a certificate',
  )

  // Cover letter
  const letter = demo.letter
  const created = await api.post('/api/cover-letters', {
    data: {
      title: letter.title,
      senderName: 'Mira Beispiel',
      senderStreet: lang === 'de' ? 'Musterweg 12' : '12 Sample Road',
      senderPostalCode: '12345',
      senderCity: lang === 'de' ? 'Musterstadt' : 'Sampletown',
      senderPhone: '+49 30 1234567',
      senderEmail: 'mira@beispiel.example',
      recipientCompany: letter.company,
      recipientDepartment: '',
      recipientContactPerson: letter.contact,
      recipientStreet: letter.street,
      recipientPostalCode: '54321',
      recipientCity: letter.city,
      recipientCountry: '',
      place: lang === 'de' ? 'Musterstadt' : 'Sampletown',
      date: lang === 'de' ? '06.11.2026' : 'November 6, 2026',
      subject: letter.subject,
      salutation: letter.salutation,
      body: letter.body,
      closing: letter.closing,
      signatureName: 'Mira Beispiel',
      attachmentsNote: letter.note,
      language: lang,
      font: 'Liberation Sans',
      accentColor: '#14213D',
    },
  })
  await expectOk(created, 'creating the cover letter')
  const letterId = ((await created.json()) as { id: string }).id

  // Attachments (images: a PDF would need a made-up PDF file as well)
  const attachmentIds: string[] = []
  for (const attachment of demo.attachments) {
    const uploaded = await api.post('/api/attachments', {
      multipart: { file: { name: lang === 'de' ? 'beispiel.png' : 'example.png', mimeType: 'image/png', buffer: demoPng(600, 800) }, title: attachment.title, category: attachment.category },
    })
    await expectOk(uploaded, 'uploading an attachment')
    attachmentIds.push(((await uploaded.json()) as { id: string }).id)
  }

  // Applications (the first one is "applied" for 20 days: a follow-up is due, and its dossier is frozen)
  for (const application of demo.applications) {
    const sent = application.daysAgo === null ? null : new Date(Date.now() - application.daysAgo * 86_400_000).toISOString()
    await expectOk(
      await api.post('/api/applications', {
        data: {
          jobTitle: application.jobTitle,
          company: application.company,
          location: application.location,
          status: application.status,
          appliedAt: application.status === 'draft' ? null : sent,
          coverLetterId: application === demo.applications[0] ? letterId : null,
          attachmentIds: application === demo.applications[0] ? attachmentIds : [],
          cvDesign: 'classic',
          cvLanguage: lang,
          includeCoverSheet: true,
        },
      }),
      'creating an application',
    )
  }
}

async function endSession(context: BrowserContext, api: APIRequestContext): Promise<void> {
  // Ends exactly this session, so the list of signed-in devices is the same in both languages.
  await context.request.post('/api/auth/logout', { headers: HEADERS })
  await context.close()
  await api.dispose()
}

// ---- 1. the setup page of the empty server -----------------------------------------------------------------------------------

test('setup page (empty server)', async ({ browser }) => {
  for (const lang of LANGS) {
    const { context, page } = await openWindow(browser, lang)
    const bootstrap = await (await page.request.get('/api/bootstrap')).json()
    expect(bootstrap.setupRequired, 'the capture needs a fresh server (empty database)').toBe(true)

    await page.goto('/setup')
    await expect(field(page, 'username')).toBeVisible()
    await field(page, 'username').fill(ADMIN_DEMO.username)
    await field(page, 'displayName').fill(ADMIN_DEMO.displayName)
    // The one-time setup code (only present when the server asks for it); shown as typed dots like the passwords
    const setupCode = field(page, 'setupToken')
    if ((await setupCode.count()) > 0 && SETUP_CODE) await setupCode.fill(SETUP_CODE)
    await field(page, 'password').fill(ADMIN_DEMO.password)
    await field(page, 'repeat').fill(ADMIN_DEMO.password)
    await shotAuthPage(page, lang, 'setup')
    await context.close()
  }
})

// ---- 2. made-up demo data ------------------------------------------------------------------------------------------------------

test('demo data: the administrator, three person accounts, backups, schedule, some activity', async () => {
  const anonymous = await apiContext()
  const admin = await apiContext(EDGE_ON_WINDOWS)
  const setup = await admin.post('/api/setup', {
    data: {
      username: ADMIN_DEMO.username,
      displayName: ADMIN_DEMO.displayName,
      password: ADMIN_DEMO.password,
      ...(SETUP_CODE ? { setupToken: SETUP_CODE.replaceAll('-', '').toLowerCase() } : {}),
    },
  })
  expect(setup.ok(), `setup answered ${setup.status()}`).toBe(true)
  const backup = async () => {
    const response = await admin.post('/api/admin/backups')
    // 409 = nothing changed since the last one: fine
    expect([201, 409]).toContain(response.status())
  }
  await backup()

  const create = (person: Person) => createPerson(admin, person)
  await create(MIRA)
  await create(JONAS)
  await backup()
  const lena = await create(LENA)
  const disable = await admin.patch(`/api/admin/users/${lena.id}`, { data: { disabled: true } })
  expect(disable.ok()).toBe(true)
  await backup()

  // Jonas: signs in once, has two-factor sign-in on. One wrong password in between (a "sign-in failed" entry in the log).
  const wrong = await anonymous.post('/api/auth/login', { data: { username: JONAS.username, password: 'nicht das Passwort' } })
  expect(wrong.status()).toBe(401)
  const jonas = await signInApi(JONAS, FIREFOX_ON_LINUX)
  const started = await jonas.post('/api/account/2fa/totp/setup')
  expect(started.ok()).toBe(true)
  const { secret } = (await started.json()) as { secret: string }
  const enabled = await jonas.post('/api/account/2fa/totp/enable', { data: { code: totp(secret), currentPassword: JONAS.password } })
  expect(enabled.ok(), `two-factor of jonas answered ${enabled.status()}`).toBe(true)
  await jonas.dispose()
  await backup()

  // A schedule that is easy to read: weekdays 02:00 and 18:00
  const settings = await admin.put('/api/admin/backups/settings', {
    data: {
      automaticEnabled: true,
      onStart: true,
      beforeShutdown: true,
      schedule: { kind: 'times', intervalHours: 6, times: ['02:00', '18:00'], weekdays: [1, 2, 3, 4, 5] },
      catchUpMissed: true,
      keepRecent: 20,
      keepDailyDays: 60,
    },
  })
  expect(settings.ok(), `backup settings answered ${settings.status()}`).toBe(true)

  // An uploaded backup: download one and upload it again
  const list = (await (await admin.get('/api/admin/backups')).json()) as { id: string }[]
  expect(list.length).toBeGreaterThan(0)
  const download = await admin.post(`/api/admin/backups/${list[0]!.id}/download`, { data: { password: ADMIN_DEMO.password } })
  expect(download.ok(), `download answered ${download.status()}`).toBe(true)
  const upload = await admin.post('/api/admin/backups/upload', {
    multipart: { file: { name: 'vitafolio-backup.db', mimeType: 'application/octet-stream', buffer: await download.body() }, password: ADMIN_DEMO.password },
  })
  expect(upload.ok(), `upload answered ${upload.status()}`).toBe(true)

  // Another device of the demo person (it stays signed in, so the list of devices has something to show), then this setup session ends
  await (await signInApi(MIRA, FIREFOX_ON_LINUX)).dispose()
  await admin.post('/api/auth/logout')
  await admin.dispose()
  await anonymous.dispose()
})

// ---- 3. the read-only screens, German first, then English ----------------------------------------------------------------------

for (const lang of LANGS) {
  test(`figures without changes (${lang})`, async ({ browser }) => {
    // Signed out: sign-in page and the second step
    {
      const { context, page } = await openWindow(browser, lang)
      await page.goto('/login')
      await field(page, 'username').fill(MIRA.username)
      await field(page, 'password').fill(MIRA.password)
      await shotAuthPage(page, lang, 'anmeldung')

      await field(page, 'username').fill(JONAS.username)
      await field(page, 'password').fill(JONAS.password)
      await page.locator('button[type="submit"]').click()
      await expect(field(page, 'code')).toBeVisible()
      await shotAuthPage(page, lang, 'anmeldung-code')
      await context.close()
    }

    // A server that has accounts but no administrator: the notice above the form (the one answer that decides it is replaced, see the header)
    {
      const { context, page } = await openWindow(browser, lang)
      const real = (await (await page.request.get('/api/bootstrap')).json()) as object
      await page.route('**/api/bootstrap', (route) =>
        route.fulfill({ json: { ...real, setupRequired: true, hasAccounts: true, setupTokenRequired: true, registrationOpen: false } }),
      )
      await page.goto('/login')
      await expect(page.getByTestId('login-no-admin')).toBeVisible()
      await field(page, 'username').fill(MIRA.username)
      await field(page, 'password').fill(MIRA.password)
      await shotAuthPage(page, lang, 'anmeldung-ohne-admin')
      await context.close()
    }

    // Signed in as the demo person: the application's own screens
    const api = await signInApi(MIRA, 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36')
    const { context, page } = await openWindow(browser, lang, api)
    const open = async (path: string) => {
      await page.goto(path)
      await expect(page.getByTestId('current-user')).toContainText(MIRA.displayName)
    }

    // Profile, letter, attachments and applications in the language of this manual (replaces what the other language left)
    await seedDemoContent(api, lang)
    const text = TEXT[lang]

    // The main window with numbered parts: the tree of the sidebar, own area, colour scheme switch, collapse button, About
    // (there is no page footer next to the sidebar)
    await open('/')
    await expect(page.getByTestId('open-about')).toBeVisible()
    await mark(page.locator('aside nav').first(), 1)
    await mark(page.getByTestId('current-user').locator('xpath=../..'), 2)
    await mark(page.locator('aside').getByRole('radiogroup'), 3)
    await mark(page.getByTestId('sidebar-collapse'), 4)
    await mark(page.getByTestId('open-about'), 5)
    await shotWindow(page, lang, 'hauptfenster')
    await clearMarks(page)

    // Personal settings: signed-in devices, appearance
    await open('/settings?tab=security')
    await expect(page.getByTestId('sessions-table')).toBeVisible()
    await expect(page.getByTestId('sessions-table').locator('tbody tr')).not.toHaveCount(0)
    await shot(cards(page).nth(2), lang, 'geraete')
    await open('/settings?tab=appearance')
    await shot(page.locator('[role="tabpanel"]'), lang, 'darstellung')

    // ---- Master profile (chapter 8) ----
    // Personal details and photo area
    await open('/profile?tab=personal')
    await expect(page.getByTestId('profile-content')).toBeVisible()
    await shotTop(page.getByTestId('profile-content'), lang, 'profil-persoenlich', 720)

    // A position in its entry window
    await open('/profile?tab=experiences')
    // A taller window: the dialog has to fit whole, without its own scrolling
    await withTallWindow(page, 1100, async () => {
      await page.getByRole('button', { name: text.addPosition }).click()
      const station = page.getByRole('dialog')
      await expect(station).toBeVisible()
      await page.getByLabel(text.jobTitle).fill(DEMO[lang].experiences[0]!.jobTitle)
      await page.getByLabel(text.employer).fill(DEMO[lang].experiences[0]!.employer)
      // The date field takes digits only and adds the separators of the language itself (03.2021 / 2021-03)
      const [startYear, startMonth] = DEMO[lang].experiences[0]!.startDate.split('-').map(Number)
      await page.getByLabel(text.startDate).fill(dateIn(lang).monthDigits(startYear!, startMonth!))
      await page.waitForTimeout(300)
      await shot(station, lang, 'profil-station')
      await closeDialog(page, lang, station)
    })

    // The gap analysis, opened
    await page.getByRole('button', { name: text.gapShow }).click()
    await shot(page.locator('div.notice-warning').first(), lang, 'luecken-analyse')

    // Wizard mode: the header and the five steps
    await open('/profile?tab=personal')
    await page.getByRole('button', { name: text.wizardMode }).click()
    await expect(page.getByRole('list', { name: text.wizardSteps })).toBeVisible()
    await shotUnion([page.locator('div.card.accent-start').first(), page.getByRole('list', { name: text.wizardSteps })], lang, 'assistent')

    // CV options (the preview itself is a PDF frame and not photographed)
    await open('/profile?tab=preview')
    await expect(page.getByRole('region', { name: text.options })).toBeVisible()
    // The preview loads in the background and shows a spinner on its button meanwhile: wait until the document is there and the work is done
    await expect(page.getByTestId('pdf-preview-frame')).toBeVisible()
    await expect(page.locator('[aria-busy="true"]')).toHaveCount(0)
    await shot(page.getByRole('region', { name: text.options }), lang, 'lebenslauf-optionen')

    // JSON Resume window, import side
    await open('/profile?tab=personal')
    await page.getByRole('button', { name: text.jsonResume }).click()
    const json = page.getByRole('dialog')
    await expect(json).toBeVisible()
    await json.getByRole('radio', { name: text.importMode }).click()
    await page.waitForTimeout(300)
    await shot(json, lang, 'json-resume')
    await closeDialog(page, lang, json)

    // ---- Cover letters (chapter 9) ----
    await open('/cover-letters')
    await page.getByRole('button', { name: DEMO[lang].letter.title, exact: true }).click()
    await expect(page.getByRole('region', { name: text.recipient })).toBeVisible()
    await shotUnion([page.getByRole('region', { name: text.recipient }), page.getByRole('region', { name: text.content })], lang, 'anschreiben-inhalt', 1500)
    await shotUnion(
      [page.getByRole('region', { name: text.design }), page.getByRole('region', { name: text.signature }), page.getByRole('region', { name: text.sender })],
      lang,
      'anschreiben-optionen',
    )

    // ---- Tracker, dossier, attachments (chapter 10) ----
    await open('/applications')
    await expect(page.getByRole('button', { name: DEMO[lang].applications[0]!.jobTitle, exact: true }).first()).toBeVisible()
    // The whole board: in the 1280 px window the columns stand 3 x 2, both rows belong to the picture
    await shot(page.locator('main > div').first(), lang, 'tracker-board')

    await page.getByRole('button', { name: DEMO[lang].applications[0]!.jobTitle, exact: true }).first().click()
    const details = page.getByRole('dialog')
    await expect(details).toBeVisible()
    await details.getByRole('tab', { name: text.dossierTab }).click()
    await page.waitForTimeout(300)
    await shot(details, lang, 'tracker-details')

    // The window to change an application (it looks like the one to create it, without the status) and the dossier preview with the bar
    // that says which version it shows (the first demo application is sent, so its filed version is shown first)
    await withTallWindow(page, 1700, async () => {
      await details.getByRole('button', { name: text.applicationEdit, exact: true }).click()
      const edit = page.getByRole('dialog', { name: text.applicationEditTitle })
      await expect(edit).toBeVisible()
      await page.waitForTimeout(300)
      await shot(edit, lang, 'tracker-bearbeiten')
      await closeDialog(page, lang, edit)
    })
    await details.getByRole('button', { name: text.dossierView, exact: true }).click()
    const dossier = page.getByRole('dialog').filter({ has: page.getByTestId('dossier-source') })
    await expect(dossier).toBeVisible()
    await expect(dossier.getByTestId('pdf-preview-frame')).toBeVisible()
    await expect(page.getByTestId('dossier-source').locator('.badge').first()).toBeVisible()
    await page.waitForTimeout(800)
    await shot(dossier, lang, 'dossier-ansicht')
    await closeDialog(page, lang, dossier)
    await closeDialog(page, lang, details)

    await page.getByRole('button', { name: text.attachments }).click()
    const files = page.getByRole('dialog')
    await expect(files).toBeVisible()
    await expect(files.getByText(DEMO[lang].attachments[0]!.title, { exact: true })).toBeVisible()
    await shot(files, lang, 'anlagen')
    await closeDialog(page, lang, files)

    await withTallWindow(page, 1700, async () => {
      await page.getByRole('button', { name: text.newApplication }).click()
      const create = page.getByRole('dialog')
      await expect(create).toBeVisible()
      await page.getByLabel(text.applicationJobTitle, { exact: false }).first().fill(lang === 'de' ? 'Buchhalterin' : 'Accountant')
      await page.getByLabel(text.applicationCompany, { exact: false }).first().fill(lang === 'de' ? 'Beispiel GmbH' : 'Example Ltd')
      await page.getByLabel(text.applicationLocation, { exact: false }).first().fill(lang === 'de' ? 'Beispielstadt' : 'Exampleton')
      await page.waitForTimeout(300)
      await shot(create, lang, 'tracker-neu')
      await closeDialog(page, lang, create)
    })

    // ---- AI help (chapter 11) ----
    await open('/')
    await page.getByRole('button', { name: text.aiSettings }).click()
    const ai = page.getByRole('dialog')
    await expect(ai).toBeVisible()
    await ai.getByLabel(text.aiProvider).selectOption('ollama')
    await ai.getByLabel(text.aiModel, { exact: true }).fill(lang === 'de' ? 'mein-modell' : 'my-model')
    await page.waitForTimeout(300)
    await shot(ai, lang, 'ki-einstellungen')
    await closeDialog(page, lang, ai)

    await open('/profile?tab=personal')
    await page.getByTestId('bio-ai-summary').click()
    const assistant = page.getByRole('dialog')
    await expect(assistant).toBeVisible()
    await page.waitForTimeout(300)
    await shot(assistant, lang, 'ki-assistent')
    await closeDialog(page, lang, assistant)

    // ---- The administrator: the app administration (an admin account has no application data, so these screens are its whole app) ----
    {
      const api = await signInApi(ADMIN_DEMO, 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36')
      const { context, page } = await openWindow(browser, lang, api)
      const open = async (path: string) => {
        await page.goto(path)
        await expect(page.getByTestId('current-user')).toContainText(ADMIN_DEMO.displayName)
      }

      // App administration: users (with the four row actions numbered), the create dialog, access switches, activity log
      await open('/admin?tab=users')
      const table = page.getByTestId('users-table')
      await expect(table.locator('tbody tr')).toHaveCount(4)
      // The sidebar of an administrator: the administration with its five sub-entries, no entries for application data
      await expect(page.locator('aside a[href^="/admin"]').first()).toBeVisible()
      await shot(page.locator('aside'), lang, 'seitenleiste-admin')
      // The row of a person (the administrator's own row has no delete button that works)
      const actions = table.locator('tbody tr', { hasText: MIRA.username }).getByRole('button')
      for (let index = 0; index < 4; index++) await mark(actions.nth(index), index + 1, 'above')
      await shot(page.locator('[role="tabpanel"]'), lang, 'benutzer')
      await clearMarks(page)

      // The role "Administrator" is locked for an account with application data (the demo person has some); the pointer stays on the option, so the reason shows
      await page.getByTestId(`edit-${MIRA.username}`).click()
      const roleDialog = page.getByRole('dialog')
      await expect(roleDialog).toBeVisible()
      const adminRole = roleDialog.getByRole('radio', { name: text.roleAdmin, exact: true })
      await expect(adminRole).toHaveAttribute('aria-disabled', 'true')
      await adminRole.hover()
      const reason = page.getByTestId('own-tip')
      await expect(reason).toHaveText(text.roleLocked)
      await shotUnion([roleDialog, reason], lang, 'benutzer-rolle-gesperrt', 1400, true)
      await page.mouse.move(0, 0)
      await closeDialog(page, lang, roleDialog)

      await page.getByTestId('create-user').click()
      const create = page.getByRole('dialog')
      await expect(create).toBeVisible()
      await inputIn(create, 'username').fill('lukas')
      await inputIn(create, 'displayName').fill('Lukas Demo')
      await inputIn(create, 'password').fill('Ein vierter Beispielsatz 2026')
      await inputIn(create, 'repeat').fill('Ein vierter Beispielsatz 2026')
      await page.waitForTimeout(400)
      await shot(create, lang, 'benutzer-anlegen')
      await page.keyboard.press('Escape')
      await expect(create).toBeHidden()

      // "My account" of the administrator: the page is called so instead of "Settings"
      await open('/settings')
      await expect(page.getByRole('heading', { level: 1, name: lang === 'de' ? 'Mein Konto' : 'My account' })).toBeVisible()
      await shot(page.locator('main'), lang, 'mein-konto-admin')

      await open('/admin?tab=settings')
      await shot(cards(page).first(), lang, 'admin-einstellungen')

      await open('/admin?tab=activity')
      await expect(page.getByTestId('activity-table').locator('tbody tr').first()).toBeVisible()
      // The top of the log, cut after the sixth row (never through a row)
      const logPanel = await page.locator('[role="tabpanel"]').boundingBox()
      const sixthRow = await page.getByTestId('activity-table').locator('tbody tr').nth(5).boundingBox()
      expect(logPanel, 'activity log: panel').not.toBeNull()
      expect(sixthRow, 'activity log: sixth row').not.toBeNull()
      await shotTop(page.locator('[role="tabpanel"]'), lang, 'aktivitaetsprotokoll', sixthRow!.y + sixthRow!.height - logPanel!.y)

      // Backups: schedule (numbered), week preview, list with the three buttons (numbered), restore dialog
      await open('/admin?tab=backups')
      await expect(page.getByTestId('week-preview')).toBeVisible()
      await expect(page.getByTestId('backup-table').locator('tbody tr').first()).toBeVisible()
      await scrub(page)
      const schedule = cards(page).nth(0)
      await mark(schedule.locator('div.bg-surface-2').first(), 1)
      await mark(schedule.getByRole('switch').nth(1).locator('xpath=ancestor::div[contains(@class,"flex-col")][1]'), 2, 'above')
      await mark(schedule.getByRole('radiogroup').first(), 3)
      await mark(schedule.getByRole('switch').nth(3).locator('xpath=ancestor::div[contains(@class,"justify-between")][1]'), 4, 'above')
      await mark(schedule.locator('input[name="keepRecent"]').locator('xpath=ancestor::div[contains(@class,"grid")][1]'), 5, 'above')
      await shot(schedule, lang, 'zeitplan')
      await clearMarks(page)

      await shot(cards(page).nth(1), lang, 'vorschau')

      const list = cards(page).nth(2)
      await mark(page.getByTestId('backup-now'), 1)
      await mark(page.getByTestId('download-current'), 2)
      await mark(page.getByTestId('upload-backup'), 3)
      await shot(list, lang, 'sicherungen')
      await clearMarks(page)

      await page.getByTestId('restore').first().click()
      const restore = page.getByRole('alertdialog')
      await expect(restore).toBeVisible()
      await inputIn(restore, 'reauthPassword').fill(ADMIN_DEMO.password)
      await page.waitForTimeout(400)
      await shot(restore, lang, 'wiederherstellen')
      await page.keyboard.press('Escape')
      await expect(restore).toBeHidden()

      await open('/admin?tab=settings')
      await shot(page.getByRole('region', { name: text.aiServer }), lang, 'ki-server')

      // ---- Updates, "What is new", About (chapters 16 and 17): invented answers for the two screens that need the internet / a changelog ----
      // The running version is the real one of this server; the offered one is invented and newer
      const running = (await (await page.request.get('/api/version')).json()) as { version: string; short: string }
      const status = {
        currentVersion: running.version,
        currentTag: running.short,
        currentChannel: 'release',
        host: 'server',
        state: 'available',
        hasUpdate: true,
        available: {
          tag: 'v2026.12.17',
          display: 'v2026.12.17.2.140',
          channel: 'release',
          htmlUrl: 'https://github.com/example/project/releases/tag/v2026.12.17',
          publishedAt: '2026-12-17T08:00:00Z',
          downloadSize: 118_000_000,
        },
        latestRelease: null,
        latestBeta: null,
        latestNightly: null,
        checkedAt: '2026-12-17T09:30:00Z',
        nextManualCheckAt: null,
        throttled: false,
        error: null,
        dockerImage: 'ghcr.io/example/project',
        channel: 'none',
        channelSaved: true,
        dockerTag: 'latest',
        autoCheck: 'startup',
        checkFailedManually: false,
        canInstall: false,
        install: { state: 'idle' },
      }
      const notes = {
        show: false,
        version: 'v2026.12.17.2.140',
        tag: 'v2026.12.17',
        language: lang,
        summary: null,
        lines: [
          { area: lang === 'de' ? 'Beispiele' : 'Examples', category: 'new', text: lang === 'de' ? 'Eine **Beispielfunktion** für das Handbuch.' : 'An **example feature** for the manual.', audience: 'all', maintenance: false },
          { area: lang === 'de' ? 'Beispiele' : 'Examples', category: 'fixed', text: lang === 'de' ? 'Ein Beispielfehler wurde behoben.' : 'An example bug was fixed.', audience: 'all', maintenance: false },
        ],
      }
      await context.route('**/api/updates/status', (route) => route.fulfill({ json: status }))
      await context.route('**/api/whats-new/current**', (route) => route.fulfill({ json: notes }))

      await open('/admin?tab=updates')
      await expect(page.getByTestId('admin-updates')).toBeVisible()
      await shot(page.getByTestId('admin-updates'), lang, 'updates')

      await open('/about')
      await expect(page.getByTestId('about')).toBeVisible()
      await expect(page.getByTestId('update-slot')).toBeVisible()
      await shot(page.getByTestId('update-slot'), lang, 'ueber')
      await page.getByTestId('about-whats-new').click()
      const news = page.getByRole('dialog')
      await expect(news).toBeVisible()
      await expect(news.getByText(lang === 'de' ? 'Ein Beispielfehler wurde behoben.' : 'An example bug was fixed.')).toBeVisible()
      await shot(news, lang, 'neuerungen')
      await page.keyboard.press('Escape')
      await expect(news).toBeHidden()
      await context.unroute('**/api/updates/status')
      await context.unroute('**/api/whats-new/current**')

      await endSession(context, api)
    }

    await endSession(context, api)
  })
}

// ---- 4. steps that change something (last, so both languages saw the same data above) -----------------------------------------

for (const lang of LANGS) {
  test(`figures with changes (${lang})`, async ({ browser }) => {
    // An error message with its Copy button: a wrong password
    {
      const { context, page } = await openWindow(browser, lang)
      await page.goto('/login')
      await field(page, 'username').fill(MIRA.username)
      await field(page, 'password').fill('das ist nicht das Passwort')
      await page.locator('button[type="submit"]').click()
      const notice = page.getByTestId('error-notice')
      await expect(notice).toBeVisible()
      await shot(notice, lang, 'fehlermeldung')
      await context.close()
    }

    // Two-factor setup of the demo administrator: QR code, recovery codes - then switched off again
    const api = await signInApi(MIRA)
    const { context, page } = await openWindow(browser, lang, api)
    await page.goto('/settings?tab=security')
    await expect(page.getByTestId('current-user')).toContainText(MIRA.displayName)
    await page.getByTestId('totp-start').click()
    const secret = (await page.getByTestId('totp-secret').innerText()).trim()
    await expect(page.getByRole('img', { name: /QR/ })).toBeVisible()
    await shot(cards(page).nth(1), lang, 'zwei-faktor-einrichten')

    // Turning two-factor on asks for the account password again (a stolen session alone must not bind the account to somebody else's app)
    await cards(page).nth(1).locator('input[name="currentPassword"]').fill(MIRA.password)
    await field(page, 'code').fill(totp(secret))
    await page.getByRole('button', { name: lang === 'de' ? 'Aktivieren' : 'Turn on' }).click()
    const codes = page.getByTestId('recovery-codes')
    await expect(codes).toBeVisible()
    await expect(codes.locator('li')).toHaveCount(10)
    const recoveryCode = (await codes.locator('li').first().innerText()).trim()
    await shot(cards(page).nth(1), lang, 'wiederherstellungscodes')
    await page.getByTestId('totp-done').click()

    const form = page.getByTestId('disable-2fa-form')
    await form.locator('input[name="password"]').fill(MIRA.password)
    await form.locator('input[name="code"]').fill(recoveryCode)
    await page.getByTestId('disable-2fa').click()
    await expect(page.getByTestId('totp-start')).toBeVisible()

    await endSession(context, api)
  })
}

// ---- 5. the guide, the live helper, the export and the CV content ---------------------------------------------------------------
// A brand-new person account (made by the administrator for each language and removed again) shows the empty overview, the introduction
// and the guide from its start; the demo person shows the rest. Last in the run: the people of the figures above stay as they were.

/** A choice card of the guide: its label is clicked (the input itself is not a target). */
const pick = (page: Page, role: 'radio' | 'checkbox', name: string | RegExp) => page.locator('label', { has: page.getByRole(role, { name }) }).click()

/**
 * A longer career for the demo person, only for the figures of the CV content: stations and schools of earlier years, so that the rules of the
 * app (ContentSuggestionRules) have something to shorten and to leave out - the oldest station ended more than ten years ago and has three newer
 * ones, the school lies below the highest degree and ended long before it. Replaces the stations and educations of the shared demo content.
 */
const EARLIER_CAREER = {
  de: {
    experiences: [
      { jobTitle: 'Buchhalterin', employer: 'Demo Treuhand GmbH', employmentType: 'Vollzeit', startDate: '2014-07', endDate: '2016-08', isCurrent: false, description: 'Finanzbuchhaltung für Mandanten\nLohnbuchhaltung' },
      { jobTitle: 'Sachbearbeiterin', employer: 'Probe Büroservice KG', employmentType: 'Vollzeit', startDate: '2011-09', endDate: '2014-06', isCurrent: false, description: 'Rechnungsprüfung\nAblage und Korrespondenz' },
    ],
    educations: [
      { degree: 'Realschulabschluss', institution: 'Realschule Musterstadt', startDate: '2002-09', endDate: '2008-06', grade: '2,3' },
      { degree: 'Ausbildung zur Bürokauffrau', institution: 'Berufskolleg Musterstadt', startDate: '2008-09', endDate: '2011-07', grade: '1,8' },
    ],
  },
  en: {
    experiences: [
      { jobTitle: 'Accountant', employer: 'Sample Trust Ltd', employmentType: 'Full-time', startDate: '2014-07', endDate: '2016-08', isCurrent: false, description: 'Financial accounting for clients\nPayroll' },
      { jobTitle: 'Clerk', employer: 'Sample Office Services Ltd', employmentType: 'Full-time', startDate: '2011-09', endDate: '2014-06', isCurrent: false, description: 'Invoice checking\nFiling and correspondence' },
    ],
    educations: [
      { degree: 'Secondary school certificate', institution: 'Sample Secondary School', startDate: '2002-09', endDate: '2008-06', grade: '2.3' },
      { degree: 'Office management apprenticeship', institution: 'Sample Vocational College', startDate: '2008-09', endDate: '2011-07', grade: '1.8' },
    ],
  },
} as const

async function seedEarlierCareer(api: APIRequestContext, lang: Lang): Promise<void> {
  const lists = (await (await api.get('/api/profile')).json()) as ProfileLists
  for (const item of lists.experiences) await expectOk(await api.delete(`/api/profile/experiences/${item.id}`), 'deleting a station')
  for (const item of lists.educations) await expectOk(await api.delete(`/api/profile/educations/${item.id}`), 'deleting an education')
  const city = lang === 'de' ? 'Musterstadt' : 'Sampletown'
  const stations = [...DEMO[lang].experiences, ...EARLIER_CAREER[lang].experiences]
  for (const [index, entry] of stations.entries()) {
    await expectOk(await api.post('/api/profile/experiences', { data: { ...entry, city, country: null, sortOrder: index } }), 'adding a station')
  }
  for (const [index, entry] of EARLIER_CAREER[lang].educations.entries()) {
    await expectOk(
      await api.post('/api/profile/educations', { data: { ...entry, fieldOfStudy: null, city: null, country: null, isCurrent: false, description: null, sortOrder: index } }),
      'adding an education',
    )
  }
}

const NINA: Person = { username: 'nina', displayName: 'Nina Muster', password: 'Ein frischer Beispielsatz 2026' }
const GUIDE = { de: contentDe, en: contentEn } as const

for (const lang of LANGS) {
  test(`figures of the guide, the live helper, the export and the CV content (${lang})`, async ({ browser }) => {
    const text = TEXT[lang]
    const guide = GUIDE[lang]
    const admin = await signInApi(ADMIN_DEMO)
    const nina = await createPerson(admin, NINA)
    const ninaApi = await signInApi(NINA)
    const miraApi = await signInApi(MIRA)
    try {
      // ---- the new account: the introduction at the very first start (nothing seen yet) ----
      {
        const { context, page } = await openWindow(browser, lang, ninaApi, 'fresh')
        await page.goto('/')
        const intro = page.getByRole('dialog', { name: text.introTitle })
        await expect(intro).toBeVisible({ timeout: 10_000 })
        await shot(intro, lang, 'einfuehrung')
        await context.close()
      }

      // ---- the new account: the empty overview and the guide ----
      {
        const { context, page } = await openWindow(browser, lang, ninaApi)
        await page.goto('/')
        await expect(page.getByTestId('current-user')).toContainText(NINA.displayName)
        await expect(page.getByTestId('getting-started')).toBeVisible()
        await shotWindow(page, lang, 'uebersicht-leer')

        // A window tall enough for the question: the page does not scroll, so no scrollbar is in the picture
        await page.setViewportSize({ width: 1280, height: 1000 })
        await page.goto('/guide')
        await expect(page.getByTestId('guide-intro')).toBeVisible()
        await shotMainUpTo(page, lang, 'ratgeber-start', page.getByTestId('guide-intro'))

        await page.getByTestId('guide-start').click()
        await pick(page, 'radio', new RegExp(guide.wizard.situation.options.working.label))
        await page.getByTestId('guide-next').click()
        await expect(page.getByTestId('guide-question')).toHaveText(guide.wizard.years.title.working)
        await pick(page, 'radio', guide.wizard.years.choices.from5)
        await shotMainUpTo(page, lang, 'ratgeber-frage', page.getByTestId('guide-wizard'))

        await page.getByTestId('guide-next').click()
        await pick(page, 'radio', new RegExp(guide.wizard.plan.options.same_field.label))
        await page.getByTestId('guide-next').click()
        await pick(page, 'checkbox', new RegExp(guide.wizard.explain.options.gap.label))
        await page.getByTestId('guide-next').click()
        await pick(page, 'radio', new RegExp(guide.wizard.region.options.de.label))
        await page.getByTestId('guide-next').click()
        await expect(page.getByTestId('guide-plan')).toBeVisible()
        // The top of the plan: the answers, the note and the first block, cut after a whole block
        await shotMainUpTo(page, lang, 'ratgeber-plan', page.locator('[data-testid^="guide-block-"]').nth(0), 12)
        await context.close()
      }

      // ---- the demo person: export, preview content, CV content of an application ----
      await seedDemoContent(miraApi, lang)
      await seedEarlierCareer(miraApi, lang)
      {
        const { context, page } = await openWindow(browser, lang, miraApi)
        await page.setViewportSize({ width: 1280, height: 1000 })
        await page.goto('/export')
        const rows = page.locator('[data-testid="export-table"] tbody tr')
        await expect(rows).toHaveCount(DEMO[lang].applications.length)
        for (let index = 0; index < 3; index++) await rows.nth(index).locator('input[type="checkbox"]').check()
        await expect(page.getByTestId('export-bulk')).toBeEnabled()
        await shotMainUpTo(page, lang, 'export-seite', page.getByTestId('export-table').locator('xpath=ancestor::div[contains(@class,"card")][1]'))

        await page.goto('/profile?tab=preview')
        // The summary line and the list of the shortened and left-out entries with their reasons (the list is open by itself)
        const listed = page.getByTestId('preview-content').locator('li')
        await expect(listed).toHaveCount(2)
        await shot(page.getByTestId('preview-content'), lang, 'vorschau-inhalt')

        await page.goto('/applications')
        await expect(page.getByRole('button', { name: DEMO[lang].applications[0]!.jobTitle, exact: true }).first()).toBeVisible()
        // A tall window: the dialog "CV content" is long and has to fit whole
        await withTallWindow(page, 2300, async () => {
          await page.getByRole('button', { name: text.newApplication }).click()
          const form = page.getByRole('dialog')
          await expect(form).toBeVisible()
          await expect(page.getByTestId('cv-content-summary')).toContainText(text.suggestionWord)
          const row = page.getByTestId('cv-content-summary').locator('xpath=ancestor::div[contains(@class,"border-t")][1]')
          // From the divider line above the row (nothing of the field above), an even small margin on the other three sides
          await shotPadded(row, lang, 'vorschlag-zeile', 16, 0)

          await form.getByRole('button', { name: text.adjust, exact: true }).click()
          const content = page.getByRole('dialog', { name: text.contentTitle })
          await expect(content).toBeVisible()
          await expect(content.getByTestId('checklist-cv')).toBeVisible()
          // After "take the suggestion" the old entries stand on short / leave out and "everything complete" can be used
          await content.getByRole('button', { name: text.takeSuggestion }).click()
          await expect(content.getByRole('button', { name: text.resetAll })).toBeEnabled()
          // The window in two pictures, both with the width of the window: the top part (with the close notch) down to the end of the card
          // "what belongs in this application", and the two cards "work experience" and "education" on their own
          const checklist = content.locator('section[aria-labelledby="cv-checklist-title"]')
          const experiences = content.locator('section').filter({ has: page.getByRole('heading', { name: text.groupExperiences, exact: true }) })
          const educations = content.locator('section').filter({ has: page.getByRole('heading', { name: text.groupEducations, exact: true }) })
          await settle(page)
          const windowBox = await content.boundingBox()
          const checklistBox = await checklist.boundingBox()
          const experiencesBox = await experiences.boundingBox()
          const educationsBox = await educations.boundingBox()
          const offset = await page.evaluate(() => ({ x: window.scrollX, y: window.scrollY }))
          expect(windowBox, 'CV content: no window').not.toBeNull()
          expect(checklistBox, 'CV content: no checklist').not.toBeNull()
          expect(experiencesBox, 'CV content: no work experience').not.toBeNull()
          expect(educationsBox, 'CV content: no education').not.toBeNull()
          const margin = 16
          const part = async (name: string, top: number, bottom: number) =>
            page.screenshot({
              path: resolve(outDir(lang), `${name}.png`),
              fullPage: true,
              animations: 'disabled',
              caret: 'hide',
              clip: { x: windowBox!.x + offset.x, y: top + offset.y, width: windowBox!.width, height: bottom - top },
            })
          await part('lebenslauf-inhalt', windowBox!.y, checklistBox!.y + checklistBox!.height + margin)
          await part('lebenslauf-auswahl', experiencesBox!.y - margin, educationsBox!.y + educationsBox!.height + margin)
        })
        await context.close()
      }

      // ---- the demo person: a page hint of the live helper (the introduction is done, the hints of the overview still come by themselves) ----
      {
        const { context, page } = await openWindow(browser, lang, miraApi, 'intro-done')
        await page.goto('/')
        await expect(page.getByTestId('hint-card')).toBeVisible({ timeout: 10_000 })
        await expect(page.getByTestId('hint-spot')).toBeVisible()
        await shotWindow(page, lang, 'hinweiskarte')
        await context.close()
      }
    } finally {
      await ninaApi.dispose()
      await miraApi.dispose()
      await admin.delete(`/api/admin/users/${nina.id}`)
      await admin.dispose()
    }
  })
}
