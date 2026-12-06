<script setup lang="ts">
const { edition } = useRuntimeConfig().public
</script>

<template>
  <a :href="`https://github.com/SeWieland/ShutterSpool/tree/${edition.sourceCommit}/docs/site/content`">Read the Markdown source</a>
</template>
