import { useCallback, useEffect, useRef, useState } from 'react'
import { ApiError } from '../lib/api/client'
import { endMessage, InputLink, startInput, type LaptopInputState, type Modifier, type MouseButton } from '../lib/api/input'
import { navigate } from '../lib/router'
import { Button } from '../ui/Button'
import { echoBackspace, echoKey, echoText, type EchoPiece } from './echo'
import { diffText, SENTINEL, TrackpadGestures, type PointerSink, type TouchPoint } from './trackpad'
import { platform } from '../lib/platform'

type Phase = 'idle' | 'starting' | 'connecting' | 'live' | 'ended'

const keys: { label: string; key?: string; mod?: Modifier; aria?: string }[] = [
  { label: 'esc', key: 'Escape', aria: 'Escape' },
  { label: 'tab', key: 'Tab', aria: 'Tab' },
  { label: 'ctrl', mod: 'ctrl', aria: 'Control' },
  { label: 'alt', mod: 'alt', aria: 'Alt' },
  { label: 'shift', mod: 'shift', aria: 'Shift' },
  { label: 'win', mod: 'win', aria: 'Windows key' },
  { label: '←', key: 'ArrowLeft', aria: 'Left arrow' },
  { label: '↑', key: 'ArrowUp', aria: 'Up arrow' },
  { label: '↓', key: 'ArrowDown', aria: 'Down arrow' },
  { label: '→', key: 'ArrowRight', aria: 'Right arrow' },
  { label: '⌫', key: 'Backspace', aria: 'Backspace' },
  { label: 'del', key: 'Delete', aria: 'Delete' },
  { label: '↵', key: 'Enter', aria: 'Enter' },
]

/** The visible part of the screen, which shrinks when the iOS keyboard is up. */
function useVisualViewport() {
  const read = () => {
    const vv = globalThis.visualViewport
    return { top: vv?.offsetTop ?? 0, height: vv?.height ?? innerHeight }
  }
  const [box, setBox] = useState(read)
  useEffect(() => {
    const vv = globalThis.visualViewport
    if (!vv) return
    const update = () => setBox(read())
    vv.addEventListener('resize', update)
    vv.addEventListener('scroll', update)
    return () => {
      vv.removeEventListener('resize', update)
      vv.removeEventListener('scroll', update)
    }
  }, [])
  return box
}

/** Keeps the iPhone screen on while it's being used as a trackpad. */
function useWakeLock(on: boolean) {
  useEffect(() => {
    if (!on || !('wakeLock' in navigator)) return
    let lock: WakeLockSentinel | null = null
    let cancelled = false
    navigator.wakeLock.request('screen').then((l) => (cancelled ? void l.release() : (lock = l)), () => {})
    return () => {
      cancelled = true
      void lock?.release()
    }
  }, [on])
}

/** Forwards to whichever connection is current — gestures and buttons outlive any one connection. */
class LinkSink implements PointerSink {
  private link: InputLink | null = null
  get current() { return this.link }
  attach(link: InputLink | null) { this.link = link }
  moveBy(dx: number, dy: number) { this.link?.moveBy(dx, dy) }
  scrollBy(dx: number, dy: number) { this.link?.scrollBy(dx, dy) }
  button(b: MouseButton, a: 'down' | 'up' | 'click') { this.link?.button(b, a) }
}

const points = (list: TouchList): TouchPoint[] => Array.from(list, (t) => ({ id: t.identifier, x: t.clientX, y: t.clientY }))

