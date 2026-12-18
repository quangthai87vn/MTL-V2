import { useRef, useState } from 'react'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { useAuth } from '../auth/AuthProvider'
import { api } from '../lib/api'

export type RowAction = { kind:'unit'|'assign'; id:string; revision:string|null; selected?:string|null; cost?:number|null }
type Props = { action:RowAction; row:(string|number|null)[] }

export function PerformanceAction({action,row}:Props) {
  const dialog = useRef<HTMLDialogElement>(null)
  const [open,setOpen] = useState(false)
  const [busy,setBusy] = useState(false)
  const [error,setError] = useState('')
  const [remove,setRemove] = useState(false)
  const client = useQueryClient()
  const {user,hasPermission} = useAuth()
  const assign = action.kind==='assign'
  const allowed = user?.roles.includes('Administrator') && (assign
    ? hasPermission('sales.manage') && hasPermission('sales.read')
    : hasPermission('tradeins.manage') && hasPermission('products.read'))
  const staff = useQuery({
    queryKey:['report-assignees',user?.companyId,user?.id],
    queryFn:({signal})=>api.get<{id:string;fullName:string}[]>('/api/reports/assignees',signal),
    enabled:!!allowed&&open&&assign, gcTime:0, retry:false,
  })
  if(!allowed) return null
  const label = assign?'Phân công':action.revision?'Sửa liên kết':'Gắn serial'
  async function save(data:FormData) {
    if(busy) return
    setBusy(true)
    setError('')
    try {
      const revision = action.revision
      if(assign) await api.put('/api/reports/assignments/'+action.id,{revision,technicianId:data.get('person')||null})
      else await api.put('/api/reports/trade-units/'+action.id,{
        revision,serial:data.get('serial'),cost:!remove&&data.get('cost')?Number(data.get('cost')):null,remove,
      })
      dialog.current?.close()
      await client.invalidateQueries({queryKey:['report-panel']})
    } catch(e) { setError(e instanceof Error?e.message:'Không thể lưu thay đổi.') }
    finally { setBusy(false) }
  }
  return <>
    <button className="secondary-button" onClick={()=>{
      setOpen(true);setError('');setRemove(false);dialog.current?.showModal()
    }}>{label}</button>
    <dialog ref={dialog} className="rp-dialog" aria-label={label} onClose={()=>setOpen(false)}
      onCancel={e=>{if(busy)e.preventDefault()}}>
      {open&&<form onSubmit={e=>{e.preventDefault();void save(new FormData(e.currentTarget))}}>
        <h3>{label}</h3>
        <strong>{row[0]} · {row[1]}</strong>
        {assign?<>
          {row[2]&&<span>Serial {row[2]}</span>}
          {staff.error?<p role="alert">{staff.error.message}</p>:!staff.data?<span>Đang tải nhân viên…</span>:
            <label>Kỹ thuật viên
              <select name="person" defaultValue={action.selected??''}>
                <option value="">Chưa phân công</option>
                {action.selected&&!staff.data.some(u=>u.id===action.selected)&&<option disabled value={action.selected}>Tài khoản đã ngừng</option>}
                {staff.data.map(u=><option key={u.id} value={u.id}>{u.fullName}</option>)}
              </select>
            </label>}
        </>:<>
          <label>Serial trong kho<input required name="serial" autoComplete="off" readOnly={!!action.revision} defaultValue={row[2]??''}/></label>
          <label>Chi phí tân trang (₫)<input type="number" inputMode="decimal" name="cost" min="0" step="0.01"
            disabled={remove} defaultValue={action.cost??''} placeholder="Chưa xác định"/></label>
          <small>Nhập 0 nếu xác nhận không mất phí. Liên kết chỉ phục vụ báo cáo, không thay đổi kho hoặc ghi sổ.</small>
          {action.revision&&<label><input type="checkbox" checked={remove} onChange={e=>setRemove(e.target.checked)}/> Gỡ liên kết này</label>}
        </>}
        {error&&<p role="alert">{error}</p>}
        <footer>
          <button className="secondary-button" type="button" disabled={busy} onClick={()=>dialog.current?.close()}>Hủy</button>
          <button className="primary-button" disabled={busy||(assign&&(!staff.data||!!staff.error))}>
            {busy?'Đang lưu…':remove?'Xác nhận gỡ':'Lưu thay đổi'}
          </button>
        </footer>
      </form>}
    </dialog>
  </>
}
