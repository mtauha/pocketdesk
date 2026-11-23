import { describe, expect, it } from 'vitest'
import type { Step } from '../lib/api/workflows'
import {
  checkJson, countSteps, describeStep, formatDuration, getList, insertStep, JSON_EXAMPLE, moveStep, parseDuration, parseLooseJson, ParseError,
  readWorkflowDoc, removeStep, stripNulls, toJson, treeProblem, usesOf, type Names,
} from './workflow-logic'

const names: Names = {
  apps: [{ id: 'np', name: 'Notepad' }, { id: 'wf', name: 'Workfolio' }, { id: 'x1', name: 'Twin' }, { id: 'x2', name: 'Twin' }],
  workflows: [{ id: 'w1', name: 'Morning' }],
}

describe('parseLooseJson', () => {
  it('reads what a phone keyboard produces', () => {
    expect(parseLooseJson('{ “kind”: “wait”, seconds: 5, }')).toEqual({ kind: 'wait', seconds: 5 })
    expect(parseLooseJson("[ // first\n {'a': 'b'} /* done */ ]")).toEqual([{ a: 'b' }])
    expect(parseLooseJson('{"t": "line\\nbreak \\u00e9"}')).toEqual({ t: 'line\nbreak é' })
  })

  it('says the line and column of a mistake', () => {
    const at = (text: string) => {
      try { parseLooseJson(text); return null } catch (e) { return e instanceof ParseError ? [e.line, e.column, e.message] : null }
    }
    expect(at('{\n  "a": 1\n  "b": 2\n}')).toEqual([3, 3, 'Expected “,” or “}”, found “"”.'])
    expect(at('{"kind": wait}')).toEqual([1, 10, '“wait” needs quotes around it.'])
    expect(at('{"a": "open\n}')?.slice(0, 2)).toEqual([1, 7])
    expect(at('{"a": 1, "a": 2}')![2]).toMatch(/written twice/)
    expect(at('[1] x')![2]).toMatch(/after the end/)
  })
})

describe('durations', () => {
  it('accepts seconds and short forms', () => {
    expect(parseDuration(90)).toBe(90)
    expect(parseDuration('5m')).toBe(300)
    expect(parseDuration('1h 30m 5s')).toBe(5405)
    expect(parseDuration('2 min')).toBe(120)
    expect(parseDuration('2 hours 1 minute')).toBe(7260)
    expect(parseDuration('soon')).toBeNull()
    expect(formatDuration(5405)).toBe('1h30m5s')
  })
})

