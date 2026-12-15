import { useQuery } from '@tanstack/react-query'
import { pushManager } from '../platform'
import { api } from './client'

export { pushSupported } from '../platform'

/**
 * Schedule reminders (SPEC › schedule-reminders, amendment r6; Android r14): a notification on the phone about 15 s
 * before a schedule runs, even while the app is closed. The payload is declarative Web Push: iOS 18.4+ Home Screen
 * apps show it themselves; Android's service worker shows it (public/push-sw.js). Which PushManager: lib/platform.
 */

export interface PushState {
  publicKey: string
  subscribed: boolean
}

export const usePushState = (enabled: boolean) =>
  useQuery({
    queryKey: ['push'],
    enabled,
    queryFn: async ({ signal }) => {
      const state = await api.get<PushState>('/push', { signal })
      // On only if both ends agree: the laptop has a subscription and it's this phone's.
      const local = (await (await pushManager())?.getSubscription()) != null
      // stale: this phone still has one, but the laptop dropped it (the push service said it was gone).
      return { ...state, on: state.subscribed && local, stale: !state.subscribed && local }
    },
  })

function keyBytes(base64url: string): Uint8Array<ArrayBuffer> {
  const s = base64url.replace(/-/g, '+').replace(/_/g, '/')
  const raw = atob(s + '='.repeat((4 - (s.length % 4)) % 4))
  return Uint8Array.from(raw, (c) => c.charCodeAt(0))
}

/** Asks the phone for permission (its own prompt) and gives the laptop the subscription. Must run from a tap. */
export async function turnOnReminders(publicKey: string): Promise<void> {
  const manager = await pushManager()
  if (!manager) throw new Error('unsupported')
  // Always a fresh one: an old one may be the subscription the push service already said was gone.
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
