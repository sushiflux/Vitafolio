import { useCallback, useRef, useState } from 'react'
import type { ReactNode } from 'react'
import { useTranslation } from 'react-i18next'
import { ApiError } from '../../api/client'
import type { Reauth } from '../../api/endpoints'
import { useUser } from '../../auth/AppState'
import type { IconName } from '../../components/ui/Icon'
import { ReauthDialog } from '../../features/backups/ReauthDialog'

/** One account action that needs the acting admin's step-up. */
export interface StepUpRequest {
  title: string
  icon: IconName
  tone?: 'default' | 'danger'
  /** What happens, in plain words. */
  text: ReactNode
  confirmLabel: string
  /** Sends the action with the step-up; a failure must be thrown. */
  run: (reauth: Reauth) => Promise<unknown>
  /**
   * Without a form behind the confirmation (resetting 2FA) every failure stays in it. Otherwise only the answers about the password
   * and code do; the rest (a taken username, a field) goes back to the form that sent the action, where it belongs.
   */
  keepAllErrors?: boolean
}

/** The answers about the step-up itself: they stay in the confirmation so the password or code can be typed again. */
const STEP_UP_ANSWERS = new Set(['auth.reauth_failed', 'twofactor.code_already_used', 'twofactor.key_unavailable', 'rate_limited'])

function isStepUpAnswer(error: unknown): boolean {
  return !(error instanceof ApiError) || error.status === 0 || STEP_UP_ANSWERS.has(error.code ?? '')
}

interface Pending {
  id: number
  request: StepUpRequest
  settle: (result: { done: boolean } | { error: unknown }) => void
}

/**
 * Creating an admin, making an account one, enabling a disabled one, setting a password and resetting 2FA ask the acting admin's own password (and 2FA code)
 * in the same confirmation the backup actions use (ReauthDialog), opened on top of the form that collected the action.
 *
 * `confirm(request)` resolves with true when the action went through and with false when the admin cancelled; an answer that belongs
 * to the form behind (see `keepAllErrors`) rejects, so that form can show it at its field. `node` has to be rendered once.
 */
export function useStepUp(): { confirm: (request: StepUpRequest) => Promise<boolean>; node: ReactNode } {
  const { t } = useTranslation()
  const user = useUser()
  const [pending, setPending] = useState<Pending | null>(null)
  const counter = useRef(0)

  const confirm = useCallback(
    (request: StepUpRequest) =>
      new Promise<boolean>((resolve, reject) => {
        setPending({
          id: ++counter.current,
          request,
          settle: (result) => {
            setPending(null)
            if ('done' in result) resolve(result.done)
            else reject(result.error)
          },
        })
      }),
    [],
  )

  const node = pending ? (
    <ReauthDialog
      key={pending.id}
      open
      onClose={() => pending.settle({ done: false })}
      title={pending.request.title}
      icon={pending.request.icon}
      tone={pending.request.tone ?? 'default'}
      confirmLabel={pending.request.confirmLabel}
      askPassword
      askCode={user.twoFactorEnabled}
      passwordHint={t('admin.users.stepUp.passwordHint')}
      onConfirm={async (reauth) => {
        try {
          await pending.request.run(reauth)
        } catch (error) {
          if (pending.request.keepAllErrors || isStepUpAnswer(error)) throw error
          pending.settle({ error })
          return
        }
        pending.settle({ done: true })
      }}
    >
      {pending.request.text}
    </ReauthDialog>
  ) : null

  return { confirm, node }
}
