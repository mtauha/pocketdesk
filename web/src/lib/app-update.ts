/** Lets the phone app fetch a new version on demand (pull to refresh) instead of being closed and reopened. */

let registration: ServiceWorkerRegistration | undefined

export function rememberRegistration(r: ServiceWorkerRegistration) {
  registration = r
}

/**
 * Checks for a new version, then reloads. When there is one, the service worker takes over and reloads the page by
 * itself (registerType autoUpdate); the fallback reload covers the case where nothing changed.
 */
export async function refreshApp(): Promise<void> {
  try {
    await registration?.update()
  } catch {
    // offline or the laptop is unreachable — a plain reload still shows the right state
  }
  if (registration?.installing || registration?.waiting) await new Promise((resolve) => setTimeout(resolve, 2500))
  location.reload()
}
