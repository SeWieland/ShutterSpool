<script setup lang="ts">
const props = defineProps<{ href?: string, target?: string }>()
const { edition, assetBase } = useRuntimeConfig().public
const destination = computed(() => {
  const path = props.href
  if (path?.startsWith('/__source__/')) {
    return path.replace('/__source__', `https://github.com/SeWieland/ShutterSpool/blob/${edition.sourceCommit}`)
  }
  return path
})
</script>

<template>
  <NuxtLink
    :href="destination"
    :target="props.target"
    :external="destination?.startsWith(`${assetBase}/media/`)"
    class="text-primary underline underline-offset-2"
  >
    <slot />
  </NuxtLink>
</template>
