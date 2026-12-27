// Run only with the disposable PostgreSQL cluster in run.ps1.
const {chromium,webkit}=require('playwright'),path=require('path'),fs=require('fs'),assert=require('node:assert/strict')
const dir=process.env.QUOTE_TEST_OUTPUT
const out=path.join(dir,process.argv.includes('--webkit')?'three-forms-webkit':'three-forms')
fs.mkdirSync(out,{recursive:true})
const base='http://127.0.0.1:55833'
const sql = statement => require('node:child_process').execFileSync(process.env.QUOTE_PSQL,
  ['-XAt','-v','ON_ERROR_STOP=1','-h','127.0.0.1','-p','55832','-U','mtlqa','-d','quotes_web_test'],
  {encoding:'utf8',input:statement,env:{...process.env,PGPASSWORD:fs.readFileSync(path.join(dir,'pw'),'utf8').trim(),PGCLIENTENCODING:'UTF8'}}).trim()
const dist=path.resolve('src/MTL.Web/dist')
;(async()=>{
const b=process.argv.includes('--webkit') ? await webkit.launch({executablePath:process.env.WEBKIT})
  : await chromium.launch({executablePath:process.env.CHROMIUM,args:['--disable-gpu']})
try{
  const ctx=await b.newContext({serviceWorkers:'block',locale:'vi-VN',viewport:{width:390,height:844}})
  const api=ctx.request
  const token=async()=>({'X-CSRF-TOKEN':(await (await api.get(base+'/api/auth/csrf')).json()).token})
  const login=await api.post(base+'/api/auth/login',{headers:await token(),data:{email:'quote@example.test',password:'Qa!1'+fs.readFileSync(dir+'/pw','utf8').trim()}})
  assert.ok(login.ok(),login.status())
  await ctx.route('**/*',r=>{
    const u=new URL(r.request().url())
    if(u.protocol==='blob:')return r.continue()
    if(u.origin!==base)return r.abort()
    if(u.pathname.startsWith('/api/')||u.pathname.startsWith('/hubs/'))return r.continue()
    let file=path.join(dist,u.pathname)
    if(!file.startsWith(dist+path.sep)||!fs.existsSync(file)||fs.statSync(file).isDirectory())
      file=path.join(dist,u.pathname.startsWith('/mobile')?'mobile/index.html':'index.html')
    return r.fulfill({path:file})
  })
  const p=await ctx.newPage()
  const err=[]
  p.on('pageerror',e=>err.push(e.message))
  p.on('dialog',d=>d.accept())
  p.setDefaultTimeout(10000)
  const click=s=>p.getByRole('button',{name:s,exact:true}).first().click()
  const shot=async(s,w)=>{
    await p.waitForTimeout(250)
    const bad=await p.evaluate(()=>[document.documentElement,...document.querySelectorAll(
      '.ri-root,.ri-left,.ri-center,.ri-right,.ri-frame,.ri-card,.ri-foot,.ri-scroll,.ri-content,.ri-stage'
    )].filter(x=>x.clientWidth && x.scrollWidth>x.clientWidth+3).map(x=>[x.className,x.clientWidth,x.scrollWidth]))
    await p.screenshot({path:path.join(out,s+'-'+w+'.png')})
    assert.deepEqual(bad,[])
  }
  const resize=w=>p.setViewportSize({width:w,height:w===1366?870:w===860?1040:844})
  const open=async k=>{
    await resize(390)
    await p.goto(base+(k==='trade'?'/trade-ins':'/mobile/#/sales'))
    await click('Tạo nhanh')
    await click({repair:'Tiếp nhận sửa chữa',sale:'Lập hóa đơn bán hàng',trade:'Tạo phiếu thu hàng'}[k])
    await p.locator('.ri-root:visible').first().waitFor()
  }
  const search=p.locator('.ri-lookup input[type=search]')
  const results=p.locator('.ri-lookup .ri-result')
  const select=async term=>{await search.fill(term);await results.first().click()}
  const next=()=>click('Tiếp tục')
  const get=async url=>{
    const res=await api.get(base+'/api/'+url)
    assert.ok(res.ok(),res.status()+' '+url)
    return res.json()
  }
  const post=async (url,data)=>{
    const res=await api.post(base+'/api/'+url,{headers:await token(),data})
    assert.ok(res.ok(),res.status()+' '+url)
    return res.json()
  }
  // Deliberately include a pre-normalisation phone and two distinct people with the same name.
  sql(`INSERT INTO "Customers" ("Id","CompanyId","Code","FullName","Phone","IsDeleted","TotalSpent","CreatedAtUtc","UpdatedAtUtc")
    SELECT gen_random_uuid(),c."Id",t.code,t.name,t.phone,false,0,now(),now() FROM "Companies" c
    CROSS JOIN (VALUES ('QA-A','Minh Anh','0900000102'),('QA-B','Minh Anh','0900000103'),
      ('QA-C','Đỗ  Hải Đăng','+84 900.000.104'),('QA-D','Trần Minh Anh','0168 555 0055')) t(code,name,phone)
      WHERE c."Code"='MTL' AND NOT EXISTS (SELECT 1 FROM "Customers" WHERE "Code"=t.code)`)
  if(process.argv.includes('--quote')){
    await require('./quote-picker.cjs')({ctx,p,sql,get,click,shot,resize,base,search,results,next})
    assert.deepEqual(err,[])
    return
  }
  if(!(await get('sales/service-types')).some(x=>x.code==='SSD'))
    await post('sales/service-types',{name:'SSD',code:'SSD',isActive:true,displayOrder:2})
  if(!(await get('sales/payment-accounts')).some(x=>x.bankName==='MBBank'))
    await post('sales/payment-accounts',{name:'MBBank QA',bankName:'MBBank',accountNumber:'00001234',accountHolder:'QA'})
  for(const endpoint of ['customers/search?pageSize=8','trade-ins/customers/search']){
    for(const [term,code] of [['do hai dang','QA-C'],['ĐỖ  HẢI  ĐĂNG','QA-C'],['+84 900 000 104','QA-C'],['0900000104','QA-C'],['01685550055','QA-D']]){
      const {items}=await post(endpoint,{search:term})
      assert.equal(items[0]?.code,code,term)
      assert.ok(items.length<=8)
      if(endpoint.startsWith('trade'))assert.ok(items.every(x=>!('citizenId' in x||'address' in x)))
    }
    const {items}=await post(endpoint,{search:'Minh Anh'})
    assert.deepEqual(items.slice(0,2).map(x=>x.code).sort(),['QA-A','QA-B'])
    assert.notEqual(items[0].id,items[1].id)
  }
  console.log('PASS PostgreSQL accent, spacing, +84, legacy phone, duplicate ranking, projection')
  await open('sale')
  const route='**/api/customers/search?*'
  const received=[]
  let release
  const held=new Promise(resolve=>{release=resolve})
  const intercept=async r=>{
    const value=r.request().postDataJSON().search
    received.push(value)
    if(value==='ZZ')return r.fulfill({status:503,json:{message:'QA'}})
    if(value==='do hai'){
      const response=await r.fetch()
      await held
      return r.fulfill({response}).catch(()=>{})
    }
    return r.continue()
  }
  await p.route(route,intercept)
  await search.dispatchEvent('compositionstart')
  await search.fill('Minh')
  await p.waitForTimeout(430)
  assert.equal(received.length,0)
  await search.dispatchEvent('compositionend')
  await results.first().waitFor()
  await search.press('Escape')
  assert.equal(await results.count(),0)
  await search.fill('ZZ')
  await p.getByText('Thử lại',{exact:true}).first().waitFor()
  assert.equal(await p.locator('.ri-lookup .ri-primary').count(),0)
  await p.unroute(route)
  await click('Thử lại')
  await p.locator('.ri-lookup p').filter({hasText:'Chưa tìm thấy'}).waitFor()
  await p.route(route,intercept)
  const sent=p.waitForRequest(r=>r.url().includes('customers/search') && r.postDataJSON()?.search==='do hai')
  await search.fill('do hai')
  await sent
  await search.fill('Minh Anh')
  await results.nth(1).waitFor()
  await search.press('Enter')
  assert.equal(await results.count(),3)
  await search.press('ArrowDown')
  await search.press('ArrowDown')
  for(const width of [360,390,860,1366]){
    await resize(width)
    await shot('sale',width)
    assert.equal(await search.inputValue(),'Minh Anh')
  }
  await resize(390)
  const chosen=await results.nth(1).innerText()
  await search.press('Enter')
  await p.locator('.ri-head').getByText(/Giỏ hàng/i).first().waitFor()
  release()
  await p.waitForTimeout(200)
  assert.equal(await results.count(),0)
  await resize(1366)
  await p.getByText(chosen.includes('QA-B')?'0900000103':'0900000102',{exact:false}).first().waitFor()
  await p.unroute(route)
  console.log('PASS IME, API retry, late response, explicit keyboard selection')
  await open('repair')
  await select('0900000102')
  await p.locator('#ri-model').fill('Dell QA')
  await p.locator('#ri-request').fill('Vệ sinh và SSD')
  await click('Đổi khách')
  await select('do hai dang')
  await p.locator('.ri-sheet').getByRole('button',{name:'Đổi khách'}).click()
  assert.equal(await p.locator('#ri-model').inputValue(),'Dell QA')
  await click('Thêm máy')
  await p.locator('#ri-model').fill('HP QA')
  await p.locator('#ri-request').fill('Thay SSD')
  await next()
  const chooseDevice=model=>p.locator('.ri-switch button').filter({hasText:model}).click()
  const chooseService=async name=>{
    const btn=p.locator('.ri-catalog button').filter({hasText:name}).first()
    if(!await btn.count()){
      await click('Thêm dịch vụ')
      await p.getByLabel('Tìm dịch vụ').fill(name)
    }
    await btn.click()
    assert.equal(await p.locator('.ri-service input:focus').getAttribute('aria-label'),'Giá dịch vụ '+name)
  }
  const amount=name=>p.getByLabel('Giá dịch vụ '+name,{exact:true})
  await chooseService('SSD')
  await amount('SSD').fill('200000')
  await chooseDevice('Dell QA')
  await chooseService('Vệ sinh')
  await amount('Vệ sinh').fill('150000')
  await chooseService('SSD')
  await amount('SSD').fill('850000')
  const first=p.locator('.ri-service').first()
  await first.getByLabel('Bảo hành').fill('9 tháng')
  await first.getByLabel('Mô tả dịch vụ').fill('SSD NVMe')
  for(const width of [860,1366,360,390]){
    await resize(width)
    await shot('ssd',width)
    assert.equal(await first.getByLabel('Mô tả dịch vụ').inputValue(),'SSD NVMe')
  }
  await chooseService('SSD')
  assert.equal(await amount('SSD').inputValue(),'850.000')
  await chooseDevice('HP QA')
  assert.equal(await amount('SSD').inputValue(),'200.000')
  await click('Xóa dịch vụ SSD')
  await p.locator('.ri-overlay button').filter({hasText:'Xóa dịch vụ'}).last().click()
  assert.equal(await p.locator('.ri-service').count(),0)
  await chooseService('SSD')
  assert.equal(await amount('SSD').inputValue(),'')
  await amount('SSD').fill('0')
  assert.equal(await amount('SSD').inputValue(),'0')
  await amount('SSD').fill('')
  assert.equal(await amount('SSD').inputValue(),'')
  await next();await next();await next()
  await p.locator('.settlement-mode-options button').filter({hasText:/cọc|một phần/i}).click()
  await p.locator('.settlement-control input').first().fill('300000')
  await click('Xem phiếu')
  const result=p.waitForResponse(r=>r.url()===base+'/api/sales' && r.request().method()==='POST')
  await click('Chỉ lưu')
  const response=await result
  assert.ok(response.ok(),String(response.status()))
  const row=await get('sales/'+(await response.json()).id)
  assert.equal(row.customerName.trim().replace(/\s+/g,' '),'Đỗ Hải Đăng')
  await p.locator('.ri-done').getByRole('button',{name:'Xem phiếu'}).click()
  await p.getByText(row.number,{exact:false}).first().waitFor()
  assert.deepEqual([row.totalAmount,row.paidAmount,row.outstandingAmount],[1000000,300000,700000])
  const ssd=model=>row.repairs.find(r=>r.deviceModel===model).services.find(s=>s.code==='SSD')
  assert.equal(ssd('Dell QA').amount,850000)
  assert.equal(ssd('Dell QA').warrantyPeriod,'9 tháng')
  assert.equal(ssd('Dell QA').notes,'SSD NVMe')
  assert.equal(ssd('HP QA').amount,0)
  console.log('PASS two devices, service focus, delete, unquoted, rotation, persisted warranty, 1M - 300k = 700k')

  const ledger=()=>sql('select count(*), coalesce(sum("Amount"),0), (select count(*) from "StockMovements") from "RevenueEvents"')
  const before=ledger()
  await open('trade')
  await search.fill('do hai dang')
  await results.first().waitFor()
  for(const width of [360,390,860,1366]){
    await resize(width)
    await shot('seller',width)
    assert.equal(await search.inputValue(),'do hai dang')
  }
  await resize(390)
  await select('0168 555 0055')
  await click('Nhập tay')
  await click('Xác nhận thông tin')
  const goods=p.getByPlaceholder('Ví dụ Dell Latitude 5420')
  await goods.fill('Thu máy kiểm thử')
  await p.getByLabel('Giá thu',{exact:true}).fill('2000000')
  await goods.focus()
  await resize(1366)
  assert.equal(await goods.inputValue(),'Thu máy kiểm thử')
  await click('Đổi khách')
  await select('0900000103')
  assert.equal(await p.locator('.ti-field input').first().inputValue(),'Minh Anh')
  assert.equal(await goods.inputValue(),'Thu máy kiểm thử')
  await click('Xác nhận thông tin')
  await click('Kết hợp')
  await p.getByLabel('Phần tiền mặt').fill('500000')
  for(const n of ['Quỹ tiền mặt','Tài khoản nguồn MTL'])await p.getByLabel(n).selectOption({index:1})
  for(const w of [1366,860,390,360]){
    await resize(w)
    await shot('split',w)
    assert.equal(await p.getByLabel('Phần tiền mặt').inputValue(),'500.000')
  }
  await click('Xem phiếu')
  let sends=0
  const pathTrade=base+'/api/trade-ins'
  p.on('request',r=>{if(r.method()==='POST' && r.url()===pathTrade)sends++})
  const saved=p.waitForResponse(r=>r.request().method()==='POST' && r.url()===pathTrade)
  await p.getByRole('button',{name:'Xác nhận đã chi',exact:true}).evaluate(e=>{e.click();e.click()})
  const res=await saved
  assert.ok(res.ok(),String(res.status()))
  const record=await get('trade-ins/'+(await res.json()).id)
  assert.equal(record.customer.phone,'0900000103')
  assert.equal(record.totalAmount,2000000)
  assert.equal(record.position.outstanding,0)
  assert.deepEqual(record.position.payments.map(x=>x.amount).sort((a,b)=>a-b),[500000,1500000])
  assert.equal(sends,1)
  assert.equal(ledger(),before)
  await p.locator('.ti-success').getByRole('button',{name:'Xem phiếu'}).click()
  await p.locator('.ti-root').getByText('Thu máy kiểm thử',{exact:true}).first().waitFor()
  assert.equal(await p.getByRole('button',{name:'Xác nhận đã chi'}).count(),0)
  assert.deepEqual(err,[])
  console.log('PASS seller swap, double click, trade paid 500k cash + 1500k bank, unchanged revenue and stock')
  // Synthetic images only. Exercise the real local QR decoder and Vietnamese OCR worker.
  await open('trade')
  await search.fill('0900999908')
  await click('Tiếp tục với số này')
  const lib=require(path.resolve('src/MTL.Web/node_modules/@zxing/library'))
  const matrix=new lib.QRCodeWriter().encode('0'.repeat(12)+'||QA TEST|01011995|Nam|QA Test|01012025',lib.BarcodeFormat.QR_CODE,700,700,new Map())
  const points=[]
  for(let j=0;j<700;j++)for(let i=0;i<700;i++)if(matrix.get(i,j))points.push(j*700+i)
  const canvas=async data=>Buffer.from(await p.evaluate(points=>{
    const c=document.createElement('canvas');c.width=points?700:1220;c.height=points?700:320
    const g=c.getContext('2d');g.fillStyle='white';g.fillRect(0,0,c.width,c.height)
    g.fillStyle='black'
    if(points){for(const i of points)g.fillRect(i%700,Math.floor(i/700),1,1)}
    else{
      g.font='48px Arial'
      g.fillText('Họ và tên: QA TEST',50,88)
      g.fillText('Nơi thường trú: QA Test',50,176)
    }
    return c.toDataURL().split(',')[1]
  },data),'base64')
  const upload=async (index,data)=>p.locator('.ti-pick input[type=file]').nth(index)
    .setInputFiles({name:'qa.png',mimeType:'image/png',buffer:await canvas(data)})
  await upload(1,points)
  await resize(1366)
  await p.waitForFunction(()=>document.querySelector('.ti-field input')?.value==='QA TEST')
  console.log('PASS generated QR in local UI')
  await upload(3,null)
  await p.waitForFunction(()=>{
    const r=document.querySelectorAll('.ti-root [role=status]')
    return r.length>=2 && !Array.from(r).some(x=>x.innerText.includes('Đang đọc'))
  },undefined,{timeout:40000})
  assert.equal(await p.getByText(/OCR chưa khả dụng/).count(),0)
  await p.locator('button.ti-thumb ~ button[aria-label^="Xóa"]').first().click()
  await p.getByText('Đọc từ ảnh',{exact:true}).first().waitFor()
  console.log('PASS OCR in local UI')
  await click('Đổi khách')
  assert.equal(await p.locator('.ti-thumb img').count(),0)
  assert.equal(await p.locator('.ti-field').count(),0)
  assert.ok(await p.evaluate(()=>!JSON.stringify(localStorage).includes('QA TEST')))
  console.log('PASS private data clear')
  assert.deepEqual(err,[])
} finally { await b.close() }
})().catch(e=>{console.error(e);process.exitCode=1})
