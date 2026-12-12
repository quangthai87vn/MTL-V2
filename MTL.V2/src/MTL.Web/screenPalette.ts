import type { Plugin } from 'postcss'

// Pair the existing flat UI's literal colors at build time. New components use
// semantic variables directly. Print keeps the original light palette.
function pair(literal: string, role: 'text' | 'surface' | 'line') {
  const hex = literal === 'white' ? 'ffffff' : literal === 'black' ? '000000' : literal.slice(1)
  const full = hex.length === 3 ? [...hex].map(c => c + c).join('') : hex
  const [r, g, b] = [0, 2, 4].map(i => parseInt(full.slice(i, i + 2), 16))
  const brightness = r * 0.21 + g * 0.72 + b * 0.07
  const neutral = Math.max(r, g, b) - Math.min(r, g, b) <= 30
  let dark: string
  if (role === 'text') {
    if (brightness > 180) return literal
    dark = neutral ? (brightness < 60 ? '#edf2f8' : '#b9c6d7') : 'color-mix(in srgb,' + literal + ',white 53%)'
  } else if (role === 'line') {
    if (brightness < 155) return literal
    dark = neutral ? '#39485c' : 'color-mix(in srgb,' + literal + ' 35%,#1a2432)'
  } else {
    if (brightness < 190 || Math.min(r, g, b) < 140) return literal
    dark = neutral ? (brightness > 252 ? '#1b2431' : '#242f3f')
      : 'color-mix(in srgb,' + literal + ' 15%,#121c2c)'
  }
  return 'light-dark(' + literal + ',' + dark + ')'
}

export const screenPalette: Plugin = {
  postcssPlugin: 'mtl-screen-palette',
  Once(root) {
    if (/(appearance|reportPrint)\.css$/.test(root.source?.input.file ?? '')) return
    root.walkDecls(decl => {
      if (/url\(|light-dark\(/.test(decl.value)) return
      for (let parent = decl.parent; parent; parent = parent.type === 'root' ? undefined : parent.parent) {
        if (parent.type === 'atrule' && parent.name === 'media' && parent.params.includes('print')) return
      }
      const role = decl.prop === 'color' ? 'text'
        : /^(background(-color)?|--row)$/.test(decl.prop) ? 'surface'
        : decl.prop.startsWith('border') ? 'line' : null
      if (!role) return
      if (role === 'text') decl.value = decl.value.replace(/var\(--red(-dark)?\)/g,
        value => 'light-dark(' + value + ',var(--money))')
      decl.value = decl.value.replace(/#[0-9a-fA-F]{6}\b|#[0-9a-fA-F]{3}\b|(?<![\w-])(white|black)\b/g,
        literal => pair(literal, role))
    })
  },
}
