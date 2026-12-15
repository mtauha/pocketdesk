import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useState, type ReactNode } from 'react'
import { BridgeError, call } from '../lib/bridge'
import { Switch } from '../ui/Switch'
import { isProblem } from './activity'
import type { AppView, AuditEntry, Capabilities, CheckResult, FolderMode, FolderView, OverviewView, RunningAppView } from './types'
import { LAPTOP_UNLOCK } from '../lib/platform'

type Section = 'overview' | 'apps' | 'folders' | 'capabilities' | 'export' | 'activity' | 'setup'

const sections: { id: Section; label: string }[] = [
  { id: 'overview', label: 'Overview' },
  { id: 'apps', label: 'Apps' },
  { id: 'folders', label: 'Folders' },
  { id: 'capabilities', label: 'Capabilities' },
  { id: 'export', label: 'Workflow export' },
  { id: 'activity', label: 'Activity' },
  { id: 'setup', label: 'Setup' },
]

/** Laptop settings (SPEC › allowlist). Nothing is visible to the phone until it's allowed here. */
export function DesktopApp() {
  const [section, setSection] = useState<Section>('overview')
  return (
    <div className="flex min-h-[calc(100vh-32px)] gap-6 overflow-x-hidden">
      <nav className="sticky top-4 w-44 shrink-0 self-start" aria-label="Settings">
        <p className="mb-4 px-3 text-2xl font-semibold tracking-tight">Connector</p>
        <ul className="space-y-1">
          {sections.map((s) => (
            <li key={s.id}>
              <button
                type="button"
                aria-current={section === s.id ? 'page' : undefined}
                onClick={() => setSection(s.id)}
                className={`w-full rounded-lg px-3 py-2 text-left transition-colors ${section === s.id ? 'bg-card font-medium' : 'text-muted hover:bg-card/60 hover:text-ink'}`}
              >
                {s.label}
              </button>
            </li>
          ))}
        </ul>
      </nav>
      <main className="min-w-0 flex-1 pb-8">
        {section === 'overview' && <Overview />}
        {section === 'apps' && <Apps />}
        {section === 'folders' && <Folders />}
        {section === 'capabilities' && <CapabilitiesSection />}
        {section === 'export' && <WorkflowExport />}
        {section === 'activity' && <Activity />}
        {section === 'setup' && <Setup />}
      </main>
    </div>
  )
}

// ---- shared bits -----------------------------------------------------------------------------------------

function Heading({ title, subtitle, action }: { title: string; subtitle?: string; action?: ReactNode }) {
  return (
    <header className="mb-4 flex items-start justify-between gap-6">
      <div className="min-w-0">
        <h1 className="text-2xl font-semibold tracking-tight">{title}</h1>
        {subtitle && <p className="mt-1 max-w-prose text-muted">{subtitle}</p>}
      </div>
      {action && <div className="flex shrink-0 gap-2 pt-1">{action}</div>}
    </header>
  )
}

function Card({ children }: { children: ReactNode }) {
  return <section className="mb-4 rounded-2xl bg-card p-4">{children}</section>
}

function SmallButton({ children, onClick, variant = 'secondary', disabled }: { children: ReactNode; onClick: () => void; variant?: 'primary' | 'secondary' | 'danger'; disabled?: boolean }) {
  const style = {
    primary: 'bg-accent text-white hover:brightness-110 active:brightness-95',
    secondary: 'border border-muted/40 hover:border-muted/70 hover:bg-muted/15 active:bg-muted/25',
    danger: 'border border-danger/70 text-danger hover:border-danger hover:bg-danger/10 active:bg-danger/20',
  }[variant]
  return (
    <button
      type="button"
      onClick={onClick}
      disabled={disabled}
      className={`shrink-0 rounded-lg px-3.5 py-1.5 text-sm font-medium whitespace-nowrap transition-colors disabled:opacity-40 ${style}`}
    >
      {children}
    </button>
  )
}

function Empty({ children }: { children: ReactNode }) {
  return <p className="py-2 text-muted">{children}</p>
}

