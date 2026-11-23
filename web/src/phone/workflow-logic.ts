import { describeDays, duration, MAX_SCROLL_NOTCHES, MAX_SECONDS, MAX_TEXT, MIN_EVERY_SECONDS, systemActionLabels, type ScheduleSpec, type SystemActionName } from '../lib/api/schedules'
import type { ControlAction } from '../lib/api/windows'
import { LIMITS, type Condition, type ControlTest, type LaterTrigger, type Step, type StepAction } from '../lib/api/workflows'
import { inputLabel, inputProblem } from './schedule-logic'

/** Pure workflow helpers (SPEC › workflows, r7): wording, editing the step tree, and the JSON editor's parser. */

export interface Names {
  apps: { id: string; name: string }[]
  workflows: { id: string; name: string }[]
  /** Schedules by label, for a schedule that runs before or after another (r10). */
  schedules?: { id: string; name: string }[]
}

// ---- the step tree -------------------------------------------------------------------------------------

export type Branch = 'then' | 'else' | 'steps'
/** Where a list of steps sits: [] is the top level; each hop is a step index and which of its lists. */
export type ListPath = { index: number; branch: Branch }[]

export const branchesOf = (s: Step): Branch[] =>
  s.kind === 'if' ? ['then', 'else'] : s.kind === 'repeat' || s.kind === 'later' ? ['steps'] : []

function branchList(s: Step, b: Branch): Step[] {
  if (s.kind === 'if') return b === 'else' ? s.else : s.then
  if (s.kind === 'repeat' || s.kind === 'later') return s.steps
  return []
}

function withBranch(s: Step, b: Branch, list: Step[]): Step {
  if (s.kind === 'if') return b === 'else' ? { ...s, else: list } : { ...s, then: list }
  if (s.kind === 'repeat' || s.kind === 'later') return { ...s, steps: list }
  return s
}

export function getList(steps: Step[], path: ListPath): Step[] {
  let list = steps
  for (const hop of path) list = branchList(list[hop.index]!, hop.branch)
  return list
}

/** Returns a new tree with the list at `path` replaced by `change(list)`. */
export function updateList(steps: Step[], path: ListPath, change: (list: Step[]) => Step[]): Step[] {
  if (path.length === 0) return change(steps)
  const [hop, ...rest] = path
  return steps.map((s, i) => (i === hop!.index ? withBranch(s, hop!.branch, updateList(branchList(s, hop!.branch), rest, change)) : s))
}

export const insertStep = (steps: Step[], path: ListPath, at: number, step: Step) =>
  updateList(steps, path, (l) => [...l.slice(0, at), step, ...l.slice(at)])
export const replaceStep = (steps: Step[], path: ListPath, at: number, step: Step) =>
  updateList(steps, path, (l) => l.map((s, i) => (i === at ? step : s)))
export const removeStep = (steps: Step[], path: ListPath, at: number) => updateList(steps, path, (l) => l.filter((_, i) => i !== at))
export const moveStep = (steps: Step[], path: ListPath, at: number, by: -1 | 1) =>
  updateList(steps, path, (l) => {
    const to = at + by
    if (to < 0 || to >= l.length) return l
    const copy = [...l]
    ;[copy[at], copy[to]] = [copy[to]!, copy[at]!]
    return copy
  })

/** All steps, counted the way the laptop counts them (not following `run` into other workflows). */
export function countSteps(steps: Step[]): number {
  return steps.reduce((n, s) => n + 1 + branchesOf(s).reduce((m, b) => m + countSteps(branchList(s, b)), 0), 0)
}

export function depthOf(steps: Step[]): number {
  return steps.reduce((d, s) => Math.max(d, 1 + Math.max(0, ...branchesOf(s).map((b) => depthOf(branchList(s, b))))), 0)
}

/** Saved workflows these steps run directly. */
export function usesOf(steps: Step[]): string[] {
  const out = new Set<string>()
  const walk = (list: Step[]) => list.forEach((s) => { if (s.kind === 'run') out.add(s.workflowId); branchesOf(s).forEach((b) => walk(branchList(s, b))) })
  walk(steps)
  return [...out]
}

/** The laptop sends unset fields as null; the phone's types leave them out. */
export function stripNulls<T>(value: T): T {
  if (Array.isArray(value)) return value.map(stripNulls) as T
  if (value && typeof value === 'object') {
    return Object.fromEntries(Object.entries(value).filter(([, v]) => v !== null && v !== undefined).map(([k, v]) => [k, stripNulls(v)])) as T
  }
  return value
}

// ---- drafts and problems -------------------------------------------------------------------------------------

/** A step being edited: a new `do` step has no action until one is picked. */
export type DraftStep = Step | { kind: 'do'; action: null; optional?: boolean }

/** A fresh step of each kind, ready to edit. `do` starts without an action: the sheet asks for one first. */
export function draftStep(kind: Step['kind']): DraftStep {
  switch (kind) {
    case 'do': return { kind, action: null }
    case 'wait': return { kind, seconds: 60 }
    case 'wait-until': return { kind, when: { kind: 'locked', not: true }, seconds: 300 }
    case 'if': return { kind, when: { kind: 'locked' }, then: [], else: [] }
    case 'repeat': return { kind, times: 3, steps: [] }
    case 'run': return { kind, workflowId: '' }
    case 'later': return { kind, trigger: { kind: 'delay', seconds: 600 }, steps: [] }
    case 'stop': return { kind }
  }
}

