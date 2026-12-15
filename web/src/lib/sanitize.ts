import DOMPurify from 'dompurify'

/**
 * Cleans HTML made from a file on the laptop (Word or Markdown) before the phone shows it. The file may come from
 * anywhere, so: no scripts, forms, frames or styles; links only to web or mail addresses and they open outside the
 * app; pictures only when they are inside the file itself (data: URLs), so opening a file never contacts another site.
 */
let hooked = false

export function sanitizeDocument(html: string): string {
  if (!hooked) {
    hooked = true
    DOMPurify.addHook('afterSanitizeAttributes', (node) => {
      if (node.tagName !== 'A') return
      const href = node.getAttribute('href') ?? ''
      if (/^(https?:|mailto:)/i.test(href)) {
        node.setAttribute('target', '_blank')
        node.setAttribute('rel', 'noopener noreferrer')
      } else {
        node.removeAttribute('href')
      }
    })
  }
  const fragment = DOMPurify.sanitize(html, {
    USE_PROFILES: { html: true },
    FORBID_TAGS: ['style', 'form', 'input', 'button', 'textarea', 'select', 'iframe', 'object', 'embed', 'video', 'audio', 'source', 'picture'],
    FORBID_ATTR: ['style', 'srcset'],
    RETURN_DOM_FRAGMENT: true,
  }) as DocumentFragment
  for (const img of fragment.querySelectorAll('img')) {
    if (!/^data:image\/(png|jpe?g|gif|webp|bmp);/i.test(img.getAttribute('src') ?? '')) {
      const alt = img.getAttribute('alt')
      img.replaceWith(document.createTextNode(alt ? `[${alt}]` : ''))
    }
  }
  const holder = document.createElement('div')
  holder.append(fragment)
  return holder.innerHTML
}
