import { useState, type ReactNode } from 'react'
import type { PhoneApp } from '../lib/api/phone'
import { isInputAction, systemActionCapability, systemActionLabels, type SystemActionName } from '../lib/api/schedules'
import { useSnapshot, type Control } from '../lib/api/windows'
import type { Condition, ControlTest, Step, StepAction, Workflow } from '../lib/api/workflows'
import { Button } from '../ui/Button'
import { Sheet } from '../ui/Sheet'
import { Switch } from '../ui/Switch'
import { InputActionEditor } from './InputActionEditor'
import { inputDrafts, scheduleFor } from './schedule-logic'
import { conditionKinds, controlTests, dayNames, describeAction, stepKinds, stepProblem, type DraftStep, type Names } from './workflow-logic'

export interface StepContext {
  names: Names
  apps: PhoneApp[]
  workflows: Workflow[]
  selfId: string | null
  can: (capability: string) => boolean
}

type Draft = DraftStep
type View = { kind: 'main' } | { kind: 'action' } | { kind: 'control'; for: 'action' | 'condition' }

const field = 'min-h-11 w-full rounded-xl bg-surface px-3 text-[16px] text-ink'
const label = 'mb-3 block text-xs text-muted'

/** Picks the kind of a new step. */
export function AddStepSheet({ onPick, onCancel }: { onPick: (kind: Step['kind']) => void; onCancel: () => void }) {
  return (
    <Sheet labelledBy="add-step-title" onDismiss={onCancel}>
      <h2 id="add-step-title" className="mb-3 text-center text-lg font-semibold">Add a step</h2>
      <div className="max-h-[65dvh] overflow-y-auto rounded-2xl bg-surface">
        {stepKinds.map((k) => (
          <button key={k.kind} type="button" onClick={() => onPick(k.kind)} className="block w-full border-b border-muted/15 px-4 py-2.5 text-left last:border-b-0 active:bg-muted/20">
            <span className="block text-[17px]">{k.label}</span>
            <span className="block text-sm text-muted">{k.hint}</span>
          </button>
        ))}
      </div>
      <Button variant="secondary" className="mt-3 border-transparent" onClick={onCancel}>Cancel</Button>
    </Sheet>
  )
}

/** Edits one step. Moving and deleting are offered only for steps already in the list. */
export function StepSheet({ initial, ctx, onSave, onCancel, onDelete, onMove }: {
  initial: Draft
  ctx: StepContext
  onSave: (step: Step) => void
  onCancel: () => void
  onDelete?: () => void
  onMove?: (by: -1 | 1) => void
}) {
  const [draft, setDraft] = useState<Draft>(initial)
  const [view, setView] = useState<View>(initial.kind === 'do' && initial.action === null ? { kind: 'action' } : { kind: 'main' })
  const title = stepKinds.find((k) => k.kind === draft.kind)?.label ?? 'Step'
  const problem = draft.kind === 'do' && draft.action === null ? 'Choose what to do.' : stepProblem(draft as Step)

  const setCondition = (when: Condition) => setDraft((d) => ('when' in d ? { ...d, when } : d) as Draft)

  let body: ReactNode
  if (view.kind === 'action') {
    body = <ActionPicker ctx={ctx} onPick={(action) => { setDraft((d) => ({ ...(d as Step & { kind: 'do' }), action })); setView({ kind: 'main' }) }} onControl={() => setView({ kind: 'control', for: 'action' })} />
  } else if (view.kind === 'control') {
    body = (
      <ControlPicker
        apps={ctx.apps}
        onPick={(c, app) => {
          if (view.for === 'action') setDraft((d) => ({ ...(d as Step & { kind: 'do' }), action: scheduleFor(c, app.id, app.name).action as StepAction }))
          else setCondition({ kind: 'control', appId: app.id, expect: { type: c.type, name: c.name, ancestorPath: c.ancestorPath }, test: 'exists' })
          setView({ kind: 'main' })
        }}
      />
    )
  } else {
    body = <StepFields draft={draft} setDraft={setDraft} ctx={ctx} onChangeAction={() => setView({ kind: 'action' })} onPickControl={() => setView({ kind: 'control', for: 'condition' })} />
  }

  return (
    <Sheet labelledBy="step-title" onDismiss={onCancel}>
      <div className="mb-3 flex items-center">
        {view.kind !== 'main' && !(draft.kind === 'do' && draft.action === null && view.kind === 'action') ? (
          <button type="button" onClick={() => setView({ kind: 'main' })} className="min-h-11 pr-3 text-[17px] text-accent">Back</button>
        ) : <span className="w-12" />}
        <h2 id="step-title" className="flex-1 text-center text-lg font-semibold">{title}</h2>
        <span className="w-12" />
      </div>
      <div className="max-h-[60dvh] overflow-y-auto">{body}</div>
      {view.kind === 'main' && (
        <div className="mt-4 space-y-2.5">
          {problem && <p role="status" className="text-center text-sm text-muted">{problem}</p>}
          <Button disabled={problem !== null} onClick={() => onSave(draft as Step)}>Done</Button>
          {onMove && (
            <div className="grid grid-cols-2 gap-2.5">
              <Button variant="secondary" onClick={() => onMove(-1)}>Move up</Button>
              <Button variant="secondary" onClick={() => onMove(1)}>Move down</Button>
            </div>
          )}
          {onDelete && <Button variant="danger" onClick={onDelete}>Delete step</Button>}
          <Button variant="secondary" className="border-transparent" onClick={onCancel}>Cancel</Button>
        </div>
      )}
      {view.kind !== 'main' && <Button variant="secondary" className="mt-3 border-transparent" onClick={onCancel}>Cancel</Button>}
    </Sheet>
  )
}

