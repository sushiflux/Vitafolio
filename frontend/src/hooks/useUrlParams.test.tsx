import { act, render, renderHook, screen } from '@testing-library/react'
import { useEffect } from 'react'
import type { ReactNode } from 'react'
import { MemoryRouter, useLocation } from 'react-router'
import { describe, expect, it } from 'vitest'
import { useUrlParams } from './useUrlParams'

function Address() {
  return <span data-testid="address">{useLocation().search}</span>
}

describe('useUrlParams', () => {
  it('changes several parameters in one step and removes one with null', () => {
    const wrapper = ({ children }: { children: ReactNode }) => <MemoryRouter initialEntries={['/?letter=a&tab=x']}>{children}</MemoryRouter>
    const { result } = renderHook(() => useUrlParams(), { wrapper })
    act(() => result.current.update({ letter: null, view: 'list' }))
    expect(result.current.params.get('letter')).toBeNull()
    expect(result.current.params.get('tab')).toBe('x')
    expect(result.current.params.get('view')).toBe('list')
  })

  it('does nothing after the page is gone, so a late answer cannot write into the next page address', () => {
    const held: { update: ReturnType<typeof useUrlParams>['update'] } = { update: () => undefined }
    function Page() {
      const { update } = useUrlParams()
      useEffect(() => {
        held.update = update
      })
      return null
    }
    const { rerender } = render(
      <MemoryRouter initialEntries={['/?q=keep']}>
        <Page />
        <Address />
      </MemoryRouter>,
    )
    // The page unmounts (the user went to another one) while the address stays with the router.
    rerender(
      <MemoryRouter initialEntries={['/?q=keep']}>
        <Address />
      </MemoryRouter>,
    )
    act(() => held.update({ letter: null, q: 'late' }))
    expect(screen.getByTestId('address')).toHaveTextContent('?q=keep')
  })
})
