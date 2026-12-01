import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import i18n from 'i18next'
import { beforeAll, beforeEach, describe, expect, it, vi } from 'vitest'
import '../../i18n'
import { ApiError } from '../../api/client'
import { adminApi } from '../../api/endpoints'
import type { AdminUser } from '../../api/types'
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
  return { id: 'x', username: 'x', displayName: 'X', role: 'user', disabled: false, twoFactorEnabled: false, hasContent: false, ...overrides }
}

const WITH_DATA = account({ id: 'a', username: 'anna', displayName: 'Anna Daten', hasContent: true })
const EMPTY = account({ id: 'b', username: 'bernd', displayName: 'Bernd Leer', hasContent: false })

beforeEach(() => {
  vi.clearAllMocks()
  vi.mocked(adminApi.users).mockResolvedValue([WITH_DATA, EMPTY])
})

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
    await waitFor(() => expect(adminApi.updateUser).toHaveBeenCalledWith('b', { displayName: 'Bernd Leer', role: 'admin', disabled: false }))
  })

  it('shows the server\'s answer in full inside the dialog when it comes back anyway', async () => {
    const user = userEvent.setup()
    vi.mocked(adminApi.updateUser).mockRejectedValue(new ApiError(409, { code: 'user.role_has_content' }))
    const dialog = await openEdit('bernd')
    await user.click(dialog.getByRole('radio', { name: 'Administrator' }))
    await user.click(dialog.getByRole('button', { name: 'Speichern' }))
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
})
