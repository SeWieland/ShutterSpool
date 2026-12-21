import { execFileSync } from 'node:child_process'
import { isAbsolute, join, parse } from 'node:path'

const systemGit = process.platform === 'win32'
  ? join(process.env.ProgramW6432 ?? process.env.ProgramFiles ?? 'C:\\Program Files', 'Git', 'cmd', 'git.exe')
  : '/usr/bin/git'

/**
 * @param {string} cwd
 * @param {...string} args
 */
export function runBuildGit(cwd, ...args) {
  const executable = process.env.SHUTTERSPOOL_GIT_EXECUTABLE ?? systemGit
  const usesCurrentDrive = process.platform === 'win32' && parse(executable).root.length === 1
  if (!isAbsolute(executable) || usesCurrentDrive) {
    throw new Error('Set SHUTTERSPOOL_GIT_EXECUTABLE to an absolute path to Git.')
  }
  return execFileSync(executable, args, { cwd, encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'] }).trim()
}
