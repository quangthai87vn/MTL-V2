// Read-only smoke check. Never sends credentials or calls the ERP API.
import { createHash } from 'node:crypto'
import assert from 'node:assert/strict'

const origin = new URL(process.argv[2])
assert.ok(origin.protocol === 'https:' || ['localhost','127.0.0.1'].includes(origin.hostname))
let failed = false
async function get(path, mime) {
  const response = await fetch(new URL(path,origin.origin), {
    credentials:'omit', redirect:'error', signal:AbortSignal.timeout(12000),
  })
  const cache = response.headers.get('cache-control') || ''
  const type = response.headers.get('content-type') || ''
  const bytes = await response.text()
  const hash = createHash('sha256').update(bytes).digest('hex').slice(0,16)
  const ok = response.status === 200 && mime.test(type) && /\bno-store\b/i.test(cache) &&
    !/immutable|max-age\s*=\s*[1-9]/i.test(cache)
  console.log(ok?'OK':'FAIL',path,response.status,type,cache,hash)
  if (!ok) failed = true
  return bytes
}

const script = await get('/pwa-worker',/javascript/i)
for (const path of ['/mobile/pwa-worker','/sw.js','/mobile/sw.js',
  '/mobile/sw.js?v=0.1.52','/mobile/sw.js?v=0.1.53','/sw.js?v=0.1.53']) {
  if ((await get(path,/javascript/i)) !== script) {
    console.error('Worker differs:',path)
    failed=true
  }
}
for(const path of ['/sales','/mobile/','/mobile/index.html']) await get(path,/text\/html/i)
const manifest = JSON.parse(await get('/mobile/manifest.webmanifest',/manifest\+json/i))
assert.deepEqual([manifest.id,manifest.start_url,manifest.scope],['/mobile/','/sales','/'])
const info = JSON.parse(await get('/pwa-release',/application\/json/i))
assert.ok(Number.isFinite(Date.parse(info.builtAt)))
if (failed) process.exitCode=1
