import { useEffect, useMemo, useState } from 'react'
import { ApiError } from '../lib/api/client'
import { useApps, useSystem } from '../lib/api/phone'
import { useSchedules, type ScheduleAction, type ScheduleSpec } from '../lib/api/schedules'
import { deleteWorkflow, runWorkflow, saveWorkflow, updateWorkflow, useWorkflows, type Step, type Workflow } from '../lib/api/workflows'
import { navigate } from '../lib/router'
import { clearSeed, peekSeed } from './workflow-seed'
import { Button } from '../ui/Button'
import { Sheet } from '../ui/Sheet'
import { ScheduleSheet } from './ScheduleSheet'
import { ScreenHeader } from './ScreenHeader'
import { AddStepSheet, StepSheet, type StepContext } from './StepSheet'
import { Group } from './screens'
import {
  branchesOf, branchLabel, checkJson, countSteps, describeStep, draftStep, getList, insertStep, JSON_EXAMPLE, moveStep, removeStep,
  replaceStep, stripNulls, toJson, treeProblem, type DraftStep, type ListPath, type Names,
} from './workflow-logic'
import { platform } from '../lib/platform'

type Notice = { tone: 'ok' | 'warn'; text: string } | null
type Editing = { path: ListPath; at: number; draft: DraftStep; existing: boolean } | null


/** `/system/workflows/new` or `/system/workflows/{id}`: build, edit, run, schedule or save a workflow. */
export function WorkflowScreen({ id }: { id: string | null }) {
  const allowed = useSystem().data?.capabilities.schedules === true
  const workflows = useWorkflows(allowed)
  const saved = id ? workflows.data?.find((w) => w.id === id) : undefined

  if (id && workflows.isPending) return <><ScreenHeader title="Workflow" back={{ label: 'Schedules', path: '/system/schedules' }} /><p className="py-6 text-center text-muted">Loading…</p></>
  if (id && !saved) return <><ScreenHeader title="Workflow" back={{ label: 'Schedules', path: '/system/schedules' }} /><p className="py-6 text-center text-muted">This workflow was deleted.</p></>
  return <Editor key={id ?? 'new'} saved={saved ?? null} library={workflows.data ?? []} />
}

