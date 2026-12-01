import { useMutation, useQueryClient } from '@tanstack/react-query'
import type { TFunction } from 'i18next'
import { useMemo } from 'react'
import { useTranslation } from 'react-i18next'
import { ApiError } from '../../api/client'
import { updatesApi } from '../../api/endpoints'
import type { UpdateStatusDto } from '../../api/types'
import { describeError } from '../../api/errors'
import { Button } from '../../components/ui/Button'
import type { ButtonProps } from '../../components/ui/Button'
import { useErrorDialog } from '../../components/ui/ErrorDialog'
import { Icon } from '../../components/ui/Icon'
import type { IconName } from '../../components/ui/Icon'
import { useTip } from '../../components/ui/useTip'
import { useDateFormat } from '../../hooks/useDateFormat'
import { UPDATE_STATUS_KEY } from '../../hooks/useUpdates'
import { formatSize, installError, shownUpdate, updateView } from './updateModel'
import type { UpdateView } from './updateModel'

/** What the slot shows besides the views of the status: a check that is running right now. */
type SlotView = UpdateView | 'checking'

const ICON: Record<SlotView, IconName> = {
  unknown: 'infoCircle',
  checking: 'loader',
  upToDate: 'circleCheck',
  available: 'circleArrowUp',
  downloading: 'download',
  ready: 'circleCheck',
  onExit: 'clock',
  restarting: 'loader',
  downloadFailed: 'alertTriangle',
  checkFailed: 'alertTriangle',
  devBuild: 'infoCircle',
}

/** The tile of the status icon: the primary tint, green for "good", amber for a failure. */
const TONE: Record<SlotView, string> = {
  unknown: 'bg-select text-select-ink',
  checking: 'bg-select text-select-ink',
  upToDate: 'bg-success-soft text-success-soft-ink',
  available: 'bg-select text-select-ink',
  downloading: 'bg-select text-select-ink',
  ready: 'bg-success-soft text-success-soft-ink',
  onExit: 'bg-select text-select-ink',
  restarting: 'bg-select text-select-ink',
  downloadFailed: 'bg-warning-soft text-warning-soft-ink',
  checkFailed: 'bg-warning-soft text-warning-soft-ink',
  devBuild: 'bg-sunken text-ink-muted',
}

/** How many of the longest install errors are reserved: the line count follows the length of a text closely, three cover the ties. */
const RESERVED_ERRORS = 3

/**
 * Every longest text the detail line can hold besides the update itself: an install error (the translated text of a code of the
 * update, as the slot shows it) in each of the sentences it can stand in - the failed download, the prepared update whose backup
 * failed, behind the "last checked" line or the offer - always with the "Details" link that follows it. The slot reserves their room.
 */
function reservedDetails(t: TFunction, sampleTime: string): string[] {
  const codes = t('errors.codes.updates', { returnObjects: true, defaultValue: {} }) as unknown
  if (typeof codes !== 'object' || codes === null) return []
  // The fixed-channel text belongs to the channel switch and never to an install error.
  const errors = Object.entries(codes)
    .filter(([code, text]) => code !== 'channel_fixed' && typeof text === 'string')
    .map(([, text]) => text as string)
    .sort((a, b) => b.length - a.length)
    .slice(0, RESERVED_ERRORS)
  const details = t('updates.slot.details')
  return errors.flatMap((error) =>
    [
      t('updates.slot.downloadFailed.detail', { error }),
      t('updates.slot.ready.detailFailed', { error }),
      `${t('updates.slot.upToDate.detail', { time: sampleTime })} ${error}`,
      `${t('updates.slot.available.detailAuto')} ${error}`,
      `${t('updates.slot.available.detailManual')} ${error}`,
    ].map((text) => `${text} ${details}`),
  )
}

interface Action {
  label: string
  icon?: IconName
  onClick: () => void
  busy?: boolean
  variant?: ButtonProps['variant']
}

interface UpdateSlotProps {
  data: UpdateStatusDto
  /** "Fortschritt anzeigen", "Details": opens the update window. */
  onOpenWindow: () => void
  restart: () => Promise<boolean>
  installOnExit: (enabled: boolean) => Promise<boolean>
  retryDownload: () => Promise<boolean>
  busy: { restarting: boolean; scheduling: boolean; retrying: boolean }
}

