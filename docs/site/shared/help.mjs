const source = 'https://github.com/SeWieland/ShutterSpool/blob'
// These published releases used the same two Markdown entry paths.
const legacyReleases = new Set([
  'v0.1.0-alpha.1',
  'v0.1.0-alpha.2',
  'v0.2.0-alpha.1',
  'v0.3.0-alpha.1',
  'v0.4.0-alpha.1',
  'v0.5.0-alpha.2',
  'v0.5.1-alpha.1',
  'v0.6.0-alpha.1',
])

/**
 * @param {unknown} version
 * @param {'general' | 'camera'} topic
 * @param {string | null} documentedVersion
 * @param {Record<string, {general: string, camera: string}> | null} archive
 */
export function resolveHelp(version, topic, documentedVersion, archive = null) {
  if (typeof version !== 'string' || !version) {
    return
  }

  if (version === documentedVersion) {
    return { kind: 'current', href: topic === 'camera' ? '/use/camera' : '/' }
  }

  if (archive) {
    if (Object.hasOwn(archive, version)) {
      return { kind: 'archive', href: `${source}/${version}/${archive[version][topic]}` }
    }
  } else if (legacyReleases.has(version)) {
    const path = topic === 'camera' ? 'docs/camera-compatibility.md' : 'docs/README.md'
    return { kind: 'archive', href: `${source}/${version}/${path}` }
  }
}
