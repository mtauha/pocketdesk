import { useQueryClient } from '@tanstack/react-query'
import { Component, lazy, Suspense, useEffect, useState, type ReactNode } from 'react'
import { ApiError } from '../../lib/api/client'
import { downloadFile, folderUrl, formatSize, recycle, useListing } from '../../lib/api/files'
import { extensionOf, kindOf, PREVIEW_LIMIT } from '../../lib/preview'
import { navigate } from '../../lib/router'
import { Button } from '../../ui/Button'
import { Sheet } from '../../ui/Sheet'
import { announceInFolder, failure } from '../file-actions'
import { Progress } from '../FolderScreen'
import { FileBadge } from './FileBadge'
import { ImageView } from './ImageView'
import { Loading, TextFileView } from './TextView'
import { platform } from '../../lib/platform'

// Each viewer brings its own library, fetched the first time that kind of file is opened.
const PdfView = lazy(() => import('./PdfView'))
const DocxView = lazy(() => import('./DocxView'))
const MarkdownView = lazy(() => import('./MarkdownView'))
const SheetView = lazy(() => import('./SheetView'))

type Load = { kind: 'idle' } | { kind: 'downloading'; fraction: number; forShare: boolean } | { kind: 'failed' }

/**
 * A file from the laptop, full screen: back to its folder, the name and details, then the document itself
 * (SPEC › files › preview). Save or share and the Recycle Bin are the buttons at the top right.
 */
