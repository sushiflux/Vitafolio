// First start of the real program on an empty data folder: the setup page, the admin account and the first person.
import { existsSync } from 'node:fs'
import { join } from 'node:path'
import { field } from '../e2e/support'
import { expect, test } from './support/fixtures'
import { ADMIN_PASSWORD, ADMIN_USERNAME, FIRST_PERSON } from './support/flows'

test('the first start sets the program up (admin account and first person) and opens the app', async ({ desktop }) => {
  const app = await desktop.launch()
  const page = app.page

  // An empty folder: the program asks for its setup, there is nothing to sign in to
  await expect(page).toHaveURL(/\/setup$/)
  await expect(page.getByTestId('desktop-setup')).toBeVisible()
  await expect(field(page, 'adminUsername')).toHaveValue(ADMIN_USERNAME)
  await expect(field(page, 'adminUsername')).toHaveJSProperty('readOnly', true)

  // The message about a too short password shows while typing, before the field is left or anything is clicked
  await field(page, 'adminPassword').pressSequentially('abcde')
  await expect(page.getByText(/Zu kurz: 5 von mindestens/)).toBeVisible()
  await field(page, 'adminPassword').fill('')

  await field(page, 'adminPassword').fill(ADMIN_PASSWORD)
  await field(page, 'adminRepeat').fill(ADMIN_PASSWORD)
  await field(page, 'displayName').fill(FIRST_PERSON.displayName)
  await field(page, 'username').fill(FIRST_PERSON.username)
  await field(page, 'password').fill(FIRST_PERSON.password)
  await field(page, 'repeat').fill(FIRST_PERSON.password)
  await page.locator('button[type="submit"]').click()

  // The person is signed in and has the application's pages, not the administration
  await expect(page.getByTestId('current-user')).toContainText(FIRST_PERSON.displayName)
  await expect(page).toHaveURL(`${app.origin}/`)
  await expect(page.locator('nav a[href="/profile"]')).toBeVisible()
  await expect(page.locator('nav a[href="/admin"]')).toHaveCount(0)
  expect(app.pageErrors).toEqual([])
  expect(app.policyMessages).toEqual([])
  // The program really worked in the test's own folder
  expect(existsSync(join(desktop.dataDir, 'app.db'))).toBe(true)
})
