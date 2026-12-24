const main = 'http://schemas.openxmlformats.org/spreadsheetml/2006/main'
const rel = 'http://schemas.openxmlformats.org/officeDocument/2006/relationships'
const packageRel = 'http://schemas.openxmlformats.org/package/2006/relationships'
const mime = 'application/vnd.openxmlformats-officedocument.spreadsheetml'

function xml(value: string) {
  return value.replace(/_(?=x[\da-f]{4}_)/gi, '_x005F_')
    .replace(/[\p{Cc}\ufffe\uffff]/gu, c => {
      const code = c.charCodeAt(0)
      if (code === 9 || code === 10 || (code >= 32 && code < 0xfffe)) return c
      return '_x' + code.toString(16).padStart(4, '0') + '_'
    })
    .replaceAll('&', '&amp;').replaceAll('<', '&lt;').replaceAll('>', '&gt;').replaceAll('"', '&quot;')
}

function cleanName(value: string, replacement: string) {
  return Array.from(value, c => c.charCodeAt(0) < 32 ? replacement : c).join('')
}

function sheetName(name: string, used: Set<string>) {
  const base = cleanName(name, ' ').replace(/[\\/?*:[\]]/g, ' ').trim().replace(/^'+|'+$/g, '') || 'Báo cáo'
  for (let i = 1; ; i++) {
    const suffix = i === 1 ? '' : ' (' + i + ')'
    const candidate = base.slice(0, 31 - suffix.length).replace(/[\ud800-\udbff]$/, '').replace(/'+$/, '') + suffix
    const key = candidate.toUpperCase()
    if (!used.has(key)) {
      used.add(key)
      return xml(candidate)
    }
  }
}

function worksheet(rows: (string | number)[][]) {
  if (rows.length > 1048576) throw new RangeError('Quá nhiều dòng cho một trang tính Excel.')
  const data = rows.map(row => {
    if (row.length > 16384) throw new RangeError('Quá nhiều cột cho một trang tính Excel.')
    return '<row>' + row.map(value => {
      if (typeof value === 'number' && Number.isFinite(value)) return '<c><v>' + value + '</v></c>'
      // Inline strings keep formula-like input literal, including leading "=".
      const text = String(value)
      if (text.length > 32767) throw new RangeError('Nội dung ô vượt quá giới hạn Excel.')
      return '<c t="inlineStr"><is><t xml:space="preserve">' + xml(text) + '</t></is></c>'
    }).join('') + '</row>'
  }).join('')
  return '<worksheet xmlns="' + main + '"><sheetData>' + data + '</sheetData></worksheet>'
}

const crcTable = Uint32Array.from({ length: 256 }, (_, n) => {
  for (let i = 0; i < 8; i++) n = (n >>> 1) ^ (n & 1 ? 0xedb88320 : 0)
  return n
})

function zip(files: [string, string][]) {
  const encoder = new TextEncoder()
  const parts: BlobPart[] = []
  const directory: BlobPart[] = []
  let offset = 0
  let size = 0
  for (const [path, content] of files) {
    const name = encoder.encode(path)
    const bytes = encoder.encode(content)
    let crc = -1
    for (const byte of bytes) crc = (crc >>> 8) ^ crcTable[(crc ^ byte) & 255]!

    // Stored ZIP entries share the same fields from version-needed through extra length.
    const local = new DataView(new ArrayBuffer(30))
    local.setUint32(0, 0x04034b50, true)
    local.setUint16(4, 20, true)
    local.setUint16(12, 33, true) // DOS date 1980-01-01
    local.setUint32(14, ~crc, true)
    local.setUint32(18, bytes.length, true)
    local.setUint32(22, bytes.length, true)
    local.setUint16(26, name.length, true)
    parts.push(local.buffer, name, bytes)

    const entry = new DataView(new ArrayBuffer(46))
    entry.setUint32(0, 0x02014b50, true)
    entry.setUint16(4, 20, true)
    new Uint8Array(entry.buffer, 6, 26).set(new Uint8Array(local.buffer, 4))
    entry.setUint32(42, offset, true)
    directory.push(entry.buffer, name)
    offset += 30 + name.length + bytes.length
    size += 46 + name.length
  }
  if (offset + size >= 0xffffffff || files.length >= 65535) throw new RangeError('Tệp Excel quá lớn.')
  const end = new DataView(new ArrayBuffer(22))
  end.setUint32(0, 0x06054b50, true)
  end.setUint16(8, files.length, true)
  end.setUint16(10, files.length, true)
  end.setUint32(12, size, true)
  end.setUint32(16, offset, true)
  return new Blob([...parts, ...directory, end.buffer], { type: mime + '.sheet' })
}

export function exportWorkbook(title: string, sheets: { name: string; rows: (string | number)[][] }[]): void {
  const used = new Set(['HISTORY'])
  const files: [string, string][] = []
  let types = '<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">' +
    '<Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>' +
    '<Override PartName="/xl/workbook.xml" ContentType="' + mime + '.sheet.main+xml"/>'
  let workbook = '<workbook xmlns="' + main + '" xmlns:r="' + rel + '"><sheets>'
  const relationships = '<Relationships xmlns="' + packageRel + '">'
  let links = relationships
  const pages = sheets.length ? sheets : [{ name: title, rows: [] }]
  pages.forEach(({ name, rows }, index) => {
    const id = index + 1
    const path = 'worksheets/sheet' + id + '.xml'
    files.push(['xl/' + path, worksheet(rows)])
    types += '<Override PartName="/xl/' + path + '" ContentType="' + mime + '.worksheet+xml"/>'
    workbook += '<sheet name="' + sheetName(name, used) + '" sheetId="' + id + '" r:id="rId' + id + '"/>'
    links += '<Relationship Id="rId' + id + '" Type="' + rel + '/worksheet" Target="' + path + '"/>'
  })
  files.push(
    ['[Content_Types].xml', types + '</Types>'],
    ['_rels/.rels', relationships + '<Relationship Id="rId1" Type="' + rel + '/officeDocument" Target="xl/workbook.xml"/></Relationships>'],
    ['xl/workbook.xml', workbook + '</sheets></workbook>'],
    ['xl/_rels/workbook.xml.rels', links + '</Relationships>'],
  )
  const link = document.createElement('a')
  link.download = (cleanName(title, '_').replace(/[<>:"/\\|?*]/g, '_').trim() || 'Báo cáo') + '.xlsx'
  link.href = URL.createObjectURL(zip(files))
  try {
    link.click()
  } finally {
    setTimeout(() => URL.revokeObjectURL(link.href), 30000)
  }
}
