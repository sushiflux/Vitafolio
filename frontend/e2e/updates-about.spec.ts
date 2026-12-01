import { expect, test as plain } from '@playwright/test'
import { test } from './fixtures'
import { labelsFor } from './labels'
import { apiCall, apiOk, openApp, openAs, PERSON, PERSON_STATE, SIGNED_OUT } from './support'

// The update settings (channel, automatic check), the "About" page with its update slot (version, licence, source, components, what is
// new), the manual in the app and the role rules around them. The E2E server is a development build without access to the release feed: it must say so
// instead of looking for updates.

const t = labelsFor('de')

interface UpdateStatus {
  channel: 'none' | 'beta' | 'nightly'
  currentVersion: string
  state: string
  dockerImage: string
  dockerTag: string
  error: string | null
  host: string
  autoCheck: 'startup' | 'daily' | 'weekly' | 'manual'
}

const statusOf = (who: Parameters<typeof apiOk>[0]) => apiOk<UpdateStatus>(who, 'GET', '/api/updates/status')

plain.describe('update page (administration, server mode)', () => {
  plain.afterEach(async ({ page }) => {
    // Whatever a test chose: the default schedule is put back (the channel of a server is its image's and cannot be chosen)
    await apiOk(page, 'PUT', '/api/admin/updates/auto-check', { mode: 'startup' })
  })

  plain('a development build says so and offers nothing; searching changes nothing and fails nowhere', async ({ page }) => {
    await openApp(page, '/admin?tab=updates')
    await expect(page.getByTestId('admin-updates')).toBeVisible()
    await expect(page.getByText(t('updates.state.devBuild'))).toBeVisible()
    // The version is the one the info icon of the sidebar names (its own tooltip)
    const shown = (await page.getByTestId('updates-current').textContent())!.trim()
    await page.getByTestId('open-about').hover()
    await expect(page.getByTestId('sidebar-tip')).toContainText(shown)
    await page.getByTestId('updates-check').click()
    await expect(page.getByText(t('updates.state.devBuild'))).toBeVisible()
    await expect(page.getByTestId('error-notice')).toHaveCount(0)
    // Nothing on offer: the info icon of the sidebar carries no mark (UpdateInfoLink sets data-update-mark to 'none') and draws none
    await expect(page.getByTestId('update-mark')).toHaveCount(0)
    await expect(page.getByTestId('open-about')).toHaveAttribute('data-update-mark', 'none')
    // No release feed was asked for in a development build: the answer is the dev state, not an error from the network
    const status = await statusOf(page)
    expect(status.state).not.toBe('error')
    expect(status.error).toBeNull()
  })

  plain('a server shows its channel read only, from its image tag, and the steps with the command for it', async ({ page }) => {
    await openApp(page, '/admin?tab=updates')
    const channel = page.getByTestId('update-channel')
    const status = await statusOf(page)
    await expect(page.getByTestId('update-channel-readonly')).toContainText(t(`updates.channel.${status.channel}`))
    await expect(page.getByTestId('update-channel-image')).toContainText(`:${status.dockerTag}`)
    await expect(page.getByTestId('docker-command')).toContainText(`:${status.dockerTag}`)
    // Read only: there is nothing to choose on a server, and the server refuses a change of it
    await expect(channel.getByRole('radio')).toHaveCount(0)
    const refused = await apiCall(page, 'PUT', '/api/admin/updates/channel', { channel: status.channel === 'beta' ? 'nightly' : 'beta' })
    expect(refused.status).toBe(409)
    expect((await statusOf(page)).channel).toBe(status.channel)
  })

  plain('the automatic check is chosen in four steps, explains itself and survives a reload', async ({ page }) => {
    await openApp(page, '/admin?tab=updates')
    await expect(page.getByRole('radio', { name: t('updates.auto.startup') })).toHaveAttribute('aria-checked', 'true')
    await expect(page.getByTestId('update-auto-check-text')).toHaveText(t('updates.auto.startupText'))

    await page.getByRole('radio', { name: t('updates.auto.weekly') }).click()
    await expect(page.getByTestId('update-auto-check-text')).toHaveText(t('updates.auto.weeklyText'))
    await expect.poll(async () => (await statusOf(page)).autoCheck).toBe('weekly')

    await page.reload()
    await expect(page.getByRole('radio', { name: t('updates.auto.weekly') })).toHaveAttribute('aria-checked', 'true')
    expect((await apiCall(page, 'PUT', '/api/admin/updates/auto-check', { mode: 'hourly' })).status).toBe(400)
  })
})

