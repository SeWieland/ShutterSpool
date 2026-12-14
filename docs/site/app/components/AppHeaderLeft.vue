<script setup lang="ts">
const { edition } = useRuntimeConfig().public
let label = 'Unreleased preview'
if (edition.kind === 'current') {
  label = edition.version || 'Current source'
} else if (edition.version) {
  label = `Sample ${edition.version}`
}
</script>

<template>
  <div class="manual-brand">
    <NuxtLink to="/" class="manual-home">
      <img src="/shutter.svg" width="32" height="32" alt="">
      <span>ShutterSpool</span>
    </NuxtLink>
    <NuxtLink to="/changelog" class="manual-edition">
      <span class="sr-only">Changelog for </span>
      {{ label }}
    </NuxtLink>
  </div>
</template>