/**
 * The update slot at the top of the About page: one card at a fixed place with the same height in every state. Top row: status icon,
 * status line and, at the right, the main action of the state. Below it the detail text (last check, size, what happens next, or
 * the short error). Bottom row: the progress bar and, always at the same spot, "Nach Updates suchen". Only one button is filled: that
 * one while nothing is known or a check runs, otherwise the main action.
 */
export function UpdateSlot({ data, onOpenWindow, restart, installOnExit, retryDownload, busy }: UpdateSlotProps) {
  const { t, i18n } = useTranslation()
  const dates = useDateFormat()
  const showError = useErrorDialog()
  const queryClient = useQueryClient()
  const { tip, node: tipNode } = useTip()

  const check = useMutation({
    mutationFn: updatesApi.check,
    onSuccess: (fresh) => queryClient.setQueryData<UpdateStatusDto>(UPDATE_STATUS_KEY, fresh),
    onError: (error) => showError(error, t('updates.checkFailed')),
  })

  const view: SlotView = check.isPending ? 'checking' : updateView(data)
  const install = data.install
  const shown = shownUpdate(data)
  const version = shown?.display ?? ''
  // The size belongs to the release on offer; a prepared package of an older version has no size to name.
  const size = formatSize(shown?.offer?.downloadSize, i18n.language)
  const checkedAt = data.checkedAt ? dates.dateTime(data.checkedAt) : null
  const failure = install.error ? describeError(t, installError(install)).message : null
  const canInstall = data.canInstall

  let title: string
  let detail = ''
  let action: Action | null = null
  switch (view) {
    case 'checking':
      title = t('updates.slot.checking.title')
      break
    case 'upToDate':
      title = t('updates.slot.upToDate.title')
      detail = checkedAt ? t('updates.slot.upToDate.detail', { time: checkedAt }) : ''
      break
    case 'available':
      title = t('updates.slot.available.title', { version: data.available?.display ?? '' })
      detail = canInstall ? t('updates.slot.available.detailAuto') : t('updates.slot.available.detailManual')
      action = { label: t('updates.slot.details'), icon: 'infoCircle', onClick: onOpenWindow }
      break
    case 'downloading':
      title = t('updates.slot.downloading.title', { progress: install.progress ?? 0 })
      detail = t('updates.slot.downloading.detail', { what: [version, size].filter(Boolean).join(' · ') })
      action = { label: t('updates.slot.showProgress'), icon: 'download', onClick: onOpenWindow }
      break
    case 'ready':
      title = t('updates.slot.ready.title', { version })
      detail = failure ? t('updates.slot.ready.detailFailed', { error: failure }) : t('updates.slot.ready.detail')
      action = { label: t('updates.slot.restart'), icon: 'refresh', busy: busy.restarting, onClick: () => void restart() }
      break
    case 'onExit':
      title = t('updates.slot.onExit.title', { version })
      detail = t('updates.slot.onExit.detail')
      action = { label: t('updates.slot.cancelBooking'), busy: busy.scheduling, onClick: () => void installOnExit(false) }
      break
    case 'restarting':
      title = t('updates.slot.restarting.title')
      detail = t('updates.slot.restarting.detail')
      break
    case 'downloadFailed':
      title = t('updates.slot.downloadFailed.title')
      detail = t('updates.slot.downloadFailed.detail', { error: failure ?? '' })
      action = { label: t('updates.slot.retry'), icon: 'refresh', busy: busy.retrying, onClick: () => void retryDownload() }
      break
    case 'checkFailed':
      title = t('updates.slot.checkFailed.title')
      detail = t('updates.slot.checkFailed.detail')
      action = {
        label: t('updates.slot.details'),
        icon: 'infoCircle',
        onClick: () => showError(new ApiError(0, { detail: data.error ?? undefined }), t('updates.checkFailed')),
      }
      break
    case 'devBuild':
      title = t('updates.slot.devBuild.title')
      detail = t('updates.state.devBuild')
      break
    default:
      title = t('updates.slot.unknown.title')
      detail = t('updates.slot.unknown.detail')
  }

  // An install error (a failed backup before the update, a booked installation that was dropped ...) is always reachable in full:
  // where the update window shows it (ready, booked) the link opens that window, which also offers "Beim Beenden installieren";
  // everywhere else (downloadFailed has its own link) it opens the complete, copyable error.
  const inWindow = view === 'ready' || view === 'onExit'
  const errorLink = Boolean(install.error) && view !== 'downloadFailed' && view !== 'checking'
  if (failure && !inWindow && view !== 'downloadFailed' && view !== 'checking') detail = [detail, failure].filter(Boolean).join(' ')

  // Only one button is filled: the check while nothing is known or a check runs, otherwise the main action.
  const checkFilled = view === 'unknown' || view === 'checking'
  const running = view === 'downloading' || view === 'restarting'
  const progress = view === 'downloading' ? (install.progress ?? 0) : null

  // The room of the longest error text the detail line can show (see reservedDetails)
  const reserved = useMemo(() => reservedDetails(t, dates.dateTime(new Date().toISOString())), [t, dates])

  return (
    <section className="card flex min-h-[13.5rem] flex-col gap-3 p-5" aria-label={t('updates.slot.label')} data-testid="update-slot" data-view={view}>
      <div className="flex min-h-12 flex-wrap items-center gap-x-4 gap-y-2">
        <span className={`flex h-10 w-10 shrink-0 items-center justify-center rounded-sm ${TONE[view]}`} aria-hidden="true">
          <Icon name={ICON[view]} size={22} className={view === 'checking' || view === 'restarting' ? 'animate-spin' : ''} />
        </span>
        <h2 className="min-w-0 flex-1 text-base font-semibold break-words text-ink" data-testid="update-slot-title">
          {title}
        </h2>
        {action && (
          <Button variant={action.variant ?? 'confirm'} icon={action.icon} busy={action.busy} onClick={action.onClick} data-testid="update-slot-action">
            {action.label}
          </Button>
        )}
      </div>

      {/*
        At least three lines are kept free, and the room of the longest message the slot can show next to the update (an install error
        with its sentence and the "Details" link) is reserved by invisible copies drawn from a data attribute, so no message that
        appears, changes or goes away moves anything below it. The copies are no text of the page.
      */}
      <p className="grid min-h-[4.5rem] text-sm leading-relaxed break-words text-ink-muted" data-testid="update-slot-detail">
        <span className="col-start-1 row-start-1">
          {detail}
          {view === 'downloadFailed' && (
            <>
              {' '}
              <button type="button" className="font-semibold underline" onClick={() => showError(installError(install), t('updates.progress.failedNotice'))} data-testid="update-slot-error-details">
                {t('updates.slot.details')}
              </button>
            </>
          )}
          {errorLink && (
            <>
              {' '}
              <button
                type="button"
                className="font-semibold underline"
                onClick={() => (inWindow ? onOpenWindow() : showError(installError(install), t('updates.progress.failedNotice')))}
                data-testid="update-slot-error-details"
              >
                {t('updates.slot.details')}
              </button>
            </>
          )}
        </span>
        {reserved.map((text, index) => (
          <span key={index} aria-hidden="true" data-reserved={text} className="pointer-events-none invisible col-start-1 row-start-1 select-none after:content-[attr(data-reserved)]" />
        ))}
      </p>

      <div className="mt-auto flex items-center gap-4">
        <div className="flex min-w-0 flex-1 items-center gap-3" aria-hidden={progress === null ? true : undefined}>
          <div
            role={progress === null ? undefined : 'progressbar'}
            aria-label={t('updates.slot.progressLabel')}
            aria-valuemin={progress === null ? undefined : 0}
            aria-valuemax={progress === null ? undefined : 100}
            aria-valuenow={progress ?? undefined}
            className="h-2 flex-1 overflow-hidden rounded-xs bg-sunken"
          >
            <div className="h-full bg-confirm transition-[width] duration-300" style={{ width: `${progress ?? 0}%` }} />
          </div>
          <span className="w-12 shrink-0 text-right font-mono text-sm text-ink-muted">{progress === null ? '' : `${progress} %`}</span>
        </div>
        <span {...(running ? tip(t('updates.slot.checkDisabled')) : {})} className="shrink-0">
          <Button
            variant={checkFilled ? 'confirm' : 'secondary'}
            icon="refresh"
            busy={check.isPending}
            disabled={running}
            onClick={() => check.mutate()}
            data-testid="update-slot-check"
          >
            {t('updates.checkNow')}
          </Button>
        </span>
      </div>
      {tipNode}
    </section>
  )
}
