import { useState, type FormEvent } from 'react'
import { api, type Account, type Payout } from '../api'
import { useMoneyAction } from '../hooks'
import { formatMoney, parseAmount } from '../money'

export type MoneyAction = 'deposit' | 'withdraw' | 'transfer' | 'payout'

interface Props {
  action: MoneyAction
  account: Account
  /** Accounts on this dashboard in the same currency, offered as transfer targets. */
  otherAccounts: Account[]
  onDone: (touchedAccountIds: string[], payout?: Payout) => void
}

const OTHER = 'other'

const submitLabels: Record<MoneyAction, string> = {
  deposit: 'Deposit',
  withdraw: 'Withdraw',
  transfer: 'Send transfer',
  payout: 'Request payout',
}

export function MoneyForm({ action, account, otherAccounts, onDone }: Props) {
  const [amountText, setAmountText] = useState('')
  const [target, setTarget] = useState(otherAccounts[0]?.id ?? OTHER)
  const [targetId, setTargetId] = useState('')
  const [destination, setDestination] = useState('')
  const [success, setSuccess] = useState<string | null>(null)
  const { run, busy, error, reset, willRetrySameRequest } = useMoneyAction()

  const amount = parseAmount(amountText)
  const toAccountId = target === OTHER ? targetId.trim() : target

  // Any edit makes it a different request, which must not reuse the previous idempotency key.
  function edit<T>(setter: (value: T) => void) {
    return (value: T) => {
      setter(value)
      setSuccess(null)
      reset()
    }
  }

  async function submit(e: FormEvent) {
    e.preventDefault()
    if (amount === null) return
    const money = formatMoney(amount, account.currency)

    switch (action) {
      case 'deposit':
        if (await run((key) => api.deposit(account.id, amount, key))) finish([account.id], `Deposited ${money}.`)
        break
      case 'withdraw':
        if (await run((key) => api.withdraw(account.id, amount, key))) finish([account.id], `Withdrew ${money}.`)
        break
      case 'transfer':
        if (await run((key) => api.transfer(account.id, toAccountId, amount, key)))
          finish([account.id, toAccountId], `Sent ${money}.`)
        break
      case 'payout': {
        const payout = await run((key) => api.requestPayout(account.id, amount, destination.trim(), key))
        if (payout) finish([account.id], `Payout of ${money} requested. The bank's answer appears below.`, payout)
        break
      }
    }
  }

  function finish(touched: string[], message: string, payout?: Payout) {
    setAmountText('')
    setSuccess(message)
    onDone(touched, payout)
  }

  const ready =
    amount !== null &&
    (action !== 'transfer' || toAccountId.length > 0) &&
    (action !== 'payout' || destination.trim().length > 0)

  return (
    <form className="money-form" onSubmit={submit}>
      <label>
        Amount ({account.currency})
        <input
          inputMode="decimal"
          autoComplete="off"
          placeholder="0.00"
          value={amountText}
          onChange={(e) => edit(setAmountText)(e.target.value)}
          aria-invalid={amountText !== '' && amount === null}
        />
      </label>

      {action === 'transfer' && (
        <>
          <label>
            To
            <select value={target} onChange={(e) => edit(setTarget)(e.target.value)}>
              {otherAccounts.map((a) => (
                <option key={a.id} value={a.id}>
                  {a.ownerName} · {formatMoney(a.balance, a.currency)}
                </option>
              ))}
              <option value={OTHER}>Another account id…</option>
            </select>
          </label>
          {target === OTHER && (
            <label>
              Account id
              <input value={targetId} onChange={(e) => edit(setTargetId)(e.target.value)} spellCheck={false} />
            </label>
          )}
        </>
      )}

      {action === 'payout' && (
        <label>
          Bank account
          <input
            value={destination}
            onChange={(e) => edit(setDestination)(e.target.value)}
            maxLength={100}
            placeholder="ACC-123456"
          />
          <span className="hint">Demo bank: start with REJECT to be refused, FLAKY to fail twice before it succeeds.</span>
        </label>
      )}

      <button className="button" disabled={busy || !ready}>
        {busy ? 'Working…' : willRetrySameRequest ? `Retry ${submitLabels[action].toLowerCase()}` : submitLabels[action]}
      </button>

      {amountText !== '' && amount === null && <p className="error">Enter a positive amount with up to two decimals.</p>}
      {error && (
        <p className="error" role="alert">
          {error.message}
          {willRetrySameRequest && ' Retrying is safe: it reuses the same idempotency key, so money moves at most once.'}
        </p>
      )}
      {success && (
        <p className="success" role="status">
          {success}
        </p>
      )}
    </form>
  )
}
