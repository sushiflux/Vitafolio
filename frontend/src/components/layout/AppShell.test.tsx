import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { useMemo } from 'react'
import i18n from 'i18next'
import { Route, Routes } from 'react-router'
import { beforeAll, beforeEach, describe, expect, it, vi } from 'vitest'
import '../../i18n'
import { authApi, docsApi, publicApi, updatesApi, whatsNewApi } from '../../api/endpoints'
import { INTRO_KEY, resetLiveHelper } from '../../features/live-helper/storage'
import { draftKey, writeDraft } from '../../hooks/draftStore'
import { useAutoSave } from '../../hooks/useAutoSave'
import { ThemeProvider } from '../../theme/ThemeProvider'
import type { User } from '../../api/types'
import { ABOUT, ADMIN, MEMBER, notesOf, offeredStatus, statusOf, versionOf } from '../../test/fixtures'
import { renderInApp } from '../../test/render'
import { AppShell } from './AppShell'
import { PageHeader } from '../ui/Page'
import { useSidebarNav, useSidebarRail } from './SidebarNav'

vi.mock('../../api/endpoints', () => ({
  authApi: { logout: vi.fn() },
  accountApi: { savePreferences: vi.fn() },
  updatesApi: { status: vi.fn(), check: vi.fn(), setChannel: vi.fn(), setAutoCheck: vi.fn(), install: vi.fn(), download: vi.fn(), installOnExit: vi.fn(), changes: vi.fn() },
  publicApi: { version: vi.fn(), about: vi.fn() },
  whatsNewApi: { pending: vi.fn(), current: vi.fn(), markSeen: vi.fn() },
  docsApi: { handbookPdf: vi.fn(), keepSession: vi.fn() },
  aiApi: { getConfig: vi.fn() },
}))

beforeAll(async () => {
  await i18n.changeLanguage('de')
})

beforeEach(() => {
  vi.clearAllMocks()
  localStorage.removeItem('cv.sidebarCollapsed')
  global.URL.createObjectURL = vi.fn(() => 'blob:http://localhost/handbook')
  global.URL.revokeObjectURL = vi.fn()
  vi.mocked(publicApi.version).mockResolvedValue(versionOf('v2026.11.12.13.557'))
  vi.mocked(publicApi.about).mockResolvedValue(ABOUT)
  vi.mocked(updatesApi.status).mockResolvedValue(statusOf())
  vi.mocked(whatsNewApi.pending).mockResolvedValue(notesOf({ show: false, lines: [] }))
  vi.mocked(whatsNewApi.markSeen).mockResolvedValue(undefined)
  vi.mocked(docsApi.handbookPdf).mockResolvedValue(new Blob(['%PDF-1.4'], { type: 'application/pdf' }))
  vi.mocked(docsApi.keepSession).mockResolvedValue(undefined)
})

/** A page with sub-pages of its own, like the master profile (it is rendered at /profile, the row that has sub-pages). */
function SectionPage() {
  const section = useMemo(
    () => ({
      label: 'Bereiche der Seite',
      items: Array.from({ length: 9 }, (_, index) => ({ id: `s${index}`, label: `Bereich ${index + 1}`, to: `?tab=s${index}` })),
      activeId: 's0',
    }),
    [],
  )
  useSidebarNav(section)
  return <p>section page</p>
}

/** The administration, whose topics are its sub-pages (it is rendered at /admin). */
function AdminSectionPage() {
  const section = useMemo(
    () => ({
      label: 'Bereiche der App-Administration',
      items: ['users', 'settings', 'updates', 'activity', 'backups'].map((id) => ({ id, label: `Thema ${id}`, to: `?tab=${id}` })),
      activeId: 'users',
    }),
    [],
  )
  useSidebarNav(section)
  return (
    <>
      <PageHeader title="Verwaltung der Seite" />
      <p>admin page</p>
    </>
  )
}

/** A page that reads the rail state like the administration does. */
function RailProbe() {
  const { rail } = useSidebarRail()
  return <p data-testid="rail-probe">{rail ? 'rail' : 'wide'}</p>
}

