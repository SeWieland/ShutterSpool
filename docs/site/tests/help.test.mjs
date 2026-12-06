import assert from 'node:assert/strict'
import { test } from 'node:test'
import { resolveHelp } from '../shared/help.mjs'

const sample = 'v0.0.0-docs-sample.1'
const root = 'https://github.com/SeWieland/ShutterSpool/blob'

test('resolves both topics for the exact documented edition', () => {
  assert.deepEqual(resolveHelp(sample, 'general', sample), { href: '/', kind: 'current' })
  assert.deepEqual(resolveHelp(sample, 'camera', sample), { href: '/use/camera', kind: 'current' })
})

test('links a legacy release to its actual Markdown paths', () => {
  const tag = 'v0.1.0-alpha.1'
  assert.deepEqual(resolveHelp(tag, 'general', null), { href: `${root}/${tag}/docs/README.md`, kind: 'archive' })
  assert.deepEqual(resolveHelp(tag, 'camera', sample), { href: `${root}/${tag}/docs/camera-compatibility.md`, kind: 'archive' })
})

test('unpublished, unknown, missing and malformed requests have no target', () => {
  for (const version of [undefined, null, '', 'development', 'v0.5.0-alpha.1', 'v0.6.1-alpha.1', 'https://example.test', ['v0.6.0-alpha.1', 'v0.6.0-alpha.1']]) {
    assert.equal(resolveHelp(version, 'camera', sample), undefined)
  }
  assert.equal(resolveHelp(sample, 'camera', null), undefined)
})
