import { mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { DatabaseSync } from 'node:sqlite'
import { inflateRawSync } from 'node:zlib'
import { expect } from '@playwright/test'
import type { Locator, Page } from '@playwright/test'

// Helpers for the checks that go beyond a journey: complete messages, contrast of what is really rendered, edited backup files.

/** The database of a backup: the file itself for an old database-only backup, else the entry app.db of the archive. */
export function databaseOfBackup(backup: Buffer): Buffer {
  if (backup.subarray(0, 4).toString('latin1') !== 'PK\u0003\u0004') return backup
  const end = backup.lastIndexOf(Buffer.from([0x50, 0x4b, 0x05, 0x06]))
  let offset = backup.readUInt32LE(end + 16)
  for (let index = backup.readUInt16LE(end + 10); index > 0; index--) {
    const nameLength = backup.readUInt16LE(offset + 28)
    const name = backup.toString('utf8', offset + 46, offset + 46 + nameLength)
    if (name === 'app.db') {
      const local = backup.readUInt32LE(offset + 42)
      const start = local + 30 + backup.readUInt16LE(local + 26) + backup.readUInt16LE(local + 28)
      const data = backup.subarray(start, start + backup.readUInt32LE(offset + 20))
      return backup.readUInt16LE(offset + 10) === 8 ? inflateRawSync(data) : Buffer.from(data)
    }
    offset += 46 + nameLength + backup.readUInt16LE(offset + 30) + backup.readUInt16LE(offset + 32)
  }
  throw new Error('The backup archive has no app.db.')
}

/**
 * A genuine backup with one SQL statement added (an extra table, an extra trigger): what somebody who edits a backup by hand
 * and uploads it again would produce. Written to a temporary file and read back, the folder is removed afterwards.
 */
export function editBackup(genuine: Buffer, statement: string): Buffer {
  const folder = mkdtempSync(join(tmpdir(), 'cv-e2e-edited-'))
  try {
    const path = join(folder, 'edited.db')
    writeFileSync(path, databaseOfBackup(genuine))
    const database = new DatabaseSync(path)
    // Plain journal mode, so everything lives in the one file that is read back
    database.exec('PRAGMA journal_mode = DELETE')
    database.exec(statement)
    database.close()
    return readFileSync(path)
  } finally {
    rmSync(folder, { recursive: true, force: true })
  }
}

/**
 * A message is shown in full: nothing clips it (no ellipsis, no line clamp, no hidden overflow that cuts text off) on the
 * element or any ancestor, and its box is not wider than the window. Scrolling containers (a dialog body that scrolls
 * internally) are fine: nothing is lost there.
 */
export async function expectNotTruncated(locator: Locator, what = 'message') {
  const problems = await locator.evaluate((element) => {
    const found: string[] = []
    for (let node: Element | null = element; node && node !== document.documentElement; node = node.parentElement) {
      const style = getComputedStyle(node)
      const label = node.tagName.toLowerCase() + (node.getAttribute('data-testid') ? '[' + node.getAttribute('data-testid') + ']' : '')
      if (style.textOverflow === 'ellipsis') found.push(label + ': text-overflow: ellipsis')
      const clamp = style.getPropertyValue('-webkit-line-clamp')
      if (clamp !== '' && clamp !== 'none') found.push(label + ': line-clamp')
      const cutsX = style.overflowX === 'hidden' && node.scrollWidth > node.clientWidth + 1
      const cutsY = style.overflowY === 'hidden' && node.scrollHeight > node.clientHeight + 1
      if (cutsX || cutsY) found.push(label + ': overflow hidden cuts ' + node.scrollWidth + 'x' + node.scrollHeight + ' down to ' + node.clientWidth + 'x' + node.clientHeight)
    }
    if (element.getBoundingClientRect().right > document.documentElement.clientWidth + 1) found.push('wider than the window')
    return found
  })
  expect(problems, what + ' is cut off').toEqual([])
}

export interface ContrastFinding {
  text: string
  ratio: number
  needed: number
  foreground: string
  background: string
  where: string
}

/**
 * Walks every visible piece of text on the page, works out its real colour and the real background behind it (all translucent
 * layers of the ancestors composited), and returns the pieces below WCAG 2.x (4.5:1; 3:1 for large text: 24 px, or 18.66 px
 * bold). Disabled controls are exempt (WCAG). Text that is faded (mid-animation or deliberately translucent) and text over an image
 * is counted separately as unmeasured.
 *
 * Backgrounds: the fill of a card that is painted by a full-size `::before` (the corner-host cards and windows) counts like a background
 * colour. A gradient contributes every one of its colour stops (the worst case); that bound is exact for ordinary gradients, but too
 * pessimistic where several translucent gradients lie on top of each other (the glows of the sign-in page: it composites each glow at its
 * full strength at every point, which never happens). Text over such a stack is measured on what is really drawn instead: the text is made
 * invisible, the element is photographed, and the pixel with the lowest contrast behind the text counts (what WCAG measures).
 */
export async function scanTextContrast(page: Page, scope?: Locator): Promise<{ measured: number; unmeasured: number; unmeasuredTexts: string[]; findings: ContrastFinding[] }> {
  const root = scope ? await scope.elementHandle() : null
  const scan = await page.evaluate((rootElement) => {
    const canvas = document.createElement('canvas')
    canvas.width = canvas.height = 1
    const context = canvas.getContext('2d', { willReadFrequently: true })!
    type Rgba = [number, number, number, number]
    const parse = (value: string): Rgba => {
      context.clearRect(0, 0, 1, 1)
      context.fillStyle = '#000'
      context.fillStyle = value
      context.fillRect(0, 0, 1, 1)
      const [r, g, b, a] = context.getImageData(0, 0, 1, 1).data
      return [r!, g!, b!, a! / 255]
    }
    const over = (top: Rgba, bottom: Rgba): Rgba => {
      const alpha = top[3] + bottom[3] * (1 - top[3])
      if (alpha === 0) return [0, 0, 0, 0]
      const mixed = [0, 1, 2].map((i) => (top[i]! * top[3] + bottom[i]! * bottom[3] * (1 - top[3])) / alpha)
      return [mixed[0]!, mixed[1]!, mixed[2]!, alpha]
    }
    const channel = (value: number) => {
      const s = value / 255
      return s <= 0.03928 ? s / 12.92 : ((s + 0.055) / 1.055) ** 2.4
    }
    const luminance = (c: Rgba) => 0.2126 * channel(c[0]) + 0.7152 * channel(c[1]) + 0.0722 * channel(c[2])
    const ratio = (a: Rgba, b: Rgba) => {
      const l1 = luminance(a)
      const l2 = luminance(b)
      return (Math.max(l1, l2) + 0.05) / (Math.min(l1, l2) + 0.05)
    }
    const text = (c: Rgba) => 'rgb(' + c.slice(0, 3).map(Math.round).join(', ') + ')'

    /** What can be behind an element: the colours (worst cases) and how many translucent gradient layers they still depend on. */
    interface Backdrop {
      colors: Rgba[]
      glows: number
    }
    /**
     * The colours that can be behind an element: translucent layers composited bottom-up. A gradient contributes every one of its
     * colour stops (the worst case is measured); an image (url) cannot be measured and gives null.
     */
    const backdropOf = (element: Element | null): Backdrop | null => {
      if (!element) return { colors: [[255, 255, 255, 1]], glows: 0 }
      const style = getComputedStyle(element)
      const own = parse(style.backgroundColor)
      let below: Backdrop | null
      if (own[3] === 1) below = { colors: [own], glows: 0 }
      else {
        const parent = backdropOf(element.parentElement)
        below = parent ? { colors: parent.colors.map((color) => over(own, color)), glows: parent.glows } : null
      }
      if (!below) return null
      let current: Backdrop = below
      if (style.backgroundImage !== 'none') {
        // Layers are listed top first; each one is composited over what is below it (an opaque layer hides everything under it).
        const layers: string[] = []
        let depth = 0
        let start = 0
        const source = style.backgroundImage
        for (let index = 0; index < source.length; index++) {
          if (source[index] === '(') depth++
          else if (source[index] === ')') depth--
          else if (source[index] === ',' && depth === 0) {
            layers.push(source.slice(start, index))
            start = index + 1
          }
        }
        layers.push(source.slice(start))
        for (const layer of layers.reverse()) {
          if (!/gradient\(/.test(layer) || /url\(/.test(layer)) return null
          const stops = (layer.match(/(rgba?\([^)]*\)|color\([^)]*\)|oklch\([^)]*\)|oklab\([^)]*\)|lab\([^)]*\)|lch\([^)]*\)|hsla?\([^)]*\)|#[0-9a-fA-F]{3,8})/g) ?? []).map(parse)
          const opaque = stops.every((stop) => stop[3] === 1)
          const next = current.colors.flatMap((color) => stops.map((stop) => over(stop, color)))
          current = {
            colors: [...new Map(next.map((color) => [color.map((value) => Math.round(value)).join(','), color] as const)).values()].slice(0, 400),
            glows: opaque ? 0 : current.glows + 1,
          }
        }
      }
      // A card painted by a full-size ::before (corner-host): its fill lies over the element's own background
      const pseudo = getComputedStyle(element, '::before')
      if (pseudo.content !== 'none' && pseudo.position === 'absolute' && [pseudo.top, pseudo.right, pseudo.bottom, pseudo.left].every((side) => side === '0px')) {
        const fill = parse(pseudo.backgroundColor)
        if (fill[3] > 0) current = { colors: current.colors.map((color) => over(fill, color)), glows: fill[3] === 1 ? 0 : current.glows }
      }
      return current
    }
    const faded = (element: Element) => {
      for (let node: Element | null = element; node; node = node.parentElement) if (Number(getComputedStyle(node).opacity) < 1) return true
      return false
    }

    const findings: ContrastFinding[] = []
    const sampled: { id: number; foreground: [number, number, number, number]; needed: number; text: string; where: string }[] = []
    let measured = 0
    let unmeasured = 0
    const unmeasuredTexts: string[] = []
    const start: Element = (rootElement as Element | null) ?? document.body
    const walker = document.createTreeWalker(start, NodeFilter.SHOW_TEXT)
    const seen = new Set<Element>()
    for (let node = walker.nextNode(); node; node = walker.nextNode()) {
      const element = node.parentElement
      if (!element || seen.has(element) || !node.textContent?.trim()) continue
      seen.add(element)
      if (['SCRIPT', 'STYLE', 'NOSCRIPT'].includes(element.tagName)) continue
      const style = getComputedStyle(element)
      const box = element.getBoundingClientRect()
      if (style.visibility === 'hidden' || style.display === 'none' || box.width === 0 || box.height === 0) continue
      if (element.closest('.sr-only, [aria-hidden="true"]')) continue
      if (element.closest(':disabled, [aria-disabled="true"], fieldset:disabled')) continue
      if (faded(element)) {
        unmeasured++
        continue
      }
      const backdrop = backdropOf(element)
      if (!backdrop) {
        unmeasured++
        unmeasuredTexts.push(node.textContent.trim().slice(0, 30))
        continue
      }
      const size = parseFloat(style.fontSize)
      const bold = Number(style.fontWeight) >= 700
      const needed = size >= 24 || (size >= 18.66 && bold) ? 3 : 4.5
      measured++
      const where = element.tagName.toLowerCase() + '.' + String(element.className).split(/\s+/).slice(0, 3).join('.')
      // Several translucent gradients on top of each other: measured on the drawn pixels afterwards
      if (backdrop.glows >= 2) {
        const id = sampled.length
        // The colour is read before the mark is set: the mark makes the text invisible while the photographs are taken
        const foreground = parse(style.color)
        element.setAttribute('data-contrast-sample', String(id))
        sampled.push({ id, foreground, needed, text: node.textContent.trim().slice(0, 50), where })
        continue
      }
      // The worst case over everything that can be behind the text
      let value = Infinity
      let worst: { foreground: Rgba; background: Rgba } | null = null
      for (const candidate of backdrop.colors) {
        const foreground = over(parse(style.color), candidate)
        const current = ratio(foreground, candidate)
        if (current < value) {
          value = current
          worst = { foreground, background: candidate }
        }
      }
      const foreground = worst!.foreground
      const background = worst!.background
      if (value < needed) {
        findings.push({
          text: node.textContent.trim().slice(0, 50),
          ratio: Math.round(value * 100) / 100,
          needed,
          foreground: text(foreground),
          background: text(background),
          where,
        })
      }
    }
    return { measured, unmeasured, unmeasuredTexts: unmeasuredTexts.slice(0, 10), findings, sampled }
  }, root)

  const { sampled, ...result } = scan
  if (sampled.length === 0) return result

  // Text over stacked translucent gradients: photograph each element with its text made invisible and take the worst pixel behind it.
  const photos: { b64: string; item: (typeof sampled)[number] }[] = []
  const hideText = await page.addStyleTag({ content: '[data-contrast-sample] { color: transparent !important; -webkit-text-fill-color: transparent !important; text-shadow: none !important; }' })
  try {
    for (const item of sampled) {
      const shot = await page.locator(`[data-contrast-sample="${item.id}"]`).screenshot({ animations: 'disabled' })
      photos.push({ b64: shot.toString('base64'), item })
    }
  } finally {
    await hideText.evaluate((style) => (style as Element).remove())
    await page.evaluate(() => {
      for (const element of document.querySelectorAll('[data-contrast-sample]')) element.removeAttribute('data-contrast-sample')
    })
  }
  // The pictures are read in a blank page of the same browser (the app's own policy allows no data: images)
  const reader = await page.context().newPage()
  try {
    const answers = await reader.evaluate(
      async (inputs) => {
        const channel = (value: number) => {
          const s = value / 255
          return s <= 0.03928 ? s / 12.92 : ((s + 0.055) / 1.055) ** 2.4
        }
        const luminance = (r: number, g: number, b: number) => 0.2126 * channel(r) + 0.7152 * channel(g) + 0.0722 * channel(b)
        const found: { ratio: number; background: string; foreground: string }[] = []
        for (const input of inputs) {
          const image = new Image()
          image.src = `data:image/png;base64,${input.b64}`
          await image.decode()
          const surface = document.createElement('canvas')
          surface.width = image.width
          surface.height = image.height
          const drawing = surface.getContext('2d', { willReadFrequently: true })!
          drawing.drawImage(image, 0, 0)
          const pixels = drawing.getImageData(0, 0, image.width, image.height).data
          const [fr, fg, fb, fa] = input.foreground as [number, number, number, number]
          let lowest = Infinity
          let background = ''
          let drawn = ''
          for (let index = 0; index < pixels.length; index += 4) {
            const r = pixels[index]!
            const g = pixels[index + 1]!
            const b = pixels[index + 2]!
            // The text colour over this pixel (a translucent text colour lets it show through)
            const mr = fr * fa + r * (1 - fa)
            const mg = fg * fa + g * (1 - fa)
            const mb = fb * fa + b * (1 - fa)
            const l1 = luminance(mr, mg, mb)
            const l2 = luminance(r, g, b)
            const value = (Math.max(l1, l2) + 0.05) / (Math.min(l1, l2) + 0.05)
            if (value < lowest) {
              lowest = value
              background = `rgb(${r}, ${g}, ${b})`
              drawn = `rgb(${Math.round(mr)}, ${Math.round(mg)}, ${Math.round(mb)})`
            }
          }
          found.push({ ratio: lowest, background, foreground: drawn })
        }
        return found
      },
      photos.map((photo) => ({ b64: photo.b64, foreground: photo.item.foreground })),
    )
    const findings = [...result.findings]
    answers.forEach((answer, index) => {
      const item = photos[index]!.item
      if (answer.ratio < item.needed) {
        findings.push({ text: item.text, ratio: Math.round(answer.ratio * 100) / 100, needed: item.needed, foreground: answer.foreground, background: answer.background, where: item.where })
      }
    })
    return { ...result, findings }
  } finally {
    await reader.close()
  }
}

/**
 * Waits until the fractional opacities on the page stop changing (entrance fades are over): measuring earlier would see
 * half-transparent text. Elements that stay translucent on purpose do not hold it up. An empty page is not calm, it is not there yet
 * (the app first asks the server what to show): two empty looks in a row must not count as "nothing is moving".
 */
export async function waitForCalmPage(page: Page) {
  let previous = ''
  await expect
    .poll(async () => {
      const current = await page.evaluate(() =>
        [...document.querySelectorAll<HTMLElement>('body *')]
          .map((element, index) => ({ index, opacity: Number(getComputedStyle(element).opacity) }))
          .filter((entry) => entry.opacity > 0 && entry.opacity < 1)
          .map((entry) => entry.index + ':' + entry.opacity.toFixed(2))
          .join(','),
      )
      const hasContent = await page.evaluate(() => (document.body.innerText ?? '').trim().length > 0)
      const calm = hasContent && current === previous
      previous = current
      return calm
    })
    .toBe(true)
}
