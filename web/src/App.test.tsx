import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { render, screen } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import App from './App'

function renderApp() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  return render(
    <QueryClientProvider client={client}>
      <App />
    </QueryClientProvider>,
  )
}

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })

/** Routes fetch calls by path. */
function stubApi(routes: Record<string, () => Response>) {
  const fetchMock = vi.fn((url: string) => Promise.resolve((routes[url] ?? (() => json({ error: 'not found' }, 404)))()))
  vi.stubGlobal('fetch', fetchMock)
  return fetchMock
}

afterEach(() => {
  vi.unstubAllGlobals()
  history.replaceState(null, '', '/')
})

describe('App shell', () => {
  it('asks to pair when the laptop has no passkey', async () => {
    stubApi({ '/api/auth/session': () => json({ signedIn: false, paired: false, expiresAt: null }) })
    renderApp()
    expect(await screen.findByText(/isn't paired yet/)).toBeInTheDocument()
  })

  it('shows the Face ID unlock when paired but signed out', async () => {
    stubApi({ '/api/auth/session': () => json({ signedIn: false, paired: true, expiresAt: null }) })
    renderApp()
    expect(await screen.findByRole('button', { name: 'Unlock with Face ID' })).toBeInTheDocument()
  })

  it('shows laptop status when signed in', async () => {
    stubApi({
      '/api/auth/session': () => json({ signedIn: true, paired: true, expiresAt: '2026-11-16T12:10:00Z' }),
      '/api/status': () => json({ locked: true, remotePaused: false, keepDisplayOn: true, agentVersion: '0.1.0' }),
    })
    renderApp()
    expect(await screen.findByText('Locked')).toBeInTheDocument()
    expect(screen.getByText('v0.1.0')).toBeInTheDocument()
  })

  it('does not mark background reads as user intent', async () => {
    const fetchMock = stubApi({ '/api/auth/session': () => json({ signedIn: false, paired: false, expiresAt: null }) })
    renderApp()
    await screen.findByText(/isn't paired yet/)
    const init = fetchMock.mock.calls[0] as unknown as [string, RequestInit]
    expect((init[1].headers as Record<string, string>)['X-User-Intent']).toBeUndefined()
  })

  it('shows unreachable when the agent is down', async () => {
    stubApi({ '/api/auth/session': () => new Response('', { status: 502 }) })
    renderApp()
    expect(await screen.findByText(/Laptop unreachable/)).toBeInTheDocument()
  })
})

describe('Pairing page', () => {
  it('presents the token, removes it from the URL and waits for the laptop', async () => {
    history.replaceState(null, '', '/pair#one-time-token')
    const fetchMock = stubApi({
      '/api/auth/session': () => json({ signedIn: false, paired: false, expiresAt: null }),
      '/api/auth/pair/request': () => json({ state: 'awaiting-confirmation', device: 'my-phone (100.64.0.30)' }),
    })

    renderApp()

    expect(await screen.findByText('Confirm on your laptop')).toBeInTheDocument()
    expect(window.location.hash).toBe('')
    const call = fetchMock.mock.calls.find((c) => c[0] === '/api/auth/pair/request') as unknown as [string, RequestInit]
    expect(JSON.parse(call[1].body as string)).toEqual({ token: 'one-time-token' })
  })

  it('offers passkey creation once confirmed', async () => {
    history.replaceState(null, '', '/pair#tok')
    stubApi({
      '/api/auth/session': () => json({ signedIn: false, paired: false, expiresAt: null }),
      '/api/auth/pair/request': () => json({ state: 'confirmed', device: 'my-phone' }),
    })
    renderApp()
    expect(await screen.findByRole('button', { name: 'Create passkey with Face ID' })).toBeInTheDocument()
  })
})
