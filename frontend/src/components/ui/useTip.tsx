import { useCallback, useEffect, useMemo, useState } from 'react'
import type { FocusEvent, PointerEvent, ReactNode } from 'react'
import { createPortal } from 'react-dom'
import type { TipHandlers } from './Segmented'

/** The widest the tooltip gets (the .own-tip class says the same in rem) and the gap kept to the window edge, in px. */
const TIP_WIDTH = 320
const EDGE = 8

interface Shown {
  text: string
  top: number
  left: number
}

/**
 * The app's own tooltip for a control that cannot explain itself (a locked choice and its reason): a panel below the element,
 * shown on pointer hover and on keyboard focus, hidden again on leave, blur, Escape and scrolling - never the browser's `title`.
 * The element keeps its accessible description itself (aria-describedby), so the tooltip is hidden from screen readers.
 *
 * `tip(text)` gives the handlers for one element, `node` has to be rendered once by the caller (it is a portal into the body, so
 * no dialog or scroll area can clip it).
 */
export function useTip(): { tip: (text: string) => TipHandlers; node: ReactNode } {
  const [shown, setShown] = useState<Shown | null>(null)
  const hide = useCallback(() => setShown(null), [])

  useEffect(() => {
    if (!shown) return
    const onKey = (event: KeyboardEvent) => {
      if (event.key === 'Escape') hide()
    }
    document.addEventListener('keydown', onKey)
    window.addEventListener('scroll', hide, true)
    return () => {
      document.removeEventListener('keydown', onKey)
      window.removeEventListener('scroll', hide, true)
    }
  }, [shown, hide])

  const tip = useMemo(() => {
    const show = (element: HTMLElement, text: string) => {
      const box = element.getBoundingClientRect()
      const left = Math.max(EDGE, Math.min(box.left, window.innerWidth - TIP_WIDTH - EDGE))
      setShown({ text, top: box.bottom + 6, left })
    }
    return (text: string): TipHandlers => ({
      onPointerEnter: (event: PointerEvent<HTMLElement>) => show(event.currentTarget, text),
      onPointerLeave: hide,
      onFocus: (event: FocusEvent<HTMLElement>) => {
        if (event.currentTarget.matches(':focus-visible')) show(event.currentTarget, text)
      },
      onBlur: hide,
    })
  }, [hide])

  const node = shown
    ? createPortal(
        <div className="own-tip" style={{ top: shown.top, left: shown.left }} aria-hidden="true" data-testid="own-tip">
          {shown.text}
        </div>,
        document.body,
      )
    : null

  return { tip, node }
}
