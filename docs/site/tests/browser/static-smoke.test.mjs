import assert from 'node:assert/strict'
import { after, before, test } from 'node:test'
import { fileURLToPath } from 'node:url'
import { CoverageReport } from 'monocart-coverage-reports'
import { chromium } from 'playwright'
import { requireSourceCommit } from '../../build/source-commit.mjs'
import sample from '../../build/release.example.json' with { type: 'json' }

const origin = new URL(process.env.DOCS_URL || 'http://127.0.0.1:8080')
const sourceCommit = requireSourceCommit(process.env.SHUTTERSPOOL_DOCS_SOURCE_COMMIT)
const coverageDir = process.env.SHUTTERSPOOL_DOCS_BROWSER_COVERAGE
const publicOutput = new URL('../../.output/public/', import.meta.url)
const coverage = coverageDir ? new CoverageReport({
  baseDir: fileURLToPath(new URL('../../../..', import.meta.url)),
  outputDir: coverageDir,
  reports: ['lcovonly'],
  sourcePath: path => path.startsWith('app/') ? `docs/site/${path}` : path,
  sourceFilter: path => path.startsWith('docs/site/app/'),
  outputFilter: entry => entry.sourcePath.startsWith('docs/site/app/'),
}) : undefined
let browser

before(async () => {
  browser = await chromium.launch()
})

after(async () => {
  await browser?.close()
  await coverage?.generate()
})

function browserTest(name, run, options) {
  test(name, { timeout: 30_000 }, async () => {
    const page = await browser.newPage(options)
    page.setDefaultTimeout(10_000)
    if (coverage && options?.javaScriptEnabled !== false) {
      await page.coverage.startJSCoverage({ resetOnNavigation: false })
    }
    try {
      await run(page)
    } finally {
      if (coverage && options?.javaScriptEnabled !== false) {
        const entries = await page.coverage.stopJSCoverage()
        const localEntries = entries.flatMap((entry) => {
          const url = new URL(entry.url)
          if (url.origin !== origin.origin || !url.pathname.startsWith('/_nuxt/')) {
            return []
          }
          // Resolve the served chunks' maps against the files copied into the container.
          return [{ ...entry, url: new URL(url.pathname.slice(1), publicOutput).href }]
        })
        await coverage.add(localEntries)
      }
      await page.close()
    }
  })
}

test('the static edition identifies the checked-out revision and excludes indexing', async () => {
  const request = path => fetch(new URL(path, origin))
  const edition = await request('/edition.json')
  assert.equal(edition.status, 200)
  assert.deepEqual(await edition.json(), { kind: 'sample', version: sample.version, sourceCommit })
  const missing = await Promise.all(['/absent-topic', '/sitemap.xml', '/sitemap.md'].map(request))
  assert.deepEqual(missing.map(response => response.status), [404, 404, 404])
  assert.match(await (await request('/robots.txt')).text(), /^Disallow: \/$/m)
})

browserTest('the home page has all three audience links without JavaScript', async (page) => {
  await page.goto(new URL('/', origin).href)
  const paths = ['Use', 'Operate', 'Develop'].map(label => {
    return page.getByRole('link', { name: `${label} ShutterSpool` }).getAttribute('href')
  })
  assert.deepEqual(await Promise.all(paths), ['/use', '/operate', '/develop'])
}, { javaScriptEnabled: false })

