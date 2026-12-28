// Build MTL.Web first and set MTL_BILL_TEST_OUTPUT when running RepairHandoverPrintTests.
// This browser test intercepts every request. No production data, payments or AI calls.
import {createRequire} from 'node:module'
import fs from 'node:fs'
import path from 'node:path'
import process from 'node:process'
import assert from 'node:assert/strict'
const {chromium}=createRequire(import.meta.url)('playwright')
const out=path.resolve('../../artifacts/text-intake-ui')
const bills=path.resolve(process.env.MTL_BILL_TEST_OUTPUT || '../../artifacts/bills')
fs.mkdirSync(out,{recursive:true})
const browser=await chromium.launch({executablePath:process.env.CHROMIUM})
const now=new Date().toISOString()
const id='99000000-0000-4000-9000-000000000001'
const number='SC20261217-001'
const customer={id:'c',code:'KH001',phone:'0900001029',fullName:'Khách kiểm thử',totalSpent:0,invoiceCount:0}
const machine={id:'m1',deviceModel:'HP 450 G5',receivedAtUtc:now,serialNumber:'TEST-123',accessories:'Sạc',status:'AwaitingPickup',estimatedCost:600000,services:[],serviceTypes:[],statusHistory:[],customerRequest:'Thay bàn phím'}
const row={id,number,type:'Repair',status:'PartiallyPaid',paymentStatus:'PartiallyPaid',createdByName:'Nhân viên',
 customerName:'Chờ bổ sung SĐT',customerPhone:null,customerId:null,customerInvoiceCount:0,
 repairStatus:'AwaitingPickup',repairWorkflowEnabled:true,repairReadyCount:1,repairPendingCount:0,repairDeviceModel:machine.deviceModel,
 repair:machine,repairs:[machine],machines:[{model:machine.deviceModel,status:machine.status,services:[]}],
 invoiceDateUtc:now,totalAmount:600000,paidAmount:150000,receivedAmount:150000,outstandingAmount:450000,scheduledAmount:0,
 subtotal:600000,discountAmount:0,payments:[],lines:[],serviceTypes:[],discounts:[],issuer:{name:'Nhân viên'},company:{name:'MTL'},concurrencyToken:'original'}
