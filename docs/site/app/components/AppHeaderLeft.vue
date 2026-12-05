<script setup lang="ts">
const { edition } = useRuntimeConfig().public
</script>

<template>
  <div class="manual-brand">
    <NuxtLink to="/" class="manual-home">
      <img src="/shutter.svg" width="32" height="32" alt="">
      <span>ShutterSpool</span>
    </NuxtLink>
    <NuxtLink to="/changelog" class="manual-edition">
      {{ edition.version ? `Sample ${edition.version}` : 'Unreleased preview' }}
    </NuxtLink>
  </div>
</template>
