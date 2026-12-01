import { describe, expect, it } from 'vitest'
import { ApiError } from '../../api/client'
import { retryUnlessClientError } from './queries'

describe('retryUnlessClientError', () => {
  it('never repeats an answer of the 4xx kind (a deleted application is told at once)', () => {
    expect(retryUnlessClientError(0, new ApiError(404, { code: 'applications.not_found' }))).toBe(false)
    expect(retryUnlessClientError(0, new ApiError(403, { code: 'auth.forbidden' }))).toBe(false)
    expect(retryUnlessClientError(0, new ApiError(400, { code: 'validation.failed' }))).toBe(false)
  })

  it('keeps the three tries for a server error, a lost connection and unknown errors', () => {
    expect(retryUnlessClientError(0, new ApiError(500))).toBe(true)
    expect(retryUnlessClientError(2, new ApiError(0, { code: 'network' }))).toBe(true)
    expect(retryUnlessClientError(1, new Error('boom'))).toBe(true)
    expect(retryUnlessClientError(3, new ApiError(503))).toBe(false)
  })
})
