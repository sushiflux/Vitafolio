import {
  IconAlertTriangle,
  IconBolt,
  IconBrandReact,
  IconCheck,
  IconCode,
  IconCopy,
  IconDeviceDesktop,
  IconFileText,
  IconLink,
  IconListDetails,
  IconRefresh,
  IconWorld,
} from '@tabler/icons-react'
import { Component } from 'react'
import type { ErrorInfo, ReactNode } from 'react'
import { useCopy } from '../hooks/useCopy'

interface Props {
  children?: ReactNode
}

type Tab = 'stack' | 'context'

interface StackFrame {
  function: string
  file: string
  line: string
  column: string
  raw: string
}

interface State {
  hasError: boolean
  error: Error | null
  errorInfo: ErrorInfo | null
  /** The running version, asked from the server after the crash (best effort; the app itself may be what broke). */
  version: string | null
  /** When the crash happened, so the copied report carries the time of the failure and not of the click. */
  time: string
  activeTab: Tab
  activeFrameIndex: number
}

const TABS: Tab[] = ['stack', 'context']

/** The crash pages are always English (they must work when the language resources are what broke). */
const COPY_LABELS = { copy: 'Copy', copied: 'Copied', failed: 'Copy failed' }

export function parseStack(stack?: string): StackFrame[] {
  if (!stack) return []
  return stack
    .split('\n')
    .filter((line) => line.trim().startsWith('at '))
    .map((line) => {
      const match = line.match(/at\s+(.*?)\s+\((.*?):(\d+):(\d+)\)/) || line.match(/at\s+(.*?):(\d+):(\d+)/)
      if (match && match.length === 5) {
        return {
          function: match[1] === '?' ? '<anonymous>' : (match[1] ?? ''),
          file: match[2] ?? '',
          line: match[3] ?? '0',
          column: match[4] ?? '0',
          raw: line.trim(),
        }
      }
      return { function: line.replace('at ', '').trim(), file: 'unknown', line: '0', column: '0', raw: line.trim() }
    })
}

/** The complete text the copy button puts on the clipboard: message, stack, component stack, version, URL, time. */
export function buildCrashReport(state: Pick<State, 'error' | 'errorInfo' | 'version' | 'time'>): string {
  const { error, errorInfo } = state
  return [
    `Error: ${error?.name ?? 'Error'}: ${error?.message || 'Unknown error'}`,
    `Version: ${state.version ?? 'unknown'}`,
    `URL: ${typeof window === 'undefined' ? 'unknown' : window.location.href}`,
    `Time: ${state.time}`,
    '',
    'Stack:',
    error?.stack?.trim() || '(no JavaScript stack trace available)',
    '',
    'Component stack:',
    errorInfo?.componentStack?.trim() || '(not available)',
  ].join('\n')
}

/**
 * "Copy" with a short "Copied" confirmation. The three labels share one grid cell, so the button keeps the width of the
 * longest one and the confirmation moves nothing. Uses no provider, theme or translation: it must work in a crash.
 */
function CrashCopyButton({ getText, className }: { getText: () => string; className: string }) {
  const { state, copy } = useCopy(getText)
  const label = state === 'copied' ? COPY_LABELS.copied : state === 'failed' ? COPY_LABELS.failed : COPY_LABELS.copy
  return (
    <button type="button" className={className} onClick={() => void copy()} data-testid="crash-copy">
      {state === 'copied' ? <IconCheck size={16} aria-hidden="true" /> : <IconCopy size={16} aria-hidden="true" />}
      <span style={{ display: 'grid' }}>
        {Object.values(COPY_LABELS).map((text) => (
          <span key={text} style={{ gridArea: '1 / 1', visibility: 'hidden' }} aria-hidden="true">
            {text}
          </span>
        ))}
        <span style={{ gridArea: '1 / 1' }} role="status">
          {label}
        </span>
      </span>
    </button>
  )
}

