import { useTranslation } from 'react-i18next'
import type { ApplicationListItem } from '../../api/types'
import { CORNER_HOST_INTERACTIVE, CornerAction } from '../../components/ui/CornerAction'
import { Icon } from '../../components/ui/Icon'
import { useDateFormat } from '../../hooks/useDateFormat'
import { BOARD_COLUMNS, columnOf, StatusBadge } from './status'
import type { BoardColumn } from './status'

interface KanbanBoardProps {
  applications: readonly ApplicationListItem[]
  onSelect: (id: string) => void
  onPreview: (application: ApplicationListItem) => void
  onDownload: (application: ApplicationListItem) => void
  /** Without it the cards have no delete action (and no notch). */
  onDelete?: ((application: ApplicationListItem) => void) | undefined
}

/**
 * The board: one column per stage. The last column is called "closed" and holds both rejections and withdrawals; every card
 * in it carries its own status badge, so the two can never be mistaken for each other.
 */
export function KanbanBoard({ applications, onSelect, onPreview, onDownload, onDelete }: KanbanBoardProps) {
  const { t } = useTranslation()
  const grouped = Object.fromEntries(BOARD_COLUMNS.map((column) => [column, [] as ApplicationListItem[]])) as Record<BoardColumn, ApplicationListItem[]>
  for (const application of applications) grouped[columnOf(application.status)].push(application)

  // The column count follows the width of the board itself (container query, not the window: the sidebar takes a varying share),
  // always in steps that fill complete rows: 6 in one row, 3 x 2, 2 x 3, 1 x 6. A column is never narrower than 15rem (the longest
  // heading, "EINGANGSBESTÄTIGUNG", needs about 12rem next to its count badge), so nothing overlaps and nothing is cut.
  // Thresholds: n columns of 15rem plus (n - 1) gaps of 1rem = 31rem, 47rem, 95rem.
  return (
    <div className="@container">
      <div className="grid grid-cols-1 gap-4 pb-4 @min-[31rem]:grid-cols-2 @min-[47rem]:grid-cols-3 @min-[95rem]:grid-cols-6">
        {BOARD_COLUMNS.map((column) => (
          <section
            key={column}
            aria-label={t(`applications.columns.${column}`)}
            className="flex max-h-[min(750px,70vh)] min-h-48 min-w-0 flex-col rounded-md border border-line bg-surface-2"
          >
            <header className="border-b border-line px-3 py-2.5">
              <div className="flex items-start justify-between gap-2">
                <h2 className="min-w-0 text-xs font-semibold tracking-wider break-words text-ink uppercase">{t(`applications.columns.${column}`)}</h2>
                <span className="badge badge-neutral shrink-0" aria-label={t('applications.columnCount', { count: grouped[column].length })}>
                  {grouped[column].length}
                </span>
              </div>
              {column === 'closed' && <p className="mt-1 text-xs text-ink-muted">{t('applications.columns.closedHint')}</p>}
            </header>

            <ul className="flex flex-1 flex-col gap-2 overflow-y-auto p-2">
              {grouped[column].map((application) => (
                <KanbanCard key={application.id} application={application} showStatus={column === 'closed'} onSelect={onSelect} onPreview={onPreview} onDownload={onDownload} onDelete={onDelete} />
              ))}
            </ul>
          </section>
        ))}
      </div>
    </div>
  )
}

interface KanbanCardProps extends Omit<KanbanBoardProps, 'applications'> {
  application: ApplicationListItem
  showStatus: boolean
}

/**
 * One card. The title is a real button that opens the details; its hit area is stretched over the whole card, so mouse and
 * keyboard reach the same action. The two small actions appear on hover and whenever the card has the focus. Deleting is the red
 * trash can in the notch of the card's top-right corner (a smaller one than on the big cards, the target stays 48 px).
 */
function KanbanCard({ application, showStatus, onSelect, onPreview, onDownload, onDelete }: KanbanCardProps) {
  const { t } = useTranslation()
  const dates = useDateFormat()
  return (
    <li
      className={`${onDelete ? CORNER_HOST_INTERACTIVE : 'corner-host corner-host-interactive'} group p-3 [--corner-gap:0.25rem] [--corner-radius:var(--radius-sm)] [--corner-size:2.5rem]`}
    >
      {onDelete && (
        <CornerAction
          kind="delete"
          label={t('applications.deleteNamed', { company: application.company, jobTitle: application.jobTitle })}
          onClick={() => onDelete(application)}
        />
      )}
      <div className={`flex items-start justify-between gap-1 ${onDelete ? 'corner-clear min-h-[calc(var(--corner-notch)_-_0.625rem)]' : ''}`}>
        <h3 className="min-w-0 text-sm font-semibold break-words text-ink">
          <button type="button" onClick={() => onSelect(application.id)} className="text-left after:absolute after:inset-0 after:content-['']">
            {application.jobTitle}
          </button>
        </h3>
        {application.isFollowUpDue && (
          <span className="badge badge-warning shrink-0" title={t('applications.stats.followUpsDue')}>
            <Icon name="clock" size={12} />
            <span className="sr-only">{t('applications.stats.followUpsDue')}</span>
          </span>
        )}
      </div>

      <p className="mt-0.5 text-xs font-medium break-words text-ink-muted">{application.company}</p>

      {application.location && (
        <p className="mt-1 flex items-start gap-1 text-xs text-ink-muted">
          <Icon name="world" size={12} className="mt-0.5 shrink-0" />
          <span className="min-w-0 break-words">{application.location}</span>
        </p>
      )}

      {showStatus && (
        <div className="mt-2">
          <StatusBadge status={application.status} />
        </div>
      )}

      <div className="mt-3 flex items-center justify-between border-t border-line pt-2 text-xs text-ink-muted">
        <span>{application.appliedAt ? dates.date(application.appliedAt) : t('applications.notSentYet')}</span>
        <div className="relative z-10 flex items-center gap-1 opacity-0 transition-opacity group-focus-within:opacity-100 group-hover:opacity-100">
          <button type="button" onClick={() => onPreview(application)} title={t('applications.dossier.preview')} className="rounded-xs p-1 hover:bg-surface-2 hover:text-ink">
            <Icon name="fileText" size={14} />
            <span className="sr-only">{t('applications.dossier.preview')}</span>
          </button>
          <button type="button" onClick={() => onDownload(application)} title={t('applications.dossier.download')} className="rounded-xs p-1 hover:bg-surface-2 hover:text-ink">
            <Icon name="download" size={14} />
            <span className="sr-only">{t('applications.dossier.download')}</span>
          </button>
        </div>
      </div>
    </li>
  )
}
