// The safety rules of the desktop suite as plain functions (no process, no window), so they can be tested on their own (guards.spec.ts):
// which data folder is safe to hand to the program, whether the program's windows are the kind that can never take the focus,
// and whether the foreground window is still what it was. Paths are compared the Windows way (separators and case).
import { win32 } from 'node:path'
import type { ForegroundWindow, TopLevelWindow } from './probe'

/** A folder holding this file was created by this suite for exactly one test: only such a folder is ever handed to the program. */
export const MARKER_FILE = '.cv-e2e-desktop'

function normal(path: string): string {
  return win32.resolve(path).replace(/[\\/]+$/, '').toLowerCase()
}

/** True when `child` is a place below `parent` (not the same place). */
export function isInside(child: string, parent: string): boolean {
  const c = normal(child)
  const p = normal(parent)
  return c !== p && c.startsWith(`${p}\\`)
}

export interface DataFolderFacts {
  /** %LOCALAPPDATA%, where the installed program keeps its real data; empty when the variable is missing. */
  localAppData: string
  /** The operating system's temp folder: the only place a test folder may be in. */
  temp: string
  /** The product name and every company name the program has used (branding.json): the real data lives in <LocalAppData>\<company>\<product>. */
  product: string
  companies: readonly string[]
  /** The folder next to the data folder holds MARKER_FILE (this suite made it). */
  markerPresent: boolean
}

/** Everything wrong with using `dataDir` as the program's data folder; an empty list means it is safe. */
export function dataFolderProblems(dataDir: string, facts: DataFolderFacts): string[] {
  const problems: string[] = []
  if (!win32.isAbsolute(dataDir)) problems.push(`the data folder ${dataDir} is not an absolute path`)
  if (!isInside(dataDir, facts.temp)) problems.push(`the data folder ${dataDir} is not inside the temp folder ${facts.temp}`)
  if (!facts.markerPresent) problems.push(`the data folder ${dataDir} was not made by this suite (${MARKER_FILE} is missing next to it)`)
  const local = facts.localAppData.trim()
  if (local !== '') {
    const realFolders = [win32.join(local, facts.product), ...facts.companies.map((company) => win32.join(local, company, facts.product))]
    for (const real of realFolders) {
      if (normal(dataDir) === normal(real) || isInside(dataDir, real) || isInside(real, dataDir)) {
        problems.push(`the data folder ${dataDir} is or touches the place of the real data ${real}`)
      }
    }
    // The only part of %LOCALAPPDATA% a test may use is its Temp folder
    if ((normal(dataDir) === normal(local) || isInside(dataDir, local)) && !isInside(dataDir, win32.join(local, 'Temp'))) {
      problems.push(`the data folder ${dataDir} is inside %LOCALAPPDATA% (${local}) but not in its Temp folder`)
    }
  }
  return problems
}

/** What is wrong with the windows of the program: each must be visible, impossible to activate, without taskbar button, not minimised, off the primary monitor. */
export function windowProblems(windows: readonly TopLevelWindow[]): string[] {
  if (windows.length === 0) return ['the program has no visible window']
  const problems: string[] = []
  for (const window of windows) {
    const name = `window ${window.hwnd} (${window.className})`
    if (!window.noActivate) problems.push(`${name} can be activated (WS_EX_NOACTIVATE is missing)`)
    if (window.taskbarButton) problems.push(`${name} has a taskbar button`)
    if (window.minimized) problems.push(`${name} is minimised (the window must stay visible so it can be watched)`)
    if (window.onPrimaryMonitor) problems.push(`${name} is on the primary monitor`)
  }
  return problems
}

/**
 * Null while the focus is as it was; otherwise the reason. The program taking the focus is always wrong; another window coming to the front
 * (the owner switched programs) is reported too unless the run allows it.
 */
export function focusProblem(baseline: ForegroundWindow, current: ForegroundWindow, programPids: ReadonlySet<number>, allowOtherChange: boolean): string | null {
  const describe = (window: ForegroundWindow) => `"${window.title}" (${window.className}, pid ${window.pid}, hwnd ${window.hwnd})`
  if (programPids.has(current.pid)) return `the program took the focus: the foreground window is ${describe(current)}`
  if (!allowOtherChange && current.hwnd !== baseline.hwnd) {
    return `the foreground window changed from ${describe(baseline)} to ${describe(current)} while the suite ran (not the program: another program or you; set CV_E2E_DESKTOP_ALLOW_FOREGROUND_CHANGE=1 to allow that)`
  }
  return null
}

/** The address Chromium's debugging port may listen on: loopback only. */
export function isLoopback(address: string): boolean {
  return address === '127.0.0.1' || address === '::1'
}
