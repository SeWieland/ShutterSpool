<script setup lang="ts">
const { socials } = useAppConfig()
</script>

<template>
  <UButton
    :to="socials.github"
    target="_blank"
    icon="i-simple-icons-github"
    aria-label="GitHub"
    color="neutral"
    variant="ghost"
  />
</template>
