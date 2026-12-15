import { useEffect, useState } from 'react'

/**
 * Runs an async step (parse a PDF, convert a Word file…) for the current file. A failure is thrown during render so
 * the preview's error boundary shows "couldn't preview" with Save or share still available.
 */
export function useAsync<T>(run: () => Promise<T>, deps: unknown[]): T | undefined {
  const [state, setState] = useState<{ value?: T; error?: unknown }>({})
  // oxlint-disable-next-line react-hooks/exhaustive-deps -- callers list what `run` depends on
  useEffect(() => {
    let live = true
    run().then((value) => { if (live) setState({ value }) }, (error: unknown) => { if (live) setState({ error }) })
    return () => { live = false }
  // oxlint-disable-next-line react-hooks/exhaustive-deps -- callers list what `run` depends on
  }, deps)
  if (state.error !== undefined) throw state.error
  return state.value
}

/** Reads a file as UTF-8 text for the text and Markdown views. */
export const useFileText = (file: File) => useAsync(() => file.text(), [file]) ?? null
