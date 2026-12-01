// After the last test: whatever of this run's programs is still alive (a crashed worker, a timeout) is ended, and the run's folder removed.
import { rmSync } from 'node:fs'
import { basename } from 'node:path'
import { killRunLeftovers, runRoot } from './desktop-app'

export default function globalTeardown(): void {
  const root = runRoot()
  const ended = killRunLeftovers(root)
  if (ended > 0) console.warn(`[e2e-desktop] ${ended} process(es) of this run were still alive and have been ended.`)
  // Only a folder this suite made (its name says so): never whatever else CV_E2E_DESKTOP_ROOT might point at
  if (basename(root).toLowerCase().startsWith('cv-e2e-desktop')) rmSync(root, { recursive: true, force: true })
}
