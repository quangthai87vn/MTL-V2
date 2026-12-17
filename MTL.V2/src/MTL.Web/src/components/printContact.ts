// Keep these normalization rules aligned with MTL.Printing.SaleA4.ContactLine.
export function printContact(website?: string | null, email?: string | null) {
  const address = website?.trim().replace(/^https?:\/\//i, '').replace(/\/+$/, '') || ''
  const site = /^mytholaptop\.vn$/i.test(address) ? 'www.mytholaptop.vn' : address
  const mail = email?.trim()
  return [site && 'Website: ' + site, mail && 'Email: ' + mail].filter(Boolean).join(' - ')
}
