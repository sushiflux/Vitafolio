import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import i18n from 'i18next'
import type { ComponentProps } from 'react'
import { beforeAll, beforeEach, describe, expect, it, vi } from 'vitest'
import '../../i18n'
import { ApiError } from '../../api/client'
import { docsApi, publicApi, updatesApi, whatsNewApi } from '../../api/endpoints'
import { ABOUT, MEMBER, statusOf, versionOf } from '../../test/fixtures'
import { renderInApp } from '../../test/render'
import { ThemeProvider } from '../../theme/ThemeProvider'
import { AboutPage } from '../../pages/about/AboutPage'
import { filterLicenses } from '../about/LicenseList'
import type { LicenseEntry } from '../about/LicenseList'
import { HandbookViewer } from './HandbookViewer'

vi.mock('../../api/endpoints', () => ({
  docsApi: { handbookPdf: vi.fn(), keepSession: vi.fn() },
  publicApi: { version: vi.fn(), about: vi.fn() },
  whatsNewApi: { current: vi.fn(), pending: vi.fn(), markSeen: vi.fn(), history: vi.fn() },
  updatesApi: { status: vi.fn(), check: vi.fn(), setChannel: vi.fn(), setAutoCheck: vi.fn(), download: vi.fn(), install: vi.fn(), installOnExit: vi.fn(), changes: vi.fn() },
}))

const get = vi.hoisted(() => vi.fn())
vi.mock('../../api/client', async (importOriginal) => ({ ...(await importOriginal<typeof import('../../api/client')>()), get }))

const PDF = () => new Blob(['%PDF-1.4'], { type: 'application/pdf' })

const LICENSES: LicenseEntry[] = [
  { name: 'DocumentFormat.OpenXml', version: '3.5.1', license: 'MIT', url: 'https://example.com/openxml', component: 'Server', text: null },
  { name: 'Liberation Sans (Schrift)', version: '2.1.5', license: 'OFL-1.1', url: 'https://example.com/liberation', component: 'Server', text: 'SIL OPEN FONT LICENSE Version 1.1\n<b>kein html</b>' },
  { name: 'react', version: '19.3.1', license: 'MIT', url: 'javascript:alert(1)', component: 'Web-Oberfläche', text: 'MIT License text' },
]

beforeAll(async () => {
  await i18n.changeLanguage('de')
})

beforeEach(() => {
  vi.clearAllMocks()
  global.URL.createObjectURL = vi.fn(() => 'blob:http://localhost/handbook')
  global.URL.revokeObjectURL = vi.fn()
  vi.mocked(publicApi.version).mockResolvedValue(versionOf('v2026.11.12 (13.557)'))
  vi.mocked(publicApi.about).mockResolvedValue(ABOUT)
  vi.mocked(docsApi.handbookPdf).mockResolvedValue(PDF())
  vi.mocked(docsApi.keepSession).mockResolvedValue(undefined)
  vi.mocked(updatesApi.status).mockResolvedValue(statusOf())
  get.mockResolvedValue(LICENSES)
})

function renderViewer(props: Partial<ComponentProps<typeof HandbookViewer>> = {}) {
  return renderInApp(
    <ThemeProvider>
      <HandbookViewer open onClose={() => undefined} {...props} />
    </ThemeProvider>,
  )
}

