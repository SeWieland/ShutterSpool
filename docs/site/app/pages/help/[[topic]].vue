<script setup lang="ts">
import { resolveHelp } from '~~/shared/help.mjs'

const route = useRoute()
const { edition, releases } = useRuntimeConfig().public
const camera = computed(() => route.params.topic === 'camera')

if (route.params.topic && !camera.value) {
  throw createError({ statusCode: 404, statusMessage: 'Help topic not found' })
}

const mounted = shallowRef(false)
const requested = computed(() => mounted.value ? route.query.version : undefined)
const target = computed(() => resolveHelp(requested.value, camera.value ? 'camera' : 'general', edition.version, releases))
const heading = computed(() => camera.value ? 'Camera help' : 'Find help for your version')
const manualLabel = edition.kind === 'current' ? 'Read the current manual' : 'Read the unreleased preview'

useSeoMeta({ title: heading, description: 'Find the ShutterSpool manual that matches your installed version.', robots: 'noindex, follow' })

onMounted(() => {
  mounted.value = true
})
watch(target, (match) => {
  if (match?.kind === 'current') {
    return navigateTo(match.href, { replace: true })
  }
})
</script>

<template>
  <article class="help">
    <h1>{{ heading }}</h1>
    <div aria-live="polite">
      <template v-if="target">
        <p>Documentation for <strong>{{ requested }}</strong> is available.</p>
        <p v-if="target.topicFallback">This release uses the documentation index for camera help.</p>
        <p><NuxtLink :to="target.href">{{ target.kind === 'archive' ? 'Read this version on GitHub' : 'Open the manual' }}</NuxtLink></p>
      </template>
      <p v-else-if="mounted && requested !== undefined">
        This site has no matching guide for the requested version. Check the version in your installation before choosing other instructions.
      </p>
      <p v-else>Your installation’s release version is unavailable here. The current manual may cover a different version.</p>
    </div>
    <ul class="help-choices">
      <li><NuxtLink :to="camera ? '/use/camera' : '/'">{{ manualLabel }}</NuxtLink></li>
      <li><a href="https://github.com/SeWieland/ShutterSpool/releases">Find your version in the published releases</a></li>
    </ul>
  </article>
</template>