/** Phone as the laptop's trackpad and keyboard (SPEC › input). Full screen; Face ID every time it starts. */
export function InputScreen() {
  const [phase, setPhase] = useState<Phase>('idle')
  const [problem, setProblem] = useState<string | null>(null)
  const [laptop, setLaptop] = useState<LaptopInputState>({ locked: false, elevated: false, window: null })
  const [mods, setMods] = useState<Modifier[]>([])
  const [typing, setTyping] = useState(false)
  const [echo, setEcho] = useState<EchoPiece[]>([])
  const modsRef = useRef<Modifier[]>([])
  const pad = useRef<HTMLDivElement>(null)
  const field = useRef<HTMLTextAreaElement>(null)
  const typed = useRef(SENTINEL)
  const viewport = useVisualViewport()
  const live = phase === 'live'
  useWakeLock(live)
  // Read by the native touch listeners, which are attached once.
  const liveRef = useRef(false)
  useEffect(() => {
    liveRef.current = live
  }, [live])

  const setModifiers = (next: Modifier[]) => {
    modsRef.current = next
    setMods(next)
  }

  const [sink] = useState(() => new LinkSink())
  const [gestures] = useState(() => new TrackpadGestures(sink))

  const stop = useCallback(() => {
    gestures.flush()
    sink.current?.close()
    sink.attach(null)
  }, [gestures, sink])

  async function start() {
    setProblem(null)
    setEcho([])
    setPhase('starting')
    try {
      const ticket = await startInput()
      setPhase('connecting')
      sink.attach(new InputLink(ticket, {
        onReady: () => setPhase('live'),
        onState: setLaptop,
        onEnd: (reason) => {
          sink.attach(null)
          gestures.cancel()
          setModifiers([])
          field.current?.blur()
          setProblem(reason === 'phone' ? null : endMessage(reason))
          setPhase('ended')
        },
      }))
    } catch (e) {
      setPhase('ended')
      setProblem(
        e instanceof Error && e.name === 'NotAllowedError' ? platform.cancelled
          : e instanceof ApiError && e.status === 404 ? 'Mouse & keyboard isn’t allowed in the laptop’s settings.'
            : 'Couldn’t start. Try again.',
      )
    }
  }

  // Leaving the screen or the app ends control, so nothing stays held on the laptop.
  useEffect(() => {
    const onHidden = () => document.visibilityState === 'hidden' && stop()
    document.addEventListener('visibilitychange', onHidden)
    return () => {
      document.removeEventListener('visibilitychange', onHidden)
      stop()
    }
  }, [stop])

  // Native listeners: React's touch handlers are passive and can't stop iOS scrolling or zooming.
  useEffect(() => {
    const el = pad.current
    const g = gestures
    if (!el) return
    const handle = (fn: (e: TouchEvent) => void) => (e: TouchEvent) => {
      // Until control is on, the pad holds the Start button: preventing the touch would stop iOS turning the tap into a click.
      if (!liveRef.current) return
      e.preventDefault()
      fn(e)
    }
    const onStart = handle((e) => g.start(points(e.targetTouches), e.timeStamp))
    const onMove = handle((e) => g.move(points(e.targetTouches), e.timeStamp))
    const onEnd = handle((e) => g.end(points(e.targetTouches), e.timeStamp))
    const onCancel = handle(() => g.cancel())
    el.addEventListener('touchstart', onStart, { passive: false })
    el.addEventListener('touchmove', onMove, { passive: false })
    el.addEventListener('touchend', onEnd, { passive: false })
    el.addEventListener('touchcancel', onCancel, { passive: false })
    return () => {
      el.removeEventListener('touchstart', onStart)
      el.removeEventListener('touchmove', onMove)
      el.removeEventListener('touchend', onEnd)
      el.removeEventListener('touchcancel', onCancel)
    }
  }, [gestures])

  function pressKey(key: string) {
    if (!sink.current) return
    const mods = modsRef.current
    sink.current.key(key, mods)
    setEcho((e) => echoKey(e, key, mods))
    setModifiers([])
  }

  function tapModifier(mod: Modifier) {
    const on = modsRef.current.includes(mod)
    // Tapping a lit Win key presses Win itself (opens Start); other lit modifiers just turn off.
    if (on && mod === 'win') return pressKey('Win')
    setModifiers(on ? modsRef.current.filter((m) => m !== mod) : [...modsRef.current, mod])
  }

  function resetField() {
    typed.current = SENTINEL
    if (field.current) field.current.value = SENTINEL
  }

  function onTyped() {
    const el = field.current
    if (!el) return
    const { deletes, insert } = diffText(typed.current, el.value)
    typed.current = el.value
    const target = sink.current
    if (target) {
      if (modsRef.current.length > 0) {
        // With a modifier lit, the next key is a shortcut (Ctrl+C), not text.
        const first = [...insert][0]
        if (first !== undefined) pressKey(first === '\n' ? 'Enter' : first === ' ' ? 'Space' : first)
        else if (deletes > 0) pressKey('Backspace')
        resetField()
        return
      }
      const backspaces = Math.min(deletes, 100)
      for (let i = 0; i < backspaces; i++) target.key('Backspace')
      if (insert) target.text(insert)
      setEcho((e) => {
        for (let i = 0; i < backspaces; i++) e = echoBackspace(e)
        return echoText(e, insert)
      })
    }
    if (el.value === '' || insert.includes('\n') || el.value.length > 200) resetField()
    el.setSelectionRange(el.value.length, el.value.length)
  }

  function toggleKeyboard() {
    const el = field.current
    if (!el) return
    if (typing) {
      el.blur()
    } else {
      resetField()
      el.focus() // inside the tap, so iOS shows the keyboard
    }
  }

  const status = !live ? null
    : laptop.locked ? 'The laptop is locked — input is ignored until it’s unlocked there.'
      : laptop.elevated ? 'An admin window is in front. Windows ignores input there.'
        : null

  return (
    <div
      className="fixed inset-x-0 flex flex-col gap-2.5 bg-surface px-3 pt-[max(8px,env(safe-area-inset-top))] pb-[max(10px,env(safe-area-inset-bottom))]"
      style={{ top: viewport.top, height: viewport.height }}
    >
      <header className="flex min-h-11 items-center gap-2">
        <button
          type="button"
          onClick={() => {
            stop()
            if (history.length > 1) history.back()
            else navigate('/system')
          }}
          className="min-h-11 pr-3 text-[17px] text-accent"
        >
          Done
        </button>
        <h1 className="flex-1 truncate text-center text-[17px] font-semibold">Mouse &amp; keyboard</h1>
        <span className="flex min-w-14 items-center justify-end gap-1.5 text-sm text-muted" role="status">
          <span className={`h-2 w-2 rounded-full ${live ? (status ? 'bg-danger' : 'bg-ok') : 'bg-muted/40'}`} aria-hidden />
          {live ? 'On' : phase === 'starting' || phase === 'connecting' ? '…' : 'Off'}
        </span>
      </header>

      {status && <p role="alert" className="rounded-xl bg-danger/15 px-3 py-2 text-sm text-danger">{status}</p>}

      {live && <TypedEcho pieces={echo} window={laptop.window} onClear={() => setEcho([])} />}

      <div
        ref={pad}
        aria-label="Trackpad"
        className="relative flex min-h-0 flex-1 touch-none items-center justify-center rounded-3xl bg-card select-none [-webkit-touch-callout:none]"
      >
        {live ? (
          !typing && <p className="pointer-events-none px-8 text-center text-sm text-muted/70">Move with one finger · tap to click<br />Two fingers to scroll · two-finger tap to right-click</p>
        ) : (
          <div className="w-full max-w-xs px-6 text-center">
            <p className="text-[17px] font-medium">Use your {platform.phone} as the laptop’s trackpad and keyboard.</p>
            <p className="mt-2 text-sm text-muted">It can’t type on the Windows lock screen or into admin windows. It stops after 5 minutes without input.</p>
            {problem && <p className="mt-3 text-sm text-danger">{problem}</p>}
            <Button className="mt-5" disabled={phase === 'starting' || phase === 'connecting'} onClick={() => void start()}>
              {phase === 'starting' ? `Waiting for ${platform.unlock}…` : phase === 'connecting' ? 'Connecting…' : phase === 'ended' ? `Start again with ${platform.unlock}` : `Start with ${platform.unlock}`}
            </Button>
          </div>
        )}
      </div>

      <div className="grid grid-cols-2 gap-2.5">
        <HoldButton label="Left click" button="left" disabled={!live} sink={sink} />
        <HoldButton label="Right click" button="right" disabled={!live} sink={sink} />
      </div>

      <div className="no-scrollbar -mx-3 flex gap-1.5 overflow-x-auto px-3" role="toolbar" aria-label="Keys">
        {keys.map((k) => {
          const lit = k.mod !== undefined && mods.includes(k.mod)
          return (
            <Key key={k.label} label={k.label} aria={k.aria} lit={lit} disabled={!live}
              onPress={() => (k.mod ? tapModifier(k.mod) : pressKey(k.key!))} />
          )
        })}
      </div>

      <Button variant="secondary" disabled={!live} onClick={toggleKeyboard}>{typing ? 'Hide keyboard' : 'Keyboard'}</Button>

      <textarea
        ref={field}
        defaultValue={SENTINEL}
        aria-label="Type on the laptop"
        autoCapitalize="sentences"
        autoCorrect="on"
        spellCheck={false}
        rows={1}
        onInput={(e) => !(e.nativeEvent as InputEvent).isComposing && onTyped()}
        onCompositionEnd={onTyped}
        onFocus={() => setTyping(true)}
        onBlur={() => setTyping(false)}
        className="pointer-events-none fixed top-0 left-0 h-8 w-8 resize-none opacity-0 text-[16px]"
      />
    </div>
  )
}

