import { cleanup, render, screen } from '@testing-library/react'
import { Outlet, RouterProvider, createMemoryRouter } from 'react-router'
import type { RouteObject } from 'react-router'
import { describe, expect, it } from 'vitest'
import type { Bootstrap, User } from '../api/types'
import { ADMIN, MEMBER, bootstrapOf } from '../test/fixtures'
import { AppStateProvider } from './AppState'
import { GuestOnly, RegistrationOnly, RequireAdmin, RequirePasswordChange, RequirePerson, RequireTwoFactorSetup, RequireUser, SetupOnly } from './guards'
import type { Session } from './useAuth'
import { SIGNED_OUT, afterSignInPath, homePath, landingPath, requiredStepPath, sessionOf, setupIsForced } from './useAuth'

/** The route tree of the app with a stub for every page, so the guards can be followed from address to address. */
function routesFor(state: { bootstrap: Bootstrap; session: Session }): RouteObject[] {
  const page = (name: string) => <p data-testid="page">{name}</p>
  return [
    {
      element: (
        <AppStateProvider value={state}>
          <Outlet />
        </AppStateProvider>
      ),
      children: [
        { element: <SetupOnly />, children: [{ path: '/setup', element: page('setup') }] },
        {
          element: <GuestOnly />,
          children: [
            { path: '/login', element: page('login') },
            { element: <RegistrationOnly />, children: [{ path: '/register', element: page('register') }] },
          ],
        },
        { element: <RequirePasswordChange />, children: [{ path: '/change-password', element: page('change-password') }] },
        { element: <RequireTwoFactorSetup />, children: [{ path: '/two-factor-setup', element: page('two-factor-setup') }] },
        {
          element: <RequireUser />,
          children: [
            {
              element: <RequirePerson />,
              children: [
                { path: '/', element: page('overview') },
                { path: '/profile', element: page('profile') },
                { path: '/export', element: page('export') },
              ],
            },
            { path: '/settings', element: page('settings') },
            { element: <RequireAdmin />, children: [{ path: '/admin', element: page('admin') }] },
          ],
        },
      ],
    },
  ]
}

interface Scenario {
  mode?: 'server' | 'desktop'
  setupRequired?: boolean
  hasAccounts?: boolean
  registrationOpen?: boolean
  user?: User | null
}

/** Renders the app at an address and returns its router; an earlier visit of the same test is removed first. */
function visit(path: string, { mode = 'server', setupRequired = false, hasAccounts = true, registrationOpen, user = null }: Scenario = {}, state?: unknown) {
  cleanup()
  const base = bootstrapOf(mode)
  const bootstrap: Bootstrap = { ...base, setupRequired, hasAccounts, registrationOpen: registrationOpen ?? base.registrationOpen }
  const session: Session = user ? sessionOf(user) : SIGNED_OUT
  const router = createMemoryRouter(routesFor({ bootstrap, session }), { initialEntries: [{ pathname: path, state }] })
  render(<RouterProvider router={router} />)
  return router
}

const where = (router: ReturnType<typeof visit>) => router.state.location.pathname
const shown = () => screen.getByTestId('page').textContent

describe('setup is forced', () => {
  it('only without an admin AND without accounts in server mode, always in the desktop program', () => {
    expect(setupIsForced({ mode: 'server', setupRequired: true, hasAccounts: false })).toBe(true)
    expect(setupIsForced({ mode: 'server', setupRequired: true, hasAccounts: true })).toBe(false)
    expect(setupIsForced({ mode: 'server', setupRequired: false, hasAccounts: false })).toBe(false)
    expect(setupIsForced({ mode: 'desktop', setupRequired: true, hasAccounts: true })).toBe(true)
    expect(setupIsForced({ mode: 'desktop', setupRequired: true, hasAccounts: false })).toBe(true)
    expect(setupIsForced({ mode: 'desktop', setupRequired: false, hasAccounts: true })).toBe(false)
  })
})

describe('server without any account', () => {
  it('sends sign-in and every page to the setup', () => {
    for (const path of ['/login', '/register', '/', '/admin']) {
      const router = visit(path, { setupRequired: true, hasAccounts: false })
      expect(where(router), path).toBe('/setup')
      expect(shown()).toBe('setup')
    }
  })
})

describe('server with accounts but no admin yet', () => {
  const scenario: Scenario = { setupRequired: true, hasAccounts: true }

  it('keeps the sign-in page and the setup reachable', () => {
    expect(where(visit('/login', scenario))).toBe('/login')
    expect(shown()).toBe('login')
  })

  it('keeps the setup reachable', () => {
    expect(where(visit('/setup', scenario))).toBe('/setup')
  })

  it('sends somebody who is not signed in to the sign-in page, not to the setup', () => {
    expect(where(visit('/profile', scenario))).toBe('/login')
  })

  it('lets a person who is signed in keep working', () => {
    const router = visit('/profile', { ...scenario, user: MEMBER })
    expect(where(router)).toBe('/profile')
  })
})