const isTime = (t: string) => /^([01]\d|2[0-3]):[0-5]\d(:[0-5]\d)?$/.test(t)

/** What's wrong with a step's own fields, or null. (Its inner steps are checked by `treeProblem`.) */
export function stepProblem(s: Step): string | null {
  switch (s.kind) {
    case 'do': {
      const a = s.action
      if (a.kind === 'type' || a.kind === 'key' || a.kind === 'click' || a.kind === 'scroll') return inputProblem(a)
      if (a.kind === 'control' && a.action === 'set-value' && (a.value ?? '').length > MAX_TEXT) return 'That text is too long.'
      return null
    }
    case 'wait': case 'wait-until':
      if (s.seconds < 1) return 'Set how long.'
      if (s.seconds > LIMITS.waitSeconds) return 'At most 24 hours.'
      return s.kind === 'wait-until' ? conditionProblem(s.when) : null
    case 'if': return conditionProblem(s.when)
    case 'repeat':
      if (!Number.isInteger(s.times) || s.times < 1 || s.times > LIMITS.times) return `Repeat 1 to ${LIMITS.times} times.`
      return s.when ? conditionProblem(s.when) : null
    case 'run': return s.workflowId ? null : 'Choose a saved workflow.'
    case 'later':
      if (s.trigger.kind === 'delay') return s.trigger.seconds < 1 ? 'Set how long.' : s.trigger.seconds > MAX_SECONDS ? 'At most 7 days.' : null
      return isTime(s.trigger.time) ? null : 'Pick a time.'
    case 'stop': return null
  }
}

function conditionProblem(c: Condition): string | null {
  switch (c.kind) {
    case 'app-running': return c.appId ? null : 'Choose an app.'
    case 'window': return c.text.trim() ? null : 'Type part of the window title.'
    case 'time': return isTime(c.from) && isTime(c.to) ? null : 'Pick both times.'
    case 'days': return c.days.length ? null : 'Pick at least one day.'
    default: return null
  }
}

/** The first thing stopping the whole workflow from being saved or run, or null. */
export function treeProblem(steps: Step[], names: Names): string | null {
  if (steps.length === 0) return 'Add a step first.'
  if (countSteps(steps) > LIMITS.steps) return `At most ${LIMITS.steps} steps.`
  if (depthOf(steps) > LIMITS.depth) return `Nested too deep (at most ${LIMITS.depth} levels).`
  const walk = (list: Step[]): string | null => {
    for (const s of list) {
      const own = stepProblem(s)
      if (own) return `“${describeStep(s, names)}”: ${own}`
      if ((s.kind === 'repeat' || s.kind === 'later') && s.steps.length === 0) return `“${describeStep(s, names)}” needs a step inside.`
      for (const b of branchesOf(s)) { const inner = walk(branchList(s, b)); if (inner) return inner }
    }
    return null
  }
  return walk(steps)
}

// ---- words ---------------------------------------------------------------------------------------------

const nameOf = (list: { id: string; name: string }[], id: string, fallback: string) => list.find((x) => x.id === id)?.name ?? fallback
const verbs: Record<ControlAction, string> = { invoke: 'Press', toggle: 'Toggle', 'set-value': 'Set', expand: 'Expand', collapse: 'Collapse', select: 'Select' }
export const dayNames = ['Sun', 'Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat']

export function describeAction(a: StepAction, names: Names): string {
  switch (a.kind) {
    case 'control': return `${verbs[a.action]} “${a.expect.name}” in ${nameOf(names.apps, a.appId, 'an app')}`
    case 'launch': return `Open ${nameOf(names.apps, a.appId, 'an app')}`
    case 'system': return systemActionLabels[a.name]
    default: return inputLabel(a)
  }
}

export const controlTests: { id: ControlTest; label: string }[] = [
  { id: 'exists', label: 'is on screen' }, { id: 'enabled', label: 'is enabled' }, { id: 'on', label: 'is switched on' },
  { id: 'off', label: 'is switched off' }, { id: 'value-is', label: 'says exactly' }, { id: 'value-has', label: 'contains' },
]

export function describeCondition(c: Condition, names: Names): string {
  const not = c.not === true
  switch (c.kind) {
    case 'app-running': return `${nameOf(names.apps, c.appId, 'the app')} is ${not ? 'not ' : ''}running`
    case 'control': {
      const test = controlTests.find((t) => t.id === c.test)?.label ?? c.test
      const text = c.test === 'value-is' || c.test === 'value-has' ? ` “${c.text ?? ''}”` : ''
      return `${not ? 'not: ' : ''}“${c.expect.name}” in ${nameOf(names.apps, c.appId, 'the app')} ${test}${text}`
    }
    case 'locked': return `the laptop is ${not ? 'unlocked' : 'locked'}`
    case 'window': return `the front window ${not ? 'doesn’t mention' : 'mentions'} “${c.text}”`
    case 'time': return `it’s ${not ? 'not ' : ''}between ${c.from} and ${c.to}`
    case 'days': {
      const words = describeDays(c.days)
      const what = words === 'Weekdays' ? 'a weekday' : words === 'Weekends' ? 'the weekend' : words === 'Every day' ? 'any day' : words
      return `it’s ${not ? 'not ' : ''}${what}`
    }
    case 'last-ok': return not ? 'the last step failed' : 'the last step worked'
  }
}

