import { defineCollection, defineContentConfig } from '@nuxt/content'

export default defineContentConfig({
  collections: {
    landing: defineCollection({ type: 'page', source: 'index.md' }),
    docs: defineCollection({
      type: 'page',
      source: { include: '**/*.md', exclude: ['index.md', '**/*.draft.md'] },
    }),
  },
})
