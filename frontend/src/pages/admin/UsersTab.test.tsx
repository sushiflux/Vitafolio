import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import i18n from 'i18next'
import { beforeAll, beforeEach, describe, expect, it, vi } from 'vitest'
import '../../i18n'
import { ApiError } from '../../api/client'
import { adminApi } from '../../api/endpoints'
import type { AdminUser } from '../../api/types'
import { ADMIN } from '../../test/fixtures'
import { renderInApp } from '../../test/render'
import { UsersTab } from './UsersTab'

vi.mock('../../api/endpoints', async (original) => ({
  ...(await original<typeof import('../../api/endpoints')>()),
  adminApi: { users: vi.fn(), updateUser: vi.fn(), createUser: vi.fn(), resetTwoFactor: vi.fn(), setPassword: vi.fn(), deleteUser: vi.fn() },
  publicApi: { version: vi.fn(() => Promise.resolve({ version: 'v1', short: 'v1', buildId: 'b', channel: 'release' })) },
}))

beforeAll(async () => {
  await i18n.changeLanguage('de')
})

function account(overrides: Partial<AdminUser>): AdminUser {
  return { id: 'x', username: 'x', displayName: 'X', role: 'user', disabled: false, twoFactorEnabled: false, mustChangePassword: false, initialPasswordExpired: false, hasContent: false, ...overrides }
}

const WITH_DATA = account({ id: 'a', username: 'anna', displayName: 'Anna Daten', hasContent: true })
const EMPTY = account({ id: 'b', username: 'bernd', displayName: 'Bernd Leer', hasContent: false })

beforeEach(() => {
  vi.clearAllMocks()
  vi.mocked(adminApi.users).mockResolvedValue([WITH_DATA, EMPTY])
})

const input = (name: string) => document.querySelector<HTMLInputElement>(`input[name="${name}"]`)!

/** Types the acting admin's password into the step-up confirmation and confirms it. */
async function confirmStepUp(user: ReturnType<typeof userEvent.setup>, password: string) {
  const reauth = within(await screen.findByRole('alertdialog'))
  await user.type(reauth.getByLabelText('Ihr aktuelles Passwort'), password)
  await user.click(reauth.getByTestId('reauth-confirm'))
}

async function openEdit(username: string) {
  renderInApp(<UsersTab />)
  fireEvent.click(await screen.findByTestId(`edit-${username}`))
  return within(await screen.findByRole('dialog'))
}

