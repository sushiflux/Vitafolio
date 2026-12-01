import { useTranslation } from 'react-i18next'

/**
 * The category of an attachment is stored as this word (older entries are saved that way), so the stored values stay; only the labels are
 * translated. An unknown stored category is shown as it is. The one source for the "Anlagen" dialog and the application form.
 */
export const ATTACHMENT_CATEGORIES = [
  { value: 'Zeugnis', label: 'workReference' },
  { value: 'Abschluss', label: 'degree' },
  { value: 'Zertifikat', label: 'certificate' },
  { value: 'Referenz', label: 'recommendation' },
  { value: 'Arbeitsprobe', label: 'sample' },
  { value: 'Sonstiges', label: 'other' },
] as const

/** Returns the function that turns a stored category into its label in the active language. */
export function useAttachmentCategoryLabel(): (value: string) => string {
  const { t } = useTranslation()
  return (value) => {
    const known = ATTACHMENT_CATEGORIES.find((category) => category.value === value)
    return known ? t(`attachments.categories.${known.label}`) : value
  }
}
