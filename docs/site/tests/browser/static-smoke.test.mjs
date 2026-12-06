import { readFile } from 'node:fs/promises'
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
    const collect = coverage && options?.javaScriptEnabled !== false
    try {
      if (collect) {
        await page.coverage.startJSCoverage({ resetOnNavigation: false })
      }
      await run(page)
      if (collect) {
        const entries = await page.coverage.stopJSCoverage()
        // Vite emits direct chunks with flat, dotless names and matching hidden maps.
        const assets = entries.filter((entry) => {
          const url = new URL(entry.url)
          return url.origin === origin.origin && /^\/_nuxt\/[\w-]+\.js$/.test(url.pathname)
        })
        const mappedEntries = await Promise.all(assets.map(async (entry) => {
          const local = new URL(new URL(entry.url).pathname.slice(1), publicOutput)
          const sourceMap = JSON.parse(await readFile(new URL(`${local.href}.map`), 'utf8'))
          return { ...entry, url: local.href, sourceMap }
        }))
        await coverage.add(mappedEntries)
      }
    } finally {
      await page.close()
    }
  })
}

browserTest('every full-size architecture diagram opens on an opaque white background', async (page) => {
  await page.goto(new URL('/develop/architecture', origin).href)
  const links = page.getByRole('link', { name: /open the full-size/i })
  const views = await links.evaluateAll(anchors => anchors.map(anchor => anchor.href))
  assert.equal(new Set(views).size, 8)
  for (const view of views) {
    const url = new URL(view)
    assert.equal(url.origin, origin.origin)
    assert.match(url.pathname, /^\/diagrams\/[\w-]+$/)
    const expected = `/media/architecture/${url.pathname.split('/').pop()}.png`
    await page.goto(view)
    assert.equal(await page.getByRole('link', { name: 'Open original PNG' }).getAttribute('href'), expected)
    const displayed = page.getByRole('region').getByRole('img')
    assert.equal(await displayed.getAttribute('src'), expected)
    const corner = await displayed.evaluate(async (image) => {
      await image.decode()
      const context = new OffscreenCanvas(1, 1).getContext('2d')
      context.drawImage(image, 0, 0)
      return [...context.getImageData(0, 0, 1, 1).data]
    })
    assert.deepEqual(corner, [255, 255, 255, 255], expected)
  }
})

browserTest('a mistyped diagram link in the manual shows the not-found page', async (page) => {
  await page.route('**/develop/architecture/_payload.json*', async (route) => {
    const response = await route.fetch()
    await route.fulfill({ response, body: (await response.text()).replace('delivery.png', 'deliveri.png') })
  })
  await page.goto(new URL('/develop/architecture', origin).href, { waitUntil: 'networkidle' })
  await page.getByRole('link', { name: 'Open the full-size delivery and reconciliation view' }).click()
  await page.waitForURL(new URL('/diagrams/deliveri', origin).href)
  await page.getByRole('heading', { name: 'Page not found' }).waitFor()
  await page.getByText('404', { exact: true }).waitFor()
  assert.equal(await page.getByRole('link', { name: 'Open original PNG' }).count(), 0)
})

for (const [input, width] of [['keyboard', 1440], ['touch', 320]]) {
  browserTest(`a reader opens the delivery diagram with ${input} and returns to the topic`, async (page) => {
    const topic = new URL('/develop/architecture#release-and-delivery', origin)
    await page.goto(topic.href, { waitUntil: 'networkidle' })
    await page.waitForFunction(() => document.getElementById('__nuxt')?.__vue_app__ != null)
    const link = page.getByRole('link', { name: 'Open the full-size delivery and reconciliation view' })
    for (const anchor of [link, page.getByRole('link', { name: 'Camera transfer limits' })]) {
      assert.equal(await anchor.evaluate(el => getComputedStyle(el).textDecorationLine), 'underline')
    }
    if (input === 'touch') {
      await link.tap()
    } else {
      await link.focus()
      await page.keyboard.press('Enter')
    }
    const region = page.getByRole('region', { name: 'Delivery and reconciliation' })
    const image = region.getByRole('img')
    await image.evaluate(image => image.decode())
    assert.ok(await image.evaluate(image => image.width === image.naturalWidth && image.width > innerWidth))
    if (input === 'touch') {
      const { x, y, width, height } = await region.boundingBox()
      const session = await page.context().newCDPSession(page)
      const finger = fraction => [{ x: x + width * fraction, y: y + height / 2 }]
      await session.send('Input.dispatchTouchEvent', { type: 'touchStart', touchPoints: finger(0.8) })
      await session.send('Input.dispatchTouchEvent', { type: 'touchMove', touchPoints: finger(0.4) })
      await session.send('Input.dispatchTouchEvent', { type: 'touchEnd', touchPoints: [] })
      await session.detach()
    } else {
      await page.getByRole('checkbox', { name: 'Fit to width' }).focus()
      await page.keyboard.press('Tab')
      await page.keyboard.press('Tab')
      assert.ok(await region.getByRole('link', { name: 'Open original PNG' }).evaluate(el => el === document.activeElement))
      await page.keyboard.press('ArrowRight')
      await page.keyboard.press('ArrowDown')
      await page.waitForFunction(() => document.querySelector('.diagram-scroll').scrollTop > 0)
    }
    await page.waitForFunction(() => document.querySelector('.diagram-scroll').scrollLeft > 0)
    await page.getByRole('checkbox', { name: 'Fit to width' }).check()
    assert.ok(await image.evaluate(image => image.width <= image.parentElement.clientWidth))
    await page.getByRole('link', { name: 'Open original PNG' }).click()
    await page.waitForURL(new URL('/media/architecture/delivery.png', origin).href)
    assert.equal(await page.evaluate(() => document.contentType), 'image/png')
    await page.locator('img').evaluate(image => image.decode())
    await page.goBack()
    await page.waitForURL(new URL('/diagrams/delivery', origin).href)
    await region.waitFor()
    await page.goBack()
    await page.waitForURL(topic.href)
    await page.getByRole('heading', { name: 'Release and delivery' }).waitFor()
    assert.equal(new URL(page.url()).hash, topic.hash)
  }, { viewport: { width, height: 800 }, isMobile: input === 'touch', hasTouch: input === 'touch' })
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
  await page.setViewportSize({ width: 320, height: 786 })
  assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth))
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

browserTest('Help offers explicit alternatives for an unrecognized version', async (page) => {
  await page.goto(new URL('/help?version=v99.1.0-alpha.4', origin).href)
  await page.getByText('This site has no matching guide', { exact: false }).waitFor()
  assert.equal(await page.getByRole('link', { name: 'Read this version on GitHub' }).count(), 0)
  await page.getByRole('link', { name: 'Read the unreleased preview' }).waitFor()
})

browserTest('a deep link and camera reload stay readable when the search data fails', async (page) => {
  let blockedSearch = false
  await page.route('**/__nuxt_content/docs/sql_dump.txt*', (route) => {
    blockedSearch = true
    return route.abort()
  })
  const requested = new URL('/operate/?from=manual#check-a-release-package-before-installation', origin)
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
