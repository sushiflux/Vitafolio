import type { ReactNode } from 'react'
import { useTranslation } from 'react-i18next'
import type { LanguageCode } from '../../api/types'
import { applyLanguage } from '../../i18n'
import { VersionLabel, Wordmark } from '../ui/Brand'
import { Segmented } from '../ui/Segmented'

/**
 * The shell of every page for somebody who is not signed in (sign-in, setup, registration, emergency reset): one column,
 * centred horizontally at every width, on the brand gradient. Top to bottom: the wordmark alone, the claim in one line, the
 * card (frosted glass) with the page's content, and the running version with its channel symbol at the foot. Nothing else - no
 * brand panel, no feature list, no credit line. The column starts at a fixed top offset (.auth-page in index.css), so an error
 * message or a further step only lets the card grow downward and nothing above it moves.
 */
export function AuthLayout({ children }: { children: ReactNode }) {
  const { t } = useTranslation()

  return (
    <div className="auth-page">
      <header className="flex w-full max-w-md flex-col items-center text-center">
        <Wordmark onDark height={40} />
        <p className="mt-3 text-[1.0625rem] leading-snug text-auth-ink-muted">{t('brand.tagline')}</p>
      </header>

      <main className="auth-card mt-8 w-full max-w-md p-6">{children}</main>

      {/* Below the card only the running version with its channel symbol, so the build is visible before anyone signs in. */}
      <footer className="mt-auto pt-10 text-center text-sm text-auth-ink-muted tabular-nums">
        <VersionLabel />
      </footer>
    </div>
  )
}

/** The language switch of the sign-in pages; it sits in the card, to the right of the step heading. */
function LanguageSwitch() {
  const { t, i18n } = useTranslation()
  const language = (i18n.language.startsWith('en') ? 'en' : 'de') as LanguageCode
  return (
    <div className="shrink-0">
      <Segmented
        label={t('common.language')}
        value={language}
        onChange={(next) => void applyLanguage(next)}
        options={[
          { value: 'de', label: 'Deutsch' },
          { value: 'en', label: 'English' },
        ]}
      />
    </div>
  )
}

/** The heading of the step the card shows, with the language switch to its right. Every page of the shell starts with it. */
export function AuthHeading({ children }: { children: ReactNode }) {
  return (
    <div className="flex items-center justify-between gap-4">
      <h1 className="min-w-0 text-[1.5rem] leading-tight">{children}</h1>
      <LanguageSwitch />
    </div>
  )
}
