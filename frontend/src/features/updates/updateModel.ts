import type { UpdateInstall, UpdateReleaseDto, UpdateStatusDto } from '../../api/types'
import { ApiError } from '../../api/client'
import { isDevBuild, isUpdateOffered } from '../../hooks/useUpdates'

/**
 * Where the update stands, as the info icon, the update slot and the update window tell it - one list for all three, so they never disagree.
 * nothing known yet; up to date; update available; downloading (in the background); ready (waits for the restart); booked for the close;
 * restarting (backup, close); the download failed; the last check a person started failed; a development build (never updates).
 */
export type UpdateView = 'unknown' | 'upToDate' | 'available' | 'downloading' | 'ready' | 'onExit' | 'restarting' | 'downloadFailed' | 'checkFailed' | 'devBuild'

export function updateView(data: UpdateStatusDto | undefined): UpdateView {
  if (!data) return 'unknown'
  if (isDevBuild(data)) return 'devBuild'
  switch (data.install.state) {
    case 'downloading':
      return 'downloading'
    case 'ready':
      return 'ready'
    case 'onExit':
      return 'onExit'
    case 'backingUp':
    case 'restarting':
      return 'restarting'
    case 'failed':
      return 'downloadFailed'
    default:
      break
  }
  if (isUpdateOffered(data)) return 'available'
  if (data.checkFailedManually) return 'checkFailed'
  return data.checkedAt && data.state !== 'unknownVersion' ? 'upToDate' : 'unknown'
}

/**
 * The version the update window and the slot name: the one the program has fetched or is fetching (`install.targetTag`) as soon as an
 * install is under way, otherwise the one on offer. A newer release can appear while an older package is already prepared; "Jetzt neu
 * starten" installs the prepared one, so that is the one to name. `offer` is the release the size, date, channel and notes belong to:
 * null when the prepared version is not the one on offer any more (those facts are then not known and are left out, not guessed).
 */
export interface ShownUpdate {
  tag: string
  display: string
  offer: UpdateReleaseDto | null
}

export function shownUpdate(data: UpdateStatusDto): ShownUpdate | null {
  const available = data.available ?? null
  const { state, targetTag, targetDisplay } = data.install
  if (state !== 'idle' && targetTag && targetTag !== available?.tag) return { tag: targetTag, display: targetDisplay ?? targetTag, offer: null }
  if (state !== 'idle' && targetTag && available) return { tag: targetTag, display: targetDisplay ?? available.display, offer: available }
  return available ? { tag: available.tag, display: available.display, offer: available } : null
}

/** The small mark at the top right of the info icon; never the whole message, that is the tooltip and the aria-label. */
export type UpdateMark = 'none' | 'dot' | 'progress' | 'ready' | 'onExit' | 'warning'

export function markOf(view: UpdateView): UpdateMark {
  switch (view) {
    case 'available':
      return 'dot'
    case 'downloading':
      return 'progress'
    case 'ready':
    case 'restarting':
      return 'ready'
    case 'onExit':
      return 'onExit'
    case 'downloadFailed':
    case 'checkFailed':
      return 'warning'
    default:
      return 'none'
  }
}

/** The failed run as an error the notice can show in full: the translated reason by its code, the complete technical text behind it. */
export function installError(install: UpdateInstall): ApiError {
  return new ApiError(0, { code: install.errorCode ?? undefined, detail: install.errorDetails ?? install.error ?? undefined })
}

/** Bytes as the size of a download ("112 MB"), by the language's number format. */
export function formatSize(bytes: number | null | undefined, language: string): string {
  if (!bytes || bytes <= 0) return ''
  const mb = bytes / (1024 * 1024)
  const digits = mb >= 100 ? 0 : 1
  return `${new Intl.NumberFormat(language, { maximumFractionDigits: digits, minimumFractionDigits: digits }).format(mb)} MB`
}
