import { version } from '../../package.json'
import { formatDateTime } from '../lib/displayFormat'

export function ReleaseInfo() {
  return (
    <section className="release-info" aria-label="Thông tin phiên bản">
      <span>Phiên bản <b>v{version}</b></span>
      <span title="Thời điểm đóng gói giao diện theo giờ Việt Nam">
        Cập nhật <time dateTime={__WEB_BUILD_UTC__}>{formatDateTime(__WEB_BUILD_UTC__)}</time>
      </span>
    </section>
  )
}
