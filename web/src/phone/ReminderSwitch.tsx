import { useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { pushSupported, turnOffReminders, turnOnReminders, usePushState } from '../lib/api/push'
import { Switch } from '../ui/Switch'
import { Group, Row } from './screens'

/** "Remind me before runs": a notification on this iPhone ~15 s before a schedule runs (SPEC › schedule-reminders). */
export function ReminderSwitch({ allowed }: { allowed: boolean }) {
  const supported = pushSupported()
  const state = usePushState(allowed && supported)
  const client = useQueryClient()
  const [busy, setBusy] = useState(false)
  const [problem, setProblem] = useState('')

  if (!allowed || !supported || !state.data) return null

  async function change(on: boolean) {
    setBusy(true)
    setProblem('')
    try {
      if (on) await turnOnReminders(state.data!.publicKey)
      else await turnOffReminders()
    } catch (e) {
      setProblem(
        e instanceof DOMException && e.name === 'NotAllowedError'
          ? 'Notifications are off for Connector. Turn them on in iPhone Settings › Notifications.'
          : 'That didn’t work. Try again.',
      )
    } finally {
      await client.invalidateQueries({ queryKey: ['push'] })
      setBusy(false)
    }
  }

  return (
    <Group
      footer={
        problem ||
        (state.data.stale
          ? 'Reminders stopped working — turn them on again.'
          : 'A notification about 15 seconds before each run, even when Connector is closed. Not guaranteed: it can arrive late or not at all.')
      }
    >
      <Row>
        <div className="flex items-center gap-3">
          <p className="flex-1 text-[17px]">Remind me before runs</p>
          <Switch label="Remind me before runs" checked={state.data.on} disabled={busy} onChange={(on) => void change(on)} />
        </div>
      </Row>
    </Group>
  )
}