export function describeLater(t: LaterTrigger): string {
  return t.kind === 'delay' ? `In ${duration(t.seconds)}, on its own` : `At ${t.time}, on its own`
}

/** One line for a step in the list. */
export function describeStep(s: Step, names: Names): string {
  switch (s.kind) {
    case 'do': return describeAction(s.action, names) + (s.optional ? ' (may fail)' : '')
    case 'wait': return `Wait ${duration(s.seconds)}`
    case 'wait-until': return `Wait until ${describeCondition(s.when, names)} (up to ${duration(s.seconds)})`
    case 'if': return `If ${describeCondition(s.when, names)}`
    case 'repeat': return `Repeat ${s.times} ${s.times === 1 ? 'time' : 'times'}${s.when ? `, while ${describeCondition(s.when, names)}` : ''}`
    case 'run': return `Run “${nameOf(names.workflows, s.workflowId, 'a deleted workflow')}”`
    case 'later': return describeLater(s.trigger)
    case 'stop': return 'Stop here'
  }
}

export const branchLabel = (s: Step, b: Branch) =>
  s.kind === 'if' ? (b === 'then' ? 'Then' : 'Otherwise') : s.kind === 'repeat' ? 'Each time' : 'Later'

/** Starting point for each kind in the "Add step" sheet. */
export const stepKinds: { kind: Step['kind']; label: string; hint: string }[] = [
  { kind: 'do', label: 'Do something', hint: 'An app button, open an app, system, keyboard & mouse' },
  { kind: 'wait', label: 'Wait', hint: 'Pause for a while' },
  { kind: 'wait-until', label: 'Wait until…', hint: 'Until something is true, with a time limit' },
  { kind: 'if', label: 'If… otherwise…', hint: 'Do different things depending on a condition' },
  { kind: 'repeat', label: 'Repeat', hint: 'A number of times, or while something is true' },
  { kind: 'run', label: 'Run a saved workflow', hint: 'Use one from your library' },
  { kind: 'later', label: 'Schedule for later', hint: 'Starts on its own later; this one carries on' },
  { kind: 'stop', label: 'Stop', hint: 'End the workflow here' },
]

export const conditionKinds: { kind: Condition['kind']; label: string }[] = [
  { kind: 'app-running', label: 'An app is running' },
  { kind: 'control', label: 'A control in an app…' },
  { kind: 'locked', label: 'The laptop is locked' },
  { kind: 'window', label: 'The front window’s title' },
  { kind: 'time', label: 'The time of day' },
  { kind: 'days', label: 'The day of the week' },
  { kind: 'last-ok', label: 'The last step worked' },
]

// ---- durations -------------------------------------------------------------------------------------------

/** "1h30m", "90s", "5 min", "2 hours 5m", or plain seconds. Null when it isn't a duration. */
export function parseDuration(v: unknown): number | null {
  if (typeof v === 'number') return Number.isInteger(v) && v >= 0 ? v : null
  if (typeof v !== 'string') return null
  const t = v.trim().toLowerCase().replace(/\s+/g, '')
  if (/^\d+$/.test(t)) return Number(t)
  const m = /^(?:(\d+)(?:d|days?))?(?:(\d+)(?:h|hrs?|hours?))?(?:(\d+)(?:m|mins?|minutes?))?(?:(\d+)(?:s|secs?|seconds?))?$/.exec(t)
  if (!m || t === '') return null
  return Number(m[1] ?? 0) * 86400 + Number(m[2] ?? 0) * 3600 + Number(m[3] ?? 0) * 60 + Number(m[4] ?? 0)
}

/** Short form for JSON: 5400 → "1h30m". */
export function formatDuration(seconds: number): string {
  const d = Math.floor(seconds / 86400), h = Math.floor((seconds % 86400) / 3600), m = Math.floor((seconds % 3600) / 60), s = seconds % 60
  return [d && `${d}d`, h && `${h}h`, m && `${m}m`, s && `${s}s`].filter(Boolean).join('') || '0s'
}

// ---- the JSON editor's parser ------------------------------------------------------------------------------

export class ParseError extends Error {
  readonly line: number
  readonly column: number
  constructor(message: string, line: number, column: number) {
    super(message)
    this.line = line
    this.column = column
  }
}

/**
 * Reads JSON the way people type it on a phone: “smart quotes” count as quotes, keys may be unquoted, 'single'
 * quotes work, // and /* *\/ comments and trailing commas are fine. Errors say the line and column.
 */
