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
const repository = 'https://github.com/SeWieland/ShutterSpool'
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

test('the static edition identifies the checked-out revision and excludes indexing', async () => {
  const request = path => fetch(new URL(path, origin))
  const edition = await request('/edition.json')
  assert.equal(edition.status, 200)
  assert.deepEqual(await edition.json(), { kind: 'sample', version: sample.version, sourceCommit })
  const missing = await Promise.all(['/absent-topic', '/sitemap.xml', '/sitemap.md'].map(request))
  assert.deepEqual(missing.map(response => response.status), [404, 404, 404])
  assert.match(await (await request('/robots.txt')).text(), /^Disallow: \/$/m)
})

const manualSections = ['Use Cases', 'Workspace Administration', 'Operating ShutterSpool', 'Development', 'Roadmap', 'Feedback']

browserTest('the first transfer and desktop topic navigation work without JavaScript', async (page) => {
  await page.goto(new URL('/', origin).href)
  await page.getByRole('heading', { level: 1, name: 'Save a camera photo to your phone' }).waitFor()
  assert.equal(await page.locator('link[rel="canonical"]').getAttribute('href'), 'https://docs.shutterspool.com/use')
  const topics = page.getByRole('navigation', { name: 'Manual topics' })
  assert.deepEqual(await topics.getByRole('heading').allTextContents(), manualSections)
  const firstTopics = await topics.getByRole('list').first().getByRole('link').evaluateAll(links => links.map(link => link.pathname))
  assert.deepEqual(firstTopics.slice(0, 3), ['/use', '/use/camera', '/use/delivery'])
  await page.getByRole('heading', { name: 'In your browser', exact: true }).waitFor()
  await page.getByRole('heading', { name: 'In the Android app', exact: true }).waitFor()
  await page.getByRole('link', { name: 'Connect your first camera', exact: true }).click()
  await page.getByRole('heading', { level: 1, name: 'Connect the first camera to your workspace' }).waitFor()
  await topics.locator('a[href="/operate"]').click()
  assert.equal(new URL(page.url()).pathname.replace(/\/$/, ''), '/operate')
}, { javaScriptEnabled: false })

browserTest('the phone walkthrough links the first shot to its rating and both delivery outcomes', async (page) => {
  await page.goto(new URL('/', origin).href)
  await page.getByRole('main').getByRole('link', { name: 'rate and release a RAW+JPEG shot' }).click()
  const guide = page.getByRole('article')
  await guide.getByRole('heading', { name: 'Rate and release a RAW+JPEG shot' }).waitFor()
  for (const label of [/Curation shows/, /Delivery details shows/]) {
    const screen = guide.getByRole('img', { name: label })
    await screen.scrollIntoViewIfNeeded()
    await screen.evaluate(image => image.decode())
    assert.ok(await screen.evaluate(image => image.width <= image.naturalWidth))
  }
  assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth))
  const fullSize = guide.getByRole('link', { name: /Curation shows/ })
  await fullSize.press('Enter')
  await page.waitForURL(url => url.pathname === '/media/curation-rating.webp')
  await page.goBack()
  await fullSize.tap()
  await page.waitForURL(url => url.pathname === '/media/curation-rating.webp')
  await page.goBack()
  await page.setViewportSize({ width: 1280, height: 840 })
  const panel = guide.getByRole('img', { name: /Delivery details shows/ })
  await panel.scrollIntoViewIfNeeded()
  await panel.evaluate(image => image.decode())
  assert.equal(await panel.evaluate(image => image.width), 342)
  assert.equal(await panel.evaluate(image => image.closest('a,button,[aria-haspopup]')), null)
}, { viewport: { width: 320, height: 786 }, hasTouch: true })

browserTest('the manual header and footer link to the public repository', async (page) => {
  await page.goto(new URL('/', origin).href)
  for (const landmark of ['banner', 'contentinfo']) {
    const link = page.getByRole(landmark).getByRole('link', { name: /GitHub/i })
    assert.equal(await link.count(), 1)
    assert.equal(await link.getAttribute('href'), repository)
  }
  const headerLink = page.getByRole('banner').getByRole('link', { name: 'GitHub', exact: true })
  await headerLink.focus()
  assert.ok(await headerLink.evaluate(link => link.matches(':focus-visible')))
})

