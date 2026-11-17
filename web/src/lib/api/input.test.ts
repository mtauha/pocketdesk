import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { endMessage, InputLink, MAX_TEXT } from './input'

class FakeSocket extends EventTarget {
  static CONNECTING = 0
  static OPEN = 1
  static CLOSING = 2
  static CLOSED = 3
  static last: FakeSocket
  readyState = FakeSocket.CONNECTING
  sent: unknown[] = []
  readonly url: string
  constructor(url: string) {
    super()
    this.url = url
    FakeSocket.last = this
  }
  send(data: string) { this.sent.push(JSON.parse(data)) }
  close() { this.readyState = FakeSocket.CLOSED; this.dispatchEvent(new Event('close')) }
  open() { this.readyState = FakeSocket.OPEN; this.dispatchEvent(new Event('open')) }
  receive(message: object) { this.dispatchEvent(new MessageEvent('message', { data: JSON.stringify(message) })) }
}

let frames: FrameRequestCallback[] = []

beforeEach(() => {
  frames = []
  vi.stubGlobal('WebSocket', FakeSocket)
  vi.stubGlobal('requestAnimationFrame', (cb: FrameRequestCallback) => frames.push(cb))
  vi.stubGlobal('cancelAnimationFrame', () => {})
})
afterEach(() => vi.unstubAllGlobals())

const handlers = () => ({ onReady: vi.fn(), onState: vi.fn(), onEnd: vi.fn() })

describe('InputLink', () => {
  it('authenticates with the ticket first, on the same host', () => {
    new InputLink('t1', handlers())
    const socket = FakeSocket.last
    socket.open()
    expect(socket.url).toBe(`ws://${location.host}/api/input/live`)
    expect(socket.sent).toEqual([{ t: 'auth', ticket: 't1' }])
  })

  it('sums moves into one message per frame and carries fractions over', () => {
    const link = new InputLink('t', handlers())
    const socket = FakeSocket.last
    socket.open()
    link.moveBy(1.6, 0)
    link.moveBy(1.6, -2)
    expect(frames).toHaveLength(1)
    frames.shift()!(0)
    link.moveBy(0.9, 0)
    frames.shift()!(0)
    expect(socket.sent.slice(1)).toEqual([{ t: 'move', dx: 3, dy: -2 }, { t: 'move', dx: 1, dy: 0 }])
  })

  it('flushes movement before a click so it lands in the right place', () => {
    const link = new InputLink('t', handlers())
    const socket = FakeSocket.last
    socket.open()
    link.moveBy(5, 5)
    link.button('left', 'click')
    expect(socket.sent.slice(1)).toEqual([{ t: 'move', dx: 5, dy: 5 }, { t: 'button', b: 'left', a: 'click' }])
  })

  it('splits long text without breaking an emoji', () => {
    const link = new InputLink('t', handlers())
    const socket = FakeSocket.last
    socket.open()
    link.text('a'.repeat(MAX_TEXT - 1) + '😀b')
    const parts = socket.sent.slice(1) as { s: string }[]
    expect(parts.map((p) => p.s.length)).toEqual([MAX_TEXT - 1, 3])
    expect(parts.map((p) => p.s).join('')).toBe('a'.repeat(MAX_TEXT - 1) + '😀b')
  })

  it('reports ready, laptop state and the reason it ended', () => {
    const h = handlers()
    new InputLink('t', h)
    const socket = FakeSocket.last
    socket.open()
    socket.receive({ t: 'ready' })
    socket.receive({ t: 'state', locked: true, elevated: false, window: null })
    socket.receive({ t: 'bye', reason: 'idle' })
    socket.close()
    expect(h.onReady).toHaveBeenCalled()
    expect(h.onState).toHaveBeenCalledWith({ locked: true, elevated: false, window: null })
    expect(h.onEnd).toHaveBeenCalledExactlyOnceWith('idle')
  })

  it('ends once when the phone closes it', () => {
    const h = handlers()
    const link = new InputLink('t', h)
    FakeSocket.last.open()
    link.close()
    expect(h.onEnd).toHaveBeenCalledExactlyOnceWith('phone')
  })

  it('has words for every reason', () => {
    expect(endMessage('idle')).toMatch(/5 minutes/)
    expect(endMessage('something-new')).toBe('The connection dropped.')
  })
})
