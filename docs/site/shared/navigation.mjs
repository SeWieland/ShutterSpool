const sections = [
  { title: 'Use Cases', path: '/use' },
  { title: 'Workspace Administration', path: '/admin' },
  { title: 'Operating ShutterSpool', path: '/operate' },
  { title: 'Development', path: '/develop' },
  { title: 'Roadmap', path: '/roadmap' },
  { title: 'Feedback', path: '/feedback' },
]
const useOrder = ['/use', '/use/camera', '/use/delivery', '/use/gallery', '/use/android', '/use/trash', '/use/workspace']
const rank = new Map(useOrder.map((path, index) => [path, index]))

/** @param {import('@nuxt/content').ContentNavigationItem[]} [navigation] */
export function manualNavigationGroups(navigation) {
  return sections.map(section => {
    const item = navigation?.find(item => item.path === section.path)
    const pages = item?.children ?? (item ? [item] : [])
    if (section.path === '/use') {
      return { ...section, pages: pages.toSorted((a, b) => (rank.get(a.path) ?? rank.size) - (rank.get(b.path) ?? rank.size)) }
    }
    return { ...section, pages }
  })
}
