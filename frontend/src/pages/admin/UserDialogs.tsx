import { useState } from 'react'
import type { FormEvent } from 'react'
import { useTranslation } from 'react-i18next'
import { adminApi } from '../../api/endpoints'
import type { AdminUser, Role } from '../../api/types'
import { useAppState } from '../../auth/AppState'
import { AccountForm } from '../../components/forms/AccountForm'
import { NewPasswordFields } from '../../components/forms/NewPasswordFields'
import { reserveFor } from '../../components/forms/reserve'
import { AlertSlot } from '../../components/ui/AlertSlot'
import { Button } from '../../components/ui/Button'
import { Dialog } from '../../components/ui/Dialog'
import { LiveTextField } from '../../components/ui/LiveTextField'
import { MessageSlot } from '../../components/ui/MessageSlot'
import { Segmented } from '../../components/ui/Segmented'
import { Toggle } from '../../components/ui/Toggle'
import { displayNameCheck, isValid, passwordCheck, repeatCheck } from '../../validation/rules'
import { useServerErrors } from '../../validation/useServerErrors'
import { useStepUp } from './useStepUp'

const ROLES: readonly Role[] = ['user', 'admin']

/**
 * The role of an account. "Admin" is locked (visible, with the reason in the tooltip) for an account that already has application
 * data: an admin only administers and has none, so such an account has to stay a normal one (the server checks it too).
 */
function RoleChoice({ value, onChange, adminLocked = false }: { value: Role; onChange: (role: Role) => void; adminLocked?: boolean }) {
  const { t } = useTranslation()
  return (
    <div>
      <p className="mb-1.5 text-sm font-medium">{t('admin.users.role')}</p>
      <Segmented<Role>
        label={t('admin.users.role')}
        value={value}
        onChange={onChange}
        options={[
          { value: 'user', label: t('roles.user'), icon: 'users' },
          { value: 'admin', label: t('roles.admin'), icon: 'userShield', disabled: adminLocked, ...(adminLocked ? { reason: t('admin.users.roleLocked') } : {}) },
        ]}
      />
      {/* The hint differs in length per role: the slot keeps the room of the longer one, so choosing a role moves nothing below it. */}
      <div className="mt-1.5">
        <MessageSlot message={t(`admin.users.roleHint.${value}`)} reserve={ROLES.map((role) => t(`admin.users.roleHint.${role}`))} />
      </div>
    </div>
  )
}

/** The refusals the edit dialog gives in normal operation; every other failure is rare and laid over the content. */
const EDIT_ANSWERS = ['user.last_admin', 'user.self_demote', 'user.self_disable', 'user.role_has_content'] as const

interface DialogBase {
  open: boolean
  onClose: () => void
}

/** A new account: username, display name, password and role. A new administrator needs the acting admin's step-up. */
export function CreateUserDialog({ open, onClose, onCreated }: DialogBase & { onCreated: () => void }) {
  const { t } = useTranslation()
  const { bootstrap } = useAppState()
  const [role, setRole] = useState<Role>('user')
  const stepUp = useStepUp()
  // The password given here is an initial one: shorter than a self-chosen one, replaced by the person at the first sign-in.
  const initial = bootstrap.rules.initialPassword
  return (
    <>
      <Dialog open={open} onClose={onClose} title={t('admin.users.createTitle')} icon="userPlus" size="md" closeOnBackdrop={false}>
        <AccountForm
          submitLabel={t('admin.users.createAction')}
          answerCodes={[]}
          onCancel={onClose}
          passwordPolicy={initial}
          passwordHint={t('admin.users.initialPasswordHint', { min: initial.minLength })}
          onSubmit={async (account) => {
            if (role === 'admin') {
              const done = await stepUp.confirm({
                title: t('admin.users.stepUp.createTitle'),
                icon: 'userShield',
                text: t('admin.users.stepUp.createText', { name: account.displayName, username: account.username }),
                confirmLabel: t('admin.users.createAction'),
                run: (reauth) => adminApi.createUser({ ...account, role }, reauth),
              })
              if (!done) return
            } else {
              await adminApi.createUser({ ...account, role })
            }
            onCreated()
            onClose()
          }}
        >
          <RoleChoice value={role} onChange={setRole} />
        </AccountForm>
      </Dialog>
      {stepUp.node}
    </>
  )
}