function Editor({ saved, library }: { saved: Workflow | null; library: Workflow[] }) {
  const system = useSystem()
  const apps = useApps()
  const [name, setName] = useState(() => saved?.name ?? peekSeed()?.name ?? '')
  const [steps, setSteps] = useState<Step[]>(() => stripNulls(saved?.steps ?? peekSeed()?.steps ?? []))
  const [dirty, setDirty] = useState(() => saved === null && peekSeed() !== null)
  const [tab, setTab] = useState<'steps' | 'json'>('steps')
  const [json, setJson] = useState('')
  const [jsonTrigger, setJsonTrigger] = useState<ScheduleSpec | undefined>()
  const [editing, setEditing] = useState<Editing>(null)
  const [adding, setAdding] = useState<{ path: ListPath; at: number } | null>(null)
  const [scheduling, setScheduling] = useState(false)
  const [confirmDelete, setConfirmDelete] = useState(false)
  const [busy, setBusy] = useState('')
  const [notice, setNotice] = useState<Notice>(null)
  useEffect(() => clearSeed, [])

  const scheduleList = useSchedules(true).data
  const names: Names = useMemo(
    () => ({ apps: apps.data ?? [], workflows: library, schedules: (scheduleList ?? []).map((s) => ({ id: s.id, name: s.label })) }),
    [apps.data, library, scheduleList],
  )
  const can = (c: string) => system.data?.capabilities[c] === true
  const ctx: StepContext = { names, apps: apps.data ?? [], workflows: library, selfId: saved?.id ?? null, can }
  const jsonCheck = tab === 'json' ? checkJson(json, names) : null
  const problem = tab === 'json' && jsonCheck && !jsonCheck.ok ? 'Fix the JSON first.' : treeProblem(steps, names)
  const label = name.trim() || 'Workflow'

  const change = (next: Step[]) => { setSteps(next); setDirty(true) }

  function showJson() {
    setJson(toJson({ name, steps, ...(jsonTrigger ? { schedule: jsonTrigger } : {}) }, names))
    setTab('json')
  }

  function editJson(text: string) {
    setJson(text)
    const r = checkJson(text, names)
    if (!r.ok) return
    setName(r.doc.name)
    setSteps(r.doc.steps)
    setJsonTrigger(r.doc.schedule)
    setDirty(true)
  }

  async function act(what: string, work: () => Promise<unknown>, done: string, after?: (result: unknown) => void) {
    setBusy(what)
    setNotice(null)
    try {
      const result = await work()
      setNotice({ tone: 'ok', text: done })
      after?.(result)
    } catch (e) {
      setNotice({ tone: 'warn', text: explain(e) })
    } finally {
      setBusy('')
    }
  }

  const save = () => act('save', () => (saved ? updateWorkflow(saved.id, label, steps) : saveWorkflow(label, steps)), saved ? 'Changes saved.' : 'Saved to your workflows.', (w) => {
    setDirty(false)
    if (!saved) navigate(`/system/workflows/${encodeURIComponent((w as Workflow).id)}`)
  })
  const run = () => act('run', () => runWorkflow(saved && !dirty ? { label, workflowId: saved.id } : { label, steps }), 'Started on the laptop. Progress shows on Schedules.')
  const scheduleAction: ScheduleAction = saved && !dirty ? { kind: 'workflow', workflowId: saved.id } : { kind: 'workflow', steps }

  return (
    <>
      <ScreenHeader title={saved ? saved.name : 'New workflow'} back={{ label: 'Schedules', path: '/system/schedules' }} />

      {notice && <p role="status" className={`mb-4 rounded-xl px-4 py-2.5 text-sm ${notice.tone === 'ok' ? 'bg-ok/15 text-ok' : 'bg-danger/15 text-danger'}`}>{notice.text}</p>}

      <div role="tablist" aria-label="Editor" className="mb-4 grid grid-cols-2 gap-1 rounded-xl bg-card p-1">
        {(['steps', 'json'] as const).map((t) => (
          <button key={t} type="button" role="tab" aria-selected={tab === t} onClick={() => (t === 'json' ? showJson() : setTab('steps'))} className={`min-h-9 rounded-lg text-[15px] font-medium ${tab === t ? 'bg-surface shadow-sm' : 'text-muted'}`}>
            {t === 'steps' ? 'Steps' : 'JSON'}
          </button>
        ))}
      </div>

      {tab === 'steps' ? (
        <>
          <Group>
            <input value={name} onChange={(e) => { setName(e.target.value.slice(0, 80)); setDirty(true) }} placeholder="Name" aria-label="Name" className="min-h-14 w-full bg-transparent px-4 text-[17px]" />
          </Group>
          <StepList steps={steps} path={[]} names={names} onEdit={(path, at) => setEditing({ path, at, draft: getList(steps, path)[at]!, existing: true })} onAdd={(path, at) => setAdding({ path, at })} />
          <p className="-mt-4 mb-6 px-4 text-sm text-muted">{countSteps(steps)} {countSteps(steps) === 1 ? 'step' : 'steps'} · each step is checked again when it runs.</p>
        </>
      ) : (
        <JsonEditor text={json} onChange={editJson} check={jsonCheck!} onExample={() => editJson(JSON_EXAMPLE)} />
      )}

      <div className="space-y-2.5">
        {problem && <p role="status" className="text-center text-sm text-muted">{problem}</p>}
        <Button disabled={busy !== '' || problem !== null || (saved !== null && !dirty)} onClick={() => void save()}>
          {busy === 'save' ? `Waiting for ${platform.unlock}…` : saved ? (dirty ? `Save changes with ${platform.unlock}` : 'Saved') : `Save with ${platform.unlock}`}
        </Button>
        <div className="grid grid-cols-2 gap-2.5">
          <Button variant="secondary" disabled={busy !== '' || problem !== null} onClick={() => void run()}>{busy === 'run' ? `${platform.Unlock}…` : 'Run now'}</Button>
          <Button variant="secondary" disabled={busy !== '' || problem !== null || (saved !== null && dirty)} onClick={() => setScheduling(true)}>Schedule…</Button>
        </div>
        <p className="px-2 text-center text-xs text-muted">
          {saved
            ? dirty ? 'Save your changes before scheduling — schedules use the saved version.' : 'Schedules that use this workflow run whatever it says now.'
            : 'Not saving is fine: run it or schedule it once, and it isn’t kept.'}
        </p>
        {saved && <Button variant="danger" disabled={busy !== ''} onClick={() => setConfirmDelete(true)}>Delete workflow</Button>}
      </div>

      {adding && (
        <AddStepSheet onCancel={() => setAdding(null)} onPick={(kind) => { setEditing({ ...adding, draft: draftStep(kind), existing: false }); setAdding(null) }} />
      )}
      {editing && (
        <StepSheet
          key={`${JSON.stringify(editing.path)}:${editing.at}:${editing.existing}`}
          initial={editing.draft}
          ctx={ctx}
          onCancel={() => setEditing(null)}
          onSave={(step) => {
            change(editing.existing ? replaceStep(steps, editing.path, editing.at, step) : insertStep(steps, editing.path, editing.at, step))
            setEditing(null)
          }}
          onDelete={editing.existing ? () => { change(removeStep(steps, editing.path, editing.at)); setEditing(null) } : undefined}
          onMove={editing.existing ? (by) => { change(moveStep(steps, editing.path, editing.at, by)); setEditing(null) } : undefined}
        />
      )}
      {scheduling && (
        <ScheduleSheet label={label} action={scheduleAction} initial={jsonTrigger} onCancel={() => setScheduling(false)} onDone={(text) => { setScheduling(false); setNotice({ tone: 'ok', text: `${text} See Schedules.` }) }} />
      )}
      {confirmDelete && saved && (
        <Sheet labelledBy="delete-title" onDismiss={() => setConfirmDelete(false)} alert>
          <h2 id="delete-title" className="text-center text-lg font-semibold">Delete “{saved.name}”?</h2>
          <p className="mt-1 mb-5 text-center text-[15px] text-muted">It’s removed from your workflows. Schedules can’t be using it.</p>
          <div className="space-y-2.5">
            <Button variant="danger" onClick={() => { setConfirmDelete(false); void act('delete', () => deleteWorkflow(saved.id), 'Deleted.', () => navigate('/system/schedules')) }}>Delete</Button>
            <Button variant="secondary" className="border-transparent" onClick={() => setConfirmDelete(false)}>Cancel</Button>
          </div>
        </Sheet>
      )}
    </>
  )
}

