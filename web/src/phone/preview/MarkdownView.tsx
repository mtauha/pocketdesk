import { marked } from 'marked'
import { useState } from 'react'
import { sanitizeDocument } from '../../lib/sanitize'
import { Loading, ScrollArea, TextView } from './TextView'
import { useFileText } from './use-async'

/** Markdown rendered as a document, with a Preview | Source switch like Claude's file view. */
export default function MarkdownView({ file }: { file: File }) {
  const text = useFileText(file)
  const [view, setView] = useState<'preview' | 'source'>('preview')
  const tab = (id: 'preview' | 'source', label: string) => (
    <button
      type="button"
      role="tab"
      aria-selected={view === id}
      onClick={() => setView(id)}
      className={`min-h-[34px] rounded-lg text-sm font-semibold transition-colors ${view === id ? 'bg-card shadow-sm' : 'text-muted hover:text-ink'}`}
    >
      {label}
    </button>
  )
  return (
    <div className="flex h-full flex-col">
      <div className="px-4 pb-3">
        <div role="tablist" aria-label="View" className="grid grid-cols-2 gap-0.5 rounded-[10px] bg-muted/15 p-0.5">
          {tab('preview', 'Preview')}
          {tab('source', 'Source')}
        </div>
      </div>
      <div className="min-h-0 flex-1 border-t border-muted/15">
        <ScrollArea>
          {text === null ? <Loading />
            : view === 'source' ? <TextView text={text} />
            : <DocumentCard html={sanitizeDocument(marked.parse(text, { async: false, gfm: true }))} />}
        </ScrollArea>
      </div>
    </div>
  )
}

/** Sanitised document HTML on a card (Markdown and Word). */
export function DocumentCard({ html }: { html: string }) {
  // The HTML has been through sanitizeDocument: no scripts, styles, forms or outside pictures.
  return <div className="doc-content rounded-[14px] border border-muted/15 bg-card px-5 py-5" dangerouslySetInnerHTML={{ __html: html }} />
}
