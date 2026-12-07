<script setup lang="ts">
import type { ContentNavigationItem } from '@nuxt/content'

const navigation = inject<Ref<ContentNavigationItem[]>>('navigation')
const route = useRoute()
const sections = [
  { title: 'Use Cases', path: '/use' },
  { title: 'Workspace Administration', path: '/admin' },
  { title: 'Operating ShutterSpool', path: '/operate' },
  { title: 'Development', path: '/develop' },
]
const groups = computed(() => sections.map(section => {
  const item = navigation?.value?.find(item => item.path === section.path)
  return { ...section, pages: item?.children ?? (item ? [item] : []) }
}))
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
