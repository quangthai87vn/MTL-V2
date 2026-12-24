const fs = require('fs'),
  path = require('path')
const base = 'http://127.0.0.1:55833',
  root = path.resolve('src/MTL.Web/dist')
const file = (f) => path.join(process.env.QUOTE_TEST_OUTPUT, f)
const read = (f) => fs.readFileSync(file(f), 'utf8').trim()
const assert = require('node:assert/strict')
const device = process.env.Q_ENGINE || 'chromium'
const widths = (process.env.Q_WIDTHS || '390,1440,360,430').split(',').map(Number)
async function exercise(engine) {
  const browser = await require('playwright')[engine].launch(
    engine === 'chromium'
      ? {
          executablePath: process.env.CHROMIUM || undefined,
          args: ['--disable-gpu', '--renderer-process-limit=2'],
        }
      : { executablePath: process.env.WEBKIT || undefined },
  )
  const context = await browser.newContext({ serviceWorkers: 'block', locale: 'vi-VN' })
  try {
    const api = context.request
    const csrf = await (await api.get(base + '/api/auth/csrf')).json()
    const login = await api.post(base + '/api/auth/login', {
      data: { email: 'quote@example.test', password: 'Qa!1' + read('pw'), rememberMe: false },
      headers: { 'X-CSRF-TOKEN': csrf.token },
    })
    if (!login.ok()) throw Error('login ' + login.status())
    await context.route('**/*', (route) => {
      const u = new URL(route.request().url())
      if (u.origin !== base) return route.abort()
      if (u.protocol === 'blob:') return route.continue()
      if (/^\/(api|hubs)\//.test(u.pathname)) return route.continue()
      if (u.pathname === '/qa-laptop.svg')
        return route.fulfill({
          contentType: 'image/svg+xml',
          body: '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 100 80"><defs><linearGradient id="g" x2="1" y2="1"><stop stop-color="#b7ecff"/><stop offset="1" stop-color="#153f89"/></linearGradient></defs><rect x="10" y="9" height="53" width="80" rx="3" fill="#13233b"/><rect x="13" y="12" width="74" height="46" fill="url(#g)"/><path fill="#155489" d="M13 52Q45 51 68 24L87 44V58H13Z"/><path fill="#98aaba" d="M10 62H90L99 68H1Z"/><path stroke="#283b51" stroke-width="3" d="M2 69H98"/></svg>',
        })
      if (u.pathname === '/missing.png') return route.fulfill({ status: 404, body: '' })
      let target = path.join(root, u.pathname)
      if (!fs.existsSync(target) || fs.statSync(target).isDirectory())
        target = path.join(root, u.pathname.startsWith('/mobile') ? 'mobile/index.html' : 'index.html')
      return route.fulfill({ path: target })
    })

    const p = await context.newPage()
    const errors = []
    p.on('pageerror', (e) => {
      errors.push(e.message)
      console.log('page error', e.message)
    })
    p.setDefaultTimeout(7000)
    p.on('dialog', (d) => d.accept())
    p.on('response', (r) => {
      if (r.status() >= 400) console.log('response', r.status(), new URL(r.url()).pathname)
    })
    const out = path.resolve('artifacts/customer-profile')
    fs.mkdirSync(out, { recursive: true })
    const shot = async (name, mask = []) => {
      await p.waitForTimeout(200)
      await p.screenshot({ path: path.join(out, name + '.png'), mask, maskColor: '#adb8c5' })
      const bad = await p
        .locator('.kh-card:visible,.kh-panel:visible,.kh-diff:visible,.kh-grid:visible')
        .evaluateAll((items) =>
          items.filter((el) => el.scrollWidth > el.clientWidth + 2).map((el) => el.className),
        )
      assert.deepEqual(bad, [])
    }
    const click = (name) => p.getByRole('button', { name, exact: true }).first().click()
    const token = (await (await api.get(base + '/api/auth/csrf')).json()).token
    const headers = { 'X-CSRF-TOKEN': token }
    const get = async (url) => {
      const r = await api.get(base + '/api/' + url)
      assert.ok(r.ok(), url + ' ' + r.status())
      return r.json()
    }
    const create = async (data) => {
      const r = await api.post(base + '/api/customers', { headers, data })
      assert.ok(r.ok(), 'create ' + r.status())
      return r.json()
    }
    for (const width of widths) {
      const desktop = width === 1440
      const prefix = base + (desktop ? '' : '/mobile/#')
      await p.setViewportSize({ width, height: desktop ? 960 : 830 })
      const phone = '09' + String(Math.floor(Math.random() * 90000000) + 10000000)
      const profile = await create({
        phone,
        fullName: 'Khách mẫu',
        notes: 'CRM',
        taxCode: 'TEST',
        email: 'qa@example.test',
      })
      const id = '00' + phone
      const readProfile = () => get('customers/' + profile.id + '/profile')
      const fullName = 'Nguyễn An',
        address = 'Mỹ Tho'
      await p.goto(prefix + '/trade-ins')
      if (desktop) {
        await click('Tạo phiếu thu')
        await p.locator('.tradein-phone-control input').fill(phone)
        await click('Tra cứu')
        await p.locator('.tradein-customer-found').waitFor()
        await p
          .locator('.tradein-customer-grid label')
          .filter({ hasText: 'Tên khách hàng' })
          .locator('input')
          .fill(fullName)
        await p
          .locator('.tradein-customer-grid label')
          .filter({ hasText: 'Địa chỉ' })
          .locator('input')
          .fill(address)
        await p.locator('.tradein-customer-grid input[inputmode=numeric]').fill(id)
        await p.locator('.tradein-line-grid .name input').fill('Laptop QA')
      } else {
        await click('Tạo nhanh')
        await click('Tạo phiếu thu hàng')
        await p.getByPlaceholder('Nhập số điện thoại', { exact: true }).fill(phone)
        await click('Chọn người bán')
        await click('Nhập tay')
        const fields = p.locator('.ti-field')
        await fields.nth(0).locator('input').fill(fullName)
        await fields.nth(1).locator('input').fill(id)
        await fields.nth(2).locator('textarea').fill(address)
        await click('Xác nhận thông tin')
        await p.getByPlaceholder('Ví dụ Dell Latitude 5420').fill('Laptop QA')
        await click('Tiếp tục')
        await click('Xem phiếu')
      }
      await click('Chọn tất cả')
      const panel = p.locator('.kh-diff:visible').last()
      assert.equal(await panel.locator('input:checked').count(), 3)
      await panel.scrollIntoViewIfNeeded()
      assert.equal(
        await panel
          .locator('.kh-grid')
          .first()
          .evaluate((el) => getComputedStyle(el).display),
        'grid',
      )
      await shot('thu-hang-' + width, [
        p.locator('.tradein-customer-grid input[inputmode=numeric]'),
        p.locator('.kh-grid').filter({ hasText: 'CCCD' }).locator('b'),
      ])
      let committedId, firstKey
      if (width === 390) {
        // Commit on the real QA server, then drop only the response to the PWA.
        await p.route(base + '/api/trade-ins', async (route) => {
          if (route.request().method() !== 'POST') return route.continue()
          firstKey = route.request().headers()['idempotency-key']
          const first = await route.fetch()
          committedId = (await first.json()).id
          await route.abort('connectionreset')
        })
        await click('Lưu phiếu & hồ sơ')
        await p.getByRole('button', { name: 'Thử lại yêu cầu' }).waitFor()
        await p.unroute(base + '/api/trade-ins')
        assert.ok(firstKey && committedId)
        assert.equal(await panel.locator('input:checked').count(), 3)
      }
      const saved = p.waitForResponse(
        (r) => r.request().method() === 'POST' && r.url() === base + '/api/trade-ins',
      )
      await click(committedId ? 'Thử lại yêu cầu' : 'Lưu phiếu & hồ sơ')
      const response = await saved
      if (!response.ok()) throw Error('trade ' + response.status() + ' ' + (await response.json()).message)
      assert.deepEqual(response.request().postDataJSON().customerUpdate.fields.sort(), [
        'address',
        'citizenId',
        'fullName',
      ])
      const doc = await response.json()
      if (committedId) {
        assert.equal(doc.id, committedId)
        assert.equal(response.request().headers()['idempotency-key'], firstKey)
        console.log(width, 'lost response replay OK')
      }
      assert.equal(doc.customer.id, profile.id)
      const persisted = await get('trade-ins/' + doc.id)
      assert.equal(persisted.customer.id, profile.id)
      assert.equal(persisted.customer.fullName, fullName)
      assert.equal(persisted.customer.address, address)
      assert.ok((await get('trade-ins/' + doc.id + '/identity')).citizenId === id)
      const result = await readProfile()
      assert.ok(result.citizenId === id && result.fullName === fullName && result.address === address)
      assert.ok(!(await get('customers/' + profile.id)).citizenId)
      console.log(width, 'trade OK')
      await p.goto(prefix + '/sales/quotes?new=1')
      await p.getByPlaceholder('Nhập ít nhất 3 số để tìm khách').fill(phone)
      await p.locator('.qw-root .ri-result').filter({ hasText: fullName }).first().click()
      await click('Sửa hồ sơ')
      const form = p.locator('dialog.kh-panel')
      await form.locator('input[name=address]').fill('Địa chỉ mới')
      await shot('ho-so-' + width, [form.locator('input[name=citizenId]')])
      if (!desktop) {
        await p.setViewportSize({ width, height: 430 })
        await form.locator('input[name=notes]').focus()
        await shot('ban-phim-' + width, [form.locator('input[name=citizenId]')])
        await p.setViewportSize({ width, height: 830 })
      }
      await click('Lưu hồ sơ')
      await form.waitFor({ state: 'hidden' })
      await p.locator('.kh-card').filter({ hasText: 'Địa chỉ mới' }).first().waitFor()
      assert.equal((await readProfile()).notes, 'CRM')
      await shot('bao-gia-' + width)
      assert.equal(await p.locator('.qw-root [role=alertdialog]').count(), 0)
      await click('Sửa hồ sơ')
      await form.locator('input[name=fullName]').fill('Không lưu')
      await p.goBack()
      await form.waitFor({ state: 'hidden' })
      assert.equal((await readProfile()).fullName, fullName)
      assert.equal(await p.locator('.qw-root [role=alertdialog]').count(), 0)
      await p.reload()
      const walk = p.locator('.qw-tick input').first()
      await walk.check()
      await walk.uncheck()
      await click('Hủy chọn · Trở lại khách lẻ')
      assert.equal(await walk.isChecked(), true)
      assert.equal(await p.locator('.kh-card:visible').count(), 0)
      if (desktop) {
        const body = {
          fields: ['phone'],
          expectedVersion: (await readProfile()).version,
          phone: '08' + phone.slice(2),
          fullName,
        }
        const write = () => api.put(base + '/api/customers/' + profile.id, { headers, data: body })
        assert.equal((await write()).status(), 200)
        assert.equal((await write()).status(), 409)
        for (const who of ['quote', 'other', 'noaccess']) {
          const session = await require('playwright').request.newContext()
          try {
            const loginToken = (await (await session.get(base + '/api/auth/csrf')).json()).token
            const login = await session.post(base + '/api/auth/login', {
              headers: { 'X-CSRF-TOKEN': loginToken },
              data: { email: who + '@example.test', password: 'Qa!1' + read('pw'), rememberMe: false },
            })
            assert.ok(login.ok(), who + ' login')
            const check = await session.get(base + '/api/customers/' + profile.id + '/profile')
            if (who === 'quote') {
              assert.equal((await check.json()).phone, body.phone)
              const csrf = (await (await session.get(base + '/api/auth/csrf')).json()).token
              const search = await session.post(base + '/api/customers/search', {
                data: { search: '+84 ' + body.phone.slice(1) },
                headers: { 'X-CSRF-TOKEN': csrf },
              })
              const hits = await search.json()
              assert.equal(hits.items[0].id, profile.id)
              assert.ok(!hits.items[0].citizenId)
            } else
              assert.ok(
                [403, 404].includes(check.status()),
                who + ' unexpected profile status ' + check.status(),
              )
          } finally {
            await session.dispose()
          }
        }
      }
      console.log(width, 'profile OK')
      if (width === 390) {
        for (const [action, title] of [
          ['Lập hóa đơn bán hàng', 'ban-hang'],
          ['Tiếp nhận sửa chữa', 'sua-chua'],
        ]) {
          await p.goto('about:blank')
          await p.goto(prefix + '/customers')
          await click('Tạo nhanh')
          await click(action)
          await p.getByPlaceholder('Gõ từ 3 số để tìm khách').fill('+84 ' + phone.slice(1))
          await p.locator('.ri-lookup .ri-result').filter({ hasText: fullName }).first().click()
          if (title === 'ban-hang') {
            await click('Dịch vụ nhập tay')
            await p.getByLabel('Tên dịch vụ').fill('Vệ sinh laptop')
            await p.getByLabel('Đơn giá', { exact: true }).fill('100000')
            await click('Xong')
          }
          if (title === 'sua-chua') {
            await p.locator('#ri-model').fill('Latitude QA')
            await click('Thêm máy')
            await p.locator('#ri-model').fill('Thinkpad QA')
          }
          await click('Sửa hồ sơ')
          await form.locator('input[name=address]').fill(title)
          await click('Lưu hồ sơ')
          await form.waitFor({ state: 'hidden' })
          assert.equal((await readProfile()).address, title)
          if (title === 'sua-chua') {
            assert.equal(await p.locator('#ri-model').inputValue(), 'Thinkpad QA')
            assert.ok((await p.locator('.ri-content').innerText()).includes('Latitude QA'))
          }
          if (title === 'ban-hang')
            assert.ok((await p.locator('.sw-item').innerText()).includes('Vệ sinh laptop'))
          await shot(title + '-' + width)
          console.log(width, title, 'OK')
        }
      }
    }
    assert.deepEqual(errors, [])
  } finally {
    await browser.close()
  }
}
exercise(device).catch((e) => {
  console.error(e.message.slice(0, 1000))
  process.exitCode = 1
})
