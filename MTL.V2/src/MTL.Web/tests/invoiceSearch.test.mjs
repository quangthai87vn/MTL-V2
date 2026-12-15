import assert from 'node:assert/strict'
import test from 'node:test'
import { invoiceSearch, withInvoicePeriod } from '../src/lib/invoiceSearch.ts'
import { invoiceListParams, searchTerm } from '../src/mobile/search.ts'

test('invoice dates match the entire local day, including Vietnamese New Year at UTC+7', () => {
  for (const term of ['1/1/2027', '01/01/27', '1-01-2027', '01.01.2027', '2027-01-01']) {
    assert.deepEqual(invoiceSearch(term), {
      term: '', from: '2027-01-01', to: '2027-01-01', label: 'Ngày lập 01/01/2027',
    })
  }
  assert.equal(invoiceSearch('1/1', new Date('2026-12-31T16:59:59Z')).from, '2026-01-01')
  assert.equal(invoiceSearch('1/1', new Date('2026-12-31T17:00:00Z')).from, '2027-01-01')
})

test('month search respects leap years and invalid dates', () => {
  assert.deepEqual(invoiceSearch('2/2024'), {
    term: '', from: '2024-02-01', to: '2024-02-29', label: 'Tháng lập 02/2024',
  })
  assert.equal(invoiceSearch('2026-02').to, '2026-02-28')
  assert.equal(invoiceSearch('12/2026').to, '2026-12-31')
  for (const term of ['31/4/2026', '29/02/2025', '00/11/2026', '13/2026']) {
    assert.ok(invoiceSearch(term).error, term)
  }
})

test('invoice date and existing filters intersect without replacing the search text', () => {
  const parsed = invoiceSearch('  Nguyễn An  12/2026 ')
  const narrowed = withInvoicePeriod(parsed, '2026-12-04', '2026-12-19')
  assert.equal(narrowed.from, '2026-12-04')
  assert.equal(narrowed.to, '2026-12-19')
  assert.equal(narrowed.term, 'Nguyễn An')
  assert.ok(withInvoicePeriod(parsed, '2027-01-01').error)
  assert.equal(withInvoicePeriod(invoiceSearch('Thay pin'), '2025-05-01').from, '2025-05-01')
  assert.equal(invoiceSearch('14/12/2026 Thay pin').term, 'Thay pin')
})

test('product codes, names, prices and phone numbers remain text searches', () => {
  for (const text of ['0900123456', '1.500.000', 'HD20261214-001', 'SC-2026-12-14', 'Laptop 15.6', 'Core i5-1234', '2026']) {
    assert.deepEqual(invoiceSearch(text), {term: text})
  }
})

test('mobile orders use the same invoice date range with type, page and phone', () => {
  const result = invoiceSearch('+84 900 123 456 14/12/2026')
  const params = invoiceListParams({
    ...result, term: searchTerm(result.term), type: 'Repair', page: 2, pageSize: 25, recordView: 'active', sort: 'date', asc: false,
  })
  assert.equal(params.get('search'), '0900123456')
  assert.equal(params.get('type'), 'Repair')
  assert.equal(params.get('from'), '2026-12-14')
  assert.equal(params.get('to'), '2026-12-14')
  assert.equal(params.get('page'), '2')
})
