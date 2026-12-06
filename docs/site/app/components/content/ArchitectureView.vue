<script setup lang="ts">
defineProps<{ view: string }>()
const { edition } = useRuntimeConfig().public
const colorMode = useColorMode()
const frame = useTemplateRef<HTMLElement>('frame')
const visible = ref(false)
let observer: IntersectionObserver | undefined
let opener: HTMLElement | SVGElement | undefined

function rememberFocus(event: FocusEvent) {
  const path = event.composedPath()
  const target = path[0]
  if (!path.some(node => node instanceof HTMLDialogElement) && (target instanceof HTMLElement || target instanceof SVGElement)) {
    opener = target
  }
}

function returnFromExplorer(event: Event) {
  const dialog = event.composedPath().find(node => node instanceof HTMLDialogElement)
  if (dialog) requestAnimationFrame(() => {
    // The native explorer unmounts its dialog before the browser can restore focus.
    if (!dialog.isConnected && document.activeElement === document.body) opener?.focus({ preventScroll: true })
  })
}

onMounted(() => {
  observer = new IntersectionObserver(([entry]) => {
    if (entry?.isIntersecting) {
      visible.value = true
      observer?.disconnect()
    }
  })
  observer.observe(frame.value!)
})
onBeforeUnmount(() => observer?.disconnect())

useHead(() => ({
  script: visible.value && !customElements.get('likec4-view')
    ? [{ key: 'architecture-model', src: `/architecture.js?v=${edition.sourceCommit}`, defer: true }]
    : [],
}))
</script>

<template>
  <div
    ref="frame"
    class="architecture-view"
    @focusin.capture="rememberFocus"
    @keydown.esc.capture="returnFromExplorer"
    @click.capture="returnFromExplorer"
  >
    <likec4-view v-if="visible" :view-id="view" :color-scheme="colorMode.value" dynamic-variant="sequence" browser />
    <slot />
  </div>
</template>

<style scoped>
.architecture-view {
  min-height: clamp(22rem, 55vh, 38rem);
  margin-block: 1.5rem;
  border: 1px solid var(--ui-border);
  border-radius: 0.5rem;
}
.architecture-view:has(likec4-view:defined) > :slotted(a) {
  display: none;
}
@media (scripting: none) {
  .architecture-view {
    min-height: 0;
    border: 0;
  }
}
</style>
