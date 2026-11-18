import { useQuery, useQueryClient } from '@tanstack/react-query'
import { withStepUp } from './auth'
import { api, ApiError } from './client'

export type ControlAction = 'invoke' | 'toggle' | 'set-value' | 'expand' | 'collapse' | 'select'

export interface Control {
  controlId: string
  type: string
  name: string
  ancestorPath: string
  actions: ControlAction[]
  enabled: boolean
  value: string | null
  toggled: boolean | null
  expanded: boolean | null
  selected: boolean | null
}

/** One thing on screen in reading order, with its region and position in the window (pixels). */
export interface ScreenItem {
  kind: 'text' | 'control'
  section: string
  x: number
  y: number
  w: number
  h: number
  text?: string | null
  controlId?: string | null
}

export interface Snapshot {
  windowId: string
  title: string
  texts: string[]
  controls: Control[]
  /** Missing from older agents. */
  layout?: ScreenItem[] | null
  frameOnly: boolean
}

const base = (appId: string, windowId: string) => `/apps/${encodeURIComponent(appId)}/windows/${encodeURIComponent(windowId)}`

/** Live view of one window. Background refreshes are NOT user intent, so they never keep a session alive. */
export function useSnapshot(appId: string, windowId: string | undefined, live: boolean) {
  return useQuery({
    queryKey: ['snapshot', appId, windowId],
    queryFn: ({ signal }) => api.get<Snapshot>(`${base(appId, windowId!)}/snapshot`, { signal }),
    enabled: windowId !== undefined,
    refetchInterval: live ? 2000 : false,
    staleTime: 0,
    retry: false,
  })
}

export type ActResult = { ok: true; snapshot: Snapshot } | { ok: false; reason: 'control-changed' | 'not-supported' | 'failed'; snapshot?: Snapshot }

/** Presses/sets a control. The agent re-checks that it is still the same control (fail-closed) and returns a fresh snapshot. */
export function useAct(appId: string, windowId: string) {
  const client = useQueryClient()
  return async (control: Control, action: ControlAction, value?: string): Promise<ActResult> => {
    const body = { expect: { type: control.type, name: control.name, ancestorPath: control.ancestorPath }, value: value ?? null }
    try {
      const r = await api.post<{ ok: true; snapshot: Snapshot }>(`${base(appId, windowId)}/controls/${encodeURIComponent(control.controlId)}/${action}`, body)
      client.setQueryData(['snapshot', appId, windowId], r.snapshot)
      return r
    } catch (e) {
      if (e instanceof ApiError && e.status === 409) {
        const snapshot = (e.body as { snapshot?: Snapshot } | undefined)?.snapshot
        if (snapshot) client.setQueryData(['snapshot', appId, windowId], snapshot)
        return { ok: false, reason: e.code === 'not-supported' ? 'not-supported' : 'control-changed', snapshot }
      }
      return { ok: false, reason: 'failed' }
    }
  }
}

export const unlockApp = (appId: string) => withStepUp<{ ok: boolean }>('POST', `/apps/${encodeURIComponent(appId)}/unlock`, {})
export const launchApp = (appId: string) => api.post<{ ok: boolean }>(`/apps/${encodeURIComponent(appId)}/launch`, {})
export const focusWindow = (appId: string, windowId: string) => api.post<{ ok: boolean }>(`${base(appId, windowId)}/focus`, {})
