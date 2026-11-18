import type { Control } from '../lib/api/windows'
import type { Block } from './screen-layout'

/**
 * The window as it reads on the laptop: each region with its name, each line with its text and controls side by side.
 * Controls show their state (on/off, value, expanded) and open their actions when tapped — nothing is pressed by
 * scrolling past it.
 */
export function ScreenView({ blocks, onControl, picking }: { blocks: Block[]; onControl: (c: Control) => void; picking: boolean }) {
  if (blocks.length === 0) return <p className="px-4 py-4 text-muted">Nothing readable on screen.</p>
  return (
    <div className="px-4 py-3">
      {blocks.map((b, i) => (
        <section key={i} className={i > 0 ? 'mt-4 border-t border-muted/15 pt-3' : ''}>
          {b.heading && <h3 className="mb-1.5 text-xs font-medium tracking-wide text-muted uppercase [overflow-wrap:anywhere]">{b.heading}</h3>}
          {b.rows.map((r, j) => (
            <div key={j} className={`flex flex-wrap items-center gap-x-2.5 gap-y-1.5 py-0.5 text-[15px] leading-snug ${r.gapBefore ? 'mt-2.5' : ''}`}>
              {r.pieces.map((p, k) =>
                p.kind === 'text'
                  ? <span key={k} className="[overflow-wrap:anywhere]">{p.text}</span>
                  : <Chip key={k} control={p.control} picking={picking} onClick={() => onControl(p.control)} />,
              )}
            </div>
          ))}
        </section>
      ))}
    </div>
  )
}

function Chip({ control: c, onClick, picking }: { control: Control; onClick: () => void; picking: boolean }) {
  const base = `inline-flex max-w-full min-h-8 items-center gap-1.5 rounded-lg px-2.5 py-1 text-left text-[14px] transition-colors active:opacity-70 ${c.enabled ? '' : 'opacity-40'} ${picking ? 'ring-2 ring-accent/50' : ''}`
  const name = <span className="min-w-0 [overflow-wrap:anywhere]">{c.name}</span>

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
