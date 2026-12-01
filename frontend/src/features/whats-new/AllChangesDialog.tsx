import type { ReactNode } from 'react'
import { useQuery } from '@tanstack/react-query'
import { useTranslation } from 'react-i18next'
import { ApiError } from '../../api/client'
import { whatsNewApi } from '../../api/endpoints'
import type { ChangelogEntry, LanguageCode } from '../../api/types'
import { Button } from '../../components/ui/Button'
import { Dialog } from '../../components/ui/Dialog'
import { ErrorNotice, Notice } from '../../components/ui/Notice'
import { Loading } from '../../components/ui/Page'
import { useDateFormat } from '../../hooks/useDateFormat'
import { ChangesView } from './ChangesView'

/** Every entry under its version and date, newest first, its lines grouped by area with the category badges. */
export function EntryList({ entries }: { entries: ChangelogEntry[] }) {
  const { t } = useTranslation()
  const dates = useDateFormat()
  if (entries.length === 0) return <p className="text-sm text-ink-muted">{t('whatsNew.empty')}</p>
  return (
    <div className="space-y-8" data-testid="all-changes-entries">
      {entries.map((entry, index) => (
        <article key={`${entry.version}-${index}`} aria-label={entry.version} className="space-y-3" data-testid="all-changes-entry">
          <header className="flex flex-wrap items-baseline gap-x-3 gap-y-1 border-b border-line pb-2">
            <h3 className="font-mono text-base font-semibold text-ink">{entry.version}</h3>
            {entry.date && <span className="text-sm text-ink-muted">{dates.stored(entry.date)}</span>}
          </header>
          <ChangesView summary={entry.summary} lines={entry.lines} />
        </article>
      ))}
    </div>
  )
}

interface ShellProps {
  open: boolean
  onClose: () => void
  children: ReactNode
}

function Shell({ open, onClose, children }: ShellProps) {
  const { t } = useTranslation()
  return (
    <Dialog
      open={open}
      onClose={onClose}
      title={t('whatsNew.allTitle')}
      icon="history"
      size="lg"
      footer={
        <Button variant="confirm" onClick={onClose}>
          {t('whatsNew.close')}
        </Button>
      }
    >
      {children}
    </Dialog>
  )
}

/**
 * "Alle Änderungen anzeigen" in the app: the complete changelog of the program's channel from the file that ships with it (so it
 * works offline), every entry under its version and date. A product without a website of its own shows it here.
 */
export function AllChangesDialog({ open, onClose }: { open: boolean; onClose: () => void }) {
  const { t, i18n } = useTranslation()
  const language: LanguageCode = i18n.language.startsWith('en') ? 'en' : 'de'
  const history = useQuery({
    queryKey: ['whats-new', 'history', language],
    queryFn: () => whatsNewApi.history(language),
    enabled: open,
    retry: false,
    staleTime: 1000 * 60 * 10,
  })
  const notAvailable = history.error instanceof ApiError && history.error.code === 'whats_new.not_available'
  return (
    <Shell open={open} onClose={onClose}>
      {history.isPending && <Loading />}
      {notAvailable && <Notice tone="info">{t('whatsNew.allNotAvailable')}</Notice>}
      {history.isError && !notAvailable && <ErrorNotice error={history.error} title={t('whatsNew.loadFailed')} />}
      {history.data && <EntryList entries={history.data.entries} />}
    </Shell>
  )
}

/** The same dialog for entries the caller already has: the update window reads them from the release text of the new version. */
export function EntriesDialog({ open, onClose, entries }: { open: boolean; onClose: () => void; entries: ChangelogEntry[] }) {
  return (
    <Shell open={open} onClose={onClose}>
      <EntryList entries={entries} />
    </Shell>
  )
}