describe('the role "Admin" of an account that has application data', () => {
  it('stays visible but locked, with the reason in the app\'s own tooltip (no title attribute)', async () => {
    const dialog = await openEdit('anna')
    const admin = dialog.getByRole('radio', { name: 'Administrator' })
    expect(admin).toHaveAttribute('aria-disabled', 'true')
    expect(admin).not.toHaveAttribute('title')
    expect(admin).toHaveAttribute('aria-description', 'Dieses Konto hat eigene Bewerbungsdaten und kann deshalb kein Administrator werden.')

    fireEvent.pointerEnter(admin)
    expect(screen.getByTestId('own-tip')).toHaveTextContent('kann deshalb kein Administrator werden')
    fireEvent.pointerLeave(admin)
    expect(screen.queryByTestId('own-tip')).toBeNull()
  })

  it('cannot be chosen, by click or by arrow key', async () => {
    const user = userEvent.setup()
    const dialog = await openEdit('anna')
    const admin = dialog.getByRole('radio', { name: 'Administrator' })
    await user.click(admin)
    expect(dialog.getByRole('radio', { name: 'Benutzer' })).toBeChecked()
    expect(admin).not.toBeChecked()
    dialog.getByRole('radio', { name: 'Benutzer' }).focus()
    await user.keyboard('{ArrowRight}')
    expect(dialog.getByRole('radio', { name: 'Benutzer' })).toBeChecked()
  })

  it('can be chosen for an account without application data, and is sent as the role', async () => {
    const user = userEvent.setup()
    vi.mocked(adminApi.updateUser).mockResolvedValue({ ...EMPTY, role: 'admin' })
    const dialog = await openEdit('bernd')
    const admin = dialog.getByRole('radio', { name: 'Administrator' })
    expect(admin).not.toHaveAttribute('aria-disabled')
    await user.click(admin)
    await user.click(dialog.getByRole('button', { name: 'Speichern' }))
    // Making an account an administrator asks the acting admin's own password first
    await confirmStepUp(user, 'Admin-Passwort-1')
    await waitFor(() =>
      expect(adminApi.updateUser).toHaveBeenCalledWith('b', { displayName: 'Bernd Leer', role: 'admin', disabled: false }, { password: 'Admin-Passwort-1' }),
    )
  })

  it('shows the server\'s answer in full inside the dialog when it comes back anyway', async () => {
    const user = userEvent.setup()
    vi.mocked(adminApi.updateUser).mockRejectedValue(new ApiError(409, { code: 'user.role_has_content' }))
    const dialog = await openEdit('bernd')
    await user.click(dialog.getByRole('radio', { name: 'Administrator' }))
    await user.click(dialog.getByRole('button', { name: 'Speichern' }))
    await confirmStepUp(user, 'Admin-Passwort-1')
    // The answer is about the account, not the password: the confirmation closes and the edit dialog shows it
    await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull())
    expect(await dialog.findByText('Dieses Konto hat eigene Bewerbungsdaten und kann deshalb kein Administrator-Konto werden.')).toBeInTheDocument()
    // The dialog stays open, so the choice can be corrected.
    expect(screen.getByRole('dialog')).toBeInTheDocument()
  })
})

describe('a new account', () => {
  it('can be given either role', async () => {
    renderInApp(<UsersTab />)
    fireEvent.click(await screen.findByTestId('create-user'))
    const dialog = within(await screen.findByRole('dialog'))
    expect(dialog.getByRole('radio', { name: 'Administrator' })).not.toHaveAttribute('aria-disabled')
    expect(dialog.getByRole('radio', { name: 'Benutzer' })).toBeChecked()
  })

  it('keeps the room of the longer role hint, so choosing a role moves nothing below it', async () => {
    const user = userEvent.setup()
    renderInApp(<UsersTab />)
    fireEvent.click(await screen.findByTestId('create-user'))
    const dialog = await screen.findByRole('dialog')
    const both = ['Arbeitet mit den eigenen Bewerbungsdaten.', 'Verwaltet Konten und die App. Hat keine eigenen Bewerbungsdaten und sieht keine fremden.']
    // (the live fields of the form reserve room for their own hints as well)
    const reserved = () => [...dialog.querySelectorAll('[data-reserved]')].map((node) => node.getAttribute('data-reserved')).filter((text) => both.includes(text ?? ''))
    expect(reserved()).toEqual(both)
    expect(within(dialog).getByText(both[0]!, { selector: 'p' })).toBeInTheDocument()
    await user.click(within(dialog).getByRole('radio', { name: 'Administrator' }))
    // The shown hint changes, the reserved ones (invisible, no text of the page) stay the same
    expect(within(dialog).getByText(both[1]!, { selector: 'p' })).toBeInTheDocument()
    expect(within(dialog).queryByText(both[0]!, { selector: 'p' })).toBeNull()
    expect(reserved()).toEqual(both)
  })
})