/**
 * Styles of the calm crash page. Its own fixed colours switch with the system's colour scheme, independent of the app's
 * theme tokens and stylesheet (which may be what broke). Contrast checked for both schemes: text 14:1 or better, muted
 * text 7.8:1 or better, border and focus ring at least 3:1 against the card.
 */
const CALM_CSS = `
.cv-crash{--bg:#f6f7f9;--card:#fff;--ink:#1b2230;--muted:#465165;--line:#8a94a6;--code:#eef1f5;--accent:#a3262a;--btn:#2b4170;--btn-ink:#fff;--focus:#2b4170;
  min-height:100vh;display:flex;flex-direction:column;align-items:center;padding:max(2rem,10vh) 1.25rem 2rem;background:var(--bg);color:var(--ink);
  font:16px/1.5 system-ui,-apple-system,"Segoe UI",Roboto,sans-serif;box-sizing:border-box}
@media (prefers-color-scheme:dark){.cv-crash{--bg:#0f1420;--card:#171e2d;--ink:#e8ecf3;--muted:#a9b3c4;--line:#7b879c;--code:#0f1420;--accent:#ff9d9d;--btn:#dbe4fb;--btn-ink:#14203d;--focus:#9db6f0}}
.cv-crash *{box-sizing:border-box}
.cv-crash-card{width:100%;max-width:44rem;background:var(--card);border:1px solid var(--line);border-radius:6px;padding:1.75rem}
.cv-crash h1{margin:0 0 .5rem;font-size:1.5rem;line-height:1.25;font-weight:600}
.cv-crash p{margin:0 0 1rem;color:var(--muted)}
.cv-crash .cv-crash-message{color:var(--ink);overflow-wrap:anywhere;border-left:3px solid var(--accent);padding-left:.75rem}
.cv-crash details{margin:0 0 1.25rem;border-top:1px solid var(--line);padding-top:.75rem}
.cv-crash summary{cursor:pointer;min-height:2.5rem;display:flex;align-items:center;font-weight:600;color:var(--ink);list-style:none}
.cv-crash summary::-webkit-details-marker{display:none}
.cv-crash summary::before{content:"";width:.5rem;height:.5rem;margin-right:.75rem;border-right:2px solid currentColor;border-bottom:2px solid currentColor;transform:rotate(-45deg);transition:transform .15s}
.cv-crash details[open] summary::before{transform:rotate(45deg)}
@media (prefers-reduced-motion:reduce){.cv-crash summary::before{transition:none}}
.cv-crash pre{margin:.5rem 0 0;padding:.875rem;max-height:22rem;overflow:auto;background:var(--code);border:1px solid var(--line);border-radius:4px;
  font:13px/1.5 ui-monospace,SFMono-Regular,Consolas,monospace;color:var(--ink);white-space:pre-wrap;overflow-wrap:anywhere;user-select:text}
.cv-crash-actions{display:flex;flex-wrap:wrap;gap:.75rem}
.cv-crash-btn{display:inline-flex;align-items:center;justify-content:center;gap:.5rem;min-height:3rem;padding:0 1.25rem;border-radius:4px;border:1px solid var(--line);
  background:transparent;color:var(--ink);font:inherit;font-weight:600;cursor:pointer}
.cv-crash-btn-primary{background:var(--btn);border-color:var(--btn);color:var(--btn-ink)}
.cv-crash-btn:focus-visible,.cv-crash summary:focus-visible,.cv-crash pre:focus-visible{outline:2px solid var(--focus);outline-offset:2px}
`

/**
 * Calm crash page of the Nightly, Beta and Release builds: a concrete message, technical details folded away (a native
 * details element), reload and copy below. No provider, theme or translation is used.
 */
