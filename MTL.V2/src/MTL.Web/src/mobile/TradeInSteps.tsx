import { useEffect, useState } from 'react'
import { Camera, ChevronDown, ImagePlus, Plus, Trash2, UserRound } from 'lucide-react'
import { apiFetch } from '../lib/api'
import { MoneyInput } from '../components/InvoiceMoneyInput'
import type { TradeInCustomer } from '../types'
import { allocate, fields, invalidLine, lineCents, localTime, newLine, phoneNumber, price, sides, sideName, suggestions,
  type Draft, type Line, type Method, type Options, type Side } from './tradeInDraft'

type Form = {d:Draft; patch:(change:Partial<Draft>)=>void}
export function Seller({d,change,select}:{d:Draft;change:(value:string)=>void;select:(value?:TradeInCustomer)=>void}) {
  const [matches,setMatches]=useState<TradeInCustomer[]>()
  const [error,setError]=useState(false)
  const [retry,setRetry]=useState(0)
  const phone=d.phone
  useEffect(()=>{
    if(phone.length<9 || d.selected)return
    const controller=new AbortController()
    const timer=setTimeout(()=>{
      void apiFetch<TradeInCustomer[]>('/api/trade-ins/customers/matches',{method:'POST',body:JSON.stringify({phone}),signal:controller.signal})
        .then(items=>{if(!controller.signal.aborted)setMatches(items)})
        .catch(()=>{if(!controller.signal.aborted)setError(true)})
    },300)
    return ()=>{clearTimeout(timer);controller.abort()}
  },[phone,d.selected,retry])
  return <>
    <section className="ri-card">
      <label>Số điện thoại người bán<input type="tel" inputMode="tel" value={phone} autoComplete="off" placeholder="Nhập số điện thoại"
        onChange={e=>{setError(false);setMatches(undefined);change(phoneNumber(e.target.value).slice(0,20))}}/></label>
      {phone.length<9?<small>Nhập đủ số để tìm hồ sơ hoặc tiếp tục với người bán mới.</small>:
        d.selected?<div className="ri-row"><strong>{d.profile.fullName || 'Người bán mới'}</strong><button onClick={()=>change(phone)}>Chọn lại</button></div>:error?<><p role="alert">Không thể tra cứu người bán.</p>
          <button className="ri-outline" onClick={()=>{setRetry(retry+1);setError(false)}}>Thử lại</button></>:
        !matches?<p>Đang tra cứu…</p>:!matches.length?<><p>Chưa có hồ sơ cho số này.</p>
          <button className="ri-primary" onClick={()=>select()}>Tiếp tục với số này</button></>:
        <p>{matches.length===1?'Đã tìm thấy hồ sơ':matches.length+' hồ sơ cùng số. Chọn đúng người bán.'}</p>}
    </section>
    {!d.selected && matches?.map(item=><section className="ri-card" key={item.id}>
      <div className="ti-person"><UserRound/><div><strong>{item.fullName}</strong><small>{phone} · {item.code}</small></div></div>
      <button className="ri-primary" onClick={()=>select(item)}>Chọn người bán</button>
    </section>)}
  </>
}

