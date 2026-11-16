import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, render, screen, waitFor } from '@testing-library/react'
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

/** Routes fetch calls by path; values may be functions so a route can change between calls. */
function stubApi(routes: Record<string, () => Response>) {
  const fetchMock = vi.fn((url: string) => Promise.resolve((routes[url] ?? (() => json({ error: 'not found' }, 404)))()))
  vi.stubGlobal('fetch', fetchMock)
  return fetchMock
}

const signedIn = () => json({ signedIn: true, paired: true, expiresAt: '2026-11-16T12:10:00Z' })

afterEach(() => {
  vi.unstubAllGlobals()
  history.replaceState(null, '', '/')
})

describe('Signed-out states', () => {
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

  it('does not mark the session check as user intent', async () => {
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

describe('Phone shell', () => {
  const apps = [
    { id: 'a1', name: 'Workfolio', sensitive: false, running: true, windows: [{ title: 'Workfolio' }] },
    { id: 'a2', name: 'Claude', sensitive: true, running: false, windows: [] },
  ]

  it('opens on Apps with only allowed apps, running state and Face ID badge', async () => {
    stubApi({ '/api/auth/session': signedIn, '/api/apps': () => json(apps) })
    renderApp()

    expect(await screen.findByRole('button', { name: /Workfolio/ })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: /Claude.*Face ID.*Not running/ })).toBeInTheDocument()
    expect(screen.getByText('Face ID')).toBeInTheDocument()
    expect(screen.getByText('Not running')).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Apps' })).toHaveAttribute('aria-current', 'page')
  })

  it('switches tabs and updates the address', async () => {
    stubApi({
      '/api/auth/session': signedIn,
      '/api/apps': () => json(apps),
      '/api/folders': () => json([{ id: 'f1', name: 'Reports', path: 'D:\\Reports', mode: 'read-write', available: true }]),
      '/api/system': () => json({ locked: false, keepAwake: true, capabilities: { lock: true } }),
    })
    renderApp()
    await screen.findByText('Claude')

    fireEvent.click(screen.getByRole('button', { name: 'Files' }))
    expect(await screen.findByText('Reports')).toBeInTheDocument()
    expect(screen.getByText('Read & write')).toBeInTheDocument()
    expect(location.pathname).toBe('/files')

    fireEvent.click(screen.getByRole('button', { name: 'System' }))
    expect(await screen.findByText('Lock')).toBeInTheDocument()
    expect(screen.getByText('Unlocked')).toBeInTheDocument()
  })

  it('opens an app and goes back', async () => {
    stubApi({ '/api/auth/session': signedIn, '/api/apps': () => json(apps), '/api/apps/a1': () => json(apps[0]) })
    renderApp()

    fireEvent.click(await screen.findByRole('button', { name: /Workfolio/ }))

    expect(await screen.findByText('Running on the laptop')).toBeInTheDocument()
    expect(location.pathname).toBe('/apps/a1')
    expect(screen.getByRole('button', { name: 'Apps' , current: false })).toBeInTheDocument()
  })

  it('shows empty states that point to laptop settings', async () => {
    stubApi({ '/api/auth/session': signedIn, '/api/apps': () => json([]) })
    renderApp()
    expect(await screen.findByText('No apps allowed yet.')).toBeInTheDocument()
  })

  it('falls back to the unlock screen when the session expires', async () => {
    let session = signedIn
    stubApi({
      '/api/auth/session': () => session(),
      '/api/apps': () => {
        session = () => json({ signedIn: false, paired: true, expiresAt: null })
        return json({ error: 'signin-required' }, 401)
      },
    })
    renderApp()

    await waitFor(() => expect(screen.getByRole('button', { name: 'Unlock with Face ID' })).toBeInTheDocument())
  })

  it('marks screen loads as user intent', async () => {
    const fetchMock = stubApi({ '/api/auth/session': signedIn, '/api/apps': () => json(apps) })
    renderApp()
    await screen.findByText('Claude')

    const appsCall = fetchMock.mock.calls.find((c) => c[0] === '/api/apps') as unknown as [string, RequestInit]
    expect((appsCall[1].headers as Record<string, string>)['X-User-Intent']).toBe('1')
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
