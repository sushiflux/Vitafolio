import { fireEvent, render, screen, within } from '@testing-library/react'
import i18n from 'i18next'
import { useState } from 'react'
import { beforeAll, describe, expect, it } from 'vitest'
import '../../i18n'
import { Dialog } from './Dialog'

beforeAll(async () => {
  await i18n.changeLanguage('de')
})

/** Presses Tab (or Shift+Tab) on the element that has the focus; true when nothing prevented it (the browser would move on by itself). */
function press(shift = false): boolean {
  return fireEvent.keyDown(document.activeElement ?? document.body, { key: 'Tab', shiftKey: shift })
}

describe('the focus trap of the dialog', () => {
  it('wraps Shift+Tab on the first reachable element, although an invisible button comes before it in the markup', () => {
    render(
      <Dialog open onClose={() => undefined} title="Fenster" hideCloseButton>
        {/* Like the "reset position" button of a window that was not moved: it keeps its room but no key reaches it */}
        <button style={{ visibility: 'hidden' }}>unsichtbar</button>
        <button>eins</button>
        <button>zwei</button>
      </Dialog>,
    )
    expect(screen.getByRole('button', { name: 'eins' })).toHaveFocus()
    expect(press(true)).toBe(false)
    expect(screen.getByRole('button', { name: 'zwei' })).toHaveFocus()
    expect(press(false)).toBe(false)
    expect(screen.getByRole('button', { name: 'eins' })).toHaveFocus()
  })

  it('skips what the browser skips: hidden, disabled, inert and tabindex -1', () => {
    render(
      <Dialog open onClose={() => undefined} title="Fenster" hideCloseButton>
        <button disabled>gesperrt</button>
        <div style={{ display: 'none' }}>
          <button>weg</button>
        </div>
        <button tabIndex={-1}>nur per Maus</button>
        <button>eins</button>
        <button>zwei</button>
        <button style={{ visibility: 'hidden' }}>unsichtbar</button>
      </Dialog>,
    )
    expect(press(false)).toBe(true) // eins -> zwei is left to the browser
    screen.getByRole('button', { name: 'zwei' }).focus()
    expect(press(false)).toBe(false)
    expect(screen.getByRole('button', { name: 'eins' })).toHaveFocus()
  })

  it('takes the focus from the dialog window itself to the first or the last element', () => {
    render(
      <Dialog open onClose={() => undefined} title="Fenster" hideCloseButton>
        <button>eins</button>
        <button>zwei</button>
      </Dialog>,
    )
    const panel = screen.getByRole('dialog')
    panel.focus()
    expect(panel).toHaveFocus()
    expect(press(true)).toBe(false)
    expect(screen.getByRole('button', { name: 'zwei' })).toHaveFocus()
    panel.focus()
    expect(press(false)).toBe(false)
    expect(screen.getByRole('button', { name: 'eins' })).toHaveFocus()
  })

  it('goes on from a scroll area inside the dialog to the next element in the key direction', () => {
    render(
      <Dialog open onClose={() => undefined} title="Fenster" hideCloseButton>
        <button>eins</button>
        <div tabIndex={-1} data-testid="scroller">
          text
        </div>
        <button>zwei</button>
        <button>drei</button>
      </Dialog>,
    )
    screen.getByTestId('scroller').focus()
    expect(press(false)).toBe(false)
    expect(screen.getByRole('button', { name: 'zwei' })).toHaveFocus()
    screen.getByTestId('scroller').focus()
    expect(press(true)).toBe(false)
    expect(screen.getByRole('button', { name: 'eins' })).toHaveFocus()
  })

  it('brings the focus back when the focused element vanished and the page body has it', () => {
    function Toggle() {
      const [shown, setShown] = useState(true)
      return (
        <Dialog open onClose={() => undefined} title="Fenster" hideCloseButton>
          {shown && <button onClick={() => setShown(false)}>weg damit</button>}
          <button>bleibt</button>
        </Dialog>
      )
    }
    render(<Toggle />)
    const vanishing = screen.getByRole('button', { name: 'weg damit' })
    expect(vanishing).toHaveFocus()
    fireEvent.click(vanishing)
    expect(screen.queryByRole('button', { name: 'weg damit' })).toBeNull()
    expect(document.body).toHaveFocus()
    // The key goes to the body, not to the dialog: the trap still has to catch it
    expect(press(true)).toBe(false)
    expect(screen.getByRole('button', { name: 'bleibt' })).toHaveFocus()
  })

  it('keeps the focus on the window when there is nothing to reach', () => {
    render(
      <Dialog open onClose={() => undefined} title="Fenster" hideCloseButton>
        <p>nur Text</p>
      </Dialog>,
    )
    const panel = screen.getByRole('dialog')
    panel.focus()
    expect(press(false)).toBe(false)
    expect(panel).toHaveFocus()
    expect(press(true)).toBe(false)
    expect(panel).toHaveFocus()
  })

  it('wraps inside a dialog with a close button, and only the dialog opened last traps', () => {
    function Stack() {
      const [innerOpen, setInnerOpen] = useState(false)
      return (
        <Dialog open onClose={() => undefined} title="Außen">
          <button onClick={() => setInnerOpen(true)}>außen eins</button>
          <Dialog open={innerOpen} onClose={() => undefined} title="Innen">
            <button>innen eins</button>
            <button>innen zwei</button>
          </Dialog>
        </Dialog>
      )
    }
    render(<Stack />)
    fireEvent.click(screen.getByRole('button', { name: 'außen eins' }))
    const inner = screen.getByRole('dialog', { name: 'Innen' })
    // The close button of the inner window is its first element
    expect(within(inner).getByRole('button', { name: 'Schließen' })).toHaveFocus()
    expect(press(true)).toBe(false)
    // The last element of the inner dialog is its own: the focus never went to the outer one
    expect(inner.contains(document.activeElement)).toBe(true)
    expect(screen.getByRole('button', { name: 'innen zwei' })).toHaveFocus()
  })

  it('leaves a window of its own on top (focus outside the dialog) alone', () => {
    render(
      <>
        <Dialog open onClose={() => undefined} title="Fenster" hideCloseButton>
          <button>eins</button>
        </Dialog>
        <button>darüber</button>
      </>,
    )
    screen.getByRole('button', { name: 'darüber' }).focus()
    expect(press(false)).toBe(true)
    expect(screen.getByRole('button', { name: 'darüber' })).toHaveFocus()
  })
})
