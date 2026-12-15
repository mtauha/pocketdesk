import { describe, expect, it } from 'vitest'
import { sanitizeDocument } from './sanitize'

describe('sanitizeDocument', () => {
  it('removes scripts, handlers, styles and forms', () => {
    const html = sanitizeDocument('<p onclick="x()" style="color:red">Hi</p><script>alert(1)</script><style>p{}</style><form><input></form>')
    expect(html).toBe('<p>Hi</p>')
  })

  it('keeps web and mail links, opening them outside the app, and drops script links', () => {
    const html = sanitizeDocument('<a href="https://example.com">web</a><a href="javascript:alert(1)">bad</a><a href="mailto:a@b.c">mail</a>')
    expect(html).toContain('href="https://example.com"')
    expect(html).toContain('target="_blank"')
    expect(html).toContain('rel="noopener noreferrer"')
    expect(html).not.toContain('javascript:')
    expect(html).toContain('href="mailto:a@b.c"')
  })

  it('keeps pictures inside the file but never loads one from another site', () => {
    const html = sanitizeDocument('<img src="data:image/png;base64,AAAA" alt="chart"><img src="https://tracker.example/pixel.gif" alt="logo">')
    expect(html).toContain('src="data:image/png;base64,AAAA"')
    expect(html).not.toContain('tracker.example')
    expect(html).toContain('[logo]')
  })

  it('drops SVG pictures, which can carry script', () => {
    expect(sanitizeDocument('<img src="data:image/svg+xml;base64,AAAA" alt="x">')).toBe('[x]')
  })
})
