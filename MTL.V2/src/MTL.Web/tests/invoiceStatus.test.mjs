import test from 'node:test'
import assert from 'node:assert/strict'
import { listStatus, canStartPickup, listSummary } from '../src/lib/invoiceStatus.ts'

const row = {type:'Repair', repairStatus:'AwaitingPickup', repairDeviceCount:2,
  repairReadyCount:2, repairPendingCount:0, repairWorkflowEnabled:true}

test('ready tag is independent of payment, delivery is a separate action', () => {
  for (const state of ['AwaitingPickup','ReadyForReturn']) {
    for (const paymentStatus of ['Unpaid','PartiallyPaid','Paid']) {
      const ticket = {...row, repairStatus:state, paymentStatus}
      assert.deepEqual(listStatus(ticket), {tone:'purple',label:'Sửa xong'})
      assert.equal(canStartPickup(ticket,true,false),true)
    }
  }
  assert.equal(canStartPickup(row,false,false),false)
  assert.equal(canStartPickup(row,true,true),false)
  for (const overrides of [{archived:true},{type:'Sale'},{repairWorkflowEnabled:false},{repairReadyCount:0},
    {deliveredAtUtc:'2026-12-17T05:00:00Z'},{repairStatus:'Cancelled'},{repairStatus:'Returned'},{repairStatus:'Delivered'}]) {
    assert.equal(canStartPickup({...row,...overrides},true,false),false)
  }
})
test('mixed and stopped tickets never claim all devices were fixed', () => {
  const mixed = {...row, repairReadyCount:1, repairPendingCount:1}
  assert.equal(listStatus(mixed).label,'1/2 máy chờ nhận')
  assert.equal(canStartPickup(mixed,true,false),true)
  assert.equal(listStatus({...row, machines:[{status:'Stopped'},{status:'AwaitingPickup'}]}).label,'2/2 máy chờ nhận')
  assert.equal(listStatus({...row,repairStatus:'Stopped'}).tone,'red')
  assert.equal(canStartPickup({...row,repairStatus:'RepairCompleted',repairReadyCount:0},true,false),false)
})
test('status color reflects work state, delivered sale retains outstanding status', () => {
  for (const [state, tone] of Object.entries({Received:'blue', Repairing:'teal', AwaitingParts:'amber',
    RepairCompleted:'amber', Delivered:'green', Cancelled:'red'}))
    assert.equal(listStatus({...row,repairStatus:state,repairReadyCount:0}).tone,tone)
  const sale = {type:'Sale',salesOrderStatus:'Delivered',paymentStatus:'PartiallyPaid'}
  assert.equal(listStatus(sale).tone,'amber')
  assert.equal(listStatus({...sale,paymentStatus:'Paid'}).tone,'green')
  assert.equal(listStatus({...sale,salesOrderStatus:'Returned'}).tone,'red')
})
test('mobile summary includes each device without repeating auto text', () => {
  const machines=[{model:'Lenovo G40-70'},{model:'Asus A540L'}]
  const notes='Dịch vụ SSD cho Asus A540L + Dịch vụ khác (Fix lỗi Windows) cho Lenovo G40-70'
  assert.equal(listSummary({...row,machines,notes}),notes)
  assert.equal(listSummary({...row,machines,notes:'Gọi trước'}),'Lenovo G40-70, Asus A540L · Gọi trước')
})
