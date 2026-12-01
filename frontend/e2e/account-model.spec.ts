import { expect, test } from '@playwright/test'
import type { Page } from '@playwright/test'
import { LANGUAGES, labelsFor } from './labels'
import {
  ADMIN,
  apiCall,
  apiOk,
  createUser,
  expectNothingMoves,
  field,
  findUser,
  openApp,
  PERSON,
  PERSON_STATE,
  removeUsers,
  savedSessionContext,
  settledLayout,
  signedInContext,
  SIGNED_OUT,
} from './support'

// The account model: an admin account only administers the app and has no application data; a person account works as before.
//  - the administrator sees the administration (its topics as sub-entries of the sidebar tree, the tab bar only while the sidebar is
//    collapsed) and "Mein Konto", and nothing else; every content page leads back to /admin, every content endpoint answers 403
//    `auth.admin_no_content`
//  - the role "Administrator" is locked (visible, with its reason in the app's own tooltip) for an account that has application data
//  - without an active admin the sign-in page of a server that has accounts says so and points to the setup
// The default session of the suite is the administrator's; a person's tests ask for PERSON_STATE.

const t = labelsFor('de')
const CONTENT_PAGES = ['/', '/profile', '/cover-letters', '/applications', '/export', '/guide'] as const
const ADMIN_TABS = ['users', 'settings', 'updates', 'activity', 'backups'] as const

// ---- the administrator sees only the administration ----------------------------------------------------------------------------------

test.describe('the administrator', () => {
  test('has only the administration in the sidebar: its topics as sub-entries, no content entries, "Mein Konto" instead of "Einstellungen"', async ({ page }) => {
    await openApp(page, '/admin?tab=users')
    const sidebar = page.locator('aside')
    await expect(sidebar.getByRole('link', { name: t('nav.admin'), exact: true })).toBeVisible()
    // Nothing with application data: no overview, profile, letters, applications, export, guide - and no AI settings
    for (const path of CONTENT_PAGES) await expect(sidebar.locator(`a[href="${path}"]`), `the sidebar has no link to ${path}`).toHaveCount(0)
    await expect(sidebar.getByRole('button', { name: t('nav.aiSettings') })).toHaveCount(0)
    // The topics of the administration are the sub-entries of its row, the open one marked
    const topics = page.getByRole('navigation', { name: t('admin.sections') })
    for (const tab of ADMIN_TABS) await expect(topics.getByRole('link', { name: t(`admin.tabs.${tab}`), exact: true })).toBeVisible()
    await expect(topics.getByRole('link', { name: t('admin.tabs.users'), exact: true })).toHaveAttribute('aria-current', 'page')
    await topics.getByRole('link', { name: t('admin.tabs.backups'), exact: true }).click()
    await expect(page).toHaveURL(/\/admin\?tab=backups$/)
    await expect(topics.getByRole('link', { name: t('admin.tabs.backups'), exact: true })).toHaveAttribute('aria-current', 'page')
    await expect(page.getByTestId('week-preview')).toBeVisible()
    // The manual stays in the sidebar, the helper is the question mark in the page header (they explain the app, they hold no data)
    await expect(sidebar.getByTestId('open-handbook')).toBeVisible()
    await expect(sidebar.getByTestId('open-help')).toHaveCount(0)
    await expect(page.getByTestId('page-help-hints')).toBeVisible()

    // The own area is "Mein Konto", not "Einstellungen"
    const own = sidebar.locator('a[href^="/settings"]').first()
    await expect(own).toHaveText(t('nav.account'))
    await own.click()
    await expect(page.getByRole('heading', { level: 1, name: t('settings.accountTitle') })).toBeVisible()
    await expect(page.getByRole('tab', { name: 'Sicherheit' })).toBeVisible()
  })

  test('the tab bar of the administration shows only while the sidebar is collapsed', async ({ page }) => {
    await openApp(page, '/admin?tab=users')
    // Expanded sidebar: the topics are in the sidebar, the page has no second bar for them
    await expect(page.getByRole('navigation', { name: t('admin.sections') })).toBeVisible()
    await expect(page.getByRole('tablist')).toHaveCount(0)

    await page.getByTestId('sidebar-collapse').click()
    const bar = page.getByRole('tablist', { name: t('admin.title') })
    await expect(bar).toBeVisible()
    for (const tab of ADMIN_TABS) await expect(bar.getByRole('tab', { name: new RegExp(t(`admin.tabs.${tab}`)) })).toBeVisible()
    await expect(bar.getByRole('tab', { name: new RegExp(t('admin.tabs.users')) })).toHaveAttribute('aria-selected', 'true')
    await bar.getByRole('tab', { name: new RegExp(t('admin.tabs.activity')) }).click()
    await expect(page).toHaveURL(/\/admin\?tab=activity$/)
    await expect(page.getByTestId('activity-table')).toBeVisible()

    // Expanded again (the choice is remembered per browser, so the test puts it back): the topic is marked in the sidebar
    await page.getByTestId('sidebar-collapse').click()
    await expect(page.getByRole('tablist')).toHaveCount(0)
    await expect(page.getByRole('navigation', { name: t('admin.sections') }).getByRole('link', { name: t('admin.tabs.activity'), exact: true })).toHaveAttribute('aria-current', 'page')
  })

  for (const path of CONTENT_PAGES) {
    test(`is sent from ${path} to the administration`, async ({ page }) => {
      await page.goto(path)
      await expect(page).toHaveURL(/\/admin(\?.*)?$/)
      await expect(page.getByTestId('current-user')).toBeVisible()
      await expect(page.getByTestId('error-screen-403')).toHaveCount(0)
      await expect(page.getByRole('heading', { level: 1, name: t('admin.title') })).toBeVisible()
    })
  }

  test('is refused by the server for every content endpoint with its own code, and still has the administration', async ({ page }) => {
    for (const path of ['/api/profile', '/api/applications', '/api/cover-letters', '/api/attachments', '/api/ai/config']) {
      const answer = await apiCall<{ code?: string }>(page, 'GET', path)
      expect(answer.status, `GET ${path}`).toBe(403)
      expect(answer.body, `GET ${path}`).toMatchObject({ code: 'auth.admin_no_content' })
    }
    const write = await apiCall<{ code?: string }>(page, 'PUT', '/api/profile', { firstName: 'Nope', lastName: 'Nope' })
    expect(write.status).toBe(403)
    expect(write.body).toMatchObject({ code: 'auth.admin_no_content' })
    // The administration and the own account stay open
    expect((await apiCall(page, 'GET', '/api/admin/users')).status).toBe(200)
    expect((await apiCall(page, 'GET', '/api/auth/me')).status).toBe(200)
  })
})

