import type { Control } from '../lib/api/windows'
import type { ControlLeaf, Leaf, View } from './screen-layout'

/**
 * The window as it reads on the laptop: parts stacked in order, tiles as cards, each line with its text and controls
 * side by side, big text big. Controls show their state and open their actions when tapped — nothing is pressed just
 * by scrolling past it.
 */
export function ScreenView({ view, onControl, picking }: { view: View | null; onControl: (c: Control) => void; picking: boolean }) {
  if (!view) return <p className="px-4 py-4 text-muted">Nothing readable on screen.</p>
  return <div className="px-4 py-3"><Part view={view} onControl={onControl} picking={picking} /></div>
}

function Part({ view, onControl, picking }: { view: View; onControl: (c: Control) => void; picking: boolean }) {
  switch (view.kind) {
    case 'line':
      return (
        <div className="flex flex-wrap items-center gap-x-2 gap-y-1.5 py-0.5 leading-snug">
          {view.items.map((leaf, i) => <Piece key={i} leaf={leaf} onControl={onControl} picking={picking} />)}
        </div>
      )
    case 'stack':
      return (
        <div className={view.divided ? 'divide-y divide-muted/15 [&>*]:py-2.5 [&>*:first-child]:pt-0 [&>*:last-child]:pb-0' : 'space-y-1'}>
          {view.children.map((c, i) => <Part key={i} view={c} onControl={onControl} picking={picking} />)}
        </div>
      )
    case 'cards':
      return (
        <div className="my-1 grid grid-cols-2 gap-2">
          {view.children.map((c, i) => (
            <div key={i} className="min-w-0 rounded-xl bg-surface p-2.5">
              <Part view={c} onControl={onControl} picking={picking} />
            </div>
          ))}
        </div>
      )
    case 'section':
      return (
        <section className="my-2">
          {view.heading && <h3 className="mb-1 text-xs font-medium tracking-wide text-muted uppercase [overflow-wrap:anywhere]">{view.heading}</h3>}
          <Part view={view.body} onControl={onControl} picking={picking} />
        </section>
      )
  }
}

const textStyle = {
  small: 'text-[13px] text-muted',
  normal: 'text-[15px]',
  large: 'text-[17px] font-semibold',
  huge: 'text-[22px] font-semibold tabular-nums',
} as const

function Piece({ leaf, onControl, picking }: { leaf: Leaf; onControl: (c: Control) => void; picking: boolean }) {
  if (leaf.kind === 'text') return <span className={`min-w-0 [overflow-wrap:anywhere] ${textStyle[leaf.size]}`}>{leaf.text}</span>
  return <Chip leaf={leaf} picking={picking} onClick={() => onControl(leaf.control)} />
}

function Chip({ leaf, onClick, picking }: { leaf: ControlLeaf; onClick: () => void; picking: boolean }) {
  const c = leaf.control
  const base = `inline-flex max-w-full min-h-8 items-center gap-1.5 rounded-lg px-2.5 py-1 text-left text-[14px] transition-colors active:opacity-70 ${c.enabled ? '' : 'opacity-40'} ${picking ? 'ring-2 ring-accent/50' : ''}`
  const name = (
    <span className="min-w-0 [overflow-wrap:anywhere]">
      {c.name}
      {leaf.caption && <span className="ml-1 font-normal opacity-70">{leaf.caption}</span>}
    </span>
  )

  if (c.actions.includes('set-value')) {
    return (
      <button type="button" onClick={onClick} className={`${base} min-w-32 border border-muted/30 bg-surface`} aria-label={`${c.name}: ${c.value || 'empty'}`}>
        <span className={`min-w-0 [overflow-wrap:anywhere] ${c.value ? '' : 'text-muted'}`}>{c.value ? c.value.slice(0, 120) : c.name}</span>
      </button>
    )
  }
  if (c.actions.includes('toggle')) {
    return (
      <button type="button" onClick={onClick} className={`${base} bg-muted/10`} aria-label={`${c.name}: ${c.toggled ? 'on' : 'off'}`}>
        <span aria-hidden className={`h-3.5 w-6 shrink-0 rounded-full p-px transition-colors ${c.toggled ? 'bg-ok' : 'bg-muted/40'}`}>
          <span className={`block h-3 w-3 rounded-full bg-white transition-transform ${c.toggled ? 'translate-x-2.5' : ''}`} />
        </span>
        {name}
      </button>
    )
  }
  if (c.actions.includes('expand')) {
    return (
      <button type="button" onClick={onClick} className={`${base} bg-muted/10`}>
        <span aria-hidden className="text-muted">{c.expanded ? '▾' : '▸'}</span>
        {name}
      </button>
    )
  }
  if (!c.actions.includes('invoke') && c.actions.includes('select')) {
    return (
      <button type="button" onClick={onClick} className={`${base} ${c.selected ? 'bg-accent text-white' : 'bg-muted/10'}`} aria-pressed={c.selected ?? false}>
        {name}
      </button>
    )
  }
  return (
    <button type="button" onClick={onClick} className={`${base} bg-accent/12 font-medium text-accent`}>
      {name}
    </button>
  )
}
