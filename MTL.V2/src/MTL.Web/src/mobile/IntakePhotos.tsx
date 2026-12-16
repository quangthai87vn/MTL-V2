import { useRef, useState } from 'react'
import { Camera, Images, X, ZoomIn } from 'lucide-react'
import { compressImage } from '../lib/compressImage'
import { photoLimit, type IntakePhoto } from './intakeDraft'

export function IntakePhotos({ photos, change, zoom, busy, error }: {
  photos: IntakePhoto[]; change: (value: IntakePhoto[]) => void
  zoom: (url: string) => void; busy: (value: boolean) => void; error: (message: string) => void
}) {
  const camera = useRef<HTMLInputElement>(null)
  const library = useRef<HTMLInputElement>(null)
  const [converting, setConverting] = useState(false)
  async function read(input: HTMLInputElement) {
    const files = Array.from(input.files ?? [])
    input.value = ''
    if (!files.length) return
    if (files.length + photos.length > photoLimit) return error('Mỗi máy nhận tối đa ' + photoLimit + ' ảnh.')
    error('')
    setConverting(true)
    busy(true)
    const result = [...photos]
    const failures: string[] = []
    try {
      for (const file of files) {
        try {
          if (!/^image\/(jpeg|png|webp|heic|heif)$/i.test(file.type) || !file.size || file.size > 20 * 1024 * 1024)
            throw new Error('Chọn ảnh JPEG, PNG, WebP hoặc HEIC tối đa 20 MB.')
          const image = await compressImage(file)
          if (!image.startsWith('data:image/jpeg;base64,') || image.length > 3_200_000)
            throw new Error('Ảnh sau nén vượt 2,4 MB.')
          if (!result.some(p => p.image === image)) result.push({id: crypto.randomUUID(), image})
        } catch (e) { failures.push(file.name + ' · ' + (e instanceof Error && e.name === 'Error' ? e.message : 'Không đọc được ảnh.')) }
      }
      change(result)
      if (failures.length) error(failures.join(' ') + ' Chọn lại hoặc tiếp tục với các ảnh hợp lệ.')
    } finally { setConverting(false); busy(false) }
  }
  return <section className="ri-card">
    <div className="ri-row"><strong>Ảnh lúc tiếp nhận</strong><small>{photos.length}/{photoLimit} ảnh</small></div>
    <input hidden ref={camera} type="file" accept="image/*" capture="environment" onChange={e => void read(e.currentTarget)}/>
    <input hidden ref={library} type="file" accept="image/*" multiple onChange={e => void read(e.currentTarget)}/>
    {photos.length < photoLimit && <div className="ri-capture">
      <button onClick={() => camera.current?.click()}><Camera/>Chụp ảnh</button>
      <button onClick={() => library.current?.click()}><Images/>Chọn từ thư viện</button>
    </div>}
    {converting && <p role="status">Đang xử lý ảnh…</p>}
    {!!photos.length && <div className="ri-photos">{photos.map((photo, i) => <div key={photo.id}>
      <button onClick={() => zoom(photo.image)}><img src={photo.image} alt={'Xem ảnh ' + (i + 1)}/><ZoomIn size={18}/></button>
      {photo.slot === undefined && <button aria-label={'Xóa ảnh ' + (i + 1)} onClick={() => change(photos.filter(p => p.id !== photo.id))}><X size={18}/></button>}
    </div>)}</div>}
    <p>Ảnh không bắt buộc. Có thể chọn từ thư viện nếu không mở được camera.</p>
  </section>
}
