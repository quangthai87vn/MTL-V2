import { ApiError } from './api'
import type { ProductDetails } from '../types'

type WooErrorData = { code?: unknown; traceId?: unknown; message?: unknown; detail?: unknown }
export type WooPullResult = {
  processed: number
  created: number
  updated: number
  skipped?: number
  backedUp?: number
  errors: string[]
  traceId?: string
}

export function wooTrace(traceId: unknown) {
  return typeof traceId === 'string' && /^[\w.:-]{1,160}$/.test(traceId)
    ? 'Mã truy vết ' + traceId : 'Chưa có mã truy vết từ máy chủ.'
}

// Only use a localized application message. Never echo raw proxy HTML, an exception
// stack, or the generic English ProblemDetails title into the product editor.
function detail(message: unknown, fallback: string) {
  if (typeof message !== 'string' || !/[\u00c0-\u01b0\u1ea0-\u1ef9]/u.test(message.normalize('NFC')) ||
      /<[^>]*>|an error occurred|stack trace|exception|consumer_(key|secret)|authorization:/i.test(message)) return fallback
  return message.replace(/\s+/g, ' ').trim().slice(0, 550)
}

export function wooWarning(message: unknown, code: unknown, traceId: unknown, fallback = 'Chưa xác nhận đồng bộ với Woo. Đối chiếu sản phẩm trước khi gửi lại.') {
  const id = typeof code === 'string' && /^[\w.-]{1,100}$/.test(code) ? code : 'WOO_UNVERIFIED'
  return '[' + id + '] ' + detail(message, fallback) + ' · ' + wooTrace(traceId)
}

export function savedWarning(item: ProductDetails) {
  const warning = typeof item.syncWarning === 'string' ? item.syncWarning.replace(/^Đã lưu tại MTL\.\s*/i, '') : ''
  return 'Đã lưu tại MTL. ' + wooWarning(warning, item.syncErrorCode, item.syncTraceId)
}

export function wooFailure(reason: unknown, fallback: string) {
  const status = reason instanceof ApiError ? reason.status : 0
  const data: WooErrorData = reason instanceof ApiError && reason.details && typeof reason.details === 'object' ? reason.details : {}
  let code = status ? 'WOO_HTTP_' + status : 'WOO_UNKNOWN'
  if (status === 408 || status === 504 || (reason instanceof Error && ['TimeoutError','AbortError'].includes(reason.name))) {
    code = 'WOO_TIMEOUT'
    fallback = 'Hết thời gian chờ. ' + fallback
  } else if (reason instanceof SyntaxError) {
    code = 'WOO_INVALID_RESPONSE'
  } else if (reason instanceof TypeError) {
    code = 'WOO_NETWORK'
    fallback = 'Mất kết nối. ' + fallback
  } else if (status === 401 || status === 403) {
    fallback = 'Kiểm tra phiên đăng nhập và quyền đồng bộ.'
  }
  return wooWarning(data.message ?? data.detail, data.code || code, data.traceId, fallback)
}

export function invalidWooResponse(result?: unknown) {
  const data: WooErrorData = result && typeof result === 'object' ? result : {}
  return new ApiError('Phản hồi đồng bộ không hợp lệ.', 502, {
    code: data.code || 'WOO_INVALID_RESPONSE',
    traceId: data.traceId,
    message: data.code ? data.message : undefined,
  })
}

// Pull rows carry Woo IDs, bulk rows carry the local product ID before the first colon.
export function wooIssue(line: string, productName?: string) {
  const entry = line.match(/^(Woo #-?\d+|Woo product \d+|[\da-f-]{36}):\s*/i)
  const text = line.slice(entry?.[0].length ?? 0)
  const code = text.match(/^\[([\w.-]{1,100})\]\s*/)
  const label = productName || entry?.[1]
  return (label ? label + ' · ' : '') + '[' + (code?.[1] || 'WOO_ITEM_FAILED') + '] ' +
    detail(text.slice(code?.[0].length ?? 0), 'Chưa xử lý được sản phẩm này.')
}

export function validWooErrors(errors: unknown): errors is string[] {
  return Array.isArray(errors) && errors.every(item => typeof item === 'string')
}

export function validCounts(...values: number[]) {
  return values.every(value => Number.isSafeInteger(value) && value >= 0)
}

export function pullSummary(result: WooPullResult) {
  if (!validWooErrors(result?.errors) || !validCounts(result.processed, result.created, result.updated,
    result.backedUp ?? 0, result.skipped ?? 0) ||
    result.processed !== result.created + result.updated) throw invalidWooResponse(result)
  const parts = ['Đã lấy ' + result.processed.toLocaleString('vi-VN') + ' sản phẩm từ WooCommerce']
  parts.push('Thêm mới ' + result.created, 'Cập nhật ' + result.updated)
  if (result.backedUp) parts.push('Đã sao lưu ' + result.backedUp + ' bản MTL')
  if (result.skipped) parts.push('Bỏ qua ' + result.skipped + ' bản Woo cũ')
  return parts.join(' · ') + '.'
}