function StepFields({ draft, setDraft, ctx, onChangeAction, onPickControl }: {
  draft: Draft; setDraft: (d: Draft) => void; ctx: StepContext; onChangeAction: () => void; onPickControl: () => void
}) {
  const conditionEditor = (when: Condition) => <ConditionEditor value={when} ctx={ctx} onChange={(c) => setDraft({ ...draft, when: c } as Draft)} onPickControl={onPickControl} />
  const optional = (on: boolean | undefined) => (
    <label className="mt-2 flex items-center gap-3 px-1">
      <span className="flex-1 text-[16px]">Keep going if this fails</span>
      <Switch label="Keep going if this fails" checked={on === true} onChange={(v) => setDraft({ ...draft, optional: v } as Draft)} />
    </label>
  )

  switch (draft.kind) {
    case 'do': {
      const a = draft.action
      if (!a) return null
      return (
        <>
          <div className="mb-3 flex items-center gap-3 rounded-xl bg-surface px-4 py-3">
            <p className="min-w-0 flex-1 text-[16px] [overflow-wrap:anywhere]">{describeAction(a, ctx.names)}</p>
            <button type="button" onClick={onChangeAction} className="text-[15px] text-accent">Change</button>
          </div>
          {isInputAction(a) && <InputActionEditor action={a} onChange={(next) => setDraft({ ...draft, action: next })} />}
          {a.kind === 'control' && a.action === 'set-value' && (
            <label className={label}>
              Text to set
              <textarea value={a.value ?? ''} rows={2} onChange={(e) => setDraft({ ...draft, action: { ...a, value: e.target.value } })} className={`${field} mt-1 resize-none py-2`} />
            </label>
          )}
          {optional(draft.optional)}
        </>
      )
    }
    case 'wait':
      return <Duration label="Wait for" seconds={draft.seconds} onChange={(s) => setDraft({ ...draft, seconds: s })} />
    case 'wait-until':
      return (
        <>
          {conditionEditor(draft.when)}
          <Duration label="Give up after" seconds={draft.seconds} onChange={(s) => setDraft({ ...draft, seconds: s })} />
          {optional(draft.optional)}
        </>
      )
    case 'if':
      return (
        <>
          {conditionEditor(draft.when)}
          <p className="px-1 text-xs text-muted">Add the steps for “Then” and “Otherwise” in the list.</p>
        </>
      )
    case 'repeat':
      return (
        <>
          <label className={label}>
            How many times (at most)
            <input inputMode="numeric" value={draft.times || ''} onChange={(e) => setDraft({ ...draft, times: Number(e.target.value.replace(/\D/g, '').slice(0, 4)) })} aria-label="Times" className={`${field} mt-1 tabular-nums`} />
          </label>
          <label className="mb-3 flex items-center gap-3 px-1">
            <span className="flex-1 text-[16px]">Only while…</span>
            <Switch label="Only while" checked={draft.when !== undefined} onChange={(on) => setDraft(on ? { ...draft, when: { kind: 'locked', not: true } } : { kind: 'repeat', times: draft.times, steps: draft.steps })} />
          </label>
          {draft.when && conditionEditor(draft.when)}
          <p className="px-1 text-xs text-muted">Add the steps to repeat in the list.</p>
        </>
      )
    case 'run': {
      const others = ctx.workflows.filter((w) => w.id !== ctx.selfId)
      return others.length === 0 ? (
        <p className="py-4 text-center text-muted">No other saved workflows yet.</p>
      ) : (
        <div className="rounded-2xl bg-surface">
          {others.map((w) => (
            <button key={w.id} type="button" role="radio" aria-checked={draft.workflowId === w.id} onClick={() => setDraft({ ...draft, workflowId: w.id })} className="flex min-h-12 w-full items-center border-b border-muted/15 px-4 text-left last:border-b-0">
              <span className="flex-1 text-[17px]">{w.name}</span>
              {draft.workflowId === w.id && <span className="text-accent">✓</span>}
            </button>
          ))}
        </div>
      )
    }
    case 'later': {
      const t = draft.trigger
      return (
        <>
          <Segmented
            value={t.kind}
            options={[{ id: 'delay', label: 'After' }, { id: 'at', label: 'At' }]}
            onChange={(k) => setDraft({ ...draft, trigger: k === 'delay' ? { kind: 'delay', seconds: 600 } : { kind: 'at', time: '18:00', daily: false } })}
          />
          {t.kind === 'delay' ? (
            <Duration label="Start after" seconds={t.seconds} onChange={(s) => setDraft({ ...draft, trigger: { kind: 'delay', seconds: s } })} />
          ) : (
            <input type="time" step={1} value={t.time} onChange={(e) => setDraft({ ...draft, trigger: { kind: 'at', time: e.target.value, daily: false } })} aria-label="Time on the laptop" className={`${field} text-center tabular-nums`} />
          )}
          <p className="mt-2 px-1 text-xs text-muted">Adds a one-off schedule that runs the steps inside it on its own. This workflow carries on straight away.</p>
        </>
      )
    }
    case 'stop':
      return <p className="py-2 text-center text-muted">The workflow ends here, as done.</p>
  }
}

