import assert from 'node:assert/strict'
import { test } from 'node:test'
import { rewriteMarkdownLinks } from '../build/markdown-links.mjs'

test('renders revision-relative Markdown without editing its source', () => {
  const links = [
    { type: 'link', url: './camera.md#send-a-test-photograph' },
    { type: 'definition', url: '../operate/index.md' },
    { type: 'link', url: '../../../../docs/gallery.md#check-focus-in-the-browser' },
    { type: 'link', url: 'https://example.test/a.md' },
    { type: 'link', url: '#same-page' },
    { type: 'link', url: './camera.md?from=manual#setup' },
    { type: 'image', url: '../../public/media/example.webp?size=small#frame' },
    { type: 'link', url: '?topic=manual' },
    { type: 'link', url: '/camera.md' },
    { type: 'inlineCode', value: '[camera](./camera.md)' },
  ]
  const source = 'https://github.com/SeWieland/ShutterSpool/blob/012345'
  rewriteMarkdownLinks('use/index.md', source)({ type: 'root', children: links })
  assert.deepEqual(links.map(node => node.url ?? node.value), [
    '/use/camera#send-a-test-photograph',
    '/operate',
    `${source}/docs/gallery.md#check-focus-in-the-browser`,
    'https://example.test/a.md',
    '#same-page',
    '/use/camera?from=manual#setup',
    '/media/example.webp?size=small#frame',
    '?topic=manual',
    '/camera.md',
    '[camera](./camera.md)',
  ])
})

test('links the packaged procedures in both directions inside the hosted manual', () => {
  for (const [source, link, expected] of [
    ['operate/index.md', '../../../../deploy/README.md#get-a-published-release', '/operate/install#get-a-published-release'],
    ['../../../deploy/README.md', 'operations/README.md', '/operate/recovery'],
    ['../../../deploy/operations/README.md', '../certificates/README.md#required-files', '/operate/certificates#required-files'],
  ]) {
    const node = { type: 'link', url: link }
    rewriteMarkdownLinks(source, '/__source__')(node)
    assert.equal(node.url, expected)
  }
})
