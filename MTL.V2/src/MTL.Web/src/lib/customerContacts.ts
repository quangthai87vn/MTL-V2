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

type GoogleContact = {
  phoneNumbers?: { value?: string; canonicalForm?: string }[]
  emailAddresses?: { value?: string }[]
}

function googlePerson({ fullName, phone, email }: Contact) {
  return {
    names: [{ givenName: fullName }],
    ...(phone && { phoneNumbers: [{ value: phone, type: 'mobile' }] }),
    ...(email && { emailAddresses: [{ value: email }] }),
  }
}

function requestToken(oauth: OAuth, clientId: string, scope: string) {
  return new Promise<string>((resolve, reject) => {
    const fail = () => reject(new Error('Chưa cấp quyền Google. Kiểm tra tài khoản, Client ID và cửa sổ bật lên.'))
    oauth.initTokenClient({
      client_id: clientId, scope, prompt: 'select_account',
      callback: result => result.access_token ? resolve(result.access_token) : fail(), error_callback: fail,
    }).requestAccessToken()
  })
}

const contactsScope = 'https://www.googleapis.com/auth/contacts'
const people = 'https://people.googleapis.com/v1/people'

type Created = { person?: { resourceName?: string }; status?: { code?: number }; httpStatusCode?: number }
type Connections = { connections?: GoogleContact[]; nextPageToken?: string }
type Progress = { confirmed: number; attempted: number }

async function googleRequest<T>(url: string, token: string, body?: object): Promise<T> {
  const headers = { Authorization: 'Bearer ' + token }
  const response = await fetch(url, {
    cache: 'no-store', signal: AbortSignal.timeout(90000), headers,
    ...(body && { method: 'POST', headers: { ...headers, 'Content-Type': 'application/json' }, body: JSON.stringify(body) }),
  })
  if (response.status === 401) throw new Error('Phiên Google đã hết hạn. Hãy kết nối lại.')
  if (response.status === 403) throw new Error('Kiểm tra People API và quyền truy cập email, Danh bạ Google.')
  if (response.status === 429) throw new Error('Google đang giới hạn số yêu cầu. Hãy đợi rồi thử lại.')
  if (!response.ok) throw new Error('Google không thể xử lý yêu cầu (HTTP ' + response.status + ').')
  return response.json()
}

// Read all contact pages before offering to write. Keep the token and index in memory only.
export async function previewGoogleSync(oauth: OAuth, clientId: string, contacts: Contact[]) {
  const token = await requestToken(oauth, clientId, contactsScope + ' openid email')
  const account = await googleRequest<{ email?: string; email_verified?: boolean }>(
    'https://openidconnect.googleapis.com/v1/userinfo', token)
  if (!account.email || !account.email_verified) throw new Error('Không xác minh được email tài khoản Google.')
  const phones = new Set<string>()
  const emails = new Set<string>()
  const params = new URLSearchParams({
    personFields: 'phoneNumbers,emailAddresses', pageSize: '1000', sources: 'READ_SOURCE_TYPE_CONTACT',
  })
  let next: string | undefined
  do {
    if (next) params.set('pageToken', next)
    const page = await googleRequest<Connections>(people + '/me/connections?' + params, token)
    for (const person of page.connections ?? []) {
      for (const { value, canonicalForm } of person.phoneNumbers ?? []) {
        if (value) phones.add(phoneKey(value))
        if (canonicalForm) phones.add(phoneKey(canonicalForm))
      }
      for (const { value } of person.emailAddresses ?? []) {
        if (value) emails.add(value.trim().toLowerCase())
      }
    }
    next = page.nextPageToken
  } while (next)

  const fresh = contacts.filter(c =>
    !(c.phone && phones.has(phoneKey(c.phone))) && !(c.email && emails.has(c.email.toLowerCase())))
  return {
    email: account.email, total: fresh.length, existing: contacts.length - fresh.length,
    async create(report: (progress: Progress) => void, stop: AbortSignal) {
      let confirmed = 0
      // A failed request may have committed. Never retry a write automatically.
      for (let start = 0; start < fresh.length && !stop.aborted; start += 200) {
        const group = fresh.slice(start, start + 200)
        const attempted = start + group.length
        report({ confirmed, attempted })
        const { createdPeople = [] } = await googleRequest<{ createdPeople?: Created[] }>(
          people + ':batchCreateContacts', token, {
            contacts: group.map(c => ({ contactPerson: googlePerson(c) })), readMask: 'names',
          })
        const saved = new Set(createdPeople.filter(r => r.person?.resourceName && !r.status?.code &&
          (!r.httpStatusCode || r.httpStatusCode === 200)).map(r => r.person!.resourceName))
        confirmed += saved.size
        report({ confirmed, attempted })
        if (saved.size !== group.length) throw new Error('Google chưa xác nhận đủ liên hệ trong đợt vừa gửi.')
      }
    },
  }
}

type Match = { person?: { phoneNumbers?: { value: string }[]; emailAddresses?: { value: string }[] } }

export async function saveGoogleContact(oauth: OAuth, clientId: string, contact: Contact) {
  const token = await requestToken(oauth, clientId, contactsScope)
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
    body: JSON.stringify(googlePerson(contact)),
  })
  if (!result.ok) throw new Error('Google chưa xác nhận lưu. Kiểm tra Danh bạ trước khi thử lại.')
  return 'Đã lưu ' + fullName + ' vào Google Danh bạ.'
}
