import test from 'node:test'
import assert from 'node:assert/strict'
import { printContact } from '../src/components/printContact.ts'

test('contact line uses the configured company and prints both labels once', () => {
  assert.equal(printContact('https://mytholaptop.vn/', ' admin@abc.vn '),
    'Website: www.mytholaptop.vn - Email: admin@abc.vn')
  assert.equal(printContact('www.mytholaptop.vn', null), 'Website: www.mytholaptop.vn')
  assert.equal(printContact('', 'abc@xyz.vn'), 'Email: abc@xyz.vn')
  assert.equal(printContact(null, undefined), '')
  assert.equal(printContact('https://shop.example.org/path/', ''), 'Website: shop.example.org/path')
})
