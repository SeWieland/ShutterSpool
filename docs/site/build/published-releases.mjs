import { execFileSync } from 'node:child_process'

const releaseTag = /^v(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)(?:-[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?$/
const index = 'docs/README.md'
const camera = 'docs/site/content/use/camera.md'
const legacyCamera = 'docs/camera-compatibility.md'

export function publishedReleases(tagList, sourceCommit, cwd = import.meta.dirname) {
  const git = (...args) => execFileSync('git', args, { cwd, encoding: 'utf8' }).trim()
  const releases = {}
  let version = null
  for (const tag of tagList.trim().split(/\s+/)) {
    if (tag.length > 129 || !releaseTag.test(tag)) continue
    let commit
    try {
      commit = git('rev-parse', '--quiet', '--verify', `refs/tags/${tag}^{commit}`)
    } catch (error) {
      if (error.status !== 1) throw error
      console.warn(`Published release ${tag} has no commit in this checkout.`)
      continue
    }
    const paths = new Set(git('ls-tree', '--full-tree', '-r', '--name-only', commit, '--', index, camera, legacyCamera).split('\n'))
    if (!paths.has(index)) continue
    let cameraHelp = paths.has(legacyCamera) ? legacyCamera : undefined
    if (paths.has(camera)) {
      const markdown = git('show', `${commit}:${camera}`)
      cameraHelp = /^## Which cameras have been tested\?[ \t]*\r?$/m.test(markdown)
        ? `${camera}#which-cameras-have-been-tested`
        : camera
    }
    releases[tag] = { general: index, camera: cameraHelp }
    if (commit === sourceCommit) version ??= tag
  }
  return { releases, version }
}
