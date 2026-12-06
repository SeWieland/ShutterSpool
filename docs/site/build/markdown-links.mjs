import { posix } from 'node:path'

import { operatorPages } from '../shared/operator-pages.mjs'

const contentRoot = '/docs/site/content/'
const publicRoot = '/docs/site/public/'

export function rewriteMarkdownLinks(sourcePath, sourceUrl) {
  function visit(node) {
    if (['link', 'definition', 'image'].includes(node.type) && node.url && !/^(?:[/#?]|[a-z][a-z\d+.-]*:)/i.test(node.url)) {
      const delimiter = node.url.search(/[?#]/)
      const path = delimiter < 0 ? node.url : node.url.slice(0, delimiter)
      const suffix = delimiter < 0 ? '' : node.url.slice(delimiter)
      const destination = posix.resolve(contentRoot, posix.dirname(sourcePath), path)
      if (node.type !== 'image' && Object.hasOwn(operatorPages, destination)) {
        node.url = operatorPages[destination] + suffix
      } else if (destination.startsWith(publicRoot)) {
        node.url = destination.slice(publicRoot.length - 1) + suffix
      } else if (node.type !== 'image' && destination.startsWith(contentRoot) && destination.endsWith('.md')) {
        const route = destination.slice(contentRoot.length - 1).replace(/(?:\/index)?\.md$/, '')
        node.url = (route || '/') + suffix
      } else if (node.type !== 'image') {
        node.url = sourceUrl + destination + suffix
      }
    }
    node.children?.forEach(visit)
  }

  return visit
}
