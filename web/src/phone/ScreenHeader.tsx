import { navigate } from '../lib/router'

/** Large title that collapses into a compact glass header on scroll (iOS 26 scroll-driven animation). */
export function ScreenHeader({ title, back }: { title: string; back?: { label: string; path: string } }) {
  return (
    <>
      <header className="header-surface sticky top-0 z-10 -mx-4 border-b px-4 pt-[max(8px,env(safe-area-inset-top))] pb-2">
        <div className="relative flex min-h-9 items-center justify-center">
          {back && (
            <button
              type="button"
              onClick={() => (history.length > 1 ? history.back() : navigate(back.path))}
              className="absolute left-0 flex min-h-11 items-center gap-0.5 pr-3 text-[17px] text-accent"
            >
              <svg viewBox="0 0 24 24" className="h-6 w-6" fill="none" stroke="currentColor" strokeWidth="2.2" aria-hidden>
                <path d="M15 5l-7 7 7 7" strokeLinecap="round" strokeLinejoin="round" />
              </svg>
              {back.label}
            </button>
          )}
          <p className="compact-title truncate px-20 text-[17px] font-semibold" aria-hidden>{title}</p>
        </div>
      </header>
      <h1 className="large-title mt-1 mb-4 text-[34px] leading-tight font-bold tracking-tight">{title}</h1>
    </>
  )
}