/** What you've typed and where it's going — for when the laptop screen isn't in sight. */
function TypedEcho({ pieces, window, onClear }: { pieces: EchoPiece[]; window: string | null; onClear: () => void }) {
  const box = useRef<HTMLDivElement>(null)
  useEffect(() => {
    box.current?.scrollTo({ top: box.current.scrollHeight })
  }, [pieces])
  return (
    <section aria-label="Typed on the laptop" className="rounded-2xl bg-card px-3 py-2">
      <div className="flex items-center gap-2 text-xs text-muted">
        <p className="min-w-0 flex-1 truncate">{window ? <>Typing into <span className="text-ink">{window}</span></> : 'Typed on the laptop'}</p>
        {pieces.length > 0 && <button type="button" onClick={onClear} onPointerDown={(e) => e.preventDefault()} className="min-h-7 px-1 text-accent">Clear</button>}
      </div>
      <div ref={box} className="mt-1 max-h-20 overflow-y-auto text-[15px] leading-snug whitespace-pre-wrap [overflow-wrap:anywhere]" aria-live="polite">
        {pieces.length === 0 ? (
          <span className="text-muted/70">What you type shows here.</span>
        ) : (
          pieces.map((p, i) => p.kind === 'text'
            ? <span key={i}>{p.text}</span>
            : <span key={i} className="mx-0.5 rounded-md bg-muted/15 px-1.5 py-px text-xs text-muted">{p.label}</span>)
        )}
      </div>
    </section>
  )
}

