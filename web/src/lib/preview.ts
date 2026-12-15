/** What the phone can show for a file, from its name alone (SPEC › files › preview). */

export type PreviewKind = 'pdf' | 'docx' | 'markdown' | 'text' | 'sheet' | 'csv' | 'image' | 'none'

/** Previews download the whole file to the phone, so larger files go straight to Save or share. */
export const PREVIEW_LIMIT = 25 * 1024 * 1024

const kinds: Record<string, PreviewKind> = {
  pdf: 'pdf',
  docx: 'docx',
  md: 'markdown', markdown: 'markdown',
  xlsx: 'sheet',
  csv: 'csv', tsv: 'csv',
  png: 'image', jpg: 'image', jpeg: 'image', gif: 'image', webp: 'image', avif: 'image', bmp: 'image', heic: 'image', heif: 'image', svg: 'image',
}

// Shown as plain text. HTML is here on purpose: its source is shown, never run.
const textExtensions = [
  'txt', 'log', 'json', 'jsonl', 'xml', 'yml', 'yaml', 'toml', 'ini', 'cfg', 'conf', 'env', 'csproj', 'props', 'targets', 'sln', 'slnx',
  'html', 'htm', 'css', 'scss', 'js', 'mjs', 'cjs', 'jsx', 'ts', 'tsx', 'cs', 'py', 'java', 'kt', 'swift', 'go', 'rs', 'c', 'h', 'cpp', 'hpp',
  'rb', 'php', 'sh', 'ps1', 'psm1', 'bat', 'cmd', 'sql', 'gitignore', 'editorconfig', 'srt', 'vtt',
]
for (const ext of textExtensions) kinds[ext] = 'text'

export function extensionOf(name: string) {
  const dot = name.lastIndexOf('.')
  return dot > 0 ? name.slice(dot + 1).toLowerCase() : ''
}

export const kindOf = (name: string): PreviewKind => kinds[extensionOf(name)] ?? 'none'

/** The small coloured label for a file type: text and background colour. */
export function badgeFor(name: string): { label: string; color: string } {
  const ext = extensionOf(name)
  const kind = kindOf(name)
  const label = ({ docx: 'DOC', doc: 'DOC', xlsx: 'XLS', xls: 'XLS', jpeg: 'JPG', markdown: 'MD' } as Record<string, string>)[ext] ?? (ext.slice(0, 4).toUpperCase() || 'FILE')
  const color =
    kind === 'pdf' ? '#d64545'
    : kind === 'docx' || ext === 'doc' || ext === 'rtf' ? '#2b6fd6'
    : kind === 'sheet' || kind === 'csv' || ext === 'xls' ? '#1f9d55'
    : kind === 'image' ? '#8a4fd6'
    : kind === 'markdown' || kind === 'text' ? '#55555c'
    : '#8a6a1f'
  return { label, color }
}

/** Phone route for a file's preview: /preview/{root}/{segments…} */
export const previewUrl = (root: string, path: string) =>
  `/preview/${encodeURIComponent(root)}/${path.split('/').map(encodeURIComponent).join('/')}`

/** RFC 4180 CSV (quoted fields, doubled quotes, newlines inside quotes). Tab-separated when the name ends .tsv. */
export function parseCsv(text: string, delimiter = ','): string[][] {
  const rows: string[][] = []
  let row: string[] = []
  let field = ''
  let quoted = false
  for (let i = 0; i < text.length; i++) {
    const c = text[i]!
    if (quoted) {
      if (c === '"') {
        if (text[i + 1] === '"') { field += '"'; i++ } else quoted = false
      } else field += c
    } else if (c === '"' && field === '') {
      quoted = true
    } else if (c === delimiter) {
      row.push(field); field = ''
    } else if (c === '\n' || c === '\r') {
      if (c === '\r' && text[i + 1] === '\n') i++
      row.push(field); rows.push(row); row = []; field = ''
    } else field += c
  }
  if (field !== '' || row.length > 0) { row.push(field); rows.push(row) }
  return rows
}
