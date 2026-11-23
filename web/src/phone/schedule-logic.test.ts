import { describe, expect, it } from 'vitest'
import { countdown, describeDays, describeTrigger, duration, scheduleStatus, skipChoices, skipText, wakeWarning, type Schedule } from '../lib/api/schedules'
import type { Control } from '../lib/api/windows'
import { buildTrigger, inputLabel, inputProblem, scheduleFor, upcoming } from './schedule-logic'

const base: Schedule = {
  id: 's1', label: 'Lock the laptop', trigger: { kind: 'delay', seconds: 60 }, action: { kind: 'system', name: 'lock' },
  enabled: true, created: '2026-11-18T12:00:00Z', nextRun: '2026-11-18T12:01:00Z', lastRun: null, lastResult: null, runs: 0,
  wake: false, retry: false, retryFrom: null,
}
const at = (iso: string) => Date.parse(iso)
const ALL = [0, 1, 2, 3, 4, 5, 6]

describe('buildTrigger', () => {
  it('turns hours, minutes and seconds into one delay or interval', () => {
    expect(buildTrigger('delay', '1', '30', '5', '', [])).toEqual({ kind: 'delay', seconds: 5405 })
    expect(buildTrigger('every', '', '', '10', '', ALL)).toEqual({ kind: 'every', seconds: 10 })
  })

  it('explains what is missing instead of building a bad trigger', () => {
    expect(buildTrigger('delay', '', '', '', '', [])).toBe('Set how long to wait.')
    expect(buildTrigger('every', '', '', '5', '', ALL)).toMatch(/at least every 10 seconds/i)
    expect(buildTrigger('delay', '200', '', '', '', [])).toBe('At most 7 days.')
    expect(buildTrigger('at', '', '', '', '', [])).toBe('Pick a time.')
  })

  it('takes a clock time, once or every day', () => {
    expect(buildTrigger('at', '', '', '', '18:30:15', ALL)).toEqual({ kind: 'at', time: '18:30:15', daily: true })
    expect(buildTrigger('at', '', '', '', '07:05', [])).toEqual({ kind: 'at', time: '07:05', daily: false })
  })
})

describe('days (r9)', () => {
  it('names the usual sets', () => {
    expect(describeDays([0, 1, 2, 3, 4, 5, 6])).toBe('Every day')
    expect(describeDays([5, 1, 3, 2, 4])).toBe('Weekdays')
    expect(describeDays([6, 0])).toBe('Weekends')
  })

  it('turns three or more days in a row into a range, even across the weekend', () => {
    expect(describeDays([1, 2, 3])).toBe('Mon–Wed')
    expect(describeDays([1, 2, 3, 5])).toBe('Mon–Wed, Fri')
    expect(describeDays([5, 6, 0])).toBe('Fri–Sun')
    expect(describeDays([6, 0, 1])).toBe('Sat–Mon')
    expect(describeDays([3, 6, 0, 1])).toBe('Wed, Sat–Mon')
    expect(describeDays([1, 2, 3, 4, 5, 6])).toBe('Mon–Sat')
  })

  it('lists the rest, Monday first', () => {
    expect(describeDays([5, 1, 3])).toBe('Mon, Wed, Fri')
    expect(describeDays([1, 2])).toBe('Mon, Tue')
    expect(describeDays([0])).toBe('Sun')
  })

  it('builds triggers from the picker', () => {
    expect(buildTrigger('at', '', '', '', '09:00', [5, 1])).toEqual({ kind: 'at', time: '09:00', daily: false, days: [1, 5] })
    expect(buildTrigger('at', '', '', '', '09:00', [])).toEqual({ kind: 'at', time: '09:00', daily: false })
    expect(buildTrigger('every', '', '10', '', '', [1, 2, 3, 4, 5])).toEqual({ kind: 'every', seconds: 600, days: [1, 2, 3, 4, 5] })
    expect(buildTrigger('every', '', '10', '', '', [])).toBe('Pick at least one day.')
  })

  it('says the days in the schedule list', () => {
    expect(describeTrigger({ kind: 'at', time: '18:00', daily: false, days: [1, 2, 3, 4, 5] })).toBe('Weekdays at 18:00:00')
    expect(describeTrigger({ kind: 'at', time: '07:30', daily: false, days: [1, 2, 3] })).toBe('Mon–Wed at 07:30:00')
    expect(describeTrigger({ kind: 'every', seconds: 600, days: [6, 0] })).toBe('Every 10 min · Weekends')
  })
})

