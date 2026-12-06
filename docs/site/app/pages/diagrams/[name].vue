<script setup lang="ts">
const diagrams = {
  access: ['Workspace access', 'workspace-access'],
  credentials: ['Credential handling', 'credential-handling'],
  delivery: ['Delivery and reconciliation', 'release-and-delivery'],
  dependencies: ['Project dependencies', 'project-dependencies'],
  index: ['Camera and management requests', 'camera-and-management-requests'],
  ingest: ['Camera acceptance', 'acceptance-and-recovery'],
  removal: ['Removal and recovery', 'retention-and-erasure'],
  storage: ['Storage authority', 'acceptance-and-recovery'],
} as const
const name = useRoute().params.name as keyof typeof diagrams
if (!Object.hasOwn(diagrams, name)) {
  throw createError({ statusCode: 404, statusMessage: 'Diagram not found' })
}
const [title, section] = diagrams[name]
const source = `/media/architecture/${name}.png`
useSeoMeta({ title })
</script>

<template>
  <article class="mx-auto w-full max-w-screen-2xl p-4">
    <h1 class="text-2xl font-bold">{{ title }}</h1>
    <div class="my-3 flex flex-wrap items-center gap-x-6 gap-y-3">
      <label class="inline-flex items-center gap-2"><input type="checkbox"> Fit to width</label>
      <a :href="source" class="text-primary underline underline-offset-2">Open original PNG</a>
      <NuxtLink :to="`/develop/architecture#${section}`" class="text-primary underline underline-offset-2">Read the explanation</NuxtLink>
    </div>
    <div tabindex="0" role="region" :aria-label="title" class="diagram-scroll max-h-[70dvh] overflow-auto">
      <img :src="source" :alt="title" class="block max-w-none">
    </div>
  </article>
</template>

<style scoped>
article:has(input:checked) img {
  max-width: 100%;
}

.diagram-scroll:focus-visible {
  outline: 2px solid var(--ui-primary);
  outline-offset: 3px;
}
</style>
