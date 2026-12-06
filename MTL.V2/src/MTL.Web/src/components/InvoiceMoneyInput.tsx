const money = new Intl.NumberFormat('vi-VN', { maximumFractionDigits: 0 })

export function MoneyInput({ value, onChange, ariaLabel }: { value: number; onChange: (value: number) => void; ariaLabel?: string }) {
  return <span className="vnd-field"><input
    className="money-input"
    type="text"
    inputMode="numeric"
    aria-label={ariaLabel}
    value={money.format(Math.max(0, Math.round(value || 0)))}
    onChange={(event) => onChange(parseMoney(event.target.value))}
    onFocus={(event) => event.currentTarget.select()}
  /><span aria-hidden="true">₫</span></span>
}

function parseMoney(value: string) {
  const digits = value.replace(/\D/g, '')
  return digits ? Number(digits) : 0
}
