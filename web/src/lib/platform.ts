/**
 * Everything that differs between an iPhone and an Android phone, in one place (SPEC › android, amendment r14).
 *
 * The laptop serves one PWA to both; this module decides at runtime which phone it is running on, and every
 * OS-dependent word or behaviour on the phone comes from here. Screens never test the OS themselves.
 *
 * - Wording: the biometric name (Face ID vs fingerprint), what the phone is called, install steps, settings paths.
 * - Push: iOS 18.4+ Home Screen apps expose a declarative PushManager on window; everywhere else it is the
 *   service worker's. That one is feature-detected, not guessed from the OS, so a future iOS or Android change
 *   still picks whichever exists.
 *
 * Anything not Android is treated as iOS, which is also what tests (jsdom) get.
 */

export type PhoneOS = 'ios' | 'android'

export interface Platform {
  os: PhoneOS
  /** What to call the phone in a sentence: "your iPhone" / "your phone". */
  phone: string
  /** The biometric check that approves things, mid-sentence: "Face ID" / "fingerprint". */
  unlock: string
  /** The same at the start of a sentence or on a badge: "Face ID" / "Fingerprint". */
  Unlock: string
  /** Shown when the passkey prompt was dismissed. */
  cancelled: string
  /** Steps after pairing, to get the app onto the home screen. */
  installSteps: string[]
  /** Shown when the OS refused notification permission. */
  notificationsOff: string
  /** Where the passkey lives, to remove it after the phone is revoked. */
  passwordManager: string
}

const IOS: Platform = {
  os: 'ios',
  phone: 'iPhone',
  unlock: 'Face ID',
  Unlock: 'Face ID',
  cancelled: 'Face ID was cancelled.',
  installSteps: ['Tap ⋯ → Share → Add to Home Screen.', 'Open Connector from your Home Screen.', 'Unlock with Face ID.'],
  notificationsOff: 'Notifications are off for Connector. Turn them on in iPhone Settings › Notifications.',
  passwordManager: 'the Passwords app',
}

const ANDROID: Platform = {
  os: 'android',
  phone: 'phone',
  unlock: 'fingerprint',
  Unlock: 'Fingerprint',
  cancelled: 'The fingerprint check was cancelled.',
  installSteps: ['Tap ⋮ → Add to Home screen (or Install app).', 'Open Connector from your home screen.', 'Unlock with your fingerprint.'],
  notificationsOff: 'Notifications are off for Connector. Turn them on in Settings › Apps › Connector › Notifications.',
  passwordManager: 'Google Password Manager',
}

/** Wording on the laptop's own settings window, which serves both kinds of phone. */
export const LAPTOP_UNLOCK = 'Face ID or fingerprint'

interface UaData {
  platform?: string
}

/** Android if the browser says so (User-Agent Client Hints first, then the user agent); anything else is iOS. */
export function detectOS(userAgent: string, uaData?: UaData): PhoneOS {
  if (uaData?.platform) return /android/i.test(uaData.platform) ? 'android' : 'ios'
  return /android/i.test(userAgent) ? 'android' : 'ios'
}

export const platformFor = (os: PhoneOS): Platform => (os === 'android' ? ANDROID : IOS)

const nav: (Navigator & { userAgentData?: UaData }) | undefined = typeof navigator === 'undefined' ? undefined : navigator

/** The phone this app is running on. */
export const platform: Platform = platformFor(detectOS(nav?.userAgent ?? '', nav?.userAgentData))

/** A passkey prompt dismissed by the user, or a fallback message. */
export const cancelledOr = (e: unknown, otherwise: string) =>
  e instanceof Error && e.name === 'NotAllowedError' ? platform.cancelled : otherwise

// ---- Push ----

export type PushManagerLike = Pick<PushManager, 'subscribe' | 'getSubscription'>

/** iOS's declarative PushManager on window if there is one; otherwise the service worker's (Android, older iOS). */
export async function pushManager(): Promise<PushManagerLike | null> {
  const direct = (window as unknown as { pushManager?: PushManagerLike }).pushManager
  if (direct) return direct
  if (!('serviceWorker' in navigator)) return null
  return (await navigator.serviceWorker.ready).pushManager ?? null
}

/** iOS has push only in a Home Screen app; Android Chrome has it in a tab too. */
export const pushSupported = () =>
  typeof window !== 'undefined' && ('pushManager' in window || ('PushManager' in window && 'serviceWorker' in navigator))
