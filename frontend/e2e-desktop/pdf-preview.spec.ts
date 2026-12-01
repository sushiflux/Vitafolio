// The PDF preview in the real WebView2: the document is a blob: frame, and the content security policy must let it load (it broke once when an
// <object> was blocked). The browser suite proves the policy in Chromium; this proves it in the program's own WebView2.
import { expect, test } from './support/fixtures'
import { api, open, setUpProgram } from './support/flows'

test('the CV preview shows its PDF in the program, without a policy violation or a page error', async ({ desktop }) => {
  const app = await desktop.launch()
  const page = app.page
  await setUpProgram(page)
  const saved = await api(page, 'PUT', '/api/profile', { firstName: 'Erika', lastName: 'Musterfrau', professionalTitle: 'Beispielberufsbezeichnung', email: 'erika@example.com' })
  expect(saved.status, `the profile was not saved: ${JSON.stringify(saved.body)}`).toBe(200)

  const rendered = page.waitForResponse((response) => response.url().endsWith('/api/profile/preview/pdf') && response.ok())
  await open(page, '/profile?tab=preview')
  await rendered

  const frame = page.getByTestId('pdf-preview-frame')
  await expect(frame).toBeVisible()
  // The frame holds a PDF document (the viewer of WebView2 takes it over), not the browser's "blocked" page
  await expect.poll(() => frame.evaluate((element) => (element as HTMLIFrameElement).contentDocument?.contentType ?? null), { message: 'content type of the frame' }).toBe('application/pdf')
  const box = await frame.boundingBox()
  expect(box?.width).toBeGreaterThan(400)
  expect(box?.height).toBeGreaterThan(400)

  expect(app.violations, 'content security policy violations').toEqual([])
  expect(app.policyMessages, 'console errors about the content security policy').toEqual([])
  expect(app.pageErrors, 'uncaught page errors').toEqual([])
})
