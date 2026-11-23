import { useQuery } from '@tanstack/react-query'
import { withStepUp } from './auth'
import { api } from './client'
import type { Modifier, MouseButton } from './input'
import type { ControlAction } from './windows'
import type { Step } from './workflows'

/** Schedules (SPEC › schedules): managed here, run by the laptop agent even while the phone is away. */

/** `days`: 0 = Sunday … 6 = Saturday, laptop time (r9). Missing = any day; on `at` it makes the time repeat. */
export type ScheduleTrigger =
  | { kind: 'delay'; seconds: number }
  | { kind: 'at'; time: string; daily: boolean; days?: number[] | null }
  | { kind: 'every'; seconds: number; days?: number[] | null }
  /** r10: `seconds` (0 = straight away) after each run of another schedule ends; only when it worked if `onlyIfOk`. */
  | { kind: 'after'; scheduleId: string; seconds?: number | null; onlyIfOk?: boolean }
  /** r10: `seconds` before each run of another schedule. */
  | { kind: 'before'; scheduleId: string; seconds: number }

/** Runs around another schedule's runs rather than by the clock. */
export const isChained = (t: ScheduleTrigger): t is Extract<ScheduleTrigger, { kind: 'after' | 'before' }> => t.kind === 'after' || t.kind === 'before'

/** Runs more than once, so days can be skipped (r10). */
export const recurs = (t: ScheduleTrigger) => t.kind === 'every' || isChained(t) || (t.kind === 'at' && (t.daily || (t.days?.length ?? 0) > 0))

/** Monday first, as the phone shows a week. */
export const WEEK = [
  { day: 1, short: 'Mon' }, { day: 2, short: 'Tue' }, { day: 3, short: 'Wed' }, { day: 4, short: 'Thu' },
  { day: 5, short: 'Fri' }, { day: 6, short: 'Sat' }, { day: 0, short: 'Sun' },
] as const
export const WEEKDAYS = [1, 2, 3, 4, 5] as const
export const WEEKENDS = [6, 0] as const

/**
 * Days in words: "Every day", "Weekdays", "Weekends", a range for three or more days in a row ("Mon–Wed", also
 * across the week's end: "Sat–Mon"), otherwise a list, Monday first ("Mon, Wed, Fri").
 */
export function describeDays(days: readonly number[]): string {
  const set = new Set(days.filter((d) => Number.isInteger(d) && d >= 0 && d <= 6))
  if (set.size === 0) return ''
  if (set.size === 7) return 'Every day'
  if (set.size === 5 && WEEKDAYS.every((d) => set.has(d))) return 'Weekdays'
  if (set.size === 2 && WEEKENDS.every((d) => set.has(d))) return 'Weekends'
  const on = WEEK.map((w) => set.has(w.day))
  // Start on Monday — unless a run of days wraps from Sunday into Monday; then start after the first free day.
  const start = on[0] && on[6] ? on.findIndex((x) => !x) + 1 : 0
  const runs: string[][] = []
  let run: string[] = []
  for (let i = 0; i < 7; i++) {
    const k = (start + i) % 7
    if (on[k]) run.push(WEEK[k]!.short)
    else if (run.length) { runs.push(run); run = [] }
  }
  if (run.length) runs.push(run)
  return runs.map((r) => (r.length >= 3 ? `${r[0]}–${r[r.length - 1]}` : r.join(', '))).join(', ')
}

/** The days a trigger runs on, or null for any day. */
export function triggerDays(t: ScheduleTrigger): number[] | null {
  if (t.kind !== 'at' && t.kind !== 'every') return null
  if (t.days && t.days.length > 0 && t.days.length < 7) return t.days
  return null
}

/** Per-schedule options (r8): wake the laptop for it, keep retrying until it works. Both off by default. */
export interface ScheduleFlags { wake?: boolean; retry?: boolean }
/** A trigger with its options, as written in workflow JSON. */
export type ScheduleSpec = ScheduleTrigger & ScheduleFlags

export type SystemActionName = 'lock' | 'sleep' | 'restart' | 'shutdown' | 'keep-awake-on' | 'keep-awake-off'

/** Keyboard and mouse (r5.1): the same keys and buttons as the trackpad screen. */
export type InputScheduleAction =
  | { kind: 'type'; value: string }
  | { kind: 'key'; name: string; mods?: Modifier[] }
  | { kind: 'click'; name: MouseButton; action: 'click' | 'double' }
  | { kind: 'scroll'; action: 'up' | 'down'; amount: number }

export type ScheduleAction =
  | { kind: 'control'; appId: string; expect: { type: string; name: string; ancestorPath: string }; action: ControlAction; value?: string | null }
  | { kind: 'launch'; appId: string }
  | { kind: 'system'; name: SystemActionName }
  | InputScheduleAction
  /** A saved workflow, or throwaway steps (r7). */
  | { kind: 'workflow'; workflowId?: string | null; steps?: Step[] | null }

