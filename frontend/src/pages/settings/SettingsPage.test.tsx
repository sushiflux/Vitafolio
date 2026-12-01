import { screen, within } from '@testing-library/react'
import i18n from 'i18next'
import { beforeAll, describe, expect, it, vi } from 'vitest'
import '../../i18n'
import { ADMIN, MEMBER } from '../../test/fixtures'
import { renderInApp } from '../../test/render'
import { SettingsPage } from './SettingsPage'

vi.mock('./AppearanceTab', () => ({ AppearanceTab: () => <p>appearance panel</p> }))
vi.mock('./SecurityTab', () => ({ SecurityTab: () => <p>security panel</p> }))

beforeAll(async () => {
  await i18n.changeLanguage('de')
})

const tabNames = () => within(screen.getByRole('tablist')).getAllByRole('tab').map((tab) => tab.textContent)

describe('the personal settings', () => {
  it.each(['server', 'desktop'] as const)('have the same tabs in %s mode: appearance, security - no About (its own page), no backups or updates (those are app administration)', (mode) => {
    renderInApp(<SettingsPage />, { mode, user: MEMBER })
    expect(tabNames()).toEqual(['Darstellung', 'Sicherheit'])
  })

  it('has the security tab (password, two-factor, sessions) in the desktop program, since it has accounts', async () => {
    renderInApp(<SettingsPage />, { mode: 'desktop', user: MEMBER, route: '/settings?tab=security' })
    expect(await screen.findByText('security panel')).toBeInTheDocument()
  })

  it('is "Einstellungen" for a person and "Mein Konto" for an admin, who has nothing else of their own', () => {
    const { unmount } = renderInApp(<SettingsPage />, { user: MEMBER })
    expect(screen.getByRole('heading', { level: 1 })).toHaveTextContent('Einstellungen')
    unmount()
    renderInApp(<SettingsPage />, { user: ADMIN })
    expect(screen.getByRole('heading', { level: 1 })).toHaveTextContent('Mein Konto')
  })

  it('no longer knows the old desktop tabs: ?tab=backups falls back to the first tab', async () => {
    renderInApp(<SettingsPage />, { mode: 'desktop', user: MEMBER, route: '/settings?tab=backups' })
    expect(await screen.findByText('appearance panel')).toBeInTheDocument()
  })
})
