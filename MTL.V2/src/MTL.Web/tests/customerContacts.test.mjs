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
