// Renders the user manual from Markdown to ONE self-contained HTML file that the app shows in a frame, at the section of the page
// the reader is on (the server serves it with a strict policy: no scripts, no network, images inline). Same source as the PDF
// (scripts/konzept-pdf.ts), but made for reading on a screen: contents list on the side, light and dark colours of the app, headings
// with stable ids. The ids come from scripts/handbook-anchors.ts, the one place that decides them (the unit test of the frontend
// checks the links of the app against the same function). Runs in the container of scripts/build-konzept.ps1 (marked is installed
// into a temporary folder there):
//   node handbook-html.ts <source.md> <target.html>
// Front matter (--- key: value ---): title, subtitle, version, date, lang. Chapters "# 1 Title", sections "## 1.1 Title".
// Callouts: "> [!HINWEIS] ..." (German) or "> [!NOTE] ..." (English), also TIPP/TIP, WARNUNG/WARNING, OFFEN/OPEN, ENTSCHEIDUNG/DECISION.
// Figures: an image alone in its paragraph becomes a numbered figure. A missing image file stops the build.
import { existsSync, readFileSync, writeFileSync } from 'node:fs';
import { dirname, extname, resolve } from 'node:path';
import { Marked } from 'marked';
import { headingIds, stripFrontMatter } from './handbook-anchors.ts';

const [source, target] = process.argv.slice(2);
if (!source || !target) {
  console.error('Aufruf: node handbook-html.ts <quelle.md> <ziel.html>');
  process.exit(2);
}

const raw = readFileSync(source, 'utf8').replace(/\r\n/g, '\n');
const markdown = stripFrontMatter(raw);
const meta: Record<string, string> = {};
const frontMatter = /^---\n([\s\S]*?)\n---\n/.exec(raw);
if (frontMatter) {
  for (const line of frontMatter[1]!.split('\n')) {
    const match = /^(\w+):\s*(.*)$/.exec(line);
    if (match) meta[match[1]!] = match[2]!.trim();
  }
}
const lang = meta.lang === 'en' ? 'en' : 'de';
const en = lang === 'en';
const escape = (text: unknown) =>
  String(text).replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;');

const CALLOUTS: Record<string, [string, string]> = {
  HINWEIS: ['note', 'Hinweis'], NOTE: ['note', 'Note'],
  TIPP: ['tip', 'Tipp'], TIP: ['tip', 'Tip'],
  WARNUNG: ['warn', 'Warnung'], WARNING: ['warn', 'Warning'],
  OFFEN: ['open', 'Offen'], OPEN: ['open', 'Open'],
  ENTSCHEIDUNG: ['decision', 'Entscheidung'], DECISION: ['decision', 'Decision'],
};

// Images are embedded as data URIs: the page has no network and no second file
const MIME: Record<string, string> = { '.png': 'image/png', '.jpg': 'image/jpeg', '.jpeg': 'image/jpeg', '.svg': 'image/svg+xml', '.webp': 'image/webp' };
const embedImage = (href: string) => {
  if (/^data:/i.test(href)) return href;
  if (/^https?:/i.test(href)) throw new Error(`Externes Bild nicht erlaubt (das Handbuch muss offline funktionieren): ${href}`);
  const file = resolve(dirname(source), decodeURI(href));
  if (!existsSync(file)) throw new Error(`Bild nicht gefunden: ${href} (gesucht unter ${file})`);
  const mime = MIME[extname(file).toLowerCase()];
  if (!mime) throw new Error(`Unbekanntes Bildformat: ${href}`);
  return `data:${mime};base64,${readFileSync(file).toString('base64')}`;
};

// The ids come from the shared function, in document order; the renderer takes the next one for every heading it meets
const ids = headingIds(markdown);
let next = 0;
const toc: { level: number; id: string; number: string; title: string }[] = [];
let figureNo = 0;
const figureLabel = en ? 'Figure' : 'Abbildung';

