import { useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { ApiError } from '../../api/client'
import { updatesApi } from '../../api/endpoints'
import type { LanguageCode, UpdateStatusDto } from '../../api/types'
import { Button } from '../../components/ui/Button'
import { ChannelBadge } from '../../components/ui/ChannelBadge'
import { Dialog } from '../../components/ui/Dialog'
import { ErrorNotice, Notice } from '../../components/ui/Notice'
import { Loading } from '../../components/ui/Page'
import { useDateFormat } from '../../hooks/useDateFormat'
import { safeHttpUrl } from '../../format'
import { releasesUrl, useAbout } from '../../hooks/useAbout'
import { EntriesDialog } from '../whats-new/AllChangesDialog'
import { ChangesView } from '../whats-new/ChangesView'
import { DockerUpdateSteps } from './DockerUpdateSteps'
import { formatSize, installError, shownUpdate, updateView } from './updateModel'

interface UpdateWindowProps {
  open: boolean
  onClose: () => void
  data: UpdateStatusDto
  restart: () => Promise<boolean>
  installOnExit: (enabled: boolean) => Promise<boolean>
  retryDownload: () => Promise<boolean>
  busy: { restarting: boolean; scheduling: boolean; retrying: boolean }
}

function Version({ label, version, channel, extra }: { label: string; version: string; channel: string | null; extra?: string }) {
  return (
    <div className="min-w-0 rounded-md border border-line bg-surface-2 p-4">
      <p className="text-xs font-semibold tracking-wide text-ink-muted uppercase">{label}</p>
      <p className="mt-1.5 font-mono text-base font-semibold break-words text-ink" data-testid="update-window-version">
        {version}
      </p>
      <div className="mt-2 flex min-h-6 flex-wrap items-center gap-x-3 gap-y-1">
        {channel && <ChannelBadge channel={channel} />}
        {extra && <span className="text-xs text-ink-muted">{extra}</span>}
      </div>
    </div>
  )
}

/**
 * The update window. It only opens from the update slot, so only when an update really exists: the installed and the new version side by
 * side with their channel badges, the size of the download, what is new in the new version (its own entry from the text of its release)
 * with the link "Alle Änderungen anzeigen", and the progress of the download. No count of skipped versions. "Später" closes it, the
 * download goes on; once the update is ready "Jetzt neu starten" is the main action, after a failed download "Erneut versuchen".
 */
export function UpdateWindow({ open, onClose, data, restart, installOnExit, retryDownload, busy }: UpdateWindowProps) {
  const { t, i18n } = useTranslation()
  const dates = useDateFormat()
  const about = useAbout()
  const [all, setAll] = useState(false)
  const language: LanguageCode = i18n.language.startsWith('en') ? 'en' : 'de'
  // What "Jetzt neu starten" installs: the prepared version while a package is on its way or ready, otherwise the one on offer.
  const shown = shownUpdate(data)
  const offer = shown?.offer ?? null
  const view = updateView(data)
  const install = data.install

  const changes = useQuery({
    queryKey: ['updates', 'changes', language, shown?.tag],
    queryFn: () => updatesApi.changes(language, shown?.tag),
    enabled: open && Boolean(shown),
    retry: false,
    staleTime: 1000 * 60 * 10,
  })
  // Notes of another version than the one named above are never shown under it (a server that does not know the version asked for).
  const entries = changes.data && changes.data.tag === shown?.tag ? changes.data.entries : []
  const own = entries[0]
  const notAvailable = changes.error instanceof ApiError && changes.error.status === 404

  const releases = releasesUrl(about.data?.sourceUrl)
  const notesLink = safeHttpUrl(offer?.htmlUrl)
  const progress = view === 'downloading' ? (install.progress ?? 0) : null
  const size = formatSize(offer?.downloadSize, i18n.language)

  const footer =
    view === 'ready' || view === 'onExit' ? (
      <>
        <Button onClick={onClose}>{t('updates.window.later')}</Button>
        <Button busy={busy.scheduling} onClick={() => void installOnExit(view === 'ready')} data-testid="update-window-on-exit">
          {view === 'ready' ? t('updates.restart.onExit') : t('updates.slot.cancelBooking')}
        </Button>
        <Button variant="confirm" icon="refresh" busy={busy.restarting} onClick={() => void restart()} data-testid="update-window-restart">
          {t('updates.slot.restart')}
        </Button>
      </>
    ) : view === 'downloadFailed' ? (
      <>
        <Button onClick={onClose}>{t('updates.window.later')}</Button>
        <Button variant="confirm" icon="refresh" busy={busy.retrying} onClick={() => void retryDownload()} data-testid="update-window-retry">
          {t('updates.slot.retry')}
        </Button>
      </>
    ) : (
      <Button onClick={onClose}>{t('updates.window.later')}</Button>
    )

  return (
    <>
      <Dialog
        open={open && !all}
        onClose={onClose}
        title={shown ? t('updates.window.title', { version: shown.display }) : t('updates.window.titleNone')}
        icon="circleArrowUp"
        size="lg"
        footer={footer}
      >
        <div className="space-y-5" data-testid="update-window" data-view={view}>
          <div className="grid gap-3 sm:grid-cols-2">
            <Version label={t('updates.window.installed')} version={data.currentVersion} channel={data.currentChannel} />
            {shown && (
              <Version
                label={t('updates.window.new')}
                version={shown.display}
                channel={offer?.channel ?? null}
                extra={[size, offer?.publishedAt ? t('updates.publishedAt', { date: dates.date(offer.publishedAt) }) : ''].filter(Boolean).join(' · ')}
              />
            )}
          </div>

          {/* The state of the download keeps its room whichever state it is in. */}
          <div className="min-h-14 space-y-2" data-testid="update-window-state">
            <p className="text-sm font-semibold text-ink">{t(`updates.window.state.${view}`, { defaultValue: '' })}</p>
            <div className="flex items-center gap-3">
              <div
                role={progress === null ? undefined : 'progressbar'}
                aria-label={t('updates.slot.progressLabel')}
                aria-valuemin={progress === null ? undefined : 0}
                aria-valuemax={progress === null ? undefined : 100}
                aria-valuenow={progress ?? undefined}
                aria-hidden={progress === null ? true : undefined}
                className="h-2 flex-1 overflow-hidden rounded-xs bg-sunken"
              >
                <div className="h-full bg-confirm transition-[width] duration-300" style={{ width: `${progress ?? (view === 'ready' || view === 'onExit' ? 100 : 0)}%` }} />
              </div>
              <span className="w-12 shrink-0 text-right font-mono text-sm text-ink-muted">{progress === null ? '' : `${progress} %`}</span>
            </div>
          </div>

          {install.error && <ErrorNotice error={installError(install)} title={t('updates.progress.failedNotice')} />}
          {install.backupFile && view === 'downloadFailed' && <p className="text-sm text-ink-muted">{t('updates.progress.untouchedWithBackup', { file: install.backupFile })}</p>}

          {!data.canInstall && (
            <div className="space-y-3">
              {data.host === 'server' ? (
                <DockerUpdateSteps dockerImage={data.dockerImage} dockerTag={data.dockerTag} />
              ) : (
                <>
                  <p className="text-sm text-ink-muted">{t('updates.instructionsDesktopManual')}</p>
                  {releases && (
                    <a href={releases} target="_blank" rel="noopener noreferrer" className="text-sm font-semibold">
                      {t('updates.openReleases')}
                    </a>
                  )}
                </>
              )}
            </div>
          )}

          <section aria-label={t('updates.window.whatsNew')} className="space-y-3 border-t border-line pt-4">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <h3 className="text-sm font-semibold text-ink">{t('updates.window.whatsNew')}</h3>
              {entries.length > 0 && (
                <Button small variant="ghost" icon="history" onClick={() => setAll(true)} data-testid="update-window-all">
                  {t('whatsNew.showAll')}
                </Button>
              )}
            </div>
            {changes.isPending && open && Boolean(shown) && <Loading />}
            {(notAvailable || (changes.isSuccess && !own)) && <Notice tone="info">{t('updates.window.noNotes')}</Notice>}
            {changes.isError && !notAvailable && <ErrorNotice error={changes.error} title={t('whatsNew.loadFailed')} />}
            {own && (
              <div data-testid="update-window-entry">
                <ChangesView summary={own.summary} lines={own.lines} />
              </div>
            )}
            {notesLink && (
              <a href={notesLink} target="_blank" rel="noopener noreferrer" className="inline-block text-sm font-semibold">
                {t('updates.viewOnGitHub')}
              </a>
            )}
          </section>
        </div>
      </Dialog>
      <EntriesDialog open={open && all} onClose={() => setAll(false)} entries={entries} />
    </>
  )
}
