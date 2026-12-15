import { useQueryClient } from '@tanstack/react-query'
import { useState, type ReactNode } from 'react'
import { useSystem } from '../lib/api/phone'
import { navigate } from '../lib/router'
import { lockLaptop, readClipboard, restartLaptop, setKeepAwake, shutDownLaptop, sleepLaptop, writeClipboard } from '../lib/api/system'
import { Button } from '../ui/Button'
import { Sheet } from '../ui/Sheet'
import { Switch } from '../ui/Switch'
import { ScreenHeader } from './ScreenHeader'
import { Badge, Group, Row } from './screens'
import { platform } from '../lib/platform'

type Notice = { tone: 'ok' | 'warn'; text: string } | null

interface Confirm {
  title: string
  message: string
  action: string
  danger?: boolean
  faceId?: boolean
  run: () => Promise<unknown>
  done: string
}

const failure = (e: unknown) =>
  e instanceof Error && e.name === 'NotAllowedError' ? platform.cancelled : 'That didn’t work. Try again.'

/** Lock, sleep, restart, shut down, keep awake and clipboard — only what's allowed in laptop settings (SPEC › system). */
export function SystemScreen({ onLock }: { onLock: () => void }) {
  const client = useQueryClient()
  const system = useSystem()
  const can = (name: string) => system.data?.capabilities[name] === true
  const [busy, setBusy] = useState('')
  const [notice, setNotice] = useState<Notice>(null)
  const [confirm, setConfirm] = useState<Confirm | null>(null)
  const [clipboard, setClipboard] = useState<{ text: string | null; truncated: boolean } | null>(null)
  const [outgoing, setOutgoing] = useState('')

  async function run(label: string, work: () => Promise<unknown>, done: string) {
    setBusy(label)
    setNotice(null)
    try {
      await work()
      setNotice({ tone: 'ok', text: done })
    } catch (e) {
      setNotice({ tone: 'warn', text: failure(e) })
    } finally {
      setBusy('')
      void client.invalidateQueries({ queryKey: ['system'] })
    }
  }

  const powerActions = can('lock') || can('sleep') || can('shutdown-restart')
  const clipboardActions = can('clipboard-read') || can('clipboard-write')
  const nothingAllowed = system.data && Object.keys(system.data.capabilities).length === 0

  return (
    <>
      <ScreenHeader title="System" />
      <Group footer={can('keep-awake') ? 'While on, the display stays on so the laptop never drops into standby.' : undefined}>
        <Row>
          <p className="text-muted">Laptop</p>
          <p className="text-[17px]">{system.data ? (system.data.locked ? 'Locked' : 'Unlocked') : system.isError ? 'Unreachable' : '…'}</p>
        </Row>
        {can('keep-awake') ? (
          <Row>
            <div className="flex items-center gap-3">
              <p className="flex-1 text-[17px]">Keep awake</p>
              <Switch
                label="Keep awake"
                checked={system.data?.keepAwake ?? false}
                disabled={busy !== ''}
                onChange={(on) =>
                  on
                    ? void run('keep-awake', () => setKeepAwake(true), 'The laptop will stay awake.')
                    : setConfirm({
                        title: 'Turn off keep awake?',
                        message: 'If the display turns off, the laptop goes to standby and you can’t reach it from here until someone wakes it.',
                        action: 'Turn off',
                        run: () => setKeepAwake(false),
                        done: 'Keep awake is off.',
                      })
                }
              />
            </div>
          </Row>
        ) : (
          <Row>
            <p className="text-muted">Stays awake</p>
            <p className="text-[17px]">{system.data ? (system.data.keepAwake ? 'Yes' : 'No') : '…'}</p>
          </Row>
        )}
      </Group>

      {(can('remote-input') || can('schedules')) && (
        <Section title="Control">
          {can('remote-input') && (
            <ActionRow
              label="Mouse & keyboard"
              note={`Use your ${platform.phone} as the laptop’s trackpad and keyboard.`}
              faceId
              busy={false}
              disabled={busy !== ''}
              onClick={() => navigate('/system/input')}
            />
          )}
          {can('schedules') && (
            <ActionRow
              label="Schedules"
              note="Run actions later or repeatedly — the laptop runs them."
              busy={false}
              disabled={busy !== ''}
              onClick={() => navigate('/system/schedules')}
            />
          )}
        </Section>
      )}

      {notice && (
        <p role="status" className={`mb-4 rounded-xl px-4 py-2.5 text-sm ${notice.tone === 'ok' ? 'bg-ok/15 text-ok' : 'bg-danger/15 text-danger'}`}>{notice.text}</p>
      )}

      {powerActions && (
        <Section title="Power">
          {can('lock') && (
            <ActionRow
              label="Lock"
              note="Locks the screen. You stay connected."
              busy={busy === 'lock'}
              disabled={busy !== ''}
              onClick={() => void run('lock', lockLaptop, 'Laptop locked.')}
            />
          )}
          {can('sleep') && (
            <ActionRow
              label="Sleep"
              disabled={busy !== ''}
              busy={busy === 'sleep'}
              onClick={() => setConfirm({
                title: 'Put the laptop to sleep?',
                message: 'You’ll lose remote access until someone wakes the laptop.',
                action: 'Sleep',
                run: sleepLaptop,
                done: 'The laptop is going to sleep.',
              })}
            />
          )}
          {can('shutdown-restart') && (
            <>
              <ActionRow
                label="Restart"
                faceId
                disabled={busy !== ''}
                busy={busy === 'restart'}
                onClick={() => setConfirm({
                  title: 'Restart the laptop?',
                  message: 'You’ll lose remote access until it restarts and someone signs in to Windows. Unsaved work in open apps may be lost.',
                  action: 'Restart',
                  faceId: true,
                  run: restartLaptop,
                  done: 'The laptop is restarting.',
                })}
              />
              <ActionRow
                label="Shut down"
                faceId
                danger
                disabled={busy !== ''}
                busy={busy === 'shut down'}
                onClick={() => setConfirm({
                  title: 'Shut down the laptop?',
                  message: 'You’ll lose remote access until someone turns the laptop on and signs in. Unsaved work in open apps may be lost.',
                  action: 'Shut down',
                  danger: true,
                  faceId: true,
                  run: shutDownLaptop,
                  done: 'The laptop is shutting down.',
                })}
              />
            </>
          )}
        </Section>
      )}

      {clipboardActions && (
        <Section title="Clipboard">
          {can('clipboard-read') && (
            <div className="border-b border-muted/15 px-4 py-3 last:border-b-0">
              <div className="flex items-center gap-3">
                <p className="flex-1 text-[17px]">Laptop clipboard</p>
                <PillButton
                  disabled={busy !== ''}
                  onClick={() => void run('clipboard-read', async () => setClipboard(await readClipboard()), 'Got the laptop’s clipboard.')}
                >
                  {busy === 'clipboard-read' ? 'Waiting…' : clipboard ? 'Refresh' : 'Show'}
                </PillButton>
              </div>
              {clipboard && (
                <div className="mt-3">
                  {clipboard.text === null ? (
                    <p className="text-muted">The clipboard has no text.</p>
                  ) : (
                    <>
                      <p className="max-h-48 overflow-y-auto rounded-lg bg-surface px-3 py-2 text-[15px] whitespace-pre-wrap [overflow-wrap:anywhere]">{clipboard.text}</p>
                      {clipboard.truncated && <p className="mt-1 text-xs text-muted">Shortened — the full text is very long.</p>}
                      <div className="mt-2 flex gap-2">
                        <PillButton onClick={() => void navigator.clipboard.writeText(clipboard.text ?? '').then(() => setNotice({ tone: 'ok', text: `Copied to your ${platform.phone}.` }), () => setNotice({ tone: 'warn', text: 'Couldn’t copy.' }))}>
                          Copy to {platform.phone}
                        </PillButton>
                        <PillButton subtle onClick={() => setClipboard(null)}>Hide</PillButton>
                      </div>
                    </>
                  )}
                </div>
              )}
              <p className="mt-1.5 text-xs text-muted">Needs {platform.unlock} each time.</p>
            </div>
          )}
          {can('clipboard-write') && (
            <div className="px-4 py-3">
              <p className="mb-2 text-[17px]">Send to laptop</p>
              <textarea
                value={outgoing}
                onChange={(e) => setOutgoing(e.target.value)}
                rows={3}
                aria-label="Text to send to the laptop clipboard"
                placeholder="Type or paste text"
                className="w-full resize-none rounded-lg bg-surface px-3 py-2 text-[16px]"
              />
              <div className="mt-2 flex justify-end">
                <PillButton
                  disabled={busy !== '' || outgoing === ''}
                  onClick={() => void run('clipboard-write', async () => { await writeClipboard(outgoing); setOutgoing('') }, 'Sent to the laptop’s clipboard.')}
                >
                  {busy === 'clipboard-write' ? 'Sending…' : 'Send'}
                </PillButton>
              </div>
            </div>
          )}
        </Section>
      )}

      {nothingAllowed && (
        <Group footer="Turn on system actions in Connector settings on the laptop.">
          <p className="px-4 py-6 text-center text-muted">No system actions allowed yet.</p>
        </Group>
      )}

      <Button variant="secondary" onClick={onLock}>Lock Connector</Button>

      {confirm && (
        <ConfirmSheet
          confirm={confirm}
          onCancel={() => setConfirm(null)}
          onConfirm={() => {
            const c = confirm
            setConfirm(null)
            void run(c.action.toLowerCase(), c.run, c.done)
          }}
        />
      )}
      <p className="mt-2 text-center text-xs text-muted">
        App built {new Date(__BUILD_TIME__).toLocaleString([], { dateStyle: 'medium', timeStyle: 'short' })}
      </p>
    </>
  )
}

