import { useQueryClient } from '@tanstack/react-query'
import { useRef, useState } from 'react'
import { ApiError } from '../lib/api/client'
import { failure, takeFolderNotice } from './file-actions'
import { folderUrl, formatSize, joinPath, uploadFile, useListing, type FileEntry } from '../lib/api/files'
import { previewUrl } from '../lib/preview'
import { navigate } from '../lib/router'
import { FileBadge } from './preview/FileBadge'
import { ScreenHeader } from './ScreenHeader'
import { Group } from './screens'

type Notice = { tone: 'ok' | 'warn'; text: string } | null
type Transfer = { label: string; fraction: number } | null


const FolderIcon = () => (
  <svg viewBox="0 0 24 24" className="h-7 w-7 shrink-0 text-accent" fill="currentColor" aria-hidden>
    <path d="M3 7.5a2 2 0 0 1 2-2h4.2l2 2H19a2 2 0 0 1 2 2V17a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z" opacity="0.85" />
  </svg>
)

/** One folder inside an allowed root: browse, open a file's preview, upload (SPEC › files). */
export function FolderScreen({ root, path }: { root: string; path: string }) {
  const client = useQueryClient()
  const listing = useListing(root, path)
  const input = useRef<HTMLInputElement>(null)
  const [transfer, setTransfer] = useState<Transfer>(null)
  const [notice, setNotice] = useState<Notice>(() => {
    const text = takeFolderNotice()
    return text ? { tone: 'ok', text } : null
  })

  const writable = listing.data?.root.mode === 'read-write'
  const segments = path ? path.split('/') : []
  const title = segments.at(-1) ?? listing.data?.root.name ?? 'Folder'
  const parent = segments.slice(0, -1).join('/')
  const back = segments.length === 0
    ? { label: 'Files', path: '/files' }
    : { label: segments.length === 1 ? (listing.data?.root.name ?? 'Back') : segments.at(-2)!, path: folderUrl(root, parent) }
  const refresh = () => void client.invalidateQueries({ queryKey: ['files', root, path] })

  async function upload(file: File) {
    setNotice(null)
    setTransfer({ label: `Uploading ${file.name}`, fraction: 0 })
    try {
      const saved = await uploadFile(root, path, file, (fraction) => setTransfer({ label: `Uploading ${file.name}`, fraction }))
      setNotice({ tone: 'ok', text: saved === file.name ? `Uploaded ${saved}.` : `Uploaded as ${saved} (the name was taken).` })
      refresh()
    } catch (e) {
      setNotice({ tone: 'warn', text: failure(e) })
    } finally {
      setTransfer(null)
    }
  }

  return (
    <>
      <ScreenHeader title={title} back={back} />

      {writable && (
        <div className="mb-4 flex justify-end">
          <input ref={input} type="file" className="hidden" aria-label="Choose a file to upload" onChange={(e) => {
            const file = e.target.files?.[0]
            e.target.value = ''
            if (file) void upload(file)
          }} />
          <button
            type="button"
            disabled={transfer !== null}
            onClick={() => input.current?.click()}
            className="flex min-h-9 items-center gap-1.5 rounded-full bg-accent/15 px-4 text-sm font-semibold text-accent transition hover:bg-accent/25 active:bg-accent/30 disabled:opacity-40"
          >
            <svg viewBox="0 0 24 24" className="h-4 w-4" fill="none" stroke="currentColor" strokeWidth="2.4" aria-hidden><path d="M12 19V5M5 12l7-7 7 7" strokeLinecap="round" strokeLinejoin="round" /></svg>
            Upload
          </button>
        </div>
      )}

      {transfer && <Progress label={transfer.label} fraction={transfer.fraction} />}
      {notice && (
        <p role="status" className={`mb-4 rounded-xl px-4 py-2.5 text-sm ${notice.tone === 'ok' ? 'bg-ok/15 text-ok' : 'bg-danger/15 text-danger'}`}>{notice.text}</p>
      )}

      <Group footer={listing.data?.truncated ? 'Showing the first 2,000 items.' : listing.data && !writable ? 'This folder is read only.' : undefined}>
        {listing.isPending && <p className="px-4 py-6 text-center text-muted">Loading…</p>}
        {listing.isError && <p className="px-4 py-6 text-center text-danger">{listing.error instanceof ApiError && listing.error.status === 404 ? 'This folder isn’t available.' : 'Couldn’t reach your laptop.'}</p>}
        {listing.data?.entries.length === 0 && <p className="px-4 py-6 text-center text-muted">This folder is empty.</p>}
        {listing.data?.entries.map((entry) => (
          <EntryRow
            key={entry.name}
            entry={entry}
            onOpen={() => navigate(entry.kind === 'folder' ? folderUrl(root, joinPath(path, entry.name)) : previewUrl(root, joinPath(path, entry.name)))}
          />
        ))}
      </Group>

    </>
  )
}

/**
 * A folder or file. Long names (resumes named "Name – Role – Company…") scroll sideways instead of being cut off.
 * It's a div with role="button", not a <button>: iOS won't scroll content inside a real button, and a sideways
 * swipe never counts as a tap.
 */
function EntryRow({ entry, onOpen }: { entry: FileEntry; onOpen: () => void }) {
  const meta = [entry.kind === 'file' ? formatSize(entry.size) : null, new Date(entry.modified).toLocaleDateString(undefined, { day: 'numeric', month: 'short', year: 'numeric' })]
    .filter(Boolean).join(' · ')
  return (
    <div
      role="button"
      tabIndex={0}
      aria-label={`${entry.name}, ${entry.kind === 'folder' ? 'folder' : 'file'}, ${meta}`}
      onClick={onOpen}
      onKeyDown={(e) => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); onOpen() } }}
      className="flex min-h-14 w-full cursor-pointer items-center gap-3 border-b border-muted/15 px-4 py-2.5 text-left transition-colors last:border-b-0 hover:bg-muted/10 active:bg-muted/20"
    >
      {entry.kind === 'folder' ? <FolderIcon /> : <FileBadge name={entry.name} variant="tile" />}
      <div className="min-w-0 flex-1">
        <p className="no-scrollbar overflow-x-auto overscroll-x-contain text-[17px] whitespace-nowrap">{entry.name}</p>
        <p className="truncate text-sm text-muted">{meta}</p>
      </div>
      {entry.kind === 'folder' && (
        <svg viewBox="0 0 24 24" className="h-5 w-5 shrink-0 text-muted/70" fill="none" stroke="currentColor" strokeWidth="2.2" aria-hidden>
          <path d="M9 5l7 7-7 7" strokeLinecap="round" strokeLinejoin="round" />
        </svg>
      )}
    </div>
  )
}

export function Progress({ label, fraction }: { label: string; fraction: number }) {
  return (
    <div className="mb-4 rounded-2xl bg-card px-4 py-3" role="progressbar" aria-label={label} aria-valuemin={0} aria-valuemax={100} aria-valuenow={Math.round(fraction * 100)}>
      <div className="mb-2 flex justify-between gap-3 text-sm">
        <span className="truncate">{label}</span>
        <span className="text-muted tabular-nums">{Math.round(fraction * 100)}%</span>
      </div>
      <div className="h-1.5 overflow-hidden rounded-full bg-muted/20">
        <div className="h-full rounded-full bg-accent transition-[width] duration-200" style={{ width: `${Math.max(2, fraction * 100)}%` }} />
      </div>
    </div>
  )
}
