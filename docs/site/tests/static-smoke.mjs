import assert from 'node:assert/strict'
import { execFileSync } from 'node:child_process'
import { chromium } from 'playwright'
import sample from '../build/release.example.json' with { type: 'json' }

const origin = new URL(process.env.DOCS_URL || 'http://127.0.0.1:8080')
const sourceCommit = execFileSync('git', ['rev-parse', 'HEAD'], { encoding: 'utf8' }).trim()
const editionResponse = await fetch(new URL('/edition.json', origin))
assert.equal(editionResponse.status, 200)
assert.deepEqual(await editionResponse.json(), { kind: 'sample', version: sample.version, sourceCommit })
assert.equal((await fetch(new URL('/absent-topic', origin))).status, 404)
assert.equal((await fetch(new URL('/sitemap.xml', origin))).status, 404)
assert.equal((await fetch(new URL('/sitemap.md', origin))).status, 404)
assert.match(await (await fetch(new URL('/robots.txt', origin))).text(), /^Disallow: \/$/m)

const browser = await chromium.launch()
try {
  const htmlOnly = await browser.newPage({ javaScriptEnabled: false })
  await htmlOnly.goto(new URL('/', origin).href)
  for (const [label, path] of [['Use', '/use'], ['Operate', '/operate'], ['Develop', '/develop']]) {
    const link = htmlOnly.getByRole('link', { name: `${label} ShutterSpool` })
    assert.equal(await link.getAttribute('href'), path)
  }
  await htmlOnly.close()

  const page = await browser.newPage()
  page.setDefaultTimeout(10_000)
  const searchPayloads = new Set()
  await page.route('**/*', route => {
    return new URL(route.request().url()).origin === origin.origin ? route.continue() : route.abort()
  })
  page.on('response', response => {
    if (new URL(response.url()).pathname.includes('/__nuxt_content/')) {
      searchPayloads.add(response.url())
    }
  })

  await page.goto(new URL('/', origin).href)
  assert.match(await page.title(), /ShutterSpool manual/i)
  assert.equal(await page.locator('meta[name=robots]').getAttribute('content'), 'noindex, nofollow')
  await page.getByRole('link', { name: 'Use ShutterSpool' }).click()
  await page.waitForURL(url => /^\/use\/?$/.test(url.pathname))
  await page.getByRole('link', { name: 'Send one picture from the camera' }).click()
  await page.getByRole('heading', { name: 'Send a test photograph' }).waitFor()
  await page.reload({ waitUntil: 'networkidle' })
  await page.getByRole('heading', { name: 'Camera setup', exact: true }).waitFor()
  assert.equal(await page.locator('link[rel=alternate][type="text/markdown"]').count(), 0)
  assert.match(await page.getByRole('link', { name: 'See tested camera conditions and model-specific instructions' }).getAttribute('href'), new RegExp(`/blob/${sourceCommit}/docs/camera-compatibility.md#camera-setup$`))

  await page.keyboard.press('Control+k')
  const search = page.getByRole('dialog').getByRole('textbox')
  await search.fill('Send a test photograph')
  await page.getByRole('option', { name: /Send a test photograph/ }).waitFor()
  await page.keyboard.press('Escape')
  assert.ok(searchPayloads.size > 0, 'Search must load the static content data locally')

  for (const [path, destination] of [['/help', '/'], ['/help/camera', '/use/camera']]) {
    await page.goto(new URL(`${path}?version=${sample.version}`, origin).href)
    await page.waitForURL(url => url.pathname.replace(/\/$/, '') === destination.replace(/\/$/, '') && !url.search)
  }

  await page.goto(new URL('/help/camera?version=v0.1.0-alpha.1', origin).href)
  const archive = page.getByRole('link', { name: 'Read this version on GitHub' })
  assert.match(await archive.getAttribute('href'), /\/blob\/v0\.1\.0-alpha\.1\/docs\/camera-compatibility\.md$/)

  for (const query of ['v0.5.0-alpha.1', 'v99.1.0-alpha.4', 'development', 'https://example.test/']) {
    await page.goto(new URL(`/help?version=${encodeURIComponent(query)}`, origin).href)
    await page.getByText('This site has no matching guide', { exact: false }).waitFor()
    assert.equal(await archive.count(), 0)
  }

  await page.setViewportSize({ width: 320, height: 786 })
  for (const [path, title] of [['/use', 'Use'], ['/use/camera', 'Camera setup'], ['/operate', 'Operate'], ['/develop', 'Develop']]) {
    await page.goto(new URL(path, origin).href)
    await page.getByRole('heading', { name: title, exact: true }).waitFor()
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), `${path} should fit a 320px viewport`)
  }
  for (const path of ['/operate', '/operate/?from=manual#check-a-release-package-before-installation']) {
    const reading = await browser.newPage()
    try {
      reading.setDefaultTimeout(5000)
      let blockedSearch = false
      await reading.route('**/__nuxt_content/docs/sql_dump.txt*', (route) => {
        blockedSearch = true
        return route.abort()
      })
      const response = await reading.goto(new URL(path, origin).href, { waitUntil: 'networkidle' })
      assert.equal(response.status(), 200)
      assert.ok(blockedSearch)
      const requested = new URL(path, origin)
      const canonical = new URL(reading.url())
      assert.equal(canonical.pathname, '/operate')
      assert.equal(canonical.search, requested.search)
      assert.equal(canonical.hash, requested.hash)
      await reading.getByRole('heading', { name: 'Check a release package before installation' }).waitFor()
      await reading.getByRole('link', { name: 'ShutterSpool', exact: true }).click()
      await reading.getByRole('link', { name: 'Use ShutterSpool' }).click()
      await reading.getByRole('link', { name: 'Send one picture from the camera' }).click()
      await reading.getByRole('heading', { name: 'Send a test photograph' }).waitFor()
      await reading.reload({ waitUntil: 'networkidle' })
      await reading.getByRole('heading', { name: 'Send a test photograph' }).waitFor()
      assert.equal(new URL(reading.url()).hash, '#send-a-test-photograph')
    } finally {
      await reading.close()
    }
  }
  console.log('Static pages, Help, keyboard search, search-failure navigation, preview indexing and phone layout passed.')
} finally {
  await browser.close()
}
