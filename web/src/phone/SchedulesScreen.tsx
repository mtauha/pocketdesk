import { useState } from 'react'
import type { Step } from '../lib/api/workflows'
import { useApps, useSystem } from '../lib/api/phone'
import {
  deleteSchedule, describeTrigger, isChained, pauseSchedule, recurs, resumeSchedule, scheduleStatus, setScheduleOptions, skipChoices, skipSchedule,
  skipText, systemActionCapability, systemActionLabels, unskipSchedule, useSchedules, useWakePolicy, wakeWarning,
  type Schedule, type ScheduleAction, type SystemActionName,
} from '../lib/api/schedules'
import { useNow } from '../lib/use-now'
import { stopRun, useRuns, useWorkflows, type WorkflowRun } from '../lib/api/workflows'
import { navigate } from '../lib/router'
import { countdown } from '../lib/api/schedules'
import { openInEditor } from './workflow-seed'
import { countSteps, stripNulls } from './workflow-logic'
import { Button } from '../ui/Button'
import { Sheet } from '../ui/Sheet'
import { Switch } from '../ui/Switch'
import { inputDrafts } from './schedule-logic'
import { ReminderSwitch } from './ReminderSwitch'
import { ScheduleSheet } from './ScheduleSheet'
import { ScreenHeader } from './ScreenHeader'
import { Badge, Group, Row } from './screens'
import { platform } from '../lib/platform'

type Notice = { tone: 'ok' | 'warn'; text: string } | null

/** Everything scheduled on the laptop, live (pushed over the sync socket), plus new system / open-app schedules. */
export function SchedulesScreen() {
  const system = useSystem()
  const allowed = system.data?.capabilities.schedules === true
  const schedules = useSchedules(allowed)
  const apps = useApps()
  const workflows = useWorkflows(allowed)
  const runs = useRuns(allowed)
  const now = useNow(1000, (schedules.data ?? []).some((s) => s.enabled) || (runs.data?.length ?? 0) > 0)
  const [open, setOpen] = useState<Schedule | null>(null)
  const [creating, setCreating] = useState<{ label: string; action: ScheduleAction } | null>(null)
  const [notice, setNotice] = useState<Notice>(null)

  const can = (name: string) => system.data?.capabilities[name] === true
  const nameOf = (id: string) => schedules.data?.find((s) => s.id === id)?.label
  const systemActions = (Object.keys(systemActionLabels) as SystemActionName[]).filter((n) => can(systemActionCapability[n]))

  return (
    <>
      <ScreenHeader title="Schedules" back={{ label: 'System', path: '/system' }} />

      {notice && (
        <p role="status" className={`mb-4 rounded-xl px-4 py-2.5 text-sm ${notice.tone === 'ok' ? 'bg-ok/15 text-ok' : 'bg-danger/15 text-danger'}`}>{notice.text}</p>
      )}

      {system.data && !allowed && (
        <Group footer="Turn on Schedules in Connector settings on the laptop.">
          <p className="px-4 py-6 text-center text-muted">Schedules aren’t allowed.</p>
        </Group>
      )}

      {allowed && (
        <>
          <ReminderSwitch allowed={can('schedule-reminders')} />
          {(runs.data?.length ?? 0) > 0 && (
            <>
              <h2 className="mb-1.5 px-4 text-xs font-medium tracking-wide text-muted uppercase">Running now</h2>
              <Group>
                {runs.data!.map((r) => <RunRow key={r.id} run={r} now={now} onNotice={setNotice} />)}
              </Group>
            </>
          )}
          <Group footer={`The laptop runs these, even while your ${platform.phone} is locked or away. Times are the laptop’s.`}>
            {schedules.isPending && <p className="px-4 py-6 text-center text-muted">Loading…</p>}
            {schedules.data?.length === 0 && <p className="px-4 py-6 text-center text-muted">Nothing scheduled.</p>}
            {schedules.data?.map((s) => (
              <Row key={s.id} chevron onClick={() => setOpen(s)}>
                <div className="flex items-center gap-2">
                  <p className="min-w-0 truncate text-[17px] font-medium">{s.label}</p>
                  {!s.enabled && (s.nextRun || isChained(s.trigger)) && <Badge>Paused</Badge>}
                  {s.enabled && skipText(s, now) && <Badge>Skipped</Badge>}
                </div>
                <p className="mt-0.5 truncate text-sm text-muted">
                  {describeTrigger(s.trigger, nameOf)}{s.wake ? ' · wakes' : ''}{s.retry ? ' · retries' : ''} · <span className="tabular-nums">{scheduleStatus(s, now)}</span>
                </p>
              </Row>
            ))}
          </Group>

          <h2 className="mb-1.5 px-4 text-xs font-medium tracking-wide text-muted uppercase">Workflows</h2>
          <Group footer="Steps, waits, conditions and loops. Save one to reuse it, or build one and run or schedule it without saving.">
            {workflows.data?.map((w) => (
              <Row key={w.id} chevron onClick={() => navigate(`/system/workflows/${encodeURIComponent(w.id)}`)}>
                <p className="truncate text-[17px]">{w.name}</p>
                <p className="mt-0.5 text-sm text-muted">{countSteps(stripNulls(w.steps))} steps</p>
              </Row>
            ))}
            <Row onClick={() => navigate('/system/workflows/new')}>
              <p className="text-[17px] text-accent">New workflow</p>
            </Row>
          </Group>

          <h2 className="mb-1.5 px-4 text-xs font-medium tracking-wide text-muted uppercase">New schedule</h2>
          <Group footer="To schedule a button in an app, open the app and tap Schedule above its controls.">
            {systemActions.map((n) => (
              <Row key={n} chevron onClick={() => setCreating({ label: systemActionLabels[n], action: { kind: 'system', name: n } })}>
                <p className="text-[17px]">{systemActionLabels[n]}</p>
              </Row>
            ))}
            {apps.data?.map((a) => (
              <Row key={a.id} chevron onClick={() => setCreating({ label: `Open ${a.name}`, action: { kind: 'launch', appId: a.id } })}>
                <p className="text-[17px]">Open {a.name}</p>
              </Row>
            ))}
            {systemActions.length === 0 && apps.data?.length === 0 && !can('remote-input') && (
              <p className="px-4 py-4 text-muted">Nothing is allowed that could be scheduled.</p>
            )}
          </Group>

          {can('remote-input') && (
            <>
              <h2 className="mb-1.5 px-4 text-xs font-medium tracking-wide text-muted uppercase">Keyboard &amp; mouse</h2>
              <Group footer="Goes to whatever window is in front on the laptop. Skipped while the laptop is locked.">
                {inputDrafts.map((d) => (
                  <Row key={d.label} chevron onClick={() => setCreating({ label: d.label, action: d.action })}>
                    <p className="text-[17px]">{d.label}</p>
                  </Row>
                ))}
              </Group>
            </>
          )}
        </>
      )}

      {creating && (
        <ScheduleSheet
          label={creating.label}
          action={creating.action}
          onCancel={() => setCreating(null)}
          onDone={(text) => { setCreating(null); setNotice({ tone: 'ok', text }) }}
        />
      )}
      {open && <ManageSheet schedule={schedules.data?.find((s) => s.id === open.id) ?? open} now={now} nameOf={nameOf} onClose={() => setOpen(null)} onNotice={setNotice} />}
    </>
  )
}