/** Display name, role and the disabled flag of an account. */
export function EditUserDialog({ open, onClose, user, self, onSaved }: DialogBase & { user: AdminUser; self: boolean; onSaved: () => void }) {
  const { t } = useTranslation()
  const { bootstrap } = useAppState()
  const [displayName, setDisplayName] = useState(user.displayName)
  const [role, setRole] = useState<Role>(user.role)
  const [disabled, setDisabled] = useState(user.disabled)
  const [attempted, setAttempted] = useState(false)
  const [busy, setBusy] = useState(false)
  const server = useServerErrors(['displayName'])
  const rule = displayNameCheck(bootstrap.rules.displayName)
  const stepUp = useStepUp()

  async function submit(event: FormEvent) {
    event.preventDefault()
    setAttempted(true)
    if (!isValid(rule, displayName)) return
    server.setError(null)
    setBusy(true)
    try {
      const changes = { displayName: displayName.trim(), role, disabled }
      // Making an account an administrator or enabling a disabled administrator needs the acting admin's step-up (the server asks for
      // the same); every other change does not. A disabled administrator who is made a normal account at the same time is not one.
      const promotes = role === 'admin' && user.role !== 'admin'
      const reenablesAdmin = role === 'admin' && user.role === 'admin' && user.disabled && !disabled
      if (promotes || reenablesAdmin) {
        const done = await stepUp.confirm({
          title: t(promotes ? 'admin.users.stepUp.promoteTitle' : 'admin.users.stepUp.enableAdminTitle'),
          icon: 'userShield',
          text: t(promotes ? 'admin.users.stepUp.promoteText' : 'admin.users.stepUp.enableAdminText', { name: user.displayName }),
          confirmLabel: t('common.save'),
          run: (reauth) => adminApi.updateUser(user.id, changes, reauth),
        })
        if (!done) return
      } else {
        await adminApi.updateUser(user.id, changes)
      }
      onSaved()
      onClose()
    } catch (error) {
      server.setError(error)
    } finally {
      setBusy(false)
    }
  }

  return (
    <>
      <Dialog
        open={open}
        onClose={onClose}
        title={t('admin.users.editTitle', { username: user.username })}
        icon="pencil"
        closeOnBackdrop={false}
        footer={
          <>
            <Button onClick={onClose} disabled={busy}>
              {t('common.cancel')}
            </Button>
            <Button type="submit" form="edit-user-form" variant="confirm" busy={busy}>
              {t('common.save')}
            </Button>
          </>
        }
      >
        <form id="edit-user-form" onSubmit={(event) => void submit(event)} noValidate className="flex flex-col gap-4">
          <LiveTextField
            label={t('fields.displayName')}
            name="displayName"
            data-autofocus
            maxLength={bootstrap.rules.displayName.maxLength}
            value={displayName}
            onValueChange={(value) => {
              setDisplayName(value)
              server.edited('displayName')
            }}
            check={rule}
            attempted={attempted}
            serverError={server.fields.displayName}
          />
          <RoleChoice value={role} onChange={setRole} adminLocked={user.hasContent && user.role !== 'admin'} />
          <Toggle checked={!disabled} onChange={(active) => setDisabled(!active)} label={t('admin.users.accountActive')} description={t('admin.users.accountActiveHint')} />
          {self && <p className="text-[0.8125rem] text-ink-muted">{t('admin.users.selfNote')}</p>}
          <AlertSlot
            reserve={reserveFor(t, EDIT_ANSWERS)}
            error={server.hasGeneralError ? server.error : null}
            errorTitle={t('admin.users.saveFailed')}
            normalCodes={EDIT_ANSWERS}
            grow="up"
            onDismiss={() => server.setError(null)}
          />
        </form>
      </Dialog>
      {stepUp.node}
    </>
  )
}

/** A new password for somebody else's account (the admin never sees the old one); needs the acting admin's step-up. */
export function SetPasswordDialog({ open, onClose, onSaved, user }: DialogBase & { user: AdminUser; onSaved?: () => void }) {
  const { t } = useTranslation()
  const { bootstrap } = useAppState()
  // An initial password: the person replaces it at the next sign-in (shorter minimum than a self-chosen password).
  const policy = bootstrap.rules.initialPassword
  const [password, setPassword] = useState('')
  const [repeat, setRepeat] = useState('')
  const [attempted, setAttempted] = useState(false)
  const [busy, setBusy] = useState(false)
  const server = useServerErrors(['newPassword'])
  const stepUp = useStepUp()

  async function submit(event: FormEvent) {
    event.preventDefault()
    setAttempted(true)
    if (!isValid(passwordCheck(policy), password) || !isValid(repeatCheck(password), repeat)) return
    server.setError(null)
    setBusy(true)
    try {
      const done = await stepUp.confirm({
        title: t('admin.users.stepUp.passwordTitle'),
        icon: 'key',
        text: t('admin.users.stepUp.passwordText', { name: user.displayName }),
        confirmLabel: t('admin.users.passwordAction'),
        run: (reauth) => adminApi.setPassword(user.id, { newPassword: password }, reauth),
      })
      if (done) {
        onSaved?.()
        onClose()
      }
    } catch (error) {
      server.setError(error)
    } finally {
      setBusy(false)
    }
  }

  return (
    <>
      <Dialog
        open={open}
        onClose={onClose}
        title={t('admin.users.passwordTitle', { name: user.displayName })}
        icon="key"
        closeOnBackdrop={false}
        footer={
          <>
            <Button onClick={onClose} disabled={busy}>
              {t('common.cancel')}
            </Button>
            <Button type="submit" form="set-password-form" variant="confirm" busy={busy}>
              {t('admin.users.passwordAction')}
            </Button>
          </>
        }
      >
        <p className="mb-4 text-sm text-ink-muted">{t('admin.users.passwordText')}</p>
        <form id="set-password-form" onSubmit={(event) => void submit(event)} noValidate className="flex flex-col gap-3">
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
            names={{ password: 'newPassword', repeat: 'repeatPassword' }}
          />
          {/* Only rare failures are possible here (account gone, too many attempts): nothing is reserved, they are laid over. */}
          <AlertSlot error={server.hasGeneralError ? server.error : null} grow="up" onDismiss={() => server.setError(null)} />
        </form>
      </Dialog>
      {stepUp.node}
    </>
  )
}