type FaceProps=Form & {options:Options;scan:(side:Side,file:Blob,again?:boolean)=>void; zoom:(side:Side)=>void;remove:(side:Side)=>void}
export function Capture({d,patch,options,scan,zoom,remove}:FaceProps) {
  const next = d.front.url?'back':'front'
  return <>
    <section className="ri-card">
      <h2>Đối chiếu người bán</h2>
      <p>QR và chữ trên thẻ được đọc ngay trên thiết bị. Chỉ lưu ảnh vào hồ sơ nội bộ khi được phép. Thông tin đã xác nhận sẽ lưu cùng phiếu.</p>
      {options.identity?<label className="ti-check"><input type="checkbox" checked={d.retain} onChange={e=>patch({retain:e.target.checked})}/>Lưu ảnh mới trên phiếu tại MTL</label>:
        <small>Bạn có thể đọc ảnh tạm và nhập tay. Ảnh cũ được giữ nguyên.</small>}
    </section>
    {sides.map(side=>{
      const p=d[side],name=sideName[side],active=side===next && !p.url
      const pick=(camera:boolean)=><label className={'ti-pick'+(camera?' main':'')}>
        {camera?<Camera size={19}/>:<ImagePlus size={19}/>}{camera?p.url?'Chụp lại':'Chụp '+name.toLowerCase():'Thư viện'}
        <input hidden type="file" accept="image/*" aria-label={(camera?'Camera ':'Thư viện ')+name}
          capture={camera?'environment':undefined} onChange={e=>{const f=e.target.files?.[0];e.target.value='';if(f)scan(side,f)}}/>
      </label>
      return <section className="ri-card" key={side}>
        <div className="ri-row"><strong>{side==='front'?'01':'02'} · {name}</strong>
          <small>{p.busy?'Đang đọc…':p.readings?.some(r=>r.source==='QR')?'Đã đọc QR':p.readings?'Không đọc được QR':p.url?'Ảnh hồ sơ':'Chưa có ảnh'}</small></div>
        {p.url?<div className="ri-row">
          <button className="ti-thumb" onClick={()=>zoom(side)}><img alt={name} src={p.url}/></button>
          <button onClick={()=>zoom(side)}>Xem ảnh</button>
          <button aria-label={'Xóa '+name} onClick={()=>remove(side)}><Trash2 size={19}/></button></div>:
        active && <div className="ti-guide"><span>Đặt thẻ nằm ngang</span><small>Đủ bốn góc, tránh lóa và bóng tối</small></div>}
        {d.front.url && d.front.url===d.back.url && side==='back' && <small role="alert">Hai ảnh giống nhau.</small>}
        {(p.warning||p.error)&&<small role="alert">{p.warning} {p.error}</small>}
        <div className="ti-cols"> {pick(true)}{pick(false)}</div>
      </section>
    })}
  </>
}
export function Check({d,patch,options,scan,zoom,retake,stopReading}:FaceProps & {retake:()=>void;stopReading:(side:Side)=>void}){
  return <>
    <section className="ri-card">
      <div className="ri-row"><strong>{d.phone}</strong><button onClick={retake}>Chụp lại</button></div>
      {sides.map(side=>{
        const p=d[side]
        return p.url && <div key={side}>
          <div className="ri-row"><button onClick={()=>zoom(side)}>Xem ảnh · {sideName[side].toLowerCase()}</button>
            {p.busy?<button onClick={()=>stopReading(side)}>Dừng đọc</button>:<button onClick={async()=>scan(side,await (await fetch(p.url!)).blob(),true)}>Đọc lại</button>}</div>
          <small role="status">{p.busy?'Đang đọc…':p.readings && !p.readings.some(r=>r.source==='QR')?'Không đọc được QR. ':''}{p.warning} {p.error}</small>
        </div>
      })}
      {d.front.url && d.front.url===d.back.url && <p role="alert">Hai ảnh giống nhau. Kiểm tra lại mặt thẻ.</p>}
    </section>
    <section className="ri-card">
      {fields.map(field=>{
        const {source,items,value,conflict}=suggestions(d,field)
        const input={value,autoComplete:'off',maxLength:field==='citizenId'?12:field==='fullName'?200:500,
          onChange:(e:React.ChangeEvent<HTMLInputElement|HTMLTextAreaElement>)=>patch({typed:{...d.typed,[field]:field==='citizenId'?e.target.value.replace(/\D/g,''):e.target.value},confirmed:false})}
        return <div key={field} className="ti-field"><label><span className="ri-row">{{fullName:'Họ và tên *',citizenId:'Số căn cước',address:'Địa chỉ cư trú'}[field]}
          <small>{source || 'Cần kiểm tra'}</small></span>
          {field==='address'?<textarea {...input} rows={3}/>:<input {...input} inputMode={field==='citizenId'?'numeric':'text'}/>}</label>
          {(!value||(conflict&&source!=='Đã sửa')||source==='Đọc từ ảnh')&&<small>Cần kiểm tra{conflict?' · Có nhiều kết quả':''}</small>}
          {(conflict || source==='Đã sửa') && items.map(h=><button className="ri-text" key={h.value}
            onClick={()=>{if(field==='citizenId'&&conflict){if(h.side)zoom(h.side);return}
              if(!value || value===h.value || window.confirm('Thay nội dung đang nhập bằng kết quả này?'))patch({typed:{...d.typed,[field]:h.value},confirmed:false})}}>
            {h.source} {h.side && sideName[h.side]} · {h.value}</button>)}
        </div>
      })}
      {options.identity && <label className="ti-check"><input type="checkbox" checked={d.updateCustomer} onChange={e=>patch({updateCustomer:e.target.checked})}/>Cập nhật thông tin vào hồ sơ khách hàng</label>}
      <small>Xác nhận sau khi đối chiếu với người bán. Có thể điền tay các trường còn thiếu.</small>
    </section>
  </>
}

