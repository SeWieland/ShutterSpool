import { posix, relative } from 'node:path'
import { fileURLToPath } from 'node:url'
import { fromMarkdown } from 'mdast-util-from-markdown'
import { gfmFromMarkdown } from 'mdast-util-gfm'
import { gfm } from 'micromark-extension-gfm'

import { operatorPages } from '../shared/operator-pages.mjs'

const contentRoot = '/docs/site/content/'
const publicRoot = '/docs/site/public/'
const repositoryDir = fileURLToPath(new URL('../../../', import.meta.url))
const sourceUrl = '/__source__'

function repositoryPath(path) {
  return '/' + relative(repositoryDir, path).replaceAll('\\', '/')
}

function releaseMarkdown({ body, sourceBase }) {
  // Parse published notes as GitHub Markdown, independently of the manual's executable MDC syntax.
  const tree = fromMarkdown(body, { extensions: [gfm()], mdastExtensions: [gfmFromMarkdown()] })
  function safeNode(node) {
    if (node.type === 'html') return []
    if (node.type === 'image' || node.type === 'imageReference') {
      return [{ type: 'text', value: node.alt ?? '' }]
    }
    if (node.children) node.children = node.children.flatMap(safeNode)
    if (node.type === 'link' || node.type === 'definition') {
      const target = URL.parse(node.url, sourceBase)
      if (!target || !['https:', 'http:', 'mailto:'].includes(target.protocol)) return node.children ?? []
      if (!node.url.startsWith('#')) node.url = target.href
    }
    if (node.type === 'code') {
      node.lang = null
      node.meta = null
    }
    return [node]
  }
  return tree.children.flatMap(safeNode)
}

export default function manualMarkdown({ assetBase = '', releaseNotes = null } = {}) {
  return (tree, file) => {
    if (!file.path) {
      return
    }
    const source = repositoryPath(file.path)
    if (releaseNotes && source === contentRoot + 'changelog.md') {
      tree.children = releaseMarkdown(releaseNotes)
      return
    }
    if (!source.startsWith(contentRoot) && !Object.hasOwn(operatorPages, source)) {
      return
    }
    const sourcePath = posix.relative(contentRoot, source)
    rewriteMarkdownLinks(sourcePath, sourceUrl, assetBase)(tree)
    tree.children.push({
      type: 'paragraph',
      children: [{
        type: 'link',
        url: sourceUrl + source,
        children: [{ type: 'text', value: 'Read the Markdown source' }],
      }],
    })
  }
}

export function prepareOperatorPage({ file, content }) {
  const source = repositoryPath(file.path)
  if (!Object.hasOwn(operatorPages, source)) {
    return
  }
  content.path = operatorPages[source]
  const leadingHeading = content.body?.value?.[0]
  if (Array.isArray(leadingHeading) && leadingHeading[0] === 'h1') {
    // Docus uses the inferred title. Preserve the Markdown anchor and formatted introduction.
    content.body.value[0] = ['div', leadingHeading[1]]
    content.description = undefined
  }
}

function embedArchitectureView(node, sourceUrl) {
  if (node.type !== 'paragraph' || node.children.length !== 1) return
  const [link] = node.children
  if (link.type === 'link' && link.url.split('#')[0] === sourceUrl + '/docs/site/model/architecture.c4' && /^likec4:[\w-]+$/.test(link.title)) {
    node.data = { hName: 'architecture-view', hProperties: { view: link.title.slice(7) } }
    delete link.title
  }
}

export function rewriteMarkdownLinks(sourcePath, sourceUrl, assetBase = '') {
  function visit(node) {
    if (['link', 'definition', 'image'].includes(node.type) && node.url && !/^(?:[/#?]|[a-z][a-z\d+.-]*:)/i.test(node.url)) {
      const delimiter = node.url.search(/[?#]/)
      const path = delimiter < 0 ? node.url : node.url.slice(0, delimiter)
      const suffix = delimiter < 0 ? '' : node.url.slice(delimiter)
      const destination = posix.resolve(contentRoot, posix.dirname(sourcePath), path)
      if (node.type !== 'image' && Object.hasOwn(operatorPages, destination)) {
        node.url = operatorPages[destination] + suffix
      } else if (destination.startsWith(publicRoot)) {
        node.url = assetBase + destination.slice(publicRoot.length - 1) + suffix
      } else if (node.type !== 'image' && destination.startsWith(contentRoot) && destination.endsWith('.md')) {
        const route = destination.slice(contentRoot.length - 1).replace(/(?:\/index)?\.md$/, '')
        node.url = (route || '/') + suffix
      } else if (node.type !== 'image') {
        node.url = sourceUrl + destination + suffix
      }
    }
    node.children?.forEach(visit)
    embedArchitectureView(node, sourceUrl)
  }

  return visit
}
