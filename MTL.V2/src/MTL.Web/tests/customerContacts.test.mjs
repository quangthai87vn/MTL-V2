// Run from MTL.Web with node --experimental-strip-types --test tests/customerContacts.test.mjs
import assert from 'node:assert/strict'
import test from 'node:test'
import { prepareContacts, previewGoogleSync } from '../src/lib/customerContacts.ts'

const oauth = {
  initTokenClient: options => ({ requestAccessToken: () => options.callback({ access_token: 'test' }) }),
}
const rows = Array.from({ length: 403 }, (_, i) => ({
  fullName: 'Khách ' + i, phone: '09' + String(i).padStart(8, '0'), email: i + '@example.test',
  address: 'private',
}))

function mockPeople(t, send) {
  const writes = []
  t.mock.method(globalThis, 'fetch', async (url, options) => {
    if (url === 'https://openidconnect.googleapis.com/v1/userinfo') {
      return Response.json({ email: 'user@example.test', email_verified: true })
    }
    if (url.includes('/me/connections?')) {
      return Response.json(new URL(url).searchParams.has('pageToken')
        ? { connections: [{ emailAddresses: [{ value: '1@EXAMPLE.TEST' }] }] }
        : { connections: [{ phoneNumbers: [{ value: '+84 900 000 000' }] }], nextPageToken: 'next' })
    }
    assert.equal(url, 'https://people.googleapis.com/v1/people:batchCreateContacts')
    const { contacts } = JSON.parse(options.body)
    writes.push(contacts)
    return send(contacts)
  })
  return writes
}

function success(contacts) {
  return Response.json({ createdPeople: contacts.map((_, i) => ({ person: { resourceName: 'people/' + i } })) })
}

test('preview deduplicates across pages, then sends only new contacts in sequential batches', async t => {
  const writes = mockPeople(t, success)
  const { contacts, duplicates, invalid } = prepareContacts([...rows, rows[0], { fullName: 'Empty' }])
  assert.equal(duplicates, 1)
  assert.equal(invalid, 1)
  const plan = await previewGoogleSync(oauth, 'client', contacts)
  assert.equal(plan.existing, 2)
  assert.equal(writes.length, 0)
  const progress = []
  await plan.create(p => progress.push(p), new AbortController().signal)
  assert.deepEqual(writes.map(batch => batch.length), [200, 200, 1])
  assert.equal(writes[0][0].contactPerson.names[0].givenName, 'MTL Khách 2')
  assert.ok(!JSON.stringify(writes).includes('private'))
  assert.deepEqual(progress.at(-1), { confirmed: 401, attempted: 401 })
})

test('an incomplete response stops further writes without retrying', async t => {
  const writes = mockPeople(t, contacts => success(contacts.slice(1)))
  const plan = await previewGoogleSync(oauth, 'client', prepareContacts(rows).contacts)
  const progress = []
  await assert.rejects(plan.create(p => progress.push(p), new AbortController().signal), /chưa xác nhận/)
  assert.equal(writes.length, 1)
  assert.deepEqual(progress.at(-1), { confirmed: 199, attempted: 200 })
})

test('stopping waits for the current batch and prevents the next one', async t => {
  const stop = new AbortController()
  const writes = mockPeople(t, contacts => { stop.abort(); return success(contacts) })
  const plan = await previewGoogleSync(oauth, 'client', prepareContacts(rows).contacts)
  await plan.create(() => {}, stop.signal)
  assert.equal(writes.length, 1)
})

function mockReplace(t, { failAt, stop, changed = false } = {}) {
  const writes = []
  let scans = 0
  t.mock.method(globalThis, 'fetch', async (url, options) => {
    assert.equal(options.headers.Authorization, 'Bearer test')
    if (url.endsWith('/userinfo')) return Response.json({ email: 'user@example.test', email_verified: true })
    if (url.includes('/me/connections?')) {
      const params = new URL(url).searchParams
      assert.equal(params.get('sources'), 'READ_SOURCE_TYPE_CONTACT')
      if (params.has('pageToken')) return Response.json({
        connections: [{ resourceName: 'people/extra', etag: changed ? String(scans) : 'same' }],
      })
      scans++
      return Response.json({
        connections: Array.from({ length: 1000 }, (_, i) => ({
          resourceName: 'people/c' + i,
          ...(i === 0 && { phoneNumbers: [{ value: rows[0].phone }] }),
        })),
        nextPageToken: 'page2', totalItems: 1001,
      })
    }
    const body = JSON.parse(options.body)
    assert.equal(options.method, 'POST')
    if (url.endsWith(':batchDeleteContacts')) {
      writes.push(body.resourceNames)
      if (writes.length === failAt) return new Response('', { status: 429 })
      stop?.abort()
      return Response.json({})
    }
    assert.ok(url.endsWith(':batchCreateContacts'))
    writes.push(body.contacts)
    return success(body.contacts)
  })
  return writes
}

test('replacement requires a matching email, deletes all pages first, then imports even existing contacts once', async t => {
  const writes = mockReplace(t)
  const plan = await previewGoogleSync(oauth, 'client', prepareContacts(rows).contacts, true)
  const signal = new AbortController().signal
  const removed = []
  const confirmation = { email: plan.email, onDelete: p => removed.push(p) }
  assert.equal(plan.deleteCount, 1001)
  assert.equal(plan.existing, 1)
  assert.equal(plan.total, 403)
  await assert.rejects(plan.create(() => {}, signal), /email/)
  await assert.rejects(plan.create(() => {}, signal, { ...confirmation, email: 'other@example.test' }), /email/)
  assert.deepEqual(writes, [])
  await plan.create(() => {}, signal, confirmation)
  assert.deepEqual(writes.map(batch => batch.length), [500, 500, 1, 200, 200, 3])
  assert.deepEqual(writes[2], ['people/extra'])
  assert.deepEqual(removed.at(-1), { confirmed: 1001, attempted: 1001 })
  assert.equal(writes[3][0].contactPerson.phoneNumbers[0].value, rows[0].phone)
  await assert.rejects(plan.create(() => {}, signal, confirmation), /kiểm tra lại/)
  assert.equal(writes.length, 6)
})

test('empty source or changed Google contact blocks deletion', async t => {
  const writes = mockReplace(t, { changed: true })
  await assert.rejects(previewGoogleSync(oauth, 'client', [], true), /Không có/)
  const plan = await previewGoogleSync(oauth, 'client', prepareContacts(rows).contacts, true)
  await assert.rejects(plan.create(() => {}, new AbortController().signal, {
    email: plan.email, onDelete() {},
  }), /đã thay đổi/)
  assert.deepEqual(writes, [])
})

test('an unconfirmed deletion stops before import and is not retried', async t => {
  const writes = mockReplace(t, { failAt: 2 })
  const plan = await previewGoogleSync(oauth, 'client', prepareContacts(rows).contacts, true)
  const removed = []
  await assert.rejects(plan.create(() => assert.fail(), new AbortController().signal, {
    email: plan.email, onDelete: p => removed.push(p),
  }), /giới hạn/)
  assert.deepEqual(removed.at(-1), { confirmed: 500, attempted: 1000 })
  assert.equal(writes.length, 2)
})

test('stop during deletion prevents every subsequent delete and create', async t => {
  const stop = new AbortController()
  const writes = mockReplace(t, { stop })
  const plan = await previewGoogleSync(oauth, 'client', prepareContacts(rows).contacts, true)
  await plan.create(() => assert.fail(), stop.signal, { email: plan.email, onDelete() {} })
  assert.equal(writes.length, 1)
})
