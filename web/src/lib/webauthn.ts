/**
 * WebAuthn JSON <-> browser objects. Uses Safari 26's PublicKeyCredential.parse*OptionsFromJSON and
 * credential.toJSON() when available, with a manual base64url fallback.
 */

type Json = Record<string, unknown>

export function b64urlToBytes(value: string): Uint8Array<ArrayBuffer> {
  const base64 = value.replace(/-/g, '+').replace(/_/g, '/') + '==='.slice((value.length + 3) % 4)
  const binary = atob(base64)
  const bytes = new Uint8Array(new ArrayBuffer(binary.length))
  for (let i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i)
  return bytes
}

export function bytesToB64url(buffer: ArrayBuffer | ArrayBufferView): string {
  const bytes = buffer instanceof ArrayBuffer ? new Uint8Array(buffer) : new Uint8Array(buffer.buffer, buffer.byteOffset, buffer.byteLength)
  let binary = ''
  for (const b of bytes) binary += String.fromCharCode(b)
  return btoa(binary).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '')
}

interface PkcStatics {
  parseCreationOptionsFromJSON?: (json: Json) => PublicKeyCredentialCreationOptions
  parseRequestOptionsFromJSON?: (json: Json) => PublicKeyCredentialRequestOptions
}

const statics = (): PkcStatics => (globalThis.PublicKeyCredential ?? {}) as unknown as PkcStatics

const dropNulls = (o: Json): Json => Object.fromEntries(Object.entries(o).filter(([, v]) => v !== null && v !== undefined))

export function toCreationOptions(json: Json): PublicKeyCredentialCreationOptions {
  const clean = dropNulls(json)
  if (statics().parseCreationOptionsFromJSON) return statics().parseCreationOptionsFromJSON!(clean)
  const user = json.user as Json
  return {
    ...(clean as unknown as PublicKeyCredentialCreationOptions),
    challenge: b64urlToBytes(json.challenge as string),
    user: { ...(user as unknown as PublicKeyCredentialUserEntity), id: b64urlToBytes(user.id as string) },
    excludeCredentials: ((json.excludeCredentials as Json[] | undefined) ?? []).map((c) => ({ ...(c as unknown as PublicKeyCredentialDescriptor), id: b64urlToBytes(c.id as string) })),
  }
}

export function toRequestOptions(json: Json): PublicKeyCredentialRequestOptions {
  const clean = dropNulls(json)
  if (statics().parseRequestOptionsFromJSON) return statics().parseRequestOptionsFromJSON!(clean)
  return {
    ...(clean as unknown as PublicKeyCredentialRequestOptions),
    challenge: b64urlToBytes(json.challenge as string),
    allowCredentials: ((json.allowCredentials as Json[] | undefined) ?? []).map((c) => ({ ...(c as unknown as PublicKeyCredentialDescriptor), id: b64urlToBytes(c.id as string) })),
  }
}

/** Serializes a credential in the WebAuthn JSON shape Fido2NetLib expects. */
export function credentialToJson(credential: PublicKeyCredential): Json {
  if ('toJSON' in credential && typeof credential.toJSON === 'function') return credential.toJSON() as unknown as Json
  const r = credential.response
  const response: Json = { clientDataJSON: bytesToB64url(r.clientDataJSON) }
  if ('attestationObject' in r) {
    response.attestationObject = bytesToB64url((r as AuthenticatorAttestationResponse).attestationObject)
    response.transports = (r as AuthenticatorAttestationResponse).getTransports?.() ?? []
  } else {
    const a = r as AuthenticatorAssertionResponse
    response.authenticatorData = bytesToB64url(a.authenticatorData)
    response.signature = bytesToB64url(a.signature)
    if (a.userHandle) response.userHandle = bytesToB64url(a.userHandle)
  }
  return { id: credential.id, rawId: bytesToB64url(credential.rawId), type: credential.type, response, clientExtensionResults: credential.getClientExtensionResults() }
}

export async function sha256Hex(text: string): Promise<string> {
  const digest = await crypto.subtle.digest('SHA-256', new TextEncoder().encode(text))
  return [...new Uint8Array(digest)].map((b) => b.toString(16).padStart(2, '0')).join('')
}
