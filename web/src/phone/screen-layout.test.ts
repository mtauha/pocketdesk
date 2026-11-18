import { describe, expect, it } from 'vitest'
import type { Control, ScreenItem } from '../lib/api/windows'
import { buildScreen, regionOf, type Block } from './screen-layout'

const control = (id: string, name: string, over: Partial<Control> = {}): Control => ({
  controlId: id, type: 'Button', name, ancestorPath: '', actions: ['invoke'], enabled: true,
  value: null, toggled: null, expanded: null, selected: null, ...over,
})
const text = (t: string, x: number, y: number, section = '', h = 16): ScreenItem => ({ kind: 'text', section, x, y, w: 80, h, text: t })
const ctl = (id: string, x: number, y: number, section = '', h = 20): ScreenItem => ({ kind: 'control', section, x, y, w: 60, h, controlId: id })

/** Rows as plain strings, controls in [brackets], for readable assertions. */
const read = (blocks: Block[]) => blocks.map((b) => ({
  heading: b.heading,
  rows: b.rows.map((r) => (r.gapBefore ? '⏎ ' : '') + r.pieces.map((p) => (p.kind === 'text' ? p.text : `[${p.control.name}]`)).join(' ')),
}))

describe('regionOf', () => {
  it('uses the deepest region, not list items or cells', () => {
    expect(regionOf('Pane:Main › Group:Inbox › ListItem:Hello')).toEqual({ key: 'Pane:Main › Group:Inbox', heading: 'Inbox' })
    expect(regionOf('Custom:x')).toEqual({ key: '', heading: null })
    expect(regionOf('Pane:')).toEqual({ key: 'Pane:', heading: null })
  })
})

describe('buildScreen', () => {
  it('puts what sits side by side on one line, left to right', () => {
    const blocks = buildScreen({
      texts: [], controls: [control('save', 'Save'), control('cancel', 'Cancel')],
      layout: [text('Name:', 10, 100), text('Alice', 80, 102), ctl('cancel', 300, 140), ctl('save', 200, 140), text('Footer', 10, 300)],
    })
    expect(read(blocks)).toEqual([{ heading: null, rows: ['Name: Alice', '[Save] [Cancel]', '⏎ Footer'] }])
  })

  it('keeps a sidebar and the content beside it apart', () => {
    const blocks = buildScreen({
      texts: [], controls: [],
      layout: [
        text('Inbox', 0, 100, 'Pane:Folders'), text('Sent', 0, 120, 'Pane:Folders'),
        text('Hello from Bob', 300, 100, 'Pane:Messages'), text('Lunch?', 300, 120, 'Pane:Messages'),
      ],
    })
    expect(read(blocks)).toEqual([
      { heading: 'Folders', rows: ['Inbox', 'Sent'] },
      { heading: 'Messages', rows: ['Hello from Bob', 'Lunch?'] },
    ])
  })

  it('drops repeats: the same words twice, and a button’s own caption', () => {
    const blocks = buildScreen({
      texts: [], controls: [control('ok', 'OK')],
      layout: [text('Ready', 0, 0), text('Ready', 0, 0), ctl('ok', 100, 0), text('OK', 105, 2)],
    })
    expect(read(blocks)).toEqual([{ heading: null, rows: ['Ready [OK]'] }])
  })

  it('skips a heading that just repeats the first line, and controls that are gone', () => {
    const blocks = buildScreen({
      texts: [], controls: [],
      layout: [text('Settings', 0, 0, 'Group:Settings'), ctl('vanished', 0, 30, 'Group:Settings')],
    })
    expect(read(blocks)).toEqual([{ heading: null, rows: ['Settings'] }])
  })

  it('falls back to texts then controls when the laptop sends no layout', () => {
    const blocks = buildScreen({ texts: ['One', 'Two'], controls: [control('go', 'Go')] })
    expect(read(blocks)).toEqual([{ heading: null, rows: ['One', 'Two', '[Go]'] }])
  })
})
