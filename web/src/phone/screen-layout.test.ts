import { describe, expect, it } from 'vitest'
import type { Control, ScreenNode } from '../lib/api/windows'
import { buildScreen, joinPieces, type View } from './screen-layout'

const control = (id: string, name: string, over: Partial<Control> = {}): Control => ({
  controlId: id, type: 'Button', name, ancestorPath: '', actions: ['invoke'], enabled: true,
  value: null, toggled: null, expanded: null, selected: null, ...over,
})
const t = (text: string, x: number, y: number, w = 80, h = 18): ScreenNode => ({ kind: 'text', x, y, w, h, text })
const c = (id: string, x: number, y: number, w = 120, h = 34): ScreenNode => ({ kind: 'control', x, y, w, h, controlId: id })
const g = (children: ScreenNode[], name?: string, type = 'Group'): ScreenNode => ({ kind: 'group', x: 0, y: 0, w: 0, h: 0, type, name: name ?? null, children })
const win = (children: ScreenNode[], w = 1400): ScreenNode => ({ kind: 'group', type: 'Window', name: 'App', x: 0, y: 0, w, h: 800, children })

/** A view as indented text: lines joined with " ", controls in [brackets], cards and dividers marked. */
function outline(v: View | null, depth = 0): string[] {
  const pad = '  '.repeat(depth)
  if (!v) return []
  switch (v.kind) {
    case 'line': return [pad + v.items.map((l) => (l.kind === 'text' ? (l.size === 'normal' ? l.text : `${l.text}(${l.size})`) : `[${l.control.name}${l.caption ? ` · ${l.caption}` : ''}]`)).join(' ')]
    case 'stack': return v.divided ? v.children.flatMap((ch, i) => [...(i ? [pad + '---'] : []), ...outline(ch, depth)]) : v.children.flatMap((ch) => outline(ch, depth))
    case 'cards': return v.children.flatMap((ch) => [pad + 'card:', ...outline(ch, depth + 1)])
    case 'section': return [pad + `# ${v.heading}`, ...outline(v.body, depth)]
  }
}

describe('joinPieces', () => {
  it('joins bits of one line like text', () => {
    expect(joinPieces(['Good Evening', ',', 'Alex', '!'])).toBe('Good Evening, Alex!')
    expect(joinPieces(['Wait... (', '3', ')'])).toBe('Wait... (3)')
  })
})

describe('buildScreen', () => {
  it('reads stat tiles side by side as cards, with the big number big', () => {
    const tile = (x: number, label: string, value: string, note: string) => [t(label, x, 192, 140, 18), t(value, x, 215, 200, 30), t(value, x, 215, 99, 30), t(note, x, 249, 200, 34)]
    const v = buildScreen({
      texts: [], controls: [],
      screen: win([g([
        ...tile(776, 'Worked', '06h 31m', 'Clocked-in hours (excludes breaks & screen lock)'),
        ...tile(1032, 'Active', '06h 28m', 'Time spent actively engaging with the system'),
        ...tile(1288, 'Apps %', '1%', 'Of time spent in apps marked as productive'),
      ])]),
    })
    expect(outline(v)).toEqual([
      'card:', '  Worked', '  06h 31m(large)', '  Clocked-in hours (excludes breaks & screen lock)',
      'card:', '  Active', '  06h 28m(large)', '  Time spent actively engaging with the system',
      'card:', '  Apps %', '  1%(large)', '  Of time spent in apps marked as productive',
    ])
  })

  it('flattens tiles inside tiles into one set of cards', () => {
    const v = buildScreen({
      texts: [], controls: [],
      screen: win([g([
        t('Me', 260, 212, 100, 30), t('me@example.com', 260, 248, 170, 16),
        t('Worked', 776, 192, 140, 18), t('6h', 776, 215, 60, 30), t('Active', 1032, 192, 82, 18), t('5h', 1032, 215, 60, 30),
      ])], 1536),
    })
    expect(v?.kind).toBe('cards')
    expect(outline(v).filter((l) => l === 'card:')).toHaveLength(3)
  })

  it('makes one line of fragments, folds captions into buttons, and drops the app’s duplicates', () => {
    const v = buildScreen({
      texts: [],
      controls: [control('brk', 'Take a break'), control('out', 'Clock out')],
      screen: win([g([
        t('APP 0.1.55', 96, 8, 470, 12), t('APP', 288, 7, 61, 13), t('0.1.55', 348, 7, 26, 13),
        g([t('Good Evening', 245, 226, 113, 25), t(',', 357, 226, 5, 25)]),
        g([t('Alex', 366, 223, 53, 28), t('!', 418, 223, 10, 28)]),
        c('brk', 218, 354, 130, 43), t('Wait... (', 253, 366, 48, 19), t('3', 300, 366, 9, 19), t(')', 308, 366, 6, 19),
        c('out', 356, 354, 130, 43), t('Clock out', 380, 366, 70, 19),
        t('Team', 538, 39, 76, 18), t('You are working', 254, 290, 197, 18), t('Quick Links', 50, 565, 90, 18),
      ])], 704),
    })
    expect(outline(v)).toEqual([
      'APP 0.1.55(small)',
      'Team',
      'Good Evening,(large) Alex!(large)',
      'You are working',
      '[Take a break · Wait... (3)] [Clock out]',
      'Quick Links',
    ])
  })

  it('stacks a wide sidebar and the content beside it instead of mixing their lines', () => {
    const v = buildScreen({
      texts: [], controls: [control('a', 'Tasks'), control('b', 'Projects')],
      screen: win([g([
        c('a', 0, 180, 216, 38), c('b', 0, 220, 216, 38),
        g([t('Welcome back', 260, 180, 900, 30), t('Here is your day', 260, 220, 900, 18)]),
      ])]),
    })
    expect(outline(v)).toEqual(['[Tasks]', '[Projects]', 'Welcome back(large)', 'Here is your day'])
  })

  it('names toolbars and lists, not panes or documents, and skips things with no size', () => {
    const v = buildScreen({
      texts: [], controls: [control('back', 'Back'), control('hidden', 'Hidden')],
      screen: win([
        g([c('back', 0, 0, 30, 30), c('hidden', 0, 0, 0, 0)], 'Navigation', 'ToolBar'),
        g([t('Body text', 0, 100), t('More', 0, 130)], 'App', 'Document'),
      ]),
    })
    expect(outline(v)).toEqual(['# Navigation', '[Back]', 'Body text', 'More'])
  })

  it('falls back to one text per line when the laptop sends no tree', () => {
    expect(outline(buildScreen({ texts: ['One', 'Two'], controls: [control('go', 'Go')] }))).toEqual(['One', 'Two', '[Go]'])
  })
})
