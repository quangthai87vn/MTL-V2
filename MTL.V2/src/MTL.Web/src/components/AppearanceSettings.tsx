import { Check, Monitor, Moon, Palette, RotateCcw, Sun } from 'lucide-react'
import { defaults, setAppearance, useAppearance } from '../lib/appearance'

const modes = [
  ['light', 'Sáng', Sun], ['dark', 'Tối', Moon], ['system', 'Theo thiết bị', Monitor],
] as const
const palette = [
  [defaults.accent, 'Đỏ MTL'], ['#155fc0', 'Xanh dương'], ['#08745c', 'Xanh ngọc'],
  ['#6d42bc', 'Tím'], ['#ac4a0b', 'Cam đất'], ['#334155', 'Xám đá'],
] as const

export function ThemeToggle() {
  const theme = useAppearance()
  const label = theme.dark ? 'Chuyển sang giao diện sáng' : 'Chuyển sang giao diện tối'
  return <button type="button" className="icon-button theme-toggle" title={label} aria-label={label}
    onClick={() => setAppearance({ ...theme, mode: theme.dark ? 'light' : 'dark' })}>
    {theme.dark ? <Sun size={19} /> : <Moon size={19} />}
  </button>
}

export function AppearanceSettings() {
  const theme = useAppearance()
  return <section className="panel settings-form appearance-settings">
    <div className="panel-heading"><div><h2>Giao diện</h2>
      <p>Thay đổi có hiệu lực ngay và được lưu trên trình duyệt này.</p></div><Palette /></div>
    <fieldset><legend>Chế độ hiển thị</legend>
      {modes.map(([mode, label, Icon]) => <button key={mode} className="secondary-button"
        aria-pressed={theme.mode === mode} onClick={() => setAppearance({ ...theme, mode })}>
        <Icon size={18} />{label}{theme.mode === mode && <Check size={16} />}</button>)}
    </fieldset>
    <fieldset><legend>Màu nhấn</legend>
      {palette.map(([accent, name]) => <button key={accent} aria-label={name} title={name}
        className="accent-swatch" style={{ backgroundColor: accent }} aria-pressed={theme.accent === accent}
        onClick={() => setAppearance({ ...theme, accent })}>{theme.accent === accent && <Check size={18} />}</button>)}
      <label><input type="color" aria-label="Màu tùy chỉnh" value={theme.accent}
        onChange={event => setAppearance({ ...theme, accent: event.target.value })} />{theme.accent.toUpperCase()}</label>
    </fieldset>
    <p>Màu nút sẽ tự đậm hơn nếu cần để dễ đọc chữ trắng. Các cảnh báo và số tiền giữ màu theo nghiệp vụ.</p>
    <div><button className="secondary-button" onClick={() => setAppearance(defaults)}><RotateCcw size={16} />Khôi phục mặc định</button></div>
  </section>
}
