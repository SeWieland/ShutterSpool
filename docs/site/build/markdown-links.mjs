import { posix } from 'node:path'

const contentRoot = '/docs/site/content/'
const publicRoot = '/docs/site/public/'

export function rewriteMarkdownLinks(sourcePath, sourceUrl) {
  function visit(node) {
    if (['link', 'definition', 'image'].includes(node.type)) {
      const match = node.url.match(/^(?![/#?]|[a-z][a-z\d+.-]*:)([^#?]+)(.*)$/i)
      if (match) {
        const [, path, suffix] = match
        const destination = posix.resolve(contentRoot, posix.dirname(sourcePath), path)
        if (destination.startsWith(publicRoot)) {
          node.url = destination.slice(publicRoot.length - 1) + suffix
        } else if (node.type !== 'image' && destination.startsWith(contentRoot) && destination.endsWith('.md')) {
          const route = destination.slice(contentRoot.length - 1).replace(/(?:\/index)?\.md$/, '')
          node.url = (route || '/') + suffix
        } else if (node.type !== 'image') {
          node.url = sourceUrl + destination + suffix
        }
      }
    }
    node.children?.forEach(visit)
  }

  return visit
}
