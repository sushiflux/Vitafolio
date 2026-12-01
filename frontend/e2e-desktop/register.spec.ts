// A second person registers herself on the sign-in page of the real program (always allowed in the Windows program).
import { field } from '../e2e/support'
import { expect, test } from './support/fixtures'
import { FIRST_PERSON, SECOND_PERSON, setUpProgram, signOut } from './support/flows'

test('a second person registers from the sign-in page and lands in her own account', async ({ desktop }) => {
  const app = await desktop.launch()
  const page = app.page
  await setUpProgram(page)
  await signOut(page)

  await page.locator('a[href="/register"]').click()
  await expect(page).toHaveURL(/\/register$/)
  // The address changes before the page does (the router swaps the page a moment later), and the sign-in page has a field "username" as
  // well: only the registration page has "displayName", so its field is the sign that the page to fill in is the one on screen.
  await expect(field(page, 'displayName')).toBeVisible()
  await field(page, 'username').fill(SECOND_PERSON.username)
  await field(page, 'displayName').fill(SECOND_PERSON.displayName)
  await field(page, 'password').fill(SECOND_PERSON.password)
  await field(page, 'repeat').fill(SECOND_PERSON.password)
  await page.locator('button[type="submit"]').click()

  await expect(page.getByTestId('current-user')).toContainText(SECOND_PERSON.displayName)
  await expect(page.getByTestId('current-user')).not.toContainText(FIRST_PERSON.displayName)
  await expect(page).toHaveURL(`${app.origin}/`)
  await expect(page.locator('nav a[href="/profile"]')).toBeVisible()
  await expect(page.locator('nav a[href="/admin"]')).toHaveCount(0)
  expect(app.pageErrors).toEqual([])
})
