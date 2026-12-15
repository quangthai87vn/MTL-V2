import test from 'node:test'
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { ordersPath, searchTerm } from '../src/mobile/search.ts'
import { dialHref } from '../src/mobile/dial.ts'

test('customer calling preserves leading zero and international prefix, rejects ambiguous numbers', () => {
  assert.equal(dialHref('0900.123.456'), 'tel:0900123456')
  assert.equal(dialHref(' +84 900-123-456 '), 'tel:+84900123456')
  assert.equal(dialHref('(0273) 123 4567'), 'tel:02731234567')
  for (const value of [undefined, null, '', '—', '123', '*123#', '0900123456 / 0900654321', '0900123456 0900654321', '0900123456,123']) {
    assert.equal(dialHref(value), null)
  }
})

test('mobile employee search normalizes phone numbers and preserves invoice and product text', () => {
  assert.equal(searchTerm('+84 900 123 456'), '0900123456')
  assert.equal(searchTerm(' 0900.123.456 '), '0900123456')
  assert.equal(searchTerm(' HD-20261214-001 '), 'HD-20261214-001')
  assert.equal(searchTerm('Máy 15.6 inch'), 'Máy 15.6 inch')
})

test('mobile searches use the active sales list and encode the search separately from filters', () => {
  const params = (term, type, page) => new URL(ordersPath(term, type, page), 'https://example.org')
  const all = params('', '', 1)
  assert.equal(all.pathname, '/api/sales')
  assert.deepEqual(Object.fromEntries(all.searchParams), {
    recordView: 'active', sort: 'date', asc: 'false', page: '1', pageSize: '20',
  })
  const term = 'Mỹ Tho + SSD &type=Sale'
  const repair = params(term, 'Repair', 2)
  assert.equal(repair.searchParams.get('search'), term)
  assert.deepEqual(repair.searchParams.getAll('type'), ['Repair'])
  assert.equal(repair.searchParams.get('page'), '2')
})

test('installed app launches in its own scope and includes square PNG icons', () => {
  const asset = path => readFileSync(new URL('../public' + path, import.meta.url))
  const manifest = JSON.parse(asset('/mobile/manifest.webmanifest'))
  assert.equal(manifest.name, 'MTL TECHNOLOGY')
  assert.equal(manifest.short_name, manifest.name)
  assert.equal(manifest.id, manifest.scope)
  const html = readFileSync(new URL('../mobile/index.html', import.meta.url), 'utf8')
  assert.ok(html.includes('<title>' + manifest.name + '</title>'))
  assert.ok(html.includes('name="apple-mobile-web-app-title" content="' + manifest.name + '"'))
  assert.ok(asset('/mobile/sw.js').toString().includes(manifest.name))
  assert.equal(manifest.scope, '/mobile/')
  assert.equal(manifest.start_url, manifest.scope)
  assert.equal(manifest.display, 'standalone')
  for (const size of [180, 192, 512]) {
    const path = '/mobile/icon-' + size + '.png'
    if (size !== 180) assert.ok(manifest.icons.some(icon => icon.src === path && icon.sizes === size + 'x' + size))
    const png = asset(path)
    assert.equal(png.readUInt32BE(16), size)
    assert.equal(png.readUInt32BE(20), size)
  }
})
