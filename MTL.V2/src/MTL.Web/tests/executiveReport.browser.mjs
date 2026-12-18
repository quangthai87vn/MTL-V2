// Run after npm run build from MTL.Web. Routes serve only the local bundle and synthetic test fixtures.
import {createRequire} from 'node:module'
import path from 'node:path'
import fs from 'node:fs'
import assert from 'node:assert/strict'
import process from 'node:process'
const {chromium,webkit}=createRequire(import.meta.url)('playwright')
const base=path.resolve('dist')
const output=path.resolve('../../artifacts/exec-report')
fs.mkdirSync(output,{recursive:true})
const summary={
  now:'2026-12-18T06:30:00Z',value:12790000,previousValue:11000000,count:3,estimated:0,sales:true,
  bars:[['08h',0,1500000],['09h',1800000,1800000],['10h',9790000,1790000],['11h',0,2100000],['12h',1200000,1200000],['13h',0,700000]].map(([key,delivered,received])=>({key,delivered,received})),
  alerts:['late','long','pickup','due','stock'].map((key,i)=>({key,count:[1,2,1,2,4][i],total:i===3?850000:0})),devices:3,
  finance:{received:9090000,spent:2600000,previousIn:8200000,previousOut:3000000,prior:8000000,debts:2800000,deposits:1500000,unpaid:0,review:0,legacy:false,revenue:12790000,
  funds:[{name:'Tiền mặt',id:'cash',opening:1000000,expected:3190000,change:2190000,review:0}],
  sources:[{key:'cash',label:'Tiền mặt',amount:4790000,count:3},{key:'bank',label:'MBBank',amount:4300000,count:3}]}}
