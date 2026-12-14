const businessYear = new Intl.DateTimeFormat('en', { timeZone: 'Asia/Ho_Chi_Minh', year: 'numeric' })
const two = (n: number) => String(n).padStart(2, '0')

type InvoiceSearch = {
  term: string
  from?: string
  to?: string
  label?: string
  error?: string
}

// Only whole tokens count. Keep numbers, product sizes and invoice codes searchable.
export function invoiceSearch(input: string, now = new Date()): InvoiceSearch {
  const text = input.trim()
  const token = text.match(/(?:^|\s)(\d{1,2}([/-])\d{1,2}(?:\2(?:\d{4}|\d{2}))?|\d{1,2}\.\d{1,2}\.\d{4}|\d{1,2}[/-]\d{4}|\d{4}-\d{1,2}(?:-\d{1,2})?)(?=\s|$)/)
  if (!token?.[1]) return { term: text }

  const parts = token[1].split(/[./-]/)
  const iso = parts[0]?.length === 4
  const wholeMonth = parts.length === 2 && (iso || parts[1]?.length === 4)
  const yearText = iso ? parts[0] : wholeMonth ? parts[1] : parts[2] ?? businessYear.format(now)
  const year = Number(yearText) + (yearText?.length === 2 ? 2000 : 0)
  const month = Number(wholeMonth && !iso ? parts[0] : parts[1])
  const day = wholeMonth ? 1 : Number(iso ? parts[2] : parts[0])
  const lastDay = new Date(Date.UTC(year, month, 0)).getUTCDate()
  const term = text.replace(token[0], '').trim()
  if (year < 1000 || month < 1 || month > 12 || day < 1 || day > lastDay) {
    return { term, error: 'Ngày lập không hợp lệ. Nhập ngày/tháng/năm hoặc tháng/năm.' }
  }

  const prefix = year + '-' + two(month) + '-'
  return {
    term,
    from: prefix + two(day),
    to: prefix + two(wholeMonth ? lastDay : day),
    label: (wholeMonth ? 'Tháng lập ' : 'Ngày lập ' + two(day) + '/') + two(month) + '/' + year,
  }
}

// The text and date dropdown are independent filters, so use their intersection.
export function withInvoicePeriod(search: InvoiceSearch, start?: string, end?: string): InvoiceSearch {
  const from = start && (!search.from || start > search.from) ? start : search.from
  const to = end && (!search.to || end < search.to) ? end : search.to
  if (search.label && from && to && from > to) {
    return { ...search, error: 'Ngày tìm nằm ngoài khoảng ngày đã chọn. Chọn “Mọi ngày lập” để tìm lại.' }
  }
  return { ...search, from, to }
}
