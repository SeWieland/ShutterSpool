import { createHash } from 'node:crypto'
import { readFileSync } from 'node:fs'
import { fileURLToPath } from 'node:url'
import manualMarkdown, { prepareOperatorPage } from './build/markdown-links.mjs'
import { requireSourceCommit } from './build/source-commit.mjs'
import { operatorPages } from './shared/operator-pages.mjs'
import sample from './build/release.example.json'

const markdownPlugin = new URL('./build/markdown-links.mjs', import.meta.url)
const markdownRevision = createHash('sha256')
  .update(readFileSync(markdownPlugin))
  .update(JSON.stringify(operatorPages))
  .digest('hex')
const sourceCommit = requireSourceCommit(process.env.SHUTTERSPOOL_DOCS_SOURCE_COMMIT)
const sampleBuild = process.env.SHUTTERSPOOL_DOCS_SAMPLE === '1'
const releaseFile = process.env.SHUTTERSPOOL_DOCS_RELEASE
const release = releaseFile ? JSON.parse(readFileSync(releaseFile, 'utf8')) : null
if (release && (sampleBuild || release.sourceCommit !== sourceCommit || !/^[a-f0-9]{64}$/.test(release.generation))) {
  throw new Error('The hosted edition must identify this release checkout and a unique asset generation.')
}
const assetBase = release ? `/edition-assets/${release.generation}` : ''
const coverageBuild = Boolean(process.env.SHUTTERSPOOL_DOCS_BROWSER_COVERAGE)
const github = {
  owner: 'SeWieland',
  name: 'ShutterSpool',
  url: 'https://github.com/SeWieland/ShutterSpool',
  branch: 'main',
}

export default defineNuxtConfig({
  extends: ['docus'],
  app: { cdnURL: assetBase ? assetBase + '/' : '' },
  image: release ? { provider: 'none' } : {},
  vue: { compilerOptions: { isCustomElement: tag => tag === 'likec4-view' } },
  devtools: { enabled: false },
  telemetry: false,
  appConfig: {
    // Docus otherwise embeds Git metadata from the enclosing checkout.
    github,
    socials: { github: github.url },
  },
  sourcemap: { client: coverageBuild ? 'hidden' : false },
  fonts: { families: [{ name: 'Manrope', provider: 'none' }] },
  docus: { assistant: { enabled: false } },
  mcp: { enabled: false },
  llms: { prerender: false },
  agentDiscovery: {
    source: false,
    discovery: { link: false, apiCatalog: false, sitemapXml: false },
    sitemap: { markdown: false },
    robots: { aiPolicy: false },
  },
  ogImage: { enabled: false },
  icon: { provider: 'server', fallbackToApi: false },
  site: { name: 'ShutterSpool Manual', url: 'https://docs.shutterspool.com', indexable: Boolean(release) },
  sitemap: { zeroPrerender: true, exclude: ['/**'] },
  runtimeConfig: {
    public: {
      edition: release ? {
        kind: 'release', version: release.tag, sourceCommit, publishedAt: release.publishedAt,
        packageSha256: release.packageSha256, notesSha256: release.notesSha256, generation: release.generation,
      } : {
        kind: sampleBuild ? 'sample' : 'preview',
        version: sampleBuild ? sample.version : null,
        sourceCommit,
      },
      assetBase,
      archivedHelp: release?.archive ?? null,
    },
  },
  content: {
    build: {
      markdown: {
        remarkPlugins: {
          'shutterspool-markdown-links': {
            instance: manualMarkdown,
            src: fileURLToPath(markdownPlugin).replaceAll('\\', '/'),
            // Nuxt Content hashes Markdown options rather than the transform's source.
            options: {
              revision: markdownRevision,
              assetBase,
              releaseNotes: release ? { body: release.body, sourceBase: `${github.url}/blob/${release.tag}/` } : null,
            },
          },
        },
      },
    },
  },
  nitro: {
    prerender: {
      routes: ['/help', '/help/camera', '/edition.json'],
      ignore: ['/openapi.json', '/sitemap.xml', ...(assetBase ? [assetBase + '/'] : [])],
      autoSubfolderIndex: true,
      failOnError: true,
    },
  },
  hooks: {
    'content:file:afterParse': prepareOperatorPage,
  },
})
