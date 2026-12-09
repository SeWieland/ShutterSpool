import { readFile } from 'node:fs/promises'
import { createHash } from 'node:crypto'
import assert from 'node:assert/strict'
import { after, before, test } from 'node:test'
import { fileURLToPath } from 'node:url'
import { CoverageReport } from 'monocart-coverage-reports'
import { chromium } from 'playwright'
import { requireSourceCommit } from '../../build/source-commit.mjs'
import sample from '../../build/release.example.json' with { type: 'json' }

const origin = new URL(process.env.DOCS_URL || 'http://127.0.0.1:8080')
const sourceCommit = requireSourceCommit(process.env.SHUTTERSPOOL_DOCS_SOURCE_COMMIT)
const release = process.env.SHUTTERSPOOL_DOCS_RELEASE ? JSON.parse(await readFile(process.env.SHUTTERSPOOL_DOCS_RELEASE, 'utf8')) : null
const version = release?.tag ?? sample.version
const assetBase = release ? `/edition-assets/${release.generation}` : ''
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

test('the static edition identifies the checked-out revision and publishes the appropriate indexing policy', async () => {
  const request = path => fetch(new URL(path, origin))
  const edition = await request('/edition.json')
  assert.equal(edition.status, 200)
  const identity = await edition.json()
  assert.equal(identity.version, version)
  assert.equal(identity.sourceCommit, sourceCommit)
  assert.equal(identity.kind, release ? 'release' : 'sample')
  assert.equal((await request('/absent-topic')).status, 404)
  assert.equal((await request('/sitemap.md')).status, 404)
  const sitemap = await request('/sitemap.xml')
  assert.equal(sitemap.status, release ? 200 : 404)
  const robots = await (await request('/robots.txt')).text()
  if (release) {
    const xml = await sitemap.text()
    assert.match(xml, /https:\/\/docs\.shutterspool\.com\/roadmap</)
    assert.doesNotMatch(xml, /\/help|\/edition-assets|\/demo|\/auth|\/invite\?/)
    assert.match(robots, /^Allow: \/$/m)
  } else {
    assert.match(robots, /^Disallow: \/$/m)
  }
})

const manualSections = ['Use Cases', 'Workspace Administration', 'Operating ShutterSpool', 'Development', 'Roadmap', 'Feedback']

