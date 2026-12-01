import { readFileSync } from 'node:fs'
import { fileURLToPath } from 'node:url'
import { expect, test } from '@playwright/test'
import type { Page } from '@playwright/test'
import { expectNotTruncated } from './checks'
import { LANGUAGES, labelsFor } from './labels'
import type { Language } from './labels'
import { allowClipboard, clipboardText, openApp } from './support'

// The update slot on "Über" with the longest update error the app can show, at the narrowest supported window (1024 px), in German
// and English: the message is shown in full (no ellipsis, nothing cut), it wraps, "Details" opens it again with a Copy button that
// puts the complete text on the clipboard, and nothing on the page moves when it appears (the slot keeps its place and its size,
// and so does everything above and below it).
//
// The E2E server is a development build and never has an update error, so the status the page asks for is made up here (the
// browser's own answer; the server is not touched). That is the only way to reach the error states of a build that cannot update.

test.use({ viewport: { width: 1024, height: 768 } })

/** Every translated update error text of a language, by its code (`updates.<code>`). */
function updateErrorTexts(language: Language): Record<string, string> {
  const tree = JSON.parse(readFileSync(fileURLToPath(new URL(`../src/i18n/locales/${language}.json`, import.meta.url)), 'utf8')) as {
    errors: { codes: { updates: Record<string, string> } }
  }
  return tree.errors.codes.updates
}

/** The code whose text is the longest, among those the app shows next to an update (the fixed channel one belongs to the channel switch only). */
function longestCode(language: Language): { code: string; text: string } {
  const entries = Object.entries(updateErrorTexts(language)).filter(([code]) => code !== 'channel_fixed')
  const [code, text] = entries.reduce((best, entry) => (entry[1].length > best[1].length ? entry : best))
  return { code: `updates.${code}`, text }
}

/** A long technical text as the server sends it behind a failed update (an exception with its trace). */
const TECHNICAL =
  'System.Net.Http.HttpRequestException: The SSL connection could not be established, see inner exception.\n' +
  Array.from({ length: 8 }, (_, index) => `   at Cv.Server.Updates.UpdateInstallCoordinator.Step${index + 1}(CancellationToken token) in UpdateInstallCoordinator.cs:line ${100 + index * 7}`).join('\n')

const NOW = new Date().toISOString()

function statusOf(extra: Record<string, unknown> = {}, install: Record<string, unknown> = {}) {
  return {
    currentVersion: 'v2026.12.1.1.1 (α)',
    currentTag: 'v2026.12.1.1.1-nightly',
    currentChannel: 'nightly',
    host: 'desktop',
    state: 'upToDate',
    hasUpdate: false,
    available: null,
    checkedAt: NOW,
    nextManualCheckAt: null,
    throttled: false,
    error: null,
    dockerImage: 'ghcr.io/sushiflux/vitafolio:nightly',
    channel: 'nightly',
    channelSaved: true,
    dockerTag: 'nightly',
    autoCheck: 'startup',
    checkFailedManually: false,
    canInstall: true,
    install: { state: 'idle', progress: null, ...install },
    ...extra,
  }
}

const AVAILABLE = {
  tag: 'v2026.12.2.1.1-nightly',
  display: 'v2026.12.2.1.1 (α)',
  channel: 'nightly',
  publishedAt: NOW,
  url: 'https://github.com/sushiflux/Vitafolio/releases/tag/v2026.12.2.1.1-nightly',
  downloadSize: 120_000_000,
}

interface Scenario {
  name: string
  /** The view the slot ends in. */
  view: string
  /** The answer to "Nach Updates suchen". */
  status: (code: string) => Record<string, unknown>
  /** Where the full message is read again: the error dialog, or the update window for a prepared update. */
  details: 'dialog' | 'window'
  /** The text the slot shows in full next to its own sentence, given the translated error. */
  expected: (t: ReturnType<typeof labelsFor>, error: string) => string
}

