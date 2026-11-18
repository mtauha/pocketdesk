import { MAX_SECONDS, MIN_EVERY_SECONDS, type Schedule, type ScheduleAction, type ScheduleTrigger } from '../lib/api/schedules'
import type { Control, ControlAction } from '../lib/api/windows'

/** Pure scheduling helpers for the phone screens (tested on their own). */

export type Mode = 'delay' | 'at' | 'every'

/** The trigger the form describes, or why it isn't valid yet. Pure, so it's tested on its own. */
export function buildTrigger(mode: Mode, h: string, m: string, s: string, time: string, daily: boolean): ScheduleTrigger | string {
  if (mode === 'at') return /^\d{2}:\d{2}(:\d{2})?$/.test(time) ? { kind: 'at', time, daily } : 'Pick a time.'
  const n = (v: string) => (v.trim() === '' ? 0 : Number(v))
  const parts = [n(h), n(m), n(s)]
  if (parts.some((p) => !Number.isInteger(p) || p < 0)) return 'Use whole numbers.'
  const seconds = parts[0]! * 3600 + parts[1]! * 60 + parts[2]!
  if (seconds > MAX_SECONDS) return 'At most 7 days.'
  if (mode === 'every' && seconds < MIN_EVERY_SECONDS) return `At least every ${MIN_EVERY_SECONDS} seconds.`
  if (seconds < 1) return 'Set how long to wait.'
  return { kind: mode, seconds }
}

/** How long before a run the pill appears. */
export const HEADS_UP_MS = 15_000

/** The schedule that runs next, if that's within the heads-up window. */
export function upcoming(schedules: Schedule[] | undefined, now: number): { schedule: Schedule; ms: number } | null {
  let best: { schedule: Schedule; ms: number } | null = null
  for (const s of schedules ?? []) {
    if (!s.enabled || !s.nextRun) continue
    const ms = Date.parse(s.nextRun) - now
    if (ms > 0 && ms <= HEADS_UP_MS && (!best || ms < best.ms)) best = { schedule: s, ms }
  }
  return best
}

/** What scheduling this control would do: the same action a tap does now. */
export function scheduleFor(c: Control, appId: string, appName: string): { label: string; action: ScheduleAction } {
  const action: ControlAction = c.actions.includes('set-value') ? 'set-value'
    : c.actions.includes('toggle') ? 'toggle'
      : c.actions.includes('expand') ? (c.expanded ? 'collapse' : 'expand')
        : c.actions.includes('invoke') ? 'invoke' : 'select'
  const verb = { invoke: 'Press', toggle: 'Toggle', 'set-value': 'Set', expand: 'Expand', collapse: 'Collapse', select: 'Select' }[action]
  return {
    label: `${verb} “${c.name}” in ${appName}`.slice(0, 80),
    action: { kind: 'control', appId, expect: { type: c.type, name: c.name, ancestorPath: c.ancestorPath }, action, value: action === 'set-value' ? c.value ?? '' : null },
  }
}
