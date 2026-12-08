// The API works in minor units (paise, cents). All supported currencies have two decimals.

const formatters = new Map<string, Intl.NumberFormat>()

export function formatMoney(minor: number, currency: string): string {
  let formatter = formatters.get(currency)
  if (!formatter) {
    formatter = new Intl.NumberFormat('en-IN', { style: 'currency', currency })
    formatters.set(currency, formatter)
  }
  return formatter.format(minor / 100)
}

/** Signed amount for feeds: "+₹50.00" / "−₹12.50". */
export function formatSigned(minor: number, currency: string): string {
  const sign = minor > 0 ? '+' : minor < 0 ? '−' : ''
  return sign + formatMoney(Math.abs(minor), currency)
}

/**
 * Parses what a person types ("12", "12.5", "1,250.75") into minor units. Returns null for
 * anything that isn't a positive amount with at most two decimals, rather than rounding it.
 */
export function parseAmount(input: string): number | null {
  const cleaned = input.replace(/,/g, '').trim()
  if (!/^\d+(\.\d{1,2})?$/.test(cleaned)) return null
  const [whole, fraction = ''] = cleaned.split('.')
  const minor = Number(whole) * 100 + Number(fraction.padEnd(2, '0'))
  return minor > 0 && Number.isSafeInteger(minor) ? minor : null
}