export const isInputAction = (a: ScheduleAction): a is InputScheduleAction => ['type', 'key', 'click', 'scroll'].includes(a.kind)

export const MAX_TEXT = 10_000
export const MAX_SCROLL_NOTCHES = 50

export interface Schedule {
  id: string
  label: string
  trigger: ScheduleTrigger
  action: ScheduleAction
  enabled: boolean
  created: string
  nextRun: string | null
  lastRun: string | null
  lastResult: string | null
  runs: number
  wake: boolean
  retry: boolean
  /** Set while a failed or late run is being tried again: the time that run was due. */
  retryFrom: string | null
  /** r10: runs before this (laptop midnight) are skipped. */
  skipUntil?: string | null
}

/** Windows' "Allow wake timers" setting, on mains and on battery. */
export interface WakePolicy { ac: 'on' | 'off' | 'important' | 'unknown'; dc: 'on' | 'off' | 'important' | 'unknown' }

export const MIN_EVERY_SECONDS = 10
export const MAX_SECONDS = 7 * 24 * 3600

/** The list is pushed over the sync socket; this only loads it when a screen opens first. */
export const useSchedules = (enabled: boolean) =>
  useQuery({ queryKey: ['schedules'], queryFn: ({ signal }) => api.get<Schedule[]>('/schedules', { signal, userIntent: true }), enabled })

/** Face ID approves the exact schedule — it will run while you're away. */
export const createSchedule = (label: string, trigger: ScheduleTrigger, action: ScheduleAction, flags: ScheduleFlags = {}) =>
  withStepUp<Schedule>('POST', '/schedules', { label, trigger, action, wake: flags.wake === true, retry: flags.retry === true })
/** Waking and retrying let a schedule do more while you're away, so changing them needs Face ID. */
export const setScheduleOptions = (id: string, wake: boolean, retry: boolean) =>
  withStepUp<{ ok: true }>('POST', `/schedules/${encodeURIComponent(id)}/options`, { wake, retry })
export const useWakePolicy = (enabled: boolean) =>
  useQuery({ queryKey: ['wake-policy'], queryFn: ({ signal }) => api.get<WakePolicy>('/schedules/wake', { signal }), enabled, staleTime: 30_000 })

/** What to tell the owner about Windows' wake timers, or null when they're on everywhere. */
export function wakeWarning(p: WakePolicy | undefined): string | null {
  if (!p) return null
  const off = (v: WakePolicy['ac']) => v !== 'on' && v !== 'unknown'
  if (off(p.ac) && off(p.dc)) return 'Windows has wake timers off, so the laptop won’t wake for this. Turn them on: Power Options → Change plan settings → Change advanced power settings → Sleep → Allow wake timers → Enable (both).'
  if (off(p.dc)) return 'Windows only allows wake timers when plugged in. On battery the laptop won’t wake for this (Power Options → … → Sleep → Allow wake timers → On battery: Enable).'
  if (off(p.ac)) return 'Windows only allows wake timers on battery. Plugged in, the laptop won’t wake for this (Power Options → … → Sleep → Allow wake timers → Plugged in: Enable).'
  return null
}
export const pauseSchedule = (id: string) => api.post<{ ok: true }>(`/schedules/${encodeURIComponent(id)}/pause`, {})
export const resumeSchedule = (id: string) => withStepUp<{ ok: true }>('POST', `/schedules/${encodeURIComponent(id)}/resume`, {})
export const deleteSchedule = (id: string) => api.post<{ ok: true }>(`/schedules/${encodeURIComponent(id)}/delete`, {})
/** Skips today and the next `days` − 1 days (1 = today only). Only takes runs away, so no Face ID. */
export const skipSchedule = (id: string, days: number) => api.post<{ ok: true }>(`/schedules/${encodeURIComponent(id)}/skip`, { days })
/** Puts the skipped runs back: Face ID, like resuming. */
export const unskipSchedule = (id: string) => withStepUp<{ ok: true }>('POST', `/schedules/${encodeURIComponent(id)}/unskip`, {})

/**
 * The skip choices from `today` (0 = Sunday): "Today" (1 day), then "Until <day>" for each of the next six days
 * after tomorrow — the day named is the one it runs again.
 */
export function skipChoices(today: number): { days: number; label: string }[] {
  const name = (d: number) => WEEK.find((w) => w.day === d)!.short
  return [
    { days: 1, label: 'Today' },
    ...[2, 3, 4, 5, 6, 7].map((n) => ({ days: n, label: n === 7 ? `Until next ${name(today)}` : `Until ${name((today + n) % 7)}` })),
  ]
}

