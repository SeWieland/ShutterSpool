import assert from 'node:assert/strict'
import { test } from 'node:test'
import { fileURLToPath } from 'node:url'
import manualMarkdown, { prepareOperatorPage, rewriteMarkdownLinks } from '../build/markdown-links.mjs'

const repository = new URL('../../../', import.meta.url)
const markdownFile = path => ({ path: fileURLToPath(new URL(path, repository)) })

test('release notes preserve GitHub links and code while suppressing active content', () => {
  const sourceBase = 'https://github.com/SeWieland/ShutterSpool/blob/v1.0.0/'
  const body = [
    '[Recovery][guide] · https://example.org/changes',
    '[guide]: deploy/operations/README.md',
    '![Offline][picture]',
    '[picture]: https://example.org/image',
    '<iframe src="https://example.org/frame"></iframe>',
    '```vue additional-attributes\n<button>Example</button>\n```',
  ].join('\n\n')
  const tree = { children: [] }
  manualMarkdown({ releaseNotes: { body, sourceBase } })(tree, markdownFile('docs/site/content/changelog.md'))
  const nodes = tree.children.flatMap(node => [node, ...(node.children ?? [])])
  assert.equal(nodes.find(node => node.type === 'definition' && node.identifier === 'guide').url, sourceBase + 'deploy/operations/README.md')
  assert.ok(nodes.some(node => node.type === 'link' && node.url === 'https://example.org/changes'))
  assert.ok(nodes.some(node => node.type === 'text' && node.value === 'Offline'))
  assert.ok(!nodes.some(node => ['html', 'image', 'imageReference'].includes(node.type)))
  const code = nodes.find(node => node.type === 'code')
  assert.equal(code.value, '<button>Example</button>')
  assert.equal(code.lang, null)
  assert.equal(code.meta, null)
})

test('renders revision-relative Markdown without editing its source', () => {
  const links = [
    { type: 'link', url: './camera.md#send-a-test-photograph' },
    { type: 'definition', url: '../operate/index.md' },
    { type: 'link', url: '../../../../docs/contributing/logging.md#event-id-ranges' },
    { type: 'link', url: 'https://example.test/a.md' },
    { type: 'link', url: '#same-page' },
    { type: 'link', url: './camera.md?from=manual#setup' },
    { type: 'image', url: '../../public/media/example.webp?size=small#frame' },
    { type: 'link', url: '?topic=manual' },
    { type: 'link', url: '/camera.md' },
    { type: 'inlineCode', value: '[camera](./camera.md)' },
  ]
  const source = 'https://github.com/SeWieland/ShutterSpool/blob/012345'
  rewriteMarkdownLinks('use/index.md', source)({ type: 'root', children: links })
  assert.deepEqual(links.map(node => node.url ?? node.value), [
    '/use/camera#send-a-test-photograph',
    '/operate',
    `${source}/docs/contributing/logging.md#event-id-ranges`,
    'https://example.test/a.md',
    '#same-page',
    '/use/camera?from=manual#setup',
    '/media/example.webp?size=small#frame',
    '?topic=manual',
    '/camera.md',
    '[camera](./camera.md)',
  ])
})

test('rewrites links for each manual article and appends its own source link', () => {
  const render = manualMarkdown()
  for (const [source, link, expected] of [
    ['docs/site/content/use/index.md', './camera.md#send-a-test-photograph', '/use/camera#send-a-test-photograph'],
    ['docs/site/content/operate/index.md', '../../../../deploy/README.md#get-a-published-release', '/operate/install#get-a-published-release'],
    ['deploy/README.md', 'operations/README.md', '/operate/recovery'],
    ['deploy/certificates/README.md', '../operations/README.md#stop-writers-before-capture', '/operate/recovery#stop-writers-before-capture'],
    ['deploy/operations/README.md', '../certificates/README.md#required-files', '/operate/certificates#required-files'],
  ]) {
    const node = { type: 'link', url: link, children: [{ type: 'text', value: 'Open procedure' }] }
    const tree = { type: 'root', children: [{ type: 'paragraph', children: [node] }] }
    render(tree, markdownFile(source))
    assert.equal(node.url, expected, source)
    assert.deepEqual(tree.children.slice(1), [{
      type: 'paragraph',
      children: [{
        type: 'link',
        url: `/__source__/${source}`,
        children: [{ type: 'text', value: 'Read the Markdown source' }],
      }],
    }], source)
  }
})

test('leaves unowned Markdown untouched by both build hooks', () => {
  const file = markdownFile('docs/contributing/style.md')
  const tree = { type: 'root', children: [{ type: 'link', url: './ui.md' }] }
  const content = { path: '/style', body: { value: [['h1', { id: 'style' }, 'Style']] } }
  const original = structuredClone({ tree, content })
  const render = manualMarkdown()

  render(tree, {})
  assert.deepEqual(tree, original.tree)
  render(tree, file)
  prepareOperatorPage({ file, content })
  assert.deepEqual({ tree, content }, original)
})

test('routes a packaged article with one title and preserves its anchor and formatted introduction', () => {
  const file = markdownFile('deploy/operations/README.md')
  const title = 'Provision, maintain and recover an installation'
  const description = 'Use umask 077 for backups.'
  const content = {
    path: '/operate/recovery/readme',
    title,
    description,
    seo: { title, description },
    body: {
      value: [
        ['h1', { id: 'provision-maintain-and-recover-an-installation' }, title],
        ['p', {}, 'Use ', ['code', {}, 'umask 077'], ' for backups.'],
        ['h2', { id: 'capture-a-complete-backup' }, 'Capture a complete backup'],
      ],
    },
  }
  const original = structuredClone(content)

  prepareOperatorPage({ file, content })

  assert.equal(content.path, '/operate/recovery')
  assert.equal(content.title, title)
  assert.equal(content.description, undefined)
  assert.deepEqual(content.seo, original.seo)
  assert.deepEqual(content.body.value, [
    ['div', { id: 'provision-maintain-and-recover-an-installation' }],
    ...original.body.value.slice(1),
  ])
})

test('assigns the package route when the parser already supplied the only title', () => {
  const file = markdownFile('deploy/certificates/README.md')
  const content = {
    title: 'Supply and replace certificates',
    description: 'Supply certificates from your issuing service.',
    body: { value: [['p', {}, 'Keep issuance credentials outside this installation.']] },
  }
  const original = structuredClone(content)

  prepareOperatorPage({ file, content })

  assert.deepEqual(content, { ...original, path: '/operate/certificates' })
})
