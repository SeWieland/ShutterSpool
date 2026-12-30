import { mountSuspended } from '@nuxt/test-utils/runtime'
import { flushPromises } from '@vue/test-utils'
import { afterEach, expect, test, vi } from 'vitest'
import App from '../app/app.vue'

const subject = '12345678-1234-4321-8000-000000000001'
const windowId = '12345678-1234-4321-8000-000000000002'
const snapshot = {
  checkedAt: '2026-12-30T12:00:00Z', serverReady: false, budget: 2 ** 31,
  settings: { cameraHost: 'camera.example', reservedBytes: 2 ** 20 },
  slots: [{ name: 'Prepared', allocation: 1024 }],
  workspaces: [{ name: 'Studio', ready: true, allocatedBytes: 2 ** 30, metrics: null }],
  window: null,
}
const open = { ...snapshot, window: { id: windowId, name: 'New', allocation: 1024,
  issuer: 'https://participants.example', terms: 'Trial terms' } }

async function dashboard(...replies: unknown[]) {
  const meta = document.createElement('meta')
  meta.name = 'csrf-token'
  meta.content = 'synthetic'
  document.head.append(meta)
  const transport = vi.fn(async (_url: string, _init: RequestInit) => {
    const reply = replies.shift()
    return reply ? Response.json(reply) : new Response(null, { status: 503 })
  })
  vi.stubGlobal('fetch', transport)
  const app = await mountSuspended(App)
  await flushPromises()
  return { app, transport }
}

afterEach(() => {
  document.querySelector('meta[name="csrf-token"]')?.remove()
  vi.unstubAllGlobals()
})

test('closed window and missing readings do not become an assignment form or zero totals', async () => {
  const { app } = await dashboard(snapshot)
  expect(app.text()).toContain('Server not ready')
  expect(app.text()).toContain('Metrics unavailable')
  expect(app.text()).toContain('Queue and issue totals are unknown')
  expect(app.text()).toContain('Prepared')
  expect(app.text()).toContain('camera.example')
  expect(app.find('#subject').exists()).toBe(false)
})

test('an unavailable registry differs from an empty installation', async () => {
  const { app } = await dashboard({ ...snapshot, workspaces: null }, { ...snapshot, workspaces: [] })
  expect(app.text()).toContain('Registry unavailable')
  expect(app.find('#setup').exists()).toBe(false)
  await app.get('.toolbar button').trigger('click')
  await flushPromises()
  expect(app.text()).toContain('No registered workspaces')
})

test('refresh failure hides stale controls and preserves authenticated logout', async () => {
  const { app } = await dashboard(open, null)
  expect(app.get('#setup').text()).toContain('Trial terms')
  await app.get('.toolbar button').trigger('click')
  await flushPromises()
  expect(app.find('#subject').exists()).toBe(false)
  expect(app.text()).toContain('Sign out')
  expect(app.get('form[action="/logout"] input').attributes('value')).toBe('synthetic')
})

test.each([
  [{ problem: 'Window closed' }, 'Window closed'],
  [null, 'No confirmed result'],
  [{ outcome: 'Provisioned New' }, 'Provisioned New'],
])('assignment requires fresh confirmation and preserves the result on refresh failure (%s)', async (result, message) => {
  const { app, transport } = await dashboard(open, result, null)
  const checkbox = app.get('input[type="checkbox"]')
  await checkbox.setValue(true)
  await app.get('#subject').setValue(subject)
  const form = app.get('#setup form')
  await form.trigger('submit')
  expect(transport).toHaveBeenCalledTimes(1)
  await checkbox.setValue(true)
  await form.trigger('submit')
  await flushPromises()
  const [url, init] = transport.mock.calls[1]!
  expect(url).toMatch(/\/provision$/)
  expect(new Headers(init.headers).get('RequestVerificationToken')).toBe('synthetic')
  expect(JSON.parse(await new Response(init.body).text())).toEqual({ subject, confirmed: true, window: windowId })
  expect(transport.mock.calls.filter(([url]) => url.endsWith('/provision'))).toHaveLength(1)
  expect(app.text()).toContain(message)
})

test('reports sampled quota, queue and failures for a reachable workspace', async () => {
  const metrics = { accepted: 74, delivered: 68, queued: 4, failures: 2, quotaBytes: 1024,
    usedBytes: 512, observedAt: '2026-12-30T11:59:50Z' }
  const { app } = await dashboard({ ...snapshot, serverReady: true,
    workspaces: [{ ...snapshot.workspaces[0], metrics }] })
  expect(app.get('article').text()).toContain('Sampled 10s ago')
  expect(app.get('article progress').attributes('value')).toBe('512')
  expect(app.get('article .warning').text()).toContain('2')
})
