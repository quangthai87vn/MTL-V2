import { api, ApiError, resetCsrfToken } from '../lib/api'

const failed = 'BACKUP_DOWNLOAD_FAILED · Không bắt đầu được lượt tải. Kiểm tra mạng và thử lại.'
export function backupError(error: unknown) {
  if (error instanceof Error && /^BACKUP_[A-Z_]+ · /.test(error.message)) return error.message
  if (error instanceof ApiError) {
    if (error.status === 401 || error.status === 400) {
      resetCsrfToken()
      return 'BACKUP_SESSION_EXPIRED · Phiên bảo mật đã thay đổi. Hãy tải lại trang và đăng nhập lại.'
    }
    if (error.status === 403) return 'BACKUP_FORBIDDEN · Cần quyền quản trị và tài khoản đang hoạt động.'
    if (error.status === 404) return 'BACKUP_NOT_FOUND · Không tìm thấy tệp.'
  }
  return failed
}

// Allow the browser download manager to stream without allocating a Blob.
// Only a one-use grant and the antiforgery field travel through the form.
export async function downloadBackup(id: string, password: string) {
  const path = '/api/backups/' + id
  const grant = await api.post<{ ticket: string; receipt: string }>(path + '/authorize-download', {
    password,
  })
  const csrf = await api.get<{ token: string }>('/api/auth/csrf')
  const marker = 'mtl-dl-' + grant.receipt
  const frame = document.createElement('iframe')
  frame.hidden = true
  frame.name = marker
  const form = document.createElement('form')
  form.hidden = true
  form.target = frame.name
  form.method = 'post'
  form.action = path + '/download'
  for (const [name, value] of Object.entries({
    ticket: grant.ticket,
    __RequestVerificationToken: csrf.token,
  })) {
    const field = document.createElement('input')
    field.type = 'hidden'
    field.name = name
    field.value = value
    form.append(field)
  }
  document.body.append(frame, form)
  try {
    await new Promise<void>((resolve, reject) => {
      const timer = window.setTimeout(() => finish(new Error(failed)), 125000)
      const watch = window.setInterval(() => {
        if (document.cookie.split('; ').includes(marker + '=1')) {
          document.cookie = marker + '=; Max-Age=0; Path=/; SameSite=Strict'
          finish()
        }
      }, 200)
      function finish(error?: Error) {
        clearTimeout(timer)
        clearInterval(watch)
        frame.onload = null
        if (error) reject(error)
        else resolve()
      }
      frame.onload = () => {
        try {
          const doc = frame.contentDocument
          if (doc?.URL === 'about:blank') return
          const data = JSON.parse(doc?.body.textContent || '{}')
          finish(new Error(data.message || failed))
        } catch {
          finish(new Error(failed))
        }
      }
      try {
        form.submit()
      } catch {
        finish(new Error(failed))
      }
    })
  } finally {
    form.remove()
    frame.remove()
  }
}
