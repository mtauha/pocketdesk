/** Typed fetch wrapper for the agent API. */

/** Fired on window when an API call finds the session gone. */
export const SIGNED_OUT_EVENT = 'connector:signed-out'

export class ApiError extends Error {
  readonly status: number

  constructor(status: number, message: string) {
    super(message)
    this.name = 'ApiError'
    this.status = status
  }
}

export interface RequestOptions {
  /** True only for requests caused by a user tap or navigation. Renews the session (SPEC › auth › Session). */
  userIntent?: boolean
  signal?: AbortSignal
}

async function request<T>(method: string, path: string, body: unknown, options: RequestOptions): Promise<T> {
  const headers: Record<string, string> = { Accept: 'application/json' }
  if (body !== undefined) headers['Content-Type'] = 'application/json'
  if (options.userIntent) headers['X-User-Intent'] = '1'

  const response = await fetch(`/api${path}`, {
    method,
    headers,
    body: body === undefined ? undefined : JSON.stringify(body),
    credentials: 'same-origin',
    signal: options.signal,
  })
  if (!response.ok) {
    // An expired or revoked session: let the app fall back to the Face ID unlock screen.
    if (response.status === 401 && !path.startsWith('/auth/')) dispatchEvent(new Event(SIGNED_OUT_EVENT))
    throw new ApiError(response.status, `${method} ${path} failed with ${response.status}`)
  }
  return (await response.json()) as T
}

export const api = {
  get: <T>(path: string, options: RequestOptions = {}) => request<T>('GET', path, undefined, options),
  post: <T>(path: string, body: unknown, options: RequestOptions = { userIntent: true }) =>
    request<T>('POST', path, body, options),
}
