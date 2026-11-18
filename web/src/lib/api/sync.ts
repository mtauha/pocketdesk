import { useQueryClient, type Query, type QueryClient } from '@tanstack/react-query'
import { useEffect } from 'react'
import { ApiError, SIGNED_OUT_EVENT } from './client'
import type { FileListing } from './files'
import type { PhoneApp, PhoneFolder, PhoneSystem } from './phone'
import type { Schedule } from './schedules'
import type { Workflow, WorkflowRun } from './workflows'

/**
 * Push sync (SPEC r4.2). One WebSocket to `/api/sync`; the laptop sends the phone's lists itself — on connect and
 * right after any change — and the phone writes them straight into its cache. Messages on one socket arrive in
 * order, so the screen always ends on the laptop's latest state. Nothing is fetched, so nothing renews the session.
 */
export interface SyncState { t: 'state'; seq: number; apps?: PhoneApp[]; folders?: PhoneFolder[]; system?: PhoneSystem; schedules?: Schedule[]; workflows?: Workflow[]; runs?: WorkflowRun[] }

const gone = (query: Query) =>
  query.setState({ status: 'error', data: undefined, error: new ApiError(404, 'Removed on the laptop', 'not-found'), fetchStatus: 'idle' })

export function applyState(client: QueryClient, state: SyncState) {
  const cache = client.getQueryCache()
  if (state.apps) {
    const apps = state.apps
    client.setQueryData(['apps'], apps)
    for (const q of cache.findAll({ queryKey: ['apps'] })) {
      const id = q.queryKey[1]
      if (typeof id !== 'string') continue
      const app = apps.find((a) => a.id === id)
      if (app) client.setQueryData(q.queryKey, app)
      else gone(q)
    }
  }
  if (state.folders) {
    const folders = state.folders
    client.setQueryData(['folders'], folders)
    // An open folder takes its read / read-write mode from its listing: update that too.
    for (const q of cache.findAll({ queryKey: ['files'] })) {
      const root = q.queryKey[1]
      const folder = folders.find((f) => f.id === root)
      if (!folder || !folder.available) gone(q)
      else if (q.state.data) client.setQueryData<FileListing>(q.queryKey, (old) => old && { ...old, root: { ...old.root, mode: folder.mode } })
    }
  }
  if (state.system) client.setQueryData(['system'], state.system)
  if (state.schedules) client.setQueryData(['schedules'], state.schedules)
  if (state.workflows) client.setQueryData(['workflows'], state.workflows)
  if (state.runs) client.setQueryData(['workflow-runs'], state.runs)
}

const RETRY_MS = [1000, 2000, 5000, 10_000, 15_000]

/** Keeps one sync socket open while the app is in front; reconnects (and so catches up) whenever it comes back. */
export function useLiveSync() {
  const client = useQueryClient()
  useEffect(() => {
    if (typeof WebSocket === 'undefined') return
    let socket: WebSocket | null = null
    let retry: ReturnType<typeof setTimeout> | null = null
    let attempt = 0
    let disposed = false

    const connect = () => {
      if (retry) clearTimeout(retry)
      retry = null
      socket?.close()
      const scheme = location.protocol === 'https:' ? 'wss' : 'ws'
      const ws = new WebSocket(`${scheme}://${location.host}/api/sync`)
      socket = ws
      ws.addEventListener('message', (e) => {
        if (typeof e.data !== 'string') return
        try {
          const message = JSON.parse(e.data) as Partial<SyncState>
          if (message.t === 'state') {
            attempt = 0
            applyState(client, message as SyncState)
          }
        } catch {
          // not ours; ignore
        }
      })
      ws.addEventListener('close', (e) => {
        if (socket !== ws || disposed) return
        socket = null
        if (e.reason === 'session-ended') {
          dispatchEvent(new Event(SIGNED_OUT_EVENT)) // back to the Face ID unlock screen
          return
        }
        if (document.visibilityState !== 'visible') return
        retry = setTimeout(connect, RETRY_MS[Math.min(attempt++, RETRY_MS.length - 1)])
      })
    }

    // iOS suspends a backgrounded app and its socket: close it ourselves, and reconnect fresh on return.
    const onVisibility = () => {
      if (document.visibilityState === 'visible') {
        attempt = 0
        connect()
      } else {
        if (retry) clearTimeout(retry)
        const ws = socket
        socket = null
        ws?.close()
      }
    }

    connect()
    document.addEventListener('visibilitychange', onVisibility)
    return () => {
      disposed = true
      document.removeEventListener('visibilitychange', onVisibility)
      if (retry) clearTimeout(retry)
      socket?.close()
    }
  }, [client])
}