export function parseLooseJson(text: string): unknown {
  const src = text.replace(/[“”„‟″]/g, '"').replace(/[‘’‚‛′]/g, "'").replace(/ /g, ' ')
  let i = 0

  const where = (at: number) => {
    const before = src.slice(0, at).split('\n')
    return { line: before.length, column: before[before.length - 1]!.length + 1 }
  }
  const fail = (message: string, at = i): never => {
    const { line, column } = where(at)
    throw new ParseError(message, line, column)
  }
  const show = (c: string | undefined) => (c === undefined ? 'the end' : c === '\n' ? 'a new line' : `“${c}”`)

  function space() {
    for (;;) {
      while (i < src.length && /\s/.test(src[i]!)) i++
      if (src.startsWith('//', i)) { while (i < src.length && src[i] !== '\n') i++; continue }
      if (src.startsWith('/*', i)) {
        const end = src.indexOf('*/', i + 2)
        if (end < 0) fail('This comment never ends (missing */).')
        i = end + 2
        continue
      }
      return
    }
  }

  function string(): string {
    const quote = src[i]!
    const start = i++
    let out = ''
    while (i < src.length && src[i] !== quote) {
      const c = src[i++]!
      if (c === '\n') fail('A text in quotes runs past the end of the line — a closing quote is missing.', start)
      if (c !== '\\') { out += c; continue }
      const e = src[i++]
      const simple: Record<string, string> = { n: '\n', t: '\t', r: '\r', b: '\b', f: '\f', '"': '"', "'": "'", '\\': '\\', '/': '/' }
      if (e !== undefined && e in simple) out += simple[e]
      else if (e === 'u' && /^[0-9a-fA-F]{4}$/.test(src.slice(i, i + 4))) { out += String.fromCharCode(parseInt(src.slice(i, i + 4), 16)); i += 4 }
      else fail(`Unknown escape \\${e ?? ''}.`, i - 2)
    }
    if (i >= src.length) fail('A closing quote is missing.', start)
    i++
    return out
  }

  function value(): unknown {
    space()
    const c = src[i]
    if (c === '{') return object()
    if (c === '[') return array()
    if (c === '"' || c === "'") return string()
    const num = /^-?\d+(\.\d+)?([eE][+-]?\d+)?/.exec(src.slice(i))
    if (num) { i += num[0].length; return Number(num[0]) }
    for (const [word, v] of [['true', true], ['false', false], ['null', null]] as const) {
      if (src.startsWith(word, i) && !/[\w-]/.test(src[i + word.length] ?? '')) { i += word.length; return v }
    }
    const bare = /^[A-Za-z_][\w-]*/.exec(src.slice(i))
    if (bare) fail(`“${bare[0]}” needs quotes around it.`)
    return fail(`Expected a value here, found ${show(c)}.`)
  }

  function object(): Record<string, unknown> {
    i++
    const out: Record<string, unknown> = {}
    for (;;) {
      space()
      if (src[i] === '}') { i++; return out }
      let key: string
      const at = i
      if (src[i] === '"' || src[i] === "'") key = string()
      else {
        const bare = /^[A-Za-z_][\w-]*/.exec(src.slice(i))
        if (!bare) return fail(`Expected a name in quotes or “}”, found ${show(src[i])}.`)
        key = bare[0]
        i += key.length
      }
      if (key in out) fail(`“${key}” is written twice.`, at)
      space()
      if (src[i] !== ':') fail(`Expected “:” after “${key}”, found ${show(src[i])}.`)
      i++
      out[key] = value()
      space()
      if (src[i] === ',') { i++; continue }
      if (src[i] === '}') { i++; return out }
      fail(`Expected “,” or “}”, found ${show(src[i])}.`)
    }
  }

  function array(): unknown[] {
    i++
    const out: unknown[] = []
    for (;;) {
      space()
      if (src[i] === ']') { i++; return out }
      out.push(value())
      space()
      if (src[i] === ',') { i++; continue }
      if (src[i] === ']') { i++; return out }
      fail(`Expected “,” or “]”, found ${show(src[i])}.`)
    }
  }

  const result = value()
  space()
  if (i < src.length) fail(`Unexpected ${show(src[i])} after the end.`)
  return result
}

/** A whole workflow as written in the JSON editor. `schedule` is optional: when it's there, Schedule uses it. */
export interface WorkflowDoc { name: string; steps: Step[]; schedule?: ScheduleSpec }

class Invalid extends Error {}

/**
 * Checks parsed JSON against what the laptop accepts and turns it into steps. Apps and saved workflows can be named
 * (`"app": "Notepad"`) instead of using their ids; durations can be "5m". Errors say exactly where (`steps[2].when`).
 */
