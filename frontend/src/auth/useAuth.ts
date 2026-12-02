import { useQuery, useQueryClient } from '@tanstack/react-query'
import { useEffect } from 'react'
import { ApiError, onPasswordChangeRequired, onSessionLost, onTwoFactorSetupRequired } from '../api/client'
import { authApi, publicApi } from '../api/endpoints'
import type { Bootstrap, User } from '../api/types'

export const BOOTSTRAP_KEY = ['bootstrap'] as const
export const ME_KEY = ['me'] as const

/** Who is signed in. `user` is null when nobody is; `twoFactorSetupRequired` when the server demands the 2FA setup first. */
export interface Session {
  user: User | null
  twoFactorSetupRequired: boolean
}

export const SIGNED_OUT: Session = { user: null, twoFactorSetupRequired: false }

/** The session of a signed-in account, as every sign-in, registration and setup stores it. */
export function sessionOf(user: User): Session {
  return { user, twoFactorSetupRequired: user.mustSetupTwoFactor }
}

/** Public facts about the instance (mode, rules, whether setup is needed), fetched once and kept. */
export function useBootstrapQuery() {
  return useQuery({ queryKey: BOOTSTRAP_KEY, queryFn: () => publicApi.bootstrap(), staleTime: 60_000, retry: false })
}

async function loadSession(): Promise<Session> {
  try {
    const { user } = await authApi.me()
    return sessionOf(user)
  } catch (error) {
    if (error instanceof ApiError) {
      if (error.status === 401 || error.code === 'auth.initial_password_expired') return SIGNED_OUT
      // The server answers everything except the 2FA setup with this until the setup is done.
      if (error.code === 'auth.twofactor_setup_required') return { user: null, twoFactorSetupRequired: true }
    }
    throw error
  }
}

/** The signed-in session; also reacts to the API client reporting that the session is gone for good. */
export function useSessionQuery() {
  const queryClient = useQueryClient()
  useEffect(() => onSessionLost(() => queryClient.setQueryData(ME_KEY, SIGNED_OUT)), [queryClient])
  // The session query never refetches on its own; when the server demands the 2FA setup it has to be looked at again.
  useEffect(() => onTwoFactorSetupRequired(() => void queryClient.invalidateQueries({ queryKey: ME_KEY })), [queryClient])
  // Same for an initial password that an administrator set while the session was running.
  useEffect(() => onPasswordChangeRequired(() => void queryClient.invalidateQueries({ queryKey: ME_KEY })), [queryClient])
  return useQuery({ queryKey: ME_KEY, queryFn: loadSession, staleTime: Infinity, retry: false })
}

/** A bootstrap + session pair that is known (the guards only render routes once both are). */
export interface AppState {
  bootstrap: Bootstrap
  session: Session
}

/**
 * The setup page is the only way on: the instance has no active admin and nobody could sign in to fix that. In the desktop program
 * that is always so (there is no code to wait for); in server mode only while there are no accounts at all - with accounts the
 * sign-in page stays reachable (it points to the setup) so people can keep working while the admin account is missing.
 */
export function setupIsForced(bootstrap: Pick<Bootstrap, 'mode' | 'setupRequired' | 'hasAccounts'>): boolean {
  return bootstrap.setupRequired && (bootstrap.mode === 'desktop' || !bootstrap.hasAccounts)
}

/** Where a signed-in account starts: an admin only has the administration, a person has the overview. */
export function homePath(user: Pick<User, 'role'>): string {
  return user.role === 'admin' ? '/admin' : '/'
}

/**
 * The step an account has to finish before anything else, or null when there is none. The order lives only here: the password
 * change comes first (the server refuses everything else until it is done), then the forced two-factor setup.
 */
export function requiredStepPath(user: Pick<User, 'mustChangePassword' | 'mustSetupTwoFactor'>): string | null {
  if (user.mustChangePassword) return '/change-password'
  if (user.mustSetupTwoFactor) return '/two-factor-setup'
  return null
}

/** Where a signed-in account goes next: its pending required step, else the page asked for, else its start page. */
export function afterSignInPath(user: Pick<User, 'role' | 'mustChangePassword' | 'mustSetupTwoFactor'>, from?: unknown): string {
  return requiredStepPath(user) ?? landingPath(user, from)
}

/** The page after signing in: the page asked for, else the account's own start page (an admin has no content pages). */
export function landingPath(user: Pick<User, 'role'>, from: unknown): string {
  const target = safeReturnPath(from)
  return target === '/' ? homePath(user) : target
}

/** Only an http(s)-free, same-app path may be a "return to" target (no open redirect). */
export function safeReturnPath(value: unknown): string {
  return typeof value === 'string' && value.startsWith('/') && !value.startsWith('//') && !value.startsWith('/\\') ? value : '/'
}