test.describe('role rules', () => {
  test('a normal account has no update administration: the page is closed, the API says no, and the status carries no failure text', async ({ member }) => {
    const { page } = member
    await openAs(page, 'Erika Mustermann', '/')
    await expect(page.getByRole('link', { name: t('nav.admin') })).toHaveCount(0)
    await page.goto('/admin?tab=updates')
    await expect(page.getByTestId('admin-updates')).toHaveCount(0)
    expect((await apiCall(page, 'PUT', '/api/admin/updates/channel', { channel: 'beta' })).status).toBe(403)
    expect((await apiCall(page, 'POST', '/api/admin/updates/check')).status).toBe(403)
    expect((await apiCall(page, 'POST', '/api/admin/updates/install')).status).toBe(403)
    expect((await apiCall(page, 'POST', '/api/admin/updates/download')).status).toBe(403)
    expect((await apiCall(page, 'PUT', '/api/admin/updates/install-on-exit', { enabled: true })).status).toBe(403)
    expect((await apiCall(page, 'PUT', '/api/admin/updates/auto-check', { mode: 'daily' })).status).toBe(403)
    expect((await apiCall(page, 'GET', '/api/admin/updates/changes?lang=de')).status).toBe(403)
    // The status itself is readable for everybody who is signed in, without the failure text
    const status = await statusOf(page)
    expect(status.error).toBeNull()
  })

  plain.describe('signed out', () => {
    plain.use({ storageState: SIGNED_OUT })
    plain('nobody who is not signed in gets the update status or the notes', async ({ request }) => {
      for (const path of ['/api/updates/status', '/api/whats-new', '/api/docs/handbook?lang=de', '/api/docs/handbook/html?lang=de']) {
        const response = await request.get(path, { headers: { 'X-Cv-Request': '1' } })
        expect(response.status(), path).toBe(401)
      }
    })
  })
})

