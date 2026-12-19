import { Copy } from 'lucide-react'
import { useState } from 'react'

export function WooNotice({ text }: { text: string }) {
  const [copyStatus, setCopyStatus] = useState('')
  const [summary, first, ...rest] = text.split('\n')
  async function copy() {
    try {
      await navigator.clipboard.writeText(text)
      setCopyStatus('Đã sao chép')
    } catch {
      setCopyStatus('Hãy chọn và sao chép nội dung thủ công.')
    }
  }

  return <div className="woo-notice">
    <div>{summary}</div>
    {first && <div className="woo-issue">{first}</div>}
    {rest.length > 0 && <details>
      <summary>Xem thêm {rest.length} lỗi</summary>
      {rest.map((item, index) => <div key={index} className="woo-issue">{item}</div>)}
    </details>}
    <button className="woo-copy" type="button" onClick={() => void copy()}>
      <Copy size={14} aria-hidden="true" /> Sao chép lỗi
    </button>
    <small role="status">{copyStatus}</small>
  </div>
}