export function Goods({d,patch}:Form){
  const [open,setOpen]=useState(d.lines.find(invalidLine)?.key ?? (d.lines.length===1 ? d.lines[0]?.key : undefined))
  const [undo,setUndo]=useState<{line:Line;index:number}>()
  function add(){const line=newLine();patch({lines:[...d.lines,line]});setOpen(line.key)}
  return <>
    <section className="ri-card ri-row"><strong>{suggestions(d,'fullName').value}</strong><strong>{d.phone}</strong></section>
    {d.lines.map((l,i)=>{
      const edit=(change:Partial<Line>)=>patch({lines:d.lines.map(x=>x===l?{...l,...change}:x)})
      return <section className="ri-card" key={l.key}>
        <div className="ri-row"><strong>{i+1}. {open===l.key?'Hàng hóa thu':l.productName||'Chưa có tên'}</strong>
          {open!==l.key && <button onClick={()=>setOpen(l.key)}>Sửa</button>}
          <button aria-label="Xóa món" onClick={()=>{setUndo({line:l,index:i});patch({lines:d.lines.filter(x=>x!==l)})}}><Trash2 size={18}/></button></div>
        {open===l.key?<><div className="ti-pills">{['Laptop','PC','Màn hình','Linh kiện','Khác'].map(c=>
          <button key={c} aria-pressed={l.category===c} onClick={()=>edit({category:c})}>{c}</button>)}</div>
          <label>Tên hàng / model *<input value={l.productName} placeholder="Ví dụ Dell Latitude 5420" maxLength={500} onChange={e=>edit({productName:e.target.value})}/></label>
          <label>Giá thu<MoneyInput value={l.unitPrice} onChange={unitPrice=>edit({unitPrice})} ariaLabel="Giá thu"/></label>
          <div className="ti-cols"><label>Số lượng<input inputMode="decimal" value={l.quantity} onChange={e=>{const quantity=e.target.value.replace(',','.');if(/^\d{0,7}(\.\d{0,3})?$/.test(quantity))edit({quantity})}}/></label>
            <label>Đơn vị<select value={l.unitName} onChange={e=>edit({unitName:e.target.value})}>{Array.from(new Set(['Cái','Bộ','Chiếc',l.unitName])).map(u=><option key={u}>{u}</option>)}</select></label></div>
          <details><summary>Cấu hình, tình trạng & phụ kiện<ChevronDown size={16}/></summary>
            <textarea aria-label="Ghi chú món" placeholder="RAM, SSD, sạc, tình trạng vỏ…" rows={3} maxLength={1000} value={l.notes} onChange={e=>edit({notes:e.target.value})}/></details></>:
          <div className="ri-row"><small>{l.quantity} × {price.format(l.unitPrice)}</small><strong>{price.format(lineCents(l)/100)}</strong></div>}
      </section>
    })}
    {undo && <button className="ri-text" onClick={()=>{const lines=d.lines.slice();lines.splice(undo.index,0,undo.line);patch({lines});setUndo(undefined)}}>Hoàn tác xóa {undo.line.productName}</button>}
    <button className="ri-outline" disabled={d.lines.some(invalidLine)} onClick={add}><Plus size={18}/>Thêm hàng</button>
    <label>Ghi chú chung<textarea value={d.notes} maxLength={2000} rows={2} onChange={e=>patch({notes:e.target.value})}/></label>
  </>
}

export function PayoutStep({d,patch,options,due,locked}:Form & {options:Options;due:number;locked:boolean}){
  const p=d.pay, update=(data:Partial<typeof p>)=>patch({pay:{...p,...data}})
  const {bank,cash,error}=allocate(p,due,options)
  const today=localTime().slice(0,10)
  function account(type:'Cash'|'Bank'){
    const key=type==='Cash'?'cashId':'bankId'
    return <label>{type==='Cash'?'Quỹ tiền mặt':'Tài khoản nguồn MTL'}<select value={p[key]} onChange={e=>update({[key]:e.target.value})}>
      <option value="">Chọn nguồn chi</option>{options.accounts.filter(a=>a.type===type).map(a=><option value={a.id} key={a.id}>{a.name}</option>)}</select></label>
  }
  return <>
    <section className="ri-card"><div className="ti-due">Cửa hàng cần trả<b>{price.format(due)}</b></div>
      <div className="ti-methods">{(['Cash','BankTransfer','Split'] as Method[]).map(m=><button key={m} aria-pressed={m===p.method} onClick={()=>update({method:m})}>
        {{Cash:'Tiền mặt',BankTransfer:'Chuyển khoản',Split:'Kết hợp'}[m]}</button>)}</div>
      {p.method!=='BankTransfer' && account('Cash')}
      {p.method==='Split' && <label>Phần tiền mặt<MoneyInput value={p.cash} ariaLabel="Phần tiền mặt" onChange={cash=>update({cash})}/></label>}
      {p.method!=='Cash' && <>{account('Bank')}<div className="ri-row">Chuyển khoản<strong>{price.format(bank)}</strong></div>
        <label>Mã tham chiếu (nếu có)<input value={p.reference} maxLength={100} onChange={e=>update({reference:e.target.value})}/></label></>}
      {p.method==='Split' && <small>Phân bổ {price.format(cash+Math.max(0,bank))} · Chênh lệch {price.format(Math.max(0,-bank))}</small>}
    </section>
    <section className="ri-card">
      <label>Ngày thu hàng<input type="date" value={d.date} disabled={locked} onChange={e=>patch({date:e.target.value})}/></label>
      <label>Thời điểm thực chi (giờ Việt Nam)<input type="datetime-local" value={p.time} onChange={e=>update({time:e.target.value})}/></label>
      {d.date!==p.time.slice(0,10) && <small>Ngày thu hàng khác ngày thực chi.</small>}
      {p.time.slice(0,10)<today && <label>Lý do lùi ngày<input maxLength={500} value={p.reason} onChange={e=>update({reason:e.target.value})}/></label>}
      <small>Chỉ ghi nhận tiền đã trả. Ứng dụng không gửi lệnh chuyển tiền.</small>
      {error && <p role="alert">{error}</p>}
    </section>
  </>
}