describe('words', () => {
  it('durations and countdowns', () => {
    expect(duration(5405)).toBe('1 h 30 min 5 s')
    expect(duration(90061)).toBe('1 d 1 h 1 min 1 s')
    expect(countdown(12.2)).toBe('0:13')
    expect(countdown(3725)).toBe('1:02:05')
  })

  it('triggers', () => {
    expect(describeTrigger({ kind: 'every', seconds: 600 })).toBe('Every 10 min')
    expect(describeTrigger({ kind: 'at', time: '18:30', daily: true })).toBe('Every day at 18:30:00')
    expect(describeTrigger({ kind: 'delay', seconds: 30 })).toBe('Once, 30 s after it was set')
  })

  it('status: counting down, paused, done, missed', () => {
    expect(scheduleStatus(base, at('2026-11-18T12:00:48Z'))).toBe('Next in 0:12')
    expect(scheduleStatus(base, at('2026-11-18T11:55:00Z'))).toBe('Next in 6 min')
    expect(scheduleStatus({ ...base, enabled: false }, 0)).toBe('Paused')
    expect(scheduleStatus({ ...base, enabled: false, nextRun: null, lastResult: 'ok' }, 0)).toBe('Done')
    expect(scheduleStatus({ ...base, enabled: false, nextRun: null, lastResult: 'missed: the laptop was asleep or busy' }, 0)).toMatch(/^Missed/)
    expect(scheduleStatus({ ...base, enabled: false, nextRun: null, lastResult: 'fail: control not on screen' }, 0)).toBe('Ended: control not on screen')
  })
})

describe('schedule options (r8)', () => {
  it('says when a run is being retried, and why', () => {
    const retrying = { ...base, retry: true, retryFrom: '2026-11-18T12:00:00Z', nextRun: '2026-11-18T12:01:00Z', lastResult: 'fail: control not on screen' }
    expect(scheduleStatus(retrying, at('2026-11-18T12:00:20Z'))).toBe('Retrying in 0:40 — control not on screen')
  })

  it('warns when Windows won’t honour the wake timer', () => {
    expect(wakeWarning({ ac: 'on', dc: 'on' })).toBeNull()
    expect(wakeWarning({ ac: 'on', dc: 'unknown' })).toBeNull()
    expect(wakeWarning({ ac: 'on', dc: 'important' })).toMatch(/plugged in/)
    expect(wakeWarning({ ac: 'off', dc: 'off' })).toMatch(/wake timers off/)
  })
})

describe('upcoming', () => {
  const now = at('2026-11-18T12:00:50Z')

  it('shows the soonest run within the next 15 seconds', () => {
    const later = { ...base, id: 's2', label: 'Sleep', nextRun: '2026-11-18T12:01:03Z' }
    expect(upcoming([later, base], now)).toEqual({ schedule: base, ms: 10_000 })
  })

  it('stays hidden when nothing runs soon, or it is paused', () => {
    expect(upcoming([base], at('2026-11-18T12:00:40Z'))).toBeNull()
    expect(upcoming([{ ...base, enabled: false }], now)).toBeNull()
    expect(upcoming(undefined, now)).toBeNull()
  })
})

describe('scheduleFor', () => {
  const control = (over: Partial<Control>): Control => ({
    controlId: '1', type: 'Button', name: 'Clock out', ancestorPath: 'Main', actions: ['invoke'], enabled: true,
    value: null, toggled: null, expanded: null, selected: null, ...over,
  })

  it('schedules exactly what a tap would do, matched by type, name and position', () => {
    expect(scheduleFor(control({}), 'wf', 'Workfolio')).toEqual({
      label: 'Press “Clock out” in Workfolio',
      action: { kind: 'control', appId: 'wf', expect: { type: 'Button', name: 'Clock out', ancestorPath: 'Main' }, action: 'invoke', value: null },
    })
    expect(scheduleFor(control({ actions: ['expand', 'collapse'], expanded: true }), 'a', 'A').action).toMatchObject({ action: 'collapse' })
    expect(scheduleFor(control({ type: 'Edit', name: 'Prompt', actions: ['set-value'], value: 'hi' }), 'a', 'A').action).toMatchObject({ action: 'set-value', value: 'hi' })
  })
})

