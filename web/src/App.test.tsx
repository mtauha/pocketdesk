import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react'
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

  const workfolio = { id: 'a1', name: 'Workfolio', sensitive: false, running: true, windows: [{ id: '4242', title: 'Workfolio' }] }
  const clockOut = { controlId: '7.1', type: 'Button', name: 'Clock out', ancestorPath: 'Document:Workfolio', actions: ['invoke'], enabled: true, value: null, toggled: null, expanded: null, selected: null }
  const snapshot = { windowId: '4242', title: 'Workfolio', texts: ['You are currently working', '02:57:48'], controls: [clockOut], frameOnly: false }

  it('shows an app’s live text and controls', async () => {
    stubApi({ '/api/auth/session': signedIn, '/api/apps': () => json(apps), '/api/apps/a1': () => json(workfolio), '/api/apps/a1/windows/4242/snapshot': () => json(snapshot) })
    renderApp()

    fireEvent.click(await screen.findByRole('button', { name: /Workfolio/ }))

    expect(await screen.findByText('02:57:48')).toBeInTheDocument()
    expect(screen.getByRole('button', { name: /Clock out/ })).toBeInTheDocument()
    expect(location.pathname).toBe('/apps/a1')
  })

  it('presses a control with what it expects to press', async () => {
    const fetchMock = stubApi({
      '/api/auth/session': signedIn,
      '/api/apps/a1': () => json(workfolio),
      '/api/apps/a1/windows/4242/snapshot': () => json(snapshot),
      '/api/apps/a1/windows/4242/controls/7.1/invoke': () => json({ ok: true, snapshot }),
    })
    history.replaceState(null, '', '/apps/a1')
    renderApp()

    fireEvent.click(await screen.findByRole('button', { name: /Clock out/ })) // the control on the Screen view
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: /Clock out/ })) // its action

    expect(await screen.findByText('Done: Clock out')).toBeInTheDocument()
    const call = fetchMock.mock.calls.find((c) => String(c[0]).endsWith('/invoke')) as unknown as [string, RequestInit]
    expect(JSON.parse(call[1].body as string)).toEqual({ expect: { type: 'Button', name: 'Clock out', ancestorPath: 'Document:Workfolio' }, value: null })
  })

  it('reports when the control changed on the laptop', async () => {
    stubApi({
      '/api/auth/session': signedIn,
      '/api/apps/a1': () => json(workfolio),
      '/api/apps/a1/windows/4242/snapshot': () => json(snapshot),
      '/api/apps/a1/windows/4242/controls/7.1/invoke': () => json({ error: 'control-changed', snapshot }, 409),
    })
    history.replaceState(null, '', '/apps/a1')
    renderApp()

    fireEvent.click(await screen.findByRole('button', { name: /Clock out/ })) // the control on the Screen view
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: /Clock out/ })) // its action

    expect(await screen.findByText(/changed on the laptop/)).toBeInTheDocument()
  })

  it('asks for Face ID before showing a protected app', async () => {
    stubApi({
      '/api/auth/session': signedIn,
      '/api/apps/a2': () => json({ id: 'a2', name: 'Claude', sensitive: true, running: true, windows: [{ id: '9', title: 'Claude' }] }),
      '/api/apps/a2/windows/9/snapshot': () => json({ error: 'face-id-required' }, 403),
    })
    history.replaceState(null, '', '/apps/a2')
    renderApp()

    expect(await screen.findByRole('button', { name: 'Unlock with Face ID' })).toBeInTheDocument()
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

describe('System screen', () => {
  const system = (capabilities: Record<string, boolean>, keepAwake = true) => () => json({ locked: false, keepAwake, capabilities })

  it('offers mouse & keyboard only when allowed, full screen behind Face ID', async () => {
    stubApi({ '/api/auth/session': signedIn, '/api/system': system({ 'remote-input': true }) })
    history.replaceState(null, '', '/system')
    renderApp()

    fireEvent.click(await screen.findByRole('button', { name: /^Mouse & keyboard/ }))

    expect(await screen.findByRole('button', { name: 'Start with Face ID' })).toBeInTheDocument()
    expect(screen.getByLabelText('Trackpad')).toBeInTheDocument()
    expect(screen.queryByRole('navigation', { name: 'Sections' })).not.toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Left click' })).toBeDisabled()
  })

  it('lets a touch on Start through instead of treating it as a trackpad gesture', async () => {
    stubApi({ '/api/auth/session': signedIn, '/api/system': system({ 'remote-input': true }) })
    history.replaceState(null, '', '/system/input')
    renderApp()

    const start = await screen.findByRole('button', { name: 'Start with Face ID' })
    const touch = new Event('touchstart', { bubbles: true, cancelable: true })
    Object.assign(touch, { targetTouches: [] })
    start.dispatchEvent(touch)

    expect(touch.defaultPrevented).toBe(false) // iOS only turns an un-prevented touch into a click
  })

  it('lists schedules and counts down in the island in the last 15 seconds', async () => {
    const soon = new Date(Date.now() + 9_000).toISOString()
    const schedules = [{
      id: 's1', label: 'Lock the laptop', trigger: { kind: 'delay', seconds: 30 }, action: { kind: 'system', name: 'lock' },
      enabled: true, created: soon, nextRun: soon, lastRun: null, lastResult: null, runs: 0,
    }]
    stubApi({
      '/api/auth/session': signedIn,
      '/api/system': system({ schedules: true, lock: true }),
      '/api/schedules': () => json(schedules),
      '/api/apps': () => json([]),
    })
    history.replaceState(null, '', '/system')
    renderApp()

    fireEvent.click(await screen.findByRole('button', { name: /^Schedules/ }))

    expect(await screen.findByRole('button', { name: /Lock the laptop.*Once, 30 s after it was set/ })).toBeInTheDocument()
    const pill = await screen.findByRole('button', { name: /Scheduled action in \d+ seconds/ })
    fireEvent.click(pill)
    expect(screen.getByRole('button', { name: /Lock the laptop in \d+ seconds/ })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Pause' })).toBeInTheDocument()
  })

  it('offers system actions it may schedule, behind Face ID', async () => {
    stubApi({
      '/api/auth/session': signedIn,
      '/api/system': system({ schedules: true, lock: true }),
      '/api/schedules': () => json([]),
      '/api/apps': () => json([]),
    })
    history.replaceState(null, '', '/system/schedules')
    renderApp()

    fireEvent.click(await screen.findByRole('button', { name: /^Lock the laptop/ }))

    expect(screen.getByRole('dialog')).toHaveTextContent('Lock the laptop')
    expect(within(screen.getByRole('dialog')).getByRole('button', { name: 'Schedule with Face ID' })).toBeEnabled()
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('tab', { name: 'Every' }))
    fireEvent.change(within(screen.getByRole('dialog')).getByLabelText('Minutes'), { target: { value: '' } })
    expect(within(screen.getByRole('dialog')).getByRole('button', { name: 'Schedule with Face ID' })).toBeDisabled()
    expect(screen.queryByRole('button', { name: /^Shut down/ })).not.toBeInTheDocument()
  })

  it('schedules keyboard and mouse only when mouse & keyboard is allowed', async () => {
    stubApi({
      '/api/auth/session': signedIn,
      '/api/system': system({ schedules: true, 'remote-input': true }),
      '/api/schedules': () => json([]),
      '/api/apps': () => json([]),
    })
    history.replaceState(null, '', '/system/schedules')
    renderApp()

    fireEvent.click(await screen.findByRole('button', { name: /^Type text/ }))
    const sheet = within(screen.getByRole('dialog'))
    expect(sheet.getByRole('button', { name: 'Schedule with Face ID' })).toBeDisabled()
    fireEvent.change(sheet.getByLabelText('Text to type'), { target: { value: 'hello' } })
    // The label says what happens, never the text itself.
    expect(sheet.getByText('Type 5 characters').textContent).not.toContain('hello')
    expect(sheet.getByRole('button', { name: 'Schedule with Face ID' })).toBeEnabled()
    fireEvent.click(sheet.getByRole('button', { name: 'Cancel' }))

    fireEvent.click(screen.getByRole('button', { name: /^Press keys/ }))
    const keys = within(screen.getByRole('dialog'))
    fireEvent.change(keys.getByLabelText('Key'), { target: { value: '__char' } })
    fireEvent.change(keys.getByLabelText('Character'), { target: { value: 'c' } })
    fireEvent.click(keys.getByRole('button', { name: 'Ctrl' }))
    expect(screen.getByRole('dialog')).toHaveTextContent('Press Ctrl+C')
  })

  it('hides keyboard and mouse schedules without mouse & keyboard', async () => {
    stubApi({
      '/api/auth/session': signedIn,
      '/api/system': system({ schedules: true, lock: true }),
      '/api/schedules': () => json([]),
      '/api/apps': () => json([]),
    })
    history.replaceState(null, '', '/system/schedules')
    renderApp()

    await screen.findByRole('button', { name: /^Lock the laptop/ })
    expect(screen.queryByRole('button', { name: /^Type text/ })).not.toBeInTheDocument()
  })

  it('hides mouse & keyboard when not allowed', async () => {
    stubApi({ '/api/auth/session': signedIn, '/api/system': system({ lock: true }) })
    history.replaceState(null, '', '/system')
    renderApp()

    await screen.findByRole('button', { name: /^Lock/ })
    expect(screen.queryByRole('button', { name: /Mouse & keyboard/ })).not.toBeInTheDocument()
  })

  it('shows only the allowed actions', async () => {
    stubApi({ '/api/auth/session': signedIn, '/api/system': system({ lock: true }) })
    history.replaceState(null, '', '/system')
    renderApp()

    expect(await screen.findByRole('button', { name: /^Lock/ })).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: /Sleep/ })).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: /Shut down/ })).not.toBeInTheDocument()
    expect(screen.queryByText('Clipboard')).not.toBeInTheDocument()
  })

  it('locks the laptop with one tap', async () => {
    const fetchMock = stubApi({ '/api/auth/session': signedIn, '/api/system': system({ lock: true }), '/api/system/lock': () => json({ ok: true }) })
    history.replaceState(null, '', '/system')
    renderApp()

    fireEvent.click(await screen.findByRole('button', { name: /^Lock Locks the screen/ }))

    expect(await screen.findByText('Laptop locked.')).toBeInTheDocument()
    expect(fetchMock.mock.calls.some((c) => c[0] === '/api/system/lock')).toBe(true)
  })

  it('warns about losing access before sleep, and cancel does nothing', async () => {
    const fetchMock = stubApi({ '/api/auth/session': signedIn, '/api/system': system({ sleep: true }), '/api/system/sleep': () => json({ ok: true }) })
    history.replaceState(null, '', '/system')
    renderApp()

    fireEvent.click(await screen.findByRole('button', { name: /^Sleep/ }))
    expect(screen.getByRole('alertdialog')).toHaveTextContent('lose remote access')
    fireEvent.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'Cancel' }))
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument()
    expect(fetchMock.mock.calls.some((c) => c[0] === '/api/system/sleep')).toBe(false)

    fireEvent.click(screen.getByRole('button', { name: /^Sleep/ }))
    fireEvent.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'Sleep' }))
    expect(await screen.findByText('The laptop is going to sleep.')).toBeInTheDocument()
  })

  it('marks shut down and restart as Face ID actions', async () => {
    stubApi({ '/api/auth/session': signedIn, '/api/system': system({ 'shutdown-restart': true }) })
    history.replaceState(null, '', '/system')
    renderApp()

    fireEvent.click(await screen.findByRole('button', { name: /Shut down.*Face ID/ }))
    expect(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'Shut down with Face ID' })).toBeInTheDocument()
  })

  it('asks before turning keep awake off', async () => {
    const fetchMock = stubApi({ '/api/auth/session': signedIn, '/api/system': system({ 'keep-awake': true }), '/api/system/keep-awake': () => json({ keepAwake: false }) })
    history.replaceState(null, '', '/system')
    renderApp()

    fireEvent.click(await screen.findByRole('switch', { name: 'Keep awake' }))
    fireEvent.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'Turn off' }))

    await screen.findByText('Keep awake is off.')
    const call = fetchMock.mock.calls.find((c) => c[0] === '/api/system/keep-awake') as unknown as [string, RequestInit]
    expect(call[1].method).toBe('PUT')
    expect(JSON.parse(call[1].body as string)).toEqual({ on: false })
  })

  it('sends text to the laptop clipboard', async () => {
    const fetchMock = stubApi({ '/api/auth/session': signedIn, '/api/system': system({ 'clipboard-write': true }), '/api/clipboard': () => json({ ok: true }) })
    history.replaceState(null, '', '/system')
    renderApp()

    fireEvent.change(await screen.findByLabelText('Text to send to the laptop clipboard'), { target: { value: 'hello laptop' } })
    fireEvent.click(screen.getByRole('button', { name: 'Send' }))

    expect(await screen.findByText('Sent to the laptop’s clipboard.')).toBeInTheDocument()
    const call = fetchMock.mock.calls.find((c) => c[0] === '/api/clipboard') as unknown as [string, RequestInit]
    expect(JSON.parse(call[1].body as string)).toEqual({ text: 'hello laptop' })
  })
})

