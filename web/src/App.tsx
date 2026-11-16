import { useQueryClient } from '@tanstack/react-query'
import { useCallback, useState } from 'react'
import { DesktopApp } from './desktop/DesktopApp'
import { isDesktop } from './lib/bridge'
import { signOut, useSession } from './lib/api/auth'
import { useStatus } from './lib/api/status'
import { PairScreen } from './screens/PairScreen'
import { SignInScreen } from './screens/SignInScreen'
import { Button } from './ui/Button'

/** Interim shell (M4): pairing, sign-in and status. Apps · Files · System arrive in M6. */
export default function App() {
  return isDesktop() ? <DesktopApp /> : <PhoneApp />
}

function PhoneApp() {
  const queryClient = useQueryClient()
  const [path, setPath] = useState(window.location.pathname)
  const session = useSession()
  const refresh = useCallback(() => void queryClient.invalidateQueries(), [queryClient])

  if (path === '/pair') {
    return (
      <main className="mx-auto max-w-md">
        <PairScreen
          onDone={() => {
            history.replaceState(null, '', '/')
            setPath('/')
            refresh()
          }}
        />
      </main>
    )
  }

  return (
    <main className="mx-auto max-w-md">
      {session.isPending && <p className="mt-6 text-muted">Connecting to laptop…</p>}
      {session.isError && <Unreachable />}
      {session.data && !session.data.paired && <NotPaired />}
      {session.data?.paired && !session.data.signedIn && <SignInScreen onSignedIn={refresh} />}
      {session.data?.signedIn && <Home onSignOut={async () => { await signOut(); refresh() }} />}
    </main>
  )
}

function Home({ onSignOut }: { onSignOut: () => void }) {
  const status = useStatus()
  return (
    <section className="space-y-4">
      <h1 className="mt-2 text-3xl font-semibold tracking-tight">Connector</h1>
      <div className="rounded-2xl bg-card p-4" aria-live="polite">
        {status.isPending && <p className="text-muted">Loading…</p>}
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
      </div>
      <Button variant="secondary" onClick={onSignOut}>Lock</Button>
    </section>
  )
}

function NotPaired() {
  return (
    <section className="mt-2 space-y-4">
      <h1 className="text-3xl font-semibold tracking-tight">Connector</h1>
      <p className="rounded-2xl bg-card p-4 text-muted">This laptop isn't paired yet. On the laptop, open the Connector tray menu → Pair phone…, then scan the code.</p>
    </section>
  )
}

function Unreachable() {
  return (
    <section className="mt-2 space-y-4">
      <h1 className="text-3xl font-semibold tracking-tight">Connector</h1>
      <p className="rounded-2xl bg-card p-4 text-danger">Laptop unreachable. Check that Tailscale is connected and Connector is running.</p>
    </section>
  )
}
