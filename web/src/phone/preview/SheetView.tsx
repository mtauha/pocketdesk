import { useEffect, useState } from 'react'
import { extensionOf, parseCsv } from '../../lib/preview'
import { Loading } from './TextView'
import { useAsync } from './use-async'

type Cell = string | number | boolean | Date | null
type Sheet = { name: string; rows: Cell[][] }

const MAX_ROWS = 1000
const MAX_COLUMNS = 50

async function readSheets(file: File): Promise<Sheet[]> {
  const ext = extensionOf(file.name)
  if (ext === 'csv' || ext === 'tsv') return [{ name: file.name, rows: parseCsv(await file.text(), ext === 'tsv' ? '\t' : ',') }]
  const { default: readXlsxFile } = await import('read-excel-file/browser')
  const sheets = await readXlsxFile(file)
  return sheets.map((s) => ({ name: s.sheet, rows: s.data }))
}

const show = (cell: Cell) =>
  cell === null ? ''
  : cell instanceof Date ? cell.toLocaleDateString(undefined, { day: 'numeric', month: 'short', year: 'numeric' })
  : typeof cell === 'boolean' ? (cell ? 'TRUE' : 'FALSE')
  : typeof cell === 'number' ? cell.toLocaleString(undefined, { maximumFractionDigits: 10 })
  : cell

/** A spreadsheet or CSV as a grid with row numbers; sheets are tabs along the bottom. */
export default function SheetView({ file, onInfo }: { file: File; onInfo: (info: string) => void }) {
  const sheets = useAsync(() => readSheets(file), [file])
  const [index, setIndex] = useState(0)

  useEffect(() => {
    if (sheets && sheets.length > 1) onInfo(`${sheets.length} sheets`)
    else if (sheets?.[0]) onInfo(`${sheets[0].rows.length.toLocaleString()} rows`)
  }, [sheets, onInfo])

  if (!sheets) return <div className="h-full border-t border-muted/15"><Loading /></div>
  const sheet = sheets[index] ?? sheets[0]
  const rows = (sheet?.rows ?? []).slice(0, MAX_ROWS)
  const columns = Math.min(MAX_COLUMNS, Math.max(1, ...rows.map((r) => r.length)))
  const cell = 'h-9 max-w-64 truncate border-r border-b border-muted/15 px-2.5 align-middle'

  return (
    <div className="flex h-full flex-col border-t border-muted/15 bg-card">
      <div className="min-h-0 flex-1 overflow-auto overscroll-contain">
        {rows.length === 0 ? <p className="py-10 text-center text-muted">This sheet is empty.</p> : (
          <table className="border-separate border-spacing-0 text-sm">
            <tbody>
              {rows.map((row, r) => (
                <tr key={r} className={r === 0 ? 'bg-surface font-semibold' : undefined}>
                  <th scope="row" className={`${cell} sticky left-0 w-9 min-w-9 bg-surface px-0 text-center text-xs font-normal text-muted`}>{r + 1}</th>
                  {Array.from({ length: columns }, (_, c) => {
                    const value = row[c] ?? null
                    return <td key={c} className={`${cell} whitespace-nowrap ${typeof value === 'number' ? 'text-right tabular-nums' : ''}`}>{show(value)}</td>
                  })}
                </tr>
              ))}
            </tbody>
          </table>
        )}
        {(sheet?.rows.length ?? 0) > MAX_ROWS && <p className="px-4 py-3 text-sm text-muted">Showing the first {MAX_ROWS.toLocaleString()} rows.</p>}
      </div>
      {sheets.length > 1 && (
        <div role="tablist" aria-label="Sheets" className="no-scrollbar flex gap-1.5 overflow-x-auto border-t border-muted/15 bg-surface px-3 pt-2.5 pb-[max(10px,env(safe-area-inset-bottom))]">
          {sheets.map((s, i) => (
            <button
              key={s.name}
              type="button"
              role="tab"
              aria-selected={i === index}
              onClick={() => setIndex(i)}
              className={`min-h-9 shrink-0 rounded-full px-3.5 text-sm font-semibold whitespace-nowrap transition-colors ${i === index ? 'bg-ink text-surface' : 'bg-muted/15 hover:bg-muted/25'}`}
            >
              {s.name}
            </button>
          ))}
        </div>
      )}
    </div>
  )
}
