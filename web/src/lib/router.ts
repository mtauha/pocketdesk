import { useEffect, useState } from 'react'
import { flushSync } from 'react-dom'

/**
 * Tiny client router. Uses the Navigation API (Safari 26.2+) so back-swipe in the Home Screen app is a real
 * navigation, with the History API as fallback. Route changes cross-fade with View Transitions — except when the
 * browser already animated the navigation itself (iOS swipe-back), where a second animation would fight it.
 */

type NavigateEvent = Event & {
  canIntercept: boolean
  hashChange: boolean
  downloadRequest: string | null
  navigationType: 'push' | 'replace' | 'reload' | 'traverse'
  hasUAVisualTransition?: boolean
  destination: { url: string }
  intercept(options: { handler: () => Promise<void> | void; scroll?: 'after-transition' | 'manual' }): void
}

interface NavigationLike extends EventTarget {
  navigate(url: string): unknown
}

const navigationApi = (): NavigationLike | undefined => (globalThis as unknown as { navigation?: NavigationLike }).navigation

type Listener = (path: string) => void
const listeners = new Set<Listener>()

function prefersReducedMotion() {
  return typeof matchMedia === 'function' && matchMedia('(prefers-reduced-motion: reduce)').matches
}

/** Swaps the screen, optionally inside a view transition, and returns once the new screen is painted. */
async function render(path: string, animate: boolean) {
  const update = () => {
    listeners.forEach((l) => l(path))
    // New screens start at the top (iOS style); done in the same frame as the swap so nothing jumps afterwards.
    if (!navigator.userAgent.includes('jsdom')) scrollTo({ top: 0, left: 0, behavior: 'instant' })
  }
  const doc = document as Document & { startViewTransition?: (cb: () => void) => { finished: Promise<void> } }
  if (animate && doc.startViewTransition && !prefersReducedMotion()) {
    await doc.startViewTransition(() => flushSync(update)).finished.catch(() => {})
  } else {
    flushSync(update)
  }
}

let installed = false
function install() {
  if (installed) return
  installed = true
  const nav = navigationApi()
  if (nav) {
    nav.addEventListener('navigate', (event) => {
      const e = event as NavigateEvent
      const url = new URL(e.destination.url)
      if (!e.canIntercept || e.hashChange || e.downloadRequest !== null || url.origin !== location.origin || url.pathname.startsWith('/api/')) return
      e.intercept({ scroll: 'manual', handler: () => render(url.pathname, !e.hasUAVisualTransition) })
    })
  } else {
    addEventListener('popstate', () => void render(location.pathname, false))
  }
}

export function navigate(path: string) {
  install()
  if (path === location.pathname) return
  const nav = navigationApi()
  if (nav) {
    nav.navigate(path)
  } else {
    history.pushState(null, '', path)
    void render(path, true)
  }
}

export function usePath(): string {
  const [path, setPath] = useState(() => location.pathname)
  useEffect(() => {
    install()
    listeners.add(setPath)
    return () => void listeners.delete(setPath)
  }, [])
  return path
}
