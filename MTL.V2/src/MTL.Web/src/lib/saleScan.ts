import type { Product } from '../types'

export function scanSearch(code: string) {
  if (!/^[ -~]{1,12}$/.test(code) || !code.trim()) throw new Error('Mã không đúng định dạng tem cửa hàng.')
  // Older servers understand search only. Always verify the returned SKU locally too.
  return new URLSearchParams({ exactSku: code, search: code, stock: 'in_stock', status: 'Active', pageSize: '2' })
}

export function matchSaleProduct(items: Product[], code: string) {
  const matches = items.filter(p => p.sku === code && p.status === 'Active' && p.availability === 'InStock')
  const product = matches[0]
  if (!product) throw new Error('Không tìm thấy sản phẩm đang bán và còn hàng cho mã ' + code + '.')
  if (matches.length > 1) throw new Error('Nhiều sản phẩm trùng mã. Hãy kiểm tra và chọn bằng tay.')
  return product
}
