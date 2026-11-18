import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import App from '../App'
import { call } from '../lib/bridge'
import { isProblem } from './activity'

type Handler = (params: Record<string, unknown> | undefined) => unknown

/** Fake chrome.webview that answers bridge calls like the agent does. */
function installWebView(handlers: Record<string, Handler>) {
  const listeners: ((e: { data: unknown }) => void)[] = []
  const calls: { method: string; params: unknown }[] = []
  const webview = {
    addEventListener: (_: 'message', l: (e: { data: unknown }) => void) => listeners.push(l),
    postMessage: (raw: string) => {
      const { id, method, params } = JSON.parse(raw) as { id: number; method: string; params?: Record<string, unknown> }
      calls.push({ method, params })
      const handler = handlers[method]
      const reply = handler
        ? { id, result: handler(params) ?? null }
        : { id, error: { code: 'unknown-method', message: `Unknown method '${method}'.` } }
      queueMicrotask(() => listeners.forEach((l) => l({ data: JSON.stringify(reply) })))
    },
  }
  vi.stubGlobal('chrome', { webview })
  return calls
}

const overview = {
  publicHost: 'laptop.tailnet-example.ts.net',
  owner: 'owner@example.com',
  phone: { device: 'my-phone (100.64.0.30)', pairedAt: '2026-11-16T16:23:25Z', activeSessions: 1 },
  remotePaused: false,
  agentVersion: '0.1.0',
}

function renderApp() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  return render(
    <QueryClientProvider client={client}>
      <App />
    </QueryClientProvider>,
  )
}

beforeEach(() => vi.unstubAllGlobals())
afterEach(() => vi.unstubAllGlobals())

describe('activity severity', () => {
  it('flags rejections and failures, not normal steps', () => {
    expect(isProblem({ action: 'guard.reject', result: 'bad-host' })).toBe(true)
    expect(isProblem({ action: 'auth.login', result: 'fail: verification-failed' })).toBe(true)
    expect(isProblem({ action: 'pairing.deny', result: 'ok' })).toBe(true)
    expect(isProblem({ action: 'pairing.request', result: 'awaiting-confirmation' })).toBe(false)
    expect(isProblem({ action: 'auth.step-up', result: 'granted' })).toBe(false)
    expect(isProblem({ action: 'pairing.complete', result: 'ok; previous sessions revoked: 0' })).toBe(false)
  })
})

describe('bridge client', () => {
  it('resolves results and rejects errors by id', async () => {
    installWebView({ echo: (p) => p })

    await expect(call('echo', { a: 1 })).resolves.toEqual({ a: 1 })
    await expect(call('nope')).rejects.toMatchObject({ name: 'BridgeError', code: 'unknown-method' })
  })

  it('refuses to run outside the settings window', async () => {
    await expect(call('overview')).rejects.toMatchObject({ code: 'unavailable' })
  })
})

describe('Desktop settings', () => {
  it('shows the desktop layout inside the settings window', async () => {
    installWebView({ overview: () => overview })
    renderApp()

    expect(await screen.findByText(/my-phone/)).toBeInTheDocument()
    expect(screen.getByRole('navigation', { name: 'Settings' })).toBeInTheDocument()
    expect(screen.getByText(/https:\/\/laptop.tailnet-example.ts.net/)).toBeInTheDocument()
  })

  it('pauses remote access through the bridge', async () => {
    const calls = installWebView({ overview: () => overview, 'remote.setPaused': (p) => p?.paused })
    renderApp()

    fireEvent.click(await screen.findByRole('switch', { name: 'Remote access' }))

    await waitFor(() => expect(calls).toContainEqual({ method: 'remote.setPaused', params: { paused: true } }))
  })

  it('adds a running app by the key the agent gave, never by identity', async () => {
    const calls = installWebView({
      overview: () => overview,
      'apps.list': () => [],
      'apps.running': () => [{ key: 'k-123', name: 'Workfolio', kind: 'unpackaged', detail: 'Signed by …', windows: ['Workfolio'], allowed: false }],
      'apps.add': () => ({ id: 'a1', name: 'Workfolio', kind: 'unpackaged', detail: '', sensitive: false, running: true }),
    })
    renderApp()

    fireEvent.click(await screen.findByRole('button', { name: 'Apps' }))
    fireEvent.click(await screen.findByRole('button', { name: 'Allow' }))

    await waitFor(() => expect(calls).toContainEqual({ method: 'apps.add', params: { key: 'k-123' } }))
  })

  it('toggles a capability', async () => {
    const calls = installWebView({
      overview: () => overview,
      'capabilities.list': () => ({ lock: false, sleep: false, 'keep-awake': false, 'shutdown-restart': false, 'clipboard-read': false, 'clipboard-write': false }),
      'capabilities.set': () => true,
    })
    renderApp()

    fireEvent.click(await screen.findByRole('button', { name: 'Capabilities' }))
    fireEvent.click(await screen.findByRole('switch', { name: 'Lock' }))

    await waitFor(() => expect(calls).toContainEqual({ method: 'capabilities.set', params: { name: 'lock', allowed: true } }))
  })

  it('exports workflow context, hiding typed text unless switched on', async () => {
    const calls = installWebView({ overview: () => overview, 'workflows.export': () => '{"format":"connector-workflow-context/1"}' })
    renderApp()

    fireEvent.click(await screen.findByRole('button', { name: 'Workflow export' }))
    fireEvent.click(screen.getByRole('button', { name: 'Export' }))
    expect(await screen.findByRole('textbox', { name: 'Exported JSON' })).toHaveValue('{"format":"connector-workflow-context/1"}')

    fireEvent.click(screen.getByRole('switch', { name: 'Include text typed by steps' }))
    fireEvent.click(screen.getByRole('button', { name: 'Export again' }))
    await waitFor(() => expect(calls).toContainEqual({ method: 'workflows.export', params: { includeTypedText: true } }))
    expect(calls).toContainEqual({ method: 'workflows.export', params: { includeTypedText: false } })
  })

  it('shows failing setup checks with their fix', async () => {
    installWebView({
      overview: () => overview,
      'setup.checks': () => [
        { id: 'tailscale.serve', title: 'Tailscale Serve points at the agent', status: 'fail', detail: 'Not forwarding.', fix: 'tailscale serve --bg http://127.0.0.1:47821' },
        { id: 'tailscale.running', title: 'Tailscale connected', status: 'pass', detail: 'ok', fix: null },
      ],
    })
    renderApp()

    fireEvent.click(await screen.findByRole('button', { name: 'Setup' }))

    expect(await screen.findByText('1 thing to fix. Nothing is changed automatically.')).toBeInTheDocument()
    expect(screen.getByText('tailscale serve --bg http://127.0.0.1:47821')).toBeInTheDocument()
  })

  it('surfaces bridge errors', async () => {
    installWebView({ overview: () => overview })
    renderApp()

    fireEvent.click(await screen.findByRole('button', { name: 'Folders' }))

    expect(await screen.findByText("Unknown method 'folders.list'.")).toBeInTheDocument()
  })
})
