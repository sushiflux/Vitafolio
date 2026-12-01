import { useTranslation } from 'react-i18next'

/** Symbol of each channel as the version display writes it: alpha = nightly, beta, "</>" = development; a release has none. */
const SYMBOL: Record<string, string> = { nightly: 'α', beta: 'β', dev: '</>' }

/**
 * The channel of a build as a small outlined badge: its symbol and its name, always both (never colour alone). Nightly and beta have
 * their own colour tokens (--channel-nightly, --channel-beta; at least 4.5:1 in both themes); a release and a development build are
 * neutral. Used in the About page, the update slot and the update window.
 */
export function ChannelBadge({ channel, className = '' }: { channel: string | null | undefined; className?: string }) {
  const { t } = useTranslation()
  const kind = channel === 'nightly' || channel === 'beta' || channel === 'dev' ? channel : 'release'
  const colour =
    kind === 'nightly'
      ? 'border-(color:--channel-nightly) text-(color:--channel-nightly)'
      : kind === 'beta'
        ? 'border-(color:--channel-beta) text-(color:--channel-beta)'
        : 'border-line-strong text-ink-muted'
  const symbol = SYMBOL[kind]
  return (
    <span className={`inline-flex items-center gap-1 rounded-xs border px-1.5 text-xs leading-5 font-semibold whitespace-nowrap ${colour} ${className}`} data-channel={kind} data-testid="channel-badge">
      {symbol && <span aria-hidden="true">{symbol}</span>}
      {t(`channels.${kind}`)}
    </span>
  )
}
