import { useQueryClient } from '@tanstack/react-query'
import { useRef, useState } from 'react'
import { ApiError } from '../lib/api/client'
import { downloadFile, folderUrl, formatSize, joinPath, recycle, uploadFile, useListing, type FileEntry } from '../lib/api/files'
import { navigate } from '../lib/router'
import { Button } from '../ui/Button'
import { Sheet } from '../ui/Sheet'
import { ScreenHeader } from './ScreenHeader'
import { Group } from './screens'

type Notice = { tone: 'ok' | 'warn'; text: string } | null
type Transfer = { label: string; fraction: number } | null

const failure = (e: unknown) => {
  if (e instanceof Error && e.name === 'NotAllowedError') return 'Face ID was cancelled.'
  if (e instanceof ApiError) {
    if (e.code === 'too-big-for-recycle-bin') return 'Too big for the Recycle Bin, so it wasn’t deleted.'
    if (e.code === 'no-recycle-bin') return 'That drive has no Recycle Bin, so it wasn’t deleted.'
    if (e.code === 'too-big') return 'Uploads can be up to 500 MB.'
    if (e.code === 'read-only') return 'This folder is read only.'
  }
  return 'That didn’t work. Try again.'
}

const FolderIcon = () => (
  <svg viewBox="0 0 24 24" className="h-7 w-7 shrink-0 text-accent" fill="currentColor" aria-hidden>
    <path d="M3 7.5a2 2 0 0 1 2-2h4.2l2 2H19a2 2 0 0 1 2 2V17a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z" opacity="0.85" />
  </svg>
)

const FileIcon = () => (
  <svg viewBox="0 0 24 24" className="h-7 w-7 shrink-0 text-muted" fill="none" stroke="currentColor" strokeWidth="1.6" aria-hidden>
    <path d="M7 3.5h6.5L18 8v12.5H7z" strokeLinejoin="round" /><path d="M13.5 3.5V8H18" strokeLinejoin="round" />
  </svg>
)

/** One folder inside an allowed root: browse, save/share files, upload, Recycle Bin (SPEC › files). */
export function FolderScreen({ root, path }: { root: string; path: string }) {
  const client = useQueryClient()
  const listing = useListing(root, path)
  const input = useRef<HTMLInputElement>(null)
  const [selected, setSelected] = useState<FileEntry | null>(null)
  const [transfer, setTransfer] = useState<Transfer>(null)
  const [notice, setNotice] = useState<Notice>(null)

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
            onOpen={() => (entry.kind === 'folder' ? navigate(folderUrl(root, joinPath(path, entry.name))) : setSelected(entry))}
          />
        ))}
      </Group>

      {selected && (
        <FileSheet
          entry={selected}
          writable={writable}
          root={root}
          path={joinPath(path, selected.name)}
          onClose={() => setSelected(null)}
          onRecycled={() => { setSelected(null); setNotice({ tone: 'ok', text: `Moved ${selected.name} to the Recycle Bin.` }); refresh() }}
        />
      )}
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
      {entry.kind === 'folder' ? <FolderIcon /> : <FileIcon />}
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

function Progress({ label, fraction }: { label: string; fraction: number }) {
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

type Step = { kind: 'idle' } | { kind: 'downloading'; fraction: number } | { kind: 'ready'; file: File } | { kind: 'confirm-recycle' } | { kind: 'busy' }

/** A file's actions: save or share via the iOS share sheet (never a navigating download), or Recycle Bin. */
function FileSheet({ entry, writable, root, path, onClose, onRecycled }: {
  entry: FileEntry; writable: boolean; root: string; path: string; onClose: () => void; onRecycled: () => void
}) {
  const [step, setStep] = useState<Step>({ kind: 'idle' })
  const [error, setError] = useState('')

  async function share(file: File) {
    if (!navigator.canShare?.({ files: [file] })) {
      setError('This file can’t be shared from here.')
      setStep({ kind: 'idle' })
      return
    }
    try {
      await navigator.share({ files: [file], title: file.name })
      onClose()
    } catch (e) {
      if (e instanceof Error && e.name === 'AbortError') { onClose(); return }
      // The tap that started a long download no longer counts as a gesture; ask for one more tap.
      setStep({ kind: 'ready', file })
    }
  }

  async function download() {
    setError('')
    setStep({ kind: 'downloading', fraction: 0 })
    try {
      const file = await downloadFile(root, path, (fraction) => setStep({ kind: 'downloading', fraction }))
      await share(file)
    } catch {
      setError('The download didn’t finish. Try again.')
      setStep({ kind: 'idle' })
    }
  }

  async function moveToBin() {
    setError('')
    setStep({ kind: 'busy' })
    try {
      await recycle(root, path)
      onRecycled()
    } catch (e) {
      setError(failure(e))
      setStep({ kind: 'idle' })
    }
  }

  const working = step.kind === 'downloading' || step.kind === 'busy'

  return (
    <Sheet labelledBy="file-title" describedBy="file-meta" onDismiss={() => { if (!working) onClose() }} alert={step.kind === 'confirm-recycle'}>
      <div className="mb-5 flex items-center gap-3">
        <FileIcon />
        <div className="min-w-0">
          <h2 id="file-title" className="text-lg font-semibold [overflow-wrap:anywhere]">{entry.name}</h2>
          <p id="file-meta" className="text-sm text-muted">
            {step.kind === 'confirm-recycle'
              ? 'Move this file to the laptop’s Recycle Bin? You can restore it there.'
              : `${formatSize(entry.size)} · ${new Date(entry.modified).toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' })}`}
          </p>
        </div>
      </div>

      {step.kind === 'downloading' && <Progress label="Downloading" fraction={step.fraction} />}
      {error && <p role="status" className="mb-4 rounded-xl bg-danger/15 px-4 py-2.5 text-sm text-danger">{error}</p>}

      <div className="space-y-2.5">
        {step.kind === 'confirm-recycle' ? (
          <>
            <Button variant="danger" onClick={() => void moveToBin()}>Move to Recycle Bin with Face ID</Button>
            <Button variant="secondary" className="border-transparent" onClick={() => setStep({ kind: 'idle' })}>Cancel</Button>
          </>
        ) : step.kind === 'ready' ? (
          <Button onClick={() => void share(step.file)}>Save or share</Button>
        ) : (
          <>
            <Button disabled={working} onClick={() => void download()}>{step.kind === 'downloading' ? 'Downloading…' : 'Save or share'}</Button>
            {writable && (
              <Button variant="danger" className="border-transparent" disabled={working} onClick={() => setStep({ kind: 'confirm-recycle' })}>
                Move to Recycle Bin
              </Button>
            )}
          </>
        )}
      </div>
    </Sheet>
  )
}