describe('the own row of the signed-in admin', () => {
  const SELF = account({ id: 'u1', username: 'admin', displayName: 'Admin', role: 'admin', twoFactorEnabled: true })

  beforeEach(() => {
    vi.mocked(adminApi.users).mockResolvedValue([SELF, EMPTY])
  })

  it.each([
    ['password-admin', 'Ihr eigenes Passwort ändern Sie unter „Mein Konto“, dort mit dem aktuellen Passwort.'],
    ['reset-2fa-admin', 'Ihre eigene Zwei-Faktor-Anmeldung verwalten Sie unter „Mein Konto“.'],
    ['delete-admin', 'Das eigene Konto kann nicht gelöscht werden'],
  ])('locks %s visibly, with the reason in the app\'s own tooltip and no title attribute', async (testId, reason) => {
    renderInApp(<UsersTab />)
    const action = await screen.findByTestId(testId)
    expect(action).toHaveAttribute('aria-disabled', 'true')
    expect(action).toHaveAttribute('aria-description', reason)
    expect(action).not.toHaveAttribute('title')

    fireEvent.pointerEnter(action)
    expect(screen.getByTestId('own-tip')).toHaveTextContent(reason)
    fireEvent.pointerLeave(action)
    expect(screen.queryByTestId('own-tip')).toBeNull()
  })

  it('does nothing on a click: no password dialog, no reset, no request', async () => {
    const user = userEvent.setup()
    renderInApp(<UsersTab />)
    await user.click(await screen.findByTestId('password-admin'))
    await user.click(screen.getByTestId('reset-2fa-admin'))
    await user.click(screen.getByTestId('delete-admin'))
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(screen.queryByRole('alertdialog')).toBeNull()
    expect(adminApi.setPassword).not.toHaveBeenCalled()
    expect(adminApi.resetTwoFactor).not.toHaveBeenCalled()
    expect(adminApi.deleteUser).not.toHaveBeenCalled()
  })

  it('leaves the same actions open for somebody else\'s account', async () => {
    const user = userEvent.setup()
    renderInApp(<UsersTab />)
    const password = await screen.findByTestId('password-bernd')
    expect(password).not.toHaveAttribute('aria-disabled')
    expect(screen.getByTestId('delete-bernd')).not.toHaveAttribute('aria-disabled')
    // Without two-factor there is nothing to reset: that stays a plain disabled button.
    expect(screen.getByTestId('reset-2fa-bernd')).toBeDisabled()
    await user.click(password)
    expect(within(await screen.findByRole('dialog')).getByText('Neues Passwort für Bernd Leer')).toBeInTheDocument()
  })

  it('shows the server\'s refusal as its own text when it comes back anyway', () => {
    expect(i18n.t('errors.codes.user.self_password')).toContain('„Mein Konto“')
    expect(i18n.t('errors.codes.user.self_reset_2fa')).toContain('„Mein Konto“')
  })
})

