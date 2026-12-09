<script setup lang="ts">
const { edition, assetBase } = useRuntimeConfig().public
</script>

<template>
  <div class="manual-brand">
    <NuxtLink to="/" class="manual-home">
      <img :src="`${assetBase}/shutter.svg`" width="32" height="32" alt="">
      <span>ShutterSpool</span>
    </NuxtLink>
    <NuxtLink to="/changelog" class="manual-edition">
      <span class="sr-only">Changelog for </span>
      {{ edition.kind === 'release' ? edition.version : edition.version ? `Sample ${edition.version}` : 'Unreleased preview' }}
    </NuxtLink>
  </div>
</template>
