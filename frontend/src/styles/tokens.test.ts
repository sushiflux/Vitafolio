import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { describe, expect, it } from 'vitest'
import { contrastRatio, parseThemes } from './contrast'

const css = readFileSync(resolve(import.meta.dirname, 'tokens.css'), 'utf8')
const themes = parseThemes(css)

/** [foreground token, background token, minimum ratio, what it is]. 4.5 for text, 3 for large text and UI parts. */
const PAIRS: [string, string, number, string][] = [
  ['ink', 'bg', 4.5, 'body text on the page'],
  ['ink', 'surface', 4.5, 'body text on a card'],
  ['ink', 'surface-2', 4.5, 'body text on a hovered or striped row'],
  ['ink', 'bg-sunken', 4.5, 'body text on a sunken area'],
  ['ink-muted', 'bg', 4.5, 'secondary text on the page'],
  ['ink-muted', 'surface', 4.5, 'secondary text on a card'],
  ['ink-muted', 'surface-2', 4.5, 'secondary text on a hovered or striped row'],
  ['ink-muted', 'bg-sunken', 4.5, 'secondary text on a sunken area'],
  ['link', 'bg', 4.5, 'link on the page'],
  ['link', 'surface', 4.5, 'link on a card'],
  ['gold-text', 'bg', 4.5, 'small gold text on the page'],
  ['gold-text', 'surface', 4.5, 'small gold text on a card'],
  ['confirm-ink', 'confirm', 4.5, 'confirm button label'],
  ['confirm-ink', 'confirm-hover', 4.5, 'confirm button label (hover)'],
  ['create-ink', 'create', 4.5, 'create button label'],
  ['create-ink', 'create-hover', 4.5, 'create button label (hover)'],
  ['select-ink', 'select-bg', 4.5, 'active tab / filter / navigation entry'],
  ['danger-ink', 'danger', 4.5, 'destructive button label'],
  ['danger-ink', 'danger-hover', 4.5, 'destructive button label (hover)'],
  ['corner-action-ink', 'corner-action-bg', 4.5, 'icon of the corner action (X, trash can)'],
  ['corner-action-ink', 'corner-action-bg-hover', 4.5, 'icon of the corner action (hover)'],
  ['danger', 'surface', 4.5, 'danger text on a card'],
  ['danger', 'bg', 4.5, 'danger text on the page'],
  ['danger-soft-ink', 'danger-soft', 4.5, 'error notice'],
  ['success-soft-ink', 'success-soft', 4.5, 'success notice'],
  ['warning-soft-ink', 'warning-soft', 4.5, 'warning notice'],
  ['info-soft-ink', 'info-soft', 4.5, 'info notice / badge (sent, waiting)'],
  ['highlight-soft-ink', 'highlight-soft', 4.5, 'highlight notice / badge (interview, AI help)'],
  ['success-soft-ink', 'surface', 4.5, 'success text on a card'],
  ['warning-soft-ink', 'surface', 4.5, 'warning text on a card'],
  ['info-soft-ink', 'surface', 4.5, 'info text on a card'],
  ['highlight-soft-ink', 'surface', 4.5, 'highlight text on a card'],
  ['success-soft-ink', 'bg', 4.5, 'success text on the page'],
  ['warning-soft-ink', 'bg', 4.5, 'warning text on the page'],
  ['info-soft-ink', 'bg', 4.5, 'info text on the page'],
  ['highlight-soft-ink', 'bg', 4.5, 'highlight text on the page'],
  ['danger-soft-ink', 'surface', 4.5, 'error text on a card'],
  ['info-soft-ink', 'surface-2', 4.5, 'info text on a hovered row'],
  ['highlight-soft-ink', 'surface-2', 4.5, 'highlight text on a hovered row'],
  ['success-soft-ink', 'surface-2', 4.5, 'success text on a hovered row'],
  ['warning-soft-ink', 'surface-2', 4.5, 'warning text on a hovered row'],
  ['danger-soft-ink', 'surface-2', 4.5, 'error text on a hovered row'],
  // UI parts: borders that identify a control, indicators, focus ring, toggle track and knob.
  ['line-strong', 'surface', 3, 'input border on a card'],
  ['line-strong', 'bg', 3, 'input border on the page'],
  ['focus', 'bg', 3, 'focus ring on the page'],
  ['focus', 'surface', 3, 'focus ring on a card'],
  ['corner-action-bg', 'surface', 3, 'corner action on a card or dialog'],
  ['corner-action-bg', 'surface-2', 3, 'corner action on a hovered card'],
  ['corner-action-bg', 'bg', 3, 'corner action on the page'],
  ['corner-action-bg-hover', 'surface', 3, 'corner action (hover) on a card or dialog'],
  ['corner-action-bg-hover', 'surface-2', 3, 'corner action (hover) on a hovered card'],
  ['indicator', 'surface', 3, 'active tab indicator'],
  ['indicator', 'bg', 3, 'active navigation indicator'],
  ['indicator', 'select-bg', 3, 'straight line under the chosen tab or segment (on its tint)'],
  ['indicator', 'surface-2', 3, 'straight line of a chosen entry on a hovered row'],
  ['indicator', 'bg-sunken', 3, 'straight line on a sunken area'],
  ['link', 'surface-2', 4.5, 'frameless text button or hovered sidebar row on a hovered surface'],
  ['danger', 'surface-2', 4.5, 'delete icon button on a hovered row'],
  ['line-strong', 'surface-2', 3, 'tab bar frame / scrollbar thumb on a hovered or striped surface'],
  ['line-strong', 'bg-sunken', 3, 'scrollbar thumb on a sunken area'],
  ['line-strong', 'select-bg', 3, 'scrollbar thumb over a chosen entry'],
  ['toggle-on', 'surface', 3, 'toggle track "on"'],
  ['toggle-off', 'surface', 3, 'toggle track "off"'],
  ['toggle-on', 'bg', 3, 'toggle track "on" on the page'],
  ['toggle-off', 'bg', 3, 'toggle track "off" on the page'],
  ['toggle-knob', 'toggle-on', 3, 'toggle knob on "on"'],
  ['toggle-knob', 'toggle-off', 3, 'toggle knob on "off"'],
  ['heart', 'surface', 3, 'green heart'],
  ['heart', 'bg', 3, 'green heart on the page'],
]