plain.describe('About', () => {
  plain('version, licence, source link and the notes of this version', async ({ page }) => {
    await openApp(page, '/about')
    await expect(page.getByTestId('about')).toBeVisible()
    await expect(page.getByTestId('about-wordmark')).toBeVisible()
    // The running version as the server writes it, whole (with its channel symbol)
    const running = await apiOk<{ version: string; short: string }>(page, 'GET', '/api/version')
    expect((await page.getByTestId('about-version').textContent())!.trim()).toBe(running.version)
    await expect(page.getByTestId('about-credit')).toContainText('♥')
    // The licence obliges the program to offer its source: a real link that opens elsewhere without handing over the window
    const source = page.getByTestId('about-source')
    await expect(source).toHaveAttribute('href', /^https:\/\//)
    await expect(source).toHaveAttribute('target', '_blank')
    await expect(source).toHaveAttribute('rel', /noopener/)
    await expect(page.getByText('AGPL-3.0-only').first()).toBeVisible()

    await page.getByTestId('about-whats-new').click()
    // A development build has no notes of its own: the dialog says so calmly (the notes of a real version are covered by the server tests)
    const notes = page.getByRole('dialog')
    await expect(notes).toBeVisible()
    await expect(notes).toContainText(t('whatsNew.notAvailable'))
    // The complete changelog of the channel is one click away, from the file shipped with the program
    await expect(notes.getByTestId('whats-new-all')).toBeVisible()
    await page.keyboard.press('Escape')
    await expect(notes).toBeHidden()
  })

  plain('the update slot is at the top with its search button always there; a development build says it does not look for updates', async ({ page }) => {
    await openApp(page, '/about')
    const slot = page.getByTestId('update-slot')
    await expect(slot).toBeVisible()
    await expect(slot).toHaveAttribute('data-view', 'devBuild')
    const before = (await slot.boundingBox())!
    const check = page.getByTestId('update-slot-check')
    await expect(check).toHaveText(t('updates.checkNow'))
    await check.click()
    await expect(slot).toHaveAttribute('data-view', 'devBuild')
    // Searching moves nothing: the card keeps its place and its size
    const after = (await slot.boundingBox())!
    expect(after.height).toBe(before.height)
    expect(after.y).toBe(before.y)
    await expect(page.getByTestId('error-notice')).toHaveCount(0)
    await expect(page.getByTestId('about-update-settings')).toHaveAttribute('href', '/admin?tab=updates')
  })

  plain('every component with its licence is listed, searchable, and a search without a match says so', async ({ page }) => {
    await openApp(page, '/about')
    const list = page.getByTestId('license-list')
    await expect(list).toBeVisible()
    const rows = page.getByTestId('license-row')
    await expect.poll(() => rows.count()).toBeGreaterThan(20)
    const total = await rows.count()

    const search = page.getByLabel(t('about.search'))
    await search.pressSequentially('react')
    await expect.poll(() => rows.count()).toBeLessThan(total)
    await expect(rows.first()).toContainText(/react/i)
    await search.fill('zzzz-no-such-component')
    await expect(page.getByText(t('about.licensesNone'))).toBeVisible()
    await expect(rows).toHaveCount(0)
    await search.fill('')
    await expect.poll(() => rows.count()).toBe(total)
  })

  plain('the info icon at the foot of the sidebar leads here', async ({ page }) => {
    await openApp(page, '/')
    await page.getByTestId('open-about').click()
    await expect(page).toHaveURL(/\/about$/)
    await expect(page.getByTestId('about')).toBeVisible()
  })
})

plain.describe('the manual in the app', () => {
  plain('the help icon of a page opens the manual at the section of that page and tab, in the language of the interface, switches language, offers the PDF as a download, and closes with Esc', async ({ page }) => {
    await openApp(page, '/settings?tab=security')
    await page.getByTestId('page-help-manual').click()
    const dialog = page.getByRole('dialog', { name: t('handbook.title') })
    await expect(dialog).toBeVisible()
    const frame = dialog.getByTestId('handbook-frame')
    await expect(frame).toHaveAttribute('src', /^\/api\/docs\/handbook\/html\?lang=de&theme=(light|dark)#ihr-konto-schutzen$/)
    // The frame shows the page of the server although it may run no script
    await expect(page.frameLocator('[data-testid="handbook-frame"]').locator('h1')).toHaveCount(1)

    await dialog.getByRole('radio', { name: t('handbook.languages.en') }).click()
    await expect(frame).toHaveAttribute('src', /lang=en&theme=(light|dark)#protecting-your-account$/)

    const [download] = await Promise.all([page.waitForEvent('download'), dialog.getByTestId('handbook-download').click()])
    expect(download.suggestedFilename()).toMatch(/Handbook\.pdf$/)

    await page.keyboard.press('Escape')
    await expect(dialog).toBeHidden()
  })

  plain('the sidebar entry opens the manual at the section of the page the reader is on (the administrator on the administration)', async ({ page }) => {
    // An administrator has no overview: the start lands on the administration, whose first topic is the accounts
    await openApp(page, '/')
    await expect(page).toHaveURL(/\/admin/)
    await page.getByTestId('open-handbook').click()
    await expect(page.getByTestId('handbook-frame')).toHaveAttribute('src', /#benutzer$/)
  })

  plain.describe('a person', () => {
    plain.use({ storageState: PERSON_STATE })
    plain('the sidebar entry opens the manual at the section of the overview', async ({ page }) => {
      await openApp(page, '/', PERSON)
      await page.getByTestId('open-handbook').click()
      await expect(page.getByTestId('handbook-frame')).toHaveAttribute('src', /#das-hauptfenster-und-die-navigation$/)
    })
  })

  plain('the manual page is sent with a policy that allows no script and only this app as its frame', async ({ page }) => {
    await openApp(page, '/')
    const response = await page.request.get('/api/docs/handbook/html?lang=de')
    expect(response.status()).toBe(200)
    expect(response.headers()['content-type']).toContain('text/html')
    expect(response.headers()['content-security-policy']).toContain("default-src 'none'")
    expect(response.headers()['content-security-policy']).toContain("frame-ancestors 'self'")
    expect(response.headers()['x-frame-options']).toBe('SAMEORIGIN')
    // Every other answer still forbids framing
    const other = await page.request.get('/api/health')
    expect(other.headers()['x-frame-options']).toBe('DENY')
  })

  plain('a language that is not available is refused with a stable code', async ({ page }) => {
    await openApp(page, '/')
    const bad = await apiCall<{ code?: string }>(page, 'GET', '/api/docs/handbook?lang=fr')
    expect(bad.status).toBe(400)
    expect(JSON.stringify(bad.body)).not.toMatch(/Exception|at Cv\./)
  })
})
