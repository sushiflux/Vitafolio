import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import i18n from 'i18next'
import { beforeAll, beforeEach, describe, expect, it, vi } from 'vitest'
import '../../i18n'
import { ApiError } from '../../api/client'
import { publicApi, updatesApi, whatsNewApi } from '../../api/endpoints'
import { ABOUT, notesOf, offeredStatus, statusOf, versionOf } from '../../test/fixtures'
import { renderInApp } from '../../test/render'
import { UpdatesTab } from './UpdatesTab'

vi.mock('../../api/endpoints', () => ({
  updatesApi: { status: vi.fn(), check: vi.fn(), setChannel: vi.fn(), setAutoCheck: vi.fn(), install: vi.fn() },
  publicApi: { version: vi.fn(), about: vi.fn() },
  whatsNewApi: { current: vi.fn(), pending: vi.fn(), markSeen: vi.fn(), history: vi.fn() },
}))

beforeAll(async () => {
  await i18n.changeLanguage('de')
})

beforeEach(() => {
  vi.clearAllMocks()
  vi.mocked(publicApi.version).mockResolvedValue(versionOf('v2026.11.12 (13.557)'))
  vi.mocked(publicApi.about).mockResolvedValue(ABOUT)
  vi.mocked(updatesApi.status).mockResolvedValue(statusOf())
})

describe('update page: channel', () => {
  it('starts on the standard (releases only) and explains it', async () => {
    renderInApp(<UpdatesTab />, { mode: 'desktop' })
    const group = await screen.findByRole('radiogroup', { name: 'Update-Kanal' })
    expect(within(group).getByRole('radio', { name: 'Standard' })).toBeChecked()
    expect(screen.getByTestId('update-channel-text')).toHaveTextContent('nur fertige Versionen (Releases)')
    expect(screen.getByText('Noch kein Kanal gewählt: Es gilt der Standard.')).toBeInTheDocument()
  })

  it.each([
    ['Beta', 'beta', 'Beta-Versionen zum Ausprobieren und außerdem alle fertigen Versionen'],
    ['Nightly', 'nightly', 'jede Änderung so schnell wie möglich und außerdem alle fertigen Versionen'],
  ])('saves the %s channel and shows its explanation', async (label, value, explanation) => {
    vi.mocked(updatesApi.setChannel).mockResolvedValue(statusOf({ channel: value as 'beta' | 'nightly', channelSaved: true }))
    renderInApp(<UpdatesTab />, { mode: 'desktop' })
    fireEvent.click(await screen.findByRole('radio', { name: label }))

    await waitFor(() => expect(updatesApi.setChannel).toHaveBeenCalledWith(value))
    await waitFor(() => expect(screen.getByTestId('update-channel-text')).toHaveTextContent(explanation))
    expect(screen.getByRole('radio', { name: label })).toBeChecked()
    expect(screen.queryByText('Noch kein Kanal gewählt: Es gilt der Standard.')).toBeNull()
  })

  it('shows the channel of a server read only, from its image tag, and offers no choice', async () => {
    vi.mocked(updatesApi.status).mockResolvedValue(statusOf({ host: 'server', channel: 'beta', channelSaved: true, dockerTag: 'beta', canInstall: false }))
    renderInApp(<UpdatesTab />, { mode: 'server' })
    const readOnly = await screen.findByTestId('update-channel-readonly')
    expect(readOnly).toHaveTextContent('Beta')
    expect(screen.getByTestId('update-channel-image')).toHaveTextContent('ghcr.io/example/vitafolio:beta')
    expect(screen.queryByRole('radiogroup', { name: 'Update-Kanal' })).toBeNull()
    expect(within(screen.getByTestId('update-channel')).queryByRole('radio')).toBeNull()
    expect(updatesApi.setChannel).not.toHaveBeenCalled()
    expect(screen.getByTestId('docker-command')).toHaveTextContent('docker pull ghcr.io/example/vitafolio:beta')
  })

  it('keeps the choice of the channel in the Windows program, where it decides what the built-in updater fetches', async () => {
    renderInApp(<UpdatesTab />, { mode: 'desktop' })
    expect(await screen.findByRole('radiogroup', { name: 'Update-Kanal' })).toBeInTheDocument()
    expect(screen.queryByTestId('update-channel-readonly')).toBeNull()
  })

  it('shows a failed save of the channel in full', async () => {
    vi.mocked(updatesApi.setChannel).mockRejectedValue(new ApiError(500, { code: 'server.error', detail: 'db locked' }))
    renderInApp(<UpdatesTab />, { mode: 'desktop' })
    fireEvent.click(await screen.findByRole('radio', { name: 'Nightly' }))
    const notice = await screen.findByTestId('error-notice')
    expect(notice).toHaveTextContent('Der Update-Kanal konnte nicht gespeichert werden.')
    expect(within(notice).getByTestId('copy-button')).toBeInTheDocument()
  })
})

