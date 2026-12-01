import { useState } from 'react'
import type { FormEvent } from 'react'
import { useTranslation } from 'react-i18next'
import { authApi } from '../../api/endpoints'
import type { DesktopSetup } from '../../api/endpoints'
import type { User } from '../../api/types'
import { useAppState } from '../../auth/AppState'
import { displayNameCheck, isValid, noRule, passwordCheck, repeatCheck, userNameCheck, withReservedName } from '../../validation/rules'
import { useServerErrors } from '../../validation/useServerErrors'
import { AlertSlot } from '../ui/AlertSlot'
import { Button } from '../ui/Button'
import { LiveTextField } from '../ui/LiveTextField'
import { NewPasswordFields } from './NewPasswordFields'
import { reserveFor } from './reserve'

/** The fixed username of the admin account of the Windows program (the server creates it under this name). */
export const DESKTOP_ADMIN_USERNAME = 'Administrator'

/** The refusals the setup gives in normal operation; every other failure is rare and laid over the content. */
const SETUP_ANSWERS = ['setup.already_done'] as const

interface DesktopSetupFormProps {
  /** Called with the account the setup signed in (the person, or the admin when there is no person account to create). */
  onDone: (user: User) => void
}

/**
 * The first start of the Windows program: the section "admin account" (fixed username, password with repeat) and, while the
 * server says the setup also creates the first person account, the section "your account" (display name - prefilled with the
 * name of the former local owner whose data it takes over - username, password with repeat). Rules come from the server
 * (bootstrap), problems show while typing, the server's answers land at their field.
 */
export function DesktopSetupForm({ onDone }: DesktopSetupFormProps) {
  const { t } = useTranslation()
  const { bootstrap } = useAppState()
  const rules = bootstrap.rules
  const withPerson = bootstrap.setupCreatesPersonAccount
  const legacyName = bootstrap.legacyOwnerName

  const [adminPassword, setAdminPassword] = useState('')
  const [adminRepeat, setAdminRepeat] = useState('')
  const [displayName, setDisplayName] = useState(legacyName ?? '')
  const [username, setUsername] = useState('')
  const [password, setPassword] = useState('')
  const [repeat, setRepeat] = useState('')
  const [attempted, setAttempted] = useState(false)
  const [busy, setBusy] = useState(false)
  const server = useServerErrors(['adminPassword', 'username', 'displayName', 'password'])

  const passwordRule = passwordCheck(rules.password)
  const userNameRule = withReservedName(userNameCheck(rules.username), DESKTOP_ADMIN_USERNAME)
  const displayNameRule = displayNameCheck(rules.displayName)

  async function submit(event: FormEvent) {
    event.preventDefault()
    setAttempted(true)
    // Never send what the form shows as red.
    if (!isValid(passwordRule, adminPassword) || !isValid(repeatCheck(adminPassword), adminRepeat)) return
    if (withPerson && (!isValid(userNameRule, username) || !isValid(displayNameRule, displayName) || !isValid(passwordRule, password) || !isValid(repeatCheck(password), repeat))) return
    server.setError(null)
    setBusy(true)
    try {
      const body: DesktopSetup = { adminPassword, ...(withPerson ? { username: username.trim(), displayName: displayName.trim(), password } : {}) }
      const { user } = await authApi.setupDesktop(body)
      onDone(user)
    } catch (error) {
      server.setError(error)
      setBusy(false)
    }
  }

  return (
    <form onSubmit={(event) => void submit(event)} noValidate className="flex flex-col gap-5" data-testid="desktop-setup">
      <section className="flex flex-col gap-3" aria-labelledby="setup-admin-title">
        <div>
          <h2 id="setup-admin-title" className="font-sans text-base font-semibold text-ink">
            {t('setup.desktop.adminTitle')}
          </h2>
          <p className="mt-1 text-sm text-ink-muted">{t('setup.desktop.adminText')}</p>
        </div>
        <LiveTextField
          label={t('fields.username')}
          name="adminUsername"
          autoComplete="off"
          readOnly
          value={DESKTOP_ADMIN_USERNAME}
          onValueChange={() => undefined}
          check={noRule}
          hint={t('setup.desktop.adminUsernameHint')}
        />
        <NewPasswordFields
          password={adminPassword}
          repeat={adminRepeat}
          onPassword={(value) => {
            setAdminPassword(value)
            server.edited('adminPassword')
          }}
          onRepeat={setAdminRepeat}
          policy={rules.password}
          attempted={attempted}
          serverError={server.fields.adminPassword}
          names={{ password: 'adminPassword', repeat: 'adminRepeat' }}
        />
      </section>

      {withPerson && (
        <section className="flex flex-col gap-3 border-t border-line pt-5" aria-labelledby="setup-person-title">
          <div>
            <h2 id="setup-person-title" className="font-sans text-base font-semibold text-ink">
              {t('setup.desktop.personTitle')}
            </h2>
            <p className="mt-1 text-sm text-ink-muted">{t('setup.desktop.personText')}</p>
          </div>
          {legacyName !== null && (
            <p className="text-sm text-ink-muted" data-testid="legacy-owner-hint">
              {t('setup.desktop.legacyHint')}
            </p>
          )}
          <LiveTextField
            label={t('fields.displayName')}
            name="displayName"
            autoComplete="name"
            maxLength={rules.displayName.maxLength}
            value={displayName}
            onValueChange={(value) => {
              setDisplayName(value)
              server.edited('displayName')
            }}
            check={displayNameRule}
            attempted={attempted}
            serverError={server.fields.displayName}
          />
          <LiveTextField
            label={t('fields.username')}
            name="username"
            autoComplete="username"
            maxLength={rules.username.maxLength}
            value={username}
            onValueChange={(value) => {
              setUsername(value)
              server.edited('username')
            }}
            check={userNameRule}
            attempted={attempted}
            serverError={server.fields.username}
          />
          <NewPasswordFields
            password={password}
            repeat={repeat}
            onPassword={(value) => {
              setPassword(value)
              server.edited('password')
            }}
            onRepeat={setRepeat}
            policy={rules.password}
            attempted={attempted}
            serverError={server.fields.password}
          />
        </section>
      )}

      <Button type="submit" variant="confirm" busy={busy} className="w-full">
        {t('setup.submit')}
      </Button>
      <AlertSlot
        reserve={reserveFor(t, SETUP_ANSWERS)}
        error={server.hasGeneralError ? server.error : null}
        normalCodes={SETUP_ANSWERS}
        onDismiss={() => server.setError(null)}
      />
    </form>
  )
}