if (release) {
  browserTest('each indexable article has its own canonical, description and social preview', async (page) => {
    const sitemap = await (await fetch(new URL('/sitemap.xml', origin))).text()
    const urls = await page.evaluate(xml => [...new DOMParser().parseFromString(xml, 'application/xml').querySelectorAll('loc')].map(node => node.textContent), sitemap)
    const titles = new Set()
    for (const url of urls) {
      const response = await fetch(new URL(new URL(url).pathname, origin))
      assert.equal(response.status, 200, url)
      const meta = await page.evaluate(html => {
        const doc = new DOMParser().parseFromString(html, 'text/html')
        return {
          title: doc.title,
          canonical: doc.querySelector('link[rel=canonical]')?.getAttribute('href'),
          description: doc.querySelector('meta[name=description]')?.content,
          socialDescription: doc.querySelector('meta[property="og:description"]')?.content,
          image: doc.querySelector('meta[property="og:image"]')?.content,
          robots: doc.querySelector('meta[name=robots]')?.content,
        }
      }, await response.text())
      assert.equal(meta.canonical, url)
      assert.ok(meta.description && meta.socialDescription, url)
      assert.ok(meta.image?.startsWith('https://docs.shutterspool.com' + assetBase + '/'), url)
      assert.doesNotMatch(meta.robots ?? '', /noindex/)
      assert.ok(meta.title && !titles.has(meta.title), url)
      titles.add(meta.title)
    }
  })

  browserTest('a hosted roadmap and changelog identify the published release without an external connection', async (page) => {
    await page.route('**/*', route => new URL(route.request().url()).origin === origin.origin ? route.continue() : route.abort())
    await page.goto(new URL('/roadmap', origin).href)
    await page.getByRole('link', { name: `${version} · ${release.publishedAt.slice(0, 10)}` }).click()
    await page.getByRole('heading', { name: version, exact: true }).waitFor()
    const identity = await (await page.request.get(new URL('/edition.json', origin).href)).json()
    const originalNotes = await page.request.get(new URL(assetBase + '/release-notes.txt', origin).href)
    assert.equal(originalNotes.status(), 200)
    assert.deepEqual(await originalNotes.body(), Buffer.from(release.body))
    assert.equal(identity.notesSha256, createHash('sha256').update(await originalNotes.body()).digest('hex'))
    const notes = page.locator('.release-notes')
    assert.equal(await notes.locator('iframe, script, img, video, audio, object, embed').count(), 0)
    if (version === 'v99.0.0-rehearsal.2') {
      await notes.getByRole('heading', { name: 'Install and recover' }).waitFor()
      assert.equal(await notes.getByRole('listitem').count(), 2)
      assert.equal(await notes.getByRole('link', { name: 'Install the Compose package' }).getAttribute('href'),
        `${repository}/blob/${version}/deploy/README.md`)
      assert.equal(await notes.getByRole('link', { name: 'Recover an installation' }).getAttribute('href'),
        'https://docs.shutterspool.com/operate/recovery')
      assert.equal(await notes.locator('strong').textContent(), 'Operator note:')
      await notes.getByText('Preserve the original recovery set.', { exact: false }).waitFor()
      await notes.getByText(/::navigation-list/).waitFor()
      assert.equal(await notes.getByRole('link', { name: 'Unsupported link' }).count(), 0)
      const roadmap = await (await page.request.get(new URL('/roadmap/', origin).href)).text()
      assert.ok(!roadmap.includes('Preserve the original recovery set.'))
    }
    assert.equal(await page.getByRole('link', { name: /Published .* on GitHub/ }).getAttribute('href'), `${repository}/releases/tag/${version}`)
    for (const selector of ['.manual-home img', 'link[rel=icon]']) {
      const file = await page.locator(selector).getAttribute(selector.includes('img') ? 'src' : 'href')
      assert.equal((await page.request.get(new URL(file, origin).href)).status(), 200)
    }
  })
}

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
  await page.waitForURL(url => url.pathname === assetBase + '/media/curation-rating.webp')
  await page.goBack()
  await fullSize.tap()
  await page.waitForURL(url => url.pathname === assetBase + '/media/curation-rating.webp')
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
  if (!release) assert.equal(await page.locator('meta[name=robots]').getAttribute('content'), 'noindex, nofollow')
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

for (const [path, destination] of [['/help', '/'], ['/help/camera', '/use/camera']]) {
  browserTest(`${path} opens the exact current hosted edition`, async (page) => {
    await page.goto(new URL(`${path}?version=${version}`, origin).href)
    await page.waitForURL(url => url.pathname === destination && !url.search)
  })
}

for (const [topic, path] of [['general', '/help'], ['camera', '/help/camera']]) {
  browserTest(`${topic} Help identifies archived and unknown versions`, async (page) => {
    const entries = release
      ? Object.entries(release.archive)
      : [['v0.1.0-alpha.1', { general: 'docs/README.md', camera: 'docs/camera-compatibility.md' }]]
    const archive = page.getByRole('link', { name: 'Read this version on GitHub' })
    for (const [tag, paths] of entries) {
      await page.goto(new URL(`${path}?version=${tag}`, origin).href)
      assert.equal(await archive.getAttribute('href'), `${repository}/blob/${tag}/${paths[topic]}`)
    }
    await page.goto(new URL(`${path}?version=unknown`, origin).href)
    await page.getByText('This site has no matching guide', { exact: false }).waitFor()
    assert.equal(await archive.count(), 0)
    await page.getByRole('link', { name: release ? `Read the ${version} manual` : 'Read the unreleased preview' }).waitFor()
  })
}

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