/** A person (the sidebar of an admin is another one, see "an admin only administers"). Same id as the admin of the fixtures. */
const PERSON: User = { ...ADMIN, username: 'person', displayName: 'Person', role: 'user' }

function renderShell(options: Parameters<typeof renderInApp>[1] = {}) {
  return renderInApp(
    <ThemeProvider>
      <Routes>
        <Route element={<AppShell />}>
          <Route path="/" element={<p>page</p>} />
          <Route path="/profile" element={<SectionPage />} />
          <Route path="/rail" element={<RailProbe />} />
          <Route path="/settings" element={<PageHeader title="Einstellungen der Seite" />} />
          <Route path="/admin" element={<AdminSectionPage />} />
        </Route>
      </Routes>
    </ThemeProvider>,
    { user: PERSON, ...options },
  )
}

describe('version and About page in the sidebar', () => {
  it.each([
    ['release', 'v2026.11.12.13.557', 'release'],
    ['beta', 'v2026.11.12.13.557 (β)', 'beta'],
    ['nightly', 'v2026.11.12.13.557 (α)', 'nightly'],
    ['development', 'v2026.11.12.13.557 (</>)', 'dev'],
  ])('names the %s version exactly as the server writes it, whole, in the tooltip of the info icon', async (_name, text, channel) => {
    vi.mocked(publicApi.version).mockResolvedValue(versionOf(text, channel))
    renderShell()
    const about = await screen.findByTestId('open-about')
    await waitFor(() => expect(publicApi.version).toHaveBeenCalled())
    // Our own tooltip, no browser title
    expect(about).not.toHaveAttribute('title')
    await waitFor(() => {
      fireEvent.pointerEnter(about)
      expect(screen.getByTestId('sidebar-tip')).toHaveTextContent(text)
    })
  })

  it('leads from the info icon to the About page with licence, source code and the notes of this version', async () => {
    renderShell()
    expect(await screen.findByTestId('open-about')).toHaveAttribute('href', '/about')
  })

  it('has no page footer next to the sidebar', async () => {
    renderShell()
    await screen.findByTestId('open-about')
    expect(document.querySelector('aside footer')).toBeNull()
    expect(document.querySelector('footer')).toBeNull()
  })
})

describe('manual and update hint in the navigation', () => {
  it('opens the manual from the user area', async () => {
    renderShell()
    fireEvent.click(await screen.findByTestId('open-handbook'))
    expect(await screen.findByRole('dialog', { name: 'Handbuch' })).toBeInTheDocument()
    // On the overview the manual opens at the section about the main window
    expect(await screen.findByTitle('Handbuch')).toHaveAttribute('src', expect.stringContaining('#das-hauptfenster-und-die-navigation'))
  })

  it('opens the manual from the help icon of a page at the section of that page and tab, in the language and colours of the app', async () => {
    renderShell({ route: '/settings?tab=security' })
    fireEvent.click(await screen.findByTestId('page-help-manual'))
    expect(await screen.findByRole('dialog', { name: 'Handbuch' })).toBeInTheDocument()
    const frame = await screen.findByTitle('Handbuch')
    expect(frame).toHaveAttribute('src', '/api/docs/handbook/html?lang=de&theme=light#ihr-konto-schutzen')
    expect(frame.getAttribute('sandbox')).not.toContain('allow-scripts')
  })

  it('keeps the question mark of the live helper next to the book in the header of every page', async () => {
    renderShell({ route: '/settings' })
    const group = await screen.findByRole('group', { name: 'Hilfe zu dieser Seite' })
    expect(within(group).getByTestId('page-help-manual')).toBeInTheDocument()
    expect(within(group).getByTestId('page-help-hints')).toBeInTheDocument()
  })

  it('shows an available update as a dot on the info icon for the administrator of a server, and no entry of its own', async () => {
    vi.mocked(updatesApi.status).mockResolvedValue(offeredStatus({ host: 'server', canInstall: false }))
    renderShell({ mode: 'server', user: ADMIN, route: '/admin' })
    await waitFor(() => expect(screen.getByTestId('open-about')).toHaveAttribute('data-update-mark', 'dot'))
    expect(screen.getByTestId('open-about')).toHaveAttribute('aria-label', 'Info · Update verfügbar')
    expect(screen.queryByTestId('update-nav')).toBeNull()
  })

  it('shows no mark in a development build', async () => {
    vi.mocked(updatesApi.status).mockResolvedValue(offeredStatus({ state: 'devBuild', currentChannel: 'dev' }))
    renderShell({ user: ADMIN, route: '/admin' })
    await waitFor(() => expect(updatesApi.status).toHaveBeenCalled())
    expect(screen.getByTestId('open-about')).toHaveAttribute('data-update-mark', 'none')
  })

  it('shows no mark to a person: only the administrator looks after updates', async () => {
    vi.mocked(updatesApi.status).mockResolvedValue(offeredStatus())
    renderShell({ mode: 'desktop', user: MEMBER })
    expect(await screen.findByTestId('open-about')).toHaveAttribute('data-update-mark', 'none')
    expect(updatesApi.status).not.toHaveBeenCalled()
  })
})

