import { getDocument, GlobalWorkerOptions, type PDFDocumentProxy } from 'pdfjs-dist'
import workerUrl from 'pdfjs-dist/build/pdf.worker.min.mjs?url'
import { useEffect, useRef, useState, type RefObject } from 'react'
import { Loading } from './TextView'
import { useAsync } from './use-async'

GlobalWorkerOptions.workerSrc = workerUrl

// iOS caps canvas memory, so only pages near the screen keep a canvas, and none is wider than this.
const MAX_CANVAS_WIDTH = 2048

/** A PDF as white pages on grey, drawn as they scroll into view, with a "Page n of N" pill. */
export default function PdfView({ file, onInfo }: { file: File; onInfo: (info: string) => void }) {
  const pdf = useAsync(async () => getDocument({ data: new Uint8Array(await file.arrayBuffer()) }).promise, [file])
  const ratio = useAsync(async () => {
    if (!pdf) return undefined
    const vp = (await pdf.getPage(1)).getViewport({ scale: 1 })
    return vp.height / vp.width
  }, [pdf])
  const scroller = useRef<HTMLDivElement>(null)
  const [current, setCurrent] = useState(1)

  useEffect(() => { if (pdf) onInfo(pdf.numPages === 1 ? '1 page' : `${pdf.numPages} pages`) }, [pdf, onInfo])
  useEffect(() => () => void pdf?.loadingTask.destroy(), [pdf]) // stops the worker and frees the document

  function onScroll() {
    const box = scroller.current
    if (!box) return
    const middle = box.scrollTop + box.clientHeight / 2
    const pages = box.querySelectorAll<HTMLElement>('[data-page]')
    for (const page of pages) {
      if (page.offsetTop + page.offsetHeight + 14 > middle) { setCurrent(Number(page.dataset.page)); return }
    }
  }

  if (!pdf || ratio === undefined) return <div className="h-full border-t border-muted/15 bg-muted/15"><Loading /></div>
  return (
    <div className="relative h-full border-t border-muted/15 bg-muted/15">
      <div ref={scroller} onScroll={onScroll} className="h-full overflow-auto overscroll-contain px-[18px] pt-4 pb-24">
        <div className="flex flex-col gap-3.5">
          {Array.from({ length: pdf.numPages }, (_, i) => <PdfPage key={i} pdf={pdf} number={i + 1} ratio={ratio} root={scroller} />)}
        </div>
      </div>
      {pdf.numPages > 1 && (
        <p aria-live="polite" className="pointer-events-none absolute bottom-[max(34px,env(safe-area-inset-bottom))] left-1/2 -translate-x-1/2 rounded-2xl bg-black/75 px-3.5 py-1.5 text-[13px] font-semibold text-white tabular-nums">
          Page {current} of {pdf.numPages}
        </p>
      )}
    </div>
  )
}

function PdfPage({ pdf, number, ratio, root }: { pdf: PDFDocumentProxy; number: number; ratio: number; root: RefObject<HTMLDivElement | null> }) {
  const box = useRef<HTMLDivElement>(null)
  const canvas = useRef<HTMLCanvasElement>(null)
  const [near, setNear] = useState(false)
  const [pageRatio, setPageRatio] = useState(ratio)

  useEffect(() => {
    const el = box.current
    if (!el) return
    const observer = new IntersectionObserver(([entry]) => setNear(entry?.isIntersecting ?? false), { root: root.current, rootMargin: '1200px 0px' })
    observer.observe(el)
    return () => observer.disconnect()
  }, [root])

  useEffect(() => {
    const target = canvas.current
    if (!near || !target) return
    let task: { cancel(): void; promise: Promise<void> } | undefined
    let live = true
    void pdf.getPage(number).then((page) => {
      const el = box.current
      if (!live || !el) return
      const base = page.getViewport({ scale: 1 })
      setPageRatio(base.height / base.width)
      const scale = Math.min(MAX_CANVAS_WIDTH, el.clientWidth * devicePixelRatio) / base.width
      const viewport = page.getViewport({ scale })
      target.width = Math.floor(viewport.width)
      target.height = Math.floor(viewport.height)
      task = page.render({ canvas: target, viewport })
      task.promise.catch(() => {})
    })
    return () => {
      live = false
      task?.cancel()
      target.width = 0 // frees the bitmap now rather than at garbage collection
      target.height = 0
    }
  }, [near, pdf, number])

  return (
    <div
      ref={box}
      data-page={number}
      role="img"
      aria-label={`Page ${number}`}
      className="overflow-hidden rounded-[4px] bg-white shadow-[0_1px_3px_rgba(0,0,0,0.12)]"
      style={{ aspectRatio: `1 / ${pageRatio}` }}
    >
      {near && <canvas ref={canvas} className="block h-full w-full" />}
    </div>
  )
}
