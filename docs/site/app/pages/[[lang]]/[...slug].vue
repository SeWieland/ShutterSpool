<script setup lang="ts">
definePageMeta({ layout: 'docs', key: route => route.path })
const route = useRoute()
</script>

<template>
  <ManualArticle :path="route.path" />
</template>
