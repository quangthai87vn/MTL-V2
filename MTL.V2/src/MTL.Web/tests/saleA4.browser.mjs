import { createServer } from 'vite'
import { createRequire } from 'node:module'
import { resolve } from 'node:path'
import fs from 'node:fs'
import assert from 'node:assert/strict'

// Run from MTL.Web with Playwright installed on the test machine. Local fixtures only.
const {chromium,webkit}=createRequire(import.meta.url)('playwright')
// Optional second argument is a directory of synthetic JSON API responses for PDF proofs.
const root=process.argv[2] && resolve(process.argv[2])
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
      website:'mytholaptop.vn',phone:'Kinh doanh 0907 077 226 · Kỹ thuật 0918 738 281',items,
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
import {readProductCode} from './lib/readProductCode'
import './styles.css'
import './flat.css'
import './appearance.css'
import './mobile/mobile.css'
import './mobile/workspace.css'
import './mobile/phone.css'
window.readProductCode=readProductCode
window.print=()=>{window.calls=(window.calls||0)+1}
createRoot(document.getElementById('root')).render(React.createElement(QueryClientProvider,{client:new QueryClient()},React.createElement(InvoicePrintDialog,{invoiceId:'test',autoPrintMode:location.search.slice(1),onClose:()=>{}})))
`}
}]})
await server.listen()
const base=server.resolvedUrls.local[0]
async function verify(engine,width,samples) {
 const browser=await engine.launch(engine===chromium ? {channel:'msedge'} : {})
 try {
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
    assert.equal(new URL(route.request().url()).searchParams.has('printA4'),!bill)
    return route.fulfill({json:sale})
  })
  await page.goto(base+'test.html?'+(bill?'bill':'a4'))
  await page.waitForFunction(()=>window.calls,undefined,{timeout:12000})
  await page.emulateMedia({media:'print'})
  assert.equal(await page.evaluate(()=>window.calls),1)
  if(bill||name==='repair'){
    assert.equal(await page.locator('.sale-a4').count(),0)
    assert.equal(await page.locator('.invoice-print-template').count(),1)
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
        await page.waitForFunction(()=>window.calls)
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