browserTest('a reader follows guide links and finds the camera task through local keyboard search', async (page) => {
  const searchPayloads = []
  await page.route('**/*', route => {
    return new URL(route.request().url()).origin === origin.origin ? route.continue() : route.abort()
  })
  page.on('response', (response) => {
    if (new URL(response.url()).pathname.includes('/__nuxt_content/')) {
      searchPayloads.push(response.url())
    }
  })

  await page.goto(new URL('/', origin).href)
  assert.match(await page.title(), /ShutterSpool manual/i)
  assert.equal(await page.locator('meta[name=robots]').getAttribute('content'), 'noindex, nofollow')
  await page.getByRole('link', { name: 'Use ShutterSpool' }).click()
  await page.waitForURL(url => url.pathname === '/use')
  await page.getByRole('link', { name: 'Send one picture from the camera' }).click()
  await page.getByRole('heading', { name: 'Send a test photograph' }).waitFor()
  await page.reload({ waitUntil: 'networkidle' })
  await page.getByRole('heading', { name: 'Camera setup', exact: true }).waitFor()
  assert.equal(await page.locator('link[rel=alternate][type="text/markdown"]').count(), 0)
  const guideLink = await page.getByRole('link', { name: 'See tested camera conditions and model-specific instructions' }).getAttribute('href')
  assert.equal(guideLink, `https://github.com/SeWieland/ShutterSpool/blob/${sourceCommit}/docs/camera-compatibility.md#camera-setup`)
  const sourceLink = await page.getByRole('link', { name: 'Read the Markdown source' }).getAttribute('href')
  assert.equal(sourceLink, `https://github.com/SeWieland/ShutterSpool/tree/${sourceCommit}/docs/site/content`)

  await page.keyboard.press('Control+k')
  const search = page.getByRole('dialog').getByRole('textbox')
  await search.fill('Send a test photograph')
  await page.getByRole('option', { name: /Send a test photograph/ }).waitFor()
  await page.keyboard.press('Escape')
  assert.ok(searchPayloads.length > 0, 'Search must load the static content data locally')
})

for (const [path, destination] of [['/help', '/'], ['/help/camera', '/use/camera']]) {
  browserTest(`${path} opens the exact current hosted edition`, async (page) => {
    await page.goto(new URL(`${path}?version=${sample.version}`, origin).href)
    await page.waitForURL(url => url.pathname === destination && !url.search)
  })
}

browserTest('archived camera Help links to its exact historical Markdown', async (page) => {
  await page.goto(new URL('/help/camera?version=v0.1.0-alpha.1', origin).href)
  const archive = page.getByRole('link', { name: 'Read this version on GitHub' })
  assert.equal(await archive.getAttribute('href'), 'https://github.com/SeWieland/ShutterSpool/blob/v0.1.0-alpha.1/docs/camera-compatibility.md')
})

for (const version of ['v0.5.0-alpha.1', 'v99.1.0-alpha.4', 'development', 'https://example.test/']) {
  browserTest(`Help offers alternatives for ${version}`, async (page) => {
    await page.goto(new URL(`/help?version=${encodeURIComponent(version)}`, origin).href)
    await page.getByText('This site has no matching guide', { exact: false }).waitFor()
    assert.equal(await page.getByRole('link', { name: 'Read this version on GitHub' }).count(), 0)
    await page.getByRole('link', { name: 'Read the unreleased preview' }).waitFor()
  })
}

for (const [path, title] of [['/use', 'Use'], ['/use/camera', 'Camera setup'], ['/operate', 'Operate'], ['/develop', 'Develop']]) {
  browserTest(`${path} reflows to 320px`, async (page) => {
    await page.goto(new URL(path, origin).href)
    await page.getByRole('heading', { name: title, exact: true }).waitFor()
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth))
  }, { viewport: { width: 320, height: 786 } })
}

for (const path of ['/operate', '/operate/?from=manual#check-a-release-package-before-installation']) {
  browserTest(`${path} keeps reading and navigation available when search data fails`, async (page) => {
    let blockedSearch = false
    await page.route('**/__nuxt_content/docs/sql_dump.txt*', (route) => {
      blockedSearch = true
      return route.abort()
    })
    const requested = new URL(path, origin)
    const response = await page.goto(requested.href, { waitUntil: 'networkidle' })
    assert.equal(response.status(), 200)
    assert.ok(blockedSearch)
    const canonical = new URL(page.url())
    assert.equal(canonical.pathname, '/operate')
    assert.equal(canonical.search, requested.search)
    assert.equal(canonical.hash, requested.hash)
    await page.getByRole('heading', { name: 'Check a release package before installation' }).waitFor()
    await page.getByRole('link', { name: 'ShutterSpool', exact: true }).click()
    await page.getByRole('link', { name: 'Use ShutterSpool' }).click()
    await page.getByRole('link', { name: 'Send one picture from the camera' }).click()
    await page.getByRole('heading', { name: 'Send a test photograph' }).waitFor()
    await page.reload({ waitUntil: 'networkidle' })
    await page.getByRole('heading', { name: 'Send a test photograph' }).waitFor()
    assert.equal(new URL(page.url()).hash, '#send-a-test-photograph')
  })
}
