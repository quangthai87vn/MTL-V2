import test from 'node:test'
import assert from 'node:assert/strict'
import { allocate, changeSeller, draft, invalidLine, lineCents, localTime, parseCitizenQr,
  parseCitizenText, phoneNumber, suggestions, identityError } from '../src/mobile/tradeInDraft.ts'

const qr='001234567890|123456789|NGUYỄN MINH ANH|01011990|Nữ|Mỹ Tho|01012022'
const data=parseCitizenQr(qr)
test('QR keeps leading zero, skips CMND and supports empty or absent legacy field',()=>{
  assert.equal(data.citizenId,'001234567890')
  for(const replacement of ['|','||'])assert.deepEqual(parseCitizenQr(qr.replace('|123456789|',replacement)),data)
  assert.equal(parseCitizenQr(qr.slice(13)),null)
  assert.equal(parseCitizenQr('https://example.test?num=001234567890'),null)
  assert.equal(parseCitizenQr('001234567890|X|ID|untrusted|Nữ|HN|01012022'),null)
})
test('OCR keeps labelled residence across lines and ignores birthplace',()=>{
  assert.deepEqual(parseCitizenText('Số: 001234567890\nHọ và tên: NGUYỄN MINH ANH\nQuê quán: Hà Nội\nNơi thường trú: Mỹ\nTho\nNgày cấp: 01/01/2022'),data)
  assert.equal(parseCitizenText('Nơi đăng ký khai sinh: Hà Nội').address,undefined)
  assert.equal(parseCitizenText('Nơi cư trú: Mỹ Tho').address,'Mỹ Tho')
})
test('conflicting identity blocks confirmation even after typing, empty back does not erase',()=>{
  const d=draft()
  d.front.readings=[{...data,source:'QR'}]
  d.back.readings=[]
  assert.equal(suggestions(d,'citizenId').value,data.citizenId)
  assert.equal(identityError(d),'')
  d.back.readings=[{source:'QR',citizenId:'003456789012'}]
  d.typed.citizenId=data.citizenId
  assert.ok(identityError(d))
  d.back.readings=[]
  d.typed.fullName='Đã sửa'
  d.profile.fullName='Khác'
  assert.equal(suggestions(d,'fullName').value,'Đã sửa')
  assert.equal(identityError(d),'')
})
test('seller change drops private draft, keeps goods and removes saved faces explicitly',()=>{
  const d=draft()
  d.front={url:'temporary',saved:true,action:'Keep'}
  d.typed=data;d.id='abc';d.confirmed=true;d.pay.bankId='old'
  const next=changeSeller(d,phoneNumber('+84 900 000 000'))
  assert.equal(next.phone,'0900000000')
  assert.equal(next.id,undefined)
  assert.equal(next.front.action,'Delete')
  assert.equal(next.confirmed,false)
  assert.equal(next.front.url,undefined)
  assert.deepEqual(next.typed,{})
  assert.equal(next.pay.bankId,'')
  assert.deepEqual(next.lines,d.lines)
})
test('decimal quantity, midpoint to even, independent rows',()=>{
  const line={...draft().lines[0],productName:'Laptop',unitPrice:5,quantity:'0.001'}
  assert.equal(lineCents(line),0)
  assert.equal(lineCents({...line,quantity:'0.003'}),2)
  assert.equal(invalidLine({...line,quantity:'0'}),true)
  assert.equal(invalidLine({...line,quantity:'0.0001'}),true)
  assert.equal(invalidLine({...line,unitPrice:-1}),true)
  assert.notEqual(line.key,draft().lines[0].key)
})
test('allocation only uses visible active VND sources and real UTC instant',()=>{
  const p={...draft().pay,method:'Split',cash:1500000,cashId:'c',bankId:'b',reference:'ref'}
  const opts={post:true,core:true,identity:false,backdate:false,accounts:[{id:'c',type:'Cash'},{id:'b',type:'Bank'}]}
  const run=(change={},opt={})=>allocate({...p,...change},6500000,{...opts,...opt})
  assert.equal(run().error,'')
  assert.deepEqual(run().payments.map(p=>p.amount),[1500000,5000000])
  assert.equal(localTime(Date.parse(run().payments[0].paidAtUtc)),p.time)
  assert.equal(run({method:'Cash'}).payments[0].reference,undefined)
  assert.deepEqual(run({method:'BankTransfer'}).payments.map(p=>p.amount),[6500000])
  for(const cash of [0,6500000,6500001])assert.ok(run({cash}).error)
  for(const change of [{accounts:[]},{post:false},{core:false}])assert.ok(run({},change).error)
  assert.ok(run({time:'2020-01-01T15:00'}).error)
  assert.ok(allocate(p,0,opts).error)
})

test('customer sync keeps explicit choices separate from suggestions and receipt-only saves',async()=>{
  const {changesFor}=await import('../src/lib/customerProfile.ts')
  const data={address:'Mỹ Tho', citizenId:'001234567890',fullName:'An',phone:'+84 900 000 000'}
  const base={fullName:'Anh',phone:'0900000000'}
  const rows=changesFor(data,base,{fullName:true},{},false)
  assert.deepEqual(rows.filter(x=>x.checked).map(x=>x.key),['fullName'])
  assert.equal(rows.find(x=>x.key==='citizenId').blocked,true)
  assert.equal(rows.some(x=>x.key==='phone'),false)
  assert.deepEqual(changesFor(data,base,{}, {address:true},true).filter(x=>x.checked).map(x=>x.key),['address'])
})
