import { ApiError } from '../lib/api/client'
import { platform } from '../lib/platform'

/** What to tell the user when an upload or a move to the Recycle Bin fails. */
export const failure = (e: unknown) => {
  if (e instanceof Error && e.name === 'NotAllowedError') return platform.cancelled
  if (e instanceof ApiError) {
    if (e.code === 'too-big-for-recycle-bin') return 'Too big for the Recycle Bin, so it wasn’t deleted.'
    if (e.code === 'no-recycle-bin') return 'That drive has no Recycle Bin, so it wasn’t deleted.'
    if (e.code === 'too-big') return 'Uploads can be up to 500 MB.'
    if (e.code === 'read-only') return 'This folder is read only.'
  }
  return 'That didn’t work. Try again.'
}

let pendingNotice: string | null = null

/** Shows a message on the folder screen the next time it opens (e.g. after a preview moved its file to the Recycle Bin). */
export function announceInFolder(text: string) {
  pendingNotice = text
}

/** The folder screen's one-time message, if a preview left one. */
export function takeFolderNotice() {
  const text = pendingNotice
  pendingNotice = null
  return text
}
