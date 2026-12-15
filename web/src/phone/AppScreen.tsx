import { useQueryClient } from '@tanstack/react-query'
import { useMemo, useState, type ReactNode } from 'react'
import { ApiError } from '../lib/api/client'
import { useApp } from '../lib/api/phone'
import { focusWindow, launchApp, unlockApp, useAct, useSnapshot, type Control, type ControlAction } from '../lib/api/windows'
import type { ScheduleAction } from '../lib/api/schedules'
import { useSystem } from '../lib/api/phone'
import { Button } from '../ui/Button'
import { Sheet } from '../ui/Sheet'
import { Switch } from '../ui/Switch'
import { ScheduleSheet } from './ScheduleSheet'
import { scheduleFor } from './schedule-logic'
import { buildScreen } from './screen-layout'
import { ScreenView } from './ScreenView'
import { ScreenHeader } from './ScreenHeader'
import { platform } from '../lib/platform'

type Notice = { tone: 'ok' | 'warn'; text: string } | null

/** One allowed app: its window laid out as it reads on screen, or as a list of controls (SPEC › windows). */
export function AppDetailScreen({ id }: { id: string }) {
  const client = useQueryClient()
  const app = useApp(id)
  const [chosen, setChosen] = useState<string>()
  const windows = app.data?.windows ?? []
  const windowId = chosen && windows.some((w) => w.id === chosen) ? chosen : windows[0]?.id
  const snapshot = useSnapshot(id, windowId, true)
  const [busy, setBusy] = useState('')
  const [notice, setNotice] = useState<Notice>(null)
  const [filter, setFilter] = useState('')
  const [view, setView] = useState<'screen' | 'list'>('screen')
  const [opened, setOpened] = useState<string | null>(null)
  const canSchedule = useSystem().data?.capabilities.schedules === true
  const [scheduling, setScheduling] = useState(false)
  const [toSchedule, setToSchedule] = useState<{ label: string; action: ScheduleAction } | null>(null)

  const layout = useMemo(() => (snapshot.data ? buildScreen(snapshot.data) : null), [snapshot.data])
  // The sheet follows the live snapshot, so a toggle or value updates while it's open.
  const openedControl = opened ? snapshot.data?.controls.find((c) => c.controlId === opened) : undefined

  const faceIdRequired = snapshot.error instanceof ApiError && snapshot.error.code === 'face-id-required'
  const refreshAll = () => void client.invalidateQueries({ queryKey: ['apps'] })

  async function run(label: string, work: () => Promise<void>) {
    setBusy(label)
    setNotice(null)
    try {
      await work()
    } catch (e) {
      setNotice({ tone: 'warn', text: e instanceof Error && e.name === 'NotAllowedError' ? platform.cancelled : 'That didn’t work. Try again.' })
    } finally {
      setBusy('')
    }
  }

  return (
    <>
      <ScreenHeader title={app.data?.name ?? 'App'} back={{ label: 'Apps', path: '/apps' }} />
      {app.isPending && <p className="text-muted">Loading…</p>}
      {app.isError && <p className="text-danger">This app isn't available.</p>}

      {app.data && !app.data.running && (
        <Card>
          <p className="mb-3 text-muted">{app.data.name} isn't running on the laptop.</p>
          <Button disabled={busy !== ''} onClick={() => run('launch', async () => { await launchApp(id); setTimeout(refreshAll, 2500) })}>
            {busy === 'launch' ? 'Opening…' : 'Open on laptop'}
          </Button>
        </Card>
      )}

      {windows.length > 1 && (
        <div className="mb-4 flex gap-2 overflow-x-auto pb-1" role="tablist" aria-label="Windows">
          {windows.map((w) => (
            <button
              key={w.id}
              type="button"
              role="tab"
              aria-selected={w.id === windowId}
              onClick={() => setChosen(w.id)}
              className={`max-w-56 shrink-0 truncate rounded-full px-3 py-1.5 text-sm transition-colors ${w.id === windowId ? 'bg-accent text-white' : 'bg-card text-muted hover:text-ink'}`}
            >
              {w.title}
            </button>
          ))}
        </div>
      )}

      {faceIdRequired && (
        <Card>
          <p className="mb-3 text-muted">{app.data?.name} is protected. Unlock it with {platform.unlock} to see and use its controls.</p>
          <Button disabled={busy !== ''} onClick={() => run('unlock', async () => { await unlockApp(id); await snapshot.refetch() })}>
            {busy === 'unlock' ? `Waiting for ${platform.unlock}…` : `Unlock with ${platform.unlock}`}
          </Button>
        </Card>
      )}

      {snapshot.isError && !faceIdRequired && app.data?.running && <p className="mb-4 text-danger">Couldn't read this window.</p>}

      {snapshot.data?.frameOnly && (
        <Card>
          <p className="mb-3 text-muted">This app isn't showing its controls right now. Bringing it to the front on the laptop usually fixes that.</p>
          <Button variant="secondary" disabled={busy !== ''} onClick={() => run('focus', async () => { await focusWindow(id, windowId!); await snapshot.refetch() })}>
            {busy === 'focus' ? 'Bringing to front…' : 'Bring to front on laptop'}
          </Button>
        </Card>
      )}

      {notice && !opened && (
        <p role="status" className={`mb-4 rounded-xl px-4 py-2.5 text-sm ${notice.tone === 'ok' ? 'bg-ok/15 text-ok' : 'bg-danger/15 text-danger'}`}>{notice.text}</p>
      )}

      {snapshot.data && !snapshot.data.frameOnly && windowId && (
        <>
          <Section
            title={view === 'screen' ? 'On screen' : 'Controls'}
            action={(
              <div className="flex items-center gap-1.5">
                <div role="tablist" aria-label="View" className="flex rounded-full bg-muted/15 p-0.5">
                  {(['screen', 'list'] as const).map((v) => (
                    <button key={v} type="button" role="tab" aria-selected={view === v} onClick={() => setView(v)} className={`rounded-full px-2.5 py-0.5 text-xs font-semibold ${view === v ? 'bg-card text-ink shadow-sm' : 'text-muted'}`}>
                      {v === 'screen' ? 'Screen' : 'List'}
                    </button>
                  ))}
                </div>
                {canSchedule && (
              <button type="button" aria-pressed={scheduling} onClick={() => setScheduling(!scheduling)} className={`rounded-full px-3 py-1 text-xs font-semibold ${scheduling ? 'bg-accent text-white' : 'bg-accent/15 text-accent'}`}>
                {scheduling ? 'Done' : 'Schedule'}
              </button>
                )}
              </div>
            )}
          >
            {scheduling && <p className="border-b border-muted/15 px-4 py-2.5 text-sm text-muted">Tap the control you want to schedule.</p>}
            {view === 'screen' && (
              <ScreenView
                view={layout}
                picking={scheduling}
                onControl={(c) => (scheduling ? setToSchedule(scheduleFor(c, id, app.data?.name ?? 'the app')) : setOpened(c.controlId))}
              />
            )}
            {view === 'list' && snapshot.data.controls.length > 12 && (
              <div className="border-b border-muted/15 px-4 py-2">
                <input
                  type="search"
                  value={filter}
                  onChange={(e) => setFilter(e.target.value)}
                  placeholder="Filter controls"
                  aria-label="Filter controls"
                  className="min-h-10 w-full rounded-lg bg-surface px-3 text-[16px]"
                />
              </div>
            )}
            {view === 'list' && snapshot.data.controls
              .filter((c) => !filter || c.name.toLowerCase().includes(filter.toLowerCase()))
              .map((c) => (
                scheduling ? (
                  <button
                    key={`${c.controlId}-${c.ancestorPath}-${c.name}`}
                    type="button"
                    onClick={() => setToSchedule(scheduleFor(c, id, app.data?.name ?? 'the app'))}
                    className="flex min-h-13 w-full items-center gap-3 border-b border-muted/15 px-4 py-2.5 text-left transition-colors last:border-b-0 hover:bg-muted/10 active:bg-muted/20"
                  >
                    <div className="min-w-0 flex-1">
                      <p className="text-[16px] [overflow-wrap:anywhere]">{c.name}</p>
                      <p className="text-xs text-muted">{c.type}</p>
                    </div>
                    <span className="text-sm text-accent">Schedule…</span>
                  </button>
                ) : <ControlRow
                  key={`${c.controlId}-${c.ancestorPath}-${c.name}`}
                  control={c}
                  appId={id}
                  windowId={windowId}
                  busy={busy === c.controlId}
                  onStart={() => { setBusy(c.controlId); setNotice(null) }}
                  onDone={(n) => { setBusy(''); setNotice(n) }}
                />
              ))}
            {view === 'list' && snapshot.data.controls.length === 0 && <p className="px-4 py-4 text-muted">No controls on screen.</p>}
          </Section>
        </>
      )}

      {opened && windowId && (
        <Sheet labelledBy="control-title" onDismiss={() => setOpened(null)}>
          <h2 id="control-title" className="mb-3 text-center text-lg font-semibold [overflow-wrap:anywhere]">{openedControl?.name ?? 'Control'}</h2>
          {openedControl ? (
            <div className="overflow-hidden rounded-2xl bg-surface">
              <ControlRow
                control={openedControl}
                appId={id}
                windowId={windowId}
                busy={busy === openedControl.controlId}
                onStart={() => { setBusy(openedControl.controlId); setNotice(null) }}
                onDone={(n) => { setBusy(''); setNotice(n); if (n?.tone === 'ok' && !openedControl.actions.includes('set-value') && !openedControl.actions.includes('toggle')) setOpened(null) }}
              />
            </div>
          ) : (
            <p className="py-4 text-center text-muted">It’s no longer on screen.</p>
          )}
          {notice && <p role="status" className={`mt-3 text-center text-sm ${notice.tone === 'ok' ? 'text-ok' : 'text-danger'}`}>{notice.text}</p>}
          <div className="mt-3 space-y-2.5">
            {canSchedule && openedControl && (
              <Button variant="secondary" onClick={() => { setToSchedule(scheduleFor(openedControl, id, app.data?.name ?? 'the app')); setOpened(null) }}>Schedule…</Button>
            )}
            <Button variant="secondary" className="border-transparent" onClick={() => setOpened(null)}>Close</Button>
          </div>
        </Sheet>
      )}

      {toSchedule && (
        <ScheduleSheet
          label={toSchedule.label}
          action={toSchedule.action}
          onCancel={() => setToSchedule(null)}
          onDone={(text) => { setToSchedule(null); setScheduling(false); setNotice({ tone: 'ok', text: `${text} See System → Schedules.` }) }}
        />
      )}
    </>
  )
}

function ControlRow({ control, appId, windowId, busy, onStart, onDone }: {
  control: Control; appId: string; windowId: string; busy: boolean; onStart: () => void; onDone: (n: Notice) => void
}) {
  const act = useAct(appId, windowId)
  const [text, setText] = useState(control.value ?? '')
  const disabled = !control.enabled || busy

  async function perform(action: ControlAction, value?: string) {
    onStart()
    const r = await act(control, action, value)
    onDone(
      r.ok
        ? { tone: 'ok', text: `Done: ${control.name}` }
        : r.reason === 'control-changed'
          ? { tone: 'warn', text: 'That changed on the laptop — refreshed. Check and try again.' }
          : r.reason === 'not-supported'
            ? { tone: 'warn', text: 'That control can’t do that right now.' }
            : { tone: 'warn', text: 'Couldn’t reach the laptop.' },
    )
  }

  const label = (
    <div className="min-w-0 flex-1">
      <p className="text-[16px] [overflow-wrap:anywhere]">{control.name}</p>
      <p className="text-xs text-muted">{busy ? 'Working…' : control.type}</p>
    </div>
  )
  const row = `flex min-h-13 w-full items-center gap-3 border-b border-muted/15 px-4 py-2.5 text-left last:border-b-0 ${control.enabled ? '' : 'opacity-40'}`

  if (control.actions.includes('set-value')) {
    return (
      <div className={`${row} flex-col items-stretch`}>
        {label}
        <div className="flex gap-2">
          <textarea
            value={text}
            onChange={(e) => setText(e.target.value)}
            rows={text.length > 60 ? 3 : 1}
            aria-label={control.name}
            disabled={disabled}
            className="min-h-10 flex-1 resize-none rounded-lg bg-surface px-3 py-2 text-[16px]"
          />
          <button type="button" disabled={disabled} onClick={() => perform('set-value', text)} className="shrink-0 rounded-lg bg-accent px-4 text-sm font-semibold text-white disabled:opacity-40">
            Set
          </button>
        </div>
      </div>
    )
  }
  if (control.actions.includes('toggle')) {
    return (
      <div className={row}>
        {label}
        <Switch label={control.name} checked={control.toggled ?? false} disabled={disabled} onChange={() => perform('toggle')} />
      </div>
    )
  }
  if (control.actions.includes('expand')) {
    return (
      <button type="button" disabled={disabled} className={`${row} transition-colors hover:bg-muted/10 active:bg-muted/20`} onClick={() => perform(control.expanded ? 'collapse' : 'expand')}>
        {label}
        <span className="text-sm text-accent">{control.expanded ? 'Collapse' : 'Expand'}</span>
      </button>
    )
  }
  const primary: ControlAction = control.actions.includes('invoke') ? 'invoke' : 'select'
  return (
    <button type="button" disabled={disabled} className={`${row} transition-colors hover:bg-muted/10 active:bg-muted/20`} onClick={() => perform(primary)}>
      {label}
      {control.selected ? <span className="text-accent" aria-label="Selected">✓</span> : <span className="text-sm text-accent">{primary === 'invoke' ? 'Press' : 'Select'}</span>}
    </button>
  )
}

function Section({ title, action, children }: { title: string; action?: ReactNode; children: ReactNode }) {
  return (
    <section className="mb-6">
      <div className="mb-1.5 flex items-center gap-2 px-4">
        <h2 className="flex-1 text-xs font-medium tracking-wide text-muted uppercase">{title}</h2>
        {action}
      </div>
      <div className="overflow-hidden rounded-2xl bg-card">{children}</div>
    </section>
  )
}

function Card({ children }: { children: ReactNode }) {
  return <section className="mb-4 rounded-2xl bg-card p-4">{children}</section>
}
