import type { Account, AccountUpdate, HistoryItem } from './api'

export interface FeedItem {
  transactionId: string
  type: HistoryItem['type']
  amount: number
  at: string
  /** True for items that arrived over the live connection, so the UI can highlight them. */
  live: boolean
}

export interface AccountState {
  account: Account
  feed: FeedItem[]
  /** Time of the newest pushed transaction already applied to the balance. */
  lastPushAt: string | null
}

export type WalletState = Record<string, AccountState>

const FEED_LIMIT = 50

function newestFirst(a: FeedItem, b: FeedItem) {
  return b.at.localeCompare(a.at)
}

/** Replaces an account with fresh data from the API (on load, after an action, after a reconnect). */
export function loaded(state: WalletState, account: Account, history: HistoryItem[]): WalletState {
  const feed = history.map<FeedItem>((h) => ({
    transactionId: h.transactionId,
    type: h.type,
    amount: h.amount,
    at: h.createdAt,
    live: false,
  }))
  // Keep live highlights for items the reload also returned.
  const previous = state[account.id]
  const liveIds = new Set(previous?.feed.filter((f) => f.live).map((f) => f.transactionId))
  return {
    ...state,
    [account.id]: {
      account,
      feed: feed.map((f) => (liveIds.has(f.transactionId) ? { ...f, live: true } : f)),
      lastPushAt: previous?.lastPushAt ?? null,
    },
  }
}

/**
 * Applies a pushed update. Pushes can arrive after a newer reload, or twice after a reconnect,
 * so a transaction already in the feed is ignored and an older push never rolls the balance back.
 */
export function pushed(state: WalletState, update: AccountUpdate): WalletState {
  const current = state[update.accountId]
  if (!current) return state
  if (current.feed.some((f) => f.transactionId === update.transactionId)) return state

  const isNewest = current.lastPushAt === null || update.occurredAt >= current.lastPushAt
  const item: FeedItem = {
    transactionId: update.transactionId,
    type: update.type,
    amount: update.amount,
    at: update.occurredAt,
    live: true,
  }
  return {
    ...state,
    [update.accountId]: {
      account: isNewest ? { ...current.account, balance: update.balance } : current.account,
      feed: [item, ...current.feed].sort(newestFirst).slice(0, FEED_LIMIT),
      lastPushAt: isNewest ? update.occurredAt : current.lastPushAt,
    },
  }
}

export function removed(state: WalletState, accountId: string): WalletState {
  const next = { ...state }
  delete next[accountId]
  return next
}

export function describe(type: FeedItem['type'], amount: number): string {
  switch (type) {
    case 'Deposit':
      return 'Deposit'
    case 'Withdrawal':
      return 'Withdrawal'
    case 'Transfer':
      return amount > 0 ? 'Transfer in' : 'Transfer out'
    case 'PayoutReserved':
      return 'Payout requested'
    case 'PayoutReversed':
      return 'Payout refunded'
    case 'PayoutSettled':
      return 'Payout settled'
  }
}