export function readWorkflowDoc(value: unknown, names: Names): WorkflowDoc {
  const bad = (path: string, message: string): never => { throw new Invalid(`${path}: ${message}`) }
  const isObj = (v: unknown): v is Record<string, unknown> => typeof v === 'object' && v !== null && !Array.isArray(v)
  let count = 0

  function fields(v: unknown, path: string, allowed: string[]): Record<string, unknown> {
    if (!isObj(v)) return bad(path, 'should be an object { … }.')
    const clean = Object.fromEntries(Object.entries(v).filter(([, x]) => x !== null))
    for (const k of Object.keys(clean)) if (!allowed.includes(k)) bad(path, `unknown field “${k}”${allowed.length ? ` (can be: ${allowed.join(', ')})` : ''}.`)
    return clean
  }
  const str = (v: unknown, path: string, max = MAX_TEXT, min = 1): string =>
    typeof v === 'string' && v.length >= min && v.length <= max ? v : bad(path, min > 0 ? 'should be some text in quotes.' : 'should be text in quotes.')
  const int = (v: unknown, path: string, min: number, max: number): number =>
    typeof v === 'number' && Number.isInteger(v) && v >= min && v <= max ? v : bad(path, `should be a whole number from ${min} to ${max}.`)
  const seconds = (v: unknown, path: string, min: number, max: number): number => {
    const s = parseDuration(v)
    if (s === null) return bad(path, 'should be seconds, or a duration like "5m" or "1h30m".')
    if (s < min || s > max) return bad(path, `should be between ${duration(min)} and ${duration(max)}.`)
    return s
  }
  const time = (v: unknown, path: string): string =>
    typeof v === 'string' && /^([01]\d|2[0-3]):[0-5]\d(:[0-5]\d)?$/.test(v) ? v : bad(path, 'should be a time like "18:30" or "07:05:30".')
  const pick = <T extends string>(v: unknown, path: string, options: readonly T[]): T =>
    typeof v === 'string' && (options as readonly string[]).includes(v) ? (v as T) : bad(path, `should be one of: ${options.join(', ')}.`)

  function lookup(o: Record<string, unknown>, path: string, idKey: string, nameKey: string, list: { id: string; name: string }[], what: string): string {
    if (o[idKey] !== undefined && o[nameKey] !== undefined) bad(path, `use “${idKey}” or “${nameKey}”, not both.`)
    if (o[idKey] !== undefined) {
      const id = str(o[idKey], `${path}.${idKey}`)
      return list.some((x) => x.id === id) ? id : bad(`${path}.${idKey}`, `no ${what} has this id.`)
    }
    const name = str(o[nameKey], `${path}.${nameKey}`).toLowerCase()
    const found = list.filter((x) => x.name.toLowerCase() === name)
    if (found.length === 1) return found[0]!.id
    return bad(`${path}.${nameKey}`, found.length ? `more than one ${what} has this name — use “${idKey}”.` : `no allowed ${what} is called “${o[nameKey]}”.`)
  }

  function expect(v: unknown, path: string) {
    const o = fields(v, path, ['type', 'name', 'ancestorPath'])
    return { type: str(o.type, `${path}.type`, 200), name: str(o.name, `${path}.name`, 500, 0), ancestorPath: o.ancestorPath === undefined ? '' : str(o.ancestorPath, `${path}.ancestorPath`, 2000, 0) }
  }

  function action(v: unknown, path: string): StepAction {
    if (!isObj(v)) return bad(path, 'should be an object like {"kind": "system", "name": "lock"}.')
    const kind = pick(v.kind, `${path}.kind`, ['control', 'launch', 'system', 'type', 'key', 'click', 'scroll'] as const)
    switch (kind) {
      case 'control': {
        const o = fields(v, path, ['kind', 'appId', 'app', 'expect', 'action', 'value'])
        const act = pick(o.action, `${path}.action`, ['invoke', 'toggle', 'set-value', 'expand', 'collapse', 'select'] as const)
        return {
          kind, appId: lookup(o, path, 'appId', 'app', names.apps, 'app'), expect: expect(o.expect, `${path}.expect`), action: act,
          value: act === 'set-value' ? str(o.value ?? '', `${path}.value`, MAX_TEXT, 0) : null,
        }
      }
      case 'launch': {
        const o = fields(v, path, ['kind', 'appId', 'app'])
        return { kind, appId: lookup(o, path, 'appId', 'app', names.apps, 'app') }
      }
      case 'system': {
        const o = fields(v, path, ['kind', 'name'])
        return { kind, name: pick(o.name, `${path}.name`, Object.keys(systemActionLabels) as SystemActionName[]) }
      }
      case 'type': {
        const o = fields(v, path, ['kind', 'value'])
        return { kind, value: str(o.value, `${path}.value`) }
      }
      case 'key': {
        const o = fields(v, path, ['kind', 'name', 'mods'])
        const mods = o.mods === undefined ? [] : Array.isArray(o.mods) ? o.mods.map((m, i) => pick(m, `${path}.mods[${i}]`, ['ctrl', 'alt', 'shift', 'win'] as const)) : bad(`${path}.mods`, 'should be a list like ["ctrl", "shift"].')
        return { kind, name: str(o.name, `${path}.name`, 20), mods }
      }
      case 'click': {
        const o = fields(v, path, ['kind', 'name', 'action'])
        return { kind, name: o.name === undefined ? 'left' : pick(o.name, `${path}.name`, ['left', 'right', 'middle'] as const), action: o.action === undefined ? 'click' : pick(o.action, `${path}.action`, ['click', 'double'] as const) }
      }
      case 'scroll': {
        const o = fields(v, path, ['kind', 'action', 'amount'])
        return { kind, action: pick(o.action, `${path}.action`, ['up', 'down'] as const), amount: int(o.amount ?? 3, `${path}.amount`, 1, MAX_SCROLL_NOTCHES) }
      }
    }
  }

  function condition(v: unknown, path: string): Condition {
    if (!isObj(v)) return bad(path, 'should be a condition like {"kind": "locked"}.')
    const kind = pick(v.kind, `${path}.kind`, conditionKinds.map((k) => k.kind))
    const not = (o: Record<string, unknown>) => (o.not === undefined ? {} : typeof o.not === 'boolean' ? (o.not ? { not: true } : {}) : bad(`${path}.not`, 'should be true or false.'))
    switch (kind) {
      case 'app-running': { const o = fields(v, path, ['kind', 'not', 'appId', 'app']); return { kind, appId: lookup(o, path, 'appId', 'app', names.apps, 'app'), ...not(o) } }
      case 'control': {
        const o = fields(v, path, ['kind', 'not', 'appId', 'app', 'expect', 'test', 'text'])
        const test = pick(o.test ?? 'exists', `${path}.test`, controlTests.map((t) => t.id))
        const needsText = test === 'value-is' || test === 'value-has'
        return { kind, appId: lookup(o, path, 'appId', 'app', names.apps, 'app'), expect: expect(o.expect, `${path}.expect`), test, ...(needsText ? { text: str(o.text ?? '', `${path}.text`, LIMITS.text, 0) } : {}), ...not(o) }
      }
      case 'window': { const o = fields(v, path, ['kind', 'not', 'text']); return { kind, text: str(o.text, `${path}.text`, LIMITS.text), ...not(o) } }
      case 'time': { const o = fields(v, path, ['kind', 'not', 'from', 'to']); return { kind, from: time(o.from, `${path}.from`), to: time(o.to, `${path}.to`), ...not(o) } }
      case 'days': {
        const o = fields(v, path, ['kind', 'not', 'days'])
        const days = dayList(o.days, `${path}.days`)
        return { kind, days, ...not(o) }
      }
      default: { const o = fields(v, path, ['kind', 'not']); return { kind, ...not(o) } }
    }
  }

  function steps(v: unknown, path: string, depth: number, allowEmpty: boolean): Step[] {
    if (v === undefined && allowEmpty) return []
    if (!Array.isArray(v)) return bad(path, 'should be a list of steps [ … ].')
    if (v.length === 0 && !allowEmpty) bad(path, 'needs at least one step.')
    if (depth > LIMITS.depth) bad(path, `is nested too deep (at most ${LIMITS.depth} levels).`)
    return v.map((s, i) => step(s, `${path}[${i}]`, depth))
  }

  function step(v: unknown, path: string, depth: number): Step {
    if (++count > LIMITS.steps) bad(path, `too many steps (at most ${LIMITS.steps}).`)
    if (!isObj(v)) return bad(path, 'should be a step like {"kind": "wait", "seconds": 5}.')
    const kind = pick(v.kind, `${path}.kind`, stepKinds.map((k) => k.kind))
    const optional = (o: Record<string, unknown>) => (o.optional === true ? { optional: true } : o.optional === undefined || o.optional === false ? {} : bad(`${path}.optional`, 'should be true or false.'))
    switch (kind) {
      case 'do': { const o = fields(v, path, ['kind', 'action', 'optional']); return { kind, action: action(o.action, `${path}.action`), ...optional(o) } }
      case 'wait': { const o = fields(v, path, ['kind', 'seconds']); return { kind, seconds: seconds(o.seconds, `${path}.seconds`, 1, LIMITS.waitSeconds) } }
      case 'wait-until': {
        const o = fields(v, path, ['kind', 'when', 'seconds', 'optional'])
        return { kind, when: condition(o.when, `${path}.when`), seconds: seconds(o.seconds ?? '5m', `${path}.seconds`, 1, LIMITS.waitSeconds), ...optional(o) }
      }
      case 'if': {
        const o = fields(v, path, ['kind', 'when', 'then', 'else'])
        return { kind, when: condition(o.when, `${path}.when`), then: steps(o.then, `${path}.then`, depth + 1, true), else: steps(o.else, `${path}.else`, depth + 1, true) }
      }
      case 'repeat': {
        const o = fields(v, path, ['kind', 'times', 'when', 'steps'])
        return { kind, times: int(o.times, `${path}.times`, 1, LIMITS.times), ...(o.when === undefined ? {} : { when: condition(o.when, `${path}.when`) }), steps: steps(o.steps, `${path}.steps`, depth + 1, false) }
      }
      case 'run': { const o = fields(v, path, ['kind', 'workflowId', 'workflow']); return { kind, workflowId: lookup(o, path, 'workflowId', 'workflow', names.workflows, 'saved workflow') } }
      case 'later': {
        const o = fields(v, path, ['kind', 'trigger', 'after', 'at', 'steps'])
        let trigger: LaterTrigger
        if (o.after !== undefined) trigger = { kind: 'delay', seconds: seconds(o.after, `${path}.after`, 1, MAX_SECONDS) }
        else if (o.at !== undefined) trigger = { kind: 'at', time: time(o.at, `${path}.at`), daily: false }
        else {
          const t = fields(o.trigger, `${path}.trigger`, ['kind', 'seconds', 'time', 'daily'])
          const k = pick(t.kind, `${path}.trigger.kind`, ['delay', 'at'] as const)
          if (t.daily === true) bad(`${path}.trigger.daily`, 'a later step runs once; use a schedule to repeat.')
          trigger = k === 'delay' ? { kind: k, seconds: seconds(t.seconds, `${path}.trigger.seconds`, 1, MAX_SECONDS) } : { kind: k, time: time(t.time, `${path}.trigger.time`), daily: false }
        }
        return { kind, trigger, steps: steps(o.steps, `${path}.steps`, depth + 1, false) }
      }
      case 'stop': fields(v, path, ['kind']); return { kind }
    }
  }

  /** Days as a list of names or numbers, or "weekdays" / "weekends" / "every day". */
  function dayList(v: unknown, path: string): number[] {
    if (typeof v === 'string') {
      const word = v.trim().toLowerCase().replace(/[\s_-]+/g, ' ')
      if (word === 'weekdays') return [1, 2, 3, 4, 5]
      if (word === 'weekends' || word === 'weekend') return [0, 6]
      if (word === 'every day' || word === 'everyday' || word === 'daily') return [0, 1, 2, 3, 4, 5, 6]
    }
    if (!Array.isArray(v) || v.length === 0) return bad(path, 'should be "weekdays", "weekends", "every day", or a list like ["mon", "fri"] or [1, 5].')
    const days = v.map((d, i) => {
      const n = typeof d === 'string' ? dayNames.findIndex((x) => x.toLowerCase() === d.trim().slice(0, 3).toLowerCase()) : d
      return int(n, `${path}[${i}]`, 0, 6)
    })
    if (new Set(days).size !== days.length) bad(path, 'has the same day twice.')
    return days
  }

  function schedule(v: unknown, path: string): ScheduleSpec {
    const o = fields(v, path, ['kind', 'seconds', 'time', 'daily', 'days', 'wake', 'retry', 'schedule', 'scheduleId', 'onlyIfOk'])
    const kind = pick(o.kind, `${path}.kind`, ['delay', 'at', 'every', 'after', 'before'] as const)
    const flag = (k: 'wake' | 'retry' | 'onlyIfOk') => (o[k] === undefined ? {} : typeof o[k] === 'boolean' ? (o[k] ? { [k]: true } : {}) : bad(`${path}.${k}`, 'should be true or false.'))
    const flags = { ...flag('wake'), ...flag('retry') }
    if (kind === 'after' || kind === 'before') {
      for (const k of ['time', 'daily', 'days'] as const) if (o[k] !== undefined) bad(`${path}.${k}`, `“${kind}” follows another schedule, so it has no ${k}.`)
      const scheduleId = lookup(o, path, 'scheduleId', 'schedule', names.schedules ?? [], 'schedule')
      if (kind === 'after') {
        const after = o.seconds === undefined ? 0 : seconds(o.seconds, `${path}.seconds`, 0, MAX_SECONDS)
        return { kind, scheduleId, ...(after ? { seconds: after } : {}), ...flag('onlyIfOk'), ...flags }
      }
      if (o.onlyIfOk !== undefined) bad(`${path}.onlyIfOk`, 'only “after” can wait for the other run to work.')
      return { kind, scheduleId, seconds: seconds(o.seconds, `${path}.seconds`, MIN_EVERY_SECONDS, MAX_SECONDS), ...flags }
    }
    for (const k of ['schedule', 'scheduleId', 'onlyIfOk'] as const) if (o[k] !== undefined) bad(`${path}.${k}`, 'only “after” and “before” follow another schedule.')
    if (kind === 'delay' && o.days !== undefined) bad(`${path}.days`, 'a delay runs once; use "at" or "every" to pick days.')
    const all = o.days === undefined ? null : dayList(o.days, `${path}.days`).sort((a, b) => a - b)
    const days = all && all.length < 7 ? { days: all } : {}
    if (kind === 'at') return { kind, time: time(o.time, `${path}.time`), daily: o.daily === true || all?.length === 7, ...days, ...flags }
    return { kind, seconds: seconds(o.seconds, `${path}.seconds`, kind === 'every' ? MIN_EVERY_SECONDS : 1, MAX_SECONDS), ...(kind === 'every' ? days : {}), ...flags }
  }

  try {
    // A bare list of steps is fine too.
    const doc = Array.isArray(value) ? { steps: value } : fields(value, 'workflow', ['name', 'steps', 'schedule'])
    const name = doc.name === undefined ? '' : str(doc.name, 'name', LIMITS.label, 0).trim()
    return { name, steps: steps(doc.steps, 'steps', 1, false), ...(doc.schedule === undefined ? {} : { schedule: schedule(doc.schedule, 'schedule') }) }
  } catch (e) {
    if (e instanceof Invalid) throw new ParseError(e.message, 0, 0)
    throw e
  }
}

