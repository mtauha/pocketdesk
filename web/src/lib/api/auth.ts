import { useQuery } from '@tanstack/react-query'
import { credentialToJson, sha256Hex, toCreationOptions, toRequestOptions } from '../webauthn'
import { api, ApiError } from './client'
import { platform } from '../platform'

export interface SessionInfo {
  signedIn: boolean
  paired: boolean
  expiresAt: string | null
}

export type PairState = 'waiting' | 'awaiting-confirmation' | 'confirmed' | 'denied' | 'completed' | 'expired'

export function useSession() {
  return useQuery({
    queryKey: ['session'],
    queryFn: ({ signal }) => api.get<SessionInfo>('/auth/session', { signal }),
  })
}

export const pairing = {
  request: (token: string) => api.post<{ state: PairState; device: string }>('/auth/pair/request', { token }),
  state: (token: string) => api.post<{ state: PairState }>('/auth/pair/state', { token }, { userIntent: false }),
  async register(token: string): Promise<void> {
    const options = await api.post<Record<string, unknown>>('/auth/register/options', { token })
    const credential = (await navigator.credentials.create({ publicKey: toCreationOptions(options) })) as PublicKeyCredential | null
    if (!credential) throw new Error('Passkey creation was cancelled')
    await api.post('/auth/register', { token, credential: credentialToJson(credential) })
  },
}

/** Face ID sign-in. Pass a signal + 'conditional' to drive passkey autofill. */
export async function signIn(mediation?: CredentialMediationRequirement, signal?: AbortSignal): Promise<void> {
  const options = await api.post<Record<string, unknown>>('/auth/login/options', {})
  const credential = (await navigator.credentials.get({ publicKey: toRequestOptions(options), mediation, signal })) as PublicKeyCredential | null
  if (!credential) throw new Error('Sign-in was cancelled')
  await api.post('/auth/login', { credential: credentialToJson(credential) })
}

export const signOut = () => api.post('/auth/logout', {})

/**
 * Runs a protected request: asks for Face ID bound to this exact method, path and body, then sends it with the
 * one-time step-up token (SPEC › auth › Step-up).
 */
export async function withStepUp<T>(method: 'POST' | 'PUT' | 'DELETE', path: string, body: unknown): Promise<T> {
  const text = JSON.stringify(body ?? {})
  const options = await api.post<Record<string, unknown>>('/auth/step-up/options', { method, path: `/api${path}`, bodySha256: await sha256Hex(text) })
  const credential = (await navigator.credentials.get({ publicKey: toRequestOptions(options) })) as PublicKeyCredential | null
  if (!credential) throw new Error(platform.cancelled)
  const { stepUpToken } = await api.post<{ stepUpToken: string }>('/auth/step-up', { credential: credentialToJson(credential) })
  const response = await fetch(`/api${path}`, {
    method,
    headers: { 'Content-Type': 'application/json', Accept: 'application/json', 'X-Step-Up': stepUpToken, 'X-User-Intent': '1' },
    body: text,
    credentials: 'same-origin',
  })
  if (!response.ok) {
    const error: unknown = await response.json().catch(() => undefined)
    const code = typeof error === 'object' && error !== null && 'error' in error ? String((error as { error: unknown }).error) : undefined
    throw new ApiError(response.status, `${method} ${path} failed with ${response.status}`, code, error)
  }
  return (await response.json()) as T
}
