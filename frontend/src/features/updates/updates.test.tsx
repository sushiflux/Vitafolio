import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import i18n from 'i18next'
import { afterEach, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest'
import '../../i18n'
import { ApiError } from '../../api/client'
import { publicApi, updatesApi, whatsNewApi } from '../../api/endpoints'
import type { UpdateChanges, UpdateInstall, UpdateStatusDto } from '../../api/types'
import { useRegisterUnsaved } from '../../hooks/unsavedRegistry'
import { useAutoSave } from '../../hooks/useAutoSave'
import { ABOUT, MEMBER, offeredStatus, statusOf, versionOf } from '../../test/fixtures'
import { renderInApp } from '../../test/render'
import { DEMO_STATES, demoStatus } from './demo'
import { UpdateCenter } from './UpdateCenter'
import { UpdateInfoLink } from './UpdateInfoLink'
import { UpdateWindow } from './UpdateWindow'
import { formatSize, markOf, updateView } from './updateModel'
import { installTiming } from './useInstallUpdate'

vi.mock('../../api/endpoints', () => ({
  updatesApi: { status: vi.fn(), check: vi.fn(), setChannel: vi.fn(), setAutoCheck: vi.fn(), download: vi.fn(), install: vi.fn(), installOnExit: vi.fn(), changes: vi.fn() },
  publicApi: { version: vi.fn(), about: vi.fn() },
  whatsNewApi: { history: vi.fn(), current: vi.fn(), pending: vi.fn(), markSeen: vi.fn() },
}))

beforeAll(async () => {
  await i18n.changeLanguage('de')
})

const CHANGES: UpdateChanges = {
  tag: 'v2026.12.1',
  display: 'v2026.12.1 (4.200)',
  language: 'de',
  entries: [
    {
      version: 'v2026.12.1 (4.200)',
      date: '2026-12-01',
      summary: null,
      lines: [
        { area: 'Skizze', category: 'new', text: 'Rechteck mit **zwei Klicks**.', audience: 'all', maintenance: false },
        { area: 'Einstellungen', category: 'fixed', text: 'Nur für Verwalter.', audience: 'admin', maintenance: false },
      ],
    },
    {
      version: 'v2026.11.12 (13.557)',
      date: '2026-11-12',
      summary: null,
      lines: [{ area: 'Skizze', category: 'changed', text: 'Ältere Änderung.', audience: 'all', maintenance: false }],
    },
  ],
}

beforeEach(() => {
  vi.clearAllMocks()
  vi.mocked(updatesApi.status).mockResolvedValue(statusOf())
  // The server names the notes by the version asked for, as it does when a prepared package is older than the offer
  vi.mocked(updatesApi.changes).mockImplementation(async (_language, tag) => ({ ...CHANGES, tag: tag ?? CHANGES.tag }))
  vi.mocked(publicApi.version).mockResolvedValue(versionOf('v2026.11.12 (13.557)'))
  vi.mocked(publicApi.about).mockResolvedValue(ABOUT)
})

/** A page that holds unsaved input, like a changed draft. */
function Draft() {
  useRegisterUnsaved(true)
  return <p>draft</p>
}

/** A form that saves by itself and has typed input waiting; `save` decides what the server does with it. */
function TypingForm({ save }: { save: () => Promise<unknown> }) {
  const form = useAutoSave<{ text: string }, unknown>({ initial: { text: '' }, save, isSendable: () => true })
  return <button onClick={() => form.setValue({ text: 'getippt' })}>tippen</button>
}

const withInstall = (install: Partial<UpdateInstall>, overrides: Partial<UpdateStatusDto> = {}) =>
  offeredStatus({ install: { state: 'idle', targetTag: 'v2026.12.1', targetDisplay: 'v2026.12.1 (4.200)', ...install }, ...overrides })

describe('the views of an update', () => {
  it.each([
    ['unknown', 'unknown', 'none'],
    ['upToDate', 'upToDate', 'none'],
    ['available', 'available', 'dot'],
    ['downloading', 'downloading', 'progress'],
    ['ready', 'ready', 'ready'],
    ['onExit', 'onExit', 'onExit'],
    ['restarting', 'restarting', 'ready'],
    ['downloadFailed', 'downloadFailed', 'warning'],
    ['checkFailed', 'checkFailed', 'warning'],
    ['dev', 'devBuild', 'none'],
  ])('demo state %s is the view %s with the mark %s', (name, view, mark) => {
    const status = demoStatus(name)
    expect(updateView(status)).toBe(view)
    expect(markOf(updateView(status))).toBe(mark)
  })

  it('offers a demo for every state and a status that says it is an invented one', () => {
    expect(DEMO_STATES).toHaveLength(11)
    for (const name of DEMO_STATES) expect(demoStatus(name).dockerImage).toBe('ghcr.io/example/vitafolio')
  })

  it('shows nothing about an automatic check that failed: only a check somebody started counts', () => {
    expect(updateView(statusOf({ state: 'error', error: 'offline', checkFailedManually: false }))).toBe('upToDate')
    expect(updateView(statusOf({ state: 'error', error: 'offline', checkFailedManually: true }))).toBe('checkFailed')
  })

  it('writes the size of a download in megabytes by the language and nothing for an unknown one', () => {
    expect(formatSize(118_000_000, 'de')).toBe('113 MB')
    expect(formatSize(118_000_000, 'en')).toBe('113 MB')
    expect(formatSize(null, 'de')).toBe('')
  })
})

describe('the info icon', () => {
  const markOfIcon = async () => (await screen.findByTestId('open-about')).getAttribute('data-update-mark')

  it('leads to the About page and has no mark when nothing is new', async () => {
    renderInApp(<UpdateInfoLink />)
    const link = await screen.findByTestId('open-about')
    expect(link).toHaveAttribute('href', '/about')
    await waitFor(() => expect(updatesApi.status).toHaveBeenCalled())
    expect(link).toHaveAttribute('data-update-mark', 'none')
    expect(link.getAttribute('aria-label')).toContain('Über Vitafolio')
    expect(screen.queryByTestId('update-mark')).toBeNull()
  })

  it.each([
    ['available', 'dot', 'Info · Update verfügbar'],
    ['downloading', 'progress', 'Info · Update wird geladen 42 %'],
    ['ready', 'ready', 'Info · Update bereit'],
    ['onExit', 'onExit', 'Info · Update wird beim Beenden installiert'],
    ['checkFailed', 'warning', 'Info · Update-Suche fehlgeschlagen'],
    ['downloadFailed', 'warning', 'Info · Update-Download fehlgeschlagen'],
  ])('shows the state "%s" as the mark %s and says it in words', async (name, mark, label) => {
    vi.mocked(updatesApi.status).mockResolvedValue(demoStatus(name))
    renderInApp(<UpdateInfoLink />)
    await waitFor(async () => expect(await markOfIcon()).toBe(mark))
    expect(screen.getByTestId('open-about')).toHaveAttribute('aria-label', label)
    expect(screen.getByTestId('update-mark')).toBeInTheDocument()
  })

  it('draws the progress ring around the icon while it downloads', async () => {
    vi.mocked(updatesApi.status).mockResolvedValue(demoStatus('downloading'))
    renderInApp(<UpdateInfoLink />)
    expect(await screen.findByTestId('update-ring')).toBeInTheDocument()
  })

  it('shows nothing for a development build, even if the server names a newer version', async () => {
    vi.mocked(updatesApi.status).mockResolvedValue(offeredStatus({ state: 'devBuild', currentChannel: 'dev' }))
    renderInApp(<UpdateInfoLink />)
    await waitFor(() => expect(updatesApi.status).toHaveBeenCalled())
    expect(await markOfIcon()).toBe('none')
  })

  it('is the plain icon for somebody who may not manage updates, and the status is not even asked for', async () => {
    vi.mocked(updatesApi.status).mockResolvedValue(offeredStatus())
    renderInApp(<UpdateInfoLink />, { mode: 'server', user: MEMBER })
    expect(await markOfIcon()).toBe('none')
    await new Promise((resolve) => setTimeout(resolve, 30))
    expect(updatesApi.status).not.toHaveBeenCalled()
  })
})

describe('the update slot', () => {
  const slot = async () => await screen.findByTestId('update-slot')
  const view = async () => (await slot()).getAttribute('data-view')

  it('is there with its search button even when nothing is known yet; the search is the only filled button', async () => {
    vi.mocked(updatesApi.status).mockResolvedValue(statusOf({ checkedAt: null }))
    renderInApp(<UpdateCenter />)
    expect(await screen.findByText('Noch nicht nach Updates gesucht')).toBeInTheDocument()
    const check = screen.getByTestId('update-slot-check')
    expect(check).toHaveTextContent('Nach Updates suchen')
    expect(check).toHaveClass('btn-confirm')
    expect(screen.queryByTestId('update-slot-action')).toBeNull()
  })

  it('does not vanish when the status request fails: the reason in full and copyable, and a retry that asks again', async () => {
    vi.mocked(updatesApi.status).mockRejectedValueOnce(new ApiError(500, { status: 500, code: 'internal' }))
    renderInApp(<UpdateCenter />)
    const failed = await screen.findByTestId('update-slot-error')
    expect(within(failed).getByTestId('error-notice')).toBeInTheDocument()
    expect(within(failed).getByTestId('copy-button')).toBeInTheDocument()
    fireEvent.click(screen.getByTestId('update-slot-retry'))
    expect(await screen.findByTestId('update-slot')).toBeInTheDocument()
    expect(screen.queryByTestId('update-slot-error')).toBeNull()
    expect(updatesApi.status).toHaveBeenCalledTimes(2)
  })

  it('keeps the height of the slot while the status is still loading', async () => {
    vi.mocked(updatesApi.status).mockReturnValue(new Promise(() => undefined))
    renderInApp(<UpdateCenter />)
    expect(await screen.findByTestId('update-slot-loading')).toHaveClass('min-h-[13.5rem]')
  })

  it('lets the admin reach the complete error of a failed backup in the ready state, through the window with the booking button', async () => {
    vi.mocked(updatesApi.status).mockResolvedValue(withInstall({ state: 'ready', error: 'Sicherung fehlgeschlagen', errorCode: 'updates.backup_failed', errorDetails: 'IOException: Datenträger voll' }))
    renderInApp(<UpdateCenter />)
    fireEvent.click(await screen.findByTestId('update-slot-error-details'))
    const dialog = await screen.findByRole('dialog')
    expect(within(dialog).getByTestId('error-notice')).toBeInTheDocument()
    expect(within(dialog).getByTestId('copy-button')).toBeInTheDocument()
    expect(within(dialog).getByTestId('update-window-on-exit')).toBeInTheDocument()
  })

  it('shows a dropped booking (updates.on_exit_dropped) in the slot with a way to the complete, copyable error', async () => {
    vi.mocked(updatesApi.status).mockResolvedValue(
      statusOf({ checkedAt: '2026-11-30T10:00:00Z', install: { state: 'idle', errorCode: 'updates.on_exit_dropped', error: 'dropped', errorDetails: 'Sicherung nicht fertig' } }),
    )
    renderInApp(<UpdateCenter />)
    expect(await screen.findByTestId('update-slot-detail')).toHaveTextContent('nicht installiert')
    fireEvent.click(screen.getByTestId('update-slot-error-details'))
    const dialog = await screen.findByRole('alertdialog')
    expect(within(dialog).getByTestId('copy-button')).toBeInTheDocument()
  })

  it('reserves the room of the longest install error in each sentence it can stand in, as invisible copies that are no text of the page', async () => {
    renderInApp(<UpdateCenter />)
    const detail = await screen.findByTestId('update-slot-detail')
    const reserved = [...detail.querySelectorAll('[data-reserved]')].map((node) => node.getAttribute('data-reserved') ?? '')
    const longest = 'Das beim Beenden vorgemerkte Update wurde nicht installiert, weil die Sicherung vor dem Update nicht fertig wurde.'
    // The longest German text (updates.on_exit_dropped) in the sentence of a failed download, of a prepared update, behind the check and the offer ...
    expect(reserved.some((text) => text.startsWith('Das Update konnte nicht geladen werden: ' + longest))).toBe(true)
    expect(reserved.some((text) => text.startsWith('Die Sicherung vor dem Update ist nicht gelungen, das Update bleibt bereit: ' + longest))).toBe(true)
    expect(reserved.some((text) => text.startsWith('Zuletzt geprüft: ') && text.includes(longest))).toBe(true)
    // ... each with the "Details" link that follows it, and not the fixed-channel text, which belongs to the channel switch
    expect(reserved.every((text) => text.endsWith(' Details'))).toBe(true)
    expect(reserved.some((text) => text.includes('lässt sich hier nicht ändern'))).toBe(false)
    // Nothing of it is text a reader, find-in-page or a test can see
    expect(detail).not.toHaveTextContent('nicht installiert')
  })

  it('says it is up to date with the time of the check, and the search is neutral then', async () => {
    renderInApp(<UpdateCenter />)
    expect(await screen.findByText('Sie nutzen die neueste Version')).toBeInTheDocument()
    expect(screen.getByTestId('update-slot-detail')).toHaveTextContent('Zuletzt geprüft:')
    expect(screen.getByTestId('update-slot-check')).toHaveClass('btn-secondary')
  })

  it('searches, shows the spinner over the label of the button and then the answer', async () => {
    let finish: (value: UpdateStatusDto) => void = () => undefined
    vi.mocked(updatesApi.check).mockReturnValue(new Promise((resolve) => (finish = resolve)))
    renderInApp(<UpdateCenter />)
    fireEvent.click(await screen.findByTestId('update-slot-check'))
    await waitFor(() => expect(screen.getByTestId('update-slot')).toHaveAttribute('data-view', 'checking'))
    expect(screen.getByTestId('update-slot-check')).toHaveAttribute('aria-busy', 'true')
    finish(demoStatus('available'))
    await waitFor(() => expect(screen.getByTestId('update-slot')).toHaveAttribute('data-view', 'available'))
    expect(screen.getByTestId('update-slot-title')).toHaveTextContent('Update verfügbar · v2026.12.1.4.200 (β)')
  })

  it('shows the download with its percentage and the size, the search is locked with its reason', async () => {
    vi.mocked(updatesApi.status).mockResolvedValue(demoStatus('downloading'))
    renderInApp(<UpdateCenter />)
    expect(await screen.findByTestId('update-slot-title')).toHaveTextContent('Update wird geladen · 42 %')
    expect(screen.getByRole('progressbar')).toHaveAttribute('aria-valuenow', '42')
    expect(screen.getByTestId('update-slot-detail')).toHaveTextContent('113 MB')
    expect(screen.getByTestId('update-slot-check')).toBeDisabled()
    expect(screen.getByTestId('update-slot-action')).toHaveTextContent('Fortschritt anzeigen')
  })

  it('keeps the same height in every state', async () => {
    renderInApp(<UpdateCenter />)
    expect((await slot()).className).toContain('min-h-[13.5rem]')
    expect(screen.getByTestId('update-slot-detail').className).toContain('min-h-[4.5rem]')
  })

  it('shows a failed manual check with the way to its reason, in full and copyable', async () => {
    vi.mocked(updatesApi.status).mockResolvedValue(demoStatus('checkFailed'))
    renderInApp(<UpdateCenter />)
    fireEvent.click(await screen.findByTestId('update-slot-action'))
    const error = await screen.findByTestId('error-dialog')
    expect(error).toHaveTextContent('GitHub API returned HTTP 503')
    expect(within(error.closest('[role="alertdialog"]') as HTMLElement).getByTestId('copy-button')).toBeInTheDocument()
  })

  it('shows a failed download with its reason, says nothing was touched, and tries again on request', async () => {
    vi.mocked(updatesApi.status).mockResolvedValue(demoStatus('downloadFailed'))
    vi.mocked(updatesApi.download).mockResolvedValue(demoStatus('downloading'))
    renderInApp(<UpdateCenter />)
    expect(await screen.findByTestId('update-slot-detail')).toHaveTextContent('Ihre installierte Version und Ihre Daten sind unverändert')
    fireEvent.click(screen.getByTestId('update-slot-action'))
    await waitFor(() => expect(updatesApi.download).toHaveBeenCalledTimes(1))
    await waitFor(async () => expect(await view()).toBe('downloading'))
  })

  it('names the booking and takes it back', async () => {
    vi.mocked(updatesApi.status).mockResolvedValue(demoStatus('onExit'))
    vi.mocked(updatesApi.installOnExit).mockResolvedValue(demoStatus('ready'))
    renderInApp(<UpdateCenter />)
    expect(await screen.findByTestId('update-slot-title')).toHaveTextContent('Wird beim Beenden installiert')
    fireEvent.click(screen.getByTestId('update-slot-action'))
    await waitFor(() => expect(updatesApi.installOnExit).toHaveBeenCalledWith(false))
    await waitFor(async () => expect(await view()).toBe('ready'))
  })
})

/** The window open on a status, as it stays open while a download turns ready (the slot offers it only before that). */
function renderWindow(data: UpdateStatusDto) {
  const never = () => Promise.resolve(true)
  return renderInApp(<UpdateWindow open onClose={() => undefined} data={data} restart={never} installOnExit={never} retryDownload={never} busy={{ restarting: false, scheduling: false, retrying: false }} />)
}

describe('the update window', () => {
  it('opens only from the slot and only when an update exists: installed and new side by side with their channel badges', async () => {
    vi.mocked(updatesApi.status).mockResolvedValue(demoStatus('available'))
    renderInApp(<UpdateCenter />)
    expect(screen.queryByRole('dialog')).toBeNull()
    fireEvent.click(await screen.findByTestId('update-slot-action'))

    const dialog = await screen.findByRole('dialog', { name: 'Update auf v2026.12.1.4.200 (β)' })
    const versions = within(dialog).getAllByTestId('update-window-version')
    expect(versions.map((v) => v.textContent)).toEqual(['v2026.11.12.13.557 (β)', 'v2026.12.1.4.200 (β)'])
    expect(within(dialog).getAllByTestId('channel-badge').map((b) => b.getAttribute('data-channel'))).toEqual(['beta', 'beta'])
    expect(dialog).toHaveTextContent('113 MB')
    // The new version's own entry, in the badges of "What's new"; no count of skipped versions
    const entry = await within(dialog).findByTestId('update-window-entry')
    expect(entry).toHaveTextContent('Rechteck mit zwei Klicks.')
    expect(entry).not.toHaveTextContent('Ältere Änderung.')
    expect(within(entry).getAllByTestId('change-badge').length).toBeGreaterThan(0)
    expect(dialog).not.toHaveTextContent(/übersprungen/i)
  })

  it('opens the complete changelog from the release text with the link "Alle Änderungen anzeigen"', async () => {
    vi.mocked(updatesApi.status).mockResolvedValue(demoStatus('available'))
    renderInApp(<UpdateCenter />)
    fireEvent.click(await screen.findByTestId('update-slot-action'))
    fireEvent.click(await screen.findByTestId('update-window-all'))
    const all = await screen.findByRole('dialog', { name: 'Alle Änderungen' })
    expect(within(all).getAllByTestId('all-changes-entry').map((e) => e.getAttribute('aria-label'))).toEqual(['v2026.12.1 (4.200)', 'v2026.11.12 (13.557)'])
    expect(all).toHaveTextContent('Ältere Änderung.')
    // Nothing was fetched from the shipped file: the entries came with the release
    expect(whatsNewApi.history).not.toHaveBeenCalled()
  })

  it('has "Später" that only closes it', async () => {
    vi.mocked(updatesApi.status).mockResolvedValue(demoStatus('downloading'))
    renderInApp(<UpdateCenter />)
    fireEvent.click(await screen.findByTestId('update-slot-action'))
    const dialog = await screen.findByRole('dialog')
    expect(within(dialog).getByRole('progressbar')).toHaveAttribute('aria-valuenow', '42')
    fireEvent.click(within(dialog).getByRole('button', { name: 'Später' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(updatesApi.install).not.toHaveBeenCalled()
  })

  it('shows the steps for Docker instead of an installer, and nothing about restarting', async () => {
    vi.mocked(updatesApi.status).mockResolvedValue(demoStatus('docker'))
    renderInApp(<UpdateCenter />, { mode: 'server' })
    fireEvent.click(await screen.findByTestId('update-slot-action'))
    const dialog = await screen.findByRole('dialog')
    expect(within(dialog).getByTestId('docker-command')).toHaveTextContent('docker pull ghcr.io/example/vitafolio:beta')
    expect(within(dialog).queryByRole('button', { name: 'Jetzt neu starten' })).toBeNull()
  })

  it('says calmly that a release without notes has none', async () => {
    vi.mocked(updatesApi.status).mockResolvedValue(demoStatus('available'))
    vi.mocked(updatesApi.changes).mockRejectedValue(new ApiError(404, { code: 'updates.none', detail: 'none' }))
    renderInApp(<UpdateCenter />)
    fireEvent.click(await screen.findByTestId('update-slot-action'))
    expect(await screen.findByText('Zu diesem Update liegen keine Versionshinweise vor.')).toBeInTheDocument()
  })

  it('offers "Jetzt neu starten" once the update is ready, with "Beim Beenden installieren" next to it, and books it', async () => {
    vi.mocked(updatesApi.status).mockResolvedValue(demoStatus('ready'))
    vi.mocked(updatesApi.installOnExit).mockResolvedValue(demoStatus('onExit'))
    renderInApp(<UpdateCenter />)
    // The slot's own action is the restart; the window is opened by nothing but the slot
    expect(await screen.findByTestId('update-slot-action')).toHaveTextContent('Jetzt neu starten')
    fireEvent.click(screen.getByTestId('update-slot-title'))
    expect(screen.queryByRole('dialog')).toBeNull()
  })

  it('names the prepared version, not the newer one on offer, in title, version, size and notes', async () => {
    const newer = { tag: 'v2026.12.2', display: 'v2026.12.2 (4.300)', channel: 'release', htmlUrl: 'https://example.com/releases/v2026.12.2', publishedAt: '2026-12-02T09:00:00Z', downloadSize: 200_000_000 }
    renderWindow(withInstall({ state: 'ready' }, { available: newer }))
    const dialog = await screen.findByRole('dialog', { name: 'Update auf v2026.12.1 (4.200)' })
    expect(within(dialog).getAllByTestId('update-window-version').map((v) => v.textContent)).toEqual(['v2026.11.12.13.557', 'v2026.12.1 (4.200)'])
    // The size and the date of the newer release would be wrong for the package that gets installed
    expect(dialog).not.toHaveTextContent('191 MB')
    expect(dialog).not.toHaveTextContent('113 MB')
    expect(within(dialog).queryByRole('link')).toBeNull()
    await waitFor(() => expect(updatesApi.changes).toHaveBeenCalledWith('de', 'v2026.12.1'))
    expect(dialog).not.toHaveTextContent('v2026.12.2')
  })

  it('shows no notes under a version the server answered another one for', async () => {
    vi.mocked(updatesApi.changes).mockResolvedValue({ ...CHANGES, tag: 'v2026.12.2' })
    renderWindow(withInstall({ state: 'ready' }, { available: { tag: 'v2026.12.2', display: 'v2026.12.2', channel: 'release' } }))
    expect(await screen.findByText('Zu diesem Update liegen keine Versionshinweise vor.')).toBeInTheDocument()
    expect(screen.queryByTestId('update-window-entry')).toBeNull()
  })

  it('does not turn a foreign address in the release data into a link', async () => {
    vi.mocked(updatesApi.status).mockResolvedValue(offeredStatus({ available: { tag: 'v1', display: 'v1', channel: 'release', htmlUrl: 'javascript:alert(1)' } }))
    renderInApp(<UpdateCenter />)
    fireEvent.click(await screen.findByTestId('update-slot-action'))
    const dialog = await screen.findByRole('dialog')
    expect(within(dialog).queryByRole('link')).toBeNull()
  })
})

describe('restarting after the download', () => {
  beforeEach(() => {
    vi.mocked(updatesApi.status).mockResolvedValue(demoStatus('ready'))
    vi.mocked(updatesApi.install).mockResolvedValue(demoStatus('restarting'))
  })

  it('restarts at once, without a question, when no input would be lost', async () => {
    renderInApp(<UpdateCenter />)
    fireEvent.click(await screen.findByTestId('update-slot-action'))
    await waitFor(() => expect(updatesApi.install).toHaveBeenCalledTimes(1))
    expect(screen.queryByRole('alertdialog')).toBeNull()
  })

  it('says what would be lost when there is unsaved input and offers to stay, to install on closing, or to discard', async () => {
    renderInApp(
      <>
        <Draft />
        <UpdateCenter />
      </>,
    )
    fireEvent.click(await screen.findByTestId('update-slot-action'))

    const dialog = await screen.findByRole('alertdialog')
    expect(within(dialog).getByTestId('install-unsaved-warning')).toHaveTextContent('Eingaben in einem offenen Fenster gehen beim Neustart verloren')
    expect(within(dialog).getByRole('button', { name: 'Abbrechen' })).toHaveFocus()
    expect(within(dialog).getByRole('button', { name: 'Beim Beenden installieren' })).toBeInTheDocument()
    expect(within(dialog).getByRole('button', { name: 'Verwerfen und neu starten' })).toBeInTheDocument()

    fireEvent.click(within(dialog).getByRole('button', { name: 'Abbrechen' }))
    await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull())
    expect(updatesApi.install).not.toHaveBeenCalled()
    expect(updatesApi.installOnExit).not.toHaveBeenCalled()
  })

  it('restarts after "Verwerfen und neu starten" despite the unsaved input', async () => {
    renderInApp(
      <>
        <Draft />
        <UpdateCenter />
      </>,
    )
    fireEvent.click(await screen.findByTestId('update-slot-action'))
    fireEvent.click(await screen.findByRole('button', { name: 'Verwerfen und neu starten' }))
    await waitFor(() => expect(updatesApi.install).toHaveBeenCalledTimes(1))
  })

  it('books the installation for the close instead, and does not restart', async () => {
    vi.mocked(updatesApi.installOnExit).mockResolvedValue(demoStatus('onExit'))
    renderInApp(
      <>
        <Draft />
        <UpdateCenter />
      </>,
    )
    fireEvent.click(await screen.findByTestId('update-slot-action'))
    fireEvent.click(await screen.findByRole('button', { name: 'Beim Beenden installieren' }))
    await waitFor(() => expect(updatesApi.installOnExit).toHaveBeenCalledWith(true))
    expect(updatesApi.install).not.toHaveBeenCalled()
  })

  describe('with forms that save by themselves', () => {
    afterEach(() => {
      installTiming.flushWaitMs = 5000
    })

    it('sends what is waiting first and does not ask when the server took it', async () => {
      const save = vi.fn().mockResolvedValue({})
      renderInApp(
        <>
          <TypingForm save={save} />
          <UpdateCenter />
        </>,
      )
      fireEvent.click(screen.getByRole('button', { name: 'tippen' }))
      expect(save).not.toHaveBeenCalled() // still in the quiet period
      fireEvent.click(await screen.findByTestId('update-slot-action'))
      await waitFor(() => expect(updatesApi.install).toHaveBeenCalledTimes(1))
      expect(save).toHaveBeenCalledTimes(1)
      expect(screen.queryByRole('alertdialog')).toBeNull()
    })

    it('asks when the input could not be sent, and says what happens to it', async () => {
      const save = vi.fn().mockRejectedValue(new ApiError(500, { status: 500, code: 'internal' }))
      renderInApp(
        <>
          <TypingForm save={save} />
          <UpdateCenter />
        </>,
      )
      fireEvent.click(screen.getByRole('button', { name: 'tippen' }))
      fireEvent.click(await screen.findByTestId('update-slot-action'))
      const dialog = await screen.findByRole('alertdialog')
      expect(save).toHaveBeenCalledTimes(1)
      expect(within(dialog).getByTestId('install-unsaved-warning')).toHaveTextContent('bleiben als Kopie auf diesem Rechner')
      expect(updatesApi.install).not.toHaveBeenCalled()
    })

    it('does not wait for ever for a send that hangs: after the waiting time the input counts as not sent', async () => {
      installTiming.flushWaitMs = 300
      const save = vi.fn(() => new Promise<never>(() => undefined))
      renderInApp(
        <>
          <TypingForm save={save} />
          <UpdateCenter />
        </>,
      )
      fireEvent.click(screen.getByRole('button', { name: 'tippen' }))
      fireEvent.click(await screen.findByTestId('update-slot-action'))
      expect(await screen.findByRole('alertdialog')).toBeInTheDocument()
    })
  })

  it.each([
    ['backup', 'Gerade läuft eine Sicherung. Warten Sie, bis sie fertig ist'],
    ['restore', 'Gerade wird eine Sicherung wiederhergestellt.'],
  ])('shows why the restart is refused while a %s is running', async (reason, text) => {
    vi.mocked(updatesApi.install).mockRejectedValue(new ApiError(409, { code: 'updates.busy', detail: 'busy', params: { reason } }))
    renderInApp(<UpdateCenter />)
    fireEvent.click(await screen.findByTestId('update-slot-action'))
    const error = await screen.findByTestId('error-dialog')
    expect(error).toHaveTextContent(text)
    expect(within(error.closest('[role="alertdialog"]') as HTMLElement).getByTestId('copy-button')).toBeInTheDocument()
  })

  it('shows a failed backup with the update still ready', async () => {
    vi.mocked(updatesApi.status).mockResolvedValue(
      withInstall({ state: 'ready', errorCode: 'updates.backup_failed', error: 'The backup before the update failed', errorDetails: 'The backup before the update failed: disk full' }),
    )
    renderInApp(<UpdateCenter />)
    expect(await screen.findByTestId('update-slot-detail')).toHaveTextContent('Die Sicherung vor dem Update ist nicht gelungen, das Update bleibt bereit')
    expect(screen.getByTestId('update-slot-action')).toHaveTextContent('Jetzt neu starten')
  })
})
