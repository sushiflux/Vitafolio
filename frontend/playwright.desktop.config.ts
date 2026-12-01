import { defineConfig } from '@playwright/test'

// End-to-end suite of the REAL Windows program (WinForms + WebView2, src/Cv.Desktop): Playwright attaches to its WebView2 over the DevTools
// protocol (https://playwright.dev/docs/webview2). Not the browser suite of playwright.config.ts (e2e/, Docker). Run it with
// .\scripts\e2e-desktop.ps1 (builds the program, picks the monitor, cleans up) or `npm run test:e2e:desktop`.
//
// One worker: every test starts the program on a data folder of its own, and the program's debugging port is a fixed one (5247). The window is
// visible on the secondary monitor and can never take the focus (e2e-desktop/support/desktop-app.ts).
export default defineConfig({
  testDir: './e2e-desktop',
  testMatch: '**/*.spec.ts',
  // test-results/ is ignored by git and by the linters
  outputDir: './test-results/desktop',
  globalSetup: './e2e-desktop/support/global-setup.ts',
  globalTeardown: './e2e-desktop/support/global-teardown.ts',
  fullyParallel: false,
  workers: 1,
  retries: 0,
  forbidOnly: process.env.CI !== undefined,
  // Starting the program (database, server, WebView2) takes a while the first time; closing it gives the server up to a minute for its last backup
  timeout: 240_000,
  expect: { timeout: 15_000 },
  reporter: [['list']],
  use: { actionTimeout: 20_000, navigationTimeout: 30_000 },
})
