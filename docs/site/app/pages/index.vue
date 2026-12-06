<script setup lang="ts">
const { data: page } = await useAsyncData('manual-home', () => queryCollection('landing').path('/').first())

useHead({ link: [{ rel: 'canonical', href: 'https://docs.shutterspool.com/' }] })
useSeoMeta({
  title: () => page.value?.title,
  description: () => page.value?.description,
})
</script>

<template>
  <article v-if="page" class="help">
    <h1>{{ page.title }}</h1>
    <p>{{ page.description }}</p>
    <ContentRenderer :value="page" />
  </article>
</template>
