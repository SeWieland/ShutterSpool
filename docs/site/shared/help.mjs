const source = 'https://github.com/SeWieland/ShutterSpool/blob'

/**
 * @param {unknown} version
 * @param {'general' | 'camera'} topic
 * @param {string | null | undefined} documentedVersion
 * @param {Record<string, { general: string, camera?: string }>} [releases]
 */
export function resolveHelp(version, topic, documentedVersion, releases = {}) {
  if (typeof version !== 'string' || !version) {
    return
  }

  if (version === documentedVersion) {
    return { kind: 'current', href: topic === 'camera' ? '/use/camera#which-cameras-have-been-tested' : '/' }
  }

  if (Object.hasOwn(releases, version)) {
    const release = releases[version]
    const path = release[topic] ?? release.general
    const href = `${source}/${version}/${path}`
    if (topic === 'camera' && !release.camera) return { kind: 'archive', href, topicFallback: true }
    return { kind: 'archive', href }
  }
}
