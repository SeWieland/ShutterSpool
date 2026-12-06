import assert from 'node:assert/strict'
import { test } from 'node:test'
import { requireSourceCommit } from '../build/source-commit.mjs'

test('accepts a complete checkout revision', () => {
  const sha = '0123456789abcdef0123456789abcdef01234567'
  assert.equal(requireSourceCommit(sha), sha)
})

test('rejects missing, abbreviated, decorated, and malformed revisions', () => {
  for (const value of [undefined, '', 'main', '0123456', 'https://example.test/', 'g'.repeat(40), 'a'.repeat(39) + '\n']) {
    assert.throws(() => requireSourceCommit(value), /Set SHUTTERSPOOL_DOCS_SOURCE_COMMIT/)
  }
})
