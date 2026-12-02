import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useRef, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { adminApi } from '../../api/endpoints'
import type { AdminUser } from '../../api/types'
import { useUser } from '../../auth/AppState'
import { useConfirm } from '../../components/ui/ConfirmDialog'
import { useErrorDialog } from '../../components/ui/ErrorDialog'
import { Button } from '../../components/ui/Button'
import { Icon } from '../../components/ui/Icon'
import type { IconName } from '../../components/ui/Icon'
import { ErrorNotice } from '../../components/ui/Notice'
import { Loading } from '../../components/ui/Page'
import type { TipHandlers } from '../../components/ui/Segmented'
import { useTip } from '../../components/ui/useTip'
import { useDateFormat } from '../../hooks/useDateFormat'
import { CreateUserDialog, EditUserDialog, SetPasswordDialog } from './UserDialogs'
import { useStepUp } from './useStepUp'

const KEY = ['admin', 'users'] as const

type Dialog = { id: number; open: boolean; kind: 'create' } | { id: number; open: boolean; kind: 'edit' | 'password'; user: AdminUser }

interface RowActionProps {
  icon: IconName
  label: string
  onClick: () => void
  /** The app's own tooltip (useTip); it shows the label, or the reason of a locked action. */
  tip: (text: string) => TipHandlers
  disabled?: boolean
  /**
   * Why the action is locked for this row. A locked action stays visible and reachable by hover and Tab (aria-disabled, not
   * disabled), so its reason can be read in the tooltip and is read out; a click does nothing.
   */
  lockedReason?: string
  danger?: boolean
  testId?: string
}

function RowAction({ icon, label, onClick, tip, disabled, lockedReason, danger = false, testId }: RowActionProps) {
  const locked = lockedReason !== undefined
  return (
    <button
      type="button"
      className={`btn ${danger ? 'btn-danger-text' : 'btn-ghost'} btn-sm btn-icon`}
      aria-label={label}
      aria-disabled={locked ? true : undefined}
      aria-description={lockedReason}
      disabled={disabled}
      onClick={() => {
        if (!locked) onClick()
      }}
      data-testid={testId}
      {...tip(lockedReason ?? label)}
    >
      <Icon name={icon} size={17} />
    </button>
  )
}