export function PreviewScreen({ root, path }: { root: string; path: string }) {
  const client = useQueryClient()
  const segments = path.split('/')
  const name = segments.at(-1)!
  const dir = segments.slice(0, -1).join('/')
  const listing = useListing(root, dir)
  const entry = listing.data?.entries.find((e) => e.kind === 'file' && e.name === name)
  const writable = listing.data?.root.mode === 'read-write'
  const kind = kindOf(name)
  const tooBig = (entry?.size ?? 0) > PREVIEW_LIMIT
  const previewable = entry !== undefined && kind !== 'none' && !tooBig

  const [file, setFile] = useState<File | null>(null)
  const [load, setLoad] = useState<Load>({ kind: 'idle' })
  const [attempt, setAttempt] = useState(0)
  const [info, setInfo] = useState('')
  const [notice, setNotice] = useState('')
  const [unviewable, setUnviewable] = useState(false)
  const [menu, setMenu] = useState(false)

  const back = () => (history.length > 1 ? history.back() : navigate(folderUrl(root, dir)))

  // Fetch the file for its preview as soon as we know it can be shown.
  useEffect(() => {
    if (!previewable) return
    const controller = new AbortController()
    downloadFile(root, path, (fraction) => setLoad({ kind: 'downloading', fraction, forShare: false }), controller.signal)
      .then((f) => { setFile(f); setLoad({ kind: 'idle' }) })
      .catch(() => { if (!controller.signal.aborted) setLoad({ kind: 'failed' }) })
    return () => controller.abort()
  }, [previewable, root, path, attempt])

  async function share(f: File) {
    setNotice('')
    if (!navigator.canShare?.({ files: [f] })) { setNotice('This file can’t be shared from here.'); return }
    try {
      await navigator.share({ files: [f], title: f.name })
    } catch (e) {
      // The tap that started a long download no longer counts as a gesture; the next tap shares the kept file.
      if (!(e instanceof Error && e.name === 'AbortError')) setNotice('Downloaded. Tap Save or share again.')
    }
  }

  async function saveOrShare() {
    if (file) return share(file)
    setNotice('')
    setLoad({ kind: 'downloading', fraction: 0, forShare: true })
    try {
      const f = await downloadFile(root, path, (fraction) => setLoad({ kind: 'downloading', fraction, forShare: true }))
      setFile(f)
      setLoad({ kind: 'idle' })
      await share(f)
    } catch {
      setLoad({ kind: 'idle' })
      setNotice('The download didn’t finish. Try again.')
    }
  }

  const downloading = load.kind === 'downloading'
  const details = entry
    ? [formatSize(entry.size), info, new Date(entry.modified).toLocaleDateString(undefined, { day: 'numeric', month: 'short', year: 'numeric' })].filter(Boolean).join(' · ')
    : ''

  let body: ReactNode
  if (listing.isPending) body = <Loading />
  else if (!entry) body = <Message title={listing.isError && !(listing.error instanceof ApiError && listing.error.status === 404) ? 'Couldn’t reach your laptop.' : 'This file isn’t available.'} />
  else if (!previewable || unviewable) {
    body = (
      <NoPreview
        title={tooBig ? 'Too big to preview' : unviewable ? 'This file couldn’t be shown' : extensionOf(name) ? `No preview for .${extensionOf(name)} files` : 'No preview for this file'}
        text={tooBig ? `Previews are for files up to ${formatSize(PREVIEW_LIMIT)}. You can still save it to Files or send it to another app.` : 'You can still save it to Files or send it to another app.'}
        progress={downloading ? load.fraction : null}
        onShare={() => void saveOrShare()}
      />
    )
  } else if (load.kind === 'failed') {
    body = <Message title="The download didn’t finish." action={<Button onClick={() => { setLoad({ kind: 'idle' }); setAttempt((a) => a + 1) }}>Try again</Button>} />
  } else if (!file) {
    body = <Downloading fraction={downloading ? load.fraction : 0} onCancel={back} />
  } else {
    body = (
      <PreviewBoundary key={file.name + file.size} onFail={() => setUnviewable(true)}>
        <Suspense fallback={<Loading />}>
          {kind === 'pdf' ? <PdfView file={file} onInfo={setInfo} />
            : kind === 'docx' ? <DocxView file={file} />
            : kind === 'markdown' ? <MarkdownView file={file} />
            : kind === 'sheet' || kind === 'csv' ? <SheetView file={file} onInfo={setInfo} />
            : kind === 'image' ? <ImageView file={file} onInfo={setInfo} onFail={() => setUnviewable(true)} />
            : <TextFileView file={file} />}
        </Suspense>
      </PreviewBoundary>
    )
  }

  return (
    <div className="fixed inset-0 z-30 flex flex-col bg-surface text-ink">
      <div className="flex items-center justify-between px-2 pt-[max(8px,env(safe-area-inset-top))]">
        <button type="button" onClick={back} className="flex min-h-11 items-center gap-0.5 px-2 text-[17px] text-accent">
          <svg viewBox="0 0 24 24" className="h-6 w-6" fill="none" stroke="currentColor" strokeWidth="2.2" aria-hidden>
            <path d="M15 5l-7 7 7 7" strokeLinecap="round" strokeLinejoin="round" />
          </svg>
          <span className="max-w-40 truncate">{dir ? dir.split('/').at(-1) : (listing.data?.root.name ?? 'Back')}</span>
        </button>
        {entry && (
          <div className="flex gap-1">
            <RoundButton label="Save or share" disabled={downloading} onClick={() => void saveOrShare()}>
              <path d="M12 15V3M7.5 7.5 12 3l4.5 4.5" strokeLinecap="round" strokeLinejoin="round" />
              <path d="M8 10H6a1 1 0 0 0-1 1v9a1 1 0 0 0 1 1h12a1 1 0 0 0 1-1v-9a1 1 0 0 0-1-1h-2" strokeLinecap="round" />
            </RoundButton>
            {writable && (
              <RoundButton label="More actions" onClick={() => setMenu(true)}>
                <circle cx="5.5" cy="12" r="1.3" fill="currentColor" /><circle cx="12" cy="12" r="1.3" fill="currentColor" /><circle cx="18.5" cy="12" r="1.3" fill="currentColor" />
              </RoundButton>
            )}
          </div>
        )}
      </div>

      <div className="px-5 pt-1.5 pb-3.5">
        <h1 className="text-[22px] leading-tight font-bold tracking-tight [overflow-wrap:anywhere]">{name}</h1>
        {entry && (
          <p className="mt-1.5 flex items-center gap-2 text-sm text-muted">
            <FileBadge name={name} variant="chip" />
            <span className="truncate">{details}</span>
          </p>
        )}
        {downloading && load.forShare && previewable && !unviewable && <p className="mt-2 text-sm text-muted">Getting it ready to share…</p>}
        {notice && <p role="status" className="mt-3 rounded-xl bg-danger/15 px-4 py-2.5 text-sm text-danger">{notice}</p>}
      </div>

      <div className="min-h-0 flex-1">{body}</div>

      {menu && entry && (
        <RecycleSheet
          name={name}
          details={details}
          onClose={() => setMenu(false)}
          onRecycle={async () => {
            await recycle(root, path)
            announceInFolder(`Moved ${name} to the Recycle Bin.`)
            void client.invalidateQueries({ queryKey: ['files', root, dir] })
            back()
          }}
        />
      )}
    </div>
  )
}