describe('the actions that hand out a sign-in or administrator rights ask the acting admin\'s step-up', () => {
  const WITH_2FA = account({ id: 'c', username: 'clara', displayName: 'Clara Code', twoFactorEnabled: true })

  beforeEach(() => {
    vi.mocked(adminApi.users).mockResolvedValue([WITH_DATA, EMPTY, WITH_2FA])
  })

  it('resetting 2FA: a wrong password is answered in the confirmation, which stays open; the right one resets', async () => {
    const user = userEvent.setup()
    vi.mocked(adminApi.resetTwoFactor)
      .mockRejectedValueOnce(new ApiError(403, { code: 'auth.reauth_failed' }))
      .mockResolvedValueOnce(undefined)
    renderInApp(<UsersTab />)
    await user.click(await screen.findByTestId('reset-2fa-clara'))
    const reauth = within(await screen.findByRole('alertdialog'))
    expect(reauth.getByText('Für Clara Code wird die Zwei-Faktor-Anmeldung ausgeschaltet. Sie kann sie danach neu einrichten.')).toBeInTheDocument()
    // The acting admin has no 2FA: only the password is asked
    expect(document.querySelector('input[name="reauthCode"]')).toBeNull()

    // An empty password is never sent
    await user.click(reauth.getByTestId('reauth-confirm'))
    expect(adminApi.resetTwoFactor).not.toHaveBeenCalled()
    await user.type(reauth.getByLabelText('Ihr aktuelles Passwort'), 'falsch')
    await user.click(reauth.getByTestId('reauth-confirm'))
    expect(await reauth.findByText('Passwort oder Code stimmt nicht. Es wurde nichts verändert.')).toBeInTheDocument()
    expect(screen.getByRole('alertdialog')).toBeInTheDocument()

    await user.clear(reauth.getByLabelText('Ihr aktuelles Passwort'))
    await user.type(reauth.getByLabelText('Ihr aktuelles Passwort'), 'richtig')
    await user.click(reauth.getByTestId('reauth-confirm'))
    await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull())
    expect(adminApi.resetTwoFactor).toHaveBeenLastCalledWith('c', { password: 'richtig' })
  })

  it('an acting admin with 2FA gives the code as well', async () => {
    const user = userEvent.setup()
    vi.mocked(adminApi.resetTwoFactor).mockResolvedValue(undefined)
    renderInApp(<UsersTab />, { user: { ...ADMIN, twoFactorEnabled: true } })
    await user.click(await screen.findByTestId('reset-2fa-clara'))
    const reauth = within(await screen.findByRole('alertdialog'))
    await user.type(reauth.getByLabelText('Ihr aktuelles Passwort'), 'richtig')
    await user.type(reauth.getByLabelText('Code aus der Authenticator-App'), '123 456')
    await user.click(reauth.getByTestId('reauth-confirm'))
    await waitFor(() => expect(adminApi.resetTwoFactor).toHaveBeenCalledWith('c', { password: 'richtig', code: '123456' }))
  })

  it('setting a password: the new password first, then the confirmation; cancelling it sends nothing and keeps the dialog', async () => {
    const user = userEvent.setup()
    vi.mocked(adminApi.setPassword).mockResolvedValue(undefined)
    renderInApp(<UsersTab />)
    await user.click(await screen.findByTestId('password-bernd'))
    const dialog = within(await screen.findByRole('dialog'))
    await user.type(input('newPassword'), 'ein neues langes Passwort')
    await user.type(input('repeatPassword'), 'ein neues langes Passwort')
    await user.click(dialog.getByRole('button', { name: 'Passwort setzen' }))
    const reauth = within(await screen.findByRole('alertdialog'))
    expect(reauth.getByText('Das Passwort von Bernd Leer wird ersetzt, und alle Geräte der Person werden abgemeldet.')).toBeInTheDocument()
    await user.click(reauth.getByRole('button', { name: 'Abbrechen' }))
    await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull())
    expect(adminApi.setPassword).not.toHaveBeenCalled()
    expect(screen.getByRole('dialog')).toBeInTheDocument()

    const callsBefore = vi.mocked(adminApi.users).mock.calls.length
    await user.click(dialog.getByRole('button', { name: 'Passwort setzen' }))
    await confirmStepUp(user, 'Admin-Passwort-1')
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(adminApi.setPassword).toHaveBeenCalledWith('b', { newPassword: 'ein neues langes Passwort' }, { password: 'Admin-Passwort-1' })
    // The list is refetched after a successful save so the initial-password badge shows without a reload.
    await waitFor(() => expect(vi.mocked(adminApi.users).mock.calls.length).toBeGreaterThan(callsBefore))
  })

  it('enabling a disabled administrator asks for it and sends the step-up; enabling a disabled normal account does not', async () => {
    const user = userEvent.setup()
    const SLEEPING_ADMIN = account({ id: 'd', username: 'dora', displayName: 'Dora Admin', role: 'admin', disabled: true })
    const SLEEPING_USER = account({ id: 'e', username: 'emil', displayName: 'Emil Schlaf', disabled: true })
    vi.mocked(adminApi.users).mockResolvedValue([SLEEPING_ADMIN, SLEEPING_USER])
    vi.mocked(adminApi.updateUser).mockResolvedValue({ ...SLEEPING_ADMIN, disabled: false })
    renderInApp(<UsersTab />)

    await user.click(await screen.findByTestId('edit-dora'))
    const dialog = within(await screen.findByRole('dialog'))
    await user.click(dialog.getByRole('switch'))
    await user.click(dialog.getByRole('button', { name: 'Speichern' }))
    const reauth = within(await screen.findByRole('alertdialog'))
    expect(reauth.getByText(/Das Konto von Dora Admin wird wieder aktiv/)).toBeInTheDocument()
    // Cancelling sends nothing
    await user.click(reauth.getByRole('button', { name: 'Abbrechen' }))
    await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull())
    expect(adminApi.updateUser).not.toHaveBeenCalled()
    await user.click(dialog.getByRole('button', { name: 'Speichern' }))
    await confirmStepUp(user, 'Admin-Passwort-1')
    await waitFor(() =>
      expect(adminApi.updateUser).toHaveBeenCalledWith('d', { displayName: 'Dora Admin', role: 'admin', disabled: false }, { password: 'Admin-Passwort-1' }),
    )
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())

    // A disabled normal account is enabled without a confirmation
    vi.mocked(adminApi.updateUser).mockClear()
    await user.click(await screen.findByTestId('edit-emil'))
    const second = within(await screen.findByRole('dialog'))
    await user.click(second.getByRole('switch'))
    await user.click(second.getByRole('button', { name: 'Speichern' }))
    await waitFor(() => expect(adminApi.updateUser).toHaveBeenCalledWith('e', { displayName: 'Emil Schlaf', role: 'user', disabled: false }))
    expect(screen.queryByRole('alertdialog')).toBeNull()
  })

  it('creating an administrator asks for it, a taken name goes back to its field; a normal account is created without it', async () => {
    const user = userEvent.setup()
    vi.mocked(adminApi.createUser)
      .mockRejectedValueOnce(new ApiError(409, { code: 'user.username_taken', errors: { username: [{ code: 'user.username_taken' }] } }))
      .mockResolvedValue(account({ id: 'n', username: 'neu', displayName: 'Neu Person' }))
    renderInApp(<UsersTab />)
    await user.click(await screen.findByTestId('create-user'))
    const dialog = within(await screen.findByRole('dialog'))
    await user.type(input('username'), 'bernd')
    await user.type(input('displayName'), 'Neu Person')
    await user.type(input('password'), 'ein langes Passwort 1')
    await user.type(input('repeat'), 'ein langes Passwort 1')
    await user.click(dialog.getByRole('radio', { name: 'Administrator' }))
    await user.click(dialog.getByRole('button', { name: 'Anlegen' }))
    expect(within(await screen.findByRole('alertdialog')).getByText(/Neu Person \(bernd\) wird Administrator/)).toBeInTheDocument()
    await confirmStepUp(user, 'Admin-Passwort-1')
    await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull())
    expect(adminApi.createUser).toHaveBeenCalledWith(
      { username: 'bernd', displayName: 'Neu Person', password: 'ein langes Passwort 1', role: 'admin' },
      { password: 'Admin-Passwort-1' },
    )
    expect(await dialog.findByText('Dieser Benutzername ist schon vergeben.')).toBeInTheDocument()
    expect(input('username')).toHaveAttribute('aria-invalid', 'true')

    // As a normal account: no confirmation, sent straight away
    await user.clear(input('username'))
    await user.type(input('username'), 'neu')
    await user.click(dialog.getByRole('radio', { name: 'Benutzer' }))
    await user.click(dialog.getByRole('button', { name: 'Anlegen' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(screen.queryByRole('alertdialog')).toBeNull()
    expect(adminApi.createUser).toHaveBeenLastCalledWith({ username: 'neu', displayName: 'Neu Person', password: 'ein langes Passwort 1', role: 'user' })
  })
})