describe('"What is new" in the shell', () => {
  it('opens by itself at the start when it is due', async () => {
    vi.mocked(whatsNewApi.pending).mockResolvedValue(notesOf())
    renderShell()
    expect(await screen.findByRole('dialog', { name: /Neu in/ })).toBeInTheDocument()
  })
})

describe('live helper in the shell', () => {
  it('opens the introduction by itself at the very first start, and not again after it was closed', async () => {
    resetLiveHelper()
    renderShell()
    const intro = await screen.findByRole('dialog', { name: /Willkommen bei/ }, { timeout: 3000 })
    fireEvent.click(within(intro).getByRole('button', { name: 'Überspringen' }))
    await waitFor(() => expect(screen.queryByRole('dialog', { name: /Willkommen bei/ })).toBeNull())
    expect(localStorage.getItem(INTRO_KEY)).toBe('1')
  })

  it('has no help entry in the sidebar: the question mark in the page header starts the introduction where the page has no hints', async () => {
    renderShell({ route: '/settings' })
    fireEvent.click(await screen.findByTestId('page-help-hints'))
    expect(screen.queryByTestId('open-help')).toBeNull()
    expect(await screen.findByRole('dialog', { name: /Willkommen bei/ })).toBeInTheDocument()
  })

  it('leads from the last step of the introduction to the manual', async () => {
    renderShell({ route: '/settings' })
    fireEvent.click(await screen.findByTestId('page-help-hints'))
    const intro = await screen.findByRole('dialog', { name: /Willkommen bei/ })
    for (let i = 0; i < 5; i++) fireEvent.click(within(intro).getByRole('button', { name: /^Weiter/ }))
    fireEvent.click(await within(intro).findByRole('button', { name: 'Handbuch öffnen' }))
    expect(await screen.findByRole('dialog', { name: 'Handbuch' })).toBeInTheDocument()
    await waitFor(() => expect(screen.queryByRole('dialog', { name: /Willkommen bei/ })).toBeNull())
  })

  it('marks the controls it can point at', async () => {
    renderShell({ route: '/settings' })
    await screen.findByTestId('page-help-hints')
    for (const target of ['nav-profile', 'nav-export', 'nav-guide', 'shell-ai', 'shell-handbook', 'shell-collapse', 'page-help']) {
      expect(document.querySelector(`[data-hint="${target}"]`), target).not.toBeNull()
    }
  })
})

