import { createContext, useContext } from 'react'
import type { ManualKey } from './anchors'

/** What a page's help icons can do; the app shell, which owns the manual window and the live helper, provides it. */
export interface HelpActions {
  /** Opens the manual at the section of this page (null: at the top). */
  openManual: (key: ManualKey | null) => void
  /** Starts the live helper's hints for the page the reader is on. */
  showHints: () => void
}

const HelpContext = createContext<HelpActions | null>(null)

export const HelpProvider = HelpContext.Provider

/** The help actions of the app shell, or null outside it (a page shown on its own then has no help icons). */
export function useHelp(): HelpActions | null {
  return useContext(HelpContext)
}
