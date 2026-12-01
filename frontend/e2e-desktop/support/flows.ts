// Steps the desktop specs share. Everything goes through the page of the program (clicks, keys and requests of the page itself).
import { expect } from '@playwright/test'
import type { Page } from '@playwright/test'
import { field } from '../../e2e/support'

/** The fixed username of the program's administrator account. */
export const ADMIN_USERNAME = 'Administrator'
export const ADMIN_PASSWORD = 'administrator passphrase for the desktop suite'

export interface Person {
  username: string
  displayName: string
  password: string
}

/** The first person account of a test (made-up data). */
export const FIRST_PERSON: Person = { username: 'erika', displayName: 'Erika Beispiel', password: 'first person passphrase for the desktop suite' }
/** A second person, who registers herself. */
export const SECOND_PERSON: Person = { username: 'max', displayName: 'Max Beispiel', password: 'second person passphrase for the desktop suite' }

export interface ApiAnswer {
  status: number
  body: unknown
}

/** Calls the program's own API from the page (it carries the program's cookie, and the header every state-changing request needs). */
export async function api(page: Page, method: 'GET' | 'POST' | 'PUT' | 'DELETE', path: string, body?: unknown): Promise<ApiAnswer> {
  return page.evaluate(
    async ({ method, path, body }) => {
      const response = await fetch(path, {
        method,
        headers: { 'Content-Type': 'application/json', 'X-Cv-Request': '1' },
        ...(body === undefined ? {} : { body: JSON.stringify(body) }),
      })
      const text = await response.text()
      return { status: response.status, body: text === '' ? null : (JSON.parse(text) as unknown) }
    },
    { method, path, body },
  )
}

/** Opens a path of the program's own server (the page has no base address of its own: it is attached, not launched by Playwright). */
export async function open(page: Page, path: string): Promise<void> {
  await page.goto(new URL(path, page.url()).href)
}

/** The page asks the program who is signed in: 200, or 401 when nobody is. */
export const whoAmI = (page: Page) => api(page, 'GET', '/api/auth/me')

/**
 * First start through the program's own endpoint (what the setup page sends): creates the administrator and the first person and signs that
 * person in. For tests that are about something else than the setup.
 */
export async function setUpProgram(page: Page, person: Person = FIRST_PERSON): Promise<void> {
  const answer = await api(page, 'POST', '/api/setup/desktop', { adminPassword: ADMIN_PASSWORD, username: person.username, displayName: person.displayName, password: person.password })
  expect(answer.status, `the setup answered ${JSON.stringify(answer.body)}`).toBe(200)
  await open(page, '/')
  await expect(page.getByTestId('current-user')).toContainText(person.displayName)
}

/** Signs out with the button of the sidebar and waits for the sign-in page. */
export async function signOut(page: Page): Promise<void> {
  await page.getByTestId('sign-out').click()
  await expect(page).toHaveURL(/\/login$/)
}

/** Signs in on the sign-in page by typing into its fields. */
export async function signIn(page: Page, username: string, password: string): Promise<void> {
  await expect(page).toHaveURL(/\/login$/)
  await field(page, 'username').fill(username)
  await field(page, 'password').fill(password)
  await page.locator('button[type="submit"]').click()
}
