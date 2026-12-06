import { createHash } from 'node:crypto'
import { readFileSync } from 'node:fs'
import { relative } from 'node:path'
import { fileURLToPath } from 'node:url'
import manualMarkdown from './build/markdown-links.mjs'
import { requireSourceCommit } from './build/source-commit.mjs'
import { operatorPages } from './shared/operator-pages.mjs'
import sample from './build/release.example.json'

const repositoryDir = fileURLToPath(new URL('../../', import.meta.url))
const markdownPlugin = new URL('./build/markdown-links.mjs', import.meta.url)
const markdownRevision = createHash('sha256')
  .update(readFileSync(markdownPlugin))
  .update(JSON.stringify(operatorPages))
  .digest('hex')
const sourceCommit = requireSourceCommit(process.env.SHUTTERSPOOL_DOCS_SOURCE_COMMIT)
const sampleBuild = process.env.SHUTTERSPOOL_DOCS_SAMPLE === '1'
const coverageBuild = Boolean(process.env.SHUTTERSPOOL_DOCS_BROWSER_COVERAGE)
const github = {
  owner: 'SeWieland',
  name: 'ShutterSpool',
  url: 'https://github.com/SeWieland/ShutterSpool',
  branch: 'main',
}

export default defineNuxtConfig({
  extends: ['docus'],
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
  site: { name: 'ShutterSpool Manual', url: 'https://docs.shutterspool.com', indexable: false },
  sitemap: { zeroPrerender: true, exclude: ['/**'] },
  runtimeConfig: {
    public: {
      edition: {
        kind: sampleBuild ? 'sample' : 'preview',
        version: sampleBuild ? sample.version : null,
        sourceCommit,
      },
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
      ignore: ['/openapi.json', '/sitemap.xml'],
      autoSubfolderIndex: true,
      failOnError: true,
    },
  },
  hooks: {
    'content:file:afterParse'({ file, content }) {
      const source = '/' + relative(repositoryDir, file.path).replaceAll('\\', '/')
      if (Object.hasOwn(operatorPages, source)) {
        content.path = operatorPages[source]
      }
    },
  },
})
