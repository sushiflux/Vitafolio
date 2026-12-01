import { useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { ApiError } from '../../api/client'
import { whatsNewApi } from '../../api/endpoints'
import type { LanguageCode } from '../../api/types'
import { Dialog } from '../../components/ui/Dialog'
import { ErrorNotice, Notice } from '../../components/ui/Notice'
import { Loading } from '../../components/ui/Page'
import { AllChangesDialog } from './AllChangesDialog'
import { WhatsNewBody, WhatsNewFooter } from './WhatsNewDialog'

/**
 * The notes of the running version for reading later (About page, update settings). Whether they were seen before does not
 * matter. A version without notes says so calmly - that is no failure - and still offers the complete changelog.
 */
export function WhatsNewViewer({ open, onClose }: { open: boolean; onClose: () => void }) {
  const { t, i18n } = useTranslation()
  const language: LanguageCode = i18n.language.startsWith('en') ? 'en' : 'de'
  const [all, setAll] = useState(false)
  const notes = useQuery({
    queryKey: ['whats-new', 'current', language],
    queryFn: () => whatsNewApi.current(language),
    enabled: open,
    retry: false,
    staleTime: 1000 * 60 * 10,
  })

  const notAvailable = notes.error instanceof ApiError && notes.error.code === 'whats_new.not_available'

  return (
    <>
      <Dialog
        open={open && !all}
        onClose={onClose}
        title={notes.data?.version ? t('whatsNew.title', { version: notes.data.version }) : t('whatsNew.titleNoVersion')}
        icon="sparkles"
        size="lg"
        footer={<WhatsNewFooter onClose={onClose} onAll={() => setAll(true)} />}
      >
        {notes.isPending && <Loading />}
        {notAvailable && <Notice tone="info">{t('whatsNew.notAvailable')}</Notice>}
        {notes.isError && !notAvailable && <ErrorNotice error={notes.error} title={t('whatsNew.loadFailed')} />}
        {notes.data && <WhatsNewBody notes={notes.data} />}
      </Dialog>
      <AllChangesDialog open={open && all} onClose={() => setAll(false)} />
    </>
  )
}
