import type { Modifier } from '../lib/api/input'
import { MAX_SCROLL_NOTCHES, type InputScheduleAction } from '../lib/api/schedules'
import { NAMED_KEYS } from './schedule-logic'

const mods: { id: Modifier; label: string }[] = [
  { id: 'ctrl', label: 'Ctrl' }, { id: 'alt', label: 'Alt' }, { id: 'shift', label: 'Shift' }, { id: 'win', label: 'Win' },
]

const CHARACTER = '__char'

/** Edits what a scheduled keyboard or mouse action does. */
export function InputActionEditor({ action, onChange }: { action: InputScheduleAction; onChange: (a: InputScheduleAction) => void }) {
  const field = 'w-full rounded-xl bg-surface px-3 text-[16px] text-ink'
  switch (action.kind) {
    case 'type':
      return (
        <label className="mb-4 block text-xs text-muted">
          Text to type
          <textarea
            value={action.value}
            onChange={(e) => onChange({ ...action, value: e.target.value })}
            rows={3}
            aria-label="Text to type"
            placeholder="Typed into whatever is in front on the laptop"
            className={`${field} mt-1 resize-none py-2`}
          />
        </label>
      )
    case 'key': {
      const named = NAMED_KEYS.some((k) => k.name === action.name)
      return (
        <div className="mb-4 space-y-2">
          <div className="flex gap-2">
            <select
              aria-label="Key"
              value={named ? action.name : CHARACTER}
              onChange={(e) => onChange({ ...action, name: e.target.value === CHARACTER ? '' : e.target.value })}
              className={`${field} min-h-11 flex-1`}
            >
              {NAMED_KEYS.map((k) => <option key={k.name} value={k.name}>{k.label}</option>)}
              <option value={CHARACTER}>A letter or character…</option>
            </select>
            {!named && (
              <input
                aria-label="Character"
                value={action.name}
                maxLength={1}
                autoCapitalize="none"
                autoCorrect="off"
                onChange={(e) => onChange({ ...action, name: e.target.value })}
                placeholder="c"
                className={`${field} min-h-11 w-14 text-center`}
              />
            )}
          </div>
          <div className="flex gap-1.5" role="group" aria-label="Hold down">
            {mods.map((m) => {
              const on = action.mods?.includes(m.id) ?? false
              return (
                <button
                  key={m.id}
                  type="button"
                  aria-pressed={on}
                  onClick={() => onChange({ ...action, mods: on ? (action.mods ?? []).filter((x) => x !== m.id) : [...(action.mods ?? []), m.id] })}
                  className={`min-h-9 flex-1 rounded-lg text-sm font-medium transition-colors ${on ? 'bg-accent text-white' : 'bg-surface text-ink'}`}
                >
                  {m.label}
                </button>
              )
            })}
          </div>
        </div>
      )
    }
    case 'click':
      return (
        <div className="mb-4 space-y-2">
          <Segments
            label="Button"
            value={action.name}
            options={[{ id: 'left', label: 'Left' }, { id: 'right', label: 'Right' }, { id: 'middle', label: 'Middle' }]}
            onChange={(name) => onChange({ ...action, name })}
          />
          <Segments
            label="Clicks"
            value={action.action}
            options={[{ id: 'click', label: 'Single' }, { id: 'double', label: 'Double' }]}
            onChange={(a) => onChange({ ...action, action: a })}
          />
          <p className="px-1 text-xs text-muted">Clicks wherever the pointer is on the laptop at that moment.</p>
        </div>
      )
    case 'scroll':
      return (
        <div className="mb-4 flex items-center gap-2">
          <div className="flex-1">
            <Segments
              label="Direction"
              value={action.action}
              options={[{ id: 'up', label: 'Up' }, { id: 'down', label: 'Down' }]}
              onChange={(a) => onChange({ ...action, action: a })}
            />
          </div>
          <input
            aria-label="Notches"
            inputMode="numeric"
            value={String(action.amount || '')}
            onChange={(e) => onChange({ ...action, amount: Math.min(MAX_SCROLL_NOTCHES, Number(e.target.value.replace(/\D/g, '')) || 0) })}
            className={`${field} min-h-10 w-16 text-center tabular-nums`}
          />
          <span className="text-sm text-muted">notches</span>
        </div>
      )
  }
}

function Segments<T extends string>({ label, value, options, onChange }: {
  label: string; value: T; options: { id: T; label: string }[]; onChange: (v: T) => void
}) {
  return (
    <div role="radiogroup" aria-label={label} className="grid auto-cols-fr grid-flow-col gap-1 rounded-xl bg-surface p-1">
      {options.map((o) => (
        <button
          key={o.id}
          type="button"
          role="radio"
          aria-checked={value === o.id}
          onClick={() => onChange(o.id)}
          className={`min-h-9 rounded-lg text-[15px] font-medium transition-colors ${value === o.id ? 'bg-card shadow-sm' : 'text-muted'}`}
        >
          {o.label}
        </button>
      ))}
    </div>
  )
}
