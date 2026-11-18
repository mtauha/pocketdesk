import type { Control, ScreenItem, Snapshot } from '../lib/api/windows'

/**
 * Turns a window snapshot into something that reads like the window: sections (the named regions it's built from)
 * made of rows, each row the text and controls that sit side by side on the laptop screen. Pure, so it's tested alone.
 *
 * Items arrive in UI Automation order, which follows the app's own structure (a sidebar's items come together, then
 * the content's). Rows are only formed from items that are next to each other in that order AND on the same line on
 * screen — so a sidebar and the content beside it never get shuffled into each other.
 */

export type Piece = { kind: 'text'; text: string } | { kind: 'control'; control: Control }
export interface Row { pieces: Piece[]; gapBefore: boolean }
export interface Block { heading: string | null; rows: Row[] }

/** Containers that read as a region of the window, so they get a heading. List items, cells and the like don't. */
const REGIONS = new Set(['Group', 'Pane', 'Tab', 'TabItem', 'List', 'Tree', 'Table', 'DataGrid', 'ToolBar', 'MenuBar', 'StatusBar', 'Document', 'Window', 'Header'])

/** The section key and its heading: the path down to the deepest region. */
export function regionOf(section: string): { key: string; heading: string | null } {
  const parts = section ? section.split(' › ') : []
  for (let i = parts.length - 1; i >= 0; i--) {
    const [type, ...rest] = parts[i]!.split(':')
    if (REGIONS.has(type!)) return { key: parts.slice(0, i + 1).join(' › '), heading: rest.join(':').trim() || null }
  }
  return { key: '', heading: null }
}

/** Is `b` on the same line as `a`? (Its middle falls within a's height, with a little slack.) */
export function sameLine(a: ScreenItem, b: ScreenItem): boolean {
  const mid = b.y + b.h / 2
  const slack = Math.max(4, Math.min(a.h, b.h) * 0.25)
  return mid >= a.y - slack && mid <= a.y + a.h + slack
}

type Placed = { piece: Piece; x: number }
type RowDraft = { placed: Placed[]; head: ScreenItem; gapBefore: boolean }
type BlockDraft = { key: string; heading: string | null; rows: RowDraft[] }

export function buildScreen(snapshot: Pick<Snapshot, 'texts' | 'controls' | 'layout'>): Block[] {
  const controls = new Map(snapshot.controls.map((c) => [c.controlId, c]))

  // An agent that sends no layout: one text per row, then the controls.
  const items: ScreenItem[] = snapshot.layout ?? [
    ...snapshot.texts.map((text, i) => ({ kind: 'text' as const, section: '', x: 0, y: i * 20, w: 100, h: 16, text })),
    ...snapshot.controls.map((c, i) => ({ kind: 'control' as const, section: c.ancestorPath, x: 0, y: (snapshot.texts.length + i) * 20, w: 100, h: 16, controlId: c.controlId })),
  ]

  const drafts: BlockDraft[] = []
  let lastBottom = 0
  let lastWords = ''

  for (const item of items) {
    let piece: Piece | null = null
    if (item.kind === 'control') {
      const c = item.controlId ? controls.get(item.controlId) : undefined
      if (c) piece = { kind: 'control', control: c }
    } else if (item.text?.trim()) {
      piece = { kind: 'text', text: item.text.trim() }
    }
    if (!piece) continue
    const words = piece.kind === 'text' ? piece.text : piece.control.name.trim()
    if (piece.kind === 'text' && words === lastWords) continue // the same words twice in a row
    lastWords = words

    const region = regionOf(item.section)
    let block = drafts[drafts.length - 1]
    if (!block || block.key !== region.key) {
      block = { key: region.key, heading: region.heading, rows: [] }
      drafts.push(block)
    }

    const row = block.rows[block.rows.length - 1]
    if (row && sameLine(row.head, item)) {
      row.placed.push({ piece, x: item.x })
    } else {
      // A blank line on screen above it, or a jump back up (another column), gets a little space.
      const gapBefore = block.rows.length > 0 && (item.y - lastBottom > Math.max(16, item.h * 1.2) || item.y + item.h < lastBottom - 2 * item.h)
      block.rows.push({ placed: [{ piece, x: item.x }], head: item, gapBefore })
      lastBottom = 0
    }
    lastBottom = Math.max(lastBottom, item.y + item.h)
  }

  const blocks: Block[] = []
  for (const d of drafts) {
    const rows: Row[] = []
    for (const r of d.rows) {
      const ordered = [...r.placed].sort((a, b) => a.x - b.x).map((p) => p.piece)
      // A text that only repeats a control's name on the same row is that control's caption.
      const names = new Set(ordered.flatMap((p) => (p.kind === 'control' ? [p.control.name.trim().toLowerCase()] : [])))
      const pieces = ordered.filter((p) => p.kind === 'control' || !names.has(p.text.toLowerCase()))
      if (pieces.length) rows.push({ pieces, gapBefore: r.gapBefore && rows.length > 0 })
    }
    if (rows.length === 0) continue
    const first = rows[0]!.pieces
    const heading = d.heading && !(first.length === 1 && first[0]!.kind === 'text' && first[0]!.text === d.heading) ? d.heading : null
    // Unnamed regions next to each other read as one.
    const prev = blocks[blocks.length - 1]
    if (prev && heading === null && prev.heading === null) prev.rows.push(...rows.map((r, i) => (i === 0 ? { ...r, gapBefore: true } : r)))
    else blocks.push({ heading, rows })
  }
  return blocks
}
