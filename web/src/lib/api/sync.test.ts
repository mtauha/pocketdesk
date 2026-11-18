import { QueryClient } from '@tanstack/react-query'
import { renderHook } from '@testing-library/react'
import { QueryClientProvider } from '@tanstack/react-query'
import { createElement, type ReactNode } from 'react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { ApiError, SIGNED_OUT_EVENT } from './client'
import { applyState, useLiveSync } from './sync'

const folder = (mode: 'read' | 'read-write', available = true) => ({ id: 'f1', name: 'Docs', path: 'D:/Docs', mode, available })
const listing = { root: { id: 'f1', name: 'Docs', mode: 'read' as const }, path: '', entries: [], truncated: false }

describe('applyState', () => {
  it('writes pushed lists into the cache and updates an open folder’s mode', () => {
    const client = new QueryClient()
    client.setQueryData(['files', 'f1', ''], listing)

    applyState(client, { t: 'state', seq: 1, folders: [folder('read-write')], system: { locked: true, keepAwake: false, capabilities: {} } })

    expect(client.getQueryData(['folders'])).toEqual([folder('read-write')])
    expect(client.getQueryData<typeof listing>(['files', 'f1', ''])!.root.mode).toBe('read-write')
    expect(client.getQueryData(['system'])).toEqual({ locked: true, keepAwake: false, capabilities: {} })
  })

  it('keeps the schedule list current', () => {
    const client = new QueryClient()
    applyState(client, { t: 'state', seq: 1, schedules: [] })
    expect(client.getQueryData(['schedules'])).toEqual([])
  })

  it('the last state wins, even when it flips back', () => {
    const client = new QueryClient()
    applyState(client, { t: 'state', seq: 1, folders: [folder('read-write')] })
    applyState(client, { t: 'state', seq: 2, folders: [folder('read')] })
    expect(client.getQueryData(['folders'])).toEqual([folder('read')])
  })

  it('a removed folder or app shows as gone on its open screen', () => {
    const client = new QueryClient()
    client.setQueryData(['files', 'f1', ''], listing)
    client.setQueryData(['apps', 'a1'], { id: 'a1', name: 'X', sensitive: false, running: false, windows: [] })

    applyState(client, { t: 'state', seq: 1, folders: [], apps: [] })

    const files = client.getQueryCache().find({ queryKey: ['files', 'f1', ''] })!.state
    expect(files.status).toBe('error')
    expect((files.error as ApiError).status).toBe(404)
    expect(client.getQueryCache().find({ queryKey: ['apps', 'a1'] })!.state.status).toBe('error')
  })
})

class FakeSocket extends EventTarget {
  static all: FakeSocket[] = []
  readonly url: string
  closed = false
  constructor(url: string) {
    super()
    this.url = url
    FakeSocket.all.push(this)
  }
  close() { this.closed = true }
  push(message: object) { this.dispatchEvent(new MessageEvent('message', { data: JSON.stringify(message) })) }
  end(reason = '') { this.dispatchEvent(Object.assign(new Event('close'), { reason })) }
}

describe('useLiveSync', () => {
  beforeEach(() => {
    FakeSocket.all = []
    vi.useFakeTimers()
    vi.stubGlobal('WebSocket', FakeSocket)
  })
  afterEach(() => {
    vi.useRealTimers()
    vi.unstubAllGlobals()
  })

  const mount = (client: QueryClient) =>
    renderHook(() => useLiveSync(), { wrapper: ({ children }: { children: ReactNode }) => createElement(QueryClientProvider, { client }, children) })

  it('applies pushed state and reconnects after a drop', () => {
    const client = new QueryClient()
    mount(client)
    expect(FakeSocket.all[0]!.url).toBe(`ws://${location.host}/api/sync`)

    FakeSocket.all[0]!.push({ t: 'state', seq: 1, folders: [folder('read-write')] })
    expect(client.getQueryData(['folders'])).toEqual([folder('read-write')])

    FakeSocket.all[0]!.end()
    vi.advanceTimersByTime(1000)
    expect(FakeSocket.all).toHaveLength(2)
  })

  it('goes back to the unlock screen when the session ends', () => {
    const signedOut = vi.fn()
    addEventListener(SIGNED_OUT_EVENT, signedOut)
    mount(new QueryClient())

    FakeSocket.all[0]!.end('session-ended')
    vi.advanceTimersByTime(20_000)

    expect(signedOut).toHaveBeenCalledOnce()
    expect(FakeSocket.all).toHaveLength(1)
    removeEventListener(SIGNED_OUT_EVENT, signedOut)
  })

  it('closes on unmount', () => {
    const { unmount } = mount(new QueryClient())
    unmount()
    expect(FakeSocket.all[0]!.closed).toBe(true)
  })
})
