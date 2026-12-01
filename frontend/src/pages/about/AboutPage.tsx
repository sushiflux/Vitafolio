import { useState } from 'react'
import type { ReactNode } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { MadeWith, Wordmark } from '../../components/ui/Brand'
import { Button } from '../../components/ui/Button'
import { ChannelBadge } from '../../components/ui/ChannelBadge'
import { Icon } from '../../components/ui/Icon'
import { ErrorNotice } from '../../components/ui/Notice'
import { Loading, PageHeader, Section } from '../../components/ui/Page'
import { LicenseList } from '../../features/about/LicenseList'
import { HandbookViewer } from '../../features/help/HandbookViewer'
import { UpdateCenter } from '../../features/updates/UpdateCenter'
import { WhatsNewViewer } from '../../features/whats-new/WhatsNewViewer'
import { safeHttpUrl } from '../../format'
import { useAbout } from '../../hooks/useAbout'
import { useCanManageUpdates } from '../../hooks/useUpdates'
import { useVersion } from '../../hooks/useVersion'

function Fact({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div className="grid grid-cols-[10rem_1fr] gap-3 py-2.5 text-sm">
      <dt className="font-medium text-ink-muted">{label}</dt>
      <dd className="min-w-0 break-words text-ink">{children}</dd>
    </div>
  )
}

/**
 * "Über Vitafolio", for everybody who is signed in (the info icon at the foot of the sidebar opens it): the wordmark, the version with
 * its channel symbol, for administrators the update slot (see features/updates), the link to what is new, the licence, the link to the
 * source code (the licence obliges the program to offer it), the manual, the credit line and every third-party component with its licence.
 * Other accounts see the version without any update hint.
 */
export function AboutPage() {
  const { t } = useTranslation()
  const about = useAbout()
  const version = useVersion()
  const canManage = useCanManageUpdates()
  const [notesOpen, setNotesOpen] = useState(false)
  const [manualOpen, setManualOpen] = useState(false)

  if (about.isPending) return <Loading />
  if (about.isError) return <ErrorNotice error={about.error} title={t('about.loadFailed')} />
  const info = about.data
  const source = safeHttpUrl(info.sourceUrl)

  return (
    <div className="flex flex-col gap-6" data-testid="about">
      <PageHeader title={t('about.title', { product: info.product })} subtitle={t('about.description')} />

      {canManage && (
        <div className="flex flex-col gap-3">
          <div data-hint="about-update-slot">
            <UpdateCenter />
          </div>
          <div className="flex flex-wrap items-center gap-x-5 gap-y-2" data-testid="about-update-links">
            <button type="button" className="inline-flex items-center gap-1.5 text-sm font-semibold" onClick={() => setNotesOpen(true)} data-testid="about-whats-new" data-hint="about-whats-new">
              <Icon name="sparkles" size={15} />
              {t('about.showWhatsNew')}
            </button>
            <Link to="/admin?tab=updates" className="inline-flex items-center gap-1.5 text-sm font-semibold" data-testid="about-update-settings">
              <Icon name="settings" size={15} />
              {t('about.updateSettings')}
            </Link>
          </div>
        </div>
      )}

      <Section title={info.product}>
        <div className="mb-4" data-testid="about-wordmark">
          <Wordmark height={30} />
        </div>
        <dl className="max-w-3xl divide-y divide-line">
          <Fact label={t('about.version')}>
            <span className="inline-flex flex-wrap items-center gap-2">
              <span className="font-mono" data-testid="about-version">
                {version.data?.version ?? '-'}
              </span>
              {version.data && version.data.channel !== 'release' && <ChannelBadge channel={version.data.channel} />}
            </span>
          </Fact>
          <Fact label={t('about.license')}>
            <span className="font-semibold">{info.license}</span>
            <span className="mt-1 block text-ink-muted">{t('about.licenseText')}</span>
          </Fact>
          <Fact label={t('about.source')}>
            {source ? (
              <a href={source} target="_blank" rel="noopener noreferrer" className="inline-flex items-center gap-1.5 font-semibold" data-testid="about-source">
                {source}
                <Icon name="externalLink" size={14} />
              </a>
            ) : (
              '-'
            )}
          </Fact>
        </dl>
        <div className="mt-5 flex flex-wrap gap-2">
          {!canManage && (
            <Button icon="sparkles" onClick={() => setNotesOpen(true)} data-testid="about-whats-new" data-hint="about-whats-new">
              {t('about.whatsNew')}
            </Button>
          )}
          <Button icon="book" onClick={() => setManualOpen(true)}>
            {t('about.handbook')}
          </Button>
        </div>
        <p className="mt-5 text-sm text-ink-muted" data-testid="about-credit">
          <MadeWith />
        </p>
      </Section>

      <div data-hint="about-licenses">
        <Section title={t('about.licensesTitle')} description={t('about.licensesText')}>
          <LicenseList url={info.thirdPartyLicensesUrl} />
        </Section>
      </div>

      <WhatsNewViewer open={notesOpen} onClose={() => setNotesOpen(false)} />
      <HandbookViewer open={manualOpen} onClose={() => setManualOpen(false)} pageKey="about" />
    </div>
  )
}
