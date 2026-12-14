import { runBuildGit } from '../../../tools/build-git.mjs'

const versionCore = /^v(?:0|[1-9]\d*)(?:\.(?:0|[1-9]\d*)){2}$/
const prerelease = /^[\dA-Za-z-]+(?:\.[\dA-Za-z-]+)*$/
const index = 'docs/README.md'
const camera = 'docs/site/content/use/camera.md'
const legacyCamera = 'docs/camera-compatibility.md'

function isReleaseTag(tag) {
  if (tag.length > 129) return false
  const separator = tag.indexOf('-')
  if (separator < 0) return versionCore.test(tag)
  return versionCore.test(tag.slice(0, separator)) && prerelease.test(tag.slice(separator + 1))
}

function tagCommit(cwd, tag) {
  try {
    return runBuildGit(cwd, 'rev-parse', '--quiet', '--verify', `refs/tags/${tag}^{commit}`)
  } catch (error) {
    if (error.status !== 1) throw error
    console.warn(`Published release ${tag} has no commit in this checkout.`)
  }
}

function releaseDocumentation(cwd, commit) {
  const paths = new Set(runBuildGit(cwd, 'ls-tree', '--full-tree', '-r', '--name-only', commit, '--', index, camera, legacyCamera).split('\n'))
  if (!paths.has(index)) return
  let cameraHelp = paths.has(legacyCamera) ? legacyCamera : undefined
  if (paths.has(camera)) {
    const markdown = runBuildGit(cwd, 'show', `${commit}:${camera}`)
    cameraHelp = /^## Which cameras have been tested\?[ \t]*\r?$/m.test(markdown)
      ? `${camera}#which-cameras-have-been-tested`
      : camera
  }
  return { general: index, camera: cameraHelp }
}

export function publishedReleases(tagList, sourceCommit, cwd = import.meta.dirname) {
  const releases = {}
  let version = null
  for (const tag of tagList.trim().split(/\s+/)) {
    if (!isReleaseTag(tag)) continue
    const commit = tagCommit(cwd, tag)
    if (!commit) continue
    const documentation = releaseDocumentation(cwd, commit)
    if (!documentation) continue
    releases[tag] = documentation
    if (commit === sourceCommit) version ??= tag
  }
  return { releases, version }
}
