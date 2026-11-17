import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { accelerate, diffText, DOUBLE_TAP_MS, TrackpadGestures, type PointerSink } from './trackpad'

function recorder() {
  const calls: string[] = []
  const sink: PointerSink = {
    moveBy: (dx, dy) => calls.push(`move ${Math.round(dx)},${Math.round(dy)}`),
    scrollBy: (dx, dy) => calls.push(`scroll ${Math.round(dx)},${Math.round(dy)}`),
    button: (b, a) => calls.push(`${b} ${a}`),
  }
  return { calls, gestures: new TrackpadGestures(sink) }
}

const one = (x: number, y: number) => [{ id: 1, x, y }]
const two = (x: number, y: number) => [{ id: 1, x, y }, { id: 2, x: x + 40, y }]

describe('trackpad gestures', () => {
  beforeEach(() => vi.useFakeTimers())
  afterEach(() => vi.useRealTimers())

  it('a tap clicks once the double-tap window has passed', () => {
    const { calls, gestures } = recorder()
    gestures.start(one(10, 10), 0)
    gestures.end([], 80)
    expect(calls).toEqual([])
    vi.advanceTimersByTime(DOUBLE_TAP_MS)
    expect(calls).toEqual(['left click'])
  })

  it('a double tap double-clicks', () => {
    const { calls, gestures } = recorder()
    gestures.start(one(10, 10), 0)
    gestures.end([], 80)
    gestures.start(one(12, 10), 150)
    gestures.end([], 230)
    vi.runAllTimers()
    expect(calls).toEqual(['left click', 'left click'])
  })

  it('tap then touch-and-move drags without a double-click', () => {
    const { calls, gestures } = recorder()
    gestures.start(one(10, 10), 0)
    gestures.end([], 80)
    gestures.start(one(10, 10), 150)
    gestures.move(one(30, 10), 200)
    gestures.move(one(50, 10), 250)
    gestures.end([], 400)
    vi.runAllTimers()
    expect(calls[0]).toBe('left down')
    expect(calls.at(-1)).toBe('left up')
    expect(calls).not.toContain('left click')
  })

  it('one finger moves the pointer, faster movement goes further', () => {
    const { calls, gestures } = recorder()
    gestures.start(one(0, 0), 0)
    gestures.move(one(10, 0), 100) // slow
    gestures.move(one(20, 0), 108) // fast
    gestures.end([], 500)
    const [slow, fast] = calls.map((c) => Number(/move (-?\d+)/.exec(c)![1]))
    expect(slow).toBeGreaterThan(0)
    expect(fast).toBeGreaterThan(slow!)
    vi.runAllTimers()
    expect(calls).not.toContain('left click') // a long, moving touch is not a tap
  })

  it('two-finger tap right-clicks', () => {
    const { calls, gestures } = recorder()
    gestures.start(two(10, 10), 0)
    gestures.end([], 90)
    expect(calls).toEqual(['right click'])
  })

  it('two-finger drag scrolls in the natural direction', () => {
    const { calls, gestures } = recorder()
    gestures.start(two(10, 10), 0)
    gestures.move(two(10, 40), 50) // fingers move down → content down → wheel up (+)
    gestures.end([], 300)
    expect(calls).toEqual(['scroll 0,90'])
  })

  it('a cancelled drag lets go of the button', () => {
    const { calls, gestures } = recorder()
    gestures.start(one(10, 10), 0)
    gestures.end([], 80)
    gestures.start(one(10, 10), 150)
    gestures.move(one(40, 10), 200)
    gestures.cancel()
    expect(calls.at(-1)).toBe('left up')
  })

  it('flush delivers a waiting click right away', () => {
    const { calls, gestures } = recorder()
    gestures.start(one(10, 10), 0)
    gestures.end([], 80)
    gestures.flush()
    expect(calls).toEqual(['left click'])
    vi.runAllTimers()
    expect(calls).toEqual(['left click'])
  })
})

describe('accelerate', () => {
  it('keeps direction and grows with speed, up to a cap', () => {
    expect(accelerate(-4, 0)).toBeLessThan(0)
    expect(accelerate(4, 1)).toBeGreaterThan(accelerate(4, 0.1))
    expect(accelerate(4, 100)).toBe(accelerate(4, 50))
  })
})

describe('diffText', () => {
  it.each([
    ['ab', 'abc', 0, 'c'],
    ['abc', 'ab', 1, ''],
    ['teh', 'the ', 2, 'he '], // autocorrect replaces the word
    ['hi 😀', 'hi ', 1, ''], // one Backspace for an emoji
    ['', 'dictated text', 0, 'dictated text'],
    ['same', 'same', 0, ''],
  ])('%j → %j', (before, after, deletes, insert) => {
    expect(diffText(before, after)).toEqual({ deletes, insert })
  })
})
