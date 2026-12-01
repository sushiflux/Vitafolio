import { useQuery } from '@tanstack/react-query'
import type { ReactNode } from 'react'
import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { docsApi } from '../../api/endpoints'
import type { LanguageCode } from '../../api/types'
import { branding } from '../../branding'
import { Button } from '../../components/ui/Button'
import { Dialog } from '../../components/ui/Dialog'
import { EmptyState } from '../../components/ui/EmptyState'
import { useErrorDialog } from '../../components/ui/ErrorDialog'
import { Icon } from '../../components/ui/Icon'
import { ErrorNotice } from '../../components/ui/Notice'
import { Segmented } from '../../components/ui/Segmented'
import { useAbout } from '../../hooks/useAbout'
import { useTheme } from '../../theme/ThemeProvider'
import { MANUAL_ANCHORS } from './anchors'
import type { ManualKey } from './anchors'
import { handbookHtmlUrl } from './handbookUrl'

interface HandbookViewerProps {
  open: boolean
  onClose: () => void
  /** The page the reader comes from: the manual opens at its section. Null (or none) = at the top. */
  pageKey?: ManualKey | null
}

/** Hands a downloaded file to the browser or the program window as a save action; the object URL is released again afterwards. */
function saveBlob(blob: Blob, fileName: string): void {
  const url = URL.createObjectURL(blob)
  const link = document.createElement('a')
  link.href = url
  link.download = fileName
  document.body.append(link)
  link.click()
  link.remove()
  window.setTimeout(() => URL.revokeObjectURL(url), 1000)
}

/**
 * Lets the frame load only after one authenticated call through the API client went through: the frame fetches its page itself and
 * cannot refresh an expired session, so after a long idle time it would show the raw 401 answer. The call refreshes the session
 * (the client does that on "auth.expired"); a failure is shown in full instead of a frame with an error text in it. Mounted only
 * while the dialog is open, and keyed by the frame's address, so every opening and every new address (language, theme, section) passes
 * the check again: the dialog can stay open for longer than the session lives.
 */
function SessionGate({ address, children }: { address: string; children: ReactNode }) {
  const { t } = useTranslation()
  const session = useQuery({
    queryKey: ['handbook', 'session', address],
    queryFn: ({ signal }) => docsApi.keepSession(signal).then(() => true),
    staleTime: 0,
    gcTime: 0,
    retry: false,
    refetchOnWindowFocus: false,
    refetchOnReconnect: false,
  })
  if (session.isError) return <ErrorNotice error={session.error} title={t('handbook.loadFailed')} />
  if (!session.isSuccess) {
    return (
      <div className="flex h-[calc(90vh-12rem)] min-h-[420px] items-center justify-center gap-2 text-ink-muted" role="status">
        <Icon name="loader" size={22} className="animate-spin" />
        <span>{t('handbook.loading')}</span>
      </div>
    )
  }
  return <>{children}</>
}

/**
 * The manual inside the app: the HTML manual of the server in a frame, in the language of the interface unless the reader switches,
 * in the colours of the app, opened at the section of the page the reader comes from. It is the same text as the PDF, which stays
 * available as a download. The frame is sandboxed (no scripts) and the server sends the page with a policy of its own; it works
 * offline, because the manual is part of the program. A build without the manual says so plainly instead of showing an error.
 */
export function HandbookViewer({ open, onClose, pageKey = null }: HandbookViewerProps) {
  const { t, i18n } = useTranslation()
  const about = useAbout()
  const { resolved: theme } = useTheme()
  const showError = useErrorDialog()
  const uiLanguage: LanguageCode = i18n.language.startsWith('en') ? 'en' : 'de'
  // Where the reader switched to; null = follow the interface language.
  const [chosen, setChosen] = useState<LanguageCode | null>(null)
  const available = about.data?.handbook
  // A build that has the manual only in the other language shows that one instead of nothing
  const other: LanguageCode = uiLanguage === 'de' ? 'en' : 'de'
  const language = chosen ?? (available && !available[uiLanguage] && available[other] ? other : uiLanguage)
  const [downloading, setDownloading] = useState(false)
  // The address the frame has finished loading (the spinner shows until it matches the one asked for)
  const [loadedSrc, setLoadedSrc] = useState<string | null>(null)

  const missing = available !== undefined && !available[language]
  const both = available !== undefined && available.de && available.en
  const pdfAvailable = about.data?.handbookPdf[language] === true

  const src = handbookHtmlUrl(language, theme, pageKey ? MANUAL_ANCHORS[pageKey][language] : undefined)
  const fileName = `${branding.name}-${language === 'en' ? 'Handbook' : 'Handbuch'}.pdf`

  const downloadPdf = async () => {
    setDownloading(true)
    try {
      saveBlob(await docsApi.handbookPdf(language), fileName)
    } catch (error) {
      showError(error, t('handbook.downloadFailed'))
    } finally {
      setDownloading(false)
    }
  }

  let body
  if (about.isPending) {
    body = (
      <div className="flex h-[calc(90vh-12rem)] min-h-[420px] items-center justify-center gap-2 text-ink-muted" role="status">
        <Icon name="loader" size={22} className="animate-spin" />
        <span>{t('common.loading')}</span>
      </div>
    )
  } else if (about.isError) {
    body = <ErrorNotice error={about.error} title={t('handbook.loadFailed')} />
  } else if (missing) {
    body = <EmptyState icon="book" title={t('handbook.notAvailableTitle')} text={t('handbook.notAvailableText')} />
  } else {
    body = (
      <SessionGate address={src}>
        <div className="relative h-[calc(90vh-12rem)] min-h-[420px] w-full overflow-hidden rounded-md border border-line bg-surface" aria-busy={loadedSrc !== src}>
          {/* Remounted for every address (language, theme, section): an old page never stays behind a new request. */}
          <iframe
            key={src}
            src={src}
            title={t('handbook.frame')}
            sandbox="allow-popups allow-popups-to-escape-sandbox"
            referrerPolicy="no-referrer"
            onLoad={() => setLoadedSrc(src)}
            data-testid="handbook-frame"
            className="h-full w-full border-0 bg-surface"
          />
          {loadedSrc !== src && (
            <div className="absolute inset-0 flex items-center justify-center gap-2 bg-surface text-ink-muted" role="status">
              <Icon name="loader" size={22} className="animate-spin" />
              <span>{t('handbook.loading')}</span>
            </div>
          )}
        </div>
      </SessionGate>
    )
  }

  return (
    <Dialog
      open={open}
      onClose={onClose}
      title={t('handbook.title')}
      icon="book"
      size="full"
      footer={
        <>
          {both && (
            <div className="mr-auto">
              <Segmented
                label={t('handbook.language')}
                value={language}
                onChange={setChosen}
                options={[
                  { value: 'de', label: t('handbook.languages.de') },
                  { value: 'en', label: t('handbook.languages.en') },
                ]}
              />
            </div>
          )}
          <Button icon="download" busy={downloading} disabled={!pdfAvailable} onClick={() => void downloadPdf()} data-testid="handbook-download">
            {t('handbook.download')}
          </Button>
          <Button variant="confirm" onClick={onClose}>
            {t('common.close')}
          </Button>
        </>
      }
    >
      {body}
    </Dialog>
  )
}
