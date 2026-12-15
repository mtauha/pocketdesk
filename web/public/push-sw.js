/*
 * Schedule reminders in the service worker (SPEC › schedule-reminders; Android, amendment r14).
 * Loaded into the generated service worker with importScripts (vite.config.ts).
 *
 * The laptop sends a declarative Web Push payload: { web_push: 8030, notification: { title, body, navigate } }.
 * iOS 18.4+ shows that by itself. Android (and any browser without declarative push) delivers it here as a plain
 * push event, so this shows it and opens the app at `navigate` when tapped. Only same-origin paths are opened.
 */

self.addEventListener('push', (event) => {
  let message
  try {
    message = event.data ? event.data.json() : null
  } catch {
    return
  }
  const n = message && message.notification
  if (!n || typeof n.title !== 'string') return
  const target = sameOrigin(n.navigate)
  event.waitUntil(
    self.registration.showNotification(n.title, {
      body: typeof n.body === 'string' ? n.body : '',
      icon: '/icon-192.png',
      badge: '/icon-192.png',
      silent: n.silent === true,
      data: { navigate: target },
    }),
  )
})

self.addEventListener('notificationclick', (event) => {
  event.notification.close()
  const target = sameOrigin(event.notification.data && event.notification.data.navigate)
  event.waitUntil(
    self.clients.matchAll({ type: 'window', includeUncontrolled: true }).then((windows) => {
      const open = windows.find((w) => new URL(w.url).origin === self.location.origin)
      if (open) return open.focus().then((w) => (w && 'navigate' in w ? w.navigate(target) : w))
      return self.clients.openWindow(target)
    }),
  )
})

/** The URL if it is on this origin, else the app's start page. Never opens another site. */
function sameOrigin(url) {
  try {
    const u = new URL(url, self.location.origin)
    return u.origin === self.location.origin ? u.href : self.location.origin + '/'
  } catch {
    return self.location.origin + '/'
  }
}
