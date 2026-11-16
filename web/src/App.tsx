import { useStatus } from './lib/api/status'

/** Temporary shell (M1). The phone UI — Apps · Files · System — arrives in M6. */
export default function App() {
  const status = useStatus()

  return (
    <main className="mx-auto max-w-md">
      <h1 className="mt-2 mb-4 text-3xl font-semibold tracking-tight">Connector</h1>
      <section className="rounded-2xl bg-card p-4" aria-live="polite">
        {status.isPending && <p className="text-muted">Connecting to laptop…</p>}
        {status.isError && <p className="text-danger">Laptop unreachable</p>}
        {status.data && (
          <dl className="grid grid-cols-[1fr_auto] gap-y-2">
            <dt className="text-muted">Remote access</dt>
            <dd>{status.data.remotePaused ? 'Paused' : 'On'}</dd>
            <dt className="text-muted">Laptop</dt>
            <dd>{status.data.locked ? 'Locked' : 'Unlocked'}</dd>
            <dt className="text-muted">Agent</dt>
            <dd>v{status.data.agentVersion}</dd>
          </dl>
        )}
      </section>
    </main>
  )
}
