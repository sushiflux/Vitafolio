// Looks at the Windows desktop through probe.ps1 (read-only; "closeWindows" only asks the program's own windows to close). Every call is
// its own short PowerShell process without a console window, so nothing here can take the focus.
import { spawnSync } from 'node:child_process'
import { join } from 'node:path'

const PROBE = join(import.meta.dirname, 'probe.ps1')

export interface ForegroundWindow {
  hwnd: string
  pid: number
  className: string
  title: string
}

export interface TopLevelWindow {
  hwnd: string
  className: string
  /** WS_EX_NOACTIVATE: a click never activates the window. */
  noActivate: boolean
  toolWindow: boolean
  hasOwner: boolean
  /** Windows shows a taskbar button for this window. */
  taskbarButton: boolean
  minimized: boolean
  onPrimaryMonitor: boolean
  left: number
  top: number
  right: number
  bottom: number
}

export interface ProcessInfo {
  pid: number
  name: string
}

export interface Listener {
  address: string
  pid: number
}

function run(args: string[]): string {
  const result = spawnSync('powershell.exe', ['-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', PROBE, ...args], {
    encoding: 'utf8',
    windowsHide: true,
    timeout: 60_000,
  })
  if (result.status !== 0) throw new Error(`probe.ps1 ${args.join(' ')} failed (exit ${String(result.status)}): ${result.stderr || result.stdout}`)
  return result.stdout.trim()
}

export const foregroundWindow = (): ForegroundWindow => JSON.parse(run(['-Action', 'foreground'])) as ForegroundWindow
/** The monitor for the program's windows (never the main screen; throws when there is no other one), see scripts/monitor-pick.ps1. */
export const resolveMonitor = (named: string): { device: string; note: string | null; description: string } => {
  const answer = JSON.parse(run(['-Action', 'monitor', '-Pattern', named === '' ? 'auto' : named])) as { Device: string; Note: string | null; Description: string }
  return { device: answer.Device, note: answer.Note, description: answer.Description }
}
export const windowsOf = (pid: number): TopLevelWindow[] => JSON.parse(run(['-Action', 'windows', '-ProcessId', String(pid)])) as TopLevelWindow[]
export const processTree = (pid: number): ProcessInfo[] => JSON.parse(run(['-Action', 'tree', '-ProcessId', String(pid)])) as ProcessInfo[]
/** Processes (not PowerShell) whose command line contains the text, e.g. a data folder only one test run uses. */
export const processesWithCommandLine = (text: string): ProcessInfo[] => JSON.parse(run(['-Action', 'find', '-Pattern', text])) as ProcessInfo[]
export const listeners = (port: number): Listener[] => JSON.parse(run(['-Action', 'listener', '-Port', String(port)])) as Listener[]
/** Posts WM_CLOSE to the visible top-level windows of the process (the way the close button does); returns how many were asked. */
export const closeWindows = (pid: number): number => Number(run(['-Action', 'close', '-ProcessId', String(pid)]))

/** True while the process exists (tasklist, no console window); with its image name, only when the pid still belongs to that program (pids are reused). */
export function processAlive(pid: number, imageName?: string): boolean {
  const result = spawnSync('tasklist', ['/FI', `PID eq ${pid}`, '/NH', '/FO', 'CSV'], { encoding: 'utf8', windowsHide: true })
  return result.stdout.split(/\r?\n/).some((line) => line.includes(`,"${pid}",`) && (imageName === undefined || line.toLowerCase().startsWith(`"${imageName.toLowerCase()}"`)))
}

/** Ends a process and everything it started (only ever called with pids this suite started itself). */
export function killTree(pid: number): void {
  spawnSync('taskkill', ['/PID', String(pid), '/T', '/F'], { windowsHide: true })
}
