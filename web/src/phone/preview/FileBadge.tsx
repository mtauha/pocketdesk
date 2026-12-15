import { badgeFor } from '../../lib/preview'

/** A file's type as a small coloured label: a square tile in folder rows, a chip next to the details in a preview. */
export function FileBadge({ name, variant }: { name: string; variant: 'tile' | 'chip' }) {
  const { label, color } = badgeFor(name)
  return variant === 'tile' ? (
    <span aria-hidden className="flex h-7 w-7 shrink-0 items-center justify-center rounded-md text-[9px] font-bold tracking-wide text-white" style={{ background: color }}>
      {label}
    </span>
  ) : (
    <span aria-hidden className="shrink-0 rounded-[5px] px-1.5 py-0.5 text-[11px] font-bold tracking-wide text-white" style={{ background: color }}>
      {label}
    </span>
  )
}
