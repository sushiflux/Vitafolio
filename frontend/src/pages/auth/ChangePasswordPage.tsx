import { useMutation, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import type { FormEvent } from 'react'
import { useTranslation } from 'react-i18next'
import { useNavigate } from 'react-router'
import { accountApi, authApi } from '../../api/endpoints'
import { useAppState } from '../../auth/AppState'
import { ME_KEY, SIGNED_OUT, afterSignInPath } from '../../auth/useAuth'
import type { Session } from '../../auth/useAuth'
import { NewPasswordFields } from '../../components/forms/NewPasswordFields'
import { AuthHeading, AuthLayout } from '../../components/layout/AuthLayout'
import { AlertSlot } from '../../components/ui/AlertSlot'
import { Button } from '../../components/ui/Button'
import { useErrorDialog } from '../../components/ui/ErrorDialog'
import { LiveTextField } from '../../components/ui/LiveTextField'
import { isValid, passwordCheck, repeatCheck, required } from '../../validation/rules'
import { useServerErrors } from '../../validation/useServerErrors'

/**
 * Forced password change: the account is on the initial password an administrator set (new account or reset), and until the
 * person has chosen their own the server refuses every other request. The current (initial) password is asked once, the new one
 * twice, against the rules of the instance. Afterwards the next required step (two-factor setup) or the start page follows.
 */
export function ChangePasswordPage() {
  const { t } = useTranslation()
  const { bootstrap } = useAppState()
  const queryClient = useQueryClient()
  const navigate = useNavigate()
  const showError = useErrorDialog()
  const policy = bootstrap.rules.password
  const [current, setCurrent] = useState('')
  const [password, setPassword] = useState('')
  const [repeat, setRepeat] = useState('')
  const [attempted, setAttempted] = useState(false)
  const [busy, setBusy] = useState(false)
  const server = useServerErrors(['currentPassword', 'newPassword'])

  const signOut = useMutation({
    mutationFn: authApi.logout,
    onSuccess: () => {
      queryClient.setQueryData<Session>(ME_KEY, SIGNED_OUT)
      void navigate('/login', { replace: true })
    },
    onError: (error) => showError(error, t('shell.signOutFailed')),
  })

  async function submit(event: FormEvent) {
    event.preventDefault()
    setAttempted(true)
    // Never send what the form shows as red.
    if (current === '' || !isValid(passwordCheck(policy), password) || !isValid(repeatCheck(password), repeat)) return
    server.setError(null)
    setBusy(true)
    try {
      await accountApi.changePassword({ currentPassword: current, newPassword: password })
      // The flag is cleared on the server: look at the session again, then go on with whatever is still required.
      await queryClient.invalidateQueries({ queryKey: ME_KEY })
      const user = queryClient.getQueryData<Session>(ME_KEY)?.user
      void navigate(user ? afterSignInPath(user) : '/login', { replace: true })
    } catch (error) {
      server.setError(error)
      setBusy(false)
    }
  }

  return (
    <AuthLayout>
      <AuthHeading>{t('changePassword.title')}</AuthHeading>
      <p className="mt-2 mb-5 text-ink-muted">{t('changePassword.intro', { min: policy.minLength })}</p>
      <form onSubmit={(event) => void submit(event)} noValidate className="flex flex-col gap-3" data-testid="change-password-form">
        <LiveTextField
          label={t('changePassword.current')}
          name="currentPassword"
          type="password"
          autoComplete="current-password"
          autoFocus
          data-autofocus
          value={current}
          onValueChange={(value) => {
            setCurrent(value)
            server.edited('currentPassword')
          }}
          check={required('rules.password.required')}
          attempted={attempted}
          serverError={server.fields.currentPassword}
          serverKeys={['errors.codes.password.current_invalid']}
        />
        <NewPasswordFields
          password={password}
          repeat={repeat}
          onPassword={(value) => {
            setPassword(value)
            server.edited('newPassword')
          }}
          onRepeat={setRepeat}
          policy={policy}
          attempted={attempted}
          serverError={server.fields.newPassword}
          serverKeys={['errors.codes.validation.min_length', 'errors.codes.validation.password_common', 'errors.codes.account.password_unchanged']}
          names={{ password: 'newPassword', repeat: 'repeatPassword' }}
          labels={{ password: t('changePassword.new'), repeat: t('changePassword.repeat') }}
        />
        <Button type="submit" variant="confirm" busy={busy} className="mt-1 w-full">
          {t('changePassword.submit')}
        </Button>
        {/* Wrong current password and "same as before" show at their fields; anything else is rare and laid over the content. */}
        <AlertSlot
          error={server.hasGeneralError ? server.error : null}
          errorTitle={t('changePassword.failed')}
          onDismiss={() => server.setError(null)}
        />
      </form>
      {/* In both modes: whoever cannot go on (initial password lost) must be able to leave. */}
      <button type="button" className="mt-6 text-sm font-semibold text-link underline" disabled={signOut.isPending} onClick={() => signOut.mutate()}>
        {t('nav.signOut')}
      </button>
    </AuthLayout>
  )
}
