/** Typed fetch wrapper for the agent API. */

/** Fired on window when an API call finds the session gone. */
export const SIGNED_OUT_EVENT = 'connector:signed-out'

export class ApiError extends Error {
  readonly status: number
  /** Error code from the agent's JSON body (e.g. "face-id-required"), when present. */
  readonly code: string | undefined
  /** Parsed JSON body of the error response, when present. */
  readonly body: unknown

  constructor(status: number, message: string, code?: string, body?: unknown) {
    super(message)
    this.name = 'ApiError'
    this.status = status
    this.code = code
    this.body = body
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
    const body: unknown = await response.json().catch(() => undefined)
    const code = typeof body === 'object' && body !== null && 'error' in body ? String((body as { error: unknown }).error) : undefined
    throw new ApiError(response.status, `${method} ${path} failed with ${response.status}`, code, body)
  }
  return (await response.json()) as T
}

export const api = {
  get: <T>(path: string, options: RequestOptions = {}) => request<T>('GET', path, undefined, options),
  post: <T>(path: string, body: unknown, options: RequestOptions = { userIntent: true }) =>
    request<T>('POST', path, body, options),
  put: <T>(path: string, body: unknown, options: RequestOptions = { userIntent: true }) =>
    request<T>('PUT', path, body, options),
}
