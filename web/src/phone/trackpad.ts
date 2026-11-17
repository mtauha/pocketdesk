import type { MouseButton } from '../lib/api/input'

/** Where gestures go. {@link InputLink} implements it. */
export interface PointerSink {
  moveBy(dx: number, dy: number): void
  scrollBy(dx: number, dy: number): void
  button(b: MouseButton, a: 'down' | 'up' | 'click'): void
}

export interface TouchPoint { id: number; x: number; y: number }

/** Movement under this (CSS px) still counts as a tap. */
export const SLOP = 8
/** A tap is shorter than this (ms). */
export const TAP_MS = 250
/** A second touch within this (ms) of a tap turns it into a double-click or a drag, so the first click waits this long. */
export const DOUBLE_TAP_MS = 220
/** Wheel units per px of two-finger travel (120 = one notch ≈ 3 lines). */
export const SCROLL_GAIN = 3

/**
 * Pointer acceleration: slow movement is precise, quick flicks cross the screen. `speed` is px/ms.
 * Windows adds its own "Enhance pointer precision" curve on top when that's on.
 */
export function accelerate(delta: number, speed: number): number {
  const boost = Math.min(2.5, Math.max(0, speed - 0.1) * 2)
  return delta * 1.5 * (1 + boost)
}

/**
 * Laptop-style trackpad gestures, from raw touches:
 * one finger moves · tap clicks · two-finger tap right-clicks · two-finger drag scrolls (natural direction) ·
 * tap then touch-and-move drags · double tap double-clicks.
 * The first tap's click waits {@link DOUBLE_TAP_MS} so that tap-then-drag never reaches Windows as a double-click.
 */
export class TrackpadGestures {
  private readonly points = new Map<number, { x: number; y: number }>()
  private fingers = 0
  private startedAt = 0
  private lastAt = 0
  private travel = 0
  private afterTap = false
  private dragging = false
  private pendingClick: ReturnType<typeof setTimeout> | null = null
  private readonly sink: PointerSink

  constructor(sink: PointerSink) {
    this.sink = sink
  }

  start(touches: TouchPoint[], at: number) {
    if (this.points.size === 0) {
      this.fingers = touches.length
      this.startedAt = at
      this.travel = 0
      this.dragging = false
      this.afterTap = this.pendingClick !== null
      if (this.pendingClick !== null) clearTimeout(this.pendingClick)
      this.pendingClick = null
    }
    this.fingers = Math.max(this.fingers, touches.length)
    this.lastAt = at
    for (const t of touches) this.points.set(t.id, { x: t.x, y: t.y })
  }

  move(touches: TouchPoint[], at: number) {
    let dx = 0
    let dy = 0
    let n = 0
    for (const t of touches) {
      const before = this.points.get(t.id)
      if (!before) continue
      dx += t.x - before.x
      dy += t.y - before.y
      n++
      this.points.set(t.id, { x: t.x, y: t.y })
    }
    const dt = Math.max(at - this.lastAt, 8)
    this.lastAt = at
    if (n === 0) return
    dx /= n
    dy /= n
    this.travel += Math.hypot(dx, dy)

    if (n === 1 && this.fingers === 1) {
      if (this.afterTap && !this.dragging && this.travel >= SLOP) {
        this.sink.button('left', 'down')
        this.dragging = true
      }
      const speed = Math.hypot(dx, dy) / dt
      this.sink.moveBy(accelerate(dx, speed), accelerate(dy, speed))
    } else if (n === 2 && this.travel >= SLOP) {
      // Natural scrolling: content follows the fingers. Windows wheel: + is up / right.
      this.sink.scrollBy(-dx * SCROLL_GAIN, dy * SCROLL_GAIN)
    }
  }

  end(remaining: TouchPoint[], at: number) {
    const left = new Set(remaining.map((t) => t.id))
    for (const id of [...this.points.keys()]) if (!left.has(id)) this.points.delete(id)
    if (this.points.size > 0) return

    const tap = at - this.startedAt < TAP_MS && this.travel < SLOP
    if (this.dragging) {
      this.sink.button('left', 'up')
    } else if (tap && this.fingers === 1) {
      if (this.afterTap) {
        this.sink.button('left', 'click')
        this.sink.button('left', 'click')
      } else {
        this.pendingClick = setTimeout(() => {
          this.pendingClick = null
          this.sink.button('left', 'click')
        }, DOUBLE_TAP_MS)
      }
    } else {
      if (this.afterTap) this.sink.button('left', 'click') // the held-back first tap still happened
      if (tap && this.fingers === 2) this.sink.button('right', 'click')
    }
    this.dragging = false
    this.afterTap = false
  }

  /** The system took the touches (e.g. a notification): let go of anything held. */
  cancel() {
    if (this.dragging) this.sink.button('left', 'up')
    this.points.clear()
    this.dragging = false
    this.afterTap = false
  }

  /** Delivers a waiting click now (e.g. before closing). */
  flush() {
    if (this.pendingClick === null) return
    clearTimeout(this.pendingClick)
    this.pendingClick = null
    this.sink.button('left', 'click')
  }
}

/**
 * The keyboard is a hidden text field, so iOS autocorrect, predictions, dictation and other languages all work.
 * Each change is turned into backspaces + typed text by comparing the field before and after.
 */
export function diffText(before: string, after: string): { deletes: number; insert: string } {
  let common = 0
  const max = Math.min(before.length, after.length)
  while (common < max && before.charCodeAt(common) === after.charCodeAt(common)) common++
  // Don't cut a surrogate pair in half.
  if (common > 0 && common < before.length) {
    const c = before.charCodeAt(common - 1)
    if (c >= 0xd800 && c <= 0xdbff) common--
  }
  // One Backspace per character the user sees removed (an emoji is two UTF-16 units but one Backspace).
  return { deletes: [...before.slice(common)].length, insert: after.slice(common) }
}

/**
 * The field always starts with this invisible character, so Backspace on an "empty" field still shows up as a
 * change (iOS sends no event when there's nothing to delete).
 */
export const SENTINEL = '​'