describe('the lower part of the sidebar', () => {
  it('has a theme switch with two positions, light and dark', async () => {
    renderShell()
    const group = await screen.findByRole('radiogroup', { name: 'Darstellung wechseln' })
    expect(within(group).getAllByRole('radio').map((radio) => radio.getAttribute('aria-label') ?? radio.textContent)).toHaveLength(2)
    expect(within(group).queryByRole('radio', { name: 'System' })).toBeNull()
  })

  it('has the entry to the export between the applications and the guide', async () => {
    renderShell()
    const nav = await screen.findByRole('navigation', { name: 'Hauptnavigation' })
    expect(within(nav).getAllByRole('link').map((link) => link.textContent)).toEqual(expect.arrayContaining(['Bewerbungen', 'Export', 'Ratgeber']))
    const names = within(nav).getAllByRole('link').map((link) => link.textContent)
    expect(names.indexOf('Export')).toBe(names.indexOf('Bewerbungen') + 1)
  })

  it('starts with the overview, marks the open page by aria-current only, and keeps the settings below the list', async () => {
    renderShell()
    const nav = await screen.findByRole('navigation', { name: 'Hauptnavigation' })
    const links = within(nav).getAllByRole('link')
    expect(links[0]).toHaveTextContent('Übersicht')
    expect(links[0]).toHaveAttribute('aria-current', 'page')
    expect(links.filter((link) => link.hasAttribute('aria-current'))).toHaveLength(1)
    const settings = screen.getByRole('link', { name: 'Einstellungen' })
    expect(nav.contains(settings)).toBe(false)
  })

  it('has a sign-out button of its own (the shared button, no box across the sidebar)', async () => {
    renderShell()
    const button = await screen.findByTestId('sign-out')
    expect(button).toHaveClass('btn')
    expect(button.className).not.toContain('w-full')
  })
})

describe('sub-pages in the sidebar tree', () => {
  it('unfolds the sub-pages under the row of the open page; user area and the main navigation stay, and only the list scrolls', async () => {
    renderShell({ route: '/profile' })
    const nav = await screen.findByRole('navigation', { name: 'Hauptnavigation' })
    const subs = await within(nav).findByRole('navigation', { name: 'Bereiche der Seite' })
    expect(within(subs).getAllByRole('link')).toHaveLength(9)
    const profile = within(nav).getByRole('link', { name: 'Stammprofil' })
    expect(profile).toHaveAttribute('aria-expanded', 'true')
    // The sub-page is the current page, not the row above it
    expect(profile).not.toHaveAttribute('aria-current')
    expect(within(subs).getByRole('link', { name: 'Bereich 1' })).toHaveAttribute('aria-current', 'page')
    // A section that is not open shows its chevron state too, and only one section is open
    expect(within(nav).getAllByRole('link').filter((link) => link.getAttribute('aria-expanded') === 'true')).toHaveLength(1)

    expect(screen.getByTestId('current-user')).toBeInTheDocument()
    expect(screen.getByTestId('open-handbook')).toBeInTheDocument()
    expect(screen.getByRole('radiogroup', { name: 'Darstellung wechseln' })).toBeInTheDocument()

    // The list is the part that scrolls; the sidebar as a whole never does
    expect(nav.className).toMatch(/overflow-y-auto/)
    const aside = nav.closest('aside')!
    expect(aside.className).not.toMatch(/overflow-y-(auto|scroll)/)
  })

  it('has no update entry in the tree: the hint is the mark on the info icon', async () => {
    vi.mocked(updatesApi.status).mockResolvedValue(offeredStatus({ host: 'server', canInstall: false }))
    renderShell({ mode: 'server', user: ADMIN, route: '/admin' })
    await waitFor(() => expect(screen.getByTestId('open-about')).toHaveAttribute('data-update-mark', 'dot'))
    expect(screen.queryByTestId('update-nav')).toBeNull()
  })
})