describe('manual in the app', () => {
  beforeEach(() => {
    localStorage.setItem('cv.theme', 'light')
  })

  it('shows the manual of the server in the language of the interface, in a frame that runs no scripts', async () => {
    renderViewer()
    const frame = await screen.findByTestId('handbook-frame')
    expect(frame).toHaveAttribute('src', '/api/docs/handbook/html?lang=de&theme=light')
    expect(frame).toHaveAttribute('title', 'Handbuch')
    // Links to the web may open a tab of their own, scripts and the app's origin are never granted
    expect(frame.getAttribute('sandbox')?.split(' ').sort()).toEqual(['allow-popups', 'allow-popups-to-escape-sandbox'])
    expect(docsApi.handbookPdf).not.toHaveBeenCalled()
  })

  it('refreshes the session before the frame is set, so an expired session never shows the raw 401 in the frame', async () => {
    let finish: () => void = () => undefined
    vi.mocked(docsApi.keepSession).mockReturnValue(new Promise<void>((resolve) => { finish = resolve }))
    renderViewer()
    await waitFor(() => expect(docsApi.keepSession).toHaveBeenCalledTimes(1))
    expect(screen.queryByTestId('handbook-frame')).toBeNull()
    expect(screen.getByText('Das Handbuch wird geladen ...')).toBeInTheDocument()
    finish()
    expect(await screen.findByTestId('handbook-frame')).toBeInTheDocument()
  })

  it('renews the session again for every new address of the frame, also while the dialog stays open', async () => {
    renderViewer()
    await screen.findByTestId('handbook-frame')
    expect(docsApi.keepSession).toHaveBeenCalledTimes(1)
    fireEvent.click(await screen.findByRole('radio', { name: 'English' }))
    await waitFor(() => expect(screen.getByTestId('handbook-frame')).toHaveAttribute('src', expect.stringContaining('lang=en')))
    expect(docsApi.keepSession).toHaveBeenCalledTimes(2)
  })

  it('shows a failed session check in full and copyable instead of a frame', async () => {
    vi.mocked(docsApi.keepSession).mockRejectedValue(new ApiError(401, { code: 'auth.expired', detail: 'expired' }))
    renderViewer()
    expect(await screen.findByText('Das Handbuch konnte nicht geöffnet werden.')).toBeInTheDocument()
    expect(await screen.findByTestId('copy-button')).toBeInTheDocument()
    expect(screen.queryByTestId('handbook-frame')).toBeNull()
  })

  it('opens at the section of the page the reader comes from, in the heading ids of the language', async () => {
    renderViewer({ pageKey: 'adminBackups' })
    expect(await screen.findByTestId('handbook-frame')).toHaveAttribute('src', '/api/docs/handbook/html?lang=de&theme=light#datensicherung')
  })

  it('follows the theme of the app', async () => {
    localStorage.setItem('cv.theme', 'dark')
    renderViewer({ pageKey: 'about' })
    expect(await screen.findByTestId('handbook-frame')).toHaveAttribute('src', expect.stringContaining('theme=dark#'))
  })

  it('shows a calm wait until the frame has loaded', async () => {
    renderViewer()
    const frame = await screen.findByTestId('handbook-frame')
    expect(screen.getByText('Das Handbuch wird geladen ...')).toBeInTheDocument()
    fireEvent.load(frame)
    await waitFor(() => expect(screen.queryByText('Das Handbuch wird geladen ...')).toBeNull())
  })

  it('switches the language of the manual and keeps the section', async () => {
    renderViewer({ pageKey: 'adminBackups' })
    await screen.findByTestId('handbook-frame')
    fireEvent.click(await screen.findByRole('radio', { name: 'English' }))
    await waitFor(() => expect(screen.getByTestId('handbook-frame')).toHaveAttribute('src', '/api/docs/handbook/html?lang=en&theme=light#backups'))
  })

  it('keeps the PDF as a download of its own', async () => {
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined)
    renderViewer()
    await waitFor(() => expect(screen.getByTestId('handbook-download')).toBeEnabled())
    fireEvent.click(screen.getByTestId('handbook-download'))
    await waitFor(() => expect(docsApi.handbookPdf).toHaveBeenCalledWith('de'))
    await waitFor(() => expect(click).toHaveBeenCalled())
    expect(global.URL.createObjectURL).toHaveBeenCalled()
    click.mockRestore()
  })

  it('says plainly that the PDF could not be downloaded, in full and copyable', async () => {
    vi.mocked(docsApi.handbookPdf).mockRejectedValue(new ApiError(404, { code: 'handbook.not_available', detail: 'none' }))
    renderViewer()
    await waitFor(() => expect(screen.getByTestId('handbook-download')).toBeEnabled())
    fireEvent.click(screen.getByTestId('handbook-download'))
    expect(await screen.findByText('Das Handbuch konnte nicht heruntergeladen werden.')).toBeInTheDocument()
    expect(await screen.findByTestId('copy-button')).toBeInTheDocument()
  })

  it('leaves the download disabled when this build has no PDF, and still shows the manual', async () => {
    vi.mocked(publicApi.about).mockResolvedValue({ ...ABOUT, handbookPdf: { de: false, en: true } })
    renderViewer()
    expect(await screen.findByTestId('handbook-frame')).toBeInTheDocument()
    expect(screen.getByTestId('handbook-download')).toBeDisabled()
  })

  it('says plainly that the manual is missing when this build does not contain it, and asks for no file', async () => {
    vi.mocked(publicApi.about).mockResolvedValue({ ...ABOUT, handbook: { de: false, en: false } })
    renderViewer()
    expect(await screen.findByText('Das Handbuch ist in diesem Programm nicht enthalten')).toBeInTheDocument()
    expect(screen.queryByTestId('handbook-frame')).toBeNull()
    expect(screen.queryByTestId('error-notice')).toBeNull()
    expect(docsApi.handbookPdf).not.toHaveBeenCalled()
  })

  it('shows the language that exists when the build has only one, without a switch that would offer nothing', async () => {
    vi.mocked(publicApi.about).mockResolvedValue({ ...ABOUT, handbook: { de: false, en: true } })
    renderViewer({ pageKey: 'about' })
    expect(await screen.findByTestId('handbook-frame')).toHaveAttribute('src', expect.stringContaining('lang=en&theme=light#about-vitafolio'))
    expect(screen.queryByRole('radio', { name: 'English' })).toBeNull()
  })

  it('shows a failure to learn what the build contains in full and copyable', async () => {
    vi.mocked(publicApi.about).mockRejectedValue(new ApiError(500, { code: 'server.error', detail: 'disk read failed' }))
    renderViewer()
    const notice = await screen.findByTestId('error-notice')
    expect(within(notice).getByTestId('copy-button')).toBeInTheDocument()
    expect(notice).toHaveTextContent('Das Handbuch konnte nicht geöffnet werden.')
  })

  it('asks for nothing and shows no frame while it is closed', async () => {
    renderViewer({ open: false })
    await new Promise((resolve) => setTimeout(resolve, 30))
    expect(screen.queryByTestId('handbook-frame')).toBeNull()
    expect(docsApi.handbookPdf).not.toHaveBeenCalled()
  })
})

