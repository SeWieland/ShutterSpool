export default defineNuxtPlugin(() => {
  const router = useRouter()
  // Static hosts add a trailing slash before hydration canonicalizes the URL.
  onNuxtReady(() => {
    const topic = router.currentRoute.value.hash.slice(1)
    if (topic) document.getElementById(topic)?.scrollIntoView()
  })
})
