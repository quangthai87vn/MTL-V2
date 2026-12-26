import type { TradeInDetails } from '../types'

export const sideName={front:'Mặt trước',back:'Mặt sau'}
export type Side = 'front' | 'back'
export const sides:Side[] = ['front','back']
export const fields = ['fullName','citizenId','address'] as const
export type Field = typeof fields[number]
export type Identity = Partial<Record<Field,string>>
export type Reading = Identity & {source:'QR'|'Đọc từ ảnh'}
export type Photo = { url?:string; saved?:boolean; action:'Keep'|'Replace'|'Delete'; readings?:Reading[]; busy?:boolean; warning?:string; error?:string }
export type Account = {id:string; name:string; type:'Bank'|'Cash'}
export type Options = {post:boolean; backdate:boolean; core:boolean; identity:boolean; accounts:Account[]}
export type Method = 'Cash'|'BankTransfer'|'Split'
export type Payout = {method:Method; cash:number; cashId:string; bankId:string; reference:string; time:string; reason:string}
export const localTime = (now = Date.now())=>new Date(now+7*3600000).toISOString().slice(0,16)
export const phoneNumber = (value:string)=>value.replace(/\D/g,'').replace(/^84(?=\d{9,})/,'0')
export const blankPhoto = ():Photo=>({action:'Keep'})
export const newLine = ()=>({key:crypto.randomUUID(),category:'Laptop',productName:'',quantity:'1',unitName:'Cái',unitPrice:0,notes:''})
export type Line = ReturnType<typeof newLine>
export const price = new Intl.NumberFormat('vi-VN',{maximumFractionDigits:2, style:'currency',currency:'VND',minimumFractionDigits:0})
export function lineCents(line:Line) {
  if(!Number.isFinite(Number(line.quantity)) || !Number.isFinite(line.unitPrice))return 0
  const amount = BigInt(Math.round(Number(line.quantity || 0)*1000) || 0)*BigInt(Math.round(line.unitPrice*100))
  const cents = amount / 1000n, rest = amount % 1000n
  return Number(cents + (rest>500n || (rest===500n && cents%2n===1n) ? 1n:0n))
}
export function invalidLine(l:Line) {
  return !l.productName.trim() || !/^\d{1,7}(\.\d{1,3})?$/.test(l.quantity) || Number(l.quantity)<=0 || Number(l.quantity)>1000000 ||
    l.unitPrice<0 || l.unitPrice>1e12
}
export function draft(row?:TradeInDetails) {
  return {
    id:row?.customer.id, phone:phoneNumber(row?.customer.phone??''), selected:!!row,
    profile:{fullName:row?.customer.fullName,address:row?.customer.address} as Identity,
    typed:{} as Identity, confirmed:!!row, manual:{} as Partial<Record<keyof Identity | "phone",boolean>>, retain:false,
    front:{...blankPhoto(),saved:row?.hasFront},back:{...blankPhoto(),saved:row?.hasBack},
    lines:row?.lines.map(l=>({...newLine(),category:l.category,productName:l.productName,quantity:String(l.quantity),unitName:l.unitName,unitPrice:l.unitPrice,notes:l.notes??''}))??[newLine()],
    status:row?.status??'InProgress',notes:row?.notes??'',date:localTime(row?Date.parse(row.receivedAtUtc):Date.now()).slice(0,10),
    pay:{method:'Cash',cash:0,cashId:'',bankId:'',reference:'',reason:'',time:localTime()} as Payout,
  }
}
export type Draft = ReturnType<typeof draft>
export function changeSeller(d:Draft,phone:string):Draft {
  const fresh=draft()
  return {...fresh,phone,lines:d.lines,notes:d.notes,date:d.date,status:d.status,
    front:{action:d.front.saved?'Delete':'Keep',saved:d.front.saved},back:{action:d.back.saved?'Delete':'Keep',saved:d.back.saved}}
}

