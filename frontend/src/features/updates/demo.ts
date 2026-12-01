import type { UpdateInstall, UpdateStatusDto } from '../../api/types'

/**
 * Made-up update statuses for the demo switch of the development build (`?updateDemo=<name>`, see hooks/useUpdates.ts): every state of the
 * info icon, the update slot and the update window to look at, and for the browser tests. This module is only ever loaded in a development
 * build; the shipped build contains neither it nor the switch.
 */
export const DEMO_STATES = ['unknown', 'upToDate', 'available', 'downloading', 'ready', 'onExit', 'restarting', 'downloadFailed', 'checkFailed', 'docker', 'dev'] as const

const AVAILABLE = {
  tag: 'v2026.12.1.4.200-beta',
  display: 'v2026.12.1.4.200 (β)',
  channel: 'beta',
  htmlUrl: 'https://example.com/releases/v2026.12.1.4.200-beta',
  publishedAt: '2026-12-01T09:00:00Z',
  downloadSize: 118_000_000,
}

function install(overrides: Partial<UpdateInstall>): UpdateInstall {
  return { state: 'idle', targetTag: AVAILABLE.tag, targetDisplay: AVAILABLE.display, ...overrides }
}

export function demoStatus(name: string): UpdateStatusDto {
  const base: UpdateStatusDto = {
    currentVersion: 'v2026.11.12.13.557 (β)',
    currentTag: 'v2026.11.12.13.557-beta',
    currentChannel: 'beta',
    host: 'desktop',
    state: 'available',
    hasUpdate: true,
    available: AVAILABLE,
    latestRelease: null,
    latestBeta: AVAILABLE,
    latestNightly: null,
    checkedAt: new Date().toISOString(),
    nextManualCheckAt: null,
    throttled: false,
    error: null,
    dockerImage: 'ghcr.io/example/vitafolio',
    channel: 'beta',
    channelSaved: true,
    dockerTag: 'beta',
    autoCheck: 'startup',
    checkFailedManually: false,
    canInstall: true,
    install: install({ state: 'idle' }),
  }
  switch (name) {
    case 'upToDate':
      return { ...base, state: 'upToDate', hasUpdate: false, available: null }
    case 'available':
      return base
    case 'downloading':
      return { ...base, install: install({ state: 'downloading', progress: 42 }) }
    case 'ready':
      return { ...base, install: install({ state: 'ready' }) }
    case 'onExit':
      return { ...base, install: install({ state: 'onExit' }) }
    case 'restarting':
      return { ...base, install: install({ state: 'restarting' }) }
    case 'downloadFailed':
      return {
        ...base,
        install: install({ state: 'failed', errorCode: 'updates.download_failed', error: 'The update could not be downloaded.', errorDetails: 'The update could not be downloaded: the connection was closed.' }),
      }
    case 'checkFailed':
      return { ...base, state: 'error', hasUpdate: false, available: null, error: 'GitHub API returned HTTP 503', checkFailedManually: true }
    case 'docker':
      return { ...base, host: 'server', canInstall: false }
    case 'dev':
      return { ...base, state: 'devBuild', currentChannel: 'dev', hasUpdate: false, available: null }
    default:
      return { ...base, state: 'upToDate', hasUpdate: false, available: null, checkedAt: null }
  }
}
