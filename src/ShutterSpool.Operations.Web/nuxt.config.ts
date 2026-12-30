import { dependencyNotices, licenseInventory } from '../ShutterSpool.Web/scripts/dependency-notices.mjs'

export default defineNuxtConfig({
  ssr: false,
  modules: ['@nuxt/ui'],
  css: ['~/assets/main.css'],
  ui: { fonts: false, colorMode: false, experimental: { componentDetection: true } },
  hooks: {
    'app:resolve'(app) {
      // The fixed palette lives in main.css. Nuxt UI's dynamic palette injects inline styles.
      app.plugins = app.plugins.filter(plugin => !plugin.src.replaceAll('\\', '/').includes('/@nuxt/ui/dist/runtime/plugins/colors'))
    },
  },
  icon: {
    provider: 'none',
    mode: 'svg',
    clientBundle: { scan: { globInclude: ['app/**/*.{vue,ts}'] } },
  },
  vite: {
    plugins: [dependencyNotices()],
    environments: { client: { build: { license: { fileName: licenseInventory } } } },
  },
  app: { head: {
    title: 'Operations · ShutterSpool',
    htmlAttrs: { lang: 'en', class: 'dark' },
    link: [{ rel: 'icon', href: '/favicon.svg' }],
  } },
  prerender: { routes: ['/'] },
})
