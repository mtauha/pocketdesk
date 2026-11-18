import type { Control, ScreenNode, Snapshot } from '../lib/api/windows'

/**
 * Rebuilds a laptop window as a small page for the phone (SPEC › windows, r7.3).
 *
 * The laptop sends the window as the app nests it (`screen`): text and controls inside the app's own boxes. Those
 * boxes separate the big parts (a sidebar from the content), but inside a box web and Electron apps often hand over
 * one long flat list. So inside each box the pieces are split by the empty space between them, the way you'd read
 * the screen: first into horizontal bands, then each band into columns, again and again. Narrow columns that hold
 * several lines (stat tiles, cards) become cards; wide ones (a sidebar beside content) are stacked; pieces that touch
 * on one line ("Good", ",", "Alex") are read as one line.
 *
 * Clean-up, because apps repeat themselves: text inside a control's box is that control's caption; text inside
 * another text's box that says the same thing is a duplicate; empty or zero-sized things are dropped.
 */

interface Box { x: number; y: number; w: number; h: number }
export type TextLeaf = { kind: 'text'; text: string; box: Box; size: 'small' | 'normal' | 'large' | 'huge' }
export type ControlLeaf = { kind: 'control'; control: Control; caption: string | null; box: Box }
export type Leaf = TextLeaf | ControlLeaf

export type View =
  | { kind: 'line'; items: Leaf[] }
  | { kind: 'stack'; children: View[]; divided: boolean }
  | { kind: 'cards'; children: View[] }
  | { kind: 'section'; heading: string | null; body: View }

/** Gaps (pixels) that separate bands and columns. Smaller gaps are the spacing inside one line or block. */
const ROW_GAP = 3
const COLUMN_GAP = 20
const SLACK = 3

/** Box types whose name reads as a heading. Panes, documents and windows usually just repeat the title. */
const NAMED_REGIONS = new Set(['ToolBar', 'MenuBar', 'StatusBar', 'Tab', 'List', 'Table', 'Tree', 'DataGrid', 'Group', 'Header'])

const inside = (a: Box, b: Box) =>
  a.x >= b.x - SLACK && a.y >= b.y - SLACK && a.x + a.w <= b.x + b.w + SLACK && a.y + a.h <= b.y + b.h + SLACK
const squash = (s: string) => s.toLowerCase().replace(/\s+/g, '')
const placed = (n: { w: number; h: number }) => n.w > 0 && n.h > 0
const boxOf = (n: Box): Box => ({ x: n.x, y: n.y, w: n.w, h: n.h })

/** Joins pieces of one line: no space before punctuation or after an opening bracket. */
export function joinPieces(parts: string[]): string {
  return parts.reduce((out, p) => (out === '' ? p : /^[,.!?:;)\]%]/.test(p) || /[([]$/.test(out) ? out + p : `${out} ${p}`), '')
}

interface Context { controls: Map<string, Control>; body: number; width: number }

/**
 * How big a text looks next to the window's body text. Only text that fits on one line gets bigger: a paragraph
 * wrapped over two lines is tall, not large. (A line of text is roughly 0.375 × its height wide per character.)
 */
export function sizeOf(h: number, w: number, text: string, body: number): TextLeaf['size'] {
  const wrapped = w < 0.6 * 0.375 * h * text.length
  if (h <= body * 0.8) return 'small'
  if (wrapped) return 'normal'
  if (h >= body * 1.8) return 'huge'
  if (h >= body * 1.35) return 'large'
  return 'normal'
}

function allLeaves(n: ScreenNode): ScreenNode[] {
  return n.kind === 'group' ? (n.children ?? []).flatMap(allLeaves) : [n]
}

