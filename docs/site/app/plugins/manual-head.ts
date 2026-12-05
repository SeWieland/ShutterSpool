export default defineNuxtPlugin({
  dependsOn: ['nuxt:head'],
  setup() {
    // The static preview serves HTML. Markdown stays in its source revision.
    injectHead()?.hooks?.hook('tags:resolve', (context) => {
      context.tags = context.tags.filter(tag => tag.tag !== 'link' || tag.props.rel !== 'alternate' || tag.props.type !== 'text/markdown')
    })
  },
})
