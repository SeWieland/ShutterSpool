import { defineVitestProject } from '@nuxt/test-utils/config'
import { defineConfig } from 'vitest/config'

export default defineConfig(async () => ({
  test: {
    projects: [await defineVitestProject({
      test: {
        environment: 'nuxt',
        environmentOptions: { nuxt: { domEnvironment: 'happy-dom' } },
        hookTimeout: 30_000,
        testTimeout: 30_000,
      },
    })],
    coverage: { provider: 'v8', include: ['app/**/*.{ts,vue}'], reporter: ['text', 'lcovonly'] },
  },
}))
