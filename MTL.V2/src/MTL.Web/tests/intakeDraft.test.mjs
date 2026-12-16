import test from 'node:test'
import assert from 'node:assert/strict'
import { accessoryFields, accessoryText, intakeStock, machineError, requestText, savedPhotos, toggleToken, uploadsFor } from '../src/mobile/intakeDraft.ts'

test('Editing fills only free slots on the right machine, even with two identical models', () => {
  const photos = savedPhotos('ticket', [{machineId:'b',slot:2},{machineId:'a',slot:0},{machineId:'b',slot:0}])
  const devices = ['b','a'].map(id => ({id,key:id,deviceModel:'Dell 5620'}))
  assert.deepEqual(uploadsFor(devices,photos), [])
  photos.b.push({id:'new1'}, {id:'new2'})
  assert.deepEqual(uploadsFor(devices,photos).map(p => [p.id,p.machineId,p.slot]), [['new1','b',1],['new2','b',3]])
  assert.equal(photos.b[0].image,'/api/sales/ticket/intake-photos/b/2')
})

test('Saved accessories preserve absence, explicit none and arbitrary text', () => {
  for (const text of ['', 'Không', 'Sạc, Túi', 'Sạc, Bút', 'Bút, Sạc', 'Túi,bút'])
    assert.equal(accessoryText(accessoryFields(text)), text)
})

test('Product picker distinguishes untracked, unknown and reserved stock', () => {
  const item = {availability:'InStock',status:'Active',trackInventory:true}
  assert.equal(intakeStock({...item,trackInventory:false,stockQuantity:0},1).label,'Còn hàng')
  assert.equal(intakeStock(item,0).label,'Chưa rõ tồn')
  assert.equal(intakeStock({...item,stockQuantity:4,availableQuantity:3},1).label,'Còn 3')
  assert.ok(intakeStock({...item,stockQuantity:4,availableQuantity:3},3).blocked)
  assert.ok(intakeStock({...item,stockQuantity:4,availability:'OutOfStock'},0).blocked)
})

test('Quick choices and handwritten notes coexist. No accessories is exclusive.', () => {
  const issues = toggleToken('Mất nguồn', 'Máy chậm')
  assert.equal(requestText({ issues, customerRequest:'  Kiểm tra khi cắm sạc  ' }), 'Mất nguồn, Máy chậm, Kiểm tra khi cắm sạc')
  const choices = toggleToken('Sạc, Túi', 'Không', 'Không')
  assert.equal(choices, 'Không')
  assert.equal(accessoryText({ accessoryChoices: choices, accessories:'Chuột' }), 'Không')
  assert.equal(accessoryText({ accessories:'' }), '')
  assert.equal(accessoryText({ accessoryChoices:toggleToken(choices, 'Sạc', 'Không'), accessories:'Bút' }), 'Sạc, Bút')
})

test('Identical models retain separate photo slots after deleting the first device', () => {
  const a = { key:'a', deviceModel:'HP' }
  const b = { key:'b', deviceModel:'HP' }
  const photos = { a:[{id:1}], b:[{id:2},{id:3}] }
  assert.deepEqual(uploadsFor([b], photos), uploadsFor([a,b], photos).slice(1))
  assert.deepEqual(uploadsFor([b], photos).map(p => [p.id,p.machineId,p.slot]), [[2,'b',0],[3,'b',1]])
})

test('Validation targets the incomplete machine and allows intake before diagnosis', () => {
  const a = { key:'a', deviceModel:'HP' }
  const date = '2026-12-15'
  assert.equal(machineError([a,{key:'b',deviceModel:'  '}],date,date).key, 'b')
  assert.ok(machineError([a],date,''))
  assert.equal(machineError([a],date,date), undefined)
})