describe('the initial password an administrator gives', () => {
  const PENDING = account({ id: 'p', username: 'paula', displayName: 'Paula Neu', mustChangePassword: true })

  beforeEach(() => {
    vi.mocked(adminApi.users).mockResolvedValue([WITH_DATA, PENDING])
  })

  it('is marked quietly in the list, only for an account that still has it', async () => {
    renderInApp(<UsersTab />)
    expect(await screen.findByTestId('initial-password-paula')).toHaveTextContent('Erstpasswort')
    expect(screen.queryByTestId('initial-password-anna')).toBeNull()
  })

  it('marks an expired initial password in the list', async () => {
    vi.mocked(adminApi.users).mockResolvedValue([WITH_DATA, account({ id: 'p', username: 'paula', displayName: 'Paula Neu', mustChangePassword: true, initialPasswordExpired: true })])
    renderInApp(<UsersTab />)
    const badge = await screen.findByTestId('initial-password-paula')
    expect(badge).toHaveTextContent('Erstpasswort abgelaufen')
    expect(badge).toHaveAttribute('data-state', 'expired')
  })

  it('shows a too common password at the password field of the create dialog', async () => {
    const user = userEvent.setup()
    vi.mocked(adminApi.createUser).mockRejectedValue(new ApiError(400, { code: 'validation', errors: { password: [{ code: 'validation.password_common' }] } }))
    renderInApp(<UsersTab />)
    await user.click(await screen.findByTestId('create-user'))
    const dialog = within(await screen.findByRole('dialog'))
    await user.type(input('username'), 'neu')
    await user.type(input('displayName'), 'Neu Person')
    await user.type(input('password'), '123456')
    await user.type(input('repeat'), '123456')
    await user.click(dialog.getByRole('button', { name: 'Anlegen' }))
    expect(await dialog.findByText('Dieses Passwort ist zu bekannt und leicht zu erraten. Bitte wählen Sie ein anderes.')).toBeInTheDocument()
    expect(input('password')).toHaveAttribute('aria-invalid', 'true')
  })

  it('needs 6 characters in the create dialog (not the 8 of a self-chosen one), and says the person sets their own', async () => {
    const user = userEvent.setup()
    vi.mocked(adminApi.createUser).mockResolvedValue(account({ id: 'n', username: 'neu', displayName: 'Neu Person' }))
    renderInApp(<UsersTab />)
    await user.click(await screen.findByTestId('create-user'))
    const dialog = within(await screen.findByRole('dialog'))
    expect(dialog.getByText('Erstpasswort, mindestens 6 Zeichen. Die Person legt bei der ersten Anmeldung ein eigenes fest.')).toBeInTheDocument()
    await user.type(input('password'), '12345')
    expect(dialog.getByText('Zu kurz: 5 von mindestens 6 Zeichen.')).toBeInTheDocument()
    await user.type(input('password'), '6')
    expect(dialog.queryByText(/Zu kurz/)).toBeNull()

    await user.type(input('username'), 'neu')
    await user.type(input('displayName'), 'Neu Person')
    await user.type(input('repeat'), '123456')
    await user.click(dialog.getByRole('button', { name: 'Anlegen' }))
    await waitFor(() => expect(adminApi.createUser).toHaveBeenCalledWith({ username: 'neu', displayName: 'Neu Person', password: '123456', role: 'user' }))
  })

  it('needs 6 characters in the set-password dialog, which explains that the person replaces it', async () => {
    const user = userEvent.setup()
    vi.mocked(adminApi.setPassword).mockResolvedValue(undefined)
    renderInApp(<UsersTab />)
    await user.click(await screen.findByTestId('password-paula'))
    const dialog = within(await screen.findByRole('dialog'))
    expect(dialog.getByText(/Die Person legt beim nächsten Anmelden ein eigenes fest/)).toBeInTheDocument()
    await user.type(input('newPassword'), '12345')
    expect(dialog.getByText('Zu kurz: 5 von mindestens 6 Zeichen.')).toBeInTheDocument()
    await user.type(input('newPassword'), '6')
    expect(dialog.queryByText(/Zu kurz/)).toBeNull()
    await user.type(input('repeatPassword'), '123456')
    await user.click(dialog.getByRole('button', { name: 'Passwort setzen' }))
    await confirmStepUp(user, 'Admin-Passwort-1')
    await waitFor(() => expect(adminApi.setPassword).toHaveBeenCalledWith('p', { newPassword: '123456' }, { password: 'Admin-Passwort-1' }))
  })
})