describe.each(['light', 'dark'] as const)('contrast of the %s theme', (theme) => {
  const tokens = themes[theme]
  it.each(PAIRS)('%s on %s needs %s:1 (%s)', (foreground, background, minimum) => {
    const fg = tokens[foreground]
    const bg = tokens[background]
    expect(fg, `token --${foreground} missing in ${theme}`).toBeDefined()
    expect(bg, `token --${background} missing in ${theme}`).toBeDefined()
    expect(contrastRatio(fg!, bg!)).toBeGreaterThanOrEqual(minimum)
  })
})

describe.each(['light', 'dark'] as const)('the selection line of the %s theme', (theme) => {
  it('is the primary blue of the confirm button and not the gold of "create"', () => {
    const tokens = themes[theme]
    expect(tokens.indicator).toBe(tokens.confirm)
    expect(tokens.indicator).not.toBe(tokens.create)
  })
})

/** Mixes `over` (#rrggbb or `rgb(r g b / a)`) onto the opaque #rrggbb `under`; `alpha` overrides the colour's own alpha. */
function blend(over: string, under: string, alpha?: number): string {
  const rgb = /^rgb\((\d+) (\d+) (\d+)(?: \/ ([\d.]+))?\)$/.exec(over)
  const parts = rgb ? [Number(rgb[1]), Number(rgb[2]), Number(rgb[3])] : [1, 3, 5].map((i) => parseInt(over.slice(i, i + 2), 16))
  const a = alpha ?? (rgb?.[4] ? Number(rgb[4]) : 1)
  const base = [1, 3, 5].map((i) => parseInt(under.slice(i, i + 2), 16))
  return '#' + parts.map((c, i) => Math.round(c * a + base[i]! * (1 - a)).toString(16).padStart(2, '0')).join('')
}

describe('the sign-in pages on the brand gradient', () => {
  const auth = Object.fromEntries([...css.matchAll(/--auth-([\w-]+):\s*([^;]+);/g)].map((m) => [m[1]!, m[2]!.trim()]))
  // The gradient is the same in both themes. Its brightest points are a glow over the lighter end colour (the two glows sit in
  // opposite corners and never overlap at full strength).
  const brightest = [blend(auth['glow-blue']!, auth['bg-to']!), blend(auth['glow-gold']!, auth['bg-to']!)]

  it.each(brightest)('the text on the gradient keeps 4.5:1 at its brightest point %s', (backdrop) => {
    expect(contrastRatio(auth['ink']!, backdrop)).toBeGreaterThanOrEqual(4.5)
    expect(contrastRatio(auth['ink-muted']!, backdrop)).toBeGreaterThanOrEqual(4.5)
  })

  // The card is the theme's surface at 88 % over the gradient (index.css, .auth-card): the theme's ink must stay readable on it
  // over the brightest and the darkest point of the gradient.
  describe.each(['light', 'dark'] as const)('the frosted card in the %s theme', (theme) => {
    const tokens = themes[theme]
    it.each([...brightest, auth['bg-from']!])('keeps the ink readable over %s', (backdrop) => {
      const card = blend(tokens.surface!, backdrop, 0.88)
      expect(contrastRatio(tokens.ink!, card)).toBeGreaterThanOrEqual(4.5)
      expect(contrastRatio(tokens['ink-muted']!, card)).toBeGreaterThanOrEqual(4.5)
      expect(contrastRatio(tokens.link!, card)).toBeGreaterThanOrEqual(4.5)
      expect(contrastRatio(tokens.danger!, card)).toBeGreaterThanOrEqual(4.5)
    })
  })
})
