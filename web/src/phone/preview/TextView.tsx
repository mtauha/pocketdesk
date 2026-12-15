import type { ReactNode } from 'react'
import { useFileText } from './use-async'

const MAX_LINES = 5000

/** Plain text with line numbers. Long lines scroll sideways instead of wrapping, like the Source view in Claude. */
export function TextView({ text }: { text: string }) {
  const all = text.replace(/\r\n?/g, '\n').split('\n')
  if (all.length > 1 && all.at(-1) === '') all.pop()
  const lines = all.slice(0, MAX_LINES)
  const width = `${String(lines.length).length}ch`
  return (
    <div className="rounded-[14px] border border-muted/15 bg-card py-3.5">
      <div className="no-scrollbar overflow-x-auto overscroll-x-contain">
        <pre className="m-0 w-max min-w-full font-mono text-[13px] leading-[1.7]">
          {lines.map((line, i) => (
            <div key={i} className="flex gap-3 px-3.5">
              <span className="shrink-0 text-right text-muted/80 select-none" style={{ width }}>{i + 1}</span>
              <span>{line || ' '}</span>
            </div>
          ))}
        </pre>
      </div>
      {all.length > MAX_LINES && <p className="mt-3 px-3.5 text-sm text-muted">Showing the first {MAX_LINES.toLocaleString()} of {all.length.toLocaleString()} lines.</p>}
    </div>
  )
}

export function TextFileView({ file }: { file: File }) {
  const text = useFileText(file)
  return <ScrollArea className="border-t border-muted/15">{text === null ? <Loading /> : <TextView text={text} />}</ScrollArea>
}

/** The preview's scrolling body, clear of the home indicator. */
export function ScrollArea({ children, className = '' }: { children: ReactNode; className?: string }) {
  return <div className={`h-full overflow-auto overscroll-contain px-4 pt-4 pb-[max(24px,env(safe-area-inset-bottom))] ${className}`}>{children}</div>
}

export const Loading = () => <p className="py-10 text-center text-muted">Opening…</p>