function ErrorText({ error }: { error: unknown }) {
  if (!error) return null
  return <p className="mt-2 text-sm text-danger">{error instanceof BridgeError || error instanceof Error ? error.message : String(error)}</p>
}

function useBridge<T>(key: string, method: string, params?: unknown) {
  return useQuery({ queryKey: [key], queryFn: () => call<T>(method, params) })
}

function useAction<P = void, R = unknown>(method: string, invalidate: string[]) {
  const client = useQueryClient()
  return useMutation({
    mutationFn: (params: P) => call<R>(method, params),
    onSettled: () => invalidate.forEach((key) => void client.invalidateQueries({ queryKey: [key] })),
  })
}

// ---- sections --------------------------------------------------------------------------------------------

function Overview() {
  const overview = useBridge<OverviewView>('overview', 'overview')
  const pause = useAction<{ paused: boolean }>('remote.setPaused', ['overview'])
  const pair = useAction('phone.pair', [])
  const end = useAction('phone.endSessions', ['overview'])
  const revoke = useAction('phone.revoke', ['overview'])
  const o = overview.data
  return (
    <>
      <Heading title="Overview" subtitle={o?.publicHost ? `Reachable from your phone at https://${o.publicHost}` : undefined} />
      <Card>
        <div className="flex items-center justify-between gap-4">
          <div>
            <p className="font-medium">Remote access</p>
            <p className="text-sm text-muted">{o?.remotePaused ? 'Paused — your phone can only see status.' : 'On'}</p>
          </div>
          {o && <Switch label="Remote access" checked={!o.remotePaused} onChange={(on) => pause.mutate({ paused: !on })} />}
        </div>
      </Card>
      <Card>
        <p className="font-medium">Phone</p>
        {o?.phone.device ? (
          <p className="mt-1 text-muted">
            {o.phone.device} · paired {new Date(o.phone.pairedAt!).toLocaleString()} · {o.phone.activeSessions === 1 ? '1 active session' : `${o.phone.activeSessions} active sessions`}
          </p>
        ) : (
          <p className="mt-1 text-muted">No phone paired yet.</p>
        )}
        <div className="mt-3 flex flex-wrap gap-2">
          <SmallButton variant="primary" onClick={() => pair.mutate()}>{o?.phone.device ? 'Pair a new phone…' : 'Pair phone…'}</SmallButton>
          {o?.phone.device && <SmallButton onClick={() => end.mutate()}>End all sessions</SmallButton>}
          {o?.phone.device && <SmallButton variant="danger" onClick={() => revoke.mutate()}>Revoke phone…</SmallButton>}
        </div>
      </Card>
      {o && <p className="text-sm text-muted">Tailscale account: {o.owner ?? 'not detected'} · Agent v{o.agentVersion}</p>}
      <ErrorText error={overview.error ?? pause.error ?? pair.error ?? end.error ?? revoke.error} />
    </>
  )
}

