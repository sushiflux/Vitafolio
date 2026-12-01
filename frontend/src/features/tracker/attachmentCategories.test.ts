import { renderHook } from '@testing-library/react'
import i18n from 'i18next'
import { beforeAll, describe, expect, it } from 'vitest'
import '../../i18n'
import { useAttachmentCategoryLabel } from './attachmentCategories'

beforeAll(async () => {
  await i18n.changeLanguage('de')
})

describe('useAttachmentCategoryLabel', () => {
  it('translates a stored category into the label of the active language', async () => {
    const { result } = renderHook(() => useAttachmentCategoryLabel())
    expect(result.current('Zeugnis')).toBe('Arbeitszeugnis')
    await i18n.changeLanguage('en')
    try {
      const english = renderHook(() => useAttachmentCategoryLabel())
      expect(english.result.current('Zeugnis')).toBe('Employment reference')
    } finally {
      await i18n.changeLanguage('de')
    }
  })

  it('passes an unknown stored category through unchanged', () => {
    const { result } = renderHook(() => useAttachmentCategoryLabel())
    expect(result.current('Etwas Eigenes')).toBe('Etwas Eigenes')
  })
})