/** Hours, minutes and seconds → whole seconds (0 while empty). */
function Duration({ label: text, seconds, onChange }: { label: string; seconds: number; onChange: (s: number) => void }) {
  const [parts, setParts] = useState(() => {
    const h = Math.floor(seconds / 3600), m = Math.floor((seconds % 3600) / 60), s = seconds % 60
    return [h ? String(h) : '', m ? String(m) : '', s ? String(s) : '']
  })
  const update = (i: number, v: string) => {
    const next = parts.map((p, j) => (j === i ? v.replace(/\D/g, '').slice(0, 5) : p))
    setParts(next)
    onChange(Number(next[0] || 0) * 3600 + Number(next[1] || 0) * 60 + Number(next[2] || 0))
  }
  return (
    <div className="mb-3">
      <p className="mb-1 text-xs text-muted">{text}</p>
      <div className="grid grid-cols-3 gap-2">
        {['Hours', 'Minutes', 'Seconds'].map((n, i) => (
          <label key={n} className="text-center text-xs text-muted">
            <input inputMode="numeric" pattern="[0-9]*" value={parts[i]} placeholder="0" aria-label={`${text}: ${n}`} onChange={(e) => update(i, e.target.value)} className={`${field} mb-1 text-center tabular-nums`} />
            {n}
          </label>
        ))}
      </div>
    </div>
  )
}

function Segmented<T extends string>({ value, options, onChange }: { value: T; options: { id: T; label: string }[]; onChange: (v: T) => void }) {
  return (
    <div role="tablist" className="mb-3 grid gap-1 rounded-xl bg-surface p-1" style={{ gridTemplateColumns: `repeat(${options.length}, minmax(0, 1fr))` }}>
      {options.map((o) => (
        <button key={o.id} type="button" role="tab" aria-selected={value === o.id} onClick={() => onChange(o.id)} className={`min-h-9 rounded-lg text-[15px] font-medium ${value === o.id ? 'bg-card shadow-sm' : 'text-muted'}`}>
          {o.label}
        </button>
      ))}
    </div>
  )
}

