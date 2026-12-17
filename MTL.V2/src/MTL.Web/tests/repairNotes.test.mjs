import test from 'node:test'
import assert from 'node:assert/strict'
import { composeRepairNote, manualRepairNote, repairSummary } from '../src/lib/repairNotes.ts'

const catalog = [{id:'1',name:'KHÁC'}, {id:'2',name:'SSD'}, {id:'3',name:'VỆ SINH'}]
const drafts = [
  {deviceModel:'Lenovo G40-70', services:[{serviceTypeId:'1',notes:'Fix lỗi Windows'}]},
  {deviceModel:'Asus A540L', services:[{serviceTypeId:'2',notes:''}]},
]
const saved = devices => devices.map(({deviceModel,services}) => ({
  deviceModel, services: services.map(s => ({ ...catalog.find(c => c.id === s.serviceTypeId), notes:s.notes })),
}))

test('Repair summary follows changes to the right machine, model, service and description', () => {
  const text = repairSummary(drafts, [], catalog)
  assert.equal(text,'Dịch vụ khác (Fix lỗi Windows) cho Lenovo G40-70 + Dịch vụ SSD cho Asus A540L')
  const changed = [{deviceModel:'Lenovo G40-80',services:[{serviceTypeId:'3',notes:'  Quạt  '}]},drafts[1]]
  assert.equal(repairSummary(changed, [], catalog),
    'Dịch vụ vệ sinh (Quạt) cho Lenovo G40-80 + Dịch vụ SSD cho Asus A540L')
  assert.equal(repairSummary([{...drafts[1],services:[]}], [], catalog), 'Sửa chữa cho Asus A540L')
  assert.equal(repairSummary(drafts, [], undefined, saved(drafts)), text)
})

test('Manual lines survive reload, reordered services, reordered devices and repeated saves exactly once', () => {
  const manual = 'Gọi khách trước khi trả\nGiữ lại ổ cũ'
  const machines = [drafts[0], {...drafts[1], services:[...drafts[1].services,{serviceTypeId:'3',notes:''}]}]
  const summary = repairSummary(machines,[{name:'Chuột'}],catalog)
  const reordered = saved(machines).reverse()
  reordered[0].services.reverse()
  const lines = [{sku:'DICH-VU-SUA-CHUA', productName:'Sửa chữa Asus A540L'}, {productName:'Chuột'}]
  const persisted = composeRepairNote(summary, manual)
  const recovered = manualRepairNote(persisted, reordered, lines)
  assert.equal(recovered, manual)
  assert.equal(composeRepairNote(summary, recovered), persisted)
  assert.equal(manualRepairNote(summary, reordered, lines), '')
  const next = composeRepairNote(repairSummary([drafts[0]],[],catalog), recovered)
  assert.equal(next, 'Dịch vụ khác (Fix lỗi Windows) cho Lenovo G40-70\nGhi thêm · ' + manual)
  assert.equal(manualRepairNote(next,saved([drafts[0]]),[]), manual)
})

test('Identical models with different services stay independent', () => {
  const models = drafts.map(machine => ({...machine, deviceModel:'Dell'}))
  const summary = repairSummary(models,[],catalog)
  assert.equal(summary,'Dịch vụ khác (Fix lỗi Windows) cho Dell + Dịch vụ SSD cho Dell')
  assert.equal(manualRepairNote(summary, saved(models),[]),'')
  assert.equal(repairSummary([models[1]],[],catalog), 'Dịch vụ SSD cho Dell')
})

test('Existing manual text is retained, even when it resembles a generated service description', () => {
  for (const text of ['Dịch vụ SSD cho Asus A540L cần gọi trước', 'Giữ máy qua đêm', 'Dịch vụ SSD cho Dell']) {
    assert.equal(manualRepairNote(text,saved([drafts[1]]),[]),text)
  }
  assert.equal(manualRepairNote('Dịch vụ SSD cho Asus A540L · Gọi trước',saved([drafts[1]]),[]),'Gọi trước')
  assert.equal(manualRepairNote('Dịch vụ SSD cho Asus A540L\nGọi trước',saved([drafts[1]]),[]),'Gọi trước')
})

test('Legacy generated notes and a fallback line from the API are replaced, never appended', () => {
  const original = saved([drafts[1]])
  const lines = [{sku:'DICH-VU-SUA-CHUA',productName:'Sửa chữa Asus A540L'}]
  for (const old of [undefined,'Asus A540L','Sửa (Thay) SSD cho Asus A540L','Sửa chữa Asus A540L','Sửa chữa cho Asus A540L'])
    assert.equal(manualRepairNote(old,original,lines),'')
  assert.equal(manualRepairNote('Dịch vụ SSD cho Asus A540L',[{deviceModel:'Asus A540L',serviceTypes:[catalog[1]]}],[]),'')
})

test('Reload handles reordered product lines and Windows line endings', () => {
  const products = [{name:'Pin'},{name:'Dây sạc'}]
  const text = composeRepairNote(repairSummary(drafts, products, catalog), 'Hẹn khách sáng mai')
  const lines = products.map(p => ({productName:p.name})).reverse()
  assert.equal(manualRepairNote(text.replaceAll('\n','\r\n'),saved(drafts),lines),'Hẹn khách sáng mai')
})
