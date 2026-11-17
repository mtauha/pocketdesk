import { QueryClient, QueryObserver } from '@tanstack/react-query'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { liveUrl, refreshQuietly } from './live'

afterEach(() => vi.unstubAllGlobals())

const json = (body: unknown) => new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } })

describe('live updates', () => {
  it('knows the URL behind each live screen', () => {
    expect(liveUrl(['folders'])).toBe('/folders')
    expect(liveUrl(['apps'])).toBe('/apps')
    expect(liveUrl(['apps', 'a 1'])).toBe('/apps/a%201')
    expect(liveUrl(['system'])).toBe('/system')
    expect(liveUrl(['files', 'r1', 'docs/a b'])).toBe('/files?root=r1&path=docs%2Fa%20b')
    expect(liveUrl(['session'])).toBeNull()
    expect(liveUrl(['snapshot', 'a', 'w'])).toBeNull()
  })

  it('re-reads what is on screen without user intent, and only marks the rest stale', async () => {
    const fetchMock = vi.fn((_url: string, _init?: RequestInit) => Promise.resolve(json([{ id: 'f1', mode: 'read' }])))
    vi.stubGlobal('fetch', fetchMock)
    const client = new QueryClient()
    client.setQueryData(['folders'], [{ id: 'f1', mode: 'read-write' }])
    client.setQueryData(['system'], { locked: false })
    const onScreen = new QueryObserver(client, { queryKey: ['folders'], queryFn: () => [], enabled: false })
    const unsubscribe = onScreen.subscribe(() => {})

    await refreshQuietly(client)

    expect(client.getQueryData(['folders'])).toEqual([{ id: 'f1', mode: 'read' }])
    expect(fetchMock).toHaveBeenCalledOnce()
    const [url, init] = fetchMock.mock.calls[0]!
    expect(url).toBe('/api/folders')
    expect((init!.headers as Record<string, string>)['X-User-Intent']).toBeUndefined()
    expect(client.getQueryState(['system'])!.isInvalidated).toBe(true)
    unsubscribe()
  })
})
