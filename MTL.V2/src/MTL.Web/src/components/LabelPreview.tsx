import { useState } from 'react'
import { labelBars } from '../lib/labelBars'

type PrintedLabel = { name: string; sku: string; price: string }

// Estimate the printer's two title lines on the nominal 400 × 240 dot label.
// The encoded data and integer bar widths are independent of browser fonts.
function measureLabel(label: PrintedLabel) {
  const ctx = document.createElement('canvas').getContext('2d')
  const value = label.name.replace(/[\r\n\u0085\u2028\u2029]+/gu, ' ').trim()
  if (!ctx) return { lines: [value], priceSize: 26 }
  ctx.font = 'bold 19.92px Arial, sans-serif'
  function take(input: string, width: number) {
    let n = 0
    for (const ch of input) {
      if (ctx!.measureText(input.slice(0, n + ch.length)).width > width) break
      n += ch.length
    }
    if (n < input.length && input[n] !== ' ') {
      const space = input.lastIndexOf(' ', n - 1)
      if (space > 0) n = space
    }
    return input.slice(0, n).trimEnd()
  }
  const first = take(value, 384)
  const rest = value.slice(first.length).trimStart()
  const second = take(rest, 384)
  const last = second.length < rest.length ? take(second, 384 - ctx.measureText('…').width) + '…' : second
  ctx.font = 'bold 31.2px Arial, sans-serif'
  const priceSize = 31.2 * Math.min(1, 388 / Math.max(1, ctx.measureText(label.price).width))
  return { lines: [first, last], priceSize }
}

export function LabelPreview({ labels, copies, catalog = false }: { labels: PrintedLabel[]; copies: number; catalog?: boolean }) {
  const [index, setIndex] = useState(0)
  const count = labels.length * copies
  const current = Math.min(index, count - 1)
  if (!labels.length || !Number.isInteger(copies) || copies < 1 || count > 100)
    return <p role="alert">Số tem phải từ 1 đến 100.</p>
  const label = labels[Math.floor(current / copies)]
  if (!label) return <p role="alert">Không tìm thấy tem cần xem.</p>
  const bars = labelBars(label.sku)
  if (!bars.length) return <p role="alert">Mã sản phẩm không vừa tem 50 × 30 mm.</p>
  const { lines, priceSize } = measureLabel(label)
  return <div style={{width:catalog?'min(100%, 360px)':'50mm',maxWidth:'100%',textAlign:'center'}}>
    <svg viewBox="0 0 400 240" width="100%" role="img" aria-label={label.name + ' · ' + label.price + ' · ' + label.sku}
      style={{background:'#fff',display:'block',width:'100%',height:'auto',maxWidth:'100%',boxShadow:'0 1px 5px #0002'}}
      fontFamily="Arial, sans-serif" fill="#000" textAnchor="middle">
      {lines.map((line,i) => <text key={i} x="200" y={27.6 + i * 24.48} fontWeight="bold" fontSize="19.92">{line}</text>)}
      <text x="200" y="97.2" fontWeight="bold" fontSize={priceSize}>{label.price}</text>
      {bars.map(bar => <rect key={bar.x} x={bar.x} y="115" width={bar.width} height="76" />)}
      <text x="200" y="220.8" fontSize="20.4">mytholaptop.vn</text>
    </svg>
    <div style={{marginTop:10,fontSize:13,color:catalog?'var(--ink)':'#475569',overflowWrap:'anywhere'}} aria-live="polite">
      <div>{label.sku} · {current + 1}/{count} tem</div>
      {count > 1 && <div style={{display:'flex',gap:6,justifyContent:'center',marginTop:6}}>
        <button type="button" className="secondary-button" style={{minHeight:44,padding:'0 10px'}}
          disabled={current === 0} onClick={()=>setIndex(current - 1)}>Trước</button>
        <button type="button" className="secondary-button" style={{minHeight:44,padding:'0 10px'}}
          disabled={current + 1 >= count} onClick={()=>setIndex(current + 1)}>Sau</button>
      </div>}
    </div>
  </div>
}
