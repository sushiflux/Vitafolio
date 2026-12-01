import { useMutation, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import type { ReactNode } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { ApiError } from '../../api/client'
import { updatesApi } from '../../api/endpoints'
import type { UpdateAutoCheck, UpdateChannel, UpdateStatusDto } from '../../api/types'
import { Button } from '../../components/ui/Button'
import { ChannelBadge } from '../../components/ui/ChannelBadge'
import { Icon } from '../../components/ui/Icon'
import { ErrorNotice, Notice } from '../../components/ui/Notice'
import { Loading, Section } from '../../components/ui/Page'
import { Segmented } from '../../components/ui/Segmented'
import { DockerUpdateSteps } from '../../features/updates/DockerUpdateSteps'
import { WhatsNewViewer } from '../../features/whats-new/WhatsNewViewer'
import { useDateFormat } from '../../hooks/useDateFormat'
import { releasesUrl, useAbout } from '../../hooks/useAbout'
import { UPDATE_STATUS_KEY, isDevBuild, useUpdateStatus } from '../../hooks/useUpdates'

const CHANNELS: readonly UpdateChannel[] = ['none', 'beta', 'nightly']
const AUTO_CHECKS: readonly UpdateAutoCheck[] = ['startup', 'daily', 'weekly', 'manual']

/** A link to a page outside the app, opened in the browser. */
function ExternalLink({ href, children }: { href: string; children: ReactNode }) {
  return (
    <a href={href} target="_blank" rel="noopener noreferrer" className="inline-flex items-center gap-1.5 text-sm font-semibold">
      {children}
      <Icon name="externalLink" size={14} />
    </a>
  )
}

/** The explanations of all choices are drawn invisibly in the same cell, so the card keeps the height of the longest one. */
function ReservedText({ current, all, testId }: { current: string; all: readonly string[]; testId: string }) {
  return (
    <div className="grid text-sm leading-relaxed text-ink">
      <p className="col-start-1 row-start-1" data-testid={testId}>
        {current}
      </p>
      {all.map((text, index) => (
        <span key={index} aria-hidden="true" data-reserved={text} className="pointer-events-none invisible col-start-1 row-start-1 select-none after:content-[attr(data-reserved)]" />
      ))}
    </div>
  )
}

/**
 * The update settings of the App-Administration (admins only, in the Windows program and on a server): the installed version with its
 * channel and "Jetzt nach Updates suchen", when the program looks for updates by itself, the channel, and "Was ist neu". Whether an
 * update is on offer and how it is installed is on the About page (the update slot and the update window), not here. The Windows
 * program decides with the channel what its built-in updater fetches; a server shows the channel of its image tag read only.
 */
export function UpdatesTab() {
  const { t } = useTranslation()
  const dates = useDateFormat()
  const queryClient = useQueryClient()
  const status = useUpdateStatus()
  const about = useAbout()
  const [notesOpen, setNotesOpen] = useState(false)

  const store = (fresh: UpdateStatusDto) => queryClient.setQueryData(UPDATE_STATUS_KEY, fresh)
  const check = useMutation({ mutationFn: updatesApi.check, onSuccess: store })
  const channel = useMutation({ mutationFn: (next: UpdateChannel) => updatesApi.setChannel(next), onSuccess: store })
  const auto = useMutation({ mutationFn: (next: UpdateAutoCheck) => updatesApi.setAutoCheck(next), onSuccess: store })

  if (status.isPending) return <Loading />
  if (status.isError && !status.data) return <ErrorNotice error={status.error} title={t('updates.loadFailed')} />

  const data = status.data!
  const server = data.host === 'server'
  const dev = isDevBuild(data)
  const releases = releasesUrl(about.data?.sourceUrl)
  const image = `${data.dockerImage}:${data.dockerTag}`

  return (
    <div className="flex flex-col gap-6" data-testid="admin-updates">
      <Section title={t('updates.title')} description={t('updates.description')}>
        <div className="flex flex-col gap-5">
          <div className="flex flex-wrap items-start justify-between gap-4">
            <div className="flex items-center gap-3">
              <span className="flex h-10 w-10 shrink-0 items-center justify-center rounded-sm bg-select text-select-ink">
                <Icon name="infoCircle" size={22} />
              </span>
              <div className="min-w-0">
                <h3 className="text-base font-semibold text-ink">{t('updates.currentVersionTitle')}</h3>
                <p className="mt-0.5 flex flex-wrap items-center gap-2 font-mono text-sm font-semibold break-words text-ink">
                  <span data-testid="updates-current">{data.currentVersion}</span>
                  <ChannelBadge channel={data.currentChannel} />
                </p>
              </div>
            </div>
            <Button icon="refresh" busy={check.isPending} onClick={() => check.mutate()} data-testid="updates-check">
              {t('updates.checkNowAction')}
            </Button>
          </div>

          <p className="min-h-5 text-xs text-ink-muted">{data.checkedAt ? t('updates.lastCheckedAt', { time: dates.dateTime(data.checkedAt) }) : t('updates.neverChecked')}</p>
          {/* The line keeps its room whether or not the hint shows, so a check moves nothing. */}
          <p className="min-h-4 text-xs text-warning-soft-ink">{data.throttled ? t('updates.throttledHint') : ''}</p>

          {check.isError && <ErrorNotice error={check.error} title={t('updates.checkFailed')} />}
          {data.state === 'error' && data.error && <ErrorNotice error={new ApiError(0, { detail: data.error })} title={t('updates.checkFailed')} />}

          {dev && <Notice tone="info">{t('updates.state.devBuild')}</Notice>}
          {data.state === 'unknownVersion' && <Notice tone="warning">{t('updates.state.unknownVersion')}</Notice>}

          <p className="text-sm text-ink-muted">
            {t('updates.settings.whereText')}{' '}
            <Link to="/about" className="font-semibold" data-testid="updates-to-about">
              {t('updates.settings.whereLink')}
            </Link>
          </p>
        </div>
      </Section>

      <div className="card-grid items-start gap-6 [--card-min:34rem]">
        <Section title={t('updates.auto.title')} description={t('updates.auto.text')}>
          <div className="flex max-w-3xl flex-col gap-4" data-testid="update-auto-check">
            <Segmented
              label={t('updates.auto.title')}
              value={data.autoCheck}
              onChange={(next) => auto.mutate(next)}
              disabled={auto.isPending}
              options={AUTO_CHECKS.map((value) => ({ value, label: t(`updates.auto.${value}`) }))}
            />
            <ReservedText current={t(`updates.auto.${data.autoCheck}Text`)} all={AUTO_CHECKS.map((value) => t(`updates.auto.${value}Text`))} testId="update-auto-check-text" />
            {auto.isError && <ErrorNotice error={auto.error} title={t('updates.auto.saveFailed')} />}
          </div>
        </Section>

        <Section title={t('updates.channel.title')} description={server ? t('updates.channel.serverText') : t('updates.channel.text')}>
          <div className="flex max-w-3xl flex-col gap-4" data-testid="update-channel">
            {server ? (
              // The image tag the container runs decides the channel: shown, not chosen here.
              <div className="flex flex-col gap-3 text-sm leading-relaxed text-ink" data-testid="update-channel-readonly">
                <p className="flex flex-wrap items-center gap-2 font-semibold">
                  {t(`updates.channel.${data.channel}`)}
                  <code className="rounded-sm border border-line bg-sunken px-2 py-0.5 font-mono text-xs font-normal break-all" data-testid="update-channel-image">
                    {image}
                  </code>
                </p>
                <p data-testid="update-channel-text">{t(`updates.channel.${data.channel}Text`)}</p>
                <p className="text-ink-muted">{t('updates.channel.readOnlyNote', { image })}</p>
              </div>
            ) : (
              <>
                <Segmented
                  label={t('updates.channel.title')}
                  value={data.channel}
                  onChange={(next) => channel.mutate(next)}
                  disabled={channel.isPending}
                  options={CHANNELS.map((value) => ({ value, label: t(`updates.channel.${value}`) }))}
                />
                <ReservedText current={t(`updates.channel.${data.channel}Text`)} all={CHANNELS.map((value) => t(`updates.channel.${value}Text`))} testId="update-channel-text" />
                <p className="min-h-4 text-xs text-ink-muted">{data.channelSaved ? '' : t('updates.channel.notSaved')}</p>
                <p className="text-xs text-ink-muted">{t('updates.channel.desktopNote')}</p>
              </>
            )}
            {channel.isError && <ErrorNotice error={channel.error} title={t('updates.channel.saveFailed')} />}
          </div>
        </Section>
      </div>

      {server && (
        <Section title={t('updates.instructionsServerTitle')}>
          <DockerUpdateSteps dockerImage={data.dockerImage} dockerTag={data.dockerTag} />
        </Section>
      )}
      {!server && !data.canInstall && (
        <Section title={t('updates.instructionsDesktopTitle')}>
          <div className="flex max-w-3xl flex-col gap-3 text-sm leading-relaxed text-ink-muted">
            <p>{t('updates.instructionsDesktopManual')}</p>
            {releases && <ExternalLink href={releases}>{t('updates.openReleases')}</ExternalLink>}
          </div>
        </Section>
      )}

      <div className="flex flex-wrap items-center gap-3">
        <Button icon="sparkles" onClick={() => setNotesOpen(true)} data-testid="updates-whats-new">
          {t('updates.whatsNewButton')}
        </Button>
        {releases && <ExternalLink href={releases}>{t('updates.allReleases')}</ExternalLink>}
      </div>

      <WhatsNewViewer open={notesOpen} onClose={() => setNotesOpen(false)} />
    </div>
  )
}
