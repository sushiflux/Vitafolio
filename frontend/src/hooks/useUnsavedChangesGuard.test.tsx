import { act, render, screen, waitFor } from '@testing-library/react'
import i18n from 'i18next'
import { createMemoryRouter, RouterProvider, useLocation } from 'react-router'
import { beforeAll, describe, expect, it } from 'vitest'
import '../i18n'
import { ConfirmProvider } from '../components/ui/ConfirmDialog'
import { UnsavedChangesGuard } from './useUnsavedChangesGuard'
import type { LeavesInput } from './useUnsavedChangesGuard'

beforeAll(async () => {
  await i18n.changeLanguage('de')
})

const letterChanged: LeavesInput = (current, next) => new URLSearchParams(current.search).get('letter') !== new URLSearchParams(next.search).get('letter')

function Page({ alsoWhen }: { alsoWhen?: LeavesInput }) {
  const location = useLocation()
  return (
    <ConfirmProvider>
      <UnsavedChangesGuard when alsoWhen={alsoWhen} />
      <p data-testid="at">{location.pathname + location.search}</p>
    </ConfirmProvider>
  )
}

function renderAt(initial: string, alsoWhen?: LeavesInput) {
  const router = createMemoryRouter([{ path: '*', element: <Page alsoWhen={alsoWhen} /> }], { initialEntries: [initial] })
  render(<RouterProvider router={router} />)
  // Navigates like the page does (replace), through the same data router the blocker watches
  return (to: string) => void router.navigate(to, { replace: true })
}

describe('unsaved changes guard inside one path', () => {
  it('lets a change of the query through when the page names no such change', async () => {
    const go = renderAt('/letters?letter=a')
    act(() => go('/letters'))
    await waitFor(() => expect(screen.getByTestId('at')).toHaveTextContent('/letters'))
    expect(screen.queryByRole('alertdialog')).toBeNull()
  })

  it('asks when the page says the change ends the input, and stays when the user keeps it', async () => {
    const go = renderAt('/letters?letter=a', letterChanged)
    act(() => go('/letters'))
    expect(await screen.findByRole('alertdialog')).toBeInTheDocument()
    act(() => screen.getByRole('button', { name: 'Abbrechen' }).click())
    await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull())
    expect(screen.getByTestId('at')).toHaveTextContent('/letters?letter=a')
  })

  it('goes on when the user discards, and does not ask for a change inside the same letter', async () => {
    const go = renderAt('/letters?letter=a', letterChanged)
    act(() => go('/letters?letter=a&editorTab=preview'))
    await waitFor(() => expect(screen.getByTestId('at')).toHaveTextContent('/letters?letter=a&editorTab=preview'))
    expect(screen.queryByRole('alertdialog')).toBeNull()

    act(() => go('/letters?letter=b'))
    await screen.findByRole('alertdialog')
    act(() => screen.getByRole('button', { name: 'Verwerfen' }).click())
    await waitFor(() => expect(screen.getByTestId('at')).toHaveTextContent('/letters?letter=b'))
  })
})
