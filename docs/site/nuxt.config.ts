import { execFileSync } from 'node:child_process'
import { relative } from 'node:path'
import { fileURLToPath } from 'node:url'
import { rewriteMarkdownLinks } from './build/markdown-links.mjs'
import sample from './build/release.example.json'

const siteDir = fileURLToPath(new URL('.', import.meta.url))
const contentDir = fileURLToPath(new URL('./content/', import.meta.url))
const sourceCommit = execFileSync('git', ['rev-parse', 'HEAD'], { cwd: siteDir, encoding: 'utf8' }).trim()
const sampleBuild = process.env.SHUTTERSPOOL_DOCS_SAMPLE === '1'

export default defineNuxtConfig({
  extends: ['docus'],
  devtools: { enabled: false },
  telemetry: false,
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
    'content:file:beforeParse'({ file, parserOptions }) {
      if (file.extension !== '.md') {
        return
      }
      const sourcePath = relative(contentDir, file.path).replaceAll('\\', '/')
      parserOptions.markdown.remarkPlugins['shutterspool-markdown-links'] = {
        instance: () => rewriteMarkdownLinks(sourcePath, '/__source__'),
      }
    },
  },
})