async function run(){
 const browser=process.argv.includes('webkit')?await webkit.launch():await chromium.launch({executablePath:process.env.CHROMIUM})
 try{
 for(const width of [390,320,430,1366]){
 const mobile=width<700
 const p=await browser.newPage({viewport:{width,height:mobile?844:900},serviceWorkers:'block',isMobile:mobile})
 const errors=[],writes=[],submitted=[]
 await p.clock.setFixedTime(new Date('2026-12-18T06:30:00Z'))
 p.setDefaultTimeout(6500)
 p.on('pageerror',e=>{errors.push(e.message); console.log(e.message.slice(0,150))})
 let mode='ok',admin=true,allowed=true
 await p.route('**/*',async r=>{
  const url=new URL(r.request().url()),q=url.searchParams,k=url.pathname
  if(url.host!=='mtl.test')return r.abort()
  if(k==='/api/auth/csrf') return r.fulfill({json:{token:'fixture'}})
  if(r.request().method()==='PUT'&&['/api/reports/assignments/a','/api/reports/trade-units/a'].includes(k)){
    submitted.push([k,r.request().postDataJSON()])
    return r.fulfill({status:204})
  }
  if(r.request().method()!=='GET'){writes.push(k);return r.abort()}
  if(k.startsWith('/api/')){
    let json=[]
    if(k==='/api/auth/me')json={companyId:'co',id:'u',email:'test@example.test',fullName:'MTL Demo',roles:admin?['Administrator']:[],permissions:[...allowed?['reports.read']:[],'sales.read','tradeins.read','products.read','customers.read',...admin?['sales.manage','tradeins.manage']:[]]}
    if(k.endsWith('/executive')){
      if(mode==='slow')await new Promise(done=>setTimeout(done,500))
      if(mode==='error')return r.fulfill({status:500,json:{message:'Kiểm thử lỗi'}})
      const hist=q.get('detail')==='history', cash=q.get('source')==='cash'
      json=q.has('detail')?{count:hist?2:3,size:25,page:1,total:hist?9790000:cash?4790000:4300000,items:(hist?[1790000,8000000]:cash?[1790000,1800000,1200000]:[1500000,2100000,700000]).map((amount,i)=>({id:'id'+i,at:'2026-12-'+(hist&&i?'17':'18')+'T03:00:00Z',number:(hist||cash?'HD-CASH-00':'HD-TEST-00')+(hist?1:i+1),label:hist&&i?'Đặt cọc':'Thanh toán',amount,account:cash||(hist&&!i)?'Tiền mặt':'MBBank',invoiceId:hist?undefined:'a'}))}:mode==='blank'?{...summary,alerts:[],bars:[],finance:null,count:0,value:0}:{...summary,finance:admin?summary.finance:null}
    }
    if(k.endsWith('/assignees'))json=[{id:'kt',fullName:'Kỹ thuật A'}]
    if(k.includes('/reports/panel/')){
      const action={id:'a',revision:null,kind:'unit'}
      const demo={
        trade:{metrics:[['Thu mua',4200000],['Thực chi thu hàng',3500000],['Còn phải trả',700000],['Vốn máy thu còn kho',2100000]],
          title:'Vòng đời máy thu',columns:['Phiếu thu','Hàng thu','Serial','Tình trạng','Giá thu / máy (₫)'],
          rows:[['TH-A','Máy mẫu A','SN-A','Chưa bán',2100000],['TH-B','Máy mẫu B',null,'Chưa liên kết',2100000]],
          actions:[{...action,revision:'1',cost:0},action]},
        staff:{metrics:[],title:'Phân công hiện tại',columns:['Hóa đơn','Thiết bị','Serial','Kỹ thuật viên'],
          rows:[['SC-A','Máy mẫu','SN-001','Chưa phân công']],actions:[{...action,kind:'assign'}]},
        customers:{metrics:[],title:q.has('maintenanceMonths')?'Nhắc bảo dưỡng':'Giao dịch từng khách',
          columns:['Mã khách','Khách hàng','Điện thoại','Đến hạn'],rows:[['KH-01','Khách mẫu','0900000000','18/12/2026']]},
        sales:{metrics:[['Doanh thu đủ vốn',17280000],['Lãi gộp phần đủ giá vốn',3580000],['Doanh thu bị loại',2350000]],
          title:'Xếp hạng lãi gộp',columns:['Mã hàng','Sản phẩm','Đủ vốn (₫)','Lãi gộp (₫)'],rows:[['SP-B','Máy mẫu B',10280000,2080000],['SP-A','Máy mẫu A',7000000,1500000]]},
        inventory:{metrics:[['Giá trị tồn đã xác định',12900000]],title:'Tuổi tồn hiện tại',
          columns:['Nhóm tuổi','Serial','Chưa đủ vốn','Vốn đã biết (₫)'],rows:[['Từ 90 ngày',3,1,12900000]]}
      }[k.split('/').pop()]
      json=demo?{metrics:demo.metrics.map(([label,value])=>({label,value,unit:'₫'})),sheets:[demo]}:{metrics:[],sheets:[]}
    }
    if(k.includes('/products')&&!k.includes('categories'))json={items:[],total:0,totalCount:0,counts:{},page:1,pageSize:100}
    if(k.startsWith('/api/sales')&&!k.includes('account'))json={items:[],total:0,totalCount:0,page:1,pageSize:25,summary:{},paymentAccounts:[],creators:[],technicians:[]}
    if(k.endsWith('/service-types'))json=[]
    if(k.endsWith('/quick-counts'))json={all:0,sale:0,repair:0}
    if(k.endsWith('/summary'))json={invoiceTotalToday:0,collectedToday:0,outstanding:0,activeRepairs:0,readyForReturnRepairs:0}
    return r.fulfill({json})
  }
  const file=path.resolve(base,k==='/mobile/'?'mobile/index.html':k==='/reports'?'index.html':k.slice(1))
  if(!file.startsWith(base+path.sep)||!fs.existsSync(file))return r.abort()
  return r.fulfill({path:file})
 })

 const shot=name=>p.screenshot({path:path.join(output,(process.argv.includes('webkit')?'webkit-':'')+name+'.png')})
 const url='https://mtl.test/'+(mobile?'mobile/#/reports':'reports')
 await p.goto(url)
 try{
 await p.locator('.er-cards button').first().waitFor()
 await p.waitForTimeout(260)
 await shot('report-'+width)
 assert.equal(await p.locator('.er-cards button').count(),4)
 if(mobile) assert.equal(await p.locator('.pwa-tabs a').count(),4)
 const overflow=await p.evaluate(()=>Array.from(document.querySelectorAll('html,.pwa-report-screen,.er,.er-box')).filter(e=>e.scrollWidth>e.clientWidth+2).map(e=>e.className))
 console.log(width,'overflow',overflow)
 assert.deepEqual(overflow,[])
 if(mobile) {
   await p.locator('.er-sources').scrollIntoViewIfNeeded()
   await shot('sources-'+width)
 }
 await p.locator('.er-sources button').last().click()
 await p.locator('.er-item').first().waitFor()
 await shot('source-'+width)
 if(width===1366){
   const dl=p.waitForEvent('download')
   await p.locator('.er-dialog').getByText('Excel',{exact:true}).click()
   await (await dl).saveAs(path.join(output,'bank.xlsx'))
   await p.evaluate(()=>window.print=()=>{window.testPrint=document.querySelector('.report-print-area').textContent})
   await p.locator('.er-dialog').getByText('In / PDF',{exact:true}).click()
   await p.waitForFunction(()=>window.testPrint)
   const printed=await p.evaluate(()=>window.testPrint)
   assert(printed.includes('MBBank')&&printed.includes('4.300.000')&&printed.includes('18/12/2026'))
   console.log('print source and export OK')
 }
 await p.locator('.er-dialog .er-link').first().click()
 await p.locator('.er-sources button').first().click()
 await p.getByText('Các lần thu').first().click()
 await p.locator('.er-dialog .er-dialog').getByText('8.000.000',{exact:false}).first().waitFor()
 await p.waitForTimeout(200)
 await shot('history-'+width)
 await p.locator('.er-dialog .er-dialog .er-link').first().click()
 assert.equal(await p.locator('.er-dialog').count(),1)
 await p.locator('.er-dialog .er-link').first().click()
 for(const [key,title,label] of [['trade','Thu hàng','Vòng đời máy thu'],['sales','Bán hàng','Xếp hạng lãi gộp'],
     ['inventory','Kho hàng','Tuổi tồn hiện tại'],['staff','Nhân viên','Phân công hiện tại'],['customers','Khách hàng','Nhắc bảo dưỡng']]){
   if(mobile)await p.getByLabel('Nhóm báo cáo').selectOption(key)
   else await p.getByRole('button',{name:title,exact:true}).click()
   if(key==='customers')await p.getByLabel('Chu kỳ nhắc bảo dưỡng').selectOption('6')
   await p.locator('.rp-top h3').filter({hasText:label}).waitFor()
   await p.locator('.rp-grid').scrollIntoViewIfNeeded()
   await shot('p2-'+key+'-'+width)
   assert.equal(await p.evaluate(()=>document.documentElement.scrollWidth<=innerWidth+2),true,key+' overflow')
   if(key==='trade'||key==='staff'){
     if(key==='trade') await p.getByLabel('Tìm trong bảng').fill('TH-B')
     await p.getByRole('button',{name:key==='trade'?'Gắn serial':'Phân công',exact:true}).click()
     const box=p.locator('dialog.rp-dialog[open]')
     await box.waitFor()
     if(key==='staff')await box.getByLabel('Kỹ thuật viên').selectOption('kt')
     else {assert.match(await box.innerText(),/TH-B/);await box.getByLabel('Serial trong kho').fill('SN-Demo')}
     await shot('p2-dialog-'+key+'-'+width)
     if(width===390){
       await box.getByText('Lưu thay đổi',{exact:true}).click()
       await box.waitFor({state:'hidden'})
       assert.deepEqual(submitted.at(-1),key==='trade'
         ?['/api/reports/trade-units/a',{revision:null,serial:'SN-Demo',cost:null,remove:false}]
         :['/api/reports/assignments/a',{revision:null,technicianId:'kt'}])
     }else await box.getByText('Hủy',{exact:true}).click()
   }
   if(width===1366&&key==='sales'){
     const dl=p.waitForEvent('download')
     await p.locator('.rp-output').getByText('Excel',{exact:true}).click()
     await (await dl).saveAs(path.join(output,'p2-'+(process.argv.includes('webkit')?'webkit':'chrome')+'.xlsx'))
     await p.locator('.rp-output').getByText('In / PDF',{exact:true}).click()
     await p.waitForFunction(()=>window.testPrint.includes('3.580.000')&&window.testPrint.includes('Xếp hạng lãi gộp'))
   }
   if(key==='customers')assert.equal(await p.locator('.rp-grid a').getAttribute('href'),'tel:0900000000')
 }
 if(mobile)await p.getByLabel('Nhóm báo cáo').selectOption('closing')
 else await p.getByRole('button',{name:'Đối soát',exact:true}).click()
 await p.getByPlaceholder('Thực đếm / sao kê').fill('3140000')
 await p.getByText(/Thiếu 50/).waitFor()
 await shot('closing-'+width)
 await p.getByPlaceholder('Thực đếm / sao kê').fill('3190000')
 await p.getByText('Khớp quỹ').waitFor()
 if(mobile){
   await p.getByLabel('Bộ lọc',{exact:true}).click()
   await p.locator('input[type=date]').first().waitFor()
   assert(await p.getByLabel('Bộ lọc',{exact:true}).evaluate(e=>e.offsetWidth>=38))
 }
 if(width===390){
   admin=false;mode='slow';await p.reload();await p.getByText(/Đang tổng hợp/).first().waitFor()
   await p.locator('.er').waitFor()
   assert.equal(await p.locator('.er-cards button').count(),1)
   assert.equal(await p.locator('option[value=closing]').count(),0)
   mode='error';await p.locator('.er-refresh').click();await p.getByText('Thử lại').first().waitFor()
   mode='blank';await p.getByText('Thử lại').first().click();await p.getByText('Chưa có dữ liệu trong kỳ.').waitFor()
   mode='ok';await p.goto('https://mtl.test/mobile/#/products')
   const field=p.locator('input[type=search]:visible').first()
   await field.fill('TEST-123')
   await p.evaluate(()=>{document.querySelector('.pwa-workspace').style.minHeight='3000px';scrollTo(0,400)})
   await p.waitForTimeout(350)
   await p.getByLabel('Báo cáo',{exact:true}).click()
   await p.locator('.er').waitFor()
   await p.getByLabel('Quay lại',{exact:true}).click()
   await p.waitForTimeout(400)
   assert.equal(await field.inputValue(),'TEST-123')
   assert.equal(await p.evaluate(()=>scrollY),400)
   await p.goto('https://mtl.test/mobile/#/sales')
   await p.locator('.phone-filter-button').click()
   await p.locator('.phone-summary summary').click()
   await p.locator('.phone-summary button').first().click()
   await p.locator('.er').waitFor()
   assert.equal(await p.locator('.phone-filter-sheet[open]').count(),0)
   await p.getByLabel('Quay lại',{exact:true}).click()
   await p.locator('.phone-filter-sheet[open] .phone-summary[open]').waitFor()
   await p.getByLabel('Đóng bộ lọc').click()
   allowed=false;await p.goto(url);await p.reload();await p.waitForTimeout(500)
   assert.equal(await p.locator('.er').count(),0)
   assert.equal(await p.getByLabel('Báo cáo',{exact:true}).count(),0)
 }
 assert.deepEqual(errors,[]);assert.deepEqual(writes,[]);assert.equal(submitted.length,width===390?2:0)
 console.log('OK',width)
 }catch(e){await shot('fail-'+width);console.log(e.message.slice(0,330), (await p.locator('body').innerText()).slice(0,160));process.exitCode=1}
 await p.close()
 }
 }finally{await browser.close()}
}
run().catch(e=>{console.error(e);process.exitCode=1})
