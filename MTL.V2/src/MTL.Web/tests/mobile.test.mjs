import test from 'node:test'
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { invoiceAction } from '../src/mobile/invoiceAction.ts'
import { invoiceListParams, searchTerm } from '../src/mobile/search.ts'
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
  const params = (term, type, page) => invoiceListParams({
    term, type, page, pageSize: 25, recordView: 'active', sort: 'date', asc: false,
  })
  const all = params('', '', 1)
  assert.deepEqual(Object.fromEntries(all), {
    recordView: 'active', sort: 'date', asc: 'false', page: '1', pageSize: '25',
  })
  const term = 'Mỹ Tho + SSD &type=Sale'
  const repair = params(term, 'Repair', 2)
  assert.equal(repair.get('search'), term)
  assert.deepEqual(repair.getAll('type'), ['Repair'])
  assert.equal(repair.get('page'), '2')
})

test('installed app launches in its own scope and includes square PNG icons', () => {
  const asset = path => readFileSync(new URL('../public' + path, import.meta.url))
  const manifest = JSON.parse(asset('/mobile/manifest.webmanifest'))
  assert.equal(manifest.name, 'MTL TECHNOLOGY')
  assert.equal(manifest.short_name, manifest.name)
  assert.equal(manifest.id, '/mobile/')
  const html = readFileSync(new URL('../mobile/index.html', import.meta.url), 'utf8')
  assert.ok(html.includes('<title>' + manifest.name + '</title>'))
  assert.ok(html.includes('name="apple-mobile-web-app-title" content="' + manifest.name + '"'))
  assert.ok(asset('/mobile/sw.js').toString().includes(manifest.name))
  assert.equal(manifest.scope, '/')
  assert.equal(manifest.start_url, '/sales')
  for (const entry of ['../index.html','../mobile/index.html']) {
    const text = readFileSync(new URL(entry, import.meta.url), 'utf8')
    assert.match(text, /rel="manifest" href="\/mobile\/manifest.webmanifest"/)
    assert.ok(text.includes('viewport-fit=cover'))
  }
  assert.equal(manifest.display, 'standalone')
  for (const size of [180, 192, 512]) {
    const path = '/mobile/icon-' + size + '.png'
    if (size !== 180) assert.ok(manifest.icons.some(icon => icon.src === path && icon.sizes === size + 'x' + size))
    const png = asset(path)
    assert.equal(png.readUInt32BE(16), size)
    assert.equal(png.readUInt32BE(20), size)
  }
})

test('quick preview respects edit and delivery permissions and only collects delivered debts', () => {
  const sale = { type: 'Sale', salesOrderStatus: 'Delivered', outstandingAmount: 100000 }
  const repair = { type: 'Repair', repairWorkflowEnabled: true, repairStatus: 'AwaitingPickup', repairDeviceCount: 1, repairPendingCount: 0 }
  assert.equal(invoiceAction(sale, {}).mode, 'details')
  assert.equal(invoiceAction(sale, {edit: true}).mode, 'collect')
  assert.equal(invoiceAction({...sale, outstandingAmount: 0}, {edit: true}).mode, 'details')
  assert.equal(invoiceAction({...sale, salesOrderStatus: 'Cancelled'}, {edit: true}).mode, 'details')
  assert.equal(invoiceAction(repair, {edit: true, waiting: true}).mode, 'details')
  assert.equal(invoiceAction(repair, {pickup: true}).mode, 'pickup')
  assert.equal(invoiceAction({...repair, repairWorkflowEnabled: false}, {pickup: true, edit: true}).mode, 'details')
  assert.equal(invoiceAction(repair, {pickup: true, archived: true}).mode, 'details')
  assert.equal(invoiceAction({...repair, repairStatus: 'Received'}, {edit: true}).label, 'Bắt đầu sửa')
  assert.equal(invoiceAction({...repair, repairStatus: 'Repairing'}, {edit: true}).label, 'Sửa xong')
  assert.equal(invoiceAction({...repair, repairDeviceCount: 2, repairPendingCount: 1}, {edit: true, waiting: true}).label, 'Tiến độ')
})

import { destination } from '../src/mobile/routes.ts'
import { runInNewContext } from 'node:vm'

test('internal destinations only, preserve invoice, quotation and Zalo intents', () => {
  const id='ab123456-1234-abcd-efab-000000000001'
  for (const url of ['/sales','/reports','/customers','/products','/trade-ins','/sales?invoice=SC20261225-003',
    '/sales?detail='+id,'/sales?invoice='+id,'/sales/quotes?new=1','/sales/quotes?customer='+id,
    '/sales/quotes?id='+id,'/sales?voice=new','/sales?voice='+id]) {
    assert.equal(destination(url,true),url)
    assert.equal(destination(url),url)
  }
  for (const url of ['https://outside.test','//outside.test','/sales?next=https://outside.test',
    '/sales?voice=bad','/sales?detail=%2F%2Fevil','/sales/../evil','javascript:alert(1)','/unknown'])
    assert.equal(destination(url,true),'/sales')
  assert.equal(destination('/settings',true),'/sales')
  assert.equal(destination('/sales/quotes?new=0&customer=bad',true),'/sales/quotes')
  assert.equal(destination('//outside.test'),'/')
})

test('worker only catches an internal document navigation, never replay or cache',async () => {
  let handler, response
  const connectivity = {onLine:false}
  const origin='https://mtl.test'
  runInNewContext(readFileSync(new URL('../public/mobile/sw.js', import.meta.url),'utf8'), {
    self:{ location:{origin},navigator:connectivity,addEventListener:(event,cb)=>{if(event==='fetch')handler=cb} },
    URL,Response
  })
  function dispatch(path,options) {
    response=null
    handler({request:{mode:'navigate',method:'GET',url:new URL(path,origin).href,...options},respondWith:r=>response=r})
    return response
  }
  for (const url of ['/api/sales','/api/woo-progress','/mobile/icon-512.png','/assets/foo.js','https://outside.test/sales'])
    assert.equal(dispatch(url),null)
  assert.equal(dispatch('/sales',{method:'POST'}),null)
  assert.equal(dispatch('/sales',{mode:'cors'}),null)
  for (const url of ['/mobile/','/mobile/index.html','/sales?detail=123','/sales/quotes']) {
    connectivity.onLine=true
    assert.equal(dispatch(url),null)
    connectivity.onLine=false
    const r=await dispatch(url)
    assert.equal(r.headers.get('Cache-Control'),'no-store')
    assert.match(await r.text(),/Không có kết nối/)
  }
})