function Section({ title, children }: { title: string; children: ReactNode }) {
  return (
    <section className="mb-6">
      <h2 className="mb-1.5 px-4 text-xs font-medium tracking-wide text-muted uppercase">{title}</h2>
      <div className="overflow-hidden rounded-2xl bg-card">{children}</div>
    </section>
  )
}

function ActionRow({ label, note, faceId, danger, busy, disabled, onClick }: {
  label: string; note?: string; faceId?: boolean; danger?: boolean; busy: boolean; disabled: boolean; onClick: () => void
}) {
  return (
    <button
      type="button"
      disabled={disabled}
      onClick={onClick}
      className="flex min-h-14 w-full items-center gap-3 border-b border-muted/15 px-4 py-2.5 text-left transition-colors last:border-b-0 hover:bg-muted/10 active:bg-muted/20 disabled:opacity-60"
    >
      <div className="min-w-0 flex-1">
        <div className="flex items-center gap-2">
          <p className={`text-[17px] ${danger ? 'text-danger' : ''}`}>{label}</p>
          {faceId && <Badge tone="accent">{platform.Unlock}</Badge>}
        </div>
        {(note || busy) && <p className="mt-0.5 text-sm text-muted">{busy ? 'Working…' : note}</p>}
      </div>
    </button>
  )
}

