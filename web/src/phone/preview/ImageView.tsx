import { useEffect, useLayoutEffect, useRef, useState } from 'react'

type Zoom = 'fit' | 'actual'

/**
 * A picture, opening fitted to the screen. "Actual size" shows it at its real resolution, one image pixel per
 * screen pixel, and you drag to pan. Double-tap switches between the two.
 */
export function ImageView({ file, onInfo, onFail }: { file: File; onInfo: (info: string) => void; onFail: () => void }) {
  const [url, setUrl] = useState<string | null>(null)
  const [zoom, setZoom] = useState<Zoom>('fit')
  const [natural, setNatural] = useState<{ w: number; h: number } | null>(null)
  const [box, setBox] = useState<{ w: number; h: number } | null>(null)
  const area = useRef<HTMLDivElement>(null)

  useEffect(() => {
    const next = URL.createObjectURL(file)
    // oxlint-disable-next-line react/set-state-in-effect -- the object URL is an outside resource: made here, revoked on cleanup
    setUrl(next)
    return () => URL.revokeObjectURL(next)
  }, [file])

  useLayoutEffect(() => {
    const el = area.current
    if (!el) return
    const measure = () => setBox({ w: el.clientWidth, h: el.clientHeight })
    measure()
    const observer = new ResizeObserver(measure)
    observer.observe(el)
    return () => observer.disconnect()
  }, [])

  // Actual size starts centred on the middle of the picture.
  useLayoutEffect(() => {
    const el = area.current
    if (zoom !== 'actual' || !el) return
    el.scrollLeft = (el.scrollWidth - el.clientWidth) / 2
    el.scrollTop = (el.scrollHeight - el.clientHeight) / 2
  }, [zoom])

  const actual = natural ? { w: natural.w / devicePixelRatio, h: natural.h / devicePixelRatio } : null
  // Fit never enlarges a small picture past its actual size.
  const fitScale = actual && box ? Math.min(1, box.w / actual.w, box.h / actual.h) : 1
  const size = actual ? (zoom === 'actual' ? actual : { w: actual.w * fitScale, h: actual.h * fitScale }) : null
  const label = !natural ? '' : zoom === 'actual' ? `100% · ${natural.w} × ${natural.h} px` : `${Math.round(fitScale * 100)}% · whole picture`

  const option = (id: Zoom, text: string) => (
    <button
      type="button"
      role="tab"
      aria-selected={zoom === id}
      onClick={() => setZoom(id)}
      className={`min-h-[38px] rounded-full text-sm font-semibold transition-colors ${zoom === id ? 'bg-white text-[#111114]' : 'text-white'}`}
    >
      {text}
    </button>
  )

  return (
    <div className="relative h-full border-t border-muted/15 bg-[#1c1c1f]">
      <div
        ref={area}
        onDoubleClick={() => setZoom((z) => (z === 'fit' ? 'actual' : 'fit'))}
        className={`h-full overscroll-contain ${zoom === 'actual' ? 'overflow-auto' : 'overflow-hidden'}`}
      >
        {url && (
          <div className={zoom === 'actual' ? 'flex min-h-full min-w-full w-max items-center justify-center' : 'flex h-full items-center justify-center'}>
            <img
              src={url}
              alt={file.name}
              draggable={false}
              onLoad={(e) => {
                // An SVG without its own size reports 0 × 0: give it a square that fits the screen.
                const side = Math.round(Math.min(box?.w ?? 360, box?.h ?? 360) * devicePixelRatio)
                const w = e.currentTarget.naturalWidth || side
                const h = e.currentTarget.naturalHeight || side
                setNatural({ w, h })
                onInfo(`${w} × ${h}`)
              }}
              onError={onFail}
              className={`max-w-none ${size ? '' : 'invisible'}`}
              style={size ? { width: size.w, height: size.h } : undefined}
            />
          </div>
        )}
      </div>
      {natural && (
        <>
          <p className="pointer-events-none absolute top-3 left-3 rounded-full bg-[rgba(20,20,24,0.78)] px-3 py-1.5 text-[13px] font-semibold text-white tabular-nums">{label}</p>
          <div role="tablist" aria-label="Zoom" className="absolute bottom-[max(34px,env(safe-area-inset-bottom))] left-1/2 grid w-56 -translate-x-1/2 grid-cols-2 gap-0.5 rounded-full bg-[rgba(20,20,24,0.82)] p-[3px]">
            {option('fit', 'Fit')}
            {option('actual', 'Actual size')}
          </div>
        </>
      )}
    </div>
  )
}