function CalmCrashPage({ state }: { state: State }) {
  const message = state.error?.message || 'Unknown error'
  const report = buildCrashReport(state)
  return (
    <div className="cv-crash" lang="en" role="alert" data-testid="crash-calm">
      <style>{CALM_CSS}</style>
      <div className="cv-crash-card">
        <h1>Something went wrong</h1>
        <p>The app ran into an unexpected problem and cannot continue on this page. Reloading usually fixes it.</p>
        <p className="cv-crash-message" data-testid="crash-message">
          {message}
        </p>
        <details>
          <summary>Technical details</summary>
          <pre tabIndex={0} data-testid="crash-details">
            {report}
          </pre>
        </details>
        <div className="cv-crash-actions">
          <button type="button" className="cv-crash-btn cv-crash-btn-primary" onClick={() => window.location.reload()}>
            <IconRefresh size={16} aria-hidden="true" />
            Reload page
          </button>
          <CrashCopyButton className="cv-crash-btn" getText={() => report} />
        </div>
      </div>
    </div>
  )
}

/**
 * Crash page for uncaught React render errors. Two faces by build:
 *  - Development build: the full diagnostic console in the style of Laravel Ignition (every parsed stack frame in a
 *    clickable list, the React component stack, user agent, URL, viewport). Fixed dark and deliberately not theme-aware:
 *    a crash console is a self-contained diagnostic tool, like the browser's developer tools.
 *  - Nightly, Beta and Release: a calm page with a concrete message, expandable technical details and a reload button.
 * Both carry a copy button with the complete text. Neither depends on a provider, the theme or the language, so they
 * still render when one of those is what just broke.
 *
 * It only catches real React render/lifecycle errors (see React's documentation on error boundaries). Errors in event
 * handlers or async code, such as a failed fetch, do not pass through here; those are shown at the place of the action
 * as a specific, copyable message.
 */
export class ErrorBoundary extends Component<Props, State> {
  public state: State = {
    hasError: false,
    error: null,
    errorInfo: null,
    version: null,
    time: '',
    activeTab: 'stack',
    activeFrameIndex: 0,
  }

  public static getDerivedStateFromError(error: Error): Partial<State> {
    return { hasError: true, error, errorInfo: null, time: new Date().toISOString(), activeTab: 'stack', activeFrameIndex: 0 }
  }

  public componentDidCatch(error: Error, errorInfo: ErrorInfo) {
    console.error('Uncaught error:', error, errorInfo)
    this.setState({ errorInfo })
    void this.loadVersion()
  }

  /** Best effort: the server tells the version; without an answer the report says "unknown". */
  private async loadVersion() {
    try {
      const response = await fetch('/api/version', { headers: { Accept: 'application/json' } })
      if (!response.ok) return
      const info = (await response.json()) as { version?: unknown }
      if (typeof info.version === 'string') this.setState({ version: info.version })
    } catch {
      // Offline or the server is what broke: the report keeps "unknown".
    }
  }

