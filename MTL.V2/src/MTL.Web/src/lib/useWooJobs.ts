import { useEffect } from 'react'
import { useQuery } from '@tanstack/react-query'
import { useAuth } from '../auth/AuthProvider'
import { api } from './api'

export const jobsPath = '/api/woo-jobs'
export const statuses = {
  Queued:'Đang chờ', Running:'Đang đồng bộ', Retrying:'Đang thử lại', Succeeded:'Hoàn tất',
  PartiallySucceeded:'Hoàn tất một phần', Failed:'Thất bại', CancelRequested:'Đang yêu cầu dừng', Cancelled:'Đã dừng',
}
export type Job = {
  jobId:string; companyId:string; requestedByUserId:string; requestedBy:string; mode:string; direction:'push'|'pull'
  createdAtUtc:string; startedAtUtc?:string; completedAtUtc?:string; readAt?:string; status:keyof typeof statuses
  total?:number; processed:number; updated:number; created:number; failed:number; backedUp:number; skipped:number
  percent?:number; page:number; pages?:number; current?:string; retries:number; traceId:string; errorCode?:string; errorMessage?:string
  errors?:{wooId?:number; productId?:string; sku?:string; code:string; message:string; at:string}[]
}
export type Feed = {items:Job[];active?:Job;last?:Job;unread:number;remaining?:number}
export function useWooJobs() {
  const { user,hasPermission }=useAuth()
  return useQuery({
    queryKey:['woo-jobs',user?.companyId,user?.id],
    enabled:!!user && (hasPermission('woocommerce.manage')||hasPermission('products.manage')),
    queryFn:()=>api.get<Feed>(jobsPath),
    refetchInterval:q=>q.state.data?.active?2000:15000,
    refetchOnReconnect:true, refetchOnWindowFocus:true,
  })
}
export function openWoo(id='history') {
  window.dispatchEvent(new CustomEvent('woo-open',{detail:id}))
}
export function useWooEditing(ids:string) {
  useEffect(()=>{
    if(!ids) return
    const renew=()=>void api.post(jobsPath+'/editing',{ids:ids.split(',')}).catch(()=>undefined)
    renew()
    const timer=setInterval(renew,30000)
    return ()=>clearInterval(timer)
  },[ids])
}
