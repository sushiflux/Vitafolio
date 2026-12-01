import { useQueryClient } from '@tanstack/react-query'
import { useTranslation } from 'react-i18next'
import { useNavigate } from 'react-router'
import { authApi } from '../../api/endpoints'
import type { Bootstrap, User } from '../../api/types'
import { useAppState } from '../../auth/AppState'
import { BOOTSTRAP_KEY, ME_KEY, homePath } from '../../auth/useAuth'
import type { Session } from '../../auth/useAuth'
import { AccountForm } from '../../components/forms/AccountForm'
import { DesktopSetupForm } from '../../components/forms/DesktopSetupForm'
import { AuthHeading, AuthLayout } from '../../components/layout/AuthLayout'
import { Notice } from '../../components/ui/Notice'

/**
 * First start, or a start without an active admin: creates the admin account, which only administers the app and has no
 * application data, and signs it in. In the desktop program the same page also creates the first person account (or takes over
 * the data of the former local owner) and signs that one in.
 */
export function SetupPage() {
  const { t } = useTranslation()
  const queryClient = useQueryClient()
  const navigate = useNavigate()
  const { bootstrap } = useAppState()
  const desktop = bootstrap.mode === 'desktop'

  function finish(user: User) {
    queryClient.setQueryData<Session>(ME_KEY, { user, twoFactorSetupRequired: user.mustSetupTwoFactor })
    queryClient.setQueryData<Bootstrap>(BOOTSTRAP_KEY, (current) =>
      current
        ? {
            ...current,
            setupRequired: false,
            hasAccounts: true,
            setupCreatesPersonAccount: false,
            legacyOwnerName: null,
            // The desktop program lets anybody sign up on the sign-in page once it is set up.
            registrationOpen: current.mode === 'desktop' ? true : current.registrationOpen,
          }
        : current,
    )
    void navigate(user.mustSetupTwoFactor ? '/two-factor-setup' : homePath(user), { replace: true })
  }

  const intro = desktop ? (bootstrap.setupCreatesPersonAccount ? t('setup.desktop.intro') : t('setup.desktop.introAdminOnly')) : bootstrap.hasAccounts ? t('setup.introNoAdmin') : t('setup.intro')

  return (
    <AuthLayout>
      <AuthHeading>{t('setup.title')}</AuthHeading>
      <p className="mt-2 mb-6 text-ink-muted">{intro}</p>
      <div className="mb-5">
        <Notice tone="info">{desktop ? t('setup.desktop.adminHint') : t('setup.adminHint')}</Notice>
      </div>
      {desktop ? (
        <DesktopSetupForm onDone={finish} />
      ) : (
        <AccountForm
          submitLabel={t('setup.submit')}
          askSetupToken={bootstrap.setupTokenRequired === true}
          answerCodes={['setup.already_done', 'setup.token_invalid']}
          onSubmit={async (account) => {
            const { user } = await authApi.setup(account)
            finish(user)
          }}
        />
      )}
    </AuthLayout>
  )
}
