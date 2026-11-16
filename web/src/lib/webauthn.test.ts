import { describe, expect, it } from 'vitest'
import { b64urlToBytes, bytesToB64url, sha256Hex, toRequestOptions } from './webauthn'

describe('webauthn helpers', () => {
  it('round-trips base64url without padding', () => {
    for (const length of [0, 1, 2, 3, 16, 33]) {
      const bytes = Uint8Array.from({ length }, (_, i) => (i * 37 + 250) % 256)
      const encoded = bytesToB64url(bytes)
      expect(encoded).not.toMatch(/[+/=]/)
      expect([...b64urlToBytes(encoded)]).toEqual([...bytes])
    }
  })

  it('decodes request options challenge and allowCredentials ids (fallback path)', () => {
    const options = toRequestOptions({ challenge: 'AAEC', rpId: 'laptop.ts.net', allowCredentials: [{ type: 'public-key', id: '_w' }], userVerification: 'required', hints: null })
    expect([...(options.challenge as Uint8Array)]).toEqual([0, 1, 2])
    expect([...(options.allowCredentials![0]!.id as Uint8Array)]).toEqual([255])
    expect('hints' in options).toBe(false)
  })

  it('hashes like the server (lowercase hex SHA-256)', async () => {
    expect(await sha256Hex('{}')).toBe('44136fa355b3678a1146ad16f7e8649e94fb4fc21fe77e8310c060f61caaff8a')
  })
})
