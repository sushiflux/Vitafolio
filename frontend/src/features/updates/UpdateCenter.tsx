import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Button } from '../../components/ui/Button'
import { ErrorNotice } from '../../components/ui/Notice'
import { Loading } from '../../components/ui/Page'
import { useUpdateStatus } from '../../hooks/useUpdates'
import { UpdateSlot } from './UpdateSlot'
import { UpdateWindow } from './UpdateWindow'
import { useInstallUpdate } from './useInstallUpdate'

/**
 * The update slot with its window and the restart question, for administrators (the only ones who look after updates, in the Windows
 * program as well). The update window opens only from the slot.
 */
export function UpdateCenter() {
  const { t } = useTranslation()
  const status = useUpdateStatus()
  const actions = useInstallUpdate()
  const [windowOpen, setWindowOpen] = useState(false)

  const data = status.data
  if (!data) {
    // Loading and failure keep the slot's own room, so the page below does not jump when the status arrives.
    if (status.isPending) {
      return (
        <section className="card flex min-h-[13.5rem] flex-col justify-center p-5" aria-label={t('updates.slot.label')} data-testid="update-slot-loading">
          <Loading />
        </section>
      )
    }
    // The slot never vanishes: a failed status request fills its place (same minimum height as the slot) with the reason and a retry.
    return (
      <section className="card flex min-h-[13.5rem] flex-col items-start gap-3 p-5" aria-label={t('updates.slot.label')} data-testid="update-slot-error">
        <ErrorNotice error={status.error} title={t('updates.loadFailed')} />
        <Button icon="refresh" busy={status.isFetching} onClick={() => void status.refetch()} data-testid="update-slot-retry">
          {t('common.retry')}
        </Button>
      </section>
    )
  }

  const busy = { restarting: actions.restarting, scheduling: actions.scheduling, retrying: actions.retrying }
  const shared = { restart: actions.restart, installOnExit: actions.installOnExit, retryDownload: actions.retryDownload, busy }
  return (
    <>
      <UpdateSlot data={data} onOpenWindow={() => setWindowOpen(true)} {...shared} />
      <UpdateWindow open={windowOpen} onClose={() => setWindowOpen(false)} data={data} {...shared} />
      {actions.node}
    </>
  )
}
