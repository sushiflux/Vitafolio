import { screen, within } from '@testing-library/react'
import i18n from 'i18next'
import { beforeAll, beforeEach, describe, expect, it, vi } from 'vitest'
import '../../i18n'
import { adminApi, updatesApi } from '../../api/endpoints'
import type { AdminSettings } from '../../api/types'
import { SidebarNavProvider, SidebarRailProvider, TreeSubs, useSidebarSection } from '../../components/layout/SidebarNav'
import { statusOf } from '../../test/fixtures'
import { renderInApp } from '../../test/render'
import { AdminPage } from './AdminPage'
import { SettingsTab } from './SettingsTab'

vi.mock('../../api/endpoints', async (original) => ({
  ...(await original<typeof import('../../api/endpoints')>()),
  updatesApi: { status: vi.fn() },
  adminApi: { settings: vi.fn(), saveSettings: vi.fn() },
}))
vi.mock('./UsersTab', () => ({ UsersTab: () => <p>users panel</p> }))
vi.mock('./UpdatesTab', () => ({ UpdatesTab: () => <p>updates panel</p> }))
vi.mock('./ActivityTab', () => ({ ActivityTab: () => <p>activity panel</p> }))
vi.mock('../../features/backups/BackupsPanel', () => ({ BackupsPanel: () => <p>backups panel</p> }))
vi.mock('./AiServerSection', () => ({ AiServerSection: () => <p>ai server panel</p> }))

beforeAll(async () => {
  await i18n.changeLanguage('de')
})

beforeEach(() => {
  vi.clearAllMocks()
  vi.mocked(updatesApi.status).mockResolvedValue(statusOf())
})

/** What the sidebar shows of the page: the sub-pages it registered. */
function SidebarProbe() {
  const section = useSidebarSection()
  return section ? <TreeSubs section={section} /> : null
}

function renderAdmin(route: string, { rail = false, mode = 'server' as 'server' | 'desktop' } = {}) {
  return renderInApp(
    <SidebarNavProvider>
      <SidebarRailProvider rail={rail}>
        <SidebarProbe />
        <AdminPage />
      </SidebarRailProvider>
    </SidebarNavProvider>,
    { route, mode },
  )
}

describe('the administration', () => {
  it('hands its topics to the sidebar tree as sub-pages, the open one marked, and has no second tab bar', async () => {
    renderAdmin('/admin?tab=activity')
    const subs = await screen.findByRole('navigation', { name: 'Bereiche der App-Administration' })
    const links = within(subs).getAllByRole('link')
    expect(links.map((link) => link.textContent)).toEqual(['Benutzer', 'Einstellungen', 'Updates', 'Aktivitätsprotokoll', 'Datensicherung'])
    expect(links.map((link) => link.getAttribute('href'))).toEqual(['/admin?tab=users', '/admin?tab=settings', '/admin?tab=updates', '/admin?tab=activity', '/admin?tab=backups'])
    expect(within(subs).getByRole('link', { name: 'Aktivitätsprotokoll' })).toHaveAttribute('aria-current', 'page')
    expect(await screen.findByText('activity panel')).toBeInTheDocument()
    expect(screen.queryByRole('tablist')).toBeNull()
  })

  it('opens on the accounts, also in the desktop program', async () => {
    renderAdmin('/admin', { mode: 'desktop' })
    expect(await screen.findByText('users panel')).toBeInTheDocument()
    expect(within(screen.getByRole('navigation', { name: 'Bereiche der App-Administration' })).getByRole('link', { name: 'Benutzer' })).toHaveAttribute('aria-current', 'page')
  })

  it('has the shared tab bar instead where the sidebar is the slim rail (it has no sub-pages)', async () => {
    renderAdmin('/admin?tab=backups', { rail: true })
    const tabs = await screen.findByRole('tablist', { name: 'App-Administration' })
    expect(within(tabs).getAllByRole('tab')).toHaveLength(5)
    expect(within(tabs).getByRole('tab', { name: /Datensicherung/ })).toHaveAttribute('aria-selected', 'true')
    expect(await screen.findByText('backups panel')).toBeInTheDocument()
  })
})

describe('the settings of the app', () => {
  const settings: AdminSettings = { registrationOpen: false, requireTwoFactor: false, aiAllowedHosts: [] }

  beforeEach(() => {
    vi.mocked(adminApi.settings).mockResolvedValue(settings)
  })

  it('offers "Registrierung offen" on a server', async () => {
    renderInApp(<SettingsTab />, { mode: 'server' })
    expect(await screen.findByRole('switch', { name: /Registrierung offen/ })).toBeInTheDocument()
    expect(screen.getByRole('switch', { name: /Zwei-Faktor für alle verlangen/ })).toBeInTheDocument()
  })

  it('does not offer it in the desktop program, where registration is always open, but keeps the rest including the server AI access', async () => {
    renderInApp(<SettingsTab />, { mode: 'desktop' })
    expect(await screen.findByRole('switch', { name: /Zwei-Faktor für alle verlangen/ })).toBeInTheDocument()
    expect(screen.queryByRole('switch', { name: /Registrierung offen/ })).toBeNull()
    expect(screen.getByText('ai server panel')).toBeInTheDocument()
  })
})
