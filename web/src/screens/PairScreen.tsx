import { useEffect, useRef, useState } from 'react'
import { pairing, type PairState } from '../lib/api/auth'
import { Button } from '../ui/Button'
import { platform } from '../lib/platform'

type Phase = PairState | 'starting' | 'registering' | 'done' | 'error' | 'no-token'

/** Opened from the laptop's QR code: https://<laptop>.ts.net/pair#<token>. */
export function PairScreen({ onDone }: { onDone: () => void }) {
  // Read the one-time token once, before the effect below strips it from the URL.
  const [initialToken] = useState(() => window.location.hash.slice(1))
  const tokenRef = useRef<string | null>(initialToken || null)
  const [phase, setPhase] = useState<Phase>(initialToken ? 'starting' : 'no-token')
  const [device, setDevice] = useState('')
  const [message, setMessage] = useState('')

  useEffect(() => {
    // Remove the one-time token from the address bar and history.
    history.replaceState(null, '', '/pair')
    const token = tokenRef.current
    if (!token) return
    pairing
      .request(token)
      .then((r) => {
        setDevice(r.device)
        setPhase(r.state)
      })
      .catch(() => setPhase('error'))
  }, [])

  // While the laptop is deciding, poll for its answer.
  useEffect(() => {
    if (phase !== 'awaiting-confirmation' || !tokenRef.current) return
    const token = tokenRef.current
    const id = setInterval(() => {
      pairing.state(token).then((r) => setPhase(r.state)).catch(() => {})
    }, 1500)
    return () => clearInterval(id)
  }, [phase])

  async function createPasskey() {
    if (!tokenRef.current) return
    setPhase('registering')
    try {
      await pairing.register(tokenRef.current)
      setPhase('done')
    } catch (e) {
      setMessage(e instanceof Error ? e.message : String(e))
      setPhase('confirmed')
    }
  }

  return (
    <section className="space-y-4">
      <h1 className="text-3xl font-semibold tracking-tight">Pair with laptop</h1>
      <div className="rounded-2xl bg-card p-4" aria-live="polite">
        {phase === 'starting' && <p className="text-muted">Contacting your laptop…</p>}
        {phase === 'awaiting-confirmation' && (
          <>
            <p className="font-medium">Confirm on your laptop</p>
            <p className="mt-1 text-muted">Your laptop is asking whether to pair {device || 'this device'}.</p>
          </>
        )}
        {(phase === 'confirmed' || phase === 'registering') && (
          <>
            <p className="font-medium">Confirmed</p>
            <p className="mt-1 mb-3 text-muted">Create a passkey for this laptop. You'll use {platform.unlock} to unlock Connector.</p>
            <Button onClick={createPasskey} disabled={phase === 'registering'}>
              {phase === 'registering' ? `Waiting for ${platform.unlock}…` : `Create passkey with ${platform.unlock}`}
            </Button>
            {message && <p className="mt-2 text-sm text-danger">{message}</p>}
          </>
        )}
        {phase === 'done' && (
          <>
            <p className="font-medium text-ok">Paired</p>
            <ol className="mt-2 list-decimal space-y-1 pl-5 text-muted">
              {platform.installSteps.map((step) => (
                <li key={step}>{step}</li>
              ))}
            </ol>
            <Button className="mt-4" variant="secondary" onClick={onDone}>
              Continue here
            </Button>
          </>
        )}
        {phase === 'denied' && <p className="text-danger">Pairing was refused on the laptop.</p>}
        {(phase === 'expired' || phase === 'completed') && <p className="text-muted">This pairing code has expired or was already used. Start again from the laptop's tray menu.</p>}
        {phase === 'no-token' && <p className="text-muted">Open this page by scanning the QR code from "Pair phone…" in the laptop's tray menu.</p>}
        {phase === 'error' && <p className="text-danger">Couldn't reach your laptop. Check that Tailscale is connected on this phone.</p>}
      </div>
    </section>
  )
}