/** A box holding only bits of text on one line (e.g. "Good Evening" + ","), read as one text. */
function inlineText(n: ScreenNode, ctx: Context): TextLeaf | null {
  const leaves = allLeaves(n).filter(placed)
  if (leaves.length === 0 || leaves.some((l) => l.kind !== 'text' || !l.text?.trim())) return null
  const top = Math.min(...leaves.map((l) => l.y))
  const bottom = Math.max(...leaves.map((l) => l.y + l.h))
  const tallest = Math.max(...leaves.map((l) => l.h))
  if (bottom - top > tallest * 1.5) return null
  const sorted = [...leaves].sort((a, b) => a.x - b.x)
  const left = sorted[0]!.x
  const right = Math.max(...sorted.map((l) => l.x + l.w))
  const text = joinPieces(sorted.map((l) => l.text!.trim()))
  return { kind: 'text', text, box: { x: left, y: top, w: right - left, h: bottom - top }, size: sizeOf(tallest, right - left, text, ctx.body) }
}

/** Drops duplicates and folds captions into their controls. Keeps order. */
export function tidy(leaves: Leaf[]): Leaf[] {
  const out: Leaf[] = []
  for (const leaf of leaves) {
    if (leaf.kind === 'text') {
      const words = squash(leaf.text)
      // Inside a control: its caption. If it only repeats the control's name, drop it; otherwise show it with the control.
      const host = out.find((o): o is ControlLeaf => o.kind === 'control' && inside(leaf.box, o.box))
      if (host) {
        if (!squash(host.control.name).includes(words)) host.caption = joinPieces([host.caption ?? '', leaf.text].filter(Boolean))
        continue
      }
      // The same words again in the same place, or a piece of a text that's already there.
      const twin = out.find((o): o is TextLeaf =>
        o.kind === 'text' && (inside(leaf.box, o.box) || inside(o.box, leaf.box)) && (squash(o.text).includes(words) || words.includes(squash(o.text))))
      if (twin) {
        if (words.length > squash(twin.text).length) Object.assign(twin, { text: leaf.text, box: leaf.box, size: leaf.size })
        continue
      }
    }
    out.push(leaf)
  }
  return out
}

/**
 * Splits pieces at the gaps along one axis that are at least `gap` wide AND at least half the widest such gap — so
 * a grid of tiles is first cut between its rows of tiles, not between the lines inside a tile. Boxes are trimmed a
 * little first: apps often let neighbouring boxes overlap by a pixel or two. Also says how wide the widest gap was.
 */
function split(leaves: Leaf[], axis: 'x' | 'y', gap: number): { groups: Leaf[][]; widest: number } {
  const size = (l: Leaf) => (axis === 'x' ? l.box.w : l.box.h)
  const trim = (l: Leaf) => Math.min(SLACK, size(l) / 4)
  const start = (l: Leaf) => (axis === 'x' ? l.box.x : l.box.y) + trim(l)
  const end = (l: Leaf) => (axis === 'x' ? l.box.x + l.box.w : l.box.y + l.box.h) - trim(l)
  const sorted = [...leaves].sort((a, b) => start(a) - start(b))

  // The empty space before each piece (−∞ when it overlaps what came before).
  const before: number[] = []
  let reach = -Infinity
  for (const l of sorted) {
    before.push(start(l) - reach)
    reach = Math.max(reach, end(l))
  }
  const widest = Math.max(0, ...before.slice(1).filter((g) => g >= gap))
  const cut = Math.max(gap, widest / 2)

  const groups: Leaf[][] = []
  sorted.forEach((l, i) => {
    if (i === 0 || before[i]! < cut) (groups[groups.length - 1] ?? groups[groups.push([]) - 1]!).push(l)
    else groups.push([l])
  })
  return { groups, widest }
}

const span = (ls: Leaf[]) => Math.max(...ls.map((l) => l.box.x + l.box.w)) - Math.min(...ls.map((l) => l.box.x))

