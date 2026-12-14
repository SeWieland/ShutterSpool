import assert from 'node:assert/strict'
import { execFileSync } from 'node:child_process'
import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { test } from 'node:test'
import { publishedReleases } from '../build/published-releases.mjs'

test('indexes published tags using their own documentation tree', (t) => {
  const cwd = mkdtempSync(join(tmpdir(), 'shutterspool-manual-'))
  t.after(() => rmSync(cwd, { force: true, recursive: true }))
  const git = (...args) => execFileSync('git', args, { cwd, encoding: 'utf8' }).trim()
  git('init', '--quiet')
  mkdirSync(join(cwd, 'docs', 'site', 'content', 'use'), { recursive: true })
  writeFileSync(join(cwd, 'docs', 'README.md'), '# Manual')
  writeFileSync(join(cwd, 'docs', 'camera-compatibility.md'), '# Camera')
  const tag = version => {
    git('add', '--all')
    git('-c', 'user.name=Manual test', '-c', 'user.email=manual-test@example.test',
      'commit', '--no-gpg-sign', '--quiet', '-m', version)
    git('tag', '--no-sign', version)
  }
  tag('v0.1.0-alpha.99')
  git('mv', 'docs/camera-compatibility.md', 'docs/site/content/use/camera.md')
  tag('v0.9.0-alpha.11')
  writeFileSync(join(cwd, 'docs', 'site', 'content', 'use', 'camera.md'), '# Camera\n\n## Which cameras have been tested?\n')
  tag('v0.9.0-alpha.12')
  const sourceCommit = git('rev-parse', 'HEAD')
  git('tag', '--no-sign', 'v0.9.0-alpha.13')

  const releaseList = 'v0.9.0-alpha.12\nv0.9.0-alpha.11\nv0.2.0-alpha.99\nv0.1.0-alpha.99\nnot-a-version'
  const { releases, version } = publishedReleases(releaseList, sourceCommit, join(cwd, 'docs', 'site'))
  assert.equal(version, 'v0.9.0-alpha.12')
  assert.deepEqual(releases, {
    'v0.9.0-alpha.12': { general: 'docs/README.md', camera: 'docs/site/content/use/camera.md#which-cameras-have-been-tested' },
    'v0.9.0-alpha.11': { general: 'docs/README.md', camera: 'docs/site/content/use/camera.md' },
    'v0.1.0-alpha.99': { general: 'docs/README.md', camera: 'docs/camera-compatibility.md' },
  })
  assert.equal(publishedReleases(releaseList, 'a'.repeat(40), cwd).version, null)
})
