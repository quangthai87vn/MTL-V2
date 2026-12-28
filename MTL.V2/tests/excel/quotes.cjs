// Run after starting the disposable quote fixtures in tests/quotes.
const fs = require('node:fs'),
  path = require('node:path'),
  assert = require('node:assert/strict')
const { request } = require('playwright')
const dir = process.env.QUOTE_TEST_OUTPUT
assert.ok(fs.existsSync(path.join(dir, 'cluster', 'PG_VERSION')))
const password = 'Qa!1' + fs.readFileSync(path.join(dir, 'pw'), 'utf8').trim()

async function session(email) {
  const api = await request.newContext({ baseURL: 'http://127.0.0.1:55833/api/' })
  const post = async (url, data) =>
    api.post(url, { data, headers: { 'X-CSRF-TOKEN': (await (await api.get('auth/csrf')).json()).token } })
  assert.ok((await post('auth/login', { email, password })).ok())
  return { api, post }
}

;(async () => {
  const { api, post } = await session('quote@example.test')
  const get = async (url) => {
    const r = await api.get(url)
    assert.equal(r.status(), 200)
    return r.json()
  }
  const list = (filters) => get('quotes?' + new URLSearchParams(filters))
  const { today, until } = await get('quotes/options')
  const term = 'QAX' + Date.now()
  const company = 'Công ty Điện máy ' + term
  const line = {
    service: true,
    name: 'Lắp đặt thiết bị',
    sku: term,
    configuration: 'RAM 8GB',
    unit: 'Bộ',
    warranty: '6 tháng',
    quantity: 2,
    price: 400000,
    discount: 50000,
  }
  for (let i = 0; i < 27; i++) {
    let r = await post('quotes', {
      customer: company,
      phone: '0900123456',
      contact: 'Nguyễn Hoàng',
      until,
      discount: 10000,
      lines: [line, { ...line, sku: '=SUM(A1)', quantity: 1, price: 100000, discount: 0 }],
    })
    assert.ok(r.ok())
    if (i === 0) {
      const q = await r.json()
      r = await post('quotes/' + q.id + '/status/Cancelled', {
        token: q.token,
        revisionId: q.revisionId,
        reason: 'Kiểm thử',
      })
      assert.ok(r.ok())
    }
  }
  const filters = {
    search: 'dien may ' + term.toLowerCase(),
    from: today,
    to: today,
    until,
    converted: 'false',
    min: '840000',
    max: '840000',
    sort: 'number',
    asc: 'true',
  }
  const first = await list(filters)
  assert.equal(first.total, 27)
  assert.equal(first.valid, 26 * 840000)
  assert.equal(first.items.length, 25)
  const last = await list({ ...filters, page: 2 })
  assert.equal(last.items.length, 2)
  assert.equal(last.valid, first.valid)
  assert.ok(!first.items.some((r) => r.id === last.items[0].id))
  const selected = [first.items[1].id, last.items[0].id]
  for (const size of [50, 100]) assert.equal((await list({ ...filters, pageSize: size })).items.length, 27)
  assert.equal((await list({ ...filters, status: 'Draft', owner: first.items[0].owner })).total, 26)
  assert.equal((await list({ ...filters, status: 'Cancelled' })).valid, 0)
  assert.equal((await list({ ...filters, converted: 'true' })).total, 0)
  assert.equal((await list({ ...filters, search: company })).total, 27)
  for (const key of [term, '0900 123 456', 'lap dat thiet bi', first.items[1].number])
    assert.ok((await list({ ...filters, search: key })).total >= 1)
  console.log('PASS Vietnamese search, filters, 25/50/100, cross-page sums and exclusions')
  const body = { kind: 'quotes', scope: 'filtered', filters, details: true }
  async function workbook(data, count, file) {
    const pre = await post('exports/preview', data)
    assert.equal((await pre.json()).count, count)
    const r = await post('exports', data)
    assert.equal(r.status(), 202)
    const job = await r.json()
    for (let n = 0; n < 120; n++) {
      const info = await get('exports/' + job.id)
      if (info.state === 'ready') break
      assert.ok(['queued', 'running'].includes(info.state))
      await new Promise((done) => setTimeout(done, 250))
    }
    const result = await api.get('exports/' + job.id + '?download=true')
    assert.ok(result.ok())
    fs.writeFileSync(path.join(dir, file + '.xlsx'), await result.body())
    return job.id
  }
  const extra = await (await post('quotes', {
    customer: company, phone: '0900123456', until, discount: 0, lines: [{...line, discount: 0, price: 420000}],
  })).json()
  const deleted = await post('quotes/' + extra.id + '/status/Deleted', extra)
  assert.ok(deleted.ok())
  assert.equal((await list(filters)).total, 27)
  assert.equal((await list({ ...filters, status: 'Deleted' })).total, 1)
  const id = await workbook(body, 27, 'quotes-filtered')
  await workbook({ ...body, scope: 'selected', ids: selected, details: false }, 2, 'quotes-selected')
  await workbook({ ...body, scope: 'all', confirm: true }, (await list({})).total, 'quotes-all')
  const other = await session('other@example.test')
  assert.equal((await other.api.get('exports/' + id + '?download=true')).status(), 404)
  assert.equal(
    (await other.post('exports/preview', { ...body, scope: 'selected', ids: selected })).status(),
    403,
  )
  const blocked = await session('noaccess@example.test')
  assert.equal((await blocked.post('exports/preview', body)).status(), 403)
  assert.equal((await blocked.api.get('quotes')).status(), 403)
  await Promise.all([api.dispose(), other.api.dispose(), blocked.api.dispose()])
  console.log('PASS filtered, selected, all and export authorization')
})().catch((e) => {
  console.error(e)
  process.exitCode = 1
})