test.describe('a person', () => {
  test.use({ storageState: PERSON_STATE })

  test('has the application, "Einstellungen" and no administration', async ({ page }) => {
    await openApp(page, '/', PERSON)
    await expect(page).toHaveURL(/\/$/)
    const sidebar = page.locator('aside')
    for (const path of ['/', '/profile', '/cover-letters', '/applications', '/export', '/guide']) await expect(sidebar.locator(`a[href="${path}"]`).first(), path).toBeVisible()
    await expect(sidebar.getByRole('button', { name: t('nav.aiSettings') })).toBeVisible()
    await expect(sidebar.locator('a[href="/admin"]')).toHaveCount(0)
    const own = sidebar.locator('a[href^="/settings"]').first()
    await expect(own).toHaveText(t('nav.settings'))
    await own.click()
    await expect(page.getByRole('heading', { level: 1, name: t('settings.title') })).toBeVisible()
  })

  test('is refused by the server for the administration and served for its own content', async ({ browser }) => {
    const context = await savedSessionContext(browser, PERSON_STATE)
    try {
      for (const path of ['/api/admin/users', '/api/admin/settings', '/api/admin/backups']) expect((await apiCall(context, 'GET', path)).status, path).toBe(403)
      for (const path of ['/api/profile', '/api/applications', '/api/cover-letters']) expect((await apiCall(context, 'GET', path)).status, path).toBe(200)
    } finally {
      await context.close()
    }
  })
})

// ---- the role "Administrator" is locked for an account with application data -----------------------------------------------------------

const WITH_CONTENT = 'e2e-role-content'
const WITHOUT_CONTENT = 'e2e-role-empty'

