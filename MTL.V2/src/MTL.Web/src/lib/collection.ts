export type Sources = 'cash' | 'bank' | 'mixed'
export type Level = 'later' | 'part' | 'full'

export function receiptParts(due: number, level: Level, part: number, sources: Sources, cashPart: number, account: string) {
  const amount = level === 'later' ? 0 : level === 'full' ? due : part
  const cash = sources === 'cash' ? amount : sources === 'bank' || !amount ? 0 : cashPart
  const transfer = amount - cash
  let error = ''
  if (!Number.isSafeInteger(due) || due < 0 || !Number.isSafeInteger(amount) || amount < 0 || amount > due)
    error = 'Số tiền không hợp lệ hoặc vượt quá phần còn phải thu.'
  else if (level === 'part' && amount <= 0) error = 'Nhập số tiền thực nhận.'
  else if (level === 'part' && amount === due) error = 'Chọn Thu đủ để thu toàn bộ số còn lại.'
  else if (amount && sources === 'mixed' && (!Number.isSafeInteger(cash) || cash <= 0 || transfer <= 0))
    error = 'Tiền mặt phải lớn hơn 0 và nhỏ hơn khoản thu lần này.'
  else if (transfer && !account) error = 'Chọn ngân hàng nhận tiền.'
  return {amount, cash, transfer, bankId: transfer ? account : null, remaining: due - amount, error}
}
