import { useState } from 'react'
import { useMutation, useQuery } from '@tanstack/react-query'
import { Plus } from 'lucide-react'
import { currency, formatDateTime } from '../lib/displayFormat'
import { api } from '../lib/api'
import { MoneyInput } from './InvoiceMoneyInput'

function maskAccountNumber(value: string) {
  const compact = value.replace(/\s+/g, '')
  return compact.length <= 6 ? compact : `•••• ${compact.slice(-6)}`
}


type ReceiptSources = {
  invoiceVersion: string
  totalAmount: number
  paidAmount: number
  receipts: { id: string; amount: number; paidAtUtc: string; financialAccountId: string; name: string; bankName: string }[]
  accounts: { id: string; name: string; bankName: string; accountNumber: string; cash: boolean }[]
}
type ReceiptRow = { key: string; accountId: string; amount: number }

export function SourceChange({id, done, expanded=false, busy, version}: {
  id: string; done: () => void; expanded?: boolean; busy?: (active:boolean)=>void; version?:string
}) {
  const [open, setOpen] = useState(expanded)
  const path = '/api/sales/' + id + '/sources'
  const sources = useQuery({
    queryKey: ['receipt-editor', id],
    enabled: open,
    gcTime: 0,
    staleTime: Infinity,
    queryFn: () => api.get<ReceiptSources>(path)
  })
  if (!open) return <button type="button" className="pickup-link" onClick={() => setOpen(true)}>Điều chỉnh khoản thu</button>
  if (sources.isError) return <p role="alert">{sources.error.message}</p>
  if (!sources.data) return <p>Đang tải khoản thu…</p>
  if (!sources.data.receipts.length) return <p>Không có khoản thu đủ điều kiện.</p>
  if (version && version !== sources.data.invoiceVersion) return <p role="alert">Phiếu đã thay đổi. Đóng và mở lại để đối chiếu khoản thu.</p>
  return <ReceiptEditor sources={sources.data} path={path} done={done} busy={busy}/>
}

function ReceiptEditor({sources, path, done, busy}: {sources: ReceiptSources; path: string; done: () => void; busy?: (active:boolean)=>void}) {
  const {receipts, accounts, invoiceVersion, paidAmount, totalAmount} = sources
  const [edits, setEdits] = useState<Record<string, ReceiptRow[]>>({})
  const [reason, setReason] = useState('')
  const [key, setKey] = useState(() => crypto.randomUUID())
  const groups = receipts.map(receipt => {
    const original = {key: receipt.id, amount: receipt.amount, accountId: receipt.financialAccountId}
    const rows = edits[receipt.id] ?? [original]
    const changed = rows.length !== 1 || rows[0]?.accountId !== original.accountId || rows[0]?.amount !== original.amount
    return {receipt, original, rows, changed}
  })
  const modified = groups.filter(group => group.changed)
  const changes = modified.map(({receipt, rows}) => ({
    paymentId: receipt.id,
    parts: rows.map(({accountId, amount}) => ({accountId, amount}))
  }))
  const paid = modified.reduce((sum, {receipt, rows}) =>
    sum - receipt.amount + rows.reduce((subtotal, row) => subtotal + row.amount, 0), paidAmount)
  const due = totalAmount - paid
  const invalid = modified.some(({rows}) => rows.some(row => !Number.isSafeInteger(row.amount) ||
    row.amount <= 0 || !accounts.some(account => account.id === row.accountId)))
  const canSave = changes.length > 0 && !invalid && due >= 0 && paid >= 0 && Boolean(reason.trim())
  const change = useMutation({
    mutationFn: () => api.post(path, {changes, reason: reason.trim(), key, invoiceVersion}),
    retry: false,
    onMutate: () => {busy?.(true)},
    onSettled: () => {busy?.(false)},
    onSuccess: done
  })
  function update(id: string, rows: ReceiptRow[]) {
    change.reset()
    setKey(crypto.randomUUID())
    setEdits(previous => ({...previous, [id]: rows}))
  }
  return <form className="receipt-correction" onSubmit={event => {
    event.stopPropagation()
    event.preventDefault()
    if (!canSave || change.isPending) return
    const removed = modified.filter(group => !group.rows.length).length
    if (removed && !window.confirm('Xác nhận xóa ' + removed + ' khoản thu đã ghi nhận? Còn phải thu ' + currency.format(due))) return
    change.mutate()
  }}>
    <strong>Chọn khoản cần điều chỉnh</strong>
    {groups.map(({receipt, original, rows, changed}) => {
      const id = receipt.id
      function patch(row: ReceiptRow, values: Partial<ReceiptRow>) {
        update(id, rows.map(item => item.key === row.key ? {...item, ...values} : item))
      }
      return <fieldset key={id} disabled={change.isPending} className="receipt-group">
        <legend>{formatDateTime(receipt.paidAtUtc)} · {receipt.bankName || receipt.name} · {currency.format(receipt.amount)}</legend>
        {rows.map((row, index) => <div key={row.key} className="receipt-row">
          <label>Nguồn tiền
            <select required value={row.accountId} onChange={event => patch(row, {accountId: event.target.value})}>
              <option value="">Chọn nguồn tiền</option>
              {row.accountId && !accounts.some(x => x.id === row.accountId) && <option disabled value={row.accountId}>{receipt.name} (ngừng dùng)</option>}
              {accounts.map(x => <option key={x.id} value={x.id}>{x.cash ? 'Tiền mặt' : x.bankName + ' ' + maskAccountNumber(x.accountNumber || '')} · {x.name}</option>)}
            </select>
          </label>
          <label>Số tiền
            <MoneyInput value={row.amount} onChange={amount => patch(row, {amount})} ariaLabel={'Số tiền dòng ' + (index + 1)}/>
          </label>
          <button type="button" className="receipt-remove" onClick={() => update(id, rows.filter(item => item.key !== row.key))}>Xóa</button>
        </div>)}
        {!rows.length && <p role="status">Khoản thu này sẽ được xóa khi lưu.</p>}
        <div className="receipt-actions">
          <button type="button" onClick={() => update(id, [...rows, {key: crypto.randomUUID(), accountId: '', amount: Math.max(0, due)}])}>
            <Plus size={16}/> Thêm nguồn tiền
          </button>
          {changed && <button type="button" onClick={() => update(id, [original])}>Hoàn tác</button>}
        </div>
      </fieldset>
    })}
    <div className="receipt-balance" role="status">
      <span>Đã thu sau điều chỉnh</span><strong>{currency.format(paid)}</strong>
      <span>{due < 0 ? 'Vượt tổng hóa đơn' : 'Còn phải thu'}</span><strong>{currency.format(Math.abs(due))}</strong>
    </div>
    {invalid && <p role="alert">Chọn nguồn tiền đang hoạt động và nhập số tiền lớn hơn 0 cho từng dòng.</p>}
    {due < 0 && <p role="alert">Giảm số tiền hoặc xóa dòng nhập thừa trước khi lưu.</p>}
    <label>Lý do điều chỉnh (bắt buộc)
      <input required maxLength={500} disabled={change.isPending} placeholder="Ví dụ: Nhập nhầm toàn bộ là tiền mặt" value={reason}
        onChange={event => { setReason(event.target.value); setKey(crypto.randomUUID()); change.reset() }}/>
    </label>
    {change.error && <p role="alert">{change.error.message}</p>}
    <button className="primary-button" disabled={change.isPending || !canSave}>
      {change.isPending ? 'Đang lưu…' : 'Xác nhận điều chỉnh'}
    </button>
  </form>
}