export function parseCitizenQr(raw:string):Identity|null {
  const parts=raw.normalize().split('|').map(s=>s.trim())
  const citizenId=parts[0]
  if (!citizenId || !/^\d{12}$/.test(citizenId) || parts.length<6 || parts.length>12) return null
  const dob=parts.findIndex((s,i)=>i>=2 && i<=3 && /^\d{8}$/.test(s))
  if (dob<0 || (dob===3 && !/^(\d{9})?$/.test(parts[1]??''))) return null
  const fullName=parts[dob-1], address=parts[dob+2]
  if (!fullName || !/^[\p{L} .’'-]{2,100}$/u.test(fullName) || !/^(nam|nữ|nu)$/i.test(parts[dob+1]??'') ||
      !/^\d{8}$/.test(parts[dob+3]??'') || /:\/\//.test(raw)) return null
  return {citizenId,fullName,address:address && /\p{L}/u.test(address)?address:undefined}
}

const fold=(s:string)=>s.normalize('NFD').replace(/\p{M}/gu,'').toLowerCase().replaceAll('đ','d')
export function parseCitizenText(text:string):Identity {
  const lines=text.normalize().split(/\r?\n/).map(s=>s.trim()).filter(Boolean)
  const result:Identity={}
  for (const [i,s] of lines.entries()) {
    const line=fold(s)
    const value=s.slice(s.lastIndexOf(':')+1).trim()
    const next=lines[i+1]??''
    if (/^(so\b|id number|personal identification|so dinh danh)/.test(line) || /^\d{12}$/.test(line)) {
      const id=(s+' '+(/^\d{12}$/.test(next)?next:'')).match(/(?:^|\D)(\d{12})(?!\d)/)?.[1]
      if (id) result.citizenId=id
    }
    if (/^(ho (va |chu dem )?ten|ho, chu dem va ten|full name)/.test(line)) {
      const name=s.includes(':')&&value?value:next
      if (/^[\p{L} .’'-]{2,100}$/u.test(name) && !/ngay|date of/i.test(fold(name))) result.fullName=name
    }
    if (/^(noi (thuong tru|cu tru)|dia chi (thuong tru|cu tru)|place of residence|residence\b)/.test(line)) {
      const address=s.includes(':') && value?[value]:[]
      for (const extra of lines.slice(i+1,i+4)) {
        if (/:|<|^(ngay|gioi|que|noi|co gia|dac diem|quoc|bo |date|place|sex|ho |can cuoc|personal|expiry|until|social)/.test(fold(extra))) break
        address.push(extra)
      }
      if (address.length) result.address=address.join(' ')
    }
  }
  return result
}

export function suggestions(d:Draft,field:Field) {
  const hits=sides.flatMap(side=>(d[side].readings??[]).map(r=>({value:r[field]??'',source:r.source as string,side:side as Side|undefined})))
  hits.sort((a,b)=>Number(b.source==='QR')-Number(a.source==='QR'))
  hits.push({value:d.profile[field]??'',source:'Hồ sơ cũ',side:undefined})
  const items=hits.filter((h,i)=>h.value && hits.findIndex(e=>e.value.toUpperCase()===h.value.toUpperCase())===i)
  const typed=d.typed[field], conflict=items.length>1
  const qr=items.find(x=>x.source==='QR')
  // Keep the QR suggestion visible, but require an explicit choice in a conflict.
  return {items,conflict,value:typed??(conflict?qr?.value??'':items[0]?.value??''),source:typed!=null?'Đã sửa':items[0]?.source}
}
export function identityError(d:Draft) {
  const id=suggestions(d,'citizenId')
  if (id.conflict || (d.profile.citizenId?.length===12 && id.value!==d.profile.citizenId)) return 'Số căn cước không khớp. Chọn lại người bán hoặc chụp lại.'
  if (id.value && id.value!==d.profile.citizenId && !/^\d{12}$/.test(id.value)) return 'Số căn cước cần đủ 12 chữ số.'
  if (suggestions(d,'fullName').conflict && d.typed.fullName===undefined) return 'Chọn tên đúng sau khi đối chiếu.'
  if (!suggestions(d,'fullName').value.trim()) return 'Vui lòng nhập tên người bán.'
  if (suggestions(d,'address').conflict && d.typed.address===undefined) return 'Vui lòng đối chiếu địa chỉ.'
  return ''
}
export function allocate(p:Payout,due:number,options:Options) {
  const cash=p.method==='Cash'?due:p.method==='Split'?p.cash:0
  const bank=Number((due-cash).toFixed(2))
  const stamp=Date.parse(p.time.slice(0,16)+':00+07:00')
  const payments=([{method:'Cash',amount:cash,financialAccountId:p.cashId},
    {method:'BankTransfer',amount:bank,financialAccountId:p.bankId,reference:p.reference.trim()||undefined}]
    .filter(x=>x.amount>0).map(x=>({...x,paidAtUtc:Number.isFinite(stamp)?new Date(stamp).toISOString():'',notes:p.reason.trim()||undefined})))
  const today=localTime()
  const error=!options.core?'Financial Core chưa bật. Có thể lưu đang xử lý.':!options.post?'Bạn chưa có quyền ghi chi.':
    due<=0?'Không còn tiền cần chi.':p.method==='Split' && (cash<=0 || bank<=0)?'Hai phần phải dương. Kiểm tra tiền mặt hoặc chọn một phương thức.':
    payments.some(x=>!options.accounts.some(a=>a.id===x.financialAccountId && a.type===(x.method==='Cash'?'Cash':'Bank')))?'Chọn đủ nguồn chi đang hoạt động.':
    !Number.isFinite(stamp) || p.time.slice(0,16)>today?'Thời điểm thực chi không hợp lệ.':p.time.slice(0,10)<today.slice(0,10) && (!options.backdate || !p.reason.trim())?'Lùi ngày cần quyền và lý do.':''
  return {cash,bank,payments,error}
}
