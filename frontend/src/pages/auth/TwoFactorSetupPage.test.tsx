import { fireEvent, screen, waitFor } from '@testing-library/react'
import i18n from 'i18next'
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest'
import '../../i18n'
import { accountApi, authApi } from '../../api/endpoints'
import { renderInApp } from '../../test/render'
import { TwoFactorSetupPage } from './TwoFactorSetupPage'

beforeAll(async () => {
  await i18n.changeLanguage('de')
})

afterEach(() => {
  vi.restoreAllMocks()
})

describe('forced two-factor setup', () => {
  it.each(['server', 'desktop'] as const)('offers "Abmelden" in %s mode, so nobody is stuck without an authenticator', async (mode) => {
    vi.spyOn(accountApi, 'totpSetup').mockReturnValue(new Promise(() => undefined))
    const logout = vi.spyOn(authApi, 'logout').mockResolvedValue(undefined)
    renderInApp(<TwoFactorSetupPage />, { mode })
    fireEvent.click(screen.getByRole('button', { name: 'Abmelden' }))
    await waitFor(() => expect(logout).toHaveBeenCalledTimes(1))
  })
})
