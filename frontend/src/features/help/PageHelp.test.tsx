import { fireEvent, screen, within } from '@testing-library/react'
import i18n from 'i18next'
import { beforeAll, describe, expect, it, vi } from 'vitest'
import '../../i18n'
import { PageHeader } from '../../components/ui/Page'
import { renderInApp } from '../../test/render'
import { HelpProvider } from './HelpContext'
import type { HelpActions } from './HelpContext'
import { PageHelp } from './PageHelp'

beforeAll(async () => {
  await i18n.changeLanguage('de')
})

function renderHeader(route: string) {
  const actions: HelpActions = { openManual: vi.fn(), showHints: vi.fn() }
  renderInApp(
    <HelpProvider value={actions}>
      <PageHeader title="Eine Seite" actions={<button type="button">Neu</button>} />
    </HelpProvider>,
    { route },
  )
  return actions
}

describe('the help icons of a page', () => {
  it('sit at the right end of the page header, after its own actions', () => {
    renderHeader('/applications')
    const group = screen.getByRole('group', { name: 'Hilfe zu dieser Seite' })
    expect(group.previousElementSibling).toBe(screen.getByRole('button', { name: 'Neu' }))
    expect(group.parentElement?.lastElementChild).toBe(group)
  })

  it('open the manual at the section of the route and tab the reader is on', () => {
    const actions = renderHeader('/admin?tab=backups')
    fireEvent.click(screen.getByRole('button', { name: 'Handbuch zu dieser Seite' }))
    expect(actions.openManual).toHaveBeenCalledWith('adminBackups')
  })

  it('follow the tab: the same page on another tab opens another section', () => {
    const actions = renderHeader('/settings?tab=security')
    fireEvent.click(screen.getByTestId('page-help-manual'))
    expect(actions.openManual).toHaveBeenCalledWith('settingsSecurity')
  })

  it('open the manual at its top on an address without a section of its own', () => {
    const actions = renderHeader('/somewhere-else')
    fireEvent.click(screen.getByTestId('page-help-manual'))
    expect(actions.openManual).toHaveBeenCalledWith(null)
  })

  it('keep the question mark of the live helper next to the book', () => {
    const actions = renderHeader('/applications')
    const group = screen.getByRole('group', { name: 'Hilfe zu dieser Seite' })
    expect(within(group).getAllByRole('button').map((button) => button.textContent)).toEqual(['Handbuch zu dieser Seite', 'Hinweise zu dieser Seite'])
    fireEvent.click(within(group).getByRole('button', { name: 'Hinweise zu dieser Seite' }))
    expect(actions.showHints).toHaveBeenCalledTimes(1)
  })

  it('carry a hint of their own and use our own tooltip, not the browser title', () => {
    renderHeader('/applications')
    expect(document.querySelector('[data-hint="page-help"]')).not.toBeNull()
    expect(screen.getByTestId('page-help-manual')).not.toHaveAttribute('title')
    fireEvent.pointerEnter(screen.getByTestId('page-help-manual'))
    expect(screen.getByTestId('own-tip')).toHaveTextContent('Handbuch zu dieser Seite')
  })

  it('show nothing where there is no help to give (a page outside the app shell)', () => {
    renderInApp(<PageHelp />)
    expect(screen.queryByRole('group')).toBeNull()
  })
})