const SCENARIOS: Scenario[] = [
  {
    name: 'a failed download',
    view: 'downloadFailed',
    status: (code) =>
      statusOf({ hasUpdate: true, available: AVAILABLE }, { state: 'failed', targetTag: AVAILABLE.tag, targetDisplay: AVAILABLE.display, errorCode: code, error: 'English server text', errorDetails: TECHNICAL }),
    details: 'dialog',
    expected: (t, error) => t('updates.slot.downloadFailed.detail', { error }),
  },
  {
    name: 'a prepared update whose backup failed',
    view: 'ready',
    status: (code) =>
      statusOf({ hasUpdate: true, available: AVAILABLE }, { state: 'ready', targetTag: AVAILABLE.tag, targetDisplay: AVAILABLE.display, errorCode: code, error: 'English server text', errorDetails: TECHNICAL }),
    details: 'window',
    expected: (t, error) => t('updates.slot.ready.detailFailed', { error }),
  },
  {
    name: 'a dropped booking next to "newest version"',
    view: 'upToDate',
    status: (code) => statusOf({}, { state: 'idle', errorCode: code, error: 'English server text', errorDetails: TECHNICAL }),
    details: 'dialog',
    expected: (_t, error) => error,
  },
]

/** Position and size of the slot and of everything on the page outside of it (a card, a heading, a button, a link, a field). */
async function pageBoxes(page: Page): Promise<Record<string, string>> {
  return page.evaluate(() => {
    const round = (value: number) => Math.round(value * 10) / 10
    const result: Record<string, string> = { 'page width': String(document.documentElement.clientWidth), 'scroll width': String(document.documentElement.scrollWidth) }
    const slot = document.querySelector('[data-testid="update-slot"]')!
    const box = slot.getBoundingClientRect()
    result['slot'] = `x ${round(box.x)}, y ${round(box.y + window.scrollY)}, ${round(box.width)} x ${round(box.height)}`
    // The parts of the slot that are not its text: the status icon tile, the check button
    for (const id of ['update-slot-check']) {
      const part = slot.querySelector(`[data-testid="${id}"]`)!.getBoundingClientRect()
      result[id] = `x ${round(part.x)}, y ${round(part.y + window.scrollY)}, ${round(part.width)} x ${round(part.height)}`
    }
    let index = 0
    for (const element of document.querySelectorAll('main section, main h1, main h2, main label, main input, main button, main a[href]')) {
      if (slot.contains(element)) continue
      const rect = element.getBoundingClientRect()
      if (rect.width === 0 && rect.height === 0) continue
      index += 1
      result[`${element.tagName.toLowerCase()}#${index} ${(element.getAttribute('data-testid') ?? element.textContent ?? '').trim().slice(0, 20)}`] =
        `x ${round(rect.x)}, y ${round(rect.y + window.scrollY)}, ${round(rect.width)} x ${round(rect.height)}`
    }
    return result
  })
}

async function settledBoxes(page: Page): Promise<Record<string, string>> {
  let previous = await pageBoxes(page)
  for (let attempt = 0; attempt < 20; attempt++) {
    await page.waitForTimeout(150)
    const current = await pageBoxes(page)
    if (JSON.stringify(current) === JSON.stringify(previous)) return current
    previous = current
  }
  throw new Error('The layout never settled (still moving after 3 s).')
}

/** The same text with every run of white space as one space (what a reader sees, whatever the line breaks). */
const flat = (text: string) => text.replace(/\s+/g, ' ').trim()

