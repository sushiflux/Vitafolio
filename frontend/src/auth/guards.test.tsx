import { cleanup, render, screen } from '@testing-library/react'
import { Outlet, RouterProvider, createMemoryRouter } from 'react-router'
import type { RouteObject } from 'react-router'
import { describe, expect, it } from 'vitest'
import type { Bootstrap, User } from '../api/types'
import { ADMIN, MEMBER, bootstrapOf } from '../test/fixtures'
import { AppStateProvider } from './AppState'
import { GuestOnly, RegistrationOnly, RequireAdmin, RequirePerson, RequireUser, SetupOnly } from './guards'
import type { Session } from './useAuth'
import { SIGNED_OUT, homePath, landingPath, setupIsForced } from './useAuth'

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
  const session: Session = user ? { user, twoFactorSetupRequired: false } : SIGNED_OUT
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
