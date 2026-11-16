import type { ReactNode } from 'react'
import { useApp, useApps, useFolders, useSystem } from '../lib/api/phone'
import { navigate } from '../lib/router'
import { Button } from '../ui/Button'
import { ScreenHeader } from './ScreenHeader'

function Group({ children, footer }: { children: ReactNode; footer?: ReactNode }) {
  return (
    <section className="mb-6">
      <div className="overflow-hidden rounded-2xl bg-card">{children}</div>
      {footer && <p className="mt-2 px-4 text-sm text-muted">{footer}</p>}
    </section>
  )
}

function Row({ children, onClick, chevron }: { children: ReactNode; onClick?: () => void; chevron?: boolean }) {
  const content = (
    <>
      <div className="min-w-0 flex-1">{children}</div>
      {chevron && (
        <svg viewBox="0 0 24 24" className="h-5 w-5 shrink-0 text-muted/70" fill="none" stroke="currentColor" strokeWidth="2.2" aria-hidden>
          <path d="M9 5l7 7-7 7" strokeLinecap="round" strokeLinejoin="round" />
        </svg>
      )}
    </>
  )
  const className = 'flex min-h-14 w-full items-center gap-3 border-b border-muted/15 px-4 py-2.5 text-left last:border-b-0'
  return onClick ? (
    <button type="button" onClick={onClick} className={`${className} transition-colors hover:bg-muted/10 active:bg-muted/20`}>{content}</button>
  ) : (
    <div className={className}>{content}</div>
  )
}

function Badge({ children, tone = 'muted' }: { children: ReactNode; tone?: 'muted' | 'accent' | 'ok' }) {
  const style = { muted: 'bg-muted/15 text-muted', accent: 'bg-accent/15 text-accent', ok: 'bg-ok/15 text-ok' }[tone]
  return <span className={`rounded-full px-2 py-0.5 text-xs font-medium ${style}`}>{children}</span>
}

function State({ loading, error, empty, children }: { loading: boolean; error: unknown; empty: boolean; children: ReactNode }) {
  if (loading) return <p className="px-4 py-6 text-center text-muted">Loading…</p>
  if (error) return <p className="px-4 py-6 text-center text-danger">Couldn't reach your laptop.</p>
  if (empty) return <>{children}</>
  return null
}

// ---- Apps ------------------------------------------------------------------------------------------------

export function AppsScreen() {
  const apps = useApps()
  return (
    <>
      <ScreenHeader title="Apps" />
      <Group footer="Only apps you allow in Connector settings on the laptop appear here.">
        <State loading={apps.isPending} error={apps.error} empty={apps.data?.length === 0}>
          <p className="px-4 py-6 text-center text-muted">No apps allowed yet.</p>
        </State>
        {apps.data?.map((app) => (
          <Row key={app.id} chevron onClick={() => navigate(`/apps/${encodeURIComponent(app.id)}`)}>
            <div className="flex items-center gap-2">
              <span className={`h-2 w-2 shrink-0 rounded-full ${app.running ? 'bg-ok' : 'bg-muted/40'}`} />
              <p className="truncate text-[17px] font-medium">{app.name}</p>
              {app.sensitive && <Badge tone="accent">Face ID</Badge>}
            </div>
            <p className="mt-0.5 truncate text-sm text-muted">
              {app.running ? (app.windows.length === 1 ? app.windows[0]!.title : `${app.windows.length} windows`) : 'Not running'}
            </p>
          </Row>
        ))}
      </Group>
    </>
  )
}

export function AppDetailScreen({ id }: { id: string }) {
  const app = useApp(id)
  const name = app.data?.name ?? 'App'
  return (
    <>
      <ScreenHeader title={name} back={{ label: 'Apps', path: '/apps' }} />
      {app.isPending && <p className="text-muted">Loading…</p>}
      {app.isError && <p className="text-danger">This app isn't available.</p>}
      {app.data && (
        <>
          <Group footer={app.data.sensitive ? 'Face ID will be asked before its controls open.' : undefined}>
            <Row>
              <p className="text-muted">Status</p>
              <p className="text-[17px]">{app.data.running ? 'Running on the laptop' : 'Not running'}</p>
            </Row>
            {app.data.windows.map((w, i) => (
              <Row key={`${w.title}-${i}`}>
                <p className="text-muted">Window</p>
                <p className="truncate text-[17px]">{w.title}</p>
              </Row>
            ))}
          </Group>
          <Group>
            <p className="px-4 py-4 text-muted">This app's buttons and fields will appear here in the next update.</p>
          </Group>
        </>
      )}
    </>
  )
}

// ---- Files -----------------------------------------------------------------------------------------------

export function FilesScreen() {
  const folders = useFolders()
  return (
    <>
      <ScreenHeader title="Files" />
      <Group footer="Browsing, downloads and uploads arrive in a later update.">
        <State loading={folders.isPending} error={folders.error} empty={folders.data?.length === 0}>
          <p className="px-4 py-6 text-center text-muted">No folders allowed yet.</p>
        </State>
        {folders.data?.map((f) => (
          <Row key={f.id}>
            <div className="flex items-center gap-2">
              <p className="truncate text-[17px] font-medium">{f.name}</p>
              <Badge>{f.mode === 'read-write' ? 'Read & write' : 'Read only'}</Badge>
            </div>
            <p className={`mt-0.5 truncate text-sm ${f.available ? 'text-muted' : 'text-danger'}`}>{f.available ? f.path : 'Folder missing on the laptop'}</p>
          </Row>
        ))}
      </Group>
    </>
  )
}

// ---- System ----------------------------------------------------------------------------------------------

const capabilityLabels: Record<string, string> = {
  lock: 'Lock',
  sleep: 'Sleep',
  'keep-awake': 'Keep awake',
  'shutdown-restart': 'Shut down & restart',
  'clipboard-read': 'Read clipboard',
  'clipboard-write': 'Send to clipboard',
}

export function SystemScreen({ onLock }: { onLock: () => void }) {
  const system = useSystem()
  const allowed = Object.keys(system.data?.capabilities ?? {})
  return (
    <>
      <ScreenHeader title="System" />
      <Group>
        <Row>
          <p className="text-muted">Laptop</p>
          <p className="text-[17px]">{system.data ? (system.data.locked ? 'Locked' : 'Unlocked') : '…'}</p>
        </Row>
        <Row>
          <p className="text-muted">Stays awake</p>
          <p className="text-[17px]">{system.data ? (system.data.keepAwake ? 'Yes' : 'No') : '…'}</p>
        </Row>
      </Group>
      <Group footer="These actions will become buttons in a later update.">
        <State loading={system.isPending} error={system.error} empty={allowed.length === 0}>
          <p className="px-4 py-6 text-center text-muted">No system actions allowed yet.</p>
        </State>
        {allowed.map((name) => (
          <Row key={name}>
            <p className="text-[17px]">{capabilityLabels[name] ?? name}</p>
          </Row>
        ))}
      </Group>
      <Button variant="secondary" onClick={onLock}>Lock Connector</Button>
    </>
  )
}
