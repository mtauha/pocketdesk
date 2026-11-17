import { useQueryClient, type QueryClient, type QueryKey } from '@tanstack/react-query'
import { useEffect } from 'react'
import { api } from './client'

/**
 * Keeps the phone in step with the laptop. The agent's event stream (`/api/events`) says when the allowlist or the
 * lock state changes; the phone then re-reads what it is showing. Those reads carry no user intent, so they never
 * extend the session (SPEC › auth › Session).
 */

/** The background URL for a query the phone may be showing, or null if it isn't one we keep live. */
export function liveUrl(key: QueryKey): string | null {
  const [kind, a, b] = key as unknown[]
  if (kind === 'apps') return typeof a === 'string' ? `/apps/${encodeURIComponent(a)}` : '/apps'
  if (kind === 'folders') return '/folders'
  if (kind === 'system') return '/system'
  if (kind === 'files' && typeof a === 'string' && typeof b === 'string') {
    return `/files?root=${encodeURIComponent(a)}&path=${encodeURIComponent(b)}`
  }
  return null
}

/** Re-reads every live query quietly: on-screen ones now, the rest just marked stale for their next visit. */
export async function refreshQuietly(client: QueryClient) {
  const queries = client.getQueryCache().getAll().filter((q) => liveUrl(q.queryKey) !== null)
  await Promise.all(queries.map(async (q) => {
    if (q.getObserversCount() === 0) {
      void client.invalidateQueries({ queryKey: q.queryKey, exact: true, refetchType: 'none' })
      return
    }
    try {
      client.setQueryData(q.queryKey, await api.get(liveUrl(q.queryKey)!))
    } catch {
      // gone (e.g. folder removed) or unreachable: the screen re-reads it properly on its next visit
      void client.invalidateQueries({ queryKey: q.queryKey, exact: true, refetchType: 'none' })
    }
  }))
}

export function useLiveUpdates() {
  const client = useQueryClient()
  useEffect(() => {
    if (typeof EventSource === 'undefined') return
    let source: EventSource | null = null
    let pending: ReturnType<typeof setTimeout> | null = null
    // Several changes in a row (one settings edit can touch more than one thing) become one refresh.
    const soon = () => {
      if (pending) clearTimeout(pending)
      pending = setTimeout(() => {
        pending = null
        void refreshQuietly(client)
      }, 150)
    }
    const open = () => {
      source?.close()
      source = new EventSource('/api/events')
      source.addEventListener('changed', soon)
    }
    // iOS suspends the page in the background and the stream with it: reconnect and catch up on return.
    const onVisible = () => {
      if (document.visibilityState !== 'visible') return
      open()
      soon()
    }
    open()
    document.addEventListener('visibilitychange', onVisible)
    return () => {
      document.removeEventListener('visibilitychange', onVisible)
      if (pending) clearTimeout(pending)
      source?.close()
    }
  }, [client])
}
