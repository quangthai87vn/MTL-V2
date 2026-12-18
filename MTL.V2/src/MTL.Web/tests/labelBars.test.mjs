import assert from 'node:assert/strict'
import test from 'node:test'
import { labelBars } from '../src/lib/labelBars.ts'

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
