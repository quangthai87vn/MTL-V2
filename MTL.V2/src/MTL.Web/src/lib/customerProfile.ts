export const customerLabels = {
  fullName: 'Họ tên',
  phone: 'Số điện thoại',
  address: 'Địa chỉ',
  citizenId: 'CCCD',
}
export type Key = keyof typeof customerLabels
export type Identity = Partial<Record<Key, string | null>>
export type Choices = Partial<Record<Key, boolean>>
export function localPhone(value?: string | null) {
  const digits = value?.replace(/\D/g, '') ?? ''
  return /^84\d{9,10}$/.test(digits) ? '0' + digits.slice(2) : digits
}
export function changesFor(
  seller: Identity,
  base: Identity,
  manual: Choices,
  chosen: Choices,
  confirmed: boolean,
) {
  return (Object.keys(customerLabels) as Key[]).flatMap((key) => {
    const normalize = (value?: string | null) => (key === 'phone' ? localPhone(value) : (value?.trim() ?? ''))
    const before = normalize(base[key]),
      after = normalize(seller[key])
    if (!after || before === after) return []
    const conflict = key === 'citizenId' && /^\d{12}$/.test(before)
    const blocked = conflict || (key === 'citizenId' && (!confirmed || !/^\d{12}$/.test(after)))
    return [
      { key, before, after, blocked, conflict, checked: !blocked && (chosen[key] ?? manual[key] ?? false) },
    ]
  })
}
export function syncPayload(rows: ReturnType<typeof changesFor>, expectedVersion?: string, stored = false) {
  const fields = rows.filter((x) => x.checked).map((x) => x.key)
  return {
    updateCustomer: fields.length > 0,
    customerUpdate: {
      fields,
      expectedVersion,
      ...(fields.includes('citizenId')
        ? { citizenIdSource: stored ? 'storedReceipt' : 'typed', identityConfirmed: true }
        : {}),
    },
  }
}
