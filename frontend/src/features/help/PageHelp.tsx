import { useTranslation } from 'react-i18next'
import { useLocation } from 'react-router'
import { Button } from '../../components/ui/Button'
import { useTip } from '../../components/ui/useTip'
import { manualKeyOf } from './anchors'
import { useHelp } from './HelpContext'

/**
 * The help of a page, always in the same place at the right end of its header: the manual at the section of this page (the book) and
 * the live helper's hints for it (the question mark). The section comes from the address - route and tab - through anchors.ts, so a
 * page never has to say it. Outside the app shell (no help to give) it shows nothing.
 */
export function PageHelp() {
  const { t } = useTranslation()
  const help = useHelp()
  const { pathname, search } = useLocation()
  const { tip, node } = useTip()
  if (!help) return null

  const manual = t('pageHelp.manual')
  const hints = t('pageHelp.hints')
  return (
    <div className="flex shrink-0 items-center" role="group" aria-label={t('pageHelp.label')} data-hint="page-help">
      <Button iconOnly icon="book" onClick={() => help.openManual(manualKeyOf(pathname, search))} data-testid="page-help-manual" {...tip(manual)}>
        <span className="sr-only">{manual}</span>
      </Button>
      <Button iconOnly icon="help" onClick={help.showHints} data-testid="page-help-hints" {...tip(hints)}>
        <span className="sr-only">{hints}</span>
      </Button>
      {node}
    </div>
  )
}
