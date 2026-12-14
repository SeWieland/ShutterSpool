<script setup lang="ts">
const { edition } = useRuntimeConfig().public
</script>

<template>
  <p v-if="edition.kind === 'current' && edition.version">
    Read the <a :href="`https://github.com/SeWieland/ShutterSpool/releases/tag/${edition.version}`">{{ edition.version }} release notes</a> for this edition.
  </p>
</template>
