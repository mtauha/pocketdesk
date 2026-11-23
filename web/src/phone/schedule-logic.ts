import {
  MAX_SCROLL_NOTCHES, MAX_SECONDS, MAX_TEXT, MIN_EVERY_SECONDS,
  type InputScheduleAction, type Schedule, type ScheduleAction, type ScheduleTrigger,
} from '../lib/api/schedules'
import type { Control, ControlAction } from '../lib/api/windows'

/** Pure scheduling helpers for the phone screens (tested on their own). */

export type Mode = 'delay' | 'at' | 'every' | 'after' | 'before'

/** The other schedule for *after* / *before* (r10). */
export interface Chain { scheduleId: string; onlyIfOk: boolean }

/**
 * The trigger the form describes, or why it isn't valid yet. Pure, so it's tested on its own. `days` (r9): on *At*,
 * none = once and all seven = every day; on *Every*, the days it may run on (all seven = any day).
 */
export function buildTrigger(
  mode: Mode, h: string, m: string, s: string, time: string, days: number[], chain: Chain = { scheduleId: '', onlyIfOk: false },
): ScheduleTrigger | string {
  const some = days.length > 0 && days.length < 7 ? [...days].sort((a, b) => a - b) : null
  if (mode === 'at') {
    if (!/^\d{2}:\d{2}(:\d{2})?$/.test(time)) return 'Pick a time.'
    return some ? { kind: 'at', time, daily: false, days: some } : { kind: 'at', time, daily: days.length === 7 }
  }
  if (mode === 'every' && days.length === 0) return 'Pick at least one day.'
  const n = (v: string) => (v.trim() === '' ? 0 : Number(v))
  const parts = [n(h), n(m), n(s)]
  if (parts.some((p) => !Number.isInteger(p) || p < 0)) return 'Use whole numbers.'
  const seconds = parts[0]! * 3600 + parts[1]! * 60 + parts[2]!
  if (seconds > MAX_SECONDS) return 'At most 7 days.'
  if (mode === 'after' || mode === 'before') {
    if (!chain.scheduleId) return 'Pick the other schedule.'
    if (mode === 'after') return { kind: 'after', scheduleId: chain.scheduleId, seconds, ...(chain.onlyIfOk ? { onlyIfOk: true } : {}) }
    if (seconds < MIN_EVERY_SECONDS) return `At least ${MIN_EVERY_SECONDS} seconds before.`
    return { kind: 'before', scheduleId: chain.scheduleId, seconds }
  }
  if (mode === 'every' && seconds < MIN_EVERY_SECONDS) return `At least every ${MIN_EVERY_SECONDS} seconds.`
  if (seconds < 1) return 'Set how long to wait.'
  return mode === 'every' && some ? { kind: mode, seconds, days: some } : { kind: mode, seconds }
}

/** How long before a run the pill appears. */
export const HEADS_UP_MS = 15_000

/** The schedule that runs next, if that's within the heads-up window. */
export function upcoming(schedules: Schedule[] | undefined, now: number): { schedule: Schedule; ms: number } | null {
  let best: { schedule: Schedule; ms: number } | null = null
  for (const s of schedules ?? []) {
    if (!s.enabled || !s.nextRun || (s.skipUntil && Date.parse(s.skipUntil) > Date.parse(s.nextRun))) continue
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

// ---- keyboard and mouse (r5.1) ---------------------------------------------------------------------------

/** Keys the agent accepts by name (mirrors `InputKeys` on the laptop); any single character also works. */
export const NAMED_KEYS: { name: string; label: string }[] = [
  { name: 'Enter', label: 'Enter' }, { name: 'Escape', label: 'Esc' }, { name: 'Tab', label: 'Tab' },
  { name: 'Backspace', label: 'Backspace' }, { name: 'Delete', label: 'Delete' }, { name: 'Space', label: 'Space' },
  { name: 'ArrowUp', label: '↑' }, { name: 'ArrowDown', label: '↓' }, { name: 'ArrowLeft', label: '←' }, { name: 'ArrowRight', label: '→' },
  { name: 'Home', label: 'Home' }, { name: 'End', label: 'End' }, { name: 'PageUp', label: 'Page Up' }, { name: 'PageDown', label: 'Page Down' },
  { name: 'Win', label: 'Windows key' }, { name: 'PrintScreen', label: 'Print Screen' },
  { name: 'MediaPlayPause', label: 'Play / pause' }, { name: 'MediaNext', label: 'Next track' }, { name: 'MediaPrevious', label: 'Previous track' },
  { name: 'VolumeUp', label: 'Volume up' }, { name: 'VolumeDown', label: 'Volume down' }, { name: 'VolumeMute', label: 'Mute' },
  ...Array.from({ length: 12 }, (_, i) => ({ name: `F${i + 1}`, label: `F${i + 1}` })),
]

const modLabels = { ctrl: 'Ctrl', alt: 'Alt', shift: 'Shift', win: 'Win' } as const

/** Starting point for each kind on the Schedules screen. */
export const inputDrafts: { label: string; action: InputScheduleAction }[] = [
  { label: 'Type text', action: { kind: 'type', value: '' } },
  { label: 'Press keys', action: { kind: 'key', name: 'Enter', mods: [] } },
  { label: 'Click', action: { kind: 'click', name: 'left', action: 'click' } },
  { label: 'Scroll', action: { kind: 'scroll', action: 'down', amount: 3 } },
]

/** A label for the list and the audit log. Typed text is never put in it. */
export function inputLabel(a: InputScheduleAction): string {
  switch (a.kind) {
    case 'type': {
      const n = [...a.value].length
      return `Type ${n} character${n === 1 ? '' : 's'}`
    }
    case 'key': {
      const key = NAMED_KEYS.find((k) => k.name === a.name)?.label ?? a.name.toUpperCase()
      return `Press ${[...(a.mods ?? []).map((m) => modLabels[m]), key].join('+')}`
    }
    case 'click': {
      const words = `${a.action === 'double' ? 'double-' : ''}${a.name === 'left' ? '' : `${a.name}-`}click at the pointer`
      return words[0]!.toUpperCase() + words.slice(1)
    }
    case 'scroll': return `Scroll ${a.action} ${a.amount} notch${a.amount === 1 ? '' : 'es'}`
  }
}

/** Why the input action can't be scheduled yet, or null. */
export function inputProblem(a: InputScheduleAction): string | null {
  switch (a.kind) {
    case 'type': return a.value.length === 0 ? 'Type the text to send.' : a.value.length > MAX_TEXT ? 'That’s too long.' : null
    case 'key': return a.name.length === 0 ? 'Choose a key.' : null
    case 'click': return null
    case 'scroll': return Number.isInteger(a.amount) && a.amount >= 1 && a.amount <= MAX_SCROLL_NOTCHES ? null : `1 to ${MAX_SCROLL_NOTCHES} notches.`
  }
}