browserTest('the phone menu opens the Trash task', async (page) => {
  await page.goto(new URL('/', origin).href)
  await page.getByRole('button', { name: 'Open menu' }).click()
  const topics = page.getByRole('dialog').getByRole('navigation', { name: 'Manual topics' })
  await topics.waitFor()
  assert.deepEqual(await topics.getByRole('heading').allTextContents(), manualSections)
  await topics.getByRole('link', { name: 'Restore a Capture from Trash' }).click()
  await page.getByRole('heading', { level: 1, name: 'Restore a Capture from Trash' }).waitFor()
  await page.getByText('Restore photograph', { exact: true }).waitFor()
}, { viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true })

browserTest('a reader follows guide links and finds photographer and administration tasks through local keyboard search', async (page) => {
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
  assert.match(await page.title(), /Save a camera photo to your phone/i)
  assert.equal(await page.locator('meta[name=robots]').getAttribute('content'), 'noindex, nofollow')
  await page.getByRole('link', { name: 'Send one picture from the camera' }).click()
  await page.getByRole('heading', { name: 'Send a test photograph' }).waitFor()
  await page.reload({ waitUntil: 'networkidle' })
  await page.getByRole('heading', { name: 'Connect your camera over FTPS', exact: true }).waitFor()
  await page.setViewportSize({ width: 320, height: 786 })
  assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth))
  assert.equal(await page.locator('link[rel=alternate][type="text/markdown"]').count(), 0)
  await page.getByRole('heading', { name: 'Which cameras have been tested?' }).waitFor()
  const sourceLink = await page.getByRole('link', { name: 'Read the Markdown source' }).getAttribute('href')
  assert.equal(sourceLink, `https://github.com/SeWieland/ShutterSpool/blob/${sourceCommit}/docs/site/content/use/camera.md`)

  await page.keyboard.press('Control+k')
  const search = page.getByRole('dialog').getByRole('textbox')
  await search.fill('Send a test photograph')
  await page.getByRole('option', { name: /Send a test photograph/ }).waitFor()
  await search.fill('Invite someone to your workspace')
  await page.getByRole('dialog').locator('a[href="/admin/members"]').waitFor()
  await page.keyboard.press('Escape')
  assert.ok(searchPayloads.length > 0, 'Search must load the static content data locally')
})

browserTest('a reader can reach Feedback from the camera guide and use either channel without a mail handler', async (page) => {
  await page.goto(new URL('/use/camera', origin).href, { waitUntil: 'networkidle' })
  await page.getByRole('link', { name: 'share your result' }).click()
  await page.waitForURL(url => url.pathname === '/feedback')
  const article = page.getByRole('main')
  const address = article.getByText('support@shutterspool.com', { exact: true })
  const raw = await readFile(new URL('../../content/feedback.md', import.meta.url), 'utf8')
  const issue = article.getByRole('link', { name: 'Open a GitHub issue', exact: true })
  const issueUrl = 'https://github.com/SeWieland/ShutterSpool/issues/new'
  await issue.waitFor({ state: 'visible' })
  assert.equal(await issue.getAttribute('href'), issueUrl)
  assert.ok(raw.includes('(' + issueUrl + ')'))
  const drafts = article.getByRole('link', { name: 'Open email draft', exact: true })
  assert.equal(await drafts.count(), 4)
  for (const [index, category] of ['General feedback', 'Problem report', 'Improvement suggestion', 'Camera report'].entries()) {
    const link = drafts.nth(index)
    const href = await link.getAttribute('href')
    const url = new URL(href)
    assert.equal(url.protocol, 'mailto:')
    assert.equal(url.pathname, 'support@shutterspool.com')
    assert.deepEqual([...url.searchParams.keys()], ['subject', 'body'])
    assert.equal(url.searchParams.get('subject'), '[ShutterSpool] ' + category)
    assert.ok(raw.includes('(' + href + ')'), 'tag-local Markdown must offer the same editable draft')
    if (category === 'Camera report') {
      assert.deepEqual(url.searchParams.get('body').split('\r\n'), [
        'Camera model:', 'Protocol or profile tried:', 'Outcome (worked, partly worked or failed):',
        'Firmware (optional):', 'Short description (optional):',
      ])
      // Suppress the external mail client and leave the browser at its handoff.
      await link.evaluate(anchor => anchor.addEventListener('click', event => {
        event.preventDefault()
        anchor.dataset.activatedDraft = anchor.href
      }, { once: true }))
      await link.press('Enter')
      assert.equal(await link.getAttribute('data-activated-draft'), href)
    }
  }
  assert.equal(new URL(page.url()).pathname, '/feedback')
  assert.ok(await address.isVisible())
  assert.ok(await article.getByText(/Did it work, partly work or fail/).isVisible())
  assert.ok(await article.getByRole('link', { name: 'report privately to the project' }).isVisible())
}, { viewport: { width: 360, height: 800 } })

