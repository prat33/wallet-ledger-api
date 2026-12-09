import { useState, type FormEvent } from 'react'
import { api, ApiError, currencies, type Account } from '../api'
import { formatMoney } from '../money'

interface Props {
  accounts: Account[]
  selectedId: string | null
  onSelect: (id: string) => void
  onAdd: (account: Account) => Promise<void>
}

export function AccountList({ accounts, selectedId, onSelect, onAdd }: Props) {
  const [owner, setOwner] = useState('')
  const [currency, setCurrency] = useState<string>('INR')
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)

  async function attempt(action: () => Promise<Account>) {
    setBusy(true)
    setError(null)
    try {
      await onAdd(await action())
      return true
    } catch (e) {
      setError(e instanceof ApiError || e instanceof Error ? e.message : String(e))
      return false
    } finally {
      setBusy(false)
    }
  }

  async function open(e: FormEvent) {
    e.preventDefault()
    if (await attempt(() => api.openAccount(owner.trim(), currency))) setOwner('')
  }


  return (
    <aside className="sidebar" aria-label="Accounts">
      <h2 className="section-title">Accounts</h2>
      {accounts.length === 0 && <p className="muted small">No accounts yet.</p>}
      <ul className="account-list">
        {accounts.map((a) => (
          <li key={a.id}>
            <button
              className={`account-item${a.id === selectedId ? ' selected' : ''}`}
              onClick={() => onSelect(a.id)}
              aria-current={a.id === selectedId}
            >
              <span className="account-name">{a.ownerName}</span>
              <span className="account-balance">{formatMoney(a.balance, a.currency)}</span>
            </button>
          </li>
        ))}
      </ul>

      <form className="stack" onSubmit={open}>
        <h3 className="form-title">Open an account</h3>
        <label>
          Owner name
          <input value={owner} onChange={(e) => setOwner(e.target.value)} maxLength={100} required />
        </label>
        <label>
          Currency
          <select value={currency} onChange={(e) => setCurrency(e.target.value)}>
            {currencies.map((c) => (
              <option key={c}>{c}</option>
            ))}
          </select>
        </label>
        <button className="button" disabled={busy || !owner.trim()}>
          Open account
        </button>
      </form>


      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
    </aside>
  )
}
