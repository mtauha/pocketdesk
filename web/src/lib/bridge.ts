/**
 * In-process bridge to the agent, available only inside the laptop's settings window (WebView2).
 * JSON-RPC over chrome.webview.postMessage — there is no admin HTTP API (SPEC › Network & trust layout).
 */

interface WebViewChannel {
  postMessage(message: string): void
  addEventListener(type: 'message', listener: (event: { data: unknown }) => void): void
}

export class BridgeError extends Error {
  readonly code: string

  constructor(code: string, message: string) {
    super(message)
    this.name = 'BridgeError'
    this.code = code
  }
}

const channel = (): WebViewChannel | undefined =>
  (globalThis as unknown as { chrome?: { webview?: WebViewChannel } }).chrome?.webview

export const isDesktop = (): boolean => channel() !== undefined

type Pending = { resolve: (value: unknown) => void; reject: (error: Error) => void }

let nextId = 0
const pending = new Map<number, Pending>()
let attached: WebViewChannel | undefined

function attach(webview: WebViewChannel) {
  if (attached === webview) return
  attached = webview
  webview.addEventListener('message', (event) => {
    const message = typeof event.data === 'string' ? (JSON.parse(event.data) as { id: number; result?: unknown; error?: { code: string; message: string } }) : null
    if (!message) return
    const entry = pending.get(message.id)
    if (!entry) return
    pending.delete(message.id)
    if (message.error) entry.reject(new BridgeError(message.error.code, message.error.message))
    else entry.resolve(message.result)
  })
}

export function call<T>(method: string, params?: unknown): Promise<T> {
  const webview = channel()
  if (!webview) return Promise.reject(new BridgeError('unavailable', 'Settings are only available on the laptop.'))
  attach(webview)
  const id = ++nextId
  return new Promise<T>((resolve, reject) => {
    pending.set(id, { resolve: resolve as (v: unknown) => void, reject })
    webview.postMessage(JSON.stringify({ id, method, params }))
  })
}
