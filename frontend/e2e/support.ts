import { createHmac } from 'node:crypto'
import { mkdtempSync, readFileSync, rmSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { expect, request as playwrightRequest } from '@playwright/test'
import type { APIRequestContext, Browser, BrowserContext, Download, Locator, Page, Route } from '@playwright/test'

/** An account of the shared E2E instance that the setup test signs in and saves a session for. */
export interface SharedAccount {
  username: string
  displayName: string
  password: string
}

/**
 * The first account of the E2E instance (created by the setup test): the administrator. An admin account only administers the
 * app (accounts, settings, backups, updates, activity log, its own "Mein Konto" page) and has no application data: every content
 * page leads to /admin and every content endpoint answers 403 `auth.admin_no_content`. The suite runs serially and every test
 * leaves the account as it found it. Its saved session is the default of the `chromium` project ({@link ADMIN_STATE}).
 */
export const ADMIN: SharedAccount = {
  username: 'e2e-admin',
  displayName: 'E2E Admin',
  password: 'correct horse battery staple e2e',
}

/**
 * The shared person account (role `user`), created by the setup test through the admin API. Specs that need application data on the
 * shared session (the overview, the sidebar of a person ...) run with {@link PERSON_STATE}; most content specs use the `member`
 * fixture, which creates an account of its own per test.
 */
export const PERSON: SharedAccount = {
  username: 'e2e-person',
  displayName: 'E2E Person',
  password: 'another correct horse battery staple',
}

/** The sessions the setup test saves (git-ignored folder): the administrator's is the default, a spec asks for the person's. */
export const ADMIN_STATE = 'e2e/.auth/admin.json'
export const PERSON_STATE = 'e2e/.auth/person.json'

/** Fields are found by their name and buttons by their type, so the helpers work in every language the suite runs in. */
export const field = (page: Page, name: string) => page.locator(`input[name="${name}"]`)

export async function signIn(page: Page, password: string = ADMIN.password, username: string = ADMIN.username) {
  await page.goto('/login')
  await field(page, 'username').fill(username)
  await field(page, 'password').fill(password)
  await page.locator('button[type="submit"]').click()
}

/** Signs in through the sign-in page as `who` (the administrator unless told otherwise) and waits for the app. */
export async function signInComplete(page: Page, who: SharedAccount = ADMIN) {
  await signIn(page, who.password, who.username)
  await expect(page.getByTestId('current-user')).toContainText(who.displayName)
}

/**
 * Opens a page of the signed-in app with the session saved by the setup test (no new sign-in). `who` names the account that
 * session belongs to: the administrator by default, {@link PERSON} for a spec that runs with {@link PERSON_STATE}.
 */
export async function openApp(page: Page, path = '/', who: Pick<SharedAccount, 'displayName'> = ADMIN) {
  await page.goto(path)
  await expect(page.getByTestId('current-user')).toContainText(who.displayName)
}

/** A browser window with a saved session of the shared instance (German, 1280 px unless told otherwise); close the context afterwards. */
export async function savedSessionContext(browser: Browser, state: string, viewport = { width: 1280, height: 800 }): Promise<BrowserContext> {
  return browser.newContext({ storageState: state, locale: 'de-DE', viewport })
}

/** For tests that sign in or out themselves: an empty browser, so the saved session stays untouched. */
/**
 * Lets every PUT to the addresses matching `glob` fail with a server error ("database locked"), until the returned function is
 * called. For the forms that save by themselves: what happens to the input while the server does not take it.
 */
export async function failPuts(page: Page, glob: string): Promise<() => Promise<void>> {
  const handler = (route: Route) =>
    route.request().method() === 'PUT'
      ? route.fulfill({ status: 500, contentType: 'application/json', body: JSON.stringify({ status: 500, code: 'internal', detail: 'Datenbank gesperrt' }) })
      : route.fallback()
  await page.route(glob, handler)
  return () => page.unroute(glob, handler)
}

// ---- the live helper ---------------------------------------------------------------------------------------------------------------
// A browser that has never seen the introduction opens it by itself, and a first visit opens the hints of a page: that would cover the
// page in every test with a fresh window, and in every manual screenshot. So every window of the suite starts as one that has seen it
// all. Only e2e/live-helper.spec.ts forgets this on purpose. The names are those of src/features/live-helper/storage.ts.

const INTRO_KEY = 'cv.helper.intro'
const HINTS_KEY = 'cv.helper.hints'
const ALL_SCREENS = '*'

/** The local storage entries of a browser that has seen the introduction and the hints of every screen. */
export const HELPER_SEEN = [
  { name: INTRO_KEY, value: '1' },
  { name: HINTS_KEY, value: JSON.stringify({ [ALL_SCREENS]: true }) },
]

/** The address the suite runs against: storage belongs to one origin, so the entries above are saved for exactly this one. */
const BASE_ORIGIN = new URL(process.env.PLAYWRIGHT_BASE_URL ?? 'http://127.0.0.1:5245').origin

/** Marks the live helper as seen in a window (or a whole context) before any page script runs; for windows created without {@link SIGNED_OUT}. */
export async function markHelperSeen(target: Page | BrowserContext): Promise<void> {
  await target.addInitScript(
    ([intro, hints]) => {
      localStorage.setItem(intro!.name, intro!.value)
      localStorage.setItem(hints!.name, hints!.value)
    },
    HELPER_SEEN,
  )
}

/**
 * Sets what the live helper has seen in the open page; the next load behaves accordingly. Nothing at all (the default) is the very first
 * start of a browser: the introduction opens by itself. "introDone" keeps the introduction away, "seen" names the screens whose hints
 * count as seen already (all others show theirs on the first visit).
 */
export async function setHelperState(page: Page, state: { introDone?: boolean; seen?: readonly string[] } = {}): Promise<void> {
  await page.evaluate(
    ([intro, hints, introDone, seen]) => {
      if (introDone) localStorage.setItem(intro as string, '1')
      else localStorage.removeItem(intro as string)
      if ((seen as string[]).length > 0) localStorage.setItem(hints as string, JSON.stringify(Object.fromEntries((seen as string[]).map((screen) => [screen, true]))))
      else localStorage.removeItem(hints as string)
    },
    [INTRO_KEY, HINTS_KEY, state.introDone ?? false, [...(state.seen ?? [])]] as const,
  )
}

/** No session, no cookies - and the live helper already seen (see above), so a fresh window shows the page and not the introduction. */
export const SIGNED_OUT = { cookies: [], origins: [{ origin: BASE_ORIGIN, localStorage: HELPER_SEEN }] }

export async function signOut(page: Page) {
  await page.getByTestId('sign-out').click()
  await expect(page).toHaveURL(/\/login$/)
}

/** RFC 6238 TOTP (SHA-1, 6 digits, 30 s) - what an authenticator app computes from the shared key. */
export function totp(secret: string, offsetSteps = 0): string {
  const key = base32Decode(secret.replace(/\s+/g, '').toUpperCase())
  const counter = Math.floor(Date.now() / 1000 / 30) + offsetSteps
  const message = Buffer.alloc(8)
  message.writeBigUInt64BE(BigInt(counter))
  const hmac = createHmac('sha1', key).update(message).digest()
  const offset = hmac[hmac.length - 1]! & 0x0f
  const binary = (hmac.readUInt32BE(offset) & 0x7fffffff) % 1_000_000
  return binary.toString().padStart(6, '0')
}

function base32Decode(input: string): Buffer {
  const alphabet = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567'
  let bits = ''
  for (const char of input.replace(/=+$/, '')) {
    const value = alphabet.indexOf(char)
    if (value < 0) throw new Error(`Invalid base32 character: ${char}`)
    bits += value.toString(2).padStart(5, '0')
  }
  const bytes: number[] = []
  for (let i = 0; i + 8 <= bits.length; i += 8) bytes.push(parseInt(bits.slice(i, i + 8), 2))
  return Buffer.from(bytes)
}

/** Puts the page into a theme before anything renders ("light" or "dark"). */
export async function useTheme(page: Page, theme: 'light' | 'dark') {
  await page.addInitScript((value) => localStorage.setItem('cv.theme', value), theme)
}

/**
 * Lets the pages of a window read and write the clipboard. Only Chromium has these permissions to grant (Firefox and WebKit refuse the
 * names); there a test cannot read what the page copied, see {@link clipboardText}.
 */
export async function allowClipboard(context: BrowserContext, browserName: string): Promise<void> {
  if (browserName === 'chromium') await context.grantPermissions(['clipboard-read', 'clipboard-write'])
}

/** What the page put on the clipboard, or null in a browser that does not let a test read it (Firefox, WebKit). */
export async function clipboardText(page: Page, browserName: string): Promise<string | null> {
  return browserName === 'chromium' ? page.evaluate(() => navigator.clipboard.readText()) : null
}

/** WCAG 2.x contrast ratio between two CSS colours, computed in the page (any colour syntax, via a canvas). */
export async function contrastBetween(page: Page, foreground: string, background: string): Promise<number> {
  return page.evaluate(
    ([fg, bg]) => {
      const toRgb = (color: string) => {
        const canvas = document.createElement('canvas')
        canvas.width = canvas.height = 1
        const context = canvas.getContext('2d')!
        context.fillStyle = color
        context.fillRect(0, 0, 1, 1)
        const [r, g, b] = context.getImageData(0, 0, 1, 1).data
        return [r!, g!, b!]
      }
      const channel = (value: number) => {
        const s = value / 255
        return s <= 0.03928 ? s / 12.92 : ((s + 0.055) / 1.055) ** 2.4
      }
      const luminance = ([r, g, b]: number[]) => 0.2126 * channel(r!) + 0.7152 * channel(g!) + 0.0722 * channel(b!)
      const l1 = luminance(toRgb(fg!))
      const l2 = luminance(toRgb(bg!))
      return (Math.max(l1, l2) + 0.05) / (Math.min(l1, l2) + 0.05)
    },
    [foreground, background] as const,
  )
}

/** The computed value of a design token on <html>. */
export function token(page: Page, name: string): Promise<string> {
  return page.evaluate((property) => getComputedStyle(document.documentElement).getPropertyValue(property).trim(), `--${name}`)
}

/** Waits up to `timeout` ms for the locator to be visible; false instead of an error when it is not. */
export async function appears(locator: Locator, timeout = 3_000): Promise<boolean> {
  return locator.waitFor({ state: 'visible', timeout }).then(
    () => true,
    () => false,
  )
}

/**
 * Position and size of everything a user looks at (cards, headings, labels, fields, buttons, links) plus the usable page
 * width, which changes when a scrollbar appears. Two snapshots are equal exactly when nothing moved, grew or shrank. The
 * messages themselves are not listed: they may change - the things around them may not.
 */
export async function layoutSnapshot(page: Page): Promise<Record<string, string>> {
  return page.evaluate(() => {
    const snapshot: Record<string, string> = { 'page width': String(document.documentElement.clientWidth) }
    const seen: Record<string, number> = {}
    const round = (value: number) => Math.round(value * 10) / 10
    // How far the page and every area around the element (a window that scrolls inside itself) is scrolled: a position counts in the content, so
    // scrolling something into view never looks like a layout change.
    const scrolledBy = (element: Element) => {
      let total = 0
      for (let node = element.parentElement; node; node = node.parentElement) total += node.scrollTop
      return total
    }
    for (const element of document.querySelectorAll('section, h1, h2, label, input, select, textarea, button, a[href]')) {
      const box = element.getBoundingClientRect()
      if (box.width === 0 && box.height === 0) continue
      // A control that is only there for screen readers and keyboards (a hidden file input, the radio inside a card) is 1 x 1 pixel and not seen.
      if (box.width <= 1 && box.height <= 1) continue
      // The brand panel and the sidebar stick to the window: they would only look "moved" when the page scrolls.
      if (element.closest('aside')) continue
      // Messages are what is supposed to appear: their own parts are not part of "the rest of the page".
      if (element.closest('[role="alert"], [role="status"], [role="note"]')) continue
      const tag = element.tagName.toLowerCase()
      // A card is named by its heading, a field by its name: their text contains what appears and disappears.
      const label = tag === 'section' ? element.querySelector('h1, h2')?.textContent : tag === 'textarea' ? '' : element.textContent
      const name = element.getAttribute('name') ?? label?.trim().slice(0, 24) ?? ''
      // Counted per tag and name, so an element that appears (a row in a list) does not renumber the others
      const kind = `${tag} ${name}`
      seen[kind] = (seen[kind] ?? 0) + 1
      snapshot[`${tag}#${seen[kind]} ${name}`] = `x ${round(box.x)}, y ${round(box.y + scrolledBy(element))}, ${round(box.width)} x ${round(box.height)}`
    }
    return snapshot
  })
}

/**
 * Waits until every open dialog has finished its entrance (and exit) animation: the panel is scaled and shifted while it comes in, so a
 * measurement taken earlier sees buttons a fraction of a pixel too small. The panel's own `transform` belongs to that animation (a dragged
 * dialog moves through the separate `translate` property), so "none" means it has arrived. Two equal snapshots in a row are not enough
 * for this: a browser that paints the first frames late shows the same half-way picture twice.
 */
async function waitForDialogsAtRest(page: Page): Promise<void> {
  await page
    .waitForFunction(
      () =>
        [...document.querySelectorAll<HTMLElement>('[role="dialog"], [role="alertdialog"]')].every((panel) => {
          const transform = getComputedStyle(panel).transform
          return transform === 'none' || transform === 'matrix(1, 0, 0, 1, 0, 0)'
        }),
      undefined,
      { timeout: 5_000 },
    )
    .catch(() => {
      throw new Error('A dialog never came to rest (its entrance animation did not finish within 5 s).')
    })
}

/** The layout once the entrance animation is over: the same snapshot twice in a row, 150 ms apart, with every dialog at rest. */
export async function settledLayout(page: Page): Promise<Record<string, string>> {
  await waitForDialogsAtRest(page)
  let previous = await layoutSnapshot(page)
  for (let attempt = 0; attempt < 20; attempt++) {
    await page.waitForTimeout(150)
    const current = await layoutSnapshot(page)
    if (JSON.stringify(current) === JSON.stringify(previous)) return current
    previous = current
  }
  throw new Error('The layout never settled (still moving after 3 s).')
}

/**
 * Nothing may move when a message appears or disappears: runs `act` and asserts the layout is what it was before. With
 * `allowAppearing`, controls that were not on the page before may be there afterwards (the rows of a list that fills in a room kept free
 * for it): everything that was there before still has to be exactly where and as big as it was.
 */
export async function expectNothingMoves(
  page: Page,
  what: string,
  act: () => Promise<void>,
  expectedBefore?: Record<string, string>,
  options: { allowAppearing?: boolean } = {},
) {
  const before = expectedBefore ?? (await settledLayout(page))
  await act()
  const after = await settledLayout(page)
  const compared = options.allowAppearing ? Object.fromEntries(Object.keys(before).map((key) => [key, after[key]])) : after
  expect(compared, `layout changed: ${what}`).toEqual(before)
}

// ---- test accounts and direct API calls ----------------------------------------------------------------------------------------
// The suite prepares and cleans up its data through the real API (same server, same rules as the UI) and checks the outcome in
// the browser. Every test uses its own made-up account names and removes them again.

/** The password of every extra test account (made up, long enough for the server's policy). */
export const MEMBER_PASSWORD = 'member passphrase for the e2e tests'

/** Anything with an API request context that carries cookies: a page or a browser context. */
type Requester = { request: APIRequestContext }

export interface ApiAnswer<T> {
  status: number
  body: T
}

/** Calls the real API with the CSRF header the server demands; the answer is returned whatever the status is. */
export async function apiCall<T = unknown>(who: Requester, method: 'GET' | 'POST' | 'PUT' | 'PATCH' | 'DELETE', path: string, data?: unknown): Promise<ApiAnswer<T>> {
  const response = await who.request.fetch(path, { method, headers: { 'X-Cv-Request': '1' }, ...(data === undefined ? {} : { data }) })
  const text = await response.text()
  return { status: response.status(), body: (text === '' ? null : JSON.parse(text)) as T }
}

/** Like {@link apiCall}, but a status outside 2xx is an error of the test (used for preparing and cleaning up data). */
export async function apiOk<T = unknown>(who: Requester, method: 'GET' | 'POST' | 'PUT' | 'PATCH' | 'DELETE', path: string, data?: unknown): Promise<T> {
  const answer = await apiCall<T>(who, method, path, data)
  if (answer.status < 200 || answer.status > 299) throw new Error(`${method} ${path} -> ${answer.status}: ${JSON.stringify(answer.body)}`)
  return answer.body
}

export interface ListedUser {
  id: string
  username: string
  displayName: string
  role: 'admin' | 'user'
  disabled: boolean
  twoFactorEnabled: boolean
  /** The account has application data of its own (profile entries, applications, letters, attachments, own AI access): it cannot become an admin. */
  hasContent: boolean
  /** The account still has the initial password an administrator set: its next sign-in leads to /change-password. */
  mustChangePassword: boolean
}

/**
 * The step-up of the shared administrator, as the account actions of the admin API expect it (creating an admin, making an account one,
 * setting a password, resetting 2FA): nested as `reauth`, because those bodies have a `password` of their own.
 */
export const ADMIN_REAUTH = { password: ADMIN.password }

/**
 * The initial password {@link createUser} gives an account before it changes it (made up; the admin's minimum is 6 characters, so
 * this is the shortest kind of password an admin can hand out). It differs from every password the suite uses afterwards.
 */
export const INITIAL_PASSWORD = 'first1'

/**
 * Does the forced password change of an account an administrator created (or reset) through the API: signs in with the initial password
 * in a request context of its own and sets `newPassword`, which clears `mustChangePassword`. Other windows of the account are not touched.
 */
export async function changeInitialPassword(username: string, initialPassword: string, newPassword: string): Promise<void> {
  const api = await playwrightRequest.newContext({ baseURL: BASE_ORIGIN, extraHTTPHeaders: { 'X-Cv-Request': '1' } })
  try {
    const login = await api.post('/api/auth/login', { data: { username, password: initialPassword } })
    if (!login.ok()) throw new Error(`sign-in of ${username} with the initial password answered ${login.status()}: ${await login.text()}`)
    const change = await api.post('/api/account/password', { data: { currentPassword: initialPassword, newPassword } })
    if (!change.ok()) throw new Error(`the password change of ${username} answered ${change.status()}: ${await change.text()}`)
    // End this helper session again, otherwise it shows up as an extra device in the account's session list.
    await api.post('/api/auth/logout')
  } finally {
    await api.dispose()
  }
}

/**
 * Creates an account through the admin API (the caller is signed in as an administrator). A new administrator needs the caller's step-up:
 * `adminPassword` is the caller's password (the shared administrator's by default). An account made by an administrator starts with an
 * initial password and must change it before anything else; by default this helper does that change through the API, so the account is
 * ready to use with `password` (default {@link MEMBER_PASSWORD}, min 8 characters). `keepInitial: true` leaves the account as the
 * server made it (initial password = `password`, `mustChangePassword: true`) for tests of the forced change itself.
 */
export async function createUser(
  who: Requester,
  username: string,
  options: { role?: 'admin' | 'user'; displayName?: string; password?: string; adminPassword?: string; keepInitial?: boolean } = {},
): Promise<ListedUser> {
  const finalPassword = options.password ?? MEMBER_PASSWORD
  const created = await apiOk<ListedUser>(who, 'POST', '/api/admin/users', {
    username,
    displayName: options.displayName ?? username,
    password: options.keepInitial ? finalPassword : INITIAL_PASSWORD,
    role: options.role ?? 'user',
    reauth: { password: options.adminPassword ?? ADMIN.password },
  })
  if (options.keepInitial) return created
  await changeInitialPassword(username, INITIAL_PASSWORD, finalPassword)
  return { ...created, mustChangePassword: false }
}

/**
 * The forced password change in the browser: on /change-password, types the initial password and a new one into the form and submits it.
 * Resolves when the page has left /change-password (the landing page, or the forced two-factor setup).
 */
export async function completeForcedPasswordChange(page: Page, initial: string, newPassword: string): Promise<void> {
  await expect(page).toHaveURL(/\/change-password$/)
  await field(page, 'currentPassword').fill(initial)
  await field(page, 'newPassword').fill(newPassword)
  await field(page, 'repeatPassword').fill(newPassword)
  await page.getByTestId('change-password-form').locator('button[type="submit"]').click()
  await expect(page).not.toHaveURL(/\/change-password$/)
}

/** Deletes the named accounts when they exist (cleanup that must also work after a half-finished test). */
export async function removeUsers(who: Requester, ...usernames: string[]) {
  const users = await apiOk<ListedUser[]>(who, 'GET', '/api/admin/users')
  for (const user of users.filter((candidate) => usernames.includes(candidate.username))) {
    await apiOk(who, 'DELETE', `/api/admin/users/${user.id}`)
  }
}

export async function findUser(who: Requester, username: string): Promise<ListedUser | undefined> {
  const users = await apiOk<ListedUser[]>(who, 'GET', '/api/admin/users')
  return users.find((candidate) => candidate.username === username)
}

/** An empty browser window of its own (German, 1280 px) - several people at once in one test. */
export async function newBrowserContext(browser: Browser, viewport = { width: 1280, height: 800 }): Promise<BrowserContext> {
  return browser.newContext({ storageState: SIGNED_OUT, locale: 'de-DE', viewport })
}

/** A fresh browser window with an account signed in through the API (without a second factor). Close the context afterwards. */
export async function signedInContext(browser: Browser, username: string, password: string = MEMBER_PASSWORD): Promise<{ context: BrowserContext; page: Page }> {
  const context = await newBrowserContext(browser)
  await apiOk(context, 'POST', '/api/auth/login', { username, password })
  return { context, page: await context.newPage() }
}

/** Turns two-factor authentication on for the signed-in account through the API; returns the shared key and the recovery codes. */
export async function enableTotp(who: Requester, password: string = MEMBER_PASSWORD): Promise<{ secret: string; recoveryCodes: string[] }> {
  const setup = await apiOk<{ secret: string }>(who, 'POST', '/api/account/2fa/totp/setup')
  const enabled = await apiOk<{ recoveryCodes: string[] }>(who, 'POST', '/api/account/2fa/totp/enable', { code: totp(setup.secret), currentPassword: password })
  return { secret: setup.secret, recoveryCodes: enabled.recoveryCodes }
}

/**
 * A fresh browser window signed in as an account that has two-factor authentication, with one of its recovery codes (single use).
 * For cleanup that must work even when a test died with a closed window: the code was not used by the test itself.
 */
export async function signInWithRecoveryCode(browser: Browser, username: string, recoveryCode: string, password: string = MEMBER_PASSWORD): Promise<BrowserContext> {
  const context = await newBrowserContext(browser)
  const first = await apiOk<{ challengeId: string }>(context, 'POST', '/api/auth/login', { username, password })
  await apiOk(context, 'POST', '/api/auth/login/2fa', { challengeId: first.challengeId, code: recoveryCode })
  return context
}

export interface InstanceSettings {
  registrationOpen: boolean
  requireTwoFactor: boolean
  /** Hosts an administrator allowed for own AI services (server mode); left out = unchanged on a write. */
  aiAllowedHosts?: string[]
}

/** Sets the instance switches through the API. Weakening one needs the step-up, so the credentials go along by default. */
export const setInstanceSettings = (who: Requester, settings: InstanceSettings, credentials: { password?: string; code?: string } = { password: ADMIN.password }) =>
  apiOk<InstanceSettings>(who, 'PUT', '/api/admin/settings', { ...settings, ...credentials })

/** Opens a page of an account that is already signed in (waits for the app shell). */
export async function openAs(page: Page, displayName: string, path = '/') {
  await page.goto(path)
  await expect(page.getByTestId('current-user')).toContainText(displayName)
}

/** Types the current password (and, for an account with two-factor, a code) into the step-up dialog and presses its confirm button. */
export async function confirmStepUp(page: Page, password: string = ADMIN.password, code?: string) {
  const dialog = page.getByRole('alertdialog')
  await dialog.locator('input[name="reauthPassword"]').fill(password)
  if (code !== undefined) await dialog.locator('input[name="reauthCode"]').fill(code)
  await page.getByTestId('reauth-confirm').click()
}

// ---- backups -------------------------------------------------------------------------------------------------------------------

export interface ListedBackup {
  id: string
  file: string
  createdAt: string
  sizeBytes: number
  kind: string
  tier: string
}

export const listBackups = (who: Requester) => apiOk<ListedBackup[]>(who, 'GET', '/api/admin/backups')

/** Makes sure at least one backup exists (a fresh instance has none; "nothing changed" is fine when there is one) and returns the newest. */
export async function ensureBackup(who: Requester): Promise<ListedBackup> {
  const answer = await apiCall(who, 'POST', '/api/admin/backups')
  if (answer.status !== 201 && answer.status !== 409) throw new Error(`POST /api/admin/backups -> ${answer.status}: ${JSON.stringify(answer.body)}`)
  const newest = (await listBackups(who)).sort((a, b) => b.createdAt.localeCompare(a.createdAt))[0]
  if (!newest) throw new Error('There is still no backup after "back up now".')
  return newest
}

/** The bytes of a backup file, fetched with the step-up the server demands (the password). */
export async function downloadBackupBytes(who: Requester, id: string, password: string = ADMIN.password): Promise<Buffer> {
  const response = await who.request.fetch(`/api/admin/backups/${id}/download`, { method: 'POST', headers: { 'X-Cv-Request': '1' }, data: { password } })
  if (!response.ok()) throw new Error(`Download of ${id} failed: ${response.status()} ${await response.text()}`)
  return response.body()
}

/** Uploads a backup file through the API (multipart, with the step-up password); the answer is returned whatever the status is. */
export async function uploadBackupApi(who: Requester, bytes: Buffer, name = 'e2e-upload.db', password: string = ADMIN.password) {
  const response = await who.request.fetch('/api/admin/backups/upload', {
    method: 'POST',
    headers: { 'X-Cv-Request': '1' },
    multipart: { file: { name, mimeType: 'application/octet-stream', buffer: bytes }, password },
  })
  const text = await response.text()
  return { status: response.status(), body: text === '' ? null : JSON.parse(text) }
}

/** Deletes every uploaded backup (tier "uploaded"): the uploads of a test are never part of what other tests expect. */
export async function deleteUploadedBackups(who: Requester, password: string = ADMIN.password) {
  for (const backup of (await listBackups(who)).filter((entry) => entry.kind === 'uploaded')) {
    await apiOk(who, 'DELETE', `/api/admin/backups/${backup.id}`, { password })
  }
}

export interface BackupSettingsInfo {
  automaticEnabled: boolean
  onStart: boolean
  beforeShutdown: boolean
  schedule: { kind: 'off' | 'interval' | 'times'; intervalHours: number; times: string[]; weekdays: number[] }
  catchUpMissed: boolean
  keepRecent: number
  keepDailyDays: number
  nextRuns: string[]
  timeZone: string
  directory: string
}

export const readBackupSettings = (who: Requester) => apiOk<BackupSettingsInfo>(who, 'GET', '/api/admin/backups/settings')

/** Writes back the editable part of settings read earlier (cleanup of tests that save a schedule). */
export async function writeBackupSettings(who: Requester, info: BackupSettingsInfo) {
  const { nextRuns: _runs, timeZone: _zone, directory: _directory, ...editable } = info
  await apiOk(who, 'PUT', '/api/admin/backups/settings', editable)
}

// ---- downloads ---------------------------------------------------------------------------------------------------------------------

/** The bytes of a download. The browser runs in a container, so the file is fetched with saveAs() into a temporary folder that is removed again. */
export async function readDownload(download: Download): Promise<Buffer> {
  const folder = mkdtempSync(join(tmpdir(), 'cv-e2e-download-'))
  try {
    const path = join(folder, 'file')
    await download.saveAs(path)
    return readFileSync(path)
  } finally {
    rmSync(folder, { recursive: true, force: true })
  }
}

// ---- documents -----------------------------------------------------------------------------------------------------------------

/** A real PDF (the account's own CV, rendered by the server): what an uploaded attachment has to be. */
export async function cvPdfBytes(who: Requester): Promise<Buffer> {
  const response = await who.request.fetch('/api/profile/export/pdf', { method: 'POST', headers: { 'X-Cv-Request': '1' }, data: {} })
  if (!response.ok()) throw new Error(`CV export failed: ${response.status()} ${await response.text()}`)
  return response.body()
}