function Apps() {
  const allowed = useBridge<AppView[]>('apps', 'apps.list')
  const running = useBridge<RunningAppView[]>('running', 'apps.running')
  const add = useAction<{ key: string }>('apps.add', ['apps', 'running'])
  const addFile = useAction('apps.addFromFile', ['apps', 'running'])
  const update = useAction<{ id: string; sensitive: boolean }>('apps.update', ['apps'])
  const remove = useAction<{ id: string }>('apps.remove', ['apps', 'running'])
  const candidates = running.data?.filter((r) => !r.allowed) ?? []
  return (
    <>
      <Heading title="Apps" subtitle={`Only these apps appear on your phone. Sensitive apps ask for ${LAPTOP_UNLOCK} before they open.`} />
      <Card>
        {allowed.isPending && <Empty>Loading…</Empty>}
        {allowed.data?.length === 0 && <Empty>No apps allowed yet. Add one below.</Empty>}
        <ul className="divide-y divide-muted/20">
          {allowed.data?.map((app) => (
            <li key={app.id} className="flex items-center gap-4 py-3">
              <span className={`h-2 w-2 shrink-0 rounded-full ${app.running ? 'bg-ok' : 'bg-muted/40'}`} title={app.running ? 'Running' : 'Not running'} />
              <div className="min-w-0 flex-1">
                <p className="font-medium">{app.name}</p>
                <p className="truncate text-sm text-muted" title={app.detail}>{app.detail}</p>
              </div>
              <label className="flex items-center gap-2 text-sm text-muted">
                Sensitive
                <Switch label={`Require ${LAPTOP_UNLOCK} for ${app.name}`} checked={app.sensitive} onChange={(sensitive) => update.mutate({ id: app.id, sensitive })} />
              </label>
              <SmallButton variant="danger" onClick={() => remove.mutate({ id: app.id })}>Remove</SmallButton>
            </li>
          ))}
        </ul>
      </Card>
      <Heading
        title="Add an app"
        subtitle="Apps with a window open right now."
        action={
          <>
            <SmallButton onClick={() => void running.refetch()}>Refresh</SmallButton>
            <SmallButton onClick={() => addFile.mutate()}>Choose an app file…</SmallButton>
          </>
        }
      />
      <Card>
        {running.isPending && <Empty>Looking for open apps…</Empty>}
        {running.data && candidates.length === 0 && <Empty>Every open app is already allowed.</Empty>}
        <ul className="divide-y divide-muted/20">
          {candidates.map((app) => (
            <li key={app.key} className="flex items-center gap-4 py-3">
              <div className="min-w-0 flex-1">
                <p className="font-medium">{app.name}</p>
                <p className="truncate text-sm text-muted" title={app.windows.join(' · ')}>{app.windows.join(' · ')}</p>
              </div>
              <SmallButton variant="primary" onClick={() => add.mutate({ key: app.key })}>Allow</SmallButton>
            </li>
          ))}
        </ul>
      </Card>
      <ErrorText error={allowed.error ?? running.error ?? add.error ?? addFile.error ?? update.error ?? remove.error} />
    </>
  )
}

function Folders() {
  const folders = useBridge<FolderView[]>('folders', 'folders.list')
  const add = useAction<{ mode: FolderMode }>('folders.add', ['folders'])
  const setMode = useAction<{ id: string; mode: FolderMode }>('folders.setMode', ['folders'])
  const remove = useAction<{ id: string }>('folders.remove', ['folders'])
  return (
    <>
      <Heading
        title="Folders"
        subtitle={`Your phone can browse and download from these folders. Uploads and deletes need read & write, and always ask for ${LAPTOP_UNLOCK}.`}
        action={<SmallButton variant="primary" onClick={() => add.mutate({ mode: 'read' })}>Add folder…</SmallButton>}
      />
      <Card>
        {folders.data?.length === 0 && <Empty>No folders allowed yet.</Empty>}
        <ul className="divide-y divide-muted/20">
          {folders.data?.map((f) => (
            <li key={f.id} className="flex items-center gap-4 py-3">
              <div className="min-w-0 flex-1">
                <p className="truncate font-medium" title={f.path}>{f.path}</p>
                {!f.exists && <p className="text-sm text-danger">This folder no longer exists.</p>}
              </div>
              <select
                aria-label={`Access to ${f.path}`}
                value={f.mode}
                onChange={(e) => setMode.mutate({ id: f.id, mode: e.target.value as FolderMode })}
                className="rounded-lg border border-muted/40 bg-card px-2 py-1.5 text-sm transition-colors hover:border-muted/70"
              >
                <option value="read">Read only</option>
                <option value="read-write">Read &amp; write</option>
              </select>
              <SmallButton variant="danger" onClick={() => remove.mutate({ id: f.id })}>Remove</SmallButton>
            </li>
          ))}
        </ul>
      </Card>
      <ErrorText error={folders.error ?? add.error ?? setMode.error ?? remove.error} />
    </>
  )
}

