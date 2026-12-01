import { existsSync, readFileSync, renameSync, writeFileSync } from 'node:fs'
import { ADMIN_STATE, PERSON_STATE } from './support'

// Keeps the two saved sessions (e2e/.auth) usable for the whole run. The access token of the server lives 15 minutes and every window of the
// suite is made from the saved file: a window older than that refreshes its session in the browser, the server then hands out a new refresh
// token and treats every later use of the old one as theft (it ends the whole session). A run longer than 15 minutes would therefore lose
// both shared sessions halfway through. This keeper, started once by the runner (globalSetup), refreshes each saved session on the server's
// own refresh endpoint every few minutes and writes the new cookies back into the file, so every window that is made later starts with a
// fresh token. It only touches the files of the suite and the test server named by PLAYWRIGHT_BASE_URL.

const INTERVAL_MS = 4 * 60_000
const REFRESH_COOKIE = 'cv_refresh'

interface StoredCookie {
  name: string
  value: string
  expires: number
  [key: string]: unknown
}
interface StoredState {
  cookies: StoredCookie[]
  origins: unknown[]
}

/** One `Set-Cookie` header as name, value and the expiry in seconds since 1970 (-1: a session cookie). */
function parseSetCookie(header: string): { name: string; value: string; expires: number } | null {
  const [pair, ...attributes] = header.split(';').map((part) => part.trim())
  const separator = pair?.indexOf('=') ?? -1
  if (!pair || separator < 1) return null
  const expiry = attributes.find((attribute) => attribute.toLowerCase().startsWith('expires='))
  const parsed = expiry ? Date.parse(expiry.slice('expires='.length)) : NaN
  return { name: pair.slice(0, separator), value: pair.slice(separator + 1), expires: Number.isNaN(parsed) ? -1 : Math.floor(parsed / 1000) }
}

/** Refreshes the session of one saved file; false when there was nothing to do or the server did not accept it. */
async function refreshFile(path: string, baseUrl: string): Promise<boolean> {
  if (!existsSync(path)) return false
  const state = JSON.parse(readFileSync(path, 'utf8')) as StoredState
  const refresh = state.cookies.find((cookie) => cookie.name === REFRESH_COOKIE)
  if (!refresh) return false
  const response = await fetch(new URL('/api/auth/refresh', baseUrl), {
    method: 'POST',
    headers: { Cookie: `${REFRESH_COOKIE}=${refresh.value}`, 'X-Cv-Request': '1' },
  })
  if (!response.ok) return false
  for (const header of response.headers.getSetCookie()) {
    const fresh = parseSetCookie(header)
    const stored = fresh && state.cookies.find((cookie) => cookie.name === fresh.name)
    if (fresh && stored) {
      stored.value = fresh.value
      stored.expires = fresh.expires
    }
  }
  const temporary = `${path}.tmp`
  writeFileSync(temporary, JSON.stringify(state, null, 2))
  renameSync(temporary, path)
  return true
}

async function refreshAll(baseUrl: string): Promise<void> {
  for (const path of [ADMIN_STATE, PERSON_STATE]) {
    try {
      await refreshFile(path, baseUrl)
    } catch {
      // The server is busy, a window reads the file right now, or the session was ended on purpose (the restore test): try again next time.
    }
  }
}

/** Playwright globalSetup: starts the timer in the runner process and stops it when the run is over. */
export default function startSessionKeeper(): () => void {
  const baseUrl = process.env.PLAYWRIGHT_BASE_URL ?? 'http://127.0.0.1:5245'
  const timer = setInterval(() => void refreshAll(baseUrl), INTERVAL_MS)
  timer.unref()
  return () => clearInterval(timer)
}
