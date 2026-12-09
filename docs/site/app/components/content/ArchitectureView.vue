<script setup lang="ts">
defineProps<{ view: string }>()
const { edition, assetBase } = useRuntimeConfig().public
const colorMode = useColorMode()
const frame = useTemplateRef<HTMLElement>('frame')
const visible = ref(false)
let observer: IntersectionObserver | undefined
let explorerObserver: MutationObserver | undefined

function rememberOpener(event: Event) {
  const path = event.composedPath()
  const root = path.find(node => node instanceof ShadowRoot)
  if (!root || path.some(node => node instanceof HTMLDialogElement)) return

  const opener = path.find(node => (node instanceof HTMLElement || node instanceof SVGElement) && node.tabIndex === 0)
  requestAnimationFrame(() => {
    const dialog = root.querySelector('dialog[open]')
    if (!dialog?.parentNode) return
    // LikeC4 removes the dialog before the browser can restore focus to the article.
    explorerObserver?.disconnect()
    explorerObserver = new MutationObserver(() => {
      if (dialog.isConnected) return
      explorerObserver?.disconnect()
      if (opener instanceof HTMLElement || opener instanceof SVGElement) opener.focus({ preventScroll: true })
      else frame.value?.focus({ preventScroll: true })
    })
    explorerObserver.observe(dialog.parentNode, { childList: true })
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
onBeforeUnmount(() => {
  observer?.disconnect()
  explorerObserver?.disconnect()
})

useHead(() => ({
  script: visible.value && !customElements.get('likec4-view')
    ? [{ key: 'architecture-model', src: `${assetBase}/architecture.js?v=${edition.sourceCommit}`, defer: true }]
    : [],
}))
</script>

<template>
  <div
    ref="frame"
    class="architecture-view"
    tabindex="-1"
    @keydown.enter.capture="rememberOpener"
    @keydown.space.capture="rememberOpener"
    @click.capture="rememberOpener"
  >
    <likec4-view v-if="visible" :view-id="view" :color-scheme="colorMode.value" dynamic-variant="sequence" browser />
    <slot />
  </div>
</template>

<style>
.architecture-view {
  min-height: clamp(22rem, 55vh, 38rem);
  margin-block: 1.5rem;
  border: 1px solid var(--ui-border);
  border-radius: 0.5rem;
}
.architecture-view:has(likec4-view:defined) > a {
  display: none;
}
@media (scripting: none) {
  .architecture-view {
    min-height: 0;
    border: 0;
  }
}
</style>