const capabilityInfo: { name: string; label: string; note: string }[] = [
  { name: 'lock', label: 'Lock', note: 'Lock the laptop from your phone.' },
  { name: 'sleep', label: 'Sleep', note: 'You lose remote access until someone wakes the laptop.' },
  { name: 'keep-awake', label: 'Keep awake', note: 'Stop the laptop from sleeping or turning its display off.' },
  { name: 'shutdown-restart', label: 'Shut down & restart', note: `Asks for ${LAPTOP_UNLOCK} every time. Access returns only after you sign in on the laptop.` },
  { name: 'clipboard-read', label: 'Read clipboard', note: `Asks for ${LAPTOP_UNLOCK} every time — the clipboard can hold passwords.` },
  { name: 'clipboard-write', label: 'Send to clipboard', note: 'Put text from your phone on the laptop clipboard.' },
  { name: 'schedules', label: 'Schedules', note: `Your phone can set actions to run later or repeatedly. The laptop runs them even while the phone is away; each needs ${LAPTOP_UNLOCK} when it’s set, and still needs its own permission here.` },
  { name: 'schedule-reminders', label: 'Schedule reminders', note: 'A notification on your phone about 15 seconds before a schedule runs, even when Connector is closed. Sent through the phone’s push service — Apple’s or Google’s (encrypted; the lock screen shows the schedule’s name and time). Turn it on on the phone too.' },
  { name: 'remote-input', label: 'Mouse & keyboard', note: `Your phone becomes a trackpad and keyboard for this laptop — full control of whatever is on screen. Asks for ${LAPTOP_UNLOCK} each time it starts; the tray shows when it’s on.` },
]

function CapabilitiesSection() {
  const caps = useBridge<Capabilities>('capabilities', 'capabilities.list')
  const set = useAction<{ name: string; allowed: boolean }>('capabilities.set', ['capabilities'])
  return (
    <>
      <Heading title="Capabilities" subtitle="System actions your phone may use. All off until you turn them on." />
      <Card>
        <ul className="divide-y divide-muted/20">
          {capabilityInfo.map((c) => (
            <li key={c.name} className="flex items-center gap-4 py-3">
              <div className="flex-1">
                <p className="font-medium">{c.label}</p>
                <p className="text-sm text-muted">{c.note}</p>
              </div>
              {caps.data && <Switch label={c.label} checked={caps.data[c.name] ?? false} onChange={(allowed) => set.mutate({ name: c.name, allowed })} />}
            </li>
          ))}
        </ul>
      </Card>
      <ErrorText error={caps.error ?? set.error} />
    </>
  )
}

/** Everything needed to write workflow JSON elsewhere (e.g. a Claude project): apps, their controls, what's allowed. */
function WorkflowExport() {
  const [includeText, setIncludeText] = useState(false)
  const [json, setJson] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<unknown>(null)
  const [copied, setCopied] = useState(false)

  async function build() {
    setBusy(true)
    setError(null)
    setCopied(false)
    try {
      setJson(await call<string>('workflows.export', { includeTypedText: includeText }))
    } catch (e) {
      setError(e)
    } finally {
      setBusy(false)
    }
  }

  function save() {
    const url = URL.createObjectURL(new Blob([json], { type: 'application/json' }))
    const a = document.createElement('a')
    a.href = url
    a.download = 'connector-workflow-context.json'
    a.click()
    setTimeout(() => URL.revokeObjectURL(url), 1000)
  }

  return (
    <>
      <Heading
        title="Workflow export"
        subtitle="A JSON file describing this laptop for writing workflows elsewhere — for example in a Claude project: allowed apps and the controls on their open windows, what’s switched on, saved workflows and schedules, key names and limits. Paste the result into the phone’s JSON editor."
        action={<SmallButton variant="primary" disabled={busy} onClick={() => void build()}>{busy ? 'Reading windows…' : json ? 'Export again' : 'Export'}</SmallButton>}
      />
      <Card>
        <label className="flex items-center gap-4">
          <div className="flex-1">
            <p className="font-medium">Include text typed by steps</p>
            <p className="text-sm text-muted">Off: text that workflows type or fill in shows as “&lt;hidden&gt;”. Control values, window contents and sensitive apps’ controls are never exported.</p>
          </div>
          <Switch label="Include text typed by steps" checked={includeText} onChange={setIncludeText} />
        </label>
        <p className="mt-3 text-sm text-muted">Open the apps you want to automate first — only controls on open windows can be listed.</p>
      </Card>
      {json && (
        <Card>
          <div className="mb-2 flex items-center justify-between gap-2">
            <p className="text-sm text-muted">{(json.length / 1024).toFixed(1)} KB</p>
            <div className="flex gap-2">
              <SmallButton onClick={() => void navigator.clipboard.writeText(json).then(() => setCopied(true))}>{copied ? 'Copied' : 'Copy'}</SmallButton>
              <SmallButton onClick={save}>Save file…</SmallButton>
            </div>
          </div>
          <textarea readOnly value={json} rows={18} aria-label="Exported JSON" className="w-full rounded-lg bg-surface p-3 font-mono text-xs" />
        </Card>
      )}
      <ErrorText error={error} />
    </>
  )
}