test.describe('the role of an account', () => {
  test.beforeEach(async ({ page }) => {
    await removeUsers(page, WITH_CONTENT, WITHOUT_CONTENT)
  })
  test.afterEach(async ({ page }) => {
    await removeUsers(page, WITH_CONTENT, WITHOUT_CONTENT)
  })

  for (const language of LANGUAGES) {
    test(`"Administrator" is locked with its reason for an account with application data, and free for an empty one (${language})`, async ({ page, browser }) => {
      const text = labelsFor(language)
      await page.addInitScript((value) => localStorage.setItem('cv.language', value), language)
      await createUser(page, WITH_CONTENT, { displayName: 'Carla Inhalt' })
      await createUser(page, WITHOUT_CONTENT, { displayName: 'Nils Leer' })
      // Carla writes the first entry of her profile: from now on the account has application data.
      const carla = await signedInContext(browser, WITH_CONTENT)
      await apiOk(carla.context, 'PUT', '/api/profile', { firstName: 'Carla', lastName: 'Inhalt', professionalTitle: 'Beispielberufsbezeichnung', email: 'carla@example.com' })
      await carla.context.close()
      await expect.poll(async () => (await findUser(page, WITH_CONTENT))?.hasContent, { message: 'the list reports the content' }).toBe(true)
      expect((await findUser(page, WITHOUT_CONTENT))?.hasContent).toBe(false)

      await openApp(page, '/admin?tab=users')
      await page.getByTestId(`edit-${WITH_CONTENT}`).click()
      const dialog = page.getByRole('dialog')
      const adminRole = dialog.getByRole('radio', { name: text('roles.admin'), exact: true })
      const userRole = dialog.getByRole('radio', { name: text('roles.user'), exact: true })
      await expect(adminRole).toBeVisible()
      await expect(adminRole).toHaveAttribute('aria-disabled', 'true')
      await expect(adminRole).toHaveAttribute('aria-description', text('admin.users.roleLocked'))
      await expect(userRole).toHaveAttribute('aria-checked', 'true')

      // The reason shows in the app's own tooltip, and neither it nor a click moves anything
      const before = await settledLayout(page)
      await expectNothingMoves(
        page,
        'the reason of the locked role in the own tooltip',
        async () => {
          await adminRole.hover()
          await expect(page.getByTestId('own-tip')).toHaveText(text('admin.users.roleLocked'))
        },
        before,
      )
      // A click on the locked option does nothing (forced: the option is aria-disabled, so a normal click would wait for it)
      await adminRole.click({ force: true })
      await expect(userRole).toHaveAttribute('aria-checked', 'true')
      await expect(adminRole).toHaveAttribute('aria-checked', 'false')
      await page.keyboard.press('Escape')
      await expect(dialog).toBeHidden()

      // The server refuses it as well, with its own code, and nothing changed
      const carlaRow = (await findUser(page, WITH_CONTENT))!
      const refused = await apiCall<{ code?: string }>(page, 'PATCH', `/api/admin/users/${carlaRow.id}`, { role: 'admin' })
      expect(refused.status).toBe(409)
      expect(refused.body).toMatchObject({ code: 'user.role_has_content' })
      expect((await findUser(page, WITH_CONTENT))?.role).toBe('user')

      // An account without application data can become an administrator: the option is free
      await page.getByTestId(`edit-${WITHOUT_CONTENT}`).click()
      const freeAdminRole = dialog.getByRole('radio', { name: text('roles.admin'), exact: true })
      await expect(freeAdminRole).toBeVisible()
      await expect(freeAdminRole).not.toHaveAttribute('aria-disabled', 'true')
      await freeAdminRole.click()
      await expect(freeAdminRole).toHaveAttribute('aria-checked', 'true')
      await dialog.locator('button[type="submit"]').click()
      // Becoming an administrator is confirmed with the acting administrator's own password
      await field(page, 'reauthPassword').fill(ADMIN.password)
      await page.getByTestId('reauth-confirm').click()
      await expect(dialog).toBeHidden()
      await expect.poll(async () => (await findUser(page, WITHOUT_CONTENT))?.role).toBe('admin')
    })
  }

  test('the create dialog offers the role "Administrator" freely (a new account has no data)', async ({ page }) => {
    await openApp(page, '/admin?tab=users')
    await page.getByTestId('create-user').click()
    const dialog = page.getByRole('dialog')
    const adminRole = dialog.getByRole('radio', { name: t('roles.admin'), exact: true })
    await expect(adminRole).not.toHaveAttribute('aria-disabled', 'true')
    await adminRole.click()
    await expect(adminRole).toHaveAttribute('aria-checked', 'true')
    await expect(dialog.getByText(t('admin.users.roleHint.admin'))).toBeVisible()
  })
})

