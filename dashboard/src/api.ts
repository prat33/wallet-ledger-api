import { accessToken, type Session, type User } from './session'

export type TransactionType =
  | 'Deposit'
  | 'Withdrawal'
  | 'Transfer'
  | 'PayoutReserved'
  | 'PayoutSettled'
  | 'PayoutReversed'

export interface Account {
  id: string
  ownerName: string
  currency: string
  balance: number
  createdAt: string
}

export interface HistoryItem {
  transactionId: string
  type: TransactionType
  amount: number
  createdAt: string
}

export interface Paged<T> {
  items: T[]
  page: number
  pageSize: number
  totalCount: number
}

export interface Transaction {
  id: string
  type: TransactionType
  currency: string
  amount: number
  createdAt: string
}

export type PayoutStatus = 'Pending' | 'Completed' | 'Reversed'

export interface Payout {
  id: string
  accountId: string
  currency: string
  amount: number
  destination: string
  status: PayoutStatus
  attempts: number
  bankReference: string | null
  failureReason: string | null
  createdAt: string
  updatedAt: string
}

/** Pushed by the hub after every transaction that changes a watched account. */
export interface AccountUpdate {
  accountId: string
  transactionId: string
  type: TransactionType
  amount: number
  balance: number
  currency: string
  text: string
  occurredAt: string
}

/** An RFC 9457 problem response, or a network failure (status 0). */
export class ApiError extends Error {
  constructor(
    readonly status: number,
    readonly code: string | undefined,
    message: string,
  ) {
    super(message)
  }

  /**
   * Whether repeating the request could succeed. For money movements the retry must reuse the
   * same idempotency key, so a request that did reach the server is never applied twice.
   */
  get retryable(): boolean {
    return this.status === 0 || this.status === 409 || this.status === 429 || this.status >= 500
  }
}

let onUnauthorized: () => void = () => undefined

/** Called when the API rejects the token (expired or revoked), so the app can return to sign-in. */
export function setUnauthorizedHandler(handler: () => void) {
  onUnauthorized = handler
}

async function request<T>(method: string, path: string, body?: unknown, idempotencyKey?: string): Promise<T> {
  const headers: Record<string, string> = { Accept: 'application/json' }
  if (body !== undefined) headers['Content-Type'] = 'application/json'
  if (idempotencyKey) headers['Idempotency-Key'] = idempotencyKey
  const token = accessToken()
  if (token) headers.Authorization = `Bearer ${token}`

  let response: Response
  try {
    response = await fetch(path, { method, headers, body: body === undefined ? undefined : JSON.stringify(body) })
  } catch {
    throw new ApiError(0, undefined, 'Could not reach the API. Check your connection and try again.')
  }

  if (response.status === 401 && !path.startsWith('/api/auth/')) onUnauthorized()

  if (!response.ok) {
    const problem = await response.json().catch(() => ({}))
    const message = problem.detail ?? problem.title ?? `Request failed (${response.status})`
    const errors = problem.errors ? Object.values(problem.errors as Record<string, string[]>).flat() : []
    throw new ApiError(response.status, problem.code, errors.length ? errors.join(' ') : message)
  }
  return (await response.json()) as T
}

export const api = {
  register: (email: string, displayName: string, password: string) =>
    request<Session>('POST', '/api/auth/register', { email, displayName, password }),
  login: (email: string, password: string) => request<Session>('POST', '/api/auth/login', { email, password }),
  me: () => request<User>('GET', '/api/auth/me'),
  listAccounts: () => request<Account[]>('GET', '/api/accounts'),
  openAccount: (ownerName: string, currency: string) =>
    request<Account>('POST', '/api/accounts', { ownerName, currency }),
  getAccount: (id: string) => request<Account>('GET', `/api/accounts/${id}`),
  getHistory: (id: string, pageSize = 20) =>
    request<Paged<HistoryItem>>('GET', `/api/accounts/${id}/transactions?page=1&pageSize=${pageSize}`),
  deposit: (id: string, amount: number, key: string) =>
    request<Transaction>('POST', `/api/accounts/${id}/deposits`, { amount }, key),
  withdraw: (id: string, amount: number, key: string) =>
    request<Transaction>('POST', `/api/accounts/${id}/withdrawals`, { amount }, key),
  transfer: (fromAccountId: string, toAccountId: string, amount: number, key: string) =>
    request<Transaction>('POST', '/api/transfers', { fromAccountId, toAccountId, amount }, key),
  requestPayout: (id: string, amount: number, destination: string, key: string) =>
    request<Payout>('POST', `/api/accounts/${id}/payouts`, { amount, destination }, key),
  getPayout: (id: string) => request<Payout>('GET', `/api/payouts/${id}`),
}

export const currencies = ['INR', 'USD', 'EUR', 'GBP'] as const