describe('license search', () => {
  it('finds by name, licence and part of the program, case-insensitively, all words must match', () => {
    expect(filterLicenses(LICENSES, 'openxml').map((entry) => entry.name)).toEqual(['DocumentFormat.OpenXml'])
    expect(filterLicenses(LICENSES, 'ofl').map((entry) => entry.name)).toEqual(['Liberation Sans (Schrift)'])
    expect(filterLicenses(LICENSES, 'MIT server').map((entry) => entry.name)).toEqual(['DocumentFormat.OpenXml'])
    expect(filterLicenses(LICENSES, 'oberfläche').map((entry) => entry.name)).toEqual(['react'])
    expect(filterLicenses(LICENSES, '  ')).toHaveLength(3)
    expect(filterLicenses(LICENSES, 'gibtsnicht')).toEqual([])
  })
})

describe('About page', () => {
  it('shows product, version, licence and the link to the source code', async () => {
    renderInApp(<ThemeProvider><AboutPage /></ThemeProvider>)
    expect(await screen.findByTestId('about')).toBeInTheDocument()
    expect(await screen.findByTestId('about-version')).toHaveTextContent('v2026.11.12 (13.557)')
    expect(screen.getByText('AGPL-3.0-only')).toBeInTheDocument()
    const source = screen.getByTestId('about-source')
    expect(source).toHaveAttribute('href', 'https://example.com/org/vitafolio')
    expect(source).toHaveAttribute('target', '_blank')
  })

  it('lists the third-party components from the file the server names', async () => {
    renderInApp(<ThemeProvider><AboutPage /></ThemeProvider>)
    expect(await screen.findByText('DocumentFormat.OpenXml')).toBeInTheDocument()
    expect(get).toHaveBeenCalledWith('/third-party-licenses.json')
    expect(screen.getByText('3 von 3 Komponenten')).toBeInTheDocument()
    expect(screen.getAllByTestId('license-row')).toHaveLength(3)
  })

  it('searches the list', async () => {
    renderInApp(<ThemeProvider><AboutPage /></ThemeProvider>)
    await screen.findByText('DocumentFormat.OpenXml')
    fireEvent.change(screen.getByLabelText('Komponenten durchsuchen'), { target: { value: 'ofl' } })
    expect(screen.getByText('1 von 3 Komponenten')).toBeInTheDocument()
    expect(screen.getAllByTestId('license-row')).toHaveLength(1)
    fireEvent.change(screen.getByLabelText('Komponenten durchsuchen'), { target: { value: 'gibtsnicht' } })
    expect(screen.getByText('Keine Komponente passt zu dieser Suche.')).toBeInTheDocument()
  })

  it('opens a licence text on demand, as text and never as markup', async () => {
    renderInApp(<ThemeProvider><AboutPage /></ThemeProvider>)
    const row = (await screen.findByText('Liberation Sans (Schrift)')).closest('[data-testid="license-row"]') as HTMLElement
    expect(within(row).queryByText(/SIL OPEN FONT LICENSE/)).toBeNull()

    const toggle = within(row).getByRole('button', { name: /Liberation Sans/ })
    expect(toggle).toHaveAttribute('aria-expanded', 'false')
    fireEvent.click(toggle)
    expect(toggle).toHaveAttribute('aria-expanded', 'true')
    expect(within(row).getByText(/SIL OPEN FONT LICENSE/)).toBeInTheDocument()
    expect(row.querySelector('b')).toBeNull()
    expect(within(row).getByRole('link', { name: /example.com\/liberation/ })).toHaveAttribute('href', 'https://example.com/liberation')
  })

  it('says where to look when a component brings no text, and never links a foreign address', async () => {
    renderInApp(<ThemeProvider><AboutPage /></ThemeProvider>)
    const openXml = (await screen.findByText('DocumentFormat.OpenXml')).closest('[data-testid="license-row"]') as HTMLElement
    fireEvent.click(within(openXml).getByRole('button', { name: /DocumentFormat/ }))
    expect(within(openXml).getByText(/Der Lizenztext liegt der Komponente selbst bei/)).toBeInTheDocument()

    const react = (await screen.findByText('react')).closest('[data-testid="license-row"]') as HTMLElement
    fireEvent.click(within(react).getByRole('button', { name: /react/ }))
    expect(within(react).queryByRole('link')).toBeNull()
  })

  it('shows a list that cannot be loaded in full and copyable', async () => {
    get.mockRejectedValue(new ApiError(404, { code: 'not_found', detail: 'missing file' }))
    renderInApp(<ThemeProvider><AboutPage /></ThemeProvider>)
    const notice = await screen.findByTestId('error-notice')
    expect(notice).toHaveTextContent('Die Liste der Komponenten konnte nicht geladen werden.')
  })

  it('reaches "what is new" from here', async () => {
    vi.mocked(whatsNewApi.current).mockRejectedValue(new ApiError(404, { code: 'whats_new.not_available', detail: 'x' }))
    renderInApp(<ThemeProvider><AboutPage /></ThemeProvider>)
    fireEvent.click(await screen.findByTestId('about-whats-new'))
    expect(await screen.findByText('Für diese Version gibt es keine Versionshinweise.')).toBeInTheDocument()
  })

  it('shows the wordmark, the version and the credit line, and the update slot with its two links for an administrator', async () => {
    renderInApp(<ThemeProvider><AboutPage /></ThemeProvider>)
    expect(await screen.findByTestId('about-wordmark')).toBeInTheDocument()
    expect(await screen.findByTestId('update-slot')).toBeInTheDocument()
    expect(screen.getByTestId('about-whats-new')).toHaveTextContent('Was ist neu anzeigen')
    expect(screen.getByTestId('about-update-settings')).toHaveAttribute('href', '/admin?tab=updates')
    expect(screen.getByTestId('about-credit')).toHaveTextContent('♥')
  })

  it('shows a person the same page without any update hint, and asks nothing about updates', async () => {
    renderInApp(<ThemeProvider><AboutPage /></ThemeProvider>, { user: MEMBER })
    expect(await screen.findByTestId('about-version')).toHaveTextContent('v2026.11.12 (13.557)')
    expect(screen.queryByTestId('update-slot')).toBeNull()
    expect(screen.queryByTestId('about-update-settings')).toBeNull()
    expect(screen.getByTestId('about-whats-new')).toHaveTextContent('Neuerungen dieser Version')
    expect(updatesApi.status).not.toHaveBeenCalled()
  })

  it('marks the controls the hints of this page point at: the update slot for an administrator, what is new, the licences', async () => {
    renderInApp(<ThemeProvider><AboutPage /></ThemeProvider>)
    await screen.findByTestId('update-slot')
    for (const target of ['about-update-slot', 'about-whats-new', 'about-licenses']) {
      expect(document.querySelector(`[data-hint="${target}"]`), target).not.toBeNull()
    }
  })

  it('has no update slot to point at for a person, but still what is new and the licences', async () => {
    renderInApp(<ThemeProvider><AboutPage /></ThemeProvider>, { user: MEMBER })
    await screen.findByTestId('about-version')
    expect(document.querySelector('[data-hint="about-update-slot"]')).toBeNull()
    expect(document.querySelector('[data-hint="about-whats-new"]')).not.toBeNull()
    expect(document.querySelector('[data-hint="about-licenses"]')).not.toBeNull()
  })

  it('names the channel of a beta or nightly build next to the version', async () => {
    vi.mocked(publicApi.version).mockResolvedValue(versionOf('v2026.11.12.13.557 (β)', 'beta'))
    renderInApp(<ThemeProvider><AboutPage /></ThemeProvider>, { user: MEMBER })
    expect(await screen.findByTestId('channel-badge')).toHaveAttribute('data-channel', 'beta')
  })
})