function Key({ label, aria, lit, disabled, onPress }: { label: string; aria?: string; lit: boolean; disabled: boolean; onPress: () => void }) {
  return (
    <button
      type="button"
      aria-label={aria}
      aria-pressed={lit || undefined}
      disabled={disabled}
      // Keep focus (and the iOS keyboard) where it is.
      onPointerDown={(e) => e.preventDefault()}
      onClick={onPress}
      className={`min-h-11 min-w-11 shrink-0 rounded-xl px-3 text-[15px] font-medium transition-colors disabled:opacity-40 ${
        lit ? 'bg-accent text-white' : 'bg-card active:bg-muted/20'
      }`}
    >
      {label}
    </button>
  )
}

/** A physical-style button: held down while the finger is on it, so it can be combined with a drag on the pad. */
function HoldButton({ label, button, disabled, sink }: { label: string; button: MouseButton; disabled: boolean; sink: PointerSink }) {
  const held = useRef(false)
  const release = () => {
    if (!held.current) return
    held.current = false
    sink.button(button, 'up')
  }
  return (
    <button
      type="button"
      disabled={disabled}
      onPointerDown={(e) => {
        e.preventDefault()
        e.currentTarget.setPointerCapture(e.pointerId)
        held.current = true
        sink.button(button, 'down')
      }}
      onPointerUp={release}
      onPointerCancel={release}
      onContextMenu={(e) => e.preventDefault()}
      className="min-h-14 touch-none rounded-2xl bg-card text-[15px] font-medium text-muted transition-colors select-none active:bg-muted/20 disabled:opacity-40"
    >
      {label}
    </button>
  )
}
