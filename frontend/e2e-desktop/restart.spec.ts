// Closing the program and starting it again on the same data folder: the data stays, every session is ended, signing in works again.
import { field } from '../e2e/support'
import { expect, test } from './support/fixtures'
import { FIRST_PERSON, open, setUpProgram, signIn, whoAmI } from './support/flows'

test('after a restart on the same folder the sessions are ended and signing in works again', async ({ desktop }) => {
  const first = await desktop.launch()
  await setUpProgram(first.page)
  expect((await whoAmI(first.page)).status).toBe(200)

  // The window is closed the way a person does it (the server stops and makes its last backup); then the same folder is started again
  const problems = await first.close()
  expect(problems).toEqual([])

  const second = await desktop.launch()
  const page = second.page
  // Not the setup (the folder is set up), and not signed in: the session ended with the first program
  await open(page, '/')
  await expect(page).toHaveURL(/\/login$/)
  expect((await whoAmI(page)).status).toBe(401)
  await expect(field(page, 'username')).toBeVisible()

  await signIn(page, FIRST_PERSON.username, FIRST_PERSON.password)
  await expect(page.getByTestId('current-user')).toContainText(FIRST_PERSON.displayName)
  expect((await whoAmI(page)).status).toBe(200)
  expect(second.pageErrors).toEqual([])
})
