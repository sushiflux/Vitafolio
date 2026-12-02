import { QueryClient } from '@tanstack/react-query'
import { screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import i18n from 'i18next'
import { useLocation } from 'react-router'
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest'
import '../../i18n'
import { ApiError } from '../../api/client'
import { accountApi, authApi } from '../../api/endpoints'
import type { User } from '../../api/types'
import { ME_KEY, sessionOf, useSessionQuery } from '../../auth/useAuth'
import { MEMBER } from '../../test/fixtures'
import { renderInApp } from '../../test/render'
import { ChangePasswordPage } from './ChangePasswordPage'

beforeAll(async () => {
  await i18n.changeLanguage('de')
})

afterEach(() => vi.restoreAllMocks())

const PENDING: User = { ...MEMBER, mustChangePassword: true }
const INITIAL = 'erstpass'
const OWN = 'mein eigenes Passwort'

/** The page plus the session query it reloads and a readout of where it navigated to (there is no route tree in this test). */
function Harness() {
  useSessionQuery()
  const location = useLocation()
  return (
    <>
      <ChangePasswordPage />
      <p data-testid="where">{location.pathname}</p>
    </>
  )
}

/** Renders the page for a pending account; `after` is what the server reports about the account once the password is changed. */
function renderPage(after: User = MEMBER) {
  const meSpy = vi.spyOn(authApi, 'me').mockResolvedValue({ user: after })
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  client.setQueryData(ME_KEY, sessionOf(PENDING))
  const rendered = renderInApp(<Harness />, { user: PENDING, route: '/change-password', client })
  return { ...rendered, meSpy }
}

async function fill(user: ReturnType<typeof userEvent.setup>, { current = INITIAL, password = OWN }: { current?: string; password?: string } = {}) {
  await user.type(screen.getByLabelText('Erstpasswort'), current)
  await user.type(screen.getByLabelText('Neues Passwort'), password)
  await user.type(screen.getByLabelText('Neues Passwort wiederholen'), password)
}

describe('ChangePasswordPage', () => {
  it('names the rule from the instance and asks for the initial password, the new one and its repeat', () => {
    renderPage()
    expect(screen.getByRole('heading', { name: 'Eigenes Passwort festlegen' })).toBeInTheDocument()
    expect(screen.getByText(/mindestens 8 Zeichen/)).toBeInTheDocument()
    expect(screen.getByLabelText('Erstpasswort')).toHaveAttribute('type', 'password')
    expect(screen.getByLabelText('Neues Passwort')).toHaveAttribute('name', 'newPassword')
    expect(screen.getByLabelText('Neues Passwort wiederholen')).toHaveAttribute('name', 'repeatPassword')
    expect(screen.getByRole('button', { name: 'Passwort festlegen' })).toBeInTheDocument()
  })

  it('flags a too short password on every keystroke and a repeat that cannot match any more, before any click', async () => {
    const user = userEvent.setup()
    renderPage()
    const password = screen.getByLabelText('Neues Passwort')
    await user.type(password, 'kurz')
    expect(screen.getByText('Zu kurz: 4 von mindestens 8 Zeichen.')).toBeInTheDocument()
    expect(password).toHaveAttribute('aria-invalid', 'true')
    await user.type(password, 'er pass')
    expect(screen.queryByText(/Zu kurz/)).toBeNull()
    await user.type(screen.getByLabelText('Neues Passwort wiederholen'), 'anders')
    expect(screen.getByText('Die beiden Passwörter sind nicht gleich.')).toBeInTheDocument()
  })

  it('does not send what is red and marks every problem after the attempt', async () => {
    const send = vi.spyOn(accountApi, 'changePassword').mockResolvedValue(undefined)
    const user = userEvent.setup()
    renderPage()
    await user.type(screen.getByLabelText('Neues Passwort'), 'kurz')
    await user.click(screen.getByRole('button', { name: 'Passwort festlegen' }))
    expect(send).not.toHaveBeenCalled()
    expect(screen.getByLabelText('Erstpasswort')).toHaveAttribute('aria-invalid', 'true')
    expect(screen.getByLabelText('Neues Passwort wiederholen')).toHaveAttribute('aria-invalid', 'true')
  })

  it('sends current and new password, reloads the session and goes on to the start page', async () => {
    const send = vi.spyOn(accountApi, 'changePassword').mockResolvedValue(undefined)
    const user = userEvent.setup()
    const { meSpy } = renderPage(MEMBER)
    await fill(user)
    await user.click(screen.getByRole('button', { name: 'Passwort festlegen' }))
    await waitFor(() => expect(screen.getByTestId('where')).toHaveTextContent(/^\/$/))
    expect(send).toHaveBeenCalledWith({ currentPassword: INITIAL, newPassword: OWN })
    expect(meSpy).toHaveBeenCalled()
  })

  it('goes on to the forced two-factor setup when the instance still requires it', async () => {
    vi.spyOn(accountApi, 'changePassword').mockResolvedValue(undefined)
    const user = userEvent.setup()
    renderPage({ ...MEMBER, mustSetupTwoFactor: true })
    await fill(user)
    await user.click(screen.getByRole('button', { name: 'Passwort festlegen' }))
    await waitFor(() => expect(screen.getByTestId('where')).toHaveTextContent('/two-factor-setup'))
  })

  it('goes on to the administration for an admin', async () => {
    vi.spyOn(accountApi, 'changePassword').mockResolvedValue(undefined)
    const user = userEvent.setup()
    renderPage({ ...MEMBER, role: 'admin' })
    await fill(user)
    await user.click(screen.getByRole('button', { name: 'Passwort festlegen' }))
    await waitFor(() => expect(screen.getByTestId('where')).toHaveTextContent('/admin'))
  })

  it('shows a too common password at the new password field, not as a general failure', async () => {
    vi.spyOn(accountApi, 'changePassword').mockRejectedValue(
      new ApiError(400, { code: 'validation', errors: { newPassword: [{ code: 'validation.password_common' }] } }),
    )
    const user = userEvent.setup()
    renderPage()
    await fill(user)
    await user.click(screen.getByRole('button', { name: 'Passwort festlegen' }))
    expect(await screen.findByText('Dieses Passwort ist zu bekannt und leicht zu erraten. Bitte wählen Sie ein anderes.')).toBeInTheDocument()
    expect(screen.queryByTestId('alert-overlay')).toBeNull()
    expect(screen.getByLabelText('Neues Passwort')).toHaveAttribute('aria-invalid', 'true')
  })

  it('shows "same as before" at the new password field, in reserved room, and takes it away when the field is edited', async () => {
    vi.spyOn(accountApi, 'changePassword').mockRejectedValue(
      new ApiError(400, { code: 'validation', errors: { newPassword: [{ code: 'account.password_unchanged' }] } }),
    )
    const user = userEvent.setup()
    renderPage()
    await fill(user, { password: INITIAL })
    await user.click(screen.getByRole('button', { name: 'Passwort festlegen' }))
    expect(await screen.findByText('Das neue Passwort muss sich vom aktuellen unterscheiden.')).toBeInTheDocument()
    // A field answer, not a laid-over failure.
    expect(screen.queryByTestId('alert-overlay')).toBeNull()
    // Its room was reserved before it appeared, so nothing moved.
    const reserved = [...document.querySelectorAll('[data-reserved]')].map((element) => element.getAttribute('data-reserved'))
    expect(reserved).toContain('Das neue Passwort muss sich vom aktuellen unterscheiden.')
    await user.type(screen.getByLabelText('Neues Passwort'), 'x')
    expect(screen.queryByText('Das neue Passwort muss sich vom aktuellen unterscheiden.')).toBeNull()
  })

  it('shows a wrong initial password at its own field', async () => {
    vi.spyOn(accountApi, 'changePassword').mockRejectedValue(
      new ApiError(400, { code: 'validation', errors: { currentPassword: [{ code: 'password.current_invalid' }] } }),
    )
    const user = userEvent.setup()
    renderPage()
    await fill(user)
    await user.click(screen.getByRole('button', { name: 'Passwort festlegen' }))
    expect(await screen.findByText('Das aktuelle Passwort ist falsch.')).toBeInTheDocument()
    expect(screen.getByTestId('where')).toHaveTextContent('/change-password')
  })

  it('lays an unexpected failure over the content and stays on the page', async () => {
    vi.spyOn(accountApi, 'changePassword').mockRejectedValue(new ApiError(500, { code: 'internal' }))
    const user = userEvent.setup()
    renderPage()
    await fill(user)
    await user.click(screen.getByRole('button', { name: 'Passwort festlegen' }))
    expect(await screen.findByTestId('alert-overlay')).toBeInTheDocument()
    expect(screen.getByTestId('where')).toHaveTextContent('/change-password')
  })

  it('lets the person sign out instead', async () => {
    const logout = vi.spyOn(authApi, 'logout').mockResolvedValue(undefined)
    const user = userEvent.setup()
    renderPage()
    await user.click(screen.getByRole('button', { name: 'Abmelden' }))
    await waitFor(() => expect(screen.getByTestId('where')).toHaveTextContent('/login'))
    expect(logout).toHaveBeenCalled()
  })
})
