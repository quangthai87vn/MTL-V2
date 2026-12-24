import test from 'node:test'
import assert from 'node:assert/strict'
import { receiptParts } from '../src/lib/collection.ts'

const total = 2_000_000 + 450_000 + 80_000
test('Thanh toán sau bỏ qua dữ liệu cũ, không tạo giao dịch', () => {
  assert.deepEqual(receiptParts(total,'later',500000,'mixed',200000,'bank'),
    {amount:0, cash:0, transfer:0, bankId:null, remaining:2530000, error:''})
})
test('Nhận 500.000 rồi thu đủ đúng phần còn lại', () => {
  const first=receiptParts(total,'part',500000,'cash',0,'')
  assert.equal(first.error,'')
  assert.equal(first.remaining,2030000)
  const last=receiptParts(first.remaining,'full',500000,'bank',0,'mb')
  assert.equal(last.error,'')
  assert.equal(last.transfer,2030000)
  assert.equal(last.bankId,'mb')
  assert.equal(first.amount+last.amount,total)
  assert.equal(last.remaining,0)
  assert.equal(receiptParts(last.remaining,'full',0,'cash',0,'').amount,0)
})
test('Kết hợp hai nguồn trong cùng một lần thu', () => {
  assert.deepEqual(receiptParts(total,'part',500000,'mixed',200000,'mb'),
    {amount:500000, cash:200000, transfer:300000, bankId:'mb', remaining:2030000, error:''})
  assert.equal(receiptParts(total,'full',0,'cash',100000,'mb').bankId,null)
})
test('Chặn phần thu không hợp lệ và vượt dư nợ', () => {
  for(const invalid of [-1,0,0.1,total,total+1,NaN,Infinity]) {
    assert.ok(receiptParts(total,'part',invalid,'cash',0,'').error)
  }
  assert.ok(receiptParts(-1,'full',0,'cash',0,'').error)
})
test('Không nhận chuyển khoản thiếu ngân hàng, số tiền kết hợp phải khớp', () => {
  assert.ok(receiptParts(total,'full',0,'bank',0,'').error)
  assert.ok(receiptParts(total,'part',500000,'mixed',100000,'').error)
  for(const invalid of [-1,0,0.1,500000,500001,NaN]) {
    assert.ok(receiptParts(total,'part',500000,'mixed',invalid,'mb').error)
  }
})
