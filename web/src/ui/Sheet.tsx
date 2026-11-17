import type { ReactNode } from 'react'

/** iOS-style bottom sheet over a dimmed backdrop. Tapping the backdrop dismisses it. */
export function Sheet({ labelledBy, describedBy, onDismiss, children, alert }: {
  labelledBy: string; describedBy?: string; onDismiss: () => void; children: ReactNode; alert?: boolean
}) {
  return (
    <div className="fixed inset-0 z-40 flex items-end justify-center">
      <button type="button" aria-label="Close" tabIndex={-1} onClick={onDismiss} className="sheet-backdrop absolute inset-0 bg-black/45" />
      <div
        role={alert ? 'alertdialog' : 'dialog'}
        aria-modal="true"
        aria-labelledby={labelledBy}
        aria-describedby={describedBy}
        className="sheet relative w-full max-w-md rounded-t-3xl bg-card px-5 pt-5 pb-[max(20px,env(safe-area-inset-bottom))] shadow-2xl"
      >
        {children}
      </div>
    </div>
  )
}
