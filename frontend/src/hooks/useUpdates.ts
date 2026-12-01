import { useQuery } from '@tanstack/react-query'
import { updatesApi } from '../api/endpoints'
import type { UpdateInstallState, UpdateStatusDto } from '../api/types'
import { useAppState } from '../auth/AppState'

export const UPDATE_STATUS_KEY = ['updates', 'status'] as const

/**
 * The demo switch of the development build (`?updateDemo=ready`): every state of the info icon, the update slot and the update window
 * with made-up data, to look at them and for the browser tests. Read once when the page loads. In a shipped build `import.meta.env.DEV`
 * is false: the condition and the module behind it are removed from the bundle.
 */
const DEMO: string | null = import.meta.env.DEV ? new URLSearchParams(window.location.search).get('updateDemo') : null

/** An install run is under way (download, backup, restart): the status is polled every second until it ends. */
export function isInstallRunning(state: UpdateInstallState | undefined): boolean {
  return state === 'downloading' || state === 'backingUp' || state === 'restarting'
}

/** A development build never offers or installs anything. */
export function isDevBuild(status: UpdateStatusDto | undefined): boolean {
  return status?.state === 'devBuild' || status?.currentChannel === 'dev'
}

/** True when the hint "update available" is due: a real update, on a build that can be updated at all. */
export function isUpdateOffered(status: UpdateStatusDto | undefined): boolean {
  return status !== undefined && status.hasUpdate && Boolean(status.available) && !isDevBuild(status) && status.state !== 'unknownVersion'
}

/** Who may look after updates: the administrators, in the Windows program as well. Everybody else neither sees the hint nor the update slot. */
export function useCanManageUpdates(): boolean {
  const { session } = useAppState()
  return session.user?.role === 'admin'
}

async function loadStatus(): Promise<UpdateStatusDto> {
  if (import.meta.env.DEV && DEMO) {
    const { demoStatus } = await import('../features/updates/demo')
    return demoStatus(DEMO)
  }
  return updatesApi.status()
}

/**
 * The update status. Cached for ten minutes (the server asks GitHub on its own schedule), and polled every second while an
 * install is running - also when the server stops answering during the restart, the last known state stays.
 */
export function useUpdateStatus(enabled = true) {
  return useQuery({
    queryKey: UPDATE_STATUS_KEY,
    queryFn: loadStatus,
    enabled,
    staleTime: 1000 * 60 * 10,
    refetchOnWindowFocus: false,
    retry: false,
    refetchInterval: (query) => (isInstallRunning(query.state.data?.install.state) ? 1000 : false),
  })
}
