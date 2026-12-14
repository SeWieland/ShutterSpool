<script setup lang="ts">
const { edition } = useRuntimeConfig().public
const label = edition.kind === 'current'
  ? edition.version || 'Current source'
  : edition.version ? `Sample ${edition.version}` : 'Unreleased preview'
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
