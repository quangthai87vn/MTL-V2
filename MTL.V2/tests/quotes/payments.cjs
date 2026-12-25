async function browserChecks(ctx,id,saleId,pickups,bank){
  const browser=await chromium.launch({executablePath:process.env.CHROMIUM||undefined,args:['--disable-gpu','--renderer-process-limit=2']})
  const root=path.resolve('src/MTL.Web/dist')
  const context=await browser.newContext({storageState:await ctx.storageState(),serviceWorkers:'block',locale:'vi-VN'})
  const p=await context.newPage()
  const click=(name,scope=p)=>scope.getByRole('button',{name,exact:true}).first().click()
  p.on('dialog',d=>d.accept())
  const errors=[]
  p.on('pageerror',e=>errors.push(e.message))
  p.setDefaultTimeout(15000)
  await p.route('**/*',route=>{
    const u=new URL(route.request().url())
    if(u.origin!==base)return route.abort()
    if(/^\/(api|hubs)\//.test(u.pathname))return route.continue()
    let f=path.join(root,u.pathname)
    if(!fs.existsSync(f)||fs.statSync(f).isDirectory()) f=path.join(root,u.pathname.startsWith('/mobile')?'mobile/index.html':'index.html')
    return route.fulfill({path:f})
  })
  try {
    for(const width of [390,1440]){
      await p.setViewportSize({width,height:width===390?844:940})
      const shot=async name=>{
        await p.waitForTimeout(300)
        await p.screenshot({path:path.join(output,name+'-'+width+'.png')})
        assert.deepEqual(await p.locator('.mtl-pay-dialog:visible,.mtl-balance:visible,.receipt-correction:visible').evaluateAll(ns=>ns.filter(n=>n.scrollWidth>n.clientWidth+2).map(n=>n.className)),[])
      }
      const entry=base+(width===390?'/mobile/#':'')+'/sales?detail='+id
      await p.goto(entry)
      await click('Sửa phiếu')
      {
        await p.getByText('Duyệt 6 bước',{exact:true}).waitFor()
        await shot('phieu')
        await click('Mở',p.locator('.ri-payment-review'))
      }
      const box=p.locator('section.mtl-balance').first()
      await box.scrollIntoViewIfNeeded()
      await shot('thanh-toan')
      await click('Thu thêm',box)
      const dialog=p.locator('.mtl-pay-dialog')
      await click('Thu một phần',dialog)
      await dialog.locator('input').first().fill('500000')
      await click('Kết hợp',dialog)
      await dialog.locator('input').nth(1).fill('200000')
      await dialog.locator('select').selectOption({index:1})
      await shot('thu-them')
      if(width===390) {
        await p.goBack()
        await dialog.waitFor({state:'hidden'})
        assert.ok(await box.isVisible())
      } else await click('Đóng thanh toán')
      await click('Điều chỉnh khoản thu',box)
      await p.locator('.receipt-correction').waitFor()
      await shot('dieu-chinh')
      await click('Đóng thanh toán')
      await click('Về phiếu')
      await click('Điều chỉnh quản trị')
      await p.locator('#revision-title').waitFor()
      await shot('quan-tri')
      // Leave the old modal stack before switching from a repair to a sale.
      await p.goto('about:blank')
      await p.goto(base+(width===390?'/mobile/#':'')+'/sales?detail='+saleId)
      await p.getByRole('button',{name:/^Sửa( phiếu)?$/}).first().click()
      await click('Thanh toán',p.locator('.ri-root'))
      await box.scrollIntoViewIfNeeded()
      await shot('ban-hang')
      if(width===1440) {
        await click('Thu thêm',box)
        await click('Thu đủ',dialog)
        const posted=p.waitForResponse(r=>r.url().endsWith('/collections')&&r.request().method()==='POST')
        await dialog.getByRole('button',{name:/^Xác nhận thu/}).click()
        const response=await posted
        assert.equal(response.status(),200)
        assert.equal((await response.json()).outstandingAmount,0)
        await dialog.waitFor({state:'hidden'})
      }
      await p.goto(base+'/settings')
      await click('Zalo Bot')
      const option=p.getByText('Sửa phiếu và điều chỉnh thanh toán',{exact:true}).first()
      await option.evaluate(el=>el.scrollIntoView({block:'center'}))
      await shot('zalo')
      await p.getByLabel('Mẫu thông báo').selectOption('Edit')
      const preview=p.locator('.staff-bot pre')
      await p.waitForFunction(()=>document.querySelector('.staff-bot pre')?.textContent.includes('ĐÃ CHỈNH SỬA PHIẾU'))
      await preview.scrollIntoViewIfNeeded()
      await shot('mau-zalo')
      console.log(width,'browser OK')
    }
    for(const {id,total,paid} of pickups){
      await p.setViewportSize(total===1000000 ? {width:860,height:1180} : {width:390,height:844})
      await p.goto(base+'/sales?detail='+id)
      await click('Trả máy',p.locator('.bill-preview'))
      const dialog=p.locator('.pickup-box')
      const due=(total-paid).toLocaleString('vi-VN')
      const balance=await dialog.locator('.pickup-balance').innerText()
      assert.ok(balance.includes(due))
      assert.ok((await dialog.innerText()).includes('thu '+due))
      await click('Chuyển khoản',dialog)
      await dialog.locator('select').selectOption(bank.id)
      await p.screenshot({path:path.join(output,'pickup-'+total+'.png')})
      const requestUrl=base+'/api/sales/'+id+'/repairs/deliver'
      const calls=[]
      p.on('request',r=>{if(r.url()===requestUrl) calls.push(r.postDataJSON())})
      const done=p.waitForResponse(r=>r.url()===requestUrl)
      const confirm=dialog.getByRole('button',{name:/^Xác nhận thu tiền và trả/})
      await p.waitForFunction(()=>document.querySelector('.pickup-box .primary-button:enabled'))
      await confirm.evaluate(btn=>{btn.click();btn.click()})
      const response=await done
      assert.equal(response.status(),200,await response.text())
      await dialog.waitFor({state:'hidden'})
      assert.equal(calls.length,1)
      assert.deepEqual(calls[0].payments.map(x=>x.amount),[total-paid])
      await p.reload()
      await p.locator('.bill-preview .bill-next').waitFor()
      assert.equal(await p.locator('.bill-preview').getByRole('button',{name:'Trả máy'}).count(),0)
      console.log('pickup browser OK',total,paid,due)
    }
    assert.deepEqual(errors,[])
  } catch(e){
    console.log((await p.locator('body').innerText()).slice(-700))
    await p.screenshot({path:path.join(dir,'payments-debug.png')})
    throw e
  } finally {await browser.close()}
}
// Uses only the isolated fixture created by run.ps1. No external messages.
const { request, chromium } = require('playwright')
const fs = require('node:fs'), path = require('node:path'), assert = require('node:assert/strict')
const {randomUUID:key} = require('node:crypto')
const base = 'http://127.0.0.1:55833'
const dir = process.env.QUOTE_TEST_OUTPUT
const output = 'artifacts/payments'
fs.mkdirSync(output,{recursive:true})
async function login(name, api) {
  const csrf = async () => (await (await api.get(base+'/api/auth/csrf')).json()).token
  const res = await api.post(base+'/api/auth/login',{headers:{'X-CSRF-TOKEN':await csrf()},data:{
    email:name+'@example.test',password:'Qa!1'+fs.readFileSync(path.join(dir,'pw'),'utf8').trim(),rememberMe:false}})
  assert.ok(res.ok(),name+' '+res.status())
  const token=await csrf()
  return async (route,data,expected,method=data?'POST':'GET',id=key())=>{
    const r=await api.fetch(base+'/api/sales'+route,{method,data,headers:{'X-CSRF-TOKEN':token,'Idempotency-Key':id}})
    if(expected==='raw') return r.status()
    if(expected ? r.status()!==expected : !r.ok())throw Error(route+' '+r.status()+' '+(await r.text()).slice(0,340))
    return r.json().catch(()=>null)
  }
}
function sql(statement){
  const pw=fs.readFileSync(path.join(dir,'pw'),'utf8').trim()
  return require('node:child_process').execFileSync(process.env.QUOTE_PSQL,
    ['-XAt','-v','ON_ERROR_STOP=1','-h','127.0.0.1','-p','55832','-U','mtlqa','-d','quotes_web_test','-c',statement],
    {encoding:'utf8',env:{...process.env,PGPASSWORD:pw}}).trim().replace(/\r\n/g,'\n')
}
async function verifyPrint(ctx,id,name,paid,due,a4=true) {
  const url=base+'/api/print/sales/'+id
  const r=await ctx.get(url+'/bill')
  assert.equal(r.status(),200)
  const bill=await r.json()
  const rows=JSON.stringify(bill.lines)
  console.log(name,rows.slice(-245))
  for(const [label,amount] of [['Đã thu',paid],['Còn phải thu',due]])
    assert.equal(bill.lines.find(x=>x.text===label)?.amount,amount+' đ')
  assert.ok(bill.billPng.length)
  fs.writeFileSync(path.join(output,name+'-80.png'),Buffer.from(bill.billPng[0],'base64'))
  if(!a4)return
  const pdf=await ctx.get(url+'/a4.pdf')
  assert.equal(pdf.status(),200)
  const bytes=await pdf.body()
  fs.writeFileSync(path.join(output,name+'-a4.pdf'),bytes)
  const {getDocument}=await import('../../src/MTL.Web/node_modules/pdfjs-dist/legacy/build/pdf.mjs')
  const task=getDocument({data:new Uint8Array(bytes),verbosity:0})
  try {
    const doc=await task.promise
    const page=await doc.getPage(1)
    const text=(await page.getTextContent()).items.map(x=>x.str).join('').replace(/\s/g,'')
    console.log(name,doc.numPages,'page(s)',text.slice(-220))
    assert.equal(doc.numPages,1)
    assert.ok(text.includes('Đãthu'+paid+'đ'))
    assert.ok(text.includes('Cònphảithu'+due+'đ'))
  } finally {await task.destroy()}
}
async function test(){
  const ctx=await request.newContext()
  const admin=await login('quote',ctx)
  const banks=await admin('/payment-accounts')
  const bank=banks.find(x=>x.bankName==='MBBank')??await admin('/payment-accounts',{name:'MBBank QA',bankName:'MBBank',accountNumber:'00001234',accountHolder:'QA'})
  const service=(await admin('/service-types')).find(x=>x.isActive)
  const yesterday=new Date(Date.now()-86400000).toISOString()
  const now=new Date(Date.now()-5000).toISOString()
  const invoice={type:'Repair',customerName:'Khách kiểm thử',customerPhone:'091'+Math.floor(1000000+Math.random()*8999999),
    invoiceDateUtc:yesterday,settlementMode:'PayLater',payments:[],repairs:[{deviceModel:'Dell Latitude 5420',deviceCondition:'Mất nguồn',
    estimatedCost:2000000,services:[{serviceTypeId:service.id,amount:2000000,warrantyPeriod:'3 tháng'}]}],
    lines:[{productName:'Tai nghe',quantity:1,unitPrice:450000},{productName:'Lót chuột',quantity:1,unitPrice:80000}]}
  const doc=await admin('',invoice)
  const uri='/'+doc.id
  function check(r,paid){
    assert.equal(r.totalAmount,2530000)
    assert.equal(r.paidAmount,paid)
    assert.equal(r.outstandingAmount,2530000-paid)
    assert.equal(r.repairStatus,'Received')
    console.log('Received',r.totalAmount,paid,r.outstandingAmount)
  }
  check(doc,0)
  assert.equal(doc.payments.length,0)
  const body={invoiceVersion:doc.concurrencyToken,expectedBalance:2530000,cash:200000,transfer:300000,
    bankId:bank.id,receivedAtUtc:yesterday,reason:'Ghi nhận tại quầy hôm trước'}
  const collect=uri+'/collections'
  await admin(collect,{...body,bankId:key()},400)
  await admin(collect,{...body,receivedAtUtc:new Date(Date.now()+86400000).toISOString()},400)
  await admin(collect,{...body,reason:''},400)
  check(await admin(uri),0)
  const otherCtx=await request.newContext()
  const other=await login('other',otherCtx)
  const foreign=await other('/payment-accounts',{name:'QA '+key().slice(0,8),bankName:'QA',accountNumber:String(Date.now()),accountHolder:'QA'})
  await admin(collect,{...body,bankId:foreign.id},400)
  await otherCtx.dispose()
  // Close only the bank account for the second part, verifying rollback of cash.
  const lockedBank=await admin('/payment-accounts',{name:'Locked '+key().slice(0,8),bankName:'QA',accountNumber:String(Date.now()),accountHolder:'QA'})
  const lockId=key()
  assert.match(bank.id,/^[0-9a-f-]{36}$/i)
  assert.match(lockedBank.id,/^[0-9a-f-]{36}$/i)
  sql(`insert into "FinancialPeriods" ("CompanyId","Id","Scope","FinancialAccountId","BusinessDate","Status","ConcurrencyToken","CreatedAtUtc","UpdatedAtUtc","IsDeleted")
       select "CompanyId",'${lockId}','FinancialAccount',"Id", ('${yesterday}'::timestamptz at time zone 'Asia/Ho_Chi_Minh')::date,
       'Closed',gen_random_uuid(),now(),now(),false from "PaymentAccounts" where "Id"='${lockedBank.id}'`)
  try {
    await admin(collect,{...body,bankId:lockedBank.id},409)
    check(await admin(uri),0)
    assert.equal((await admin(uri+'/sources')).receipts.length,0)
  } finally { sql(`delete from "FinancialPeriods" where "Id"='${lockId}'`) }
  const nonce=key()
  const results=await Promise.all([nonce,nonce,key()].map(k=>admin(collect,body,'raw','POST',k)))
  console.log('concurrent',results)
  assert.ok([[200,200,409],[409,409,200]].some(row=>row.every((code,i)=>code===results[i])))
  const partial=await admin(uri)
  check(partial,500000)
  const sources=uri+'/sources'
  const src=await admin(sources)
  assert.equal(src.receipts.length,2)
  const cash=src.receipts.find(x=>x.amount===200000)
  const bankReceipt=src.receipts.find(x=>x.amount===300000)
  assert.equal(bankReceipt.financialAccountId,bank.id)
  const change={key:key(),reason:'Kiểm tra lại tiền thu',invoiceVersion:src.invoiceVersion,changes:[
    {paymentId:bankReceipt.id,parts:[{accountId:bank.id,amount:100000}]}]}
  const staffctx=await request.newContext()
  const staff=await login('limited',staffctx)
  await staff(sources,change,403)
  await staff(collect,{...body,invoiceVersion:partial.concurrencyToken,expectedBalance:2030000},403)
  await staff(uri+'/payments',{method:'Cash',amount:1000,paidAtUtc:yesterday},403)
  const revision={token:partial.concurrencyToken,reason:'Bổ sung thông tin',invoiceDate:partial.invoiceDateUtc,expected:partial.expectedReturnAtUtc,stage:'keep',notes:'Kiểm tra'}
  await staff(uri+'/admin-revision',revision,403,'PUT')
  await staffctx.dispose()
  await admin(sources,change)
  await admin(sources,change)
  const edited=await admin(uri)
  check(edited,300000)
  const next=await admin(sources)
  assert.equal(next.receipts.length,2)
  assert.ok(next.receipts.every(x=>Date.parse(x.paidAtUtc)===Date.parse(yesterday)))
  const fixed=await admin(uri+'/admin-revision',{...revision,token:edited.concurrencyToken},200,'PUT')
  check(fixed,300000)
  await verifyPrint(ctx,doc.id,'tiep-nhan','300.000','2.230.000',false)
  const newdoc=await admin('',{...invoice,customerPhone:'092'+invoice.customerPhone.slice(3)})
  assert.match(newdoc.id,/^[0-9a-f-]{36}$/i)
  const revenue=()=>Number(sql(`select coalesce(sum("Amount"),0) from "RevenueEvents" where "SalesInvoiceId"='${newdoc.id}'`))
  const movements=()=>Number(sql('select count(*) from "StockMovements"'))
  const before=movements()
  const url='/'+newdoc.id+'/collections',first=key()
  const mixed={...body,invoiceVersion:newdoc.concurrencyToken}
  check(await admin(url,mixed,200,'POST',first),500000)
  const second=await admin(url,mixed,200,'POST',first)
  check(second,500000)
  const final={invoiceVersion:second.concurrencyToken,expectedBalance:2030000,cash:2030000,transfer:0,receivedAtUtc:now}
  check(await admin(url,final),2530000)
  check(await admin('/'+newdoc.id),2530000)
  assert.equal(revenue(),0)
  assert.equal(movements(),before)
  const ledger=sql(`select (l."EffectiveAtUtc" at time zone 'Asia/Ho_Chi_Minh')::date,
    case when l."FinancialAccountId"='${bank.id}' then 'bank' else 'cash' end, sum(l."SignedAmount")::bigint
    from "FinancialLedgerEntries" l join "PaymentSalesAllocations" a on l."PaymentId"=a."PaymentId"
    where a."SalesInvoiceId"='${newdoc.id}' group by 1,2 order by 1,2`)
  console.log(ledger)
  const day=iso=>new Date(Date.parse(iso)+7*3600000).toISOString().slice(0,10)
  assert.equal(ledger,[day(yesterday)+'|bank|300000',day(yesterday)+'|cash|200000',day(now)+'|cash|2030000'].join('\n'))
  const docPath='/'+newdoc.id
  const repairOrderIds=[newdoc.repairs[0].id]
  await admin(docPath+'/repairs/start',{repairOrderIds,effectiveAtUtc:now})
  const ready=await admin(docPath+'/repairs/complete',{repairOrderIds,effectiveAtUtc:now})
  const pickup={repairOrderIds,payments:[],deliveredAtUtc:new Date().toISOString(),concurrencyToken:ready.concurrencyToken}
  const pickupKey=key()
  for(let i=0;i<2;i++){
    const delivered=await admin(docPath+'/repairs/deliver',pickup,200,'POST',pickupKey)
    assert.equal(delivered.repairStatus,'Delivered')
    assert.equal(delivered.paidAmount,2530000)
    assert.equal(delivered.outstandingAmount,0)
    assert.equal((await admin(docPath+'/sources')).receipts.length,3)
  }
  assert.equal(revenue(),2530000)
  const closed=await admin(docPath)
  const afterDelivery=await admin(docPath+'/admin-revision',{...revision,invoiceDate:closed.invoiceDateUtc,
    expected:closed.expectedReturnAtUtc,token:closed.concurrencyToken,notes:'Đã bàn giao'},200,'PUT')
  assert.equal(afterDelivery.repairStatus,'Delivered')
  assert.equal(afterDelivery.paidAmount,2530000)
  assert.equal(revenue(),2530000)
  await verifyPrint(ctx,newdoc.id,'ban-giao','2.530.000','0')
  const {repairs,...baseSale}=invoice
  const blank=await admin('',{...invoice,lines:[],repairs:[{deviceModel:'Kiểm thử',deviceCondition:'Chờ kiểm tra',estimatedCost:0,services:[]}]})
  assert.equal(blank.totalAmount,0)
  assert.equal(blank.payments.length,0)
  const closePath='/'+blank.id
  await admin(closePath+'/cancel',{reason:'Kiểm thử lưu trữ'})
  await admin(closePath+'/archive',{})
  const archived=await admin(closePath)
  assert.equal(archived.archived,true)
  await admin(closePath+'/collections',{...body,invoiceVersion:archived.concurrencyToken,expectedBalance:0},409)
  await admin(closePath+'/payments',{method:'Cash',amount:1000,paidAtUtc:now},409)
  await admin(closePath+'/repairs/note',{reason:'Ghi chú'},409)
  await admin(closePath+'/admin-revision',{...revision,token:archived.concurrencyToken},409,'PUT')
  const provider=(await admin('/installment-providers')).find(x=>x.isActive)
  const hire={...baseSale,type:'Sale',invoiceDateUtc:now,salesOrderStatus:'Delivered',settlementMode:'Deposit',
    isInstallment:true,installmentProvider:provider.name,installmentPaymentAccountId:bank.id,
    paymentDueDateUtc:new Date(Date.now()+86400000).toISOString(),payments:[{method:'Cash',amount:100000,paidAtUtc:now}]}
  const hireKey=key()
  const installment=await admin('',hire,undefined,'POST',hireKey)
  assert.equal((await admin('',hire,undefined,'POST',hireKey)).id,installment.id)
  const hirePath='/'+installment.id
  assert.equal(installment.paidAmount,100000)
  assert.equal(installment.outstandingAmount,430000)
  await admin(hirePath+'/collections',{...body,invoiceVersion:installment.concurrencyToken,expectedBalance:430000,cash:100000},409)
  await admin(hirePath+'/payments',{method:'Cash',amount:100000,paidAtUtc:now},409)
  assert.equal((await admin(hirePath)).paidAmount,100000)
  await verifyPrint(ctx,installment.id,'tra-gop','100.000','430.000')
  const sale=await admin('',{...baseSale,type:'Sale',salesOrderStatus:'Confirmed',invoiceDateUtc:now})
  assert.equal(sale.totalAmount,530000)
  const wait='/'+sale.id
  const old={method:'Cash',amount:200000,paidAtUtc:now}
  const replayKey=key()
  for(let attempt=0;attempt<2;attempt++) {
    const deposit=await admin(wait+'/payments',old,200,'POST',replayKey)
    assert.equal(deposit.paidAmount,200000)
    assert.equal(deposit.salesOrderStatus,'Confirmed')
  }
  await verifyPrint(ctx,sale.id,'ban-hang','200.000','330.000')
  console.log('HTTP OK, pickup twice, 3 receipts')
  const pickups=[]
  for(const [total,deposit,paid] of [[1000000,300000,400000],[2730000,530000,530000]]) {
    const issue=new Date(Date.now()-180000).toISOString()
    const ticket=await admin('',{...invoice,invoiceDateUtc:issue,lines:[],
      settlementMode:'Deposit',payments:[{method:'Cash',amount:deposit,paidAtUtc:issue}],
      repairs:[{...invoice.repairs[0],estimatedCost:total,services:[{serviceTypeId:service.id,amount:total}]}]})
    assert.equal(ticket.paidAmount,deposit)
    const path='/'+ticket.id
    if(deposit!==paid) {
      const src=await admin(path+'/sources')
      const receipt=src.receipts[0]
      const correction={key:key(),reason:'Đối chiếu tiền cọc tại quầy',invoiceVersion:src.invoiceVersion,
        changes:[{paymentId:receipt.id,parts:[{accountId:receipt.financialAccountId,amount:paid}]}]}
      await admin(path+'/sources',correction)
      await admin(path+'/sources',correction)
      assert.deepEqual((await admin(path+'/sources')).receipts.map(r=>r.amount),[paid])
    }
    const progress={repairOrderIds:ticket.repairs.map(r=>r.id),effectiveAtUtc:new Date(Date.now()-90000).toISOString()}
    await admin(path+'/repairs/start',progress)
    const ready=await admin(path+'/repairs/complete',progress)
    assert.equal(ready.outstandingAmount,total-paid)
    await verifyPrint(ctx,ticket.id,'cho-nhan-'+total,paid.toLocaleString('vi-VN'),(total-paid).toLocaleString('vi-VN'))
    pickups.push({id:ticket.id,total,paid})
  }
  await browserChecks(ctx,doc.id,sale.id,pickups,bank)
  for(const {id,total,paid} of pickups){
    const ticket=await admin('/'+id)
    assert.equal(ticket.repairStatus,'Delivered')
    assert.equal(ticket.paidAmount,total)
    assert.equal(ticket.outstandingAmount,0)
    const {receipts}=await admin('/'+id+'/sources')
    assert.equal(receipts.length,2)
    assert.equal(receipts.find(x=>x.financialAccountId===bank.id).amount,total-paid)
    await verifyPrint(ctx,id,'da-tra-'+total,total.toLocaleString('vi-VN'),'0')
  }
  const collected=await admin(wait)
  assert.equal(collected.paidAmount,530000)
  assert.equal(collected.salesOrderStatus,'Confirmed')
  assert.equal((await admin(wait+'/sources')).receipts.length,2)
  await verifyPrint(ctx,sale.id,'ban-hang-du','530.000','0')
  await ctx.dispose()
}
test().catch(e=>{console.error(e.stack);process.exitCode=1})
