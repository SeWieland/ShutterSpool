import { relative } from 'node:path'
import { fileURLToPath } from 'node:url'
import { rewriteMarkdownLinks } from './build/markdown-links.mjs'
import { requireSourceCommit } from './build/source-commit.mjs'
import { operatorPages } from './shared/operator-pages.mjs'
import sample from './build/release.example.json'

const contentDir = fileURLToPath(new URL('./content/', import.meta.url))
const repositoryDir = fileURLToPath(new URL('../../', import.meta.url))
const sourceCommit = requireSourceCommit(process.env.SHUTTERSPOOL_DOCS_SOURCE_COMMIT)
const sampleBuild = process.env.SHUTTERSPOOL_DOCS_SAMPLE === '1'
const coverageBuild = Boolean(process.env.SHUTTERSPOOL_DOCS_BROWSER_COVERAGE)

export default defineNuxtConfig({
  extends: ['docus'],
  devtools: { enabled: false },
  telemetry: false,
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
    'content:file:beforeParse'({ file, parserOptions }) {
      if (file.extension !== '.md') {
        return
      }
      const sourcePath = relative(contentDir, file.path).replaceAll('\\', '/')
      const repositoryPath = relative(repositoryDir, file.path).replaceAll('\\', '/')
      if (sourcePath !== 'index.md') {
        file.body += `\n\n[Read the Markdown source](/__source__/${repositoryPath})\n`
      }
      parserOptions.markdown.remarkPlugins['shutterspool-markdown-links'] = {
        instance: () => rewriteMarkdownLinks(sourcePath, '/__source__'),
      }
    },
  },
})
