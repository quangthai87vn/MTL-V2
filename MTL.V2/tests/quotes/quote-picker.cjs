// Run via node tests/quotes/three-forms.cjs --quote on the disposable cluster.
const assert = require('node:assert/strict')
module.exports = async function quotePicker({
  ctx,
  p,
  sql,
  get,
  click,
  shot,
  resize,
  base,
  search,
  results,
  next,
}) {
  const counts = () =>
    [
      'Customers',
      'SalesInvoices',
      'Payments',
      'FinancialLedgerEntries',
      'StockMovements',
      'SalesInventoryReservations',
      'RevenueEvents',
    ].map((table) => Number(sql('SELECT count(*) FROM "' + table + '"')))
  const before = counts()
  const idOf = (code) => sql('SELECT "Id" FROM "Customers" WHERE "Code"=\'' + code + "'")
  const path = base + '/sales/quotes'
  const card = p.locator('.kh-card:visible')
  const walk = p.locator('.qw-tick input')
  const choose = async (term, code) => {
    await search.fill(term)
    await results.filter({ hasText: code }).click()
    await card.filter({ hasText: code }).waitFor()
  }
  const rotate = async (name) => {
    for (const width of [360, 390, 860, 1366]) {
      await resize(width)
      await shot(name, width)
    }
    await resize(390)
  }
  await p.goto(path + '?new=1&customer=' + idOf('QA-A'))
  await card.filter({ hasText: 'QA-A' }).waitFor()
  await click('Đổi khách')
  await p.route('**/api/customers/search?*', (r) => r.abort(), { times: 1 })
  await search.fill('minh anh')
  await click('Thử lại')
  await results.filter({ hasText: 'QA-B' }).waitFor()
  assert.equal(await results.filter({ hasText: /QA-[AB]/ }).count(), 2)
  await rotate('quote-lookup')
  assert.equal(await search.inputValue(), 'minh anh')
  let release
  const hold = new Promise((resolve) => {
    release = resolve
  })
  await p.route(
    '**/api/customers/lookup',
    async (r) => {
      const response = await r.fetch()
      await hold
      await r.fulfill({ response })
    },
    { times: 1 },
  )
  await results.filter({ hasText: 'QA-B' }).click()
  await p.getByText('Đang kiểm tra hồ sơ…').waitFor()
  await walk.check()
  release()
  await walk.uncheck()
  assert.equal(await search.inputValue(), '')
  await choose('Minh Anh', 'QA-A')
  const until = p.getByLabel('Hiệu lực đến hết')
  const valid = await until.inputValue()
  await until.fill('2000-01-01')
  await next()
  await p.getByText('Chọn ngày hết hiệu lực từ ngày lập trở đi.').waitFor()
  await until.fill(valid)
  await p.locator('.qw-identity summary').click()
  await p.getByLabel('Tên khách hàng / Công ty').fill('Công ty QA')
  await p.getByLabel('Người liên hệ').fill('Người liên hệ QA')
  assert.match(await card.innerText(), /Minh Anh/)
  await next()
  await click('Thêm dịch vụ')
  await p.getByLabel('Tên dịch vụ').fill('Cài đặt và bảo trì máy tính')
  await p.getByLabel('Đơn giá').fill('850000')
  await p.getByLabel('Bảo hành', { exact: true }).selectOption('6 tháng')
  await p.getByLabel('Ghi chú in').fill('Bảo trì tại cửa hàng')
  await p.getByLabel('Giảm giá đơn hàng').fill('50000')
  await p.locator('.qw-total b').filter({ hasText: '800.000' }).waitFor()
  await click('Quay lại')
  await walk.check()
  await walk.uncheck()
  assert.equal(await search.inputValue(), '')
  await choose('0900000103', 'QA-B')
  assert.equal(await p.getByLabel('Người liên hệ').inputValue(), '')
  await next()
  await rotate('quote-cart')
  await next()
  await p.getByLabel('Điều kiện giao hàng').fill('Giao tại cửa hàng')
  await click('Xem trước A4')
  await p.waitForSelector('.q-paper canvas')
  const id = new URL(p.url()).searchParams.get('id')
  assert(id)
  const read = () => get('quotes/' + id)
  const saved = await read()
  assert.equal(saved.data.form.customerId, idOf('QA-B'))
  assert.equal(saved.data.total, 800000)
  assert(!JSON.stringify(saved.data.form).includes('Công ty QA'))
  await p.reload()
  await click('Sửa nháp')
  await click('Đổi khách')
  await choose('do hai dang', 'QA-C')
  await click('Đổi khách')
  await choose('minh anh', 'QA-A')
  await next()
  await next()
  await click('Xem trước A4')
  await p.waitForSelector('.q-paper canvas')
  const revised = await read()
  assert.equal(revised.data.form.customerId, idOf('QA-A'))
  assert.equal(revised.data.total, 800000)
  console.log('PASS prefill, retry, late lookup, two namesakes, guest reset, rotation, save, reload, edit')
  const open = async (page) => {
    const button = (name) => page.getByRole('button', { name, exact: true })
    await button('Chốt & lập hóa đơn').click()
    await button('Mở hóa đơn nháp').click()
    await page.locator('.q-sale-draft .q-tick input').check()
    assert.match(await page.locator('.q-sale-draft').innerText(), /800\.000/)
    return button('Xác nhận lập hóa đơn')
  }
  await open(p)
  await rotate('quote-convert')
  // Use a deterministic answer to the discard prompt, even in a background WebKit view.
  await p.evaluate(() => { window.confirm = (message) => message.startsWith('Bỏ hóa đơn nháp?') })
  await p.locator('.q-sale-draft').getByRole('button', { name: 'Đóng', exact: true }).click()
  assert.equal((await read()).status, 'Draft')
  assert.deepEqual(counts(), before)
  console.log('PASS discard without a write')
  const other = await ctx.newPage()
  other.setDefaultTimeout(15000)
  await other.goto(path + '?id=' + id)
  const buttons = [await open(other)]
  await p.bringToFront()
  buttons.push(await open(p))
  console.log('Both tabs ready')
  await Promise.all(
    buttons.map((b) =>
      b.evaluate((el) => {
        el.click()
        el.click()
      }),
    ),
  )
  console.log('Submitted both tabs')
  for (const page of [p, other]) {
    await page.bringToFront()
    await page
      .locator('dialog.bill-preview')
      .getByText(/Từ báo giá BG/)
      .waitFor()
    console.log('Verified invoice preview')
  }
  await p.bringToFront()
  const invoice = (await read()).invoiceId
  assert(invoice && p.url().includes(invoice) && other.url().includes(invoice))
  const data = await get('sales/' + invoice)
  assert.equal(data.sourceQuoteId, id)
  assert.equal(data.customerId, idOf('QA-A'))
  assert.deepEqual(
    [data.totalAmount, data.paidAmount, data.lines[0].unitPrice, data.lines[0].warrantyPeriod],
    [800000, 0, 850000, '6 tháng'],
  )
  assert.match(data.printNotes, /Giao tại cửa hàng/)
  assert.equal(data.payments.length, 0)
  const after = counts()
  assert.equal(after[1], before[1] + 1)
  assert.deepEqual(after.slice(2, 5), before.slice(2, 5))
  assert.equal(after[6], before[6])
  console.log('Verified invoice data and ledgers')
  await p.getByRole('link', { name: 'Mở báo giá gốc' }).click()
  await p.waitForSelector('.q-paper canvas')
  assert(p.url().includes(id))
  console.log('Verified reverse link')
  console.log(
    'PASS cancel, two concurrent tabs with double clicks, bidirectional links, 850k - 50k = 800k, no automatic payment',
  )
}
