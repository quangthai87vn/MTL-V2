import BinaryBitmap from '@zxing/library/esm/core/BinaryBitmap'
import DecodeHintType from '@zxing/library/esm/core/DecodeHintType'
import RGBLuminanceSource from '@zxing/library/esm/core/RGBLuminanceSource'
import HybridBinarizer from '@zxing/library/esm/core/common/HybridBinarizer'
import Code128Reader from '@zxing/library/esm/core/oned/Code128Reader'

const reader = new Code128Reader()
const photoHints = new Map([[DecodeHintType.TRY_HARDER, true]])

// Scan only the centre band in live video. For a still, search the entire image.
export function readProductCode(canvas: HTMLCanvasElement, source: HTMLVideoElement | HTMLImageElement) {
  const live = source instanceof HTMLVideoElement
  const w = live ? source.videoWidth : source.naturalWidth
  const h = live ? source.videoHeight : source.naturalHeight
  if (!w || !h) return null
  const band = live ? Math.min(h, Math.round(w * 0.36)) : h
  const scale = Math.min(1, (live ? 1280 : 1440) / Math.max(w, band))
  const width = Math.max(1, Math.round(w * scale))
  const height = Math.max(1, Math.round(band * scale))
  if (canvas.width !== width) canvas.width = width
  if (canvas.height !== height) canvas.height = height
  const ctx = canvas.getContext('2d', { willReadFrequently: true })
  if (!ctx) throw new Error('Không thể đọc ảnh trên thiết bị này.')
  ctx.drawImage(source, 0, (h - band) / 2, w, band, 0, 0, width, height)
  const result = decodeFrame(ctx, !live)
  if (result || live) return result

  // RGBLuminanceSource does not rotate. Retry still photos only, including
  // slightly tilted labels. ZXing already scans each row in both directions.
  for (const angle of [-90, -105, -75, -15, 15]) {
    const vertical = Math.abs(angle) > 45
    canvas.width = vertical ? height : width
    canvas.height = vertical ? width : height
    ctx.fillStyle = 'white'
    ctx.fillRect(0, 0, canvas.width, canvas.height)
    ctx.save()
    ctx.translate(canvas.width / 2, canvas.height / 2)
    ctx.rotate(angle * Math.PI / 180)
    ctx.drawImage(source, -width / 2, -height / 2, width, height)
    ctx.restore()
    const code = decodeFrame(ctx, angle === -90)
    if (code) return code
  }
  return null
}

function decodeFrame(ctx: CanvasRenderingContext2D, fullImage: boolean) {
  const { width, height } = ctx.canvas
  const pixels = ctx.getImageData(0, 0, width, height).data
  const mono = new RGBLuminanceSource(new Int32Array(pixels.buffer), width, height)
  try {
    return reader.decode(new BinaryBitmap(new HybridBinarizer(mono)), fullImage ? photoHints : undefined).getText()
  } catch {
    return null // A frame without a complete, checksum-valid Code 128 is normal.
  }
}
