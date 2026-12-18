import { test } from 'node:test'
import assert from 'node:assert/strict'
import { receiptBreakdown } from '../src/lib/receiptBreakdown.ts'

const receipt = { id:'a', method:'BankTransfer', amount:500000, isScheduled:false, isRefund:false }
const expected = { ...receipt, id:'s', isScheduled:true }
const refund = { ...receipt, id:'r', isRefund:true, amount:200000 }

test('preserves individual receipts and separates refunds and schedules', () => {
  const another = { ...receipt, amount:300000 }
  const invoice = { type:'Sale', saleWizardEnabled:true, paidAmount:600000, payments:[receipt, refund, another, expected] }
  assert.deepEqual(receiptBreakdown(invoice), {
    receipts:[receipt, another], refunds:[refund], scheduled:[expected], legacySchedule:false,
  })
  assert.equal(invoice.paidAmount,600000)
})

test('legacy installment with a scheduled payment requires reconciliation', () => {
  const old = { type:'Sale', saleWizardEnabled:false, payments:[expected] }
  assert.deepEqual(receiptBreakdown(old), {
    receipts:[], refunds:[], scheduled:[expected], legacySchedule:true,
  })
  assert.equal(receiptBreakdown({ ...old, payments:[receipt] }).legacySchedule,false)
})

test('zero and negative amounts do not appear as receipts', () => {
  const items = [{...receipt,amount:0}, {...receipt,amount:-100}]
  assert.deepEqual(receiptBreakdown({type:'Repair',payments:items}).receipts,[])
})
