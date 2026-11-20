import { useQuery } from '@tanstack/react-query'
import { withStepUp } from './auth'
import { api } from './client'
import type { Modifier, MouseButton } from './input'
import type { ControlAction } from './windows'
import type { Step } from './workflows'

/** Schedules (SPEC › schedules): managed here, run by the laptop agent even while the phone is away. */

export type ScheduleTrigger =
  | { kind: 'delay'; seconds: number }
  | { kind: 'at'; time: string; daily: boolean }
  | { kind: 'every'; seconds: number }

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

export function describeTrigger(t: ScheduleTrigger): string {
  switch (t.kind) {
    case 'delay': return `Once, ${duration(t.seconds)} after it was set`
    case 'at': return `${t.daily ? 'Every day' : 'Once'} at ${t.time.length === 5 ? `${t.time}:00` : t.time}`
    case 'every': return `Every ${duration(t.seconds)}`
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
    return left <= 0 ? 'Running now…' : `Next in ${left < 60 ? countdown(left) : duration(Math.round(left))}`
  }
  if (!s.enabled && s.nextRun) return 'Paused'
  if (s.lastResult === 'ok') return 'Done'
  if (s.lastResult?.startsWith('missed')) return 'Missed — the laptop was asleep'
  return s.lastResult ? `Ended: ${s.lastResult.replace(/^(fail|skipped): /, '')}` : 'Ended'
}
