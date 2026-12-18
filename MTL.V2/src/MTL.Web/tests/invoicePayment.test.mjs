import test from 'node:test'
import assert from 'node:assert/strict'
import { invoicePaymentHint } from '../src/lib/invoicePayment.ts'

const cash = { method:'Cash', amount:300000, isScheduled:false }
const mb = { method:'BankTransfer', bankName:'MBBANK', amount:200000, isScheduled:false }
const planned = { ...mb, bankName:'Ngân hàng dự kiến', isScheduled:true }
const sale = { type:'Sale', status:'Confirmed', paymentStatus:'Paid', totalAmount:500000,
  paidAmount:500000, outstandingAmount:0, paymentSources:[mb,cash,planned] }
const hint = overrides => invoicePaymentHint({ ...sale, ...overrides })

test('cash, named bank and mixed receipts use actual sources', () => {
  assert.deepEqual(hint({}), { label:'MBBank + Tiền mặt', paid:true })
  assert.equal(hint({ paymentSources:[cash,planned] }).label,'Tiền mặt')
  assert.equal(hint({ paymentSources:[mb,planned] }).label,'MBBank')
})

test('deduplicate sources and normalize only explicit aliases', () => {
  assert.equal(hint({ paymentSources:[cash,mb,{ ...mb,bankName:' MB Bank ' },cash] }).label,'MBBank + Tiền mặt')
  assert.equal(hint({ paymentSources:[{ ...mb,bankName:'MB khác' },mb] }).label,'MB khác + MBBank')
})

test('unknown transfer never discloses account number', () => {
  const bank = { ...mb,bankName:null,accountNumber:'123456789' }
  assert.equal(hint({ paymentSources:[bank] }).label,'Chuyển khoản')
  assert.equal(hint({ paymentSources:[{ ...bank,paymentAccountName:'Vietcombank' }] }).label,'Vietcombank')
  assert.equal(hint({ paymentSources:[{ ...bank,paymentAccountName:'TK 123 456 789' }] }).label,'Chuyển khoản')
})

test('source labels hide account numbers regardless of separators or digit width', () => {
  for (const name of ['TK 1234_5678_9000', 'TK 1234/5678/9000', 'TK 1234\u00a05678\u00a09000', 'TK １２３４５６７８９']) {
    for (const source of [{ bankName: name }, { paymentAccountName: name }]) {
      assert.equal(hint({paymentSources:[{method:'BankTransfer',amount:1,...source}]}).label, 'Chuyển khoản')
    }
  }
  assert.equal(hint({paymentSources:[{...mb, bankName:'TK 12/345',accountNumber:'12345'}]}).label, 'Chuyển khoản')
})

test('missing actual sources do not assume a bank or cash', () => {
  for (const paymentSources of [undefined,[],[planned],[{ ...cash,amount:0 },{ ...mb,amount:-1 }]]) {
    assert.deepEqual(hint({ paymentSources }),{ label:'Đã thu đủ · Chưa rõ nguồn', paid:true })
  }
})

test('partial and installment receipts retain the actual remaining amount', () => {
  const partial = { paymentStatus:'PartiallyPaid',paidAmount:200000,outstandingAmount:300000,paymentSources:[mb,planned] }
  assert.deepEqual(hint(partial), { label:'MBBank', due:300000 })
  assert.deepEqual(hint({ ...partial,isInstallment:true }),{ label:'Trả góp · MBBank', due:300000 })
  assert.deepEqual(hint({ ...partial,paymentSources:[planned] }), { label:'Đã thu một phần', due:300000 })
})

test('unpaid amounts, cancelled, refunded and archived records are never shown as paid', () => {
  const unpaid = { paymentStatus:'Unpaid',paidAmount:0,outstandingAmount:500000,paymentSources:[planned] }
  assert.deepEqual(hint(unpaid),{ label:'Chưa thanh toán' })
  assert.deepEqual(hint({ ...unpaid,isInstallment:true }),{ label:'Trả góp' })
  assert.deepEqual(hint({ ...unpaid,type:'Repair',repairReadyCount:1 }),{ label:'Chưa thanh toán' })
  assert.deepEqual(hint({ paymentStatus:'Refunded',salesOrderStatus:'Returned' }), { label:'Đã hoàn tiền' })
  for (const state of [{ archived:true },{ totalAmount:0 },{ status:'Cancelled' },{ repairStatus:'Cancelled' },
                       { salesOrderStatus:'Cancelled' },{ salesOrderStatus:'Returned' }]) assert.equal(hint(state),null)
})

test('bank aliases do not turn arbitrary account names into MBBank', () => {
  for (const bankName of ['MB', '970422', 'Ngân hàng TMCP Quân Đội', 'MB Bank', 'Military Bank']) {
    assert.equal(hint({paymentSources:[{...mb,bankName}]}).label, 'MBBank')
  }
  assert.equal(hint({paymentSources:[{...mb,bankName:'MB Capital'}]}).label,'MB Capital')
})

test('a conflicting balance requires review and does not mark the receipt as settled', () => {
  assert.deepEqual(hint({outstandingAmount:500000}),{label:'MBBank + Tiền mặt · Kiểm tra khoản thu'})
})

test('count distinct receiving accounts at the same bank, not the number of receipts', () => {
  const a={...mb,paymentAccountId:'a'}
  const b={...mb,paymentAccountId:'b'}
  assert.equal(hint({paymentSources:[a,a,b]}).label,'MBBank (2 TK)')
  assert.equal(hint({paymentSources:[a,a]}).label,'MBBank')
})
test('legacy installment schedules are flagged for review even when the old total says paid', () => {
  const actual = hint({paymentSources:[planned,cash],isInstallment:true,repairWorkflowEnabled:false})
  assert.deepEqual(actual,{label:'Trả góp · Tiền mặt · Cần đối soát'})
})
