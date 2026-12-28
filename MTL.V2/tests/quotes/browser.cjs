const fs = require('fs'),
  path = require('path')
const base = 'http://127.0.0.1:55833',
  root = path.resolve('src/MTL.Web/dist')
const file = (f) => path.join(process.env.QUOTE_TEST_OUTPUT, f)
const read = (f) => fs.readFileSync(file(f), 'utf8').trim()
const assert = require('node:assert/strict')
const device = process.env.Q_ENGINE || 'chromium'
const widths = (process.env.Q_WIDTHS || '390,1366,860,360,430').split(',').map(Number)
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
    const payloads = []
    p.on('request', (r) => {
      if (r.method() === 'POST' && r.url() === base + '/api/quotes') payloads.push(r.postDataJSON())
    })
    p.setDefaultTimeout(12000)
    p.on('dialog', (d) => d.accept())
    const button = (n) => p.getByRole('button', { name: n, exact: true }).first()
    const click = (n) => button(n).click()
    const ui = p.locator('.qw-root')
    const shot = async (n) => {
      await p.waitForTimeout(220)
      const bad = await p.evaluate(() =>
        Array.from(
          document.querySelectorAll(
            '.qw-root,.qw-root .ri-scroll,.qw-root article,.qw-root .ri-card,.qw-root .ri-foot',
          ),
        )
          .filter((el) => el.scrollWidth > el.clientWidth + 2 && !el.closest('[inert]'))
          .map((e) => e.className),
      )
      if (bad.length) throw Error('overflow ' + bad.join(','))
      await p.screenshot({ path: file(engine + '-' + n + '.png') })
    }
    try {
      for (const width of widths) {
        const mobile = width < 768
        const prefix = base + (mobile ? '/mobile/#' : '')
        const height = width === 360 ? 780 : width === 390 ? 844 : 932
        await p.setViewportSize({ width, height })
        if (process.argv.includes('--trash')) {
          const csrf = await (await api.get(base + '/api/auth/csrf')).json()
          const options = await (await api.get(base + '/api/quotes/options')).json()
          const response = await api.post(base + '/api/quotes', {
            headers: { 'X-CSRF-TOKEN': csrf.token },
            data: {
              customer: 'Khách thử ' + width, phone: '', until: options.until, discount: 0,
              lines: [{ service: true, name: 'Vệ sinh laptop', sku: 'DV', unit: 'Lần',
                warranty: 'Không BH', quantity: 1, price: 150000, discount: 0 }],
            },
          })
          assert.ok(response.ok(), 'Could not create test quote')
          const q = await response.json()
          const get = async () => api.get(base + '/api/quotes/' + q.id)
          const number = (await (await get()).json()).number
          await p.goto(prefix + '/sales/quotes')
          const more = button('Thao tác khác ' + number)
          await more.click()
          await click('Xóa báo giá ' + number)
          const confirm = p.getByRole('dialog', { name: 'Xóa báo giá' })
          await confirm.waitFor()
          assert((await confirm.innerText()).includes(number))
          assert(await confirm.evaluate(el => el.scrollWidth <= el.clientWidth + 1))
          await shot(width + '-delete')
          await click('Quay lại')
          assert.equal((await get()).status(), 200)
          if (mobile) {
            await more.click()
            await click('Xóa báo giá ' + number)
          } else {
            await p.goto(prefix + '/sales/quotes?id=' + q.id)
            await p.locator('summary').filter({ hasText: /^Thêm$/ }).click()
            await click('Xóa báo giá')
          }
          await confirm.getByRole('button', { name: 'Xóa báo giá' }).click()
          await p.getByText('Đã chuyển ' + number + ' vào thùng rác.').waitFor()
          await more.waitFor({state:'detached'})
          assert.equal((await get()).status(), 404)
          const tabs = p.getByRole('group', { name: 'Trạng thái báo giá' })
          if (mobile) await click('Mở thùng rác')
          else await tabs.getByRole('button', { name: /Thùng rác/ }).click()
          await button('Khôi phục ' + number).waitFor()
          const activeTab = tabs.locator('[aria-pressed="true"]')
          assert((await activeTab.innerText()).includes('Thùng rác'))
          if (mobile) {
            const box = await activeTab.boundingBox()
            assert(box.x >= 0 && box.x + box.width <= width + 1)
            assert(await button('Khôi phục ' + number).evaluate(el => {
              const icon = el.querySelector('svg').getBoundingClientRect()
              const label = document.createRange()
              label.selectNodeContents(el.lastChild)
              const bounds = label.getBoundingClientRect()
              return icon.right <= bounds.left && icon.bottom >= bounds.top && icon.top <= bounds.bottom
            }), 'Restore icon and text must share one line')
          }
          await shot(width + '-trash')
          await click('Khôi phục ' + number)
          await click('Khôi phục')
          await p.getByText('Đã khôi phục báo giá ' + number + '.').waitFor()
          await tabs.getByRole('button', { name: /Tất cả/ }).click()
          await more.waitFor()
          assert.equal((await (await get()).json()).status, 'Draft')
          console.log('PASS delete, cancel, restore', width)
          continue
        }
        const walk = ui.getByRole('checkbox', { name: /KHÁCH LẺ/ })
        await p.goto(prefix + '/sales')
        if (mobile) {
          await click('Tạo nhanh')
          await click('Lập báo giá')
        } else {
          await click('Báo giá')
          await p.getByRole('link', { name: 'Tạo báo giá' }).click()
        }
        assert.equal(await walk.isChecked(), false)
        const phone = ui.locator('.ri-lookup input[type=search]')
        await phone.fill('0900000101')
        await ui.locator('.ri-result').filter({ hasText: 'TEST-BG' }).first().click()
        await ui.locator('.kh-card').waitFor()
        await walk.check()
        await shot(width + '-step1')
        if (mobile) await click('Tiếp tục')
        await click('Chọn sản phẩm')
        await ui.getByLabel('Tìm sản phẩm').fill('del')
        await button('Thêm TEST-Q-01').waitFor()
        await ui.locator('.ri-hit').filter({ hasText: 'TEST-Q-01' }).locator('img').waitFor()
        await ui.locator('.ri-hit').filter({ hasText: 'TEST-Q-02' }).locator('.ri-thumb svg').waitFor()
        await click('Thêm TEST-Q-01')
        await click('Thêm TEST-Q-02')
        await shot(width + '-picker')
        await click('Xong')
        assert.equal(await ui.getByLabel('Bảo hành', { exact: true }).first().inputValue(), '3 tháng')
        await ui.getByLabel('Bảo hành', { exact: true }).last().selectOption('6 tháng')
        await shot(width + '-step2')
        await click('Chọn sản phẩm')
        await p.goBack()
        await ui.locator('.ri-picker').waitFor({ state: 'hidden' })
        assert.equal(await ui.locator('article').count(), 2)
        if (mobile) await p.goBack()
        await walk.waitFor()
        await walk.uncheck()
        assert.equal(await phone.inputValue(), '')
        await walk.check()
        if (mobile) await click('Tiếp tục')
        if (mobile) await click('Tiếp tục')
        await ui.getByLabel('Điều kiện giao hàng').fill('Cần xác nhận tình trạng hàng khi đặt mua.')
        await ui.locator('h1').click()
        await ui
          .locator('.ri-scroll')
          .first()
          .evaluate((el) => (el.scrollTop = 0))
        if (mobile) await ui.getByText('Khách lẻ', { exact: true }).waitFor()
        else assert(await walk.isChecked())
        await shot(width + '-step3')
        await ui.getByLabel('Hiệu lực đến hết').scrollIntoViewIfNeeded()
        await shot(width + '-dates')
        await click('Xem trước A4')
        await p.waitForSelector('.q-paper canvas')
        await p.getByText('A4 · 1 trang').first().waitFor()
        const body = payloads.at(-1)
        assert(
          body.isWalkIn && !body.customerId && !body.phone && !body.contact && !body.address && !body.taxCode,
        )
        assert(!JSON.stringify(body).match(/An Bình|0900000101|costPrice|primaryImageUrl/))
        assert.equal(body.lines[1].warranty, '6 tháng')
        await shot(width + '-preview')
        await click('Sửa nháp')
        await ui.getByLabel('Điều kiện giao hàng').fill('Giao trong giờ làm việc.')
        await click('Xem trước A4')
        await p.waitForSelector('.q-paper canvas')
        await click('Chốt & lập hóa đơn')
        await click('Mở hóa đơn nháp')
        assert(await button('Xác nhận lập hóa đơn').isDisabled())
        await p.locator('.q-sale-draft .ri-lookup input').fill('0900000101')
        await p.locator('.q-sale-draft .ri-result').filter({ hasText: 'TEST-BG' }).click()
        await p.locator('.q-sale-draft .kh-card').waitFor()
        await p.locator('.q-sale-draft .q-tick input').check()
        await click('Xác nhận lập hóa đơn')
        const bill = p.locator('dialog.bill-preview')
        await bill.getByText('Từ báo giá BG', { exact: false }).waitFor()
        const text = (await bill.innerText()).replaceAll(/\s/g, '')
        assert(text.includes('13.980.000') && text.includes('6tháng') && text.includes('AnBình'))
        assert(p.url().includes('detail='))
        console.log('OK', engine, width, 'walk-in → verified customer')
        if (width === 390 || width >= 1366) {
          await p.goto(prefix + '/sales/quotes?new=1')
          await phone.fill('0900000101')
          await ui.locator('.ri-result').filter({ hasText: 'TEST-BG' }).first().click()
          await shot(width + '-known')
          if (mobile) await click('Tiếp tục')
          await click('Quét mã')
          // The scanner switches to manual input automatically when the camera is unavailable.
          await p.getByPlaceholder('Nhập SKU').or(button('Nhập SKU')).first().waitFor()
          await button('Nhập SKU')
            .click({ timeout: 1500 })
            .catch(async (error) => {
              if (!(await p.getByPlaceholder('Nhập SKU').isVisible())) throw error
            })
          await p.getByPlaceholder('Nhập SKU').fill('MOUSE')
          await click('Tìm mã')
          await ui.locator('article').first().waitFor()
          // Code 128-B for MOUSE, including the quiet zones and checksum.
          const label = await p.evaluate(() => {
            const c = document.createElement('canvas')
            c.width = 360
            c.height = 96
            const ctx = c.getContext('2d')
            ctx.fillStyle = '#fff'
            ctx.fillRect(0, 0, c.width, c.height)
            ctx.fillStyle = '#000'
            let x = 45
            Array.from('2112141131231331212131312131131321131124122331112', Number).forEach((units, i) => {
              if (i % 2 === 0) ctx.fillRect(x, 8, units * 3, 80)
              x += units * 3
            })
            return c.toDataURL().split(',')[1]
          })
          await click('Quét mã')
          await p
            .locator('dialog.sale-scanner input[type=file]')
            .setInputFiles({ name: 'MOUSE.png', mimeType: 'image/png', buffer: Buffer.from(label, 'base64') })
          await click('Thêm vào phiếu')
          await ui.getByLabel('Số lượng', { exact: true }).first().waitFor()
          assert.equal(await ui.locator('article').count(), 1)
          assert.equal(await ui.getByLabel('Số lượng', { exact: true }).first().inputValue(), '2')
          await click('Giảm số lượng')
          await click('Thêm dịch vụ')
          await ui.getByLabel('Tên dịch vụ').fill('Hỗ trợ cài đặt')
          await ui.getByLabel('Đơn giá').last().fill('50000')
          await ui.getByLabel('Giảm giá đơn hàng').fill('10000')
          if (mobile) {
            await p.setViewportSize({ width, height: 390 })
            await ui.getByLabel('Giảm giá đơn hàng').focus()
            await p.waitForTimeout(350)
            const field = await ui.getByLabel('Giảm giá đơn hàng').boundingBox(),
              dock = await ui.locator('footer').boundingBox()
            assert(field.y + field.height <= dock.y + 1)
            await p.setViewportSize({ width, height })
          }
          if (mobile) await click('Tiếp tục')
          await click('Xem trước A4')
          await p.waitForSelector('.q-paper canvas')
          assert.equal(payloads.at(-1).lines[1].warranty, 'Không BH')
          await click('Chốt & lập hóa đơn')
          await click('Mở hóa đơn nháp')
          await p.locator('.q-sale-draft .q-tick input').check()
          await click('Xác nhận lập hóa đơn')
          await bill.getByText('Từ báo giá BG', { exact: false }).waitFor()
          const preview = (await bill.innerText()).replaceAll(/\s/g, '')
          assert(preview.includes('190.000') && preview.includes('Hỗtrợcàiđặt') && preview.includes('3tháng'))
          console.log('OK', engine, width, 'scan/service + discount')
        }
        if (width >= 1366 || width === 390) {
          await p.goto(prefix + '/products')
          await p
            .getByPlaceholder(/Tên, SKU, mã Woo/i)
            .first()
            .fill('TEST-Q-')
          for (const name of ['Dell Inspiron 5559', 'Dell Vostro 3400']) {
            const box = p.locator('input[aria-label^="Chọn ' + name + '"]').first()
            await box.waitFor({ state: 'attached' })
            await box.evaluate((el) => el.click())
          }
          if (mobile) await click('Thao tác khác cho sản phẩm đã chọn')
          await click('Lập báo giá')
          await walk.check()
          if (mobile) await click('Tiếp tục')
          assert.equal(await ui.locator('article').count(), 2)
          await ui.getByRole('button', { name: 'Đóng', exact: true }).click()
          await click('Tiếp tục chỉnh sửa')
          await ui.getByLabel('Số lượng', { exact: true }).first().fill('0')
          await click(mobile ? 'Tiếp tục' : 'Lưu nháp')
          await ui.getByRole('alert').filter({ hasText: 'Dòng 1' }).waitFor()
          await ui.getByLabel('Số lượng', { exact: true }).first().fill('1')
          if (mobile) await click('Tiếp tục')
          const saved = p.waitForResponse(
            (r) => r.url() === base + '/api/quotes' && r.request().method() === 'POST',
          )
          await click('Lưu nháp')
          const id = (await (await saved).json()).id
          await p.locator('.quote-list-row').first().waitFor()
          await p.goto(prefix + '/sales/quotes?id=' + id)
          await p.waitForSelector('.q-paper canvas')
          const more = () =>
            p
              .locator('summary')
              .filter({ hasText: /^Thêm$/ })
              .first()
              .click()
          await click('Phát hành')
          await button('Đánh dấu đã gửi').waitFor()
          await more()
          await click('Tạo phiên bản mới')
          assert(await walk.isChecked())
          if (mobile) await click('Tiếp tục')
          if (mobile) await click('Tiếp tục')
          await click('Xem trước A4')
          await ui.getByRole('alert').waitFor()
          await ui.locator('[name=reason]').fill('Kiểm tra bảo hành')
          await click('Xem trước A4')
          await p.waitForSelector('.q-paper canvas')
          await button('Sửa nháp').waitFor()
          await more()
          await click('Nhân bản báo giá')
          assert(await walk.isChecked())
          if (mobile) await click('Tiếp tục')
          if (mobile) await click('Tiếp tục')
          await click('Xem trước A4')
          await p.getByText('Xem báo giá gốc', { exact: true }).waitFor()
          assert(!p.url().includes(id))
          await click('Sửa nháp')
          await ui.getByLabel('Điều kiện giao hàng').fill('Thử hủy')
          await ui.getByRole('button', { name: 'Đóng', exact: true }).click()
          await click('Bỏ thay đổi')
          await button('Sửa nháp').waitFor()
          console.log('OK', engine, width, 'multi select → draft → issue → revise → clone & discard')
          await p.goto(prefix + '/sales/quotes?new=1')
          await walk.check()
          if (mobile) await click('Tiếp tục')
          await click('Chọn sản phẩm')
          await ui.getByLabel('Tìm sản phẩm').fill('TEST-Q')
          const rows = JSON.parse(read('lines.json'))
          for (const row of rows) await click('Thêm ' + row.sku)
          await click('Xong')
          await ui.getByText('Cần xác nhận hàng', { exact: true }).first().waitFor()
          for (const [index, row] of rows.entries())
            await ui.getByLabel('Bảo hành', { exact: true }).nth(index).selectOption(row.warranty)
          await ui.getByLabel('Giảm giá đơn hàng').fill('500000')
          if (mobile) await click('Tiếp tục')
          await ui.getByLabel('Điều kiện giao hàng').fill('Cần xác nhận tình trạng hàng khi đặt mua.')
          await ui.getByText('107.000.000 đ', { exact: true }).first().waitFor()
          await click('Xem trước A4')
          await p.getByText('A4 · 1 trang').first().waitFor()
          await p.waitForSelector('.q-paper canvas')
          await p.waitForFunction(() => {
            const canvas = document.querySelector('.q-paper canvas')
            return canvas?.getContext('2d').getImageData(100, 100, 1, 1).data[3] === 255
          })
          await shot(width + '-ten')
          console.log('OK', engine, width, '10 lines 107.000.000 đ / 1 page')
        }
      }
      assert.deepEqual(errors, [])
    } catch (e) {
      console.log(e, (await p.locator('body').innerText({timeout:1500}).catch(()=>'' )).slice(-450))
      await p.screenshot({ path: file(engine + '-fail.png') })
      throw e
    }
  } finally {
    await browser.close()
  }
}
exercise(device).catch((e) => {
  console.error(e)
  process.exitCode = 1
})
