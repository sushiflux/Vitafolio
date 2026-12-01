// The local copy of unsaved input in the real program: what was typed while the server did not take it stays in the program's own storage
// (WebView2, inside the data folder of the program), survives closing the program and starting it again, comes back into the field after the
// next sign-in and is then saved. The browser suite proves the logic in Chromium (autosave-exit.spec.ts); this proves that the storage of
// WebView2 really outlives the process.
import type { Page } from '@playwright/test'
import { expect, test } from './support/fixtures'
import { api, FIRST_PERSON, open, setUpProgram, signIn } from './support/flows'

const FIRST_NAME = /^(Vorname|First name)\b/
const draftKeys = (page: Page) => page.evaluate(() => Object.keys(localStorage).filter((key) => key.startsWith('cv.draft.') && key.includes('.personal')))

test('input the server did not take is still there after closing and starting the program, and is saved after signing in', async ({ desktop }) => {
  const first = await desktop.launch()
  const page = first.page
  await setUpProgram(page)
  const seeded = await api(page, 'PUT', '/api/profile', { firstName: 'Erika', lastName: 'Musterfrau', email: 'erika@example.com' })
  expect(seeded.status, `the profile was not saved: ${JSON.stringify(seeded.body)}`).toBe(200)

  await open(page, '/profile?tab=personal')
  const field = page.getByLabel(FIRST_NAME)
  await expect(field).toHaveValue('Erika')

  // The server refuses every save (the session ends behind the open page), so the typed text exists only as the local copy
  expect((await api(page, 'POST', '/api/auth/logout')).status).toBe(204)
  await field.fill('Zoe')
  await expect.poll(() => draftKeys(page), { message: 'the local copy exists' }).toHaveLength(1)
  // The storage of a web page belongs to its address (with the port): the same address after the restart is what keeps it
  const originBefore = new URL(page.url()).origin

  // The program is closed the way a person does it, then started again on the same folder
  const problems = await first.close()
  expect(problems).toEqual([])

  const second = await desktop.launch()
  const again = second.page
  await open(again, '/')
  await expect(again).toHaveURL(/\/login$/)
  const originAfter = new URL(again.url()).origin
  expect(await draftKeys(again), `the local copy survived the restart of the program (address before: ${originBefore}, after: ${originAfter})`).toHaveLength(1)
  await signIn(again, FIRST_PERSON.username, FIRST_PERSON.password)
  await expect(again.getByTestId('current-user')).toContainText(FIRST_PERSON.displayName)
  expect((await api(again, 'GET', '/api/profile')).body, 'the server never got it').toMatchObject({ firstName: 'Erika' })

  // The typed text is back in the field and saved by itself; the copy goes
  await open(again, '/profile?tab=personal')
  await expect(again.getByLabel(FIRST_NAME)).toHaveValue('Zoe')
  await expect.poll(async () => (await api(again, 'GET', '/api/profile')).body, { timeout: 20_000, message: 'the restored input reached the server' }).toMatchObject({ firstName: 'Zoe' })
  await expect.poll(() => draftKeys(again)).toHaveLength(0)
  expect(second.pageErrors).toEqual([])
})
