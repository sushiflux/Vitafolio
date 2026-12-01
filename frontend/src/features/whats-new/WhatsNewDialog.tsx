import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import type { WhatsNew } from '../../api/types'
import { Button } from '../../components/ui/Button'
import { Dialog } from '../../components/ui/Dialog'
import { AllChangesDialog } from './AllChangesDialog'
import { ChangesView } from './ChangesView'

export function WhatsNewBody({ notes }: { notes: WhatsNew }) {
  return (
    <div data-testid="whats-new-body">
      <ChangesView summary={notes.summary} lines={notes.lines} />
    </div>
  )
}

/** The footer of both "What's new" windows: the link to the complete changelog on the left, the way out on the right. */
export function WhatsNewFooter({ onClose, onAll, autoFocusClose = false }: { onClose: () => void; onAll: () => void; autoFocusClose?: boolean }) {
  const { t } = useTranslation()
  return (
    <>
      <Button variant="ghost" icon="history" onClick={onAll} data-testid="whats-new-all">
        {t('whatsNew.showAll')}
      </Button>
      <Button variant="confirm" onClick={onClose} data-autofocus={autoFocusClose ? true : undefined}>
        {t('whatsNew.close')}
      </Button>
    </>
  )
}

interface WhatsNewDialogProps {
  open: boolean
  onClose: () => void
  notes: WhatsNew
}

/**
 * "What's new": the notes of the running version in the app's own dialog - version as heading, one block per product area with
 * the category badges, the content scrolls inside. Closes with the button, Esc or a click beside it; "Alle Änderungen anzeigen"
 * opens the complete changelog of the channel.
 */
export function WhatsNewDialog({ open, onClose, notes }: WhatsNewDialogProps) {
  const { t } = useTranslation()
  const [all, setAll] = useState(false)
  return (
    <>
      <Dialog
        open={open && !all}
        onClose={onClose}
        title={notes.version ? t('whatsNew.title', { version: notes.version }) : t('whatsNew.titleNoVersion')}
        icon="sparkles"
        size="lg"
        footer={<WhatsNewFooter onClose={onClose} onAll={() => setAll(true)} autoFocusClose />}
      >
        <WhatsNewBody notes={notes} />
      </Dialog>
      <AllChangesDialog open={open && all} onClose={() => setAll(false)} />
    </>
  )
}
