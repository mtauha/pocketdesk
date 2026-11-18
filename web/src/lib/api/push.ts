import { useQuery } from '@tanstack/react-query'
import { api } from './client'

/**
 * Schedule reminders (SPEC › schedule-reminders, amendment r6): a notification on this iPhone about 15 s before a
 * schedule runs, even while the app is closed. Declarative Web Push, iOS 18.4+ Home Screen web apps.
 */

export interface PushState {
  publicKey: string
  subscribed: boolean
}

type Manager = Pick<PushManager, 'subscribe' | 'getSubscription'>

/** Declarative Web Push puts a PushManager on window; otherwise the service worker's (still declarative payloads). */
async function pushManager(): Promise<Manager | null> {
  const direct = (window as unknown as { pushManager?: Manager }).pushManager
  if (direct) return direct
  if (!('serviceWorker' in navigator)) return null
  return (await navigator.serviceWorker.ready).pushManager ?? null
}

/** Push needs a Home Screen web app on iOS; in a Safari tab there's no PushManager at all. */
export const pushSupported = () =>
  typeof window !== 'undefined' && ('pushManager' in window || ('PushManager' in window && 'serviceWorker' in navigator))

export const usePushState = (enabled: boolean) =>
  useQuery({
    queryKey: ['push'],
    enabled,
    queryFn: async ({ signal }) => {
      const state = await api.get<PushState>('/push', { signal })
      // On only if both ends agree: the laptop has a subscription and it's this phone's.
      const local = (await (await pushManager())?.getSubscription()) != null
      // stale: this phone still has one, but the laptop dropped it (Apple said it was gone).
      return { ...state, on: state.subscribed && local, stale: !state.subscribed && local }
    },
  })

function keyBytes(base64url: string): Uint8Array<ArrayBuffer> {
  const s = base64url.replace(/-/g, '+').replace(/_/g, '/')
  const raw = atob(s + '='.repeat((4 - (s.length % 4)) % 4))
  return Uint8Array.from(raw, (c) => c.charCodeAt(0))
}

/** Asks iOS for permission (its own prompt) and gives the laptop the subscription. Must run from a tap. */
export async function turnOnReminders(publicKey: string): Promise<void> {
  const manager = await pushManager()
  if (!manager) throw new Error('unsupported')
  // Always a fresh one: an old one may be the subscription Apple already said was gone.
  await (await manager.getSubscription())?.unsubscribe()
  const sub = await manager.subscribe({ userVisibleOnly: true, applicationServerKey: keyBytes(publicKey) })
  const { endpoint, keys } = sub.toJSON()
  await api.post('/push/subscribe', { endpoint, keys })
}

export async function turnOffReminders(): Promise<void> {
  await api.post('/push/unsubscribe', {})
  const sub = await (await pushManager())?.getSubscription()
  await sub?.unsubscribe()
}