function explain(e: unknown): string {
  if (e instanceof Error && e.name === 'NotAllowedError') return platform.cancelled
  if (e instanceof ApiError) {
    const body = e.body as { usedBy?: string[] } | undefined
    switch (e.code) {
      case 'in-use': return `Still used by: ${body?.usedBy?.join(', ') ?? 'a schedule'}.`
      case 'loop': return 'A workflow can’t run itself, even through another one.'
      case 'missing-workflow': return 'It runs a saved workflow that no longer exists.'
      case 'too-many': return 'That’s the most allowed — delete something first.'
      case 'too-many-running': return 'Five workflows are already running. Stop one first.'
      case 'too-big': case 'too-deep': return 'The workflow is too big.'
      case 'bad-step': case 'bad-name': return 'The laptop didn’t accept a step. Check keys and fields.'
    }
    if (e.status === 404) return 'Something in it isn’t allowed any more (an app or a setting on the laptop).'
  }
  return 'That didn’t work. Try again.'
}

/** The step tree: nested lists are indented under the step they belong to, each with its own "Add step". */
function StepList({ steps, path, names, onEdit, onAdd }: {
  steps: Step[]; path: ListPath; names: Names; onEdit: (path: ListPath, at: number) => void; onAdd: (path: ListPath, at: number) => void
}) {
  const top = path.length === 0
  const rows = (
    <>
      {steps.map((s, i) => (
        <div key={i} className={top ? 'border-b border-muted/15 last:border-b-0' : ''}>
          <button type="button" onClick={() => onEdit(path, i)} className="flex min-h-12 w-full items-center gap-3 px-4 py-2 text-left active:bg-muted/20">
            <span className="w-5 shrink-0 text-right text-xs text-muted tabular-nums">{i + 1}</span>
            <span className="min-w-0 flex-1 text-[16px] [overflow-wrap:anywhere]">{describeStep(s, names)}</span>
          </button>
          {branchesOf(s).map((b) => (
            <div key={b} className="mb-2 ml-9 border-l-2 border-accent/30 pl-2">
              <p className="px-2 pt-1 text-xs font-medium tracking-wide text-muted uppercase">{branchLabel(s, b)}</p>
              <StepList steps={getList([s], [{ index: 0, branch: b }])} path={[...path, { index: i, branch: b }]} names={names} onEdit={onEdit} onAdd={onAdd} />
            </div>
          ))}
        </div>
      ))}
      <button type="button" onClick={() => onAdd(path, steps.length)} className={`flex w-full items-center gap-2 px-4 text-left text-accent active:bg-muted/20 ${top ? 'min-h-12 border-t border-muted/15 text-[17px]' : 'min-h-10 text-[15px]'}`}>
        <span aria-hidden>＋</span> Add step
      </button>
    </>
  )
  return top ? <Group>{rows}</Group> : rows
}

