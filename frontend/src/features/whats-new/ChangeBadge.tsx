import { useTranslation } from 'react-i18next'
import { Icon } from '../../components/ui/Icon'
import type { IconName } from '../../components/ui/Icon'

interface Look {
  icon: IconName
  /** One of the shared badge classes of index.css; one colour per category, the word is always written. */
  badge: string
}

const LOOK: Record<string, Look> = {
  new: { icon: 'sparkles', badge: 'badge-success' },
  changed: { icon: 'refresh', badge: 'badge-info' },
  fixed: { icon: 'circleCheck', badge: 'badge-warning' },
  security: { icon: 'shieldCheck', badge: 'badge-highlight' },
  removed: { icon: 'trash', badge: 'badge-danger' },
  deprecated: { icon: 'alertTriangle', badge: 'badge-neutral' },
  other: { icon: 'infoCircle', badge: 'badge-neutral' },
}

/**
 * The one badge for the category of a changelog line (New, Change, Fix, Security, Removed, Deprecated): icon and word in the
 * category's colour. Used by "What's new", the update window and the complete changelog, so a category looks the same everywhere.
 */
export function ChangeBadge({ category }: { category: string }) {
  const { t } = useTranslation()
  const key = category in LOOK ? category : 'other'
  const look = LOOK[key]!
  return (
    <span className={`badge ${look.badge} shrink-0`} data-category={key} data-testid="change-badge">
      <Icon name={look.icon} size={13} />
      {t(`whatsNew.category.${key}`)}
    </span>
  )
}
