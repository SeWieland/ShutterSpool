export default defineNuxtRouteMiddleware((to) => {
  // Docus keys the prerendered page data by the route path.
  if (to.path !== '/' && to.path.endsWith('/')) {
    return navigateTo({
      path: to.path.slice(0, -1),
      query: to.query,
      hash: to.hash,
    }, { replace: true })
  }
})
