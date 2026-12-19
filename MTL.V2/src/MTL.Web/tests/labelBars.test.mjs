import assert from 'node:assert/strict'
import test from 'node:test'
import { labelBars } from '../src/lib/labelBars.ts'
import { matchSaleProduct, scanSearch } from '../src/lib/saleScan.ts'
import zxing from '@zxing/library'

test('a short Woo label decodes to one exact sellable product', () => {
  const sku = 'WOO-12345'
  const { BinaryBitmap, RGBLuminanceSource, HybridBinarizer, Code128Reader } = zxing
  const pixels = new Uint8ClampedArray(400 * 240).fill(255)
  for (const { x, width } of labelBars(sku)) {
    for (let y = 115; y < 191; y++) pixels.fill(0, y * 400 + x, y * 400 + x + width)
  }
  const image = new BinaryBitmap(new HybridBinarizer(new RGBLuminanceSource(pixels, 400, 240)))
  const code = new Code128Reader().decode(image).getText()
  const product = { sku, status: 'Active', availability: 'InStock' }
  assert.equal(scanSearch(code).get('exactSku'), sku)
  assert.equal(matchSaleProduct([product], code), product)
  assert.deepEqual(labelBars('MTL-AUTO-' + 'a'.repeat(32)), [])
})

test('label preview preserves the Windows Code 128 B pattern, checksum and quiet zones', () => {
  const vectors = [
    ['MTL-123', '2112141131232133111321311221321232212232112211321121332331112'],
    ['R:ABC010FF41', '2112142311313212211113231311231313211231221232211231221323111323112212311232211131232331112'],
    ['012345678901', '2112141231221232212232112211322212312132122231123121313112223211221231221232211133212331112']
  ]
  for (const [sku, expected] of vectors) {
    const bars = labelBars(sku)
    const unit = Math.min(...bars.map(bar => bar.width))
    assert(unit === 2 || unit === 3)
    assert(bars[0].x >= 10 * unit)
    const last = bars.at(-1)
    assert(400 - last.x - last.width >= 10 * unit)
    const pattern = bars.map(({x,width}, i) => String(width / unit)
      + (i + 1 < bars.length ? String((bars[i + 1].x - x - width) / unit) : '')).join('')
    assert.equal(pattern, expected)
  }
})

test('label preview never silently trims, truncates or substitutes invalid SKUs', () => {
  for (const sku of [null, undefined, '', '  ', 'MTL-123456789', 'Mỹ Tho', 'A\n', '\u007f']) assert.deepEqual(labelBars(sku), [])
  assert.notDeepEqual(labelBars('SKU '), labelBars('SKU'))
})
