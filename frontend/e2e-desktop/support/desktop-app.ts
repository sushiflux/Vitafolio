// Starts the REAL Windows program (WinForms + WebView2) for a test and drives it through the DevTools protocol.
//
//  - A data folder of its own in the temp folder (DATA_DIR, BACKUP_DIR), made by the suite and removed afterwards; refused when it could be the
//    real one (guards.ts). The real data folder of the installed program is never read or written.
//  - The window is visible on the secondary monitor, but cannot be activated and has no taskbar button (CV_DEV_MONITOR + CV_TEST_WINDOW=inactive,
//    src/Cv.Desktop/Ui/DevMonitor.cs). The suite refuses to run when it finds a window that could be activated, and stops when the foreground window
//    changes. Keys and clicks only go through Playwright (the DevTools protocol), never through the operating system.
//  - The program starts with WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS=--remote-debugging-port=<port> (set for this one process only); Playwright
//    attaches with chromium.connectOverCDP, which needs no downloaded browser (https://playwright.dev/docs/webview2).
//  - After every test the program, the WebView2 processes it started and the data folder are gone; whatever survives is killed and reported.
import { spawn } from 'node:child_process'
import type { ChildProcess } from 'node:child_process'
import { existsSync, mkdirSync, mkdtempSync, readdirSync, readFileSync, realpathSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { dirname, join, resolve } from 'node:path'
import { chromium } from '@playwright/test'
import type { Browser, Page, TestInfo } from '@playwright/test'
import { HELPER_SEEN } from '../../e2e/support'
import { dataFolderProblems, focusProblem, isLoopback, MARKER_FILE, windowProblems } from './guards'
import { closeWindows, foregroundWindow, killTree, listeners, processAlive, processesWithCommandLine, processTree, resolveMonitor, windowsOf } from './probe'
import type { ForegroundWindow, ProcessInfo } from './probe'

export const REPO_ROOT = resolve(import.meta.dirname, '..', '..', '..')

/** The port of Chromium's debugging protocol inside the program (the project's port block, scripts/dev-common.ps1: e2e-desktop-cdp). */
export const CDP_PORT = Number(process.env.CV_E2E_DESKTOP_CDP_PORT ?? 5247)

/** A file whose presence stops the whole run: a focus violation was found, nothing may start another program window. */
export const STOP_FILE = join(tmpdir(), 'cv-e2e-desktop-STOP')

const FOCUS_CHANGE_ALLOWED = process.env.CV_E2E_DESKTOP_ALLOW_FOREGROUND_CHANGE === '1'

/** The folder the test folders are made in: the runner's (one folder per run, removed by it) or a fixed one in the temp folder. */
export function runRoot(): string {
  const fromRunner = process.env.CV_E2E_DESKTOP_ROOT
  return fromRunner && fromRunner !== '' ? fromRunner : join(tmpdir(), 'cv-e2e-desktop')
}

interface Branding {
  name: string
  company: string
  previousCompanies: string[]
}

export function branding(): Branding {
  const raw = JSON.parse(readFileSync(join(REPO_ROOT, 'branding.json'), 'utf8')) as Partial<Branding>
  if (!raw.name || !raw.company) throw new Error('branding.json has no name or company.')
  return { name: raw.name, company: raw.company, previousCompanies: raw.previousCompanies ?? [] }
}

/** The program built for this suite (scripts/e2e-desktop.ps1 puts it into artifacts/e2e-desktop). */
export function programExecutable(): string {
  const configured = process.env.CV_E2E_DESKTOP_EXE
  const exe = configured && configured !== '' ? configured : join(REPO_ROOT, 'artifacts', 'e2e-desktop', `${branding().name}.exe`)
  if (!existsSync(exe)) throw new Error(`The program ${exe} does not exist. Build it first: .\\scripts\\e2e-desktop.ps1 (without -SkipBuild).`)
  return exe
}

/**
 * Refuses a build that does not know the switch CV_TEST_WINDOW (an older one would open an ordinary window that takes the focus the moment it
 * starts): the name of the variable must be in the program's own assembly.
 */
export function assertProgramHasInactiveWindowSwitch(exe: string): void {
  const assembly = exe.replace(/\.exe$/i, '.dll')
  if (!existsSync(assembly)) throw new Error(`${assembly} does not exist next to the program.`)
  if (!readFileSync(assembly).includes(Buffer.from('CV_TEST_WINDOW', 'utf16le'))) {
    throw new Error(`${assembly} does not know CV_TEST_WINDOW: this build would open a window that takes the focus. Build it again: .\\scripts\\e2e-desktop.ps1 (without -SkipBuild).`)
  }
}

/** The monitor the program opens on: the environment (set by scripts/e2e-desktop.ps1), else dev.local.json (devMonitor), else the automatic choice. */
export function devMonitorValue(): string {
  const fromEnvironment = process.env.CV_DEV_MONITOR?.trim()
  if (fromEnvironment) return fromEnvironment
  try {
    const local = JSON.parse(readFileSync(join(REPO_ROOT, 'dev.local.json'), 'utf8')) as { devMonitor?: unknown }
    if (typeof local.devMonitor === 'string' && local.devMonitor.trim() !== '') return local.devMonitor.trim()
  } catch {
    // No dev.local.json: the automatic choice
  }
  return 'auto'
}

/**
 * The monitor the program's windows get, decided BEFORE the program starts (scripts/monitor-pick.ps1, the rule of DevMonitor.cs): never the main
 * screen - a named one that is the main screen or does not exist gives the automatic pick - and an error when there is no other screen. The
 * program gets the resolved device name, not the name that was asked for.
 */
export function resolvedMonitor(): { device: string; note: string | null; description: string } {
  return resolveMonitor(devMonitorValue())
}

async function waitFor(what: string, timeoutMs: number, check: () => boolean | Promise<boolean>, intervalMs = 250): Promise<void> {
  const deadline = Date.now() + timeoutMs
  for (;;) {
    if (await check()) return
    if (Date.now() > deadline) throw new Error(`Timeout after ${timeoutMs} ms: ${what}`)
    await new Promise((done) => setTimeout(done, intervalMs))
  }
}

interface PolicyViolation {
  directive: string
  blockedURI: string
}

/** Programs started by this worker; killed when the worker ends in a way the normal clean-up never sees. */
const alivePids = new Set<number>()
process.once('exit', () => {
  for (const pid of alivePids) killTree(pid)
})

/** The real spelling of a path (no short 8.3 names, no links), so paths made by different programs compare equal. */
const canonical = (path: string): string => {
  try {
    return realpathSync.native(path)
  } catch {
    return path
  }
}

const asText = (error: unknown): string => (error instanceof Error ? error.message : String(error))

export class LaunchedApp {
  /** Uncaught errors of the page. */
  readonly pageErrors: string[] = []
  /** Console errors that name the content security policy (a blocked frame, a refused script ...). */
  readonly policyMessages: string[] = []
  /** Every console error of the page (the browser also logs the failed requests the UI expects, e.g. 401 before the sign-in). */
  readonly consoleErrors: string[] = []
  /** Violations of the content security policy as the page reports them. */
  readonly violations: PolicyViolation[] = []
  closed = false
  /** The page of the app; set by attach(). */
  page!: Page
  /** The address of the program's own server (a free port per start). */
  origin = ''
  private browser: Browser | undefined
  private startedTree: ProcessInfo[] = []

  constructor(
    private readonly session: DesktopSession,
    private readonly child: ChildProcess,
    readonly pid: number,
  ) {}

  private findAppPage(): Page | undefined {
    return this.browser
      ?.contexts()
      .flatMap((context) => context.pages())
      .find((page) => /^http:\/\/127\.0\.0\.1:\d+\//.test(page.url()) && new URL(page.url()).port !== String(CDP_PORT))
  }

  /** Waits until the program answers on the debugging port, attaches, and finds the page of the app. */
  async attach(): Promise<void> {
    await waitFor(`the program's debugging port ${CDP_PORT} answers`, 120_000, async () => {
      this.assertStillRunning()
      try {
        return (await fetch(`http://127.0.0.1:${CDP_PORT}/json/version`)).ok
      } catch {
        return false
      }
    })
    // The debugging port must listen on the loopback address only
    const open = listeners(CDP_PORT).filter((listener) => !isLoopback(listener.address))
    if (open.length > 0) throw new Error(`The debugging port ${CDP_PORT} listens on ${open.map((listener) => listener.address).join(', ')}: refused (loopback only).`)

    this.browser = await chromium.connectOverCDP(`http://127.0.0.1:${CDP_PORT}`)
    await waitFor('the app page is open in the program', 90_000, () => {
      this.assertStillRunning()
      return this.findAppPage() !== undefined
    })
    this.page = this.findAppPage() as Page
    this.origin = new URL(this.page.url()).origin
    this.page.on('pageerror', (error) => this.pageErrors.push(error.message))
    this.page.on('console', (message) => {
      if (message.type() !== 'error') return
      this.consoleErrors.push(message.text())
      if (/Content Security Policy|Refused to|violates/i.test(message.text())) this.policyMessages.push(message.text())
    })
    await this.page.exposeFunction('__cspViolation', (entry: PolicyViolation) => this.violations.push(entry))
    // Before any page script: German interface, the live helper counted as seen (it would cover the page), policy violations reported
    await this.page.addInitScript((entries) => {
      try {
        if (localStorage.getItem('cv.language') === null) localStorage.setItem('cv.language', 'de')
        for (const entry of entries) localStorage.setItem(entry.name, entry.value)
      } catch {
        // Documents without storage (about:blank, blob: frames)
      }
      document.addEventListener('securitypolicyviolation', (event) => {
        void (window as unknown as { __cspViolation: (entry: PolicyViolation) => void }).__cspViolation({ directive: event.violatedDirective, blockedURI: event.blockedURI })
      })
    }, HELPER_SEEN)
    await this.page.reload()
    await this.page.waitForLoadState('domcontentloaded')
    this.startedTree = processTree(this.pid)
  }

  /** Throws when the program ended on its own (with the end of its log, which says why). */
  private assertStillRunning(): void {
    if (this.child.exitCode !== null || this.child.signalCode !== null) {
      throw new Error(`The program ended by itself (exit code ${String(this.child.exitCode ?? this.child.signalCode)}) before it was ready.\n${this.session.logTail()}`)
    }
  }

  /** The windows must be the inactive kind, and the focus must not have moved. Called once the window is up. */
  assertWindowsAndFocus(when: string): void {
    const problems = windowProblems(windowsOf(this.pid))
    if (problems.length > 0) throw new Error(`Refusing to go on (${when}): ${problems.join('; ')}.`)
    this.session.assertFocus(when, this.pid)
  }

  private get imageName(): string | undefined {
    return this.startedTree.find((entry) => entry.pid === this.pid)?.name
  }

  /**
   * Ends the program the way a person does (its window is asked to close; the server stops and makes its last backup), then makes sure that it
   * and everything it started are gone. Returns what went wrong without throwing, so the caller can finish its own clean-up first.
   */
  async close(): Promise<string[]> {
    const problems: string[] = []
    if (this.closed) return problems
    this.closed = true
    try {
      this.session.assertFocus('before the program is closed', this.pid)
    } catch (error) {
      problems.push(asText(error))
    }
    let tree = this.startedTree
    try {
      tree = processTree(this.pid)
    } catch {
      // Keep the list of the start
    }
    await this.browser?.close().catch(() => undefined)
    if (processAlive(this.pid, this.imageName)) {
      closeWindows(this.pid)
      try {
        await waitFor(`the program (pid ${this.pid}) ends after its window was closed`, 60_000, () => !processAlive(this.pid, this.imageName), 500)
      } catch (error) {
        problems.push(`${asText(error)}; ended by force`)
        killTree(this.pid)
      }
    }
    // Everything it started goes with it: the WebView2 processes first of all (their command line holds this test's folder)
    const leftovers = new Map<number, string>()
    try {
      await waitFor(
        'the processes the program started are gone',
        20_000,
        () => {
          leftovers.clear()
          for (const entry of [...tree, ...processesWithCommandLine(this.session.root)]) {
            if (entry.pid !== this.pid && processAlive(entry.pid, entry.name)) leftovers.set(entry.pid, entry.name)
          }
          return leftovers.size === 0
        },
        500,
      )
    } catch {
      problems.push(`left behind after the program ended: ${[...leftovers].map(([pid, name]) => `${name} (${pid})`).join(', ')}; ended by force`)
      for (const pid of leftovers.keys()) killTree(pid)
    }
    alivePids.delete(this.pid)
    try {
      this.session.assertFocus('after the program was closed', this.pid)
    } catch (error) {
      problems.push(asText(error))
    }
    return problems
  }
}

/**
 * One test's share of the suite: its own data folder, the first foreground window as the baseline, and every program started for it (a restart
 * test starts the same folder twice). `end()` closes everything and removes the folder.
 */
export class DesktopSession {
  private readonly apps: LaunchedApp[] = []
  private baseline: ForegroundWindow | undefined

  private constructor(
    readonly root: string,
    readonly dataDir: string,
    readonly backupDir: string,
  ) {}

  /** Makes the folder of one test and checks that it is safe. Stops at once when an earlier test found a focus violation. */
  static create(): DesktopSession {
    if (process.platform !== 'win32') throw new Error('The desktop suite drives the Windows program and runs on Windows only.')
    if (existsSync(STOP_FILE)) throw new Error(`The run was stopped by an earlier focus violation: ${readFileSync(STOP_FILE, 'utf8')}`)
    mkdirSync(runRoot(), { recursive: true })
    const root = canonical(mkdtempSync(join(runRoot(), 't-')))
    writeFileSync(join(root, MARKER_FILE), 'Made by the desktop end-to-end suite for one test; removed afterwards.\n')
    const dataDir = join(root, 'data')
    const names = branding()
    const problems = dataFolderProblems(dataDir, {
      localAppData: process.env.LOCALAPPDATA ? canonical(process.env.LOCALAPPDATA) : '',
      temp: canonical(tmpdir()),
      product: names.name,
      companies: [names.company, ...names.previousCompanies],
      markerPresent: existsSync(join(dirname(dataDir), MARKER_FILE)),
    })
    if (problems.length > 0) {
      rmSync(root, { recursive: true, force: true })
      throw new Error(`Refusing to start the program: ${problems.join('; ')}.`)
    }
    mkdirSync(dataDir)
    mkdirSync(join(root, 'backups'))
    return new DesktopSession(root, dataDir, join(root, 'backups'))
  }

  /** Starts the program on this test's folder and waits until its page is ready. A second call starts it again on the same data (after close()). */
  async launch(): Promise<LaunchedApp> {
    if (this.apps.some((app) => !app.closed)) throw new Error('A program of this test is still open; close it before starting another one.')
    const exe = programExecutable()
    assertProgramHasInactiveWindowSwitch(exe)
    // Decided before the program exists: no other screen is an error here, and the program gets a device name that is not the main screen
    const monitor = resolvedMonitor()
    await waitFor(`port ${CDP_PORT} is free`, 20_000, () => listeners(CDP_PORT).length === 0)
    // The foreground window before the first window exists: this is what must not change for the whole test
    this.baseline ??= foregroundWindow()

    const env: Record<string, string> = {}
    for (const [key, value] of Object.entries(process.env)) {
      // Nothing of the developer's own setup may reach the program (another data folder, channel, web root, proxy list ...)
      if (value === undefined || /^(DATA_DIR|BACKUP_DIR|APP_CHANNEL|WEB_ROOT|TRUSTED_PROXIES|VERSION_FILE|CHANGELOG_FILE|HANDBOOK_DIR|DOTNET_ENVIRONMENT|ASPNETCORE_.*|WEBVIEW2_.*|CV_.*|RateLimits__.*|Backups__.*)$/i.test(key)) continue
      env[key] = value
    }
    Object.assign(env, {
      DATA_DIR: this.dataDir,
      BACKUP_DIR: this.backupDir,
      CV_DEV_MONITOR: monitor.device,
      CV_TEST_WINDOW: 'inactive',
      // Only this process gets the debugging port; the product code never opens one
      WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS: `--remote-debugging-port=${CDP_PORT}`,
      // The suite signs in and registers several times in a minute; the limits are for people
      RateLimits__Login: '1000',
      RateLimits__Register: '1000',
      RateLimits__Setup: '1000',
      RateLimits__Password: '1000',
      RateLimits__Render: '1000',
      DOTNET_NOLOGO: '1',
    })
    // windowsHide stays off: the window has to be shown (inactive), and a hidden start would also hide the first window of the program
    const child = spawn(exe, [], { env, stdio: 'ignore', windowsHide: false, cwd: dirname(exe) })
    child.on('error', () => undefined)
    if (child.pid === undefined) throw new Error(`The program ${exe} could not be started.`)
    alivePids.add(child.pid)
    const app = new LaunchedApp(this, child, child.pid)
    this.apps.push(app)
    try {
      await app.attach()
      app.assertWindowsAndFocus('the window is up')
    } catch (error) {
      // The window may be up although a check failed: close it before anything else
      const problems = await app.close()
      throw new Error(`${asText(error)}${problems.length > 0 ? `\nWhile closing: ${problems.join('; ')}` : ''}`, { cause: error })
    }
    return app
  }

  /** Throws (and stops the whole run) when the focus is not as it was; `pid` is the program that must not hold it. */
  assertFocus(when: string, pid: number): void {
    if (this.baseline === undefined) return
    const programPids = new Set<number>([pid])
    try {
      for (const entry of processTree(pid)) programPids.add(entry.pid)
    } catch {
      // The program is gone: only its own pid is left to compare
    }
    const problem = focusProblem(this.baseline, foregroundWindow(), programPids, FOCUS_CHANGE_ALLOWED)
    if (problem === null) return
    const message = `FOCUS VIOLATION (${when}): ${problem}. The run is stopped.`
    writeFileSync(STOP_FILE, message)
    throw new Error(message)
  }

  /** The end of the program's own log (written into the test's data folder): why a start failed. */
  logTail(): string {
    try {
      const folder = join(this.dataDir, 'logs')
      const last = readdirSync(folder).sort().pop()
      if (!last) return '(the program wrote no log yet)'
      return `End of ${last}:\n${readFileSync(join(folder, last), 'utf8').split(/\r?\n/).slice(-30).join('\n')}`
    } catch {
      return '(the program wrote no log yet)'
    }
  }

  /** Screenshot and log of a failed test, attached to its report. */
  async attachDiagnostics(testInfo: TestInfo): Promise<void> {
    for (const [index, app] of this.apps.entries()) {
      if (app.closed) continue
      try {
        await testInfo.attach(`window-${index + 1}.png`, { body: await app.page.screenshot(), contentType: 'image/png' })
      } catch {
        // The window may be gone already
      }
    }
    await testInfo.attach('program-log.txt', { body: this.logTail(), contentType: 'text/plain' })
  }

  /** Closes every program of this test, checks the focus a last time and removes the folder. Throws everything that went wrong, after all of it ran. */
  async end(): Promise<void> {
    const problems: string[] = []
    for (const app of this.apps) problems.push(...(await app.close()))
    for (let attempt = 0; attempt < 15 && existsSync(this.root); attempt++) {
      rmSync(this.root, { recursive: true, force: true })
      if (existsSync(this.root)) await new Promise((done) => setTimeout(done, 400))
    }
    if (existsSync(this.root)) problems.push(`the test folder ${this.root} could not be removed`)
    if (problems.length > 0) throw new Error(problems.join('\n'))
  }
}

/** Ends what is still there of a run (processes with the run's folder in their command line); returns how many. For the global teardown. */
export function killRunLeftovers(root: string): number {
  const found = processesWithCommandLine(root)
  for (const entry of found) killTree(entry.pid)
  return found.length
}