function RoundButton({ label, onClick, disabled, children }: { label: string; onClick: () => void; disabled?: boolean; children: ReactNode }) {
  return (
    <button
      type="button"
      aria-label={label}
      disabled={disabled}
      onClick={onClick}
      className="flex h-11 w-11 items-center justify-center rounded-full bg-muted/15 text-accent transition hover:bg-muted/25 active:bg-muted/30 disabled:opacity-40"
    >
      <svg viewBox="0 0 24 24" className="h-[21px] w-[21px]" fill="none" stroke="currentColor" strokeWidth="2" aria-hidden>{children}</svg>
    </button>
  )
}

function Downloading({ fraction, onCancel }: { fraction: number; onCancel: () => void }) {
  return (
    <div className="flex h-full flex-col items-center justify-center gap-2 border-t border-muted/15 px-10 pb-20">
      <div className="w-full"><Progress label="Getting it from your laptop" fraction={fraction} /></div>
      <button type="button" onClick={onCancel} className="min-h-11 px-5 text-[17px] text-accent">Cancel</button>
    </div>
  )
}

function NoPreview({ title, text, progress, onShare }: { title: string; text: string; progress: number | null; onShare: () => void }) {
  return (
    <div className="flex h-full flex-col items-center justify-center gap-3 border-t border-muted/15 px-9 pb-20 text-center">
      <svg viewBox="0 0 24 24" className="h-16 w-16 text-muted/80" fill="none" stroke="currentColor" strokeWidth="1.2" aria-hidden>
        <path d="M6 2.5h8.5L19 7v14.5H6z" strokeLinejoin="round" /><path d="M14.5 2.5V7H19" strokeLinejoin="round" />
      </svg>
      <h2 className="mt-1 text-xl font-bold">{title}</h2>
      <p className="text-[15px] leading-snug text-muted">{text}</p>
      <div className="mt-2.5 w-full">
        {progress !== null ? <Progress label="Downloading" fraction={progress} /> : <Button onClick={onShare}>Save or share</Button>}
      </div>
    </div>
  )
}

function Message({ title, action }: { title: string; action?: ReactNode }) {
  return (
    <div className="flex h-full flex-col items-center justify-center gap-4 border-t border-muted/15 px-9 pb-20 text-center">
      <p className="text-[17px] text-muted">{title}</p>
      {action && <div className="w-full">{action}</div>}
    </div>
  )
}

/** A file that won't parse (a damaged PDF, a renamed zip) falls back to the no-preview screen. */
class PreviewBoundary extends Component<{ onFail: () => void; children: ReactNode }, { failed: boolean }> {
  state = { failed: false }
  static getDerivedStateFromError() { return { failed: true } }
  componentDidCatch() { this.props.onFail() }
  render() { return this.state.failed ? null : this.props.children }
}

/** Move to Recycle Bin from the More button: confirm, then Face ID (never a permanent delete). */
function RecycleSheet({ name, details, onClose, onRecycle }: { name: string; details: string; onClose: () => void; onRecycle: () => Promise<void> }) {
  const [confirming, setConfirming] = useState(false)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')

  async function moveToBin() {
    setError('')
    setBusy(true)
    try {
      await onRecycle()
    } catch (e) {
      setError(failure(e))
      setBusy(false)
    }
  }

  return (
    <Sheet labelledBy="file-title" describedBy="file-meta" onDismiss={() => { if (!busy) onClose() }} alert={confirming}>
      <div className="mb-5 flex items-center gap-3">
        <FileBadge name={name} variant="tile" />
        <div className="min-w-0">
          <h2 id="file-title" className="text-lg font-semibold [overflow-wrap:anywhere]">{name}</h2>
          <p id="file-meta" className="text-sm text-muted">{confirming ? 'Move this file to the laptop’s Recycle Bin? You can restore it there.' : details}</p>
        </div>
      </div>
      {error && <p role="status" className="mb-4 rounded-xl bg-danger/15 px-4 py-2.5 text-sm text-danger">{error}</p>}
      <div className="space-y-2.5">
        {confirming ? (
          <>
            <Button variant="danger" disabled={busy} onClick={() => void moveToBin()}>Move to Recycle Bin with {platform.unlock}</Button>
            <Button variant="secondary" className="border-transparent" disabled={busy} onClick={() => setConfirming(false)}>Cancel</Button>
          </>
        ) : (
          <>
            <Button variant="danger" className="border-transparent" onClick={() => setConfirming(true)}>Move to Recycle Bin</Button>
            <Button variant="secondary" className="border-transparent" onClick={onClose}>Cancel</Button>
          </>
        )}
      </div>
    </Sheet>
  )
}
