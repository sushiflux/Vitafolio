import { useMemo } from 'react'
import { useTranslation } from 'react-i18next'
import { useSidebarNav, useSidebarRail } from '../../components/layout/SidebarNav'
import { PageHeader } from '../../components/ui/Page'
import { TabPanel, Tabs, useTabParam } from '../../components/ui/Tabs'
import type { TabItem } from '../../components/ui/Tabs'
import { BackupsPanel } from '../../features/backups/BackupsPanel'
import { ActivityTab } from './ActivityTab'
import { SettingsTab } from './SettingsTab'
import { UpdatesTab } from './UpdatesTab'
import { UsersTab } from './UsersTab'

type AdminTab = 'users' | 'settings' | 'updates' | 'activity' | 'backups'

const TABS: readonly AdminTab[] = ['users', 'settings', 'updates', 'activity', 'backups']

/**
 * App-Administration (admins only, its own menu entry, in server mode and in the desktop program): everything that changes the
 * instance for everybody, grouped by topic. Never part of the personal settings. An admin has nothing else in the app, so the
 * topics are the sub-pages of the administration's row in the sidebar tree (see SidebarNav); in the slim rail, which has no
 * sub-pages, the page shows the same topics as its shared tab bar instead. The active topic is in the address (?tab=...).
 */
export function AdminPage() {
  const { t } = useTranslation()
  const { rail } = useSidebarRail()

  const tabs: TabItem<AdminTab>[] = [
    { id: 'users', label: t('admin.tabs.users'), icon: 'users' },
    { id: 'settings', label: t('admin.tabs.settings'), icon: 'settings' },
    { id: 'updates', label: t('admin.tabs.updates'), icon: 'refresh', hint: 'admin-tab-updates' },
    { id: 'activity', label: t('admin.tabs.activity'), icon: 'history' },
    { id: 'backups', label: t('admin.tabs.backups'), icon: 'database', hint: 'admin-tab-backups' },
  ]
  const [active, setActive] = useTabParam(TABS)

  const sidebarSection = useMemo(
    () => ({
      label: t('admin.sections'),
      // The topics carry the same data-hint as the tab buttons of the slim rail (only one of the two is on the page at a time).
      items: TABS.map((id) => ({ id, label: t(`admin.tabs.${id}`), to: `?tab=${id}`, ...(id === 'updates' || id === 'backups' ? { hint: `admin-tab-${id}` } : {}) })),
      activeId: active,
    }),
    [t, active],
  )
  useSidebarNav(sidebarSection)

  return (
    <>
      <PageHeader title={t('admin.title')} subtitle={t('admin.subtitle')} />
      {rail && (
        // The same hint the topics of the sidebar tree carry: the slim rail has no sub-pages, so the page shows them as tabs.
        <div data-hint="sidebar-sections">
          <Tabs tabs={tabs} active={active} onChange={setActive} label={t('admin.title')} />
        </div>
      )}
      <TabPanel id={active}>
        {active === 'users' && <UsersTab />}
        {active === 'settings' && <SettingsTab />}
        {active === 'updates' && <UpdatesTab />}
        {active === 'activity' && <ActivityTab />}
        {active === 'backups' && <BackupsPanel />}
      </TabPanel>
    </>
  )
}
