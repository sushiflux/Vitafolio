import { expect, test } from '@playwright/test'
import { ADMIN, apiOk, field, openApp, PERSON, signIn, signInComplete, SIGNED_OUT, signOut } from './support'

test.describe('signing in and out (own browser, the saved session stays untouched)', () => {
  test.use({ storageState: SIGNED_OUT })

  test('sign in, see the version, sign out, and the app is closed again', async ({ page }) => {
    // The running version is shown in the readable form: five segments, the channel symbol in parentheses behind them for everything but a
    // release, e.g. "v2026.11.12.13.557 (</>)" in the development environment (see scripts/version-display.sh). The sign-in page names it
    // below the card, and "Über" names the same one once signed in (the app itself has no footer).
    await page.goto('/login')
    const onSignIn = page.getByTestId('version')
    await expect(onSignIn).toHaveText(/^v\d{4}\.\d+\.\d+(\.\d+\.\d+)?( \(\S+\))?$/)
    const version = (await onSignIn.textContent())!.trim()
    await signInComplete(page)
    // An admin account only administers: signing in lands on the administration.
    await expect(page).toHaveURL(/\/admin(\?.*)?$/)
    await page.getByTestId('open-about').click()
    await expect(page.getByTestId('about-version')).toHaveText(version)
    await signOut(page)
    await page.goto('/settings')
    await expect(page).toHaveURL(/\/login$/)
  })

  test('a person lands on the overview after signing in, an administrator on the administration', async ({ page }) => {
    await signInComplete(page, PERSON)
    await expect(page).toHaveURL(/\/$/)
    await expect(page.locator('nav a[href="/admin"]')).toHaveCount(0)
    await signOut(page)
    await signInComplete(page, ADMIN)
    await expect(page).toHaveURL(/\/admin(\?.*)?$/)
    await expect(page.locator('nav a[href="/profile"]')).toHaveCount(0)
  })

  test('a wrong password is answered specifically, in a copyable notice, and keeps the form', async ({ page }) => {
    await signIn(page, 'definitely not the password')
    const notice = page.getByTestId('error-notice')
    await expect(notice).toContainText('Benutzername oder Passwort ist falsch')
    await expect(notice.getByTestId('copy-button')).toBeVisible()
    await expect(field(page, 'username')).toHaveValue(ADMIN.username)
  })

  test('somebody who is not signed in is sent to the sign-in and back afterwards', async ({ page }) => {
    await page.goto('/settings?tab=appearance')
    await expect(page).toHaveURL(/\/login$/)
    await field(page, 'username').fill(ADMIN.username)
    await field(page, 'password').fill(ADMIN.password)
    await page.locator('button[type="submit"]').click()
    await expect(page).toHaveURL(/\/settings\?tab=appearance$/)
  })
})

test('the status screens exist: an unknown address is a 404, /error/503 shows the unavailable screen', async ({ page }) => {
  await page.goto('/this/does/not/exist')
  await expect(page.getByTestId('error-screen-404')).toBeVisible()
  await page.goto('/error/503')
  await expect(page.getByTestId('error-screen-503')).toBeVisible()
})

test('the theme switch applies at once and survives a reload (the administrator has it too)', async ({ page }) => {
  await openApp(page, '/admin')
  await page.getByRole('radio', { name: 'Dunkel' }).click()
  await expect(page.locator('html')).toHaveAttribute('data-theme', 'dark')
  await page.reload()
  await expect(page.locator('html')).toHaveAttribute('data-theme', 'dark')
  await expect(page.getByRole('radio', { name: 'System' })).toHaveCount(0)
  // Back to what the account had before (the server's default is "system", which the interface turns into the system's own look once):
  // clicking "Hell" would leave a saved choice behind that wins over the system for every later test of the administrator.
  await apiOk(page, 'PUT', '/api/account/preferences', { theme: 'system' })
})