describe('readWorkflowDoc', () => {
  it('turns names into ids and fills defaults', () => {
    const doc = readWorkflowDoc({
      name: ' Clock out ',
      steps: [
        { kind: 'wait-until', when: { kind: 'app-running', app: 'workfolio' } },
        { kind: 'do', action: { kind: 'launch', app: 'Notepad' } },
        { kind: 'run', workflow: 'Morning' },
        { kind: 'later', after: '10m', steps: [{ kind: 'do', action: { kind: 'click' } }] },
        { kind: 'if', when: { kind: 'days', days: ['sat', 0], not: true }, then: [{ kind: 'stop' }] },
      ],
      schedule: { kind: 'every', seconds: '1h' },
    }, names)
    expect(doc.name).toBe('Clock out')
    expect(doc.steps).toEqual([
      { kind: 'wait-until', when: { kind: 'app-running', appId: 'wf' }, seconds: 300 },
      { kind: 'do', action: { kind: 'launch', appId: 'np' } },
      { kind: 'run', workflowId: 'w1' },
      { kind: 'later', trigger: { kind: 'delay', seconds: 600 }, steps: [{ kind: 'do', action: { kind: 'click', name: 'left', action: 'click' } }] },
      { kind: 'if', when: { kind: 'days', days: [6, 0], not: true }, then: [{ kind: 'stop' }], else: [] },
    ])
    expect(doc.schedule).toEqual({ kind: 'every', seconds: 3600 })
  })

  it('points at exactly what is wrong', () => {
    const err = (v: unknown) => { try { readWorkflowDoc(v, names); return null } catch (e) { return (e as Error).message } }
    expect(err({ steps: [] })).toBe('steps: needs at least one step.')
    expect(err({ steps: [{ kind: 'wiat' }] })).toMatch(/^steps\[0\]\.kind: should be one of: do, wait/)
    expect(err({ steps: [{ kind: 'wait', secs: 5 }] })).toMatch(/^steps\[0\]: unknown field “secs”/)
    expect(err({ steps: [{ kind: 'if', when: { kind: 'locked' }, then: [{ kind: 'wait', seconds: '2 days' }] }] })).toBe('steps[0].then[0].seconds: should be between 1 s and 1 d.')
    expect(err({ steps: [{ kind: 'do', action: { kind: 'launch', app: 'Paint' } }] })).toBe('steps[0].action.app: no allowed app is called “Paint”.')
    expect(err({ steps: [{ kind: 'do', action: { kind: 'launch', app: 'Twin' } }] })).toMatch(/more than one app/)
    expect(err({ steps: [{ kind: 'repeat', times: 2, steps: [] }] })).toBe('steps[0].steps: needs at least one step.')
    expect(err({ steps: [{ kind: 'stop' }], schedule: { kind: 'every', seconds: 5 } })).toMatch(/^schedule\.seconds/)
    expect(err({ steps: [{ kind: 'later', trigger: { kind: 'at', time: '09:00', daily: true }, steps: [{ kind: 'stop' }] }] })).toMatch(/runs once/)
  })

  it('reads days on a schedule and writes them back the way people write them', () => {
    const wk = readWorkflowDoc({ steps: [{ kind: 'stop' }], schedule: { kind: 'at', time: '18:00', days: 'weekdays' } }, names)
    expect(wk.schedule).toEqual({ kind: 'at', time: '18:00', daily: false, days: [1, 2, 3, 4, 5] })
    expect(toJson(wk, names)).toContain('"days": "weekdays"')
    const some = readWorkflowDoc({ steps: [{ kind: 'stop' }], schedule: { kind: 'every', seconds: '10m', days: ['wed', 'Monday', 'tue'] } }, names)
    expect(some.schedule).toEqual({ kind: 'every', seconds: 600, days: [1, 2, 3] })
    expect(toJson(some, names)).toContain('"mon",')
    expect(readWorkflowDoc({ steps: [{ kind: 'stop' }], schedule: { kind: 'at', time: '07:00', days: 'every day' } }, names).schedule)
      .toEqual({ kind: 'at', time: '07:00', daily: true })
    expect(() => readWorkflowDoc({ steps: [{ kind: 'stop' }], schedule: { kind: 'delay', seconds: 60, days: 'weekends' } }, names)).toThrow(/runs once/)
    expect(() => readWorkflowDoc({ steps: [{ kind: 'stop' }], schedule: { kind: 'at', time: '07:00', days: ['mon', 'funday'] } }, names)).toThrow(/days\[1\]/)
  })

  it('conditions on days read naturally', () => {
    const doc = readWorkflowDoc({ steps: [{ kind: 'if', when: { kind: 'days', days: 'weekends' }, then: [{ kind: 'stop' }] }] }, names)
    expect(describeStep(doc.steps[0]!, names)).toBe('If it’s the weekend')
    expect(describeStep({ kind: 'if', when: { kind: 'days', days: [1, 2, 3], not: true }, then: [], else: [] }, names)).toBe('If it’s not Mon–Wed')
  })

  it('reads wake and retry on the schedule', () => {
    const doc = readWorkflowDoc({ steps: [{ kind: 'stop' }], schedule: { kind: 'at', time: '07:00', daily: true, wake: true, retry: true } }, names)
    expect(doc.schedule).toEqual({ kind: 'at', time: '07:00', daily: true, wake: true, retry: true })
    expect(() => readWorkflowDoc({ steps: [{ kind: 'stop' }], schedule: { kind: 'delay', seconds: 5, wake: 'yes' } }, names)).toThrow(/schedule\.wake/)
    expect(toJson(doc, names)).toContain('"retry": true')
  })

  it('reads a schedule that runs before or after another, by its name', () => {
    const withSchedules: Names = { ...names, schedules: [{ id: 's1', name: 'Backup' }] }
    const after = readWorkflowDoc({ steps: [{ kind: 'stop' }], schedule: { kind: 'after', schedule: 'backup', onlyIfOk: true } }, withSchedules)
    expect(after.schedule).toEqual({ kind: 'after', scheduleId: 's1', onlyIfOk: true })
    expect(toJson(after, withSchedules)).toContain('"schedule": "Backup"')
    const before = readWorkflowDoc({ steps: [{ kind: 'stop' }], schedule: { kind: 'before', scheduleId: 's1', seconds: '10m' } }, withSchedules)
    expect(before.schedule).toEqual({ kind: 'before', scheduleId: 's1', seconds: 600 })
    expect(checkJson(toJson(before, withSchedules), withSchedules)).toEqual({ ok: true, doc: before })
    const err = (v: unknown) => { try { readWorkflowDoc({ steps: [{ kind: 'stop' }], schedule: v }, withSchedules); return null } catch (e) { return (e as Error).message } }
    expect(err({ kind: 'before', schedule: 'Backup' })).toMatch(/^schedule\.seconds/)
    expect(err({ kind: 'after', schedule: 'Nope' })).toMatch(/no allowed schedule is called/)
    expect(err({ kind: 'after', schedule: 'Backup', days: 'weekdays' })).toMatch(/has no days/)
    expect(err({ kind: 'every', seconds: 60, schedule: 'Backup' })).toMatch(/only “after” and “before”/)
  })

  it('accepts a bare list and the laptop’s nulls', () => {
    expect(readWorkflowDoc([{ kind: 'stop', seconds: null }], names).steps).toEqual([{ kind: 'stop' }])
  })

  it('the example is valid, and JSON round-trips', () => {
    const r = checkJson(JSON_EXAMPLE, names)
    expect(r.ok).toBe(true)
    if (!r.ok) return
    const again = checkJson(toJson(r.doc, names), names)
    expect(again).toEqual(r)
  })

  it('keeps ids when a name is ambiguous', () => {
    const json = toJson({ name: 'n', steps: [{ kind: 'do', action: { kind: 'launch', appId: 'x1' } }] }, names)
    expect(json).toContain('"appId": "x1"')
    expect(checkJson(json, names)).toMatchObject({ ok: true })
  })

  it('reports parse errors with their line', () => {
    expect(checkJson('{\n "steps": [\n  {"kind": "stop"}\n  {"kind": "stop"}\n ]\n}', names)).toEqual({
      ok: false, line: 4, error: 'Line 4, column 3: Expected “,” or “]”, found “{”.',
    })
  })
})