try{
 for (const width of [1366,390,860]){
  const mobile=width===390
  const p=await browser.newPage({viewport:{width,height:mobile?844:940},serviceWorkers:'block',isMobile:mobile,hasTouch:width<1000})
  p.setDefaultTimeout(5500)
  const errors=[],writes=[],codes=[]
  const created=[]
  let invoice={...row}
  p.on('console',m=>{if(m.type()==='error'&&!m.text().startsWith('Failed to load resource'))console.log(m.text().slice(0,380))})
  p.on('pageerror',e=>{errors.push(e.message); console.log(e.message.slice(0,180))})
  await p.route('**/*',async r=>{
    const req=r.request(),url=new URL(req.url()),k=url.pathname
    if(url.hostname!=='mtl.test')return r.abort()
    if(!k.startsWith('/api/')){
      const file=path.resolve('dist',k==='/mobile/'?'mobile/index.html':['/sales','/settings'].includes(k)?'index.html':k.slice(1))
      if(!file.startsWith(path.resolve('dist')+path.sep)||!fs.existsSync(file))return r.abort()
      return r.fulfill({path:file})
    }
    let json=[]
    if(k==='/api/auth/me')json={id:'u',companyId:'co',email:'demo@example.test',fullName:'Nhân viên thử',roles:['Administrator'],
      permissions:['settings.manage','sales.read','sales.manage','customers.read','customers.manage','tradeins.read','products.read','inventory.manage','sales.orders.deliver','repair.orders.deliver']}
    if(k==='/api/auth/csrf')json={token:'fixture'}
    if(k==='/api/settings/invoice')json={defaultRepairTurnaroundDays:5,defaultWarrantyMonths:3}
    if(k==='/api/sales')json={items:[invoice],total:1,totalCount:1,page:1,pageSize:25,summary:{}}
    if(k==='/api/sales/filter-options')json={paymentAccounts:[],creators:[],technicians:[]}
    if(k==='/api/sales/quick-counts')json={all:1,repair:1,pickup:1,'missing-phone':1}
    if(k==='/api/sales/summary')json={invoiceTotalToday:600000}
    if(k==='/api/sales/'+id)json=invoice
    if(k==='/api/sales' && req.method()==='POST'){
      const saved=req.postDataJSON()
      created.push({saved,key:req.headers()['idempotency-key']})
      json={...invoice,...saved,id,number:saved.type==='Repair'?number:'HD20261217-002'}
    }
    // A rolling upgrade can still serve old feature flags. Do not offer retired inputs.
    if(k==='/api/voice')json={pwa:true,zaloText:true,zaloVoice:true,hasKey:true,directPrint:true,linked:'Active'}
    if(k==='/api/voice/settings')json={options:{pwa:true,zaloText:true,directPrint:true,phoneOcr:true,zaloVoice:true,budget:5,perMillionIn:.1,perMillionOut:.5,extract:'gpt-6-luna'},usage:[],links:[],hasKey:true,hasSavedKey:true,spent:0}
    if(k==='/api/customers/search')json={items:[customer],total:1}
    if(k==='/api/print/lookup'){
      const code=url.searchParams.get('code')
      codes.push(code)
      if(code==='OFFLINE')return r.abort()
      json={invoiceId:code===number||code==='R:0000000001'?id:null,ambiguous:code==='AMB',product:code==='SKU'}
    }
    if(req.method()!=='GET'&&k!=='/api/customers/search'){
      writes.push(k)
      if(k==='/api/sales/'+id+'/contact'){
        assert.equal(req.method(),'PATCH')
        const input=req.postDataJSON()
        assert.equal(input.customerId,customer.id)
        assert.equal(input.token,'original')
        invoice={...invoice,customerId:customer.id,customerName:customer.fullName,customerPhone:customer.phone,concurrencyToken:'new'}
        json=invoice
      }
    }
    return r.fulfill({json})
  })
  const url='https://mtl.test/'+(mobile?'mobile/#/sales':'sales')
  const button=name=>p.getByRole('button',{name,exact:true}).first()
  const shot=async name=>{
    await p.waitForTimeout(200)
    assert(await p.evaluate(()=>document.documentElement.scrollWidth<=innerWidth+2),'horizontal overflow '+width+' '+name)
    await p.screenshot({path:path.join(out,width+'-'+name+'.png')})
  }
  try{
    await p.goto(url)
    await button('Quét bill').waitFor()
    if(mobile)assert.equal(await p.locator('.pwa-tabs a').count(),4)
    await shot('list')
    if(!mobile){
      const matched=p.waitForRequest(req=>req.url().includes('/api/sales?') && req.url().includes('quick=missing-phone'))
      await p.getByLabel('Trạng thái khác').selectOption('missing-phone')
      await matched
      await shot('filter')
    }
    const open=async()=>{await button('Quét bill').click();await p.locator('dialog.sale-scanner').waitFor()}
    if(width===1366){
      const files=fs.readdirSync(bills).filter(f=>f.endsWith('.png'))
      assert.equal(files.length,8)
      for(const name of files){
        await open()
        const count=codes.length
        await p.locator('.sale-scanner input[type=file]').setInputFiles(path.join(bills,name))
        await p.waitForFunction(()=>!document.querySelector('dialog.sale-scanner[open]'))
        assert.equal(codes.length,count+1)
        assert.equal(codes.at(-1),name.split(/-(?:store|browser)-/)[1].slice(0,-4))
        console.log('Code 128 OK',name)
        await p.reload()
      }
    }
    const enter=async code=>{
      await open()
      const field=p.getByLabel('Mã phiếu',{exact:true})
      await field.fill(code)
      await field.press('Enter')
    }
    if(mobile){
      // Real decoder on a looping video frame, without permission to use the host's webcam.
      const frame=fs.readFileSync(path.join(bills,'intake-browser-'+number+'.png')).toString('base64')
      await p.evaluate(async data=>{
        const img=new Image()
        img.src='data:image/png;base64,'+data
        await img.decode()
        const source=document.createElement('canvas')
        source.width=img.width;source.height=360
        const context=source.getContext('2d')
        navigator.mediaDevices.getUserMedia=async constraints=>{
          if(constraints.video.facingMode.ideal!=='environment')throw Error('rear')
          const stream=source.captureStream(12)
          const timer=setInterval(()=>{
            if(!stream.active){
              clearInterval(timer);document.body.dataset.stopped='yes'
            }else context.drawImage(img,0,360-img.height-55)
          },50)
          return stream
        }
      },frame)
      await open()
      await button('Dùng camera').click()
      await button('Bổ sung SĐT').waitFor()
      await p.waitForFunction(()=>document.body.dataset.stopped==='yes')
      assert.deepEqual(codes,[number])
      assert(!writes.some(k=>k.startsWith('/api/sales')))
      console.log('Camera frame, one lookup and stream stopped OK')
      await p.reload()
    }
    if(width===1366){
      for(const [value,error] of [['AMB','khớp nhiều'],['X','Không tìm thấy'],['SKU','mã sản phẩm'],['OFFLINE','kiểm tra kết nối'],['https://example.test/','không hợp lệ']]){
        await enter(value)
        await p.locator('.bill-missing[role=alert]').filter({hasText:error}).waitFor()
      }
      assert(!codes.some(value=>value.includes('://')))
      invoice={...row,status:'Cancelled',repairStatus:'Cancelled'}
      await enter(number)
      await p.locator('.bill-missing[role=alert]').filter({hasText:'đã hủy'}).waitFor()
      invoice={...row,repairs:[machine,{...machine,id:'m2',serialNumber:'TEST-2'}]}
      await enter('R:0000000001')
      await p.locator('.pickup-box fieldset input[type=checkbox]').first().waitFor()
      assert.equal(await p.locator('.pickup-box fieldset input:checked').count(),0)
      await p.locator('.pickup-box fieldset input[type=checkbox]').first().check()
      await shot('multi')
      invoice={...row}
      await p.reload()
    }
    await open()
    await shot('scan')
    const input=p.getByLabel('Mã phiếu',{exact:true})
    await input.fill(number);await input.press('Enter')
    await button('Bổ sung SĐT').waitFor()
    await shot('pickup')
    assert(!writes.some(x=>x.includes('/sales/')))
    await button('Bổ sung SĐT').click()
    await p.locator('.bill-dialog [role=combobox]').fill(customer.phone)
    assert.equal(await button('Quét SĐT từ ảnh').count(),0)
    await p.locator('.bill-dialog [role=option]').first().click()
    await shot('contact')
    await button('Lưu liên hệ').click()
    await p.getByText(customer.fullName,{exact:true}).first().waitFor()
    assert.deepEqual(writes.filter(k=>k.startsWith('/api/sales/')),['/api/sales/'+id+'/contact'])
    for(const repair of [true,false]){
      await p.reload()
      if(mobile){await button('Tạo nhanh').click();assert.equal(await p.getByText(/giọng nói|ghi âm/i).count(),0);await button(repair?'Tiếp nhận sửa chữa':'Lập hóa đơn bán hàng').click()}
      else await p.locator('button.primary-button').filter({hasText:repair?'Sửa chữa':'Bán hàng'}).first().click()
      const defer=p.locator('.bill-later input[type=checkbox]').first()
      await defer.waitFor()
      assert(!await defer.isChecked())
      assert.equal(await button('Quét SĐT từ ảnh').count(),0)
      if(repair){
        await button('Điền phiếu từ văn bản').click()
        await p.locator('.voice-box textarea').fill('Dell 5490 mất nguồn, có sạc')
        await p.getByText('Liên kết nhân viên Zalo').waitFor()
        assert.equal(await p.locator('.voice-box audio,.voice-box input[type=file]').count(),0)
        assert.equal(await p.getByText(/giọng nói|ghi âm|micro|nhận thoại/i).count(),0)
        await shot('text')
        await button('Quay lại nhập tay').click()
      }
      await defer.check()
      assert((await defer.boundingBox()).width<=26,'checkbox should fit its label')
      await shot(repair?'intake':'sale')
      await p.locator('.ri-foot').getByRole('button',{name:'Tiếp tục'}).first().click()
      if(repair){
        await p.locator('#ri-model').fill('HP 450 G5')
        await p.locator('#ri-request').fill('Thay bàn phím')
      }else{
        await button('Dịch vụ nhập tay').click()
        await p.getByLabel('Tên dịch vụ',{exact:true}).fill('Vệ sinh')
        await p.getByLabel('Đơn giá',{exact:true}).fill('100000')
        await button('Xong').click()
      }
      for(let i=0;i<(repair?5:2);i++){
        if(await button('Chỉ lưu').isVisible())break
        await p.locator('.ri-foot .ri-primary:visible').first().click()
      }
      await button('Chỉ lưu').waitFor()
      assert(await button('Lưu & in phiếu').isEnabled())
      await shot(repair?'review-intake':'review-sale')
      const sent=p.waitForRequest(req=>req.method()==='POST'&&req.url().endsWith('/api/sales'))
      await button('Chỉ lưu').click()
      await sent
      await p.waitForTimeout(150)
      const {saved,key}=created.at(-1)
      assert(key && saved.deferContact && !saved.customerId && !saved.customerPhone && !saved.customerEmail)
      assert.equal(saved.type,repair?'Repair':'Sale')
    }
    if(!mobile){
      await p.goto('https://mtl.test/settings')
      await p.getByText('MTL AI Assistant',{exact:true}).first().click()
      await p.getByText('Tiếp nhận từ văn bản',{exact:true}).waitFor()
      await p.getByText('Nhận văn bản từ Zalo',{exact:true}).waitFor()
      assert.equal(await p.locator('.voice-settings input[type=file],.voice-settings audio').count(),0)
      assert.equal(await p.getByText(/giọng nói|ghi âm|micro|nhận thoại|viết tay|chép lời/i).count(),0)
      await shot('settings')
    }
    assert(!writes.some(k=>['/api/sales/phone-ocr','/api/voice/speech','/api/voice/test'].includes(k)))
    assert.deepEqual(errors,[])
    console.log('OK',width)
  }catch(e){
    console.log(width,(await p.locator('body').innerText()).slice(-1000))
    await p.screenshot({path:path.join(out,width+'-error.png')})
    throw e
  }finally{await p.close()}
 }
}finally{await browser.close()}
