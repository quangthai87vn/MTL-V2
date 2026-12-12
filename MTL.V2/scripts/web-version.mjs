import { execFileSync } from 'node:child_process'
import { createRequire } from 'node:module'

// Update this anchor together with the package version for a new major/minor series.
const baseCommit = '5b4a50fa2d8c2dda85c99c3af6bd64cbd7a63d5b'
const { version } = createRequire(import.meta.url)('../src/MTL.Web/package.json')
if (!/^\d+\.\d+\.\d+$/.test(version)) throw new Error('Expected a numeric web version')

// Each first-parent step represents one commit on main, including a merge exactly once.
const git = (...args) => execFileSync('git', args, { encoding: 'utf8' }).trim()
const distance = Number(git('rev-list', '--first-parent', '--count', baseCommit + '..HEAD'))
if (git('rev-parse', 'HEAD~' + distance) !== baseCommit) {
  throw new Error('Web version anchor missing from main history. Check the checkout depth and base commit.')
}

const [major, minor, patch] = version.split('.')
console.log([major, minor, Number(patch) + distance].join('.'))
