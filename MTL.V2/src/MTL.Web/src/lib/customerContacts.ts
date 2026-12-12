export type Contact = { fullName: string; phone?: string | null; email?: string | null }

function phoneKey(value: string) {
  return value.replace(/\D/g, '').replace(/^(?:00)?84(?=\d{9,10}$)/, '0')
}

export function prepareContacts(rows: Contact[]) {
  const phones = new Set<string>()
  const emails = new Set<string>()
  const contacts: Contact[] = []
  let duplicates = 0
  let invalid = 0
  for (const row of rows) {
    const name = row.fullName.trim().replace(/\s+/g, ' ')
    const rawPhone = row.phone?.trim() ?? ''
    const phone = /^\+?[\d(). -]+$/.test(rawPhone) && phoneKey(rawPhone).length >= 7
      ? rawPhone.replace(/[(). -]/g, '') : ''
    const rawEmail = row.email?.trim() ?? ''
    const email = /^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(rawEmail) ? rawEmail : ''
    if (!name || (!phone && !email)) { invalid++; continue }
    if ((phone && phones.has(phoneKey(phone))) || (email && emails.has(email.toLowerCase()))) {
      duplicates++
      continue
    }
    if (phone) phones.add(phoneKey(phone))
    if (email) emails.add(email.toLowerCase())
    contacts.push({ fullName: 'MTL ' + name.replace(/^MTL\s+/i, ''), phone, email })
  }
  return { contacts, duplicates, invalid }
}

function escapeValue(value: string) {
  return value.replace(/([\\;,])/g, '\\$1').replace(/[\r\n]+/g, '\\n')
}

function fold(line: string) {
  const encoder = new TextEncoder()
  let bytes = 0
  let result = ''
  for (const char of line) {
    const size = encoder.encode(char).length
    if (bytes + size > 75) { result += '\r\n '; bytes = 1 }
    bytes += size
    result += char
  }
  return result
}

export function vCards(contacts: Contact[]) {
  return contacts.map(({ fullName, phone, email }) => [
    'BEGIN:VCARD', 'VERSION:3.0', 'FN:' + escapeValue(fullName), 'N:;' + escapeValue(fullName) + ';;;',
    ...(phone ? ['TEL;TYPE=CELL:' + escapeValue(phone)] : []),
    ...(email ? ['EMAIL;TYPE=INTERNET:' + escapeValue(email)] : []),
    'END:VCARD', '',
  ].map(fold).join('\r\n')).join('')
}

type OAuth = {
  initTokenClient: (options: {
    client_id: string; scope: string; prompt: string
    callback: (response: { access_token?: string }) => void; error_callback: () => void
  }) => { requestAccessToken: () => void }
}

export function loadGoogle(): Promise<OAuth> {
  const google = () => (window as Window & { google?: { accounts?: { oauth2?: OAuth } } }).google?.accounts?.oauth2
  return new Promise((resolve, reject) => {
    const ready = google()
    if (ready) return resolve(ready)
    const script = document.createElement('script')
    script.src = 'https://accounts.google.com/gsi/client'
    script.async = true
    script.onerror = () => reject(new Error('Không tải được Google. Anh/chị có thể tải tệp VCF bên dưới.'))
    script.onload = () => {
      const client = google()
      if (client) resolve(client)
      else reject(new Error('Không khởi tạo được kết nối Google.'))
    }
    document.head.appendChild(script)
  })
}

type Match = { person?: { phoneNumbers?: { value: string }[]; emailAddresses?: { value: string }[] } }

export async function saveGoogleContact(oauth: OAuth, clientId: string, contact: Contact) {
  const token = await new Promise<string>((resolve, reject) => {
    const fail = () => reject(new Error('Chưa cấp quyền Google. Kiểm tra tài khoản, Client ID và cửa sổ bật lên.'))
    oauth.initTokenClient({
      client_id: clientId, scope: 'https://www.googleapis.com/auth/contacts', prompt: 'select_account',
      callback: result => result.access_token ? resolve(result.access_token) : fail(), error_callback: fail,
    }).requestAccessToken()
  })
  const headers = { Authorization: 'Bearer ' + token }
  const base = 'https://people.googleapis.com/v1/people:'
  async function search(query: string): Promise<Match[]> {
    const params = new URLSearchParams({ query, readMask: 'phoneNumbers,emailAddresses', pageSize: '30' })
    const result = await fetch(base + 'searchContacts?' + params, { headers, cache: 'no-store' })
    if (!result.ok) throw new Error('Không kiểm tra được trùng lặp. Hãy kiểm tra quyền Danh bạ và People API.')
    return (await result.json()).results ?? []
  }
  await search('') // Warm the Google Contacts search cache before looking up this customer.
  const { phone, email, fullName } = contact
  const keys = new Set<string>()
  if (phone) {
    const local = phoneKey(phone)
    keys.add(local)
    if (/^0\d{9,10}$/.test(local)) keys.add('+84' + local.slice(1))
  }
  if (email) keys.add(email)
  for (const key of keys) {
    const matches = await search(key)
    if (matches.some(({ person }) =>
      (phone && person?.phoneNumbers?.some(n => phoneKey(n.value) === phoneKey(phone))) ||
      (email && person?.emailAddresses?.some(e => e.value.toLowerCase() === email.toLowerCase()))
    )) return 'Đã có số điện thoại hoặc email này trong Google Danh bạ. Không tạo thêm.'
  }
  const result = await fetch(base + 'createContact', {
    method: 'POST', headers: { ...headers, 'Content-Type': 'application/json' },
    body: JSON.stringify({
      names: [{ givenName: fullName }],
      ...(phone && { phoneNumbers: [{ value: phone, type: 'mobile' }] }),
      ...(email && { emailAddresses: [{ value: email }] }),
    }),
  })
  if (!result.ok) throw new Error('Google chưa xác nhận lưu. Kiểm tra Danh bạ trước khi thử lại.')
  return 'Đã lưu ' + fullName + ' vào Google Danh bạ.'
}
