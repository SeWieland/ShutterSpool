<script setup lang="ts">
const props = defineProps<{ path: string }>()
const { data: page } = await useAsyncData(`article:${props.path}`, () => queryCollection('docs').path(props.path).first())
if (!page.value) {
  throw createError({ statusCode: 404, statusMessage: 'Page not found', fatal: true })
}

const canonical = new URL(props.path, useSiteConfig().url).href
const description = page.value.description || page.value.seo?.description
useHead({ link: [{ rel: 'canonical', href: canonical }] })
useSeoMeta({
  title: page.value.title,
  description,
  ogTitle: page.value.title,
  ogDescription: description,
  ogType: 'article',
  ogUrl: canonical,
  ogImage: new URL('/media/curation-rating.webp', useSiteConfig().url).href,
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
    </UPageBody>
  </article>
</template>
