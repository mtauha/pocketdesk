import type { Modifier } from '../lib/api/input'

/**
 * What the phone has sent as typing, so the owner can follow along when they can't see the laptop. It lives only
 * in this screen's memory: never stored, never sent anywhere. It shows what was *sent* — if the window in front
 * didn't take it, the laptop won't show it.
 */
export type EchoPiece = { kind: 'text'; text: string } | { kind: 'key'; label: string }

/** Keep about this many characters; older ones scroll away. */
export const ECHO_MAX = 600

const keyLabels: Record<string, string> = {
  Escape: 'esc', Tab: 'tab', Enter: '↵', Backspace: '⌫', Delete: 'del', Space: 'space', Win: 'win',
  ArrowLeft: '←', ArrowUp: '↑', ArrowRight: '→', ArrowDown: '↓',
}
const modLabels: Record<Modifier, string> = { ctrl: 'Ctrl', alt: 'Alt', shift: 'Shift', win: 'Win' }

export function echoText(pieces: EchoPiece[], text: string): EchoPiece[] {
  if (!text) return pieces
  const last = pieces.at(-1)
  const next = last?.kind === 'text' ? [...pieces.slice(0, -1), { kind: 'text' as const, text: last.text + text }] : [...pieces, { kind: 'text' as const, text }]
  return trim(next)
}

/** Backspace removes the last character shown, or shows ⌫ when there's no text of ours left to remove. */
export function echoBackspace(pieces: EchoPiece[]): EchoPiece[] {
  const last = pieces.at(-1)
  if (last?.kind === 'text' && last.text.length > 0) {
    const chars = [...last.text]
    chars.pop()
    return chars.length ? [...pieces.slice(0, -1), { kind: 'text', text: chars.join('') }] : pieces.slice(0, -1)
  }
  return trim([...pieces, { kind: 'key', label: '⌫' }])
}

export function echoKey(pieces: EchoPiece[], key: string, mods: Modifier[]): EchoPiece[] {
  if (mods.length === 0) {
    if (key === 'Enter') return echoText(pieces, '\n')
    if (key === 'Space') return echoText(pieces, ' ')
    if (key === 'Backspace') return echoBackspace(pieces)
  }
  const name = keyLabels[key] ?? (key.length === 1 ? key.toUpperCase() : key)
  const label = [...mods.map((m) => modLabels[m]), name].join('+')
  return trim([...pieces, { kind: 'key', label }])
}

function trim(pieces: EchoPiece[]): EchoPiece[] {
  let size = pieces.reduce((n, p) => n + (p.kind === 'text' ? p.text.length : 1), 0)
  const out = [...pieces]
  while (size > ECHO_MAX && out.length > 0) {
    const first = out[0]!
    const over = size - ECHO_MAX
    if (first.kind === 'text' && first.text.length > over) {
      out[0] = { kind: 'text', text: first.text.slice(over) }
      size -= over
    } else {
      out.shift()
      size -= first.kind === 'text' ? first.text.length : 1
    }
  }
  return out
}
