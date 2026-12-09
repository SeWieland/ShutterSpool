<script setup lang="ts">
const props = defineProps<{ path: string }>()
const { edition, assetBase } = useRuntimeConfig().public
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
  ogImage: new URL(assetBase + '/media/curation-rating.webp', useSiteConfig().url).href,
})
</script>

<template>
  <article v-if="page" class="manual-article">
    <UPageHeader :title="page.title" :description="page.description" />
    <p v-if="path === '/roadmap' && edition.kind === 'release'">
      Roadmap for <NuxtLink to="/changelog" class="text-primary underline underline-offset-2">{{ edition.version }} · {{ edition.publishedAt?.slice(0, 10) }}</NuxtLink>
    </p>
    <details v-if="page.body.toc?.links.length" class="manual-outline">
      <summary>On this page</summary>
      <ul>
        <li v-for="heading in page.body.toc.links" :key="heading.id">
          <a :href="`#${heading.id}`">{{ heading.text }}</a>
        </li>
      </ul>
    </details>
    <UPageBody>
      <div v-if="path === '/changelog' && edition.kind === 'release'" class="manual-prose">
        <h2>{{ edition.version }}</h2>
        <p><a :href="`https://github.com/SeWieland/ShutterSpool/releases/tag/${edition.version}`" class="text-primary underline underline-offset-2">Published {{ edition.publishedAt?.slice(0, 10) }} on GitHub</a></p>
        <ContentRenderer :value="page" class="manual-prose release-notes" />
        <p>GitHub Pages hosts this manual and logs visitor IP addresses for security. <a href="https://docs.github.com/en/pages/getting-started-with-github-pages/what-is-github-pages#data-collection" class="text-primary underline underline-offset-2">GitHub Pages data collection</a></p>
      </div>
      <ContentRenderer v-else :value="page" class="manual-prose" />
    </UPageBody>
  </article>
</template>
