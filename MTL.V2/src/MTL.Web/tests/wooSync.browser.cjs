// Run from repo root after building MTL.V2/src/MTL.Web. Requires Playwright Chromium.
// Optional env vars: MTL_WEB (path to MTL.Web), CHROMIUM (executable), MTL_SHOTS (screenshots).
// All requests are intercepted. No external URL, credential or store database is used.
const fs = require('node:fs')
const path = require('node:path')
const assert = require('node:assert/strict')
const { chromium } = require('playwright')
const dist = path.resolve(process.env.MTL_WEB || 'MTL.V2/src/MTL.Web', 'dist')
const origin = 'https://mtl.test'
const pullPath = '/api/integrations/woocommerce/sync/products'
const products = '/api/products'
const user = { id: 'demo-user', companyId: 'demo-company', roles: ['Administrator'], fullName: 'Nhân viên mẫu',
  permissions: ['products.manage','products.read','woocommerce.manage','sales.read','tradeins.read','customers.read'] }
const items = [
  [24793,'HP','HP 240 G8 | Core i5 1135G7 | RAM 8GB | SSD 512GB',8990000],
  [24798,'MTL','PC Core i3 10105F | RAM 16GB | SSD 480GB',9990000],
  [24461,'MSI','MSI Gaming PL62 7RC | Core i5 7300HQ | RAM 8GB',6990000],
  [22736,'HP','HP Pavilion 15-eg0505TX | Core i5 1135G7 | RAM 8GB',9990000],
  [24777,'Acer','Acer Aspire Lite 16 | Core i5 1334U | RAM 16GB',12990000],
].map(([wooProductId,brand,name,salePrice],i) => ({
  id: '00000000-0000-4000-8000-' + String(wooProductId).padStart(12,'0'),
  name, brand, sku: 'WOO-' + wooProductId, slug: 'sp-' + wooProductId, wooProductId,
  salePrice, regularPrice: salePrice + 1000000, costPrice: 0, unit: 'Cái', stockQuantity: i%2,
  availableQuantity: i%2, availability: i%2 ? 'InStock' : 'OutOfStock', trackInventory:false,
  tags:[], categoryNames:[], wooCategoryIds:[], images:[], categoryName:i === 1 ? 'PC Gaming' : 'Laptop',
  createdAtUtc:'2026-12-18T09:15:00Z', publishedAtUtc:'2026-12-18T09:15:00Z',updatedAtUtc:'2026-12-18T09:15:00Z',
  syncState:'Synced', status:'Active', catalogVisibility:'Visible', concurrencyToken:'v1',
  shortDescription:'Máy mẫu', description:'<p>Thông số đang lưu tại MTL</p>'
}))
const first = items[0]
const unlinked = items[items.length-1]
Object.assign(unlinked,{wooProductId:null,sku:'MTL-0015',syncState:'NotLinked'})
const productPath = products + '/' + first.id
const trace = '00-8cacf8d182cf47f884531644b50492a5-88bb4f6a9163ffca-01'
const problem = 'An error occurred while processing your request.'
async function run(browser,width) {
  const mobile = width < 768
  const page = await browser.newPage({isMobile:mobile,hasTouch:mobile,locale:'vi-VN',serviceWorkers:'block',
    viewport:{width,height:mobile ? 860:830}})
  page.setDefaultTimeout(6000)
  const click = loc => mobile ? loc.tap() : loc.click()
  const capture = async name => {
    if (!process.env.MTL_SHOTS) return
    const folder = path.resolve(process.env.MTL_SHOTS)
    fs.mkdirSync(folder,{recursive:true})
    await page.screenshot({path:path.join(folder,name+'-'+width+'.png')})
  }
  const calls = [], errors = [], dialogs = []
  let job=null, polls=0
  let pending, accept = false, comparison, details = first
  page.on('dialog', async d => { dialogs.push(d.message()); await (accept ? d.accept():d.dismiss()) })
  page.on('pageerror', e => errors.push(e.message))
  await page.addInitScript(() => {
    Object.defineProperty(navigator,'clipboard',{ configurable: true,
      value:{writeText:async text=>{window.copiedText=text}} })
  })
  await page.route('**/*', async route => {
    const req = route.request()
    const url = new URL(req.url())
    if (url.origin !== origin) return route.abort()
    const key = url.pathname
    if (!key.startsWith('/api/')) {
      const target = path.resolve(dist, key === '/mobile/' ? 'mobile/index.html' : key === '/products' ? 'index.html' : key.slice(1))
      if (!target.startsWith(dist+path.sep) || !fs.existsSync(target) || !fs.statSync(target).isFile()) return route.abort()
      return route.fulfill({path:target})
    }
    if(key.startsWith('/api/woo-progress'))return route.abort()
    if(key==='/api/woo-jobs/editing')return route.fulfill({status:204})
    if(key==='/api/woo-jobs'){
      polls++
      const active=job&&!job.completedAtUtc?job:null
      return route.fulfill({json:{items:job?[job]:[],active,unread:job&&!active&&!job.readAt?1:0,remaining:job?.failed||0}})
    }
    if(key==='/api/woo-jobs/test-job')return route.fulfill({json:{job,links:[{wooProductId:24793,productId:first.id,wooPermalink:'https://example.test/product/24793'}]}})
    if(key==='/api/woo-jobs/read'){job.readAt=new Date().toISOString();return route.fulfill({status:204})}
    if(key===pullPath&&process.env.WOO_JOBS){
      assert.equal(url.searchParams.get('mode'),'full')
      job={jobId:'test-job',companyId:user.companyId,requestedByUserId:user.id,requestedBy:user.fullName,
        direction:'pull',mode:'full',status:'Queued',updated:0,created:0,failed:0,processed:0,backedUp:0,skipped:0,
        createdAtUtc:new Date().toISOString(),page:0,retries:0,traceId:'demo-19'}
      return route.fulfill({status:202,json:job})
    }
    if (req.method() === 'GET') {
      const json = key === '/api/auth/me' ? user : key === '/api/auth/csrf' ? {token:'demo-csrf'}
        : key === '/api/sales' ? {items:[],total:0,page:1,pageSize:25}
        : key === '/api/sales/filter-options' ? {paymentAccounts:[],creators:[],technicians:[],branches:[]}
        : key === products ? {items,page:1,total:items.length,pageSize:100}
        : key === productPath ? details
        : key === productPath+'/woo-description-check' ? comparison
        : key === products+'/filter-options' ? {categories:[],tags:[],brands:[]}
        : key === products+'/quick-counts' ? {all:5,available:2,soldOut:3,draft:0,failed:0}
        : key.endsWith('/branding') ? {} : []
      return route.fulfill({json})
    }
    const current = pending
    const call = req.method()+' '+key
    calls.push(call)
    if (!current || current.seen || call !== current.call) {
      errors.push('Unexpected write or duplicate request '+call)
      return route.fulfill({status:405,json:{}})
    }
    current.seen = true
    current.payload = req.postData() ? req.postDataJSON() : undefined
    await current.hold
    if (current.response.disconnected) return route.abort('failed')
    return route.fulfill(current.response)
  })
  const chooseFull=async()=>{await click(pull);await click(page.getByRole('button',{name:'Đồng bộ toàn bộ'}))}
  const loading = page.locator('.product-sync-progress[role="status"]')
  const pull = page.locator('button[aria-label="Lấy từ Woo"]')
  const notice = page.locator('.product-save-notice[role="alert"]')
  const editor = page.locator('.product-editor-modal')
  const submit = editor.locator('button[type="submit"]')
  const editorWarning = editor.locator('.form-warning.editor-alert')
  const toast = page.locator('.catalog-toast')
  async function layout(){
    const overflow = await page.evaluate(() => [document.documentElement,...document.querySelectorAll(
      '.wj,.wj-card,.product-save-notice,.product-sync-progress,.editor-alert,.product-editor-modal')]
      .filter(e=>e.clientWidth && e.scrollWidth > e.clientWidth+1)
      .map(e=>[e.className || e.tagName,e.scrollWidth,e.clientWidth]))
    assert.deepEqual(overflow,[],'Unexpected horizontal overflow')
  }
  async function issue(call,response,trigger,during) {
    const previous = calls.length
    let release
    const hold = new Promise(done=>{release=done})
    const current = pending = {call,response,hold,seen:false}
    try {
      const sent = page.waitForRequest(r=>r.method()+' '+new URL(r.url()).pathname === call)
      await Promise.all([sent,trigger()])
      await loading.waitFor()
      await loading.locator('.product-sync-spinner').waitFor()
      assert.match(await loading.innerText(),/Đang/)
      await layout()
      if (during) await during()
    } finally { release() }
    await loading.waitFor({state:'hidden'})
    pending=null
    assert.deepEqual(calls.slice(previous),[call])
    assert.deepEqual(errors,[])
    return current.payload
  }
  async function errorVisible(box,code,id) {
    await box.filter({hasText:code}).waitFor()
    const msg = await box.innerText()
    assert(!msg.includes(problem),msg)
    assert(!msg.includes('SECRET-RAW'),msg)
    if (id) assert(msg.includes(id), msg)
    assert.equal(await toast.count(),0)
    await layout()
  }
  async function pullFails(response,code,id,file){
    await issue('POST '+pullPath,response,chooseFull,async()=>{
      assert(await pull.isDisabled())
      await pull.evaluate(e=>e.click())
    })
    await errorVisible(notice,code,id)
    if(!id) assert.match(await notice.innerText(),/Chưa có mã truy vết/)
    if (file) await capture(file)
  }
  try {
    await page.goto(origin+(mobile?'/mobile/#/products':'/products'))
    await pull.waitFor()
    if(process.env.WOO_JOBS){
      accept=true
      const bell=page.locator('.wj-bell')
      const progress=page.locator('.wj-progress progress')
      await chooseFull()
      await progress.waitFor()
      assert.equal(await progress.getAttribute('value'),null)
      assert.equal(await page.locator('.wj-toast').count(),0)
      assert(await pull.isDisabled())
      Object.assign(job,{status:'Running',total:2104,processed:1200,updated:1187,created:12,failed:1,
        percent:57,page:12,pages:22,startedAtUtc:new Date(Date.now()-73000).toISOString(),current:'Woo #24793'})
      await page.locator('progress[value="57"]').first().waitFor()
      assert(polls>=3)
      await layout()
      assert(await pull.evaluate(b=>b.scrollWidth<=b.clientWidth+1))
      await capture('progress')
      await page.context().setOffline(true)
      await page.waitForTimeout(350)
      await page.context().setOffline(false)
      await page.reload()
      await progress.waitFor()
      await click(bell)
      await page.locator('dialog.wj progress').waitFor()
      await capture('notifications')
      await click(page.locator('dialog.wj .wj-head button'))
      const sales=page.locator('a[href$="/sales"]').first()
      if(!await sales.isVisible()&&!mobile)await click(page.getByRole('button',{name:'Mở menu'}))
      await click(sales)
      await page.waitForURL('**/sales')
      Object.assign(job,{completedAtUtc:new Date().toISOString(),status:'PartiallySucceeded',
        processed:2104,updated:2091,percent:100,errorCode:'WOO_SKU_CONFLICT',errorMessage:'SKU đã được sử dụng.',
        errors:[{wooId:24793,productId:first.id,sku:first.sku,code:'WOO_SKU_CONFLICT',message:'Kiểm tra SKU đã tồn tại trên MTL.',at:new Date().toISOString()}]})
      const popup=page.locator('.wj-toast')
      await popup.waitFor({timeout:19000})
      await capture('toast')
      await click(popup.getByText('Xem sản phẩm lỗi'))
      await page.locator('.wj-error').waitFor()
      await click(page.locator('.wj-error input'))
      assert(await page.getByRole('button',{name:'Đồng bộ lại 1 sản phẩm'}).isEnabled())
      await capture('errors')
      const file=page.waitForEvent('download')
      await click(page.locator('dialog.wj').getByText('Xuất Excel'))
      assert((await file).suggestedFilename().endsWith('.xlsx'))
      await click(page.locator('.wj-error button').first())
      assert.match(await page.evaluate(()=>window.copiedText),/WOO_SKU_CONFLICT/)
      await click(page.locator('dialog.wj').getByText('Lịch sử đồng bộ'))
      await page.locator('.wj-log').waitFor()
      await capture('history')
      await click(page.locator('dialog.wj .wj-head button'))
      await page.goto(origin+(mobile?'/mobile/#/products':'/products'))
      await pull.waitFor()
      await click(bell)
      await click(page.getByText('Đánh dấu đã đọc'))
      await page.getByText('Chưa đọc · 0').waitFor()
      assert.equal(await popup.count(),0)
      await click(page.locator('dialog.wj .wj-head button'))
      if(width===390||width===1366){
        Object.assign(job,{jobId:'done',readAt:null,failed:0,status:'Succeeded',updated:2092,errorCode:null,errorMessage:null,errors:[]})
        await page.reload()
        await popup.waitFor()
        await capture('success')
        await popup.waitFor({state:'hidden',timeout:7500})
        await page.reload()
        await pull.waitFor()
        await page.waitForTimeout(450)
        assert.equal(await popup.count(),0)
        Object.assign(job,{jobId:'failed',status:'Failed',errorCode:'WOO_HTTP_500',errorMessage:'Máy chủ Woo gặp lỗi. Kiểm tra nhật ký WordPress.',percent:null,updated:0,created:0,processed:0})
        await page.reload()
        await popup.waitFor()
        await capture('failed')
        await click(popup.getByText('Đóng'))
      }
      assert.deepEqual(errors,[])
      console.log('PASS',width,'202, no fake %, polling without SignalR, reload, reconnect, sales navigation, toast, details, history, read')
      return
    }
    await chooseFull()
    assert.equal(calls.length,0,'Cancellation must not trigger sync')
    assert.match(dialogs[0],/WordPress/i)
    assert.match(dialogs[0],/ưu tiên/i)
    accept=true
    await pullFails({status:500,contentType:'application/problem+json',body:JSON.stringify({
      title:problem,status:500,traceId:trace})},'WOO_HTTP_500',trace,'problem')
    await click(notice.locator('button.woo-copy').first())
    await page.waitForFunction(()=>window.copiedText?.includes('WOO_HTTP_500'))
    assert((await page.evaluate(()=>window.copiedText)).includes(trace))
    await pullFails({status:504,contentType:'text/html',body:'<h1>Gateway Timeout SECRET-RAW</h1>'},'WOO_TIMEOUT',null,'timeout')
    await pullFails({disconnected:true},'WOO_NETWORK')
    await pullFails({status:200,contentType:'text/html',body:'<h1>SECRET-RAW</h1>'},'WOO_INVALID_RESPONSE')
    await pullFails({json:{processed:1,created:0,updated:1,errors:[null]}},'WOO_INVALID_RESPONSE')
    await pullFails({json:{processed:3,created:0,updated:1,errors:[],traceId:'test-invalid-19'}},'WOO_INVALID_RESPONSE','test-invalid-19')
    await pullFails({status:403,json:{code:'WOO_FORBIDDEN',traceId:'test-auth-19',message:'Tài khoản Woo thiếu quyền đọc.'}},'WOO_FORBIDDEN','test-auth-19')
    const result = { processed:3, created:1, updated:2, backedUp:1, skipped:0, traceId:'test-pull-19',
      errors:['Woo #24794: [WOO_SKU_CONFLICT] SKU hoặc liên kết thuộc một sản phẩm khác. Kiểm tra Woo ID.',
        'Woo #24795: [WOO_INCOMPLETE_PRODUCT] Woo trả thiếu trường hoặc giá trị không hợp lệ. Giữ bản MTL.'] }
    await issue('POST '+pullPath,{json:result},chooseFull,async()=>{
      assert(await pull.isDisabled())
      assert(await page.locator('button[title="Chỉnh sửa"]').first().isDisabled())
      await capture('loading')
    })
    await errorVisible(notice,'WOO_SKU_CONFLICT',result.traceId)
    assert((await notice.innerText()).includes('24794'))
    assert((await notice.innerText()).includes('sao lưu 1'))
    if(mobile) await capture('partial')
    await click(notice.locator('button.woo-copy').first())
    await page.waitForFunction(()=>window.copiedText?.includes('WOO_INCOMPLETE_PRODUCT'))
    const summary = notice.locator('details summary').first()
    if(await summary.count()) await click(summary)
    await errorVisible(notice,'WOO_INCOMPLETE_PRODUCT',result.traceId)
    assert((await notice.innerText()).includes('24795'))
    if(!mobile) await capture('partial')
    const push = async (status,json) => {
      await click(page.locator('button[title="Thao tác khác"]').first())
      const action=page.getByRole('button',{name:'Đồng bộ lại WooCommerce'})
      await issue('POST '+productPath+'/push-to-woocommerce',{status,json},()=>click(action))
    }
    await push(409,{code:'WOO_RECOVERY_REQUIRED',traceId:'test-push-19',
      message:'Cần đối chiếu sản phẩm có thể đã tạo trên Woo để tránh tạo trùng.'})
    await errorVisible(notice,'WOO_RECOVERY_REQUIRED','test-push-19')
    const message='Đã cập nhật và xác minh sản phẩm trên WooCommerce.'
    await push(200,{message,traceId:'test-missing-19'})
    await errorVisible(notice,'WOO_INVALID_RESPONSE','test-missing-19')
    await push(202,{message,verified:false,traceId:'test-unverified-19'})
    await errorVisible(notice,'WOO_INVALID_RESPONSE','test-unverified-19')
    await push(200,{message,verified:true})
    await toast.waitFor()
    assert.match(await toast.innerText(),/xác minh/)
    assert.equal(await notice.count(),0)
    for(const item of items.slice(0,2)) await page.getByLabel('Chọn '+item.name,{exact:true}).evaluate(e=>e.click())
    if(mobile) await click(page.getByLabel('Thao tác khác cho sản phẩm đã chọn'))
    const bulk=await issue('POST '+products+'/bulk',{json:{processed:1,failed:1,traceId:'test-bulk-19',
      errors:[first.id+': [WOO_TIMEOUT] Quá thời gian chờ. Kiểm tra kết quả trước khi gửi lại.']}},
      ()=>click(page.getByRole('button',{name:'Đồng bộ Woo',exact:true})))
    assert.deepEqual(bulk.productIds,items.slice(0,2).map(item=>item.id))
    await errorVisible(notice,'WOO_TIMEOUT','test-bulk-19')
    assert((await notice.innerText()).includes(first.sku))
    await issue('POST '+pullPath,{json:{...result,errors:[],processed:5,updated:4}},chooseFull)
    await toast.waitFor()
    assert.equal(await notice.count(),0)
    const quick=page.locator('dialog.quick-product[open]')
    const quickSave=quick.getByRole('button',{name:'Xác nhận và đồng bộ'})
    const quickError={warning:'Đã lưu tại MTL. Chưa đồng bộ.',code:'WOO_REMOTE_NEWER',traceId:'test-quick-19'}
    for(const response of [quickError,{warning:null,code:null,traceId:null}]){
      await click(page.locator('button[title="Sửa giá bán"]').last())
      await quick.waitFor()
      assert.match(await quick.innerText(),/toàn bộ thông tin.*WordPress/s)
      assert(await quickSave.isDisabled())
      await quick.getByLabel('Giá bán mới').fill('11000000')
      if(response.warning) await capture('unlinked')
      const change=await issue('PUT '+products+'/'+unlinked.id+'/quick',{json:response},()=>click(quickSave),async()=>{
        assert(await quick.getByRole('button',{name:'Đóng'}).isDisabled())
        assert.match(await loading.innerText(),/Woo/)
      })
      assert.equal(change.salePrice,11000000)
      assert.equal(change.concurrencyToken,unlinked.concurrencyToken)
      if(response.warning) {
        await errorVisible(notice,response.code,response.traceId)
        assert((await notice.innerText()).includes(unlinked.sku))
      } else {
        await toast.waitFor()
        assert.equal(await notice.count(),0)
      }
    }
    await click(page.locator('button[title="Chỉnh sửa"]').first())
    await editor.waitFor()
    const title=editor.locator('input[name=name]')
    await title.fill('HP 240 G8 · RAM 16GB')
    await issue('PUT '+productPath,{json:{...first,name:await title.inputValue(),syncState:'PendingPush',
      concurrencyToken:'v1-pending'}},()=>click(submit))
    await errorVisible(editorWarning,'WOO_UNVERIFIED')
    const saved = {...first, name:'HP 240 G8 · RAM 16GB',syncState:'Failed',concurrencyToken:'v2',
      syncWarning:'Woo #24793 chưa khớp: giá bán hiện tại. Đối chiếu bản trên Woo trước khi đồng bộ lại.',
      syncErrorCode:'WOO_FIELDS_MISMATCH',syncTraceId:'test-write-19'}
    const put=await issue('PUT '+productPath,{json:saved},()=>submit.dblclick({delay:5}),async()=>{
      assert(await submit.isDisabled())
      assert(await editor.locator('.editor-close').isDisabled())
    })
    assert.equal(put.name,saved.name)
    assert.equal(put.concurrencyToken,'v1-pending')
    await errorVisible(editorWarning,saved.syncErrorCode,saved.syncTraceId)
    assert.equal(await title.inputValue(),saved.name)
    await capture('save-failed')
    details=saved
    await click(editor.locator('.editor-close'))
    await editor.waitFor({state:'hidden'})
    await click(page.locator('button[title="Chỉnh sửa"]').first())
    await errorVisible(editorWarning,saved.syncErrorCode,saved.syncTraceId)
    assert.equal(await title.inputValue(),saved.name)
    await title.fill('Đang sửa mà chưa lưu')
    await click(editor.locator('.woo-jump'))
    const compare=editor.locator('.woo-compare button').first()
    const verify=editor.getByRole('button',{name:'Xác minh lại'})
    comparison={wooProductId:first.wooProductId,concurrencyToken:'stale',description:{matches:true},shortDescription:{matches:true}}
    await click(compare)
    await errorVisible(editor.locator('.woo-compare'),'WOO_STALE_RESULT')
    assert.equal(await verify.count(),0)
    comparison.concurrencyToken=saved.concurrencyToken
    await click(compare)
    const check=await issue('POST '+productPath+'/verify-woocommerce',{json:{...first,concurrencyToken:'v3',name:saved.name}},()=>click(verify))
    assert.deepEqual(check,{wooProductId:first.wooProductId,concurrencyToken:saved.concurrencyToken})
    await editor.locator('.woo-verified').waitFor()
    assert.equal(await title.inputValue(),'Đang sửa mà chưa lưu')
    assert.equal(await editorWarning.count(),0)
    await click(editor.locator('.editor-close'))
    await editor.waitFor({state:'hidden'})
    await click(page.locator('button[aria-label="Thêm sản phẩm"]'))
    await title.fill('Laptop mới')
    await editor.getByLabel('Giá thông thường').fill('5250000')
    const created = {...saved,id:'00000000-0000-4000-8000-000000010001',name:'Laptop mới',wooProductId:undefined,concurrencyToken:'v3',
      syncErrorCode:'WOO_TIMEOUT',syncTraceId:'test-create-19',syncWarning:'Chưa xác minh được bản vừa tạo trên Woo.'}
    const createBody=await issue('POST '+products,{status:201,json:created},()=>click(submit))
    assert(createBody.clientRequestId)
    await errorVisible(editorWarning,created.syncErrorCode,created.syncTraceId)
    assert.equal(await title.inputValue(),created.name)
    const retry = await issue('PUT '+products+'/'+created.id,{json:{...created,syncWarning:null,
      syncState:'Synced',wooProductId:10001,syncTraceId:null,syncErrorCode:null}},()=>click(submit))
    assert.equal(retry.concurrencyToken,created.concurrencyToken)
    await editor.waitFor({state:'hidden'})
    await toast.waitFor()
    assert.equal(calls.filter(k=>k==='POST '+products).length,1)
    assert.deepEqual(errors,[])
    console.log('PASS',width,'cancel, progress, partial, copy code/trace, 500 ProblemDetails, 504, network, malformed, 403, 409, push verified/false/missing, bulk, unlinked quick price, pending edit, persisted warning on reopen, stale comparison, verify, create-to-PUT')
  } catch (err) {
    console.error('FAIL',width,calls,errors,await page.locator('body').innerText().then(t=>t.slice(0,850)))
    await capture('failure')
    throw err
  } finally { await page.close() }
}
async function main(){
  for (const file of ['index.html','mobile/index.html']) assert(fs.existsSync(path.join(dist,file)),'Build MTL.Web first.')
  const browser=await chromium.launch({executablePath:process.env.CHROMIUM || undefined})
  try { for(const width of (process.env.WOO_JOBS?[1366,820,390,320]:[1366,390,320])) await run(browser,width) }
  finally { await browser.close() }
}
main().catch(e=>{console.error(e);process.exitCode=1})
