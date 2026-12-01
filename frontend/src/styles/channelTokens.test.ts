import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { describe, expect, it } from 'vitest'
import { contrastRatio, parseThemes } from './contrast'

const css = readFileSync(resolve(import.meta.dirname, 'tokens.css'), 'utf8')
const themes = parseThemes(css)

/** The channel colours live in their own block at the end of tokens.css; read the light and the dark value of each. */
function channelColours(): Record<'light' | 'dark', Record<string, string>> {
  const block = css.slice(css.indexOf('Channel colours'))
  const light = block.slice(block.indexOf(':root'), block.indexOf("[data-theme='dark']"))
  const dark = block.slice(block.indexOf("[data-theme='dark']"))
  const read = (text: string) => Object.fromEntries([...text.matchAll(/--(channel-[\w-]+):\s*(#[0-9a-fA-F]{6});/g)].map((m) => [m[1]!, m[2]!]))
  return { light: read(light), dark: read(dark) }
}

const colours = channelColours()

describe('channel colours', () => {
  it('define the nightly and the beta colour in both themes', () => {
    for (const theme of ['light', 'dark'] as const) {
      expect(Object.keys(colours[theme]).sort()).toEqual(['channel-beta', 'channel-nightly'])
    }
  })

  it.each(['light', 'dark'] as const)('are readable as text on every surface of the %s theme (4.5:1)', (theme) => {
    for (const [name, value] of Object.entries(colours[theme])) {
      for (const surface of ['bg', 'bg-sunken', 'surface', 'surface-2']) {
        const background = themes[theme][surface]!
        expect(contrastRatio(value, background), `${name} on ${surface} (${theme})`).toBeGreaterThanOrEqual(4.5)
      }
    }
  })

  it('differ from each other, so the two channels are told apart', () => {
    for (const theme of ['light', 'dark'] as const) {
      expect(colours[theme]['channel-nightly']).not.toBe(colours[theme]['channel-beta'])
    }
  })
})