  private renderDevConsole() {
    const frames = parseStack(this.state.error?.stack)
    const activeFrame = frames[this.state.activeFrameIndex] || frames[0]
    const copyText = () => buildCrashReport(this.state)

    return (
      <div className="min-h-screen bg-[#0f111a] font-sans text-gray-300 selection:bg-red-500/30" data-theme="dark" data-testid="crash-dev">
        {/* Header */}
        <div className="z-10 border-b border-gray-800 bg-[#161b22] shadow-xl">
          <div className="mx-auto flex max-w-[1600px] flex-col justify-between gap-4 px-6 py-4 md:flex-row md:items-start">
            <div className="space-y-1.5">
              <div className="flex w-fit items-center gap-2 rounded-full border border-red-500/20 bg-red-500/10 px-2.5 py-0.5 font-mono text-xs text-red-500 shadow-inner">
                <IconAlertTriangle size={16} stroke={1.75} />
                <span>React.ErrorBoundary</span>
              </div>
              <h1 className="text-xl font-semibold leading-tight tracking-tight text-white md:text-2xl">
                {this.state.error?.message || 'Unknown Error'}
              </h1>
              <p className="mt-1 flex items-center gap-1.5 font-mono text-xs text-gray-400">
                <IconBolt size={14} className="text-yellow-500" />
                Exception thrown in <span className="font-semibold text-gray-200">{activeFrame?.function || 'React'}</span>
              </p>
            </div>
            <div className="mt-2 flex shrink-0 gap-3 md:mt-0">
              <CrashCopyButton
                getText={copyText}
                className="flex items-center gap-2 rounded-lg border border-gray-600 px-4 py-2 text-sm font-semibold text-gray-200 transition-colors hover:bg-gray-800 focus-visible:outline focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-blue-400"
              />
              <button
                onClick={() => window.location.reload()}
                className="flex items-center gap-2 rounded-lg bg-white px-4 py-2 text-sm font-semibold text-black shadow-lg transition-all hover:bg-gray-200 focus-visible:outline focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-blue-400 active:scale-95"
              >
                <IconRefresh size={16} />
                Reload Application
              </button>
            </div>
          </div>

          {/* Tabs */}
          <div className="custom-scrollbar mx-auto mt-2 flex max-w-[1600px] gap-6 overflow-x-auto border-t border-gray-800/50 px-6 pt-1">
            {TABS.map((tab) => (
              <button
                key={tab}
                onClick={() => this.setState({ activeTab: tab })}
                className={`whitespace-nowrap px-2 pb-2 text-xs font-semibold uppercase tracking-wider transition-colors ${
                  this.state.activeTab === tab ? 'border-b-2 border-red-500 text-red-400' : 'text-gray-500 hover:text-gray-300'
                }`}
              >
                {tab}
              </button>
            ))}
          </div>
        </div>

        {/* Content */}
        <div className="mx-auto grid w-full max-w-[1600px] flex-1 grid-cols-1 gap-8 p-6 lg:grid-cols-12">
          {this.state.activeTab === 'stack' && (
            <>
              <div className="flex h-[calc(100vh-300px)] flex-col overflow-hidden rounded-xl border border-gray-800 bg-[#161b22] shadow-2xl lg:col-span-4">
                <div className="border-b border-gray-800 bg-[#1c2128] p-4">
                  <h3 className="flex items-center gap-2 text-sm font-semibold uppercase tracking-wider text-gray-200">
                    <IconListDetails size={16} />
                    Call Stack
                  </h3>
                </div>
                <div className="custom-scrollbar flex-1 overflow-y-auto">
                  {frames.length > 0 ? (
                    frames.map((frame, idx) => (
                      <div
                        key={idx}
                        onClick={() => this.setState({ activeFrameIndex: idx })}
                        className={`cursor-pointer border-b border-gray-800/50 p-4 transition-colors ${
                          this.state.activeFrameIndex === idx
                            ? 'border-l-4 border-l-red-500 bg-red-500/10'
                            : 'border-l-4 border-l-transparent hover:bg-gray-800/30'
                        }`}
                      >
                        <div className={`break-all font-mono text-sm ${this.state.activeFrameIndex === idx ? 'text-red-400' : 'text-gray-300'}`}>
                          {frame.function}
                        </div>
                        <div className="mt-2 flex items-center gap-1.5 truncate text-xs text-gray-500">
                          <IconFileText size={14} className="shrink-0" />
                          <span className="truncate">{frame.file}</span>
                          <span className="shrink-0 rounded bg-gray-800 px-1.5 font-mono text-gray-400">:{frame.line}</span>
                        </div>
                      </div>
                    ))
                  ) : (
                    <div className="p-4 text-sm text-gray-500">No JavaScript stack trace available.</div>
                  )}
                </div>
              </div>

              <div className="flex h-[calc(100vh-300px)] flex-col overflow-hidden rounded-xl border border-gray-800 bg-[#161b22] shadow-2xl lg:col-span-8">
                <div className="flex items-center gap-2 border-b border-gray-800 bg-[#1c2128] p-4 text-sm text-gray-400">
                  <IconCode size={20} className="text-red-400" />
                  <span className="truncate">{activeFrame?.file || 'unknown'}</span>
                  <span className="rounded bg-gray-900 px-2 py-0.5 font-mono text-gray-600">Line {activeFrame?.line || '0'}</span>
                </div>
                <div className="custom-scrollbar flex-1 overflow-auto bg-[#0d1117] p-6">
                  <div className="mb-8 border-b border-gray-800/50 pb-8">
                    <h4 className="mb-3 text-sm font-semibold uppercase tracking-wider text-gray-500">Raw Stack Frame</h4>
                    <div className="relative overflow-hidden rounded-lg border border-red-900/30 bg-[#161b22] p-4 font-mono text-sm shadow-inner">
                      <div className="absolute bottom-0 left-0 top-0 w-1 bg-red-500" />
                      <span className="text-gray-400">at </span>
                      <span className="text-red-300">{activeFrame?.function} </span>
                      <span className="text-gray-500">
                        ({activeFrame?.file}:{activeFrame?.line}:{activeFrame?.column})
                      </span>
                    </div>
                  </div>

                  {this.state.errorInfo?.componentStack && (
                    <div>
                      <h4 className="mb-3 flex items-center gap-2 text-sm font-semibold uppercase tracking-wider text-gray-500">
                        <IconBrandReact size={18} className="text-blue-400" /> React Component Tree
                      </h4>
                      <div className="rounded-xl border border-gray-800 bg-[#161b22] p-1 shadow-inner">
                        <pre className="overflow-x-auto p-4 font-mono text-sm leading-relaxed text-gray-400">
                          {this.state.errorInfo.componentStack}
                        </pre>
                      </div>
                    </div>
                  )}
                </div>
              </div>
            </>
          )}

          {this.state.activeTab === 'context' && (
            <div className="overflow-hidden rounded-xl border border-gray-800 bg-[#161b22] p-8 shadow-2xl lg:col-span-12">
              <h3 className="mb-6 text-2xl font-semibold text-white">Environment Context</h3>
              <div className="grid grid-cols-1 gap-6 md:grid-cols-2 lg:grid-cols-3">
                <div className="rounded-xl border border-gray-800 bg-[#0d1117] p-5 shadow-inner">
                  <h4 className="mb-3 flex items-center gap-2 text-xs font-semibold uppercase tracking-wider text-gray-500">
                    <IconWorld size={16} /> Browser User Agent
                  </h4>
                  <p className="break-words font-mono text-sm text-gray-300">{navigator.userAgent}</p>
                </div>
                <div className="rounded-xl border border-gray-800 bg-[#0d1117] p-5 shadow-inner">
                  <h4 className="mb-3 flex items-center gap-2 text-xs font-semibold uppercase tracking-wider text-gray-500">
                    <IconLink size={16} /> Current URL
                  </h4>
                  <p className="break-all font-mono text-sm text-gray-300">{window.location.href}</p>
                </div>
                <div className="rounded-xl border border-gray-800 bg-[#0d1117] p-5 shadow-inner">
                  <h4 className="mb-3 flex items-center gap-2 text-xs font-semibold uppercase tracking-wider text-gray-500">
                    <IconDeviceDesktop size={16} /> Viewport
                  </h4>
                  <p className="font-mono text-sm text-gray-300">
                    {window.innerWidth} x {window.innerHeight}
                    <span className="ml-2 text-gray-500">
                      (Screen: {window.screen.width}x{window.screen.height})
                    </span>
                  </p>
                </div>
              </div>
            </div>
          )}
        </div>
      </div>
    )
  }

  public render() {
    if (!this.state.hasError) return this.props.children
    return import.meta.env.DEV ? this.renderDevConsole() : <CalmCrashPage state={this.state} />
  }
}
