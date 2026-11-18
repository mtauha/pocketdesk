import { useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import { countdown, pauseSchedule, type Schedule } from '../lib/api/schedules'
import { useNow } from '../lib/use-now'
import { upcoming } from './schedule-logic'

/**
 * A Dynamic Island–style pill for the next 15 seconds before a schedule runs: compact, it shows the countdown;
 * tapped, it opens to show what will happen and lets you pause it. Lives inside Connector — iOS keeps the real
 * Dynamic Island (Live Activities) for native apps.
 */
export function UpcomingIsland() {
  // Reads the list the sync socket keeps current; never fetches on its own.
  const schedules = useQuery<Schedule[]>({ queryKey: ['schedules'], enabled: false })
  const hasSoon = (schedules.data ?? []).some((s) => s.enabled && s.nextRun)
  const now = useNow(250, hasSoon)
  const [open, setOpen] = useState(false)
  const [pausing, setPausing] = useState(false)
  const next = upcoming(schedules.data, now)
  if (!next) return null

  const seconds = next.ms / 1000
  return (
    <div className="pointer-events-none fixed inset-x-0 top-[max(6px,env(safe-area-inset-top))] z-50 flex justify-center px-4">
      {open ? (
        <div className="island pointer-events-auto w-full max-w-sm rounded-[28px] bg-black px-5 py-4 text-white shadow-lg shadow-black/30">
          <button type="button" onClick={() => setOpen(false)} aria-expanded aria-label={`${next.schedule.label} in ${Math.ceil(seconds)} seconds. Tap to shrink.`} className="flex w-full items-center gap-3 text-left">
            <Clock />
            <span className="min-w-0 flex-1 text-[15px] font-semibold [overflow-wrap:anywhere]">{next.schedule.label}</span>
            <span className="text-2xl font-semibold tabular-nums">{countdown(seconds)}</span>
          </button>
          <div className="mt-3 flex items-center gap-2">
            <p className="flex-1 text-xs text-white/60">Runs on the laptop in {Math.ceil(seconds)} s</p>
            <button
              type="button"
              disabled={pausing}
              onClick={() => {
                setPausing(true)
                void pauseSchedule(next.schedule.id).catch(() => {}).finally(() => { setPausing(false); setOpen(false) })
              }}
              className="min-h-8 rounded-full bg-white/15 px-3 text-sm font-semibold disabled:opacity-60"
            >
              {pausing ? 'Pausing…' : 'Pause'}
            </button>
          </div>
        </div>
      ) : (
        <button
          type="button"
          onClick={() => setOpen(true)}
          aria-expanded={false}
          aria-label={`Scheduled action in ${Math.ceil(seconds)} seconds. Tap for details.`}
          className="island pointer-events-auto flex h-9 items-center gap-2 rounded-full bg-black px-4 text-white shadow-lg shadow-black/30"
        >
          <Clock />
          <span className="text-[15px] font-semibold tabular-nums">{countdown(seconds)}</span>
        </button>
      )}
    </div>
  )
}

function Clock() {
  return (
    <svg viewBox="0 0 24 24" className="h-4 w-4 shrink-0 text-orange-400" fill="none" stroke="currentColor" strokeWidth="2.4" aria-hidden>
      <circle cx="12" cy="12" r="8.5" />
      <path d="M12 7.5V12l3 2" strokeLinecap="round" />
    </svg>
  )
}
