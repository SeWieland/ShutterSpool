import { fileURLToPath } from 'node:url'
import { operatorPages } from './shared/operator-pages.mjs'
import { defineCollection, defineContentConfig } from '@nuxt/content'

export default defineContentConfig({
  collections: {
    landing: defineCollection({ type: 'page', source: 'index.md' }),
    docs: defineCollection({
      type: 'page',
      source: [
        { include: '**/*.md', exclude: ['index.md', '**/*.draft.md'] },
        ...Object.entries(operatorPages).map(([source, prefix]) => ({
          cwd: fileURLToPath(new URL('../..', import.meta.url)),
          include: source.slice(1),
          prefix,
        })),
      ],
    }),
  },
})
