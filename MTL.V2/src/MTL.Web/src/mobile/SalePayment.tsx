import { useState } from 'react'
import { Banknote, Truck } from 'lucide-react'
import type { PaymentAccount, SalesOrderStatus, SalesSettlementMode, InstallmentProvider } from '../types'
import type { PaymentDraft } from '../components/SalesInvoiceDialog'
import { MoneyInput } from '../components/InvoiceMoneyInput'
import { currency } from '../lib/displayFormat'
import { pickupNow } from '../lib/pickupTime'

type Props = {
  status:SalesOrderStatus; delivery:(status:SalesOrderStatus)=>void; reserve:boolean; hold:(value:boolean)=>void
  allowReserve:boolean; allowDebt:boolean; total:number; remaining:number; amount:number; receive:(v:number)=>void
  settlement:SalesSettlementMode; settle:(v:SalesSettlementMode)=>void; mode:string; method:(value:'Cash'|'BankTransfer'|'Mixed')=>void
  payments:PaymentDraft[]; update:(key:string,changes:Partial<PaymentDraft>)=>void
  accounts:PaymentAccount[]; providers:InstallmentProvider[]; receivedAt:string; date:(v:string)=>void
  due:string; setDue:(value:string)=>void; reason:string; setReason:(value:string)=>void
  installment:boolean; finance:(value:boolean)=>void; provider:string; setProvider:(value:string)=>void
  reference:string; setReference:(value:string)=>void; partnerBank:string; setPartnerBank:(id:string)=>void
}

export function SalePayment(p:Props) {
  const [advanced,expand] = useState(p.status==='Draft' || p.status==='AwaitingDelivery')
  const immediate = p.status==='Delivered'
  const cash = p.payments.find(x=>x.method==='Cash')
  const bank = p.payments.find(x=>x.method==='BankTransfer')
  const partial = p.settlement === 'Deposit' || p.settlement === 'PartialPayment'
  const collecting = p.installment || (p.total > 0 && p.settlement !== 'PayLater')
  const account = (value:string, change:(id:string)=>void) => <label>{p.installment?'Tài khoản nhận tiền góp':'Tài khoản nhận'}
    <select value={value} onChange={e=>change(e.target.value)}><option value="">Chọn tài khoản</option>
      {p.accounts.filter(a=>a.isActive).map(a=><option key={a.id} value={a.id}>{a.name} · {a.accountNumber}</option>)}
    </select></label>
  const amount = p.settlement==='FullPayment' ? p.total : p.amount
  return <>
    <section className="ri-card">
      <h2><Truck size={19}/> Giao hàng</h2>
      <div className="sw-choice">
        <button aria-pressed={immediate} onClick={()=>p.delivery('Delivered')}>Giao ngay</button>
        <button aria-pressed={!immediate && p.status!=='Draft'} onClick={()=>p.delivery('Confirmed')}>Chờ giao</button>
      </div>
      {!immediate && p.status!=='Draft' && p.allowReserve && <label className="sw-toggle">
        <input type="checkbox" checked={p.reserve} onChange={e=>p.hold(e.target.checked)}/> Giữ hàng đến khi giao</label>}
      <details open={advanced} onToggle={e=>expand(e.currentTarget.open)}><summary>Trạng thái nâng cao</summary>
        <select aria-label="Trạng thái đơn" value={p.status} onChange={e=>p.delivery(e.target.value as SalesOrderStatus)}>
          <option value="Draft">Bản nháp</option><option value="Confirmed">Đã xác nhận</option>
          <option value="AwaitingDelivery">Chờ giao hàng</option><option value="Delivered">Giao ngay</option>
        </select>
      </details>
    </section>
    <section className="ri-card">
      <h2><Banknote size={20}/> Thu tiền</h2>
      {!p.installment && p.total > 0 && <>
        <div className="sw-choice">
          <button aria-pressed={p.settlement==='FullPayment'} onClick={()=>p.settle('FullPayment')}>Thu đủ</button>
          <button aria-pressed={partial} onClick={()=>p.settle(immediate?'PartialPayment':'Deposit')}>{immediate?'Thu một phần':'Đặt cọc'}</button>
          <button aria-pressed={!collecting} onClick={()=>p.settle('PayLater')}>Chưa thu</button>
        </div>
        {partial && <label>Thu lần này<MoneyInput ariaLabel="Thu lần này" value={p.amount} onChange={p.receive}/></label>}
        {collecting && <>
          <strong>Phương thức</strong>
          <div className="sw-choice">{(['Cash','BankTransfer','Mixed'] as const).map((m,i)=>
            <button key={m} aria-pressed={p.mode===m} onClick={()=>p.method(m)}>{['Tiền mặt','Chuyển khoản','Kết hợp'][i]}</button>)}</div>
          {p.mode==='Mixed' && cash && <>
            <label>Tiền mặt<MoneyInput ariaLabel="Tiền mặt" value={cash.amount} onChange={v=>p.update(cash.key,{amount:v})}/></label>
            <p>Chuyển khoản · {currency.format(Math.max(0,amount-cash.amount))}</p></>}
          {bank && account(bank.paymentAccountId,id=>p.update(bank.key,{paymentAccountId:id}))}
        </>}
        {immediate && p.remaining>0 && (p.allowDebt ? <>
          <p role="alert">Giao hàng còn nợ {currency.format(p.remaining)}</p>
          <label>Hạn thanh toán<input type="datetime-local" value={p.due} onChange={e=>p.setDue(e.target.value)}/></label>
          <label>Lý do giao nợ<textarea rows={2} value={p.reason} onChange={e=>p.setReason(e.target.value)}/></label>
        </> : <p role="alert">Chưa có quyền giao nợ. Chọn Chờ giao hoặc Thu đủ.</p>)}
      </>}
      {p.total===0 && <p>Không có khoản cần thu.</p>}
      <label className="sw-toggle"><input type="checkbox" checked={p.installment} onChange={e=>p.finance(e.target.checked)}/>Bán trả góp</label>
      {p.installment && cash && <>
        <label>Đơn vị trả góp<select value={p.provider} onChange={e=>p.setProvider(e.target.value)}>
          <option value="">Chọn đối tác</option>{p.providers.filter(x=>x.isActive).map(x=><option key={x.id}>{x.name}</option>)}</select></label>
        <label>Mã tham chiếu<input value={p.reference} onChange={e=>p.setReference(e.target.value)}/></label>
        <label>Trả trước bằng tiền mặt<MoneyInput ariaLabel="Tiền trả trước" value={cash.amount} onChange={v=>p.update(cash.key,{amount:v})}/></label>
        <p>Dự kiến nhận từ đối tác · {currency.format(p.remaining)}</p>
        {account(p.partnerBank,p.setPartnerBank)}
        <label>Ngày dự kiến nhận<input type="datetime-local" value={p.due} onChange={e=>p.setDue(e.target.value)}/></label>
      </>}
      {collecting && <>
        <label>Ngày thực nhận<input type="datetime-local" value={p.receivedAt} onChange={e=>p.date(e.target.value)}/></label>
        {p.receivedAt.slice(0,10)<pickupNow().slice(0,10) && p.payments.map(x=><label key={x.key}>
          Lý do lùi ngày · {x.method==='Cash'?'Tiền mặt':'Chuyển khoản'}
          <input value={x.notes} onChange={e=>p.update(x.key,{notes:e.target.value})}/></label>)}
      </>}
    </section>
  </>
}
