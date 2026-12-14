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
  resourceName?: string
  etag?: string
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
type Connections = { connections?: GoogleContact[]; nextPageToken?: string; totalItems?: number }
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

async function readConnections(token: string) {
  const params = new URLSearchParams({
    personFields: 'phoneNumbers,emailAddresses', pageSize: '1000', sources: 'READ_SOURCE_TYPE_CONTACT',
  })
  const records: GoogleContact[] = []
  let next: string | undefined
  let total: number | undefined
  do {
    if (next) params.set('pageToken', next)
    const page = await googleRequest<Connections>(people + '/me/connections?' + params, token)
    records.push(...(page.connections ?? []))
    total ??= page.totalItems
    next = page.nextPageToken
  } while (next)
  if (total != null && total !== records.length)
    throw new Error('Chưa đọc đủ danh bạ Google. Hãy kiểm tra lại.')
  return records
}

function snapshot(records: GoogleContact[]) {
  const versions = new Map<string, string | undefined>()
  for (const { resourceName, etag } of records) {
    if (!resourceName || !/^people\/[^/]+$/.test(resourceName) || versions.has(resourceName))
      throw new Error('Không xác định đủ liên hệ cần xóa. Hãy kiểm tra lại danh bạ Google.')
    versions.set(resourceName, etag)
  }
  return versions
}

type ReplaceConfirmation = {
  email: string
  onDelete: (progress: Progress) => void
}

// The account token, preview and one-shot confirmation stay in memory only.
export async function previewGoogleSync(oauth: OAuth, clientId: string, contacts: Contact[], replaceAll = false) {
  if (!contacts.length) throw new Error('Không có liên hệ hợp lệ để nhập.')
  const token = await requestToken(oauth, clientId, contactsScope + ' openid email')
  const account = await googleRequest<{ email?: string; email_verified?: boolean }>(
    'https://openidconnect.googleapis.com/v1/userinfo', token)
  if (!account.email || !account.email_verified) throw new Error('Không xác minh được email tài khoản Google.')
  const email = account.email
  const records = await readConnections(token)
  const original = replaceAll ? snapshot(records) : new Map<string, string>()
  const phones = new Set<string>()
  const emails = new Set<string>()
  for (const person of records) {
    for (const { value, canonicalForm } of person.phoneNumbers ?? []) {
      if (value) phones.add(phoneKey(value))
      if (canonicalForm) phones.add(phoneKey(canonicalForm))
    }
    for (const { value } of person.emailAddresses ?? []) {
      if (value) emails.add(value.trim().toLowerCase())
    }
  }
  const fresh = contacts.filter(c =>
    !(c.phone && phones.has(phoneKey(c.phone))) && !(c.email && emails.has(c.email.toLowerCase())))
  const incoming = replaceAll ? contacts : fresh
  let started = false
  return {
    email, total: incoming.length, existing: contacts.length - fresh.length, deleteCount: original.size,
    async create(report: (progress: Progress) => void, stop: AbortSignal, confirmation?: ReplaceConfirmation) {
      if (started) throw new Error('Hãy kiểm tra lại danh bạ trước khi tiếp tục.')
      if (stop.aborted) return
      if (original.size && confirmation?.email.trim() !== email)
        throw new Error('Nhập đúng email của tài khoản Google cần xóa danh bạ.')
      started = true
      if (original.size && confirmation) {
        // Check again before the first delete. Only delete IDs shown in the confirmed plan.
        const current = snapshot(await readConnections(token))
        const names = [...original.keys()]
        if (current.size !== original.size || names.some(id => !current.has(id) || current.get(id) !== original.get(id)))
          throw new Error('Danh bạ Google đã thay đổi. Chưa xóa liên hệ nào. Hãy kiểm tra lại.')
        for (let start = 0; start < names.length; start += 500) {
          if (stop.aborted) return
          const resourceNames = names.slice(start, start + 500)
          const attempted = start + resourceNames.length
          confirmation.onDelete({ confirmed: start, attempted })
          await googleRequest(people + ':batchDeleteContacts', token, { resourceNames })
          confirmation.onDelete({ confirmed: attempted, attempted })
        }
      }
      let confirmed = 0
      // A failed request may have committed. Never retry a write automatically.
      for (let start = 0; start < incoming.length && !stop.aborted; start += 200) {
        const group = incoming.slice(start, start + 200)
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
