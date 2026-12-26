const money = new Intl.NumberFormat('vi-VN', { maximumFractionDigits: 0 })

export function MoneyInput({ value, onChange, ariaLabel, id, pending, onEmpty }: { id?:string; pending?:boolean; onEmpty?:()=>void; value: number; onChange: (value: number) => void; ariaLabel?: string }) {
  return <span className="vnd-field"><input
    className="money-input"
    id={id}
    placeholder={pending ? "Chưa báo" : undefined}
    type="text"
    inputMode="numeric"
    aria-label={ariaLabel}
    value={pending ? "" : money.format(Math.max(0, Math.round(value || 0)))}
    onChange={(event) => onEmpty && !/\d/.test(event.target.value) ? onEmpty() : onChange(parseMoney(event.target.value))}
    onFocus={(event) => event.currentTarget.select()}
  /><span aria-hidden="true">₫</span></span>
}

function parseMoney(value: string) {
  const digits = value.replace(/\D/g, '')
  return digits ? Number(digits) : 0
}