describe('an admin only administers', () => {
  it('has the administration with its topics as sub-pages and the manual (the help is the question mark in the page header) - and nothing with application data', async () => {
    renderShell({ user: ADMIN, route: '/admin' })
    const nav = await screen.findByRole('navigation', { name: 'Hauptnavigation' })
    const admin = within(nav).getByRole('link', { name: 'App-Administration' })
    expect(admin).toHaveAttribute('aria-expanded', 'true')
    expect(admin).toHaveAttribute('data-hint', 'nav-admin')
    const subs = within(nav).getByRole('navigation', { name: 'Bereiche der App-Administration' })
    expect(within(subs).getAllByRole('link')).toHaveLength(5)
    expect(within(subs).getByRole('link', { name: 'Thema users' })).toHaveAttribute('aria-current', 'page')
    expect(within(nav).getByTestId('open-handbook')).toBeInTheDocument()
    expect(within(nav).queryByTestId('open-help')).toBeNull()
    expect(screen.getByTestId('page-help-hints')).toBeInTheDocument()

    for (const name of ['Übersicht', 'Stammprofil', 'Anschreiben', 'Bewerbungen', 'Export', 'Ratgeber']) {
      expect(within(nav).queryByRole('link', { name }), name).toBeNull()
    }
    expect(within(nav).queryByRole('button', { name: 'KI-Einstellungen' })).toBeNull()
  })

  it('keeps the own account apart from the administration, below the list, and can sign out', async () => {
    renderShell({ user: ADMIN, route: '/admin' })
    const nav = await screen.findByRole('navigation', { name: 'Hauptnavigation' })
    const account = screen.getByRole('link', { name: 'Mein Konto' })
    expect(account).toHaveAttribute('href', '/settings')
    expect(nav.contains(account)).toBe(false)
    expect(screen.queryByRole('link', { name: 'Einstellungen' })).toBeNull()
    expect(screen.getByTestId('sign-out')).toBeInTheDocument()
  })

  it('is a person with the usual tree otherwise: no administration entry, with the settings entry named "Einstellungen"', async () => {
    renderShell()
    const nav = await screen.findByRole('navigation', { name: 'Hauptnavigation' })
    expect(within(nav).queryByRole('link', { name: 'App-Administration' })).toBeNull()
    expect(screen.getByRole('link', { name: 'Einstellungen' })).toBeInTheDocument()
    expect(within(nav).getByRole('link', { name: 'Stammprofil' })).toBeInTheDocument()
  })

  it('gets no introduction of the application data at the first start', async () => {
    resetLiveHelper()
    renderShell({ user: ADMIN, route: '/admin' })
    await screen.findByTestId('page-help-hints')
    await new Promise((resolve) => setTimeout(resolve, 1000))
    expect(screen.queryByRole('dialog', { name: /Willkommen bei/ })).toBeNull()
    // ... and the question mark of the page does not start it either.
    fireEvent.click(screen.getByTestId('page-help-hints'))
    await new Promise((resolve) => setTimeout(resolve, 50))
    expect(screen.queryByRole('dialog', { name: /Willkommen bei/ })).toBeNull()
  })
})

describe('the Windows program has accounts like a server', () => {
  it('shows the role of the account and a sign-out button, no "local account"', async () => {
    renderShell({ mode: 'desktop' })
    expect(await screen.findByTestId('sign-out')).toBeInTheDocument()
    expect(screen.getByTestId('current-user').parentElement).toHaveTextContent('Benutzer')
    expect(screen.queryByText('Lokales Konto')).toBeNull()
  })

  it('shows the administration to an admin there as well', async () => {
    renderShell({ mode: 'desktop', user: ADMIN, route: '/admin' })
    expect(await screen.findByRole('link', { name: 'App-Administration' })).toBeInTheDocument()
  })
})

