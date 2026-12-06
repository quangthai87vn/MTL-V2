export function InvoiceTabs({ editing, repair, busy, switchView }: {
  editing: boolean
  repair: boolean
  busy: boolean
  switchView: () => void
}) {
  return <nav className="invoice-tabs no-print" aria-label="Nội dung phiếu">
    <button type="button" aria-pressed={editing} disabled={busy} onClick={editing ? undefined : switchView}>Thông tin phiếu</button>
    <button type="button" aria-pressed={!editing} disabled={busy} onClick={editing ? switchView : undefined}>
      {repair ? 'Thanh toán & trả máy' : 'Giao hàng & thanh toán'}
    </button>
  </nav>
}
