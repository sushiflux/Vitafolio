import { useTranslation } from 'react-i18next'
import { useAppState } from '../../auth/AppState'
import { PageHeader } from '../../components/ui/Page'
import { TabPanel, Tabs, useTabParam } from '../../components/ui/Tabs'
import type { TabItem } from '../../components/ui/Tabs'
import { AppearanceTab } from './AppearanceTab'
import { SecurityTab } from './SecurityTab'

type SettingsTab = 'appearance' | 'security'

/**
 * Einstellungen: the user's own options only, grouped by topic in tabs (the active tab is in the address). Everything that
 * changes the app for everybody (accounts, backups, updates) is in the App-Administration, never here - in the desktop program
 * as well, which has accounts like a server. For an admin the page is "Mein Konto": the admin only administers and has no
 * application data, so these are the only personal options there are. The About page (licence, source code, notes of this version)
 * is its own page, reached from the info icon of the sidebar.
 */
export function SettingsPage() {
  const { t } = useTranslation()
  const { session } = useAppState()
  const admin = session.user?.role === 'admin'

  const tabs: TabItem<SettingsTab>[] = [
    { id: 'appearance', label: t('settings.tabs.appearance'), icon: 'palette' },
    { id: 'security', label: t('settings.tabs.security'), icon: 'shieldLock' },
  ]
  const [active, setActive] = useTabParam(tabs.map((tab) => tab.id))

  return (
    <>
      <PageHeader title={admin ? t('settings.accountTitle') : t('settings.title')} subtitle={t('settings.subtitle')} />
      <div data-hint="settings-tabs">
        <Tabs tabs={tabs} active={active} onChange={setActive} label={admin ? t('settings.accountTitle') : t('settings.title')} />
      </div>
      <TabPanel id={active}>
        {active === 'appearance' && <AppearanceTab />}
        {active === 'security' && <SecurityTab />}
      </TabPanel>
    </>
  )
}
