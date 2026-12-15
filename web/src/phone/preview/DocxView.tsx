import mammoth from 'mammoth'
import { sanitizeDocument } from '../../lib/sanitize'
import { DocumentCard } from './MarkdownView'
import { Loading, ScrollArea } from './TextView'
import { useAsync } from './use-async'

/** A Word document reflowed as text and layout on one card. Fonts and page breaks won't match Word exactly. */
export default function DocxView({ file }: { file: File }) {
  const html = useAsync(async () => {
    const result = await mammoth.convertToHtml({ arrayBuffer: await file.arrayBuffer() })
    return sanitizeDocument(result.value)
  }, [file])
  return <ScrollArea className="border-t border-muted/15">{html === undefined ? <Loading /> : <DocumentCard html={html} />}</ScrollArea>
}
