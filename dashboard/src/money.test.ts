import { describe, expect, it } from 'vitest'
import { formatSigned, parseAmount } from './money'

describe('parseAmount', () => {
  it.each([
    ['12', 1200],
    ['12.5', 1250],
    ['12.05', 1205],
    ['1,250.75', 125075],
    [' 0.01 ', 1],
  ])('parses %s into %i minor units', (input, expected) => {
    expect(parseAmount(input)).toBe(expected)
  })

  it.each(['', '0', '0.00', '-5', '1.234', 'abc', '1e3', '12.'])('rejects %s', (input) => {
    expect(parseAmount(input)).toBeNull()
  })

  it('never goes through floating point', () => {
    // 0.1 + 0.2 style errors would turn 19.99 into 1998.9999…
    expect(parseAmount('19.99')).toBe(1999)
  })
})

describe('formatSigned', () => {
  it('marks credits and debits', () => {
    expect(formatSigned(5000, 'USD')).toBe('+$50.00')
    expect(formatSigned(-1250, 'USD')).toBe('−$12.50')
  })
})
