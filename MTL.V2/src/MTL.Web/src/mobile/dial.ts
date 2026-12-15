export function dialHref(value?: string | null) {
  // Strip formatting only. Never concatenate numbers separated by a slash or dial service codes.
  const digits = value?.replace(/[\s().-]/g, '')
  return digits && /^\+?\d{7,15}$/.test(digits) ? 'tel:' + digits : null
}