describe('desktop program', () => {
  it('forces the setup while there is no admin, whatever else exists', () => {
    for (const path of ['/login', '/register', '/', '/profile']) {
      const router = visit(path, { mode: 'desktop', setupRequired: true, hasAccounts: true })
      expect(where(router), path).toBe('/setup')
    }
  })

  it('has a real sign-in now: somebody who is not signed in lands on the sign-in page, not on an error screen', () => {
    const router = visit('/', { mode: 'desktop' })
    expect(where(router)).toBe('/login')
    expect(shown()).toBe('login')
  })

  it('offers the registration (always open after the setup) and leaves the setup page for the sign-in', () => {
    expect(where(visit('/register', { mode: 'desktop', registrationOpen: true }))).toBe('/register')
    expect(where(visit('/setup', { mode: 'desktop' }))).toBe('/login')
  })

  it('has the administration for an admin, no redirect into settings', () => {
    const router = visit('/admin', { mode: 'desktop', user: ADMIN })
    expect(where(router)).toBe('/admin')
    expect(shown()).toBe('admin')
  })
})

describe('an admin only administers', () => {
  it.each(['/', '/profile', '/export'])('sends %s on to the administration', (path) => {
    for (const mode of ['server', 'desktop'] as const) {
      const router = visit(path, { mode, user: ADMIN })
      expect(where(router), `${mode} ${path}`).toBe('/admin')
    }
  })

  it('still reaches the own account settings', () => {
    expect(where(visit('/settings', { user: ADMIN }))).toBe('/settings')
  })

  it('starts on the administration after the sign-in (also when a content page was asked for)', () => {
    expect(where(visit('/login', { user: ADMIN }))).toBe('/admin')
    expect(where(visit('/login', { user: ADMIN }, { from: '/profile' }))).toBe('/admin')
    expect(where(visit('/login', { user: ADMIN }, { from: '/settings?tab=security' }))).toBe('/settings')
  })
})

describe('a person', () => {
  it('starts on the overview and does not get the administration (403)', () => {
    expect(where(visit('/login', { user: MEMBER }))).toBe('/')
    expect(where(visit('/login', { user: MEMBER }, { from: '/profile' }))).toBe('/profile')
    visit('/admin', { user: MEMBER })
    expect(screen.getByTestId('error-screen-403')).toBeInTheDocument()
  })
})

describe('where an account starts', () => {
  it('is the administration for an admin, the overview for a person', () => {
    expect(homePath(ADMIN)).toBe('/admin')
    expect(homePath(MEMBER)).toBe('/')
  })

  it('keeps a page that was asked for, but never an address outside the app', () => {
    expect(landingPath(MEMBER, '/applications')).toBe('/applications')
    expect(landingPath(ADMIN, '/settings')).toBe('/settings')
    expect(landingPath(ADMIN, undefined)).toBe('/admin')
    expect(landingPath(MEMBER, '//evil.example')).toBe('/')
  })
})

describe('the steps an account has to finish first', () => {
  const user = (flags: Partial<User>): User => ({ ...MEMBER, ...flags })

  it('puts the password change before the two-factor setup, whatever else is pending', () => {
    expect(requiredStepPath(user({}))).toBeNull()
    expect(requiredStepPath(user({ mustSetupTwoFactor: true }))).toBe('/two-factor-setup')
    expect(requiredStepPath(user({ mustChangePassword: true }))).toBe('/change-password')
    expect(requiredStepPath(user({ mustChangePassword: true, mustSetupTwoFactor: true }))).toBe('/change-password')
  })

  it('leads on to the page asked for, or the start page, once nothing is pending', () => {
    expect(afterSignInPath(user({}), '/profile')).toBe('/profile')
    expect(afterSignInPath(user({}))).toBe('/')
    expect(afterSignInPath(ADMIN)).toBe('/admin')
  })

  it('ignores the page asked for while a step is pending', () => {
    expect(afterSignInPath(user({ mustChangePassword: true }), '/profile')).toBe('/change-password')
    expect(afterSignInPath(user({ mustSetupTwoFactor: true }), '/profile')).toBe('/two-factor-setup')
  })

  it('keeps an account with an initial password on the password page, for every other route', () => {
    const pending = user({ mustChangePassword: true })
    for (const path of ['/', '/profile', '/settings', '/login', '/two-factor-setup']) {
      expect(where(visit(path, { user: pending })), path).toBe('/change-password')
    }
    expect(shown()).toBe('change-password')
  })

  it('keeps an account with an initial password and a two-factor duty on the password page first', () => {
    const router = visit('/profile', { user: user({ mustChangePassword: true, mustSetupTwoFactor: true }) })
    expect(where(router)).toBe('/change-password')
  })

  it('sends an admin with an initial password to the password page as well', () => {
    expect(where(visit('/admin', { user: { ...ADMIN, mustChangePassword: true } }))).toBe('/change-password')
  })

  it('goes on to the two-factor setup after the password change, and the password page is closed then', () => {
    const pending = user({ mustSetupTwoFactor: true })
    expect(where(visit('/profile', { user: pending }))).toBe('/two-factor-setup')
    expect(where(visit('/change-password', { user: pending }))).toBe('/two-factor-setup')
  })

  it('redirects /change-password onward when nothing is pending, and to the sign-in without an account', () => {
    expect(where(visit('/change-password', { user: MEMBER }))).toBe('/')
    expect(where(visit('/change-password', { user: ADMIN }))).toBe('/admin')
    expect(where(visit('/change-password'))).toBe('/login')
  })
})
