import { describe, expect, it } from 'vitest'
import { ECHO_MAX, echoBackspace, echoKey, echoText, type EchoPiece } from './echo'

const show = (pieces: EchoPiece[]) => pieces.map((p) => (p.kind === 'text' ? p.text : `[${p.label}]`)).join('')

describe('typed echo', () => {
  it('shows text, and Backspace takes back the last character', () => {
    let e = echoText([], 'helo')
    e = echoBackspace(e)
    e = echoText(e, 'lo 😀')
    e = echoBackspace(e) // one Backspace removes the whole emoji
    expect(show(e)).toBe('hello ')
  })

  it('shows Backspace with nothing of ours to delete as a key', () => {
    expect(show(echoBackspace([]))).toBe('[⌫]')
  })

  it('Enter and Space are text; other keys and shortcuts are labelled', () => {
    let e = echoText([], 'hi')
    e = echoKey(e, 'Enter', [])
    e = echoKey(e, 'c', ['ctrl'])
    e = echoKey(e, 'ArrowLeft', [])
    e = echoKey(e, 'Tab', ['alt', 'shift'])
    expect(show(e)).toBe('hi\n[Ctrl+C][←][Alt+Shift+tab]')
  })

  it('keeps only the most recent text', () => {
    const e = echoText(echoText([], 'a'.repeat(ECHO_MAX)), 'tail')
    expect(show(e)).toHaveLength(ECHO_MAX)
    expect(show(e).endsWith('tail')).toBe(true)
  })
})
