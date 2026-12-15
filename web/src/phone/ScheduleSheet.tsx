import { useState } from 'react'
import {
  createSchedule, describeTrigger, duration, isChained, isInputAction, useSchedules, useWakePolicy, wakeWarning,
  type InputScheduleAction, type ScheduleAction, type ScheduleSpec,
} from '../lib/api/schedules'
import { Button } from '../ui/Button'
import { Sheet } from '../ui/Sheet'
import { Switch } from '../ui/Switch'
import { DayPicker } from './DayPicker'
import { InputActionEditor } from './InputActionEditor'
import { buildTrigger, inputLabel, inputProblem, type Mode } from './schedule-logic'
import { platform } from '../lib/platform'

const modes: { id: Mode; label: string }[] = [
  { id: 'delay', label: 'In' },
  { id: 'at', label: 'At' },
  { id: 'every', label: 'Every' },
  { id: 'after', label: 'After' },
  { id: 'before', label: 'Before' },
]

/**
 * Schedule one action: after a delay, at a clock time (once or every day), or every interval. The laptop runs it,
 * so it happens even while the phone is locked or away — Face ID approves exactly this schedule.
 */
export function ScheduleSheet({ label, action, initial, onDone, onCancel }: {
  label: string; action: ScheduleAction; initial?: ScheduleSpec; onDone: (message: string) => void; onCancel: () => void
}) {
  // A trigger written in the workflow JSON fills the form in; it's still approved here.
  const secs = initial && initial.kind !== 'at' ? initial.seconds ?? 0 : null
  const part = (n: number) => (n ? String(n) : '')
  const [mode, setMode] = useState<Mode>(initial?.kind ?? 'delay')
  const [h, setH] = useState(secs !== null ? part(Math.floor(secs / 3600)) : '')
  const [m, setM] = useState(secs !== null ? part(Math.floor((secs % 3600) / 60)) : '5')
  const [s, setS] = useState(secs !== null ? part(secs % 60) : '')
  const [time, setTime] = useState(initial?.kind === 'at' ? initial.time : '')
  // At: no days = once. Every: all days unless limited.
  const all = [0, 1, 2, 3, 4, 5, 6]
  const [atDays, setAtDays] = useState<number[]>(initial?.kind === 'at' ? (initial.days?.length ? initial.days : initial.daily ? all : []) : [])
  const [everyDays, setEveryDays] = useState<number[]>(initial?.kind === 'every' && initial.days?.length ? initial.days : all)
  // After / before another schedule (r10).
  const others = useSchedules(true).data ?? []
  const [other, setOther] = useState(initial && isChained(initial) ? initial.scheduleId : '')
  const [onlyIfOk, setOnlyIfOk] = useState(initial?.kind === 'after' && initial.onlyIfOk === true)
  const nameOf = (id: string) => others.find((x) => x.id === id)?.label
  const [wake, setWake] = useState(initial?.wake === true)
  const [retry, setRetry] = useState(initial?.retry === true)
  const wakeNote = wakeWarning(useWakePolicy(wake).data)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const setsText = action.kind === 'control' && action.action === 'set-value'
  const [text, setText] = useState(action.kind === 'control' ? action.value ?? '' : '')
  // Keyboard and mouse actions are edited here; their label follows what they do (never the typed text).
  const [input, setInput] = useState<InputScheduleAction | null>(isInputAction(action) ? action : null)
  const title = input ? inputLabel(input) : label
  const what = input ? inputProblem(input) : null
  const trigger = buildTrigger(mode, h, m, s, time, mode === 'at' ? atDays : everyDays, { scheduleId: other, onlyIfOk })
  const problem = what ?? (typeof trigger === 'string' ? trigger : null)

  async function save() {
    if (typeof trigger === 'string' || what) return
    setBusy(true)
    setError('')
    try {
      const final = input ?? (setsText && action.kind === 'control' ? { ...action, value: text } : action)
      await createSchedule(title, trigger, final, { wake, retry })
      onDone(trigger.kind === 'every' ? `Scheduled every ${duration(trigger.seconds)}.` : isChained(trigger) ? `Scheduled: ${describeTrigger(trigger, nameOf)}.` : 'Scheduled.')
    } catch (e) {
      setError(e instanceof Error && e.name === 'NotAllowedError' ? platform.cancelled
        : (e as { code?: string }).code === 'no-such-schedule' ? 'That schedule was deleted. Pick another.' : 'Couldn’t schedule that. Try again.')
      setBusy(false)
    }
  }

  const field = 'min-h-11 w-full rounded-xl bg-surface px-3 text-center text-[17px] tabular-nums'
  return (
    <Sheet labelledBy="schedule-title" onDismiss={onCancel}>
      <h2 id="schedule-title" className="text-center text-lg font-semibold">Schedule</h2>
      <p className="mt-1 mb-4 text-center text-[15px] text-muted [overflow-wrap:anywhere]">{title}</p>

      {input && <InputActionEditor action={input} onChange={setInput} />}

      {setsText && (
        <label className="mb-4 block text-xs text-muted">
          Text to set
          <textarea
            value={text}
            onChange={(e) => setText(e.target.value)}
            rows={2}
            aria-label="Text to set"
            className="mt-1 w-full resize-none rounded-xl bg-surface px-3 py-2 text-[16px] text-ink"
          />
        </label>
      )}

      <div role="tablist" aria-label="When" className="mb-4 grid grid-cols-5 gap-1 rounded-xl bg-surface p-1">
        {modes.map((x) => (
          <button
            key={x.id}
            type="button"
            role="tab"
            aria-selected={mode === x.id}
            onClick={() => setMode(x.id)}
            className={`min-h-9 rounded-lg text-[14px] font-medium transition-colors ${mode === x.id ? 'bg-card shadow-sm' : 'text-muted'}`}
          >
            {x.label}
          </button>
        ))}
      </div>

      {mode === 'at' ? (
        <div className="space-y-3">
          <input type="time" step={1} value={time} onChange={(e) => setTime(e.target.value)} aria-label="Time on the laptop" className={field} />
          <DayPicker days={atDays} onChange={setAtDays} emptyText="Once — pick days to repeat it." />
          <p className="px-1 text-xs text-muted">Laptop time. If it’s already past for today, the next chosen day.</p>
        </div>
      ) : (
        <div>
          {(mode === 'after' || mode === 'before') && (
            <div className="mb-3 space-y-3">
              <label className="block px-1 text-xs text-muted">
                {mode === 'after' ? 'After each run of' : 'Before each run of'}
                <select
                  value={other}
                  onChange={(e) => setOther(e.target.value)}
                  aria-label="The other schedule"
                  className="mt-1 min-h-11 w-full rounded-xl bg-surface px-3 text-[16px] text-ink"
                >
                  <option value="">{others.length ? 'Choose a schedule…' : 'Nothing scheduled yet'}</option>
                  {others.map((x) => <option key={x.id} value={x.id}>{x.label} — {describeTrigger(x.trigger, nameOf)}</option>)}
                </select>
              </label>
              {mode === 'after' && (
                <label className="flex items-center gap-3 px-1">
                  <span className="flex-1">
                    <span className="block text-[16px]">Only if it worked</span>
                    <span className="block text-xs text-muted">Skips this when that run failed.</span>
                  </span>
                  <Switch label="Only if it worked" checked={onlyIfOk} onChange={setOnlyIfOk} />
                </label>
              )}
              <p className="px-1 text-xs text-muted">{mode === 'after' ? 'How long after it ends (0 = straight away):' : 'How long before:'}</p>
            </div>
          )}
          <div className="grid grid-cols-3 gap-2">
            {[
              { name: 'Hours', value: h, set: setH },
              { name: 'Minutes', value: m, set: setM },
              { name: 'Seconds', value: s, set: setS },
            ].map((f) => (
              <label key={f.name} className="text-center text-xs text-muted">
                <input
                  inputMode="numeric"
                  pattern="[0-9]*"
                  value={f.value}
                  onChange={(e) => f.set(e.target.value.replace(/\D/g, '').slice(0, 6))}
                  aria-label={f.name}
                  placeholder="0"
                  className={`${field} mb-1 text-ink`}
                />
                {f.name}
              </label>
            ))}
          </div>
          <p className="mt-2 px-1 text-xs text-muted">
            {mode === 'every' ? 'Repeats until you pause or delete it.'
              : mode === 'after' ? 'Runs every time the other schedule has run — a workflow once it has finished.'
                : mode === 'before' ? 'Runs ahead of every run of the other schedule, when that run is known at least this far ahead.'
                  : 'Runs once.'}
          </p>
          {mode === 'every' && <div className="mt-3"><DayPicker days={everyDays} onChange={setEveryDays} emptyText="Pick at least one day." /></div>}
        </div>
      )}

      <div className="mt-4 space-y-3 rounded-xl bg-surface px-3 py-3">
        <label className="flex items-center gap-3">
          <span className="flex-1">
            <span className="block text-[16px]">Wake the laptop for this</span>
            <span className="block text-xs text-muted">If it’s asleep, Windows wakes it a minute before.</span>
          </span>
          <Switch label="Wake the laptop for this" checked={wake} onChange={setWake} />
        </label>
        {wake && wakeNote && <p className="text-xs text-danger">{wakeNote}</p>}
        <label className="flex items-center gap-3">
          <span className="flex-1">
            <span className="block text-[16px]">Keep retrying until it works</span>
            <span className="block text-xs text-muted">Runs late if the laptop was off, and tries again every minute after a failure — up to the next run, or 24 h.</span>
          </span>
          <Switch label="Keep retrying until it works" checked={retry} onChange={setRetry} />
        </label>
      </div>

      {(error || problem) && (
        <p role="status" className={`mt-3 text-center text-sm ${error ? 'text-danger' : 'text-muted'}`}>{error || problem}</p>
      )}

      <div className="mt-5 space-y-2.5">
        <Button disabled={busy || problem !== null} onClick={() => void save()}>{busy ? `Waiting for ${platform.unlock}…` : `Schedule with ${platform.unlock}`}</Button>
        <Button variant="secondary" className="border-transparent" onClick={onCancel}>Cancel</Button>
      </div>
      <p className="mt-3 text-center text-xs text-muted">The laptop runs it, even while your {platform.phone} is locked or away.</p>
    </Sheet>
  )
}
