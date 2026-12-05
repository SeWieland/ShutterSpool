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
    '[camera](./camera.md)',
  ])
})
