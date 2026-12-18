import { createServer } from 'vite'
import { createRequire } from 'node:module'
import { resolve } from 'node:path'
import fs from 'node:fs'
import assert from 'node:assert/strict'

// Run from MTL.Web with Playwright installed on the test machine. Local fixtures only.
const {chromium,webkit}=createRequire(import.meta.url)('playwright')
// Optional second argument is a directory of synthetic JSON API responses for PDF proofs.
const root=process.argv[2] && resolve(process.argv[2])
const billImage=process.env.MTL_TEST_BILL_PNG ? fs.readFileSync(process.env.MTL_TEST_BILL_PNG).toString('base64') :
  'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII='
const billRoute='**/api/print/sales/test/bill'
function fixture(name) {
  if (['pc10','gift2','syntheticLong10'].includes(name)) {
    const base = fixture('paid')
    const item = {name:'CPU Intel Core i5-12400F',configuration:'6 nhân · 12 luồng · LGA 1700',
      warranty:'Bảo hành 36 tháng',unit:'Cái',quantity:'1',price:'100.000 đ',total:'100.000 đ'}
    const gift = name === 'gift2'
    const items = gift ? [item,{...item,name:'Chuột tặng kèm',configuration:'',warranty:'',price:'0 đ',total:'0 đ'}] :
      ['CPU','Mainboard','RAM','SSD','VGA','Nguồn','Vỏ máy','Tản nhiệt','Quạt case','Card Wi-Fi'].map((part,i)=>({
         ...item, name:part+' · Linh kiện thử số '+(i+1),
         configuration:name==='syntheticLong10'?'Cấu hình mở rộng · RAM 16 GB · SSD 512 GB · Bàn phím tiếng Việt và phụ kiện kèm theo':'Linh kiện PC · Kiểm tra bảo hành'
      }))
    const value = gift ? '80.000 đ' : '980.000 đ'
    const saleA4={...base.saleA4,customer:'Nguyễn Thị Bích Phượng Ánh',customerPhone:'0900 000 123',
      customerAddress:'Phường Thới Sơn, tỉnh Đồng Tháp',printNotes:'Giữ hóa đơn để đối chiếu khi bảo hành.',
      address:'46/7 Lê Thị Hồng Gấm, P. Thới Sơn, Đồng Tháp',company:'MỸ THO LAPTOP',
      email:'admin@abc.vn',website:'mytholaptop.vn',phone:'Kinh doanh 0907 077 226 · Kỹ thuật 0918 738 281',items,
      offers:['Ưu đãi · 20.000 đ'],words:gift?'Tám mươi nghìn đồng.':'Chín trăm tám mươi nghìn đồng.',
      amounts:[{style:'normal',label:'Tiền hàng',value:gift?'100.000 đ':'1.000.000 đ'},
        {style:'normal',label:'Giảm giá',value:'−20.000 đ'},{style:'total',label:'TỔNG CỘNG',value},
        {style:'normal',label:'Đã thu',value},{style:'due',label:'Còn phải thu',value:'0 đ'}]}
    return {...base,saleA4,totalAmount:gift?80000:980000,
      lines:items.map((item,id)=>({...base.lines[0],id,productName:item.name,unitPrice:gift&&id?0:100000,lineTotal:gift&&id?0:100000}))}
  }
  if(root)return JSON.parse(fs.readFileSync(resolve(root,name+'.json')))
  const line={name:'Máy tính thử nghiệm',quantity:'1',unit:'Cái',price:'100.000 đ',total:'100.000 đ',warranty:'Bảo hành 3 tháng'}
  const items=Array.from({length:name==='many'?21:1},(_,i)=>name==='many'
    ? {...line,name:'Thiết bị văn phòng số '+(i+1),configuration:'Cấu hình mở rộng · RAM 16 GB · SSD 512 GB · Bàn phím tiếng Việt và phụ kiện kèm theo'}
    : line)
  const saleA4={
    number:'HD20261216-002',version:1,company:'Cửa hàng thử',customer:'Nguyễn Minh Ánh',issuer:'Trần Minh',
    status:'ĐÃ THANH TOÁN',paid:true,date:'16/12/2026',words:'Một trăm nghìn đồng.',offers:[],items,
    bars:'2112142311131123132232111231222232112231121232212232111232212231121221321231221231222232112121232331112',
    amounts:[{style:'total',value:'100.000 đ',label:'TỔNG CỘNG'}]
  }
  return {saleA4,type:'Sale',number:saleA4.number,company:{},lines:items.map((item,id)=>({...item,id,unitPrice:100000,quantity:1,productName:item.name,lineTotal:100000})),discounts:[],issuer:{name:saleA4.issuer},invoiceDateUtc:'2026-12-16T07:25:00Z',totalAmount:100000}
}
const server=await createServer({configFile:false,server:{hmr:false,host:'127.0.0.1',port:5234},plugins:[{
  name:'sale-a4-test',
  configureServer(dev) {
    dev.middlewares.use('/test.html',(_req,res)=>{
      res.setHeader('Content-Type','text/html')
      res.end('<!doctype html><html><head><meta charset="utf-8"></head><body><div id="root"></div><script type="module" src="/proof.js"></script></body></html>')
    })
  },
  resolveId(id){if(id==='/proof.js')return resolve('src/proof.js')},
  load(id){if(id.endsWith('/src/proof.js'))return `
import React from 'react'
import {createRoot} from 'react-dom/client'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import {InvoicePrintDialog} from './components/InvoicePrintDialog'
import {ProductLabelPrintDialog} from './components/ProductLabelPrintDialog'
import {StoreTradeIn} from './components/StorePrint'
import {MobileLayout} from './mobile/layout'
import {readProductCode} from './lib/readProductCode'
import './styles.css'
import './flat.css'
import './appearance.css'
import './mobile/mobile.css'
import './mobile/workspace.css'
import './mobile/phone.css'
window.readProductCode=readProductCode
window.print=()=>{window.calls=(window.calls||0)+1}
const mode=location.search.slice(1)
const onClose=()=>{window.closedPreviews=(window.closedPreviews||0)+1}
const form=mode==='sku' ? React.createElement(ProductLabelPrintDialog,{products:[{id:'item',sku:'WOO-7201',name:'SSD 512 GB',salePrice:900000}],onClose})
 : mode==='trade' ? React.createElement(StoreTradeIn,{receipt:{id:'trade-id',number:'TH-01'},onClose})
 : React.createElement(InvoicePrintDialog,{invoiceId:'test',autoPrintMode:mode,onClose})
createRoot(document.getElementById('root')).render(React.createElement(QueryClientProvider,{client:new QueryClient()},
 React.createElement(MobileLayout.Provider,{value:innerWidth<768?'phone':'web'},form)))
`}
}]})
await server.listen()
const base=server.resolvedUrls.local[0]
async function confirmPreview(page,name) {
 const dlg=page.locator('dialog.mtl-pv[open]')
 await dlg.waitFor({timeout:12000})
 if(root && page.viewportSize().width===390 && ['pc','bill'].includes(name))
   await page.screenshot({path:resolve(root,'mobile-'+name+'.png')})
 assert.equal(await page.evaluate(()=>window.calls||0),0)
 await dlg.locator('[data-confirm-print]').click()
 await page.waitForFunction(()=>window.calls===1,undefined,{timeout:5000})
}
async function verifyMobileActions(browser) {
 for (const mode of ['sku','trade']) {
  const page=await browser.newPage({viewport:{width:320,height:568}})
  await page.addInitScript(()=>{
   if(window!==window.top) window.print=()=>{window.parent.labelPrints=(window.parent.labelPrints||0)+1}
  })
  const errors=[],jobs=[]
  page.on('pageerror',e=>errors.push(e.message))
  await page.route('**/api/auth/csrf',r=>r.fulfill({json:{token:'test'}}))
  await page.route('**/api/print/status',r=>r.fulfill({json:{online:true,label:true,barcode:true,tradeIn:true,a4:true,bill:true}}))
  await page.route('**/api/print/preview',r=>{
   const order=r.request().postDataJSON()
   if(mode==='sku') assert.deepEqual(order.products,['item'])
   else assert.equal(order.tradeInId,'trade-id')
   return r.fulfill({json:{previewKey:'sample',printer:mode==='sku'?'Xprinter XP-420B':'POSPrinter POS80',
    document:{reference:mode==='sku'?'WOO-7201':'TH-01',copies:order.copies??1,
     labels:[{name:'SSD 512 GB',sku:'WOO-7201',price:'900.000 đ'}],lines:[{text:'PHIẾU THU HÀNG',style:'title'}]}}})
  })
  await page.route('**/api/print/jobs',r=>{jobs.push(r.request().postDataJSON());return r.fulfill({status:409,json:{message:'Thay đổi máy in'}})})
  const dlg=page.locator(mode==='sku'?'.catalog-label-dialog':'dialog.mtl-pv[open]')
  const confirm=dlg.locator(mode==='sku'?'[data-print-labels]':'[data-confirm-print]')
  const open=async()=>{
   await page.goto(base+'test.html?'+mode)
   if(mode==='trade')await page.locator('.station-choices button:last-child').click({timeout:6000})
   await dlg.waitFor({timeout:6000})
   await page.waitForFunction(()=>document.querySelector('[data-print-labels]:enabled, [data-confirm-print]:enabled')!==null)
  }
  await open()
  if(root&&mode==='sku')await page.screenshot({path:resolve(root,'mobile-label.png')})
  for(const [width,height] of [[320,568],[844,390],[430,932]]){
   await page.setViewportSize({width,height})
   if(mode==='trade')await dlg.locator('button[aria-label="Phóng to"]').click()
   else {
    assert.equal(await dlg.locator('svg[role=img]').count(),1)
    await confirm.scrollIntoViewIfNeeded()
   }
   const box=await confirm.boundingBox()
   assert(box && box.y>0 && box.y+box.height<=height && box.x+box.width<=width)
   if(mode==='trade')await dlg.locator('button[aria-label="Vừa chiều rộng"]').click()
  }
  await page.keyboard.press('Escape')
  await page.waitForFunction(()=>window.closedPreviews===1,undefined,{timeout:4000})
  assert.equal(jobs.length,0)
  await open()
  await confirm.click()
  await page.getByText(/Thay đổi máy in/).waitFor({timeout:5000})
  if(mode==='sku') {
   await page.goto(base+'test.html?sku')
   await page.getByRole('button',{name:'Tem giá',exact:true}).click()
   await page.getByRole('button',{name:'In tem giá'}).evaluate(b=>{b.click();b.click()})
   await page.waitForFunction(()=>window.labelPrints===1,undefined,{timeout:4000})
   assert.equal(await page.locator('iframe').count(),1)
  }
  assert.equal(jobs.length,1)
  assert.equal(await page.evaluate(()=>window.calls||0),0)
  assert.deepEqual(errors,[])
  await page.close()
 }
}
async function verifyStation(browser,width) {
 for (const kind of ['bill','a4','label']) {
  const page=await browser.newPage({viewport:{width,height:844}})
  const errors=[],jobs=[],requests=[]
  page.on('pageerror',e=>errors.push(e.message))
  const job={id:'test',status:'failed',reference:'TEST',printer:'Máy thử'}
  await page.route('**/api/auth/csrf',r=>r.fulfill({json:{token:'test'}}))
  await page.route('**/api/print/preview',r=>{
   requests.push(r.request().postDataJSON())
   return r.fulfill({json:{printer:job.printer,previewKey:'proof',billPng:kind==='bill'?[billImage]:undefined,document:{
    reference:'TEST',copies:1,lines:[{text:'Giảm giá',style:'body',amount:'0 đ'}],
    labels:[{name:'Tem thử',sku:'ABC',price:'0 đ'}],saleA4:kind==='a4'?fixture('paid').saleA4:undefined
   }}})
  })
  await page.route('**/api/print/jobs/test',r=>r.fulfill({json:job}))
  await page.route('**/api/print/jobs',r=>{jobs.push(r.request().postDataJSON());return r.fulfill({json:job})})
  await page.goto(base+'test.html?store-'+kind)
  const dlg=page.locator('dialog.mtl-pv[open]')
  await dlg.waitFor({timeout:12000})
  assert.equal(await dlg.getAttribute('data-kind'),kind)
  assert.equal(jobs.length,0)
  await dlg.locator('[aria-label="Đóng xem trước"]').click()
  // Test harness keeps the parent mounted. Reload starts a fresh preview.
  await page.reload()
  await dlg.waitFor({timeout:12000})
  assert.equal(jobs.length,0)
  assert.equal(await page.evaluate(()=>window.calls||0),0)
  assert.equal(requests.at(-1).kind,kind)
  if(kind==='bill'){
    await dlg.locator('[data-confirm-print]:enabled').waitFor()
    assert.equal(await dlg.locator('.server-bill img').getAttribute('src'),'data:image/png;base64,'+billImage)
  }
  await dlg.locator('[data-confirm-print]').evaluate(b=>{b.click();b.click()})
  await page.locator('.station-message').waitFor({timeout:5000})
  assert.equal(jobs.length,1)
  assert.equal(jobs[0].id,requests.at(-1).id)
  assert.equal(jobs[0].previewKey,'proof')
  assert.equal(await page.evaluate(()=>window.calls||0),0)
  assert.deepEqual(errors,[])
  await page.close()
 }
}
async function verifyHandover(browser,width) {
 const page=await browser.newPage({viewport:{width,height:844}})
 const errors=[],jobs=[]
 page.on('pageerror',e=>errors.push(e.message))
 const model={
  version:2,handover:true,number:'SC-MAU-002',company:'Cửa hàng thử',customer:'Khách mẫu',
  customerPhone:'0900 000 001',issuer:'Kỹ thuật MTL',date:'17/12/2026   ·   14:39',
  status:'CHỜ NHẬN MÁY',paid:false,words:'Chín trăm năm mươi nghìn đồng.',offers:[],
  items:[
   {name:'Máy 1 · Lenovo G40-70',configuration:'KHÁC · Fix lỗi Windows\nSửa xong: 17/12/2026 15:20',
    quantity:'1',unit:'Lần',price:'100.000 đ',total:'100.000 đ',warranty:'Không BH'},
   {name:'Máy 2 · Asus A540L',configuration:'SSD\nSửa xong: 17/12/2026 15:45',
    quantity:'1',unit:'Lần',price:'850.000 đ',total:'850.000 đ',warranty:'Bảo hành 12 tháng'}
  ],
  amounts:[{label:'TỔNG CỘNG',value:'950.000 đ',style:'total'},
   {label:'Đã thu',value:'0 đ',style:'normal'},{label:'Còn phải thu',value:'950.000 đ',style:'due'}]
 }
 const invoice={saleA4:model,company:{name:model.company},invoiceDateUtc:'2026-12-17T07:39:00Z',
   number:model.number,type:'Repair',repairStatus:'AwaitingPickup',expectedReturnAtUtc:'2026-12-22T07:39:00Z',
   issuer:{name:model.issuer},customerName:model.customer,customerPhone:model.customerPhone,notes:'Nội dung riêng',
   discounts:[],lines:[],totalAmount:950000,paidAmount:0,outstandingAmount:950000,
   repairs:model.items.map((i,n)=>({id:String(n),status:'AwaitingPickup',deviceModel:i.name.split(' · ')[1],
     estimatedCost:[100000,850000][n],services:[]}))}
 await page.route('**/api/sales/**',r=>r.fulfill({json:invoice}))
 await page.route(billRoute,r=>r.fulfill({json:{reference:model.number,billPng:[billImage],
   lines:(invoice.saleA4 ? ['PHIẾU BÀN GIAO',model.status,...model.items.flatMap(i=>[i.name,i.configuration,i.warranty]),
     ...model.amounts.flatMap(a=>[a.label,a.value])] : ['Dự kiến trả']).map(text=>({text}))}}))
 await page.route('**/api/auth/csrf',r=>r.fulfill({json:{token:'test'}}))
 await page.route('**/api/print/preview',r=>r.fulfill({json:{previewKey:'test',printer:'A4',
   document:{reference:model.number,copies:1,lines:[],labels:[],saleA4:model}}}))
 await page.route('**/api/print/jobs',r=>{jobs.push(r.request().postDataJSON());return r.abort()})
 const proof=page.locator('dialog.mtl-pv[open] .mtl-pv-paper')
 for(const mode of ['bill','a4','store-a4']){
  await page.goto(base+'test.html?'+mode)
  await proof.waitFor({timeout:12000})
  const text=await proof.textContent()
  for(const part of ['PHIẾU BÀN GIAO','CHỜ NHẬN MÁY','Lenovo G40-70','Fix lỗi Windows','Asus A540L','SSD',
   '12 tháng','950.000 đ','Đã thu','Còn phải thu'])assert(text.includes(part),part)
  assert.doesNotMatch(text,/Dự kiến trả|22\/12\/2026|HÓA ĐƠN BÁN HÀNG|ĐÃ THANH TOÁN|Nội dung riêng/)
  if(mode!=='bill'){
   assert.equal(await proof.locator('.sa-sheet:not(.sa-compact)').count(),1)
   assert.deepEqual(await proof.locator('.sa-signatures b').allTextContents(),['NGƯỜI NHẬN MÁY','NGƯỜI BÀN GIAO'])
  }
  await page.keyboard.press('Escape')
  await page.waitForFunction(()=>window.closedPreviews===1,undefined,{timeout:4000})
  assert.equal(await page.evaluate(()=>window.calls||0),0)
 }
 model.items=Array.from({length:24},(_,i)=>model.items[i%2])
 await page.goto(base+'test.html?a4')
 await proof.waitFor({timeout:12000})
 assert((await proof.locator('.sa-sheet').count())>1)
 assert.equal(await proof.locator('.sa-line').count(),24)
 assert.equal(await proof.locator('.sa-signatures').count(),1)
 assert.equal(await proof.locator('.sa-payment').count(),1)
 for(const title of await proof.locator('.sa-continued b:first-child').allTextContents())
   assert.equal(title,'PHIẾU BÀN GIAO')
 delete invoice.saleA4
 invoice.repairs[0].status='Repairing'
 await page.goto(base+'test.html?bill')
 await proof.waitFor({timeout:12000})
 assert.match(await proof.textContent(),/Dự kiến trả/)
 assert.doesNotMatch(await proof.textContent(),/PHIẾU BÀN GIAO/)
 await page.route(billRoute,r=>r.fulfill({json:{reference:model.number,billPng:['corrupt'],lines:[]}}))
 await page.reload()
 await proof.locator('[role=alert]').waitFor({timeout:5000})
 assert(await page.locator('[data-confirm-print]').isDisabled())
 assert.deepEqual(jobs,[])
 assert.deepEqual(errors,[])
 await page.close()
}
async function verify(engine,width,samples) {
 const browser=await engine.launch(engine===chromium ? {channel:'msedge'} : {})
 try {
 await verifyHandover(browser,width)
 await verifyStation(browser,width)
 await verifyMobileActions(browser)
 const extra = root ? ['five','pc','pcDebt','long10','long12','extra'].filter(k=>fs.existsSync(resolve(root,k+'.json'))) : []
 for (const name of [...(root?samples:['paid','many','bill','repair']),...extra,'gift2','pc10','syntheticLong10']) {
  const page=await browser.newPage({viewport:{width,height:844}})
  const errors=[]
  page.on('pageerror',e=>errors.push(e.message))
  page.on('console',msg=>{if(msg.type()==='error' && name!=='broken')console.log(msg.text().slice(0,160))})
  const bill=name==='bill'
  const sale=fixture(bill||name==='repair'?'paid':name)
  if(name==='repair'){sale.type='Repair';delete sale.saleA4}
  await page.route('**/api/sales/**',route=>{
    assert.equal(new URL(route.request().url()).searchParams.has('printA4'),true)
    return route.fulfill({json:sale})
  })
  if (bill) await page.route(billRoute,r=>r.fulfill({json:{reference:'TEST',lines:[],billPng:[billImage,billImage]}}))
  await page.goto(base+'test.html?'+(bill?'bill':'a4'))
  await confirmPreview(page,name)
  await page.emulateMedia({media:'print'})
  assert.equal(await page.evaluate(()=>window.calls),1)
  if(bill||name==='repair'){
    assert.equal(await page.locator('.sale-a4').count(),0)
    assert.equal(await page.locator('body > .invoice-print-template').count(),1)
    if(bill){
      const printed=page.locator('body > .server-bill img')
      assert.equal(await printed.count(),2)
      assert(await printed.first().isVisible())
      assert.equal(await printed.first().getAttribute('src'),'data:image/png;base64,'+billImage)
      assert.equal(await printed.last().evaluate(img=>getComputedStyle(img).breakBefore),'page')
    }
  }else{
    const rows=page.locator('.sa-pages .sa-line')
    assert.equal(await rows.count(),sale.lines.length)
    assert.equal(await page.locator('.sa-pages .sa-payment').count(),1)
    assert.equal(await page.locator('.sa-pages .sa-signatures').count(),1)
    assert.equal(await page.locator('.sa-pages .sa-signatures').locator('..').locator('.sa-payment').count(),1)
    const items=sale.saleA4.items
    assert.deepEqual(await rows.locator(':scope > div > b').allTextContents(),items.map(x=>x.name))
    assert.deepEqual(await rows.locator('.sa-spec').allTextContents(),items.map(x=>x.configuration).filter(Boolean))
    assert.deepEqual(await rows.locator(':scope > :nth-last-child(3)').allTextContents(),items.map(x=>x.quantity))
    assert.deepEqual(await rows.locator(':scope > :last-child').allTextContents(),items.map(x=>x.total))
    assert.deepEqual(await page.locator('.sa-pages .sa-amount span:last-child').allTextContents(),sale.saleA4.amounts.map(a=>a.value))
    if (await rows.locator('.sa-bh').count()) {
      assert.deepEqual(await rows.locator('.sa-bh').allTextContents(),
        items.map(x=>x.warranty?.replace(/^Bảo hành (\d+(?: (?:ngày|tuần|tháng|năm))?)$/u,'$1')||'—'))
    }
    if (['gift2','pc10','syntheticLong10','five','pc','pcDebt','long10'].includes(name)) {
      assert.equal(await page.locator('.sa-pages .sa-sheet').count(),1,name)
      if (name!=='gift2') {
        assert.equal(await rows.locator('.sa-bh').count(),items.length)
      }
    }
    if (['pc10','gift2','syntheticLong10'].includes(name))
      assert.equal(await page.locator('.sa-pages .sa-contact').textContent(),'Website: www.mytholaptop.vn - Email: admin@abc.vn')
    if (name==='gift'||name==='paid')assert.equal(await page.locator('.sa-pages .sa-sheet:not(.sa-compact)').count(),1)
    if (name==='many'||name==='long12')assert.equal(await page.locator('.sa-pages .sa-sheet').count(),2)
    if (name==='broken')assert.equal(await page.locator('.sa-pages img:visible').count(),0)
    assert.equal((await page.locator('.sa-pages .sa-code b').innerText()).trim(),sale.number)
    assert.equal(await page.locator('.sa-pages .sa-total span:last-child').innerText(),sale.saleA4.amounts.find(a=>a.style==='total').value)
    assert.equal(await page.locator('.sa-pages .sa-code svg').count(),sale.saleA4.bars?1:0)
    const metrics=await page.locator('.sa-pages .sa-sheet').evaluateAll(sheets=>sheets.map(s=>{
      const e=s.querySelector('.sa-end')
      const r=s.querySelector('.sa-content')
      return [s.querySelectorAll('.sa-line').length,Math.round(e.getBoundingClientRect().top-r.getBoundingClientRect().bottom),s.scrollWidth-s.clientWidth]
    }))
    console.log(name,width,JSON.stringify(metrics))
    assert(metrics.every(m=>m[1]>=0&&m[2]<=1))
    if(root&&engine===chromium) {
      await page.pdf({path:resolve(root,'web-'+name+'.pdf'),preferCSSPageSize:true,printBackground:false})
      if(name==='paid') {
        await page.emulateMedia({media:'screen'})
        await page.reload()
        await confirmPreview(page)
        await page.emulateMedia({media:'print'})
        assert.equal(await page.locator('.sa-pages .sa-code b').innerText(),sale.number)
      }
    }
  }
  assert.deepEqual(errors,[])
  await page.close()
 }
 } finally {await browser.close()}
}
try{
 await verify(chromium,1366,['paid','partial','many','gift','refund','broken','missing','bill','repair'])
 await verify(webkit,390,['paid','partial','many','gift','broken','bill','repair'])
} finally {await server.close()}