function PillButton({ children, onClick, disabled, subtle }: { children: ReactNode; onClick: () => void; disabled?: boolean; subtle?: boolean }) {
  return (
    <button
      type="button"
      disabled={disabled}
      onClick={onClick}
      className={`min-h-9 shrink-0 rounded-full px-4 text-sm font-semibold transition disabled:opacity-40 ${
        subtle ? 'bg-muted/15 text-ink hover:bg-muted/25' : 'bg-accent text-white hover:brightness-110 active:opacity-80'
      }`}
    >
      {children}
    </button>
  )
}

/** Bottom sheet for actions that cut off remote access. */
function ConfirmSheet({ confirm, onConfirm, onCancel }: { confirm: Confirm; onConfirm: () => void; onCancel: () => void }) {
  return (
    <Sheet alert labelledBy="confirm-title" describedBy="confirm-message" onDismiss={onCancel}>
      <h2 id="confirm-title" className="text-center text-lg font-semibold">{confirm.title}</h2>
      <p id="confirm-message" className="mt-2 mb-5 text-center text-[15px] text-muted">{confirm.message}</p>
      <div className="space-y-2.5">
        <Button variant={confirm.danger ? 'danger' : 'primary'} onClick={onConfirm}>
          {confirm.faceId ? `${confirm.action} with ${platform.unlock}` : confirm.action}
        </Button>
        <Button variant="secondary" className="border-transparent" onClick={onCancel} autoFocus>Cancel</Button>
      </div>
    </Sheet>
  )
}