for (const [path, destination] of [['/help', '/'], ['/help/camera', '/use/camera#which-cameras-have-been-tested']]) {
  browserTest(`${path} opens the exact current hosted edition`, async (page) => {
    await page.goto(new URL(`${path}?version=${sample.version}`, origin).href)
    await page.waitForURL(url => url.pathname + url.hash === destination && !url.search)
  })
}

browserTest('archived camera Help links to its exact historical Markdown', async (page) => {
  await page.goto(new URL('/help/camera?version=v0.1.0-alpha.1', origin).href)
  const archive = page.getByRole('link', { name: 'Read this version on GitHub' })
  assert.equal(await archive.getAttribute('href'), 'https://github.com/SeWieland/ShutterSpool/blob/v0.1.0-alpha.1/docs/camera-compatibility.md')
})

browserTest('versioned Help uses a newly indexed archive in the static build', async (page) => {
  const tag = 'v0.0.0-docs-sample.2'
  for (const [route, destination] of [['/help', 'docs/README.md'], ['/help/camera', 'docs/site/content/use/camera.md#which-cameras-have-been-tested']]) {
    await page.goto(new URL(`${route}?version=${tag}`, origin).href)
    assert.equal(await page.getByRole('link', { name: 'Read this version on GitHub' }).getAttribute('href'),
      `https://github.com/SeWieland/ShutterSpool/blob/${tag}/${destination}`)
  }
})

browserTest('Help offers explicit alternatives for an unrecognized version', async (page) => {
  await page.goto(new URL('/help?version=v99.1.0-alpha.4', origin).href)
  await page.getByText('This site has no matching guide', { exact: false }).waitFor()
  assert.equal(await page.getByRole('link', { name: 'Read this version on GitHub' }).count(), 0)
  await page.getByRole('link', { name: 'Read the unreleased preview' }).waitFor()
})

browserTest('the current edition labels the manual in the header and Help page', async (page) => {
  await page.route('**/help', async (route) => {
    const response = await route.fetch()
    const html = (await response.text()).replace(`kind:"sample",version:"${sample.version}"`, 'kind:"current",version:""')
    await route.fulfill({ response, body: html })
  })

  await page.goto(new URL('/help', origin).href)
  await page.getByRole('link', { name: 'Current source' }).waitFor()
  await page.getByText('The current manual may cover a different version', { exact: false }).waitFor()
  await page.getByRole('link', { name: 'Read the current manual' }).waitFor()
})

browserTest('the changelog links its matching release tag when the edition is published', async (page) => {
  const tag = 'v0.6.0-alpha.1'
  await page.route('**/changelog', async (route) => {
    const response = await route.fetch()
    const html = (await response.text()).replace(`kind:"sample",version:"${sample.version}"`, `kind:"current",version:"${tag}"`)
    await route.fulfill({ response, body: html })
  })

  await page.goto(new URL('/changelog', origin).href)
  await page.getByRole('link', { name: `Changelog for ${tag}` }).waitFor()
  assert.equal(await page.getByRole('link', { name: `${tag} release notes` }).getAttribute('href'),
    `https://github.com/SeWieland/ShutterSpool/releases/tag/${tag}`)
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
  await page.getByRole('link', { name: 'Send one picture from the camera' }).click()
  await page.getByRole('heading', { name: 'Send a test photograph' }).waitFor()
  await page.reload({ waitUntil: 'networkidle' })
  await page.getByRole('heading', { name: 'Send a test photograph' }).waitFor()
  assert.equal(new URL(page.url()).hash, '#send-a-test-photograph')
})