/** Parse and check in one go: the doc, or a message for the person typing. */
export function checkJson(text: string, names: Names): { ok: true; doc: WorkflowDoc } | { ok: false; error: string; line?: number } {
  try {
    const doc = readWorkflowDoc(parseLooseJson(text), names)
    return { ok: true, doc }
  } catch (e) {
    if (e instanceof ParseError) return e.line ? { ok: false, error: `Line ${e.line}, column ${e.column}: ${e.message}`, line: e.line } : { ok: false, error: e.message }
    throw e
  }
}

/** The JSON shown in the editor: apps and workflows by name where that's unambiguous, durations as "5m". */
export function toJson(doc: WorkflowDoc, names: Names): string {
  const unique = (list: { id: string; name: string }[], id: string) => {
    const name = list.find((x) => x.id === id)?.name
    return name !== undefined && list.filter((x) => x.name.toLowerCase() === name.toLowerCase()).length === 1 ? name : undefined
  }
  const app = (id: string) => (unique(names.apps, id) !== undefined ? { app: unique(names.apps, id) } : { appId: id })
  const cond = (c: Condition): Record<string, unknown> => {
    const { kind, not, ...rest } = c as Condition & Record<string, unknown>
    const out: Record<string, unknown> = { kind }
    if ('appId' in rest) { Object.assign(out, app(rest.appId as string)); delete rest.appId }
    Object.assign(out, rest)
    if (not) out.not = true
    return out
  }
  const act = (a: StepAction): Record<string, unknown> => {
    if (a.kind === 'control') return { kind: a.kind, ...app(a.appId), expect: a.expect, action: a.action, ...(a.action === 'set-value' ? { value: a.value ?? '' } : {}) }
    if (a.kind === 'launch') return { kind: a.kind, ...app(a.appId) }
    if (a.kind === 'key' && (!a.mods || a.mods.length === 0)) return { kind: a.kind, name: a.name }
    return { ...a }
  }
  const step = (s: Step): Record<string, unknown> => {
    switch (s.kind) {
      case 'do': return { kind: s.kind, action: act(s.action), ...(s.optional ? { optional: true } : {}) }
      case 'wait': return { kind: s.kind, seconds: formatDuration(s.seconds) }
      case 'wait-until': return { kind: s.kind, when: cond(s.when), seconds: formatDuration(s.seconds), ...(s.optional ? { optional: true } : {}) }
      case 'if': return { kind: s.kind, when: cond(s.when), then: s.then.map(step), ...(s.else.length ? { else: s.else.map(step) } : {}) }
      case 'repeat': return { kind: s.kind, times: s.times, ...(s.when ? { when: cond(s.when) } : {}), steps: s.steps.map(step) }
      case 'run': return unique(names.workflows, s.workflowId) !== undefined ? { kind: s.kind, workflow: unique(names.workflows, s.workflowId) } : { kind: s.kind, workflowId: s.workflowId }
      case 'later': return { kind: s.kind, ...(s.trigger.kind === 'delay' ? { after: formatDuration(s.trigger.seconds) } : { at: s.trigger.time }), steps: s.steps.map(step) }
      case 'stop': return { kind: s.kind }
    }
  }
  // Days read as people write them: "weekdays", "weekends", or day names.
  const dayWords = (days: number[] | null | undefined) => {
    if (!days?.length || days.length === 7) return undefined
    const words = describeDays(days)
    return words === 'Weekdays' ? 'weekdays' : words === 'Weekends' ? 'weekends' : [...days].sort((a, b) => ((a + 6) % 7) - ((b + 6) % 7)).map((d) => dayNames[d]!.toLowerCase())
  }
  const s = doc.schedule
  const other = (id: string) => (unique(names.schedules ?? [], id) !== undefined ? { schedule: unique(names.schedules ?? [], id) } : { scheduleId: id })
  const schedule = s && (s.kind === 'at'
    ? { ...s, days: dayWords(s.days) }
    : s.kind === 'every' ? { ...s, seconds: formatDuration(s.seconds), days: dayWords(s.days) }
      : s.kind === 'after' || s.kind === 'before'
        ? (({ kind, scheduleId, seconds: secs, ...rest }) => ({ kind, ...other(scheduleId), ...(secs ? { seconds: formatDuration(secs) } : {}), ...rest }))(s)
        : { ...s, seconds: formatDuration(s.seconds) })
  return JSON.stringify({ name: doc.name, steps: doc.steps.map(step), ...(schedule ? { schedule } : {}) }, null, 2)
}

/** A starting example for the JSON editor's help. */
export const JSON_EXAMPLE = `{
  "name": "Wind down",
  "steps": [
    { "kind": "if", "when": { "kind": "days", "days": ["sat", "sun"], "not": true },
      "then": [
        { "kind": "do", "action": { "kind": "key", "name": "s", "mods": ["ctrl"] } },
        { "kind": "wait", "seconds": "10s" }
      ] },
    { "kind": "repeat", "times": 3,
      "steps": [ { "kind": "do", "action": { "kind": "key", "name": "VolumeDown" } } ] },
    { "kind": "later", "after": "30m",
      "steps": [ { "kind": "do", "action": { "kind": "system", "name": "sleep" } } ] }
  ],
  "schedule": { "kind": "at", "time": "22:30", "daily": true }
}`
