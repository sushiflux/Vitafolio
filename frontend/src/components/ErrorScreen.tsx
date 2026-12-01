import { motion, useReducedMotion } from 'motion/react'
import { Link } from 'react-router'
import { ApiError } from '../api/client'
import { Wordmark } from './ui/Brand'
import { Button } from './ui/Button'
import { Icon } from './ui/Icon'
import type { IconName } from './ui/Icon'
import { ErrorNotice } from './ui/Notice'

export type ErrorKind = '401' | '403' | '404' | '429' | '500' | '503' | 'offline'

/**
 * The full-page status screens are always plain, friendly English, whatever the interface language is: they must also
 * work when the app's own language resources or the server could not be reached, so they use no translation at all.
 * Error notices inside the app's own screens (the embedded ErrorNotice below) follow the interface language instead.
 */
const COPY: Record<ErrorKind, { title: string; text: (seconds: number) => string }> = {
  '401': { title: 'Not signed in', text: () => 'You need to be signed in for this. Please sign in.' },
  '403': { title: 'No access', text: () => 'You do not have permission to see this page.' },
  '404': { title: 'Page not found', text: () => 'This address does not exist (any more). Maybe there is a typo.' },
  '429': {
    title: 'Too many requests',
    text: (seconds) => `Too many requests came in within a short time. Please wait about ${seconds} seconds and try again.`,
  },
  '500': { title: 'That did not work', text: () => 'Something went wrong on the server. Please try again.' },
  '503': {
    title: 'Not reachable',
    text: () => 'The server is not answering right now or is being maintained. Please try again in a moment.',
  },
  offline: {
    title: 'You are offline',
    text: () => 'The server cannot be reached. Please check your connection and try again.',
  },
}

const LABELS = { noAnswer: 'Offline', retry: 'Try again', home: 'Back to start', signIn: 'Go to sign-in' }

const ICONS: Record<ErrorKind, IconName> = {
  '401': 'lock',
  '403': 'shieldLock',
  '404': 'fileText',
  '429': 'clock',
  '500': 'alertTriangle',
  '503': 'refresh',
  offline: 'refresh',
}

export function errorKindOf(error: unknown): ErrorKind {
  if (error instanceof ApiError) {
    if (error.status === 401) return '401'
    if (error.status === 403) return '403'
    if (error.status === 404) return '404'
    if (error.status === 429) return '429'
    if (error.status === 0) return 'offline'
    if (error.status === 503 || error.status === 502 || error.status === 504) return '503'
  }
  return '500'
}

/**
 * The big figure of a status screen: the real HTTP status of the failure when one is known, so headline and detail
 * cannot disagree (502 stays 502 although it shares the 503 screen). Without any answer (status 0, the offline screen)
 * there is no number to show, so the caller shows a word instead. Without an error (the /error/xxx routes) it is the
 * screen's own number.
 */
export function errorFigureOf(kind: ErrorKind, error?: unknown): number | null {
  if (error instanceof ApiError) return error.status > 0 ? error.status : null
  return kind === 'offline' ? null : Number(kind)
}

interface ErrorScreenProps {
  kind: ErrorKind
  /** The failure behind the screen, shown as a complete, copyable notice below the text. */
  error?: unknown
  /** Offered as "Try again" (a load that failed); without it the screen offers the way home. */
  onRetry?: () => void
  /** Offered for 401: leads to the sign-in page. */
  signInPath?: string
}

/**
 * A full-page status screen for the error routes (401, 403, 404, 429, 500, 503) and the offline case: the icon tile
 * arrives with a spring, the text and the buttons follow slightly staggered. Standalone (no app shell), so it also works
 * while the app itself could not start.
 */
export function ErrorScreen({ kind, error, onRetry, signInPath }: ErrorScreenProps) {
  const reduce = useReducedMotion() ?? false
  const figure = errorFigureOf(kind, error)
  const seconds = error instanceof ApiError ? error.retryAfter : undefined

  const fade = (delay: number) => ({
    initial: reduce ? false : { opacity: 0, y: 14 },
    animate: { opacity: 1, y: 0 },
    transition: { duration: 0.35, delay: reduce ? 0 : delay, ease: 'easeOut' as const },
  })

  return (
    <div
      lang="en"
      className="flex min-h-screen flex-col items-center bg-bg px-6 pt-[max(3rem,12vh)] pb-12"
      data-testid={`error-screen-${kind}`}
    >
      <Wordmark height={26} className="mb-12" />
      <div className="w-full max-w-xl text-center">
        <motion.div
          className="mb-6 flex justify-center"
          initial={reduce ? false : { opacity: 0, scale: 0.85, y: -10 }}
          animate={{ opacity: 1, scale: 1, y: 0 }}
          transition={{ type: 'spring', stiffness: 260, damping: 20 }}
        >
          <span className="card flex h-20 w-20 items-center justify-center text-gold-text">
            <Icon name={ICONS[kind]} size={38} />
          </span>
        </motion.div>

        <motion.div {...fade(0.08)}>
          <p className="font-display text-7xl leading-none tracking-tight text-gold-text" data-testid="error-figure">
            {figure ?? LABELS.noAnswer}
          </p>
          <h1 className="mt-4 text-2xl">{COPY[kind].title}</h1>
          <p className="mx-auto mt-2 max-w-md leading-relaxed text-ink-muted">{COPY[kind].text(seconds ?? 60)}</p>
        </motion.div>

        <motion.div className="mt-8 flex justify-center gap-3" {...fade(0.16)}>
          {onRetry && (
            <Button variant="confirm" icon="refresh" onClick={onRetry}>
              {LABELS.retry}
            </Button>
          )}
          {signInPath && (
            <Link to={signInPath} className="btn btn-confirm">
              {LABELS.signIn}
            </Link>
          )}
          <Link to="/" className="btn btn-secondary">
            <Icon name="home" size={17} />
            {LABELS.home}
          </Link>
        </motion.div>

        {error !== undefined && (
          <motion.div className="mt-8 text-left" lang={document.documentElement.lang} {...fade(0.24)}>
            <ErrorNotice error={error} />
          </motion.div>
        )}
      </div>
    </div>
  )
}
