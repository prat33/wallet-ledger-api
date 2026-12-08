import { describe, expect, it } from 'vitest'
import type { Account, AccountUpdate, HistoryItem } from './api'
import { loaded, pushed, type WalletState } from './feed'

const account: Account = { id: 'a1', ownerName: 'Asha', currency: 'INR', balance: 1000, createdAt: '2026-12-01T10:00:00Z' }
const deposit: HistoryItem = { transactionId: 't1', type: 'Deposit', amount: 1000, createdAt: '2026-12-01T10:01:00Z' }

function update(overrides: Partial<AccountUpdate>): AccountUpdate {
  return {
    accountId: 'a1',
    transactionId: 't2',
    type: 'Transfer',
    amount: 500,
    balance: 1500,
    currency: 'INR',
    text: 'Received 5.00 INR',
    occurredAt: '2026-12-01T10:02:00Z',
    ...overrides,
  }
}

const start: WalletState = loaded({}, account, [deposit])

describe('pushed', () => {
  it('applies the new balance and puts the transaction on top of the feed', () => {
    const next = pushed(start, update({}))

    expect(next.a1.account.balance).toBe(1500)
    expect(next.a1.feed.map((f) => f.transactionId)).toEqual(['t2', 't1'])
    expect(next.a1.feed[0].live).toBe(true)
  })

  it('ignores a transaction it already shows, e.g. a push after the reload that included it', () => {
    const reloaded = loaded(start, { ...account, balance: 1500 }, [
      { transactionId: 't2', type: 'Transfer', amount: 500, createdAt: '2026-12-01T10:02:00Z' },
      deposit,
    ])

    expect(pushed(reloaded, update({}))).toBe(reloaded)
  })

  it('never rolls the balance back when an older push arrives late', () => {
    const newer = pushed(start, update({ transactionId: 't3', balance: 2000, occurredAt: '2026-12-01T10:05:00Z' }))
    const late = pushed(newer, update({ transactionId: 't2', balance: 1500, occurredAt: '2026-12-01T10:02:00Z' }))

    expect(late.a1.account.balance).toBe(2000)
    expect(late.a1.feed.map((f) => f.transactionId)).toEqual(['t3', 't2', 't1'])
  })

  it('ignores accounts that are not on the dashboard', () => {
    expect(pushed(start, update({ accountId: 'someone-else' }))).toBe(start)
  })
})
