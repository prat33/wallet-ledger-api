import { useEffect, useState } from 'react'
import { api, type Account, type Payout } from '../api'
import { describe, type AccountState } from '../feed'
import { formatMoney, formatSigned } from '../money'
import { MoneyForm, type MoneyAction } from './MoneyForm'

interface Props {
  state: AccountState
  otherAccounts: Account[]
  /** Reload these accounts after an action (pushes also arrive, but only while live). */
  onChanged: (accountIds: string[]) => void
  onForget: () => void
}

const tabs: { id: MoneyAction; label: string }[] = [
  { id: 'deposit', label: 'Deposit' },
  { id: 'withdraw', label: 'Withdraw' },
  { id: 'transfer', label: 'Transfer' },
  { id: 'payout', label: 'Pay out' },
]

const time = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'short' })

export function AccountPanel({ state, otherAccounts, onChanged, onForget }: Props) {
  const { account, feed } = state
  const [tab, setTab] = useState<MoneyAction>('deposit')
  const [payouts, setPayouts] = useState<Payout[]>([])
  const [copied, setCopied] = useState(false)

  // A payout is finished by the worker after the request returns; follow it until it settles.
  const pendingIds = payouts.filter((p) => p.status === 'Pending').map((p) => p.id).join(',')
  useEffect(() => {
    if (!pendingIds) return
    const timer = setInterval(async () => {
      const fresh = await Promise.all(pendingIds.split(',').map((id) => api.getPayout(id).catch(() => null)))
      setPayouts((current) => current.map((p) => fresh.find((f) => f?.id === p.id) ?? p))
      // A refund changes the balance; reload in case the live push isn't available.
      if (fresh.some((f) => f?.status === 'Reversed')) onChanged([account.id])
    }, 1500)
    return () => clearInterval(timer)
  }, [pendingIds, account.id, onChanged])

  async function copyId() {
    await navigator.clipboard?.writeText(account.id)
    setCopied(true)
    setTimeout(() => setCopied(false), 1500)
  }

  return (
    <section className="panel" aria-labelledby="account-heading">
      <div className="hero">
        <div>
          <p className="eyebrow">
            {account.currency} wallet · opened {time.format(new Date(account.createdAt))}
          </p>
          <h1 id="account-heading">{account.ownerName}</h1>
          <button className="id-chip" onClick={copyId} title="Copy account id">
            <code>{account.id}</code>
            <span>{copied ? 'Copied' : 'Copy'}</span>
          </button>
        </div>
        <div className="balance" aria-live="polite">
          <span className="eyebrow">Balance</span>
          {/* Keyed on the balance so the highlight animation replays on every change. */}
          <strong key={account.balance} className="balance-value">
            {formatMoney(account.balance, account.currency)}
          </strong>
        </div>
      </div>

      <div className="card">
        <div className="tabs" role="tablist" aria-label="Move money">
          {tabs.map((t) => (
            <button
              key={t.id}
              role="tab"
              id={`tab-${t.id}`}
              aria-selected={tab === t.id}
              aria-controls="money-form"
              className={`tab${tab === t.id ? ' active' : ''}`}
              onClick={() => setTab(t.id)}
            >
              {t.label}
            </button>
          ))}
        </div>
        <div role="tabpanel" id="money-form" aria-labelledby={`tab-${tab}`}>
          <MoneyForm
            key={tab}
            action={tab}
            account={account}
            otherAccounts={otherAccounts.filter((a) => a.currency === account.currency)}
            onDone={(touched, payout) => {
              if (payout) setPayouts((current) => [payout, ...current])
              onChanged(touched)
            }}
          />
        </div>
      </div>

      {payouts.length > 0 && (
        <div className="card">
          <h2 className="section-title">Payouts this session</h2>
          <ul className="rows">
            {payouts.map((p) => (
              <li key={p.id} className="row">
                <div>
                  <span className="row-title">To {p.destination}</span>
                  <span className="muted small">
                    {p.status === 'Completed' && `Bank reference ${p.bankReference}`}
                    {p.status === 'Reversed' && `Refunded: ${p.failureReason}`}
                    {p.status === 'Pending' && (p.attempts > 0 ? `Bank unavailable, retrying (attempt ${p.attempts})` : 'Sending to the bank…')}
                  </span>
                </div>
                <div className="row-end">
                  <span className="amount">{formatMoney(p.amount, p.currency)}</span>
                  <span className={`badge badge-${p.status.toLowerCase()}`}>{p.status}</span>
                </div>
              </li>
            ))}
          </ul>
        </div>
      )}

      <div className="card">
        <h2 className="section-title">Activity</h2>
        {feed.length === 0 ? (
          <p className="muted">No transactions yet. Make a deposit to get started.</p>
        ) : (
          <ul className="rows" aria-live="polite">
            {feed.map((item) => (
              <li key={item.transactionId} className={`row${item.live ? ' live' : ''}`}>
                <div>
                  <span className="row-title">{describe(item.type, item.amount)}</span>
                  <span className="muted small">{time.format(new Date(item.at))}</span>
                </div>
                <span className={`amount ${item.amount > 0 ? 'credit' : 'debit'}`}>
                  {formatSigned(item.amount, account.currency)}
                </span>
              </li>
            ))}
          </ul>
        )}
      </div>

      <button className="link muted small forget" onClick={onForget}>
        Remove from this dashboard
      </button>
    </section>
  )
}
