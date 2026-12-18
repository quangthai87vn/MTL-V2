// Display only. Invoice notes can contain staff instructions or several products.
// Require a single, recognisable computer configuration before shortening anything.
const memory = /^ram\s+\d+\s*gb(?:\s+(?:lp)?ddr[345]x?)?(?:\s+\d{3,4}\s*mhz)?$/i
const storage = /^(?:ssd|hdd|emmc)\s+\d+(?:[.,]\d+)?\s*(?:gb|tb)(?:\s+(?:nvme|sata|m\.2|pcie))*$/i
const graphics = /^(?:(?:nvidia\s+)?(?:geforce\s+)?(?:mx|rtx|gtx|gt)\s*\d{3,4}(?:\s*(?:ti|super))?|(?:amd\s+)?(?:radeon\s+)?rx\s*\d{3,4}(?:\s*xt)?|(?:intel\s+)?(?:iris xe|uhd|hd)(?: graphics)?(?: \d{3,4})?)(?:\s+\d+\s*gb)?$/i
const display = /^\d{1,2}(?:[.,]\d)?\s*(?:inch|["″”])?(?:\s+(?:ips|oled|fhd\+?|u?hd\+?|qhd\+?|[24]k|touch|\d{2,3}hz))+$/i

function processor(part: string) {
  const intel = /^(?:intel )?(?:core )?i([3579])[ -]?(\d{4,5}[a-z]{0,2}\d?)$/i.exec(part)
  if (intel) return 'i' + intel[1] + '-' + intel[2]!.toUpperCase()
  if (/^(?:amd )?ryzen [3579][ -]\d{4}[a-z]{0,3}$/i.test(part)) return part.replace(/^amd /i, '')
  if (/^(?:intel )?core ultra [579][ -]\d{3}[a-z]{0,2}$/i.test(part)) return part.replace(/^intel /i, '')
  return null
}

function compactUnits(part: string) {
  return part.replace(/^(ram|ssd|hdd)\b/i, value => value.toUpperCase())
    .replace(/(\d) ?(gb|tb|mhz)\b/gi, (_, n: string, unit: string) =>
      n + (unit.toLowerCase() === 'mhz' ? 'MHz' : unit.toUpperCase()))
}

export function compactProductSummary(text?: string | null): { model: string; specs: string } | null {
  if (!text || text.length > 512 || /[\r\n]/.test(text)) return null
  const [model, ...parts] = text.split(/[|·]/).map(s => s.trim().replace(/\s+/g, ' '))
  if (!model || parts.length < 2 || model.includes(' + ')) return null

  let cpu: string | null = null
  let ram = ''
  let gpu = ''
  const disks: string[] = []
  for (const part of parts) {
    const chip = processor(part)
    if (chip && !cpu) cpu = chip
    else if (!ram && memory.test(part)) ram = compactUnits(part)
    else if (storage.test(part)) disks.push(compactUnits(part))
    else if (!gpu && graphics.test(part)) {
      gpu = compactUnits(part.replace(/^nvidia /i, '').replace(/^geforce /i, ''))
    } else if (!display.test(part)) return null
  }
  if (!cpu || !(ram || disks.length || gpu)) return null
  return { model, specs: [cpu, ram, ...disks, gpu].filter(Boolean).join(' · ') }
}
