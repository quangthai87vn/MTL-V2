import { useState } from 'react'
import { Copy } from 'lucide-react'

export function ZaloKeyboardGuide({directPrint}:{directPrint:boolean}) {
  const [message,show]=useState('')
  return <details>
    <summary>Cách đọc và gửi trong nhóm Zalo</summary>
    <p>Nhắc Bot trong nhóm, gõ NHẬN và mã khách thật. Dùng micro trên bàn phím để đọc tên máy, lỗi, phụ kiện và ngày hẹn. Xem lại chữ trước khi gửi.</p>
    <blockquote>NHẬN [mã KH] Dell 5490 mất nguồn, có sạc. Hẹn mai 16 giờ.</blockquote>
    <button type="button" onClick={async()=>{
      try {
        await navigator.clipboard.writeText('NHẬN ')
        show('Đã sao chép NHẬN. Dán sau tên Bot rồi thêm mã khách.')
      } catch { show('Hãy gõ NHẬN sau tên Bot trong nhóm.') }
    }}><Copy size={16}/> Sao chép lệnh NHẬN</button>
    {message&&<small role="status">{message}</small>}
    <p>Gửi MẪU để xem hướng dẫn. Kiểm tra nháp và trả lời trong 5 phút bằng mã Bot cấp, ví dụ 12345.</p>
    <ul>
      {directPrint&&<li><b>IN 12345</b> lưu phiếu và in bill 80 mm</li>}
      <li><b>LƯU 12345</b> chỉ lưu phiếu</li>
      <li><b>SỬA 12345</b> kèm nội dung cần sửa, sau đó dùng mã mới</li>
      <li><b>HỦY 12345</b> hủy nháp</li>
    </ul>
    <p>Không đọc mật khẩu hay giấy tờ cá nhân. Nếu thiếu thông tin hoặc có khoản thu, kiểm tra trên MTL trước khi lưu.</p>
  </details>
}