describe('the step tree', () => {
  const tree: Step[] = [
    { kind: 'if', when: { kind: 'locked' }, then: [{ kind: 'wait', seconds: 5 }], else: [] },
    { kind: 'repeat', times: 2, steps: [{ kind: 'run', workflowId: 'w1' }] },
  ]

  it('edits nested lists without touching the rest', () => {
    const elsePath = [{ index: 0, branch: 'else' as const }]
    const added = insertStep(tree, elsePath, 0, { kind: 'stop' })
    expect(getList(added, elsePath)).toEqual([{ kind: 'stop' }])
    expect(added[1]).toBe(tree[1])
    expect(removeStep(added, elsePath, 0)).toEqual(tree)
    expect(moveStep(tree, [], 0, 1).map((s) => s.kind)).toEqual(['repeat', 'if'])
    expect(moveStep(tree, [], 0, -1)).toEqual(tree)
    expect(countSteps(tree)).toBe(4)
    expect(usesOf(tree)).toEqual(['w1'])
  })

  it('says what stops it from running', () => {
    expect(treeProblem([], names)).toBe('Add a step first.')
    expect(treeProblem([{ kind: 'repeat', times: 2, steps: [] }], names)).toBe('“Repeat 2 times” needs a step inside.')
    expect(treeProblem([{ kind: 'run', workflowId: '' }], names)).toMatch(/Choose a saved workflow/)
    expect(treeProblem(tree, names)).toBeNull()
  })

  it('describes steps in words', () => {
    expect(describeStep(tree[0]!, names)).toBe('If the laptop is locked')
    expect(describeStep({ kind: 'wait-until', when: { kind: 'app-running', appId: 'np', not: true }, seconds: 90 }, names)).toBe('Wait until Notepad is not running (up to 1 min 30 s)')
    expect(describeStep({ kind: 'do', action: { kind: 'type', value: 'secret' }, optional: true }, names)).toBe('Type 6 characters (may fail)')
  })

  it('strips the laptop’s nulls', () => {
    expect(stripNulls({ kind: 'wait', seconds: 5, when: null, steps: null })).toEqual({ kind: 'wait', seconds: 5 })
  })
})
