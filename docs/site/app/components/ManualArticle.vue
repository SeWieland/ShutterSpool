<script setup lang="ts">
const props = defineProps<{ path: string }>()
const { data: page } = await useAsyncData(`article:${props.path}`, () => queryCollection('docs').path(props.path).first())
if (!page.value) {
  throw createError({ statusCode: 404, statusMessage: 'Page not found', fatal: true })
}

const canonical = new URL(props.path, useSiteConfig().url).href
useHead({ link: [{ rel: 'canonical', href: canonical }] })
useSeoMeta({
  title: page.value.title,
  description: page.value.description,
  ogTitle: page.value.title,
  ogDescription: page.value.description,
  ogType: 'article',
  ogUrl: canonical,
})
</script>

<template>
  <article v-if="page" class="manual-article">
    <UPageHeader :title="page.title" :description="page.description" />
    <details v-if="page.body.toc?.links.length" class="manual-outline">
      <summary>On this page</summary>
      <ul>
        <li v-for="heading in page.body.toc.links" :key="heading.id">
          <a :href="`#${heading.id}`">{{ heading.text }}</a>
        </li>
      </ul>
    </details>
    <UPageBody>
      <ContentRenderer :value="page" class="manual-prose" />
      <DocsPageHeaderLinks />
    </UPageBody>
  </article>
</template>
