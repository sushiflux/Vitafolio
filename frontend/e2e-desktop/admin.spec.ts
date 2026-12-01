// The administrator of the real program only administers: the sign-in leads to the administration, and no page or endpoint with application
// data is open to the account.
import { expect, test } from './support/fixtures'
import { ADMIN_PASSWORD, ADMIN_USERNAME, api, open, setUpProgram, signIn, signOut } from './support/flows'

test('the administrator signs in and reaches only the administration, no content pages', async ({ desktop }) => {
  const app = await desktop.launch()
  const page = app.page
  await setUpProgram(page)
  await signOut(page)

  await signIn(page, ADMIN_USERNAME, ADMIN_PASSWORD)
  await expect(page).toHaveURL(/\/admin(\?.*)?$/)
  await expect(page.locator('nav a[href="/admin"]')).toBeVisible()
  await expect(page.locator('nav a[href="/profile"]')).toHaveCount(0)

  // Every page with application data leads back to the administration
  for (const path of ['/', '/profile', '/applications', '/cover-letters', '/export']) {
    await open(page, path)
    await expect(page, `${path} must lead to the administration`).toHaveURL(/\/admin(\?.*)?$/)
  }
  // And the server says no to the data itself
  const profile = await api(page, 'GET', '/api/profile')
  expect(profile.status).toBe(403)
  expect(profile.body).toMatchObject({ code: 'auth.admin_no_content' })
  expect(app.pageErrors).toEqual([])
})