describe('update page: automatic check', () => {
  it('starts on "at every program start" and explains each choice', async () => {
    renderInApp(<UpdatesTab />, { mode: 'desktop' })
    const group = await screen.findByRole('radiogroup', { name: 'Automatisch nach Updates suchen' })
    expect(within(group).getAllByRole('radio').map((radio) => radio.textContent)).toEqual(['Bei jedem Programmstart', 'Täglich', 'Wöchentlich', 'Nur von Hand'])
    expect(within(group).getByRole('radio', { name: 'Bei jedem Programmstart' })).toBeChecked()
    expect(screen.getByTestId('update-auto-check-text')).toHaveTextContent('beim Start')
  })

  it.each([
    ['Täglich', 'daily', 'höchstens einmal am Tag'],
    ['Wöchentlich', 'weekly', 'höchstens einmal in der Woche'],
    ['Nur von Hand', 'manual', 'nie von selbst'],
  ])('saves "%s" and shows its explanation', async (label, value, explanation) => {
    vi.mocked(updatesApi.setAutoCheck).mockResolvedValue(statusOf({ autoCheck: value as 'daily' | 'weekly' | 'manual' }))
    renderInApp(<UpdatesTab />, { mode: 'desktop' })
    fireEvent.click(await screen.findByRole('radio', { name: label }))
    await waitFor(() => expect(updatesApi.setAutoCheck).toHaveBeenCalledWith(value))
    await waitFor(() => expect(screen.getByTestId('update-auto-check-text')).toHaveTextContent(explanation))
    expect(screen.getByRole('radio', { name: label })).toBeChecked()
  })

  it('shows a failed save in full', async () => {
    vi.mocked(updatesApi.setAutoCheck).mockRejectedValue(new ApiError(500, { code: 'server.error', detail: 'db locked' }))
    renderInApp(<UpdatesTab />, { mode: 'desktop' })
    fireEvent.click(await screen.findByRole('radio', { name: 'Täglich' }))
    const notice = await screen.findByTestId('error-notice')
    expect(notice).toHaveTextContent('Die Einstellung konnte nicht gespeichert werden.')
    expect(within(notice).getByTestId('copy-button')).toBeInTheDocument()
  })
})

describe('update page: status', () => {
  it('shows the installed version with its channel, and always lets the user search for updates', async () => {
    vi.mocked(updatesApi.check).mockResolvedValue(offeredStatus())
    renderInApp(<UpdatesTab />, { mode: 'desktop' })
    expect(await screen.findByTestId('updates-current')).toHaveTextContent('v2026.11.12.13.557')
    expect(screen.getByTestId('channel-badge')).toHaveAttribute('data-channel', 'release')
    fireEvent.click(screen.getByTestId('updates-check'))

    await waitFor(() => expect(updatesApi.check).toHaveBeenCalledTimes(1))
    // No box of its own for the update: that is the update slot of the About page. The tab draws no mark and names no offered version.
    expect(screen.queryByTestId('update-slot')).toBeNull()
    expect(screen.queryByTestId('update-mark')).toBeNull()
    expect(screen.queryByText(/v2026.12.1/)).toBeNull()
    expect(screen.getByTestId('updates-to-about')).toHaveAttribute('href', '/about')
  })

  it('opens what is new in this version and from there the complete changelog', async () => {
    vi.mocked(whatsNewApi.current).mockResolvedValue(notesOf())
    renderInApp(<UpdatesTab />, { mode: 'desktop' })
    fireEvent.click(await screen.findByTestId('updates-whats-new'))
    const dialog = await screen.findByRole('dialog', { name: /Neu in/ })
    expect(within(dialog).getByTestId('whats-new-all')).toBeInTheDocument()
  })

  it('can search even in a development build, and says that it offers nothing', async () => {
    vi.mocked(updatesApi.status).mockResolvedValue(statusOf({ state: 'devBuild', currentChannel: 'dev', canInstall: false }))
    renderInApp(<UpdatesTab />, { mode: 'desktop' })
    expect(await screen.findByText(/Dies ist ein Entwicklungsstand/)).toBeInTheDocument()
    expect(screen.getByTestId('updates-check')).toBeEnabled()
  })

  it('explains a version that cannot be compared instead of offering something', async () => {
    vi.mocked(updatesApi.status).mockResolvedValue(offeredStatus({ state: 'unknownVersion' }))
    renderInApp(<UpdatesTab />, { mode: 'desktop' })
    expect(await screen.findByText(/lässt sich nicht mit den veröffentlichten Versionen vergleichen/)).toBeInTheDocument()
  })

  it('shows the failure of a check in full and copyable', async () => {
    vi.mocked(updatesApi.status).mockResolvedValue(statusOf({ state: 'error', error: 'GitHub answered 403: rate limit exceeded for 203.0.113.9' }))
    renderInApp(<UpdatesTab />, { mode: 'desktop' })
    const notice = await screen.findByTestId('error-notice')
    expect(notice).toHaveTextContent('rate limit exceeded for 203.0.113.9')
    expect(within(notice).getByTestId('copy-button')).toBeInTheDocument()
  })

  it('takes the link to all releases from the source address the server names, not from a fixed one', async () => {
    renderInApp(<UpdatesTab />, { mode: 'desktop' })
    const link = await screen.findByRole('link', { name: /Alle Veröffentlichungen/ })
    expect(link).toHaveAttribute('href', 'https://example.com/org/vitafolio/releases')
  })

  it('uses the release link for the manual download when the copy cannot install itself', async () => {
    vi.mocked(updatesApi.status).mockResolvedValue(offeredStatus({ canInstall: false }))
    renderInApp(<UpdatesTab />, { mode: 'desktop' })
    expect(await screen.findByText(/nicht mit dem Setup-Programm installiert/)).toBeInTheDocument()
    expect(screen.getByRole('link', { name: /Zu den GitHub Releases/ })).toHaveAttribute('href', 'https://example.com/org/vitafolio/releases')
  })
})
