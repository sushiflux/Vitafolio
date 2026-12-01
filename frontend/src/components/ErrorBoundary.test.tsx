import { fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { ErrorBoundary, buildCrashReport, parseStack } from './ErrorBoundary'

function Boom(): never {
  throw new Error('Profile could not be rendered: name is missing')
}

beforeEach(() => {
  // React logs caught render errors; keep the test output readable.
  vi.spyOn(console, 'error').mockImplementation(() => undefined)
  vi.stubGlobal('fetch', vi.fn(async () => new Response(JSON.stringify({ version: 'v2026.11.30.1' }), { status: 200 })))
})

afterEach(() => {
  vi.unstubAllEnvs()
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
})

function mount() {
  return render(
    <ErrorBoundary>
      <Boom />
    </ErrorBoundary>,
  )
}

describe('ErrorBoundary', () => {
  it('shows the diagnostic console in the dev build, with a copy button and no placeholder tabs', () => {
    vi.stubEnv('DEV', true)
    mount()
    expect(screen.getByTestId('crash-dev')).toBeTruthy()
    expect(screen.getByText('Profile could not be rendered: name is missing')).toBeTruthy()
    expect(screen.getByTestId('crash-copy')).toBeTruthy()
    expect(screen.queryByRole('button', { name: 'request' })).toBeNull()
    expect(screen.queryByRole('button', { name: 'app' })).toBeNull()
    expect(screen.queryByText(/Data not available/)).toBeNull()
  })

  it('shows a calm page with the message, folded technical details and reload in other builds', () => {
    vi.stubEnv('DEV', false)
    mount()
    expect(screen.queryByTestId('crash-dev')).toBeNull()
    expect(screen.getByTestId('crash-calm')).toBeTruthy()
    expect(screen.getByTestId('crash-message').textContent).toBe('Profile could not be rendered: name is missing')
    const details = screen.getByText('Technical details').closest('details')
    expect(details).not.toBeNull()
    expect(details?.open).toBe(false)
    expect(screen.getByRole('button', { name: 'Reload page' })).toBeTruthy()
    expect(screen.getByTestId('crash-copy')).toBeTruthy()
  })

  it('copies message, stack, component stack, version, URL and time, and confirms with Copied', async () => {
    vi.stubEnv('DEV', false)
    const writeText = vi.fn(async (_text: string) => undefined)
    Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true })
    vi.stubGlobal('isSecureContext', true)
    mount()
    // the version arrives after the crash
    await waitFor(() => expect(screen.getByTestId('crash-details').textContent).toContain('v2026.11.30.1'))
    fireEvent.click(screen.getByTestId('crash-copy'))
    await waitFor(() => expect(writeText).toHaveBeenCalled())
    const text = String(writeText.mock.calls[0]?.[0])
    expect(text).toContain('Profile could not be rendered: name is missing')
    expect(text).toContain('Stack:')
    expect(text).toContain('Component stack:')
    expect(text).toContain('Version: v2026.11.30.1')
    expect(text).toContain(`URL: ${window.location.href}`)
    expect(text).toMatch(/Time: \d{4}-\d{2}-\d{2}T/)
    await waitFor(() => expect(screen.getByRole('status').textContent).toBe('Copied'))
  })
})

describe('crash report helpers', () => {
  it('says "unknown" for a version that could not be fetched', () => {
    const text = buildCrashReport({ error: new Error('x'), errorInfo: null, version: null, time: '2026-11-30T10:00:00.000Z' })
    expect(text).toContain('Version: unknown')
    expect(text).toContain('Time: 2026-11-30T10:00:00.000Z')
  })

  it('parses Chromium stack frames', () => {
    const frames = parseStack('Error: x\n    at Boom (http://localhost/src/a.tsx:12:5)\n    at http://localhost/src/b.tsx:3:1')
    expect(frames).toHaveLength(2)
    expect(frames[0]).toMatchObject({ function: 'Boom', line: '12', column: '5' })
  })
})
