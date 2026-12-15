import test from 'node:test'
import assert from 'node:assert/strict'
import { accessoryText, machineError, requestText, toggleToken, uploadsFor } from '../src/mobile/intakeDraft.ts'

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
