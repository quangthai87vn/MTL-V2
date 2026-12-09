import type { SalesPayment } from '../types'

const currency = new Intl.NumberFormat('vi-VN', { style: 'currency', currency: 'VND' })
const time = new Intl.DateTimeFormat('vi-VN', { dateStyle: 'short', timeStyle: 'medium' })

export function PaymentHistory({ payments }: { payments: SalesPayment[] }) {
  return <section className="invoice-payment-history">
    <strong>Lịch sử thanh toán</strong>
    {payments.map(payment => {
      const source = payment.method === 'Cash' ? 'Tiền mặt'
        : [payment.bankName, payment.paymentAccountName].filter(Boolean).join(' · ') || 'Chuyển khoản'
      return <article key={payment.id}>
        <span>{payment.isRefund ? 'Hoàn tiền · ' : payment.isScheduled ? 'Dự kiến · ' : ''}{source}
          <small>{time.format(new Date(payment.paidAtUtc))}</small>
        </span>
        <b>{payment.isRefund ? '− ' : ''}{currency.format(payment.amount)}</b>
      </article>
    })}
    {!payments.length && <p>Chưa có lịch sử thanh toán.</p>}
  </section>
}
