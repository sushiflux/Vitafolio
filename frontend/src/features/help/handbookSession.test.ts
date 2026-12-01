import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { docsApi } from '../../api/endpoints'

const json = (status: number, body: unknown) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })

let fetchMock: ReturnType<typeof vi.fn>

beforeEach(() => {
  fetchMock = vi.fn()
  vi.stubGlobal('fetch', fetchMock)
})

afterEach(() => {
  vi.unstubAllGlobals()
})

describe('keeping the session alive for the manual frame', () => {
  it('refreshes an expired session through the API client and repeats the call', async () => {
    fetchMock
      .mockResolvedValueOnce(json(401, { code: 'auth.expired' }))
      .mockResolvedValueOnce(new Response(null, { status: 204 }))
      .mockResolvedValueOnce(json(200, {}))
    await expect(docsApi.keepSession()).resolves.toBeUndefined()
    expect(fetchMock.mock.calls.map((call) => call[0])).toEqual(['/api/auth/me', '/api/auth/refresh', '/api/auth/me'])
  })

  it('fails when the refresh does not work, so the frame is never set', async () => {
    fetchMock.mockResolvedValueOnce(json(401, { code: 'auth.expired' })).mockResolvedValueOnce(json(401, { code: 'auth.invalid' }))
    await expect(docsApi.keepSession()).rejects.toMatchObject({ status: 401, code: 'auth.expired' })
  })
})
