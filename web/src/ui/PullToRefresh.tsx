import { useEffect, useRef, useState } from 'react'
import { refreshApp } from '../lib/app-update'

/** How far (px, after resistance) the pull must go before letting go reloads. */
export const PULL_THRESHOLD = 64
const MAX_PULL = 110

/**
 * Pull down from the top of a screen to load the latest version — a Home Screen web app has no reload button.
 * A small spinner follows the finger, fills up as you pull, and spins while the app reloads. Touches that start
 * inside a sheet or dialog, or that move mostly sideways, are left alone.
 */
export function PullToRefresh({ onRefresh = refreshApp }: { onRefresh?: () => Promise<void> }) {
  const [pull, setPull] = useState(0)
  const [refreshing, setRefreshing] = useState(false)
  const [dragging, setDragging] = useState(false)
  const start = useRef<{ x: number; y: number } | null>(null)
  const pulled = useRef(0)
  const busy = useRef(false)

  useEffect(() => {
    const reset = () => {
      start.current = null
      pulled.current = 0
      setPull(0)
      setDragging(false)
    }
    const onStart = (e: TouchEvent) => {
      if (busy.current || e.touches.length !== 1 || scrollY > 0) return
      if (e.target instanceof Element && e.target.closest('dialog, [role="dialog"], [role="alertdialog"], [data-no-pull]')) return
      start.current = { x: e.touches[0]!.clientX, y: e.touches[0]!.clientY }
    }
    const onMove = (e: TouchEvent) => {
      if (!start.current) return
      const dx = e.touches[0]!.clientX - start.current.x
      const dy = e.touches[0]!.clientY - start.current.y
      if (dy <= 0 || Math.abs(dx) > dy || scrollY > 0) {
        if (pulled.current > 0 || Math.abs(dx) > 10) reset()
        return
      }
      pulled.current = Math.min(MAX_PULL, dy * 0.5) // resistance, like iOS
      setPull(pulled.current)
      setDragging(true)
    }
    const onEnd = () => {
      if (!start.current) return
      const far = pulled.current >= PULL_THRESHOLD
      start.current = null
      setDragging(false)
      if (!far) {
        reset()
        return
      }
      busy.current = true
      setRefreshing(true)
      setPull(PULL_THRESHOLD)
      // A reload replaces the page. If we're still here afterwards (it failed or was ignored), put the spinner away.
      const done = () => {
        busy.current = false
        setRefreshing(false)
        reset()
      }
      void onRefresh().then(done, done)
    }
    addEventListener('touchstart', onStart, { passive: true })
    addEventListener('touchmove', onMove, { passive: true })
    addEventListener('touchend', onEnd, { passive: true })
    addEventListener('touchcancel', reset, { passive: true })
    return () => {
      removeEventListener('touchstart', onStart)
      removeEventListener('touchmove', onMove)
      removeEventListener('touchend', onEnd)
      removeEventListener('touchcancel', reset)
    }
  }, [onRefresh])

  if (pull === 0 && !refreshing) return null
  const progress = Math.min(1, pull / PULL_THRESHOLD)
  const ready = progress >= 1
  const arc = 2 * Math.PI * 9

  return (
    <div
      role="status"
      aria-label={refreshing ? 'Reloading' : ready ? 'Release to reload' : 'Pull to reload'}
      className={`pointer-events-none fixed inset-x-0 top-0 z-30 flex justify-center ${dragging ? '' : 'transition-transform duration-200'}`}
      style={{ transform: `translateY(calc(max(8px, env(safe-area-inset-top)) + ${pull - 28}px))`, opacity: Math.min(1, pull / 24) }}
    >
      <div className="flex h-9 w-9 items-center justify-center rounded-full bg-card shadow-md shadow-black/10">
        <svg viewBox="0 0 24 24" className={`h-5 w-5 text-muted ${refreshing ? 'ptr-spin' : ''}`} style={refreshing ? undefined : { transform: `rotate(${progress * 270}deg)` }} aria-hidden>
          <circle cx="12" cy="12" r="9" fill="none" stroke="currentColor" strokeOpacity="0.2" strokeWidth="2.4" />
          <circle
            cx="12" cy="12" r="9" fill="none" stroke="currentColor" strokeWidth="2.4" strokeLinecap="round"
            strokeDasharray={`${arc * (refreshing ? 0.3 : progress * 0.85)} ${arc}`}
            className={ready || refreshing ? 'text-accent' : ''}
            transform="rotate(-90 12 12)"
          />
        </svg>
      </div>
    </div>
  )
}
