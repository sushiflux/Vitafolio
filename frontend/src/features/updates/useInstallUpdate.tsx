import { useMutation, useQueryClient } from '@tanstack/react-query'
import { useRef, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { updatesApi } from '../../api/endpoints'
import type { UpdateStatusDto } from '../../api/types'
import { Button } from '../../components/ui/Button'
import { Dialog } from '../../components/ui/Dialog'
import { useErrorDialog } from '../../components/ui/ErrorDialog'
import { hasUnsavedChanges } from '../../hooks/unsavedRegistry'
import { flushAllAutoSaves } from '../../hooks/useAutoSave'
import { UPDATE_STATUS_KEY } from '../../hooks/useUpdates'

/** How long a send that is still running may hold up the question before the input counts as not sent. */
export const installTiming = { flushWaitMs: 5000 }

/**
 * Sends what the forms that save by themselves still hold, then says whether input remains that the restart would affect:
 * input in an open window (lost) and input that could not be sent (kept as a local copy). A send that hangs does not hold up the
 * question for ever; it counts as not sent.
 */
async function unsentInput(): Promise<boolean> {
  let timer: ReturnType<typeof setTimeout> | undefined
  const sent = await Promise.race([flushAllAutoSaves(), new Promise<boolean>((resolve) => (timer = setTimeout(() => resolve(false), installTiming.flushWaitMs)))])
  clearTimeout(timer)
  // The forms report their state to the registry after they rendered it: let that happen before it is read.
  await new Promise((resolve) => setTimeout(resolve, 0))
  return !sent || hasUnsavedChanges()
}

type Answer = 'cancel' | 'onExit' | 'discard'

/**
 * What the person does with a downloaded update of the Windows program: restart now, install when the program closes, take that
 * back, retry a failed download. The warning comes only after the click on "Jetzt neu starten", and only when running work would
 * be lost (input that is not saved): then it says so in the app's own dialog (focus on "Abbrechen") and offers "Beim Beenden
 * installieren", "Abbrechen" and the destructive "Verwerfen und neu starten". Without such work the program restarts at once.
 * A refusal (a backup is running, a restore) is shown with the specific reason. The caller renders `node` once.
 */
export function useInstallUpdate() {
  const { t } = useTranslation()
  const showError = useErrorDialog()
  const queryClient = useQueryClient()
  const [asking, setAsking] = useState<((answer: Answer) => void) | null>(null)
  const cancelRef = useRef<HTMLButtonElement>(null)

  const store = (status: UpdateStatusDto) => queryClient.setQueryData<UpdateStatusDto>(UPDATE_STATUS_KEY, status)

  const install = useMutation({
    mutationFn: updatesApi.install,
    onSuccess: store,
    onError: (error) => showError(error, t('updates.install.startFailed')),
  })
  const onExit = useMutation({
    mutationFn: (enabled: boolean) => updatesApi.installOnExit(enabled),
    onSuccess: store,
    onError: (error) => showError(error, t('updates.install.scheduleFailed')),
  })
  const retry = useMutation({
    mutationFn: updatesApi.download,
    onSuccess: store,
    onError: (error) => showError(error, t('updates.install.retryFailed')),
  })

  /** Resolves when the restart was started (true) or the person decided otherwise (false). */
  async function restart(): Promise<boolean> {
    // Read at the moment of the click, after what is waiting was sent: whatever is still open counts.
    if (await unsentInput()) {
      const answer = await new Promise<Answer>((resolve) => setAsking(() => resolve))
      setAsking(null)
      if (answer === 'cancel') return false
      if (answer === 'onExit') {
        await onExit.mutateAsync(true).catch(() => undefined)
        return false
      }
    }
    try {
      await install.mutateAsync()
      return true
    } catch {
      // Already shown by onError.
      return false
    }
  }

  const node = (
    <Dialog
      open={asking !== null}
      onClose={() => asking?.('cancel')}
      title={t('updates.restart.title')}
      icon="alertTriangle"
      tone="danger"
      role="alertdialog"
      size="md"
      initialFocus={cancelRef}
      closeOnBackdrop={false}
      hideCloseButton
      footer={
        <>
          <Button ref={cancelRef} onClick={() => asking?.('cancel')} data-testid="restart-cancel">
            {t('common.cancel')}
          </Button>
          <Button onClick={() => asking?.('onExit')} data-testid="restart-on-exit">
            {t('updates.restart.onExit')}
          </Button>
          <Button variant="danger" onClick={() => asking?.('discard')} data-testid="restart-discard">
            {t('updates.restart.discard')}
          </Button>
        </>
      }
    >
      <div className="space-y-3 text-sm leading-relaxed">
        <p data-testid="install-unsaved-warning" className="font-semibold text-danger-soft-ink">
          {t('updates.restart.unsaved')}
        </p>
        <p>{t('updates.restart.explain')}</p>
      </div>
    </Dialog>
  )

  return {
    restart,
    installOnExit: (enabled: boolean) => onExit.mutateAsync(enabled).then(() => true, () => false),
    retryDownload: () => retry.mutateAsync().then(() => true, () => false),
    restarting: install.isPending,
    scheduling: onExit.isPending,
    retrying: retry.isPending,
    node,
  }
}
