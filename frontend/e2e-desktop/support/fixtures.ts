// The fixture of the desktop specs: `desktop` is the test's share of the suite (its own data folder, the programs it starts). It closes every
// program, checks the focus a last time and removes the folder after the test, whether the test passed or not.
//
// Playwright's fixture callback is called `use`; the React hooks rule mistakes it for a hook.
/* eslint-disable react-hooks/rules-of-hooks */
import { test as base } from '@playwright/test'
import { DesktopSession } from './desktop-app'

export const test = base.extend<{ desktop: DesktopSession }>({
  // eslint-disable-next-line no-empty-pattern
  desktop: async ({}, use, testInfo) => {
    const session = DesktopSession.create()
    await use(session)
    if (testInfo.status !== testInfo.expectedStatus) await session.attachDiagnostics(testInfo)
    await session.end()
  },
})

export { expect } from '@playwright/test'
