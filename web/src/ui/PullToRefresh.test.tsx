import { act, render, screen, waitFor } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import { PullToRefresh } from './PullToRefresh'

function touch(type: string, x: number, y: number, target: EventTarget = document.body) {
  const e = new Event(type, { bubbles: true })
  Object.assign(e, { touches: type === 'touchend' ? [] : [{ clientX: x, clientY: y }] })
  act(() => void target.dispatchEvent(e))
}

describe('pull to refresh', () => {
  it('shows a spinner that follows the pull and reloads past the threshold', () => {
    const onRefresh = vi.fn(() => new Promise<void>(() => {}))
    render(<PullToRefresh onRefresh={onRefresh} />)

    touch('touchstart', 100, 10)
    touch('touchmove', 100, 60)
    expect(screen.getByRole('status', { name: 'Pull to reload' })).toBeInTheDocument()
    touch('touchmove', 100, 200)
    expect(screen.getByRole('status', { name: 'Release to reload' })).toBeInTheDocument()
    touch('touchend', 100, 200)

    expect(onRefresh).toHaveBeenCalledOnce()
    expect(screen.getByRole('status', { name: 'Reloading' })).toBeInTheDocument()
  })

  it('puts the spinner away if the page is still here after refreshing', async () => {
    let finish!: () => void
    const onRefresh = vi.fn(() => new Promise<void>((resolve) => (finish = resolve)))
    render(<PullToRefresh onRefresh={onRefresh} />)

    touch('touchstart', 100, 10)
    touch('touchmove', 100, 200)
    touch('touchend', 100, 200)
    expect(screen.getByRole('status', { name: 'Reloading' })).toBeInTheDocument()
    act(() => finish())

    await waitFor(() => expect(screen.queryByRole('status')).not.toBeInTheDocument())
  })

  it('a short pull springs back without reloading', () => {
    const onRefresh = vi.fn(() => Promise.resolve())
    render(<PullToRefresh onRefresh={onRefresh} />)

    touch('touchstart', 100, 10)
    touch('touchmove', 100, 60)
    touch('touchend', 100, 60)

    expect(onRefresh).not.toHaveBeenCalled()
    expect(screen.queryByRole('status')).not.toBeInTheDocument()
  })

  it('ignores sideways swipes and touches inside dialogs', () => {
    const onRefresh = vi.fn(() => Promise.resolve())
    render(<><PullToRefresh onRefresh={onRefresh} /><div role="dialog" data-testid="sheet" /></>)

    touch('touchstart', 10, 10)
    touch('touchmove', 200, 30)
    touch('touchend', 200, 30)
    const sheet = screen.getByTestId('sheet')
    touch('touchstart', 100, 10, sheet)
    touch('touchmove', 100, 300, sheet)
    touch('touchend', 100, 300, sheet)

    expect(onRefresh).not.toHaveBeenCalled()
  })
})