/** A condition: what to look at, and whether it's turned around ("not"). */
function ConditionEditor({ value, ctx, onChange, onPickControl }: { value: Condition; ctx: StepContext; onChange: (c: Condition) => void; onPickControl: () => void }) {
  const firstApp = ctx.apps[0]?.id ?? ''
  const kinds = conditionKinds.filter((k) => k.kind !== 'window' || ctx.can('remote-input'))
  const blank = (kind: Condition['kind']): Condition | null => {
    switch (kind) {
      case 'app-running': return { kind, appId: firstApp }
      case 'control': return null // needs a control picked first
      case 'window': return { kind, text: '' }
      case 'time': return { kind, from: '09:00', to: '17:00' }
      case 'days': return { kind, days: [1, 2, 3, 4, 5] }
      default: return { kind }
    }
  }
  const not = value.not === true

  return (
    <div className="mb-3 rounded-2xl bg-surface p-3">
      <label className={label}>
        When
        <select
          value={value.kind}
          aria-label="Condition"
          onChange={(e) => {
            const kind = e.target.value as Condition['kind']
            const next = blank(kind)
            if (next) onChange({ ...next, ...(not ? { not: true } : {}) })
            else onPickControl()
          }}
          className={`${field} mt-1 bg-card`}
        >
          {kinds.map((k) => <option key={k.kind} value={k.kind}>{k.label}</option>)}
        </select>
      </label>

      {value.kind === 'app-running' && (
        <AppSelect apps={ctx.apps} value={value.appId} onChange={(appId) => onChange({ ...value, appId })} />
      )}
      {value.kind === 'control' && (
        <>
          <div className="mb-3 flex items-center gap-3 rounded-xl bg-card px-3 py-2.5">
            <p className="min-w-0 flex-1 text-[15px] [overflow-wrap:anywhere]">“{value.expect.name}” · {value.expect.type} in {ctx.names.apps.find((a) => a.id === value.appId)?.name ?? 'an app'}</p>
            <button type="button" onClick={onPickControl} className="text-[15px] text-accent">Change</button>
          </div>
          <label className={label}>
            It…
            <select value={value.test} aria-label="Test" onChange={(e) => onChange({ ...value, test: e.target.value as ControlTest })} className={`${field} mt-1 bg-card`}>
              {controlTests.map((t) => <option key={t.id} value={t.id}>{t.label}</option>)}
            </select>
          </label>
          {(value.test === 'value-is' || value.test === 'value-has') && (
            <input value={value.text ?? ''} onChange={(e) => onChange({ ...value, text: e.target.value })} aria-label="Text" placeholder="Text" className={`${field} mb-3 bg-card`} />
          )}
        </>
      )}
      {value.kind === 'window' && (
        <input value={value.text} onChange={(e) => onChange({ ...value, text: e.target.value })} aria-label="Title contains" placeholder="Title contains…" className={`${field} mb-3 bg-card`} />
      )}
      {value.kind === 'time' && (
        <div className="mb-3 grid grid-cols-2 gap-2">
          <input type="time" value={value.from} onChange={(e) => onChange({ ...value, from: e.target.value })} aria-label="From" className={`${field} bg-card text-center`} />
          <input type="time" value={value.to} onChange={(e) => onChange({ ...value, to: e.target.value })} aria-label="To" className={`${field} bg-card text-center`} />
        </div>
      )}
      {value.kind === 'days' && (
        <div className="mb-3 grid grid-cols-7 gap-1">
          {dayNames.map((d, i) => {
            const on = value.days.includes(i)
            return (
              <button key={d} type="button" aria-pressed={on} onClick={() => onChange({ ...value, days: on ? value.days.filter((x) => x !== i) : [...value.days, i] })} className={`min-h-10 rounded-lg text-xs font-medium ${on ? 'bg-accent text-white' : 'bg-card text-muted'}`}>
                {d}
              </button>
            )
          })}
        </div>
      )}

      <label className="flex items-center gap-3 px-1">
        <span className="flex-1 text-[15px]">Turn it around (not)</span>
        <Switch label="Not" checked={not} onChange={(v) => onChange({ ...value, not: v || undefined } as Condition)} />
      </label>
    </div>
  )
}

function AppSelect({ apps, value, onChange }: { apps: PhoneApp[]; value: string; onChange: (id: string) => void }) {
  if (apps.length === 0) return <p className="mb-3 text-sm text-muted">No apps are allowed yet.</p>
  return (
    <select value={value} aria-label="App" onChange={(e) => onChange(e.target.value)} className={`${field} mb-3 bg-card`}>
      {!apps.some((a) => a.id === value) && <option value={value}>Choose an app</option>}
      {apps.map((a) => <option key={a.id} value={a.id}>{a.name}</option>)}
    </select>
  )
}

