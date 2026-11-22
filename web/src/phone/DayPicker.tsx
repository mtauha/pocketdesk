import { describeDays, WEEK, WEEKDAYS, WEEKENDS } from '../lib/api/schedules'

const ALL = [0, 1, 2, 3, 4, 5, 6]
const same = (a: number[], b: readonly number[]) => a.length === b.length && b.every((d) => a.includes(d))

/**
 * Pick the days a schedule runs on (SPEC › schedule-days): shortcuts for weekdays, weekends and every day, then
 * Monday to Sunday. The line underneath says it the way the schedule list will ("Mon–Wed", "Weekdays").
 */
export function DayPicker({ days, onChange, emptyText }: { days: number[]; onChange: (days: number[]) => void; emptyText: string }) {
  const toggle = (d: number) => onChange(days.includes(d) ? days.filter((x) => x !== d) : [...days, d])
  const shortcut = (label: string, set: readonly number[]) => {
    const on = same(days, set)
    return (
      <button
        key={label}
        type="button"
        aria-pressed={on}
        onClick={() => onChange(on ? [] : [...set])}
        className={`min-h-9 flex-1 rounded-lg text-[14px] font-medium transition-colors ${on ? 'bg-accent text-white' : 'bg-card text-ink'}`}
      >
        {label}
      </button>
    )
  }
  return (
    <div className="space-y-2">
      <div className="flex gap-1.5 rounded-xl bg-surface p-1">
        {shortcut('Weekdays', WEEKDAYS)}
        {shortcut('Weekends', WEEKENDS)}
        {shortcut('Every day', ALL)}
      </div>
      <div className="grid grid-cols-7 gap-1" role="group" aria-label="Days">
        {WEEK.map(({ day, short }) => {
          const on = days.includes(day)
          return (
            <button
              key={day}
              type="button"
              aria-pressed={on}
              aria-label={short}
              onClick={() => toggle(day)}
              className={`min-h-10 rounded-lg text-[13px] font-medium transition-colors ${on ? 'bg-accent text-white' : 'bg-surface text-muted'}`}
            >
              {short.slice(0, 2)}
            </button>
          )
        })}
      </div>
      <p className="px-1 text-xs text-muted">{days.length ? describeDays(days) : emptyText}</p>
    </div>
  )
}