/** Accounts: list with role, status, two-factor state and last sign-in; create, edit, set password, reset 2FA, delete. */
export function UsersTab() {
  const { t } = useTranslation()
  const dates = useDateFormat()
  const me = useUser()
  const queryClient = useQueryClient()
  const confirm = useConfirm()
  const showError = useErrorDialog()
  const users = useQuery({ queryKey: KEY, queryFn: adminApi.users, retry: false })
  const [dialog, setDialog] = useState<Dialog | null>(null)
  const counter = useRef(0)
  const { tip, node: tipNode } = useTip()
  const stepUp = useStepUp()

  const open = (next: { kind: 'create' } | { kind: 'edit' | 'password'; user: AdminUser }) => setDialog({ ...next, id: ++counter.current, open: true } as Dialog)
  const close = () => setDialog((current) => (current ? { ...current, open: false } : null))
  const refresh = () => queryClient.invalidateQueries({ queryKey: KEY })

  const remove = useMutation({
    mutationFn: adminApi.deleteUser,
    onSuccess: refresh,
    onError: (error) => showError(error, t('admin.users.deleteFailed')),
  })

  // Resetting 2FA needs the acting admin's step-up; the confirmation asks for it and keeps every answer of the server
  async function askReset(user: AdminUser) {
    const done = await stepUp.confirm({
      title: t('admin.users.resetTitle'),
      icon: 'shieldLock',
      tone: 'danger',
      text: t('admin.users.resetText', { name: user.displayName }),
      confirmLabel: t('admin.users.resetAction'),
      run: (reauth) => adminApi.resetTwoFactor(user.id, reauth),
      keepAllErrors: true,
    })
    if (done) await refresh()
  }

  async function askDelete(user: AdminUser) {
    const ok = await confirm({
      title: t('admin.users.deleteTitle'),
      message: t('admin.users.deleteText', { name: user.displayName, username: user.username }),
      confirmLabel: t('common.delete'),
      tone: 'danger',
    })
    if (ok) remove.mutate(user.id)
  }

  if (users.isPending) return <Loading />
  if (users.isError) return <ErrorNotice error={users.error} title={t('admin.users.loadFailed')} />

  return (
    <div>
      <div className="mb-4 flex items-center justify-between gap-4">
        <p className="text-sm text-ink-muted">{t('admin.users.count', { count: users.data.length })}</p>
        <Button variant="create" icon="userPlus" onClick={() => open({ kind: 'create' })} data-testid="create-user" data-hint="admin-users-new">
          {t('admin.users.create')}
        </Button>
      </div>

      <div className="overflow-x-auto rounded-md border border-line">
        <table className="table" data-testid="users-table">
          <thead>
            <tr>
              <th scope="col">{t('admin.users.name')}</th>
              <th scope="col">{t('admin.users.role')}</th>
              <th scope="col">{t('admin.users.status')}</th>
              <th scope="col">{t('admin.users.twoFactor')}</th>
              <th scope="col">{t('admin.users.lastLogin')}</th>
              <th scope="col" className="text-right">
                <span className="sr-only">{t('backups.table.actions')}</span>
              </th>
            </tr>
          </thead>
          <tbody>
            {users.data.map((user) => {
              const self = user.id === me.id
              return (
                <tr key={user.id}>
                  <td>
                    <div className="font-medium">{user.displayName}</div>
                    <div className="text-xs text-ink-muted">{user.username}</div>
                  </td>
                  <td>
                    <span className={`badge ${user.role === 'admin' ? 'badge-select' : 'badge-neutral'}`}>{t(`roles.${user.role}`)}</span>
                  </td>
                  <td>
                    <div className="flex flex-wrap items-center gap-1.5">
                      <span className={`badge ${user.disabled ? 'badge-danger' : 'badge-success'}`}>{user.disabled ? t('admin.users.disabled') : t('admin.users.active')}</span>
                      {/* Still on the initial password the admin set: the person has not signed in with it and chosen their own yet. */}
                      {user.mustChangePassword && (
                        <span
                          className={`badge ${user.initialPasswordExpired ? 'badge-danger' : 'badge-neutral'}`}
                          data-testid={`initial-password-${user.username}`}
                          data-state={user.initialPasswordExpired ? 'expired' : 'valid'}
                        >
                          {user.initialPasswordExpired ? t('admin.users.initialPasswordExpiredBadge') : t('admin.users.initialPasswordBadge')}
                        </span>
                      )}
                    </div>
                  </td>
                  <td>
                    <span className={`badge ${user.twoFactorEnabled ? 'badge-success' : 'badge-neutral'}`}>{user.twoFactorEnabled ? t('common.on') : t('common.off')}</span>
                  </td>
                  <td className="whitespace-nowrap tabular-nums">{user.lastLoginAt ? dates.dateTime(user.lastLoginAt) : t('admin.users.never')}</td>
                  <td className="text-right whitespace-nowrap">
                    <RowAction icon="pencil" label={t('admin.users.edit')} tip={tip} onClick={() => open({ kind: 'edit', user })} testId={`edit-${user.username}`} />
                    {/* The own password and 2FA are changed under "My account" with the current password; the server refuses them here. */}
                    <RowAction
                      icon="key"
                      label={t('admin.users.setPassword')}
                      tip={tip}
                      lockedReason={self ? t('admin.users.setPasswordSelf') : undefined}
                      onClick={() => open({ kind: 'password', user })}
                      testId={`password-${user.username}`}
                    />
                    <RowAction
                      icon="shieldLock"
                      label={t('admin.users.resetAction')}
                      tip={tip}
                      disabled={!self && !user.twoFactorEnabled}
                      lockedReason={self ? t('admin.users.resetSelf') : undefined}
                      onClick={() => void askReset(user)}
                      testId={`reset-2fa-${user.username}`}
                    />
                    <RowAction
                      icon="trash"
                      danger
                      label={t('common.delete')}
                      tip={tip}
                      lockedReason={self ? t('admin.users.deleteSelf') : undefined}
                      onClick={() => void askDelete(user)}
                      testId={`delete-${user.username}`}
                    />
                  </td>
                </tr>
              )
            })}
          </tbody>
        </table>
      </div>

      {dialog?.kind === 'create' && <CreateUserDialog key={dialog.id} open={dialog.open} onClose={close} onCreated={() => void refresh()} />}
      {dialog?.kind === 'edit' && <EditUserDialog key={dialog.id} open={dialog.open} onClose={close} user={dialog.user} self={dialog.user.id === me.id} onSaved={() => void refresh()} />}
      {dialog?.kind === 'password' && <SetPasswordDialog key={dialog.id} open={dialog.open} onClose={close} onSaved={() => void refresh()} user={dialog.user} />}
      {tipNode}
      {stepUp.node}
    </div>
  )
}
