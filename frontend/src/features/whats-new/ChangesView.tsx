import { useTranslation } from 'react-i18next'
import type { ChangelogLine } from '../../api/types'
import { ChangeBadge } from './ChangeBadge'
import { renderInlineMarkdown } from './inlineMarkdown'

interface Group {
  key: string
  /** Heading of the group; null for lines of an older entry that has no areas. */
  title: string | null
  general: boolean
  lines: ChangelogLine[]
}

/** Groups the lines by product area in the order of the file (the file keeps the product's fixed order); the general maintenance lines go last. */
function groupByArea(lines: ChangelogLine[]): Group[] {
  const groups: Group[] = []
  for (const line of lines) {
    const general = line.maintenance
    const key = general ? '\u0000general' : (line.area ?? '\u0000none')
    let group = groups.find((g) => g.key === key)
    if (!group) {
      group = { key, title: general ? null : line.area, general, lines: [] }
      groups.push(group)
    }
    group.lines.push(line)
  }
  return [...groups.filter((g) => !g.general), ...groups.filter((g) => g.general)]
}

function GroupList({ groups, generalLabel }: { groups: Group[]; generalLabel: string }) {
  return (
    <>
      {groups.map((group) => {
        const title = group.general ? generalLabel : group.title
        return (
          <section key={group.key} aria-label={title ?? undefined} data-testid="changes-area" data-general={group.general ? 'true' : undefined}>
            {title && <h3 className="mb-2 text-sm font-semibold text-ink">{title}</h3>}
            <ul className="space-y-2 text-sm leading-relaxed text-ink">
              {group.lines.map((line, index) => (
                <li key={index} className="flex items-start gap-2.5" data-audience={line.audience}>
                  <span className="mt-0.5">
                    <ChangeBadge category={line.category} />
                  </span>
                  <span className="min-w-0 flex-1 break-words">{renderInlineMarkdown(line.text)}</span>
                </li>
              ))}
            </ul>
          </section>
        )
      })}
    </>
  )
}

/**
 * The lines of a changelog entry, grouped as in the file: one block per product area in the product's order, the general
 * maintenance lines last; every line with its category badge. The lines for administrators (the server only sends them to an
 * administrator) follow in their own block. The optional intro paragraph comes first.
 */
export function ChangesView({ summary, lines }: { summary?: string | null; lines: ChangelogLine[] }) {
  const { t } = useTranslation()
  const user = groupByArea(lines.filter((l) => l.audience !== 'admin'))
  const admin = groupByArea(lines.filter((l) => l.audience === 'admin'))
  if (!summary && lines.length === 0) return <p className="text-sm text-ink-muted">{t('whatsNew.empty')}</p>
  return (
    <div className="space-y-5" data-testid="changes-view">
      {summary && <p className="text-[0.9375rem] leading-relaxed text-ink">{renderInlineMarkdown(summary)}</p>}
      <GroupList groups={user} generalLabel={t('whatsNew.general')} />
      {admin.length > 0 && (
        <section aria-label={t('whatsNew.forAdmins')} className="space-y-5 border-t border-line pt-4" data-testid="changes-admin">
          <h3 className="flex items-center gap-2 text-sm font-semibold text-ink">
            <span aria-hidden="true">🛠️</span>
            {t('whatsNew.forAdmins')}
          </h3>
          <GroupList groups={admin} generalLabel={t('whatsNew.general')} />
        </section>
      )}
    </div>
  )
}
