import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { useSidebarRail } from '../../components/layout/SidebarNav'
import { Icon } from '../../components/ui/Icon'
import { branding } from '../../branding'
import { useVersion } from '../../hooks/useVersion'
import { useCanManageUpdates, useUpdateStatus } from '../../hooks/useUpdates'
import { markOf, updateView } from './updateModel'
import type { UpdateMark } from './updateModel'

const INDICATOR = 'var(--indicator)'
const SURFACE = 'var(--surface)'
const WARNING = 'var(--warning-soft-ink)'

/**
 * The small mark at the top right of the info icon. It never changes the size of the icon. Every mark has at least 3:1 against the
 * sidebar (primary colour in both themes, the warning ink for the triangle) and is never the only carrier of the state: the tooltip and
 * the aria-label of the link say it in words.
 */
function Mark({ mark, progress }: { mark: UpdateMark; progress: number }) {
  if (mark === 'none') return null
  const corner = 'pointer-events-none absolute -top-1.5 -right-1.5'
  return (
    <>
      {mark === 'progress' && <ProgressRing progress={progress} />}
      {(mark === 'dot' || mark === 'progress') && (
        <svg className={corner} width="12" height="12" viewBox="0 0 12 12" aria-hidden="true" data-testid="update-mark" data-mark={mark}>
          <circle cx="6" cy="6" r="4.5" fill={INDICATOR} stroke={SURFACE} strokeWidth="1.5" />
        </svg>
      )}
      {mark === 'ready' && (
        <svg className={corner} width="14" height="14" viewBox="0 0 14 14" aria-hidden="true" data-testid="update-mark" data-mark={mark}>
          <circle cx="7" cy="7" r="6" fill={INDICATOR} stroke={SURFACE} strokeWidth="1.5" />
          <path d="M4.2 7.2 6.2 9.2 9.9 5.2" fill="none" stroke={SURFACE} strokeWidth="1.6" strokeLinecap="square" />
        </svg>
      )}
      {mark === 'onExit' && (
        <svg className={corner} width="14" height="14" viewBox="0 0 14 14" aria-hidden="true" data-testid="update-mark" data-mark={mark}>
          <circle cx="7" cy="7" r="5" fill={SURFACE} stroke={INDICATOR} strokeWidth="2" />
        </svg>
      )}
      {mark === 'warning' && (
        <svg className={corner} width="15" height="15" viewBox="0 0 15 15" aria-hidden="true" data-testid="update-mark" data-mark={mark}>
          <path d="M7.5 1.2 14 13H1z" fill={WARNING} stroke={SURFACE} strokeWidth="1.2" strokeLinejoin="round" />
          <path d="M7.5 5.6v3.4" stroke={SURFACE} strokeWidth="1.5" />
          <circle cx="7.5" cy="10.9" r="0.9" fill={SURFACE} />
        </svg>
      )}
    </>
  )
}

/** A thin ring around the icon that fills with the progress of the download. */
function ProgressRing({ progress }: { progress: number }) {
  const radius = 13
  const circumference = 2 * Math.PI * radius
  return (
    <svg className="pointer-events-none absolute -inset-[5px]" width="30" height="30" viewBox="0 0 30 30" aria-hidden="true" data-testid="update-ring">
      <circle cx="15" cy="15" r={radius} fill="none" stroke="var(--line)" strokeWidth="2" />
      <circle
        cx="15"
        cy="15"
        r={radius}
        fill="none"
        stroke={INDICATOR}
        strokeWidth="2"
        strokeDasharray={circumference}
        strokeDashoffset={circumference * (1 - Math.min(100, Math.max(0, progress)) / 100)}
        transform="rotate(-90 15 15)"
      />
    </svg>
  )
}

/**
 * The info icon "i" at the foot of the sidebar: it opens the About page, and for administrators it shows where the update stands with
 * a small mark (a dot for "available", a ring that fills while it downloads, a check when it is ready, a hollow ring when it installs
 * at closing, a warning triangle after a failed manual check or download). Everybody else sees the plain icon. No extra update button.
 */
export function UpdateInfoLink({ className = '' }: { className?: string }) {
  const { t } = useTranslation()
  const version = useVersion()
  const canManage = useCanManageUpdates()
  const status = useUpdateStatus(canManage)
  const { tip } = useSidebarRail()

  const about = t('about.title', { product: branding.name })
  const plain = version.data ? `${about} · ${version.data.version || version.data.short}` : about
  const view = canManage ? updateView(status.data) : 'unknown'
  const mark = canManage ? markOf(view) : 'none'
  const progress = status.data?.install.progress ?? 0

  // "Info · Update verfügbar": the state in words, for the tooltip and the screen reader
  const stateText = mark === 'none' ? null : t(`updates.mark.${view}`, { progress })
  const label = stateText ? t('shell.infoState', { state: stateText }) : t('shell.versionLink', { product: branding.name })
  const tooltip = stateText ? t('shell.infoState', { state: stateText }) : plain

  return (
    <Link to="/about" className={`tree-icon-btn ${className}`} aria-label={label} data-testid="open-about" data-update-mark={mark} {...tip(tooltip, true)}>
      <span className="relative inline-flex h-5 w-5">
        <Icon name="infoCircle" size={20} />
        <Mark mark={mark} progress={progress} />
      </span>
    </Link>
  )
}