browserTest('a contributor explores project dependencies and returns to the article', async (page) => {
  await page.goto(new URL('/develop/architecture#where-may-server-reference-infrastructure', origin).href)
  await page.locator('h2:target').filter({ hasText: 'Where may Server reference Infrastructure?' }).waitFor()
  const view = page.locator('likec4-view[view-id="dependencies"]')
  const opener = view.getByRole('button', { name: 'Explore diagram' })
  await opener.press('Enter')
  const explorer = page.getByRole('dialog')
  await explorer.getByLabel(/Relationship from Server to Infrastructure.*Composition only/).waitFor({ state: 'attached' })
  await page.keyboard.press('Escape')
  await explorer.waitFor({ state: 'hidden' })
  assert.ok(await opener.evaluate(button => button.matches(':focus')))
  assert.equal(new URL(page.url()).hash, '#where-may-server-reference-infrastructure')
})

browserTest('protected-read branches fit the article and explorer at desktop and phone widths', async (page) => {
  await page.goto(new URL('/develop/architecture#when-may-a-protected-read-return-media', origin).href)
  const view = page.locator('likec4-view[view-id="access"]')
  const opener = view.getByRole('button', { name: 'Explore diagram' })
  async function checkFrames(scope) {
    await scope.getByText('Permission missing or unconfirmed', { exact: true }).waitFor()
    const canvas = await scope.locator('.react-flow').elementHandle()
    await page.waitForFunction(flow => {
      const bounds = flow.getBoundingClientRect()
      return [...flow.querySelectorAll('.react-flow__node')].every(node => {
        const box = node.getBoundingClientRect()
        return box.left >= bounds.left && box.top >= bounds.top &&
          box.right <= bounds.right && box.bottom <= bounds.bottom
      })
    }, canvas, { timeout: 5000 })
  }
  for (const width of [1280, 320]) {
    await page.setViewportSize({ width, height: 840 })
    await checkFrames(view)
    await opener.press('Enter')
    const explorer = page.getByRole('dialog')
    await checkFrames(explorer)
    await page.keyboard.press('Escape')
    await explorer.waitFor({ state: 'hidden' })
  }
})

browserTest('packaged procedures and their exact sources are readable without JavaScript or images', async (page) => {
  await page.route('**/*', route => route.request().resourceType() === 'image' ? route.abort() : route.continue())
  const procedures = [
    ['Verify and extract the package', 'install#get-a-published-release', 'Get a published release', 'deploy/README.md'],
    ['Replace certificates after draining transfers', 'certificates#controlled-replacement', 'Controlled replacement', 'deploy/certificates/README.md'],
    ['check recovery eligibility', 'recovery#restore-into-an-isolated-candidate', 'Restore into an isolated candidate', 'deploy/operations/README.md'],
  ]
  for (const [label, route, heading, source] of procedures) {
    await page.goto(new URL('/operate', origin).href)
    const link = page.getByRole('link', { name: label, exact: true })
    assert.equal(await link.getAttribute('href'), `/operate/${route}`)
    await link.click()
    const article = page.getByRole('main')
    await article.getByRole('heading', { name: heading, exact: true }).waitFor()
    assert.equal(await article.getByRole('heading', { level: 1 }).count(), 1)
    assert.equal(new URL(page.url()).hash, `#${route.split('#')[1]}`)
    assert.equal(await article.getByRole('link', { name: 'Read the Markdown source' }).getAttribute('href'),
      `${repository}/blob/${sourceCommit}/${source}`)
    assert.equal(await article.locator('a[href*="/edit/"]').count(), 0)
  }
}, { javaScriptEnabled: false })

for (const topic of ['install', 'certificates', 'recovery']) {
  browserTest(`the ${topic} procedure fits a narrow phone screen`, async (page) => {
    const response = await page.goto(new URL(`/operate/${topic}`, origin).href)
    assert.equal(response.status(), 200)
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth))
  }, { viewport: { width: 320, height: 786 } })
}
