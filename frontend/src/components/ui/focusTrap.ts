/** What the keyboard can reach by Tab (before the checks of {@link tabbables}). */
export const FOCUSABLE = 'button:not(:disabled), a[href], input:not(:disabled), select:not(:disabled), textarea:not(:disabled), [tabindex]:not([tabindex="-1"])'

/** The element can really take the focus now: it is shown, not inert and not taken out of the tab order. */
function isTabbable(element: HTMLElement): boolean {
  if (element.tabIndex < 0 || element.closest('[inert]')) return false
  // An invisible button ("visibility: hidden", e.g. a control that keeps its room) matches the selector but the browser skips it.
  const style = getComputedStyle(element)
  if (style.visibility === 'hidden' || style.visibility === 'collapse') return false
  for (let node: HTMLElement | null = element; node; node = node.parentElement) {
    if (getComputedStyle(node).display === 'none') return false
  }
  return true
}

/** The elements inside `root` that Tab can reach right now, in document order. */
export function tabbables(root: HTMLElement): HTMLElement[] {
  return Array.from(root.querySelectorAll<HTMLElement>(FOCUSABLE)).filter(isTabbable)
}

interface TabEvent {
  shiftKey: boolean
  preventDefault: () => void
}

/**
 * Keeps Tab and Shift+Tab inside `root`: from the last element it goes to the first and back. The list is read at every key press,
 * so elements that appear or disappear are taken into account. When the focus is on something that is not in the list (the
 * container itself, a scroll area, the page body after the focused element was removed) it moves to the next element of the list
 * in the direction of the key, or wraps around, instead of leaving it to the browser, which would walk out of the container.
 * Returns true when it moved the focus itself.
 */
export function wrapTab(event: TabEvent, root: HTMLElement): boolean {
  const items = tabbables(root)
  const first = items[0]
  const last = items[items.length - 1]
  if (!first || !last) {
    // Nothing to reach: the focus stays on the container.
    event.preventDefault()
    root.focus()
    return true
  }
  const active = document.activeElement as HTMLElement | null
  const at = active ? items.indexOf(active) : -1
  if (at !== -1) {
    if (event.shiftKey && at === 0) {
      event.preventDefault()
      last.focus()
      return true
    }
    if (!event.shiftKey && at === items.length - 1) {
      event.preventDefault()
      first.focus()
      return true
    }
    return false
  }

  // The focus is not on a listed element: take the neighbour in the document order when it is inside, else wrap.
  event.preventDefault()
  let target: HTMLElement
  if (active && active !== root && root.contains(active)) {
    target = event.shiftKey
      ? ([...items].reverse().find((item) => active.compareDocumentPosition(item) & Node.DOCUMENT_POSITION_PRECEDING) ?? last)
      : (items.find((item) => active.compareDocumentPosition(item) & Node.DOCUMENT_POSITION_FOLLOWING) ?? first)
  } else {
    target = event.shiftKey ? last : first
  }
  target.focus()
  return true
}

/** True when the focus is nowhere (page body) or inside `root`: the cases in which a window with a trap owns the Tab key. */
export function ownsFocus(root: HTMLElement): boolean {
  const active = document.activeElement
  return !active || active === document.body || active === document.documentElement || root.contains(active)
}
