import test from 'node:test'
import assert from 'node:assert/strict'
import { needsSaleDebtApproval, canUseCustomer, initialSaleStep, settlementFor, lineError, stockError, deliveryLines, saleDelivery } from '../src/mobile/saleDraft.ts'
import { invoiceAction, salePermissions } from '../src/mobile/invoiceAction.ts'

test('only a selected customer skips lookup on a new order', () => {
  assert.equal(canUseCustomer(null,'An','0900000000'),false)
  assert.equal(canUseCustomer('id',' An ','0900 000 000'),true)
  assert.equal(initialSaleStep(false,false,true),2)
  assert.equal(initialSaleStep(false,true,true),1)
  assert.equal(initialSaleStep(true,false,true),0)
})

test('partial receipts depend on delivery and settle in full at the outstanding amount', () => {
  assert.equal(settlementFor('Confirmed','PartialPayment',300000,1100000),'Deposit')
  assert.equal(settlementFor('Delivered','Deposit',300000,1100000),'PartialPayment')
  assert.equal(settlementFor('Confirmed','Deposit',1100000,1100000),'FullPayment')
  assert.equal(settlementFor('Draft','PayLater',0,0),'PayLater')
})

test('check repeated SKUs and unavailable inventory without blocking services', () => {
  const line = {productId:'ssd',name:'SSD',quantity:1,unitName:'Cái',unitPrice:850000,discountAmount:0}
  const product = {id:'ssd',status:'Active',availability:'InStock',trackInventory:true,availableQuantity:2,hasSerials:false}
  assert.ok(stockError(product,[line,line],1))
  assert.equal(stockError(product,[line,line]),'')
  assert.ok(stockError({...product,hasSerials:undefined},[line]))
  assert.equal(stockError({...product,trackInventory:false},[line],3),'')
  assert.ok(lineError({...line,discountAmount:850001}))
  assert.ok(lineError({...line,product:{hasSerials:true},quantity:1.5}))
  assert.equal(lineError({...line,productId:null,unitName:'Dịch vụ'}),'')
})

test('serials must match their line exactly and may only be selected once', () => {
  const rows = [{lineId:'a',reserved:['X'],available:['Y']},{lineId:'b',reserved:[],available:['Y','Z']}]
  const lines = rows.map(r=>({id:r.lineId,quantity:1}))
  assert.throws(()=>deliveryLines(rows,{},lines))
  assert.throws(()=>deliveryLines(rows,{a:['Y'],b:['Y']},lines))
  assert.throws(()=>deliveryLines(rows,{b:['X']},lines))
  const payload = saleDelivery(deliveryLines(rows,{b:['Z']},lines),null,0,'date','reason','now')
  assert.deepEqual(payload.lines.map(l=>l.serialNumbers),[['X'],['Z']])
  assert.deepEqual(payload.payments,[])
  assert.equal(payload.debtReason,null)
  assert.equal(payload.paymentDueDateUtc,null)
})

test('sale actions reflect delivery rights independently from the outstanding balance', () => {
  const action = (status, amount=0, permissions=[], override={}) => invoiceAction({
    type:'Sale',repairWorkflowEnabled:true,salesOrderStatus:status,outstandingAmount:amount,...override
  }, {sale:salePermissions([],p=>permissions.includes(p))}).mode
  const manage = ['sales.manage']
  const deliver = ['sales.orders.deliver']
  assert.equal(action('Draft',0,manage),'confirm')
  assert.equal(action('Confirmed',0,manage),'details')
  assert.equal(action('Confirmed',0,deliver),'deliver')
  assert.equal(action('AwaitingDelivery',800000,['inventory.manage']),'deliver')
  assert.equal(action('Confirmed',0,deliver,{repairWorkflowEnabled:false}),'details')
  assert.equal(action('Confirmed',0,deliver,{archived:true}),'details')
  assert.equal(action('Delivered',800000,manage),'details')
  const cashier = [...manage,'finance.payments.post']
  assert.equal(action('Delivered',800000,cashier),'collect')
  assert.equal(action('Delivered',800000,manage,{repairWorkflowEnabled:false}),'collect')
  assert.equal(action('Delivered',800000,cashier,{isInstallment:true}),'details')
  for (const status of ['Delivered','Cancelled','Returned']) assert.equal(action(status,0,[...manage,...deliver]),'details')
})


test('new installment orders never require the hidden ordinary debt controls', () => {
  assert.equal(needsSaleDebtApproval('Delivered',800000,true),false)
  assert.equal(needsSaleDebtApproval('Delivered',800000,false),true)
  assert.equal(needsSaleDebtApproval('Confirmed',800000,false),false)
  assert.equal(needsSaleDebtApproval('Delivered',0,false),false)
})

test('existing invoice controls match the administrator role, archived state and staff permissions', async () => {
  const {canEditExistingInvoice} = await import('../src/mobile/invoiceAction.ts')
  for(const [type, states] of [['Sale',['Cancelled','Returned']],['Repair',['Cancelled','Stopped']]]) {
    for(const status of states){
      const row={type,repairStatus:status,salesOrderStatus:status,archived:false}
      assert.equal(canEditExistingInvoice(row,true,false),true)
      assert.equal(canEditExistingInvoice(row,false,true),false)
      assert.equal(canEditExistingInvoice({...row,archived:true},true,true),false)
    }
  }
  const open={type:'Repair',repairStatus:'Repairing'}
  assert.equal(canEditExistingInvoice(open,false,false),false)
  assert.equal(canEditExistingInvoice(open,false,true),true)
  const read=key=>key==='sales.read'
  assert.equal(salePermissions(['Administrator'],read).collect,true)
  assert.equal(salePermissions(['Manager'],read).collect,false)
  assert.equal(salePermissions(['Administrator'],()=>false).collect,false)
})