function ManageSheet({ schedule: s, now, nameOf, onClose, onNotice }: {
  schedule: Schedule; now: number; nameOf: (id: string) => string | undefined; onClose: () => void; onNotice: (n: Notice) => void
}) {
  const [busy, setBusy] = useState('')
  const wakeNote = wakeWarning(useWakePolicy(s.wake).data)
  const paused = !s.enabled && (s.nextRun !== null || isChained(s.trigger))
  const finished = !s.enabled && !paused
  const skipping = skipText(s, now)

  async function run(label: string, work: () => Promise<unknown>, done: string, close = true) {
    setBusy(label)
    try {
      await work()
      onNotice({ tone: 'ok', text: done })
      if (close) onClose()
      else setBusy('')
    } catch (e) {
      onNotice({ tone: 'warn', text: e instanceof Error && e.name === 'NotAllowedError' ? platform.cancelled : 'That didn’t work. Try again.' })
      setBusy('')
    }
  }

  return (
    <Sheet labelledBy="manage-title" onDismiss={onClose}>
      <h2 id="manage-title" className="text-center text-lg font-semibold [overflow-wrap:anywhere]">{s.label}</h2>
      <p className="mt-1 text-center text-[15px] text-muted">{describeTrigger(s.trigger, nameOf)}</p>
      <p className="mt-1 mb-5 text-center text-[15px] tabular-nums">{scheduleStatus(s, now)}</p>
      {s.lastRun && (
        <p className="mb-4 text-center text-xs text-muted">
          Last: {new Date(s.lastRun).toLocaleString()} — {s.lastResult} · ran {s.runs} {s.runs === 1 ? 'time' : 'times'}
        </p>
      )}
      {!finished && (
        <div className="mb-4 space-y-3 rounded-xl bg-surface px-3 py-3">
          {([
            { key: 'wake', label: 'Wake the laptop for this', on: s.wake, set: (v: boolean) => setScheduleOptions(s.id, v, s.retry) },
            { key: 'retry', label: 'Keep retrying until it works', on: s.retry, set: (v: boolean) => setScheduleOptions(s.id, s.wake, v) },
          ] as const).map((o) => (
            <label key={o.key} className="flex items-center gap-3">
              <span className="flex-1 text-[16px]">{busy === o.key ? `Waiting for ${platform.unlock}…` : o.label}</span>
              <Switch
                label={o.label}
                checked={o.on}
                disabled={busy !== ''}
                onChange={(v) => void run(o.key, () => o.set(v), v ? 'Turned on.' : 'Turned off.', false)}
              />
            </label>
          ))}
          {s.wake && wakeNote && <p className="text-xs text-danger">{wakeNote}</p>}
        </div>
      )}
      {s.enabled && recurs(s.trigger) && (
        <div className="mb-4 rounded-xl bg-surface px-3 py-3">
          <p className="text-[16px]">{skipping ? `${skipping}.` : 'Skip'}</p>
          <p className="mb-2 text-xs text-muted">{skipping ? 'It runs again after that, as usual.' : 'Days are the laptop’s. The day named is when it runs again.'}</p>
          {skipping ? (
            <Button variant="secondary" disabled={busy !== ''} onClick={() => void run('unskip', () => unskipSchedule(s.id), 'Not skipping any more.', false)}>
              {busy === 'unskip' ? `Waiting for ${platform.unlock}…` : `Stop skipping (${platform.unlock})`}
            </Button>
          ) : (
            <div className="flex flex-wrap gap-2">
              {skipChoices(new Date(now).getDay()).map((c) => (
                <button
                  key={c.days}
                  type="button"
                  disabled={busy !== ''}
                  onClick={() => void run('skip', () => skipSchedule(s.id, c.days), c.days === 1 ? 'Skipped today.' : `Skipped — ${c.label.toLowerCase()}.`, false)}
                  className="min-h-9 rounded-full bg-card px-3 text-[15px] font-medium shadow-sm"
                >
                  {c.label}
                </button>
              ))}
            </div>
          )}
        </div>
      )}
      <div className="space-y-2.5">
        {!finished && (paused ? (
          <Button disabled={busy !== ''} onClick={() => void run('resume', () => resumeSchedule(s.id), 'Resumed.')}>
            {busy === 'resume' ? `Waiting for ${platform.unlock}…` : `Resume with ${platform.unlock}`}
          </Button>
        ) : (
          <Button variant="secondary" disabled={busy !== ''} onClick={() => void run('pause', () => pauseSchedule(s.id), 'Paused.')}>Pause</Button>
        ))}
        {s.action.kind === 'workflow' && (
          <Button variant="secondary" disabled={busy !== ''} onClick={() => {
            const a = s.action as { workflowId?: string | null; steps?: Step[] | null }
            if (a.workflowId) navigate(`/system/workflows/${encodeURIComponent(a.workflowId)}`)
            else openInEditor(s.label, stripNulls(a.steps ?? []))
          }}>
            {(s.action as { workflowId?: string | null }).workflowId ? 'Edit the workflow' : 'Open steps in the editor'}
          </Button>
        )}
        <Button variant="danger" disabled={busy !== ''} onClick={() => {
          setBusy('delete')
          deleteSchedule(s.id).then(
            () => { onNotice({ tone: 'ok', text: 'Deleted.' }); onClose() },
            (e: unknown) => {
              const inUse = (e as { code?: string } | null)?.code === 'in-use'
              onNotice({ tone: 'warn', text: inUse ? 'Other schedules run before or after this one. Delete those first.' : 'That didn’t work. Try again.' })
              setBusy('')
            },
          )
        }}>Delete</Button>
        <Button variant="secondary" className="border-transparent" onClick={onClose}>Close</Button>
      </div>
    </Sheet>
  )
}

function RunRow({ run, now, onNotice }: { run: WorkflowRun; now: number; onNotice: (n: Notice) => void }) {
  const [busy, setBusy] = useState(false)
  const state = run.state === 'waiting' && run.until
    ? `Waiting · ${countdown((Date.parse(run.until) - now) / 1000)}`
    : run.state === 'waiting-for' ? 'Waiting for a condition' : `Step ${run.steps}`
  return (
    <Row>
      <div className="flex items-center gap-3">
        <div className="min-w-0 flex-1">
          <p className="truncate text-[17px] font-medium">{run.label}</p>
          <p className="mt-0.5 text-sm text-muted tabular-nums">{state}</p>
        </div>
        <button
          type="button"
          disabled={busy}
          onClick={() => {
            setBusy(true)
            stopRun(run.id).then(() => onNotice({ tone: 'ok', text: `Stopped “${run.label}”.` }), () => onNotice({ tone: 'warn', text: 'It had already finished.' })).finally(() => setBusy(false))
          }}
          className="rounded-full bg-danger/15 px-3 py-1.5 text-sm font-semibold text-danger"
        >
          Stop
        </button>
      </div>
    </Row>
  )
}
