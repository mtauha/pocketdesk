import { describe, expect, it } from 'vitest'
import { badgeFor, kindOf, parseCsv, previewUrl } from './preview'

describe('kindOf', () => {
  it('picks a viewer from the extension, ignoring case', () => {
    expect(kindOf('Q4 Budget.PDF')).toBe('pdf')
    expect(kindOf('offer.docx')).toBe('docx')
    expect(kindOf('notes.md')).toBe('markdown')
    expect(kindOf('Expenses.xlsx')).toBe('sheet')
    expect(kindOf('rows.tsv')).toBe('csv')
    expect(kindOf('IMG_2041.HEIC')).toBe('image')
    expect(kindOf('server.log')).toBe('text')
  })

  it('shows HTML as source, never as a page', () => {
    expect(kindOf('page.html')).toBe('text')
  })

  it('has no preview for archives, old Office files and names without an extension', () => {
    expect(kindOf('setup.zip')).toBe('none')
    expect(kindOf('old.doc')).toBe('none')
    expect(kindOf('Makefile')).toBe('none')
    expect(kindOf('.bashrc')).toBe('none')
  })
})

describe('badgeFor', () => {
  it('labels and colours by type', () => {
    expect(badgeFor('a.docx')).toEqual({ label: 'DOC', color: '#2b6fd6' })
    expect(badgeFor('a.jpeg').label).toBe('JPG')
    expect(badgeFor('archive.zip')).toEqual({ label: 'ZIP', color: '#8a6a1f' })
    expect(badgeFor('README').label).toBe('FILE')
  })
})

describe('parseCsv', () => {
  it('handles quotes, doubled quotes, delimiters and newlines inside quotes', () => {
    expect(parseCsv('a,b\r\n"x, y","say ""hi"""\n"two\nlines",3')).toEqual([['a', 'b'], ['x, y', 'say "hi"'], ['two\nlines', '3']])
  })

  it('keeps empty fields and reads tab-separated files', () => {
    expect(parseCsv('a\t\tc\n', '\t')).toEqual([['a', '', 'c']])
  })
})

it('builds the preview route with each segment encoded', () => {
  expect(previewUrl('f 1', 'Reports/Q4 #1.pdf')).toBe('/preview/f%201/Reports/Q4%20%231.pdf')
})
