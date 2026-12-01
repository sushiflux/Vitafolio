import type { LanguageCode } from '../../api/types'

/**
 * The address of the manual to read in the app (the server's HTML page, see AboutController): in the language, in the colours of the
 * app's current theme, opened at a section when an anchor is given (the id of its heading, see anchors.ts).
 */
export function handbookHtmlUrl(language: LanguageCode, theme: 'light' | 'dark', anchor?: string): string {
  const url = `/api/docs/handbook/html?lang=${encodeURIComponent(language)}&theme=${theme}`
  return anchor ? `${url}#${encodeURIComponent(anchor)}` : url
}