function Activity() {
  const activity = useBridge<AuditEntry[]>('activity', 'activity.recent', { limit: 200 })
  return (
    <>
      <Heading title="Activity" subtitle="Everything done remotely or in these settings, newest first. Kept for 30 days." action={<SmallButton onClick={() => void activity.refetch()}>Refresh</SmallButton>} />
      <Card>
        {activity.data?.length === 0 && <Empty>Nothing yet.</Empty>}
        <ul className="divide-y divide-muted/20">
          {activity.data?.map((e, i) => (
            <li key={`${e.timestamp}-${i}`} className="grid grid-cols-[minmax(0,1fr)_auto] gap-x-4 py-2.5 text-sm">
              <p className="font-medium">{e.action}</p>
              <time className="text-right whitespace-nowrap text-muted" dateTime={e.timestamp}>{new Date(e.timestamp).toLocaleString()}</time>
              <p className="text-muted [overflow-wrap:anywhere]">{e.target ?? ''}</p>
              <p className={`text-right ${isProblem(e) ? 'text-danger' : 'text-muted'}`}>{e.result}</p>
            </li>
          ))}
        </ul>
      </Card>
      <ErrorText error={activity.error} />
    </>
  )
}

function Setup() {
  const checks = useBridge<CheckResult[]>('setup', 'setup.checks')
  const failing = checks.data?.filter((c) => c.status === 'fail').length ?? 0
  return (
    <>
      <Heading
        title="Setup"
        subtitle={checks.data ? (failing === 0 ? 'Everything is set up.' : `${failing} thing${failing === 1 ? '' : 's'} to fix. Nothing is changed automatically.`) : 'Checking…'}
        action={<SmallButton onClick={() => void checks.refetch()}>Check again</SmallButton>}
      />
      <Card>
        <ul className="divide-y divide-muted/20">
          {checks.data?.map((c) => (
            <li key={c.id} className="py-3">
              <p className="font-medium">
                <span className={c.status === 'pass' ? 'text-ok' : c.status === 'fail' ? 'text-danger' : 'text-muted'} aria-hidden>
                  {c.status === 'pass' ? '✓' : c.status === 'fail' ? '✗' : '?'}
                </span>{' '}
                {c.title}
              </p>
              <p className="text-sm text-muted">{c.detail}</p>
              {c.status !== 'pass' && c.fix && (
                <div className="mt-2 flex items-start gap-2">
                  <code className="flex-1 rounded-lg bg-surface p-2 text-xs break-all">{c.fix}</code>
                  <SmallButton onClick={() => void navigator.clipboard.writeText(c.fix!)}>Copy</SmallButton>
                </div>
              )}
            </li>
          ))}
        </ul>
      </Card>
      <ErrorText error={checks.error} />
    </>
  )
}
