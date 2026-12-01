import { useCallback, useEffect, useRef } from 'react'
import { useSearchParams } from 'react-router'

/**
 * The page's state in the address ("?letter=<id>", "?view=list" ...), so a reload (F5) keeps the view. `update` changes several
 * parameters in one step (`null` removes one) and replaces the history entry, like the tab parameter does. Several updates in the
 * same moment add up instead of the later one overwriting the earlier: the latest address is kept in a ref and changed at once.
 * (The functional form of setSearchParams reads the address of the last render, which is stale after an asynchronous wait.)
 * After the page is gone `update` does nothing: a late answer (a save that finished after the user left) must not write its parameters
 * into the address of the page that is shown now.
 */
export function useUrlParams() {
  const [params, setParams] = useSearchParams()
  const latest = useRef(params)
  useEffect(() => {
    latest.current = params
  }, [params])
  const mounted = useRef(true)
  useEffect(() => {
    mounted.current = true
    return () => {
      mounted.current = false
    }
  }, [])

  const update = useCallback(
    (changes: Record<string, string | null>) => {
      if (!mounted.current) return
      const next = new URLSearchParams(latest.current)
      for (const [key, value] of Object.entries(changes)) {
        if (value === null) next.delete(key)
        else next.set(key, value)
      }
      latest.current = next
      setParams(next, { replace: true })
    },
    [setParams],
  )

  return { params, update }
}
