import type { LanguageCode } from '../../api/types'

/**
 * Where in the manual each page of the app is explained. The manual (HTML, see scripts/handbook-html.ts) gives every heading an id
 * made from its text, without the number in front ("8.6 Vorschau, Design und Export" is "vorschau-design-und-export"), and the
 * help icon of a page opens the manual at that id. One entry per page or tab, with the id in each shipped language, because the
 * headings are translated. anchors.test.ts checks every id against the Markdown sources of both manuals, so a renamed or removed
 * heading fails the build instead of sending the reader to the top.
 */
export interface ManualAnchor {
  de: string
  en: string
}

export const MANUAL_ANCHORS = {
  // The main window and the overview
  overview: { de: 'das-hauptfenster-und-die-navigation', en: 'the-main-window-and-navigation' },
  // The master profile: its sections (the sidebar tree) and the assistant mode
  profilePersonal: { de: 'personliche-daten-und-foto', en: 'personal-details-and-photo' },
  profileEntries: { de: 'stationen-ausbildung-und-andere-eintrage', en: 'positions-education-and-other-entries' },
  profileWizard: { de: 'der-assistenten-modus', en: 'wizard-mode' },
  profilePreview: { de: 'vorschau-design-und-export', en: 'preview-design-and-export' },
  // Cover letters, applications, export
  coverLetters: { de: 'anschreiben', en: 'cover-letters' },
  coverLetterEditor: { de: 'die-felder', en: 'the-fields' },
  applications: { de: 'die-ubersicht-kanban-board-und-liste', en: 'the-overview-kanban-board-and-list' },
  exportApplications: { de: 'der-reiter-bewerbungen', en: 'the-tab-applications' },
  exportCv: { de: 'der-reiter-nur-lebenslauf', en: 'the-tab-cv-only' },
  // The guide
  guide: { de: 'der-ratgeber-in-der-app', en: 'the-guide-in-the-app' },
  guideQuestions: { de: 'die-fragen', en: 'the-questions' },
  guideSituations: { de: 'alle-situationen', en: 'all-situations' },
  // Settings (own options) and App-Administration
  settingsAppearance: { de: 'aussehen-sprache-und-datumsformat', en: 'look-language-and-date-format' },
  settingsSecurity: { de: 'ihr-konto-schutzen', en: 'protecting-your-account' },
  adminUsers: { de: 'benutzer', en: 'users' },
  adminSettings: { de: 'einstellungen-zugang-und-ki', en: 'settings-access-and-ai' },
  adminUpdates: { de: 'updates-und-neuigkeiten', en: 'updates-and-news' },
  adminActivity: { de: 'das-aktivitatsprotokoll', en: 'the-activity-log' },
  adminBackups: { de: 'datensicherung', en: 'backups' },
  // The About page
  about: { de: 'uber-vitafolio-version-lizenz-und-quellcode', en: 'about-vitafolio-version-licence-and-source-code' },
} as const satisfies Record<string, ManualAnchor>

export type ManualKey = keyof typeof MANUAL_ANCHORS

/** The tab of the page as the page itself reads it: the first tab is the one a missing or unknown "?tab=" falls back to. */
function tabOf(params: URLSearchParams, allowed: readonly string[]): string {
  const requested = params.get('tab')
  return allowed.find((tab) => tab === requested) ?? allowed[0]!
}

/**
 * The manual entry for the page the reader is on, from the address (route and tab, in the same terms as the pages read them), or
 * null for an address that has no page of its own (an error page).
 */
export function manualKeyOf(pathname: string, search: string): ManualKey | null {
  const params = new URLSearchParams(search)
  switch (pathname) {
    case '/':
      return 'overview'
    case '/profile': {
      if (params.get('view') === 'wizard') return 'profileWizard'
      switch (tabOf(params, ['personal', 'experiences', 'educations', 'skills', 'languages', 'certificates', 'interests', 'customSections', 'preview'])) {
        case 'personal':
          return 'profilePersonal'
        case 'preview':
          return 'profilePreview'
        default:
          return 'profileEntries'
      }
    }
    case '/cover-letters':
      return params.get('letter') ? 'coverLetterEditor' : 'coverLetters'
    case '/applications':
      return 'applications'
    case '/export':
      return tabOf(params, ['applications', 'cv']) === 'cv' ? 'exportCv' : 'exportApplications'
    case '/guide': {
      const view = params.get('view')
      return view === 'wizard' ? 'guideQuestions' : view === 'overview' ? 'guideSituations' : 'guide'
    }
    case '/settings':
      return tabOf(params, ['appearance', 'security']) === 'security' ? 'settingsSecurity' : 'settingsAppearance'
    case '/admin':
      switch (tabOf(params, ['users', 'settings', 'updates', 'activity', 'backups'])) {
        case 'settings':
          return 'adminSettings'
        case 'updates':
          return 'adminUpdates'
        case 'activity':
          return 'adminActivity'
        case 'backups':
          return 'adminBackups'
        default:
          return 'adminUsers'
      }
    case '/about':
      return 'about'
    default:
      return null
  }
}

/** The anchor id in the manual of this language for the page at this address, or undefined (the manual then opens at its top). */
export function manualAnchorFor(pathname: string, search: string, language: LanguageCode): string | undefined {
  const key = manualKeyOf(pathname, search)
  return key ? MANUAL_ANCHORS[key][language] : undefined
}
