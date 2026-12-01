// The anchors of the manual: ONE function turns a heading into its id. The HTML manual (scripts/handbook-html.ts) writes these ids
// onto its headings, and the unit test of the frontend (features/help/anchors.test.ts) computes them from the Markdown sources to
// check that every anchor the app links to exists in every language. Both import this file, so they can never disagree.
// No dependencies on purpose: it runs in the build container, in Node and in Vitest alike.

/** The Markdown without its front matter (the block between the first two "---" lines). */
export function stripFrontMatter(markdown: string): string {
  const text = markdown.replace(/\r\n/g, '\n')
  const match = /^---\n[\s\S]*?\n---\n/.exec(text)
  return match ? text.slice(match[0].length) : text
}

/**
 * The id of a heading: its words in lower case with ASCII letters and digits, joined by hyphens, without the number in front
 * ("8.6 Vorschau, Design und Export" -> "vorschau-design-und-export"). The number is left out on purpose: inserting a section
 * renumbers the ones behind it, which must not move an anchor; renaming a heading does (and the test then fails loudly).
 */
export function headingSlug(text: string): string {
  const slug = text
    .replace(/^\d+(?:\.\d+)*\s+/, '')
    .toLowerCase()
    .replace(/ß/g, 'ss')
    .normalize('NFKD')
    .replace(/[̀-ͯ]/g, '')
    .replace(/[^a-z0-9]+/g, '-')
    .replace(/^-+|-+$/g, '')
  return slug || 'abschnitt'
}

/** The text of every heading (ATX style, "# " to "###### ") in document order; headings inside fenced code are not headings. */
export function headingTexts(markdown: string): string[] {
  const texts: string[] = []
  let fence: string | null = null
  for (const line of stripFrontMatter(markdown).split('\n')) {
    const marker = /^ {0,3}(`{3,}|~{3,})/.exec(line)
    if (marker) {
      const mark = marker[1]!
      if (fence === null) fence = mark[0]!
      else if (mark[0] === fence) fence = null
      continue
    }
    if (fence !== null) continue
    const heading = /^ {0,3}#{1,6}[ \t]+(.*?)(?:[ \t]+#+)?[ \t]*$/.exec(line)
    if (heading) texts.push(heading[1]!)
  }
  return texts
}

/** The ids of all headings in document order; a repeated slug gets "-2", "-3" ... so every id is unique in the page. */
export function headingIds(markdown: string): string[] {
  const used = new Set<string>()
  return headingTexts(markdown).map((text) => {
    const slug = headingSlug(text)
    let id = slug
    for (let n = 2; used.has(id); n++) id = `${slug}-${n}`
    used.add(id)
    return id
  })
}
