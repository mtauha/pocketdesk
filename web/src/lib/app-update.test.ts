import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { refreshApp, rememberRegistration, RELOAD_FALLBACK_MS, UPDATE_CHECK_MS } from './app-update'

beforeEach(() => vi.useFakeTimers())
afterEach(() => vi.useRealTimers())

describe('refreshApp', () => {
  it('reloads even when the version check never answers (Safari)', async () => {
    rememberRegistration({ update: () => new Promise(() => {}) } as unknown as ServiceWorkerRegistration)
    const reload = vi.fn()
    const navigateTo = vi.fn()

    const done = refreshApp(reload, navigateTo)
    await vi.advanceTimersByTimeAsync(UPDATE_CHECK_MS - 1)
    expect(reload).not.toHaveBeenCalled()
    await vi.advanceTimersByTimeAsync(1)
    expect(reload).toHaveBeenCalledOnce()

    // Still here: navigate to the same page instead, then give up so the spinner can go away.
    await vi.advanceTimersByTimeAsync(RELOAD_FALLBACK_MS)
    expect(navigateTo).toHaveBeenCalledWith(location.href)
    await vi.advanceTimersByTimeAsync(RELOAD_FALLBACK_MS)
    await expect(done).resolves.toBeUndefined()
  })

  it('reloads right away once the check is done, and when it fails', async () => {
    rememberRegistration({ update: () => Promise.reject(new Error('offline')) } as unknown as ServiceWorkerRegistration)
    const reload = vi.fn()

    void refreshApp(reload, vi.fn())
    await vi.advanceTimersByTimeAsync(0)

    expect(reload).toHaveBeenCalledOnce()
  })
})
