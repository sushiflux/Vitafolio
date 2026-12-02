import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { render, screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import i18n from 'i18next'
import { MemoryRouter } from 'react-router'
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest'
import '../../i18n'
import { ApiError } from '../../api/client'
import { authApi } from '../../api/endpoints'
import type { Bootstrap } from '../../api/types'
import { AppStateProvider } from '../../auth/AppState'
import { LoginPage } from './LoginPage'

beforeAll(async () => {
  await i18n.changeLanguage('de')
})

afterEach(() => vi.restoreAllMocks())

const bootstrap: Bootstrap = {
  productName: 'Vitafolio',
  mode: 'server',
  setupRequired: false,
  setupTokenRequired: false,
  hasAccounts: true,
  setupCreatesPersonAccount: false,
  legacyOwnerName: null,
  registrationOpen: true,
  rules: {
    username: { minLength: 3, maxLength: 32, pattern: '^[A-Za-z0-9._-]+$' },
    displayName: { minLength: 1, maxLength: 64 },
    password: { minLength: 8, maxLength: 128 },
    initialPassword: { minLength: 6, maxLength: 128 },
  },
  languages: ['de', 'en'],
}

function renderPage(overrides: Partial<Bootstrap> = {}) {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  return render(
    <QueryClientProvider client={queryClient}>
      <MemoryRouter>
        <AppStateProvider value={{ bootstrap: { ...bootstrap, ...overrides }, session: { user: null, twoFactorSetupRequired: false } }}>
          <LoginPage />
        </AppStateProvider>
      </MemoryRouter>
    </QueryClientProvider>,
  )
}

describe('LoginPage: no admin account yet', () => {
  it('shows a notice with the way to the setup while the instance has accounts but no admin', () => {
    renderPage({ setupRequired: true, hasAccounts: true })
    const notice = screen.getByTestId('login-no-admin')
    expect(notice).toHaveTextContent('Noch kein Admin-Konto')
    expect(notice).toHaveTextContent('Einrichtungscode steht im Protokoll des Servers')
    expect(within(notice).getByRole('link', { name: 'Zur Einrichtung' })).toHaveAttribute('href', '/setup')
    // The form itself stays usable.
    expect(screen.getByRole('button', { name: 'Anmelden' })).toBeInTheDocument()
  })

  it('shows nothing of the kind once there is an admin, and in the desktop program (which goes to the setup instead)', () => {
    const { unmount } = renderPage()
    expect(screen.queryByTestId('login-no-admin')).toBeNull()
    unmount()
    renderPage({ mode: 'desktop', setupRequired: true })
    expect(screen.queryByTestId('login-no-admin')).toBeNull()
  })
})

describe('LoginPage: registration', () => {
  it('links to the registration where it is open (always in the desktop program), not where it is closed', () => {
    const { unmount } = renderPage({ mode: 'desktop', registrationOpen: true })
    expect(screen.getByRole('link', { name: 'Registrieren' })).toHaveAttribute('href', '/register')
    unmount()
    renderPage({ registrationOpen: false })
    expect(screen.queryByRole('link', { name: 'Registrieren' })).toBeNull()
  })
})

describe('LoginPage: too many attempts', () => {
  it('stands in the flow in reserved room and does not cover the links below the form', async () => {
    vi.spyOn(authApi, 'login').mockRejectedValue(new ApiError(429, { code: 'rate_limited' }, 42))
    const user = userEvent.setup()
    renderPage()
    await user.type(screen.getByLabelText('Benutzername'), 'nobody')
    await user.type(screen.getByLabelText('Passwort'), 'whatever whatever')
    await user.click(screen.getByRole('button', { name: 'Anmelden' }))

    const notice = await screen.findByTestId('error-notice')
    expect(notice).toHaveTextContent('Zu viele Versuche')
    // In the slot, not in a layer over the content.
    expect(screen.queryByTestId('alert-overlay')).toBeNull()
    expect(notice.closest('.absolute')).toBeNull()
    // The too-many-attempts text is among the invisible reserved copies.
    const reserved = [...document.querySelectorAll('[data-reserved]')].map((element) => element.getAttribute('data-reserved') ?? '')
    expect(reserved.some((text) => text.includes('Zu viele Versuche'))).toBe(true)
    // The links of a locked-out person stay reachable.
    expect(screen.getByRole('link', { name: /Notfall/i })).toBeInTheDocument()
  })

  it('shows the expired initial password as a sign-in answer in the reserved room', async () => {
    vi.spyOn(authApi, 'login').mockRejectedValue(new ApiError(403, { code: 'auth.initial_password_expired' }))
    const user = userEvent.setup()
    renderPage()
    await user.type(screen.getByLabelText('Benutzername'), 'paula')
    await user.type(screen.getByLabelText('Passwort'), 'erstpass')
    await user.click(screen.getByRole('button', { name: 'Anmelden' }))
    expect(await screen.findByText('Ihr Erstpasswort ist abgelaufen. Bitten Sie den Administrator um ein neues.')).toBeInTheDocument()
    expect(screen.queryByTestId('alert-overlay')).toBeNull()
  })

  it('still lays an unexpected failure over the content', async () => {
    vi.spyOn(authApi, 'login').mockRejectedValue(new ApiError(500, { code: 'internal' }))
    const user = userEvent.setup()
    renderPage()
    await user.type(screen.getByLabelText('Benutzername'), 'nobody')
    await user.type(screen.getByLabelText('Passwort'), 'whatever whatever')
    await user.click(screen.getByRole('button', { name: 'Anmelden' }))
    expect(await screen.findByTestId('alert-overlay')).toBeInTheDocument()
  })
})
