<script setup lang="ts">
import type { ContentNavigationItem } from '@nuxt/content'
import { manualNavigationGroups } from '../../shared/navigation.mjs'

const navigation = inject<Ref<ContentNavigationItem[]>>('navigation')
const route = useRoute()
const groups = computed(() => manualNavigationGroups(navigation?.value))
</script>

<template>
  <nav aria-label="Manual topics" class="manual-navigation">
    <div v-for="group in groups" :key="group.path">
      <h2>{{ group.title }}</h2>
      <ul>
        <li v-for="page in group.pages" :key="page.path">
          <NuxtLink :to="page.path" :aria-current="(route.path === '/' ? '/use' : route.path) === page.path ? 'page' : undefined">
            {{ page.title }}
          </NuxtLink>
        </li>
      </ul>
    </div>
  </nav>
</template>
