import { useMutation } from '@tanstack/react-query'
import { SearchCheck } from 'lucide-react'
import { useAuth } from '../auth/AuthProvider'
import { api, ApiError } from '../lib/api'
import { invalidWooResponse, wooFailure } from '../lib/wooFeedback'
import { WooNotice } from './WooNotice'
import { ProductSyncSpinner } from './ProductSyncProgress'
import './wooDescriptionCheck.css'

type Difference = {
  matches: boolean
  reason?: string
  local?: string
  remote?: string
  firstDifference?: number
  preparation?: { firstDifference: number; original: string; prepared: string }
}
type Comparison = {
  wooProductId: number
  concurrencyToken: string
  description: Difference
  shortDescription: Difference
}

function Finding({ name, diff }: { name: string; diff: Difference }) {
  return <section>
    <strong>{name} · {diff.matches ? diff.reason ? 'Khớp nội dung' : 'Khớp' : 'Khác nhau'}</strong>
    {diff.matches && diff.reason && <p>{diff.reason}</p>}
    {diff.preparation && <details>
      <summary>So sánh bản gốc và bản chuẩn bị gửi</summary>
      <p>Khác từ ký tự {diff.preparation.firstDifference} trong HTML đã chuẩn hóa.</p>
      <small>MTL · Bản gốc</small>
      <code dir="auto">{diff.preparation.original || '(Trống)'}</code>
      <small>MTL · Bản chuẩn bị gửi</small>
      <code dir="auto">{diff.preparation.prepared || '(Trống)'}</code>
    </details>}
    {!diff.matches && <>
      <p>{diff.reason}{diff.firstDifference && <> · Từ ký tự {diff.firstDifference} trong HTML đã chuẩn hóa</>}</p>
      <small>MTL · Bản dùng để đối chiếu</small>
      <code dir="auto">{diff.local || '(Trống)'}</code>
      <small>Woo · Bản đọc lại</small>
      <code dir="auto">{diff.remote || '(Trống)'}</code>
    </>}
  </section>
}

export function WooDescriptionCheck({ id, wooId, token, onVerify }: { id: string; wooId: number; token: string; onVerify: () => void }) {
  const { hasPermission } = useAuth()
  const read = useMutation({
    networkMode: 'always',
    mutationFn: async () => {
      const result = await api.get<Comparison>(`/api/products/${id}/woo-description-check`)
      if (typeof result?.description?.matches !== 'boolean' || typeof result.shortDescription?.matches !== 'boolean') throw invalidWooResponse()
      if (result.concurrencyToken !== token || result.wooProductId !== wooId) {
        const message = 'Sản phẩm đã thay đổi. Giữ lại nội dung đang sửa và mở lại để đối chiếu bản mới.'
        throw new ApiError(message, 409, { message, code: 'WOO_STALE_RESULT' })
      }
      return result
    },
    retry: false,
    gcTime: 0,
  })
  if (!hasPermission('products.manage')) return null
  const data = read.data
  return <div className="woo-compare">
    <button className="secondary-button" type="button" onClick={() => read.mutate()}
      disabled={read.isPending} aria-busy={read.isPending}>
      {read.isPending ? <ProductSyncSpinner /> : <SearchCheck size={16} aria-hidden="true" />}
      {read.isPending ? 'Đang đọc Woo…' : data ? 'Đối chiếu lại' : 'Đối chiếu mô tả'}
    </button>
    <p>Chỉ đọc bản đã lưu tại MTL và Woo. Không gửi thay đổi.</p>
    <div role="status" aria-live="polite">
      {read.isPending && 'Đang kiểm tra hai mô tả…'}
      {read.isError && <WooNotice text={wooFailure(read.error, 'Chưa đọc được dữ liệu từ Woo.')} />}
      {data && <>
        <Finding name="Mô tả" diff={data.description} />
        <Finding name="Mô tả ngắn" diff={data.shortDescription} />
        <p>{data.description.matches && data.shortDescription.matches
          ? 'Hai mô tả khớp. Xác minh các trường còn lại để cập nhật trạng thái tại MTL. Không ghi lên Woo.'
          : 'Đoạn trích quanh điểm khác đầu tiên. Kiểm tra mã HTML trước khi cập nhật lại.'}</p>
      </>}
    </div>
    {data?.description.matches && data.shortDescription.matches &&
      <button type="button" className="secondary-button" onClick={onVerify}>Xác minh lại</button>}
  </div>
}