describe('collapsing the sidebar to a rail', () => {
  it('folds into icons with the names in an own tooltip, hides the sub-pages, and remembers the choice', async () => {
    const view = renderShell({ route: '/profile' })
    const toggle = await screen.findByTestId('sidebar-collapse')
    expect(toggle).toHaveAttribute('aria-label', 'Seitenleiste einklappen')
    expect(toggle).toHaveAttribute('aria-expanded', 'true')
    expect(toggle).toHaveAttribute('data-hint', 'shell-collapse')

    fireEvent.click(toggle)
    const aside = toggle.closest('aside')!
    expect(aside).toHaveAttribute('data-rail', 'true')
    expect(toggle).toHaveAttribute('aria-label', 'Seitenleiste ausklappen')
    expect(toggle).toHaveAttribute('aria-expanded', 'false')
    expect(localStorage.getItem('cv.sidebarCollapsed')).toBe('1')

    // No sub-pages in the rail: the section itself carries the mark of the open page
    expect(screen.queryByRole('navigation', { name: 'Bereiche der Seite' })).toBeNull()
    const profile = screen.getByRole('link', { name: 'Stammprofil' })
    expect(profile).toHaveAttribute('aria-current', 'page')
    expect(profile).not.toHaveAttribute('title')
    fireEvent.pointerEnter(profile)
    expect(screen.getByTestId('sidebar-tip')).toHaveTextContent('Stammprofil')
    fireEvent.pointerLeave(profile)

    // The theme switch and sign-out stay, as icons
    expect(screen.getByRole('radiogroup', { name: 'Darstellung wechseln' })).toBeInTheDocument()
    expect(screen.getByTestId('sign-out')).toHaveClass('btn')

    view.unmount()
    renderShell({ route: '/profile' })
    expect((await screen.findByTestId('sidebar-collapse')).closest('aside')).toHaveAttribute('data-rail', 'true')
  })

  it('tells the page too that the sidebar is the rail (the administration shows its tab bar then)', async () => {
    // An earlier test left the choice in memory; the stored value wins over it.
    localStorage.setItem('cv.sidebarCollapsed', '0')
    renderShell({ route: '/rail' })
    expect(await screen.findByTestId('rail-probe')).toHaveTextContent('wide')
    fireEvent.click(screen.getByTestId('sidebar-collapse'))
    expect(screen.getByTestId('rail-probe')).toHaveTextContent('rail')
    fireEvent.click(screen.getByTestId('sidebar-collapse'))
    expect(screen.getByTestId('rail-probe')).toHaveTextContent('wide')
  })
})

describe('signing out with forms that save by themselves', () => {
  /** A form that cannot send what was typed: the sign-out would throw it away together with the local copy. */
  function StuckForm() {
    const form = useAutoSave<{ text: string }, unknown>({
      initial: { text: '' },
      save: () => Promise.reject(new Error('no connection')),
      isSendable: () => true,
      draft: { accountId: 'u1', form: 'stuck', base: () => 'b' },
    })
    return <button onClick={() => form.setValue({ text: 'tippe' })}>tippen</button>
  }

  it('removes the local copies of this account only', async () => {
    vi.mocked(authApi.logout).mockResolvedValue(undefined)
    writeDraft(draftKey('u1', 'personal'), { value: { a: 1 }, savedAt: 1, base: 'b' })
    writeDraft(draftKey('u2', 'personal'), { value: { a: 2 }, savedAt: 1, base: 'b' })
    renderShell({ mode: 'server' })

    fireEvent.click(await screen.findByTestId('sign-out'))

    await waitFor(() => expect(authApi.logout).toHaveBeenCalled())
    await waitFor(() => expect(localStorage.getItem(draftKey('u1', 'personal'))).toBeNull())
    expect(localStorage.getItem(draftKey('u2', 'personal'))).not.toBeNull()
  })

  it('asks first when input could not be sent, and stays signed in on "Abbrechen"', async () => {
    vi.mocked(authApi.logout).mockResolvedValue(undefined)
    renderInApp(
      <ThemeProvider>
        <Routes>
          <Route element={<AppShell />}>
            <Route path="/" element={<StuckForm />} />
          </Route>
        </Routes>
      </ThemeProvider>,
      { mode: 'server' },
    )
    fireEvent.click(await screen.findByRole('button', { name: 'tippen' }))

    fireEvent.click(screen.getByTestId('sign-out'))
    const question = await screen.findByRole('alertdialog')
    expect(question).toHaveTextContent('Eingaben nicht gespeichert')
    fireEvent.click(within(question).getByRole('button', { name: 'Abbrechen' }))

    await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull())
    expect(authApi.logout).not.toHaveBeenCalled()
    // The typed text is still in the local copy
    expect(localStorage.getItem(draftKey('u1', 'stuck'))).not.toBeNull()

    fireEvent.click(screen.getByTestId('sign-out'))
    fireEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Abmelden und verwerfen' }))
    await waitFor(() => expect(authApi.logout).toHaveBeenCalled())
    await waitFor(() => expect(localStorage.getItem(draftKey('u1', 'stuck'))).toBeNull())
  })
})
