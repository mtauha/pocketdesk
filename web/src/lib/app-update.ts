/** Lets the phone app fetch a new version on demand (pull to refresh) instead of being closed and reopened. */

let registration: ServiceWorkerRegistration | undefined

export function rememberRegistration(r: ServiceWorkerRegistration) {
  registration = r
}

/** Longest we wait for the version check. Safari can leave `registration.update()` pending for good. */
export const UPDATE_CHECK_MS = 3000
/** If the page is still here this long after asking to reload, navigate to it instead. */
export const RELOAD_FALLBACK_MS = 1500

const wait = (ms: number) => new Promise<void>((resolve) => setTimeout(resolve, ms))

/**
 * Checks for a new version (bounded), then reloads. When there is one, the service worker takes over and reloads
 * the page by itself (registerType autoUpdate) — usually before we get to. Resolves only if the page somehow
 * survives both reload attempts, so the caller can put its spinner away.
 */
export async function refreshApp(reload: () => void = () => location.reload(), navigateTo: (url: string) => void = (url) => location.replace(url)): Promise<void> {
  try {
    await Promise.race([registration?.update(), wait(UPDATE_CHECK_MS)])
  } catch {
    // offline or the laptop is unreachable — a plain reload still shows the right state
  }
  reload()
  await wait(RELOAD_FALLBACK_MS)
  navigateTo(location.href)
  await wait(RELOAD_FALLBACK_MS)
}
