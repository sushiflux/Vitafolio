import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { render, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import i18n from 'i18next'
import { MemoryRouter, Route, Routes, useLocation } from 'react-router'
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest'
import '../../i18n'
import { ApiError } from '../../api/client'
import { authApi } from '../../api/endpoints'
import type { Bootstrap } from '../../api/types'
import { AppStateProvider } from '../../auth/AppState'
import { BOOTSTRAP_KEY, ME_KEY } from '../../auth/useAuth'
import { ADMIN, MEMBER, bootstrapOf } from '../../test/fixtures'
import { SetupPage } from './SetupPage'

beforeAll(async () => {
  await i18n.changeLanguage('de')
})

afterEach(() => vi.restoreAllMocks())

function Where() {
  return <p data-testid="where">{useLocation().pathname}</p>
}

function renderSetup(overrides: Partial<Bootstrap>) {
  const bootstrap: Bootstrap = { ...bootstrapOf('server'), setupRequired: true, hasAccounts: false, ...overrides }
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  queryClient.setQueryData(BOOTSTRAP_KEY, bootstrap)
  render(
    <QueryClientProvider client={queryClient}>
      <MemoryRouter initialEntries={['/setup']}>
        <AppStateProvider value={{ bootstrap, session: { user: null, twoFactorSetupRequired: false } }}>
          <Routes>
            <Route path="/setup" element={<SetupPage />} />
            <Route path="*" element={<Where />} />
          </Routes>
        </AppStateProvider>
      </MemoryRouter>
    </QueryClientProvider>,
  )
  return queryClient
}

const desktop = (overrides: Partial<Bootstrap> = {}): Partial<Bootstrap> => ({ ...bootstrapOf('desktop'), setupRequired: true, hasAccounts: false, setupCreatesPersonAccount: true, ...overrides })

describe('setup in server mode', () => {
  it('asks for the code and says that the admin account only manages the app', () => {
    renderSetup({ setupTokenRequired: true })
    expect(screen.getByLabelText('Einrichtungscode')).toBeInTheDocument()
    expect(screen.getByText(/verwaltet nur die App und hat keine eigenen Bewerbungsdaten/)).toBeInTheDocument()
    expect(screen.getByText('Legen Sie das erste Konto an, um zu beginnen.')).toBeInTheDocument()
    expect(screen.queryByTestId('desktop-setup')).toBeNull()
  })

  it('says that only the administrator is missing when there are accounts already', () => {
    renderSetup({ hasAccounts: true, setupTokenRequired: true })
    expect(screen.getByText(/Es gibt noch keinen Administrator/)).toBeInTheDocument()
  })
})

describe('setup in the desktop program', () => {
  it('has the sections "Admin-Konto" (fixed username) and "Ihr Konto" (name prefilled from the former owner, with the note about their data)', () => {
    renderSetup(desktop({ legacyOwnerName: 'Lokale Person' }))
    const admin = screen.getByRole('region', { name: 'Admin-Konto' })
    const person = screen.getByRole('region', { name: 'Ihr Konto' })

    const adminName = within(admin).getByLabelText('Benutzername')
    expect(adminName).toHaveValue('Administrator')
    expect(adminName).toHaveAttribute('readonly')
    expect(within(admin).getByLabelText('Passwort')).toBeInTheDocument()
    expect(within(admin).getByLabelText('Passwort wiederholen')).toBeInTheDocument()

    expect(within(person).getByLabelText('Anzeigename')).toHaveValue('Lokale Person')
    expect(within(person).getByLabelText('Benutzername')).toHaveValue('')
    expect(within(person).getByLabelText('Passwort')).toBeInTheDocument()
    expect(within(person).getByLabelText('Passwort wiederholen')).toBeInTheDocument()
    expect(screen.getByTestId('legacy-owner-hint')).toHaveTextContent('Die bisherigen Daten dieses Programms gehören ab jetzt zu diesem Konto.')
    // No setup code in the desktop program.
    expect(screen.queryByLabelText('Einrichtungscode')).toBeNull()
  })

  it('has an empty name and no note when there is no former owner', () => {
    renderSetup(desktop({ legacyOwnerName: null }))
    expect(within(screen.getByRole('region', { name: 'Ihr Konto' })).getByLabelText('Anzeigename')).toHaveValue('')
    expect(screen.queryByTestId('legacy-owner-hint')).toBeNull()
  })

  it('has only the admin section when the setup creates no person account', () => {
    renderSetup(desktop({ setupCreatesPersonAccount: false, hasAccounts: true }))
    expect(screen.getByRole('region', { name: 'Admin-Konto' })).toBeInTheDocument()
    expect(screen.queryByRole('region', { name: 'Ihr Konto' })).toBeNull()
  })

  it('flags problems on every keystroke, before any blur or click, in both sections', async () => {
    const user = userEvent.setup()
    renderSetup(desktop())
    const admin = screen.getByRole('region', { name: 'Admin-Konto' })
    const person = screen.getByRole('region', { name: 'Ihr Konto' })

    await user.type(within(admin).getByLabelText('Passwort'), 'kurz')
    expect(within(admin).getByText(/Zu kurz: 4 von mindestens 12 Zeichen/)).toBeInTheDocument()
    // The other section stays calm.
    expect(within(person).queryByText(/Zu kurz/)).toBeNull()

    await user.type(within(person).getByLabelText('Passwort'), 'auch kurz')
    expect(within(person).getByText(/Zu kurz: 9 von mindestens 12 Zeichen/)).toBeInTheDocument()

    await user.type(within(person).getByLabelText('Benutzername'), 'Administrator')
    expect(within(person).getByText('Dieser Benutzername ist schon vergeben.')).toBeInTheDocument()
  })

  it('does not send what is red, and marks every problem after the attempt', async () => {
    const user = userEvent.setup()
    const setup = vi.spyOn(authApi, 'setupDesktop')
    renderSetup(desktop())
    await user.click(screen.getByRole('button', { name: 'Konto anlegen' }))
    expect(setup).not.toHaveBeenCalled()
    // Both sections are marked, also the fields nobody has touched.
    expect(within(screen.getByRole('region', { name: 'Admin-Konto' })).getByText('Bitte ein Passwort eingeben.')).toBeInTheDocument()
    const person = within(screen.getByRole('region', { name: 'Ihr Konto' }))
    expect(person.getByText('Bitte einen Benutzernamen eingeben.')).toBeInTheDocument()
    expect(person.getByText('Bitte ein Passwort eingeben.')).toBeInTheDocument()
  })

  it('sends the admin password and the person account, signs the person in and goes to the overview', async () => {
    const user = userEvent.setup()
    const setup = vi.spyOn(authApi, 'setupDesktop').mockResolvedValue({ user: MEMBER })
    const queryClient = renderSetup(desktop({ legacyOwnerName: 'Lokale Person' }))
    const admin = screen.getByRole('region', { name: 'Admin-Konto' })
    const person = screen.getByRole('region', { name: 'Ihr Konto' })

    await user.type(within(admin).getByLabelText('Passwort'), 'admin password long')
    await user.type(within(admin).getByLabelText('Passwort wiederholen'), 'admin password long')
    await user.clear(within(person).getByLabelText('Anzeigename'))
    await user.type(within(person).getByLabelText('Anzeigename'), '  Max Muster  ')
    await user.type(within(person).getByLabelText('Benutzername'), 'max')
    await user.type(within(person).getByLabelText('Passwort'), 'person password long')
    await user.type(within(person).getByLabelText('Passwort wiederholen'), 'person password long')
    await user.click(screen.getByRole('button', { name: 'Konto anlegen' }))

    await waitFor(() => expect(setup).toHaveBeenCalledTimes(1))
    expect(setup).toHaveBeenCalledWith({ adminPassword: 'admin password long', username: 'max', displayName: 'Max Muster', password: 'person password long' })
    expect(await screen.findByTestId('where')).toHaveTextContent('/')
    expect(queryClient.getQueryData<{ user: unknown }>(ME_KEY)).toMatchObject({ user: MEMBER })
    // The program is set up now: no more setup, and people can register.
    expect(queryClient.getQueryData<Bootstrap>(BOOTSTRAP_KEY)).toMatchObject({ setupRequired: false, hasAccounts: true, registrationOpen: true })
  })

  it('sends only the admin password without a person account, and lands on the administration', async () => {
    const user = userEvent.setup()
    const setup = vi.spyOn(authApi, 'setupDesktop').mockResolvedValue({ user: ADMIN })
    renderSetup(desktop({ setupCreatesPersonAccount: false, hasAccounts: true }))
    await user.type(screen.getByLabelText('Passwort'), 'admin password long')
    await user.type(screen.getByLabelText('Passwort wiederholen'), 'admin password long')
    await user.click(screen.getByRole('button', { name: 'Konto anlegen' }))
    await waitFor(() => expect(setup).toHaveBeenCalledWith({ adminPassword: 'admin password long' }))
    expect(await screen.findByTestId('where')).toHaveTextContent('/admin')
  })

  it('shows the answer of the server at its field', async () => {
    const user = userEvent.setup()
    vi.spyOn(authApi, 'setupDesktop').mockRejectedValue(new ApiError(409, { code: 'user.username_taken', errors: { username: [{ code: 'user.username_taken' }] } }))
    renderSetup(desktop())
    const admin = screen.getByRole('region', { name: 'Admin-Konto' })
    const person = screen.getByRole('region', { name: 'Ihr Konto' })
    await user.type(within(admin).getByLabelText('Passwort'), 'admin password long')
    await user.type(within(admin).getByLabelText('Passwort wiederholen'), 'admin password long')
    await user.type(within(person).getByLabelText('Anzeigename'), 'Max')
    await user.type(within(person).getByLabelText('Benutzername'), 'max')
    await user.type(within(person).getByLabelText('Passwort'), 'person password long')
    await user.type(within(person).getByLabelText('Passwort wiederholen'), 'person password long')
    await user.click(screen.getByRole('button', { name: 'Konto anlegen' }))
    expect(await within(person).findByText('Dieser Benutzername ist schon vergeben.')).toBeInTheDocument()
    // Editing the field takes the stale answer away.
    await user.type(within(person).getByLabelText('Benutzername'), '2')
    expect(within(person).queryByText('Dieser Benutzername ist schon vergeben.')).toBeNull()
  })
})