function JsonEditor({ text, onChange, check, onExample }: {
  text: string; onChange: (t: string) => void; check: ReturnType<typeof checkJson>; onExample: () => void
}) {
  return (
    <section className="mb-6">
      <textarea
        value={text}
        onChange={(e) => onChange(e.target.value)}
        rows={18}
        spellCheck={false}
        autoCapitalize="off"
        autoCorrect="off"
        autoComplete="off"
        aria-label="Workflow JSON"
        className="w-full rounded-2xl bg-card px-3 py-3 font-mono text-[13px] leading-5 text-ink"
      />
      <p role="status" className={`mt-2 px-1 text-sm ${check.ok ? 'text-ok' : 'text-danger'}`}>
        {check.ok ? `Looks good · ${countSteps(check.doc.steps)} steps${check.doc.schedule ? ' · has a schedule' : ''}` : check.error}
      </p>
      <details className="mt-2 rounded-2xl bg-card px-4 py-3 text-sm text-muted">
        <summary className="text-ink">What can I write?</summary>
        <ul className="mt-2 list-disc space-y-1 pl-4">
          <li><code>name</code>, <code>steps</code> and, optionally, <code>schedule</code> (<code>delay</code> / <code>at</code> / <code>every</code>).</li>
          <li>Steps: <code>do</code> · <code>wait</code> · <code>wait-until</code> · <code>if</code> (<code>then</code>/<code>else</code>) · <code>repeat</code> (<code>times</code>, <code>when</code>) · <code>run</code> · <code>later</code> (<code>after</code> or <code>at</code>) · <code>stop</code>.</li>
          <li>Actions: <code>system</code> (lock, sleep, restart, shutdown, keep-awake-on/off) · <code>launch</code> · <code>control</code> · <code>type</code> · <code>key</code> · <code>click</code> · <code>scroll</code>.</li>
          <li>Conditions: <code>app-running</code> · <code>control</code> · <code>locked</code> · <code>window</code> · <code>time</code> · <code>days</code> · <code>last-ok</code>; add <code>"not": true</code> to turn one around.</li>
          <li>Apps and workflows by name: <code>"app": "Notepad"</code>, <code>"workflow": "Morning"</code>. Durations: <code>30</code>, <code>"5m"</code>, <code>"1h30m"</code>.</li>
          <li>Smart quotes, comments and trailing commas are fine. Build a control step in Steps first to see its <code>expect</code>.</li>
        </ul>
        <button type="button" onClick={onExample} className="mt-3 text-accent">Replace with an example</button>
      </details>
    </section>
  )
}