/** Everything a `do` step can be. Only what's allowed right now is offered. */
function ActionPicker({ ctx, onPick, onControl }: { ctx: StepContext; onPick: (a: StepAction) => void; onControl: () => void }) {
  const systemActions = (Object.keys(systemActionLabels) as SystemActionName[]).filter((n) => ctx.can(systemActionCapability[n]))
  const group = (title: string, rows: ReactNode) => (
    <>
      <h3 className="mt-3 mb-1 px-1 text-xs font-medium tracking-wide text-muted uppercase">{title}</h3>
      <div className="rounded-2xl bg-surface">{rows}</div>
    </>
  )
  const row = (key: string, text: string, onClick: () => void) => (
    <button key={key} type="button" onClick={onClick} className="block min-h-12 w-full border-b border-muted/15 px-4 py-2.5 text-left text-[17px] last:border-b-0 active:bg-muted/20">{text}</button>
  )
  return (
    <>
      {ctx.apps.length > 0 && group('In an app', [
        row('control', 'Press, toggle or fill in a control…', onControl),
        ...ctx.apps.map((a) => row(`open-${a.id}`, `Open ${a.name}`, () => onPick({ kind: 'launch', appId: a.id }))),
      ])}
      {systemActions.length > 0 && group('Laptop', systemActions.map((n) => row(n, systemActionLabels[n], () => onPick({ kind: 'system', name: n }))))}
      {ctx.can('remote-input') && group('Keyboard & mouse', inputDrafts.map((d) => row(d.label, d.label, () => onPick(d.action))))}
      {ctx.apps.length === 0 && systemActions.length === 0 && !ctx.can('remote-input') && (
        <p className="py-6 text-center text-muted">Nothing is allowed that a step could do.</p>
      )}
    </>
  )
}

/** Choose a control from one of an app's open windows, as it is on screen right now. */
function ControlPicker({ apps, onPick }: { apps: PhoneApp[]; onPick: (c: Control, app: PhoneApp) => void }) {
  const running = apps.filter((a) => a.windows.length > 0)
  const [appId, setAppId] = useState(running[0]?.id ?? '')
  const app = running.find((a) => a.id === appId)
  const [windowId, setWindowId] = useState<string | undefined>(app?.windows[0]?.id)
  const snapshot = useSnapshot(appId, app ? windowId ?? app.windows[0]?.id : undefined, false)
  const [filter, setFilter] = useState('')

  if (running.length === 0) return <p className="py-6 text-center text-muted">Open the app on the laptop first — controls are read from its window.</p>
  const controls = (snapshot.data?.controls ?? []).filter((c) => c.name && `${c.name} ${c.type}`.toLowerCase().includes(filter.toLowerCase()))

  return (
    <>
      <select value={appId} aria-label="App" onChange={(e) => { setAppId(e.target.value); setWindowId(running.find((a) => a.id === e.target.value)?.windows[0]?.id) }} className={`${field} mb-2`}>
        {running.map((a) => <option key={a.id} value={a.id}>{a.name}</option>)}
      </select>
      {app && app.windows.length > 1 && (
        <select value={windowId} aria-label="Window" onChange={(e) => setWindowId(e.target.value)} className={`${field} mb-2`}>
          {app.windows.map((w) => <option key={w.id} value={w.id}>{w.title || 'Untitled window'}</option>)}
        </select>
      )}
      <input value={filter} onChange={(e) => setFilter(e.target.value)} placeholder="Filter" aria-label="Filter controls" className={`${field} mb-2`} />
      <div className="rounded-2xl bg-surface">
        {snapshot.isPending && <p className="px-4 py-6 text-center text-muted">Reading the window…</p>}
        {snapshot.isError && <p className="px-4 py-6 text-center text-danger">Couldn’t read that window.</p>}
        {snapshot.data && controls.length === 0 && <p className="px-4 py-6 text-center text-muted">No named controls here.</p>}
        {app && controls.slice(0, 150).map((c) => (
          <button key={c.controlId} type="button" onClick={() => onPick(c, app)} className="block w-full border-b border-muted/15 px-4 py-2.5 text-left last:border-b-0 active:bg-muted/20">
            <span className="block text-[16px] [overflow-wrap:anywhere]">{c.name}</span>
            <span className="block text-xs text-muted">{c.type}{c.value ? ` · ${c.value.slice(0, 40)}` : ''}</span>
          </button>
        ))}
      </div>
    </>
  )
}
