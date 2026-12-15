import { useQuery } from '@tanstack/react-query'
import { withStepUp } from './auth'
import { api, ApiError } from './client'

export interface FileEntry { name: string; kind: 'folder' | 'file'; size: number | null; modified: string }
export interface FileListing { root: { id: string; name: string; mode: 'read' | 'read-write' }; path: string; entries: FileEntry[]; truncated: boolean }

const query = (root: string, path: string) => `root=${encodeURIComponent(root)}&path=${encodeURIComponent(path)}`

export const useListing = (root: string, path: string) =>
  useQuery({ queryKey: ['files', root, path], queryFn: ({ signal }) => api.get<FileListing>(`/files?${query(root, path)}`, { signal, userIntent: true }) })

/** Phone route for a folder: /files/{root}/{segments…} */
export const folderUrl = (root: string, path: string) =>
  `/files/${encodeURIComponent(root)}${path ? '/' + path.split('/').map(encodeURIComponent).join('/') : ''}`

export const joinPath = (dir: string, name: string) => (dir ? `${dir}/${name}` : name)

/** Fetches a file in the background (never navigates — SPEC › files) and reports progress 0..1. */
export async function downloadFile(root: string, path: string, onProgress: (fraction: number) => void, signal?: AbortSignal): Promise<File> {
  const response = await fetch(`/api/files/content?${query(root, path)}`, { headers: { 'X-User-Intent': '1' }, credentials: 'same-origin', signal })
  if (!response.ok) throw new ApiError(response.status, `download failed with ${response.status}`)
  const total = Number(response.headers.get('Content-Length') ?? 0)
  const type = response.headers.get('Content-Type') ?? 'application/octet-stream'
  const name = path.split('/').pop() ?? 'file'
  if (!response.body) return new File([await response.blob()], name, { type })
  const reader = response.body.getReader()
  const chunks: Uint8Array<ArrayBuffer>[] = []
  let received = 0
  for (;;) {
    const { done, value } = await reader.read()
    if (done) break
    chunks.push(value as Uint8Array<ArrayBuffer>)
    received += value.length
    if (total > 0) onProgress(received / total)
  }
  return new File(chunks, name, { type })
}

/** Face ID approves this one file (folder + name + size), then the bytes stream up with progress. */
export async function uploadFile(root: string, path: string, file: File, onProgress: (fraction: number) => void): Promise<string> {
  const { uploadId } = await withStepUp<{ uploadId: string }>('POST', '/files/upload/start', { root, path, name: file.name, size: file.size })
  return new Promise((resolve, reject) => {
    const xhr = new XMLHttpRequest()
    xhr.open('PUT', `/api/files/upload/${encodeURIComponent(uploadId)}`)
    xhr.setRequestHeader('Content-Type', 'application/octet-stream')
    xhr.setRequestHeader('X-User-Intent', '1')
    xhr.upload.onprogress = (e) => { if (e.lengthComputable) onProgress(e.loaded / e.total) }
    xhr.onload = () => {
      if (xhr.status >= 200 && xhr.status < 300) resolve((JSON.parse(xhr.responseText) as { name: string }).name)
      else reject(new ApiError(xhr.status, `upload failed with ${xhr.status}`))
    }
    xhr.onerror = () => reject(new ApiError(0, 'upload failed'))
    xhr.send(file)
  })
}

/** Moves to the Recycle Bin (never a permanent delete) after Face ID. */
export const recycle = (root: string, path: string) => withStepUp<{ ok: true }>('POST', '/files/delete', { root, path })

export function formatSize(bytes: number | null) {
  if (bytes === null) return ''
  if (bytes < 1024) return `${bytes} B`
  const units = ['KB', 'MB', 'GB', 'TB']
  let value = bytes / 1024
  let unit = 0
  while (value >= 1024 && unit < units.length - 1) { value /= 1024; unit++ }
  return `${value < 10 ? value.toFixed(1) : Math.round(value)} ${units[unit]}`
}