for (const language of LANGUAGES) {
  test.describe(`update slot with the longest error (${language})`, () => {
    const t = labelsFor(language)
    const longest = longestCode(language)

    test.beforeEach(async ({ page, context, browserName }) => {
      await allowClipboard(context, browserName)
      await page.addInitScript((value) => localStorage.setItem('cv.language', value), language)
    })

    for (const scenario of SCENARIOS) {
      test(`${scenario.name}: shown completely and wrapped, copyable in full, and nothing moves (${longest.code})`, async ({ page, browserName }) => {
        let answer: Record<string, unknown> = statusOf()
        await page.route('**/api/updates/status', (route) => route.fulfill({ json: answer }))
        await page.route('**/api/admin/updates/check', (route) => {
          answer = scenario.status(longest.code)
          return route.fulfill({ json: answer })
        })

        await openApp(page, '/about')
        const slot = page.getByTestId('update-slot')
        await expect(slot).toHaveAttribute('data-view', 'upToDate')
        const before = await settledBoxes(page)

        await page.getByTestId('update-slot-check').click()
        await expect(slot).toHaveAttribute('data-view', scenario.view)
        const detail = page.getByTestId('update-slot-detail')
        const expected = scenario.expected(t, longest.text)
        await expect(detail).toContainText(flat(expected))

        // Complete: no ellipsis, no clamp, nothing cut off by an area that hides what overflows, and the text is wider than one line
        await expectNotTruncated(detail, 'the update error in the slot')
        const geometry = await detail.evaluate((element) => {
          const style = getComputedStyle(element)
          return { lineHeight: parseFloat(style.lineHeight), height: element.getBoundingClientRect().height, scrollHeight: element.scrollHeight, clientHeight: element.clientHeight }
        })
        expect(geometry.scrollHeight, 'the text is not clipped inside its box').toBeLessThanOrEqual(geometry.clientHeight + 1)
        expect(geometry.height, 'the long text wraps onto several lines').toBeGreaterThan(geometry.lineHeight * 1.5)
        await expect(detail).not.toContainText('…')

        // Nothing moves: the slot and everything around it keep position and size
        const after = await settledBoxes(page)
        expect(after, `layout changed when the error appeared in the slot (${scenario.view})`).toEqual(before)

        // The full text again, with the complete copy of it
        await page.getByTestId('update-slot-error-details').click()
        if (scenario.details === 'dialog') {
          const dialog = page.getByRole('alertdialog')
          await expect(dialog).toBeVisible()
          const body = dialog.getByTestId('error-dialog')
          await expect(body).toContainText(flat(longest.text))
          await expectNotTruncated(body.locator('p').first(), 'the error in the dialog')
          await dialog.getByTestId('copy-button').click()
          await expect(dialog.getByTestId('copy-button')).toContainText(t('common.copied'))
          const copied = await clipboardText(page, browserName)
          // Firefox and WebKit do not let a test read the clipboard: there the "Copied" confirmation above is all that can be seen
          if (copied !== null) {
            expect(copied).toContain(longest.text)
            expect(copied).toContain(`${t('errors.technical.code')}: ${longest.code}`)
            expect(copied).toContain(TECHNICAL)
          }
          await page.keyboard.press('Escape')
          await expect(dialog).toBeHidden()
        } else {
          // A prepared update: "Details" opens the update window, which holds the error with its own Copy button
          const dialog = page.getByRole('dialog')
          await expect(dialog).toBeVisible()
          const notice = dialog.getByTestId('error-notice')
          await expect(notice).toContainText(flat(longest.text))
          await expectNotTruncated(notice.locator('p').first(), 'the error in the update window')
          await notice.getByRole('button', { name: t('errors.technical.toggle') }).click()
          await notice.getByTestId('copy-button').click()
          await expect(notice.getByTestId('copy-button')).toContainText(t('common.copied'))
          const copied = await clipboardText(page, browserName)
          if (copied !== null) {
            expect(copied).toContain(longest.text)
            expect(copied).toContain(`${t('errors.technical.code')}: ${longest.code}`)
            expect(copied).toContain(TECHNICAL)
          }
          await page.keyboard.press('Escape')
          await expect(dialog).toBeHidden()
        }
      })
    }

    test('a failed search: the long reason is in the dialog in full, copyable, and the slot moves nothing', async ({ page, browserName }) => {
      const reason = `${'The release feed answered with an unexpected document: '.repeat(1)}${'x'.repeat(40)} ${Array.from({ length: 24 }, (_, i) => `field${i}=value${i}`).join(', ')}`
      let answer: Record<string, unknown> = statusOf()
      await page.route('**/api/updates/status', (route) => route.fulfill({ json: answer }))
      await page.route('**/api/admin/updates/check', (route) => {
        answer = statusOf({ state: 'error', error: reason, checkFailedManually: true })
        return route.fulfill({ json: answer })
      })
      await openApp(page, '/about')
      const slot = page.getByTestId('update-slot')
      await expect(slot).toHaveAttribute('data-view', 'upToDate')
      const before = await settledBoxes(page)

      await page.getByTestId('update-slot-check').click()
      await expect(slot).toHaveAttribute('data-view', 'checkFailed')
      await expectNotTruncated(page.getByTestId('update-slot-detail'), 'the failed-search sentence')
      expect(await settledBoxes(page), 'layout changed when the failed search appeared').toEqual(before)

      await page.getByTestId('update-slot-action').click()
      const dialog = page.getByRole('alertdialog')
      await expect(dialog.getByTestId('error-dialog')).toContainText(reason)
      await expectNotTruncated(dialog.getByTestId('error-dialog').locator('p').first(), 'the reason in the dialog')
      await dialog.getByTestId('copy-button').click()
      await expect(dialog.getByTestId('copy-button')).toContainText(t('common.copied'))
      const copied = await clipboardText(page, browserName)
      if (copied !== null) expect(copied).toContain(reason)
    })
  })
}
