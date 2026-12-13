import assert from 'node:assert/strict'
import { test } from 'node:test'
import { manualNavigationGroups } from '../shared/navigation.mjs'

test('orders photographer tasks before unlisted topics and keeps other sections in source order', () => {
  const usePages = ['/use/sports', '/use/delivery', '/use/portraits', '/use', '/use/camera'].map(path => ({ path }))
  const adminPages = [{ path: '/admin/storage' }, { path: '/admin/delivery' }]
  const operatingPage = { path: '/operate', title: 'Maintain an installation' }
  const groups = manualNavigationGroups([
    operatingPage,
    { path: '/admin', children: adminPages },
    { path: '/use', children: usePages },
  ])
  assert.deepEqual(groups.map(group => group.path), ['/use', '/admin', '/operate', '/develop', '/roadmap', '/feedback'])
  assert.deepEqual(groups[0].pages.map(page => page.path), ['/use', '/use/camera', '/use/delivery', '/use/sports', '/use/portraits'])
  assert.deepEqual(groups[1].pages, adminPages)
  assert.deepEqual(groups[2].pages, [operatingPage])
  assert.deepEqual(groups[3].pages, [])
})

test('keeps the section headings available before navigation is supplied', () => {
  const groups = manualNavigationGroups()
  assert.deepEqual(groups.map(group => group.title), ['Use Cases', 'Workspace Administration', 'Operating ShutterSpool', 'Development', 'Roadmap', 'Feedback'])
  assert.ok(groups.every(group => group.pages.length === 0))
})
