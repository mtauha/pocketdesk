import { useEffect, useState } from 'react'
import { signIn } from '../lib/api/auth'
import { Button } from '../ui/Button'
import { platform } from '../lib/platform'

/** Locked state: one Face ID tap, plus passkey autofill on the field (conditional mediation). */
export function SignInScreen({ onSignedIn }: { onSignedIn: () => void }) {
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')

  useEffect(() => {
    const controller = new AbortController()
    void (async () => {
      if (typeof PublicKeyCredential === 'undefined') return
      const available = await PublicKeyCredential.isConditionalMediationAvailable?.().catch(() => false)
      if (!available) return
      try {
        await signIn('conditional', controller.signal)
        onSignedIn()
      } catch {
        /* aborted or dismissed; the button still works */
      }
    })()
    return () => controller.abort()
  }, [onSignedIn])

  async function unlock() {
    setBusy(true)
    setError('')
    try {
      await signIn()
      onSignedIn()
    } catch (e) {
      setError(e instanceof Error && e.name === 'NotAllowedError' ? platform.cancelled : "Couldn't unlock. Try again.")
    } finally {
      setBusy(false)
    }
  }

  return (
    <section className="space-y-4">
      <h1 className="text-3xl font-semibold tracking-tight">Connector</h1>
      <div className="space-y-3 rounded-2xl bg-card p-4">
        <p className="text-muted">Locked. Unlock with {platform.unlock} to control your laptop.</p>
        <input
          aria-label="Passkey"
          autoComplete="username webauthn"
          placeholder="Passkey"
          className="min-h-11 w-full rounded-xl border border-muted/40 bg-transparent px-3 text-[17px]"
        />
        <Button onClick={unlock} disabled={busy}>
          {busy ? `Waiting for ${platform.unlock}…` : `Unlock with ${platform.unlock}`}
        </Button>
        {error && <p className="text-sm text-danger">{error}</p>}
      </div>
    </section>
  )
}
