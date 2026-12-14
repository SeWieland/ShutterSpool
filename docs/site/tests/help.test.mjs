import assert from 'node:assert/strict'
import { test } from 'node:test'
import { resolveHelp } from '../shared/help.mjs'

const sample = 'v0.0.0-docs-sample.1'
const root = 'https://github.com/SeWieland/ShutterSpool/blob'

test('resolves both topics for the exact documented edition', () => {
  assert.deepEqual(resolveHelp(sample, 'general', sample), { href: '/', kind: 'current' })
  assert.deepEqual(resolveHelp(sample, 'camera', sample), { href: '/use/camera#which-cameras-have-been-tested', kind: 'current' })
})

test('links a legacy release to its actual Markdown paths', () => {
  const tag = 'v0.1.0-alpha.1'
  const releases = { [tag]: { general: 'docs/README.md', camera: 'docs/camera-compatibility.md' } }
  assert.deepEqual(resolveHelp(tag, 'general', null, releases), { href: `${root}/${tag}/docs/README.md`, kind: 'archive' })
  assert.deepEqual(resolveHelp(tag, 'camera', sample, releases), { href: `${root}/${tag}/docs/camera-compatibility.md`, kind: 'archive' })
  assert.equal(resolveHelp(tag, 'camera', sample, {}), undefined)
})

test('opens a newly indexed release at its exact tag and preserves the camera topic', () => {
  const tag = 'v0.6.1-alpha.12'
  const releases = { [tag]: { general: 'docs/README.md', camera: 'docs/site/content/use/camera.md#which-cameras-have-been-tested' } }
  assert.deepEqual(resolveHelp(tag, 'general', null, releases), { href: `${root}/${tag}/docs/README.md`, kind: 'archive' })
  assert.deepEqual(resolveHelp(tag, 'camera', null, releases), { href: `${root}/${tag}/docs/site/content/use/camera.md#which-cameras-have-been-tested`, kind: 'archive' })
  assert.deepEqual(resolveHelp(tag, 'camera', null, { [tag]: { general: 'docs/README.md' } }),
    { href: `${root}/${tag}/docs/README.md`, kind: 'archive', topicFallback: true })
})

test('unpublished, unknown, missing and malformed requests have no target', () => {
  for (const version of [undefined, null, '', 'development', 'v0.5.0-alpha.1', 'v0.6.1-alpha.1', 'https://example.test', ['v0.6.0-alpha.1', 'v0.6.0-alpha.1']]) {
    assert.equal(resolveHelp(version, 'camera', sample), undefined)
  }
  assert.equal(resolveHelp(sample, 'camera', null), undefined)
})
