import assert from 'node:assert/strict'
import test from 'node:test'
import { matchSaleProduct, scanSearch } from '../src/lib/saleScan.ts'

const hp = { id: 'hp', sku: 'WOO-7201', status: 'Active', availability: 'InStock' }

test('scan keeps Code 128 SKU punctuation and leading zeroes without changing query filters', () => {
  const params = new URLSearchParams(scanSearch('001+&%_#').toString())
  assert.equal(params.get('exactSku'), '001+&%_#')
  assert.equal(params.get('stock'), 'in_stock')
  assert.equal(params.get('status'), 'Active')
  for (const bad of ['', ' ', '1234567890123', 'abc\t', 'máy']) assert.throws(() => scanSearch(bad))
})

test('scan matches only one exact SKU and ignores partial results', () => {
  const similar = { ...hp, id: 'other', sku: 'WOO-72010' }
  assert.equal(matchSaleProduct([similar, hp], hp.sku), hp)
  assert.throws(() => matchSaleProduct([similar], hp.sku))
  assert.throws(() => matchSaleProduct([hp, { ...hp, id: 'other' }], hp.sku))
})

test('scan rejects missing, inactive and unavailable items', () => {
  assert.throws(() => matchSaleProduct([], hp.sku))
  for (const status of ['Draft', 'Inactive', 'Discontinued'])
    assert.throws(() => matchSaleProduct([{ ...hp, status }], hp.sku))
  for (const availability of ['OutOfStock', 'OnBackorder'])
    assert.throws(() => matchSaleProduct([{ ...hp, availability }], hp.sku))
})
