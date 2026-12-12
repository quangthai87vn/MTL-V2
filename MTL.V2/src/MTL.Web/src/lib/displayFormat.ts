// Formatting only. API values remain numbers and UTC timestamps.
export const currency = new Intl.NumberFormat('vi-VN', {
  style: 'currency', currency: 'VND', maximumFractionDigits: 0,
})

const options = { timeZone: 'Asia/Ho_Chi_Minh', day: '2-digit', month: '2-digit', year: 'numeric' } as const
export const dateFormat = new Intl.DateTimeFormat('vi-VN', options)
const timestamp = new Intl.DateTimeFormat('en-GB', {
  ...options, hour: '2-digit', minute: '2-digit', hourCycle: 'h23',
})
export function formatDateTime(value: string) {
  const date = new Date(value)
  return Number.isNaN(date.getTime()) ? '—' : timestamp.format(date).replace(',', '')
}