/** "Skipped today" / "Skipped until Mon", or null when it isn't skipping at `now`. */
export function skipText(s: Pick<Schedule, 'skipUntil'>, now: number): string | null {
  if (!s.skipUntil || Date.parse(s.skipUntil) <= now) return null
  const until = new Date(s.skipUntil)
  const tomorrow = new Date(now)
  tomorrow.setHours(0, 0, 0, 0)
  tomorrow.setDate(tomorrow.getDate() + 1)
  if (until.getTime() <= tomorrow.getTime()) return 'Skipped today'
  return `Skipped until ${WEEK.find((w) => w.day === until.getDay())!.short}`
}

// ---- words ---------------------------------------------------------------------------------------------

export function duration(seconds: number): string {
  const d = Math.floor(seconds / 86400)
  const h = Math.floor((seconds % 86400) / 3600)
  const m = Math.floor((seconds % 3600) / 60)
  const s = seconds % 60
  const parts = [d && `${d} d`, h && `${h} h`, m && `${m} min`, s && `${s} s`].filter(Boolean)
  return parts.length ? parts.join(' ') : '0 s'
}

/** Short countdown: 1:05:09, 4:07, 0:12. */
export function countdown(seconds: number): string {
  const s = Math.max(0, Math.ceil(seconds))
  const h = Math.floor(s / 3600)
  const m = Math.floor((s % 3600) / 60)
  const pad = (n: number) => String(n).padStart(2, '0')
  return h > 0 ? `${h}:${pad(m)}:${pad(s % 60)}` : `${m}:${pad(s % 60)}`
}

/** `nameOf` finds another schedule's label (for *after* / *before*). */
export function describeTrigger(t: ScheduleTrigger, nameOf?: (id: string) => string | undefined): string {
  const other = () => {
    const name = isChained(t) ? nameOf?.(t.scheduleId) : undefined
    return name ? `“${name}”` : 'a deleted schedule'
  }
  switch (t.kind) {
    case 'after': {
      const when = t.seconds ? `${duration(t.seconds)} after` : 'Right after'
      return `${when} ${other()}${t.onlyIfOk ? ' · if it worked' : ''}`
    }
    case 'before': return `${duration(t.seconds)} before ${other()}`
    case 'delay': return `Once, ${duration(t.seconds)} after it was set`
    case 'at': {
      const when = triggerDays(t) ? describeDays(triggerDays(t)!) : t.daily || (t.days?.length ?? 0) === 7 ? 'Every day' : 'Once'
      return `${when} at ${t.time.length === 5 ? `${t.time}:00` : t.time}`
    }
    case 'every': return `Every ${duration(t.seconds)}${triggerDays(t) ? ` · ${describeDays(triggerDays(t)!)}` : ''}`
  }
}

export const systemActionLabels: Record<SystemActionName, string> = {
  lock: 'Lock the laptop',
  sleep: 'Put the laptop to sleep',
  restart: 'Restart the laptop',
  shutdown: 'Shut down the laptop',
  'keep-awake-on': 'Turn keep awake on',
  'keep-awake-off': 'Turn keep awake off',
}

/** Which capability each system action needs (mirrors the agent). */
export const systemActionCapability: Record<SystemActionName, string> = {
  lock: 'lock', sleep: 'sleep', restart: 'shutdown-restart', shutdown: 'shutdown-restart', 'keep-awake-on': 'keep-awake', 'keep-awake-off': 'keep-awake',
}

/** Where a schedule stands, in words, at `now`. */
export function scheduleStatus(s: Schedule, now: number): string {
  if (s.enabled && s.nextRun && s.retryFrom) {
    const left = (Date.parse(s.nextRun) - now) / 1000
    const why = s.lastResult ? ` — ${s.lastResult.replace(/^(fail|skipped): /, '')}` : ''
    return left <= 0 ? `Retrying now…${why}` : `Retrying in ${countdown(left)}${why}`
  }
  if (s.enabled && s.nextRun) {
    const left = (Date.parse(s.nextRun) - now) / 1000
    const skip = skipText(s, now)
    return left <= 0 ? 'Running now…' : `${skip ? `${skip} · next` : 'Next'} in ${left < 60 ? countdown(left) : duration(Math.round(left))}`
  }
  if (s.enabled && isChained(s.trigger)) return skipText(s, now) ?? 'Waiting for the other schedule'
  if (!s.enabled && (s.nextRun || isChained(s.trigger))) return 'Paused'
  if (s.lastResult === 'ok') return 'Done'
  if (s.lastResult?.startsWith('missed')) return 'Missed — the laptop was asleep'
  return s.lastResult ? `Ended: ${s.lastResult.replace(/^(fail|skipped): /, '')}` : 'Ended'
}
