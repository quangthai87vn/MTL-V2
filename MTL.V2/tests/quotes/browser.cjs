const { chromium } = require('playwright'),
  fs = require('fs'),
  path = require('path')
const base = 'http://127.0.0.1:55833',
  root = path.resolve('src/MTL.Web/dist')
const file = (f) => path.join(process.env.QUOTE_TEST_OUTPUT, f)
const read = (f) => fs.readFileSync(file(f), 'utf8').trim()
;(async () => {
  const browser = await chromium.launch({ executablePath: process.env.CHROMIUM || undefined })
  const context = await browser.newContext({ serviceWorkers: 'block' })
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
      if (/^\/(api|hubs)\//.test(u.pathname)) return route.continue()
      let target = path.join(root, u.pathname)
      if (!fs.existsSync(target) || fs.statSync(target).isDirectory())
        target = path.join(root, u.pathname.startsWith('/mobile') ? 'mobile/index.html' : 'index.html')
      return route.fulfill({ path: target })
    })

    const p = await context.newPage()
    p.on('pageerror', (e) => console.log('pageerror', e.message))
    p.on('response', (r) => {
      if (r.status() >= 400) console.log(r.status(), r.url().slice(0, 100))
    })
    p.setDefaultTimeout(6500)
    const click = (n) => p.getByRole('button', { name: n, exact: true }).first().click()
    const shot = async (n) => {
      await p.waitForTimeout(450)
      await p.screenshot({ path: file(n + '.png') })
    }
    try {
      for (const width of [1440, 390]) {
        await p.setViewportSize({ width, height: width === 390 ? 844 : 940 })
        const prefix = base + (width === 390 ? '/mobile/#' : '')
        await p.goto(prefix + '/sales')
        if (width === 390) {
          await click('Tạo nhanh')
          await click('Lập báo giá')
        } else {
          await click('Báo giá')
          await p.getByRole('link', { name: 'Tạo báo giá' }).click()
        }
        await p.getByPlaceholder('Tìm khách theo tên, SĐT').fill('An Bình')
        await p.locator('.q-match').first().click()
        await p.getByPlaceholder('Tìm tên sản phẩm, SKU…').fill('MOUSE')
        await p.locator('.q-match').first().click()
        await p.getByPlaceholder('Chọn hoặc nhập').first().fill('6 tháng')
        await click('Thêm dịch vụ')
        await p.getByLabel('Tên dịch vụ').fill('Hỗ trợ cài đặt')
        await p.getByPlaceholder('Chọn hoặc nhập').last().fill('Không bảo hành')
        await p.getByLabel('Đơn giá').last().fill('50000')
        await p.getByLabel('Giảm giá đơn hàng').fill('10000')
        await p.evaluate(() => window.scrollTo(0, 0))
        await shot(width + '-new')
        await click('Xem trước A4')
        await p.waitForSelector('.q-paper canvas')
        await click('Sửa nháp')
        await p.getByLabel('Điều kiện giao hàng').fill('Giao trong giờ làm việc.')
        await click('Xem trước A4')
        await p.waitForSelector('.q-paper canvas')
        await click('Chốt & lập hóa đơn')
        await p.locator('.q-tick input').check()
        await click('Xác nhận lập hóa đơn')
        await p.locator('dialog.bill-preview').getByText('Từ báo giá BG', { exact: false }).waitFor({state:'visible'})
        const preview = (await p.locator('dialog.bill-preview').innerText()).replaceAll(/\s/g,'')
        if (!preview.includes('190.000') || !preview.includes('Hỗtrợcàiđặt') || !preview.includes('6tháng')) {
          throw Error('Invoice did not preserve the quoted lines or total')
        }
        console.log(width, p.url(), (await p.locator('body').innerText()).slice(-370))
        if (!p.url().includes('detail=')) throw Error('detail missing')
        await shot(width + '-direct')
      }
    } catch (e) {
      console.log(e.message.slice(0, 450))
      console.log((await p.locator('body').innerText()).slice(-380))
      await shot('direct-fail')
      process.exitCode = 1
    }
  } finally {
    await browser.close()
  }
})()
