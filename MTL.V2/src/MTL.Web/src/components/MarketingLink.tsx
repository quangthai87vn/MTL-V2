import { Sparkles } from 'lucide-react'
import { useAuth } from '../auth/AuthProvider'

export function MarketingLink({product,repair}:{product?:string;repair?:string}){
  const {hasPermission}=useAuth()
  if(!hasPermission('marketing.read')||!hasPermission('marketing.manage')) return null
  return <a className={product?'icon-button':'secondary-button'} title="Tạo nội dung AI từ dữ liệu đã lưu"
    href={'/marketing?'+(product?'product='+product:'repair='+repair)} target="_blank" rel="noopener noreferrer">
    <Sparkles size={16}/>{repair?'Tạo nội dung AI':null}</a>
}