const marked = new Marked({
  renderer: {
    heading(this: any, token: any) {
      const id = ids[next++];
      if (!id) throw new Error('Mehr Überschriften als die gemeinsame Anker-Funktion kennt.');
      const numbered = /^(\d+(?:\.\d+)*)\s+(.*)$/.exec(token.text);
      const number = numbered ? numbered[1]! : '';
      const title = numbered ? numbered[2]! : token.text;
      if (token.depth <= 2) toc.push({ level: token.depth, id, number, title });
      const label = number ? `<span class="no">${escape(number)}</span>` : '';
      return `<h${token.depth} id="${id}">${label}${this.parser.parseInline(token.tokens).replace(/^\d+(?:\.\d+)*\s+/, '')}</h${token.depth}>\n`;
    },
    paragraph(this: any, token: any) {
      const parts = token.tokens.filter((t: any) => !(t.type === 'text' && !t.text.trim()));
      if (parts.length === 1 && parts[0].type === 'image') {
        const image = parts[0];
        figureNo += 1;
        return `<figure><img src="${embedImage(image.href)}" alt="${escape(image.text)}"><figcaption><span class="fig-no">${figureLabel} ${figureNo}:</span> ${escape(image.text)}</figcaption></figure>\n`;
      }
      return `<p>${this.parser.parseInline(token.tokens)}</p>\n`;
    },
    image(token: any) {
      return `<img src="${embedImage(token.href)}" alt="${escape(token.text)}">`;
    },
    link(this: any, token: any) {
      const inner = this.parser.parseInline(token.tokens);
      const href = String(token.href);
      // Only web addresses and links inside the page; anything else (javascript:, data:, file:) stays plain text
      if (/^https?:\/\//i.test(href)) return `<a href="${escape(href)}" target="_blank" rel="noopener noreferrer">${inner}</a>`;
      if (href.startsWith('#')) return `<a href="${escape(href)}">${inner}</a>`;
      return inner;
    },
    // Raw HTML in the source is shown as text, never run: the manual is plain Markdown
    html(token: any) {
      return escape(token.text);
    },
    blockquote(this: any, token: any) {
      const marker = /^\s*\[!(\w+)\]\s*/.exec(token.text);
      const callout = marker ? CALLOUTS[marker[1]!.toUpperCase()] : null;
      let inner = this.parser.parse(token.tokens);
      if (!callout) return `<blockquote>${inner}</blockquote>\n`;
      inner = inner.replace(/\[!\w+\]\s*/, '');
      return `<blockquote class="callout ${callout[0]}"><p class="callout-head">${callout[1]}</p>${inner}</blockquote>\n`;
    },
    table(this: any, token: any) {
      const head = token.header.map((cell: any) => `<th>${this.parser.parseInline(cell.tokens)}</th>`).join('');
      const rows = token.rows
        .map((row: any[]) => `<tr>${row.map((cell: any) => `<td>${this.parser.parseInline(cell.tokens)}</td>`).join('')}</tr>`)
        .join('');
      return `<div class="table"><table><thead><tr>${head}</tr></thead><tbody>${rows}</tbody></table></div>\n`;
    },
  },
});
const content = marked.parse(markdown) as string;
if (next !== ids.length) {
  throw new Error(`Die Zahl der Überschriften stimmt nicht (gerendert ${next}, gezählt ${ids.length}): die Anker-Funktion und der Renderer sehen verschiedene Überschriften.`);
}

const tocHtml = toc
  .map((entry) =>
    entry.level === 1
      ? `<li class="l1"><a href="#${entry.id}"><span class="no">${escape(entry.number)}</span>${escape(entry.title)}</a></li>`
      : `<li class="l2"><a href="#${entry.id}">${escape(entry.title)}</a></li>`,
  )
  .join('');

// The colours are those of the app (frontend/src/styles/tokens.css), in both themes. The server sets data-theme to "light" or
// "dark" from the app's current theme; as a file opened on its own ("auto") the system setting decides.
const css = `
:root, [data-theme='light'] {
  color-scheme: light;
  --bg: #f4f1e8; --surface: #ffffff; --surface-2: #f8f6f0; --line: #dad3c1; --line-strong: #857f6c;
  --ink: #14213d; --ink-muted: #4e5568; --link: #24478f; --indicator: #2b4170; --select-bg: #e3e9f6; --select-ink: #1b2f5e;
  --note-bg: #e3e9f6; --note-ink: #1b2f5e; --tip-bg: #e4f3e8; --tip-ink: #14602e; --warn-bg: #fbeae8; --warn-ink: #8e1b15;
  --open-bg: #fbf1db; --open-ink: #6b4a08; --decision-bg: #ece6f7; --decision-ink: #46308a;
}
[data-theme='dark'] {
  color-scheme: dark;
  --bg: #0d1322; --surface: #151d33; --surface-2: #1b2440; --line: #2a355a; --line-strong: #7280a8;
  --ink: #f3eee2; --ink-muted: #a8b1c8; --link: #9db5ee; --indicator: #93adea; --select-bg: #24325c; --select-ink: #e3eaff;
  --note-bg: #24325c; --note-ink: #e3eaff; --tip-bg: #16301f; --tip-ink: #86dba1; --warn-bg: #3a1a1f; --warn-ink: #ffb4ad;
  --open-bg: #3a301a; --open-ink: #f0cf86; --decision-bg: #33295c; --decision-ink: #ddd2ff;
}
@media (prefers-color-scheme: dark) {
  [data-theme='auto'] {
    color-scheme: dark;
    --bg: #0d1322; --surface: #151d33; --surface-2: #1b2440; --line: #2a355a; --line-strong: #7280a8;
    --ink: #f3eee2; --ink-muted: #a8b1c8; --link: #9db5ee; --indicator: #93adea; --select-bg: #24325c; --select-ink: #e3eaff;
    --note-bg: #24325c; --note-ink: #e3eaff; --tip-bg: #16301f; --tip-ink: #86dba1; --warn-bg: #3a1a1f; --warn-ink: #ffb4ad;
    --open-bg: #3a301a; --open-ink: #f0cf86; --decision-bg: #33295c; --decision-ink: #ddd2ff;
  }
}
* { box-sizing: border-box; }
body { margin: 0; background: var(--bg); color: var(--ink); font: 16px/1.65 Inter, "Segoe UI", system-ui, -apple-system, sans-serif; }
.layout { display: grid; grid-template-columns: 19rem minmax(0, 1fr); min-height: 100vh; }
nav.toc { position: sticky; top: 0; align-self: start; height: 100vh; overflow-y: auto; padding: 1.25rem 0.75rem 2rem; background: var(--surface); border-right: 1px solid var(--line); }
nav.toc p { margin: 0 0.75rem 0.75rem; font-weight: 600; color: var(--ink-muted); font-size: 0.8125rem; letter-spacing: 0.04em; text-transform: uppercase; }
nav.toc ol { list-style: none; margin: 0; padding: 0; }
nav.toc a { display: block; padding: 0.3rem 0.75rem; color: var(--ink); text-decoration: none; font-size: 0.875rem; line-height: 1.4; border-radius: 2px; }
nav.toc a:hover { color: var(--link); text-decoration: underline; }
nav.toc .l1 a { margin-top: 0.5rem; font-weight: 600; }
nav.toc .l2 a { padding-left: 1.75rem; color: var(--ink-muted); }
nav.toc .no { display: inline-block; min-width: 1.6rem; color: var(--ink-muted); font-weight: 600; }
a:focus-visible { outline: 2px solid var(--indicator); outline-offset: 2px; }
main { min-width: 0; padding: 2rem clamp(1.25rem, 4vw, 3.5rem) 5rem; }
main > * { max-width: 62rem; }
.doc-head { margin-bottom: 2rem; padding-bottom: 1.25rem; border-bottom: 1px solid var(--line); }
.doc-title { margin: 0; font-size: 1.875rem; font-weight: 600; line-height: 1.2; }
.doc-meta { margin: 0.4rem 0 0; color: var(--ink-muted); font-size: 0.9375rem; }
h1, h2, h3, h4 { scroll-margin-top: 1.25rem; line-height: 1.3; font-weight: 600; }
h1 { margin: 3.25rem 0 1rem; padding-top: 1.5rem; border-top: 1px solid var(--line); font-size: 1.75rem; }
h1:first-of-type { margin-top: 0; padding-top: 0; border-top: 0; }
h2 { margin: 2.25rem 0 0.75rem; font-size: 1.3125rem; }
h3 { margin: 1.75rem 0 0.5rem; font-size: 1.0625rem; }
h1 .no, h2 .no { margin-right: 0.6rem; color: var(--ink-muted); font-weight: 600; }
/* The section the link pointed at: a thin straight line on its left edge */
:target { box-shadow: -4px 0 0 var(--indicator); }
p, ul, ol { margin: 0 0 1rem; }
ul, ol { padding-left: 1.5rem; }
li { margin: 0.25rem 0; }
a { color: var(--link); }
code { font: 0.875em/1.4 "JetBrains Mono", Consolas, "DejaVu Sans Mono", monospace; background: var(--surface-2); border: 1px solid var(--line); border-radius: 2px; padding: 0.05em 0.35em; overflow-wrap: anywhere; }
pre { margin: 0 0 1.25rem; padding: 0.9rem 1.1rem; background: var(--surface-2); border: 1px solid var(--line); border-radius: 4px; overflow-x: auto; font-size: 0.8125rem; line-height: 1.5; }
pre code { background: none; border: 0; padding: 0; font-size: inherit; overflow-wrap: normal; }
.table { margin: 0 0 1.25rem; overflow-x: auto; }
table { border-collapse: collapse; width: 100%; font-size: 0.9375rem; background: var(--surface); }
th, td { padding: 0.5rem 0.75rem; border: 1px solid var(--line); text-align: left; vertical-align: top; }
th { background: var(--surface-2); font-weight: 600; }
blockquote { margin: 0 0 1.25rem; padding: 0.75rem 1rem; background: var(--surface); border-left: 3px solid var(--line-strong); color: var(--ink); }
blockquote > :last-child { margin-bottom: 0; }
.callout-head { margin: 0 0 0.35rem; font-size: 0.8125rem; font-weight: 700; letter-spacing: 0.06em; text-transform: uppercase; }
.callout.note { background: var(--note-bg); border-left-color: var(--note-ink); } .callout.note .callout-head { color: var(--note-ink); }
.callout.tip { background: var(--tip-bg); border-left-color: var(--tip-ink); } .callout.tip .callout-head { color: var(--tip-ink); }
.callout.warn { background: var(--warn-bg); border-left-color: var(--warn-ink); } .callout.warn .callout-head { color: var(--warn-ink); }
.callout.open { background: var(--open-bg); border-left-color: var(--open-ink); } .callout.open .callout-head { color: var(--open-ink); }
.callout.decision { background: var(--decision-bg); border-left-color: var(--decision-ink); } .callout.decision .callout-head { color: var(--decision-ink); }
figure { margin: 1.25rem 0 1.75rem; }
figure img, p > img { display: block; max-width: 100%; height: auto; border: 1px solid var(--line); border-radius: 4px; }
figcaption { margin-top: 0.5rem; color: var(--ink-muted); font-size: 0.875rem; }
.fig-no { font-weight: 600; color: var(--ink); }
hr { border: 0; border-top: 1px solid var(--line); margin: 2rem 0; }
@media (max-width: 860px) {
  .layout { grid-template-columns: minmax(0, 1fr); }
  nav.toc { position: static; height: auto; max-height: 40vh; border-right: 0; border-bottom: 1px solid var(--line); }
}
`;

const brand = meta.title ?? 'Vitafolio';
const heading = [brand, meta.subtitle].filter(Boolean).join(' · ');
const facts = [meta.version && `Version ${meta.version}`, meta.date].filter(Boolean).join(' · ');
// A policy for the file opened on its own as well; the server sends the same one as a header
const policy = "default-src 'none'; style-src 'unsafe-inline'; img-src data:; base-uri 'none'; form-action 'none'";
const html = `<!doctype html>
<html lang="${lang}" data-theme="auto">
<head>
<meta charset="utf-8">
<meta http-equiv="Content-Security-Policy" content="${policy}">
<meta name="viewport" content="width=device-width, initial-scale=1">
<meta name="color-scheme" content="light dark">
<title>${escape(heading)}</title>
<style>${css}</style>
</head>
<body>
<div class="layout">
<nav class="toc" aria-label="${en ? 'Contents' : 'Inhalt'}"><p>${en ? 'Contents' : 'Inhalt'}</p><ol>${tocHtml}</ol></nav>
<main>
<header class="doc-head"><p class="doc-title">${escape(heading)}</p>${facts ? `<p class="doc-meta">${escape(facts)}</p>` : ''}</header>
${content}
</main>
</div>
</body>
</html>
`;
writeFileSync(target, html, 'utf8');
console.log(`HTML geschrieben: ${target} (${ids.length} Überschriften, ${figureNo} Abbildungen, ${(html.length / 1024).toFixed(0)} KB)`);
