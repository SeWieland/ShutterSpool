import { createHash } from 'node:crypto'
import { readFileSync } from 'node:fs'
import { fileURLToPath } from 'node:url'
import manualMarkdown, { prepareOperatorPage } from './build/markdown-links.mjs'
import { publishedReleases } from './build/published-releases.mjs'
import { requireSourceCommit } from './build/source-commit.mjs'
import { operatorPages } from './shared/operator-pages.mjs'
import sample from './build/release.example.json'

const markdownPlugin = new URL('./build/markdown-links.mjs', import.meta.url)
const markdownRevision = createHash('sha256')
  .update(readFileSync(markdownPlugin))
  .update(JSON.stringify(operatorPages))
  .digest('hex')
const sourceCommit = requireSourceCommit(process.env.SHUTTERSPOOL_DOCS_SOURCE_COMMIT)
const publishedBuild = process.env.SHUTTERSPOOL_DOCS_PUBLISHED === '1'
const sampleBuild = !publishedBuild && process.env.SHUTTERSPOOL_DOCS_SAMPLE === '1'
const published = publishedBuild
  ? publishedReleases(process.env.SHUTTERSPOOL_DOCS_RELEASE_TAGS ?? '', sourceCommit)
  : { releases: {}, version: null }
const coverageBuild = Boolean(process.env.SHUTTERSPOOL_DOCS_BROWSER_COVERAGE)
const github = {
  owner: 'SeWieland',
  name: 'ShutterSpool',
  url: 'https://github.com/SeWieland/ShutterSpool',
  branch: 'main',
}

export default defineNuxtConfig({
  extends: ['docus'],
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
  site: { name: 'ShutterSpool Manual', url: 'https://docs.shutterspool.com', indexable: publishedBuild },
  sitemap: publishedBuild ? {} : { zeroPrerender: true, exclude: ['/**'] },
  runtimeConfig: {
    public: {
      edition: {
        kind: publishedBuild ? 'current' : sampleBuild ? 'sample' : 'preview',
        version: sampleBuild ? sample.version : published.version,
        sourceCommit,
      },
      releases: sampleBuild ? sample.releases : published.releases,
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
            options: { revision: markdownRevision },
          },
        },
      },
    },
  },
  nitro: {
    prerender: {
      routes: ['/help', '/help/camera', '/edition.json'],
      ignore: publishedBuild ? ['/openapi.json'] : ['/openapi.json', '/sitemap.xml'],
      autoSubfolderIndex: true,
      failOnError: true,
    },
  },
  hooks: {
    'content:file:afterParse': prepareOperatorPage,
  },
})
