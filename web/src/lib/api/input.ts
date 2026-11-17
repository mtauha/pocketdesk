import { withStepUp } from './auth'

/** Phone as mouse and keyboard (SPEC › input). */

export type MouseButton = 'left' | 'right' | 'middle'
export type Modifier = 'ctrl' | 'alt' | 'shift' | 'win'
/** `window` is the title of the window in front on the laptop — where typing lands. */
export interface LaptopInputState { locked: boolean; elevated: boolean; window: string | null }

export interface InputLinkHandlers {
  onReady: () => void
  onState: (state: LaptopInputState) => void
  /** Called once, with the laptop's reason ("idle", "paused", …) or "disconnected". */
  onEnd: (reason: string) => void
}

/** Face ID, then a single-use ticket for one connection. */
export const startInput = async () => (await withStepUp<{ ticket: string }>('POST', '/input/start', {})).ticket

/** The laptop caps text messages at this many UTF-16 units. */
export const MAX_TEXT = 500

/**
 * One live connection. Pointer moves and scrolls are summed and sent at most once per animation frame; fractions
 * carry over so slow, precise movement isn't lost to rounding. Clicks and keys flush pending movement first so
 * they land where the pointer is.
 */
export class InputLink {
  private readonly socket: WebSocket
  private readonly move = { x: 0, y: 0 }
  private readonly wheel = { x: 0, y: 0 }
  private frame = 0
  private ended = false
  private reason: string | null = null
  private readonly handlers: InputLinkHandlers

  constructor(ticket: string, handlers: InputLinkHandlers) {
    this.handlers = handlers
    const scheme = location.protocol === 'https:' ? 'wss' : 'ws'
    this.socket = new WebSocket(`${scheme}://${location.host}/api/input/live`)
    this.socket.addEventListener('open', () => this.socket.send(JSON.stringify({ t: 'auth', ticket })))
    this.socket.addEventListener('message', (e) => this.receive(e.data))
    this.socket.addEventListener('close', () => this.end(this.reason ?? 'disconnected'))
  }

  moveBy(dx: number, dy: number) {
    this.move.x += dx
    this.move.y += dy
    this.schedule()
  }

  scrollBy(dx: number, dy: number) {
    this.wheel.x += dx
    this.wheel.y += dy
    this.schedule()
  }

  button(b: MouseButton, a: 'down' | 'up' | 'click') {
    this.flush()
    this.send({ t: 'button', b, a })
  }

  text(s: string) {
    this.flush()
    let i = 0
    while (i < s.length) {
      let end = Math.min(i + MAX_TEXT, s.length)
      const last = s.charCodeAt(end - 1)
      if (end < s.length && last >= 0xd800 && last <= 0xdbff) end-- // never split an emoji
      this.send({ t: 'text', s: s.slice(i, end) })
      i = end
    }
  }

  key(k: string, mods: Modifier[] = []) {
    this.flush()
    this.send(mods.length ? { t: 'key', k, mods } : { t: 'key', k })
  }

  close() {
    this.reason ??= 'phone'
    cancelAnimationFrame(this.frame)
    if (this.socket.readyState <= WebSocket.OPEN) this.socket.close(1000)
    this.end(this.reason)
  }

  private schedule() {
    if (this.frame === 0) this.frame = requestAnimationFrame(() => this.flush())
  }

  private flush() {
    if (this.frame !== 0) cancelAnimationFrame(this.frame)
    this.frame = 0
    const take = (v: { x: number; y: number }) => {
      const x = Math.trunc(v.x)
      const y = Math.trunc(v.y)
      v.x -= x
      v.y -= y
      return { x, y }
    }
    const m = take(this.move)
    if (m.x !== 0 || m.y !== 0) this.send({ t: 'move', dx: m.x, dy: m.y })
    const w = take(this.wheel)
    if (w.x !== 0 || w.y !== 0) this.send({ t: 'scroll', dx: w.x, dy: w.y })
  }

  private send(message: object) {
    if (this.socket.readyState === WebSocket.OPEN) this.socket.send(JSON.stringify(message))
  }

  private receive(data: unknown) {
    if (typeof data !== 'string') return
    let message: { t?: unknown; locked?: unknown; elevated?: unknown; window?: unknown; reason?: unknown }
    try {
      message = JSON.parse(data) as typeof message
    } catch {
      return
    }
    if (message.t === 'ready') this.handlers.onReady()
    else if (message.t === 'state') {
      this.handlers.onState({
        locked: message.locked === true,
        elevated: message.elevated === true,
        window: typeof message.window === 'string' ? message.window : null,
      })
    }
    else if (message.t === 'bye' && typeof message.reason === 'string') this.reason = message.reason
  }

  private end(reason: string) {
    if (this.ended) return
    this.ended = true
    cancelAnimationFrame(this.frame)
    this.handlers.onEnd(reason)
  }
}

/** What to tell the owner when control ends. */
export function endMessage(reason: string): string {
  switch (reason) {
    case 'phone': return 'Stopped.'
    case 'idle': return 'Stopped after 5 minutes without input.'
    case 'paused': return 'Remote access was paused on the laptop.'
    case 'turned-off': return 'Mouse & keyboard was turned off in the laptop’s settings.'
    case 'session-ended': return 'Your session ended. Unlock Connector again.'
    case 'replaced': return 'Started on another screen.'
    case 'stopped-on-laptop': return 'Stopped from the laptop.'
    case 'bad-ticket': return 'Couldn’t start. Try again.'
    default: return 'The connection dropped.'
  }
}
