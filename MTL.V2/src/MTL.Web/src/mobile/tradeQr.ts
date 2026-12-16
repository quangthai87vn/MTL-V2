import BinaryBitmap from '@zxing/library/esm/core/BinaryBitmap'
import DecodeHintType from '@zxing/library/esm/core/DecodeHintType'
import RGBLuminanceSource from '@zxing/library/esm/core/RGBLuminanceSource'
import HybridBinarizer from '@zxing/library/esm/core/common/HybridBinarizer'
import QRCodeReader from '@zxing/library/esm/core/qrcode/QRCodeReader'
import { parseCitizenQr, type Identity } from './tradeInDraft'

export function fallback(ctx:CanvasRenderingContext2D) {
  const {width:w,height:h}=ctx.canvas
  const hits:Identity[]=[]
  for(const [x,y,width,height] of [[0,0,w,h],[0,0,w*.56,h],[w*.44,0,w*.56,h]] as const){
    const pixels=ctx.getImageData(x,y,width,height)
    const source=new RGBLuminanceSource(new Int32Array(pixels.data.buffer),pixels.width,pixels.height)
    try{
      const result=new QRCodeReader().decode(new BinaryBitmap(new HybridBinarizer(source)),
        new Map<DecodeHintType,unknown>([[DecodeHintType.TRY_HARDER,true],[DecodeHintType.CHARACTER_SET,'UTF-8']]))
      const item=parseCitizenQr(result.getText())
      if(item) hits.push(item)
    }catch{ /* No decodable QR in this region. */ }
  }
  return hits
}
