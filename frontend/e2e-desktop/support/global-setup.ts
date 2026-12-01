// Before the first test: forget a stop from an earlier run. Nothing is started here; every program start checks its own preconditions
// (second monitor, a build that knows the inactive window, a free debugging port) in desktop-app.ts.
import { rmSync } from 'node:fs'
import { STOP_FILE } from './desktop-app'

export default function globalSetup(): void {
  if (process.platform !== 'win32') throw new Error('The desktop suite drives the Windows program and runs on Windows only.')
  rmSync(STOP_FILE, { force: true })
}
