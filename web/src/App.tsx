import { useQueryClient } from '@tanstack/react-query'
import { useCallback, useEffect } from 'react'
import { DesktopApp } from './desktop/DesktopApp'
import { signOut, useSession } from './lib/api/auth'
import { SIGNED_OUT_EVENT } from './lib/api/client'
import { isDesktop } from './lib/bridge'
import { navigate, usePath } from './lib/router'
import { PairScreen } from './screens/PairScreen'
import { SignInScreen } from './screens/SignInScreen'
import { PhoneShell } from './phone/PhoneShell'
import { PullToRefresh } from './ui/PullToRefresh'

export default function App() {
  return isDesktop() ? <DesktopApp /> : (
    <>
      <PhoneApp />
      <PhoneRefresh />
    </>
  )
}

/** Pull down to reload, everywhere on the phone except the trackpad, where pulling down moves the mouse. */
function PhoneRefresh() {
  return usePath() === '/system/input' ? null : <PullToRefresh />
}

function PhoneApp() {
  const queryClient = useQueryClient()
  const path = usePath()
  const session = useSession()
  const refreshSession = useCallback(() => void queryClient.invalidateQueries({ queryKey: ['session'] }), [queryClient])

  // A 401 from any screen, or coming back to the app, re-checks the session; an expired one shows the unlock screen.
  useEffect(() => {
    const onVisible = () => document.visibilityState === 'visible' && refreshSession()
    addEventListener(SIGNED_OUT_EVENT, refreshSession)
    document.addEventListener('visibilitychange', onVisible)
    return () => {
      removeEventListener(SIGNED_OUT_EVENT, refreshSession)
      document.removeEventListener('visibilitychange', onVisible)
    }
  }, [refreshSession])

  if (path === '/pair') {
    return (
      <main className="mx-auto max-w-md">
        <PairScreen
          onDone={() => {
            navigate('/apps')
            refreshSession()
          }}
        />
      </main>
    )
  }

  if (session.data?.signedIn) {
    return (
      <PhoneShell
        onLock={async () => {
          await signOut()
          queryClient.clear()
          refreshSession()
        }}
      />
    )
  }

  return (
    <main className="mx-auto max-w-md">
      {session.isPending && <p className="mt-6 text-muted">Connecting to laptop…</p>}
      {session.isError && <Notice tone="danger">Laptop unreachable. Check that Tailscale is connected and Connector is running.</Notice>}
      {session.data && !session.data.paired && (
        <Notice>This laptop isn't paired yet. On the laptop, open Connector settings → Overview → Pair phone…, then scan the code.</Notice>
      )}
      {session.data?.paired && <SignInScreen onSignedIn={() => void queryClient.invalidateQueries()} />}
    </main>
  )
}

function Notice({ children, tone }: { children: string; tone?: 'danger' }) {
  return (
    <section className="mt-2 space-y-4">
      <h1 className="text-[34px] font-bold tracking-tight">Connector</h1>
      <p className={`rounded-2xl bg-card p-4 ${tone === 'danger' ? 'text-danger' : 'text-muted'}`}>{children}</p>
    </section>
  )
}
