import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { describe, expect, it } from 'vitest'
// The same function the build of the HTML manual uses (scripts/handbook-html.ts): the ids checked here are the ids that are shipped.
import { headingIds, headingSlug, headingTexts } from '../../../../scripts/handbook-anchors'
import { MANUAL_ANCHORS, manualAnchorFor, manualKeyOf } from './anchors'
import type { ManualKey } from './anchors'

const root = resolve(import.meta.dirname, '..', '..', '..', '..')
const SOURCES = {
  de: resolve(root, 'docs', 'handbuch', 'de', 'HANDBUCH.md'),
  en: resolve(root, 'docs', 'handbuch', 'en', 'HANDBOOK.md'),
} as const

/** The headings of one manual: id, text and the section number in front of the text ("8.6"), if there is one. */
function headingsOf(language: 'de' | 'en') {
  const markdown = readFileSync(SOURCES[language], 'utf8')
  const ids = headingIds(markdown)
  return headingTexts(markdown).map((text, index) => ({ id: ids[index]!, text, number: /^(\d+(?:\.\d+)*)\s/.exec(text)?.[1] ?? null }))
}

const KEYS = Object.keys(MANUAL_ANCHORS) as ManualKey[]

describe('the anchors of the manual', () => {
  it('make ids from the words of a heading, without the number in front of it', () => {
    expect(headingSlug('8.6 Vorschau, Design und Export')).toBe('vorschau-design-und-export')
    expect(headingSlug('14 App-Administration')).toBe('app-administration')
    expect(headingSlug('16.5 „Was ist neu“')).toBe('was-ist-neu')
    expect(headingSlug('Über Straße & Größe')).toBe('uber-strasse-grosse')
    expect(headingSlug('???')).toBe('abschnitt')
  })

  it('number a repeated heading instead of repeating its id, and ignore headings inside code', () => {
    const markdown = ['---', 'title: x', '---', '# 1 Setup', '## Setup', '```', '# not a heading', '```', '## 1.2 Setup'].join('\n')
    expect(headingIds(markdown)).toEqual(['setup', 'setup-2', 'setup-3'])
  })

  describe.each(['de', 'en'] as const)('in the %s manual', (language) => {
    const headings = headingsOf(language)
    const ids = new Set(headings.map((heading) => heading.id))

    it('every heading has a unique id', () => {
      expect(ids.size).toBe(headings.length)
    })

    it.each(KEYS)('%s points at a heading that exists', (key) => {
      const anchor = MANUAL_ANCHORS[key][language]
      expect(ids.has(anchor), `"#${anchor}" is not a heading of the ${language} manual (renamed or removed?)`).toBe(true)
    })
  })

  // The headings are translated, so a rename in one language could leave the id pointing at another section there: the section
  // number in front of the heading has to be the same in both manuals.
  it.each(KEYS)('%s means the same section in both languages', (key) => {
    const find = (language: 'de' | 'en') => headingsOf(language).find((heading) => heading.id === MANUAL_ANCHORS[key][language])
    const de = find('de')
    const en = find('en')
    expect(de, `the German heading of ${key}`).toBeDefined()
    expect(en, `the English heading of ${key}`).toBeDefined()
    expect(en!.number).toBe(de!.number)
  })
})

describe('the page to manual mapping', () => {
  const CASES: [string, string, ManualKey][] = [
    ['/', '', 'overview'],
    ['/profile', '', 'profilePersonal'],
    ['/profile', '?tab=personal', 'profilePersonal'],
    ['/profile', '?tab=experiences', 'profileEntries'],
    ['/profile', '?tab=educations', 'profileEntries'],
    ['/profile', '?tab=skills', 'profileEntries'],
    ['/profile', '?tab=languages', 'profileEntries'],
    ['/profile', '?tab=certificates', 'profileEntries'],
    ['/profile', '?tab=interests', 'profileEntries'],
    ['/profile', '?tab=customSections', 'profileEntries'],
    ['/profile', '?tab=preview', 'profilePreview'],
    ['/profile', '?tab=nonsense', 'profilePersonal'],
    ['/profile', '?tab=preview&view=wizard', 'profileWizard'],
    ['/cover-letters', '', 'coverLetters'],
    ['/cover-letters', '?letter=abc', 'coverLetterEditor'],
    ['/applications', '', 'applications'],
    ['/applications', '?view=list&application=7', 'applications'],
    ['/export', '', 'exportApplications'],
    ['/export', '?tab=cv', 'exportCv'],
    ['/guide', '', 'guide'],
    ['/guide', '?view=wizard', 'guideQuestions'],
    ['/guide', '?view=overview', 'guideSituations'],
    ['/settings', '', 'settingsAppearance'],
    ['/settings', '?tab=security', 'settingsSecurity'],
    ['/admin', '', 'adminUsers'],
    ['/admin', '?tab=settings', 'adminSettings'],
    ['/admin', '?tab=updates', 'adminUpdates'],
    ['/admin', '?tab=activity', 'adminActivity'],
    ['/admin', '?tab=backups', 'adminBackups'],
    ['/about', '', 'about'],
  ]

  it.each(CASES)('%s%s opens the section %s', (path, search, key) => {
    expect(manualKeyOf(path, search)).toBe(key)
  })

  it('has a case for every entry of the table, so none of them is dead', () => {
    expect(new Set(CASES.map(([, , key]) => key))).toEqual(new Set(KEYS))
  })

  it('answers in the language of the manual and gives no anchor to an address without a page of its own', () => {
    expect(manualAnchorFor('/admin', '?tab=backups', 'de')).toBe('datensicherung')
    expect(manualAnchorFor('/admin', '?tab=backups', 'en')).toBe('backups')
    expect(manualAnchorFor('/error/404', '', 'de')).toBeUndefined()
    expect(manualAnchorFor('/does-not-exist', '', 'en')).toBeUndefined()
  })
})