describe('Files', () => {
  const listing = (mode: 'read' | 'read-write') => () => json({
    root: { id: 'f1', name: 'Shared', mode },
    path: '',
    entries: [
      { name: 'Reports', kind: 'folder', size: null, modified: '2026-11-10T09:00:00Z' },
      { name: 'q3.txt', kind: 'file', size: 13, modified: '2026-11-11T09:00:00Z' },
    ],
    truncated: false,
  })

  it('opens an allowed folder from the Files tab', async () => {
    stubApi({
      '/api/auth/session': signedIn,
      '/api/folders': () => json([{ id: 'f1', name: 'Shared', path: 'D:\\Shared', mode: 'read-write', available: true }]),
      '/api/files?root=f1&path=': listing('read-write'),
    })
    history.replaceState(null, '', '/files')
    renderApp()

    fireEvent.click(await screen.findByRole('button', { name: /Shared/ }))

    expect(await screen.findByText('q3.txt')).toBeInTheDocument()
    expect(location.pathname).toBe('/files/f1')
    expect(screen.getByRole('button', { name: 'Upload' })).toBeInTheDocument()
  })

  it('opens subfolders by path', async () => {
    const fetchMock = stubApi({ '/api/auth/session': signedIn, '/api/files?root=f1&path=': listing('read'), '/api/files?root=f1&path=Reports': listing('read') })
    history.replaceState(null, '', '/files/f1')
    renderApp()

    fireEvent.click(await screen.findByRole('button', { name: /Reports/ }))

    await waitFor(() => expect(fetchMock.mock.calls.some((c) => c[0] === '/api/files?root=f1&path=Reports')).toBe(true))
    expect(location.pathname).toBe('/files/f1/Reports')
  })

  const listingWith = (mode: 'read' | 'read-write', ...files: { name: string; size: number }[]) => () => json({
    root: { id: 'f1', name: 'Shared', mode },
    path: '',
    entries: files.map((f) => ({ name: f.name, kind: 'file', size: f.size, modified: '2026-11-11T09:00:00Z' })),
    truncated: false,
  })
  const text = (body: string) => () => new Response(body, { headers: { 'Content-Type': 'text/plain', 'Content-Length': String(body.length) } })

  it('opens a file full screen with its name, details and contents', async () => {
    stubApi({
      '/api/auth/session': signedIn,
      '/api/files?root=f1&path=': listing('read-write'),
      '/api/files/content?root=f1&path=q3.txt': text('quarter three\nsecond line'),
    })
    history.replaceState(null, '', '/files/f1')
    renderApp()

    fireEvent.click(await screen.findByRole('button', { name: /q3\.txt/ }))

    expect(location.pathname).toBe('/preview/f1/q3.txt')
    expect(await screen.findByRole('heading', { name: 'q3.txt' })).toBeInTheDocument()
    expect(await screen.findByText('second line')).toBeInTheDocument()
    expect(screen.getByText(/13 B/)).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Shared' })).toBeInTheDocument() // back to the folder
    expect(screen.queryByRole('navigation', { name: 'Sections' })).not.toBeInTheDocument()
  })

  it('shares the previewed file without downloading it again', async () => {
    const share = vi.fn(() => Promise.resolve())
    vi.stubGlobal('navigator', Object.assign(Object.create(navigator) as Navigator, { canShare: () => true, share }))
    const fetchMock = stubApi({
      '/api/auth/session': signedIn,
      '/api/files?root=f1&path=': listing('read-write'),
      '/api/files/content?root=f1&path=q3.txt': text('quarter three'),
    })
    history.replaceState(null, '', '/preview/f1/q3.txt')
    renderApp()

    expect(await screen.findByText('quarter three')).toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: 'Save or share' }))

    await waitFor(() => expect(share).toHaveBeenCalled())
    const [{ files }] = share.mock.calls[0] as unknown as [{ files: File[] }]
    expect(files[0]!.name).toBe('q3.txt')
    expect(await files[0]!.text()).toBe('quarter three')
    expect(fetchMock.mock.calls.filter((c) => c[0] === '/api/files/content?root=f1&path=q3.txt')).toHaveLength(1)
    expect(location.pathname).toBe('/preview/f1/q3.txt')
  })

  it('shows Markdown as a document with a Source view', async () => {
    stubApi({
      '/api/auth/session': signedIn,
      '/api/files?root=f1&path=': listingWith('read', { name: 'notes.md', size: 40 }),
      '/api/files/content?root=f1&path=notes.md': text('# Weekly sync\n\n- ship it\n<script>alert(1)</script>'),
    })
    history.replaceState(null, '', '/preview/f1/notes.md')
    const { container } = renderApp()

    expect(await screen.findByRole('heading', { name: 'Weekly sync' })).toBeInTheDocument()
    expect(screen.getByText('ship it')).toBeInTheDocument()
    expect(container.querySelector('script')).toBeNull()

    fireEvent.click(screen.getByRole('tab', { name: 'Source' }))
    expect(screen.getByText('# Weekly sync')).toBeInTheDocument()
  })

  it('shows a CSV as a grid', async () => {
    stubApi({
      '/api/auth/session': signedIn,
      '/api/files?root=f1&path=': listingWith('read', { name: 'costs.csv', size: 30 }),
      '/api/files/content?root=f1&path=costs.csv': text('Item,Amount\n"Desk, oak",120\n'),
    })
    history.replaceState(null, '', '/preview/f1/costs.csv')
    renderApp()

    expect(await screen.findByRole('cell', { name: 'Desk, oak' })).toBeInTheDocument()
    expect(screen.getByRole('cell', { name: '120' })).toBeInTheDocument()
  })

  it('offers Save or share for files it cannot preview, without downloading them', async () => {
    const fetchMock = stubApi({ '/api/auth/session': signedIn, '/api/files?root=f1&path=': listingWith('read', { name: 'setup.zip', size: 4096 }) })
    history.replaceState(null, '', '/preview/f1/setup.zip')
    renderApp()

    expect(await screen.findByRole('heading', { name: 'No preview for .zip files' })).toBeInTheDocument()
    expect(screen.getAllByRole('button', { name: 'Save or share' })).toHaveLength(2)
    expect(fetchMock.mock.calls.some((c) => String(c[0]).startsWith('/api/files/content'))).toBe(false)
  })

  it('does not download files too big to preview', async () => {
    const fetchMock = stubApi({ '/api/auth/session': signedIn, '/api/files?root=f1&path=': listingWith('read', { name: 'scan.pdf', size: 90 * 1024 * 1024 }) })
    history.replaceState(null, '', '/preview/f1/scan.pdf')
    renderApp()

    expect(await screen.findByRole('heading', { name: 'Too big to preview' })).toBeInTheDocument()
    expect(fetchMock.mock.calls.some((c) => String(c[0]).startsWith('/api/files/content'))).toBe(false)
  })

  it('hides the Recycle Bin in read-only folders', async () => {
    stubApi({ '/api/auth/session': signedIn, '/api/files?root=f1&path=': listing('read'), '/api/files/content?root=f1&path=q3.txt': text('quarter three') })
    history.replaceState(null, '', '/files/f1')
    renderApp()

    fireEvent.click(await screen.findByRole('button', { name: /q3\.txt/ }))

    expect(await screen.findByRole('button', { name: 'Save or share' })).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'More actions' })).not.toBeInTheDocument()
  })

  it('confirms before moving a file to the Recycle Bin', async () => {
    stubApi({ '/api/auth/session': signedIn, '/api/files?root=f1&path=': listing('read-write'), '/api/files/content?root=f1&path=q3.txt': text('quarter three') })
    history.replaceState(null, '', '/preview/f1/q3.txt')
    renderApp()

    fireEvent.click(await screen.findByRole('button', { name: 'More actions' }))
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Move to Recycle Bin' }))

    expect(screen.getByRole('alertdialog')).toHaveTextContent('restore it there')
    expect(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'Move to Recycle Bin with Face ID' })).toBeInTheDocument()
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