/** Reads a set of pieces the way the eye would: bands top to bottom, columns left to right. */
export function arrange(leaves: Leaf[], width: number, depth = 0): View {
  const line = (): View => ({ kind: 'line', items: [...leaves].sort((a, b) => a.box.x - b.box.x || a.box.y - b.box.y) })
  if (leaves.length <= 1 || depth > 12) return line()

  // Cut along the widest gap first: tiles 50 px apart are columns even if their lines happen to line up.
  const bands = split(leaves, 'y', ROW_GAP)
  const cols = split(leaves, 'x', COLUMN_GAP)
  if (bands.groups.length > 1 && !(cols.groups.length > 1 && cols.widest > bands.widest)) {
    return { kind: 'stack', children: bands.groups.map((b) => arrange(b, width, depth + 1)), divided: false }
  }
  const columns = cols.groups
  if (columns.length <= 1) return line()
  const views = columns.map((c) => arrange(c, width, depth + 1))
  if (views.every((v) => v.kind === 'line')) return line() // spread out along one line: still one line
  // Tiles inside tiles read as one set of cards.
  if (columns.every((c) => span(c) <= width * 0.45)) return { kind: 'cards', children: views.flatMap((v) => (v.kind === 'cards' ? v.children : [v])) }
  return { kind: 'stack', children: views, divided: true }
}

function view(group: ScreenNode, ctx: Context, top: boolean): View | null {
  const parts: View[] = []
  let run: Leaf[] = []
  const flush = () => {
    const tidied = tidy(run)
    if (tidied.length) parts.push(arrange(tidied, ctx.width))
    run = []
  }

  for (const child of group.children ?? []) {
    if (child.kind === 'group') {
      const merged = inlineText(child, ctx)
      if (merged) { run.push(merged); continue }
      flush()
      const inner = view(child, ctx, false)
      if (inner) parts.push(inner)
      continue
    }
    if (!placed(child)) continue
    if (child.kind === 'control') {
      const control = child.controlId ? ctx.controls.get(child.controlId) : undefined
      if (control) run.push({ kind: 'control', control, caption: null, box: boxOf(child) })
    } else if (child.text?.trim()) {
      run.push({ kind: 'text', text: child.text.trim(), box: boxOf(child), size: sizeOf(child.h, child.w, child.text.trim(), ctx.body) })
    }
  }
  flush()

  if (parts.length === 0) return null
  const body: View = parts.length === 1 ? parts[0]! : { kind: 'stack', children: parts, divided: false }
  const heading = !top && group.name && group.type && NAMED_REGIONS.has(group.type) ? group.name : null
  return heading ? { kind: 'section', heading, body } : body
}

export function buildScreen(snapshot: Pick<Snapshot, 'texts' | 'controls' | 'screen'>): View | null {
  const controls = new Map(snapshot.controls.map((c) => [c.controlId, c]))
  if (!snapshot.screen) {
    // An older laptop agent: one text per line, then the controls.
    const items: Leaf[] = [
      ...snapshot.texts.map((text, i): Leaf => ({ kind: 'text', text, box: { x: 0, y: i, w: 1, h: 1 }, size: 'normal' })),
      ...snapshot.controls.map((control, i): Leaf => ({ kind: 'control', control, caption: null, box: { x: 0, y: snapshot.texts.length + i, w: 1, h: 1 } })),
    ]
    return items.length ? { kind: 'stack', children: items.map((l) => ({ kind: 'line', items: [l] })), divided: false } : null
  }
  // Body text size: the lower quartile of text heights, counting each spot once (apps repeat text in place).
  const seen = new Set<string>()
  const heights = allLeaves(snapshot.screen)
    .filter((l) => l.kind === 'text' && placed(l) && !seen.has(`${l.x},${l.y}`) && seen.add(`${l.x},${l.y}`))
    .map((l) => l.h).sort((a, b) => a - b)
  const body = heights.length ? heights[Math.floor(heights.length / 4)]! : 18
  const width = snapshot.screen.w > 0 ? snapshot.screen.w : 1000
  return view(snapshot.screen, { controls, body, width }, true)
}
