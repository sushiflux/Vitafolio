import { Icon } from './Icon'
import './CornerAction.css'

/**
 * Class names of the host of a corner action (see CornerAction.css): `corner-host` draws the card (fill, line, radius), the
 * notched variant cuts the top-right corner out for the button. The host must not carry its own border, background or radius.
 * Text in the head of the host that could run under the notch gets `corner-clear`.
 */
export const CORNER_HOST = 'corner-host corner-host-notched'
/** A card or tile that answers the pointer and the focus (the outline takes the accent colour). */
export const CORNER_HOST_INTERACTIVE = `${CORNER_HOST} corner-host-interactive`
/** The panel of a window: the notched host with the theme's shadow following the notch. */
export const CORNER_HOST_FLOATING = `${CORNER_HOST} corner-host-floating`

interface CornerActionProps {
  /** `close` (X) for a window or dialog, `delete` (trash can) for a card, tile or list item; both are filled in the destructive red. */
  kind: 'close' | 'delete'
  /** Accessible name; for a card it names the object ("Anschreiben „Weihnachten“ löschen"). */
  label: string
  onClick: () => void
  disabled?: boolean
  /** Opts the button out of the window's drag handling (a draggable dialog head). */
  noDrag?: boolean
}

/**
 * The corner action: the one action that removes a card or closes a window, as a round-cornered red square in a notch cut out of
 * the top-right corner of its host (see {@link CORNER_HOST}). It sits flush on the top and right outline, keeps the 48 px target
 * and a visible focus ring. That action does not appear a second time in the card's action row. On elements too small for a notch
 * (rows, chips, narrow tiles) a frameless icon button next to its neighbours is used instead.
 */
export function CornerAction({ kind, label, onClick, disabled, noDrag }: CornerActionProps) {
  return (
    <button type="button" className="corner-action" aria-label={label} disabled={disabled} onClick={onClick} data-no-drag={noDrag ? '' : undefined} data-corner-action={kind}>
      <Icon name={kind === 'close' ? 'x' : 'trash'} size={kind === 'close' ? 20 : 18} />
    </button>
  )
}
