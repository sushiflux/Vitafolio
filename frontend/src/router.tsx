import { createBrowserRouter, useParams } from 'react-router'
import { AppGate, GuestOnly, RegistrationOnly, RequireAdmin, RequirePasswordChange, RequirePerson, RequireTwoFactorSetup, RequireUser, RouteError, SetupOnly } from './auth/guards'
import { ErrorScreen } from './components/ErrorScreen'
import type { ErrorKind } from './components/ErrorScreen'
import { AppShell } from './components/layout/AppShell'
import { AboutPage } from './pages/about/AboutPage'
import { AdminPage } from './pages/admin/AdminPage'
import { ChangePasswordPage } from './pages/auth/ChangePasswordPage'
import { EmergencyResetPage } from './pages/auth/EmergencyResetPage'
import { LoginPage } from './pages/auth/LoginPage'
import { RegisterPage } from './pages/auth/RegisterPage'
import { SetupPage } from './pages/auth/SetupPage'
import { TwoFactorSetupPage } from './pages/auth/TwoFactorSetupPage'
import { CoverLettersPage } from './pages/cover-letter/CoverLettersPage'
import { ExportPage } from './pages/export/ExportPage'
import { GuidePage } from './pages/guide/GuidePage'
import { ApplicationsPage } from './pages/tracker/ApplicationsPage'
import { OverviewPage } from './pages/OverviewPage'
import { ProfilePage } from './pages/profile/ProfilePage'
import { SettingsPage } from './pages/settings/SettingsPage'

const KINDS: readonly string[] = ['401', '403', '404', '429', '500', '503']

/** The status screens on their own addresses (/error/503 ...), also the target for links from outside the app. */
function ErrorRoute() {
  const { kind = '' } = useParams()
  return <ErrorScreen kind={(KINDS.includes(kind) ? kind : '404') as ErrorKind} />
}

export const router = createBrowserRouter([
  {
    errorElement: <RouteError />,
    element: <AppGate />,
    children: [
      { element: <SetupOnly />, children: [{ path: '/setup', element: <SetupPage /> }] },
      {
        element: <GuestOnly />,
        children: [
          { path: '/login', element: <LoginPage /> },
          { path: '/emergency-reset', element: <EmergencyResetPage /> },
          { element: <RegistrationOnly />, children: [{ path: '/register', element: <RegisterPage /> }] },
        ],
      },
      { element: <RequirePasswordChange />, children: [{ path: '/change-password', element: <ChangePasswordPage /> }] },
      { element: <RequireTwoFactorSetup />, children: [{ path: '/two-factor-setup', element: <TwoFactorSetupPage /> }] },
      {
        element: <RequireUser />,
        children: [
          {
            element: <AppShell />,
            children: [
              {
                // An admin only administers: every page with application data leads on to the administration.
                element: <RequirePerson />,
                children: [
                  { path: '/', element: <OverviewPage /> },
                  { path: '/profile', element: <ProfilePage /> },
                  { path: '/cover-letters', element: <CoverLettersPage /> },
                  { path: '/applications', element: <ApplicationsPage /> },
                  { path: '/export', element: <ExportPage /> },
                  { path: '/guide', element: <GuidePage /> },
                ],
              },
              { path: '/settings', element: <SettingsPage /> },
              // "Über Vitafolio": for every signed-in account, the info icon of the sidebar leads here
              { path: '/about', element: <AboutPage /> },
              { element: <RequireAdmin />, children: [{ path: '/admin', element: <AdminPage /> }] },
            ],
          },
        ],
      },
      { path: '/error/:kind', element: <ErrorRoute /> },
      { path: '*', element: <ErrorScreen kind="404" /> },
    ],
  },
])