describe('keyboard and mouse schedules', () => {
  it('labels say what happens, never the typed text', () => {
    expect(inputLabel({ kind: 'type', value: 'secret 😀' })).toBe('Type 8 characters')
    expect(inputLabel({ kind: 'key', name: 'c', mods: ['ctrl', 'shift'] })).toBe('Press Ctrl+Shift+C')
    expect(inputLabel({ kind: 'key', name: 'ArrowLeft' })).toBe('Press ←')
    expect(inputLabel({ kind: 'click', name: 'left', action: 'click' })).toBe('Click at the pointer')
    expect(inputLabel({ kind: 'click', name: 'right', action: 'double' })).toBe('Double-right-click at the pointer')
    expect(inputLabel({ kind: 'scroll', action: 'down', amount: 1 })).toBe('Scroll down 1 notch')
  })

  it('says what is missing', () => {
    expect(inputProblem({ kind: 'type', value: '' })).toBe('Type the text to send.')
    expect(inputProblem({ kind: 'key', name: '' })).toBe('Choose a key.')
    expect(inputProblem({ kind: 'scroll', action: 'up', amount: 0 })).toMatch(/notches/)
    expect(inputProblem({ kind: 'click', name: 'middle', action: 'click' })).toBeNull()
  })
})

describe('before / after another schedule, and skipping (r10)', () => {
  const nameOf = (id: string) => ({ a: 'Backup' } as Record<string, string>)[id]

  it('builds chained triggers', () => {
    const chain = { scheduleId: 'a', onlyIfOk: true }
    expect(buildTrigger('after', '', '', '', '', [], chain)).toEqual({ kind: 'after', scheduleId: 'a', seconds: 0, onlyIfOk: true })
    expect(buildTrigger('before', '', '10', '', '', [], chain)).toEqual({ kind: 'before', scheduleId: 'a', seconds: 600 })
    expect(buildTrigger('before', '', '', '5', '', [], chain)).toMatch(/at least 10 seconds/i)
    expect(buildTrigger('after', '', '5', '', '', [])).toBe('Pick the other schedule.')
  })

  it('says what it follows', () => {
    expect(describeTrigger({ kind: 'after', scheduleId: 'a', seconds: 0 }, nameOf)).toBe('Right after “Backup”')
    expect(describeTrigger({ kind: 'after', scheduleId: 'a', seconds: 300, onlyIfOk: true }, nameOf)).toBe('5 min after “Backup” · if it worked')
    expect(describeTrigger({ kind: 'before', scheduleId: 'a', seconds: 600 }, nameOf)).toBe('10 min before “Backup”')
    expect(describeTrigger({ kind: 'before', scheduleId: 'gone', seconds: 600 }, nameOf)).toBe('10 min before a deleted schedule')
  })

  it('a waiting chained schedule is waiting, and pausing it shows', () => {
    const s: Schedule = { ...base, trigger: { kind: 'after', scheduleId: 'a' }, nextRun: null }
    expect(scheduleStatus(s, 0)).toBe('Waiting for the other schedule')
    expect(scheduleStatus({ ...s, enabled: false }, 0)).toBe('Paused')
  })

  it('offers today, then the days it can run again on', () => {
    const fri = skipChoices(5)
    expect(fri.map((c) => c.label)).toEqual(['Today', 'Until Sun', 'Until Mon', 'Until Tue', 'Until Wed', 'Until Thu', 'Until next Fri'])
    expect(fri.find((c) => c.label === 'Until Mon')!.days).toBe(3)
  })

  it('says how long it skips', () => {
    const now = new Date(2026, 10, 20, 12, 0).getTime() // Friday, phone time
    expect(skipText({ skipUntil: new Date(2026, 10, 21).toISOString() }, now)).toBe('Skipped today')
    expect(skipText({ skipUntil: new Date(2026, 10, 23).toISOString() }, now)).toBe('Skipped until Mon')
    expect(skipText({ skipUntil: new Date(2026, 10, 19).toISOString() }, now)).toBeNull()
    const skipping = { ...base, skipUntil: new Date(2026, 10, 23).toISOString(), nextRun: new Date(2026, 10, 23, 9).toISOString() }
    expect(scheduleStatus(skipping, now)).toBe('Skipped until Mon · next in 2 d 21 h')
  })
})