// ---- the sign-in page of a server that has accounts but no admin ----------------------------------------------------------------------
// The suite cannot cheaply put the real instance into this state (the last admin cannot be removed or demoted, and a restore of an edited
// backup would leave the instance without the administrator the other specs need). So the one answer that decides it, GET /api/bootstrap,
// is replaced in the browser by the real answer with `setupRequired: true`; the UI side (notice, link, the way to the setup page) is
// real, the server side is covered by the server tests.

async function stubBootstrap(page: Page, patch: Record<string, unknown>) {
  // The real answer of this instance, with the changed facts (fetched once up front, not per request)
  const real = (await (await page.request.get('/api/bootstrap')).json()) as object
  await page.route('**/api/bootstrap', (route) => route.fulfill({ status: 200, contentType: 'application/json', json: { ...real, ...patch } }))
}

test.describe('sign-in without an active admin', () => {
  test.use({ storageState: SIGNED_OUT, viewport: { width: 1024, height: 768 } })

  test('a set-up instance shows no notice', async ({ page }) => {
    await page.goto('/login')
    await expect(field(page, 'username')).toBeVisible()
    await expect(page.getByTestId('login-no-admin')).toHaveCount(0)
  })

  test('with accounts but no admin the sign-in stays reachable, says so and leads to the setup', async ({ page }) => {
    await stubBootstrap(page, { setupRequired: true, hasAccounts: true, setupTokenRequired: true, registrationOpen: false })
    await page.goto('/login')
    await expect(field(page, 'username')).toBeVisible()
    const notice = page.getByTestId('login-no-admin')
    await expect(notice).toContainText(t('login.noAdmin'))
    await notice.getByRole('link', { name: t('login.noAdminLink') }).click()
    await expect(page).toHaveURL(/\/setup$/)
    // The setup for a missing admin (not the first start): its own intro, the setup code field, the hint on what the account is
    await expect(page.getByText(t('setup.introNoAdmin'))).toBeVisible()
    await expect(field(page, 'setupToken')).toBeVisible()
    await expect(page.getByText(t('setup.adminHint'))).toBeVisible()
  })

  test('without any account the setup is the only way: the sign-in leads to it', async ({ page }) => {
    await stubBootstrap(page, { setupRequired: true, hasAccounts: false, setupTokenRequired: true, registrationOpen: false })
    await page.goto('/login')
    await expect(page).toHaveURL(/\/setup$/)
    await expect(page.getByText(t('setup.intro'), { exact: true })).toBeVisible()
    await expect(page.getByTestId('login-no-admin')).toHaveCount(0)
  })

  for (const language of LANGUAGES) {
    test(`the notice moves nothing: typing and a failed sign-in below it (${language})`, async ({ page }) => {
      await page.addInitScript((value) => localStorage.setItem('cv.language', value), language)
      await stubBootstrap(page, { setupRequired: true, hasAccounts: true, setupTokenRequired: true, registrationOpen: false })
      await page.goto('/login')
      await expect(page.getByTestId('login-no-admin')).toBeVisible()
      await expect(field(page, 'username')).toBeVisible()
      const before = await settledLayout(page)
      await expectNothingMoves(page, 'typing a username', () => field(page, 'username').pressSequentially('nobody'), before)
      await expectNothingMoves(page, 'username emptied again', () => field(page, 'username').fill(''), before)
      await expectNothingMoves(
        page,
        'wrong credentials answered by the server',
        async () => {
          await field(page, 'username').fill('nobody-here')
          await field(page, 'password').fill('whatever whatever whatever')
          await page.locator('button[type="submit"]').click()
          await expect(page.getByTestId('error-notice')).toBeVisible()
        },
        before,
      )
    })
  }
})
