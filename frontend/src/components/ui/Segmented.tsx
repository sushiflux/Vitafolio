import type { FocusEventHandler, KeyboardEvent, PointerEventHandler } from 'react'
import { Icon } from './Icon'
import type { IconName } from './Icon'
import { useFitInRow } from './useFitInRow'
import { useTip } from './useTip'

interface Option<T extends string> {
  value: T
  label: string
  icon?: IconName
  /** The option is visible but cannot be chosen. Give a `reason`: it shows in the app's own tooltip and is read out. */
  disabled?: boolean
  /** Why the option is locked (own tooltip on hover and focus, aria-description for screen readers). */
  reason?: string
}

/** Handlers that show an own tooltip for an icon-only option (the sidebar's rail); without them the label is the browser's title. */
export interface TipHandlers {
  onPointerEnter?: PointerEventHandler<HTMLElement>
  onPointerLeave?: PointerEventHandler<HTMLElement>
  onFocus?: FocusEventHandler<HTMLElement>
  onBlur?: FocusEventHandler<HTMLElement>
}

interface SegmentedProps<T extends string> {
  options: readonly Option<T>[]
  value: T
  onChange: (value: T) => void
  label: string
  /** Icons only (the label stays as the accessible name and tooltip), segments share the full width. */
  compact?: boolean
  disabled?: boolean
  /** Own tooltip for the icon-only options of a compact bar. */
  tip?: (label: string) => TipHandlers
}

/**
 * A short single-choice control (theme, language): one connected thin bar in one row, the chosen segment tinted with a straight
 * line under its label. When the options do not fit at full length it becomes a connected vertical list (useFitInRow). It
 * behaves like a native radio group: Tab reaches only the chosen segment, the arrow keys move the choice (and the focus) to the
 * neighbour, wrapping around. A locked option stays visible (aria-disabled, so it keeps hover and focus for its reason in our own
 * tooltip) but the arrow keys skip it and a click does nothing.
 */
export function Segmented<T extends string>({ options, value, onChange, label, compact = false, disabled = false, tip }: SegmentedProps<T>) {
  const group = useFitInRow<HTMLDivElement>(options.map((option) => option.label).join('|'))
  const reasonTip = useTip()

  const handleKeyDown = (event: KeyboardEvent<HTMLDivElement>) => {
    const step = event.key === 'ArrowRight' || event.key === 'ArrowDown' ? 1 : event.key === 'ArrowLeft' || event.key === 'ArrowUp' ? -1 : 0
    if (step === 0 || disabled) return
    event.preventDefault()
    const index = options.findIndex((option) => option.value === value)
    // The next option that can be chosen, wrapping around (locked ones are skipped).
    let nextIndex = index
    for (let tries = 0; tries < options.length; tries += 1) {
      nextIndex = (nextIndex + step + options.length) % options.length
      if (!options[nextIndex]?.disabled) break
    }
    const next = options[nextIndex]
    if (!next || next.disabled || nextIndex === index) return
    onChange(next.value)
    // The newly chosen segment takes the focus along; it exists already, only its tab stop changes.
    group.current?.querySelectorAll<HTMLElement>('[role="radio"]')[nextIndex]?.focus()
  }

  return (
    <>
      <div
        ref={group}
        role="radiogroup"
        aria-label={label}
        onKeyDown={handleKeyDown}
        className="choice-bar"
        data-inline={compact ? undefined : 'true'}
        data-compact={compact ? 'true' : undefined}
      >
        {options.map((option) => {
          const selected = option.value === value
          const locked = option.disabled === true
          // A locked option with a reason can be reached by Tab, so the reason is available without a pointer.
          const handlers = locked && option.reason ? reasonTip.tip(option.reason) : compact && tip ? tip(option.label) : {}
          return (
            <button
              key={option.value}
              type="button"
              role="radio"
              tabIndex={selected || (locked && option.reason) ? 0 : -1}
              aria-checked={selected}
              aria-label={compact ? option.label : undefined}
              aria-disabled={locked ? true : undefined}
              aria-description={locked ? option.reason : undefined}
              title={compact && !tip && !locked ? option.label : undefined}
              disabled={disabled}
              onClick={() => {
                if (!locked) onChange(option.value)
              }}
              className="choice"
              {...handlers}
            >
              {option.icon && <Icon name={option.icon} size={16} />}
              {!compact && option.label}
            </button>
          )
        })}
      </div>
      {reasonTip.node}
    </>
  )
}
