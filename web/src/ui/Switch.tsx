/** Accessible on/off switch (role="switch") with hover and press feedback. */
export function Switch({ checked, onChange, label, disabled }: { checked: boolean; onChange: (next: boolean) => void; label: string; disabled?: boolean }) {
  return (
    <button
      type="button"
      role="switch"
      aria-checked={checked}
      aria-label={label}
      disabled={disabled}
      onClick={() => onChange(!checked)}
      className={`group relative h-7 w-12 shrink-0 rounded-full transition-colors disabled:opacity-40 ${
        checked ? 'bg-ok hover:brightness-110' : 'bg-muted/40 hover:bg-muted/60'
      }`}
    >
      <span
        className={`absolute top-0.5 left-0.5 h-6 w-6 rounded-full bg-white shadow transition-[translate,scale] group-active:scale-95 ${checked ? 'translate-x-5' : ''}`}
      />
    </button>
  )
}
