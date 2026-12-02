import { useQueryClient } from '@tanstack/react-query'
import { useTranslation } from 'react-i18next'
import { Link, useNavigate } from 'react-router'
import { authApi } from '../../api/endpoints'
import { ME_KEY, afterSignInPath, sessionOf } from '../../auth/useAuth'
import type { Session } from '../../auth/useAuth'
import { AccountForm } from '../../components/forms/AccountForm'
import { AuthHeading, AuthLayout } from '../../components/layout/AuthLayout'

/** Self-registration; only reachable while the administrator has opened it. */
export function RegisterPage() {
  const { t } = useTranslation()
  const queryClient = useQueryClient()
  const navigate = useNavigate()

  return (
    <AuthLayout>
      <AuthHeading>{t('register.title')}</AuthHeading>
      <p className="mt-2 mb-6 text-ink-muted">{t('register.intro')}</p>
      <AccountForm
        submitLabel={t('register.submit')}
        answerCodes={['registration.closed']}
        onSubmit={async (account) => {
          const { user } = await authApi.register(account)
          queryClient.setQueryData<Session>(ME_KEY, sessionOf(user))
          void navigate(afterSignInPath(user), { replace: true })
        }}
      />
      <p className="mt-2 text-sm text-ink-muted">
        {t('register.haveAccount')}{' '}
        <Link to="/login" className="font-semibold">
          {t('login.title')}
        </Link>
      </p>
    </AuthLayout>
  )
}
