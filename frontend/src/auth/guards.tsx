import { useEffect } from 'react'
import type { ReactNode } from 'react'
import { Navigate, Outlet, useLocation, useRouteError } from 'react-router'
import { ErrorScreen, errorKindOf } from '../components/ErrorScreen'
import { BootLoader } from '../components/ui/Page'
import { applyLanguage, isLanguage } from '../i18n'
import { isThemePreference, useTheme } from '../theme/ThemeProvider'
import { AppStateProvider, useAppState } from './AppState'
import { afterSignInPath, homePath, requiredStepPath, setupIsForced, useBootstrapQuery, useSessionQuery } from './useAuth'

/** Applies the saved theme and language of the account once somebody is signed in (the account wins over this browser). */
function PreferencesSync() {
  const { session } = useAppState()
  const theme = useTheme()
  const userId = session.user?.id
  const savedTheme = session.user?.theme
  const savedLanguage = session.user?.language

  useEffect(() => {
    if (!userId) return
    if (isThemePreference(savedTheme)) theme.setPreference(savedTheme)
    if (isLanguage(savedLanguage)) void applyLanguage(savedLanguage)
    // Only when the account changes: later changes of the account's copy come from this very browser.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [userId])

  return null
}

/**
 * Root route: resolves what the app needs to know before any page renders (the instance's mode and rules, who is
 * signed in) and shows a status screen when that is impossible (server unreachable, too many requests ...).
 */
export function AppGate() {
  const bootstrap = useBootstrapQuery()
  const session = useSessionQuery()

  if (bootstrap.isError) return <ErrorScreen kind={errorKindOf(bootstrap.error)} error={bootstrap.error} onRetry={() => void bootstrap.refetch()} />
  if (session.isError) return <ErrorScreen kind={errorKindOf(session.error)} error={session.error} onRetry={() => void session.refetch()} />
  if (!bootstrap.data || !session.data) return <BootLoader />

  return (
    <AppStateProvider value={{ bootstrap: bootstrap.data, session: session.data }}>
      <PreferencesSync />
      <Outlet />
    </AppStateProvider>
  )
}

/**
 * Only while the instance has no active admin: the one-time setup of the admin account (and, in the desktop program, of the
 * first person account). In server mode it stays reachable while accounts exist, so the sign-in page can point to it.
 */
export function SetupOnly() {
  const { bootstrap, session } = useAppState()
  if (!bootstrap.setupRequired) return <Navigate to={session.user ? homePath(session.user) : '/login'} replace />
  return <Outlet />
}

/**
 * Sign-in and registration: for somebody who is not signed in. Signed-in users are sent on. Without an admin the setup comes first
 * (in server mode only while there are no accounts; otherwise the sign-in page shows a notice with the link to the setup).
 */
export function GuestOnly() {
  const { bootstrap, session } = useAppState()
  const location = useLocation()
  if (setupIsForced(bootstrap)) return <Navigate to="/setup" replace />
  if (session.user) {
    const from = (location.state as { from?: string } | null)?.from
    return <Navigate to={afterSignInPath(session.user, from)} replace />
  }
  if (session.twoFactorSetupRequired) return <Navigate to="/two-factor-setup" replace />
  return <Outlet />
}

/** Registration additionally needs the instance setting; otherwise the way leads back to sign-in. */
export function RegistrationOnly() {
  const { bootstrap } = useAppState()
  if (!bootstrap.registrationOpen) return <Navigate to="/login" replace />
  return <Outlet />
}

/**
 * Everything behind the sign-in, in both modes: somebody who is not signed in goes to the sign-in page (and back to where they
 * were afterwards).
 */
export function RequireUser() {
  const { bootstrap, session } = useAppState()
  const location = useLocation()

  if (setupIsForced(bootstrap)) return <Navigate to="/setup" replace />
  if (!session.user) {
    if (session.twoFactorSetupRequired) return <Navigate to="/two-factor-setup" replace />
    return <Navigate to="/login" replace state={{ from: `${location.pathname}${location.search}` }} />
  }
  // A pending password change or two-factor setup holds the account on its page for every other route.
  const step = requiredStepPath(session.user)
  if (step) return <Navigate to={step} replace />
  return <Outlet />
}

/** The forced two-factor setup: only reachable while the server demands it, and only once the initial password is replaced. */
export function RequireTwoFactorSetup() {
  const { session } = useAppState()
  if (session.user?.mustChangePassword) return <Navigate to="/change-password" replace />
  if (!session.twoFactorSetupRequired) return <Navigate to={session.user ? homePath(session.user) : '/login'} replace />
  return <Outlet />
}

/** The forced password change: only reachable while the account is on the initial password an administrator set. */
export function RequirePasswordChange() {
  const { session } = useAppState()
  if (!session.user) return <Navigate to="/login" replace />
  if (!session.user.mustChangePassword) return <Navigate to={afterSignInPath(session.user)} replace />
  return <Outlet />
}

/** Administration: admins only, in both modes (the server checks too; this only keeps the page from showing to others). */
export function RequireAdmin() {
  const { session } = useAppState()
  if (session.user?.role !== 'admin') return <ErrorScreen kind="403" />
  return <Outlet />
}

/**
 * The pages with application data (overview, master profile, letters, applications, export, guide): for persons. An admin only
 * administers and has no application data (the server answers 403 for them), so the way leads to the administration.
 */
export function RequirePerson() {
  const { session } = useAppState()
  if (session.user?.role === 'admin') return <Navigate to="/admin" replace />
  return <Outlet />
}

/** Shown for anything that goes wrong while rendering a route (the crash console above shows the details in dev). */
export function RouteError(): ReactNode {
  const error = useRouteError()
  // Rethrown so the app-level error boundary shows the developer console with the full stack.
  throw error instanceof Error ? error : new Error(String(error))
}
