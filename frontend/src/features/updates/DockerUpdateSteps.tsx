import { useTranslation } from 'react-i18next'
import { CopyButton } from '../../components/ui/CopyButton'

/**
 * How a server installation is updated: the container is replaced, not the app. The steps for Unraid, the command and the image tag the
 * chosen channel needs. Shown in the update window and on the update settings; nothing here installs anything.
 */
export function DockerUpdateSteps({ dockerImage, dockerTag }: { dockerImage: string; dockerTag: string }) {
  const { t } = useTranslation()
  const command = `docker pull ${dockerImage}:${dockerTag}`
  return (
    <div className="flex max-w-3xl flex-col gap-3 text-sm leading-relaxed text-ink-muted" data-testid="docker-steps">
      <p>{t('updates.instructionsServerIntro', { tag: dockerTag })}</p>
      <ol className="list-decimal space-y-1.5 pl-5">
        <li>{t('updates.instructionsServerStep1')}</li>
        <li>{t('updates.instructionsServerStep2')}</li>
        <li>{t('updates.instructionsServerStep3')}</li>
      </ol>
      {/* The command takes the free width, so the copy button sits at the same place whichever tag it names. */}
      <div className="flex items-center gap-3">
        <code className="min-w-0 flex-1 rounded-sm border border-line bg-sunken px-3 py-2 font-mono text-xs break-all text-ink select-all" data-testid="docker-command">
          {command}
        </code>
        <CopyButton getText={() => command} />
      </div>
      <p>{t('updates.instructionsServerCompose')}</p>
    </div>
  )
}
