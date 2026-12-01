import { afterEach, describe, expect, it, vi } from 'vitest'
import { languageForTag, storedLanguage } from './index'

// The system language decides the first language: German (any region) gives German, every other language gives English.
describe('first language', () => {
  afterEach(() => {
    vi.unstubAllGlobals()
    localStorage.clear()
  })

  it.each([
    ['de', 'de'],
    ['de-DE', 'de'],
    ['de-AT', 'de'],
    ['de-CH', 'de'],
    ['DE-at', 'de'],
    ['en', 'en'],
    ['en-GB', 'en'],
    ['fr', 'en'],
    ['fr-FR', 'en'],
    ['es', 'en'],
    ['pt-BR', 'en'],
    ['ja', 'en'],
    ['', 'en'],
  ])('%s gives %s', (tag, expected) => {
    expect(languageForTag(tag)).toBe(expected)
  })

  it('has no language tag at all gives English', () => {
    expect(languageForTag(undefined)).toBe('en')
  })

  it.each([
    ['fr', 'en'],
    ['es', 'en'],
    ['pt-BR', 'en'],
    ['de-AT', 'de'],
    ['en', 'en'],
  ])('a browser in %s starts in %s when nothing is stored', (browser, expected) => {
    vi.stubGlobal('navigator', { language: browser })
    expect(storedLanguage()).toBe(expected)
  })

  it('the own choice beats the system language', () => {
    vi.stubGlobal('navigator', { language: 'fr' })
    localStorage.setItem('cv.language', 'de')
    expect(storedLanguage()).toBe('de')
  })
})
