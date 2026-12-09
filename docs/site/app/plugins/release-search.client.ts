export default defineNuxtPlugin({
  enforce: 'pre',
  setup() {
    const { assetBase } = useRuntimeConfig().public
    if (!assetBase) return
    // Nuxt Content uses a fixed SQL path. Cached clients need their edition's search database.
    globalThis.$fetch = $fetch.create({
      onRequest(context) {
        if (typeof context.request === 'string' && context.request.startsWith('/__nuxt_content/')) {
          context.request = assetBase + context.request
        }
      },
    })
  },
})
