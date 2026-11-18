import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { ReminderSwitch } from './ReminderSwitch'

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const KEY = 'BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4'

function fakeSubscription() {
  return {
    unsubscribe: vi.fn(() => Promise.resolve(true)),
    toJSON: () => ({ endpoint: 'https://web.push.apple.com/abc', expirationTime: null, keys: { p256dh: 'p', auth: 'a' } }),
  }
}

/** A fake window.pushManager (Declarative Web Push) and a fake agent. Nothing leaves the test. */
function setup({ subscribed = false, local = false, deny = false } = {}) {
  const state = { subscribed, local: local ? fakeSubscription() : null }
  const pushManager = {
    getSubscription: vi.fn(() => Promise.resolve(state.local)),
    subscribe: vi.fn(() => {
      if (deny) return Promise.reject(new DOMException('denied', 'NotAllowedError'))
      state.local = fakeSubscription()
      return Promise.resolve(state.local)
    }),
  }
  vi.stubGlobal('pushManager', pushManager)
  const fetchMock = vi.fn((url: string, init?: RequestInit) => {
    if (url === '/api/push') return Promise.resolve(json({ publicKey: KEY, subscribed: state.subscribed }))
    if (url === '/api/push/subscribe') { state.subscribed = true; return Promise.resolve(json({ ok: true })) }
    if (url === '/api/push/unsubscribe') { state.subscribed = false; return Promise.resolve(json({ ok: true })) }
    return Promise.resolve(json({ error: 'not found', init }, 404))
  })
  vi.stubGlobal('fetch', fetchMock)
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  const view = render(<QueryClientProvider client={client}><ReminderSwitch allowed /></QueryClientProvider>)
  return { pushManager, fetchMock, view, state }
}

afterEach(() => {
  vi.unstubAllGlobals()
  delete (window as unknown as { pushManager?: unknown }).pushManager
})

describe('ReminderSwitch', () => {
  it('turns reminders on: iOS subscription with the laptop key, then handed to the laptop', async () => {
    const { pushManager, fetchMock } = setup()
    const toggle = await screen.findByRole('switch', { name: 'Remind me before runs' })
    expect(toggle).toHaveAttribute('aria-checked', 'false')

    fireEvent.click(toggle)

    await waitFor(() => expect(screen.getByRole('switch')).toHaveAttribute('aria-checked', 'true'))
    const options = pushManager.subscribe.mock.calls[0] as unknown as [PushSubscriptionOptionsInit]
    expect(options[0].userVisibleOnly).toBe(true)
    expect((options[0].applicationServerKey as Uint8Array).length).toBe(65)
    const call = fetchMock.mock.calls.find(([url]) => url === '/api/push/subscribe') as unknown as [string, RequestInit]
    expect(JSON.parse(call[1].body as string)).toEqual({ endpoint: 'https://web.push.apple.com/abc', keys: { p256dh: 'p', auth: 'a' } })
  })

  it('turns reminders off on both ends', async () => {
    const { fetchMock, state } = setup({ subscribed: true, local: true })
    const local = state.local!
    const toggle = await screen.findByRole('switch')
    await waitFor(() => expect(toggle).toHaveAttribute('aria-checked', 'true'))

    fireEvent.click(toggle)

    await waitFor(() => expect(screen.getByRole('switch')).toHaveAttribute('aria-checked', 'false'))
    expect(fetchMock.mock.calls.some(([url]) => url === '/api/push/unsubscribe')).toBe(true)
    expect(local.unsubscribe).toHaveBeenCalled()
  })

  it('says how to fix it when notifications are denied', async () => {
    setup({ deny: true })
    fireEvent.click(await screen.findByRole('switch'))
    expect(await screen.findByText(/iPhone Settings › Notifications/)).toBeInTheDocument()
    expect(screen.getByRole('switch')).toHaveAttribute('aria-checked', 'false')
  })

  it('says when the laptop dropped an expired subscription', async () => {
    setup({ subscribed: false, local: true })
    expect(await screen.findByText(/stopped working/)).toBeInTheDocument()
  })

  it('is hidden when the browser has no push (a Safari tab)', () => {
    const client = new QueryClient()
    const { container } = render(<QueryClientProvider client={client}><ReminderSwitch allowed /></QueryClientProvider>)
    expect(container).toBeEmptyDOMElement()
  })

  it('is hidden when reminders are not allowed on the laptop', () => {
    vi.stubGlobal('pushManager', {})
    const client = new QueryClient()
    const { container } = render(<QueryClientProvider client={client}><ReminderSwitch allowed={false} /></QueryClientProvider>)
    expect(container).toBeEmptyDOMElement()
  })
})
